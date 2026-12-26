"""Mirror a verified public source release into the independent update repository."""
import argparse
import json
import re
import subprocess
import tempfile
from pathlib import Path

from manifest import POLICY_NAME, policy_names, release_channel
from metadata import LAUNCHER_REPOSITORY as SOURCE, UPDATE_REPOSITORY as DESTINATION
from release_notes import get_release, require_notes
from sign import verify_signatures
from delta import INDEX_NAME, MAX_PATCHES, canonical_order, digest, validate_index
from delta_history import uses_archived_publisher
from sidecar_catalog import PACKAGES, RIDS
from verify import FORMATS, expected_names
from refresh_sidecars import refreshable, upload_order

MAXIMUM_ASSET_BYTES = 2 * 1024**3
# Each package, catalog, delta, index, manifest, checksum list and optional policy has a detached signature.
MAXIMUM_ASSETS = 2 * (
    sum(len(FORMATS[rid.partition("-")[0]]) for rid in RIDS)
    + len(RIDS) * (1 + len(PACKAGES)) + MAX_PATCHES + 4
)
CATALOG_PAGE_SIZE = 10
CATALOG_PAGES = 3


def gh(*arguments):
    result = subprocess.run(["gh", *map(str, arguments)], capture_output=True, text=True, check=False)
    if result.returncode:
        raise RuntimeError("GitHub release operation failed; check repository access and workflow permissions")
    return result.stdout


def api(path):
    raw = gh("api", path)
    if len(raw.encode("utf-8")) > 4 * 1024**2:
        raise ValueError("Release metadata exceeds its budget")
    return json.loads(raw)


def identity(tag):
    if not isinstance(tag, str):
        raise ValueError("Release tag must be text")
    version = tag.removeprefix("v")
    channel = release_channel(version)
    if channel == "ci":
        raise ValueError("CI builds cannot become public update offers")
    if uses_archived_publisher(version):
        raise ValueError("Archived Alpha releases cannot be republished under the current publisher")
    return version, channel


def assets_for(release, tag, repository=SOURCE):
    assets = release.get("assets")
    if not isinstance(assets, list) or not 1 <= len(assets) <= MAXIMUM_ASSETS:
        raise ValueError("Release asset set is missing or too large")
    sizes = {}
    for asset in assets:
        name = asset.get("name")
        size = asset.get("size")
        if (not isinstance(name, str) or not re.fullmatch(r"[A-Za-z0-9._-]{1,240}", name)
                or name in (".", "..") or name in sizes
                or type(size) is not int or not 0 < size <= MAXIMUM_ASSET_BYTES
                or asset.get("browser_download_url") != f"https://github.com/{repository}/releases/download/{tag}/{name}"):
            raise ValueError("Release contains an invalid asset identity")
        sizes[name] = size
    if sum(sizes.values()) > 16 * 1024**3:
        raise ValueError("Release assets exceed the total byte budget")
    return sizes


def append_deltas(repository, tag, directory, version):
    """Append authenticated optional files; never replace any published byte."""
    if repository not in (SOURCE, DESTINATION):
        raise ValueError("Unexpected differential destination")
    extension = validate_index(directory, version)
    if not extension:
        return False
    extension |= {name + ".asc" for name in extension}
    expected = {p.name: (p.stat().st_size, "sha256:" + digest(p)) for p in directory.iterdir()}
    base = expected_names(version) | {"SHA256SUMS", "Nexa-Release.json"} | policy_names(directory)
    base |= {name + ".asc" for name in base}

    def read():
        release = api(f"repos/{repository}/releases/tags/{tag}")
        if release.get("tag_name") != tag or release.get("draft") is not False:
            raise ValueError("Differential extension requires the existing public release")
        assets_for(release, tag, repository)
        actual = {a["name"]: (a["size"], a.get("digest")) for a in release["assets"]}
        if not base <= actual.keys() or any(name not in expected or value != expected[name] for name, value in actual.items()):
            raise ValueError("Existing published assets differ; refusing overwrite")
        return actual

    actual = read()
    missing = expected.keys() - actual.keys()
    if not missing:
        return False
    if not missing <= extension or INDEX_NAME in actual:
        raise ValueError("Published differential index is immutable")
    # Index publication is the discovery commit point. Retries retain existing files.
    bundles = sorted(missing - {INDEX_NAME, INDEX_NAME + ".asc"})
    for offset in range(0, len(bundles), 20):
        gh("release", "upload", tag, "--repo", repository,
           *(directory / name for name in bundles[offset:offset + 20]))
    for name in (INDEX_NAME + ".asc", INDEX_NAME):
        if name in missing:
            gh("release", "upload", tag, "--repo", repository, directory / name)
    if read() != expected:
        raise ValueError("Published differential extension is incomplete")
    print(f"Appended verified differential assets: {repository} {tag}")
    return True


def refresh_sidecars(repository, tag, directory, version):
    """Mirror a verified Market refresh; every other published byte stays immutable."""
    if repository != DESTINATION:
        raise ValueError("Unexpected Sidecar refresh destination")
    release = api(f"repos/{repository}/releases/tags/{tag}")
    if release.get("tag_name") != tag or release.get("draft") is not False:
        raise ValueError("Sidecar refresh requires the existing public release")
    assets_for(release, tag, repository)
    actual = {a["name"]: (a["size"], a.get("digest")) for a in release["assets"]}
    expected = {p.name: (p.stat().st_size, "sha256:" + digest(p)) for p in directory.iterdir()}
    changed = {name for name, value in actual.items() if name in expected and value != expected[name]}
    if not changed:
        return False
    # Only a Market refresh may replace bytes: its images change, with their catalogs and checksums.
    if (not changed <= refreshable() or not any(name.endswith(".nsc") for name in changed)
            or any(actual[name][1] is None for name in changed)):
        raise ValueError("Existing published assets differ; refusing overwrite")
    for name in upload_order(changed):
        gh("release", "upload", tag, "--repo", repository, "--clobber", directory / name)
    release = api(f"repos/{repository}/releases/tags/{tag}")
    if any((a["size"], a.get("digest")) != expected[a["name"]] for a in release["assets"] if a["name"] in changed):
        raise ValueError("Mirrored Sidecar refresh is incomplete")
    print(f"Mirrored verified Sidecar refresh: {repository} {tag} ({len(changed)} assets)")
    return True


def verify_draft_assets(tag, files):
    draft = json.loads(gh("release", "view", tag, "--repo", DESTINATION, "--json", "databaseId,isDraft,tagName"))
    if (not isinstance(draft, dict) or draft.get("isDraft") is not True or draft.get("tagName") != tag
            or type(draft.get("databaseId")) is not int or draft["databaseId"] <= 0):
        raise ValueError("Unexpected destination draft")
    release_id = draft["databaseId"]
    remaining = {p.name: (p.stat().st_size, "sha256:" + digest(p)) for p in files}
    if not 1 <= len(remaining) <= MAXIMUM_ASSETS:
        raise ValueError("Invalid verified asset count")
    # Two historical versions already take the signed distribution past GitHub's 100-item page.
    page_size = 100
    for page in range(1, len(remaining) // page_size + 2):
        rows = api(f"repos/{DESTINATION}/releases/{release_id}/assets?per_page={page_size}&page={page}")
        if not isinstance(rows, list) or len(rows) > page_size:
            raise ValueError("Invalid destination asset list")
        for row in rows:
            if (not isinstance(row, dict) or row.get("state") != "uploaded"
                    or not isinstance(row.get("name"), str) or type(row.get("size")) is not int):
                raise ValueError("Invalid destination asset")
            if remaining.pop(row["name"], None) != (row["size"], row.get("digest")):
                raise ValueError("Destination draft contains an unexpected or changed asset")
        if len(rows) < page_size:
            break
    if remaining:
        raise ValueError("Destination draft is incomplete")


def publish(tag, public_key, destination=DESTINATION):
    if destination != DESTINATION:
        raise ValueError("Only the pinned independent update repository may receive releases")
    version, channel = identity(tag)
    release = api(f"repos/{SOURCE}/releases/tags/{tag}")
    if (not isinstance(release, dict) or release.get("tag_name") != tag
            or release.get("draft") is not False
            or release.get("prerelease") is not (channel != "stable")
            or release.get("html_url") != f"https://github.com/{SOURCE}/releases/tag/{tag}"):
        raise ValueError("Source must be a public release with the expected identity")
    notes = require_notes(release.get("body"))
    sizes = assets_for(release, tag)
    policy = {POLICY_NAME, POLICY_NAME + ".asc"}
    if policy.intersection(sizes) and not policy <= sizes.keys():
        raise ValueError("Source update policy requires both the document and its signature")
    existing = get_release(destination, tag)
    if existing is not None and not existing["draft"]:
        digests = all(a.get("digest") for a in release["assets"])
        if INDEX_NAME not in sizes and not digests and POLICY_NAME not in sizes:
            print(f"Already published: {destination} {tag}")
            return False
        remote = api(f"repos/{destination}/releases/tags/{tag}")
        assets_for(remote, tag, destination)
        source_ids = {a["name"]: (a["size"], a.get("digest")) for a in release["assets"]}
        destination_ids = {a["name"]: (a["size"], a.get("digest")) for a in remote["assets"]}
        for name in policy:
            if destination_ids.get(name) != source_ids.get(name):
                raise ValueError("Published update policies are immutable")
            if name in source_ids:
                identity_digest = source_ids[name][1]
                if not isinstance(identity_digest, str) or not re.fullmatch(r"sha256:[a-f0-9]{64}", identity_digest):
                    raise ValueError("Missing update policy digest")
        if destination_ids == source_ids and digests:
            print(f"Already published: {destination} {tag}")
            return False
    if existing is not None:
        require_notes(existing.get("body"))
    with tempfile.TemporaryDirectory(prefix="nexa-update-publish-") as temporary:
        root = Path(temporary)
        packages = root / "packages"
        packages.mkdir()
        gh("release", "download", tag, "--repo", SOURCE, "--dir", packages)
        if ({p.name for p in packages.iterdir()} != set(sizes)
                or any(not p.is_file() or p.is_symlink() or p.stat().st_size != sizes[p.name] for p in packages.iterdir())):
            raise ValueError("Downloaded assets do not match the source release")
        # This does not regenerate hashes/manifests or sign any bytes. It verifies the
        # original complete eighteen-package distribution with the pinned publisher key.
        verify_signatures(packages, version, public_key)
        if existing is not None and not existing["draft"]:
            refreshed = refresh_sidecars(destination, tag, packages, version)
            return append_deltas(destination, tag, packages, version) or refreshed
        if existing is None:
            notes_file = root / "RELEASE.md"
            notes_file.write_text(notes + f"\n\n源码与构建记录：https://github.com/{SOURCE}/releases/tag/{tag}\n", encoding="utf-8")
            flags = [] if channel == "stable" else ["--prerelease"]
            gh("release", "create", tag, "--repo", destination, "--target", "main", "--draft",
               "--title", f"NexaCL Firefly {version}", "--notes-file", notes_file, *flags)
        files = sorted(packages.iterdir())
        for offset in range(0, len(files), 20):
            gh("release", "upload", tag, "--repo", destination, "--clobber", *files[offset:offset + 20])
        verify_draft_assets(tag, files)
        final_draft = get_release(destination, tag)
        if final_draft is None or not final_draft["draft"]:
            raise ValueError("Destination draft changed during publication")
        require_notes(final_draft.get("body"))
        gh("release", "edit", tag, "--repo", destination, "--draft=false",
           "--prerelease=" + str(channel != "stable").lower(),
           "--latest=" + str(channel == "stable").lower())
    print(f"Published verified update distribution: {destination} {tag}")
    return True


def recent_releases():
    for page in range(1, CATALOG_PAGES + 1):
        releases = api(f"repos/{SOURCE}/releases?per_page={CATALOG_PAGE_SIZE}&page={page}")
        if not isinstance(releases, list) or len(releases) > CATALOG_PAGE_SIZE:
            raise ValueError("Invalid public source release list")
        yield from releases
        if len(releases) < CATALOG_PAGE_SIZE:
            break


def recent_tags():
    selected = {}
    for release in recent_releases():
        if not isinstance(release, dict) or release.get("draft") is not False:
            continue
        try:
            _, channel = identity(release.get("tag_name"))
        except (ValueError, TypeError):
            continue
        tag = release["tag_name"]
        if channel not in selected or canonical_order(tag.removeprefix("v")) > canonical_order(selected[channel].removeprefix("v")):
            selected[channel] = tag
    return list(selected.values())


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--destination", default=DESTINATION)
    parser.add_argument("--tag", default="")
    parser.add_argument("--public-key", type=Path, required=True)
    args = parser.parse_args()
    if args.destination != DESTINATION:
        raise ValueError("Unexpected update repository")
    for tag in [args.tag] if args.tag else recent_tags():
        publish(tag, args.public_key.read_bytes(), args.destination)


if __name__ == "__main__":
    main()

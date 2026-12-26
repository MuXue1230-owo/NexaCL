"""Retain the highest signed release per channel. No mutation unless --apply is explicit."""
import argparse
import os
import subprocess
import tempfile
from pathlib import Path

from delta import canonical_order
from delta_history import history_publisher, validate_remote_manifest
from manifest import (MANIFEST_NAME, MAXIMUM_MANIFEST_BYTES, MAXIMUM_POLICY_BYTES, POLICY_NAME,
                      release_channel, validate_update_policy)
from release_archive import (ALLOWED, archive_tag, assets, fetch_asset, gh, identifier, matches,
                             recovery, releases, root)
from sign import gpg, import_public, keyring
from verify import expected_names


def plan(rows):
    by_channel = {}
    for row in rows:
        if row.get("draft") is not False:
            continue
        tag = row.get("tag_name")
        if not isinstance(tag, str):
            raise ValueError("Missing public tag")
        version = tag.removeprefix("v")
        try:
            channel = release_channel(version)
        except ValueError:
            continue  # Independent Sidecars and non-product tags are never candidates.
        if channel == "ci":
            continue
        versions = by_channel.setdefault(channel, {})
        if version in versions or row.get("prerelease") is not (channel != "stable"):
            raise ValueError("Ambiguous version or channel")
        versions[version] = row
    result = []
    for channel, versions in by_channel.items():
        latest = max(versions, key=canonical_order)
        for version, item in versions.items():
            if version == latest:
                continue
            remaining = expected_names(version).intersection(assets(item))
            if not remaining:
                continue
            if item.get("immutable") is not False:
                raise ValueError("Superseded release is immutable")
            result.append((latest, versions[latest], version, item))
    return result


def verify_publisher(home, directory, name, signer):
    status = gpg(home, "--status-fd", "1", "--verify", str(directory / (name + ".asc")), str(directory / name))
    actual = [line.split()[2].decode("ascii") for line in status.splitlines()
              if line.startswith(b"[GNUPG:] VALIDSIG ")]
    if actual != [signer]:
        raise ValueError("Publisher verification failed")


def validate(repository, version, row, directory, *, partial=None):
    directory.mkdir()
    full = assets(row)
    packages = expected_names(version)
    remaining = packages.intersection(full)
    if remaining != packages and partial is None:
        raise ValueError("Never retire packages in favor of an incomplete version")
    metadata = [MANIFEST_NAME, "SHA256SUMS"]
    if POLICY_NAME in full or POLICY_NAME + ".asc" in full:
        metadata.append(POLICY_NAME)
    inputs = packages | set(metadata)
    if not ({name + ".asc" for name in inputs} | set(metadata)) <= set(full):
        raise ValueError("Missing verification material")
    signer, key = history_publisher(version)
    with keyring() as home:
        import_public(home, key.read_bytes(), signer)
        for name in metadata:
            for item in (name, name + ".asc"):
                limit = MAXIMUM_POLICY_BYTES if item == POLICY_NAME else MAXIMUM_MANIFEST_BYTES
                fetch_asset(repository, full[item], directory / item, limit)
            verify_publisher(home, directory, name, signer)
        validate_update_policy(directory, version)
        signed = validate_remote_manifest((directory / MANIFEST_NAME).read_bytes(), version)
        for name in sorted(packages):
            source = full[name] if name in full else partial[name]
            if not matches(source, signed[name]):
                raise ValueError("Package metadata differs from signed release")
            fetch_asset(repository, source, directory / name)
            fetch_asset(repository, full[name + ".asc"], directory / (name + ".asc"), MAXIMUM_MANIFEST_BYTES)
            verify_publisher(home, directory, name, signer)
    print(f"Verified {version} — 18 packages, signed manifest, checksums and pinned publisher {signer}", flush=True)
    return signed


def refreshed(repository, row):
    result = gh("api", f"{root(repository)}/{identifier(row)}")
    if (identifier(result) != identifier(row) or result.get("tag_name") != row.get("tag_name")
            or result.get("draft") is not row.get("draft") or result.get("prerelease") is not row.get("prerelease")):
        raise ValueError("Release changed while processing")
    return result


def upload(repository, draft, files):
    # The exact pending tag has been checked for uniqueness, draft state and version.
    for offset in range(0, len(files), 6):
        result = subprocess.run(["gh", "release", "upload", draft["tag_name"], "--repo", repository,
                                 *map(str, files[offset:offset + 6])], capture_output=True, timeout=900, check=False)
        if result.returncode:
            raise RuntimeError("Recovery upload interrupted. Existing files will not be overwritten.")


def backup(repository, version, source, draft, signed, directory):
    if draft is None:
        draft = gh("api", root(repository), "-X", "POST", "-f", "tag_name=" + archive_tag(version),
                   "-f", "target_commitish=main", "-f", f"name=Recovery only — {version}",
                   "-f", "body=Private differential history. Never publish this recovery draft.",
                   "-F", "draft=true", "-F", "prerelease=true")
    present = recovery(draft, version, complete=False)
    for name, item in present.items():
        if not matches(item, signed[name]):
            raise ValueError("Conflicting recovery asset. Nothing overwritten.")
    missing = sorted(set(signed) - set(present))
    if missing:
        upload(repository, draft, [directory / name for name in missing])
    draft = refreshed(repository, draft)
    copies = recovery(draft, version)
    # Download every copy back by asset id. Checking its remote size alone is insufficient.
    with tempfile.TemporaryDirectory(dir=directory) as tmp:
        for name, asset in copies.items():
            if not matches(asset, signed[name]):
                raise ValueError("Uploaded recovery object differs from signed package")
            path = Path(tmp) / name
            fetch_asset(repository, asset, path)
            path.unlink()
    print(f"Verified unpublished recovery for {source['tag_name']} — 18 readbacks", flush=True)
    return draft


def inventory(row):
    return {name: (a["id"], a["size"], a["digest"]) for name, a in assets(row).items()}


def retire(repository, latest, current, version, previous, draft):
    if (release_channel(version) != release_channel(latest) or canonical_order(version) >= canonical_order(latest)
            or latest != current["tag_name"].removeprefix("v") or version != previous["tag_name"].removeprefix("v")
            or current["draft"] or previous["draft"] or previous["immutable"]):
        raise ValueError("Refusing to retire a non-superseded release")
    if inventory(refreshed(repository, current)) != inventory(current):
        raise ValueError("Replacement changed after verification")
    confirmed = refreshed(repository, draft)
    copies = recovery(confirmed, version)
    if inventory(draft) != inventory(confirmed):
        raise ValueError("Recovery changed after verification")
    active = refreshed(repository, previous)
    if inventory(active) != inventory(previous) or active.get("immutable") is not False:
        raise ValueError("Source changed after verification")
    packages = expected_names(version)
    preserved = {name: item for name, item in inventory(previous).items() if name not in packages}
    old = assets(active)
    ids = {name: identifier(old[name]) for name in sorted(packages.intersection(old))}
    if any((old[name]["size"], old[name]["digest"]) != (copies[name]["size"], copies[name]["digest"]) for name in ids):
        raise ValueError("Unverified recovery content")
    for name, number in ids.items():
        gh("api", "-X", "DELETE", f"{root(repository)}/assets/{number}")
        print(f"Retired {name}", flush=True)
    if inventory(refreshed(repository, previous)) != preserved:
        raise ValueError("Post-retirement inventory mismatch")
    print(f"Kept all {len(preserved)} non-package assets of {version}", flush=True)


def run(repository, apply=False):
    root(repository)
    rows = releases(repository)
    candidates = plan(rows)
    verified = set()
    ready = []
    for latest, current, version, previous in candidates:
        drafts = [row for row in rows if row["tag_name"] == archive_tag(version)]
        if len(drafts) > 1:
            raise ValueError("Duplicate recovery drafts")
        draft = drafts[0] if drafts else None
        existing = recovery(draft, version, complete=False) if draft else None
        if latest not in verified:
            with tempfile.TemporaryDirectory() as temp:
                validate(repository, latest, current, Path(temp) / latest)
            verified.add(latest)
        with tempfile.TemporaryDirectory() as temp:
            directory = Path(temp) / version
            signed = validate(repository, version, previous, directory, partial=existing)
            if existing and any(not matches(item, signed[name]) for name, item in existing.items()):
                raise ValueError("Recovery conflicts with signed metadata")
            if apply:
                draft = backup(repository, version, previous, draft, signed, directory)
        ready.append((latest, current, version, previous, draft))
        print(f"Keep {latest}, retire {len(expected_names(version).intersection(assets(previous)))} full packages of {version}")
    if apply:
        # Every affected channel must finish verification and recovery before the first removal.
        for job in ready:
            retire(repository, *job)
    print(f"{'Applied' if apply else 'Verified only'}: {len(ready)} superseded release(s)")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--repository", choices=ALLOWED, required=True)
    parser.add_argument("--apply", action="store_true")
    args = parser.parse_args()
    if args.apply and (os.getenv("GITHUB_ACTIONS") != "true" or os.getenv("GITHUB_REPOSITORY") != args.repository):
        parser.error("Public asset changes require the owning repository's CI")
    run(args.repository, args.apply)

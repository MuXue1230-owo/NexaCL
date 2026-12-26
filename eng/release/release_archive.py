"""Pinned GitHub release I/O for private recovery drafts and differential builds."""
import json
import re
import subprocess
from pathlib import Path

from delta import MAX_PACKAGE, digest
from manifest import release_channel, unique_object
from metadata import LAUNCHER_REPOSITORY, UPDATE_REPOSITORY
from verify import expected_names

ALLOWED = (LAUNCHER_REPOSITORY, UPDATE_REPOSITORY)
MAX_PAGES = 50
PAGE_SIZE = 10


def root(repository):
    if repository not in ALLOWED:
        raise ValueError("Unexpected distribution repository")
    return f"repos/{repository}/releases"


def identifier(row):
    value = row.get("id")
    if type(value) is not int or value <= 0:
        raise ValueError("Missing numeric GitHub identity")
    return value


def gh(*args, output=None):
    # gh handles cross-host download redirects. Never pass an Authorization
    # header to the object store or log URLs with temporary query strings.
    result = subprocess.run(["gh", *args], stdout=output or subprocess.PIPE, stderr=subprocess.PIPE,
                            timeout=600, check=False)
    if result.returncode:
        raise RuntimeError(f"GitHub {args[0]} request failed ({result.returncode})")
    if output is None and result.stdout:
        if len(result.stdout) > 8 * 1024**2:
            raise ValueError("GitHub metadata exceeded the response budget")
        return json.loads(result.stdout, object_pairs_hook=unique_object)


def releases(repository):
    result = []
    seen = set()
    for page in range(1, MAX_PAGES + 1):
        rows = gh("api", f"{root(repository)}?per_page={PAGE_SIZE}&page={page}")
        if not isinstance(rows, list) or len(rows) > PAGE_SIZE:
            raise ValueError("Invalid release catalog")
        for row in rows:
            if not isinstance(row, dict) or identifier(row) in seen or type(row.get("draft")) is not bool:
                raise ValueError("Duplicate or malformed release")
            seen.add(row["id"])
            result.append(row)
        if len(rows) < PAGE_SIZE:
            return result
    raise ValueError("Refusing to infer newest versions from an incomplete release catalog")


def archive_tag(version):
    if release_channel(version) == "ci":
        raise ValueError("CI builds have no public recovery archive")
    return "recovery-v" + version


def assets(row):
    items = row.get("assets")
    if not isinstance(items, list) or len(items) > 256:
        raise ValueError("Invalid release inventory")
    index, ids = {}, set()
    for item in items:
        name = item.get("name")
        if (not isinstance(name, str) or not re.fullmatch(r"[A-Za-z0-9][A-Za-z0-9._-]{0,239}", name)
                or name in index or identifier(item) in ids or item.get("state") != "uploaded"
                or type(item.get("size")) is not int or not 0 < item["size"] <= MAX_PACKAGE
                or not re.fullmatch(r"sha256:[a-f0-9]{64}", item.get("digest") or "")):
            raise ValueError("Ambiguous or incomplete GitHub asset")
        index[name] = item
        ids.add(item["id"])
    return index


def recovery(row, version, complete=True):
    if (row.get("draft") is not True or row.get("tag_name") != archive_tag(version)
            or row.get("published_at") is not None or row.get("name") != f"Recovery only — {version}"):
        raise ValueError("Recovery must remain an unpublished, version-specific draft")
    files = assets(row)
    expected = expected_names(version)
    if not set(files) <= expected or (complete and set(files) != expected):
        raise ValueError("Recovery package set mismatch")
    return files


def matches(asset, record):
    return asset["size"] == record["size"] and asset["digest"] == "sha256:" + record["sha256"]


def fetch_asset(repository, item, output: Path, maximum=MAX_PACKAGE):
    if item["size"] > maximum or item["name"] != output.name:
        raise ValueError("Asset identity or size exceeded the download budget")
    with output.open("xb") as stream:
        gh("api", f"{root(repository)}/assets/{identifier(item)}", "-H", "Accept: application/octet-stream",
           output=stream)
    if output.stat().st_size != item["size"] or "sha256:" + digest(output) != item["digest"]:
        raise ValueError("GitHub asset readback digest mismatch")


def fetch_recovery(repository, version, output, signed):
    # Draft discovery requires write access to this specific repository.
    if repository != LAUNCHER_REPOSITORY:
        raise ValueError("Recovery downloads belong to the launcher publisher")
    rows = [row for row in releases(repository) if row.get("tag_name") == archive_tag(version)]
    if len(rows) != 1:
        raise ValueError("Expected exactly one source recovery draft")
    files = recovery(rows[0], version)
    if set(signed) != set(files) or not all(matches(files[name], item) for name, item in signed.items()):
        raise ValueError("Recovery does not match the signed historical manifest")
    fetch_asset(repository, files[output.name], output)

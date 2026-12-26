"""Reject incomplete release sets before anything is attached to a GitHub release."""
from sidecar_catalog import catalog_names
import argparse
import hashlib
from pathlib import Path

FORMATS = {"win": ("setup.exe", "msi", "portable.zip"),
           "linux": ("deb", "rpm", "AppImage", "portable.tar.gz"),
           "osx": ("dmg", "portable.tar.gz")}


def expected_names(version):
    return {f"Nexa-{version}-{platform}-{arch}.{extension}"
            for platform, extensions in FORMATS.items() for arch in ("x64", "arm64") for extension in extensions}


def verify(directory, version, *, required_update=False):
    from manifest import MANIFEST_NAME, POLICY_NAME, release_channel, write_manifest, update_policy_bytes
    from delta import validate_index
    release_channel(version)
    expected = expected_names(version) | catalog_names(directory, version) | validate_index(directory, version)
    if any(not path.is_file() for path in directory.iterdir()):
        raise ValueError("Distribution contains a non-file entry")
    generated = {"SHA256SUMS", MANIFEST_NAME}
    if required_update:
        generated.add(POLICY_NAME)
    actual = {path.name for path in directory.iterdir() if path.name not in generated}
    if actual != expected:
        raise ValueError(f"Package set mismatch: missing={sorted(expected - actual)}, unexpected={sorted(actual - expected)}")
    write_manifest(directory, version)
    if required_update:
        path = directory / POLICY_NAME
        if path.is_symlink():
            raise ValueError("Update policy must be a regular file")
        path.write_bytes(update_policy_bytes(directory, version))
        expected.add(POLICY_NAME)
    checksums = []
    for name in sorted(expected):
        path = directory / name
        if path.stat().st_size == 0:
            raise ValueError(f"Empty package: {name}")
        with path.open("rb") as stream:
            digest = hashlib.file_digest(stream, "sha256").hexdigest()
        checksums.append(f"{digest}  {name}\n")
    (directory / "SHA256SUMS").write_text("".join(checksums), encoding="utf-8")


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("directory", type=Path)
    parser.add_argument("version")
    args = parser.parse_args()
    verify(args.directory, args.version)

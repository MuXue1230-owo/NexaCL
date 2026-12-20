"""Fail if a public payload still contains a resource credential input or test canary.

Only public markers are checked. Never look up a credential, parse an embedded
certificate, dump matching bytes, or include a path supplied by the artifact.
"""
import argparse
from pathlib import Path

SENTINEL = "NX_PUBLIC_CATALOG_TEST_ONLY_b716b5e478bb"
MARKERS = ("NexaCurseForgeApiKey", "CURSEFORGE_API_KEY", "--validate-resource-credentials", "NEXACL_RESOURCE_CATALOG", SENTINEL)
PATTERNS = tuple(value.encode(codec) for value in MARKERS for codec in ("utf-8", "utf-16le", "utf-16be"))
OVERLAP = max(map(len, PATTERNS)) - 1


def check_payload(root):
    root = Path(root)
    if not root.is_dir() or root.is_symlink():
        raise ValueError("Missing public launcher payload.")
    launcher = False
    checked = 0
    for path in root.rglob("*"):
        if path.is_symlink():
            if not path.resolve(strict=True).is_relative_to(root.resolve()):
                raise ValueError("External link in launcher payload.")
            continue
        if not path.is_file():
            continue
        name = path.name.casefold()
        if path.suffix.casefold() in (".p12", ".pfx"):
            raise ValueError("Standalone credential container in launcher payload.")
        if name in ("nexa.desktop", "nexa.desktop.exe", "nexa.desktop.dll"):
            launcher = True
        checked += 1
        with path.open("rb") as stream:
            tail = b""
            while chunk := stream.read(1024 * 1024):
                data = tail + chunk
                if any(pattern in data for pattern in PATTERNS):
                    raise ValueError("Forbidden legacy resource credential marker in public payload.")
                tail = data[-OVERLAP:]
    if not launcher:
        raise ValueError("No launcher binary checked.")
    return checked


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("payload", type=Path)
    try:
        print(f"Verified {check_payload(parser.parse_args().payload)} public launcher payload files.")
    except (ValueError, OSError):
        raise SystemExit("Public launcher resource credential isolation check failed.") from None

"""Derive product identity from Git refs and preserve maintainer-written release notes."""
import argparse
import json
import os
import re
import subprocess
from pathlib import Path

from release_notes import require_notes

LAUNCHER_REPOSITORY = "MuXue1230-owo/NexaCL"
UPDATE_REPOSITORY = "MuXue1230-owo/NexaCL-Update"

TAG = re.compile(r"v?((0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*))(?:\.(alpha|beta)\.([1-9]\d*)|\.ci\.([0-9a-f]{6}))?$")


def identity(ref, sha):
    if not re.fullmatch(r"[0-9a-f]{40}(?:[0-9a-f]{24})?", sha):
        raise ValueError("Expected a full Git commit hash")
    if not ref.startswith("refs/tags/"):
        return dict(version=f"2.0.0.ci.{sha[:6]}", prefix="2.0.0", channel="ci", sequence="1", commit=sha[:6], release="false")
    match = TAG.fullmatch(ref.removeprefix("refs/tags/"))
    if not match:
        raise ValueError("Tag must use the canonical dotted XSR version")
    prefix, _, _, _, channel, sequence, commit = match.groups()
    if commit and commit != sha[:6]:
        raise ValueError("CI tag suffix must match the tagged commit")
    return dict(version=ref.removeprefix("refs/tags/").removeprefix("v"), prefix=prefix,
                channel=channel or ("ci" if commit else "stable"), sequence=sequence or "1",
                commit=sha[:6], release="true")


def git(*args):
    return subprocess.check_output(["git", *args], encoding="utf-8").strip()


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--ref", default=os.environ.get("GITHUB_REF", ""))
    parser.add_argument("--sha", default=os.environ.get("GITHUB_SHA", ""))
    parser.add_argument("--output", type=Path, required=True)
    parser.add_argument("--release-notes-file", type=Path,
                        help="non-empty human-written GitHub Release body; required for tags")
    args = parser.parse_args()
    sha = git("rev-parse", f"{args.sha}^{{commit}}")
    data = identity(args.ref, sha)
    if data["release"] == "true":
        if args.release_notes_file is None:
            parser.error("tag builds require --release-notes-file; automatic Git logs are disabled")
        body = require_notes(args.release_notes_file.read_text(encoding="utf-8"))
    else:
        # Branch artifacts are not releases and must not fabricate public release notes.
        body = "CI build only. Release notes are maintained manually in GitHub Release.\n"
    args.output.mkdir(parents=True, exist_ok=True)
    (args.output / "metadata.json").write_text(json.dumps(data, indent=2), encoding="utf-8")
    (args.output / "CHANGELOG.md").write_text(body, encoding="utf-8")
    (args.output / "RELEASE.md").write_text(body, encoding="utf-8")
    if output := os.environ.get("GITHUB_OUTPUT"):
        with open(output, "a", encoding="utf-8") as stream:
            for key, value in data.items():
                stream.write(f"{key}={value}\n")


if __name__ == "__main__":
    main()

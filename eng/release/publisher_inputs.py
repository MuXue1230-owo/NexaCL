"""Check publisher input presence and immutable component revisions before allocating runners."""
import os
from pathlib import Path
import sys

from sidecar_sources import ROOT, source_locks

# The metadata job receives booleans, never credentials or private material.
INPUTS = ("MARKET_SIDECAR_READ_TOKEN", "GPG_PRIVATE_KEY", "GPG_PASSPHRASE",
          "NEXA_SHELL_SIGNING_PFX_BASE64", "NEXA_SHELL_SIGNING_PFX_PASSWORD",
          "CLIENT_ID", "CURSEFORGE_API_KEY", "PCLN_API_CLIENT_PFX_BASE64")


def missing_inputs(env, root=ROOT):
    missing = [key for key in INPUTS if env.get("HAS_" + key) != "true"]
    source_locks(root)
    return missing


def check(env, root=ROOT):
    missing = missing_inputs(env, root)
    if not missing:
        return 0
    reason = ", ".join(missing)
    if (env.get("GITHUB_EVENT_NAME") == "push" and env.get("GITHUB_REF", "").startswith("refs/heads/")
            and env.get("GITHUB_REPOSITORY") != "Nexa-MC/NexaCL"):
        with Path(env["GITHUB_OUTPUT"]).open("a", encoding="utf-8") as outputs:
            print("source_only=true", file=outputs)
        print("::notice::Source and metadata checks only. Packaging inputs pending: " + reason)
        return 0
    print("::error::Packaging requires " + reason)
    return 1


if __name__ == "__main__":
    sys.exit(check(os.environ))

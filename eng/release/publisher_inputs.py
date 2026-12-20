"""Check publisher inputs without logging values or passing credentials to preflight."""
import argparse
import os
from pathlib import Path
import sys

from sidecar_sources import ROOT, source_locks

# The metadata job receives booleans. Only the packaging job sees the selected IDs.
OAUTH = {"CLIENT_ID": "NexaMicrosoftClientId", "LITTLESKIN_CLIENT_ID": "NexaLittleSkinClientId"}
INPUTS = ("MARKET_SIDECAR_READ_TOKEN", "GPG_PRIVATE_KEY", "GPG_PASSPHRASE",
          "NEXA_SHELL_SIGNING_PFX_BASE64", "NEXA_SHELL_SIGNING_PFX_PASSWORD",
          *OAUTH, "CURSEFORGE_API_KEY", "PCLN_API_CLIENT_PFX_BASE64")


def missing_inputs(env, root=ROOT):
    source_locks(root)
    return [key for key in INPUTS if env.get("HAS_" + key) != "true"]


def require_oauth(env):
    for name, prop in OAUTH.items():
        value = env.get(prop, "")
        if not value.strip() or value != value.strip() or any(c in value for c in "\r\n\x00"):
            print(f"::error::Packaging requires a non-empty, single-line {name}.")
            return 1
    return 0


def check(env, root=ROOT):
    missing = missing_inputs(env, root)
    if not any(name in missing for name in OAUTH):
        print("::notice::OAuth preflight passed for Microsoft (CLIENT_ID) and LittleSkin (LITTLESKIN_CLIENT_ID).")
    if env.get("GITHUB_EVENT_NAME") == "push" and env.get("GITHUB_REF", "").startswith("refs/heads/"):
        # A complete configuration must never make a branch push upload a client with the API PFX.
        with Path(env["GITHUB_OUTPUT"]).open("a", encoding="utf-8") as outputs:
            print("source_only=true", file=outputs)
        if missing:
            print("::notice::Branch preflight only. Packaging inputs pending: " + ", ".join(missing))
        else:
            print("::notice::All required publisher inputs are present. Branch preflight only.")
        return 0
    if missing:
        print("::error::Packaging requires " + ", ".join(missing))
        return 1
    return 0


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--oauth", action="store_true", help="Check resolved OAuth IDs on a packaging runner")
    args = parser.parse_args()
    sys.exit(require_oauth(os.environ) if args.oauth else check(os.environ))

"""Check publisher input presence and immutable component revisions before allocating runners."""
import json
import os
from pathlib import Path
import sys

from independent_sidecars import ROOT, reviewed_locks
from market_ci import source_lock
from manifest import unique_object

# The metadata job receives booleans, never credentials or private material.
INPUTS = ("MARKET_SIDECAR_READ_TOKEN", "GPG_PRIVATE_KEY", "GPG_PASSPHRASE",
          "NEXA_SHELL_SIGNING_PFX_BASE64", "NEXA_SHELL_SIGNING_PFX_PASSWORD",
          "CLIENT_ID", "CURSEFORGE_API_KEY", "PCLN_API_CLIENT_PFX_BASE64")
PLUGIN = "Nexa.Plugin.Sidecar"
PLUGIN_REPO = "Nexa-MC/PluginSidecar"


def missing_inputs(env, root=ROOT):
    missing = [key for key in INPUTS if env.get("HAS_" + key) != "true"]
    release = root / "eng/release"
    source_lock(release / "market-sidecar-source.lock.json")
    expected = json.loads((release / "plugin-sidecar-source.lock.json").read_text(encoding="utf-8"),
                          object_pairs_hook=unique_object)
    keys = {"repository", "commit", "hostReference", "runtimeVersion", "minimumHostVersion"}
    if set(expected) != keys or expected["repository"] != PLUGIN_REPO:
        raise ValueError("Unexpected plugin source record")
    locks = dict(reviewed_locks(root, market_from_source=True))
    lock = locks.get(PLUGIN)
    if (not lock or any(lock.get(key) != expected[key] for key in keys)
            or lock.get("inputRepository") != PLUGIN_REPO
            or lock.get("inputRelease") != "plugin-inputs-" + expected["commit"][:12]):
        missing.append("plugin-sidecar.lock.json (six matching verified images)")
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

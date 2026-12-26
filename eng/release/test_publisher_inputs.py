import contextlib
from verify_public_catalog import SENTINEL, check_payload
import io
import json
import tempfile
import unittest
from pathlib import Path
from publisher_inputs import ROOT, INPUTS, OAUTH, check, missing_inputs, require_oauth


class PublisherInputs(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.root = Path(tmp.name)
        self.dest = self.root / "eng/release"
        self.dest.mkdir(parents=True)
        source = ROOT / "eng/release"
        for name in ("market-sidecar-source.lock.json", "plugin-sidecar-source.lock.json"):
            (self.dest / name).write_bytes((source / name).read_bytes())
        self.lock = json.loads((source / "plugin-sidecar-source.lock.json").read_text())
        self.output = self.root / "output"
        self.env = {"GITHUB_REPOSITORY": "MuXue1230-owo/NexaCL", "GITHUB_EVENT_NAME": "push",
                    "GITHUB_OUTPUT": str(self.output), "GITHUB_REF": "refs/heads/main",
                    **{"HAS_" + key: "true" for key in INPUTS}}

    def write_lock(self):
        (self.dest / "plugin-sidecar-source.lock.json").write_text(json.dumps(self.lock))

    def result(self, **changes):
        with contextlib.redirect_stdout(io.StringIO()) as capture:
            result = check({**self.env, **changes}, self.root)
        return result, capture.getvalue()

    def test_preflight_and_packaging_resolve_the_same_oauth_inputs(self):
        workflow = (ROOT / ".github/workflows/launcher-build.yml").read_text()
        package = (ROOT / ".github/workflows/launcher-package.yml").read_text()
        flags = workflow.split("id: inputs", 1)[1].split("run: python eng/release/publisher_inputs.py", 1)[0]
        passed = workflow.split("    uses: ./.github/workflows/launcher-package.yml", 1)[1].split("  distribution:", 1)[0]
        aliases = {"CLIENT_ID": ("PCL_MS_CLIENT_ID", "MS_CLIENT_ID", "CLIENT_ID"),
                   "LITTLESKIN_CLIENT_ID": ("PCL_LITTLESKIN_CLIENT_ID", "LITTLESKIN_CLIENT_ID")}
        for name, names in aliases.items():
            expression = " || ".join(f"{source}.{alias}" for source in ("secrets", "vars") for alias in names)
            self.assertIn("HAS_" + name + ": ${{ (" + expression + ") != '' }}", flags)
            self.assertIn("      " + name + ": ${{ " + expression + " }}", passed)
            self.assertIn("      " + name + ":\n        required: true", package)
            self.assertEqual(3, package.count(OAUTH[name] + ": ${{ secrets." + name + " }}"))
            self.assertNotIn("-p:" + OAUTH[name], package)
        for name in set(INPUTS) - aliases.keys():
            self.assertIn("HAS_" + name + ": ${{ secrets." + name + " != '' }}", flags)
            self.assertIn("      " + name + ": ${{ secrets." + name + " }}", passed)
            self.assertNotIn("vars." + name, workflow + package)
        self.assertNotIn("vars.", package)
        self.assertNotIn("secrets: inherit", workflow)
        self.assertLess(package.index("publisher_inputs.py --oauth"), package.index("Restore Cloudflare API identity"))
        self.assertIn("workflow_call:", package)
        self.assertNotIn("workflow_dispatch:", package)
        self.assertNotIn("api-client.pfx", workflow)

    def test_branch_with_complete_inputs_only_reports_readiness(self):
        result, message = self.result()
        self.assertEqual(0, result)
        self.assertIn("All required publisher inputs are present", message)
        self.assertIn("LITTLESKIN_CLIENT_ID", message)
        self.assertEqual("source_only=true\n", self.output.read_text())
        workflow = (ROOT / ".github/workflows/launcher-build.yml").read_text()
        self.assertEqual(2, workflow.count("github.event_name != 'push' || github.ref_type == 'tag'"))
        self.assertIn("if: steps.inputs.outputs.source_only != 'true'", workflow)

    def test_resolved_msbuild_inputs_are_required_and_never_logged(self):
        sample = {"NexaMicrosoftClientId": "microsoft-fixture", "NexaLittleSkinClientId": "skin-fixture"}
        with contextlib.redirect_stdout(io.StringIO()) as capture:
            self.assertEqual(0, require_oauth(sample))
        self.assertEqual("", capture.getvalue())
        for name, prop in OAUTH.items():
            for invalid in ("", "  ", "injected\nvalue", "fixture\r", " fixture", "fixture\x00"):
                with self.subTest(name=name), contextlib.redirect_stdout(io.StringIO()) as capture:
                    self.assertEqual(1, require_oauth({**sample, prop: invalid}))
                self.assertIn(name, capture.getvalue())
                self.assertNotIn("fixture", capture.getvalue())
                self.assertNotIn("injected", capture.getvalue())

    def test_complete_manual_and_tag_inputs_allow_packaging(self):
        for event, ref in [("workflow_dispatch", "refs/heads/main"), ("push", "refs/tags/v2.0.0.alpha.35")]:
            result, message = self.result(GITHUB_EVENT_NAME=event, GITHUB_REF=ref)
            self.assertEqual(0, result)
            self.assertNotIn("pending", message)
            self.assertFalse(self.output.exists())

    def test_partial_setup_reports_all_missing_inputs_only_on_branch_pushes(self):
        result, message = self.result(HAS_MARKET_SIDECAR_READ_TOKEN="false", HAS_CURSEFORGE_API_KEY="false")
        self.assertEqual(0, result)
        self.assertIn("MARKET_SIDECAR_READ_TOKEN", message)
        self.assertNotIn("CURSEFORGE_API_KEY", message)
        self.assertEqual("source_only=true\n", self.output.read_text())

    def test_no_provider_credentials_are_inputs_or_workflow_values(self):
        self.assertNotIn("CURSEFORGE_API_KEY", INPUTS)
        for event in ("push", "workflow_dispatch", "release"):
            result, message = self.result(GITHUB_EVENT_NAME=event, GITHUB_REF="refs/tags/v2.0.0.alpha.35",
                                          HAS_CURSEFORGE_API_KEY="false")
            self.assertEqual(0, result)
            self.assertNotIn("CURSEFORGE", message)
        workflows = {path.name: path.read_text(encoding="utf-8")
                     for path in (ROOT / ".github/workflows").iterdir() if path.suffix in (".yml", ".yaml")}
        payload_checks = {"launcher-package.yml", "xsr-ci.yml"}
        for name, workflow in workflows.items():
            self.assertNotRegex(workflow, r"(?i)curse_?forge_?api_?key|validate-resource-credentials", name)
            if any(marker in workflow for marker in ("eng/release/publish_launcher.py",
                                                      "dotnet publish src/app/Nexa.Desktop/",
                                                      "Nexa.Desktop/Assets/api-client.pfx")):
                payload_checks.add(name)
        for name in sorted(payload_checks):
            self.assertIn(name, workflows)
            self.assertIn("verify_public_catalog.py", workflows[name], name)
        for path in ["Nexa.Desktop.csproj", "Program.cs"]:
            self.assertNotIn("NexaCurseForgeApiKey", (ROOT / "src/app/Nexa.Desktop" / path).read_text(encoding="utf-8"))

    def test_credential_detector_rejects_injected_canaries_even_across_read_boundaries(self):
        with self.assertRaises(ValueError):
            check_payload(self.root)
        (self.root / "Nexa.Desktop").write_bytes(b"launcher")
        ui = self.root / "nexa-ui.dll"
        ui.write_bytes(b"safe")
        self.assertGreaterEqual(check_payload(self.root), 2)
        for encoding in ("utf-8", "utf-16le", "utf-16be"):
            for value in (SENTINEL, "NexaCurseForgeApiKey", "CURSEFORGE_API_KEY", "NEXACL_RESOURCE_CATALOG"):
                ui.write_bytes(b"-" * (1024 * 1024 - 6) + value.encode(encoding))
                with self.assertRaises(ValueError) as failure:
                    check_payload(self.root)
                self.assertNotIn(value, str(failure.exception))

    def test_final_payload_includes_extensionless_files_and_rejects_loose_credentials(self):
        (self.root / "Nexa.Desktop").write_bytes(b"launcher")
        for name, data in [("nexa-ui", SENTINEL.encode()), ("settings.ini", b"CURSEFORGE_API_KEY"),
                           ("api-client.pfx", b"test"), ("test.P12", b"test")]:
            with self.subTest(name=name):
                path = self.root / name
                path.write_bytes(data)
                with self.assertRaises(ValueError):
                    check_payload(self.root)
                path.unlink()
        workflow = (ROOT / ".github/workflows/launcher-package.yml").read_text(encoding="utf-8")
        self.assertLess(workflow.index("independent_sidecars.py stage"), workflow.index("verify_public_catalog.py"))
        self.assertLess(workflow.index("verify_public_catalog.py"), workflow.index("Build native installers"))

    def test_tag_release_and_manual_packaging_never_fall_back(self):
        for event, ref in [("push", "refs/tags/v2.0.0.alpha.35"), ("release", "refs/tags/2.0.0.alpha.35"),
                           ("workflow_dispatch", "refs/heads/main")]:
            for name in INPUTS:
                with self.subTest(event=event, name=name):
                    result, message = self.result(GITHUB_EVENT_NAME=event, GITHUB_REF=ref, **{"HAS_" + name: "false"})
                    self.assertEqual(1, result)
                    self.assertIn(name, message)
                    self.assertFalse(self.output.exists())

    def test_littleskin_missing_on_branch_is_reported(self):
        result, message = self.result(HAS_LITTLESKIN_CLIENT_ID="false")
        self.assertEqual(0, result)
        self.assertIn("Packaging inputs pending: LITTLESKIN_CLIENT_ID", message)
        self.assertNotIn("OAuth preflight passed", message)
        self.assertEqual("source_only=true\n", self.output.read_text())

    def test_preflight_requires_both_source_locks_with_one_abi(self):
        self.assertEqual([], missing_inputs(self.env, self.root))
        for key, value in (("commit", "1" * 40), ("hostReference", "2" * 64),
                           ("runtimeVersion", "preview"), ("minimumHostVersion", "latest"),
                           ("repository", "unauthorized/images")):
            with self.subTest(key=key):
                original = self.lock[key]
                self.lock[key] = value
                self.write_lock()
                with self.assertRaises(ValueError):
                    self.result(GITHUB_EVENT_NAME="workflow_dispatch")
                self.lock[key] = original
        (self.dest / "plugin-sidecar-source.lock.json").unlink()
        with self.assertRaises(ValueError):
            self.result()

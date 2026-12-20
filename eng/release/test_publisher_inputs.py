import contextlib
import io
import json
import tempfile
import unittest
from pathlib import Path
from publisher_inputs import ROOT, INPUTS, check, missing_inputs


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
        self.lock = json.loads((source / "plugin-sidecar.lock.json").read_text())
        self.lock.update(json.loads((source / "plugin-sidecar-source.lock.json").read_text()))
        self.lock["inputRelease"] = "plugin-inputs-" + self.lock["commit"][:12]
        self.write_lock()
        self.output = self.root / "output"
        self.env = {"GITHUB_REPOSITORY": "MuXue1230-owo/NexaCL", "GITHUB_EVENT_NAME": "push",
                    "GITHUB_OUTPUT": str(self.output), "GITHUB_REF": "refs/heads/main",
                    **{"HAS_" + key: "true" for key in INPUTS}}

    def write_lock(self):
        (self.dest / "plugin-sidecar.lock.json").write_text(json.dumps(self.lock))

    def result(self, **changes):
        with contextlib.redirect_stdout(io.StringIO()) as capture:
            result = check({**self.env, **changes}, self.root)
        return result, capture.getvalue()

    def test_preflight_only_receives_secret_presence_flags(self):
        workflow = (ROOT / ".github/workflows/launcher-build.yml").read_text()
        flags = workflow.split("id: inputs", 1)[1].split("run: python eng/release/publisher_inputs.py", 1)[0]
        for key in INPUTS:
            self.assertIn("HAS_" + key + ": ${{ secrets." + key + " != ''", flags)
        for alias in ("MS_CLIENT_ID", "PCL_MS_CLIENT_ID"):
            self.assertIn("secrets." + alias + " != ''", flags)
        self.assertEqual((0, ""), self.result())
        self.assertFalse(self.output.exists())

    def test_partial_setup_reports_all_missing_inputs_only_on_branch_pushes(self):
        result, message = self.result(HAS_MARKET_SIDECAR_READ_TOKEN="false", HAS_CURSEFORGE_API_KEY="false")
        self.assertEqual(0, result)
        self.assertIn("MARKET_SIDECAR_READ_TOKEN", message)
        self.assertIn("CURSEFORGE_API_KEY", message)
        self.assertEqual("source_only=true\n", self.output.read_text())

    def test_tag_release_and_manual_packaging_never_fall_back(self):
        for event, ref in [("push", "refs/tags/v2.0.0.alpha.35"), ("release", "refs/tags/2.0.0.alpha.35"),
                           ("workflow_dispatch", "refs/heads/main")]:
            for name in INPUTS:
                with self.subTest(event=event, name=name):
                    result, message = self.result(GITHUB_EVENT_NAME=event, GITHUB_REF=ref, **{"HAS_" + name: "false"})
                    self.assertEqual(1, result)
                    self.assertIn(name, message)
                    self.assertFalse(self.output.exists())

    def test_worker_source_must_agree_with_the_reviewed_artifacts(self):
        self.assertEqual([], missing_inputs(self.env, self.root))
        for key, value in (("commit", "1" * 40), ("hostReference", "2" * 40),
                           ("runtimeVersion", "0.0.1"), ("minimumHostVersion", "2.0.0.alpha.1"),
                           ("inputRelease", "older"), ("inputRepository", "unauthorized/images")):
            with self.subTest(key=key):
                original = self.lock[key]
                self.lock[key] = value
                self.write_lock()
                self.assertEqual(1, self.result(GITHUB_EVENT_NAME="workflow_dispatch")[0])
                self.lock[key] = original
        (self.dest / "plugin-sidecar.lock.json").unlink()
        self.assertEqual(1, self.result(GITHUB_EVENT_NAME="workflow_dispatch")[0])

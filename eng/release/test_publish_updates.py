import hashlib
import json
import shutil
import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch

import publish_updates
from delta import INDEX_NAME, delta_name
from manifest import MANIFEST_NAME, POLICY_NAME
from sidecar_catalog import PACKAGES, RIDS
from sign import gpg, keyring, sign_distribution, verify_signatures
from verify import expected_names


class UpdateRepositoryRoutingTests(unittest.TestCase):
    def test_complete_signed_history_fits_source_and_draft_budgets(self):
        version = "2.0.0.alpha.41"
        tag = "v" + version
        payloads = expected_names(version) | {MANIFEST_NAME, "SHA256SUMS", INDEX_NAME}
        for rid in RIDS:
            payloads.add(f"Nexa-Sidecars-{rid}.json")
            payloads.update(f"{package}-{rid}.nsc" for package in PACKAGES)
            payloads.update(delta_name(version, rid, f"2.0.0.alpha.{n}") for n in range(36, 41))
        draft = json.dumps({"tagName": tag, "databaseId": 42, "isDraft": True})
        prefix = f"https://github.com/{publish_updates.SOURCE}/releases/download/{tag}/"
        digest = "sha256:" + hashlib.sha256(b"x").hexdigest()
        with tempfile.TemporaryDirectory() as temp, patch.object(publish_updates, "gh", return_value=draft):
            for required, count in [(False, 138), (True, 140)]:
                documents = payloads | ({POLICY_NAME} if required else set())
                names = documents | {name + ".asc" for name in documents}
                self.assertEqual(count, len(names))
                files = [Path(temp) / name for name in sorted(names)]
                for path in files:
                    path.write_bytes(b"x")
                rows = [dict(name=p.name, state="uploaded", size=1, digest=digest,
                             browser_download_url=prefix + p.name) for p in files]
                self.assertEqual(names, set(publish_updates.assets_for({"assets": rows}, tag)))
                with patch.object(publish_updates, "api", side_effect=[rows[:100], rows[100:]]):
                    publish_updates.verify_draft_assets(tag, files)
            extra = Path(temp) / "extra"
            extra.write_bytes(b"x")
            rows.append(dict(rows[0], name=extra.name, browser_download_url=prefix + extra.name))
            with self.assertRaisesRegex(ValueError, "too large"):
                publish_updates.assets_for({"assets": rows}, tag)
            with self.assertRaisesRegex(ValueError, "Invalid verified asset count"):
                publish_updates.verify_draft_assets(tag, files + [extra])

    def test_schedule_limits_each_page_and_selects_latest_across_three_pages(self):
        # Synthetic asset metadata exceeds 4 MiB as a single response.
        assets = [{"name": "fixture", "uploader": {"metadata": "x" * 1200}}] * 120
        rows = [dict(tag_name=f"v2.0.0.alpha.{n}", draft=False, assets=assets) for n in range(36, 66)]
        rows[4]["tag_name"] = "v2.0.0.beta.1"
        rows[18]["tag_name"] = "v2.0.0"
        self.assertGreater(len(json.dumps(rows)), 4 * 1024**2)
        pages = [json.dumps(rows[n:n + 10]) for n in range(0, 30, 10)]
        with patch.object(publish_updates, "gh", side_effect=pages) as read:
            self.assertEqual(["v2.0.0.alpha.65", "v2.0.0.beta.1", "v2.0.0"], publish_updates.recent_tags())
            self.assertEqual([("api", f"repos/{publish_updates.SOURCE}/releases?per_page=10&page={n}")
                              for n in range(1, 4)], [c.args for c in read.call_args_list])
        with patch.object(publish_updates, "api", side_effect=[rows[:10], rows[10:11]]) as read:
            self.assertEqual(["v2.0.0.alpha.46", "v2.0.0.beta.1"], publish_updates.recent_tags())
            self.assertEqual(2, read.call_count)
        for invalid in (rows[:11], {}):
            with patch.object(publish_updates, "api", side_effect=[rows[:10], invalid]), self.assertRaises(ValueError):
                publish_updates.recent_tags()
        with patch.object(publish_updates, "gh", return_value='["' + "测" * 1_400_000 + '"]'):
            with self.assertRaisesRegex(ValueError, "exceeds its budget"):
                publish_updates.recent_tags()

    def test_mismatched_or_published_draft_is_rejected_before_listing_assets(self):
        tag = "v2.0.0.alpha.36"
        draft = dict(tagName=tag, isDraft=True, databaseId=42)
        with patch.object(publish_updates, "api") as read:
            for result in (dict(draft, isDraft=False), dict(draft, tagName="v2.0.0.alpha.35"),
                           dict(draft, databaseId=True), None):
                with patch.object(publish_updates, "gh", return_value=json.dumps(result)):
                    with self.assertRaisesRegex(ValueError, "Unexpected destination draft"):
                        publish_updates.verify_draft_assets(tag, [])
            read.assert_not_called()

    def test_full_and_partial_pages_are_checked_by_name_size_and_digest(self):
        tag = "v2.0.0.alpha.36"
        draft = json.dumps({"tagName": tag, "databaseId": 42, "isDraft": True})
        with tempfile.TemporaryDirectory() as temp, patch.object(publish_updates, "gh", return_value=draft):
            files = [Path(temp) / f"package-{i}" for i in range(102)]
            for path in files:
                path.write_bytes(b"verified")
            digest = "sha256:" + hashlib.sha256(b"verified").hexdigest()
            rows = [dict(name=p.name, state="uploaded", size=8, digest=digest) for p in reversed(files)]
            with patch.object(publish_updates, "api", side_effect=[rows[:100], rows[100:]]) as read:
                publish_updates.verify_draft_assets(tag, files)
                self.assertEqual([f"repos/{publish_updates.DESTINATION}/releases/42/assets?per_page=100&page={n}"
                                  for n in (1, 2)], [c.args[0] for c in read.call_args_list])
            for tail in ([], rows[100:101], [rows[0], rows[-1]], [rows[-2], dict(rows[-1], digest="sha256:" + "a" * 64)],
                         [rows[-2], dict(rows[-1], state="starter")], [rows[-2], dict(rows[-1], digest=None)]):
                with patch.object(publish_updates, "api", side_effect=[rows[:100], tail]), self.assertRaises(ValueError):
                    publish_updates.verify_draft_assets(tag, files)
            with patch.object(publish_updates, "api", side_effect=[rows[:100], []]) as read:
                publish_updates.verify_draft_assets(tag, files[2:])
                self.assertEqual(2, read.call_count)

    def test_workflow_and_publisher_target_the_same_independent_repository(self):
        self.assertEqual("MuXue1230-owo/NexaCL", publish_updates.SOURCE)
        self.assertEqual("MuXue1230-owo/NexaCL-Update", publish_updates.DESTINATION)
        template = Path(__file__).parent / "updates-repository" / ".github" / "workflows" / "publish.yml"
        workflow = template.read_text(encoding="utf-8")
        self.assertIn(f"if: github.repository == '{publish_updates.DESTINATION}'", workflow)
        self.assertIn(f"repository: {publish_updates.SOURCE}\n", workflow)
        self.assertIn('--public-key "$GITHUB_WORKSPACE/GPG-PUBLIC-KEY.asc"', workflow)
        with patch.object(publish_updates, "api") as read:
            for wrong in ("Nexa-MC/NexaCL-Update", publish_updates.SOURCE):
                with self.assertRaises(ValueError):
                    publish_updates.publish("v2.0.0.alpha.36", b"", wrong)
            read.assert_not_called()


@unittest.skipUnless(shutil.which("gpg"), "GnuPG is required for publisher verification")
class UpdateRepositoryPublicationTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.temporary = tempfile.TemporaryDirectory()
        cls.packages = Path(cls.temporary.name) / "ordinary"
        cls.required = Path(cls.temporary.name) / "required"
        cls.packages.mkdir()
        with keyring() as home:
            gpg(home, "--pinentry-mode", "loopback", "--passphrase", "", "--quick-generate-key",
                "Update publisher test <publisher@example.invalid>", "ed25519", "sign", "0")
            listing = gpg(home, "--with-colons", "--fingerprint", "--list-keys")
            cls.fingerprint = next(line.split(b":")[9].decode() for line in listing.splitlines() if line.startswith(b"fpr:"))
            cls.public = gpg(home, "--armor", "--export", cls.fingerprint)
            private = gpg(home, "--armor", "--export-secret-keys", cls.fingerprint).decode()
        cls.version, cls.tag = "2.0.0.beta.1", "v2.0.0.beta.1"
        for name in expected_names(cls.version):
            (cls.packages / name).write_bytes(("package " + name).encode())
        shutil.copytree(cls.packages, cls.required)
        sign_distribution(cls.packages, cls.version, cls.public, private, "", cls.fingerprint)
        sign_distribution(cls.required, cls.version, cls.public, private, "", cls.fingerprint, required_update=True)

    @classmethod
    def tearDownClass(cls):
        cls.temporary.cleanup()

    def setUp(self):
        self.operations = []
        self.uploaded = {}
        self.draft = None
        self.corrupt = False
        self.extra_asset = False
        self.wrong_digest = False
        self.load_source(self.packages)

    def load_source(self, packages):
        self.packages = packages
        self.release = {
            "tag_name": self.tag, "draft": False, "prerelease": True,
            "html_url": f"https://github.com/{publish_updates.SOURCE}/releases/tag/{self.tag}",
            "body": "Human-written Beta 1 release notes.",
            "assets": [{"name": p.name, "size": p.stat().st_size,
                        "browser_download_url": f"https://github.com/{publish_updates.SOURCE}/releases/download/{self.tag}/{p.name}"}
                       for p in self.packages.iterdir()],
        }

    def command(self, *arguments):
        self.operations.append(arguments)
        action = arguments[1]
        if action == "download":
            target = Path(arguments[arguments.index("--dir") + 1])
            for p in self.packages.iterdir():
                shutil.copy2(p, target / p.name)
            if self.corrupt:
                p = next(target.glob("*.portable.zip"))
                data = p.read_bytes()
                p.write_bytes(bytes([data[0] ^ 1]) + data[1:])
        elif action == "create":
            self.assertIn("--draft", arguments)
            self.draft = {"draft": True, "body": "Human-written Beta 1 release notes."}
        elif action == "upload":
            self.assertTrue(self.draft["draft"])
            for p in arguments[arguments.index("--clobber") + 1:]:
                self.uploaded[Path(p).name] = Path(p).stat().st_size
        elif action == "view":
            return json.dumps({"databaseId": 42, "isDraft": self.draft["draft"], "tagName": self.tag})
        elif action == "edit":
            self.assertIn("--draft=false", arguments)
            self.assertIn("--prerelease=true", arguments)
            self.assertIn("--latest=false", arguments)
            self.draft["draft"] = False
        else:
            self.fail("Unexpected GitHub operation")
        return ""

    def read_api(self, path):
        if path == f"repos/{publish_updates.SOURCE}/releases/tags/{self.tag}":
            return self.release
        self.assertEqual(f"repos/{publish_updates.DESTINATION}/releases/42/assets?per_page=100&page=1", path)
        rows = [dict(name=name, size=size, state="uploaded", digest="sha256:" + publish_updates.digest(self.packages / name))
                for name, size in self.uploaded.items()]
        if self.extra_asset:
            rows.append({"name": "unexpected.zip", "state": "uploaded", "size": 1, "digest": "sha256:" + "0" * 64})
        if self.wrong_digest:
            rows[0]["digest"] = "sha256:" + "0" * 64
        return rows

    def run_publication(self):
        def verify(directory, version, public):
            self.assertFalse(any(args[1] in ("create", "upload", "edit") for args in self.operations))
            verify_signatures(directory, version, public, self.fingerprint)
        with patch.object(publish_updates, "api", side_effect=self.read_api), \
             patch.object(publish_updates, "gh", side_effect=self.command), \
             patch.object(publish_updates, "get_release", side_effect=lambda *_: self.draft), \
             patch.object(publish_updates, "verify_signatures", side_effect=verify):
            return publish_updates.publish(self.tag, self.public)

    def test_complete_signed_distribution_becomes_visible_only_after_upload_verification(self):
        self.assertTrue(self.run_publication())
        self.assertFalse(self.draft["draft"])
        self.assertEqual({p.name: p.stat().st_size for p in self.packages.iterdir()}, self.uploaded)
        self.assertEqual("edit", self.operations[-1][1])

    def test_required_update_policy_is_verified_and_mirrored_without_resigning(self):
        self.load_source(self.required)
        self.assertTrue(self.run_publication())
        self.assertEqual({p.name: p.stat().st_size for p in self.packages.iterdir()}, self.uploaded)
        self.assertIn(POLICY_NAME, self.uploaded)
        self.assertIn(POLICY_NAME + ".asc", self.uploaded)

    def test_published_policy_cannot_be_changed_or_assumed_equal_by_size(self):
        self.load_source(self.required)
        for row in self.release["assets"]:
            row["digest"] = "sha256:" + publish_updates.digest(self.packages / row["name"])
        mirrored = [dict(row, browser_download_url=row["browser_download_url"].replace(
            publish_updates.SOURCE, publish_updates.DESTINATION)) for row in self.release["assets"]]
        def publish():
            with (patch.object(publish_updates, "api", side_effect=[self.release, {"assets": mirrored}]),
                  patch.object(publish_updates, "get_release", return_value={"draft": False}),
                  patch.object(publish_updates, "gh", side_effect=self.command)):
                return publish_updates.publish(self.tag, self.public)
        self.assertFalse(publish())
        target = next(item for item in mirrored if item["name"] == POLICY_NAME)
        target["digest"] = "sha256:" + "0" * 64
        with self.assertRaisesRegex(ValueError, "immutable"):
            publish()
        target["digest"] = None
        next(item for item in self.release["assets"] if item["name"] == POLICY_NAME)["digest"] = None
        with self.assertRaisesRegex(ValueError, "digest"):
            publish()
        self.assertEqual([], self.operations)

    def test_unsigned_or_stripped_policy_cannot_be_mirrored(self):
        self.load_source(self.required)
        self.release["assets"] = [row for row in self.release["assets"] if row["name"] != POLICY_NAME + ".asc"]
        with self.assertRaisesRegex(ValueError, "requires both"):
            self.run_publication()
        self.assertEqual([], self.operations)
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp) / "stripped"
            shutil.copytree(self.required, root, ignore=shutil.ignore_patterns(POLICY_NAME + "*"))
            self.load_source(root)
            with self.assertRaisesRegex(ValueError, "signed checksums"):
                self.run_publication()
            self.assertIsNone(self.draft)
            self.assertEqual(["download"], [args[1] for args in self.operations])

    def test_tampering_blocks_all_destination_mutations(self):
        self.corrupt = True
        with self.assertRaises(ValueError):
            self.run_publication()
        self.assertIsNone(self.draft)
        self.assertEqual(["download"], [args[1] for args in self.operations])

    def test_same_size_changed_upload_cannot_be_published(self):
        self.wrong_digest = True
        with self.assertRaises(ValueError):
            self.run_publication()
        self.assertTrue(self.draft["draft"])
        self.assertFalse(any(args[1] == "edit" for args in self.operations))

    def test_unexpected_uploaded_asset_leaves_a_retryable_draft(self):
        self.extra_asset = True
        with self.assertRaises(ValueError):
            self.run_publication()
        self.assertTrue(self.draft["draft"])
        self.assertFalse(any(args[1] == "edit" for args in self.operations))

    def test_published_versions_are_not_overwritten(self):
        self.draft = {"draft": False, "body": "Published notes"}
        self.assertFalse(self.run_publication())
        self.assertEqual([], self.operations)

    def test_invalid_origin_destination_tag_or_asset_never_downloads(self):
        with patch.object(publish_updates, "api") as read:
            for tag, destination in [(self.tag, "other/repo"), ("v2.0.0.ci.abcdef", publish_updates.DESTINATION),
                                     ("v2.0.0;echo", publish_updates.DESTINATION)]:
                with self.assertRaises(ValueError):
                    publish_updates.publish(tag, self.public, destination)
            read.assert_not_called()
        for mutation in (lambda release: release.update(draft=True),
                         lambda release: release["assets"][0].update(name="../file"),
                         lambda release: release["assets"][0].update(browser_download_url="https://example.com/file")):
            release = json.loads(json.dumps(self.release))
            mutation(release)
            with patch.object(publish_updates, "api", return_value=release), patch.object(publish_updates, "gh") as execute:
                with self.assertRaises(ValueError):
                    publish_updates.publish(self.tag, self.public)
                execute.assert_not_called()

    def test_archived_releases_never_open_a_destination_or_replace_the_live_mirror(self):
        rows = [{"tag_name": "v2.0.0.alpha." + str(n), "draft": False} for n in (34, 9, 1)]
        with patch.object(publish_updates, "api", return_value=rows) as api, patch.object(publish_updates, "gh") as gh:
            self.assertEqual([], publish_updates.recent_tags())
            api.reset_mock()
            for item in rows:
                with self.assertRaisesRegex(ValueError, "Archived Alpha"):
                    publish_updates.publish(item["tag_name"], self.public)
            api.assert_not_called()
            gh.assert_not_called()

    def test_schedule_selects_one_public_release_per_channel(self):
        rows = [{"tag_name": tag, "draft": draft} for tag, draft in [
            ("v2.0.0.ci.abcdef", False), ("v2.0.0.beta.3", True), ("v2.0.0.beta.2", False),
            ("v2.0.0.alpha.34", False), ("v2.0.0.alpha.35", False), ("v2.0.0.beta.1", False),
            ("v2.0.0.alpha.100", False), ("v2.0.0", False)]]
        with patch.object(publish_updates, "api", return_value=rows):
            self.assertEqual(["v2.0.0.beta.2", "v2.0.0.alpha.100", "v2.0.0"], publish_updates.recent_tags())


if __name__ == "__main__":
    unittest.main()

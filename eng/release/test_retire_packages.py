"""Channel retention contracts. No GitHub access and no real keys."""
import copy
import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch

import release_archive as archive
import retire_packages as retire
from manifest import POLICY_NAME
from verify import expected_names

SOURCE = archive.LAUNCHER_REPOSITORY
OLD = "2.0.0.alpha.9"
NEW = "2.0.0.alpha.100"


def row(version, number):
    names = expected_names(version) | {"SHA256SUMS", "Nexa-Release.json", "Nexa-Updates.json", "sidecar.nsc",
                                       f"Nexa-{version}-win-x64.from-2.0.0.alpha.1.delta.zip"}
    names |= {name + ".asc" for name in names}
    items = [dict(name=name, id=number * 1000 + i, state="uploaded", size=1, digest="sha256:" + "1" * 64)
             for i, name in enumerate(sorted(names))]
    return dict(tag_name="v" + version, id=number, prerelease=len(version.split(".")) > 3, immutable=False,
                draft=False, assets=items)


def backup(source, version):
    result = copy.deepcopy(source)
    result.update(draft=True, tag_name=archive.archive_tag(version), id=source["id"] + 100,
                  name=f"Recovery only — {version}")
    result["assets"] = [item for item in result["assets"] if item["name"] in expected_names(version)]
    for item in result["assets"]:
        item["id"] += 100000
    return result


class RetentionTests(unittest.TestCase):
    def setUp(self):
        self.current = row(NEW, 1)
        self.old = row(OLD, 2)
        self.draft = backup(self.old, OLD)
        self.state = [self.current, self.old, self.draft]
        self.deleted = []

    def api(self, *args):
        number = int(args[-1].split("/")[-1])
        if "DELETE" not in args:
            return copy.deepcopy(next(r for r in self.state if r["id"] == number))
        for item in self.old["assets"]:
            if item["id"] == number:
                self.deleted.append(item["name"])
                self.old["assets"].remove(item)
                return
        self.fail("Deletion outside the superseded public release")

    def remove(self):
        with patch.object(retire, "gh", side_effect=self.api):
            retire.retire(SOURCE, NEW, copy.deepcopy(self.current), OLD, copy.deepcopy(self.old), copy.deepcopy(self.draft))

    def test_numeric_latest_separately_per_channel_excluding_drafts_and_ci(self):
        rows = self.state + [row("2.0.0.beta.1", 3), row("2.0.0.beta.10", 4), row("1.5.8", 5),
                             row("2.0.0", 6), row("2.0.0.ci.abcdef", 7)]
        result = {(latest, old) for latest, _, old, _ in retire.plan(rows)}
        self.assertEqual({(NEW, OLD), ("2.0.0.beta.10", "2.0.0.beta.1"), ("2.0.0", "1.5.8")}, result)

    def test_only_exact_full_packages_removed_and_repeat_is_a_noop(self):
        before = set(archive.assets(self.old))
        self.remove()
        self.assertEqual(expected_names(OLD), set(self.deleted))
        self.assertEqual(before - expected_names(OLD), set(archive.assets(self.old)))
        self.assertEqual([], retire.plan(self.state))

    def test_interruption_retries_remaining_assets_only(self):
        self.old["assets"] = [a for a in self.old["assets"] if a["name"] not in sorted(expected_names(OLD))[:5]]
        self.remove()
        self.assertEqual(13, len(self.deleted))

    def test_missing_replacement_conflict_or_unverified_recovery_never_deletes(self):
        for label in ("immutable", "published", "duplicate", "missing", "mismatch", "newer"):
            with self.subTest(label=label), self.assertRaises(ValueError):
                self.setUp()
                if label == "immutable": self.old["immutable"] = True
                if label == "published": self.draft["draft"] = False
                if label == "duplicate": self.draft["assets"].append(self.draft["assets"][0])
                if label == "missing": self.draft["assets"].pop()
                if label == "mismatch": self.draft["assets"][0]["digest"] = "sha256:" + "2" * 64
                if label == "newer": self.current["tag_name"] = "v2.0.0.alpha.1"
                self.remove()
            self.assertEqual([], self.deleted)

    def test_incomplete_replacement_fails_before_download(self):
        self.current["assets"] = [item for item in self.current["assets"] if item["name"] not in expected_names(NEW)]
        with tempfile.TemporaryDirectory() as tmp, self.assertRaisesRegex(ValueError, "incomplete"):
            retire.validate(SOURCE, NEW, self.current, Path(tmp) / NEW)

    def test_incomplete_required_policy_fails_before_download(self):
        for name in (POLICY_NAME, POLICY_NAME + ".asc"):
            release = copy.deepcopy(self.current)
            release["assets"].append(dict(release["assets"][0], name=name, id=200000))
            with (tempfile.TemporaryDirectory() as tmp, patch.object(retire, "history_publisher") as publisher,
                  self.assertRaisesRegex(ValueError, "Missing verification material")):
                retire.validate(SOURCE, NEW, release, Path(tmp) / NEW)
            publisher.assert_not_called()
        self.assertEqual([], self.deleted)

    def test_signed_publisher_required_even_if_github_digest_matches(self):
        with patch.object(retire, "gpg", return_value=b"[GNUPG:] VALIDSIG other\n"), self.assertRaises(ValueError):
            retire.verify_publisher(None, Path("."), "Nexa-Release.json", "pinned")

    def test_late_readback_failure_keeps_every_public_asset(self):
        state = self.state + [row("2.0.0.alpha.10", 3)]
        with (patch.object(retire, "releases", return_value=state),
              patch.object(retire, "validate", side_effect=lambda _, v, *args, **kwargs:
                           {n: dict(size=1, sha256="1" * 64) for n in expected_names(v)}),
              patch.object(retire, "backup", side_effect=[self.draft, ValueError("mismatch")]),
              patch.object(retire, "retire") as remove, self.assertRaises(ValueError)):
            retire.run(SOURCE, apply=True)
        remove.assert_not_called()

    def test_latest_replaced_during_verification_aborts(self):
        newer = copy.deepcopy(self.current)
        newer["assets"][0]["id"] += 1_000_000
        with patch.object(retire, "refreshed", return_value=newer), patch.object(retire, "gh") as api, self.assertRaises(ValueError):
            retire.retire(SOURCE, NEW, self.current, OLD, self.old, self.draft)
        api.assert_not_called()

    def test_recovery_refuses_ambiguous_and_inconsistent_copies(self):
        signed = {name: dict(size=1, sha256="1" * 64) for name in expected_names(OLD)}
        path = Path(sorted(signed)[0])
        with patch.object(archive, "fetch_asset") as fetch:
            with patch.object(archive, "releases", return_value=self.state + [self.draft]), self.assertRaises(ValueError):
                archive.fetch_recovery(SOURCE, OLD, path, signed)
            signed[path.name]["size"] += 1
            with patch.object(archive, "releases", return_value=self.state), self.assertRaises(ValueError):
                archive.fetch_recovery(SOURCE, OLD, path, signed)
            fetch.assert_not_called()

    def test_readback_requires_digest_and_a_pinned_origin(self):
        item = self.draft["assets"][0]
        with tempfile.TemporaryDirectory() as tmp, patch.object(archive, "gh", side_effect=lambda *args, output: output.write(b"x")):
            with self.assertRaisesRegex(ValueError, "digest"):
                archive.fetch_asset(SOURCE, item, Path(tmp) / item["name"])
        with self.assertRaises(ValueError):
            archive.releases("other/repo")

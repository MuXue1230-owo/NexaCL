import json
import os
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch

import independent_sidecars
from sidecar_sources import (BUNDLED, HOST, PACKAGES, REPOSITORIES, RIDS, ROOT, assistant_source,
                             built_lock, image_identity,
                             provenance_path, run_identity, source_locks, verify_checkout, verify_images)


class ReviewedSidecarInputsTests(unittest.TestCase):
    def setUp(self):
        scratch = tempfile.TemporaryDirectory()
        self.addCleanup(scratch.cleanup)
        self.root = Path(scratch.name)
        self.release = self.root / 'eng/release'
        self.release.mkdir(parents=True)
        self.locks = source_locks()
        for name, lock in self.locks.items():
            self.write_lock(name, lock)

    def write_lock(self, name, lock):
        path = self.release / f'{name}-sidecar-source.lock.json'
        path.write_text(json.dumps(lock))
        return path

    def test_two_distinct_repositories_one_shared_host(self):
        self.assertEqual({'market': 'MuXue1230-owo/NexaCL-Market-Sidecar',
                          'plugin': 'MuXue1230-owo/NexaCL-Plugin-Sidecar'}, REPOSITORIES)
        self.assertEqual(self.locks, source_locks(self.root))
        for name, lock in self.locks.items():
            invalid = [('repository', HOST), ('hostReference', '1' * 64), ('commit', 'main'),
                       ('inputRelease', 'precompiled'), ('commit', '0' * 64), ('runtimeVersion', 'latest'),
                       ('minimumHostVersion', 'unknown')]
            invalid += [(field, 'a' * length) for length in (39, 40, 41, 63, 65)
                        for field in ('commit', 'hostReference')]
            for field, value in invalid:
                self.write_lock(name, {**lock, field: value})
                with self.subTest(component=name, field=field, value=value), self.assertRaises(ValueError):
                    source_locks(self.root)
            path = self.write_lock(name, lock)
            path.write_text('{"commit":"main",' + json.dumps(lock)[1:])
            with self.assertRaisesRegex(ValueError, 'Duplicate'):
                source_locks(self.root)
            path.unlink()
            with self.assertRaisesRegex(ValueError, 'Missing'):
                source_locks(self.root)
            self.write_lock(name, lock)

    def test_checkout_checks_origin_commit_clean_tree_and_both_host_files(self):
        refs = self.root / 'eng/references'
        refs.mkdir()
        version = json.loads((ROOT / 'eng/packages/manifest.json').read_text())['version']
        for name, lock in self.locks.items():
            reference = {'repository': f'https://github.com/{HOST}.git', 'tree': 'd' * 64,
                         'commit': lock['hostReference'], 'packagesVersion': version}
            paths = [refs / 'nexacl.json'] if name == 'plugin' else [
                refs / 'nexacl-packages.json', refs / 'nexacl.lock.json']
            for path in paths:
                path.write_text(json.dumps(reference))
            git = ['https://github.com/' + lock['repository'] + '.git', lock['commit'], '']
            with patch('sidecar_sources.git', side_effect=git):
                verify_checkout(name, self.root, lock)
            for index, wrong in enumerate(('https://github.com/example/unrelated', 'e' * 64, '?? extra.cs')):
                bad = git.copy()
                bad[index] = wrong
                with patch('sidecar_sources.git', side_effect=bad), self.assertRaises(ValueError):
                    verify_checkout(name, self.root, lock)
            for path in paths:
                path.write_text(json.dumps({**reference, 'commit': 'e' * 64}))
                with patch('sidecar_sources.git', side_effect=git), self.assertRaisesRegex(ValueError, 'Host source'):
                    verify_checkout(name, self.root, lock)
                path.write_text(json.dumps(reference))
            paths[0].write_text(json.dumps({**reference, 'packagesVersion': '0.0.0'}))
            with patch('sidecar_sources.git', side_effect=git), self.assertRaisesRegex(ValueError, 'package version'):
                verify_checkout(name, self.root, lock)

    def test_host_run_requires_matching_repository_and_actual_commit(self):
        env = {'GITHUB_REPOSITORY': HOST, 'GITHUB_RUN_ID': '321', 'GITHUB_SHA': 'f' * 64, 'GITHUB_ACTIONS': 'true'}
        with patch.dict(os.environ, env, clear=True), patch('sidecar_sources.git', return_value='f' * 64):
            self.assertEqual({'buildRun': 321, 'launcherCommit': 'f' * 64}, run_identity())
            with self.assertRaises(ValueError):
                run_identity(local=True)
            for field, value in [('GITHUB_REPOSITORY', REPOSITORIES['plugin']), ('GITHUB_RUN_ID', '0'),
                                 ('GITHUB_SHA', 'e' * 64), ('GITHUB_SHA', 'e' * 40), ('GITHUB_ACTIONS', '')]:
                with patch.dict(os.environ, {field: value}), self.subTest(field=field), self.assertRaises(ValueError):
                    run_identity()

    def test_bundled_images_must_be_from_the_right_build_and_target(self):
        run = {'buildRun': 321, 'launcherCommit': 'c' * 64}
        with patch('sidecar_sources.run_identity', return_value=run):
            for name, package in BUNDLED.items():
                expected = {}
                for rid in RIDS:
                    image = self.root / f'{package}-{rid}.nsc'
                    image.write_bytes(f'{name}-{rid}'.encode() * 16)
                    expected[rid] = image_identity(image)
                    lock = assistant_source(run) if name == 'mcp' else self.locks[name]
                    proof = {**lock, **run, 'rid': rid, 'artifact': expected[rid]}
                    provenance_path(self.root, name, rid).write_text(json.dumps(proof))
                self.assertEqual(expected, built_lock(name, self.root, RIDS)['artifacts'])
            for rid in RIDS:
                verify_images(self.root, self.root, rid)
            rid = 'linux-x64'
            assistant = provenance_path(self.root, 'mcp', rid)
            record = json.loads(assistant.read_text())
            self.assertEqual(run['launcherCommit'], record['hostReference'])
            self.assertEqual(run['launcherCommit'], record['commit'])
            assistant.write_text(json.dumps({**record, 'hostReference': 'd' * 64}))
            with self.assertRaises(ValueError):
                verify_images(self.root, self.root, rid)
            assistant.write_text(json.dumps(record))
            proof_path = provenance_path(self.root, 'plugin', rid)
            proof = json.loads(proof_path.read_text())
            for change in ({'buildRun': 322}, {'rid': 'win-x64'}, {'launcherCommit': 'd' * 64},
                           self.locks['market'], {'runtimeVersion': '1.0.0'},
                           {'artifact': {**proof['artifact'], 'size': True}},
                           {'artifact': {**proof['artifact'], 'sha256': 'unsigned'}}):
                proof_path.write_text(json.dumps({**proof, **change}))
                with self.subTest(change=change), self.assertRaises(ValueError):
                    built_lock('plugin', self.root, RIDS)
            proof_path.write_text(json.dumps(proof))
            (self.root / f'{PACKAGES["plugin"]}-{rid}.nsc').write_bytes(b'different' * 30)
            with self.assertRaisesRegex(ValueError, 'differs'):
                verify_images(self.root, self.root, rid)
            proof_path.unlink()
            with self.assertRaisesRegex(ValueError, 'Missing'):
                built_lock('plugin', self.root, RIDS)

    def test_local_images_cannot_be_staged_for_a_release(self):
        local = {'local': True, 'launcherCommit': 'a' * 64}
        proof = {**self.locks['market'], **local, 'rid': 'win-x64', 'artifact': {'size': 128, 'sha256': '1' * 64}}
        provenance_path(self.root, 'market', 'win-x64').write_text(json.dumps(proof))
        with patch('sidecar_sources.run_identity', return_value={'buildRun': 10, 'launcherCommit': 'a' * 64}):
            with self.assertRaisesRegex(ValueError, 'does not match'):
                built_lock('market', self.root, ['win-x64'])


class LauncherWorkflowTests(unittest.TestCase):
    def test_shared_source_builder_and_isolated_non_publishing_job(self):
        workflows = ROOT / '.github/workflows'
        action = (ROOT / '.github/actions/build-sidecar/action.yml').read_text()
        plugin_step = action.split('Check out public Plugin source')[1].split('Check out private Market source')[0]
        self.assertNotIn('token:', plugin_step)
        self.assertIn('persist-credentials: false', plugin_step)
        self.assertIn('token: ${{ inputs.market-token }}', action)
        self.assertEqual(2, action.count('ref: ${{ steps.source.outputs.commit }}'))
        check = (workflows / 'sidecar-sources.yml').read_text()
        caller = (workflows / 'launcher-build.yml').read_text()
        self.assertIn('uses: ./.github/workflows/launcher-package.yml', caller)
        launcher = (workflows / 'launcher-package.yml').read_text()
        for workflow in (check, launcher):
            self.assertIn('component: plugin', workflow)
            self.assertIn('component: market', workflow)
            self.assertIn('sidecar_ci.py assistant', workflow)
            self.assertIn('sidecar_ci.py verify', workflow)
            self.assertNotIn('independent_sidecars.py fetch', workflow)
        self.assertIn('dotnet build src/app/Nexa.Desktop', check)
        self.assertEqual(1, check.count('secrets.'))
        self.assertIn('secrets.MARKET_SIDECAR_READ_TOKEN', check)
        self.assertNotIn('contents: write', check)
        self.assertNotIn('upload-artifact', check)
        for rid in RIDS:
            self.assertIn('rid: ' + rid, launcher)
        self.assertIn('/*-build-${{ matrix.rid }}.json', launcher)
        self.assertIn('--sidecar-process-fixture', check)
        host = ROOT / 'Host'
        with patch('sys.argv', ['independent_sidecars.py', 'smoke', str(ROOT), '--host', str(host)]), \
                patch('independent_sidecars.subprocess.run') as launch:
            independent_sidecars.main()
        launch.assert_called_once_with([str(host.resolve()), '--validate-shell',
                                        '--require-sidecar=Nexa.Cloud.Market.Sidecar',
                                        '--require-sidecar=Nexa.Plugin.Sidecar',
                                        '--require-sidecar=Nexa.Mcp.Sidecar'], check=True)

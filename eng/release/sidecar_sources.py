"""Reviewed source locks and per-run evidence for the two independent Sidecars."""
import hashlib
import json
import os
from pathlib import Path
import re
import subprocess

from manifest import release_channel, unique_object
from sidecar_package import MCP, ROOT, RIDS

HOST = 'MuXue1230-owo/NexaCL'
MARKET = 'Nexa.Cloud.Market.Sidecar'
PLUGIN = 'Nexa.Plugin.Sidecar'
PACKAGES = {'market': MARKET, 'plugin': PLUGIN}
BUNDLED = {**PACKAGES, 'mcp': MCP}
REPOSITORIES = {'market': 'MuXue1230-owo/NexaCL-Market-Sidecar',
                'plugin': 'MuXue1230-owo/NexaCL-Plugin-Sidecar'}
FIELDS = {'repository', 'commit', 'hostReference', 'runtimeVersion', 'minimumHostVersion'}


def load_record(path, limit=4096):
    if path.is_symlink() or not path.is_file() or not 1 <= path.stat().st_size <= limit:
        raise ValueError(f'Missing or invalid {path.name}')
    data = json.loads(path.read_text(encoding='utf-8'), object_pairs_hook=unique_object)
    if not isinstance(data, dict):
        raise ValueError(f'Invalid {path.name}')
    return data


def object_id(value):
    return isinstance(value, str) and re.fullmatch(r'[0-9a-f]{64}', value) is not None and value != '0' * 64


def source_locks(root=ROOT):
    result = {}
    for name, repository in REPOSITORIES.items():
        lock = load_record(root / 'eng/release' / f'{name}-sidecar-source.lock.json')
        if set(lock) != FIELDS or lock['repository'] != repository:
            raise ValueError(f'Unexpected {name} source repository or fields')
        if not all(object_id(lock[key]) for key in ('commit', 'hostReference')):
            raise ValueError(f'{name} requires full SHA-256 Git object IDs')
        pattern = r'[0-9]+\.[0-9]+\.[0-9]+'
        if name == 'plugin':
            pattern += r'(?:-(?:alpha|beta)\.[0-9]+)?'
        version = lock['runtimeVersion']
        if not isinstance(version, str) or len(version) > 64 or not re.fullmatch(pattern, version):
            raise ValueError(f'Invalid {name} runtime version')
        if not isinstance(lock['minimumHostVersion'], str):
            raise ValueError(f'Invalid {name} Host version')
        release_channel(lock['minimumHostVersion'])
        result[name] = lock
    if result['plugin']['hostReference'] != result['market']['hostReference']:
        raise ValueError('Market and Plugin must use the same Host ABI revision')
    return result


def git(checkout, *args):
    return subprocess.check_output(['git', *args], cwd=checkout, text=True).strip()


def verify_checkout(name, checkout, lock):
    url = git(checkout, 'remote', 'get-url', 'origin').rstrip('/').removesuffix('.git')
    if url != 'https://github.com/' + lock['repository'] or git(checkout, 'rev-parse', 'HEAD') != lock['commit']:
        raise ValueError(f'{name} checkout does not match its reviewed repository and revision')
    if git(checkout, 'status', '--porcelain', '--untracked-files=normal'):
        raise ValueError(f'{name} checkout contains unreviewed changes')
    refs = checkout / 'eng/references'
    packages = load_record(refs / ('nexacl.json' if name == 'plugin' else 'nexacl-packages.json'))
    reference = load_record(refs / 'nexacl.lock.json') if name == 'market' else packages
    if any(p.get('repository') != f'https://github.com/{HOST}.git' or p.get('commit') != lock['hostReference']
           for p in (packages, reference)) or not object_id(reference.get('tree')):
        raise ValueError(f'{name} Host source differs from the reviewed lock')
    expected = load_record(ROOT / 'eng/packages/manifest.json', 128 * 1024)['version']
    if packages.get('packagesVersion') != expected:
        raise ValueError(f'{name} shared package version differs from the launcher')
    print(f"Verified {name} source {lock['repository']}@{lock['commit']} "
          f"Host ABI {lock['hostReference']} packages {expected}", flush=True)


def run_identity(local=False):
    if local:
        if os.environ.get('GITHUB_ACTIONS') == 'true':
            raise ValueError('Local evidence cannot be used in Actions')
        return {'local': True, 'launcherCommit': git(ROOT, 'rev-parse', 'HEAD')}
    run = os.environ.get('GITHUB_RUN_ID', '')
    host = os.environ.get('GITHUB_SHA', '')
    if (os.environ.get('GITHUB_ACTIONS') != 'true' or os.environ.get('GITHUB_REPOSITORY') != HOST
            or not re.fullmatch(r'[1-9][0-9]*', run)
            or not object_id(host) or git(ROOT, 'rev-parse', 'HEAD') != host):
        raise ValueError('Sidecar provenance requires the matching launcher run and checkout')
    return {'buildRun': int(run), 'launcherCommit': host}


def image_identity(path):
    if path.is_symlink() or not path.is_file() or not 64 <= path.stat().st_size <= 512 * 1024**2:
        raise ValueError('Invalid Sidecar image')
    with path.open('rb') as stream:
        return {'size': path.stat().st_size, 'sha256': hashlib.file_digest(stream, 'sha256').hexdigest()}


def provenance_path(directory, name, rid):
    if name not in BUNDLED or rid not in RIDS:
        raise ValueError('Unknown component or runtime')
    return directory / f'{name}-build-{rid}.json'


def assistant_source(run):
    # The generated client and its Host are one source revision, even on a local validation run.
    commit = run['launcherCommit']
    return {'repository': HOST, 'commit': commit, 'hostReference': commit, 'runtimeVersion': '1.0.0'}


def built_lock(name, provenance, rids, *, local=False):
    run = run_identity(local)
    lock = assistant_source(run) if name == 'mcp' else source_locks()[name]
    artifacts = {}
    for rid in rids:
        evidence = load_record(provenance_path(provenance, name, rid))
        artifact = evidence.pop('artifact', None)
        if evidence != {**lock, **run, 'rid': rid} or (not local and type(evidence.get('buildRun')) is not int):
            raise ValueError(f'{name} build provenance does not match this launcher run and source lock')
        if (not isinstance(artifact, dict) or set(artifact) != {'size', 'sha256'}
                or type(artifact['size']) is not int or not 64 <= artifact['size'] <= 512 * 1024**2
                or not isinstance(artifact['sha256'], str) or not re.fullmatch(r'[0-9a-f]{64}', artifact['sha256'])):
            raise ValueError(f'Invalid {name} build artifact identity')
        artifacts[rid] = artifact
    return {**lock, **run, 'artifacts': artifacts}


def verify_images(directory, provenance, rid, *, local=False):
    for name, package in BUNDLED.items():
        proof = built_lock(name, provenance, [rid], local=local)
        image = directory / f'{package}-{rid}.nsc'
        if image_identity(image) != proof['artifacts'][rid]:
            raise ValueError(f'{name} image differs from this run')
        print(f"Verified {package} {proof['runtimeVersion']} for {rid} at {proof['commit']} "
              f"sha256={proof['artifacts'][rid]['sha256']}")

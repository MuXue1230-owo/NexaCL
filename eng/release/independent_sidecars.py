"""Stage or verify the native Sidecars built by this launcher run."""
import argparse
import json
import os
from pathlib import Path
import subprocess
from sidecar_catalog import catalog_names
from sidecar_package import ROOT, RIDS, stage, verify_archives
from sidecar_sources import BUNDLED, PACKAGES, built_lock


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('mode', choices=('stage', 'verify', 'export', 'smoke'))
    parser.add_argument('directory', type=Path)
    parser.add_argument('--source', type=Path)
    parser.add_argument('--rid', choices=RIDS)
    parser.add_argument('--version')
    parser.add_argument('--host', type=Path)
    parser.add_argument('--provenance', type=Path)
    args = parser.parse_args()
    if args.mode == 'smoke':
        if args.host is None:
            parser.error('--host is required')
        required = ['--require-sidecar=' + identity for identity in BUNDLED.values()]
        subprocess.run([str(args.host.resolve()), '--validate-shell', *required], check=True)
        return
    if args.provenance is None:
        parser.error('--provenance is required')
    if args.mode == 'stage' and (args.source is None or args.rid is None):
        parser.error('--source and --rid are required')
    if args.mode in ('verify', 'export') and args.version is None:
        parser.error('--version is required')
    rids = (args.rid,) if args.mode == 'stage' else RIDS
    locks = [(identity, built_lock(name, args.provenance, rids)) for name, identity in BUNDLED.items()]
    public = (ROOT / 'GPG-PUBLIC-KEY.asc').read_bytes()
    for identity, lock in locks:
        if args.mode == 'stage':
            stage(args.source / f'{identity}-{args.rid}.nsc', args.directory, args.rid, lock, public,
                  os.environ.get('GPG_PRIVATE_KEY', ''), os.environ.get('GPG_PASSPHRASE', ''), package_id=identity)
        else:
            verify_archives(args.directory, args.version, lock, public,
                            export=args.mode == 'export' and identity in PACKAGES.values(), package_id=identity)
    if args.mode in ('verify', 'export'):
        catalog_names(args.directory, args.version)
        expected = set(PACKAGES.values())
        for rid in RIDS:
            path = args.directory / f'Nexa-Sidecars-{rid}.json'
            if path.exists() and {entry['id'] for entry in json.loads(path.read_text())['packages']} != expected:
                raise ValueError('Exported catalog differs from the reviewed component set')


if __name__ == '__main__':
    main()

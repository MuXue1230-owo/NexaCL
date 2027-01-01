"""Build and smoke the bundled Sidecars from source without publisher credentials."""
import argparse
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile

from sidecar_sources import (BUNDLED, MARKET, MCP, PACKAGES, PLUGIN, RIDS, ROOT, assistant_source,
                             image_identity, load_record,
                             provenance_path, run_identity, source_locks, verify_checkout, verify_images)


def execute(checkout, *args, env=None, private=False):
    # The public launcher log must not publish compiler diagnostics from the private checkout.
    silent = private and os.environ.get('GITHUB_ACTIONS') == 'true'
    subprocess.run(args, cwd=checkout, env=env, check=True,
                   stdout=subprocess.DEVNULL if silent else None,
                   stderr=subprocess.DEVNULL if silent else None)


def runtime_version(checkout, name):
    if name == 'market':
        project, prop = f'{MARKET}/{MARKET}.csproj', 'SidecarRuntimeVersion'
    else:
        project, prop = 'src/PluginSidecar/PluginSidecar.csproj', 'Version'
    return subprocess.check_output(['dotnet', 'msbuild', project, '-nologo', '-getProperty:' + prop],
                                   cwd=checkout, text=True).strip()


def publish(checkout, project, rid, output, *, private=False, flags=()):
    execute(checkout, 'dotnet', 'publish', project, '-c', 'Release', '-r', rid, '--self-contained', 'true',
            '-p:PublishAot=true', '-p:StripSymbols=true', '-m:1', '-nr:false', *flags, '-o', output, private=private)
    binary = output / (Path(project).name + ('.exe' if rid.startswith('win-') else ''))
    if rid.startswith('osx-'):
        execute(checkout, 'codesign', '--force', '--sign', '-', binary)
        execute(checkout, 'codesign', '--verify', '--strict', binary)
    return binary


def market(checkout, rid, work):
    execute(checkout, 'pwsh', '-NoLogo', '-NoProfile', '-File', 'eng/verify.ps1', private=True)
    print('Market architecture, contracts, build and tests passed', flush=True)
    binary = publish(checkout, MARKET, rid, work / 'publish', private=True)
    execute(checkout, binary, private=True)
    return binary


def guest(checkout, output, lock, run):
    execute(checkout, sys.executable, 'eng/build_wasm_sample.py', '--out', output)
    (output / 'guest-source.json').write_text(json.dumps({**lock, **run}), encoding='utf-8')


def plugin(checkout, rid, work, fixtures):
    for script in ('test_host_references', 'prepare_host_reference'):
        execute(checkout, sys.executable, f'eng/{script}.py')
    execute(checkout, sys.executable, 'eng/generate_abi100.py', '--verify')
    execute(checkout, 'dotnet', 'build', 'PluginSidecar.slnx', '-c', 'Release', '-m:1', '-nr:false')
    env = os.environ.copy()
    for key, filename in (('SAMPLE', 'plugin.zip'), ('CONFORMANCE', 'conformance.wasm'),
                          ('CALLBACK', 'callback.wasm'), ('CODEC', 'codec.wasm')):
        env['NEXA_WASM_' + key] = str(fixtures / filename)
    env['NEXA_PLUGIN_WORKER'] = str(checkout / 'src/PluginSidecar/bin/Release/net10.0/PluginSidecar.dll')
    for suite in ('Tests', 'Business.Tests', 'Presentation.Tests'):
        execute(checkout, 'dotnet', 'run', '--project', 'tests/PluginSidecar.' + suite, '-c', 'Release',
                '--no-build', env=env)
    smoke = publish(checkout, 'tests/PluginSidecar.AotSmoke', rid, work / 'smoke')
    publish(checkout, 'src/PluginSidecar', rid, work / 'publish')
    execute(checkout, sys.executable, 'eng/package_worker.py', '--rid', rid, '--publish-directory',
            work / 'publish', '--output', work / 'worker')
    image = work / 'worker' / f'{PLUGIN}.nsc'
    execute(checkout, sys.executable, 'eng/test_worker_image.py', image)
    env['NEXA_PLUGIN_WORKER'] = str(image)
    execute(checkout, smoke, '--process-only', env=env)
    return image


def build(args, lock, run):
    name, rid = args.component, args.rid
    checkout = args.checkout.resolve()
    verify_checkout(name, checkout, lock)
    if runtime_version(checkout, name) != lock['runtimeVersion']:
        raise ValueError(f'{name} runtime version differs from its source lock')
    with tempfile.TemporaryDirectory(prefix='nexa-ci-') as temporary:
        work = Path(temporary)
        if name == 'plugin':
            fixtures = args.fixtures.resolve() if args.fixtures else work / 'guest'
            if not args.fixtures:
                guest(checkout, fixtures, lock, run)
            if load_record(fixtures / 'guest-source.json') != {**lock, **run}:
                raise ValueError('Guest fixtures do not match this Plugin checkout and launcher run')
            binary = plugin(checkout, rid, work, fixtures)
        else:
            binary = market(checkout, rid, work)
        verify_checkout(name, checkout, lock)
        record(args, name, lock, run, binary)


def record(args, name, lock, run, binary):
    rid = args.rid
    args.output.mkdir(parents=True, exist_ok=True)
    image = args.output / f'{BUNDLED[name]}-{rid}.nsc'
    shutil.copyfile(binary, image)
    image.chmod(0o755)
    artifact = image_identity(image)
    args.provenance.mkdir(parents=True, exist_ok=True)
    provenance_path(args.provenance, name, rid).write_text(
        json.dumps({**lock, **run, 'rid': rid, 'artifact': artifact}, indent=2) + '\n', encoding='utf-8')
    print(f"NativeAOT and process smoke passed for {image.name} sha256={artifact['sha256']}")


def assistant(args):
    run = run_identity(args.local)
    source = assistant_source(run)
    flags = ('-p:XsrVersionChannel=ci', '-p:XsrCommitShort=' + run['launcherCommit'][:6])
    execute(ROOT, sys.executable, 'eng/sidecar/generate_mcp.py', '--check')
    tests = 'tests/sidecar/Nexa.Mcp.Sidecar.Tests'
    execute(ROOT, 'dotnet', 'build', tests, '-c', 'Release', '-m:2', '-nr:false', *flags)
    with tempfile.TemporaryDirectory(prefix='nexa-assistant-') as temporary:
        binary = publish(ROOT, 'src/sidecar/' + MCP, args.rid, Path(temporary), flags=flags)
        execute(ROOT, binary, '--self-test')
        execute(ROOT, 'dotnet', tests + '/bin/Release/net10.0/Nexa.Mcp.Sidecar.Tests.dll',
                '--adapter', binary, '--expected-version', source['runtimeVersion'])
        record(args, 'mcp', source, run, binary)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    commands = parser.add_subparsers(dest='command', required=True)
    source = commands.add_parser('source')
    compile_sidecar = commands.add_parser('build')
    fixture = commands.add_parser('guest')
    compile_assistant = commands.add_parser('assistant')
    verify = commands.add_parser('verify')
    for command in (source, compile_sidecar):
        command.add_argument('--component', required=True, choices=PACKAGES)
    for command in (compile_sidecar, compile_assistant, fixture, verify):
        command.add_argument('--output', required=True, type=Path)
        command.add_argument('--local', action='store_true', help='Local validation only, never accepted for packaging')
    for command in (compile_sidecar, fixture):
        command.add_argument('--checkout', required=True, type=Path)
    for command in (compile_sidecar, compile_assistant, verify):
        command.add_argument('--provenance', required=True, type=Path)
        command.add_argument('--rid', required=True, choices=RIDS)
    compile_sidecar.add_argument('--fixtures', type=Path)
    args = parser.parse_args()
    if args.command == 'assistant':
        assistant(args)
        return
    if args.command == 'verify':
        verify_images(args.output, args.provenance, args.rid, local=args.local)
        return
    lock = source_locks()['plugin' if args.command == 'guest' else args.component]
    if args.command == 'source':
        print(f"repository={lock['repository']}\ncommit={lock['commit']}")
    elif args.command == 'guest':
        verify_checkout('plugin', args.checkout, lock)
        guest(args.checkout, args.output.resolve(), lock, run_identity(args.local))
    else:
        build(args, lock, run_identity(args.local))


if __name__ == '__main__':
    main()

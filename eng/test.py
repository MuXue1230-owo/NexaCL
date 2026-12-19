"""Run independent test executables or release test modules in bounded parallel processes."""
import argparse
from concurrent.futures import ThreadPoolExecutor, as_completed
from contextlib import nullcontext
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import time

ROOT = Path(__file__).resolve().parents[1]
# Start long suites first. Each process retains its own fixture order and environment.
MANAGED = {
    "services": "Nexa.Services.Tests",
    "desktop": "Nexa.Desktop.Tests",
    "architecture": "Nexa.Xsr.ArchitectureTests",
    "avalonia": "Nexa.Xsr.Renderer.Backend.Avalonia.Tests",
    "themes": "Nexa.Services.Themes.Tests",
    "runtime": "Nexa.Xsr.Runtime.Tests",
    "sidecar": "Nexa.Sidecar.Tests",
    "renderer": "Nexa.Xsr.Renderer.Tests",
    "nxml": "Nexa.Xsr.Renderer.Nxml.Tests",
}


def managed_commands(suites, configuration, jobs):
    projects = json.loads((ROOT / "eng/architecture/projects.json").read_text(encoding="utf-8"))
    for name in suites:
        project = MANAGED[name]
        directory = ROOT / projects[project] / "bin" / configuration / "net10.0"
        assembly = directory / (project + ".dll")
        if not assembly.is_file():
            raise SystemExit(f"Missing {assembly}. Run dotnet build NexaCL.slnx -c {configuration} first.")
        # The services suite starts worker processes using its own executable path.
        app = directory / (project + (".exe" if os.name == "nt" else ""))
        if name == "services" and not app.is_file():
            raise SystemExit(f"Missing {app}. Build the services suite with UseAppHost=true.")
        if name == "services" and jobs > 1:
            count = min(jobs, 3)
            for index in range(1, count + 1):
                yield f"services[{index}/{count}]", [str(app), "--shard", str(index), str(count)]
            continue
        command = [str(app)] if name == "services" else ["dotnet", str(assembly)]
        if name == "architecture":
            command.extend(["--repo-root", "."])
        yield name, command


def release_commands():
    # Signing fixtures own temporary GnuPG homes. Keep modules in separate interpreters.
    modules = sorted((ROOT / "eng/release").glob("test_*.py"))
    if not modules:
        raise SystemExit("No release test modules found")
    for module in modules:
        yield module.stem, [sys.executable, "-X", "utf8", "-m", "unittest", "discover",
                            "-s", "eng/release", "-p", module.name]


def run(command):
    start = time.monotonic()
    # Some service fixtures and their worker children use fixed temporary names.
    scratch = tempfile.TemporaryDirectory(prefix="nxs-") if "--shard" in command else nullcontext()
    with scratch as root:
        env = dict(os.environ, TEMP=root, TMP=root, TMPDIR=root) if root else None
        result = subprocess.run(command, cwd=ROOT, env=env, stdout=subprocess.PIPE, stderr=subprocess.STDOUT,
                                encoding="utf-8", errors="replace")
    return result, time.monotonic() - start


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("suites", nargs="*", help="Managed suites (default all): " + ", ".join(MANAGED))
    parser.add_argument("--release", action="store_true", help="Run the Python release tests instead")
    parser.add_argument("-c", "--configuration", choices=["Debug", "Release"], default="Release")
    parser.add_argument("-j", "--jobs", type=int, default=min(3, os.cpu_count() or 1))
    parser.add_argument("-v", "--verbose", action="store_true", help="Include successful test output")
    args = parser.parse_args()
    if args.jobs < 1:
        parser.error("--jobs must be positive")
    if args.release and args.suites:
        parser.error("--release cannot be combined with managed suites")
    if set(args.suites) - MANAGED.keys() or len(args.suites) != len(set(args.suites)):
        parser.error("Select unique suites from " + ", ".join(MANAGED))
    if args.release:
        commands = list(release_commands())
    else:
        commands = list(managed_commands(args.suites or MANAGED, args.configuration, args.jobs))
    start = time.monotonic()
    failed = []
    with ThreadPoolExecutor(max_workers=args.jobs) as pool:
        pending = {pool.submit(run, command): name for name, command in commands}
        for future in as_completed(pending):
            name = pending[future]
            try:
                result, elapsed = future.result()
            except OSError as error:
                failed.append(name)
                print(f"FAIL {name}: {error}", flush=True)
                continue
            if result.returncode:
                failed.append(name)
            print(f"{'FAIL' if result.returncode else 'PASS'} {name} ({elapsed:.2f}s)", flush=True)
            if result.returncode or args.verbose:
                print(result.stdout, end="", flush=True)
    print(f"{len(commands) - len(failed)}/{len(commands)} test processes passed in {time.monotonic() - start:.2f}s")
    return int(bool(failed))


if __name__ == "__main__":
    sys.exit(main())

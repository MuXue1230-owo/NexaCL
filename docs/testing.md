# Verification entry points

English | [简体中文](testing.zh-CN.md)

Run from the repository root. Build before checks that inspect compiled assemblies. Do not concurrently rebuild the same `bin/obj` outputs while a suite uses them.

Managed runtime tests exercise the kernel and in-process protocols. The six tests
that start or supervise executable Sidecar packages run in the NativeAOT runtime
suite. Its test packages contain only the standalone image and fixture data.
The Windows, Linux and macOS CI jobs require this suite explicitly. To run it
locally with a native toolchain, publish `tests/runtime/Nexa.Xsr.Runtime.Tests`
with `dotnet publish -c Release -p:PublishAot=true -o artifacts/runtime-aot`
and run the published `Nexa.Xsr.Runtime.Tests` executable with `--require-native-packages`.
This option fails on a managed build. Leave antivirus protection enabled.

```sh
dotnet restore NexaCL.slnx
dotnet build NexaCL.slnx -c Release --no-restore
python eng/test.py
python eng/test.py --release
python eng/sidecar/generate_host_business.py --verify-all
python eng/xsr/generate_service_wire.py --check-sidecar
python eng/xsr/generate_account_routes.py --check
python eng/xsr/generate_host_service_catalog.py --check
dotnet format NexaCL.slnx --no-restore --verify-no-changes --diagnostics IDE0055 IMPORTS
```

The runner uses the existing Release build and runs nine managed suites with up to three workers by default. The large services suite is split across up to three processes, each with a separate temporary directory. Each test runs once. The summary counts processes. Use `-j 1` to reproduce a serial run or `-v` to see successful test logs.

On Linux the X11 probe needs a display, for example `xvfb-run -a python3 eng/test.py`. Use `python eng/test.py sidecar runtime` for focused checks. With `--release` the runner discovers Python release test modules in separate processes. See the platform workflows for native-port probes.

Most suites are executable programs; an empty `dotnet test` result is insufficient. `eng/architecture/verify_layout.py` checks project locations, references, dependency ownership, and documentation links.

Pushes to `main` and pull requests run just one Linux job in `architecture.yml`. It checks project layout, allowed dependencies, the native Host service catalog, generated Sidecar contracts and XSR boundaries. The solution filter builds the assemblies needed to resolve both managed and native service references. The full workflow still checks instrumentation. To reproduce the daily job from a clean checkout, run

```sh
python eng/architecture/verify_layout.py
python eng/xsr/generate_host_service_catalog.py --check
python eng/sidecar/generate_host_business.py --verify-all
dotnet build eng/architecture/Nexa.Architecture.slnf -c Release -p:NexaAutomaticFunctionPatches=false
dotnet run --no-build --project tests/architecture/Nexa.Xsr.ArchitectureTests -c Release -- --repo-root .
```

Run `xsr-ci.yml` manually for the full matrix covering service and desktop behavior, instrumentation, NXML, themes, formatting, NativeAOT and trimming. The native engines, platform integrations, Windows installer, shared packages, modpack benchmark and locked Sidecar builds each have a separate manual workflow.

For a release, `launcher-build.yml` validates six-RID release closure, reproducibility, real windows, the signed Sidecar, installers, update transactions, complete packages, differential reconstruction, and distribution signatures.

Run graphical and OS integration checks on their native platforms. Record unavailable displays, permissions, credentials, or hardware. Historical reports are not current evidence. Do not hide failures by relaxing dependencies, swallowing exceptions, removing checks, or weakening security contracts.

Resource fingerprints retain the provider's exact SHA and whitespace-filtered Murmur2 identities.
The normalization loop selects hardware-accelerated 256-bit vectors, 128-bit vectors
(including ARM64 AdvSimd), or a scalar fallback. No machine-wide instruction-set
requirement is added. After building, exercise the managed dispatch paths on x64:

```sh
dotnet tests/app/Nexa.Services.Tests/bin/Release/net10.0/Nexa.Services.Tests.dll "file fingerprints"
DOTNET_EnableAVX2=0 DOTNET_EnableAVX512F=0 dotnet tests/app/Nexa.Services.Tests/bin/Release/net10.0/Nexa.Services.Tests.dll "file fingerprints"
DOTNET_EnableHWIntrinsic=0 dotnet tests/app/Nexa.Services.Tests/bin/Release/net10.0/Nexa.Services.Tests.dll "file fingerprints"
```

These cases compare against a scalar reference at vector and stream-read boundaries.
Managed feature switches do not establish NativeAOT or ARM64 execution coverage;
run the same case in the published test executable on each target platform.

Download lifecycle regressions cover new callers arriving while a canceled writer
is retiring, independently canceled waiters, failing cancellation callbacks, and
release of per-artifact cache coordination after the last active or queued user.
DoH tests stall the response body after headers to verify that the request deadline
still triggers fallback while explicit caller cancellation propagates. They also check
that any DoH failure, including unexpected exception types, resolves through system DNS;
that a failing endpoint is skipped for a cool-down while NXDOMAIN answers keep it healthy;
and that a DoH answer the network cannot connect to is retried with the system resolver's
addresses, after which that host keeps using system DNS for a while.

`ResourceInstalledFilterScansInventoryOnce` exercises the real resource-page toggle
with 5,003 installed files, merged provider identities, disabled mods, and a non-mod
result. It bounds inventory enumeration rather than relying on timing: the fixture
visits 5,003 entries with the index, compared with 25,012 before the optimization.

File I/O regressions check failed-write temporary-file cleanup (including cancellation),
byte-unit admission for HTTP resume ranges, and an 8 MiB read allocation budget.
The read uses one result array while preserving size-limit, truncation, and growth
checks; the allocation test compares bytes rather than wall-clock timing.

Exceptional retirement tests inject a failing response-stream disposal and a failing
cache cancellation callback. Retired HTTP transports must still release their lease,
and asynchronous cache disposal must drain detached producers before surfacing the
callback failure, including overlapping disposal calls.

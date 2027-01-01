# Launcher and Sidecar source builds

Ordinary NexaCL builds keep Sidecar processes outside the Host project graph.
The **Build launcher and locked Sidecars** workflow and the six-target
**Launcher Build** matrix share the same source verification and native build steps.

## Reviewed inputs

| Component | GitHub repository | Lock under `eng/release` |
| --- | --- | --- |
| Market | [MuXue1230-owo/NexaCL-Market-Sidecar](https://github.com/MuXue1230-owo/NexaCL-Market-Sidecar) (private) | `market-sidecar-source.lock.json` |
| Plugin | [MuXue1230-owo/NexaCL-Plugin-Sidecar](https://github.com/MuXue1230-owo/NexaCL-Plugin-Sidecar) (public) | `plugin-sidecar-source.lock.json` |

The MCP Sidecar is built from this checkout at the exact launcher commit.
Its registration, generated bindings and native binary ship with the launcher.
The [assistant guide](assistant.md) describes setup, validation and revocation.

Both locks pin full SHA-256 Git commit IDs, one shared Host ABI commit,
the component runtime version and the minimum compatible launcher version.
The Host ABI identifies the contract used to build the shared packages.
The current launcher commit identifies the application under test.
Check both Sidecar reference files and the launcher package manifest before
changing either lock. Updating the ABI requires reviewing both Sidecars together.

Market 1.3.3 declares its first-run controls for the Host to render and retains
the older page for compatible clients without native step support. Its minimum
Host remains NexaCL 2.0.0.alpha.38.

Market 1.3.2 requires NexaCL 2.0.0.alpha.38. It restores access to local
friend settings and screenshot previews. Sharing opens a Host dialog to
choose and confirm an instance before packaging it without world saves.
The store and product pages are available to signed-in users. Market also offers local plugin management
on the account page while signed out. Missing or incompatible Plugin runtimes
leave the store usable with installation unavailable. The Plugin
0.2.0-alpha.15 lock still requires NexaCL 2.0.0.alpha.37. The Host ABI stays pinned.
The minimum identifies a compatibility boundary for the next build and does
not initiate a release.

Alpha 36 keeps Market 1.2.1 and Plugin 0.2.0-alpha.14. Alpha 35 keeps
Market 1.2.0 and Alpha 34 keeps its original Market 1.1.2.

## Verify the three repositories without publishing

In NexaCL Actions, run **Build launcher and locked Sidecars** on `main`, or use
`gh workflow run sidecar-sources.yml -R MuXue1230-owo/NexaCL --ref main`.
This job builds Nexa.Desktop and three native images on Linux x64. It runs
the Market contract and process checks, generates Wasm fixtures from the
Plugin checkout, runs the Worker suites, and starts the packaged native Worker
in isolation. It exercises the MCP adapter using an isolated profile and checks
the three images against their source revisions and the workflow run. The desktop
Host loads the MCP declarations over real IPC without activation. The job creates
no tag, release or distribution artifact.

Plugin checkout uses the default read-only workflow token. In NexaCL Actions
secrets, configure `MARKET_SIDECAR_READ_TOKEN` for the private Market repository
alone with read-only Contents permission. Only its checkout receives this token.
A missing token stops the Market step. A successful metadata job or a successful
independent repository build cannot establish a successful joint build.

For an isolated local check, use clean checkouts at the locked commits with
their GitHub HTTPS origins. Install the pinned .NET SDK, the platform NativeAOT
toolchain, Python 3.12, PowerShell 7 and Clang with wasm-ld. From the launcher
root, set `RID`, `PLUGIN`, `MARKET` and `WORK` to the native target, the two
checkout paths and an empty scratch directory outside the repositories.

```bash
dotnet build src/app/Nexa.Desktop/Nexa.Desktop.csproj -c Release \
  -p:XsrVersionChannel=ci -p:XsrCommitShort="$(git rev-parse HEAD | cut -c1-6)"
common=(--local --output "$WORK/out" --provenance "$WORK/proof" --rid "$RID")
python eng/release/sidecar_ci.py build --component plugin --checkout "$PLUGIN" "${common[@]}"
python eng/release/sidecar_ci.py build --component market --checkout "$MARKET" "${common[@]}"
python eng/release/sidecar_ci.py assistant "${common[@]}"
python eng/release/sidecar_ci.py verify "${common[@]}"
```

Local outputs are unsigned. The release pipeline rejects local evidence.

## Release checks

The launcher matrix compiles each image on its target runner. Only Wasm test
fixtures built in the same run travel between runners before native compilation.
On macOS the runner signs native executables ad hoc before hashing them.
Each image record binds its repository, commit, Host reference, runtime versions,
RID, size, SHA-256 digest, launcher commit and run ID. Packaging requires three
records before signing. The production Host must admit all three signed images.
Distribution checks all eighteen records against the six portable archives.
Only Market and Plugin are exported as independent updates. Each component
catalog contains these two entries. macOS sealing preserves the signed bytes.
`NexaCL-Update` mirrors the verified public assets.

## Market refresh without a launcher release

The launcher updater offers Sidecar updates only from the signed catalogs of the
newest launcher release in its channel, and a release without launcher packages
breaks launcher update discovery. A Market-only update therefore rewrites the
Market part of that existing release instead of creating a new tag.

1. Merge the Market change and update `market-sidecar-source.lock.json` (commit,
   `runtimeVersion`) through a reviewed pull request.
2. Run **Refresh Market Sidecar in a published release** from `main` with the
   release `tag` and the exact `expected_sha` of that reviewed commit.

The workflow builds Market from the lock on all six RIDs. `refresh_sidecars.py` verifies the
published `SHA256SUMS` and catalogs with the pinned key, refuses anything but a
higher Market runtime version, then rewrites only the six Market images, the six
catalogs and `SHA256SUMS` (signed again). Installers, portable packages,
`Nexa-Release.json` and differential packages keep every published byte, so the
launcher's own update verification is unaffected; portable packages keep the
Market they bundled and the updater replaces it after install. Images upload
before checksums and catalogs, so a catalog never names unpublished bytes.

The update repository mirrors the result on its next scheduled run. It verifies
the complete source distribution and replaces only that Market update set
(`publish_updates.refresh_sidecars`). Any other differing byte is still refused.

## Verification boundary

Run the desktop test harness with `--sidecar-process-fixture <absolute .nsc path>`
to check the real Host handshake, registration and initial snapshot. It shuts
down at Ready. To also exercise activation and the first empty activity query,
append `--signed-out-exchange` only in an isolated OS profile with no saved login.
Activation can restore a session from the system credential store.

The local release tests exercise real GPG signatures, archive export, altered
hashes, mismatched runtime sets, duplicate identities and macOS sealing failure
recovery. The non-publishing job covers one native target. A release requires successful
native builds and verified portable archives on every supported target.

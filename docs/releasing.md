# Releasing

English | [简体中文](releasing.zh-CN.md)

Publish new releases from [MuXue1230-owo/NexaCL](https://github.com/MuXue1230-owo/NexaCL).
Verify the source, builds for six targets, distribution signatures, visitor downloads and the separate update mirror.
Use [MuXue1230-owo/NexaCL-Update](https://github.com/MuXue1230-owo/NexaCL-Update) from Alpha 36 onward. Install the [publisher template](../eng/release/updates-repository/) and the reviewed `GPG-PUBLIC-KEY.asc` there. Leave the previous mirror unchanged. The update repository needs only the public key and its own workflow token.

For an existing signed release such as Alpha 34, match the historical source tree
and attach the original assets to a draft at that commit. Verify the signed manifest,
every detached signature and the uploaded SHA-256 digests before publication.
Pushing a version tag starts a fresh build. The published-release handler skips
a draft that already contains `SHA256SUMS.asc`. The numbered steps below cover new builds.

Run `pwsh -NoProfile -File eng/release/configure_publisher.ps1` from a trusted Windows checkout for a names-only inventory. Use `-SelfTest` to exercise disposable signing keys offline. With `-Apply`, the script provisions a dedicated OpenPGP key and Explorer signing identity and stores their recovery bundle under the Windows user's DPAPI protection. Back it up securely. Never use a personal Git signing key as a release key. The repository and runtime fingerprints must match before publishing.

Use `-Apply -IncludeServiceInputs` only on a trusted workstation. The script checks existing Secret names and recognizes configured OAuth Variables. It fills missing entries without overwriting existing ones.

Official packaging requires both Microsoft and LittleSkin application IDs. Within each row, the first nonempty Secret wins. If it is absent, the workflow checks Actions Variables in the same order.

| Provider | Names in priority order |
| --- | --- |
| Microsoft | `PCL_MS_CLIENT_ID`, `MS_CLIENT_ID`, `CLIENT_ID` |
| LittleSkin | `PCL_LITTLESKIN_CLIENT_ID`, `LITTLESKIN_CLIENT_ID` |

Only public OAuth IDs can use Variables. Use Secrets for `MARKET_SIDECAR_READ_TOKEN` with read-only Contents access to Market, the API client certificate and private key in `PCLN_API_CLIENT_PFX_BASE64`, and publisher signing credentials. Keep all values out of logs, outputs and command arguments.

Launcher builds are keyless for CurseForge. Check the public payload with `eng/release/verify_public_catalog.py`. Before publishing a version that advertises live queries, verify the scope of the third-party grant and the live gateway separately. Provider credentials never belong in the launcher repository's build inputs.

Pushes to `main` and pull requests run only the [architecture checks](testing.md). They do not start Launcher Build or read publishing credentials. To check the release tools locally, use `python eng/test.py --release`. Version tags, release events and manual packaging require both IDs and the remaining publisher inputs. Launcher Build checks the two Sidecar locks before calling `launcher-package.yml`. It passes the resolved IDs as masked workflow secrets and injects them as MSBuild environment properties for publishing and UI reproducibility checks. Without an Explorer signing identity the Windows installer workflow still builds and tests the helper and native fixtures.

Alpha 35 changes the release key. The [new fingerprint](security.md) also needs to be pinned on the update mirror before publication. Clients through Alpha 34 need a one-time manual upgrade from the public release page. The previous public key is only used to authenticate legacy differential sources.

1. Set the canonical version in `eng/xsr/Xsr.Version.props`, commit source and maintainer-written notes, and run the full XSR validation workflow manually on that commit.
2. Create a draft prerelease with nonempty notes for the exact full commit SHA; create/push `v<version>`.
3. Launcher Build verifies six RIDs and builds native modules, JVM Host, helper, installers, and portable packages. If its token cannot read the draft, supply the same notes through `release_notes`.
4. Distribution requires all 18 full packages. It admits up to five compatible trusted historical versions, builds/reconstructs differentials, verifies embedded Sidecar signatures/provenance, signs the full distribution, and verifies it in an independent public-key environment.
5. Upload assets to the existing draft while retaining notes. Drafts are not automatically published. Publish only after complete jobs, asset inventories, and signatures pass.
6. Dispatch Publish verified updates in `MuXue1230-owo/NexaCL-Update` with the same tag. It verifies source bytes/signatures before publication. Check target metadata/assets against the source.

```sh
gh workflow run launcher-build.yml --ref v2.0.0.alpha.N -F release_notes=@/path/to/RELEASE.md
gh release edit v2.0.0.alpha.N --draft=false --prerelease --latest=false
gh workflow run publish.yml --repo MuXue1230-owo/NexaCL-Update -f tag=v2.0.0.alpha.N
```

Alpha/Beta remain prereleases. Full packages comprise per-architecture Windows Setup/MSI/ZIP, Linux DEB/RPM/AppImage/TAR, and macOS DMG/TAR. Signed metadata includes `SHA256SUMS`, `Nexa-Release.json`, and `Nexa-Delta.json` when differentials exist.

Publishing a signed draft already containing `SHA256SUMS.asc` skips rebuilding to protect immutable bytes. Retain failure logs and retry failed jobs without moving public tags, replacing assets, or bypassing signatures. Scheduled update synchronization may lag its fifteen-minute interval; manual synchronization still requires actual success.

Source Actions Secrets hold release private keys; the update repository needs public keys only. OpenPGP does not replace Windows Authenticode, Apple Developer ID, or notarization. This guide does not claim those OS credentials are configured.

## Independent Sidecar inputs

Launcher CI builds both Market and Plugin from their reviewed source locks.
It checks the native images against this run's records for all six targets
before exporting the signed update catalogs. Ordinary Host builds remain independent.
Follow [the Sidecar build procedure](sidecar-release-inputs.md) to check
the three repositories together without publishing a launcher release.

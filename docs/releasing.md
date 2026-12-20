# Releasing

English | [简体中文](releasing.zh-CN.md)

Publish new releases from [MuXue1230-owo/NexaCL](https://github.com/MuXue1230-owo/NexaCL).
Verify the source, builds for six targets, distribution signatures, visitor downloads and the separate update mirror.
The mirror must run the publisher template for this repository before synchronizing a new version.

For an existing signed release such as Alpha 34, match the historical source tree
and attach the original assets to a draft at that commit. Verify the signed manifest,
every detached signature and the uploaded SHA-256 digests before publication.
Pushing a version tag starts a fresh build. The published-release handler skips
a draft that already contains `SHA256SUMS.asc`. The numbered steps below cover new builds.

Run `pwsh -NoProfile -File eng/release/configure_publisher.ps1` from a trusted Windows checkout for a names-only inventory. Use `-SelfTest` to exercise disposable signing keys offline. With `-Apply`, the script provisions a dedicated OpenPGP key and Explorer signing identity and stores their recovery bundle under the Windows user's DPAPI protection. Back it up securely. Never use a personal Git signing key as a release key. The repository and runtime fingerprints must match before publishing.

Use `-Apply -IncludeServiceInputs` only when the current process holds provider-issued values. It fills missing repository secrets without printing them or replacing existing entries. Set `MARKET_SIDECAR_READ_TOKEN` to a separate fine-grained token limited to read access to Market contents. Supply a registered Microsoft application ID in `CLIENT_ID`, `MS_CLIENT_ID` or `PCL_MS_CLIENT_ID`, a CurseForge-issued `CURSEFORGE_API_KEY` and the Base64-encoded Cloudflare API client certificate with its private key in `PCLN_API_CLIENT_PFX_BASE64`. LittleSkin is optional. Keep the credentials out of source files, workflow outputs and command arguments.

On ordinary branch pushes outside `Nexa-MC/NexaCL`, a missing packaging input limits Launcher Build to the release tests and metadata checks. A tag, release or manual packaging run instead fails before provisioning the six runners. This check also compares the independently published Worker artifacts with the required source record. Without an Explorer signing identity the Windows installer workflow still builds and tests the helper and native fixtures.

Alpha 35 changes the release key. The [new fingerprint](security.md) also needs to be pinned on the update mirror before publication. Clients through Alpha 34 need a one-time manual upgrade from the public release page. The previous public key is only used to authenticate legacy differential sources.

1. Set the canonical version in `eng/xsr/Xsr.Version.props`, commit source and maintainer-written notes, and run source CI.
2. Create a draft prerelease with nonempty notes for the exact full commit SHA; create/push `v<version>`.
3. Launcher Build verifies six RIDs and builds native modules, JVM Host, helper, installers, and portable packages. If its token cannot read the draft, supply the same notes through `release_notes`.
4. Distribution requires all 18 full packages. It admits up to five compatible trusted historical versions, builds/reconstructs differentials, verifies embedded Sidecar signatures/provenance, signs the full distribution, and verifies it in an independent public-key environment.
5. Upload assets to the existing draft while retaining notes. Drafts are not automatically published. Publish only after complete jobs, asset inventories, and signatures pass.
6. Dispatch Publish verified updates in `Nexa-MC/NexaCL-Update` with the same tag. It verifies source bytes/signatures before publication. Check target metadata/assets against the source.

```sh
gh workflow run launcher-build.yml --ref v2.0.0.alpha.N -F release_notes=@/path/to/RELEASE.md
gh release edit v2.0.0.alpha.N --draft=false --prerelease --latest=false
gh workflow run publish.yml --repo Nexa-MC/NexaCL-Update -f tag=v2.0.0.alpha.N
```

Alpha/Beta remain prereleases. Full packages comprise per-architecture Windows Setup/MSI/ZIP, Linux DEB/RPM/AppImage/TAR, and macOS DMG/TAR. Signed metadata includes `SHA256SUMS`, `Nexa-Release.json`, and `Nexa-Delta.json` when differentials exist.

Publishing a signed draft already containing `SHA256SUMS.asc` skips rebuilding to protect immutable bytes. Retain failure logs and retry failed jobs without moving public tags, replacing assets, or bypassing signatures. Scheduled update synchronization may lag its fifteen-minute interval; manual synchronization still requires actual success.

Source Actions Secrets hold release private keys; the update repository needs public keys only. OpenPGP does not replace Windows Authenticode, Apple Developer ID, or notarization. This guide does not claim those OS credentials are configured.

## Independent Sidecar inputs

The release pipeline builds Market from its reviewed source commit and exports its
signed images and update catalogs to the independent update source. PluginSidecar
is included when `plugin-sidecar.lock.json` records a successful reviewed
six-platform build. Ordinary Host builds remain independent.
Follow [the Sidecar input procedure](sidecar-release-inputs.md) to produce,
review and enable those artifacts. A missing lock means the plugin-enabled
release is still pending, not that a placeholder package can be published.

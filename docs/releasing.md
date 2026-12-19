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

On branch pushes outside `Nexa-MC/NexaCL`, a checkout with neither a Market token nor a publisher key runs the release tests and metadata checks only. Without an Explorer signing identity the Windows installer workflow still builds and tests the helper and native fixtures. The job notices identify missing signing coverage. Tags, releases and manual packaging runs always require the actual credentials.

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

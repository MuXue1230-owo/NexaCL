# Versioning

Full Git revisions in build and acceptance records are 64 hexadecimal digits for
SHA-256 repositories and 40 for SHA-1. The CI product suffix always uses the
first six digits. See [repository migration](repository-migration.md).

Product versions use these exact forms:

| Channel | Canonical form |
| --- | --- |
| Stable | 2.0.0 |
| Alpha | 2.0.0.alpha.N |
| Beta | 2.0.0.beta.N |
| CI | 2.0.0.ci.ffffff |

The CI suffix is a lowercase six-digit hexadecimal commit identifier. `eng/xsr/Xsr.Version.props`, release tooling, and tests validate sequences and encoding. Tags prefix the canonical version with `v`. Alternative directory names, display strings, or SemVer rewrites cannot replace the formal product identity.

For MSBuild and NuGet only, CI builds use `2.0.0-ci.gffffff`. The `g` makes the
commit identifier nonnumeric: a real commit such as `051029` would otherwise
produce `2.0.0-ci.051029`, which NuGet rejects because numeric prerelease
identifiers cannot have leading zeroes. The product identity remains
`2.0.0.ci.051029`; display text, update metadata, and release tags keep that form.
`eng/xsr/test_version.py` restores a project graph with numeric and hexadecimal
commit identifiers and checks both identities.

`eng/xsr/Xsr.Version.props` defines the source default, independently of GitHub Release publication status. The official entry point supplies the product version to Host and UI, whose native image versions are fixed independently. Engine image versions, the Sidecar version, and shared NuGet versions are managed separately from Alpha sequence numbers.

Each public version identifies immutable bytes. Source changes require a new release version. [Release metadata](../eng/release/metadata.py) derives the channel and product identity from Git refs. [UpdateVersion](../src/modules/updates/Nexa.Services.Updates.Contracts/Updates/UpdateVersion.cs) defines version ordering.

### Channel downloads and differential history

The website and each distribution repository offer the highest canonical public
version in each of the alpha, beta and stable channels. Drafts, CI builds and
publication order do not affect version ordering. A release with a missing or
unverified replacement must not cause the previous packages to be retired.

After publication, CI verifies the publisher signatures and signed manifest of
the replacement and the superseded packages, archives the exact eighteen full
packages in an unpublished recovery draft in the same repository and checks the
uploaded bytes before removing just those eighteen public assets. Deltas, update
indexes, signed manifests, signatures, checksums, independent Sidecars, release
notes and tags remain public. No release or tag is deleted or rewritten.
If an upload is interrupted a retry can reuse only identical bytes. The signed
manifest remains authoritative when building future deltas from a recovery draft.
The updater only accepts the existing pinned publishers.

### Required updates

The reviewed [update policy](../eng/release/update-policy.json) contains a single
`requiredVersion` field. Leave it null for ordinary releases. To require a new
release for earlier clients on the same channel, set the exact dotted version
without a tag prefix in the source revision for that release. CI versions are
ineligible. A later release needs a new explicit decision. Never attach a
policy to an existing release.

The publisher signs `Nexa-Update-Policy.json` alongside the unchanged release
manifest. The independent mirror checks both signatures and copies the same
files. Older clients continue to offer a normal update. A supported client
enforces the policy only after a successful check and verification. A failed
automatic install offers retry, manual installation from the release page or
exit. Keep the user's data folder when installing manually.

With all six platforms, both Sidecars and five source versions for deltas,
the mirror accepts 138 signed assets, or 140 including a required policy
and its detached signature. Discovery reads up to three pages of ten releases.
Alpha 36 checks a single page of 30 with a 4 MiB limit and ignores the policy.
If discovery fails there, install the latest signed build manually.

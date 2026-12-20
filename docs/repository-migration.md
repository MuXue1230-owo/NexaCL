# Source-directory migration

## Git history and repository identity

The `main` branch at [MuXue1230-owo/NexaCL](https://github.com/MuXue1230-owo/NexaCL)
uses Git SHA-256 objects. Its root is the XSR clean-slate snapshot from
[7100aa043](https://github.com/Nexa-MC/NexaCL/commit/7100aa043d17c24a711ff78a5b7444ce130676fc).
The import through [196839060](https://github.com/Nexa-MC/NexaCL/commit/196839060761c08821ccc9592b1b552b8ccbc398)
preserves 985 commits, including 13 merges, with their original files, authors,
dates and messages. Commit IDs change. Signatures over the old objects remain
verifiable only in the original repository. [Alpha 34](https://github.com/MuXue1230-owo/NexaCL/releases/tag/v2.0.0.alpha.34)
uses the matching [SHA-256 source snapshot](https://github.com/MuXue1230-owo/NexaCL/commit/9b987a113bea115a977cf26d86eac53568cf6c25fa2dc7f629a694d6af2efbd0).
Its 102 original files include 51 detached signatures. Older releases and
the independently pinned Sidecar inputs keep their original locations.

New launcher builds query this public repository first. A missing GitHub
repository allows a lookup on the previous distribution mirror. Asset URLs
must match the responding repository and tag. The update helper verifies the
pinned release key, signed manifest and package hashes before activation.
Existing signed clients retain their original routes and key. The first upgrade
to Alpha 35 or later requires a verified full installer or portable package from
the new release page. See [the key transition](security.md).

Clone the SHA-256 repository into a new directory with Git 2.30 or newer.
Use `git rev-parse --show-object-format` to check the local format. Keep uncommitted
work in the original checkout until it can be ported and reviewed separately.

## Source layout

Sources formerly spread across the root and `native/` moved into `src/`, grouped by capability and protocol. Tests follow feature ownership; tools distinguish compilers, probes, and benchmarks. Current documentation was rebuilt, while Git history and public Releases retain historical material.

The source layout migration preserved all 101 C# project identities at the time, along with assemblies, public contracts, native exports, and the eleven-module distribution. It left user configuration, installation layout, and published Alpha 19 bytes unchanged. The dependency baseline moved to [project-references.json](../eng/architecture/project-references.json) without expanding permissions. See [projects.json](../eng/architecture/projects.json) for the current project inventory.

Adaptations remove directory-depth instrumentation assumptions, update compiler references/source mapping, and align protocol generation, NativeAOT builds, linked assets, tests, CI, and solution groups with disk layout.

Acceptance requires consistent project/dependency inventories, valid references, unchanged generated code, complete build/architecture checks, actual UI instrumentation coverage, and six-platform native/package CI. See [testing](testing.md); actual executed logs and workflows establish results.

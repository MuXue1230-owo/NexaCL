# Wardrobe and Unicode launch migration

## Account boundaries

An offline account owns up to two local PNGs. Only its selection stamp can preview
or replace one slot. A write carries the displayed bytes and never reopens a
changed path. Empty bytes clear just the named slot. The existing PNG validator
checks dimensions, data and CRC under the 1 MiB limit. Onboarding accepts Unicode
letters, decimal digits and underscore up to 16 UTF-16 code units. The exact name
continues to determine the vanilla offline UUID unless the user supplied a UUID.

The private Accounts service adds preview query 107 and command 24 through the
generated numeric binary routes. These operations are absent from the public
Sidecar API. The standalone Accounts engine and launcher must be built from
the same tree. Existing offline account records retain their on-disk shape.

Microsoft cape cards come from that account's Minecraft inventory. LittleSkin
uses its closet for both slots and the selected character's texture IDs for
the equipped state. Neither inventory is populated from offline files.

## Game process

The Windows JVM Host requests a UTF-8 process code page in its own manifest.
Modern HotSpot receives UTF-8 options there, while older runtimes retain their
native encoding and the existing short-path fallback. File aliases are limited
to filesystem paths and Forge's exact ignore-list names. Equal text in a custom
system property is preserved. Windows HotSpot can fail to decode supplementary
characters in local classpath entries, including after a short-path expansion.
The isolated host lists only those entries as percent-encoded local file URIs
in a temporary manifest JAR. It preserves search order, restores the original
java.class.path property before main, and tries to remove the files at shutdown.
On Windows the JDK can retain a read lock until process exit. The process
service allocates a unique temporary directory and retries cleanup on exit,
including cancellation. The host removes the directory hint from its process
environment before starting Java. Only manifest names issued for that lease
are considered. There is no recursive cleanup or search of other temp paths.
There are no class files, keys, game arguments or remote URLs in this bridge.
If both launcher and game are killed, a small manifest can remain in the
temporary directory. Game arguments cross the bootstrap
as UTF-8 and are passed to Java as UTF-16 strings. There is no system code-page,
registry, proxy or certificate change.

The JVM smoke script exercises both local classes and a JAR containing spaces,
Chinese characters, a supplementary code point, a hash and a percent sign on
supported Windows JDKs. Its Java entry point checks the exact offline username,
working directory, classpath and removal of the private lease hint.

The account contract test publishes Media, Accounts and the independent caller
with the stable channel and the current repository version prefix. Its SDK
artifacts live under the test output so that cross-channel and cross-RID
builds do not overwrite the launcher's intermediate assemblies.

Only an explicitly customized offline account selects the existing verified
Authlib Injector and the per-launcher loopback server. The private random
profile path also scopes that profile's PNG paths. The endpoint only answers
local profile and texture GETs. It never proxies an upstream request. An
offline account with empty slots has no agent or listener requirement.
A remote server can enforce its own username policy or ignore local textures.

## Presentation and verification

The desktop projects textured cuboids through a per-image camera. Dragging
changes yaw and pitch. Button activation still cycles the seven preset views.
Idle frames reuse the same geometry. A cape card or a local cape preview renders
only the cape mesh. A missing cape keeps the empty image placeholder.

- Run `Nexa.Services.Tests` with `wardrobe`, `offline texture`, and `JVM`
  filters to cover profile admission, byte isolation, launch plans and loopback.
- Run `Nexa.Desktop.Tests --filter wardrobe` for interaction and layout. Use
  `--native-wardrobe-setup-preview <output>` for synthetic light, dark, rotated,
  offline and standalone cape captures via the actual Avalonia surface.
- Run `eng/release/verify_native_account_contracts.py --rid win-x64 --output <output>`
  for the native PNG decoder, private texture query, single-slot write and stale
  command rejection across separately compiled account runtimes.
- Run `eng/xsr/Test-JvmHost.ps1` and `eng/xsr/Test-JvmModCompatibility.ps1`
  with a published JVM Host. The Unicode fixture checks real classes, native
  library and working directories, a system property, and game arguments.

These fixtures never require a production account or a live Minecraft server.

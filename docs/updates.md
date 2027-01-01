# Updates and transactions

`src/modules/updates/` owns update contracts, discovery, transactions, native clients, and codecs. `nexa-updates` owns execution; `Nexa.Update.Helper` is an independent protected installer. UI projects state and submits intents.

Publisher identity is pinned to `70CB4C2BFA23C383E5DB86A3BCD2311337AC753B`; the public key is `GPG-PUBLIC-KEY.asc`. Signed manifests bind product, channel, version, runtime, configuration, filenames, sizes, and SHA-256. Source admission, downgrade protection, and actual content verification precede installation.

Alpha 35 introduces a new publisher key. Clients through Alpha 34 retain their previous routes and key. For the first upgrade, download the full package from the [new releases page](https://github.com/MuXue1230-owo/NexaCL/releases) and verify its version, fingerprint and detached signature. The [archived public key](../eng/release/keys/alpha-through-34.asc) (`5701218D69B531E1A7ED35BB6E31F5974A273AEE`) authenticates historical Alpha 1 through 34 packages only. Clients accept new releases under the current key.

The update publisher skips archived Alpha releases during channel synchronization. Explicit publication of an archived tag fails before any remote operation. Existing mirrors and the files older clients rely on stay in place.

Signed `Nexa-Delta.json` selects a platform differential matching the installed source. Target bytes and full-package digests are independently constrained. Missing, mismatched, or unreconstructable differentials fall back to an independently authenticated full package. Release tools verify reconstruction, not merely archive readability.

Portable updates and protected installations have separate permission paths. The installed protected helper verifies its location, publisher, and operation objects. It does not elevate an arbitrary downloaded helper. Transactions use a restricted object namespace, versioned slots, journals, recovery, activation, and rollback. Interruptions, replacement races, offline recovery, and failed restarts require platform evidence.

Launcher startup never waits for an update. The automatic check runs in the background after the window is shown. A portable installation downloads and stages a found update silently; a protected installation asks for OS authorization only when the user acts. A dialog then offers to update now (restart) or when the launcher next closes. Closing installs a not-yet-staged update after the window is gone, so the next launch starts the new version. Hiding the window to the tray (close or minimize to tray, not application-requested hides) installs if needed and restarts the new version with `--tray`, which returns it to the tray.

## Update center

The update center checks the launcher and registered Sidecars together. Only
pending work and problems need rows. A successful check with nothing to install
shows one status in the header. A failed check supersedes any earlier "current"
result. Check, install and restart apply to the queue. Each row shows its version,
progress, retry and restart status. A failed download leaves the remaining
items eligible. Changing channels retires old offers. A Sidecar requiring a
newer Host stays blocked until that version is running.

After installing a full package over a previous version, historical slot records
can remain in the installation directory. An older completed transaction does
not require another restart. A paused transaction at or below the running
version is no longer resumed. A valid pending upgrade still survives a check
or a channel change. Secondary actions remain accessible from the header even
when rollback is available and the launcher itself has no pending update.

Startup checks include Sidecars. A [registration](sidecar.md#registering-an-update-entry)
belongs to the authenticated session and expires with it. Each component keeps
its own signature verification and activation rules. The same UI handles managed
and native services. See [Sidecar release inputs](sidecar-release-inputs.md) for
the checks required when refreshing Market independently.

Update-source synchronization verifies source assets before publishing a complete
target release. Interrupted candidates remain drafts. A public version cannot
be replaced with rebuilt bytes of the same component.

Source-directory migration does not change user configuration, install layouts, distributed filenames, or update formats.

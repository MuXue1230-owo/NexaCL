# Architecture and dependencies

English | [简体中文](architecture.zh-CN.md)

## Navigation continuity

The shell owns two destinations for declarative navigation. A Sidecar appends
one native `NavigationItem` per root page to `#NavigationPages` (main section)
or `#NavigationFooterPages` (account and session destinations). The shell owns
placement, spacing, sizing, expansion and selection. It resolves links within
the contributing session, including root switches initiated inside another page.
Child pages keep the root selected and use the existing Host history. Older
relative mounts continue to work. The protocol and the built-in navigation IDs
are unchanged. The new targets and shared styles require Host 2.0.0.alpha.38.

The desktop shares its action, input and card styles with extension documents.
Choice groups use the same radio group, radio button, focus and moving indicator
as Settings. The Host handles sign-out confirmation through the existing
confirmation service. Only the owner can change its session after acceptance.

Before opening a Sidecar page or dialog, the Host waits for the requesting
session's data at admission, or a later projection from the same lease,
to reach its local presentation. Opens retain their place in the bounded
queue, with the same cancellation, ownership and deadline checks. Other
sessions proceed independently. These stamps are local and do not change
the page or dialog control protocols or expose mirror values.

The bundled Market has a retained product page. While the selected product and
the published product link disagree, the Host can present a read-only heading
from the clicked tile in that same session. It exposes no actions from a prior
product. Only a matching published link and a ready page can restore the
product controls. The Sidecar still owns eligibility, signing and acquisition.
The pending view uses the same compiled NXML template and read-only display
bindings as the destination. The Host leaves the session state, command routes
and arguments intact.

Opening plugin management from the bundled Market preserves the current page,
its scroll position and the invoking control in the Host history. This is a
single-use return path for the active Market command and the exact mounted
Plugin management page. Each session still opens only its own documents.
Regular subpage links remain local to one session. An unrelated open never
inherits this return path.

The Host owns page history, focus and the live destination. A controller may link
a decorative destination to a specific, still-live source entity in that tree.
The renderer uses the existing scene transition key for this presentation hint.
The key carries only the generation-checked local handle. It never includes
product or profile names, URLs, session data, or Sidecar payloads. Markup cannot
create a link by supplying an arbitrary transition name. No business operation
or change to the service or Sidecar wire contract is involved.

Presentation can interpolate a card, its image and its title, or a matching
texture crop and projected face. Only visible endpoints from adjacent pages
participate. A reversal continues from the displayed frame. A different route,
identity mismatch, missing image, revoked theme, hidden window or reduced motion
must not leave an outgoing overlay, an input target or a live bitmap lease.
Repeated content, progress and chat updates do not start page motion.

## Source revision identity

Launcher build provenance and acceptance evidence bind to a complete Git object ID
of 64 lowercase hexadecimal digits (SHA-256) or 40 for historical SHA-1 sources.
The six-digit CI product suffix stays unchanged. A source link must resolve to
the complete revision in the checkout's repository. Provider file checksums,
signing fingerprints, pinned external inputs and the signed update source keep
their existing formats and trust rules. See [repository migration](repository-migration.md).

## Commit signatures and release keys

Developers sign Git commits and tags with their personal signing keys.
The launcher verifies release files and executable Sidecars with a dedicated
publisher key. Keep the personal private key on the developer's machine. Never
store it in Actions or use it to sign packages.

Starting with Alpha 35 the launcher pins the new publisher key. Preserve the
Alpha 34 public key for verification of historical files and differential inputs
through Alpha 34 only. A key must match the version it signed. Older clients need
a manual installation to enter the new trust chain. Repository migration does
not change trust in an already installed client.

From Alpha 36, the launcher and Sidecars read the public release catalog at
`MuXue1230-owo/NexaCL` first. Only HTTP 404 permits a catalog lookup at
`MuXue1230-owo/NexaCL-Update`. The mirror publishes the original assets after
verifying their signatures against the same pinned publisher public key.
Before making a new draft public, the publisher compares every uploaded name,
size and SHA-256 digest with the verified local files, across all asset pages.
The mirror holds no signing credentials. The retired mirror is never a publication target.
Alpha 35 can discover Alpha 36 at the primary repository without a new key.

Launcher and Sidecar discovery inspect at most 30 releases in three pages of
ten, with a 4 MiB limit on each response. A next-page relation permits only
the next numbered request to the selected repository. Only a missing first
page permits a repository fallback. Errors on later pages abort discovery
before any package, catalog or update policy is selected.

### Required launcher updates

An exact version in the reviewed publisher configuration can request a required
update. The default is off. Packaging signs a separate version 1
`Nexa-Update-Policy.json` with the existing pinned publisher key and covers it in
the signed checksums. It binds the product, canonical target, release channel and
SHA-256 of the unchanged signed `Nexa-Release.json`. Earlier helpers retain their
strict release schema. Both mirror publication paths verify the same signed set.

Only the Updates service may mark a discovery result as required. It verifies
both signatures and validates the complete release manifest for the selected
platform, an exact channel match, a newer non-CI version and usable official
download paths. Metadata, release notes, network failures and unsigned or stale
policies cannot block a session. This decision is session-local and travels
through the existing generated binary contract. Settings still govern discovery.

Desktop surfaces the decision over ordinary launcher actions, preserving an
exit route, a manual release-page link and retry after failures. Existing games
stay running. Update installation, rollback protection, privilege boundaries
and restart checks remain with their current owners. Sidecar offers never
control this decision.

Private Market sources stay in the private repository or a reviewed build job.
Only compiled images and provenance tied to the reviewed revision can cross
into distribution. Verify all six image hashes before packaging and sign the
images with the same release key as the launcher.

Windows Explorer integration is optional. A fresh interactive installation visibly
preselects the Windows 11 context menu and explains that it trusts a dedicated,
pinned, non-CA signing certificate in LocalMachine/TrustedPeople for all users.
Users may deselect it. Unattended installations require an explicit task or
feature selection. No private key ships. An administrator-owned registry journal
records whether Nexa created the trust and which installation roots use it.
Rollback and removal drop that reference and delete only Nexa-created trust
after the final reference. The elevated installer owns machine trust and
user-context registration owns package identity. See `eng/release/windows.iss`,
`windows.wxs`, and the native ShellRegistration helper.

The application icon identifies the launcher channel. Alpha and Beta add
red and yellow badges respectively. Stable and CI retain the original artwork.
Installer and uninstaller branding uses a separate installation symbol.
Application shortcuts always use the launcher icon. The reproducible Artwork
engine carries both light and dark variants for every channel. The renderer
selects the built-in images from the product version already supplied by the
host, preserving explicit theme overrides and the existing native protocol.

Interactive Windows installers invoke the XSR setup flow as the original user
before optionally opening the launcher. The setup service alone commits the
per-user configuration directory, cache directory and default Minecraft library.
The version 1 storage locator accepts optional absolute cache and Minecraft paths.
Missing entries follow the data root as `cache` and `.minecraft`. Saved library
selection remains authoritative. Updating an existing installation preserves its
settings. Unattended and package-manager installs offer the same choices on first
interactive launch.

The installer writes a NexaCL.install marker in its application directory.
Both startup and updates check this marker at the stable root, including when
running a selected slot. It can only deny portable treatment. A custom install
directory never grants access to the protected system helper. It upgrades by
manual installation from the signed release's official page. A required update
still blocks ordinary actions until exit and installation of the newer version.

Portable distributions skip launcher setup and derive settings, cache, logs,
profiles and `.minecraft` from the stable executable directory outside any
activated update slot or macOS app bundle. Their single-instance and migration
records stay separate from installed copies. Explicit process data overrides
retain priority. This does not grant update privileges or accept optional consent.

Desktop owns the first ordinary close decision and persists the existing tray
policy via settings commands. Explicit exit, update restarts and OS shutdown
retain their existing routes. The window backend supplies normal client dimensions
in logical units and the maximize state. Desktop persists those facts per profile,
and the backend clamps them to the available work area on startup. Transient
minimize, tray and immersive presentation never replace the normal dimensions.

The existing Privacy and diagnostics page describes both telemetry tiers
even when portable startup skips onboarding. Necessary events retain only
their time, category, version, OS, architecture and outcome. Stable builds
keep an editable diagnostic preference. CI, Alpha and Beta continue to
explain why diagnostics are required. A memory benchmark must use an
isolated test transport that cannot send synthetic events to the live service.
Each telemetry cycle limits its drain to the work queued at sampling time.
An upload has a dedicated latency metric and cannot consume a general network
sample. Background admission is per batch, bounded by the tiered endpoint's
event and byte limits. No telemetry tier, sampling period or payload field changes.

Resource browsing starts as a single virtualized list. Switching between list
and card layouts changes only Desktop presentation, keeping the admitted pages,
install target and visible item anchor. Inline actions use the common expandable
capsule control in either layout. Only explicit user actions change the order.

The Plugin Sidecar only queries Host page visibility when ordinary guest pages
can consume it. Management-only documents do not require frame pulses. Existing
Host foreground checks, document ownership and navigation ordering still apply.

Startup loads settings metadata, effective values and navigation before
resolving deep links. Each settings page creates editors for the selected
section on its first visible frame, including direct startup navigation.
Startup presents a single themed mark and a compact status. Recovery retains
the complete scrollable error, retry, log and exit actions. The shell warms its
real layout at the selected size with a bounded offscreen target. Only idle
rasters use the smaller retention budget. Active leases retain the existing
admission rules. Splash and shell may share immutable translations while each
owns its language and transient lookup cache.

XSR separates execution coordination, business capabilities, and semantic presentation. NativeAOT distributions consist of in-process native modules and independent Sidecar processes.

```text
Bootstrap -> native Host -> UI main thread
                     |-> Accounts / Network / Minecraft / Updates
UI -> state replicas and intents -> typed clients -> native async ports
Services -> Contracts, Domain, Core and explicit platform interfaces
Host <-> Sidecar Protocol / Transport <-> independent extension process
```

Commands request actions; acceptance does not imply completion. Queries return cancellable results. State contains versioned facts, and events represent transient observations. Renderer reads state and emits intents without querying services or launching Sidecars. Controllers do not access concrete service implementations. Event ordering and resource lifetime have separate scopes.

Dependencies point inward. Domain depends on Core; business contracts depend on necessary lower-level contracts and XSR abstractions. Implementations do not depend on Desktop, Avalonia, renderer internals, or service locators. Composition binds implementations and platform ports. Process creation, credentials, probes, and restarts enter through explicit interfaces. Sidecar.Protocol is independent of product Core, Contracts, and XSR; Transport depends only on Protocol.

`eng/architecture/project-references.json` locks permitted direct references. `projects.json` records project locations. Architecture checks validate identities, references, cycles, assembly metadata, and semantic boundaries. Directory changes cannot broaden dependencies to conceal an ownership error; names alone do not establish isolation.

NativeAOT modules exchange versioned C ABI integers, bounded bytes, buffers, and opaque handles. CLR objects, Tasks, Streams, managed delegates, and exceptions cannot cross the boundary. Owners define callbacks, cancellation, completion, release, and shutdown. See [native modules](native-modules.md).

Update architecture documentation before changing a public contract or owner, then update implementation, consumers, and verification together. External extension engines remain in their own repositories, without adjacent-workspace source references.

## Sidecar page activation

A page link can open a child within the same active Sidecar session and supply
one item ID with `#ChildPage?argument=id`. The ID must be 1 to 128 ASCII letters,
digits, hyphens or underscores. The target page declares its own unique
`PageActivation` button bound to a Sidecar command. Plain links continue to
work without an activation button. When present on a plain destination, that
button supplies its own declared argument. The Host never takes a command name
from a link or forwards credentials or form data. Opening a parameterized child
clears the destination’s local drafts and scroll offsets. Popping a child preserves
the parent’s search, scroll position and focus.

An external link still addresses a root page. The root's `ExternalActivation`
may explicitly delegate to one same-session child using `ui.sidecar.page.open`.
The child must declare its own unique `ExternalActivation` bound to a Sidecar
command. Only one hop is allowed. Validate the route before navigation, keep
the parent state on the navigation stack and use the Host back button. The
launcher's activation flow cannot grant ownership, install files or approve
permissions. These effects require separate actions.

## Independent plugin Sidecar

### Ownership and release boundary

PluginSidecar owns plugin package admission, SDK negotiation, permissions,
lifecycle, offline restoration, business adapters and management UI. The launcher
must not reference the plugin SDK or contain plugin-specific dispatch routes.
Sidecars consume the same versioned, asynchronous binary Host ABI; missing domain
operations are added as general Host capabilities, not plugin forwarding methods.
The Host remains the authority for its accounts, instances, settings and platform
effects, while PluginSidecar enforces each guest's narrower grants. Account
credentials remain in their owning service and are never exported as generic state.

The launcher CI checks out both independent Sidecar repositories at reviewed
full Git object IDs and builds their native images from source. The Market
and Plugin locks must select the same Host ABI revision and package version.
Each runtime keeps its own version. Packaging verifies both images against
the current run, launcher commit and target platform before signing. A
non-publishing build uses the same compilation and verification steps
without launcher service credentials or signing keys. See
[Sidecar build inputs](sidecar-release-inputs.md).

PluginSidecar is an optional signed distribution component. Its absence, failed
admission, startup failure or later exit cannot prevent the launcher from starting
or operating its core features. Safe mode suppresses extension execution. Release
validation must exercise both component presence and absence. After SDK Beta publication, subsequent guest contract additions use immutable
EXP_IDs. Source cutover does not itself publish Beta or establish production
Market compatibility.

Plugin behavior and offline admission are specified and tested in the independent
[PluginSidecar repository](https://github.com/MuXue1230-owo/NexaCL-Plugin-Sidecar). Host builds
consume no guest SDK packages. The coverage verifier has no SDK package-name
exemptions; a dependency manifest cannot exempt a product assembly identity. Automatic instrumentation continues to cover
Host-owned source assemblies except rendering; see [instrumentation](instrumentation.md).
The renderer reads state and emits intents. It never calls the extension process.

## Protected Windows update paths

Platform.Runtime owns admission of the update helper's Windows directory chain.
Owners remain restricted to SYSTEM, Administrators and TrustedInstaller. Parsed
conditional allow ACEs are accepted only when their access mask contains known
read/execute rights; this admits the ACEs added by sparse MSIX registration
without trusting their condition. Conditional write grants, unknown rights and unsupported ACE
types remain rejected. Checks retain ancestor handles and never repair permissions.

## Account file upgrades

Creating or importing a non-Microsoft profile checks the local Minecraft Java
roster. The service repeats this check under the roster lock at commit time.
The protected profile file records which rows passed the Microsoft entitlement
check, atomically with the credentials. Older protected rosters can use an
existing signed-in Microsoft game profile. Cloud identities, file imports and
signed-out rows do not establish eligibility. This evidence stays in the
account store and never grants an online session or replaces game authentication.

Accounts owns normalization of persisted profiles. Schema-1 documents written before
offline textures were introduced may omit optional fields or contain null values; JSON
ingress restores declared text defaults and empty textures before service validation. Reading
an encrypted profile does not rewrite its bytes. Oversized or invalid stored values
leave the roster unavailable and preserve the source instead of aborting startup.
Native account failures report type, status and stack through the existing log bridge;
raw exception messages and credentials do not enter diagnostic state. Failed native
retirement keeps callbacks retained and reports its cause once.

At the first profile load, the native client logs the fixed debug message just
before sending the initialization request. After the account owner flushes
the initial public roster, the client logs its successful load once using
only the replicated count and availability.
The existing client log service applies the configured level and redaction.
This avoids constructing a second set of redaction matchers in an otherwise
idle account runtime. The managed service still logs the start and success
of its own loads. Errors, warnings, repairs and all other diagnostics remain
with the owner.
No additional profile data or messages cross the native boundary.

The first ordinary avatar refresh can complete inline when the account
roster is available and empty and no avatar snapshot has been published.
The owner still publishes the empty collection at its first available
revision. Forced refreshes, later requests and removal of stale entries
continue through the cancellable resolver.

## Windows memory cleanup

Common owns scheduling, thresholds, cooldown, and state. Platform.Runtime samples physical memory and applies Windows working-set APIs to individual processes. Composition supplies protected game identities. Desktop uses commands/state in the home widget and does not enumerate or manipulate processes. The implementation is independent of Mem Reduct source and binaries.

Ordinary cleanup never terminates or suspends applications and never invokes global working-set/standby operations that cannot exclude games. Protect registered Minecraft PIDs and descendants, Java/Bedrock, foreground applications, launcher processes, critical system processes, and other sessions. Use creation times and retained handles against PID reuse; skip inaccessible or uncertain identities. Report working-set observations and system availability separately, without equating either to private committed memory released.

Automatic cleanup defaults off. The default threshold is 80%, adjustable from 50–95%, sampled every five seconds. Trigger only above the threshold and enforce a two-minute cooldown. Manual/automatic work is mutually exclusive; shutdown cancels and drains work.

Deep cleanup defaults off and requests UAC for each operation through a separate same-version worker, dispatched before normal UI initialization. A one-time named pipe admits the creating user and local administrators and verifies both PIDs. It accepts only a bounded game-exclusion PID set and returns counts/measurements, never arbitrary executable paths or commands. Game exclusions remain effective after elevation. Parent exit, disconnect, and timeout cancel further work. UAC cancellation is reported as not executed. The UI never elevates or installs a persistent service; the worker exits after cleanup.

## Launcher feature parity additions

The current implementation scope and acceptance cases are tracked in
[launcher-feature-parity.md](launcher-feature-parity.md). Minecraft.Install owns
archive format normalization and per-file optional selection; Minecraft.Management
owns bounded LAN discovery, NBT/content inspection and portable export preparation.
Minecraft.Launch owns executable launch planning. Accounts owns offline identity,
offline texture data and Nide8 authentication facts; Desktop owns explicit user
consent, file pickers, tool views and renderer state projection. Native clients and
Composition expose the same typed contracts in managed and NativeAOT deployments.
New native operations use unused numeric IDs and generated binary DTO codecs; the
private service schema fingerprint changes with the coherent module build. Existing
operation IDs and public Sidecar protocol/SDK contracts remain unchanged.

LAN discovery is a cancellable, bounded multicast listen for Minecraft LAN
advertisements. The server page starts discovery while visible and projects
unique discovered endpoints alongside saved servers without writing them to
`servers.dat`. Generic file/NBT viewer controls, standalone inspection navigation
and server-requirement editing are not exposed in this workspace. Internal
archive/NBT inspection retains its entry, byte, recursion and text budgets.

Local JAR and modpack imports, full ZIP updates and scatter patch payloads
check the expanded length and ZIP CRC32 of each entry they copy before parsing
its manifest or committing staged files.
This catches truncated reads even when the platform stream stops at the declared
length. The original archive digest and provider checks remain mandatory.

Instance management admits only macOS system root aliases `/var`, `/tmp`, and `/etc` when Core verifies their exact `/private` targets and target ancestry. Custom directory links remain rejected; content reads and mutations use the same admission rule.

User-selected local file and archive paths resolve existing file/directory links
through Core's bounded path resolver before opening, hashing or preview. Source
revalidation still applies at commit; archive entry and destination link checks
remain strict. Named launch-profile and temporary-override controls are shown
only in instance development mode.

Exports stage output before atomic publication and never include account/session
stores. Launcher-mediated launch scripts refresh identity through the launcher
rather than embedding account tokens. Embedded launcher/runtime selection must be
explicit, bounded and reproducible; failures cannot produce a successful export.

The managed and native resource catalogs use the same first-party adapter.
Built-in Plugin Sidecar requests stay on Host query routes. Custom providers
keep their own implementations. Alpha 35 shipped with a direct Modrinth catalog.
The new catalog uses the first-party Worker for Modrinth. Launchers in every
region can additionally query the registered MCIM Minecraft
endpoints directly, without any credentials. It merges those live rows in the
current operation only. There is no client upload or shared cache for them.
Desktop issues independent, provider-scoped reads through the same catalog route.
Show the first successful page while the second is outstanding. Fold loaded pages
by exact provider/project identity and join mods only by a pinned ID pair or
an unambiguous pair in the shipped ChineseNames index. Same titles, generic
slug equality and wiki IDs alone never establish identity. Recheck both provider
responses before combining detail. Download counts add once per distinct provider
and project, saturate at Int64.MaxValue and sort across all loaded pages. The
contracts assembly owns this immutable lookup and projection so native and
managed consumers agree without changing Sidecar wire fields. These display
associations grant no download permission or dependency substitution.
Neither a legacy setting nor an environment variable can enable a direct
CurseForge API call. No launcher, installer or native module receives an API
key. Reserved nullable wire fields remain empty for compatibility. Recheck the
project, file, author distribution setting, URL, size and digest on every
download. Never generate a missing link from an ID. Only the documented edge
host can be mapped to MCIM, with the same path. Retain local files if offline.

For the resource catalog only, a live MCIM metadata GET can retry the same
validated URI twice on HTTP 502, 503, 504, 522 or 524 without Retry-After.
Dispose the previous response before a bounded backoff. Every attempt must
check the provider setting and share the original timeout and caller token.
Keep redirects, malformed responses, POST batches and binary transfers outside
this retry policy. Host and Native report a safe status and next action through
the existing resource error routes, without logging request URLs or payloads.

Only Modrinth may enter the fixed-expiry catalog cache. A hit never extends it.
CurseForge requires verified permission for identified Worker access, a separate
Worker secret and rate limiting. Its unapproved adapter stays off. Only bounded
read-only metadata operations are permitted. A live or mixed response carries
`expiresAt=0` and explicit live attribution, is never stored or logged, and
cannot populate a translation, inventory, icon or metadata cache. Requests
never send local fingerprints to the Worker. Missing identity evidence cannot
authorize removal, replacement, or a name-based match. Only approved project
pairs can merge. The launcher retains local file checks, dependency planning,
explicit missing-file decisions and direct verified downloads. Never synthesize
a restricted URL or relay a binary.

The Resources owner may reuse a selected JAR in the chosen instance only after
checking its enabled state, length and published digests against fresh local
bytes. This proof belongs to the current operation. It never associates two
remote projects or creates a persistent CurseForge identity. A reused file
still participates in dependency traversal. Preview and execution use the
same rule, and an empty reviewed download plan means already installed.
Before committing, compare the retained local SHA-256 values with the live
launch inventory. The metadata reader can supply the Resources owner with
top-level basenames for conflict diagnostics in-process. Keep paths, filenames
and fingerprints out of upstream traffic. Do not replace a disabled, changed
or conflicting local file. The public command and plan wire formats are
unchanged.

Only tasks with a selected live add-on use install plan schema 3. The authenticated
plan keeps a one-way digest of the user's file selection per loader and omits
the download records. Installation and recovery resolve that selection again
and reject a changed, unavailable or differently sourced file. Existing schema
1 and 2 plans remain readable. Legacy links are discarded before use.
See [catalog migration](resource-catalog-worker.md).

Online modpack inspection uses the existing Resources owner before installation;
the confirmed archive SHA-256 and optional-file IDs travel in typed private
contracts and are rechecked for installation and retry. CurseForge exports may
carry an empty string for the pack's display version. Preserve it as supplied.
The archive digest identifies the installed pack. Minecraft and loader versions,
file identities, distribution permissions and hash checks remain mandatory where
applicable. Each validated override root may contain a player's local `PCL/`
directory. Installation, update previews and original archive comparison ignore
that directory case-insensitively. This exception applies only to bundled files.
Archive path, link and size checks still cover all entries. Download destinations
and other protected paths retain their restrictions.

If an available CurseForge file has no permitted API download, the player can
place the official download in
`CurseForge/` under the selected game root. Minecraft.Install reads only the
exact basename supplied by the file metadata. It validates the file and project
IDs, destination class, size, published SHA-1 and link-free path before use.
It verifies the staged bytes again before publication. Retries bind local
sources to the same manifest entry. The installer never searches personal
download folders or constructs an unofficial CDN URL.

Minecraft.Install resolves CurseForge metadata in bounded batches keyed by
project and file ID. Omitted rows become explicit gaps. A new install
continues work on other files when a source is missing or unreachable. It
retains verified files in the private staging area. Before publishing with
missing files the installer must receive an explicit decision from the player
for the current list. Retry covers just the outstanding items. Closing the
dialog, cancellation, headless operation or loss of the UI never grants consent.
Only manifest IDs and local reasons are recorded for missing CurseForge files.
Recovery re-resolves live rows and rechecks verified local bytes. A user bookmark
retains provider IDs and resource kind only if any source is live. Identity mismatches,
unsafe paths, corrupt bytes, game or loader failures and update transactions
remain blocking. The managed Host supplies an asynchronous decision port.
The native Minecraft service uses a bounded, numeric Host callback with the
same semantics. No UI types or credentials cross this boundary.

Offline texture bytes use
bounded binary fields rather than protocol strings. Accounts copies these bytes
on ingress/egress; Minecraft.Launch owns the random-path, loopback-only texture
endpoint, releases it with its runtime, and never redirects online identities to
that endpoint. The generic inspection tool is read-only and the instance launch
link preserves its target through the existing single-instance and first-run
handoffs.

Java policy supports an explicit version-local strategy. `java.runtime` retains its
existing Auto/absolute-path representation and additionally accepts the reserved
Custom value `@instance`; it resolves against the launched version directory, so
global/profile choices remain portable. Minecraft.Java owns bounded local runtime
discovery and compatibility selection through the existing inspection port. This
strategy never scans global runtimes or silently downloads a replacement. Desktop
exposes the strategy as “Instance Java” without showing the stored token. Native DTO
shapes and operation IDs remain unchanged.

### Unicode launch and wardrobe ownership (2026-12-26)

The isolated Windows JVM Host opts into a UTF-8 process code page for modern
HotSpot. Runtime-specific native encoding remains authoritative for older JVMs.
Short paths are a compatibility fallback for actual paths and Forge file names
only. The Windows JVM Host lists affected local classpath entries in temporary
manifest-only JARs when supplementary characters break JDK file-URL decoding.
Only local file URIs enter the manifest. The launcher restores the original
Java classpath property in that JVM before game code runs. The parent owns a
fresh private temporary directory for each affected launch. The host consumes
its path before JVM startup and holds the manifest files open against writes.
After process exit the parent removes only generated files from its own lease,
leaving unrelated files, redirected directories and other launches untouched.
The private UTF-8 bootstrap and UTF-16 game arguments retain the original
text. Offline onboarding accepts Unicode letters and decimal digits
plus underscore within the game's 16 UTF-16 unit limit. Online provider identity
rules and ownership checks are unchanged.

Accounts owns wardrobe admission, PNG validation and offline profile edits.
Offline selections are account-local skin and cape bytes. They never enter the
remote upload, cross-account history or public catalog flows. The existing
loopback endpoint serves only an explicitly customized offline identity and
local textures. Microsoft cape cards come exclusively from the owned inventory.
LittleSkin OAuth cards come from the selected provider's closet. Desktop owns
the model geometry and camera controls. The renderer receives presentation
data only, without account services, file access or credentials.
See [wardrobe and Unicode launch](wardrobe-unicode-launch.md) for service
operations, compatibility limits and local verification.

## Complete launcher parity (2026-11-04)

The completion checklist is [parity-completion.md](parity-completion.md). Each row
requires a reachable Desktop entry, authoritative service behavior, managed/native
parity and failure/cancellation evidence. Public upstream repositories are behavior
references only; implementation is independent.

Minecraft.Java owns bounded whole-instance discovery and explicit relative/major
preferences; Launch intersects identity-specific Nide8 requirements before probing.
Management owns region NBT decoding, resource-pack options transactions, schematic
facts and script artifacts. Install owns complete normalized modpack recipes,
reviewed launch settings, nested portable archives and server pack updates. Accounts
owns edits to existing offline appearances and their typed private texture sources.
Resources owns verified server downloads and remote document retrieval. Desktop
projects these tools, local/remote home documents and searchable help through XSR.
Remote documents are declarative data, never arbitrary XAML/code execution. Online
sessions own bounded child-process lifetimes and explicit room credentials; provider
installation must verify bytes and expose actual readiness. Native boundaries use
the existing generated numeric/binary mechanisms. Platform coverage is admitted only
after compiler/runtime and native dependency evidence, never by adding untested RIDs.

## Concurrent startup

Distinct canonical instance directories may prepare and start concurrently. Every
attempt owns its cancellation, Java decisions, progress and identity; duplicate
attempts for one instance are rejected. Shared mutable game directories retain their
existing execution/overlay leases. Native clients preserve attempt identifiers.

## Deep Windows system cleanup

Deep Windows cleanup, explicitly enabled and UAC-authorized, adds the eight native
system operations used by Mem Reduct: system working sets, file cache, volume cache flush, modified
pages, standby, low-priority standby, registry reconciliation, and page combining.
This extends the former process-only deep mode. Ordinary mode retains per-process
protection. System operations cannot exclude individual games, so they are skipped
when game/exclusion identities are present, with a live check before each operation.
Report individual native outcomes and measured available-memory changes; unsupported
or denied operations are not counted as successful. Independent implementation uses
OS API contracts, without copying or linking Mem Reduct code. No benchmark parity
claim is made without Windows measurement evidence.

The opt-in pre-launch deep cleanup runs after launch preflight and before JVM
creation, independently of manual/threshold cleanup settings. Host owns UAC and
memory cleanup; the native Minecraft owner calls it through numeric operation 2403
with the launch cancellation token. Concurrent launches share an overlapping cleanup
attempt; canceling a waiting launch does not cancel another launch's cleanup. A UAC
rejection or cleanup failure is recorded and the game may continue; explicit launch
cancellation still stops creation. Other running games retain global-operation guards.

## Unified update center and Sidecar declarations

The Desktop update center projects launcher and Sidecar updates into one list with
per-item status and a shared check/install/restart toolbar. A single UI-owned queue
serializes user-requested installs (Sidecars first, launcher last); a failed item
does not discard the other queued updates. Existing update services retain ownership
of downloads, signature checks, durable activation, rollback and recovery. Restart
is explicit and unavailable while checking or installing. Channel changes retire
queued offers; already-started installations complete on their admitted channel.

An in-place installer can replace the launcher without removing the old slot
journals. The update center compares journal versions with the running build
before offering recovery or restart. A completed upgrade needs a matching
activation and a newer version. Only a rollback requested in this session can
ask a newer process to restart into an older version. Superseded records cannot
authorize rollback, initiate recovery or hide a new offer. Reading status never
rewrites the journal or lowers the highest accepted version.

The header exposes one primary action for the queue. The launcher disclosure
retains individual downloads, release notes and rollback. Registered components
keep their own progress and retry controls. Expanding the disclosure does not
start a check, install an update or dismiss an existing offer.

A Sidecar proactively declares update presentation during the existing binary
REGISTER transaction: Resource `nexa.update.registration`, flags/codec zero, a
SHA-256-bound TLV payload (1: UInt32 schema = 1, 2: String display name, 3: String
runtime version). Names are 1–128 characters, versions 1–64, without control
characters. Unknown TLVs are ignored; duplicate required fields are rejected.
The resource is backward-compatible with older Hosts and requires no new transport
or registration kind. The Host binds it to the authenticated, signature-admitted
package, never an ID, path, URL or trust key supplied by the Sidecar. Metadata is
session-owned and is retired on disconnect, including across recovery. Quiescent
sessions retain their declaration. Older or failed Sidecars remain visible through
the installed-package inventory. Missing catalogs do not hide registered packages.
Only the existing pinned-key signed release catalog can authorize an update; a
registration cannot supply executable bytes, redirect downloads or grant install
permission. Desktop consumes these declarations without calling Sidecars from the
renderer; the same projection works with managed and native update services.

### Authenticated reverse Sidecar requests

The existing binary CommandRequest/QueryRequest and result frames may flow from an
admitted Sidecar to Host only after negotiating the append-only HostRequests
feature. Frame numbers, binary payload encoding and existing outbound semantics
remain unchanged. Host installs an explicit numeric route table; a Sidecar cannot
register Host routes or select a CLR service. Each call receives Host-derived
package/session identity and is checked against that route's admission policy.
Guest-level permits remain a separate obligation of the owning Sidecar.

The one receive loop dispatches reverse calls asynchronously. Bounded concurrency,
per-route deadlines, cancellation and activation/session retirement apply. Wrong
codec/kind, absent routes and denied identities never invoke handlers. This
mechanism does not grant native execution or authorize a plugin merely because
its parent Sidecar was admitted. Concrete business routes require explicit registration and validation; the
transport itself has no guest ABI or plugin identity model.

NXML owns extension composition and mounting. Generic prepared documents may compose
already-compiled fragments and mount into explicit Dynamic slots; Desktop supplies
owned documents and contribution modes, never constructs presentation IR or mutates
input components. Drawing entities come from external Host templates. This keeps
extension rendering subject to the same presentation ownership checks as product UI.

## Generic Host business contracts

Host service owners expose typed business operations through generated numeric
binary catalogs. Sidecars interpret their own extension contracts locally. The
Host never forwards guest ABI calls or resolves guest capabilities. Accounts,
processes and committed settings remain owned by their native services; public
projections exclude credentials. [The catalog reference](sidecar-host-business.md)
documents operations, discovery fingerprints, ownership and limits.

General Sidecar business DTOs may exceed the legacy 65,535-byte TLV field limit.
The optional `LargeGeneratedDtos` feature (bit 256) permits up to 8 MiB only for
codec 6. Existing message numbers, primitive limits, and fields remain unchanged:
field 6 gives the complete byte length and fields 7 onward contain consecutive
continuations of the existing first bytes field. Both peers must negotiate this
feature before sending or accepting a large value. Missing, extra, or out-of-order
continuations are invalid. This transport extension is independent of frozen
plugin ABI 100; it does not add a guest SDK operation.

### General Host effects catalog

The base business catalog (discovery 255) and its DTO fingerprint remain stable.
An independent effects catalog (discovery 511, operations 512–522) exposes
credential-free account eligibility and refresh, Java inspection/selection and
requirements, power projections, composed preflight reports, and public settings
metadata/validation, process cancellation, and world snapshot listings. Each catalog has its own immutable version and fingerprint;
adding another catalog does not invalidate clients of the base catalog. These
operations are general launcher capabilities and contain no guest or SDK types.
Account refresh resolves a revision-checked profile entirely inside the Host and
returns no identity or token. Capability objects and settings validator delegates
remain inside the Host; only their plain results cross the generated binary ABI.

### Session-owned dynamic presentation

A separate presentation catalog (discovery 767, revision query 768, replace
command 769) lets any admitted Sidecar replace its complete NXML document set
after activation. The caller is the authenticated transport session, never a
package/session identifier supplied in the request. A nonnegative expected
revision prevents concurrent writers from overwriting each other. The initial
revision is zero; each successful replacement increments it once. Cancellation
after publication has an unknown outcome and must be resolved by reading the
revision, not by blindly replaying a mutation.

The existing NXML compiler, page negotiation and source budgets apply unchanged.
All candidate documents compile before one atomic publication; an invalid
candidate leaves the previous document set and revision intact. Replacement
retires old exposures and their command leases. An empty set removes all of the
session's documents. Deactivation removes presentation, reactivation restores the
latest committed set with new exposures, and disconnect retires everything.
No guest SDK models, plugin identities or permission decisions enter this API.

The independent view-state catalog (discovery 1023, operations 1024–1026) extends
this boundary without modifying the presentation catalog. It accepts existing
binary NXML bundles, including source files larger than the generic string codec's
32 KiB limit, and document-local UTF-8 model values. Model updates compile before
publication and retain exposure handles, navigation and control identity. Source
replacement still retires exposures. Both operations share the presentation
revision, so model publishers and source publishers cannot overwrite one another.
Model keys and values are owned copies; a session retains at most 4 MiB of model
text, with 4,096 entries per document and 512 KiB per value. Session mirror values
remain the base; a document's explicit model overrides matching keys only for
that document. Deactivation/reactivation retains the last committed models.

### Timeline scrolling and single-line submission

A keyed scrolling stack can set `ScrollEndKey` with `StickToEnd` and give
its visible rows stable `ScrollAnchorKey` values. While the user reads older
rows, overlap preserves the first visible row's position across insertions.
`ScrollDetached` identifies a slice with newer rows outside the current
window. A new end key explicitly goes to the latest row. The Host observes
edge changes after layout, coalesces in-flight notifications, and leaves
history retrieval and read receipts to the Sidecar.

A button may opt into `SubmitOnEnter` and `ClearOnSubmit` for a named,
non-secret `ArgumentFrom` text field. Plain Enter acts on the enabled button
after composition ends. Empty submissions are ignored. The Host snapshots
the text, clears the field and keeps focus before asynchronous dispatch.
Changing the field's optional `DraftScope` drops an old draft. Scoped
submissions prepend that context and a line feed to the single-line
argument. The Sidecar checks the context again before enqueueing. The
existing UTF-8 codec and unscoped commands stay unchanged.

### Session-owned form submissions

The optional `UiForms` feature (bit 512) lets an NXML command registered with
generated DTO codec 6 receive a typed form submission. Scalar commands keep their
existing representation. The generated, fingerprinted binary envelope contains
the action argument and an ordinally sorted list of named UTF-8 input drafts.
It carries no guest SDK types, plugin identifiers or permission decisions.

Desktop captures drafts on its UI thread and only from controls owned by the
invoking document exposure. Nested mounts owned by another exposure, other pages
and Host controls are excluded. Duplicate or unnamed inputs reject the submission;
they are never silently merged. A submission allows 128 fields, 256 characters per
key, 512 KiB per value and a 4 MiB encoded envelope. Large envelopes additionally
require `LargeGeneratedDtos`. Retired exposures cannot submit, and retirement
cancels pending commands. Sidecar owns translation into guest actions and models.

The framework-neutral renderer, NXML compiler and NXML runtime are also shared
packages. Their closure contains Core/XSR contracts and state only; it excludes
Desktop, Avalonia, Host services and the plugin SDK. The compiler package owns the
canonical component and stylesheet files and copies them into `Ui/Components`
and `Ui/Styles` for both build and publish. Sidecar uses this same compiler to
validate guest documents before publication; guest-specific policy remains in
Sidecar. Sharing the compiler does not delegate Host UI access or admission.

### Session-owned page control

The independent page-control catalog (discovery 1279, operations 1280–1282)
queries page visibility and opens or closes ordinary pages published by the
invoking Sidecar. Requests identify a document index and expected presentation
revision, never another session or a global page name. Onboarding remains under
Host control. Queries report actual UI navigation, not a requested visibility.

Desktop schedules these operations on its UI thread through a bounded queue
(64 total, 8 per session). A separate state pulse wakes rendering without
republishing a potentially stale document snapshot. Requests expire after five
seconds; cancellation, presentation retirement and UI detachment free queued
capacity. The UI frame revalidates ownership and revision before acting. Session
and presentation locks protect snapshots only; UI work and cancellation callbacks
run outside these locks. A close affects only the caller's currently visible
page and restores a live fallback. Host services depend on abstract asynchronous
ports; the catalog carries no plugin SDK types. This is a compatible general Host
extension, not a guest ABI change or an SDK Beta release.

### Session-owned confirmation requests

The independent confirmation catalog (discovery 1535, query 1536) accepts a plain
text title and UTF-8 details and returns an explicit user decision. The Host binds
each request to the authenticated Sidecar session. The question is the title.
The Host keeps the verified package identity visible outside the scrollable body
and announces it before the title. It owns both decision buttons. Guest action
identities, schemas, permissions and confirmation policy remain in Sidecar.

A request cannot replace an existing modal. An unavailable UI or busy modal is a
rejection, not approval. Request cancellation, session retirement, UI detachment
and a two-minute deadline retire the exact dialog and its pending decision. The
feedback service is thread-safe and its renderer consumes snapshots; IPC workers
never mutate UI entities. Supplied text is literal and never localized or parsed
as markup. Details are bounded to 256 KiB UTF-8 and the title to 256 characters.

## General Sidecar shell operations

A separately discovered Shell catalog exposes HTTPS navigation, directory reveal,
and display enumeration to authenticated native Sidecar sessions. Desktop binds
its platform actions to Composition through asynchronous delegates; Composition
never references a renderer or a guest SDK. The binding has a cancellation lifetime,
so UI detachment cancels pending requests and prevents reuse of the old callbacks.
Input validation and session checks precede effects. Successful replies require a
still-live caller and binding; an uncertain result is never automatically retried.
Only HTTPS addresses without user information and existing absolute directory
paths are accepted. Display results are bounded and validated before encoding.
Guest permissions, file grants and confirmation remain owned by the Sidecar.
This catalog does not change existing catalogs or the guest ABI.

## General Sidecar theme options

Theme configuration mutations use a separate ThemeOptions catalog: save, reset,
and import. Desktop remains the owner of validated preparation and coherent
render/style/appearance activation; Composition binds asynchronous operations
without importing a guest SDK. Requests carry the expected current revision.
The Sidecar owns guest permission checks, confirmation, file grants and parsing
of the NTP-options file. Import crosses IPC as typed theme ID, schema version and
option values, never a JSON command. Desktop rechecks the imported header against
the actual prepared candidate before any activation and retires mismatches.
UI binding retirement cancels outstanding work; results are never retried merely
because acknowledgement was lost. Existing theme downgrade, resource admission,
safe-mode and persisted-option rules remain authoritative. Preview activation and
session-owned restoration require a separate lifecycle contract and are not part
of this configuration catalog. Existing catalogs and guest ABI 100 stay frozen.

## Session-owned theme activation and previews

Theme activation uses a separate general Sidecar catalog. Persistent activation
commits through Desktop's theme owner and is not undone on a lost reply. Preview
requests carry a positive, monotonically increasing caller lease ID. The Host
reserves it before invoking the UI and associates it with the authenticated
session's current activation lifetime, independently of its NXML documents.
An end request addresses only that caller's lease. Ending an unseen ID advances
the caller's high-water mark, so a concurrently delayed preview cannot resurrect
an already-ended lease. IDs cannot be reused within an activation.

Cancellation, session retirement and UI-binding detachment retire previews. The
Host waits for an in-flight activation before ending its exact native generation;
a late cleanup cannot revert a later user selection. If a user action supersedes
restoration, Desktop rechecks the exact lease after that action: a failed action
must not strand the old preview, and a successful replacement must remain intact.
Outstanding native operations retain bounded admission slots until their callbacks and compensation complete,
even when the request has already timed out. Cleanup has its own bounded token,
not the cancelled request token, and failures are reported. Application shutdown
cancels admission and bounds draining; Desktop remains responsible for disposing
its native theme resources if the window has already stopped rendering.

The Sidecar retains guest plans, permissions, confirmation, opaque handles and
per-guest cleanup registration. It allocates the wire lease ID before sending a
preview and sends an idempotent end request after an uncertain result. It never
retries activation automatically. Existing guest ABI and Host catalogs remain
unchanged. Production worker composition is a separate migration step.

## Temporary multiplayer endpoints

Fast rooms use authenticated room membership and a single loopback proxy per
guest. The owner explicitly chooses a local Java game port. The launcher
neither scans for LAN worlds nor advertises the proxy during fast play.
Minecraft controls its own LAN discovery and world sharing. Opening a world
to LAN can also allow local network access independently of the launcher.
IPv6 then IPv4 are attempted in both directions with a fresh TLS certificate
pinned over the authenticated channel. Outbound WSS relay remains available
when either NAT prevents direct play. Fast rooms require TLS 1.2 or 1.3 on
every network hop. Local Minecraft traffic stays on loopback. Terracotta
remains the separate, default compatibility option.

Private Host command 5121 carries an activation-scoped, increasing lease ID
and a loopback port, never a filesystem path or remote endpoint. Only the
active publisher-verified Market process may call it. Host resolves the selected
instance locally. A lease suspends launcher LAN discovery and cancels a pending
listen. On exit, cancellation or session loss, Host retires the exact lease
and restores discovery. Old clients keep their previous behavior.

Minecraft.Management owns the bounded NBT operation for managed and native
builds. This operation only inserts or retires a Host-generated temporary
entry. It preserves unrelated data, rechecks revisions and refuses ambiguous
ownership. Existing general save restrictions and the public Sidecar SDK
stay unchanged. Optional live voice is off by default and requires explicit
microphone consent per session. Audio stays inside the room transport and
never enters launcher state, logs, notifications or persistent storage.

## Installation of received modpacks

An active publisher-verified Sidecar can request installation of an inbox item
through [binary command 5120](sidecar-host-business.md#modpack-inbox). The
Sidecar owns sharing, membership, per-friend permissions and the transfer. The
Host resolves the GUID in its local inbox, checks the selected library root and
dispatches the ordinary folder inspection and Minecraft.Install commands.
It accepts no source path, remote URL or destination from the caller. Neither
the transfer nor the import launches the game.

## Desktop launch feedback

Desktop projects the launch ring and its percentage from the same attempt.
Every retry starts at zero until progress arrives. A requested cancellation
closes the launch page without an error notice only when that attempt also
reports cancellation. Other failures remain readable until dismissed. On
the launch page the ordinary lower-left notification stack keeps its scroll
and detail actions and leaves the launch controls clear. Once the game is
running, only Back remains on the card. It leaves the running process alone.

## General Sidecar notifications

Notifications use a separate general Host catalog. The Host authenticates the
Sidecar activation, validates bounded literal text and one of its three feedback
levels, and submits to the existing thread-safe feedback owner. The Host adds the
verified Sidecar package name; callers cannot replace that source label or request
markup, localization keys, native actions or arbitrary callbacks. A successful
reply means the feedback owner accepted the notification, not that a frame has
already displayed it. Existing expiry, duplicate handling and the 200-entry cap
remain authoritative. Desktop stacks Sidecar notifications at the lower right
above task bubbles and keeps ordinary Host feedback at the lower left.

The local notification binding is synchronous and must only submit to the feedback
owner; IPC remains asynchronous. Cancellation, deactivation and binding retirement
are checked around submission. Once submitted, a notification is not rolled back
merely because acknowledgement is lost, and clients never retry automatically.
Guest identity, notification permissions, unsupported action checks and text
translation remain in the Sidecar. Its application awaits the asynchronous adapter
before reporting completion. Existing guest ABI 100 is unchanged; the worker is
not switched until all required application and presentation ports are composed.

## General Sidecar file selection

File selection is a general, independently discovered Host query, with no guest
SDK types. The Host authenticates the current Sidecar activation and opens one
native file, directory or save dialog. Its title includes the verified Sidecar
package name followed by caller-supplied literal text. The request allows a title
of 256 UTF-16 code units and at most 32 simple extension filters. The result is
an absolute local path encoded as strict UTF-8 bytes, or null when the user makes
no selection. A byte field preserves paths exceeding the general codec's 32 KiB
string limit without changing existing wire schemas; paths remain bounded to
32768 UTF-16 code units.

There is one outstanding Sidecar native picker across all sessions and bindings,
with no waiting queue. Its slot stays occupied until the native operation actually
returns, even if the requesting session exits, the UI binding is replaced or the
two-minute request deadline expires. Cancellation returns promptly but cannot
necessarily dismiss the OS dialog. A late selection is discarded; it never grants
file access. Native completion, including a late exception, is always observed.
The new UI binding cannot bypass an old dialog's admission slot.

Plugin identity, permissions, opaque file grants and interpreting cancellation
remain in the Sidecar. It awaits the Host response and rechecks the invocation's
cancellation before granting a path. It does not retry the picker automatically.
The guest ABI stays unchanged. Worker composition remains a separate cutover.

## General Sidecar clipboard transfers

Clipboard access uses an independent, generated Host catalog over the existing
bidirectional request channel. It requires `LargeGeneratedDtos`; the existing
stream API opens streams in the opposite direction and is not repurposed here.
Text remains bounded to 65536 UTF-16 code units and travels as strict UTF-8 bytes.
PNG data retains its 16 MiB encoded limit, 4096-pixel dimension limits and four
million pixel budget. Pictures cross the boundary in chunks of at most 256 KiB,
with declared lengths, exact append offsets and a SHA-256 digest. A single frame
never needs to contain the whole image.

Each authenticated activation owns a monotonic positive transfer ID sequence.
The Sidecar allocates an ID before sending a begin request and serializes begin
requests. Releasing an unknown ID advances the owner's high-water mark: a delayed
begin cannot recreate a transfer after its caller has abandoned it. That mark
survives native UI rebinding and retires with the activation. Releases affect only
the requesting activation; repeated release is safe. Read chunks are repeatable,
whereas appends must use the next exact offset and commits are single-use.

Admission permits eight transfers globally, two per activation and 64 MiB of
reserved transfer storage, with at most one native clipboard operation at a time.
A two-minute transfer lifetime releases abandoned storage even when no subsequent
request arrives. Cancellation, session retirement and UI detachment also retire
transfers. An operation that is still preparing a buffer or awaiting a native
callback retains its reservation until that work actually completes; cancelling
the caller cannot evade memory or native-operation admission. Native callbacks
and cancellation run outside the transfer lock.

Read operations expose an immutable snapshot after capture. Write operations
stage bytes privately and check completeness, digest and PNG bounds before calling
the native owner once. Null text differs from empty text; null text and absent
image mean clear the clipboard. A cancelled or lost write acknowledgement does
not prove the native effect was rolled back. Neither retries nor clipboard
restoration happen automatically, since another application may have changed it.

The Sidecar owns guest confirmation, permissions and blob handles. It rechecks the
guest invocation before consuming a result and releases known transfer IDs using
an independent, bounded cleanup token, including after an uncertain begin reply.
Cleanup failures are reported; Host expiry remains the final resource bound.
Existing guest ABI 100 and the older Host catalogs are unchanged.


### General Sidecar runtime context and readiness

The Context catalog (discovery 3327, snapshot query 3328) exposes the launcher
version, its absolute data root as strict UTF-8 bytes, and two independent facts:
business startup phase and native window availability. It contains no plugin
paths, permissions, activation policy or guest ABI types. An authenticated native
Sidecar may use the root for its own compatibility layout; this is not a grant
of filesystem access to a guest. The Sidecar must enforce guest storage policy.

Business startup advances from Composing to Ready only after normal startup
preparation completes. Stopping is terminal. Native-window readiness is false
while the shell is being prepared invisibly, before native attachment, and after
closure; it does not depend on foreground focus or tray visibility. A context
snapshot is advisory and cannot reserve future availability. Sidecars still
handle unavailable/cancelled operations and retire restoration with activation.
Headless shell validation never advertises Ready. Shutdown marks Stopping before
disposing controllers. A readiness query does not wait for Sidecars to finish
restoring: activation must complete independently to avoid a startup cycle.

Clients poll the cheap read-only snapshot with bounded, cancellable backoff until
the capabilities they need are ready. The Host does not schedule plugin recovery.
The production plugin restoration owner remains unchanged until Worker migration
is complete. This separate catalog preserves all existing Host fingerprints and
the frozen guest ABI 100.


### Presentation acknowledgement and observable snapshots

A successful Sidecar presentation replacement commits its session revision and
lease ownership before returning. `CapturePresentation` and command admission
read that authoritative ownership immediately, so retired exposures cannot keep
accepting input. The shared `XsrNxmlModuleSnapshot` is a coalesced UI projection:
when another publisher is already draining it, a committed mutation may return
before observers receive the new immutable snapshot. Readers must wait for the
expected projection instead of treating acknowledgement as an observer-drain
fence. Publication and cancellation callbacks remain outside ownership locks.

### General Sidecar modal documents

Modal documents are an opt-in extension of the existing NXML source bundle:
`Dialog = 9` retains schema 3 and requires the negotiated `Dialogs = 1024`
feature. Existing document values and encodings remain unchanged. Dialog roots
must be matching-key Pages, with unique standalone targets within a session.
They do not enter ordinary navigation or onboarding. The separate DialogControl
catalog uses discovery 3583, state query 3584 and open/close commands 3585/3586;
existing catalog fingerprints remain unchanged.

Commands address a document index and expected presentation revision in the
authenticated invoking session. The Host queues UI work with cancellation,
session/source retirement and a five-second deadline, bounded to 64 requests
globally and eight per session. It checks ownership and revision again on the UI
thread. At most 16 modal documents may be open globally and eight per session.
State queries report which of that session's modal documents are open; no CLR
view, guest identity, permission or plugin SDK object crosses the channel.

The Host owns modal chrome and its close control. It labels the source using the
authenticated Sidecar package name, keeps Host confirmations above Sidecar
content, and refuses to open a Sidecar modal over Host-owned modal UI or onboarding.
Input is accepted only from the current modal layer. Document-local forms retain
their existing exposure boundaries. Model updates preserve the open document and
drafts; source replacement, session retirement and UI detach dismiss its modal
and cancel queued work. Sidecars observe native closure through the state query
and decide their own application lifecycle. The Host never adapts a plugin dialog.

This additive shared-contract change advances the shared package set beyond
`0.1.0-alpha.17`. Consumers remain pinned to their existing immutable source until
the new contract, Desktop behavior and clean package feed have been verified.

Modal admission and submission lifetimes follow the presentation ancestry,
including detached component roots mounted by `NxmlPresentationCoordinator`.
The coordinator exposes `GetPresentationParent` without relying on a previous
render frame: append/prepend and replacement content lead to their mount target;
before/after content leads to the target parent. Physical document ownership
continues to delimit form fields. This prevents closed modal components from
submitting and binds their pending requests to the enclosing modal lifetime.

### Retaining documents across a source-set update

A whole-set replacement remains an explicit retirement boundary: existing
`ViewState.Replace` retires every exposure. A separate, opt-in `ViewReconcile`
catalog (discovery 3839, command 3840) adds document retention for Sidecars that
negotiate `RetainedDocuments = 2048`. It introduces no guest-specific identity.
Shared packages advance to alpha 19; existing catalog fingerprints do not change.

A reconciliation supplies an expected session revision and an ordered list of
candidates. Each candidate either retains a unique index from the previous set
without supplying source bytes, or supplies a new source with previous index -1.
Every candidate supplies its complete document-local model. The Host resolves
retained sources from the authenticated session, validates the complete source
set and models, and compiles it before an atomic commit. Reordering retained
entries changes their indices but preserves their exposure identities. Existing
source/model budgets, capability checks and standalone-target uniqueness apply.

The source-set lease and each document have separate cancellation lifetimes.
Any source-set mutation retires old control snapshots, so queued requests cannot
reuse stale indices. Only removed or replaced documents lose their action
lifetimes; retained documents keep pending submissions, input drafts, navigation
identity and open modal state. Retirement callbacks and snapshot publication run
outside ownership locks. A rejected candidate leaves the prior set intact.
Session shutdown and the original whole-set replacement still retire everything.

A Sidecar must serialize reconciliation with its other presentation operations.
The Host does not reopen any modal during reconciliation. This distinction lets
independent windows survive additions elsewhere without reopening a window that
the user has closed. Plugin view references, opaque action tokens and decisions
about guest lifecycle events remain private to PluginSidecar.

### Session-owned keyboard shortcuts

The independent ShortcutControl catalog (discovery 4095, command 4096) replaces
only the invoking Sidecar's shortcut set at an expected presentation revision.
Each binding names an owned ordinary page or mounted document, a bounded gesture,
a registered GeneratedDto command and an opaque argument. The Host resolves the
current document exposure before acknowledging a complete, atomic set. It never
receives guest command IDs, permissions or plugin scopes. Shared packages advance
to alpha 20; existing catalogs and negotiated feature bits remain unchanged.

Shortcut callbacks use the existing UiForms envelope with no form fields. The
runtime adds a distinct dispatch path for session-registered GeneratedDto callbacks
bound to a live document; it cannot call Host commands. Ordinary markup dispatch
continues requiring a command declaration in that markup. Removing a document
cancels its pending callbacks; retained sources keep their bindings across model
updates, additions and reordering. Detaching presentation removes all bindings.

Host keyboard handling runs first. Shortcuts apply only to visible content under
the current ordinary page and are suppressed during onboarding, modal UI or text
entry. Gesture matching is ordinal case-insensitive against the platform gesture
text, with surrounding whitespace removed. Conflicts are resolved by Sidecar
package name, session ID and then binding order. A running binding consumes key
repeats without invoking another callback. Limits are 64 bindings per session,
512 per UI attachment, 16 concurrent callbacks and the existing ten-second action
deadline. Registration queues retain the existing 64-global/8-session/five-second
bounds. Guest action validation and exact registration retirement stay in Sidecar.

## Generic raster presentation for native Sidecars

Native Sidecars may upload bounded PNG resources and bind them to their own
published NXML Dynamic slots. The independent RasterControl catalog uses discovery
4351 and operations 4352–4356 for begin, append, seal, complete-set replacement and
release. It uses generated binary DTOs and the authenticated session identity.
The Host receives pixels, document indices, scoped keys, logical sizes and a
registered callback. It never receives guest drawing commands, SDK handles or
plugin permissions.

An upload is limited to 16 MiB; chunks are sequential and at most 64 KiB. SHA-256,
PNG validity and pixel dimensions are checked before a resource becomes ready.
The attachment holds at most 16 resources/64 MiB per session and 64 resources/
128 MiB globally, including unfinished uploads. Unbound resources expire after
30 seconds. Session loss and UI detachment release resources independently of
incoming traffic. Bound resources cannot be explicitly released until removed
from the binding set.

A complete-set replacement must name the current presentation revision and owned
document indices. It binds at most eight surfaces per session and 64 per UI
attachment, with pixel budgets of eight million per session and 32 million per
attachment. Logical dimensions are finite and within 1–2048; their rounded-up
pixel dimensions must match the resource. Each destination is one unique owned
Dynamic slot. Validation completes before the new set becomes visible. A rejected
set preserves the previous set. Model updates and retained sources preserve
bindings; removed exposures retire their resources and pending input.

The Host creates and owns the raster nodes. Input is forwarded only for the
visible, enabled node within the current page or topmost modal. It uses an
own-session generated-DTO callback with bounded native observation fields, never
page form drafts. Each surface permits one pending callback and one coalesced
latest observation; a gap marker reports discarded intermediate observations.
Document, dialog and attachment lifetimes cancel pending calls. The existing
empty-field shortcut callback remains compatible. This adds no guest ABI or SDK
experiment ID.

## Confirmed game activity

Market's fixed `host.network.exchange.v1` grant uses the launcher's network
preferences and a dedicated mTLS client with redirects disabled. Host correlates
successful launch reports with live Minecraft process sessions, including
concurrent attempts. It keeps the count of active sessions and a cumulative
start count even when the Sidecar is temporarily suspended. Runtime TLV fields
1 and 2 carry these counts. Optional U32 field 3 with value 1 identifies
confirmed launches, which take precedence over a separately polled process
roster. Older readers skip this field. Session IDs stay in the Host.
The account service determines time and rewards from authenticated events.

## Session-owned Sidecar HTTP exchanges

The Host exposes generic, generated binary HTTP exchanges to authenticated
Sidecars. It owns the configured HTTP transport, including committed proxy/PAC,
DNS/IP and provider policy. The plugin Sidecar retains guest permissions,
confirmation, credentials supplied by a guest, quotas and plugin identities.
Neither the transport nor its catalog references the plugin SDK.

Each session owns its upload/response IDs. Requests upload bounded bodies in
chunks, send once, read responses sequentially and release explicitly. Uncertain
send/read results are never replayed automatically. Response bodies are streamed;
large downloads do not become large IPC frames or whole-response allocations.
Idle expiry and session retirement cancel outstanding work. Retiring exchanges
remain charged against quotas until their operations and resource cleanup drain.
HTTP headers and bodies are excluded from diagnostic messages. Discovery requires
HostRequests and BinaryPayloads, independently of native UI readiness.

## Plugin ownership after the standalone cutover

The Host contains no plugin kernel, package loader, guest ABI adapter or plugin
UI controller. It has no build or runtime reference to `Nexa.Plugin.*` or
`PluginSidecar.*` assemblies. The independent Plugin Sidecar owns guest admission,
permissions, business translation, storage, offline restoration and presentation.
It registers its navigation through the same generic NXML extension mechanism
as every other Sidecar. The Host has no fixed plugin page or package picker.

Missing, disabled or failed Sidecars must not prevent ordinary Host composition.
Safe mode disables Sidecar activation at the generic session boundary. The Host
exposes only authenticated, versioned generic business and presentation catalogs,
including configured HTTP; no guest SDK value crosses those boundaries. Old
embedded-plugin integration tests retire with the removed owner. Sidecar-owned
tests exercise guest behavior, while native Host tests retain generic contracts,
resource ownership, UI routing and retirement coverage.

### Sidecar distribution

The release pipeline requires both reviewed source locks and both native
images from each target job. The same package set must reach the update
catalog for every supported RID. macOS sealing preserves each signed image
byte-for-byte. The components remain optional at runtime. Their SDKs,
native libraries and UI assets stay outside the Host project graph.

### Authenticated native Sidecar peer services

A generic broker may bind an admitted caller to an admitted peer's explicitly
exported `sidecar.service.*` binary Query registration. Ordinary UI queries and
commands are not peer exports. Binding resolves the numeric registration once
and pins both activation sessions. Calls carry only a session-owned lease ID
and at most 60 KiB of opaque data; the broker prepends the authenticated caller
package and session. The receiver authorizes that caller and interprets its own
service payload. Plugin contracts, permissions, grants and installation remain
in the receiving Sidecar, outside the Host.

Bindings have a two-minute idle lifetime, with at most 32 per caller and 256
in the process. One call per binding and at most 64 calls globally may be active.
Retiring bindings retain their reservations until admitted work drains. Calls
have a bounded deadline and are cancelled when either activation retires;
release and shutdown never run cancellation callbacks under the registry lock.
An uncertain call is not automatically replayed. The service extension has its
own generated binary schema and capability discovery, preserving existing
Sidecar protocol fields and the frozen guest ABI.

### Window shell scene transfer

Window peers may discover compact scene transfer with read-only shell operation 6.
Operation 7 renders against the last acknowledged frame. Operations 0 through 5
retain their v1 layouts for existing peers. Both ends retain at most one 4 MiB
baseline between renders. A compact reply reconstructs the exact canonical scene
packet before normal schema, sequence, resource and image admission. A missing
acknowledgement resets the baseline. Large frames use the ordinary full transfer.

## Catalog, instance and cloud boundaries

NexaUnifiedSource supplies the launcher's resource metadata through the existing Cloudflare
catalog. Provider identifiers, permitted file URLs, dependency edges and file hashes retain
their original meanings. Resource UI offers one catalog and no provider priority control.
Version filters list published Minecraft releases. Preview families are a presentation of the
upstream game manifest and selectable rows always resolve to an actual manifest ID.
The existing loader and game-download network policies remain separate.
Worker snapshots contain the complete authorized project metadata, translated description
when available, and file candidates. The launcher renders these fields without a per-card
lookup or mirror URL rewrite. Translation is confined to public upstream descriptions and
keyed by project, language, and the exact source digest. The Worker never wraps MCIM.
For Modrinth, only an eligible mainland client that explicitly selects a mirror may use
the alternate file URL. MCIM supplies live CurseForge metadata directly to clients
in every region, and never receives Modrinth queries from the Worker. The launcher independently
enforces HTTPS, host, filename, length and digest.
Local file identity checks stay separate from public discovery and never go to the Worker.

Version management reads bounded mod descriptors for navigation and capability
visibility. That inventory omits content hashes and stays inside the management
reader. Launch, installation, integrity decisions and content graphs require their
own full inventories. The navigation inventory cannot authorize any mutation.

Resource installs follow the selected launch instance unless the user chooses another
target in the catalog. This choice is local to the catalog and scoped to the current
library root. Project identity always includes the provider. The Minecraft owner returns
file stamps from the same pass that identifies installed mods. Only visible matches need
a batched compatibility lookup. Updates and re-enabling reuse the existing checked
content operations. A reviewed dependency plan binds the ordered files to the install.

Quick resource pack and shader installs carry the instance and game version over the
private Minecraft service wire. The owner resolves isolation, permits only the matching
pack directory and verifies the selected file before publishing it without overwriting.
Manual downloads retain the directory picker. The client and owner share a generated
schema fingerprint. No Sidecar interface or remote catalog schema changes.

The library owns managed installation roots and the selected default. A discovered official
Minecraft folder is optional and must exist before registration. Folder labels are metadata.
Adding or renaming a label must not move files. Import and export dialogs reuse the current
verified archives, file pickers and confirmation flows.

Market owns the cloud and plugin management entry points. Plugin remains optional and owns
guest execution. Only registered, admitted services may deliver or activate packages.
Cloud sync is scoped to the authenticated account and defaults to favorites and safe profile
descriptors. It excludes tokens, secrets, device credentials, private filesystem paths and
world data. Large file sync is a separate, quota-checked operation, hidden by default with
zero free storage. A local change or an offline session must not be discarded on a failed read.

Cloud synchronization is owned by signed Market. The launcher exposes a bounded, versioned
binary projection on private operation 5122 only to the active Market session. It contains
stable provider identifiers and display names. Host commands use revision checks for favorites.
New profile descriptors go through the account owner's additive import (native operation 203).
A restore never replaces a local credential, changes a selection or claims ownership. The
regional creation policy still applies. An online profile needs local authorization. No remote
address can configure an authentication provider or an executable. A device binds its local
sync baseline to one verified account. Switching accounts requires a deliberate rebind.
The API stores each collection separately with optimistic revision checks. Only a successful
round trip can advance the last common revision. Removing a cloud profile never deletes the
credentials of another device. A file-sync grant has an independent byte limit of zero unless
explicitly provisioned. It cannot be consumed by the metadata API.

Desktop memory pressure may reclaim caches and quiesce background Sidecar sessions.
A session with admitted NXML, UI modules or caption patches stays active, including
when it first starts or recovers under pressure. Suspension would retire the controls,
their state and command routes. Declarations without Host admission grant no exemption.
Explicit deactivation, disable, replacement, failure and shutdown still retire the session.

Only publisher-signed policy on the selected channel can require an upgrade. Discovery,
asset verification and rollback retain their existing trust roots. Retiring full downloads
does not authorize rewriting tags, removing update deltas or replacing signed checksums.

### Native first-run contributions

A signed OnboardingPage may include an optional FirstRun.step.nxml document.
The file contains data-bound content, action identifiers and flow decisions.
Desktop turns that small declaration into the same native layout, text,
scrollable form, controls and footer as first run. Only the Host generates
Back and Continue navigation. Commands still go through the owning XSR
registration. No extension markup, CSS or layout from the legacy entry is
mounted inside this frame. A malformed declaration rejects the contribution.
Earlier Hosts keep loading the original entry point. Receipts stay keyed by
package, target and onboarding revision. Returning to a step does not submit
its actions, change login state or grant consent.

### Local launcher assistant

The optional MCP Sidecar terminates the external stdio protocol. A user starts
the client adapter explicitly and pairs it in the launcher before access.
Both manual configuration and the assistant setup prompt reference the same
single pending invitation. Neither exports a key. The installed adapter loads
its local grant under the same OS user and installation path. Approval binds
a client-supplied label to that grant. A label does not identify a process.
Programs running as that OS user can reuse a paired configuration. Revocation
rotates the channel and ends active connections. Server instructions require the assistant to obtain
the user's permission. Existing launcher permission checks, sign-in and
sensitive confirmation dialogs remain user-controlled. No general OS command,
token export or arbitrary path reader is part of this interface.

Use the existing Host business API and credential-free public state for
launcher operations. Controls, presentation trees, simulated input, screen
coordinates, navigation and UI command injection are outside the MCP surface.
The only UI contributions are native setup and device pairing preferences.
Discovery, inputs and replies on the Host link use its negotiated numeric
contracts and generated binary codecs. Only the stdio edge speaks JSON-RPC.
The local broker checks the paired identity and route catalog before any
business operation. A disabled, absent or failed adapter must not block
launch, safe mode, or portable first start.

The MCP adapter is built from the launcher's exact revision and delivered as a
publisher-signed native package beside the Host. Its generated business bindings
and registration must match that Host. Verify its per-RID provenance and the
archive contents in the launcher pipeline. Keep its lifetime tied to the full
launcher installation. There is no independent MCP update feed. Market and
Plugin continue to use their own source locks, signatures and update feeds.

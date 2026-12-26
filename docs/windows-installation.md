# Windows installer and Explorer certificate trust

EXE and MSI offer a welcome flow, optional Windows 11 Explorer integration, and an interactive completion option to open NexaCL. Silent installation does not open the launcher. Installation remains machine-wide; the launcher and sparse-package registration run in the initiating user's context.

On a fresh interactive installation, Windows 11 context menu integration is
**selected by default**. Clear the task or deselect the MSI feature to skip
trusting the dedicated NexaCL code-signing certificate in
`LocalMachine/TrustedPeople` for every user. Unattended installation requires
explicit selection via the Explorer task or MSI feature. No certificate is
added to Root. The helper checks an embedded SHA-256 pin, end-entity Basic
Constraints, and code-signing-only EKU. It never imports a PFX or private key.

The interactive installer opens the launcher setup page in the initiating
user's context. Choose the launcher data folder for settings, profiles and logs.
Cache and Minecraft default to separate subfolders. To keep them elsewhere,
select independent locations outside the data folder. Existing Minecraft files
stay in place. Closing setup without saving defers configuration to the next
launch. Existing installations keep their settings. Silent installs and other
accounts configure their locations on first use.

For a custom installation directory, download the installer from the official
release page and select the same directory to upgrade. Existing launcher data
stays in place. The preinstalled update helper is limited to the standard
system path. A required update still offers manual download and exit.

Extract a portable package to a writable folder. Settings, profiles, cache,
logs, and the default Minecraft directory live beside the stable executable.
Portable startup skips setup and leaves the installed profile alone. An
explicit data-directory environment override takes precedence.

## Measuring idle desktop memory

Use a local, unsigned NativeAOT test build with a stable `2.x.y` product
identity and no publisher credentials. On a disposable Windows desktop,
build a matching offline Network owner and measure a copy of the payload.
Both output directories must be new. For ARM64 use `win-arm64`.

```powershell
python eng/diagnostics/publish_memory_fixture.py --rid win-x64 --output _tmp/offline-network
python eng/diagnostics/windows_memory_probe.py --payload _tmp/local-build --network-fixture _tmp/offline-network --output _tmp/memory-run
```

The probe refuses production Network owners. Its test-only HTTP handler serves
synthetic responses in process and counts necessary events without a server,
credentials or uploads. Never distribute the fixture or the measured copy.
The probe disables optional diagnostics and automatic update checks in its
own empty profile, starts the launcher in safe mode and samples its PID
for 60 seconds after the home window appears. The JSON report separates
private resident bytes, total resident bytes and private committed bytes.
It records system headroom with each sample. Compare like builds under
similar conditions. The probe never trims the working set. Safe mode uses
software rendering and excludes independently running Sidecars.

## Certificate lifetime

The administrator-owned registry journal under `HKLM/Software/NexaCL/ExplorerTrust` records installation roots and whether Nexa added the certificate. Reinstallation is idempotent. Another installation's reference preserves trust; after the final reference is removed, Nexa deletes only a certificate it added. Preexisting trust is preserved. MSI schedules certificate rollback after copying files; EXE cleans up trust if registration fails. Uninstallation removes package registrations before removing its trust reference. An interrupted operation leaves an ownership record available for repair/removal.

## Signing identity

Generate a persistent, dedicated identity once on a protected machine:

```powershell
./eng/release/prepare_windows_signing.ps1 -CreatePfxPath E:\secure\NexaCL-Explorer.pfx
```

Back up the PFX and password outside the repository. Configure GitHub Actions secrets `NEXA_SHELL_SIGNING_PFX_BASE64` and `NEXA_SHELL_SIGNING_PFX_PASSWORD`. The release workflow imports the key into its ephemeral user's personal store, sets `NEXA_WINDOWS_SIGNING_THUMBPRINT`, builds the native helper with the certificate's SHA-256 pin, signs the helper/DLL/MSIX, and packages only the public DER `signer.cer`. The key is removed from the runner afterward. Missing credentials fail packaging instead of silently publishing an unusable unsigned extension. Do not create a different signing identity for each build.

Self-signed output is not publicly trusted. The build does not install trust to make verification pass; Windows validates the signature during optional deployment after peer trust is established. A public CA identity also remains supported and receives SignTool chain verification. Changing the signer/publisher is a migration: retire all old installations or explicitly migrate their certificate references before retiring the old identity.

## Verification boundaries

Native tests use an in-memory certificate store and an isolated current-user registry fixture; they do not modify machine trust. Release smoke tests explicitly select the integration in both installers on disposable Windows runners, register the MSIX, and uninstall. Local installer compilation and certificate-state tests are distinct from an interactive wizard check and the complete NativeAOT release smoke.

On 2026-11-05, [Windows installer verification run 42024494062](https://github.com/Nexa-MC/NexaCL/actions/runs/42024494062) passed with the dedicated self-signed identity. It built both installers around a native fixture, verified default installation without certificate trust, opted into certificate trust and registered COM activation for both installer formats, and verified trust removal after uninstall. Signing keys were removed from the disposable build user's store. This does not claim a full launcher NativeAOT release run or interactive wizard screenshot verification.

Protected update admission accepts the known read/execute-only conditional ACLs added by sparse MSIX registration. It retains trusted-owner and write-protection checks, rejects unknown conditional rights, and does not repair installation permissions. Installer verification uses the actual NativeAOT update helper after default and opt-in installs on both Windows architectures.

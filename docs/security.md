# Trust, credentials, and regional policy

English | [简体中文](security.zh-CN.md)

Launcher updates and executable Sidecars must pass the defined source, pinned publisher, and content checks. The release identity for `GPG-PUBLIC-KEY.asc` is `70CB4C2BFA23C383E5DB86A3BCD2311337AC753B`. A trusted download location does not establish a content signature; unsigned historical archives cannot serve as trusted differential baselines.

Alpha 35 introduces a new publisher key. Clients through Alpha 34 retain their previous routes and key. For the first upgrade, download the full package from the [new releases page](https://github.com/MuXue1230-owo/NexaCL/releases) and verify its version, fingerprint and detached signature. The [archived public key](../eng/release/keys/alpha-through-34.asc) (`5701218D69B531E1A7ED35BB6E31F5974A273AEE`) authenticates historical Alpha 1 through 34 packages only. Clients accept new releases under the current key.

**Verify a download**  Place the installer, matching `.asc` signature and [public key](../GPG-PUBLIC-KEY.asc) in an empty directory. Run these commands from that directory.

```shell
gpg --dearmor --output ./Nexa-publisher.gpg ./GPG-PUBLIC-KEY.asc
gpg --show-keys --fingerprint ./Nexa-publisher.gpg
```

Check that exactly one primary key appears and that its full fingerprint matches the current release identity above. This example verifies the Alpha 36 Windows x64 installer. For other versions or platforms, replace both filenames with the exact names from the release.

```shell
gpgv --keyring ./Nexa-publisher.gpg ./Nexa-2.0.0.alpha.36-win-x64.setup.exe.asc ./Nexa-2.0.0.alpha.36-win-x64.setup.exe
```

Run the installer only if the fingerprint matches and `gpgv` succeeds.

Credentials, tokens, private keys, and API client identities must not enter source, test logs, UI state, or exportable diagnostics. Actions credentials, release private keys, and local CLI credentials are separate. The update repository holds public keys only and cannot resign source releases.

Downloads, imports, extraction, themes, and updates have bounded byte/count/path budgets. Reject traversal, link escapes, replacement races, duplicate entries, and cross-platform ambiguous paths. Protected updates retain admitted object permissions and use the installed helper; ordinary UI cannot reconstruct privileged targets from arbitrary paths.

Account eligibility checks apply worldwide. Game installation, modpack installation and launch file completion are available in every region; the country code only selects default download sources and mirrors and never hides or refuses a feature. UI, network, and plugin changes must preserve these service rules.

Themes are restricted styling resources, with a different admission policy from executable updates. Extensions pass capability, session, and resource admission. Trust changes must update contracts, implementations, and regression evidence together.

# Minecraft installer and MCIM

The host passes the current `network.provider-curseforge` setting to both
the install catalog and the installer. In every region, disabling CurseForge
blocks its MCIM metadata, files and official avatars. A missing installer
binding refuses the route. The separate mainland mirror setting governs
alternative Modrinth transfers. Existing source priorities never override
a provider opt-out. The existing
explicit live catalog switch is reserved for the mock Worker fixtures.
The MCIM path uses no API key, CurseForge API or launcher Worker.

Only MCIM metadata negotiates gzip. Uncompressed replies remain supported.
The wire body and decoded JSON each have an independent 8 MiB limit. The
single gzip member must have a complete CRC32 and decoded length trailer. A
request has 12 seconds to receive its headers and at most 12 seconds of
inactivity between body reads, with a 30-second total limit or the caller's
earlier cancellation. These budgets do not restart a request or loosen file
download checks. An unavailable catalog cannot discard the other source's
valid results.

For a CurseForge pack the installer resolves up to 50 archive references in
one batch. Project metadata supplies the Minecraft content type, distribution
permission and optional manual page. File metadata must match the project's
ID and exact requested file ID and contain a safe filename, size and SHA-1.
Incomplete batches can recover missing records from the corresponding MCIM
detail route under the same request budget. Each batch remains independent.
Only proven file URLs enter the transfer queue. A missing URL or distribution
restriction can still admit a local file of the correct size and digest.
The ordinary missing-file choice offers retry, cancellation and installation
with disclosed gaps. A retry looks up just the unresolved references.

Fabric API, QSL and OptiFabric use the same provider preference.
Keep the selected game and loader filters and deduplicate equal
downloads by hash and size. The catalog and recovery journal retain no MCIM
response or file URL. Recheck the selected file before installation. A
Modrinth archive cannot authorize its own MCIM mirror URL. The original
OptiFabric dependency check, transfer hash verification, progress accounting
and recovery behavior still apply.

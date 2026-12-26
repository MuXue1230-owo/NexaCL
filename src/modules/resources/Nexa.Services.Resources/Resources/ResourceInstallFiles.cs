using Nexa.Services.Files;
using Nexa.Services.Minecraft.Install;
using Nexa.Services.Minecraft.Process;

namespace Nexa.Services.Resources;

/// <summary>Operation-scoped proof of reusable bytes, independent of online project identification.</summary>
internal sealed class ResourceInstallFiles(ResourceInstanceContext context, IReadOnlyList<ResourceInstanceService.Fingerprint> files)
{
    internal ResourceInstanceContext Context => context;
    private string DirectoryPath => Path.Combine(context.GameDirectory, "mods");
    private readonly Dictionary<string, ContentFingerprint> _checked = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _reused = new(StringComparer.Ordinal);
    internal int Reused => _reused.Count;

    private static InvalidDataException Changed() => new("复用的模组文件已变更，请重新检查安装计划。未覆盖任何文件。");

    internal async Task<bool> MatchesAsync(ResourceVersion version, CancellationToken token)
    {
        if (version.File is not { Size: > 0 and <= 268435456 } selected ||
            !selected.Name.EndsWith(".jar", StringComparison.OrdinalIgnoreCase) ||
            selected.Sha512 is null && selected.Sha1 is null) return false;
        ResourceInstanceService.Fingerprint? enabled = null, disabled = null;
        foreach (var file in files)
        {
            token.ThrowIfCancellationRequested();
            if (file.Size != selected.Size) continue;
            // Cached identity and equal timestamps are discovery hints only. Rehash same-size
            // candidates once per operation, including renamed and unidentified local JARs.
            if (!_checked.TryGetValue(file.Name, out var actual))
            {
                var info = new FileInfo(Path.Combine(DirectoryPath, file.Name));
                if (!info.Exists || info.Length != file.Size) throw Changed();
                ResourceInstanceService.CheckLinks(info.FullName);
                await using var stream = new FileStream(info.FullName, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, true);
                actual = await ContentFingerprintReader.ReadAsync(stream, 268435456, token).ConfigureAwait(false);
                if (actual.Length != selected.Size) throw Changed();
                _checked.Add(file.Name, actual);
            }
            if (selected.Sha512 is not null && !actual.Sha512.Equals(selected.Sha512, StringComparison.OrdinalIgnoreCase)
                || selected.Sha1 is not null && !actual.Sha1.Equals(selected.Sha1, StringComparison.OrdinalIgnoreCase)) continue;
            if (!file.Enabled) { disabled = file; continue; }
            if (enabled is not null)
                throw await ConflictAsync(enabled.Name, version, false, token, file.Name).ConfigureAwait(false);
            enabled = file;
        }
        if (enabled is null)
        {
            if (disabled is not null) throw await ConflictAsync(disabled.Name, version, true, token).ConfigureAwait(false);
            return false;
        }
        _reused[enabled.Name] = _checked[enabled.Name].Sha256;
        return true;
    }

    internal async Task<InvalidDataException> ConflictAsync(string localName, ResourceVersion selected, bool disabled,
        CancellationToken token, string? duplicateName = null)
    {
        ResourceInstanceService.CheckLinks(DirectoryPath);
        var inventory = await LaunchModInventoryReader.ReadSubsetAsync(DirectoryPath,
            new HashSet<string>(StringComparer.Ordinal) { localName }, token).ConfigureAwait(false);
        var current = inventory.Mods.FirstOrDefault(m => !m.NestedCandidate);
        return ResourceDependencyVerifier.Conflict(current?.Id ?? selected.ProjectId, localName, current?.Version,
            duplicateName ?? selected.File?.Name ?? selected.Name,
            duplicateName is not null ? current?.Version : selected.Number, disabled, bothLocal: duplicateName is not null);
    }

    internal async Task<string?> VerifyAsync(LaunchModInventory? added, IReadOnlyList<LocalJarArtifact> artifacts, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (Directory.Exists(DirectoryPath)) ResourceInstanceService.CheckLinks(DirectoryPath);
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        var existing = await LaunchModInventoryReader.ReadForInstallAsync(DirectoryPath, names, token).ConfigureAwait(false);
        foreach (var (name, sha256) in _reused)
        {
            if (!names.TryGetValue(name, out var live) || live != sha256) throw Changed();
            foreach (var mod in existing.Mods.Where(m => m.Enabled && !m.NestedCandidate && m.ContentSha256 == sha256))
            {
                var other = existing.Mods.FirstOrDefault(m => m.Enabled && !m.NestedCandidate && m.Id == mod.Id && !ReferenceEquals(m, mod));
                if (other is not null)
                    throw ResourceDependencyVerifier.Conflict(mod.Id, name, mod.Version,
                        Name(other, false), other.Version, bothLocal: true);
            }
        }
        // Reusing a main JAR does not waive its actual loader dependency ranges.
        string? notice = ResourceDependencyVerifier.VerifyForInstall(added ?? new([], 0, true), existing, Name,
            _reused.Values.ToHashSet(StringComparer.Ordinal));
        if (added is null) return notice;
        // Check filename-only collisions for the whole transaction before importing any dependency.
        var offered = new Dictionary<string, LocalJarArtifact>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        foreach (var artifact in artifacts)
        {
            string leaf = Path.GetFileName(artifact.Path);
            bool duplicate = !offered.TryAdd(leaf, artifact);
            if (!duplicate && !Path.Exists(Path.Combine(DirectoryPath, leaf))) continue;
            var prior = duplicate ? offered[leaf] : null;
            var digest = prior?.Sha256 ?? names.GetValueOrDefault(leaf);
            var before = (duplicate ? added : existing).Mods.FirstOrDefault(m => !m.NestedCandidate && m.ContentSha256 == digest);
            var after = added.Mods.FirstOrDefault(m => !m.NestedCandidate && m.ContentSha256 == artifact.Sha256);
            string? id = before is not null && after is not null ? $"{before.Id} ↔ {after.Id}" : after?.Id ?? before?.Id;
            throw ResourceDependencyVerifier.Conflict(id, prior is null ? leaf : Path.GetFileName(prior.Path), before?.Version,
                leaf, after?.Version, bothNew: duplicate, sameName: true);
        }
        return notice;

        string? Name(LaunchModIdentity mod, bool incoming) => incoming
            ? Path.GetFileName(artifacts.FirstOrDefault(a => a.Sha256 == mod.ContentSha256)?.Path)
            : names.FirstOrDefault(kv => kv.Value == mod.ContentSha256).Key;
    }
}

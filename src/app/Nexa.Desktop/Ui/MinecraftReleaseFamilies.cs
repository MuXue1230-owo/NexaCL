using Nexa.Services.Minecraft.Install;

namespace Nexa.Desktop.Ui;

/// <summary>Families follow Mojang's newest-first manifest. Only a real manifest entry can be installed.</summary>
internal sealed class MinecraftReleaseFamilies
{
    private sealed class Family(string key)
    {
        internal string Key { get; } = key;
        internal InstallCatalogVersion? Release { get; set; }
        internal List<InstallCatalogVersion> Previews { get; } = [];
        internal InstallCatalogVersion Header => Release ?? Previews[0] with { Id = Key };
    }

    private readonly Dictionary<string, Family> _groups = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _expanded = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<Family> _ordered = [];

    internal static bool Published(InstallCatalogVersion item) =>
        item.Stable && item.Detail is not ("old_beta" or "old_alpha" or "snapshot");

    internal MinecraftReleaseFamilies(IReadOnlyList<InstallCatalogVersion> versions)
    {
        Family? current = null;
        HashSet<string> seen = new(StringComparer.Ordinal);
        foreach (var item in versions)
        {
            if (string.IsNullOrWhiteSpace(item.Id) || !seen.Add(item.Id)) continue;
            if (Published(item))
            {
                current = GetFamily(item.Id);
                current.Release = item;
                continue;
            }
            // Recent snapshots, pre-releases and release candidates name their own target.
            // Weekly snapshots only carry a date. Their next release appears above them.
            string? target = PreviewTarget(item.Id);
            if (target is not null) current = GetFamily(target);
            else if (item.Detail is "old_beta" or "old_alpha") current = GetFamily("@" + item.Detail);
            current ??= GetFamily("@next");
            current.Previews.Add(item);
        }
    }

    private Family GetFamily(string key)
    {
        if (!_groups.TryGetValue(key, out var group))
        {
            group = new(key);
            _groups.Add(key, group);
            _ordered.Add(group);
        }
        return group;
    }

    private static string? PreviewTarget(string id)
    {
        int split = id.AsSpan().IndexOfAny('-', ' ', '_');
        if (split <= 0 || !id.AsSpan(0, split).Contains('.')) return null;
        ReadOnlySpan<char> prefix = id.AsSpan(0, split);
        if (prefix[0] == '.' || prefix[^1] == '.' || prefix.Contains("..", StringComparison.Ordinal)) return null;
        foreach (char ch in prefix)
            if (!char.IsAsciiDigit(ch) && ch != '.') return null;
        return id[..split];
    }

    internal bool Toggle(string key)
    {
        if (!_groups.TryGetValue(key, out var group) || group.Previews.Count == 0) return false;
        if (!_expanded.Add(key)) _expanded.Remove(key);
        return true;
    }

    internal bool Expanded(string key) => _expanded.Contains(key);
    internal bool CanExpand(string key) => _groups.GetValueOrDefault(key)?.Previews.Count > 0;
    internal string Resolve(string id) => _groups.TryGetValue(id, out var group) && group.Release is null
        ? group.Previews[0].Id : id;

    internal IReadOnlyList<InstallCatalogVersion> Rows(string search)
    {
        List<InstallCatalogVersion> rows = [];
        foreach (var group in _ordered)
        {
            if (search.Length == 0)
            {
                rows.Add(group.Header);
                if (Expanded(group.Key)) rows.AddRange(group.Previews);
            }
            else
            {
                // Search individual previews even when their parent is collapsed.
                if (group.Key.Contains(search, StringComparison.OrdinalIgnoreCase) && !group.Key.StartsWith('@'))
                    rows.Add(group.Header);
                foreach (var preview in group.Previews)
                    if (preview.Id.Contains(search, StringComparison.OrdinalIgnoreCase)) rows.Add(preview);
            }
        }
        return rows;
    }
}

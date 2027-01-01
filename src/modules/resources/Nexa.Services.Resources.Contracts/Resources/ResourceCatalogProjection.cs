using System.Text.Json;

namespace Nexa.Services.Resources;

/// <summary>Only display facts are joined. Files and dependencies retain their original references.</summary>
internal static class ResourceCatalogProjection
{
    private sealed class Pairs
    {
        internal readonly Dictionary<string, int> Modrinth = new(StringComparer.OrdinalIgnoreCase);
        internal readonly Dictionary<string, int> CurseForge = new(StringComparer.OrdinalIgnoreCase);

        internal Pairs()
        {
            using var stream = typeof(ResourceProject).Assembly.GetManifestResourceStream("Nexa.Services.Resources.ChineseNames.json")!;
            using var document = JsonDocument.Parse(stream);
            int index = 0;
            foreach (var row in document.RootElement.EnumerateArray())
            {
                string mr = row[3].GetString()!, cf = row[2].GetString()!;
                int key = mr.Length == 0 || cf.Length == 0 ? 0 : ++index;
                if (mr.Length > 0 && !Modrinth.TryAdd(mr, key)) Modrinth[mr] = 0;
                if (cf.Length > 0 && !CurseForge.TryAdd(cf, key)) CurseForge[cf] = 0;
            }
        }
    }

    private static readonly Lazy<Pairs> Index = new(() => new Pairs());
    internal static void Prepare() => _ = Index.Value;

    private static int Key(ResourceProject row)
    {
        if (row.Kind != ResourceKind.Mod || row.Sources is not [var source] || source.ProjectId != row.Id) return 0;
        // Reserved ID pairs take precedence over publisher-controlled slugs.
        return (source.Provider, source.ProjectId) switch
        {
            (ResourceProvider.Modrinth, "P7dR8mSH") or (ResourceProvider.CurseForge, "306612") => -1,
            (ResourceProvider.Modrinth, "qvIfYCYJ") or (ResourceProvider.CurseForge, "634179") => -2,
            (ResourceProvider.Modrinth, _) => Index.Value.Modrinth.GetValueOrDefault(row.Slug),
            (ResourceProvider.CurseForge, _) => Index.Value.CurseForge.GetValueOrDefault(row.Slug),
            _ => 0
        };
    }

    internal static bool Matches(ResourceProject mr, ResourceProject cf) =>
        mr.Sources is [{ Provider: ResourceProvider.Modrinth }] &&
        cf.Sources is [{ Provider: ResourceProvider.CurseForge }] &&
        Key(mr) is var key && key != 0 && key == Key(cf);

    internal static ResourceProject Combine(ResourceProject mr, ResourceProject cf)
    {
        if (!Matches(mr, cf)) throw new InvalidDataException("Resource identities do not match.");
        long left = Math.Max(0, mr.Downloads), right = Math.Max(0, cf.Downloads);
        return mr with
        {
            Downloads = left > long.MaxValue - right ? long.MaxValue : left + right,
            Sources = [mr.Sources[0], cf.Sources[0]],
            IsLibrary = mr.IsLibrary || cf.IsLibrary,
            IconUrl = mr.IconUrl ?? cf.IconUrl
        };
    }

    internal static ResourceProject[] Projects(IEnumerable<ResourceProject> entries, ResourceOrder order)
    {
        var seen = new HashSet<ResourceReference>();
        var rows = new List<ResourceProject>();
        bool mr = false, cf = false;
        foreach (var row in entries)
        {
            if (row.Sources is [var source])
            {
                if (!seen.Add(source)) continue;
                if (source.Provider == ResourceProvider.Modrinth) mr = true;
                if (source.Provider == ResourceProvider.CurseForge) cf = true;
            }
            rows.Add(row);
        }
        if (mr && cf)
        {
            var matched = new Dictionary<int, (int Mr, int Cf)>();
            for (int i = 0; i < rows.Count; i++)
            {
                int key = Key(rows[i]);
                if (key == 0) continue;
                // 0 = absent, -1 = ambiguous, otherwise a one-based row index.
                var pair = matched.GetValueOrDefault(key);
                if (rows[i].Sources[0].Provider == ResourceProvider.Modrinth) pair.Mr = pair.Mr == 0 ? i + 1 : -1;
                else pair.Cf = pair.Cf == 0 ? i + 1 : -1;
                matched[key] = pair;
            }
            var removed = new HashSet<int>();
            foreach (var (a, b) in matched.Values)
            {
                if (a <= 0 || b <= 0) continue;
                rows[Math.Min(a, b) - 1] = Combine(rows[a - 1], rows[b - 1]);
                removed.Add(Math.Max(a, b) - 1);
            }
            if (removed.Count > 0) rows = rows.Where((_, index) => !removed.Contains(index)).ToList();
        }
        // Stable ties preserve source relevance even if the other provider finished first.
        return order == ResourceOrder.Downloads ? rows.OrderByDescending(row => row.Downloads).ToArray() : rows.ToArray();
    }

    internal static ResourceSearchResult Partial(ResourceSearchResult? mr, ResourceSearchResult? cf) =>
        mr is null ? cf! with { Notice = "Modrinth 暂时不可用" } : mr with { Notice = "CurseForge 暂时不可用" };

    internal static ResourceSearchResult Page(ResourceSearchResult mr, ResourceSearchResult cf, ResourceOrder order, bool collapse)
    {
        if (mr.Page != cf.Page) throw new InvalidDataException("Resource pages do not match.");
        var raw = new List<ResourceProject>(mr.Projects.Count + cf.Projects.Count);
        for (int i = 0; i < Math.Max(mr.Projects.Count, cf.Projects.Count); i++)
        {
            if (i < mr.Projects.Count) raw.Add(mr.Projects[i]);
            if (i < cf.Projects.Count) raw.Add(cf.Projects[i]);
        }
        // Desktop retains disjoint facts so a later page can change the ordering or
        // invalidate an ambiguous pair. Standalone API consumers need a folded page.
        IReadOnlyList<ResourceProject> rows = collapse ? Projects(raw, order) : raw;
        var notices = new[] { mr.Notice, cf.Notice }.Where(n => !string.IsNullOrWhiteSpace(n)).Distinct().ToArray();
        bool More(ResourceSearchResult p) => p.HasMore ?? ((long)p.Page + 1) * ResourceCatalogContract.PageSize < p.Total;
        return new(rows, (int)Math.Clamp((long)mr.Total + cf.Total - raw.Count + rows.Count, rows.Count, int.MaxValue), mr.Page)
        {
            HasMore = More(mr) || More(cf),
            IsStale = mr.IsStale || cf.IsStale,
            Notice = notices.Length > 0 ? string.Join("；", notices) : null
        };
    }
}

using System.Text.Json.Nodes;
namespace Nexa.Services.Resources;

[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001", Justification = "The asynchronous mutex is kept alive for outstanding requests and never opens a wait handle.")]
public sealed class ResourceFavoritesService(string? storagePath)
{
    private readonly SemaphoreSlim _gate = new(1);
    private List<ResourceProject>? _items;
    private long _revision;
    public Task<ResourceFavoritesSnapshot> ReadAsync(CancellationToken token) => Task.Run(() => ReadCoreAsync(token), token);
    private async Task<ResourceFavoritesSnapshot> ReadCoreAsync(CancellationToken token)
    {
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try { await LoadAsync(token).ConfigureAwait(false); return new(_items!.ToArray()) { Revision = _revision }; }
        finally { _gate.Release(); }
    }
    public Task SetAsync(ResourceFavoriteCommand command, CancellationToken token) => Task.Run(() => SetCoreAsync(command, token), token);
    private async Task SetCoreAsync(ResourceFavoriteCommand command, CancellationToken token)
    {
        if (command.Project.Sources.Count is 0 or > 2 || command.Project.Sources.Any(s => !Enum.IsDefined(s.Provider) || s.ProjectId.Length is 0 or > 64 || !s.ProjectId.All(char.IsAsciiLetterOrDigit))) throw new ArgumentException("收藏项目标识无效。");
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            await LoadAsync(token).ConfigureAwait(false);
            if (command.ExpectedRevision is { } expected && expected != _revision) throw new IOException("The favorites changed; refresh before applying this change.");
            var next = _items!.Where(p => !p.Sources.Intersect(command.Project.Sources).Any()).ToList();
            if (command.Saved) next.Insert(0, Bookmark(command.Project));
            await SaveAsync(next, token).ConfigureAwait(false);
        }
        finally { _gate.Release(); }
    }
    // Only the Host cloud coordinator can construct this complete, revision-bound snapshot.
    // Keep rich local display data and reject duplicates before the single atomic write.
    public async Task RestoreAsync(ResourceFavoritesSnapshot snapshot, CancellationToken token)
    {
        if (snapshot.Projects.Count > 1000) throw new InvalidDataException("收藏夹最多保存 1000 项。");
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            await LoadAsync(token).ConfigureAwait(false);
            if (snapshot.Revision != _revision) throw new IOException("收藏夹已变化，请重试。");
            var known = new Dictionary<ResourceReference, ResourceProject>();
            foreach (var item in _items!) foreach (var source in item.Sources) known.TryAdd(source, item);
            List<ResourceProject> next = [];
            HashSet<ResourceReference> seen = [];
            foreach (var project in snapshot.Projects)
            {
                if (!Enum.IsDefined(project.Kind) || project.Sources.Count is 0 or > 2 ||
                    project.Sources.Any(s => !Enum.IsDefined(s.Provider) || s.ProjectId.Length is 0 or > 64 ||
                        !s.ProjectId.All(char.IsAsciiLetterOrDigit) || !seen.Add(s)) ||
                    project.Sources.Select(s => s.Provider).Distinct().Count() != project.Sources.Count)
                    throw new InvalidDataException("收藏项目标识无效。");
                var retained = project.Sources.Select(s => known.GetValueOrDefault(s)).FirstOrDefault(p => p is not null);
                if (retained is not null && retained.Sources.Count == project.Sources.Count
                    && retained.Sources.All(project.Sources.Contains)) next.Add(retained);
                else next.Add(Bookmark(project));
            }
            await SaveAsync(next, token).ConfigureAwait(false);
        }
        finally { _gate.Release(); }
    }
    private async Task SaveAsync(List<ResourceProject> next, CancellationToken token)
    {
        if (next.Count > 1000) throw new InvalidDataException("收藏夹最多保存 1000 项。");
        if (storagePath is not null)
        {
            var array = new JsonArray();
            foreach (var p in next)
            {
                var sources = new JsonArray(p.Sources.Select(s => (JsonNode?)new JsonObject { ["provider"] = (int)s.Provider, ["id"] = s.ProjectId }).ToArray());
                if (p.Sources.Any(source => source.Provider == ResourceProvider.CurseForge))
                {
                    array.Add((JsonNode)new JsonObject { ["kind"] = (int)p.Kind, ["sources"] = sources });
                    continue;
                }
                array.Add((JsonNode)new JsonObject
                {
                    ["kind"] = (int)p.Kind,
                    ["id"] = p.Id,
                    ["title"] = Clip(p.Title),
                    ["description"] = Clip(p.Description),
                    ["author"] = Clip(p.Author),
                    ["downloads"] = p.Downloads,
                    ["slug"] = p.Slug,
                    ["chinese"] = Clip(p.ChineseName ?? ""),
                    ["icon"] = p.IconUrl,
                    ["library"] = p.IsLibrary,
                    ["sources"] = sources
                });
            }
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(storagePath))!);
            string temporary = storagePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try { await File.WriteAllTextAsync(temporary, array.ToJsonString(), token).ConfigureAwait(false); token.ThrowIfCancellationRequested(); File.Move(temporary, storagePath, true); }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }
        _items = next; _revision++;
    }

    private async Task LoadAsync(CancellationToken token)
    {
        if (_items is not null) return;
        List<ResourceProject> items = [];
        if (storagePath is not null && File.Exists(storagePath))
        {
            await using var input = File.OpenRead(storagePath); using var buffer = new MemoryStream();
            await Nexa.Services.Files.ArchiveReadBudget.CopyAsync(input, buffer, input.Length, 8 * 1024 * 1024, new(8 * 1024 * 1024), token).ConfigureAwait(false);
            var array = JsonNode.Parse(buffer.GetBuffer().AsSpan(0, (int)buffer.Length), documentOptions: new() { MaxDepth = 8 }) as JsonArray ?? throw new InvalidDataException("收藏文件无效。");
            foreach (var node in array.Take(1000))
            {
                if (node is not JsonObject p || p["sources"] is not JsonArray refs) continue;
                var sources = refs.OfType<JsonObject>().Take(2).Select(s => new ResourceReference((ResourceProvider)(s["provider"]?.GetValue<int>() ?? -1), s["id"]?.ToString() ?? "")).ToArray();
                if (sources.Length == 0 || sources.Any(s => !Enum.IsDefined(s.Provider) || s.ProjectId.Length is 0 or > 64 || !s.ProjectId.All(char.IsAsciiLetterOrDigit))) continue;
                var source = sources[0];
                string website = source.Provider == ResourceProvider.Modrinth ? "https://modrinth.com/project/" : "https://www.curseforge.com/projects/";
                string icon = p["icon"]?.ToString() ?? "";
                items.Add(Bookmark(new(source.ProjectId, Clip(p["title"]?.ToString() ?? ""), Clip(p["description"]?.ToString() ?? ""), Clip(p["author"]?.ToString() ?? ""), p["downloads"]?.GetValue<long>() ?? 0, website + source.ProjectId)
                { Kind = (ResourceKind)(p["kind"]?.GetValue<int>() ?? 0), Sources = sources, Slug = p["slug"]?.ToString() ?? "", ChineseName = Clip(p["chinese"]?.ToString() ?? ""), IconUrl = ResourceIconService.IsAllowed(icon) ? icon : null, IsLibrary = p["library"]?.GetValue<bool>() ?? false }));
            }
        }
        _items = items;
    }
    // A saved selection is user data. Live fields must be reloaded when opening it.
    private static ResourceProject Bookmark(ResourceProject project)
    {
        if (!project.Sources.Any(s => s.Provider == ResourceProvider.CurseForge)) return project;
        var first = project.Sources[0];
        string link = first.Provider == ResourceProvider.Modrinth ? "https://modrinth.com/project/" : "https://www.curseforge.com/projects/";
        return new(first.ProjectId, string.Join(" · ", project.Sources.Select(s => $"{s.Provider} #{s.ProjectId}")),
            "", "", 0, link + first.ProjectId)
        { Kind = project.Kind, Sources = project.Sources.ToArray() };
    }

    private static string Clip(string value) => value[..Math.Min(value.Length, 2000)];
}

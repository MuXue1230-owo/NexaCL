using System.Globalization;
using System.Text.Json;

namespace Nexa.Services.Resources;

/// <summary>Keyless, operation-scoped Minecraft lookups on the registered MCIM service.</summary>
public sealed class CurseForgeResourceCatalog(ResourceProviderHttp transport) : IResourceCatalogSource, IResourceFileSource, IResourceChangelogSource
{
    private const ResourceProvider Provider = ResourceProvider.CurseForge;
    private const int MaxFiles = 10000;
    private sealed record Project(ResourceProject Card, bool Distributable);
    private static readonly (ResourceKind Kind, int Class, string Path)[] Sections =
    [
        (ResourceKind.Mod, 6, "mc-mods"), (ResourceKind.Modpack, 4471, "modpacks"),
        (ResourceKind.ResourcePack, 12, "texture-packs"), (ResourceKind.Shader, 6552, "shaders"),
        (ResourceKind.DataPack, 6945, "data-packs"), (ResourceKind.World, 17, "worlds")
    ];

    private static InvalidDataException Invalid() => new("MCIM 的项目信息不完整或与所选资源不符，请刷新后重试。");
    private static string Id(string text) => McimCatalog.Identifier(text) ? text : throw Invalid();
    private static long Number(JsonElement item, string key)
        => item.ValueKind == JsonValueKind.Object && item.TryGetProperty(key, out var row) && row.ValueKind == JsonValueKind.Number &&
            row.TryGetInt64(out long value) && value >= 0 ? value : throw Invalid();
    private static bool Yes(JsonElement item, string key)
        => item.ValueKind == JsonValueKind.Object && item.TryGetProperty(key, out var row) && row.ValueKind == JsonValueKind.True;
    private static string Text(JsonElement item, string key, int length = 2000, bool optional = false)
    {
        if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty(key, out var field) || field.ValueKind != JsonValueKind.String)
            return optional ? "" : throw Invalid();
        string value = field.GetString()!;
        if (optional) return value.Length <= length ? value : value[..length];
        return value.Length > length || string.IsNullOrWhiteSpace(value) || value.Any(char.IsControl) ? throw Invalid() : value;
    }

    private static JsonElement[] List(JsonElement item, string key, int cap, bool optional = false)
    {
        if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty(key, out var rows)) return optional ? [] : throw Invalid();
        return rows.ValueKind == JsonValueKind.Array && rows.GetArrayLength() <= cap ? rows.EnumerateArray().ToArray() : throw Invalid();
    }

    private static (JsonElement[] Rows, int Total) Page(JsonDocument document, int index, int maximum)
    {
        var root = document.RootElement;
        var items = List(root, "data", maximum);
        if (!root.TryGetProperty("pagination", out var page)) throw Invalid();
        long count = Number(page, "totalCount");
        if (Number(page, "index") != index || Number(page, "resultCount") != items.Length ||
            items.Length > 0 && index + items.Length > count || index < count && items.Length == 0) throw Invalid();
        return (items, (int)Math.Min(10000, count));
    }

    private static string Escape(string value, int maximum) => value.Length <= maximum && !value.Any(char.IsControl)
        ? Uri.EscapeDataString(value) : throw new ArgumentException("资源筛选无效。");
    private static int Loader(string tag) => tag.ToLowerInvariant() switch
    { "forge" => 1, "fabric" => 4, "quilt" => 5, "neoforge" => 6, _ => 0 };

    private static string Filter(string game, string loader)
    {
        int code = Loader(loader);
        return (game.Length == 0 ? "" : "&gameVersion=" + Escape(game, 40)) +
            (code == 0 ? "" : "&modLoaderType=" + code.ToString(CultureInfo.InvariantCulture));
    }

    private static Project Parse(JsonElement item, string? expected = null)
    {
        string id = Id(Number(item, "id").ToString(CultureInfo.InvariantCulture));
        if (expected is not null && id != expected || Number(item, "gameId") != 432 || !Yes(item, "isAvailable")) throw Invalid();
        long classId = Number(item, "classId");
        var section = Sections.FirstOrDefault(s => s.Class == classId);
        if (section.Class == 0) throw Invalid();
        string slug = Text(item, "slug", 180);
        if (slug.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_'))) throw Invalid();
        var authors = List(item, "authors", 256, true).Take(8).Select(a => Text(a, "name", 225, true)).Where(s => s.Length > 0);
        string icon = item.TryGetProperty("logo", out var logo) ? Text(logo, "url", 2048, true) : "";
        string url = "https://www.curseforge.com/minecraft/" + section.Path + "/" + slug;
        return new(new(id, Text(item, "name"), Text(item, "summary", 2000, true), string.Join(", ", authors),
            Number(item, "downloadCount"), url)
        {
            Slug = slug,
            Kind = section.Kind,
            Sources = [new(Provider, id)],
            IsLibrary = List(item, "categories", 100, true).Any(c => c.ValueKind == JsonValueKind.Object &&
                c.TryGetProperty("id", out var cat) && cat.ValueKind == JsonValueKind.Number && cat.TryGetInt32(out int n) && n == 421),
            IconUrl = ResourceIconService.IsAllowed(icon) && new Uri(icon).IdnHost.EndsWith(".forgecdn.net", StringComparison.Ordinal) ? icon : null
        }, Yes(item, "allowModDistribution"));
    }

    private async Task<Project> GetProject(string id, CancellationToken token)
    {
        using var doc = await transport.ReadMcimAsync("mods/" + Id(id), token).ConfigureAwait(false);
        return Parse(doc.RootElement.GetProperty("data"), id);
    }

    // The two metadata endpoints are independent. Do not admit a file until its
    // owner, distribution permission, identifiers and digest have all been checked.
    private async Task<(Project Owner, JsonDocument Files)> ReadWithProjectAsync(string id, string path, CancellationToken token)
    {
        var owner = GetProject(id, token);
        if (owner.IsCompleted)
            return (await owner.ConfigureAwait(false), await transport.ReadMcimAsync(path, token).ConfigureAwait(false));

        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        var files = transport.ReadMcimAsync(path, stop.Token);
        try
        {
            var project = await owner.ConfigureAwait(false);
            return (project, await files.ConfigureAwait(false));
        }
        catch
        {
            stop.Cancel();
            // Release any body received while the project lookup was failing.
            await ((Task)files).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            if (files.IsCompletedSuccessfully) files.Result.Dispose();
            throw;
        }
    }

    public async Task<ResourceSearchResult> SearchAsync(ResourceSearchQuery query, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!Enum.IsDefined(query.Kind) || !Enum.IsDefined(query.Order) || query.Page is < 0 or > 499) throw Invalid();
        var section = Sections.Single(s => s.Kind == query.Kind);
        string tag = ResourceSearchCategories.ForProvider(query.Tag, Provider);
        string loader = query.Kind is ResourceKind.Mod or ResourceKind.Modpack ? query.Loader : "";
        if (query.Tag.Length != 0 && !McimCatalog.Identifier(tag) || loader.Length > 0 && Loader(loader) == 0)
            return new([], 0, query.Page) { HasMore = false };
        int index = query.Page * ResourceCatalogContract.PageSize;
        int order = query.Order switch { ResourceOrder.Downloads => 6, ResourceOrder.Updated => 3, _ => 2 };
        string search = FormattableString.Invariant($"mods/search?gameId=432&classId={section.Class}&pageSize=20&index={index}&sortOrder=desc&sortField={order}") +
            (query.Text.Length == 0 ? "" : "&searchFilter=" + Escape(query.Text, 200)) +
            Filter(query.GameVersion, loader) + (tag.Length == 0 ? "" : "&categoryId=" + tag);
        using var doc = await transport.ReadMcimAsync(search, token).ConfigureAwait(false);
        var (items, total) = Page(doc, index, ResourceCatalogContract.PageSize);
        var projects = new List<ResourceProject>();
        HashSet<string> ids = new(StringComparer.Ordinal);
        bool partial = false;
        foreach (var row in items)
        {
            token.ThrowIfCancellationRequested();
            if (!Yes(row, "isAvailable")) continue;
            // Isolate malformed discovery rows. Detail and file authorization remain strict.
            ResourceProject card;
            try { card = Parse(row).Card; }
            catch (Exception error) when (error is InvalidDataException or InvalidOperationException or JsonException)
            { partial = true; continue; }
            if (card.Kind != query.Kind || !ids.Add(card.Id)) throw Invalid();
            projects.Add(card);
        }
        if (partial && projects.Count == 0) throw Invalid();
        return new(projects, total, query.Page)
        {
            HasMore = index + items.Length < total,
            Notice = partial ? "CurseForge 部分项目未通过校验" : null,
        };
    }

    private static ResourceVersion Version(Project project, JsonElement raw, string? expected = null)
    {
        string id = Id(Number(raw, "id").ToString(CultureInfo.InvariantCulture));
        if (expected is not null && id != expected || Number(raw, "modId").ToString(CultureInfo.InvariantCulture) != project.Card.Id ||
            Number(raw, "gameId") != 432) throw Invalid();
        string fileName = Text(raw, "fileName", 240);
        var tags = List(raw, "gameVersions", 300)
            .Select(r => r.ValueKind == JsonValueKind.String ? r.GetString()! : throw Invalid()).ToArray();
        string[] games = tags.Where(s => s.Length is > 0 and <= 64 && Loader(s) == 0 && s is not ("Client" or "Server")).Distinct().ToArray();
        string[] loaders = project.Card.Kind == ResourceKind.DataPack ? ["datapack"] :
            tags.Where(s => Loader(s) != 0).Select(s => s.ToLowerInvariant()).Distinct().ToArray();
        var dependencies = List(raw, "dependencies", 256).Select(item =>
            new ResourceDependency(Id(Number(item, "modId").ToString(CultureInfo.InvariantCulture)), null,
                Number(item, "relationType") switch
                {
                    1 => "embedded",
                    2 => "optional",
                    3 => "required",
                    4 => "tool",
                    5 => "incompatible",
                    6 => "include",
                    _ => throw Invalid()
                })).ToArray();
        long size = Number(raw, "fileLength");
        string published = Text(raw, "fileDate", 64);
        if (!DateTimeOffset.TryParse(published, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var date)) throw Invalid();
        ResourceFile? file = null;
        if (project.Distributable && size is > 0 and <= 2147483648L && !fileName.Any(c => "<>:\"/\\|?*".Contains(c)) &&
            !fileName.EndsWith('.') && !fileName.EndsWith(' ') && McimCatalog.TryDownload(raw, out var url))
        {
            var digests = List(raw, "hashes", 12).Where(McimCatalog.IsSha1).ToArray();
            if (digests.Length == 1)
                file = new(fileName, url.AbsoluteUri, size, Text(digests[0], "value", 40).ToLowerInvariant(), null);
        }
        string name = Text(raw, "displayName", 512, true);
        return new(id, string.IsNullOrWhiteSpace(name) ? fileName : name, fileName,
            Number(raw, "releaseType") switch { 1 => "正式版", 2 => "Beta", 3 => "Alpha", _ => "未标注" },
            games, loaders, date.UtcDateTime.ToString("O", CultureInfo.InvariantCulture), project.Card.Website + "/files/" + id)
        { Provider = Provider, ProjectId = project.Card.Id, File = file, Dependencies = dependencies };
    }

    public async Task<ResourceDetail> DetailAsync(ResourceDetailQuery query, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        string prefix = $"mods/{Id(query.ProjectId)}/files?pageSize=50{Filter(query.GameVersion, query.Loader)}&index=";
        var (project, first) = await ReadWithProjectAsync(query.ProjectId, prefix + "0", token).ConfigureAwait(false);
        using var firstPage = first;
        var files = new List<ResourceVersion>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        string loader = project.Card.Kind is ResourceKind.Mod or ResourceKind.Modpack or ResourceKind.DataPack ? query.Loader : "";
        string actualPrefix = $"mods/{project.Card.Id}/files?pageSize=50{Filter(query.GameVersion, loader)}&index=";
        int next = 0, total;
        do
        {
            using var remaining = next == 0 && prefix == actualPrefix ? null
                : await transport.ReadMcimAsync(actualPrefix + next.ToString(CultureInfo.InvariantCulture), token).ConfigureAwait(false);
            var page = Page(remaining ?? firstPage, next, 50);
            total = page.Total;
            foreach (var row in page.Rows)
            {
                token.ThrowIfCancellationRequested();
                if (!Yes(row, "isAvailable")) continue;
                var file = Version(project, row);
                if (query.GameVersion.Length > 0 && !file.Games.Contains(query.GameVersion, StringComparer.Ordinal)) continue;
                if (loader.Length > 0 && !file.Loaders.Contains(loader, StringComparer.OrdinalIgnoreCase)) continue;
                if (ids.Add(file.Id)) files.Add(file);
            }
            next += page.Rows.Length;
        } while (next < total && next < MaxFiles);
        return new(project.Card, "", files.OrderByDescending(v => v.Published, StringComparer.Ordinal).ToArray())
        { Notice = project.Distributable ? null : "作者未开放第三方下载，请前往项目主页。" };
    }

    public async Task<ResourceVersion?> ReadVersionAsync(ResourceDownloadCommand command, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (command.Provider != Provider || !McimCatalog.Identifier(command.VersionId)) throw Invalid();
        var (project, doc) = await ReadWithProjectAsync(command.ProjectId,
            $"mods/{Id(command.ProjectId)}/files/{Id(command.VersionId)}", token).ConfigureAwait(false);
        using (doc) return Version(project, doc.RootElement.GetProperty("data"), command.VersionId);
    }

    public async Task<ResourceChangelog> ReadChangelogAsync(ResourceChangelogQuery query, CancellationToken token)
    {
        if (query.Source.Provider != Provider) throw Invalid();
        using var doc = await transport.ReadMcimAsync($"mods/{Id(query.Source.ProjectId)}/files/{Id(query.VersionId)}/changelog", token).ConfigureAwait(false);
        string log = Text(doc.RootElement, "data", 32768, true);
        return new(System.Net.WebUtility.HtmlDecode(System.Text.RegularExpressions.Regex.Replace(
            log, "<[^>]+>", " ", System.Text.RegularExpressions.RegexOptions.NonBacktracking, TimeSpan.FromMilliseconds(200))).Trim());
    }
}

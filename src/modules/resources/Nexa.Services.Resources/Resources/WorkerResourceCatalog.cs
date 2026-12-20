using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Nexa.Services.Resources;

/// <summary>The edge owns Modrinth snapshots. CurseForge results live only for the current operation.</summary>
internal sealed partial class WorkerResourceCatalog(ResourceProviderHttp http, Func<string?> interfaceLanguage)
    : IResourceCatalogSource, IResourceFileSource, IResourceChangelogSource
{
    internal const string ModeVariable = ResourceCatalogGateway.ModeVariable;

    internal static bool Enabled => ResourceCatalogGateway.Enabled;

    internal static IResourceCatalogSource Compose(HttpClient client, ResourceProviderHttp transport,
        ResourceOnlineInformationCache information, Func<string?> language)
    {
        if (Enabled)
            return new WorkerResourceCatalog(transport, language);
        return new MergedResourceCatalog(new ResourceCatalogService(client, transport),
            new CurseForgeResourceCatalog(transport), information, () => transport.CachePolicyIdentity)
        { ModrinthOnly = true };
    }

    private string Language()
    {
        string? configured = interfaceLanguage();
        string locale = (string.IsNullOrWhiteSpace(configured) || configured == "auto"
            ? CultureInfo.CurrentUICulture.Name : configured).Replace('_', '-');
        if (locale.StartsWith("zh-Hant", StringComparison.OrdinalIgnoreCase) || locale.Equals("zh-TW", StringComparison.OrdinalIgnoreCase)
            || locale.Equals("zh-HK", StringComparison.OrdinalIgnoreCase) || locale.Equals("zh-MO", StringComparison.OrdinalIgnoreCase)) return "zh-Hant";
        return locale.StartsWith("zh", StringComparison.OrdinalIgnoreCase) ? "zh-Hans" : "en";
    }

    private static string Source(ResourceProvider provider) => provider switch
    {
        ResourceProvider.Modrinth => "modrinth",
        ResourceProvider.CurseForge => "curseforge",
        _ => throw new ArgumentException("资源来源无效。")
    };

    private static string Encode(string value, int maximum)
    {
        if (value.Length > maximum || value.Any(char.IsControl)) throw new ArgumentException("资源筛选条件无效。");
        return Uri.EscapeDataString(value);
    }

    private async Task<JsonDocument> ReadAsync(string operation, string parameters, string language,
        ResourceProvider provider, CancellationToken token)
    {
        string noTranslation = operation is "search" or "detail" && !http.CountryPolicy.IsMainlandChina ? "&translate=0" : "";
        JsonDocument document;
        try
        {
            document = await http.ReadCatalogAsync(provider, $"{operation}?lang={language}{noTranslation}&{parameters}", token).ConfigureAwait(false);
        }
        catch (HttpRequestException e) when (e.StatusCode == System.Net.HttpStatusCode.Forbidden)
        { throw new IOException("当前资源目录尚未启用该来源。", e); }
        catch (HttpRequestException e) { throw new IOException("暂时无法连接资源目录。", e); }
        try
        {
            JsonElement root = document.RootElement;
            if (Text(root, "lang") != language) throw Invalid();
            return document;
        }
        catch { document.Dispose(); throw; }
    }

    public async Task<ResourceSearchResult> SearchAsync(ResourceSearchQuery query, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!Enum.IsDefined(query.Kind) || !Enum.IsDefined(query.Order) || query.Page is < 0 or > 499) throw new ArgumentException("资源筛选无效。");
        ResourceSearchCategories.Validate(query.Tag);
        if (query.Provider is null)
        {
            if (!http.ProviderEnabled(ResourceProvider.Modrinth)) query = query with { Provider = ResourceProvider.CurseForge };
            else if (!http.ProviderEnabled(ResourceProvider.CurseForge)) query = query with { Provider = ResourceProvider.Modrinth };
        }
        string provider = query.Provider is { } selected ? Source(selected) : "all";
        if (query.Provider is { } only && !http.ProviderEnabled(only)) throw new IOException("所选资源来源已关闭。");
        string parameters = $"source={provider}&kind={query.Kind.ToString().ToLowerInvariant()}&tag={Encode(query.Tag, 80)}" +
            $"&order={query.Order.ToString().ToLowerInvariant()}&page={query.Page.ToString(CultureInfo.InvariantCulture)}" +
            $"&game={Encode(query.GameVersion, 40)}&loader={Encode(query.Loader, 40)}";
        string language = Language();
        _ = Encode(query.Text, 200);
        var index = await Task.Run(() => ChineseResourceIndex.Shared.Value, token).ConfigureAwait(false);
        // Only the bundled Chinese aliases expand a query. Cross-provider identities
        // come from the gateway's reviewed ID pairs, never from a name or slug.
        var terms = index.Find(query.Text).Select(entry => query.Provider == ResourceProvider.CurseForge ? entry.CurseForge : entry.Modrinth)
            .Where(value => value.Length > 0).Distinct(StringComparer.Ordinal).DefaultIfEmpty(query.Text);
        async Task<ResourceSearchResult> SearchTermAsync(string term)
        {
            using var document = await ReadAsync("search", parameters + "&q=" + Encode(term, 200), language,
                query.Provider ?? ResourceProvider.Modrinth, token).ConfigureAwait(false);
            JsonElement root = document.RootElement;
            bool live = ResourceCatalogGateway.IsLive(root);
            if (Integer(root, "page") != query.Page || (query.Provider.HasValue &&
                live != (query.Provider == ResourceProvider.CurseForge))) throw Invalid();
            var projects = Items(root, "projects", 40).Select(value => index.Decorate(Project(value, language))).ToArray();
            if (projects.Any(p => p.Kind != query.Kind || p.Sources.Any(s =>
                !live && s.Provider == ResourceProvider.CurseForge || query.Provider is { } only && s.Provider != only))) throw Invalid();
            return new(projects, (int)Integer(root, "total", 20000), query.Page)
            { HasMore = Flag(root, "hasMore"), Notice = Notice(root) };
        }
        var results = await Task.WhenAll(terms.Select(SearchTermAsync)).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        return new(Array.AsReadOnly(results.SelectMany(r => r.Projects).DistinctBy(p => p.Sources[0]).ToArray()),
            results.Sum(r => r.Total), query.Page)
        { HasMore = results.Any(r => r.HasMore == true), Notice = results.Select(r => r.Notice).FirstOrDefault(n => n is not null) };
    }

    public async Task<ResourceDetail> DetailAsync(ResourceDetailQuery query, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        ResourceReference[] refs = query.Sources.Count == 0 ? [new(ResourceProvider.Modrinth, query.ProjectId)] : query.Sources.Distinct().ToArray();
        if (refs.Length > 2 || refs.DistinctBy(s => s.Provider).Count() != refs.Length || refs.Any(s => !Valid(s.Provider, s.ProjectId)))
            throw new ArgumentException("资源标识无效。");
        var language = Language();
        refs = refs.Where(s => http.ProviderEnabled(s.Provider)).ToArray();
        if (refs.Length == 0) throw new IOException("所选资源来源已关闭。");
        string ids = string.Join('&', refs.Select(s => Source(s.Provider) + "=" + s.ProjectId));
        using var document = await ReadAsync("detail", ids + $"&game={Encode(query.GameVersion, 40)}&loader={Encode(query.Loader, 40)}",
            language, refs[0].Provider, token).ConfigureAwait(false);
        var root = document.RootElement;
        var card = Project(Property(root, "project"), language);
        if (card.Sources.Any(s => !refs.Contains(s)) ||
            ResourceCatalogGateway.IsLive(root) != card.Sources.Any(s => s.Provider == ResourceProvider.CurseForge)) throw Invalid();
        var versions = new List<ResourceVersion>();
        var seen = new HashSet<(ResourceProvider Provider, string Id)>();
        foreach (var item in Items(root, "versions", 10000))
        {
            token.ThrowIfCancellationRequested();
            var version = Version(item);
            if (!card.Sources.Contains(new(version.Provider, version.ProjectId)) || !seen.Add((version.Provider, version.Id))) throw Invalid();
            if (query.GameVersion.Length > 0 && !version.Games.Contains(query.GameVersion, StringComparer.Ordinal)) continue;
            if (query.Loader.Length > 0 && !version.Loaders.Contains(query.Loader, StringComparer.OrdinalIgnoreCase)) continue;
            versions.Add(version);
        }
        var index = await Task.Run(() => ChineseResourceIndex.Shared.Value, token).ConfigureAwait(false);
        return new(index.Decorate(card), Text(root, "license"),
            Array.AsReadOnly(versions.OrderByDescending(v => v.Published, StringComparer.Ordinal).ToArray()))
        { Notice = Notice(root) };
    }

    public async Task<ResourceVersion?> ReadVersionAsync(ResourceDownloadCommand command, CancellationToken token)
    {
        if (!Valid(command.Provider, command.VersionId) ||
            (command.ProjectId.Length != 0 || command.Provider == ResourceProvider.CurseForge) && !Valid(command.Provider, command.ProjectId))
            throw new ArgumentException("资源版本标识无效。");
        if (!http.ProviderEnabled(command.Provider)) throw new IOException("所选资源来源已关闭。");
        string project = command.ProjectId.Length == 0 ? "" : "&id=" + command.ProjectId;
        using var document = await ReadAsync("version", $"source={Source(command.Provider)}&version={command.VersionId}{project}",
            Language(), command.Provider, token).ConfigureAwait(false);
        var version = Version(Property(document.RootElement, "version"));
        if (ResourceCatalogGateway.IsLive(document.RootElement) != (command.Provider == ResourceProvider.CurseForge) ||
            version.Provider != command.Provider || version.Id != command.VersionId ||
            command.ProjectId.Length != 0 && version.ProjectId != command.ProjectId) throw Invalid();
        return version;
    }

    public async Task<ResourceChangelog> ReadChangelogAsync(ResourceChangelogQuery query, CancellationToken token)
    {
        var version = await ReadVersionAsync(new(query.Source.Provider, query.Source.ProjectId, query.VersionId, "", query.MirrorFirst), token).ConfigureAwait(false);
        return new(version?.Changelog ?? "");
    }

    internal async Task<ResourceTranslation> TranslateAsync(ResourceTranslationQuery query, CancellationToken token)
    {
        string language = Language();
        if (query.Source.Provider != ResourceProvider.Modrinth || !http.ProviderEnabled(query.Source.Provider) || language == "en" || !http.CountryPolicy.IsMainlandChina) return new(null);
        string hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(query.Original)));
        using var document = await ReadAsync("translation",
            $"source={Source(query.Source.Provider)}&id={query.Source.ProjectId}&originalHash={hash}", language, query.Source.Provider, token).ConfigureAwait(false);
        var root = document.RootElement;
        return new(Text(root, "original") == query.Original ? Text(root, "translatedDescription") : null);
    }
}

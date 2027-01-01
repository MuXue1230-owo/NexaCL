using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Nexa.Services.Resources;

/// <summary>The edge owns Modrinth snapshots. CurseForge results live only for the current operation.</summary>
internal sealed partial class WorkerResourceCatalog(ResourceProviderHttp http, Func<string?> interfaceLanguage)
    : IResourceCatalogSource, IResourceFileSource, IResourceChangelogSource
{
    internal bool ModrinthOnly => !http.ProviderEnabled(ResourceProvider.CurseForge);

    internal static IResourceCatalogSource Compose(HttpClient client, ResourceProviderHttp transport,
        ResourceOnlineInformationCache information, Func<string?> language)
        => new WorkerResourceCatalog(transport, language) { Direct = new(transport) };

    internal string Language()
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
        catch (HttpRequestException e) when (e.StatusCode is { } code)
        { throw new IOException($"资源目录暂时不可用（HTTP {(int)code}），请稍后重试。", e); }
        catch (HttpRequestException e) { throw new IOException("暂时无法连接资源目录。", e); }
        try
        {
            JsonElement root = document.RootElement;
            if (Text(root, "lang") != language) throw Invalid();
            return document;
        }
        catch { document.Dispose(); throw; }
    }

    private async Task<ResourceSearchResult> WorkerSearch(ResourceSearchQuery query, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!Enum.IsDefined(query.Kind) || !Enum.IsDefined(query.Order) || query.Page is < 0 or > 499) throw new ArgumentException("资源筛选无效。");
        ResourceSearchCategories.Validate(query.Tag);
        if (ModrinthOnly)
        {
            if (query.Provider == ResourceProvider.CurseForge) throw new IOException(ResourceCatalogGateway.Unavailable);
            query = query with { Provider = ResourceProvider.Modrinth };
        }
        else if (query.Provider is null)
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
        using var document = await ReadAsync("search", parameters + "&q=" + Encode(query.Text, 200), language,
            query.Provider ?? ResourceProvider.Modrinth, token).ConfigureAwait(false);
        JsonElement root = document.RootElement;
        bool live = ResourceCatalogGateway.IsLive(root);
        if (Direct is not null && provider == "all" && Items(root, "disabled", 2).Any(v => Value(v) == "curseforge")) Disabled();
        if (Integer(root, "page") != query.Page || (query.Provider.HasValue &&
            live != (query.Provider == ResourceProvider.CurseForge))) throw Invalid();
        var projects = Items(root, "projects", 40).Select(value => Project(value, language)).ToArray();
        if (projects.Any(p => p.Kind != query.Kind || p.Sources.Any(s =>
            !live && s.Provider == ResourceProvider.CurseForge || query.Provider is { } only && s.Provider != only))) throw Invalid();
        return new(Array.AsReadOnly(projects), (int)Integer(root, "total", 20000), query.Page)
        { HasMore = Flag(root, "hasMore"), Notice = Notice(root) };
    }

    private async Task<ResourceDetail> WorkerDetail(ResourceDetailQuery query, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        ResourceReference[] refs = query.Sources.Count == 0 ? [new(ResourceProvider.Modrinth, query.ProjectId)] : query.Sources.Distinct().ToArray();
        if (refs.Length > 2 || refs.DistinctBy(s => s.Provider).Count() != refs.Length || refs.Any(s => !Valid(s.Provider, s.ProjectId)))
            throw new ArgumentException("资源标识无效。");
        if (ModrinthOnly)
        {
            refs = refs.Where(s => s.Provider == ResourceProvider.Modrinth).ToArray();
            if (refs.Length == 0) throw new IOException(ResourceCatalogGateway.Unavailable);
        }
        var language = Language();
        refs = refs.Where(s => http.ProviderEnabled(s.Provider)).ToArray();
        if (refs.Length == 0) throw new IOException("所选资源来源已关闭。");
        string ids = string.Join('&', refs.Select(s => Source(s.Provider) + "=" + s.ProjectId));
        using var document = await ReadAsync("detail", ids + $"&game={Encode(query.GameVersion, 40)}&loader={Encode(query.Loader, 40)}",
            language, refs[0].Provider, token).ConfigureAwait(false);
        var root = document.RootElement;
        if (Direct is not null && refs.Any(r => r.Provider == ResourceProvider.CurseForge) &&
            Items(root, "disabled", 2).Any(v => Value(v) == "curseforge")) Disabled();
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
        return new(card, Text(root, "license"),
            Array.AsReadOnly(versions.OrderByDescending(v => v.Published, StringComparer.Ordinal).ToArray()))
        { Notice = Notice(root) };
    }

    public async Task<ResourceVersion?> ReadVersionAsync(ResourceDownloadCommand command, CancellationToken token)
        => (await ReadDownloadAsync(command, token).ConfigureAwait(false)).Version;

    internal async Task<(ResourceVersion Version, string? Mirror)> ReadDownloadAsync(ResourceDownloadCommand command, CancellationToken token)
    {
        if (ModrinthOnly && command.Provider == ResourceProvider.CurseForge) throw new IOException(ResourceCatalogGateway.Unavailable);
        if (!Valid(command.Provider, command.VersionId) ||
            (command.ProjectId.Length != 0 || command.Provider == ResourceProvider.CurseForge) && !Valid(command.Provider, command.ProjectId))
            throw new ArgumentException("资源版本标识无效。");
        if (!http.ProviderEnabled(command.Provider)) throw new IOException("所选资源来源已关闭。");
        if (Direct is not null && command.Provider == ResourceProvider.CurseForge)
        {
            if (!DirectMode)
            {
                try { return await WorkerVersion(command, token).ConfigureAwait(false); }
                catch (CatalogSourceDisabledException) { Disabled(); }
            }
            return (await Direct.ReadVersionAsync(command, token).ConfigureAwait(false) ?? throw Invalid(), null);
        }
        return await WorkerVersion(command, token).ConfigureAwait(false);
    }

    private async Task<(ResourceVersion Version, string? Mirror)> WorkerVersion(ResourceDownloadCommand command, CancellationToken token)
    {
        string project = command.ProjectId.Length == 0 ? "" : "&id=" + command.ProjectId;
        using var document = await ReadAsync("version", $"source={Source(command.Provider)}&version={command.VersionId}{project}",
            Language(), command.Provider, token).ConfigureAwait(false);
        var row = Property(document.RootElement, "version");
        var version = Version(row);
        if (ResourceCatalogGateway.IsLive(document.RootElement) != (command.Provider == ResourceProvider.CurseForge) ||
            version.Provider != command.Provider || version.Id != command.VersionId ||
            command.ProjectId.Length != 0 && version.ProjectId != command.ProjectId) throw Invalid();
        string? mirror = null;
        if (command.Provider == ResourceProvider.Modrinth && command.MirrorFirst && http.CountryPolicy.IsMainlandChina &&
            http.MirrorEnabled() && version.File is { } file)
        {
            var files = Items(row, "files", 100).ToArray();
            var selected = files.FirstOrDefault(item => Flag(item, "primary"), files[0]);
            var alternate = selected.TryGetProperty("mcim", out _) ? Optional(selected, "mcim") : null;
            if (alternate is not null && Uri.TryCreate(alternate, UriKind.Absolute, out var target) &&
                target.Scheme == "https" && target.IdnHost == "mod.mcimirror.top" && target.IsDefaultPort &&
                target.UserInfo.Length == 0 && target.Query.Length == 0 && target.Fragment.Length == 0 &&
                target.AbsolutePath == new Uri(file.Url).AbsolutePath && target.AbsoluteUri == alternate &&
                !alternate.Contains("%25", StringComparison.Ordinal) && !alternate.Contains("%2f", StringComparison.OrdinalIgnoreCase) &&
                !alternate.Contains("%5c", StringComparison.OrdinalIgnoreCase) && !alternate.Contains("%2e", StringComparison.OrdinalIgnoreCase))
                mirror = alternate;
        }
        return (version, mirror);
    }

    public async Task<ResourceChangelog> ReadChangelogAsync(ResourceChangelogQuery query, CancellationToken token)
    {
        var version = await ReadVersionAsync(new(query.Source.Provider, query.Source.ProjectId, query.VersionId, "", query.MirrorFirst), token).ConfigureAwait(false);
        if (DirectMode && query.Source.Provider == ResourceProvider.CurseForge && version?.File is not null)
            return await Direct!.ReadChangelogAsync(query, token).ConfigureAwait(false);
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

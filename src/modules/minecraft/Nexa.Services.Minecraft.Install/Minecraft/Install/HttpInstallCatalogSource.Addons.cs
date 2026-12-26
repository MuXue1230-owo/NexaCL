using System.Text.Json;
namespace Nexa.Services.Minecraft.Install;

public sealed partial class HttpInstallCatalogSource
{
    private sealed record AddonSourceResult(IReadOnlyList<InstallCatalogVersion> Versions, string? Error);
    private async Task<IReadOnlyList<InstallCatalogVersion>> ReadMergedAddonAsync(InstallLoader loader, string game, CancellationToken token)
    {
        async Task<AddonSourceResult> Read(string name, Func<Task<IReadOnlyList<InstallCatalogVersion>>> read)
        {
            try { return new(await read().ConfigureAwait(false), null); }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
            catch (Exception error) when (error is not OutOfMemoryException and not AccessViolationException)
            { return new([], name + " 获取失败，请稍后重试。"); }
        }
        Task<AddonSourceResult> modrinth = Read("Modrinth", () => ReadModrinthAddonAsync(loader, game, token));
        Task<AddonSourceResult> curseForge = Read("CurseForge", () => ReadCurseForgeAddonAsync(loader, game, token));
        AddonSourceResult[] sources = await Task.WhenAll(modrinth, curseForge).ConfigureAwait(false);
        string warning = string.Join("；", sources.Where(source => source.Error is not null).Select(source => source.Error));
        List<InstallCatalogVersion> merged = [];
        foreach (InstallCatalogVersion candidate in sources.SelectMany(source => source.Versions))
        {
            InstallDownload file = candidate.Downloads![0];
            // Equal display names alone do not identify files across providers.
            if (file.Sha1 is { Length: 40 } hash && hash.All(char.IsAsciiHexDigit) && file.Size > 0 &&
                merged.Any(existing => existing.Downloads!.Any(download => download.Size == file.Size &&
                    string.Equals(download.Sha1, hash, StringComparison.OrdinalIgnoreCase)))) continue;
            merged.Add(candidate);
        }
        if (merged.Count == 0 && warning.Length > 0) throw new IOException(warning);
        return Array.AsReadOnly(merged.Select(version => version with { Warning = warning.Length > 0 ? warning : null }).ToArray());
    }
    private Task<IReadOnlyList<InstallCatalogVersion>> ReadModrinthAddonAsync(InstallLoader loader, string game, CancellationToken token)
        => ReadWorkerAddonAsync(loader, game, false, token);
    private Task<IReadOnlyList<InstallCatalogVersion>> ReadCurseForgeAddonAsync(InstallLoader loader, string game, CancellationToken token)
        => LiveCatalog ? ReadWorkerAddonAsync(loader, game, true, token)
            : CanUseMcim ? ReadMcimAddonAsync(loader, game, token)
            : Task.FromResult<IReadOnlyList<InstallCatalogVersion>>([]);

    private async Task<IReadOnlyList<InstallCatalogVersion>> ReadWorkerAddonAsync(InstallLoader loader, string game,
        bool live, CancellationToken token)
    {
        string project = live ? CurseAddonProject(loader).ToString(System.Globalization.CultureInfo.InvariantCulture)
            : loader == InstallLoader.FabricApi ? "P7dR8mSH" : "qvIfYCYJ";
        string source = live ? "curseforge" : "modrinth";
        string required = loader == InstallLoader.Qsl ? "quilt" : "fabric";
        string route = $"detail?{source}={project}&game={Uri.EscapeDataString(game)}&loader={required}&lang=en&translate=0";
        using var client = CatalogHttpFactory?.Invoke(false);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        using var json = await ResourceCatalogGateway.ReadAsync(client ?? http, route, timeout.Token, requireLive: live).ConfigureAwait(false);
        JsonElement root = json.RootElement, card = root.GetProperty("project");
        if (ResourceCatalogGateway.IsLive(root) != live || Text(root, "lang") != "en" || Text(card, "source") != source || Text(card, "id") != project ||
            Text(card, "kind") != "mod") throw new InvalidDataException("附加组件的来源或项目不匹配。");
        List<InstallCatalogVersion> versions = [];
        HashSet<string> seen = [];
        foreach (var version in root.GetProperty("versions").EnumerateArray())
        {
            token.ThrowIfCancellationRequested();
            string id = Text(version, "id");
            if (Text(version, "source") != source || Text(version, "projectId") != project || !seen.Add(id) ||
                (live ? !int.TryParse(id, out int fileId) || fileId <= 0 || id[0] == '0' || !id.All(char.IsAsciiDigit)
                    : id.Length is 0 or > 64 || !id.All(char.IsAsciiLetterOrDigit)))
                throw new InvalidDataException("附加组件版本身份不匹配。");
            if (!version.GetProperty("games").EnumerateArray().Any(value => value.GetString() == game) ||
                !version.GetProperty("loaders").EnumerateArray().Any(value => value.GetString() == required)) continue;
            var files = version.GetProperty("files");
            var file = files.EnumerateArray().SingleOrDefault(f => f.GetProperty("primary").ValueKind == JsonValueKind.True);
            if (file.ValueKind == JsonValueKind.Undefined && !live && files.GetArrayLength() > 0) file = files[0];
            if (file.ValueKind != JsonValueKind.Object || Text(file, "access") != "public") continue;
            string filename = Text(file, "name"), url = Text(file, "url"), sha1 = Text(file, "sha1");
            long size = Number(file, "size");
            string build = live && filename.Length > 4 ? filename[..^4] : Text(version, "number");
            bool approved = live ? ResourceCatalogGateway.IsApprovedFile(url, filename)
                : Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == "https" && uri.Host == "cdn.modrinth.com" &&
                uri.IsDefaultPort && uri.UserInfo.Length == 0 && uri.Query.Length == 0 && uri.Fragment.Length == 0 &&
                Uri.UnescapeDataString(uri.AbsolutePath) == $"/data/{project}/versions/{id}/{filename}";
            if (!MinecraftVersionPaths.IsSafeReference(filename) || !filename.EndsWith(".jar", StringComparison.OrdinalIgnoreCase) ||
                build.Length is 0 or > 256 || !approved ||
                sha1.Length != 40 || !sha1.All(char.IsAsciiHexDigit) || size is <= 0 or > MinecraftModpackArchive.MaxFile)
                throw new InvalidDataException("附加组件校验信息无效。");
            string provider = live ? "CurseForge" : "Modrinth";
            InstallDownload download = new(provider, filename, new Uri(url), sha1, size);
            versions.Add(new(build, provider, Text(version, "channel") == "release", Array.AsReadOnly(new[] { download })));
        }
        return versions.AsReadOnly();
    }
    private static long Number(JsonElement item, string key) => item.TryGetProperty(key, out JsonElement value) && value.TryGetInt64(out long number) ? number : 0;
    private static bool DownloadUri(string value, out Uri? uri) => Uri.TryCreate(value, UriKind.Absolute, out uri) && uri.Scheme == Uri.UriSchemeHttps;
}

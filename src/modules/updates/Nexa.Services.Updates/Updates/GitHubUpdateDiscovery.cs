using System.Net;
using System.Text.Json;

namespace Nexa.Services.Updates;

/// <summary>Public discovery is routing data; the helper still independently admits signed bytes.</summary>
internal static class GitHubUpdateDiscovery
{
    private const int MaximumBytes = 4 * 1024 * 1024;
    private const int PageSize = 10;
    private const int MaximumPages = 3;

    // Pin both the API and asset paths to the same repository. Only a missing repository
    // can fall back to the distribution mirror. Invalid data and access failures stay fatal.
    internal static async Task<string?> ReadCatalogAsync(HttpClient http, Action<string, JsonElement> inspect,
        CancellationToken token)
    {
        foreach (var slug in new[] { LauncherRepository.Slug, LauncherRepository.UpdatesSlug })
        {
            string root = "https://github.com/" + slug;
            for (int page = 1; page <= MaximumPages; page++)
            {
                if (await FetchAsync(http, slug, page, token).ConfigureAwait(false) is not { } data)
                {
                    if (page == 1) break;
                    throw new InvalidDataException("更新版本列表不完整。");
                }
                using var document = JsonDocument.Parse(data.Bytes);
                if (document.RootElement.ValueKind != JsonValueKind.Array || document.RootElement.GetArrayLength() > PageSize)
                    throw new InvalidDataException("更新版本列表无效。");
                inspect(root, document.RootElement);
                if (!data.Next || page == MaximumPages) return root;
            }
        }
        return null;
    }

    private static async Task<(byte[] Bytes, bool Next)?> FetchAsync(HttpClient http, string slug, int page,
        CancellationToken token)
    {
        string url = FormattableString.Invariant($"https://api.github.com/repos/{slug}/releases?per_page={PageSize}&page={page}");
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.UserAgent.ParseAdd("NexaCL-Update/1.0");
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength > MaximumBytes) throw new InvalidDataException("更新信息超过大小限制。");
        await using var input = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        using var buffer = new MemoryStream();
        byte[] chunk = new byte[8192];
        int read;
        while ((read = await input.ReadAsync(chunk, token).ConfigureAwait(false)) > 0)
        {
            if (read > MaximumBytes - buffer.Length) throw new InvalidDataException("更新信息超过大小限制。");
            buffer.Write(chunk, 0, read);
        }
        // Only the relation is a signal. Never follow a server-supplied target or page number.
        bool next = response.Headers.TryGetValues("Link", out var links)
            && links.Any(value => value.Contains("rel=\"next\"", StringComparison.OrdinalIgnoreCase));
        return (buffer.ToArray(), next);
    }

    internal static async Task<NexaUpdateStatus?> ReadAsync(HttpClient http, NexaUpdateQuery query,
        UpdateVersion current, CancellationToken token, IUpdateSignatureVerifier? verifier = null)
    {
        JsonElement? selected = null;
        UpdateVersion best = current;
        string? repository = await ReadCatalogAsync(http, (root, page) =>
        {
            JsonElement? candidateFromPage = null;
            foreach (var release in page.EnumerateArray())
            {
                if (release.GetProperty("draft").GetBoolean()) continue;
                string tag = release.GetProperty("tag_name").GetString() ?? "";
                string version = tag.StartsWith('v') ? tag[1..] : tag;
                if (!UpdateVersion.TryParse(version, out var candidate) || candidate.ToString() != version || candidate.Major != 2
                    || candidate.Stage == UpdateVersionStage.Ci
                    || query.Channel == "stable" && candidate.Stage != UpdateVersionStage.Stable
                    || query.Channel == "beta" && candidate.Stage == UpdateVersionStage.Alpha) continue;
                if (release.GetProperty("prerelease").GetBoolean() != (candidate.Stage != UpdateVersionStage.Stable))
                    throw new InvalidDataException("更新通道与版本不匹配。");
                string releaseUrl = root + "/releases/tag/" + tag;
                if (release.GetProperty("html_url").GetString() != releaseUrl)
                    throw new InvalidDataException("更新说明地址无效。");
                if (candidate.CompareTo(best) <= 0) continue;
                candidateFromPage = release;
                best = candidate;
            }
            // Only retain the current winner after this page is disposed.
            if (candidateFromPage is { } latest) selected = latest.Clone();
        }, token).ConfigureAwait(false);
        if (repository is null) return null;
        // Earlier releases may already have retired their full packages. Only
        // the highest eligible version may offer paths or request a decision.
        if (selected is not { } target) return new NexaUpdateStatus(null);
        string selectedTag = target.GetProperty("tag_name").GetString()!;
        string installer = query.RuntimeIdentifier.StartsWith("win-", StringComparison.Ordinal) ? "setup.exe"
            : query.RuntimeIdentifier.StartsWith("osx-", StringComparison.Ordinal) ? "dmg" : "AppImage";
        string portable = query.RuntimeIdentifier.StartsWith("win-", StringComparison.Ordinal) ? "portable.zip" : "portable.tar.gz";
        string prefix = "Nexa-" + best + "-" + query.RuntimeIdentifier + ".";
        var assets = target.GetProperty("assets");
        if (assets.ValueKind != JsonValueKind.Array || assets.GetArrayLength() > 1024)
            throw new InvalidDataException("更新安装包列表无效。");
        var setup = Asset(repository, assets, selectedTag, prefix + installer);
        var archive = Asset(repository, assets, selectedTag, prefix + portable);
        var offer = new NexaUpdateOffer(best.ToString(), setup.Url, archive.Url, repository + "/releases/tag/" + selectedTag);
        if (verifier is not null && current.Stage != UpdateVersionStage.Ci
            && await RequiredUpdatePolicy.AdmitAsync(http, verifier, query, offer.Version, portable, repository,
                selectedTag, assets, setup, archive, token).ConfigureAwait(false))
            offer = offer with { IsRequired = true };
        return new NexaUpdateStatus(offer);
    }

    internal readonly record struct AssetInfo(string Name, string Url, long Size, string? Digest);

    internal static AssetInfo Asset(string repository, JsonElement assets, string tag, string name)
    {
        string expected = repository + "/releases/download/" + tag + "/" + name;
        AssetInfo? found = null;
        foreach (var asset in assets.EnumerateArray())
        {
            if (asset.GetProperty("name").GetString() != name) continue;
            long size = asset.GetProperty("size").GetInt64();
            if (found is not null || size <= 0 || asset.GetProperty("browser_download_url").GetString() != expected)
                throw new InvalidDataException("更新安装包地址无效。");
            found = new(name, expected, size, asset.TryGetProperty("digest", out var digest) ? digest.GetString() : null);
        }
        return found ?? throw new InvalidDataException("发布缺少当前平台的安装包。");
    }
}

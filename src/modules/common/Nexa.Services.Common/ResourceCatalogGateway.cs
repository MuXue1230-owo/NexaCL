using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace Nexa.Services;

/// <summary>Shared, keyless client for the first-party metadata API. Live responses are operation-scoped.</summary>
internal static class ResourceCatalogGateway
{
    internal const string Unavailable = "Alpha 35 暂不支持 CurseForge，请使用 Modrinth。";
    internal const string Host = "api.pcln.top";
    // Alpha 35 ships the direct Modrinth catalog. Only test fixtures inject the preview adapter.
    internal static bool Enabled => false;

    internal static async Task<JsonDocument> ReadAsync(HttpClient http, string route, CancellationToken token,
        string? json = null, bool requireLive = false)
    {
        string operation = route.Split('?', 2)[0];
        if (json is null ? operation is not ("search" or "detail" or "version" or "translation") : route != "pack-files")
            throw new ArgumentException("资源目录操作无效。", nameof(route));
        var url = new Uri($"https://{Host}/v2/launcher/resources/{route}");
        using var request = new HttpRequestMessage(json is null ? HttpMethod.Get : HttpMethod.Post, url);
        request.Headers.UserAgent.ParseAdd("NexaCL/2.0 (https://github.com/MuXue1230-owo/NexaCL)");
        request.Headers.CacheControl = new CacheControlHeaderValue { NoStore = true };
        if (json is not null) request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        if (response.RequestMessage?.RequestUri is { } final && final != url) throw Invalid();
        response.EnsureSuccessStatusCode();
        var document = await ReadBoundedAsync(response, token).ConfigureAwait(false);
        try
        {
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("schema", out var schema) ||
                schema.ValueKind != JsonValueKind.Number || !schema.TryGetInt32(out int version) || version != 1 ||
                !root.TryGetProperty("op", out var op) || op.ValueKind != JsonValueKind.String || op.GetString() != operation ||
                !root.TryGetProperty("expiresAt", out var stamp) || stamp.ValueKind != JsonValueKind.Number || !stamp.TryGetInt64(out long expiry))
                throw Invalid();
            // An older Modrinth-only Worker can omit live. Zero is never a valid TTL.
            if (root.TryGetProperty("live", out var list) && (list.ValueKind != JsonValueKind.Array || list.GetArrayLength() > 1 ||
                list.GetArrayLength() == 1 && (list[0].ValueKind != JsonValueKind.String || list[0].GetString() != "curseforge")))
                throw Invalid();
            if (IsLive(root))
            {
                if (expiry != 0 || response.Headers.CacheControl?.NoStore != true || operation == "translation") throw Invalid();
            }
            else
            {
                long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                if (requireLive || expiry <= now || expiry > now + 86_405_000) throw Invalid();
            }
            return document;
        }
        catch { document.Dispose(); throw; }
    }

    internal static bool IsLive(JsonElement root) =>
        root.TryGetProperty("live", out var live) && live.GetArrayLength() == 1;

    internal static bool IsApprovedFile(string url, string name)
    {
        if (url.Length > 2048 || name.Length is 0 or > 240 || name is "." or ".." ||
            name.IndexOfAny(['/', '\\', ':']) >= 0 || name.Any(char.IsControl) ||
            !Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
            !uri.IsDefaultPort || uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0 ||
            !IsForgeCdn(uri) || uri.AbsoluteUri != url || url.Contains("%25", StringComparison.Ordinal) ||
            url.Contains("%2e", StringComparison.OrdinalIgnoreCase) || url.Contains("%2f", StringComparison.OrdinalIgnoreCase) ||
            url.Contains("%5c", StringComparison.OrdinalIgnoreCase) || url.Contains("%3f", StringComparison.OrdinalIgnoreCase) ||
            url.Contains("%23", StringComparison.OrdinalIgnoreCase) ||
            url.Contains('\\') || url.Contains("/../", StringComparison.Ordinal) || url.Contains("/./", StringComparison.Ordinal)) return false;
        var parts = uri.AbsolutePath.Split('/');
        return parts is ["", "files", { Length: > 0 }, { Length: > 0 }, _] && parts[2].All(char.IsAsciiDigit) &&
            parts[3].All(char.IsAsciiDigit) && Uri.UnescapeDataString(parts[4]) == name;
    }

    private static bool IsForgeCdn(Uri address) =>
        address.IdnHost is "media.forgecdn.net" or "mediafilez.forgecdn.net" or "edge.forgecdn.net";

    // A redirect may select an official CDN edge for this file, never a mirror,
    // another artifact, an expiring link or a different metadata provider.
    internal static void CheckFileRedirect(Uri original, Uri destination)
    {
        if (!IsForgeCdn(original) && !IsForgeCdn(destination)) return;
        if (!IsForgeCdn(original) || original.AbsolutePath != destination.AbsolutePath ||
            !IsApprovedFile(destination.OriginalString, Uri.UnescapeDataString(original.Segments[^1])))
            throw new InvalidDataException("文件重定向与已核验的下载地址不一致。");
    }

    private static InvalidDataException Invalid() => new("资源目录的响应、有效期或缓存策略无效。");

    internal static async Task<JsonDocument> ReadBoundedAsync(HttpResponseMessage response, CancellationToken token)
    {
        const int limit = 8 * 1024 * 1024;
        if (response.Content.Headers.ContentLength > limit) throw new InvalidDataException("资源站响应过大。");
        await using var input = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        using var output = new MemoryStream();
        byte[] buffer = new byte[16384];
        while (true)
        {
            int read = await input.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, limit - output.Length + 1)), token).ConfigureAwait(false);
            if (read == 0) break;
            if (output.Length + read > limit) throw new InvalidDataException("资源站响应过大。");
            output.Write(buffer, 0, read);
        }
        return JsonDocument.Parse(output.GetBuffer().AsMemory(0, (int)output.Length), new() { MaxDepth = 32 });
    }
}

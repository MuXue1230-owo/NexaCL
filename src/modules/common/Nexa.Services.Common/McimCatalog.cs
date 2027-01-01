using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Nexa.Services.Files;

namespace Nexa.Services;

/// <summary>Registered launcher-to-MCIM requests only. No arbitrary hosts, credentials or shared response cache.</summary>
internal static class McimCatalog
{
    internal const string Host = "mod.mcimirror.top";
    internal const string Agent = "NexaCL/2.0 (https://github.com/MuXue1230-owo/NexaCL)";
    private static readonly TimeSpan IdleTimeout = TimeSpan.FromSeconds(12);
    private const string Root = "https://" + Host + "/curseforge/v1/";
    internal static bool Identifier(string id) => id is { Length: > 0 and <= 10 } && id[0] != '0' &&
        id.All(char.IsAsciiDigit) && int.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out _);

    internal static Task<JsonDocument> ReadAsync(HttpClient http, RegionalPolicy region, string path,
        CancellationToken token, string? body = null) => SendAsync(http, region, path, body, false, token);

    // Only resource metadata GETs expose a retry signal. Batch and installer callers stay single-shot.
    internal static Task<JsonDocument> ReadResourceAsync(HttpClient http, RegionalPolicy region, string path,
        CancellationToken token) => SendAsync(http, region, path, null, true, token);

    internal sealed class GatewayFailure(System.Net.HttpStatusCode status)
        : HttpRequestException("MCIM 网关暂时不可用。", null, status);

    private static async Task<JsonDocument> SendAsync(HttpClient http, RegionalPolicy region, string path,
        string? body, bool resourceGet, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(region); // The same registered endpoint serves every region.
        token.ThrowIfCancellationRequested();
        if (path.Length is 0 or > 4096 || path.Contains('#') || path.Contains('\\') || path.Any(char.IsControl))
            throw Invalid();
        string[] parts = path.Split('?', 2);
        if (body is not null)
        {
            if (path is not ("mods" or "mods/files") || body.Length > 4096) throw Invalid();
            using var ids = JsonDocument.Parse(body, new() { MaxDepth = 3 });
            string member = path == "mods" ? "modIds" : "fileIds";
            if (ids.RootElement.ValueKind != JsonValueKind.Object || ids.RootElement.EnumerateObject().Count() != 1 ||
                !ids.RootElement.TryGetProperty(member, out var values) || values.ValueKind != JsonValueKind.Array ||
                values.GetArrayLength() is < 1 or > 50 || values.EnumerateArray().Any(v =>
                    v.ValueKind != JsonValueKind.Number || !v.TryGetInt32(out int id) || id < 1)) throw Invalid();
        }
        else
        {
            bool search = parts[0] == "mods/search";
            var route = parts[0].Split('/');
            if (!search && !(route is ["mods", _] or ["mods", _, "description"] or ["mods", _, "files"]
                or ["mods", _, "files", _] or ["mods", _, "files", _, "changelog"] && Identifier(route[1])
                && (route.Length < 4 || Identifier(route[3])))) throw Invalid();
            if (parts.Length == 2 || search)
            {
                if (parts.Length != 2 || !search && route is not ["mods", _, "files"]) throw Invalid();
                Dictionary<string, string> args = new(StringComparer.Ordinal);
                foreach (string pair in parts[1].Split('&'))
                {
                    var kv = pair.Split('=', 2);
                    if (kv.Length != 2 || !args.TryAdd(kv[0], kv[1]) ||
                        kv[0] is not ("gameVersion" or "modLoaderType" or "index" or "pageSize") &&
                        !(search && kv[0] is "gameId" or "classId" or "searchFilter" or "sortField" or "sortOrder" or "categoryId" or "slug"))
                        throw Invalid();
                }
                if (search && args.GetValueOrDefault("gameId") != "432") throw Invalid();
                if (args.TryGetValue("pageSize", out var raw) && (!Identifier(raw) || int.Parse(raw, CultureInfo.InvariantCulture) > 50)) throw Invalid();
            }
        }
        var target = new Uri(Root + path);
        using var request = new HttpRequestMessage(body is null ? HttpMethod.Get : HttpMethod.Post, target)
        { Version = System.Net.HttpVersion.Version20, VersionPolicy = HttpVersionPolicy.RequestVersionOrLower };
        request.Headers.UserAgent.ParseAdd(Agent);
        request.Headers.AcceptEncoding.Add(new StringWithQualityHeaderValue("gzip"));
        request.Headers.CacheControl = new CacheControlHeaderValue { NoStore = true };
        if (body is not null) request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(30));
        using var idle = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token);
        idle.CancelAfter(IdleTimeout);
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, idle.Token).ConfigureAwait(false);
        if (response.RequestMessage?.RequestUri is { } actual && actual != target) throw Invalid();
        if (resourceGet && body is null && ResourceCatalogGateway.CanRetryGateway(response))
            throw new GatewayFailure(response.StatusCode);
        response.EnsureSuccessStatusCode();
        var headers = response.Content.Headers;
        var encodings = headers.ContentEncoding;
        if (headers.ContentLength > ResourceCatalogGateway.DocumentLimit || encodings.Count > 1) throw Invalid();
        var encoding = encodings.FirstOrDefault() ?? "identity";
        bool gzip = encoding.Equals("gzip", StringComparison.OrdinalIgnoreCase);
        if (!gzip && !encoding.Equals("identity", StringComparison.OrdinalIgnoreCase)) throw Invalid();
        idle.CancelAfter(IdleTimeout);
        await using var input = await response.Content.ReadAsStreamAsync(idle.Token).ConfigureAwait(false);
        using var wire = new MetadataBody(input, idle);
        if (!gzip) return await ResourceCatalogGateway.ReadBoundedAsync(wire, idle.Token).ConfigureAwait(false);
        await using var decoded = new GZipStream(wire, CompressionMode.Decompress, leaveOpen: true);
        return await ResourceCatalogGateway.ReadBoundedAsync(decoded, idle.Token, wire.CheckTrailer).ConfigureAwait(false);
    }

    // The owner disposes the HTTP stream. Enforce the wire budget even without a
    // Content-Length and reset inactivity only on actual network progress.
    private sealed class MetadataBody(Stream input, CancellationTokenSource idle) : Stream
    {
        private int _remaining = ResourceCatalogGateway.DocumentLimit;
        private readonly byte[] _trailer = new byte[8];

        // GZipStream can report EOF for a truncated response whose JSON is complete.
        // Require the single member's CRC32 and ISIZE before parsing any of its fields.
        public void CheckTrailer(ReadOnlyMemory<byte> document)
        {
            if (ResourceCatalogGateway.DocumentLimit - _remaining < 18 ||
                BinaryPrimitives.ReadUInt32LittleEndian(_trailer.AsSpan(4)) != document.Length ||
                BinaryPrimitives.ReadUInt32LittleEndian(_trailer) != ArchiveCrc32.Append(0, document.Span)) throw Invalid();
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
        {
            int read = await input.ReadAsync(buffer[..Math.Min(buffer.Length, _remaining + 1)], token).ConfigureAwait(false);
            if (read > _remaining) throw Invalid();
            _remaining -= read;
            if (read > 0)
            {
                int keep = Math.Min(read, _trailer.Length);
                _trailer.AsSpan(keep).CopyTo(_trailer);
                buffer.Span.Slice(read - keep, keep).CopyTo(_trailer.AsSpan(_trailer.Length - keep));
                idle.CancelAfter(IdleTimeout);
            }
            return read;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken token) =>
            ReadAsync(buffer.AsMemory(offset, count), token).AsTask();
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    internal static bool TryDownload(JsonElement file, out Uri uri)
    {
        uri = null!;
        if (file.ValueKind != JsonValueKind.Object || !file.TryGetProperty("id", out var raw) ||
            raw.ValueKind != JsonValueKind.Number || !raw.TryGetInt32(out int id) || id <= 0 ||
            !file.TryGetProperty("isAvailable", out var available) || available.ValueKind != JsonValueKind.True ||
            file.TryGetProperty("allowModDistribution", out var distribution) && distribution.ValueKind != JsonValueKind.True ||
            !file.TryGetProperty("fileName", out var name) || name.ValueKind != JsonValueKind.String ||
            !file.TryGetProperty("downloadUrl", out var url) || url.ValueKind != JsonValueKind.String ||
            !file.TryGetProperty("hashes", out var hashes) || !HasSingleDigest(hashes) ||
            !ResourceCatalogGateway.IsApprovedFile(url.GetString()!, name.GetString()!)) return false;
        var upstream = new Uri(url.GetString()!);
        if (upstream.IdnHost is not ("edge.forgecdn.net" or "mediafilez.forgecdn.net")) return false;
        string[] segments = upstream.AbsolutePath.Split('/');
        if (!int.TryParse(segments[2], NumberStyles.None, CultureInfo.InvariantCulture, out int prefix) ||
            !int.TryParse(segments[3], NumberStyles.None, CultureInfo.InvariantCulture, out int suffix) ||
            segments[3].Length > 3 || prefix != id / 1000 || suffix != id % 1000) return false;
        uri = upstream.IdnHost == "edge.forgecdn.net" ? new Uri("https://" + Host + upstream.AbsolutePath) : upstream;
        return true;
    }

    private static bool HasSingleDigest(JsonElement hashes)
    {
        if (hashes.ValueKind != JsonValueKind.Array || hashes.GetArrayLength() is 0 or > 12) return false;
        bool found = false;
        foreach (var hash in hashes.EnumerateArray())
        {
            if (hash.ValueKind != JsonValueKind.Object || !hash.TryGetProperty("algo", out var algorithm) ||
                algorithm.ValueKind != JsonValueKind.Number || !algorithm.TryGetInt32(out int code)) return false;
            if (code != 1) continue;
            // Reject a malformed or ambiguous SHA-1 even when another entry looks usable.
            if (found || !IsSha1(hash)) return false;
            found = true;
        }
        return found;
    }

    internal static bool IsSha1(JsonElement hash) => hash.ValueKind == JsonValueKind.Object &&
        hash.TryGetProperty("algo", out var algorithm) && algorithm.ValueKind == JsonValueKind.Number &&
        algorithm.TryGetInt32(out int code) && code == 1 && hash.TryGetProperty("value", out var value) &&
        value.ValueKind == JsonValueKind.String && value.GetString() is { Length: 40 } text && text.All(char.IsAsciiHexDigit);

    internal static bool IsMirrorFile(Uri uri) => uri.IsAbsoluteUri && (uri.IdnHost is Host or "mcim-files.pysio.online")
        && uri.AbsolutePath.StartsWith("/files/", StringComparison.Ordinal);

    internal static bool IsDownload(Uri uri, string expectedName)
    {
        if (!uri.IsAbsoluteUri || uri.Scheme != Uri.UriSchemeHttps || !uri.IsDefaultPort || uri.UserInfo.Length != 0 ||
            uri.Fragment.Length != 0 || uri.Query.Length != 0 || uri.AbsoluteUri != uri.OriginalString) return false;
        if (!IsMirrorFile(uri)) return uri.IdnHost is "edge.forgecdn.net" or "mediafilez.forgecdn.net" &&
            ResourceCatalogGateway.IsApprovedFile(uri.AbsoluteUri, expectedName);
        return ResourceCatalogGateway.IsApprovedFile("https://edge.forgecdn.net" + uri.AbsolutePath, expectedName);
    }

    private static InvalidDataException Invalid() => new("MCIM 请求或响应无效。");
}

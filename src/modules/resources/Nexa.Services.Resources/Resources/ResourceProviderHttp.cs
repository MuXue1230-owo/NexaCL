using System.Text.Json;

namespace Nexa.Services.Resources;

public sealed class ResourceProviderHttp
{
    private readonly HttpClient http;
    // Keep the previous constructor ABI. Provider credentials are never accepted or retained.
    public ResourceProviderHttp(HttpClient http, string? curseForgeKey = null) => this.http = http;
    public RegionalPolicy CountryPolicy { get; init; } = RegionalPolicy.Current;
    public Func<string>? SourcePriority { get; init; }
    internal Func<bool> MirrorEnabled { get; init; } = () => true;
    internal Func<ResourceProvider, bool> ProviderEnabled { get; init; } = _ => true;
    internal TimeSpan RequestTimeout { get; init; } = TimeSpan.FromSeconds(30);
    internal string CachePolicyIdentity => ResourceOnlineInformationCache.Identity(CountryPolicy.CountryCode,
        SourcePriority?.Invoke() ?? "follow-request", "modrinth-only-v2",
        Mirror, "https://api.modrinth.com/v2/");
    private ResourceSourceResolution? _lastResolution;
    public ResourceSourceResolution? LastResolution => Volatile.Read(ref _lastResolution);
    internal const string Mirror = "https://mod.mcimirror.top";
    public Task<JsonDocument> ReadAsync(ResourceProvider provider, string path, bool mirrorFirst, CancellationToken token) => SendAsync(provider, path, mirrorFirst, null, token);
    public Task<JsonDocument> PostAsync(ResourceProvider provider, string path, bool mirrorFirst, string json, CancellationToken token) => SendAsync(provider, path, mirrorFirst, json, token);
    private async Task<JsonDocument> SendAsync(ResourceProvider provider, string path, bool mirrorFirst, string? json, CancellationToken token)
    {
        if (!Enum.IsDefined(provider)) throw new ArgumentException("资源站无效。", nameof(provider));
        token.ThrowIfCancellationRequested();
        string priority = SourcePriority?.Invoke() ?? "follow-request";
        bool requestedMirrorFirst = mirrorFirst;
        mirrorFirst = ResourceSourcePriority.Apply(priority, mirrorFirst);
        if (provider != ResourceProvider.Modrinth || !ProviderEnabled(provider)) throw new IOException(ResourceCatalogGateway.Unavailable);
        const string official = "https://api.modrinth.com/v2/";
        const string mirror = Mirror + "/modrinth/v2/";
        bool canMirror = CountryPolicy.IsMainlandChina && MirrorEnabled() && path != "version_files";
        if (!canMirror) mirrorFirst = false;
        string[] candidates = !canMirror ? [official] : mirrorFirst ? [mirror, official] : [official, mirror];
        var resolution = new ResourceSourceResolution(provider, DateTimeOffset.UtcNow, priority, requestedMirrorFirst, mirrorFirst,
            Array.AsReadOnly(candidates.Select(candidate => new Uri(candidate).IdnHost).ToArray()), null);
        Volatile.Write(ref _lastResolution, resolution);
        Exception? last = null;
        // Allow one final retry on a transient gateway failure.
        string? retry = null;
        for (int index = 0; index < candidates.Length || index == candidates.Length && retry is not null; index++)
        {
            if (index == candidates.Length) await Task.Delay(TimeSpan.FromMilliseconds(450), token).ConfigureAwait(false);
            string root = index < candidates.Length ? candidates[index] : retry!;
            if (!ProviderEnabled(provider)) throw new IOException(ResourceCatalogGateway.Unavailable);
            if (root == mirror && !MirrorEnabled()) continue;
            try
            {
                JsonDocument document = await GetAsync(root + path, token, json).ConfigureAwait(false);
                Volatile.Write(ref _lastResolution, resolution with { ObservedAt = DateTimeOffset.UtcNow, SelectedHost = new Uri(root).IdnHost });
                return document;
            }
            catch (Exception error) when (error is HttpRequestException or IOException or InvalidDataException or JsonException
                || error is OperationCanceledException && !token.IsCancellationRequested)
            {
                last = error;
                if (error is HttpRequestException
                    {
                        StatusCode: System.Net.HttpStatusCode.BadGateway or System.Net.HttpStatusCode.ServiceUnavailable
                    or System.Net.HttpStatusCode.GatewayTimeout or (System.Net.HttpStatusCode)522 or (System.Net.HttpStatusCode)524
                    })
                    retry ??= root;
            }
        }
        token.ThrowIfCancellationRequested();
        throw new IOException("资源站暂时无法访问。", last);
    }
    internal async Task<JsonDocument> ReadMcimAsync(string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var resolution = new ResourceSourceResolution(ResourceProvider.CurseForge, DateTimeOffset.UtcNow, "mcim-live",
            false, false, Array.AsReadOnly(new[] { McimCatalog.Host }), null);
        Volatile.Write(ref _lastResolution, resolution);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(RequestTimeout);
        int? lastGateway = null;
        try
        {
            for (int attempt = 0; ; attempt++)
            {
                timeout.Token.ThrowIfCancellationRequested();
                if (!ProviderEnabled(ResourceProvider.CurseForge)) throw new IOException(ResourceCatalogGateway.Unavailable);
                try
                {
                    var data = await McimCatalog.ReadResourceAsync(http, CountryPolicy, path, timeout.Token).ConfigureAwait(false);
                    if (timeout.IsCancellationRequested || data.RootElement.ValueKind != JsonValueKind.Object
                        || !data.RootElement.TryGetProperty("data", out var payload) || payload.ValueKind == JsonValueKind.Null)
                    {
                        data.Dispose();
                        timeout.Token.ThrowIfCancellationRequested();
                        throw new InvalidDataException();
                    }
                    Volatile.Write(ref _lastResolution, resolution with { ObservedAt = DateTimeOffset.UtcNow, SelectedHost = McimCatalog.Host });
                    return data;
                }
                catch (McimCatalog.GatewayFailure error) when (attempt < 2)
                {
                    // The response is disposed by McimCatalog before waiting. Never renew the deadline.
                    lastGateway = (int?)error.StatusCode;
                    await Task.Delay(attempt == 0 ? 250 : 500, timeout.Token).ConfigureAwait(false);
                }
                catch (HttpRequestException error)
                {
                    timeout.Token.ThrowIfCancellationRequested();
                    throw McimFailure((int?)error.StatusCode);
                }
                catch (Exception error) when (error is InvalidDataException or JsonException or IOException)
                {
                    timeout.Token.ThrowIfCancellationRequested();
                    throw error is IOException ? McimFailure(null) : new InvalidDataException("MCIM 返回的资源信息无效，请刷新后重试。");
                }
            }
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            string status = lastGateway is { } code ? $"（HTTP {code}）" : "";
            throw new IOException($"读取 MCIM 资源信息超时{status}，请检查网络后重试。");
        }
    }

    private static IOException McimFailure(int? code) => new(code switch
    {
        401 or 403 => $"MCIM 拒绝访问（HTTP {code}），请检查网络或代理设置后重试。",
        404 => "MCIM 未找到该资源（HTTP 404），请刷新项目并重新选择版本。",
        429 => "MCIM 请求过于频繁（HTTP 429），请稍后重试。",
        502 or 503 or 504 or 522 or 524 => $"MCIM 网关暂时不可用（HTTP {code}），请稍后重试。",
        not null => $"读取 MCIM 资源信息失败（HTTP {code}），请稍后重试。",
        _ => "无法连接 MCIM，请检查网络或代理设置后重试。"
    });

    internal async Task<JsonDocument> ReadCatalogAsync(ResourceProvider provider, string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!ProviderEnabled(provider)) throw new IOException(ResourceCatalogGateway.Unavailable);
        const string host = ResourceCatalogGateway.Host;
        var resolution = new ResourceSourceResolution(provider, DateTimeOffset.UtcNow, "worker-v1",
            false, false, Array.AsReadOnly(new[] { host }), null);
        Volatile.Write(ref _lastResolution, resolution);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(RequestTimeout);
        JsonDocument document;
        try { document = await ResourceCatalogGateway.ReadAsync(http, path, timeout.Token).ConfigureAwait(false); }
        catch (ResourceCatalogGateway.TransientGateway)
        {
            await Task.Delay(250, timeout.Token).ConfigureAwait(false);
            if (!ProviderEnabled(provider)) throw new IOException(ResourceCatalogGateway.Unavailable);
            document = await ResourceCatalogGateway.ReadAsync(http, path, timeout.Token).ConfigureAwait(false);
        }
        Volatile.Write(ref _lastResolution, resolution with { ObservedAt = DateTimeOffset.UtcNow, SelectedHost = host });
        return document;
    }

    internal async Task<JsonDocument> GetAsync(string url, CancellationToken token, string? json = null)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token); timeout.CancelAfter(RequestTimeout);
        using var request = new HttpRequestMessage(json is null ? HttpMethod.Get : HttpMethod.Post, url)
        { Version = System.Net.HttpVersion.Version20, VersionPolicy = HttpVersionPolicy.RequestVersionOrLower };
        request.Headers.UserAgent.ParseAdd("NexaCL/2.0 (https://github.com/MuXue1230-owo/NexaCL)");
        if (json is not null) request.Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json");
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
        if (response.RequestMessage?.RequestUri is { } target && target != new Uri(url))
            throw new InvalidDataException("资源请求发生了未授权的重定向。");
        response.EnsureSuccessStatusCode();
        return await ResourceCatalogGateway.ReadBoundedAsync(response, timeout.Token).ConfigureAwait(false);
    }
    internal static string Text(JsonElement item, string key)
    {
        if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty(key, out var value) || value.ValueKind is not (JsonValueKind.String or JsonValueKind.Number)) return "";
        string text = value.ToString(); return text[..Math.Min(text.Length, 2000)];
    }
    internal static long Number(JsonElement item, string key) => long.TryParse(Text(item, key), out long value) ? value : 0;
}

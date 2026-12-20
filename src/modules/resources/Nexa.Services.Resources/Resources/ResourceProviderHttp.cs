using System.Text.Json;

namespace Nexa.Services.Resources;

public sealed class ResourceProviderHttp
{
    private readonly HttpClient http;
    // Keep the previous constructor ABI. Provider credentials are never accepted or retained.
    public ResourceProviderHttp(HttpClient http, string? curseForgeKey = null) => this.http = http;
    public RegionalPolicy CountryPolicy { get; init; } = RegionalPolicy.Current;
    public Func<string>? SourcePriority { get; init; }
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
        if (provider != ResourceProvider.Modrinth) throw new IOException(ResourceCatalogGateway.Unavailable);
        const string official = "https://api.modrinth.com/v2/";
        const string mirror = Mirror + "/modrinth/v2/";
        if (!CountryPolicy.IsMainlandChina) mirrorFirst = false;
        string[] candidates = !CountryPolicy.IsMainlandChina ? [official] : mirrorFirst ? [mirror, official] : [official, mirror];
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
    internal async Task<JsonDocument> ReadCatalogAsync(ResourceProvider provider, string path, CancellationToken token)
    {
        const string host = ResourceCatalogGateway.Host;
        var resolution = new ResourceSourceResolution(provider, DateTimeOffset.UtcNow, "worker-v1",
            false, false, Array.AsReadOnly(new[] { host }), null);
        Volatile.Write(ref _lastResolution, resolution);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(RequestTimeout);
        var document = await ResourceCatalogGateway.ReadAsync(http, path, timeout.Token).ConfigureAwait(false);
        Volatile.Write(ref _lastResolution, resolution with { ObservedAt = DateTimeOffset.UtcNow, SelectedHost = host });
        return document;
    }

    internal async Task<JsonDocument> GetAsync(string url, CancellationToken token, string? json = null)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token); timeout.CancelAfter(RequestTimeout);
        using var request = new HttpRequestMessage(json is null ? HttpMethod.Get : HttpMethod.Post, url);
        request.Headers.UserAgent.ParseAdd("NexaCL/2.0 (https://github.com/MuXue1230-owo/NexaCL)");
        if (json is not null) request.Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json");
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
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

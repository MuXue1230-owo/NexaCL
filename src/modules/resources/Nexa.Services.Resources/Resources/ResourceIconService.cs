using Nexa.Core.Media;
using Nexa.Services.Caching;
using Nexa.Services.Scheduling;

namespace Nexa.Services.Resources;

public sealed class ResourceIconService : IDisposable
{
    private readonly HttpClient _http;
    private readonly ISharedStateCache _cache;
    private readonly bool _ownsCache;
    private static readonly StateCachePolicy IconPolicy = new(TimeSpan.FromDays(1), TimeSpan.FromDays(1), 1_048_576);
    private static readonly StateCachePolicy StandalonePolicy = new(TimeSpan.MaxValue, TimeSpan.MaxValue);
    public IWorkScheduler? WorkScheduler { get; init; }
    public RegionalPolicy CountryPolicy { get; init; } = RegionalPolicy.Current;
    public Func<string>? SourcePriority { get; init; }
    internal Func<ResourceProvider, bool> ProviderEnabled { get; init; } = _ => true;
    internal Func<bool> MirrorEnabled { get; init; } = () => true;
    private readonly SemaphoreSlim _slots = new(4);
    private readonly object _gate = new();
    private bool _disposed;

    public ResourceIconService(HttpClient http) : this(http, null) { }

    public ResourceIconService(HttpClient http, ISharedStateCache? cache) : this(http, 32 * 1_048_576, 256, cache) { }

    internal ResourceIconService(HttpClient http, long byteBudget, int entryBudget) : this(http, byteBudget, entryBudget, null) { }

    internal ResourceIconService(HttpClient http, long byteBudget, int entryBudget, ISharedStateCache? cache)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(byteBudget);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(entryBudget);
        _http = http; _ownsCache = cache is null;
        _cache = cache ?? new SharedStateCache(entryBudget, byteBudget, maximumPending: Math.Max(64, entryBudget));
    }

    private bool Retain(StateCacheKey key, ResourceIconResult result)
    {
        if (result.Image is not { } image) return false;
        if (!_ownsCache) return true;
        lock (_gate)
        {
            if (!_disposed)
                _cache.Store(key, result, StandalonePolicy with { SizeBytes = image.Bytes.Length });
        }
        // Only the private owner uses exact encoded sizes. Application flights keep the cache's
        // guarded publication so invalidation cannot be undone by an older icon download.
        return false;
    }

    public static bool IsAllowed(string url) => url.Length <= 2048 && Uri.TryCreate(url, UriKind.Absolute, out var uri)
        && uri.Scheme == "https" && uri.IsDefaultPort
        && uri.UserInfo.Length == 0 && uri.Fragment.Length == 0 && (uri.Host == "cdn.modrinth.com" && uri.AbsolutePath.StartsWith("/data/", StringComparison.Ordinal) || uri.Host is "media.forgecdn.net" or "mediafilez.forgecdn.net" && uri.Query.Length == 0 && uri.AbsolutePath.StartsWith("/avatars/", StringComparison.Ordinal));

    public async Task<ResourceIconResult> ReadAsync(ResourceIconQuery query, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!IsAllowed(query.Url)) return new(null);
        lock (_gate)
        {
            if (_disposed) return new(null);
        }
        var provider = new Uri(query.Url).Host == "cdn.modrinth.com" ? ResourceProvider.Modrinth : ResourceProvider.CurseForge;
        // Check before joining an existing flight or reading an icon cached before opt-out.
        if (!ProviderEnabled(provider)) return new(null);
        if (provider == ResourceProvider.CurseForge)
        {
            var avatar = await ReadCoreAsync([query.Url], token).ConfigureAwait(false);
            return ProviderEnabled(provider) ? avatar : new(null);
        }
        string priority = MirrorEnabled() ? SourcePriority?.Invoke() ?? "official-only" : "official-only";
        string[] sources = Sources(query.Url, priority);
        StateCacheKey key = new("resources.icon", query.Url,
            ResourceOnlineInformationCache.Identity("static-image-admission-v2", CountryPolicy.CountryCode, priority));
        try
        {
            ResourceIconResult result = await _cache.GetOrCreateAsync(key, IconPolicy,
                ct => ReadCoreAsync(sources, ct), shouldStore: value => Retain(key, value), cancellationToken: token).ConfigureAwait(false);
            if (!ProviderEnabled(provider)) return new(null);
            lock (_gate) return _disposed ? new(null) : result;
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { return new(null); }
        catch (ObjectDisposedException) { return new(null); }
    }

    private string[] Sources(string url, string priority)
    {
        if (!CountryPolicy.IsMainlandChina || priority == "official-only") return [url];
        string mirror = ResourceProviderHttp.Mirror + new Uri(url).PathAndQuery;
        return ResourceSourcePriority.Apply(priority, true) ? [mirror, url] : [url, mirror];
    }

    private bool AllowedRedirect(string url, bool mirror) => IsAllowed(url)
        || mirror && CountryPolicy.IsMainlandChina && MirrorEnabled() && url.Length <= 2048 && Uri.TryCreate(url, UriKind.Absolute, out var uri)
            && uri.Scheme == "https" && uri.IsDefaultPort && uri.UserInfo.Length == 0 && uri.Fragment.Length == 0
            && uri.Host is "mod.mcimirror.top" or "mcim-files.pysio.online"
            && uri.AbsolutePath.StartsWith("/data/", StringComparison.Ordinal);

    private async Task<byte[]?> ReadBytesAsync(string url, CancellationToken token)
    {
        string host = new Uri(url).Host;
        bool live = host.EndsWith(".forgecdn.net", StringComparison.Ordinal);
        bool mirror = host is "mod.mcimirror.top" or "mcim-files.pysio.online";
        string current = url;
        for (int redirect = 0; redirect < 5; redirect++)
        {
            if (!ProviderEnabled(live ? ResourceProvider.CurseForge : ResourceProvider.Modrinth) ||
                !AllowedRedirect(current, mirror) || live != new Uri(current).Host.EndsWith(".forgecdn.net", StringComparison.Ordinal)) return null;
            using var request = new HttpRequestMessage(HttpMethod.Get, current)
            { Version = System.Net.HttpVersion.Version20, VersionPolicy = HttpVersionPolicy.RequestVersionOrLower };
            if (live) request.Headers.CacheControl = new() { NoStore = true };
            request.Headers.UserAgent.ParseAdd("NexaCL/2.0 (https://github.com/MuXue1230-owo/NexaCL)");
            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            if ((int)response.StatusCode is >= 300 and < 400 && response.Headers.Location is { } location)
            {
                if (!Uri.TryCreate(new Uri(current), location, out var next) || !AllowedRedirect(next.AbsoluteUri, mirror)) return null;
                current = next.AbsoluteUri;
                continue;
            }
            if (response.RequestMessage?.RequestUri is { } final &&
                (!AllowedRedirect(final.AbsoluteUri, mirror) || live != final.Host.EndsWith(".forgecdn.net", StringComparison.Ordinal))) return null;
            if (!response.IsSuccessStatusCode || response.Content.Headers.ContentLength > 1_048_576) return null;
            await using var input = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            using var output = new MemoryStream();
            byte[] buffer = new byte[16384];
            while (true)
            {
                int read = await input.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, 1_048_577 - output.Length)), token).ConfigureAwait(false);
                if (read == 0) return output.ToArray();
                if (output.Length + read > 1_048_576) return null;
                output.Write(buffer, 0, read);
            }
        }
        return null;
    }

    private async ValueTask<ResourceIconResult> ReadCoreAsync(IReadOnlyList<string> sources, CancellationToken token)
    {
        IDisposable? admission = null;
        bool entered = false;
        try
        {
            await _slots.WaitAsync(token).ConfigureAwait(false); entered = true;
            token.ThrowIfCancellationRequested();
            lock (_gate)
            {
                if (_ownsCache && _disposed) return new(null);
            }
            // All icon work is optional. Bound the entire encoded/decode pipeline locally,
            // before taking shared HTTP admission, so quiet CPU waits cannot retain HTTP slots.
            foreach (string source in sources)
            {
                try
                {
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                    timeout.CancelAfter(TimeSpan.FromSeconds(15));
                    admission = WorkScheduler is null ? null
                        : await WorkScheduler.AcquireAsync(WorkPriority.Background, WorkResource.Http, timeout.Token).ConfigureAwait(false);
                    byte[]? bytes = await ReadBytesAsync(source, timeout.Token).ConfigureAwait(false);
                    admission?.Dispose(); admission = null;
                    if (bytes is null) continue;
                    using IDisposable? decode = WorkScheduler is null ? null
                        : await WorkScheduler.AcquireAsync(WorkPriority.Background, WorkResource.Cpu, timeout.Token).ConfigureAwait(false);
                    var image = PngImage.TryCreateResourceIcon(bytes);
                    token.ThrowIfCancellationRequested();
                    if (image is not null) return new(image);
                }
                catch (OperationCanceledException) when (!token.IsCancellationRequested) { }
                catch (Exception error) when (error is HttpRequestException or IOException or InvalidDataException) { }
                finally { admission?.Dispose(); admission = null; }
            }
            return new(null);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { return new(null); }
        catch (Exception error) when (error is HttpRequestException or IOException or InvalidDataException) { return new(null); }
        finally { admission?.Dispose(); if (entered) _slots.Release(); }
    }
    // The runtime cancels outstanding queries before disposal. Do not dispose a semaphore
    // while canceled HTTP operations are still unwinding and releasing their slots.
    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
        }
        if (_ownsCache) ((IDisposable)_cache).Dispose();
    }
}

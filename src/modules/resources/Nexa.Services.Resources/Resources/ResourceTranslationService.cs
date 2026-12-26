namespace Nexa.Services.Resources;

[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001", Justification = "Semaphore has no wait handle; it remains alive until in-flight translation owners release it.")]
[System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "CA2213", Justification = "SemaphoreSlim never creates a wait handle here and must remain valid until outstanding translation owners release it.")]
public sealed class ResourceTranslationService(ResourceProviderHttp http, ResourceOnlineInformationCache? information = null) : IDisposable
{
    public ResourceTranslationService(ResourceProviderHttp http) : this(http, null) { }
    internal WorkerResourceCatalog? Worker { get; init; }
    private readonly SemaphoreSlim _slots = new(3);
    private readonly ResourceOnlineInformationCache _information = information ?? new();
    public void Dispose() { if (information is null) _information.Dispose(); }
    public Task<ResourceTranslation> ReadAsync(ResourceTranslationQuery query, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        // A translation retained in a mainland cache is not regional authorization.
        if (query.Source.Provider != ResourceProvider.Modrinth || !http.CountryPolicy.IsMainlandChina) return Task.FromResult(new ResourceTranslation(null));
        if (query.Original.Length is 0 or > 2000 || query.Source.ProjectId.Length is 0 or > 64 || !query.Source.ProjectId.All(char.IsAsciiLetterOrDigit)) return Task.FromResult(new ResourceTranslation(null));
        if (!http.ProviderEnabled(query.Source.Provider)) return Task.FromResult(new ResourceTranslation(null));
        // Production pages already include translations. This route serves explicit SDK lookups only.
        if (Worker is not null) return ReadCoreAsync(query, token);
        string identity = ResourceOnlineInformationCache.Identity(http.CachePolicyIdentity, "unified-v1", query.Source.Provider.ToString(), query.Source.ProjectId, query.Original);
        return _information.ReadAsync("translation", identity, TimeSpan.FromHours(3), TimeSpan.FromHours(3),
            4096, ResourceMetadataJsonContext.Default.ResourceMetadataEnvelopeResourceTranslation,
            ct => ReadCoreAsync(query, ct), value => !string.IsNullOrWhiteSpace(value.Description), value => value,
            value => value with { Notice = ResourceOnlineInformationCache.StaleNotice }, token: token);
    }
    private async Task<ResourceTranslation> ReadCoreAsync(ResourceTranslationQuery query, CancellationToken token)
    {
        await _slots.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var catalog = Worker ?? new WorkerResourceCatalog(http, () => "zh-Hans");
            return await catalog.TranslateAsync(query, token).ConfigureAwait(false);
        }
        catch (Exception e) when (!token.IsCancellationRequested && ResourceOnlineInformationCache.Recoverable(e)) { return new(null); }
        finally { _slots.Release(); }
    }
}

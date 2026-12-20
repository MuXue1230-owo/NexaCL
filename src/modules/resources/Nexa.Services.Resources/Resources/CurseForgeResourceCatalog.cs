namespace Nexa.Services.Resources;

/// <summary>Compatibility entry point for callers that select CurseForge explicitly.</summary>
public sealed class CurseForgeResourceCatalog(ResourceProviderHttp transport) : IResourceCatalogSource, IResourceFileSource, IResourceChangelogSource
{
    private readonly WorkerResourceCatalog _worker = new(transport, () => "en");
    private WorkerResourceCatalog Live(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return WorkerResourceCatalog.Enabled ? _worker : throw new IOException(ResourceCatalogGateway.Unavailable);
    }

    public Task<ResourceSearchResult> SearchAsync(ResourceSearchQuery query, CancellationToken token)
        => Live(token).SearchAsync(query with { Provider = ResourceProvider.CurseForge }, token);

    public Task<ResourceDetail> DetailAsync(ResourceDetailQuery query, CancellationToken token)
        => Live(token).DetailAsync(query with { Sources = [new(ResourceProvider.CurseForge, query.ProjectId)] }, token);

    public Task<ResourceVersion?> ReadVersionAsync(ResourceDownloadCommand command, CancellationToken token)
        => command.Provider == ResourceProvider.CurseForge ? Live(token).ReadVersionAsync(command, token) : throw new ArgumentException("资源来源无效。");

    public Task<ResourceChangelog> ReadChangelogAsync(ResourceChangelogQuery query, CancellationToken token)
        => query.Source.Provider == ResourceProvider.CurseForge ? Live(token).ReadChangelogAsync(query, token) : throw new ArgumentException("资源来源无效。");
}

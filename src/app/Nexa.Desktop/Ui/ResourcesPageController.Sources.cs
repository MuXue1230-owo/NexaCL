using Nexa.Services.Resources;
using Nexa.Xsr;
using Nexa.Xsr.Runtime;

namespace Nexa.Desktop.Ui;

internal sealed partial class ResourcesPageController
{
    private Func<(bool Modrinth, bool CurseForge)>? _catalogSources;
    private readonly HashSet<ResourceProvider> _endedProviders = [];
    private ProviderReads? _providerReads;

    internal void ConfigureCatalogSources(Func<(bool Modrinth, bool CurseForge)> sources) => _catalogSources = sources;

    private static string SourceCaption(IReadOnlyList<ResourceProject>? projects)
    {
        if (projects is null) return "NexaUnifiedSource";
        bool mr = false, cf = false;
        foreach (var project in projects)
        {
            foreach (var source in project.Sources)
            {
                mr |= source.Provider == ResourceProvider.Modrinth;
                cf |= source.Provider == ResourceProvider.CurseForge;
            }
            if (mr && cf) return "NexaUnifiedSource + MCIM";
        }
        return cf ? "MCIM" : "NexaUnifiedSource";
    }

    private Task<XsrResult<ResourceSearchResult>> StartCatalogPage(XsrQueryId route, ResourceSearchQuery query, CancellationToken token)
    {
        Task<XsrResult<ResourceSearchResult>> Read(ResourceProvider? provider) =>
            _queries.QueryAsync<ResourceSearchQuery, ResourceSearchResult>(route, query with { Provider = provider },
                cancellationToken: token).AsTask();

        if (_catalogSources is null || query.Provider is not null) return Read(query.Provider);
        var (mr, cf) = _catalogSources();
        mr &= !_endedProviders.Contains(ResourceProvider.Modrinth);
        cf &= !_endedProviders.Contains(ResourceProvider.CurseForge);
        if (!mr || !cf) return Read(mr ? ResourceProvider.Modrinth : cf ? ResourceProvider.CurseForge : null);

        var reads = new ProviderReads(query, Read(ResourceProvider.Modrinth), Read(ResourceProvider.CurseForge));
        _providerReads = reads;
        if (query.Page == 0) Wake(reads.First, token);
        return reads.JoinAsync(token);
    }

    private sealed class ProviderReads(ResourceSearchQuery request,
        Task<XsrResult<ResourceSearchResult>> modrinth, Task<XsrResult<ResourceSearchResult>> curseForge)
    {
        internal Task First { get; } = Task.WhenAny(modrinth, curseForge);

        private ResourceSearchResult? Valid(Task<XsrResult<ResourceSearchResult>> task, ResourceProvider provider)
        {
            if (!task.IsCompletedSuccessfully || !task.Result.IsSuccess || task.Result.Value is not { } result ||
                result.Page != request.Page || result.Projects.Any(p => p.Kind != request.Kind ||
                    p.Sources is not [var source] || source.Provider != provider || source.ProjectId != p.Id)) return null;
            return result;
        }

        internal ResourceSearchResult? Preview()
        {
            var first = Valid(modrinth, ResourceProvider.Modrinth) ?? Valid(curseForge, ResourceProvider.CurseForge);
            return first is { Projects.Count: > 0 } ? first : null;
        }

        internal void RecordEnds(HashSet<ResourceProvider> ended)
        {
            void Check(Task<XsrResult<ResourceSearchResult>> read, ResourceProvider provider)
            {
                if (Valid(read, provider) is { } page && !(page.HasMore ??
                    ((long)page.Page + 1) * ResourceCatalogContract.PageSize < page.Total)) ended.Add(provider);
            }
            Check(modrinth, ResourceProvider.Modrinth);
            Check(curseForge, ResourceProvider.CurseForge);
        }

        internal async Task<XsrResult<ResourceSearchResult>> JoinAsync(CancellationToken token)
        {
            try { await Task.WhenAll(modrinth, curseForge).ConfigureAwait(false); }
            catch (Exception error) when (error is IOException or HttpRequestException or InvalidOperationException or OperationCanceledException)
            { /* A failed source does not discard its peer. */ }
            token.ThrowIfCancellationRequested();
            var mr = Valid(modrinth, ResourceProvider.Modrinth);
            var cf = Valid(curseForge, ResourceProvider.CurseForge);
            if (mr is null && cf is null)
            {
                if (modrinth.IsCompletedSuccessfully && !modrinth.Result.IsSuccess) return modrinth.Result;
                if (curseForge.IsCompletedSuccessfully && !curseForge.Result.IsSuccess) return curseForge.Result;
                return XsrResult.Failure<ResourceSearchResult>(XsrRuntimeErrors.RouteNotFound());
            }
            if (mr is null || cf is null)
                return XsrResult.Success(ResourceCatalogProjection.Partial(mr, cf));
            if (mr.Projects.Count > 0 && cf.Projects.Count > 0 && request.Kind == ResourceKind.Mod)
                await Task.Run(ResourceCatalogProjection.Prepare, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            return XsrResult.Success(ResourceCatalogProjection.Page(mr, cf, request.Order, collapse: false));
        }
    }
}

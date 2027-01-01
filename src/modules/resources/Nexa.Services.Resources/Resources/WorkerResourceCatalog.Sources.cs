namespace Nexa.Services.Resources;

internal sealed partial class WorkerResourceCatalog
{
    // Remember only the availability of the endpoint. No provider payload or per-user
    // request data survives this operation. Re-probe after five minutes, even when disabled.
    private CurseForgeResourceCatalog? Direct { get; init; }
    private long _disabledUntil;
    private bool DirectMode => Direct is not null && (!ResourceCatalogGateway.Enabled || Volatile.Read(ref _disabledUntil) > Environment.TickCount64);
    private void Disabled() => Volatile.Write(ref _disabledUntil, Environment.TickCount64 + 300_000);
    private static bool IsUnavailable(Exception error, CancellationToken token) =>
        !token.IsCancellationRequested && error is HttpRequestException or IOException or InvalidDataException or
            System.Text.Json.JsonException or KeyNotFoundException or InvalidOperationException or OperationCanceledException;

    private static async Task<T?> Partial<T>(Func<Task<T>> call, CancellationToken token) where T : class
    {
        try { return await call().ConfigureAwait(false); }
        catch (Exception e) when (IsUnavailable(e, token)) { return null; }
    }

    public async Task<ResourceSearchResult> SearchAsync(ResourceSearchQuery query, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (query.Provider is { } only && !Enum.IsDefined(only)) throw new ArgumentException("资源来源无效。");
        if (Direct is null) return await WorkerSearch(query, token).ConfigureAwait(false);
        bool mr = query.Provider != ResourceProvider.CurseForge && http.ProviderEnabled(ResourceProvider.Modrinth);
        bool cf = query.Provider != ResourceProvider.Modrinth && http.ProviderEnabled(ResourceProvider.CurseForge);
        if (!mr && !cf) throw new IOException(ResourceCatalogGateway.Unavailable);
        if (!cf) return await WorkerSearch(query with { Provider = ResourceProvider.Modrinth }, token).ConfigureAwait(false);
        ResourceSearchResult? first = null;
        if (!DirectMode)
        {
            try
            {
                first = await WorkerSearch(query, token).ConfigureAwait(false);
                if (!DirectMode || !mr || first.Projects.Any(p => p.Sources.Any(s => s.Provider == ResourceProvider.CurseForge)))
                    return first;
            }
            catch (CatalogSourceDisabledException) { Disabled(); }
            catch (Exception e) when (mr && IsUnavailable(e, token) && e.InnerException is not HttpRequestException { StatusCode: System.Net.HttpStatusCode.TooManyRequests })
            {
                // An unavailable catalog must not hide healthy results from the other source.
                var standalone = await Partial(() => Direct.SearchAsync(query, token), token).ConfigureAwait(false);
                if (standalone is null) throw;
                return standalone with { Notice = "Modrinth 暂时不可用" };
            }
        }
        if (!mr) return await Direct.SearchAsync(query, token).ConfigureAwait(false);
        var remote = Partial(() => Direct.SearchAsync(query, token), token);
        first ??= await Partial(() => WorkerSearch(query with { Provider = ResourceProvider.Modrinth }, token), token).ConfigureAwait(false);
        var second = await remote.ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        if (first is null && second is null) throw new IOException("暂时无法连接资源站。");
        if (first is null || second is null) return ResourceCatalogProjection.Partial(first, second);
        return ResourceCatalogProjection.Page(first, second, query.Order, collapse: true);
    }

    public async Task<ResourceDetail> DetailAsync(ResourceDetailQuery query, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var refs = query.Sources.Distinct().ToArray();
        if (Direct is null || !refs.Any(r => r.Provider == ResourceProvider.CurseForge))
            return await WorkerDetail(query, token).ConfigureAwait(false);
        if (refs.Length > 2 || refs.DistinctBy(r => r.Provider).Count() != refs.Length || refs.Any(s => !Valid(s.Provider, s.ProjectId))
            || !refs.Any(r => r.ProjectId == query.ProjectId)) throw Invalid();
        var mr = refs.FirstOrDefault(r => r.Provider == ResourceProvider.Modrinth);
        var cf = refs.Single(r => r.Provider == ResourceProvider.CurseForge);
        if (!http.ProviderEnabled(ResourceProvider.CurseForge))
        {
            if (mr is null) throw new IOException(ResourceCatalogGateway.Unavailable);
            return await WorkerDetail(query with { ProjectId = mr.ProjectId, Sources = [mr] }, token).ConfigureAwait(false);
        }
        if (!http.ProviderEnabled(ResourceProvider.Modrinth)) mr = null;
        var directQuery = query with { ProjectId = cf.ProjectId, Sources = [cf] };
        ResourceDetail? first = null;
        if (!DirectMode)
        {
            try
            {
                first = await WorkerDetail(mr is null ? directQuery : query, token).ConfigureAwait(false);
                if (!DirectMode || first.Project.Sources.Contains(cf)) return first;
            }
            catch (CatalogSourceDisabledException) { Disabled(); }
        }
        if (mr is null) return await Direct.DetailAsync(directQuery, token).ConfigureAwait(false);
        var other = Partial(() => Direct.DetailAsync(directQuery, token), token);
        first ??= await Partial(() => WorkerDetail(query with { ProjectId = mr.ProjectId, Sources = [mr] }, token), token).ConfigureAwait(false);
        var second = await other.ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        if (first is null && second is null) throw new IOException("暂时无法加载资源详情。");
        if (first is null) return second! with { Notice = "Modrinth 暂时不可用" };
        if (second is null) return first with { Notice = "CurseForge 暂时不可用" };
        if (first.Project.Id != mr.ProjectId || second.Project.Id != cf.ProjectId) throw Invalid();
        // Neither a historical favorite nor the input pair establishes identity.
        // Unrelated results must never provide each other's file candidates.
        if (!ResourceCatalogProjection.Matches(first.Project, second.Project))
            return query.ProjectId == mr.ProjectId ? first : second;
        return new(ResourceCatalogProjection.Combine(first.Project, second.Project), first.License,
            first.Versions.Concat(second.Versions).OrderByDescending(v => v.Published, StringComparer.Ordinal).ToArray())
        {
            Notice = first.Notice ?? second.Notice,
            IsStale = first.IsStale || second.IsStale
        };
    }
}

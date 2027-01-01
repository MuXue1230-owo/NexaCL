using System.Net;
using Nexa.Services.Resources;

namespace Nexa.Services.Tests;

internal static partial class Program
{
    private sealed class PairedResourceHttp : HttpMessageHandler
    {
        private readonly TaskCompletionSource _worker = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _mirror = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal int WorkerReads, MirrorReads;
        internal bool Changed;
        internal bool Unavailable;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var uri = request.RequestUri!;
            AssertFalse(request.Headers.Contains("x-api-key") || request.Headers.Authorization is not null);
            if (uri.Host == "api.pcln.top")
            {
                Interlocked.Increment(ref WorkerReads);
                _worker.TrySetResult();
                await _mirror.Task.WaitAsync(token);
                var card = WorkerCard.Replace("project-a", "iris", StringComparison.Ordinal);
                if (uri.AbsolutePath.EndsWith("/detail", StringComparison.Ordinal))
                {
                    AssertFalse(uri.Query.Contains("curseforge", StringComparison.Ordinal));
                    return WorkerReply("detail", "\"project\":" + card + ",\"license\":\"MIT\",\"versions\":[]");
                }
                AssertTrue(uri.Query.Contains("source=modrinth", StringComparison.Ordinal));
                return WorkerReply("search", "\"page\":0,\"projects\":[" + card + "],\"hasMore\":false,\"total\":1");
            }
            AssertEqual("mod.mcimirror.top", uri.Host);
            Interlocked.Increment(ref MirrorReads);
            _mirror.TrySetResult();
            await _worker.Task.WaitAsync(token);
            if (Unavailable) return new(HttpStatusCode.Forbidden);
            string slug = Changed ? "unknown-slug" : "irisshaders";
            string mirrored = $$$"""{"id":455508,"gameId":432,"classId":6,"isAvailable":true,"allowModDistribution":true,"slug":"{{{slug}}}","name":"Other title","downloadCount":26}""";
            string body = uri.AbsolutePath switch
            {
                "/curseforge/v1/mods/search" => $$$"""{"data":[{"id":730,"gameId":432,"classId":6,"isAvailable":true,"slug":"unrelated","name":"Project A","downloadCount":48},{{{mirrored}}}],"pagination":{"index":0,"resultCount":2,"totalCount":2}}""",
                "/curseforge/v1/mods/455508" => "{\"data\":" + mirrored + "}",
                "/curseforge/v1/mods/455508/files" => """{"data":[],"pagination":{"index":0,"resultCount":0,"totalCount":0}}""",
                _ => throw new InvalidOperationException("Unexpected catalog operation.")
            };
            return new(HttpStatusCode.OK) { Content = McimGzip(body) };
        }
    }

    private static async Task CombinedLiveCatalogAsync()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(6));
        using var handler = new PairedResourceHttp();
        using var client = new HttpClient(handler);
        using var cache = new ResourceOnlineInformationCache();
        var source = WorkerResourceCatalog.Compose(client, new(client), cache, () => "zh-Hans");
        var query = new ResourceSearchQuery(Order: ResourceOrder.Downloads);
        var result = await source.SearchAsync(query, deadline.Token);
        AssertEqual(1, handler.WorkerReads);
        AssertEqual(1, handler.MirrorReads);
        AssertEqual(2, result.Total);
        AssertEqual(2, result.Projects.Count);
        var linked = result.Projects[0];
        AssertEqual("ABC123", linked.Id);
        AssertEqual(50L, linked.Downloads);
        AssertEqual(2, linked.Sources.Count);
        AssertEqual("730", result.Projects[1].Id);
        var details = new ResourceDetailQuery(linked.Id) { Sources = linked.Sources };
        var detail = await source.DetailAsync(details, deadline.Token);
        AssertEqual(50L, detail.Project.Downloads);
        AssertEqual(2, detail.Project.Sources.Count);
        handler.Changed = true;
        var unverified = await source.DetailAsync(details, deadline.Token);
        AssertEqual(1, unverified.Project.Sources.Count);
        AssertEqual(24L, unverified.Project.Downloads);
        var independent = await source.SearchAsync(query, deadline.Token);
        AssertEqual(3, independent.Projects.Count);
        var mr = independent.Projects.Single(p => p.Id == "ABC123") with { Downloads = long.MaxValue - 4 };
        var cf = independent.Projects.Single(p => p.Id == "455508") with { Slug = "irisshaders" };
        var rows = ResourceCatalogProjection.Projects([cf, mr, cf, mr], ResourceOrder.Downloads);
        AssertEqual(long.MaxValue, rows.Single().Downloads);
        AssertEqual(2, ResourceCatalogProjection.Projects([mr, cf with { Kind = ResourceKind.Shader }], ResourceOrder.Downloads).Length);
        AssertEqual(3, ResourceCatalogProjection.Projects([mr, cf, cf with
        { Id = "999", Sources = [new(ResourceProvider.CurseForge, "999")] }], ResourceOrder.Downloads).Length);
        handler.Unavailable = true;
        var partial = await source.SearchAsync(query, deadline.Token);
        AssertEqual(24L, partial.Projects.Single().Downloads);
        AssertTrue(!string.IsNullOrEmpty(partial.Notice));
    }
}

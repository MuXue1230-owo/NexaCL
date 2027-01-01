using System.Net;
using Nexa.Services.Composition;
using Nexa.Services.Resources;

namespace Nexa.Services.Tests;

internal static partial class Program
{
    private sealed class McimResponse(int status) : HttpResponseMessage((HttpStatusCode)status)
    {
        internal bool Released { get; private set; }
        protected override void Dispose(bool disposing) { Released |= disposing; base.Dispose(disposing); }
    }

    private static async Task<string> McimFailureMessage(Func<Task> read)
    {
        try { await read(); }
        catch (Exception error) when (error is IOException or InvalidDataException)
        {
            AssertFalse(error.Message.Contains("https:", StringComparison.Ordinal) || error.Message.Contains("sensitive", StringComparison.Ordinal));
            return error.Message;
        }
        throw new InvalidOperationException("Invalid MCIM response was accepted.");
    }

    private static async ValueTask McimResourceRetriesOnlyGateways()
    {
        const string path = "mods/123";
        foreach (int status in new[] { 502, 503, 504, 522, 524 })
        {
            int calls = 0;
            McimResponse? previous = null;
            using var client = new HttpClient(new ResourceHttp(request =>
            {
                AssertEqual("https://mod.mcimirror.top/curseforge/v1/mods/123", request.RequestUri!.AbsoluteUri);
                AssertTrue(request.Method == HttpMethod.Get && request.Headers.CacheControl?.NoStore == true);
                AssertTrue(previous is null || previous.Released);
                if (++calls == 1) return previous = new(status);
                return new(HttpStatusCode.OK) { Content = McimGzip("""{"data":{"id":123}}""") };
            }));
            var transport = new ResourceProviderHttp(client);
            using var data = await transport.ReadMcimAsync(path, default);
            AssertEqual(123, data.RootElement.GetProperty("data").GetProperty("id").GetInt32());
            AssertEqual(2, calls);
        }

        foreach (int status in new[] { 400, 401, 403, 404, 429, 500, 502, 503, 524 })
        {
            int calls = 0;
            using var client = new HttpClient(new ResourceHttp(_ =>
            {
                calls++;
                var response = new McimResponse(status) { ReasonPhrase = "https://sensitive.invalid/" };
                if (status >= 502) response.Headers.TryAddWithoutValidation("Retry-After", status == 524 ? "invalid" : "5");
                return response;
            }));
            string message = await McimFailureMessage(() => new ResourceProviderHttp(client).ReadMcimAsync(path, default));
            AssertTrue(message.Contains($"HTTP {status}", StringComparison.Ordinal));
            AssertEqual(1, calls);
        }

        foreach (string scenario in new[] { "redirect", "broken", "json", "no-data", "empty", "missing", "network" })
        {
            int calls = 0;
            using var redirect = new HttpRequestMessage(HttpMethod.Get, "https://sensitive.invalid/");
            using var client = new HttpClient(new ResourceHttp(_ =>
            {
                calls++;
                return scenario switch
                {
                    "redirect" => new(HttpStatusCode.BadGateway) { RequestMessage = redirect },
                    "broken" => new(HttpStatusCode.OK) { Content = McimGzip("""{"data":{}}""", damage: "truncated") },
                    "json" => new(HttpStatusCode.OK) { Content = new StringContent("{") },
                    "no-data" => new(HttpStatusCode.OK) { Content = new StringContent("""{"error":"sensitive"}""") },
                    "empty" => new(HttpStatusCode.OK) { Content = new StringContent("""{"data":null}""") },
                    "missing" => new(HttpStatusCode.OK) { Content = new StringContent("[]") },
                    _ => throw new HttpRequestException("https://sensitive.invalid/")
                };
            }));
            var source = new CurseForgeResourceCatalog(new(client));
            string message = await McimFailureMessage(() => source.DetailAsync(new("123", "", ""), default));
            AssertTrue(message.Contains("MCIM", StringComparison.Ordinal));
            AssertEqual(1, calls);
        }

        int posts = 0;
        using var batch = new HttpClient(new ResourceHttp(request =>
        {
            AssertTrue(request.Method == HttpMethod.Post);
            posts++;
            return new(HttpStatusCode.BadGateway);
        }));
        try { using var ignored = await McimCatalog.ReadAsync(batch, new("CN"), "mods", default, """{"modIds":[123]}"""); }
        catch (HttpRequestException error) when (error.StatusCode == HttpStatusCode.BadGateway) { }
        AssertEqual(1, posts);
    }

    private static async ValueTask McimResourceStopsOnDeadlineCancellationAndPolicy()
    {
        foreach (string scenario in new[] { "timeout", "cancel", "disable", "exhaust" })
        {
            using var stop = new CancellationTokenSource();
            bool enabled = true;
            int calls = 0;
            using var client = new HttpClient(new ResourceHttp(_ =>
            {
                calls++;
                if (scenario == "disable") enabled = false;
                return new(HttpStatusCode.BadGateway) { ReasonPhrase = "https://sensitive.invalid/" };
            }));
            var transport = new ResourceProviderHttp(client)
            {
                ProviderEnabled = _ => enabled,
                RequestTimeout = scenario == "timeout" ? TimeSpan.FromMilliseconds(75) : TimeSpan.FromSeconds(10)
            };
            var read = transport.ReadMcimAsync("mods/123", stop.Token);
            if (scenario == "cancel")
            {
                stop.Cancel();
                try { using var result = await read; throw new InvalidOperationException("Cancellation ignored."); }
                catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            }
            else
            {
                string message = await McimFailureMessage(() => read);
                if (scenario == "disable") AssertEqual(ResourceCatalogGateway.Unavailable, message);
                if (scenario == "timeout") AssertTrue(message.Contains("超时", StringComparison.Ordinal));
                if (scenario == "exhaust") AssertTrue(message.Contains("HTTP 502", StringComparison.Ordinal));
            }
            AssertEqual(scenario == "exhaust" ? 3 : 1, calls);
        }
    }

    private static async ValueTask McimResourcePreviewChecksLiveIdentity()
    {
        const string project = """
            {"data":{"id":123,"gameId":432,"classId":6,"isAvailable":true,"allowModDistribution":true,
            "slug":"sample","name":"Sample","downloadCount":10}}
            """;
        const string version = """
            {"id":1234567,"modId":123,"gameId":432,"isAvailable":true,"fileName":"sample.jar","fileLength":8,
            "downloadUrl":"https://edge.forgecdn.net/files/1234/567/sample.jar","fileDate":"2025-01-01T00:00:00Z",
            "hashes":[{"algo":1,"value":"0123456789012345678901234567890123456789"}],
            "gameVersions":["1.21.1","Fabric"],"dependencies":[],"releaseType":1}
            """;
        // Hold project metadata until the matching file metadata request starts.
        var requested = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var concurrent = new HttpClient(new AsyncProbeHandler(async (request, token) =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/mods/123", StringComparison.Ordinal))
            {
                await requested.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
                return new(HttpStatusCode.OK) { Content = new StringContent(project) };
            }
            AssertEqual("/curseforge/v1/mods/123/files/1234567", request.RequestUri.AbsolutePath);
            requested.TrySetResult();
            return new(HttpStatusCode.OK) { Content = new StringContent("""{"data":""" + version + "}") };
        }));
        var file = await new CurseForgeResourceCatalog(new(concurrent)).ReadVersionAsync(
            new(ResourceProvider.CurseForge, "123", "1234567", "", false), default);
        AssertTrue(requested.Task.IsCompletedSuccessfully && file?.File?.Name == "sample.jar");

        int projects = 0, lists = 0, files = 0, workers = 0;
        string scenario = "";
        using var client = new HttpClient(new ResourceHttp(request =>
        {
            AssertEqual(System.Net.HttpVersion.Version20, request.Version);
            AssertEqual(HttpVersionPolicy.RequestVersionOrLower, request.VersionPolicy);
            AssertTrue(request.Method == HttpMethod.Get && request.Headers.CacheControl?.NoStore == true);
            AssertTrue(request.Headers.Authorization is null && !request.Headers.Contains("x-api-key"));
            var uri = request.RequestUri!;
            if (uri.Host == "api.pcln.top")
            {
                workers++;
                return new(HttpStatusCode.Forbidden)
                { Content = new StringContent("""{"error":"provider_disabled","disabled":["curseforge"]}""") };
            }
            AssertEqual("mod.mcimirror.top", uri.Host);
            if (uri.AbsolutePath == "/curseforge/v1/mods/123")
            {
                if (++projects <= 2) return new(HttpStatusCode.BadGateway);
                if (scenario == "denied") return new(HttpStatusCode.Forbidden);
                return new(HttpStatusCode.OK) { Content = new StringContent(project) };
            }
            if (uri.AbsolutePath == "/curseforge/v1/mods/123/files")
            {
                lists++;
                return new(HttpStatusCode.OK) { Content = McimGzip($$$"""
                    {"data":[{{{version}}}],"pagination":{"index":0,"resultCount":1,"totalCount":1}}
                    """) };
            }
            AssertEqual("/curseforge/v1/mods/123/files/1234567", uri.AbsolutePath);
            files++;
            string row = scenario switch
            {
                "missing" => "{}",
                "wrong" => """{"data":{"id":1234567,"modId":321}}""",
                _ => """{"data":""" + version + "}"
            };
            return new(HttpStatusCode.OK) { Content = new StringContent(row) };
        }));
        using var info = new ResourceOnlineInformationCache();
        var catalog = WorkerResourceCatalog.Compose(client, new(client), info, () => "zh-Hans");
        var source = new ResourceReference(ResourceProvider.CurseForge, "123");
        var command = new ResourceModInstallCommand(source, null, new("", "fixture", false));
        var local = new ResourceInstallFiles(new("1.21.1", "fabric", [], null), []);
        var planner = new ResourceDependencyPlanner(catalog);
        var plan = await planner.PreviewLocalAsync(command, local, default);
        var selected = plan.Versions.Single();
        AssertEqual("1234567", selected.Id);
        AssertEqual(40, selected.File!.Sha1!.Length);
        AssertEqual(3, projects);
        AssertEqual(1, lists);
        command = command with { VersionId = selected.Id };
        AssertEqual(selected.Id, (await planner.PreviewLocalAsync(command, local, default)).Versions.Single().Id);
        AssertEqual(4, projects);
        AssertEqual(1, files);
        foreach (string invalid in new[] { "missing", "wrong" })
        {
            scenario = invalid;
            await McimFailureMessage(() => planner.PreviewLocalAsync(command, local, default));
        }
        AssertEqual(6, projects);
        AssertEqual(3, files);
        scenario = "denied";
        using var app = ResourceCatalogRuntimeComposer.Compose(catalog);
        AssertTrue(app.Queries.TryResolve(ResourceCatalogContract.Detail, out var detail));
        var result = await app.Queries.QueryAsync<ResourceDetailQuery, ResourceDetail>(detail,
            new("123", "1.21.1", "fabric") { Sources = [source] });
        AssertFalse(result.IsSuccess);
        AssertTrue(result.Error!.Message.Contains("HTTP 403", StringComparison.Ordinal));
        AssertTrue(app.Queries.TryResolve(ResourceCatalogContract.Changelog, out var log));
        var change = await app.Queries.QueryAsync<ResourceChangelogQuery, ResourceChangelog>(log, new(source, selected.Id));
        AssertFalse(change.IsSuccess);
        AssertTrue(change.Error!.Message.Contains("HTTP 403", StringComparison.Ordinal));
        AssertEqual(8, projects);
        AssertEqual(0, workers); // A disabled Worker source must not incur a 403 probe.
        AssertEqual(3, files);
    }
}

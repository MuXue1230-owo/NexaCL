using System.Net;
using System.Security.Cryptography;
using Nexa.Services.Downloads;
using Nexa.Services.Network;
using Nexa.Services.Resources;
using Nexa.Services.Tasks;
using Nexa.Xsr.State;

namespace Nexa.Services.Tests;

internal static partial class Program
{
    private static async ValueTask ResourceMirrorTimeoutFallsBackAndCallerCancellationStops()
    {
        List<string> hosts = [];
        using var http = new HttpClient(new BudgetIconHttp(async (request, token) =>
        {
            hosts.Add(request.RequestUri!.Host);
            AssertFalse(request.Headers.Contains("x-api-key"));
            if (request.RequestUri.Host == "mod.mcimirror.top") await Task.Delay(Timeout.InfiniteTimeSpan, token);
            return new(HttpStatusCode.OK) { Content = new StringContent("{\"data\":{\"id\":1}}") };
        }));
        var transport = new ResourceProviderHttp(http, "fixture-key") { CountryPolicy = new("CN"), RequestTimeout = TimeSpan.FromMilliseconds(50) };
        using var result = await transport.ReadAsync(ResourceProvider.Modrinth, "project/1", true, default);
        AssertEqual(1, result.RootElement.GetProperty("data").GetProperty("id").GetInt32());
        AssertEqual("mod.mcimirror.top,api.modrinth.com", string.Join(',', hosts));
        AssertEqual("api.modrinth.com", transport.LastResolution!.SelectedHost);
        AssertEqual(TimeSpan.FromSeconds(30), new ResourceProviderHttp(http).RequestTimeout);

        var admitted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int canceledCalls = 0;
        using var canceledHttp = new HttpClient(new BudgetIconHttp(async (_, token) =>
        {
            Interlocked.Increment(ref canceledCalls); admitted.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            throw new InvalidOperationException("Canceled request unexpectedly resumed.");
        }));
        using var stop = new CancellationTokenSource();
        Task<System.Text.Json.JsonDocument> pending = new ResourceProviderHttp(canceledHttp, "fixture-key") { CountryPolicy = new("CN") }
            .ReadAsync(ResourceProvider.Modrinth, "project/1", true, stop.Token);
        await admitted.Task.WaitAsync(TimeSpan.FromSeconds(5)); stop.Cancel();
        bool canceled = false;
        try { using var ignored = await pending; } catch (OperationCanceledException) when (stop.IsCancellationRequested) { canceled = true; }
        AssertTrue(canceled); AssertEqual(1, canceledCalls);
    }

    private static async ValueTask ResourceMetadataRetriesGatewayOnce()
    {
        foreach (var status in new[] { HttpStatusCode.BadGateway, HttpStatusCode.ServiceUnavailable, HttpStatusCode.GatewayTimeout,
            (HttpStatusCode)522, (HttpStatusCode)524, HttpStatusCode.Forbidden })
        {
            int calls = 0;
            using var http = new HttpClient(new ResourceHttp(request =>
            {
                AssertEqual("api.modrinth.com", request.RequestUri!.Host);
                AssertFalse(request.Headers.Contains("x-api-key"));
                return ++calls == 1 ? new(status) : new(HttpStatusCode.OK) { Content = new StringContent("{}") };
            }));
            var transport = new ResourceProviderHttp(http, "") { CountryPolicy = new("US") };
            try
            {
                using var data = await transport.ReadAsync(ResourceProvider.Modrinth, "project/1", true, default);
                AssertTrue(status != HttpStatusCode.Forbidden);
            }
            catch (IOException) when (status == HttpStatusCode.Forbidden) { }
            AssertEqual(status == HttpStatusCode.Forbidden ? 1 : 2, calls);
        }
        List<string> hosts = [];
        using var fallback = new HttpClient(new ResourceHttp(request =>
        {
            hosts.Add(request.RequestUri!.Host);
            AssertFalse(request.Headers.Contains("x-api-key"));
            return hosts.Count == 1 ? new(HttpStatusCode.BadGateway) : new(HttpStatusCode.OK) { Content = new StringContent("{}") };
        }));
        var lookup = new ResourceProviderHttp(fallback, "fixture") { CountryPolicy = new("CN") };
        using var result = await lookup.ReadAsync(ResourceProvider.Modrinth, "project/1", true, default);
        AssertEqual("mod.mcimirror.top,api.modrinth.com", string.Join(',', hosts));
    }

    private static async ValueTask ResourceTranslationsUseCurrentContractAndNeverReadOutsideMainland()
    {
        int calls = 0;
        using var http = new HttpClient(new ResourceHttp(request =>
        {
            calls++;
            AssertEqual("/v2/launcher/resources/translation", request.RequestUri!.AbsolutePath);
            AssertEqual("api.pcln.top", request.RequestUri.Host);
            AssertTrue(request.RequestUri.Query.Contains("id=ABC123&originalHash=", StringComparison.Ordinal));
            AssertFalse(request.RequestUri.Query.Contains("Renderer", StringComparison.Ordinal));
            return WorkerReply("translation", "\"original\":\"Renderer\",\"translatedDescription\":\"渲染优化\"");
        }));
        using var cache = new ResourceOnlineInformationCache();
        var query = new ResourceTranslationQuery(new(ResourceProvider.Modrinth, "ABC123"), "Renderer");
        using var mainland = new ResourceTranslationService(new(http) { CountryPolicy = new("CN") }, cache);
        AssertTrue((await mainland.ReadAsync(new(new(ResourceProvider.CurseForge, "394468"), "Renderer"), default)).Description is null);
        AssertEqual(0, calls);
        AssertEqual("渲染优化", (await mainland.ReadAsync(query, default)).Description);
        foreach (string country in new[] { "US", "HK", "TW", "MO", "" })
        {
            using var international = new ResourceTranslationService(new(http) { CountryPolicy = new(country) }, cache);
            AssertTrue((await international.ReadAsync(query, default)).Description is null);
        }
        AssertEqual(1, calls);
    }

    private static async ValueTask ResourceIconsFollowSourcePolicyValidateEveryRedirectAndSeparateCountries()
    {
        foreach (string scenario in new[] { "redirect", "failure", "invalid", "oversized", "private", "scheme", "port", "loop", "cross-provider", "mirror-avatar" })
        {
            List<string> requests = [];
            using var http = new HttpClient(new ResourceHttp(request =>
            {
                var uri = request.RequestUri!; requests.Add(uri.AbsoluteUri);
                AssertTrue(request.Headers.Authorization is null && !request.Headers.Contains("x-api-key"));
                if (uri.Host == "cdn.modrinth.com") return new(HttpStatusCode.OK) { Content = new ByteArrayContent(BudgetIcon) };
                AssertEqual("mod.mcimirror.top", uri.Host);
                if (scenario == "failure") return new(HttpStatusCode.ServiceUnavailable) { Content = new StringContent("") };
                if (scenario is "invalid" or "oversized") return new(HttpStatusCode.OK)
                { Content = new ByteArrayContent(scenario == "invalid" ? [1, 2, 3] : new byte[1_048_577]) };
                var response = new HttpResponseMessage(HttpStatusCode.Redirect);
                response.Headers.Location = new(scenario switch
                {
                    "cross-provider" => "https://media.forgecdn.net/avatars/1/2/icon.png",
                    "mirror-avatar" => "https://mod.mcimirror.top/avatars/1/2/icon.png",
                    "private" => "https://127.0.0.1/private",
                    "scheme" => "http://cdn.modrinth.com/data/test/icon.png",
                    "port" => "https://cdn.modrinth.com:444/data/test/icon.png",
                    "loop" => "https://mod.mcimirror.top/data/test/icon.png",
                    _ => "https://cdn.modrinth.com/data/test/icon.png"
                });
                return response;
            }));
            using var icons = new ResourceIconService(http) { CountryPolicy = new("CN"), SourcePriority = () => "mirrors-first" };
            AssertTrue((await icons.ReadAsync(new(IconUrl("test")), default)).Image is not null);
            AssertEqual("mod.mcimirror.top", new Uri(requests[0]).Host);
            AssertEqual("cdn.modrinth.com", new Uri(requests[^1]).Host);
            AssertEqual(scenario == "loop" ? 6 : 2, requests.Count);
        }

        List<string> hosts = [];
        using var regionalHttp = new HttpClient(new ResourceHttp(request =>
        {
            hosts.Add(request.RequestUri!.Host);
            return new(HttpStatusCode.OK) { Content = new ByteArrayContent(BudgetIcon) };
        }));
        using var shared = new Nexa.Services.Caching.SharedStateCache();
        using var mainland = new ResourceIconService(regionalHttp, shared) { CountryPolicy = new("CN"), SourcePriority = () => "mirrors-first" };
        await mainland.ReadAsync(new(IconUrl("regional")), default);
        using var international = new ResourceIconService(regionalHttp, shared) { CountryPolicy = new("US"), SourcePriority = () => "mirrors-first" };
        await international.ReadAsync(new(IconUrl("regional")), default);
        AssertEqual("mod.mcimirror.top,cdn.modrinth.com", string.Join(',', hosts));
    }

    private static async ValueTask ResourceIconsCannotBypassDisabledProvidersThroughMirrorAvatars()
    {
        List<string> hosts = [];
        var preferences = new NetworkPreferences { CurseForgeProviderEnabled = false };
        using var pool = new NetworkHttpClientPool(() => preferences, (_, _) => new ResourceHttp(request =>
        {
            string host = request.RequestUri!.IdnHost;
            hosts.Add(host);
            if (host == "media.forgecdn.net") AssertTrue(request.Headers.CacheControl?.NoStore == true);
            return new(HttpStatusCode.OK) { Content = new ByteArrayContent(BudgetIcon) };
        }));
        using var http = pool.CreateClient(allowAutoRedirect: false);
        using var icons = new ResourceIconService(http) { CountryPolicy = new("CN"), SourcePriority = () => "mirrors-first" };
        const string avatar = "https://media.forgecdn.net/avatars/1/2/icon.png";
        const string icon = "https://cdn.modrinth.com/data/ABC/icon.png";
        foreach (string host in new[] { "media.forgecdn.net", "mediafilez.forgecdn.net", "mod.mcimirror.top", "mcim-files.pysio.online" })
            AssertTrue((await icons.ReadAsync(new($"https://{host}/avatars/1/2/icon.png"), default)).Image is null);
        AssertEqual(0, hosts.Count);
        preferences = preferences with { CurseForgeProviderEnabled = true, MirrorProviderEnabled = false };
        AssertTrue((await icons.ReadAsync(new(avatar + "?token=temp"), default)).Image is null);
        AssertEqual(0, hosts.Count);
        // The direct avatar is not a mirror and must not be served from a cache after opt-out.
        AssertTrue((await icons.ReadAsync(new(avatar), default)).Image is not null);
        AssertEqual("media.forgecdn.net", hosts.Single());
        preferences = preferences with { CurseForgeProviderEnabled = false, ModrinthProviderEnabled = false, MirrorProviderEnabled = true };
        AssertTrue((await icons.ReadAsync(new(avatar), default)).Image is null);
        AssertTrue((await icons.ReadAsync(new(icon), default)).Image is null);
        AssertEqual(1, hosts.Count);
        preferences = preferences with { ModrinthProviderEnabled = true, MirrorProviderEnabled = false };
        AssertTrue((await icons.ReadAsync(new(icon), default)).Image is not null);
        AssertEqual("media.forgecdn.net,cdn.modrinth.com", string.Join(',', hosts));
    }

    private static async ValueTask ResourceLiveDownloadsStayOnProvider()
    {
        const string official = "https://mediafilez.forgecdn.net/files/0/17/a.jar";
        string directory = CreateTempDirectory();
        try
        {
            foreach (string location in new[]
            {
                "https://mod.mcimirror.top/files/0/17/a.jar", "https://cdn.modrinth.com/files/0/17/a.jar",
                "https://media.forgecdn.net/files/0/18/a.jar", official + "?expires=1", official
            })
            {
                int reads = 0, downloads = 0;
                using var http = new HttpClient(new ResourceHttp(request =>
                {
                    if (request.RequestUri!.Host == ResourceCatalogGateway.Host)
                    {
                        reads++;
                        AssertLiveRequest(request);
                        return LiveReply("version", "\"version\":" + LiveVersion.Replace(new string('b', 40),
                            "a7e01cc91e73a3b6b52e5786472b6314b56e8002", StringComparison.Ordinal));
                    }
                    downloads++;
                    if (request.RequestUri.Host == "edge.forgecdn.net")
                        return new(HttpStatusCode.Redirect) { Headers = { Location = new Uri(location) } };
                    AssertEqual(official, request.RequestUri.AbsoluteUri);
                    return new(HttpStatusCode.OK) { Content = new ByteArrayContent("SECOND!!"u8.ToArray()) };
                }));
                var builder = new XsrStateStoreBuilder();
                DownloadService.DeclareState(builder);
                TaskCenterStateContract.DeclareState(builder);
                var store = builder.Build();
                var catalog = new WorkerResourceCatalog(new(http), () => "en");
                var downloader = new ResourceDownloadService(catalog, new(store), new TaskCenterService(store), http)
                { CountryPolicy = new("CN"), SourcePriority = () => "mirrors-first", LiveCatalog = true };
                bool failed = false;
                try { await downloader.DownloadAsync(new(ResourceProvider.CurseForge, "123", "17", directory, true), default); }
                catch (Exception error) when (error is IOException or InvalidDataException) { failed = true; }
                AssertEqual(1, reads);
                AssertEqual(location != official, failed);
                AssertEqual(location == official ? 2 : 1, downloads);
                AssertEqual(location == official, File.Exists(Path.Combine(directory, "a.jar")));
            }
        }
        finally { Directory.Delete(directory, true); }
    }

    private static async ValueTask ResourceInternationalDownloadsRejectMirrorMetadataAndRedirects()
    {
        string directory = CreateTempDirectory();
        try
        {
            byte[] bytes = [1, 2, 3];
            foreach (string scenario in new[] { "official", "metadata", "redirect" })
            {
                int calls = 0;
                using var http = new HttpClient(new ResourceHttp(request =>
                {
                    calls++;
                    AssertEqual("cdn.modrinth.com", request.RequestUri!.Host);
                    if (scenario != "redirect") return new(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };
                    var response = new HttpResponseMessage(HttpStatusCode.Redirect);
                    response.Headers.Location = new("https://mod.mcimirror.top/data/test/file.jar");
                    return response;
                }));
                var catalog = new CatalogStub((_, _) => throw new NotSupportedException())
                {
                    File = new(scenario + ".jar", (scenario == "metadata" ? "https://mod.mcimirror.top" : "https://cdn.modrinth.com") + "/data/test/file.jar",
                        bytes.Length, null, Convert.ToHexString(SHA512.HashData(bytes)))
                };
                var builder = new XsrStateStoreBuilder(); DownloadService.DeclareState(builder); TaskCenterStateContract.DeclareState(builder);
                var store = builder.Build();
                var downloads = new ResourceDownloadService(catalog, new(store), new TaskCenterService(store), http)
                { CountryPolicy = new("US"), SourcePriority = () => "mirrors-first" };
                bool failed = false;
                try { await downloads.DownloadAsync(new(ResourceProvider.Modrinth, "Project", "Version", directory), default); }
                catch (Exception error) when (error is IOException or InvalidDataException) { failed = true; }
                AssertEqual(scenario != "official", failed);
                AssertEqual(scenario == "metadata" ? 0 : 1, calls);
                AssertEqual(scenario == "official", File.Exists(Path.Combine(directory, scenario + ".jar")));
            }
        }
        finally { Directory.Delete(directory, true); }
    }
}

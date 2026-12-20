using System.Net;
using System.Security.Cryptography;
using Nexa.Services.Composition;
using Nexa.Services.Downloads;
using Nexa.Services.Resources;
using Nexa.Services.Tasks;
using Nexa.Xsr.State;

namespace Nexa.Services.Tests;

internal static partial class Program
{
    private const string WorkerCard = """
        {"source":"modrinth","id":"ABC123","title":"Project A","slug":"project-a","kind":"mod","author":"sample","downloads":24,
        "description":"A short summary","translatedDescription":"一段简介","isLibrary":true,"iconUrl":"https://cdn.modrinth.com/data/ABC123/icon.png",
        "sources":[{"source":"modrinth","id":"ABC123"}]}
        """;

    private static string WorkerVersion(string hash) => """
        {"source":"modrinth","id":"V1","projectId":"ABC123","name":"Release","number":"1.0","channel":"release",
        "games":["1.21.1"],"loaders":["fabric"],"published":"2026-01-01","changelog":"Patch notes",
        "dependencies":[{"kind":"required","projectId":"DEP1","versionId":"D1"}],
        "files":[{"name":"wrong.jar","primary":false,"access":"public","url":"https://cdn.modrinth.com/data/ABC123/versions/V1/wrong.jar","size":8,"sha512":"HASH","sha1":null},
        {"name":"a.jar","primary":true,"access":"public","url":"https://cdn.modrinth.com/data/ABC123/versions/V1/a.jar","size":8,"sha512":"HASH","sha1":null}]}
        """.Replace("HASH", hash, StringComparison.Ordinal);

    private static HttpResponseMessage WorkerReply(string op, string payload, string lang = "zh-Hans", long? expires = null)
    {
        long until = expires ?? DateTimeOffset.UtcNow.AddMinutes(30).ToUnixTimeMilliseconds();
        return new(HttpStatusCode.OK)
        {
            Content = new StringContent(
            "{\"schema\":1,\"op\":\"" + op + "\",\"lang\":\"" + lang + "\",\"expiresAt\":" +
            until.ToString(System.Globalization.CultureInfo.InvariantCulture) + ",\"disabled\":[],\"unavailable\":[]," + payload + "}")
        };
    }

    private static async Task WorkerCatalogRoutes(IResourceCatalogSource source, CancellationToken token)
    {
        using var app = ResourceCatalogRuntimeComposer.Compose(source);
        AssertTrue(app.Queries.TryResolve(ResourceCatalogContract.Search, out var list));
        AssertTrue(app.Queries.TryResolve(ResourceCatalogContract.Detail, out var detail));
        AssertTrue(app.Queries.TryResolve(ResourceCatalogContract.Changelog, out var log));
        var search = await app.Queries.QueryAsync<ResourceSearchQuery, ResourceSearchResult>(list,
            new(ResourceKind.Mod, "a & b", "1.21.1", "Fabric", ResourceOrder.Downloads, 1)
            { Provider = ResourceProvider.Modrinth, Tag = "1/library" }, cancellationToken: token);
        AssertTrue(search.IsSuccess);
        var project = search.Value!.Projects.Single();
        AssertEqual("Project A", project.Title);
        AssertEqual("一段简介", project.DisplayDescription);
        AssertEqual("A short summary", project.Description);
        AssertEqual("https://cdn.modrinth.com/data/ABC123/icon.png", project.IconUrl);
        AssertEqual(1, search.Value.Page);
        AssertTrue(search.Value.HasMore == true);
        AssertEqual(ResourceProvider.Modrinth, project.Sources.Single().Provider);
        var request = new ResourceDetailQuery(project.Id, "1.21.1", "Fabric") { Sources = project.Sources };
        foreach (var refresh in new[] { false, true })
        {
            var result = await app.Queries.QueryAsync<ResourceDetailQuery, ResourceDetail>(detail,
                request with { Refresh = refresh, WaitForRefresh = true }, cancellationToken: token);
            AssertTrue(result.IsSuccess);
            var version = result.Value!.Versions.Single();
            AssertEqual("V1", version.Id);
            AssertEqual("ABC123", version.ProjectId);
            AssertEqual("a.jar", version.File!.Name);
            AssertEqual("D1", version.Dependencies.Single().VersionId);
            AssertEqual("DEP1", version.Dependencies.Single().ProjectId);
            AssertEqual("required", version.Dependencies.Single().Kind);
        }
        var change = await app.Queries.QueryAsync<ResourceChangelogQuery, ResourceChangelog>(log,
            new(project.Sources[0], "V1"), cancellationToken: token);
        AssertEqual("Patch notes", change.Value!.Text);
    }

    // Opt-in contract check against a loopback-only, synthetic workerd instance.
    // No configurable origin or certificate exception is part of the product.
    private static async Task WorkerCatalogPreview(string value, bool live = false)
    {
        if (!int.TryParse(value, out int port) || port is < 1024 or > 65535) throw new ArgumentException("Invalid preview port.");
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var client = new HttpClient(new WorkerLoopback(port));
        using var cache = new ResourceOnlineInformationCache();
        var transport = new ResourceProviderHttp(client, "test-only") { CountryPolicy = new("CN") };
        const string removedFlag = "NEXACL_RESOURCE_CATALOG";
        var original = Environment.GetEnvironmentVariable(removedFlag);
        try
        {
            Environment.SetEnvironmentVariable(removedFlag, null);
            using var legacy = (MergedResourceCatalog)WorkerResourceCatalog.Compose(client, transport, cache, () => "en");
            Environment.SetEnvironmentVariable(removedFlag, "worker-v1");
            using var locked = (MergedResourceCatalog)WorkerResourceCatalog.Compose(client, transport, cache, () => "zh-Hans");
            AssertTrue(locked.ModrinthOnly);
            var catalog = new WorkerResourceCatalog(transport, () => "zh-Hans");
            if (live)
            {
                await WorkerLiveCatalogRoutes(catalog, client, stop.Token);
                return;
            }
            await WorkerCatalogRoutes(catalog, stop.Token);
            using var translations = new ResourceTranslationService(transport, cache) { Worker = catalog };
            var translated = await translations.ReadAsync(new(new(ResourceProvider.Modrinth, "ABC123"), "A short summary"), stop.Token);
            AssertEqual("一段简介", translated.Description);
            var selected = await catalog.ReadVersionAsync(new(ResourceProvider.Modrinth, "ABC123", "V1", ""), stop.Token);
            AssertEqual("a.jar", selected!.File!.Name);
            AssertEqual("api.pcln.top", transport.LastResolution!.SelectedHost);
            Console.WriteLine("PASS Worker catalog preview through Host search, detail, refresh, translation and selected version.");
        }
        finally { Environment.SetEnvironmentVariable(removedFlag, original); }
    }

    private sealed class WorkerLoopback(int port) : DelegatingHandler(new SocketsHttpHandler
    { AllowAutoRedirect = false, UseCookies = false, UseProxy = false })
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!;
            AssertTrue(request.Method == (uri.AbsolutePath.EndsWith("/pack-files", StringComparison.Ordinal) ? HttpMethod.Post : HttpMethod.Get) && uri.GetLeftPart(UriPartial.Authority) == "https://api.pcln.top"
                && uri.AbsolutePath.StartsWith("/v2/launcher/resources/", StringComparison.Ordinal)
                && !request.Headers.Contains("x-api-key") && request.Headers.Authorization is null);
            request.RequestUri = new UriBuilder(Uri.UriSchemeHttp, "127.0.0.1", port, uri.AbsolutePath, uri.Query).Uri;
            try { return await base.SendAsync(request, cancellationToken); }
            finally { request.RequestUri = uri; }
        }
    }

    private static async ValueTask WorkerResourceCatalogUsesRealRoutes()
    {
        var paths = new List<string>();
        byte[] data = "fixture!"u8.ToArray();
        string version = WorkerVersion(Convert.ToHexStringLower(SHA512.HashData(data)));
        using var http = new HttpClient(new ResourceHttp(request =>
        {
            AssertFalse(request.Headers.Contains("x-api-key"));
            AssertTrue(request.Headers.Authorization is null);
            var uri = request.RequestUri!;
            paths.Add(uri.PathAndQuery);
            if (uri.Host == "cdn.modrinth.com")
            {
                AssertEqual("/data/ABC123/versions/V1/a.jar", uri.AbsolutePath);
                return new(HttpStatusCode.OK) { Content = new ByteArrayContent(data) };
            }
            AssertEqual("https://api.pcln.top", uri.GetLeftPart(UriPartial.Authority));
            AssertFalse(uri.Query.Contains("refresh", StringComparison.OrdinalIgnoreCase));
            AssertTrue(uri.Query.Contains("lang=zh-Hans", StringComparison.Ordinal));
            return uri.AbsolutePath switch
            {
                "/v2/launcher/resources/search" => WorkerReply("search", "\"page\":1,\"projects\":[" + WorkerCard + "],\"hasMore\":true,\"total\":50"),
                "/v2/launcher/resources/detail" => WorkerReply("detail", "\"project\":" + WorkerCard + ",\"license\":\"MIT\",\"versions\":[" + version + "]"),
                "/v2/launcher/resources/version" => WorkerReply("version", "\"version\":" + version),
                "/v2/launcher/resources/translation" => WorkerReply("translation", "\"original\":\"A short summary\",\"translatedDescription\":\"一段简介\""),
                _ => throw new InvalidOperationException("Unapproved URL")
            };
        }));
        var transport = new ResourceProviderHttp(http, "fixture-never-forward") { CountryPolicy = new("CN") };
        var worker = new WorkerResourceCatalog(transport, () => "zh-Hans");
        await WorkerCatalogRoutes(worker, default);
        AssertTrue(paths[0].Contains("q=a%20%26%20b", StringComparison.Ordinal));
        AssertTrue(paths[0].Contains("tag=1%2Flibrary", StringComparison.Ordinal));
        AssertEqual(paths[1], paths[2]);
        AssertEqual("api.pcln.top", transport.LastResolution!.SelectedHost);
        using var translations = new ResourceTranslationService(transport) { Worker = worker };
        var original = new ResourceTranslationQuery(new(ResourceProvider.Modrinth, "ABC123"), "A short summary");
        AssertEqual("一段简介", (await translations.ReadAsync(original, default)).Description);
        AssertTrue((await translations.ReadAsync(original with { Original = "Different" }, default)).Description is null);
        AssertFalse(paths[^1].Contains("Different", StringComparison.Ordinal));
        string directory = CreateTempDirectory();
        try
        {
            var builder = new XsrStateStoreBuilder(); DownloadService.DeclareState(builder); TaskCenterStateContract.DeclareState(builder);
            var store = builder.Build();
            var service = new ResourceDownloadService(worker, new(store), new TaskCenterService(store), http) { CountryPolicy = new("US") };
            var command = new ResourceDownloadCommand(ResourceProvider.Modrinth, "ABC123", "V1", directory);
            var reviewed = (await worker.ReadVersionAsync(command, default))!.File!;
            bool blocked = false;
            try { await service.DownloadAsync(command with { ExpectedFile = reviewed with { Size = 1 } }, default); }
            catch (IOException) { blocked = true; }
            AssertTrue(blocked);
            AssertFalse(File.Exists(Path.Combine(directory, reviewed.Name)));
            await service.DownloadAsync(command with { ExpectedFile = reviewed }, default);
            AssertTrue((await File.ReadAllBytesAsync(Path.Combine(directory, reviewed.Name))).SequenceEqual(data));
            AssertEqual(1, paths.Count(p => p.EndsWith(".jar", StringComparison.Ordinal)));
        }
        finally { Directory.Delete(directory, true); }
    }

    private static async ValueTask WorkerCatalogKeepsFingerprintsOutOfGateway()
    {
        var requests = new List<Uri>();
        string hash = new('a', 128);
        using var client = new HttpClient(new ResourceHttp(request =>
        {
            AssertFalse(request.Headers.Contains("x-api-key"));
            requests.Add(request.RequestUri!);
            AssertEqual("https://api.modrinth.com/v2/version_files", request.RequestUri!.AbsoluteUri);
            return new(HttpStatusCode.OK) { Content = new StringContent("{\"" + hash + "\":{\"project_id\":\"ABC123\",\"id\":\"V1\"}}") };
        }));
        var transport = new ResourceProviderHttp(client, "") { CountryPolicy = new("US") };
        using var cache = new ResourceOnlineInformationCache();
        using var instances = new ResourceInstanceService(transport, cache);
        var file = new ResourceInstanceService.Fingerprint("local.jar", 8, 100, hash, new string('b', 40), 1, true);
        for (int i = 0; i < 2; i++)
        {
            var result = await instances.IdentifyAsync(file, false, default);
            AssertTrue(result.Complete);
            AssertEqual(ResourceProvider.Modrinth, result.Files.Single().Source.Provider);
            AssertEqual("V1", result.Files.Single().VersionId);
        }
        AssertEqual(1, requests.Count);
    }

    private static async ValueTask WorkerResourceCatalogValidatesBoundaries()
    {
        string language = "zh-Hant";
        string valid = WorkerVersion(new string('a', 128)), body = valid;
        long? expires = null;
        var calls = new List<string>();
        using var http = new HttpClient(new ResourceHttp(request =>
        {
            AssertEqual("api.pcln.top", request.RequestUri!.Host);
            calls.Add(request.RequestUri.Query);
            if (request.RequestUri.AbsolutePath.EndsWith("/detail", StringComparison.Ordinal))
                return WorkerReply("detail", "\"project\":" + WorkerCard + ",\"license\":\"MIT\",\"versions\":[" + body + "]", language, expires);
            if (request.RequestUri.Query.Contains("curseforge", StringComparison.Ordinal)) return new(HttpStatusCode.Forbidden);
            return WorkerReply("version", "\"version\":" + body, language, expires);
        }));
        var transport = new ResourceProviderHttp(http, "") { CountryPolicy = new("US") };
        var worker = new WorkerResourceCatalog(transport, () => language);
        var filtered = await worker.DetailAsync(new("ABC123", "1.21.1", "Forge"), default);
        AssertTrue(filtered.Project.ChineseDescription is null);
        AssertEqual(0, filtered.Versions.Count);
        AssertTrue(calls[0].Contains("lang=zh-Hant&translate=0", StringComparison.Ordinal));
        using var translations = new ResourceTranslationService(transport) { Worker = worker };
        AssertTrue((await translations.ReadAsync(new(new(ResourceProvider.Modrinth, "ABC123"), "A short summary"), default)).Description is null);
        AssertEqual(1, calls.Count);
        language = "en";
        var command = new ResourceDownloadCommand(ResourceProvider.Modrinth, "ABC123", "V1", "");
        foreach (string bad in new[] { "ABC123", "V1", "cdn.modrinth.com", "a.jar\"", "expired" })
        {
            body = bad == "expired" ? valid : valid.Replace(bad, bad switch
            {
                "a.jar\"" => "a.jar?token=temp\"",
                "cdn.modrinth.com" => "cdn.modrinth.com.invalid",
                _ => "Other"
            }, StringComparison.Ordinal);
            expires = bad == "expired" ? 1 : null;
            bool rejected = false;
            try { await worker.ReadVersionAsync(command, default); }
            catch (InvalidDataException) { rejected = true; }
            AssertTrue(rejected);
        }
        expires = null;
        body = valid.Replace("\"https://cdn.modrinth.com/data/ABC123/versions/V1/a.jar\"", "null", StringComparison.Ordinal);
        AssertTrue((await worker.ReadVersionAsync(command, default))!.File is null);
        // A contradictory response must never expose a restricted URL or substitute the public secondary file.
        foreach (string access in new[] { "restricted", "temporary", "other" })
        {
            body = valid.Replace("\"primary\":true,\"access\":\"public\"", "\"primary\":true,\"access\":\"" + access + "\"", StringComparison.Ordinal);
            AssertTrue((await worker.ReadVersionAsync(command, default))!.File is null);
        }
        AssertTrue(calls[^1].Contains("lang=en", StringComparison.Ordinal));
        bool disabled = false;
        try { await worker.ReadVersionAsync(new(ResourceProvider.CurseForge, "12", "34", ""), default); }
        catch (IOException) { disabled = true; }
        AssertTrue(disabled);
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        bool cancelled = false;
        try { await worker.DetailAsync(new("ABC123"), stop.Token); }
        catch (OperationCanceledException) { cancelled = true; }
        AssertTrue(cancelled);
    }
}

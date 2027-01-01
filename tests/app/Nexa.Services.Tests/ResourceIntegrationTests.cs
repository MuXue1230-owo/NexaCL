using System.Net;
using System.Security.Cryptography;
using System.Text;
using Nexa.Services.Downloads;
using Nexa.Services.Minecraft;
using Nexa.Services.Resources;
using Nexa.Services.Tasks;
using Nexa.Xsr.State;

namespace Nexa.Services.Tests;

internal static partial class Program
{
    private static async ValueTask ResourceFailedTaskRetriesWithRetainedPartialAndFreshMetadata()
    {
        string directory = CreateTempDirectory();
        byte[] data = "archive bytes"u8.ToArray();
        bool online = false; List<long> offsets = [];
        var file = new ResourceFile("retry.jar", "https://cdn.modrinth.com/data/test/file.jar", data.Length, null, Convert.ToHexString(SHA512.HashData(data)));
        var catalog = new CatalogStub((_, _) => throw new NotSupportedException()) { File = file };
        using var http = new HttpClient(new ResourceHttp(request =>
        {
            long offset = request.Headers.Range?.Ranges.Single().From ?? 0; offsets.Add(offset);
            var content = new StreamContent(new MemoryStream(online ? data[(int)offset..] : data[..4]));
            content.Headers.ContentLength = data.Length - offset;
            if (offset > 0) content.Headers.ContentRange = new(offset, data.Length - 1, data.Length);
            return new(offset > 0 ? HttpStatusCode.PartialContent : HttpStatusCode.OK) { Content = content };
        }));
        var builder = new XsrStateStoreBuilder(); DownloadService.DeclareState(builder); TaskCenterStateContract.DeclareState(builder);
        var store = builder.Build(); using var tasks = new TaskCenterService(store); using var engine = new DownloadService(store);
        var service = new ResourceDownloadService(catalog, engine, tasks, http) { CountryPolicy = new("US") };
        try
        {
            await TrustRejectsAsync<IOException>(() => service.DownloadAsync(new(ResourceProvider.Modrinth, "Project", "Version", directory), default));
            var failed = tasks.ReadEntries().Single(); AssertTrue(failed.CanRetry);
            AssertFalse(File.Exists(Path.Combine(directory, file.Name)));
            AssertFalse(Directory.EnumerateFiles(directory).Any());
            online = true; AssertTrue(tasks.RequestRetry(failed.TaskId));
            await WaitForRetryEntryAsync(tasks, failed.TaskId, entry => entry.State == TaskCenterEntryState.Finished);
            AssertTrue(offsets.SequenceEqual([0L, 4L]));
            AssertTrue((await File.ReadAllBytesAsync(Path.Combine(directory, file.Name))).SequenceEqual(data));
            AssertEqual(1, tasks.ReadEntries().Count);
        }
        finally { Directory.Delete(directory, true); }
    }

    private static async ValueTask ResourceDualSourceChineseIdentityAndPartialFailure()
    {
        List<string> terms = [];
        var mr = new CatalogStub((query, _) =>
        {
            lock (terms) terms.Add(query.Text); return Task.FromResult(new ResourceSearchResult([
            new("Sodium", "Sodium", "Renderer", "", 1, "https://modrinth.com/project/Sodium") { Slug = "sodium", Sources = [new(ResourceProvider.Modrinth, "Sodium")] }], 1, 0));
        });
        var cf = new CatalogStub((query, _) =>
        {
            lock (terms) terms.Add(query.Text); return Task.FromResult(new ResourceSearchResult([
            new("394468", "Sodium", "Renderer", "", 1, "https://www.curseforge.com/projects/394468") { Slug = "sodium", Sources = [new(ResourceProvider.CurseForge, "394468")] }], 1, 0));
        });
        var merged = new MergedResourceCatalog(mr, cf);
        var result = await merged.SearchAsync(new(Text: "钠"), default);
        AssertEqual(1, result.Projects.Count); AssertEqual(2, result.Projects[0].Sources.Count);
        AssertTrue(result.Projects[0].DisplayName.Contains('钠')); AssertTrue(terms.Contains("sodium") && terms.All(term => !term.Contains('钠')));
        var onlyMr = await merged.SearchAsync(new(Text: "sodium") { Provider = ResourceProvider.Modrinth }, default);
        AssertTrue(onlyMr.Projects.All(project => project.Sources.All(source => source.Provider == ResourceProvider.Modrinth)));
        var onlyCf = await merged.SearchAsync(new(Text: "sodium") { Provider = ResourceProvider.CurseForge }, default);
        AssertTrue(onlyCf.Projects.All(project => project.Sources.All(source => source.Provider == ResourceProvider.CurseForge)));
        var categories = new List<string>();
        using var filtered = new MergedResourceCatalog(new CatalogStub((query, _) =>
        {
            categories.Add(query.Tag);
            return Task.FromResult(new ResourceSearchResult(onlyMr.Projects, 1, 0));
        }), new CatalogStub((_, _) => throw new InvalidOperationException("Unselected provider was queried.")));
        await filtered.SearchAsync(new() { Provider = ResourceProvider.Modrinth, Tag = "412/technology" }, default);
        await filtered.SearchAsync(new() { Provider = ResourceProvider.Modrinth, Tag = "419/magic" }, default);
        AssertEqual(2, categories.Count);
        AssertEqual("412/technology", categories[0]); AssertEqual("419/magic", categories[1]);
        var broken = new CatalogStub((_, _) => throw new HttpRequestException());
        result = await new MergedResourceCatalog(mr, broken).SearchAsync(new(), default);
        AssertEqual(1, result.Projects.Count); AssertTrue(result.Notice!.Contains("CurseForge", StringComparison.Ordinal));
        var unrelated = new CatalogStub((_, _) => Task.FromResult(new ResourceSearchResult([
            new("Other", "Sodium", "", "", 1, "https://www.curseforge.com/projects/2") { Slug = "different", Sources = [new(ResourceProvider.CurseForge, "2")] }], 1, 0)));
        result = await new MergedResourceCatalog(mr, unrelated).SearchAsync(new(), default);
        AssertEqual(2, result.Projects.Count); // Matching display names alone cannot establish identity.
    }
    private static async ValueTask ResourceMirrorFallbackDoesNotLeakCredentials()
    {
        List<string> hosts = [];
        using var http = new HttpClient(new ResourceHttp(request =>
        {
            string host = request.RequestUri!.Host; hosts.Add(host);
            AssertFalse(request.Headers.Contains("x-api-key"));
            return new(host == "mod.mcimirror.top" ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.OK) { Content = new StringContent("{}") };
        }));
        using var doc = await new ResourceProviderHttp(http, "test-key") { CountryPolicy = new("CN") }.ReadAsync(ResourceProvider.Modrinth, "project/ABC123", true, default);
        AssertEqual("mod.mcimirror.top", hosts[0]); AssertEqual("api.modrinth.com", hosts[1]);
    }

    private static async ValueTask ResourceIgnoresLegacyCredentials()
    {
        const string canary = "NX_PUBLIC_CATALOG_TEST_ONLY_b716b5e478bb";
        string[] aliases = ["NEXA_CURSEFORGE_API_KEY", "Nexa_CURSEFORGE_API_KEY", "CURSEFORGE_API_KEY", "NexaCurseForgeApiKey"];
        var original = aliases.Select(Environment.GetEnvironmentVariable).ToArray();
        int calls = 0;
        try
        {
            foreach (string name in aliases) Environment.SetEnvironmentVariable(name, canary);
            using var http = new HttpClient(new ResourceHttp(request =>
            {
                calls++;
                AssertFalse(request.Headers.Contains("x-api-key"));
                AssertFalse(request.Headers.ToString().Contains(canary, StringComparison.Ordinal));
                AssertEqual("api.modrinth.com", request.RequestUri!.Host);
                return new(HttpStatusCode.OK) { Content = new StringContent("{}") };
            }));
            foreach (string country in new[] { "CN", "US" })
            {
                var transport = new ResourceProviderHttp(http, canary) { CountryPolicy = new(country) };
                AssertFalse(transport.CachePolicyIdentity.Contains(canary, StringComparison.Ordinal));
                foreach (bool post in new[] { false, true })
                {
                    bool rejected = false;
                    try
                    {
                        using var denied = post ? await transport.PostAsync(ResourceProvider.CurseForge, "mods", true, "{}", default)
                            : await transport.ReadAsync(ResourceProvider.CurseForge, "mods/1", false, default);
                    }
                    catch (IOException) { rejected = true; }
                    AssertTrue(rejected);
                }
                using var translations = new ResourceTranslationService(transport);
                AssertTrue((await translations.ReadAsync(new(new(ResourceProvider.CurseForge, "1"), "sample"), default)).Description is null);
                using var allowed = await transport.ReadAsync(ResourceProvider.Modrinth, "project/ABC123", false, default);
            }
            AssertEqual(2, calls);
        }
        finally
        {
            for (int i = 0; i < aliases.Length; i++) Environment.SetEnvironmentVariable(aliases[i], original[i]);
        }
    }
    private static async ValueTask ResourceTranslationRequiresMatchingOriginal()
    {
        int calls = 0;
        using var http = new HttpClient(new ResourceHttp(_ => { calls++; return WorkerReply("translation", "\"original\":\"Renderer\",\"translatedDescription\":\"渲染优化\""); }));
        using var translations = new ResourceTranslationService(new(http) { CountryPolicy = new("CN") });
        var query = new ResourceTranslationQuery(new(ResourceProvider.Modrinth, "Sodium"), "Renderer");
        AssertEqual("渲染优化", (await translations.ReadAsync(query, default)).Description!);
        AssertEqual("渲染优化", (await translations.ReadAsync(query, default)).Description!); AssertEqual(1, calls);
        AssertTrue((await translations.ReadAsync(query with { Original = "Changed" }, default)).Description is null);
    }
    private static async ValueTask ResourceCurseForgeMapsFiltersFilesAndDeniedDownloads()
    {
        List<string> requests = [];
        using var http = new HttpClient(new ResourceHttp(request =>
        {
            AssertLiveRequest(request);
            requests.Add(Uri.UnescapeDataString(request.RequestUri!.Query));
            if (request.RequestUri.AbsolutePath.EndsWith("/search", StringComparison.Ordinal))
                return LiveReply("search", "\"page\":1,\"total\":30,\"hasMore\":false,\"projects\":[" + LiveCard + "]");
            return LiveReply("detail", "\"project\":" + LiveCard + ",\"license\":\"\",\"versions\":[" + LiveVersion + "," +
                LiveVersion.Replace("\"17\"", "\"18\"", StringComparison.Ordinal).Replace("\"public\"", "\"restricted\"", StringComparison.Ordinal) + "]");
        }));
        var source = new WorkerResourceCatalog(new(http, "obsolete"), () => "en");
        var query = new ResourceSearchQuery(ResourceKind.Mod, "test", "1.21.1", "fabric", Page: 1) { Provider = ResourceProvider.CurseForge };
        for (int i = 0; i < 2; i++)
        {
            var result = await source.SearchAsync(query, default);
            AssertEqual(30, result.Total);
            AssertTrue(result.Projects.Single().IconUrl is not null);
            AssertTrue(result.Projects.Single().ChineseDescription is null);
        }
        AssertEqual(2, requests.Count);
        foreach (string field in new[] { "source=curseforge", "game=1.21.1", "loader=fabric", "page=1", "q=test" })
            AssertTrue(requests[0].Contains(field, StringComparison.Ordinal));
        var detail = await source.DetailAsync(new("123", "1.21.1", "fabric") { Sources = [new(ResourceProvider.CurseForge, "123")] }, default);
        AssertTrue(requests[^1].Contains("curseforge=123", StringComparison.Ordinal));
        AssertEqual(2, detail.Versions.Count); AssertTrue(detail.Versions[0].File is not null); AssertTrue(detail.Versions[1].File is null);
    }
    private static async ValueTask ResourceDownloadsValidateActualBytesHashAndNeverOverwrite()
    {
        string directory = CreateTempDirectory();
        try
        {
            byte[] data = Encoding.UTF8.GetBytes("valid archive payload");
            string hash = Convert.ToHexString(SHA512.HashData(data));
            foreach (string scenario in new[] { "success", "hash", "extra", "short", "overwrite", "redirect", "cancel", "forgecdn", "mirror-files" })
            {
                string name = scenario + ".jar";
                if (scenario == "overwrite") await File.WriteAllTextAsync(Path.Combine(directory, name), "keep");
                string url = scenario switch
                {
                    "forgecdn" => "https://edge.forgecdn.net/files/1/2/file.jar",
                    "mirror-files" => "https://mod.mcimirror.top/files/1/2/file.jar",
                    _ => "https://cdn.modrinth.com/data/test/file.jar"
                };
                var file = new ResourceFile(name, url, data.Length, null, hash);
                var catalog = new CatalogStub((_, _) => throw new NotSupportedException()) { File = file };
                using var cancel = new CancellationTokenSource();
                using var http = new HttpClient(new ResourceHttp(_ =>
                {
                    AssertFalse(scenario is "forgecdn" or "mirror-files");
                    if (scenario == "cancel") { cancel.Cancel(); throw new OperationCanceledException(cancel.Token); }
                    if (scenario == "redirect") { var r = new HttpResponseMessage(HttpStatusCode.Redirect); r.Headers.Location = new("http://127.0.0.1/private"); return r; }
                    byte[] payload = scenario switch { "hash" => Enumerable.Repeat((byte)0, data.Length).ToArray(), "extra" => [.. data, 1], "short" => data[..^1], _ => data };
                    var content = new StreamContent(new MemoryStream(payload)); content.Headers.ContentLength = data.Length;
                    return new(HttpStatusCode.OK) { Content = content };
                }));
                var builder = new XsrStateStoreBuilder(); DownloadService.DeclareState(builder); TaskCenterStateContract.DeclareState(builder);
                var store = builder.Build(); var tasks = new TaskCenterService(store);
                var service = new ResourceDownloadService(catalog, new(store), tasks, http);
                bool failed = false;
                try { await service.DownloadAsync(new(ResourceProvider.Modrinth, "Project", "Version", directory), cancel.Token); }
                catch (Exception e) when (e is IOException or InvalidDataException or OperationCanceledException) { failed = true; }
                AssertEqual(scenario != "success", failed);
                if (scenario == "success") AssertTrue((await File.ReadAllBytesAsync(Path.Combine(directory, name))).SequenceEqual(data));
                else if (scenario == "overwrite") AssertEqual("keep", await File.ReadAllTextAsync(Path.Combine(directory, name)));
                else AssertFalse(File.Exists(Path.Combine(directory, name)));
                AssertFalse(Directory.EnumerateFiles(directory, ".nexa-resource-*").Any());
                AssertEqual(0, store.Read<TaskCenterSummary>(store.Resolve(TaskCenterStateContract.SummaryKey)).Value!.ActiveCount);
            }
        }
        finally { Directory.Delete(directory, true); }
    }
    private static async ValueTask ResourceQuickPacksUseValidatedGameDirectory()
    {
        string root = CreateTempDirectory();
        try
        {
            string instance = ResourceInstanceFixture(root);
            var metadata = new MinecraftInstanceMetadataStore();
            byte[] bytes = ResourceJar("testpack");
            var file = new ResourceFile("纹理.zip", "https://cdn.modrinth.com/data/Project/pack.zip",
                bytes.Length, null, Convert.ToHexString(SHA512.HashData(bytes)));
            var catalog = new CatalogStub((_, _) => throw new NotSupportedException()) { File = file, Games = ["1.21.1"] };
            int calls = 0;
            using var http = new HttpClient(new ResourceHttp(_ =>
            {
                calls++;
                return new(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };
            }));
            var builder = new XsrStateStoreBuilder();
            DownloadService.DeclareState(builder); TaskCenterStateContract.DeclareState(builder);
            var store = builder.Build();
            using var tasks = new TaskCenterService(store);
            using var engine = new DownloadService(store);
            var service = new ResourceDownloadService(catalog, engine, tasks, http);
            var target = new ResourcePackTarget(root, "fixture", "1.21.1", ResourceKind.ResourcePack);
            ResourceDownloadCommand Request(ResourcePackTarget selection) =>
                new(ResourceProvider.Modrinth, "Project", "Version", "", false) { PackTarget = selection, ExpectedFile = file };
            async Task Reject(ResourceDownloadCommand request)
            {
                try { await service.DownloadAsync(request, default); }
                catch (Exception error) when (error is IOException or InvalidDataException or ArgumentException) { return; }
                throw new InvalidOperationException("Unsafe pack target was accepted.");
            }
            await Reject(Request(target with { Kind = ResourceKind.World }));
            await Reject(Request(target with { GameVersion = "1.20.1" }));
            await Reject(Request(target with { InstanceId = ".." }));
            await Reject(Request(target) with { DestinationDirectory = root });
            await Reject(Request(target) with { ExpectedFile = null });
            AssertEqual(0, calls);
            AssertFalse(Directory.Exists(Path.Combine(instance, "resourcepacks")));
            foreach (bool isolated in new[] { true, false })
            {
                await metadata.SaveAsync(instance, new() { InstanceIsolation = isolated });
                foreach (var (kind, folder) in new[] { (ResourceKind.ResourcePack, "resourcepacks"), (ResourceKind.Shader, "shaderpacks") })
                {
                    var command = Request(target with { Kind = kind });
                    string destination = Path.Combine(isolated ? instance : root, folder, file.Name);
                    await service.DownloadAsync(command, default);
                    AssertTrue((await File.ReadAllBytesAsync(destination)).SequenceEqual(bytes));
                    await File.WriteAllTextAsync(destination, "keep");
                    await Reject(command);
                    AssertEqual("keep", await File.ReadAllTextAsync(destination));
                    AssertFalse(Directory.EnumerateFiles(Path.GetDirectoryName(destination)!, ".nexa-resource-*").Any());
                }
            }
        }
        finally { Directory.Delete(root, true); }
    }

    private sealed class CatalogStub(Func<ResourceSearchQuery, CancellationToken, Task<ResourceSearchResult>> search) : IResourceCatalogSource
    {
        internal ResourceFile? File { get; init; }
        internal string[] Games { get; init; } = [];
        public Task<ResourceSearchResult> SearchAsync(ResourceSearchQuery query, CancellationToken token) => search(query, token);
        public Task<ResourceDetail> DetailAsync(ResourceDetailQuery query, CancellationToken token) => Task.FromResult(new ResourceDetail(new("Project", "Test", "", "", 1, "https://modrinth.com/project/Project"), "",
            [new("Version", "Version", "1", "release", Games, [], "", "https://modrinth.com/project/Project/version/Version") { ProjectId = "Project", File = File }]));
    }
}

using System.Text.Json.Nodes;
using Nexa.Services.Minecraft.Install;
using Nexa.Services.Resources;

namespace Nexa.Services.Tests;

internal static partial class Program
{
    private static async ValueTask PublicCatalogRejectsLiveRoutes()
    {
        const string flag = "NEXACL_RESOURCE_CATALOG";
        string? saved = Environment.GetEnvironmentVariable(flag);
        try
        {
            Environment.SetEnvironmentVariable(flag, "worker-v1");
            int attempts = 0;
            using var http = new HttpClient(new ResourceHttp(_ => { attempts++; throw new InvalidOperationException(); }));
            using var cache = new ResourceOnlineInformationCache();
            var transport = new ResourceProviderHttp(http, "ignored-placeholder") { ProviderEnabled = p => p == ResourceProvider.Modrinth };
            var catalog = (WorkerResourceCatalog)WorkerResourceCatalog.Compose(http, transport, cache, () => "en");
            AssertTrue(catalog.ModrinthOnly);
            AssertFalse(new HttpInstallCatalogSource(http).LiveCatalog);
            var source = new ResourceReference(ResourceProvider.CurseForge, "123");
            var direct = new ResourceCatalogService(http, transport);
            foreach (Func<Task> action in new Func<Task>[]
            {
                () => direct.SearchAsync(new(Text: "old") { Provider = source.Provider }, default),
                () => direct.DetailAsync(new(source.ProjectId) { Sources = [source] }, default),
                () => direct.ReadVersionAsync(new(source.Provider, source.ProjectId, "17", ""), default),
                () => catalog.SearchAsync(new(Text: "old") { Provider = source.Provider }, default),
                () => catalog.DetailAsync(new(source.ProjectId) { Sources = [source] }, default),
                () => catalog.ReadVersionAsync(new(source.Provider, source.ProjectId, "17", ""), default),
                () => catalog.ReadChangelogAsync(new(source, "17"), default),
                () => new CurseForgeResourceCatalog(transport).SearchAsync(new(Text: "old"), default),
            })
            {
                bool disabled = false;
                try { await action(); }
                catch (IOException error) when (error.Message == ResourceCatalogGateway.Unavailable) { disabled = true; }
                AssertTrue(disabled);
            }
            using var icons = new ResourceIconService(http) { ProviderEnabled = transport.ProviderEnabled };
            AssertTrue((await icons.ReadAsync(new("https://media.forgecdn.net/private/1/2/a.png"), default)).Image is null);
            AssertTrue((await icons.ReadAsync(new("https://media.forgecdn.net/avatars/1/2/a.png"), default)).Image is null);
            AssertEqual(0, attempts);
            await CheckResourceIconOptOutAsync();
        }
        finally { Environment.SetEnvironmentVariable(flag, saved); }
    }

    private static async Task CheckResourceIconOptOutAsync()
    {
        bool enabled = true, mirror = false;
        List<string> hosts = [];
        using var http = new HttpClient(new ResourceHttp(request =>
        {
            var uri = request.RequestUri!;
            hosts.Add(uri.IdnHost);
            if (uri.AbsolutePath.Contains("redirect", StringComparison.Ordinal))
                return new(System.Net.HttpStatusCode.Redirect)
                { Headers = { Location = new("https://mod.mcimirror.top/data/redirect/to.png") } };
            return new(System.Net.HttpStatusCode.OK) { Content = new ByteArrayContent(BudgetIcon) };
        }));
        using var icons = new ResourceIconService(http)
        {
            CountryPolicy = new("CN"),
            ProviderEnabled = _ => enabled,
            SourcePriority = () => "mirrors-first",
            MirrorEnabled = () => mirror,
        };
        var known = new ResourceIconQuery(IconUrl("known"));
        AssertTrue((await icons.ReadAsync(known, default)).Image is not null);
        AssertTrue((await icons.ReadAsync(new(IconUrl("redirect")), default)).Image is null);
        AssertEqual("cdn.modrinth.com,cdn.modrinth.com", string.Join(',', hosts));
        enabled = false;
        AssertTrue((await icons.ReadAsync(known, default)).Image is null);
        mirror = true;
        AssertTrue((await icons.ReadAsync(new(IconUrl("unknown")), default)).Image is null);
        var service = new ResourceProviderHttp(http)
        { CountryPolicy = new("CN"), ProviderEnabled = _ => enabled, SourcePriority = () => "mirrors-first" };
        bool rejected = false;
        try { using var response = await service.ReadAsync(ResourceProvider.Modrinth, "search", true, default); }
        catch (IOException) { rejected = true; }
        AssertTrue(rejected);
        AssertEqual(2, hosts.Count);
    }

    private static async ValueTask PublicCatalogChecksPackFiles()
    {
        foreach (var scenario in new[] { "manifest", "cdn-only", "mixed" })
        {
            string root = CreateTempDirectory();
            try
            {
                var (index, files) = DistinctPackIndex();
                string path = Path.Combine(root, scenario == "manifest" ? "pack.zip" : "pack.mrpack");
                if (scenario == "manifest")
                    WriteLocalJar(path, ("manifest.json", """
                        {"manifestType":"minecraftModpack","manifestVersion":1,"name":"Example","version":"1",
                         "minecraft":{"version":"1.20.1","modLoaders":[{"id":"fabric-0.16.9","primary":true}]},
                         "files":[{"projectID":1,"fileID":101,"required":true}],"overrides":"overrides"}
                        """));
                else
                {
                    var links = index["files"]![0]!["downloads"]!.AsArray();
                    if (scenario == "cdn-only") links.Clear();
                    links.Insert(0, "https://edge.forgecdn.net/files/1/2/required.jar");
                    WriteLocalJar(path, ("modrinth.index.json", index.ToJsonString()));
                }
                var preview = await MinecraftModpackArchive.InspectAsync(path);
                int forbidden = 0, requests = 0;
                using var http = new HttpClient(new ResourceHttp(_ => { forbidden++; throw new InvalidOperationException(); }));
                using var fixture = new InstallFixture(PackMetadata(), http: http, connectionFactory: url =>
                {
                    Interlocked.Increment(ref requests);
                    if (url.Contains("forgecdn", StringComparison.Ordinal)) Interlocked.Increment(ref forbidden);
                    return new ServingConnection(files.GetValueOrDefault(url) ?? PayloadFor(url));
                });
                fixture.Install.ResolveMissingModpackFilesAsync = (_, _) => throw new InvalidOperationException("Missing file prompt");
                var installed = await fixture.Install.InstallModpackAsync(new(preview, root));
                AssertEqual(0, forbidden);
                AssertEqual(scenario == "mixed", installed.IsSuccess);
                AssertEqual(installed.IsSuccess, Directory.Exists(Path.Combine(root, "versions", preview.InstanceId)));
                if (!installed.IsSuccess)
                {
                    AssertTrue(installed.Error?.Message.Contains("CurseForge", StringComparison.Ordinal) == true);
                    AssertEqual(0, requests);
                    if (scenario == "manifest") AssertFalse(Directory.Exists(Path.Combine(root, ".nexa-pack-jobs")));
                }
            }
            finally { Directory.Delete(root, true); }
        }
    }
}

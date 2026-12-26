using System.Net;
using System.Text.Json.Nodes;
using Nexa.Services.Composition;
using Nexa.Services.Minecraft.Install;
using Nexa.Services.Resources;

namespace Nexa.Services.Tests;

internal static partial class Program
{
    private const string LiveCard = """
        {"source":"curseforge","id":"123","title":"Live","slug":"test","kind":"mod","author":"sample","downloads":12,
        "description":"Sample","translatedDescription":null,"isLibrary":false,"iconUrl":"https://media.forgecdn.net/avatars/1/2.png",
        "sources":[{"source":"curseforge","id":"123"}]}
        """;
    private const string LiveVersion = """
        {"source":"curseforge","id":"17","projectId":"123","name":"Release","number":"a.jar","channel":"release",
        "games":["1.21.1"],"loaders":["fabric"],"published":"2026-01-01","changelog":"Live notes","dependencies":[],
        "files":[{"name":"a.jar","primary":true,"access":"public","url":"https://edge.forgecdn.net/files/0/17/a.jar",
        "size":8,"sha512":null,"sha1":"bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb"}]}
        """;

    private static HttpResponseMessage LiveReply(string op, string payload)
    {
        var reply = WorkerReply(op, "\"live\":[\"curseforge\"]," + payload, "en", 0);
        reply.Headers.CacheControl = new() { NoStore = true };
        return reply;
    }

    private static void AssertLiveRequest(HttpRequestMessage request)
    {
        AssertEqual("https://api.pcln.top", request.RequestUri!.GetLeftPart(UriPartial.Authority));
        AssertTrue(request.RequestUri.AbsolutePath.StartsWith("/v2/launcher/resources/", StringComparison.Ordinal));
        AssertTrue(request.Headers.CacheControl?.NoStore == true);
        AssertFalse(request.Headers.Contains("x-api-key") || request.Headers.Contains("Cookie") || request.Headers.Authorization is not null);
    }

    private static async Task WorkerLiveCatalogRoutes(WorkerResourceCatalog catalog, HttpClient http, CancellationToken token)
    {
        using var app = ResourceCatalogRuntimeComposer.Compose(catalog);
        AssertTrue(app.Queries.TryResolve(ResourceCatalogContract.Search, out var list));
        AssertTrue(app.Queries.TryResolve(ResourceCatalogContract.Detail, out var detail));
        AssertTrue(app.Queries.TryResolve(ResourceCatalogContract.Changelog, out var log));
        var source = new ResourceReference(ResourceProvider.CurseForge, "123");
        for (int i = 0; i < 2; i++)
        {
            var search = await app.Queries.QueryAsync<ResourceSearchQuery, ResourceSearchResult>(list,
                new(ResourceKind.Mod, "sample", "1.21.1", "fabric") { Refresh = i > 0 }, cancellationToken: token);
            AssertTrue(search.IsSuccess);
            var projects = search.Value!.Projects;
            AssertEqual(2, projects.Count);
            AssertEqual("A short summary", projects.Single(p => p.Id == "ABC123").DisplayDescription);
            var card = projects.Single(p => p.Id == "123");
            AssertEqual(source, card.Sources.Single());
            AssertEqual("CF live summary", card.DisplayDescription);
            var result = await app.Queries.QueryAsync<ResourceDetailQuery, ResourceDetail>(detail,
                new("123", "1.21.1", "fabric") { Sources = [source], Refresh = i > 0 }, cancellationToken: token);
            AssertTrue(result.IsSuccess);
            var version = result.Value!.Versions.Single();
            AssertEqual("a.jar", version.File!.Name);
            AssertEqual("17", version.Id);
            AssertEqual("12", version.Dependencies.Single().ProjectId);
            var change = await app.Queries.QueryAsync<ResourceChangelogQuery, ResourceChangelog>(log,
                new(source, version.Id), cancellationToken: token);
            AssertEqual("release notes", change.Value!.Text);
        }
        string root = CreateTempDirectory();
        try
        {
            string path = Path.Combine(root, "test.zip");
            WriteLocalJar(path, ("manifest.json", """
                {"manifestVersion":1,"manifestType":"minecraftModpack","name":"Fixture","version":"1",
                "minecraft":{"version":"1.20.1","modLoaders":[{"id":"fabric-0.16.9","primary":true}]},
                "files":[{"projectID":123,"fileID":17,"required":true}],"overrides":"overrides"}
                """));
            var pack = await MinecraftModpackArchive.InspectAsync(path, token);
            int downloads = 0;
            using var fixture = new InstallFixture(PackMetadata(), http: http, liveCatalog: true, connectionFactory: url =>
            {
                if (url == "https://edge.forgecdn.net/files/0/17/a.jar")
                {
                    Interlocked.Increment(ref downloads);
                    return new ServingConnection("SECOND!!"u8.ToArray());
                }
                return new ServingConnection(PayloadFor(url));
            });
            var installed = await fixture.Install.InstallModpackAsync(new(pack, root), token);
            AssertTrue(installed.IsSuccess, installed.Error?.Message ?? "Synthetic pack did not install.");
            AssertEqual(1, downloads);
            AssertEqual("SECOND!!", await File.ReadAllTextAsync(Path.Combine(installed.Value!.InstanceDirectory, "mods", "a.jar"), token));
        }
        finally { Directory.Delete(root, true); }
        Console.WriteLine("PASS Worker live preview through Host, selected file, dependencies and verified synthetic pack.");
    }

    private static async Task CheckMcimDownloadAuthorizationAsync()
    {
        var project = McimProject(306612);
        project["name"] = "Fabric API";
        project["downloadCount"] = 12345;
        var file = McimFile(306612, 1007, "addon.jar");
        file["dependencies"] = new JsonArray();
        file["fileDate"] = "2026-01-01T12:00:00Z";
        using var http = new HttpClient(new McimInstallHandler((route, _) => route switch
        {
            "mods/306612" => McimReply(project.DeepClone()),
            "mods/306612/files/1007" => McimReply(file.DeepClone()),
            _ => throw new InvalidOperationException("Unexpected MCIM request."),
        }));
        var catalog = new CurseForgeResourceCatalog(new(http));
        var command = new ResourceDownloadCommand(ResourceProvider.CurseForge, "306612", "1007", "");
        async Task<string?> Resolve() => (await catalog.ReadVersionAsync(command, default))?.File?.Url;

        const string path = "/files/1/7/addon.jar";
        var original = new Uri("https://mod.mcimirror.top" + path);
        AssertEqual(original.AbsoluteUri, await Resolve());
        file["allowModDistribution"] = false;
        AssertTrue(await Resolve() is null);
        file["allowModDistribution"] = null;
        AssertTrue(await Resolve() is null);
        file["allowModDistribution"] = true;
        project["allowModDistribution"] = false;
        AssertTrue(await Resolve() is null);
        project["allowModDistribution"] = true;
        var hashes = file["hashes"]!.AsArray();
        hashes.Add((JsonNode)new JsonObject { ["algo"] = 1, ["value"] = "bad" });
        AssertTrue(await Resolve() is null);
        hashes.RemoveAt(hashes.Count - 1);
        foreach (string invalid in new[] { "https://media.forgecdn.net" + path, "https://edge.forgecdn.net.invalid" + path,
            "https://edge.forgecdn.net/files/1/8/addon.jar", "https://mod.mcimirror.top" + path,
            "https://edge.forgecdn.net" + path + "?ttl=10", "http://edge.forgecdn.net" + path })
        {
            file["downloadUrl"] = invalid;
            AssertTrue(await Resolve() is null);
        }
        file["downloadUrl"] = "https://mediafilez.forgecdn.net" + path;
        AssertEqual("https://mediafilez.forgecdn.net" + path, await Resolve());
        ResourceCatalogGateway.CheckFileRedirect(original, new("https://mcim-files.pysio.online" + path));
        foreach (string blocked in new[] { "https://mcim-files.pysio.online.invalid" + path,
            "https://mcim-files.pysio.online/files/1/7/other.jar", "https://mcim-files.pysio.online" + path + "?ttl=10" })
        {
            bool rejected = false;
            try { ResourceCatalogGateway.CheckFileRedirect(original, new(blocked)); }
            catch (InvalidDataException) { rejected = true; }
            AssertTrue(rejected);
        }
    }

    private static async ValueTask WorkerLiveMetadataBoundaries()
    {
        await CheckMcimDownloadAuthorizationAsync();
        string body = LiveVersion;
        bool noStore = true, live = true;
        long? expiry = 0;
        int calls = 0;
        using var client = new HttpClient(new ResourceHttp(request =>
        {
            AssertLiveRequest(request);
            calls++;
            var reply = WorkerReply("version", (live ? "\"live\":[\"curseforge\"]," : "") + "\"version\":" + body, "en", expiry);
            if (noStore) reply.Headers.CacheControl = new() { NoStore = true };
            return reply;
        }));
        var worker = new WorkerResourceCatalog(new(client, "obsolete"), () => "en");
        var command = new ResourceDownloadCommand(ResourceProvider.CurseForge, "123", "17", "");
        for (int i = 0; i < 2; i++) AssertEqual("a.jar", (await worker.ReadVersionAsync(command, default))!.File!.Name);
        AssertEqual(2, calls);
        foreach (string scenario in new[] { "cached", "marker", "header", "mixed", "wrong-project", "wrong-file", "signed", "dot", "escaped", "digest", "foreign" })
        {
            expiry = scenario is "cached" or "mixed" ? null : 0;
            live = scenario is not ("marker" or "mixed");
            noStore = scenario != "header";
            body = scenario switch
            {
                "wrong-project" => LiveVersion.Replace("\"123\"", "\"456\"", StringComparison.Ordinal),
                "wrong-file" => LiveVersion.Replace("/a.jar", "/b.jar", StringComparison.Ordinal),
                "signed" => LiveVersion.Replace("/a.jar", "/a.jar?token=temp", StringComparison.Ordinal),
                "dot" => LiveVersion.Replace("/a.jar", "/ignored/%2e%2e/a.jar", StringComparison.Ordinal),
                "escaped" => LiveVersion.Replace("/a.jar", "/a%2ejar", StringComparison.Ordinal),
                "digest" => LiveVersion.Replace(new string('b', 40), "abc", StringComparison.Ordinal),
                "foreign" => LiveVersion.Replace("edge.forgecdn.net", "another.example", StringComparison.Ordinal),
                _ => LiveVersion
            };
            bool rejected = false;
            try { await worker.ReadVersionAsync(command, default); }
            catch (InvalidDataException) { rejected = true; }
            AssertTrue(rejected);
        }
        int previous = calls;
        using var restricted = new HttpClient(new ResourceHttp(request =>
        {
            AssertTrue(request.RequestUri!.Query.Contains("source=modrinth", StringComparison.Ordinal));
            return WorkerReply("search", "\"page\":0,\"projects\":[" + WorkerCard + "],\"total\":1,\"hasMore\":false", "en");
        }));
        var allowed = new WorkerResourceCatalog(new(restricted) { ProviderEnabled = p => p == ResourceProvider.Modrinth }, () => "en");
        AssertEqual("ABC123", (await allowed.SearchAsync(new(Text: "test"), default)).Projects.Single().Id);
        bool disabled = false;
        try { await allowed.ReadVersionAsync(command, default); }
        catch (IOException) { disabled = true; }
        AssertTrue(disabled);
        try { await worker.ReadVersionAsync(new(ResourceProvider.CurseForge, "", "17", ""), default); }
        catch (ArgumentException) { }
        AssertEqual(previous, calls);
    }
}

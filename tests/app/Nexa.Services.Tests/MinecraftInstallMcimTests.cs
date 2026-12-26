using System.Net;
using System.Text.Json.Nodes;
using Nexa.Services.Minecraft.Install;

namespace Nexa.Services.Tests;

internal static partial class Program
{
    private sealed class McimInstallHandler(Func<string, JsonObject?, HttpResponseMessage> reply) : HttpMessageHandler
    {
        internal readonly System.Collections.Concurrent.ConcurrentQueue<string> Requests = new();
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var uri = request.RequestUri!;
            Requests.Enqueue(uri.Host + uri.PathAndQuery);
            AssertEqual("https", uri.Scheme);
            AssertFalse(request.Headers.Contains("x-api-key") || request.Headers.Contains("Cookie")
                || request.Headers.Authorization is not null);
            if (uri.Host == "api.pcln.top")
            {
                AssertEqual(HttpMethod.Get, request.Method);
                AssertTrue(request.Headers.CacheControl?.NoStore == true);
                string project = uri.PathAndQuery switch
                {
                    "/v2/launcher/resources/detail?modrinth=P7dR8mSH&game=1.20.1&loader=fabric&lang=en&translate=0" => "P7dR8mSH",
                    "/v2/launcher/resources/detail?modrinth=qvIfYCYJ&game=1.20.1&loader=quilt&lang=en&translate=0" => "qvIfYCYJ",
                    _ => throw new InvalidOperationException("Unexpected add-on catalog request."),
                };
                return WorkerReply("detail", $$"""
                    "project":{"source":"modrinth","id":"{{project}}","kind":"mod"},"versions":[]
                    """, "en");
            }
            AssertEqual("mod.mcimirror.top", uri.Host);
            if (uri.AbsolutePath.StartsWith("/files/", StringComparison.Ordinal)) return reply(uri.AbsolutePath, null);
            const string prefix = "/curseforge/v1/";
            AssertTrue(uri.AbsolutePath.StartsWith(prefix, StringComparison.Ordinal));
            AssertTrue(request.Headers.CacheControl?.NoStore == true);
            JsonObject? body = request.Content is null ? null : JsonNode.Parse(await request.Content.ReadAsStringAsync(token))!.AsObject();
            AssertEqual(body is null ? HttpMethod.Get : HttpMethod.Post, request.Method);
            return reply(uri.PathAndQuery[prefix.Length..], body);
        }
    }

    private static HttpResponseMessage McimReply(JsonNode data, int offset = 0, int total = 0)
    {
        JsonObject response = new() { ["data"] = data };
        if (total > 0) response["pagination"] = new JsonObject { ["index"] = offset, ["totalCount"] = total };
        return new(HttpStatusCode.OK) { Content = new StringContent(response.ToJsonString()) };
    }

    private static JsonObject McimProject(int id, bool allowed = true, int type = 6) => new()
    {
        ["id"] = id,
        ["gameId"] = 432,
        ["isAvailable"] = true,
        ["classId"] = type,
        ["slug"] = "fixture",
        ["allowModDistribution"] = allowed,
    };

    private static JsonObject McimFile(int project, int id, string name, string loader = "Fabric", string game = "1.20.1") => new()
    {
        ["id"] = id,
        ["gameId"] = 432,
        ["modId"] = project,
        ["isAvailable"] = true,
        ["fileName"] = name,
        ["fileLength"] = 8,
        ["releaseType"] = 1,
        ["downloadUrl"] = FormattableString.Invariant($"https://edge.forgecdn.net/files/{id / 1000}/{id % 1000}/{name}"),
        ["hashes"] = new JsonArray(new JsonObject { ["algo"] = 2, ["value"] = new string('d', 32) },
            new JsonObject { ["algo"] = 1, ["value"] = Sha1Hex("SECOND!!") }),
        ["gameVersions"] = new JsonArray("Client", game, loader, "Server"),
    };

    private static async Task<MinecraftModpackPreview> McimPack(string root)
    {
        string archive = Path.Combine(root, "mcim.zip");
        WriteLocalJar(archive, ("manifest.json", """
            {"manifestVersion":1,"manifestType":"minecraftModpack","name":"MCIM","version":"1",
             "minecraft":{"version":"1.20.1","modLoaders":[{"id":"fabric-0.16.9","primary":true}]},
             "files":[{"projectID":11,"fileID":1001,"required":true},{"projectID":12,"fileID":1002,"required":true},
                      {"projectID":13,"fileID":1003,"required":false}],"overrides":"overrides"}
            """));
        return await MinecraftModpackArchive.InspectAsync(archive);
    }

    private static async ValueTask McimPackKeepsVerifiedFilesAndManualChoice()
    {
        foreach (var scenario in new[] { "denied", "no-url", "wrong-project", "bad-hash", "duplicate", "retry", "corrupt" })
        {
            string root = CreateTempDirectory();
            try
            {
                var preview = await McimPack(root);
                int downloads = 0, prompts = 0;
                var handler = new McimInstallHandler((path, body) =>
                {
                    bool projects = path == "mods";
                    AssertTrue(projects || path == "mods/files");
                    var ids = body![projects ? "modIds" : "fileIds"]!.AsArray().Select(id => id!.GetValue<int>()).ToArray();
                    int[] expected = projects ? prompts == 0 ? [11, 12] : [12] : prompts == 0 ? [1001, 1002] : [1002];
                    AssertTrue(ids.SequenceEqual(expected));
                    var restricted = McimFile(12, 1002, "manual.jar");
                    restricted["hashes"]![1]!["value"] = Sha1Hex("MANUAL!!");
                    if (scenario == "no-url") restricted["downloadUrl"] = null;
                    if (scenario == "wrong-project") restricted["modId"] = 11;
                    if (scenario == "bad-hash") restricted["hashes"]![1]!["value"] = "bad";
                    var rows = new JsonArray();
                    if (projects)
                    {
                        rows.Add((JsonNode)McimProject(12, scenario is not ("denied" or "retry" or "corrupt")));
                        if (prompts == 0) rows.Add((JsonNode)McimProject(11));
                    }
                    else
                    {
                        rows.Add((JsonNode)restricted);
                        if (scenario == "duplicate") rows.Add(restricted.DeepClone());
                        if (prompts == 0) rows.Add((JsonNode)McimFile(11, 1001, "available.jar"));
                    }
                    return McimReply(rows);
                });
                using var http = new HttpClient(handler);
                using var fixture = new InstallFixture(PackMetadata(), http: http, isMcimEnabled: () => true, connectionFactory: url =>
                {
                    if (!url.Contains("mcimirror", StringComparison.Ordinal)) return new ServingConnection(PayloadFor(url));
                    AssertEqual("https://mod.mcimirror.top/files/1/1/available.jar", url);
                    Interlocked.Increment(ref downloads);
                    return new ServingConnection(scenario == "corrupt" ? "CHANGED!"u8.ToArray() : "SECOND!!"u8.ToArray());
                });
                fixture.Install.ResolveMissingModpackFilesAsync = (issues, _) =>
                {
                    AssertEqual(1, ++prompts);
                    AssertEqual(1, issues.Total);
                    var manual = issues.Files.Single(file => file.ProjectId == 12);
                    AssertEqual(1002L, manual.FileId);
                    if (scenario != "retry") return Task.FromResult(ModpackFileDecision.InstallAnyway);
                    AssertEqual("https://www.curseforge.com/minecraft/mc-mods/fixture/files/1002", manual.ProjectPage);
                    Directory.CreateDirectory(Path.Combine(root, "CurseForge"));
                    File.WriteAllText(Path.Combine(root, "CurseForge", "manual.jar"), "MANUAL!!");
                    return Task.FromResult(ModpackFileDecision.Retry);
                };
                var result = await fixture.Install.InstallModpackAsync(new(preview, root));
                string installed = Path.Combine(root, "versions", preview.InstanceId);
                if (scenario == "corrupt")
                {
                    // A bad payload is a failed verification, never a user-skippable absence.
                    AssertFalse(result.IsSuccess);
                    AssertFalse(Directory.Exists(installed));
                    AssertTrue(downloads > 0);
                    AssertEqual(0, prompts);
                    continue;
                }
                if (!result.IsSuccess) throw new InvalidOperationException(scenario + ": " + result.Error?.Message);
                AssertEqual(1, prompts);
                AssertTrue(downloads > 0);
                AssertEqual(scenario == "retry" ? 4 : 2, handler.Requests.Count);
                AssertTrue(File.Exists(Path.Combine(installed, "mods", "available.jar")));
                AssertEqual(scenario == "retry", File.Exists(Path.Combine(installed, "mods", "manual.jar")));
                AssertEqual(scenario != "retry", File.Exists(Path.Combine(installed, "Nexa", "ModpackMissingFiles.txt")));
                AssertFalse(Directory.EnumerateFiles(root, "*.json", SearchOption.AllDirectories)
                    .Any(file => File.ReadAllText(file).Contains("mcimirror.top", StringComparison.Ordinal)));
            }
            finally { Directory.Delete(root, true); }
        }
    }

    private static async ValueTask McimPackBoundsFallbackAndHonorsPreference()
    {
        foreach (var scenario in new[] { "off", "partial", "rate-limit" })
        {
            string root = CreateTempDirectory();
            try
            {
                var preview = await McimPack(root);
                var handler = new McimInstallHandler((path, _) => path switch
                {
                    "mods" when scenario == "rate-limit" => new(HttpStatusCode.TooManyRequests),
                    "mods" => McimReply(new JsonArray(McimProject(11))),
                    "mods/12" => McimReply(McimProject(12, type: 12)),
                    "mods/files" => new(HttpStatusCode.MethodNotAllowed),
                    "mods/11/files/1001" => McimReply(McimFile(11, 1001, "available.jar")),
                    "mods/12/files/1002" => McimReply(McimFile(12, 1002, "texture.zip")),
                    _ => throw new InvalidOperationException(path),
                });
                using var http = new HttpClient(handler);
                int prompts = 0;
                using var fixture = new InstallFixture(PackMetadata(), http: http, countryPolicy: new("CN"),
                    isMcimEnabled: () => scenario != "off", connectionFactory: url =>
                        new ServingConnection(url.Contains("mcimirror", StringComparison.Ordinal) ? "SECOND!!"u8.ToArray() : PayloadFor(url)));
                fixture.Install.ResolveMissingModpackFilesAsync = (issues, _) =>
                {
                    AssertEqual("rate-limit", scenario);
                    AssertEqual(2, issues.Total);
                    AssertEqual(1, ++prompts);
                    return Task.FromResult(ModpackFileDecision.InstallAnyway);
                };
                var result = await fixture.Install.InstallModpackAsync(new(preview, root));
                AssertEqual(scenario != "off", result.IsSuccess);
                AssertEqual(scenario == "rate-limit" ? 1 : 0, prompts);
                AssertEqual(scenario switch { "off" => 0, "partial" => 5, _ => 1 }, handler.Requests.Count);
                string installed = Path.Combine(root, "versions", preview.InstanceId);
                AssertEqual(scenario == "partial", File.Exists(Path.Combine(installed, "mods", "available.jar")));
                AssertEqual(scenario == "partial", File.Exists(Path.Combine(installed, "resourcepacks", "texture.zip")));
            }
            finally { Directory.Delete(root, true); }
        }
        bool rejected = false;
        try { MinecraftModpackArchive.DownloadUrl("https://mod.mcimirror.top/files/1/1/forged.jar"); }
        catch (InvalidDataException) { rejected = true; }
        AssertTrue(rejected);
    }

    private static async ValueTask McimAddonsCheckProjectLoaderAndGame()
    {
        foreach (var (loader, project, kind, region) in new[]
        {
            (InstallLoader.FabricApi, 306612, 4, "US"), (InstallLoader.Qsl, 634179, 5, "CN"),
            (InstallLoader.OptiFabric, 322385, 4, "HK"),
        })
        {
            bool mirror = true, allowed = true;
            string label = kind == 4 ? "Fabric" : "Quilt";
            byte[] jar = OptiFabricFixtureHandler.Bridge();
            string files = FormattableString.Invariant($"mods/{project}/files?gameVersion=1.20.1&modLoaderType={kind}&pageSize=50&index=");
            var handler = new McimInstallHandler((route, _) =>
            {
                if (route == FormattableString.Invariant($"mods/{project}")) return McimReply(McimProject(project, allowed));
                if (route == files + "0")
                {
                    var invalid = McimFile(project, 1004, "no-url.jar", label); invalid["downloadUrl"] = null;
                    var malformed = McimFile(project, 1005, "unknown.jar", label); malformed["hashes"] = new JsonArray();
                    var removed = McimFile(project, 1006, "removed.jar", label); removed["isAvailable"] = false;
                    return McimReply(new JsonArray(McimFile(project, 1001, "other.jar", label, "1.21.1"),
                        McimFile(project, 1002, "forge.jar", "Forge"), McimFile(99, 1003, "wrong.jar", label),
                        invalid, malformed, removed), total: 7);
                }
                if (route == files + "6")
                {
                    var selected = McimFile(project, 1007, "addon.jar", label);
                    if (loader == InstallLoader.OptiFabric)
                    {
                        selected["fileLength"] = jar.Length;
                        selected["hashes"]![1]!["value"] = Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(jar));
                    }
                    return McimReply(new JsonArray(selected), offset: 6, total: 7);
                }
                AssertEqual(InstallLoader.OptiFabric, loader);
                AssertEqual("/files/1/7/addon.jar", route);
                return new(HttpStatusCode.OK) { Content = new ByteArrayContent(jar) };
            });
            using var http = new HttpClient(handler);
            var source = new HttpInstallCatalogSource(http, regionalPolicy: new(region)) { IsMcimEnabled = () => mirror };
            var match = (await source.GetLoadersAsync(loader, "1.20.1", default)).Single();
            AssertTrue(match.Warning is null);
            AssertEqual(loader == InstallLoader.OptiFabric ? "1.14.3" : "addon", match.Id);
            AssertEqual("CurseForge", match.Downloads!.Single().Source);
            AssertEqual("https://mod.mcimirror.top/files/1/7/addon.jar", match.Downloads!.Single().Url.AbsoluteUri);
            if (loader == InstallLoader.OptiFabric) AssertEqual(">=0.8.0", match.FabricRequirement);
            allowed = false;
            AssertEqual(0, (await source.GetLoadersAsync(loader, "1.20.1", default)).Count);
            int before = handler.Requests.Count;
            mirror = false;
            AssertEqual(0, (await source.GetLoadersAsync(loader, "1.20.1", default)).Count);
            AssertEqual(loader == InstallLoader.OptiFabric ? 0 : 1, handler.Requests.Count - before);
            AssertTrue(handler.Requests.Skip(before).All(path => path.StartsWith(
                "api.pcln.top/v2/launcher/resources/detail?modrinth=", StringComparison.Ordinal)));
        }
    }

    private static async ValueTask McimAddonRevalidatesBeforeTransfer()
    {
        string root = CreateTempDirectory();
        try
        {
            bool allowed = true;
            int transfers = 0;
            var handler = new McimInstallHandler((route, _) => route switch
            {
                "mods/306612" => McimReply(McimProject(306612, allowed)),
                "mods/306612/files?gameVersion=1.20.1&modLoaderType=4&pageSize=50&index=0" =>
                    McimReply(new JsonArray(McimFile(306612, 1007, "addon.jar"))),
                _ => throw new InvalidOperationException(route),
            });
            using var http = new HttpClient(handler);
            var source = new HttpInstallCatalogSource(http, regionalPolicy: new("DE")) { IsMcimEnabled = () => true };
            var selected = (await source.GetLoadersAsync(InstallLoader.FabricApi, "1.20.1", default)).Single();
            var command = new MinecraftInstallCommand(root, "1.20.1", InstallLoader.Fabric, "0.16.9",
                [new(InstallLoader.FabricApi, selected.Id, selected.Downloads)], "Checked")
            { InheritVanilla = false };
            var job = Guid.NewGuid();
            string stage = Path.Combine(root, ".nexa-install-jobs", job.ToString("N"));
            await InstallTaskJournal.CreateAsync(stage, command, default);
            AssertFalse(Directory.EnumerateFiles(stage, "*.json", SearchOption.AllDirectories)
                .Any(file => File.ReadAllText(file).Contains("mcimirror.top", StringComparison.Ordinal)));
            foreach (bool permit in new[] { false, true })
            {
                allowed = permit;
                using var fixture = new InstallFixture(PackMetadata(), source, http: http, isMcimEnabled: () => true, connectionFactory: url =>
                {
                    if (!url.EndsWith("/addon.jar", StringComparison.Ordinal)) return new ServingConnection(PayloadFor(url));
                    AssertEqual("https://mod.mcimirror.top/files/1/7/addon.jar", url);
                    Interlocked.Increment(ref transfers);
                    return new ServingConnection("SECOND!!"u8.ToArray());
                });
                bool rejected = false;
                try { await fixture.Install.ResumeInstallationAsync(root, job, newInstallation: true); }
                catch (InvalidOperationException error) when (error.Message.Contains("没有可用的下载信息", StringComparison.Ordinal)) { rejected = true; }
                AssertEqual(!permit, rejected);
                AssertEqual(permit ? 1 : 0, transfers);
            }
            AssertEqual("SECOND!!", File.ReadAllText(Path.Combine(root, "versions", "Checked", "mods", "addon.jar")));
        }
        finally { Directory.Delete(root, true); }
    }
}

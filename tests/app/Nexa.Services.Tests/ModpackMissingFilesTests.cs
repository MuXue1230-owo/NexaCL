using System.Net;
using System.Text.Json.Nodes;
using Nexa.Services.Downloads;
using Nexa.Services.Minecraft.Install;
using Nexa.Services.Settings;

namespace Nexa.Services.Tests;

internal static partial class Program
{
    private static async ValueTask ModpackResumesVerifiedLoader()
    {
        foreach (string mode in new[] { "intact", "changed", "missing", "forged" })
        {
            string root = CreateTempDirectory();
            try
            {
                var (index, data) = DistinctPackIndex();
                index["dependencies"] = new JsonObject { ["minecraft"] = "1.20.1", ["forge"] = "47.4.0" };
                string archive = Path.Combine(root, "interrupted.mrpack");
                WriteLocalJar(archive, ("modrinth.index.json", index.ToJsonString()));
                var preview = await MinecraftModpackArchive.InspectAsync(archive);
                var first = new FixtureLoaderInstaller();
                using var cancel = new CancellationTokenSource();
                using (var setup = new InstallFixture(PackMetadata(), loaderInstaller: first, connectionFactory: url =>
                    data.ContainsKey(url) ? new CancelPackConnection(cancel) : new ServingConnection(PayloadFor(url))))
                {
                    var result = await setup.Install.InstallModpackAsync(new(preview, root), cancel.Token);
                    AssertFalse(result.IsSuccess);
                    AssertTrue(first.CalledLoader == InstallLoader.Forge);
                    AssertTrue(cancel.IsCancellationRequested);
                }
                string stage = Directory.GetDirectories(Path.Combine(root, ".nexa-pack-jobs")).Single();
                string scratch = Path.Combine(stage, "game", "versions", preview.InstanceId);
                string profile = Path.Combine(scratch, preview.InstanceId + ".json");
                string expected = await File.ReadAllTextAsync(profile);
                string receipt = Path.Combine(stage, "game-files.json");
                AssertTrue(File.Exists(receipt));
                File.WriteAllText(Path.Combine(scratch, "extra.jar"), "unapproved");
                if (mode == "changed") File.WriteAllText(profile, new string('x', expected.Length));
                if (mode == "missing") File.Delete(profile);
                if (mode == "forged") File.WriteAllText(receipt, "[]");
                var retry = new FixtureLoaderInstaller();
                using var resumed = new InstallFixture(PackMetadata(), loaderInstaller: retry, connectionFactory: url =>
                    new ServingConnection(data.GetValueOrDefault(url) ?? PayloadFor(url)));
                var records = await MinecraftInstallService.ListRecoveryRecordsAsync(new([root]), default);
                var job = records.Value!.Items.Single();
                var recovered = await resumed.Install.ApplyRecoveryRecordAsync(new(root, job.Identity, job.Revision, false), default);
                string instance = Path.Combine(root, "versions", preview.InstanceId);
                AssertEqual(mode != "forged", recovered.IsSuccess);
                AssertEqual(recovered.IsSuccess, Directory.Exists(instance));
                AssertEqual(mode is "changed" or "missing", retry.CalledLoader.HasValue);
                if (!recovered.IsSuccess) continue;
                AssertFalse(File.Exists(Path.Combine(instance, "extra.jar")));
                AssertEqual(expected, await File.ReadAllTextAsync(Path.Combine(instance, preview.InstanceId + ".json")));
                AssertTrue(File.Exists(Path.Combine(instance, "mods", "required.jar")));
            }
            finally { Directory.Delete(root, true); }
        }
    }

    private static async ValueTask ModpackRetryRetiresEmptyJavaScratch()
    {
        string stage = CreateTempDirectory();
        try
        {
            var jobs = Directory.CreateDirectory(Path.Combine(stage, "runtime", ".nexa-java-jobs"));
            string abandoned = Path.Combine(jobs.FullName, Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path.Combine(abandoned, "payload", "bin"));
            File.WriteAllText(Path.Combine(abandoned, "intent.json"), "unverified");
            Directory.CreateDirectory(Path.Combine(jobs.FullName, Guid.NewGuid().ToString("N")));
            var userFolder = Directory.CreateDirectory(Path.Combine(stage, "versions", "test", "mods"));
            await InstallRecoveredScratch.ResetAsync(stage, default);
            AssertFalse(Directory.EnumerateDirectories(jobs.FullName).Any());
            AssertTrue(Directory.Exists(userFolder.FullName));
        }
        finally { Directory.Delete(stage, true); }
    }

    private static async ValueTask ModpackOnlyRetriesOutstandingFiles()
    {
        foreach (string scenario in new[] { "retry", "anyway", "cancel", "corrupt", "no-consent" })
        {
            string root = CreateTempDirectory();
            try
            {
                var (index, data) = DistinctPackIndex();
                string archive = Path.Combine(root, "files.mrpack");
                WriteLocalJar(archive, ("modrinth.index.json", index.ToJsonString()), ("overrides/options.txt", "kept"));
                var preview = await MinecraftModpackArchive.InspectAsync(archive);
                var (_, settings) = PolicyFixture();
                AssertTrue(settings.Set(new("network.file-retry", SettingsLayer.Global, new(SettingsOverrideMode.Custom, "false"))).IsSuccess);
                int attempts = 0, other = 0, prompts = 0;
                IDownloadConnection Connection(string url)
                {
                    if (!data.TryGetValue(url, out var payload)) return new ServingConnection(PayloadFor(url));
                    if (url.EndsWith("/required.jar", StringComparison.Ordinal))
                    {
                        if (Interlocked.Increment(ref attempts) == 1)
                            return scenario == "corrupt" ? new ServingConnection(new byte[payload.Length]) : new FlakyConnection();
                    }
                    else Interlocked.Increment(ref other);
                    return new ServingConnection(payload);
                }
                using var fixture = new InstallFixture(PackMetadata(), settingsPolicy: settings, connectionFactory: Connection);
                string instance = Path.Combine(root, "versions", preview.InstanceId);
                fixture.Install.ResolveMissingModpackFilesAsync = (request, _) =>
                {
                    prompts++;
                    AssertEqual(1, other);
                    AssertFalse(Directory.Exists(instance));
                    AssertEqual(1, request.Total);
                    AssertEqual("mods/required.jar", request.Files.Single().FileName);
                    return Task.FromResult(scenario switch
                    {
                        "retry" => ModpackFileDecision.Retry,
                        "cancel" => ModpackFileDecision.Cancel,
                        "no-consent" => ModpackFileDecision.NotInteractive,
                        _ => ModpackFileDecision.InstallAnyway,
                    });
                };
                var result = await fixture.Install.InstallModpackAsync(new(preview, root, true));
                AssertEqual(scenario == "corrupt" ? 0 : 1, prompts);
                AssertEqual(scenario is "retry" or "anyway", result.IsSuccess);
                AssertEqual(result.IsSuccess, Directory.Exists(instance));
                if (!result.IsSuccess) continue;
                AssertEqual(1, other);
                AssertEqual(scenario == "retry" ? 2 : 1, attempts);
                AssertEqual("kept", File.ReadAllText(Path.Combine(instance, "options.txt")));
                AssertTrue(File.Exists(Path.Combine(instance, "mods", "optional.jar")));
                AssertEqual(scenario == "retry", File.Exists(Path.Combine(instance, "mods", "required.jar")));
                string report = Path.Combine(instance, "Nexa", "ModpackMissingFiles.txt");
                AssertEqual(scenario == "anyway", File.Exists(report));
                if (File.Exists(report)) AssertTrue(File.ReadAllText(report).Contains("mods/required.jar", StringComparison.Ordinal));
                AssertFalse(Directory.EnumerateFiles(instance, "*.PCLDownloading", SearchOption.AllDirectories).Any());
            }
            finally { Directory.Delete(root, true); }
        }
    }

    private static async ValueTask ModpackCurseForgeMissingSources()
    {
        foreach (string scenario in new[] { "manual", "wrong-file", "unavailable", "offline", "identity", "outage", "outage-cancel", "outage-anyway" })
        {
            string root = CreateTempDirectory();
            try
            {
                var manifest = new JsonObject
                {
                    ["manifestVersion"] = 1,
                    ["manifestType"] = "minecraftModpack",
                    ["name"] = "Recovery",
                    ["version"] = "1",
                    ["minecraft"] = new JsonObject { ["version"] = "1.20.1", ["modLoaders"] = new JsonArray(new JsonObject { ["id"] = "fabric-0.16.9", ["primary"] = true }) },
                    ["files"] = new JsonArray(new JsonObject { ["projectID"] = 1, ["fileID"] = 101, ["required"] = true },
                        new JsonObject { ["projectID"] = 2, ["fileID"] = 102, ["required"] = true }),
                    ["overrides"] = "overrides",
                };
                string path = Path.Combine(root, "pack.zip");
                WriteLocalJar(path, ("manifest.json", manifest.ToJsonString()), ("overrides/PCL/Setup.ini", "ignored"), ("overrides/config/PCL/setting", "kept"));
                var preview = await MinecraftModpackArchive.InspectAsync(path);
                var handler = new MissingCurseFiles(scenario);
                using var http = new HttpClient(handler);
                int prompts = 0, available = 0;
                using var fixture = new InstallFixture(PackMetadata(), http: http, packagedCurseForgeApiKey: "fixture", connectionFactory: url =>
                {
                    // The cache coalesces equal hash/length pairs, regardless of URL.
                    // Keep this independent payload distinct during concurrent outage recovery.
                    if (url.EndsWith("/available.jar", StringComparison.Ordinal))
                    {
                        Interlocked.Increment(ref available);
                        return new ServingConnection("SECOND!!"u8.ToArray());
                    }
                    if (!url.EndsWith(".jar", StringComparison.Ordinal) || !url.Contains("forgecdn", StringComparison.Ordinal))
                        Interlocked.Increment(ref handler.GameDownloads);
                    return new ServingConnection(PayloadFor(url));
                });
                fixture.Install.ResolveMissingModpackFilesAsync = (request, _) =>
                {
                    prompts++;
                    if (scenario.StartsWith("outage", StringComparison.Ordinal))
                    {
                        AssertEqual(0, available);
                        AssertEqual(1, prompts);
                        AssertEqual(2, request.Files.Count);
                        AssertTrue(request.Files.All(file => file.Reason.Contains("522", StringComparison.Ordinal)));
                        AssertEqual(4, handler.BulkCalls);
                        AssertEqual(0, handler.SingleCalls);
                        AssertEqual(0, handler.GameDownloads);
                        handler.BackOnline = true;
                        return Task.FromResult(scenario switch
                        {
                            "outage-cancel" => ModpackFileDecision.Cancel,
                            "outage-anyway" => ModpackFileDecision.InstallAnyway,
                            _ => ModpackFileDecision.Retry,
                        });
                    }
                    AssertEqual(1, available);
                    AssertEqual(101L, request.Files.Single().FileId);
                    AssertEqual(1L, request.Files.Single().ProjectId);
                    if (scenario == "unavailable")
                    {
                        AssertTrue(request.Files.Single().ProjectPage is null);
                        AssertTrue(request.Files.Single().Reason.Contains("不可用", StringComparison.Ordinal));
                        return Task.FromResult(ModpackFileDecision.InstallAnyway);
                    }
                    if (scenario == "offline") handler.BackOnline = true;
                    else
                    {
                        AssertEqual("https://www.curseforge.com/minecraft/mc-mods/example/files/101", request.Files.Single().ProjectPage);
                        Directory.CreateDirectory(Path.Combine(root, "CurseForge"));
                        File.WriteAllText(Path.Combine(root, "CurseForge", "example.jar"), scenario == "wrong-file" ? "MODBAD!" : "MODJAR!");
                    }
                    if (prompts > 1) throw new InvalidOperationException("The installer lost the file selection.");
                    return Task.FromResult(ModpackFileDecision.Retry);
                };
                var result = await fixture.Install.InstallModpackAsync(new(preview, root));
                AssertEqual(scenario != "identity" ? 1 : 0, prompts);
                AssertEqual(scenario is not ("identity" or "wrong-file" or "outage-cancel"), result.IsSuccess);
                string instance = Path.Combine(root, "versions", preview.InstanceId);
                AssertEqual(result.IsSuccess, Directory.Exists(instance));
                if (!result.IsSuccess) continue;
                if (scenario == "outage-anyway")
                {
                    AssertEqual(0, available);
                    AssertTrue(File.ReadAllText(Path.Combine(instance, "Nexa", "ModpackMissingFiles.txt")).Contains("522", StringComparison.Ordinal));
                    continue;
                }
                AssertEqual(1, available);
                AssertFalse(Directory.Exists(Path.Combine(instance, "PCL")));
                AssertTrue(File.Exists(Path.Combine(instance, "config", "PCL", "setting")));
                AssertEqual("SECOND!!", File.ReadAllText(Path.Combine(instance, "mods", "available.jar")));
                AssertEqual(scenario != "unavailable", File.Exists(Path.Combine(instance, "mods", "example.jar")));
                if (scenario == "unavailable")
                    AssertTrue(File.ReadAllText(Path.Combine(instance, "Nexa", "ModpackMissingFiles.txt")).Contains("example.jar", StringComparison.Ordinal));
            }
            finally { Directory.Delete(root, true); }
        }
    }

    private sealed class MissingCurseFiles(string scenario) : HttpMessageHandler
    {
        public bool BackOnline { get; set; }
        public int BulkCalls, SingleCalls, GameDownloads;
        private JsonObject FileRow(int project) => new()
        {
            ["id"] = project + 100,
            ["modId"] = scenario == "identity" && project == 1 ? 3 : project,
            ["fileName"] = project == 1 ? "example.jar" : "available.jar",
            ["fileLength"] = project == 1 ? 7 : 8,
            ["isAvailable"] = project == 2 || scenario != "unavailable",
            ["downloadUrl"] = project == 2 ? "https://edge.forgecdn.net/files/1/2/available.jar"
                : BackOnline ? "https://edge.forgecdn.net/files/1/1/example.jar" : null,
            ["hashes"] = new JsonArray(new JsonObject { ["algo"] = 1, ["value"] = Sha1Hex(project == 1 ? "MODJAR!" : "SECOND!!") }),
        };
        private static JsonObject Project(int id) => new() { ["id"] = id, ["slug"] = "example", ["classId"] = 6, ["allowModDistribution"] = false };

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string path = request.RequestUri!.AbsolutePath;
            if (scenario.StartsWith("outage", StringComparison.Ordinal) && !BackOnline)
            {
                if (request.Method == HttpMethod.Post) Interlocked.Increment(ref BulkCalls);
                else Interlocked.Increment(ref SingleCalls);
                return Task.FromResult(new HttpResponseMessage((HttpStatusCode)522));
            }
            if (request.RequestUri.Host == "api.modrinth.com")
            {
                AssertFalse(request.Headers.Contains("x-api-key"));
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}") });
            }
            if (path.EndsWith("/files/101", StringComparison.Ordinal) && !BackOnline)
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadGateway));
            JsonNode data = path switch
            {
                "/v1/mods/files" when scenario == "offline" => new JsonArray(FileRow(2)),
                "/v1/mods/files" => new JsonArray(FileRow(2), FileRow(1)),
                "/v1/mods" => new JsonArray(Project(1), Project(2)),
                "/v1/mods/1/files/101" => FileRow(1),
                "/v1/mods/1" => Project(1),
                _ => throw new InvalidOperationException("Unexpected endpoint " + path),
            };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            { Content = new StringContent(new JsonObject { ["data"] = data }.ToJsonString()) });
        }
    }
}

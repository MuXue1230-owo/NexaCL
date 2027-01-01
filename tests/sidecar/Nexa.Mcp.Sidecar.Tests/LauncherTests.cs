using System.Diagnostics;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Nexa.Services.Accounts;
using Nexa.Services.Composition;
using Nexa.Services.Composition.Sidecars;
using Nexa.Services.Foundation;
using Nexa.Services.Minecraft;
using Nexa.Services.Minecraft.Install;
using Nexa.Services.Resources;
using Nexa.Services.Settings;
using Nexa.Sidecar.Protocol;
using Nexa.Sidecar.Transport;
using Nexa.Xsr.Runtime;

namespace Nexa.Mcp.Sidecar.Tests;

internal static partial class Program
{
    private static async Task IntegrationAsync(string root, string? executable, CancellationToken ct)
    {
        var game = Path.Combine(root, "本地 游戏");
        foreach (var id in new[] { "1.20.1", "1.21.1" })
        {
            var version = Directory.CreateDirectory(Path.Combine(game, "versions", id));
            var manifest = new JsonObject { ["id"] = id, ["mainClass"] = "example.Main", ["type"] = "release" };
            if (id == "1.21.1")
            {
                manifest["_minecraftVersion"] = id;
                manifest["mainClass"] = "net.fabricmc.loader.impl.launch.knot.KnotClient";
                manifest["libraries"] = JsonNode.Parse("""[{"name":"net.fabricmc:fabric-loader:0.16.0"}]""");
            }
            File.WriteAllText(Path.Combine(version.FullName, id + ".json"), manifest.ToJsonString());
        }
        var schema = LauncherDefaults.CreateSchema();
        var port = new LauncherSettingsJsonPort(Path.Combine(root, "settings.json"), schema);
        await using var foundation = FoundationComposer.Compose(port, schema, new LaunchProfileFilePort(Path.Combine(root, "profiles.json")));
        var runtime = FoundationRuntimeComposer.Compose(foundation);
        using var library = MinecraftLibraryRuntimeComposer.Compose(foundation, game);
        var caller = new SidecarHostCaller(AssistantUi.Package, Guid.NewGuid());
        var api = new SidecarBusinessApi((source, _) => source == caller);
        api.BindState(foundation.StateStore);
        api.Bind("library", library.Commands, null);
        api.Bind("foundation", runtime.Commands, runtime.Queries);
        var repository = new ResourceFixture();
        using var http = new HttpClient(repository);
        using var installer = new MinecraftInstallService(foundation.Tasks, foundation.Downloads, http: http) { CountryPolicy = new("US") };
        using var instances = new ResourceInstanceService(new(http, ""));
        var mods = new ResourceModInstallService(repository, instances, new(repository, foundation.Downloads, foundation.Tasks, http),
            new(foundation.Tasks, foundation.StateStore, installer), foundation.Tasks);
        repository.Bind(api, instances, mods);
        api.CompleteComposition();

        int prompts = 0, calls = 0;
        bool accept = false;
        SidecarHostRequestClient? wire = null;
        using var requests = wire = new(async (frame, token) =>
        {
            if (frame.MessageType == SidecarMessageType.Cancel) return;
            var input = SidecarDataMessages.DecodeBinaryRequestDetails(frame.Payload.Span);
            Check(input.IsBinary && input.Value.CodecId == SidecarWireCodecs.GeneratedDto, "Non-numeric request.");
            var route = api.Routes.Single(r => r.ContractId == input.ContractId);
            Check(route.Authorize(caller) && route.IsQuery == (frame.MessageType == SidecarMessageType.QueryRequest),
                "Invalid capability or direction.");
            Interlocked.Increment(ref calls);
            var result = await route.Invoke(caller, input.Value, token);
            Check(wire!.TryAcceptReply(new(SidecarProtocol.Version,
                route.IsQuery ? SidecarMessageType.QueryResult : SidecarMessageType.CommandResult, SidecarFrameTraits.Final,
                frame.CorrelationId, SidecarDataMessages.EncodeBinaryResult(result.IsSuccess,
                    result.IsSuccess ? result.Value : new(SidecarWireCodecs.GeneratedDto, []), result.Error?.Code.Value))),
                "Unmatched Host response.");
        });
        wire.Activate(AssistantLink.Required | SidecarFeatures.LargeGeneratedDtos);

        var bookPath = Path.Combine(root, "local", "clients");
        if (executable != null)
        {
            // Simulate a distinct installation so that the CLI uses the real profile resolver, never a live installation.
            var isolated = Path.Combine(root, AssistantUi.Package + ".nsc");
            File.Copy(executable, isolated);
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(isolated, UnixFileMode.UserRead | UnixFileMode.UserExecute);
            executable = isolated;
            bookPath = PairingBook.LocalPath(root);
            Check(!Directory.Exists(Path.GetDirectoryName(bookPath)), "Test profile collision.");
        }
        try { await PeerAsync(bookPath, executable, foundation.StateStore, ct); }
        catch
        {
            if (executable != null && Directory.Exists(Path.GetDirectoryName(bookPath)))
            {
                File.Delete(bookPath);
                Directory.Delete(Path.GetDirectoryName(bookPath)!);
            }
            throw;
        }
        var book = new PairingBook(bookPath);
        book.Reset(true);
        var denied = Configuration(book, Environment.ProcessPath!);
        var broker = new LocalBroker(book, requests, (name, _) =>
        {
            Interlocked.Increment(ref prompts);
            return Task.FromResult(accept && name == "Fixture");
        }, () => Task.CompletedTask, ct);
        try
        {
            await RejectedAsync(denied.Channel, RandomNumberGenerator.GetBytes(32), "Fixture", ct);
            Check(prompts == 0 && calls == 0, "Unknown key prompted or reached Host.");
            await RejectedAsync(denied.Channel, denied.Key, "Fixture", ct);
            Check(prompts == 1 && calls == 0, "Rejected pair reached Host.");
            accept = true;
            var paired = Configuration(book, executable ?? Environment.ProcessPath!);
            await using var live = new AssistantLink(paired.Channel, paired.Key.ToArray());
            var client = await live.ConnectAsync("Fixture", ct);
            Check((await client.Business.ReadStateAsync(ct)).IsSuccess && prompts == 2 && !book.Pending, "First connection.");
            await RejectedAsync(paired.Channel, paired.Key.ToArray(), "Impostor", ct);
            int baseline = calls;
            await IneligibleAsync(paired.Channel, paired.Key, ct);
            Check(prompts == 2 && calls == baseline, "Non-business route reached Host.");
            Console.WriteLine("PASS unknown key, decline, first approval, client identity and business-only binary broker.");
            if (executable != null)
            {
                var start = new ProcessStartInfo(executable)
                {
                    UseShellExecute = false,
                    RedirectStandardInput = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                };
                var config = new LocalConfiguration(executable, paired.Channel, Convert.ToHexStringLower(SHA256.HashData(paired.Key)));
                foreach (var argument in config.Arguments) start.ArgumentList.Add(argument);
                using var process = Process.Start(start) ?? throw new IOException();
                try
                {
                    await ExerciseAsync(process.StandardInput.BaseStream, process.StandardOutput.BaseStream, game, repository, ct);
                    process.StandardInput.Close();
                    await process.WaitForExitAsync(ct);
                    Check(process.ExitCode == 0 && string.IsNullOrEmpty(await process.StandardError.ReadToEndAsync(ct)),
                        "Native adapter emitted diagnostics or exited abnormally.");
                }
                finally { if (!process.HasExited) process.Kill(); }
            }
            else
            {
                string pipeName = "nexa-test-" + Guid.NewGuid().ToString("N");
                using var pipe = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                using var other = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
                var acceptPipe = pipe.WaitForConnectionAsync(ct);
                await other.ConnectAsync(ct);
                await acceptPipe;
                await using var second = new AssistantLink(paired.Channel, paired.Key.ToArray());
                using var server = new McpServer(pipe, pipe, second);
                var running = server.RunAsync(ct);
                try { await ExerciseAsync(other, other, game, repository, ct); }
                finally { other.Dispose(); }
                await running;
            }
            Check(prompts == 2, "Existing grant prompted again.");
            Check(foundation.SettingsPolicy.Read(new()).Value.Values.Single(v => v.Key == "network.provider-mirror").Value.Value == "false",
                "Settings did not change on the Host.");
            Check(Directory.Exists(Path.Combine(game, "versions", "test-copy")), "Clone missing on disk.");
            Console.WriteLine("PASS settings verified at Host, clone verified on disk, repeated connection without repeated prompts.");
        }
        finally
        {
            await broker.DisposeAsync();
            book.Reset(false);
            if (executable != null) Directory.Delete(Path.GetDirectoryName(bookPath)!);
        }
    }

    private static async Task RejectedAsync(Guid channel, byte[] key, string name, CancellationToken ct)
    {
        await using var link = new AssistantLink(channel, key);
        try { await link.ConnectAsync(name, ct); throw new InvalidOperationException("Untrusted client connected."); }
        catch (UnauthorizedAccessException) { }
    }

    private static async Task IneligibleAsync(Guid channel, byte[] key, CancellationToken ct)
    {
        using var pipe = new NamedPipeClientStream(".", LocalProof.Pipe(channel), PipeDirection.InOut,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await pipe.ConnectAsync(ct);
        await LocalProof.ConnectAsync(pipe, channel, key, "Fixture", ct);
        using var transport = new SidecarFrameTransport(pipe);
        foreach (uint id in new uint[] { 1, 255, 307, 1535 })
        {
            var frame = new SidecarFrame(SidecarProtocol.Version, SidecarMessageType.CommandRequest, SidecarFrameTraits.None,
                SidecarCorrelationId.Create(), SidecarDataMessages.EncodeBinaryRequest(id, new(SidecarWireCodecs.GeneratedDto, [])));
            await transport.SendAsync(frame, ct);
            var result = await transport.ReceiveAsync(ct);
            Check(!SidecarDataMessages.DecodeBinaryResult(result.Payload.Span).Success, "Forbidden route forwarded.");
        }
    }

    private static async Task ExerciseAsync(Stream input, Stream output, string game, ResourceFixture repository, CancellationToken ct)
    {
        using var reader = new StreamReader(output, Encoding.UTF8, false, leaveOpen: true);
        async Task Send(string line)
        {
            await input.WriteAsync(Encoding.UTF8.GetBytes(line + "\n"), ct);
            await input.FlushAsync(ct);
        }
        async Task<JsonElement> Receive()
        {
            var line = await reader.ReadLineAsync(ct) ?? throw new EndOfStreamException();
            Check(!line.Contains("NEXACL_MCP_KEY", StringComparison.Ordinal), "Unexpected pairing material.");
            return JsonElement.Parse(line);
        }
        int id = 5;
        async Task<JsonElement> Call(string name, JsonObject? args = null, bool failure = false)
        {
            var frame = new JsonObject
            {
                ["jsonrpc"] = "2.0",
                ["id"] = ++id,
                ["method"] = "tools/call",
                ["params"] = new JsonObject { ["name"] = "nexa_" + name, ["arguments"] = args ?? new() }
            };
            await Send(frame.ToJsonString());
            var root = await Receive();
            Check(root.GetProperty("id").GetInt32() == id && root.TryGetProperty("result", out _), "Missing result: " + name);
            var result = root.GetProperty("result");
            var text = result.GetProperty("content")[0].GetProperty("text").GetString()!;
            Check(result.GetProperty("isError").GetBoolean() == failure, "Unexpected outcome: " + name +
                (result.GetProperty("isError").GetBoolean() ? " (" + text + ")" : ""));
            return failure ? default : JsonElement.Parse(text);
        }

        await Send("""{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-11-25","capabilities":{},"clientInfo":{"name":"Fixture","version":"1"}}}""");
        var init = (await Receive()).GetProperty("result");
        Check(init.GetProperty("instructions").GetString()!.Contains("consent", StringComparison.Ordinal), "Missing user consent instructions.");
        await Send("""{"jsonrpc":"2.0","method":"notifications/initialized"}""");
        await Send("""{"jsonrpc":"2.0","id":2,"method":"tools/list"}""");
        Check((await Receive()).GetProperty("result").GetProperty("tools").GetArrayLength() == BusinessTools.Instance.All.Count(), "Tool discovery.");
        await Send("""{"jsonrpc":"2.0","id":3,"method":"server/discover","params":{"_meta":{"io.modelcontextprotocol/protocolVersion":"2026-07-28","io.modelcontextprotocol/clientCapabilities":{}}}}""");
        Check((await Receive()).GetProperty("result").GetProperty("ttlMs").GetInt32() == 0, "Discovery caching.");
        await Send("""{"jsonrpc":"2.0","id":4,"method":"tools/call","params":{"name":"nexa_click"}}""");
        Check((await Receive()).GetProperty("error").GetProperty("code").GetInt32() == -32602, "Unrecognized operation.");
        await Send("""{"jsonrpc":"2.0","id":5,"id":6,"method":"ping"}""");
        Check((await Receive()).GetProperty("error").GetProperty("code").GetInt32() == -32700, "Duplicate field.");
        await Call("accounts_login_start", new() { ["password"] = "placeholder" }, failure: true);
        await Call("minecraft_library_directory", new() { ["path"] = game, ["add"] = true });
        await Call("minecraft_library_refresh");
        var versions = await Call("versions");
        Check(versions.GetProperty("instances").GetArrayLength() == 2, "Installation discovery.");
        await Call("minecraft_library_select", new() { ["rootDirectory"] = game, ["instanceId"] = "1.20.1" });
        versions = await Call("versions");
        Check(versions.GetProperty("selectedInstanceId").GetString() == "1.20.1", "Selection not reflected in service.");
        await Call("minecraft_library_clone", new()
        {
            ["sourceRoot"] = game,
            ["sourceId"] = "1.20.1",
            ["destinationRoot"] = game,
            ["name"] = "test-copy",
            ["expectedRevision"] = versions.GetProperty("revision").GetInt64()
        });
        var mod = new JsonObject
        {
            ["source"] = new JsonObject { ["provider"] = "Modrinth", ["projectId"] = "fixture" },
            ["versionId"] = "fixture1",
            ["instance"] = new JsonObject { ["root"] = game, ["instanceId"] = "1.21.1", ["mirrorFirst"] = false }
        };
        await Call("resources_mod_install", (JsonObject)mod.DeepClone(), failure: true);
        var plan = await Call("resources_mod_plan", new() { ["command"] = mod.DeepClone() });
        mod["expectedPlanFingerprint"] = plan.GetProperty("expectedPlanFingerprint").GetString();
        repository.AddedDependency = true;
        await Call("resources_mod_install", (JsonObject)mod.DeepClone(), failure: true);
        Check(repository.StaleRejected && repository.Downloads == 0, "Plan changed before installation.");
        repository.AddedDependency = false;
        await Call("resources_mod_install", mod);
        repository.VerifyInstalled(game);
        Console.WriteLine("PASS missing review or changed dependencies prevented download, approved mod verified in instance.");
        var settings = await Call("settings_effective_query");
        var change = new JsonObject
        {
            ["expectedRevision"] = settings.GetProperty("revision").GetInt64(),
            ["changes"] = JsonNode.Parse("""[{"key":"network.provider-mirror","layer":"Global","value":{"mode":"Custom","value":"false"}}]""")
        };
        await Call("settings_policy_batch", change);
        await Call("settings_policy_batch", (JsonObject)change.DeepClone(), failure: true);
        Console.WriteLine("PASS MCP discovery, consent instructions, malformed requests, version discovery, selection, clone and stale settings conflict.");
    }
}

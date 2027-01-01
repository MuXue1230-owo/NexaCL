using System.Diagnostics;
using System.Text.Json;
using Nexa.Services.Composition.Sidecars;
using Nexa.Sidecar.Transport;
using Nexa.Xsr;
using Nexa.Xsr.Runtime;
using Nexa.Xsr.State;

namespace Nexa.Mcp.Sidecar.Tests;

internal static partial class Program
{
    // A local MCP client has only the clipboard contents. It never needs to inspect the pairing store.
    private static async Task VerifyCopiedConfigurationAsync(string clipboard, CancellationToken ct)
    {
        var server = JsonElement.Parse(clipboard[clipboard.IndexOf('{')..]).GetProperty("mcpServers").GetProperty("nexacl");
        var info = new ProcessStartInfo(server.GetProperty("command").GetString()!)
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        foreach (var argument in server.GetProperty("args").EnumerateArray()) info.ArgumentList.Add(argument.GetString()!);
        using var process = Process.Start(info) ?? throw new IOException();
        try
        {
            async Task<JsonElement> Exchange(string request)
            {
                await process.StandardInput.WriteLineAsync(request.AsMemory(), ct);
                var line = await process.StandardOutput.ReadLineAsync(ct) ?? throw new EndOfStreamException();
                return JsonElement.Parse(line).GetProperty("result");
            }
            await Exchange("""{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-11-25","capabilities":{},"clientInfo":{"name":"TestClient","version":"1"}}}""");
            await process.StandardInput.WriteLineAsync("""{"jsonrpc":"2.0","method":"notifications/initialized"}""".AsMemory(), ct);
            var list = await Exchange("""{"jsonrpc":"2.0","id":2,"method":"tools/list"}""");
            Check(list.GetProperty("tools").GetArrayLength() == BusinessTools.Instance.All.Count(), "Installed tool list.");
            var status = await Exchange("""{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"nexa_status","arguments":{}}}""");
            Check(!status.GetProperty("isError").GetBoolean(), "Read-only status from copied configuration.");
            process.StandardInput.Close();
            await process.WaitForExitAsync(ct);
            Check(process.ExitCode == 0 && string.IsNullOrEmpty(await process.StandardError.ReadToEndAsync(ct)), "Adapter shutdown.");
        }
        finally { if (!process.HasExited) process.Kill(); }
    }

    // Run the actual Sidecar activation. Only the clipboard and the decision shown to the user are fixtures.
    private static async Task PeerAsync(string bookPath, string? binary, XsrStateStore launcher, CancellationToken ct)
    {
        var book = new PairingBook(bookPath);
        var executable = binary ?? Environment.ProcessPath!;
        var (host, guest) = SidecarLoopbackStream.CreatePair();
        using var transport = new SidecarFrameTransport(guest);
        using var peer = new AssistantPeer(transport, book, executable);
        var id = XsrSemanticId.Parse("ui.test.nxml.modules");
        var builder = new XsrStateStoreBuilder();
        builder.Cell<XsrNxmlModuleSnapshot>(id, "Test");
        var store = builder.Build();
        var state = store.Resolve(id);
        SidecarHostSession? active = null;
        string? copied = null;
        int prompts = 0;
        using var clipboard = new SidecarClipboardApi(_ => active, DispatchObserver.Instance);
        using var binding = clipboard.Bind(new(_ => throw new InvalidOperationException("Unexpected clipboard read."),
            (text, image, _) =>
            {
                Check(text is not null && image == null, "Only text may be copied.");
                copied = text;
                return Task.CompletedTask;
            }));
        var questions = new SidecarConfirmationApi(_ => active, DispatchObserver.Instance, (_, title, message, _) =>
        {
            Check(title.Contains("TestClient", StringComparison.Ordinal) && message.Contains("撤销", StringComparison.Ordinal),
                "Pairing prompt needs client and revocation information.");
            Interlocked.Increment(ref prompts);
            return ValueTask.FromResult(true);
        });
        var business = new SidecarBusinessApi((caller, _) => caller.SessionId == active?.SessionId);
        business.BindState(launcher);
        business.CompleteComposition();
        var effects = new SidecarEffectsApi((caller, _) => caller.SessionId == active?.SessionId);
        XsrQueryRouterBuilder queries = new();
        queries.Register<HostEmptyRequest, HostSettingsDefinitions>(SidecarEffectsRoutes.SettingsDefinitions,
            (_, _) => ValueTask.FromResult(XsrResult.Success(new HostSettingsDefinitions([], "fixture"))));
        effects.Bind("effects", null, queries.Build(DispatchObserver.Instance));
        effects.CompleteComposition();
        bool reset = false, applied = false;
        using var options = new SidecarThemeOptionsApi(_ => active, DispatchObserver.Instance);
        using var optionsBinding = options.Bind(new((_, _) => throw new InvalidOperationException(),
            (input, _) =>
            {
                reset = input.SourceIdentity == "fixture" && input.ExpectedRevision == 19;
                return Task.FromResult(XsrResult.Success());
            }, (_, _) => throw new InvalidOperationException()));
        await using var themes = new SidecarThemeActivationApi(_ => active, DispatchObserver.Instance);
        using var activation = themes.Bind(new((input, preview, _) =>
        {
            applied = !preview && input.SourceIdentity == "fixture" && input.SourceRevision == "rev" && input.ExpectedRevision == 20;
            return Task.FromResult(XsrResult.Success(21L));
        }, (_, _) => throw new InvalidOperationException()));
        using var session = active = new SidecarHostSession(new SidecarConnection(host), AssistantUi.Package)
        {
            NxmlModules = new(store, state, (doc, _) => new(doc.Target, [])),
            HostRequests = new([.. clipboard.Routes, .. questions.Routes, .. business.Routes, .. effects.Routes,
                .. options.Routes, .. themes.Routes])
        };
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var running = peer.RunAsync(stop.Token);
        Task? receiving = null;
        try
        {
            await session.HandshakeAsync(ct);
            await session.AcceptRegistrationAsync(ct);
            await session.AcceptStateSnapshotAsync(ct);
            await session.ActivateAsync(ct);
            receiving = session.RunReceiveLoopAsync(stop.Token).AsTask();
            async Task Command(string name, string? value = null)
            {
                var result = await session.SendCommandAsync(XsrSemanticId.Parse("mcp." + name), value, cancellationToken: ct);
                Check(result.IsSuccess, $"Setup command {name} failed: {result.Error?.Code.Value}");
            }

            Check(!book.Enabled && store.Read<XsrNxmlModuleSnapshot>(state, ct).Value!.Modules.Count == 3,
                "Setup should register without opening a local service.");
            await Command("enable", "true");
            await Command("manual");
            await Command("copy");
            string json = copied ?? throw new InvalidDataException();
            var server = JsonElement.Parse(json).GetProperty("mcpServers").GetProperty("nexacl");
            var args = server.GetProperty("args").EnumerateArray().Select(item => item.GetString()).ToArray();
            Check(server.GetProperty("command").GetString() == executable &&
                args is ["--stdio", "--channel", _, "--profile", _], "Manual configuration fields.");
            var channel = Guid.ParseExact(args[2]!, "N");
            string profile = args[4]!;
            var key = book.ResolveKey(channel, profile);
            await Command("prompt");
            Check(copied != json && copied!.EndsWith(json, StringComparison.Ordinal) &&
                copied.Contains("nexa_status", StringComparison.Ordinal) &&
                !copied.Contains(Convert.ToBase64String(key), StringComparison.Ordinal) &&
                !copied.Contains(Convert.ToHexString(key), StringComparison.OrdinalIgnoreCase) && prompts == 0,
                "Both methods must describe the same unapproved configuration and omit private keys.");
            if (binary != null)
            {
                await VerifyCopiedConfigurationAsync(copied!, ct);
                await VerifyCopiedConfigurationAsync(json, ct);
                Check(prompts == 1, "Two setup options require only one approval.");
                Console.WriteLine("PASS Native stdio from AI prompt alone and reconnect from copied JSON without a private key.");
            }
            await using var connection = new AssistantLink(channel, key);
            var client = await connection.ConnectAsync("TestClient", ct);
            Check((await client.Business.ReadStateAsync(ct)).IsSuccess && prompts == 1 && !book.Pending,
                "Approval must go through the Host.");
            await Command("prompt");
            var second = JsonElement.Parse(copied![copied.IndexOf('{')..]).GetProperty("mcpServers").GetProperty("nexacl");
            string nextId = second.GetProperty("args")[4].GetString()!;
            var pending = book.Lookup(Convert.FromHexString(nextId), "SecondClient");
            Check(nextId != profile && pending != null && book.Pending, "New invitation must be independent.");
            await Command("cancel");
            Check(!book.Pending && book.Channel == channel && !book.Decide(pending!, "SecondClient", true) &&
                new PairingBook(bookPath).Lookup(Convert.FromHexString(nextId), "SecondClient") == null &&
                book.Names.SequenceEqual(["TestClient"]) && prompts == 1 && (await client.Business.ReadStateAsync(ct)).IsSuccess,
                "Invitation cancellation must reject late approval and preserve existing access.");
            if (binary != null) await VerifyCopiedConfigurationAsync(json, ct);
            Console.WriteLine("PASS cancelled another invitation without disconnecting the live client or invalidating its configuration.");
            async Task<ToolReply> Invoke(string name, string args)
            {
                Check(BusinessTools.Instance.TryFind("nexa_" + name, out var tool), name);
                var reply = await connection.CallAsync("TestClient", tool, JsonElement.Parse(args), ct);
                Check(reply.Error == null, $"Optional route {name} was unavailable: {reply.Error}");
                return reply;
            }
            var definitions = await Invoke("settings_definitions_read", "{}");
            Check(definitions.Data!["instanceJavaRuntime"]!.GetValue<string>() == "fixture", "Host effects payload.");
            await Invoke("themes_options_reset", """{"sourceIdentity":"fixture","expectedRevision":19}""");
            await Invoke("themes_activation_commit", """{"sourceIdentity":"fixture","sourceRevision":"rev","expectedRevision":20}""");
            Check(reset && applied, "Optional theme routes did not reach the Host.");
            await Command("revoke");
            Check(book.Enabled && book.Channel != channel && book.Names.Length == 0, "Revoke must rotate channel.");
            try
            {
                book.ResolveKey(channel, profile);
                throw new InvalidDataException("Revoked config is still usable.");
            }
            catch (UnauthorizedAccessException) { }
            try
            {
                Check(!(await client.Business.ReadStateAsync(ct)).IsSuccess, "Revoked active connection still works.");
            }
            catch (Exception error) when (error is ObjectDisposedException or IOException) { }
            await Command("enable", "false");
            Check(!book.Enabled && prompts == 1, "Turning off must forget all grants.");
            await session.DeactivateAsync(ct);
            Console.WriteLine("PASS Sidecar Host activation, manual JSON + AI prompt, first approval, live revoke and disable.");
        }
        finally
        {
            await stop.CancelAsync();
            try { await Task.WhenAll(running, receiving ?? Task.CompletedTask); }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            catch (EndOfStreamException) when (stop.IsCancellationRequested) { }
        }
    }
}

using System.Security.Cryptography;
using System.Text.Json;
using Nexa.Sidecar.Protocol;

namespace Nexa.Mcp.Sidecar.Tests;

internal static partial class Program
{
    private static void Check(bool passed, string description)
    {
        if (!passed) throw new InvalidOperationException(description);
    }

    private static async Task Main(string[] args)
    {
        if (args is ["--export-ui", var folder])
        {
            Directory.CreateDirectory(folder);
            Write(Path.Combine(folder, "declarations.bin"), AssistantUi.Declarations().Select(item => SidecarRegistration.EncodeItem(item)));
            Write(Path.Combine(folder, "states.bin"), AssistantUi.Project(false, false, []).Select((v, i) => AssistantUi.State(i, v)));
            return;
        }
        // The installed NativeAOT process sees the physical app directory. Use the same
        // path for the simulated Host so macOS /var and /private/var identify one test install.
        string temporary = Path.GetTempPath();
        if (OperatingSystem.IsMacOS())
        {
            string current = Path.GetPathRoot(temporary)!;
            foreach (string segment in Path.GetRelativePath(current, temporary).Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
            {
                var directory = new DirectoryInfo(Path.Combine(current, segment));
                current = directory.ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? directory.FullName;
            }
            temporary = current;
        }
        var root = Path.Combine(temporary, "nexa-mcp-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            CheckSchema();
            CheckPairing(Path.Combine(root, "grant", "pairings"));
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            if (args is ["--adapter", _, "--expected-version", var version])
                Check(version == AssistantUi.Version, "Unexpected bundled MCP version.");
            else if (args is not ([] or ["--adapter", _])) throw new ArgumentException("Unexpected test parameters.");
            await IntegrationAsync(root, args.Length != 0 ? Path.GetFullPath(args[1]) : null, deadline.Token);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    private static void Write(string path, IEnumerable<byte[]> entries)
    {
        using var stream = new FileStream(path, FileMode.Create, FileAccess.Write);
        using var writer = new BinaryWriter(stream);
        foreach (var entry in entries) { writer.Write(entry.Length); writer.Write(entry); }
    }

    private static void CheckSchema()
    {
        var tools = BusinessTools.Instance;
        Check(tools.All.Count() >= 90 && tools.All.All(t => tools.Allows(t.Route, t.Query) && !tools.Allows(t.Route, !t.Query)),
            "Every tool needs its own business route and direction.");
        foreach (var denied in new uint[] { 0, 1, 307, 322, 345, 1535, uint.MaxValue })
            Check(!tools.Allows(denied, false) && !tools.Allows(denied, true), "Unapproved Host capability.");
        var byName = tools.All.ToDictionary(t => t.Name, StringComparer.Ordinal);
        var search = ToolInput.Parse(JsonElement.Parse("""{"text":"钠"}"""),
            byName["nexa_resources_catalog_search"].Schema, ToolJson.Default.ResourceSearchQuery);
        Check(search.Text == "钠" && search.MirrorFirst && search.Page == 0 && search.Tag == "" && search.Provider == null,
            "Catalog defaults were lost.");
        var deletion = ToolInput.Parse(JsonElement.Parse("""{"rootDirectory":"root","instanceId":"id"}"""),
            byName["nexa_minecraft_library_delete"].Schema, ToolJson.Default.MinecraftLibraryDeleteCommand);
        Check(deletion.RetainUserData, "Delete must default to retaining personal files.");
        var json = JsonElement.Parse("""{"instanceDirectory":"测试","name":"f.jar","enabled":true,"expectedSize":18,"expectedModifiedUtcTicks":"639210769902250840"}""");
        var mod = ToolInput.Parse(json, byName["nexa_minecraft_instance_mod_set_enabled"].Schema, ToolJson.Default.InstanceModEnabledCommand);
        Check(mod.ExpectedModifiedUtcTicks == 639210769902250840 &&
            JsonSerializer.Serialize(mod, ToolJson.Default.InstanceModEnabledCommand).Contains("\"639210769902250840\"", StringComparison.Ordinal),
            "Ticks did not round-trip through stdio.");
        foreach (var bad in new[] { "{}", """{"provider":0}""", """{"provider":"Offline","password":"deny"}""",
            """{"provider":"ThirdParty"}""", """{"provider":"Offline","username":null}""" })
        {
            try
            {
                ToolInput.Parse(JsonElement.Parse(bad), byName["nexa_accounts_login_start"].Schema, ToolJson.Default.AccountLoginStartCommand);
                throw new InvalidOperationException("Unexpected sign-in input accepted.");
            }
            catch (JsonException) { }
        }
        Check(AssistantUi.Declarations().Count(item => item.Kind == SidecarRegistrationKind.UiModule) == 3,
            "First-run and settings declarations.");
        Console.WriteLine($"PASS {byName.Count} business tools, approved route directions, safe defaults, exact ticks and strict login schema.");
    }

    private sealed class Clock : TimeProvider
    {
        internal DateTimeOffset Now = DateTimeOffset.UnixEpoch;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private static (Guid Channel, byte[] Key) Configuration(PairingBook book, string executable)
    {
        var invite = book.Issue(executable);
        using var doc = JsonDocument.Parse(invite.Json);
        var server = doc.RootElement.GetProperty("mcpServers").GetProperty("nexacl");
        Check(!server.TryGetProperty("env", out _), "Unexpected secret or environment override.");
        Check(server.GetProperty("args").EnumerateArray().Select(a => a.GetString()).SequenceEqual(invite.Arguments),
            "Configuration command line differs from CLI.");
        var key = book.ResolveKey(invite.Channel, invite.Profile);
        Check(!invite.Prompt.Contains(Convert.ToBase64String(key), StringComparison.Ordinal)
            && !invite.Prompt.Contains(Convert.ToHexString(key), StringComparison.OrdinalIgnoreCase)
            && invite.Prompt.EndsWith(invite.Json, StringComparison.Ordinal)
            && invite.Prompt.Contains("保留其他服务器", StringComparison.Ordinal), "The prompt must share the safe manual config.");
        Check(invite == book.Issue(executable), "Switching between manual and assistant setup replaced the invitation.");
        return (invite.Channel, key);
    }

    private static void CheckPairing(string path)
    {
        static void VerifyState(string[] clients, bool waiting)
        {
            var values = AssistantUi.Names.Zip(AssistantUi.Project(true, false, clients, pending: waiting))
                .ToDictionary(x => x.First, x => x.Second);
            Check(values["has.clients"] == (clients.Length > 0 ? "true" : "false") &&
                values["clients"] == string.Join("、", clients) && values["pending"] == (waiting ? "true" : "false"),
                "Pending invitations and approved clients must be separate.");
        }
        VerifyState([], false);
        VerifyState([], true);
        VerifyState(["Fixture"], true);
        VerifyState(["Fixture"], false);
        var clock = new Clock();
        var book = new PairingBook(path, clock);
        Check(!book.Enabled && !File.Exists(path), "First run should be off and leave no state.");
        book.Reset(true);
        byte[] Issue() => SHA256.HashData(Configuration(book, Environment.ProcessPath!).Key);
        var expired = Issue();
        clock.Now += TimeSpan.FromMinutes(9);
        Check(SHA256.HashData(Configuration(book, Environment.ProcessPath!).Key).SequenceEqual(expired) &&
            book.Remaining == TimeSpan.FromMinutes(1) && !book.ForgetExpired(), "Copy must not extend the invitation.");
        clock.Now += TimeSpan.FromMinutes(1);
        Check(book.ForgetExpired() && !book.ForgetExpired(), "Expiry should clear exactly once at the deadline.");
        Check(!book.Pending && book.Lookup(expired, "test") == null, "Stale invitation.");
        var replaced = Issue();
        book.CancelPending();
        var active = Issue();
        Check(book.Lookup(replaced, "test") == null, "Old invitation was not replaced.");
        var grant = book.Lookup(active, "test")!;
        Check(book.Decide(grant, "test", true) && !book.Pending && !book.Decide(grant, "test", true), "Grant replay.");
        var restored = new PairingBook(path, clock);
        Check(restored.Lookup(active, "test") != null && restored.Lookup(active, "other") == null, "Binding or restart failed.");
        var pending = restored.Lookup(SHA256.HashData(Configuration(restored, Environment.ProcessPath!).Key), "other")!;
        restored.Reset(true);
        Check(restored.Lookup(active, "test") == null && !restored.Decide(pending, "other", true) &&
            book.Channel != restored.Channel, "Stale pairing survived revocation.");
        restored.Reset(false);
        Check(!new PairingBook(path).Enabled && !File.Exists(path), "Disable persisted a credential.");
        Console.WriteLine("PASS manual JSON and AI prompt, disabled first run, expiry, replacement, replay, restart, name binding, revocation and disable.");
    }
}

using System.Security.Cryptography;
using Nexa.Services.Composition.Sidecars;
using Nexa.Services.Minecraft.Install;
using Nexa.Sidecar.Protocol;
using Nexa.Xsr;
using Nexa.Xsr.Runtime;

namespace Nexa.Services.Tests;

internal static partial class Program
{
    private static async ValueTask ModpackInboxUsesInstaller()
    {
        string temp = CreateTempDirectory();
        try
        {
            string root = Path.Combine(temp, "game");
            Directory.CreateDirectory(root);
            Guid id = Guid.NewGuid();
            string source = Path.Combine(temp, id.ToString("N") + ".mrpack");
            var index = MrpackIndex();
            index["files"] = new System.Text.Json.Nodes.JsonArray();
            WriteLocalJar(source, ("modrinth.index.json", index.ToJsonString()), ("overrides/mods/test.jar", "MODJAR!"),
                ("overrides/saves/Test/level.dat", "world"));
            byte[] payload = File.ReadAllBytes(source), hash = SHA256.HashData(payload);
            SidecarHostCaller owner = new("fixture", Guid.NewGuid());
            bool switched = false, active = true;
            int attempts = 0;
            var inbox = new SidecarModpackInbox(caller => owner == caller && active, () => root, temp);
            using var fixture = new InstallFixture(PackMetadata());
            XsrQueryRouterBuilder queries = new();
            queries.Register<MinecraftFolderInspectQuery, MinecraftFolderInspection>(MinecraftFolderImportContract.Inspect, async (query, token) =>
            {
                AssertEqual(source, query.Path);
                if (switched) root = Path.Combine(temp, "different");
                return XsrResult.Success(await MinecraftFolderImportService.InspectAsync(query.Path, token));
            });
            XsrCommandRouterBuilder commands = new();
            string? instance = null;
            commands.Register<MinecraftModpackCommand>(MinecraftModpackContract.Install, async (command, token) =>
            {
                attempts++;
                var result = await fixture.Install.InstallModpackAsync(command, token);
                if (!result.IsSuccess) return XsrResult.Failure(result.Error!);
                instance = result.Value!.InstanceDirectory;
                return XsrResult.Success();
            });
            var observer = new RecordingDispatchObserver();
            inbox.Bind(new(commands.Build(observer), queries.Build(observer)));
            SidecarBinaryValue Body(byte[] digest, int length)
            {
                using var stream = new MemoryStream();
                using var writer = new BinaryWriter(stream);
                writer.Write(1U);
                writer.Write(16); writer.Write(id.ToByteArray());
                writer.Write(length); writer.Write(digest.Length); writer.Write(digest);
                return new(SidecarWireCodecs.GeneratedDto, stream.ToArray());
            }
            var valid = Body(hash, payload.Length);
            AssertEqual(64, valid.Length);
            var route = inbox.Route;
            AssertFalse((await route.Invoke(owner with { SessionId = Guid.NewGuid() }, valid, default)).IsSuccess);
            AssertFalse((await route.Invoke(owner, Body(new byte[32], payload.Length), default)).IsSuccess);
            AssertFalse((await route.Invoke(owner, Body(hash, payload.Length - 1), default)).IsSuccess);
            AssertFalse((await route.Invoke(owner, valid, new(true))).IsSuccess);
            switched = true;
            AssertFalse((await route.Invoke(owner, valid, default)).IsSuccess);
            switched = false; root = Path.Combine(temp, "game");
            AssertEqual(0, attempts);
            var imported = await route.Invoke(owner, valid, default);
            AssertTrue(imported.IsSuccess, imported.Error?.Message ?? "Modpack inbox failed");
            AssertEqual(1, attempts);
            string world = Path.Combine(instance!, "saves", "Test", "level.dat");
            AssertEqual("world", File.ReadAllText(world));
            AssertEqual("MODJAR!", File.ReadAllText(Path.Combine(instance!, "mods", "test.jar")));
            File.WriteAllText(world, "user progress");
            AssertFalse((await route.Invoke(owner, valid, default)).IsSuccess);
            AssertEqual("user progress", File.ReadAllText(world));
            active = false;
            AssertFalse(route.Authorize(owner));
        }
        finally { Directory.Delete(temp, true); }
    }
}

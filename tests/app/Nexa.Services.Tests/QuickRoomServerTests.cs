using System.Buffers.Binary;
using System.IO.Compression;
using Nexa.Services.Composition;
using Nexa.Services.Composition.Sidecars;
using Nexa.Services.Minecraft.Management;
using Nexa.Sidecar.Protocol;
using Nexa.Xsr;
using Nexa.Xsr.Runtime;

namespace Nexa.Services.Tests;

internal static partial class Program
{
    private static async ValueTask QuickRoomServerFiles()
    {
        string root = CreateTempDirectory();
        try
        {
            string instance = ResourceInstanceFixture(root), path = Path.Combine(instance, "servers.dat");
            string guard = Path.Combine(instance, ".nexa-quick-room");
            var command = new InstanceRoomServerCommand(instance, Guid.NewGuid(), 42227, false);
            async Task<bool> Run(InstanceRoomServerCommand value) => (await InstanceServerListService.ChangeRoomAsync(value)).IsSuccess;
            AssertFalse(await Run(command with { Port = 80 }));
            AssertFalse(await Run(command with { Port = 65536 }));
            AssertFalse(await Run(command with { LeaseId = Guid.Empty }));
            AssertFalse(await Run(command with { InstanceDirectory = root }));
            AssertTrue(await Run(command));
            try
            {
                var entries = (await InstanceServerListService.ReadAsync(new(instance))).Entries;
                AssertEqual("127.0.0.1:42227", entries.Single().Address);
                AssertTrue(entries.Single().Name.Contains("NexaCL", StringComparison.Ordinal));
                AssertFalse(await Run(command with { LeaseId = Guid.NewGuid() }));
                AssertFalse(await Run(command with { Port = 39994, Remove = true }));
                AssertTrue(await Run(command with { LeaseId = Guid.NewGuid(), Remove = true }));
                AssertTrue(File.Exists(path));
                // Simulate a save in progress. Cleanup must not overwrite it,
                // nor declare success on a subsequent retry without retiring.
                byte[] active = await File.ReadAllBytesAsync(path);
                await File.WriteAllBytesAsync(path, [10, 0]);
                AssertFalse(await Run(command with { Remove = true }));
                AssertTrue((await File.ReadAllBytesAsync(path)).SequenceEqual(new byte[] { 10, 0 }));
                AssertTrue(File.Exists(guard));
                await File.WriteAllBytesAsync(path, active);
            }
            finally { AssertTrue(await Run(command with { Remove = true })); }
            AssertFalse(File.Exists(path) || File.Exists(guard));
            var doc = new ServerNbt(10, "", []);
            doc.Children.Add(new(3, "extra", [0, 0, 0, 7]));
            var list = new ServerNbt(9, "servers", []) { ListType = 10 };
            doc.Children.Add(list);
            var own = new ServerNbt(10, "", []);
            own.SetString("name", "  我的服务器🌠  "); own.SetString("ip", "127.0.0.1:25565");
            own.SetString("icon", "custom"); own.Children.Add(new(1, "acceptTextures", [1]));
            list.Children.Add(own);
            await using (var file = File.Create(path))
            await using (var gzip = new GZipStream(file, CompressionMode.Compress))
                await gzip.WriteAsync(doc.Serialize());
            await File.WriteAllTextAsync(path + "_old", "player backup");
            byte[] original = await File.ReadAllBytesAsync(path);
            AssertFalse(await Run(command with { Port = 25565 }));
            AssertTrue(await Run(command));
            AssertTrue(await Run(command with { Remove = true }));
            AssertTrue((await File.ReadAllBytesAsync(path)).SequenceEqual(original));
            AssertEqual("player backup", await File.ReadAllTextAsync(path + "_old"));
            AssertTrue(await Run(command));
            var read = await InstanceServerListService.ReadAsync(new(instance));
            AssertEqual(2, read.Entries.Count);
            AssertEqual("  我的服务器🌠  ", read.Entries[1].Name);
            var edited = ServerNbt.Parse(await File.ReadAllBytesAsync(path));
            var rows = edited.Children.Single(n => n.Name == "servers").Children;
            rows[0].Children.RemoveAll(tag => tag.Name == "nexaRoom");
            rows[0].SetString("icon", "game refreshed this");
            rows[1].SetString("name", "更改过的名字");
            rows.Add(new(10, "", []));
            rows[^1].SetString("name", "added"); rows[^1].SetString("ip", "example.invalid");
            await File.WriteAllBytesAsync(path, edited.Serialize());
            bool stale = false;
            try { await InstanceServerListService.CommitRoomAsync(path, read.Revision, original, default); }
            catch (InvalidDataException) { stale = true; }
            AssertTrue(stale);
            AssertTrue(await Run(command with { Remove = true }));
            rows.RemoveAt(0);
            AssertTrue((await File.ReadAllBytesAsync(path)).SequenceEqual(edited.Serialize()));
            // Recreate the two files left after an interrupted previous process.
            // An existing loopback port supplied by the player must not match it.
            AssertTrue(await Run(command));
            byte[] interrupted = await File.ReadAllBytesAsync(path);
            AssertTrue(await Run(command with { Remove = true }));
            var previous = new byte[28];
            "NXROOM01"u8.CopyTo(previous);
            command.LeaseId.TryWriteBytes(previous.AsSpan(8, 16));
            BinaryPrimitives.WriteInt32LittleEndian(previous.AsSpan(24), command.Port);
            await File.WriteAllBytesAsync(path, interrupted);
            await File.WriteAllBytesAsync(guard, previous);
            var replacement = command with { LeaseId = Guid.NewGuid(), Port = 42229 };
            AssertTrue(await Run(replacement));
            var recovered = (await InstanceServerListService.ReadAsync(new(instance))).Entries;
            AssertEqual(3, recovered.Count);
            AssertEqual("127.0.0.1:42229", recovered[0].Address);
            AssertEqual("127.0.0.1:25565", recovered[1].Address);
            AssertTrue(await Run(replacement with { Remove = true }));
            AssertFalse(File.Exists(guard));
            AssertTrue((await File.ReadAllBytesAsync(path)).SequenceEqual(edited.Serialize()));
            AssertTrue(await Run(command));
            var playerRenamed = ServerNbt.Parse(await File.ReadAllBytesAsync(path));
            playerRenamed.Children.Single(n => n.Name == "servers").Children[0].SetString("name", "keep me");
            await File.WriteAllBytesAsync(path, playerRenamed.Serialize());
            AssertTrue(await Run(command with { Remove = true }));
            AssertTrue((await File.ReadAllBytesAsync(path)).SequenceEqual(playerRenamed.Serialize()));
            AssertFalse(File.Exists(guard));
            await File.WriteAllTextAsync(guard, "belongs to user");
            AssertFalse(await Run(command));
            AssertEqual("belongs to user", await File.ReadAllTextAsync(guard));
            AssertTrue((await File.ReadAllBytesAsync(path)).SequenceEqual(playerRenamed.Serialize()));
            AssertFalse(Directory.EnumerateFiles(instance, "servers.dat.nexa-*").Any());
        }
        finally { Directory.Delete(root, true); }
    }

    private static async ValueTask QuickRoomSessionBoundary()
    {
        using var lifetime = new CancellationTokenSource();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var owner = new SidecarHostCaller("Nexa.Cloud.Market.Sidecar", Guid.NewGuid());
        var fake = owner with { PackageName = "not-market" };
        string selected = Path.GetFullPath("selected");
        int scans = 0;
        var lan = new RoomLanDiscovery(async (_, token) =>
        {
            scans++;
            if (scans == 1) await Task.Delay(Timeout.Infinite, token);
            return XsrResult.Success(new LanGameDiscoverySnapshot([new("visible", "127.0.0.1:1234")]));
        });
        var pending = lan.DiscoverAsync(new(), timeout.Token).AsTask();
        var history = new List<InstanceRoomServerCommand>();
        var ended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int warnings = 0;
        await using var service = new SidecarRoomServers(_ => lifetime.Token, () => selected, _ => warnings++);
        service.Bind(lan.Pause, (command, _) =>
        {
            history.Add(command);
            if (command.Remove && history.Count == 2) throw new TimeoutException("Simulated lost cleanup acknowledgement");
            if (!command.Remove && command.Port == 32257) selected = Path.GetFullPath("changed-during-write");
            if (command.Remove && command.Port == 32258) ended.TrySetResult();
            return Task.FromResult(XsrResult.Success());
        });
        AssertEqual(5121U, service.Route.ContractId);
        async Task<bool> Send(SidecarHostCaller who, long id, int operation)
        {
            byte[] bytes = new byte[16];
            BinaryPrimitives.WriteUInt32LittleEndian(bytes, 1);
            BinaryPrimitives.WriteInt64LittleEndian(bytes.AsSpan(4), id);
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(12), operation);
            var result = await service.Route.Invoke(who, new(SidecarWireCodecs.GeneratedDto, bytes), timeout.Token);
            return result.IsSuccess && result.Value!.ToArray().SequenceEqual(new byte[] { 1, 0, 0, 0 });
        }
        AssertFalse(service.Route.Authorize(fake));
        AssertFalse(await Send(fake, 1, 0));
        AssertFalse(await Send(owner, 0, 0));
        AssertFalse(await Send(owner, 1, 1234));
        AssertTrue(await Send(owner, 1, -1));
        AssertFalse(await Send(owner, 1, 0));
        AssertTrue(await Send(owner, 2, 0));
        AssertEqual(0, (await pending).Value!.Games.Count);
        AssertEqual(0, (await lan.DiscoverAsync(new(), timeout.Token)).Value!.Games.Count);
        AssertEqual(1, scans);
        AssertFalse(await Send(owner, 2, 25));
        AssertFalse(await Send(owner, 2, 65536));
        AssertTrue(await Send(owner, 2, 32255));
        AssertFalse(await Send(owner, 2, 32256));
        AssertTrue(await Send(owner, 1, -1));
        AssertEqual(1, history.Count);
        AssertFalse(await Send(owner, 2, -1));
        AssertEqual(1, warnings);
        AssertTrue(await Send(owner, 3, 0));
        AssertEqual(3, history.Count);
        AssertEqual(history[0] with { Remove = true }, history[1]);
        AssertEqual(history[1], history[2]);
        AssertFalse(await Send(owner, 3, 32257));
        AssertEqual(history[3] with { Remove = true }, history[4]);
        AssertTrue(await Send(owner, 3, 32258));
        selected = Path.GetFullPath("switched");
        await lifetime.CancelAsync();
        await ended.Task.WaitAsync(timeout.Token);
        AssertEqual(7, history.Count);
        AssertEqual(history[5] with { Remove = true }, history[6]);
        AssertEqual(1, warnings);
        AssertFalse(service.Route.Authorize(owner));
        AssertEqual(1, (await lan.DiscoverAsync(new(), timeout.Token)).Value!.Games.Count);
        AssertEqual(2, scans);
    }
}

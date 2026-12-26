using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using Nexa.Xsr;

namespace Nexa.Services.Minecraft.Management;

public static partial class InstanceServerListService
{
    // A non-shared handle identifies a live owner across launcher processes.
    // The small recovery file contains no server list, credentials or paths.
    private sealed record RoomEntry(Guid Id, int Port)
    {
        internal string Name => "NexaCL · 临时联机 " + Id.ToString("N")[..12];
        internal string Address => "127.0.0.1:" + Port.ToString(CultureInfo.InvariantCulture);
        internal byte[] Encode()
        {
            var bytes = new byte[28];
            "NXROOM01"u8.CopyTo(bytes);
            Id.TryWriteBytes(bytes.AsSpan(8, 16));
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(24), Port);
            return bytes;
        }

        internal static RoomEntry Read(FileStream file)
        {
            Span<byte> bytes = stackalloc byte[28];
            if (file.Length != bytes.Length) throw InvalidRoom();
            file.ReadExactly(bytes);
            var entry = new RoomEntry(new Guid(bytes[8..24]), BinaryPrimitives.ReadInt32LittleEndian(bytes[24..]));
            if (!bytes[..8].SequenceEqual("NXROOM01"u8) || entry.Id == Guid.Empty || entry.Port is < 1024 or > 65535)
                throw InvalidRoom();
            return entry;
        }

        internal bool Retire(ServerNbt list)
        {
            var matches = list.Children.Where(t => t.String("name") == Name && t.String("ip") == Address).ToArray();
            if (matches.Length == 0) return false;
            if (matches.Length != 1 || matches[0].Children.Count(t => t.Name is "name" or "ip") != 2) throw InvalidRoom();
            // Minecraft can rebuild known tags and drop the extra NBT marker.
            // The exact nonce-bearing display name AND IP must still match.
            if (matches[0].Children.Count(t => t.Name == "nexaRoom") > 1 ||
                matches[0].Children.Any(t => t.Name == "nexaRoom") && matches[0].String("nexaRoom") != Id.ToString("N"))
                throw InvalidRoom();
            list.Children.Remove(matches[0]);
            return true;
        }
    }

    private sealed record RoomLease(string Instance, string Path, RoomEntry Entry, FileStream Marker, byte[]? Original, string Written);
    private static readonly ConcurrentDictionary<Guid, RoomLease> Rooms = new();
    private static InvalidDataException InvalidRoom() => new("临时联机条目或恢复标记无效。");

    /// <summary>A dedicated compare-and-replace operation. No arbitrary entries or user fields can be supplied.</summary>
    public static async Task<XsrResult> ChangeRoomAsync(InstanceRoomServerCommand command, CancellationToken token = default)
    {
        try
        {
            if (command.LeaseId == Guid.Empty || command.Port is < 1024 or > 65535 ||
                !Path.IsPathFullyQualified(command.InstanceDirectory)) throw InvalidRoom();
            string instance = Path.TrimEndingDirectorySeparator(Path.GetFullPath(command.InstanceDirectory));
            var versions = Directory.GetParent(instance);
            if (versions?.Name != "versions" || versions.Parent is null || !MinecraftVersionPaths.IsSafeReference(Path.GetFileName(instance)))
                throw InvalidRoom();
            using var gate = await InstanceRecoveryOperationGate.EnterRestoreAsync(versions.Parent.FullName, token).ConfigureAwait(false);
            if (command.Remove)
            {
                if (!Rooms.TryGetValue(command.LeaseId, out var lease)) return XsrResult.Success();
                if (lease.Instance != instance || lease.Entry.Port != command.Port) throw InvalidRoom();
                // A concurrent Minecraft save or a locked file can make removal
                // fail. Keep the original revision and guard until the same
                // authenticated handle retries successfully.
                await RetireRoomAsync(lease, token).ConfigureAwait(false);
                if (Rooms.TryRemove(command.LeaseId, out _)) lease.Marker.Dispose();
            }
            else
            {
                token.ThrowIfCancellationRequested();
                var store = new MinecraftInstanceMetadataStore();
                RecoveryBlobStore.CheckLinks(store.GetMetadataPath(instance));
                var metadata = await store.LoadAsync(instance, token).ConfigureAwait(false);
                string game = metadata.InstanceIsolation ? instance : versions.Parent.FullName;
                if (!Directory.Exists(instance) || !Directory.Exists(game) || Rooms.ContainsKey(command.LeaseId)) throw InvalidRoom();
                await AddRoomAsync(instance, game, new(command.LeaseId, command.Port), token).ConfigureAwait(false);
            }
            return XsrResult.Success();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return XsrResult.Failure(XsrRuntimeErrors.Cancelled()); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or
            InvalidOperationException or ArgumentException or OverflowException or System.Text.Json.JsonException)
        { return XsrResult.Failure(MinecraftErrors.InvalidRequest("无法安全修改临时联机条目，已保留其他服务器。")); }
    }

    private static ServerNbt RoomList(ServerNbt root)
    {
        if (root.Children.Count(t => t.Name == "servers") > 1) throw InvalidRoom();
        var list = List(root);
        if (list.Children.Count > 512 || list.ListType != 10) throw InvalidRoom();
        return list;
    }

    private static async Task AddRoomAsync(string instance, string game, RoomEntry entry, CancellationToken token)
    {
        string path = Path.Combine(game, "servers.dat"), markerPath = Path.Combine(game, ".nexa-quick-room");
        RecoveryBlobStore.CheckLinks(markerPath);
        bool existing = File.Exists(markerPath);
        var marker = new FileStream(markerPath, existing ? FileMode.Open : FileMode.CreateNew, FileAccess.ReadWrite,
            OperatingSystem.IsWindows() ? FileShare.Delete : FileShare.None, 128, FileOptions.WriteThrough);
        bool keep = false, owned = !existing;
        try
        {
            RoomEntry? abandoned = existing ? RoomEntry.Read(marker) : null;
            byte[]? original = null;
            var (revision, root) = await ReadFileAsync(path, token, bytes => original = bytes).ConfigureAwait(false);
            var list = RoomList(root);
            if (abandoned is not null && abandoned.Retire(list))
            {
                // Recover a previous crashed session before reusing its guard.
                original = root.Serialize();
                await CommitRoomAsync(path, revision, original, token).ConfigureAwait(false);
                revision = Convert.ToHexString(SHA256.HashData(original));
            }
            owned = true;
            if (list.Children.Count >= 512 || list.Children.Any(t => t.String("ip") == entry.Address || t.String("name") == entry.Name))
                throw InvalidRoom();
            var server = new ServerNbt(10, "", []);
            server.SetString("name", entry.Name); server.SetString("ip", entry.Address); server.SetString("nexaRoom", entry.Id.ToString("N"));
            list.Children.Insert(0, server);
            byte[] updated = root.Serialize();
            marker.Position = 0;
            marker.Write(entry.Encode());
            marker.Flush(true);
            var lease = new RoomLease(instance, path, entry, marker, original, Convert.ToHexString(SHA256.HashData(updated)));
            owned = false; // Retain the recovery marker if publication is uncertain.
            await CommitRoomAsync(path, revision, updated, token).ConfigureAwait(false);
            keep = Rooms.TryAdd(entry.Id, lease);
            if (!keep) throw InvalidRoom();
        }
        finally
        {
            if (!keep)
            {
                try { if (owned) File.Delete(markerPath); }
                finally { marker.Dispose(); }
            }
        }
    }

    private static async Task RetireRoomAsync(RoomLease lease, CancellationToken token)
    {
        var marker = lease.Marker;
        var (revision, root) = await ReadFileAsync(lease.Path, token).ConfigureAwait(false);
        if (revision == lease.Written)
            await CommitRoomAsync(lease.Path, revision, lease.Original, token).ConfigureAwait(false);
        else if (lease.Entry.Retire(RoomList(root)))
            await CommitRoomAsync(lease.Path, revision, root.Serialize(), token).ConfigureAwait(false);
        RecoveryBlobStore.CheckLinks(marker.Name);
        marker.Position = 0;
        if (RoomEntry.Read(marker) == lease.Entry) File.Delete(marker.Name);
    }

    internal static async Task CommitRoomAsync(string path, string revision, byte[]? content, CancellationToken token)
    {
        RecoveryBlobStore.CheckLinks(path);
        string stage = path + ".nexa-" + Guid.NewGuid().ToString("N"), displaced = stage + ".before";
        try
        {
            if (content is not null)
            {
                await using var file = new FileStream(stage, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920,
                    FileOptions.Asynchronous | FileOptions.WriteThrough);
                await file.WriteAsync(content, token).ConfigureAwait(false);
                file.Flush(true);
            }
            if ((await ReadFileAsync(path, token).ConfigureAwait(false)).Revision != revision) throw InvalidRoom();
            token.ThrowIfCancellationRequested();
            RecoveryBlobStore.CheckLinks(path);
            if (revision == "missing") { if (content is not null) File.Move(stage, path, false); return; }
            if (content is null) File.Move(path, displaced, false);
            else File.Replace(stage, path, displaced, true);
            // The swap produces the actual previous file. Catch an external change
            // between the last read and the swap without touching servers.dat_old.
            string previous;
            await using (var file = new FileStream(displaced, FileMode.Open, FileAccess.Read, FileShare.Read))
                previous = Convert.ToHexString(await SHA256.HashDataAsync(file, CancellationToken.None).ConfigureAwait(false));
            if (previous != revision)
            {
                if (content is null) File.Move(displaced, path, false);
                else
                {
                    string expected = Convert.ToHexString(SHA256.HashData(content));
                    if ((await ReadFileAsync(path, CancellationToken.None).ConfigureAwait(false)).Revision == expected)
                    {
                        // Never throw away a second editor's bytes during rollback.
                        string raced = stage + ".raced";
                        File.Replace(displaced, path, raced, true);
                        if ((await ReadFileAsync(raced, CancellationToken.None).ConfigureAwait(false)).Revision == expected)
                            File.Delete(raced);
                    }
                }
                throw InvalidRoom();
            }
            File.Delete(displaced);
        }
        finally { if (File.Exists(stage)) File.Delete(stage); }
    }
}

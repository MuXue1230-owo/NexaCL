using System.Security.Cryptography;
using System.Text.Json;
using Nexa.Services.Downloads;
using Nexa.Services.Minecraft.Management;
using Nexa.Services.Tasks;

namespace Nexa.Services.Minecraft.Install;

internal sealed partial class ModpackInstallJournal
{
    // A loader installer may have already prepared Java, patched the client and
    // produced thousands of shared files. Capture only its completed output,
    // never the mod downloads, overrides or a request to skip missing files.
    private const string GameReceipt = "game-files.json";

    internal static bool IsPrivatePath(string relative) => relative.Replace('\\', '/').Split('/')
        .Any(part => part is ".task" or ".nexa-install" or ".nexa-java-jobs" or ".nexa-java.lock");

    internal async Task SaveGameAsync(ITaskCenterTask task, CancellationToken token)
    {
        if (File.Exists(Path.Combine(Stage, GameReceipt))) return;
        var files = new List<string>();
        string profile = Command.Pack.InstanceId + ".json", client = Command.Pack.InstanceId + ".jar";
        foreach (string path in Directory.EnumerateFiles(Game, "*", SearchOption.AllDirectories))
        {
            token.ThrowIfCancellationRequested();
            string relative = Path.GetRelativePath(Game, path).Replace('\\', '/');
            if (IsPrivatePath(relative)) continue;
            if (relative.StartsWith("versions/" + Command.Pack.InstanceId + "/", StringComparison.Ordinal)
                && !Nexa.Core.PathIdentity.Comparer.Equals(path, Path.Combine(Instance, profile))
                && !Nexa.Core.PathIdentity.Comparer.Equals(path, Path.Combine(Instance, client))) continue;
            if (files.Count >= 100000) return;
            files.Add(relative);
        }
        if (!files.Contains("versions/" + Command.Pack.InstanceId + "/" + profile)) return;
        var entries = new ModpackPublishedFile[files.Count];
        await CheckGameFilesAsync(files.Count, task, "正在保存游戏和加载器进度", async (index, stop) =>
        {
            string relative = files[index];
            string path = Nexa.Core.PathIdentity.Contained(Game, relative);
            RecoveryBlobStore.CheckLinks(path);
            await using var input = File.OpenRead(path);
            entries[index] = new(relative, input.Length, Convert.ToHexString(await SHA256.HashDataAsync(input, stop).ConfigureAwait(false)));
        }, token).ConfigureAwait(false);
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(entries, ModpackJournalJson.Default.ModpackPublishedFileArray);
        if (bytes.Length <= 16 * 1024 * 1024) await WriteAsync(Stage, GameReceipt, bytes, token).ConfigureAwait(false);
    }

    internal async Task<HashSet<string>?> VerifiedGameAsync(ITaskCenterTask task, CancellationToken token)
    {
        if (!File.Exists(Path.Combine(Stage, GameReceipt))) return null;
        var entries = JsonSerializer.Deserialize(await ReadAsync(Stage, GameReceipt, 16 * 1024 * 1024, token).ConfigureAwait(false),
            ModpackJournalJson.Default.ModpackPublishedFileArray);
        if (entries is not { Length: > 0 and <= 100000 }) throw new InvalidDataException("游戏进度记录无效。");
        var paths = new string[entries.Length];
        var approved = new HashSet<string>(Nexa.Core.PathIdentity.Comparer);
        for (int i = 0; i < entries.Length; i++)
        {
            var entry = entries[i];
            string path = Nexa.Core.PathIdentity.Contained(Game, MinecraftModpackArchive.SafeRelative(entry.Path));
            if (IsPrivatePath(entry.Path) || !approved.Add(path) || entry.Length < 0 || entry.Sha256 is not { Length: 64 })
                throw new InvalidDataException("游戏进度清单无效。");
            paths[i] = path;
        }
        if (!approved.Contains(Path.Combine(Instance, Command.Pack.InstanceId + ".json"))) throw new InvalidDataException("游戏进度缺少版本信息。");
        int changed = 0;
        await CheckGameFilesAsync(entries.Length, task, "正在核对已完成的游戏和加载器文件", async (index, stop) =>
        {
            if (Volatile.Read(ref changed) != 0) return;
            var expected = entries[index];
            string path = paths[index];
            RecoveryBlobStore.CheckLinks(path);
            if (File.Exists(path))
            {
                await using var input = File.OpenRead(path);
                if (input.Length == expected.Length && Convert.ToHexString(await SHA256.HashDataAsync(input, stop).ConfigureAwait(false)) == expected.Sha256)
                    return;
            }
            Interlocked.Exchange(ref changed, 1);
        }, token).ConfigureAwait(false);
        // Missing or changed bytes require a normal rebuild. ResetAsync still
        // admits only items backed by their own original download receipts.
        return changed == 0 ? approved : null;
    }

    private static Task CheckGameFilesAsync(int count, ITaskCenterTask task, string detail,
        Func<int, CancellationToken, ValueTask> check, CancellationToken token)
    {
        int done = 0;
        task.Report("加载器", detail, 0, 0, count, 0);
        return FileBatchProgress.RunAsync(count, async (index, stop) =>
        {
            await check(index, stop).ConfigureAwait(false);
            int current = Interlocked.Increment(ref done);
            if (current % 128 == 0 || current == count) task.Report("加载器", detail, (double)current / count, current, count, 0);
        }, token, concurrency: 4);
    }
}

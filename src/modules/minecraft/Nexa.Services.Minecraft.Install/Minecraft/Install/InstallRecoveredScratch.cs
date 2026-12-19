using Nexa.Services.Minecraft.Management;

namespace Nexa.Services.Minecraft.Install;

internal static class InstallRecoveredScratch
{
    // Rebuild scratch from verified completed downloads. Never certify arbitrary residual files
    // merely because they survived in an approved task's directory.
    internal static async Task ResetAsync(string stage, CancellationToken token, IReadOnlySet<string>? verifiedGame = null)
    {
        RecoveryBlobStore.CheckLinks(stage);
        if (!Directory.Exists(stage)) return;
        string records = Path.Combine(stage, InstallTaskJournal.DirectoryName);
        string javaJobs = Path.Combine(stage, "runtime", ".nexa-java-jobs");
        Stack<string> javaScratch = new();
        Queue<string> directories = new(); directories.Enqueue(stage);
        int entries = 0;
        while (directories.TryDequeue(out var directory))
        {
            RecoveryBlobStore.CheckLinks(directory);
            foreach (string path in Directory.EnumerateFileSystemEntries(directory))
            {
                token.ThrowIfCancellationRequested();
                if (++entries > 200000) throw new InvalidDataException("安装暂存条目过多。");
                RecoveryBlobStore.CheckLinks(path);
                if (Nexa.Core.PathIdentity.Comparer.Equals(path, records)) continue;
                if (Directory.Exists(path))
                {
                    directories.Enqueue(path);
                    if (path.StartsWith(javaJobs + Path.DirectorySeparatorChar, OperatingSystem.IsWindows()
                        ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)) javaScratch.Push(path);
                }
                else if (verifiedGame?.Contains(path) != true && !await RecoveryRecordAuthority.IsAuthorizedFileAsync(path, token).ConfigureAwait(false))
                {
                    RecoveryBlobStore.CheckLinks(path);
                    File.Delete(path);
                }
            }
        }
        // The nested Java install has its own journal. Resetting private scratch discarded
        // its unverified records. Do not leave empty job IDs that would be read as resumable.
        while (javaScratch.TryPop(out var directory))
        {
            token.ThrowIfCancellationRequested();
            RecoveryBlobStore.CheckLinks(directory);
            if (!Directory.EnumerateFileSystemEntries(directory).Any()) Directory.Delete(directory);
        }
    }
}

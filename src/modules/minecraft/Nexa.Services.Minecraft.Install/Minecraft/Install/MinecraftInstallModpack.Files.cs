using System.Security.Cryptography;
using System.Text;
using Nexa.Services.Downloads;
using Nexa.Services.Files;
using Nexa.Services.Minecraft.Management;
using Nexa.Services.Settings;
using Nexa.Services.Tasks;

namespace Nexa.Services.Minecraft.Install;

public sealed partial class MinecraftInstallService
{
    public Func<MinecraftModpackIssues, CancellationToken, Task<ModpackFileDecision>>? ResolveMissingModpackFilesAsync { get; set; }

    private sealed record PackSelection(List<ModpackFile> Files, List<UnresolvedPackFile> Unresolved);

    private async Task<PackSelection> SelectPackFilesAsync(MinecraftModpackCommand command, ModpackPlan plan, HashSet<string> excluded,
        ModpackInstallJournal journal, bool interactive, ITaskCenterTask task, int concurrency, CancellationToken token)
    {
        // A persisted plan from a previous version may contain provider links.
        // The archive already pins exact project/file IDs. Resolve them anew on recovery.
        bool live = plan.CurseFiles.Count > 0;
        var pinned = live ? null : await journal.ReadFilesAsync(token).ConfigureAwait(false);
        var files = pinned?.ToList() ?? plan.Files.Where(f => !f.Optional || command.IncludeOptional && !excluded.Contains("path:" + f.Path)).ToList();
        List<UnresolvedPackFile> unresolved = [];
        if (pinned is null)
        {
            var references = plan.CurseFiles.Where(f => !f.Optional || command.IncludeOptional && !excluded.Contains("cf:" + f.ProjectId));
            files.AddRange(await ResolveCurseForgePackFilesAsync(references, token, interactive ? unresolved : null, task, concurrency).ConfigureAwait(false));
        }
        RestrictPackSources(files);
        ValidatePackSelection(plan, files);
        // Only a complete plan can stand in for the archive on a subsequent process restart.
        if (!live && pinned is null && unresolved.Count == 0) await journal.SaveFilesAsync(files.ToArray(), token).ConfigureAwait(false);
        return new(files, unresolved);
    }

    // Check both fresh and resumed plans. A Modrinth archive can list multiple CDNs per file.
    private void RestrictPackSources(List<ModpackFile> files)
    {
        if (LiveCatalog) return;
        for (int i = 0; i < files.Count; i++)
        {
            var file = files[i];
            if (file.CurseSource is not null)
            {
                if (!CanUseMcim || file.Urls.Any(url => !McimCatalog.IsDownload(new Uri(url), Path.GetFileName(file.Path))))
                    throw new IOException(ResourceCatalogGateway.Unavailable);
                continue;
            }
            if (file.Urls is not { Length: > 0 and <= 16 }) throw new InvalidDataException("整合包下载地址无效。");
            var urls = file.Urls.Where(url => !new Uri(MinecraftModpackArchive.DownloadUrl(url)).IdnHost
                .EndsWith(".forgecdn.net", StringComparison.Ordinal)).ToArray();
            if (urls.Length == 0) throw new IOException(ResourceCatalogGateway.Unavailable);
            if (urls.Length != file.Urls.Length) files[i] = file with { Urls = urls };
        }
    }

    private static void ValidatePackSelection(ModpackPlan plan, List<ModpackFile> files)
    {
        if (files.Count > 100000 || files.Any(file => file.Size is < 0 or > MinecraftModpackArchive.MaxFile)) throw new InvalidDataException("整合包文件大小无效。");
        if (files.Sum(file => file.Size) > MinecraftModpackArchive.MaxExpanded
            || files.Select(file => file.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count() != files.Count)
            throw new InvalidDataException("整合包包含重复文件或总大小超过限制。");
        var references = plan.CurseFiles.ToHashSet();
        foreach (var file in files)
        {
            ValidatePackDestination(file.Path, plan.Preview.InstanceId);
            MinecraftModpackArchive.RequireHash(file.Sha1, 40);
            if (file.Sha512 is not null) MinecraftModpackArchive.RequireHash(file.Sha512, 128);
            if (file.CurseSource is { } reference && (file.Sha512 is not null || !references.Contains(reference)))
                throw new InvalidDataException("整合包文件来源无效。");
            if (file.Urls is not { Length: <= 16 } || file.Urls.Length == 0 && file.CurseSource is null)
                throw new InvalidDataException("整合包下载源无效。");
            foreach (string url in file.Urls) MinecraftModpackArchive.DownloadUrl(url, verifiedCatalog: file.CurseSource is not null);
        }
    }

    private async Task<MinecraftModpackFileIssue[]?> InstallPackFilesAsync(PackSelection selection, ModpackPlan plan,
        ModpackInstallJournal journal, string instance, string root, ArchiveReadBudget expandedBudget, ITaskCenterTask task,
        MinecraftDownloadPolicy policy, Func<MinecraftModpackIssues, CancellationToken, Task<ModpackFileDecision>>? decide, CancellationToken token, bool reviewOnly = false)
    {
        using var http = HttpClientFactory?.Invoke(false) ?? PooledHttpClient.Create(allowAutoRedirect: false);
        http.Timeout = TimeSpan.FromMinutes(5);
        var pending = selection.Files.ToList();
        var unresolved = selection.Unresolved;
        int completed = 0, total = pending.Count + unresolved.Count;
        bool retry = false;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            if (reviewOnly && pending.Count > 0) return [];
            if (pending.Count > 0)
                task.Report(StagePlan[3], $"正在核对并下载整合包文件（{completed}/{total}）", (double)completed / total, completed, total, 0);
            var failed = new MinecraftModpackFileIssue?[pending.Count];
            await FileBatchProgress.RunAsync(pending.Count, async (index, stop) =>
            {
                var file = pending[index];
                stop.ThrowIfCancellationRequested();
                string target = Nexa.Core.PathIdentity.Contained(instance, file.Path);
                bool alreadyPresent = File.Exists(target);
                string? reason = await DownloadPackFileAsync(file, target, root, journal.Stage, http, policy.Retry, retry, stop).ConfigureAwait(false);
                if (reason is not null)
                {
                    failed[index] = new(file.Path, reason, file.CurseSource?.ProjectId ?? 0, file.CurseSource?.FileId ?? 0, file.ProjectPage);
                    if (decide is null) throw new IOException(DescribePackIssue(failed[index]!));
                    return;
                }
                if (!alreadyPresent) await RecoveryRecordAuthority.AuthorizeFileAsync(target, stop).ConfigureAwait(false);
                lock (expandedBudget)
                {
                    expandedBudget.Consume(new FileInfo(target).Length);
                    int done = ++completed;
                    task.Report("附加组件", file.Path, (double)done / total, done, total, 0);
                }
            }, token, policy.Concurrency).ConfigureAwait(false);

            token.ThrowIfCancellationRequested();
            var issues = unresolved.Select(item => item.Issue).Concat(failed.OfType<MinecraftModpackFileIssue>()).ToArray();
            if (issues.Length == 0) return [];
            task.Report("附加组件", $"缺少 {issues.Length} 个文件，等待选择", (double)completed / total, completed, total, 0);
            var request = new MinecraftModpackIssues(plan.Preview.Name, issues.Length, issues.Take(MinecraftModpackIssues.MaxDisplayed).ToArray());
            var answer = decide is null ? ModpackFileDecision.NotInteractive : await decide(request, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            switch (answer)
            {
                case ModpackFileDecision.Cancel: return null;
                case ModpackFileDecision.InstallAnyway: return issues;
                case ModpackFileDecision.Retry:
                    task.Report("附加组件", $"正在重试 {issues.Length} 个缺项", (double)completed / total, completed, total, 0);
                    break;
                default: throw new IOException(DescribePackIssue(issues[0]));
            }

            retry = true;
            pending = pending.Where((_, index) => failed[index] is not null).ToList();
            var liveRetries = pending.Where(file => file.CurseSource is not null).ToArray();
            if (unresolved.Count > 0 || liveRetries.Length > 0)
            {
                var references = unresolved.Select(item => item.Reference).Concat(liveRetries.Select(file => file.CurseSource!)).ToArray();
                pending.RemoveAll(file => file.CurseSource is not null);
                selection.Files.RemoveAll(liveRetries.ToHashSet().Contains);
                unresolved.Clear();
                var resolved = await ResolveCurseForgePackFilesAsync(references, token, unresolved, task, policy.Concurrency).ConfigureAwait(false);
                selection.Files.AddRange(resolved);
                RestrictPackSources(selection.Files);
                ValidatePackSelection(plan, selection.Files);
                pending.AddRange(resolved);
            }
        }
    }

    private async Task<string?> DownloadPackFileAsync(ModpackFile file, string target, string root, string stage, HttpClient http,
        bool autoRetry, bool retry, CancellationToken token)
    {
        RecoveryBlobStore.CheckLinks(target);
        if (File.Exists(target))
        {
            if (await VerifyPackFileAsync(target, file, token).ConfigureAwait(false)) return null;
            throw new InvalidDataException("整合包文件冲突：" + file.Path);
        }
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        if (file.CurseSource is { } reference && (file.Urls.Length == 0 || retry))
        {
            string? manual = await FindManualPackFileAsync(root, file, reference, token).ConfigureAwait(false);
            if (manual is not null)
            {
                await CopyManualPackFileAsync(manual, target, file, token).ConfigureAwait(false);
                if (!await VerifyPackFileAsync(target, file, token).ConfigureAwait(false))
                    throw new InvalidDataException("手动补充的文件校验失败：" + file.Path);
                return null;
            }
            if (file.Urls.Length == 0) return "没有可用的自动下载源，请从 CurseForge 官网补充文件。";
        }

        // Resumable writers keep partial files and may leave auxiliary state. Only move
        // verified payloads into the instance, including when the player accepts gaps.
        string identity = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(file.Path + "\n" + file.Sha1)));
        string scratch = Path.Combine(stage, "transfers", identity);
        RecoveryBlobStore.CheckLinks(scratch);
        Directory.CreateDirectory(Path.GetDirectoryName(scratch)!);
        bool corrupt = false;
        string reason = "下载源暂时不可用。";
        for (int attempt = 0; attempt < (autoRetry ? 2 : 1); attempt++)
        {
            if (attempt > 0) await Task.Delay(FileRetryDelay, token).ConfigureAwait(false);
            foreach (string url in file.Urls)
            {
                if (file.CurseSource is not null && !CanResolveCurseFiles) return ResourceCatalogGateway.Unavailable;
                TryDelete(scratch);
                var request = new DownloadRequest
                {
                    Sources = [url],
                    CacheIdentity = new(file.Sha512 ?? file.Sha1, file.Size > 0 ? file.Size : null),
                    DestinationPath = scratch,
                    ConnectionFactory = source => new PackSizeConnection(_connectionFactory is { } factory ? factory(source) : new PackHttpConnection(http, source), file.Size),
                };
                var transfer = await _downloads.DownloadAsync(request, cancellationToken: token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                if (transfer.Success)
                {
                    if (await VerifyPackFileAsync(scratch, file, token).ConfigureAwait(false))
                    {
                        File.Move(scratch, target);
                        return null;
                    }
                    corrupt = true;
                }
                else
                {
                    foreach (var error in transfer.Errors)
                    {
                        if (error.Failure is not (HttpRequestException or IOException or TimeoutException or OperationCanceledException))
                            throw new InvalidDataException("整合包文件下载失败：" + file.Path, error.Failure);
                        if (error.Failure is HttpRequestException { StatusCode: { } status }) reason = $"下载失败（HTTP {(int)status}）。";
                    }
                }
            }
        }
        if (corrupt) throw new InvalidDataException("整合包文件校验失败：" + file.Path);
        return reason;
    }

    private static async Task PublishPackCacheAsync(ModpackInstallJournal journal, string root, ITaskCenterTask task,
        int concurrency, CancellationToken token)
    {
        // Commit the instance last. Shared files can be reused, but never overwrite
        // an existing different file or expose an incompletely written download.
        var pending = new List<string>();
        string instance = journal.Instance + Path.DirectorySeparatorChar;
        foreach (string source in Directory.EnumerateFiles(journal.Game, "*", SearchOption.AllDirectories))
        {
            token.ThrowIfCancellationRequested();
            if (source.StartsWith(instance, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)) continue;
            string relative = Path.GetRelativePath(journal.Game, source);
            if (!ModpackInstallJournal.IsPrivatePath(relative)) pending.Add(relative);
        }
        int count = pending.Count, done = 0;
        task.Report(StagePlan[3], "正在核对并保存共享游戏文件", 0, 0, count, 0);
        await FileBatchProgress.RunAsync(count, async (index, stop) =>
        {
            string relative = pending[index];
            string source = Nexa.Core.PathIdentity.Contained(journal.Game, relative);
            string target = Nexa.Core.PathIdentity.Contained(root, relative);
            MinecraftModpackArchive.CheckPath(source);
            RecoveryBlobStore.CheckLinks(target);
            if (File.Exists(target))
            {
                if (!await SameFileAsync(source, target, stop).ConfigureAwait(false))
                    throw new IOException("共享文件与整合包依赖冲突，未覆盖：" + relative);
            }
            else
            {
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                MinecraftModpackArchive.CheckPath(Path.GetDirectoryName(target)!);
                string temporary = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    await using (var input = File.OpenRead(source))
                    await using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        await input.CopyToAsync(output, stop).ConfigureAwait(false);
                        await output.FlushAsync(stop).ConfigureAwait(false);
                        output.Flush(flushToDisk: true);
                    }
                    stop.ThrowIfCancellationRequested();
                    File.Move(temporary, target);
                }
                finally { TryDelete(temporary); }
            }
            int current = Interlocked.Increment(ref done);
            if (current % 128 == 0 || current == count)
                task.Report(StagePlan[3], $"已核对共享文件 {current}/{count}", (double)current / count, current, count, 0);
        }, token, Math.Min(concurrency, 4)).ConfigureAwait(false);
    }

    private static string DescribePackIssue(MinecraftModpackFileIssue issue) => issue.ProjectId == 0
        ? issue.FileName + "：" + issue.Reason
        : $"{issue.FileName}（项目 {issue.ProjectId}，文件 {issue.FileId}）：{issue.Reason}";

    private static string PackCompletion(string instance) => File.Exists(Path.Combine(instance, "Nexa", "ModpackMissingFiles.txt"))
        ? "整合包已安装，缺项清单见 Nexa/ModpackMissingFiles.txt。" : "整合包已安装";

    private static async Task WriteMissingFilesAsync(string instance, MinecraftModpackFileIssue[] issues, CancellationToken token)
    {
        string path = Path.Combine(instance, "Nexa", "ModpackMissingFiles.txt");
        RecoveryBlobStore.CheckLinks(path);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await using var output = new StreamWriter(path, false, Encoding.UTF8);
        await output.WriteLineAsync($"安装时缺少 {issues.Length} 个文件，可能导致游戏无法启动或存档内容缺失。").ConfigureAwait(false);
        foreach (var issue in issues)
        {
            token.ThrowIfCancellationRequested();
            // Keep only manifest identifiers and a local reason, never a provider URL or API name.
            await output.WriteLineAsync(issue.ProjectId == 0 ? DescribePackIssue(issue)
                : $"CurseForge（项目 {issue.ProjectId}，文件 {issue.FileId}）：{issue.Reason}").ConfigureAwait(false);
        }
    }
}

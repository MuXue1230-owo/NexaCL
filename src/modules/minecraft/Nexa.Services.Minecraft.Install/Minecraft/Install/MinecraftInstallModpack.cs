using System.IO.Compression;
using System.Security.Cryptography;
using Nexa.Services.Downloads;
using Nexa.Services.Files;
using Nexa.Services.Minecraft.Management;
using Nexa.Services.Settings;
using Nexa.Xsr;

namespace Nexa.Services.Minecraft.Install;

public sealed partial class MinecraftInstallService
{
    public Task<XsrResult<MinecraftInstallResult>> InstallModpackAsync(MinecraftModpackCommand command, CancellationToken token = default) =>
        Task.Run(() => InstallModpackCoreAsync(command, token), token);

    private async Task<XsrResult<MinecraftInstallResult>> InstallModpackCoreAsync(MinecraftModpackCommand command, CancellationToken token, ModpackInstallJournal? saved = null,
        bool preparingUpdate = false, Nexa.Services.Tasks.ITaskCenterTask? parentTask = null,
        Nexa.Services.Tasks.ITaskCenterTask? retryTask = null, string? baseReuseRoot = null, string? baseReuseClientPath = null)
    {
        var execution = RegisterExecution(new(command.RootDirectory, command.Pack.Game, InstanceName: command.Pack.InstanceId), registerRecoveryRoot: !preparingUpdate);
        ModpackInstallJournal? retryJournal = saved;
        using var ownedTask = parentTask is null ? retryTask ?? _tasks.Begin(new("modpack:" + Guid.NewGuid().ToString("N"), "安装 " + command.Pack.Name, StagePlan),
            (retry, cancellation) => InstallModpackCoreAsync(command, cancellation, retryJournal, retryTask: retry,
                baseReuseRoot: baseReuseRoot, baseReuseClientPath: baseReuseClientPath)) : null;
        var task = parentTask ?? ownedTask!;
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, task.CancellationToken, execution.Token);
        token = linked.Token;
        ModpackInstallJournal? journal = saved;
        FileStream? lease = null;
        try
        {
            using var policyStop = CancellationTokenSource.CreateLinkedTokenSource(token, execution.PolicyToken);
            MinecraftDownloadPolicy downloadPolicy = await MinecraftDownloadPolicy.ReadAsync(SettingsPolicies, policyStop.Token).ConfigureAwait(false);
            policyStop.Token.ThrowIfCancellationRequested();
            string root = Nexa.Core.PathIdentity.Normalize(command.RootDirectory);
            using var recoveryOperation = await Management.InstanceRecoveryOperationGate.EnterOperationAsync(root, token).ConfigureAwait(false);
            MinecraftModpackArchive.CheckPath(root);
            if (journal is null && Path.Exists(Nexa.Core.PathIdentity.Contained(root, "versions/" + command.Pack.InstanceId)))
                throw new IOException("此整合包版本已经存在，未覆盖任何文件。");
            if (!CanResolveCurseFiles && journal is null && command.Pack is { Format: "CurseForge", RequiredFiles: > 0 })
                throw new IOException(ResourceCatalogGateway.Unavailable);
            journal ??= await ModpackInstallJournal.CreateAsync(root, command, token).ConfigureAwait(false);
            retryJournal = journal;
            lease = journal.Acquire();
            if (journal.Canceled) throw new InvalidOperationException("整合包安装已取消。");
            if (journal.Complete) return XsrResult.Success(new MinecraftInstallResult(command.Pack.InstanceId, journal.Destination));
            if (journal.TrustVersion < 2) throw new InvalidDataException("旧整合包任务缺少当前下载来源验证，请保留记录或取消，然后重新安装。");
            if (journal.Prepared)
            {
                ReadyExecution(execution, journal.Stage);
                await journal.PublishAsync(token).ConfigureAwait(false);
                if (!preparingUpdate) { task.Complete(PackCompletion(journal.Destination)); Installed?.Invoke(root); }
                return XsrResult.Success(new MinecraftInstallResult(command.Pack.InstanceId, journal.Destination));
            }
            task.Report(StagePlan[0], "正在核对整合包和安装记录", 0, 0, 0, 0);
            string archivePath = journal.Archive;
            if (!File.Exists(archivePath))
            {
                MinecraftModpackArchive.CheckPath(command.Pack.Path);
                if (new FileInfo(command.Pack.Path).Length > MinecraftModpackArchive.MaxArchive) throw new InvalidDataException("整合包过大。");
                await using (var input = File.OpenRead(command.Pack.Path))
                await using (var output = File.Create(archivePath + ".part"))
                {
                    await ArchiveReadBudget.CopyAsync(input, output, input.Length, MinecraftModpackArchive.MaxArchive,
                        new ArchiveReadBudget(MinecraftModpackArchive.MaxArchive), token).ConfigureAwait(false);
                    await output.FlushAsync(token).ConfigureAwait(false); output.Flush(true);
                }
                File.Move(archivePath + ".part", archivePath);
            }
            var plan = await MinecraftModpackArchive.ReadAsync(archivePath, token).ConfigureAwait(false);
            if (!MinecraftModpackArchive.SamePreview(plan.Preview, command.Pack with { Path = archivePath })) throw new InvalidDataException("整合包已变化，请重新拖入。");
            ReadyExecution(execution, journal.Stage);
            var pack = plan.Preview;
            string destination = Nexa.Core.PathIdentity.Contained(root, "versions/" + pack.InstanceId);
            if (Path.Exists(destination)) throw new IOException("此整合包版本已经存在，未覆盖任何文件。");
            string buildRoot = journal.Game;
            var verifiedGame = await journal.VerifiedGameAsync(task, token).ConfigureAwait(false);
            await InstallRecoveredScratch.ResetAsync(buildRoot, token, verifiedGame).ConfigureAwait(false);
            Directory.CreateDirectory(buildRoot);
            var excluded = MinecraftModpackArchive.ValidateSelection(plan, command.ExcludedOptionalFiles);
            var decide = preparingUpdate ? null : ResolveMissingModpackFilesAsync;
            var selection = await SelectPackFilesAsync(command, plan, excluded, journal, decide is not null, task, downloadPolicy.Concurrency, token).ConfigureAwait(false);
            // If the metadata service is down, ask before spending minutes installing
            // the base game and loader. A partial plan still installs all available files.
            var expandedBudget = new ArchiveReadBudget(MinecraftModpackArchive.MaxExpanded);
            MinecraftModpackFileIssue[]? accepted = [];
            if (selection.Files.Count == 0 && selection.Unresolved.Count > 0)
            {
                accepted = await InstallPackFilesAsync(selection, plan, journal, journal.Instance, baseReuseRoot ?? root,
                    expandedBudget, task, downloadPolicy, decide, token, reviewOnly: true).ConfigureAwait(false);
                if (accepted is null) return await CancelMissingAsync().ConfigureAwait(false);
            }
            MinecraftInstallResult installed;
            if (verifiedGame is not null)
            {
                installed = new(pack.InstanceId, journal.Instance);
                task.Report(StagePlan[2], "游戏和加载器已校验，继续安装整合包", 1, verifiedGame.Count, verifiedGame.Count, 0);
            }
            else
            {
                var metadata = new PersistentInstallMetadataSource(buildRoot, _metadata, journal);
                installed = await RunAsync(new(buildRoot, pack.Game, pack.Loader, pack.Build, InstanceName: pack.InstanceId)
                { PreparingEdit = true, ReuseRoot = baseReuseRoot ?? root, ModsRelativeDirectory = "versions/" + pack.InstanceId + "/mods" }, task, token,
                    metadata, deferCompletion: true, reuseClientPath: baseReuseClientPath).ConfigureAwait(false);
                if (!preparingUpdate && pack.Loader is InstallLoader.Forge or InstallLoader.NeoForge)
                    await journal.SaveGameAsync(task, token).ConfigureAwait(false);
            }
            var missing = accepted.Length > 0 ? accepted : await InstallPackFilesAsync(selection, plan, journal, installed.InstanceDirectory, baseReuseRoot ?? root,
                expandedBudget, task, downloadPolicy, decide, token).ConfigureAwait(false);
            if (missing is null) return await CancelMissingAsync().ConfigureAwait(false);
            async Task<XsrResult<MinecraftInstallResult>> CancelMissingAsync()
            {
                await journal.CancelAsync().ConfigureAwait(false);
                task.Canceled();
                return XsrResult.Failure<MinecraftInstallResult>(XsrRuntimeErrors.Cancelled());
            }
            int total = selection.Files.Count + selection.Unresolved.Count;
            task.Report("附加组件", missing.Length == 0 ? "正在写入整合包配置" : $"已跳过 {missing.Length} 个缺项，正在写入配置和缺项清单",
                1, total - missing.Length, total, 0);
            using (var archive = ZipFile.OpenRead(archivePath))
                foreach (var (entry, relative) in plan.Overrides(archive))
                {
                    token.ThrowIfCancellationRequested();
                    if (plan.Preview.OptionalEntries.Any(f => f.Id == "path:" + relative) && (!command.IncludeOptional || excluded.Contains("path:" + relative))) continue;
                    ValidatePackDestination(relative, pack.InstanceId);
                    string target = Nexa.Core.PathIdentity.Contained(installed.InstanceDirectory, relative);
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    await using var output = File.Create(target);
                    await ArchiveReadBudget.CopyEntryAsync(entry, output, MinecraftModpackArchive.MaxFile,
                        expandedBudget, token).ConfigureAwait(false);
                }
            await new MinecraftInstanceMetadataStore().SaveAsync(installed.InstanceDirectory, new()
            { InstanceIsolation = true, Description = pack.Name, ModpackVersion = pack.Version }, token).ConfigureAwait(false);
            await ModpackManagedManifestStore.WriteAsync(installed.InstanceDirectory,
                (await ModpackManagedManifestStore.CaptureAsync(installed.InstanceDirectory, pack, token).ConfigureAwait(false)) with
                { ExcludedOptionalFiles = plan.Preview.OptionalEntries.Where(f => !command.IncludeOptional || excluded.Contains(f.Id)).Select(f => f.Id).ToArray() }, token).ConfigureAwait(false);
            if (missing.Length > 0) await WriteMissingFilesAsync(installed.InstanceDirectory, missing, token).ConfigureAwait(false);
            await PublishPackCacheAsync(journal, root, task, downloadPolicy.Concurrency, token).ConfigureAwait(false);
            task.Report(StagePlan[3], "正在校验并保存版本", 1, total - missing.Length, total, 0);
            await journal.PrepareAsync(token).ConfigureAwait(false);
            await journal.PublishAsync(token).ConfigureAwait(false);
            if (!preparingUpdate) { task.Complete(missing.Length == 0 ? "整合包已安装" : $"整合包已安装，缺少 {missing.Length} 个文件。清单见 Nexa/ModpackMissingFiles.txt。"); Installed?.Invoke(root); }
            return XsrResult.Success(new MinecraftInstallResult(pack.InstanceId, destination));
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested || execution.PolicyToken.IsCancellationRequested)
        {
            if (parentTask is null)
            {
                if (task.CancellationToken.IsCancellationRequested && journal is not null) { await journal.CancelAsync().ConfigureAwait(false); task.Canceled(); }
                else task.Paused();
            }
            return XsrResult.Failure<MinecraftInstallResult>(XsrRuntimeErrors.Cancelled());
        }
        catch (Exception error) when (error is not OutOfMemoryException and not AccessViolationException)
        {
            if (parentTask is null)
            {
                if (journal is not null) _tasks.SetDismissAction(task, journal.DismissAsync);
                task.Fail(error.Message);
            }
            return XsrResult.Failure<MinecraftInstallResult>(MinecraftErrors.InvalidRequest(error.Message));
        }
        finally
        {
            lease?.Dispose();
            FinishExecution(execution);
        }
    }

    private static async Task<string?> FindManualPackFileAsync(string root, ModpackFile file, CurseForgePackFile reference, CancellationToken token)
    {
        // Resolve only a known filename under this game root. Neither an archive nor a journal
        // supplies a local source path. Never search personal folders for matching files.
        if (file.Path.Split('/') is not ["mods" or "resourcepacks" or "shaderpacks", { Length: > 0 } name])
            throw new InvalidDataException("CurseForge 本地文件名无效。");
        string source = Nexa.Core.PathIdentity.Contained(root, "CurseForge/" + name);
        RecoveryBlobStore.CheckLinks(source);
        if (!File.Exists(source)) return null;
        if (!await VerifyPackFileAsync(source, file, token).ConfigureAwait(false))
            throw new InvalidDataException($"CurseForge 文件夹中的 {name} 与整合包要求的文件 {reference.FileId} 不一致。");
        return source;
    }

    private static async Task CopyManualPackFileAsync(string source, string target, ModpackFile file, CancellationToken token)
    {
        RecoveryBlobStore.CheckLinks(source);
        RecoveryBlobStore.CheckLinks(target);
        await using var input = File.OpenRead(source);
        await using var output = File.Create(target);
        await ArchiveReadBudget.CopyAsync(input, output, file.Size, MinecraftModpackArchive.MaxFile,
            new ArchiveReadBudget(file.Size), token).ConfigureAwait(false);
    }

    private static void ValidatePackDestination(string relative, string instance)
    {
        MinecraftModpackArchive.SafeRelative(relative);
        string first = relative.Split('/')[0];
        if (new[] { "Nexa", "PCL", "versions", "libraries", "runtime", instance + ".json", instance + ".jar" }.Contains(first, StringComparer.OrdinalIgnoreCase)
            || first.StartsWith(".nexa", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("整合包试图覆盖启动器管理文件。");
    }
    private static async Task<bool> VerifyPackFileAsync(string path, ModpackFile file, CancellationToken token)
    {
        if (new FileInfo(path).Length != file.Size) return false;
        await using var stream = File.OpenRead(path);
#pragma warning disable CA5350 // Published pack integrity requires SHA-1 in addition to SHA-512.
        if (!Convert.ToHexString(await SHA1.HashDataAsync(stream, token).ConfigureAwait(false)).Equals(file.Sha1, StringComparison.OrdinalIgnoreCase)) return false;
#pragma warning restore CA5350
        if (file.Sha512 is null) return true;
        stream.Position = 0;
        return Convert.ToHexString(await SHA512.HashDataAsync(stream, token).ConfigureAwait(false)).Equals(file.Sha512, StringComparison.OrdinalIgnoreCase);
    }
    private static async Task<bool> SameFileAsync(string left, string right, CancellationToken token)
    {
        if (new FileInfo(left).Length != new FileInfo(right).Length) return false;
        await using var a = File.OpenRead(left);
        await using var b = File.OpenRead(right);
        byte[] hash = await SHA256.HashDataAsync(a, token).ConfigureAwait(false);
        byte[] other = await SHA256.HashDataAsync(b, token).ConfigureAwait(false);
        return hash.AsSpan().SequenceEqual(other);
    }
    private sealed class PackSizeConnection(IDownloadConnection inner, long size) : IDownloadConnection
#if NEXA_NATIVE_SERVICES
        , Nexa.Native.Network.Client.INativeDownloadConnectionDescriptor
#endif
    {
#if NEXA_NATIVE_SERVICES
        public async ValueTask<Nexa.Native.Network.Services.NativeDownloadSource> DescribeDownloadAsync(CancellationToken token = default)
        { var described = inner as Nexa.Native.Network.Client.INativeDownloadConnectionDescriptor ?? throw new NotSupportedException("Undescribed modpack connection."); var source = await described.DescribeDownloadAsync(token).ConfigureAwait(false); return source with { MaximumLength = Math.Min(source.MaximumLength ?? long.MaxValue, size) }; }
#endif
        private long _received;
        public async ValueTask<DownloadConnectionInfo> StartAsync(long beginOffset, CancellationToken cancellationToken = default)
        {
            var info = await inner.StartAsync(beginOffset, cancellationToken).ConfigureAwait(false);
            _received = info.BeginOffset;
            if (info.Length > size) throw new InvalidDataException("下载大小超过整合包声明。");
            return info;
        }
        public async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            int read = await inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            if ((_received += read) > size) throw new InvalidDataException("下载内容超过整合包声明。");
            return read;
        }
        public ValueTask StopAsync(CancellationToken cancellationToken = default) => inner.StopAsync(cancellationToken);
    }
    private sealed class PackHttpConnection(HttpClient client, string url) : IDownloadConnection
#if NEXA_NATIVE_SERVICES
        , Nexa.Native.Network.Client.INativeDownloadConnectionDescriptor
#endif
    {
#if NEXA_NATIVE_SERVICES
        public async ValueTask<Nexa.Native.Network.Services.NativeDownloadSource> DescribeDownloadAsync(CancellationToken token = default)
        { return (await Nexa.Native.Network.Client.NativeHttpClients.DescribeAsync(client, url, token).ConfigureAwait(false)) with { ModpackHostsOnly = true, MaximumRedirects = 5 }; }
#endif
        private HttpResponseMessage? _response;
        public async ValueTask<DownloadConnectionInfo> StartAsync(long beginOffset, CancellationToken cancellationToken = default)
        {
            var original = new Uri(url);
            string current = url;
            for (int redirects = 0; redirects <= 5; redirects++)
            {
                current = MinecraftModpackArchive.DownloadUrl(current, verifiedCatalog: McimCatalog.IsMirrorFile(original));
                using var request = new HttpRequestMessage(HttpMethod.Get, current);
                if (beginOffset > 0) request.Headers.Range = new(beginOffset, null);
                _response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
                if ((int)_response.StatusCode is >= 300 and < 400 && _response.Headers.Location is { } next)
                {
                    var destination = new Uri(new Uri(current), next);
                    _response.Dispose(); _response = null;
                    ResourceCatalogGateway.CheckFileRedirect(original, destination);
                    current = destination.AbsoluteUri;
                    continue;
                }
                _response.EnsureSuccessStatusCode();
                if (_response.RequestMessage?.RequestUri is { } final && final != original)
                    ResourceCatalogGateway.CheckFileRedirect(original, final);
                return DownloadHttpRanges.Read(_response, beginOffset);
            }
            throw new IOException("下载重定向次数过多。");
        }
        public async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            await (await _response!.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false)).ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
        public ValueTask StopAsync(CancellationToken cancellationToken = default) { _response?.Dispose(); _response = null; return ValueTask.CompletedTask; }
    }
}

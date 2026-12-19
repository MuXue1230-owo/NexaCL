using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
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

    private async Task<JsonNode> ReadCurseForgePackDataAsync(string path, CancellationToken token, JsonObject? query = null)
    {
        string? key = CurseForgeCredentials.ResolveApiKey(CurseForgeApiKey);
        JsonObject? document = null;
        System.Net.HttpStatusCode? status = null;
        if (!CountryPolicy.IsMainlandChina && string.IsNullOrWhiteSpace(key))
            throw new PackSourceUnavailableException("此地区使用 CurseForge 官方接口，需要配置 CurseForge API Key。");
        string[] endpoints = !CountryPolicy.IsMainlandChina ? ["https://api.curseforge.com/v1"]
            : string.IsNullOrWhiteSpace(key) ? ["https://mod.mcimirror.top/curseforge/v1"] : ["https://api.curseforge.com/v1", "https://mod.mcimirror.top/curseforge/v1"];
        foreach (string endpoint in endpoints)
        {
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(TimeSpan.FromSeconds(query is null ? 12 : 7));
                using var request = new HttpRequestMessage(query is null ? HttpMethod.Get : HttpMethod.Post, endpoint + path);
                if (query is not null) request.Content = new StringContent(query.ToJsonString(), System.Text.Encoding.UTF8, "application/json");
                request.Headers.UserAgent.ParseAdd("NexaCL/2.0 (https://github.com/Nexa-MC/NexaCL)");
                if (endpoint == "https://api.curseforge.com/v1") request.Headers.Add("x-api-key", key);
                using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
                response.EnsureSuccessStatusCode();
                await using var source = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
                using var buffer = new MemoryStream();
                byte[] bytes = new byte[8192];
                int read;
                while ((read = await source.ReadAsync(bytes, timeout.Token).ConfigureAwait(false)) > 0)
                {
                    if (buffer.Length + read > 4 * 1024 * 1024) throw new InvalidDataException("CurseForge 响应过大。");
                    buffer.Write(bytes, 0, read);
                }
                document = JsonNode.Parse(buffer.ToArray()) as JsonObject;
                break;
            }
            catch (Exception error) when (error is HttpRequestException or IOException or System.Text.Json.JsonException
                || error is OperationCanceledException && !token.IsCancellationRequested)
            {
                status = (error as HttpRequestException)?.StatusCode;
            }
        }
        token.ThrowIfCancellationRequested();
        return document?["data"] ?? throw new PackSourceUnavailableException(status is { } code
            ? $"无法获取 CurseForge 文件信息（HTTP {(int)code}）。" : "无法获取 CurseForge 文件信息。",
            transient: status is null or System.Net.HttpStatusCode.RequestTimeout or System.Net.HttpStatusCode.TooManyRequests || (int)status >= 500);
    }

    private async Task<ModpackFile> ResolveCurseForgePackFileAsync(CurseForgePackFile reference, CancellationToken token,
        JsonNode? file = null, JsonNode? project = null, JsonObject? publications = null)
    {
        file ??= await ReadCurseForgePackDataAsync($"/mods/{reference.ProjectId}/files/{reference.FileId}", token).ConfigureAwait(false);
        if (file?["id"]?.GetValue<long>() != reference.FileId || file?["modId"]?.GetValue<long>() != reference.ProjectId)
            throw new InvalidDataException("无法获取对应的 CurseForge 文件信息。");
        string name = MinecraftModpackArchive.SafeRelative(file["fileName"]?.GetValue<string>() ?? "");
        if (name.Contains('/')) throw new InvalidDataException("CurseForge 文件名无效。");
        string? rawUrl = file["downloadUrl"]?.GetValue<string>();
        long size = file["fileLength"]?.GetValue<long>() ?? -1;
        if (size < 0 || size > MinecraftModpackArchive.MaxFile) throw new InvalidDataException("CurseForge 文件大小无效。");
        string? sha = (file["hashes"] as JsonArray ?? []).FirstOrDefault(item => item?["algo"]?.GetValue<int>() == 1)?["value"]?.GetValue<string>();
        project ??= await ReadCurseForgePackDataAsync($"/mods/{reference.ProjectId}", token).ConfigureAwait(false);
        if (project["id"]?.GetValue<long>() != reference.ProjectId)
            throw new InvalidDataException($"CurseForge 项目不匹配（项目 {reference.ProjectId}，文件 {reference.FileId}）。");
        if (file["isAvailable"]?.GetValue<bool>() == false)
            throw new PackSourceUnavailableException("CurseForge 已将此文件标记为不可用，暂时无法补充此文件。", name);
        string? page = CurseForgeProjectPage(project, reference.FileId);
        sha = MinecraftModpackArchive.RequireHash(sha, 40);
        if (string.IsNullOrWhiteSpace(rawUrl) && project["allowModDistribution"]?.GetValue<bool>() != false)
        {
            try
            {
                var download = await ReadCurseForgePackDataAsync($"/mods/{reference.ProjectId}/files/{reference.FileId}/download-url", token).ConfigureAwait(false);
                if (download is JsonValue value && value.TryGetValue<string>(out var resolved)) rawUrl = resolved;
            }
            catch (PackSourceUnavailableException)
            {
                // A denied/missing URL is not permission to manufacture a CDN address.
                // Continue with the independently published identical file on Modrinth.
            }
        }
        if (string.IsNullOrWhiteSpace(rawUrl))
        {
            try
            {
                rawUrl = publications is null
                    ? await ResolvePackHashDownloadAsync(sha, size, token).ConfigureAwait(false)
                    : MatchingPackDownload(publications[sha.ToLowerInvariant()], sha, size);
            }
            catch (Exception error) when (error is HttpRequestException or IOException or System.Text.Json.JsonException
                || error is OperationCanceledException && !token.IsCancellationRequested)
            {
                // An unavailable alternative must not prevent verifying a player-supplied file.
            }
        }
        string folder = project["classId"]?.GetValue<int>() switch
        {
            6 => "mods",
            12 => "resourcepacks",
            6552 => "shaderpacks",
            _ => throw new InvalidDataException("整合包引用了尚不支持的 CurseForge 内容类型。"),
        };
        string[] urls = string.IsNullOrWhiteSpace(rawUrl) ? [] : [MinecraftModpackArchive.DownloadUrl(rawUrl)];
        return new(folder + "/" + name, urls, size, sha, null, reference.Optional) { CurseSource = reference, ProjectPage = page };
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

    private async Task<string?> ResolvePackHashDownloadAsync(string sha1, long size, CancellationToken token)
    {
        var version = await ReadPackPublicationAsync("version_file/" + sha1 + "?algorithm=sha1", null, token).ConfigureAwait(false);
        return MatchingPackDownload(version, sha1, size);
    }

    private async Task<JsonObject?> ReadPackPublicationAsync(string path, JsonObject? query, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(12));
        token = timeout.Token;
        using var request = new HttpRequestMessage(query is null ? HttpMethod.Get : HttpMethod.Post, "https://api.modrinth.com/v2/" + path);
        if (query is not null) request.Content = new StringContent(query.ToJsonString(), System.Text.Encoding.UTF8, "application/json");
        request.Headers.UserAgent.ParseAdd("NexaCL/2.0 (https://github.com/Nexa-MC/NexaCL)");
        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound) return null;
        response.EnsureSuccessStatusCode();
        await using var source = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        using var buffer = new MemoryStream();
        byte[] bytes = new byte[8192];
        int read;
        while ((read = await source.ReadAsync(bytes, token).ConfigureAwait(false)) > 0)
        {
            if (buffer.Length + read > 4 * 1024 * 1024) throw new InvalidDataException("Modrinth 响应过大。");
            buffer.Write(bytes, 0, read);
        }
        return JsonNode.Parse(buffer.ToArray()) as JsonObject;
    }

    private static string? MatchingPackDownload(JsonNode? document, string sha1, long size)
    {
        foreach (var candidate in document?["files"] as JsonArray ?? [])
        {
            if (!string.Equals(candidate?["hashes"]?["sha1"]?.GetValue<string>(), sha1, StringComparison.OrdinalIgnoreCase)
                || candidate?["size"]?.GetValue<long>() != size) continue;
            string url = MinecraftModpackArchive.DownloadUrl(candidate["url"]?.GetValue<string>() ?? "");
            if (new Uri(url).Host != "cdn.modrinth.com") throw new InvalidDataException("Modrinth 文件来源无效。");
            return url;
        }
        return null;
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
            string current = url;
            for (int redirects = 0; redirects <= 5; redirects++)
            {
                current = MinecraftModpackArchive.DownloadUrl(current);
                using var request = new HttpRequestMessage(HttpMethod.Get, current);
                if (beginOffset > 0) request.Headers.Range = new(beginOffset, null);
                _response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
                if ((int)_response.StatusCode is >= 300 and < 400 && _response.Headers.Location is { } next)
                {
                    current = new Uri(new Uri(current), next).AbsoluteUri;
                    _response.Dispose(); _response = null;
                    continue;
                }
                _response.EnsureSuccessStatusCode();
                return DownloadHttpRanges.Read(_response, beginOffset);
            }
            throw new IOException("下载重定向次数过多。");
        }
        public async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            await (await _response!.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false)).ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
        public ValueTask StopAsync(CancellationToken cancellationToken = default) { _response?.Dispose(); _response = null; return ValueTask.CompletedTask; }
    }
}

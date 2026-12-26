using System.Security.Cryptography;
using Nexa.Services.Downloads;
using Nexa.Services.Tasks;

namespace Nexa.Services.Resources;

public sealed class ResourceDownloadService(IResourceCatalogSource catalog, DownloadService downloads, TaskCenterService tasks, HttpClient http)
{
    private const string UserAgent = "NexaCL/2.0 (https://github.com/MuXue1230-owo/NexaCL)";
    internal Func<bool> MirrorEnabled { get; init; } = () => true;
    internal bool LiveCatalog { get; init; } = ResourceCatalogGateway.Enabled;
    public Func<string>? SourcePriority { get; init; }
    public RegionalPolicy CountryPolicy { get; init; } = RegionalPolicy.Current;
    public Task DownloadAsync(ResourceDownloadCommand command, CancellationToken token) => DownloadOwnedAsync(command, token);

    private async Task DownloadOwnedAsync(ResourceDownloadCommand command, CancellationToken token, ITaskCenterTask? retryTask = null)
    {
        using var task = retryTask ?? tasks.Begin(new("resource." + Guid.NewGuid().ToString("N"), "下载资源", ["读取版本", "下载", "校验"]),
            (retry, cancellation) => DownloadOwnedAsync(command, cancellation, retry));
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, task.CancellationToken);
        token = linked.Token;
        try
        {
            await DownloadInTransactionAsync(command, task.Report, token).ConfigureAwait(false);
            task.Complete("下载完成");
        }
        catch (OperationCanceledException) { task.Canceled(); throw; }
        catch (Exception e) when (e is not OutOfMemoryException and not AccessViolationException) { task.Fail(e.Message); throw; }
    }

    internal ITaskCenterTask BeginUpdateTask(Func<ITaskCenterTask, CancellationToken, Task> retry) => tasks.Begin(new("resource.update." + Guid.NewGuid().ToString("N"),
        "更新内容", ["读取版本", "下载", "校验", "应用更新"]), retry);

    internal ITaskCenterTask BeginArchiveTask(Func<ITaskCenterTask, CancellationToken, Task> retry) => tasks.Begin(new("resource.archive." + Guid.NewGuid().ToString("N"),
        "下载整合包", ["读取版本", "下载", "校验", "保存整合包"]), retry);

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "CA5350", Justification = "CurseForge publishes SHA1 identities; HTTPS protects metadata. Prefer SHA512 when provided.")]
    internal async Task DownloadInTransactionAsync(ResourceDownloadCommand command,
        Action<string, string, double, int, int, long> report, CancellationToken token)
    {
        command = command with { Refresh = true };
        string? stage = null;
        try
        {
            if (!LiveCatalog && command.Provider == ResourceProvider.CurseForge && catalog is not (WorkerResourceCatalog or CurseForgeResourceCatalog))
                throw new IOException(ResourceCatalogGateway.Unavailable);
            ResourceFile? file;
            string? mirror = null;
            if (catalog is WorkerResourceCatalog worker)
            {
                var resolved = await worker.ReadDownloadAsync(command, token).ConfigureAwait(false);
                file = resolved.Version.File;
                if (CountryPolicy.IsMainlandChina && command.MirrorFirst && MirrorEnabled()) mirror = resolved.Mirror;
            }
            else if (catalog is IResourceFileSource files) file = await files.ReadFileAsync(command, token).ConfigureAwait(false);
            else
            {
                var detail = await catalog.DetailAsync(new(command.ProjectId) { Sources = [new(command.Provider, command.ProjectId)], MirrorFirst = command.MirrorFirst, Refresh = true }, token).ConfigureAwait(false);
                if (detail.IsStale || detail.Notice?.Contains(ResourceOnlineInformationCache.StaleNotice, StringComparison.Ordinal) == true) throw new IOException("请连接资源站重新确认下载文件。缓存资料仍可浏览。");
                file = detail.Versions.FirstOrDefault(v => v.Id == command.VersionId && v.Provider == command.Provider && v.ProjectId == command.ProjectId)?.File;
            }
            if (file is null) throw new IOException("作者未开放此文件的直接下载，请前往项目主页下载。");
            if (command.ExpectedFile is { } expectedFile && expectedFile != file) throw new IOException("The reviewed resource file changed; prepare installation again.");
            Validate(file, CountryPolicy);
            var address = new Uri(file.Url);
            if (command.Provider == ResourceProvider.CurseForge ? !McimCatalog.IsDownload(address, file.Name) :
                address.IdnHost.EndsWith(".forgecdn.net", StringComparison.Ordinal) || McimCatalog.IsMirrorFile(address))
                throw new IOException(ResourceCatalogGateway.Unavailable);
            string directory = Path.GetFullPath(command.DestinationDirectory);
            CheckDirectory(directory);
            string destination = Path.Combine(directory, file.Name);
            if (File.Exists(destination) || Directory.Exists(destination)) throw new IOException("目标文件已存在，请选择其他目录。");
            stage = Path.Combine(directory, ".nexa-resource-" + Guid.NewGuid().ToString("N"));
            var result = await downloads.DownloadAsync(new DownloadRequest
            {
                DestinationPath = stage,
                CacheIdentity = new(Hash(file.Sha512, 128) ? file.Sha512! : file.Sha1!, file.Size),
                Sources = mirror is null ? [file.Url] : [mirror, file.Url],
                ConnectionFactory = url => new Connection(http, url, file.Size, CountryPolicy)
            }, progress => report("下载", file.Name, (double)progress.DownloadedBytes / file.Size, 0, 1, progress.BytesPerSecond), token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (!result.Success) throw new IOException("资源下载失败，请重试。");
            report("校验", file.Name, 1, 0, 1, 0);
            await using (var input = new FileStream(stage, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                if (input.Length != file.Size) throw new InvalidDataException("下载文件长度不匹配。");
                string expected = Hash(file.Sha512, 128) ? file.Sha512! : file.Sha1!;
                byte[] actual = expected.Length == 128 ? await SHA512.HashDataAsync(input, token).ConfigureAwait(false) : await SHA1.HashDataAsync(input, token).ConfigureAwait(false);
                if (!Convert.ToHexString(actual).Equals(expected, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("下载文件校验失败。");
            }
            token.ThrowIfCancellationRequested(); CheckDirectory(directory);
            File.Move(stage, destination, overwrite: false);
            report("校验", file.Name, 1, 1, 1, 0);
        }
        finally
        {
            if (stage is not null)
            {
                foreach (string path in new[] { stage, stage + ".PCLDownloading" })
                {
                    try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                }
            }
        }
    }
    private static void CheckDirectory(string path)
    {
        for (DirectoryInfo? directory = new(path); directory is not null; directory = directory.Parent)
            if (!directory.Exists || (directory.Attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("请选择实际存在的下载目录，不支持链接目录。");
    }
    private static bool Hash(string? text, int length) => text?.Length == length && text.All(char.IsAsciiHexDigit);
    private static void Validate(ResourceFile file, RegionalPolicy country)
    {
        if (file.Size is <= 0 or > 2L * 1024 * 1024 * 1024 || !Allowed(file.Url, country) || file.Name.Length is 0 or > 240
            || file.Name.Any(c => c < 32 || "<>:\"/\\|?*".Contains(c)) || file.Name.EndsWith('.') || file.Name.EndsWith(' ')
            || !new[] { ".jar", ".zip", ".mrpack" }.Contains(Path.GetExtension(file.Name), StringComparer.OrdinalIgnoreCase)
            || (!Hash(file.Sha1, 40) && !Hash(file.Sha512, 128))) throw new InvalidDataException("资源文件元数据无效，无法安全下载。");
    }
    private static bool Allowed(string url, RegionalPolicy country) => Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == "https" && uri.IsDefaultPort && uri.UserInfo.Length == 0 && uri.Fragment.Length == 0
        && (uri.Host == "cdn.modrinth.com" || McimCatalog.IsDownload(uri, Uri.UnescapeDataString(uri.Segments[^1]))
            || country.IsMainlandChina && uri.Host is "mod.mcimirror.top" or "mcim-files.pysio.online"
                && uri.AbsolutePath.StartsWith("/data/", StringComparison.Ordinal));
    private sealed class Connection(HttpClient client, string url, long expected, RegionalPolicy country) : IDownloadConnection
#if NEXA_NATIVE_SERVICES
        , Nexa.Native.Network.Client.INativeDownloadConnectionDescriptor
#endif
    {
#if NEXA_NATIVE_SERVICES
        public async ValueTask<Nexa.Native.Network.Services.NativeDownloadSource> DescribeDownloadAsync(CancellationToken token = default)
        { return (await Nexa.Native.Network.Client.NativeHttpClients.DescribeAsync(client, url, token).ConfigureAwait(false)) with { UserAgent = ResourceDownloadService.UserAgent, ResourceHostsOnly = true, MainlandChina = country.IsMainlandChina && url.StartsWith(ResourceProviderHttp.Mirror + "/", StringComparison.Ordinal), ExactLength = expected, MaximumRedirects = 4 }; }
#endif
        private HttpResponseMessage? _response;
        private Stream? _stream;
        private long _read;
        public async ValueTask<DownloadConnectionInfo> StartAsync(long beginOffset, CancellationToken cancellationToken = default)
        {
            var original = new Uri(url);
            string current = url;
            for (int i = 0; i < 5; i++)
            {
                if (!Allowed(current, country)) throw new InvalidDataException("下载地址不受支持。");
                using var request = new HttpRequestMessage(HttpMethod.Get, current);
                request.Headers.UserAgent.ParseAdd(UserAgent);
                if (beginOffset > 0) request.Headers.Range = new(beginOffset, null);
                _response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
                if ((int)_response.StatusCode is >= 300 and < 400 && _response.Headers.Location is { } next)
                {
                    var destination = new Uri(new Uri(current), next);
                    _response.Dispose(); _response = null;
                    if (original.IdnHost == "cdn.modrinth.com" && destination.IdnHost != original.IdnHost)
                        throw new InvalidDataException("原站文件重定向到了其他来源。");
                    ResourceCatalogGateway.CheckFileRedirect(original, destination);
                    current = destination.AbsoluteUri;
                    continue;
                }
                _response.EnsureSuccessStatusCode();
                if (_response.RequestMessage?.RequestUri is { } final && final != original)
                {
                    if (!Allowed(final.AbsoluteUri, country) || (original.IdnHost == "cdn.modrinth.com" && final.IdnHost != original.IdnHost))
                        throw new InvalidDataException("文件重定向到了其他来源。");
                    ResourceCatalogGateway.CheckFileRedirect(original, final);
                }
                var range = DownloadHttpRanges.Read(_response, beginOffset);
                if (range.Length >= 0 && range.Length != expected) throw new InvalidDataException("资源长度不匹配。");
                _stream = await _response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false); _read = range.BeginOffset;
                return range with { Length = expected, EndOffset = expected - 1 };
            }
            throw new IOException("下载重定向次数过多。");
        }
        public async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            int count = await _stream!.ReadAsync(buffer[..(int)Math.Min(buffer.Length, expected - _read + 1)], cancellationToken).ConfigureAwait(false);
            _read += count;
            if (_read > expected || count == 0 && _read != expected) throw new InvalidDataException("资源实际长度不匹配。");
            if (_read == expected && count > 0)
            {
                if (await _stream.ReadAsync(new byte[1], cancellationToken).ConfigureAwait(false) != 0) throw new InvalidDataException("资源超出声明长度。");
            }
            return count;
        }
        public ValueTask StopAsync(CancellationToken cancellationToken = default) { _stream?.Dispose(); _response?.Dispose(); _stream = null; _response = null; return ValueTask.CompletedTask; }
    }
}

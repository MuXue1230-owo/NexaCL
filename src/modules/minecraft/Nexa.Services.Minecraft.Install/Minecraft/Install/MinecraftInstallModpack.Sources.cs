using System.Text.Json;
using System.Text.Json.Nodes;
using Nexa.Services.Downloads;
using Nexa.Services.Tasks;

namespace Nexa.Services.Minecraft.Install;

public sealed partial class MinecraftInstallService
{
    private sealed record PackMetadataBatch(Dictionary<long, ModpackFile> Files, string? Failure = null);
    private sealed record UnresolvedPackFile(CurseForgePackFile Reference, MinecraftModpackFileIssue Issue);

    private async Task<List<ModpackFile>> ResolveCurseForgePackFilesAsync(IEnumerable<CurseForgePackFile> references,
        CancellationToken token, List<UnresolvedPackFile>? unresolved = null, ITaskCenterTask? task = null, int concurrency = 4)
    {
        var items = references.ToArray();
        if (!LiveCatalog && items.Length > 0) throw new IOException(ResourceCatalogGateway.Unavailable);
        int completed = 0, workers = Math.Min(concurrency, 4);
        List<ModpackFile> result = [];
        // Keep only the current group. A user retry starts a fresh live lookup.
        using var outage = CancellationTokenSource.CreateLinkedTokenSource(token);
        int failuresSeen = 0;
        foreach (var group in items.Chunk(250))
        {
            token.ThrowIfCancellationRequested();
            var batches = group.Chunk(50).ToArray();
            var files = new PackMetadataBatch[batches.Length];
            task?.Report(StagePlan[0], $"正在查询 CurseForge 文件信息（{completed}/{items.Length}）", (double)completed / items.Length, completed, items.Length, 0);
            await FileBatchProgress.RunAsync(batches.Length, async (index, stop) =>
            {
                stop.ThrowIfCancellationRequested();
                try
                {
                    var batch = await ReadPackBatchAsync(batches[index], outage.Token).ConfigureAwait(false);
                    if (batch.Failure is not null && Interlocked.Increment(ref failuresSeen) == 1)
                        outage.CancelAfter(TimeSpan.FromSeconds(3));
                    files[index] = batch;
                }
                catch (OperationCanceledException) when (!stop.IsCancellationRequested && outage.IsCancellationRequested)
                {
                    files[index] = new([], "CurseForge 批量查询超时，请稍后重试。");
                }
            }, token, workers).ConfigureAwait(false);

            // Keep manifest order even if parallel requests completed out of order.
            for (int index = 0; index < group.Length; index++)
            {
                token.ThrowIfCancellationRequested();
                var item = group[index];
                var batch = files[index / 50];
                if (batch.Files.TryGetValue(item.FileId, out var file)) result.Add(file);
                else
                {
                    string reason = batch.Failure ?? "此文件已下架、不可用或无法核对项目身份。";
                    if (unresolved is null) throw new IOException($"CurseForge（项目 {item.ProjectId}，文件 {item.FileId}）：{reason}");
                    unresolved.Add(new(item, new($"CurseForge #{item.FileId}", reason, item.ProjectId, item.FileId)));
                }
                if (++completed % 10 == 0 || completed == items.Length)
                    task?.Report(StagePlan[0], $"已核对 {completed}/{items.Length} 个文件", (double)completed / items.Length, completed, items.Length, 0);
            }
        }
        return result;
    }

    private async Task<PackMetadataBatch> ReadPackBatchAsync(CurseForgePackFile[] items, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!LiveCatalog) return new([], ResourceCatalogGateway.Unavailable);
        Dictionary<long, CurseForgePackFile> wanted = [];
        var values = new JsonArray();
        foreach (var item in items)
        {
            if (item.ProjectId is <= 0 or > int.MaxValue || item.FileId is <= 0 or > int.MaxValue || !wanted.TryAdd(item.FileId, item))
                throw new InvalidDataException("整合包中的 CurseForge 文件标识无效或重复。");
            values.Add((JsonNode)new JsonObject { ["projectId"] = item.ProjectId, ["fileId"] = item.FileId });
        }
        string json = new JsonObject { ["files"] = values }.ToJsonString();
        using var client = HttpClientFactory?.Invoke(false);
        for (int attempt = 0; ; attempt++)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            try
            {
                using var document = await ResourceCatalogGateway.ReadAsync(client ?? _http, "pack-files", timeout.Token,
                    json, requireLive: true).ConfigureAwait(false);
                Dictionary<long, ModpackFile> files = [];
                foreach (var row in document.RootElement.GetProperty("files").EnumerateArray())
                {
                    token.ThrowIfCancellationRequested();
                    long fileId = row.GetProperty("fileId").GetInt64();
                    if (!wanted.TryGetValue(fileId, out var reference) || reference.ProjectId != row.GetProperty("projectId").GetInt64()
                        || !files.TryAdd(fileId, PackFile(row, reference)))
                        throw new InvalidDataException("CurseForge 文件身份不匹配或重复。");
                }
                return new(files);
            }
            catch (Exception error) when (!token.IsCancellationRequested &&
                error is HttpRequestException or IOException or OperationCanceledException or JsonException or
                    FormatException or InvalidOperationException or KeyNotFoundException)
            {
                var status = (error as HttpRequestException)?.StatusCode;
                if (attempt > 0 || status is not null && (int)status < 500 ||
                    error is JsonException or InvalidOperationException or KeyNotFoundException or FormatException)
                    return new([], status switch
                    {
                        System.Net.HttpStatusCode.Forbidden => "当前资源目录尚未启用 CurseForge。",
                        System.Net.HttpStatusCode.TooManyRequests => "CurseForge 请求过于频繁，请稍后重试。",
                        { } code => $"暂时无法核对 CurseForge 文件信息（HTTP {(int)code}），请重试。",
                        _ => "暂时无法核对 CurseForge 文件信息，请重试。"
                    });
                await Task.Delay(TimeSpan.FromMilliseconds(450), token).ConfigureAwait(false);
            }
        }
    }

    private static ModpackFile PackFile(JsonElement row, CurseForgePackFile reference)
    {
        string name = MinecraftModpackArchive.SafeRelative(row.GetProperty("name").GetString() ?? "");
        long size = row.GetProperty("size").GetInt64();
        if (name.Contains('/') || size is <= 0 or > MinecraftModpackArchive.MaxFile)
            throw new InvalidDataException("CurseForge 文件名或大小无效。");
        string sha = MinecraftModpackArchive.RequireHash(row.GetProperty("sha1").GetString(), 40);
        (string folder, string section) = row.GetProperty("classId").GetInt32() switch
        {
            6 => ("mods", "mc-mods"),
            12 => ("resourcepacks", "texture-packs"),
            6552 => ("shaderpacks", "shaders"),
            _ => throw new InvalidDataException("整合包引用了尚不支持的 CurseForge 内容类型。"),
        };
        string? slug = row.GetProperty("slug").GetString();
        string? page = slug is { Length: > 0 and <= 180 } && slug.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_')
            ? $"https://www.curseforge.com/minecraft/{section}/{slug}/files/{reference.FileId}" : null;
        // A restricted file can only be supplied by the player and verified locally.
        string[] urls = row.GetProperty("access").GetString() == "public" && row.GetProperty("url").GetString() is { } url
            && ResourceCatalogGateway.IsApprovedFile(url, name) ? [MinecraftModpackArchive.DownloadUrl(url)] : [];
        return new(folder + "/" + name, urls, size, sha, null, reference.Optional) { CurseSource = reference, ProjectPage = page };
    }
}

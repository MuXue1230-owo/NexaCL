using System.Text.Json;
using System.Text.Json.Nodes;
using Nexa.Services.Downloads;
using Nexa.Services.Tasks;

namespace Nexa.Services.Minecraft.Install;

public sealed partial class MinecraftInstallService
{
    private sealed class PackSourceUnavailableException(string reason, string? name = null, bool transient = false) : IOException(reason)
    {
        public string? FileName => name;
        public bool Transient => transient;
    }

    private sealed record PackMetadataBatch(Dictionary<long, JsonNode> Rows, string? Failure = null);
    private sealed record UnresolvedPackFile(CurseForgePackFile Reference, MinecraftModpackFileIssue Issue);

    private async Task<List<ModpackFile>> ResolveCurseForgePackFilesAsync(IEnumerable<CurseForgePackFile> references,
        CancellationToken token, List<UnresolvedPackFile>? unresolved = null, ITaskCenterTask? task = null, int concurrency = 4)
    {
        var items = references.ToArray();
        int completed = 0, workers = Math.Min(concurrency, 4);
        List<ModpackFile> result = [];
        // Limit the time spent on an unresponsive bulk endpoint. Healthy batches
        // are always processed, and an explicit retry starts a fresh budget.
        using var outage = CancellationTokenSource.CreateLinkedTokenSource(token);
        int failuresSeen = 0;
        async Task<PackMetadataBatch> Bulk(string path, string field, IEnumerable<long> ids, CancellationToken stop)
        {
            stop.ThrowIfCancellationRequested();
            try
            {
                var batch = await ReadPackBatchAsync(path, field, ids, outage.Token).ConfigureAwait(false);
                if (batch.Failure is not null && Interlocked.Increment(ref failuresSeen) == 1)
                    outage.CancelAfter(TimeSpan.FromSeconds(3));
                return batch;
            }
            catch (OperationCanceledException) when (!stop.IsCancellationRequested && outage.IsCancellationRequested)
            {
                return new([], "CurseForge 批量查询超时，请稍后重试。");
            }
        }
        // Bound both retained JSON and simultaneous HTTP calls. Preserve manifest order
        // even when the two bulk endpoints and individual fallbacks finish out of order.
        foreach (var group in items.Chunk(250))
        {
            token.ThrowIfCancellationRequested();
            var batches = group.Chunk(50).ToArray();
            var files = new PackMetadataBatch[batches.Length];
            var projects = new PackMetadataBatch[batches.Length];
            task?.Report(StagePlan[0], $"正在查询 CurseForge 文件信息（{completed}/{items.Length}）", (double)completed / items.Length, completed, items.Length, 0);
            await FileBatchProgress.RunAsync(batches.Length * 2, async (slot, stop) =>
            {
                int index = slot / 2;
                var batch = batches[index];
                if (slot % 2 == 0)
                    files[index] = batch.Length == 1 ? new([]) : await Bulk("/mods/files", "fileIds", batch.Select(item => item.FileId), stop).ConfigureAwait(false);
                else
                    projects[index] = batch.Length == 1 ? new([]) : await Bulk("/mods", "modIds", batch.Select(item => item.ProjectId), stop).ConfigureAwait(false);
            }, token, workers).ConfigureAwait(false);

            // A large pack often has only a handful of restricted files in each batch.
            // Coalesce those hashes instead of waiting for a separate lookup per batch.
            var missing = files.Where((_, i) => projects[i].Failure is null).SelectMany(batch => batch.Rows).Where(row =>
                string.IsNullOrWhiteSpace(row.Value["downloadUrl"]?.GetValue<string>())
                && row.Value["isAvailable"]?.GetValue<bool>() != false).Chunk(50).ToArray();
            var matches = new JsonObject?[missing.Length];
            if (missing.Length > 0) task?.Report(StagePlan[0], "正在匹配相同版本和校验值的文件", (double)completed / items.Length, completed, items.Length, 0);
            await FileBatchProgress.RunAsync(missing.Length, async (index, stop) =>
            {
                matches[index] = await ReadPackPublicationsAsync(missing[index].Select(row => row.Value), stop).ConfigureAwait(false) ?? new JsonObject();
            }, token, workers).ConfigureAwait(false);
            Dictionary<long, JsonObject?> publications = [];
            for (int i = 0; i < missing.Length; i++)
                foreach (var row in missing[i]) publications[row.Key] = matches[i];

            var resolved = new ModpackFile?[group.Length];
            var failures = new UnresolvedPackFile?[group.Length];
            await FileBatchProgress.RunAsync(group.Length, async (index, stop) =>
            {
                var item = group[index];
                try
                {
                    var fileBatch = files[index / 50];
                    var projectBatch = projects[index / 50];
                    // An outage must not expand two failed bulk calls into 100 more
                    // timeouts. A successful but incomplete batch still gets per-ID lookup.
                    if ((fileBatch.Failure ?? projectBatch.Failure) is { } failure)
                        throw new PackSourceUnavailableException(failure);
                    resolved[index] = await ResolveCurseForgePackFileAsync(item, stop, fileBatch.Rows.GetValueOrDefault(item.FileId),
                        projectBatch.Rows.GetValueOrDefault(item.ProjectId), publications.GetValueOrDefault(item.FileId)).ConfigureAwait(false);
                }
                catch (PackSourceUnavailableException error) when (unresolved is not null)
                {
                    failures[index] = new(item, new(error.FileName ?? $"CurseForge #{item.FileId}", error.Message, item.ProjectId, item.FileId));
                }
                catch (PackSourceUnavailableException error)
                {
                    throw new IOException($"{error.FileName}（项目 {item.ProjectId}，文件 {item.FileId}）：{error.Message}", error);
                }
                int done = Interlocked.Increment(ref completed);
                if (done % 10 == 0 || done == items.Length)
                    task?.Report(StagePlan[0], $"已核对 {done}/{items.Length} 个文件", (double)done / items.Length, done, items.Length, 0);
            }, token, workers).ConfigureAwait(false);
            result.AddRange(resolved.OfType<ModpackFile>());
            unresolved?.AddRange(failures.OfType<UnresolvedPackFile>());
        }
        return result;
    }

    private static string? CurseForgeProjectPage(JsonNode project, long fileId)
    {
        if (project["slug"]?.GetValue<string>() is not { Length: > 0 and <= 180 } slug
            || !slug.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_')) return null;
        string section = project["classId"]?.GetValue<int>() switch
        {
            6 => "mc-mods",
            12 => "texture-packs",
            6552 => "shaders",
            _ => "",
        };
        return section.Length == 0 ? null : $"https://www.curseforge.com/minecraft/{section}/{slug}/files/{fileId}";
    }

    private async Task<PackMetadataBatch> ReadPackBatchAsync(string path, string key, IEnumerable<long> ids, CancellationToken token)
    {
        var wanted = ids.ToHashSet();
        var values = new JsonArray();
        foreach (long id in wanted) values.Add((JsonNode?)JsonValue.Create(id));
        var query = new JsonObject { [key] = values };
        Dictionary<long, JsonNode> rows = [];
        JsonNode response;
        try
        {
            try { response = await ReadCurseForgePackDataAsync(path, token, query).ConfigureAwait(false); }
            catch (PackSourceUnavailableException error) when (error.Transient)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(450), token).ConfigureAwait(false);
                response = await ReadCurseForgePackDataAsync(path, token, query).ConfigureAwait(false);
            }
        }
        catch (PackSourceUnavailableException error) when (error.Transient) { return new(rows, error.Message); }
        catch (Exception error) when (error is PackSourceUnavailableException or HttpRequestException or JsonException) { return new(rows); }
        if (response is not JsonArray data) return new(rows);
        foreach (var row in data)
        {
            if (row is not JsonObject entry || entry["id"] is not JsonValue field
                || !field.TryGetValue<long>(out var id) || !wanted.Contains(id)) continue;
            if (!rows.TryAdd(id, entry)) throw new InvalidDataException("CurseForge 返回了重复的文件或项目信息。");
        }
        return new(rows);
    }

    private async Task<JsonObject?> ReadPackPublicationsAsync(IEnumerable<JsonNode> files, CancellationToken token)
    {
        var hashes = new JsonArray();
        foreach (var file in files)
        {
            token.ThrowIfCancellationRequested();
            string? hash = (file["hashes"] as JsonArray ?? []).FirstOrDefault(item => item?["algo"]?.GetValue<int>() == 1)?["value"]?.GetValue<string>();
            if (hash is { Length: 40 } && hash.All(char.IsAsciiHexDigit)) hashes.Add((JsonNode?)JsonValue.Create(hash.ToLowerInvariant()));
        }
        if (hashes.Count == 0) return null;
        try
        {
            return await ReadPackPublicationAsync("version_files", new JsonObject { ["hashes"] = hashes, ["algorithm"] = "sha1" }, token).ConfigureAwait(false);
        }
        catch (Exception error) when (error is HttpRequestException or JsonException or IOException
            || error is OperationCanceledException && !token.IsCancellationRequested)
        { return null; }
    }
}

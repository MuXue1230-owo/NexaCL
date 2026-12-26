using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Nexa.Services.Minecraft.Install;

public sealed partial class MinecraftInstallService
{
    private async Task<PackMetadataBatch> ReadMcimBatchAsync(HttpClient http, Dictionary<long, CurseForgePackFile> wanted,
        CancellationToken token)
    {
        var projects = await ReadMcimRowsAsync(http, "mods", "modIds", wanted.Values.Select(item => item.ProjectId).ToHashSet(),
            id => FormattableString.Invariant($"mods/{id}"), McimInstallCatalog.ReadProject, token).ConfigureAwait(false);
        var files = await ReadMcimRowsAsync(http, "mods/files", "fileIds",
            wanted.Keys.Where(id => projects.ContainsKey(wanted[id].ProjectId)).ToHashSet(),
            id => FormattableString.Invariant($"mods/{wanted[id].ProjectId}/files/{id}"), ReadFile, token).ConfigureAwait(false);
        return new(files);

        ModpackFile? ReadFile(JsonElement row, long id)
        {
            var reference = wanted[id];
            var project = projects[reference.ProjectId];
            var file = McimInstallCatalog.ReadFile(row, project, id);
            if (file is null) return null;
            return PackFile(reference, file.Name, file.Size, file.Sha1, project.ClassId, project.Slug,
                file.Download is { } url ? [url.AbsoluteUri] : []);
        }
    }

    private async Task<Dictionary<long, T>> ReadMcimRowsAsync<T>(HttpClient http, string path, string member,
        HashSet<long> ids, Func<long, string> detailPath, Func<JsonElement, long, T?> project, CancellationToken token)
        where T : class
    {
        Dictionary<long, T> result = [];
        if (!CanUseMcim || ids.Count == 0) return result;
        HashSet<long> seen = [];
        JsonArray values = [];
        foreach (long id in ids) values.Add((JsonNode)id);
        string body = new JsonObject { [member] = values }.ToJsonString();
        try
        {
            using var batch = await McimCatalog.ReadAsync(http, CountryPolicy, path, token, body).ConfigureAwait(false);
            foreach (var row in batch.RootElement.GetProperty("data").EnumerateArray())
            {
                token.ThrowIfCancellationRequested();
                long id = McimInstallCatalog.Number(row, "id");
                if (!ids.Contains(id)) continue;
                // An ambiguous or mismatched row does not authorize a second source.
                if (!seen.Add(id)) result.Remove(id);
                else if (project(row, id) is { } item) result.Add(id, item);
            }
        }
        catch (HttpRequestException error) when (error.StatusCode is
            HttpStatusCode.BadRequest or HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed or
            HttpStatusCode.RequestEntityTooLarge or HttpStatusCode.NotImplemented)
        {
            // Some MCIM nodes only expose the per-record endpoints. Do not
            // multiply authentication, rate-limit or general outage errors.
        }

        // Bound sequential detail fallback inside the existing per-batch budget.
        // A slow or missing detail must not discard verified siblings.
        using var fallback = CancellationTokenSource.CreateLinkedTokenSource(token);
        fallback.CancelAfter(TimeSpan.FromSeconds(4));
        foreach (long id in ids)
        {
            token.ThrowIfCancellationRequested();
            if (seen.Contains(id)) continue;
            if (!CanUseMcim || fallback.IsCancellationRequested) break;
            try
            {
                using var detail = await McimCatalog.ReadAsync(http, CountryPolicy, detailPath(id), fallback.Token).ConfigureAwait(false);
                if (project(detail.RootElement.GetProperty("data"), id) is { } item) result.Add(id, item);
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested) { break; }
            catch (HttpRequestException error) when (error.StatusCode == HttpStatusCode.NotFound) { }
            catch (HttpRequestException) { break; }
            catch (Exception error) when (error is InvalidDataException or JsonException or KeyNotFoundException or InvalidOperationException) { }
        }
        return result;
    }
}

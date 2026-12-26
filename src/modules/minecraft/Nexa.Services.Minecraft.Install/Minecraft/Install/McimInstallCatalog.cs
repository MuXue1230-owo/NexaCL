using System.Text.Json;

namespace Nexa.Services.Minecraft.Install;

/// <summary>Operation-scoped admission shared by pack references and optional loader add-ons.</summary>
internal static class McimInstallCatalog
{
    internal sealed record Project(long Id, int ClassId, string? Slug, bool AllowsDownload);
    internal sealed record File(long Id, string Name, long Size, string Sha1, Uri? Download);

    internal static long Number(JsonElement row, string field) =>
        row.ValueKind == JsonValueKind.Object && row.TryGetProperty(field, out var value) &&
        value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out long result) ? result : 0;

    private static string? Text(JsonElement row, string field) =>
        row.TryGetProperty(field, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    internal static Project? ReadProject(JsonElement row, long projectId)
    {
        if (Number(row, "id") != projectId || Number(row, "gameId") != 432 ||
            Number(row, "classId") is not (6 or 12 or 6552)) return null;
        string? slug = Text(row, "slug");
        if (slug is not { Length: > 0 and <= 180 } || !slug.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_'))
            slug = null;
        bool allowed = row.TryGetProperty("allowModDistribution", out var distribution) &&
            distribution.ValueKind == JsonValueKind.True &&
            row.TryGetProperty("isAvailable", out var available) && available.ValueKind == JsonValueKind.True;
        return new(projectId, (int)Number(row, "classId"), slug, allowed);
    }

    internal static File? ReadFile(JsonElement row, Project project, long fileId)
    {
        if (fileId is <= 0 or > int.MaxValue || Number(row, "id") != fileId || Number(row, "modId") != project.Id ||
            Number(row, "gameId") != 432 || Number(row, "fileLength") is <= 0 or > MinecraftModpackArchive.MaxFile ||
            Text(row, "fileName") is not { Length: > 0 and <= 240 } name || name.Contains('/') ||
            !row.TryGetProperty("hashes", out var hashes) || hashes.ValueKind != JsonValueKind.Array) return null;
        try { MinecraftModpackArchive.SafeRelative(name); }
        catch (InvalidDataException) { return null; }
        string? sha1 = null;
        foreach (var hash in hashes.EnumerateArray())
        {
            if (Number(hash, "algo") != 1) continue;
            if (sha1 is not null || !McimCatalog.IsSha1(hash)) return null;
            sha1 = hash.GetProperty("value").GetString()!.ToLowerInvariant();
        }
        if (sha1 is null) return null;
        // Retain only identity, size and hash for restricted/manual files. In
        // particular a known ID and name never authorize manufacturing a URL.
        Uri? download = project.AllowsDownload &&
            (!row.TryGetProperty("allowModDistribution", out var distribution) || distribution.ValueKind == JsonValueKind.True) &&
            McimCatalog.TryDownload(row, out var url) ? url : null;
        return new(fileId, name, Number(row, "fileLength"), sha1, download);
    }
}

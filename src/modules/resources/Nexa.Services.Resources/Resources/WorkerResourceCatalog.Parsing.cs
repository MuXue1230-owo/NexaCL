using System.Text.Json;

namespace Nexa.Services.Resources;

internal sealed partial class WorkerResourceCatalog
{
    private static InvalidDataException Invalid() => new("资源目录返回的版本、来源、有效期或文件信息无效。");
    private static JsonElement Property(JsonElement row, string key) =>
        row.ValueKind == JsonValueKind.Object && row.TryGetProperty(key, out var value) ? value : throw Invalid();
    private static JsonElement.ArrayEnumerator Items(JsonElement row, string key, int limit)
    {
        var value = Property(row, key);
        if (value.ValueKind != JsonValueKind.Array || value.GetArrayLength() > limit) throw Invalid();
        return value.EnumerateArray();
    }
    private static string Value(JsonElement item, int limit = 2000) =>
        item.ValueKind == JsonValueKind.String && item.GetString() is { } s && s.Length <= limit ? s : throw Invalid();
    private static string Text(JsonElement row, string key, int limit = 2000) => Value(Property(row, key), limit);
    private static string? Optional(JsonElement row, string key)
    {
        var value = Property(row, key);
        return value.ValueKind == JsonValueKind.Null ? null : Value(value, 2048);
    }
    private static long Integer(JsonElement row, string key, long maximum = long.MaxValue)
    {
        var value = Property(row, key);
        return value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out long number)
            && number >= 0 && number <= maximum ? number : throw Invalid();
    }
    private static bool Flag(JsonElement row, string key) => Property(row, key).ValueKind switch
    { JsonValueKind.True => true, JsonValueKind.False => false, _ => throw Invalid() };

    private static ResourceProvider Provider(string name) => name switch
    { "modrinth" => ResourceProvider.Modrinth, "curseforge" => ResourceProvider.CurseForge, _ => throw Invalid() };

    private static bool Valid(ResourceProvider provider, string id) => provider switch
    {
        ResourceProvider.Modrinth => id.Length is > 0 and <= 64 && id.All(char.IsAsciiLetterOrDigit),
        ResourceProvider.CurseForge => id.Length is > 0 and <= 10 && id[0] != '0' && id.All(char.IsAsciiDigit) && int.TryParse(id, out _),
        _ => false
    };

    private static ResourceReference Reference(JsonElement row)
    {
        var provider = Provider(Text(row, "source"));
        string id = Text(row, "id");
        return Valid(provider, id) ? new(provider, id) : throw Invalid();
    }

    private static string? Notice(JsonElement root)
    {
        var messages = Items(root, "unavailable", 2).Select(item => Provider(Value(item)) + " 暂时不可用")
            .Concat(Items(root, "disabled", 2).Select(item => Provider(Value(item)) + " 尚未启用")).ToArray();
        return messages.Length == 0 ? null : string.Join("；", messages);
    }

    private static string Website(ResourceReference source) => source.Provider == ResourceProvider.Modrinth
        ? "https://modrinth.com/project/" + source.ProjectId : "https://www.curseforge.com/projects/" + source.ProjectId;

    private ResourceProject Project(JsonElement row, string language)
    {
        ResourceReference source = Reference(row);
        var sources = Items(row, "sources", 2).Select(Reference).ToArray();
        if (sources.Length == 0 || sources[0] != source || sources.Select(s => s.Provider).Distinct().Count() != sources.Length) throw Invalid();
        string? icon = Optional(row, "iconUrl");
        if (icon is not null && (!ResourceIconService.IsAllowed(icon) || icon.Contains('?') ||
            (source.Provider == ResourceProvider.Modrinth
                ? !icon.StartsWith("https://cdn.modrinth.com/data/" + source.ProjectId + "/", StringComparison.Ordinal)
                : icon.StartsWith("https://cdn.modrinth.com/", StringComparison.Ordinal)))) throw Invalid();
        var kind = Text(row, "kind") switch
        {
            "mod" => ResourceKind.Mod,
            "modpack" => ResourceKind.Modpack,
            "resourcepack" => ResourceKind.ResourcePack,
            "datapack" => ResourceKind.DataPack,
            "shader" => ResourceKind.Shader,
            "world" => ResourceKind.World,
            _ => throw Invalid()
        };
        return new(source.ProjectId, Text(row, "title"), Text(row, "description"), Text(row, "author"),
            Integer(row, "downloads"), Website(source))
        {
            Kind = kind,
            Slug = Text(row, "slug"),
            ChineseName = source.Provider == ResourceProvider.Modrinth && row.TryGetProperty("chineseName", out var name) ? Value(name, 160) : null,
            WikiId = source.Provider == ResourceProvider.Modrinth && row.TryGetProperty("wikiId", out _) ? (int)Integer(row, "wikiId", int.MaxValue) : null,
            IsLibrary = Flag(row, "isLibrary"),
            IconUrl = icon,
            Sources = Array.AsReadOnly(sources),
            ChineseDescription = source.Provider == ResourceProvider.Modrinth && language != "en" && http.CountryPolicy.IsMainlandChina ? Optional(row, "translatedDescription") : null
        };
    }

    private static ResourceVersion Version(JsonElement row)
    {
        var version = Reference(row);
        var project = new ResourceReference(version.Provider, Text(row, "projectId"));
        if (!Valid(project.Provider, project.ProjectId)) throw Invalid();
        var dependencies = Items(row, "dependencies", 256).Select(item =>
        {
            string id = Text(item, "projectId"), pinned = Text(item, "versionId");
            if (id.Length > 0 && !Valid(project.Provider, id) || pinned.Length > 0 && !Valid(project.Provider, pinned)) throw Invalid();
            return new ResourceDependency(id, pinned, Text(item, "kind", 64));
        }).ToArray();
        var files = Items(row, "files", 100).ToArray();
        var primary = files.FirstOrDefault(f => Flag(f, "primary"));
        if (primary.ValueKind == JsonValueKind.Undefined && files.Length > 0) primary = files[0];
        string website = Website(project) + (version.Provider == ResourceProvider.Modrinth ? "/version/" : "/files/") + version.ProjectId;
        return new(version.ProjectId, Text(row, "name"), Text(row, "number"),
            Text(row, "channel") switch { "release" => "正式版", "beta" => "Beta", "alpha" => "Alpha", _ => "未标注" },
            Array.AsReadOnly(Items(row, "games", 300).Select(v => Value(v, 128)).ToArray()),
            Array.AsReadOnly(Items(row, "loaders", 300).Select(v => Value(v, 128)).ToArray()), Text(row, "published", 64), website)
        {
            Provider = project.Provider,
            ProjectId = project.ProjectId,
            Dependencies = Array.AsReadOnly(dependencies),
            Changelog = Text(row, "changelog", 65536),
            File = primary.ValueKind == JsonValueKind.Undefined ? null : File(primary, project)
        };
    }

    private static ResourceFile? File(JsonElement row, ResourceReference project)
    {
        string? url = Optional(row, "url");
        // An unavailable primary must not silently select a different file.
        if (url is null || Text(row, "access", 16) != "public") return null;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != "https" || !uri.IsDefaultPort ||
            uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0 || url.Contains('\\') ||
            (project.Provider == ResourceProvider.Modrinth
                ? uri.Host != "cdn.modrinth.com" || !uri.AbsolutePath.StartsWith("/data/" + project.ProjectId + "/versions/", StringComparison.Ordinal)
                : !ResourceCatalogGateway.IsApprovedFile(url, Text(row, "name", 240)))) throw Invalid();
        string? sha1 = Optional(row, "sha1"), sha512 = Optional(row, "sha512");
        if ((sha1 is null && (sha512 is null || project.Provider == ResourceProvider.CurseForge)) || (sha1 is not null && (sha1.Length != 40 || !sha1.All(char.IsAsciiHexDigit)))
            || (sha512 is not null && (sha512.Length != 128 || !sha512.All(char.IsAsciiHexDigit)))) throw Invalid();
        long size = Integer(row, "size");
        return size > 0 ? new(Text(row, "name", 240), url, size, sha1, sha512) : throw Invalid();
    }
}

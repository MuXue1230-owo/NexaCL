using System.Text.Json.Nodes;

namespace Nexa.Services.Files;

/// <summary>A small, fixed bootstrap locator. Application data may live elsewhere.</summary>
public static class LauncherStorageLocation
{
    public static string LocatorPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NexaCL", "storage.json");

    public static string? Read(string path) => ReadFolders(path)?.Root;

    internal static AppFolders? ReadFolders(string path)
    {
        if (!File.Exists(path)) return null;
        if (new FileInfo(path).Length > 16384) throw new InvalidDataException("数据位置记录过大。");
        var document = JsonNode.Parse(File.ReadAllText(path)) as JsonObject;
        if (document?["schema"]?.GetValue<int>() != 1 || ReadDirectory(document["directory"]) is not { } root)
            throw new InvalidDataException("数据位置记录无效，请检查 storage.json。");
        return new(root, ReadDirectory(document["cacheDirectory"]), ReadDirectory(document["minecraftRootDirectory"]));

        static string? ReadDirectory(JsonNode? node)
        {
            if (node is null) return null;
            if (node is not JsonValue value || !value.TryGetValue<string>(out var directory) || !Path.IsPathFullyQualified(directory))
                throw new InvalidDataException("数据位置记录无效，请检查 storage.json。");
            return Path.GetFullPath(directory);
        }
    }

    public static void Save(string path, string directory)
    {
        // Keep independently chosen locations when the launcher data migration commits.
        AppFolders? previous = ReadFolders(path);
        Save(path, directory,
            previous is null ? null : Independent(previous, previous.CacheDirectory, FolderNames.Cache),
            previous is null ? null : Independent(previous, previous.MinecraftRootDirectory, ".minecraft"));

        static string? Independent(AppFolders folders, string value, string name) =>
            Nexa.Core.PathIdentity.Comparer.Equals(value, Path.Combine(folders.Root, name)) ? null : value;
    }

    internal static void Save(string path, string directory, string? cacheDirectory, string? minecraftRootDirectory)
    {
        var document = new JsonObject { ["schema"] = 1, ["directory"] = Path.GetFullPath(directory) };
        if (cacheDirectory is not null) document["cacheDirectory"] = Path.GetFullPath(cacheDirectory);
        if (minecraftRootDirectory is not null) document["minecraftRootDirectory"] = Path.GetFullPath(minecraftRootDirectory);
        string json = document.ToJsonString();
        if (System.Text.Encoding.UTF8.GetByteCount(json) > 16384) throw new InvalidDataException("数据位置记录过大。");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, json);
            File.Move(temporary, path, overwrite: true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}

namespace Nexa.Services.Network;

/// <summary>No URL path, query, user information, headers, body or credentials are retained.</summary>
public sealed record NetworkRequestTrace(long Sequence, DateTimeOffset Timestamp, string Host,
    string Kind, int? StatusCode, double ElapsedMilliseconds, string? ErrorKind);

public enum NetworkContentProvider { Unclassified, Official, Modrinth, CurseForge, Mirror }

public static class NetworkProviderAdmission
{
    public static NetworkContentProvider Classify(Uri uri)
    {
        ArgumentNullException.ThrowIfNull(uri);
        string host = uri.IdnHost.TrimEnd('.');
        if (host is "api.modrinth.com" or "cdn.modrinth.com") return NetworkContentProvider.Modrinth;
        if (host is "curseforge.com" or "forgecdn.net" || host.EndsWith(".curseforge.com", StringComparison.Ordinal)
            || host.EndsWith(".forgecdn.net", StringComparison.Ordinal)) return NetworkContentProvider.CurseForge;
        if (host is "piston-meta.mojang.com" or "piston-data.mojang.com" or "libraries.minecraft.net"
            or "resources.download.minecraft.net" or "launchermeta.mojang.com" or "launcher.mojang.com") return NetworkContentProvider.Official;
        if (host is "bmclapi2.bangbang93.com" or "bmclapi.bangbang93.com" or "download.mcbbs.net"
            or "mod.mcimirror.top" or "mcim-files.pysio.online") return NetworkContentProvider.Mirror;
        return NetworkContentProvider.Unclassified;
    }

    public static bool IsAllowed(NetworkPreferences preferences, Uri uri)
    {
        const string prefix = "/v2/launcher/resources/";
        if (uri.IdnHost.TrimEnd('.') == "api.pcln.top" && uri.AbsolutePath.StartsWith(prefix, StringComparison.Ordinal))
            return AllowedCatalog(preferences, uri, uri.AbsolutePath[prefix.Length..]);
        if (uri.IdnHost.TrimEnd('.') is "mod.mcimirror.top" or "mcim-files.pysio.online" || Classify(uri) == NetworkContentProvider.CurseForge)
        {
            if (!Secure(uri) || uri.IdnHost.EndsWith('.') || uri.Query.Length > 4096 || uri.AbsolutePath.Contains("%25", StringComparison.OrdinalIgnoreCase)
                || uri.AbsolutePath.Contains("%2f", StringComparison.OrdinalIgnoreCase) || uri.AbsolutePath.Contains("%5c", StringComparison.OrdinalIgnoreCase)
                || uri.AbsolutePath.Contains("%2e", StringComparison.OrdinalIgnoreCase) || uri.AbsolutePath.Contains("//", StringComparison.Ordinal)) return false;
            string[] segments = uri.AbsolutePath.Split('/');
            if (uri.IdnHost == "mod.mcimirror.top" && segments is ["", "curseforge", "v1", "mods", ..])
                return preferences.CurseForgeProviderEnabled && segments switch
                {
                    [_, _, _, _] => uri.Query.Length == 0,
                    [_, _, _, _, "search"] => AllowedMcimQuery(uri, search: true),
                    [_, _, _, _, "files"] => uri.Query.Length == 0,
                    [_, _, _, _, var project] => Number(project) && uri.Query.Length == 0,
                    [_, _, _, _, var project, "description"] => Number(project) && uri.Query.Length == 0,
                    [_, _, _, _, var project, "files"] => Number(project) && AllowedMcimQuery(uri, search: false),
                    [_, _, _, _, var project, "files", var file] => Number(project) && Number(file) && uri.Query.Length == 0,
                    [_, _, _, _, var project, "files", var file, "changelog"]
                        => Number(project) && Number(file) && uri.Query.Length == 0,
                    _ => false
                };
            if (segments is ["", "files", var a, var b, { Length: > 0 and <= 720 }])
                return preferences.CurseForgeProviderEnabled && uri.Query.Length == 0 && Part(a) && Part(b) &&
                    uri.IdnHost is "edge.forgecdn.net" or "mediafilez.forgecdn.net" or "mod.mcimirror.top" or "mcim-files.pysio.online";
            if (segments is ["", "avatars", var x, var y, { Length: > 0 and <= 720 }])
                return preferences.CurseForgeProviderEnabled && uri.Query.Length == 0 && Part(x) && Part(y) &&
                    uri.IdnHost is "media.forgecdn.net" or "mediafilez.forgecdn.net";
            return uri.IdnHost is "mod.mcimirror.top" or "mcim-files.pysio.online" &&
                preferences.MirrorProviderEnabled && preferences.ModrinthProviderEnabled &&
                (uri.IdnHost == "mod.mcimirror.top" && uri.AbsolutePath.StartsWith("/modrinth/v2/", StringComparison.Ordinal)
                    || uri.AbsolutePath.StartsWith("/data/", StringComparison.Ordinal));
        }
        return Classify(uri) switch
        {
            NetworkContentProvider.Official => preferences.OfficialProviderEnabled,
            NetworkContentProvider.Modrinth => preferences.ModrinthProviderEnabled,
            NetworkContentProvider.CurseForge => false,
            NetworkContentProvider.Mirror => preferences.MirrorProviderEnabled,
            _ => true,
        };
    }

    private static bool Secure(Uri uri) => uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort && uri.UserInfo.Length == 0 && uri.Fragment.Length == 0;
    private static bool Part(string text) => text.Length is > 0 and <= 10 && text.All(char.IsAsciiDigit);
    private static bool Number(string text) => Part(text) && text[0] != '0' && int.TryParse(text, out _);

    // Registered Minecraft search and per-project file filters only. A repeated gameId or
    // an arbitrary query after a valid gameId must not authorize a different upstream request.
    private static bool AllowedMcimQuery(Uri uri, bool search)
    {
        if (uri.Query.Length == 0) return !search;
        HashSet<string> keys = new(StringComparer.Ordinal);
        foreach (string pair in uri.Query[1..].Split('&'))
        {
            int split = pair.IndexOf('=');
            if (split <= 0) return false;
            string key = pair[..split], value = pair[(split + 1)..];
            if (!keys.Add(key) || value.Contains('?') || value.Contains('=')) return false;
            bool allowed = key switch
            {
                "index" => value == "0" || (value.Length <= 4 && Number(value)),
                "pageSize" => Number(value) && int.Parse(value, System.Globalization.CultureInfo.InvariantCulture) <= 50,
                "modLoaderType" => value is "1" or "4" or "5" or "6",
                "gameVersion" => value.Length is > 0 and <= 480,
                "gameId" => search && value == "432",
                "classId" => search && value is "6" or "4471" or "12" or "6552" or "6945" or "17",
                "searchFilter" => search && value.Length <= 2400,
                "categoryId" => search && Number(value),
                "slug" => search && value.Length is > 0 and <= 180 && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_'),
                "sortField" => search && value is "2" or "3" or "6",
                "sortOrder" => search && value == "desc",
                _ => false,
            };
            if (!allowed) return false;
        }
        return !search || keys.Contains("gameId");
    }

    private static bool AllowedCatalog(NetworkPreferences policy, Uri uri, string operation)
    {
        if (!Secure(uri) || uri.IdnHost != "api.pcln.top") return false;
        if (operation == "pack-files") return policy.CurseForgeProviderEnabled && uri.Query.Length == 0;
        if (uri.Query.Length is < 2 or > 4096) return false;
        Dictionary<string, string> args = new(StringComparer.Ordinal);
        foreach (string part in uri.Query[1..].Split('&'))
        {
            int separator = part.IndexOf('=');
            if (separator <= 0) return false;
            string key = part[..separator];
            if (!args.TryAdd(key, part[(separator + 1)..])) return false;
            if (key == "lang") continue;
            if (!(operation switch
            {
                "search" => key is "source" or "q" or "kind" or "tag" or "order" or "page" or "game" or "loader" or "translate",
                "detail" => key is "modrinth" or "curseforge" or "game" or "loader" or "translate",
                "version" => key is "source" or "version" or "id",
                "translation" => key is "source" or "id" or "originalHash",
                _ => false
            })) return false;
        }
        if (operation == "detail")
        {
            bool mr = args.TryGetValue("modrinth", out var modrinth), cf = args.TryGetValue("curseforge", out var curse);
            return (mr || cf) && (!mr || policy.ModrinthProviderEnabled && modrinth!.Length is > 0 and <= 64 && modrinth.All(char.IsAsciiLetterOrDigit))
                && (!cf || policy.CurseForgeProviderEnabled && Number(curse!));
        }
        return args.GetValueOrDefault("source") switch
        {
            "all" => operation == "search" && policy.ModrinthProviderEnabled && policy.CurseForgeProviderEnabled,
            "modrinth" => operation is "search" or "version" or "translation" && policy.ModrinthProviderEnabled,
            "curseforge" => policy.CurseForgeProviderEnabled && (operation == "search" || operation == "version"
                && Number(args.GetValueOrDefault("id", "")) && Number(args.GetValueOrDefault("version", ""))),
            _ => false
        };
    }
}

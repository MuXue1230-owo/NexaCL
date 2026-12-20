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
        // Disallow the preview API even when an older client saved an enabled provider.
        if (uri.IdnHost == "api.pcln.top" && uri.AbsolutePath.StartsWith("/v2/launcher/resources/", StringComparison.Ordinal))
            return false;
        if (uri.IdnHost is "mod.mcimirror.top" or "mcim-files.pysio.online")
        {
            if (!preferences.MirrorProviderEnabled) return false;
            if (uri.AbsolutePath.StartsWith("/modrinth/", StringComparison.Ordinal)
                || uri.AbsolutePath.StartsWith("/data/", StringComparison.Ordinal)) return preferences.ModrinthProviderEnabled;
            if (uri.AbsolutePath.StartsWith("/curseforge/", StringComparison.Ordinal)
                || uri.AbsolutePath.StartsWith("/files/", StringComparison.Ordinal)
                || uri.AbsolutePath.StartsWith("/avatars/", StringComparison.Ordinal)) return false;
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
}

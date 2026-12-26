using System.Text.Json;

namespace Nexa.Services.Minecraft.Install;

public sealed partial class HttpInstallCatalogSource
{
    private static int CurseAddonProject(InstallLoader loader) => loader switch
    {
        InstallLoader.FabricApi => 306612,
        InstallLoader.OptiFabric => 322385,
        InstallLoader.Qsl => 634179,
        _ => throw new ArgumentOutOfRangeException(nameof(loader)),
    };

    private async Task<IReadOnlyList<InstallCatalogVersion>> ReadMcimAddonAsync(InstallLoader loader, string game,
        CancellationToken token)
    {
        int projectId = CurseAddonProject(loader);
        bool quilt = loader == InstallLoader.Qsl;
        using var client = CatalogHttpFactory?.Invoke(false);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        string path = FormattableString.Invariant($"mods/{projectId}");
        using var response = await McimCatalog.ReadAsync(client ?? http, _regionalPolicy, path, timeout.Token).ConfigureAwait(false);
        var project = McimInstallCatalog.ReadProject(response.RootElement.GetProperty("data"), projectId);
        if (project is not { ClassId: 6, AllowsDownload: true }) return [];

        List<InstallCatalogVersion> versions = [];
        HashSet<long> seen = [];
        string filter = FormattableString.Invariant($"{path}/files?gameVersion={Uri.EscapeDataString(game)}&modLoaderType={(quilt ? 5 : 4)}&pageSize=50");
        int offset = 0;
        while (offset < 1000 && CanUseMcim)
        {
            using var page = await McimCatalog.ReadAsync(client ?? http, _regionalPolicy,
                FormattableString.Invariant($"{filter}&index={offset}"), timeout.Token).ConfigureAwait(false);
            var rows = page.RootElement.GetProperty("data");
            int count = rows.GetArrayLength();
            if (count == 0) break;
            if (count > 50) throw new InvalidDataException("MCIM 附加组件分页无效。");
            foreach (var row in rows.EnumerateArray())
            {
                timeout.Token.ThrowIfCancellationRequested();
                long id = McimInstallCatalog.Number(row, "id");
                if (id <= 0 || !seen.Add(id) || !row.TryGetProperty("gameVersions", out var supported)
                    || supported.ValueKind != JsonValueKind.Array || !Supports(supported, game)
                    || !Supports(supported, quilt ? "Quilt" : "Fabric")) continue;
                var file = McimInstallCatalog.ReadFile(row, project, id);
                if (file?.Download is not { } uri || !MinecraftVersionPaths.IsSafeReference(file.Name)
                    || file.Name.Length <= 4 || !file.Name.EndsWith(".jar", StringComparison.OrdinalIgnoreCase)) continue;
                InstallDownload download = new("CurseForge", file.Name, uri, file.Sha1, file.Size);
                versions.Add(new(file.Name[..^4], download.Source, McimInstallCatalog.Number(row, "releaseType") == 1,
                    Array.AsReadOnly(new[] { download })));
            }
            if (!page.RootElement.TryGetProperty("pagination", out var pagination)
                || McimInstallCatalog.Number(pagination, "index") != offset) break;
            offset += count;
            if (offset >= McimInstallCatalog.Number(pagination, "totalCount")) break;
        }
        return CanUseMcim ? versions.AsReadOnly() : [];

        static bool Supports(JsonElement values, string value) => values.EnumerateArray().Any(candidate =>
            candidate.ValueKind == JsonValueKind.String && value.Equals(candidate.GetString(), StringComparison.OrdinalIgnoreCase));
    }
}

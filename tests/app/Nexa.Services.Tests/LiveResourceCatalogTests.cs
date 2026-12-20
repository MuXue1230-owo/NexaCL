using System.Security.Cryptography;
using Nexa.Services.Accounts;
using Nexa.Services.Composition;
using Nexa.Services.Foundation;
using Nexa.Services.Minecraft.Install;
using Nexa.Services.Network;
using Nexa.Services.Resources;
using Nexa.Services.Settings;

namespace Nexa.Services.Tests;

internal static partial class Program
{
    // Use the same Host queries and download command as the desktop, with an empty profile.
    private static async Task LiveModrinthHostSmoke()
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var root = CreateTempDirectory();
        try
        {
            await using var host = FoundationComposer.Compose(new InMemorySettingsPort(), LauncherDefaults.CreateSchema(),
                new LaunchProfileFilePort(Path.Combine(root, "profiles.json")), minecraftRootDirectory: root);
            using var installer = new MinecraftInstallService(host.Tasks, host.Downloads);
            using var app = ResourceCatalogRuntimeComposer.Compose(host: host, favoritesPath: Path.Combine(root, "favorites.json"), installer: installer);
            AssertTrue(app.Queries.TryResolve(ResourceCatalogContract.Search, out var search));
            AssertTrue(app.Queries.TryResolve(ResourceCatalogContract.Detail, out var detail));
            AssertTrue(app.Commands!.TryResolve(ResourceCatalogContract.Download, out var download));
            var results = await app.Queries.QueryAsync<ResourceSearchQuery, ResourceSearchResult>(search,
                new(ResourceKind.Mod, "sodium", "1.21.1", "fabric"), cancellationToken: stop.Token);
            AssertTrue(results.IsSuccess, results.Error?.Message ?? "search");
            AssertTrue(results.Value!.Projects.All(row => row.Sources is [{ Provider: ResourceProvider.Modrinth }]));
            var project = results.Value.Projects.Single(row => row.Id == "AANobbMI");
            var versions = await app.Queries.QueryAsync<ResourceDetailQuery, ResourceDetail>(detail,
                new(project.Id, "1.21.1", "fabric") { Sources = project.Sources }, cancellationToken: stop.Token);
            AssertTrue(versions.IsSuccess, versions.Error?.Message ?? "detail");
            var compatible = versions.Value!.Versions.Where(row => row.File?.Sha512?.Length == 128
                && row.Provider == ResourceProvider.Modrinth && row.Games.Contains("1.21.1")
                && row.Loaders.Contains("fabric", StringComparer.OrdinalIgnoreCase)).Take(2).ToArray();
            AssertTrue(compatible.Length > 0);
            var version = compatible[^1];
            var file = version.File!;
            AssertEqual("cdn.modrinth.com", new Uri(file.Url).Host);
            var result = await app.Commands.Dispatch(download,
                new ResourceDownloadCommand(version.Provider, project.Id, version.Id, root) { ExpectedFile = file },
                cancellationToken: stop.Token).Completion;
            AssertTrue(result.IsSuccess, result.Error?.Message ?? "download");
            await using var stream = File.OpenRead(Path.Combine(root, file.Name));
            AssertEqual(file.Size, stream.Length);
            var hash = Convert.ToHexString(await SHA512.HashDataAsync(stream, stop.Token));
            AssertTrue(hash.Equals(file.Sha512, StringComparison.OrdinalIgnoreCase));
            string instance = ResourceInstanceFixture(root);
            AssertTrue(app.Queries.TryResolve(ResourceCatalogContract.PlanMod, out var plan));
            AssertTrue(app.Commands.TryResolve(ResourceCatalogContract.InstallMod, out var install));
            var command = new ResourceModInstallCommand(project.Sources.Single(), version.Id, new(root, "fixture", false));
            var preview = await app.Queries.QueryAsync<ResourceModPlanQuery, ResourceInstallPlan>(plan,
                new(command), cancellationToken: stop.Token);
            AssertTrue(preview.IsSuccess, preview.Error?.Message ?? "plan");
            var selected = preview.Value!.Versions;
            AssertTrue(selected.Any(row => row.ProjectId == project.Id && row.Id == version.Id));
            AssertTrue(selected.All(row => row.Provider == ResourceProvider.Modrinth));
            var installed = await app.Commands.Dispatch(install, command with
            { ExpectedPlanFingerprint = ResourceInstallPlanIdentity.Fingerprint(selected) }, cancellationToken: stop.Token).Completion;
            AssertTrue(installed.IsSuccess, installed.Error?.Message ?? "install");
            await using var mod = File.OpenRead(Path.Combine(instance, "mods", file.Name));
            AssertEqual(hash, Convert.ToHexString(await SHA512.HashDataAsync(mod, stop.Token)));
            Console.WriteLine($"PASS Host Modrinth installed={selected.Count} search={results.Value.Projects.Count} project={project.Id} compatible={versions.Value.Versions.Count} selected={version.Id} file={file.Name} bytes={stream.Length} sha512={hash}");
        }
        finally { Directory.Delete(root, true); }
    }

    // Opt-in network evidence, kept out of the deterministic Services suite.
    private static async Task LiveResourceCatalogSmoke()
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        using var pool = new NetworkHttpClientPool(() => new NetworkPreferences(), mainlandChina: true);
        using var http = pool.CreateClient(allowAutoRedirect: false);
        http.Timeout = TimeSpan.FromSeconds(45);
        var transport = new ResourceProviderHttp(http) { CountryPolicy = new("CN"), SourcePriority = () => "mirrors-first" };
        using var icons = new ResourceIconService(http) { CountryPolicy = new("CN"), SourcePriority = () => "mirrors-first" };
        using var translations = new ResourceTranslationService(transport);
        // This opt-in smoke only contacts the existing Modrinth endpoints.
        const ResourceProvider provider = ResourceProvider.Modrinth;
        var catalog = new ResourceCatalogService(http, transport);
        var search = await catalog.SearchAsync(new(ResourceKind.Mod, "sodium", "1.21.1", "fabric"), stop.Token);
        AssertTrue(search.Projects.Count > 0, provider + " mirror search returned no projects.");
        AssertEqual("mod.mcimirror.top", transport.LastResolution!.SelectedHost);
        var project = search.Projects[0];
        var detail = await catalog.DetailAsync(new(project.Id, "1.21.1", "fabric"), stop.Token);
        AssertTrue(detail.Versions.Count > 0, provider + " mirror detail returned no compatible versions.");
        var version = detail.Versions.First(row => row.File is not null);
        var exact = await catalog.ReadVersionAsync(new(provider, project.Id, version.Id, ""), stop.Token);
        AssertEqual(version.Id, exact!.Id);
        AssertTrue(exact.File is { Size: > 0 });
        AssertEqual("mod.mcimirror.top", transport.LastResolution!.SelectedHost);
        if (project.IconUrl is { } url) AssertTrue((await icons.ReadAsync(new(url), stop.Token)).Image is not null, provider + " icon was unavailable.");
        var translation = await translations.ReadAsync(new(new(provider, project.Id), project.Description), stop.Token);
        Console.WriteLine($"PASS: live {provider} mirror search={search.Projects.Count} versions={detail.Versions.Count} exact-file=true icon={project.IconUrl is not null} translation={translation.Description is not null}");
    }
}

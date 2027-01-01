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
    // Opt-in integration: install into one disposable game version without ever executing a mod.
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "CA5350", Justification = "Verify the official file digest supplied for CurseForge test downloads.")]
    private static async Task LiveUnifiedHostInstall(bool sequential)
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromMinutes(6));
        string temp = CreateTempDirectory();
        try
        {
            await using var host = FoundationComposer.Compose(new InMemorySettingsPort(), LauncherDefaults.CreateSchema(),
                new LaunchProfileFilePort(Path.Combine(temp, "profiles.json")), minecraftRootDirectory: temp);
            using var installer = new MinecraftInstallService(host.Tasks, host.Downloads);
            using var app = ResourceCatalogRuntimeComposer.Compose(host: host, favoritesPath: Path.Combine(temp, "bookmarks.json"), installer: installer);
            string instance = ResourceInstanceFixture(temp);
            AssertTrue(app.Queries.TryResolve(ResourceCatalogContract.Search, out var search));
            AssertTrue(app.Queries.TryResolve(ResourceCatalogContract.Detail, out var detail));
            AssertTrue(app.Queries.TryResolve(ResourceCatalogContract.PlanMod, out var plan));
            AssertTrue(app.Commands!.TryResolve(ResourceCatalogContract.InstallMod, out var install));
            var query = new ResourceSearchQuery(ResourceKind.Mod, sequential ? "" : "Fabric API", "1.21.1", "fabric",
                sequential ? ResourceOrder.Downloads : ResourceOrder.Relevance);
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var result = await app.Queries.QueryAsync<ResourceSearchQuery, ResourceSearchResult>(search, query, cancellationToken: stop.Token);
            Console.WriteLine($"catalog ms={clock.ElapsedMilliseconds}");
            AssertTrue(result.IsSuccess, result.Error?.Message ?? "search");
            var projects = result.Value!.Projects;
            if (sequential) AssertTrue(projects.SequenceEqual(projects.OrderByDescending(project => project.Downloads)));
            AssertTrue(projects.SelectMany(project => project.Sources).GroupBy(source => source).All(group => group.Count() == 1));
            bool Has(ResourceProvider provider) => projects.Any(p => p.Sources.Any(s => s.Provider == provider));
            Console.WriteLine($"sources modrinth={Has(ResourceProvider.Modrinth)} curseforge={Has(ResourceProvider.CurseForge)}");
            AssertTrue(Has(ResourceProvider.Modrinth) && Has(ResourceProvider.CurseForge), result.Value.Notice ?? "missing provider");
            var testSources = sequential ? projects.Take(3).Select(p => p.Sources[0]).ToArray() :
                projects.SelectMany(row => row.Sources).Where(s => s is { Provider: ResourceProvider.CurseForge, ProjectId: "306612" }).Take(1).ToArray();
            AssertEqual(sequential ? 3 : 1, testSources.Length);
            var requested = new ResourceInstanceQuery(temp, "fixture", false);
            int attempted = 0, completed = 0;
            var prior = new List<ResourceFile>();
            static string Label(string text) => new(text.Take(96).Select(c =>
                char.IsLetterOrDigit(c) || " .-_+[]()".Contains(c) ? c : '_').ToArray());
            foreach (var source in testSources)
            {
                attempted++;
                string title = projects.First(row => row.Sources.Contains(source)).Title;
                Console.WriteLine($"row {attempted} {source.Provider} {Label(title)} downloads={projects.First(row => row.Sources.Contains(source)).Downloads}");
                clock.Restart();
                var versions = await app.Queries.QueryAsync<ResourceDetailQuery, ResourceDetail>(detail,
                    new(source.ProjectId, query.GameVersion, query.Loader) { Sources = [source] }, cancellationToken: stop.Token);
                AssertTrue(versions.IsSuccess, versions.Error?.Message ?? "detail");
                var compatible = versions.Value!.Versions;
                AssertTrue(compatible.All(v => v.Provider == source.Provider && v.ProjectId == source.ProjectId &&
                    v.Games.Contains(query.GameVersion) && v.Loaders.Contains(query.Loader, StringComparer.OrdinalIgnoreCase)));
                var version = compatible.FirstOrDefault(v => v.File is not null && v.Channel == "正式版") ?? compatible.FirstOrDefault(v => v.File is not null);
                if (!sequential) AssertTrue(version?.File is { Sha1.Length: 40 });
                if (version is null)
                {
                    Console.WriteLine($"row {attempted} {source.Provider} no distributable build, skipped");
                    continue;
                }
                long detailMs = clock.ElapsedMilliseconds;
                clock.Restart();
                var command = new ResourceModInstallCommand(source, sequential ? null : version.Id, requested);
                var check = await app.Queries.QueryAsync<ResourceModPlanQuery, ResourceInstallPlan>(plan, new(command), cancellationToken: stop.Token);
                AssertTrue(check.IsSuccess, check.Error?.Message ?? "plan");
                var selected = check.Value!.Versions;
                AssertTrue(selected.Count > 0);
                foreach (var item in selected)
                {
                    var file = item.File!;
                    Console.WriteLine($"  {item.Provider} {(item.ProjectId == source.ProjectId ? "main" : "dependency")} {Label(file.Name)}");
                    AssertFalse(prior.Any(p => p.Size == file.Size && (p.Sha512 is { Length: 128 } &&
                        p.Sha512.Equals(file.Sha512, StringComparison.OrdinalIgnoreCase) || p.Sha1 is { Length: 40 } &&
                        p.Sha1.Equals(file.Sha1, StringComparison.OrdinalIgnoreCase))));
                }
                long planMs = clock.ElapsedMilliseconds;
                clock.Restart();
                var installed = await app.Commands.Dispatch(install, command with
                { ExpectedPlanFingerprint = ResourceInstallPlanIdentity.Fingerprint(selected) }, cancellationToken: stop.Token).Completion;
                AssertTrue(installed.IsSuccess, installed.Error?.Message ?? "install");
                Console.WriteLine($"row {attempted} detail={detailMs}ms plan={planMs}ms install={clock.ElapsedMilliseconds}ms");
                prior.AddRange(selected.Select(v => v.File!));
                AssertEqual(prior.Count, Directory.EnumerateFiles(Path.Combine(instance, "mods"), "*.jar").Count());
                foreach (var file in prior)
                {
                    await using var input = File.OpenRead(Path.Combine(instance, "mods", file.Name));
                    AssertEqual(file.Size, input.Length);
                    string digest = file.Sha512 is { Length: 128 }
                        ? Convert.ToHexString(await SHA512.HashDataAsync(input, stop.Token))
                        : Convert.ToHexString(await SHA1.HashDataAsync(input, stop.Token));
                    AssertTrue(digest.Equals(file.Sha512 ?? file.Sha1, StringComparison.OrdinalIgnoreCase));
                }
                completed++;
                Console.WriteLine($"PASS row {attempted}, {source.Provider}, size and hash verified, installed {selected.Count}, total {prior.Count}");
            }
            AssertEqual(attempted, completed);
        }
        finally { Directory.Delete(temp, true); }
    }

    private static async Task LiveUnifiedResourceMetadata()
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        await using var host = FoundationComposer.Compose(new InMemorySettingsPort(), LauncherDefaults.CreateSchema(),
            new LaunchProfileFilePort(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"), "profiles.json")));
        using var http = host.CreateHttpClient(allowAutoRedirect: false);
        using var cache = new ResourceOnlineInformationCache();
        var transport = new ResourceProviderHttp(http);
        var catalog = WorkerResourceCatalog.Compose(http, transport, cache, () => "zh-Hans");
        var results = await catalog.SearchAsync(new(ResourceKind.Mod, "sodium", "1.21.1", "fabric"), stop.Token);
        var project = results.Projects.Single(row => row.Id == "AANobbMI");
        AssertTrue(project.Sources is [{ Provider: ResourceProvider.Modrinth, ProjectId: "AANobbMI" },
            { Provider: ResourceProvider.CurseForge }]);
        var detail = await catalog.DetailAsync(new(project.Id, "1.21.1", "fabric") { Sources = project.Sources }, stop.Token);
        AssertTrue(project.Sources.SequenceEqual(detail.Project.Sources));
        AssertTrue(detail.Versions.Any(row => row.Provider == ResourceProvider.Modrinth && row.File is { Sha512.Length: 128 }));
        AssertTrue(detail.Versions.Any(row => row.Provider == ResourceProvider.CurseForge));
        Console.WriteLine($"PASS NexaUnifiedSource projects={results.Projects.Count} versions={detail.Versions.Count} title={project.Title}");
    }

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
            var project = results.Value!.Projects.Single(row => row.Id == "AANobbMI" &&
                row.Sources.Contains(new(ResourceProvider.Modrinth, "AANobbMI")));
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
            var selectedSource = project.Sources.Single(s => s.Provider == version.Provider && s.ProjectId == version.ProjectId);
            var command = new ResourceModInstallCommand(selectedSource, version.Id, new(root, "fixture", false));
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

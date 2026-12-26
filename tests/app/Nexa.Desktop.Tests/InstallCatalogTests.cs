using Nexa.Services.Minecraft.Install;
using Nexa.Xsr;
using Nexa.Xsr.Renderer;
using Nexa.Xsr.Runtime;

namespace Nexa.Desktop.Tests;

internal static partial class Program
{
    private static void InstallCatalogRetryRemainsActionableAfterStatusSplit()
    {
        var source = new RetryInstallStatusSource();
        using var fixture = new LaunchPageFixture(new ImmediateInstanceSource([]), installSource: source);
        fixture.Shell.Renderer.ReducedMotion = true;
        Emit(fixture.Intents, "ui.navigation.download"); Emit(fixture.Intents, "ui.install.java");
        fixture.Controller.WaitUntilIdle().GetAwaiter().GetResult();
        var scene = fixture.Shell.Render(new(1024, 700));
        var retry = FindByKey(fixture.Shell, scene, "JavaMinecraftPageRetry");
        AssertEqual(XsrUiSemanticRole.Button, retry.Role);
        AssertTrue(retry.IsEnabled && retry.IsClickable);
        // The failure reads as a message with a separate, visibly styled retry action.
        AssertEqual("获取失败，请重试。", FindByKey(fixture.Shell, scene, "JavaMinecraftPageStatus").Text);
        AssertEqual("重新获取版本", retry.Text);
        AssertTrue(fixture.Shell.Renderer.Activate(retry.Entity));
        fixture.Controller.WaitUntilIdle().GetAwaiter().GetResult();
        scene = fixture.Shell.Render(new(1024, 700));
        AssertEqual("此游戏版本暂无兼容版本。", FindByKey(fixture.Shell, scene, "JavaMinecraftPageStatus").Text);
        AssertTrue(fixture.Shell.Renderer.Activate(FindByKey(fixture.Shell, scene, "JavaMinecraftPageRetry").Entity));
        fixture.Controller.WaitUntilIdle().GetAwaiter().GetResult();
        AssertTrue(SpinWait.SpinUntil(() =>
            HasKey(fixture.Shell, fixture.Shell.Render(new(1024, 700)), "CatalogRow:game:1.21.1"), TimeSpan.FromSeconds(5)));
        AssertFalse(HasKey(fixture.Shell, fixture.Shell.Render(new(1024, 700)), "JavaMinecraftPageRetry"));
        AssertTrue(source.Reads >= 3);
    }

    private sealed class RetryInstallStatusSource : IInstallCatalogSource
    {
        private int _reads;
        public int Reads => Volatile.Read(ref _reads);
        public Task<IReadOnlyList<InstallCatalogVersion>> GetGamesAsync(CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            return Interlocked.Increment(ref _reads) switch
            {
                1 => Task.FromException<IReadOnlyList<InstallCatalogVersion>>(new IOException("Controlled catalogue failure")),
                2 => Task.FromResult<IReadOnlyList<InstallCatalogVersion>>([]),
                _ => Task.FromResult<IReadOnlyList<InstallCatalogVersion>>([new("1.21.1", "release")])
            };
        }
        public Task<IReadOnlyList<InstallCatalogVersion>> GetLoadersAsync(InstallLoader loader, string game, CancellationToken token) =>
            Task.FromResult<IReadOnlyList<InstallCatalogVersion>>([]);
    }

    private sealed class ReleaseFamilySource : IInstallCatalogSource
    {
        public Task<IReadOnlyList<InstallCatalogVersion>> GetGamesAsync(CancellationToken token) =>
            Task.FromResult<IReadOnlyList<InstallCatalogVersion>>([
                new("26.2-snapshot-2", "snapshot", false), new("26.2-snapshot-1", "snapshot", false),
                new("26.1", "release"), new("26.1-rc-1", "snapshot", false),
                new("1.21.1", "release"), new("1.21.1-pre1", "snapshot", false),
                new("24w12a", "snapshot", false), new("1.20.1", "release")]);
        public Task<IReadOnlyList<InstallCatalogVersion>> GetLoadersAsync(InstallLoader loader, string game, CancellationToken token) =>
            Task.FromResult<IReadOnlyList<InstallCatalogVersion>>([]);
    }

    private static void InstallCatalogFamiliesKeepSelectionAndDisclosureSeparate()
    {
        using LaunchPageFixture fixture = new(new ImmediateInstanceSource([]), installSource: new ReleaseFamilySource());
        var shell = fixture.Shell;
        shell.Renderer.ReducedMotion = true;
        Emit(fixture.Intents, "ui.navigation.download"); Emit(fixture.Intents, "ui.install.java");
        XsrUiScene Render()
        {
            fixture.Controller.WaitUntilIdle().GetAwaiter().GetResult();
            shell.Render(new(1024, 700));
            return shell.Render(new(1024, 700));
        }
        var scene = Render();
        void Activate(string name)
        {
            var node = FindByKey(shell, scene, name);
            XsrUiPoint point = new(node.Rect.X + node.Rect.Width / 2, node.Rect.Y + node.Rect.Height / 2);
            AssertTrue(shell.Renderer.PointerPressed(point));
            shell.Renderer.PointerReleased(point);
            scene = Render();
        }
        string Draft() => shell.Tree.GetComponent<XsrUiTextInput>(FindEntity(shell, "JavaInstallVersionInput"))!.ReadDraft();
        AssertFalse(HasKey(shell, scene, "CatalogRow:game:26.1-rc-1"));
        Activate("CatalogRow:game:26.1");
        AssertEqual("26.1", Draft());
        Activate("CatalogPreviews:game:26.1");
        AssertEqual("26.1", Draft());
        AssertTrue(HasKey(shell, scene, "CatalogRow:game:26.1-rc-1"));
        Activate("CatalogPreviews:game:26.1");
        AssertFalse(HasKey(shell, scene, "CatalogRow:game:26.1-rc-1"));
        Activate("CatalogRow:game:26.2");
        AssertEqual("26.2-snapshot-2", Draft());
        Activate("CatalogPreviews:game:26.2");
        Activate("CatalogRow:game:26.2-snapshot-1");
        AssertEqual("26.2-snapshot-1", Draft());
        Activate("CatalogPreviews:game:1.21.1");
        AssertTrue(HasKey(shell, scene, "CatalogRow:game:1.21.1-pre1"));
        AssertTrue(HasKey(shell, scene, "CatalogRow:game:24w12a"));
    }

    private sealed class LargeInstallSource(int selectedIndex = 0) : IInstallCatalogSource
    {
        private int _loaderReads;
        public int LoaderReads => Volatile.Read(ref _loaderReads);
        public TaskCompletionSource<int> Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<IReadOnlyList<InstallCatalogVersion>> Loader { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<IReadOnlyList<InstallCatalogVersion>> GetGamesAsync(CancellationToken token) => Task.FromResult<IReadOnlyList<InstallCatalogVersion>>(
            Enumerable.Range(0, 10000).Select(i => new InstallCatalogVersion(i == selectedIndex ? "1.20.1" : "fixture-" + i, "release")).ToArray());
        public Task<IReadOnlyList<InstallCatalogVersion>> GetLoadersAsync(InstallLoader loader, string game, CancellationToken token)
        { Interlocked.Increment(ref _loaderReads); Started.TrySetResult(Environment.CurrentManagedThreadId); return Loader.Task.WaitAsync(token); }
    }
    private static void InstallCatalogVirtualizesAndPrefetchesOffUiThread()
    {
        LargeInstallSource source = new();
        using LaunchPageFixture fixture = new(new ImmediateInstanceSource([]), installSource: source);
        fixture.Shell.Renderer.ReducedMotion = true;
        Emit(fixture.Intents, "ui.navigation.download"); Emit(fixture.Intents, "ui.install.java");
        fixture.Controller.WaitUntilIdle().GetAwaiter().GetResult();
        XsrUiScene scene = fixture.Shell.Render(new(1024, 600));
        var host = FindEntity(fixture.Shell, "JavaMinecraftVersions");
        AssertTrue(fixture.Shell.Tree.Children(host).Count < 30);
        var search = FindEntity(fixture.Shell, "JavaInstallVersionInput");
        fixture.Shell.Renderer.Focus(search);
        fixture.Shell.Renderer.SetTextInputValue(search, "fixture-9999");
        scene = fixture.Shell.Render(new(1024, 600));
        AssertEqual("搜索版本", FindByKey(fixture.Shell, scene, "JavaInstallVersionInput").TextInput!.Value.Placeholder);
        AssertTrue(HasKey(fixture.Shell, scene, "CatalogRow:game:fixture-9999"));
        AssertFalse(HasKey(fixture.Shell, scene, "CatalogRow:game:1.20.1"));
        AssertEqual(search, fixture.Shell.Renderer.Focused);
        fixture.Shell.Renderer.SetTextInputValue(search, "");
        scene = fixture.Shell.Render(new(1024, 600));
        var row = FindByKey(fixture.Shell, scene, "CatalogRow:game:1.20.1");
        AssertTrue(row.SuppressEntryAnimation);
        int uiThread = Environment.CurrentManagedThreadId;
        AssertTrue(fixture.Shell.Renderer.Activate(row.Entity));
        scene = fixture.Shell.Render(new(1024, 600));
        AssertFalse(source.Loader.Task.IsCompleted);
        AssertTrue(source.Started.Task.Wait(TimeSpan.FromSeconds(5)));
        AssertTrue(uiThread != source.Started.Task.Result);
        AssertTrue(IsVisible(fixture.Shell, "JavaFabricTab"));
        AssertEqual("版本名称", FindByKey(fixture.Shell, scene, "JavaInstallVersionInput").TextInput!.Value.Placeholder);
        AssertEqual(row.Entity, FindByKey(fixture.Shell, scene, "CatalogRow:game:1.20.1").Entity);
        // Same game toggles off immediately and cancels its background generation.
        fixture.Shell.Renderer.Activate(row.Entity); scene = fixture.Shell.Render(new(1024, 600));
        AssertEqual(1, FindByKey(fixture.Shell, scene, "JavaInstallPager").Pager!.Value.PageCount);
        fixture.Shell.Renderer.Activate(row.Entity); fixture.Shell.Render(new(1024, 600));
        Emit(fixture.Intents, "ui.install.page.fabric");
        scene = fixture.Shell.Render(new(1024, 600));
        AssertTrue(source.LoaderReads > 0);
        AssertEqual("正在获取 Fabric 版本…", FindByKey(fixture.Shell, scene, "JavaFabricPageStatus").Text);
        var loading = FindByKey(fixture.Shell, scene, "JavaFabricPageStatus");
        AssertEqual(XsrUiSemanticRole.Text, loading.Role);
        AssertTrue(loading.IsEnabled);
        AssertFalse(loading.IsClickable);
        AssertTrue(IsVisible(fixture.Shell, "JavaForgeTab"));
        source.Loader.SetResult([new("0.16.0", "Fabric")]);
        fixture.Controller.WaitUntilIdle().GetAwaiter().GetResult();
        int completedReads = source.LoaderReads;
        scene = fixture.Shell.Render(new(1024, 600));
        var loaderRow = FindByKey(fixture.Shell, scene, "CatalogRow:loader:0.16.0").Entity;
        fixture.Shell.Renderer.Activate(loaderRow); fixture.Shell.Render(new(1024, 600));
        AssertTrue(IsVisible(fixture.Shell, "JavaFabricApiTab"));
        fixture.Shell.Renderer.Activate(loaderRow); fixture.Shell.Render(new(1024, 600));
        AssertFalse(IsVisible(fixture.Shell, "JavaFabricApiTab")); AssertTrue(IsVisible(fixture.Shell, "JavaForgeTab"));
        Emit(fixture.Intents, "ui.install.page.minecraft"); fixture.Shell.Render(new(1024, 600));
        Emit(fixture.Intents, "ui.install.page.fabric"); scene = fixture.Shell.Render(new(1024, 600));
        AssertEqual(completedReads, source.LoaderReads);
        AssertEqual(loaderRow, FindByKey(fixture.Shell, scene, "CatalogRow:loader:0.16.0").Entity);
        Emit(fixture.Intents, "ui.install.page.minecraft"); scene = fixture.Shell.Render(new(1024, 600));
        var page = FindByKey(fixture.Shell, scene, "JavaMinecraftPage");
        double extent = page.Scroll!.Value.ContentHeight;
        AssertTrue(extent > 499000);
        AssertTrue(fixture.Shell.Renderer.PointerScroll(new(page.Rect.X + 50, page.Rect.Y + 100), 250000));
        scene = fixture.Shell.Render(new(1024, 600));
        AssertTrue(fixture.Shell.Tree.Children(host).Count < 30);
        AssertTrue(scene.Nodes.Any(node => node.Text is { } text && text.StartsWith("fixture-500", StringComparison.Ordinal)));
        AssertClose(extent, FindByKey(fixture.Shell, scene, "JavaMinecraftPage").Scroll!.Value.ContentHeight);
    }
    private static void InstallCatalogReturnsToSelectedGameAndLoader()
    {
        LargeInstallSource source = new(5000);
        source.Loader.SetResult(Enumerable.Range(0, 500).Select(i => new InstallCatalogVersion("build-" + i, "fixture")).ToArray());
        using LaunchPageFixture fixture = new(new ImmediateInstanceSource([]), installSource: source);
        fixture.Shell.Renderer.ReducedMotion = true;
        Emit(fixture.Intents, "ui.navigation.download"); Emit(fixture.Intents, "ui.install.java");
        fixture.Controller.WaitUntilIdle().GetAwaiter().GetResult();
        fixture.Shell.Renderer.SetTextInputValue(FindEntity(fixture.Shell, "JavaInstallVersionInput"), "1.20.1");
        XsrUiScene scene = fixture.Shell.Render(new(1024, 600));
        fixture.Shell.Renderer.Activate(FindByKey(fixture.Shell, scene, "CatalogRow:game:1.20.1").Entity);
        fixture.Controller.WaitUntilIdle().GetAwaiter().GetResult();
        scene = fixture.Shell.Render(new(1024, 600));
        AssertTrue(FindByKey(fixture.Shell, scene, "CatalogRow:game:1.20.1").IsSelected);
        Emit(fixture.Intents, "ui.install.page.fabric"); scene = fixture.Shell.Render(new(1024, 600));
        XsrUiEntityId fabric = FindEntity(fixture.Shell, "JavaFabricPage");
        fixture.Shell.Tree.GetComponent<XsrUiScroll>(fabric)!.OffsetY = 15000;
        scene = fixture.Shell.Render(new(1024, 600));
        fixture.Shell.Renderer.Activate(FindByKey(fixture.Shell, scene, "CatalogRow:loader:build-300").Entity);
        fixture.Shell.Render(new(1024, 600));
        fixture.Shell.Tree.GetComponent<XsrUiScroll>(fabric)!.OffsetY = 0;
        fixture.Shell.Render(new(1024, 600));
        Emit(fixture.Intents, "ui.install.page.minecraft"); scene = fixture.Shell.Render(new(1024, 600));
        AssertTrue(FindByKey(fixture.Shell, scene, "CatalogRow:game:1.20.1").IsSelected);
        Emit(fixture.Intents, "ui.install.page.fabric"); scene = fixture.Shell.Render(new(1024, 600));
        AssertTrue(FindByKey(fixture.Shell, scene, "CatalogRow:loader:build-300").IsSelected);
        AssertTrue(fixture.Shell.Tree.GetComponent<XsrUiScroll>(fabric)!.OffsetY > 14000);
    }
    private static void InstallCatalogCanDeselectBuildMissingFromRefresh()
    {
        Check(null, canRetry: false);
        Check([], canRetry: true);
        Check([new("fixture.2", "Fabric", Warning: "partial")], canRetry: true);

        static void Check(IReadOnlyList<InstallCatalogVersion>? refreshed, bool canRetry)
        {
            var source = new FixtureInstallSource { FabricVersions = [new("removed.1", "Fabric")] };
            using var fixture = new LaunchPageFixture(new ImmediateInstanceSource([]), installSource: source);
            fixture.Shell.Renderer.ReducedMotion = true;
            Emit(fixture.Intents, "ui.navigation.download");
            fixture.Controller.WaitUntilIdle().GetAwaiter().GetResult();
            var scene = fixture.Shell.Render(new(800, 600));
            AssertTrue(fixture.Shell.Renderer.Activate(FindByKey(fixture.Shell, scene, "CatalogRow:game:1.20.1").Entity));
            fixture.Controller.WaitUntilIdle().GetAwaiter().GetResult();
            fixture.Shell.Render(new(800, 600));
            Emit(fixture.Intents, "ui.install.page.fabric");
            fixture.Controller.WaitUntilIdle().GetAwaiter().GetResult();
            scene = fixture.Shell.Render(new(800, 600));
            AssertTrue(fixture.Shell.Renderer.Activate(FindByKey(fixture.Shell, scene, "CatalogRow:loader:removed.1").Entity));
            fixture.Controller.WaitUntilIdle().GetAwaiter().GetResult();
            scene = fixture.Shell.Render(new(800, 600));
            AssertTrue(FindByKey(fixture.Shell, scene, "CatalogRow:loader:removed.1").IsSelected);
            source.FabricVersions = refreshed;
            var commands = fixture.InstallCatalog.Commands;
            AssertTrue(commands.TryResolve(InstallCatalogRoutes.Read, out var read));
            var refresh = new InstallCatalogReadCommand("1.20.1", InstallLoader.Fabric, true);
            AssertTrue(commands.Dispatch(read, refresh).Completion.GetAwaiter().GetResult().IsSuccess);
            scene = fixture.Shell.Render(new(800, 600));
            var selected = FindByKey(fixture.Shell, scene, "CatalogRow:loader:removed.1");
            AssertTrue(selected.IsSelected && selected.IsEnabled);
            if (canRetry)
            {
                var retry = FindByKey(fixture.Shell, scene, "JavaFabricPageRetry");
                AssertTrue(retry.IsEnabled && retry.IsClickable);
                AssertTrue(retry.Rect.Y + retry.Rect.Height <= selected.Rect.Y);
                source.FabricVersions = null;
                AssertTrue(fixture.Shell.Renderer.Activate(retry.Entity));
                fixture.Controller.WaitUntilIdle().GetAwaiter().GetResult();
                scene = fixture.Shell.Render(new(800, 600));
                AssertFalse(HasKey(fixture.Shell, scene, "JavaFabricPageRetry"));
                selected = FindByKey(fixture.Shell, scene, "CatalogRow:loader:removed.1");
                AssertTrue(selected.IsSelected && selected.IsEnabled);
            }
            else AssertFalse(HasKey(fixture.Shell, scene, "JavaFabricPageRetry"));
            AssertTrue(fixture.Shell.Renderer.Activate(selected.Entity));
            fixture.Controller.WaitUntilIdle().GetAwaiter().GetResult();
            scene = fixture.Shell.Render(new(800, 600));
            AssertFalse(HasKey(fixture.Shell, scene, "CatalogRow:loader:removed.1"));
            AssertTrue(HasKey(fixture.Shell, scene, "CatalogRow:loader:fixture.2"));
            AssertFalse(IsVisible(fixture.Shell, "JavaFabricApiTab"));
        }
    }

    private static void InstallCatalogChecksBridgeSelection()
    {
        var requested = new TaskCompletionSource<MinecraftInstallCommand>(TaskCreationOptions.RunContinuationsAsynchronously);
        var commands = new XsrCommandRouterBuilder();
        commands.Register<MinecraftInstallCommand>(MinecraftInstallRoutes.Run, (command, _) =>
        {
            requested.TrySetResult(command);
            return ValueTask.FromResult(XsrResult.Success());
        });
        using LaunchPageFixture fixture = new(new ImmediateInstanceSource([]), installSource: new BridgeInstallSource(),
            regionalPolicy: new("CN"), installRunCommands: commands.Build(new NoopDispatchObserver()));
        fixture.Shell.Renderer.ReducedMotion = true;
        // Cover the retained loader editor surface; CN new-install navigation has its own guide tests.
        fixture.Shell.Stage.Navigation.Replace(fixture.Shell.Tree.LiveEntities.Single(entity => fixture.Shell.Tree.Name(entity) == "JavaInstallPage"));
        fixture.Shell.Render(new(1024, 600));
        fixture.Controller.WaitUntilIdle().GetAwaiter().GetResult();
        void Select(string id)
        {
            var scene = fixture.Shell.Render(new(1024, 600));
            if (id == "loader:0.16.0") fixture.Shell.Renderer.ReducedMotion = false;
            AssertTrue(fixture.Shell.Renderer.Activate(FindByKey(fixture.Shell, scene, "CatalogRow:" + id).Entity));
            scene = fixture.Shell.Render(new(1024, 600));
            if (id == "loader:0.16.0")
            {
                var pager = FindByKey(fixture.Shell, scene, "JavaInstallPager").Pager!.Value;
                AssertEqual((double)pager.PageIndex, pager.Position);
                fixture.Shell.Renderer.ReducedMotion = true;
                foreach (var node in scene.Nodes)
                    if (fixture.Shell.Tree.GetComponent<XsrUiSegmentReveal>(node.Entity) is { } reveal)
                        fixture.Shell.Renderer.SetSegmentRevealProgress(node.Entity, reveal.Expanded ? 1 : 0);
                fixture.Shell.Render(new(1024, 600));
            }
        }
        Select("game:1.20.1"); fixture.Controller.WaitUntilIdle().GetAwaiter().GetResult();
        Emit(fixture.Intents, "ui.install.page.fabric"); Select("loader:0.16.0");
        AssertFalse(IsVisible(fixture.Shell, "JavaOptiFineTab"));
        AssertTrue(IsVisible(fixture.Shell, "JavaFabricApiTab"));
        if (!Nexa.Services.RegionalPolicy.Current.IsMainlandChina)
        {
            AssertFalse(IsVisible(fixture.Shell, "JavaOptiFabricTab"));
            return;
        }
        AssertTrue(IsVisible(fixture.Shell, "JavaOptiFabricTab"));
        Emit(fixture.Intents, "ui.install.page.optifabric");
        var bridgeScene = fixture.Shell.Render(new(800, 600));
        var notice = FindByKey(fixture.Shell, bridgeScene, "JavaOptiFabricPageStatus");
        var row = FindByKey(fixture.Shell, bridgeScene, "CatalogRow:loader:1.14.3");
        AssertTrue(notice.Text!.Contains("OptiFine", StringComparison.Ordinal));
        AssertFalse(HasKey(fixture.Shell, bridgeScene, "JavaOptiFabricPageRetry"));
        AssertTrue(notice.Rect.Height > 0 && row.Rect.Y >= notice.Rect.Y + notice.Rect.Height && row.Rect.Y < 360);
        Select("loader:1.14.3");
        AssertTrue(IsVisible(fixture.Shell, "JavaOptiFineTab"));
        Emit(fixture.Intents, "ui.install.page.optifine"); Select("loader:1.20.1_HD_U_I6");
        fixture.Controller.WaitUntilIdle().GetAwaiter().GetResult();
        var selectedScene = fixture.Shell.Render(new(800, 600));
        var optiFine = FindByKey(fixture.Shell, selectedScene, "CatalogRow:loader:1.20.1_HD_U_I6");
        AssertTrue(optiFine.IsSelected && optiFine.IsEnabled);
        AssertFalse(HasKey(fixture.Shell, selectedScene, "JavaLoaderOptiFine"));
        AssertFalse(HasKey(fixture.Shell, selectedScene, "JavaOptiFinePageStatus"));
        AssertEqual("模组 · OptiFabric", FindByKey(fixture.Shell, selectedScene, "CatalogDetail:loader:1.20.1_HD_U_I6").Text);
        var draft = fixture.Store.Read<MinecraftInstallDraftSnapshot>(fixture.Store.Resolve(MinecraftInstallDraftContract.StateKey)).Value!;
        AssertEqual(InstallLoader.Fabric, draft.PrimaryLoader!.Value);
        AssertEqual("1.20.1_HD_U_I6", draft.Builds[InstallLoader.OptiFine]);
        AssertTrue(draft.Addons.SequenceEqual([InstallLoader.OptiFabric]));
        AssertTrue(fixture.Shell.Renderer.Activate(FindByKey(fixture.Shell, selectedScene, "JavaInstallStart").Entity));
        AssertTrue(SpinWait.SpinUntil(() =>
        {
            fixture.Shell.Render(new(800, 600));
            return requested.Task.IsCompleted;
        }, TimeSpan.FromSeconds(4)));
        var request = requested.Task.GetAwaiter().GetResult();
        AssertEqual(InstallLoader.Fabric, request.Loader!.Value);
        AssertEqual("0.16.0", request.LoaderBuild);
        var mods = request.Addons!.ToDictionary(item => item.Kind, item => item.Version);
        AssertEqual(2, mods.Count);
        AssertEqual("1.14.3", mods[InstallLoader.OptiFabric]);
        AssertEqual("1.20.1_HD_U_I6", mods[InstallLoader.OptiFine]);
        Select("loader:1.20.1_HD_U_I6");
        AssertFalse(FindByKey(fixture.Shell, fixture.Shell.Render(new(800, 600)), "CatalogRow:loader:1.20.1_HD_U_I6").IsSelected);
        Select("loader:1.20.1_HD_U_I6");
        AssertTrue(IsVisible(fixture.Shell, "JavaFabricApiTab")); AssertTrue(IsVisible(fixture.Shell, "JavaOptiFabricTab"));
        Emit(fixture.Intents, "ui.install.page.optifabric"); Select("loader:1.14.3");
        AssertFalse(IsVisible(fixture.Shell, "JavaOptiFineTab"));
        Select("loader:1.14.3"); Emit(fixture.Intents, "ui.install.page.optifine");
        var scene = fixture.Shell.Render(new(1024, 600));
        AssertFalse(FindByKey(fixture.Shell, scene, "CatalogRow:loader:1.20.1_HD_U_I6").IsSelected);
        Emit(fixture.Intents, "ui.install.loader.vanilla");
        Emit(fixture.Intents, "ui.install.page.forge"); Select("loader:fixture");
        scene = fixture.Shell.Render(new(1024, 600));
        AssertFalse(IsVisible(fixture.Shell, "JavaOptiFineTab"));
        Emit(fixture.Intents, "ui.page.back"); fixture.Shell.Render(new(1024, 600));
        Emit(fixture.Intents, "ui.install.java"); scene = fixture.Shell.Render(new(1024, 600));
        // Mainland China keeps the regular Java installation page; there is no Store-guide detour.
        AssertTrue(HasKey(fixture.Shell, scene, "JavaInstallPage"));
        AssertEqual(1, fixture.Shell.Stage.Navigation.Depth);
    }
    private sealed class BridgeInstallSource : IInstallCatalogSource
    {
        public Task<IReadOnlyList<InstallCatalogVersion>> GetGamesAsync(CancellationToken token) => Task.FromResult<IReadOnlyList<InstallCatalogVersion>>([new("1.20.1", "release")]);
        public Task<IReadOnlyList<InstallCatalogVersion>> GetLoadersAsync(InstallLoader loader, string game, CancellationToken token) =>
            Task.FromResult<IReadOnlyList<InstallCatalogVersion>>([loader switch
            {
                InstallLoader.Fabric => new("0.16.0", "Fabric"),
                InstallLoader.OptiFabric => new("1.14.3", "Fabric >=0.8.0", FabricRequirement: ">=0.8.0"),
                InstallLoader.OptiFine => new("1.20.1_HD_U_I6", "Forge 47.2.18", ForgeRequirement: "47.2.18"),
                _ => new("fixture", "")
            }]);
    }
    private sealed class FixtureInstallSource : IInstallCatalogSource
    {
        public IReadOnlyList<InstallCatalogVersion>? FabricVersions { get; set; }
        public string? CompatibleForgeBuild { get; init; }

        public Task<IReadOnlyList<InstallCatalogVersion>> GetGamesAsync(CancellationToken token) =>
            Task.FromResult<IReadOnlyList<InstallCatalogVersion>>([new("1.21.1", "release"), new("1.20.6", "release"), new("1.20.1", "release")]);
        public Task<IReadOnlyList<InstallCatalogVersion>> GetLoadersAsync(InstallLoader loader, string game, CancellationToken token) =>
            Task.FromResult<IReadOnlyList<InstallCatalogVersion>>(loader == InstallLoader.Fabric && FabricVersions is not null
                ? FabricVersions
                : [new("fixture.1", loader.ToString(), ForgeRequirement: loader == InstallLoader.OptiFine ? CompatibleForgeBuild : null), new("fixture.2", loader.ToString())]);
    }
}

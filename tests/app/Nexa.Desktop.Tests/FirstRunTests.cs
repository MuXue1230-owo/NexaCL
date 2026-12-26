using Nexa.Desktop.Ui;
using Nexa.Services.Composition;
using Nexa.Services.Files;
using Nexa.Services.Setup;
using Nexa.Xsr.Renderer;
using Nexa.Xsr.State;

namespace Nexa.Desktop.Tests;

internal static partial class Program
{
    private static void PortableRootUsesStableExecutable()
    {
        string root = Directory.CreateTempSubdirectory("NexaCL 启动器 日本語 Ω-").FullName;
        try
        {
            string slot = Path.Combine(root, ".nexa-slot-" + new string('a', 32));
            string exe = Nexa.Platform.Updates.PortableUpdateInstallation.Executable(slot);
            string bootstrap = Nexa.Platform.Updates.PortableUpdateInstallation.Executable(root);
            AssertEqual(root, Nexa.Platform.Updates.PortableUpdateInstallation.ResolveRoot(bootstrap));
            AssertEqual(root, Nexa.Platform.Updates.PortableUpdateInstallation.ResolveRoot(exe));
            AssertEqual(root, Nexa.Platform.Updates.PortableUpdateInstallation.ResolveDataRoot(exe, null));
            var portable = new AppFolders(root, null, null, portable: true);
            AssertTrue(portable.IsPortable);
            AssertEqual(root, portable.Root);
            AssertEqual(Path.Combine(root, "settings"), portable.ResolveSafePath(FolderNames.Settings, ""));
            AssertEqual(Path.Combine(root, "cache"), portable.CacheDirectory);
            AssertEqual(Path.Combine(root, ".minecraft"), portable.MinecraftRootDirectory);
            AssertTrue(portable.LocatorPath.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal));
            AssertFalse(Directory.EnumerateFileSystemEntries(root).Any());
            Directory.CreateDirectory(slot);
            File.WriteAllText(Path.Combine(root, "NexaCL.install"), "[Setup]\r\nScope=machine\r\n");
            foreach (var executable in new[] { bootstrap, exe })
            {
                AssertTrue(Nexa.Platform.Updates.PortableUpdateInstallation.ResolveDataRoot(executable, null) is null);
                AssertTrue(Nexa.Platform.Updates.PortableUpdateInstallation.ResolveRoot(executable) is null);
            }
            AssertThrows<UnauthorizedAccessException>(() => Nexa.Platform.Updates.PortableUpdateDirectory.Open(root));
            AssertThrows<UnauthorizedAccessException>(() => Nexa.Platform.Updates.PortableUpdateDirectory.Open(slot));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    private static void FirstRunOffersIndependentLocations()
    {
        using var fixture = new LaunchPageFixture(new ImmediateInstanceSource([]));
        var shell = fixture.Shell;
        shell.Renderer.ReducedMotion = true;
        string root = fixture.TemporaryDirectory;
        string data = Path.Combine(root, "app"), cache = Path.Combine(root, "cache {state test}"),
            games = Path.Combine(root, "我的游戏"), locator = Path.Combine(root, "locator.json");
        var picks = new Queue<string>([cache, games, data, cache]);
        var service = new FirstRunService(Path.Combine(root, "initial"), locator);
        using var controller = new FirstRunController(shell, fixture.Intents, fixture.Store,
            FirstRunRuntimeComposer.Compose(service), service.Read(), () => Task.FromResult<string?>(picks.Dequeue()), () => { });
        XsrUiScene Click(string command)
        {
            Emit(fixture.Intents, "ui.setup." + command);
            shell.Render(new(840, 530));
            return shell.Render(new(840, 530));
        }
        var scene = Click("next");
        AssertTrue(FindByKey(shell, scene, "SetupBrowseMinecraft").IsEnabled);
        Click("browse.cache"); Click("browse.minecraft");
        scene = Click("browse");
        AssertEqual(cache, FindByKey(shell, scene, "SetupCachePath").Label);
        AssertEqual(games, FindByKey(shell, scene, "SetupMinecraftPath").Label);
        AssertTrue(FindByKey(shell, scene, "SetupCachePath").Text!.EndsWith("cache {state test}", StringComparison.Ordinal));
        AssertTrue(FindByKey(shell, scene, "SetupMinecraftPath").Text!.EndsWith("我的游戏", StringComparison.Ordinal));
        AssertTrue(FindByKey(shell, scene, "SetupBrowseCache").Label!.EndsWith(cache, StringComparison.Ordinal));
        scene = Click("reset.cache");
        AssertEqual(Path.Combine(data, "cache"), FindByKey(shell, scene, "SetupCachePath").Label);
        Click("browse.cache");
        Click("next");
        scene = Click("next");
        string summary = FindByKey(shell, scene, "SetupSummary").Label!;
        AssertTrue(summary.Contains(cache, StringComparison.Ordinal) && summary.Contains(games, StringComparison.Ordinal));
        AssertFalse(File.Exists(locator));
        Click("next");
        AssertTrue(SpinWait.SpinUntil(() => { shell.Render(new(840, 530)); return controller.Completed; }, TimeSpan.FromSeconds(10)));
        AppFolders saved = LauncherStorageLocation.ReadFolders(locator)!;
        AssertEqual(data, saved.Root); AssertEqual(cache, saved.CacheDirectory); AssertEqual(games, saved.MinecraftRootDirectory);
    }

    private static void FirstRunKeepsDraftsAndCommitsOnlyAtFinish()
    {
        string temp = Path.Combine(Path.GetTempPath(), "nexa-setup-ui-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            foreach (bool finish in new[] { false, true })
            {
                var context = new XsrUiRuntimeContext();
                XsrStateStoreBuilder builder = new(); LaunchPageState.DeclareState(builder);
                var store = builder.Build(context.StateBridge);
                var intents = new DesktopUiIntentSink();
                var shell = NxmlShellComposer.Compose(store, context, intentSink: intents);
                shell.Renderer.ReducedMotion = true;
                string chosen = Path.Combine(temp, finish ? "finish" : "cancel");
                string locator = Path.Combine(temp, "storage.json");
                var service = new FirstRunService(Path.Combine(temp, "initial"), locator);
                bool closed = false;
                using var page = new FirstRunController(shell, intents, store, FirstRunRuntimeComposer.Compose(service), service.Read(), () => Task.FromResult<string?>(chosen), () => closed = true);
                void Click(string command) { Emit(intents, "ui.setup." + command); shell.Render(new(760, 500)); }
                var welcome = shell.Render(new(760, 500));
                var frame = FindByKey(shell, welcome, "SetupFrame").Rect;
                var hero = FindByKey(shell, welcome, "SetupHero").Rect;
                AssertTrue(Math.Abs(hero.Y + hero.Height / 2 - frame.Y - frame.Height / 2) < .5);
                AssertFalse(File.Exists(locator));
                Click("next"); Click("browse"); shell.Render(new(760, 500));
                Click("next");
                AssertEqual(2, page.Step);
                var scene = shell.Render(new(760, 500));
                var privacy = FindByKey(shell, scene, "SetupPrivate");
                AssertTrue(privacy.IsSelected && privacy.Role == XsrUiSemanticRole.RadioButton);
                AssertFalse(FindByKey(shell, scene, "SetupShare").IsSelected);
                AssertTrue(FindByKey(shell, scene, "SetupStage2").Rect.Width > FindByKey(shell, scene, "SetupStage3").Rect.Width);
                AssertTrue(FindByKey(shell, scene, "SetupStep").Label!.Contains("3 / 4", StringComparison.Ordinal));
                var roomy = shell.Render(new(1000, 640));
                var form = FindByKey(shell, roomy, "SetupForm");
                AssertContains(form.Rect, FindByKey(shell, roomy, "SetupShare").Rect);
                AssertContains(form.Rect, FindByKey(shell, roomy, "SetupPrivate").Rect);
                Click("share");
                scene = shell.Render(new(760, 500));
                AssertTrue(FindByKey(shell, scene, "SetupShare").IsSelected);
                AssertFalse(FindByKey(shell, scene, "SetupPrivate").IsSelected);
                Click("back");
                scene = shell.Render(new(760, 500));
                AssertEqual(chosen, FindByKey(shell, scene, "SetupPath").Label);
                Click("next"); Click("next");
                scene = shell.Render(new(760, 500));
                AssertTrue(FindByKey(shell, scene, "SetupSummary").Text!.Contains("必要遥测：已启用", StringComparison.Ordinal));
                AssertTrue(FindByKey(shell, scene, "SetupSummary").Text!.Contains("诊断信息：已启用", StringComparison.Ordinal));
                var next = FindByKey(shell, scene, "SetupNext");
                AssertEqual(XsrUiTextAlignment.Center, shell.Tree.GetComponent<XsrUiVisualStyle>(next.Entity)!.TextAlignment);
                AssertTrue(next.Rect.Y + next.Rect.Height <= 500);
                // Hovering the primary action keeps white text on an accent fill instead of the
                // pale secondary tint, which made the enabled button read as disabled.
                foreach (var accent in Enum.GetValues<XsrUiAccent>())
                {
                    shell.Renderer.ColorScheme = new(false, accent);
                    var themed = FindByKey(shell, shell.Render(new(760, 500)), "SetupNext").VisualStyle;
                    AssertTrue(themed.Hover.Alpha == 255 && AppearanceContrast(themed.Foreground, themed.Hover) >= 3);
                }
                shell.Renderer.ColorScheme = default;
                AssertFalse(File.Exists(locator));
                if (finish)
                {
                    Click("next");
                    AssertTrue(SpinWait.SpinUntil(() => { shell.Render(new(760, 500)); return closed; }, TimeSpan.FromSeconds(10)));
                    AssertTrue(page.Completed);
                    AssertEqual(chosen, LauncherStorageLocation.Read(locator));
                }
            }
            AssertFalse(Directory.Exists(Path.Combine(temp, "cancel")));
        }
        finally { Directory.Delete(temp, true); }
    }
}

using Nexa.Desktop.Ui;
using Nexa.Services.Settings;
using Nexa.Services.Updates;
using Nexa.Sidecar.Protocol;
using Nexa.Xsr;
using Nexa.Xsr.Renderer;
using Nexa.Xsr.Runtime;

namespace Nexa.Desktop.Tests;

internal static partial class Program
{
    private static void UnifiedUpdatesSerializeFailuresAndRestart()
    { RunUnifiedUpdateQueue(false); RunUnifiedUpdateQueue(true); }

    private static void AutomaticUpdateIgnoresSupersededHistory()
    {
        foreach (var (version, phase) in new[] { ("2.0.0.alpha.34", "complete"), ("2.0.0.alpha.33", "rolledback"),
            ("2.0.0.alpha.34", "paused"), ("2.0.0.alpha.36", "failed") })
        {
            using var fixture = new LaunchPageFixture(new ImmediateInstanceSource([]));
            using var settings = new SettingsPageController(fixture.Shell, fixture.Intents, fixture.Foundation.Queries,
                fixture.Foundation.Commands, fixture.Store, fixture.Feedback);
            fixture.Shell.Renderer.ReducedMotion = true;
            List<string> installs = [];
            var launcher = new QueuedLauncherFixture(installs, new(version, "alpha", phase, true, true));
            var queries = new XsrQueryRouterBuilder();
            queries.Register<NexaUpdateQuery, NexaUpdateStatus>(NexaUpdateContract.Check, (_, _) =>
                new(XsrResult.Success(new NexaUpdateStatus(new("2.0.0.alpha.37", "https://example.invalid/setup",
                    "https://example.invalid/zip", "https://example.invalid/notes")))));
            int restarts = 0;
            settings.ConfigureUpdates(queries.Build(new NoopDispatchObserver()), new("2.0.0.alpha.36", "win-x64", "alpha"),
                _ => { }, launcher, () => restarts++);
            fixture.Shell.Stage.Navigation.Replace(settings.Page);
            var scene = fixture.Shell.Render(new(1040, 1200));
            Emit(fixture.Intents, "ui.settings.section", FindByKey(fixture.Shell, scene, "SettingsNav.advanced").Entity);
            AssertTrue(SpinWait.SpinUntil(() =>
            {
                scene = fixture.Shell.Render(new(1040, 1200));
                return scene.Nodes.Any(node => node.Text?.Contains("2.0.0.alpha.37", StringComparison.Ordinal) == true);
            }, TimeSpan.FromSeconds(5)));
            AssertEqual(0, installs.Count);
            AssertFalse(HasKey(fixture.Shell, scene, "SettingsRestartAllUpdates"));
            AssertFalse(HasKey(fixture.Shell, scene, "SettingsInstallUpdate"));
            AssertTrue(HasKey(fixture.Shell, scene, "SettingsInstallAllUpdates"));
            AssertFalse(HasKey(fixture.Shell, scene, "SettingsDownloadUpdate"));
            var more = FindByKey(fixture.Shell, scene, "SettingsUpdateMore").Entity;
            Emit(fixture.Intents, "ui.settings.update.more", more);
            scene = fixture.Shell.Render(new(1040, 1200));
            AssertTrue(HasKey(fixture.Shell, scene, "SettingsDownloadUpdate"));
            AssertTrue(HasKey(fixture.Shell, scene, "SettingsPortableUpdate"));
            AssertTrue(HasKey(fixture.Shell, scene, "SettingsUpdateNotes"));
            AssertFalse(HasKey(fixture.Shell, scene, "SettingsRollbackUpdate"));
            AssertEqual(0, installs.Count);
            Emit(fixture.Intents, "ui.settings.update.more", more);
            scene = fixture.Shell.Render(new(1040, 1200));
            AssertFalse(HasKey(fixture.Shell, scene, "SettingsDownloadUpdate"));
            Emit(fixture.Intents, "ui.settings.update.all", FindByKey(fixture.Shell, scene, "SettingsInstallAllUpdates").Entity);
            fixture.Shell.Render(new(1040, 1200));
            AssertEqual(1, installs.Count);
            AssertEqual("2.0.0.alpha.37", launcher.RequestedVersion);
            AssertEqual(0, restarts);
            launcher.Complete();
            AssertTrue(SpinWait.SpinUntil(() =>
            {
                scene = fixture.Shell.Render(new(1040, 1200));
                return HasKey(fixture.Shell, scene, "SettingsRestartAllUpdates");
            }, TimeSpan.FromSeconds(5)));
            AssertFalse(HasKey(fixture.Shell, scene, "SettingsInstallAllUpdates"));
            AssertFalse(HasKey(fixture.Shell, scene, "SettingsInstallUpdate"));
            AssertFalse(HasKey(fixture.Shell, scene, "SettingsCheckUpdate"));
            Emit(fixture.Intents, "ui.settings.update.restartAll", FindByKey(fixture.Shell, scene, "SettingsRestartAllUpdates").Entity);
            fixture.Shell.Render(new(1040, 1200));
            AssertEqual(1, restarts);
        }
    }

    private static void UpdateCenterHidesIdleBulkActions()
    {
        using var fixture = new LaunchPageFixture(new ImmediateInstanceSource([]));
        using var settings = new SettingsPageController(fixture.Shell, fixture.Intents, fixture.Foundation.Queries,
            fixture.Foundation.Commands, fixture.Store, fixture.Feedback);
        fixture.Shell.Renderer.ReducedMotion = true;
        var queries = new XsrQueryRouterBuilder();
        queries.Register<NexaUpdateQuery, NexaUpdateStatus>(NexaUpdateContract.Check, (_, _) => new(XsrResult.Success(new NexaUpdateStatus(null))));
        settings.ConfigureUpdates(queries.Build(new NoopDispatchObserver()), new("2.0.0.alpha.29", "linux-x64", "alpha"), _ => { }, null, () => { }, _ => { });
        var components = new PreviewSidecarUpdates { Snapshot = new("checked", [new("Market", "1", null, "current", false)]) };
        settings.ConfigureSidecarUpdates(components, () => { });
        fixture.Shell.Stage.Navigation.Replace(settings.Page);
        var scene = fixture.Shell.Render(new(1040, 1200));
        Emit(fixture.Intents, "ui.settings.section", FindByKey(fixture.Shell, scene, "SettingsNav.advanced").Entity);
        Emit(fixture.Intents, "ui.settings.update.check", FindByKey(fixture.Shell, fixture.Shell.Render(new(1040, 1200)), "SettingsCheckUpdate").Entity);
        AssertTrue(SpinWait.SpinUntil(() => fixture.Shell.Render(new(1040, 1200)).Nodes.Any(node =>
            fixture.Shell.Tree.Name(node.Entity) == "SettingsUpdateHeading" && node.Text == "已是最新版本"), TimeSpan.FromSeconds(5)));
        scene = fixture.Shell.Render(new(1040, 1200));
        AssertTrue(HasKey(fixture.Shell, scene, "SettingsCheckUpdate"));
        AssertFalse(HasKey(fixture.Shell, scene, "SettingsInstallAllUpdates"));
        AssertFalse(HasKey(fixture.Shell, scene, "SettingsRestartAllUpdates"));
        AssertOnlySummary();

        // A failed transport can leave the last successful snapshot untouched.
        components.CheckError = new IOException("offline");
        AssertTrue(fixture.Shell.Renderer.Activate(FindByKey(fixture.Shell, scene, "SettingsCheckUpdate").Entity));
        AssertTrue(SpinWait.SpinUntil(() =>
        {
            scene = fixture.Shell.Render(new(1040, 1200));
            return FindByKey(fixture.Shell, scene, "SettingsUpdateHeading").Text == "部分更新未能检查";
        }, TimeSpan.FromSeconds(5)));
        AssertEqual("检查失败", FindByKey(fixture.Shell, scene, "SidecarUpdateStatus").Text);
        AssertFalse(HasKey(fixture.Shell, scene, "SettingsLauncherUpdateRow"));
        components.CheckError = null;
        AssertTrue(fixture.Shell.Renderer.Activate(FindByKey(fixture.Shell, scene, "SettingsCheckUpdate").Entity));
        AssertTrue(SpinWait.SpinUntil(() => FindByKey(fixture.Shell, fixture.Shell.Render(new(1040, 1200)),
            "SettingsUpdateHeading").Text == "已是最新版本", TimeSpan.FromSeconds(5)));
        AssertOnlySummary();

        var current = components.Snapshot.Items[0];
        var blocked = new SidecarUpdateItem("Plugin", "1", "2", "host-required", false);
        components.Snapshot = new("checked", [current, blocked]);
        scene = fixture.Shell.Render(new(800, 700));
        AssertEqual("Plugin", FindByKey(fixture.Shell, scene, "SidecarUpdateName").Text);
        AssertEqual("请先更新启动器", FindByKey(fixture.Shell, scene, "SidecarUpdateStatus").Text);
        AssertFalse(scene.Nodes.Any(node => node.Text is "已是最新版本" or "Market"));
        AssertFalse(HasKey(fixture.Shell, scene, "SettingsLauncherUpdateRow"));
        components.Snapshot = new("checked", [current, blocked with { Phase = "available", CanInstall = true }]);
        scene = fixture.Shell.Render(new(800, 700));
        AssertTrue(HasKey(fixture.Shell, scene, "SettingsInstallAllUpdates"));
        AssertFalse(HasKey(fixture.Shell, scene, "SettingsLauncherUpdateRow"));
        AssertFalse(scene.Nodes.Any(node => node.Text is "已是最新版本" or "Market"));
        components.Snapshot = new("checked", [current, blocked with { Phase = "current", AvailableVersion = null }]);
        AssertOnlySummary();

        void AssertOnlySummary()
        {
            scene = fixture.Shell.Render(new(800, 700));
            AssertEqual("已是最新版本", FindByKey(fixture.Shell, scene, "SettingsUpdateHeading").Text);
            AssertEqual(1, scene.Nodes.Count(node => node.Text == "已是最新版本"));
            AssertFalse(HasKey(fixture.Shell, scene, "SettingsLauncherUpdateRow"));
            AssertFalse(HasKey(fixture.Shell, scene, "SidecarUpdateName"));
            AssertFalse(HasKey(fixture.Shell, scene, "SettingsSidecarUpdates"));
        }
    }

    private static void UpdateCenterManualDownloadAndOptions()
    {
        using var fixture = new LaunchPageFixture(new ImmediateInstanceSource([]));
        using var settings = new SettingsPageController(fixture.Shell, fixture.Intents, fixture.Foundation.Queries,
            fixture.Foundation.Commands, fixture.Store, fixture.Feedback);
        var shell = fixture.Shell;
        shell.Renderer.ReducedMotion = true;
        List<Uri> opened = [];
        settings.ConfigureUpdates(OfferingUpdateRouter(), new("2.0.0.alpha.6", "win-x64", "alpha"), opened.Add);
        shell.Stage.Navigation.Replace(settings.Page);
        var scene = shell.Render(new(800, 700));
        Emit(fixture.Intents, "ui.settings.section", FindByKey(shell, scene, "SettingsNav.advanced").Entity);
        AssertTrue(SpinWait.SpinUntil(() =>
        {
            scene = shell.Render(new(800, 700));
            return HasKey(shell, scene, "SettingsManualUpdate");
        }, TimeSpan.FromSeconds(5)));
        AssertFalse(HasKey(shell, scene, "SettingsInstallAllUpdates"));
        AssertFalse(HasKey(shell, scene, "SettingsPortableUpdate"));
        Click("SettingsManualUpdate");
        Click("SettingsUpdateMore");
        AssertFalse(HasKey(shell, scene, "SettingsDownloadUpdate"));
        var portable = FindByKey(shell, scene, "SettingsPortableUpdate").Entity;
        Click("SettingsPortableUpdate");
        Click("SettingsUpdateNotes");
        var language = new UiLocalizationCatalog();
        language.SetLanguage("en");
        shell.Renderer.TextLocalizer = language.Translate;
        scene = shell.Render(new(800, 700));
        AssertEqual("Updates available", FindByKey(shell, scene, "SettingsUpdateHeading").Text);
        var manual = FindByKey(shell, scene, "SettingsManualUpdate");
        AssertTrue(manual.Rect.Width >= manual.Text!.Length * 7 + 16);
        var selected = FindByKey(shell, scene, "SettingsNav.advanced").Rect;
        var navigation = FindByKey(shell, scene, "SettingsNavigation").Rect;
        AssertTrue(selected.X >= navigation.X && selected.X + selected.Width <= navigation.X + navigation.Width + 1);
        Click("SettingsUpdateMore");
        Emit(fixture.Intents, "ui.settings.update.portable", portable);
        shell.Render(new(800, 700));
        AssertEqual("/setup,/portable,/release", string.Join(',', opened.Select(uri => uri.AbsolutePath)));

        void Click(string key)
        {
            AssertTrue(shell.Renderer.Activate(FindByKey(shell, scene, key).Entity));
            scene = shell.Render(new(800, 700));
        }
    }

    private static void RunUnifiedUpdateQueue(bool changeChannelDuringInstall)
    {
        using var fixture = new LaunchPageFixture(new ImmediateInstanceSource([]));
        using var settings = new SettingsPageController(fixture.Shell, fixture.Intents, fixture.Foundation.Queries,
            fixture.Foundation.Commands, fixture.Store, fixture.Feedback);
        fixture.Shell.Renderer.ReducedMotion = true;
        List<string> installs = []; int restarts = 0, errors = 0;
        var sidecars = new QueuedSidecarFixture(installs); var launcher = new QueuedLauncherFixture(installs);
        var queries = new XsrQueryRouterBuilder();
        queries.Register<NexaUpdateQuery, NexaUpdateStatus>(NexaUpdateContract.Check, (_, _) =>
            new(XsrResult.Success(new NexaUpdateStatus(new("2.0.0.alpha.30", "https://example.com/setup", "https://example.com/zip", "https://example.com/notes")))));
        settings.ConfigureUpdates(queries.Build(new NoopDispatchObserver()), new("2.0.0.alpha.29", "linux-x64", "alpha"), _ => { }, launcher, () => restarts++, _ => errors++);
        Dictionary<string, SidecarUpdateRegistration> registrations = new() { ["A"] = new("Friendly Market", "1.0.0"), ["C"] = new("Registered without catalog", "1.0.0") };
        settings.ConfigureSidecarUpdates(sidecars, () => restarts++, () => registrations);
        fixture.Shell.Stage.Navigation.Replace(settings.Page);
        var scene = fixture.Shell.Render(new(1040, 1200));
        Emit(fixture.Intents, "ui.settings.section", FindByKey(fixture.Shell, scene, "SettingsNav.advanced").Entity);
        Pump(() => Enabled("SettingsInstallAllUpdates"));
        AssertEqual(1, sidecars.Checks);
        scene = fixture.Shell.Render(new(1040, 1200));
        AssertTrue(scene.Nodes.Any(node => node.Text == "Friendly Market"));
        AssertFalse(scene.Nodes.Any(node => node.Text == "Registered without catalog"));
        var name = scene.Nodes.First(node => node.Text == "Friendly Market");
        var action = scene.Nodes.First(node => fixture.Shell.Tree.Name(node.Entity) == "SidecarInstall");
        AssertTrue(action.Rect.X > name.Rect.X + name.Rect.Width);
        Click("ui.settings.update.all", "SettingsInstallAllUpdates");
        AssertEqual("A", string.Join(',', installs));
        Click("ui.settings.update.all", "SettingsInstallAllUpdates");
        Click("ui.settings.update.restartAll", "SettingsRestartAllUpdates");
        AssertEqual(0, restarts); AssertEqual(1, installs.Count);
        if (changeChannelDuringInstall)
        {
            AssertTrue(fixture.Foundation.Host.SettingsPolicy.Set(new("updates.channel", SettingsLayer.Global, new(SettingsOverrideMode.Custom, "beta"))).IsSuccess);
            fixture.Shell.Render(new(1040, 1200)); fixture.Shell.Render(new(1040, 1200));
            sidecars.Complete("A", fail: false);
            Pump(() => Enabled("SettingsRestartAllUpdates"));
            scene = fixture.Shell.Render(new(1040, 1200));
            AssertEqual("组件更新等待重启", FindByKey(fixture.Shell, scene, "SettingsUpdateHeading").Text);
            AssertEqual(1, installs.Count); AssertFalse(Enabled("SettingsInstallAllUpdates"));
            return;
        }
        sidecars.Complete("A", fail: true);
        Pump(() => installs.Count == 2); AssertEqual("A,B", string.Join(',', installs));
        sidecars.Complete("B", fail: false);
        Pump(() => installs.Count == 3); AssertEqual("A,B,launcher", string.Join(',', installs));
        launcher.Complete();
        Pump(() => Enabled("SettingsRestartAllUpdates"));
        AssertEqual(1, errors);
        Click("ui.settings.update.restartAll", "SettingsRestartAllUpdates"); AssertEqual(1, restarts);
        // Failed A is still retryable, but changing channel retires its old offer.
        AssertFalse(Enabled("SettingsInstallAllUpdates"));
        var retry = FindByKey(fixture.Shell, fixture.Shell.Render(new(1040, 1200)), "SidecarInstall");
        AssertEqual("重试", retry.Text);
        AssertTrue(fixture.Shell.Tree.GetComponent<XsrUiInput>(retry.Entity)!.Enabled);
        AssertTrue(fixture.Foundation.Host.SettingsPolicy.Set(new("updates.channel", SettingsLayer.Global, new(SettingsOverrideMode.Custom, "beta"))).IsSuccess);
        Pump(() => !HasKey(fixture.Shell, fixture.Shell.Render(new(1040, 1200)), "SidecarInstall"));
        Emit(fixture.Intents, "ui.settings.sidecar.install", retry.Entity);
        Click("ui.settings.update.all", "SettingsInstallAllUpdates"); AssertEqual(3, installs.Count);
        registrations.Clear(); fixture.Shell.Render(new(1040, 1200));
        scene = fixture.Shell.Render(new(1040, 1200));
        AssertFalse(scene.Nodes.Any(node => node.Text == "Friendly Market"));
        AssertFalse(scene.Nodes.Any(node => node.Text == "Registered without catalog"));

        XsrUiEntityId Find(string key)
        {
            XsrUiEntityId found = default;
            fixture.Shell.Tree.Walk(settings.Page, entity => { if (fixture.Shell.Tree.Name(entity) == key) found = entity; return true; });
            return found;
        }
        bool Enabled(string key) => fixture.Shell.Tree.GetComponent<XsrUiInput>(Find(key))?.Enabled == true;
        void Click(string command, string key) { Emit(fixture.Intents, command, Find(key)); fixture.Shell.Render(new(1040, 1200)); }
        void Pump(Func<bool> done)
        {
            var end = DateTime.UtcNow.AddSeconds(5);
            do { fixture.Shell.Render(new(1040, 1200)); if (done()) return; Thread.Sleep(5); } while (DateTime.UtcNow < end);
            throw new InvalidOperationException("Update queue did not reach the expected state.");
        }
    }

    private sealed class QueuedSidecarFixture(List<string> installs) : ISidecarUpdateControl
    {
        private TaskCompletionSource? _pending;
        public SidecarUpdateSnapshot Snapshot { get; private set; } = new("initial", [new("A", "1", null, "installed", false), new("B", "1", null, "installed", false)]);
        internal int Checks;
        public Task CheckAsync(string channel, CancellationToken token)
        { Checks++; Snapshot = new("checked", Snapshot.Items.Select(item => item with { AvailableVersion = "2", Phase = "available", CanInstall = true }).ToArray()); return Task.CompletedTask; }
        public Task InstallAsync(string id, CancellationToken token)
        { installs.Add(id); Set(id, "downloading", false); _pending = new(TaskCreationOptions.RunContinuationsAsynchronously); return _pending.Task; }
        internal void Complete(string id, bool fail)
        { Set(id, fail ? "failed" : "restart", fail); if (fail) _pending!.SetException(new IOException("fixture")); else _pending!.SetResult(); }
        private void Set(string id, string phase, bool canInstall) => Snapshot = Snapshot with { Items = Snapshot.Items.Select(item => item.Id == id ? item with { Phase = phase, CanInstall = canInstall } : item).ToArray() };
    }

    private sealed class QueuedLauncherFixture(List<string> installs, AutomaticUpdateStatus? initial = null) : IAutomaticUpdateControl
    {
        private readonly TaskCompletionSource<AutomaticUpdateStatus> _pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private AutomaticUpdateStatus _status = initial ?? new(null, null, "idle", true, false);
        internal string? RequestedVersion => _status.Version;
        public Task<AutomaticUpdateStatus> ReadAsync(CancellationToken token) => Task.FromResult(_status);
        public Task<AutomaticUpdateStatus> InstallAsync(string version, string channel, CancellationToken token)
        { installs.Add("launcher"); _status = new(version, channel, "downloading", true, false); return _pending.Task; }
        internal void Complete() { _status = _status with { Phase = "complete" }; _pending.SetResult(_status); }
        public Task<AutomaticUpdateStatus> RollbackAsync(CancellationToken token) => throw new NotSupportedException();
        public void Restart() => throw new NotSupportedException();
    }
}

using Nexa.Desktop.Ui;
using Nexa.Services;
using Nexa.Services.Settings;
using Nexa.Services.Updates;
using Nexa.Xsr;
using Nexa.Xsr.Renderer;
using Nexa.Xsr.Runtime;

namespace Nexa.Desktop.Tests;

internal static partial class Program
{
    private static readonly NexaUpdateOffer RequiredOffer = new("2.0.0.alpha.7",
        LauncherRepository.Url + "/releases/download/v2.0.0.alpha.7/Nexa-2.0.0.alpha.7-win-x64.setup.exe",
        LauncherRepository.Url + "/releases/download/v2.0.0.alpha.7/Nexa-2.0.0.alpha.7-win-x64.portable.zip",
        LauncherRepository.Url + "/releases/tag/v2.0.0.alpha.7")
    { IsRequired = true };

    private static XsrQueryRouter RequiredUpdateRouter(NexaUpdateOffer offer, Action? checkedOffer = null)
    {
        var queries = new XsrQueryRouterBuilder();
        queries.Register<NexaUpdateQuery, NexaUpdateStatus>(NexaUpdateContract.Check, (_, _) =>
        {
            checkedOffer?.Invoke();
            return new(XsrResult.Success(new NexaUpdateStatus(offer)));
        });
        return queries.Build(new NoopDispatchObserver());
    }

    private static DesktopDialog RequiredDecision(LaunchPageFixture fixture, string? accept = null)
    {
        for (int frame = 0; frame < 100; frame++)
        {
            fixture.Shell.Render(new(900, 600));
            if (fixture.Feedback.Snapshot().Dialog is { Key: "launcher.update.required" } dialog
                && (accept is null || dialog.AcceptLabel == accept))
            {
                fixture.Shell.Render(new(900, 600));
                return dialog;
            }
            Thread.Sleep(10);
        }
        throw new InvalidOperationException("Expected a required update decision: " + accept);
    }

    private static void ClickRequiredAction(LaunchPageFixture fixture, string key, string command)
    {
        var scene = fixture.Shell.Render(new(900, 600));
        var entity = FindByKey(fixture.Shell, scene, "Dialog" + key).Entity;
        AssertEqual("ui.feedback.dialog." + command, fixture.Shell.Tree.GetComponent<XsrUiCommandBinding>(entity)!.Command.Value);
        AssertTrue(fixture.Shell.Renderer.Focus(entity, showIndicator: true));
        AssertTrue(fixture.Shell.Renderer.HandleKey(XsrUiKey.Enter));
    }

    private static void RequiredUpdateBlocksOrdinaryIntents()
    {
        using var fixture = new LaunchPageFixture(new ImmediateInstanceSource([]));
        using var settings = new SettingsPageController(fixture.Shell, fixture.Intents, fixture.Foundation.Queries,
            fixture.Foundation.Commands, fixture.Store, fixture.Feedback);
        fixture.Shell.Renderer.ReducedMotion = true;
        fixture.Controller.SettingsPage = settings.Page;
        var control = new RequiredUpdateControl();
        int exits = 0, restarts = 0;
        Uri? opened = null;
        settings.ConfigureUpdates(RequiredUpdateRouter(RequiredOffer), new("2.0.0.alpha.6", "win-x64", "alpha"),
            address => opened = address, control, () => restarts++, exit: () => exits++);
        settings.ConfigureBackgroundUpdates(true, () => throw new InvalidOperationException("Cannot defer a required update"));
        var original = fixture.Shell.Stage.Navigation.Current;
        var first = RequiredDecision(fixture, "立即更新");
        AssertEqual(DesktopDialogIcon.Download, first.Icon);
        AssertTrue(first.Message.Contains(RequiredOffer.Version, StringComparison.Ordinal));
        AssertTrue(first.Message.Contains("授权", StringComparison.Ordinal));
        AssertTrue(first.RequiresExplicitChoice && fixture.Intents.RequiresDialogDecision);
        AssertEqual("退出", first.CancelLabel);
        AssertEqual(0, control.Attempts);
        Emit(fixture.Intents, "ui.navigation.settings");
        Emit(fixture.Intents, "ui.feedback.dialog.cancel", fixture.FeedbackPresenter.PresentedDialogRoot);
        AssertTrue(fixture.Shell.Renderer.HandleKey(XsrUiKey.Escape));
        fixture.Shell.Render(new(900, 600));
        AssertEqual(original, fixture.Shell.Stage.Navigation.Current);
        AssertEqual(0, exits);
        AssertTrue(fixture.Feedback.IsShowing(first.Id));
        ClickRequiredAction(fixture, "Alternate", "alternate");
        AssertEqual(RequiredOffer.ReleaseUrl, opened?.AbsoluteUri);
        AssertTrue(fixture.Feedback.IsShowing(first.Id));
        ClickRequiredAction(fixture, "Accept", "accept");
        var retry = RequiredDecision(fixture, "重试");
        AssertEqual(DesktopDialogIcon.Retry, retry.Icon);
        AssertTrue(retry.Message.Contains("未完成", StringComparison.Ordinal));
        AssertEqual(1, control.Attempts);
        AssertEqual(0, restarts);
        ClickRequiredAction(fixture, "Accept", "accept");
        var waiting = RequiredDecision(fixture);
        AssertTrue(waiting.IsLoading);
        AssertEqual(2, control.Attempts);
        AssertTrue(settings.PendingCloseUpdate is null);
        settings.NotifyHiddenToTray();
        fixture.Shell.Render(new(900, 600));
        AssertEqual(2, control.Attempts);
        control.Complete();
        var ready = RequiredDecision(fixture, "重新启动");
        AssertEqual(DesktopDialogIcon.Complete, ready.Icon);
        AssertFalse(ready.Message.Contains("下次关闭", StringComparison.Ordinal));
        AssertEqual(0, restarts);
        ClickRequiredAction(fixture, "Accept", "accept");
        AssertEqual(1, restarts);
        AssertEqual(0, exits);
    }

    private static void RequiredUpdateHasManualRecovery()
    {
        using var fixture = new LaunchPageFixture(new ImmediateInstanceSource([]));
        using var settings = new SettingsPageController(fixture.Shell, fixture.Intents, fixture.Foundation.Queries,
            fixture.Foundation.Commands, fixture.Store, fixture.Feedback);
        fixture.Shell.Renderer.ReducedMotion = true;
        int opens = 0, exits = 0;
        string expected = LauncherRepository.UpdatesUrl + "/releases/tag/v" + RequiredOffer.Version;
        settings.ConfigureUpdates(RequiredUpdateRouter(RequiredOffer with { ReleaseUrl = expected }),
            new("2.0.0.alpha.6", "win-x64", "alpha"), uri =>
            {
                AssertEqual(expected, uri.AbsoluteUri);
                if (++opens == 1) throw new IOException("no browser");
            }, exit: () => exits++);
        var existing = fixture.Feedback.ShowDialog("other", "Existing", "Decision", "OK", "Cancel", _ => { });
        for (int i = 0; i < 10; i++) fixture.Shell.Render(new(900, 600));
        AssertTrue(fixture.Feedback.IsShowing(existing));
        fixture.Feedback.ResolveDialog(existing, true);
        AssertEqual(DesktopDialogIcon.ExternalLink, RequiredDecision(fixture, "手动下载").Icon);
        ClickRequiredAction(fixture, "Accept", "accept");
        AssertTrue(RequiredDecision(fixture, "手动下载").Message.Contains(expected, StringComparison.Ordinal));
        ClickRequiredAction(fixture, "Accept", "accept");
        AssertEqual(2, opens);
        var intervening = fixture.Feedback.ShowDialog("install.exit", "Pause", "?", "OK", "Cancel", _ => { });
        AssertEqual(0, exits);
        fixture.Feedback.ResolveDialog(intervening, false);
        RequiredDecision(fixture, "手动下载");
        ClickRequiredAction(fixture, "Cancel", "cancel");
        AssertEqual(1, exits);
        AssertTrue(settings.PendingCloseUpdate is null);
    }

    private static void RequiredUpdateKeepsCustomInstallationManual()
    {
        using var fixture = new LaunchPageFixture(new ImmediateInstanceSource([]));
        using var settings = new SettingsPageController(fixture.Shell, fixture.Intents, fixture.Foundation.Queries,
            fixture.Foundation.Commands, fixture.Store, fixture.Feedback);
        fixture.Shell.Renderer.ReducedMotion = true;
        var original = fixture.Shell.Stage.Navigation.Current;
        var host = new CustomInstallationHost(fixture.TemporaryDirectory);
        var control = new AutomaticUpdateControl(host);
        var status = control.ReadAsync(default).GetAwaiter().GetResult();
        AssertEqual("manual", status.Phase);
        AssertFalse(status.CanInstall);
        int opens = 0, exits = 0;
        settings.ConfigureUpdates(RequiredUpdateRouter(RequiredOffer), new("2.0.0.alpha.6", "win-x64", "alpha"),
            uri => { AssertEqual(RequiredOffer.ReleaseUrl, uri.AbsoluteUri); opens++; }, control, host.RestartLauncher,
            exit: () => exits++);
        settings.ConfigureBackgroundUpdates(false, host.RestartLauncher);
        var decision = RequiredDecision(fixture, "手动下载");
        AssertTrue(decision.RequiresExplicitChoice && fixture.Intents.RequiresDialogDecision);
        ClickRequiredAction(fixture, "Accept", "accept");
        AssertEqual(1, opens);
        var retained = RequiredDecision(fixture, "手动下载");
        Emit(fixture.Intents, "ui.navigation.settings");
        Emit(fixture.Intents, "ui.feedback.dialog.cancel", fixture.FeedbackPresenter.PresentedDialogRoot);
        AssertTrue(fixture.Shell.Renderer.HandleKey(XsrUiKey.Escape));
        fixture.Shell.Render(new(900, 600));
        AssertEqual(original, fixture.Shell.Stage.Navigation.Current);
        AssertTrue(fixture.Intents.RequiresDialogDecision && fixture.Feedback.IsShowing(retained.Id));
        AssertEqual(0, exits);
        ClickRequiredAction(fixture, "Cancel", "cancel");
        AssertEqual(1, exits);
        AssertTrue(settings.PendingCloseUpdate is null);
        AssertEqual(0, host.HelperCalls);
    }

    private sealed class CustomInstallationHost(string path) : Nexa.Platform.Updates.IUpdateHost
    {
        public string InstallationPath => path;
        public bool IsSystemInstallation => false;
        internal int HelperCalls { get; private set; }
        public Task<int> RunHelperAsync(string version, string channel, CancellationToken token)
        {
            HelperCalls++;
            throw new InvalidOperationException("A custom installation cannot authorize the system update helper.");
        }
        public void RestartLauncher() => throw new InvalidOperationException("A manual update cannot request an automatic restart.");
    }

    private static void RequiredUpdateRetiresWithChannel()
    {
        foreach (var offer in new[]
        {
            RequiredOffer with { IsRequired = false },
            RequiredOffer with { ReleaseUrl = "https://example.invalid/other" },
            RequiredOffer with { Version = "2.0.0.alpha.6", ReleaseUrl = LauncherRepository.Url + "/releases/tag/v2.0.0.alpha.6" },
            RequiredOffer with { Version = "2.0.0.beta.1", ReleaseUrl = LauncherRepository.Url + "/releases/tag/v2.0.0.beta.1" },
            RequiredOffer,
        })
        {
            using var fixture = new LaunchPageFixture(new ImmediateInstanceSource([]));
            using var settings = new SettingsPageController(fixture.Shell, fixture.Intents, fixture.Foundation.Queries,
                fixture.Foundation.Commands, fixture.Store, fixture.Feedback);
            int checks = 0;
            settings.ConfigureUpdates(RequiredUpdateRouter(offer, () => checks++), new("2.0.0.alpha.6", "win-x64", "alpha"),
                _ => { }, exit: () => throw new InvalidOperationException("Unexpected exit"));
            if (offer == RequiredOffer)
            {
                var dialog = RequiredDecision(fixture);
                AssertTrue(fixture.Foundation.Host.SettingsPolicy.Set(new("updates.channel", SettingsLayer.Global,
                    new(SettingsOverrideMode.Custom, "beta"))).IsSuccess);
                for (int frame = 0; frame < 50 && fixture.Intents.RequiresDialogDecision; frame++)
                { fixture.Shell.Render(new(900, 600)); Thread.Sleep(10); }
                AssertFalse(fixture.Feedback.ResolveDialog(dialog.Id, false));
            }
            else
            {
                for (int frame = 0; frame < 10; frame++) fixture.Shell.Render(new(900, 600));
            }
            AssertEqual(1, checks);
            AssertFalse(fixture.Intents.RequiresDialogDecision);
            AssertTrue(fixture.Feedback.Snapshot().Dialog is null);
        }
    }

    private sealed class RequiredUpdateControl : IAutomaticUpdateControl
    {
        private readonly TaskCompletionSource<AutomaticUpdateStatus> _result = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal int Attempts { get; private set; }
        public Task<AutomaticUpdateStatus> ReadAsync(CancellationToken token) =>
            Task.FromResult(new AutomaticUpdateStatus(null, null, "idle", true, false));
        public Task<AutomaticUpdateStatus> InstallAsync(string version, string channel, CancellationToken token)
        {
            AssertEqual(RequiredOffer.Version, version);
            AssertEqual("alpha", channel);
            if (++Attempts == 1) throw new IOException("fixture download interrupted");
            return _result.Task.WaitAsync(token);
        }
        internal void Complete() => _result.SetResult(new(RequiredOffer.Version, "alpha", "complete", true, true));
        public Task<AutomaticUpdateStatus> RollbackAsync(CancellationToken token) => throw new InvalidOperationException();
        public void Restart() => throw new InvalidOperationException();
    }
}

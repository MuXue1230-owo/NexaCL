using Nexa.Desktop.Ui;
using Nexa.Services.Accounts;
using Nexa.Services.Composition;
using Nexa.Services.Minecraft;
using Nexa.Services.Minecraft.Launch;
using Nexa.Xsr;
using Nexa.Xsr.Renderer;
using Nexa.Xsr.State;

namespace Nexa.Desktop.Tests;

// XSR-712: the launching page replicates the legacy launching card as its own navigation
// page — reset facts on entry, narration from the launch progress cells, and the page
// closing (navigation pop) on failure or cancel.
internal static partial class Program
{
    private static LaunchPageFixture ComposeLaunchOverlayFixture(RecordingStartRoute recording)
    {
        using MinecraftRuntime runtime = CreateRecordingRuntime(recording);
        LaunchPageFixture fixture = new(new ImmediateInstanceSource([Instance("playable")]), runtime,
            addProfile: true, ownsMinecraftRuntime: false);
        AssertTrue(AddFixtureProfile(fixture.Service, new LaunchProfile { Username = "Selected" }).IsSuccess);
        return fixture;
    }

    private static void SelectFirstAccountAndLaunch(LaunchPageFixture fixture, RecordingStartRoute recording)
    {
        Emit(fixture.Intents, "ui.account.switch");
        XsrUiScene scene = fixture.Shell.Render(new XsrUiSize(850, 500));
        AssertTrue(fixture.Shell.Renderer.Activate(FindByKey(fixture.Shell, scene, "account-row:1").Entity));
        AssertTrue(SpinWait.SpinUntil(() => fixture.Service.SelectedIndex == 1, TimeSpan.FromSeconds(2)));
        scene = fixture.Shell.Render(new XsrUiSize(850, 500));
        AssertTrue(fixture.Shell.Renderer.Activate(FindByKey(fixture.Shell, scene, "LaunchButton").Entity));
        AssertTrue(SpinWait.SpinUntil(() => recording.LastCommand is not null, TimeSpan.FromSeconds(2)));
    }

    private static void LaunchOverlayShowsResetFactsWhenLaunchStarts()
    {
        RecordingStartRoute recording = new() { Hang = true };
        using LaunchPageFixture fixture = ComposeLaunchOverlayFixture(recording);
        SelectFirstAccountAndLaunch(fixture, recording);
        XsrUiScene scene = fixture.Shell.Render(new XsrUiSize(850, 500));
        AssertEqual("正在启动", FindByKey(fixture.Shell, scene, "LaunchingTitle").Text);
        AssertEqual("初始化", FindByKey(fixture.Shell, scene, "LaunchingStageValue").Text);
        AssertEqual("等待账户档案", FindByKey(fixture.Shell, scene, "LaunchingMethodValue").Text);
        AssertEqual("0%", FindByKey(fixture.Shell, scene, "LaunchingPercentValue").Text);
        AssertTrue(FindByKey(fixture.Shell, scene, "LaunchProgressFill").ProgressRing is { Indeterminate: true });
        AssertFalse(HasKey(fixture.Shell, scene, "LaunchingSpeedRow"));
        AssertTrue(HasKey(fixture.Shell, scene, "LaunchingBackgroundButton"));
        AssertTrue(HasKey(fixture.Shell, scene, "LaunchingCancelButton"));
        var card = FindByKey(fixture.Shell, scene, "LaunchingCard").Rect;
        var cancel = FindByKey(fixture.Shell, scene, "LaunchingCancelButton").Rect;
        AssertTrue(cancel.Y + cancel.Height < card.Y + card.Height);
        using DesktopTaskBubblePresenter bubble = new(fixture.Shell, fixture.Store);
        Emit(fixture.Intents, "ui.page.back");
        scene = fixture.Shell.Render(new(850, 500));
        scene = fixture.Shell.Render(new(850, 500));
        AssertFalse(HasKey(fixture.Shell, scene, "LaunchingPage"));
        AssertTrue(HasKey(fixture.Shell, scene, "launch-bubble"));
        Emit(fixture.Intents, "ui.launch.restore");
        scene = fixture.Shell.Render(new(850, 500));
        AssertTrue(HasKey(fixture.Shell, scene, "LaunchingPage"));
        AssertEqual("正在启动", ReadCell(fixture.Store, LaunchPageState.TitleTransitionKey));
        // Re-minimizing during the exit must revive the same live bubble and cancel its retirement.
        fixture.Shell.Render(new(850, 500));
        Emit(fixture.Intents, "ui.page.back");
        fixture.Shell.Render(new(850, 500));
        scene = fixture.Shell.Render(new(850, 500));
        var restoredBubble = FindByKey(fixture.Shell, scene, "launch-bubble");
        AssertFalse(restoredBubble.IsOverlayClosing);
        AssertTrue(restoredBubble.IsClickable);
        AssertEqual("lucide/play", restoredBubble.ImageSource);
        AssertEqual(new XsrUiColor(11, 91, 203), FindByKey(fixture.Shell, scene, "LaunchButtonProgress").VisualStyle.Background);
        AssertTrue(fixture.Shell.Renderer.Activate(restoredBubble.Entity));
        scene = fixture.Shell.Render(new(850, 500));
        AssertTrue(HasKey(fixture.Shell, scene, "LaunchingPage"));
    }

    private static void LaunchOverlayNarratesProgressCells()
    {
        RecordingStartRoute recording = new()
        {
            Hang = true,
            ProgressStore = null,
        };
        using LaunchPageFixture fixture = ComposeLaunchOverlayFixture(recording);
        recording.ProgressStore = fixture.Store;
        recording.Stage = "login";
        recording.StageProgress = 0.25d;
        recording.Method = "offline";
        SelectFirstAccountAndLaunch(fixture, recording);
        XsrUiScene scene = fixture.Shell.Render(new XsrUiSize(850, 500));
        Console.WriteLine("[diag] depth=" + fixture.Shell.Stage.Navigation.Depth + " keys=" + string.Join(",", scene.Nodes
            .Select(n => fixture.Shell.Tree.Name(n.Entity))
            .Where(n => n.Length > 0)));
        AssertEqual("登录", FindByKey(fixture.Shell, scene, "LaunchingStageValue").Text);
        AssertEqual("25%", FindByKey(fixture.Shell, scene, "LaunchingPercentValue").Text);
        AssertEqual("离线模式", FindByKey(fixture.Shell, scene, "LaunchingMethodValue").Text);

        // Ring geometry stays square while presentation progress changes; the real percentage
        // remains in the state-bound label below the ring.
        XsrUiSceneNode fill = FindByKey(fixture.Shell, scene, "LaunchProgressFill");
        fixture.Shell.Renderer.SetProgressPresentation(fill.Entity, 0.25d);
        scene = fixture.Shell.Render(new XsrUiSize(850, 500));
        fill = FindByKey(fixture.Shell, scene, "LaunchProgressFill");
        AssertTrue(fill.ProgressRing is { Indeterminate: false, Value: 0.25 });
        AssertClose(40, fill.Rect.Width); AssertClose(40, fill.Rect.Height);

        // The launched report switches the title to the legacy launched wording.
        MinecraftLaunchProgressSnapshot current = fixture.Store
            .ReadAppliedValue(fixture.Store.Resolve(MinecraftLaunchProgressState.SnapshotKey))
            is MinecraftLaunchProgressSnapshot snapshot ? snapshot : new MinecraftLaunchProgressSnapshot(true, "login", 0.25d, "offline", string.Empty, false, null);
        fixture.Store.Publish(
            fixture.Store.Resolve(MinecraftLaunchProgressState.SnapshotKey),
            current with { IsLaunched = true, Progress = 1d });
        scene = fixture.Shell.Render(new XsrUiSize(850, 500));
        AssertEqual("游戏已启动", FindByKey(fixture.Shell, scene, "LaunchingTitle").Text);
    }

    private static void LaunchOverlayClosesImmediatelyOnSuccess()
    {
        RecordingStartRoute recording = new(); // Outcome = Success, no Hang: completes at once.
        using LaunchPageFixture fixture = ComposeLaunchOverlayFixture(recording);
        SelectFirstAccountAndLaunch(fixture, recording);
        // Success exits the launching page right away — the user returns to the library while
        // the game warms up, instead of parking on a 游戏已启动 card until the session ends.
        AssertTrue(SpinWait.SpinUntil(() =>
        {
            fixture.Shell.Render(new XsrUiSize(850, 500));
            return fixture.Shell.Stage.Navigation.Depth == 1;
        }, TimeSpan.FromSeconds(2)));
    }

    private static void LaunchOverlayClosesOnFailure()
    {
        RecordingStartRoute recording = new()
        {
            Outcome = XsrResult.Failure(MinecraftErrors.LaunchFailed("the demo launch failed.")),
        };
        using LaunchPageFixture fixture = ComposeLaunchOverlayFixture(recording);
        SelectFirstAccountAndLaunch(fixture, recording);
        AssertTrue(SpinWait.SpinUntil(() =>
        {
            fixture.Shell.Render(new XsrUiSize(850, 500));
            return fixture.Shell.Stage.Navigation.Depth == 1;
        }, TimeSpan.FromSeconds(2)));
    }

    private static void LaunchOverlayPromptsBeforeJavaDownload()
    {
        RecordingStartRoute recording = new() { Hang = true };
        using LaunchPageFixture fixture = ComposeLaunchOverlayFixture(recording);
        SelectFirstAccountAndLaunch(fixture, recording);

        // The pipeline pauses at the acquisition gate: the decision is presented by the shared
        // window-internal modal layer rather than embedded into the launching card.
        fixture.Store.Publish(fixture.Store.Resolve(MinecraftLaunchProgressState.AcquireComponentKey), "java-runtime-gamma");
        fixture.Store.Publish(fixture.Store.Resolve(MinecraftLaunchProgressState.AcquireMajorKey), 17);
        fixture.Store.Publish(fixture.Store.Resolve(MinecraftLaunchProgressState.AcquirePendingKey), true);
        XsrUiScene scene = fixture.Shell.Render(new XsrUiSize(850, 500));
        AssertFalse(HasKey(fixture.Shell, scene, "LaunchingAcquirePrompt"));
        AssertTrue(FindByKey(fixture.Shell, scene, "DialogMessage").Text!
            .Contains("Java 17", StringComparison.Ordinal));
        AssertEqual("取消", FindByKey(fixture.Shell, scene, "DialogCancel").Text);
        AssertEqual("选择 Java 版本", FindByKey(fixture.Shell, scene, "DialogAlternate").Text);
        AssertEqual("自动下载", FindByKey(fixture.Shell, scene, "DialogAccept").Text);
        XsrUiRect cancel = FindByKey(fixture.Shell, scene, "DialogCancel").Rect;
        XsrUiRect select = FindByKey(fixture.Shell, scene, "DialogAlternate").Rect;
        XsrUiRect accept = FindByKey(fixture.Shell, scene, "DialogAccept").Rect;
        AssertTrue(select.X > cancel.X + cancel.Width + 20);
        AssertClose(select.Y, accept.Y);
        AssertTrue(accept.X >= select.X + select.Width);
        AssertTrue(HasKey(fixture.Shell, scene, "LaunchingHintBox"));
        XsrUiSceneNode hint = FindByKey(fixture.Shell, scene, "LaunchingHintValue");
        AssertTrue(hint.VisualStyle.WrapText && hint.Rect.Height >= 2 * hint.VisualStyle.FontSize * 1.4);
        AssertEqual(XsrUiSemanticRole.Dialog, FindByKey(fixture.Shell, scene, "DialogCard").Role);
        AssertRectClose(new XsrUiRect(0, 0, 850, 500), FindByKey(fixture.Shell, scene, "DialogLayer").Rect);
        AssertFalse(FindByKey(fixture.Shell, scene, "LaunchingCancelButton").IsAccessible);
        AssertFalse(FindByKey(fixture.Shell, scene, "LaunchingCancelButton").IsClickable);

        // Approving forwards the decision to the pipeline command.
        fixture.Shell.Renderer.ReducedMotion = true;
        AssertTrue(fixture.Shell.Renderer.Activate(
            FindByKey(fixture.Shell, scene, "DialogAccept").Entity));
        AssertTrue(SpinWait.SpinUntil(() => recording.LastDecision == true, TimeSpan.FromSeconds(2)));
        AssertFalse(HasKey(fixture.Shell, fixture.Shell.Render(new XsrUiSize(850, 500)), "DialogCard"));
    }

    private static void UnsupportedProfileDoesNotSpinFeedback()
    {
        // UpdateLaunchButton is a per-frame projection: an unsupported account disables the
        // button without emitting feedback, so no frame loop can spin on it.
        RecordingStartRoute recording = new();
        using LaunchPageFixture fixture = ComposeLaunchOverlayFixture(recording);
        AssertTrue(AddFixtureProfile(fixture.Service, new LaunchProfile
        {
            Username = "Linked",
            Kind = LaunchProfileKind.LittleSkin,
        }).IsSuccess);
        Emit(fixture.Intents, "ui.account.switch");
        XsrUiScene scene = fixture.Shell.Render(new XsrUiSize(850, 500));
        AssertTrue(fixture.Shell.Renderer.Activate(FindByKey(fixture.Shell, scene, "account-row:1").Entity));
        AssertTrue(SpinWait.SpinUntil(() => fixture.Service.SelectedIndex == 1, TimeSpan.FromSeconds(2)));

        int notificationsBefore = fixture.Feedback.Snapshot().Notifications.Count;
        for (int frame = 0; frame < 5; frame++)
        {
            fixture.Shell.Render(new XsrUiSize(850, 500));
        }

        AssertEqual(notificationsBefore, fixture.Feedback.Snapshot().Notifications.Count);
    }

    private static void LaunchedCancelButtonBecomesBack()
    {
        RecordingStartRoute recording = new() { Hang = true };
        using LaunchPageFixture fixture = ComposeLaunchOverlayFixture(recording);
        SelectFirstAccountAndLaunch(fixture, recording);
        fixture.Store.Publish(fixture.Store.Resolve(MinecraftLaunchProgressState.SnapshotKey),
            new MinecraftLaunchProgressSnapshot(true, "end", 1d, "offline", string.Empty, true, null));
        XsrUiScene scene = fixture.Shell.Render(new XsrUiSize(850, 500));
        AssertEqual("返回", FindByKey(fixture.Shell, scene, "LaunchingCancelButton").Text);
        AssertFalse(HasKey(fixture.Shell, scene, "LaunchingBackgroundButton"));

        // "Back" leaves the page without dispatching a pipeline cancel (none is running).
        AssertTrue(fixture.Shell.Renderer.Activate(FindByKey(fixture.Shell, scene, "LaunchingCancelButton").Entity));
        AssertTrue(SpinWait.SpinUntil(() =>
        {
            fixture.Shell.Render(new XsrUiSize(850, 500));
            return fixture.Shell.Stage.Navigation.Depth == 1;
        }, TimeSpan.FromSeconds(2)));
    }

    private static void LaunchOverlayCancelHidesOverlay()
    {
        RecordingStartRoute recording = new() { Hang = true };
        using LaunchPageFixture fixture = ComposeLaunchOverlayFixture(recording);
        SelectFirstAccountAndLaunch(fixture, recording);
        XsrUiScene scene = fixture.Shell.Render(new XsrUiSize(850, 500));
        AssertTrue(fixture.Shell.Renderer.Activate(FindByKey(fixture.Shell, scene, "LaunchingCancelButton").Entity));
        AssertTrue(SpinWait.SpinUntil(() =>
        {
            fixture.Shell.Render(new XsrUiSize(850, 500));
            return fixture.Shell.Stage.Navigation.Depth == 1;
        }, TimeSpan.FromSeconds(2)));
    }

    private static XsrUiScene WaitForLaunchRetry(LaunchPageFixture fixture, XsrUiSize size)
    {
        XsrUiScene scene = fixture.Shell.Render(size);
        AssertTrue(SpinWait.SpinUntil(() =>
        {
            scene = fixture.Shell.Render(size);
            return fixture.Shell.Stage.Navigation.Depth == 1 && HasKey(fixture.Shell, scene, "LaunchButton")
                && FindByKey(fixture.Shell, scene, "LaunchButton").IsEnabled;
        }, TimeSpan.FromSeconds(3)));
        return scene;
    }

    private static void LaunchOverlayCancellationKeepsRealFailures()
    {
        XsrUiSize size = new(800, 600);
        XsrError cancelled = MinecraftErrors.LaunchFailed("the launch was cancelled.");
        XsrError failure = MinecraftErrors.LaunchFailed("a download was cancelled by the server.");
        foreach (XsrError? outcome in new XsrError?[] { null, cancelled, failure })
        {
            var recording = new RecordingStartRoute
            {
                Hang = true,
                CancellationOutcome = outcome is null ? null : XsrResult.Failure(outcome),
            };
            using var fixture = ComposeLaunchOverlayFixture(recording);
            fixture.Shell.Renderer.ReducedMotion = true;
            SelectFirstAccountAndLaunch(fixture, recording);
            var scene = fixture.Shell.Render(size);
            AssertTrue(fixture.Shell.Renderer.Activate(FindByKey(fixture.Shell, scene, "LaunchingCancelButton").Entity));
            WaitForLaunchRetry(fixture, size);
            var errors = fixture.Feedback.Snapshot().Notifications.Where(n => n.Level == DesktopNotificationLevel.Error).ToArray();
            AssertEqual(outcome == failure ? 1 : 0, errors.Length);
            if (outcome == failure) AssertTrue(errors[0].Message.Contains(failure.Message, StringComparison.Ordinal));
        }

        // A matching response without a local cancel request is still a failed start.
        var remote = new RecordingStartRoute { Outcome = XsrResult.Failure(cancelled) };
        using var other = ComposeLaunchOverlayFixture(remote);
        SelectFirstAccountAndLaunch(other, remote);
        WaitForLaunchRetry(other, size);
        AssertTrue(other.Feedback.Snapshot().Notifications.Any(n => n.Message.Contains(cancelled.Message, StringComparison.Ordinal)));
    }

    private static void LaunchOverlayRetryResetsRing()
    {
        var recording = new RecordingStartRoute { Hang = true, Stage = "complete_files", StageProgress = 0.6, Method = "offline" };
        using var fixture = ComposeLaunchOverlayFixture(recording);
        fixture.Shell.Renderer.ReducedMotion = true;
        recording.ProgressStore = fixture.Store;
        XsrUiSize size = new(800, 600);
        SelectFirstAccountAndLaunch(fixture, recording);
        var scene = fixture.Shell.Render(size);
        AssertEqual("60%", FindByKey(fixture.Shell, scene, "LaunchingPercentValue").Text);
        AssertTrue(fixture.Shell.Renderer.Activate(FindByKey(fixture.Shell, scene, "LaunchingCancelButton").Entity));
        fixture.Store.Publish(fixture.Store.Resolve(MinecraftLaunchProgressState.SnapshotKey), MinecraftLaunchProgressSnapshot.Empty);
        scene = WaitForLaunchRetry(fixture, size);
        recording.Stage = null;
        AssertTrue(fixture.Shell.Renderer.Activate(FindByKey(fixture.Shell, scene, "LaunchButton").Entity));
        AssertTrue(SpinWait.SpinUntil(() => recording.Commands.Count == 2, TimeSpan.FromSeconds(2)));
        scene = fixture.Shell.Render(size);
        AssertEqual("0%", FindByKey(fixture.Shell, scene, "LaunchingPercentValue").Text);
        var ring = FindByKey(fixture.Shell, scene, "LaunchProgressFill");
        AssertTrue(ring.ProgressRing is { Indeterminate: true });
        AssertClose(0, fixture.Shell.Tree.GetComponent<XsrUiProgress>(ring.Entity)!.Target);
        fixture.Store.Publish(fixture.Store.Resolve(MinecraftLaunchProgressState.SnapshotKey),
            new MinecraftLaunchProgressSnapshot(true, "future_stage", 0.15, "offline", "", false, null));
        scene = fixture.Shell.Render(size);
        AssertEqual("15%", FindByKey(fixture.Shell, scene, "LaunchingPercentValue").Text);
        ring = FindByKey(fixture.Shell, scene, "LaunchProgressFill");
        AssertTrue(ring.ProgressRing is { Indeterminate: false });
        AssertClose(0.15, fixture.Shell.Tree.GetComponent<XsrUiProgress>(ring.Entity)!.Target);
    }

    private static void LaunchOverlayNoticesLeaveControlsReachable()
    {
        var recording = new RecordingStartRoute { Hang = true };
        using var fixture = ComposeLaunchOverlayFixture(recording);
        fixture.Shell.Renderer.ReducedMotion = true;
        Guid first = fixture.Feedback.Error("First attempt failed.");
        string complete = string.Join(' ', Enumerable.Repeat("Inspect the latest launch failure.", 16));
        Guid last = fixture.Feedback.Error(complete);
        SelectFirstAccountAndLaunch(fixture, recording);
        fixture.Store.Publish(fixture.Store.Resolve(MinecraftLaunchProgressState.SnapshotKey),
            new MinecraftLaunchProgressSnapshot(true, "complete_files", 0.6, "offline", "2.5 MiB/s", false, null));
        foreach (XsrUiSize size in new XsrUiSize[] { new(810, 470), new(850, 500), new(800, 600), new(1280, 720) })
        {
            var scene = fixture.Shell.Render(size);
            var host = FindByKey(fixture.Shell, scene, "notification-host");
            AssertTrue(host.Scroll is { CanScrollVertically: true, OffsetY: > 0 });
            var noticeCard = FindByKey(fixture.Shell, scene, "LaunchingCard").Rect;
            AssertTrue(noticeCard.Y + noticeCard.Height < host.Rect.Y);
            foreach (string key in new[] { "LaunchingBackgroundButton", "LaunchingCancelButton" })
            {
                var button = FindByKey(fixture.Shell, scene, key);
                var rect = button.Rect;
                AssertTrue(rect.Y + rect.Height < host.Rect.Y);
                AssertEqual(button.Entity, fixture.Shell.Renderer.HitTest(new(rect.X + rect.Width / 2, rect.Y + rect.Height / 2)));
            }
            var notice = FindByKey(fixture.Shell, scene, "notification:" + last.ToString("N"));
            AssertTrue(notice.Rect.Y >= host.Rect.Y && notice.Rect.Y + notice.Rect.Height <= host.Rect.Y + host.Rect.Height);
            AssertTrue(fixture.Shell.Renderer.Activate(notice.Entity));
            scene = fixture.Shell.Render(size);
            AssertEqual(complete, FindByKey(fixture.Shell, scene, "DialogMessage").Text);
            AssertTrue(fixture.Shell.Renderer.Activate(FindByKey(fixture.Shell, scene, "DialogAccept").Entity));
            fixture.Shell.Render(size);
        }

        AssertTrue(fixture.Feedback.DismissNotification(first));
        AssertTrue(fixture.Feedback.DismissNotification(last));
        // The speed row and restored hint occupy the tallest layout at minimum window height.
        var restored = fixture.Shell.Render(new(810, 470));
        AssertTrue(HasKey(fixture.Shell, restored, "LaunchingHintBox"));
        AssertEqual("60%", FindByKey(fixture.Shell, restored, "LaunchingPercentValue").Text);
        AssertEqual("2.5 MiB/s", FindByKey(fixture.Shell, restored, "LaunchingSpeedValue").Text);
        var card = FindByKey(fixture.Shell, restored, "LaunchingCard").Rect;
        var inset = FindByKey(fixture.Shell, restored, "LaunchingBottomInset").Rect;
        AssertTrue(inset.Y + inset.Height <= card.Y + card.Height);
        foreach (string key in new[] { "LaunchingBackgroundButton", "LaunchingCancelButton" })
        {
            var button = FindByKey(fixture.Shell, restored, key);
            var rect = button.Rect;
            AssertTrue(rect.Height >= 40 && rect.Y + rect.Height <= inset.Y);
            AssertEqual(button.Entity, fixture.Shell.Renderer.HitTest(new(rect.X + rect.Width / 2, rect.Y + rect.Height - 2)));
        }
    }
}

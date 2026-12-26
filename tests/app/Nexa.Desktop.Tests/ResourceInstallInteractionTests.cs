using Nexa.Desktop.Ui;
using Nexa.Services.Minecraft.Install;
using Nexa.Services.Resources;
using Nexa.Services.Settings;
using Nexa.Xsr;
using Nexa.Xsr.Renderer;
using Nexa.Xsr.Runtime;

namespace Nexa.Desktop.Tests;

internal static partial class Program
{
    private static void ResourceModpackMissingFilesRequireExplicitChoice()
    {
        using var fixture = new LaunchPageFixture(new ImmediateInstanceSource([]));
        AssertTrue(fixture.Foundation.Host.SettingsPolicy.Set(new("general.language", SettingsLayer.Global, new(SettingsOverrideMode.Custom, "zh-Hans"))).IsSuccess);
        fixture.Shell.Renderer.ReducedMotion = true;
        var missing = new MinecraftModpackIssues("Example", 3, [
            new("mods/one.jar", "No source", 1, 101, "https://www.curseforge.com/minecraft/mc-mods/one/files/101"),
            new("mods/two.jar", "Unavailable", 2, 102, "https://www.curseforge.com.invalid/minecraft/mc-mods/two/files/102"),
            new("mods/three.jar", "Unavailable", 3, 103, "https://www.curseforge.com/minecraft/mc-mods/three/files/555")
        ]);
        List<Uri> opened = [];
        var feedback = fixture.Feedback;
        Task<ModpackFileDecision> Choose(CancellationToken token = default) =>
            ModpackMissingSelection.ChooseAsync(feedback, missing, opened.Add, text => text, token);
        var choosing = Choose();
        var dialog = feedback.Snapshot().Dialog!;
        AssertTrue(dialog.Message.Contains("one.jar", StringComparison.Ordinal) && dialog.Message.Contains("无法启动", StringComparison.Ordinal));
        AssertEqual("重试缺项", dialog.AcceptLabel);
        AssertEqual("仍然安装", dialog.AlternateLabel);
        AssertEqual("取消安装", dialog.CancelLabel);
        AssertEqual(1, dialog.Links.Count);
        var scene = fixture.Shell.Render(new(810, 640));
        var viewport = FindByKey(fixture.Shell, scene, "DialogMessageViewport").Entity;
        var scroll = fixture.Shell.Tree.GetComponent<XsrUiScroll>(viewport)!;
        scroll.OffsetY = 900;
        fixture.Shell.Tree.MarkDirty(viewport, XsrUiDirtyKinds.Layout);
        scene = fixture.Shell.Render(new(810, 640));
        var link = FindByKey(fixture.Shell, scene, "DialogLink.0");
        Emit(fixture.Intents, "ui.feedback.dialog.link", link.Entity);
        AssertEqual("https://www.curseforge.com/minecraft/mc-mods/one/files/101", opened.Single().AbsoluteUri);
        AssertFalse(choosing.IsCompleted);
        var waiting = Choose();
        AssertEqual(dialog.Id, feedback.Snapshot().Dialog!.Id);
        Emit(fixture.Intents, "ui.feedback.dialog.accept", scene.Nodes.Single(n => fixture.Shell.Tree.Name(n.Entity) == "DialogAccept").Entity);
        AssertEqual(ModpackFileDecision.Retry, choosing.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult());
        AssertTrue(SpinWait.SpinUntil(() => feedback.Snapshot().Dialog is { } next && next.Id != dialog.Id, TimeSpan.FromSeconds(5)));
        AssertFalse(feedback.InvokeDialogAlternate(dialog.Id));
        scene = fixture.Shell.Render(new(810, 640));
        Emit(fixture.Intents, "ui.feedback.dialog.alternate", scene.Nodes.Single(n => fixture.Shell.Tree.Name(n.Entity) == "DialogAlternate").Entity);
        AssertEqual(ModpackFileDecision.InstallAnyway, waiting.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult());
        var canceled = Choose();
        feedback.ResolveDialog(feedback.Snapshot().Dialog!.Id, false);
        AssertEqual(ModpackFileDecision.Cancel, canceled.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult());
        using var stop = new CancellationTokenSource();
        var stopped = Choose(stop.Token);
        stop.Cancel();
        try { stopped.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult(); AssertTrue(false); } catch (OperationCanceledException) { }
        AssertTrue(feedback.Snapshot().Dialog is null);
        using var closed = new DesktopFeedbackService();
        var closing = ModpackMissingSelection.ChooseAsync(closed, missing, opened.Add, text => text, default);
        closed.Dispose();
        AssertEqual(ModpackFileDecision.Cancel, closing.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult());
    }

    private static void ResourceModQueueShowsProgressAndScopedErrors()
    {
        using var fixture = new LaunchPageFixture(new ImmediateInstanceSource([]));
        AssertTrue(fixture.Foundation.Host.SettingsPolicy.Set(new("general.language", SettingsLayer.Global, new(SettingsOverrideMode.Custom, "zh-Hans"))).IsSuccess);
        var source = new ResourceReference(ResourceProvider.Modrinth, "A");
        var queries = new XsrQueryRouterBuilder();
        queries.Register<ResourceSearchQuery, ResourceSearchResult>(ResourceCatalogContract.Search, (_, _) =>
            ValueTask.FromResult(XsrResult.Success(new ResourceSearchResult([
                new("A", "A", "", "", 4, "https://modrinth.com/project/A") { Sources = [source], Kind = ResourceKind.Mod },
                new("B", "B", "", "", 5, "https://modrinth.com/project/B") { Sources = [new(ResourceProvider.Modrinth, "B")], Kind = ResourceKind.Mod }
            ], 2, 0))));
        int plans = 0, installs = 0;
        bool retryAllowed = false;
        var planning = new TaskCompletionSource<XsrResult<ResourceInstallPlan>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var installing = new TaskCompletionSource<XsrResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        queries.Register<ResourceModPlanQuery, ResourceInstallPlan>(ResourceCatalogContract.PlanMod, (query, _) =>
        {
            Interlocked.Increment(ref plans);
            return query.Command.Source == source || retryAllowed ? new(planning.Task) : ValueTask.FromResult(XsrResult.Failure<ResourceInstallPlan>(
                new(XsrErrorKind.Unavailable, XsrSemanticId.Parse("test.mod.blocked"), "B needs another version")));
        });
        var commands = new XsrCommandRouterBuilder();
        commands.Register<ResourceModInstallCommand>(ResourceCatalogContract.InstallMod, (_, _) =>
        {
            Interlocked.Increment(ref installs);
            return new(installing.Task);
        });
        using var page = new ResourcesPageController(fixture.Shell, fixture.Intents, queries.Build(new NoopDispatchObserver()), fixture.Store, _ => { });
        string instance = "fixture";
        page.ConfigureInstanceFilter(fixture.Foundation.Queries, () => new("root", instance));
        page.ConfigureDownloads(commands.Build(new NoopDispatchObserver()), () => throw new InvalidOperationException(), fixture.Feedback);
        fixture.Shell.Renderer.ReducedMotion = true;
        fixture.Shell.Stage.Navigation.Replace(page.Page);
        bool Visible(string text) => fixture.Shell.Render(new(1030, 720)).Nodes.Any(node => node.Text == text);
        AssertTrue(SpinWait.SpinUntil(() => Visible("A"), TimeSpan.FromSeconds(5)));
        void Click(string id) => Emit(fixture.Intents, "ui.resources.action", page.Find("ResourceQuickDownload." + id));
        Click("A"); Click("A"); Click("B");
        AssertTrue(Visible("正在检查依赖…")); AssertTrue(Visible("等待安装"));
        AssertEqual(1, plans);
        AssertFalse(fixture.Shell.Tree.GetComponent<XsrUiInput>(page.Find("ResourceQuickDownload.A"))!.Enabled);
        planning.SetResult(XsrResult.Success(new ResourceInstallPlan([], [], false)));
        AssertTrue(SpinWait.SpinUntil(() => Visible("正在下载并安装…"), TimeSpan.FromSeconds(5)));
        AssertEqual(1, plans); AssertEqual(1, installs);
        installing.SetResult(XsrResult.Success());
        AssertTrue(SpinWait.SpinUntil(() => Visible("安装失败 · 查看原因"), TimeSpan.FromSeconds(5)));
        AssertTrue(Visible("已安装")); AssertEqual(2, plans); AssertEqual(1, installs);
        Emit(fixture.Intents, "ui.resources.action", page.Find("ResourceInstallError.B"));
        fixture.Shell.Render(new(1030, 720));
        var dialog = fixture.Feedback.Snapshot().Dialog!;
        AssertEqual("B needs another version", dialog.Message);
        AssertTrue(dialog.Title.Contains('B'));
        AssertTrue(fixture.Feedback.Snapshot().Notifications.Any(n => n.Message.Contains("B needs another version", StringComparison.Ordinal)));
        AssertEqual("重试", dialog.AcceptLabel);
        AssertEqual("选择版本", dialog.AlternateLabel);
        retryAllowed = true;
        fixture.Feedback.ResolveDialog(dialog.Id, true);
        AssertTrue(SpinWait.SpinUntil(() => { fixture.Shell.Render(new(1030, 720)); return installs == 2; }, TimeSpan.FromSeconds(5)));
        AssertFalse(Visible("安装失败 · 查看原因"));
        AssertEqual(3, plans);
        AssertFalse(fixture.Feedback.Snapshot().Notifications.Any(n => n.Message.Contains("B needs another version", StringComparison.Ordinal)));
        retryAllowed = false;
        Click("B");
        AssertTrue(SpinWait.SpinUntil(() => Visible("安装失败 · 查看原因"), TimeSpan.FromSeconds(5)));
        Emit(fixture.Intents, "ui.resources.action", page.Find("ResourceInstallError.B"));
        fixture.Shell.Render(new(1030, 720));
        var obsolete = fixture.Feedback.Snapshot().Dialog!;
        instance = "different";
        AssertFalse(Visible("已安装")); AssertFalse(Visible("安装失败 · 查看原因"));
        AssertFalse(fixture.Feedback.ResolveDialog(obsolete.Id, true));
        AssertEqual(4, plans); AssertEqual(2, installs);
    }
}

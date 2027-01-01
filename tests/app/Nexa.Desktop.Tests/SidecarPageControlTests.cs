using Nexa.Services.Composition.Sidecars;
using Nexa.Sidecar.Host;
using Nexa.Sidecar.Protocol;
using Nexa.Sidecar.Transport;
using Nexa.Xsr;
using Nexa.Xsr.Runtime;
using Pages = Nexa.Sidecar.Host.PageControl.Data;

namespace Nexa.Desktop.Tests;

internal static partial class Program
{
    private static void PluginManagementReturnsToTheInvokingPage()
        => PluginManagementReturnsToTheInvokingPageAsync().GetAwaiter().GetResult();

    private static async Task PluginManagementReturnsToTheInvokingPageAsync()
    {
        using var fixture = new LaunchPageFixture(new ImmediateInstanceSource([]));
        var adapter = new DesktopSidecarNxml(fixture.Store);
        List<string> warnings = [];
        using var view = adapter.Attach(fixture.Shell, fixture.Intents, fixture.Store, warnings.Add);
        const string managerKey = "PluginManager_e0f1c061ef334c90bab4ff5be27c9128";
        var (market, marketPeer) = await ActivateCaptionPatch(new(), "", packageName: "Nexa.Cloud.Market.Sidecar",
            declarations: [
                new(SidecarRegistrationKind.Command, "nsc.market.plugin.manage", 0, 0),
                PageDeclaration("market.home", "#NexaMcMarketPage", SidecarNxmlOperation.Page, """
                    <Page Key="NexaMcMarketPage"><Button Key="Manage" Content="Manage" Command="nsc.market.plugin.manage" /></Page>
                    """),
                PageDeclaration("market.detail", "#NscMarketDetailPage", SidecarNxmlOperation.Page, """
                    <Page Key="NscMarketDetailPage" Label="Detail" DismissCommand="ui.page.back">
                      <Button Key="ManageDetail" Content="Manage" Command="nsc.market.plugin.manage" Argument="detail" />
                    </Page>
                    """)], features: SidecarFeatures.All, nxml: adapter);
        var (plugin, pluginPeer) = await ActivateCaptionPatch(new(), "", packageName: "Nexa.Plugin.Sidecar",
            declarations: [
                new(SidecarRegistrationKind.Command, "nexa.plugins.manage", 0, 0),
                PageDeclaration("plugins.manager", "#" + managerKey, SidecarNxmlOperation.Page, $"""
                    <Page Key="{managerKey}" Label="Plugins"><Button Key="Guest" Content="Page" Command="nexa.plugins.manage" Argument="sample" /></Page>
                    """),
                PageDeclaration("plugins.sample", "#GuestPage", SidecarNxmlOperation.Page, """
                    <Page Key="GuestPage" Label="Guest"><Text Content="Hello" /></Page>
                    """)], features: SidecarFeatures.All, nxml: adapter);
        using (market) using (marketPeer) using (plugin) using (pluginPeer)
        {
            var shell = fixture.Shell;
            var nav = shell.Stage.Navigation;
            var launcher = nav.Current;
            shell.Renderer.ReducedMotion = true;
            var marketLoop = market.RunReceiveLoopAsync().AsTask();
            var pluginLoop = plugin.RunReceiveLoopAsync().AsTask();

            void Frame() => shell.Render(new(1000, 650));
            async Task SetPage(SidecarHostSession owner, int index, bool open = true)
            {
                var shown = adapter.ChangePageAsync(owner, 0, index, open, default).AsTask();
                for (int i = 0; !shown.IsCompleted && i < 250; i++) { Frame(); await Task.Delay(2); }
                await shown;
                Frame();
            }
            Nexa.Xsr.Renderer.XsrUiEntityId Click(string key)
            {
                Frame();
                var entity = FindByKey(shell, shell.Render(new(1000, 650)), key).Entity;
                AssertTrue(shell.Renderer.Activate(entity));
                return entity;
            }
            async Task Invoke(SidecarConnection peer, SidecarHostSession owner, int index)
            {
                var request = await peer.ReceiveAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(3));
                AssertEqual(SidecarMessageType.CommandRequest, request.MessageType);
                await SetPage(owner, index);
                await peer.SendAsync(new(SidecarProtocol.Version, SidecarMessageType.CommandResult, SidecarFrameTraits.Final,
                    request.CorrelationId, SidecarDataMessages.EncodeBinaryResult(true, new(0, []), null)));
            }
            await SetPage(market, 0);
            var home = nav.Current;
            await SetPage(market, 1);
            var detail = nav.Current;
            var manage = Click("ManageDetail");
            await Invoke(marketPeer, plugin, 0);
            var manager = nav.Current;
            AssertEqual(3, nav.Depth);
            AssertEqual("Plugins", FindByKey(shell, shell.Render(new(1000, 650)), "TitleSubpage").Text);
            var guest = Click("Guest");
            await Invoke(pluginPeer, plugin, 1);
            AssertEqual(4, nav.Depth);
            await SetPage(plugin, 1, false);
            AssertEqual(manager, nav.Current);
            AssertEqual(guest, shell.Renderer.Focused);
            Click("TitleBack");
            Frame();
            AssertEqual(detail, nav.Current);
            AssertEqual(manage, shell.Renderer.Focused);
            Click("TitleBack");
            Frame();
            AssertEqual(home, nav.Current);
            var rootButton = Click("Manage");
            await Invoke(marketPeer, plugin, 0);
            AssertEqual(2, nav.Depth);
            await SetPage(plugin, 0, false);
            AssertEqual(home, nav.Current);
            AssertEqual(rootButton, shell.Renderer.Focused);
            // A standalone open is not allowed to reuse the consumed handoff.
            await SetPage(plugin, 0);
            AssertEqual(1, nav.Depth);
            AssertEqual(manager, nav.Current);
            await SetPage(plugin, 0, false);
            AssertEqual(launcher, nav.Current);
            AssertEqual(0, warnings.Count);
            market.Dispose();
            plugin.Dispose();
            await Task.WhenAll(marketLoop, pluginLoop).WaitAsync(TimeSpan.FromSeconds(5));
        }
    }

    private static void SidecarPageControlAbi() => SidecarPageControlAbiAsync().GetAwaiter().GetResult();
    private static async Task SidecarPageControlAbiAsync()
    {
        using var fixture = new LaunchPageFixture(new ImmediateInstanceSource([]));
        var adapter = new DesktopSidecarNxml(fixture.Store);
        List<string> warnings = [];
        var fallback = fixture.Shell.Stage.Navigation.Current;
        bool active = true;
        var view = adapter.Attach(fixture.Shell, fixture.Intents, fixture.Store, warnings.Add, windowActive: () => active);
        var (session, peer) = await ActivateCaptionPatch(new(), "", declarations:
            [PageDeclaration("test.page", "#ControlledPage", SidecarNxmlOperation.Page, """<Page Key="ControlledPage"><Text Content="Controlled" /></Page>"""),
                PageDeclaration("test.child", "#ChildPage", SidecarNxmlOperation.Page, """
                    <Page Key="ChildPage" Label="添加好友" DismissCommand="ui.page.back">
                      <StackPanel><TextInput Key="ChildInput" Label="Player ID" /><Button Key="SubmitDraft" Label="Send" Content="Send" Command="ui.sidecar.clipboard.copy" ArgumentFrom="ChildInput" />
                        <Button Key="ToRequests" Label="Requests" Content="Requests" Command="ui.sidecar.page.open" Argument="#RequestsPage" />
                      </StackPanel>
                    </Page>
                    """),
                PageDeclaration("test.requests", "#RequestsPage", SidecarNxmlOperation.Page,
                    """<Page Key="RequestsPage" Label="好友申请" DismissCommand="ui.page.back"><Text Content="Requests" /></Page>""")],
            features: SidecarFeatures.All, nxml: adapter);
        var (other, otherPeer) = await ActivateCaptionPatch(new(), "", declarations:
            [PageDeclaration("test.other", "#OtherControlledPage", SidecarNxmlOperation.Page, """<Page Key="OtherControlledPage"><Text Content="Other" /></Page>""")],
            features: SidecarFeatures.All, nxml: adapter);
        using (session) using (peer) using (other) using (otherPeer)
        {
            var caller = new SidecarHostCaller(session.PluginName, session.SessionId);
            var api = new SidecarPageControlApi(_ => session, new NoopDispatchObserver(), adapter.ReadPagesAsync, adapter.ChangePageAsync);
            var routes = api.Routes.ToDictionary(route => route.ContractId);
            AssertFalse(routes[1281].Authorize(caller with { SessionId = other.SessionId }));
            AssertFalse(routes[1280].Authorize(caller with { PackageName = "Other" }));
            SidecarHostRequestClient? wire = null;
            using var requests = wire = new(async (frame, token) =>
            {
                var request = SidecarDataMessages.DecodeBinaryRequest(frame.Payload.Span);
                var route = routes[request.ContractId];
                var result = route.Authorize(caller) ? await route.Invoke(caller, request.Value, token)
                    : XsrResult.Failure<SidecarBinaryValue>(XsrRuntimeErrors.RouteNotFound());
                AssertTrue(wire!.TryAcceptReply(new(SidecarProtocol.Version, route.IsQuery ? SidecarMessageType.QueryResult : SidecarMessageType.CommandResult,
                    SidecarFrameTraits.None, frame.CorrelationId, SidecarDataMessages.EncodeBinaryResult(result.IsSuccess,
                        result.IsSuccess ? result.Value : new(SidecarWireCodecs.GeneratedDto, []), result.Error?.Code.Value))));
            });
            requests.Activate(SidecarFeatures.All);
            var client = new SidecarPageControlClient(requests, new NoopDispatchObserver());
            AssertTrue(client.Commands.TryResolve(Pages.SidecarPageControlRoutes.Open, out var open));
            AssertTrue(client.Commands.TryResolve(Pages.SidecarPageControlRoutes.Close, out var close));
            AssertTrue(client.Queries.TryResolve(Pages.SidecarPageControlRoutes.State, out var read));
            AssertFalse((await client.Commands.Dispatch(open, new Pages.HostPageChange(0, 0)).Completion).IsSuccess);
            AssertTrue((await client.DiscoverAsync()).IsSuccess);
            fixture.Shell.Renderer.ReducedMotion = true;
            void Frame() => fixture.Shell.Render(new(1000, 650));
            async Task Present()
            {
                var until = DateTime.UtcNow.AddSeconds(3);
                while (adapter.PendingPageControls == 0 && DateTime.UtcNow < until) await Task.Delay(1);
                AssertTrue(adapter.PendingPageControls > 0);
                do
                {
                    Frame();
                    if (adapter.PendingPageControls == 0) return;
                    await Task.Delay(1);
                } while (DateTime.UtcNow < until);
                AssertEqual(0, adapter.PendingPageControls);
            }
            Frame();
            var state = client.Queries.QueryAsync<Pages.HostPageQuery, Pages.HostPageState>(read, new(0)).AsTask();
            await Present();
            var initial = await state;
            AssertTrue(initial.IsSuccess); AssertEqual(3, initial.Value.Pages.Length);
            AssertEqual("#ControlledPage", initial.Value.Pages[0].Target); AssertFalse(initial.Value.Pages[0].Visible);
            var opening = client.Commands.Dispatch(open, new Pages.HostPageChange(0, 0)).Completion;
            AssertEqual(fallback, fixture.Shell.Stage.Navigation.Current);
            await Present(); AssertTrue((await opening).IsSuccess);
            var page = fixture.Shell.Stage.Navigation.Current; AssertFalse(page == fallback);
            state = client.Queries.QueryAsync<Pages.HostPageQuery, Pages.HostPageState>(read, new(0)).AsTask();
            await Present(); AssertTrue((await state).Value.Pages[0].Visible);
            active = false;
            state = client.Queries.QueryAsync<Pages.HostPageQuery, Pages.HostPageState>(read, new(0)).AsTask();
            await Present(); AssertFalse((await state).Value.Pages[0].Visible);
            active = true;
            // Subpages use the Host title and return stack, including nested navigation.
            var child = client.Commands.Dispatch(open, new Pages.HostPageChange(0, 1)).Completion;
            await Present(); AssertTrue((await child).IsSuccess);
            Frame();
            var add = fixture.Shell.Stage.Navigation.Current;
            var scene = fixture.Shell.Render(new(1000, 650));
            AssertEqual("添加好友", FindByKey(fixture.Shell, scene, "TitleSubpage").Text);
            var draft = FindByKey(fixture.Shell, scene, "ChildInput").Entity;
            fixture.Shell.Renderer.SetTextInputValue(draft, "keep-this-id");
            var toRequests = FindByKey(fixture.Shell, scene, "ToRequests").Entity;
            AssertTrue(fixture.Shell.Renderer.Activate(toRequests));
            Frame();
            scene = fixture.Shell.Render(new(1000, 650));
            AssertEqual(3, fixture.Shell.Stage.Navigation.Depth);
            AssertEqual("好友申请", FindByKey(fixture.Shell, scene, "TitleSubpage").Text);
            var cycle = client.Commands.Dispatch(open, new Pages.HostPageChange(0, 1)).Completion;
            await Present(); AssertFalse((await cycle).IsSuccess);
            AssertTrue(fixture.Shell.Renderer.Activate(FindByKey(fixture.Shell, scene, "TitleBack").Entity));
            Frame();
            scene = fixture.Shell.Render(new(1000, 650));
            AssertEqual(add, fixture.Shell.Stage.Navigation.Current);
            AssertEqual(toRequests, fixture.Shell.Renderer.Focused);
            AssertEqual("keep-this-id", fixture.Shell.Renderer.ReadIntentArgument(FindByKey(fixture.Shell, scene, "SubmitDraft").Entity));
            AssertTrue(fixture.Shell.Renderer.Activate(FindByKey(fixture.Shell, scene, "TitleBack").Entity));
            Frame();
            AssertEqual(page, fixture.Shell.Stage.Navigation.Current);
            AssertEqual(1, fixture.Shell.Stage.Navigation.Depth);
            // Another session cannot close the visible page, even with the same document index.
            var foreignClose = adapter.ChangePageAsync(other, 0, 0, false, default).AsTask();
            await Present(); await foreignClose; AssertEqual(page, fixture.Shell.Stage.Navigation.Current);
            var closing = client.Commands.Dispatch(close, new Pages.HostPageChange(0, 0)).Completion;
            await Present(); AssertTrue((await closing).IsSuccess); AssertEqual(fallback, fixture.Shell.Stage.Navigation.Current);
            var orphan = client.Commands.Dispatch(open, new Pages.HostPageChange(0, 1)).Completion;
            await Present(); AssertFalse((await orphan).IsSuccess);
            AssertFalse((await client.Commands.Dispatch(open, new Pages.HostPageChange(0, 3)).Completion).IsSuccess);
            AssertFalse((await client.Commands.Dispatch(open, new Pages.HostPageChange(1, 0)).Completion).IsSuccess);
            // Admission is bounded, and cancellation frees capacity without rendering a frame.
            using var cancel = new CancellationTokenSource();
            var pending = Enumerable.Range(0, 8).Select(_ => adapter.ReadPagesAsync(session, 0, cancel.Token).AsTask()).ToArray();
            AssertEqual(8, adapter.PendingPageControls);
            bool full = false;
            try { await adapter.ReadPagesAsync(session, 0, default); } catch (InvalidOperationException) { full = true; }
            AssertTrue(full); cancel.Cancel();
            foreach (var task in pending) { try { await task; } catch (OperationCanceledException) { } AssertTrue(task.IsCanceled); }
            AssertEqual(0, adapter.PendingPageControls);
            // Model changes preserve exposure but invalidate a queued request's expected revision.
            var before = fixture.Store.Read<XsrNxmlModuleSnapshot>(adapter.State).Value!;
            var request = session.CapturePresentation(0);
            AssertTrue(request.IsProjected(before, 0));
            AssertFalse(request.IsProjected(before, 3));
            AssertFalse(request.IsProjected(null, 0));
            var stale = adapter.ChangePageAsync(session, 0, 0, true, default).AsTask();
            await session.UpdatePresentationModelsAsync(0, new Dictionary<int, IReadOnlyDictionary<string, string>> { [0] = new Dictionary<string, string>() });
            var updated = session.CapturePresentation(1);
            AssertEqual(request.Documents[0].Exposure, updated.Documents[0].Exposure);
            AssertFalse(updated.IsProjected(before, 0));
            Frame(); bool rejected = false;
            try { await stale; } catch (InvalidOperationException) { rejected = true; }
            AssertTrue(rejected); AssertEqual(fallback, fixture.Shell.Stage.Navigation.Current);
            // Replacing the presentation while a subpage is visible must also retire its detached parent.
            var showingParent = adapter.ChangePageAsync(session, 1, 0, true, default).AsTask();
            await Present(); await showingParent;
            AssertTrue(updated.IsProjected(fixture.Store.Read<XsrNxmlModuleSnapshot>(adapter.State).Value, 0));
            var showingChild = adapter.ChangePageAsync(session, 1, 1, true, default).AsTask();
            await Present(); await showingChild;
            AssertEqual(2, fixture.Shell.Stage.Navigation.Depth);
            AssertTrue(fixture.Shell.Stage.Navigation.Contains(page));
            // Source replacement cancels old work before another UI frame.
            var retired = adapter.ChangePageAsync(session, 1, 0, true, default).AsTask();
            await session.ReplacePresentationAsync(1, []);
            AssertFalse(request.IsProjected(before, 0));
            try { await retired; } catch (OperationCanceledException) { }
            AssertTrue(retired.IsCanceled); AssertEqual(0, adapter.PendingPageControls);
            Frame();
            AssertEqual(fallback, fixture.Shell.Stage.Navigation.Current);
            AssertEqual(1, fixture.Shell.Stage.Navigation.Depth);
            AssertFalse(fixture.Shell.Stage.Navigation.Contains(page));
            AssertFalse(fixture.Shell.Stage.Navigation.Contains(add));
            AssertFalse(fixture.Shell.Stage.Navigation.Pop());
            // A paused renderer cannot retain the queue or execute a timed-out request later.
            bool expired = false;
            try { await adapter.ChangePageAsync(other, 0, 0, true, default); } catch (TimeoutException) { expired = true; }
            AssertTrue(expired); AssertEqual(0, adapter.PendingPageControls);
            Frame(); AssertEqual(fallback, fixture.Shell.Stage.Navigation.Current);
            var detached = adapter.ReadPagesAsync(other, 0, default).AsTask();
            view.Dispose();
            try { await detached; } catch (OperationCanceledException) { }
            AssertTrue(detached.IsCanceled); AssertEqual(0, adapter.PendingPageControls);
            bool unavailable = false;
            try { await adapter.ReadPagesAsync(other, 0, default); } catch (InvalidOperationException) { unavailable = true; }
            AssertTrue(unavailable); AssertEqual(0, warnings.Count);
            session.Dispose(); AssertFalse((await client.DiscoverAsync()).IsSuccess);
        }
    }
}

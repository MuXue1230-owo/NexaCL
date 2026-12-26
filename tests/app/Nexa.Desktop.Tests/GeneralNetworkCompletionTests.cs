using Nexa.Desktop;
using Nexa.Desktop.Ui;
using Nexa.Services.Downloads;
using Nexa.Services.Network;
using Nexa.Services.Resources;
using Nexa.Services.Settings;
using Nexa.Xsr;
using Nexa.Xsr.Renderer;
using Nexa.Xsr.Renderer.Backend.Avalonia;
using Nexa.Xsr.Runtime;
using Nexa.Xsr.State;

namespace Nexa.Desktop.Tests;

internal static partial class Program
{
    private static void StartupHintsConsumeCommittedChoiceAndKeepLaunchProgress()
    {
        var recording = new RecordingStartRoute { Hang = true };
        using var fixture = ComposeLaunchOverlayFixture(recording);
        AssertTrue(fixture.Foundation.Commands.TryResolve(SettingsPolicyContract.SetCommand, out var set));
        void Apply(bool value)
        {
            var dispatched = fixture.Foundation.Commands.Dispatch(set, new SettingsMutation("general.launch-hints", SettingsLayer.Global,
                new(SettingsOverrideMode.Custom, value ? "true" : "false")));
            AssertTrue(dispatched.Completion.GetAwaiter().GetResult().IsSuccess);
            var settings = CommittedSettingsRead.QueryAsync(fixture.Foundation.Queries, default).AsTask().GetAwaiter().GetResult()!;
            fixture.Controller.SetStartupHintsVisible(bool.Parse(settings.Values.Single(item => item.Key == "general.launch-hints").Value.Value!));
        }
        Apply(false); SelectFirstAccountAndLaunch(fixture, recording);
        var scene = fixture.Shell.Render(new(1000, 650));
        AssertFalse(HasKey(fixture.Shell, scene, "LaunchingHintBox"));
        AssertTrue(HasKey(fixture.Shell, scene, "LaunchingPercentValue"));
        AssertTrue(HasKey(fixture.Shell, scene, "LaunchingCancelButton"));
        Apply(true); scene = fixture.Shell.Render(new(1000, 650));
        AssertTrue(HasKey(fixture.Shell, scene, "LaunchingHintBox"));
        var options = new (string Key, DesktopDestination Destination)[]
        {
            ("launch", DesktopDestination.Launch), ("install", DesktopDestination.Install), ("resources", DesktopDestination.Resources),
            ("settings", DesktopDestination.Settings), ("java", DesktopDestination.Java), ("storage", DesktopDestination.Storage),
            ("about", DesktopDestination.About), ("tasks", DesktopDestination.Tasks),
        };
        foreach (var option in options)
        {
            var result = fixture.Foundation.Commands.Dispatch(set, new SettingsMutation("general.startup-page", SettingsLayer.Global,
                new(SettingsOverrideMode.Custom, option.Key))).Completion.GetAwaiter().GetResult();
            AssertTrue(result.IsSuccess); AssertEqual(option.Destination, SystemPreferencesSession.StartupDestination(option.Key));
        }
        AssertFalse(fixture.Foundation.Commands.Dispatch(set, new SettingsMutation("general.startup-page", SettingsLayer.Global,
            new(SettingsOverrideMode.Custom, "https://arbitrary.example/"))).Completion.GetAwaiter().GetResult().IsSuccess);
        AssertEqual(DesktopDestination.Launch, SystemPreferencesSession.StartupDestination(null));
    }

    private static void ResourceUnifiedCatalogIgnoresLegacyPriorityWithoutSourceSelector()
    {
        using var fixture = new LaunchPageFixture(new ImmediateInstanceSource([]));
        AssertTrue(fixture.Foundation.Commands.TryResolve(SettingsPolicyContract.SetCommand, out var set));
        var queries = new XsrQueryRouterBuilder(); int searches = 0;
        ResourceSearchQuery? last = null;
        queries.Register<ResourceSearchQuery, ResourceSearchResult>(ResourceCatalogContract.Search,
            (query, _) => { last = query; Interlocked.Increment(ref searches); return new(XsrResult.Success(new ResourceSearchResult([], 0, 0))); });
        queries.Register<ResourceNetworkPolicyQuery, ResourceNetworkPolicySnapshot>(ResourceCatalogContract.NetworkPolicy, (_, _) =>
        {
            var values = fixture.Foundation.Host.SettingsPolicy.Read(new()).Value!.Values;
            string priority = values.Single(item => item.Key == "network.resource-source").Value.Value!;
            return new(XsrResult.Success(new ResourceNetworkPolicySnapshot(priority, true, null)));
        });
        using var page = new ResourcesPageController(fixture.Shell, fixture.Intents, queries.Build(new NoopDispatchObserver()), fixture.Store, _ => { });
        fixture.Shell.Renderer.ReducedMotion = true; fixture.Shell.Stage.Navigation.Replace(page.Page);
        var scene = fixture.Shell.Render(new(1000, 800));
        AssertTrue(SpinWait.SpinUntil(() => { scene = fixture.Shell.Render(new(1000, 800)); return Volatile.Read(ref searches) == 1; }, TimeSpan.FromSeconds(5)));
        AssertTrue(last is { MirrorFirst: false, Provider: null });
        void Apply(string priority)
        {
            int before = searches;
            AssertTrue(fixture.Foundation.Commands.Dispatch(set, new SettingsMutation("network.resource-source", SettingsLayer.Global,
                new(SettingsOverrideMode.Custom, priority))).Completion.GetAwaiter().GetResult().IsSuccess);
            for (int i = 0; i < 5; i++) scene = fixture.Shell.Render(new(1000, 800));
            AssertEqual(before, Volatile.Read(ref searches));
            AssertTrue(scene.Nodes.Any(node => node.Text == "NexaUnifiedSource"));
            AssertFalse(scene.Nodes.Any(node => fixture.Shell.Tree.Name(node.Entity) is "ResourceNetwork" or "ResourceProvider"));
        }
        Apply("official-first");
        Apply("follow-request");
    }

    private static void MediaMenuDeduplicatesAndRetiresOnlyOwnedItems()
    {
        using var fixture = new LaunchPageFixture(new ImmediateInstanceSource([]));
        var foreign = new XsrUiContextMenuItem("Foreign", XsrSemanticId.Parse("ui.test.foreign"));
        fixture.Shell.Tree.SetComponent(fixture.Shell.Root, new XsrUiContextMenu([
            foreign, new("old media", XsrSemanticId.Parse("ui.media.next")), new("duplicate", XsrSemanticId.Parse("ui.media.next"))]));
        var session = new DesktopMediaSession(fixture.Foundation.Queries, fixture.Foundation.Commands, fixture.Store, fixture.Shell,
            fixture.Intents, new AvaloniaUiPlatformActions(), _ => { });
        try
        {
            var menu = fixture.Shell.Tree.GetComponent<XsrUiContextMenu>(fixture.Shell.Root)!.Items;
            AssertEqual(5, menu.Count); AssertEqual(1, menu.Count(item => item.Command == XsrSemanticId.Parse("ui.media.next")));
            AssertTrue(menu.Contains(foreign));
        }
        finally { session.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
        var remaining = fixture.Shell.Tree.GetComponent<XsrUiContextMenu>(fixture.Shell.Root)!.Items;
        AssertEqual(1, remaining.Count); AssertEqual(foreign, remaining[0]);
    }
}

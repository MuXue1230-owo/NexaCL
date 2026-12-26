using Nexa.Core.Media;
using Nexa.Desktop.Ui;
using Nexa.Services.Accounts;
using Nexa.Xsr;
using Nexa.Xsr.Renderer;
using Nexa.Xsr.Runtime;

namespace Nexa.Desktop.Tests;

internal static partial class Program
{
    // Synthetic 64×32 RGBA PNG. Both 10×16 faces have a cyan border and a white diamond.
    private static PngImage WardrobeDesktopCape() => PngImage.TryCreate(Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAEAAAAAgCAYAAACinX6EAAAA8klEQVR42u2X2wYCURiF5w16hV6g03R8mBgiIiIiIl32ZNH5ND1ArxDdlxn2WEa21UX0sz4We//Wxfwf+2KCYrh4/SKBFZKPje43Kt90zQkoddfeoACma05AOdp4gwKYrjkBld42y+MZp8EZCmC65gRU+7s0biEXN0cBTNecgNpgny2SnPN3FMB0zQlwC4TDw8czCmC65gTUR8dsgeScv6MApmtOQGN8SpN/126OApiuOQHNyTmLWwhnKIDpmhPQml68QQFM15yA9uzqDQpguuYEdOaxNyiA6epnyJqAwnLlDQpguhIghBBCCCGEEEKIf+UNSx7oht3tO4IAAAAASUVORK5CYII="))!;

    // Only the private offline routes are installed. Online inventory, skin upload,
    // remote texture fetching and selecting an account-owned cape cannot succeed.
    private sealed class OfflineWardrobeFixture : IDisposable
    {
        public LaunchPageFixture App { get; } = LibraryFixture(LaunchProfileKind.Offline);
        private WardrobePageController Page { get; }
        public int Reads { get; private set; }
        public List<AccountWardrobeOfflineQuery> Previews { get; } = [];
        public List<AccountWardrobeSetOfflineCommand> Writes { get; } = [];
        public string SelectedPath { get; set; } = @"C:\我的游戏\本地皮肤.png";
        public AccountWardrobeResolvedTextures Current { get; private set; }

        public OfflineWardrobeFixture(bool equipped)
        {
            PngImage skin = WardrobeDesktopSkin(), cape = WardrobeDesktopCape();
            Current = new(null, null, false, equipped ? skin : null, equipped ? cape : null);
            XsrQueryRouterBuilder queries = new();
            queries.Register<AccountWardrobeQuery, AccountWardrobeSnapshot>(AccountWardrobeContract.Read, (_, _) =>
            {
                Reads++;
                return ValueTask.FromResult(XsrResult.Success(WardrobeDesktopSnapshot(App, "") with
                {
                    Current = Current,
                    Capes = [],
                    CanChooseCape = false,
                    CanUploadSkin = false
                }));
            });
            queries.Register<AccountWardrobeOfflineQuery, AccountWardrobeSkinPreview>(AccountWardrobeContract.PreviewOffline, (request, _) =>
            {
                Previews.Add(request);
                return ValueTask.FromResult(XsrResult.Success(new AccountWardrobeSkinPreview(
                    request.Kind == AccountWardrobeTextureKind.Cape ? cape : skin, request.IsSlim, Path.GetFileName(request.Path))));
            });
            XsrCommandRouterBuilder commands = new();
            commands.Register<AccountWardrobeSetOfflineCommand>(AccountWardrobeContract.SetOffline, (command, _) =>
            {
                Writes.Add(command);
                var image = command.PngBytes.Length == 0 ? null : PngImage.TryCreate(command.PngBytes);
                Current = command.Kind == AccountWardrobeTextureKind.Cape
                    ? Current with { Cape = image }
                    : Current with { Skin = image, IsSlim = command.IsSlim };
                return ValueTask.FromResult(XsrResult.Success());
            });
            Page = new WardrobePageController(App.Shell, App.Intents, queries.Build(new NoopDispatchObserver()),
                commands.Build(new NoopDispatchObserver()), App.Store, App.Feedback);
            Page.ConfigureFilePicker(_ => Task.FromResult<string?>(SelectedPath));
            App.Shell.Stage.Navigation.Replace(Page.Page);
            WardrobePump(App, () => WardrobeEnabled(App, "WardrobeBrowseCape"));
        }

        public void Dispose() { Page.Dispose(); App.Dispose(); }
    }

    private static void WardrobeOfflineLocalSlots()
    {
        using var fixture = new OfflineWardrobeFixture(equipped: false);
        var app = fixture.App;
        AssertTrue(WardrobeVisible(app, "WardrobeBrowseCape"));
        AssertFalse(WardrobeVisible(app, "WardrobeLibrary"));
        AssertFalse(WardrobeVisible(app, "WardrobeSkinClear"));
        AssertFalse(WardrobeVisible(app, "WardrobeCapeClear"));
        WardrobeEmit(app, "ui.wardrobe.browse", "WardrobeBrowse");
        WardrobePump(app, () => WardrobeEnabled(app, "WardrobeUpload"));
        AssertEqual(fixture.SelectedPath, fixture.Previews.Single().Path);
        AssertEqual(AccountWardrobeTextureKind.Skin, fixture.Previews.Single().Kind);
        AssertTrue(WardrobeVisible(app, "WardrobeHeadPreview"));
        WardrobeEmit(app, "ui.wardrobe.slim", "WardrobeSlim");
        WardrobePump(app, () => fixture.Previews.Count == 2 && WardrobeEnabled(app, "WardrobeUpload"));
        app.Shell.Renderer.SetTextInputValue(FindEntity(app.Shell, "WardrobeSkinPath"), "stale.png");
        WardrobeEmit(app, "ui.wardrobe.upload", "WardrobeUpload");
        app.Shell.Render(new(800, 600));
        AssertEqual(0, fixture.Writes.Count);
        AssertFalse(WardrobeEnabled(app, "WardrobeUpload"));
        app.Shell.Renderer.SetTextInputValue(FindEntity(app.Shell, "WardrobeSkinPath"), fixture.SelectedPath);
        WardrobeEmit(app, "ui.wardrobe.preview", "WardrobePreview");
        WardrobePump(app, () => WardrobeEnabled(app, "WardrobeUpload"));
        WardrobeEmit(app, "ui.wardrobe.upload", "WardrobeUpload");
        WardrobePump(app, () => WardrobeEnabled(app, "WardrobeSkinClear"));
        var skin = fixture.Current.Skin;
        AssertTrue(skin is not null && fixture.Current.IsSlim && fixture.Current.Cape is null);
        AssertTrue(fixture.Writes.Single().IsSlim);
        AssertEqual(LaunchProfileKind.Offline, fixture.Writes.Single().Identity.Kind);
        fixture.SelectedPath = @"C:\我的游戏\自绘披风.png";
        WardrobeEmit(app, "ui.wardrobe.browse.cape", "WardrobeBrowseCape");
        WardrobePump(app, () => WardrobeEnabled(app, "WardrobeUpload"));
        AssertEqual(AccountWardrobeTextureKind.Cape, fixture.Previews[^1].Kind);
        AssertFalse(WardrobeVisible(app, "WardrobeHeadPreview"));
        var cape = app.Shell.Tree.GetComponent<XsrUiImage>(FindEntity(app.Shell, "WardrobeTexturePreview"))!.Raster!;
        AssertEqual(3, cape.Layers.Count);
        AssertEqual(WardrobeDesktopCape().Key, cape.Image.Key);
        AssertTrue(cape.Layers.All(layer => layer.SourceImage is null));
        WardrobeEmit(app, "ui.wardrobe.upload", "WardrobeUpload");
        WardrobePump(app, () => WardrobeEnabled(app, "WardrobeCapeClear"));
        AssertTrue(ReferenceEquals(skin, fixture.Current.Skin) && fixture.Current.IsSlim);
        AssertEqual(cape.Image.Key, fixture.Current.Cape!.Key);
        AssertFalse(fixture.Writes[^1].IsSlim);
        WardrobeEmit(app, "ui.wardrobe.skin.clear", "WardrobeSkinClear");
        WardrobePump(app, () => fixture.Writes.Count == 3 && !WardrobeVisible(app, "WardrobeSkinClear") && WardrobeEnabled(app, "WardrobeCapeClear"));
        AssertTrue(fixture.Current.Skin is null && fixture.Current.Cape is not null);
        WardrobeEmit(app, "ui.wardrobe.cape.clear", "WardrobeCapeClear");
        WardrobePump(app, () => fixture.Writes.Count == 4 && !WardrobeVisible(app, "WardrobeCapeClear") && WardrobeEnabled(app, "WardrobeBrowseCape"));
        AssertTrue(fixture.Current.Skin is null && fixture.Current.Cape is null);
        AssertTrue(fixture.Writes.TakeLast(2).All(command => command.PngBytes.Length == 0));
    }

    private static void WardrobeOrbitProjectsLiveMeshes()
    {
        using var fixture = new OfflineWardrobeFixture(equipped: true);
        var app = fixture.App;
        int reads = fixture.Reads;
        var cape = FindEntity(app.Shell, "WardrobeCapePreview.offline");
        var player = FindEntity(app.Shell, "WardrobePlayerPreview");
        var renderer = app.Shell.Renderer;
        XsrUiRasterImage Recipe(XsrUiEntityId entity) => app.Shell.Tree.GetComponent<XsrUiImage>(entity)!.Raster!;
        var playerBefore = Recipe(player);
        var capeBefore = Recipe(cape);
        AssertEqual(3, capeBefore.Layers.Count);
        AssertTrue(playerBefore.Layers.Count > 30);
        DragWardrobeModel(app, "WardrobePlayerPreview", 800, 600);
        var playerAfter = Recipe(player);
        AssertFalse(ReferenceEquals(playerBefore, playerAfter));
        AssertFalse(playerAfter.Layers[0].Transform == playerBefore.Layers[0].Transform);
        AssertTrue(ReferenceEquals(capeBefore, Recipe(cape)));
        DragWardrobeModel(app, "WardrobeCapePreview.offline", 800, 600);
        AssertTrue(ReferenceEquals(playerAfter, Recipe(player)));
        AssertFalse(ReferenceEquals(capeBefore, Recipe(cape)));
        AssertEqual(capeBefore.Image.Key, Recipe(cape).Image.Key);
        var orbit = app.Shell.Tree.GetComponent<XsrUiOrbit>(player)!;
        var rect = app.Shell.Render(new(800, 600)).Nodes.Single(node => node.Entity == player).Rect;
        AssertTrue(renderer.PointerPressed(new(rect.X + rect.Width / 2, rect.Y + rect.Height / 2)));
        AssertTrue(renderer.CancelPointerGesture());
        long previous = orbit.Revision;
        renderer.PointerMoved(new(rect.X + rect.Width, rect.Y + rect.Height));
        app.Shell.Render(new(800, 600));
        AssertEqual(previous, orbit.Revision);
        WardrobeEmit(app, "ui.wardrobe.view.current", "WardrobeCurrentView");
        app.Shell.Render(new(800, 600));
        AssertEqual(0d, orbit.Yaw); AssertEqual(0d, orbit.Pitch);
        AssertEqual(reads, fixture.Reads); AssertEqual(0, fixture.Writes.Count);
    }

    private static void DragWardrobeModel(LaunchPageFixture app, string name, int width, int height)
    {
        var entity = FindEntity(app.Shell, name);
        var rect = app.Shell.Render(new(width, height)).Nodes.Single(node => node.Entity == entity).Rect;
        var start = new XsrUiPoint(rect.X + rect.Width / 2, rect.Y + rect.Height / 2);
        var end = new XsrUiPoint(start.X - 118, start.Y + 12);
        var renderer = app.Shell.Renderer;
        AssertTrue(renderer.PointerPressed(start));
        AssertTrue(renderer.PointerMoved(end));
        app.Shell.Render(new(width, height));
        AssertTrue(renderer.PointerReleased(end));
        app.Shell.Render(new(width, height));
    }
}

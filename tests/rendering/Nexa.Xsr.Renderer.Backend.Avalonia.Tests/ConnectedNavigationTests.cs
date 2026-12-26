using Avalonia;
using Avalonia.Media;
using Avalonia.Threading;
using Nexa.Xsr;
using Nexa.Xsr.State;

namespace Nexa.Xsr.Renderer.Backend.Avalonia.Tests;

internal static partial class Program
{
    private static void ConnectedNavigationRetainsOnlyVisibleDecorations()
    {
        AssertEqual(new XsrUiColor(43, 51, 64), AvaloniaUiSceneNodeControl.InputForeground(default, new(false)));
        AssertEqual(new XsrUiColor(232, 237, 245), AvaloniaUiSceneNodeControl.InputForeground(default, new(true)));
        var ink = new XsrUiColor(40, 190, 180);
        AssertEqual(ink, AvaloniaUiSceneNodeControl.InputForeground(ink, new(true)));
        AssertEqual(ink, AvaloniaUiSceneNodeControl.InputForeground(default,
            new(true) { CustomPalette = new(default, ink, default) }));
        var shell = XsrUiShellComposer.Compose(new XsrStateStoreBuilder().Build());
        var tree = shell.Tree;
        var navigation = shell.Stage.Navigation;
        var list = tree.Create("source");
        var detail = tree.Create("destination");
        var title = tree.Create("selected-name");
        var heading = tree.Create("project-name");
        tree.SetComponent(list, new XsrUiStackPanel(XsrUiOrientation.Vertical));
        tree.SetComponent(detail, new XsrUiStackPanel(XsrUiOrientation.Vertical));
        tree.SetComponent(title, new XsrUiText("Sodium"));
        tree.SetComponent(heading, new XsrUiText("Sodium"));
        tree.SetComponent(title, new XsrUiElement { Height = 32, Margin = new XsrUiThickness(12, 100, 0, 0) });
        tree.SetComponent(heading, new XsrUiElement { Height = 40, Margin = new XsrUiThickness(28, 12, 0, 0) });
        tree.Attach(title, list);
        tree.Attach(heading, detail);
        XsrUiTransition.Connect(tree, heading, title);
        using var surface = new AvaloniaUiSceneSurface(shell);
        void Commit()
        {
            surface.CommitScene();
            surface.Measure(new Size(850, 500));
            surface.Arrange(new Rect(0, 0, 850, 500));
        }
        shell.Renderer.ReducedMotion = false;
        navigation.Replace(list);
        Commit(); Commit();
        AssertEqual(0, surface.Connections.Count);
        navigation.Push(detail, title);
        Commit();
        AssertEqual(1, surface.Connections.Count);
        var pair = surface.Connections.Single();
        AssertTrue(pair.Origin == title && pair.Destination == heading);
        AssertFalse(pair.Start.IsHitTestVisible || pair.End!.IsHitTestVisible);
        AssertFalse(pair.Start.Node.IsAccessible || pair.End!.Node.IsAccessible);
        AssertEqual(1d, pair.Start.Opacity);
        AssertEqual(0d, pair.End!.Opacity);
        var source = pair.Start.Node;
        var target = pair.End!.Node;
        AssertTrue(ConnectedVisual.Create(source with { IsFocusable = true }, target) is null);
        AssertTrue(ConnectedVisual.Create(source, target with { ThemeActivationGeneration = 5 }) is null);
        AssertTrue(ConnectedVisual.Create(source, target with { Text = "A different project" }) is null);
        AssertTrue(ConnectedVisual.Create(source with { ClipRect = new(0, 0, 1, 1) }, target) is null);
        AssertTrue(ConnectedVisual.Create(source, target with { OverlayMotion = XsrUiOverlayMotionKind.Dialog }) is null);
        var glyph = source with { Text = null, ImageSource = "lucide/blocks" };
        AssertTrue(ConnectedVisual.Create(glyph, glyph with { ImageSource = "lucide/shirt" }) is null);
        AssertTrue(pair.CrossesLabel(source));
        AssertFalse(pair.CrossesLabel(source with { Rect = new(3000, 3000, 10, 12) }));
        pair.Present(.5, false);
        var a = ((MatrixTransform)pair.Start.RenderTransform!).Matrix;
        var b = ((MatrixTransform)pair.End!.RenderTransform!).Matrix;
        AssertTrue(a.M32 < 0 && b.M32 > 0);
        pair.Present(.5, true);
        AssertEqual(a, ((MatrixTransform)pair.Start.RenderTransform!).Matrix);
        AssertEqual(b, ((MatrixTransform)pair.End!.RenderTransform!).Matrix);
        pair.Present(0, false);

        // Before the first clock tick, return directly to the original scene.
        AssertTrue(navigation.Pop(out var focus) && focus == title);
        Commit();
        AssertEqual(0, surface.Connections.Count);
        AssertTrue(pair.Start.Parent is null && pair.End!.Parent is null);
        navigation.Push(detail);
        Commit();
        AssertEqual(1, surface.Connections.Count);
        shell.Renderer.ReducedMotion = true;
        Commit();
        AssertEqual(0, surface.Connections.Count);
        var live = surface.Children.OfType<AvaloniaUiSceneNodeControl>().Single(c => c.Node.Entity == heading);
        AssertEqual(1d, live.Opacity);
        navigation.Pop(); Commit();
        navigation.Push(detail); Commit();
        AssertEqual(0, surface.Connections.Count);
        shell.Renderer.ReducedMotion = false;
        navigation.Pop(); Commit();
        AssertEqual(1, surface.Connections.Count);
        AssertEqual(1d, surface.ConnectionProgress);
        surface.SetRasterPresentationEnabled(false);
        AssertEqual(0, surface.Connections.Count);
        surface.SetRasterPresentationEnabled(true);
        navigation.Push(detail);
        Commit();
        AssertEqual(1, surface.Connections.Count);
        tree.SetComponent(heading, new XsrUiText("Different project"));
        tree.MarkDirty(heading, XsrUiDirtyKinds.Paint);
        Commit();
        AssertEqual(0, surface.Connections.Count);
        AssertEqual(1d, surface.Children.OfType<AvaloniaUiSceneNodeControl>().Single(c => c.Node.Entity == heading).Opacity);
        surface.Dispose();
        Dispatcher.UIThread.RunJobs();
        Console.WriteLine("PASS: linked decoration geometry, reverse, content changes, visibility and reduced motion");
    }
}

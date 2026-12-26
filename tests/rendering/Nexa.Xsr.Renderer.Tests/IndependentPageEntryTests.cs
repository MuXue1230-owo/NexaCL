using Nexa.Xsr.State;

namespace Nexa.Xsr.Renderer.Tests;

internal static partial class Program
{
    private static void PageEntryTracksBelongToControls()
    {
        var tree = new XsrUiTree(); var store = new XsrStateStoreBuilder().Build();
        var stage = new XsrUiStage(tree, store);
        tree.SetComponent(stage.ContentHost, new XsrUiTransition { Key = "navigation", OffsetY = 16 });
        stage.Renderer.Viewport = new(400, 400);
        stage.Renderer.Render();
        var page = tree.Create("page"); tree.SetComponent(page, new XsrUiStackPanel(XsrUiOrientation.Vertical));
        var controls = new List<XsrUiEntityId>();
        foreach (string name in new[] { "one", "two", "three" })
        {
            var child = tree.Create(name); tree.SetComponent(child, new XsrUiText(name));
            tree.SetComponent(child, new XsrUiElement { Height = 30 }); tree.Attach(child, page); controls.Add(child);
        }
        stage.Navigation.Push(page);
        var scene = stage.Renderer.Render();
        AssertEqual(0d, stage.Renderer.GetTransitionOffsetY(stage.ContentHost));
        for (int i = 0; i < controls.Count; i++)
        {
            AssertEqual(8d, stage.Renderer.GetTransitionOffsetY(controls[i]));
            AssertEqual(i, scene.Nodes.Single(node => node.Entity == controls[i]).TransitionEntryOrder);
            stage.Renderer.SetTransitionOffsetY(controls[i], 0);
        }
        stage.Renderer.Render(); stage.Renderer.Render();
        foreach (var control in controls) AssertEqual(0d, stage.Renderer.GetTransitionOffsetY(control));

        var message = tree.Create("new-message");
        tree.SetComponent(message, new XsrUiText("A late response"));
        tree.Attach(message, page);
        scene = stage.Renderer.Render();
        AssertEqual(0d, stage.Renderer.GetTransitionOffsetY(message));
        AssertEqual(1d, scene.Nodes.Single(node => node.Entity == message).PresentationOpacity);

        var detail = tree.Create("details");
        var heading = tree.Create("heading");
        var other = tree.Create("subtitle");
        tree.SetComponent(detail, new XsrUiStackPanel(XsrUiOrientation.Vertical));
        tree.SetComponent(heading, new XsrUiText("one"));
        tree.SetComponent(other, new XsrUiText("description"));
        tree.Attach(heading, detail); tree.Attach(other, detail);
        XsrUiTransition.Connect(tree, heading, controls[0]);
        stage.Navigation.Push(detail, controls[0]);
        scene = stage.Renderer.Render();
        var key = scene.Nodes.Single(node => node.Entity == heading).TransitionKey;
        AssertTrue(XsrUiTransition.TryGetConnection(key, out var from) && from == controls[0]);
        AssertEqual(0d, stage.Renderer.GetTransitionOffsetY(heading));
        AssertEqual(8d, stage.Renderer.GetTransitionOffsetY(other));
        AssertTrue(stage.Navigation.Pop(out var target) && target == controls[0]);
        stage.Renderer.Render();
        foreach (var control in controls) AssertEqual(-6d, stage.Renderer.GetTransitionOffsetY(control));
        stage.Renderer.SetTransitionOffsetY(other, 0);
        stage.Navigation.Replace(detail);
        stage.Renderer.Render();
        AssertEqual(4d, stage.Renderer.GetTransitionOffsetY(other));
        // Copying the string into an ordinary key does not create a trusted link.
        tree.SetComponent(other, new XsrUiTransition { Key = key });
        tree.MarkDirty(other, XsrUiDirtyKinds.Paint);
        scene = stage.Renderer.Render();
        AssertTrue(scene.Nodes.Single(node => node.Entity == other).TransitionKey is null);
        tree.Destroy(controls[0]);
        tree.MarkDirty(heading, XsrUiDirtyKinds.Paint);
        scene = stage.Renderer.Render();
        AssertTrue(scene.Nodes.Single(node => node.Entity == heading).TransitionKey is null);
    }
}

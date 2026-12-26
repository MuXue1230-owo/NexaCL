using Nexa.Desktop.Ui;
using Nexa.Xsr.Renderer;
using Nexa.Xsr.Renderer.Nxml;
using Nexa.Xsr.Runtime;

namespace Nexa.Desktop;

internal sealed partial class DesktopSidecarNxml
{
    private const string MarketPackage = "Nexa.Cloud.Market.Sidecar";
    private const string DetailTarget = "#NscMarketDetailPage";
    private const string DetailBody = "NscMarketDetail";
    private const string DetailTitle = "NscMarketDetailTitle";

    // A retained detail document can still contain the last product when a
    // different tile is activated. Project a read-only heading synchronously.
    // Never write to the module's state or substitute a command or argument.
    internal static NxmlPreparedDocument ProjectProduct(NxmlPreparedDocument document,
        string id, string? heading, string? icon, string loading, out bool pending)
    {
        bool waiting = false;
        var root = Project(document.Root.Root);
        pending = waiting;
        return ReferenceEquals(root, document.Root.Root) ? document : document with { Root = new(root) };

        NxmlIrNode Project(NxmlIrNode node)
        {
            var detail = node.Children.FirstOrDefault(child => child.Key == DetailBody);
            if (detail is null)
            {
                for (int i = 0; i < node.Children.Count; i++)
                {
                    var child = Project(node.Children[i]);
                    if (ReferenceEquals(child, node.Children[i])) continue;
                    var children = node.Children.ToArray();
                    children[i] = child;
                    return node with { Children = children };
                }
                return node;
            }
            if (detail.IsVisible && MatchesProduct(detail, id)) return node;
            // A failure is a real destination, including its retry affordance.
            if (node.Children.Any(child => !ReferenceEquals(child, detail) && child.IsVisible && HasRetry(child)))
                return node with
                {
                    Children = node.Children.Select(child => ReferenceEquals(child, detail)
                    ? child with { IsVisible = false } : child).ToArray()
                };

            waiting = true;
            return node with
            {
                Children = node.Children.Select(child => ReferenceEquals(child, detail)
                ? Placeholder(child) : child with { IsVisible = false }).ToArray()
            };
        }

        NxmlIrNode Placeholder(NxmlIrNode node)
        {
            if (node.Command is not null) return node with { IsVisible = false, Enabled = false };
            if (node.Recipe == NxmlRuntimeRecipe.Text)
            {
                if (node.Key == DetailTitle)
                    return node with { Content = heading ?? loading, IsVisible = true };
                if (node.Key == "NscMarketDetailSummary" && heading is not null)
                    return node with { Content = loading, IsVisible = true };
            }
            if (node.Recipe == NxmlRuntimeRecipe.Image)
                return node with { IsVisible = icon is "lucide/blocks" or "lucide/shirt" && node.ImageSource == icon };
            if (node.Recipe != NxmlRuntimeRecipe.StackLayout) return node with { IsVisible = false };
            var children = node.Children.Select(Placeholder).ToArray();
            return node with { Children = children, IsVisible = children.Any(child => child.IsVisible) };
        }

        static bool HasRetry(NxmlIrNode node) =>
            (node.Command?.Value == "nsc.market.retry" && node.Argument == "detail") || node.Children.Any(HasRetry);
    }

    private static bool MatchesProduct(NxmlIrNode node, string id)
    {
        if (node.Command?.Value == "ui.sidecar.link.open" &&
            (node.Argument == "https://pcln.top/store/plugins/" + id ||
             node.Argument == "https://pcln.top/store/themes/" + id)) return true;
        foreach (var child in node.Children)
            if (MatchesProduct(child, id)) return true;
        return false;
    }

    private sealed partial class Session
    {
        private sealed record ProductSelection(Guid Owner, Guid Destination, string Id, XsrUiEntityId Tile,
            XsrUiEntityId Caption, XsrUiEntityId Icon, string? Heading, string? Symbol);
        private ProductSelection? _productSelection;
        private bool _previewingProduct;
        private NxmlPreparedDocument? _lastProduct;

        private void ForgetProduct()
        {
            _productSelection = null;
            _lastProduct = null;
            _previewingProduct = false;
        }

        private void SelectProduct(Guid source, XsrUiEntityId tile, XsrNxmlModuleView module, PageInstance page, string id)
        {
            if (module.PackageName != MarketPackage || module.Source.Target != DetailTarget) return;
            var tree = _shell.Tree;
            XsrUiEntityId caption = default, icon = default;
            string? heading = null, symbol = null;
            if (_snapshot?.Modules.Any(m => m.Exposure == source && m.PackageName == MarketPackage &&
                    m.Source.Target is "#NexaMcMarketPage" or "#NscMarketCatalogPage") == true &&
                _pages.TryGetValue(source, out var origin) && origin.Owns(tile) &&
                _shell.Renderer.ReadIntentArgument(tile) == DetailTarget + "?argument=" + id)
            {
                tree.Walk(tile, node =>
                {
                    if (_coordinator.TryGetExposure(node, out _) || tree.GetComponent<XsrUiElement>(node) is { IsVisible: false } ||
                        tree.GetComponent<XsrUiTextInput>(node) is not null) return false;
                    if (!caption.IsAssigned && tree.GetComponent<XsrUiText>(node) is { Content.Length: > 0 and <= 512 } text)
                    { caption = node; heading = text.Content; }
                    if (!icon.IsAssigned && tree.GetComponent<XsrUiImage>(node) is { Source: "lucide/blocks" or "lucide/shirt" } image)
                    { icon = node; symbol = image.Source; }
                    return true;
                });
            }
            _lastProduct = null;
            _productSelection = new(source, module.Exposure, id, tile, caption, icon, heading, symbol);
            ReloadProduct(module.Exposure, page, (NxmlPreparedDocument)module.Presentation.Artifact);
        }

        private void ReloadProduct(Guid exposure, PageInstance page, NxmlPreparedDocument document)
        {
            if (_productSelection is not { } selected || selected.Destination != exposure)
            { page.Reload(document); return; }
            if (ReferenceEquals(document, _lastProduct)) return;
            var tree = _shell.Tree;
            var copy = _shell.Renderer.LocalizeText(DesktopResourcesText.Raw("copy.7e74cabf57c0"));
            page.Reload(ProjectProduct(document, selected.Id, selected.Heading, selected.Symbol, copy, out _previewingProduct));
            _lastProduct = document;
            bool valid = selected.Tile.IsAssigned && _pages.TryGetValue(selected.Owner, out var parent) && parent.Owns(selected.Tile) &&
                _shell.Renderer.ReadIntentArgument(selected.Tile) == DetailTarget + "?argument=" + selected.Id;
            tree.Walk(page.Root, node =>
            {
                if (tree.Name(node) != DetailBody) return true;
                var card = valid && selected.Caption.IsAssigned ? tree.Parent(selected.Tile) : default;
                tree.Walk(node, child =>
                {
                    if (_coordinator.TryGetExposure(child, out _)) return false;
                    if (tree.Name(child) == DetailTitle)
                    {
                        // Connect the heading card, never the full scroll viewport.
                        var header = child;
                        while (tree.Parent(header) != node) header = tree.Parent(header);
                        if (header != child) XsrUiTransition.Connect(tree, header, card);
                        XsrUiTransition.Connect(tree, child, valid ? selected.Caption : default);
                    }
                    if (tree.GetComponent<XsrUiImage>(child) is { Source: "lucide/blocks" or "lucide/shirt" } glyph)
                        XsrUiTransition.Connect(tree, child, valid && glyph.Source == selected.Symbol ? selected.Icon : default);
                    return true;
                });
                return false;
            });
        }

        private bool IsPendingProductAction(Guid exposure, XsrUiEntityId source)
        {
            if (!_previewingProduct || _productSelection?.Destination != exposure || !_shell.Tree.IsAlive(source)) return false;
            for (var node = source; node.IsAssigned; node = _shell.Tree.Parent(node))
                if (_shell.Tree.Name(node) == DetailBody) return true;
            return false;
        }
    }
}

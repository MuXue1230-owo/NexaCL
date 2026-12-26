using System.Runtime.CompilerServices;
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

    private const string PendingBody = "NscMarketPreview";
    private const string PendingTitle = "NscMarketPendingTitle";

    // The snapshot belongs to this compiled document. Never keep a session-wide
    // reference after it retires or write display-only data back to the mirror.
    private readonly ConditionalWeakTable<NxmlPreparedDocument, ProductTemplate> _productTemplates = new();

    internal sealed class ProductTemplate(NxmlExtensionProgram program, IReadOnlyDictionary<string, string> data)
    {
        internal bool NeedsPreview(NxmlPreparedDocument document, string id)
        {
            if (!Flag("nsc.account.signed_in")) return false;
            if (!Flag("nsc.market.detail.ready")) return !Flag("nsc.market.detail.error");
            return !MatchesProduct(document.Root.Root, id);
        }

        private bool Flag(string key) => data.TryGetValue(key, out var value) && bool.TryParse(value, out var flag) && flag;

        internal NxmlPreparedDocument Preview(string? heading, string? symbol)
        {
            // Bind the existing loading region of this exact extension template.
            // An external activation has no tile and keeps its ordinary spinner.
            bool showTile = !string.IsNullOrEmpty(heading) && symbol is "lucide/blocks" or "lucide/shirt";
            Dictionary<string, string> display = new(data, StringComparer.Ordinal)
            {
                ["nsc.market.detail.busy"] = "true",
                ["nsc.market.detail.visible"] = showTile ? "false" : "true",
                ["nsc.market.detail.ready"] = "false",
                ["nsc.market.detail.error"] = "false",
                ["nsc.market.detail.theme"] = symbol == "lucide/shirt" ? "true" : "false",
                ["nsc.market.title"] = showTile ? heading! : ""
            };
            return program.Compile(display);
        }
    }

    private static bool MatchesProduct(NxmlIrNode node, string id, bool inDetail = false)
    {
        if (!node.IsVisible) return false;
        inDetail |= node.Key == DetailBody;
        if (inDetail && node.Command?.Value == "ui.sidecar.link.open" &&
            (node.Argument == "https://pcln.top/store/plugins/" + id ||
             node.Argument == "https://pcln.top/store/themes/" + id)) return true;
        foreach (var child in node.Children)
            if (MatchesProduct(child, id, inDetail)) return true;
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
            bool pending = _owner._productTemplates.TryGetValue(document, out var template) &&
                template.NeedsPreview(document, selected.Id);
            if (pending && _previewingProduct && _lastProduct is not null)
            {
                _lastProduct = document;
                return;
            }
            page.Reload(pending ? template!.Preview(selected.Heading, selected.Symbol) : document);
            _previewingProduct = pending;
            _lastProduct = document;
            bool valid = selected.Tile.IsAssigned && _pages.TryGetValue(selected.Owner, out var parent) && parent.Owns(selected.Tile) &&
                _shell.Renderer.ReadIntentArgument(selected.Tile) == DetailTarget + "?argument=" + selected.Id;
            tree.Walk(page.Root, node =>
            {
                if (tree.Name(node) != (pending ? PendingBody : DetailBody)) return true;
                var card = valid && selected.Caption.IsAssigned ? tree.Parent(selected.Tile) : default;
                tree.Walk(node, child =>
                {
                    if (_coordinator.TryGetExposure(child, out _)) return false;
                    if (tree.Name(child) == (pending ? PendingTitle : DetailTitle))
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
                if (_shell.Tree.Name(node) is DetailBody or PendingBody) return true;
            return false;
        }
    }
}

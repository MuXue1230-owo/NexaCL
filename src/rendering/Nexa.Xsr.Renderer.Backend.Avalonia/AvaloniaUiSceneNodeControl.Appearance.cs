namespace Nexa.Xsr.Renderer.Backend.Avalonia;

internal sealed partial class AvaloniaUiSceneNodeControl
{
    private static readonly XsrUiVisualStyleSnapshot OwnedToggleSurface = new XsrUiVisualStyle
    {
        Background = new(255, 255, 255),
        Border = new(178, 189, 204),
    }.Snapshot();
    private static readonly XsrUiVisualStyleSnapshot OwnedToggleRail = new XsrUiVisualStyle
    {
        Background = new(218, 225, 234),
    }.Snapshot();
    private static readonly XsrUiVisualStyleSnapshot OwnedCapsuleHighlight = new XsrUiVisualStyle
    {
        Background = new(255, 255, 255, 245),
    }.Snapshot();

    internal double PresentedInteractionScale => _pressScale.ScaleX;

    private static bool IsDialogSurface(in XsrUiSceneNode node) =>
        node.Role == XsrUiSemanticRole.Dialog
        || (node.OverlayMotion == XsrUiOverlayMotionKind.DialogScrim && node.OverlayAnchor == node.Rect);

    // Geometry remains fixed for hit testing; presentation feedback must not pull a wide row away.
    internal static double InteractionScale(in XsrUiSceneNode node, bool reducedMotion)
    {
        if (!node.IsEnabled || !node.IsPressed || reducedMotion || node.TextInput is not null
            || IsDialogSurface(node)) return 1;
        double extent = Math.Max(node.Rect.Width, node.Rect.Height);
        return 1 - Math.Min(1 - AvaloniaMotionTokens.PressScale, 2 / Math.Max(1, extent));
    }

    internal static XsrUiColor InteractionColor(in XsrUiSceneNode node, XsrUiVisualStyleSnapshot style)
    {
        if (!node.IsEnabled) return XsrUiColor.Transparent;
        if (style.Hover.Alpha > 0) return node.IsPressed
            ? style.Hover with { Alpha = (byte)Math.Min(255, style.Hover.Alpha + 20) }
            : style.Hover;
        // Dismissible dialogs own the full viewport. Only explicit theme paint belongs on their backdrop.
        return node.IsClickable && node.TextInput is null && !IsDialogSurface(node)
            ? node.ColorScheme.AccentText with { Alpha = node.IsPressed ? (byte)32 : (byte)16 }
            : XsrUiColor.Transparent;
    }

    private XsrUiColor ToggleFill(XsrUiVisualStyleSnapshot style)
    {
        XsrUiColor original = style.Border.Alpha > 0 ? style.Border : style.Foreground;
        if (style.IsComputed) return original;
        XsrUiColorScheme scheme = _node.ColorScheme;
        // A standard label projects to near-white in dark mode. It isn't a checked-state fill.
        if (style.Border.Alpha == 0 && (original.Alpha == 0 || original == scheme.Foreground(new(38, 49, 65))
            || original == scheme.Foreground(new(43, 51, 64)) || original == scheme.Foreground(new(52, 61, 74))))
            return scheme.AccentFill;
        var rgb = (original.Red, original.Green, original.Blue);
        if (rgb == (scheme.AccentText.Red, scheme.AccentText.Green, scheme.AccentText.Blue)
            || rgb == (scheme.AccentFill.Red, scheme.AccentFill.Green, scheme.AccentFill.Blue)
            || rgb is (11, 91, 203) or (19, 112, 243) or (28, 97, 210))
            return scheme.AccentFill with { Alpha = original.Alpha };
        // Explicit custom scene fill colors are already projected by the renderer and
        // must not be replaced merely because they are used by a toggle.
        return original;
    }
}

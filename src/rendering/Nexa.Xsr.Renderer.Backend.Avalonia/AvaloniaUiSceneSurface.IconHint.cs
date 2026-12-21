using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;

namespace Nexa.Xsr.Renderer.Backend.Avalonia;

public sealed partial class AvaloniaUiSceneSurface
{
    // Scene nodes share the surface's input route, so native PointerEntered never fires on a node.
    // Keep a single delayed hint per surface. Keyboard focus follows the same localized label.
    private DispatcherTimer? _hintTimer;
    private AvaloniaUiSceneNodeControl? _hintTarget;
    private string? _hintLabel;

    private void UpdateIconHint(AvaloniaUiSceneNodeControl? target)
    {
        if (target == _hintTarget && (target is null || target.Node.Label == _hintLabel)) return;
        _hintTimer?.Stop();
        if (_hintTarget is { } previous && ToolTip.GetIsOpen(previous))
        {
            ToolTip.SetIsOpen(previous, false);
            ToolTip.SetTip(previous, null);
        }
        _hintTarget = target;
        _hintLabel = target is null ? null : target.Node.Label;
        if (target is null) return;
        _hintTimer ??= new DispatcherTimer(TimeSpan.FromMilliseconds(450), DispatcherPriority.Background, ShowIconHint);
        _hintTimer.Start();
    }

    private void ShowIconHint(object? sender, EventArgs args)
    {
        _hintTimer?.Stop();
        if (_disposed || _hintTarget is not { } target || target.Parent != this || !target.IsEffectivelyVisible
            || !target.HasIconHint || (!target.Node.IsHovered && !target.Node.IsFocusVisible)
            || TopLevel.GetTopLevel(target) is null || _contextMenu?.IsOpen == true) return;
        ToolTip.SetPlacement(target, PlacementMode.Bottom);
        ToolTip.SetTip(target, _hintLabel);
        ToolTip.SetIsOpen(target, true);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        UpdateIconHint(null);
        base.OnDetachedFromVisualTree(e);
    }
}

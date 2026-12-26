using Avalonia;
using Avalonia.Controls;

namespace Nexa.Xsr.Renderer.Backend.Avalonia;

/// <summary>Normal client dimensions in DIPs, independent of monitor scale and native shadow insets.</summary>
public readonly record struct AvaloniaUiWindowPlacement(double Width, double Height, bool Maximized)
{
    public bool IsValid => Width is >= 1 and <= 32768 && Height is >= 1 and <= 32768;
}

public sealed partial class AvaloniaUiShellWindow
{
    private Size _normalClientSize;

    internal void RestorePlacement(AvaloniaUiWindowPlacement placement)
    {
        if (!placement.IsValid || _hasOpened) return;
        var display = Screens.Primary;
        Size available = display is { Scaling: > 0, WorkingArea.Width: > 0, WorkingArea.Height: > 0 }
            ? display.WorkingArea.Size.ToSize(display.Scaling)
            : new Size(1920, 1080);
        double frame = _restoredFrameInset * 2;
        Width = Math.Clamp(placement.Width + frame, MinWidth, Math.Max(MinWidth, available.Width));
        Height = Math.Clamp(placement.Height + frame, MinHeight, Math.Max(MinHeight, available.Height));
        _normalClientSize = new Size(Width - frame, Height - frame);
        if (placement.Maximized && CanResize) WindowState = WindowState.Maximized;
    }

    internal AvaloniaUiWindowPlacement? CapturePlacement()
    {
        if (!_hasOpened) return null;
        var state = _immersiveOrigin?.State ?? WindowState;
        if (state == WindowState.Minimized) state = _lastNonMinimizedState;
        var normal = new AvaloniaUiWindowPlacement(_normalClientSize.Width, _normalClientSize.Height, state == WindowState.Maximized);
        return normal.IsValid ? normal : null;
    }
}

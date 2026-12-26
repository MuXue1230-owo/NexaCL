using Avalonia;
using Avalonia.Media.Imaging;

namespace Nexa.Xsr.Renderer.Backend.Avalonia;

public sealed partial class AvaloniaUiShellWindow
{
    /// <summary>Warms the actual scene controls, fonts, geometry and decoded rasters while hidden.</summary>
    internal void PrepareStartupScene()
    {
        if (IsVisible) throw new InvalidOperationException("Startup preparation requires a hidden shell.");
        double width = Math.Max(1, Width - _restoredFrameInset * 2);
        double height = Math.Max(1, Height - _restoredFrameInset * 2);
        var viewport = new Size(width, height);
        _root.Measure(new Size(Width, Height));
        _root.Arrange(new Rect(0, 0, Width, Height));
        _surface.Measure(viewport);
        _surface.Arrange(new Rect(viewport));
        _surface.CommitScene();
        // Rendering real controls populates their retained FormattedText and raster caches.
        // The frame is never presented. Keep the same logical viewport, including
        // its edges, without allocating a full 4K or 8K texture after a resize.
        double scale = Math.Min(1, Math.Min(960 / width, 600 / height));
        using var frame = new RenderTargetBitmap(new PixelSize((int)Math.Ceiling(width * scale), (int)Math.Ceiling(height * scale)),
            new Vector(96 * scale, 96 * scale));
        frame.Render(_surface);
    }

    internal void DiscardStartup()
    {
        _explicitCloseRequested = true;
        _closeAnimationStarted = true;
        CancelTrayVisibility();
        CloseGuard = null;
        HideToTrayRequested = null;
        Close();
    }
}

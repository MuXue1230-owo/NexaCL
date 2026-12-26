using Avalonia;
using Avalonia.Media;
using Nexa.Xsr.Renderer;

namespace Nexa.Xsr.Renderer.Backend.Avalonia;

/// <summary>A presentation-only connection. The new scene always owns focus and input.</summary>
internal sealed class ConnectedVisual
{
    private readonly MatrixTransform _startMatrix = new();
    private readonly MatrixTransform _endMatrix = new();
    private readonly Rect _start, _end;
    private readonly Matrix? _projected;
    private readonly double _fontRatio;
    private bool? _cardReturning;
    private double _turnAt, _turnOpacity;
    internal AvaloniaUiSceneNodeControl Start { get; }
    internal AvaloniaUiSceneNodeControl? End { get; }
    internal XsrUiEntityId Origin => Start.Node.Entity;
    internal XsrUiEntityId Destination { get; private set; }
    internal bool IsCard => End is null;
    internal long Generation => Start.Node.ThemeActivationGeneration;

    private ConnectedVisual(in XsrUiSceneNode start, in XsrUiSceneNode end, bool card, Matrix? projected)
    {
        _start = Bounds(start);
        _end = Bounds(end);
        _projected = projected;
        Destination = end.Entity;
        _fontRatio = start.Text is not null && start.VisualStyle.FontSize > 0 && end.VisualStyle.FontSize > 0
            ? Math.Clamp(end.VisualStyle.FontSize / start.VisualStyle.FontSize, .5, 2) : 0;
        Start = Copy(start, _startMatrix);
        if (card) Start.ZIndex = 1;
        if (!card) End = Copy(end, _endMatrix);
    }

    internal static ConnectedVisual? Create(in XsrUiSceneNode small, in XsrUiSceneNode large)
    {
        if (!Admitted(small) || !Admitted(large) || small.ThemeActivationGeneration != large.ThemeActivationGeneration)
            return null;
        bool card = small.Text is null && small.ImageSource is null && small.RasterImage is null;
        if (card)
        {
            if (large.Text is not null || large.ImageSource is not null || large.RasterImage is not null ||
                !small.VisualStyle.IsDefined) return null;
        }
        else if (small.Text is not null)
        {
            if (small.Text.Length is 0 or > 512 || small.Text != large.Text) return null;
        }
        else if (large.RasterImage is { FitToBounds: false, Layers.Count: > 2 } model)
        {
            if (!TryProject(small, large, model, out var map)) return null;
            return new(small, large, false, map);
        }
        else if (!SameImage(small, large)) return null;
        return new(small, large, card, null);
    }

    private static bool SameImage(in XsrUiSceneNode a, in XsrUiSceneNode b) =>
        a.RasterImage is { } raster ? raster.Image.Key == b.RasterImage?.Image.Key :
        b.RasterImage is null && a.ImageSource == b.ImageSource;

    internal bool CrossesLabel(in XsrUiSceneNode label) =>
        Start.Node.Text is not null && _start.Union(_end).Intersects(Bounds(label));

    private static bool Admitted(in XsrUiSceneNode n) =>
        n.TextInput is null && !n.IsFocusable && !n.IsClickable && n.Transform is null &&
        n.OverlayMotion == XsrUiOverlayMotionKind.None && n.Rect is { Width: > 0, Height: > 0 } &&
        double.IsFinite(n.Rect.X + n.Rect.Y + n.Rect.Width + n.Rect.Height) &&
        (n.ClipRect is not { } clip || clip.Contains(new(n.Rect.X + n.Rect.Width / 2, n.Rect.Y + n.Rect.Height / 2)));

    private static Rect Bounds(in XsrUiSceneNode n) => new(n.Rect.X - n.TransitionPresentedOffsetX,
        n.Rect.Y - n.TransitionPresentedOffsetY, n.Rect.Width, n.Rect.Height);

    private static AvaloniaUiSceneNodeControl Copy(in XsrUiSceneNode source, MatrixTransform transform)
    {
        var result = new AvaloniaUiSceneNodeControl(_ => { }, _ => { }, () => true)
        {
            RenderTransformOrigin = RelativePoint.TopLeft,
            RenderTransform = transform,
            IsHitTestVisible = false,
            // A card and its title can arrive in either order on Pop.
            ZIndex = 2,
        };
        result.Apply(source with
        {
            IsAccessible = false,
            IsClickable = false,
            IsEnabled = true,
            IsFocused = false,
            IsFocusVisible = false,
            IsPressed = false,
            IsHovered = false,
            IsFocusable = false,
            IsSelected = false,
            ClipRect = null,
            ClipGeometry = null,
            TransitionKey = null,
            PresentationOpacity = 1,
            Shadow = null,
            ContextMenu = null,
            TextInput = null,
        });
        return result;
    }

    // A pending resource heading may be replaced by the final response while moving.
    // Only the same linked content at the same position can continue the track.
    internal bool Accept(in XsrUiSceneNode node, bool returning)
    {
        var expected = returning ? _start : _end;
        var presented = Bounds(node);
        if (node.ThemeActivationGeneration != Generation || !Admitted(node) ||
            Math.Abs(expected.X - presented.X) > 1 || Math.Abs(expected.Y - presented.Y) > 1 ||
            Math.Abs(expected.Width - presented.Width) > 1 || Math.Abs(expected.Height - presented.Height) > 1)
            return false;
        var copy = returning ? Start : End;
        if (copy is not null && (copy.Node.Text != node.Text || !SameImage(copy.Node, node))) return false;
        if (!returning && _projected is { } face && (node.RasterImage is not { } model ||
            !TryProject(Start.Node, node, model, out var currentFace) || face != currentFace)) return false;
        if (!returning) Destination = node.Entity;
        return true;
    }

    internal void Arrange()
    {
        Start.Arrange(_start);
        End?.Arrange(_end);
    }

    private static double Mix(double a, double b, double t) => a + (b - a) * t;
    internal static double Smooth(double t)
    {
        t = Math.Clamp(t, 0, 1);
        return t * t * (3 - 2 * t);
    }
    private static Matrix Interpolate(Matrix a, Matrix b, double t) => new(
        Mix(a.M11, b.M11, t), Mix(a.M12, b.M12, t), Mix(a.M21, b.M21, t),
        Mix(a.M22, b.M22, t), Mix(a.M31, b.M31, t), Mix(a.M32, b.M32, t));

    internal void Present(double t, bool returning)
    {
        double width = _end.Width / _start.Width, height = _end.Height / _start.Height;
        double sx = _fontRatio > 0 ? _fontRatio : width;
        double sy = _fontRatio > 0 ? _fontRatio : height;
        var map = _projected ?? new Matrix(sx, 0, 0, sy, _end.X - _start.X,
            _end.Center.Y - _start.Y - _start.Height * sy / 2);
        var placement = Interpolate(Matrix.Identity, map, t);
        _startMatrix.Matrix = placement;
        if (End is null)
        {
            // Keep the list controls behind the moving heading on the way back.
            // Finish revealing the live card only once its text is in place.
            if (_cardReturning is { } before && before != returning)
            {
                _turnAt = t;
                _turnOpacity = Start.Opacity;
            }
            _cardReturning = returning;
            double opacity = returning ? Smooth(t / .24) : 1 - Smooth((t - .73) / .27);
            Start.Opacity = _turnAt is > 0 and < 1
                ? Mix(_turnOpacity, opacity, Smooth(Math.Abs(t - _turnAt) / .12))
                : opacity;
            return;
        }
        // Both recipes travel on the very same plane. At either endpoint one
        // recipe is exactly the live scene, so the final handoff is pixel-stable.
        var shift = Matrix.CreateTranslation(_end.X - _start.X, _end.Y - _start.Y);
        _endMatrix.Matrix = shift * map.Invert() * placement * Matrix.CreateTranslation(_start.X - _end.X, _start.Y - _end.Y);
        // Keep the face legible until the model's feet have cleared the
        // account caption. Both the avatar and the live model share the UV map.
        if (_projected is not null)
        {
            End.Opacity = Smooth((t - .71) / .23);
            Start.Opacity = 1 - Smooth((t - .80) / .18);
        }
        else
        {
            End.Opacity = Smooth((t - .40) / .20);
            Start.Opacity = 1 - Smooth((t - .50) / .20);
        }
    }

    // The basis comes from the actual visible UV face, including orbit, padding
    // and aspect-fit. An edge-on or hidden face takes the normal page entry.
    internal static bool TryProject(in XsrUiSceneNode small, in XsrUiSceneNode large, XsrUiRasterImage model, out Matrix map)
    {
        map = Matrix.Identity;
        XsrUiImageLayer crop;
        if (small.RasterImage is { Layers.Count: > 0 } head)
        {
            if (head.Image.Key != model.Image.Key) return false;
            crop = head.Layers[0];
        }
        else if (!AvaloniaUiAvatars.TryGetFace(small.ImageSource, model.Image.Width, out crop)) return false;
        Rect start = Bounds(small), end = Bounds(large);
        double side = Math.Min(start.Width, start.Height);
        var dest = crop.Destination;
        var face = new Rect((start.Width - side) / 2 + side * dest.X, (start.Height - side) / 2 + side * dest.Y,
            side * dest.Width, side * dest.Height);
        if (face.Width <= 0 || face.Height <= 0 || model.AspectRatio is not (> 0 and < 100)) return false;
        double h = Math.Min(end.Width / model.AspectRatio, end.Height), w = h * model.AspectRatio;
        foreach (var layer in model.Layers)
        {
            if (layer.SourceImage is not null || layer.Source != crop.Source || layer.Transform is not { } p) continue;
            double a = p.M11 * w / face.Width, b = p.M12 * h / face.Width;
            double c = p.M21 * w / face.Height, d = p.M22 * h / face.Height;
            double x = end.Center.X - start.X + (p.OffsetX - .5) * w;
            double y = end.Center.Y - start.Y + (p.OffsetY - .5) * h;
            if (!double.IsFinite(a + b + c + d + x + y) || a * d - b * c < .08 || a <= 0 || d <= 0) return false;
            map = new(a, b, c, d, x - a * face.X - c * face.Y, y - b * face.X - d * face.Y);
            return true;
        }
        return false;
    }
}

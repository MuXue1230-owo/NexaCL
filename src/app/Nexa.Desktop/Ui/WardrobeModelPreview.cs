using Nexa.Core.Media;
using Nexa.Xsr.Renderer;

namespace Nexa.Desktop.Ui;

/// <summary>One camera per image. Dragging repaints the model without rebuilding the surrounding page.</summary>
internal sealed class WardrobeModelPreview
{
    private readonly XsrUiShell _shell;
    private readonly XsrUiEntityId _image;
    private readonly XsrUiOrbit _orbit = new();
    private readonly bool _spotlight;
    private WardrobePlayerView _view;
    private PngImage? _skin, _cape;
    private bool _slim, _capeOnly, _presented;
    private long _revision;

    public WardrobeModelPreview(XsrUiShell shell, XsrUiEntityId image, bool spotlight = false)
    {
        _shell = shell;
        _image = image;
        _spotlight = spotlight;
        shell.Tree.SetComponent(image, _orbit);
    }

    public void Show(PngImage? skin, PngImage? cape, bool slim, WardrobePlayerView view, bool capeOnly = false)
    {
        if (_presented && _skin == skin && _cape == cape && _slim == slim && _view == view && _capeOnly == capeOnly) return;
        if (!_presented || _view != view || _capeOnly != capeOnly) _orbit.Reset();
        _skin = capeOnly ? null : skin;
        _cape = cape;
        _slim = slim;
        _view = view;
        _capeOnly = capeOnly;
        _presented = true;
        Repaint();
    }

    public void Clear()
    {
        if (!_presented) return;
        _presented = false;
        _skin = _cape = null;
        _shell.Tree.GetComponent<XsrUiImage>(_image)!.Raster = null;
        _shell.Tree.MarkDirty(_image, XsrUiDirtyKinds.Paint);
    }

    public void UpdateCamera()
    {
        if (_presented && _orbit.Revision != _revision) Repaint();
    }

    private void Repaint()
    {
        _shell.Tree.GetComponent<XsrUiImage>(_image)!.Raster = _capeOnly
            ? WardrobePlayerPresentation.Cape(_cape, _view, _orbit)
            : WardrobePlayerPresentation.Player(_skin, _cape, _slim, _view, _orbit, _spotlight);
        _revision = _orbit.Revision;
        _shell.Tree.MarkDirty(_image, XsrUiDirtyKinds.Paint);
    }
}

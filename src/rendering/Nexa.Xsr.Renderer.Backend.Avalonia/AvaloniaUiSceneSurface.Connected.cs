using Avalonia;
using Nexa.Xsr.Renderer;

namespace Nexa.Xsr.Renderer.Backend.Avalonia;

public sealed partial class AvaloniaUiSceneSurface
{
    private const string ConnectionTrack = "connected-navigation";
    private readonly List<ConnectedVisual> _connections = [];
    private readonly List<XsrUiEntityId> _revealedWithHeading = [];
    private XsrUiEntityId _originPage, _destinationPage;
    private Size _connectedViewport;
    private bool _returning;
    private double _connectionProgress;

    internal IReadOnlyList<ConnectedVisual> Connections => _connections;
    internal double ConnectionProgress => _connectionProgress;

    // Pair incoming hints with the last presented scene before its controls are
    // retired. A refresh or a row recycled inside the same page is not a push.
    private bool PrepareConnections(ReadOnlySpan<XsrUiSceneNode> nodes)
    {
        var page = _shell.CurrentPage;
        bool changed = page != _lastPageRoot;
        if (!changed && _connections.Count == 0) return false;
        if (!_lastPageRoot.IsAssigned || !page.IsAssigned || !_rasterPresentationEnabled ||
            PresentationReducedMotion() || (_connections.Count > 0 && _connectedViewport != Bounds.Size))
        {
            ResetConnections();
            return false;
        }
        foreach (ref readonly var node in nodes)
            if (node.OverlayMotion != XsrUiOverlayMotionKind.None)
            {
                ResetConnections();
                return false;
            }
        if (!changed) return false;
        if (_connections.Count > 0 && page == (_returning ? _destinationPage : _originPage))
        {
            _returning = !_returning;
            return true;
        }
        ResetConnections();
        foreach (ref readonly var node in nodes)
            if (XsrUiTransition.TryGetConnection(node.TransitionKey, out var id) &&
                !_sceneIndexes.ContainsKey(id) && _controls.TryGetValue(id, out var old))
                AddConnection(old.Node, node);
        _returning = _connections.Count == 0;
        if (_returning)
            foreach (var old in _controls.Values)
                if (XsrUiTransition.TryGetConnection(old.Node.TransitionKey, out var id) &&
                    !_sceneIndexes.ContainsKey(old.Node.Entity) && _sceneIndexes.TryGetValue(id, out int index))
                    AddConnection(nodes[index], old.Node);

        if (!_connections.Exists(static link => !link.IsCard))
        {
            ResetConnections();
            return false;
        }
        _originPage = _returning ? page : _lastPageRoot;
        _destinationPage = _returning ? _lastPageRoot : page;
        _connectedViewport = Bounds.Size;
        _connectionProgress = _returning ? 1 : 0;
        return true;
    }

    private void AddConnection(in XsrUiSceneNode small, in XsrUiSceneNode large)
    {
        if (_connections.Count >= 4 || _revokedThemeGenerations.Contains(small.ThemeActivationGeneration)) return;
        foreach (var existing in _connections)
            if (existing.Origin == small.Entity || existing.Destination == large.Entity) return;
        if (ConnectedVisual.Create(small, large) is { } link) _connections.Add(link);
    }

    private void CommitConnections(ReadOnlySpan<XsrUiSceneNode> nodes, bool play)
    {
        if (_connections.Count == 0) return;
        foreach (var link in _connections)
        {
            var target = _returning ? link.Origin : link.Destination;
            if (!_sceneIndexes.TryGetValue(target, out int index))
            {
                index = -1;
                if (!_returning)
                    for (int i = 0; i < nodes.Length; i++)
                        if (XsrUiTransition.TryGetConnection(nodes[i].TransitionKey, out var source) && source == link.Origin)
                        { index = i; break; }
            }
            if (index < 0 || !link.Accept(nodes[index], _returning) ||
                (!_returning && (!XsrUiTransition.TryGetConnection(nodes[index].TransitionKey, out var origin) || origin != link.Origin)))
            {
                ResetConnections();
                return;
            }
            if (!link.IsCard) _controls[nodes[index].Entity].Opacity = 0;
        }
        CollectHeadingLabels(nodes);
        if (!play) { RevealHeadingLabels(_connectionProgress); return; }
        foreach (var link in _connections)
        {
            AttachDecoration(link.Start);
            if (link.End is { } end) AttachDecoration(end);
        }
        PresentConnections(_connectionProgress);
        double targetValue = _returning ? 0 : 1;
        double duration = AvaloniaMotionTokens.ConnectedNavigationMilliseconds * Math.Abs(targetValue - _connectionProgress);
        AvaloniaUiMotion.Animate(this, ConnectionTrack, () => _connectionProgress,
            PresentConnections, targetValue, duration, static t => 1 - (1 - t) * (1 - t),
            completed: ResetConnections, reducedMotion: PresentationReducedMotion);
    }

    private void AttachDecoration(AvaloniaUiSceneNodeControl visual)
    {
        if (visual.Parent is not null) return;
        visual.SetThemeResources(ResourcesFor(visual.Node.ThemeActivationGeneration));
        Children.Add(visual);
    }

    // Only static captions in the heading's path wait for it. The page and
    // its controls are live, including on a slow metadata response.
    private void CollectHeadingLabels(ReadOnlySpan<XsrUiSceneNode> nodes)
    {
        _revealedWithHeading.Clear();
        if (_returning) return;
        foreach (ref readonly var node in nodes)
        {
            if (string.IsNullOrEmpty(node.Text) || node.TextInput is not null || node.IsClickable ||
                node.IsFocusable || XsrUiTransition.TryGetConnection(node.TransitionKey, out _)) continue;
            foreach (var link in _connections)
                if (link.CrossesLabel(node))
                {
                    _revealedWithHeading.Add(node.Entity);
                    break;
                }
        }
    }

    private void RevealHeadingLabels(double progress)
    {
        double reveal = ConnectedVisual.Smooth((progress - .88) / .12);
        foreach (var id in _revealedWithHeading) RestoreDecoration(id, reveal);
    }

    private void PresentConnections(double progress)
    {
        _connectionProgress = progress;
        RevealHeadingLabels(progress);
        foreach (var link in _connections) link.Present(progress, _returning);
    }

    private void ResetConnections()
    {
        if (_connections.Count == 0) return;
        AvaloniaUiMotion.Cancel(this, ConnectionTrack);
        RevealHeadingLabels(1);
        _revealedWithHeading.Clear();
        foreach (var link in _connections)
        {
            if (!link.IsCard)
            {
                RestoreDecoration(link.Origin);
                RestoreDecoration(link.Destination);
            }
            Children.Remove(link.Start);
            link.Start.ReleasePresentation();
            if (link.End is not { } end) continue;
            Children.Remove(end);
            end.ReleasePresentation();
        }
        _connections.Clear();
    }

    private void RestoreDecoration(XsrUiEntityId id, double fraction = 1)
    {
        if (!_controls.TryGetValue(id, out var control)) return;
        ref readonly var node = ref control.Node;
        control.Opacity = fraction * node.PresentationOpacity * (node.VisualStyle.IsDefined ? node.VisualStyle.Opacity : 1);
    }
}

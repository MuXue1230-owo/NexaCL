using System.Globalization;
using Nexa.Xsr;

namespace Nexa.Xsr.Renderer.Nxml;

/// <summary>Host-local state for an admitted asynchronous scroll observation.</summary>
public sealed class NxmlScrollObservation(XsrSemanticId command, bool edgesOnly = false)
{
    public XsrSemanticId Command { get; } = command;
    private string? _last;
    private int _pending;
    public bool TryBegin(double offset, double viewport, double content, out string argument)
    {
        argument = "";
        if (!double.IsFinite(offset) || !double.IsFinite(viewport) || !double.IsFinite(content)
            || offset < 0 || viewport <= 0 || content < 0) return false;
        argument = string.Create(CultureInfo.InvariantCulture, $"{offset:0.##}|{viewport:0.##}|{content:0.##}");
        // A timeline needs one transition on leaving/entering each edge. Other continuous
        // scroll consumers (e.g. a virtualized catalogue) still receive the exact offset.
        string change = !edgesOnly ? argument : offset + viewport >= content - .5 ? "end" : offset <= .5 ? "start" : "middle";
        if (_last == change) return false;
        // Keep one in-flight command and request a fresh observation if geometry
        // changed during it. Never replay coordinates from a previous document.
        if (Interlocked.CompareExchange(ref _pending, 2, 1) != 0 ||
            Interlocked.CompareExchange(ref _pending, 1, 0) != 0) return false;
        _last = change; return true;
    }
    public bool Complete() => Interlocked.Exchange(ref _pending, 0) == 2;
}

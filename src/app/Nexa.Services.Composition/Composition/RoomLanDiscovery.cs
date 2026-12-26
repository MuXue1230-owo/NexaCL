using Nexa.Services.Minecraft.Management;
using Nexa.Xsr;

namespace Nexa.Services.Composition;

/// <summary>One gate per launcher. Retire active multicast reads and discard late results during quick play.</summary>
internal sealed class RoomLanDiscovery(Func<LanGameDiscoveryQuery, CancellationToken, ValueTask<XsrResult<LanGameDiscoverySnapshot>>> listen)
{
    private readonly object _gate = new();
    private readonly HashSet<CancellationTokenSource> _pending = [];
    private bool _paused;

    internal void Pause(bool paused)
    {
        CancellationTokenSource[] retire;
        lock (_gate)
        {
            _paused = paused;
            if (!paused) return;
            retire = _pending.ToArray();
        }
        foreach (var stop in retire)
            try { stop.Cancel(); } catch (ObjectDisposedException) { }
    }

    internal async ValueTask<XsrResult<LanGameDiscoverySnapshot>> DiscoverAsync(LanGameDiscoveryQuery query, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        lock (_gate)
        {
            if (_paused) return Empty();
            _pending.Add(stop);
        }
        try
        {
            var result = await listen(query, stop.Token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            lock (_gate) return _paused || stop.IsCancellationRequested ? Empty() : result;
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested && stop.IsCancellationRequested) { return Empty(); }
        finally { lock (_gate) _pending.Remove(stop); }
    }

    private static XsrResult<LanGameDiscoverySnapshot> Empty() => XsrResult.Success(new LanGameDiscoverySnapshot([]));
}

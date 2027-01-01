using Nexa.Sidecar.Host;
using Nexa.Sidecar.Transport;
using Nexa.Xsr.Runtime;

namespace Nexa.Mcp.Sidecar;

/// <summary>Discover each optional business family on first use. Older Hosts may only implement the base catalog.</summary>
internal sealed class LauncherClient(SidecarHostRequestClient requests) : IDisposable
{
    internal sealed record Routes(XsrCommandRouter Commands, XsrQueryRouter Queries);

    internal SidecarBusinessClient Business { get; } = new(requests, DispatchObserver.Instance);
    private readonly SemaphoreSlim _gate = new(1);
    private readonly Dictionary<uint, Routes> _discovered = [];

    internal async ValueTask<Routes?> ResolveAsync(uint id, CancellationToken ct)
    {
        if (id < 512) return new(Business.Commands, Business.Queries);
        uint catalog = id switch { < 2048 => 511, < 2304 => 2047, _ => 2303 };
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_discovered.TryGetValue(catalog, out var cached)) return cached;
            Routes routes;
            if (catalog == 511)
            {
                var client = new SidecarEffectsClient(requests, DispatchObserver.Instance);
                if (!(await client.DiscoverAsync(ct).ConfigureAwait(false)).IsSuccess) return null;
                routes = new(client.Commands, client.Queries);
            }
            else if (catalog == 2047)
            {
                var client = new SidecarThemeOptionsClient(requests, DispatchObserver.Instance);
                if (!(await client.DiscoverAsync(ct).ConfigureAwait(false)).IsSuccess) return null;
                routes = new(client.Commands, client.Queries);
            }
            else
            {
                var client = new SidecarThemeActivationClient(requests, DispatchObserver.Instance);
                if (!(await client.DiscoverAsync(ct).ConfigureAwait(false)).IsSuccess) return null;
                routes = new(client.Commands, client.Queries);
            }
            _discovered.Add(catalog, routes);
            return routes;
        }
        finally { _gate.Release(); }
    }

    public void Dispose() => _gate.Dispose();
}

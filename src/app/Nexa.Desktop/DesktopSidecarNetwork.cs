using Nexa.Services.Composition;
using Nexa.Services.Foundation;
using Nexa.Services.Minecraft.Launch;
using Nexa.Services.Minecraft.Process;
using Nexa.Sidecar.Protocol;
using Nexa.Xsr;
using Nexa.Xsr.Runtime;
using Nexa.Xsr.State;

namespace Nexa.Desktop;

/// <summary>Explicit identity/profile grants; no account or progression rules live here.</summary>
internal sealed class DesktopSidecarNetwork : IAsyncDisposable
{
    private readonly Lazy<CloudflareApiClient?> _identity;
    private readonly SidecarAuthenticatedNetworkPump _pump;
    private readonly DesktopLaunchActivity _activity;
    internal DesktopSidecarNetwork(SidecarSupervisor supervisor, FoundationHost host)
    {
        _identity = new(() => CloudflareApiClient.TryCreate(
            () => typeof(Program).Assembly.GetManifestResourceStream("Nexa.Desktop.Assets.api-client.pfx"), host.NetworkHttp));
        _activity = new(host.StateStore);
        _pump = new(supervisor, "Nexa.Cloud.Market.Sidecar", "nexa-account-activity",
            new Uri("https://pcln.top/api/v1/launcher/activity-events"), () => _identity.Value?.Client, _activity.Sample);
    }
    public async ValueTask DisposeAsync()
    {
        _activity.Dispose();
        await _pump.DisposeAsync().ConfigureAwait(false);
        if (_identity.IsValueCreated)
        {
#if NEXA_NATIVE_SERVICES
            if (_identity.Value is { } identity) await identity.DisposeAsync().ConfigureAwait(false);
#else
            _identity.Value?.Dispose();
#endif
        }
    }
}

/// <summary>Observe successful launches even while the Sidecar is suspended or awaiting a network receipt.</summary>
internal sealed class DesktopLaunchActivity : IDisposable
{
    private readonly XsrStateStore _store;
    private readonly XsrStateId _launch, _processes;
    private readonly HashSet<Guid> _active = [];
    private uint _starts;

    internal DesktopLaunchActivity(XsrStateStore store)
    {
        _store = store;
        _launch = store.Resolve(MinecraftLaunchProgressState.SnapshotKey);
        _processes = store.Resolve(MinecraftProcessStateComposition.SessionsKey);
        store.Changed += OnChanged;
        Observe();
    }

    private void OnChanged(XsrStateChange change)
    {
        if (change.Id == _launch || change.Id == _processes) Observe();
    }

    private void Observe()
    {
        lock (_active)
        {
            var processes = _store.ReadCollection<MinecraftProcessSnapshot>(_processes);
            if (processes.Availability != XsrStateAvailability.Available) return;
            bool Running(Guid id)
            {
                foreach (var process in processes.Items)
                    if (process.SessionId == id)
                        return process.ProcessId > 0 && process.State == MinecraftProcessState.Running;
                return false;
            }
            void Confirm(Guid? id)
            {
                if (id is { } session && session != Guid.Empty && !_active.Contains(session)
                    && Running(session) && _active.Add(session)) _starts++;
            }
            // Progress can focus another attempt while an earlier game is still running.
            if (_active.Count > 0) _active.RemoveWhere(id => !Running(id));
            if (_store.ReadAppliedValue(_launch) is not MinecraftLaunchProgressSnapshot launch) return;
            if (launch.IsLaunched) Confirm(launch.SessionId);
            foreach (var attempt in launch.Attempts)
                if (attempt.IsLaunched) Confirm(attempt.SessionId);
        }
    }

    internal byte[] Sample()
    {
        using var payload = new SidecarPayloadWriter();
        lock (_active)
        {
            payload.WriteUInt32(1, (uint)_active.Count);
            payload.WriteUInt32(2, _starts);
        }
        payload.WriteUInt32(3, 1); // Successful launch reports supersede the separately polled process list.
        return payload.ToArray();
    }

    public void Dispose() => _store.Changed -= OnChanged;
}

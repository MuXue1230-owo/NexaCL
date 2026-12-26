using Nexa.Services.Minecraft;
using Nexa.Services.Minecraft.Management;
using Nexa.Sidecar.Host.Wire;
using Nexa.Sidecar.Protocol;
using Nexa.Xsr;
using Nexa.Xsr.Runtime;
using Nexa.Xsr.State;

namespace Nexa.Services.Composition.Sidecars;

/// <summary>Only one signed Market activation can own a temporary server and suspend discovery.</summary>
public sealed class SidecarRoomServers : IAsyncDisposable
{
    public const uint Change = 5121;
    private const uint Codec = SidecarWireCodecs.GeneratedDto;
    private const string Market = "Nexa.Cloud.Market.Sidecar";
    private readonly SemaphoreSlim _gate = new(1);
    private readonly Func<SidecarHostCaller, CancellationToken?> _activation;
    private readonly Func<string?> _selected;
    private readonly Action<string> _warning;
    private sealed record Binding(Action<bool> Pause, Func<InstanceRoomServerCommand, CancellationToken, Task<XsrResult>> Dispatch);
    private Binding? _binding;
    private SidecarHostCaller? _owner;
    private CancellationToken _lifetime;
    private CancellationTokenRegistration _registration;
    private long _highWater, _lease;
    private InstanceRoomServerCommand? _entry;
    private volatile bool _disposed;
    public SidecarHostRequestRoute Route { get; }

    public SidecarRoomServers(Func<SidecarHostCaller, SidecarHostSession?> resolve, XsrStateStore store, Action<string> warning)
        : this(caller =>
        {
            var session = resolve(caller);
            if (session is null || session.SessionId != caller.SessionId || session.PluginName != caller.PackageName) return null;
            try { return session.CaptureActivationLifetime(); }
            catch (InvalidOperationException) { return null; }
        }, () => store.ReadAppliedValue(store.Resolve(MinecraftLibraryContract.StateKey)) is MinecraftLibrarySnapshot
            { IsLoading: false, IsProvisional: false, Error: null, SelectedInstance: { } selected } ? selected.DirectoryPath : null, warning)
    { }

    internal SidecarRoomServers(Func<SidecarHostCaller, CancellationToken?> activation, Func<string?> selected, Action<string> warning)
    {
        _activation = activation;
        _selected = selected;
        _warning = warning;
        Route = new(Change, false, Codec, Codec, TimeSpan.FromSeconds(20), caller => Active(caller) is not null, InvokeAsync);
    }

    public void Bind(FoundationRuntime runtime)
    {
        if (runtime.RoomLan is not { } lan || !runtime.Commands.TryResolve(InstanceServerListContract.Room, out var route))
            throw new InvalidOperationException("Temporary room servers require Minecraft.Management.");
        Bind(lan.Pause, (command, token) => runtime.Commands.Dispatch(route, command, cancellationToken: token).Completion);
    }

    internal void Bind(Action<bool> pause, Func<InstanceRoomServerCommand, CancellationToken, Task<XsrResult>> dispatch)
    {
        if (Interlocked.CompareExchange(ref _binding, new(pause, dispatch), null) is not null)
            throw new InvalidOperationException("Temporary room service already bound.");
    }

    private CancellationToken? Active(SidecarHostCaller caller) =>
        !_disposed && caller.PackageName == Market && caller.SessionId != Guid.Empty &&
        _activation(caller) is { IsCancellationRequested: false, CanBeCanceled: true } token ? token : null;

    private async ValueTask<XsrResult<SidecarBinaryValue>> InvokeAsync(SidecarHostCaller caller, SidecarBinaryValue input, CancellationToken token)
    {
        if (Active(caller) is not { } lifetime || Volatile.Read(ref _binding) is not { } binding || input.CodecId != Codec || input.Length != 16)
            return Reject();
        using var reader = new ServiceWireReader(input.ToArray());
        if (reader.UInt32() != 1) return Reject();
        long id = reader.Int64();
        int port = reader.Int32();
        reader.End();
        if (id <= 0 || port is < -1 or (> 0 and < 1024) or > 65535) return Reject();
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (Active(caller) != lifetime) return Reject();
            if (_owner != caller || _lifetime != lifetime)
            {
                if (!await RetireAsync().ConfigureAwait(false)) return Reject();
                _owner = caller; _lifetime = lifetime; _highWater = 0;
            }
            if (port < 0)
            {
                // Fence delayed starts even when the begin response was lost.
                _highWater = Math.Max(_highWater, id);
                if ((id == _lease || _lease == 0) && !await RetireAsync().ConfigureAwait(false)) return Reject();
            }
            else if (port == 0)
            {
                if (id <= _highWater || _lease != 0 || !await RemoveEntryAsync().ConfigureAwait(false)) return Reject();
                _lease = _highWater = id;
                binding.Pause(true);
                _registration = lifetime.Register(() => _ = OnRetiredAsync(caller, id, lifetime));
            }
            else
            {
                if (id != _lease || _entry is not null || _selected() is not { Length: > 0 } instance ||
                    !Path.IsPathFullyQualified(instance)) return Reject();
                // Store compensation before dispatch. A cancelled IPC reply cannot orphan a late write.
                _entry = new(instance, Guid.NewGuid(), port, false);
                using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(8));
                var result = await binding.Dispatch(_entry, budget.Token).ConfigureAwait(false);
                if (!result.IsSuccess || Active(caller) != lifetime || _selected() != instance || token.IsCancellationRequested)
                {
                    await RemoveEntryAsync().ConfigureAwait(false);
                    return Reject();
                }
            }
            if (Active(caller) != lifetime || token.IsCancellationRequested)
            {
                if (_lease == id) await RetireAsync().ConfigureAwait(false);
                return Reject();
            }
            using var writer = new ServiceWireWriter();
            writer.UInt32(1);
            return XsrResult.Success(new SidecarBinaryValue(Codec, writer.Finish()));
        }
        catch (Exception error) when (error is OperationCanceledException or IOException or InvalidOperationException or TimeoutException)
        {
            if (_lease == id) await RetireAsync().ConfigureAwait(false);
            return Reject();
        }
        finally { _gate.Release(); }
    }

    private async Task OnRetiredAsync(SidecarHostCaller owner, long id, CancellationToken lifetime)
    {
        await _gate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        try { if (_owner == owner && _lifetime == lifetime && id == _lease) await RetireAsync().ConfigureAwait(false); }
        finally { _gate.Release(); }
    }

    private async Task<bool> RemoveEntryAsync()
    {
        if (_entry is not { } entry) return true;
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        try
        {
            var outcome = await _binding!.Dispatch(entry with { Remove = true }, budget.Token).ConfigureAwait(false);
            if (outcome.IsSuccess) { _entry = null; return true; }
        }
        catch (Exception error) when (error is IOException or InvalidOperationException or TimeoutException or OperationCanceledException) { }
        _warning("无法自动清理临时联机条目，请在下次加入时重试。");
        return false;
    }

    private async Task<bool> RetireAsync()
    {
        if (_lease != 0)
        {
            _lease = 0;
            _registration.Unregister();
            _binding!.Pause(false);
        }
        // A lost response or timeout can leave the native owner holding its
        // marker. Retry only the same immutable handle before accepting another.
        return await RemoveEntryAsync().ConfigureAwait(false);
    }

    private static XsrResult<SidecarBinaryValue> Reject() =>
        XsrResult.Failure<SidecarBinaryValue>(new(XsrErrorKind.Rejected,
            XsrSemanticId.Parse("minecraft.instance.room.rejected"), "无法操作当前临时联机条目。"));

    public async ValueTask DisposeAsync()
    {
        _disposed = true;
        await _gate.WaitAsync().ConfigureAwait(false);
        try { await RetireAsync().ConfigureAwait(false); }
        finally { _gate.Release(); }
    }
}

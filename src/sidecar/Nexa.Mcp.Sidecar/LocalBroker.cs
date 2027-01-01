using System.Collections.Concurrent;
using System.IO.Pipes;
using Nexa.Sidecar.Protocol;
using Nexa.Sidecar.Transport;

namespace Nexa.Mcp.Sidecar;

/// <summary>Local authenticated bridge. The second hop reuses the exact numeric Host contract and payload.</summary>
internal sealed class LocalBroker : IAsyncDisposable
{
    private const int Limit = 8;
    private readonly PairingBook _book;
    private readonly SidecarHostRequestClient _host;
    private readonly Func<string, CancellationToken, Task<bool>> _confirm;
    private readonly Func<Task> _changed;
    private readonly CancellationTokenSource _stop;
    private readonly Guid _channel;
    private readonly Task _listener;
    private int _asking;
    internal bool Listening => !_listener.IsCompleted && !_stop.IsCancellationRequested;

    internal LocalBroker(PairingBook book, SidecarHostRequestClient host,
        Func<string, CancellationToken, Task<bool>> confirm, Func<Task> changed, CancellationToken lifetime)
    {
        if (!book.Enabled) throw new InvalidOperationException();
        _book = book;
        _channel = book.Channel;
        _host = host;
        _confirm = confirm;
        _changed = changed;
        _stop = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
        try { _listener = ListenAsync(CreatePipe(), _stop.Token); }
        catch { _stop.Dispose(); throw; }
    }

    private NamedPipeServerStream CreatePipe() => new(LocalProof.Pipe(_channel), PipeDirection.InOut, Limit,
        PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

    private async Task ListenAsync(NamedPipeServerStream first, CancellationToken ct)
    {
        var clients = new List<Task>();
        var pipe = first;
        try
        {
            while (true)
            {
                await pipe.WaitForConnectionAsync(ct).ConfigureAwait(false);
                clients.Add(ServeAsync(pipe, ct));
                pipe = null;
                if (clients.Count >= Limit) await Task.WhenAny(clients).ConfigureAwait(false);
                clients.RemoveAll(t => t.IsCompletedSuccessfully);
                ct.ThrowIfCancellationRequested();
                pipe = CreatePipe();
            }
        }
        finally
        {
            pipe?.Dispose();
            await _stop.CancelAsync().ConfigureAwait(false);
            await Task.WhenAll(clients).ConfigureAwait(false);
        }
    }

    private async Task<bool> ConfirmAsync(string name, CancellationToken ct)
    {
        if (Interlocked.CompareExchange(ref _asking, 1, 0) != 0) throw new UnauthorizedAccessException();
        try { return await _confirm(name, ct).ConfigureAwait(false); }
        finally { Volatile.Write(ref _asking, 0); }
    }

    private async Task ServeAsync(NamedPipeServerStream pipe, CancellationToken ct)
    {
        using (pipe)
        using (var session = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            var calls = new ConcurrentDictionary<Guid, CancellationTokenSource>();
            var running = new List<Task>();
            try
            {
                if (!await LocalProof.AcceptAsync(pipe, _channel, _book, ConfirmAsync, _changed, ct).ConfigureAwait(false)) return;
                using var wire = new SidecarFrameTransport(pipe);
                while (true)
                {
                    var frame = await wire.ReceiveAsync(session.Token).ConfigureAwait(false);
                    if (frame.MessageType == SidecarMessageType.Cancel)
                    {
                        var id = SidecarControlMessages.DecodeCancel(frame.Payload.Span).CorrelationId;
                        if (calls.TryGetValue(id, out var call)) await call.CancelAsync().ConfigureAwait(false);
                        continue;
                    }
                    if (frame.MessageType is not (SidecarMessageType.CommandRequest or SidecarMessageType.QueryRequest)
                        || !frame.CorrelationId.IsAssigned || calls.Count >= Limit) return;
                    var cancel = CancellationTokenSource.CreateLinkedTokenSource(session.Token);
                    if (!calls.TryAdd(frame.CorrelationId.Value, cancel)) { cancel.Dispose(); return; }
                    running.RemoveAll(t => t.IsCompletedSuccessfully);
                    running.Add(RelayAsync(wire, frame, calls, cancel, session));
                }
            }
            catch (Exception error) when (error is not (OutOfMemoryException or AccessViolationException))
            {
                // Malformed requests, disconnects and expired grants affect only this connection.
            }
            finally
            {
                await session.CancelAsync().ConfigureAwait(false);
                await Task.WhenAll(running).ConfigureAwait(false);
            }
        }
    }

    private async Task RelayAsync(SidecarFrameTransport wire, SidecarFrame frame,
        ConcurrentDictionary<Guid, CancellationTokenSource> calls, CancellationTokenSource cancel,
        CancellationTokenSource session)
    {
        try
        {
            bool query = frame.MessageType == SidecarMessageType.QueryRequest;
            var request = SidecarDataMessages.DecodeBinaryRequestDetails(frame.Payload.Span);
            SidecarHostReply reply;
            if (!request.IsBinary || request.Value.CodecId != SidecarWireCodecs.GeneratedDto
                || !BusinessTools.Instance.Allows(request.ContractId, query))
                reply = Error("xsr.permission_denied");
            else
            {
                try
                {
                    reply = await _host.InvokeAsync(request.ContractId, query, request.Value, SidecarWireCodecs.GeneratedDto,
                        TimeSpan.FromMinutes(5), cancel.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) { reply = Error("xsr.cancelled"); }
                catch (SidecarTransportBackpressureException) { reply = Error("xsr.backpressure"); }
            }
            var payload = SidecarDataMessages.EncodeBinaryResult(reply.Success, reply.Value, reply.ErrorCode);
            var type = query ? SidecarMessageType.QueryResult : SidecarMessageType.CommandResult;
            await wire.SendAsync(new(SidecarProtocol.Version, type, SidecarFrameTraits.None, frame.CorrelationId, payload),
                session.Token).ConfigureAwait(false);
        }
        catch (Exception error) when (error is not (OutOfMemoryException or AccessViolationException))
        {
            await session.CancelAsync().ConfigureAwait(false);
        }
        finally
        {
            calls.TryRemove(frame.CorrelationId.Value, out _);
            cancel.Dispose();
        }
    }

    private static SidecarHostReply Error(string code) => new(false, new(SidecarWireCodecs.GeneratedDto, []), code);

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync().ConfigureAwait(false);
        try { await _listener.ConfigureAwait(false); }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        finally { _stop.Dispose(); }
    }
}

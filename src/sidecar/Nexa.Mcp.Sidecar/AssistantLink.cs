using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text.Json;
using Nexa.Sidecar.Protocol;
using Nexa.Sidecar.Transport;

namespace Nexa.Mcp.Sidecar;

/// <summary>One stdio session uses one authenticated Host connection. A failed mutation is never replayed.</summary>
internal sealed class AssistantLink(Guid channel, byte[] key) : IAsyncDisposable
{
    internal const SidecarFeatures Required = SidecarFeatures.BinaryPayloads | SidecarFeatures.HostRequests;
    private readonly SemaphoreSlim _connection = new(1);
    private Session? _current;

    internal async Task<ToolReply> CallAsync(string name, BusinessTools.Tool tool, JsonElement args, CancellationToken ct)
    {
        var client = await ConnectAsync(name, ct).ConfigureAwait(false);
        return await tool.Call(client, args, ct).ConfigureAwait(false);
    }

    internal async Task<LauncherClient> ConnectAsync(string name, CancellationToken ct)
    {
        await _connection.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_current == null || !_current.Connected)
            {
                if (_current != null)
                {
                    await _current.DisposeAsync().ConfigureAwait(false);
                    _current = null;
                }
                _current = await Session.OpenAsync(channel, key, name, ct).ConfigureAwait(false);
            }
            return _current.Client;
        }
        finally { _connection.Release(); }
    }

    public async ValueTask DisposeAsync()
    {
        if (_current != null) await _current.DisposeAsync().ConfigureAwait(false);
        _connection.Dispose();
        CryptographicOperations.ZeroMemory(key);
    }

    private sealed class Session : IAsyncDisposable
    {
        private readonly SidecarFrameTransport _wire;
        private readonly SidecarHostRequestClient _requests;
        private readonly CancellationTokenSource _end = new();
        private readonly Task _reader;
        internal bool Connected => !_reader.IsCompleted;
        internal LauncherClient Client { get; }

        private Session(NamedPipeClientStream pipe)
        {
            _wire = new(pipe);
            _requests = new(_wire.SendAsync);
            _requests.Activate(Required | SidecarFeatures.LargeGeneratedDtos);
            Client = new(_requests);
            _reader = PumpAsync();
        }

        internal static async Task<Session> OpenAsync(Guid channel, byte[] key, string name, CancellationToken ct)
        {
            var pipe = new NamedPipeClientStream(".", LocalProof.Pipe(channel), PipeDirection.InOut,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            Session? session = null;
            try
            {
                await pipe.ConnectAsync(2000, ct).ConfigureAwait(false);
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(100));
                await LocalProof.ConnectAsync(pipe, channel, key, name, timeout.Token).ConfigureAwait(false);
                session = new(pipe);
                if (!(await session.Client.Business.DiscoverAsync(timeout.Token).ConfigureAwait(false)).IsSuccess)
                    throw new InvalidDataException("Host contract unavailable.");
                return session;
            }
            catch
            {
                if (session != null) await session.DisposeAsync().ConfigureAwait(false);
                else pipe.Dispose();
                throw;
            }
        }

        private async Task PumpAsync()
        {
            try
            {
                while (_requests.TryAcceptReply(await _wire.ReceiveAsync(_end.Token).ConfigureAwait(false))) { }
            }
            catch (Exception error) when (error is not (OutOfMemoryException or AccessViolationException)) { }
            finally { _requests.Dispose(); }
        }

        public async ValueTask DisposeAsync()
        {
            await _end.CancelAsync().ConfigureAwait(false);
            _wire.Dispose();
            await _reader.ConfigureAwait(false);
            Client.Dispose();
            _end.Dispose();
        }
    }
}

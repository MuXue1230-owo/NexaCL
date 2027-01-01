using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using Nexa.Sidecar.Host;
using Nexa.Sidecar.Host.Clipboard.Data;
using Nexa.Sidecar.Host.Confirmation.Data;
using Nexa.Sidecar.Protocol;
using Nexa.Sidecar.Transport;

namespace Nexa.Mcp.Sidecar;

internal sealed class AssistantPeer(SidecarFrameTransport wire, PairingBook book, string executable) : IDisposable
{
    private const SidecarFeatures Required = SidecarFeatures.BinaryPayloads | SidecarFeatures.Health
        | SidecarFeatures.Nxml | SidecarFeatures.Pages;
    private const SidecarFeatures Optional = SidecarFeatures.HostRequests | SidecarFeatures.LargeGeneratedDtos
        | SidecarFeatures.Unregistration;
    private readonly SemaphoreSlim _publish = new(1);
    private readonly ConcurrentDictionary<Guid, CancellationTokenSource> _calls = new();
    private readonly List<Task> _tasks = [];
    private CancellationToken _lifetime;
    private CancellationTokenSource? _active;
    private SidecarFeatures _features;
    private SidecarHostRequestClient? _requests;
    private LocalBroker? _broker;
    private string[] _snapshot = [];
    private long _transfer;
    private int _busy;
    private LocalConfiguration? _manual;
    private Task? _expiry;

    internal async Task RunAsync(CancellationToken ct)
    {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(ct);
        _lifetime = lifetime.Token;
        try
        {
            using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(_lifetime))
            {
                deadline.CancelAfter(TimeSpan.FromSeconds(20));
                await RegisterAsync(deadline.Token).ConfigureAwait(false);
            }
            while (true)
            {
                var frame = await wire.ReceiveAsync(_lifetime).ConfigureAwait(false);
                switch (frame.MessageType)
                {
                    case SidecarMessageType.Activate:
                        if (_active != null) throw new InvalidDataException();
                        _active = CancellationTokenSource.CreateLinkedTokenSource(_lifetime);
                        if (_features.HasFlag(SidecarFeatures.HostRequests))
                        {
                            _requests = new(wire.SendAsync);
                            _requests.Activate(_features);
                        }
                        await RefreshAsync().ConfigureAwait(false);
                        break;
                    case SidecarMessageType.Deactivate:
                        await DeactivateAsync().ConfigureAwait(false);
                        break;
                    case SidecarMessageType.HealthPing:
                        await Send(SidecarMessageType.HealthPong, frame.Payload, frame.CorrelationId, _lifetime).ConfigureAwait(false);
                        break;
                    case SidecarMessageType.Cancel:
                        var id = SidecarControlMessages.DecodeCancel(frame.Payload.Span).CorrelationId;
                        if (_calls.TryGetValue(id, out var call))
                        {
                            try { await call.CancelAsync().ConfigureAwait(false); }
                            catch (ObjectDisposedException) { }
                        }
                        break;
                    case SidecarMessageType.CommandResult or SidecarMessageType.QueryResult:
                        _requests?.TryAcceptReply(frame);
                        break;
                    case SidecarMessageType.CommandRequest:
                        if (_active == null || Interlocked.CompareExchange(ref _busy, 1, 0) != 0)
                        {
                            await ReplyAsync(frame, false).ConfigureAwait(false);
                            break;
                        }
                        var cancellation = CancellationTokenSource.CreateLinkedTokenSource(_active.Token);
                        _calls[frame.CorrelationId.Value] = cancellation;
                        _tasks.RemoveAll(t => t.IsCompletedSuccessfully);
                        _tasks.Add(ExecuteAsync(frame, cancellation));
                        break;
                    case SidecarMessageType.Unregister when _features.HasFlag(SidecarFeatures.Unregistration):
                        _ = SidecarControlMessages.DecodeUnregister(frame.Payload.Span);
                        await DeactivateAsync().ConfigureAwait(false);
                        await Send(SidecarMessageType.Unregistered, SidecarControlMessages.EncodeUnregister("Retired"),
                            frame.CorrelationId, _lifetime).ConfigureAwait(false);
                        return;
                    case SidecarMessageType.Shutdown: return;
                }
            }
        }
        finally
        {
            await lifetime.CancelAsync().ConfigureAwait(false);
            await DeactivateAsync().ConfigureAwait(false);
        }
    }

    private async Task DeactivateAsync()
    {
        if (_active == null) return;
        await _active.CancelAsync().ConfigureAwait(false);
        _requests?.Dispose();
        _requests = null;
        try { await Task.WhenAll(_tasks).ConfigureAwait(false); }
        catch (OperationCanceledException) when (_active.IsCancellationRequested) { }
        finally
        {
            _tasks.Clear();
            if (_expiry != null)
            {
                try { await _expiry.ConfigureAwait(false); }
                catch (OperationCanceledException) when (_active.IsCancellationRequested) { }
            }
            _expiry = null;
            _manual = null;
            await StopBrokerAsync().ConfigureAwait(false);
            _active.Dispose();
            _active = null;
        }
    }

    private async Task StopBrokerAsync()
    {
        if (_broker == null) return;
        var previous = _broker;
        _broker = null;
        await previous.DisposeAsync().ConfigureAwait(false);
    }

    // One timer for the invitation, never a poll of launcher state. A copied configuration
    // remains valid after approval. Only an unapproved invitation can time out.
    private async Task ExpireAsync(CancellationToken ct)
    {
        for (var remaining = book.Remaining; remaining > TimeSpan.Zero; remaining = book.Remaining)
            await Task.Delay(remaining, ct).ConfigureAwait(false);
        if (!ct.IsCancellationRequested && book.ForgetExpired())
        {
            _manual = null;
            await PublishAsync("配对邀请已过期，请重新查看配置或复制提示词。").ConfigureAwait(false);
        }
    }

    private async Task<bool> RefreshAsync(string message = "", uint action = 0)
    {
        try
        {
            // Persist opt-in even on a Host without the reverse request channel.
            if (_broker is { Listening: false }) await StopBrokerAsync().ConfigureAwait(false);
            if (book.Enabled && _requests != null && _active != null && _broker == null)
                _broker = new(book, _requests, ConfirmAsync, () =>
                {
                    _manual = null;
                    return PublishAsync("配对状态已更新。");
                }, _active.Token);
            if (book.Pending && _active != null && (_expiry == null || _expiry.IsCompleted))
                _expiry = ExpireAsync(_active.Token);
            await PublishAsync(message, action: action).ConfigureAwait(false);
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            await PublishAsync("无法启动本机助手服务，请检查系统权限。", true).ConfigureAwait(false);
            return false;
        }
    }

    private async Task ExecuteAsync(SidecarFrame frame, CancellationTokenSource cancel)
    {
        bool success = false;
        string notice = "";
        uint action = 0;
        try
        {
            var request = SidecarDataMessages.DecodeRequest(frame.Payload.Span);
            action = request.ContractId;
            await PublishAsync().ConfigureAwait(false);
            cancel.Token.ThrowIfCancellationRequested();
            if (request.ContractId is AssistantUi.Manual or AssistantUi.Copy or AssistantUi.Prompt)
            {
                if (!book.Enabled || _requests == null) throw new InvalidOperationException();
                if (_broker is not { Listening: true } && !await RefreshAsync().ConfigureAwait(false))
                    throw new IOException();
                if (!book.Pending) _manual = null;
            }
            switch (request.ContractId)
            {
                case AssistantUi.Enable:
                    bool enable = bool.TryParse(request.Argument, out bool value) ? value : !book.Enabled;
                    if (book.Enabled != enable)
                    {
                        await StopBrokerAsync().ConfigureAwait(false);
                        book.Reset(enable);
                        _manual = null;
                    }
                    break;
                case AssistantUi.Manual when book.Enabled:
                    _manual = _manual == null ? book.Issue(executable) : null;
                    notice = _manual == null ? "" : "把程序路径和参数填入本机 MCP 客户端。";
                    break;
                case AssistantUi.Copy or AssistantUi.Prompt when book.Enabled && _requests != null:
                    var settings = book.Issue(executable);
                    if (_manual != null) _manual = settings;
                    bool prompt = request.ContractId == AssistantUi.Prompt;
                    var config = Encoding.UTF8.GetBytes(prompt ? settings.Prompt : settings.Json);
                    try
                    {
                        if (!await CopyAsync(_requests, config, cancel.Token).ConfigureAwait(false))
                            throw new IOException();
                    }
                    finally { CryptographicOperations.ZeroMemory(config); }
                    notice = prompt ? "已复制提示词。请交给本机助手，连接后在此确认配对。"
                        : "已复制 JSON。请合并到客户端现有配置，连接后在此确认配对。";
                    break;
                case AssistantUi.CancelInvitation when book.Enabled:
                    notice = book.CancelPending() ? "已取消配对邀请。" : "配对状态已更新。";
                    _manual = null;
                    break;
                case AssistantUi.Revoke when book.Enabled:
                    await StopBrokerAsync().ConfigureAwait(false);
                    book.Reset(true);
                    _manual = null;
                    notice = "已断开所有助手，并撤销全部配对。";
                    break;
                default: throw new InvalidOperationException();
            }
            success = true;
        }
        catch (Exception error) when (error is not (OutOfMemoryException or AccessViolationException))
        {
            notice = "操作未完成，请确认本机存储和剪贴板可用。最多可配对 8 个助手。";
        }
        finally
        {
            _calls.TryRemove(frame.CorrelationId.Value, out _);
            cancel.Dispose();
            Interlocked.Exchange(ref _busy, 0);
        }
        if (_active is { IsCancellationRequested: false })
        {
            if (success) success = await RefreshAsync(notice, action).ConfigureAwait(false);
            else await PublishAsync(notice, true, action).ConfigureAwait(false);
        }
        await ReplyAsync(frame, success).ConfigureAwait(false);
    }

    private async Task<bool> ConfirmAsync(string name, CancellationToken ct)
    {
        if (_requests is not { } requests) return false;
        var client = new SidecarConfirmationClient(requests, DispatchObserver.Instance);
        if (!(await client.DiscoverAsync(ct).ConfigureAwait(false)).IsSuccess ||
            !client.Queries.TryResolve(SidecarConfirmationRoutes.Ask, out var route)) return false;
        var request = new HostConfirmationRequest($"允许「{name}」管理启动器？",
            Encoding.UTF8.GetBytes("这是本机助手自报的名称。仅在你刚配置了这个助手时允许。配对后它可读取和更改账号、版本、模组、存档与设置，启动或关闭游戏，并能删除文件。可在「设置 → 助手」撤销。"));
        var result = await client.Queries.QueryAsync<HostConfirmationRequest, HostConfirmationDecision>(route, request,
            TimeSpan.FromSeconds(90), cancellationToken: ct).ConfigureAwait(false);
        return result.IsSuccess && result.Value.Accepted;
    }

    private async Task<bool> CopyAsync(SidecarHostRequestClient requests, byte[] config, CancellationToken ct)
    {
        var client = new SidecarClipboardClient(requests, DispatchObserver.Instance);
        if (!(await client.DiscoverAsync(ct).ConfigureAwait(false)).IsSuccess ||
            !client.Commands.TryResolve(SidecarClipboardRoutes.BeginWrite, out var write) ||
            !client.Commands.TryResolve(SidecarClipboardRoutes.Commit, out var commit) ||
            !client.Commands.TryResolve(SidecarClipboardRoutes.Release, out var release)) return false;
        var id = Interlocked.Increment(ref _transfer);
        var transfer = new HostClipboardTransfer(id);
        // The Host clipboard contract uses -1 for text without an image.
        var start = new HostClipboardWrite(id, config, -1, null);
        if (!(await client.Commands.Dispatch(write, start, cancellationToken: ct).Completion.ConfigureAwait(false)).IsSuccess)
            return false;
        bool copied = false;
        try
        {
            copied = (await client.Commands.Dispatch(commit, transfer, cancellationToken: ct).Completion.ConfigureAwait(false)).IsSuccess;
            return copied;
        }
        finally
        {
            if (!copied && !ct.IsCancellationRequested)
                await client.Commands.Dispatch(release, transfer, cancellationToken: ct).Completion.ConfigureAwait(false);
        }
    }

    private async Task PublishAsync(string notice = "", bool error = false, uint action = 0)
    {
        await _publish.WaitAsync(_lifetime).ConfigureAwait(false);
        try
        {
            if (_active is not { IsCancellationRequested: false }) return;
            var state = AssistantUi.Project(book.Enabled, Volatile.Read(ref _busy) != 0, book.Names, notice, error, book.Pending, _manual, action);
            for (int i = 0; i < state.Length; i++)
                if (_snapshot[i] != state[i])
                {
                    await Send(SidecarMessageType.StateDelta, AssistantUi.State(i, state[i]),
                        SidecarCorrelationId.Create(), _lifetime).ConfigureAwait(false);
                    _snapshot[i] = state[i];
                }
        }
        finally { _publish.Release(); }
    }

    private ValueTask ReplyAsync(SidecarFrame frame, bool success) =>
        wire.SendAsync(new(SidecarProtocol.Version, SidecarMessageType.CommandResult, SidecarFrameTraits.Final,
            frame.CorrelationId, SidecarDataMessages.EncodeBinaryResult(success,
                new(SidecarWireCodecs.Utf8String, []), success ? null : "mcp.action.failed")), _lifetime);

    private ValueTask Send(SidecarMessageType type, ReadOnlyMemory<byte> payload, SidecarCorrelationId id, CancellationToken ct) =>
        wire.SendAsync(new(SidecarProtocol.Version, type, SidecarFrameTraits.None, id, payload), ct);

    private async Task RegisterAsync(CancellationToken ct)
    {
        var hello = await wire.ReceiveAsync(ct).ConfigureAwait(false);
        if (hello.MessageType != SidecarMessageType.Hello) throw new InvalidDataException();
        var offer = SidecarHandshake.DecodeHelloDetails(hello.Payload.Span);
        if (offer.ProtocolVersion != SidecarProtocol.Version || !offer.Features.HasFlag(Required)) throw new InvalidDataException();
        _features = offer.Features & (Required | Optional);
        await Send(SidecarMessageType.Welcome, SidecarHandshake.EncodeWelcome(SidecarProtocol.Version, Guid.NewGuid(), null,
            _features), hello.CorrelationId, ct).ConfigureAwait(false);
        var declarations = AssistantUi.Declarations();
        await Send(SidecarMessageType.RegisterBegin, SidecarRegistration.EncodeBegin((uint)declarations.Length),
            SidecarCorrelationId.Create(), ct).ConfigureAwait(false);
        foreach (var entry in declarations)
            await Send(SidecarMessageType.RegisterItem, SidecarRegistration.EncodeItem(entry), SidecarCorrelationId.Create(), ct).ConfigureAwait(false);
        await Send(SidecarMessageType.RegisterEnd, SidecarRegistration.EncodeEnd(), SidecarCorrelationId.Create(), ct).ConfigureAwait(false);
        _snapshot = AssistantUi.Project(book.Enabled, false, book.Names, pending: book.Pending);
        await Send(SidecarMessageType.StateSnapshotBegin, SidecarStateSnapshot.EncodeBegin((uint)_snapshot.Length),
            SidecarCorrelationId.Create(), ct).ConfigureAwait(false);
        for (int i = 0; i < _snapshot.Length; i++)
            await Send(SidecarMessageType.StateSnapshotItem, AssistantUi.State(i, _snapshot[i]), SidecarCorrelationId.Create(), ct).ConfigureAwait(false);
        await Send(SidecarMessageType.StateSnapshotEnd, SidecarStateSnapshot.EncodeEnd(), SidecarCorrelationId.Create(), ct).ConfigureAwait(false);
        if ((await wire.ReceiveAsync(ct).ConfigureAwait(false)).MessageType != SidecarMessageType.Ready)
            throw new InvalidDataException();
    }

    public void Dispose() => _publish.Dispose();
}

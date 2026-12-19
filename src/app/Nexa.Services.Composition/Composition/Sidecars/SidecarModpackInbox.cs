using Nexa.Services.Minecraft;
using Nexa.Services.Minecraft.Install;
using Nexa.Sidecar.Host.Wire;
using Nexa.Sidecar.Protocol;
using Nexa.Xsr;
using Nexa.Xsr.Runtime;
using Nexa.Xsr.State;

namespace Nexa.Services.Composition.Sidecars;

/// <summary>Versioned, handle-only import for publisher-verified Sidecars. The
/// caller chooses neither a local path nor a destination root. The normal import
/// service owns archive inspection, integrity checks, recovery and publication.</summary>
public sealed class SidecarModpackInbox
{
    public const uint Install = 5120;
    private const uint Codec = SidecarWireCodecs.GeneratedDto;
    private readonly string _inbox;
    private readonly Func<string?> _root;
    private readonly Func<SidecarHostCaller, bool> _active;
    private MinecraftFolderImportRuntime? _imports;
    public SidecarHostRequestRoute Route { get; }

    public SidecarModpackInbox(Func<SidecarHostCaller, bool> active, XsrStateStore store)
        : this(active, () => (store.ReadAppliedValue(store.Resolve(MinecraftLibraryContract.StateKey)) as MinecraftLibrarySnapshot)?.RootDirectory,
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NexaMC", "pack-inbox"))
    { }

    internal SidecarModpackInbox(Func<SidecarHostCaller, bool> active, Func<string?> root, string inbox)
    {
        _active = active;
        _root = root;
        _inbox = Path.GetFullPath(inbox);
        Route = new(Install, false, Codec, Codec, TimeSpan.FromMinutes(5), active, ImportAsync);
    }

    public void Bind(MinecraftFolderImportRuntime imports)
    {
        ArgumentNullException.ThrowIfNull(imports);
        if (Interlocked.CompareExchange(ref _imports, imports, null) is not null)
            throw new InvalidOperationException("Modpack imports are already bound.");
    }

    private async ValueTask<XsrResult<SidecarBinaryValue>> ImportAsync(SidecarHostCaller caller, SidecarBinaryValue input, CancellationToken token)
    {
        var imports = Volatile.Read(ref _imports);
        if (!_active(caller) || imports is null || input.CodecId != Codec || input.Length != 64
            || !imports.Queries.TryResolve(MinecraftFolderImportContract.Inspect, out var inspect)
            || !imports.Commands.TryResolve(MinecraftModpackContract.Install, out var install))
            return XsrResult.Failure<SidecarBinaryValue>(XsrRuntimeErrors.RouteNotFound());
        try
        {
            token.ThrowIfCancellationRequested();
            using var reader = new ServiceWireReader(input.ToArray());
            if (reader.UInt32() != 1) return Reject("不支持的整合包传输版本。");
            Guid id = reader.Guid();
            int size = reader.Int32();
            var digest = reader.Buffer();
            reader.End();
            string? root = _root();
            if (id == Guid.Empty || size is <= 0 or > 1073741824 || digest.Length != 32
                || string.IsNullOrWhiteSpace(root) || !Path.IsPathFullyQualified(root)) return Reject("缺少游戏目录或整合包参数无效。");
            string path = Path.Combine(_inbox, id.ToString("N") + ".mrpack");
            var file = new FileInfo(path);
            if (!file.Exists || file.Length != size || (file.Attributes & FileAttributes.ReparsePoint) != 0) return Reject("整合包已变化。");
            for (var parent = file.Directory; parent is not null; parent = parent.Parent)
                if ((parent.Attributes & FileAttributes.ReparsePoint) != 0) return Reject("整合包接收目录包含链接。");
            await using var lease = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (lease.Length != size) return Reject("整合包大小已变化。");
            var result = await imports.Queries.QueryAsync<MinecraftFolderInspectQuery, MinecraftFolderInspection>(inspect,
                new(path), cancellationToken: token).ConfigureAwait(false);
            if (!result.IsSuccess) return XsrResult.Failure<SidecarBinaryValue>(result.Error!);
            if (result.Value is not { Kind: MinecraftFolderKind.Modpack, Modpack: { } pack }
                || !string.Equals(path, pack.Path, StringComparison.Ordinal)
                || !string.Equals(pack.Sha256, Convert.ToHexString(digest), StringComparison.OrdinalIgnoreCase)
                || !_active(caller) || !string.Equals(root, _root(), StringComparison.Ordinal))
                return Reject("整合包校验失败或游戏目录已切换。");
            var outcome = await imports.Commands.Dispatch(install, new MinecraftModpackCommand(pack, root),
                cancellationToken: token).Completion.ConfigureAwait(false);
            if (!outcome.IsSuccess) return XsrResult.Failure<SidecarBinaryValue>(outcome.Error!);
            using var reply = new ServiceWireWriter();
            reply.UInt32(1);
            reply.String(pack.InstanceId);
            return XsrResult.Success(new SidecarBinaryValue(Codec, reply.Finish()));
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        { return XsrResult.Failure<SidecarBinaryValue>(XsrRuntimeErrors.Cancelled()); }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException)
        { return Reject("无法读取或验证收到的整合包。"); }
    }

    private static XsrResult<SidecarBinaryValue> Reject(string message) =>
        XsrResult.Failure<SidecarBinaryValue>(new(XsrErrorKind.Rejected, XsrSemanticId.Parse("minecraft.modpack.inbox.rejected"), message));
}

using System.Buffers.Binary;
using System.Security.Cryptography;
using Nexa.Services.Accounts;
using Nexa.Services.Resources;
using Nexa.Sidecar.Host.Wire;
using Nexa.Sidecar.Protocol;
using Nexa.Xsr;
using Nexa.Xsr.Runtime;
using Nexa.Xsr.State;

namespace Nexa.Services.Composition.Sidecars;

/// <summary>Admitted Market only. No HTTP, file names, authentication URLs or session secrets cross the boundary.</summary>
public sealed class SidecarCloudSync
{
    public const uint Operation = 5122;
    private const uint Codec = SidecarWireCodecs.GeneratedDto;
    private readonly Func<SidecarHostCaller, CancellationToken?> _activation;
    private readonly string _checkpoint;
    private readonly object _fileGate = new();
    private sealed record Owners(
        Func<CancellationToken, Task<ResourceFavoritesSnapshot>> Favorites,
        Func<ResourceFavoritesSnapshot, CancellationToken, Task> SaveFavorites,
        Func<(long Revision, IReadOnlyList<LaunchProfileView> Profiles)> Profiles,
        Func<long, LaunchProfileSet, CancellationToken, ValueTask<XsrResult>> SaveProfiles);
    private Owners? _owners;
    public SidecarHostRequestRoute Route { get; }

    public SidecarCloudSync(Func<SidecarHostCaller, SidecarHostSession?> sessionFor, string settingsDirectory)
        : this(caller =>
        {
            var session = sessionFor(caller);
            if (session?.SessionId != caller.SessionId || session.PluginName != caller.PackageName) return null;
            try { return session.CaptureActivationLifetime(); }
            catch (InvalidOperationException) { return null; }
        }, settingsDirectory)
    { }

    internal SidecarCloudSync(Func<SidecarHostCaller, CancellationToken?> activation, string settingsDirectory)
    {
        _activation = activation;
        _checkpoint = Path.Combine(Path.GetFullPath(settingsDirectory), "market-sync.v1");
        Route = new(Operation, false, Codec, Codec, TimeSpan.FromSeconds(20), caller => Active(caller) is not null, InvokeAsync);
    }

    private CancellationToken? Active(SidecarHostCaller caller) =>
        caller.PackageName == "Nexa.Cloud.Market.Sidecar" && caller.SessionId != Guid.Empty &&
        _activation(caller) is { CanBeCanceled: true, IsCancellationRequested: false } lifetime ? lifetime : null;

    public void Bind(ResourceCatalogRuntime catalog, XsrStateStore store,
        Func<long, LaunchProfileSet, CancellationToken, ValueTask<XsrResult>> restore)
    {
        if (!catalog.Queries.TryResolve(ResourceCatalogContract.Favorites, out var query) || catalog.RestoreFavorites is null)
            throw new InvalidOperationException("Cloud synchronization requires the resource owner.");
        Bind(async token =>
        {
            var result = await catalog.Queries.QueryAsync<ResourceFavoritesQuery, ResourceFavoritesSnapshot>(query, new(), cancellationToken: token).ConfigureAwait(false);
            return result.IsSuccess && result.Value is not null ? result.Value : throw new IOException("收藏夹暂不可用。");
        }, catalog.RestoreFavorites, () =>
        {
            var records = store.ReadCollection<LaunchProfileView>(store.Resolve(AccountStateContract.ProfilesKey));
            return records.Availability == XsrStateAvailability.Available ? (records.Revision, records.Items)
                : throw new IOException("档案暂不可用。");
        }, restore);
    }

    internal void Bind(Func<CancellationToken, Task<ResourceFavoritesSnapshot>> read,
        Func<ResourceFavoritesSnapshot, CancellationToken, Task> save,
        Func<(long Revision, IReadOnlyList<LaunchProfileView> Profiles)> profiles,
        Func<long, LaunchProfileSet, CancellationToken, ValueTask<XsrResult>> restore)
    {
        if (Interlocked.CompareExchange(ref _owners, new(read, save, profiles, restore), null) is not null)
            throw new InvalidOperationException("Cloud owners already bound.");
    }

    private async ValueTask<XsrResult<SidecarBinaryValue>> InvokeAsync(SidecarHostCaller caller, SidecarBinaryValue input, CancellationToken stop)
    {
        if (Active(caller) is not { } lifetime || Volatile.Read(ref _owners) is not { } owners ||
            input.CodecId != Codec || input.Length is < 8 or > 196608)
            return XsrResult.Failure<SidecarBinaryValue>(XsrRuntimeErrors.RouteNotFound());
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(lifetime, stop);
        var token = linked.Token;
        try
        {
            token.ThrowIfCancellationRequested();
            using var reader = new ServiceWireReader(input.ToArray());
            if (reader.UInt32() != 1) return Rejected();
            uint action = reader.UInt32();
            using var reply = new ServiceWireWriter();
            reply.UInt32(1); reply.UInt32(action);
            switch (action)
            {
                case 1:
                    reader.End();
                    var favorites = await owners.Favorites(token).ConfigureAwait(false);
                    if (favorites.Projects.Count > 1000) return Rejected();
                    reply.Int64(favorites.Revision); reply.Int32(favorites.Projects.Count);
                    foreach (var item in favorites.Projects)
                    {
                        if (item.Sources.Count is < 1 or > 2 || item.Sources.Select(s => s.Provider).Distinct().Count() != item.Sources.Count)
                            return Rejected();
                        reply.Int32((int)item.Kind);
                        reply.String(item.Sources.FirstOrDefault(s => s.Provider == ResourceProvider.Modrinth)?.ProjectId ?? "");
                        reply.String(item.Sources.FirstOrDefault(s => s.Provider == ResourceProvider.CurseForge)?.ProjectId ?? "");
                    }
                    break;
                case 2:
                    reader.End();
                    var (revision, views) = owners.Profiles();
                    if (views.Count > 256) return Rejected();
                    reply.Int64(revision); reply.Int32(views.Count);
                    foreach (var view in views)
                    {
                        if (!Guid.TryParse(view.Uuid, out var id) || id == Guid.Empty || !Enum.IsDefined(view.Kind) || !CloudProfileIdentity.ValidName(view.Username))
                            return Rejected();
                        reply.Int32((int)view.Kind); reply.String(id.ToString("N")); reply.String(view.Username);
                    }
                    break;
                case 3:
                    long expected = reader.Int64();
                    int count = reader.Int32();
                    if (count is < 0 or > 1000) return Rejected();
                    List<ResourceProject> items = new(count);
                    for (int n = 0; n < count; n++) items.Add(ReadFavorite(reader));
                    reader.End();
                    await owners.SaveFavorites(new(items) { Revision = expected }, token).ConfigureAwait(false);
                    break;
                case 4:
                    long before = reader.Int64();
                    int length = reader.Int32();
                    if (length is < 1 or > 256) return Rejected();
                    List<LaunchProfile> profiles = new(length);
                    for (int n = 0; n < length; n++)
                    {
                        var kind = (LaunchProfileKind)reader.Int32();
                        string uuid = reader.String() ?? "", name = reader.String() ?? "";
                        if (!Enum.IsDefined(kind) || !Guid.TryParseExact(uuid, "N", out var id) || id == Guid.Empty ||
                            !CloudProfileIdentity.ValidName(name)) return Rejected();
                        profiles.Add(new() { Kind = kind, Uuid = uuid, Username = name });
                    }
                    reader.End();
                    var restored = await owners.SaveProfiles(before, new() { Profiles = profiles }, token).ConfigureAwait(false);
                    if (!restored.IsSuccess) return XsrResult.Failure<SidecarBinaryValue>(restored.Error!);
                    break;
                case 5:
                    reader.End();
                    lock (_fileGate) reply.Buffer(ReadCheckpoint());
                    break;
                case 6:
                    byte[] prior = reader.Buffer(), next = reader.Buffer(); reader.End();
                    if (!ValidCheckpoint(next)) return Rejected();
                    lock (_fileGate)
                    {
                        if (!SHA256.HashData(ReadCheckpoint()).AsSpan().SequenceEqual(prior)) return Rejected();
                        Directory.CreateDirectory(Path.GetDirectoryName(_checkpoint)!);
                        string temp = _checkpoint + "." + Guid.NewGuid().ToString("N") + ".tmp";
                        try
                        {
                            using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                            { file.Write(next); file.Flush(true); }
                            token.ThrowIfCancellationRequested();
                            File.Move(temp, _checkpoint, true);
                        }
                        finally { if (File.Exists(temp)) File.Delete(temp); }
                    }
                    break;
                default: return Rejected();
            }
            token.ThrowIfCancellationRequested();
            return XsrResult.Success(new SidecarBinaryValue(Codec, reply.Finish()));
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        { return XsrResult.Failure<SidecarBinaryValue>(XsrRuntimeErrors.Cancelled()); }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or OverflowException
            or InvalidOperationException or FormatException or System.Text.Json.JsonException)
        { return Rejected(); }
    }

    private static ResourceProject ReadFavorite(ServiceWireReader reader)
    {
        var kind = (ResourceKind)reader.Int32();
        string modrinth = reader.String() ?? "", curse = reader.String() ?? "";
        if (!Enum.IsDefined(kind) || modrinth.Length + curse.Length == 0 || modrinth.Length > 64 ||
            !modrinth.All(char.IsAsciiLetterOrDigit) || curse.Length > 19 || !curse.All(char.IsAsciiDigit) || curse.StartsWith('0'))
            throw new InvalidDataException();
        List<ResourceReference> sources = [];
        if (modrinth.Length > 0) sources.Add(new(ResourceProvider.Modrinth, modrinth));
        if (curse.Length > 0) sources.Add(new(ResourceProvider.CurseForge, curse));
        var first = sources[0];
        string url = modrinth.Length > 0 ? "https://modrinth.com/project/" : "https://www.curseforge.com/projects/";
        return new(first.ProjectId, first.Provider + " #" + first.ProjectId, "", "", 0, url + first.ProjectId)
        { Sources = sources, Kind = kind };
    }

    // Header contains only schema, owner hash, switches, time, remote revisions and identity-hash counts.
    private static bool ValidCheckpoint(ReadOnlySpan<byte> data)
    {
        if (data.Length < 72 || BinaryPrimitives.ReadUInt32LittleEndian(data) != 1 ||
            BinaryPrimitives.ReadUInt32LittleEndian(data[36..]) > 3 ||
            BinaryPrimitives.ReadInt64LittleEndian(data[40..]) is < 0 or > 253402300799L ||
            BinaryPrimitives.ReadInt64LittleEndian(data[48..]) < 0 || BinaryPrimitives.ReadInt64LittleEndian(data[56..]) < 0)
            return false;
        int favorites = BinaryPrimitives.ReadInt32LittleEndian(data[64..]), profiles = BinaryPrimitives.ReadInt32LittleEndian(data[68..]);
        return favorites is >= 0 and <= 1000 && profiles is >= 0 and <= 256 && data.Length == 72 + 32 * (favorites + profiles);
    }
    private byte[] ReadCheckpoint()
    {
        var file = new FileInfo(_checkpoint);
        if (!file.Exists && file.LinkTarget is null) return [];
        if (file.LinkTarget is not null || (file.Attributes & FileAttributes.ReparsePoint) != 0 || file.Length is < 72 or > 40264) throw new InvalidDataException();
        using var stream = file.OpenRead();
        byte[] bytes = new byte[file.Length];
        stream.ReadExactly(bytes);
        return ValidCheckpoint(bytes) ? bytes : throw new InvalidDataException();
    }
    private static XsrResult<SidecarBinaryValue> Rejected() =>
        XsrResult.Failure<SidecarBinaryValue>(new(XsrErrorKind.Rejected, XsrSemanticId.Parse("cloud.sync.rejected"), "本地数据已变化或暂时不可用。"));
}

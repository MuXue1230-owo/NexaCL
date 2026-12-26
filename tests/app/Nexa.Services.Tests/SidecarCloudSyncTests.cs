using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Nexa.Services.Accounts;
using Nexa.Services.Composition.Sidecars;
using Nexa.Services.Resources;
using Nexa.Sidecar.Protocol;
using Nexa.Xsr;
using Nexa.Xsr.Runtime;
using Nexa.Xsr.State;

namespace Nexa.Services.Tests;

internal static partial class Program
{
    // Encode independently of the Host codec, just as the Market client does.
    private static SidecarBinaryValue CloudFrame(int action, Action<BinaryWriter>? body = null)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(1);
        writer.Write(action);
        body?.Invoke(writer);
        return new(SidecarWireCodecs.GeneratedDto, stream.ToArray());
    }

    private static void CloudBlob(BinaryWriter writer, byte[] value)
    {
        writer.Write(value.Length);
        writer.Write(value);
    }

    private static SidecarBinaryValue CloudList(int action, long revision, params (int Kind, string Id, string Label)[] rows) =>
        CloudFrame(action, writer =>
        {
            writer.Write(revision);
            writer.Write(rows.Length);
            foreach (var (kind, id, label) in rows)
            {
                writer.Write(kind);
                CloudBlob(writer, Encoding.UTF8.GetBytes(id));
                CloudBlob(writer, Encoding.UTF8.GetBytes(label));
            }
        });

    private sealed class CloudSyncOwnerFixture : IAsyncDisposable
    {
        internal readonly string DirectoryPath = CreateTempDirectory();
        internal readonly SidecarHostCaller Market = new("Nexa.Cloud.Market.Sidecar", Guid.NewGuid());
        internal readonly CancellationTokenSource Lifetime = new();
        internal readonly ThrowingProfilePort Port = new();
        internal readonly AccountService Accounts;
        internal readonly ResourceFavoritesService Favorites;
        internal readonly SidecarHostRequestRoute Route;
        private readonly XsrStateStore _store;
        internal XsrStateStore Store => _store;
        internal string FavoriteFile => Path.Combine(DirectoryPath, "favorites.json");
        internal long Revision => _store.ReadCollection<LaunchProfileView>(_store.Resolve(AccountService.ProfilesKey)).Revision;

        internal CloudSyncOwnerFixture(Func<CancellationToken, Task<ResourceFavoritesSnapshot>>? read = null)
        {
            var builder = new XsrStateStoreBuilder();
            AccountService.DeclareState(builder);
            _store = builder.Build();
            Accounts = new(_store, Port, null, new RegionalPolicy("US"));
            Favorites = new(FavoriteFile);
            Route = Bind(read);
        }

        internal SidecarHostRequestRoute Bind(Func<CancellationToken, Task<ResourceFavoritesSnapshot>>? read = null)
        {
            // The session resolver recognizes one activation. Package checks belong to the route.
            var sync = new SidecarCloudSync(caller => caller.SessionId == Market.SessionId ? Lifetime.Token : null, DirectoryPath);
            sync.Bind(read ?? Favorites.ReadAsync, Favorites.RestoreAsync, () =>
            {
                var snapshot = _store.ReadCollection<LaunchProfileView>(_store.Resolve(AccountService.ProfilesKey));
                return (snapshot.Revision, snapshot.Items);
            }, Accounts.RestoreCloudProfilesAsync);
            return sync.Route;
        }

        internal async Task<byte[]> Accept(SidecarBinaryValue frame, SidecarHostRequestRoute? route = null)
        {
            var result = await (route ?? Route).Invoke(Market, frame, default);
            AssertTrue(result.IsSuccess, result.Error?.Message ?? "Host cloud operation failed.");
            AssertEqual(SidecarWireCodecs.GeneratedDto, result.Value!.CodecId);
            return result.Value.ToArray();
        }

        internal async Task Reject(SidecarBinaryValue frame, CancellationToken token = default) =>
            AssertFalse((await Route.Invoke(Market, frame, token)).IsSuccess);

        public async ValueTask DisposeAsync()
        {
            Lifetime.Cancel();
            await Accounts.DisposeAsync();
            Lifetime.Dispose();
            Directory.Delete(DirectoryPath, recursive: true);
        }
    }

    private static async ValueTask CloudSyncRequiresActiveMarket()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var fixture = new CloudSyncOwnerFixture(async token =>
        {
            entered.TrySetResult();
            await Task.Delay(Timeout.Infinite, token);
            throw new InvalidOperationException("The provider was not cancelled.");
        });
        var route = fixture.Route;
        var owner = fixture.Market;
        AssertEqual(5122U, route.ContractId);
        AssertFalse(route.IsQuery);
        AssertEqual(SidecarWireCodecs.GeneratedDto, route.InputCodec);
        AssertEqual(route.InputCodec, route.OutputCodec);
        AssertTrue(route.Authorize(owner));
        var checkpoint = CloudFrame(5);
        foreach (var denied in new[] { owner with { PackageName = "Nexa.Other" }, owner with { SessionId = Guid.Empty },
            owner with { SessionId = Guid.NewGuid() } })
        {
            AssertFalse(route.Authorize(denied));
            AssertFalse((await route.Invoke(denied, checkpoint, default)).IsSuccess);
        }
        var unbound = new SidecarCloudSync(_ => fixture.Lifetime.Token, fixture.DirectoryPath);
        AssertFalse((await unbound.Route.Invoke(owner, checkpoint, default)).IsSuccess);
        var inactive = new SidecarCloudSync(_ => CancellationToken.None, fixture.DirectoryPath);
        AssertFalse(inactive.Route.Authorize(owner));
        await fixture.Reject(new(SidecarWireCodecs.Bytes, checkpoint.Span));
        await fixture.Reject(new(SidecarWireCodecs.GeneratedDto, new byte[7]));
        await fixture.Reject(new(SidecarWireCodecs.GeneratedDto, new byte[196609]));
        await fixture.Reject(new(SidecarWireCodecs.GeneratedDto, [2, 0, 0, 0, 5, 0, 0, 0]));
        await fixture.Reject(CloudFrame(7));
        await fixture.Reject(CloudFrame(1, writer => writer.Write(1)));
        await fixture.Reject(CloudFrame(3, writer => { writer.Write(0L); writer.Write(1001); }));
        await fixture.Reject(CloudFrame(4, writer => { writer.Write(0L); writer.Write(257); }));
        await fixture.Reject(CloudFrame(6, writer => writer.Write(-1)));
        await fixture.Reject(checkpoint, new CancellationToken(true));
        AssertFalse(entered.Task.IsCompleted);

        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var pending = route.Invoke(owner, CloudFrame(1), deadline.Token).AsTask();
        await entered.Task.WaitAsync(deadline.Token);
        fixture.Lifetime.Cancel();
        AssertFalse((await pending.WaitAsync(deadline.Token)).IsSuccess);
        AssertFalse(route.Authorize(owner));
        await fixture.Reject(checkpoint);
        AssertFalse(Directory.EnumerateFileSystemEntries(fixture.DirectoryPath).Any());
    }

    private static async ValueTask CloudSyncCheckpointCompareAndSwap()
    {
        await using var fixture = new CloudSyncOwnerFixture();
        static byte[] Record(long revision)
        {
            var bytes = new byte[136];
            BinaryPrimitives.WriteInt32LittleEndian(bytes, 1);
            SHA256.HashData("fixture-owner"u8).CopyTo(bytes, 4);
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(36), 3);
            BinaryPrimitives.WriteInt64LittleEndian(bytes.AsSpan(40), 1750000000);
            BinaryPrimitives.WriteInt64LittleEndian(bytes.AsSpan(48), revision);
            BinaryPrimitives.WriteInt64LittleEndian(bytes.AsSpan(56), 7);
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(64), 1);
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(68), 1);
            SHA256.HashData("m:Test1234"u8).CopyTo(bytes, 72);
            SHA256.HashData("p:fixture"u8).CopyTo(bytes, 104);
            return bytes;
        }
        static SidecarBinaryValue Save(byte[] before, byte[] next) => CloudFrame(6, writer =>
        {
            CloudBlob(writer, SHA256.HashData(before));
            CloudBlob(writer, next);
        });
        static byte[] Read(byte[] expected) => CloudFrame(5, writer => CloudBlob(writer, expected)).ToArray();
        var read = CloudFrame(5);
        AssertTrue((await fixture.Accept(read)).SequenceEqual(Read([])));
        byte[] first = Record(1);
        await fixture.Reject(Save([], first), new CancellationToken(true));
        AssertTrue((await fixture.Accept(Save([], first))).SequenceEqual(CloudFrame(6).ToArray()));
        await fixture.Reject(Save([], Record(2)));
        await fixture.Reject(Save(first, first[..^1]));
        foreach (int offset in new[] { 0, 36, 40, 48, 56, 64, 68 })
        {
            byte[] invalid = Record(2);
            invalid.AsSpan(offset, offset is 40 or 48 or 56 ? 8 : 4).Fill(255);
            await fixture.Reject(Save(first, invalid));
        }
        AssertTrue((await fixture.Accept(read, fixture.Bind())).SequenceEqual(Read(first)));
        var candidates = new[] { Record(2), Record(3) };
        var results = await Task.WhenAll(candidates.Select(next => Task.Run(async () =>
            await fixture.Route.Invoke(fixture.Market, Save(first, next), default))));
        AssertEqual(1, results.Count(r => r.IsSuccess));
        byte[] winner = candidates[results[0].IsSuccess ? 0 : 1];
        AssertTrue((await fixture.Accept(read, fixture.Bind())).SequenceEqual(Read(winner)));
        string file = Directory.EnumerateFiles(fixture.DirectoryPath).Single();
        AssertTrue(File.ReadAllBytes(file).SequenceEqual(winner));
        byte[] broken = winner[..^1];
        File.WriteAllBytes(file, broken);
        await fixture.Reject(read);
        await fixture.Reject(Save(broken, first));
        AssertTrue(File.ReadAllBytes(file).SequenceEqual(broken));
    }

    private static async ValueTask CloudSyncFavoritesPersistAtomically()
    {
        await using var fixture = new CloudSyncOwnerFixture();
        var rich = new ResourceProject("Tree1234", "本地标题", "仅存于本机", "作者", 120, "https://example.invalid/private")
        {
            Kind = ResourceKind.Mod,
            Sources = [new(ResourceProvider.Modrinth, "Tree1234")],
            ChineseName = "本地收藏"
        };
        await fixture.Favorites.SetAsync(new(rich, true), default);
        var first = await fixture.Favorites.ReadAsync(default);
        AssertTrue((await fixture.Accept(CloudFrame(1))).SequenceEqual(
            CloudList(1, first.Revision, (0, rich.Id, "")).ToArray()));
        var mixed = ((int)ResourceKind.ResourcePack, "Pack0001", "120001");
        var request = CloudList(3, first.Revision, mixed, (0, rich.Id, ""));
        AssertTrue((await fixture.Accept(request)).SequenceEqual(CloudFrame(3).ToArray()));
        await fixture.Reject(request);
        var saved = await fixture.Favorites.ReadAsync(default);
        AssertEqual(first.Revision + 1, saved.Revision);
        AssertEqual(2, saved.Projects.Count);
        AssertEqual(rich.Title, saved.Projects[1].Title);
        var persisted = await new ResourceFavoritesService(fixture.FavoriteFile).ReadAsync(default);
        AssertEqual(2, persisted.Projects.Count);
        AssertEqual("本地收藏", persisted.Projects[1].ChineseName);
        AssertTrue(persisted.Projects[0].Sources.SequenceEqual([
            new(ResourceProvider.Modrinth, "Pack0001"), new(ResourceProvider.CurseForge, "120001")]));
        AssertTrue((await fixture.Accept(CloudFrame(1))).SequenceEqual(
            CloudList(1, saved.Revision, mixed, (0, rich.Id, "")).ToArray()));

        byte[] stable = File.ReadAllBytes(fixture.FavoriteFile);
        await fixture.Reject(CloudList(3, saved.Revision, (99, "invalid", "")));
        await fixture.Reject(CloudList(3, saved.Revision, (0, "", "")));
        await fixture.Reject(CloudList(3, saved.Revision, (0, "../project", "")));
        await fixture.Reject(CloudList(3, saved.Revision, (0, "", "00012")));
        await fixture.Reject(CloudList(3, saved.Revision, mixed, (0, "", "120001")));
        await fixture.Reject(CloudList(3, saved.Revision), new CancellationToken(true));
        AssertTrue(stable.SequenceEqual(File.ReadAllBytes(fixture.FavoriteFile)));

        // Two writers race with the same prior revision. Only one complete list can reach disk.
        var ids = new[] { "PickOne1", "PickTwo2" };
        var writes = await Task.WhenAll(ids.Select(id => Task.Run(async () =>
            await fixture.Route.Invoke(fixture.Market, CloudList(3, saved.Revision, (0, id, "")), default))));
        AssertEqual(1, writes.Count(result => result.IsSuccess));
        string winner = ids[writes[0].IsSuccess ? 0 : 1];
        var current = await fixture.Favorites.ReadAsync(default);
        AssertEqual(saved.Revision + 1, current.Revision);
        AssertEqual(winner, current.Projects.Single().Id);
        AssertEqual(winner, (await new ResourceFavoritesService(fixture.FavoriteFile).ReadAsync(default)).Projects.Single().Id);
        await fixture.Favorites.SetAsync(new(rich, true) { ExpectedRevision = current.Revision }, default);
        await fixture.Reject(CloudList(3, current.Revision));
        var local = await fixture.Favorites.ReadAsync(default);
        AssertEqual(2, local.Projects.Count);
        await fixture.Accept(CloudList(3, local.Revision));
        AssertEqual(0, (await new ResourceFavoritesService(fixture.FavoriteFile).ReadAsync(default)).Projects.Count);
        AssertFalse(Directory.EnumerateFiles(fixture.DirectoryPath, "*.tmp").Any());
    }

    private static async ValueTask CloudSyncProfilesPreserveCredentials()
    {
        await using var fixture = new CloudSyncOwnerFixture();
        var accounts = fixture.Accounts;
        int owner = AddVerifiedFixtureOwner(accounts);
        var original = new LaunchProfile
        {
            Kind = LaunchProfileKind.ThirdParty,
            Username = "本机账号",
            Uuid = "AABBCCDD-1111-4111-8111-000000000001",
            Info = "local-only",
            AuthServer = "https://example.invalid/private",
            SkinAddress = "https://example.invalid/texture",
            AccessToken = "fixture-access",
            RefreshToken = "fixture-refresh",
            ProviderAccessToken = "fixture-provider",
            ClientToken = "fixture-client"
        };
        var created = accounts.AddProfile(original);
        AssertTrue(created.IsSuccess);
        AssertTrue(accounts.SelectProfile(created.Value) is null);
        string localId = Guid.Parse(original.Uuid).ToString("N");
        var proof = accounts.GetProfile(owner).Value!;
        long revision = fixture.Revision;
        // Byte equality includes framing. Tokens, images, server URLs and notes have no extra fields.
        AssertTrue((await fixture.Accept(CloudFrame(2))).SequenceEqual(CloudList(2, revision,
            ((int)proof.Kind, proof.Uuid, proof.Username), ((int)original.Kind, localId, original.Username)).ToArray()));
        (int Kind, string Id, string Label)[] rows =
        [
            ((int)original.Kind, localId, "远端改名"),
            ((int)LaunchProfileKind.Microsoft, "11111111111141118111111111111111", "PlayerOne"),
            ((int)LaunchProfileKind.ThirdParty, "22222222222242228222222222222222", "PlayerTwo"),
            ((int)LaunchProfileKind.Offline, "33333333333343338333333333333333", "\U00020000e\u0301"),
            ((int)LaunchProfileKind.LittleSkin, "44444444444444448444444444444444", "Little"),
            ((int)LaunchProfileKind.NCloud, "55555555555545558555555555555555", "Cloud"),
            ((int)LaunchProfileKind.Nide8, "66666666666646668666666666666666", "Nide")
        ];
        var restore = CloudList(4, revision, rows);
        await fixture.Accept(restore);
        await fixture.Reject(restore);
        AssertEqual(created.Value, accounts.SelectedIndex);
        AssertEqual(8, accounts.GetViews().Count);
        AssertTrue(fixture.Revision > revision);
        var kept = accounts.GetProfile(created.Value).Value!;
        AssertEqual(original.Username, kept.Username);
        AssertTrue(kept.AccessToken == original.AccessToken && kept.RefreshToken == original.RefreshToken &&
            kept.ProviderAccessToken == original.ProviderAccessToken && kept.ClientToken == original.ClientToken &&
            kept.AuthServer == original.AuthServer && kept.SkinAddress == original.SkinAddress);

        var resolver = new AccountLaunchIdentityResolver(accounts);
        for (int n = 1; n < rows.Length; n++)
        {
            var item = accounts.GetProfile(n + 1).Value!;
            AssertEqual(rows[n].Label, item.Username);
            AssertEqual(rows[n].Id, item.Uuid);
            AssertEqual(rows[n].Kind, (int)item.Kind);
            AssertTrue(item.AccessToken.Length == 0 && item.RefreshToken.Length == 0 && item.ClientToken.Length == 0 &&
                item.ProviderAccessToken.Length == 0 && item.AuthServer.Length == 0 && string.IsNullOrEmpty(item.SkinAddress));
            bool offline = item.Kind == LaunchProfileKind.Offline;
            AssertEqual(offline, item.OfflineCustomUuid);
            AssertEqual(offline ? "离线" : "需要重新登录", item.Info);
            var identity = await resolver.ResolveAsync(n + 1, item);
            AssertEqual(offline, identity.IsSuccess);
        }
        var restored = fixture.Port.Load().Profiles;
        AssertEqual(8, restored.Count);
        AssertEqual(rows[3].Label, restored[4].Username);
        AssertTrue(restored[created.Value].AccessToken == original.AccessToken);
        long after = fixture.Revision;
        await fixture.Accept(CloudList(4, after, rows));
        AssertEqual(after, fixture.Revision);
        AssertEqual(created.Value, accounts.SelectedIndex);
    }

    private static async ValueTask CloudSyncProfilesRejectInvalidAndUnlicensed()
    {
        await using var fixture = new CloudSyncOwnerFixture();
        var accounts = fixture.Accounts;
        const string uuid = "11111111111141118111111111111111";
        var local = ((int)LaunchProfileKind.Offline, Guid.NewGuid().ToString("N"), "Offline");
        var microsoft = ((int)LaunchProfileKind.Microsoft, uuid, "Microsoft");
        AssertEqual(-1, accounts.SelectedIndex);
        await fixture.Reject(CloudList(4, fixture.Revision, local));
        await fixture.Accept(CloudList(4, fixture.Revision, microsoft));
        AssertEqual(-1, accounts.SelectedIndex);
        AssertFalse(accounts.HasVerifiedMinecraftOwnership);
        await fixture.Reject(CloudList(4, fixture.Revision, local));
        AssertEqual(1, accounts.GetViews().Count);
        AssertFalse((await new AccountLaunchIdentityResolver(accounts).ResolveAsync(0, accounts.GetProfile(0).Value!)).IsSuccess);
        int owner = AddVerifiedFixtureOwner(accounts);
        AssertTrue(accounts.SelectProfile(owner) is null);
        long before = fixture.Revision;
        await fixture.Reject(CloudList(4, before));
        await fixture.Reject(CloudList(4, before, (99, uuid, "Invalid")));
        await fixture.Reject(CloudList(4, before, (1, Guid.Empty.ToString("N"), "Invalid")));
        await fixture.Reject(CloudList(4, before, (1, "bad-id", "Invalid")));
        foreach (string name in new[] { "", "  ", "..", "../path", "Line\nBreak", "a\u200Bb", new string('a', 33) })
            await fixture.Reject(CloudList(4, before, local, (1, uuid, name)));
        await fixture.Reject(CloudFrame(4, writer =>
        {
            writer.Write(before); writer.Write(1); writer.Write(1);
            CloudBlob(writer, Encoding.UTF8.GetBytes(uuid));
            CloudBlob(writer, [0xC3, 0x28]);
        }));
        var frame = CloudList(4, before, local);
        await fixture.Reject(new(SidecarWireCodecs.GeneratedDto, [.. frame.ToArray(), 1]));
        await fixture.Reject(frame, new CancellationToken(true));
        fixture.Port.SaveShouldThrow = true;
        await fixture.Reject(frame);
        AssertEqual(before, fixture.Revision);
        AssertEqual(2, fixture.Port.Load().Profiles.Count);
        AssertEqual(owner, accounts.SelectedIndex);
        fixture.Port.SaveShouldThrow = false;
        await fixture.Accept(frame);
        AssertEqual(3, fixture.Port.Load().Profiles.Count);
    }

#if !NEXA_NATIVE_SERVICES
    private sealed class NoCloudCatalogTraffic : IResourceCatalogSource
    {
        public Task<ResourceSearchResult> SearchAsync(ResourceSearchQuery query, CancellationToken token) =>
            throw new InvalidOperationException("A local restore must not contact the catalog.");
        public Task<ResourceDetail> DetailAsync(ResourceDetailQuery query, CancellationToken token) =>
            throw new InvalidOperationException("A local restore must not contact the catalog.");
    }
#endif

    private static async ValueTask CloudSyncRejectsSensitiveAndCorruptSources()
    {
        await using var fixture = new CloudSyncOwnerFixture();
        var owner = fixture.Market;
#if NEXA_NATIVE_SERVICES
        var route = fixture.Route;
#else
        // Exercise the same query/restore binding as Desktop, with no HTTP source.
        using var catalog = Nexa.Services.Composition.ResourceCatalogRuntimeComposer.Compose(
            new NoCloudCatalogTraffic(), favoritesPath: fixture.FavoriteFile);
        var sync = new SidecarCloudSync(caller => caller == owner ? fixture.Lifetime.Token : null, fixture.DirectoryPath);
        sync.Bind(catalog, fixture.Store, fixture.Accounts.RestoreCloudProfilesAsync);
        var route = sync.Route;
#endif
        var created = fixture.Accounts.AddProfile(new()
        {
            Kind = LaunchProfileKind.Microsoft,
            Username = "https://login.invalid/demo",
            Uuid = Guid.NewGuid().ToString("N")
        });
        AssertTrue(created.IsSuccess);
        var denied = await route.Invoke(owner, CloudFrame(2), default);
        AssertFalse(denied.IsSuccess);
        AssertFalse(denied.Error!.Message.Contains("login.invalid", StringComparison.Ordinal));
        AssertEqual(1, fixture.Accounts.GetViews().Count);

        // A broken disk snapshot must not be interpreted as an empty list or silently overwritten.
        File.WriteAllText(fixture.FavoriteFile, "[");
        AssertFalse((await route.Invoke(owner, CloudFrame(1), default)).IsSuccess);
        AssertFalse((await route.Invoke(owner, CloudList(3, 0), default)).IsSuccess);
        AssertEqual("[", File.ReadAllText(fixture.FavoriteFile));
    }
}

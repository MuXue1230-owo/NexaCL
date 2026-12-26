using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Nexa.Services.Accounts;
using Nexa.Services.Composition;
using Nexa.Services.Foundation;
using Nexa.Services.Minecraft;
using Nexa.Services.Minecraft.Java;
using Nexa.Services.Minecraft.Launch;
using Nexa.Services.Minecraft.Libraries;
using Nexa.Services.Minecraft.Process;
using Nexa.Services.Settings;

namespace Nexa.Services.Tests;

internal static partial class Program
{
    private static async ValueTask WardrobeOfflineUnicodeLaunch()
    {
        using SchedulingClock clock = new();
        using PreparationHttp handler = new(stallBody: false);
        using HttpClient http = new(handler);
        var accounts = CreatePreparationAccounts();
        AddVerifiedFixtureOwner(accounts);
        using var onboarding = CreatePreparationService(clock, accounts, http);
        string root = CreateTempDirectory();
        try
        {
            string skin = Path.Combine(root, "游戏 皮肤.png"), cape = Path.Combine(root, "披风.png");
            await File.WriteAllBytesAsync(skin, WardrobeCreatePng());
            await File.WriteAllBytesAsync(cape, WardrobeCreatePng(height: 32));
            foreach (string name in new[] { "小明_玩家", "한글_Ω12", "𠀀玩家", "甲乙丙丁甲乙丙丁甲乙丙丁甲乙丙丁" })
            {
                AssertTrue(onboarding.Start(new(AccountLoginProvider.Offline, name,
                    offlineSkinPath: skin, offlineCapePath: cape, offlineSlim: true)).IsSuccess);
                await onboarding.WhenIdle.WaitAsync(TimeSpan.FromSeconds(5));
                AssertEqual(AccountLoginPhase.Completed, PreparationSnapshot(accounts).Phase);
                var profile = accounts.GetProfile(accounts.SelectedIndex).Value!;
                var result = await new AccountLaunchIdentityResolver(accounts).ResolveAsync(accounts.SelectedIndex, profile);
                AssertTrue(result.IsSuccess);
                AssertEqual(name, result.Value.PlayerName);
                AssertEqual(MinecraftOfflineIdentity.UuidFromName(name), result.Value.PlayerUuid);
                AssertEqual("0", result.Value.AccessToken);
                AssertTrue(result.Value.OfflineSlim && result.Value.OfflineSkinPng.Length > 0 && result.Value.OfflineCapePng.Length > 0);
            }
            int count = accounts.GetViews().Count;
            foreach (string invalid in new[] { " ", "小 明", "玩家\u0001", "小/明", "游戏\u202E", "甲乙丙丁甲乙丙丁甲乙丙丁甲乙丙丁戊" })
            {
                AssertTrue(onboarding.Start(new(AccountLoginProvider.Offline, invalid)).IsSuccess);
                await onboarding.WhenIdle.WaitAsync(TimeSpan.FromSeconds(5));
                AssertEqual(AccountLoginPhase.Failed, PreparationSnapshot(accounts).Phase);
            }
            AssertEqual(count, accounts.GetViews().Count);
            AssertEqual(0, handler.Requests);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    private static async ValueTask WardrobeOfflineEdits()
    {
        string root = CreateTempDirectory();
        try
        {
            var accounts = WardrobeAccounts();
            const string player = "本地_玩家";
            AssertTrue(AddFixtureProfile(accounts, new LaunchProfile
            { Kind = LaunchProfileKind.Offline, Username = player, Uuid = MinecraftOfflineIdentity.UuidFromName(player) }).IsSuccess);
            AssertTrue(AddFixtureProfile(accounts, WardrobeMicrosoft()).IsSuccess);
            AssertTrue(accounts.SelectProfile(0) is null);
            using var handler = new ParityWardrobeHttp();
            using var http = new HttpClient(handler);
            using var skins = new AccountSkinService(accounts, http);
            var history = new WardrobeHistoryStore(root);
            await history.RecordAsync([new("other", "Foreign", AccountWardrobeTextureKind.Cape,
                "https://textures.minecraft.net/foreign", false, DateTimeOffset.UtcNow)], default);
            var wardrobe = new AccountWardrobeService(accounts, http, skins, history);
            var initial = (await wardrobe.ReadAsync(new())).Value!;
            AssertFalse(initial.CanUploadSkin); AssertFalse(initial.CanChooseCape);
            AssertEqual(0, initial.Skins.Count + initial.CapeCards.Count);
            AssertFalse((await wardrobe.ApplyPublicAsync(new(initial.Identity, "littleskin", 42, AccountWardrobeTextureKind.Skin))).IsSuccess);
            AssertFalse((await wardrobe.ReadTextureAsync(new(initial.Identity, SiteId: "littleskin", TextureId: 42))).IsSuccess);

            string file = Path.Combine(root, "本地 皮肤.png");
            byte[] skin = WardrobeCreatePng(), cape = WardrobeCreatePng(height: 32);
            await File.WriteAllBytesAsync(file, skin);
            var preview = await wardrobe.PreviewOfflineAsync(new(initial.Identity, file, AccountWardrobeTextureKind.Skin, true));
            AssertTrue(preview.IsSuccess);
            AssertFalse((await wardrobe.PreviewOfflineAsync(new(initial.Identity, file, AccountWardrobeTextureKind.Cape, false))).IsSuccess);
            AssertFalse((await wardrobe.PreviewOfflineAsync(new(initial.Identity, "https://example.invalid/remote.png", AccountWardrobeTextureKind.Skin, false))).IsSuccess);
            await File.WriteAllBytesAsync(file, [1, 2, 3]);
            AssertFalse((await wardrobe.PreviewOfflineAsync(new(initial.Identity, file, AccountWardrobeTextureKind.Skin, false))).IsSuccess);
            byte[] selected = preview.Value.Image.Bytes.ToArray();
            AssertTrue(wardrobe.SetOffline(new(initial.Identity, AccountWardrobeTextureKind.Skin, selected, true)).IsSuccess);
            Array.Clear(selected);
            AssertFalse(wardrobe.SetOffline(new(initial.Identity, AccountWardrobeTextureKind.Cape, cape, false)).IsSuccess);
            var withSkin = (await wardrobe.ReadAsync(new())).Value!;
            AssertTrue(withSkin.Current!.Skin!.Bytes.Span.SequenceEqual(skin));
            AssertFalse(wardrobe.SetOffline(new(withSkin.Identity, AccountWardrobeTextureKind.Cape, [1, 2, 3], false)).IsSuccess);
            AssertFalse(wardrobe.SetOffline(new(withSkin.Identity, AccountWardrobeTextureKind.Cape, cape, true)).IsSuccess);
            AssertFalse(wardrobe.SetOffline(new(withSkin.Identity, AccountWardrobeTextureKind.Cape, cape, false), new(true)).IsSuccess);
            AssertTrue(wardrobe.SetOffline(new(withSkin.Identity, AccountWardrobeTextureKind.Cape, cape, false)).IsSuccess);
            var both = (await wardrobe.ReadAsync(new())).Value!;
            AssertTrue(both.Current!.Cape!.Bytes.Span.SequenceEqual(cape));
            var profile = accounts.GetProfile(0).Value!;
            AssertTrue(profile.OfflineSlim && profile.OfflineCapePng.SequenceEqual(cape) && profile.OfflineSkinPng.SequenceEqual(skin));
            var launch = (await new AccountLaunchIdentityResolver(accounts).ResolveAsync(0, profile)).Value!;
            await AssertOfflineTexturesServeOnlyLocalIdentity(launch);

            AssertTrue(wardrobe.SetOffline(new(both.Identity, AccountWardrobeTextureKind.Cape, [], false)).IsSuccess);
            var cleared = (await wardrobe.ReadAsync(new())).Value!;
            AssertTrue(cleared.Current!.Cape is null && cleared.Current.Skin is not null);
            AssertTrue(wardrobe.SetOffline(new(cleared.Identity, AccountWardrobeTextureKind.Skin, [], false)).IsSuccess);
            AssertTrue(accounts.GetProfile(0).Value!.OfflineSkinPng.Length == 0);
            AssertTrue(accounts.SelectProfile(1) is null);
            var online = accounts.CaptureActiveWardrobe().Value!;
            AssertFalse(wardrobe.SetOffline(new(online.Identity, AccountWardrobeTextureKind.Skin, skin, false)).IsSuccess);
            AssertFalse((await wardrobe.PreviewOfflineAsync(new(online.Identity, file, AccountWardrobeTextureKind.Skin, false))).IsSuccess);
            AssertEqual(0, handler.Requests.Length);
            AssertEqual(1, (await history.LoadAsync(default)).Count);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    private sealed class WardrobeLocalInjector : IAuthlibInjectorProvider
    {
        public int Requests { get; private set; }
        public Task<string> EnsureAsync(string minecraftRoot, CancellationToken cancellationToken = default)
        {
            Requests++;
            return Task.FromResult(Path.Combine(minecraftRoot, "本地材质", "agent.jar"));
        }
    }

    private static async ValueTask WardrobeOfflineLaunchPlan()
    {
        string temp = CreateTempDirectory(), root = Path.Combine(temp, "我的 游戏");
        try
        {
            const string player = "小明_玩家";
            const string game = "中文实例";
            string instance = CreateVersionDirectory(root, game, new JsonObject
            {
                ["id"] = "1.20.1",
                ["type"] = "release",
                ["mainClass"] = "fixture.Main",
                ["javaVersion"] = new JsonObject { ["majorVersion"] = 17, ["component"] = "java-runtime-gamma" },
                ["libraries"] = new JsonArray(),
                ["minecraftArguments"] = "--username ${auth_player_name}"
            });
            using (var jar = System.IO.Compression.ZipFile.Open(Path.Combine(instance, "1.20.1.jar"), System.IO.Compression.ZipArchiveMode.Create))
                jar.CreateEntry("META-INF/MANIFEST.MF");
            string home = Path.Combine(root, "Java 运行时");
            string java = Path.Combine(home, "bin", OperatingSystem.IsWindows() ? "java.exe" : "java");
            Directory.CreateDirectory(Path.GetDirectoryName(java)!);
            await File.WriteAllBytesAsync(java, [0]);
            var store = new MinecraftInstanceMetadataStore();
            await store.SaveAsync(instance, new MinecraftInstanceMetadata
            {
                SelectedJavaPath = java,
                JavaSelectionMode = 2,
                InstanceIsolation = true,
                JvmArguments = "-D测试=中文实例",
                GameArguments = "--说明 \"中文 游戏参数\""
            });
            var host = FoundationComposer.Compose(new InMemorySettingsPort(), LauncherDefaults.CreateSchema(),
                new LaunchProfileFilePort(Path.Combine(root, "profiles.json")));
            AssertTrue(AddFixtureProfile(host.Accounts, new LaunchProfile
            {
                Username = player,
                Uuid = MinecraftOfflineIdentity.UuidFromName(player),
                Kind = LaunchProfileKind.Offline,
                OfflineSkinPng = WardrobeCreatePng(),
                OfflineCapePng = WardrobeCreatePng(height: 32)
            }).IsSuccess);
            AssertTrue(AddFixtureProfile(host.Accounts, new LaunchProfile
            {
                Username = "NoTexture",
                Uuid = MinecraftOfflineIdentity.UuidFromName("NoTexture"),
                Kind = LaunchProfileKind.Offline
            }).IsSuccess);
            var injector = new WardrobeLocalInjector();
            JavaRuntimeCandidate candidate = new(new JavaInstallation(home, java, null, new Version(17, 0, 10),
                JavaBrand.EclipseTemurin, JavaArchitecture.X64, is64Bit: true, isJre: false));
            await using var processes = new MinecraftProcessService(hostStore: host.StateStore);
            using var coordinator = new MinecraftLaunchCoordinator(root, Path.Combine(root, "runtime"),
                new MinecraftInstanceDiscovery(versionDiscovery: new MinecraftVersionDiscovery(), metadataStore: store),
                host.Accounts, host.Settings, new JavaSelectionService(new InMemoryJavaLocator([candidate])),
                new NeverJavaInstaller(), new MinecraftLaunchExecutor(processes),
                new MinecraftLaunchPlatform(MinecraftLibraryOperatingSystem.Win32, "10.0.26100", true, false),
                authlib: injector, settingsPolicy: host.SettingsPolicy);
            var preparation = await coordinator.PrepareAsync(game, 0);
            if (!preparation.IsSuccess) throw new InvalidOperationException(preparation.Error?.Message);
            var request = preparation.Value.Request;
            AssertEqual(player, request.PlayerName);
            AssertTrue(request.AuthlibServer is not null && new Uri(request.AuthlibServer).IsLoopback);
            AssertTrue(request.AuthlibPrefetchedMetadata?.Contains("127.0.0.1", StringComparison.Ordinal) == true);
            var plan = MinecraftLaunchPlanner.CreatePlan(request);
            AssertTrue(plan.Arguments.Contains("-javaagent:" + request.AuthlibInjectorPath + "=" + request.AuthlibServer));
            AssertTrue(plan.Arguments.Contains("-D测试=中文实例") && plan.Arguments.Contains("中文 游戏参数"));
            AssertTrue(plan.Arguments.Contains(player));
            using var client = new HttpClient(new HttpClientHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(5) };
            using var profile = JsonDocument.Parse(await client.GetByteArrayAsync(request.AuthlibServer +
                "sessionserver/session/minecraft/profile/" + request.PlayerUuid + "?unsigned=false"));
            AssertEqual(player, profile.RootElement.GetProperty("name").GetString()!);
            var plain = (await coordinator.PrepareAsync(game, 1)).Value.Request;
            AssertTrue(plain.AuthlibInjectorPath is null && plain.AuthlibServer is null && plain.AuthlibPrefetchedMetadata is null);
            AssertFalse(MinecraftLaunchPlanner.CreatePlan(plain).Arguments.Any(a => a.StartsWith("-javaagent:", StringComparison.Ordinal)));
            AssertEqual(1, injector.Requests);
        }
        finally { Directory.Delete(temp, recursive: true); }
    }

    private static async Task AssertOfflineTexturesServeOnlyLocalIdentity(MinecraftLaunchIdentity identity)
    {
        using var server = new OfflineTextureServer();
        foreach (var invalid in new[] { identity with { AccessToken = "private" },
            identity with { Mode = MinecraftLaunchIdentityMode.Microsoft },
            identity with { AuthServer = "https://example.invalid" },
            identity with { OfflineSkinPng = [], OfflineCapePng = [] } })
        {
            try { server.Register(invalid); throw new InvalidOperationException("A non-local identity was registered."); }
            catch (InvalidDataException) { }
        }
        var local = server.Register(identity);
        AssertTrue(new Uri(local.Server).IsLoopback);
        using var client = new HttpClient(new HttpClientHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(5) };
        string profilePath = local.Server + "sessionserver/session/minecraft/profile/";
        using var profile = JsonDocument.Parse(await client.GetByteArrayAsync(profilePath + identity.PlayerUuid));
        AssertEqual(identity.PlayerName, profile.RootElement.GetProperty("name").GetString()!);
        string value = profile.RootElement.GetProperty("properties")[0].GetProperty("value").GetString()!;
        using var property = JsonDocument.Parse(Convert.FromBase64String(value));
        foreach (var (slot, expected) in new[] { ("SKIN", identity.OfflineSkinPng), ("CAPE", identity.OfflineCapePng) })
        {
            string url = property.RootElement.GetProperty("textures").GetProperty(slot).GetProperty("url").GetString()!;
            AssertTrue(url.StartsWith(local.Server + "textures/", StringComparison.Ordinal));
            AssertTrue((await client.GetByteArrayAsync(url)).SequenceEqual(expected));
        }
        using var other = await client.GetAsync(profilePath + new string('a', 32));
        AssertEqual(HttpStatusCode.NotFound, other.StatusCode);
        using var auth = await client.PostAsync(local.Server + "authserver/authenticate", null);
        AssertEqual(HttpStatusCode.NotFound, auth.StatusCode);
    }

    private static async ValueTask WardrobeLittleSkinClosetOnly()
    {
        var accounts = WardrobeAccounts();
        AssertTrue(AddFixtureProfile(accounts, ParityLittleSkin()).IsSuccess);
        AssertTrue(AddFixtureProfile(accounts, WardrobeMicrosoft("Bob")).IsSuccess);
        AssertTrue(accounts.SelectProfile(0) is null);
        using var handler = new ParityWardrobeHttp { SessionTextures = true, ClosetInventory = true };
        using var http = new HttpClient(handler);
        using var skins = new AccountSkinService(accounts, http);
        var history = new WardrobeHistoryStore();
        await history.RecordAsync([new("other", "Foreign", AccountWardrobeTextureKind.Skin,
            "https://textures.minecraft.net/foreign", false, DateTimeOffset.UtcNow)], default);
        var wardrobe = new AccountWardrobeService(accounts, http, skins, history, littleSkin: new LittleSkinOAuthService(http));
        var result = await wardrobe.ReadAsync(new());
        AssertTrue(result.IsSuccess);
        var snapshot = result.Value!;
        var skin = snapshot.Skins.Single();
        var cape = snapshot.CapeCards.Single();
        AssertTrue(skin.IsActive && skin.TextureId == 11 && skin.Appearance.IsSlim && !skin.CanApply);
        AssertTrue(cape.IsActive && cape.TextureId == 22 && !cape.CanApply && cape.Appearance.Skin is null && cape.Appearance.SkinAddress is null);
        AssertEqual(skin.Appearance.SkinAddress!, snapshot.Current!.SkinAddress!);
        AssertEqual(cape.Appearance.CapeAddress!, snapshot.Current.CapeAddress!);
        AssertFalse(handler.Requests.Any(request => request.Uri.AbsolutePath.Contains("1123456789", StringComparison.Ordinal)));
    }
}

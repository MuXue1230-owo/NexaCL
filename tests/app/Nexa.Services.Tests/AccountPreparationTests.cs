using System.Net;
using Nexa.Services.Accounts;
using Nexa.Services.Minecraft.Launch;
using Nexa.Xsr.State;

namespace Nexa.Services.Tests;

internal static partial class Program
{
    private static async ValueTask AccountPreparationBoundsStalledResponseBodies()
    {
        foreach (AccountLoginProvider provider in new[] { AccountLoginProvider.Microsoft, AccountLoginProvider.LittleSkin, AccountLoginProvider.ThirdParty })
        {
            using SchedulingClock clock = new();
            using PreparationHttp handler = new(stallBody: true);
            using HttpClient http = new(handler) { Timeout = Timeout.InfiniteTimeSpan };
            AccountService accounts = CreatePreparationAccounts();
            AddVerifiedFixtureOwner(accounts);
            using AccountOnboardingService service = CreatePreparationService(clock, accounts, http);
            AssertTrue(service.Start(PreparationCommand(provider)).IsSuccess);
            await handler.BodyStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            AssertEqual(AccountLoginPhase.Starting, PreparationSnapshot(accounts).Phase);
            clock.Advance(TimeSpan.FromSeconds(30));
            await service.WhenIdle.WaitAsync(TimeSpan.FromSeconds(5));
            AccountLoginSnapshot snapshot = PreparationSnapshot(accounts);
            AssertEqual(AccountLoginPhase.Failed, snapshot.Phase);
            AssertTrue(snapshot.Message.Contains("超时", StringComparison.Ordinal));
            AssertFalse(snapshot.IsBusy);
            AssertEqual(1, accounts.GetViews().Count);
            AssertEqual(0, clock.ActiveTimers);
            AssertTrue(service.Start(new(AccountLoginProvider.Offline, "Recovered")).IsSuccess);
            await service.WhenIdle.WaitAsync(TimeSpan.FromSeconds(5));
            AssertEqual(AccountLoginPhase.Completed, PreparationSnapshot(accounts).Phase);
        }
    }

    private static async ValueTask AccountPreparationCancellationAndReplacementDoNotWaitForTransport()
    {
        foreach (AccountLoginProvider provider in new[] { AccountLoginProvider.Microsoft, AccountLoginProvider.LittleSkin, AccountLoginProvider.ThirdParty })
            foreach (bool replace in new[] { false, true })
            {
                using SchedulingClock clock = new();
                using PreparationHttp handler = new(stallBody: false);
                using HttpClient http = new(handler) { Timeout = Timeout.InfiniteTimeSpan };
                AccountService accounts = CreatePreparationAccounts();
                AddVerifiedFixtureOwner(accounts);
                using AccountOnboardingService service = CreatePreparationService(clock, accounts, http);
                service.Start(PreparationCommand(provider));
                await handler.HeadersStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
                Task old = service.WhenIdle;
                if (replace) service.Start(new(AccountLoginProvider.Offline, "Newer"));
                else service.Cancel(PreparationSnapshot(accounts).Generation);
                await old.WaitAsync(TimeSpan.FromSeconds(5));
                await service.WhenIdle.WaitAsync(TimeSpan.FromSeconds(5));
                AssertEqual(replace ? AccountLoginPhase.Completed : AccountLoginPhase.Cancelled, PreparationSnapshot(accounts).Phase);
                long generation = PreparationSnapshot(accounts).Generation;
                // This transport deliberately ignores cancellation. Its eventual response is not
                // permission to reopen authorization or replace the newer offline profile.
                handler.Headers.SetResult(new(HttpStatusCode.OK) { Content = new StringContent("{}") });
                await handler.Returned.Task.WaitAsync(TimeSpan.FromSeconds(5));
                AssertEqual(generation, PreparationSnapshot(accounts).Generation);
                AssertEqual(replace ? 2 : 1, accounts.GetViews().Count);
                if (replace) AssertEqual("Newer", accounts.GetProfile(accounts.SelectedIndex).Value!.Username);
                AssertEqual(0, clock.ActiveTimers);
            }
    }

    private static async ValueTask AccountPreparationUsesLocalOwnershipAfterRestart()
    {
        using SchedulingClock clock = new();
        using PreparationHttp handler = new(stallBody: false);
        using HttpClient http = new(handler);
        string directory = CreateTempDirectory();
        PreparationMicrosoft microsoft = new();
        try
        {
            var cipher = new TestAccountProtector();
            string path = Path.Combine(directory, "profiles");
            AccountService Restart() => CreatePreparationAccounts(new ProtectedLaunchProfilePort(path, cipher));
            var owner = SampleProfile("Owner", "expired-access") with { Uuid = Guid.NewGuid().ToString("N"), RefreshToken = "refresh" };
            // Upgrade an old, already encrypted roster with no local ownership index.
            using (var old = new ProtectedLaunchProfilePort(path, cipher)) old.Save(new() { Profiles = [owner] });
            var existing = File.ReadAllBytes(path);
            await using (var accounts = Restart())
            {
                AssertTrue(accounts.HasVerifiedMinecraftOwnership);
                AssertTrue(existing.SequenceEqual(File.ReadAllBytes(path)));
                using var service = CreatePreparationService(clock, accounts, http, microsoft);
                AssertTrue(service.Start(new(AccountLoginProvider.Offline, "Offline")).IsSuccess);
                await service.WhenIdle.WaitAsync(TimeSpan.FromSeconds(5));
                AssertEqual(AccountLoginPhase.Completed, PreparationSnapshot(accounts).Phase);
                AssertEqual("expired-access", accounts.GetProfile(0).Value!.AccessToken);
                AssertEqual(1, accounts.SelectedIndex);
                var result = await new AccountLaunchIdentityResolver(accounts, microsoft, "fixture")
                    .ResolveAsync(1, accounts.GetProfile(1).Value!);
                AssertTrue(result.IsSuccess);
                AssertEqual(MinecraftLaunchIdentityMode.Offline, result.Value!.Mode);
            }
            await using (var accounts = Restart())
            {
                accounts.ConfigureRegionalPolicy(new("US"));
                AssertTrue(accounts.HasVerifiedMinecraftOwnership);
                string source = Path.Combine(directory, "legacy.json");
                new LaunchProfileFilePort(source).Save(new() { Profiles = [new() { Username = "Other", Kind = LaunchProfileKind.Offline }] });
                using var service = CreatePreparationService(clock, accounts, http, microsoft);
                AssertTrue(service.Import(new(source)).IsSuccess);
                await service.WhenIdle.WaitAsync(TimeSpan.FromSeconds(5));
                AssertEqual(AccountLoginPhase.Completed, PreparationSnapshot(accounts).Phase);
                AssertEqual(3, accounts.GetViews().Count);
                AssertTrue(accounts.RemoveProfile(0).IsSuccess);
                AssertFalse(accounts.HasVerifiedMinecraftOwnership);
            }
            await using var removed = Restart();
            AssertFalse(removed.HasVerifiedMinecraftOwnership);
            AssertFalse(microsoft.AuthorizationStarted.Task.IsCompleted);
            AssertEqual(0, microsoft.RefreshCount);
            AssertEqual(0, handler.Requests);
        }
        finally { Directory.Delete(directory, true); }
    }

    private static async ValueTask AccountPreparationRejectsUntrustedOwnership()
    {
        string directory = CreateTempDirectory();
        try
        {
            string path = Path.Combine(directory, "profiles");
            var cipher = new TestAccountProtector();
            AccountService Restart() => CreatePreparationAccounts(new ProtectedLaunchProfilePort(path, cipher));
            var owner = SampleProfile("Owner", "access") with { Uuid = Guid.NewGuid().ToString("N"), RefreshToken = "refresh" };
            using (var old = new ProtectedLaunchProfilePort(path, cipher))
                old.Save(new()
                {
                    Profiles = [owner with { Uuid = "bad" }, owner with { AccessToken = "", RefreshToken = "" },
                    owner with { Kind = LaunchProfileKind.ThirdParty }]
                });
            await using (var invalid = Restart()) AssertFalse(invalid.HasVerifiedMinecraftOwnership);
            // Plaintext cannot nominate a row as verified, even through migration.
            new LaunchProfileFilePort(path).Save(new() { Profiles = [owner], VerifiedMicrosoftProfiles = [0] });
            await using (var imported = Restart())
            {
                AssertFalse(imported.HasVerifiedMinecraftOwnership);
                AssertTrue(imported.ImportProfiles([owner with { Uuid = Guid.NewGuid().ToString("N") }]).IsSuccess);
            }
            using SchedulingClock clock = new();
            using PreparationHttp handler = new(stallBody: false);
            using HttpClient http = new(handler);
            PreparationMicrosoft microsoft = new();
            await using (var accounts = Restart())
            {
                AssertFalse(accounts.HasVerifiedMinecraftOwnership);
                using var service = CreatePreparationService(clock, accounts, http, microsoft);
                AssertTrue(service.Start(new(AccountLoginProvider.Offline, "Offline")).IsSuccess);
                await service.WhenIdle.WaitAsync(TimeSpan.FromSeconds(5));
                AssertEqual(AccountLoginPhase.Failed, PreparationSnapshot(accounts).Phase);
                AssertTrue(PreparationSnapshot(accounts).Message.Contains("Microsoft", StringComparison.Ordinal));
                AssertEqual(0, microsoft.RefreshCount);
                microsoft.Authorized.SetResult(new(owner.Username, owner.Uuid, "new", "new-refresh", null, true));
                AssertTrue(service.Start(new(AccountLoginProvider.Microsoft)).IsSuccess);
                await service.WhenIdle.WaitAsync(TimeSpan.FromSeconds(5));
                AssertTrue(microsoft.AuthorizationStarted.Task.IsCompleted);
                AssertTrue(accounts.HasVerifiedMinecraftOwnership);
            }
            await using (var accounts = Restart())
            {
                AssertTrue(accounts.HasVerifiedMinecraftOwnership);
                var revision = accounts.StateStore.ReadCollection<LaunchProfileView>(accounts.StateStore.Resolve(AccountService.ProfilesKey)).Revision;
                AssertTrue(accounts.SignOut(0, revision).IsSuccess);
                AssertFalse(accounts.HasVerifiedMinecraftOwnership);
            }
            await using var signedOut = Restart();
            AssertFalse(signedOut.HasVerifiedMinecraftOwnership);
            AssertEqual(0, handler.Requests);
        }
        finally { Directory.Delete(directory, true); }
    }

    private static async ValueTask AccountPreparationBudgetEndsBeforeUserAuthorization()
    {
        using SchedulingClock clock = new();
        using PreparationHttp handler = new(stallBody: false);
        using HttpClient http = new(handler);
        AccountService accounts = CreatePreparationAccounts();
        PreparationMicrosoft microsoft = new();
        using AccountOnboardingService service = CreatePreparationService(clock, accounts, http, microsoft);
        service.Start(new(AccountLoginProvider.Microsoft));
        await microsoft.AuthorizationStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        AssertEqual(AccountLoginPhase.AwaitingAuthorization, PreparationSnapshot(accounts).Phase);
        AssertEqual(0, clock.ActiveTimers);
        clock.Advance(TimeSpan.FromMinutes(2));
        AssertEqual(AccountLoginPhase.AwaitingAuthorization, PreparationSnapshot(accounts).Phase);
        microsoft.Authorized.SetResult(new("Online", "online-uuid", "PRIVATE-ACCESS", "PRIVATE-REFRESH", null, true));
        await service.WhenIdle.WaitAsync(TimeSpan.FromSeconds(5));
        AssertEqual(AccountLoginPhase.Completed, PreparationSnapshot(accounts).Phase);
    }

    private static AccountService CreatePreparationAccounts(ILaunchProfilePort? port = null)
    {
        XsrStateStoreBuilder builder = new();
        AccountService.DeclareState(builder);
        AccountOnboardingState.DeclareState(builder);
        return new(builder.Build(), port ?? new ThrowingProfilePort(), null, new("CN"));
    }

    private static AccountOnboardingService CreatePreparationService(SchedulingClock clock, AccountService accounts,
        HttpClient http, IMicrosoftMinecraftAuthService? microsoft = null) =>
        new(clock, accounts, microsoft ?? new MicrosoftMinecraftAuthService(http), new LittleSkinOAuthService(http),
            new(http), new("fixture", LittleSkinConfig()), imports: new LegacyProfileImport(() => []));

    private static AccountLoginStartCommand PreparationCommand(AccountLoginProvider provider) =>
        new(provider, "Fixture", "https://auth.example", "PRIVATE-PASSWORD");

    private static AccountLoginSnapshot PreparationSnapshot(AccountService accounts) =>
        accounts.StateStore.Read<AccountLoginSnapshot>(accounts.StateStore.Resolve(AccountOnboardingState.Login)).Value!;

    private sealed class PreparationHttp(bool stallBody) : HttpMessageHandler
    {
        public int Requests;
        public TaskCompletionSource HeadersStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource BodyStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Returned { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<HttpResponseMessage> Headers { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref Requests);
            HeadersStarted.TrySetResult();
            if (stallBody) return new(HttpStatusCode.OK) { Content = new StreamContent(new PreparationBody(BodyStarted)) };
            HttpResponseMessage response = await Headers.Task;
            Returned.TrySetResult();
            return response;
        }
    }

    private sealed class PreparationBody(TaskCompletionSource started) : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            started.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return 0;
        }
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class PreparationMicrosoft : IMicrosoftMinecraftAuthService
    {
        public int RefreshCount;
        public TaskCompletionSource AuthorizationStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<MicrosoftMinecraftLoginResult> Authorized { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<MicrosoftDeviceCodeInfo> RequestDeviceCodeAsync(string clientId, CancellationToken cancellationToken = default) =>
            Task.FromResult(new MicrosoftDeviceCodeInfo("PRIVATE-DEVICE", "PUBLIC-CODE", "https://www.microsoft.com/link", null,
                "", TimeSpan.FromMinutes(5), TimeSpan.FromSeconds(1)));
        public Task<MicrosoftMinecraftLoginResult> CompleteDeviceLoginAsync(string clientId, MicrosoftDeviceCodeInfo deviceCode,
            IProgress<double>? progress = null, CancellationToken cancellationToken = default)
        { AuthorizationStarted.TrySetResult(); return Authorized.Task; }
        public Task<MicrosoftMinecraftLoginResult> RefreshAsync(string clientId, string refreshToken, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref RefreshCount);
            throw new InvalidOperationException("Local account creation must not refresh Microsoft credentials.");
        }
    }
}

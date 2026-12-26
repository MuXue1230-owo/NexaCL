using System.Net;
using Nexa.Services.Downloads;
using Nexa.Services.Network;
using Nexa.Services.Scheduling;
using Nexa.Xsr.State;

namespace Nexa.Services.Tests;

internal static partial class Program
{
    private static async ValueTask NetworkProvidersRejectDisabledRequestsAndTraceWithoutSecrets()
    {
        var policy = new NetworkPreferences
        {
            ModrinthProviderEnabled = false,
            OfficialProviderEnabled = false,
            CurseForgeProviderEnabled = false,
            MirrorProviderEnabled = false,
            TraceEnabled = true
        };
        int actualRequests = 0, factories = 0;
        using var pool = new NetworkHttpClientPool(() => policy, (_, _) =>
        {
            factories++;
            return new NetworkDnsTestHandler(_ => { actualRequests++; return new(HttpStatusCode.OK) { Content = new StringContent("ok") }; });
        });
        using var client = pool.CreateClient();
        foreach (string host in new[] { "api.modrinth.com", "api.curseforge.com", "piston-data.mojang.com", "bmclapi2.bangbang93.com" })
        {
            bool rejected = false;
            try { using var response = await client.GetAsync("https://" + host + "/private?token=secret"); }
            catch (HttpRequestException) { rejected = true; }
            AssertTrue(rejected);
        }
        AssertEqual(0, actualRequests);
        foreach (string host in new[] { "api.minecraftservices.com", "login.microsoftonline.com", "updates.nexacl.org", "api.modrinth.com.attacker.test" })
            using (var response = await client.GetAsync("https://" + host + "/private?token=secret")) AssertEqual(HttpStatusCode.OK, response.StatusCode);
        AssertEqual(4, actualRequests);
        AssertTrue(pool.TraceSnapshot().All(trace => !trace.ToString().Contains("secret", StringComparison.Ordinal)
            && !trace.ToString().Contains("/private", StringComparison.Ordinal)));
        policy = policy with { ModrinthProviderEnabled = true };
        const string gateway = "https://api.pcln.top/v2/launcher/resources/";
        foreach (string path in new[] { "pack-files", "search", "search?source=all", "search?source=curseforge",
            "version?source=curseforge&id=1&version=2", "detail?modrinth=ABC&curseforge=1", "detail?%63urseforge=1" })
            AssertFalse(NetworkProviderAdmission.IsAllowed(policy, new Uri(gateway + path)));
        foreach (var path in new[] { "search?source=modrinth&q=curseforge", "detail?modrinth=ABC", "version?source=modrinth&version=V1&id=ABC",
            "translation?source=modrinth&id=ABC&originalHash=test", "search?lang=zh-Hans&source=modrinth&translate=0&kind=mod&tag=&order=relevance&page=0&game=1.21.1&loader=fabric&q=sodium" })
        {
            AssertTrue(NetworkProviderAdmission.IsAllowed(policy, new Uri(gateway + path)));
            using var reply = await client.GetAsync(gateway + path);
            AssertEqual(HttpStatusCode.OK, reply.StatusCode);
        }
        AssertEqual(9, actualRequests);
        foreach (string path in new[] { "search?source=modrinth&source=curseforge", "detail?modrinth=ABC&%63urseforge=1",
            "search?source=modrinth&%73ource=all", "version?source=modrinth&curseforge=1", "search?source=modrinth&url=external",
            "pack-files?source=modrinth", "detail?modrinth=ABC%2Fdef", "search?source=modrinth#fragment" })
            AssertFalse(NetworkProviderAdmission.IsAllowed(policy, new Uri(gateway + path)));
        AssertFalse(NetworkProviderAdmission.IsAllowed(policy, new Uri("http://api.pcln.top/v2/launcher/resources/detail?modrinth=ABC")));
        var onlyLive = policy with { ModrinthProviderEnabled = false, CurseForgeProviderEnabled = true };
        AssertFalse(NetworkProviderAdmission.IsAllowed(onlyLive, new Uri(gateway + "detail?curseforge=1&modrinth=ABC")));
        AssertFalse(NetworkProviderAdmission.IsAllowed(onlyLive, new Uri("https://mod.mcimirror.top/data/ABC/icon.png")));
        var restored = new NetworkPreferences { CurseForgeProviderEnabled = true, MirrorProviderEnabled = true };
        foreach (var url in new[] { "https://api.curseforge.com/v1/mods", "https://edge.forgecdn.net/private/1/2/a.jar",
            "https://mod.mcimirror.top/curseforge/v1/users", "https://mcim-files.pysio.online/curseforge/v1/mods",
            "https://mod.mcimirror.top/curseforge/v1/mods/search?gameId=1", "https://mod.mcimirror.top/files/1/e/a.jar",
            "http://mod.mcimirror.top/curseforge/v1/mods", gateway + "pack-files?url=test" })
            AssertFalse(NetworkProviderAdmission.IsAllowed(restored, new Uri(url)));
        foreach (var url in new[] { gateway + "pack-files", gateway + "search?source=curseforge", gateway + "detail?curseforge=1",
            "https://edge.forgecdn.net/files/1/2/a.jar",
            "https://mod.mcimirror.top/curseforge/v1/mods", "https://mod.mcimirror.top/curseforge/v1/mods/files",
            "https://mod.mcimirror.top/curseforge/v1/mods/search?gameId=432&classId=6", "https://mcim-files.pysio.online/files/1/2/a.jar",
            "https://mod.mcimirror.top/curseforge/v1/mods/306612/files/10034317", "https://mediafilez.forgecdn.net/files/1/2/a.jar",
            "https://media.forgecdn.net/avatars/1/2/a.png" })
        {
            AssertTrue(NetworkProviderAdmission.IsAllowed(onlyLive, new Uri(url)));
            AssertFalse(NetworkProviderAdmission.IsAllowed(policy, new Uri(url)));
            AssertFalse(NetworkProviderAdmission.IsAllowed(policy with { MirrorProviderEnabled = true }, new Uri(url)));
        }
        AssertTrue(NetworkProviderAdmission.IsAllowed(restored, new Uri(gateway + "search?source=all")));
        AssertTrue(NetworkProviderAdmission.IsAllowed(restored, new Uri("https://api.modrinth.com/v2/search")));
        AssertFalse(NetworkProviderAdmission.IsAllowed(onlyLive, new Uri(gateway + "search?source=modrinth")));
        for (int index = 0; index < 270; index++) using (var response = await client.GetAsync("https://api.modrinth.com/ok")) { }
        AssertEqual(256, pool.TraceSnapshot().Count);
        policy = policy with { TraceEnabled = false };
        AssertEqual(0, pool.TraceSnapshot().Count);
        using (var response = await client.GetAsync("https://api.modrinth.com/ok")) { }
        AssertEqual(0, pool.TraceSnapshot().Count);
        AssertEqual(1, factories);
    }

    private static async ValueTask NetworkAutomaticDiagnosticsUseBoundedAnonymousEndpointProbe()
    {
        int probes = 0;
        using var pool = new NetworkHttpClientPool(() => new() { AutoDiagnose = true }, (_, _) => new NetworkDnsTestHandler(request =>
        {
            if (request.Method == HttpMethod.Head)
            {
                AssertEqual("https://example.test/", request.RequestUri!.AbsoluteUri);
                AssertTrue(request.Headers.Authorization is null);
                Interlocked.Increment(ref probes);
                return new(HttpStatusCode.OK) { Content = new StringContent("") };
            }
            return new(HttpStatusCode.ServiceUnavailable) { Content = new StringContent("unreachable") };
        }));
        using var client = pool.CreateClient();
        for (int index = 0; index < 12; index++)
            using (var response = await client.GetAsync("https://example.test/private?token=secret")) AssertEqual(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        AssertTrue(SpinWait.SpinUntil(() => pool.TraceSnapshot().Any(trace => trace.Kind == "Probe"), TimeSpan.FromSeconds(3)));
        AssertEqual(1, probes);
        AssertTrue(pool.TraceSnapshot().All(trace => !trace.ToString().Contains("secret", StringComparison.Ordinal)));
    }
    private static async ValueTask NetworkAutomaticDiagnosticsCaptureLatestPolicy()
    {
        var original = new NetworkPreferences { ProxyMode = 0, AutoDiagnose = true };
        var next = original with { ProxyMode = 1 };
        var latest = original;
        AsyncLocal<NetworkPreferences?> current = new() { Value = original };
        TaskCompletionSource completed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using var pool = new NetworkHttpClientPool(() => current.Value ?? latest, (policy, _) => new NetworkDnsTestHandler(request =>
        {
            if (request.Method == HttpMethod.Head)
            {
                if (policy == next) completed.TrySetResult();
                else completed.TrySetException(new InvalidDataException("Probe retained its initiating request's stale ambient policy."));
                return new(HttpStatusCode.OK) { Content = new StringContent("") };
            }
            latest = next;
            return new(HttpStatusCode.ServiceUnavailable) { Content = new StringContent("") };
        }));
        using var client = pool.CreateClient();
        using var response = await client.GetAsync("https://example.test/private");
        await completed.Task.WaitAsync(TimeSpan.FromSeconds(3));
        pool.Dispose(); await pool.WhenDrained.WaitAsync(TimeSpan.FromSeconds(3));
    }
    private static async ValueTask NetworkAutomaticDiagnosticsDrainPhysicalCancellation()
    {
        TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource canceled = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var transport = new PendingDiagnosticHandler(started, canceled, release);
        using var pool = new NetworkHttpClientPool(() => new() { AutoDiagnose = true }, (_, _) => transport);
        using var client = pool.CreateClient();
        try
        {
            using var response = await client.GetAsync("https://example.test/private?token=secret");
            await started.Task.WaitAsync(TimeSpan.FromSeconds(3));
            response.Dispose();
            pool.Dispose(); await canceled.Task.WaitAsync(TimeSpan.FromSeconds(3));
            AssertFalse(pool.WhenDrained.IsCompleted);
            release.TrySetResult(); await pool.WhenDrained.WaitAsync(TimeSpan.FromSeconds(3));
            AssertTrue(transport.Disposed);
        }
        finally { release.TrySetResult(); }
    }
    private sealed class PendingDiagnosticHandler(TaskCompletionSource started, TaskCompletionSource canceled,
        TaskCompletionSource release) : HttpMessageHandler
    {
        internal bool Disposed { get; private set; }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            if (request.Method != HttpMethod.Head) return new(HttpStatusCode.ServiceUnavailable) { Content = new StringContent("") };
            started.TrySetResult();
            try { await Task.Delay(Timeout.Infinite, token); throw new InvalidOperationException("Probe did not cancel."); }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            { canceled.TrySetResult(); await release.Task; throw; }
        }
        protected override void Dispose(bool disposing) { if (disposing) Disposed = true; base.Dispose(disposing); }
    }
    private static async ValueTask BackgroundDownloadPolicyKeepsInteractiveTransfersAvailable()
    {
        string directory = CreateTempDirectory();
        try
        {
            XsrStateStoreBuilder builder = new(); DownloadService.DeclareState(builder);
            using var scheduler = new WorkScheduler();
            bool enabled = false;
            var downloads = new DownloadService(builder.Build()) { WorkScheduler = scheduler, BackgroundDownloadsEnabled = () => enabled };
            DownloadRequest Request(string name) => new()
            { Sources = ["memory"], DestinationPath = Path.Combine(directory, name), ConnectionFactory = _ => new FakeConnection(1, [7]) };
            using (scheduler.UsePriority(WorkPriority.Background))
            {
                bool rejected = false;
                try { await downloads.DownloadAsync(Request("background")); } catch (InvalidOperationException) { rejected = true; }
                AssertTrue(rejected); AssertFalse(File.Exists(Path.Combine(directory, "background")));
            }
            using (scheduler.UsePriority(WorkPriority.Interactive)) AssertTrue((await downloads.DownloadAsync(Request("interactive"))).Success);
            enabled = true;
            using (scheduler.UsePriority(WorkPriority.Background)) AssertTrue((await downloads.DownloadAsync(Request("enabled"))).Success);
        }
        finally { Directory.Delete(directory, true); }
    }
}

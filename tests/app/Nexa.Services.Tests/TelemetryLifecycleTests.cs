using System.Net;
using System.Text.Json;
using Nexa.Services.Logging;
using Nexa.Services.Minecraft.Process;
using Nexa.Services.Settings;
using Nexa.Services.Telemetry;
using Nexa.Xsr;
using Nexa.Xsr.State;

namespace Nexa.Services.Tests;

internal static partial class Program
{
    // Exercise the real JSON serializer and endpoint with a handler that never
    // creates a socket. Keep only event names and tiers in the test recorder.
    private sealed class PrivacyEventRecorder : HttpMessageHandler
    {
        public List<(string Name, string Level)> Events { get; } = [];
        public List<string> Metrics { get; } = [];
        public List<int> Payloads { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            AssertEqual(HttpMethod.Post, request.Method);
            AssertEqual("https://nexa-telemetry.pcln.workers.dev/v1/events", request.RequestUri!.AbsoluteUri);
            AssertTrue(request.Headers.Authorization is null && !request.Headers.Contains("Cookie"));
            byte[] payload = await request.Content!.ReadAsByteArrayAsync(token);
            Payloads.Add(payload.Length);
            using var body = JsonDocument.Parse(payload);
            foreach (var item in body.RootElement.EnumerateArray())
            {
                AssertEqual(4, item.EnumerateObject().Count());
                AssertTrue(item.GetProperty("timestamp").GetInt64() > 0);
                string name = item.GetProperty("name").GetString()!;
                string level = item.GetProperty("level").GetString()!;
                if (level == "necessary")
                {
                    AssertTrue(name is "app.started" or "app.failure" or "update.checked" or "rollout.checked");
                    var properties = item.GetProperty("properties");
                    AssertEqual(4, properties.EnumerateObject().Count());
                    AssertTrue(properties.EnumerateObject().All(field => field.Name is "version" or "os" or "arch" or "result"));
                }
                if (name == "diagnostic.metric")
                    Metrics.Add(item.GetProperty("properties").GetProperty("metric").GetString()!);
                Events.Add((name, level));
            }
            return new(HttpStatusCode.NoContent);
        }
    }

    private static async ValueTask TelemetryDoesNotSampleItself()
    {
        var schema = LauncherDefaults.CreateSchema();
        var builder = new XsrStateStoreBuilder();
        SettingsService.DeclareState(builder, schema);
        TelemetryService.DeclareState(builder);
        var store = builder.Build();
        var settings = new SettingsService(store, schema, new InMemorySettingsPort());
        using var telemetry = new TelemetryService(store);
        var log = CreateLogService();
        using var recorder = new PrivacyEventRecorder();
        using var client = new HttpClient(new DiagnosticHttpHandler(log, recorder));
        bool compact = false;
        var transport = new CloudflareTelemetryTransport(client, () => compact);
        await using var session = new LauncherTelemetrySession(telemetry, settings, transport, log, "2.0.0.alpha.38");
        log.AddSink(session);
        AssertEqual(1, recorder.Payloads.Count);
        for (int tick = 0; tick < 12; tick++)
        {
            AssertTrue(await session.UploadPeriodAsync(default) > 0);
            AssertEqual(1, telemetry.PendingCount); // The upload metric is for the next cycle.
        }
        AssertEqual(13, recorder.Payloads.Count);
        AssertEqual(12, recorder.Metrics.Count(name => name == "telemetry.response.ms"));
        AssertFalse(recorder.Metrics.Contains("network.request.ms"));
        session.OnOperation("HTTP", TimeSpan.FromMilliseconds(123), true);
        compact = true;
        int before = recorder.Payloads.Count;
        int sent = await session.UploadPeriodAsync(default);
        AssertEqual((sent + 1) / 2, recorder.Payloads.Count - before);
        AssertEqual(1, recorder.Metrics.Count(name => name == "network.request.ms"));
        AssertEqual(2, telemetry.PendingCount);

        // Accepted symbol names can expand substantially when escaped in JSON.
        compact = false;
        for (int i = 0; i < 8; i++)
            session.RecordError("launch", "error", "System.InvalidOperationException\n" +
                string.Join('\n', Enumerable.Range(0, 32).Select(n => $" at Nexa.Load{i}_{n}{new string('<', 192)}()")));
        int buffered = telemetry.PendingCount;
        AssertEqual(10, buffered);
        before = recorder.Payloads.Count;
        while (telemetry.PendingCount > 0) AssertTrue(await telemetry.FlushAsync(transport) > 0);
        AssertTrue(recorder.Payloads.Count > before + 1);
        AssertTrue(recorder.Payloads.All(size => size <= 65536));
        AssertEqual(8, recorder.Events.Count(item => item.Name == "diagnostic.error"));
    }

    private static async ValueTask TelemetryPrivacyUsesOnlyTheSelectedTier()
    {
        foreach (var (version, optedIn, diagnostics) in new[]
        {
            ("2.0.0", false, false), ("2.0.0", true, true), ("2.0.0.alpha.4", false, true),
            ("2.0.0.beta.4", false, true), ("2.0.0.ci.abcdef", false, true),
        })
        {
            var schema = LauncherDefaults.CreateSchema();
            var builder = new XsrStateStoreBuilder();
            SettingsService.DeclareState(builder, schema);
            TelemetryService.DeclareState(builder);
            var store = builder.Build();
            var settings = new SettingsService(store, schema, new InMemorySettingsPort());
            if (optedIn) settings.SetValue("TelemetryExperienceProgram", true);
            using var telemetry = new TelemetryService(store);
            using var work = new Nexa.Services.Scheduling.WorkScheduler();
            using var quiet = work.EnterQuiet();
            using var recorder = new PrivacyEventRecorder();
            using var client = new HttpClient(recorder);
            var transport = new CloudflareTelemetryTransport(client);
            await using var session = new LauncherTelemetrySession(telemetry, settings, transport, CreateLogService(), version, work);
            session.Record("game.started", "ok");
            session.Record("app.failure", "failed");
            session.Record("update.checked", "ok");
            session.Record("rollout.checked", "ok");
            AssertEqual(0, recorder.Events.Count);
            for (int attempt = 0; attempt < 4 && telemetry.PendingCount > 0; ++attempt)
                AssertTrue(await telemetry.FlushAsync(transport) > 0);
            AssertEqual(0, telemetry.PendingCount);
            AssertEqual(4, recorder.Events.Count(item => item.Level == "necessary"));
            AssertEqual(diagnostics, recorder.Events.Contains(("game.started", "diagnostic")));
            AssertEqual(diagnostics, recorder.Events.Contains(("diagnostic.session", "diagnostic")));
            if (!diagnostics) AssertEqual(4, recorder.Events.Count);
        }
    }

    private static async ValueTask TelemetryQuietPreservesQueuedFactsAndJoinsShutdown()
    {
        var schema = LauncherDefaults.CreateSchema();
        XsrStateStoreBuilder builder = new();
        SettingsService.DeclareState(builder, schema); TelemetryService.DeclareState(builder);
        XsrStateStore store = builder.Build();
        SettingsService settings = new(store, schema, new InMemorySettingsPort());
        using TelemetryService telemetry = new(store);
        using Nexa.Services.Scheduling.WorkScheduler work = new();
        using Nexa.Services.Scheduling.IWorkQuietLease quiet = work.EnterQuiet();
        RecordingTransport transport = new();
        await using LauncherTelemetrySession session = new(telemetry, settings, transport,
            CreateLogService(), "2.0.0.alpha.6", work);
        AssertEqual(0, transport.Batches.Count); AssertTrue(telemetry.PendingCount > 0);
        session.Record("app.failure", "failed");
        int retained = telemetry.PendingCount;
        AssertEqual(1, work.Snapshot.Resources.Single(r => r.Resource == Nexa.Services.Scheduling.WorkResource.Http).Waiting);
        await session.DisposeAsync();
        AssertEqual(0, transport.Batches.Count); AssertEqual(retained, telemetry.PendingCount);
        AssertTrue(work.Snapshot.Resources.All(r => r.Active == 0 && r.Waiting == 0));
    }

    private sealed class ConsentBlockedTransport : ITelemetryTransport
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public async Task<bool> SendAsync(IReadOnlyList<TelemetryEvent> batch, CancellationToken cancellationToken = default)
        {
            Started.SetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return true;
        }
    }

    private static async ValueTask DiagnosticRevocationPreservesNecessaryFacts()
    {
        var schema = LauncherDefaults.CreateSchema();
        var builder = new XsrStateStoreBuilder();
        SettingsService.DeclareState(builder, schema);
        TelemetryService.DeclareState(builder);
        var store = builder.Build();
        var settings = new SettingsService(store, schema, new InMemorySettingsPort());
        using var telemetry = new TelemetryService(store);
        using var session = new LauncherTelemetrySession(telemetry, settings,
            new RecordingTransport { Accept = false }, CreateLogService(), "2.0.0");
        AssertFalse(telemetry.Consent);
        session.Record("game.started", "ok");
        AssertEqual(1, telemetry.PendingCount);
        settings.SetValue("TelemetryExperienceProgram", true);
        session.Record("game.started", "ok");
        var blocked = new ConsentBlockedTransport();
        var flush = telemetry.FlushAsync(blocked);
        await blocked.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        settings.SetValue("TelemetryExperienceProgram", false);
        try { await flush; throw new InvalidOperationException("Diagnostic upload was not cancelled."); }
        catch (OperationCanceledException) { }
        AssertEqual(1, telemetry.PendingCount);
        var accepted = new RecordingTransport();
        await telemetry.FlushAsync(accepted);
        AssertTrue(accepted.Batches.Single().All(item => item.Level == TelemetryLevel.Necessary));
        AssertEqual("app.started", accepted.Batches.Single().Single().Name);
        AssertEqual(0, telemetry.PendingCount);
    }

    private static async ValueTask TelemetryLifecycleRecordsOnlyBoundedFacts()
    {
        var builder = new XsrStateStoreBuilder();
        var schema = LauncherDefaults.CreateSchema();
        SettingsService.DeclareState(builder, schema);
        TelemetryService.DeclareState(builder);
        MinecraftProcessStateComposition.DeclareState(builder);
        var store = builder.Build();
        var settings = new SettingsService(store, schema, new InMemorySettingsPort());
        var telemetry = new TelemetryService(store);
        var transport = new RecordingTransport();
        using var session = new LauncherTelemetrySession(telemetry, settings, transport, CreateLogService(), "2.0.0.alpha.4");
        var stateId = store.Resolve(MinecraftProcessStateComposition.SessionsKey);
        var process = new MinecraftProcessSnapshot(Guid.NewGuid(), "private-instance-name", 99, MinecraftProcessState.Created, null, DateTimeOffset.UtcNow, null)
        { InstanceDirectory = "private-path" };
        void Publish(MinecraftProcessSnapshot current)
        {
            var snapshot = store.ReadCollection<MinecraftProcessSnapshot>(stateId);
            store.PublishDelta(stateId, new XsrCollectionDelta<MinecraftProcessSnapshot, Guid>(snapshot.Revision, [current], []));
            session.OnChanged(new(stateId, MinecraftProcessStateComposition.SessionsKey, XsrStateKind.Collection, snapshot.Revision + 1,
                XsrStateAvailability.Available, XsrStateChangeReason.CollectionDeltaApplied));
        }
        Publish(process);
        Publish(process with { State = MinecraftProcessState.Running });
        Publish(process with { State = MinecraftProcessState.Failed, ExitCode = 1 });
        Publish(process with { State = MinecraftProcessState.Failed, ExitCode = 1 });
        session.Write(new(1, DateTimeOffset.UtcNow, LogLevel.Error, "Launcher", "private-exception", "private-token"), "private-log");
        await telemetry.FlushAsync(transport);
        var events = transport.Batches.SelectMany(batch => batch).ToArray();
        AssertEqual(1, events.Count(item => item.Name == "game.started"));
        AssertEqual(1, events.Count(item => item.Name == "game.exited"));
        AssertEqual(1, events.Count(item => item.Name == "app.failure"));
        AssertTrue(events.All(CloudflareTelemetryTransport.IsAllowed));
        foreach (string secret in new[] { "private-instance-name", "private-path", "private-exception", "private-token", "private-log" })
            AssertFalse(TelemetryService.SerializeBatch(events).Contains(secret, StringComparison.Ordinal));
        session.Dispose();
        session.Record("app.failure", "failed");
        AssertEqual(0, telemetry.PendingCount);
    }
}

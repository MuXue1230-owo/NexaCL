using Nexa.Services.Composition;
using Nexa.Services.Minecraft.Launch;
using Nexa.Services.Minecraft.Process;
using Nexa.Sidecar.Protocol;
using Nexa.Xsr.State;

namespace Nexa.Desktop.Tests;

internal static partial class Program
{
    private static void SidecarActivityTracksConfirmedSessions()
    {
        using var fixture = new LaunchPageFixture(new ImmediateInstanceSource([]));
        var processes = fixture.Store.Resolve(MinecraftProcessStateComposition.SessionsKey);
        var launch = fixture.Store.Resolve(MinecraftLaunchProgressState.SnapshotKey);
        long revision = 0;
        using var activity = new DesktopLaunchActivity(fixture.Store);
        void Publish(MinecraftProcessSnapshot p) => fixture.Store.PublishDelta(processes,
            new XsrCollectionDelta<MinecraftProcessSnapshot, Guid>(revision++, [p], []));
        void Success(Guid id) => fixture.Store.Publish(launch, new MinecraftLaunchProgressSnapshot(true, "end", 1, "", "", true, id));
        void CheckCounts(uint active, uint starts)
        {
            var reader = new SidecarPayloadReader(activity.Sample());
            var running = reader.ReadNext(); AssertEqual(1, (int)running.Id); AssertEqual(active, running.ReadUInt32());
            var count = reader.ReadNext(); AssertEqual(2, (int)count.Id); AssertEqual(starts, count.ReadUInt32());
            var mode = reader.ReadNext(); AssertEqual(3, (int)mode.Id); AssertEqual(1u, mode.ReadUInt32());
            AssertFalse(reader.HasMore);
        }
        var first = new MinecraftProcessSnapshot(Guid.NewGuid(), "demo", 421, MinecraftProcessState.Created, null, DateTimeOffset.UtcNow, null);
        Publish(first); CheckCounts(0, 0);
        Publish(first with { State = MinecraftProcessState.Running }); CheckCounts(0, 0);
        Publish(first with { State = MinecraftProcessState.Failed, ExitCode = 1 });
        Success(first.SessionId); CheckCounts(0, 0);
        // A short, confirmed game begins and exits between exchanges.
        var brief = first with { SessionId = Guid.NewGuid(), State = MinecraftProcessState.Running };
        Publish(brief); Success(brief.SessionId);
        Publish(brief with { State = MinecraftProcessState.Exited, ExitCode = 0 }); CheckCounts(0, 1);
        var a = brief with { SessionId = Guid.NewGuid() };
        var b = brief with { SessionId = Guid.NewGuid(), ProcessId = 422 };
        Success(a.SessionId); Publish(a); Success(a.SessionId); CheckCounts(1, 2);
        Publish(b);
        fixture.Store.Publish(launch, new MinecraftLaunchProgressSnapshot(true, "end", 1, "", "", true, a.SessionId)
        {
            Attempts = [new(Guid.NewGuid(), "demo", "", true, "end", 1, "", "", true, b.SessionId, false, "", 0, [])]
        });
        CheckCounts(2, 3);
        Publish(a with { State = MinecraftProcessState.Exited }); CheckCounts(1, 3);
        Publish(b with { State = MinecraftProcessState.Cancelled }); CheckCounts(0, 3);
    }

    private static void SidecarNetworkGrantRejectsUntrustedRequests()
    {
        static byte[] Request(string profile, string bearer, byte[] body, string? id = null)
        {
            using var writer = new SidecarPayloadWriter();
            writer.WriteString(1, profile); writer.WriteString(2, id ?? Guid.NewGuid().ToString("D"));
            writer.WriteString(3, bearer); writer.WriteBytes(4, body); return writer.ToArray();
        }
        var valid = SidecarAuthenticatedNetworkPump.DecodeRequest(Request("test", "token", [1]), "test");
        AssertEqual("token", valid.Bearer); AssertTrue(valid.Body.SequenceEqual(new byte[] { 1 }));
        foreach (byte[] invalid in new[] {
            Request("other", "token", [1]), Request("https://attacker.invalid", "token", [1]),
            Request("test", "token\r\nInjected: yes", [1]), Request("test", "", [1]),
            Request("test", new string('a', 4097), [1]), Request("test", "token", new byte[4097]),
            Request("test", "token", []), Request("test", "token", [1], "not-a-uuid") })
        {
            bool rejected = false;
            try { SidecarAuthenticatedNetworkPump.DecodeRequest(invalid, "test"); }
            catch (ArgumentException) { rejected = true; }
            AssertTrue(rejected);
        }
    }
}

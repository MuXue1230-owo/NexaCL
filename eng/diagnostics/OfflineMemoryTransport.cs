// Test-only transport compiled by publish_memory_fixture.py. No socket handler,
// redirects, server or credential access. Only aggregate counts enter the report.
using System.Net;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace Nexa.Native.Network.Implementation;

internal sealed class OfflineMemoryTransport : HttpMessageHandler
{
    [UnmanagedCallersOnly(EntryPoint = "nexa_memory_offline_fixture_v1")]
    public static int IsMemoryFixture() => 1;

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        Uri uri = request.RequestUri!;
        if (uri.Host == "nexa-telemetry.pcln.workers.dev" && uri.AbsolutePath == "/v1/events")
        {
            using var events = JsonDocument.Parse(await request.Content!.ReadAsByteArrayAsync(token).ConfigureAwait(false));
            int necessary = 0, unexpected = 0;
            foreach (var item in events.RootElement.EnumerateArray())
            {
                if (item.GetProperty("level").GetString() == "necessary"
                    && item.GetProperty("name").GetString() is "app.started" or "app.failure" or "update.checked" or "rollout.checked"
                    && item.GetProperty("properties").EnumerateObject().All(p => p.Name is "version" or "os" or "arch" or "result"))
                    necessary++;
                else unexpected++;
            }
            lock (Gate)
                File.AppendAllText("memory-transport.log", FormattableString.Invariant($"necessary={necessary} unexpected={unexpected}\n"));
            return new(HttpStatusCode.NoContent);
        }
        if (request.Method != HttpMethod.Get) return new(HttpStatusCode.BadRequest);
        string? body = uri.Host switch
        {
            "api.github.com" => "[]",
            "nexa-telemetry.pcln.workers.dev" => "{\"announcements\":[]}",
            "api.pcln.top" when uri.AbsolutePath.EndsWith("/rollouts", StringComparison.Ordinal) => "{\"revision\":1,\"rules\":[]}",
            "piston-meta.mojang.com" => "{\"latest\":{\"release\":\"1.20.1\",\"snapshot\":\"1.20.1\"},\"versions\":[]}",
            _ => null,
        };
        return body is null ? new(HttpStatusCode.NotFound) : new(HttpStatusCode.OK) { Content = new StringContent(body) };
    }

    private static readonly object Gate = new();
}

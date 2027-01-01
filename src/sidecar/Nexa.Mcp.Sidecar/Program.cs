using Nexa.Sidecar.Transport;

namespace Nexa.Mcp.Sidecar;

internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        try
        {
            if (args is ["--stdio", "--channel", var id, "--profile", var profile]
                && Guid.TryParseExact(id, "N", out Guid channel) && channel != Guid.Empty && profile.Length == 64)
            {
                var key = new PairingBook(PairingBook.LocalPath()).ResolveKey(channel, profile);
                await using var link = new AssistantLink(channel, key);
                using var server = new McpServer(Console.OpenStandardInput(), Console.OpenStandardOutput(), link);
                await server.RunAsync(CancellationToken.None).ConfigureAwait(false);
                return 0;
            }
            if (args is ["--nexa-sidecar", "--endpoint", var endpoint])
            {
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                await using var stream = await SidecarBootstrap.ConnectAsync(endpoint, Console.OpenStandardInput(), deadline.Token)
                    .ConfigureAwait(false);
                using var wire = new SidecarFrameTransport(stream);
                using var peer = new AssistantPeer(wire, new(PairingBook.LocalPath()), Environment.ProcessPath!);
                await peer.RunAsync(CancellationToken.None).ConfigureAwait(false);
                return 0;
            }
            if (args is ["--self-test"])
            {
                var tools = BusinessTools.Instance;
                return tools.All.Any() && !tools.Allows(307, false) && AssistantUi.Declarations().Length != 0 ? 0 : 1;
            }
            return 2;
        }
        catch (Exception error) when (error is not (OutOfMemoryException or AccessViolationException))
        {
            // Neither the protocol stream nor diagnostics may contain credentials, requests or launcher data.
            return 1;
        }
    }
}

using System.Security.Cryptography;
using System.Text;

namespace Nexa.Mcp.Sidecar;

// CurrentUserOnly isolates local users. Authorization requires proof of the local grant and a matching client name.
internal static class LocalProof
{
    private static readonly UTF8Encoding Utf8 = new(false, true);
    internal static string Pipe(Guid id) => "nexa-mcp-" + id.ToString("N");

    internal static string DisplayName(string value)
    {
        string name = new(value.Take(48).Where(c => char.IsLetterOrDigit(c) || c is ' ' or '-' or '_' or '.').ToArray());
        return string.IsNullOrWhiteSpace(name) ? "MCP" : name.Trim();
    }

    private static byte[] Proof(byte[] key, byte role, Guid channel, byte[] challenge, byte[] nonce, byte[] name) =>
        HMACSHA256.HashData(key.AsSpan(), [.. "NexaCL.MCP.1"u8, role, .. channel.ToByteArray(), .. challenge, .. nonce, .. name]);

    internal static async Task ConnectAsync(Stream pipe, Guid channel, byte[] key, string name, CancellationToken ct)
    {
        if (key.Length != 32 || channel == Guid.Empty) throw new UnauthorizedAccessException();
        var challenge = new byte[32];
        await pipe.ReadExactlyAsync(challenge, ct).ConfigureAwait(false);
        var nonce = RandomNumberGenerator.GetBytes(32);
        var label = Utf8.GetBytes(DisplayName(name));
        var proof = Proof(key, 1, channel, challenge, nonce, label);
        byte[] request = [.. SHA256.HashData(key), .. nonce, (byte)label.Length, .. label, .. proof];
        await pipe.WriteAsync(request, ct).ConfigureAwait(false);
        var reply = new byte[33];
        await pipe.ReadExactlyAsync(reply, ct).ConfigureAwait(false);
        if (reply[0] != 1 || !CryptographicOperations.FixedTimeEquals(reply.AsSpan(1), Proof(key, 2, channel, challenge, nonce, label)))
            throw new UnauthorizedAccessException();
    }

    internal static async Task<bool> AcceptAsync(Stream pipe, Guid channel, PairingBook book,
        Func<string, CancellationToken, Task<bool>> ask, Func<Task> changed, CancellationToken ct)
    {
        var challenge = RandomNumberGenerator.GetBytes(32);
        var header = new byte[65];
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(5));
        await pipe.WriteAsync(challenge, deadline.Token).ConfigureAwait(false);
        await pipe.ReadExactlyAsync(header, deadline.Token).ConfigureAwait(false);
        if (header[^1] is 0 or > 144) return false;
        var label = new byte[header[^1]];
        var proof = new byte[32];
        await pipe.ReadExactlyAsync(label, deadline.Token).ConfigureAwait(false);
        await pipe.ReadExactlyAsync(proof, deadline.Token).ConfigureAwait(false);
        string name = Utf8.GetString(label);
        var grant = book.Lookup(header.AsSpan(0, 32), name);
        byte[] nonce = header[32..64];
        bool verified = grant != null && name == DisplayName(name) &&
            CryptographicOperations.FixedTimeEquals(proof, Proof(grant.Key, 1, channel, challenge, nonce, label));
        if (verified && grant!.Name.Length == 0)
        {
            deadline.CancelAfter(TimeSpan.FromSeconds(90));
            bool accepted = await ask(name, deadline.Token).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            verified = book.Decide(grant, name, accepted);
            await changed().ConfigureAwait(false);
        }
        var reply = new byte[33];
        if (verified && channel == book.Channel)
        {
            reply[0] = 1;
            Proof(grant!.Key, 2, channel, challenge, nonce, label).CopyTo(reply, 1);
        }
        await pipe.WriteAsync(reply, ct).ConfigureAwait(false);
        return reply[0] == 1;
    }
}

using System.Security.Cryptography;
using System.Text;

namespace Nexa.Mcp.Sidecar;

/// <summary>One private store per local installation. No grant travels with a portable game directory.</summary>
internal sealed class PairingBook
{
    private const int Capacity = 8;
    private const uint Format = 0x3243504D;
    private readonly string _file;
    private readonly object _gate = new();
    private readonly List<Grant> _clients = [];
    private Grant? _pending;
    private DateTimeOffset _expiry;
    private readonly TimeProvider _time;
    private Guid _channel;
    private bool _enabled;

    internal sealed class Grant(byte[] key, string name)
    {
        internal byte[] Key { get; } = key;
        internal byte[] Id { get; } = SHA256.HashData(key);
        internal string Name { get; } = name;
    }

    internal bool Enabled { get { lock (_gate) return _enabled; } }
    internal Guid Channel { get { lock (_gate) return _channel; } }
    internal string[] Names { get { lock (_gate) return _clients.Select(c => c.Name).ToArray(); } }
    internal bool Pending => Remaining > TimeSpan.Zero;
    internal TimeSpan Remaining
    {
        get { lock (_gate) return _pending == null ? TimeSpan.Zero : _expiry - _time.GetUtcNow(); }
    }

    internal static string LocalPath(string? installDirectory = null)
    {
        var root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify);
        if (!Path.IsPathFullyQualified(root)) throw new IOException("Local profile unavailable.");
        string dir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(installDirectory ?? AppContext.BaseDirectory));
        if (OperatingSystem.IsWindows()) dir = dir.ToUpperInvariant();
        var id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(dir)))[..24];
        return Path.Combine(root, "NexaCL", "Assistant", id, "grants.bin");
    }

    internal PairingBook(string path, TimeProvider? time = null)
    {
        _time = time ?? TimeProvider.System;
        _file = Path.GetFullPath(path);
        if (!File.Exists(_file)) return;
        RejectLink(_file);
        using var stream = new FileStream(_file, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        using var reader = new BinaryReader(stream, Encoding.UTF8);
        if (stream.Length > 4096 || reader.ReadUInt32() != Format) throw new InvalidDataException();
        _channel = new Guid(reader.ReadBytes(16));
        int count = reader.ReadByte();
        if (count > Capacity || _channel == Guid.Empty) throw new InvalidDataException();
        for (int i = 0; i < count; i++)
        {
            var key = reader.ReadBytes(32);
            var name = reader.ReadString();
            if (key.Length != 32 || name != LocalProof.DisplayName(name)) throw new InvalidDataException();
            _clients.Add(new(key, name));
        }
        if (reader.ReadBoolean())
        {
            var expires = DateTimeOffset.FromUnixTimeSeconds(reader.ReadInt64());
            var key = reader.ReadBytes(32);
            if (key.Length != 32) throw new InvalidDataException();
            if (expires > _time.GetUtcNow())
            {
                _pending = new(key, "");
                _expiry = expires;
            }
        }
        if (stream.Position != stream.Length) throw new InvalidDataException();
        _enabled = true;
    }

    // Rotate the pipe as well as the keys on revoke. A prior pending approval cannot grant a new session.
    internal void Reset(bool enable)
    {
        lock (_gate)
        {
            if (enable)
            {
                var id = Guid.NewGuid();
                Save(id, []);
                _channel = id;
            }
            else
            {
                File.Delete(_file);
                _channel = Guid.Empty;
            }
            _enabled = enable;
            _clients.Clear();
            _pending = null;
        }
    }

    // Both setup methods refer to the same invitation. Neither the JSON nor the assistant prompt contains a key.
    internal LocalConfiguration Issue(string executable)
    {
        lock (_gate)
        {
            if (!_enabled || _clients.Count >= Capacity || !Path.IsPathFullyQualified(executable))
                throw new InvalidOperationException();
            if (_pending == null || _time.GetUtcNow() >= _expiry)
            {
                var grant = new Grant(RandomNumberGenerator.GetBytes(32), "");
                _expiry = _time.GetUtcNow().AddMinutes(10);
                Save(_channel, _clients, grant);
                _pending = grant;
            }
            return new LocalConfiguration(executable, _channel, Convert.ToHexStringLower(_pending.Id));
        }
    }

    internal byte[] ResolveKey(Guid channel, string profile)
    {
        lock (_gate)
        {
            if (_enabled && _channel == channel && profile.Length == 64)
            {
                var id = Convert.FromHexString(profile);
                foreach (var grant in _clients)
                    if (CryptographicOperations.FixedTimeEquals(grant.Id, id)) return grant.Key.ToArray();
                if (_pending != null && _time.GetUtcNow() < _expiry &&
                    CryptographicOperations.FixedTimeEquals(_pending.Id, id)) return _pending.Key.ToArray();
            }
            throw new UnauthorizedAccessException();
        }
    }

    internal bool ForgetExpired()
    {
        lock (_gate)
        {
            if (_pending == null || _time.GetUtcNow() < _expiry) return false;
            _pending = null;
            return true;
        }
    }

    internal bool CancelPending()
    {
        lock (_gate)
        {
            if (_pending == null) return false;
            Save(_channel, _clients);
            _pending = null;
            return true;
        }
    }

    internal Grant? Lookup(ReadOnlySpan<byte> id, string name)
    {
        lock (_gate)
        {
            if (!_enabled) return null;
            foreach (var client in _clients)
                if (client.Name == name && CryptographicOperations.FixedTimeEquals(client.Id, id)) return client;
            if (_pending != null && _time.GetUtcNow() < _expiry &&
                CryptographicOperations.FixedTimeEquals(_pending.Id, id)) return _pending;
            return null;
        }
    }

    internal bool Decide(Grant pending, string name, bool accepted)
    {
        lock (_gate)
        {
            if (_pending != pending || !_enabled) return false;
            if (!accepted || _time.GetUtcNow() >= _expiry || _clients.Count >= Capacity)
            {
                CancelPending();
                return false;
            }
            var client = new Grant(pending.Key, name);
            Save(_channel, [.. _clients, client]);
            _pending = null;
            _clients.Add(client);
            return true;
        }
    }

    private void Save(Guid channel, List<Grant> clients, Grant? pending = null)
    {
        var dir = Path.GetDirectoryName(_file)!;
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(dir); // Private LocalAppData ACL.
        else
        {
            Directory.CreateDirectory(dir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }
        RejectLink(dir);
        var temp = _file + "." + Guid.NewGuid().ToString("N");
        try
        {
            using (var stream = new FileStream(temp, options))
            using (var writer = new BinaryWriter(stream, Encoding.UTF8))
            {
                writer.Write(Format);
                writer.Write(channel.ToByteArray());
                writer.Write((byte)clients.Count);
                foreach (var client in clients)
                {
                    writer.Write(client.Key);
                    writer.Write(client.Name);
                }
                writer.Write(pending is not null);
                if (pending != null)
                {
                    writer.Write(_expiry.ToUnixTimeSeconds());
                    writer.Write(pending.Key);
                }
                writer.Flush();
                stream.Flush(true);
            }
            File.Move(temp, _file, overwrite: true);
        }
        finally { File.Delete(temp); }
    }

    private static void RejectLink(string path)
    {
        if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)) throw new IOException("Linked pairing store.");
    }
}

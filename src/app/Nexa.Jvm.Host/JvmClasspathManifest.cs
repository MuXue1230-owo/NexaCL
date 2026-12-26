using System.IO.Compression;
using System.Text;

namespace Nexa.Jvm.Host;

/// <summary>
/// HotSpot's classpath loader can expand short paths and then misencode a surrogate pair
/// in a file URL. A manifest Class-Path lets us supply the already escaped local file URI.
/// </summary>
internal sealed class JvmClasspathManifest : IDisposable
{
    private const string Property = "-Djava.class.path=";
    private readonly List<FileStream> _files = [];
    private readonly string _prefix;
    internal string Original { get; }

    private JvmClasspathManifest(string original, string? prefix)
    {
        Original = original;
        if (prefix is null)
        {
            _prefix = Path.Combine(Path.GetTempPath(), "nexa-classpath-" + Guid.NewGuid().ToString("N"));
            return;
        }
        if (!Path.IsPathFullyQualified(prefix) || !Guid.TryParseExact(Path.GetFileName(prefix), "N", out _))
            throw new InvalidDataException("Invalid classpath lease.");
        var directory = new DirectoryInfo(Path.GetDirectoryName(prefix)!);
        if (!directory.Name.StartsWith("nexa-classpath-", StringComparison.Ordinal) ||
            !directory.Exists || (directory.Attributes & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("Invalid classpath lease directory.");
        _prefix = prefix;
    }

    internal static string? ConsumeLease()
    {
        const string variable = "NEXA_JVM_CLASSPATH_PREFIX";
        string? prefix = Environment.GetEnvironmentVariable(variable);
        if (prefix is not null) Environment.SetEnvironmentVariable(variable, null);
        return prefix;
    }

    internal static JvmClasspathManifest? Prepare(List<string> options, string? prefix = null)
    {
        int index = options.FindLastIndex(static option => option.StartsWith(Property, StringComparison.Ordinal));
        if (index < 0 || !options[index].Any(char.IsSurrogate)) return null;
        var manifest = new JvmClasspathManifest(options[index][Property.Length..], prefix);
        try
        {
            string replacement = manifest.Build();
            if (manifest._files.Count == 0) return null;
            options[index] = Property + replacement;
            return manifest;
        }
        catch
        {
            manifest.Dispose();
            throw;
        }
    }

    private string Build()
    {
        List<string> result = [];
        StringBuilder group = new();
        foreach (string entry in Original.Split(Path.PathSeparator))
        {
            string? url = LocalUrl(entry);
            if (url is null)
            {
                FlushGroup();
                result.Add(entry);
                continue;
            }
            // Keep each attribute under the JAR manifest's 65,535-byte value limit.
            if (group.Length + url.Length + 1 > 64000) FlushGroup();
            if (group.Length != 0) group.Append(' ');
            group.Append(url);
        }
        FlushGroup();
        return string.Join(Path.PathSeparator, result);

        void FlushGroup()
        {
            if (group.Length == 0) return;
            result.Add(WriteJar(group.ToString()));
            group.Clear();
        }
    }

    private static string? LocalUrl(string entry)
    {
        if (!entry.Any(char.IsSurrogate) || entry.Contains('*')) return null;
        string path = Path.GetFullPath(entry);
        if (OperatingSystem.IsWindows() && (path.Length < 3 || !char.IsAsciiLetter(path[0]) || path[1] != ':')) return null;
        var uri = new Uri(path, UriKind.Absolute);
        if (!uri.IsFile || uri.IsUnc || uri.Host.Length != 0) return null;
        string url = uri.AbsoluteUri;
        if (Directory.Exists(path) && !url.EndsWith('/')) url += "/";
        return url.Length <= 64000 && url.All(static c => char.IsAscii(c) && !char.IsControl(c)) ? url : null;
    }

    private string WriteJar(string urls)
    {
        string path = _prefix + "-" + _files.Count.ToString(System.Globalization.CultureInfo.InvariantCulture) + ".jar";
        if (path.Contains(Path.PathSeparator)) throw new IOException("Invalid temporary classpath directory.");
        // Prevent replacement or modification while the game can still open this manifest.
        var file = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read);
        _files.Add(file);
        using (var zip = new ZipArchive(file, ZipArchiveMode.Create, leaveOpen: true))
        using (var writer = new StreamWriter(zip.CreateEntry("META-INF/MANIFEST.MF", CompressionLevel.NoCompression).Open(), Encoding.ASCII))
        {
            writer.Write("Manifest-Version: 1.0\r\n");
            ReadOnlySpan<char> line = ("Class-Path: " + urls).AsSpan();
            while (line.Length > 70)
            {
                writer.Write(line[..70]);
                writer.Write("\r\n ");
                line = line[70..];
            }
            writer.Write(line);
            writer.Write("\r\n\r\n");
        }
        file.Flush();
        return path;
    }

    public void Dispose()
    {
        foreach (var file in _files)
        {
            file.Dispose();
            try { File.Delete(file.Name); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
        _files.Clear();
    }
}

using System.Diagnostics;
using System.Globalization;

namespace Nexa.Services.Minecraft.Process;

/// <summary>Retains ownership of a single Windows JVM Host's temporary manifest names until process exit.</summary>
internal sealed class JvmClasspathLease : IDisposable
{
    private const string Variable = "NEXA_JVM_CLASSPATH_PREFIX";
    private readonly DirectoryInfo _directory;
    private readonly FileStream _marker;
    private bool _attached;
    private int _released;

    private JvmClasspathLease()
    {
        _directory = Directory.CreateTempSubdirectory("nexa-classpath-");
        try
        {
            // The open marker pins the parent directory on Windows and scopes the child filenames.
            _marker = new FileStream(Path.Combine(_directory.FullName, Guid.NewGuid().ToString("N")),
                FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose);
        }
        catch
        {
            TryRemoveEmptyDirectory();
            throw;
        }
    }

    internal static JvmClasspathLease? Reserve(ProcessStartInfo start, Launch.MinecraftLaunchPlan plan)
    {
        start.Environment.Remove(Variable);
        if (!OperatingSystem.IsWindows() || plan.MainClassIndex is not { } main ||
            !plan.Arguments.Take(main).Any(static option => option.Any(char.IsSurrogate))) return null;
        var lease = new JvmClasspathLease();
        start.Environment[Variable] = lease._marker.Name;
        return lease;
    }

    internal void Bind(System.Diagnostics.Process process)
    {
        _attached = true;
        process.Exited += OnExited;
        if (process.HasExited) Release();
    }

    private void OnExited(object? sender, EventArgs args) => Release();

    public void Dispose()
    {
        if (!_attached) Release();
    }

    private void Release()
    {
        if (Interlocked.Exchange(ref _released, 1) != 0) return;
        try
        {
            _directory.Refresh();
            if (!_directory.Exists || (_directory.Attributes & FileAttributes.ReparsePoint) != 0) return;
            string stem = Path.GetFileName(_marker.Name) + "-";
            foreach (var file in _directory.EnumerateFiles(stem + "*.jar", SearchOption.TopDirectoryOnly))
            {
                if ((file.Attributes & FileAttributes.ReparsePoint) != 0 ||
                    !file.Name.StartsWith(stem, StringComparison.Ordinal) || !file.Name.EndsWith(".jar", StringComparison.Ordinal) ||
                    !int.TryParse(file.Name.AsSpan(stem.Length, file.Name.Length - stem.Length - 4), NumberStyles.None,
                        CultureInfo.InvariantCulture, out int index) || file.Name != stem + index.ToString(CultureInfo.InvariantCulture) + ".jar")
                    continue;
                file.Delete();
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        finally
        {
            _marker.Dispose();
            TryRemoveEmptyDirectory();
        }
    }

    private void TryRemoveEmptyDirectory()
    {
        try
        {
            _directory.Refresh();
            if (_directory.Exists && (_directory.Attributes & FileAttributes.ReparsePoint) == 0)
                _directory.Delete(recursive: false);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }
}

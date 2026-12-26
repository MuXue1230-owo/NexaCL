using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Styling;

namespace Nexa.Xsr.Renderer.Backend.Avalonia;

/// <summary>Two bounded product images owned by one native window/session; returned images are borrowed.</summary>
internal sealed class AvaloniaUiBrandImages : IDisposable
{
    private readonly Bitmap _light;
    private readonly Bitmap _dark;
    private WindowIcon? _lightIcon;
    private WindowIcon? _darkIcon;
    internal bool HasBadge { get; private init; }
    internal bool IsDisposed { get; private set; }

    private AvaloniaUiBrandImages(Stream light, Stream dark, int? decodeWidth = null)
    {
        _light = Decode(light);
        try { _dark = Decode(dark); }
        catch { _light.Dispose(); throw; }

        Bitmap Decode(Stream stream) => decodeWidth is { } width
            ? Bitmap.DecodeToWidth(stream, width, BitmapInterpolationMode.MediumQuality)
            : new Bitmap(stream);
    }

    private AvaloniaUiBrandImages(Bitmap light, Bitmap dark) { _light = light; _dark = dark; }

    internal static AvaloniaUiBrandImages LoadOwned(Bitmap light, Bitmap dark) => new(light, dark);

    internal static AvaloniaUiBrandImages Load(Stream light, Stream dark)
    {
        ArgumentNullException.ThrowIfNull(light);
        ArgumentNullException.ThrowIfNull(dark);
        return new(light, dark);
    }

    internal static string ProductVariant(string version)
    {
        // The native UI and Artwork engine deliberately have stable assembly
        // stamps. Use the host's product identity, never an update preference.
        var parts = version.Split('.');
        if (parts.Length != 5 || parts[4].Length == 0 || parts[4][0] == '0') return "";
        for (int i = 0; i < parts.Length; i++)
            if (i != 3 && (parts[i].Length == 0 || parts[i].AsSpan().IndexOfAnyExceptInRange('0', '9') >= 0))
                return "";
        return parts[3] switch { "alpha" => "alpha.", "beta" => "beta.", _ => "" };
    }

    internal static AvaloniaUiBrandImages? TryLoadProduct(string variant, int? decodeWidth = null)
    {
        using Stream? light = AvaloniaUiShellHost.TryOpenProductAsset($"Nexa.Desktop.Assets.Brand.{variant}neon-n-light.png");
        using Stream? dark = AvaloniaUiShellHost.TryOpenProductAsset($"Nexa.Desktop.Assets.Brand.{variant}neon-n-dark.png");
        if ((light is null || dark is null) && variant.Length != 0) return TryLoadProduct("", decodeWidth);
        if (light is null || dark is null) return null;
        try { return new(light, dark, decodeWidth) { HasBadge = variant.Length != 0 }; }
        catch (Exception error) when (error is IOException or ArgumentException or InvalidOperationException or NotSupportedException)
        { return null; }
    }

    internal Bitmap Resolve(bool isDark)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        return isDark ? _dark : _light;
    }

    internal WindowIcon ResolveIcon(bool isDark)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        return isDark ? _darkIcon ??= new WindowIcon(_dark) : _lightIcon ??= new WindowIcon(_light);
    }

    internal static bool ResolveDark(XsrUiThemeMode mode, ThemeVariant actualTheme) => mode switch
    {
        XsrUiThemeMode.Light => false,
        XsrUiThemeMode.Dark => true,
        XsrUiThemeMode.System => actualTheme == ThemeVariant.Dark,
        _ => throw new ArgumentOutOfRangeException(nameof(mode)),
    };

    public void Dispose()
    {
        if (IsDisposed) return;
        IsDisposed = true;
        _lightIcon = null; _darkIcon = null;
        _light.Dispose(); _dark.Dispose();
    }
}

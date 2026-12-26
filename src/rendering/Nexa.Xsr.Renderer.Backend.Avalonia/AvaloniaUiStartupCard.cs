using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Nexa.Xsr.Renderer;

namespace Nexa.Xsr.Renderer.Backend.Avalonia;

/// <summary>Bounded native startup decoration using the shared presentation clock.</summary>
internal sealed class AvaloniaUiStartupCard : Border, IDisposable
{
    internal const double WindowWidth = 192;
    internal const double RecoveryWidth = 384;
    internal const double LoadingHeight = 232;
    internal const double FailureHeight = 356;
    internal const double PassiveHeight = LoadingHeight;
    // One footprint for every stage. Compensate only the transparent gutters
    // of the bundled 512px artwork, so its visible edges align with the pill.
    private const double StatusWidth = 136;
    private const double MarkSize = StatusWidth * 512 / 450;
    private const double BadgedMarkSize = StatusWidth * 512 / 469;
    private static readonly BoxShadows Shadow = new(new BoxShadow
        { Blur = 16, OffsetY = 4, Color = Color.FromArgb(42, 0, 22, 32) });

    private AvaloniaUiBrandImages? _brand;
    private string _productVariant;
    private readonly Bitmap? _fallback;
    private AvaloniaUiBrandImages? _themeBrand;
    private AvaloniaUiThemeStartupSnapshot? _themeSnapshot;
    private AvaloniaUiThemeSplashMotion _splashMotion;
    private bool _splashReduced;
    private readonly Image _mark;
    private readonly TextBlock _name, _version, _stage;
    private readonly StackPanel _identity;
    private readonly Border _statusSurface;
    private IBrush? _surface, _outline;
    private readonly AvaloniaUiProgressRing _statusRing;
    private readonly Grid _status;
    private readonly ScrollViewer _stageViewport;
    private readonly StackPanel _buttons;
    private readonly Button _cancel, _dismiss, _retry, _logLink;
    private readonly bool _canCancel;
    private readonly TextBlock _logLabel;
    private string? _failureLog;
    private Func<string, string> _localize;
    private string _stageSource = "启动中";
    private bool _dark, _failed, _disposed;
    internal Grid Header { get; }
    internal double PreferredWidth => _failed || _mark.Source is null ? RecoveryWidth : WindowWidth;
    internal WindowIcon? ProductIcon => (_themeBrand ?? _brand)?.ResolveIcon(_dark);

    internal AvaloniaUiStartupCard(Func<string, string> localize, Action? cancel = null,
        Action? retry = null, Stream? fallback = null, Action? openLog = null, string productVersion = "")
    {
        _localize = localize;
        _canCancel = cancel is not null;
        _productVariant = AvaloniaUiBrandImages.ProductVariant(productVersion);
        _brand = AvaloniaUiBrandImages.TryLoadProduct(_productVariant);
        if (_brand is null && fallback is not null) _fallback = new Bitmap(fallback);
        Margin = new Thickness(12);
        CornerRadius = new CornerRadius(22);
        var family = AvaloniaUiTypefaceCache.GetDefault(FontWeight.Normal).FontFamily;
        TextBlock Text(string text, double size, FontWeight weight = default) => new()
        {
            Text = text,
            FontSize = size,
            FontFamily = family,
            FontWeight = weight == default ? FontWeight.Normal : weight,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        _mark = new Image { Width = MarkSize, Height = MarkSize, Stretch = Stretch.Uniform, IsHitTestVisible = false };
        AutomationProperties.SetName(_mark, "NexaCL");
        _name = Text("NexaCL", 23, FontWeight.SemiBold);
        _version = Text("", 12);
        _identity = new StackPanel
        {
            Spacing = 2,
            Margin = new Thickness(12, 0, 0, 0),
            IsVisible = false,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { _name, _version },
        };
        Grid.SetColumn(_identity, 1);
        Header = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            Background = Brushes.Transparent,
            Children = { _mark, _identity }
        };
        _statusRing = new AvaloniaUiProgressRing
        {
            Width = 14,
            Height = 14,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _stage = Text(localize(_stageSource), 13, FontWeight.Medium);
        _stage.VerticalAlignment = VerticalAlignment.Center;
        AutomationProperties.SetLiveSetting(_stage, AutomationLiveSetting.Polite);
        _stageViewport = new ScrollViewer
        {
            Content = _stage,
            Height = 24,
            HorizontalScrollBarVisibility = global::Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = global::Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(_stageViewport, 1);
        _dismiss = new Button
        {
            Content = "×",
            FontSize = 16,
            Width = 28,
            Height = 28,
            Margin = new Thickness(2, 0, 0, 0),
            Padding = new Thickness(0),
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            CornerRadius = new CornerRadius(16),
            BorderThickness = new Thickness(0),
            Background = Brushes.Transparent,
            IsVisible = _canCancel
        };
        AutomationProperties.SetName(_dismiss, localize("取消并退出"));
        ToolTip.SetTip(_dismiss, localize("取消并退出"));
        _dismiss.Click += (_, _) => cancel?.Invoke();
        Grid.SetColumn(_dismiss, 2);
        _status = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("20,*,Auto"),
            Children = { _statusRing, _stageViewport, _dismiss },
        };
        _statusSurface = new Border
        {
            CornerRadius = new CornerRadius(22),
            Child = _status
        };
        _cancel = new Button
        {
            Content = localize("取消并退出"),
            FontFamily = family,
            FontSize = 12,
            Height = 32,
            Padding = new Thickness(12, 4),
            CornerRadius = new CornerRadius(9),
            IsCancel = true
        };
        _retry = new Button
        {
            Content = localize("重试"),
            FontFamily = family,
            FontSize = 12,
            Height = 32,
            Padding = new Thickness(16, 4),
            CornerRadius = new CornerRadius(9),
            IsVisible = false
        };
        _cancel.Click += (_, _) => cancel?.Invoke();
        _retry.Click += (_, _) => { _retry.IsEnabled = false; retry?.Invoke(); };
        _logLabel = Text(localize("日志文件不可用"), 12);
        _logLabel.TextDecorations = TextDecorations.Underline;
        _logLink = new Button
        {
            Content = _logLabel,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0, 4),
            Height = 28,
            HorizontalAlignment = HorizontalAlignment.Left,
            IsVisible = false,
            IsEnabled = false
        };
        AutomationProperties.SetAutomationId(_logLink, "StartupLogLink");
        _logLink.Click += (_, _) => { if (_failed && _failureLog is not null) openLog?.Invoke(); };
        _buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8,
            IsVisible = false,
            Children = { _retry, _cancel }
        };
        // The artwork remains a drag region. The status pill and recovery controls
        // receive their own pointer events, including when retrying a failed start.
        Child = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            Spacing = 6,
            Children = { Header, _statusSurface, _logLink, _buttons },
        };
        ApplyLayout();
    }

    internal void ApplySplashMotion(AvaloniaUiThemeSplashMotion motion, bool reducedMotion)
    {
        if (_splashMotion == motion && _splashReduced == reducedMotion) return;
        AvaloniaUiMotion.CancelAll(this);
        _splashMotion = motion; _splashReduced = reducedMotion;
        _statusRing.ReducedMotion = reducedMotion; _statusRing.UpdateMotion();
        _mark.Opacity = 1; _mark.Clip = null;
        if (reducedMotion || motion is AvaloniaUiThemeSplashMotion.Default or AvaloniaUiThemeSplashMotion.None or AvaloniaUiThemeSplashMotion.Fade) return;
        if (motion == AvaloniaUiThemeSplashMotion.Breathe) Breathe(lower: true);
        else if (motion == AvaloniaUiThemeSplashMotion.Draw)
        {
            var clip = new RectangleGeometry(new Rect(0, 0, 0, _mark.Height)); _mark.Clip = clip;
            double progress = 0;
            AvaloniaUiMotion.Animate(this, "theme-splash-draw", () => progress,
                value => { progress = value; clip.Rect = new Rect(0, 0, _mark.Width * value, _mark.Height); }, 1, 600,
                completed: () => { if (!_disposed && _splashMotion == motion) _mark.Clip = null; },
                reducedMotion: () => _splashReduced || _disposed);
        }
        void Breathe(bool lower)
        {
            if (_disposed || _splashReduced || _splashMotion != AvaloniaUiThemeSplashMotion.Breathe) return;
            AvaloniaUiMotion.Animate(this, "theme-splash-breathe", () => _mark.Opacity, value => _mark.Opacity = value,
                lower ? .88 : 1, 1800, completed: () => Breathe(!lower), reducedMotion: () => _splashReduced || _disposed);
        }
    }

    internal void SetThemeSnapshot(AvaloniaUiThemeStartupSnapshot? snapshot)
    {
        if (_themeSnapshot == snapshot) return;
        AvaloniaUiBrandImages? replacement = null;
        if (snapshot is { BrandLightPng.IsEmpty: false })
        {
            using var light = new MemoryStream(snapshot.BrandLightPng.ToArray(), writable: false);
            using var dark = new MemoryStream(snapshot.BrandDarkPng.ToArray(), writable: false);
            replacement = AvaloniaUiBrandImages.Load(light, dark);
        }
        AvaloniaUiBrandImages? previous = _themeBrand;
        _themeBrand = replacement; _themeSnapshot = snapshot;
        _mark.Source = (_themeBrand ?? _brand)?.Resolve(_dark) ?? _fallback;
        previous?.Dispose();
    }

    internal void ApplyAppearance(bool dark, string version)
    {
        _dark = dark;
        string variant = AvaloniaUiBrandImages.ProductVariant(version);
        AvaloniaUiBrandImages? retired = null;
        if (_productVariant != variant && AvaloniaUiBrandImages.TryLoadProduct(variant) is { } replacement)
        {
            retired = _brand;
            _brand = replacement;
            _productVariant = variant;
        }
        _mark.Source = (_themeBrand ?? _brand)?.Resolve(dark) ?? _fallback;
        retired?.Dispose();
        Color surface = dark ? Color.FromRgb(13, 26, 36) : Color.FromRgb(248, 252, 255);
        Color mint = dark ? Color.FromRgb(80, 229, 195) : Color.FromRgb(14, 126, 134);
        _surface = new SolidColorBrush(surface);
        _outline = new SolidColorBrush(dark ? Color.FromRgb(46, 65, 78) : Color.FromRgb(196, 216, 227));
        _name.Foreground = new SolidColorBrush(dark ? Color.FromRgb(231, 244, 249) : Color.FromRgb(25, 48, 64));
        _logLabel.Foreground = new SolidColorBrush(mint);
        _version.Foreground = new SolidColorBrush(dark ? Color.FromRgb(137, 166, 181) : Color.FromRgb(95, 119, 137));
        _version.Text = "v" + version;
        ToolTip.SetTip(Header, "NexaCL " + _version.Text);
        if (_themeSnapshot?.Colors is { } colors)
        {
            _surface = ThemeBrush(colors.Background);
            _outline = ThemeBrush(colors.Accent with { Alpha = 90 });
            _name.Foreground = ThemeBrush(colors.Foreground);
            _logLabel.Foreground = ThemeBrush(colors.Accent);
            _version.Foreground = ThemeBrush(colors.Foreground with { Alpha = 180 });
        }
        _dismiss.Foreground = _version.Foreground;
        _cancel.Background = Brushes.Transparent;
        _cancel.BorderBrush = _outline;
        _cancel.Foreground = _name.Foreground;
        _retry.Background = _logLabel.Foreground;
        _retry.Foreground = _surface;
        ApplyLayout();
        ApplyStatus();
    }

    private void ApplyLayout()
    {
        // The normal splash is a single floating brand mark. Expand into a full
        // card only for recovery; never obscure a long diagnostic by ellipsizing it.
        bool hasArtwork = _mark.Source is not null;
        bool showIdentity = _failed || !hasArtwork;
        _mark.IsVisible = hasArtwork;
        bool bundled = _themeBrand is null && _brand is not null;
        bool badge = !_failed && bundled && _brand!.HasBadge;
        _mark.Width = _mark.Height = _failed ? 56 : !bundled ? StatusWidth : badge ? BadgedMarkSize : MarkSize;
        _mark.Margin = badge ? new Thickness(0, 0, BadgedMarkSize * 19 / 512, 0) : default;
        _identity.IsVisible = showIdentity;
        Header.ColumnDefinitions[0].Width = showIdentity ? GridLength.Auto : GridLength.Star;
        Header.ColumnDefinitions[1].Width = showIdentity ? GridLength.Star : GridLength.Auto;
        Header.HorizontalAlignment = !hasArtwork ? HorizontalAlignment.Center : HorizontalAlignment.Stretch;
        Background = showIdentity ? _surface : null;
        BorderBrush = showIdentity ? _outline : null;
        BorderThickness = new Thickness(showIdentity ? 1 : 0);
        Padding = new Thickness(showIdentity ? 20 : 0);
        BoxShadow = showIdentity ? Shadow : default;
        _statusSurface.Background = showIdentity ? null : _surface;
        _statusSurface.BorderBrush = showIdentity ? null : _outline;
        _statusSurface.BorderThickness = new Thickness(showIdentity ? 0 : 1);
        _statusSurface.BoxShadow = showIdentity ? default : Shadow;
        _statusSurface.Padding = showIdentity ? default : new Thickness(9, 3, _canCancel ? 3 : 9, 3);
        _statusSurface.HorizontalAlignment = showIdentity ? HorizontalAlignment.Stretch : HorizontalAlignment.Center;
        _statusSurface.Width = showIdentity ? double.NaN : StatusWidth;
        _stage.FontSize = _failed ? 13 : 12;
        _stage.TextAlignment = _failed ? TextAlignment.Left : TextAlignment.Center;
        _stage.TextWrapping = TextWrapping.Wrap;
        _stage.MaxLines = _failed ? 0 : 2;
        _stage.TextTrimming = _failed ? TextTrimming.None : TextTrimming.CharacterEllipsis;
        _stageViewport.Height = _failed ? 120 : 32;
        _stageViewport.VerticalScrollBarVisibility = _failed
            ? global::Avalonia.Controls.Primitives.ScrollBarVisibility.Auto
            : global::Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled;
        _buttons.IsVisible = _cancel.IsVisible = _canCancel && _failed;
        _dismiss.IsVisible = _canCancel && !_failed;
    }

    private static SolidColorBrush ThemeBrush(XsrUiColor color) => new SolidColorBrush(Color.FromArgb(color.Alpha, color.Red, color.Green, color.Blue));

    internal void SetStage(string stage, bool failed, bool canRetry)
    {
        _stageSource = stage;
        if (_failed != failed) { _failed = failed; ApplyLayout(); }
        AutomationProperties.SetLiveSetting(_stage, failed ? AutomationLiveSetting.Assertive : AutomationLiveSetting.Polite);
        string display = _localize(stage);
        _stage.Text = display.Length <= 1024 ? display : display[..1024];
        ToolTip.SetTip(_stageViewport, failed ? null : _stage.Text);
        _stageViewport.Offset = default;
        _retry.IsVisible = canRetry;
        _retry.IsEnabled = canRetry;
        _retry.IsDefault = canRetry;
        _logLink.IsVisible = failed;
        ApplyStatus();
    }

    internal void SetFailureLog(string? path)
    {
        _failureLog = path;
        _logLabel.Text = path is null ? _localize("日志文件不可用") : _localize("查看日志") + "：" + Path.GetFileName(path);
        _logLink.IsEnabled = path is not null;
        ToolTip.SetTip(_logLink, path);
    }

    private void ApplyStatus()
    {
        Color ink = _failed ? (_dark ? Color.FromRgb(255, 186, 130) : Color.FromRgb(153, 74, 24))
            : _dark ? Color.FromRgb(179, 206, 219) : Color.FromRgb(74, 101, 121);
        _stage.Foreground = !_failed || _themeSnapshot?.Colors is not null ? _name.Foreground : new SolidColorBrush(ink);
        _statusRing.Ink = _logLabel.Foreground ?? Brushes.DodgerBlue;
        _statusRing.Failed = _failed;
        if (_failed && _themeSnapshot?.Colors is null) _statusRing.Ink = new SolidColorBrush(ink);
        _statusRing.IsVisible = true;
        _statusRing.UpdateMotion();
    }

    internal void Relocalize(Func<string, string> localize)
    {
        _localize = localize;
        _cancel.Content = localize("取消并退出");
        AutomationProperties.SetName(_dismiss, localize("取消并退出"));
        ToolTip.SetTip(_dismiss, localize("取消并退出"));
        _retry.Content = localize("重试");
        SetFailureLog(_failureLog);
        SetStage(_stageSource, _failed, _retry.IsVisible);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _statusRing.Dispose();
        AvaloniaUiMotion.CancelAll(this);
        _mark.Source = null;
        _themeBrand?.Dispose();
        _brand?.Dispose();
        _fallback?.Dispose();
    }
}

using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Nexa.Xsr.Renderer;
using Nexa.Xsr.State;

namespace Nexa.Xsr.Renderer.Backend.Avalonia.Tests;

internal static partial class Program
{
    private static async Task WindowRestoresBoundsAndDefersCloseAsync(bool pumpHeadless)
    {
        var shell = XsrUiShellComposer.Compose(new XsrStateStoreBuilder().Build());
        shell.Renderer.ReducedMotion = true;
        var window = new AvaloniaUiShellWindow(shell);
        var actions = new AvaloniaUiPlatformActions { InitialWindowPlacement = new(872, 538, false) };
        actions.Attach(window);
        AssertTrue(window.CapturePlacement() is null);
        int prompts = 0;
        using var integration = new AvaloniaUiDesktopIntegration(window, () => { }, () => { }, text => text, () => null)
        { DeferWindowClose = () => { prompts++; return true; } };
        integration.Apply(new(true));
        window.Show();
        try
        {
            window.UpdateLayout();
            window.RequestWindowClose();
            AssertEqual(1, prompts);
            AssertTrue(window.IsVisible);
            window.Width += 24;
            window.Height += 12;
            Size requested = new(window.Width, window.Height);
            long deadline = Environment.TickCount64 + 2000;
            do
            {
                if (pumpHeadless)
                {
                    Dispatcher.UIThread.RunJobs();
                    AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                }
                else await Task.Delay(10).ConfigureAwait(true);
                window.UpdateLayout();
            } while (window.Bounds.Size != requested && Environment.TickCount64 < deadline);
            AssertEqual(requested, window.Bounds.Size);
            var resized = window.CapturePlacement()!.Value;
            AssertEqual(new AvaloniaUiWindowPlacement(896, 550, false), resized);
            window.WindowState = WindowState.Maximized;
            AssertEqual(resized with { Maximized = true }, window.CapturePlacement()!.Value);
            window.WindowState = WindowState.Minimized;
            AssertEqual(resized with { Maximized = true }, window.CapturePlacement()!.Value);
            window.RequestClose();
            AssertEqual(1, prompts);
            AssertEqual(resized with { Maximized = true }, actions.FinalWindowPlacement!.Value);
            Console.WriteLine("PASS: window restores normal bounds across maximize minimize and deferred close");
        }
        finally { if (window.IsVisible) window.RequestClose(); }
    }

    private static void StartupPreview(string directory)
    {
        Directory.CreateDirectory(directory);
        Application.Current!.Styles.Add(new FluentTheme());
        foreach (bool dark in new[] { false, true })
        {
            using var card = new AvaloniaUiStartupCard(text => text, () => { }, () => { });
            var window = new Window
            {
                Width = AvaloniaUiStartupCard.WindowWidth,
                Height = AvaloniaUiStartupCard.LoadingHeight,
                Background = Brushes.Transparent,
                RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light,
                Content = card,
            };
            card.ApplySplashMotion(AvaloniaUiThemeSplashMotion.None, true);
            card.ApplyAppearance(dark, "2.0.0.ci.123456");
            card.SetStage("正在加载界面", false, false);
            window.SetRenderScaling(2);
            window.Show();
            try
            {
                foreach (bool failure in new[] { false, true })
                {
                    if (failure)
                    {
                        window.Width = AvaloniaUiStartupCard.RecoveryWidth;
                        window.Height = AvaloniaUiStartupCard.FailureHeight;
                        card.SetFailureLog("launcher.log");
                        card.SetStage("无法读取启动器设置，请检查目录是否可用后重试。", true, true);
                    }
                    Dispatcher.UIThread.RunJobs();
                    window.UpdateLayout();
                    var mark = card.GetVisualDescendants().OfType<Image>().Single();
                    var ring = card.GetVisualDescendants().OfType<AvaloniaUiProgressRing>().Single();
                    AssertTrue(mark.Source is not null);
                    AssertEqual(card.PreferredWidth, window.Width);
                    if (failure) AssertEqual(56d, mark.Bounds.Width);
                    else
                    {
                        var pill = ring.GetVisualAncestors().OfType<Border>().First();
                        AssertEqual(136d, pill.Bounds.Width);
                        AssertTrue(Math.Abs(mark.Bounds.Width * 450 / 512 - pill.Bounds.Width) <= 1);
                        AssertTrue(pill.Bounds.Height is >= 36 and <= 42);
                    }
                    AssertEqual(mark.Bounds.Width, mark.Bounds.Height);
                    var markPosition = mark.TranslatePoint(default, window)!.Value;
                    var ringPosition = ring.TranslatePoint(default, window)!.Value;
                    AssertTrue(markPosition.Y + mark.Bounds.Height < ringPosition.Y);
                    if (!failure) AssertTrue(Math.Abs(markPosition.X + mark.Bounds.Width / 2 - window.ClientSize.Width / 2) <= 1);
                    foreach (var button in card.GetVisualDescendants().OfType<Button>().Where(button => button.IsEffectivelyVisible))
                    {
                        var origin = button.TranslatePoint(default, window)!.Value;
                        AssertTrue(origin.X >= 0 && origin.X + button.Bounds.Width <= window.ClientSize.Width);
                        AssertTrue(origin.Y >= 0 && origin.Y + button.Bounds.Height <= window.ClientSize.Height);
                    }
                    string prefix = dark ? "dark-" : "light-";
                    void Capture(string suffix)
                    {
                        Dispatcher.UIThread.RunJobs();
                        window.UpdateLayout();
                        using var bitmap = AssertNotNull(window.CaptureRenderedFrame());
                        bitmap.Save(Path.Combine(directory, prefix + suffix + ".png"), PngBitmapEncoderOptions.Default);
                    }
                    Capture(failure ? "recovery" : "splash");
                    if (failure) continue;
                    window.SetRenderScaling(1);
                    Capture("actual");
                    foreach (string channel in new[] { "alpha", "beta" })
                    {
                        card.ApplyAppearance(dark, "2.0.0." + channel + ".1");
                        card.SetStage("检查数据位置", false, false);
                        Capture(channel);
                        var status = ring.GetVisualAncestors().OfType<Border>().First();
                        AssertTrue(Math.Abs(mark.Bounds.Width * 469 / 512 - status.Bounds.Width) <= 1);
                    }
                    card.ApplyAppearance(dark, "2.0.0.ci.123456");
                    // Exercise typical startup text in all bundled languages at 1x.
                    foreach (string caption in new[] {
                        "正在加载界面", "启动中", "发现插件", "Plugins", "探索外掛",
                        "准备界面", "Interface", "準備介面", "恢复数据", "Recovery",
                        "復原資料", "检查数据位置", "Data folder", "檢查資料位置", "应用启动偏好",
                        "Preferences", "套用啟動偏好", "加载设置", "Settings", "載入設定",
                        "准备首次设置", "First setup", "準備初始設定", "准备布局", "Layout",
                        "準備版面", "读取本地版本", "Instances", "讀取本機版本", "检查新版",
                        "Updates", "檢查新版", "准备窗口", "Window", "準備視窗",
                        "加载首页", "Home", "載入首頁", "加载安装目录", "Installer",
                        "載入安裝目錄", "加载资源目录", "Resources", "載入資源目錄", "读取更新状态",
                        "Update state", "讀取更新狀態", "启动服务", "Services", "啟動服務"
                    })
                    {
                        card.SetStage(caption, false, false);
                        window.UpdateLayout();
                        var text = card.GetVisualDescendants().OfType<TextBlock>().Single(item => item.Text == caption);
                        AssertTrue(text.TextLayout.TextLines.All(line => !line.HasCollapsed));
                        AssertTrue(text.TextLayout.Height <= 33);
                    }
                    card.SetStage("加载初始页面资料", false, false);
                    Capture("long");
                    card.SetStage("Preferences", false, false);
                    Capture("english");
                    window.SetRenderScaling(2);
                }
            }
            finally { window.Close(); }
        }
    }
}

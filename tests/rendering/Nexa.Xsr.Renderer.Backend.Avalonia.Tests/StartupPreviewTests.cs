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
                        window.Height = AvaloniaUiStartupCard.FailureHeight;
                        card.SetFailureLog("launcher.log");
                        card.SetStage("无法读取启动器设置，请检查目录是否可用后重试。", true, true);
                    }
                    Dispatcher.UIThread.RunJobs();
                    window.UpdateLayout();
                    var mark = card.GetVisualDescendants().OfType<Image>().Single();
                    var ring = card.GetVisualDescendants().OfType<AvaloniaUiProgressRing>().Single();
                    AssertTrue(mark.Source is not null && mark.Bounds.Width >= (failure ? 56 : 168));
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
                    using var bitmap = AssertNotNull(window.CaptureRenderedFrame());
                    string name = (dark ? "dark-" : "light-") + (failure ? "recovery" : "splash") + ".png";
                    bitmap.Save(Path.Combine(directory, name), PngBitmapEncoderOptions.Default);
                }
            }
            finally { window.Close(); }
        }
    }
}

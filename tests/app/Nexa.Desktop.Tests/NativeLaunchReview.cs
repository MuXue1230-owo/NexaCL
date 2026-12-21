using Avalonia.Controls;
using Nexa.Desktop.Ui;
using Nexa.Services.Accounts;
using Nexa.Services.Minecraft.Launch;
using Nexa.Services.Settings;
using Nexa.Xsr;
using Nexa.Xsr.Renderer;
using Nexa.Xsr.Renderer.Backend.Avalonia;

namespace Nexa.Desktop.Tests;

internal static partial class Program
{
    private static readonly string[] LaunchReviewLocales = ["en", "zh-Hant"];
    private static readonly XsrUiSize[] LaunchReviewSizes = [new(1040, 740), new(850, 500)];

    private static int RunNativeLaunchReview(string output) =>
        AvaloniaUiStartupSession.RunApplicationOnMainThread(() => CaptureLaunchReviewAsync(Path.GetFullPath(output)));

    // Use the same recording route as the lifecycle tests. No game, account or Java request leaves the fixture.
    private static async Task<int> CaptureLaunchReviewAsync(string output)
    {
        Directory.CreateDirectory(output);
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        await using var startup = await AvaloniaUiStartupSession.StartWithAppearanceAsync([], true,
            new AvaloniaUiStartupAppearance(XsrUiThemeMode.Light, ReducedMotion: true), cancellationToken: timeout.Token);
        await startup.InvokeAsync(() =>
        {
            var window = new Window { Width = 1040, Height = 740, ShowInTaskbar = false };
            window.Show();
            try
            {
                foreach (string locale in LaunchReviewLocales)
                    CaptureLocalizedControls(window, output, locale);
                var route = new RecordingStartRoute { Hang = true };
                using var fixture = ComposeLaunchOverlayFixture(route);
                var shell = fixture.Shell;
                shell.Renderer.ReducedMotion = true;
                fixture.Controller.WaitUntilIdle().GetAwaiter().GetResult();
                Capture("ready", "LaunchButton");
                Emit(fixture.Intents, "ui.account.switch");
                Capture("accounts", "account-row:1");
                Emit(fixture.Intents, "ui.account.close");
                SelectFirstAccountAndLaunch(fixture, route);
                var publisher = new MinecraftLaunchProgressPublisher(fixture.Store);
                Capture("starting", "LaunchingCancelButton");
                publisher.Report(new("get_java", 0.4));
                Capture("running", "LaunchProgressFill");
                using var bubble = new DesktopTaskBubblePresenter(shell, fixture.Store);
                Emit(fixture.Intents, "ui.page.back");
                Capture("background", "LaunchButtonProgress");
                Emit(fixture.Intents, "ui.launch.restore");
                publisher.RequestAcquisition("java-runtime-gamma", 17, Array.AsReadOnly<int>([17, 21]));
                Capture("java-prompt", "DialogAlternate");
                var scene = shell.Render(new(850, 500));
                AssertTrue(shell.Renderer.Activate(FindByKey(shell, scene, "DialogAlternate").Entity));
                Capture("java-choice", "JavaChoice17");

                void Capture(string stage, string required)
                {
                    foreach (bool dark in InstallPreviewThemes)
                    {
                        shell.Renderer.ColorScheme = new(dark);
                        foreach (var size in LaunchReviewSizes)
                        {
                            shell.Render(size);
                            var rendered = CaptureNativeReviewScene(window, shell, size,
                                Path.Combine(output, $"launch-{stage}-{(dark ? "dark" : "light")}-{size.Width}.png"));
                            var action = FindByKey(shell, rendered, required);
                            AssertContains(new XsrUiRect(0, 0, size.Width, size.Height), action.Rect);
                        }
                    }
                }
            }
            finally { window.Content = null; window.Close(); }
        }, timeout.Token);
        return 0;
    }

    private static void CaptureLocalizedControls(Window window, string output, string locale)
    {
        using var resources = new NativeResourcePreviewHarness();
        var fixture = resources.Fixture;
        var shell = fixture.Shell;
        using var language = new DesktopLanguageSession(shell, fixture.Store, "zh-CN");
        AssertTrue(fixture.Foundation.Host.SettingsPolicy.Set(new("general.language", SettingsLayer.Global,
            new(SettingsOverrideMode.Custom, locale))).IsSuccess);
        shell.Renderer.ReducedMotion = true;
        shell.Renderer.ColorScheme = new(locale == "zh-Hant");
        var size = new XsrUiSize(810, 600);
        resources.Complete(0, hasMore: false);
        AssertTrue(SpinWait.SpinUntil(() => { shell.Render(size); return resources.Rows.Length > 0; }, TimeSpan.FromSeconds(5)));
        Capture("filters", "ResourceHideLibraries");
        Emit(fixture.Intents, "ui.navigation.launch");
        shell.Render(size);
        // A locked key store must keep its full recovery instructions instead of showing the empty state.
        var profiles = fixture.Store.Resolve(AccountService.ProfilesKey);
        fixture.Store.MarkAvailability(profiles, XsrStateAvailability.Unavailable);
        Capture("locked", "AccountHint");
        var locked = shell.Render(size);
        AssertFalse(HasKey(shell, locked, "AccountEmptyAdd"));
        AssertFalse(HasKey(shell, locked, "AccountStatusIcon"));
        AssertEqual("lucide/triangle-alert", FindByKey(shell, locked, "AccountStorageWarning").ImageSource);
        var warning = FindByKey(shell, locked, "AccountHint");
        AssertTrue(warning.Text!.Contains('\n'));
        using var nativeText = new AvaloniaUiThemeTextLayout(0);
        var style = warning.VisualStyle;
        var measured = nativeText.Measure(new(warning.Text, warning.FontFamily, style.FontSize,
            style.FontWeight > 0 ? style.FontWeight : 400, warning.Rect.Width)).Size;
        AssertTrue(measured.Height <= warning.Rect.Height + .5);
        AssertContains(FindByKey(shell, locked, "AccountStatus").Rect, warning.Rect);
        AssertTrue(warning.Rect.Y + warning.Rect.Height <= FindByKey(shell, locked, "AccountImport").Rect.Y);
        fixture.Store.MarkAvailability(profiles, XsrStateAvailability.Available);
        SeedFixtureOwner(fixture);
        shell.Render(size);
        Emit(fixture.Intents, "ui.account.add");
        Capture("providers", "ProviderNide8");
        Emit(fixture.Intents, "ui.account.offline");
        Capture("offline", "OfflineName");
        Emit(fixture.Intents, "ui.account.close");
        using var settings = new SettingsPageController(shell, fixture.Intents, fixture.Foundation.Queries,
            fixture.Foundation.Commands, fixture.Store, fixture.Feedback);
        fixture.Controller.SettingsPage = settings.Page;
        Emit(fixture.Intents, "ui.navigation.settings");
        AssertTrue(SpinWait.SpinUntil(() => HasKey(shell, shell.Render(size), "SettingsNav.general"), TimeSpan.FromSeconds(5)));
        Capture("general", "SettingsNav.general");

        void Capture(string name, string required)
        {
            shell.Render(size);
            var scene = CaptureNativeReviewScene(window, shell, size, Path.Combine(output, $"controls-{name}-{locale}.png"));
            AssertContains(new XsrUiRect(0, 0, size.Width, size.Height), FindByKey(shell, scene, required).Rect);
        }
    }
}

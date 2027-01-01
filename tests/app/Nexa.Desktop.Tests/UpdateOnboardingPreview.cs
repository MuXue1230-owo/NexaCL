using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Nexa.Desktop.Ui;
using Nexa.Services.Updates;
using Nexa.Sidecar.Protocol;
using Nexa.Xsr;
using Nexa.Xsr.Renderer;
using Nexa.Xsr.Renderer.Backend.Avalonia;
using Nexa.Xsr.Renderer.Nxml;
using Nexa.Xsr.Runtime;

namespace Nexa.Desktop.Tests;

internal static partial class Program
{
    private static readonly string[] UpdatePreviewPhases = ["downloading", "failed", "restart"];
    private static readonly string[] OnboardingPreviewPages = ["SidecarOnboardingStart", "SidecarOnboardingEnd"];
    private static async Task UpdateOnboardingPreview(string output, bool requiredUpdate = false, bool privacy = false)
    {
        Directory.CreateDirectory(output);
        await using var startup = await AvaloniaUiStartupSession.StartWithAppearanceAsync([], true,
            new AvaloniaUiStartupAppearance(XsrUiThemeMode.Light, ReducedMotion: true));
        await startup.InvokeAsync(async () =>
        {
            using var fixture = new LaunchPageFixture(new ImmediateInstanceSource([]));
            await using var previewTheme = await DefaultPreviewTheme.LoadAsync(fixture);
            var shell = fixture.Shell; shell.Renderer.ReducedMotion = true;
            using var settings = new SettingsPageController(shell, fixture.Intents, fixture.Foundation.Queries,
                fixture.Foundation.Commands, fixture.Store, fixture.Feedback);
            settings.ThemeSession = previewTheme.Settings;
            fixture.Controller.SettingsPage = settings.Page;
            var queries = new XsrQueryRouterBuilder();
            NexaUpdateOffer? offer = null;
            queries.Register<NexaUpdateQuery, NexaUpdateStatus>(NexaUpdateContract.Check, (_, _) =>
                new(XsrResult.Success(new NexaUpdateStatus(offer))));
            var required = new RequiredUpdateControl();
            var launcher = new QueuedLauncherFixture([], new("2.0.0.alpha.36", "alpha", "complete", true, true));
            if (requiredUpdate)
            {
                settings.ConfigureUpdates(RequiredUpdateRouter(RequiredOffer), new("2.0.0.alpha.6", "win-x64", "alpha"),
                    _ => { }, required, () => { }, exit: () => { });
                settings.ConfigureBackgroundUpdates(true, () => { });
            }
            else settings.ConfigureUpdates(queries.Build(new NoopDispatchObserver()), new("2.0.0.alpha.36", "win-x64", "alpha"), _ => { }, launcher, () => { });
            var updates = new PreviewSidecarUpdates();
            var market = new SidecarUpdateItem("Nexa.Cloud.Market.Sidecar", "1.2.1", null, "current", false);
            updates.Snapshot = new("checked", [market]);
            settings.ConfigureSidecarUpdates(updates, () => { }, () => new Dictionary<string, SidecarUpdateRegistration> { [market.Id] = new("Nexa Cloud Market", market.CurrentVersion) });
            if (!requiredUpdate)
            {
                Emit(fixture.Intents, "ui.navigation.settings");
                var scene = shell.Render(new(1040, 760));
                Emit(fixture.Intents, "ui.settings.section", FindByKey(shell, scene, "SettingsNav.advanced").Entity);
            }
            var window = new Window { Width = 1040, Height = 760, ShowInTaskbar = false };
            window.Show();
            try
            {
                if (privacy)
                {
                    void Navigate(string section)
                    {
                        var current = shell.Render(new(1040, 760));
                        Emit(fixture.Intents, "ui.settings.section", FindByKey(shell, current, "SettingsNav." + section).Entity);
                        shell.Render(new(1040, 760));
                    }
                    Navigate("privacy");
                    await Capture("privacy-stable");
                    Navigate("game");
                    settings.TelemetryRequired = true;
                    Navigate("privacy");
                    await Capture("privacy-preview");
                    var scene = shell.Render(new(1040, 760));
                    Emit(fixture.Intents, "ui.settings.management.action", FindByKey(shell, scene, "SettingsPrivacyDetails").Entity);
                    await Capture("privacy-details");
                    return;
                }
                if (requiredUpdate)
                {
                    RequiredDecision(fixture, "立即更新");
                    await Capture("required");
                    ClickRequiredAction(fixture, "Accept", "accept");
                    RequiredDecision(fixture, "重试");
                    await Capture("required-retry");
                    ClickRequiredAction(fixture, "Accept", "accept");
                    await Capture("required-progress");
                    required.Complete();
                    RequiredDecision(fixture, "重新启动");
                    await Capture("required-ready");
                    return;
                }
                void ClickUpdate(string key)
                {
                    var current = shell.Render(new(1040, 760));
                    AssertTrue(shell.Renderer.Activate(FindByKey(shell, current, key).Entity));
                    shell.Render(new(1040, 760));
                }
                await Capture("update-current");
                var available = market with { AvailableVersion = "1.3.0", Phase = "available", CanInstall = true };
                updates.Snapshot = new("checked", [available]);
                await Capture("update-component");
                updates.Snapshot = new("checked", [market]);
                offer = new("2.0.0.alpha.37", "https://example.invalid/setup", "https://example.invalid/zip", "https://example.invalid/notes");
                ClickUpdate("SettingsCheckUpdate");
                await Capture("update-launcher");
                ClickUpdate("SettingsUpdateMore");
                await Capture("update-options");
                var language = new UiLocalizationCatalog();
                language.SetLanguage("en");
                shell.Renderer.TextLocalizer = language.Translate;
                await Capture("update-options-en");
                shell.Renderer.TextLocalizer = null;
                ClickUpdate("SettingsUpdateMore");
                updates.Snapshot = new("failed", [market]);
                await Capture("update-partial");
                updates.Snapshot = new("checked", [available]);
                await Capture("update-center");
                foreach (string phase in UpdatePreviewPhases)
                {
                    updates.Snapshot = new("checked", [available with { Phase = phase, CanInstall = phase == "failed", Progress = .42 }]);
                    await Capture("sidecar-" + phase);
                }
                updates.Snapshot = new("checked", [market]);
                ClickUpdate("SettingsInstallAllUpdates");
                await Capture("update-progress");
                launcher.Complete();
                await Capture("update-restart");
                foreach (string name in OnboardingPreviewPages)
                {
                    var page = NxmlUiLoader.LoadDetached(DesktopMarkup.Load(name + ".nxml"), shell.Tree, fixture.Store);
                    shell.Stage.Navigation.Replace(page); await Capture(name);
                }
            }
            finally { window.Close(); }
            async Task Capture(string name)
            {
                foreach (int width in SidecarPreviewWidths)
                    foreach (bool dark in WardrobePreviewThemes)
                    {
                        await previewTheme.SetDarkAsync(dark);
                        using var surface = previewTheme.CreateSurface(width, 700);
                        window.Content = surface;
                        surface.Measure(new Size(width, 700)); surface.Arrange(new Rect(0, 0, width, 700));
                        for (int frame = 0; frame < 4; frame++) surface.CommitScene();
                        window.UpdateLayout(); surface.UpdateLayout(); await Task.Delay(100);
                        using var bitmap = new RenderTargetBitmap(new PixelSize(width, 700), new Vector(96, 96));
                        bitmap.Render(surface);
                        string stem = $"{name}-{width}-{(dark ? "dark" : "light")}";
                        bitmap.Save(Path.Combine(output, stem + ".png"), PngBitmapEncoderOptions.Default);
                        File.WriteAllLines(Path.Combine(output, stem + ".txt"), surface.Scene!.Nodes.Select(n => $"{shell.Tree.Name(n.Entity)} | {n.Rect} | {n.Text}"));
                    }
            }
        });
    }
    private sealed class PreviewSidecarUpdates : ISidecarUpdateControl
    {
        public SidecarUpdateSnapshot Snapshot { get; set; } = new("initial", []);
        public Exception? CheckError { get; set; }
        public Task CheckAsync(string channel, CancellationToken token) => CheckError is null ? Task.CompletedTask : Task.FromException(CheckError);
        public Task InstallAsync(string id, CancellationToken token) => Task.CompletedTask;
    }
}

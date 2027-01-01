using Nexa.Desktop.Ui;
using Nexa.Services.Composition;
using Nexa.Services.Settings;
using Nexa.Services.Themes;
using Nexa.Xsr;
using Nexa.Xsr.Renderer.Backend.Avalonia;
using Nexa.Xsr.Runtime;

namespace Nexa.Desktop.Tests;

internal static partial class Program
{
    // A preview must use the shipped package and its native assets, including after a mode change.
    private sealed class DefaultPreviewTheme : IAsyncDisposable
    {
        private readonly LaunchPageFixture _fixture;
        private readonly AvaloniaUiPlatformActions _platform;
        private readonly ThemePackageService _service;
        private readonly DesktopAppearanceSession _appearance;
        private readonly DesktopThemeSession _session;
        private readonly bool _offscreen;

        private DefaultPreviewTheme(LaunchPageFixture fixture, AvaloniaUiPlatformActions? platform)
        {
            _fixture = fixture;
            _offscreen = platform is null;
            _platform = platform ?? new();
            var queries = WorldFixtureQueries(fixture);
            var commands = new XsrCommandRouterBuilder();
            AssertTrue(fixture.Foundation.Commands.TryResolve(SettingsPolicyContract.SetCommand, out var set));
            commands.Register<SettingsMutation>(SettingsPolicyContract.SetCommand, (mutation, token) =>
                new(fixture.Foundation.Commands.Dispatch(set, mutation, cancellationToken: token).Completion));
            _service = ThemesRuntime.Register(queries, commands, fixture.TemporaryDirectory,
                Path.Combine(AppContext.BaseDirectory, "Themes", "BuiltIn"), DesktopThemeSession.SupportedCapabilities());
            var effective = new DesktopEffectiveAppearanceSource();
            _appearance = new(fixture.Shell, fixture.Store, _platform, effectiveAppearance: effective);
            _session = new(queries.Build(new NoopDispatchObserver()), commands.Build(new NoopDispatchObserver()),
                fixture.Store, fixture.Shell, _platform, effective, Console.Error.WriteLine);
        }

        internal static async Task<DefaultPreviewTheme> LoadAsync(LaunchPageFixture fixture,
            AvaloniaUiPlatformActions? platform = null)
        {
            var theme = new DefaultPreviewTheme(fixture, platform);
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                await theme._session.PrepareStartupAsync(timeout.Token);
                fixture.Shell.Render(new(1040, 700));
                theme.Verify();
                var package = theme._session.Snapshot.Current.Selection!;
                Console.WriteLine($"Preview theme {package.ThemeId} {package.Version} ({package.SourceIdentity})");
                return theme;
            }
            catch { await theme.DisposeAsync(); throw; }
        }

        internal IDesktopThemeSettingsSession Settings => _session;
        internal AvaloniaUiThemeStartupSnapshot? StartupSnapshot => _session.StartupSnapshot;

        internal async Task SetDarkAsync(bool dark)
        {
            var renderer = _fixture.Shell.Renderer;
            long prior = renderer.ThemeActivationGeneration;
            bool changed = _session.Snapshot.IsDark != dark;
            if (!changed && renderer.ColorScheme.IsDark == dark && !_session.Snapshot.Busy)
            {
                Verify();
                return;
            }
            AssertTrue(_fixture.Foundation.Host.SettingsPolicy.Set(new("appearance.theme-mode", SettingsLayer.Global,
                new(SettingsOverrideMode.Custom, dark ? "1" : "0"))).IsSuccess);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            do
            {
                await Task.Delay(8, timeout.Token);
                _fixture.Shell.Render(new(1040, 700));
            } while (_session.Snapshot.Busy || _session.Snapshot.IsDark != dark || renderer.ColorScheme.IsDark != dark
                || (changed && renderer.ThemeActivationGeneration <= prior));
            Verify();
        }

        private void Verify()
        {
            VerifyBuiltIn(_fixture, _session, _platform);
        }

        internal static void VerifyBuiltIn(LaunchPageFixture fixture, DesktopThemeSession session, AvaloniaUiPlatformActions platform)
        {
            var renderer = fixture.Shell.Renderer;
            var snapshot = session.Snapshot;
            if (snapshot.PresentedSourceIdentity != "builtin" || snapshot.Current.Selection?.ThemeId != "nexa.builtin"
                || renderer.ThemeActivationGeneration <= 0 || renderer.ThemeStyleComputeCount == 0
                || renderer.ThemeActivationGeneration != platform.ThemeAppearanceGeneration)
                throw new InvalidOperationException("Preview requires the active built-in theme and matching native resources.");
        }

        internal AvaloniaUiSceneSurface CreateSurface(double width, double height)
        {
            Verify();
            var surface = new AvaloniaUiSceneSurface(_fixture.Shell) { Width = width, Height = height };
            try { _platform.AttachThemeAppearance(surface); return surface; }
            catch { surface.Dispose(); throw; }
        }

        public async ValueTask DisposeAsync()
        {
            try { await _session.DisposeAsync(); }
            finally
            {
                _appearance.Dispose();
                if (_offscreen && _platform.ThemeAppearanceGeneration >= 0)
                    _platform.ClearThemeAppearance(_platform.ThemeAppearanceGeneration + 1)?.Dispose();
                _service.Dispose();
            }
        }
    }
}

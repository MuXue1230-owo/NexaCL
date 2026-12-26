using Nexa.Desktop.Ui;
using Nexa.Services.Logging;
using Nexa.Services.Settings;
using Nexa.Xsr.Renderer;

namespace Nexa.Desktop.Tests;

internal static partial class Program
{
    private static void PrivacySharingExplainsBothTiersAndEditsStableOnly()
    {
        foreach (bool required in new[] { false, true })
        {
            using var fixture = new LaunchPageFixture(new ImmediateInstanceSource([]));
            using var settings = new SettingsPageController(fixture.Shell, fixture.Intents, fixture.Foundation.Queries,
                fixture.Foundation.Commands, fixture.Store, fixture.Feedback)
            { TelemetryRequired = required };
            fixture.Shell.Renderer.ReducedMotion = true;
            fixture.Shell.Stage.Navigation.Replace(settings.Page);
            var scene = fixture.Shell.Render(new(900, 600));
            Emit(fixture.Intents, "ui.settings.section", FindByKey(fixture.Shell, scene, "SettingsNav.privacy").Entity);
            scene = fixture.Shell.Render(new(900, 600));
            AssertTrue(HasKey(fixture.Shell, scene, "SettingsPrivacyNecessary"));
            AssertEqual(required, HasKey(fixture.Shell, scene, "SettingsPrivacyRequired"));
            const string selector = "SettingsSelector.diagnostics.telemetry";
            AssertEqual(!required, HasKey(fixture.Shell, scene, selector));
            if (!required)
            {
                foreach (string value in new[] { "true", "false" })
                {
                    Activate(selector);
                    AssertTrue(SpinWait.SpinUntil(() =>
                        fixture.Foundation.Host.SettingsPolicy.Read(new()).Value!.Values
                            .Any(item => item.Key == "diagnostics.telemetry" && item.Value.Value == value),
                        TimeSpan.FromSeconds(5)));
                    scene = fixture.Shell.Render(new(900, 600));
                }
            }
            Activate("SettingsPrivacyDetails");
            var dialog = fixture.Feedback.Snapshot().Dialog!;
            AssertEqual("settings.privacy.scope", dialog.Key);
            AssertTrue(dialog.Message.Contains("时间、事件类型、版本、系统、架构和结果", StringComparison.Ordinal));
            AssertTrue(dialog.Message.Contains("模组清单", StringComparison.Ordinal));

            void Activate(string key)
            {
                var entity = FindByKey(fixture.Shell, scene, key).Entity;
                AssertTrue(fixture.Shell.Renderer.Focus(entity, showIndicator: true));
                AssertTrue(fixture.Shell.Renderer.HandleKey(XsrUiKey.Enter));
                scene = fixture.Shell.Render(new(900, 600));
            }
        }
    }

    private static void LogPreferencesUseSettingsControlsAndApplyImmediately()
    {
        using var fixture = new LaunchPageFixture(new ImmediateInstanceSource([]));
        using var settings = new SettingsPageController(fixture.Shell, fixture.Intents, fixture.Foundation.Queries,
            fixture.Foundation.Commands, fixture.Store, fixture.Feedback);
        fixture.Shell.Renderer.ReducedMotion = true; fixture.Shell.Stage.Navigation.Replace(settings.Page);
        var scene = fixture.Shell.Render(new(1000, 900));
        Emit(fixture.Intents, "ui.settings.section", FindByKey(fixture.Shell, scene, "SettingsNav.privacy").Entity);
        scene = fixture.Shell.Render(new(1000, 900));
        var selector = FindByKey(fixture.Shell, scene, "SettingsSelector.diagnostics.log-level").Entity;
        AssertTrue(fixture.Shell.Tree.GetComponent<XsrUiSegmentedTrack>(selector) is not null);
        Emit(fixture.Intents, "ui.settings.choice", FindByKey(fixture.Shell, scene, "SettingsOption.diagnostics.log-level.1").Entity);
        fixture.Shell.Render(new(1000, 900));
        AssertTrue(SpinWait.SpinUntil(() => fixture.Foundation.Host.Logging.MaximumLevel == LogLevel.Warn, TimeSpan.FromSeconds(5)));
        scene = fixture.Shell.Render(new(1000, 900));
        var input = FindByKey(fixture.Shell, scene, "SettingsInput.diagnostics.log-lines").Entity;
        fixture.Shell.Renderer.Focus(input); fixture.Shell.Renderer.SetTextInputValue(input, "60");
        Emit(fixture.Intents, "ui.settings.edit", FindByKey(fixture.Shell, scene, "SettingsEdit.diagnostics.log-lines").Entity);
        fixture.Shell.Render(new(1000, 900));
        AssertTrue(SpinWait.SpinUntil(() => fixture.Foundation.Host.Logging.RetentionLimit == 60, TimeSpan.FromSeconds(5)));
        AssertEqual(input, fixture.Shell.Renderer.Focused);
        AssertEqual("60", fixture.Foundation.Host.SettingsPolicy.Read(new()).Value!.Values.Single(item => item.Key == "diagnostics.log-lines").Value.Value);
    }
}

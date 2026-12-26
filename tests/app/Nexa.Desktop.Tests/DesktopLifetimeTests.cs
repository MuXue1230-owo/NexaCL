using Nexa.Desktop.Ui;
using Nexa.Services.Files;
using Nexa.Services.Settings;
using Nexa.Xsr.Renderer.Backend.Avalonia;

namespace Nexa.Desktop.Tests;

internal static partial class Program
{
    private static void FirstCloseRemembersBothTrayAndExit()
    {
        foreach (bool background in new[] { false, true })
        {
            using var fixture = new LaunchPageFixture(new ImmediateInstanceSource([]));
            using var closed = new ManualResetEventSlim();
            using var hidden = new ManualResetEventSlim();
            var feedback = fixture.Feedback;
            DesktopClosePreference Create() => new(feedback, fixture.Foundation.Queries, fixture.Foundation.Commands, closed.Set, hidden.Set);
            var prompt = Create();
            Guid other = feedback.ShowMessageDialog("other", "Installation", "Still running");
            AssertTrue(prompt.Defer());
            AssertEqual(other, feedback.Snapshot().Dialog!.Id);
            feedback.ResolveDialog(other, true);
            AssertTrue(SpinWait.SpinUntil(() => prompt.Defer() && feedback.Snapshot().Dialog?.Key == "desktop.close", TimeSpan.FromSeconds(5)));
            var first = feedback.Snapshot().Dialog!;
            AssertEqual(DesktopDialogIcon.Power, first.Icon);
            AssertTrue(prompt.Defer());
            AssertEqual(first.Id, feedback.Snapshot().Dialog!.Id);
            feedback.ResolveDialog(first.Id, false);
            AssertFalse(hidden.IsSet || closed.IsSet);
            AssertTrue(prompt.Defer());
            AssertTrue(SpinWait.SpinUntil(() => feedback.Snapshot().Dialog?.Key == "desktop.close", TimeSpan.FromSeconds(5)));
            var decision = feedback.Snapshot().Dialog!;
            AssertTrue(decision.Id != first.Id && !string.IsNullOrWhiteSpace(decision.AlternateLabel));
            if (background) feedback.ResolveDialog(decision.Id, true);
            else AssertTrue(feedback.InvokeDialogAlternate(decision.Id));
            AssertTrue((background ? hidden : closed).Wait(TimeSpan.FromSeconds(5)));
            AssertFalse((background ? closed : hidden).IsSet);
            AssertTrue(feedback.Snapshot().Dialog is null);
            var settings = CommittedSettingsRead.QueryAsync(fixture.Foundation.Queries, default).AsTask().GetAwaiter().GetResult();
            var preference = settings!.Values.Single(item => item.Key == "general.close-to-tray");
            AssertEqual(SettingsLayer.Global, preference.Source);
            AssertEqual(background ? "true" : "false", preference.Value.Value);
            // Even an explicit exit (the default value) must not reopen the question.
            closed.Reset();
            hidden.Reset();
            AssertTrue(Create().Defer());
            AssertTrue((background ? hidden : closed).Wait(TimeSpan.FromSeconds(5)));
            AssertTrue(feedback.Snapshot().Dialog is null);
        }
    }

    private static void WindowSizeSurvivesRestartWithBoundedInvalidInput()
    {
        using var fixture = new LaunchPageFixture(new ImmediateInstanceSource([]));
        var folders = new AppFolders(fixture.TemporaryDirectory);
        AvaloniaUiWindowPlacement? Read() => Nexa.Desktop.Program.ReadWindowPlacementAsync(folders).GetAwaiter().GetResult();
        void Save(AvaloniaUiWindowPlacement placement) => Nexa.Desktop.Program.SaveWindowPlacementAsync(folders, placement).GetAwaiter().GetResult();
        AssertTrue(Read() is null);
        var original = new AvaloniaUiWindowPlacement(1004.25, 642.5, true);
        Save(original);
        AssertEqual(original, Read()!.Value);
        Save(new(double.NaN, 0, false));
        AssertEqual(original, Read()!.Value);
        foreach (var invalid in new[]
        {
            "[]", "{", new string(' ', 1025),
            """{"schema":1,"width":100,"height":false,"maximized":false}""",
            """{"schema":1,"width":1e300,"height":768,"maximized":true}""",
            """{"schema":2,"width":1280,"height":768,"maximized":false}""",
        })
        {
            File.WriteAllText(folders.ResolveSafePath(FolderNames.Settings, "window.json"), invalid);
            AssertTrue(Read() is null);
        }
        Save(original with { Maximized = false });
        AssertEqual(original with { Maximized = false }, Read()!.Value);
    }
}

using Nexa.Services.Settings;
using Nexa.Xsr;
using Nexa.Xsr.Runtime;

namespace Nexa.Desktop.Ui;

/// <summary>Resolve the first ordinary close without interrupting explicit exits or other modal decisions.</summary>
internal sealed class DesktopClosePreference(DesktopFeedbackService feedback, XsrQueryRouter queries,
    XsrCommandRouter commands, Action close, Action hide)
{
    private const string Key = "general.close-to-tray";
    private int _pending;
    private volatile bool _decided;

    internal bool Defer()
    {
        if (_decided || feedback.Stopping.IsCancellationRequested) return false;
        if (Interlocked.Exchange(ref _pending, 1) == 0) _ = AskAsync();
        return true;
    }

    private async Task AskAsync()
    {
        bool shown = false;
        try
        {
            var settings = await CommittedSettingsRead.QueryAsync(queries, feedback.Stopping).ConfigureAwait(false);
            if (feedback.Stopping.IsCancellationRequested) return;
            var current = settings?.Values.FirstOrDefault(item => item.Key == Key);
            // Explicit "exit" is a stored global override even though it equals the built-in value.
            if (current is not { Source: SettingsLayer.Builtin } || !commands.TryResolve(SettingsPolicyContract.SetCommand, out var route))
            {
                _decided = true;
                if (current?.Value.Value == "true") hide(); else close();
                return;
            }
            Guid dialogId = Guid.Empty;
            shown = feedback.TryShowDecisionDialog("desktop.close", ProductPresentationText.Raw("native.desktop.close.title"),
                ProductPresentationText.Raw("native.desktop.close.message"), ProductPresentationText.Raw("native.desktop.close.background"),
                ProductPresentationText.Raw("native.common.cancel"), accepted =>
                {
                    if (accepted) _ = SaveAsync(route, true);
                    else Interlocked.Exchange(ref _pending, 0);
                }, out dialogId, alternateLabel: ProductPresentationText.Raw("native.desktop.exit"),
                alternate: () => { if (feedback.DismissDialog(dialogId)) _ = SaveAsync(route, false); },
                icon: DesktopDialogIcon.Power);
        }
        catch (OperationCanceledException) when (feedback.Stopping.IsCancellationRequested) { }
        finally { if (!shown) Interlocked.Exchange(ref _pending, 0); }
    }

    private async Task SaveAsync(XsrCommandId route, bool background)
    {
        try
        {
            var mutation = new SettingsMutation(Key, SettingsLayer.Global, new(SettingsOverrideMode.Custom, background ? "true" : "false"));
            var result = await commands.Dispatch(route, mutation, cancellationToken: feedback.Stopping).Completion.ConfigureAwait(false);
            if (feedback.Stopping.IsCancellationRequested) return;
            _decided = true;
            if (!result.IsSuccess)
            {
                feedback.Warn(ProductPresentationText.Raw("native.desktop.close.save-failed"));
                return;
            }
            if (background) hide(); else close();
        }
        catch (OperationCanceledException) when (feedback.Stopping.IsCancellationRequested) { }
        finally { Interlocked.Exchange(ref _pending, 0); }
    }
}

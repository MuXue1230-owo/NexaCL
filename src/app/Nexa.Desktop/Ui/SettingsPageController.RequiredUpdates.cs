using Nexa.Services;
using Nexa.Services.Updates;

namespace Nexa.Desktop.Ui;

internal sealed partial class SettingsPageController
{
    private enum RequiredAction { Install, Retry, Progress, Restart, Manual }

    private Action? _exitForRequiredUpdate;
    private NexaUpdateOffer? _requiredTarget;
    private Guid _requiredDialog;
    private (RequiredAction Action, bool LinkFailed) _requiredView;
    private bool _requiredInstallFailed, _requiredLinkFailed;

    private bool RequiredUpdateReady => _automaticStatus is { Phase: "complete" } status
        && status.Version == _requiredTarget?.Version && status.Channel == _updateOfferChannel && _restartForUpdate is not null;

    private void SetRequiredUpdate(NexaUpdateOffer? offer)
    {
        if (_instanceDirectory is not null) return;
        if (_requiredDialog != default) _feedback.DismissDialog(_requiredDialog);
        _requiredDialog = default;
        _requiredTarget = null;
        _intents.RequiresDialogDecision = false;
        _requiredInstallFailed = _requiredLinkFailed = false;
        // Discovery owns publisher verification. The presentation boundary also
        // checks that the current selection still has a safe manual recovery path.
        if (offer is not { IsRequired: true } || _updateQuery is not { } query
            || _exitForRequiredUpdate is null || _openUpdateLink is null
            || !UpdateVersion.TryParse(query.CurrentVersion, out var current) || current.Stage == UpdateVersionStage.Ci
            || !UpdateVersion.TryParse(offer.Version, out var target) || target <= current || target.Major != 2
            || target.ToString() != offer.Version || LauncherBuildIdentity.Parse(offer.Version).Channel != query.Channel
            || !OfficialReleasePage(offer)) return;
        _requiredTarget = offer;
        _intents.RequiresDialogDecision = true;
        _updateOnClose = _backgroundOfferPending = _backgroundInstall = false;
        _pendingUpdatePrompt = null;
        _afterLauncherInstall = AfterLauncherInstall.None;
    }

    private static bool OfficialReleasePage(NexaUpdateOffer offer)
    {
        return Matches(LauncherRepository.Url) || Matches(LauncherRepository.UpdatesUrl);
        bool Matches(string repository) => offer.ReleaseUrl == repository + "/releases/tag/v" + offer.Version
            || offer.ReleaseUrl == repository + "/releases/tag/" + offer.Version;
    }

    private RequiredAction RequiredUpdateAction()
    {
        if (AutomaticUpdateInProgress) return RequiredAction.Progress;
        if (RequiredUpdateReady) return RequiredAction.Restart;
        if (!CanInstallLauncher || _restartForUpdate is null || _automaticStatus?.Phase == "rolledback")
            return RequiredAction.Manual;
        return _requiredInstallFailed ? RequiredAction.Retry : RequiredAction.Install;
    }

    // Keep the existing modal and shell intent owners. An intervening decision,
    // such as pausing a game installation during exit, retains its own lifetime.
    private void PresentRequiredUpdate()
    {
        if (_requiredTarget is not { } offer || _disposed) return;
        var action = RequiredUpdateAction();
        if (_requiredDialog != default && _requiredView == (action, _requiredLinkFailed) && _feedback.IsShowing(_requiredDialog)) return;
        if (_requiredDialog != default) _feedback.DismissDialog(_requiredDialog);
        _requiredDialog = default;
        bool manual = action is RequiredAction.Manual or RequiredAction.Progress;
        string message = _requiredLinkFailed
            ? CustomFormat("UpdateManualLink", new() { ["url"] = offer.ReleaseUrl })
            : action switch
            {
                RequiredAction.Progress => CustomCopy("update.installing"),
                RequiredAction.Restart => CustomFormat("UpdateRequiredReady", new() { ["version"] = offer.Version }),
                RequiredAction.Retry => CustomCopy("update.incomplete"),
                RequiredAction.Install when _updateNeedsAuthorization =>
                    CustomFormat("UpdateRequiredAuthorization", new() { ["version"] = offer.Version }),
                _ => CustomFormat("UpdateRequired", new() { ["version"] = offer.Version }),
            };
        string accept = CustomCopy(action switch
        {
            RequiredAction.Restart => "update.required.restart",
            RequiredAction.Retry => "update.required.retry",
            RequiredAction.Install => "update.prompt.now",
            _ => "update.required.manual",
        });
        Guid id = default;
        if (!_feedback.TryShowDecisionDialog("launcher.update.required", CustomCopy("update.required.title"), message,
            accept, CustomCopy("update.required.exit"), accepted =>
            {
                if (_disposed || _requiredDialog != id || _requiredTarget != offer) return;
                _requiredDialog = default;
                if (!accepted) { _exitForRequiredUpdate?.Invoke(); return; }
                if (action != RequiredUpdateAction()) { PresentRequiredUpdate(); return; }
                if (manual) OpenRequiredRelease(offer);
                else if (action == RequiredAction.Restart) _restartForUpdate?.Invoke();
                else
                {
                    _requiredInstallFailed = _requiredLinkFailed = false;
                    BeginLauncherInstall(offer.Version, _updateOfferChannel!);
                    PresentRequiredUpdate();
                }
            }, out id, localizeTitle: false, localizeMessage: false,
            alternateLabel: manual ? null : CustomCopy("update.required.manual"),
            alternate: manual ? null : () => OpenRequiredRelease(offer), requiresExplicitChoice: true,
            isLoading: action == RequiredAction.Progress, icon: action switch
            {
                RequiredAction.Retry => DesktopDialogIcon.Retry,
                RequiredAction.Restart => DesktopDialogIcon.Complete,
                RequiredAction.Manual => DesktopDialogIcon.ExternalLink,
                _ => DesktopDialogIcon.Download,
            })) return;
        _requiredDialog = id;
        _requiredView = (action, _requiredLinkFailed);
    }

    private void OpenRequiredRelease(NexaUpdateOffer offer)
    {
        if (_disposed || _requiredTarget != offer) return;
        try
        {
            _openUpdateLink!(new Uri(offer.ReleaseUrl));
            _requiredLinkFailed = false;
        }
        catch (Exception error) when (error is not OutOfMemoryException and not AccessViolationException)
        {
            _requiredLinkFailed = true;
        }
        PresentRequiredUpdate();
    }
}

using Nexa.Services.Settings;
using Nexa.Services.Updates;
using Nexa.Xsr;
using Nexa.Xsr.Renderer;
using Nexa.Xsr.Runtime;

namespace Nexa.Desktop.Ui;

internal sealed partial class SettingsPageController
{
    private static readonly XsrSemanticId CheckUpdate = XsrSemanticId.Parse("ui.settings.update.check");
    private static readonly XsrSemanticId DownloadUpdate = XsrSemanticId.Parse("ui.settings.update.download");
    private static readonly XsrSemanticId PortableUpdate = XsrSemanticId.Parse("ui.settings.update.portable");
    private static readonly XsrSemanticId UpdateNotes = XsrSemanticId.Parse("ui.settings.update.notes");
    private static readonly XsrSemanticId InstallUpdate = XsrSemanticId.Parse("ui.settings.update.install");
    private static readonly XsrSemanticId MoreUpdate = XsrSemanticId.Parse("ui.settings.update.more");
    private static readonly XsrSemanticId RollbackUpdate = XsrSemanticId.Parse("ui.settings.update.rollback");
    private IAutomaticUpdateControl? _automaticUpdates;
    private Task<AutomaticUpdateStatus>? _automaticReading, _automaticInstalling;
    private AutomaticUpdateStatus? _automaticStatus;
    private Action? _restartForUpdate;
    private Task? _automaticRefreshDelay;
    private bool _automaticRecoveryAttempted;
    private bool _automaticDiscardReading;
    private bool UpdateNeedsRestart => _automaticStatus is { Phase: "complete" or "rolledback", Version: { } version }
        && UpdateVersion.TryParse(_updateQuery?.CurrentVersion, out var current)
        && UpdateVersion.TryParse(version, out var selected)
        && (_automaticStatus.Phase == "complete" ? selected > current : selected < current);
    private bool AutomaticUpdateInProgress => _automaticInstalling is not null
        || _automaticStatus?.Phase is "verifying" or "downloading" or "preparing" or "activating";
    private XsrQueryRouter? _updateQueries;
    private NexaUpdateQuery? _updateQuery;
    private NexaUpdateQuery? _buildUpdateQuery, _updateReadingQuery;
    private Task<XsrResult<SettingsEffectiveSnapshot>>? _updatePolicyReading;
    private long _updatePolicyRevision = -1;
    private bool _startupUpdateChecked;
    private CancellationTokenSource? _updateCheckStop;
    private string? _updateOfferChannel;
    private Action<Uri>? _openUpdateLink;
    private Task<XsrResult<NexaUpdateStatus>>? _updateReading;
    private NexaUpdateOffer? _updateOffer;
    private string _updateStatusKey = "update.notChecked";
    private DateTimeOffset? _updateLastChecked;
    private bool _updateCheckFailed;
    private XsrUiEntityId _updateCard;
    private bool _updateOptionsExpanded;
    private readonly Dictionary<string, XsrUiEntityId> _updateActionViews = new(StringComparer.Ordinal);
    private readonly CancellationTokenSource _updateStop = new();

    private Action<Exception>? _updateFailure;

    internal void ConfigureUpdates(XsrQueryRouter queries, NexaUpdateQuery query, Action<Uri> open,
        IAutomaticUpdateControl? automatic = null, Action? restart = null, Action<Exception>? failure = null, Action? exit = null)
    {
        _updateQueries = queries; _updateQuery = _buildUpdateQuery = query; _openUpdateLink = open;
        _automaticUpdates = automatic; _restartForUpdate = restart; _updateFailure = failure;
        _exitForRequiredUpdate = exit;
        if (automatic is not null) { _automaticReading = automatic.ReadAsync(_updateStop.Token); WakeOnPlatformCompletion(_automaticReading); }
    }

    private static bool IsUpdateIntent(XsrSemanticId id) => id == CheckUpdate || id == DownloadUpdate || id == PortableUpdate || id == UpdateNotes
        || id.Value is "ui.settings.update.all" or "ui.settings.update.restartAll" or "ui.settings.sidecar.install"
        || id == InstallUpdate || id == MoreUpdate || id == RollbackUpdate;
    private void HandleUpdateIntent(DesktopUiIntent intent)
    {
        if (HandleSidecarUpdateIntent(intent)) return;
        if (!_visible || _selected != "advanced" || !_shell.Tree.IsAlive(intent.Source)
            || _shell.Tree.GetComponent<XsrUiInput>(intent.Source)?.Enabled != true
            || _shell.Tree.GetComponent<XsrUiCommandBinding>(intent.Source)?.Command != intent.Command
            || !_shell.Tree.IsAlive(_updateCard)) return;
        var nodes = CatalogNodes(_updateCard);
        if (!nodes.ContainsValue(intent.Source) && !_updateActionViews.ContainsValue(intent.Source)) return;
        var id = intent.Command;
        if (UpdateCenterBusy) return;
        if (id == MoreUpdate)
        {
            _updateOptionsExpanded = !_updateOptionsExpanded;
            RefreshUpdateCard();
            return;
        }
        if (id.Value == "ui.settings.update.all") { StartAllUpdates(); return; }
        if (id.Value == "ui.settings.update.restartAll") { RestartAllUpdates(); return; }
        if (id == InstallUpdate && (CanInstallLauncher || CanResumeLauncher))
        {
            string? version = _updateOffer?.Version ?? _automaticStatus?.Version;
            string? channel = _updateOffer is null ? _automaticStatus?.Channel : _updateOfferChannel;
            if (version is null || channel is not ("alpha" or "beta" or "stable")) return;
            BeginLauncherInstall(version, channel);
            return;
        }
        if (id == RollbackUpdate && !AutomaticUpdateInProgress && _automaticStatus?.CanRollback == true && _automaticUpdates is not null)
        { _automaticRecoveryAttempted = true; _automaticInstalling = _automaticUpdates.RollbackAsync(_updateStop.Token); WakeOnPlatformCompletion(_automaticInstalling); return; }
        if (id == CheckUpdate) CheckSidecarUpdates();
        if (id == CheckUpdate && _updateReading is null && StartUpdateCheck())
        {
            RefreshUpdateCard();
        }
        else if (_updateOffer is { } offer && (id == DownloadUpdate || id == PortableUpdate || id == UpdateNotes))
        {
            string url = id == DownloadUpdate ? offer.InstallerUrl : id == PortableUpdate ? offer.PortableUrl : offer.ReleaseUrl;
            try { _openUpdateLink?.Invoke(new Uri(url)); }
            catch (Exception error) when (error is not OutOfMemoryException and not AccessViolationException)
            { _feedback.Error(CustomCopy("update.openFailed")); }
        }
    }

    private void UpdateReleaseCheck()
    {
        UpdateSidecarUpdates();
        UpdateDiscoveryPreferences();
        UpdateAutomaticState();
        AdvanceUpdateQueue();
        AdvanceBackgroundUpdate();
        if (_updateReading is not { IsCompleted: true } task) return;
        _updateReading = null;
        _updateCheckStop?.Dispose(); _updateCheckStop = null;
        if (_updateReadingQuery != _updateQuery) { _ = task.Exception; return; }
        _updateLastChecked = DateTimeOffset.Now; _updateCheckFailed = !PendingQuery.Succeeded(task);
        _updateOffer = PendingQuery.Succeeded(task) ? task.Result.Value!.Offer : null;
        _updateOfferChannel = _updateOffer is null ? null : _updateReadingQuery?.Channel;
        SetRequiredUpdate(_updateOffer);
        _updateStatusKey = _updateCheckFailed ? "update.checkFailed" : _updateOffer is null ? "update.noOffer" : "update.canInstall";
        if (_backgroundUpdateCheck)
        {
            _backgroundUpdateCheck = false;
            _backgroundOfferPending = _backgroundUpdates && _updateOffer is { IsRequired: false };
        }
        AdvanceBackgroundUpdate();
        if (_selected == "advanced") RefreshUpdateCard();
    }

    private bool StartUpdateCheck()
    {
        if (_updateQuery is null || _updateQueries?.TryResolve(NexaUpdateContract.Check, out var route) != true) return false;
        _updateCheckStop = CancellationTokenSource.CreateLinkedTokenSource(_updateStop.Token);
        _backgroundUpdateCheck = false;
        _updateReadingQuery = _updateQuery;
        _updateOptionsExpanded = false;
        _updateReading = _updateQueries.QueryAsync<NexaUpdateQuery, NexaUpdateStatus>(route, _updateReadingQuery, cancellationToken: _updateCheckStop.Token).AsTask();
        WakeOnPlatformCompletion(_updateReading);
        return true;
    }

    private void UpdateDiscoveryPreferences()
    {
        if (_buildUpdateQuery is null || _instanceDirectory is not null) return;
        long revision = _store.Read<long>(_revisionId).Value;
        if (_updatePolicyReading is null && _updatePolicyRevision != revision && _queries.TryResolve(SettingsPolicyContract.EffectiveQuery, out var route))
        {
            _updatePolicyReading = _queries.QueryAsync<SettingsEffectiveQuery, SettingsEffectiveSnapshot>(route, new()).AsTask();
            WakeOnPlatformCompletion(_updatePolicyReading);
        }
        if (_updatePolicyReading is not { IsCompleted: true } reading) return;
        _updatePolicyReading = null;
        if (!PendingQuery.Succeeded(reading)) { _ = reading.Exception; _updatePolicyRevision = revision; return; }
        var snapshot = reading.Result.Value!;
        if (snapshot.Revision != revision) return;
        _updatePolicyRevision = snapshot.Revision;
        var policy = SettingsUpdatePolicy.FromSnapshot(snapshot, _buildUpdateQuery.Channel);
        var query = _buildUpdateQuery with { Channel = policy.Channel };
        bool changed = query != _updateQuery;
        if (changed)
        {
            _updateCheckStop?.Cancel(); _updateCheckStop?.Dispose(); _updateCheckStop = null;
            if (_updateReading is { } retired)
                _ = retired.ContinueWith(task => { _ = task.Exception; }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            _updateReading = null; _updateReadingQuery = null;
            RetireUpdateQueue();
            _updateQuery = query; _updateOffer = null; _updateOfferChannel = null;
            _updateOptionsExpanded = false; _updateLastChecked = null; _updateCheckFailed = false;
            SetRequiredUpdate(null);
            if (!AutomaticUpdateInProgress && !UpdateNeedsRestart)
                _updateStatusKey = "update.notChecked";
        }
        if (!_startupUpdateChecked)
        {
            _startupUpdateChecked = true;
            if (policy.AutomaticCheck)
            {
                // The automatic check runs in the background; a ready update is offered in a dialog.
                if (StartUpdateCheck()) _backgroundUpdateCheck = true;
                CheckSidecarUpdates();
            }
        }
        if (changed && _visible && _selected == "advanced" && _catalog is not null) RefreshUpdateCard();
    }

    private AutomaticUpdateStatus ForRunningBuild(AutomaticUpdateStatus status, bool fromOperation)
    {
        if (status.Phase is "manual" or "idle") return status;
        // A reinstall can leave an older slot, a rollback or an interrupted transaction
        // on disk. Only a rollback we just performed can select a lower running version.
        if (UpdateVersion.TryParse(_updateQuery?.CurrentVersion, out var current)
            && UpdateVersion.TryParse(status.Version, out var target) && target.ToString() == status.Version
            && target.Stage != UpdateVersionStage.Ci)
        {
            if (status.Phase == "rolledback")
            {
                if (fromOperation && target <= current) return status;
            }
            else if (target > current || target == current && status.Phase == "complete") return status;
        }
        return new(null, null, "idle", status.CanInstall, false);
    }

    private void UpdateAutomaticState()
    {
        bool changed = false;
        if (_automaticInstalling is { IsCompleted: true } operation)
        {
            _automaticInstalling = null;
            // A progress read started before terminal publication must not replace the
            // operation's final status after it completes, including rollback.
            _automaticDiscardReading = _automaticReading is not null;
            var result = operation.IsCompletedSuccessfully ? ForRunningBuild(operation.Result, fromOperation: true) : null;
            bool succeeded = result?.Phase is "complete" or "rolledback";
            if (succeeded)
            {
                _automaticStatus = result!;
                _updateStatusKey = _automaticStatus.Phase == "rolledback" ? "update.rolledBack" : "update.complete";
            }
            else
            {
                if (operation.Exception is { } error) _updateFailure?.Invoke(error.InnerException ?? error);
                if (_automaticStatus is not null) _automaticStatus = _automaticStatus with { Phase = "paused" };
                _updateStatusKey = "update.incomplete";
            }
            changed = true;
            OnLauncherInstallFinished(succeeded);
        }
        if (_automaticReading is { IsCompleted: true } reading)
        {
            _automaticReading = null;
            if (_automaticDiscardReading) { _ = reading.Exception; _automaticDiscardReading = false; }
            else if (reading.IsCompletedSuccessfully)
            {
                var status = ForRunningBuild(reading.Result, fromOperation: false);
                changed |= _automaticStatus != status;
                _automaticStatus = status;
                if (!_automaticRecoveryAttempted && _automaticInstalling is null && _automaticStatus.CanInstall && _automaticStatus.Version is { } version
                    && _automaticStatus.Channel is { } channel && _automaticStatus.Phase is "verifying" or "downloading" or "preparing" or "activating" or "paused")
                {
                    _automaticRecoveryAttempted = true;
                    _backgroundInstall = true;
                    _automaticInstalling = _automaticUpdates!.InstallAsync(version, channel, _updateStop.Token);
                    WakeOnPlatformCompletion(_automaticInstalling);
                }
            }
            else { _ = reading.Exception; _updateStatusKey = "update.unsupported"; changed = true; }
            if (AutomaticUpdateInProgress)
            {
                _automaticRefreshDelay = Task.Delay(500, _updateStop.Token);
                WakeOnPlatformCompletion(_automaticRefreshDelay);
            }
        }
        if (AutomaticUpdateInProgress && _automaticReading is null && _automaticRefreshDelay is not { IsCompleted: false })
        { _automaticRefreshDelay = null; _automaticReading = _automaticUpdates!.ReadAsync(_updateStop.Token); WakeOnPlatformCompletion(_automaticReading); }
        if (changed && _selected == "advanced") RefreshUpdateCard();
    }

    private bool CanResumeLauncher => _updateOffer is null && _automaticUpdates is not null
        && _automaticStatus is { CanInstall: true, Version: not null, Channel: "alpha" or "beta" or "stable", Phase: "failed" or "paused" };

    private enum UpdateAction { Check, Install, Restart, Resume, Download, Busy }

    private UpdateAction PrimaryUpdateAction(int installCount, bool restart)
    {
        if (UpdateCenterBusy) return UpdateAction.Busy;
        if (restart) return UpdateAction.Restart;
        if (installCount > 0) return UpdateAction.Install;
        if (CanResumeLauncher) return UpdateAction.Resume;
        return _updateOffer is null ? UpdateAction.Check : UpdateAction.Download;
    }

    private static string VersionRange(string current, string? target) =>
        string.IsNullOrEmpty(target) || target == current ? current : current + " → " + target;

    private string LauncherRowStatus()
    {
        if (_queuedLauncherUpdate is not null) return CustomCopy("update.queued");
        if (AutomaticUpdateInProgress)
        {
            string? phase = _automaticStatus?.Phase;
            return CustomCopy("update.phase." + (phase is "downloading" or "preparing" or "activating" ? phase : "verifying"));
        }
        if (UpdateNeedsRestart) return CustomCopy("update.pending");
        if (_updateReading is not null) return CustomCopy("update.checking");
        if (_automaticStatus?.Phase is "failed" or "paused") return CustomCopy("update.interrupted");
        if (_updateOffer is not null && !CanInstallLauncher) return CustomCopy("update.manual");
        return CustomCopy(_updateStatusKey);
    }

    private void BuildUpdateCard()
    {
        _updateOptionsExpanded = false;
        _updateActionViews.Clear();
        _sidecarUpdateRows.Clear();
        RenderUpdateCard(create: true);
    }

    private void RefreshUpdateCard()
    {
        if (_shell.Tree.IsAlive(_updateCard) && _selected == "advanced") RenderUpdateCard(create: false);
    }

    private void RenderUpdateCard(bool create)
    {
        var components = SidecarItems;
        int count = (CanInstallLauncher ? 1 : 0) + components.Count(CanInstallSidecar);
        bool restart = UpdateNeedsRestart || components.Any(item => item.Phase == "restart");
        var action = PrimaryUpdateAction(count, restart);
        bool checking = _updateReading is not null || _sidecarChecking;
        bool failed = _updateCheckFailed || SidecarCheckFailed;
        bool retry = _automaticStatus?.Phase is "failed" or "paused";
        // Keep the complete inventory for the queue. A failed check can retain the
        // previous successful snapshot, so its rows must take precedence over "current".
        var rows = SidecarCheckFailed ? components
            : components.Where(item => item.Phase is not ("current" or "installed")).ToArray();
        bool showLauncher = _updateOffer is not null || _queuedLauncherUpdate is not null
            || AutomaticUpdateInProgress || UpdateNeedsRestart || retry || _updateCheckFailed
            || _updateStatusKey is "update.unsupported" or "update.incomplete";
        bool retryOnly = count == 1 && (retry && CanInstallLauncher || components.Any(item => item.Phase == "failed" && CanInstallSidecar(item)));
        bool more = !UpdateCenterBusy && (_automaticStatus?.CanRollback == true || action != UpdateAction.Check);
        if (!more) _updateOptionsExpanded = false;
        bool individualActions = !UpdateCenterBusy && (count > 1 || restart);
        bool launcherAction = individualActions && CanInstallLauncher
            || CanResumeLauncher && action is UpdateAction.Install or UpdateAction.Restart;
        string? target = UpdateNeedsRestart ? _automaticStatus?.Version
            : _queuedLauncherUpdate?.Version ?? _updateOffer?.Version ?? (retry || AutomaticUpdateInProgress ? _automaticStatus?.Version : null);
        string channel = _updateQuery?.Channel switch
        {
            "alpha" => "Alpha",
            "beta" => "Beta",
            "stable" => "Stable",
            "ci" => "CI",
            { } other => other,
            _ => CustomCopy("update.unconfigured"),
        };
        string heading = action switch
        {
            UpdateAction.Busy => checking ? "update.checking" : "update.installing",
            UpdateAction.Restart => UpdateNeedsRestart ? "update.ready" : "update.componentReady",
            UpdateAction.Resume => "update.interrupted",
            UpdateAction.Install when retryOnly => "update.interrupted",
            UpdateAction.Install or UpdateAction.Download => "update.available",
            _ when failed => _updateCheckFailed && (components.Length == 0 || SidecarCheckFailed)
                ? "update.checkOnlyFailed" : "update.checkIssue",
            _ when retry || rows.Any(item => item.Phase == "failed") => "update.interrupted",
            _ when _updateLastChecked is null || showLauncher || rows.Length != 0 => "update.center",
            _ => "update.current",
        };
        string notice = SidecarCheckFailed && components.Length == 0 ? CustomCopy("sidecarUpdate.failed") : "";
        var data = new Dictionary<string, string>
        {
            ["version"] = VersionRange(_updateQuery?.CurrentVersion ?? CustomCopy("update.unknown"), target),
            ["channel"] = channel,
            ["lastCheck"] = _updateLastChecked is { } last
                ? CustomFormat("UpdateChecked", new() { ["time"] = last.ToString("g", System.Globalization.CultureInfo.CurrentCulture) })
                : CustomCopy("update.notChecked"),
            ["heading"] = CustomCopy(heading),
            ["icon"] = action == UpdateAction.Restart ? "lucide/rotate-cw" : heading == "update.interrupted" ? "lucide/circle-x"
                : action != UpdateAction.Check ? "lucide/download" : failed ? "lucide/circle-x"
                : heading == "update.current" ? "lucide/circle-check" : "lucide/rotate-cw",
            ["showLauncher"] = Flag(showLauncher),
            ["showComponents"] = Flag(rows.Length != 0),
            ["sidecarStatus"] = notice,
            ["showSidecarNotice"] = Flag(notice.Length != 0),
            ["busy"] = Flag(UpdateCenterBusy),
            ["showCheck"] = Flag(action == UpdateAction.Check),
            ["canCheck"] = Flag(action == UpdateAction.Check && _updateQuery is not null),
            ["install"] = Flag(action == UpdateAction.Install),
            ["installLabel"] = CustomCopy(count > 1 ? "update.all" : retryOnly ? "update.required.retry" : "sidecarUpdate.install"),
            ["itemLabel"] = CustomCopy(retry ? "update.required.retry" : "update.item"),
            ["restart"] = Flag(action == UpdateAction.Restart),
            ["resume"] = Flag(action == UpdateAction.Resume),
            ["download"] = Flag(action == UpdateAction.Download),
            ["installLauncher"] = Flag(launcherAction),
            ["more"] = Flag(more),
            ["expanded"] = Flag(_updateOptionsExpanded),
            ["moreIcon"] = _updateOptionsExpanded ? "lucide/chevron-up" : "lucide/chevron-down",
            ["moreLabel"] = CustomCopy(_updateOptionsExpanded ? "update.less" : "update.more"),
            ["status"] = LauncherRowStatus(),
        };
        var document = DesktopMarkup.Dynamic("SettingsCustomUpdate.d.nxml", data, _shell.Renderer.LocalizeText);
        if (create) _updateCard = _dynamic.Append(_sections, document);
        else _dynamic.Reload(_updateCard, document);
        var nodes = CatalogNodes(_updateCard); var slot = nodes["SettingsUpdateActions"];
        List<string> actions = [];
        if (_updateOptionsExpanded)
        {
            if (action != UpdateAction.Check) actions.Add("Recheck");
            if (_updateOffer is not null)
            {
                actions.Add("Notes");
                if (action != UpdateAction.Download) actions.Add("Download");
                actions.Add("Portable");
            }
            if (_automaticStatus?.CanRollback == true) actions.Add("Rollback");
        }
        foreach (string name in _updateActionViews.Keys.Where(name => !actions.Contains(name)).ToArray())
        { _dynamic.Remove(_updateActionViews[name]); _updateActionViews.Remove(name); }
        foreach (string name in actions)
            if (!_updateActionViews.ContainsKey(name)) _updateActionViews[name] = _dynamic.Append(slot, DesktopMarkup.Dynamic("SettingsCustomUpdate" + name + ".d.nxml"));
        _dynamic.Reorder(slot, actions.Select(name => _updateActionViews[name]).ToArray());
        RefreshSidecarUpdateRows(nodes["SettingsSidecarUpdates"], rows, individualActions);
    }
}

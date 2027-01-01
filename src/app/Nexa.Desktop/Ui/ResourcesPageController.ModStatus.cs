using Nexa.Services.Resources;
using Nexa.Xsr;

namespace Nexa.Desktop.Ui;

internal sealed partial class ResourcesPageController
{
    private sealed record ModStatus(string Term, bool Busy, string? Error = null,
        ResourceModInstallCommand? Retry = null, Guid? Notice = null, InstalledChange? Change = null);
    private readonly Dictionary<ResourceReference, ModStatus> _modStatus = [];
    private readonly Queue<InstallJob> _modQueue = [];
    private ResourceInstanceQuery? _modTarget;
    private bool _modDownloadOnly;
    private ResourceModInstallCommand? _runningMod;
    private Guid? _detailModNotice, _modProblem;
    private Nexa.Xsr.Renderer.XsrUiEntityId _detailModStatus;

    private ModStatus? StatusFor(ResourceProject project)
    {
        if (IsPack(project.Kind))
        {
            foreach (var source in project.Sources)
                if (_packStatus.TryGetValue(source, out var pack)) return pack;
            return null;
        }
        if (project.Kind != ResourceKind.Mod) return null;
        if (project.Sources.Count == 0) return _modStatus.GetValueOrDefault(new(ResourceProvider.Modrinth, project.Id));
        foreach (var source in project.Sources)
            if (_modStatus.TryGetValue(source, out var status)) return status;
        return null;
    }

    private void ProjectModStatus(CatalogRowView row)
    {
        var state = StatusFor(row.Project);
        var action = QuickCaption(row.Project);
        bool showStatus = state is { Error: null } && (state.Busy || _installLibrary is null);
        ReloadResource(row.Row, ("downloadCaption", action.Caption), ("downloadIcon", action.Icon), ("installReady", Flag(state?.Busy != true)), ("installFailed", Flag(state?.Error is not null)),
            ("inlineStatus", Flag(showStatus)), ("installStatus", state is null || state.Term == "mod.installed" && _installLibrary is not null ? "" : L(DesktopResourcesText.Raw(state.Term))),
            ("installFailureCaption", L(DesktopResourcesText.Raw("mod.failed"))));
    }

    private void SetModStatus(ResourceModInstallCommand command, ModStatus? status)
    {
        if (_disposed || !MatchesModTarget(command.Instance)) return;
        if (_modStatus.TryGetValue(command.Source, out var previous) && previous.Notice is { } previousNotice)
            _feedback?.DismissNotification(previousNotice);
        bool ownDetail = _shell.Stage.Navigation.Current == DetailPage && !_optionalVisible &&
            _detailProject is { } visible && ContainsMod(visible, command.Source);
        if (status?.Error is { } reason)
        {
            var project = ownDetail ? _detailProject : _catalogRows.Values.FirstOrDefault(r => ContainsMod(r.Project, command.Source))?.Project;
            string title = project is null ? command.Source.ProjectId : DesktopResourceText.Name(project, _store);
            string failureNotice = ResourceFormat("Notice", ("text", title), ("notice", FirstLine(reason)));
            status = status with { Retry = command, Notice = _feedback?.Warn(failureNotice, localizeMessage: false) };
        }
        if (status is null) _modStatus.Remove(command.Source);
        else _modStatus[command.Source] = status;
        foreach (var row in _catalogRows.Values)
            if (ContainsMod(row.Project, command.Source))
                ProjectModStatus(row);
        if (!ownDetail) return;
        ProjectDetailModStatus(status);
        if (_feedback is null) return;
        if (_detailModNotice is { } notice) _feedback.DismissNotification(notice);
        _detailModNotice = status switch
        {
            null => null,
            { Error: not null } => null,
            { Busy: true } => _feedback.Info(DesktopResourcesText.Raw(status.Term)),
            _ => _feedback.Success(DesktopResourcesText.Raw(status.Term))
        };
    }

    private static bool ContainsMod(ResourceProject project, ResourceReference source) =>
        project.Sources.Count == 0 ? project.Id == source.ProjectId : project.Sources.Contains(source);

    private static string FirstLine(string text)
    {
        int end = text.AsSpan().IndexOfAny('\r', '\n');
        return end < 0 ? text : text[..end];
    }

    private void ProjectDetailModStatus(ModStatus? status)
    {
        if (!_detailModStatus.IsAssigned || !_shell.Tree.IsAlive(_detailModStatus)) return;
        ReloadResource(_detailModStatus, ("show", Flag(status is not null)), ("busy", Flag(status?.Busy == true)),
            ("failed", Flag(status?.Error is not null)),
            ("caption", status?.Error is { } error ? FirstLine(error) : status is null ? "" : L(DesktopResourcesText.Raw(status.Term))));
    }

    private void ShowModProblem(ResourceProject project)
    {
        if (_feedback is not { } feedback || StatusFor(project) is not { Error: { } error, Retry: { } command } problem) return;
        bool AtTarget() => !_disposed && CurrentInstance() is { } current &&
            current.Root == command.Instance.Root && current.InstanceId == command.Instance.InstanceId &&
            ReferenceEquals(StatusFor(project), problem);
        if (!AtTarget()) return;
        var title = ResourceFormat("Notice", ("text", L(DesktopResourcesText.Raw("mod.error"))),
            ("notice", DesktopResourceText.Name(project, _store)));
        bool fromList = _shell.Stage.Navigation.Current == Page;
        Guid dialog = default;
        void ReviewVersions()
        {
            if (!feedback.DismissDialog(dialog)) return;
            _modProblem = null;
            if (AtTarget() && _shell.Stage.Navigation.Current == Page) OpenProject(project);
        }
        if (feedback.TryShowDecisionDialog("resource.mod.error", title, error, DesktopResourcesText.Raw("mod.retry"),
            DesktopResourcesText.Raw("mod.close"), retry =>
            {
                _modProblem = null;
                if (!retry || !AtTarget() || (_shell.Stage.Navigation.Current != Page && _shell.Stage.Navigation.Current != DetailPage)) return;
                QueueMod(command with { ExpectedPlanFingerprint = null }, problem.Change);
            }, out dialog, localizeMessage: false, localizeTitle: false,
            alternateLabel: fromList ? DesktopResourcesText.Raw("mod.versions") : null,
            alternate: fromList ? ReviewVersions : null, icon: DesktopDialogIcon.Retry))
            _modProblem = dialog;
    }

    private void ClearModFeedback()
    {
        if (_modProblem is { } dialog) _feedback?.DismissDialog(dialog);
        if (_detailModNotice is { } active) _feedback?.DismissNotification(active);
        foreach (var status in _modStatus.Values)
            if (status.Notice is { } id) _feedback?.DismissNotification(id);
        _modProblem = _detailModNotice = null;
        ProjectDetailModStatus(null);
    }

    private void CancelModDraft()
    {
        _planStop.Cancel();
        _planning = null;
        if (_installDraft is { } draft) SetModStatus(draft, null);
        _installDraft = null;
    }

    private void ResetModPlans()
    {
        CancelModDraft();
        while (_modQueue.TryDequeue(out var queued)) SetModStatus(queued.Command, null);
    }

    private bool MatchesModTarget(ResourceInstanceQuery instance) =>
        _modTarget is not null && instance.Root == _modTarget.Root && instance.InstanceId == _modTarget.InstanceId;

    private void SyncModTarget()
    {
        var instance = CurrentInstance();
        if (instance == _modTarget && _modDownloadOnly == _downloadOnly) return;
        _modDownloadOnly = _downloadOnly;
        ResetModPlans();
        if (_optionalVisible) CloseOptionalPage();
        ClearModFeedback();
        ClearInventory();
        ResetPackTarget();
        _modTarget = instance;
        _modStatus.Clear();
        if (_runningMod is { } running && MatchesModTarget(running.Instance))
            _modStatus[running.Source] = new("mod.installing", true);
        foreach (var row in _catalogRows.Values) ProjectModStatus(row);
        if (_hideInstalled && _result is not null && _shell.Stage.Navigation.Current == Page) ShowResults();
    }

    // Each plan must observe dependencies written by preceding installs. A second
    // click queues behind the first instead of cancelling its outstanding query.
    private void StartNextMod()
    {
        if (_runningMod is not null || _installDraft is not null || _planning is not null || _optionalVisible) return;
        if (!_modQueue.TryDequeue(out var job)) return;
        var command = job.Command;
        if (job.Change is { } change) { _ = RunChangeAsync(command, change); return; }
        _optionalSelection.Clear();
        _installReturnDetail = _shell.Stage.Navigation.Current == DetailPage;
        if (_queries.TryResolve(ResourceCatalogContract.PlanMod, out _)) StartInstallPlan(command);
        else _ = RunInstallAsync(command);
    }

    private void CompleteMod(ResourceModInstallCommand command, string? error, bool canceled, InstalledChange? change = null)
    {
        if (_disposed) return;
        _presentation.Enqueue(() =>
        {
            _runningMod = null;
            if (!MatchesModTarget(command.Instance)) return;
            string success = change is null ? "mod.installed" : change.Update is null ? "target.enabled" : "target.updated";
            _inventoryChanged = true;
            SetModStatus(command, canceled ? null : error is null ? new(success, false) : new("mod.failed", false, error, Change: change));
        });
        Wake(Task.CompletedTask);
    }
}

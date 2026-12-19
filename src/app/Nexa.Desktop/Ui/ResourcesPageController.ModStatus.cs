using Nexa.Services.Resources;
using Nexa.Xsr;

namespace Nexa.Desktop.Ui;

internal sealed partial class ResourcesPageController
{
    private sealed record ModStatus(string Term, bool Busy, string? Error = null);
    private readonly Dictionary<ResourceReference, ModStatus> _modStatus = [];
    private readonly Queue<ResourceModInstallCommand> _modQueue = [];
    private ResourceInstanceQuery? _modTarget;
    private ResourceModInstallCommand? _runningMod;
    private Guid? _detailModNotice;

    private ModStatus? StatusFor(ResourceProject project)
    {
        if (project.Kind != ResourceKind.Mod) return null;
        if (project.Sources.Count == 0) return _modStatus.GetValueOrDefault(new(ResourceProvider.Modrinth, project.Id));
        foreach (var source in project.Sources)
            if (_modStatus.TryGetValue(source, out var status)) return status;
        return null;
    }

    private void ProjectModStatus(CatalogRowView row)
    {
        var state = StatusFor(row.Project);
        ReloadResource(row.Row, ("installReady", Flag(state?.Busy != true)), ("installFailed", Flag(state?.Error is not null)),
            ("installStatus", state is null ? "" : L(DesktopResourcesText.Raw(state.Term))),
            ("installFailureCaption", L(DesktopResourcesText.Raw("mod.failed"))));
    }

    private void SetModStatus(ResourceModInstallCommand command, ModStatus? status)
    {
        if (_disposed || command.Instance != _modTarget) return;
        if (status is null) _modStatus.Remove(command.Source);
        else _modStatus[command.Source] = status;
        foreach (var row in _catalogRows.Values)
            if (row.Project.Sources.Contains(command.Source) || (row.Project.Sources.Count == 0 && row.Project.Id == command.Source.ProjectId))
                ProjectModStatus(row);
        if (_feedback is null || _shell.Stage.Navigation.Current != DetailPage) return;
        if (_detailModNotice is { } notice) _feedback.DismissNotification(notice);
        _detailModNotice = status switch
        {
            null => null,
            { Error: { } error } => _feedback.Error(error, localizeMessage: false),
            { Busy: true } => _feedback.Info(DesktopResourcesText.Raw(status.Term)),
            _ => _feedback.Success(DesktopResourcesText.Raw(status.Term))
        };
    }

    private void ResetModPlans()
    {
        _planStop.Cancel();
        _planning = null;
        if (_installDraft is { } draft) SetModStatus(draft, null);
        _installDraft = null;
        while (_modQueue.TryDequeue(out var queued)) SetModStatus(queued, null);
    }

    private void SyncModTarget()
    {
        var instance = CurrentInstance();
        if (instance == _modTarget) return;
        ResetModPlans();
        if (_optionalVisible) CloseOptionalPage();
        _modTarget = instance;
        _modStatus.Clear();
        if (_runningMod is { } running && running.Instance == instance)
            _modStatus[running.Source] = new("mod.installing", true);
        foreach (var row in _catalogRows.Values) ProjectModStatus(row);
    }

    // Each plan must observe dependencies written by preceding installs. A second
    // click queues behind the first instead of cancelling its outstanding query.
    private void StartNextMod()
    {
        if (_runningMod is not null || _installDraft is not null || _planning is not null || _optionalVisible) return;
        if (!_modQueue.TryDequeue(out var command)) return;
        _optionalSelection.Clear();
        _installReturnDetail = _shell.Stage.Navigation.Current == DetailPage;
        if (_queries.TryResolve(ResourceCatalogContract.PlanMod, out _)) StartInstallPlan(command);
        else _ = RunInstallAsync(command);
    }

    private void CompleteMod(ResourceModInstallCommand command, string? error, bool canceled)
    {
        if (_disposed) return;
        _presentation.Enqueue(() =>
        {
            _runningMod = null;
            SetModStatus(command, canceled ? null : error is null ? new("mod.installed", false) : new("mod.failed", false, error));
            _contextRequest = null; _context = null; ReadContext();
        });
        Wake(Task.CompletedTask);
    }
}

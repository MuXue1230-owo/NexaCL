using Nexa.Services.Minecraft.Management;
using Nexa.Services.Resources;
using Nexa.Xsr;
using Nexa.Xsr.Runtime;

namespace Nexa.Desktop.Ui;

internal sealed partial class ResourcesPageController
{
    // File identity, update suggestions and pending lookups all belong to one instance.
    private readonly Dictionary<ResourceReference, ResourceInstalledFile?> _installed = [];
    private readonly Dictionary<string, ResourceModFileStamp> _modStamps = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ResourceContentUpdateCommand> _updates = new(StringComparer.Ordinal);
    private readonly HashSet<string> _checkedFiles = new(StringComparer.Ordinal);
    private Task<XsrResult<ResourceContentOnlineBatch>>? _visibleUpdates;
    private bool _checkVisibleFiles, _inventoryChanged;

    private sealed record InstalledChange(ResourceContentOnlineQuery File, ResourceContentUpdateCommand? Update);
    private sealed record InstallJob(ResourceModInstallCommand Command, InstalledChange? Change);
    private enum QuickAction { Save, Install, Choose, Enable, Update, Installed, Versions }

    private void ClearInventory()
    {
        _contextStop.Cancel();
        _contextReading = null;
        _contextRequest = null;
        _visibleUpdates = null;
        _installed.Clear();
        _modStamps.Clear();
        _updates.Clear();
        _checkedFiles.Clear();
        _checkVisibleFiles = _inventoryChanged = false;
    }

    private void LoadInventory(ResourceInstanceContext context)
    {
        foreach (var file in context.Installed)
        {
            if (!_installed.TryAdd(file.Source, file) && _installed[file.Source] != file)
                _installed[file.Source] = null;
        }
        foreach (var stamp in context.ModFiles) _modStamps[stamp.Name] = stamp;
        foreach (var row in _catalogRows.Values) ProjectModStatus(row);
        if (_hideInstalled && _result is not null && _shell.Stage.Navigation.Current == Page) ShowResults();
        _checkVisibleFiles = true;
    }

    private QuickAction ActionFor(ResourceProject project, out ResourceInstalledFile? match)
    {
        match = null;
        if (project.Kind == ResourceKind.Modpack) return QuickAction.Install;
        bool mod = project.Kind == ResourceKind.Mod;
        if (_downloadOnly || !mod && !IsPack(project.Kind)) return QuickAction.Save;
        if (_installLibrary is null) return mod && CurrentInstance() is not null ? QuickAction.Install : QuickAction.Save;
        if (CurrentInstance() is null) return QuickAction.Choose;
        if (!mod) return StatusFor(project)?.Term == "mod.installed" ? QuickAction.Installed : QuickAction.Install;
        if (StatusFor(project)?.Term is "target.enabled" or "target.updated" && _contextReading is not null)
            return QuickAction.Installed;

        foreach (var source in project.Sources)
        {
            if (!_installed.TryGetValue(source, out var file)) continue;
            // One JAR may be identified by both providers. Never pick between different local files.
            if (file is null || match is not null && match.FileName != file.FileName) return QuickAction.Versions;
            match = file;
        }
        if (match is null) return StatusFor(project)?.Term == "mod.installed" ? QuickAction.Installed : QuickAction.Install;
        if (!_modStamps.ContainsKey(match.FileName)) return QuickAction.Installed;
        if (!match.Enabled) return _instanceCommands?.TryResolve(InstanceManagementContract.SetModEnabled, out _) == true
            ? QuickAction.Enable : QuickAction.Versions;
        if (_updates.TryGetValue(match.FileName, out var update) && project.Sources.Contains(update.Source) &&
            _commands?.TryResolve(ResourceCatalogContract.UpdateContent, out _) == true) return QuickAction.Update;
        return QuickAction.Installed;
    }

    private (string Caption, string Icon) QuickCaption(ResourceProject project)
    {
        (string term, string icon) = ActionFor(project, out _) switch
        {
            QuickAction.Choose => ("target.choose", "lucide/chevron-down"),
            QuickAction.Enable => ("target.enable", "lucide/check"),
            QuickAction.Update => ("target.update", "lucide/rotate-cw"),
            QuickAction.Installed => ("mod.installed", "lucide/circle-check"),
            QuickAction.Versions => ("target.review", "lucide/info"),
            QuickAction.Install => (project.Kind == ResourceKind.Modpack ? "modpack.install" : "target.install", "lucide/download"),
            _ => ("copy.4673a2306165", "lucide/download")
        };
        return (L(DesktopResourcesText.Raw(term)), icon);
    }

    private static ResourceContentOnlineQuery FileQuery(ResourceInstanceQuery target, ResourceModFileStamp stamp) =>
        new(Path.Combine(target.Root, "versions", target.InstanceId), "mods", stamp.Name, stamp.Size, stamp.ModifiedUtcTicks)
        { MirrorFirst = target.MirrorFirst };

    private bool TryInstalledAction(ResourceProject project)
    {
        var action = ActionFor(project, out var installed);
        if (action is QuickAction.Installed or QuickAction.Versions) { OpenProject(project); return true; }
        if (action is not (QuickAction.Enable or QuickAction.Update) || installed is null || CurrentInstance() is not { } target)
            return false;
        var file = FileQuery(target, _modStamps[installed.FileName]);
        var update = action == QuickAction.Update ? _updates[installed.FileName] : null;
        QueueMod(new(installed.Source, installed.VersionId, target), new(file, update));
        return true;
    }

    private void CheckVisibleUpdates()
    {
        if (_visibleUpdates is { IsCompleted: true } finished)
        {
            _visibleUpdates = null;
            if (PendingQuery.Succeeded(finished) && _contextRequest == CurrentInstance())
            {
                foreach (var match in finished.Result.Value!.Matches)
                {
                    if (match.Content is not { IsStale: false, UpdateAvailable: true, UpdateVersion: { File: not null } update } ||
                        !_modStamps.TryGetValue(match.File.Name, out var stamp) || _contextRequest is null ||
                        match.File != FileQuery(_contextRequest, stamp)) continue;
                    ResourceReference source = new(update.Provider, update.ProjectId);
                    if (!_installed.TryGetValue(source, out var local) || local is not { Enabled: true } ||
                        local.FileName != stamp.Name || local.VersionId == update.Id ||
                        !match.Content.InstalledFiles.Any(f => f.Source == source && f.VersionId == local.VersionId &&
                            f.Sha512.Equals(local.Sha512, StringComparison.OrdinalIgnoreCase))) continue;
                    _updates[stamp.Name] = new(match.File, source, update.Id);
                }
                foreach (var row in _catalogRows.Values) ProjectModStatus(row);
            }
        }
        if (!_checkVisibleFiles || _visibleUpdates is not null || _shell.Stage.Navigation.Current != Page) return;
        _checkVisibleFiles = false;
        if (_installLibrary is null || _modStamps.Count == 0 || _contextRequest is not { } target ||
            !_queries.TryResolve(ResourceCatalogContract.ContentOnlineBatch, out var route)) return;
        List<ResourceContentOnlineQuery> files = [];
        foreach (var row in _attachedRows)
        {
            if (ActionFor(row.Project, out var file) != QuickAction.Installed || file is not { Enabled: true } ||
                !_modStamps.TryGetValue(file.FileName, out var stamp) || !_checkedFiles.Add(stamp.Name)) continue;
            files.Add(FileQuery(target, stamp));
            if (files.Count == 8) { _checkVisibleFiles = true; break; }
        }
        if (files.Count == 0) return;
        _visibleUpdates = _queries.QueryAsync<ResourceContentOnlineBatchQuery, ResourceContentOnlineBatch>(route,
            new(files), cancellationToken: _contextStop.Token).AsTask();
        Wake(_visibleUpdates, _contextStop.Token);
    }

    private async Task RunChangeAsync(ResourceModInstallCommand command, InstalledChange change)
    {
        _runningMod = command;
        SetModStatus(command, new(change.Update is null ? "target.enabling" : "target.changing", true));
        try
        {
            var file = change.File;
            XsrCommandDispatch work;
            if (change.Update is { } update && _commands?.TryResolve(ResourceCatalogContract.UpdateContent, out var updateRoute) == true)
                work = _commands.Dispatch(updateRoute, update, cancellationToken: _downloadsStop.Token);
            else if (change.Update is null && _instanceCommands?.TryResolve(InstanceManagementContract.SetModEnabled, out var enableRoute) == true)
                work = _instanceCommands.Dispatch(enableRoute, new InstanceModEnabledCommand(file.InstanceDirectory,
                    file.Name, true, file.ExpectedSize, file.ExpectedModifiedUtcTicks), cancellationToken: _downloadsStop.Token);
            else { CompleteMod(command, DesktopResourcesText.Raw("target.changed"), false, change); return; }
            var result = await work.Completion.ConfigureAwait(false);
            CompleteMod(command, result.IsSuccess ? null : result.Error?.Message ?? DesktopResourcesText.Raw("copy.8a899b4fa4e8"),
                result.Error?.Code == XsrRuntimeErrors.Cancelled().Code, change);
        }
        catch (OperationCanceledException) { CompleteMod(command, null, true, change); }
        catch (Exception error) when (error is not OutOfMemoryException and not AccessViolationException) { CompleteMod(command, error.Message, false, change); }
    }
}

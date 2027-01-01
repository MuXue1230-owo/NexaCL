using Nexa.Services.Minecraft.Install;
using Nexa.Services.Resources;
using Nexa.Xsr;
using Nexa.Xsr.Runtime;

namespace Nexa.Desktop.Ui;

internal sealed partial class ResourcesPageController
{
    private readonly Dictionary<ResourceReference, ModStatus> _packStatus = [];
    private CancellationTokenSource _packLookup = new();

    private static bool IsPack(ResourceKind kind) => kind is ResourceKind.Shader or ResourceKind.ResourcePack;

    private bool CanInstallPack(ResourceKind kind) => IsPack(kind) && _installLibrary is not null &&
        _instanceQueries is not null && !_downloadOnly && CurrentInstance() is not null;

    private bool PickMissingTarget(ResourceKind kind)
    {
        if (_installLibrary is null || _downloadOnly || kind != ResourceKind.Mod && !IsPack(kind) || CurrentInstance() is not null)
            return false;
        if (_shell.Stage.Navigation.Current == Page) OpenFilter("CurrentInstance");
        else _feedback?.Error(DesktopResourcesText.Raw("target.choose"));
        return true;
    }

    private void ResetPackTarget()
    {
        _packLookup.Cancel();
        _packLookup.Dispose();
        _packLookup = new();
        _packStatus.Clear();
    }

    private void ProjectPackStatus(ResourceReference source, ModStatus? status)
    {
        if (status is null) _packStatus.Remove(source);
        else _packStatus[source] = status;
        foreach (var row in _catalogRows.Values)
            if (IsPack(row.Project.Kind) && ContainsMod(row.Project, source)) ProjectModStatus(row);
        if (_shell.Stage.Navigation.Current == DetailPage && !_optionalVisible && _detailProject is { } project &&
            IsPack(project.Kind) && ContainsMod(project, source)) ProjectDetailModStatus(status);
    }

    // Keep lookups cancellable up to the point at which the owner accepts a write.
    // Accepted writes always keep the exact root and instance that were reviewed.
    private void StartPack(ResourceProject project, ResourceVersion? selected, bool mirror)
    {
        if (CurrentInstance() is not { } target || _instanceQueries is null || _commands is null ||
            !_instanceQueries.TryResolve(MinecraftInstallEditContract.Query, out var editRoute) ||
            !_commands.TryResolve(ResourceCatalogContract.Download, out var downloadRoute) ||
            !_queries.TryResolve(ResourceCatalogContract.Detail, out var detailRoute) ||
            project.Sources.Count == 0)
        { _feedback?.Error(DesktopResourcesText.Raw("target.pack-missing")); return; }
        SyncModTarget();
        if (StatusFor(project)?.Busy == true) return;
        var source = project.Sources[0];
        var token = _packLookup.Token;
        string loader = project.Kind == ResourceKind.Shader ? _filter.Loader : "";
        ProjectPackStatus(source, new("mod.planning", true));
        _ = ResolveAsync();

        async Task ResolveAsync()
        {
            try
            {
                var edit = await _instanceQueries.QueryAsync<MinecraftInstallEditQuery, MinecraftInstallEditSnapshot>(
                    editRoute, new(target.Root, target.InstanceId), cancellationToken: token).ConfigureAwait(false);
                if (!edit.IsSuccess || edit.Value is not { } instance || instance.InstanceId != target.InstanceId ||
                    instance.RootDirectory != target.Root || instance.GameVersion.Length == 0)
                { Fail(edit.Error?.Message ?? DesktopResourcesText.Raw("target.changed")); return; }
                bool Compatible(ResourceVersion v) => v.File is { } file && file.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) &&
                    v.Games.Contains(instance.GameVersion, StringComparer.OrdinalIgnoreCase) &&
                    project.Sources.Contains(new(v.Provider, v.ProjectId));
                var version = selected;
                if (version is null)
                {
                    var detail = await _queries.QueryAsync<ResourceDetailQuery, ResourceDetail>(detailRoute,
                        new(project.Id, instance.GameVersion, loader) { Sources = project.Sources, MirrorFirst = false },
                        cancellationToken: token).ConfigureAwait(false);
                    if (!detail.IsSuccess || detail.Value is not { IsStale: false } fresh ||
                        fresh.Project.Kind != project.Kind || !fresh.Project.Sources.Contains(source))
                    { Fail(detail.Error?.Message ?? DesktopResourcesText.Raw("target.pack-missing")); return; }
                    version = fresh.Versions.FirstOrDefault(Compatible);
                }
                if (version is null || !Compatible(version))
                { Fail(DesktopResourcesText.Raw("target.pack-missing")); return; }
                var command = new ResourceDownloadCommand(version.Provider, version.ProjectId, version.Id, "", mirror)
                {
                    ExpectedFile = version.File,
                    PackTarget = new(target.Root, target.InstanceId, instance.GameVersion, project.Kind)
                };
                Present(() =>
                {
                    ProjectPackStatus(source, new("mod.installing", true));
                    _ = InstallAsync(command);
                });
            }
            catch (OperationCanceledException) { Present(() => ProjectPackStatus(source, null)); }
            catch (Exception error) when (error is not OutOfMemoryException and not AccessViolationException) { Fail(error.Message); }
        }

        async Task InstallAsync(ResourceDownloadCommand command)
        {
            try
            {
                var result = await _commands.Dispatch(downloadRoute, command, cancellationToken: _downloadsStop.Token).Completion.ConfigureAwait(false);
                if (result.IsSuccess) Present(() => ProjectPackStatus(source, new("mod.installed", false)));
                else if (result.Error?.Code == XsrRuntimeErrors.Cancelled().Code) Present(() => ProjectPackStatus(source, null));
                else Fail(result.Error?.Message ?? DesktopResourcesText.Raw("copy.cea8420e2779"));
            }
            catch (OperationCanceledException) { Present(() => ProjectPackStatus(source, null)); }
            catch (Exception error) when (error is not OutOfMemoryException and not AccessViolationException) { Fail(error.Message); }
        }

        void Fail(string reason) => Present(() => { ProjectPackStatus(source, null); _feedback?.Error(reason); });
        void Present(Action action)
        {
            if (token.IsCancellationRequested) return;
            _presentation.Enqueue(() =>
            {
                if (!_disposed && !token.IsCancellationRequested && target == CurrentInstance()) action();
            });
            Wake(Task.CompletedTask);
        }
    }
}

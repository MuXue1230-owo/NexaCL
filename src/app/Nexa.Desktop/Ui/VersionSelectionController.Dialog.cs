using Nexa.Services.Minecraft;
using Nexa.Services.Minecraft.Management;
using Nexa.Xsr;
using Nexa.Xsr.Renderer;
using Nexa.Xsr.Runtime;

namespace Nexa.Desktop.Ui;

internal sealed partial class VersionSelectionController
{
    private enum LibraryModal { None, Import, Add, Rename, Export }
    private enum PickPurpose { Directory, Version, Modpack, Destination }
    private sealed record PickerResult(long Epoch, PickPurpose Purpose, string? Path);
    private readonly XsrUiEntityId _dialog;
    private LibraryModal _modal;
    private XsrUiEntityId _restore;
    private PickerResult? _picked;
    private bool _savingName;
    private string? _exportDirectory;
    private XsrCommandRouter? _exportCommands;
    private XsrQueryRouter? _exportQueries;
    private InstanceExportFormat _exportKind;
    private Task<XsrResult<InstanceModpackExportPreview>>? _preview;
    private Task<XsrResult>? _exporting;
    private readonly Dictionary<XsrUiEntityId, InstanceExportCategory> _categories = [];
    private readonly HashSet<string> _included = new(StringComparer.Ordinal);
    private bool CanExport => _exportCommands?.TryResolve(InstanceModpackExportContract.Export, out _) is true
        && _exportQueries?.TryResolve(InstanceModpackExportContract.Preview, out _) is true;

    internal void ConfigureExport(XsrCommandRouter commands, XsrQueryRouter queries)
    {
        _exportCommands = commands;
        _exportQueries = queries;
        _revision = -1;
    }

    private Dictionary<string, string> DialogData()
    {
        Dictionary<string, string> data = new()
        {
            ["visible"] = Flag(_modal != LibraryModal.None),
            ["importing"] = Flag(_modal == LibraryModal.Import),
            ["importModpack"] = Flag(_effects?.CanImportModpack == true),
            ["importVersion"] = Flag(_effects?.CanImportVersion == true),
            ["naming"] = Flag(_modal is LibraryModal.Add or LibraryModal.Rename),
            ["title"] = Copy(_modal == LibraryModal.Add ? "directory.add" : "directory.rename"),
            ["path"] = _editingRoot ?? "",
            ["exporting"] = Flag(_modal == LibraryModal.Export),
            ["exportReady"] = Flag(_exportDirectory is not null && _preview is null && _exporting is null)
        };
        foreach (var format in Enum.GetValues<InstanceExportFormat>())
        {
            bool selected = _exportKind == format;
            data[format.ToString()] = Flag(selected);
            data[format + "Style"] = "version-base version-dialog-format" + (selected ? " version-dialog-format-active" : "");
        }
        return data;
    }

    private string ReadField(string key) => _shell.Tree.GetComponent<XsrUiTextInput>(_entities[key])!.ReadDraft().Trim();
    private void WriteField(string key, string value) => _shell.Renderer.SetTextInputValue(_entities[key], value);
    private void OpenDialog(LibraryModal modal, string focus)
    {
        _effects?.CancelDirectoryDoubleClick();
        _modal = modal;
        Reload(_dialog, DialogData());
        _shell.Renderer.Focus(_entities[focus], showIndicator: false);
    }

    private void CloseDialog(bool restoreFocus = true)
    {
        if (_modal == LibraryModal.None) return;
        _modal = LibraryModal.None;
        Interlocked.Increment(ref _viewEpoch);
        _editingRoot = null;
        _exportDirectory = null;
        _preview = null;
        foreach (var row in _categories.Keys) { _views.Remove(row); _dynamic.Remove(row); }
        _categories.Clear();
        _included.Clear();
        Reload(_dialog, DialogData());
        if (restoreFocus && _shell.Tree.IsAlive(_restore)) _shell.Renderer.Focus(_restore, showIndicator: false);
        _restore = default;
    }

    private bool HandleLibraryDialog(string command, XsrUiEntityId source)
    {
        if (command == "ui.versions.cancel") { if (!_savingName && _exporting is null) CloseDialog(); return true; }
        if (_picking || _savingName) return true;
        switch (command)
        {
            case "ui.versions.import":
                _restore = source;
                OpenDialog(LibraryModal.Import, "LibraryAddDirectory");
                return true;
            case "ui.versions.browse":
            case "ui.versions.import-version":
            case "ui.versions.import-modpack":
                CloseDialog(false);
                if (_effects is null && command == "ui.versions.browse") OpenDropdown(false, manualAdd: true);
                else _pending = PickAsync(command switch
                {
                    "ui.versions.browse" => PickPurpose.Directory,
                    "ui.versions.import-version" => PickPurpose.Version,
                    _ => PickPurpose.Modpack
                });
                return true;
            case "ui.versions.rename-save" when _editingRoot is { } path:
                string name = ReadField("LibraryNameInput");
                if (name.Length > 80 || name.Any(char.IsControl))
                { _feedback.Error(Copy("directory.invalid-name")); return true; }
                _pending = SaveNameAsync(path, name, _modal == LibraryModal.Add);
                return true;
            case "ui.versions.export":
                BeginExport(source);
                return true;
            case "ui.versions.export-path":
                if (_exporting is null) _pending = PickAsync(PickPurpose.Destination);
                return true;
            case "ui.versions.export-format":
                if (_exporting is not null) return true;
                foreach (var format in Enum.GetValues<InstanceExportFormat>())
                    if (source == _entities["LibraryExport" + format]) _exportKind = format;
                string destination = ReadField("LibraryExportPath");
                if (destination.Length > 0) WriteField("LibraryExportPath", Path.ChangeExtension(destination, Extension));
                Reload(_dialog, DialogData());
                return true;
            case "ui.versions.export-category":
                if (_exporting is null && _categories.TryGetValue(source, out var category))
                {
                    if (!_included.Add(category.Id)) _included.Remove(category.Id);
                    Reload(source, CategoryData(category));
                }
                return true;
            case "ui.versions.export-save":
                SaveExport();
                return true;
            default: return false;
        }
    }

    private async Task PickAsync(PickPurpose purpose)
    {
        if (_effects is not { } effects) return;
        long epoch = Interlocked.Read(ref _viewEpoch);
        _picking = true;
        try
        {
            string? file = await (purpose == PickPurpose.Modpack ? effects.PickModpackFileAsync()
                : effects.PickDirectoryAsync()).ConfigureAwait(false);
            if (_disposed || epoch != Interlocked.Read(ref _viewEpoch)) return;
            Interlocked.Exchange(ref _picked, new(epoch, purpose, file));
            WakeLibrary();
        }
        catch (Exception error) when (error is not OutOfMemoryException and not AccessViolationException)
        { if (!_disposed && epoch == Interlocked.Read(ref _viewEpoch)) _feedback.Error(Copy("folder.failed")); }
        finally { _picking = false; }
    }

    private void WakeLibrary()
    {
        if (!_disposed) _store.Publish(_store.Resolve(VersionSelectionState.Key("list.visible")), true);
    }

    private void BeginNaming(string path, bool adding)
    {
        if (!Path.IsPathFullyQualified(path)) { _feedback.Error(Copy("directory.failed")); return; }
        try { path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)); }
        catch (Exception error) when (error is ArgumentException or IOException or NotSupportedException)
        { _feedback.Error(Copy("directory.failed")); return; }
        var current = Snapshot.Directories.FirstOrDefault(item => Nexa.Core.PathIdentity.Comparer.Equals(item.Path, path));
        if (adding && current is not null)
        {
            _pending = Dispatch(MinecraftLibraryRoutes.Directory, new MinecraftLibraryDirectoryCommand(current.Path), closeChooser: true);
            return;
        }
        CloseDropdown(false);
        _restore = _entities[adding ? "LibraryImport" : "LibraryChooseDirectory"];
        _editingRoot = path;
        string value = current?.DisplayName ?? Path.GetFileName(path);
        if (value.Length > 80) value = value[..(char.IsHighSurrogate(value[79]) ? 79 : 80)];
        WriteField("LibraryNameInput", value);
        OpenDialog(adding ? LibraryModal.Add : LibraryModal.Rename, "LibraryNameInput");
    }

    private async Task SaveNameAsync(string path, string name, bool add)
    {
        long epoch = Interlocked.Read(ref _viewEpoch);
        _savingName = true;
        try
        {
            if (add)
            {
                if (!_commands.TryResolve(MinecraftLibraryRoutes.Directory, out var route)) { _feedback.Error(Copy("service.unavailable")); return; }
                var result = await _commands.Dispatch(route, new MinecraftLibraryDirectoryCommand(path, true), cancellationToken: _lifetime.Token).Completion.ConfigureAwait(false);
                if (_disposed || epoch != Interlocked.Read(ref _viewEpoch)) return;
                if (!result.IsSuccess) { _feedback.Error(Copy("directory.failed")); return; }
                if (Nexa.Core.PathIdentity.Comparer.Equals(path, MinecraftLibraryContract.OfficialDirectory))
                {
                    Interlocked.Exchange(ref _pendingEpoch, epoch);
                    Interlocked.Exchange(ref _pendingCloseChooser, 1);
                    WakeLibrary();
                    return;
                }
            }
            await Dispatch(MinecraftLibraryRoutes.Rename, new MinecraftLibraryRenameCommand(path, name), closeChooser: true).ConfigureAwait(false);
        }
        finally { _savingName = false; }
    }

    private string Extension => _exportKind == InstanceExportFormat.Mrpack ? ".mrpack" : ".zip";

    private void BeginExport(XsrUiEntityId source)
    {
        var snapshot = Snapshot;
        var current = snapshot.Instances.FirstOrDefault(item => item.Id == snapshot.SelectedInstanceId);
        if (current is null || !CanExport || _exporting is not null ||
            !_exportQueries!.TryResolve(InstanceModpackExportContract.Preview, out var route)) return;
        _restore = source;
        _exportDirectory = current.DirectoryPath;
        _exportKind = InstanceExportFormat.Mrpack;
        _included.UnionWith(["mods", "config", "defaultconfigs"]);
        WriteField("LibraryExportName", current.Id);
        WriteField("LibraryExportVersion", "1.0.0");
        WriteField("LibraryExportPath", "");
        _preview = _exportQueries.QueryAsync<InstanceModpackExportQuery, InstanceModpackExportPreview>(
            route, new(current.DirectoryPath), cancellationToken: _lifetime.Token).AsTask();
        _pending = ObserveDialogAsync(_preview);
        OpenDialog(LibraryModal.Export, "LibraryExportName");
    }

    private async Task ObserveDialogAsync(Task task)
    {
        try { await task.ConfigureAwait(false); }
        catch (Exception error) when (error is not OutOfMemoryException and not AccessViolationException)
        { /* The scheduler observes completion. Errors are shown on the UI frame. */ }
        WakeLibrary();
    }

    private static string CategoryKey(string id) => "LibraryExportCategory." + SafeSuffix("kind:", id);
    private Dictionary<string, string> CategoryData(InstanceExportCategory item) => new()
    {
        ["key"] = CategoryKey(item.Id),
        ["label"] = _shell.Renderer.LocalizeText(item.Label) + " · " + Number(item.FileCount),
        ["selected"] = Flag(_included.Contains(item.Id))
    };

    private void SaveExport()
    {
        if (_modal != LibraryModal.Export || _exporting is not null || _preview is not null || _exportDirectory is null ||
            _exportCommands is null || !_exportCommands.TryResolve(InstanceModpackExportContract.Export, out var route)) return;
        string name = ReadField("LibraryExportName"), version = ReadField("LibraryExportVersion"), path = ReadField("LibraryExportPath");
        if (name.Length == 0 || version.Length == 0 || !Path.IsPathFullyQualified(path))
        { _feedback.Error(Copy("export.invalid")); return; }
        if (!path.EndsWith(Extension, StringComparison.OrdinalIgnoreCase))
        {
            path = Path.ChangeExtension(path, Extension);
            WriteField("LibraryExportPath", path);
        }
        var categories = _categories.Values.Where(item => _included.Contains(item.Id)).Select(item => item.Id).ToArray();
        _exporting = _exportCommands.Dispatch(route, new InstanceModpackExportCommand(
            _exportDirectory, path, name, version, categories)
        { Format = _exportKind }, cancellationToken: _lifetime.Token).Completion;
        _pending = ObserveDialogAsync(_exporting);
        Reload(_dialog, DialogData());
    }

    private void UpdateLibraryDialog()
    {
        if (Interlocked.Exchange(ref _picked, null) is { } result && result.Epoch == _viewEpoch)
        {
            if (string.IsNullOrWhiteSpace(result.Path))
            {
                if (_modal == LibraryModal.None) _shell.Renderer.Focus(_entities["LibraryImport"], showIndicator: false);
            }
            else switch (result.Purpose)
                {
                    case PickPurpose.Directory: BeginNaming(result.Path, adding: true); break;
                    case PickPurpose.Version: _effects!.ImportVersion(result.Path); break;
                    case PickPurpose.Modpack: _effects!.ImportModpack(result.Path); break;
                    case PickPurpose.Destination when _modal == LibraryModal.Export && _exportDirectory is not null:
                        WriteField("LibraryExportPath", Path.Combine(result.Path, Path.GetFileName(Path.TrimEndingDirectorySeparator(_exportDirectory)) + Extension));
                        break;
                }
        }
        if (_exporting is { IsCompleted: true } writing)
        {
            _exporting = null;
            if (PendingQuery.Succeeded(writing)) { CloseDialog(); _feedback.Success(Copy("export.saved")); }
            else
            {
                _feedback.Error(writing.IsCompletedSuccessfully ? writing.Result.Error?.Message ?? Copy("export.error") : Copy("export.error"));
                Reload(_dialog, DialogData());
            }
        }
        if (_modal != LibraryModal.Export) return;
        if (!Snapshot.Instances.Any(item => Nexa.Core.PathIdentity.Comparer.Equals(item.DirectoryPath, _exportDirectory)))
        { CloseDialog(); return; }
        if (_preview is not { IsCompleted: true } pending) return;
        _preview = null;
        if (!PendingQuery.Succeeded(pending) || !Nexa.Core.PathIdentity.Comparer.Equals(pending.Result.Value!.InstanceDirectory, _exportDirectory))
        {
            CloseDialog();
            _feedback.Error(pending.IsCompletedSuccessfully ? pending.Result.Error?.Message ?? Copy("export.error") : Copy("export.error"));
            return;
        }
        foreach (var item in pending.Result.Value!.Categories)
        {
            var row = Append(_entities["LibraryExportCategories"], "VersionExportCategory.d.nxml", CategoryData(item));
            _categories.Add(row, item);
        }
        Reload(_dialog, DialogData());
    }
}

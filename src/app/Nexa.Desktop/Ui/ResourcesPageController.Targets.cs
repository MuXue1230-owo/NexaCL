using Nexa.Services.Minecraft;
using Nexa.Services.Minecraft.Install;
using Nexa.Xsr.Renderer;
using Nexa.Xsr.Runtime;

namespace Nexa.Desktop.Ui;

internal sealed partial class ResourcesPageController
{
    private Func<MinecraftLibrarySnapshot?>? _installLibrary;
    private XsrCommandRouter? _instanceCommands;
    private MinecraftInstallEditQuery? _pinnedTarget;
    private bool _downloadOnly;
    private MinecraftLibrarySnapshot? _lastTargetLibrary, _listedTargets;
    private MinecraftInstanceDescriptor? _activeTarget;
    private MinecraftInstallEditQuery? _resolvedTarget;
    private string _targetSearch = "";

    internal void ConfigureInstallTargets(Func<MinecraftLibrarySnapshot?> library, XsrCommandRouter commands)
    {
        _installLibrary = library;
        _instanceCommands = commands;
    }

    private MinecraftInstallEditQuery? TargetQuery()
    {
        if (_installLibrary is null) return _selectedInstance?.Invoke();
        var library = _installLibrary();
        if (ReferenceEquals(_lastTargetLibrary, library)) return _resolvedTarget;
        _lastTargetLibrary = library;
        _resolvedTarget = null;
        _activeTarget = null;
        if (_downloadOnly || library is null || library.IsProvisional || library.IsLoading) return null;
        // Never silently redirect a pinned install to the currently launched game.
        if (_pinnedTarget is { } pin && pin.RootDirectory != library.RootDirectory) return null;
        string id = _pinnedTarget?.InstanceId ?? library.SelectedInstanceId;
        var descriptor = library.Instances.FirstOrDefault(item => item.Id == id);
        if (descriptor is null || !string.IsNullOrWhiteSpace(descriptor.MetadataError)) return null;
        _activeTarget = descriptor;
        return _resolvedTarget = new(library.RootDirectory, id);
    }

    private static string InstanceName(MinecraftInstanceDescriptor instance) =>
        string.IsNullOrWhiteSpace(instance.Metadata.DisplayName) ? instance.Id : instance.Metadata.DisplayName;

    private string TargetCaption()
    {
        if (_installLibrary is null) return L(DesktopResourcesText.Raw("target.current"));
        if (_downloadOnly) return L(DesktopResourcesText.Raw("target.download"));
        if (_instanceReading is not null) return L(DesktopResourcesText.Raw("target.read"));
        return TargetQuery() is null ? L(DesktopResourcesText.Raw("target.choose")) : InstanceName(_activeTarget!);
    }

    private static string LoaderFilter(MinecraftInstallEditSnapshot instance)
    {
        foreach (var item in instance.Selection)
        {
            string? loader = item.Loader switch
            {
                InstallLoader.Fabric or InstallLoader.LegacyFabric => "fabric",
                InstallLoader.NeoForge => "neoforge",
                InstallLoader.Forge or InstallLoader.Cleanroom => "forge",
                InstallLoader.Quilt => "quilt",
                _ => null
            };
            if (loader is not null) return loader;
        }
        return "";
    }

    private void RefreshTargetOptions(bool force)
    {
        var library = _installLibrary?.Invoke();
        string text = _shell.Tree.GetComponent<XsrUiTextInput>(_filterSearch)!.ReadDraft().Trim();
        if (!force && ReferenceEquals(library, _listedTargets) && _targetSearch == text) return;
        _listedTargets = library;
        _targetSearch = text;
        foreach (var entity in _filterActions.Where(entity => _shell.Tree.Name(entity).StartsWith("ResourceFilterOption.", StringComparison.Ordinal)).ToArray())
        { _actions.Remove(entity); _filterActions.Remove(entity); }
        Clear(_filterOptions, []);
        _shell.Tree.GetComponent<XsrUiScroll>(_filterOptions)!.OffsetY = 0;
        Add("Follow", L(DesktopResourcesText.Raw("target.follow")), null, false);
        Add("Download", L(DesktopResourcesText.Raw("target.download")), null, true);
        if (library is { IsProvisional: false, IsLoading: false })
        {
            for (int i = 0, shown = 0; i < library.Instances.Count && shown < 150; i++)
            {
                var item = library.Instances[i];
                string name = InstanceName(item);
                if (!string.IsNullOrWhiteSpace(item.MetadataError) ||
                    !name.Contains(text, StringComparison.OrdinalIgnoreCase) && !item.Id.Contains(text, StringComparison.OrdinalIgnoreCase)
                    && !item.VersionId.Contains(text, StringComparison.OrdinalIgnoreCase)) continue;
                string label = name == item.Id ? name : name + " · " + item.Id;
                if (item.VersionId.Length > 0 && item.VersionId != item.Id) label += "  ·  " + item.VersionId;
                Add(i.ToString(System.Globalization.CultureInfo.InvariantCulture), label, new(library.RootDirectory, item.Id), false);
                shown++;
            }
        }
        FitFilterHeight(searchable: true);

        void Add(string key, string label, MinecraftInstallEditQuery? pin, bool download)
        {
            bool selected = _pinnedTarget == pin && _downloadOnly == download;
            var row = AppendResource(_filterOptions, "ResourceTargetOption.d.nxml", new()
            {
                ["key"] = "ResourceFilterOption." + key,
                ["title"] = label,
                ["selected"] = Flag(selected),
                ["indicator"] = selected ? "lucide/check" : ""
            });
            _filterActions.Add(row);
            _actions[row] = () =>
            {
                CloseFilter(true);
                if (!ReferenceEquals(library, _installLibrary?.Invoke())) return;
                Cancel();
                _pinnedTarget = pin;
                _downloadOnly = download;
                _lastTargetLibrary = null;
                _resolvedTarget = null;
                _activeTarget = null;
                SyncModTarget();
                if (TargetQuery() is not null) UseCurrentInstance();
                else UpdateContinuousStatus();
            };
        }
    }
}

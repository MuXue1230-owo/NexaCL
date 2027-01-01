using Nexa.Services.Minecraft.Install;
using Nexa.Services.Resources;
using Nexa.Xsr;
using Nexa.Xsr.Renderer;
using Nexa.Xsr.Renderer.Nxml;
using Nexa.Xsr.Runtime;

namespace Nexa.Desktop.Ui;

internal sealed partial class ResourcesPageController
{
    private readonly NxmlDynamicContent _resourceDynamic;
    private XsrCommandRouter? _resourceCatalogCommands;
    private Task<XsrResult>? _resourceGamesReading;
    private XsrUiEntityId _filterOverlay, _filterAnchor, _filterOptions, _filterSearch, _filterCard;
    private readonly List<XsrUiEntityId> _filterActions = [];
    private string? _openFilterKind;
    private string _gameFilterDraft = "";
    private long _gameFilterRevision = -1;

    private ResourceSearchQuery? _filterDraft;
    private bool _draftHideInstalled, _draftHideLibraries;

    private void BindFilterPanel()
    {
        BindResource("ResourceFilterButton", () =>
        {
            _filterDraft = _filter;
            _draftHideInstalled = _hideInstalled;
            _draftHideLibraries = _hideLibraries;
            WorkspaceResource(("filterVisible", "true"));
            UpdateFilterCaptions();
            UpdateResourceChecks();
            _shell.Renderer.Focus(_game, showIndicator: false);
        });
        foreach (string key in new[] { "ResourceFilterDialog", "ResourceFilterBackdrop", "ResourceFilterCancel" })
            BindResource(key, () => CloseFilterPanel(true));
        BindResource("ResourceFilterClear", () =>
        {
            _filterDraft = _filter with { GameVersion = "", Loader = "", Tag = "" };
            _draftHideInstalled = _draftHideLibraries = false;
            UpdateFilterCaptions();
            UpdateResourceChecks();
        });
        BindResource("ResourceHideInstalled", () => { _draftHideInstalled = !_draftHideInstalled; UpdateResourceChecks(); });
        BindResource("ResourceHideLibraries", () => { _draftHideLibraries = !_draftHideLibraries; UpdateResourceChecks(); });
        BindResource("ResourceFilterApply", () =>
        {
            if (_filterDraft is not { } draft) return;
            bool changedQuery = draft.GameVersion != _filter.GameVersion || draft.Loader != _filter.Loader || draft.Tag != _filter.Tag;
            _filter = _filter with { GameVersion = draft.GameVersion, Loader = draft.Loader, Tag = draft.Tag, Provider = null };
            _hideInstalled = _draftHideInstalled;
            _hideLibraries = _draftHideLibraries;
            CloseFilterPanel(true);
            if (_hideInstalled) ReadContext();
            if (changedQuery) Search();
            else if (_result is not null) ShowResults();
        });
    }

    private void CloseFilterPanel(bool restoreFocus)
    {
        CloseFilter(false);
        if (_filterDraft is null) return;
        _filterDraft = null;
        WorkspaceResource(("filterVisible", "false"));
        UpdateFilterCaptions();
        UpdateResourceChecks();
        if (restoreFocus) _shell.Renderer.Focus(_entities["ResourceFilterButton"], showIndicator: false);
    }

    private static string FilterPanelClass(bool loaderVisible) => loaderVisible
        ? "resource-filter-panel resource-filter-full" : "resource-filter-panel resource-filter-compact";

    private void ResetCategoryFilters()
    {
        if (!_entities.ContainsKey("ResourceTag")) return;
        bool loaderVisible = _filter.Kind is ResourceKind.Mod or ResourceKind.Modpack or ResourceKind.Shader;
        if (!loaderVisible) _filter = _filter with { Loader = "" };
        ReloadResource(_filters, ("loaderVisible", Flag(loaderVisible)), ("panelClass", FilterPanelClass(loaderVisible)));
        UpdateFilterCaptions();
        CloseFilter(false);
    }

    private void UpdateFilterCaptions()
    {
        var settings = _filterDraft ?? _filter;
        if (_filterDraft is null)
            WorkspaceResource(("filterActive", Flag(settings.GameVersion.Length != 0 || settings.Loader.Length != 0 ||
                settings.Tag.Length != 0 || _hideInstalled || _hideLibraries)));
        Caption(_game, settings.GameVersion.Length == 0 ? DesktopResourcesText.Raw("copy.8be216be7a84") : settings.GameVersion);
        Caption(_loader, settings.Loader.Length == 0 ? DesktopResourcesText.Raw("copy.7a2bd8b6cb0e") : settings.Loader);
        // The category label is declared alongside its dual-provider identity in NXML.
        string tag = DesktopResourcesText.Raw("copy.a1054434857f");
        void FindTag(NxmlIrNode node)
        {
            if (node.Key == "ResourceFilterOption." + settings.Tag) tag = node.Content ?? tag;
            foreach (var child in node.Children) FindTag(child);
        }
        FindTag(DesktopMarkup.Dynamic(TagTemplate()).Root);
        Caption(_entities["ResourceTag"], tag);
    }

    private void Caption(XsrUiEntityId entity, string caption)
    {
        string field = entity == _game ? "game" : entity == _loader ? "loader"
            : "tag";
        ReloadResource(_filters, (field, _shell.Renderer.LocalizeText(caption)));
    }

    private string TagTemplate() => "ResourceFilterTag" + (_filter.Kind switch
    {
        ResourceKind.Mod => "Mod",
        ResourceKind.Modpack => "Modpack",
        ResourceKind.ResourcePack => "ResourcePack",
        ResourceKind.Shader => "Shader",
        _ => "Other",
    }) + ".d.nxml";

    private void OpenFilter(string kind)
    {
        bool toggle = _openFilterKind == kind;
        CloseFilter(false);
        if (toggle) return;
        WorkspaceResource(("overlayVisible", "true"));
        _openFilterKind = kind;
        _filterAnchor = _entities["Resource" + kind];
        var metric = DesktopResourcesText.Metric("overlay");
        _filterOverlay = AppendResource(_entities["ResourceOverlaySlot"], "ResourceFilterDropdown.d.nxml", new()
        {
            ["height"] = Number(Math.Min(metric.MaxHeight!.Value, Math.Max(metric.Height!.Value, _shell.Renderer.Viewport.Height - metric.Margin.Left))),
            ["searchable"] = Flag(kind is "Game" or "CurrentInstance"),
            ["searchLabel"] = L(DesktopResourcesText.Raw(kind == "CurrentInstance" ? "target.search" : "target.game")),
            ["anchor"] = kind == "CurrentInstance" ? "ResourceTargetAnchor" : "Resource" + kind,
            ["indicator"] = "true"
        });
        var names = new Dictionary<string, XsrUiEntityId>(StringComparer.Ordinal);
        _shell.Tree.Walk(_filterOverlay, entity => { names[_shell.Tree.Name(entity)] = entity; return true; });
        _filterCard = names["ResourceFilterCard"];
        _filterOptions = names["ResourceFilterOptions"]; _filterSearch = names["ResourceFilterSearch"];
        _actions[_filterOverlay] = () => CloseFilter(true);
        _actions[names["ResourceFilterDismiss"]] = () => CloseFilter(true);
        _filterActions.Add(_filterOverlay); _filterActions.Add(names["ResourceFilterDismiss"]);
        if (kind == "CurrentInstance")
        {
            RefreshTargetOptions(true);
            _shell.Renderer.Focus(_filterSearch, showIndicator: false);
        }
        else if (kind == "Game")
        {
            _gameFilterDraft = ""; _gameFilterRevision = -1;
            if (_resourceCatalogCommands?.TryResolve(InstallCatalogRoutes.Read, out var route) == true)
            {
                _resourceGamesReading = _resourceCatalogCommands.Dispatch(route, new InstallCatalogReadCommand(), cancellationToken: _downloadsStop.Token).Completion;
                Wake(_resourceGamesReading, _downloadsStop.Token);
            }
            RefreshGameOptions();
            _shell.Renderer.Focus(_filterSearch, showIndicator: false);
        }
        else
        {
            string template = kind switch { "Tag" => TagTemplate(), "Loader" when _filter.Kind == ResourceKind.Shader => "ResourceFilterShaderLoader.d.nxml", _ => "ResourceFilter" + kind + ".d.nxml" };
            var root = AppendResource(_filterOptions, template, new());
            RegisterFilterOptions(root);
            FitFilterHeight(searchable: false);
            var first = _filterActions.FirstOrDefault(entity => _shell.Tree.Name(entity).StartsWith("ResourceFilterOption.", StringComparison.Ordinal));
            if (first.IsAssigned) _shell.Renderer.Focus(first, showIndicator: false);
        }
    }

    private void RegisterFilterOptions(XsrUiEntityId root)
    {
        _shell.Tree.Walk(root, entity =>
        {
            string name = _shell.Tree.Name(entity);
            if (!name.StartsWith("ResourceFilterOption.", StringComparison.Ordinal)) return true;
            string value = name["ResourceFilterOption.".Length..];
            _actions[entity] = () => SelectFilter(value);
            _filterActions.Add(entity);
            return true;
        });
    }

    private void SelectFilter(string value)
    {
        if (_filterDraft is not { } draft) return;
        _filterDraft = _openFilterKind switch
        {
            "Game" => draft with { GameVersion = value },
            "Loader" => draft with { Loader = value },
            "Tag" => draft with { Tag = value },
            _ => draft,
        };
        CloseFilter(true); UpdateFilterCaptions();
    }

    private void UpdateFilter()
    {
        if (_resourceGamesReading is { IsCompleted: true } done)
        {
            _resourceGamesReading = null;
            if (!done.IsCompletedSuccessfully || !done.Result.IsSuccess)
                WorkspaceResource(("status", L(DesktopResourcesText.Raw("copy.088ef6d8a832"))));
        }
        if (_openFilterKind == "Game") RefreshGameOptions();
        if (_openFilterKind == "CurrentInstance") RefreshTargetOptions(false);
        if (_filterOverlay.IsAssigned) FitFilterHeight(searchable: _openFilterKind is "Game" or "CurrentInstance");
    }

    private void RefreshGameOptions()
    {
        InstallCatalogSnapshot? games = _store.TryResolve(InstallCatalogStateContract.StateKey, out var key)
            ? _store.Read<InstallCatalogState>(key).Value?.Catalogs.FirstOrDefault(item => item.Loader is null) : null;
        string draft = _shell.Tree.GetComponent<XsrUiTextInput>(_filterSearch)!.ReadDraft().Trim();
        long revision = games?.Revision ?? 0;
        if (_gameFilterRevision == revision && draft == _gameFilterDraft) return;
        _gameFilterRevision = revision; _gameFilterDraft = draft;
        foreach (var entity in _filterActions.Where(entity => _shell.Tree.Name(entity).StartsWith("ResourceFilterOption.", StringComparison.Ordinal)).ToArray())
        { _actions.Remove(entity); _filterActions.Remove(entity); }
        Clear(_filterOptions, []);
        var versions = (games?.Versions ?? []).Where(MinecraftReleaseFamilies.Published)
            .Select(item => item.Id).Where(value => value.Length > 0).Distinct(StringComparer.Ordinal);
        Add("", DesktopResourcesText.Raw("copy.25efb3d5b616"));
        foreach (string version in versions.Where(value => draft.Length == 0 || value.Contains(draft, StringComparison.OrdinalIgnoreCase))) Add(version, version);
        FitFilterHeight(searchable: true);
        void Add(string value, string title)
        {
            var row = AppendResource(_filterOptions, "ResourceFilterOption.d.nxml", new()
            { ["key"] = "ResourceFilterOption." + (value.Length == 0 ? "" : ResourceIdentity(value)), ["title"] = title });
            _actions[row] = () => SelectFilter(value);
            _filterActions.Add(row);
        }
    }

    private void FitFilterHeight(bool searchable)
    {
        int count = _filterActions.Count(entity => _shell.Tree.Name(entity).StartsWith("ResourceFilterOption.", StringComparison.Ordinal));
        var metric = DesktopResourcesText.Metric("overlay");
        double height = Math.Min(Math.Max(metric.MinHeight!.Value, _shell.Renderer.Viewport.Height - metric.Margin.Left),
            Math.Min(metric.MaxHeight!.Value, metric.Padding.Left + count * metric.Width!.Value + (searchable ? metric.Spacing : 0)));
        ReloadResource(_filterOverlay, ("height", Number(height)),
            ("indicator", Flag(count * metric.Width!.Value > height - metric.Padding.Left - (searchable ? metric.Spacing : 0))));
    }

    private void CloseFilter(bool restoreFocus)
    {
        if (!_filterOverlay.IsAssigned) return;
        foreach (var entity in _filterActions) _actions.Remove(entity);
        _filterActions.Clear();
        WorkspaceResource(("overlayVisible", "false"));
        RemoveResource(_filterOverlay); _filterOverlay = default; _openFilterKind = null;
        if (restoreFocus && _shell.Tree.IsAlive(_filterAnchor)) _shell.Renderer.Focus(_filterAnchor, showIndicator: false);
    }
}

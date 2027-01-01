using System.Collections.Concurrent;
using Nexa.Services.Minecraft.Install;
using Nexa.Services.Resources;
using Nexa.Xsr;
using Nexa.Xsr.Renderer;
using Nexa.Xsr.Renderer.Nxml;
using Nexa.Xsr.Runtime;
using Nexa.Xsr.State;

namespace Nexa.Desktop.Ui;

internal static class ResourcesPresentationState
{
    internal static readonly XsrSemanticId Wake = XsrSemanticId.Parse("ui.resources.wake");
    internal static void DeclareState(XsrStateStoreBuilder builder) => builder.Cell<long>(Wake, "Nexa.Desktop.Resources");
}

/// <summary>Presentation-only catalog. Request replacement cancels and forgets the old query.</summary>
internal sealed partial class ResourcesPageController : IDisposable
{
    private static readonly XsrSemanticId Action = XsrSemanticId.Parse("ui.resources.action");
    private readonly XsrUiShell _shell;
    private readonly DesktopUiIntentSink _intents;
    private readonly XsrQueryRouter _queries;
    private readonly XsrStateStore _store;
    private readonly Action<Uri> _open;
    private readonly DesktopFunctionPatches _functionPatches;
    private readonly DesktopSidecarSignals? _sidecarSignals;
    private readonly DesktopSidecarUiPatches? _sidecarUi;
    private long _captionRevision = -1;
    private long _moduleRevision = -1;
    private readonly Dictionary<XsrUiEntityId, Action> _actions = [];
    private readonly ConcurrentQueue<XsrUiEntityId> _pending = new();
    private readonly Dictionary<string, XsrUiEntityId> _entities = [];
    private readonly List<XsrUiEntityId> _listActions = [];
    private readonly List<XsrUiEntityId> _detailActions = [];
    private readonly List<(XsrUiEntityId Track, double Minimum)> _segments = [];
    private readonly XsrUiEntityId _search, _game, _loader, _status, _previous, _next, _detailBody;
    private CancellationTokenSource _stop = new();
    private CancellationTokenSource _contextStop = new();
    private CancellationTokenSource _iconStop = new();
    private CancellationTokenSource _translationStop = new();
    private XsrCommandRouter? _commands;
    private Func<Task<string?>>? _pickDownload;
    private Func<string?>? _modpackRoot;
    internal void ConfigureModpackRoot(Func<string?> root) => _modpackRoot = root;
    private Func<Task<string?>>? _pickModpack;
    private Action<string>? _openModpack;
    private bool _pickingModpack;
    /// <summary>Routes a picked local archive through the same admission, preview and confirmation as a dropped file.</summary>
    internal void ConfigureModpackImport(Func<Task<string?>> pick, Action<string> open) { _pickModpack = pick; _openModpack = open; }
    private DesktopFeedbackService? _feedback;
    private readonly CancellationTokenSource _downloadsStop = new();
    private CancellationTokenSource _planStop = new();
    private Task<XsrResult<ResourceInstallPlan>>? _planning;
    private ResourceModInstallCommand? _installDraft;
    private bool _optionalVisible;
    private XsrUiEntityId _optionalInstall;
    private bool _installReturnDetail;
    private readonly HashSet<ResourceReference> _optionalSelection = [];
    private bool _picking, _favoriteMode, _hideInstalled, _hideLibraries;
    private Task<XsrResult<ResourceFavoritesSnapshot>>? _favoritesReading;
    private ResourceFavoritesSnapshot _favorites = new([]);
    private Task<XsrResult<ResourceInstanceContext>>? _contextReading;
    private ResourceInstanceQuery? _contextRequest;
    private readonly ConcurrentQueue<Action> _presentation = new();
    private readonly List<(XsrUiEntityId Entity, Task<XsrResult<ResourceTranslation>> Read)> _translations = [];
    private ResourceProject? _detailProject;
    private Task<XsrResult<ResourceSearchResult>>? _searching;
    private Task<XsrResult<ResourceDetail>>? _reading;
    private readonly List<(XsrUiEntityId Entity, Task<XsrResult<ResourceIconResult>> Read)> _icons = [];
    private readonly List<ResourcePageIcon> _iconDescriptors = [];
    private XsrUiEntityId _iconPage;
    private Task<XsrResult<MinecraftInstallEditSnapshot>>? _instanceReading;
    private MinecraftInstallEditQuery? _instanceRequest;
    private XsrQueryRouter? _instanceQueries;
    private Func<MinecraftInstallEditQuery?>? _selectedInstance;
    private ResourceSearchQuery _filter = new() { MirrorFirst = false };
    private readonly bool _mainland;
    private readonly bool _inlineTranslations;
    private readonly Func<bool>? _mirrorEnabled;
    private bool _preferMirror;
    private ResourceSearchResult? _result;
    private ResourceDetail? _detail;
    private string? _detailId;
    private int _detailPage;
    private bool _started, _disposed, _visible;
    private long _wake;
    private string? _resourcePresentationLanguage;
    private string? _resourceCaptionStamp;
    internal XsrUiEntityId Page { get; }
    internal XsrUiEntityId DetailPage { get; }

    internal ResourcesPageController(XsrUiShell shell, DesktopUiIntentSink intents, XsrQueryRouter queries,
        XsrStateStore store, Action<Uri> open, DesktopFunctionPatches? functionPatches = null,
        DesktopSidecarSignals? sidecarSignals = null, DesktopSidecarUiPatches? sidecarUi = null,
        Nexa.Services.RegionalPolicy? regionalPolicy = null, Func<bool>? mirrorEnabled = null, bool inlineTranslations = false)
    {
        _shell = shell; _intents = intents; _queries = queries; _store = store; _open = open;
        _mainland = (regionalPolicy ?? Nexa.Services.RegionalPolicy.Current).IsMainlandChina;
        _mirrorEnabled = mirrorEnabled;
        _inlineTranslations = inlineTranslations;
        _functionPatches = functionPatches ?? new();
        _sidecarSignals = sidecarSignals;
        _sidecarUi = sidecarUi;
        _resourceDynamic = new(shell.Tree, store);
        Page = NxmlUiLoader.LoadDetached(DesktopMarkup.Load("ResourcesPage.nxml"), shell.Tree, store);
        IndexResources(Page);
        var workspaceData = DesktopResourcesText.Defaults();
        workspaceData["viewLabel"] = DesktopResourcesText.Raw("layout.grid");
        workspaceData["currentCaption"] = L(DesktopResourcesText.Raw("target.current"));
        workspaceData["sourceCaption"] = "NexaUnifiedSource";
        workspaceData["initialLoading"] = "false";
        workspaceData["appendLoading"] = "false";
        workspaceData["importModpackVisible"] = "false";
        _workspace = AppendResource(_entities["ResourceWorkspaceSlot"], "ResourceWorkspace.d.nxml", workspaceData);
        InitializeCatalogVirtualMetrics();
        _filters = AppendResource(_entities["ResourceFilterSlot"], "ResourceFilters.d.nxml", new()
        {
            ["game"] = L(DesktopResourcesText.Raw("copy.8be216be7a84")),
            ["loader"] = L(DesktopResourcesText.Raw("copy.7a2bd8b6cb0e")),
            ["tag"] = L(DesktopResourcesText.Raw("copy.a1054434857f")),
            ["loaderVisible"] = "true",
            ["panelClass"] = FilterPanelClass(true),
            ["checkWidth"] = ResourceCheckWidth(),
            ["hideInstalled"] = Flag(_hideInstalled),
            ["hideLibraries"] = Flag(_hideLibraries)
        });
        _search = _entities["ResourceSearch"]; _game = _entities["ResourceGame"]; _loader = _entities["ResourceLoader"];
        InitializeResourceTrack("ResourceCategory", index =>
        { _favoriteMode = index == 0; if (_favoriteMode) ReadFavorites(); else _filter = _filter with { Kind = (ResourceKind)(index - 1), Tag = "" }; ResetCategoryFilters(); Search(); });
        InitializeResourceTrack("ResourceOrder", index => { _filter = _filter with { Order = (ResourceOrder)index }; Search(); });
        BindFilterPanel();
        foreach (string kind in new[] { "Game", "Loader", "Tag" })
        { string captured = kind; BindResource("Resource" + kind, () => OpenFilter(captured)); }
        BindResource("ResourceSearchButton", () => { if (_sidecarSignals?.CatchResourceSearch() != true) Search(); });
        BindResource("ResourceCurrentInstance", () =>
        {
            if (_installLibrary is null) UseCurrentInstance();
            else OpenFilter("CurrentInstance");
        });
        BindResource("ResourceLayout", ToggleCatalogLayout);
        BindResource("ResourceImportModpack", () => _ = ImportLocalModpackAsync());
        BindResource("ResourceReset", () =>
        {
            _shell.Renderer.SetTextInputValue(_search, "");
            _filter = _filter with { GameVersion = "", Loader = "", Tag = "", Provider = null };
            ResetCategoryFilters(); UpdateFilterCaptions(); Search();
        });
        _status = _entities["ResourceStatus"];
        _previous = BindResource("ResourcePrevious", ReturnToListTop);
        _next = BindResource("ResourceNext", RequestNextPage);
        DetailPage = NxmlUiLoader.LoadDetached(DesktopMarkup.Load("ResourceDetailPage.nxml"), shell.Tree, store);
        IndexResources(DetailPage); _detailBody = _entities["ResourceDetailBody"];
        _intents.IntentEmitted += OnIntent; shell.Renderer.FramePreparing += OnFrame;
    }

    private void OnIntent(object? sender, DesktopUiIntentEventArgs args)
    {
        if (args.Intent.Command == Action && (_shell.Stage.Navigation.Current == Page || _shell.Stage.Navigation.Current == DetailPage)) _pending.Enqueue(args.Intent.Source);
    }

    private void OnFrame(object? sender, EventArgs args)
    {
        if (_disposed) return;
        bool visible = _shell.Stage.Navigation.Current == Page || _shell.Stage.Navigation.Current == DetailPage;
        if (visible != _visible)
        {
            if (visible) { _listMediaPaused = false; if (_started) ReadFavorites(); }
            else
            {
                PauseContinuousList();
                Cancel(); CancelTranslations(); ResetModPlans(); ClearInventory();
                // The player can remove files in the version manager between visits.
                foreach (var (key, status) in _modStatus.ToArray())
                    if (!status.Busy && status.Error is null) _modStatus.Remove(key);
                foreach (var (key, status) in _packStatus.ToArray())
                    if (!status.Busy) _packStatus.Remove(key);
            }
            _visible = visible; _shell.Tree.MarkDirty(_shell.Content, XsrUiDirtyKinds.Layout);
        }
        SyncIcons(visible ? _shell.Stage.Navigation.Current : default);
        SyncSidecarSource(_shell.Stage.Navigation.Current == Page);
        if (_shell.Stage.Navigation.Current != Page) CloseFilterPanel(false);
        if (!visible) return;
        UpdateFilter();
        string language = DesktopResourceText.Language(_store);
        // A language session can apply the translated captions after this frame's state change.
        // Refresh retained controls on the next frame too, without issuing another catalog query.
        string captionStamp = L(DesktopResourcesText.Raw("filter.installed"));
        bool languageChanged = _resourcePresentationLanguage is { } previous && previous != language;
        if (languageChanged || _resourceCaptionStamp != captionStamp)
        {
            _resourceCaptionStamp = captionStamp;
            UpdateFilterCaptions(); UpdateResourceChecks(); _captionRevision = -1;
            if (_sidecarUi is null) WorkspaceResource(("searchCaption", L(DesktopResourcesText.Raw("copy.44ce7ae909bb"))));
            if (languageChanged) CancelTranslations();
            if (languageChanged && _inlineTranslations && !_favoriteMode && !_optionalVisible)
            {
                if (_shell.Stage.Navigation.Current == Page) Search();
                else if (_shell.Stage.Navigation.Current == DetailPage && _detailId is not null) ReadDetail(_detailId);
            }
            else if (_shell.Stage.Navigation.Current == Page && _result is not null)
            { if (_favoriteMode) ShowFavorites(); else { ShowResults(); UpdateContinuousStatus(); } }
            else if (_shell.Stage.Navigation.Current == DetailPage && _detail is not null && !_optionalVisible) ShowDetail();
        }
        _resourcePresentationLanguage = language;
        ProjectSidecarCaptions();
        ProjectSidecarModules();
        UpdateSegmentWidths();
        if (_optionalVisible && _shell.Stage.Navigation.Current != DetailPage)
        { _optionalVisible = false; CancelModDraft(); }
        SyncModTarget();
        while (_presentation.TryDequeue(out var publish)) publish();
        StartNextMod();
        if (_runningMod is null && _installDraft is null && _modQueue.Count == 0 && _inventoryChanged) ClearInventory();
        if (_hideInstalled || _installLibrary is not null && _commands is not null && _result is { Projects.Count: > 0 } &&
            (_favoriteMode || _filter.Kind == ResourceKind.Mod)) ReadContext();
        if (_contextReading is { IsCompleted: true } contextRead)
        {
            _contextReading = null;
            if (_contextRequest == CurrentInstance() && PendingQuery.Succeeded(contextRead))
                LoadInventory(contextRead.Result.Value!);
        }
        CheckVisibleUpdates();
        if (_favoritesReading is { IsCompleted: true } favoritesRead)
        {
            _favoritesReading = null;
            if (PendingQuery.Succeeded(favoritesRead))
            {
                _favorites = favoritesRead.Result.Value!;
                if (_favoriteMode && _shell.Stage.Navigation.Current == Page) ShowFavorites();
                else if (_shell.Stage.Navigation.Current == DetailPage && _detail is not null) UpdateFavoriteButton();
            }
            else _feedback?.Error(DesktopResourcesText.Raw("copy.64fd5c67620e"));
        }
        if (_planning is { IsCompleted: true } planned)
        {
            _planning = null;
            if (PendingQuery.Succeeded(planned) && _installDraft is { } draft && MatchesModTarget(draft.Instance))
            {
                var plan = planned.Result.Value!;
                draft = draft with { ExpectedPlanFingerprint = ResourceInstallPlanIdentity.Fingerprint(plan.Versions) };
                _installDraft = draft;
                if (plan.Optional.Count == 0) { _installDraft = null; _ = RunInstallAsync(draft); }
                else
                {
                    if (_shell.Stage.Navigation.Current != DetailPage) _shell.Stage.Navigation.Push(DetailPage);
                    SetModStatus(draft, new("mod.selecting", true));
                    ShowOptionalDependencies(plan);
                }
            }
            else if (_installDraft is { } failed)
            {
                string message = planned.IsCompletedSuccessfully ? planned.Result.Error?.Message ?? L(DesktopResourcesText.Raw("copy.41a78f1cca57")) : L(DesktopResourcesText.Raw("copy.41a78f1cca57"));
                if (_optionalVisible) CloseOptionalPage();
                _installDraft = null;
                SetModStatus(failed, new("mod.failed", false, message));
                StartNextMod();
            }
        }
        for (int i = _translations.Count - 1; i >= 0; i--)
        {
            var (entity, read) = _translations[i];
            if (!read.IsCompleted) continue;
            _translations.RemoveAt(i);
            if (DesktopResourceText.UsesChinese(_store) && PendingQuery.Succeeded(read) && read.Result.Value?.Description is { } description)
            {
                if (!_shell.Tree.IsAlive(entity) || !_resourceTexts.ContainsKey(entity)) continue;
                if (read.Result.Value.Notice is { } notice)
                    description = ResourceFormat("Notice", ("text", description), ("notice", _shell.Renderer.LocalizeText(notice)));
                SetResourceText(entity, description);
            }
        }
        for (int i = _icons.Count - 1; i >= 0; i--)
        {
            var (entity, read) = _icons[i];
            if (!read.IsCompleted) continue;
            _icons.RemoveAt(i);
            if (PendingQuery.Succeeded(read) && read.Result.Value?.Image is { } image)
            {
                _shell.Tree.GetComponent<XsrUiImage>(entity)!.Raster = new(image,
                    [new(new(0, 0, image.Width, image.Height), new(0, 0, 1, 1))])
                { FitToBounds = true };
                _shell.Tree.MarkDirty(entity, XsrUiDirtyKinds.Paint);
            }
        }
        WorkspaceResource(("currentEnabled", Flag(_installLibrary is not null || _instanceReading is null && TargetQuery() is not null)),
            ("currentCaption", TargetCaption()),
            ("importModpackVisible", Flag(_openModpack is not null && !_favoriteMode && _filter.Kind == ResourceKind.Modpack)));
        if (!_started) { _started = true; ReadFavorites(); Search(); }
        while (_pending.TryDequeue(out var source)) if (AdmitResource(source) && _actions.TryGetValue(source, out var action)) action();
        if (_instanceReading is { IsCompleted: true } instanceReading)
        {
            _instanceReading = null;
            if (_instanceRequest != TargetQuery())
                WorkspaceResource(("status", L(DesktopResourcesText.Raw("copy.288a3a86d3d7"))));
            else if (PendingQuery.Succeeded(instanceReading))
            {
                var instance = instanceReading.Result.Value!;
                string loader = _filter.Kind is ResourceKind.Mod or ResourceKind.Modpack ? LoaderFilter(instance)
                    : _filter.Kind == ResourceKind.Shader ? _filter.Loader : "";
                var next = _filter with { GameVersion = instance.GameVersion, Loader = loader };
                bool changed = _filter != next;
                _filter = next;
                UpdateFilterCaptions();
                if (changed || _installLibrary is null) Search();
                else UpdateContinuousStatus();
            }
            else WorkspaceResource(("status", L(DesktopResourcesText.Raw("copy.80731f640cea"))));
        }
        if (_shell.Stage.Navigation.Current == Page && _reading is not null) { Cancel(); _detailId = null; }
        if (_shell.Stage.Navigation.Current == Page) UpdateContinuousList();
        else DeactivateListMedia();
        if (_reading is { IsCompleted: false } && _detailDeadline is { } deadline && DateTimeOffset.UtcNow >= deadline)
        {
            // A stalled source must never leave the detail page spinning forever.
            Cancel();
            ShowFailure(_detailBody, DesktopResourcesText.Raw("copy.2fd0a4f8db55"), () => ReadDetail(_detailId!), _detailActions);
        }
        if (_reading is { IsCompleted: true } reading)
        {
            _reading = null;
            _detailDeadline = null;
            if (PendingQuery.Succeeded(reading)) { _detail = reading.Result.Value!; ShowDetail(); RenewCatalogDetailIfStale(); }
            else if (!_catalogDetailRenewed || _detail is null) ShowFailure(_detailBody, DesktopResourcesText.Raw("copy.2fd0a4f8db55"), () => ReadDetail(_detailId!), _detailActions);
        }
        SyncIcons(_shell.Stage.Navigation.Current == Page || _shell.Stage.Navigation.Current == DetailPage ? _shell.Stage.Navigation.Current : default);
    }

    private string Draft(XsrUiEntityId entity) => entity == _game ? _filter.GameVersion : entity == _loader ? _filter.Loader
        : _shell.Tree.GetComponent<XsrUiTextInput>(entity)!.ReadDraft().Trim();
    private void ProjectSidecarCaptions()
    {
        if (_sidecarUi is null) return;
        var snapshot = _store.Read<XsrUiPatchSnapshot>(_sidecarUi.State);
        if (snapshot.Revision == _captionRevision) return;
        _captionRevision = snapshot.Revision;
        string? caption = snapshot.Value?.CaptionAt(_sidecarUi.SearchIndex);
        var button = _entities["ResourceSearchButton"];
        WorkspaceResource(("searchCaption", caption ?? DesktopResourcesText.Raw("copy.44ce7ae909bb")), ("searchLocalize", Flag(caption is null)));
    }
    private void Search() => BeginContinuousSearch();

    private void ShowResults() => ReconcileVirtualRows();

    private void ReadDetail(string id, XsrUiRasterImage? preview = null)
    {
        Cancel(); _detailId = id; _detail = null;
        Clear(_detailBody, _detailActions);
        // Mount the selected card immediately, even on a cold connection. The full
        // detail response owns actions and can replace this read-only heading.
        if (_detailProject is { } project && project.Id == id)
            ShowProjectHeading(project, preview, ready: false);
        AppendResource(_detailBody, "ResourceLoading.d.nxml", new() { ["key"] = "ResourceDetailLoading", ["message"] = L(DesktopResourcesText.Raw("copy.7e74cabf57c0")) });
        var kind = _detailProject?.Kind ?? _filter.Kind;
        string loader = kind == ResourceKind.DataPack ? "datapack" : kind == ResourceKind.ResourcePack ? "" : _filter.Loader;
        if (_queries.TryResolve(ResourceCatalogContract.Detail, out var route))
        {
            _reading = _queries.QueryAsync<ResourceDetailQuery, ResourceDetail>(route, new(id, _filter.GameVersion, loader) { Sources = _detailProject?.Sources ?? [], MirrorFirst = _filter.MirrorFirst }, cancellationToken: _stop.Token).AsTask();
            _detailDeadline = DateTimeOffset.UtcNow + DetailBudget;
            Wake(_reading);
            Wake(Task.Delay(DetailBudget, _stop.Token), _stop.Token);
        }
        else ShowFailure(_detailBody, DesktopResourcesText.Raw("copy.2fd0a4f8db55"), () => ReadDetail(id), _detailActions);
    }

    private static readonly TimeSpan DetailBudget = TimeSpan.FromSeconds(45);
    private DateTimeOffset? _detailDeadline;

    private void ShowProjectHeading(ResourceProject project, XsrUiRasterImage? preview, bool ready)
    {
        _detailHeading = AppendResource(_detailBody, "ResourceDetailHeading.d.nxml", new()
        {
            ["ready"] = Flag(ready),
            ["title"] = ProjectTitle(DesktopResourceText.Name(project, _store)),
            ["author"] = ResourceFormat("Author", ("author", project.Author), ("source", project.SourceLabel)),
            ["favorite"] = L(IsSaved(project) ? DesktopResourcesText.Raw("copy.dca60869e7d2") : DesktopResourcesText.Raw("copy.60a53514eb92")),
            ["favoriteClass"] = FavoriteClass(IsSaved(project))
        });
        var icon = _entities["ResourceDetailIcon"];
        if (preview is not null) _shell.Tree.GetComponent<XsrUiImage>(icon)!.Raster = preview;
        if (_detailProject is { } source && _catalogRows.TryGetValue(CatalogProjectKey(source), out var row) && row.Attached
            && (source.Id == project.Id || source.Sources.Intersect(project.Sources).Any()))
        {
            XsrUiTransition.Connect(_shell.Tree, _detailHeading, row.Row);
            XsrUiTransition.Connect(_shell.Tree, icon, row.Icon);
            XsrUiTransition.Connect(_shell.Tree, _entities["ResourceDetailTitle"], row.Title);
        }
        if (!ready) return;
        TrackIcon(icon, project, DetailPage);
        BindResource("ResourceFavorite", () => ToggleFavorite(project), _detailActions);
    }

    private void ShowDetail()
    {
        var detail = _detail!;
        // A provider's detail cache and search snapshot may have different timestamps.
        // Keep the count used for this list's sort while displaying the same set of sources.
        long displayDownloads = !_favoriteMode && _detailProject is { Sources.Count: > 0 } listed &&
            listed.Sources.SequenceEqual(detail.Project.Sources) ? listed.Downloads : detail.Project.Downloads;
        var hero = _detailProject?.IconUrl == detail.Project.IconUrl ? DetailIcon()?.Raster : null;
        Clear(_detailBody, _detailActions);
        ShowProjectHeading(detail.Project, hero, ready: true);
        var description = AppendResource(_detailBody, "ResourceDetailDescription.d.nxml", new()
        { ["description"] = DesktopResourceText.Description(detail.Project, _store) });
        RegisterResourceText(_entities["ResourceDetailDescription"], description, "description");
        Translate(_entities["ResourceDetailDescription"], detail.Project);
        if (!string.IsNullOrEmpty(detail.Notice))
            AppendResource(_detailBody, "ResourceDetailNotice.d.nxml", new() { ["notice"] = _shell.Renderer.LocalizeText(detail.Notice) });
        AppendResource(_detailBody, "ResourceDetailTools.d.nxml", new()
        {
            ["sourceCaption"] = SourceCaption([detail.Project]),
            ["info"] = ResourceFormat("DetailInfo", ("source", detail.Project.SourceLabel),
                ("downloads", FormatDownloads(Math.Max(0, ResourceCaptions.DownloadCount(_functionPatches.Runtime, _functionPatches.DownloadCount, displayDownloads)))),
                ("license", detail.License))
        });
        BindResource("ResourceWebsite", () => _open(new Uri(detail.Project.Website)), _detailActions);
        bool mirrorAvailable = MirrorAvailable() && detail.Versions.Any(MirrorEligible);
        _preferMirror &= mirrorAvailable;
        var sources = AppendResource(_detailBody, "ResourceDetailVersionsTitle.d.nxml", new()
        {
            ["mirrorAvailable"] = Flag(mirrorAvailable),
            ["originalCaption"] = OriginalDownloadCaption(detail),
            ["originalClass"] = SourceClass(false),
            ["mirrorClass"] = SourceClass(true),
            ["originalIcon"] = SourceIcon(false),
            ["mirrorIcon"] = SourceIcon(true),
            ["title"] = ResourceFormat(_filter.GameVersion.Length > 0 ? "VersionsGame" : "Versions",
            ("count", detail.Versions.Count.ToString(System.Globalization.CultureInfo.InvariantCulture)), ("game", _filter.GameVersion))
        });
        string SourceClass(bool mirror) => "resource-base resource-button resource-source-button " +
            (mirror ? "resource-source-mirror" : "resource-source-original") +
            (mirror == _preferMirror ? " resource-source-selected" : "");
        string SourceIcon(bool mirror) => mirror == _preferMirror ? "lucide/check" : "lucide/download";
        void SelectSource(bool mirror)
        {
            _preferMirror = mirror && mirrorAvailable && MirrorAvailable();
            ReloadResource(sources, ("originalClass", SourceClass(false)), ("mirrorClass", SourceClass(true)),
                ("originalIcon", SourceIcon(false)), ("mirrorIcon", SourceIcon(true)));
        }
        BindResource("ResourceSourceOriginal", () => SelectSource(false), _detailActions);
        BindResource("ResourceSourceMirror", () => SelectSource(true), _detailActions);
        var detailKind = _detailProject?.Kind ?? detail.Project.Kind;
        if (detailKind == ResourceKind.Mod || IsPack(detailKind))
        {
            _detailModStatus = AppendResource(_detailBody, "ResourceDetailInstall.d.nxml", new()
            { ["show"] = "false", ["busy"] = "false", ["failed"] = "false", ["caption"] = "" });
            var project = _detailProject ?? detail.Project;
            BindResource("ResourceModProblem", () => ShowModProblem(project), _detailActions);
            ProjectDetailModStatus(StatusFor(project));
        }
        if (detail.Versions.Count == 0) AppendResource(_detailBody, "ResourceDetailEmpty.d.nxml", new());
        var versionNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var version in detail.Versions.Skip(_detailPage * 20).Take(20))
        {
            bool release = version.Channel == DesktopResourcesText.Raw("copy.93a48223a516"), beta = version.Channel == "Beta";
            string id = ResourceIdentity(version.Id);
            if (!versionNames.Add(id))
            {
                string origin = id + "." + version.Provider;
                id = origin;
                for (int i = 1; !versionNames.Add(id); i++) id = origin + "." + i.ToString(System.Globalization.CultureInfo.InvariantCulture);
            }
            bool pack = CanInstallPack(detailKind) && version.File is not null;
            bool install = pack || detailKind == ResourceKind.Mod && !_downloadOnly && CurrentInstance() is not null;
            AppendResource(_detailBody, "ResourceVersion.d.nxml", new()
            {
                ["row"] = "ResourceVersion." + id,
                ["channel"] = version.Channel,
                ["icon"] = release ? DesktopResourcesText.Raw("icon-release") : beta ? DesktopResourcesText.Raw("icon-beta") : DesktopResourcesText.Raw("icon-alpha"),
                ["typeClass"] = DesktopResourcesText.Raw(release ? "release-style" : beta ? "beta-style" : "alpha-style"),
                ["name"] = version.Name,
                ["metadata"] = ResourceFormat("Version", ("provider", version.Provider.ToString()), ("channel", version.Channel),
                    ("loaders", string.Join(" / ", version.Loaders)), ("games", string.Join(", ", version.Games))),
                ["download"] = "ResourceDownload." + id,
                ["save"] = "ResourceSaveAs." + id,
                ["canSave"] = Flag(install && version.File is not null),
                ["saveCaption"] = L(DesktopResourcesText.Raw("target.save")),
                ["downloadCaption"] = L(DesktopResourcesText.Raw(version.File is null ? "copy.55c561dc5546" :
                    detailKind == ResourceKind.Modpack ? "modpack.install" : install ? "target.install" : "copy.4673a2306165")),
                ["downloadIcon"] = version.File is null ? DesktopResourcesText.Raw("icon-link") : DesktopResourcesText.Raw("icon-download")
            });
            BindResource("ResourceSaveAs." + id, () => { if (version.File is not null) _ = DownloadAsync(version, saveAs: true); }, _detailActions);
            BindResource("ResourceDownload." + id, () =>
            { if (version.File is null) _open(new Uri(version.Website)); else _ = DownloadAsync(version); }, _detailActions);
        }
        if (detail.Versions.Count > 20)
        {
            AppendResource(_detailBody, "ResourceVersionPages.d.nxml", new()
            {
                ["previous"] = Flag(_detailPage > 0),
                ["next"] = Flag((_detailPage + 1) * 20 < detail.Versions.Count),
                ["page"] = ResourceFormat("Page", ("page", (_detailPage + 1).ToString(System.Globalization.CultureInfo.InvariantCulture)),
                    ("pages", ((detail.Versions.Count + 19) / 20).ToString(System.Globalization.CultureInfo.InvariantCulture)))
            });
            BindResource("ResourceVersionPrevious", () => { _detailPage--; ShowDetail(); }, _detailActions);
            BindResource("ResourceVersionNext", () => { _detailPage++; ShowDetail(); }, _detailActions);
        }
        _shell.Tree.GetComponent<XsrUiScroll>(_detailBody)!.OffsetY = 0;
    }

    private void UpdatePagination() => UpdateContinuousStatus();
    private void ShowFailure(XsrUiEntityId parent, string message, Action retry, List<XsrUiEntityId> actions)
    {
        Clear(parent, actions);
        AppendResource(parent, "ResourceFailure.d.nxml", new() { ["message"] = _shell.Renderer.LocalizeText(message) });
        BindResource("ResourceRetry", retry, actions);
    }
    internal void ConfigureInstanceFilter(XsrQueryRouter queries, Func<MinecraftInstallEditQuery?> selected, XsrCommandRouter? catalogCommands = null)
    { _instanceQueries = queries; _selectedInstance = selected; _resourceCatalogCommands = catalogCommands; }
    private async Task ImportLocalModpackAsync()
    {
        if (_pickModpack is not { } pick || _openModpack is not { } open || _pickingModpack) return;
        _pickingModpack = true;
        try
        {
            if (await pick().ConfigureAwait(false) is { Length: > 0 } file && !_disposed) open(file);
        }
        catch (Exception error) when (error is not OutOfMemoryException and not AccessViolationException)
        { if (!_disposed) _feedback?.Error(error.Message, localizeMessage: false); }
        finally { _pickingModpack = false; }
    }

    private void UseCurrentInstance()
    {
        if (TargetQuery() is not { } query || _instanceQueries is null || !_instanceQueries.TryResolve(MinecraftInstallEditContract.Query, out var route)) return;
        Cancel();
        _instanceRequest = query;
        _instanceReading = _instanceQueries.QueryAsync<MinecraftInstallEditQuery, MinecraftInstallEditSnapshot>(route, query, cancellationToken: _stop.Token).AsTask();
        WorkspaceResource(("status", L(DesktopResourcesText.Raw("copy.34cbc1b5c274"))));
        Wake(_instanceReading);
    }
    internal void ConfigureDownloads(XsrCommandRouter commands, Func<Task<string?>> picker, DesktopFeedbackService feedback)
    { _commands = commands; _pickDownload = picker; _feedback = feedback; }
    private string OriginalDownloadCaption(ResourceDetail detail)
    {
        // File origin is independent of the catalog that provided the metadata.
        var origins = detail.Versions.Where(v => v.File is not null).Select(v =>
            v.Provider == ResourceProvider.CurseForge && Uri.TryCreate(v.File!.Url, UriKind.Absolute, out var uri) &&
                uri.IdnHost is "mod.mcimirror.top" or "mcim-files.pysio.online" ? "MCIM" : v.Provider.ToString())
            .Distinct(StringComparer.Ordinal).Take(2).ToArray();
        if (origins.Length == 0) origins = detail.Project.Sources.Select(s => s.Provider.ToString()).Distinct().Take(2).ToArray();
        return origins.Length == 1 ? origins[0] : L(DesktopResourcesText.Raw("mod.source"));
    }
    private bool MirrorAvailable() => _mainland && _mirrorEnabled?.Invoke() != false;
    private static bool MirrorEligible(ResourceVersion version)
    {
        static bool Hash(string? hash, int length) => hash?.Length == length && hash.All(char.IsAsciiHexDigit);
        return version.Provider == ResourceProvider.Modrinth && version.File is { Size: > 0 } file &&
            (Hash(file.Sha512, 128) || Hash(file.Sha1, 40)) &&
            Uri.TryCreate(file.Url, UriKind.Absolute, out var url) && url.Scheme == "https" && url.IsDefaultPort &&
            url.IdnHost == "cdn.modrinth.com" && url.UserInfo.Length == 0 && url.Query.Length == 0 &&
            url.Fragment.Length == 0 && url.AbsolutePath.StartsWith("/data/", StringComparison.Ordinal);
    }

    private async Task DownloadAsync(ResourceVersion version, ResourceKind? kind = null, bool saveAs = false)
    {
        if (_picking || _commands is null || _pickDownload is null || !_commands.TryResolve(ResourceCatalogContract.Download, out var route)) return;
        bool mirror = kind is null && _preferMirror && MirrorAvailable() && MirrorEligible(version);
        var actualKind = kind ?? _detailProject?.Kind ?? _filter.Kind;
        bool save = saveAs || _downloadOnly || _installLibrary is not null && CurrentInstance() is null;
        if (!save && kind is null && CanInstallPack(actualKind) && _detailProject is { } project)
        { StartPack(project, version, mirror); return; }
        if (!save && actualKind == ResourceKind.Mod && _commands.TryResolve(ResourceCatalogContract.InstallMod, out var installRoute))
        { await InstallModAsync(new(version.Provider, version.ProjectId), version.Id, installRoute, mirror); return; }
        if (actualKind == ResourceKind.Modpack)
        {
            if (!_commands.TryResolve(ResourceModpackContract.Install, out var packRoute)) return;
            string? root = _modpackRoot?.Invoke();
            if (string.IsNullOrWhiteSpace(root)) { _feedback?.Error(DesktopResourcesText.Raw("modpack.select-root")); return; }
            _picking = true;
            try
            {
                IReadOnlyList<string> excluded = []; string? expectedHash = null; bool includeOptional = false;
                if (_feedback is not null && _queries.TryResolve(ResourceModpackContract.Inspect, out var inspectRoute))
                {
                    var inspected = await _queries.QueryAsync<ResourceModpackInspectQuery, MinecraftModpackPreview>(inspectRoute,
                        new(new(version.Provider, version.ProjectId), version.Id, mirror), cancellationToken: _downloadsStop.Token);
                    if (!inspected.IsSuccess) { _feedback.Error(inspected.Error?.Message ?? DesktopResourcesText.Raw("modpack.failed")); return; }
                    expectedHash = inspected.Value!.Sha256;
                    if (inspected.Value.OptionalEntries.Count > 0)
                    {
                        var selected = await ModpackOptionalSelection.ChooseAsync(_feedback, inspected.Value, _shell.Renderer.LocalizeText, _downloadsStop.Token);
                        if (selected is null) return;
                        excluded = selected; includeOptional = true;
                    }
                }
                var result = await _commands.Dispatch(packRoute, new ResourceModpackInstallCommand(new(version.Provider, version.ProjectId), version.Id, root, mirror)
                { IncludeOptional = includeOptional, ExcludedOptionalFiles = excluded, ExpectedArchiveSha256 = expectedHash }, cancellationToken: _downloadsStop.Token).Completion;
                if (!_disposed && !result.IsSuccess && result.Error?.Code != XsrRuntimeErrors.Cancelled().Code)
                    _feedback?.Error(result.Error?.Message ?? DesktopResourcesText.Raw("modpack.failed"));
            }
            catch (OperationCanceledException) { }
            catch (Exception error) when (error is not OutOfMemoryException and not AccessViolationException)
            { if (!_disposed) _feedback?.Error(error.Message); }
            finally { _picking = false; }
            return;
        }
        _picking = true;
        try
        {
            string? folder;
            try { folder = await _pickDownload(); } finally { _picking = false; }
            if (folder is null || _disposed) return;
            var result = await _commands.Dispatch(route, new ResourceDownloadCommand(version.Provider, version.ProjectId, version.Id, folder, mirror), cancellationToken: _downloadsStop.Token).Completion.ConfigureAwait(false);
            if (!_disposed && !result.IsSuccess && result.Error?.Code != XsrRuntimeErrors.Cancelled().Code) _feedback?.Error(result.Error?.Message ?? DesktopResourcesText.Raw("copy.cea8420e2779"));
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is not OutOfMemoryException and not AccessViolationException) { if (!_disposed) _feedback?.Error(DesktopResourcesText.Raw("copy.5eab7ff6cfb1") + error.Message); }
    }
    private void Translate(XsrUiEntityId entity, ResourceProject project, CancellationToken lease = default)
    {
        if (!DesktopResourceText.UsesChinese(_store) || _inlineTranslations || project.Sources.Count == 0 || !_queries.TryResolve(ResourceCatalogContract.Translate, out var route)) return;
        var source = project.Sources[0];
        var token = lease.CanBeCanceled ? lease : _translationStop.Token;
        var read = _queries.QueryAsync<ResourceTranslationQuery, ResourceTranslation>(route, new(source, project.Description), cancellationToken: token).AsTask();
        _translations.Add((entity, read)); Wake(read, token);
    }
    private ResourceInstanceQuery? CurrentInstance() => TargetQuery() is { } selected ? new(selected.RootDirectory, selected.InstanceId, _filter.MirrorFirst) : null;
    private void ReadContext()
    {
        var query = CurrentInstance();
        if (query == _contextRequest) return;
        ClearInventory();
        _contextStop.Dispose(); _contextStop = new();
        _contextRequest = query;
        if (query is not null && _queries.TryResolve(ResourceCatalogContract.Instance, out var route))
        { _contextReading = _queries.QueryAsync<ResourceInstanceQuery, ResourceInstanceContext>(route, query, cancellationToken: _contextStop.Token).AsTask(); Wake(_contextReading); }
    }
    private void ReadFavorites()
    {
        if (_favoritesReading is null && _queries.TryResolve(ResourceCatalogContract.Favorites, out var route))
        { _favoritesReading = _queries.QueryAsync<ResourceFavoritesQuery, ResourceFavoritesSnapshot>(route, new(), cancellationToken: _downloadsStop.Token).AsTask(); Wake(_favoritesReading); }
    }
    private void ShowFavorites()
    {
        string text = _filter.Text;
        var matches = _favorites.Projects.Where(p => text.Length == 0 || p.DisplayName.Contains(text, StringComparison.OrdinalIgnoreCase) || p.Title.Contains(text, StringComparison.OrdinalIgnoreCase) || p.DisplayDescription.Contains(text, StringComparison.OrdinalIgnoreCase)).ToArray();
        _listHasMore = false;
        if (_filter.Order == ResourceOrder.Downloads)
            matches = matches.OrderByDescending(p => p.Downloads).ToArray();
        _result = new(matches, matches.Length, 0) { HasMore = false };
        ShowResults(); UpdatePagination();
    }
    private bool IsSaved(ResourceProject project) => _favorites.Projects.Any(p => p.Sources.Intersect(project.Sources).Any());
    private void UpdateFavoriteButton()
    {
        if (_detail is null || !_detailHeading.IsAssigned || !_shell.Tree.IsAlive(_detailHeading)) return;
        ReloadResource(_detailHeading, ("favorite", L(IsSaved(_detail.Project) ? DesktopResourcesText.Raw("copy.dca60869e7d2") : DesktopResourcesText.Raw("copy.60a53514eb92"))),
            ("favoriteClass", FavoriteClass(IsSaved(_detail.Project))));
    }
    private void ToggleFavorite(ResourceProject project)
    {
        if (_favoritesReading is not null || _commands is null || !_commands.TryResolve(ResourceCatalogContract.Favorite, out var route)) return;
        project = project with { Kind = _detailProject?.Kind ?? project.Kind };
        _favoritesReading = SaveFavoriteAsync(route, new(project, !IsSaved(project)) { ExpectedRevision = _favorites.Revision }); Wake(_favoritesReading);
    }
    private async Task<XsrResult<ResourceFavoritesSnapshot>> SaveFavoriteAsync(XsrCommandId route, ResourceFavoriteCommand command)
    {
        var result = await _commands!.Dispatch(route, command, cancellationToken: _downloadsStop.Token).Completion.ConfigureAwait(false);
        if (!result.IsSuccess)
        {
            _presentation.Enqueue(() => { if (!_disposed) _feedback?.Error(DesktopResourcesText.Raw("copy.64fd5c67620e")); });
        }
        if (!_queries.TryResolve(ResourceCatalogContract.Favorites, out var queryRoute)) throw new InvalidOperationException("Favorites route missing.");
        return await _queries.QueryAsync<ResourceFavoritesQuery, ResourceFavoritesSnapshot>(queryRoute, new(), cancellationToken: _downloadsStop.Token).ConfigureAwait(false);
    }
    private async Task DownloadProjectAsync(ResourceProject project)
    {
        try
        {
            if (_commands is null || PickMissingTarget(project.Kind) || StatusFor(project)?.Busy == true) return;
            if (CanInstallPack(project.Kind)) { StartPack(project, null, false); return; }
            if (TryInstalledAction(project)) return;
            var reference = project.Sources.Count > 0 ? project.Sources[0] : new(ResourceProvider.Modrinth, project.Id);
            if (!_downloadOnly && project.Kind == ResourceKind.Mod && _commands.TryResolve(ResourceCatalogContract.InstallMod, out var installRoute))
            { await InstallModAsync(reference, null, installRoute); return; }
            if (!_queries.TryResolve(ResourceCatalogContract.Detail, out var route)) return;
            bool saveOnly = _downloadOnly;
            var result = await _queries.QueryAsync<ResourceDetailQuery, ResourceDetail>(route, new(project.Id, _filter.GameVersion, project.Kind == ResourceKind.DataPack ? "datapack" : project.Kind == ResourceKind.ResourcePack ? "" : _filter.Loader) { Sources = project.Sources, MirrorFirst = _filter.MirrorFirst }, cancellationToken: _downloadsStop.Token).ConfigureAwait(false);
            var version = result.Value?.Versions.FirstOrDefault(v => v.File is not null);
            if (!result.IsSuccess || version is null) { _feedback?.Error(DesktopResourcesText.Raw("copy.e551e8501b20")); return; }
            if (_disposed) return;
            _presentation.Enqueue(() => { if (!_disposed) _ = DownloadAsync(version, project.Kind, saveOnly); });
            Wake(Task.CompletedTask);
        }
        catch (OperationCanceledException) { }
        catch (Exception e) when (e is not OutOfMemoryException and not AccessViolationException) { if (!_disposed) _feedback?.Error(e.Message); }
    }
    private Task InstallModAsync(ResourceReference source, string? version, XsrCommandId route, bool mirror = false)
    {
        var instance = CurrentInstance();
        if (instance is null) { _feedback?.Error(DesktopResourcesText.Raw("copy.4953eb4500a9")); return Task.CompletedTask; }
        SyncModTarget();
        var command = new ResourceModInstallCommand(source, version, instance with { MirrorFirst = mirror });
        if (_modStatus.TryGetValue(source, out var existing) && existing.Busy)
        {
            if (_shell.Stage.Navigation.Current == DetailPage) _feedback?.Info(DesktopResourcesText.Raw(existing.Term));
            return Task.CompletedTask;
        }
        QueueMod(command);
        return Task.CompletedTask;
    }
    private void QueueMod(ResourceModInstallCommand command, InstalledChange? change = null)
    {
        _modQueue.Enqueue(new(command, change));
        SetModStatus(command, new("mod.queued", true));
        StartNextMod();
    }
    private void StartInstallPlan(ResourceModInstallCommand command)
    {
        _planStop.Cancel(); _planStop.Dispose(); _planStop = new(); _installDraft = command;
        SetModStatus(command, new("mod.planning", true));
        if (_optionalInstall.IsAssigned && _shell.Tree.IsAlive(_optionalInstall))
            ReloadResource(_optionalActions, ("enabled", "false"));
        if (!_queries.TryResolve(ResourceCatalogContract.PlanMod, out var route)) return;
        _planning = _queries.QueryAsync<ResourceModPlanQuery, ResourceInstallPlan>(route, new(command), cancellationToken: _planStop.Token).AsTask(); Wake(_planning);
    }
    private void ShowOptionalDependencies(ResourceInstallPlan plan)
    {
        Cancel();
        _optionalVisible = true;
        Clear(_detailBody, _detailActions);
        AppendResource(_detailBody, "ResourceOptionalHeading.d.nxml", new()
        {
            ["destination"] = TargetCaption() + "  ·  " +
                (plan.Versions.Sum(v => (double)(v.File?.Size ?? 0)) / (1024 * 1024)).ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) + " MiB",
            ["files"] = string.Join("  ·  ", plan.Versions.Select(v => v.File?.Name ?? v.Name)),
            ["summary"] = ResourceFormat("OptionalSummary", ("count", plan.Versions.Count.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            ("cycles", plan.HasCycles ? L(DesktopResourcesText.Raw("copy.3efa6b72a5b3")) : ""))
        });
        foreach (var option in plan.Optional)
        {
            string id = ResourceIdentity(option.Source.ProjectId);
            AppendResource(_detailBody, "ResourceOptionalRow.d.nxml", new()
            {
                ["row"] = "ResourceOptional." + id,
                ["name"] = option.Name,
                ["toggle"] = "ResourceOptionalToggle." + id,
                ["selected"] = L(_optionalSelection.Contains(option.Source) ? DesktopResourcesText.Raw("copy.d2f5277505a4") : DesktopResourcesText.Raw("copy.40f9b4605c33"))
            });
            BindResource("ResourceOptionalToggle." + id, () =>
            {
                if (!_optionalSelection.Add(option.Source)) _optionalSelection.Remove(option.Source);
                StartInstallPlan(_installDraft! with { OptionalDependencies = _optionalSelection.ToArray() });
            }, _detailActions);
        }
        _optionalActions = AppendResource(_detailBody, "ResourceOptionalActions.d.nxml", new() { ["enabled"] = "true" });
        BindResource("ResourceOptionalCancel", () =>
        {
            _planStop.Cancel(); _planning = null;
            if (_installDraft is { } draft) SetModStatus(draft, null);
            _installDraft = null; CloseOptionalPage(); StartNextMod();
        }, _detailActions);
        _optionalInstall = BindResource("ResourceOptionalInstall", () =>
        {
            if (_planning is not null || _installDraft is null) return;
            var command = _installDraft with { OptionalDependencies = _optionalSelection.ToArray() }; _installDraft = null;
            CloseOptionalPage(); _ = RunInstallAsync(command);
        }, _detailActions);
    }
    private void CloseOptionalPage() { _optionalVisible = false; if (_installReturnDetail && _detail is not null) ShowDetail(); else _shell.Stage.Navigation.Pop(); }
    private async Task RunInstallAsync(ResourceModInstallCommand command)
    {
        if (_commands is null || !_commands.TryResolve(ResourceCatalogContract.InstallMod, out var route)) return;
        _runningMod = command;
        SetModStatus(command, new("mod.installing", true));
        try
        {
            var result = await _commands.Dispatch(route, command, cancellationToken: _downloadsStop.Token).Completion.ConfigureAwait(false);
            CompleteMod(command, result.IsSuccess ? null : result.Error?.Message ?? DesktopResourcesText.Raw("copy.8a899b4fa4e8"),
                result.Error?.Code == XsrRuntimeErrors.Cancelled().Code);
        }
        catch (OperationCanceledException) { CompleteMod(command, null, true); }
        catch (Exception e) when (e is not OutOfMemoryException and not AccessViolationException) { CompleteMod(command, e.Message, false); }
    }
    internal static string FormatDownloads(long value)
    {
        double divisor = value >= 1_000_000_000 ? 1_000_000_000 : value >= 1_000_000 ? 1_000_000 : value >= 1_000 ? 1_000 : 1;
        string suffix = divisor == 1_000_000_000 ? DesktopResourcesText.Raw("downloads-b") : divisor == 1_000_000 ? DesktopResourcesText.Raw("downloads-m") : divisor == 1_000 ? DesktopResourcesText.Raw("downloads-k") : "";
        return (value / divisor).ToString(DesktopResourcesText.Raw(divisor == 1 ? "downloads-single-format" : "downloads-scaled-format"), System.Globalization.CultureInfo.InvariantCulture) + suffix;
    }
    private void Cancel() { _detailDeadline = null; ResetCatalogRenewal(); _stop.Cancel(); _stop.Dispose(); _stop = new(); _reading = null; _instanceReading = null; }
    private void CancelIcons() { _iconStop.Cancel(); _iconStop.Dispose(); _iconStop = new(); _icons.Clear(); _iconPage = default; }
    private void CancelTranslations() { _translations.Clear(); _translationStop.Cancel(); _translationStop.Dispose(); _translationStop = new(); }
    private readonly record struct ResourcePageIcon(XsrUiEntityId Entity, string Url, XsrUiEntityId Page, CancellationToken Lease = default);
    private void TrackIcon(XsrUiEntityId entity, ResourceProject project, XsrUiEntityId page, CancellationToken lease = default)
    {
        if (project.IconUrl is not { } url) return;
        ResourcePageIcon descriptor = new(entity, url, page, lease);
        _iconDescriptors.Add(descriptor);
        if (_iconPage == page) ReadIcon(descriptor);
    }
    private void ReadIcon(ResourcePageIcon descriptor)
    {
        if (descriptor.Lease.IsCancellationRequested ||
            _shell.Tree.GetComponent<XsrUiImage>(descriptor.Entity) is { Raster: not null } ||
            !_queries.TryResolve(ResourceCatalogContract.Icon, out var route)) return;
        var token = descriptor.Lease.CanBeCanceled ? descriptor.Lease : _iconStop.Token;
        var read = _queries.QueryAsync<ResourceIconQuery, ResourceIconResult>(route, new(descriptor.Url), cancellationToken: token).AsTask();
        _icons.Add((descriptor.Entity, read)); Wake(read, token);
    }
    private void SyncIcons(XsrUiEntityId page)
    {
        if (_iconPage == page) return;
        var leaving = _iconPage;
        // Hand the same immutable image back only to a still-visible row of the
        // selected project. Its media lifetime and all pending reads stay separate.
        var preview = leaving == DetailPage && page == Page ? DetailIcon()?.Raster : null;
        CancelIcons();
        if (leaving.IsAssigned) ReleaseIcons(leaving);
        _iconPage = page;
        if (preview is not null && _detailProject is { IconUrl: not null } source &&
            (_detail is null || source.IconUrl == _detail.Project.IconUrl) &&
            _catalogRows.TryGetValue(CatalogProjectKey(source), out var row) && row.Attached &&
            row.Project.IconUrl == source.IconUrl)
            ActivateRowMedia(row, preview);
        foreach (var descriptor in _iconDescriptors)
            if (descriptor.Page == page && _shell.Tree.IsAlive(descriptor.Entity)) ReadIcon(descriptor);
    }
    private XsrUiImage? DetailIcon() =>
        _entities.TryGetValue("ResourceDetailIcon", out var id) && _shell.Tree.IsAlive(id)
            ? _shell.Tree.GetComponent<XsrUiImage>(id) : null;

    private void ReleaseIcons(XsrUiEntityId leaving = default)
    {
        // The pending heading can own a preview before its request is registered.
        if ((!leaving.IsAssigned || leaving == DetailPage) && DetailIcon() is { Raster: not null } heading)
        {
            heading.Raster = null;
            _shell.Tree.MarkDirty(_entities["ResourceDetailIcon"], XsrUiDirtyKinds.Paint);
        }
        foreach (var descriptor in _iconDescriptors)
        {
            if (leaving.IsAssigned && descriptor.Page != leaving) continue;
            if (!_shell.Tree.IsAlive(descriptor.Entity) || _shell.Tree.GetComponent<XsrUiImage>(descriptor.Entity) is not { Raster: not null } image) continue;
            image.Raster = null;
            _shell.Tree.MarkDirty(descriptor.Entity, XsrUiDirtyKinds.Paint);
        }
    }
    private void Wake(Task task, CancellationToken token = default) => _ = task.ContinueWith(_ =>
    {
        if (_disposed || token.IsCancellationRequested) return;
        try { _store.Publish(_store.Resolve(ResourcesPresentationState.Wake), Interlocked.Increment(ref _wake)); }
        catch (ObjectDisposedException) { }
    }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    private void Clear(XsrUiEntityId parent, List<XsrUiEntityId> actions)
    {
        foreach (var action in actions) _actions.Remove(action); actions.Clear();
        var removed = new HashSet<XsrUiEntityId>();
        foreach (var child in _shell.Tree.Children(parent)) _shell.Tree.Walk(child, entity => { removed.Add(entity); return true; });
        _resourceDynamic.Clear(parent); ForgetResourceViews(removed);
        _translations.RemoveAll(item => removed.Contains(item.Entity)); _icons.RemoveAll(item => removed.Contains(item.Entity)); _iconDescriptors.RemoveAll(item => removed.Contains(item.Entity));
    }
    private string ProjectTitle(string title) => ResourceCaptions.ProjectTitle(_functionPatches.Runtime, _functionPatches.ProjectTitle, title);
    internal XsrUiEntityId Find(string key) => _entities[key];
    public void Dispose()
    {
        if (_disposed) return;
        ClearModFeedback();
        _disposed = true; _packLookup.Cancel(); _packLookup.Dispose(); DisposeContinuousList(); RetireSidecarSource(); _moduleSourceStop.Dispose(); _planStop.Cancel(); _planStop.Dispose(); _contextStop.Cancel(); _contextStop.Dispose(); _downloadsStop.Cancel(); _downloadsStop.Dispose();
        _iconStop.Cancel(); _iconStop.Dispose(); _translationStop.Cancel(); _translationStop.Dispose(); ReleaseIcons(); _iconDescriptors.Clear(); _icons.Clear(); _translations.Clear();
        CloseFilterPanel(false);
        _stop.Cancel(); _stop.Dispose(); _intents.IntentEmitted -= OnIntent; _shell.Renderer.FramePreparing -= OnFrame;
    }
}

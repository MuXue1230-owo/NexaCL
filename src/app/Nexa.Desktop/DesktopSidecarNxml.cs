using System.Runtime.CompilerServices;
using Nexa.Desktop.Ui;
using Nexa.Sidecar.Protocol;
using Nexa.Xsr;
using Nexa.Xsr.Renderer;
using Nexa.Xsr.Renderer.Nxml;
using Nexa.Xsr.Runtime;
using Nexa.Xsr.State;

namespace Nexa.Desktop;

/// <summary>One composition edge for all current and future NXML pages, controls and components.</summary>
internal sealed partial class DesktopSidecarNxml
{
    private readonly ConditionalWeakTable<SidecarNxmlDocument, NxmlExtensionProgram> _programs = new();
    private readonly ConditionalWeakTable<SidecarNxmlDocument, DesktopSetupStep> _steps = new();
    private readonly System.Collections.Concurrent.ConcurrentQueue<(string Page, string Argument, long Expires)> _external = new();
    internal void EnqueueExternal(string uri)
    {
        if (DesktopActivation.TryExtension(uri, out var page, out var argument) && _external.Count < 16)
            _external.Enqueue((page, argument, Environment.TickCount64 + 30000));
    }
    internal XsrNxmlModuleRuntime Runtime { get; }
    internal XsrStateId State { get; }
    internal DesktopSidecarNxml(XsrStateStore store)
    {
        State = store.Resolve(SidecarUiPresentationState.Nxml);
        Runtime = new(store, State, (source, data) =>
        {
            NxmlPresentationCoordinator.ValidateTarget(source.Target);
            bool step = source.Operation == SidecarNxmlOperation.OnboardingPage && source.Files.ContainsKey(DesktopSetupStep.FileName);
            var program = step ? null : _programs.GetValue(source, item => new(item.EntryPoint, item.Files, styles: DesktopMarkup.SharedStyles));
            var document = program is null
                ? _steps.GetValue(source, static item => new(item)).Compile(data)
                : program.Compile(data);
            if (source.Target is "#NavigationPages" or "#NavigationFooterPages")
            {
                var item = document.Root.Root;
                if (source.Operation != SidecarNxmlOperation.Append || item.Role != XsrUiSemanticRole.NavigationItem
                    || item.Command?.Value != "ui.sidecar.page.open" || item.Argument is not { Length: > 1 } target
                    || target.Contains('?') || target.Contains('/') || item.Children.Count != 0)
                    throw new NxmlCompileException("Navigation groups accept one native root page link per entry.");
                NxmlPresentationCoordinator.ValidateTarget(target);
            }
            if (source.Operation is SidecarNxmlOperation.Page or SidecarNxmlOperation.OnboardingPage or SidecarNxmlOperation.Dialog
                && (document.Root.Root.Role != XsrUiSemanticRole.Page || document.Root.Root.Key != source.Target[1..]))
                throw new NxmlCompileException("Standalone pages require a Page root matching their target key.");
            NxmlUiLoader.ValidateBindings(document.Root, store);
            foreach (var fragment in document.Fragments) NxmlUiLoader.ValidateBindings(fragment.Content, store);
            if (source.Operation == SidecarNxmlOperation.Page && source.Target == DetailTarget)
                _productTemplates.Add(document, new(program!, data));
            return new(document, document.Commands);
        });
    }

    internal IDisposable Attach(XsrUiShell shell, DesktopUiIntentSink intents, XsrStateStore store,
        Action<string> warn, XsrUiEntityId onboardingFallback = default, Action<Uri>? openLink = null, Func<string, CancellationToken, Task<XsrResult>>? importTheme = null, Action? imported = null, Func<string, Task>? copyText = null, DesktopOnboardingHistory? onboarding = null, FirstRunController? firstRun = null, Func<bool>? windowActive = null)
        => new Session(this, shell, intents, store, warn, onboardingFallback, openLink, importTheme, imported, copyText, onboarding, firstRun, windowActive);

    private sealed partial class Session : IDisposable
    {
        private readonly DesktopSidecarNxml _owner;
        private readonly XsrUiShell _shell;
        private readonly IDisposable _route;
        private readonly XsrStateStore _store;
        private readonly Action<string> _warn;
        private readonly Action<Uri>? _openLink;
        private readonly Func<string, Task>? _copyText;
        private readonly DesktopOnboardingHistory? _onboardingHistory;
        private readonly FirstRunController? _firstRun;
        private DesktopOnboardingHistory? OnboardingHistory => _firstRun?.OnboardingHistory ?? _onboardingHistory;
        private readonly Func<string, CancellationToken, Task<XsrResult>>? _importTheme;
        private readonly Action? _imported;
        private bool _importing;
        private readonly Func<bool>? _windowActive;
        private readonly NxmlPresentationCoordinator _coordinator;
        private XsrNxmlModuleSnapshot? _snapshot;
        private IReadOnlyList<NxmlPresentationLayer> _layers = [];
        private readonly CancellationTokenSource _stop = new();
        private long _styledStructure = -1;

        internal Session(DesktopSidecarNxml owner, XsrUiShell shell, DesktopUiIntentSink intents,
            XsrStateStore store, Action<string> warn, XsrUiEntityId onboardingFallback, Action<Uri>? openLink, Func<string, CancellationToken, Task<XsrResult>>? importTheme, Action? imported, Func<string, Task>? copyText, DesktopOnboardingHistory? onboarding, FirstRunController? firstRun, Func<bool>? windowActive)
        {
            _windowActive = windowActive;
            _firstRun = firstRun; _onboardingHistory = onboarding; _copyText = copyText; _importTheme = importTheme; _imported = imported; _owner = owner; _shell = shell; _store = store; _warn = warn; _openLink = openLink;
            ControlLifetime = _stop.Token;
            lock (owner._controlGate)
            {
                if (owner._attached is not null) throw new InvalidOperationException("Presentation is already attached.");
                owner._attached = this;
            }
            _onboardingFallback = onboardingFallback;
            _coordinator = new(shell.Tree, store);
            _rasterContent = new(shell.Tree, store);
            shell.Renderer.InputObserved += RasterObserved;
            shell.Renderer.PresentationPreparing += Frame;
            shell.Renderer.PresentationPrepared += ObserveScroll;
            shell.StyleChanged += StyleChanged;
            _route = intents.Route(Intent);
        }
        private void Frame(object? sender, EventArgs args)
        {
            // Releasing a popped document must not erase the source scene:
            // reverse navigation reads the previous immutable presentation.
            if (_productSelection is { } selected && (!_pages.TryGetValue(selected.Destination, out var page) ||
                !_shell.Stage.Navigation.Contains(page.Root))) ForgetProduct();
            var read = _store.Read<XsrNxmlModuleSnapshot>(_owner.State);
            if (read.IsAvailable && read.HasValue && !ReferenceEquals(_snapshot, read.Value))
            {
                _snapshot = read.Value;
                _styledStructure = -1;
                UpdatePages(_snapshot!.Modules);
                UpdateDialogs(_snapshot.Modules);
                _layers = _snapshot.Modules.Where(module => module.Source.Operation <= SidecarNxmlOperation.Replace).Select(module => new NxmlPresentationLayer(module.Exposure,
                    module.Source.Target, (XsrUiMountOperation)((int)module.Source.Operation - 1),
                    (NxmlPreparedDocument)module.Presentation.Artifact)).ToArray();
            }
            try
            {
                _coordinator.Update(_layers);
                if (_styledStructure != _shell.Tree.StructureRevision)
                {
                    _navigationByPage.Clear();
                    foreach (var node in _shell.Tree.LiveEntities)
                        if (_shell.Tree.GetComponent<XsrUiSemantic>(node)?.Role == XsrUiSemanticRole.NavigationItem
                            && _coordinator.TryGetExposure(node, out var exposure)) PrepareNavigation(node, exposure);
                    if (_opened != default && _pages.TryGetValue(_opened, out var active) && _shell.Stage.Navigation.Contains(active.Root))
                        SelectNavigation(_opened);
                    _styledStructure = _shell.Tree.StructureRevision;
                }
            }
            catch (NxmlPresentationException error)
            { _owner.Runtime.RejectPresentation(error.Exposure); _warn("NXML presentation rejected: " + error.InnerException?.Message); }
            catch (Exception error) when (error is not OutOfMemoryException and not AccessViolationException)
            { _warn("NXML presentation could not be mounted: " + error.Message); }
            AdvanceOnboarding();
            OpenExternal();
            ExpirePluginOpen();
            ProcessPageControls();
            ObserveClosedDialogs();
            ProcessDialogControls();
            ProcessShortcutControls();
            ProcessRasterControls();
        }
        private void StyleChanged(object? sender, EventArgs args) => _styledStructure = -1;
        private bool Intent(DesktopUiIntent intent)
        {
            if (DialogCloseIntent(intent)) return true;
            if (GuideIntent(intent)) return true;
            if (!_coordinator.TryGetExposure(intent.Source, out var exposure) && !TryGetPageExposure(intent.Source, out exposure)
                && !TryGetDialogExposure(intent.Source, out exposure)) return false;
            if (!ModalInputAllowed(intent.Source) || IsPendingProductAction(exposure, intent.Source)) return true;
            var route = _owner.Runtime.ReadCommandRoute(exposure, intent.Command);
            if (route == XsrNxmlCommandRoute.Inactive) return true;
            if (PageIntent(exposure, intent)) return true;
            if (route == XsrNxmlCommandRoute.Host) return false;
            string value = _shell.Renderer.ReadIntentArgument(intent.Source);
            var dialogStop = DialogLifetime(intent.Source);
            var pageStop = dialogStop.CanBeCanceled ? dialogStop : _pages.TryGetValue(exposure, out var page) ? page.Stop.Token : _stop.Token;
            IReadOnlyDictionary<string, string>? fields = null;
            if (_owner.Runtime.UsesFormSubmission(exposure, intent.Command))
            {
                if (!CanSubmit(intent)) return true;
                try { fields = ReadForm(exposure); }
                catch (InvalidDataException) { _warn("NXML form could not be submitted."); return true; }
            }
            // Consume this draft at the synchronous submission boundary. A late response
            // must never clear the next message, including after a change of conversation.
            if (_shell.Tree.GetComponent<XsrUiArgumentSource>(intent.Source) is { ClearOnSubmit: true } composer)
            {
                if (string.IsNullOrWhiteSpace(value) || !CanSubmit(intent) || pageStop.IsCancellationRequested) return true;
                if (_shell.Tree.GetComponent<XsrUiTextInput>(composer.Entity)?.DraftScope is { } scope)
                {
                    // The single-line field cannot supply a newline. Bind this submission to
                    // the exact context shown when Enter was pressed, even during navigation.
                    if (scope.Length == 0) return true;
                    value = scope + "\n" + value;
                }
                _shell.Renderer.SetTextInputValue(composer.Entity, "");
                _shell.Renderer.Focus(composer.Entity, false);
            }
            var command = Dispatch(exposure, intent.Command, value, pageStop, fields);
            ObservePluginOpen(exposure, intent, command);
            return true;
        }
        private bool CanSubmit(DesktopUiIntent intent)
        {
            if (!ModalInputAllowed(intent.Source)) return false;
            if (_pages.Values.Any(page => page.Owns(intent.Source) && _shell.Stage.Navigation.Current != page.Root)) return false;
            if (!_shell.Tree.IsAlive(intent.Source)
                || _shell.Tree.GetComponent<XsrUiCommandBinding>(intent.Source)?.Command != intent.Command
                || _shell.Tree.GetComponent<XsrUiInput>(intent.Source) is not { Enabled: true, Clickable: true }) return false;
            for (var node = intent.Source; node.IsAssigned; node = _coordinator.GetPresentationParent(node))
                if (_shell.Tree.GetComponent<XsrUiElement>(node) is { IsVisible: false }) return false;
            return true;
        }
        private Dictionary<string, string> ReadForm(Guid exposure)
        {
            Dictionary<string, string> fields = new(StringComparer.Ordinal);
            foreach (var node in _shell.Tree.LiveEntities)
            {
                if (_shell.Tree.GetComponent<XsrUiTextInput>(node) is not { } input) continue;
                // Mounted content takes precedence over an enclosing standalone page.
                if (!_coordinator.TryGetExposure(node, out var owner) && !TryGetPageExposure(node, out owner) && !TryGetDialogExposure(node, out owner)) continue;
                if (owner != exposure) continue;
                string key = _shell.Tree.Name(node);
                if (string.IsNullOrWhiteSpace(key) || key.Length > SidecarUiForms.MaximumKeyLength || key.Any(char.IsControl)
                    || fields.Count >= SidecarUiForms.MaximumFields || !fields.TryAdd(key, input.ReadDraft()))
                    throw new InvalidDataException("Invalid form input set.");
            }
            return fields;
        }
        private async Task Dispatch(Guid exposure, Nexa.Xsr.XsrSemanticId command, string value, CancellationToken pageStop,
            IReadOnlyDictionary<string, string>? fields = null)
        {
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token, pageStop);
            try
            {
                if (fields is null) await _owner.Runtime.DispatchAsync(exposure, command, value, stop.Token).ConfigureAwait(false);
                else await _owner.Runtime.DispatchFormAsync(exposure, command, value, fields, stop.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { }
            catch (Exception error) when (error is not OutOfMemoryException and not AccessViolationException)
            { _warn("NXML action failed: " + error.Message); }
        }
        public void Dispose()
        {
            lock (_owner._controlGate)
                if (ReferenceEquals(_owner._attached, this)) _owner._attached = null;
            _shell.Renderer.PresentationPreparing -= Frame;
            _shell.Renderer.PresentationPrepared -= ObserveScroll;
            _route.Dispose();
            _shell.StyleChanged -= StyleChanged;
            _stop.Cancel(); _coordinator.Dispose(); _stop.Dispose();
            DisposeShortcuts();
            DisposeRasters();
            DisposePages();
            foreach (var exposure in _dialogs.Keys.ToArray()) RetireDialog(exposure);
        }
    }
}

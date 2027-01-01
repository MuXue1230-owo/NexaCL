using Nexa.Desktop.Ui;
using Nexa.Sidecar.Protocol;
using Nexa.Xsr;
using Nexa.Xsr.Renderer;
using Nexa.Xsr.Renderer.Nxml;
using Nexa.Xsr.Runtime;
using Nexa.Xsr.State;

namespace Nexa.Desktop;

internal sealed partial class DesktopSidecarNxml
{
    internal static bool TryHttpsLink(string value, out Uri? uri)
    {
        uri = null;
        return value.Length is > 0 and <= 2048 && !value.Any(char.IsControl)
            && Uri.TryCreate(value, UriKind.Absolute, out uri) && uri.Scheme == Uri.UriSchemeHttps
            && uri.UserInfo.Length == 0 && uri.Host.Length > 0;
    }
    internal static bool CanCopyText(string value) => value.Length is > 0 and <= 4096 && !value.Any(char.IsControl);

    internal static bool TryPageLink(string link, out string target, out string? argument)
    {
        target = link;
        argument = null;
        if (!link.Contains('?')) return true;
        if (!link.StartsWith('#') || link.Length > 268
            || !DesktopActivation.TryExtension("nexacl://extension/" + link[1..], out var page, out var item)
            || link != "#" + page + "?argument=" + item) return false;
        target = "#" + page;
        argument = item;
        return true;
    }

    private sealed partial class Session
    {
        private static readonly XsrSemanticId OpenLink = XsrSemanticId.Parse("ui.sidecar.link.open");
        private static readonly XsrSemanticId OpenPage = XsrSemanticId.Parse("ui.sidecar.page.open");
        private static readonly XsrSemanticId ContinueOnboarding = XsrSemanticId.Parse("ui.sidecar.onboarding.continue");
        private readonly Dictionary<Guid, PageInstance> _pages = [];
        private readonly Dictionary<Guid, XsrUiEntityId> _navigationByPage = [];
        private readonly HashSet<Guid> _completed = [];
        private readonly Stack<Guid> _previousSteps = new();
        private readonly Stack<Guid> _nextSteps = new();
        private static readonly XsrSemanticId BackOnboarding = XsrSemanticId.Parse("ui.sidecar.onboarding.back");
        private readonly XsrUiEntityId _onboardingFallback;
        private Guid _onboarding, _opened;
        private XsrUiEntityId _guideStart, _guideEnd;
        private bool _guideBegan, _guideHasPages;
        private XsrUiEntityId _returnPage;
        private XsrSemanticId _returnNavigation;

        private void UpdatePages(IReadOnlyList<XsrNxmlModuleView> modules)
        {
            HashSet<Guid> keep = [];
            foreach (var module in modules.Where(module => module.Source.Operation is SidecarNxmlOperation.Page or SidecarNxmlOperation.OnboardingPage))
            {
                string historyKey = DesktopOnboardingHistory.Identity(module.PackageName, module.Source.Target, module.Source.OnboardingRevision);
                if (_completed.Contains(module.Exposure)) continue;
                var document = (NxmlPreparedDocument)module.Presentation.Artifact;
                // A hidden destination must have no active controls, back stack or pending requests.
                // Retire it like a removed page. Restoring visibility creates a fresh instance.
                if (module.Source.Operation == SidecarNxmlOperation.Page && !document.Root.Root.IsVisible) continue;
                keep.Add(module.Exposure);
                try
                {
                    if (_pages.TryGetValue(module.Exposure, out var existing)) ReloadProduct(module.Exposure, existing, document);
                    else _pages.Add(module.Exposure, new(_shell.Tree, _store, module.Source.Operation, document, historyKey,
                        module.Source.Operation == SidecarNxmlOperation.OnboardingPage && module.Source.Files.ContainsKey(DesktopSetupStep.FileName)));
                }
                catch (Exception error) when (error is not OutOfMemoryException and not AccessViolationException)
                { _owner.Runtime.RejectPresentation(module.Exposure); _warn("NXML page rejected: " + error.Message); }
            }
            foreach (var key in _pages.Keys.Where(key => !keep.Contains(key)).ToArray()) RetirePage(key);
        }

        private void PrepareNavigation(XsrUiEntityId node, Guid exposure)
        {
            _shell.PrepareAuxiliaryNavigation(node);
            if (_shell.Tree.GetComponent<XsrUiCommandBinding>(node)?.Command != OpenPage) return;
            var parent = _coordinator.GetPresentationParent(node);
            while (parent.IsAssigned && parent != _shell.Navigation) parent = _coordinator.GetPresentationParent(parent);
            if (!parent.IsAssigned) return;
            string target = _shell.Renderer.ReadIntentArgument(node);
            if (_owner.Runtime.TryResolvePage(exposure, target, out var module)
                && _pages.TryGetValue(module!.Exposure, out var page) && !IsSubpage(page))
                _navigationByPage.TryAdd(module.Exposure, node);
        }

        private void SelectNavigation(Guid exposure)
        {
            if (_navigationByPage.TryGetValue(exposure, out var node) && _shell.Tree.IsAlive(node)
                && _shell.Tree.GetComponent<XsrUiSelection>(node)?.IsSelected != true)
                _shell.SelectAuxiliaryNavigation(node);
        }

        private bool OpenStandalonePage(Guid exposure, PageInstance page, string target, XsrUiEntityId source = default)
        {
            var navigation = _shell.Stage.Navigation;
            if (navigation.Current == page.Root) return true;
            if (IsSubpage(page))
            {
                if (navigation.Contains(page.Root)) return false;
                // A Host toolbar may enter a contribution from its own mounted link. The renderer
                // must still own that exact Settings toolbar. Remote open and deep links cannot opt in.
                if (source.IsAssigned && _shell.Tree.Name(navigation.Current) == "SettingsPage"
                    && _coordinator.TryGetExposure(source, out var owner)
                    && _owner.Runtime.TryResolvePage(owner, target, out var destination) && destination?.Exposure == exposure)
                {
                    var mount = _coordinator.GetPresentationParent(source);
                    if (!mount.IsAssigned || _shell.Tree.Name(mount) != "SettingsToolbar") return false;
                    var root = mount;
                    while (root.IsAssigned && root != navigation.Current) root = _shell.Tree.Parent(root);
                    if (!root.IsAssigned) return false;
                    navigation.Push(page.Root, source);
                    return true;
                }
                // Child pages elsewhere may only extend an active page from the same Sidecar session.
                var parent = _pages.FirstOrDefault(pair => pair.Value.Root == navigation.Current);
                if (parent.Value?.Operation != SidecarNxmlOperation.Page
                    || !_owner.Runtime.TryResolvePage(parent.Key, target, out var child) || child?.Exposure != exposure)
                    return false;
                var focus = source.IsAssigned ? source : _shell.Renderer.Focused;
                navigation.Push(page.Root, focus.IsAssigned && parent.Value.Owns(focus) ? focus : default);
                return true;
            }

            // A sidebar destination replaces the root. Never retain a child as the return target.
            while (navigation.Depth > 1) navigation.Pop();
            if (_opened == default || !_pages.TryGetValue(_opened, out var prior) || navigation.Current != prior.Root)
            {
                _returnPage = navigation.Current;
                _returnNavigation = _shell.SelectedNavigationId;
            }
            _opened = exposure;
            if (navigation.Current != page.Root) navigation.Replace(page.Root);
            SelectNavigation(exposure);
            return true;
        }

        private bool IsSubpage(PageInstance page) => _shell.Tree.GetComponent<XsrUiDismissBinding>(page.Root)?.Command.Value == "ui.page.back";

        private bool TryGetPageExposure(XsrUiEntityId source, out Guid exposure)
        {
            foreach (var page in _pages)
                if (_shell.Stage.Navigation.Current == page.Value.Root && page.Value.Owns(source))
                { exposure = page.Key; return true; }
            exposure = default; return false;
        }

        private bool PageIntent(Guid exposure, DesktopUiIntent intent)
        {
            if (intent.Command.Value == "ui.sidecar.theme.import")
            {
                string path = _shell.Renderer.ReadIntentArgument(intent.Source);
                if (!_importing && _importTheme is not null && path.Length is > 0 and <= 8192
                    && !path.Any(char.IsControl) && Path.IsPathFullyQualified(path) && !path.StartsWith("\\\\", StringComparison.Ordinal)
                    && _pages.TryGetValue(exposure, out var importPage))
                    _ = ImportTheme(path, importPage.Stop.Token);
                return true;
            }
            if (intent.Command.Value == "ui.sidecar.clipboard.copy")
            {
                string text = _shell.Renderer.ReadIntentArgument(intent.Source);
                if (CanCopyText(text) && _copyText is not null) _ = CopyText(text);
                return true;
            }
            if (intent.Command == OpenLink)
            {
                string value = _shell.Renderer.ReadIntentArgument(intent.Source);
                if (TryHttpsLink(value, out var uri) && _openLink is not null)
                {
                    try { _openLink(uri!); }
                    catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception)
                    { _warn("Unable to open Sidecar browser link."); }
                }
                return true;
            }
            if (intent.Command == OpenPage)
            {
                OpenLinkedPage(exposure, intent.Source);
                return true;
            }
            if (intent.Command == BackOnboarding)
            {
                if (_onboarding == exposure && _pages.TryGetValue(exposure, out var current) && current.NativeStep
                    && _shell.Stage.Navigation.Current == current.Root && _shell.Tree.Name(intent.Source) == "HostSetupBack")
                {
                    _nextSteps.Push(exposure);
                    _onboarding = default;
                    if (!ReopenPreviousStep())
                    {
                        if (_firstRun is not null)
                        {
                            _firstRun.ReturnFromExtensions();
                            _shell.Stage.Navigation.Replace(_onboardingFallback);
                        }
                        else if (_shell.Tree.IsAlive(_guideStart))
                        {
                            _guideBegan = false;
                            _shell.Stage.Navigation.Replace(_guideStart);
                        }
                        else
                        {
                            _nextSteps.Pop();
                            _onboarding = exposure;
                        }
                    }
                }
                return true;
            }
            if (intent.Command == ContinueOnboarding)
            {
                if (_onboarding == exposure && _pages.TryGetValue(exposure, out var page)
                    && _shell.Stage.Navigation.Current == page.Root)
                {
                    try { OnboardingHistory?.Complete(page.HistoryKey); }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                    { _warn("Unable to save onboarding completion."); return true; }
                    if (page.NativeStep) _previousSteps.Push(exposure);
                    _completed.Add(exposure); RetirePage(exposure); AdvanceOnboarding();
                }
                return true;
            }
            return false;
        }

        private async Task CopyText(string text)
        {
            try { await _copyText!(text).ConfigureAwait(false); }
            catch (Exception error) when (error is InvalidOperationException or IOException or System.Runtime.InteropServices.ExternalException)
            { _warn("Unable to copy extension text to the clipboard."); }
        }

        private async Task ImportTheme(string path, CancellationToken pageStop)
        {
            _importing = true;
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token, pageStop);
            try
            {
                var result = await _importTheme!(path, stop.Token).ConfigureAwait(false);
                if (!stop.IsCancellationRequested)
                {
                    if (result.IsSuccess) _imported?.Invoke();
                    else _warn(result.Error?.Message ?? "Theme import failed.");
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
            { if (!stop.IsCancellationRequested) _warn(error.Message); }
            finally { _importing = false; }
        }
        // Activation is opt-in on the destination. The URI never selects a command
        // and cannot invoke a Host capability or submit a form.
        private bool TryActivation(PageInstance page, string key, out XsrUiEntityId source, out XsrUiCommandBinding? command)
        {
            XsrUiEntityId node = default;
            int count = 0;
            _shell.Tree.Walk(page.Root, entity =>
            {
                if (_shell.Tree.Name(entity) == key) { node = entity; count++; }
                return true;
            });
            source = node;
            command = count == 1 ? _shell.Tree.GetComponent<XsrUiCommandBinding>(node) : null;
            return count == 0 || count == 1 && command is not null;
        }

        private bool IsPageCommand(Guid exposure, XsrUiCommandBinding binding) =>
            _owner.Runtime.ReadCommandRoute(exposure, binding.Command) == XsrNxmlCommandRoute.Sidecar
            && !_owner.Runtime.UsesFormSubmission(exposure, binding.Command);

        // A retained child can represent a different item on every activation.
        // Reset only its own controls. Returning through Pop never reaches this path.
        private void ResetDestination(PageInstance page)
        {
            var tree = _shell.Tree;
            tree.Walk(page.Root, node =>
            {
                if (_coordinator.TryGetExposure(node, out _)) return false;
                if (tree.GetComponent<XsrUiTextInput>(node) is not null)
                    _shell.Renderer.SetTextInputValue(node, string.Empty);
                if (tree.GetComponent<XsrUiScroll>(node) is { } scroll)
                {
                    scroll.OffsetX = scroll.OffsetY = 0;
                    tree.MarkDirty(node, XsrUiDirtyKinds.Layout);
                }
                return true;
            });
        }

        private bool OpenLinkedPage(Guid exposure, XsrUiEntityId source)
        {
            if (!TryPageLink(_shell.Renderer.ReadIntentArgument(source), out var target, out var argument)
                || !_owner.Runtime.TryResolvePage(exposure, target, out var module)
                || !_pages.TryGetValue(module!.Exposure, out var page)) return false;
            if (!TryActivation(page, "PageActivation", out var trigger, out var activation)
                || (argument is not null && (!IsSubpage(page) || activation is null))
                || (activation is not null && !IsPageCommand(module.Exposure, activation))) return false;
            if (!OpenStandalonePage(module.Exposure, page, target, source)) return false;
            if (argument is not null)
            {
                ResetDestination(page);
                SelectProduct(exposure, source, module, page, argument);
            }
            if (activation is not null)
            {
                string value = argument ?? _shell.Tree.GetComponent<XsrUiCommandArgument>(trigger)?.Value ?? "";
                _ = Dispatch(module.Exposure, activation.Command, value, page.Stop.Token);
            }
            return true;
        }

        private void OpenExternal()
        {
            if (!_owner._external.TryPeek(out var request)) return;
            if (Environment.TickCount64 >= request.Expires)
            {
                _owner._external.TryDequeue(out _); _warn("Extension page is not available. Install or enable its Sidecar first."); return;
            }
            var matches = _snapshot?.Modules.Where(module => module.Source.Operation == SidecarNxmlOperation.Page
                && module.Source.Target == "#" + request.Page).ToArray() ?? [];
            if (matches.Length == 0) return;
            _owner._external.TryDequeue(out _);
            if (matches.Length != 1) { _warn("Ambiguous extension page."); return; }
            var module = matches[0];
            if (!_pages.TryGetValue(module.Exposure, out var page))
            {
                // Consume, never replay, a link to a destination gated by the current session.
                // Only the signed-in account's own action can open the product after login.
                if (module.PackageName == MarketPackage && module.Source.Target == "#NexaMcMarketPage"
                    && _onboarding == default && _firstRun is not { Completed: false }
                    && _owner.Runtime.TryResolvePage(module.Exposure, "#NexaMcAccountPage", out var account)
                    && _pages.TryGetValue(account!.Exposure, out var signIn) && !IsSubpage(signIn))
                    OpenStandalonePage(account.Exposure, signIn, account.Source.Target);
                else _warn("Extension page is unavailable in this session.");
                return;
            }
            if (IsSubpage(page) || !TryActivation(page, "ExternalActivation", out var trigger, out var binding) || binding is null)
            { _warn("Extension page does not accept external activation."); return; }

            if (binding.Command == OpenPage)
            {
                // A root may delegate once to its own child. Resolve both opt-ins
                // before changing navigation, without reading fields or browser arguments as targets.
                var target = _shell.Tree.GetComponent<XsrUiCommandArgument>(trigger)?.Value;
                if (string.IsNullOrEmpty(target) || !target.StartsWith('#') || target.Contains('?')
                    || !_owner.Runtime.TryResolvePage(module.Exposure, target, out var child)
                    || !_pages.TryGetValue(child!.Exposure, out var destination) || !IsSubpage(destination)
                    || !TryActivation(destination, "ExternalActivation", out _, out var childBinding)
                    || childBinding is null || !IsPageCommand(child.Exposure, childBinding))
                { _warn("Extension child page does not accept external activation."); return; }
                if (!OpenStandalonePage(module.Exposure, page, module.Source.Target)
                    || !OpenStandalonePage(child.Exposure, destination, target)) return;
                ResetDestination(destination);
                SelectProduct(module.Exposure, default, child, destination, request.Argument);
                _ = Dispatch(child.Exposure, childBinding.Command, request.Argument, destination.Stop.Token);
                return;
            }

            if (!IsPageCommand(module.Exposure, binding))
            { _warn("Extension page does not accept external activation."); return; }
            if (!OpenStandalonePage(module.Exposure, page, module.Source.Target)) return;
            _ = Dispatch(module.Exposure, binding.Command, request.Argument, page.Stop.Token);
        }

        private bool GuideIntent(DesktopUiIntent intent)
        {
            bool begin = intent.Command.Value == "ui.onboarding.begin" && _shell.Stage.Navigation.Current == _guideStart;
            bool finish = intent.Command.Value == "ui.onboarding.finish" && _shell.Stage.Navigation.Current == _guideEnd;
            if ((!begin && !finish) || !_shell.Tree.IsAlive(intent.Source)
                || _shell.Tree.GetComponent<XsrUiCommandBinding>(intent.Source)?.Command != intent.Command) return false;
            bool owns = false;
            _shell.Tree.Walk(begin ? _guideStart : _guideEnd, node => { if (node == intent.Source) owns = true; return true; });
            if (!owns) return false;
            try
            {
                if (begin)
                {
                    OnboardingHistory?.BeginBatch();
                    _guideBegan = _guideHasPages = true;
                    AdvanceOnboarding();
                }
                else
                {
                    OnboardingHistory?.FinishBatch();
                    _guideBegan = _guideHasPages = false;
                    _previousSteps.Clear();
                    _nextSteps.Clear();
                    _shell.Stage.Navigation.Replace(_onboardingFallback);
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            { _warn("Unable to save onboarding progress."); }
            return true;
        }

        // Only steps completed in this visit can be reopened. Keep no controls or requests
        // alive for a completed page. Rebuild from the current registration on Back.
        private bool ReopenPreviousStep()
        {
            while (_snapshot is not null && _previousSteps.TryPop(out var previous))
            {
                if (!_completed.Remove(previous)) continue;
                UpdatePages(_snapshot.Modules);
                if (!_pages.TryGetValue(previous, out var page)) continue;
                _onboarding = previous;
                _shell.Stage.Navigation.Replace(page.Root);
                return true;
            }
            return false;
        }

        private void AdvanceOnboarding()
        {
            if (!_shell.Tree.IsAlive(_onboardingFallback) || _onboarding != default) return;
            if (_firstRun is not null && (!_firstRun.ExtensionsRequested || !_firstRun.ExtensionsReady)) return;
            if (_firstRun?.TakePreviousExtensionRequest() == true && ReopenPreviousStep()) return;
            if (_firstRun is not null || _guideBegan || OnboardingHistory is null)
            {
                while (_nextSteps.TryPop(out var forward))
                {
                    if (!_pages.TryGetValue(forward, out var next)) continue;
                    _onboarding = forward;
                    _shell.Stage.Navigation.Replace(next.Root);
                    return;
                }
            }
            var pending = _pages.FirstOrDefault(page => page.Value.Operation == SidecarNxmlOperation.OnboardingPage
                && !_completed.Contains(page.Key) && OnboardingHistory?.IsComplete(page.Value.HistoryKey) != true);
            if (_firstRun is not null)
            {
                if (pending.Value is not null)
                { _onboarding = pending.Key; _shell.Stage.Navigation.Replace(pending.Value.Root); }
                else
                {
                    _firstRun.CompleteExtensions(_previousSteps.Count > 0);
                    if (_shell.Stage.Navigation.Current != _onboardingFallback) _shell.Stage.Navigation.Replace(_onboardingFallback);
                }
                return;
            }
            if (OnboardingHistory is not null && !_guideBegan && (pending.Value is not null || OnboardingHistory.HasPendingBatch))
            {
                if (!_shell.Tree.IsAlive(_guideStart)) _guideStart = NxmlUiLoader.LoadDetached(DesktopMarkup.Load("SidecarOnboardingStart.nxml"), _shell.Tree, _store);
                if (_shell.Stage.Navigation.Current != _guideStart) _shell.Stage.Navigation.Replace(_guideStart);
                return;
            }
            if (pending.Value is not null)
            {
                _guideHasPages = true; _onboarding = pending.Key;
                _shell.Stage.Navigation.Replace(pending.Value.Root);
                return;
            }
            if (OnboardingHistory is not null && _guideBegan && _guideHasPages)
            {
                if (!_shell.Tree.IsAlive(_guideEnd)) _guideEnd = NxmlUiLoader.LoadDetached(DesktopMarkup.Load("SidecarOnboardingEnd.nxml"), _shell.Tree, _store);
                if (_shell.Stage.Navigation.Current != _guideEnd) _shell.Stage.Navigation.Replace(_guideEnd);
            }
        }

        private void RetirePage(Guid exposure)
        {
            if (!_pages.Remove(exposure, out var page)) return;
            if (_productSelection?.Destination == exposure || _productSelection?.Owner == exposure) ForgetProduct();
            page.Stop.Cancel();
            // A retiring parent must not leave a destroyed page in the back stack.
            var navigation = _shell.Stage.Navigation;
            while (navigation.Depth > 1 && navigation.Contains(page.Root)) navigation.Pop();
            if (navigation.Current == page.Root)
            {
                var fallback = exposure == _onboarding ? _onboardingFallback : _returnPage;
                if (_shell.Tree.IsAlive(fallback)) _shell.Stage.Navigation.Replace(fallback);
                if (exposure == _opened) _shell.Select(_returnNavigation);
            }
            if (exposure == _opened) _opened = default;
            if (exposure == _onboarding) _onboarding = default;
            page.Dispose();
            page.Stop.Dispose();
        }

        private void DisposePages()
        {
            foreach (var key in _pages.Keys.ToArray()) RetirePage(key);
            if (_shell.Tree.IsAlive(_guideStart)) _shell.Tree.Destroy(_guideStart);
            if (_shell.Tree.IsAlive(_guideEnd)) _shell.Tree.Destroy(_guideEnd);
        }
    }

    private sealed class PageInstance : NxmlDocumentInstance
    {
        internal PageInstance(XsrUiTree tree, XsrStateStore store, SidecarNxmlOperation operation, NxmlPreparedDocument document, string historyKey, bool nativeStep)
            : base(tree, store, document)
        {
            HistoryKey = historyKey; Operation = operation; NativeStep = nativeStep;
            List<XsrUiEntityId> observers = [];
            tree.Walk(Root, node => { if (tree.GetComponent<NxmlScrollObservation>(node) is not null) observers.Add(node); return true; });
            ScrollObservers = observers.ToArray();
            // Host navigation owns entry direction. A module refresh is not a navigation.
        }
        internal bool NativeStep { get; }
        internal string HistoryKey { get; }
        internal SidecarNxmlOperation Operation { get; }
        internal IReadOnlyList<XsrUiEntityId> ScrollObservers { get; }
        internal CancellationTokenSource Stop { get; } = new();
    }
}

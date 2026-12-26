using System.Collections;
using Nexa.Services.Minecraft.Install;
using Nexa.Xsr;

namespace Nexa.Desktop.Ui;

internal sealed partial class LaunchPageController
{
    private Task _draftChanges = Task.CompletedTask;
    private MinecraftInstallDraftSnapshot? _projectedInstallDraft;
    private MinecraftInstallDraftSnapshot InstallDraft => _store.TryResolve(MinecraftInstallDraftContract.StateKey, out var id)
        && _store.ReadAppliedValue(id) is MinecraftInstallDraftSnapshot snapshot ? snapshot : MinecraftInstallDraftSnapshot.Empty;
    private void ChangeDraft(InstallDraftChange change)
    {
        if (_installCatalogCommands?.TryResolve(MinecraftInstallDraftContract.Change, out var route) == true)
            QueueDraftUpdate(() => _installCatalogCommands.Dispatch(route, change, cancellationToken: _lifetimeCancellation.Token).Completion);
    }
    private Task QueueDraftUpdate(Func<Task<XsrResult>> send)
    {
        lock (_refreshGate)
        {
            _draftChanges = SendAfterAsync(_draftChanges); WakeAfterInstallationQuery(_draftChanges); return _draftChanges;
        }
        async Task SendAfterAsync(Task previous)
        {
            try { await previous.ConfigureAwait(false); }
            catch (Exception error) when (error is not OutOfMemoryException and not AccessViolationException)
            { _ = previous.Exception; }
            CancellationToken lifetime = _lifetimeCancellation.Token;
            lifetime.ThrowIfCancellationRequested();
            var result = await send().ConfigureAwait(false);
            // XSR transports cancellation as a result, but shutdown drains cancelled tasks.
            if (result.Error?.Kind == XsrErrorKind.Cancelled) lifetime.ThrowIfCancellationRequested();
            if (!result.IsSuccess) throw new InvalidOperationException(result.Error?.Message ?? "Installation draft update failed.");
        }
    }
    private Task ReplaceDraft(InstallDraftReplace change)
    {
        if (_installCatalogCommands?.TryResolve(MinecraftInstallDraftContract.Replace, out var route) == true)
            return QueueDraftUpdate(() => _installCatalogCommands.Dispatch(route, change, cancellationToken: _lifetimeCancellation.Token).Completion);
        return Task.CompletedTask;
    }
    private bool _installGameChosen { get => InstallDraft.Chosen; set => ChangeDraft(new(InstallDraftChangeKind.SetChosen, Chosen: value)); }
    private string _selectedInstallVersion { get => InstallDraft.GameVersion; set => ChangeDraft(new(InstallDraftChangeKind.SetVersion, value)); }
    private string _selectedInstallLoader { get => InstallDraft.PrimaryLoader?.ToString() ?? LaunchInstallText.Raw("loader.vanilla"); set => ChangeDraft(new(InstallDraftChangeKind.SetLoader, Loader: ParseInstallLoader(value))); }
    private DraftBuildView _selectedInstallBuilds => new(this);
    private void ProjectConfirmedInstallDraft()
    {
        if (_shell.Stage.Navigation.Current != _javaInstallPage) return;
        var draft = InstallDraft;
        if (!ReferenceEquals(draft, _projectedInstallDraft))
        {
            _projectedInstallDraft = draft;
            // The version row owns both selection and cancellation. Its catalog revision
            // may be unchanged when the asynchronous draft confirmation arrives.
            _catalogRevision = -1;
        }
        UpdateJavaInstallSubpageVisibility();
    }

    private sealed class DraftBuildView(LaunchPageController owner) : IReadOnlyDictionary<InstallLoader, string>
    {
        private IReadOnlyDictionary<InstallLoader, string> ValuesNow => owner.InstallDraft.Builds;
        public string this[InstallLoader loader] { get => ValuesNow[loader]; set => owner.ChangeDraft(new(InstallDraftChangeKind.SetBuild, value, loader)); }
        public int Count => ValuesNow.Count;
        public IEnumerable<InstallLoader> Keys => ValuesNow.Keys;
        public IEnumerable<string> Values => ValuesNow.Values;
        public bool ContainsKey(InstallLoader loader) => ValuesNow.ContainsKey(loader);
        public bool TryGetValue(InstallLoader loader, out string value) => ValuesNow.TryGetValue(loader, out value!);
        public void Clear() => owner.ChangeDraft(new(InstallDraftChangeKind.ClearBuilds));
        public IEnumerator<KeyValuePair<InstallLoader, string>> GetEnumerator() => ValuesNow.GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}

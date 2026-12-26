using Nexa.Services.Accounts;

namespace Nexa.Desktop.Ui;

internal sealed partial class WardrobePageController
{
    private bool _localCape;
    private string _previewPath = "";
    private bool Offline => _snapshot?.Identity.Kind == LaunchProfileKind.Offline;
    private AccountWardrobeTextureKind LocalKind => _localCape ? AccountWardrobeTextureKind.Cape : AccountWardrobeTextureKind.Skin;

    private string DraftPath() => _shell.Tree.GetComponent<Nexa.Xsr.Renderer.XsrUiTextInput>(_nodes["WardrobeSkinPath"])!.ReadDraft();

    private bool HandleLocal(string command, AccountWardrobeSnapshot snapshot)
    {
        if (Offline && command is "ui.wardrobe.skin.clear" or "ui.wardrobe.cape.clear")
        {
            var kind = command == "ui.wardrobe.skin.clear" ? AccountWardrobeTextureKind.Skin : AccountWardrobeTextureKind.Cape;
            Write(AccountWardrobeContract.SetOffline, new AccountWardrobeSetOfflineCommand(snapshot.Identity, kind, [], false));
            return true;
        }
        if (command is "ui.wardrobe.browse" or "ui.wardrobe.browse.cape")
        {
            if (!Offline && !snapshot.CanUploadSkin)
            {
                if (SafeManageUri(snapshot.ManageUri) is { } site && _openUrl is not null)
                {
                    try { _openUrl(site); }
                    catch (Exception error) when (error is IOException or InvalidOperationException or ArgumentException)
                    { _status = Raw("copy.d6f1c4f4be1a"); }
                }
                else _status = snapshot.UnavailableReason ?? Raw("copy.67ee74e4b591");
                return true;
            }
            if (!_localOpen)
            {
                _localCape = Offline && command == "ui.wardrobe.browse.cape";
                _slim = Offline && !_localCape && snapshot.Current?.IsSlim == true;
                _status = Raw("ready");
                _localOpen = true;
            }
            if (_pickFile is not null)
            {
                try { _picking = _pickFile(_stop.Token); Wake(_picking); }
                catch (Exception error) when (error is IOException or InvalidOperationException or ArgumentException)
                { _status = Raw("copy.9547fec915a5"); }
            }
            return true;
        }
        if (!_localOpen || !Offline && !snapshot.CanUploadSkin) return false;
        if (!_localCape && command is "ui.wardrobe.classic" or "ui.wardrobe.slim")
        {
            _slim = command.EndsWith("slim", StringComparison.Ordinal);
            if (!string.IsNullOrWhiteSpace(DraftPath())) BeginPreview();
        }
        else if (command == "ui.wardrobe.preview") BeginPreview();
        else if (command == "ui.wardrobe.upload" && _preview is { } preview && _previewPath == DraftPath())
        {
            if (Offline)
                Write(AccountWardrobeContract.SetOffline, new AccountWardrobeSetOfflineCommand(snapshot.Identity,
                    LocalKind, preview.Image.Bytes.ToArray(), !_localCape && preview.IsSlim));
            else
                Write(AccountWardrobeContract.UploadSkin, new AccountWardrobeUploadSkinCommand(snapshot.Identity,
                    preview.Image.Bytes.ToArray(), preview.FileName, preview.IsSlim));
        }
        return true;
    }

    private void PresentLocalControls(LaunchProfileKind kind)
    {
        bool offline = kind == LaunchProfileKind.Offline;
        bool editable = !Busy && (_snapshot?.CanUploadSkin == true || Offline);
        bool canManage = SafeManageUri(_snapshot?.ManageUri) is not null && _openUrl is not null;
        bool clearSkin = Offline && _snapshot?.Current?.Skin is not null;
        bool clearCape = _snapshot?.CanChooseCape == true || Offline && _snapshot?.Current?.Cape is not null;
        Text("WardrobeSkinTitle", Raw(kind == LaunchProfileKind.LittleSkin ? "closet-title" : "skin-title"));
        Visible("WardrobeSkinSubtitle", kind is LaunchProfileKind.Microsoft or LaunchProfileKind.NCloud);
        Visible("WardrobeCapeSubtitle", kind == LaunchProfileKind.ThirdParty);
        Visible("WardrobeSkinPager", HasOverflow(_skinCards.Count));
        Visible("WardrobeCapePages", HasOverflow(_capeCards.Count));
        Visible("WardrobeLocalLayer", _localOpen);
        foreach (string name in new[] { "WardrobeSkinPath", "WardrobeClassic", "WardrobeSlim", "WardrobePreview" }) Enable(name, editable);
        Enable("WardrobeBrowse", !Busy && _snapshot is not null && (Offline || editable && _pickFile is not null || canManage));
        Visible("WardrobeBrowseCape", offline); Enable("WardrobeBrowseCape", !Busy && Offline);
        Enable("WardrobeChooseFile", editable && _pickFile is not null);
        Enable("WardrobeUpload", editable && _preview is not null);
        Visible("WardrobeLibrary", !offline);
        Enable("WardrobeLibrary", !offline && !Busy && _snapshot is not null && _openLibrary is not null);
        Visible("WardrobeManage", canManage); Enable("WardrobeManage", !Busy && canManage);
        Visible("WardrobeSkinClear", clearSkin); Enable("WardrobeSkinClear", clearSkin && !Busy);
        Visible("WardrobeCapeClear", clearCape); Enable("WardrobeCapeClear", clearCape && !Busy);
        Text("WardrobeLocalTitle", Raw(_localCape ? "local-cape" : "local-skin"));
        Text("WardrobeLocalFormat", Raw(!offline ? "skin-format" : _localCape ? "offline-format-cape" : "offline-format-skin"));
        Text("WardrobeUpload", Raw(offline ? "offline-save" : "skin-upload"));
        _presentation["WardrobeUpload_icon"] = offline ? "lucide/check" : "nexa/upload";
        _presentation["WardrobeShowModel"] = Flag(!_localCape);
        Visible("WardrobePreviews", _preview is not null);
        Visible("WardrobeLocalStatus", _status != Raw("ready") && !string.IsNullOrWhiteSpace(_status));
    }

    private bool HasOverflow(int count) => count > 1 && count * (_cardWidth + TrackSpacing) - TrackSpacing > _trackWidth + .5;

    private void AddOfflineCards()
    {
        if (_snapshot?.Current is not { } current) return;
        if (current.Skin is not null)
            AddCard(new("offline", Raw("offline-skin"), Raw("copy.5ddff4afab27"), current with { Cape = null }, false)
            { IsActive = true }, _nodes["WardrobeSkins"], _skinCards);
        if (current.Cape is not null)
            AddCard(new("offline", Raw("offline-cape"), Raw("copy.5ddff4afab27"), current with { Skin = null }, false)
            { Kind = AccountWardrobeTextureKind.Cape, IsActive = true }, _nodes["WardrobeCapes"], _capeCards);
    }
}

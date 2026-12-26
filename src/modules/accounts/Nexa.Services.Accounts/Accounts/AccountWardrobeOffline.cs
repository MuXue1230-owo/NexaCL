using Nexa.Core.Media;
using Nexa.Xsr;

namespace Nexa.Services.Accounts;

public sealed partial class AccountWardrobeService
{
    public async ValueTask<XsrResult<AccountWardrobeSkinPreview>> PreviewOfflineAsync(AccountWardrobeOfflineQuery query,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var capture = RequireOffline(query.Identity, query.Kind, query.IsSlim);
            using var operation = new Operation(accounts, capture, cancellationToken);
            var image = await ReadOfflinePngAsync(query.Path, query.Kind, query.IsSlim, operation.Token).ConfigureAwait(false);
            operation.Admit();
            return XsrResult.Success(new AccountWardrobeSkinPreview(image, query.IsSlim, Path.GetFileName(query.Path)));
        }
        catch (Exception error) when (Recoverable(error)) { return Reject<AccountWardrobeSkinPreview>(error); }
    }

    public XsrResult SetOffline(AccountWardrobeSetOfflineCommand command, CancellationToken cancellationToken = default)
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var capture = RequireOffline(command.Identity, command.Kind, command.IsSlim);
            // A preview is not authorization to read this path again. Validate a frozen copy
            // of the displayed bytes, then commit exactly one slot under the selection stamp.
            byte[] bytes = command.PngBytes.Length == 0 ? []
                : WardrobeSkinValidator.ValidateTexture(command.PngBytes, command.Kind, command.IsSlim).Bytes.ToArray();
            var updated = command.Kind == AccountWardrobeTextureKind.Cape
                ? capture.Profile with { OfflineCapePng = bytes }
                : capture.Profile with { OfflineSkinPng = bytes, OfflineSlim = bytes.Length > 0 && command.IsSlim, SkinAddress = null };
            var saved = accounts.CommitWardrobeProfile(command.Identity, updated, cancellationToken);
            if (!saved.IsSuccess) return XsrResult.Failure(saved.Error!);
            if (command.Kind == AccountWardrobeTextureKind.Skin) skins.RefreshOffline(saved.Value);
            return XsrResult.Success();
        }
        catch (Exception error) when (Recoverable(error)) { return Reject(error); }
    }

    private AccountWardrobeCapture RequireOffline(AccountWardrobeIdentity identity, AccountWardrobeTextureKind kind, bool slim)
    {
        var capture = Require(identity);
        if (capture.Profile.Kind != LaunchProfileKind.Offline || !Enum.IsDefined(kind)
            || kind == AccountWardrobeTextureKind.Cape && slim)
            throw new InvalidDataException("仅离线档案可以使用本地皮肤和披风。");
        return capture;
    }

    internal static async Task<PngImage> ReadOfflinePngAsync(string path, AccountWardrobeTextureKind kind, bool slim,
        CancellationToken token)
    {
        const string invalid = "请选择不超过 1 MiB 的本地 PNG 文件。";
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path)
            || !path.EndsWith(".png", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException(invalid);
        string full = Path.GetFullPath(path);
        if (OperatingSystem.IsWindows() && (full.StartsWith(@"\\", StringComparison.Ordinal)
            || full.AsSpan(2).Contains(':') || new DriveInfo(Path.GetPathRoot(full)!).DriveType == DriveType.Network))
            throw new InvalidDataException(invalid);
        try
        {
            var info = new FileInfo(full);
            if (!info.Exists || (info.Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0
                || info.Length is <= 0 or > 1_048_576) throw new InvalidDataException(invalid);
            using var file = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.Read,
                4096, FileOptions.Asynchronous | FileOptions.SequentialScan);
            long length = file.Length;
            if (length is <= 0 or > 1_048_576) throw new InvalidDataException(invalid);
            byte[] bytes = new byte[(int)length];
            await file.ReadExactlyAsync(bytes, token).ConfigureAwait(false);
            if (file.ReadByte() != -1) throw new InvalidDataException(invalid);
            return WardrobeSkinValidator.ValidateTexture(bytes, kind, slim);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        { throw new InvalidDataException(invalid, error); }
    }
}

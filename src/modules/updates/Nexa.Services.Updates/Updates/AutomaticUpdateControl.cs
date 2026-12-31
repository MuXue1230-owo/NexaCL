using Nexa.Platform.Updates;

namespace Nexa.Services.Updates;

/// <summary>Unprivileged async projection and OS-authorized requests. Owns no mutation paths.</summary>
public sealed class AutomaticUpdateControl(IUpdateHost host) : IAutomaticUpdateControl
{
    public string? RunningVersion { get; init; }

    public Task<AutomaticUpdateStatus> ReadAsync(CancellationToken token) => Task.Run(() =>
    {
        token.ThrowIfCancellationRequested();
        if (!host.IsSystemInstallation) return new AutomaticUpdateStatus(null, null, "manual", false, false);
        using IUpdateDirectory root = ProtectedUpdateDirectory.Open(host.InstallationPath);
        using FileStream helper = root.OpenRead("Nexa.Update.Helper" + (OperatingSystem.IsWindows() ? ".exe" : ""));
        return ReadStatus(root, RunningVersion);
    }, token);

    internal static AutomaticUpdateStatus ReadStatus(IUpdateDirectory root, string? runningVersion)
    {
        string[]? status = ReadOptional(root, AutomaticUpdateTransaction.StatusName);
        string[]? active = ReadOptional(root, AutomaticUpdateTransaction.ActivationName);
        // A full installer can advance the bootstrap without touching the old slot history.
        bool currentSlot = false, canRollback = false;
        if (active is { Length: 4 } && PortableUpdateInstallation.IsSlot(active[1])
            && UpdateVersion.TryParse(active[0], out var selected) && selected.ToString() == active[0]
            && (runningVersion is null || UpdateVersion.TryParse(runningVersion, out var running) && selected >= running))
        {
            currentSlot = true;
            canRollback = UpdateVersion.TryParse(active[2], out var previous) && previous < selected
                && (active[3].Length == 0 || PortableUpdateInstallation.IsSlot(active[3]));
        }
        if (status is not { Length: 3 }) return new(null, null, "idle", true, canRollback);
        // A process exit after rollback activation but before status publication must not
        // advertise the superseded update. Activation is the authoritative selected version.
        if (status[2] == "complete")
        {
            if (active is not { Length: 4 }) return new(null, null, "idle", true, false);
            if (active[0] != status[0]) return new(active[0], null, "rolledback", true, canRollback);
            if (!currentSlot) return new(null, null, "idle", true, false);
        }
        return new(status[0], status[1], status[2], true, canRollback);
    }

    public async Task<AutomaticUpdateStatus> InstallAsync(string version, string channel, CancellationToken token)
    {
        int result = await host.RunHelperAsync(version, channel, token).ConfigureAwait(false);
        if (result != 0) throw new IOException("自动更新未完成。可继续更新，或下载安装包。");
        AutomaticUpdateStatus status = await ReadAsync(token).ConfigureAwait(false);
        if (status.Version != version || status.Phase != "complete") throw new IOException("更新尚未提交完整版本。");
        return status;
    }
    public async Task<AutomaticUpdateStatus> RollbackAsync(CancellationToken token)
    {
        if (await host.RunHelperAsync("2.0.0", "rollback", token).ConfigureAwait(false) != 0) throw new IOException("回滚未完成。");
        return await ReadAsync(token).ConfigureAwait(false);
    }
    public void Restart() => host.RestartLauncher();
    private static string[]? ReadOptional(IUpdateDirectory root, string name)
    {
        try { using FileStream file = root.OpenRead(name); return UpdateTransactionJournal.Read(file); }
        catch (IOException error) when (error is FileNotFoundException || error.InnerException is System.ComponentModel.Win32Exception { NativeErrorCode: 2 or 3 }) { return null; }
    }
}

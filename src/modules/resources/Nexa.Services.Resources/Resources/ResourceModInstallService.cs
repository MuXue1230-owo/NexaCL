using Nexa.Services.Minecraft.Install;
using Nexa.Services.Tasks;
namespace Nexa.Services.Resources;

[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001", Justification = "Mutex remains alive for outstanding operations and has no wait handle.")]
public sealed class ResourceModInstallService(IResourceCatalogSource catalog, ResourceInstanceService instances,
    ResourceDownloadService downloads, MinecraftLocalJarService jars, TaskCenterService tasks)
{
    private readonly SemaphoreSlim _gate = new(1);
    public Func<bool>? AutoInstallDependencies { get; init; }
    public async Task InstallAsync(ResourceModInstallCommand command, CancellationToken token)
        => await InstallOwnedAsync(command, token).ConfigureAwait(false);

    private async Task InstallOwnedAsync(ResourceModInstallCommand command, CancellationToken token, ITaskCenterTask? retryTask = null)
    {
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try { await InstallCoreAsync(command, retryTask, token).ConfigureAwait(false); }
        finally { _gate.Release(); }
    }
    private async Task<IReadOnlyList<LocalJarArtifact>> StageAsync(string staging, IReadOnlyList<ResourceVersion> plan,
        ResourceModInstallCommand command, ITaskCenterTask task, CancellationToken token)
    {
        // Only isolated staging work overlaps. Validate the entire set before the
        // first import, and preserve the planner's dependency order for writes.
        var files = new LocalJarArtifact[plan.Count];
        var progress = new double[plan.Count];
        var speeds = new long[plan.Count];
        var sync = new Lock();
        int completed = 0;
        double total = 0;
        long rate = 0;
        var options = new ParallelOptions { MaxDegreeOfParallelism = 3, CancellationToken = token };
        await Parallel.ForEachAsync(Enumerable.Range(0, plan.Count), options, async (index, ct) =>
        {
            var version = plan[index];
            string directory = Path.Combine(staging, index.ToString(System.Globalization.CultureInfo.InvariantCulture));
            Directory.CreateDirectory(directory);
            Report(version.Name, 0, 0);
            await downloads.DownloadInTransactionAsync(new(version.Provider, version.ProjectId, version.Id, directory, command.Instance.MirrorFirst)
                { ExpectedFile = command.ExpectedPlanFingerprint is null ? null : version.File },
                (_, detail, fraction, _, _, speed) => Report(detail, fraction, speed), ct).ConfigureAwait(false);
            files[index] = await MinecraftLocalJarService.InspectAsync(Path.Combine(directory, version.File!.Name), ct).ConfigureAwait(false);
            Report(version.Name, 1, 0, verified: true);

            void Report(string detail, double fraction, long speed, bool verified = false)
            {
                lock (sync)
                {
                    double next = Math.Clamp(fraction, progress[index], 1);
                    total += next - progress[index];
                    progress[index] = next;
                    rate += speed - speeds[index];
                    speeds[index] = speed;
                    if (verified) completed++;
                    task.Report("下载", detail, Math.Min(1, total / plan.Count), completed, plan.Count, rate);
                }
            }
        }).ConfigureAwait(false);
        return files;
    }

    private async Task InstallCoreAsync(ResourceModInstallCommand command, ITaskCenterTask? retryTask, CancellationToken token)
    {
        string? staging = null;
        int imported = 0;
        string? dependencyNotice = null;
        using var task = retryTask ?? tasks.Begin(new("resource-install." + Guid.NewGuid().ToString("N"), "安装模组与依赖", ["解析依赖", "下载", "安装"]),
            (retry, cancellation) => InstallOwnedAsync(command, cancellation, retry));
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, task.CancellationToken);
        token = linked.Token;
        try
        {
            var local = await instances.ReadForInstallAsync(command.Instance, token).ConfigureAwait(false);
            var plan = (await new ResourceDependencyPlanner(catalog) { AutoInstallDependencies = AutoInstallDependencies?.Invoke() ?? true }
                .PreviewLocalAsync(command, local, token, resolveNames: false).ConfigureAwait(false)).Versions;
            if (command.ExpectedPlanFingerprint is { } expected && expected != ResourceInstallPlanIdentity.Fingerprint(plan))
                throw new IOException("The reviewed dependency plan changed; prepare installation again.");
            if (plan.Count == 0) { task.Complete("模组及必需依赖已安装。"); return; }
            staging = Path.Combine(Path.GetFullPath(command.Instance.Root), ".nexa-resource-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(staging);
            var artifacts = await StageAsync(staging, plan, command, task, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            string validation = Path.Combine(staging, "validation");
            Directory.CreateDirectory(Path.Combine(validation, "mods"));
            try
            {
                for (int i = 0; i < artifacts.Count; i++) File.Copy(artifacts[i].Path, Path.Combine(validation, "mods", i.ToString(System.Globalization.CultureInfo.InvariantCulture) + ".jar"));
                var added = await Nexa.Services.Minecraft.Process.LaunchModInventoryReader.ReadAsync(validation, token).ConfigureAwait(false);
                dependencyNotice = await local.VerifyAsync(added, artifacts, token).ConfigureAwait(false);
            }
            finally
            {
                foreach (string path in Directory.EnumerateFiles(Path.Combine(validation, "mods"))) File.Delete(path);
                Directory.Delete(Path.Combine(validation, "mods")); Directory.Delete(validation);
            }
            foreach (var artifact in artifacts)
            {
                task.Report("安装", Path.GetFileName(artifact.Path), (double)imported / plan.Count, imported, plan.Count, 0);
                var result = await jars.ImportInTransactionAsync(new(artifact, command.Instance.Root, command.Instance.InstanceId, LocalJarAction.Mod), token).ConfigureAwait(false);
                if (!result.IsSuccess) throw new IOException(result.Error?.Message ?? "无法添加模组。");
                imported++;
            }
            task.Complete($"已安装 {imported} 个模组。" + (local.Reused == 0 ? "" : $"已复用 {local.Reused} 个现有文件。") + dependencyNotice);
        }
        catch (OperationCanceledException) { task.Canceled(); throw; }
        catch (Exception e) when (e is not OutOfMemoryException and not AccessViolationException)
        {
            string message = imported == 0 ? e.Message : $"已添加 {imported} 个依赖，主模组安装未完成。{e.Message}";
            task.Fail(message); throw new IOException(message, e);
        }
        finally
        {
            if (staging is not null)
            {
                // Delete only files created by this operation; never traverse links recursively.
                try
                {
                    if ((File.GetAttributes(staging) & FileAttributes.ReparsePoint) == 0)
                    {
                        foreach (string directory in Directory.EnumerateDirectories(staging))
                        {
                            if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0) continue;
                            foreach (string path in Directory.EnumerateFiles(directory)) File.Delete(path);
                            Directory.Delete(directory);
                        }
                        Directory.Delete(staging);
                    }
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }
}

using System.Globalization;
using System.Text;
using Nexa.Services.Minecraft.Install;

namespace Nexa.Desktop.Ui;

internal static class ModpackMissingSelection
{
    internal static async Task<ModpackFileDecision> ChooseAsync(DesktopFeedbackService feedback, MinecraftModpackIssues missing,
        Action<Uri> open, Func<string, string> localize, CancellationToken token)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(feedback.Stopping, token);
        string Term(string key) => DesktopResourcesText.Raw("pack-missing." + key);
        string Count(string template, int count) => DesktopResourcesText.Format(template, new Dictionary<string, string>
        {
            ["count"] = count.ToString(CultureInfo.CurrentCulture),
        }, localize);
        List<DesktopDialogLink> links = [];
        var body = new StringBuilder().AppendLine(missing.PackName).AppendLine(localize(Term("warning")));
        if (missing.Files.Any(issue => issue.ProjectPage is not null)) body.AppendLine(localize(Term("manual")));
        foreach (var issue in missing.Files)
        {
            body.AppendLine().Append("• ").Append(issue.FileName);
            if (issue.ProjectId > 0) body.Append("  #").Append(issue.ProjectId).Append('/').Append(issue.FileId);
            body.AppendLine().Append(issue.Reason);
            if (OfficialFilePage(issue) is { } page)
            {
                string label = localize(Term("website")) + " · " + Path.GetFileName(issue.FileName);
                links.Add(new(label, () => open(page)));
            }
        }
        if (missing.Total > missing.Files.Count) body.AppendLine().Append(Count("MissingMore", missing.Total - missing.Files.Count));

        string title = Count("MissingTitle", missing.Total);
        var decision = new TaskCompletionSource<ModpackFileDecision>(TaskCreationOptions.RunContinuationsAsynchronously);
        Guid id = default;
        try
        {
            // Concurrent pack installs must not replace one another's decision or an unrelated modal.
            while (true)
            {
                stop.Token.ThrowIfCancellationRequested();
                var changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                void Changed(object? sender, EventArgs args) => changed.TrySetResult();
                feedback.Changed += Changed;
                try
                {
                    if (feedback.TryShowDecisionDialog("modpack.missing", title, body.ToString(), Term("retry"), Term("cancel"),
                        accepted => decision.TrySetResult(accepted ? ModpackFileDecision.Retry : ModpackFileDecision.Cancel),
                        out id, localizeMessage: false, localizeTitle: false, alternateLabel: Term("anyway"), alternate: () =>
                        {
                            if (feedback.DismissDialog(id)) decision.TrySetResult(ModpackFileDecision.InstallAnyway);
                        }, links: links)) break;
                    await changed.Task.WaitAsync(stop.Token).ConfigureAwait(false);
                }
                finally { feedback.Changed -= Changed; }
            }
            return await decision.Task.WaitAsync(stop.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (feedback.Stopping.IsCancellationRequested && !token.IsCancellationRequested)
        {
            return ModpackFileDecision.Cancel;
        }
        finally { if (id != Guid.Empty) feedback.DismissDialog(id); }
    }

    private static Uri? OfficialFilePage(MinecraftModpackFileIssue issue)
    {
        if (issue.ProjectId <= 0 || issue.FileId <= 0 || issue.ProjectPage is null) return null;
        if (issue.ProjectPage.Split('/') is not ["https:", "", "www.curseforge.com", "minecraft",
            "mc-mods" or "texture-packs" or "shaders", { Length: > 0 and <= 180 } slug, "files", var id]
            || id != issue.FileId.ToString(CultureInfo.InvariantCulture)
            || !slug.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_')) return null;
        return new Uri(issue.ProjectPage, UriKind.Absolute);
    }
}

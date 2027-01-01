using System.Security.Cryptography;
using System.Text;
using Nexa.Sidecar.Protocol;

namespace Nexa.Mcp.Sidecar;

internal static class AssistantUi
{
    internal const string Package = "Nexa.Mcp.Sidecar";
    internal const string Version = "1.0.0";
    internal const uint Enable = 1, Copy = 2, Revoke = 3, Manual = 4, Prompt = 5;
    internal static readonly string[] Names = ["enabled", "ready", "message", "error", "next", "clients", "has.clients",
        "manual.visible", "manual.label", "command", "arguments", "manual.note", "prompt.note", "has.message"];

    internal static SidecarRegistrationItem[] Declarations()
    {
        var items = new List<SidecarRegistrationItem>();
        foreach (var command in new[] { "mcp.enable", "mcp.copy", "mcp.revoke", "mcp.manual", "mcp.prompt" })
            items.Add(new(SidecarRegistrationKind.Command, command, 0, SidecarWireCodecs.Utf8String));
        foreach (var name in Names) items.Add(new(SidecarRegistrationKind.State, "mcp." + name, 0, SidecarWireCodecs.Utf8String));
        items.Add(View("mcp.setup", "#NexaMcpSetupPage", SidecarNxmlOperation.OnboardingPage, "Onboarding.nxml", "FirstRun.step.nxml"));
        items.Add(View("mcp.settings", "#NexaMcpSettings", SidecarNxmlOperation.Page, "Settings.nxml"));
        items.Add(View("mcp.entry", "#SettingsToolbar", SidecarNxmlOperation.Append, "Entry.nxml"));
        return items.ToArray();
    }

    private static SidecarRegistrationItem View(string id, string target, SidecarNxmlOperation operation, params string[] files)
    {
        var inputs = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string file in files)
        {
            using var stream = typeof(AssistantUi).Assembly.GetManifestResourceStream(Package + ".Ui." + file)
                ?? throw new InvalidDataException("Missing setup asset.");
            using var reader = new StreamReader(stream, Encoding.UTF8);
            inputs.Add(file, reader.ReadToEnd());
        }
        var payload = SidecarNxmlDocument.Encode(new(target, operation, files[0], inputs));
        return new(SidecarRegistrationKind.UiModule, id, 0, 0, payload, SHA256.HashData(payload));
    }

    internal static string[] Project(bool enabled, bool busy, IReadOnlyList<string> paired, string message = "", bool error = false, bool pending = false,
        LocalConfiguration? manual = null, uint action = 0)
    {
        bool inManual = enabled && action is Manual or Copy && message.Length != 0;
        bool inPrompt = enabled && action == Prompt && message.Length != 0;
        var general = inManual || inPrompt ? "" : message;
        return [Flag(enabled), Flag(!busy), general, Flag(error), enabled ? "下一步" : "暂不开启",
         paired.Count == 0 ? pending ? "等待首次配对" : "暂无已配对助手" : string.Join("、", paired), Flag(pending || paired.Count != 0),
         Flag(manual is not null), manual is null ? "查看配置" : "收起配置", manual?.Executable ?? "",
         manual == null ? "" : string.Join(" ", manual.Arguments),
         inManual ? message : "查看启动命令，或复制 JSON 到 MCP 客户端。",
         inPrompt ? message : "把提示词发给本机助手，交给它添加并检查连接。", Flag(general.Length > 0)];
    }

    internal static byte[] State(int index, string value) =>
        SidecarStateSnapshot.EncodeItem(checked((uint)index + 1), Encoding.UTF8.GetBytes(value));

    private static string Flag(bool value) => value ? "true" : "false";
}

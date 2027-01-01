using Nexa.Desktop.Ui;
using Nexa.Sidecar.Protocol;
using Nexa.Xsr.Renderer.Nxml;

namespace Nexa.Desktop;

/// <summary>Validates signed step data. Layout, controls and navigation are external Host assets.</summary>
internal sealed class DesktopSetupStep
{
    internal const string FileName = "FirstRun.step.nxml";
    private const string Page = "SidecarSetup.d.nxml";
    private static readonly Lazy<NxmlExtensionProgram> Frame = new(() => new(Page,
        new Dictionary<string, string> { [Page] = DesktopMarkup.Read(Page) }, styles: DesktopMarkup.SharedStyles));
    private readonly string _page;
    private readonly NxmlElement _step;
    private readonly List<Part> _parts = [];
    private sealed record Part(NxmlElement Source, string Asset, string Key, string Slot);

    internal DesktopSetupStep(SidecarNxmlDocument source)
    {
        var text = source.Files[FileName];
        if (source.Operation != SidecarNxmlOperation.OnboardingPage || text.Length > 32768) throw Invalid();
        _step = DesktopMarkup.Load(text.AsMemory()).Root;
        if (_step.Name != "SetupStep" || _step.Children.Count(c => c.Name == "Continue") != 1 ||
            _step.Children.Count(c => c.Name == "FooterAction") > 2) throw Invalid();
        Validate(_step, "Title", "Icon");
        Require(_step, "Title");
        ValidateIcon(Require(_step, "Icon"));
        _page = source.Target[1..];
        HashSet<string> keys = new(StringComparer.Ordinal) { _page };
        foreach (var child in _step.Children)
            Add(child, child.Name is "FooterAction" or "Continue" ? "HostSetupButtons" : "HostSetupContent", 0);

        void Add(NxmlElement node, string slot, int depth)
        {
            if (_parts.Count >= 96 || depth > 6 || (node.Name != "Group" && node.Children.Count > 0)) throw Invalid();
            string key = $"HostSetupItem{_parts.Count}";
            if (Attribute(node, "Key") is { } explicitKey)
            {
                if (explicitKey.Kind != NxmlValueKind.Literal || string.IsNullOrWhiteSpace(explicitKey.Text)
                    || explicitKey.Text.StartsWith("HostSetup", StringComparison.Ordinal)) throw Invalid();
                key = explicitKey.Text;
            }
            if (!keys.Add(key)) throw Invalid();
            switch (node.Name)
            {
                case "Group":
                    Validate(node);
                    break;
                case "Text" or "Heading" or "Code" or "Progress":
                    Validate(node, "Content", "Label");
                    Require(node, "Content");
                    break;
                case "Toggle" or "Check":
                    Validate(node, "Label", "Detail", "Command", "Argument", "Enabled", "Checked");
                    ValidateAction(node);
                    Require(node, "Checked");
                    break;
                case "Action" or "FooterAction":
                    if (node.Name == "FooterAction" && depth != 0) throw Invalid();
                    Validate(node, "Label", "Command", "Argument", "Icon", "Enabled", "Primary");
                    ValidateAction(node);
                    if (Attribute(node, "Icon") is { } icon) ValidateIcon(icon);
                    if (Attribute(node, "Primary") is { } primary &&
                        (primary.Kind != NxmlValueKind.Literal || !bool.TryParse(primary.Text, out _))) throw Invalid();
                    break;
                case "Continue":
                    if (depth != 0) throw Invalid();
                    Validate(node, "Label", "Enabled");
                    Require(node, "Label");
                    break;
                default: throw Invalid();
            }
            // The closed vocabulary above is the complete set of selectable external templates.
            string emphasis = Attribute(node, "Primary")?.Text == "true" ? "Primary" : "";
            _parts.Add(new(node, "SidecarSetup" + node.Name + emphasis + ".d.nxml", key, slot));
            foreach (var child in node.Children) Add(child, key, depth + 1);
        }
    }

    internal NxmlPreparedDocument Compile(IReadOnlyDictionary<string, string> data)
    {
        var frame = Frame.Value.Compile(new Dictionary<string, string>
        {
            ["page"] = _page,
            ["title"] = Read(_step, "Title"),
            ["icon"] = Read(_step, "Icon")
        });
        List<NxmlPreparedFragment> fragments = [];
        foreach (var part in _parts)
        {
            var values = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["key"] = part.Key,
                ["IsVisible"] = "true",
                ["Enabled"] = "true",
                ["Argument"] = "",
                ["Label"] = "",
                ["Detail"] = "",
                ["Icon"] = ""
            };
            foreach (var prop in part.Source.Attributes)
                if (prop.Name is not ("Key" or "Primary")) values[prop.Name] = Resolve(prop.Value, prop.Name);
            values["hasDetail"] = values["Detail"].Length != 0 ? "true" : "false";
            fragments.Add(new(part.Slot, DesktopMarkup.Dynamic(part.Asset, values)));
        }
        return new(frame.Root, fragments);

        string Read(NxmlElement source, string property) => Resolve(Require(source, property), property);

        string Resolve(NxmlValue field, string property)
        {
            if (field.Kind == NxmlValueKind.Literal) return field.Text;
            bool inverse = property == "IsVisible" && field.Text.StartsWith('!');
            if (!data.TryGetValue(inverse ? field.Text[1..] : field.Text, out var value)) throw Invalid();
            if (!inverse) return value;
            return bool.TryParse(value, out bool visible) ? visible ? "false" : "true" : throw Invalid();
        }
    }

    private static void ValidateAction(NxmlElement node)
    {
        Require(node, "Label");
        var command = Require(node, "Command");
        if (command.Kind != NxmlValueKind.Literal || command.Text.StartsWith("ui.", StringComparison.Ordinal) &&
            command.Text is not ("ui.sidecar.link.open" or "ui.sidecar.clipboard.copy")) throw Invalid();
    }

    private static void ValidateIcon(NxmlValue icon)
    {
        if (icon.Kind != NxmlValueKind.Literal || !(icon.Text.StartsWith("lucide/", StringComparison.Ordinal)
            || icon.Text.StartsWith("nexa/", StringComparison.Ordinal))) throw Invalid();
    }

    private static void Validate(NxmlElement node, params ReadOnlySpan<string> allowed)
    {
        foreach (var attribute in node.Attributes)
        {
            if (attribute.Value.Kind is not (NxmlValueKind.Literal or NxmlValueKind.DataBinding)) throw Invalid();
            if (node.Name != "SetupStep" && attribute.Name is "Key" or "IsVisible") continue;
            if (!allowed.Contains(attribute.Name)) throw Invalid();
        }
    }

    private static NxmlValue? Attribute(NxmlElement node, string name) =>
        node.Attributes.FirstOrDefault(field => field.Name == name)?.Value;

    private static NxmlValue Require(NxmlElement node, string name) =>
        Attribute(node, name) is { Text.Length: > 0 } value ? value : throw Invalid();
    private static NxmlCompileException Invalid() => new("Invalid native setup declaration.");
}

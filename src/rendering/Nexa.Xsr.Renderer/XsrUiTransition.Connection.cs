using System.Globalization;

namespace Nexa.Xsr.Renderer;

public sealed partial class XsrUiTransition
{
    // Reserved for trusted tree links. A conventional markup key or state binding
    // cannot synthesize a connection to another element, even with the same text.
    private const string Prefix = "\u001exsr/";
    internal bool IsConnection { get; private init; }

    /// <summary>
    /// Connect two decorative nodes on adjacent pages. No node, service or decoded
    /// image is captured. An unassigned source unlinks a previous destination.
    /// </summary>
    public static void Connect(XsrUiTree tree, XsrUiEntityId destination, XsrUiEntityId source)
    {
        if (!destination.IsAssigned || !tree.IsAlive(destination)) return;
        var current = tree.GetComponent<XsrUiTransition>(destination);
        if (current is { IsConnection: false, IndependentEntry: false }) return;
        if (!source.IsAssigned || !tree.IsAlive(source) || source == destination)
        {
            if (current is not { IsConnection: true }) return;
            tree.SetComponent(destination, new XsrUiTransition { IsConnection = true });
        }
        else
        {
            if (current is { IsConnection: true } && current.Source == source) return;
            tree.SetComponent(destination, new XsrUiTransition
            {
                IsConnection = true,
                Source = source,
                Key = string.Create(CultureInfo.InvariantCulture, $"{Prefix}{source.Index}/{source.Generation}"),
            });
        }
        tree.MarkDirty(destination, XsrUiDirtyKinds.Paint);
    }

    internal string? SceneKey(XsrUiPresentation tree, string? key)
    {
        if (IsConnection) return Source.IsAssigned && tree.IsAlive(Source) ? Key : null;
        return key?.StartsWith(Prefix, StringComparison.Ordinal) == true ? null : key;
    }

    /// <summary>Decode a presentation hint from an immutable scene, never from markup.</summary>
    public static bool TryGetConnection(string? key, out XsrUiEntityId origin)
    {
        origin = default;
        if (key is null || !key.StartsWith(Prefix, StringComparison.Ordinal)) return false;
        ReadOnlySpan<char> handle = key.AsSpan(Prefix.Length);
        int separator = handle.IndexOf('/');
        if (separator < 1 || !int.TryParse(handle[..separator], NumberStyles.None, CultureInfo.InvariantCulture, out int index)
            || !uint.TryParse(handle[(separator + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out uint generation)
            || index <= 0 || generation == 0) return false;
        origin = new(index, generation);
        return true;
    }
}

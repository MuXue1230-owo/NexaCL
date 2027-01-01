namespace Nexa.Xsr.Renderer;

public sealed partial class XsrUiRenderer
{
    private void PreserveReadingPosition(XsrUiScroll scroll, XsrUiEntityId[] children,
        double contentY, double height, double requestedY)
    {
        // Compare content-space positions, not screen positions: a wheel or touch motion
        // in the same frame as the insertion must still take effect.
        if (scroll.FirstKey is { } previous && double.IsFinite(requestedY))
        {
            foreach (var row in AnchoredRows(children))
            {
                if (row.Key != previous) continue;
                double delta = row.Rect.Y - contentY + scroll.OffsetY - scroll.FirstContentY;
                double offset = Math.Clamp(requestedY + delta, 0, scroll.MaximumOffsetY);
                double shift = scroll.OffsetY - offset;
                if (Math.Abs(shift) > .5)
                {
                    scroll.OffsetY = offset;
                    foreach (var child in children)
                        if (_arrangedSlots.TryGetValue(child.Index, out var slot))
                            Layout(child, slot with { Y = slot.Y + shift });
                }
                break;
            }
        }

        scroll.FirstKey = null;
        if (!scroll.Detached && scroll.OffsetY >= scroll.MaximumOffsetY - .5) return;
        foreach (var row in AnchoredRows(children))
        {
            if (row.Rect.Y + row.Rect.Height <= contentY || row.Rect.Y >= contentY + height) continue;
            scroll.FirstKey = row.Key;
            scroll.FirstContentY = row.Rect.Y - contentY + scroll.OffsetY;
            break;
        }
    }

    private IEnumerable<(string Key, XsrUiRect Rect)> AnchoredRows(IEnumerable<XsrUiEntityId> children)
    {
        foreach (var child in children)
        {
            if (!ParticipatesInStackFlow(child) || _tree.GetComponent<XsrUiScroll>(child) is not null) continue;
            if (_tree.GetComponent<XsrUiScrollAnchor>(child) is { } anchor)
            {
                if (anchor.Key.Length > 0 && _arrangedSlots.TryGetValue(child.Index, out var rect))
                    yield return (anchor.Key, rect);
                continue;
            }
            foreach (var row in AnchoredRows(OrderedChildren(child))) yield return row;
        }
    }
}

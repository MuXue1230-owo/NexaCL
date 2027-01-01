using System.Collections.Concurrent;
using System.Collections.Frozen;
using Avalonia.Media;

namespace Nexa.Xsr.Renderer.Backend.Avalonia;

/// <summary>
/// The embedded icon registry for scene <c>ImageSource</c> values. Path data is frozen in code
/// from the legacy icon packs (lucide-static v1.17.0, ISC license; the Nexa window-restore glyph
/// belongs to the product's own pack), so the shell needs no runtime SVG parsing and no icon
/// asset files. Names are the contract and keep the legacy "pack/key" spelling, e.g.
/// <c>lucide/play</c>. Every icon shares the 24×24 lucide viewBox with stroke-width 2 and round
/// caps/joins; consumers scale it into their own bounds and stroke it with their tint color.
/// </summary>
internal static class AvaloniaUiIcons
{
    public const double ViewBoxSize = 24;

    public const double StrokeWidth = 2;

    private static readonly FrozenDictionary<string, string[]> Paths = new Dictionary<string, string[]>(StringComparer.Ordinal)
    {
        // Small outline glyphs used by page actions. Keep the same 24-unit grid as the rail.
        ["lucide/arrow-right"] = ["M4 12h16m-7-7 7 7-7 7"],
        ["lucide/rotate-cw"] = ["M20 10a8.2 8.2 0 1 0-.5 6", "M20 4v6h-6"],
        ["lucide/external-link"] = ["M14 4h6v6M11 13l9-9", "M10 5H5a1 1 0 0 0-1 1v13a1 1 0 0 0 1 1h13a1 1 0 0 0 1-1v-5"],
        ["lucide/image"] = ["M5 3h14a2 2 0 0 1 2 2v14a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2V5a2 2 0 0 1 2-2Z", "M3 18l5-5 3 3 5-6 5 6M8 8h.2"],
        ["lucide/box"] = ["M3 7l9-5 9 5v10l-9 5-9-5Z", "M3 7l9 5 9-5M12 12v10"],
        ["nexa/radio"] = ["M3 12a9 9 0 1 1 18 0 9 9 0 1 1-18 0"],
        ["nexa/landscape"] = ["M2 19 9 7l5 8 3-5 5 9Z", "m6 12 3 1 2-2M16 6a2 2 0 1 0 4 0 2 2 0 1 0-4 0"],
        ["nexa/idea"] = ["M9 17c0-4-4-4-4-9a7 7 0 0 1 14 0c0 5-4 5-4 9Z", "M10 21h4M12 17v-6M9 9l3 2 3-2"],
        ["nexa/tiles"] = ["M3 3h7v7H3zM14 3h7v7h-7zM3 14h7v7H3zM14 14h7v7h-7z"],
        ["nexa/rows"] = ["M4 5h1M4 12h1M4 19h1M9 5h11M9 12h11M9 19h11"],
        ["nexa/search"] = ["M17 10a7 7 0 1 0-14 0 7 7 0 1 0 14 0M15 15l6 6"],
        ["nexa/arrow-up"] = ["M5 11l7-7 7 7M12 5v15"],
        ["nexa/reset"] = ["M4 10a8.2 8.2 0 1 1 .5 6", "M4 4v6h6"],
        ["nexa/share"] = ["M8 11l8-5M8 13l8 5", "M3 12a2.5 2.5 0 1 1 5 0 2.5 2.5 0 1 1-5 0", "M16 5a2.5 2.5 0 1 1 5 0 2.5 2.5 0 1 1-5 0", "M16 19a2.5 2.5 0 1 1 5 0 2.5 2.5 0 1 1-5 0"],
        ["nexa/crop"] = ["M6 2v14a2 2 0 0 0 2 2h14", "M2 6h14a2 2 0 0 1 2 2v14"],
        ["nexa/copy"] = ["M8 8h12v13H8zM4 16H3V3h12v1"],
        ["nexa/send"] = ["M3 4l18 8-18 8 3-8Z", "M6 12h7"],
        ["nexa/chat"] = ["M6 4h12a3 3 0 0 1 3 3v8a3 3 0 0 1-3 3H9l-6 3V7a3 3 0 0 1 3-3ZM8 9h8m-8 4h5"],
        ["nexa/headphones"] = ["M3 15v-3a9 9 0 0 1 18 0v3", "M8 13H5a2 2 0 0 0-2 2v3a2 2 0 0 0 2 2h3ZM16 13h3a2 2 0 0 1 2 2v3a2 2 0 0 1-2 2h-3Z"],
        ["nexa/mic"] = ["M9 5a3 3 0 0 1 6 0v6a3 3 0 0 1-6 0Z", "M5 10v1a7 7 0 0 0 14 0v-1M12 18v4M9 22h6"],
        ["nexa/mic-off"] = ["M3 3l18 18", "M9.6 3.2A3 3 0 0 1 15 5v6M9 9v2a3 3 0 0 0 4.6 2.5", "M5 10v1a7 7 0 0 0 11.8 5.1M19 10v1q0 1-.3 2M12 18v4M9 22h6"],
        ["nexa/players"] = ["M12 8a4 4 0 1 0-8 0 4 4 0 1 0 8 0M2 20v-1a5 5 0 0 1 5-5h2a5 5 0 0 1 5 5v1", "M16 4a4 4 0 0 1 0 8m2 3a5 5 0 0 1 4 5"],
        ["nexa/shield"] = ["M12 2l8 3v6c0 5-4 9-8 11-4-2-8-6-8-11V5z", "M8 11l3 3 5-5"],
        ["nexa/network"] = ["M3 8a14 14 0 0 1 18 0M6 12a9 9 0 0 1 12 0M9 16a5 5 0 0 1 6 0M12 20h.1"],
        ["nexa/filter"] = ["M3 6h18L14 13v5l-4 2v-7Z"],
        ["nexa/upload"] = ["M12 16V3M6 9l6-6 6 6M4 16v5h16v-5"],
        ["nexa/bookmark"] = ["M6 3h12v18l-6-4-6 4Z"],
        ["nexa/folder-open"] = ["M3 18V5h6l2 2h8v3", "M3 19l3-8h16l-3 8Z"],
        ["lucide/download"] = ["M12 3v12", "m7 10 5 5 5-5", "M5 16v4h14v-4"],
        ["lucide/cloud"] = ["M6.5 19h11a4.5 4.5 0 0 0 .3-9 6.5 6.5 0 0 0-12.5-.5A4.8 4.8 0 0 0 6.5 19Z"],
        ["lucide/star"] = ["m12 3 2.8 5.7 6.3.9-4.6 4.4 1.1 6.3-5.6-3-5.6 3 1.1-6.3L3 9.6l6.2-.9Z"],
        // https://github.com/lucide-icons/lucide/blob/main/icons/store.svg (ISC).
        ["lucide/store"] =
        [
            "M15 21v-5a1 1 0 0 0-1-1h-4a1 1 0 0 0-1 1v5",
            "M17.774 10.31a1.12 1.12 0 0 0-1.549 0 2.5 2.5 0 0 1-3.451 0 1.12 1.12 0 0 0-1.548 0 2.5 2.5 0 0 1-3.452 0 1.12 1.12 0 0 0-1.549 0 2.5 2.5 0 0 1-3.77-3.248l2.889-4.184A2 2 0 0 1 7 2h10a2 2 0 0 1 1.653.873l2.895 4.192a2.5 2.5 0 0 1-3.774 3.244",
            "M4 10.95V19a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2v-8.05",
        ],
        ["lucide/arrow-up-right"] = ["M7 17 17 7", "M7 7h10v10"],
        ["lucide/flask-conical"] = ["M9 3h6", "M10 3v6l-6 10a1 1 0 0 0 1 2h14a1 1 0 0 0 1-2L14 9V3", "M7 15h10"],
        ["lucide/test-tube"] = ["m14 2 8 8", "m16 4-12 12a3 3 0 0 0 4 4L20 8", "M8 12h8"],
        ["lucide/power"] = ["M12 2v10", "M18.36 6.64a9 9 0 1 1-12.72 0"],
        ["lucide/list-checks"] = ["m3 6 2 2 4-4", "M13 6h8", "m3 16 2 2 4-4", "M13 16h8"],
        ["lucide/loader-circle"] = ["M12 2a10 10 0 1 0 10 10"],
        ["lucide/circle-check"] = ["M22 12a10 10 0 1 1-20 0 10 10 0 0 1 20 0", "m8 12 3 3 5-6"],
        ["lucide/circle-minus"] = ["M22 12a10 10 0 1 1-20 0 10 10 0 0 1 20 0", "M8 12h8"],
        ["lucide/pause"] = ["M6 4h4v16H6z", "M14 4h4v16h-4z"],
        ["lucide/inbox"] = ["M4 4h16l2 10v6H2v-6Z", "M2 14h6l2 3h4l2-3h6"],
        ["nexa/content-package"] = ["M3 7 12 3 21 7v10l-9 4-9-4Z", "M3 7l9 4 9-4", "M12 11v10"],
        ["nexa/content-shader"] = ["M17 12a5 5 0 1 1-10 0 5 5 0 0 1 10 0", "M12 2v2M12 20v2M2 12h2M20 12h2M5 5l2 2M17 17l2 2M5 19l2-2M17 7l2-2"],
        ["nexa/content-world"] = ["M21 12a9 9 0 1 1-18 0 9 9 0 0 1 18 0", "M3 12h18", "M12 3c-5 5-5 13 0 18 5-5 5-13 0-18"],
        ["nexa/content-image"] = ["M3 3h18v18H3Z", "m3 17 6-6 4 4 3-3 5 5", "M9 7h.01"],
        ["pcl/folder"] = ["M3 7V5h6l2 2h10v13H3Z"],
        ["pcl/pencil"] = ["m4 16-1 5 5-1L21 7l-4-4Z", "m14 6 4 4"],
        ["pcl/refresh"] = ["M20 7v5h-5", "M20 12a8 8 0 1 0-2 6", "M20 12a8 8 0 0 0-2-6"],
        ["lucide/trash-2"] = ["M10 11v6", "M14 11v6", "M19 6v14a2 2 0 0 1-2 2H7a2 2 0 0 1-2-2V6", "M3 6h18", "M8 6V4a2 2 0 0 1 2-2h4a2 2 0 0 1 2 2v2"],
        ["lucide/user"] =
        [
            "M12 3a4 4 0 1 0 0 8 4 4 0 0 0 0-8z",
            "M5 21v-2a7 7 0 0 1 14 0v2",
        ],
        ["lucide/chevron-left"] = ["m15 6-6 6 6 6"],
        ["lucide/chevron-right"] = ["m9 6 6 6-6 6"],
        ["lucide/check"] = ["m20 6-11 11-5-5"],
        ["lucide/plus"] = ["M12 5v14", "M5 12h14"],
        ["lucide/shirt"] = ["M20.38 3.46 16 2a4 4 0 0 1-8 0L3.62 3.46a2 2 0 0 0-1.34 2.23l.58 3.47a1 1 0 0 0 .99.84H6v10c0 1.1.9 2 2 2h8a2 2 0 0 0 2-2V10h2.15a1 1 0 0 0 .99-.84l.58-3.47a2 2 0 0 0-1.34-2.23z"],
        ["lucide/arrow-right-left"] = ["M8 3 4 7l4 4", "M4 7h16", "m16 21 4-4-4-4", "M20 17H4"],
        ["lucide/info"] = ["M12 2a10 10 0 1 0 0 20 10 10 0 0 0 0-20", "M12 11v6", "M12 7h.01"],
        ["lucide/triangle-alert"] = ["M21.73 18 13.73 4a2 2 0 0 0-3.46 0l-8 14A2 2 0 0 0 4 21h16a2 2 0 0 0 1.73-3", "M12 9v4", "M12 17h.01"],
        ["lucide/circle-x"] = ["M22 12a10 10 0 1 1-20 0 10 10 0 0 1 20 0", "m15 9-6 6", "m9 9 6 6"],
        ["lucide/chevron-up"] = ["m18 15-6-6-6 6"],
        ["lucide/chevron-down"] = ["m6 9 6 6 6-6"],
        ["lucide/arrow-left"] = ["m12 19-7-7 7-7", "M5 12h14"],
        ["lucide/wrench"] =
        [
            "M14.7 6.3a1 1 0 0 0 0 1.4l1.6 1.6a1 1 0 0 0 1.4 0l3.77-3.77a6 6 0 0 1-7.94 7.94l-6.91 6.91a2.12 2.12 0 0 1-3-3l6.91-6.91a6 6 0 0 1 7.94-7.94z",
        ],
        ["lucide/play"] =
        [
            "M5 5a2 2 0 0 1 3.008-1.728l11.997 6.998a2 2 0 0 1 .003 3.458l-12 7A2 2 0 0 1 5 19z",
        ],
        ["lucide/package-plus"] =
        [
            "M12 22V12",
            "M16 17h6",
            "M19 14v6",
            "M21 10.535V8a2 2 0 0 0-1-1.73l-7-4a2 2 0 0 0-2 0l-7 4A2 2 0 0 0 3 8v8a2 2 0 0 0 1 1.729l7 4a2 2 0 0 0 2 .001l1.675-.955",
            "M3.29 7 12 12l8.71-5",
            "m7.5 4.27 8.997 5.148",
        ],
        ["lucide/blocks"] =
        [
            "M15 3h5a1 1 0 0 1 1 1v5a1 1 0 0 1-1 1h-5a1 1 0 0 1-1-1V4a1 1 0 0 1 1-1z",
            "M10 21V8a1 1 0 0 0-1-1H4a1 1 0 0 0-1 1v12a1 1 0 0 0 1 1h12a1 1 0 0 0 1-1v-5a1 1 0 0 0-1-1H3",
        ],
        ["lucide/settings"] =
        [
            "M9.671 4.136a2.34 2.34 0 0 1 4.659 0 2.34 2.34 0 0 0 3.319 1.915 2.34 2.34 0 0 1 2.33 4.033 2.34 2.34 0 0 0 0 3.831 2.34 2.34 0 0 1-2.33 4.033 2.34 2.34 0 0 0-3.319 1.915 2.34 2.34 0 0 1-4.659 0 2.34 2.34 0 0 0-3.32-1.915 2.34 2.34 0 0 1-2.33-4.033 2.34 2.34 0 0 0 0-3.831A2.34 2.34 0 0 1 6.35 6.051a2.34 2.34 0 0 0 3.319-1.915",
            "M12 9a3 3 0 1 0 0 6 3 3 0 0 0 0-6z",
        ],
        ["lucide/menu"] =
        [
            "M4 6h16",
            "M4 12h16",
            "M4 18h16",
        ],
        ["lucide/minus"] =
        [
            "M5 12h14",
        ],
        ["lucide/square"] =
        [
            "M5 3h14a2 2 0 0 1 2 2v14a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2V5a2 2 0 0 1 2-2z",
        ],
        ["lucide/x"] =
        [
            "M18 6 6 18",
            "m6 6 12 12",
        ],
        ["pcl/window-restore"] =
        [
            "M8 8V5h11v11h-3",
            "M6 8h9a1 1 0 0 1 1 1v9a1 1 0 0 1-1 1H6a1 1 0 0 1-1-1V9a1 1 0 0 1 1-1z",
        ],
    }.ToFrozenDictionary(StringComparer.Ordinal);

    private static readonly ConcurrentDictionary<string, Geometry[]> GeometryCache = new(StringComparer.Ordinal);

    /// <summary>
    /// Resolves an icon name into its parsed geometry. Unknown names return false so a scene can
    /// carry icons this build does not embed; the consumer then draws text-only or nothing.
    /// </summary>
    public static bool TryGetGeometry(string source, out IReadOnlyList<Geometry> geometry)
    {
        if (!Paths.ContainsKey(source))
        {
            geometry = [];
            return false;
        }

        Geometry[] parsed = GeometryCache.GetOrAdd(source, static key =>
        [
            .. Paths[key].Select(Geometry.Parse),
        ]);
        geometry = parsed;
        return true;
    }
}

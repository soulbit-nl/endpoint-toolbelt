using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using EndpointToolbelt.App.Core;

namespace EndpointToolbelt.App.Ui;

/// <summary>Short forms of paths for narrow places; the full path goes in the tooltip.</summary>
internal static class DiskText
{
    /// <summary>
    /// A folder's path shortened in the middle: the drive, "…", and the last one or two folders
    /// ("C:\…\AppData\Local"), so the part that tells folders apart stays. A path that fits is kept.
    /// </summary>
    public static string ShortFolder(string path, int max = 40)
    {
        if (string.IsNullOrEmpty(path) || path.Length <= max) { return path ?? ""; }
        var parts = path.TrimEnd('\\').Split('\\');
        if (parts.Length <= 2) { return Trim(path, max); }
        var drive = parts[0];
        var two = drive + "\\…\\" + parts[parts.Length - 2] + "\\" + parts[parts.Length - 1];
        if (parts.Length > 3 && two.Length <= max) { return two; }
        var one = drive + "\\…\\" + parts[parts.Length - 1];
        return one.Length <= max ? one : Trim(one, max);
    }

    // The end of a name that is too long on its own is cut with an ellipsis.
    private static string Trim(string text, int max) => text.Length <= max ? text : text.Substring(0, Math.Max(1, max - 1)) + "…";
}

/// <summary>What a tile of the treemap stands for.</summary>
internal enum DiskTileKind
{
    /// <summary>A folder that was read.</summary>
    Folder,

    /// <summary>The files directly in the folder shown.</summary>
    Files,

    /// <summary>A folder the user cannot open: its size only, its contents unknown.</summary>
    Closed,

    /// <summary>The drive's used space the scan did not reach: closed folders not measured yet, and Windows' own space.</summary>
    Rest,
}

/// <summary>One tile of the treemap, before it is drawn.</summary>
internal sealed class DiskTile
{
    public DiskNode Node { get; set; }
    public DiskTileKind Kind { get; set; }
    public long Bytes { get; set; }
    public string Name { get; set; }
}

/// <summary>The treemap's tiles and colours, apart from drawing them.</summary>
internal static class DiskMap
{
    /// <summary>The name of the striped tile while the scan runs: the drive's used space not counted yet.</summary>
    public const string NotCountedYet = "Not counted yet";

    /// <summary>
    /// The tiles of one folder, the largest first: its folders with a size, its own files as one
    /// tile, and at the top of a drive scan the used space the scan did not reach, so a drive whose
    /// closed folders are not measured yet is not drawn as if one folder filled it.
    /// </summary>
    public static List<DiskTile> Tiles(DiskScan scan, DiskNode folder, bool measuring) =>
        scan == null ? new List<DiskTile>() : Tiles(scan.Root, folder, scan.NotReached, measuring ? "Not measured yet, or used by Windows" : "Used by Windows or not reached");

    /// <summary>
    /// The tiles of one folder of a tree (also of one that is still being counted: each size is
    /// read once), the largest first; at the top, <paramref name="rest"/> bytes as a striped tile
    /// named <paramref name="restName"/>.
    /// </summary>
    public static List<DiskTile> Tiles(DiskNode root, DiskNode folder, long rest, string restName)
    {
        var tiles = new List<DiskTile>();
        if (root == null || folder == null) { return tiles; }
        foreach (var child in folder.Folders)
        {
            var size = child.Allocated;
            if (size <= 0) { continue; }
            tiles.Add(new DiskTile { Node = child, Bytes = size, Name = child.Name, Kind = child.Access == DiskAccess.Closed ? DiskTileKind.Closed : DiskTileKind.Folder });
        }
        // A folder's own files count once its own list is read (until then they are 0).
        if (folder.Listed || folder.Finished)
        {
            var files = folder.OwnFilesAllocated;
            if (files > 0) { tiles.Add(new DiskTile { Node = folder, Bytes = files, Name = Words.Count(folder.OwnFileCount, "file"), Kind = DiskTileKind.Files }); }
        }
        if (ReferenceEquals(folder, root) && rest > 0)
        {
            tiles.Add(new DiskTile { Node = folder, Bytes = rest, Name = restName, Kind = DiskTileKind.Rest });
        }
        return tiles.OrderByDescending(t => t.Bytes).ToList();
    }

    /// <summary>The space the tiles are laid out against: never less than the folder's own size.</summary>
    public static double Whole(DiskNode folder, IEnumerable<DiskTile> tiles) => Whole(folder?.Allocated ?? 0, tiles);

    /// <summary>
    /// The space the tiles are laid out against, from a folder size read once: while the scan runs
    /// the size grows, so it is not read again after the tiles were made.
    /// </summary>
    public static double Whole(long folderSize, IEnumerable<DiskTile> tiles) => Math.Max(tiles.Sum(t => (double)t.Bytes), folderSize);

    /// <summary>The folder directly below the scan's top that holds <paramref name="node"/>; the node itself when it is one; null for the top.</summary>
    public static DiskNode TopOf(DiskNode node, DiskNode root)
    {
        if (node == null || ReferenceEquals(node, root)) { return null; }
        while (node.Parent != null && !ReferenceEquals(node.Parent, root)) { node = node.Parent; }
        return ReferenceEquals(node.Parent, root) ? node : null;
    }

    /// <summary>How many folders <paramref name="node"/> lies below the scan's top folder that holds it (0 for that folder).</summary>
    public static int Depth(DiskNode node, DiskNode root)
    {
        var depth = 0;
        for (var up = node; up?.Parent != null && !ReferenceEquals(up.Parent, root); up = up.Parent) { depth++; }
        return depth;
    }
}

/// <summary>
/// Each folder directly below the scan's top keeps one colour for the whole scan, so its folders
/// keep that colour when the map goes into them. The largest folders take the first colours.
/// </summary>
internal sealed class DiskMapHues
{
    private readonly Dictionary<DiskNode, int> _hues = new();
    private int _next;

    /// <summary>Gives the folders their colours in this order, those that have none yet.</summary>
    public void Assign(IEnumerable<DiskNode> tops)
    {
        foreach (var top in tops) { Of(top); }
    }

    /// <summary>The colour number (0 to <see cref="DiskMapPalette.Hues"/> - 1) of a folder below the top.</summary>
    public int Of(DiskNode top)
    {
        if (top == null) { return 0; }
        if (!_hues.TryGetValue(top, out var hue))
        {
            hue = _next++ % DiskMapPalette.Hues;
            _hues[top] = hue;
        }
        return hue;
    }
}

/// <summary>
/// The treemap's colours from the theme: one of eight colours per folder below the top, mixed into
/// the card's colour just enough that the text on the tile stays readable (4.5:1), a little lighter
/// for each level deeper; grey for files, grey stripes for what is closed or not reached. High
/// contrast draws borders only, in the system's colours.
/// </summary>
internal sealed class DiskMapPalette
{
    public const int Hues = 8;

    /// <summary>The theme's keys of the eight colours.</summary>
    public static readonly string[] Keys = Enumerable.Range(1, Hues).Select(i => "DiskMap" + i).ToArray();

    private readonly Color[] _hues;
    private readonly double[] _strength;

    private DiskMapPalette(Color[] hues, Color surface, Color text, Color muted, bool plain)
    {
        _hues = hues;
        Surface = surface;
        Text = text;
        Muted = muted;
        Plain = plain;
        _strength = hues.Select(h => Strongest(h, surface, text)).ToArray();
    }

    public Color Surface { get; }
    public Color Text { get; }
    public Color Muted { get; }

    /// <summary>High contrast: no fills, a border in the text colour.</summary>
    public bool Plain { get; }

    /// <summary>The palette of a theme; <paramref name="find"/> looks up a resource by key.</summary>
    public static DiskMapPalette From(Func<string, object> find, bool highContrast)
    {
        Color Of(string key, Color fallback) => find(key) is SolidColorBrush brush ? brush.Color : fallback;
        var surface = Of("SurfaceBackground", Colors.White);
        var text = Of("TextPrimary", Colors.Black);
        var muted = Of("TextMuted", Colors.Gray);
        var hues = Keys.Select(k => Of(k, muted)).ToArray();
        return new DiskMapPalette(hues, surface, text, muted, highContrast);
    }

    /// <summary>The fill of a folder's tile: its top folder's colour, lighter for each level deeper and a shade apart from its neighbour.</summary>
    public Color Fill(int hue, int depth, int sibling)
    {
        if (Plain) { return Surface; }
        hue = ((hue % Hues) + Hues) % Hues;
        var strength = _strength[hue] * (1 - 0.14 * Math.Min(Math.Max(depth, 0), 4)) * (1 - 0.12 * (Math.Max(sibling, 0) % 2));
        return Mix(Surface, _hues[hue], strength);
    }

    /// <summary>The fill of a files tile: a quiet grey.</summary>
    public Color Neutral => Plain ? Surface : Mix(Surface, Muted, 0.22);

    /// <summary>The fill of a closed or not reached tile: grey stripes, so it reads as unknown, not as a folder.</summary>
    public Brush Hatched()
    {
        if (Plain) { return Frozen(new SolidColorBrush(Surface)); }
        var dark = Mix(Surface, Muted, 0.26);
        var light = Mix(Surface, Muted, 0.12);
        var brush = new LinearGradientBrush
        {
            MappingMode = BrushMappingMode.Absolute,
            StartPoint = new Point(0, 0),
            EndPoint = new Point(6, 6),
            SpreadMethod = GradientSpreadMethod.Repeat,
        };
        brush.GradientStops.Add(new GradientStop(dark, 0));
        brush.GradientStops.Add(new GradientStop(dark, 0.5));
        brush.GradientStops.Add(new GradientStop(light, 0.5));
        brush.GradientStops.Add(new GradientStop(light, 1));
        return Frozen(brush);
    }

    private static Brush Frozen(Brush brush)
    {
        brush.Freeze();
        return brush;
    }

    // The most of a colour the tile may take with the text still at 4.5:1 or more on it.
    private static double Strongest(Color hue, Color surface, Color text)
    {
        for (var s = 0.6; s > 0.1; s -= 0.02)
        {
            if (Contrast(Mix(surface, hue, s), text) >= 4.6) { return s; }
        }
        return 0.1;
    }

    /// <summary><paramref name="a"/> with <paramref name="toB"/> (0 to 1) of <paramref name="b"/> mixed in.</summary>
    public static Color Mix(Color a, Color b, double toB)
    {
        toB = Math.Min(1, Math.Max(0, toB));
        return Color.FromRgb((byte)Math.Round(a.R + (b.R - a.R) * toB), (byte)Math.Round(a.G + (b.G - a.G) * toB), (byte)Math.Round(a.B + (b.B - a.B) * toB));
    }

    /// <summary>The WCAG contrast ratio of two colours.</summary>
    public static double Contrast(Color a, Color b)
    {
        static double Channel(byte value)
        {
            var c = value / 255.0;
            return c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        }
        static double Luminance(Color c) => 0.2126 * Channel(c.R) + 0.7152 * Channel(c.G) + 0.0722 * Channel(c.B);
        var (x, y) = (Luminance(a), Luminance(b));
        return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
    }
}

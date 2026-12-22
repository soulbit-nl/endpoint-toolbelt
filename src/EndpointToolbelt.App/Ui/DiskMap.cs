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

    /// <summary>A file type's kind in plain words, for the people who do not know the extension; null when it is not a well-known one.</summary>
    public static string Kind(string extension)
    {
        if (string.IsNullOrEmpty(extension)) { return "no type"; }
        return Kinds.TryGetValue(extension, out var kind) ? kind : null;
    }

    private static readonly Dictionary<string, string> Kinds = Build(
        ("video", ".mp4 .mov .avi .mkv .wmv .m4v .webm"),
        ("sound", ".mp3 .wav .m4a .wma .flac .aac"),
        ("picture", ".jpg .jpeg .png .gif .bmp .heic .tif .tiff .webp .raw"),
        ("document", ".pdf .doc .docx .rtf .txt .odt .one .vsdx"),
        ("spreadsheet", ".xls .xlsx .xlsm .csv .ods"),
        ("presentation", ".ppt .pptx .odp"),
        ("mailbox or mail", ".pst .ost .msg .eml"),
        ("compressed folder", ".zip .7z .rar .gz .tar"),
        ("Windows package", ".cab .msu .esd .wim"),
        ("installer", ".msi .msix .msixbundle .msp .appx .appxbundle"),
        ("program", ".exe"),
        ("program part", ".dll .sys .ocx .winmd"),
        ("virtual disk", ".vhd .vhdx .vmdk .avhdx"),
        ("disc image", ".iso .img"),
        ("log", ".log .etl .evtx"),
        ("database", ".db .sqlite .mdf .ldf .edb .accdb"),
        ("data", ".dat .bin"),
        ("backup", ".bak .bkf"),
        ("temporary file", ".tmp .temp"),
        ("font", ".ttf .otf"));

    private static Dictionary<string, string> Build(params (string Kind, string Extensions)[] kinds)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (kind, extensions) in kinds)
        {
            foreach (var extension in extensions.Split(' ')) { map[extension] = kind; }
        }
        return map;
    }

    /// <summary>The files right on a drive that Windows keeps for itself.</summary>
    private static readonly string[] WindowsFiles = { "pagefile.sys", "hiberfil.sys", "swapfile.sys", "DumpStack.log", "DumpStack.log.tmp" };

    /// <summary>
    /// The path is of Windows itself: the page, hibernation or swap file at a drive's top, or a file
    /// in a drive's Windows or System Volume Information folder. Such files are not for the user to delete.
    /// </summary>
    public static bool OfWindows(string path)
    {
        if (string.IsNullOrEmpty(path) || path.Length < 4 || path[1] != ':' || path[2] != '\\') { return false; }
        var rest = path.Substring(3);
        if (rest.IndexOf('\\') < 0) { return WindowsFiles.Any(f => string.Equals(f, rest, StringComparison.OrdinalIgnoreCase)); }
        return rest.StartsWith("Windows\\", StringComparison.OrdinalIgnoreCase) || rest.StartsWith("System Volume Information\\", StringComparison.OrdinalIgnoreCase);
    }

    // The end of a name that is too long on its own is cut with an ellipsis.
    private static string Trim(string text, int max) => text.Length <= max ? text : text.Substring(0, Math.Max(1, max - 1)) + "…";
}

/// <summary>What a tile of the treemap stands for.</summary>
internal enum DiskTileKind
{
    /// <summary>A folder that was read.</summary>
    Folder,

    /// <summary>One of the scan's largest files, directly in the folder shown.</summary>
    File,

    /// <summary>The files directly in the folder shown that have no tile of their own (all of them while the scan runs).</summary>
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

    /// <summary>The file of a <see cref="DiskTileKind.File"/> tile; null for any other.</summary>
    public DiskFile File { get; set; }

    /// <summary>How many files the tile stands for: 1 for a file, the folder's other files for the files tile, 0 otherwise.</summary>
    public long Count { get; set; }

    /// <summary>How the map marks the tile when it is drawn: chosen, dimmed, or neither.</summary>
    public DiskTileMark Mark { get; set; }

    /// <summary>The tile's own fill, when it is not marked; set when it is drawn.</summary>
    public Brush Fill { get; set; }

    /// <summary>The tile's tooltip, without what a mark adds; set when it is drawn.</summary>
    public string Tip { get; set; }
}

/// <summary>How a tile is marked by what is chosen in Largest files or File types.</summary>
internal enum DiskTileMark
{
    /// <summary>Drawn in its own colour.</summary>
    None,

    /// <summary>The file chosen in Largest files, or a file of the type chosen in File types: darker, with an outline.</summary>
    Chosen,

    /// <summary>Left out by the file type chosen: a faint fill and muted text.</summary>
    Dimmed,
}

/// <summary>
/// The scan's largest files by the folder they are in, so the treemap can give each of them a tile
/// of its own. Made from the list the scan keeps anyway: no file is kept for this alone.
/// </summary>
internal sealed class DiskKeptFiles
{
    private static readonly IReadOnlyList<DiskFile> None = Array.Empty<DiskFile>();
    // Exact paths: a case-sensitive folder may hold Data and data side by side.
    private readonly Dictionary<string, List<DiskFile>> _byFolder = new(StringComparer.Ordinal);

    public DiskKeptFiles(IEnumerable<DiskFile> files)
    {
        foreach (var file in files ?? Enumerable.Empty<DiskFile>())
        {
            if (file?.Path == null) { continue; }
            var key = Key(file.Folder);
            if (!_byFolder.TryGetValue(key, out var list)) { _byFolder[key] = list = new List<DiskFile>(); }
            list.Add(file);
        }
    }

    /// <summary>The kept files directly in <paramref name="folder"/>.</summary>
    public IReadOnlyList<DiskFile> In(DiskNode folder) => folder != null && _byFolder.TryGetValue(Key(folder.Path), out var list) ? list : None;

    /// <summary>The folder of the tree below <paramref name="root"/> that holds <paramref name="file"/>; null when the tree has no such folder.</summary>
    public static DiskNode FolderOf(DiskNode root, DiskFile file)
    {
        if (root == null || file?.Path == null) { return null; }
        var top = Key(root.Path);
        var folder = Key(file.Folder);
        if (string.Equals(folder, top, StringComparison.Ordinal)) { return root; }
        if (!folder.StartsWith(top + "\\", StringComparison.Ordinal)) { return null; }
        var node = root;
        foreach (var name in folder.Substring(top.Length + 1).Split('\\'))
        {
            node = node.Folders.FirstOrDefault(f => string.Equals(f.Name, name, StringComparison.Ordinal));
            if (node == null) { return null; }
        }
        return node;
    }

    // A drive's top ends in a backslash, any other folder does not: compared without it.
    private static string Key(string path) => (path ?? "").TrimEnd('\\');
}

/// <summary>The treemap's tiles and colours, apart from drawing them.</summary>
internal static class DiskMap
{
    /// <summary>The name of the striped tile while the scan runs: the drive's used space not counted yet.</summary>
    public const string NotCountedYet = "Not counted yet";

    /// <summary>
    /// The tiles of one folder of a finished scan, the largest first: its folders with a size, each
    /// of its files among the scan's largest files, its other files as one tile, and at the top of a
    /// drive scan the used space the scan did not reach, so a drive whose closed folders are not
    /// measured yet is not drawn as if one folder filled it. <paramref name="kept"/> is the scan's
    /// largest files by folder, made once per scan; null makes it from the scan.
    /// </summary>
    public static List<DiskTile> Tiles(DiskScan scan, DiskNode folder, bool measuring, DiskKeptFiles kept = null) =>
        scan == null ? new List<DiskTile>() : Tiles(scan.Root, folder, scan.NotReached, RestName(scan, measuring),
            (kept ?? new DiskKeptFiles(scan.Largest)).In(folder));

    /// <summary>
    /// The name of the used space outside the folders read: Windows' own space alone when every
    /// folder was read or measured, otherwise also the folders that were not.
    /// </summary>
    public static string RestName(DiskScan scan, bool measuring) =>
        measuring ? "Not measured yet, or used by Windows"
        : scan != null && scan.NotReadInFull == 0 ? "Used by Windows itself"
        : "Used by Windows or not read";

    /// <summary>
    /// The tiles of one folder of a tree (also of one that is still being counted: each size is
    /// read once), the largest first; at the top, <paramref name="rest"/> bytes as a striped tile
    /// named <paramref name="restName"/>. Each of <paramref name="files"/> (files directly in the
    /// folder) gets a tile of its own and the folder's other files share one, so the file tiles
    /// add up to the folder's own files in count and size; without them all its files share one.
    /// </summary>
    public static List<DiskTile> Tiles(DiskNode root, DiskNode folder, long rest, string restName, IReadOnlyList<DiskFile> files = null)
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
            var bytes = folder.OwnFilesAllocated;
            long count = folder.OwnFileCount;
            var own = 0;
            foreach (var file in files ?? Array.Empty<DiskFile>())
            {
                // Never more than the folder holds: a tile of its own takes its size and count from the folder's files.
                if (file.Allocated <= 0 || file.Allocated > bytes || count <= 0) { continue; }
                tiles.Add(new DiskTile { Node = folder, File = file, Bytes = file.Allocated, Count = 1, Name = file.Name, Kind = DiskTileKind.File });
                bytes -= file.Allocated;
                count--;
                own++;
            }
            if (bytes > 0 && count > 0)
            {
                tiles.Add(new DiskTile { Node = folder, Bytes = bytes, Count = count, Name = own > 0 ? Words.Count(count, "smaller file") : Words.Count(count, "file"), Kind = DiskTileKind.Files });
            }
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
}

/// <summary>
/// The treemap's colours from the theme: the folders shown take the eight colours in size order
/// (again a little lighter from the ninth on), at every level, mixed into the card's colour just
/// enough that the text on the tile stays readable (4.5:1); grey for files, a darker grey for the
/// files chosen, grey stripes for what is closed or not reached, and a faint fill for what a chosen
/// file type leaves out. High contrast draws borders only, in the system's colours.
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

    /// <summary>The fill of the folder tile at <paramref name="order"/> (0 for the largest) among the folders shown.</summary>
    public Color Fill(int order)
    {
        if (Plain) { return Surface; }
        order = Math.Max(order, 0);
        var hue = order % Hues;
        var strength = _strength[hue] * (1 - 0.18 * ((order / Hues) % 2));
        return Mix(Surface, _hues[hue], strength);
    }

    /// <summary>The fill of a files tile: a quiet grey.</summary>
    public Color Neutral => Plain ? Surface : Mix(Surface, Muted, 0.22);

    /// <summary>The fill of a file chosen in Largest files or of the chosen file type: a darker grey than the other files, with the text still at 4.5:1.</summary>
    public Color Highlight => Plain ? Surface : Mix(Surface, Text, Strongest(Text, Surface, Text));

    /// <summary>The fill of a tile a chosen file type leaves out: almost the card itself, under muted text.</summary>
    public Color Dimmed => Plain ? Surface : Mix(Surface, Muted, 0.06);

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

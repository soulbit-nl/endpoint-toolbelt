using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Windows;
using EndpointToolbelt.App.Ui;

namespace EndpointToolbelt.App.Core;

/// <summary>
/// Analyze disk space as one web page, built like a dashboard: the drive at a glance (free, used,
/// capacity, one bar of where the space goes and the largest folders), then four tabs (the folder
/// tree, the largest files grouped by folder, the file types and a map) and what the scan could
/// not read. Every list is short: the largest items, then one line for the rest. Like the device
/// report, the page holds no script and loads nothing; every value is encoded. A folder the user
/// cannot open shows its name and size only, as in the app. Printed, the tabs follow each other.
/// </summary>
internal static class DiskReport
{
    /// <summary>The start of the file name in Downloads; the time of the scan follows.</summary>
    public const string FileStem = "EndpointToolbelt-DiskSpace";

    /// <summary>The folder tree goes this deep in the page.</summary>
    public const int TreeDepth = 3;

    /// <summary>Each folder of the tree lists at most this many of its folders, the largest first.</summary>
    public const int ChildrenShown = 15;

    /// <summary>A folder smaller than this share of the used space joins its folder's "other" line.</summary>
    public const double SmallShare = 0.005;

    /// <summary>The largest folders of the overview.</summary>
    public const int TopFolders = 10;

    /// <summary>The largest files shown at once, and with "Show more".</summary>
    public const int FilesShown = 25;
    public const int FilesMore = 75;

    /// <summary>The file types shown before the line for the others.</summary>
    public const int TypesShown = 10;

    /// <summary>Folders with a colour of their own in the drive bar and the map.</summary>
    private const int Colours = 6;

    public static string FileName(DateTime local) => FileStem + "-" + local.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);

    /// <summary>The disk page's own styles, after the shared ones: the colours of the folders, the bars, the tree and the map.</summary>
    private static readonly string Style = ReportPage.BaseStyle
        // The folder colours carry the map's names: white on the light ones, near-black on the dark ones, 4.5:1 or more on each.
        + ":root{--c0:#c2410c;--c1:#2563eb;--c2:#0f766e;--c3:#7c3aed;--c4:#be185d;--c5:#0e7490;--c6:#6b7280;--map-text:#ffffff}"
        + "@media (prefers-color-scheme:dark){:root{--c0:#f08a4b;--c1:#6b9cf5;--c2:#3cc79a;--c3:#a78bfa;--c4:#f472b6;--c5:#38bdd8;--c6:#9aa0ad;--map-text:#1a1a1a}}"
        + ".stack{display:flex;height:18px;border-radius:9px;overflow:hidden;background:var(--bar)}.stack i{display:block;height:100%}"
        + ".legend{display:flex;flex-wrap:wrap;gap:4px 16px;margin:10px 0 0;padding:0;list-style:none;color:var(--muted);font-size:13px}"
        + ".legend li{display:flex;align-items:center;gap:6px}.legend b{color:var(--text);font-weight:600}.sw{display:inline-block;width:10px;height:10px;border-radius:3px}"
        + ".k0{background:var(--c0);fill:var(--c0)}.k1{background:var(--c1);fill:var(--c1)}.k2{background:var(--c2);fill:var(--c2)}.k3{background:var(--c3);fill:var(--c3)}"
        + ".k4{background:var(--c4);fill:var(--c4)}.k5{background:var(--c5);fill:var(--c5)}.k6{background:var(--c6);fill:var(--c6)}.kf{background:var(--bar);border:1px solid var(--line)}"
        + ".nm{max-width:0;width:100%;overflow:hidden;text-overflow:ellipsis;white-space:nowrap}"
        + ".bar{display:block;width:120px;height:8px;border-radius:4px;background:var(--bar);overflow:hidden}.bar i{display:block;height:100%;background:var(--accent)}"
        + ".pct{color:var(--muted);font-size:12px;width:52px}"
        + ReportPage.TabStyle(new[] { "folders", "files", "types", "map" })
        + ".tree summary{list-style:none;cursor:pointer}.tree summary::-webkit-details-marker{display:none}"
        + ".row{display:grid;grid-template-columns:minmax(0,1fr) 84px 180px 70px;gap:10px;align-items:center;padding:6px 4px;border-bottom:1px solid var(--line)}"
        + ".row .name{overflow:hidden;text-overflow:ellipsis;white-space:nowrap}.row .n{text-align:right;white-space:nowrap}.sh{display:flex;align-items:center;gap:8px}"
        + ".row.head{font-weight:600;font-size:13px;background:var(--head)}"
        + "summary .name::before{content:'\\25B8';display:inline-block;width:16px;color:var(--muted)}details[open]>summary .name::before{content:'\\25BE'}"
        + ".leaf .name::before{content:'';display:inline-block;width:16px}"
        + ".d1 .name{padding-left:18px}.d2 .name{padding-left:36px}.d3 .name{padding-left:54px}"
        + ".group td{padding-top:12px;font-weight:600;color:var(--muted);font-size:12px;border-bottom:none}"
        + ".more{margin-top:8px}.more summary{cursor:pointer;color:var(--link);text-decoration:underline;font-weight:600;padding:6px 0}"
        + ".map{width:100%;height:auto;display:block}.map rect{stroke:var(--card);stroke-width:2}.map text{fill:var(--map-text);font-size:13px;pointer-events:none}.map .t2{font-size:11px}"
        + ".coverage{border-left:4px solid var(--warn);background:var(--warn-soft);padding:12px 16px;margin:16px 0}"
        + ".coverage summary{cursor:pointer;font-weight:600}.coverage ul{margin:8px 0 0;padding-left:20px}.coverage.calm{border-left-color:var(--info);background:var(--info-soft)}"
        // Two lists beside each other only where both have room for their names.
        + "@media (max-width:1300px){.cols{grid-template-columns:1fr}}"
        + "@media (max-width:900px){.row{grid-template-columns:minmax(0,1fr) 80px 70px}.row .sh{display:none}}"
        // Printed, the folder colours are the light ones, as the rest of the page.
        + "@media print{:root{--c0:#c2410c;--c1:#2563eb;--c2:#0f766e;--c3:#7c3aed;--c4:#be185d;--c5:#0e7490;--c6:#6b7280;--map-text:#ffffff}.panels details>*{display:revert}.coverage{break-inside:avoid}}";

    /// <summary>
    /// The whole page for one finished scan, exported at <paramref name="now"/>. The scan's own time
    /// and the export's are shown apart; <paramref name="measuring"/> says that the service was still
    /// measuring folders the user cannot open when the page was made, so their sizes may still grow.
    /// </summary>
    public static string Build(DiskScan scan, string driveLabel, DateTimeOffset now, string version, bool measuring = false)
    {
        if (scan == null) { throw new ArgumentNullException(nameof(scan)); }
        var used = scan.Whole;
        var html = new StringBuilder(128 * 1024);
        ReportPage.Head(html, "Disk space report " + driveLabel, Style);
        // The side bar leads to the overview, the views as one entry (the tabs choose among them) and the coverage.
        ReportPage.Aside(html, "Disk space report", new[] { ("overview", "Overview"), ("folders", "Details"), ("coverage", "Scan coverage") }, version);

        ReportPage.Header(html, "Disk space report", HeaderLine(scan, driveLabel, now, version, measuring));

        Overview(html, scan, used);
        Coverage(html, scan, measuring);

        ReportPage.Tabs(html, new[] { ("folders", "Folders"), ("files", "Largest files"), ("types", "File types"), ("map", "Map") });
        Folders(html, scan, used, new DiskKeptFiles(scan.Largest));
        Files(html, scan);
        Types(html, scan, used);
        Map(html, scan);
        ReportPage.End(html, version);
        return html.ToString();
    }

    /// <summary>"Windows (C:) · scanned ... · exported ... · ...": the scan's time and the export's apart.</summary>
    internal static string HeaderLine(DiskScan scan, string driveLabel, DateTimeOffset now, string version, bool measuring)
    {
        var scanned = scan.FinishedUtc == default ? now : new DateTimeOffset(scan.FinishedUtc, TimeSpan.Zero).ToOffset(now.Offset);
        return driveLabel + " · scanned " + ReportPage.When(scanned) + " · exported " + ReportPage.When(now)
            + (measuring ? " · the service was still measuring folders you cannot open" : "")
            + " · " + ProductInfo.DisplayName + " " + version;
    }

    // --- Overview -----------------------------------------------------------------------------------

    /// <summary>One part of the drive's top: a folder, or the files right on the drive (the page file and the like).</summary>
    private sealed class Part
    {
        public string Name;
        public string Path;
        public long Allocated;
        public string Note;
    }

    private static void Overview(StringBuilder html, DiskScan scan, long used)
    {
        var parts = TopLevel(scan);
        var folder = scan.IsFolder;
        var where = folder ? "in this folder" : "on the drive";
        html.Append("<section class=\"card\" id=\"overview\"><h2>Overview</h2><div class=\"tiles\">");
        if (folder)
        {
            html.Append("<div class=\"tile\"><b>").Append(E(DiskSize.Text(used))).Append("</b><span>in this folder</span></div>")
                .Append("<div class=\"tile\"><b>").Append(E(scan.Files.ToString("N0", CultureInfo.InvariantCulture))).Append("</b><span>").Append(E(FilesWords(scan))).Append("</span></div>")
                .Append("<div class=\"tile free\"><b>").Append(E(DiskSize.Text(scan.DriveFree))).Append("</b><span>free on the drive</span></div>");
        }
        else
        {
            html.Append("<div class=\"tile free\"><b>").Append(E(DiskSize.Text(scan.DriveFree))).Append("</b><span>free (").Append(E(DiskSize.Share(scan.DriveFree, scan.DriveTotal))).Append(" of the drive)</span></div>")
                .Append("<div class=\"tile\"><b>").Append(E(DiskSize.Text(used))).Append("</b><span>used (").Append(E(DiskSize.Share(used, scan.DriveTotal))).Append(" of the drive)</span></div>")
                .Append("<div class=\"tile\"><b>").Append(E(DiskSize.Text(scan.DriveTotal))).Append("</b><span>capacity</span></div>");
        }
        var first = parts.FirstOrDefault();
        html.Append("<div class=\"tile big\"><b title=\"").Append(E(first?.Path ?? "")).Append("\">").Append(E(first == null ? "-" : first.Name))
            .Append("</b><span>").Append(E(first == null ? "largest " + where : "largest " + where + ", " + DiskSize.Text(first.Allocated))).Append("</span></div></div>");

        // One bar for the whole drive (the largest parts at its top, the rest, and the free space), or for the folder.
        var whole = folder ? Math.Max(1, used) : scan.DriveTotal;
        var coloured = parts.Take(Colours).ToList();
        var shown = coloured.Sum(p => p.Allocated);
        html.Append("<div class=\"stack\" role=\"img\" aria-label=\"").Append(E(folder ? "The parts of the folder" : DiskSize.Share(used, scan.DriveTotal) + " of the drive is used")).Append("\">");
        for (var i = 0; i < coloured.Count; i++)
        {
            html.Append("<i class=\"k").Append(i).Append("\" style=\"width:").Append(Percent(coloured[i].Allocated, whole)).Append("%\" title=\"")
                .Append(E(coloured[i].Name + ": " + DiskSize.Text(coloured[i].Allocated))).Append("\"></i>");
        }
        var rest = Math.Max(0, used - shown);
        var otherName = folder ? "Other folders and files" : "Other folders and files, and Windows' own space";
        html.Append("<i class=\"k6\" style=\"width:").Append(Percent(rest, whole)).Append("%\" title=\"").Append(E(otherName + ": " + DiskSize.Text(rest))).Append("\"></i></div>");
        html.Append("<ul class=\"legend\">");
        for (var i = 0; i < coloured.Count; i++)
        {
            html.Append("<li><span class=\"sw k").Append(i).Append("\"></span>").Append(E(coloured[i].Name)).Append(" <b>").Append(E(DiskSize.Text(coloured[i].Allocated))).Append("</b></li>");
        }
        html.Append("<li><span class=\"sw k6\"></span>").Append(E(otherName)).Append(" <b>").Append(E(DiskSize.Text(rest))).Append("</b></li>");
        if (!folder) { html.Append("<li><span class=\"sw kf\"></span>Free <b>").Append(E(DiskSize.Text(scan.DriveFree))).Append("</b></li>"); }
        html.Append("</ul>");
        html.Append("<p class=\"note\" style=\"margin-top:14px\">").Append(E("The percentages in the lists below are shares of the " + (folder ? "folder's size" : "used space") + ", " + DiskSize.Text(used) + ".")).Append("</p>");

        html.Append("<div class=\"cols\" style=\"margin-top:8px\"><div><h3>Largest ").Append(E(where)).Append("</h3><table>");
        var top = parts.Take(TopFolders).ToList();
        var folderScale = top.Select(n => n.Allocated).DefaultIfEmpty(0).Max();
        foreach (var part in top)
        {
            html.Append("<tr><td class=\"nm\" title=\"").Append(E(part.Path)).Append("\">").Append(E(part.Name))
                .Append(part.Note != null ? "<span class=\"tag\">" + E(part.Note) + "</span>" : "").Append("</td><td class=\"n\">")
                .Append(E(DiskSize.Text(part.Allocated))).Append("</td><td>").Append(Bar(part.Allocated, used, folderScale)).Append("</td></tr>");
        }
        if (top.Count == 0) { html.Append("<tr><td class=\"muted\">No folders were read.</td></tr>"); }
        html.Append("</table></div><div><h3>Largest files</h3><table>");
        var fileScale = scan.Largest.Select(f => f.Allocated).DefaultIfEmpty(0).Max();
        foreach (var file in scan.Largest.Take(TopFolders))
        {
            html.Append("<tr><td class=\"nm\" title=\"").Append(E(file.Path)).Append("\">").Append(E(file.Name)).Append("</td><td class=\"n\">")
                .Append(E(DiskSize.Text(file.Allocated))).Append("</td><td>").Append(Bar(file.Allocated, used, fileScale)).Append("</td></tr>");
        }
        if (scan.Largest.Count == 0) { html.Append("<tr><td class=\"muted\">No files were read.</td></tr>"); }
        html.Append("</table></div></div></section>\r\n");
    }

    /// <summary>The folders at the top of the drive and the files right on it, as File Explorer and TreeSize show them, the largest first.</summary>
    private static List<Part> TopLevel(DiskScan scan)
    {
        var parts = scan.Root.Folders.Where(f => f.SizeKnown && f.Allocated > 0)
            .Select(f => new Part { Name = f.Name, Path = f.Path, Allocated = f.Allocated, Note = Note(f) }).ToList();
        if (scan.Root.OwnFilesAllocated > 0)
        {
            parts.Add(new Part
            {
                Name = "Files in " + scan.Root.Path.TrimEnd('\\'),
                Path = Words.Count(scan.Root.OwnFileCount, "file") + (scan.IsFolder ? " right in this folder" : " right on the drive, such as the page file"),
                Allocated = scan.Root.OwnFilesAllocated,
            });
        }
        return parts.OrderByDescending(p => p.Allocated).ToList();
    }

    /// <summary>
    /// The folders that hold the space, as deep as it is held: a folder most of whose space sits in
    /// its folders makes way for them, so the list names C:\Users\…\AppData\Local\Cache rather than
    /// C:\Users. The folders listed never contain each other.
    /// </summary>
    internal static List<DiskNode> LargestFolders(DiskScan scan, long used)
    {
        var result = new List<DiskNode>();
        // A lower floor than the tree's: the list should fill up on a drive with many smaller folders too.
        var minimum = (long)(used * SmallShare / 5);
        var queue = new List<DiskNode>(scan.Root.Folders.Where(f => f.SizeKnown && f.Allocated > minimum));
        while (queue.Count > 0 && result.Count < TopFolders)
        {
            var node = queue.OrderByDescending(n => n.Allocated).First();
            queue.Remove(node);
            var open = node.Access is DiskAccess.Open or DiskAccess.Partial;
            var inFolders = node.Folders.Where(f => f.SizeKnown).Sum(f => f.Allocated);
            var biggest = node.Folders.Where(f => f.SizeKnown).Select(f => f.Allocated).DefaultIfEmpty(0).Max();
            if (open && node.Allocated > 0 && inFolders * 2 > node.Allocated && biggest * 4 > node.Allocated)
            {
                queue.AddRange(node.Folders.Where(f => f.SizeKnown && f.Allocated > minimum));
                continue;
            }
            result.Add(node);
        }
        return result;
    }

    // --- Folders ------------------------------------------------------------------------------------

    private static void Folders(StringBuilder html, DiskScan scan, long used, DiskKeptFiles kept)
    {
        html.Append("<section class=\"panel\" id=\"folders\"><h2>Where the space sits</h2><p class=\"note\">The folders that hold the most space, as deep as it is held: a folder whose space sits mostly in one of its folders makes way for that folder.</p><table>");
        var deep = LargestFolders(scan, used);
        var deepScale = deep.Select(n => n.Allocated).DefaultIfEmpty(0).Max();
        foreach (var node in deep)
        {
            html.Append("<tr><td class=\"nm\" title=\"").Append(E(node.Path)).Append("\">").Append(E(Short(node.Path, 90))).Append(Tag(node)).Append("</td><td class=\"n\">")
                .Append(E(DiskSize.Text(node.Allocated))).Append("</td><td>").Append(Bar(node.Allocated, used, deepScale)).Append("</td></tr>");
        }
        if (deep.Count == 0) { html.Append("<tr><td class=\"muted\">No folders were read.</td></tr>"); }
        html.Append("</table><h2 style=\"margin-top:20px\">Folder tree</h2><p class=\"note\">The largest first, ")
            .Append(TreeDepth.ToString(CultureInfo.InvariantCulture)).Append(" levels deep. Smaller folders are counted in each folder's \"other\" line. Share is of the used space.</p>")
            .Append("<div class=\"tree\"><div class=\"row head\"><span>Folder</span><span class=\"n\">Size</span><span class=\"sh\">Share</span><span class=\"n\">Files</span></div>\r\n");
        Tree(html, scan.Root, 0, used, kept);
        html.Append("</div></section>\r\n");
    }

    private static void Tree(StringBuilder html, DiskNode node, int depth, long used, DiskKeptFiles kept)
    {
        var minimum = (long)(used * SmallShare);
        var children = depth < TreeDepth && node.Access is DiskAccess.Open or DiskAccess.Partial
            ? node.Folders.Where(f => f.Allocated >= minimum && f.Allocated > 0 || f.Access == DiskAccess.Closed && (!f.SizeKnown || f.MeasuredInPart)).Take(ChildrenShown).ToList()
            : new List<DiskNode>();
        var css = "d" + Math.Min(depth, 3).ToString(CultureInfo.InvariantCulture);
        if (children.Count == 0 && (depth >= TreeDepth || node.OwnFileCount == 0 || kept.In(node).Count == 0))
        {
            Row(html, node, "row leaf " + css, used);
            return;
        }
        html.Append(depth <= 1 ? "<details open>" : "<details>").Append("<summary>");
        Row(html, node, "row " + css, used);
        html.Append("</summary>");
        foreach (var child in children) { Tree(html, child, depth + 1, used, kept); }
        var inner = "row leaf muted d" + Math.Min(depth + 1, 3).ToString(CultureInfo.InvariantCulture);
        var others = node.Folders.Except(children).ToList();
        if (others.Count > 0)
        {
            var size = others.Where(f => f.SizeKnown).Sum(f => f.Allocated);
            html.Append("<div class=\"").Append(inner).Append("\"><span class=\"name\">").Append(E("Other: " + Words.Count(others.Count, "folder"))).Append("</span><span class=\"n\">")
                .Append(E(DiskSize.Text(size))).Append("</span><span class=\"sh\">").Append(Bar(size, used)).Append("</span><span class=\"n\">")
                .Append(E(others.Sum(f => f.FileCount).ToString("N0", CultureInfo.InvariantCulture))).Append("</span></div>");
        }
        if (node.OwnFileCount > 0) { OwnFiles(html, node, depth + 1, used, kept); }
        html.Append("</details>\r\n");
    }

    /// <summary>
    /// A folder's own files as one line, which opens to the largest of them (the files the scan
    /// kept for Largest files) and the rest as one line.
    /// </summary>
    private static void OwnFiles(StringBuilder html, DiskNode node, int depth, long used, DiskKeptFiles kept)
    {
        var css = "d" + Math.Min(depth, 3).ToString(CultureInfo.InvariantCulture);
        var files = kept.In(node).Where(f => f.Allocated > 0).ToList();
        string Line(string cls, string name, long bytes, string count, string title = "") =>
            "<div class=\"" + cls + "\"><span class=\"name\"" + (title.Length > 0 ? " title=\"" + E(title) + "\"" : "") + ">" + name + "</span><span class=\"n\">" + E(DiskSize.Text(bytes))
            + "</span><span class=\"sh\">" + Bar(bytes, used) + "</span><span class=\"n\">" + E(count) + "</span></div>";
        var head = E(Words.Count(node.OwnFileCount, "file") + " in this folder");
        var total = node.OwnFileCount.ToString("N0", CultureInfo.InvariantCulture);
        if (files.Count == 0)
        {
            html.Append(Line("row leaf muted " + css, head, node.OwnFilesAllocated, total));
            return;
        }
        html.Append("<details><summary>").Append(Line("row muted " + css, head, node.OwnFilesAllocated, total)).Append("</summary>");
        var inner = "row leaf d" + Math.Min(depth + 1, 3).ToString(CultureInfo.InvariantCulture);
        foreach (var file in files)
        {
            var name = E(file.Name) + (file.OfWindows ? "<span class=\"tag\">part of Windows, do not delete</span>" : "");
            html.Append(Line(inner, name, file.Allocated, "1", file.Path));
        }
        var restBytes = node.OwnFilesAllocated - files.Sum(f => f.Allocated);
        var restCount = node.OwnFileCount - files.Count;
        if (restCount > 0 && restBytes > 0) { html.Append(Line(inner + " muted", E(Words.Count(restCount, "smaller file")), restBytes, restCount.ToString("N0", CultureInfo.InvariantCulture))); }
        html.Append("</details>");
    }

    private static void Row(StringBuilder html, DiskNode node, string css, long used)
    {
        html.Append("<div class=\"").Append(css).Append("\"><span class=\"name\" title=\"").Append(E(node.Path)).Append("\">").Append(E(node.Name)).Append(Tag(node))
            .Append("</span><span class=\"n\">").Append(E(node.SizeKnown ? DiskSize.Text(node.Allocated) : "unknown")).Append("</span><span class=\"sh\">")
            .Append(node.SizeKnown ? Bar(node.Allocated, used) : "").Append("</span><span class=\"n\">")
            .Append(E(node.SizeKnown ? node.FileCount.ToString("N0", CultureInfo.InvariantCulture) : "")).Append("</span></div>");
    }

    // --- Largest files ------------------------------------------------------------------------------

    private static void Files(StringBuilder html, DiskScan scan)
    {
        html.Append("<section class=\"panel\" id=\"files\"><h2>Largest files</h2><p class=\"note\">Grouped by folder, the folder with the largest file first. Hover a folder for its full path.</p>");
        if (scan.Largest.Count == 0)
        {
            html.Append("<p class=\"muted\">No files were read.</p></section>\r\n");
            return;
        }
        FileGroups(html, scan.Largest.Take(FilesShown));
        var more = scan.Largest.Skip(FilesShown).Take(FilesMore).ToList();
        if (more.Count > 0)
        {
            html.Append("<details class=\"more\"><summary>").Append(E("Show " + Words.Count(more.Count, "more file", "more files"))).Append("</summary>");
            FileGroups(html, more);
            html.Append("</details>");
        }
        html.Append("</section>\r\n");
    }

    private static void FileGroups(StringBuilder html, IEnumerable<DiskFile> files)
    {
        html.Append("<table><tr><th>File</th><th class=\"n\">Size</th><th class=\"n\">File size</th></tr>");
        foreach (var group in files.GroupBy(f => f.Folder, StringComparer.OrdinalIgnoreCase))
        {
            html.Append("<tr class=\"group\"><td colspan=\"3\" class=\"nm\" title=\"").Append(E(group.Key)).Append("\">").Append(E(Short(group.Key, 90))).Append("</td></tr>");
            foreach (var file in group)
            {
                html.Append("<tr><td class=\"nm\" title=\"").Append(E(file.Path)).Append("\">").Append(E(file.Name)).Append("</td><td class=\"n\">")
                    .Append(E(DiskSize.Text(file.Allocated))).Append("</td><td class=\"n muted\">").Append(E(DiskSize.Text(file.Length))).Append("</td></tr>");
            }
        }
        html.Append("</table>");
    }

    // --- File types ---------------------------------------------------------------------------------

    private static void Types(StringBuilder html, DiskScan scan, long used)
    {
        html.Append("<section class=\"panel\" id=\"types\"><h2>File types</h2><p class=\"note\">Every file the scan read, by extension. Share is of the used space.</p>")
            .Append("<table><tr><th>Type</th><th class=\"n\">Files</th><th class=\"n\">Size</th><th>Share</th></tr>");
        foreach (var type in scan.Types.Take(TypesShown))
        {
            html.Append("<tr><td>").Append(E(type.Extension.Length == 0 ? "(no extension)" : type.Extension)).Append("</td><td class=\"n\">")
                .Append(type.Count.ToString("N0", CultureInfo.InvariantCulture)).Append("</td><td class=\"n\">").Append(E(DiskSize.Text(type.Allocated)))
                .Append("</td><td>").Append(Bar(type.Allocated, used)).Append("</td></tr>");
        }
        var rest = scan.Types.Skip(TypesShown).ToList();
        if (rest.Count > 0)
        {
            var size = rest.Sum(t => t.Allocated);
            html.Append("<tr class=\"muted\"><td>").Append(E("Other: " + Words.Count(rest.Count, "type"))).Append("</td><td class=\"n\">")
                .Append(rest.Sum(t => t.Count).ToString("N0", CultureInfo.InvariantCulture)).Append("</td><td class=\"n\">").Append(E(DiskSize.Text(size)))
                .Append("</td><td>").Append(Bar(size, used)).Append("</td></tr>");
        }
        if (scan.Types.Count == 0) { html.Append("<tr><td colspan=\"4\" class=\"muted\">No files were read.</td></tr>"); }
        html.Append("</table></section>\r\n");
    }

    // --- Map ----------------------------------------------------------------------------------------

    private const double MapWidth = 1000;
    private const double MapHeight = 520;

    private static void Map(StringBuilder html, DiskScan scan)
    {
        var top0 = scan.IsFolder ? "in this folder" : "at the top of the drive";
        html.Append("<section class=\"panel\" id=\"map\"><h2>Map</h2><p class=\"note\">Each block is a folder ").Append(E(top0)).Append(", its area in proportion to its size, with its largest folders inside. Hover a block for its name and size.</p>");
        var tops = scan.Root.Folders.Where(f => f.SizeKnown && f.Allocated > 0).Take(12).ToList();
        if (tops.Count == 0)
        {
            html.Append("<p class=\"muted\">No folders were read.</p></section>\r\n");
            return;
        }
        html.Append("<svg class=\"map\" viewBox=\"0 0 1000 520\" role=\"img\" aria-label=\"").Append(E("Map of the folders " + top0)).Append("\" xmlns=\"http://www.w3.org/2000/svg\">");
        var rects = Treemap.Layout(tops.Select(t => (double)t.Allocated).ToList(), new Rect(0, 0, MapWidth, MapHeight));
        for (var i = 0; i < tops.Count && i < rects.Count; i++)
        {
            var top = tops[i];
            var r = rects[i];
            var colour = "k" + Math.Min(i, Colours).ToString(CultureInfo.InvariantCulture);
            var nested = r.Width >= 70 && r.Height >= 60;
            Tile(html, r, colour, nested ? top.Name + " · " + DiskSize.Text(top.Allocated) : top.Name, top.Path, top.Allocated, "", sizeLine: !nested);
            if (!nested) { continue; }
            // Its largest folders inside, below the block's name.
            var inner = new Rect(r.X + 4, r.Y + 24, Math.Max(0, r.Width - 8), Math.Max(0, r.Height - 28));
            var kids = top.Access is DiskAccess.Open or DiskAccess.Partial
                ? top.Folders.Where(f => f.SizeKnown && f.Allocated > 0).Take(8).ToList()
                : new List<DiskNode>();
            var rest = top.Allocated - kids.Sum(k => k.Allocated);
            var sizes = kids.Select(k => (double)k.Allocated).ToList();
            if (rest > 0) { sizes.Add(rest); }
            var kidRects = Treemap.Layout(sizes, inner);
            for (var j = 0; j < kids.Count && j < kidRects.Count; j++)
            {
                Tile(html, kidRects[j], colour + " sub", kids[j].Name, kids[j].Path, kids[j].Allocated, " t2");
            }
        }
        html.Append("</svg></section>\r\n");
    }

    private static void Tile(StringBuilder html, Rect r, string css, string name, string path, long bytes, string text, bool sizeLine = true)
    {
        if (r.Width < 1 || r.Height < 1) { return; }
        html.Append("<g><title>").Append(E(path + " · " + DiskSize.Text(bytes))).Append("</title><rect class=\"").Append(css).Append("\" x=\"").Append(N(r.X)).Append("\" y=\"").Append(N(r.Y))
            .Append("\" width=\"").Append(N(r.Width)).Append("\" height=\"").Append(N(r.Height)).Append("\" rx=\"3\"/>");
        if (r.Width > 64 && r.Height > 20)
        {
            var max = (int)(r.Width / 7.5);
            var label = name.Length > max ? name.Substring(0, Math.Max(1, max - 1)) + "…" : name;
            html.Append("<text class=\"").Append(text.Trim()).Append("\" x=\"").Append(N(r.X + 6)).Append("\" y=\"").Append(N(r.Y + 16)).Append("\">").Append(E(label)).Append("</text>");
            if (sizeLine && r.Height > 38)
            {
                html.Append("<text class=\"t2\" x=\"").Append(N(r.X + 6)).Append("\" y=\"").Append(N(r.Y + 31)).Append("\">").Append(E(DiskSize.Text(bytes))).Append("</text>");
            }
        }
        html.Append("</g>");
    }

    // --- Coverage -----------------------------------------------------------------------------------

    /// <summary>"Scan complete · 3 folders shown by size only" and the like.</summary>
    internal static string CoverageLine(DiskScan scan, bool measuring = false)
    {
        var parts = new List<string> { measuring ? "Scan complete, sizes of folders you cannot open still being measured" : "Scan complete" };
        if (scan.Closed.Count > 0) { parts.Add(Words.Count(scan.Closed.Count, "folder") + " shown by size only"); }
        if (scan.Links > 0) { parts.Add(Words.Count(scan.Links, "link") + " not followed"); }
        if (scan.PartialFolders > 0) { parts.Add(Words.Count(scan.PartialFolders, "folder") + " read in part"); }
        return string.Join(" · ", parts);
    }

    /// <summary>The overview's word below the number of files: "files read", and the files only counted when there are any.</summary>
    internal static string FilesWords(DiskScan scan)
        => scan.CountedFiles > 0
            ? "files read; " + scan.CountedFiles.ToString("N0", CultureInfo.InvariantCulture) + " more counted by the service in folders you cannot open"
            : "files read";

    /// <summary>What the service measured of the closed folders, in full, in part, or not.</summary>
    internal static string MeasuredWords(DiskScan scan, bool measuring)
    {
        var closed = scan.Closed.Count;
        var full = scan.Closed.Count(c => c.Measured && !c.MeasuredInPart);
        var inPart = scan.Closed.Count(c => c.Measured && c.MeasuredInPart && !c.ZeroInPart);
        var unknown = scan.Closed.Count(c => !c.SizeKnown);
        if (full == closed) { return "the service measured all of them."; }
        if (unknown == closed && !measuring) { return "their size is unknown" + (scan.ServiceNote != null ? " (" + scan.ServiceNote + ")." : "."); }
        var parts = new List<string>();
        if (full > 0) { parts.Add(full.ToString(CultureInfo.InvariantCulture) + " in full"); }
        if (inPart > 0) { parts.Add(inPart.ToString(CultureInfo.InvariantCulture) + " in part only (their size is at least what is shown)"); }
        var said = parts.Count > 0 ? "the service measured " + string.Join(" and ", parts) + "; " : "";
        return said + Words.Count(unknown, "folder") + (unknown == 1 ? " has" : " have") + " no known size" + (measuring ? " yet: the service was still measuring when this page was made." : ".");
    }

    private static void Coverage(StringBuilder html, DiskScan scan, bool measuring)
    {
        // Orange only when part of the space is unknown; a scan that read or measured everything is calm.
        var calm = !measuring && scan.NotReadInFull == 0;
        html.Append("<details class=\"coverage").Append(calm ? " calm" : "").Append("\" id=\"coverage\"><summary>").Append(E(CoverageLine(scan, measuring))).Append("</summary>");
        var lines = new List<string>
        {
            Words.Count(scan.Files, "file") + " in " + Words.Count(scan.FolderCount, "folder") + " read with your own rights.",
        };
        if (scan.CountedFiles > 0)
        {
            lines.Add(Words.Count(scan.CountedFiles, "more file") + " counted by the service in folders you cannot open: they are in the folders' numbers, never read, and not in Largest files or File types.");
        }
        if (scan.Closed.Count > 0)
        {
            lines.Add(Words.Count(scan.Closed.Count, "folder") + " you cannot open, such as other people's profiles, are shown by name and size only, never with what is in them; "
                + MeasuredWords(scan, measuring));
        }
        if (scan.Links > 0) { lines.Add(Words.Count(scan.Links, "link") + " to other places were not followed, so nothing is counted twice."); }
        if (scan.PartialFolders > 0) { lines.Add(Words.Count(scan.PartialFolders, "folder") + " could be read in part only."); }
        if (scan.IsFolder) { lines.Add("Only " + scan.Root.Path + " was scanned, not the whole drive."); }
        else if (scan.NotReached > 0) { lines.Add(DiskAnalyzerView.NotReachedText(scan)); }
        lines.Add("Sizes are the space files take on the drive (size on disk); the file size column of Largest files is their length.");
        html.Append("<ul>");
        foreach (var line in lines) { html.Append("<li>").Append(E(line)).Append("</li>"); }
        html.Append("</ul></details>\r\n");
    }

    // --- Parts --------------------------------------------------------------------------------------

    /// <summary>The short note beside a folder that was not read in full; null for a folder that was.</summary>
    internal static string Note(DiskNode node) => node.Access switch
    {
        DiskAccess.Closed when node.ZeroInPart => "size unknown, measured in part",
        DiskAccess.Closed when node.Measured && node.MeasuredInPart => "size only, in part",
        DiskAccess.Closed when node.Measured => "size only",
        DiskAccess.Closed => "no access, size unknown",
        DiskAccess.Link => "link, not followed",
        DiskAccess.Partial => "read in part",
        _ => null,
    };

    private static string Tag(DiskNode node) => Note(node) is string note ? "<span class=\"tag\">" + E(note) + "</span>" : "";

    /// <summary>A long path with its middle left out: "C:\Users\…\Local\Cache".</summary>
    internal static string Short(string path, int max)
    {
        if (string.IsNullOrEmpty(path) || path.Length <= max) { return path; }
        var parts = path.Split('\\');
        if (parts.Length < 4) { return "…" + path.Substring(path.Length - max + 1); }
        var head = parts[0] + "\\" + parts[1];
        var tail = parts[parts.Length - 1];
        for (var i = parts.Length - 2; i > 1; i--)
        {
            var longer = parts[i] + "\\" + tail;
            if (head.Length + 3 + longer.Length > max) { break; }
            tail = longer;
        }
        var text = head + "\\…\\" + tail;
        return text.Length <= max ? text : "…" + tail.Substring(Math.Max(0, tail.Length - max + 1));
    }

    /// <summary>The share of the whole in words and a bar; the bar measures against the scale when one is given (a list's largest item).</summary>
    private static string Bar(long part, long whole, long scale = 0) =>
        "<span class=\"sh\"><span class=\"pct\">" + E(DiskSize.Share(part, whole)) + "</span><span class=\"bar\"><i style=\"width:"
        + Percent(part, scale > 0 ? scale : whole) + "%\"></i></span></span>";

    private static string Percent(long part, long whole) => (DiskSize.Fraction(part, whole) * 100).ToString("0.##", CultureInfo.InvariantCulture);

    private static string N(double value) => value.ToString("0.#", CultureInfo.InvariantCulture);

    private static string E(string text) => HtmlReport.E(text);
}

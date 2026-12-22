using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using EndpointToolbelt.App.Core;
using EndpointToolbelt.Platform;

namespace EndpointToolbelt.App.Ui;

/// <summary>A drive or folder in the list of what to scan: "Windows (C:)", "Documents · C:\Users\…\Documents".</summary>
internal sealed class DiskDriveItem
{
    /// <summary>The path to scan, and the text the box shows: "C:\" for a drive.</summary>
    public string Root { get; set; }
    public string Label { get; set; }
    public long Total { get; set; }
    public long Free { get; set; }
    public bool IsFolder { get; set; }

    /// <summary>The name screen readers say for the entry in the list: what it shows, not the type.</summary>
    public override string ToString() => Label;
}

/// <summary>
/// A list on screen that is brought into a new order by moving rows, so the view keeps the rows it
/// shows (and which is open and chosen); a large change is made in one go.
/// </summary>
internal class DiskMovingList<T> : ObservableCollection<T>
    where T : class
{
    /// <summary>Moves beyond this many: the list is given anew in one go, which is cheaper for the view than many moves.</summary>
    internal const int MostMoves = 32;

    public DiskMovingList(IEnumerable<T> rows) : base(rows) { }

    /// <summary>
    /// Brings the list to <paramref name="rows"/>, in that order; false when it was so already. The
    /// rows that keep their order among themselves (the longest such run) stay where they are; only
    /// the others move, each to just after the row it follows in the new order, so one row that
    /// climbs from the bottom to the top is one move.
    /// </summary>
    public bool Sync(IList<T> rows)
    {
        if (Count == rows.Count && this.SequenceEqual(rows)) { return false; }
        var wanted = new HashSet<T>(rows);
        var current = new Dictionary<T, int>();
        for (var i = 0; i < Count; i++) { current[this[i]] = i; }
        var gone = current.Keys.Count(r => !wanted.Contains(r));
        var stay = Staying(rows, current);
        if (gone + rows.Count - stay.Count > MostMoves)
        {
            Items.Clear();
            foreach (var row in rows) { Items.Add(row); }
            OnPropertyChanged(new PropertyChangedEventArgs(nameof(Count)));
            OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
            OnCollectionChanged(new System.Collections.Specialized.NotifyCollectionChangedEventArgs(System.Collections.Specialized.NotifyCollectionChangedAction.Reset));
            return true;
        }
        for (var i = Count - 1; i >= 0; i--)
        {
            if (!wanted.Contains(this[i])) { RemoveAt(i); }
        }
        for (var t = 0; t < rows.Count; t++)
        {
            var row = rows[t];
            if (stay.Contains(row)) { continue; }
            // Just after the row it follows in the new order (that one is in its place already).
            var after = t == 0 ? -1 : IndexOf(rows[t - 1]);
            var at = IndexOf(row);
            if (at < 0) { Insert(after + 1, row); }
            else if (at <= after) { if (at != after) { Move(at, after); } }
            else if (at != after + 1) { Move(at, after + 1); }
        }
        return true;
    }

    // The rows of the new order whose places in the list now rise along it: the longest such run stays put.
    private static HashSet<T> Staying(IList<T> rows, Dictionary<T, int> current)
    {
        var tails = new List<int>();
        var tailRow = new List<int>();
        var previous = new int[rows.Count];
        for (var t = 0; t < rows.Count; t++)
        {
            previous[t] = -1;
            if (!current.TryGetValue(rows[t], out var place)) { continue; }
            int low = 0, high = tails.Count;
            while (low < high)
            {
                var middle = (low + high) / 2;
                if (tails[middle] < place) { low = middle + 1; } else { high = middle; }
            }
            if (low > 0) { previous[t] = tailRow[low - 1]; }
            if (low == tails.Count) { tails.Add(place); tailRow.Add(t); }
            else { tails[low] = place; tailRow[low] = t; }
        }
        var stay = new HashSet<T>();
        for (var t = tailRow.Count == 0 ? -1 : tailRow[tailRow.Count - 1]; t >= 0; t = previous[t]) { stay.Add(rows[t]); }
        return stay;
    }
}

/// <summary>The child rows of a tree row, brought into a new order by moving rows.</summary>
internal sealed class DiskRowList : DiskMovingList<DiskRow>
{
    public DiskRowList(IEnumerable<DiskRow> rows) : base(rows) { }
}

/// <summary>
/// One row of the folder tree; its child rows are made when it is first shown. While the scan runs
/// the row is live: it shows the size counted so far, its folders the largest first as they are now,
/// and that it is still counting; when the scan is done the same row shows the scan's result.
/// </summary>
internal sealed class DiskRow : INotifyPropertyChanged
{
    private long _capacity;
    private bool _live;
    private DiskRowList _children;
    private bool _expanded;
    private bool _selected;
    private long _shownSize = -1;
    private bool _shownCounting;
    private DiskAccess _shownAccess;

    internal static readonly Geometry FolderShape = Shape("M1.5,3.5 H6 L7.5,5 H14.5 V13 H1.5 Z");
    internal static readonly Geometry FileShape = Shape("M3.5,1.5 H9.5 L12.5,4.5 V14.5 H3.5 Z M9.5,1.5 V4.5 H12.5");
    internal static readonly Geometry LockShape = Shape("M4,7 H12 V14 H4 Z M5.5,7 V5 A2.5,2.5 0 0 1 10.5,5 V7");
    internal static readonly Geometry LinkShape = Shape("M6.5,9.5 L9.5,6.5 M7,4.5 L8.5,3 A2.5,2.5 0 0 1 12.5,7 L11,8.5 M9,11.5 L7.5,13 A2.5,2.5 0 0 1 3.5,9 L5,7.5");

    private static Geometry Shape(string data)
    {
        var shape = Geometry.Parse(data);
        shape.Freeze();
        return shape;
    }

    public DiskRow(DiskNode node, long capacity, DiskRow parent, bool live = false)
    {
        Node = node;
        Parent = parent;
        _capacity = capacity;
        _live = live;
    }

    /// <summary>A row for the files directly in a folder.</summary>
    public DiskRow(DiskNode folder, long capacity, DiskRow parent, bool files, bool live = false)
        : this(folder, capacity, parent, live)
    {
        IsFiles = files;
    }

    /// <summary>A row below a folder's files row: one of the largest files, or (<paramref name="file"/> null) the folder's other files together.</summary>
    private DiskRow(DiskRow filesRow, long capacity, DiskFile file, long restCount, long restBytes)
        : this(filesRow.Node, capacity, filesRow, false)
    {
        IsFiles = true;
        File = file;
        _restCount = restCount;
        _restBytes = restBytes;
    }

    private readonly long _restCount;
    private readonly long _restBytes;

    public DiskNode Node { get; }
    public DiskRow Parent { get; }
    public bool IsFiles { get; }

    /// <summary>The file of a row below a files row; null for any other row.</summary>
    public DiskFile File { get; }

    /// <summary>The row below a files row that stands for the folder's other, smaller files.</summary>
    public bool IsRest => IsFiles && File == null && Parent != null && Parent.IsFiles;

    /// <summary>A row below a files row (a file, or the other files).</summary>
    private bool InFiles => File != null || IsRest;

    /// <summary>
    /// The scan's largest files by folder, set on the top row when the scan is done: a folder's
    /// files row then opens to show them.
    /// </summary>
    internal DiskKeptFiles Kept { get; set; }

    private DiskKeptFiles KeptFiles
    {
        get
        {
            var top = this;
            while (top.Parent != null) { top = top.Parent; }
            return top.Kept;
        }
    }

    /// <summary>The bytes the row stands for.</summary>
    internal long Bytes => File != null ? File.Allocated : IsRest ? _restBytes : IsFiles ? Node.OwnFilesAllocated : Node.Allocated;

    /// <summary>The row's share in percent of what the shares are against (the used space, or the scanned folder); empty while the scan runs or when the size is unknown.</summary>
    public string ShareText => _live || (!IsFiles && !Node.SizeKnown) ? "" : DiskSize.Share(Bytes, _capacity);

    /// <summary>The scan still runs: the row shows the sizes counted so far.</summary>
    public bool IsLive => _live;

    /// <summary>The folder's size still grows: the scan has not read all of it yet.</summary>
    public bool Counting => _live && !IsFiles && Node.Access is DiskAccess.Open or DiskAccess.Partial && !Node.Finished;

    public string Name => File != null ? File.Name : IsRest ? Words.Count(_restCount, "smaller file") : IsFiles ? Words.Count(Node.OwnFileCount, "file") + " in this folder" : Node.Name;
    public string SizeText => InFiles || IsFiles ? DiskSize.Text(Bytes) : Node.SizeKnown ? DiskSize.Text(Node.Allocated) : "unknown";
    public string Note => File != null ? (File.OfWindows ? "part of Windows" : null) : IsFiles ? null : DiskReport.Note(Node);
    /// <summary>The row's icon in a 16 x 16 box: a folder, a file, a lock or a link. Its colours come from the theme (see <see cref="IconKind"/>).</summary>
    public Geometry Icon => IconKind switch
    {
        "Files" => FileShape,
        "Closed" => LockShape,
        "Link" => LinkShape,
        _ => FolderShape,
    };

    /// <summary>What the icon shows, for the theme's colours: Folder (filled, with an edge), or Files, Closed and Link (an outline).</summary>
    public string IconKind => IsFiles ? "Files" : Node.Access == DiskAccess.Closed ? "Closed" : Node.Access == DiskAccess.Link ? "Link" : "Folder";

    /// <summary>The size is shown muted: unknown, or still growing.</summary>
    public bool SizeMuted => (!IsFiles && !Node.SizeKnown) || Counting;
    public FontWeight Weight => Parent == null ? FontWeights.SemiBold : FontWeights.Normal;

    public string ToolTip => File != null ? File.Path + (File.OfWindows ? Environment.NewLine + WindowsFileText : "")
        : IsFiles ? Node.Path : Node.Access switch
    {
        DiskAccess.Closed when Node.ZeroInPart => Node.Path + Environment.NewLine + "You cannot open this folder. The service could measure only part of it and counted nothing, so its size is unknown.",
        DiskAccess.Closed when Node.Measured => Node.Path + Environment.NewLine + "You cannot open this folder. Its size was measured" + (Node.MeasuredInPart ? " in part only, so it is at least this" : "") + "; what is in it is not shown.",
        DiskAccess.Closed => Node.Path + Environment.NewLine + "You cannot open this folder, and its size could not be measured.",
        DiskAccess.Link => Node.Path + Environment.NewLine + "A link to another place. It is not followed, so nothing is counted twice.",
        DiskAccess.Partial => Node.Path + Environment.NewLine + "Part of this folder could not be read.",
        _ when Counting => Node.Path + Environment.NewLine + Words.Count(Node.FileCount, "file") + " so far. Still counting.",
        _ when _live => Node.Path + Environment.NewLine + Words.Count(Node.FileCount, "file") + ".",
        _ => Node.Path + Environment.NewLine + FilesText(Node) + ", " + DiskSize.Share(Node.Allocated, _capacity) + (InFolderScan ? " of the scanned folder" : " of the used space"),
    };

    /// <summary>Said of a file that belongs to Windows itself.</summary>
    internal const string WindowsFileText = "Part of Windows: do not delete it yourself. Windows sizes it and cleans it up.";

    /// <summary>"12 files" when every file was read; "12 files read, 80 counted by the service" when closed folders below were counted only.</summary>
    internal static string FilesText(DiskNode node)
        => node.CountedFiles > 0
            ? Words.Count(Math.Max(0, node.FileCount - node.CountedFiles), "file") + " read, " + node.CountedFiles.ToString("N0", CultureInfo.InvariantCulture) + " counted by the service in folders you cannot open"
            : Words.Count(node.FileCount, "file");

    /// <summary>The rows are of one folder's scan, not of a whole drive's.</summary>
    private bool InFolderScan
    {
        get
        {
            var top = this;
            while (top.Parent != null) { top = top.Parent; }
            return top.Node.Path.Length > 3;
        }
    }

    public string AccessibleName => Name + ", " + SizeText + (Note != null ? ", " + Note : "") + (Counting ? ", still counting" : "");

    /// <summary>The folders below, the largest first, then the folder's own files as one row.</summary>
    public DiskRowList Children => _children ??= new DiskRowList(Build());

    /// <summary>The rows made so far below this one (the rows shown or about to be), for the view and tests.</summary>
    internal IReadOnlyList<DiskRow> MadeChildren => _children;

    // The rows of the folders below; a row that was made before is kept, with whether it is open and chosen.
    private List<DiskRow> Build()
    {
        var rows = new List<DiskRow>();
        if (InFiles) { return rows; }
        if (IsFiles) { return BuildFiles(); }
        if (Node.Access is not (DiskAccess.Open or DiskAccess.Partial)) { return rows; }
        var kept = _children?.Where(r => !r.IsFiles).ToDictionary(r => r.Node);
        // While the scan runs the folders are in the order they were found: the rows take the order of their sizes now.
        IEnumerable<DiskNode> folders = Node.Folders;
        if (_live)
        {
            // The sizes are read once (they keep growing), then sorted as the scan sorts at its end.
            var now = folders.Select(f => (Node: f, Size: f.Allocated)).ToList();
            now.Sort((a, b) =>
            {
                var bySize = b.Size.CompareTo(a.Size);
                return bySize != 0 ? bySize : StringComparer.OrdinalIgnoreCase.Compare(a.Node.Name, b.Node.Name);
            });
            folders = now.Select(f => f.Node);
        }
        foreach (var folder in folders)
        {
            rows.Add(kept != null && kept.TryGetValue(folder, out var row) ? row : new DiskRow(folder, _capacity, this, _live));
        }
        // The files row once the folder's own list is read (its own files are then all known), in its
        // place by size among the folders: before the first folder that is smaller.
        if (Node.OwnFileCount > 0 && (!_live || Node.Listed))
        {
            var files = _children?.FirstOrDefault(r => r.IsFiles) ?? new DiskRow(Node, _capacity, this, files: true, live: _live);
            var size = Node.OwnFilesAllocated;
            var at = rows.FindIndex(r => r.Node.Allocated < size);
            rows.Insert(at < 0 ? rows.Count : at, files);
        }
        return rows;
    }

    // The rows below a files row once the scan is done: each of the folder's files among the scan's
    // largest files, then its other files as one row. Rows made before are kept (by the file's path).
    private List<DiskRow> BuildFiles()
    {
        var rows = new List<DiskRow>();
        var kept = KeptFiles;
        if (_live || kept == null) { return rows; }
        var bytes = Node.OwnFilesAllocated;
        long count = Node.OwnFileCount;
        // Keyed by the exact path: a case-sensitive folder may hold Data.bin and data.bin side by side.
        Dictionary<string, DiskRow> before = null;
        if (_children != null)
        {
            before = new Dictionary<string, DiskRow>(StringComparer.Ordinal);
            foreach (var r in _children.Where(r => r.File != null)) { before[r.File.Path] = r; }
        }
        foreach (var file in kept.In(Node))
        {
            if (file.Allocated <= 0 || file.Allocated > bytes || count <= 0) { continue; }
            rows.Add(before != null && before.TryGetValue(file.Path, out var row) ? row : new DiskRow(this, _capacity, file, 0, 0));
            bytes -= file.Allocated;
            count--;
        }
        if (rows.Count > 0 && count > 0 && bytes > 0)
        {
            var rest = _children?.FirstOrDefault(r => r.IsRest);
            rows.Add(rest != null && rest._restCount == count && rest._restBytes == bytes ? rest : new DiskRow(this, _capacity, null, count, bytes));
        }
        return rows;
    }

    public bool IsExpanded
    {
        get => _expanded;
        set { if (_expanded != value) { _expanded = value; Changed(nameof(IsExpanded)); } }
    }

    public bool IsSelected
    {
        get => _selected;
        set { if (_selected != value) { _selected = value; Changed(nameof(IsSelected)); } }
    }

    /// <summary>
    /// Sizes changed (the scan counted more, or the service measured closed folders): the row reads
    /// again. Rows already made stay, so the folders that are open and the one that is chosen stay
    /// as they are; a new order moves the rows. While the scan runs only what changed is told to the
    /// screen, so a refresh costs little when little changed.
    /// </summary>
    public void Refresh()
    {
        if (_children != null && IsFiles)
        {
            if (!_live) { _children.Sync(Build()); }
        }
        else if (_children != null)
        {
            if (!_live || IsExpanded || Parent == null)
            {
                // Shown: in the order of the sizes now. A list in order already is left as it is (no new list per refresh).
                if (!_live || !Current(sorted: true)) { _children.Sync(Build()); }
                foreach (var row in _children) { row.Refresh(); }
            }
            else if (!Current(sorted: false))
            {
                // Closed while the scan runs: only new folders are taken in (the row then shows it can be opened); the order follows when it opens.
                _children.Sync(Build());
            }
        }
        var size = IsFiles ? Node.OwnFilesAllocated : Node.Allocated;
        var counting = Counting;
        var access = Node.Access;
        if (_live && size == _shownSize && counting == _shownCounting && access == _shownAccess) { return; }
        _shownSize = size;
        _shownCounting = counting;
        _shownAccess = access;
        Changed(nameof(Name));
        Changed(nameof(AccessibleName));
        Changed(nameof(SizeText));
        Changed(nameof(ShareText));
        Changed(nameof(Note));
        Changed(nameof(ToolTip));
        Changed(nameof(SizeMuted));
        Changed(nameof(Counting));
        Changed(nameof(Icon));
        Changed(nameof(IconKind));
    }

    // The rows made hold every folder found and the files row when due, and (if asked) the largest first.
    private bool Current(bool sorted)
    {
        if (IsFiles) { return true; }
        var open = Node.Access is DiskAccess.Open or DiskAccess.Partial;
        var folders = open ? Node.Folders.Count : 0;
        var files = open && Node.OwnFileCount > 0 && (!_live || Node.Listed);
        var hasFiles = false;
        foreach (var row in _children) { if (row.IsFiles) { hasFiles = true; break; } }
        if (_children.Count - (hasFiles ? 1 : 0) != folders || hasFiles != files) { return false; }
        if (!sorted) { return true; }
        var last = long.MaxValue;
        foreach (var row in _children)
        {
            var size = row.IsFiles ? Node.OwnFilesAllocated : row.Node.Allocated;
            if (size > last) { return false; }
            last = size;
        }
        return true;
    }

    /// <summary>
    /// The space the shares are against changed (the service measured closed folders of a folder
    /// scan): this row and the rows made below it show their shares against <paramref name="capacity"/>.
    /// </summary>
    public void Rebase(long capacity)
    {
        _capacity = capacity;
        // A file row's size does not change, so its share is told to the screen here.
        if (InFiles)
        {
            Changed(nameof(ShareText));
            Changed(nameof(AccessibleName));
        }
        if (_children == null) { return; }
        foreach (var row in _children) { row.Rebase(capacity); }
    }

    /// <summary>The scan is done: this row and the rows made below it show the result, against <paramref name="capacity"/>.</summary>
    public void EndLive(long capacity)
    {
        _live = false;
        _capacity = capacity;
        if (_children == null) { return; }
        foreach (var row in _children) { row.EndLive(capacity); }
    }

    public event PropertyChangedEventHandler PropertyChanged;

    private void Changed(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>
/// A row of Largest files or File types. While the scan runs a row stays the same object as long
/// as it stands for the same file or file type, and tells the screen when its numbers change.
/// </summary>
internal sealed class DiskListRow : INotifyPropertyChanged
{
    private string _sizeText;
    private string _countText;
    private string _shareText;
    private double _shareWidth;

    public string Name { get; set; }
    public string Path { get; set; }
    public string Folder { get; set; }

    /// <summary>A file type's kind in plain words ("video", "virtual disk"); null when not known.</summary>
    public string Kind { get; set; }

    /// <summary>The file's last change, "2026-12-01"; empty when unknown or for a file type.</summary>
    public string ChangedText { get; set; } = "";

    /// <summary>When the file was last changed, for sorting; null when unknown.</summary>
    public DateTime? Changed { get; set; }

    /// <summary>The file belongs to Windows itself: shown with a note that it is not for the user to delete.</summary>
    public bool OfWindows { get; set; }

    /// <summary>The note shown beside a file of Windows; null for any other row.</summary>
    public string WindowsNote => OfWindows ? "part of Windows" : null;

    /// <summary>The row's tooltip: the path, and for a file of Windows that it is not for the user to delete.</summary>
    public string ToolTip => Path + (OfWindows ? Environment.NewLine + DiskRow.WindowsFileText : "");

    /// <summary>The bytes of the row, for sorting.</summary>
    public long Bytes { get; set; }

    /// <summary>The file (a <see cref="DiskFile"/>) or the extension the row stands for.</summary>
    public object Key { get; set; }

    /// <summary>The folder shortened in the middle ("C:\…\AppData\Local"); the full path is in the row's tooltip.</summary>
    public string FolderShort => DiskText.ShortFolder(Folder);

    /// <summary>What screen readers say for the row: the name, the size, and the folder or the share.</summary>
    public string AccessibleName => Name + (Kind != null ? ", " + Kind : "") + ", " + SizeText + (Folder != null ? ", in " + Folder : "") + (OfWindows ? ", part of Windows" : "")
        + (ChangedText.Length > 0 ? ", changed " + ChangedText : "") + (ShareText != null ? ", " + CountText + " files, " + ShareText + " of " + ShareBase : "");

    /// <summary>What the share is of, for screen readers: "used space", or "the folder" after a folder scan.</summary>
    public string ShareBase { get; set; } = "used space";
    public string SizeText { get => _sizeText; set => Set(ref _sizeText, value, nameof(SizeText)); }
    public string CountText { get => _countText; set => Set(ref _countText, value, nameof(CountText)); }
    public string ShareText { get => _shareText; set => Set(ref _shareText, value, nameof(ShareText)); }
    public double ShareWidth { get => _shareWidth; set => Set(ref _shareWidth, value, nameof(ShareWidth)); }

    public event PropertyChangedEventHandler PropertyChanged;

    private void Set<T>(ref T field, T value, string name)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) { return; }
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(AccessibleName)));
    }

    /// <summary>The row of a largest file; <paramref name="kept"/> gives the row it had before, if any.</summary>
    public static DiskListRow OfFile(DiskFile file, Func<object, DiskListRow> kept) =>
        kept?.Invoke(file) ?? new DiskListRow
        {
            Key = file, Name = file.Name, Path = file.Path, Folder = file.Folder, SizeText = DiskSize.Text(file.Allocated), Bytes = file.Allocated, OfWindows = file.OfWindows,
            Kind = DiskFileType.ExtensionOf(file.Name) is { Length: > 0 } extension ? DiskText.Kind(extension) : null,
            Changed = file.WrittenUtc,
            ChangedText = file.WrittenUtc is DateTime at ? at.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : "",
        };

    /// <summary>The key of the File types row for everything the types do not hold; no file type.</summary>
    internal const string RestKey = "?rest";

    /// <summary>The last row of File types: the used space that is in no file type read (folders not read, Windows' own space).</summary>
    public static DiskListRow OfRest(long bytes, long used, Func<object, DiskListRow> kept)
    {
        var row = kept?.Invoke(RestKey) ?? new DiskListRow { Key = RestKey, Name = "Everything else", Kind = "other file types, folders you cannot open and Windows' own space" };
        row.CountText = "";
        row.Bytes = bytes;
        row.SizeText = DiskSize.Text(bytes);
        row.ShareText = DiskSize.Share(bytes, used);
        row.ShareWidth = BarWidth(bytes, used);
        return row;
    }

    // A share as a bar of at most 60 pixels; a share above 0 shows at least a sliver.
    private static double BarWidth(long part, long whole) => part <= 0 ? 0 : Math.Max(3, 60 * DiskSize.Fraction(part, whole));

    /// <summary>The row of a file type, with its numbers now against <paramref name="used"/>; <paramref name="kept"/> gives the row it had before, if any.</summary>
    public static DiskListRow OfType(DiskFileType type, long used, Func<object, DiskListRow> kept)
    {
        var key = type.Extension.ToUpperInvariant();
        var row = kept?.Invoke(key) ?? new DiskListRow { Key = key, Name = type.Extension.Length == 0 ? "(no extension)" : type.Extension, Kind = DiskText.Kind(type.Extension) };
        row.CountText = type.Count.ToString("N0", CultureInfo.InvariantCulture);
        row.Bytes = type.Allocated;
        row.SizeText = DiskSize.Text(type.Allocated);
        row.ShareText = DiskSize.Share(type.Allocated, used);
        row.ShareWidth = BarWidth(type.Allocated, used);
        return row;
    }
}

/// <summary>
/// Analyze disk space: choose a drive, scan it with the user's own rights, and see where the space
/// goes, as a folder tree, the largest files, the file types and a treemap. Folders the user
/// cannot open keep their name and get their size from the service, never their contents. The
/// view lives on a page of the main window and can move into a window of its own.
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001", Justification = "The scan's token source is disposed when the scan ends; StopScan cancels it when the window closes.")]
public partial class DiskAnalyzerView : UserControl
{
    // The light scan switch holds for the whole session, also for a view made again.
    private static readonly DiskScanPace Pace = new();

    private CancellationTokenSource _scanCancel;
    private DiskScan _scan;
    private DiskRow _rootRow;
    private DiskNode _mapFolder;
    private object _selected;
    private Button _view;
    private DiskKeptFiles _kept;

    // The file chosen in Largest files (or on the map), outlined on the map; the extension chosen in
    // File types, whose files the map shows and whose other tiles it dims. Null when none is chosen.
    private DiskFile _mapFile;
    private string _mapType;
    private bool _measuring;
    private bool _exporting;
    // Batches held during an export, each with the scan it belongs to: only that scan takes it in.
    private List<(DiskScan Scan, IReadOnlyList<DiskMeasured> Batch)> _heldBatches;
    private DispatcherTimer _measuredTimer;
    private DiskLive _live;
    private long _liveCapacity;
    private long _liveUsed;
    private bool _liveFolder;
    private DispatcherTimer _liveTimer;
    private int _liveTallies = -1;
    private readonly Stopwatch _sinceLiveMap = new();
    private DiskMovingList<DiskListRow> _fileRows;
    private DiskMovingList<DiskListRow> _typeRows;
    private string _emptyText;

    // How Largest files is sorted ("size", "name", "folder" or "changed"), and whether the largest or newest is first.
    private string _fileSort = "size";
    private bool _sortDown = true;

    // The file type Largest files shows only (from File types); null shows every file.
    private string _filesType;

    // The files Largest files was last given, before its filter and order.
    private List<DiskFile> _filesSource = new();

    private bool _ownWindow;

    /// <summary>
    /// How often the tree shows the scan's progress: twice or so a second is lively enough, and the
    /// window's own work (input, the helper's movement) always goes first.
    /// </summary>
    internal static readonly TimeSpan LiveInterval = TimeSpan.FromMilliseconds(750);

    /// <summary>The priority of the tree's refresh: behind input and layout, as the helper's own timer.</summary>
    internal const DispatcherPriority LivePriority = DispatcherPriority.Background;

    /// <summary>
    /// How often the treemap shows the running scan at most: drawing it makes every tile anew, so
    /// less often than the tree, and only while it is on screen.
    /// </summary>
    internal static readonly TimeSpan LiveMapInterval = TimeSpan.FromMilliseconds(1500);

    /// <summary>The file types shown, the largest first.</summary>
    internal const int TypesShown = 200;

    /// <summary>What the card says while the scan runs and the chosen view has nothing to show yet.</summary>
    internal const string LiveEmptyText = "Counting… The first folders and files appear here in a moment.";

    /// <summary>Added to the treemap's size line while it waits for the pointer to leave it.</summary>
    internal const string MapWaitsText = " · waits while the pointer is on the map";

    private bool _mapWaiting;

    /// <summary>The folder reader for the scan; null reads the drive itself (tests hand in a drive in memory).</summary>
    internal IDiskSource Source { get; set; }

    /// <summary>How often the tree showed the running scan, and the longest time that took, for tests.</summary>
    internal int LiveRefreshes { get; private set; }
    internal TimeSpan LongestLiveRefresh { get; private set; }

    /// <summary>How often the lists and the treemap showed the running scan, for tests.</summary>
    internal int LiveListRefreshes { get; private set; }
    internal int LiveMapDraws { get; private set; }

    /// <summary>How often the treemap was drawn anew (not counting marks restyled in place), for tests.</summary>
    internal int MapDraws { get; private set; }

    /// <summary>The list views are narrow: Largest files shows the folder below the name.</summary>
    private const double NarrowLists = 560;

    /// <summary>The view is at least this wide: the treemap goes beside the other views; back to four tabs only below <see cref="LeaveWide"/>.</summary>
    internal const double EnterWide = 1000;
    internal const double LeaveWide = 960;

    private bool _wide;

    /// <summary>The treemap shows beside the other views (the view is wide), following the folder chosen in Folders.</summary>
    internal bool WideShown => _wide;

    /// <summary>The service the view asks for the sizes of closed folders; null measures none.</summary>
    internal IServiceGateway Gateway { get; set; }

    /// <summary>The measurement goes on in the service (a run of the user's own there); the main window's tools follow it.</summary>
    internal bool MeasuringInService { get; private set; }

    /// <summary>Raised when <see cref="MeasuringInService"/> changes, on the view's thread.</summary>
    internal event EventHandler MeasuringInServiceChanged;

    private void SetMeasuringInService(bool measuring)
    {
        if (MeasuringInService == measuring) { return; }
        MeasuringInService = measuring;
        Raise(MeasuringInServiceChanged);
    }

    /// <summary>
    /// Tells the window about a change; a listener that fails is written to the error log and never
    /// ends the scan's own clean-up (the buttons, the progress) halfway.
    /// </summary>
    private void Raise(EventHandler handler)
    {
        try { handler?.Invoke(this, EventArgs.Empty); }
#pragma warning disable CA1031 // A listener's failure is logged; the view goes on.
        catch (Exception ex) when (ex is not OutOfMemoryException)
#pragma warning restore CA1031
        {
            App.LogError(ex);
        }
    }

    /// <summary>The app version, for the exported page.</summary>
    internal string Version { get; set; } = "";

    /// <summary>The view asks to move into a window of its own (or, in that window, nothing).</summary>
    public event EventHandler PopOutRequested;

    /// <summary>A scan is running.</summary>
    public bool Scanning => _scanCancel != null;

    /// <summary>The last scan ended with its results (not stopped, not failed); false while one runs.</summary>
    internal bool ScanEndedWell { get; private set; }

    /// <summary>Raised when a scan starts or ends, and when the light scan switch changes, on the view's thread (the window's mascot follows).</summary>
    internal event EventHandler ScanStateChanged;

    /// <summary>The user chose a light scan: the scan and the measurement of closed folders go easy on the PC.</summary>
    internal static bool LightScan => Pace.Light;

    public DiskAnalyzerView()
    {
        InitializeComponent();
        _emptyText = Empty.Text;
        Map.MouseLeave += OnMapLeave;
        // The running scan's tree is refreshed only while it can be seen (not on a hidden page, nor while it moves to another window).
        IsVisibleChanged += (_, _) =>
        {
            if (_liveTimer == null || _live == null) { return; }
            if (!IsVisible)
            {
                _liveTimer.Stop();
                return;
            }
            _liveTimer.Start();
            OnLiveTick();
        };
        _view = FoldersTab;
        // Wide enough for the treemap beside the other views (its own width, on the main window's page or in its own window).
        SizeChanged += (_, _) => UpdateWide();
        LightScanBox.IsChecked = Pace.Light;
        // The treemap's colours are made from the theme when it is drawn: a new theme draws it again.
        Loaded += (_, _) =>
        {
            ThemeManager.Changed -= OnThemeChanged;
            ThemeManager.Changed += OnThemeChanged;
        };
        Unloaded += (_, _) => ThemeManager.Changed -= OnThemeChanged;
        LoadDrives();
    }

    private void OnThemeChanged()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(OnThemeChanged));
            return;
        }
        DrawMap();
    }

    private void OnLightScan(object sender, RoutedEventArgs e)
    {
        Pace.Mode = LightScanBox.IsChecked == true ? DiskScanMode.Light : DiskScanMode.Normal;
        Raise(ScanStateChanged);
    }

    /// <summary>In its own window the pop-out link is hidden; on the main window's page it shows.</summary>
    public bool InOwnWindow
    {
        set
        {
            _ownWindow = value;
            UpdatePopOut();
        }
    }

    /// <summary>The link to a window of its own shows on the main window's page once there is something to look at (a scan that runs or ended).</summary>
    private void UpdatePopOut() => PopOutButton.Visibility = !_ownWindow && (_scan != null || _live != null) ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>"C: has 66.9 GB free of 476 GB": the free space of the drive, named, also for a folder on it.</summary>
    internal static string CapacityText(DiskDriveItem drive) =>
        drive.Root.TrimEnd('\\') + " has " + DiskSize.Text(drive.Free) + " free of " + DiskSize.Text(drive.Total);

    /// <summary>
    /// Closes every tooltip open on this view (a tile's, a row's). Called before the view leaves a
    /// window that closes: a tooltip left open there keeps the closed window's handle, and WPF then
    /// fails on it at every mouse move until the tooltip would have timed out.
    /// </summary>
    internal void CloseToolTips()
    {
        foreach (var source in PresentationSource.CurrentSources.OfType<System.Windows.Interop.HwndSource>().ToList())
        {
            if (source.IsDisposed || source.RootVisual == null) { continue; }
            foreach (var tip in OpenToolTips(source.RootVisual, 0))
            {
                if (tip.PlacementTarget is not Visual target || ReferenceEquals(target, this) || target.IsDescendantOf(this)) { tip.IsOpen = false; }
            }
        }
    }

    // The open tooltips in a popup's tree: a tooltip sits a few levels below the popup's root.
    private static IEnumerable<ToolTip> OpenToolTips(DependencyObject node, int depth)
    {
        if (node is ToolTip tip)
        {
            if (tip.IsOpen) { yield return tip; }
            yield break;
        }
        if (depth > 4 || node is not Visual) { yield break; }
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
        {
            foreach (var found in OpenToolTips(VisualTreeHelper.GetChild(node, i), depth + 1)) { yield return found; }
        }
    }

    /// <summary>Stops a scan that is running (the window closes).</summary>
    public void StopScan() => _scanCancel?.Cancel();

    private static Brush Frozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    // The drives, the user's own folders and the folders scanned before: what the list offers.
    private List<DiskDriveItem> _drives = new();
    private List<DiskDriveItem> _targets = new();
    private readonly List<string> _recent = new();
    private HashSet<string> _closedSet;
    // Where the closed folders come from (tests hand in their own and load the drives again).
    private Func<string, HashSet<string>> _closedFor = DiskScopes.Closed;
    // Windows refused the read of the profile list or of the FSLogix settings: nothing is scanned.
    private bool _scopesUnreadable;
    private TextBox _typed;

    /// <summary>What the view says when the folders of other users cannot be told apart, so nothing is scanned.</summary>
    internal const string ScopesUnreadableText = "Analyze disk space can't run on this device: Windows does not let the app read which folders belong to other users, so it scans nothing rather than show one of them. Your IT support can check the access to the list of user profiles.";
    private bool _settingItems;
    private string _namesOf;
    private IEnumerable<string> _names;

    private void LoadDrives()
    {
        var sid = System.Security.Principal.WindowsIdentity.GetCurrent().User?.Value;
        try
        {
            _closedSet = _closedFor(sid);
            _scopesUnreadable = false;
        }
        catch (DiskScopesUnreadableException)
        {
            _closedSet = null;
            _scopesUnreadable = true;
        }
        _drives = new List<DiskDriveItem>();
        foreach (var drive in DiskScopes.FixedDrives())
        {
            try
            {
                var letter = drive.Name.TrimEnd('\\');
                var label = string.IsNullOrWhiteSpace(drive.VolumeLabel) ? "Local Disk" : drive.VolumeLabel;
                _drives.Add(new DiskDriveItem { Root = drive.Name, Label = label + " (" + letter + ")", Total = drive.TotalSize, Free = drive.AvailableFreeSpace });
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        BuildTargets();
        var system = System.IO.Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.Windows));
        Drives.SelectedItem = _drives.FirstOrDefault(i => string.Equals(i.Root, system, StringComparison.OrdinalIgnoreCase)) ?? _drives.FirstOrDefault();
        ScanButton.IsEnabled = _drives.Count > 0 && !_scopesUnreadable;
        if (_drives.Count == 0) { Status.Text = "No fixed local drive was found."; }
        else if (_scopesUnreadable) { Status.Text = ScopesUnreadableText; }
        // Also when the open list of suggestions has taken the key already: Enter scans what the box holds.
        Drives.AddHandler(PreviewKeyDownEvent, new KeyEventHandler(OnTargetKey), handledEventsToo: true);
        Drives.Loaded += (_, _) =>
        {
            if (_typed != null) { return; }
            Drives.ApplyTemplate();
            _typed = Drives.Template?.FindName("PART_EditableTextBox", Drives) as TextBox;
            if (_typed != null) { _typed.TextChanged += OnTargetTyped; }
        };
    }

    /// <summary>The drives, then the user's own folders (profile, OneDrive, Documents, Downloads), then the folders scanned before.</summary>
    private void BuildTargets()
    {
        var targets = new List<DiskDriveItem>(_drives);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(string name, string path)
        {
            var folder = DiskScopes.Normal(path);
            if (folder == null || folder.Length <= 3 || !seen.Add(folder) || !Directory.Exists(folder)) { return; }
            targets.Add(new DiskDriveItem { Root = folder, Label = (name == null ? "" : name + " · ") + folder, IsFolder = true });
        }
        foreach (var recent in _recent) { Add(null, recent); }
        Add("Your profile", Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        foreach (var name in new[] { "OneDriveCommercial", "OneDriveConsumer", "OneDrive" })
        {
            var path = Environment.GetEnvironmentVariable(name);
            if (!string.IsNullOrEmpty(path)) { Add(System.IO.Path.GetFileName(path.TrimEnd('\\')), path); }
        }
        Add("Documents", Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments));
        Add("Desktop", Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory));
        try { Add("Downloads", UserFiles.Downloads()); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        _targets = targets;
        SetItems(_targets, null);
    }

    /// <summary>Puts a new list in the box without losing what is typed in it.</summary>
    private void SetItems(List<DiskDriveItem> items, string keepText)
    {
        _settingItems = true;
        try
        {
            Drives.ItemsSource = items;
            if (keepText != null)
            {
                Drives.SelectedIndex = -1;
                Drives.Text = keepText;
                _typed?.Select(keepText.Length, 0);
            }
        }
        finally { _settingItems = false; }
    }

    /// <summary>While a path is typed, the folders in the folder it names are offered, as File Explorer does.</summary>
    private void OnTargetTyped(object sender, TextChangedEventArgs e)
    {
        if (_settingItems || Scanning || _typed == null || !_typed.IsKeyboardFocusWithin) { return; }
        var text = Drives.Text ?? "";
        if (Drives.SelectedItem is DiskDriveItem chosen && string.Equals(chosen.Root, text, StringComparison.OrdinalIgnoreCase)) { return; }
        List<DiskDriveItem> items;
        if (text.IndexOf('\\') < 0)
        {
            items = _targets;
        }
        else if (_scopesUnreadable)
        {
            // Without the list of other users' folders no folder below a drive is suggested.
            items = new List<DiskDriveItem>();
        }
        else
        {
            var names = DiskTarget.Suggest(text, _closedSet, CachedNames, p => DiskWalk.FolderWithoutLinks(p, out _));
            items = names.Select(n => new DiskDriveItem { Root = n, Label = n, IsFolder = true }).ToList();
        }
        SetItems(items, text);
        Drives.IsDropDownOpen = items.Count > 0;
        _typed.Select(text.Length, 0);
    }

    // Typing in one folder lists that folder once, not at every key.
    private IEnumerable<string> CachedNames(string folder)
    {
        if (!string.Equals(_namesOf, folder, StringComparison.OrdinalIgnoreCase))
        {
            _names = DiskTarget.FolderNames(folder);
            _namesOf = folder;
        }
        return _names;
    }

    private void OnTargetKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || Scanning) { return; }
        // A suggestion picked with the arrow keys: the box takes it first, and Enter again scans it.
        if (Drives.IsDropDownOpen && Drives.SelectedIndex >= 0 && Drives.SelectedItem is DiskDriveItem picked
            && !string.Equals(picked.Root, Drives.Text, StringComparison.OrdinalIgnoreCase)) { return; }
        e.Handled = true;
        Drives.IsDropDownOpen = false;
        OnScan(sender, e);
    }

    private DiskDriveItem Drive => Drives.SelectedItem as DiskDriveItem;

    private DiskDriveItem DriveOf(string path) =>
        _drives.FirstOrDefault(d => string.Equals(d.Root, System.IO.Path.GetPathRoot(path), StringComparison.OrdinalIgnoreCase));

    private void OnDriveChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_settingItems || Drive == null) { return; }
        var drive = DriveOf(Drive.Root);
        if (drive != null) { Capacity.Text = CapacityText(drive); }
        if (_scan != null && !string.Equals(_scan.Drive, Drive.Root, StringComparison.OrdinalIgnoreCase)) { Clear(); }
        ScanButton.Content = _scan == null ? "_Scan" : "_Scan again";
    }

    private void Clear()
    {
        _scan = null;
        _heldBatches = null;
        _rootRow = null;
        _mapFolder = null;
        _rowToShow = null;
        _rowFromMap = null;
        _drawnFolder = null;
        _selected = null;
        _kept = null;
        _mapFile = null;
        _mapType = null;
        _measuring = false;
        _measuredTimer?.Stop();
        StopLive();
        Tree.ItemsSource = null;
        FilesList.ItemsSource = null;
        TypesList.ItemsSource = null;
        _fileRows = _typeRows = null;
        _filesSource = new List<DiskFile>();
        _filesType = null;
        Map.Children.Clear();
        Status.Text = "";
        ExportButton.IsEnabled = OpenButton.IsEnabled = ScanFolderButton.IsEnabled = false;
        ShowView(_view);
    }

    /// <summary>
    /// The folder to scan for what the box holds: checked to be on a fixed local drive and outside
    /// every closed folder, then reached part by part without passing a link, and checked again on
    /// its own long names.
    /// </summary>
    private string Target(out string problem)
    {
        if (_scopesUnreadable)
        {
            problem = ScopesUnreadableText;
            return null;
        }
        var path = DiskTarget.Resolve(Drives.Text, _drives.Select(d => d.Root), _closedSet, out problem);
        if (path == null || path.Length <= 3) { return path; }
        var final = DiskScopes.Normal(DiskWalk.FolderWithoutLinks(path, out var refusal));
        if (final == null)
        {
            problem = refusal == DiskWalkRefusal.Link
                ? "That path passes a link (a junction or symbolic link). Type the folder's own path."
                : "That folder was not found, or you cannot open it.";
            return null;
        }
        if (DiskTarget.IsClosedOrInside(_closedSet, final) || DriveOf(final) == null)
        {
            problem = "That path leads to a folder that belongs to another user or to Windows' profile storage. Scan the whole drive to see its size.";
            return null;
        }
        return final;
    }

    private void OnScanFolder(object sender, RoutedEventArgs e)
    {
        var path = SelectedFolder();
        if (path == null || Scanning) { return; }
        SetItems(_targets, path);
        OnScan(sender, e);
    }

    private async void OnScan(object sender, RoutedEventArgs e)
    {
        if (Scanning) { return; }
        var root = Target(out var problem);
        if (root == null)
        {
            Status.Text = problem;
            return;
        }
        var drive = DriveOf(root);
        var folder = root.Length > 3;
        var label = folder ? root : drive.Label;
        Clear();
        _scanCancel = new CancellationTokenSource();
        var token = _scanCancel.Token;
        ScanEndedWell = false;
        Raise(ScanStateChanged);
        Drives.IsEnabled = false;
        ScanButton.Visibility = Visibility.Collapsed;
        StopButton.Visibility = Visibility.Visible;
        ProgressPanel.Visibility = Visibility.Visible;
        ProgressText.Text = "Reading " + label + "...";
        ProgressDetail.Text = "";
        Status.Text = "";
        // The count on a line that wraps; the folder being read on a line of its own, shortened at its end.
        var progress = new Progress<DiskProgress>(p =>
        {
            ProgressText.Text = Words.Count(p.Files, "file") + " in " + Words.Count(p.Folders, "folder") + ", " + DiskSize.Text(p.Allocated);
            ProgressDetail.Text = p.Current;
            ProgressDetail.ToolTip = p.Current;
        });
        try
        {
            var closed = _closedSet;
            var pace = Pace;
            var source = Source;
            var live = new DiskLive();
            StartLive(live, folder ? 1 : drive.Total, folder ? 0 : drive.Total - drive.Free);
            var scan = await Task.Run(() => DiskScan.Read(root, closed, progress, token, source, pace: pace, live: live), token);
            StopLive();
            RefreshCapacity(drive);
            scan.DriveTotal = drive.Total;
            scan.DriveFree = drive.Free;
            _scan = scan;
            if (folder) { Remember(root); }
            Show(scan);
            if (scan.Closed.Count > 0 && Gateway != null)
            {
                ProgressText.Text = "Measuring " + Words.Count(scan.Closed.Count, "folder") + " you cannot open (size only).";
                ProgressDetail.Text = "This can take a few minutes. The results are ready to look at.";
                ProgressDetail.ToolTip = null;
                _measuring = true;
                DrawMap();
                string note = null;
                List<DiskMeasured> measured;
                var paths = DiskMeasureClient.PathsToMeasure(scan.Closed);
                // Each batch's sizes are shown as they arrive; Stop ends the measurement between two batches,
                // and the light scan switch holds from the next batch on.
                var batches = new Progress<DiskMeasureBatch>(b =>
                {
                    if (!ReferenceEquals(_scan, scan)) { return; }
                    OnMeasuredBatch(b.Measured);
                    // Both lines from the same batch, so they never disagree.
                    ProgressText.Text = "Measured " + b.Done.ToString("N0", CultureInfo.InvariantCulture) + " of " + Words.Count(b.Total, "folder") + " you cannot open (size only).";
                    ProgressDetail.Text = scan.Closed.Count(c => c.SizeKnown).ToString("N0", CultureInfo.InvariantCulture) + " with a size so far. The results are ready to look at.";
                });
                // Stop also stops the batch the service is measuring (the user's own run only). A stop
                // before the service accepted the run finds nothing yet, so it is asked again a few
                // times while the measurement has not returned.
                var gateway = Gateway;
                var measureDone = 0;
                using var stopMeasure = token.Register(() => Task.Run(async () =>
                {
                    for (var attempt = 0; attempt < 5 && Volatile.Read(ref measureDone) == 0; attempt++)
                    {
                        if (gateway.CancelRun(ToolbeltAction.MeasureDiskSpace)) { return; }
                        await Task.Delay(TimeSpan.FromSeconds(1)).ConfigureAwait(false);
                    }
                }));
                // The window counts the measurement as one of the user's runs in the service, for its other tools.
                SetMeasuringInService(true);
                try { measured = await Task.Run(() => DiskMeasureClient.Ask(gateway, drive.Root, paths, () => LightScan, batches, token, out note)); }
#pragma warning disable CA1031 // The scan is on screen already: a failed measurement leaves the sizes unknown, never the scan.
                catch (Exception ex)
#pragma warning restore CA1031
                {
                    measured = null;
                    note = "the service could not be asked (" + ex.GetType().Name + ")";
                }
                finally { SetMeasuringInService(false); }
                Volatile.Write(ref measureDone, 1);
                if (token.IsCancellationRequested) { note = "you stopped the measurement"; }
                if (ReferenceEquals(_scan, scan))
                {
                    scan.ServiceAnswered = note == null;
                    scan.ServiceNote = note;
                    OnMeasuredBatch(measured);
                    _measuring = false;
                    FlushMeasured();
                }
            }
            else if (scan.Closed.Count > 0)
            {
                scan.ServiceNote = "the service is not available";
            }
            ShowStatus();
            ScanEndedWell = !token.IsCancellationRequested;
        }
        catch (OperationCanceledException)
        {
            Status.Text = "The scan was stopped. Nothing was changed.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception)
        {
            Status.Text = "The scan stopped: " + ex.Message;
        }
#pragma warning disable CA1031 // A click handler: whatever goes wrong ends the scan with a line, never the app.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            Status.Text = "The scan stopped on an unexpected error (" + ex.GetType().Name + "). Nothing was changed.";
        }
        finally
        {
            _measuring = false;
            if (_live != null)
            {
                // Stopped or failed: the tree, the lists and the map of the unfinished scan go.
                StopLive();
                _rootRow = null;
                _mapFolder = null;
                _rowToShow = null;
                _rowFromMap = null;
                _drawnFolder = null;
                _selected = null;
                _kept = null;
                _mapFile = null;
                _mapType = null;
                Tree.ItemsSource = null;
                FilesList.ItemsSource = null;
                TypesList.ItemsSource = null;
                _fileRows = _typeRows = null;
                Map.Children.Clear();
                ShowView(_view);
            }
            _scanCancel?.Dispose();
            _scanCancel = null;
            Drives.IsEnabled = true;
            ScanButton.Visibility = Visibility.Visible;
            StopButton.Visibility = Visibility.Collapsed;
            ProgressPanel.Visibility = Visibility.Collapsed;
            ScanButton.Content = _scan == null ? "_Scan" : "_Scan again";
            UpdateOpen();
            Raise(ScanStateChanged);
        }
    }

    /// <summary>A folder scanned is offered again at the top of the list (the last five).</summary>
    private void Remember(string folder)
    {
        _recent.RemoveAll(r => string.Equals(r, folder, StringComparison.OrdinalIgnoreCase));
        _recent.Insert(0, folder);
        if (_recent.Count > 5) { _recent.RemoveAt(_recent.Count - 1); }
        var text = Drives.Text;
        BuildTargets();
        SetItems(_targets, text);
        Drives.SelectedItem = _targets.FirstOrDefault(t => string.Equals(t.Root, folder, StringComparison.OrdinalIgnoreCase));
    }

    private void OnStop(object sender, RoutedEventArgs e) => _scanCancel?.Cancel();

    private void RefreshCapacity(DiskDriveItem drive)
    {
        try
        {
            var info = new DriveInfo(drive.Root);
            drive.Total = info.TotalSize;
            drive.Free = info.AvailableFreeSpace;
            Capacity.Text = CapacityText(drive);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    /// <summary>What the tree's shares are against: the drive's size, or for a folder scan the folder's size now.</summary>
    private static long CapacityOf(DiskScan scan) => Math.Max(1, scan.Whole);

    private void Show(DiskScan scan)
    {
        var capacity = CapacityOf(scan);
        var used = Math.Max(1, scan.Whole);
        // The largest files by folder, once: the map gives each of them a tile of its own, and a folder's files row lists them.
        _kept = new DiskKeptFiles(scan.Largest);
        if (_rootRow != null && ReferenceEquals(_rootRow.Node, scan.Root))
        {
            // The rows of the running scan stay, with the folders that are open and the one that is
            // chosen; they now show the result, the largest folder first.
            _rootRow.Kept = _kept;
            _rootRow.EndLive(capacity);
            _rootRow.Refresh();
        }
        else
        {
            _rootRow = new DiskRow(scan.Root, capacity, null) { IsExpanded = true, Kept = _kept };
            Tree.ItemsSource = new[] { _rootRow };
        }
        // What the shares are against, said in the column headers.
        FolderShareHeader.Text = TypeShareHeader.Text = scan.IsFolder ? "% of folder" : "% of used";
        // The rows shown while it ran stay (with the one that is chosen) and take the result's order and numbers.
        SyncFiles(scan.Largest);
        // An empty folder has no rest: the minimum of 1 byte is for the shares only.
        SyncTypes(scan.Types, used, rest: scan.Whole > 0);
        _mapFolder ??= scan.Root;
        ExportButton.IsEnabled = true;
        ShowView(_view);
        DrawMap();
    }

    /// <summary>
    /// Sizes of closed folders from the service, a batch at a time while it measures: they go into
    /// the scan at once, and the tree and the map show them at most twice a second.
    /// </summary>
    internal void OnMeasuredBatch(IReadOnlyList<DiskMeasured> batch)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(() => OnMeasuredBatch(batch)));
            return;
        }
        if (_scan == null || batch == null || batch.Count == 0) { return; }
        // An export reads the scan on another thread: the batch waits until the page is made, so the page is one moment.
        if (_exporting)
        {
            (_heldBatches ??= new List<(DiskScan Scan, IReadOnlyList<DiskMeasured> Batch)>()).Add((_scan, batch));
            return;
        }
        if (_scan.ApplyMeasured(batch) == 0) { return; }
        if (_measuredTimer == null)
        {
            _measuredTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher) { Interval = TimeSpan.FromMilliseconds(500) };
            _measuredTimer.Tick += (_, _) => FlushMeasured();
        }
        if (!_measuredTimer.IsEnabled) { _measuredTimer.Start(); }
    }

    /// <summary>
    /// The tree, the file types and the map show the sizes measured so far, with every share worked
    /// out again against the space now counted; the tree keeps its open folders and its choice.
    /// </summary>
    private void FlushMeasured()
    {
        _measuredTimer?.Stop();
        if (_scan == null) { return; }
        _rootRow?.Rebase(CapacityOf(_scan));
        _rootRow?.Refresh();
        SyncTypes(_scan.Types, Math.Max(1, _scan.Whole), rest: _scan.Whole > 0);
        DrawMap();
    }

    // --- The running scan ---------------------------------------------------------------------------

    /// <summary>The views show the running scan from now on, at <see cref="LiveInterval"/>.</summary>
    /// <param name="capacity">What the tree's shares are against: the drive's size (a folder scan: none yet).</param>
    /// <param name="used">The drive's used space, for the file types' shares and the map's space not counted yet; 0 for a folder scan.</param>
    private void StartLive(DiskLive live, long capacity, long used)
    {
        _live = live;
        _liveCapacity = Math.Max(1, capacity);
        _liveFolder = used <= 0;
        _liveUsed = Math.Max(0, used);
        _liveTallies = -1;
        // The share columns say what they are against from the start, not only when the scan is done.
        FolderShareHeader.Text = TypeShareHeader.Text = _liveFolder ? "% of folder" : "% of used";
        _sinceLiveMap.Reset();
        if (_liveTimer == null)
        {
            // Background priority: input, layout and the helper's own timer go first.
            _liveTimer = new DispatcherTimer(LivePriority, Dispatcher) { Interval = LiveInterval };
            _liveTimer.Tick += (_, _) => OnLiveTick();
        }
        _liveTimer.Start();
        ShowView(_view);
    }

    private void StopLive()
    {
        _liveTimer?.Stop();
        _live = null;
    }

    /// <summary>
    /// One look at the running scan: the rows made so far read their sizes again; only rows whose
    /// size, mark or order changed tell the screen. The list shown (Largest files or File types)
    /// merges the readers' latest copies, and the treemap is drawn again now and then. No work per
    /// file: the readers keep the sizes and their own tallies.
    /// </summary>
    internal void OnLiveTick()
    {
        var live = _live;
        if (live == null) { return; }
        var clock = Stopwatch.StartNew();
        var hadFocus = Tree.IsKeyboardFocusWithin;
        var looked = live.TryLook(root =>
        {
            if (_rootRow == null || !ReferenceEquals(_rootRow.Node, root))
            {
                _rootRow = new DiskRow(root, _liveCapacity, null, live: true) { IsExpanded = true };
                Tree.ItemsSource = new[] { _rootRow };
            }
            _rootRow.Refresh();
            _mapFolder ??= root;
            LiveLists(live, force: false);
            ShowLiveViews();
            if (MapView.Visibility == Visibility.Visible && (!_sinceLiveMap.IsRunning || _sinceLiveMap.Elapsed >= LiveMapInterval))
            {
                // Not while the pointer is on the map: a tile and its tooltip would go from under it.
                // The size line says so, and the map is drawn as soon as the pointer leaves.
                if (Map.IsMouseOver) { MapWaits(); }
                else { DrawLiveMap(root); }
            }
        });
        if (!looked) { return; }
        LiveRefreshes++;
        if (clock.Elapsed > LongestLiveRefresh) { LongestLiveRefresh = clock.Elapsed; }
        // A row that moved can take the keyboard focus with it: it goes back to the chosen row.
        if (hadFocus) { Dispatcher.BeginInvoke(new Action(KeepTreeFocus), DispatcherPriority.Loaded); }
    }

    /// <summary>
    /// The list on screen (Largest files or File types) shows the files counted so far: merged from
    /// the readers' copies when one of them gave a new one, the rows moved rather than made anew.
    /// </summary>
    private void LiveLists(DiskLive live, bool force)
    {
        var files = ReferenceEquals(_view, FilesTab);
        var types = ReferenceEquals(_view, TypesTab);
        if (!files && !types) { return; }
        var version = live.TalliesVersion;
        if (!force && version == _liveTallies) { return; }
        _liveTallies = version;
        var (largest, kinds) = live.Tallies();
        // Both lists from the same merge, so a switch between them shows the same moment.
        SyncFiles(largest);
        SyncTypes(kinds, _liveFolder ? Math.Max(1, live.Root?.Allocated ?? 1) : Math.Max(1, _liveUsed));
        LiveListRefreshes++;
    }

    /// <summary>
    /// Largest files shows <paramref name="files"/> (the largest first), of the type chosen only when
    /// one is, in the order chosen by the column headers; a file shown before keeps its row.
    /// </summary>
    private void SyncFiles(IEnumerable<DiskFile> files)
    {
        _filesSource = files.ToList();
        var kept = _fileRows?.ToDictionary(r => r.Key);
        IEnumerable<DiskFile> shown = _filesSource;
        if (_filesType != null) { shown = shown.Where(f => string.Equals(DiskFileType.ExtensionOf(f.Name), _filesType, StringComparison.OrdinalIgnoreCase)); }
        var rows = shown.Select(f => DiskListRow.OfFile(f, k => kept != null && kept.TryGetValue(k, out var row) ? row : null)).ToList();
        rows = Sorted(rows);
        UpdateFilter(rows.Count);
        if (_fileRows == null || !ReferenceEquals(FilesList.ItemsSource, _fileRows))
        {
            _fileRows = new DiskMovingList<DiskListRow>(rows);
            FilesList.ItemsSource = _fileRows;
            return;
        }
        _fileRows.Sync(rows);
    }

    /// <summary>
    /// File types shows the largest types of <paramref name="types"/> against <paramref name="used"/>; a
    /// type shown before keeps its row. With <paramref name="rest"/> (a finished scan) a last row holds
    /// what the types shown leave of the used space, so the shares add up to all of it.
    /// </summary>
    private void SyncTypes(IEnumerable<DiskFileType> types, long used, bool rest = false)
    {
        var kept = _typeRows?.ToDictionary(r => r.Key);
        var all = types.ToList();
        DiskListRow Kept(object k) => kept != null && kept.TryGetValue(k, out var row) ? row : null;
        var rows = all.Take(TypesShown).Select(t => DiskListRow.OfType(t, used, Kept)).ToList();
        var left = used - rows.Sum(r => r.Bytes);
        if (rest && left > 0) { rows.Add(DiskListRow.OfRest(left, used, Kept)); }
        // The share is said against what the column heading names.
        var shareBase = TypeShareHeader.Text == "% of folder" ? "the folder" : "used space";
        foreach (var row in rows) { row.ShareBase = shareBase; }
        if (_typeRows == null || !ReferenceEquals(TypesList.ItemsSource, _typeRows))
        {
            _typeRows = new DiskMovingList<DiskListRow>(rows);
            TypesList.ItemsSource = _typeRows;
            return;
        }
        _typeRows.Sync(rows);
    }

    private void KeepTreeFocus()
    {
        if (Tree.IsKeyboardFocusWithin) { return; }
        var now = Keyboard.FocusedElement as DependencyObject;
        if (now != null && now is not Window && (now is not UIElement shown || shown.IsVisible)) { return; }
        var chain = new Stack<DiskRow>();
        for (var row = Tree.SelectedItem as DiskRow; row != null; row = row.Parent) { chain.Push(row); }
        ItemsControl owner = Tree;
        TreeViewItem item = null;
        while (chain.Count > 0 && owner.ItemContainerGenerator.ContainerFromItem(chain.Pop()) is TreeViewItem next)
        {
            item = next;
            owner = next;
        }
        if (item != null) { item.Focus(); }
        else { Tree.Focus(); }
    }

    /// <summary>The scan's outcome, one fact per line.</summary>
    private void ShowStatus()
    {
        if (_scan == null) { return; }
        var lines = new List<string> { "Scan complete." };
        var closed = _scan.Closed.Count;
        var measured = _scan.Closed.Count(c => c.SizeKnown);
        if (closed > 0)
        {
            var line = Words.Count(closed, "folder") + " you cannot open: size only";
            if (measured < closed)
            {
                line += " (" + (measured == 0 ? "no size" : (closed - measured).ToString(CultureInfo.InvariantCulture) + " without a size")
                    + (_scan.ServiceNote != null ? ": " + _scan.ServiceNote : "") + ")";
            }
            lines.Add(line + ".");
        }
        if (_scan.Links > 0) { lines.Add(Words.Count(_scan.Links, "link") + " not followed."); }
        if (_scan.NotReached > 0) { lines.Add(NotReachedText(_scan)); }
        Status.Text = string.Join(Environment.NewLine, lines);
    }

    /// <summary>
    /// The used space outside every folder read, apart: Windows' own space is normal; folders that
    /// could not be read are said as such, with how many.
    /// </summary>
    internal static string NotReachedText(DiskScan scan)
    {
        var size = DiskSize.Text(scan.NotReached);
        var unread = scan.NotReadInFull;
        return unread == 0
            ? size + " is used by Windows itself, outside the folders (such as restore points and the file table). That is normal."
            : size + " is used by Windows itself or sits in " + Words.Count(unread, "folder") + " that could not be read in full.";
    }

    // --- Largest files: order and filter ------------------------------------------------------------

    /// <summary>The rows in the order the column headers chose: by size (the default), name, folder or last change.</summary>
    private List<DiskListRow> Sorted(List<DiskListRow> rows)
    {
        IEnumerable<DiskListRow> sorted = _fileSort switch
        {
            "name" => _sortDown ? rows.OrderByDescending(r => r.Name, StringComparer.OrdinalIgnoreCase) : rows.OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase),
            "folder" => _sortDown ? rows.OrderByDescending(r => r.Folder, StringComparer.OrdinalIgnoreCase) : rows.OrderBy(r => r.Folder, StringComparer.OrdinalIgnoreCase),
            "changed" => _sortDown ? rows.OrderByDescending(r => r.Changed ?? DateTime.MinValue) : rows.OrderBy(r => r.Changed ?? DateTime.MaxValue),
            _ => _sortDown ? rows : Enumerable.Reverse(rows),
        };
        return sorted.ToList();
    }

    /// <summary>A column header of Largest files chosen: sorted by that column, or the other way round when it was already.</summary>
    private void OnSortFiles(object sender, RoutedEventArgs e)
    {
        var column = (string)((FrameworkElement)sender).Tag;
        if (column == _fileSort) { _sortDown = !_sortDown; }
        else
        {
            _fileSort = column;
            // Size and change: the largest or newest first; name and folder: A to Z.
            _sortDown = column is "size" or "changed";
        }
        SortHeaders();
        SyncFiles(_filesSource);
    }

    /// <summary>The headers say which column sorts, and which way, with an arrow.</summary>
    private void SortHeaders()
    {
        foreach (var header in new[] { FileHeader, FolderHeader, ChangedHeader, SizeHeader })
        {
            var text = (string)header.Content;
            text = text.TrimEnd(' ', '\u25B2', '\u25BC');
            header.Content = (string)header.Tag == _fileSort ? text + (_sortDown ? " \u25BC" : " \u25B2") : text;
            System.Windows.Automation.AutomationProperties.SetItemStatus(header, (string)header.Tag == _fileSort ? (_sortDown ? "Sorted descending" : "Sorted ascending") : "");
        }
    }

    /// <summary>The line above Largest files when it shows one file type only: which, and how many files.</summary>
    private void UpdateFilter(int shown)
    {
        FilesFilter.Visibility = _filesType == null ? Visibility.Collapsed : Visibility.Visible;
        if (_filesType == null) { return; }
        var name = _filesType.Length == 0 ? "files without an extension" : _filesType + " files";
        FilesFilterText.Text = shown == 0
            ? "No " + name + " among the " + _filesSource.Count.ToString("N0", CultureInfo.InvariantCulture) + " largest files."
            : "Only " + name + ": " + Words.Count(shown, "file") + " among the largest files.";
    }

    /// <summary>The files of the file type chosen: Largest files, showing that type only.</summary>
    private void OnTypeFiles(object sender, RoutedEventArgs e)
    {
        var type = ChosenType();
        if (type == null) { return; }
        _filesType = (TypesList.SelectedItem as DiskListRow)?.Name == "(no extension)" ? "" : type;
        SyncFiles(_filesSource);
        ShowView(FilesTab);
        FilesTab.Focus();
    }

    private void OnTypeDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (ChosenType() != null) { OnTypeFiles(sender, e); }
    }

    /// <summary>Largest files shows every file again.</summary>
    private void OnShowAllFiles(object sender, RoutedEventArgs e)
    {
        _filesType = null;
        SyncFiles(_filesSource);
    }

    // --- Views --------------------------------------------------------------------------------------

    private void OnView(object sender, RoutedEventArgs e) => ShowView((Button)sender);

    private void ShowView(Button view)
    {
        _view = view;
        foreach (var tab in new[] { FoldersTab, FilesTab, TypesTab, MapTab })
        {
            tab.Tag = ReferenceEquals(tab, view) ? "Selected" : null;
            System.Windows.Automation.AutomationProperties.SetItemStatus(tab, ReferenceEquals(tab, view) ? "Selected" : "");
        }
        UpdatePopOut();
        // While a scan runs every view shows it as it grows (see ShowLiveViews); the empty text before a scan.
        var shown = _scan != null;
        Empty.Visibility = shown ? Visibility.Collapsed : Visibility.Visible;
        Empty.Text = _emptyText;
        FoldersView.Visibility = shown && ReferenceEquals(view, FoldersTab) ? Visibility.Visible : Visibility.Collapsed;
        FilesView.Visibility = shown && ReferenceEquals(view, FilesTab) ? Visibility.Visible : Visibility.Collapsed;
        TypesView.Visibility = shown && ReferenceEquals(view, TypesTab) ? Visibility.Visible : Visibility.Collapsed;
        MapView.Visibility = (_wide ? shown || _live != null : shown && ReferenceEquals(view, MapTab)) ? Visibility.Visible : Visibility.Collapsed;
        if (!shown && _live != null) { ShowLiveViews(); }
        // What the map marks follows the list shown: the file chosen in Largest files, or the type chosen
        // in File types. The Treemap tab (a narrow view) keeps the mark of the list it was opened from.
        if (!ReferenceEquals(view, MapTab))
        {
            // Folders keeps the file chosen in its tree (a files row lists the largest files).
            _mapFile = ReferenceEquals(view, FilesTab) ? ChosenFile() : ReferenceEquals(view, FoldersTab) ? (_rowFromMap ?? Tree.SelectedItem as DiskRow)?.File : null;
            _mapType = ReferenceEquals(view, TypesTab) ? ChosenType() : null;
            // The list keeps its choice, so no new selection moves the map: back in Largest files (or at
            // the end of the scan) the map goes to the chosen file's folder itself.
            if (_mapFile != null && _scan != null && DiskKeptFiles.FolderOf(_scan.Root, _mapFile) is DiskNode fileFolder) { _mapFolder = fileFolder; }
        }
        // On the Treemap tab Open acts on the file the map outlines, otherwise on the folder it shows.
        // Folders acts on the row the map chose, also while the tree has not reported it yet.
        _selected = ReferenceEquals(view, FoldersTab) ? (object)_rowFromMap ?? Tree.SelectedItem : ReferenceEquals(view, FilesTab) ? FilesList.SelectedItem : ReferenceEquals(view, MapTab) ? (object)_mapFile ?? _mapFolder : null;
        UpdateOpen();
        if (_scan == null && _live != null)
        {
            // A list or the map shown while the scan runs is filled at once, not at the next look.
            var live = _live;
            live.TryLook(root =>
            {
                _mapFolder ??= root;
                LiveLists(live, force: true);
                ShowLiveViews();
                if (ReferenceEquals(view, MapTab) || _wide) { DrawLiveMap(root); }
            });
            return;
        }
        if (ReferenceEquals(view, MapTab) || _wide) { DrawMap(); }
        if (FoldersView.Visibility == Visibility.Visible) { ShowChosenRow(); }
    }

    /// <summary>
    /// While the scan runs: the chosen view once it has something to show; until then the card says
    /// that the scan is counting (the tree before its first look, a list before its first files).
    /// The treemap shows at once: it draws the space not counted yet from the start.
    /// </summary>
    private void ShowLiveViews()
    {
        var view = _view;
        var folders = ReferenceEquals(view, FoldersTab);
        var files = ReferenceEquals(view, FilesTab);
        var types = ReferenceEquals(view, TypesTab);
        var map = ReferenceEquals(view, MapTab) || _wide;
        // A type filter on Largest files keeps the list shown, also with no file yet: Show all files stays at hand.
        var rows = folders ? _rootRow != null : files ? _fileRows?.Count > 0 || _filesType != null : types ? _typeRows?.Count > 0 : true;
        Empty.Text = rows ? _emptyText : LiveEmptyText;
        Empty.Visibility = rows ? Visibility.Collapsed : Visibility.Visible;
        FoldersView.Visibility = rows && folders ? Visibility.Visible : Visibility.Collapsed;
        FilesView.Visibility = rows && files ? Visibility.Visible : Visibility.Collapsed;
        TypesView.Visibility = rows && types ? Visibility.Visible : Visibility.Collapsed;
        MapView.Visibility = map ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>The treemap is due but the pointer is on it: the size line says it waits.</summary>
    private void MapWaits()
    {
        _mapWaiting = true;
        if (!MapSize.Text.EndsWith(MapWaitsText, StringComparison.Ordinal)) { MapSize.Text += MapWaitsText; }
    }

    /// <summary>The pointer left the treemap: a drawing that waited for it is made now.</summary>
    private void OnMapLeave(object sender, MouseEventArgs e)
    {
        if (!_mapWaiting || _scan != null || _live == null) { return; }
        _live.TryLook(DrawLiveMap);
    }

    private void OnTreeSelection(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        // The row the treemap chose for a file, reported by WPF only at a later layout: the map already set the
        // file Open acts on and outlines, so this late files row changes nothing. A folder the map chose is taken
        // in as usual, so Folders acts on it once shown.
        if (e.NewValue is DiskRow late && ReferenceEquals(late, _rowFromMap) && !_inSelectInTree && _mapFile != null)
        {
            _rowFromMap = null;
            return;
        }
        // What Open in File Explorer acts on follows the tree only while Folders is the view shown (beside the
        // treemap, a tile chosen while Largest files or File types is shown keeps that view's selection).
        if (ReferenceEquals(_view, FoldersTab))
        {
            _selected = e.NewValue;
            UpdateOpen();
        }
        // The treemap shows the folder chosen (or the folder it is in, when it holds no folders to show): beside the
        // tree at once, and on its own tab when that tab is opened (DrawMap draws only a map that is shown).
        if (e.NewValue is DiskRow row)
        {
            var node = row.Node;
            // A folder that holds folders to show is shown itself; the files row shows its own folder; any other
            // folder (closed, a link, or with files only) shows the folder it is in.
            var opens = !row.IsFiles && (node.Access is DiskAccess.Open or DiskAccess.Partial) && node.Folders.Count > 0;
            var folder = opens || row.IsFiles ? node : node.Parent ?? node;
            // A row the user chose in Folders is what Open acts on: the map outlines its file, or none for any other row.
            var fromMap = ReferenceEquals(row, _rowFromMap);
            _rowFromMap = null;
            var userChose = !fromMap && ReferenceEquals(_view, FoldersTab);
            if (!ReferenceEquals(folder, _mapFolder))
            {
                _mapFolder = folder;
                _mapFile = userChose ? row.File : null;
                // A hidden map (its own tab, not shown) is drawn when it is shown, not now.
                if (MapView.Visibility == Visibility.Visible) { DrawMap(); }
            }
            else if (userChose && (row.File != null || _mapFile != null) && !SameFile(row.File, _mapFile))
            {
                // Another row of the same folder chosen in the tree: the map's outline follows what Open acts on.
                _mapFile = row.File;
                if (MapView.Visibility == Visibility.Visible && !RestyleMarks()) { DrawMap(); }
            }
        }
    }

    /// <summary>The view's width changed: the treemap beside the other views from <see cref="EnterWide"/>, as four tabs below <see cref="LeaveWide"/>.</summary>
    private void UpdateWide()
    {
        if (ActualWidth <= 0) { return; }
        var wide = _wide ? ActualWidth >= LeaveWide : ActualWidth >= EnterWide;
        if (wide == _wide) { return; }
        _wide = wide;
        MapColumn.Width = wide ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        Grid.SetColumn(MapView, wide ? 1 : 0);
        MapView.Margin = wide ? new Thickness(12, 0, 0, 0) : new Thickness(0);
        MapTab.Visibility = wide ? Visibility.Collapsed : Visibility.Visible;
        // The treemap is no tab of its own beside the other views: Folders shows on the left instead.
        var view = wide && ReferenceEquals(_view, MapTab) ? FoldersTab : _view;
        if (wide && MapTab.IsKeyboardFocused) { FoldersTab.Focus(); }
        ShowView(view);
    }

    /// <summary>
    /// A tile chosen on the treemap: the tree chooses the same folder, opening the folders above it,
    /// so the tree and the treemap show one selection, beside each other or each on its own tab. The
    /// keyboard focus stays on the treemap. With <paramref name="files"/> the folder's files row is
    /// chosen, so a folder without folders to show stays on the map.
    /// </summary>
    private void SelectInTree(DiskNode node, bool files = false)
    {
        if (_rootRow == null || node == null) { return; }
        var path = new List<DiskNode>();
        for (var current = node; current != null && !ReferenceEquals(current, _rootRow.Node); current = current.Parent) { path.Add(current); }
        path.Reverse();
        var row = _rootRow;
        foreach (var step in path)
        {
            row.IsExpanded = true;
            var next = row.Children.FirstOrDefault(r => !r.IsFiles && ReferenceEquals(r.Node, step));
            if (next == null) { break; }
            row = next;
        }
        if (files && ReferenceEquals(row.Node, node))
        {
            row.IsExpanded = true;
            row = row.Children.FirstOrDefault(r => r.IsFiles) ?? row;
        }
        // The map chose this row: the tree's handler leaves the map's own file outline to the map. WPF may
        // raise the selection only at the next layout, so the row is kept until that event comes.
        // Only a row not chosen yet raises the event: a row chosen already is not waited for.
        // A row still waiting from an earlier map choice is let go first, so the tree never ends on that one.
        if (_rowFromMap != null && !ReferenceEquals(_rowFromMap, row))
        {
            _rowFromMap.IsSelected = false;
            _rowFromMap = null;
        }
        if (!ReferenceEquals(_rowFromMap, row)) { _rowFromMap = row.IsSelected ? null : row; }
        _inSelectInTree = true;
        try { row.IsSelected = true; }
        finally { _inSelectInTree = false; }
        // The row in view in the tree, once the folders above it are laid out open; on its own tab, when Folders is shown.
        _rowToShow = row;
        if (FoldersView.Visibility == Visibility.Visible) { ShowChosenRow(); }
    }

    /// <summary>The tree row the treemap selected, until the tree reports it; any other row is the user's choice.</summary>
    private DiskRow _rowFromMap;

    /// <summary>SelectInTree is setting the tree's selection now: its event comes at once, before the map sets its own choice.</summary>
    private bool _inSelectInTree;

    /// <summary>The tree row the treemap chose, still to be brought into view once Folders is shown.</summary>
    private DiskRow _rowToShow;

    private void ShowChosenRow()
    {
        var row = _rowToShow;
        _rowToShow = null;
        if (row != null) { Dispatcher.BeginInvoke(new Action(() => BringRowIntoView(row)), DispatcherPriority.Loaded); }
    }

    /// <summary>Scrolls the tree to a row: each level's container is made (the tree is virtualized) and the last one brought into view.</summary>
    private void BringRowIntoView(DiskRow row)
    {
        var chain = new List<DiskRow>();
        for (var current = row; current != null; current = current.Parent) { chain.Add(current); }
        chain.Reverse();
        ItemsControl parent = Tree;
        TreeViewItem item = null;
        foreach (var step in chain)
        {
            parent.ApplyTemplate();
            parent.UpdateLayout();
            item = parent.ItemContainerGenerator.ContainerFromItem(step) as TreeViewItem;
            if (item == null)
            {
                // A virtualized level: its panel makes the row's container when asked to show it.
                var index = parent.Items.IndexOf(step);
                if (index < 0) { return; }
                if (FindPanel(parent) is VirtualizingStackPanel panel)
                {
                    panel.BringIndexIntoViewPublic(index);
                    item = parent.ItemContainerGenerator.ContainerFromIndex(index) as TreeViewItem;
                }
                if (item == null) { return; }
            }
            parent = item;
        }
        item?.BringIntoView();
    }

    private static VirtualizingStackPanel FindPanel(DependencyObject parent)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is VirtualizingStackPanel panel) { return panel; }
            if (FindPanel(child) is VirtualizingStackPanel found) { return found; }
        }
        return null;
    }

    /// <summary>On a narrow view Largest files puts the folder below the name; on a wide one, in a column of its own.</summary>
    private void OnListsSize(object sender, SizeChangedEventArgs e)
    {
        var narrow = FilesView.ActualWidth < NarrowLists;
        var template = (DataTemplate)FindResource(narrow ? "FileRowNarrow" : "FileRowWide");
        if (ReferenceEquals(FilesList.ItemTemplate, template)) { return; }
        FilesList.ItemTemplate = template;
        FolderHeader.Visibility = narrow ? Visibility.Collapsed : Visibility.Visible;
        FolderHeaderColumn.Width = narrow ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
        // On a narrow view the last change sits below the size, as the folder below the name.
        ChangedHeader.Visibility = narrow ? Visibility.Collapsed : Visibility.Visible;
        ChangedHeaderColumn.Width = narrow ? new GridLength(0) : new GridLength(84);
        FileHeader.Content = narrow ? "File and folder" : "File";
        SortHeaders();
    }

    private void OnListSelection(object sender, SelectionChangedEventArgs e)
    {
        _selected = FilesList.SelectedItem;
        UpdateOpen();
        if (!ReferenceEquals(_view, FilesTab)) { return; }
        // The map shows the chosen file's folder with the file's tile outlined (once the scan is done:
        // until then the map has no file tiles). The keyboard focus stays in the list.
        var before = _mapFolder;
        _mapFile = ChosenFile();
        if (_mapFile != null && _scan != null && DiskKeptFiles.FolderOf(_scan.Root, _mapFile) is DiskNode folder) { _mapFolder = folder; }
        if (MapView.Visibility != Visibility.Visible) { return; }
        // Going through the list with the arrow keys within one folder changes two tiles, not the map.
        if (!ReferenceEquals(before, _mapFolder) || !RestyleMarks()) { DrawMap(); }
    }

    /// <summary>A file type chosen: the map shows that type's files among the largest files and dims every other tile.</summary>
    private void OnTypeSelection(object sender, SelectionChangedEventArgs e)
    {
        if (!ReferenceEquals(_view, TypesTab)) { return; }
        _mapType = ChosenType();
        // The type takes the selection over from a file chosen on the map before: its outline goes, and
        // Open acts on nothing again, as in File types without a file chosen.
        if (_mapFile != null)
        {
            _mapFile = null;
            _selected = null;
        }
        // Show the files of this type follows the type chosen, also without a file chosen before.
        UpdateOpen();
        if (MapView.Visibility == Visibility.Visible && !RestyleMarks()) { DrawMap(); }
    }

    private DiskFile ChosenFile() => (FilesList.SelectedItem as DiskListRow)?.Key as DiskFile;

    /// <summary>The same file: by its path, as the list and the map may hold different objects for it.</summary>
    private static bool SameFile(DiskFile a, DiskFile b) => a != null && b != null && string.Equals(a.Path, b.Path, StringComparison.Ordinal);

    // The extension of the type chosen; null for none, and for the last row (everything else), which is no type.
    private string ChosenType() => (TypesList.SelectedItem as DiskListRow)?.Key is string key && key != DiskListRow.RestKey ? key : null;

    /// <summary>The folder or file Open in File Explorer would show; null when the selection cannot be opened.</summary>
    private string SelectedPath()
    {
        return _selected switch
        {
            DiskRow row when row.File != null => row.File.Path,
            DiskRow row when row.IsFiles => row.Node.Path,
            DiskRow row when row.Node.Access is DiskAccess.Open or DiskAccess.Partial => row.Node.Path,
            DiskListRow file => file.Path,
            DiskFile file => file.Path,
            DiskNode node when node.Access is DiskAccess.Open or DiskAccess.Partial => node.Path,
            _ => null,
        };
    }

    /// <summary>The folder Scan this folder only would scan: an open folder of the tree or the map, other than the scan's own top.</summary>
    private string SelectedFolder()
    {
        var node = _selected switch
        {
            DiskRow { IsFiles: false } row => row.Node,
            DiskNode n => n,
            _ => null,
        };
        return node != null && node.Access is DiskAccess.Open or DiskAccess.Partial && _scan != null && !ReferenceEquals(node, _scan.Root) ? node.Path : null;
    }

    /// <summary>
    /// The steps below the views follow the view shown and its choice: which steps fit (File types has
    /// its own), whether they can be used, and one line that says what is chosen or what to choose.
    /// </summary>
    private void UpdateOpen()
    {
        var path = SelectedPath();
        OpenButton.IsEnabled = path != null;
        ScanFolderButton.IsEnabled = !Scanning && SelectedFolder() != null;
        var types = ReferenceEquals(_view, TypesTab);
        var files = ReferenceEquals(_view, FilesTab);
        var file = _selected is DiskListRow or DiskFile || _selected is DiskRow { File: not null };
        // In File types a file chosen on the map goes before the type: its Show in File Explorer shows.
        var mapFile = types && _mapFile != null && path != null;
        OpenButton.Visibility = types && !mapFile ? Visibility.Collapsed : Visibility.Visible;
        OpenButton.Content = file || files ? "Show in File _Explorer" : "Open in File _Explorer";
        ScanFolderButton.Visibility = types || files ? Visibility.Collapsed : Visibility.Visible;
        TypeFilesButton.Visibility = types ? Visibility.Visible : Visibility.Collapsed;
        TypeFilesButton.IsEnabled = ChosenType() != null;
        var results = _scan != null || _live != null;
        Chosen.Visibility = results ? Visibility.Visible : Visibility.Collapsed;
        if (!results) { return; }
        if (types && !mapFile)
        {
            var row = TypesList.SelectedItem as DiskListRow;
            Chosen.Text = ChosenType() != null ? "Chosen: " + row.Name + (row.Kind != null ? " (" + row.Kind + ")" : "") : "Choose a file type above to see its files.";
        }
        else if (path != null)
        {
            Chosen.Text = "Chosen: " + path;
        }
        else
        {
            Chosen.Text = files ? "Choose a file above to show it in File Explorer." : "Choose a folder above to open it in File Explorer or to scan it on its own.";
        }
        Chosen.ToolTip = path;
    }

    private void OnOpen(object sender, RoutedEventArgs e)
    {
        var path = SelectedPath();
        if (path == null) { return; }
        var explorer = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
        var file = _selected is DiskListRow or DiskFile || _selected is DiskRow { File: not null };
        try { Process.Start(new ProcessStartInfo(explorer, (file ? "/select,\"" : "\"") + path + "\"") { UseShellExecute = false })?.Dispose(); }
        catch (Win32Exception ex) { Status.Text = "File Explorer could not be opened: " + ex.Message; }
    }

    private async void OnExport(object sender, RoutedEventArgs e) => await ExportAsync();

    /// <summary>The folder the page is saved in; null is the user's Downloads folder (tests hand in a folder).</summary>
    internal string ExportFolder { get; set; }

    /// <summary>
    /// Shows a saved page to the user: File Explorer with the file selected. Tests hand in their own,
    /// so a test run never opens a window on the desktop of the machine it runs on.
    /// </summary>
    internal Action<string> ShowSaved { get; set; } = SelectInExplorer;

    private static void SelectInExplorer(string path)
    {
        var explorer = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
        try { Process.Start(new ProcessStartInfo(explorer, "/select,\"" + path + "\"") { UseShellExecute = false })?.Dispose(); } catch (Win32Exception) { }
    }

    /// <summary>Runs on the export's thread before the page is made (tests hold the export there).</summary>
    internal Action ExportPause { get; set; }

    /// <summary>The path of the last page saved, for tests; null when none was.</summary>
    internal string LastExport { get; private set; }

    /// <summary>
    /// Saves the page of the scan as it is now. While it is made, sizes that arrive from the service
    /// wait, so the page shows one moment; they are taken in right after. The button is usable
    /// again however the export ends.
    /// </summary>
    internal async Task ExportAsync()
    {
        var scan = _scan;
        if (scan == null || _exporting) { return; }
        ExportButton.IsEnabled = false;
        _exporting = true;
        var label = scan.IsFolder ? scan.Drive : DriveOf(scan.Drive)?.Label ?? scan.Drive;
        var version = Version;
        var measuring = _measuring;
        var folder = ExportFolder;
        var pause = ExportPause;
        string path = null;
        string problem = null;
        try
        {
            path = await Task.Run(() =>
            {
                pause?.Invoke();
                var now = DateTimeOffset.Now;
                var html = DiskReport.Build(scan, label, now, version, measuring);
                var target = UserFiles.FreeName(folder ?? UserFiles.Downloads(), DiskReport.FileName(now.LocalDateTime), ".html");
                File.WriteAllText(target, html, new UTF8Encoding(false));
                return target;
            });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            problem = "The page could not be saved to your Downloads folder.";
        }
#pragma warning disable CA1031 // A click handler: a failed export ends with a line and a usable button, never the app.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            App.LogError(ex);
            problem = "The page could not be made (" + ex.GetType().Name + "). Try Export again.";
        }
        finally
        {
            _exporting = false;
            ExportButton.IsEnabled = _scan != null;
            var held = _heldBatches;
            _heldBatches = null;
            // A batch of a scan that was replaced meanwhile (Scan again) is dropped: it would mix two scans.
            if (held != null) { foreach (var (owner, batch) in held) { if (ReferenceEquals(owner, _scan)) { OnMeasuredBatch(batch); } } }
        }
        LastExport = path;
        if (path == null)
        {
            Status.Text = problem ?? "The page could not be saved to your Downloads folder.";
            return;
        }
        ShowSaved(path);
        Status.Text = "Saved to your Downloads folder as " + System.IO.Path.GetFileName(path) + ". Open it in your browser, or give it to your IT support.";
    }

    private void OnPopOut(object sender, RoutedEventArgs e) => PopOutRequested?.Invoke(this, EventArgs.Empty);

    // --- Treemap ------------------------------------------------------------------------------------

    private void OnMapSize(object sender, SizeChangedEventArgs e) => DrawMap();

    /// <summary>A choice on the treemap is what Open acts on: on its own tab, or beside Folders (whose tree then chooses the same folder).</summary>
    private bool MapActsOnOpen => !_wide || ReferenceEquals(_view, FoldersTab);

    private void OnMapUp(object sender, RoutedEventArgs e)
    {
        if (_mapFolder?.Parent == null) { return; }
        _mapFolder = _mapFolder.Parent;
        _mapFile = null;
        if (MapActsOnOpen)
        {
            _selected = _mapFolder;
            UpdateOpen();
        }
        DrawMap();
        SelectInTree(_mapFolder);
    }

    private void OnMapPathSize(object sender, SizeChangedEventArgs e)
    {
        if (_mapFolder != null) { MapPath.Text = DiskText.ShortFolder(_mapFolder.Path, MapPathChars()); }
    }

    // About as many characters as the path's line holds.
    private int MapPathChars() => Math.Max(16, (int)(MapPath.ActualWidth / 6.5));

    /// <summary>The treemap of the scan's result, or of the running scan as it is now.</summary>
    private void DrawMap()
    {
        if (_scan != null)
        {
            _kept ??= new DiskKeptFiles(_scan.Largest);
            DrawMap(_scan.Root, DiskMap.Tiles(_scan, _mapFolder, _measuring, _kept), live: false);
            return;
        }
        var live = _live;
        if (live == null)
        {
            Map.Children.Clear();
            return;
        }
        // Inside the scan's gate, as the tree: never while the scan puts the finished tree in order.
        live.TryLook(DrawLiveMap);
    }

    /// <summary>
    /// The treemap of the running scan: the folders' sizes so far, each folder's files as one tile
    /// (the largest files are known only when the scan is done), and the drive's used space not
    /// counted yet striped.
    /// </summary>
    private void DrawLiveMap(DiskNode root)
    {
        _sinceLiveMap.Restart();
        LiveMapDraws++;
        var notCounted = _liveFolder ? 0 : Math.Max(0, _liveUsed - root.Allocated);
        DrawMap(root, DiskMap.Tiles(root, _mapFolder, notCounted, DiskMap.NotCountedYet), live: true);
    }

    /// <summary>How a tile is marked: as chosen (a file chosen in Largest files, or a file of the type chosen in File types), left out by the type chosen, or neither.</summary>
    private DiskTileMark MarkOf(DiskTile tile)
    {
        if (_mapType != null)
        {
            return tile.Kind == DiskTileKind.File && string.Equals(DiskFileType.ExtensionOf(tile.File.Name), _mapType, StringComparison.OrdinalIgnoreCase) ? DiskTileMark.Chosen : DiskTileMark.Dimmed;
        }
        return tile.Kind == DiskTileKind.File && SameFile(tile.File, _mapFile) ? DiskTileMark.Chosen : DiskTileMark.None;
    }

    /// <summary>
    /// Draws the folder shown as tiles whose areas follow their sizes. The folders shown take the
    /// theme's colours in size order, at every level; files are grey, and what is closed or not
    /// reached is striped. A chosen file is darker and outlined; while a file type is chosen every
    /// other tile is dimmed. The tiles take the keyboard focus in size order.
    /// </summary>
    private void DrawMap(DiskNode root, List<DiskTile> tiles, bool live)
    {
        // A redraw (a measured size came in, the scan counted more) keeps the focus on the same tile.
        var hadFocus = Map.IsKeyboardFocusWithin;
        var focused = (Keyboard.FocusedElement as Button)?.Tag as DiskTile;
        Map.Children.Clear();
        if (_mapFolder == null || MapView.Visibility != Visibility.Visible || Map.ActualWidth < 20 || Map.ActualHeight < 20) { return; }
        MapDraws++;
        var folder = _mapFolder;
        MapPath.Text = DiskText.ShortFolder(folder.Path, MapPathChars());
        MapPath.ToolTip = folder.Path;
        // The folder's size is read once: while the scan runs it grows between two reads.
        var folderSize = folder.Allocated;
        _mapWaiting = false;
        var striped = tiles.Where(t => t.Kind == DiskTileKind.Rest).Sum(t => t.Bytes);
        MapSize.Text = DiskSize.Text(folderSize) + (live && !folder.Finished ? " so far" : "") + (striped > 0 ? " + " + DiskSize.Text(striped) + " striped" : "");
        MapSize.ToolTip = striped > 0 ? DiskSize.Text(folderSize) + " in the folders and files read; " + DiskSize.Text(striped) + " more in use outside them, drawn striped." : null;
        MapUp.IsEnabled = folder.Parent != null;
        if (tiles.Count == 0) { return; }
        var rects = Treemap.Layout(tiles.Select(t => (double)t.Bytes).ToList(), new Rect(0, 0, Map.ActualWidth, Map.ActualHeight), DiskMap.Whole(folderSize, tiles));
        var palette = DiskMapPalette.From(key => Map.TryFindResource(key), SystemParameters.HighContrast);
        var focus = Map.TryFindResource("FocusOutline") as Style;
        var template = TileTemplate();
        Brush hatched = null;
        Button first = null;
        Button again = null;
        var folders = 0;
        for (var i = 0; i < tiles.Count && i < rects.Count; i++)
        {
            var tile = tiles[i];
            var rect = rects[i];
            // Every folder tile counts for the colours, also one too small to draw: the colours stay in size order.
            var order = tile.Kind == DiskTileKind.Folder ? folders++ : -1;
            if (rect.Width < 2 || rect.Height < 2) { continue; }
            // While the scan runs the map has no file tiles yet: nothing to mark.
            tile.Mark = live ? DiskTileMark.None : MarkOf(tile);
            tile.Fill = tile.Kind switch
            {
                DiskTileKind.Folder => Frozen(palette.Fill(order)),
                DiskTileKind.File or DiskTileKind.Files => Frozen(palette.Neutral),
                _ => hatched ??= palette.Hatched(),
            };
            var size = DiskSize.Text(tile.Bytes);
            tile.Tip = TileTip(tile, folder, size, live);
            var node = tile.Node;
            var canOpen = tile.Kind == DiskTileKind.Folder && node.Access is DiskAccess.Open or DiskAccess.Partial && node.Folders.Count > 0;
            var button = new Button
            {
                Width = Math.Max(0, rect.Width - 2),
                Height = Math.Max(0, rect.Height - 2),
                Cursor = Cursors.Hand,
                TabIndex = i,
                Tag = tile,
                FocusVisualStyle = focus,
                Template = template,
                // A name and size on a tile with room for both, the name alone on a smaller one; the smallest say it in their tooltip.
                Content = rect.Width > 60 && rect.Height > 30 ? new TextBlock { Text = tile.Name + Environment.NewLine + size, FontSize = 11, Margin = new Thickness(6, 4, 6, 4), TextTrimming = TextTrimming.CharacterEllipsis }
                    : rect.Width > 34 && rect.Height > 17 ? new TextBlock { Text = tile.Name, FontSize = 10, Margin = new Thickness(3, 1, 3, 1), TextTrimming = TextTrimming.CharacterEllipsis }
                    : null,
            };
            ApplyLook(button, tile, palette);
            System.Windows.Automation.AutomationProperties.SetHelpText(button, tile.Kind switch
            {
                DiskTileKind.Rest when live => "Used space the scan has not counted yet. It cannot be opened.",
                DiskTileKind.Rest => "Space the scan could not put in a folder. It cannot be opened.",
                DiskTileKind.Closed => "A folder you cannot open: its size only.",
                DiskTileKind.File => "One of the largest files. Selects the file for Open in File Explorer.",
                DiskTileKind.Files => "The other files directly in this folder. Selects the folder for Open in File Explorer.",
                _ when canOpen => "Shows the folders in this folder.",
                _ => "Selects this folder for Open in File Explorer.",
            });
            if (tile.Kind != DiskTileKind.Rest)
            {
                button.Click += (_, _) => OnTile(tile, canOpen);
            }
            Canvas.SetLeft(button, rect.X + 1);
            Canvas.SetTop(button, rect.Y + 1);
            Map.Children.Add(button);
            first ??= button;
            if (focused != null && ReferenceEquals(focused.Node, node) && focused.Kind == tile.Kind && ReferenceEquals(focused.File, tile.File)) { again = button; }
        }
        _palette = palette;
        _drawnFolder = folder;
        // Closed folders are hatched like the rest tile: the legend names both when both are drawn.
        var restName = tiles.FirstOrDefault(t => t.Kind == DiskTileKind.Rest)?.Name;
        var closed = tiles.Any(t => t.Kind == DiskTileKind.Closed);
        ShowLegend(palette, hatched ?? palette.Hatched(), !closed ? restName : restName == null ? "Folders you cannot open" : restName + ", or a folder you cannot open");
        // Going into a folder with the keyboard keeps the focus on the map.
        if (hadFocus) { (again ?? first)?.Focus(); }
    }

    /// <summary>The legend below the map: a swatch for a folder, for files and (when drawn) for the striped space, in the map's own colours.</summary>
    private void ShowLegend(DiskMapPalette palette, Brush hatched, string restName)
    {
        LegendFolder.Fill = Frozen(palette.Fill(0));
        LegendFiles.Fill = Frozen(palette.Neutral);
        LegendRest.Fill = hatched;
        LegendRestText.Text = restName ?? "";
        LegendRestPart.Visibility = restName == null ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>The palette of the map drawn last, for marks changed without drawing the map again.</summary>
    private DiskMapPalette _palette;

    /// <summary>The folder the drawn map shows.</summary>
    private DiskNode _drawnFolder;

    /// <summary>
    /// The marks changed but the folder shown did not: only the tiles whose mark changed take their new
    /// look, without drawing the map again (a list gone through with the arrow keys stays quick).
    /// False when there is no drawn map of a finished scan of the folder to show.
    /// </summary>
    private bool RestyleMarks()
    {
        if (_scan == null || _palette == null || Map.Children.Count == 0 || !ReferenceEquals(_drawnFolder, _mapFolder)) { return false; }
        foreach (var button in Map.Children.OfType<Button>())
        {
            if (button.Tag is not DiskTile tile) { continue; }
            var mark = MarkOf(tile);
            if (mark == tile.Mark) { continue; }
            tile.Mark = mark;
            ApplyLook(button, tile, _palette);
        }
        return true;
    }

    /// <summary>
    /// A tile's look for its mark: a chosen tile darker with a thick outline (in high contrast, where
    /// tiles have no fill, the outline alone tells it apart), a dimmed one faint under muted text, any
    /// other its own fill; screen readers hear the mark with the name.
    /// </summary>
    internal static void ApplyLook(Button button, DiskTile tile, DiskMapPalette palette)
    {
        var chosen = tile.Mark == DiskTileMark.Chosen;
        var dimmed = tile.Mark == DiskTileMark.Dimmed;
        button.Background = chosen ? Frozen(palette.Highlight) : dimmed ? Frozen(palette.Dimmed) : tile.Fill;
        button.BorderThickness = new Thickness(chosen ? 3 : palette.Plain ? 1 : 0);
        button.SetResourceReference(Control.BorderBrushProperty, dimmed ? "TextMuted" : "TextPrimary");
        if (button.Content is TextBlock text) { text.SetResourceReference(TextBlock.ForegroundProperty, dimmed ? "TextMuted" : "TextPrimary"); }
        button.ToolTip = tile.Tip + (dimmed && tile.Kind == DiskTileKind.Files ? Environment.NewLine + "Only the largest files are matched to a file type; these files are not told apart." : "");
        System.Windows.Automation.AutomationProperties.SetName(button, tile.Name + ", " + DiskSize.Text(tile.Bytes) + (chosen ? ", chosen" : dimmed ? ", not this type" : ""));
    }

    /// <summary>
    /// A tile chosen: the tree chooses the same folder (for a file, or the folder's other files: that
    /// folder's files row, so the map stays on it). A folder with folders is shown. A file is outlined
    /// and is what Open in File Explorer acts on, as in Largest files; beside Largest files the list
    /// chooses the same file (brought into view, the focus stays on the map), so there is one selection.
    /// </summary>
    private void OnTile(DiskTile tile, bool canOpen)
    {
        var node = tile.Node;
        var file = tile.Kind == DiskTileKind.File ? tile.File : null;
        if (canOpen)
        {
            _mapFolder = node;
            _mapFile = null;
        }
        SelectInTree(node, file != null || tile.Kind == DiskTileKind.Files);
        if (file != null)
        {
            // The file chosen on the map is the one selection shown: a file type marked before gives way,
            // so the outline is on the file Open acts on. Beside File types the list lets its type go too,
            // so choosing that type again marks it (clearing it runs the list's handler before the file is set).
            if (ReferenceEquals(_view, TypesTab) && TypesList.SelectedItem != null) { TypesList.SelectedItem = null; }
            // A file the list does not show (its filter is on another type): the list lets go of its own choice,
            // so the list and File Explorer never point at two different files.
            if (ReferenceEquals(_view, FilesTab) && FilesList.SelectedItem != null && !(_fileRows?.Any(r => SameFile(r.Key as DiskFile, file)) ?? false))
            {
                FilesList.SelectedItem = null;
            }
            _mapType = null;
            _mapFile = file;
            if (ReferenceEquals(_view, FilesTab) && _fileRows?.FirstOrDefault(r => SameFile(r.Key as DiskFile, file)) is DiskListRow row)
            {
                // The list's choice marks the tile (see OnListSelection).
                FilesList.SelectedItem = row;
                FilesList.ScrollIntoView(row);
                if (!RestyleMarks()) { DrawMap(); }
                return;
            }
            _selected = file;
            UpdateOpen();
            if (!RestyleMarks()) { DrawMap(); }
            return;
        }
        // Beside another view the treemap leaves what Open acts on to that view (and to the tree, chosen above).
        if (MapActsOnOpen)
        {
            // A folder or the smaller-files tile takes the selection over: the file chosen before loses its outline.
            var hadFile = _mapFile != null;
            _mapFile = null;
            _selected = node;
            UpdateOpen();
            if (!canOpen && hadFile && !RestyleMarks()) { DrawMap(); }
        }
        if (canOpen) { DrawMap(); }
    }

    private static string TileTip(DiskTile tile, DiskNode folder, string size, bool live) => tile.Kind switch
    {
        DiskTileKind.File => tile.File.Path + Environment.NewLine + size,
        DiskTileKind.Files => folder.Path + (tile.Count < folder.OwnFileCount ? " (the other, smaller files in this folder)" : " (files in this folder)") + Environment.NewLine + size,
        DiskTileKind.Rest when live => tile.Name + Environment.NewLine + size + Environment.NewLine
            + "The drive's used space the scan has not counted yet. It shrinks as the scan goes on; what is left at the end is Windows' own space and folders you cannot open.",
        DiskTileKind.Rest => tile.Name + Environment.NewLine + size + Environment.NewLine
            + "The drive's used space that is in no folder the scan could read: folders you cannot open that have no size yet, and Windows' own space (such as the file table and restore points).",
        _ => tile.Node.Path + Environment.NewLine + size + (DiskReport.Note(tile.Node) is string note ? " · " + note : "")
            + (live && tile.Kind == DiskTileKind.Folder && !tile.Node.Finished ? Environment.NewLine + "Still counting." : ""),
    };

    /// <summary>The look of a tile: its fill and border come from the tile's button.</summary>
    private static ControlTemplate TileTemplate()
    {
        var chrome = new FrameworkElementFactory(typeof(Border));
        chrome.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
        chrome.SetValue(Border.BorderBrushProperty, new TemplateBindingExtension(Control.BorderBrushProperty));
        chrome.SetValue(Border.BorderThicknessProperty, new TemplateBindingExtension(Control.BorderThicknessProperty));
        chrome.SetValue(Border.CornerRadiusProperty, new CornerRadius(3));
        var content = new FrameworkElementFactory(typeof(ContentPresenter));
        content.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Left);
        content.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Top);
        chrome.AppendChild(content);
        return new ControlTemplate(typeof(Button)) { VisualTree = chrome };
    }
}

/// <summary>A squarified treemap: rectangles whose areas follow the sizes, as close to squares as the sizes allow.</summary>
internal static class Treemap
{
    /// <param name="whole">The size the whole area stands for; more than the sizes' sum leaves the rest of the area empty.</param>
    public static List<Rect> Layout(IList<double> sizes, Rect bounds, double whole = 0)
    {
        var result = new List<Rect>();
        var total = Math.Max(sizes.Sum(), whole);
        if (sizes.Count == 0 || total <= 0 || bounds.Width <= 0 || bounds.Height <= 0) { return result; }
        var scale = bounds.Width * bounds.Height / total;
        var areas = sizes.Select(s => s * scale).ToList();
        var free = bounds;
        var start = 0;
        while (start < areas.Count)
        {
            var side = Math.Min(free.Width, free.Height);
            var end = start + 1;
            var best = Worst(areas, start, end, side);
            while (end < areas.Count)
            {
                var next = Worst(areas, start, end + 1, side);
                if (next > best) { break; }
                best = next;
                end++;
            }
            var rowArea = 0.0;
            for (var i = start; i < end; i++) { rowArea += areas[i]; }
            var horizontal = free.Width >= free.Height;
            var thickness = side > 0 ? rowArea / side : 0;
            var offset = 0.0;
            for (var i = start; i < end; i++)
            {
                var length = thickness > 0 ? areas[i] / thickness : 0;
                result.Add(horizontal
                    ? new Rect(free.X, free.Y + offset, thickness, length)
                    : new Rect(free.X + offset, free.Y, length, thickness));
                offset += length;
            }
            free = horizontal
                ? new Rect(free.X + thickness, free.Y, Math.Max(0, free.Width - thickness), free.Height)
                : new Rect(free.X, free.Y + thickness, free.Width, Math.Max(0, free.Height - thickness));
            start = end;
        }
        return result;
    }

    private static double Worst(IList<double> areas, int start, int end, double side)
    {
        double sum = 0, max = 0, min = double.MaxValue;
        for (var i = start; i < end; i++)
        {
            sum += areas[i];
            max = Math.Max(max, areas[i]);
            min = Math.Min(min, areas[i]);
        }
        if (sum <= 0 || min <= 0) { return double.MaxValue; }
        var s2 = side * side;
        var sum2 = sum * sum;
        return Math.Max(s2 * max / sum2, sum2 / (s2 * min));
    }
}

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;
using EndpointToolbelt.Platform;
using Microsoft.Win32.SafeHandles;

namespace EndpointToolbelt.App.Core;

/// <summary>How far the scan could look into a folder.</summary>
internal enum DiskAccess
{
    /// <summary>Read: its folders and files are listed.</summary>
    Open,

    /// <summary>
    /// Not opened for this user (no right to list it, another user's profile or profile storage):
    /// shown by name, with the size the service measured when it could, never with its contents.
    /// </summary>
    Closed,

    /// <summary>A link to another place (junction, symbolic link, mount point): not followed, 0 bytes here.</summary>
    Link,

    /// <summary>Opened, but its list could not be read to the end.</summary>
    Partial,
}

/// <summary>One folder of the scan, with the totals of everything below it.</summary>
internal sealed class DiskNode
{
    private static readonly DiskNode[] NoFolders = Array.Empty<DiskNode>();
    private List<DiskNode> _folders;
    private long _allocated;
    private long _fileCount;
    private int _unread;
    private bool _listed;

    /// <summary>The folder's own name; for the top of the scan, its whole path ("C:\").</summary>
    public string Name { get; set; }

    /// <summary>
    /// The full path, built from the parents' names when asked: a large drive has hundreds of
    /// thousands of folders, and a path kept in each would weigh more than the rest of the node.
    /// </summary>
    public string Path => Parent == null ? Name : DiskScan.Join(Parent.Path, Name);

    public DiskNode Parent { get; set; }
    public DiskAccess Access { get; set; }

    /// <summary>
    /// The space on the drive of everything below this folder, in bytes. While the scan runs it
    /// grows as the folders below are read (see <see cref="DiskLive"/>); once the scan is done it is
    /// the folder's total.
    /// </summary>
    public long Allocated
    {
        get => Interlocked.Read(ref _allocated);
        set => Interlocked.Exchange(ref _allocated, value);
    }

    /// <summary>The length of everything below this folder, in bytes (more than <see cref="Allocated"/> for cloud and compressed files).</summary>
    public long Length { get; set; }

    /// <summary>The files below this folder, at every depth; while the scan runs, those counted so far.</summary>
    public long FileCount
    {
        get => Interlocked.Read(ref _fileCount);
        set => Interlocked.Exchange(ref _fileCount, value);
    }

    /// <summary>The space of the files directly in this folder.</summary>
    public long OwnFilesAllocated { get; set; }

    /// <summary>The length of the files directly in this folder.</summary>
    public long OwnFilesLength { get; set; }

    /// <summary>The files directly in this folder.</summary>
    public int OwnFileCount { get; set; }

    /// <summary>For a closed folder: the service measured its size.</summary>
    public bool Measured { get; set; }

    /// <summary>For a closed folder the service measured: parts of it could not be read, even by the service.</summary>
    public bool MeasuredInPart { get; set; }

    /// <summary>
    /// The files below this folder that the service counted in folders the user cannot open: part
    /// of <see cref="FileCount"/>, but never read, so not in the largest files or the file types.
    /// </summary>
    public long CountedFiles { get; set; }

    /// <summary>
    /// The folders directly in this one, the largest first once the scan is done; a folder without any keeps no list.
    /// While the scan runs the list is empty until the folder's own list was read, and does not change after that.
    /// </summary>
    public IReadOnlyList<DiskNode> Folders => (IReadOnlyList<DiskNode>)Volatile.Read(ref _folders) ?? NoFolders;

    /// <summary>
    /// The size is known: an open, partial or link folder, or a closed one the service measured. A
    /// measurement in part that counted nothing says nothing about the size, so it stays unknown.
    /// </summary>
    public bool SizeKnown => Access != DiskAccess.Closed || (Measured && !ZeroInPart);

    /// <summary>The service measured this closed folder in part only and counted nothing in it.</summary>
    public bool ZeroInPart => Measured && MeasuredInPart && Allocated == 0;

    /// <summary>The folder's own list was read: its folders and its own files are all known.</summary>
    public bool Listed => Volatile.Read(ref _listed);

    /// <summary>
    /// This folder and every folder below it were read: its size no longer grows (but for a
    /// closed folder the service measures later). A folder the scan does not read (closed, a
    /// link) is finished from the start.
    /// </summary>
    public bool Finished => Volatile.Read(ref _unread) == 0;

    /// <summary>The scan will read this folder: it is unfinished until it and the folders below it are read.</summary>
    internal void WillRead() => Volatile.Write(ref _unread, 1);

    /// <summary>A folder below this one will be read: this one waits for it too.</summary>
    internal void WaitFor() => Interlocked.Increment(ref _unread);

    /// <summary>
    /// The folder's own list was read: its folders are given in one go (no reader of the tree ever
    /// sees a list that is being filled), and the space of its own files is added to it and to every
    /// folder above it, so the sizes there grow while the scan runs.
    /// </summary>
    internal void Publish(List<DiskNode> folders)
    {
        Volatile.Write(ref _folders, folders?.Count > 0 ? folders : null);
        for (var up = this; up != null; up = up.Parent)
        {
            if (OwnFilesAllocated != 0) { Interlocked.Add(ref up._allocated, OwnFilesAllocated); }
            if (OwnFileCount != 0) { Interlocked.Add(ref up._fileCount, OwnFileCount); }
        }
        Volatile.Write(ref _listed, true);
    }

    /// <summary>One part this folder waits for is read (its own list, or a folder below it); the last one finishes it and tells its parent.</summary>
    internal void Done()
    {
        for (var node = this; node != null; node = node.Parent)
        {
            if (Interlocked.Decrement(ref node._unread) != 0) { return; }
        }
    }

    /// <summary>Puts the largest folder first, in place: only on the thread that shows the tree (a measured size came in).</summary>
    internal void SortFolders() => _folders?.Sort(Larger);

    /// <summary>
    /// Once the scan is done: the largest folder first, in a new list of the exact size that takes
    /// the old one's place in one write. The window may be reading the old list at that moment (a
    /// row of the tree being made), so the old list is never changed.
    /// </summary>
    internal void SortFoldersAside()
    {
        var folders = Volatile.Read(ref _folders);
        if (folders == null) { return; }
        var sorted = new List<DiskNode>(folders.Count);
        sorted.AddRange(folders);
        sorted.Sort(Larger);
        Volatile.Write(ref _folders, sorted);
    }

    /// <summary>The larger folder first; folders of the same size by name, so every sort of the same sizes gives the same order.</summary>
    internal static int Larger(DiskNode a, DiskNode b)
    {
        var bySize = b.Allocated.CompareTo(a.Allocated);
        return bySize != 0 ? bySize : StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name);
    }
}

/// <summary>
/// A scan that runs, as the view shows it while it grows: the top of the tree, and a lock the
/// scan takes while it puts the finished tree in order, so a refresh never shows a tree half way
/// between its counts and its totals. No list the view may hold is ever changed in place: a
/// folder's list is given once, and sorted into a new list at the end. A look takes no time from
/// the readers: they never wait for it.
/// </summary>
internal sealed class DiskLive
{
    private readonly object _gate = new();
    private DiskNode _root;
    private bool _done;

    /// <summary>The top of the tree, once the scan has opened it; null before.</summary>
    public DiskNode Root => Volatile.Read(ref _root);

    internal void Start(DiskNode root) => Volatile.Write(ref _root, root);

    /// <summary>
    /// Calls <paramref name="look"/> with the tree as it is now; false (and no call) while the scan
    /// puts the finished tree in order, or once it did.
    /// </summary>
    public bool TryLook(Action<DiskNode> look)
    {
        if (look == null || !Monitor.TryEnter(_gate)) { return false; }
        try
        {
            var root = Root;
            if (_done || root == null) { return false; }
            look(root);
            return true;
        }
        finally { Monitor.Exit(_gate); }
    }

    /// <summary>The scan's last step (the totals and the order) runs here, never at the same time as a look.</summary>
    internal void Finish(Action finish)
    {
        lock (_gate)
        {
            _done = true;
            finish();
        }
    }

    /// <summary>
    /// How often a reader gives the view a copy of its own largest files and file types: a little
    /// more often than the view looks, so each look finds something new.
    /// </summary>
    internal const int TallyInterval = 500;

    private DiskTallyCopy[] _tallies = Array.Empty<DiskTallyCopy>();
    private int _talliesVersion;

    /// <summary>Goes up each time a reader gives a new copy: the view merges again only when it changed.</summary>
    public int TalliesVersion => Volatile.Read(ref _talliesVersion);

    internal void Readers(int count) => Volatile.Write(ref _tallies, new DiskTallyCopy[count]);

    /// <summary>
    /// A reader's copy of its own tally, given in one write. The copy never changes after that,
    /// so the view reads it without a lock and the reader never waits for the view.
    /// </summary>
    internal void Give(int reader, DiskTallyCopy copy)
    {
        var tallies = Volatile.Read(ref _tallies);
        if (reader < 0 || reader >= tallies.Length) { return; }
        Volatile.Write(ref tallies[reader], copy);
        Interlocked.Increment(ref _talliesVersion);
    }

    /// <summary>
    /// The largest files and the file types counted so far, merged from the readers' last copies:
    /// at most <paramref name="largest"/> files, the largest first, and the types the largest first.
    /// Only files in folders the user can open are ever counted, as in the scan's result.
    /// </summary>
    public (List<DiskFile> Largest, List<DiskFileType> Types) Tallies(int largest = DiskScan.LargestKept)
    {
        var files = new List<DiskFile>();
        var types = new Dictionary<string, DiskFileType>(StringComparer.OrdinalIgnoreCase);
        foreach (var copy in Volatile.Read(ref _tallies))
        {
            if (copy == null) { continue; }
            files.AddRange(copy.Largest);
            foreach (var type in copy.Types)
            {
                if (!types.TryGetValue(type.Extension, out var sum)) { types[type.Extension] = sum = new DiskFileType { Extension = type.Extension }; }
                sum.Count += type.Count;
                sum.Allocated += type.Allocated;
            }
        }
        // In the list's order (files of the same size by path), as in the scan's result: once every
        // file is counted, the same files in the same order.
        files.Sort(DiskTopFiles.Order);
        if (files.Count > largest) { files.RemoveRange(largest, files.Count - largest); }
        var sorted = types.Values.ToList();
        sorted.Sort((a, b) =>
        {
            var bySize = b.Allocated.CompareTo(a.Allocated);
            return bySize != 0 ? bySize : StringComparer.OrdinalIgnoreCase.Compare(a.Extension, b.Extension);
        });
        return (files, sorted);
    }
}

/// <summary>A copy of one reader's largest files and file types, for the view while the scan runs; never changed once made.</summary>
internal sealed class DiskTallyCopy
{
    public DiskTallyCopy(DiskFile[] largest, DiskFileType[] types)
    {
        Largest = largest;
        Types = types;
    }

    public DiskFile[] Largest { get; }
    public DiskFileType[] Types { get; }
}

/// <summary>
/// The largest files met so far, at most a fixed number: a min-heap, so the smallest kept file is at
/// hand and a file below it costs one comparison. Files of the same size are ranked by path (the
/// first in ordinal order, case ignored, ranks higher), so which files are kept, and their order,
/// do not depend on the order the readers met them: a merge of several readers' lists, live or at
/// the end, gives the same list.
/// </summary>
internal sealed class DiskTopFiles
{
    private readonly int _max;
    private DiskFile[] _heap = new DiskFile[64];
    private int _count;

    public DiskTopFiles(int max) => _max = Math.Max(1, max);

    public int Count => _count;

    /// <summary>The size of the smallest kept file once the list is full (a smaller file is not kept); long.MinValue while there is room.</summary>
    public long Floor => _count >= _max ? _heap[0].Allocated : long.MinValue;

    public void Add(DiskFile file)
    {
        if (file == null) { return; }
        if (_count >= _max)
        {
            if (Rank(file, _heap[0]) <= 0) { return; }
            _heap[0] = file;
            Down(0);
            return;
        }
        if (_count == _heap.Length) { Array.Resize(ref _heap, Math.Min(_max, _heap.Length * 2)); }
        _heap[_count] = file;
        Up(_count++);
    }

    /// <summary>The order of the list: the larger file first, of the same size the first path (ordinal, case ignored).</summary>
    public static int Order(DiskFile a, DiskFile b)
    {
        var bySize = b.Allocated.CompareTo(a.Allocated);
        return bySize != 0 ? bySize : StringComparer.OrdinalIgnoreCase.Compare(a.Path, b.Path);
    }

    // Below 0: a ranks lower than b (it would leave first when the list is full).
    private static int Rank(DiskFile a, DiskFile b) => Order(b, a);

    /// <summary>The files kept, in no order, in a new array.</summary>
    public DiskFile[] Copy()
    {
        var copy = new DiskFile[_count];
        Array.Copy(_heap, copy, _count);
        return copy;
    }

    /// <summary>The files kept in the list's order (<see cref="Order"/>): the largest first.</summary>
    public List<DiskFile> Descending()
    {
        var files = Copy();
        Array.Sort(files, Order);
        return files.ToList();
    }

    /// <summary>The files kept, the lowest ranked first.</summary>
    public IEnumerable<DiskFile> Ascending()
    {
        var files = Copy();
        Array.Sort(files, Rank);
        return files;
    }

    private void Up(int i)
    {
        while (i > 0)
        {
            var parent = (i - 1) / 2;
            if (Rank(_heap[i], _heap[parent]) >= 0) { return; }
            (_heap[i], _heap[parent]) = (_heap[parent], _heap[i]);
            i = parent;
        }
    }

    private void Down(int i)
    {
        while (true)
        {
            var left = 2 * i + 1;
            if (left >= _count) { return; }
            var least = left + 1 < _count && Rank(_heap[left + 1], _heap[left]) < 0 ? left + 1 : left;
            if (Rank(_heap[least], _heap[i]) >= 0) { return; }
            (_heap[i], _heap[least]) = (_heap[least], _heap[i]);
            i = least;
        }
    }
}

/// <summary>How hard the scan reads the drive.</summary>
internal enum DiskScanMode
{
    /// <summary>As fast as the drive allows: several readers at normal priority.</summary>
    Normal,

    /// <summary>Two readers at background priority (low disk and processor priority): slower, and the PC stays responsive.</summary>
    Light,
}

/// <summary>The scan's mode, which the user may change while the scan runs; every reader looks at it before each folder.</summary>
internal sealed class DiskScanPace
{
    /// <summary>The readers a light scan keeps at work.</summary>
    public const int LightReaders = 2;

    private int _mode;

    public DiskScanMode Mode
    {
        get => (DiskScanMode)Volatile.Read(ref _mode);
        set => Volatile.Write(ref _mode, (int)value);
    }

    public bool Light => Mode == DiskScanMode.Light;

    /// <summary>How many of <paramref name="readers"/> may read now.</summary>
    public int Allowed(int readers) => Light ? Math.Min(readers, LightReaders) : readers;
}

/// <summary>
/// The file IDs the scan has met, for counting a hard-linked file once: a set of nonzero numbers
/// in plain arrays (about 16 bytes a file, where a concurrent dictionary takes some 50), split
/// into parts with a lock each so the readers seldom wait for one another.
/// </summary>
internal sealed class FileIdSet
{
    private const int PartCount = 64;
    private readonly Part[] _parts = new Part[PartCount];

    public FileIdSet()
    {
        for (var i = 0; i < PartCount; i++) { _parts[i] = new Part(); }
    }

    /// <summary>Adds a file ID; true when the set did not hold it yet. 0 is no ID and is never held.</summary>
    public bool Add(long id)
    {
        if (id == 0) { return true; }
        var hash = Mix(id);
        var part = _parts[(int)(hash % PartCount)];
        lock (part) { return part.Add(id); }
    }

    public long Count
    {
        get
        {
            long count = 0;
            foreach (var part in _parts) { lock (part) { count += part.Count; } }
            return count;
        }
    }

    /// <summary>The slots the set holds in all, for a test of its weight.</summary>
    internal long Slots
    {
        get
        {
            long slots = 0;
            foreach (var part in _parts) { lock (part) { slots += part.Slots; } }
            return slots;
        }
    }

    public void Clear()
    {
        foreach (var part in _parts) { lock (part) { part.Clear(); } }
    }

    // Spreads the IDs (which count up on a volume) over the parts and the slots.
    private static ulong Mix(long id)
    {
        var x = (ulong)id;
        x ^= x >> 33;
        x *= 0xFF51AFD7ED558CCDUL;
        x ^= x >> 33;
        x *= 0xC4CEB9FE1A85EC53UL;
        x ^= x >> 33;
        return x;
    }

    private sealed class Part
    {
        private long[] _slots = new long[16];

        public int Count { get; private set; }
        public int Slots => _slots.Length;

        public bool Add(long id)
        {
            if ((Count + 1) * 4 > _slots.Length * 3) { Grow(); }
            if (!Put(_slots, id)) { return false; }
            Count++;
            return true;
        }

        public void Clear()
        {
            _slots = new long[16];
            Count = 0;
        }

        private void Grow()
        {
            var bigger = new long[_slots.Length * 2];
            foreach (var id in _slots)
            {
                if (id != 0) { Put(bigger, id); }
            }
            _slots = bigger;
        }

        private static bool Put(long[] slots, long id)
        {
            var mask = slots.Length - 1;
            var i = (int)((Mix(id) / PartCount) & (ulong)mask);
            while (true)
            {
                var held = slots[i];
                if (held == 0)
                {
                    slots[i] = id;
                    return true;
                }
                if (held == id) { return false; }
                i = (i + 1) & mask;
            }
        }
    }
}

/// <summary>One of the largest files.</summary>
internal sealed class DiskFile
{
    public string Path { get; set; }
    // By the last backslash: a name with a character .NET calls invalid in a path is still a name here.
    public string Name => Path.Substring(Path.LastIndexOf('\\') + 1);
    public string Folder => Path.LastIndexOf('\\') <= 2 ? Path.Substring(0, 3) : Path.Substring(0, Path.LastIndexOf('\\'));
    public long Allocated { get; set; }
    public long Length { get; set; }

    /// <summary>When the file was last changed (UTC); null when unknown.</summary>
    public DateTime? WrittenUtc { get; set; }

    /// <summary>The file belongs to Windows itself (the page file, the hibernation file, a file in the Windows folder): not one to delete yourself.</summary>
    public bool OfWindows => Ui.DiskText.OfWindows(Path);
}

/// <summary>The files of one extension.</summary>
internal sealed class DiskFileType
{
    public string Extension { get; set; }
    public long Count { get; set; }
    public long Allocated { get; set; }

    /// <summary>The extension a file is counted under: from the last dot, 2 to 16 characters with the dot; otherwise none ("").</summary>
    public static string ExtensionOf(string name)
    {
        var dot = name?.LastIndexOf('.') ?? -1;
        var extension = dot <= 0 ? "" : name.Substring(dot);
        return extension.Length < 2 || extension.Length > 16 ? "" : extension;
    }
}

/// <summary>What the scan has done so far, for the progress line.</summary>
internal sealed class DiskProgress
{
    public long Files { get; set; }
    public long Folders { get; set; }
    public long Allocated { get; set; }
    public string Current { get; set; }
}

/// <summary>The folder reader behind the scan; tests hand in one of their own.</summary>
internal interface IDiskSource
{
    IDisposable OpenRoot(string root, out DiskWalkRefusal refusal);
    IDisposable OpenChild(IDisposable parent, string name, out DiskWalkRefusal refusal);
    List<DiskWalkEntry> List(IDisposable folder, out DiskWalkRefusal refusal);
}

/// <summary>The real folder reader (<see cref="DiskWalk"/>), under the signed-in user's own rights.</summary>
internal sealed class NativeDiskSource : IDiskSource
{
    /// <summary>
    /// A drive's root, or a folder reached part by part without passing a link. A folder whose long
    /// path is not the one the app checked (a part was swapped since) is refused as a link.
    /// </summary>
    public IDisposable OpenRoot(string root, out DiskWalkRefusal refusal)
    {
        if (root == null || root.Length <= 3) { return DiskWalk.OpenRoot(root, false, out refusal); }
        var handle = DiskWalk.OpenFolderWithoutLinks(root, out var path, out refusal);
        if (handle != null && !string.Equals(path, root.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
        {
            handle.Dispose();
            refusal = DiskWalkRefusal.Link;
            return null;
        }
        return handle;
    }

    public IDisposable OpenChild(IDisposable parent, string name, out DiskWalkRefusal refusal)
    {
        var handle = DiskWalk.OpenChild((SafeFileHandle)parent, name, false, out refusal);
        if (handle != null && !DiskWalk.IsPlainFolder(handle))
        {
            handle.Dispose();
            refusal = DiskWalkRefusal.Link;
            return null;
        }
        return handle;
    }

    public List<DiskWalkEntry> List(IDisposable folder, out DiskWalkRefusal refusal) => DiskWalk.List((SafeFileHandle)folder, out refusal);
}

/// <summary>
/// The disk space analysis of one drive, under the signed-in user's own rights. Every folder the
/// user may list is read with its folders and files; a folder the user may not list, another
/// user's profile and profile storage are closed: they keep their name, and their size comes from
/// the service, never their contents. Links are not followed; a hard-linked file is counted once.
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001", Justification = "The readers' signal is disposed when Read ends; a scan is a result, not a resource.")]
internal sealed class DiskScan
{
    /// <summary>The largest files kept for the list and the export.</summary>
    public const int LargestKept = 1000;

    public string Drive { get; private set; }
    public DiskNode Root { get; private set; }
    public List<DiskFile> Largest { get; private set; } = new();
    public List<DiskFileType> Types { get; private set; } = new();
    public List<DiskNode> Closed { get; } = new();
    public long Files => _files;
    public long FolderCount => _folders;
    public int Links => _links;
    public int PartialFolders => _partial;
    public long DriveTotal { get; set; }
    public long DriveFree { get; set; }
    public DateTime FinishedUtc { get; private set; }

    /// <summary>The service measured the closed folders for this scan (whether or not each one took a size).</summary>
    public bool ServiceAnswered { get; set; }

    /// <summary>Why the service gave no sizes, in the user's words; null when it did, or was not asked yet.</summary>
    public string ServiceNote { get; set; }

    /// <summary>The space in use on the drive that the scan did not reach: closed folders without a size, and Windows' own space (the file table, shadow copies).</summary>
    public long NotReached => IsFolder ? 0 : Math.Max(0, DriveTotal - DriveFree - Root.Allocated);

    /// <summary>The scan is of one folder, not of a whole drive.</summary>
    public bool IsFolder => Drive != null && Drive.Length > 3;

    /// <summary>The space the views and the page measure shares against: the used space of the drive, or the folder's own size.</summary>
    public long Whole => IsFolder ? Root.Allocated : Math.Max(0, DriveTotal - DriveFree);

    /// <summary>The closed folders the service has not given a size for (also one it measured in part and counted nothing in).</summary>
    public int ClosedWithoutSize => Closed.Count(c => !c.SizeKnown);

    /// <summary>
    /// The folders whose size is not all known: closed without a size, read in part, or measured in part
    /// by the service (their size is at least what is shown). Zero only when every byte is accounted for.
    /// </summary>
    public int NotReadInFull => ClosedWithoutSize + PartialFolders + Closed.Count(c => c.SizeKnown && c.MeasuredInPart);

    /// <summary>The files the service counted in closed folders: counted, never read.</summary>
    public long CountedFiles => Root?.CountedFiles ?? 0;

    /// <summary>
    /// Folders read at the same time. Opening and listing a folder is mostly waiting (the file
    /// system, an antivirus that looks along), so more readers than processors still help.
    /// </summary>
    public static readonly int Readers = Math.Max(4, Math.Min(16, Environment.ProcessorCount * 2));

    /// <summary>
    /// Folders kept open for a reader at most. Beyond this a reader reads the folders it finds
    /// itself, one after the other, so a very wide folder does not leave thousands of handles open.
    /// </summary>
    public const int MaxOpen = 512;

    /// <summary>
    /// The readers' priority: just below the window's, so the window (its input, its drawing and the
    /// helper's movement) goes first when the processors are busy. The readers mostly wait for the
    /// drive, so they lose little; a light scan lowers them further (background mode).
    /// </summary>
    internal const ThreadPriority ReaderPriority = ThreadPriority.BelowNormal;

    // A hard-linked file counts at the first of its names the scan meets.
    private readonly FileIdSet _seen = new();
    private Dictionary<string, DiskNode> _closedByPath;
    private DiskScanPace _pace;
    private int _readers;
    private readonly Tally _total = new(-1);
    private DiskLive _live;
    private long _files;
    private long _folders;
    private long _bytes;
    private int _links;
    private int _partial;
    private readonly Stopwatch _sinceReport = Stopwatch.StartNew();
    private int _reporting;
    private IProgress<DiskProgress> _progress;
    private CancellationToken _token;
    private HashSet<string> _closed;
    private IDiskSource _source;

    /// <summary>
    /// What one reader collects on its own (file types and the largest files), with no lock: merged
    /// at the end, and while the view looks, given to it as a copy every half second or so.
    /// </summary>
    private sealed class Tally
    {
        public readonly DiskTopFiles Largest = new(LargestKept);
        public readonly Dictionary<string, DiskFileType> Types = new(StringComparer.OrdinalIgnoreCase);
        // The first copy goes at the first folder read; then at most every TallyInterval.
        private int _given = unchecked(Environment.TickCount - DiskLive.TallyInterval);
        private bool _changed;

        public Tally(int index) => Index = index;

        /// <summary>The reader's number, its place in the view's copies.</summary>
        public int Index { get; }

        public void Keep(string folder, DiskWalkEntry entry)
        {
            _changed = true;
            var extension = DiskFileType.ExtensionOf(entry.Name);
            if (!Types.TryGetValue(extension, out var type)) { Types[extension] = type = new DiskFileType { Extension = extension }; }
            type.Count++;
            type.Allocated += entry.Allocated;
            // Below the smallest kept size no path is made: most files of a drive never reach the list.
            if (entry.Allocated < Largest.Floor) { return; }
            Add(new DiskFile { Path = Join(folder, entry.Name), Allocated = entry.Allocated, Length = entry.Length, WrittenUtc = Written(entry.Written) });
        }

        public void Add(DiskFile file) => Largest.Add(file);

        public void MergeInto(Tally total)
        {
            foreach (var type in Types.Values)
            {
                if (!total.Types.TryGetValue(type.Extension, out var sum)) { total.Types[type.Extension] = sum = new DiskFileType { Extension = type.Extension }; }
                sum.Count += type.Count;
                sum.Allocated += type.Allocated;
            }
            foreach (var file in Largest.Ascending()) { total.Add(file); }
        }

        /// <summary>Gives the view a copy when something changed and the last copy is old enough; on the reader's own thread.</summary>
        public void GiveIfDue(DiskLive live)
        {
            if (live == null || !_changed || unchecked(Environment.TickCount - _given) < DiskLive.TallyInterval) { return; }
            _given = Environment.TickCount;
            _changed = false;
            var types = new DiskFileType[Types.Count];
            var i = 0;
            foreach (var type in Types.Values) { types[i++] = new DiskFileType { Extension = type.Extension, Count = type.Count, Allocated = type.Allocated }; }
            live.Give(Index, new DiskTallyCopy(Largest.Copy(), types));
        }
    }

    /// <summary>A folder that is open and waits to be read.</summary>
    private readonly struct Work
    {
        public Work(DiskNode node, IDisposable handle, int depth)
        {
            Node = node;
            Handle = handle;
            Depth = depth;
        }

        public DiskNode Node { get; }
        public IDisposable Handle { get; }
        public int Depth { get; }
    }

    // The folders opened and not yet read. Taken last-in first-out, so the scan goes deep first and
    // few folders stay open at a time.
    private readonly ConcurrentStack<Work> _work = new();
    private readonly SemaphoreSlim _ready = new(0);
    private int _pending;
    private Exception _failure;

    /// <summary>Scans the drive (or folder) under <paramref name="root"/>, "C:\\" for a drive.</summary>
    /// <param name="pace">The mode to read in, which may change while the scan runs; null reads in the normal mode.</param>
    /// <param name="live">Where the view looks at the tree while it grows; null when nobody looks.</param>
    public static DiskScan Read(string root, HashSet<string> closed, IProgress<DiskProgress> progress, CancellationToken token, IDiskSource source = null, bool parallel = true, DiskScanPace pace = null, DiskLive live = null)
    {
        var scan = new DiskScan
        {
            Drive = root,
            _closed = closed ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase),
            _progress = progress,
            _token = token,
            _source = source ?? new NativeDiskSource(),
            _pace = pace ?? new DiskScanPace(),
            _live = live,
        };
        scan.Root = new DiskNode { Name = root };
        var handle = scan._source.OpenRoot(root, out var refusal);
        if (handle == null) { throw new IOException(root + " could not be read (" + refusal + ")."); }
        scan.Root.WillRead();
        live?.Start(scan.Root);
        scan.Push(new Work(scan.Root, handle, 0));

        // Every reader takes the next open folder, reads it, and leaves its folders open for the next.
        var readers = scan._readers = parallel ? Readers : 1;
        live?.Readers(readers);
        var tallies = new Tally[readers];
        var threads = new Thread[readers];
        for (var i = 0; i < readers; i++)
        {
            var own = tallies[i] = new Tally(i);
            var index = i;
            // A reader may read a run of folders one inside the other on its own (see MaxOpen): room for that depth.
            threads[i] = new Thread(() => scan.ReadLoop(index, own), 1024 * 1024) { IsBackground = true, Name = "Disk scan reader", Priority = ReaderPriority };
            threads[i].Start();
        }
        foreach (var thread in threads) { thread.Join(); }
        scan._ready.Dispose();
        while (scan._work.TryPop(out var left)) { left.Handle.Dispose(); }
        if (scan._failure != null) { System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(scan._failure).Throw(); }
        token.ThrowIfCancellationRequested();

        foreach (var tally in tallies) { tally.MergeInto(scan._total); }
        // Never while the view looks at the tree: the totals are made again and every list is replaced by a sorted one.
        if (live != null) { live.Finish(() => Sum(scan.Root)); }
        else { Sum(scan.Root); }
        scan.Largest = scan._total.Largest.Descending();
        scan.Types = scan._total.Types.Values.OrderByDescending(t => t.Allocated).ToList();
        scan.FinishedUtc = DateTime.UtcNow;
        scan._seen.Clear();
        return scan;
    }

    /// <summary>Folders deeper than this are not read: the tree view and the report walk the tree, and no real drive goes this deep.</summary>
    public const int MaxDepth = 256;

    private void Push(Work work)
    {
        Interlocked.Increment(ref _pending);
        _work.Push(work);
        _ready.Release();
    }

    private void ReadLoop(int index, Tally tally)
    {
        var background = false;
        try
        {
            ReadLoop(index, tally, ref background);
        }
        finally
        {
            if (background) { ThreadMode.Background(false); }
        }
    }

    private void ReadLoop(int index, Tally tally, ref bool background)
    {
        while (true)
        {
            // The mode may change at any time: a light scan reads at background priority, with two readers.
            // The state is taken as asked whether or not Windows agreed, so a refusal is not asked again at every folder.
            var light = _pace.Light;
            if (light != background)
            {
                ThreadMode.Background(light);
                background = light;
            }
            if (index >= _pace.Allowed(_readers))
            {
                // Resting: this reader takes no folder (and no signal meant for another reader) until the mode is normal again.
                if (Volatile.Read(ref _pending) == 0 || Volatile.Read(ref _failure) != null || _token.IsCancellationRequested) { return; }
                tally.GiveIfDue(_live);
                Thread.Sleep(50);
                continue;
            }

            // Wait for an open folder, or for the end: no folder left and none being read.
            if (!_ready.Wait(50))
            {
                if (Volatile.Read(ref _pending) == 0 || Volatile.Read(ref _failure) != null || _token.IsCancellationRequested) { return; }
                // Waiting for a folder: what this reader counted since its last copy is not held back.
                tally.GiveIfDue(_live);
                continue;
            }
            if (!_work.TryPop(out var work))
            {
                if (Volatile.Read(ref _pending) == 0) { return; }
                continue;
            }
            try
            {
                if (Volatile.Read(ref _failure) == null && !_token.IsCancellationRequested) { Read(work, tally); }
            }
#pragma warning disable CA1031 // A reader's failure stops the scan and is raised on the scan's own thread.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                Interlocked.CompareExchange(ref _failure, ex, null);
            }
            finally
            {
                work.Handle.Dispose();
                if (Interlocked.Decrement(ref _pending) == 0)
                {
                    // The last folder is read: wake every reader so each sees the end.
                    _ready.Release(_readers);
                }
            }
        }
    }

    /// <summary>
    /// Reads one open folder: its files are counted, its folders opened and left for a reader. Its
    /// folders and the space of its files become visible to the view at once when its list is read.
    /// </summary>
    private void Read(Work work, Tally tally)
    {
        List<DiskNode> found = null;
        try
        {
            Read(work, tally, ref found);
        }
        finally
        {
            work.Node.Publish(found);
            work.Node.Done();
        }
        // The view's copy of this reader's largest files and types, now and then (never per file).
        tally.GiveIfDue(_live);
    }

    private void Read(Work work, Tally tally, ref List<DiskNode> found)
    {
        var folder = work.Node;
        var folderPath = folder.Path;
        Interlocked.Increment(ref _folders);
        if (work.Depth >= MaxDepth)
        {
            folder.Access = DiskAccess.Partial;
            Interlocked.Increment(ref _partial);
            return;
        }
        var entries = _source.List(work.Handle, out var refusal);
        if (refusal != DiskWalkRefusal.None)
        {
            if (refusal == DiskWalkRefusal.AccessDenied && entries.Count == 0)
            {
                folder.Access = DiskAccess.Closed;
                lock (Closed) { Closed.Add(folder); }
                return;
            }
            folder.Access = DiskAccess.Partial;
            Interlocked.Increment(ref _partial);
        }
        foreach (var entry in entries.OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase))
        {
            if (_token.IsCancellationRequested) { return; }
            if (!entry.IsFolder)
            {
                Interlocked.Increment(ref _files);
                folder.OwnFileCount++;
                if (!_seen.Add(entry.FileId)) { continue; }
                folder.OwnFilesAllocated += entry.Allocated;
                folder.OwnFilesLength += entry.Length;
                tally.Keep(folderPath, entry);
                Interlocked.Add(ref _bytes, entry.Allocated);
                Report(folderPath);
                continue;
            }
            var path = Join(folderPath, entry.Name);
            var child = new DiskNode { Name = entry.Name, Parent = folder };
            if (entry.IsLink)
            {
                child.Access = DiskAccess.Link;
                Interlocked.Increment(ref _links);
            }
            else if (DiskScopes.IsClosed(_closed, path))
            {
                child.Access = DiskAccess.Closed;
                lock (Closed) { Closed.Add(child); }
            }
            else
            {
                var sub = _source.OpenChild(work.Handle, entry.Name, out var why);
                if (sub == null && why == DiskWalkRefusal.NotFound) { continue; }
                if (sub == null && why == DiskWalkRefusal.Link)
                {
                    child.Access = DiskAccess.Link;
                    Interlocked.Increment(ref _links);
                }
                else if (sub == null)
                {
                    child.Access = DiskAccess.Closed;
                    lock (Closed) { Closed.Add(child); }
                }
                else
                {
                    // This folder is finished only when the one below it is.
                    child.WillRead();
                    folder.WaitFor();
                    if (Volatile.Read(ref _pending) >= MaxOpen)
                    {
                        // Enough folders wait already: this one is read here and now, and closed again.
                        try { Read(new Work(child, sub, work.Depth + 1), tally); }
                        finally { sub.Dispose(); }
                    }
                    else
                    {
                        Push(new Work(child, sub, work.Depth + 1));
                    }
                }
            }
            // Only this folder's reader adds to its list of folders, which the view sees once it is complete.
            (found ??= new List<DiskNode>()).Add(child);
        }
    }

    /// <summary>The totals of every folder from its files and its folders, the largest folder first; once, after the scan.</summary>
    private static void Sum(DiskNode root)
    {
        // Folders in the order they were found, parents before children; summed from the end.
        var order = new List<DiskNode> { root };
        for (var i = 0; i < order.Count; i++) { order.AddRange(order[i].Folders); }
        for (var i = order.Count - 1; i >= 0; i--)
        {
            var node = order[i];
            if (node.Access == DiskAccess.Closed || node.Access == DiskAccess.Link) { continue; }
            node.Allocated = node.OwnFilesAllocated + node.Folders.Sum(f => f.Allocated);
            node.Length = node.OwnFilesLength + node.Folders.Sum(f => f.Length);
            node.FileCount = node.OwnFileCount + node.Folders.Sum(f => f.FileCount);
            node.SortFoldersAside();
        }
    }

    private void Report(string current)
    {
        if (_progress == null || _sinceReport.ElapsedMilliseconds < 150 || Interlocked.Exchange(ref _reporting, 1) == 1) { return; }
        try
        {
            _sinceReport.Restart();
            _progress.Report(new DiskProgress { Files = Interlocked.Read(ref _files), Folders = Interlocked.Read(ref _folders), Allocated = Interlocked.Read(ref _bytes), Current = current });
        }
        finally { Interlocked.Exchange(ref _reporting, 0); }
    }

    /// <summary>A Windows file time (UTC) as a time; null when it is 0 or out of range.</summary>
    internal static DateTime? Written(long fileTime)
    {
        if (fileTime <= 0) { return null; }
        try { return DateTime.FromFileTimeUtc(fileTime); }
        catch (ArgumentOutOfRangeException) { return null; }
    }

    internal static string Join(string folder, string name) => folder.EndsWith("\\", StringComparison.Ordinal) ? folder + name : folder + "\\" + name;

    /// <summary>
    /// Gives closed folders the size the service measured. Only a folder this scan found closed
    /// takes one; the totals of its parents grow with it. Returns how many folders took a size.
    /// </summary>
    public int ApplyMeasured(IEnumerable<DiskMeasured> measured)
    {
        if (measured == null) { return 0; }
        // The closed folders by path, made once: a measurement arrives in many batches, and each
        // path is built from the folder's parents.
        _closedByPath ??= Closed.Where(c => !c.Measured).GroupBy(c => c.Path, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var grown = new HashSet<DiskNode>();
        var applied = 0;
        foreach (var item in measured)
        {
            if (item == null || item.Allocated < 0 || !_closedByPath.TryGetValue(item.Path ?? "", out var node)) { continue; }
            _closedByPath.Remove(item.Path);
            node.Measured = true;
            node.MeasuredInPart = !item.Complete;
            node.Allocated = item.Allocated;
            node.FileCount = item.Files;
            node.CountedFiles = item.Files;
            for (var up = node.Parent; up != null; up = up.Parent)
            {
                up.Allocated += item.Allocated;
                up.FileCount += item.Files;
                up.CountedFiles += item.Files;
                grown.Add(up);
            }
            applied++;
        }
        // Only the folders whose folders grew are put in order again.
        foreach (var folder in grown) { folder.SortFolders(); }
        return applied;
    }

    /// <summary>Every folder of the scan, depth first.</summary>
    public IEnumerable<DiskNode> AllFolders()
    {
        var stack = new Stack<DiskNode>();
        stack.Push(Root);
        while (stack.Count > 0)
        {
            var node = stack.Pop();
            yield return node;
            for (var i = node.Folders.Count - 1; i >= 0; i--) { stack.Push(node.Folders[i]); }
        }
    }
}

/// <summary>
/// Background mode for the calling thread: Windows then reads and writes for it at low priority
/// and gives it the processor last, so the rest of the PC goes first.
/// </summary>
internal static class ThreadMode
{
    private const int BackgroundBegin = 0x00010000;
    private const int BackgroundEnd = 0x00020000;

    /// <summary>Starts or ends background mode; false when Windows refused it.</summary>
    public static bool Background(bool on) => SetThreadPriority(GetCurrentThread(), on ? BackgroundBegin : BackgroundEnd);

    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetThreadPriority(IntPtr thread, int priority);

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentThread();
}

/// <summary>One closed folder the service measured: its path, its space, its files and whether it read all of it.</summary>
internal sealed class DiskMeasured
{
    public string Path { get; set; }
    public long Allocated { get; set; }
    public long Files { get; set; }
    public bool Complete { get; set; }
}

/// <summary>Sizes in the words of the app: "18.4 GB", "912 MB", "0 bytes".</summary>
internal static class DiskSize
{
    public static string Text(long bytes)
    {
        if (bytes < 1024) { return bytes == 1 ? "1 byte" : bytes.ToString(CultureInfo.InvariantCulture) + " bytes"; }
        string[] units = { "KB", "MB", "GB", "TB", "PB" };
        double value = bytes;
        var unit = -1;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }
        return value.ToString(value >= 100 ? "0" : "0.0", CultureInfo.InvariantCulture) + " " + units[unit];
    }

    /// <summary>A share in percent with one decimal ("39.7 %").</summary>
    public static string Share(long part, long whole) =>
        whole <= 0 || part <= 0 ? "0 %" : (100.0 * part / whole).ToString("0.0", CultureInfo.InvariantCulture) + " %";

    /// <summary>A share from 0 to 1, for a bar.</summary>
    public static double Fraction(long part, long whole) => whole <= 0 || part <= 0 ? 0 : Math.Min(1, (double)part / whole);
}

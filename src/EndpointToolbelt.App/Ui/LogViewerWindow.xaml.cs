using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using EndpointToolbelt.App.Core;
using EndpointToolbelt.Platform;
using Microsoft.Win32;

namespace EndpointToolbelt.App.Ui;

/// <summary>
/// The log viewer: a log reader in a window of its own, for a log file, a saved event log, a support
/// or MDM diagnostics package, or the technical log of the run on the main window. It reads only:
/// it opens a file with shared read access, so a log another program is writing opens, and never
/// writes, moves or deletes a file. An event log in a package is unpacked to a temporary folder of
/// its own for the time it takes to read it.
/// </summary>
public partial class LogViewerWindow : Window
{
    private static readonly string ExplorerPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");

    private readonly LogRowList _rows = new();
    private readonly LogDocument _document = new();
    private readonly DispatcherTimer _follow;
    private readonly bool _runMode;
    private LogFileReader _reader;
    private LogFilter _filter = LogFilter.All;
    private LogQuery _query = LogQuery.Parse("");

    // The search whose result the list shows, and its words: the one typed (_query) takes its place when its result is ready.
    private LogQuery _shownQuery = LogQuery.Parse("");
    private string _shownText = "";
    private bool _hideNoise = true;
    // The package the window shows, or whose file it shows; null for anything else.
    private string _packagePath;

    // The file of the package that is shown, or null while the package itself (or no package) is shown.
    private string _packageItem;

    // The file to select once the package is shown again: the one the user came back from.
    private string _packageReturn;

    // The search of the package itself, put back when the package is shown again.
    private string _packageSearch;
    // The name of what is shown when it is not a followed file (a package, a file in it, an event log).
    private string _sourceName = "";
    // A note on what is shown: a vendor's unpublished format, a file that is not text, a cut event log.
    private string _note = "";

    // Bytes passed over while following a log that grew faster than one read takes.
    private long _skipped;
    // Find instead of filter: the search marks the entries it finds and the others stay.
    private bool _findMode;

    // Whether the rows on screen were made in Find mode: a switch counts once its search is shown.
    private bool _shownFind;
    // The entries (by their index in the document) the search found in Find mode, and the bookmarks.
    private HashSet<int> _matches = new();
    private readonly HashSet<int> _bookmarks = new();
    // The encoding chosen for the file; null reads it from the file.
    private Encoding _encoding;
    // The open that is going on; an open that ends after a later one started is dropped.
    private object _opening;
    // The reader a read is going on for; a read of an earlier file that ends late does not clear it.
    private LogFileReader _busy;
    // Why the last matching of the search stopped early, so its rows or matches are incomplete; empty when complete.
    private string _incomplete = "";
    // The entries (by index) the filter and the search keep but that are hidden as known noise.
    private readonly List<int> _noiseHidden = new();
    private string _error = "";
    private DateTime _updated;
    private bool _closed;

    // The logs open in tabs, the one in front, and what this user keeps between sessions.
    private readonly System.Collections.ObjectModel.ObservableCollection<LogTabItem> _tabs = new();
    private LogTabItem _tab;
    private bool _switchingTab;
    private LogViewerSettings _settings = new();
    // The last session could be read at the start; otherwise its tabs stay in the settings when this window closes.
    private bool _sessionRead = true;
    // The part of a large file shown, from 0; -1 for its end, which is followed.
    private int _page = -1;
    private bool _settingPages;
    // The bookmarks (file lines) to put back once the tab's log is read.
    private List<int> _pendingMarks;
    // The logs of the merged timeline while it is shown; null otherwise.
    private List<MergePart> _merge;

    // The timeline being put together now; a newer one, a file opened or a tab chosen replaces it.
    private object _mergeBuild;

    // The followed logs of the timeline are being read.
    private bool _mergeReading;

    // Leaves the merged timeline: a timeline still being put together is not shown when it is done.
    private void LeaveMerge()
    {
        _merge = null;
        _mergeBuild = null;
        _mergeMembers = new List<LogTabItem>();
        _mergeCancel?.Cancel();
        _mergeCancel = null;
    }

    // Stops a timeline still being put together when a newer one starts or the timeline is left.
    private CancellationTokenSource _mergeCancel;

    // The tabs whose logs the timeline on screen was put together from, closed ones included.
    private List<LogTabItem> _mergeMembers = new();

    /// <summary>A viewer for log files; <paramref name="path"/> is opened at once when given.</summary>
    public LogViewerWindow(string path = null) : this(runMode: false)
    {
        Loaded += (_, _) =>
        {
            ListKnownLogs();
            _sessionRead = LogViewerSettings.TryLoad(out _settings);
            if (!string.IsNullOrEmpty(path))
            {
                if (OpenFile(path)) { Remember(new[] { path }); }
            }
            else { RestoreSession(); }
        };
        Closing += (_, _) => SaveSession();
    }

    private LogViewerWindow(bool runMode)
    {
        InitializeComponent();
        _runMode = runMode;
        // Highlight rules hold in every log viewer, the run's details too.
        if (runMode) { _settings = LogViewerSettings.Load(); }
        EntryList.ItemsSource = _rows;
        TabStrip.ItemsSource = _tabs;
        _follow = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
        _follow.Tick += (_, _) =>
        {
            if (_merge != null) { MergeMore(); } else { ReadMore(); }
        };
        _hold.Tick += (_, _) => HoldEnds();
        SourceInitialized += (_, _) => ThemeManager.ApplyTitleBar(this);
        ThemeManager.Changed += OnThemeChanged;
        Closed += (_, _) =>
        {
            // A read that is still going ends without starting the follow timer again.
            _closed = true;
            _search?.Cancel();
            _reader = null;
            _follow.Stop();
            _hold.Stop();
            ThemeManager.Changed -= OnThemeChanged;
        };
        Drop += OnDrop;
        DragOver += OnDragOver;
        PreviewKeyDown += OnWindowKey;
        var file = Visibility.Visible;
        if (runMode)
        {
            file = Visibility.Collapsed;
            AllowDrop = false;
        }
        FileBar.Visibility = file;
        FileLine.Visibility = file;
        ShowFilters();
        ShowEntry();
        ShowTabs();
    }

    /// <summary>
    /// A viewer of the technical log of the run on the main window: no file, the filters of a run
    /// (its findings and its changes too), and the lines given by <see cref="ShowRunLines"/>.
    /// </summary>
    internal static LogViewerWindow ForRun(string title)
    {
        var window = new LogViewerWindow(runMode: true);
        window.SetRunTitle(title);
        return window;
    }

    /// <summary>The window's title names the run it shows.</summary>
    internal void SetRunTitle(string title)
        => Title = string.IsNullOrWhiteSpace(title) ? "Technical details" : "Technical details: " + title;

    /// <summary>When the run shown ran, in one line under the title; empty hides the line.</summary>
    internal void SetRunTimes(string times)
    {
        RunTimes.Text = times ?? "";
        RunTimes.Visibility = RunTimes.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    // How many lines the run had when they were shown last, and the first one: what tells a run that goes on from another one.
    private int _runLines;
    private string _runFirstLine = "";

    /// <summary>The run's lines as they stand now; the rows that did not change stay, with the chosen one.</summary>
    internal void ShowRunLines(IReadOnlyList<string> lines)
    {
        var atEnd = AtEnd();
        lines ??= Array.Empty<string>();
        // Another run than the one shown: an answer about that one is over.
        if (lines.Count < _runLines || _runLines > 0 && lines[0] != _runFirstLine) { _held = ""; }
        _runLines = lines.Count;
        _runFirstLine = lines.Count > 0 ? lines[0] : "";
        _document.Load(lines, format: LogFormat.Run);
        LogViewing.MarkNoise(_document.Entries);
        _updated = DateTime.Now;
        // The lines were read anew: matches of the old ones no longer stand.
        _matches.Clear();
        ShowRows(rebuild: false);
        if (atEnd) { ScrollToEnd(); }
        ShowStatusAfterRead();
        FindAgain();
    }

    /// <summary>The file this window shows, or null.</summary>
    internal string OpenPath => _reader?.Path;

    // --- Opening a file -----------------------------------------------------------------------

    /// <summary>
    /// Opens a file by what its first bytes show: a support or MDM diagnostics package (its checks and
    /// files), a saved event log, a file that is not text (named, not shown), or a log file (its end
    /// when it is large, read in the background, then followed while Follow is on).
    /// </summary>
    /// <returns>True when the file has a tab; false when no more tabs fit.</returns>
    internal bool OpenFile(string path)
    {
        if (_runMode || string.IsNullOrWhiteSpace(path)) { return false; }
        _restoring = null;
        path = path.Trim().Trim('"');
        var open = _tabs.FirstOrDefault(t => string.Equals(t.State.Path, path, StringComparison.OrdinalIgnoreCase));
        if (open == null)
        {
            if (_tabs.Count >= LogViewerSettings.MaxTabs)
            {
                ShowError("At most " + LogViewerSettings.MaxTabs.ToString(CultureInfo.CurrentCulture) + " logs are open at once: close a tab (Ctrl+W) first.");
                return false;
            }
            open = new LogTabItem(new LogTabState { Path = path });
            _tabs.Add(open);
        }
        open.WaitsForUser = false;
        SwitchTo(open);
        return true;
    }

    /// <summary>Reads a file into the view of the tab in front, keeping the part, the search and the filter it has.</summary>
    private async void LoadFile(string path)
    {
        if (_runMode || string.IsNullOrWhiteSpace(path)) { return; }
        // A file the window opens by itself (a restored tab) is read in place only: a package, which
        // is unpacked to be read, waits until the user opens it.
        var automatic = _tab != null && _tab.WaitsForUser && string.Equals(_tab.State.Path, path, StringComparison.OrdinalIgnoreCase);
        _deferred = null;
        _failed = false;
        LeaveMerge();
        ShowTabs();
        _search?.Cancel();
        _follow.Stop();
        PageBox.Visibility = Visibility.Collapsed;
        _reader = null;
        _packagePath = null;
        _packageItem = null;
        ShowBackToPackage();
        _error = "";
        _note = "";
        _skipped = 0;
        _bookmarks.Clear();
        _matches.Clear();
        _sourceName = SafeName(path);
        Title = "Log viewer: " + SafeName(path);
        FilePath.Text = path;
        StatusText.Text = "Reading " + SafeName(path) + "...";
        _document.LoadEntries(Array.Empty<LogEntry>(), "");
        ShowRows(rebuild: true);
        ShowEntry();
        var opening = new object();
        _opening = opening;
        LogFileReader reader = null;
        try
        {
            var head = await Task.Run(() => ReadHead(path));
            if (_closed || _opening != opening) { return; }
            if (head.Length >= 2 && head[0] == 0x1F && head[1] == 0x8B)
            {
                // A compressed log (a rolled-over log kept as .gz): unpacked in memory within the read limit, not followed.
                var unpacked = await Task.Run(() => Gunzip(path, LogFileReader.MaxRead));
                if (_closed || _opening != opening) { return; }
                var gzName = SafeName(path);
                var loadedGz = await Task.Run(() => LoadDocument(new LogRead { }, gzName, null, LogSources.Lines(unpacked.Bytes)));
                if (_closed || _opening != opening) { return; }
                _document.Adopt(loadedGz);
                _note = "Unpacked from " + gzName + (unpacked.Cut ? "; only its first " + (LogFileReader.MaxRead / (1024 * 1024)).ToString(CultureInfo.CurrentCulture) + " MB" : "") + ". A compressed log is not followed.";
                _updated = DateTime.Now;
                ShowRows(rebuild: true);
                ScrollToEnd();
                ShowStatusAfterRead();
                AfterLoad();
                return;
            }
            var kind = LogFormats.FromBytes(head, head.Length, path);
            if (kind?.Kind == LogFormatKind.Zip && automatic)
            {
                _deferred = path;
                ShowTabs();
                _note = SafeName(path) + " is a package; reading it unpacks its event logs. Press F5 to open it.";
                ShowSource(Array.Empty<LogEntry>(), "support or diagnostics package, not opened yet");
                return;
            }
            if (kind?.Kind == LogFormatKind.Zip)
            {
                var package = await Task.Run(() => PackageInventory.Read(path));
                if (_closed || _opening != opening) { return; }
                _packagePath = path;
                ShowSource(LogSources.FromPackage(package), "support or diagnostics package");
                SelectReturned();
                return;
            }
            if (kind?.Kind == LogFormatKind.EventLog)
            {
                var events = await Task.Run(() => EvtxFileReader.Read(path));
                if (_closed || _opening != opening) { return; }
                ShowEvents(events);
                if (events.Refused.Length > 0 && events.Events.Count == 0) { OpenFailed(); }
                return;
            }
            if (kind != null)
            {
                _note = kind.Note;
                ShowSource(Array.Empty<LogEntry>(), kind.Name);
                OpenFailed();
                return;
            }
            reader = new LogFileReader(path) { ChosenEncoding = _encoding };
            _reader = reader;
            _busy = reader;
            var page = _page;
            // Read and parsed away from the window, so a large log never freezes it; a part of a large file is read whole, not followed.
            var lineCut = false;
            var loaded = await Task.Run(() =>
            {
                var read = page >= 0 ? reader.ReadPage(page) : reader.ReadNew();
                // A part chosen earlier of a file that is no longer large: the file is read to be followed instead.
                if (page >= 0 && reader.Length <= LogFileReader.MaxRead) { read = reader.ReadNew(); }
                lineCut = read.LineCut;
                return LoadDocument(read, path, File.GetLastWriteTimeUtc(path));
            });
            if (_closed || reader != _reader) { return; }
            _document.Adopt(loaded);
            var cutNote = lineCut ? "The last line of this part is longer than a part reads on for it, and is cut."
                : _document.RecordCut ? "The last record of this part runs on further than a part reads on for it, and is cut." : "";
            _note = _document.Guess.Note + (cutNote.Length > 0 ? (_document.Guess.Note.Length > 0 ? " " : "") + cutNote : "");
            _updated = DateTime.Now;
            ShowPages(reader);
            ShowRows(rebuild: true);
            if (_page >= 0) { ScrollToStart(); } else { ScrollToEnd(); }
            AfterLoad();
            if (FollowBox.IsChecked == true && _page < 0) { _follow.Start(); }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (_closed || _opening != opening || (reader != null && reader != _reader)) { return; }
            if (ex is not (IOException or UnauthorizedAccessException or SecurityException or ArgumentException or NotSupportedException or InvalidDataException)) { App.LogError(ex); }
            _reader = null;
            _packagePath = null;
            _document.LoadEntries(Array.Empty<LogEntry>(), "");
            ShowRows(rebuild: true);
            OpenFailed();
            _error = ex is InvalidDataException ? SafeName(path) + " is not a readable zip package." : OpenError(path, ex);
        }
        finally
        {
            if (reader != null && _busy == reader) { _busy = null; }
        }
        ShowStatusAfterRead();
    }

    /// <summary>A document of one read, parsed and with its noise marked; runs away from the window's thread.</summary>
    private static LogDocument LoadDocument(LogRead read, string fileName, DateTime? fileTimeUtc, IEnumerable<string> lines = null)
    {
        var document = new LogDocument { FileName = fileName ?? "", FileTimeUtc = fileTimeUtc };
        if (lines != null) { document.Load(lines, 1, null, false, null); }
        else { document.Load(read.Lines, read.FirstLine, null, read.EndsPartial, read.Head, read.StartsInQuote, read.After, read.AfterCut); }
        LogViewing.MarkNoise(document.Entries);
        return document;
    }

    /// <summary>A .gz file's text, at most <paramref name="max"/> bytes of it unpacked; Cut says there was more.</summary>
    private static (byte[] Bytes, bool Cut) Gunzip(string path, long max)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var gzip = new System.IO.Compression.GZipStream(file, System.IO.Compression.CompressionMode.Decompress);
        using var output = new MemoryStream();
        var buffer = new byte[81920];
        int read;
        while (output.Length < max && (read = gzip.Read(buffer, 0, (int)Math.Min(buffer.Length, max - output.Length))) > 0) { output.Write(buffer, 0, read); }
        var cut = output.Length >= max && gzip.Read(buffer, 0, 1) > 0;
        return (output.ToArray(), cut);
    }

    /// <summary>The first bytes of a file, to see what it is before it is read.</summary>
    private static byte[] ReadHead(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var head = new byte[LogFormats.HeadBytes];
        var got = stream.Read(head, 0, head.Length);
        Array.Resize(ref head, got);
        return head;
    }

    /// <summary>Entries that are not followed (a package, an event log): shown at their start.</summary>
    private void ShowSource(IEnumerable<LogEntry> entries, string formatName)
    {
        _document.LoadEntries(entries, formatName);
        LogViewing.MarkNoise(_document.Entries);
        _updated = DateTime.Now;
        ShowRows(rebuild: true);
        ShowStatusAfterRead();
        AfterLoad();
    }

    private void ShowEvents(EvtxFileResult events)
    {
        if (events.Refused.Length > 0) { _error = events.Refused; }
        else if (events.Truncated) { _note = "Only the first " + EvtxFileReader.MaxEvents.ToString("N0", CultureInfo.CurrentCulture) + " events are shown."; }
        if (events.Unreadable > 0) { _note = (_note + " " + TextFormat.Count(events.Unreadable, "event") + " could not be read.").Trim(); }
        ShowSource(LogSources.FromEvents(events.Events), "saved event log");
        ScrollToEnd();
    }

    /// <summary>
    /// Opens a file of the package the window shows, in this window; Backspace goes back to the package.
    /// With <paramref name="find"/> the search shows that text once the file is read (an app's ID).
    /// </summary>
    private async void OpenPackageItem(string item, string find = "")
    {
        var package = _packagePath;
        if (package == null || string.IsNullOrEmpty(item)) { return; }
        var opening = new object();
        _opening = opening;
        // From here on the way back is shown, also when the file cannot be read.
        if (_packageItem == null) { _packageSearch = LogSearch.Text; }
        _packageItem = item;
        ShowBackToPackage();
        _search?.Cancel();
        _error = "";
        _note = "";
        _skipped = 0;
        _bookmarks.Clear();
        _matches.Clear();
        StatusText.Text = "Reading " + item + "...";
        try
        {
            var bytes = await Task.Run(() => LogSources.ReadFromPackage(package, item));
            if (_closed || _opening != opening) { return; }
            if (bytes == null)
            {
                _error = item + " could not be read from the package within its limits.";
                ShowStatus();
                return;
            }
            var name = item.Substring(item.LastIndexOf('/') + 1);
            // The proof names the item only once its entries are the ones shown.
            void Name()
            {
                _sourceName = SafeName(package) + " > " + item;
                Title = "Log viewer: " + name + " (in " + SafeName(package) + ")";
            }
            var kind = LogFormats.FromBytes(bytes, bytes.Length, name);
            if (kind?.Kind == LogFormatKind.EventLog)
            {
                var events = await Task.Run(() =>
                {
                    using var folder = TempFolder.Create();
                    return EvtxFileReader.Read(folder.WriteEventLog(bytes));
                });
                if (_closed || _opening != opening) { return; }
                Name();
                ShowEvents(events);
                return;
            }
            if (kind != null)
            {
                _note = kind.Note.Length > 0 ? kind.Note : "Open the package in File Explorer to use this file.";
                Name();
                ShowSource(Array.Empty<LogEntry>(), kind.Name);
                return;
            }
            var loaded = await Task.Run(() => LoadDocument(new LogRead(), name, null, LogSources.Lines(bytes)));
            if (_closed || _opening != opening) { return; }
            Name();
            _document.Adopt(loaded);
            _note = _document.Guess.Note;
            _updated = DateTime.Now;
            ShowRows(rebuild: true);
            ScrollToEnd();
            AfterLoad();
            if (!string.IsNullOrEmpty(find)) { LogSearch.Text = find; }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or SecurityException)
        {
            if (_closed || _opening != opening) { return; }
            _error = item + " could not be read: " + ex.Message;
        }
        ShowStatus();
    }

    /// <summary>Why a file did not open, in words IT support can act on.</summary>
    internal static string OpenError(string path, Exception ex) => ex switch
    {
        UnauthorizedAccessException when IsFolder(path) => SafeName(path) + " is a folder. Choose a log file in it.",
        FileNotFoundException or DirectoryNotFoundException => SafeName(path) + " does not exist (any more).",
        UnauthorizedAccessException or SecurityException => SafeName(path) + " could not be opened: this account may not read it. Some logs can be read only by an administrator.",
        ArgumentException or NotSupportedException => "This is not a path to a file: " + path,
        _ => SafeName(path) + " could not be opened: " + ex.Message,
    };

    private static bool IsFolder(string path)
    {
        try { return Directory.Exists(path); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException or SecurityException or UnauthorizedAccessException) { return false; }
    }

    private static string SafeName(string path)
    {
        try { return Path.GetFileName(path.TrimEnd('\\', '/')); }
        catch (ArgumentException) { return path; }
    }

    /// <summary>The lines added to the file since the last read; a file that was emptied or replaced is read again from its start.</summary>
    private async void ReadMore()
    {
        if (_busy != null || _reader == null || _page >= 0) { return; }
        var reader = _reader;
        _busy = reader;
        try
        {
            var read = await Task.Run(() => reader.ReadNew());
            if (_closed || reader != _reader) { return; }
            if (read.SkippedBytes > 0) { _skipped += read.SkippedBytes; }
            if (read.Restarted)
            {
                // The entries are new: marks on the old ones do not carry over.
                _bookmarks.Clear();
                _matches.Clear();
                var fileName = _document.FileName;
                var loaded = await Task.Run(() => LoadDocument(read, fileName, null));
                if (_closed || reader != _reader) { return; }
                _document.Adopt(loaded);
                _updated = DateTime.Now;
                ShowRows(rebuild: true);
                ScrollToEnd();
                FindAgain();
            }
            else if (read.Lines.Count > 0)
            {
                int from;
                var marks = MarkedLines();
                var dropped = _document.DroppedLines;
                if (_document.AppendReloads(read.Lines, read.ReplacesLast))
                {
                    // The whole document is read again (it outgrew its limits): on a copy, away from the window's thread.
                    var copy = _document.Clone();
                    from = await Task.Run(() =>
                    {
                        var first = copy.Append(read.Lines, read.ReplacesLast, read.EndsPartial);
                        LogViewing.MarkNoise(copy.Entries, first);
                        return first;
                    });
                    if (_closed || reader != _reader) { return; }
                    _document.Adopt(copy);
                }
                else
                {
                    from = _document.Append(read.Lines, read.ReplacesLast, read.EndsPartial);
                    LogViewing.MarkNoise(_document.Entries, from);
                }
                var atEnd = AtEnd();
                _updated = DateTime.Now;
                if (from == 0 && _document.DroppedLines != dropped)
                {
                    // The oldest lines were let go: the marks move with their entries, the search runs again.
                    RemarkLines(marks);
                    ShowRows(rebuild: true);
                    FindAgain();
                }
                else { AddRowsFrom(from); }
                if (atEnd) { ScrollToEnd(); }
            }
            _error = "";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
        {
            // A log that rolls over is gone for a moment; the next tick reads it again.
            if (_closed || reader != _reader) { return; }
            _error = ex is FileNotFoundException or DirectoryNotFoundException ? SafeName(reader.Path) + " is not there at the moment; it is read again when it is back." : "";
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            App.LogError(ex);
            if (_closed || reader != _reader) { return; }
            _follow.Stop();
            _error = SafeName(reader.Path) + " could not be read further: " + ex.Message;
        }
        finally
        {
            if (_busy == reader) { _busy = null; }
        }
        ShowStatusAfterRead();
    }

    // --- The list of logs this device keeps -----------------------------------------------------

    /// <summary>The logs of the known folders, newest first, without opening one.</summary>
    private async void ListKnownLogs()
    {
        // The folders are listed away from the window's thread: a slow disk never freezes it.
        List<LogFileItem> files;
        List<object> recent;
        try { (files, recent) = await Task.Run(() => (LogPlaces.Files(LogPlaces.Known()), RecentFiles())); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException) { return; }
        // A list the user already moves through keeps its rows.
        if (_closed || KnownLogs.IsDropDownOpen && _movedInList) { return; }
        var text = KnownLogs.Text;
        if (recent.Count == 0) { KnownLogs.ItemsSource = files; }
        else
        {
            var all = new System.Windows.Data.ListCollectionView(recent.Concat(files).ToList());
            all.GroupDescriptions.Add(new System.Windows.Data.PropertyGroupDescription(nameof(LogFileItem.Section)));
            KnownLogs.ItemsSource = all;
        }
        KnownLogs.SelectedItem = null;
        KnownLogs.Text = text;
    }

    /// <summary>
    /// The files opened last that are still there on a local drive, newest first, and the choice that
    /// clears them; runs away from the window's thread. Nothing is opened to list them.
    /// </summary>
    private static List<object> RecentFiles()
    {
        var kept = LogViewerSettings.Load().Recent;
        var items = kept.Where(LocalFile).Select(p => (object)new RecentLogItem(p)).ToList();
        if (kept.Count > 0) { items.Add(new ClearRecentItem()); }
        return items;
    }

    /// <summary>
    /// Puts files the user opened by Open a file, a drop or Open with in front of the recent files,
    /// the first one first. Only files on a fixed local drive are kept, as with the tabs.
    /// </summary>
    private void Remember(IReadOnlyList<string> paths)
    {
        if (_runMode) { return; }
        var opened = DateTime.UtcNow;
        // One after the other, as they were opened, and away from the window's thread.
        _remembering = _remembering.ContinueWith(_ =>
        {
            var local = paths.Where(LocalFile).Take(LogViewerSettings.MaxRecent).ToList();
            if (local.Count > 0) { LogViewerSettings.Update(stored => stored.AddRecent(local, opened)); }
        }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
    }

    // The files still being put on the list of recent files.
    private Task _remembering = Task.CompletedTask;

    private void ClearRecent()
    {
        KnownLogs.SelectedItem = null;
        KnownLogs.Text = "";
        if (!LogViewerSettings.Update(stored => stored.ClearRecent()))
        {
            ShowError("The recent files could not be cleared.");
            return;
        }
        ListKnownLogs();
        Say("Recent files cleared.");
    }

    // An answer to the user that the reads of a followed log, or the next lines of a run, leave on screen
    // while this timer runs; what the user does next replaces it at once. When the time is over the usual status comes back by itself, with
    // an error a read met meanwhile.
    private readonly DispatcherTimer _hold = new(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(5) };
    private string _held = "";

    /// <summary>Answers what the user did, in the status line, long enough to read it.</summary>
    private void Say(string message)
    {
        StatusText.Text = message;
        StatusText.Foreground = ThemeBrush.Get("TextMuted");
        Hold();
    }

    /// <summary>
    /// Says why what the user asked was not done, long enough to read it. It is not the state of the log
    /// shown (<see cref="_error"/>), so it does not come back.
    /// </summary>
    private void ShowError(string message)
    {
        StatusText.Text = message;
        StatusText.Foreground = ThemeBrush.For(Tone.Error);
        Hold();
    }

    private void Hold()
    {
        _held = StatusText.Text;
        _hold.Stop();
        _hold.Start();
    }

    private bool Holding => _hold.IsEnabled && _held.Length > 0 && StatusText.Text == _held;

    private void HoldEnds()
    {
        var shown = Holding;
        _hold.Stop();
        if (shown) { ShowStatus(); }
    }

    /// <summary>The status after a read: an answer given since the read began, or one the user is still reading, stays readable.</summary>
    private void ShowStatusAfterRead()
    {
        if (!Holding) { ShowStatus(); }
    }

    // The row of the open list the user clicked; a list that closes without one opens nothing.
    private object _picked;

    // The arrow keys moved through the open list, so Enter takes the marked row; typing ends that.
    private bool _movedInList;

    private void OnKnownLogsOpened(object sender, EventArgs e)
    {
        _picked = null;
        _movedInList = false;
        ListKnownLogs();
    }

    private void OnKnownLogClicked(object sender, MouseButtonEventArgs e) => _picked = (sender as ComboBoxItem)?.DataContext;

    private void OpenChosen(object item)
    {
        switch (item)
        {
            case LogFileItem log: OpenFile(log.Path); break;
            case RecentLogItem file:
                if (OpenFile(file.Path)) { Remember(new[] { file.Path }); }
                break;
            case ClearRecentItem: ClearRecent(); break;
        }
    }

    /// <summary>A row clicked in the open list opens when the list closes; a list closed in another way opens nothing.</summary>
    private void OnKnownLogsClosed(object sender, EventArgs e)
    {
        var picked = _picked;
        _picked = null;
        if (picked != null) { OpenChosen(picked); }
    }

    /// <summary>Enter opens the marked row, the chosen log or the typed path; the arrow keys only move through the list.</summary>
    private void OnKnownLogKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
        {
            _movedInList = KnownLogs.IsDropDownOpen && e.Key is (Key.Up or Key.Down or Key.PageUp or Key.PageDown);
            return;
        }
        e.Handled = true;
        var row = KnownLogs.IsDropDownOpen && _movedInList
            ? KnownLogs.Items.Cast<object>().FirstOrDefault(i => KnownLogs.ItemContainerGenerator.ContainerFromItem(i) is ComboBoxItem { IsHighlighted: true })
            : null;
        KnownLogs.IsDropDownOpen = false;
        if (row != null)
        {
            KnownLogs.SelectedItem = row;
            OpenChosen(row);
        }
        else if (KnownLogs.SelectedItem is { } item && item.ToString() == KnownLogs.Text) { OpenChosen(item); }
        else if (KnownLogs.Text.Trim().Length > 0) { OpenFile(KnownLogs.Text); }
    }

    private void OnOpenFile(object sender, RoutedEventArgs e) => ChooseFile();

    private void ChooseFile()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Open a log, an event log or a package",
            Filter = "Logs, event logs and packages (*.log;*.lo_;*.txt;*.evtx;*.zip;*.reg;*.csv;*.json;*.jsonl;*.xml)|*.log;*.lo_;*.txt;*.evtx;*.zip;*.reg;*.csv;*.json;*.jsonl;*.xml|All files (*.*)|*.*",
            CheckFileExists = true,
        };
        var folder = _reader != null ? SafeFolder(_reader.Path) : LogPlaces.ImeFolder;
        if (Directory.Exists(folder)) { dialog.InitialDirectory = folder; }
        if (dialog.ShowDialog(this) != true) { return; }
        if (OpenFile(dialog.FileName)) { Remember(new[] { dialog.FileName }); }
    }

    private static string SafeFolder(string path)
    {
        try { return Path.GetDirectoryName(path) ?? ""; }
        catch (ArgumentException) { return ""; }
    }

    /// <summary>
    /// File Explorer with the file in front selected; for a file inside a package, which has no place
    /// of its own on disk, the package. Off without a log and for a merged timeline, which is no one file.
    /// </summary>
    private void OnShowInFolder(object sender, RoutedEventArgs e)
    {
        var target = _tab?.State.Path;
        if (string.IsNullOrEmpty(target) || _merge != null) { return; }
        try
        {
            if (File.Exists(target)) { Process.Start(ExplorerPath, "/select,\"" + target + "\"")?.Dispose(); }
            else { ShowError(SafeName(target) + " does not exist (any more)."); }
        }
        catch (Win32Exception ex)
        {
            ShowError("File Explorer could not be opened: " + ex.Message);
        }
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        e.Effects = !_runMode && e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        if (_runMode || e.Data.GetData(DataFormats.FileDrop) is not string[] files || files.Length == 0) { return; }
        // Each file gets a tab; the first is shown, the others are read when their tab is chosen. A file
        // that is open already, or dropped twice, counts once.
        var distinct = files.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var others = distinct.Skip(1).Where(f => !_tabs.Any(t => string.Equals(t.State.Path, f, StringComparison.OrdinalIgnoreCase))).ToList();
        var added = 0;
        // A slot stays free for the first file only when it needs a tab of its own.
        var firstOpen = _tabs.Any(t => string.Equals(t.State.Path, distinct[0], StringComparison.OrdinalIgnoreCase));
        foreach (var file in others)
        {
            if (_tabs.Count >= LogViewerSettings.MaxTabs - (firstOpen ? 0 : 1)) { break; }
            _tabs.Add(new LogTabItem(new LogTabState { Path = file }));
            added++;
        }
        var opened = OpenFile(distinct[0]);
        Remember(distinct.Where(f => _tabs.Any(t => string.Equals(t.State.Path, f, StringComparison.OrdinalIgnoreCase))).ToList());
        if (added < others.Count && opened)
        {
            ShowError(TextFormat.Count(others.Count - added, "file") + " not opened: at most " + LogViewerSettings.MaxTabs.ToString(CultureInfo.CurrentCulture) + " logs are open at once.");
        }
    }

    private void OnFollowChanged(object sender, RoutedEventArgs e)
    {
        if (_follow == null) { return; }
        if (FollowBox.IsChecked == true && (_reader != null || _merge != null) && !_closed)
        {
            _follow.Start();
            if (_merge != null) { MergeMore(); } else { ReadMore(); }
        }
        else { _follow.Stop(); }
        ShowStatus();
    }

    // --- Tabs, parts, the merged timeline and the session ----------------------------------------

    /// <summary>Shows the log of a tab: what the tab in front had (its search, filter, part and bookmarks) is kept first.</summary>
    private void SwitchTo(LogTabItem item)
    {
        if (item == null) { return; }
        _restoring = null;
        Capture();
        _tab = item;
        var state = item.State;
        _switchingTab = true;
        try
        {
            TabStrip.SelectedItem = item;
            EncodingBox.SelectedIndex = Math.Max(0, Math.Min(EncodingBox.Items.Count - 1, state.Encoding));
            _encoding = EncodingOf(EncodingBox.SelectedIndex);
            _page = state.Page;
            _filter = Enum.TryParse(state.Filter, out LogFilter filter) ? filter : LogFilter.All;
            _shownFilter = _filter;
            FindBox.IsChecked = state.FindMode;
            _findMode = state.FindMode;
            _shownFind = _findMode;
            LogSearch.Text = state.Search;
            // The tab's own search is the one its rows stand for.
            _shownQuery = LogQuery.Parse((state.Search ?? "").Trim());
            _shownText = (state.Search ?? "").Trim();
        }
        finally
        {
            _switchingTab = false;
        }
        _pendingMarks = state.Bookmarks.ToList();
        ShowTabs();
        LoadFile(state.Path);
    }

    /// <summary>Keeps what the tab in front shows now, for when it comes back and for the next session.</summary>
    private void Capture()
    {
        if (_tab == null || _merge != null) { return; }
        var state = _tab.State;
        state.Search = LogSearch.Text;
        state.Filter = _filter.ToString();
        state.FindMode = _findMode;
        state.Encoding = EncodingBox.SelectedIndex;
        state.Page = _page;
        // While the tab's file is still being read, its bookmarks are the ones it came with.
        var marks = _pendingMarks?.ToList() ?? MarkedLines().ToList();
        state.Bookmarks.Clear();
        state.Bookmarks.AddRange(marks.Take(LogViewerSettings.MaxBookmarks));
    }

    private void CloseTab(LogTabItem item)
    {
        var at = _tabs.IndexOf(item);
        if (at < 0) { return; }
        _tabs.RemoveAt(at);
        if (_merge == null && _mergeBuild != null && item == _tab)
        {
            // The log in front closed while its first timeline was being put together: the timeline
            // is not shown, and the next log comes to the front as after any close.
            LeaveMerge();
        }
        if (_merge != null || _mergeBuild != null)
        {
            // The timeline holds the logs of the open tabs only: the closed log is no longer read, and
            // the timeline is put together again without it.
            if (_merge != null) { _merge = _merge.Where(p => p.Tab != item).ToList(); }
            if (item == _tab) { _tab = _tabs.FirstOrDefault(); }
            if (_tabs.Count >= 2) { OnMerge(MergeButton, null); }
            else if (_tabs.Count == 1)
            {
                // Back to the one log left, as it was: the timeline's search and bookmarks are not its own.
                LeaveMerge();
                _tab = null;
                SwitchTo(_tabs[0]);
            }
            ShowTabs();
            ShowStatus();
            if (_tabs.Count > 0) { return; }
            item = _tab = null;
        }
        if (item == _tab)
        {
            _tab = null;
            if (_tabs.Count > 0)
            {
                SwitchTo(_tabs[Math.Min(at, _tabs.Count - 1)]);
                return;
            }
            // The last tab: the window is empty again.
            _opening = new object();
            _follow.Stop();
            LeaveMerge();
            _deferred = null;
            _reader = null;
            _packagePath = null;
            _packageItem = null;
            ShowBackToPackage();
            _page = -1;
            _bookmarks.Clear();
            _matches.Clear();
            _sourceName = "";
            _note = "";
            _error = "";
            _updated = default;
            Title = "Log viewer";
            FilePath.Text = "";
            PageBox.Visibility = Visibility.Collapsed;
            _document.LoadEntries(Array.Empty<LogEntry>(), "");
            ShowRows(rebuild: true);
        }
        ShowTabs();
        ShowStatus();
    }

    // The width of the log and component names on the merged timeline, the most the column takes.
    private const double MergedComponentWidth = 170;

    private void ShowTabs()
    {
        // The tab bar shows as soon as a log is open, so every log has a close button; Merge tabs only with two or more.
        TabBar.Visibility = _tabs.Count > 0 || _merge != null ? Visibility.Visible : Visibility.Collapsed;
        MergeButton.Visibility = _tabs.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        // Merged already: Back to tab is the way on, and F5 puts the timeline together again.
        if (_merge != null && MergeButton.IsKeyboardFocused) { EntryList.Focus(); }
        MergeButton.IsEnabled = _tabs.Count > 1 && _merge == null;
        // On the timeline every row's log name takes the same width, so the texts start under each other.
        EntryList.Tag = _merge != null ? MergedComponentWidth : 0d;
        MergeBar.Visibility = _merge != null ? Visibility.Visible : Visibility.Collapsed;
        if (_merge != null) { MergeBarText.Text = "Merged timeline of " + TextFormat.Count(_merge.Count, "log"); }
        // Without a log there is nothing to filter, search or copy: the list says how to start.
        var any = HasLog;
        if (!any && (LogSearch.IsKeyboardFocusWithin || Filters.IsKeyboardFocusWithin || ShowInFolderButton.IsKeyboardFocused)) { KnownLogs.Focus(); }
        LogSearch.IsEnabled = any;
        Filters.IsEnabled = any;
        CopyButton.IsEnabled = any;
        CopyProofButton.IsEnabled = any;
        ShowInFolderButton.IsEnabled = any && _merge == null;
        // A package of the last time waits for the user: the list says so, and opens it.
        var waiting = _deferred != null;
        StartHintTitle.Text = waiting ? "This package is not opened yet" : "No log is open";
        StartHintText.Text = waiting
            ? SafeName(_deferred) + " was open the last time. Reading it unpacks its event logs, so it waits for you: press F5, or choose Open this package."
            : "Pick a known log in the list above, open a file (Ctrl+O), or drop a file on this window.";
        // In the help text, not in the name: a button's name drops an underscore of the file name as an access key.
        AutomationProperties.SetHelpText(OpenWaitingButton, waiting ? "Opens " + SafeName(_deferred) + ", which was open the last time, as F5 does. Reading it unpacks its event logs." : "");
        // The button goes once the package is read or its tab is closed; the keyboard goes to what is there then.
        if (!waiting && OpenWaitingButton.IsKeyboardFocused) { if (any) { EntryList.Focus(); } else { KnownLogs.Focus(); } }
        OpenWaitingButton.Visibility = waiting ? Visibility.Visible : Visibility.Collapsed;
        StartHint.Visibility = any ? Visibility.Collapsed : Visibility.Visible;
    }

    // The file of the tab in front did not open.
    private bool _failed;

    private void OpenFailed()
    {
        _failed = true;
        ShowTabs();
    }

    /// <summary>The window shows a log (or a run), or is reading one.</summary>
    private bool HasLog => _runMode || _merge != null || _tabs.Count > 0 && !_failed && _deferred == null;

    private void OnOpenWaiting(object sender, RoutedEventArgs e)
    {
        if (_deferred != null) { ReadAgain(); }
    }

    /// <summary>Reads the file in front from its start; a package that waited for the user opens.</summary>
    private void ReadAgain()
    {
        if (_tab != null) { _tab.WaitsForUser = false; }
        LoadFile(_reader?.Path ?? _packagePath ?? _deferred);
    }

    private void OnBackToTab(object sender, RoutedEventArgs e)
    {
        if (_merge == null) { return; }
        BackToTab();
        // The button is gone with the timeline.
        EntryList.Focus();
    }

    /// <summary>Leaves the merged timeline for the tab that was in front before it.</summary>
    private void BackToTab()
    {
        var back = _tab ?? _tabs.FirstOrDefault();
        LeaveMerge();
        _tab = null;
        SwitchTo(back);
    }

    private void OnTabChosen(object sender, SelectionChangedEventArgs e)
    {
        if (_switchingTab || TabStrip.SelectedItem is not LogTabItem item) { return; }
        if (item != _tab || _merge != null) { SwitchTo(item); }
    }

    private void OnCloseTab(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is LogTabItem item) { CloseTab(item); }
        e.Handled = true;
    }

    // A restore that is still checking the saved paths; a file the user opens first wins.
    private object _restoring;

    /// <summary>
    /// The tabs of the last session, where their files still exist on a local drive: checked away
    /// from the window's thread, so a path that hangs never holds the window. A package is not
    /// opened by itself (that unpacks its event logs); its tab waits until it is chosen.
    /// </summary>
    private async void RestoreSession()
    {
        if (_runMode) { return; }
        var restoring = new object();
        _restoring = restoring;
        var saved = _settings.Tabs.Take(LogViewerSettings.MaxTabs).ToList();
        var current = _settings.Current < saved.Count ? saved[_settings.Current] : null;
        List<LogTabState> found;
        try
        {
            found = await Task.Run(() => saved.Where(t => LocalFile(t.Path)).ToList());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException or ArgumentException)
        {
            found = new List<LogTabState>();
        }
        if (_closed || _restoring != restoring || _tabs.Count > 0)
        {
            if (_restoring == restoring) { _restoring = null; }
            return;
        }
        _restoring = null;
        foreach (var state in found) { _tabs.Add(new LogTabItem(state) { WaitsForUser = true }); }
        if (_tabs.Count == 0)
        {
            ShowStatus();
            KnownLogs.Focus();
            return;
        }
        // The tab in front is read by itself; a package there waits for F5 (LoadFile).
        var front = _tabs.FirstOrDefault(t => t.State == current) ?? _tabs[0];
        SwitchTo(front);
    }

    // A package a restored tab holds, not opened yet: F5 opens it.
    private string _deferred;

    /// <summary>
    /// A file on a fixed local drive, reached without a link or a junction: a network drive, a
    /// removable drive or a redirected folder is never opened without the user.
    /// </summary>
    private static bool LocalFile(string path)
    {
        try
        {
            if (string.IsNullOrEmpty(path) || path.Length < 3 || !char.IsLetter(path[0]) || path[1] != ':' || path[2] != '\\' && path[2] != '/') { return false; }
            var full = Path.GetFullPath(path);
            if (new DriveInfo(full.Substring(0, 3)).DriveType != DriveType.Fixed) { return false; }
            // From the drive down: a link in a folder is found before anything below it is looked at.
            var file = new FileInfo(full);
            var folders = new List<DirectoryInfo>();
            for (var folder = file.Directory; folder != null && folder.Parent != null; folder = folder.Parent) { folders.Add(folder); }
            for (var i = folders.Count - 1; i >= 0; i--)
            {
                if (!folders[i].Exists || (folders[i].Attributes & FileAttributes.ReparsePoint) != 0) { return false; }
            }
            return file.Exists && (file.Attributes & FileAttributes.ReparsePoint) == 0;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException or SecurityException or UnauthorizedAccessException or PathTooLongException)
        {
            return false;
        }
    }

    private void SaveSession()
    {
        if (_runMode) { return; }
        Capture();
        // The files opened last are put on the list before the window is gone; a disk that hangs does not hold it for long.
        Task.WaitAny(new[] { _remembering }, TimeSpan.FromSeconds(2));
        // The rules and the recent files another viewer may have changed since are kept.
        var saved = LogViewerSettings.Update(stored =>
        {
            // Closed while the last session was still being checked, or without it having been read: that session stays as it was.
            if ((_restoring != null || !_sessionRead) && _tabs.Count == 0) { return; }
            var unread = _sessionRead ? new List<LogTabState>()
                : stored.Tabs.Where(s => !_tabs.Any(t => string.Equals(t.State.Path, s.Path, StringComparison.OrdinalIgnoreCase))).ToList();
            stored.Tabs.Clear();
            stored.Tabs.AddRange(_tabs.Select(t => t.State).Concat(unread));
            stored.Current = _tab == null ? 0 : Math.Max(0, _tabs.IndexOf(_tab));
        });
        if (!saved) { App.LogError(new IOException("The tabs of the log viewer could not be saved for the next time.")); }
    }

    private static bool Exists(string path)
    {
        try { return File.Exists(path); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException or SecurityException or UnauthorizedAccessException) { return false; }
    }

    private static Encoding EncodingOf(int index) => index switch
    {
        1 => new UTF8Encoding(true),
        2 => new UnicodeEncoding(false, true),
        3 => new UnicodeEncoding(true, true),
        4 => Encoding.Default,
        _ => null,
    };

    /// <summary>The parts of a file larger than one read, and its end, which is followed.</summary>
    private void ShowPages(LogFileReader reader)
    {
        if (reader == null || reader.Length <= LogFileReader.MaxRead)
        {
            PageBox.Visibility = Visibility.Collapsed;
            _page = -1;
            return;
        }
        var count = reader.Pages;
        _settingPages = true;
        try
        {
            PageBox.Items.Clear();
            for (var i = 0; i < count; i++)
            {
                PageBox.Items.Add("Part " + (i + 1).ToString("N0", CultureInfo.CurrentCulture) + " of " + count.ToString("N0", CultureInfo.CurrentCulture));
            }
            PageBox.Items.Add("The end, followed");
            if (_page >= count) { _page = count - 1; }
            PageBox.SelectedIndex = _page < 0 ? count : _page;
        }
        finally
        {
            _settingPages = false;
        }
        PageBox.Visibility = Visibility.Visible;
    }

    private void OnPageChosen(object sender, SelectionChangedEventArgs e)
    {
        if (_settingPages || _reader == null || PageBox.SelectedIndex < 0) { return; }
        var page = PageBox.SelectedIndex >= PageBox.Items.Count - 1 ? -1 : PageBox.SelectedIndex;
        if (page == _page) { return; }
        _page = page;
        // Another part has other entries: bookmarks and matches do not carry over.
        _pendingMarks = null;
        LoadFile(_reader.Path);
    }

    private void ScrollToStart()
    {
        if (_rows.Count > 0) { EntryList.ScrollIntoView(_rows[0]); }
    }

    /// <summary>After a log is read: the tab's bookmarks come back, and Find finds its matches again.</summary>
    private void AfterLoad()
    {
        if (_pendingMarks != null)
        {
            RemarkLines(_pendingMarks);
            _pendingMarks = null;
            ShowMarks();
        }
        SearchAgain();
    }

    /// <summary>
    /// After a log is read anew: a search or filter chosen while it was read (which the read stopped)
    /// is matched now; otherwise Find finds its matches again.
    /// </summary>
    private void SearchAgain()
    {
        if (_closed) { return; }
        if (SearchPending() || _filter != _shownFilter) { OnSearch(null, null); }
        else { FindAgain(); }
    }

    /// <summary>The most time colouring may take on the window's thread for one update of the list.</summary>
    private static readonly TimeSpan WindowColourBudget = TimeSpan.FromMilliseconds(250);

    /// <summary>The most time colouring may take beside a search, away from the window's thread.</summary>
    private static readonly TimeSpan SearchColourBudget = TimeSpan.FromSeconds(3);

    /// <summary>
    /// The highlight rules for one pass over rows: each rule matches within its own budget of the
    /// time it spends itself, and all of them within one budget together. When a budget runs out,
    /// the rows after it are not coloured and <see cref="Incomplete"/> says so.
    /// </summary>
    private sealed class Highlighter
    {
        private readonly List<(HighlightRule Rule, LogQueryPass Pass)> _passes;
        private readonly System.Diagnostics.Stopwatch _total = new();
        private readonly TimeSpan _budget;

        public Highlighter(IEnumerable<HighlightRule> rules, TimeSpan budget)
        {
            _passes = rules.Where(r => !r.Query.IsEmpty).Select(r => (r, r.Query.Begin())).ToList();
            _budget = budget;
        }

        public bool Incomplete { get; private set; }

        public HighlightRule For(LogEntry entry)
        {
            if (_passes.Count == 0 || Incomplete) { return null; }
            if (_total.Elapsed > _budget)
            {
                Incomplete = true;
                return null;
            }
            _total.Start();
            try
            {
                foreach (var (rule, pass) in _passes)
                {
                    // Out of time together, or a rule out of its own time: this row and the rows after it
                    // are not coloured, and no later rule takes the place of one that could not finish.
                    if (_total.Elapsed > _budget)
                    {
                        Incomplete = true;
                        return null;
                    }
                    var hit = !pass.Stopped && pass.Matches(entry);
                    if (pass.Stopped || !hit && _total.Elapsed > _budget)
                    {
                        Incomplete = true;
                        return null;
                    }
                    if (hit) { return rule; }
                }
                return null;
            }
            finally
            {
                _total.Stop();
            }
        }
    }

    // The rules, copied, for a pass on the window's thread.
    private Highlighter Highlights() => new(_settings.Rules.ToList(), WindowColourBudget);

    private LogRow Row(int index, Highlighter marks, IReadOnlyDictionary<int, HighlightRule> known = null)
    {
        var entry = _document.Entries[index];
        HighlightRule rule;
        if (known != null) { known.TryGetValue(index, out rule); }
        else { rule = marks.For(entry); }
        if (marks.Incomplete) { _highlightIncomplete = true; }
        return new LogRow(entry, index, rule);
    }

    private void OnHighlight(object sender, RoutedEventArgs e)
    {
        // The rules as they are kept now: another viewer may have changed them.
        var before = (LogViewerSettings.TryLoad(out var kept) ? kept : _settings).Rules.ToList();
        var dialog = new HighlightRulesWindow(before) { Owner = this };
        dialog.ShowDialog();
        var saved = ChangeRules(before, dialog.Rules.Take(LogViewerSettings.MaxRules).ToList());
        ShowRows(rebuild: true);
        if (saved) { ShowStatus(); } else { ShowError("The highlight rules could not be saved for the next time."); }
    }

    // The rules are saved at once, from every viewer, the run's details too. Nothing is written when they
    // did not change, and what another viewer changed meanwhile stays. False when they could not be saved.
    private bool ChangeRules(List<HighlightRule> before, List<HighlightRule> rules)
    {
        var saved = true;
        if (rules.Count != before.Count || rules.Where((r, i) => !r.Same(before[i])).Any())
        {
            saved = LogViewerSettings.Update(stored =>
            {
                var all = LogViewerSettings.MergeRules(before, rules, stored.Rules);
                stored.Rules.Clear();
                stored.Rules.AddRange(all);
                rules = all;
            });
        }
        _settings.Rules.Clear();
        _settings.Rules.AddRange(rules);
        return saved;
    }

    /// <summary>One log of the merged timeline: followed through its reader, or fixed (a saved event log).</summary>
    private sealed class MergePart
    {
        public LogTabItem Tab;
        public string Name = "";
        public string Path = "";
        public LogFileReader Reader;
        public LogDocument Document;
        public IReadOnlyList<LogEntry> Fixed;

        /// <summary>Held while the log's document changes away from the window's thread, and while a line of it is copied.</summary>
        public readonly object Changing = new();

        /// <summary>The entry's own lines in this log, or null when the log was read anew since.</summary>
        public string Original(LogEntry entry)
        {
            lock (Changing) { return entry.Origin.StartsWith(Key + ":", StringComparison.Ordinal) ? Document?.Original(entry) : null; }
        }

        /// <summary>Goes up when the log is read again from its start, so a bookmark never moves to a line of the new file.</summary>
        public int Generation;

        /// <summary>When the file was made: a file made anew under the same name never takes the bookmarks of the one before.</summary>
        public long Stamp;

        /// <summary>The file's length when it was last read: a file that got shorter was written anew.</summary>
        public long Length;

        /// <summary>A fingerprint of the file's first and last bytes up to <see cref="PrintLength"/>, when it was put on the timeline.</summary>
        public string Print = "";
        public long PrintLength;

        /// <summary>What of this log the timeline does not hold, in words; '' when it holds all of it.</summary>
        public string Coverage = "";

        /// <summary>Bytes passed over while following, since the timeline was put together.</summary>
        public long Skipped;

        /// <summary>Why the last read of this log failed, with its time; '' after a read that worked.</summary>
        public string Failed = "";

        // An entry's place on the timeline is named by its tab, its file and its generation, never by
        // the log's position among the tabs, so a bookmark stays on its entry when another tab closes.
        public LogMergeSource Source()
            => new(Name, Fixed ?? (IReadOnlyList<LogEntry>)Document.Entries.ToList(), Key);

        public string Key
            => Tab.Id.ToString(CultureInfo.InvariantCulture) + "." + Stamp.ToString(CultureInfo.InvariantCulture) + "." + Generation.ToString(CultureInfo.InvariantCulture);

        /// <summary>The place of the entry on the line still being written, or '' when every line is complete.</summary>
        public string OpenOrigin()
        {
            lock (Changing)
            {
                if (Document == null || !Document.EndsPartial || Document.Entries.Count == 0) { return ""; }
                var last = Document.Entries[Document.Entries.Count - 1];
                return last.Line > 0 ? Key + ":L" + last.Line.ToString(CultureInfo.InvariantCulture) : "";
            }
        }

        public string Words()
        {
            var parts = new List<string>();
            if (Coverage.Length > 0) { parts.Add(Coverage); }
            if (Document != null && Document.DroppedLines > 0) { parts.Add(TextFormat.Count(Document.DroppedLines, "older line") + " let go"); }
            if (Skipped > 0) { parts.Add(TextFormat.Number(Math.Ceiling(Skipped / 1048576.0)) + " MB passed over while following"); }
            if (Failed.Length > 0) { parts.Add(Failed); }
            return parts.Count == 0 ? "" : Name + ": " + string.Join(", ", parts);
        }
    }

    /// <summary>A timeline as it was put together: its logs, its entries, the oldest it let go, and the tabs it was made of.</summary>
    private sealed class MergeResult
    {
        public List<MergePart> Parts = new();
        public List<LogEntry> Entries = new();
        public int Dropped;
        public List<string> Left = new();
        public List<LogTabItem> Members = new();
    }

    // The timeline's own note: what of each log it holds, and what it left out.
    private string _mergeCoverage = "";

    // The oldest entries the timeline let go, as it stands now.
    private int _mergeDropped;

    /// <summary>Puts the logs of all tabs on one timeline and follows them; choosing a tab goes back to one log.</summary>
    private async void OnMerge(object sender, RoutedEventArgs e)
    {
        if (_tabs.Count < 2) { return; }
        // What the tab in front shows is kept first, so its encoding and search are those the timeline reads.
        Capture();
        var logs = _tabs.Select(t => (t, t.State.Path, t.State.Encoding)).ToList();
        var before = (_merge ?? new List<MergePart>()).Select(p => new MergeBefore(p.Tab, p.Stamp, p.Length, p.Generation, p.Print, p.PrintLength)).ToList();
        var wasFollowing = _follow.IsEnabled;
        _follow.Stop();
        var build = new object();
        _mergeBuild = build;
        // One timeline is put together at a time: an older one still reading stops between its logs.
        _mergeCancel?.Cancel();
        var cancel = new CancellationTokenSource();
        _mergeCancel = cancel;
        _opening = new object();
        _search?.Cancel();
        // A timeline put together again keeps its bookmarks on their entries.
        var marked = _merge == null ? null : MarkedOrigins();
        StatusText.Text = "Putting " + TextFormat.Count(logs.Count, "log") + " on one timeline...";
        MergeResult result;
        try
        {
            result = await Task.Run(() => MergeFiles(logs, before, cancel.Token), cancel.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException or InvalidDataException or ArgumentException or NotSupportedException)
        {
            if (_closed || _mergeBuild != build) { return; }
            _mergeBuild = null;
            var problem = "The logs could not be put together: " + ex.Message;
            if (_merge != null && (_merge.Count == 0 || _mergeMembers.Any(t => !_tabs.Contains(t))))
            {
                // The timeline shown holds a log that was closed: back to one log rather than reading a closed one.
                BackToTab();
                ShowError(problem);
                return;
            }
            // What was shown before stays, and so does its following.
            if (wasFollowing) { _follow.Start(); }
            ShowError(problem);
            return;
        }
        if (_closed || _mergeBuild != build) { return; }
        _mergeBuild = null;
        if (!result.Members.SequenceEqual(_tabs))
        {
            // Tabs were closed or opened meanwhile: the timeline is put together from the tabs that are open.
            if (_tabs.Count >= 2) { OnMerge(MergeButton, null); }
            else if (_tabs.Count == 1)
            {
                LeaveMerge();
                _tab = null;
                SwitchTo(_tabs[0]);
            }
            return;
        }
        _merge = result.Parts;
        _mergeMembers = result.Members.ToList();
        _reader = null;
        _packagePath = null;
        _packageItem = null;
        ShowBackToPackage();
        _deferred = null;
        _page = -1;
        _skipped = 0;
        _error = "";
        _bookmarks.Clear();
        _matches.Clear();
        _pendingMarks = null;
        _switchingTab = true;
        TabStrip.SelectedItem = null;
        _switchingTab = false;
        PageBox.Visibility = Visibility.Collapsed;
        var names = string.Join(", ", result.Parts.Select(p => p.Name));
        Title = "Log viewer: merged timeline of " + TextFormat.Count(result.Parts.Count, "log");
        FilePath.Text = names;
        _document.LoadEntries(result.Entries, "merged timeline of " + TextFormat.Count(result.Parts.Count, "log"));
        LogViewing.MarkNoise(_document.Entries);
        _mergeLeft = result.Left;
        PublishMergeCoverage(result.Dropped);
        if (marked != null) { RestoreMarks(marked); }
        _updated = DateTime.Now;
        ShowTabs();
        ShowRows(rebuild: true);
        ScrollToEnd();
        SearchAgain();
        ShowStatus();
        if (FollowBox.IsChecked == true) { _follow.Start(); }
    }

    // The entries the bookmarks are on, by their log and line (or place among the events), with
    // what each says: a bookmark comes back only on an entry at that place that still says the same.
    // Only an entry on a log's last line while that line had no line break yet may still be
    // written: it keeps its mark when its text only grew. Every other entry must say the same.
    private Dictionary<string, MarkedEntry> MarkedOrigins(HashSet<string> open = null)
    {
        open ??= OpenOrigins();
        var marked = new Dictionary<string, MarkedEntry>(StringComparer.Ordinal);
        foreach (var i in _bookmarks.Where(i => i < _document.Entries.Count))
        {
            var entry = _document.Entries[i];
            marked[entry.Origin] = new MarkedEntry(MarkText(entry), open.Contains(entry.Origin));
        }
        return marked;
    }

    // The entries on a line still being written, as the timeline holds them now.
    private HashSet<string> OpenOrigins()
        => new((_merge ?? new List<MergePart>()).Select(p => p.OpenOrigin()).Where(o => o.Length > 0), StringComparer.Ordinal);

    private void RestoreMarks(Dictionary<string, MarkedEntry> marked)
    {
        _bookmarks.Clear();
        for (var i = 0; i < _document.Entries.Count && marked.Count > 0; i++)
        {
            var entry = _document.Entries[i];
            if (!marked.TryGetValue(entry.Origin, out var was)) { continue; }
            var text = MarkText(entry);
            if (string.Equals(text, was.Text, StringComparison.Ordinal) || was.Newest && text.StartsWith(was.Text, StringComparison.Ordinal))
            {
                _bookmarks.Add(i);
                marked.Remove(entry.Origin);
            }
        }
    }

    // What a marked entry said, and whether it was the newest entry of its log then.
    private sealed class MarkedEntry
    {
        public MarkedEntry(string text, bool newest)
        {
            Text = text;
            Newest = newest;
        }

        public string Text { get; }
        public bool Newest { get; }
    }

    // An entry's time and whole first line; the lines added to an entry later do not count.
    private static string MarkText(LogEntry entry)
    {
        var message = entry.Message ?? "";
        var end = message.IndexOf('\n');
        return entry.Date + " " + entry.Time + "\u0001" + (end < 0 ? message : message.Substring(0, end));
    }

    // The logs a timeline left out, by name.
    private List<string> _mergeLeft = new();

    // The note and the proof's source name what the timeline holds of each log, as it stands now:
    // the oldest entries it let go, the logs it left out and every log it holds only in part.
    private void PublishMergeCoverage(int dropped)
    {
        _mergeDropped = dropped;
        var parts = _merge ?? new List<MergePart>();
        var held = parts.Select(p => p.Words()).Where(w => w.Length > 0).ToList();
        _mergeCoverage = string.Join("; ", held);
        var missing = new List<string>();
        if (dropped > 0) { missing.Add("the oldest " + TextFormat.Count(dropped, "entry", "entries") + " let go"); }
        if (_mergeCoverage.Length > 0) { missing.Add(_mergeCoverage); }
        if (_mergeLeft.Count > 0) { missing.Add("not merged: " + string.Join(", ", _mergeLeft)); }
        _sourceName = "merged timeline of " + string.Join(", ", parts.Select(p => p.Name)) + (missing.Count > 0 ? " (" + string.Join("; ", missing) + ")" : "");
        _note = "Each entry names its log before its component; times without a clock are taken as this PC's time."
            + (dropped > 0 ? " The oldest " + TextFormat.Count(dropped, "entry", "entries") + " are left out." : "")
            + (_mergeCoverage.Length > 0 ? " Not all of every log is here: " + _mergeCoverage + "." : "")
            + (_mergeLeft.Count > 0 ? " Not merged: " + string.Join(", ", _mergeLeft) + "." : "");
    }

    // Reads every log for the merged timeline, away from the window's thread. A package is not merged.
    private static MergeResult MergeFiles(List<(LogTabItem Tab, string Path, int Encoding)> logs, List<MergeBefore> before, CancellationToken cancel)
    {
        var result = new MergeResult();
        var names = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var (tab, path, encoding) in logs)
        {
            cancel.ThrowIfCancellationRequested();
            result.Members.Add(tab);
            // Two logs of the same name are told apart by a number.
            var name = SafeName(path);
            names[name] = names.TryGetValue(name, out var seen) ? seen + 1 : 1;
            if (names[name] > 1) { name += " (" + names[name].ToString(CultureInfo.CurrentCulture) + ")"; }
            if (!Exists(path)) { result.Left.Add(name + " (no longer there)"); continue; }
            byte[] head;
            try { head = ReadHead(path); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
            {
                result.Left.Add(name + " (could not be read: " + ex.Message + ")");
                continue;
            }
            var kind = LogFormats.FromBytes(head, head.Length, path);
            if (kind?.Kind == LogFormatKind.EventLog)
            {
                var events = EvtxFileReader.Read(path);
                if (events.Refused.Length > 0 && events.Events.Count == 0) { result.Left.Add(name + " (" + events.Refused + ")"); continue; }
                var coverage = new List<string>();
                if (events.Refused.Length > 0) { coverage.Add("read in part (" + events.Refused + ")"); }
                if (events.Truncated) { coverage.Add("only its first " + EvtxFileReader.MaxEvents.ToString("N0", CultureInfo.CurrentCulture) + " events"); }
                if (events.Unreadable > 0) { coverage.Add(TextFormat.Count(events.Unreadable, "unreadable event") + " left out"); }
                var saved = new MergePart { Tab = tab, Name = name, Path = path, Fixed = LogSources.FromEvents(events.Events).ToList(), Coverage = string.Join(", ", coverage) };
                // A saved event log is read whole each time: a change to it is a new file for the bookmarks.
                Stamp(saved, path, File.GetLastWriteTimeUtc(path).Ticks, new FileInfo(path).Length, before, growing: false);
                result.Parts.Add(saved);
                continue;
            }
            if (kind != null || head.Length >= 2 && head[0] == 0x1F && head[1] == 0x8B)
            {
                result.Left.Add(name);
                continue;
            }
            var reader = new LogFileReader(path) { ChosenEncoding = EncodingOf(encoding) };
            LogRead read;
            try { read = reader.ReadNew(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
            {
                result.Left.Add(name + " (could not be read: " + ex.Message + ")");
                continue;
            }
            var part = new MergePart
            {
                Tab = tab,
                Name = name,
                Path = path,
                Reader = reader,
                Document = LoadDocument(read, path, File.GetLastWriteTimeUtc(path)),
                Coverage = Late(reader),
            };
            Stamp(part, path, File.GetCreationTimeUtc(path).Ticks, reader.Length, before, growing: true);
            result.Parts.Add(part);
        }
        cancel.ThrowIfCancellationRequested();
        result.Entries = LogMerge.Merge(result.Parts.Select(p => p.Source()).ToList(), null, out result.Dropped, cancel);
        return result;
    }

    // What the timeline knew of a log, to tell whether the file read now is the same one.
    private sealed class MergeBefore
    {
        public MergeBefore(LogTabItem tab, long stamp, long length, int generation, string print, long printLength)
        {
            Tab = tab;
            Stamp = stamp;
            Length = length;
            Generation = generation;
            Print = print ?? "";
            PrintLength = printLength;
        }

        public LogTabItem Tab { get; }
        public long Stamp { get; }
        public long Length { get; }
        public int Generation { get; }
        public string Print { get; }
        public long PrintLength { get; }
    }

    // The same file as in the timeline before keeps its generation, so its bookmarks stay; a file
    // made anew, changed (a saved event log), grown shorter or written over in place (its bytes up
    // to the length read before differ) gets a new one.
    private static void Stamp(MergePart part, string path, long stamp, long length, List<MergeBefore> before, bool growing)
    {
        part.Stamp = stamp;
        part.Length = length;
        part.PrintLength = length;
        part.Print = Fingerprint(path, length);
        var last = before.FirstOrDefault(b => b.Tab == part.Tab);
        if (last == null) { return; }
        var same = last.Stamp == stamp && (growing ? length >= last.Length : length == last.Length)
            && last.Print.Length > 0 && string.Equals(last.PrintLength == length ? part.Print : Fingerprint(path, last.PrintLength), last.Print, StringComparison.Ordinal);
        part.Generation = same ? last.Generation : last.Generation + 1;
    }

    // The bytes of a file that tell one writing of it from another: its first and its last 64 KB up
    // to a length. '' when the file cannot be read, which counts as another file.
    private static string Fingerprint(string path, long length)
    {
        const int window = 64 * 1024;
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (file.Length < length) { return ""; }
            using var sha = System.Security.Cryptography.SHA256.Create();
            var head = new byte[(int)Math.Min(window, length)];
            var tailFrom = Math.Max(head.Length, length - window);
            var tail = new byte[(int)(length - tailFrom)];
            if (!ReadAt(file, 0, head) || !ReadAt(file, tailFrom, tail)) { return ""; }
            sha.TransformBlock(head, 0, head.Length, null, 0);
            sha.TransformFinalBlock(tail, 0, tail.Length);
            return Convert.ToBase64String(sha.Hash) + ":" + length.ToString(CultureInfo.InvariantCulture);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
        {
            return "";
        }
    }

    private static bool ReadAt(FileStream file, long at, byte[] buffer)
    {
        file.Seek(at, SeekOrigin.Begin);
        var done = 0;
        while (done < buffer.Length)
        {
            var read = file.Read(buffer, done, buffer.Length - done);
            if (read <= 0) { return false; }
            done += read;
        }
        return true;
    }

    private static string Late(LogFileReader reader)
        => reader.StartedLate ? "only its last " + (LogFileReader.MaxRead / (1024 * 1024)).ToString(CultureInfo.CurrentCulture) + " MB" : "";

    /// <summary>The new lines of every log of the merged timeline, put on it again.</summary>
    private async void MergeMore()
    {
        if (_mergeReading || _mergeBuild != null || _merge == null) { return; }
        var parts = _merge;
        // Which entries were still being written before this read completes them.
        var openBefore = OpenOrigins();
        _mergeReading = true;
        (List<LogEntry> Entries, int Dropped)? merged;
        try
        {
            merged = await Task.Run(() =>
            {
                var changed = false;
                foreach (var part in parts.Where(p => p.Reader != null))
                {
                    try
                    {
                        var read = part.Reader.ReadNew();
                        part.Skipped += read.SkippedBytes;
                        part.Length = part.Reader.Length;
                        if (part.Failed.Length > 0) { part.Failed = ""; changed = true; }
                        if (read.Restarted)
                        {
                            // Read again from its start: its bookmarks do not move to the lines of the new file.
                            var again = LoadDocument(read, part.Reader.Path, null);
                            lock (part.Changing)
                            {
                                part.Document = again;
                                part.Generation++;
                            }
                            // The file read now is the one the timeline knows from here on.
                            part.Print = Fingerprint(part.Reader.Path, part.Reader.Length);
                            part.PrintLength = part.Reader.Length;
                            part.Stamp = File.GetCreationTimeUtc(part.Reader.Path).Ticks;
                            part.Coverage = Late(part.Reader);
                            changed = true;
                        }
                        else if (read.Lines.Count > 0)
                        {
                            lock (part.Changing)
                            {
                                var from = part.Document.Append(read.Lines, read.ReplacesLast, read.EndsPartial);
                                LogViewing.MarkNoise(part.Document.Entries, from);
                            }
                            changed = true;
                        }
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
                    {
                        // A log that rolls over is gone for a moment; the next tick reads it again. Until then the timeline says so.
                        var failed = "not read since " + DateTime.Now.ToString("HH:mm:ss", CultureInfo.CurrentCulture) + " (" + ex.Message + ")";
                        if (part.Failed.Length == 0) { part.Failed = failed; changed = true; }
                    }
                }
                if (!changed) { return ((List<LogEntry>, int)?)null; }
                var entries = LogMerge.Merge(parts.Select(p => p.Source()).ToList(), null, out var dropped);
                return (entries, dropped);
            });
        }
        finally
        {
            _mergeReading = false;
        }
        if (_closed || _merge != parts || _mergeBuild != null || merged == null) { return; }
        var atEnd = AtEnd();
        var marked = MarkedOrigins(openBefore);
        _document.LoadEntries(merged.Value.Entries, _document.FormatName);
        PublishMergeCoverage(merged.Value.Dropped);
        RestoreMarks(marked);
        _matches.Clear();
        _updated = DateTime.Now;
        ShowRows(rebuild: false);
        FindAgain();
        if (atEnd) { ScrollToEnd(); }
        ShowStatusAfterRead();
    }

    // --- The list -----------------------------------------------------------------------------

    /// <summary>
    /// The rows of the entries the filter and the search keep. Without <paramref name="rebuild"/>,
    /// the rows on screen that did not change stay, so the chosen one stays chosen.
    /// </summary>
    private void ShowRows(bool rebuild, IReadOnlyList<int> keep = null, IReadOnlyDictionary<int, HighlightRule> colours = null, bool coloursIncomplete = false)
    {
        var chosen = (EntryList.SelectedItem as LogRow)?.Key;
        var rows = new List<LogRow>();
        _noiseHidden.Clear();
        _highlightIncomplete = coloursIncomplete;
        if (keep != null)
        {
            var marks = Highlights();
            foreach (var i in keep) { rows.Add(Row(i, marks, colours)); }
            if (_hideNoise) { _noiseHidden.AddRange(_keptNoise); }
        }
        else
        {
            // The filter first, with its own time budget; the highlight rules after, with theirs. The search
            // is the one the list shows: a search still being typed or matched comes when it is ready.
            var pass = _shownQuery.Begin();
            var shown = new List<int>();
            for (var i = 0; i < _document.Entries.Count; i++)
            {
                if (Shows(_document.Entries[i], pass, i)) { shown.Add(i); }
            }
            var marks = Highlights();
            foreach (var i in shown) { rows.Add(Row(i, marks)); }
            if (!_shownFind) { _incomplete = pass.Problem; }
            // The rows now stand for this filter and search: the proof names these, and nothing typed later.
            _rowsSearch = _shownFind || _shownQuery.IsEmpty ? "" : _shownText;
        }
        var same = 0;
        if (!rebuild)
        {
            while (same < rows.Count && same < _rows.Count && rows[same].Key == _rows[same].Key) { same++; }
        }
        _rows.ReplaceFrom(same, rows.GetRange(same, rows.Count - same));
        if (chosen != null && EntryList.SelectedItem == null) { EntryList.SelectedItem = _rows.FirstOrDefault(r => r.Key == chosen); }
        ShowMarks();
        ShowFilters();
        ShowEntry();
    }

    /// <summary>The sign before each row: a star for a bookmark, an arrow for a match of Find.</summary>
    private void ShowMarks()
    {
        // In high contrast a highlighted row has no colour of its own: a square marks it.
        foreach (var row in _rows)
        {
            row.Mark = _bookmarks.Contains(row.Index) ? "\u2605" : _findMode && _matches.Contains(row.Index) ? "\u25B6"
                : row.Highlight != null && SystemParameters.HighContrast ? "\u25A0" : "";
        }
    }

    private void OnFindModeChanged(object sender, RoutedEventArgs e)
    {
        if (EntryList == null) { return; }
        _findMode = FindBox.IsChecked == true;
        _matches.Clear();
        // The search is matched again in the new mode.
        OnSearch(LogSearch, null);
    }

    /// <summary>Chooses the next (or the earlier) row that Find matched, wrapping around, and says which of how many it is.</summary>
    private void GoToMatch(bool forward, bool fromStart = false)
    {
        var shown = _rows.Where(r => _matches.Contains(r.Index)).Select(r => r.Index).ToList();
        if (shown.Count == 0)
        {
            if (!fromStart) { Say(_query.IsEmpty ? "Type what to find in the search box first." : "No match is shown."); }
            return;
        }
        var current = fromStart ? -1 : (EntryList.SelectedItem as LogRow)?.Index ?? -1;
        var target = LogNavigation.Next(shown, current, forward);
        ChooseEntry(target);
        // A search that has just run shows its count itself.
        if (!fromStart) { Say("Match " + (shown.IndexOf(target) + 1).ToString("N0", CultureInfo.CurrentCulture) + " of " + shown.Count.ToString("N0", CultureInfo.CurrentCulture) + "."); }
    }

    /// <summary>The file lines of the bookmarked entries, to find them again after the entries were read anew.</summary>
    private List<int> MarkedLines()
        => _bookmarks.Where(i => i >= 0 && i < _document.Entries.Count).Select(i => _document.Entries[i].Line).Where(l => l > 0).ToList();

    /// <summary>The bookmarks on the entries at these file lines, where they still are.</summary>
    private void RemarkLines(List<int> lines)
    {
        _bookmarks.Clear();
        _matches.Clear();
        var wanted = new HashSet<int>(lines);
        for (var i = 0; i < _document.Entries.Count && wanted.Count > 0; i++)
        {
            if (wanted.Remove(_document.Entries[i].Line)) { _bookmarks.Add(i); }
        }
    }

    /// <summary>Puts a bookmark on the chosen row, or takes it off.</summary>
    private void ToggleBookmark()
    {
        if (EntryList.SelectedItem is not LogRow row) { return; }
        if (!_bookmarks.Remove(row.Index)) { _bookmarks.Add(row.Index); }
        ShowMarks();
        Say(TextFormat.Count(_bookmarks.Count, "bookmark") + ". F2 goes to the next one, Shift+F2 to the one before.");
    }

    private void GoToBookmark(bool forward)
    {
        var shown = _rows.Where(r => _bookmarks.Contains(r.Index)).Select(r => r.Index).ToList();
        if (shown.Count == 0)
        {
            Say("No bookmark is shown. Ctrl+B puts one on the chosen entry.");
            return;
        }
        ChooseEntry(LogNavigation.Next(shown, (EntryList.SelectedItem as LogRow)?.Index ?? -1, forward));
    }

    /// <summary>Chooses the row of the entry with this index in the document, and shows it.</summary>
    private void ChooseEntry(int entryIndex)
    {
        var row = _rows.FirstOrDefault(r => r.Index == entryIndex);
        if (row == null) { return; }
        EntryList.SelectedItem = row;
        EntryList.ScrollIntoView(row);
        (EntryList.ItemContainerGenerator.ContainerFromItem(row) as ListBoxItem)?.Focus();
    }

    /// <summary>Enter in Go to: a line number, a time or a date and time.</summary>
    private void OnGoToKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { GoToBox.Clear(); EntryList.Focus(); e.Handled = true; return; }
        if (e.Key != Key.Enter) { return; }
        e.Handled = true;
        var index = LogNavigation.GoTo(_rows.Select(r => r.Entry).ToList(), GoToBox.Text, out var problem);
        if (index < 0) { Say(problem); return; }
        ChooseEntry(_rows[index].Index);
    }

    private void OnEncodingChosen(object sender, SelectionChangedEventArgs e)
    {
        if (EntryList == null || _switchingTab) { return; }
        _encoding = EncodingOf(EncodingBox.SelectedIndex);
        // The file is read again from its start in the chosen encoding.
        if (_reader != null) { LoadFile(_reader.Path); }
    }

    /// <summary>The rows of the entries from <paramref name="from"/> on, which a read added or changed; the rows before stay.</summary>
    private void AddRowsFrom(int from)
    {
        var chosen = (EntryList.SelectedItem as LogRow)?.Key;
        var keep = _rows.Count;
        while (keep > 0 && _rows[keep - 1].Index >= from) { keep--; }
        // The search the list shows, not one still being typed: the rows before and after stand for the same one.
        var pass = _shownQuery.Begin();
        if (_shownFind && !_shownQuery.IsEmpty)
        {
            // New entries of a followed log are found too, within a time budget of their own.
            _matches.RemoveWhere(i => i >= from);
            for (var i = from; i < _document.Entries.Count; i++) { if (pass.Matches(_document.Entries[i])) { _matches.Add(i); } }
            if (pass.Stopped) { _incomplete = pass.Problem; }
            pass = _shownQuery.Begin();
        }
        _noiseHidden.RemoveAll(i => i >= from);
        var rows = new List<LogRow>();
        var marks = Highlights();
        for (var i = from; i < _document.Entries.Count; i++)
        {
            if (Shows(_document.Entries[i], pass, i)) { rows.Add(Row(i, marks)); }
        }
        if (!_shownFind && pass.Stopped) { _incomplete = pass.Problem; }
        _rows.ReplaceFrom(keep, rows);
        if (chosen != null && EntryList.SelectedItem == null) { EntryList.SelectedItem = _rows.LastOrDefault(r => r.Key == chosen); }
        ShowMarks();
        ShowFilters();
        ShowEntry();
    }

    /// <summary>
    /// Whether the list shows an entry: by the filter, the search (in this pass), and whether known
    /// noise is hidden; an entry kept but hidden as noise is counted.
    /// </summary>
    private bool Shows(LogEntry entry, LogQueryPass pass, int index)
    {
        if (!LogEntries.Shows(entry, _shownFilter, "") || !_shownFind && !pass.Matches(entry)) { return false; }
        if (_hideNoise && entry.Noise.Length > 0)
        {
            _noiseHidden.Add(index);
            return false;
        }
        return true;
    }

    /// <summary>How many entries the filter and the search keep that are hidden as known noise.</summary>
    private int HiddenNoise() => _noiseHidden.Count;

    // The filter counts of the entries as they were at one revision.
    private readonly Dictionary<LogFilter, int> _counts = new();
    private int _countsRevision = -1;
    private int _countsOf = -1;
    private int _noiseCount;

    // The entries a background search kept but hid as known noise, for the rows it hands over.
    private List<int> _keptNoise = new();

    /// <summary>The filter links with their counts; a run's own filters (findings, changes) only for a run, Errors only for a file.</summary>
    private void ShowFilters()
    {
        var entries = _document.Entries;
        if (_countsRevision != _document.Revision || _countsOf != entries.Count)
        {
            // Counted once per change of the entries, not on every redraw.
            _counts.Clear();
            _noiseCount = entries.Count(e => e.Noise.Length > 0);
            _countsRevision = _document.Revision;
            _countsOf = entries.Count;
        }
        void Set(Button button, LogFilter filter, string label, bool offered)
        {
            button.Visibility = offered ? Visibility.Visible : Visibility.Collapsed;
            if (!_counts.TryGetValue(filter, out var number)) { _counts[filter] = number = LogEntries.Count(entries, filter); }
            var count = number.ToString("N0", CultureInfo.CurrentCulture);
            // The filter the rows on screen stand for: one chosen while its search runs is shown once its rows are.
            var on = _shownFilter == filter;
            button.Content = label + " (" + count + ")";
            button.FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal;
            AutomationProperties.SetItemStatus(button, on ? "Shown" : "");
            AutomationProperties.SetName(button, label + ", " + count + (number == 1 ? " entry" : " entries") + (on ? ", shown" : ""));
        }
        Set(FilterAll, LogFilter.All, "All", true);
        Set(FilterProblems, LogFilter.WarningsAndErrors, "Warnings and errors", true);
        Set(FilterErrors, LogFilter.Errors, "Errors", !_runMode);
        Set(FilterFindings, LogFilter.Findings, "Findings", _runMode);
        Set(FilterChanges, LogFilter.Changes, "Changes", _runMode);
        var noise = _noiseCount;
        NoiseBox.Visibility = noise > 0 ? Visibility.Visible : Visibility.Collapsed;
        NoiseBox.Content = "Hide known noise (" + noise.ToString("N0", CultureInfo.CurrentCulture) + ")";
        AutomationProperties.SetName(NoiseBox, "Hide known noise, " + noise.ToString("N0", CultureInfo.CurrentCulture) + (noise == 1 ? " entry" : " entries"));
        FirstErrorButton.Visibility = _rows.Any(r => r.Entry.Kind == LogKind.Error) ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>The chosen entry whole: its date and time, type, component, line number and every line.</summary>
    private void ShowEntry()
    {
        var row = EntryList.SelectedItem as LogRow;
        if (row == null)
        {
            EntryText.Text = _rows.Count == 0 ? "" : "Choose an entry to see it whole here.";
            return;
        }
        var text = EntryHeader(row.Entry, LineNumbers) + Elapsed(row) + Environment.NewLine + row.Entry.FullText;
        var meaning = LogViewing.Explanation(row.Entry);
        if (meaning.Length > 0) { text += Environment.NewLine + Environment.NewLine + meaning; }
        if (row.Entry.Opens.Length > 0)
        {
            text += Environment.NewLine + Environment.NewLine + (row.Entry.Finds.Length > 0
                ? "Press Enter (or double-click) to open " + row.Entry.Opens + " here with this app's lines searched; Back to package (or Backspace) comes back here."
                : "Press Enter (or double-click) to open this file here; Back to package (or Backspace) comes back here.");
        }
        EntryText.Text = text;
    }

    /// <summary>The time since the entry shown before it, and since the nearest bookmark before it, in the log's own clock.</summary>
    private string Elapsed(LogRow row)
    {
        var at = _rows.IndexOf(row);
        var parts = new List<string>();
        if (at > 0 && LogNavigation.Elapsed(_rows[at - 1].Entry, row.Entry) is TimeSpan step) { parts.Add(LogNavigation.Since(step, "the entry above")); }
        var mark = _rows.Take(Math.Max(0, at)).LastOrDefault(r => _bookmarks.Contains(r.Index));
        if (mark != null && LogNavigation.Elapsed(mark.Entry, row.Entry) is TimeSpan since) { parts.Add(LogNavigation.Since(since, "the bookmark") + (mark.Entry.Line > 0 ? " at line " + mark.Entry.Line.ToString(CultureInfo.CurrentCulture) : "")); }
        return parts.Count == 0 ? "" : "  (" + string.Join("; ", parts) + ")";
    }

    /// <summary>"2026-12-18 10:16:22  ERROR  AppWorkload  line 1234": what is known of an entry besides its text.</summary>
    internal static string EntryHeader(LogEntry entry, bool lineNumber)
    {
        var parts = new List<string>();
        var stamp = (entry.Date + " " + entry.Time).Trim();
        if (stamp.Length > 0) { parts.Add(entry.Zone.Length > 0 ? stamp + " (" + entry.Zone + ")" : stamp); }
        parts.Add(entry.Word);
        if (entry.Id.Length > 0) { parts.Add(entry.Id); }
        if (entry.Component.Length > 0) { parts.Add(entry.Component); }
        if (lineNumber && entry.Line > 0) { parts.Add("line " + entry.Line.ToString(CultureInfo.CurrentCulture)); }
        return string.Join("  ", parts);
    }

    /// <summary>Line numbers are those of the file: not for a run, nor when only the end of a large file was read.</summary>
    private bool LineNumbers => !_runMode && _reader?.StartedLate != true;

    private void OnNoiseChanged(object sender, RoutedEventArgs e)
    {
        if (EntryList == null) { return; }
        _hideNoise = NoiseBox.IsChecked == true;
        ShowRows(rebuild: true);
        ShowStatus();
    }

    private void OnFirstError(object sender, RoutedEventArgs e) => GoToError(-1, forward: true);

    /// <summary>Chooses the next (or the earlier) error the list shows, from row <paramref name="from"/>.</summary>
    private void GoToError(int from, bool forward)
    {
        var index = LogViewing.NextError(_rows.Select(r => r.Entry).ToList(), from, forward);
        if (index < 0)
        {
            Say(forward ? "No error after this entry in the list." : "No error before this entry in the list.");
            return;
        }
        EntryList.SelectedIndex = index;
        EntryList.ScrollIntoView(_rows[index]);
        (EntryList.ItemContainerGenerator.ContainerFromIndex(index) as ListBoxItem)?.Focus();
    }

    /// <summary>The proof for IT: the errors and warnings the list shows (or the chosen entry alone when one is chosen and Shift is held), unmasked.</summary>
    private void OnCopyProof(object sender, RoutedEventArgs e) => CopyProof(chosenOnly: Keyboard.Modifiers == ModifierKeys.Shift);

    private void CopyProof(bool chosenOnly)
    {
        var chosen = EntryList.SelectedItem as LogRow;
        if (chosenOnly && chosen == null)
        {
            Say("Choose an entry first: Shift with Copy proof copies only the chosen entry.");
            return;
        }
        var shown = chosenOnly ? new List<LogEntry> { chosen.Entry } : _rows.Select(r => r.Entry).ToList();
        if (shown.Count == 0) { return; }
        var context = new ProofContext
        {
            Source = _runMode ? Title : (_sourceName.Length > 0 ? _sourceName : "the log"),
            StartedLate = _reader?.StartedLate == true && _page < 0,
            SkippedBytes = _skipped,
            DroppedLines = _document.DroppedLines,
            TotalEntries = _document.Entries.Count,
            Filter = _shownFilter == LogFilter.All ? "" : _shownFilter.ToString(),
            Search = _rowsSearch,
            HiddenNoise = HiddenNoise(),
            Incomplete = _rowsSearch.Length == 0 && !_shownFind ? "" : _incomplete,
            Original = entry => _merge == null ? _document.Original(entry) : MergedFrom(entry)?.Original(entry),
            Log = entry => MergedFrom(entry)?.Name,
        };
        Say(CopyText(LogViewing.Proof(context, shown))
            ? "Proof copied: " + (chosenOnly ? "the chosen entry" : "the errors and warnings the list shows") + ", with the original lines."
            : "The proof could not be copied: another program holds the clipboard. Try again.");
    }

    // The log of the merged timeline an entry was read from, also when that log was read anew since; or null.
    private MergePart MergedFrom(LogEntry entry)
        => _merge?.FirstOrDefault(p => entry.Origin.StartsWith(p.Tab.Id.ToString(CultureInfo.InvariantCulture) + ".", StringComparison.Ordinal));

    private void OnEntryChosen(object sender, SelectionChangedEventArgs e) => ShowEntry();

    private void OnFilter(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string tag } && Enum.TryParse(tag, out LogFilter filter))
        {
            _filter = filter;
            // With a search, or while a search or a switch of Find is still on its way, the rows are
            // matched away from the window's thread, for this filter.
            if (!_findMode && !_query.IsEmpty || SearchPending()) { OnSearch(LogSearch, null); return; }
            _shownFilter = filter;
            ShowRows(rebuild: true);
            ScrollToEnd();
            ShowStatus();
        }
    }

    private CancellationTokenSource _search;

    // What is typed, or the Find switch, differs from what the rows on screen stand for.
    private bool SearchPending() => LogSearch.Text.Trim() != _shownText || _findMode != _shownFind;

    // The search the shown rows were made for: the proof names it, not text typed since.
    private string _rowsSearch = "";

    // A highlight rule ran out of time: rows after it are not coloured, and the status line says so.
    private bool _highlightIncomplete;

    // The filter the rows on screen stand for: a filter chosen while its search still runs counts once it is shown.
    private LogFilter _shownFilter = LogFilter.All;

    /// <summary>
    /// A new search is matched away from the window's thread, so typing never waits for it; a newer
    /// search cancels an older one, and a result is shown only for the entries it was made for.
    /// Without a <paramref name="sender"/> a read asks for it, not the user.
    /// </summary>
    private async void OnSearch(object sender, TextChangedEventArgs e)
    {
        // The user's own search shows its result, also when a read starts it again before it is done.
        if (sender != null) { _held = ""; }
        var typed = LogSearch.Text.Trim();
        var query = LogQuery.Parse(typed);
        _query = query;
        LogSearchLabel.Visibility = LogSearch.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (EntryList == null) { return; }
        _search?.Cancel();
        var cancel = new CancellationTokenSource();
        _search = cancel;
        // A snapshot: the entries as they are now and the revision they belong to. An entry that
        // later grows is replaced by a copy in the document, so the snapshot does not change.
        var entries = _document.Entries.ToList();
        var revision = _document.Revision;
        var filter = _filter;
        var hideNoise = _hideNoise;
        var findMode = _findMode;
        var rules = _settings.Rules.ToList();
        (List<int> Found, List<int> Noise, string Problem, Dictionary<int, HighlightRule> Colours, bool ColoursIncomplete) result;
        try
        {
            result = await Task.Run(() =>
            {
                var pass = query.Begin();
                var found = new List<int>();
                var noise = new List<int>();
                for (var i = 0; i < entries.Count; i++)
                {
                    if (i % 256 == 0) { cancel.Token.ThrowIfCancellationRequested(); }
                    var entry = entries[i];
                    var kept = findMode || LogEntries.Shows(entry, filter, "");
                    if (kept && pass.Matches(entry))
                    {
                        if (!findMode && hideNoise && entry.Noise.Length > 0) { noise.Add(i); } else { found.Add(i); }
                    }
                    if (pass.Stopped) { break; }
                }
                // The rows it keeps are coloured here too, away from the window's thread.
                var colours = new Dictionary<int, HighlightRule>();
                var highlighter = new Highlighter(rules, SearchColourBudget);
                foreach (var i in found)
                {
                    if (i % 256 == 0) { cancel.Token.ThrowIfCancellationRequested(); }
                    var rule = highlighter.For(entries[i]);
                    if (rule != null) { colours[i] = rule; }
                    if (highlighter.Incomplete) { break; }
                }
                return (found, noise, pass.Problem, colours, highlighter.Incomplete);
            }, cancel.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        if (_closed || cancel != _search || _query != query || findMode != _findMode) { return; }
        if (filter != _filter)
        {
            // A filter chosen while the search ran: match again for it, never show the old one under the new button.
            OnSearch(sender, null);
            return;
        }
        var stable = _document.ChangedFrom(revision);
        if (stable == 0 && _document.Revision != revision)
        {
            // The entries were read anew while the search ran: search them again, never show an old result.
            OnSearch(sender, null);
            return;
        }
        _incomplete = result.Problem;
        if (stable < entries.Count || _document.Entries.Count != entries.Count)
        {
            // Entries were added or changed at the end while the search ran: its result stands for
            // the entries before them, and the rest are matched here, within a budget of their own.
            result.Found.RemoveAll(i => i >= stable);
            result.Noise.RemoveAll(i => i >= stable);
            var tail = query.Begin();
            for (var i = stable; i < _document.Entries.Count && !tail.Stopped; i++)
            {
                var entry = _document.Entries[i];
                if ((findMode || LogEntries.Shows(entry, filter, "")) && tail.Matches(entry))
                {
                    if (!findMode && hideNoise && entry.Noise.Length > 0) { result.Noise.Add(i); } else { result.Found.Add(i); }
                }
            }
            if (tail.Stopped) { _incomplete = tail.Problem; }
        }
        _shownQuery = query;
        _shownText = typed;
        _shownFilter = filter;
        _shownFind = findMode;
        _rowsSearch = query.IsEmpty || findMode ? "" : typed;
        if (findMode)
        {
            _matches = query.IsEmpty ? new HashSet<int>() : new HashSet<int>(result.Found);
            ShowRows(rebuild: true);
            if (_matches.Count > 0) { GoToMatch(forward: true, fromStart: true); }
            if (sender == null) { ShowStatusAfterRead(); } else { ShowStatus(); }
            return;
        }
        _keptNoise = result.Noise;
        if (filter == _filter && hideNoise == _hideNoise)
        {
            // Rows matched after the search (new entries) are coloured here, within the window's budget.
            var colours = ColoursFor(result.Found, result.Colours, stable, out var tailIncomplete);
            ShowRows(rebuild: true, result.Found, colours, result.ColoursIncomplete || tailIncomplete);
        }
        else { ShowRows(rebuild: true); }
        ScrollToEnd();
        ShowStatus();
    }

    // The colours found beside the search, and on the window's thread for the entries added since.
    private Dictionary<int, HighlightRule> ColoursFor(List<int> found, Dictionary<int, HighlightRule> colours, int stable, out bool incomplete)
    {
        var all = new Dictionary<int, HighlightRule>(colours);
        var marks = Highlights();
        foreach (var i in found.Where(i => i >= stable))
        {
            all.Remove(i);
            var rule = marks.For(_document.Entries[i]);
            if (rule != null) { all[i] = rule; }
        }
        incomplete = marks.Incomplete;
        return all;
    }

    /// <summary>After new entries are shown in Find mode, the search finds its matches in them again.</summary>
    private void FindAgain()
    {
        if (_findMode && !_query.IsEmpty && !_closed) { OnSearch(null, null); }
    }

    private void OnSearchKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && LogSearch.Text.Length > 0)
        {
            LogSearch.Clear();
            e.Handled = true;
        }
        else if (e.Key == Key.Down && _rows.Count > 0)
        {
            // From the search to the list: the first row it kept.
            EntryList.SelectedIndex = EntryList.SelectedIndex < 0 ? 0 : EntryList.SelectedIndex;
            (EntryList.ItemContainerGenerator.ContainerFromIndex(EntryList.SelectedIndex) as ListBoxItem)?.Focus();
            e.Handled = true;
        }
    }

    /// <summary>Ctrl+C in the list copies the chosen entry whole.</summary>
    private void OnListKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.C && Keyboard.Modifiers == ModifierKeys.Control && EntryList.SelectedItem is LogRow row)
        {
            CopyText(EntryHeader(row.Entry, LineNumbers) + Environment.NewLine + row.Entry.FullText);
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && EntryList.SelectedItem is LogRow { Entry.Opens.Length: > 0 } item)
        {
            OpenPackageItem(item.Entry.Opens, item.Entry.Finds);
            e.Handled = true;
        }
    }

    private void OnListDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (EntryList.SelectedItem is LogRow { Entry.Opens.Length: > 0 } item) { OpenPackageItem(item.Entry.Opens, item.Entry.Finds); }
    }

    /// <summary>A file of a package is shown: the package can be shown again.</summary>
    internal bool CanGoBackToPackage => _packagePath != null && _packageItem != null && !_runMode;

    /// <summary>Shows the package again, with the file the user came from selected.</summary>
    private void BackToPackage()
    {
        if (!CanGoBackToPackage) { return; }
        _packageReturn = _packageItem;
        // The search an opened file brought along (an app's ID) stays with that file.
        if (_packageSearch != null) { LogSearch.Text = _packageSearch; }
        LoadFile(_packagePath);
    }

    private void OnBackToPackage(object sender, RoutedEventArgs e) => BackToPackage();

    /// <summary>The button back to the package, only while one of its files is shown.</summary>
    private void ShowBackToPackage()
    {
        BackToPackageButton.Visibility = CanGoBackToPackage ? Visibility.Visible : Visibility.Collapsed;
        if (!CanGoBackToPackage) { return; }
        var package = SafeName(_packagePath);
        // The name stays the button's own words; the package is named in the help text and the tooltip.
        AutomationProperties.SetHelpText(BackToPackageButton, "Shows the list of files of " + package + " again, at the file you opened. Backspace does the same.");
        BackToPackageButton.ToolTip = "Back to " + package + " (Backspace)";
    }

    /// <summary>In the package shown again, the file the user came back from; otherwise the first row.</summary>
    private void SelectReturned()
    {
        var returned = _packageReturn;
        _packageReturn = null;
        var at = -1;
        for (var i = 0; returned != null && i < _rows.Count; i++)
        {
            if (string.Equals(_rows[i].Entry.Opens, returned, StringComparison.Ordinal)) { at = i; break; }
        }
        EntryList.SelectedIndex = at >= 0 ? at : _rows.Count > 0 ? 0 : -1;
        if (at < 0) { return; }
        EntryList.ScrollIntoView(EntryList.SelectedItem);
        if (EntryList.ItemContainerGenerator.ContainerFromIndex(at) is ListBoxItem row) { row.Focus(); }
        else { EntryList.Focus(); }
    }

    /// <summary>Ctrl+F searches, Ctrl+O opens a file, F5 reads the file again from its start.</summary>
    private void OnWindowKey(object sender, KeyEventArgs e)
    {
        // Nothing to search or go to while no log is open.
        if (!HasLog && (e.Key is Key.F2 or Key.F3 or Key.F8 || Keyboard.Modifiers == ModifierKeys.Control && e.Key is (Key.F or Key.G or Key.B)))
        {
            e.Handled = true;
        }
        else if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
        {
            LogSearch.Focus();
            LogSearch.SelectAll();
            e.Handled = true;
        }
        else if (e.Key == Key.O && Keyboard.Modifiers == ModifierKeys.Control && !_runMode)
        {
            ChooseFile();
            e.Handled = true;
        }
        else if (e.Key == Key.F5 && !_runMode && (_reader != null || _packagePath != null || _merge != null || _deferred != null))
        {
            if (_merge != null) { OnMerge(MergeButton, null); }
            else { ReadAgain(); }
            e.Handled = true;
        }
        else if (e.Key == Key.F3)
        {
            if (_findMode) { GoToMatch(forward: Keyboard.Modifiers != ModifierKeys.Shift); }
            else
            {
                // Without Find, every row the search keeps is a match: the next row.
                var next = Math.Max(0, Math.Min(_rows.Count - 1, EntryList.SelectedIndex + (Keyboard.Modifiers == ModifierKeys.Shift ? -1 : 1)));
                if (_rows.Count > 0) { ChooseEntry(_rows[next].Index); }
            }
            e.Handled = true;
        }
        else if (e.Key == Key.G && Keyboard.Modifiers == ModifierKeys.Control)
        {
            GoToBox.Focus();
            GoToBox.SelectAll();
            e.Handled = true;
        }
        else if (e.Key == Key.B && Keyboard.Modifiers == ModifierKeys.Control && !(Keyboard.FocusedElement is TextBox))
        {
            ToggleBookmark();
            e.Handled = true;
        }
        else if (e.Key == Key.F2)
        {
            GoToBookmark(forward: Keyboard.Modifiers != ModifierKeys.Shift);
            e.Handled = true;
        }
        else if (e.Key == Key.F8)
        {
            GoToError(EntryList.SelectedIndex, forward: Keyboard.Modifiers != ModifierKeys.Shift);
            e.Handled = true;
        }
        else if (e.Key == Key.Back && CanGoBackToPackage && !(Keyboard.FocusedElement is TextBox { IsReadOnly: false }))
        {
            // Backspace still deletes where text can be typed (the search, a path) and goes back everywhere else.
            BackToPackage();
            e.Handled = true;
        }
        else if (e.Key == Key.Tab && (Keyboard.Modifiers & ModifierKeys.Control) != 0 && _tabs.Count > 1)
        {
            var at = _tab == null ? -1 : _tabs.IndexOf(_tab);
            var step = (Keyboard.Modifiers & ModifierKeys.Shift) != 0 ? -1 : 1;
            SwitchTo(_tabs[((at < 0 ? 0 : at + step) % _tabs.Count + _tabs.Count) % _tabs.Count]);
            e.Handled = true;
        }
        else if (e.Key == Key.W && Keyboard.Modifiers == ModifierKeys.Control && _tab != null && !_runMode)
        {
            // In the merged timeline no tab is in front: Ctrl+W goes back to the tab it came from.
            if (_merge != null) { BackToTab(); }
            else { CloseTab(_tab); }
            e.Handled = true;
        }
    }

    /// <summary>The entries the list shows now, as text: one block per entry, its header line first.</summary>
    private void OnCopyShown(object sender, RoutedEventArgs e)
    {
        var text = new StringBuilder();
        foreach (var row in _rows)
        {
            text.Append(EntryHeader(row.Entry, LineNumbers)).Append("  ").AppendLine(row.Entry.FullText);
        }
        if (text.Length > 0)
        {
            Say(CopyText(text.ToString())
                ? _rows.Count.ToString("N0", CultureInfo.CurrentCulture) + " entries copied."
                : "Nothing was copied: another program holds the clipboard. Try again.");
        }
    }

    private static string EncodingName(Encoding encoding) => encoding switch
    {
        UTF8Encoding => "UTF-8",
        UnicodeEncoding when encoding.CodePage == 1201 => "UTF-16 BE",
        UnicodeEncoding => "UTF-16 LE",
        _ => encoding.EncodingName,
    };

    /// <summary>Tests put their own here, so they never touch the clipboard of the account they run in.</summary>
    internal static Action<string> SetClipboard { get; set; } = Clipboard.SetText;

    /// <summary>Puts text on the clipboard; false when another program holds it.</summary>
    private static bool CopyText(string text)
    {
        try
        {
            SetClipboard(text);
            return true;
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            return false;
        }
        catch (System.Runtime.InteropServices.ExternalException)
        {
            return false;
        }
    }

    /// <summary>What the window shows, in one line: the file, how many entries, the format, and what it is doing.</summary>
    private void ShowStatus()
    {
        if (_error.Length > 0)
        {
            StatusText.Text = _error;
            StatusText.Foreground = ThemeBrush.For(Tone.Error);
            return;
        }
        StatusText.Foreground = ThemeBrush.Get("TextMuted");
        if (!_runMode && _reader == null && _merge == null)
        {
            if (_sourceName.Length == 0 || _updated == default)
            {
                StatusText.Text = "Reads Configuration Manager and Intune Management Extension logs, "
                    + "Windows Installer, servicing, Windows Update, SetupAPI, W3C, JSON lines, CSV and many other formats, saved event logs, support and MDM diagnostics packages, "
                    + ProductInfo.DisplayName + " run logs and plain text.";
                return;
            }
        }
        var parts = new List<string>
        {
            _document.Entries.Count.ToString("N0", CultureInfo.CurrentCulture) + (_document.Entries.Count == 1 ? " entry" : " entries"),
        };
        if (_rows.Count != _document.Entries.Count) { parts.Add(_rows.Count.ToString("N0", CultureInfo.CurrentCulture) + " shown"); }
        if (!_runMode) { parts.Add(_document.FormatName); }
        if (_reader?.Encoding != null) { parts.Add(EncodingName(_reader.Encoding) + (_encoding == null ? "" : ", as chosen")); }
        if (_highlightIncomplete) { parts.Add("highlighting stopped part way: a rule took too long"); }
        if (_findMode && !_query.IsEmpty) { parts.Add(TextFormat.Count(_matches.Count, "match", "matches") + " (F3)"); }
        var hidden = HiddenNoise();
        if (hidden > 0) { parts.Add(hidden.ToString("N0", CultureInfo.CurrentCulture) + " known noise hidden"); }
        if (_query.Problem.Length > 0) { parts.Add(_query.Problem); }
        if (!_query.IsEmpty && _incomplete.Length > 0) { parts.Add(_incomplete); }
        if (_page >= 0 && PageBox.Items.Count > 1)
        {
            parts.Add("part " + (_page + 1).ToString("N0", CultureInfo.CurrentCulture) + " of " + (PageBox.Items.Count - 1).ToString("N0", CultureInfo.CurrentCulture) + ", not followed");
        }
        else if (_reader?.StartedLate == true) { parts.Add("the last " + (LogFileReader.MaxRead / (1024 * 1024)).ToString(CultureInfo.CurrentCulture) + " MB of a larger file; Part reads the earlier parts"); }
        if (_skipped > 0) { parts.Add(TextFormat.Number(Math.Ceiling(_skipped / 1048576.0)) + " MB passed over while following: the log grew faster than it can be shown"); }
        if (_document.DroppedLines > 0) { parts.Add(TextFormat.Count(_document.DroppedLines, "oldest line") + " let go to keep the newest " + TextFormat.Number(LogDocument.MaxLines)); }
        if (!_runMode && _updated != default)
        {
            parts.Add(((_reader != null && _page < 0 || _merge != null) && FollowBox.IsChecked == true ? "following, last read " : "read ") + _updated.ToString("HH:mm:ss", CultureInfo.CurrentCulture));
        }
        if (_note.Length > 0) { parts.Add(_note); }
        StatusText.Text = string.Join(" · ", parts);
    }

    private bool AtEnd()
    {
        var scroll = Scroll();
        return scroll == null || scroll.VerticalOffset + scroll.ViewportHeight >= scroll.ExtentHeight - 2;
    }

    private void ScrollToEnd()
    {
        if (_rows.Count > 0) { EntryList.ScrollIntoView(_rows[_rows.Count - 1]); }
    }

    /// <summary>The scroll viewer inside the list, once the list is on screen.</summary>
    private ScrollViewer Scroll()
    {
        DependencyObject node = EntryList;
        while (node != null && node is not ScrollViewer)
        {
            node = VisualTreeHelper.GetChildrenCount(node) > 0 ? VisualTreeHelper.GetChild(node, 0) : null;
        }
        return node as ScrollViewer;
    }

    /// <summary>Brushes set from code belong to the theme they were made in; the rows are made again.</summary>
    private void OnThemeChanged()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(OnThemeChanged));
            return;
        }
        ShowRows(rebuild: true);
        ShowStatus();
        ThemeManager.ApplyTitleBar(this);
    }
}

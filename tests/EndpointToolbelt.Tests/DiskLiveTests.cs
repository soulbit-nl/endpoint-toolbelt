using EndpointToolbelt.App.Core;
using EndpointToolbelt.App.Ui;
using EndpointToolbelt.Platform;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Xunit;

namespace EndpointToolbelt.Tests;

/// <summary>
/// Analyze disk space while the scan runs: the folder tree grows on screen as the folders are
/// counted, the sizes seen then only grow and end at the scan's result, and the window stays
/// responsive (its helper keeps moving) while the drive is read. The class runs alone: every window
/// test shares one window thread, and a test of another class run there in the middle of a
/// measurement would be counted as a stall of this view.
/// </summary>
[Collection(WindowThreadAlone.Name)]
public class DiskLiveTests
{
    private readonly Xunit.Abstractions.ITestOutputHelper _output;

    public DiskLiveTests(Xunit.Abstractions.ITestOutputHelper output) => _output = output;

    /// <summary>
    /// A drive in memory made of a regular tree: <c>width</c> folders in each folder down to
    /// <c>depth</c>, and <c>files</c> files in each, with sizes that follow from their paths. A
    /// folder for which <see cref="Hold"/> says so waits until <see cref="Release"/>.
    /// </summary>
    internal sealed class TreeDrive : IDiskSource
    {
        private readonly int _width;
        private readonly int _depth;
        private readonly int _files;
        private readonly int _spin;
        private int _released;
        private long _id;

        public TreeDrive(int width, int depth, int files, int spin = 0)
        {
            _width = width;
            _depth = depth;
            _files = files;
            _spin = spin;
        }

        public Func<string, bool> Hold { get; set; }

        /// <summary>Folders the user may not list: their list is refused, as Windows refuses another user's profile.</summary>
        public Func<string, bool> Deny { get; set; }

        private static readonly string[] Extensions = { ".bin", ".txt", ".dll", ".JPG", ".jpg", "" };

        /// <summary>A pause in each folder's list, in milliseconds, as a drive that has to be waited for.</summary>
        public int Pause { get; set; }

        public void Release() => Volatile.Write(ref _released, 1);

        public int Folders => (int)Enumerable.Range(0, _depth + 1).Sum(l => Math.Pow(_width, l));

        private sealed class Handle : IDisposable
        {
            public string Path;
            public int Level;
            public void Dispose() { }
        }

        public IDisposable OpenRoot(string root, out DiskWalkRefusal refusal)
        {
            refusal = DiskWalkRefusal.None;
            return new Handle { Path = root };
        }

        public IDisposable OpenChild(IDisposable parent, string name, out DiskWalkRefusal refusal)
        {
            refusal = DiskWalkRefusal.None;
            var handle = (Handle)parent;
            return new Handle { Path = DiskScan.Join(handle.Path, name), Level = handle.Level + 1 };
        }

        public List<DiskWalkEntry> List(IDisposable folder, out DiskWalkRefusal refusal)
        {
            refusal = DiskWalkRefusal.None;
            var handle = (Handle)folder;
            if (Deny?.Invoke(handle.Path) == true)
            {
                refusal = DiskWalkRefusal.AccessDenied;
                return new List<DiskWalkEntry>();
            }
            if (Hold?.Invoke(handle.Path) == true)
            {
                var waited = Stopwatch.StartNew();
                while (Volatile.Read(ref _released) == 0 && waited.Elapsed < TimeSpan.FromSeconds(90)) { Thread.Sleep(2); }
            }
            if (_spin > 0) { Thread.SpinWait(_spin); }
            if (Pause > 0) { Thread.Sleep(Pause); }
            var entries = new List<DiskWalkEntry>();
            if (handle.Level < _depth)
            {
                for (var i = 0; i < _width; i++) { entries.Add(new DiskWalkEntry { Name = "d" + i, IsFolder = true }); }
            }
            var seed = Seed(handle.Path);
            for (var i = 0; i < _files; i++)
            {
                entries.Add(new DiskWalkEntry
                {
                    Name = "f" + i + Extensions[(seed + i) % Extensions.Length],
                    Allocated = 4096 * (1 + ((seed + i * 7) % 50)),
                    Length = 4000,
                    FileId = Interlocked.Increment(ref _id),
                });
            }
            return entries;
        }

        // A size seed that follows from the path only, the same in every scan.
        private static int Seed(string path)
        {
            unchecked
            {
                var hash = (int)2166136261;
                foreach (var c in path) { hash = (hash ^ c) * 16777619; }
                return hash & 0x7FFFFFFF;
            }
        }
    }

    private static IEnumerable<DiskNode> Below(DiskNode node, int levels)
    {
        yield return node;
        if (levels == 0) { yield break; }
        foreach (var folder in node.Folders)
        {
            foreach (var deeper in Below(folder, levels - 1)) { yield return deeper; }
        }
    }

    /// <summary>
    /// Scans <paramref name="drive"/> (which holds a folder) on a thread of its own, releases the
    /// folder once <paramref name="enough"/> holds (at most three minutes), and returns the result.
    /// </summary>
    private static DiskScan ReadHeld(TreeDrive drive, DiskLive live, Func<bool> enough)
    {
        DiskScan scan = null;
        Exception failure = null;
        var reader = new Thread(() =>
        {
            try { scan = DiskScan.Read(@"C:\", null, null, CancellationToken.None, drive, live: live); }
            catch (Exception ex) { failure = ex; }
        });
        reader.Start();
        var clock = Stopwatch.StartNew();
        while (!enough() && reader.IsAlive && clock.Elapsed < TimeSpan.FromMinutes(3)) { Thread.Sleep(10); }
        drive.Release();
        reader.Join();
        if (failure != null) { throw new Xunit.Sdk.XunitException(failure.ToString()); }
        return scan;
    }

    // --- The tree while it grows ----------------------------------------------------------------

    [Fact]
    public void Sizes_seen_while_the_scan_runs_only_grow_and_end_at_the_result_of_a_scan_nobody_watched()
    {
        // One folder is held until the watcher has looked often enough, however fast or slow the machine.
        var drive = new TreeDrive(width: 6, depth: 4, files: 5, spin: 3000) { Pause = 2, Hold = p => p == @"C:\d5\d5" };
        var live = new DiskLive();
        var seen = new Dictionary<DiskNode, (long Size, long Files)>();
        var looks = 0;
        var problems = new List<string>();
        var done = 0;
        var watcher = new Thread(() =>
        {
            while (Volatile.Read(ref done) == 0)
            {
                live.TryLook(root =>
                {
                    looks++;
                    // Every list is read whole, while the readers go on: no list is ever seen half filled.
                    foreach (var node in Below(root, 3))
                    {
                        var size = node.Allocated;
                        var files = node.FileCount;
                        if (seen.TryGetValue(node, out var before) && (size < before.Size || files < before.Files))
                        {
                            problems.Add(node.Path + " shrank from " + before.Size + " to " + size);
                        }
                        seen[node] = (size, files);
                        foreach (var folder in node.Folders)
                        {
                            if (folder == null || !ReferenceEquals(folder.Parent, node)) { problems.Add(node.Path + " lists a folder that is not its own"); }
                        }
                        // A folder above one that still counts still counts too.
                        // The parent is read first: a folder finishes before its parent, never after.
                        var parentFinished = node.Parent?.Finished == true;
                        if (parentFinished && !node.Finished) { problems.Add(node.Path + " counts below a finished folder"); }
                    }
                });
                Thread.Sleep(1);
            }
        });
        watcher.Start();
        DiskScan scan;
        try { scan = ReadHeld(drive, live, () => Volatile.Read(ref looks) > 5); }
        finally
        {
            Volatile.Write(ref done, 1);
            watcher.Join();
        }

        Assert.Empty(problems);
        Assert.True(looks > 5, "looks: " + looks);
        Assert.True(seen.Count > 1, "nodes seen: " + seen.Count);
        // Once the scan is done the tree is no longer looked at (its lists are sorted then).
        Assert.False(live.TryLook(_ => { }));

        var alone = DiskScan.Read(@"C:\", null, null, CancellationToken.None, new TreeDrive(6, 4, 5), parallel: false);
        Assert.Equal(alone.Root.Allocated, scan.Root.Allocated);
        Assert.Equal(alone.Root.FileCount, scan.Root.FileCount);
        Assert.Equal(alone.FolderCount, scan.FolderCount);
        Assert.Equal(drive.Folders, scan.FolderCount);
        var mine = scan.AllFolders().ToList();
        var theirs = alone.AllFolders().ToList();
        Assert.Equal(theirs.Select(n => n.Path + "=" + n.Allocated + "/" + n.FileCount), mine.Select(n => n.Path + "=" + n.Allocated + "/" + n.FileCount));
        Assert.All(mine, n => Assert.True(n.Finished && n.Listed, n.Path));
        // The last sizes seen while it ran were never more than the result.
        Assert.All(seen, s => Assert.True(s.Value.Size <= s.Key.Allocated, s.Key.Path));
    }

    [Fact]
    public void A_folder_counts_until_it_and_every_folder_below_it_is_read()
    {
        var drive = new TreeDrive(width: 2, depth: 3, files: 2) { Hold = p => p == @"C:\d0\d1\d1" };
        var live = new DiskLive();
        DiskScan scan = null;
        var reader = new Thread(() => scan = DiskScan.Read(@"C:\", null, null, CancellationToken.None, drive, live: live));
        reader.Start();
        try
        {
            // Everything but the folder held, and the folders above it, is read.
            var clock = Stopwatch.StartNew();
            while (!(live.Root?.Folders.Count == 2 && live.Root.Folders.All(f => f.Listed) && Below(live.Root, 3).Count() == 15 && live.Root.Folders.Single(f => f.Name == "d1").Finished))
            {
                Assert.True(clock.Elapsed < TimeSpan.FromMinutes(1), "the scan did not get that far");
                Thread.Sleep(5);
            }
            var root = live.Root;
            var d0 = root.Folders.Single(f => f.Name == "d0");
            var d1 = root.Folders.Single(f => f.Name == "d1");
            var d01 = d0.Folders.Single(f => f.Name == "d1");
            var held = d01.Folders.Single(f => f.Name == "d1");
            Assert.False(root.Finished);
            Assert.False(d0.Finished);
            Assert.False(d01.Finished);
            Assert.False(held.Finished);
            Assert.False(held.Listed);
            Assert.True(d01.Listed);
            Assert.True(d1.Finished);
            Assert.True(d0.Folders.Single(f => f.Name == "d0").Finished);
            // The sizes so far: everything counted but the folder held.
            Assert.Equal(Below(d1, 3).Sum(n => n.OwnFilesAllocated), d1.Allocated);
            Assert.Equal(0, held.Allocated);
        }
        finally
        {
            drive.Release();
            reader.Join();
        }
        Assert.All(scan.AllFolders(), n => Assert.True(n.Finished, n.Path));
    }

    [Fact]
    public void One_row_that_climbs_is_one_move_and_every_new_order_comes_out_right()
    {
        var pool = Enumerable.Range(0, 260).Select(i => new DiskRow(new DiskNode { Name = "r" + i }, 1, null)).ToList();
        var list = new DiskRowList(pool.Take(200));
        var events = new List<System.Collections.Specialized.NotifyCollectionChangedAction>();
        list.CollectionChanged += (_, e) => events.Add(e.Action);

        // The 151st row grows past all the others: one move, nothing else.
        var climbed = list.ToList();
        climbed.Remove(pool[150]);
        climbed.Insert(0, pool[150]);
        Assert.True(list.Sync(climbed));
        Assert.Equal(climbed, list);
        Assert.Equal(new[] { System.Collections.Specialized.NotifyCollectionChangedAction.Move }, events);

        // And back down to the bottom: one move again.
        events.Clear();
        var fell = list.Skip(1).Concat(new[] { pool[150] }).ToList();
        Assert.True(list.Sync(fell));
        Assert.Equal(fell, list);
        Assert.Equal(new[] { System.Collections.Specialized.NotifyCollectionChangedAction.Move }, events);

        // Any order, with rows that come and go, comes out exactly as asked.
        var random = new Random(7);
        for (var round = 0; round < 400; round++)
        {
            var target = list.ToList();
            for (var k = random.Next(0, 12); k > 0 && target.Count > 0; k--)
            {
                var row = target[random.Next(target.Count)];
                target.Remove(row);
                target.Insert(random.Next(target.Count + 1), row);
            }
            if (random.Next(4) == 0 && target.Count > 0) { target.RemoveAt(random.Next(target.Count)); }
            if (random.Next(3) == 0)
            {
                var unused = pool.Where(r => !target.Contains(r)).ToList();
                if (unused.Count > 0) { target.Insert(random.Next(target.Count + 1), unused[random.Next(unused.Count)]); }
            }
            list.Sync(target);
            Assert.Equal(target, list);
        }
    }

    // --- The tree on screen ---------------------------------------------------------------------

    [Fact]
    public void The_child_rows_take_a_new_order_by_moves_and_a_large_change_in_one_go()
    {
        var rows = Enumerable.Range(0, 40).Select(i => new DiskRow(new DiskNode { Name = "r" + i }, 1, null)).ToList();
        var list = new DiskRowList(rows.Take(5));
        var events = new List<System.Collections.Specialized.NotifyCollectionChangedAction>();
        list.CollectionChanged += (_, e) => events.Add(e.Action);

        // A few rows change places and one is new: moves and an insert, the rows themselves kept.
        var order = new[] { rows[2], rows[0], rows[1], rows[3], rows[5], rows[4] };
        Assert.True(list.Sync(order));
        Assert.Equal(order, list);
        Assert.DoesNotContain(System.Collections.Specialized.NotifyCollectionChangedAction.Reset, events);
        Assert.Contains(System.Collections.Specialized.NotifyCollectionChangedAction.Move, events);

        // The same order again: nothing happens.
        events.Clear();
        Assert.False(list.Sync(order));
        Assert.Empty(events);

        // Many rows at once: one reset instead of dozens of moves.
        var all = rows.AsEnumerable().Reverse().ToList();
        Assert.True(list.Sync(all));
        Assert.Equal(all, list);
        Assert.Equal(new[] { System.Collections.Specialized.NotifyCollectionChangedAction.Reset }, events);
    }

    /// <summary>The view in a window off the screen, with a drive in memory as C:\; null where this PC has no fixed C: drive.</summary>
    private static (DiskAnalyzerView View, Window Window) ViewOn(IDiskSource drive)
    {
        MainWindowPagesTests.NewWindow();
        var view = new DiskAnalyzerView { Source = drive };
        var drives = (ComboBox)view.FindName("Drives");
        if (!drives.Items.Cast<DiskDriveItem>().Any(d => string.Equals(d.Root, @"C:\", StringComparison.OrdinalIgnoreCase))) { return (null, null); }
        drives.SelectedItem = drives.Items.Cast<DiskDriveItem>().First(d => string.Equals(d.Root, @"C:\", StringComparison.OrdinalIgnoreCase));
        var window = new Window
        {
            Content = view, Width = 900, Height = 700, WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -20000, Top = -20000, ShowActivated = false, ShowInTaskbar = false,
        };
        window.Show();
        MainWindowPagesTests.Drain();
        return (view, window);
    }

    private static void ShowView(DiskAnalyzerView view, string tab) =>
        typeof(DiskAnalyzerView).GetMethod("ShowView", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(view, new object[] { Find<Button>(view, tab) });

    private static void Scan(DiskAnalyzerView view) =>
        typeof(DiskAnalyzerView).GetMethod("OnScan", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(view, new object[] { null, null });

    /// <summary>
    /// Runs the window thread's queued work until <paramref name="condition"/> holds, at most three
    /// minutes: other tests share the window thread and can run in between, and the scan's readers
    /// run below normal priority, so on a machine the whole test run keeps busy they get little
    /// time. The bound catches a scan that never ends, not a slow one.
    /// </summary>
    private static void WaitFor(Func<bool> condition)
    {
        var clock = Stopwatch.StartNew();
        while (!condition())
        {
            if (clock.Elapsed > TimeSpan.FromMinutes(3)) { throw new TimeoutException("The condition did not hold within three minutes."); }
            MainWindowPagesTests.Drain();
            Thread.Sleep(10);
        }
    }

    private static T Find<T>(DiskAnalyzerView view, string name) where T : class => (T)view.FindName(name);

    private static DiskRow RootRow(DiskAnalyzerView view) =>
        (DiskRow)typeof(DiskAnalyzerView).GetField("_rootRow", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(view);

    [Fact]
    public void The_folders_appear_while_the_scan_runs_and_keep_what_is_open_and_chosen_into_the_result()
    {
        MainWindowPagesTests.OnSta(() =>
        {
            var drive = new TreeDrive(width: 5, depth: 4, files: 4, spin: 2000) { Hold = p => p == @"C:\d4\d4" };
            var (view, window) = ViewOn(drive);
            if (view == null)
            {
                _output.WriteLine("Not run: this PC has no fixed C: drive in the view's list.");
                return;
            }
            try
            {
                var empty = Find<TextBlock>(view, "Empty");
                var folders = Find<FrameworkElement>(view, "FoldersView");
                var tree = Find<TreeView>(view, "Tree");
                Scan(view);
                Assert.True(view.Scanning);
                // At once: no "choose a drive" text while it scans, but that it is counting, until the tree has its first rows.
                Assert.Equal(DiskAnalyzerView.LiveEmptyText, empty.Text);
                Assert.Equal(Visibility.Visible, empty.Visibility);
                Assert.Equal(Visibility.Collapsed, folders.Visibility);
                WaitFor(() => RootRow(view)?.MadeChildren?.Count(r => !r.IsFiles) == 5);
                Assert.Equal(Visibility.Collapsed, empty.Visibility);
                Assert.Equal(Visibility.Visible, folders.Visibility);
                var root = RootRow(view);
                Assert.True(root.IsLive);
                Assert.True(root.Counting);
                Assert.Same(root, ((IEnumerable<DiskRow>)tree.ItemsSource).Single());
                // Once all but the folder held are counted, the next refresh puts the largest folder first.
                WaitFor(() => Below(root.Node, 4).All(n => n.Listed || n.Path == @"C:\d4\d4"));
                var refreshes = view.LiveRefreshes;
                WaitFor(() => view.LiveRefreshes > refreshes);
                var sizes = root.Children.Where(r => !r.IsFiles).Select(r => r.Node.Allocated).ToList();
                Assert.Equal(sizes.OrderByDescending(s => s), sizes);
                Assert.Equal(DiskSize.Text(root.Node.Allocated), root.SizeText);

                // The user opens and chooses a folder while it scans.
                var held = root.Children.Single(r => r.Node.Name == "d4");
                held.IsExpanded = true;
                held.IsSelected = true;
                MainWindowPagesTests.Drain();
                Assert.Same(held, tree.SelectedItem);
                WaitFor(() => held.MadeChildren?.Count(r => !r.IsFiles) == 5 && held.Counting);
                Assert.Contains(held.Children, r => r.Counting);
                Assert.Contains(held.Children, r => !r.Counting);

                // Another view while it scans shows the scan too, not a text that it waits.
                ShowView(view, "MapTab");
                Assert.Equal(Visibility.Collapsed, empty.Visibility);
                Assert.Equal(Visibility.Visible, Find<FrameworkElement>(view, "MapView").Visibility);
                ShowView(view, "FoldersTab");

                var started = Stopwatch.StartNew();
                var ticksBefore = view.LiveRefreshes;
                drive.Release();
                WaitFor(() => !view.Scanning);

                // The same rows, now the result: still open and chosen, nothing counting.
                Assert.Same(root, RootRow(view));
                Assert.False(root.IsLive);
                Assert.Contains(held, root.Children);
                Assert.True(held.IsExpanded);
                Assert.True(held.IsSelected);
                Assert.Same(held, tree.SelectedItem);
                Assert.DoesNotContain(root.Children, r => r.Counting || r.IsLive);
                Assert.True(view.LiveRefreshes > 0);

                // The result equals that of a scan nobody watched, the largest folder first.
                var alone = DiskScan.Read(@"C:\", null, null, CancellationToken.None, new TreeDrive(5, 4, 4), parallel: false);
                Assert.Equal(alone.Root.Folders.Select(f => f.Name + "=" + f.Allocated), root.Children.Where(r => !r.IsFiles).Select(r => r.Node.Name + "=" + r.Node.Allocated));
                Assert.Equal(alone.Root.Allocated, root.Node.Allocated);
                Assert.Equal(DiskSize.Text(alone.Root.Allocated), root.SizeText);
                Assert.Equal(Visibility.Collapsed, empty.Visibility);
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public void In_a_folder_of_many_folders_the_chosen_and_open_row_keeps_its_place_on_screen_when_one_folder_moves()
    {
        MainWindowPagesTests.OnSta(() =>
        {
            // Sixty folders; one is held until all others are counted, then climbs from the bottom.
            var drive = new TreeDrive(width: 60, depth: 1, files: 3) { Hold = p => p == @"C:\d7" };
            var (view, window) = ViewOn(drive);
            if (view == null)
            {
                _output.WriteLine("Not run: this PC has no fixed C: drive in the view's list.");
                return;
            }
            try
            {
                var tree = Find<TreeView>(view, "Tree");
                Scan(view);
                WaitFor(() => RootRow(view)?.MadeChildren?.Count(r => !r.IsFiles) == 60);
                var root = RootRow(view);
                WaitFor(() => root.Node.Folders.All(n => n.Listed || n.Name == "d7"));
                var refreshes = view.LiveRefreshes;
                WaitFor(() => view.LiveRefreshes > refreshes);
                Assert.Same(root.Children.Single(r => r.Node.Name == "d7"), root.Children.Where(r => !r.IsFiles).Last());

                var chosen = root.Children[0];
                chosen.IsExpanded = true;
                chosen.IsSelected = true;
                MainWindowPagesTests.Drain();
                var rootItem = (TreeViewItem)tree.ItemContainerGenerator.ContainerFromItem(root);
                var item = rootItem.ItemContainerGenerator.ContainerFromItem(chosen);
                Assert.NotNull(item);
                var events = new List<System.Collections.Specialized.NotifyCollectionChangedAction>();
                root.Children.CollectionChanged += (_, e) => events.Add(e.Action);

                drive.Release();
                WaitFor(() => !view.Scanning);

                // d7 moved up in one move; the rest of the list, the open and chosen row and its place on screen stayed.
                Assert.DoesNotContain(System.Collections.Specialized.NotifyCollectionChangedAction.Reset, events);
                Assert.True(events.Count <= 2, string.Join(", ", events));
                Assert.NotSame(root.Children.Single(r => r.Node.Name == "d7"), root.Children.Where(r => !r.IsFiles).Last());
                Assert.True(chosen.IsExpanded);
                Assert.True(chosen.IsSelected);
                Assert.Same(chosen, tree.SelectedItem);
                Assert.Same(item, rootItem.ItemContainerGenerator.ContainerFromItem(chosen));
                var alone = DiskScan.Read(@"C:\", null, null, CancellationToken.None, new TreeDrive(60, 1, 3), parallel: false);
                Assert.Equal(alone.Root.Folders.Select(f => f.Name), root.Children.Where(r => !r.IsFiles).Select(r => r.Node.Name));
            }
            finally
            {
                drive.Release();
                window.Close();
            }
        });
    }

    [Fact]
    public void A_stopped_scan_leaves_no_tree_and_the_choose_text_returns()
    {
        MainWindowPagesTests.OnSta(() =>
        {
            var drive = new TreeDrive(width: 3, depth: 3, files: 2) { Hold = p => p == @"C:\d0" };
            var (view, window) = ViewOn(drive);
            if (view == null)
            {
                _output.WriteLine("Not run: this PC has no fixed C: drive in the view's list.");
                return;
            }
            try
            {
                Scan(view);
                WaitFor(() => RootRow(view)?.MadeChildren?.Count(r => !r.IsFiles) == 3);
                view.StopScan();
                drive.Release();
                WaitFor(() => !view.Scanning);
                Assert.Null(Find<TreeView>(view, "Tree").ItemsSource);
                Assert.Equal(Visibility.Visible, Find<TextBlock>(view, "Empty").Visibility);
                Assert.StartsWith("Choose a drive", Find<TextBlock>(view, "Empty").Text, StringComparison.Ordinal);
                Assert.Null(Find<ListBox>(view, "FilesList").ItemsSource);
                Assert.Null(Find<ListBox>(view, "TypesList").ItemsSource);
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public void The_tree_is_refreshed_on_a_slow_timer_behind_input_and_never_per_file()
    {
        Assert.InRange(DiskAnalyzerView.LiveInterval.TotalMilliseconds, 500, 1000);
        MainWindowPagesTests.OnSta(() =>
        {
            var drive = new TreeDrive(width: 4, depth: 3, files: 2) { Hold = p => p == @"C:\d0\d0" };
            var (view, window) = ViewOn(drive);
            if (view == null)
            {
                _output.WriteLine("Not run: this PC has no fixed C: drive in the view's list.");
                return;
            }
            try
            {
                Scan(view);
                var clock = Stopwatch.StartNew();
                WaitFor(() => view.LiveRefreshes >= 3);
                var timer = (DispatcherTimer)typeof(DiskAnalyzerView).GetField("_liveTimer", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(view);
                // Behind input and layout, at the helper's own priority.
                Assert.Equal(DispatcherPriority.Background, DiskAnalyzerView.LivePriority);
                Assert.Equal(DiskAnalyzerView.LiveInterval, timer.Interval);
                // At most one refresh per interval (and one to spare for the timer's own slack).
                Assert.True(view.LiveRefreshes <= clock.Elapsed.TotalMilliseconds / DiskAnalyzerView.LiveInterval.TotalMilliseconds + 1, view.LiveRefreshes + " refreshes in " + clock.ElapsedMilliseconds + " ms");
            }
            finally
            {
                drive.Release();
                WaitFor(() => !view.Scanning);
                window.Close();
            }
        });
    }

    // --- The window stays responsive ------------------------------------------------------------

    /// <summary>
    /// A processor-bound measurement on every processor: in the heavy category, which a local build
    /// leaves out unless asked (build.ps1 -IncludeHeavy); CI runs it.
    /// </summary>
    [Fact]
    [Trait("Category", "Heavy")]
    public void The_window_thread_stays_responsive_and_the_tree_stays_cheap_during_a_large_scan()
    {
        // Some 22,000 folders and 180,000 files that keep every processor busy, with the tree on screen.
        MainWindowPagesTests.OnSta(() =>
        {
            // First the same drive with nobody watching, for the measurement in the log.
            var process = Process.GetCurrentProcess();
            var gen2Before = GC.CollectionCount(2);
            var cpuBefore = process.TotalProcessorTime;
            var wall = Stopwatch.StartNew();
            var unwatched = DiskScan.Read(@"C:\", null, null, CancellationToken.None, new TreeDrive(width: 12, depth: 4, files: 8, spin: 20000));
            var unwatchedText = "unwatched: " + wall.ElapsedMilliseconds + " ms, processor " + (Process.GetCurrentProcess().TotalProcessorTime - cpuBefore).TotalMilliseconds.ToString("0") + " ms, gen2 collections " + (GC.CollectionCount(2) - gen2Before);
            // One folder is held until the window has refreshed the lists, drawn the map and the probe
            // has enough ticks for a percentile, however fast the machine reads the rest.
            var drive = new TreeDrive(width: 12, depth: 4, files: 8, spin: 20000) { Hold = p => p == @"C:\d11\d11" };
            var (view, window) = ViewOn(drive);
            if (view == null)
            {
                _output.WriteLine("Not run: this PC has no fixed C: drive in the view's list.");
                return;
            }
            var gaps = new List<double>();
            var clock = Stopwatch.StartNew();
            var last = 0.0;
            // A timer at the helper's own priority, as its next movement is timed.
            var probe = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(20) };
            probe.Tick += (_, _) =>
            {
                var now = clock.Elapsed.TotalMilliseconds;
                gaps.Add(now - last);
                last = now;
            };
            var watchedText = "";
            long heapPeak = 0;
            try
            {
                var heapBefore = GC.GetTotalMemory(true);
                gen2Before = GC.CollectionCount(2);
                cpuBefore = Process.GetCurrentProcess().TotalProcessorTime;
                wall.Restart();
                Scan(view);
                // The user opens the largest folders as they come.
                WaitFor(() => RootRow(view)?.MadeChildren?.Count > 0);
                RootRow(view).Children[0].IsExpanded = true;
                last = clock.Elapsed.TotalMilliseconds;
                probe.Start();
                var until = Stopwatch.StartNew();
                // And goes through every view while it runs: the lists and the map are live too.
                var tabs = new[] { "FoldersTab", "FilesTab", "TypesTab", "MapTab" };
                var tab = 0;
                var onTab = Stopwatch.StartNew();
                while (view.Scanning && until.Elapsed < TimeSpan.FromSeconds(60))
                {
                    if (view.LiveListRefreshes > 0 && view.LiveMapDraws > 0 && gaps.Count >= 100) { drive.Release(); }
                    if (onTab.Elapsed > TimeSpan.FromSeconds(0.4))
                    {
                        tab = (tab + 1) % tabs.Length;
                        ShowView(view, tabs[tab]);
                        onTab.Restart();
                    }
                    heapPeak = Math.Max(heapPeak, GC.GetTotalMemory(false) - heapBefore);
                    MainWindowPagesTests.Drain();
                    Thread.Sleep(5);
                }
                probe.Stop();
                Assert.False(view.Scanning, "the scan took more than a minute");
                watchedText = "watched: " + wall.ElapsedMilliseconds + " ms, processor " + (Process.GetCurrentProcess().TotalProcessorTime - cpuBefore).TotalMilliseconds.ToString("0") + " ms, gen2 collections " + (GC.CollectionCount(2) - gen2Before)
                    + ", managed heap grew at most " + (heapPeak / (1024 * 1024)) + " MB, list refreshes " + view.LiveListRefreshes + ", map draws " + view.LiveMapDraws;
                Assert.True(view.LiveListRefreshes > 0 && view.LiveMapDraws > 0, watchedText);
                // The result is that of the scan nobody watched.
                var result = (DiskScan)typeof(DiskAnalyzerView).GetField("_scan", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(view);
                Assert.Equal(unwatched.Largest.Select(f => f.Path + "=" + f.Allocated), result.Largest.Select(f => f.Path + "=" + f.Allocated));
                Assert.Equal(TypesText(unwatched.Types), TypesText(result.Types));
            }
            finally
            {
                drive.Release();
                window.Close();
            }
            gaps.Sort();
            // One stall is allowed (a collection or a hiccup of the build agent): the 95th percentile is
            // taken without the single longest gap, which on a short scan with few ticks would otherwise
            // be the percentile itself. The longest gap has a cap of its own.
            var longest = gaps.Count == 0 ? 0 : gaps.Last();
            var rest = gaps.Take(Math.Max(0, gaps.Count - 1)).ToList();
            var p95 = rest.Count == 0 ? 0 : rest[Math.Min(rest.Count - 1, (int)(rest.Count * 0.95))];
            _output.WriteLine(unwatchedText);
            _output.WriteLine(watchedText);
            var text = gaps.Count + " ticks, p95 without the longest " + p95.ToString("0") + " ms, longest " + longest.ToString("0") + " ms, longest tree refresh " + view.LongestLiveRefresh.TotalMilliseconds.ToString("0") + " ms";
            // The measurement, for a reader of the test log.
            _output.WriteLine(text);
            // Bounds for a small, busy build agent: they catch a window thread that stalls, not a slow one.
            // The numbers on a developer PC (in the log) are far lower.
            Assert.True(p95 < 2000, text);
            Assert.True(longest < 6000, text);
            Assert.True(view.LongestLiveRefresh < TimeSpan.FromSeconds(2), text);
        });
    }

    private static IEnumerable<string> TypesText(IEnumerable<DiskFileType> types) =>
        types.Select(t => t.Extension.ToUpperInvariant() + "=" + t.Count + "/" + t.Allocated).OrderBy(t => t, StringComparer.Ordinal);

    // --- Largest files, File types and Treemap while the scan runs --------------------------------

    [Fact]
    public void The_kept_largest_files_are_those_a_full_sort_keeps()
    {
        var random = new Random(11);
        var files = Enumerable.Range(0, 5000).Select(i => new DiskFile { Path = @"C:\f" + i, Allocated = random.Next(0, 300) }).ToList();
        var top = new DiskTopFiles(100);
        foreach (var file in files) { top.Add(file); }
        Assert.Equal(100, top.Count);
        // Exactly the first 100 of a full sort by size, then path: also of the files of the smallest size kept.
        var sorted = files.OrderByDescending(f => f.Allocated).ThenBy(f => f.Path, StringComparer.OrdinalIgnoreCase).Take(100).Select(f => f.Path).ToList();
        Assert.Equal(sorted, top.Descending().Select(f => f.Path));
        Assert.Equal(top.Descending().Last().Allocated, top.Floor);
        Assert.Equal(top.Descending().AsEnumerable().Reverse(), top.Ascending());
        // In any order of adding, the same list.
        var shuffled = new DiskTopFiles(100);
        foreach (var file in files.OrderBy(_ => random.Next())) { shuffled.Add(file); }
        Assert.Equal(sorted, shuffled.Descending().Select(f => f.Path));
    }

    [Fact]
    public void Largest_files_and_file_types_seen_while_the_scan_runs_only_grow_and_end_at_the_lists_of_a_scan_nobody_watched()
    {
        // A closed folder whose name and files never show; its files are never listed, so never counted.
        // More files than the list keeps, of few sizes: files of the same size decide what is kept.
        var drive = new TreeDrive(width: 5, depth: 3, files: 8, spin: 2000) { Pause = 3, Deny = p => p == @"C:\d2\d3", Hold = p => p == @"C:\d4\d4" };
        var live = new DiskLive();
        var looks = 0;
        var problems = new List<string>();
        var lastTypes = new Dictionary<string, (long Count, long Size)>(StringComparer.OrdinalIgnoreCase);
        List<long> lastSizes = null;
        var done = 0;
        var watcher = new Thread(() =>
        {
            while (Volatile.Read(ref done) == 0)
            {
                var (largest, types) = live.Tallies();
                looks++;
                var sizes = largest.Select(f => f.Allocated).ToList();
                if (!sizes.SequenceEqual(sizes.OrderByDescending(x => x))) { problems.Add("the largest files are out of order"); }
                if (largest.Count > DiskScan.LargestKept) { problems.Add("more than " + DiskScan.LargestKept + " files"); }
                if (largest.Any(f => f.Path.StartsWith(@"C:\d2\d3\", StringComparison.OrdinalIgnoreCase))) { problems.Add("a file of the closed folder"); }
                // The n-th largest file only grows, as more files are counted.
                if (lastSizes != null)
                {
                    for (var i = 0; i < lastSizes.Count; i++)
                    {
                        if (i >= sizes.Count || sizes[i] < lastSizes[i]) { problems.Add("the largest files shrank at " + i); break; }
                    }
                }
                lastSizes = sizes;
                foreach (var type in types)
                {
                    if (lastTypes.TryGetValue(type.Extension, out var before) && (type.Count < before.Count || type.Allocated < before.Size)) { problems.Add(type.Extension + " shrank"); }
                    lastTypes[type.Extension] = (type.Count, type.Allocated);
                }
                Thread.Sleep(3);
            }
        });
        watcher.Start();
        DiskScan scan;
        try { scan = ReadHeld(drive, live, () => Volatile.Read(ref looks) > 5); }
        finally
        {
            Volatile.Write(ref done, 1);
            watcher.Join();
        }
        Assert.Empty(problems);
        Assert.True(looks > 5, "looks: " + looks);
        Assert.True(lastTypes.Count > 1, "types seen: " + lastTypes.Count);
        Assert.True(lastSizes.Count > 0);

        var alone = DiskScan.Read(@"C:\", null, null, CancellationToken.None, new TreeDrive(5, 3, 8) { Deny = p => p == @"C:\d2\d3" }, parallel: false);
        // The same lists as a scan nobody watched: the same largest files in the same order, and every type.
        Assert.True(scan.Largest.Count == DiskScan.LargestKept, "files kept: " + scan.Largest.Count);
        Assert.Equal(alone.Largest.Select(f => f.Path + "=" + f.Allocated), scan.Largest.Select(f => f.Path + "=" + f.Allocated));
        Assert.Equal(TypesText(alone.Types), TypesText(scan.Types));
        Assert.DoesNotContain(scan.Largest, f => f.Path.StartsWith(@"C:\d2\d3\", StringComparison.OrdinalIgnoreCase));
        // What was seen last while it ran was never more than the result.
        foreach (var type in scan.Types)
        {
            if (lastTypes.TryGetValue(type.Extension, out var seen)) { Assert.True(seen.Count <= type.Count && seen.Size <= type.Allocated, type.Extension); }
        }
    }

    [Fact]
    public void Largest_files_file_types_and_the_treemap_fill_in_while_the_scan_runs_and_keep_their_rows_into_the_result()
    {
        MainWindowPagesTests.OnSta(() =>
        {
            var drive = new TreeDrive(width: 5, depth: 4, files: 4, spin: 2000) { Hold = p => p == @"C:\d4\d4", Deny = p => p == @"C:\d1\d0" };
            var (view, window) = ViewOn(drive);
            if (view == null)
            {
                _output.WriteLine("Not run: this PC has no fixed C: drive in the view's list.");
                return;
            }
            try
            {
                var files = Find<ListBox>(view, "FilesList");
                var types = Find<ListBox>(view, "TypesList");
                var map = Find<Canvas>(view, "Map");
                Scan(view);
                WaitFor(() => RootRow(view)?.Node.Folders.Count == 5 && Below(RootRow(view).Node, 4).All(n => n.Listed || n.Path == @"C:\d4\d4" || n.Path == @"C:\d1\d0"));

                // Largest files: the files counted so far, the largest first, while it scans.
                ShowView(view, "FilesTab");
                Assert.True(view.Scanning);
                WaitFor(() => files.Items.Count > 0);
                Assert.Equal(Visibility.Collapsed, Find<TextBlock>(view, "Empty").Visibility);
                Assert.Equal(Visibility.Visible, Find<FrameworkElement>(view, "FilesView").Visibility);
                var fileRows = files.Items.Cast<DiskListRow>().ToList();
                var sizes = fileRows.Select(r => ((DiskFile)r.Key).Allocated).ToList();
                Assert.Equal(sizes.OrderByDescending(x => x), sizes);
                Assert.DoesNotContain(fileRows, r => r.Path.StartsWith(@"C:\d1\d0\", StringComparison.OrdinalIgnoreCase));
                var chosen = fileRows[0];
                files.SelectedItem = chosen;

                // File types: the same, and a row stays the same row while its numbers grow.
                ShowView(view, "TypesTab");
                WaitFor(() => types.Items.Count > 1);
                var txt = types.Items.Cast<DiskListRow>().Single(r => r.Name == ".txt");
                var refreshes = view.LiveRefreshes;
                WaitFor(() => view.LiveRefreshes > refreshes + 1);
                Assert.Contains(txt, types.Items.Cast<DiskListRow>());

                // The treemap: drawn from the tree as it is now, with the used space not counted yet striped,
                // and drawn again no more than every 1.5 seconds.
                ShowView(view, "MapTab");
                WaitFor(() => map.Children.Count > 0);
                var draws = view.LiveMapDraws;
                var clock = Stopwatch.StartNew();
                // At the top, the drive's used space beyond what is counted so far (this PC's C: holds far more than
                // the drive in memory, whose folders are then too small to draw).
                Assert.Contains(map.Children.OfType<Button>(), b => ((DiskTile)b.Tag).Kind == DiskTileKind.Rest && ((DiskTile)b.Tag).Name == DiskMap.NotCountedYet);
                // In a folder that still counts: its folders and files as they are now.
                var mapFolder = typeof(DiskAnalyzerView).GetField("_mapFolder", BindingFlags.Instance | BindingFlags.NonPublic);
                mapFolder.SetValue(view, RootRow(view).Node.Folders.Single(f => f.Name == "d4"));
                typeof(DiskAnalyzerView).GetMethod("DrawMap", BindingFlags.Instance | BindingFlags.NonPublic, null, Type.EmptyTypes, null).Invoke(view, null);
                Assert.Contains(map.Children.OfType<Button>(), b => ((DiskTile)b.Tag).Kind == DiskTileKind.Folder);
                // The folder held has nothing counted yet: no tile; the folder shown says its size is so far.
                Assert.DoesNotContain(map.Children.OfType<Button>(), b => ((DiskTile)b.Tag).Node.Path == @"C:\d4\d4");
                Assert.EndsWith(" so far", Find<TextBlock>(view, "MapSize").Text, StringComparison.Ordinal);
                Assert.DoesNotContain(map.Children.OfType<Button>(), b => ((DiskTile)b.Tag).Kind == DiskTileKind.Rest);
                draws = view.LiveMapDraws;
                clock.Restart();
                WaitFor(() => view.LiveMapDraws > draws);
                var drawn = view.LiveMapDraws - draws;
                Assert.True(drawn <= clock.Elapsed.TotalMilliseconds / DiskAnalyzerView.LiveMapInterval.TotalMilliseconds + 1, drawn + " draws in " + clock.ElapsedMilliseconds + " ms");

                // With the pointer on the map a due drawing waits, and the size line says so; it is made when the pointer leaves.
                var mapSize = Find<TextBlock>(view, "MapSize");
                typeof(DiskAnalyzerView).GetMethod("MapWaits", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(view, null);
                Assert.EndsWith(DiskAnalyzerView.MapWaitsText, mapSize.Text, StringComparison.Ordinal);
                draws = view.LiveMapDraws;
                map.RaiseEvent(new System.Windows.Input.MouseEventArgs(System.Windows.Input.Mouse.PrimaryDevice, 0) { RoutedEvent = System.Windows.Input.Mouse.MouseLeaveEvent });
                Assert.Equal(draws + 1, view.LiveMapDraws);
                Assert.DoesNotContain(DiskAnalyzerView.MapWaitsText, mapSize.Text, StringComparison.Ordinal);
                ShowView(view, "FilesTab");

                drive.Release();
                WaitFor(() => !view.Scanning);

                // The result: the scan's own lists, in its order, with the rows shown while it ran kept.
                var scan = (DiskScan)typeof(DiskAnalyzerView).GetField("_scan", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(view);
                Assert.Equal(scan.Largest.Select(f => f.Path), files.Items.Cast<DiskListRow>().Select(r => r.Path));
                Assert.Contains(chosen, files.Items.Cast<DiskListRow>());
                Assert.Same(chosen, files.SelectedItem);
                Assert.Equal(scan.Types.Take(DiskAnalyzerView.TypesShown).Select(t => t.Count.ToString("N0", System.Globalization.CultureInfo.InvariantCulture) + "/" + DiskSize.Text(t.Allocated)),
                    types.Items.Cast<DiskListRow>().Where(r => !Equals(r.Key, DiskListRow.RestKey)).Select(r => r.CountText + "/" + r.SizeText));
                // A finished scan's last row holds the rest of the used space, so the shares add up to all of it.
                Assert.Equal(DiskListRow.RestKey, types.Items.Cast<DiskListRow>().Last().Key);
                Assert.Contains(txt, types.Items.Cast<DiskListRow>());
                // And those equal the lists of a scan nobody watched.
                var alone = DiskScan.Read(@"C:\", null, null, CancellationToken.None, new TreeDrive(5, 4, 4) { Deny = p => p == @"C:\d1\d0" }, parallel: false);
                Assert.Equal(alone.Largest.Select(f => f.Path + "=" + f.Allocated), scan.Largest.Select(f => f.Path + "=" + f.Allocated));
                Assert.Equal(TypesText(alone.Types), TypesText(scan.Types));
            }
            finally
            {
                drive.Release();
                window.Close();
            }
        });
    }

    // --- Readable in every theme --------------------------------------------------------------------

    [Theory]
    [InlineData("Light")]
    [InlineData("Dark")]
    [InlineData("HighContrast")]
    public void Every_text_of_the_running_scan_is_readable_in_the_theme_also_on_the_selected_row_when_the_focus_is_elsewhere(string theme)
    {
        MainWindowPagesTests.OnSta(() =>
        {
            MainWindowPagesTests.NewWindow();
            var dictionaries = Application.Current.Resources.MergedDictionaries;
            var before = dictionaries[0];
            var colours = new ResourceDictionary { Source = new Uri("pack://application:,,,/EndpointToolbelt;component/Ui/Themes/" + theme + ".xaml", UriKind.Absolute) };
            dictionaries[0] = colours;
            var drive = new TreeDrive(width: 4, depth: 3, files: 3, spin: 1000) { Hold = p => p == @"C:\d3\d3", Deny = p => p == @"C:\d2" };
            DiskAnalyzerView view = null;
            Window window = null;
            try
            {
                // The texts' colours against every background a row can have (the card, the pointer over it, the selection).
                foreach (var text in new[] { "TextPrimary", "TextMuted", "ToneWarning" })
                {
                    foreach (var back in new[] { "SurfaceBackground", "ListBackground", "DiskSelection" })
                    {
                        var ratio = DiskMapPalette.Contrast(((SolidColorBrush)colours[text]).Color, ((SolidColorBrush)colours[back]).Color);
                        Assert.True(ratio >= 4.5, theme + ": " + text + " on " + back + " " + ratio.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) + ":1");
                    }
                }
                // The folder icon's edge stands out as a shape does (3:1) on the card and the selection.
                foreach (var back in new[] { "SurfaceBackground", "ListBackground", "DiskSelection" })
                {
                    Assert.True(DiskMapPalette.Contrast(((SolidColorBrush)colours["DiskFolderStroke"]).Color, ((SolidColorBrush)colours[back]).Color) >= 3, theme + ": folder edge on " + back);
                }

                (view, window) = ViewOn(drive);
                if (view == null)
                {
                    _output.WriteLine("Not run: this PC has no fixed C: drive in the view's list.");
                    return;
                }
                Scan(view);
                WaitFor(() => RootRow(view)?.MadeChildren?.Count(r => !r.IsFiles) == 4 && Below(RootRow(view).Node, 3).All(n => n.Listed || n.Path == @"C:\d3\d3" || n.Path == @"C:\d2"));
                var refreshes = view.LiveRefreshes;
                WaitFor(() => view.LiveRefreshes > refreshes);
                var root = RootRow(view);
                Assert.True(view.Scanning);
                root.Children.First(r => r.Node.Name == "d3").IsExpanded = true;

                // The top row chosen while the keyboard is elsewhere (as when the user has clicked Stop's neighbour).
                root.IsSelected = true;
                Find<Button>(view, "StopButton").Focus();
                MainWindowPagesTests.Drain();
                var checkedTexts = CheckTexts(view, Find<TreeView>(view, "Tree"), theme + ", Folders, top row chosen");
                Assert.Contains("C:\\", checkedTexts);
                Assert.Contains("counting…", checkedTexts);
                Assert.Contains("no access, size unknown", checkedTexts);
                // The folder icons are drawn (no empty space before the names).
                var icons = Descendants<System.Windows.Shapes.Path>(Find<TreeView>(view, "Tree")).Where(i => i.IsVisible).ToList();
                Assert.NotEmpty(icons);
                Assert.All(icons, i => Assert.False(i.Data == null || i.Data.Bounds.IsEmpty || i.Data.Bounds.Width < 4, "an icon without a shape"));

                // A closed folder chosen: its note on the selection.
                root.Children.Single(r => r.Node.Name == "d2").IsSelected = true;
                MainWindowPagesTests.Drain();
                CheckTexts(view, Find<TreeView>(view, "Tree"), theme + ", Folders, closed folder chosen");

                ShowView(view, "FilesTab");
                var files = Find<ListBox>(view, "FilesList");
                WaitFor(() => files.Items.Count > 3);
                files.SelectedIndex = 1;
                Find<Button>(view, "StopButton").Focus();
                MainWindowPagesTests.Drain();
                CheckTexts(view, files, theme + ", Largest files");

                ShowView(view, "TypesTab");
                var types = Find<ListBox>(view, "TypesList");
                WaitFor(() => types.Items.Count > 1);
                types.SelectedIndex = 0;
                MainWindowPagesTests.Drain();
                CheckTexts(view, types, theme + ", File types");

                ShowView(view, "MapTab");
                var map = Find<Canvas>(view, "Map");
                WaitFor(() => map.Children.OfType<Button>().Any(b => b.Content is TextBlock));
                MainWindowPagesTests.Drain();
                CheckTexts(view, map, theme + ", Treemap");
            }
            finally
            {
                drive.Release();
                if (view != null) { WaitFor(() => !view.Scanning); }
                window?.Close();
                dictionaries[0] = before;
            }
        });
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject node) where T : DependencyObject
    {
        for (var i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(node); i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(node, i);
            if (child is T found) { yield return found; }
            foreach (var deeper in Descendants<T>(child)) { yield return deeper; }
        }
    }

    /// <summary>
    /// Renders the view and checks every text shown in <paramref name="part"/> against what is drawn
    /// behind it (the colour that fills most of the text's box; both colours of a striped tile):
    /// 4.5:1 or more. Returns the texts checked.
    /// </summary>
    private static List<string> CheckTexts(DiskAnalyzerView view, FrameworkElement part, string where)
    {
        view.UpdateLayout();
        var width = (int)Math.Ceiling(view.ActualWidth);
        var height = (int)Math.Ceiling(view.ActualHeight);
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
        bitmap.Render(view);
        var pixels = new int[width * height];
        bitmap.CopyPixels(pixels, width * 4, 0);
        // Texts are checked only where the part shows them (a row scrolled away is not drawn).
        var shownArea = part.TransformToAncestor(view).TransformBounds(new Rect(part.RenderSize));
        var checkedTexts = new List<string>();
        var problems = new List<string>();
        foreach (var text in Descendants<TextBlock>(part))
        {
            if (!text.IsVisible || string.IsNullOrEmpty(text.Text) || text.ActualWidth < 1 || text.ActualHeight < 1) { continue; }
            var box = text.TransformToAncestor(view).TransformBounds(new Rect(text.RenderSize));
            if (!shownArea.Contains(box)) { continue; }
            var counts = new Dictionary<int, int>();
            for (var y = (int)Math.Ceiling(box.Top); y < (int)Math.Floor(box.Bottom) && y < height; y++)
            {
                for (var x = (int)Math.Ceiling(box.Left); x < (int)Math.Floor(box.Right) && x < width; x++)
                {
                    var pixel = pixels[y * width + x];
                    if ((uint)pixel >> 24 != 0xFF) { continue; }
                    counts[pixel] = counts.TryGetValue(pixel, out var n) ? n + 1 : 1;
                }
            }
            if (counts.Count == 0) { continue; }
            var ranked = counts.OrderByDescending(c => c.Value).ToList();
            var backs = ranked.Take(2).Where(c => c.Value * 4 >= ranked[0].Value).Select(c => Color.FromRgb((byte)(c.Key >> 16), (byte)(c.Key >> 8), (byte)c.Key)).ToList();
            var brush = text.Foreground as SolidColorBrush;
            Assert.True(brush != null, where + ": " + text.Text + " has no plain colour");
            var opacity = brush.Opacity;
            for (DependencyObject up = text; up != null && !ReferenceEquals(up, view); up = System.Windows.Media.VisualTreeHelper.GetParent(up))
            {
                if (up is UIElement element) { opacity *= element.Opacity; }
            }
            foreach (var back in backs)
            {
                var fore = DiskMapPalette.Mix(back, brush.Color, opacity);
                var ratio = DiskMapPalette.Contrast(fore, back);
                if (ratio < 4.5) { problems.Add("\"" + text.Text + "\" " + fore + " on " + back + ": " + ratio.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) + ":1"); }
            }
            checkedTexts.Add(text.Text);
        }
        Assert.True(checkedTexts.Count > 0, where + ": no text was shown");
        Assert.True(problems.Count == 0, where + ": " + string.Join("; ", problems));
        return checkedTexts;
    }
}

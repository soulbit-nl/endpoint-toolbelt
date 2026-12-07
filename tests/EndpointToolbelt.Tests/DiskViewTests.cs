using EndpointToolbelt.App.Core;
using EndpointToolbelt.App.Ui;
using EndpointToolbelt.Platform;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using Xunit;

namespace EndpointToolbelt.Tests;

/// <summary>
/// Analyze disk space on screen and under the hood: short folder paths, the treemap's colours and
/// scale, the light scan that can be switched while a scan runs, and what a large scan keeps in memory.
/// </summary>
public class DiskViewTests
{
    /// <summary>A drive in memory that counts how many folders are listed and open at the same time.</summary>
    private sealed class CountingDrive : IDiskSource
    {
        public readonly Dictionary<string, List<DiskWalkEntry>> Folders = new(StringComparer.OrdinalIgnoreCase);
        public Action<int> OnList;
        public int MostListing;
        public int MostOpen;
        private int _listing;
        private int _open;
        private int _listed;

        private sealed class Handle : IDisposable
        {
            public string Path;
            public CountingDrive Drive;
            private int _closed;

            public void Dispose()
            {
                if (Interlocked.Exchange(ref _closed, 1) == 0) { Interlocked.Decrement(ref Drive._open); }
            }
        }

        public CountingDrive Folder(string path, params DiskWalkEntry[] entries)
        {
            Folders[path] = entries.ToList();
            return this;
        }

        public IDisposable OpenRoot(string root, out DiskWalkRefusal refusal)
        {
            refusal = DiskWalkRefusal.None;
            return Open(root);
        }

        public IDisposable OpenChild(IDisposable parent, string name, out DiskWalkRefusal refusal)
        {
            var path = DiskScan.Join(((Handle)parent).Path, name);
            refusal = Folders.ContainsKey(path) ? DiskWalkRefusal.None : DiskWalkRefusal.NotFound;
            return refusal == DiskWalkRefusal.None ? Open(path) : null;
        }

        private Handle Open(string path)
        {
            Most(ref MostOpen, Interlocked.Increment(ref _open));
            return new Handle { Path = path, Drive = this };
        }

        public List<DiskWalkEntry> List(IDisposable folder, out DiskWalkRefusal refusal)
        {
            refusal = DiskWalkRefusal.None;
            OnList?.Invoke(Interlocked.Increment(ref _listed));
            Most(ref MostListing, Interlocked.Increment(ref _listing));
            try
            {
                Thread.SpinWait(20000);
                return Folders.TryGetValue(((Handle)folder).Path, out var entries) ? entries.ToList() : new List<DiskWalkEntry>();
            }
            finally { Interlocked.Decrement(ref _listing); }
        }

        private static void Most(ref int most, int now)
        {
            int seen;
            while (now > (seen = Volatile.Read(ref most)) && Interlocked.CompareExchange(ref most, now, seen) != seen) { }
        }
    }

    private static DiskWalkEntry Dir(string name) => new() { Name = name, IsFolder = true };

    private static DiskWalkEntry File(string name, long allocated, long id) => new() { Name = name, Allocated = allocated, Length = allocated, FileId = id };

    /// <summary>C:\ with <paramref name="width"/> folders of a few levels each, every folder with two files.</summary>
    private static CountingDrive Wide(int width, int depth = 3)
    {
        var drive = new CountingDrive();
        var top = new List<DiskWalkEntry>();
        var id = 1L;
        for (var i = 0; i < width; i++)
        {
            top.Add(Dir("f" + i));
            var path = @"C:\f" + i;
            for (var d = 0; d < depth; d++)
            {
                drive.Folder(path, File("a.bin", 10 + i, id++), File("b.bin", 3, id++), Dir("d"));
                path += @"\d";
            }
            drive.Folder(path, File("last.bin", 1, id++));
        }
        drive.Folder(@"C:\", top.ToArray());
        return drive;
    }

    // --- Short paths --------------------------------------------------------------------------------

    [Theory]
    [InlineData(@"C:\Users\Alice\Documents", 40, @"C:\Users\Alice\Documents")]
    [InlineData(@"C:\Users\Alice\AppData\Local\Contoso\Cache\Blobs", 30, @"C:\…\Cache\Blobs")]
    [InlineData(@"C:\Users\Alice\AppData\Local\Contoso\Cache\Blobs", 14, @"C:\…\Blobs")]
    [InlineData(@"C:\Program Files\Contoso Service Desk Tools\A very long folder name indeed", 20, @"C:\…\A very long fo…")]
    [InlineData(@"C:\", 40, @"C:\")]
    public void A_long_folder_path_is_shortened_in_the_middle_keeping_the_drive_and_the_last_folders(string path, int max, string expected)
    {
        var text = DiskText.ShortFolder(path, max);
        Assert.Equal(expected, text);
        Assert.True(text.Length <= max);
    }

    [Fact]
    public void A_largest_file_row_shows_the_short_folder_and_says_the_whole_path_to_screen_readers()
    {
        var row = new DiskListRow { Name = "movie.mp4", Path = @"C:\Users\Alice\Videos\Holiday\2026\Summer\movie.mp4", Folder = @"C:\Users\Alice\Videos\Holiday\2026\Summer", SizeText = "2.0 GB" };
        Assert.Equal(@"C:\…\2026\Summer", row.FolderShort);
        Assert.Contains(row.Folder, row.AccessibleName);
        Assert.StartsWith("movie.mp4, 2.0 GB", row.AccessibleName);
    }

    // --- Treemap ------------------------------------------------------------------------------------

    [Fact]
    public void A_subtree_keeps_the_colour_of_its_top_folder_when_the_map_goes_into_it()
    {
        var drive = new CountingDrive()
            .Folder(@"C:\", Dir("Big"), Dir("Small"))
            .Folder(@"C:\Big", File("a", 900, 1), Dir("Inner"))
            .Folder(@"C:\Big\Inner", File("b", 500, 2), Dir("Deeper"))
            .Folder(@"C:\Big\Inner\Deeper", File("c", 100, 3))
            .Folder(@"C:\Small", File("d", 50, 4));
        var scan = DiskScan.Read(@"C:\", null, null, CancellationToken.None, drive);
        var big = scan.Root.Folders.Single(f => f.Name == "Big");
        var small = scan.Root.Folders.Single(f => f.Name == "Small");
        var inner = big.Folders.Single();
        var deeper = inner.Folders.Single();

        var hues = new DiskMapHues();
        hues.Assign(scan.Root.Folders);
        Assert.Equal(0, hues.Of(big));
        Assert.Equal(1, hues.Of(small));
        Assert.Same(big, DiskMap.TopOf(deeper, scan.Root));
        Assert.Same(big, DiskMap.TopOf(big, scan.Root));
        Assert.Null(DiskMap.TopOf(scan.Root, scan.Root));
        Assert.Equal(hues.Of(big), hues.Of(DiskMap.TopOf(deeper, scan.Root)));
        Assert.Equal(new[] { 0, 1, 2 }, new[] { big, inner, deeper }.Select(n => DiskMap.Depth(n, scan.Root)).ToArray());

        // Sizes that change later (a measured folder grows) do not move a colour that was given.
        hues.Assign(new[] { small, big });
        Assert.Equal(0, hues.Of(big));
    }

    [Theory]
    [InlineData("Dark")]
    [InlineData("Light")]
    public void Each_top_folder_has_a_colour_of_its_own_and_the_text_on_every_tile_stays_readable(string name)
    {
        MainWindowPagesTests.OnSta(() =>
        {
            MainWindowPagesTests.NewWindow();
            var theme = new ResourceDictionary { Source = new Uri("pack://application:,,,/EndpointToolbelt;component/Ui/Themes/" + name + ".xaml", UriKind.Absolute) };
            var palette = DiskMapPalette.From(key => theme.Contains(key) ? theme[key] : null, highContrast: false);
            var colours = DiskMapPalette.Keys.Select(k => ((SolidColorBrush)theme[k]).Color).ToList();
            Assert.Equal(DiskMapPalette.Hues, colours.Distinct().Count());
            var fills = Enumerable.Range(0, DiskMapPalette.Hues).Select(h => palette.Fill(h, 0, 0)).ToList();
            Assert.Equal(DiskMapPalette.Hues, fills.Distinct().Count());
            for (var hue = 0; hue < DiskMapPalette.Hues; hue++)
            {
                for (var depth = 0; depth < 6; depth++)
                {
                    for (var sibling = 0; sibling < 3; sibling++)
                    {
                        var ratio = DiskMapPalette.Contrast(palette.Fill(hue, depth, sibling), palette.Text);
                        Assert.True(ratio >= 4.5, name + " hue " + hue + " depth " + depth + ": " + ratio.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) + ":1");
                    }
                }
                // Deeper folders are lighter: closer to the card than their top folder.
                Assert.True(Distance(palette.Fill(hue, 2, 0), palette.Surface) < Distance(palette.Fill(hue, 0, 0), palette.Surface));
            }
            Assert.True(DiskMapPalette.Contrast(palette.Neutral, palette.Text) >= 4.5);
            // Files are grey, apart from every folder colour.
            Assert.DoesNotContain(palette.Neutral, fills);
            Assert.IsType<LinearGradientBrush>(palette.Hatched());
        });
    }

    [Fact]
    public void High_contrast_draws_the_treemap_with_borders_only()
    {
        MainWindowPagesTests.OnSta(() =>
        {
            MainWindowPagesTests.NewWindow();
            var theme = new ResourceDictionary { Source = new Uri("pack://application:,,,/EndpointToolbelt;component/Ui/Themes/HighContrast.xaml", UriKind.Absolute) };
            var palette = DiskMapPalette.From(key => theme.Contains(key) ? theme[key] : null, highContrast: true);
            Assert.True(palette.Plain);
            Assert.Equal(SystemColors.WindowColor, palette.Fill(3, 1, 1));
            Assert.Equal(SystemColors.WindowColor, palette.Neutral);
            Assert.All(DiskMapPalette.Keys, k => Assert.Equal(SystemColors.WindowTextColor, ((SolidColorBrush)theme[k]).Color));
        });
    }

    private static double Distance(Color a, Color b) => Math.Abs(a.R - b.R) + Math.Abs(a.G - b.G) + Math.Abs(a.B - b.B);

    [Fact]
    public void The_map_of_a_drive_keeps_room_for_the_space_not_measured_yet_so_one_folder_does_not_fill_it()
    {
        var drive = new CountingDrive()
            .Folder(@"C:\", Dir("Open"), File("pagefile.sys", 1000, 1))
            .Folder(@"C:\Open", File("a", 3000, 2));
        var scan = DiskScan.Read(@"C:\", null, null, CancellationToken.None, drive);
        scan.DriveTotal = 20000;
        scan.DriveFree = 12000;
        Assert.Equal(4000, scan.NotReached);

        var tiles = DiskMap.Tiles(scan, scan.Root, measuring: true);
        Assert.Equal(new[] { DiskTileKind.Rest, DiskTileKind.Folder, DiskTileKind.Files }, tiles.Select(t => t.Kind).ToArray());
        Assert.Equal(4000, tiles[0].Bytes);
        Assert.StartsWith("Not measured yet", tiles[0].Name);
        Assert.StartsWith("Used by Windows", DiskMap.Tiles(scan, scan.Root, measuring: false)[0].Name);

        // Laid out against the drive's used space: the open folder takes 3/8 of the area, not all of it.
        var rects = Treemap.Layout(tiles.Select(t => (double)t.Bytes).ToList(), new Rect(0, 0, 400, 200), DiskMap.Whole(scan.Root, tiles));
        Assert.Equal(3000.0 / 8000 * 80000, rects[1].Width * rects[1].Height, 3);

        // Inside a folder there is no such tile.
        Assert.DoesNotContain(DiskMap.Tiles(scan, scan.Root.Folders[0], measuring: true), t => t.Kind == DiskTileKind.Rest);
    }

    [Fact]
    public void The_treemap_leaves_room_when_the_whole_is_more_than_its_tiles()
    {
        var rects = Treemap.Layout(new List<double> { 2, 1, 1 }, new Rect(0, 0, 100, 100), whole: 8);
        Assert.Equal(5000, rects.Sum(r => r.Width * r.Height), 3);
        Assert.Equal(2500, rects[0].Width * rects[0].Height, 3);
    }

    // --- Pop-out window -----------------------------------------------------------------------------

    [Fact]
    public void A_tooltip_open_on_the_view_is_closed_before_the_view_leaves_its_window()
    {
        MainWindowPagesTests.OnSta(() =>
        {
            MainWindowPagesTests.NewWindow();
            var view = new DiskAnalyzerView();
            // The window of its own, shown off the screen and not activated.
            var window = new DiskWindow(view)
            {
                WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = -20000, ShowActivated = false, ShowInTaskbar = false,
            };
            var mine = new System.Windows.Controls.ToolTip { Content = "On the view" };
            var elsewhere = new System.Windows.Controls.ToolTip { Content = "Elsewhere" };
            var other = new Window { Left = -20000, Top = -20000, Width = 100, Height = 100, ShowActivated = false, ShowInTaskbar = false, Content = new System.Windows.Controls.Button() };
            try
            {
                window.Show();
                other.Show();
                MainWindowPagesTests.Drain();
                mine.PlacementTarget = (UIElement)view.FindName("ScanButton");
                elsewhere.PlacementTarget = (UIElement)other.Content;
                mine.IsOpen = true;
                elsewhere.IsOpen = true;
                MainWindowPagesTests.Drain();
                Assert.True(mine.IsOpen);
                window.Close();
                Assert.False(mine.IsOpen);
                Assert.Null(view.Parent);
                // A tooltip of another part of the app stays.
                Assert.True(elsewhere.IsOpen);
            }
            finally
            {
                mine.IsOpen = false;
                elsewhere.IsOpen = false;
                other.Close();
                if (window.IsLoaded) { window.Close(); }
            }
        });
    }

    // --- Light scan ---------------------------------------------------------------------------------

    [Fact]
    public void A_light_scan_reads_with_two_readers_and_adds_up_the_same()
    {
        if (DiskScan.Readers <= DiskScanPace.LightReaders) { return; }
        var normal = Wide(60);
        var light = Wide(60);
        var full = DiskScan.Read(@"C:\", null, null, CancellationToken.None, normal);
        var easy = DiskScan.Read(@"C:\", null, null, CancellationToken.None, light, pace: new DiskScanPace { Mode = DiskScanMode.Light });
        Assert.True(light.MostListing <= DiskScanPace.LightReaders, "a light scan listed " + light.MostListing + " folders at once");
        Assert.Equal(full.Root.Allocated, easy.Root.Allocated);
        Assert.Equal(full.Files, easy.Files);
        Assert.Equal(full.FolderCount, easy.FolderCount);
    }

    [Fact]
    public void The_mode_can_change_while_the_scan_runs_and_the_scan_still_reads_everything()
    {
        var pace = new DiskScanPace();
        var drive = Wide(80);
        // Light after the 20th folder, normal again after the 120th, light once more after the 200th.
        drive.OnList = n =>
        {
            if (n == 20 || n == 200) { pace.Mode = DiskScanMode.Light; }
            if (n == 120) { pace.Mode = DiskScanMode.Normal; }
        };
        var scan = DiskScan.Read(@"C:\", null, null, CancellationToken.None, drive, pace: pace);
        var reference = DiskScan.Read(@"C:\", null, null, CancellationToken.None, Wide(80), parallel: false);
        Assert.Equal(reference.Root.Allocated, scan.Root.Allocated);
        Assert.Equal(reference.FolderCount, scan.FolderCount);
        Assert.Equal(1 + 80 * 4, scan.FolderCount);
        Assert.True(pace.Light);
    }

    [Fact]
    public void A_very_wide_folder_does_not_keep_thousands_of_folders_open()
    {
        var drive = Wide(DiskScan.MaxOpen * 3, depth: 1);
        var scan = DiskScan.Read(@"C:\", null, null, CancellationToken.None, drive);
        Assert.Equal(1 + DiskScan.MaxOpen * 3 * 2, scan.FolderCount);
        // The waiting folders, plus a short run of folders each reader reads on its own.
        Assert.True(drive.MostOpen <= DiskScan.MaxOpen + DiskScan.Readers * 4, "open at once: " + drive.MostOpen);
    }

    // --- Memory -------------------------------------------------------------------------------------

    [Fact]
    public void A_folder_keeps_no_path_and_no_list_of_its_own_the_path_comes_from_its_parents()
    {
        var drive = new CountingDrive()
            .Folder(@"C:\", Dir("Users"))
            .Folder(@"C:\Users", Dir("Alice"))
            .Folder(@"C:\Users\Alice", File("a", 10, 1));
        var scan = DiskScan.Read(@"C:\", null, null, CancellationToken.None, drive);
        var alice = scan.Root.Folders[0].Folders[0];
        Assert.Equal(@"C:\Users\Alice", alice.Path);
        Assert.Equal(@"C:\", scan.Root.Path);
        var strings = typeof(DiskNode).GetFields(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public)
            .Where(f => f.FieldType == typeof(string)).ToList();
        Assert.Single(strings);
        // A folder without folders shares one empty list.
        Assert.Empty(alice.Folders);
        Assert.Same(alice.Folders, new DiskNode().Folders);
    }

    [Fact]
    public void The_file_id_set_counts_each_id_once_and_stays_compact()
    {
        var set = new FileIdSet();
        const int count = 200_000;
        for (long id = 1; id <= count; id++) { Assert.True(set.Add(id * 7919)); }
        for (long id = 1; id <= count; id += 1000) { Assert.False(set.Add(id * 7919)); }
        Assert.True(set.Add(0));
        Assert.True(set.Add(0));
        Assert.Equal(count, set.Count);
        // At most about two slots of 8 bytes per ID, where a concurrent dictionary takes some 50 bytes.
        Assert.True(set.Slots <= count * 3, "slots: " + set.Slots);
        set.Clear();
        Assert.Equal(0, set.Count);
    }

    [Fact]
    public void Only_files_large_enough_for_the_list_get_a_path()
    {
        var entries = new List<DiskWalkEntry>();
        for (var i = 1; i <= DiskScan.LargestKept + 500; i++) { entries.Add(File("f" + i, i, i)); }
        var drive = new CountingDrive().Folder(@"C:\", entries.ToArray());
        var scan = DiskScan.Read(@"C:\", null, null, CancellationToken.None, drive, parallel: false);
        Assert.Equal(DiskScan.LargestKept, scan.Largest.Count);
        Assert.Equal(DiskScan.LargestKept + 500, scan.Largest[0].Allocated);
        Assert.Equal(@"C:\f" + (DiskScan.LargestKept + 500), scan.Largest[0].Path);
        Assert.Equal(DiskScan.LargestKept + 500, scan.Types.Single().Count);
    }
}

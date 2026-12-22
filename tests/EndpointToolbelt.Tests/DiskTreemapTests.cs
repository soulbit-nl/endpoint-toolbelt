using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using EndpointToolbelt.App.Core;
using EndpointToolbelt.App.Ui;
using EndpointToolbelt.Platform;
using Xunit;

namespace EndpointToolbelt.Tests;

/// <summary>
/// The treemap of Analyze disk space: the largest files as tiles of their own, the rest of a
/// folder's files as one tile, Largest files and File types marking tiles on the map, and the
/// folders shown taking the theme's colours in size order at every level.
/// </summary>
public class DiskTreemapTests
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

    /// <summary>A drive in memory: each folder's entries by path.</summary>
    private sealed class Drive : IDiskSource
    {
        public readonly Dictionary<string, List<DiskWalkEntry>> Folders = new(StringComparer.OrdinalIgnoreCase);
        private long _id;

        private sealed class Handle : IDisposable
        {
            public string Path;
            public void Dispose() { }
        }

        public Drive Folder(string path, params DiskWalkEntry[] entries)
        {
            Folders[path] = entries.ToList();
            return this;
        }

        public DiskWalkEntry File(string name, long allocated) => new() { Name = name, Allocated = allocated, Length = allocated, FileId = ++_id };

        public IDisposable OpenRoot(string root, out DiskWalkRefusal refusal)
        {
            refusal = DiskWalkRefusal.None;
            return new Handle { Path = root };
        }

        public IDisposable OpenChild(IDisposable parent, string name, out DiskWalkRefusal refusal)
        {
            var path = DiskScan.Join(((Handle)parent).Path, name);
            refusal = Folders.ContainsKey(path) ? DiskWalkRefusal.None : DiskWalkRefusal.NotFound;
            return refusal == DiskWalkRefusal.None ? new Handle { Path = path } : null;
        }

        public List<DiskWalkEntry> List(IDisposable folder, out DiskWalkRefusal refusal)
        {
            refusal = DiskWalkRefusal.None;
            return Folders.TryGetValue(((Handle)folder).Path, out var entries) ? entries.ToList() : new List<DiskWalkEntry>();
        }
    }

    private static DiskWalkEntry Dir(string name) => new() { Name = name, IsFolder = true };

    /// <summary>
    /// C:\ with a page file and three folders: Big (two large files and three folders), Many (more
    /// files than the scan keeps, so only some of them are among the largest) and Small.
    /// </summary>
    private static DiskScan Scan()
    {
        var drive = new Drive();
        var many = Enumerable.Range(0, DiskScan.LargestKept + 100).Select(i => drive.File("part" + i + ".bin", 1000 + i)).ToArray();
        drive.Folder(@"C:\", Dir("Big"), Dir("Many"), Dir("Small"), drive.File("pagefile.sys", 9_000_000))
            .Folder(@"C:\Big", drive.File("movie.mp4", 4_000_000), drive.File("song.mp3", 1_500_000), Dir("Inner1"), Dir("Inner2"), Dir("Inner3"))
            .Folder(@"C:\Big\Inner1", drive.File("x.bin", 900_000))
            .Folder(@"C:\Big\Inner2", drive.File("y.bin", 800_000))
            .Folder(@"C:\Big\Inner3", drive.File("z.bin", 700_000))
            .Folder(@"C:\Many", many)
            .Folder(@"C:\Small", drive.File("d.txt", 50_000));
        return DiskScan.Read(@"C:\", null, null, CancellationToken.None, drive);
    }

    private static DiskNode Node(DiskScan scan, string name) => scan.Root.Folders.Single(f => f.Name == name);

    // --- Tiles --------------------------------------------------------------------------------------

    [Fact]
    public void Each_kept_large_file_has_a_tile_and_the_other_files_share_one_that_adds_up_to_the_folder()
    {
        var scan = Scan();
        var many = Node(scan, "Many");
        var tiles = DiskMap.Tiles(scan, many, measuring: false);
        var files = tiles.Where(t => t.Kind == DiskTileKind.File).ToList();
        var rest = tiles.Single(t => t.Kind == DiskTileKind.Files);

        // The files of this folder among the scan's largest files, each with its name and size.
        var kept = scan.Largest.Where(f => f.Folder == @"C:\Many").ToList();
        Assert.NotEmpty(kept);
        Assert.Equal(kept.Count, files.Count);
        Assert.All(files, t => Assert.Equal(t.File.Name, t.Name));
        Assert.All(files, t => Assert.Equal(t.File.Allocated, t.Bytes));

        // The rest of the folder's files is one tile: the counts and the sizes add up to the folder's own files.
        Assert.Equal(many.OwnFileCount, files.Sum(t => t.Count) + rest.Count);
        Assert.Equal(many.OwnFilesAllocated, tiles.Sum(t => t.Bytes));
        Assert.Equal(Words.Count(rest.Count, "smaller file"), rest.Name);
        Assert.True(rest.Count > 0);

        // A folder whose files are all kept has no files tile.
        Assert.DoesNotContain(DiskMap.Tiles(scan, Node(scan, "Big"), measuring: false), t => t.Kind == DiskTileKind.Files);
    }

    [Fact]
    public void Without_the_kept_files_the_running_scan_shows_a_folders_files_as_one_tile()
    {
        var scan = Scan();
        var big = Node(scan, "Big");
        var tiles = DiskMap.Tiles(scan.Root, big, 0, DiskMap.NotCountedYet);
        Assert.DoesNotContain(tiles, t => t.Kind == DiskTileKind.File);
        var files = tiles.Single(t => t.Kind == DiskTileKind.Files);
        Assert.Equal("2 files", files.Name);
        Assert.Equal(big.OwnFilesAllocated, files.Bytes);
    }

    [Fact]
    public void A_kept_file_is_found_in_the_tree_by_its_folder()
    {
        var scan = Scan();
        var movie = scan.Largest.Single(f => f.Name == "movie.mp4");
        var page = scan.Largest.Single(f => f.Name == "pagefile.sys");
        Assert.Same(Node(scan, "Big"), DiskKeptFiles.FolderOf(scan.Root, movie));
        Assert.Same(scan.Root, DiskKeptFiles.FolderOf(scan.Root, page));
        Assert.Null(DiskKeptFiles.FolderOf(scan.Root, new DiskFile { Path = @"D:\Other\file.bin" }));
        Assert.Null(DiskKeptFiles.FolderOf(scan.Root, new DiskFile { Path = @"C:\Gone\file.bin" }));
        Assert.Equal(new[] { "movie.mp4", "song.mp3" }, new DiskKeptFiles(scan.Largest).In(Node(scan, "Big")).Select(f => f.Name).OrderBy(n => n));
    }

    // --- On screen ----------------------------------------------------------------------------------

    private static DiskAnalyzerView ViewOf(DiskScan scan, double width)
    {
        var view = new DiskAnalyzerView();
        typeof(DiskAnalyzerView).GetField("_scan", Private).SetValue(view, scan);
        typeof(DiskAnalyzerView).GetMethod("Show", Private, null, new[] { typeof(DiskScan) }, null).Invoke(view, new object[] { scan });
        Lay(view, width);
        Lay(view, width);
        return view;
    }

    private static void Lay(DiskAnalyzerView view, double width)
    {
        view.Measure(new Size(width, 700));
        view.Arrange(new Rect(0, 0, width, 700));
        view.UpdateLayout();
    }

    private static void Open(DiskAnalyzerView view, string tab, double width)
    {
        typeof(DiskAnalyzerView).GetMethod("ShowView", Private).Invoke(view, new object[] { (Button)view.FindName(tab) });
        Lay(view, width);
    }

    private static T Field<T>(DiskAnalyzerView view, string name) => (T)typeof(DiskAnalyzerView).GetField(name, Private).GetValue(view);

    private static List<Button> Tiles(DiskAnalyzerView view) => ((Canvas)view.FindName("Map")).Children.OfType<Button>().ToList();

    private static DiskTile Tile(Button button) => (DiskTile)button.Tag;

    private static void Choose(ListBox list, Func<DiskListRow, bool> which) => list.SelectedItem = list.Items.OfType<DiskListRow>().First(which);

    [Fact]
    public void A_file_tile_chosen_on_the_map_is_what_Open_in_File_Explorer_shows_and_is_outlined()
    {
        MainWindowPagesTests.OnSta(() =>
        {
            MainWindowPagesTests.NewWindow();
            var scan = Scan();
            var view = ViewOf(scan, 1200);
            Assert.True(view.WideShown);
            var page = Tiles(view).Single(b => Tile(b).Kind == DiskTileKind.File);
            Assert.Equal("pagefile.sys", Tile(page).Name);
            page.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));

            var chosen = Field<object>(view, "_selected");
            Assert.Same(Tile(page).File, chosen);
            Assert.True(((Button)view.FindName("OpenButton")).IsEnabled);
            Assert.False(((Button)view.FindName("ScanFolderButton")).IsEnabled);
            var drawn = Tiles(view).Single(b => Tile(b).Kind == DiskTileKind.File);
            Assert.Equal(DiskTileMark.Chosen, Tile(drawn).Mark);
            Assert.Equal(3, drawn.BorderThickness.Left);
            // The map stays on the folder the file is in.
            Assert.Same(scan.Root, Field<DiskNode>(view, "_mapFolder"));
        });
    }

    [Fact]
    public void A_file_chosen_in_Largest_files_shows_its_folder_on_the_map_with_its_tile_outlined()
    {
        MainWindowPagesTests.OnSta(() =>
        {
            MainWindowPagesTests.NewWindow();
            var scan = Scan();
            var view = ViewOf(scan, 1200);
            Open(view, "FilesTab", 1200);
            Choose((ListBox)view.FindName("FilesList"), r => ((DiskFile)r.Key).Name == "movie.mp4");
            Lay(view, 1200);

            Assert.Same(Node(scan, "Big"), Field<DiskNode>(view, "_mapFolder"));
            var movie = Tiles(view).Single(b => Tile(b).File?.Name == "movie.mp4");
            Assert.Equal(DiskTileMark.Chosen, Tile(movie).Mark);
            Assert.Equal(3, movie.BorderThickness.Left);
            Assert.All(Tiles(view).Where(b => !ReferenceEquals(b, movie)), b => Assert.Equal(DiskTileMark.None, Tile(b).Mark));
            // The list keeps the choice for Open in File Explorer.
            Assert.IsType<DiskListRow>(Field<object>(view, "_selected"));

            // Another view leaves the mark.
            Open(view, "FoldersTab", 1200);
            Assert.All(Tiles(view), b => Assert.Equal(DiskTileMark.None, Tile(b).Mark));
        });
    }

    [Fact]
    public void A_file_type_chosen_marks_its_files_on_the_map_and_dims_every_other_tile_until_File_types_is_left()
    {
        MainWindowPagesTests.OnSta(() =>
        {
            MainWindowPagesTests.NewWindow();
            var scan = Scan();
            var view = ViewOf(scan, 1200);
            Open(view, "TypesTab", 1200);
            typeof(DiskAnalyzerView).GetField("_mapFolder", Private).SetValue(view, Node(scan, "Many"));
            var types = (ListBox)view.FindName("TypesList");
            Choose(types, r => (string)r.Key == ".BIN");
            Lay(view, 1200);

            var tiles = Tiles(view);
            Assert.Contains(tiles, b => Tile(b).Kind == DiskTileKind.File);
            Assert.All(tiles.Where(b => Tile(b).Kind == DiskTileKind.File), b => Assert.Equal(DiskTileMark.Chosen, Tile(b).Mark));
            // The smaller files cannot be told apart by type: dimmed, and its tooltip says why.
            var rest = tiles.Single(b => Tile(b).Kind == DiskTileKind.Files);
            Assert.Equal(DiskTileMark.Dimmed, Tile(rest).Mark);
            Assert.Contains("not told apart", (string)rest.ToolTip);

            // Another type: here no file is of it, so every tile is dimmed.
            Choose(types, r => (string)r.Key == ".MP4");
            Lay(view, 1200);
            Assert.All(Tiles(view), b => Assert.Equal(DiskTileMark.Dimmed, Tile(b).Mark));

            // No type chosen, or File types left: the normal colours again.
            types.SelectedItem = null;
            Lay(view, 1200);
            Assert.All(Tiles(view), b => Assert.Equal(DiskTileMark.None, Tile(b).Mark));
            Choose(types, r => (string)r.Key == ".BIN");
            Open(view, "FoldersTab", 1200);
            Assert.All(Tiles(view), b => Assert.Equal(DiskTileMark.None, Tile(b).Mark));
        });
    }

    [Fact]
    public void In_a_narrow_view_the_Treemap_tab_shows_the_mark_of_the_list_it_was_opened_from()
    {
        MainWindowPagesTests.OnSta(() =>
        {
            MainWindowPagesTests.NewWindow();
            var scan = Scan();
            var view = ViewOf(scan, 700);
            Assert.False(view.WideShown);

            // File types, then the Treemap tab: the type's files are marked there.
            Open(view, "TypesTab", 700);
            typeof(DiskAnalyzerView).GetField("_mapFolder", Private).SetValue(view, Node(scan, "Many"));
            Choose((ListBox)view.FindName("TypesList"), r => (string)r.Key == ".BIN");
            Open(view, "MapTab", 700);
            Assert.Contains(Tiles(view), b => Tile(b).Mark == DiskTileMark.Chosen);
            Assert.Contains(Tiles(view), b => Tile(b).Mark == DiskTileMark.Dimmed);

            // Folders, then the Treemap tab: no mark.
            Open(view, "FoldersTab", 700);
            Open(view, "MapTab", 700);
            Assert.All(Tiles(view), b => Assert.Equal(DiskTileMark.None, Tile(b).Mark));

            // Largest files, then the Treemap tab: the file's folder with the file outlined.
            Open(view, "FilesTab", 700);
            Choose((ListBox)view.FindName("FilesList"), r => ((DiskFile)r.Key).Name == "song.mp3");
            Open(view, "MapTab", 700);
            Assert.Same(Node(scan, "Big"), Field<DiskNode>(view, "_mapFolder"));
            Assert.Equal(DiskTileMark.Chosen, Tile(Tiles(view).Single(b => Tile(b).File?.Name == "song.mp3")).Mark);
        });
    }

    [Theory]
    [InlineData(700)]
    [InlineData(1200)]
    public void A_file_tile_of_another_type_chosen_while_a_type_is_marked_is_the_one_outlined(double width)
    {
        MainWindowPagesTests.OnSta(() =>
        {
            MainWindowPagesTests.NewWindow();
            var scan = Scan();
            var view = ViewOf(scan, width);
            // File types with .MP3 marked; the map on Big, where movie.mp4 is dimmed.
            Open(view, "TypesTab", width);
            typeof(DiskAnalyzerView).GetField("_mapFolder", Private).SetValue(view, Node(scan, "Big"));
            Choose((ListBox)view.FindName("TypesList"), r => (string)r.Key == ".MP3");
            if (width < 1000) { Open(view, "MapTab", width); }
            Lay(view, width);
            Assert.Equal(DiskTileMark.Dimmed, Tile(FileTile(view, "movie.mp4")).Mark);

            // The file chosen on the map is the one outlined, and what Open acts on; nothing is dimmed any more.
            Click(FileTile(view, "movie.mp4"));
            Lay(view, width);
            Assert.Equal(DiskTileMark.Chosen, Tile(FileTile(view, "movie.mp4")).Mark);
            Assert.Equal(DiskTileMark.None, Tile(FileTile(view, "song.mp3")).Mark);
            Assert.DoesNotContain(Tiles(view), b => Tile(b).Mark == DiskTileMark.Dimmed);
            Assert.Equal("movie.mp4", Assert.IsType<DiskFile>(Field<object>(view, "_selected")).Name);

            // Beside the map, another type chosen in File types takes the selection back: the file's outline
            // goes, Open acts on nothing, and choosing no type does not bring the file back.
            if (width >= 1000)
            {
                // The list let its type go with the mark, so choosing the same type again marks it again.
                var types = (ListBox)view.FindName("TypesList");
                Assert.Null(types.SelectedItem);
                Assert.Equal("movie.mp4", Field<DiskFile>(view, "_mapFile").Name);
                Choose(types, r => (string)r.Key == ".MP3");
                Lay(view, width);
                Assert.Equal(DiskTileMark.Chosen, Tile(FileTile(view, "song.mp3")).Mark);
                Assert.Equal(DiskTileMark.Dimmed, Tile(FileTile(view, "movie.mp4")).Mark);
                Click(FileTile(view, "movie.mp4"));
                Lay(view, width);
                Choose(types, r => (string)r.Key == ".BIN");
                Lay(view, width);
                Assert.Null(Field<DiskFile>(view, "_mapFile"));
                Assert.Null(Field<object>(view, "_selected"));
                Assert.False(((Button)view.FindName("OpenButton")).IsEnabled);
                Assert.Equal(DiskTileMark.Dimmed, Tile(FileTile(view, "movie.mp4")).Mark);
                types.SelectedItem = null;
                Lay(view, width);
                Assert.All(Tiles(view), b => Assert.Equal(DiskTileMark.None, Tile(b).Mark));
            }
        });
    }

    [Fact]
    public void Going_into_a_folder_gives_the_folders_shown_their_own_colours_in_size_order()
    {
        MainWindowPagesTests.OnSta(() =>
        {
            MainWindowPagesTests.NewWindow();
            var scan = Scan();
            var view = ViewOf(scan, 1200);
            var map = (Canvas)view.FindName("Map");
            var palette = DiskMapPalette.From(key => map.TryFindResource(key), SystemParameters.HighContrast);

            Color Fill(Button b) => ((SolidColorBrush)b.Background).Color;
            var top = Tiles(view).Where(b => Tile(b).Kind == DiskTileKind.Folder).ToList();
            Assert.Equal(Enumerable.Range(0, top.Count).Select(palette.Fill), top.Select(Fill));

            // Into Big: its three folders take the first three colours again, not Big's colour.
            Tiles(view).Single(b => Tile(b).Node?.Name == "Big").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Lay(view, 1200);
            Assert.Same(Node(scan, "Big"), Field<DiskNode>(view, "_mapFolder"));
            var inner = Tiles(view).Where(b => Tile(b).Kind == DiskTileKind.Folder).ToList();
            Assert.Equal(3, inner.Count);
            Assert.Equal(new[] { palette.Fill(0), palette.Fill(1), palette.Fill(2) }, inner.Select(Fill));
            Assert.Equal(3, inner.Select(Fill).Distinct().Count());
            // Files stay grey.
            Assert.All(Tiles(view).Where(b => Tile(b).Kind == DiskTileKind.File), b => Assert.Equal(palette.Neutral, Fill(b)));
        });
    }

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));

    private static Button FileTile(DiskAnalyzerView view, string name) => Tiles(view).Single(b => Tile(b).File?.Name == name);

    [Fact]
    public void Beside_Largest_files_a_file_tile_chosen_on_the_map_is_chosen_in_the_list_too()
    {
        MainWindowPagesTests.OnSta(() =>
        {
            MainWindowPagesTests.NewWindow();
            var scan = Scan();
            var view = ViewOf(scan, 1200);
            var list = (ListBox)view.FindName("FilesList");
            Open(view, "FilesTab", 1200);
            Choose(list, r => ((DiskFile)r.Key).Name == "movie.mp4");
            Lay(view, 1200);

            Click(FileTile(view, "song.mp3"));
            // One selection: the list chooses the outlined file, and Open acts on it.
            Assert.Equal("song.mp3", ((DiskFile)((DiskListRow)list.SelectedItem).Key).Name);
            Assert.Same(list.SelectedItem, Field<object>(view, "_selected"));
            Assert.Equal(DiskTileMark.Chosen, Tile(FileTile(view, "song.mp3")).Mark);
            Assert.Equal(DiskTileMark.None, Tile(FileTile(view, "movie.mp4")).Mark);

            // Beside File types, Open acts on the file chosen on the map.
            Open(view, "TypesTab", 1200);
            Click(FileTile(view, "movie.mp4"));
            Assert.Equal("movie.mp4", Assert.IsType<DiskFile>(Field<object>(view, "_selected")).Name);
            Assert.True(((Button)view.FindName("OpenButton")).IsEnabled);
        });
    }

    [Fact]
    public void On_the_Treemap_tab_Open_acts_on_the_outlined_file_and_on_the_folder_once_the_outline_is_gone()
    {
        MainWindowPagesTests.OnSta(() =>
        {
            MainWindowPagesTests.NewWindow();
            var scan = Scan();
            var view = ViewOf(scan, 700);
            var big = Node(scan, "Big");
            typeof(DiskAnalyzerView).GetField("_mapFolder", Private).SetValue(view, big);
            Open(view, "MapTab", 700);
            Click(FileTile(view, "movie.mp4"));
            Assert.Equal("movie.mp4", Assert.IsType<DiskFile>(Field<object>(view, "_selected")).Name);

            // The tab shown again: the file is still outlined, and still what Open acts on.
            Open(view, "MapTab", 700);
            Assert.Equal(DiskTileMark.Chosen, Tile(FileTile(view, "movie.mp4")).Mark);
            Assert.Equal("movie.mp4", Assert.IsType<DiskFile>(Field<object>(view, "_selected")).Name);

            // Up: the outline goes, and Open acts on the folder shown.
            typeof(DiskAnalyzerView).GetMethod("OnMapUp", Private).Invoke(view, new object[] { null, null });
            Open(view, "MapTab", 700);
            Assert.Same(scan.Root, Field<object>(view, "_selected"));
            Click(Tiles(view).Single(b => Tile(b).Node == big && Tile(b).Kind == DiskTileKind.Folder));
            Lay(view, 700);
            Assert.All(Tiles(view), b => Assert.Equal(DiskTileMark.None, Tile(b).Mark));

            // Another tab and back: no outline, Open on the folder.
            Click(FileTile(view, "movie.mp4"));
            Open(view, "FoldersTab", 700);
            Open(view, "MapTab", 700);
            Assert.All(Tiles(view), b => Assert.Equal(DiskTileMark.None, Tile(b).Mark));
            Assert.Same(big, Field<object>(view, "_selected"));
        });
    }

    [Fact]
    public void On_the_Treemap_tab_a_folder_tile_chosen_after_a_file_takes_the_outline_and_Open_over()
    {
        MainWindowPagesTests.OnSta(() =>
        {
            MainWindowPagesTests.NewWindow();
            var scan = Scan();
            var view = ViewOf(scan, 700);
            var big = Node(scan, "Big");
            typeof(DiskAnalyzerView).GetField("_mapFolder", Private).SetValue(view, big);
            Open(view, "MapTab", 700);
            Click(FileTile(view, "movie.mp4"));
            Assert.Equal(DiskTileMark.Chosen, Tile(FileTile(view, "movie.mp4")).Mark);

            // A folder without folders cannot be gone into, so the map stays; the file's outline goes and Open acts on that folder.
            var inner = big.Folders.Single(f => f.Name == "Inner1");
            Click(Tiles(view).Single(b => Tile(b).Node == inner && Tile(b).Kind == DiskTileKind.Folder));
            Lay(view, 700);
            Assert.Same(big, Field<DiskNode>(view, "_mapFolder"));
            Assert.Null(Field<DiskFile>(view, "_mapFile"));
            Assert.Same(inner, Field<object>(view, "_selected"));
            Assert.All(Tiles(view), b => Assert.Equal(DiskTileMark.None, Tile(b).Mark));

            // The tab shown again does not bring the old file back.
            Open(view, "MapTab", 700);
            Assert.Null(Field<DiskFile>(view, "_mapFile"));
            Assert.All(Tiles(view), b => Assert.Equal(DiskTileMark.None, Tile(b).Mark));
        });
    }

    [Fact]
    public void Back_in_Largest_files_the_map_shows_the_chosen_files_folder_again()
    {
        MainWindowPagesTests.OnSta(() =>
        {
            MainWindowPagesTests.NewWindow();
            var scan = Scan();
            var view = ViewOf(scan, 1200);
            Open(view, "FilesTab", 1200);
            Choose((ListBox)view.FindName("FilesList"), r => ((DiskFile)r.Key).Name == "movie.mp4");
            Lay(view, 1200);
            Assert.Same(Node(scan, "Big"), Field<DiskNode>(view, "_mapFolder"));

            // Folders, and the map on another folder; the list keeps its choice.
            Open(view, "FoldersTab", 1200);
            typeof(DiskAnalyzerView).GetField("_mapFolder", Private).SetValue(view, Node(scan, "Small"));
            Open(view, "FilesTab", 1200);

            Assert.Same(Node(scan, "Big"), Field<DiskNode>(view, "_mapFolder"));
            Assert.Equal(DiskTileMark.Chosen, Tile(FileTile(view, "movie.mp4")).Mark);
        });
    }

    [Fact]
    public void Going_through_Largest_files_in_one_folder_restyles_two_tiles_without_drawing_the_map_again()
    {
        MainWindowPagesTests.OnSta(() =>
        {
            MainWindowPagesTests.NewWindow();
            var scan = Scan();
            var view = ViewOf(scan, 1200);
            var list = (ListBox)view.FindName("FilesList");
            Open(view, "FilesTab", 1200);
            Choose(list, r => ((DiskFile)r.Key).Name == "movie.mp4");
            var draws = view.MapDraws;
            Choose(list, r => ((DiskFile)r.Key).Name == "song.mp3");
            Assert.Equal(draws, view.MapDraws);
            Assert.Equal(DiskTileMark.Chosen, Tile(FileTile(view, "song.mp3")).Mark);
            Assert.Equal(3, FileTile(view, "song.mp3").BorderThickness.Left);
            Assert.Equal(DiskTileMark.None, Tile(FileTile(view, "movie.mp4")).Mark);
            Assert.Equal(0, FileTile(view, "movie.mp4").BorderThickness.Left);
            Assert.Equal(Tile(FileTile(view, "movie.mp4")).Fill, FileTile(view, "movie.mp4").Background);
        });
    }

    [Fact]
    public void A_file_is_marked_by_its_path_whatever_object_holds_it()
    {
        MainWindowPagesTests.OnSta(() =>
        {
            MainWindowPagesTests.NewWindow();
            var scan = Scan();
            var view = ViewOf(scan, 1200);
            typeof(DiskAnalyzerView).GetField("_mapFolder", Private).SetValue(view, Node(scan, "Big"));
            var draw = typeof(DiskAnalyzerView).GetMethod("DrawMap", Private, null, Type.EmptyTypes, null);
            var path = scan.Largest.Single(f => f.Name == "movie.mp4").Path;
            typeof(DiskAnalyzerView).GetField("_mapFile", Private).SetValue(view, new DiskFile { Path = path });
            draw.Invoke(view, null);
            Assert.Equal(DiskTileMark.Chosen, Tile(FileTile(view, "movie.mp4")).Mark);
            // The path exactly: a case-sensitive folder may hold Movie.MP4 beside movie.mp4, another file.
            typeof(DiskAnalyzerView).GetField("_mapFile", Private).SetValue(view, new DiskFile { Path = path.ToUpperInvariant() });
            draw.Invoke(view, null);
            Assert.Equal(DiskTileMark.None, Tile(FileTile(view, "movie.mp4")).Mark);
        });
    }

    [Fact]
    public void A_redraw_for_measured_sizes_keeps_the_mark_of_the_type_chosen()
    {
        MainWindowPagesTests.OnSta(() =>
        {
            MainWindowPagesTests.NewWindow();
            var scan = Scan();
            var view = ViewOf(scan, 1200);
            Open(view, "TypesTab", 1200);
            Choose((ListBox)view.FindName("TypesList"), r => (string)r.Key == ".MP4");
            Lay(view, 1200);
            typeof(DiskAnalyzerView).GetField("_mapFolder", Private).SetValue(view, Node(scan, "Big"));
            var draws = view.MapDraws;
            typeof(DiskAnalyzerView).GetMethod("FlushMeasured", Private).Invoke(view, null);
            Assert.True(view.MapDraws > draws);
            Assert.Equal(DiskTileMark.Chosen, Tile(FileTile(view, "movie.mp4")).Mark);
            Assert.All(Tiles(view).Where(b => Tile(b).File?.Name != "movie.mp4"), b => Assert.Equal(DiskTileMark.Dimmed, Tile(b).Mark));
        });
    }

    [Fact]
    public void Screen_readers_hear_the_mark_and_high_contrast_tells_a_chosen_tile_by_its_thick_border()
    {
        MainWindowPagesTests.OnSta(() =>
        {
            MainWindowPagesTests.NewWindow();
            var theme = new ResourceDictionary { Source = new Uri("pack://application:,,,/EndpointToolbelt;component/Ui/Themes/HighContrast.xaml", UriKind.Absolute) };
            var palette = DiskMapPalette.From(key => theme.Contains(key) ? theme[key] : null, highContrast: true);
            Button Look(DiskTileMark mark)
            {
                var button = new Button { Content = new TextBlock() };
                DiskAnalyzerView.ApplyLook(button, new DiskTile { Kind = DiskTileKind.File, Name = "movie.mp4", Bytes = 4096, Mark = mark, Fill = Brushes.Transparent }, palette);
                return button;
            }
            var chosen = Look(DiskTileMark.Chosen);
            var dimmed = Look(DiskTileMark.Dimmed);
            var plain = Look(DiskTileMark.None);
            // No fills in high contrast: a chosen tile has a 3 px border, every other one 1 px.
            Assert.Equal(3, chosen.BorderThickness.Left);
            Assert.Equal(1, dimmed.BorderThickness.Left);
            Assert.Equal(1, plain.BorderThickness.Left);
            Assert.EndsWith(", chosen", System.Windows.Automation.AutomationProperties.GetName(chosen));
            Assert.EndsWith(", not this type", System.Windows.Automation.AutomationProperties.GetName(dimmed));
            Assert.Equal("movie.mp4, " + DiskSize.Text(4096), System.Windows.Automation.AutomationProperties.GetName(plain));
        });
    }

    [Fact]
    public void A_new_scan_and_a_stopped_scan_leave_no_mark_or_choice_of_the_scan_before()
    {
        MainWindowPagesTests.OnSta(() =>
        {
            MainWindowPagesTests.NewWindow();
            var view = new DiskAnalyzerView { Source = new DiskLiveTests.TreeDrive(width: 3, depth: 2, files: 3) };
            var drives = (ComboBox)view.FindName("Drives");
            var c = drives.Items.Cast<DiskDriveItem>().FirstOrDefault(d => string.Equals(d.Root, @"C:\", StringComparison.OrdinalIgnoreCase));
            if (c == null) { return; }
            drives.SelectedItem = c;
            var window = new Window { Content = view, Width = 700, Height = 700, Left = -20000, Top = -20000, WindowStartupLocation = WindowStartupLocation.Manual, ShowActivated = false, ShowInTaskbar = false };
            window.Show();
            try
            {
                void Scan() => typeof(DiskAnalyzerView).GetMethod("OnScan", Private).Invoke(view, new object[] { null, null });
                void WaitFor(Func<bool> done)
                {
                    var clock = System.Diagnostics.Stopwatch.StartNew();
                    while (!done())
                    {
                        if (clock.Elapsed > TimeSpan.FromMinutes(3)) { throw new TimeoutException("The scan did not end."); }
                        MainWindowPagesTests.Drain();
                        Thread.Sleep(10);
                    }
                }
                void Mark()
                {
                    typeof(DiskAnalyzerView).GetField("_mapFile", Private).SetValue(view, new DiskFile { Path = @"C:\d0\f0.bin" });
                    typeof(DiskAnalyzerView).GetField("_mapType", Private).SetValue(view, ".BIN");
                    typeof(DiskAnalyzerView).GetField("_selected", Private).SetValue(view, new DiskFile { Path = @"C:\d0\f0.bin" });
                }
                void Unmarked()
                {
                    Assert.Null(Field<DiskFile>(view, "_mapFile"));
                    Assert.Null(Field<string>(view, "_mapType"));
                    Assert.Null(Field<object>(view, "_selected"));
                }
                Scan();
                WaitFor(() => !view.Scanning);
                Assert.True(view.ScanEndedWell);
                // The Treemap tab of a narrow view keeps its marks while it is shown: the scans must drop them.
                Assert.False(view.WideShown);
                typeof(DiskAnalyzerView).GetMethod("ShowView", Private).Invoke(view, new object[] { (Button)view.FindName("MapTab") });
                Mark();

                // A new scan starts with nothing marked or chosen.
                var held = new DiskLiveTests.TreeDrive(width: 3, depth: 2, files: 3) { Hold = p => p == @"C:\d1" };
                view.Source = held;
                Scan();
                Assert.True(view.Scanning);
                Unmarked();

                // Stopped: nothing of it stays marked or chosen.
                Mark();
                view.StopScan();
                held.Release();
                WaitFor(() => !view.Scanning);
                Assert.False(view.ScanEndedWell);
                Unmarked();
            }
            finally { window.Close(); }
        });
    }
}

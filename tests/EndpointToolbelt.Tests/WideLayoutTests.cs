using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using EndpointToolbelt.App.Core;
using EndpointToolbelt.App.Ui;
using Xunit;

namespace EndpointToolbelt.Tests;

/// <summary>
/// The wide layout: below the breakpoint every page is the one column of the default window; from
/// it on, Home, the app path and For IT support show their list and the chosen item side by side, and
/// Analyze disk space shows its treemap beside the folders. Analyze disk space fills the height the
/// window shows after every resize.
/// </summary>
public class WideLayoutTests
{
    private const double Narrow = 1200;
    private const double Wide = 1700;

    private static Rect Box(FrameworkElement element, Visual root)
        => element.TransformToAncestor(root).TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight));

    private static bool SideBySide(MainWindow window, string left, string right)
    {
        var root = (Visual)window.Content;
        var a = Box(MainWindowPagesTests.Get<FrameworkElement>(window, left), root);
        var b = Box(MainWindowPagesTests.Get<FrameworkElement>(window, right), root);
        return b.Left >= a.Right - 0.5 && b.Top < a.Bottom;
    }

    private static bool Stacked(MainWindow window, string upper, string lower)
    {
        var root = (Visual)window.Content;
        var a = Box(MainWindowPagesTests.Get<FrameworkElement>(window, upper), root);
        var b = Box(MainWindowPagesTests.Get<FrameworkElement>(window, lower), root);
        return b.Top >= a.Bottom - 0.5;
    }

    private static MainWindow WindowWithApps()
    {
        var window = MainWindowPagesTests.NewWindow();
        MainWindowPagesTests.Invoke(window, "ApplyHealth", new Protocol.StatusInfo(), false, CompactLayoutTests.Health(warn: HealthChecks.Clock, fail: HealthChecks.FreeSpace), new DsregInfo(), false);
        var outcome = MainWindowPagesTests.Diagnosis("diag-wide", DateTime.UtcNow.AddMinutes(-1), "RETRY-HELPS", DateTime.UtcNow.AddHours(-1), "0x80070643");
        MainWindowPagesTests.Call(window, "SetDiagnosis", AppDecisions.From(outcome, DateTime.UtcNow), outcome);
        return window;
    }

    [Theory]
    [InlineData(false, 1299, false)]
    [InlineData(false, 1300, true)]
    [InlineData(true, 1270, true)]
    [InlineData(true, 1259, false)]
    [InlineData(true, 0, true)]
    [InlineData(false, double.NaN, false)]
    public void The_breakpoint_has_a_little_hysteresis(bool wasWide, double width, bool wide)
    {
        Assert.Equal(wide, WideLayout.Wide(wasWide, width));
    }

    [Fact]
    public void A_1920_pixel_screen_at_150_percent_stays_one_column_and_at_125_percent_goes_wide()
    {
        Assert.False(WideLayout.Wide(false, 1920 / 1.5));
        Assert.True(WideLayout.Wide(false, 1920 / 1.25 - 20));
    }

    [Fact]
    public void A_pane_in_one_column_holds_no_scroll_viewer_and_one_side_by_side_does()
    {
        MainWindowPagesTests.OnSta(() =>
        {
            var pane = new ScrollPane { Content = new TextBlock { Text = "Contoso" } };
            pane.Measure(new Size(300, 300));
            pane.Arrange(new Rect(0, 0, 300, 300));
            pane.UpdateLayout();
            Assert.False(pane.Scrolls);
            Assert.False(pane.Focusable);
            Assert.Null(pane.Scroller);
            Assert.False(HasScrollViewer(pane));
            Assert.Null(System.Windows.Automation.Peers.UIElementAutomationPeer.CreatePeerForElement(pane));
            pane.Scrolls = true;
            pane.UpdateLayout();
            Assert.NotNull(pane.Scroller);
            Assert.Equal(ScrollBarVisibility.Auto, pane.Scroller.VerticalScrollBarVisibility);
            Assert.Same(pane.Content, pane.Scroller.Content);
            pane.Scrolls = false;
            pane.UpdateLayout();
            Assert.False(HasScrollViewer(pane));
            // Its content keeps room for a focus ring inside the pane's clip; the pane gives it back outside.
            Assert.Equal(new Thickness(4), ((FrameworkElement)pane.Content).Margin);
            Assert.Equal(new Thickness(-4), pane.Margin);
        });
    }

    private static bool HasScrollViewer(DependencyObject parent)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is ScrollViewer || HasScrollViewer(child)) { return true; }
        }
        return false;
    }

    [Fact]
    public void In_one_column_a_control_far_down_a_page_brought_into_view_scrolls_the_page()
    {
        MainWindowPagesTests.OnSta(() =>
        {
            var window = WindowWithApps();
            var scroll = MainWindowPagesTests.Get<ScrollViewer>(window, "MainScroll");
            var pages = new (string Label, Action Go, string Target)[]
            {
                ("Home", () => MainWindowPagesTests.Call(window, "ShowPage", MainWindowPagesTests.PageValue("Home"), false), "HomeCopyTicketButton"),
                ("the app path", () => MainWindowPagesTests.Call(window, "ShowPage", MainWindowPagesTests.PageValue("Apps"), false), "NotListedButton"),
                ("For IT support", () => MainWindowPagesTests.Call(window, "OnNavIt", window, new RoutedEventArgs()), "RunsFolderLink"),
            };
            foreach (var (label, go, target) in pages)
            {
                go();
                CompactLayoutTests.Fit(window, WindowLayout.DefaultClientWidth, 300);
                scroll.ScrollToTop();
                CompactLayoutTests.Fit(window, WindowLayout.DefaultClientWidth, 300);
                Assert.False(window.WideShown);
                Assert.Equal(0, scroll.VerticalOffset);
                Assert.True(scroll.ExtentHeight > scroll.ViewportHeight, label + ": the page fits, nothing to scroll");
                MainWindowPagesTests.Get<FrameworkElement>(window, target).BringIntoView();
                CompactLayoutTests.Fit(window, WindowLayout.DefaultClientWidth, 300);
                Assert.True(scroll.VerticalOffset > 0, label + ": the page did not scroll to " + target);
            }
        });
    }

    [Fact]
    public void The_breakpoint_holds_through_the_window_itself()
    {
        MainWindowPagesTests.OnSta(() =>
        {
            var window = WindowWithApps();
            CompactLayoutTests.Fit(window, 1280, 800);
            Assert.False(window.WideShown);
            CompactLayoutTests.Fit(window, 1700, 800);
            Assert.True(window.WideShown);
            CompactLayoutTests.Fit(window, 1280, 800);
            Assert.True(window.WideShown);
            CompactLayoutTests.Fit(window, 1250, 800);
            Assert.False(window.WideShown);
            CompactLayoutTests.Fit(window, 1280, 800);
            Assert.False(window.WideShown);
        });
    }

    [Fact]
    public void A_new_choice_shows_its_detail_from_the_top_of_the_right_side()
    {
        MainWindowPagesTests.OnSta(() =>
        {
            var window = WindowWithApps();
            MainWindowPagesTests.Call(window, "ShowPage", MainWindowPagesTests.PageValue("Apps"), false);
            CompactLayoutTests.Fit(window, Wide, 300);
            MainWindowPagesTests.Call(window, "OnAppTechToggle", window, new RoutedEventArgs());
            var pane = MainWindowPagesTests.Get<ScrollPane>(window, "AppsDetailPane");
            CompactLayoutTests.Fit(window, Wide, 300);
            pane.Scroller.ScrollToBottom();
            CompactLayoutTests.Fit(window, Wide, 300);
            Assert.True(pane.Scroller.VerticalOffset > 0, "the app's details fit, nothing to scroll");
            var row = ((System.Collections.IEnumerable)MainWindowPagesTests.Get<ItemsControl>(window, "AppList").ItemsSource).Cast<AppRowView>().First();
            MainWindowPagesTests.Call(window, "SelectApp", row.Finding);
            CompactLayoutTests.Fit(window, Wide, 300);
            Assert.Equal(0, pane.Scroller.VerticalOffset);

            // For IT support: a tool chosen while the side was scrolled down.
            MainWindowPagesTests.Call(window, "OnNavIt", window, new RoutedEventArgs());
            MainWindowPagesTests.Call(window, "OpenTool", ToolCatalog.ByButton("SyncClockButton"), false);
            var side = MainWindowPagesTests.Get<ScrollPane>(window, "ItSidePane");
            CompactLayoutTests.Fit(window, Wide, 300);
            side.Scroller.ScrollToBottom();
            CompactLayoutTests.Fit(window, Wide, 300);
            Assert.True(side.Scroller.VerticalOffset > 0, "the tool's page fits, nothing to scroll");
            MainWindowPagesTests.Call(window, "OpenTool", ToolCatalog.ByButton("CheckWuButton"), false);
            CompactLayoutTests.Fit(window, Wide, 300);
            Assert.Equal(0, side.Scroller.VerticalOffset);
        });
    }

    [Fact]
    public void The_app_path_shows_the_list_and_the_chosen_app_side_by_side_only_when_wide()
    {
        MainWindowPagesTests.OnSta(() =>
        {
            var window = WindowWithApps();
            MainWindowPagesTests.Call(window, "ShowPage", MainWindowPagesTests.PageValue("Apps"), false);
            var scroll = MainWindowPagesTests.Get<ScrollViewer>(window, "MainScroll");

            CompactLayoutTests.Fit(window, Narrow, 800);
            Assert.False(window.WideShown);
            Assert.Equal(ScrollBarVisibility.Visible, scroll.VerticalScrollBarVisibility);
            Assert.Equal(Visibility.Collapsed, MainWindowPagesTests.Get<Border>(window, "AppDetail").Visibility);
            Assert.True(MainWindowPagesTests.Get<ScrollViewer>(window, "MainScroll").ActualWidth < WideLayout.EnterWidth);

            CompactLayoutTests.Fit(window, Wide, 800);
            Assert.True(window.WideShown);
            // The page fills the page area: it does not scroll as a whole, its panes do.
            Assert.Equal(ScrollBarVisibility.Disabled, scroll.VerticalScrollBarVisibility);
            Assert.True(MainWindowPagesTests.Get<ScrollPane>(window, "AppsListPane").Scrolls);
            Assert.Equal(Visibility.Visible, MainWindowPagesTests.Get<Border>(window, "AppDetail").Visibility);
            Assert.True(SideBySide(window, "AppsListPanel", "AppDetail"), "the app's details are not beside the list");
            Assert.True(MainWindowPagesTests.Get<Grid>(window, "ContentGrid").ActualWidth > 1000);

            // Choosing an app keeps the list in view beside it.
            var row = ((System.Collections.IEnumerable)MainWindowPagesTests.Get<ItemsControl>(window, "AppList").ItemsSource).Cast<AppRowView>().First();
            MainWindowPagesTests.Call(window, "SelectApp", row.Finding);
            CompactLayoutTests.Fit(window, Wide, 800);
            Assert.Equal(Visibility.Visible, MainWindowPagesTests.Get<StackPanel>(window, "AppsListPanel").Visibility);
            Assert.Equal(Visibility.Visible, MainWindowPagesTests.Get<Border>(window, "AppDetail").Visibility);
            Assert.True(SideBySide(window, "AppsListPanel", "AppDetail"));

            // Narrow again: the app's view of its own, as on the default window; Back returns to the list.
            CompactLayoutTests.Fit(window, Narrow, 800);
            Assert.False(window.WideShown);
            Assert.Equal(ScrollBarVisibility.Visible, scroll.VerticalScrollBarVisibility);
            Assert.False(MainWindowPagesTests.Get<ScrollPane>(window, "AppsListPane").Scrolls);
            Assert.Equal(Visibility.Collapsed, MainWindowPagesTests.Get<StackPanel>(window, "AppsListPanel").Visibility);
            Assert.Equal(Visibility.Visible, MainWindowPagesTests.Get<Border>(window, "AppDetail").Visibility);
        });
    }

    [Fact]
    public void For_IT_support_shows_a_tool_beside_its_list_only_when_wide()
    {
        MainWindowPagesTests.OnSta(() =>
        {
            var window = WindowWithApps();
            MainWindowPagesTests.Call(window, "OnNavIt", window, new RoutedEventArgs());
            MainWindowPagesTests.Call(window, "OpenTool", ToolCatalog.ByButton("SyncClockButton"), false);

            CompactLayoutTests.Fit(window, Narrow, 900);
            Assert.False(window.WideShown);
            Assert.Equal(Visibility.Collapsed, MainWindowPagesTests.Get<StackPanel>(window, "ToolListPanel").Visibility);
            Assert.Equal(Visibility.Visible, MainWindowPagesTests.Get<Border>(window, "ToolDetail").Visibility);

            CompactLayoutTests.Fit(window, Wide, 900);
            Assert.True(window.WideShown);
            Assert.Equal(Visibility.Visible, MainWindowPagesTests.Get<StackPanel>(window, "ToolListPanel").Visibility);
            Assert.True(SideBySide(window, "ToolListPanel", "ToolDetail"), "the tool's detail is not beside its list");
            // The tool shown is marked in the list.
            var rows = ((System.Collections.IEnumerable)MainWindowPagesTests.Get<ItemsControl>(window, "ToolList").ItemsSource).Cast<ToolRowView>().ToList();
            Assert.Equal("Selected", rows.Single(r => r.Tool.Button == "SyncClockButton").SelectedTag);
            Assert.All(rows.Where(r => r.Tool.Button != "SyncClockButton"), r => Assert.Equal("", r.SelectedTag));

            // Back from the tool: the report and the recent runs take the right side.
            MainWindowPagesTests.Call(window, "OnItBack", window, new RoutedEventArgs());
            CompactLayoutTests.Fit(window, Wide, 900);
            Assert.Equal(Visibility.Collapsed, MainWindowPagesTests.Get<Border>(window, "ToolDetail").Visibility);
            Assert.True(SideBySide(window, "ToolListPanel", "ItExtras"));

            // One column again: the parts stack as before.
            MainWindowPagesTests.Call(window, "OnNavIt", window, new RoutedEventArgs());
            CompactLayoutTests.Fit(window, Narrow, 900);
            Assert.True(Stacked(window, "ItMain", "ItExtras"));
        });
    }

    [Fact]
    public void A_wide_Home_opens_a_health_check_beside_the_list()
    {
        MainWindowPagesTests.OnSta(() =>
        {
            var window = WindowWithApps();
            MainWindowPagesTests.Call(window, "ShowPage", MainWindowPagesTests.PageValue("Home"), false);
            // Show all: every check as a row.
            MainWindowPagesTests.Call(window, "OnHealthToggle", window, new RoutedEventArgs());
            CompactLayoutTests.Fit(window, Narrow, 900);
            var narrowRow = ((System.Collections.IEnumerable)MainWindowPagesTests.Get<ItemsControl>(window, "HealthList").ItemsSource).Cast<HealthRow>().First();
            Assert.True(narrowRow.OpensInline);
            Assert.True(Stacked(window, "HomeMain", "HomeSide"));

            CompactLayoutTests.Fit(window, Wide, 900);
            Assert.True(SideBySide(window, "HomeMain", "HomeSide"));
            // Nothing open: the right side shows the problems and the line for a person (also in the health view).
            Assert.Equal(Visibility.Collapsed, MainWindowPagesTests.Get<Border>(window, "HealthDetailCard").Visibility);
            Assert.Equal(Visibility.Visible, MainWindowPagesTests.Get<FrameworkElement>(window, "HomeTiles").Visibility);
            var row = ((System.Collections.IEnumerable)MainWindowPagesTests.Get<ItemsControl>(window, "HealthList").ItemsSource).Cast<HealthRow>().First();
            Assert.False(row.OpensInline);
            row.Toggle();
            Assert.Equal(Visibility.Collapsed, row.DetailsVisibility);
            Assert.Equal(Visibility.Visible, MainWindowPagesTests.Get<Border>(window, "HealthDetailCard").Visibility);
            Assert.Equal(row.Name, MainWindowPagesTests.Get<TextBlock>(window, "HealthDetailTitle").Text);
            Assert.Equal(row.BadgeWord, MainWindowPagesTests.Get<TextBlock>(window, "HealthDetailWord").Text);
            // One at a time: opening another closes the first.
            var other = ((System.Collections.IEnumerable)MainWindowPagesTests.Get<ItemsControl>(window, "HealthList").ItemsSource).Cast<HealthRow>().Skip(1).FirstOrDefault();
            if (other != null)
            {
                other.Toggle();
                Assert.False(row.IsOpen);
                Assert.Equal(other.Name, MainWindowPagesTests.Get<TextBlock>(window, "HealthDetailTitle").Text);
                other.Toggle();
            }
            else { row.Toggle(); }
            Assert.Equal(Visibility.Collapsed, MainWindowPagesTests.Get<Border>(window, "HealthDetailCard").Visibility);
        });
    }

    [Fact]
    public void Analyze_disk_space_fills_the_height_after_a_resize_and_shows_its_treemap_beside_the_folders_when_wide()
    {
        MainWindowPagesTests.OnSta(() =>
        {
            var window = WindowWithApps();
            CompactLayoutTests.Fit(window, WindowLayout.DefaultClientWidth, WindowLayout.CompactClientHeight);
            MainWindowPagesTests.Call(window, "OnAnalyzeDisk", MainWindowPagesTests.Get<Button>(window, "AnalyzeDiskButton"), new RoutedEventArgs());
            var view = (DiskAnalyzerView)MainWindowPagesTests.Get<ContentControl>(window, "DiskPage").Content;
            var scroll = MainWindowPagesTests.Get<ScrollViewer>(window, "MainScroll");
            CompactLayoutTests.Fit(window, WindowLayout.DefaultClientWidth, WindowLayout.CompactClientHeight);
            Assert.True(view.Height >= 420);

            // A taller window (maximized): the view takes the new height at once, not the old one.
            foreach (var height in new[] { 1000.0, 1300.0, 900.0 })
            {
                CompactLayoutTests.Fit(window, WindowLayout.DefaultClientWidth, height);
                var bottom = view.TranslatePoint(new Point(0, view.ActualHeight), scroll).Y;
                Assert.True(view.Height > 420, height + ": the view stayed at " + view.Height);
                Assert.True(scroll.ViewportHeight - bottom is >= 0 and <= 24, height + ": the view ends at " + bottom + " of " + scroll.ViewportHeight);
                Assert.True(scroll.ExtentHeight <= scroll.ViewportHeight + 0.5, height + ": the page scrolls");
            }

            // Narrow: four tabs as before; wide: the treemap beside the folders, without its tab.
            Assert.False(view.WideShown);
            Assert.Equal(Visibility.Visible, ((Button)view.FindName("MapTab")).Visibility);
            CompactLayoutTests.Fit(window, Wide, 900);
            Assert.True(window.WideShown);
            Assert.True(view.WideShown);
            Assert.Equal(Visibility.Collapsed, ((Button)view.FindName("MapTab")).Visibility);
            Assert.Equal(1, Grid.GetColumn((FrameworkElement)view.FindName("MapView")));
            CompactLayoutTests.Fit(window, Narrow, 900);
            Assert.False(view.WideShown);
            Assert.Equal(Visibility.Visible, ((Button)view.FindName("MapTab")).Visibility);
            Assert.Equal(0, Grid.GetColumn((FrameworkElement)view.FindName("MapView")));
        });
    }

    [Fact]
    public void Beside_the_folders_the_treemap_and_the_tree_follow_one_selection_both_ways()
    {
        MainWindowPagesTests.OnSta(() =>
        {
            MainWindowPagesTests.NewWindow();
            const System.Reflection.BindingFlags Private = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
            var view = new DiskAnalyzerView();
            var scan = DiskScan.Read(@"C:\", null, null, System.Threading.CancellationToken.None, new DiskLiveTests.TreeDrive(width: 3, depth: 3, files: 2));
            typeof(DiskAnalyzerView).GetField("_scan", Private).SetValue(view, scan);
            typeof(DiskAnalyzerView).GetMethod("Show", Private, null, new[] { typeof(DiskScan) }, null).Invoke(view, new object[] { scan });
            void Lay()
            {
                view.Measure(new Size(1200, 700));
                view.Arrange(new Rect(0, 0, 1200, 700));
                view.UpdateLayout();
            }
            Lay();
            Assert.True(view.WideShown);
            var map = (Canvas)view.FindName("Map");
            var mapFolder = typeof(DiskAnalyzerView).GetField("_mapFolder", Private);
            Assert.Same(scan.Root, mapFolder.GetValue(view));
            Assert.NotEmpty(map.Children);

            // Tree to map: a folder chosen in the tree is the folder the treemap shows.
            var rootRow = (DiskRow)typeof(DiskAnalyzerView).GetField("_rootRow", Private).GetValue(view);
            var row = rootRow.Children.First(r => !r.IsFiles && r.Node.Folders.Count > 0);
            typeof(DiskAnalyzerView).GetMethod("OnTreeSelection", Private).Invoke(view, new object[] { null, new RoutedPropertyChangedEventArgs<object>(null, row) });
            Lay();
            Assert.Same(row.Node, mapFolder.GetValue(view));

            // Map to tree: a tile of a folder below it chooses that folder in the tree, with the folders above it open.
            var tile = map.Children.OfType<Button>().First(b => ((DiskTile)b.Tag).Kind == DiskTileKind.Folder);
            var node = ((DiskTile)tile.Tag).Node;
            tile.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Assert.True(row.IsExpanded);
            var chosen = row.Children.Single(r => !r.IsFiles && ReferenceEquals(r.Node, node));
            Assert.True(chosen.IsSelected);
        });
    }

    [Fact]
    public void On_its_own_tab_the_treemap_shows_the_folder_chosen_in_the_tree_and_the_tree_follows_it()
    {
        MainWindowPagesTests.OnSta(() =>
        {
            MainWindowPagesTests.NewWindow();
            const System.Reflection.BindingFlags Private = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
            var view = new DiskAnalyzerView();
            var scan = DiskScan.Read(@"C:\", null, null, System.Threading.CancellationToken.None, new DiskLiveTests.TreeDrive(width: 3, depth: 3, files: 2));
            typeof(DiskAnalyzerView).GetField("_scan", Private).SetValue(view, scan);
            typeof(DiskAnalyzerView).GetMethod("Show", Private, null, new[] { typeof(DiskScan) }, null).Invoke(view, new object[] { scan });
            void Lay()
            {
                view.Measure(new Size(700, 700));
                view.Arrange(new Rect(0, 0, 700, 700));
                view.UpdateLayout();
            }
            void Open(string tab)
            {
                typeof(DiskAnalyzerView).GetMethod("ShowView", Private).Invoke(view, new object[] { (Button)view.FindName(tab) });
                Lay();
            }
            Lay();
            Assert.False(view.WideShown);
            var map = (Canvas)view.FindName("Map");
            var mapFolder = typeof(DiskAnalyzerView).GetField("_mapFolder", Private);

            // Tree to map: a folder chosen on Folders is the folder the Treemap tab shows when it is opened.
            Open("FoldersTab");
            var rootRow = (DiskRow)typeof(DiskAnalyzerView).GetField("_rootRow", Private).GetValue(view);
            var row = rootRow.Children.First(r => !r.IsFiles && r.Node.Folders.Count > 0);
            typeof(DiskAnalyzerView).GetMethod("OnTreeSelection", Private).Invoke(view, new object[] { null, new RoutedPropertyChangedEventArgs<object>(null, row) });
            Assert.Same(row.Node, mapFolder.GetValue(view));
            Open("MapTab");
            Assert.Equal(Visibility.Visible, ((FrameworkElement)view.FindName("MapView")).Visibility);
            var tiles = map.Children.OfType<Button>().Select(b => (DiskTile)b.Tag).Where(t => t.Kind == DiskTileKind.Folder).ToList();
            Assert.NotEmpty(tiles);
            Assert.All(tiles, t => Assert.Same(row.Node, t.Node.Parent));

            // Map to tree: a tile opened on the Treemap tab is the folder Folders shows chosen, with the folders above it open.
            var tile = map.Children.OfType<Button>().First(b => ((DiskTile)b.Tag).Kind == DiskTileKind.Folder);
            var node = ((DiskTile)tile.Tag).Node;
            tile.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Assert.True(row.IsExpanded);
            Assert.True(row.Children.Single(r => !r.IsFiles && ReferenceEquals(r.Node, node)).IsSelected);
            Assert.Same(node, mapFolder.GetValue(view));
            Open("FoldersTab");
            Assert.Equal(Visibility.Visible, ((FrameworkElement)view.FindName("FoldersView")).Visibility);
        });
    }

    /// <summary>Pictures of the window at a narrow and a wide size, for a person to look at, when asked (ETB_WIDE_SHOTS names the folder).</summary>
    [Fact]
    public void Pictures_of_the_wide_layout_are_made_when_asked()
    {
        var folder = Environment.GetEnvironmentVariable("ETB_WIDE_SHOTS");
        if (string.IsNullOrWhiteSpace(folder)) { return; }
        Directory.CreateDirectory(folder);
        MainWindowPagesTests.OnSta(() =>
        {
            var window = WindowWithApps();
            foreach (var width in new[] { 1000.0, 1700.0 })
            {
                MainWindowPagesTests.Call(window, "ShowPage", MainWindowPagesTests.PageValue("Home"), false);
                Shot(window, Path.Combine(folder, "home-" + width + ".png"), width, 900);
                MainWindowPagesTests.Call(window, "ShowPage", MainWindowPagesTests.PageValue("Apps"), false);
                Shot(window, Path.Combine(folder, "apps-" + width + ".png"), width, 900);
                MainWindowPagesTests.Call(window, "OnNavIt", window, new RoutedEventArgs());
                MainWindowPagesTests.Call(window, "OpenTool", ToolCatalog.ByButton("SyncClockButton"), false);
                Shot(window, Path.Combine(folder, "it-" + width + ".png"), width, 900);
                MainWindowPagesTests.Call(window, "OnAnalyzeDisk", MainWindowPagesTests.Get<Button>(window, "AnalyzeDiskButton"), new RoutedEventArgs());
                Shot(window, Path.Combine(folder, "disk-" + width + ".png"), width, 900);
            }
        });
    }

    private static void Shot(MainWindow window, string file, double width, double height)
    {
        CompactLayoutTests.Fit(window, width, height);
        CompactLayoutTests.Fit(window, width, height);
        var content = (FrameworkElement)window.Content;
        var visual = new DrawingVisual();
        using (var context = visual.RenderOpen())
        {
            context.DrawRectangle(window.Background ?? Brushes.White, null, new Rect(0, 0, width, height));
        }
        var bitmap = new RenderTargetBitmap((int)width, (int)height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Render(content);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(file);
        encoder.Save(stream);
    }
}

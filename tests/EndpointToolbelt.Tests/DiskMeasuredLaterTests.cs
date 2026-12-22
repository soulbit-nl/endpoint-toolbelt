using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using EndpointToolbelt.App.Core;
using EndpointToolbelt.App.Ui;
using EndpointToolbelt.Platform;
using Xunit;

namespace EndpointToolbelt.Tests;

/// <summary>
/// Analyze disk space after the service measured folders the user cannot open: shares worked out
/// again after every batch, files read told apart from files only counted, a measurement in part
/// that counted nothing shown as unknown, the page exported as one moment while batches arrive,
/// the export button usable after a failure, and the scan's time apart from the export's.
/// </summary>
public class DiskMeasuredLaterTests
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    private const long Gigabyte = 1L << 30;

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

    /// <summary>A folder scan of C:\Data: one file of 1 GB, read, and Other, a folder the user cannot open.</summary>
    private static DiskScan FolderScan()
    {
        var drive = new Drive();
        drive.Folder(@"C:\Data", drive.File("data.bin", Gigabyte), new DiskWalkEntry { Name = "Other", IsFolder = true })
            .Folder(@"C:\Data\Other");
        var scan = DiskScan.Read(@"C:\Data", new HashSet<string>(StringComparer.OrdinalIgnoreCase) { @"C:\Data\Other" }, null, CancellationToken.None, drive);
        scan.DriveTotal = 100 * Gigabyte;
        scan.DriveFree = 50 * Gigabyte;
        return scan;
    }

    private static DiskMeasured NineGigabytes(bool complete = true) => new() { Path = @"C:\Data\Other", Allocated = 9 * Gigabyte, Files = 90, Complete = complete };

    private static DiskNode Other(DiskScan scan) => scan.Root.Folders.Single(f => f.Name == "Other");

    private static string Page(DiskScan scan, bool measuring = false)
        => DiskReport.Build(scan, @"C:\Data", new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero), "1.2.3", measuring);

    // --- Shares and counts ---------------------------------------------------------------------------

    [Fact]
    public void The_page_counts_files_read_apart_from_files_the_service_only_counted()
    {
        var scan = FolderScan();
        Assert.Equal(1, scan.ApplyMeasured(new[] { NineGigabytes() }));
        Assert.Equal(10 * Gigabyte, scan.Whole);
        Assert.Equal(91, scan.Root.FileCount);
        Assert.Equal(90, scan.CountedFiles);
        Assert.Equal("1 file read, 90 counted by the service in folders you cannot open", DiskRow.FilesText(scan.Root));
        var html = Page(scan);
        Assert.Contains("files read; 90 more counted by the service in folders you cannot open", html);
        Assert.Contains("90 more files counted by the service in folders you cannot open", html);
        // The file type of the one file read is a tenth of the folder now, on the page as on screen.
        Assert.Contains("10.0 %", html);
    }

    [Fact]
    public void The_view_works_every_share_out_again_after_a_batch_from_the_service()
    {
        MainWindowPagesTests.OnSta(() =>
        {
            MainWindowPagesTests.NewWindow();
            var scan = FolderScan();
            var view = ViewOf(scan);
            var root = ((IEnumerable<DiskRow>)((TreeView)view.FindName("Tree")).ItemsSource).Single();
            Assert.Contains("100.0 % of the scanned folder", root.ToolTip);
            Assert.Equal("100.0 %", TypeRow(view, ".BIN").ShareText);

            view.OnMeasuredBatch(new[] { NineGigabytes() });
            typeof(DiskAnalyzerView).GetMethod("FlushMeasured", Private).Invoke(view, null);

            Assert.Contains("100.0 % of the scanned folder", root.ToolTip);
            Assert.DoesNotContain("1000", root.ToolTip);
            Assert.Contains("1 file read, 90 counted by the service in folders you cannot open", root.ToolTip);
            Assert.Equal("10.0 %", TypeRow(view, ".BIN").ShareText);
            var other = root.Children.Single(r => !r.IsFiles && r.Node.Name == "Other");
            Assert.Equal("9.0 GB", other.SizeText);
        });
    }

    // --- A measurement in part -----------------------------------------------------------------------

    [Fact]
    public void A_measurement_in_part_that_counted_nothing_is_unknown_and_stays_in_the_page()
    {
        var scan = FolderScan();
        Assert.Equal(1, scan.ApplyMeasured(new[] { new DiskMeasured { Path = @"C:\Data\Other", Allocated = 0, Files = 0, Complete = false } }));
        var other = Other(scan);
        Assert.True(other.Measured);
        Assert.False(other.SizeKnown);
        Assert.Equal(1, scan.ClosedWithoutSize);
        Assert.Equal("size unknown, measured in part", DiskReport.Note(other));
        var html = Page(scan);
        Assert.Contains("Other", html);
        Assert.Contains("size unknown, measured in part", html);
        Assert.DoesNotContain("the service measured all of them", html);
        Assert.Contains("their size is unknown.", html);
    }

    [Fact]
    public void A_measurement_in_part_with_a_size_is_not_called_complete()
    {
        var scan = FolderScan();
        scan.ApplyMeasured(new[] { NineGigabytes(complete: false) });
        Assert.True(Other(scan).SizeKnown);
        var html = Page(scan);
        Assert.Contains("size only, in part", html);
        Assert.DoesNotContain("the service measured all of them", html);
        Assert.Contains("the service measured 1 in part only", html);
    }

    [Fact]
    public void A_full_measurement_still_says_all_of_them()
    {
        var scan = FolderScan();
        scan.ApplyMeasured(new[] { NineGigabytes() });
        Assert.Contains("the service measured all of them.", Page(scan));
    }

    // --- Times ------------------------------------------------------------------------------------------

    [Fact]
    public void The_page_shows_the_scan_time_and_the_export_time_apart()
    {
        var scan = FolderScan();
        var finished = new DateTimeOffset(scan.FinishedUtc, TimeSpan.Zero);
        var exported = finished.AddHours(3);
        var line = DiskReport.HeaderLine(scan, @"C:\Data", exported, "1.2.3", measuring: false);
        Assert.Contains("scanned " + ReportPage.When(finished), line);
        Assert.Contains("exported " + ReportPage.When(exported), line);
        Assert.DoesNotContain("still measuring", line);

        var during = DiskReport.HeaderLine(scan, @"C:\Data", exported, "1.2.3", measuring: true);
        Assert.Contains("the service was still measuring folders you cannot open", during);
        var html = Page(scan, measuring: true);
        Assert.Contains("Scan complete, sizes of folders you cannot open still being measured", html);
        Assert.Contains("1 folder has no known size yet: the service was still measuring when this page was made.", html);
    }

    // --- Export while batches arrive -------------------------------------------------------------------

    [Fact]
    public void A_batch_that_arrives_during_the_export_waits_so_the_page_is_one_moment()
    {
        MainWindowPagesTests.OnSta(() =>
        {
            MainWindowPagesTests.NewWindow();
            using var folder = new TestFolder();
            var scan = FolderScan();
            var view = ViewOf(scan);
            using var reached = new ManualResetEventSlim();
            using var go = new ManualResetEventSlim();
            view.ExportFolder = folder.Path;
            view.ExportPause = () =>
            {
                reached.Set();
                go.Wait(TimeSpan.FromSeconds(10));
            };
            var export = view.ExportAsync();
            Assert.True(reached.Wait(TimeSpan.FromSeconds(10)));
            Assert.False(((Button)view.FindName("ExportButton")).IsEnabled);

            // The service's batch arrives while the page is being made: it waits.
            view.OnMeasuredBatch(new[] { NineGigabytes() });
            Assert.False(Other(scan).Measured);
            go.Set();
            MainWindowPagesTests.WaitFor(() => export.IsCompleted);

            var html = File.ReadAllText(view.LastExport);
            Assert.Contains("no access, size unknown", html);
            Assert.DoesNotContain("90 more counted", html);
            // Right after the page, the batch is taken in and the button is usable again.
            Assert.True(Other(scan).Measured);
            Assert.Equal(10 * Gigabyte, scan.Whole);
            Assert.True(((Button)view.FindName("ExportButton")).IsEnabled);
        });
    }

    [Fact]
    public void A_batch_held_for_a_scan_that_was_replaced_meanwhile_is_dropped()
    {
        MainWindowPagesTests.OnSta(() =>
        {
            MainWindowPagesTests.NewWindow();
            using var folder = new TestFolder();
            var first = FolderScan();
            var view = ViewOf(first);
            using var reached = new ManualResetEventSlim();
            using var go = new ManualResetEventSlim();
            view.ExportFolder = folder.Path;
            view.ExportPause = () =>
            {
                reached.Set();
                go.Wait(TimeSpan.FromSeconds(10));
            };
            var export = view.ExportAsync();
            Assert.True(reached.Wait(TimeSpan.FromSeconds(10)));
            view.OnMeasuredBatch(new[] { NineGigabytes() });

            // Scan again while the page is made: the new scan of the same folder must not take the old batch.
            typeof(DiskAnalyzerView).GetMethod("Clear", Private).Invoke(view, null);
            var second = FolderScan();
            typeof(DiskAnalyzerView).GetField("_scan", Private).SetValue(view, second);
            go.Set();
            MainWindowPagesTests.WaitFor(() => export.IsCompleted);

            Assert.False(Other(first).Measured);
            Assert.False(Other(second).Measured);
            Assert.Equal(Gigabyte, second.Whole);

            // The new scan's own batch still applies.
            view.OnMeasuredBatch(new[] { NineGigabytes() });
            Assert.True(Other(second).Measured);
        });
    }

    [Fact]
    public void A_failed_export_leaves_the_button_usable_and_says_so()
    {
        MainWindowPagesTests.OnSta(() =>
        {
            MainWindowPagesTests.NewWindow();
            using var folder = new TestFolder();
            var scan = FolderScan();
            var view = ViewOf(scan);
            view.ExportFolder = folder.Combine("missing");
            var export = view.ExportAsync();
            MainWindowPagesTests.WaitFor(() => export.IsCompleted);
            Assert.Null(view.LastExport);
            Assert.True(((Button)view.FindName("ExportButton")).IsEnabled);
            Assert.Equal("The page could not be saved to your Downloads folder.", ((TextBlock)view.FindName("Status")).Text);

            // A batch held by the failed export is still taken in.
            view.ExportFolder = folder.Path;
            view.ExportPause = () => throw new IOException("simulated");
            export = view.ExportAsync();
            view.OnMeasuredBatch(new[] { NineGigabytes() });
            MainWindowPagesTests.WaitFor(() => export.IsCompleted);
            Assert.True(((Button)view.FindName("ExportButton")).IsEnabled);
            Assert.True(Other(scan).Measured);
        });
    }

    // --- Helpers ---------------------------------------------------------------------------------------

    private static DiskAnalyzerView ViewOf(DiskScan scan)
    {
        // A saved page is never shown in File Explorer during a test: the test folder is gone a moment later.
        var view = new DiskAnalyzerView { ShowSaved = _ => { } };
        typeof(DiskAnalyzerView).GetField("_scan", Private).SetValue(view, scan);
        typeof(DiskAnalyzerView).GetMethod("Show", Private, null, new[] { typeof(DiskScan) }, null).Invoke(view, new object[] { scan });
        view.Measure(new Size(1200, 700));
        view.Arrange(new Rect(0, 0, 1200, 700));
        view.UpdateLayout();
        return view;
    }

    private static DiskListRow TypeRow(DiskAnalyzerView view, string key)
        => ((IEnumerable<DiskListRow>)((ListBox)view.FindName("TypesList")).ItemsSource).Single(r => (string)r.Key == key);
}

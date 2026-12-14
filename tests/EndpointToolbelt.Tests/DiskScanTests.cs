using EndpointToolbelt.App.Core;
using EndpointToolbelt.App.Ui;
using EndpointToolbelt.Engine.Disk;
using EndpointToolbelt.Platform;
using EndpointToolbelt.Protocol;
using EndpointToolbelt.Service.Configuration;
using EndpointToolbelt.Service.Rules;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using Xunit;

namespace EndpointToolbelt.Tests;

/// <summary>
/// Analyze disk space: the user's own scan, the sizes the service measures for the folders the
/// user may not open, the exported page and the rules for asking the service.
/// </summary>
public class DiskScanTests
{
    /// <summary>A drive in memory. A folder the reader may not list answers AccessDenied.</summary>
    private sealed class FakeDrive : IDiskSource, IMeasureSource
    {
        public readonly Dictionary<string, List<DiskWalkEntry>> Folders = new(StringComparer.OrdinalIgnoreCase);
        public readonly HashSet<string> Denied = new(StringComparer.OrdinalIgnoreCase);
        public readonly HashSet<string> CallerDenied = new(StringComparer.OrdinalIgnoreCase);
        public readonly List<string> Opened = new();
        public readonly List<string> Listed = new();

        /// <summary>Folders that open as a link (a folder swapped for a junction after its parent was listed).</summary>
        public readonly HashSet<string> Links = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>Folders whose own path differs from the name they were opened by (a short name).</summary>
        public readonly Dictionary<string, string> FinalPaths = new(StringComparer.OrdinalIgnoreCase);

        private sealed class Handle : IDisposable
        {
            public string Path;
            public void Dispose() { }
        }

        public FakeDrive Folder(string path, params DiskWalkEntry[] entries)
        {
            Folders[path] = entries.ToList();
            return this;
        }

        public IDisposable OpenRoot(string root, out DiskWalkRefusal refusal)
        {
            refusal = DiskWalkRefusal.None;
            return new Handle { Path = root };
        }

        public IDisposable OpenChild(IDisposable parent, string name, out DiskWalkRefusal refusal)
        {
            var path = Join(((Handle)parent).Path, name);
            lock (Opened) { Opened.Add(path); }
            refusal = Folders.ContainsKey(path) ? DiskWalkRefusal.None : DiskWalkRefusal.NotFound;
            return refusal == DiskWalkRefusal.None ? new Handle { Path = path } : null;
        }

        public List<DiskWalkEntry> List(IDisposable folder, out DiskWalkRefusal refusal)
        {
            var path = ((Handle)folder).Path;
            lock (Listed) { Listed.Add(path); }
            if (Denied.Contains(path))
            {
                refusal = DiskWalkRefusal.AccessDenied;
                return new List<DiskWalkEntry>();
            }
            refusal = DiskWalkRefusal.None;
            return Folders.TryGetValue(path, out var entries) ? entries.ToList() : new List<DiskWalkEntry>();
        }

        public bool CallerMayList(IDisposable folder) => !CallerDenied.Contains(((Handle)folder).Path);

        public bool IsPlainFolder(IDisposable folder) => !Links.Contains(((Handle)folder).Path);

        public string FinalPath(IDisposable folder, string root) =>
            FinalPaths.TryGetValue(((Handle)folder).Path, out var final) ? final : ((Handle)folder).Path;

        public void Dispose() { }

        private static string Join(string folder, string name) => folder.EndsWith("\\", StringComparison.Ordinal) ? folder + name : folder + "\\" + name;
    }

    private static DiskWalkEntry Dir(string name, bool link = false) => new() { Name = name, IsFolder = true, IsLink = link };

    private static DiskWalkEntry File(string name, long allocated, long id = 0) => new() { Name = name, Allocated = allocated, Length = allocated, FileId = id };

    /// <summary>C:\ with Windows, Users (Alice open, Bob another profile), a link and a folder only the service may read.</summary>
    private static FakeDrive Drive()
    {
        var drive = new FakeDrive()
            .Folder(@"C:\", Dir("Windows"), Dir("Users"), Dir("Shortcut", link: true), Dir("Locked"), File("pagefile.sys", 4000, 1))
            .Folder(@"C:\Windows", File("a.dll", 100, 2), File("b.dll", 300, 3), Dir("Temp"))
            .Folder(@"C:\Windows\Temp", File("x.tmp", 50, 4))
            .Folder(@"C:\Users", Dir("Alice"), Dir("Bob"))
            .Folder(@"C:\Users\Alice", File("movie.mp4", 2000, 5), File("zz-hardlink.mp4", 2000, 5))
            .Folder(@"C:\Users\Bob", File("secret.docx", 700, 6), Dir("Private"))
            .Folder(@"C:\Users\Bob\Private", File("diary.txt", 300, 7))
            .Folder(@"C:\Locked", File("data.bin", 900, 8), File("data-link.bin", 900, 8));
        drive.Denied.Add(@"C:\Locked");
        drive.CallerDenied.Add(@"C:\Locked");
        return drive;
    }

    private static HashSet<string> OtherProfiles() => new(StringComparer.OrdinalIgnoreCase) { @"C:\Users\Bob" };

    private static DiskScan Scan(FakeDrive drive) => DiskScan.Read(@"C:\", OtherProfiles(), null, CancellationToken.None, drive);

    /// <summary>The exported page of a scan of the sample drive, for the tests of the frame the pages share.</summary>
    internal static string SamplePage()
    {
        var scan = Scan(Drive());
        scan.DriveTotal = 100000;
        scan.DriveFree = 50000;
        return DiskReport.Build(scan, "Windows (C:)", new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero), "1.2.3");
    }

    [Fact]
    public void The_scan_adds_up_the_folders_and_counts_a_hard_link_once()
    {
        var scan = Scan(Drive());
        var windows = scan.Root.Folders.Single(f => f.Name == "Windows");
        Assert.Equal(450, windows.Allocated);
        Assert.Equal(3, windows.FileCount);
        Assert.Equal(400, windows.OwnFilesAllocated);
        var alice = scan.Root.Folders.Single(f => f.Name == "Users").Folders.Single(f => f.Name == "Alice");
        Assert.Equal(2000, alice.Allocated);
        Assert.Equal(4000 + 450 + 2000, scan.Root.Allocated);
        // The largest folder comes first.
        Assert.Equal("Users", scan.Root.Folders[0].Name);
        Assert.Equal(new[] { "pagefile.sys", "movie.mp4", "b.dll", "a.dll", "x.tmp" }, scan.Largest.Select(f => f.Name).ToArray());
        Assert.Equal(".sys", scan.Types[0].Extension);
    }

    [Fact]
    public void Another_profile_is_closed_without_being_opened_and_a_link_is_not_followed()
    {
        var drive = Drive();
        var scan = Scan(drive);
        Assert.DoesNotContain(@"C:\Users\Bob", drive.Opened, StringComparer.OrdinalIgnoreCase);
        Assert.DoesNotContain(drive.Listed, p => p.StartsWith(@"C:\Users\Bob", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(@"C:\Shortcut", drive.Opened, StringComparer.OrdinalIgnoreCase);
        var bob = scan.AllFolders().Single(f => f.Path == @"C:\Users\Bob");
        Assert.Equal(DiskAccess.Closed, bob.Access);
        Assert.Empty(bob.Folders);
        Assert.False(bob.SizeKnown);
        Assert.Equal(DiskAccess.Link, scan.Root.Folders.Single(f => f.Name == "Shortcut").Access);
        Assert.Equal(1, scan.Links);
        Assert.DoesNotContain(scan.Largest, f => f.Path.StartsWith(@"C:\Users\Bob", StringComparison.OrdinalIgnoreCase) || f.Path.StartsWith(@"C:\Locked", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(new[] { @"C:\Locked", @"C:\Users\Bob" }, scan.Closed.Select(c => c.Path).OrderBy(p => p, StringComparer.Ordinal).ToArray());
    }

    [Fact]
    public void Measured_sizes_go_to_closed_folders_only_and_grow_their_parents()
    {
        var scan = Scan(Drive());
        var before = scan.Root.Allocated;
        var applied = scan.ApplyMeasured(new[]
        {
            new DiskMeasured { Path = @"C:\Users\Bob", Allocated = 1000, Files = 2, Complete = true },
            new DiskMeasured { Path = @"c:\locked", Allocated = 900, Files = 1, Complete = false },
            // Not closed in this scan: ignored.
            new DiskMeasured { Path = @"C:\Windows", Allocated = 99999, Files = 9, Complete = true },
        });
        Assert.Equal(2, applied);
        Assert.Equal(before + 1900, scan.Root.Allocated);
        var users = scan.Root.Folders.Single(f => f.Name == "Users");
        Assert.Equal(3000, users.Allocated);
        var locked = scan.Root.Folders.Single(f => f.Name == "Locked");
        Assert.True(locked.Measured);
        Assert.True(locked.MeasuredInPart);
        Assert.Equal(450, scan.Root.Folders.Single(f => f.Name == "Windows").Allocated);
        // A size comes once.
        Assert.Equal(0, scan.ApplyMeasured(new[] { new DiskMeasured { Path = @"C:\Users\Bob", Allocated = 5, Files = 1, Complete = true } }));
    }

    private static DiskMeasure Measure(FakeDrive drive, params string[] paths)
    {
        var measure = new DiskMeasure(drive, OtherProfiles(), () => false);
        measure.Measure(@"C:\", paths);
        return measure;
    }

    [Fact]
    public void The_service_measures_the_closed_folders_it_is_asked_for_by_name_and_size()
    {
        var drive = Drive();
        // The service may read what the caller may not.
        drive.Denied.Clear();
        var measure = Measure(drive, @"C:\Locked", @"C:\Users\Bob");
        var found = measure.Found.OrderBy(f => f.Path, StringComparer.Ordinal).ToList();
        Assert.Equal(new[] { @"C:\Locked", @"C:\Users\Bob" }, found.Select(f => f.Path).ToArray());
        // Hard links are counted once; the folders inside another profile are summed, never named.
        Assert.Equal(900, found[0].Allocated);
        Assert.Equal(1, found[0].Files);
        Assert.Equal(1000, found[1].Allocated);
        Assert.Equal(2, found[1].Files);
        Assert.DoesNotContain(measure.Found, f => f.Path.Contains("Private"));
        Assert.False(measure.Cut);
        Assert.Equal(0, measure.NotMeasured);
        // Only the folders asked for and the way to them are opened: the drive is not walked.
        Assert.DoesNotContain(drive.Listed, p => p.StartsWith(@"C:\Windows", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void A_folder_the_caller_may_list_gets_no_size()
    {
        var measure = Measure(Drive(), @"C:\Windows", @"C:\Users\Alice");
        Assert.Empty(measure.Found);
        Assert.Equal(2, measure.NotMeasured);
    }

    [Fact]
    public void A_folder_whose_rights_cannot_be_judged_counts_as_closed()
    {
        var drive = Drive();
        drive.CallerDenied.Add(@"C:\Windows");
        var measure = Measure(drive, @"C:\Windows");
        Assert.Contains(measure.Found, f => f.Path == @"C:\Windows" && f.Allocated == 450);
    }

    [Fact]
    public void A_folder_below_a_closed_folder_is_not_measured()
    {
        var drive = Drive();
        drive.Denied.Clear();
        drive.CallerDenied.Add(@"C:\Users\Bob\Private");
        drive.CallerDenied.Add(@"C:\Windows");
        drive.CallerDenied.Add(@"C:\Windows\Temp");
        // Below another profile, and below a folder the caller may not list: the name would be news to the caller.
        var measure = Measure(drive, @"C:\Users\Bob\Private", @"C:\Windows\Temp");
        Assert.Empty(measure.Found);
        Assert.Equal(2, measure.NotMeasured);
    }

    [Fact]
    public void A_caller_who_may_not_list_the_drive_gets_nothing()
    {
        var drive = Drive();
        drive.CallerDenied.Add(@"C:\");
        var measure = Measure(drive, @"C:\Locked");
        Assert.Empty(measure.Found);
        Assert.Equal(1, measure.NotMeasured);
    }

    [Fact]
    public void A_link_a_missing_folder_another_spelling_or_another_drive_is_not_measured()
    {
        var drive = Drive();
        drive.Folders[@"C:\Shortcut"] = new List<DiskWalkEntry> { File("x.bin", 10, 20) };
        drive.Links.Add(@"C:\Shortcut");
        drive.CallerDenied.Add(@"C:\Shortcut");
        drive.FinalPaths[@"C:\Locked"] = @"C:\Locked-long-name";
        var measure = Measure(drive, @"C:\Shortcut", @"C:\Gone", @"C:\Locked", @"D:\Locked", @"C:\Users\..\Locked");
        Assert.Empty(measure.Found);
        Assert.Equal(5, measure.NotMeasured);
        // Every refusal is the same answer: no size, and no reason that tells one from another.
        Assert.DoesNotContain(@"C:\Gone", drive.Listed, StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public void A_hard_link_is_counted_once_across_the_folders_of_one_request()
    {
        var drive = Drive();
        drive.Denied.Clear();
        drive.Folders[@"C:\Users\Bob"].Add(File("same-as-locked.bin", 900, 8));
        var measure = Measure(drive, @"C:\Locked", @"C:\Users\Bob");
        Assert.Equal(900 + 1000, measure.Found.Sum(f => f.Allocated));
    }

    [Fact]
    public void The_measurement_stops_on_its_time_limit_and_says_so()
    {
        var calls = 0;
        var drive = Drive();
        drive.Denied.Clear();
        var measure = new DiskMeasure(drive, OtherProfiles(), () => ++calls > 2);
        measure.Measure(@"C:\", new[] { @"C:\Users\Bob", @"C:\Locked" });
        Assert.True(measure.Cut);
        Assert.True(measure.NotMeasured >= 1);
        Assert.All(measure.Found.Where(f => !f.Complete), f => Assert.True(f.Allocated >= 0));
    }

    [Fact]
    public void A_very_deep_tree_is_read_to_a_fixed_depth_only()
    {
        var drive = new FakeDrive().Folder(@"C:\", Dir("deep"));
        var path = @"C:\deep";
        for (var i = 0; i < 400; i++)
        {
            drive.Folder(path, Dir("d"), File("f.bin", 10, 1000 + i));
            path += @"\d";
        }
        drive.Folder(path);
        var scan = DiskScan.Read(@"C:\", null, null, CancellationToken.None, drive);
        Assert.True(scan.PartialFolders > 0);
        drive.CallerDenied.Add(@"C:\deep");
        var measure = new DiskMeasure(drive, null, () => false);
        measure.Measure(@"C:\", new[] { @"C:\deep" });
        var deep = Assert.Single(measure.Found);
        Assert.False(deep.Complete);
        Assert.True(deep.Allocated < 4000);
    }

    [Theory]
    [InlineData(@"type=smb,connectionString=D:\ProfileStorage\%username%", @"D:\ProfileStorage")]
    [InlineData(@"D:\CloudCache", @"D:\CloudCache")]
    [InlineData(@"type=azure,connectionString=""|fslogix/x|"";type=smb,connectionString=""D:\Profile Storage"",name=""Local""", @"D:\Profile Storage")]
    [InlineData(@"type=smb,connectionString=D:\Storage;type=azure,connectionString=""AccountName=test;EndpointSuffix=example.invalid""", @"D:\Storage")]
    [InlineData(@"connectionString=""|fslogix/x|""", null)]
    public void Configured_profile_storage_is_closed(string value, string expected)
    {
        var roots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        DiskScopes.AddStorageRoots(roots, value);
        if (expected == null) { Assert.Empty(roots); }
        else { Assert.Equal(expected, Assert.Single(roots)); }
    }

    [Theory]
    [InlineData(0, "0 bytes")]
    [InlineData(1, "1 byte")]
    [InlineData(1536, "1.5 KB")]
    [InlineData(19756849561L, "18.4 GB")]
    [InlineData(254476812288L, "237 GB")]
    public void Sizes_read_as_in_File_Explorer(long bytes, string text) => Assert.Equal(text, DiskSize.Text(bytes));

    [Fact]
    public void The_exported_page_has_no_script_and_encodes_every_name()
    {
        var drive = Drive();
        drive.Folders[@"C:\"].Add(Dir("<b>odd & \"named\""));
        drive.Folders[@"C:\<b>odd & ""named"""] = new List<DiskWalkEntry> { File("<img src=x>.txt", 10, 9) };
        var scan = Scan(drive);
        scan.DriveTotal = 100000;
        scan.DriveFree = 50000;
        scan.ApplyMeasured(new[] { new DiskMeasured { Path = @"C:\Users\Bob", Allocated = 1000, Files = 2, Complete = true } });
        var html = DiskReport.Build(scan, "Windows (C:)", new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero), "1.2.3");
        Assert.DoesNotContain("<script", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<b>odd", html);
        Assert.DoesNotContain("<img", html);
        Assert.Contains("&lt;b&gt;odd &amp;", html);
        Assert.Contains("Content-Security-Policy", html);
        Assert.Contains("Bob", html);
        Assert.DoesNotContain("secret.docx", html);
        Assert.DoesNotContain("Private", html);
    }

    [Fact]
    public void A_folder_scan_reads_that_folder_only_and_measures_against_its_own_size()
    {
        var drive = Drive();
        var scan = DiskScan.Read(@"C:\Users", OtherProfiles(), null, CancellationToken.None, drive);
        scan.DriveTotal = 100000;
        scan.DriveFree = 50000;
        Assert.True(scan.IsFolder);
        Assert.Equal(2000, scan.Root.Allocated);
        Assert.Equal(2000, scan.Whole);
        Assert.Equal(0, scan.NotReached);
        Assert.DoesNotContain(drive.Listed, p => p.StartsWith(@"C:\Windows", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(drive.Listed, p => p.StartsWith(@"C:\Users\Bob", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(new[] { @"C:\Users\Bob" }, scan.Closed.Select(c => c.Path).ToArray());
        var html = DiskReport.Build(scan, @"C:\Users", new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero), "1.2.3");
        Assert.Contains("Largest in this folder", html);
        Assert.Contains(@"Only C:\Users was scanned", html);
        Assert.DoesNotContain("secret.docx", html);
    }

    [Fact]
    public void A_wide_and_deep_tree_adds_up_the_same_with_many_readers_as_with_one()
    {
        var drive = new FakeDrive();
        var top = new List<DiskWalkEntry>();
        var id = 1L;
        for (var i = 0; i < 40; i++)
        {
            top.Add(Dir("f" + i));
            var path = @"C:\f" + i;
            for (var depth = 0; depth < 6; depth++)
            {
                drive.Folder(path, File("a" + depth + ".bin", 10 + i, id++), File("b.bin", 5, id++), Dir("d"));
                path += @"\d";
            }
            drive.Folder(path, File("last.bin", 1, id++));
        }
        drive.Folder(@"C:\", top.ToArray());
        var parallel = DiskScan.Read(@"C:\", null, null, CancellationToken.None, drive, parallel: true);
        var single = DiskScan.Read(@"C:\", null, null, CancellationToken.None, drive, parallel: false);
        Assert.Equal(single.Root.Allocated, parallel.Root.Allocated);
        Assert.Equal(single.Files, parallel.Files);
        Assert.Equal(single.FolderCount, parallel.FolderCount);
        Assert.Equal(1 + 40 * 7, parallel.FolderCount);
        Assert.Equal(single.Root.Folders.Select(f => f.Allocated), parallel.Root.Folders.Select(f => f.Allocated));
        Assert.Equal("f39", parallel.Root.Folders[0].Name);
    }

    [Fact]
    public void The_treemap_fills_its_area_in_proportion()
    {
        var sizes = new List<double> { 60, 25, 10, 5 };
        var rects = Treemap.Layout(sizes, new Rect(0, 0, 200, 100));
        Assert.Equal(4, rects.Count);
        for (var i = 0; i < sizes.Count; i++)
        {
            Assert.Equal(sizes[i] / 100 * 20000, rects[i].Width * rects[i].Height, 3);
            Assert.True(rects[i].Left >= -0.001 && rects[i].Right <= 200.001 && rects[i].Top >= -0.001 && rects[i].Bottom <= 100.001);
        }
    }

    private static PolicyDecision Ask(CallerContext caller, string drive, ToolbeltAction action = ToolbeltAction.MeasureDiskSpace, List<string> paths = null) =>
        RequestPolicy.EvaluateRunAction(new Request { Type = RequestType.RunAction, Action = action, Drive = drive, ClosedPaths = paths ?? (action == ToolbeltAction.MeasureDiskSpace ? new List<string> { @"C:\Locked" } : null) },
            caller, 0, new ServiceConfig(), null, new RateLimiter(TimeSpan.FromHours(1)));

    private static CallerContext User() => new("S-1-5-21-1-2-3-1001", 1, "user") { Groups = new[] { "S-1-5-32-545:7" } };

    [Fact]
    public void Only_the_users_own_app_may_ask_for_one_drive_letter()
    {
        Assert.True(Ask(User(), "C").IsAccepted);
        Assert.Equal(ResultCode.InvalidRequest, Ask(User(), null).Result);
        Assert.Equal(ResultCode.InvalidRequest, Ask(User(), "C:").Result);
        Assert.Equal(ResultCode.InvalidRequest, Ask(User(), @"C:\Users").Result);
        Assert.Equal(ResultCode.InvalidRequest, Ask(User(), "1").Result);
        // Another action takes no drive and no folders.
        Assert.Equal(ResultCode.InvalidRequest, Ask(User(), "C", ToolbeltAction.CheckWindowsUpdate).Result);
        Assert.Equal(ResultCode.InvalidRequest, Ask(User(), null, ToolbeltAction.CheckWindowsUpdate, new List<string> { @"C:\Locked" }).Result);
        Assert.Equal(ResultCode.InvalidRequest, RequestPolicy.EvaluateRunAction(new Request { Type = RequestType.RunAction, Action = ToolbeltAction.CheckWindowsUpdate, Light = true },
            User(), 0, new ServiceConfig(), null, new RateLimiter(TimeSpan.FromHours(1))).Result);
        // No groups, a restricted token or the trusted service caller: refused.
        Assert.False(Ask(new CallerContext("S-1-5-21-1-2-3-1001", 1, "user"), "C").IsAccepted);
        var restricted = User();
        restricted.RestrictedToken = true;
        Assert.False(Ask(restricted, "C").IsAccepted);
        var trusted = new CallerContext("S-1-5-18", 0, "service", "S-1-5-21-1-2-3-1001", true) { Groups = new[] { "S-1-5-32-544:15" } };
        Assert.False(Ask(trusted, "C").IsAccepted);
    }

    [Theory]
    [InlineData(@"Locked")]
    [InlineData(@"\Locked")]
    [InlineData(@"C:Locked")]
    [InlineData(@"C:\")]
    [InlineData(@"D:\Locked")]
    [InlineData(@"C:\Users\..\Locked")]
    [InlineData(@"C:\Users\.\Bob")]
    [InlineData(@"C:\Users\Bob\")]
    [InlineData(@"C:\Users\\Bob")]
    [InlineData(@"C:/Users/Bob")]
    [InlineData(@"\\?\C:\Locked")]
    [InlineData(@"C:\Locked:stream")]
    [InlineData(@"C:\Lock*")]
    [InlineData("C:" + @"\Lo" + "\u0001cked")]
    [InlineData(null)]
    public void A_folder_to_measure_is_a_plain_full_path_on_the_chosen_drive(string path)
    {
        Assert.False(MeasurePaths.IsValid("C", path));
        Assert.Equal(ResultCode.InvalidRequest, Ask(User(), "C", paths: new List<string> { path }).Result);
    }

    [Fact]
    public void The_folders_of_a_request_are_named_once_and_within_limits()
    {
        Assert.True(MeasurePaths.IsValid("c", @"C:\Users\Bob"));
        Assert.True(MeasurePaths.IsValid("C", @"C:\Program Files\.hidden\a..b"));
        // A drive-only request measures nothing: the folders must be named.
        Assert.Equal(ResultCode.InvalidRequest, Ask(User(), "C", paths: new List<string>()).Result);
        Assert.Equal(ResultCode.InvalidRequest, RequestPolicy.EvaluateRunAction(new Request { Type = RequestType.RunAction, Action = ToolbeltAction.MeasureDiskSpace, Drive = "C" },
            User(), 0, new ServiceConfig(), null, new RateLimiter(TimeSpan.FromHours(1))).Result);
        Assert.Equal(ResultCode.InvalidRequest, Ask(User(), "C", paths: new List<string> { @"C:\Locked", @"c:\locked" }).Result);
        var many = Enumerable.Range(0, MeasurePaths.MaxPerRequest + 1).Select(i => @"C:\f" + i).ToList();
        Assert.Equal(ResultCode.InvalidRequest, Ask(User(), "C", paths: many).Result);
        Assert.True(Ask(User(), "C", paths: many.Take(MeasurePaths.MaxPerRequest).ToList()).IsAccepted);
        Assert.False(MeasurePaths.IsValid("C", @"C:\" + new string('a', MeasurePaths.MaxPathChars)));
    }

    [Fact]
    public void One_user_cannot_keep_the_service_busy_measuring()
    {
        var readOnly = new RateLimiter(TimeSpan.FromHours(1));
        PolicyDecision Measure(CallerContext caller, int folders = 1, ToolbeltAction action = ToolbeltAction.MeasureDiskSpace) =>
            RequestPolicy.EvaluateRunAction(new Request
            {
                Type = RequestType.RunAction, Action = action, Drive = action == ToolbeltAction.MeasureDiskSpace ? "C" : null,
                ClosedPaths = action == ToolbeltAction.MeasureDiskSpace ? Enumerable.Range(0, folders).Select(i => @"C:\f" + i).ToList() : null,
            }, caller, 0, new ServiceConfig(), null, new RateLimiter(TimeSpan.FromHours(1)), readOnlyLimiter: readOnly);
        // The batches of one measurement are many requests, and they leave the other read-only checks alone.
        for (var i = 0; i < RequestPolicy.MeasureDiskRequestsPerHour; i++) { Assert.True(Measure(User()).IsAccepted); }
        Assert.Equal(ResultCode.RateLimited, Measure(User()).Result);
        Assert.True(Measure(User(), action: ToolbeltAction.CheckDefenderBlocks).IsAccepted);
        // The folders are counted over all requests of the hour.
        var other = new CallerContext("S-1-5-21-1-2-3-1002", 2, "other") { Groups = new[] { "S-1-5-32-545:7" } };
        var asked = 0;
        while (asked + MeasurePaths.MaxPerRequest <= RequestPolicy.MeasureDiskFoldersPerHour)
        {
            Assert.True(Measure(other, MeasurePaths.MaxPerRequest).IsAccepted);
            asked += MeasurePaths.MaxPerRequest;
        }
        Assert.Equal(ResultCode.RateLimited, Measure(other, MeasurePaths.MaxPerRequest).Result);
        // Another user is not held back by it.
        var third = new CallerContext("S-1-5-21-1-2-3-1003", 3, "third") { Groups = new[] { "S-1-5-32-545:7" } };
        Assert.True(Measure(third, MeasurePaths.MaxPerRequest).IsAccepted);
    }

    [Fact]
    public void A_rate_limit_hit_of_several_counts_all_or_nothing()
    {
        var limiter = new RateLimiter(TimeSpan.FromHours(1));
        Assert.True(limiter.TryAcquire("k", 10, 6));
        Assert.False(limiter.TryAcquire("k", 10, 5));
        Assert.True(limiter.TryAcquire("k", 10, 4));
        Assert.False(limiter.TryAcquire("k", 10));
    }

    [Fact]
    public void A_measurement_counts_its_request_and_its_folders_together_or_not_at_all()
    {
        var limiter = new RateLimiter(TimeSpan.FromHours(1));
        PolicyDecision Measure(int folders) => RequestPolicy.EvaluateRunAction(new Request
        {
            Type = RequestType.RunAction, Action = ToolbeltAction.MeasureDiskSpace, Drive = "C",
            ClosedPaths = Enumerable.Range(0, folders).Select(i => @"C:\f" + i).ToList(),
        }, User(), 0, new ServiceConfig(), null, new RateLimiter(TimeSpan.FromHours(1)), readOnlyLimiter: limiter);
        var key = User().Sid + "|disk-folders";
        Assert.True(limiter.TryAcquire(key, RequestPolicy.MeasureDiskFoldersPerHour, RequestPolicy.MeasureDiskFoldersPerHour - 10));
        // Too many folders: refused, and the request is not counted either.
        Assert.Equal(ResultCode.RateLimited, Measure(11).Result);
        Assert.Equal(0, limiter.Used(User().Sid + "|disk"));
        Assert.True(Measure(10).IsAccepted);
        Assert.Equal(1, limiter.Used(User().Sid + "|disk"));
        Assert.Equal(RequestPolicy.MeasureDiskFoldersPerHour, limiter.Used(key));
    }

    [Fact]
    public void A_whole_measurement_of_2000_folders_and_one_more_fit_in_the_hourly_limits()
    {
        var batches = 2 * (int)Math.Ceiling(2000.0 / DiskMeasureClient.BatchSize);
        Assert.True(batches <= RequestPolicy.MeasureDiskRequestsPerHour);
        Assert.True(2 * 2000 <= RequestPolicy.MeasureDiskFoldersPerHour);
        Assert.True(DiskMeasureClient.BatchSize <= MeasurePaths.MaxPerRequest);
        // Fifty long paths still fit in one request.
        var longPaths = Enumerable.Range(0, DiskMeasureClient.BatchSize).Select(i => @"C:\" + new string('x', 200) + "\\" + new string('y', 30) + i).ToList();
        Assert.Single(DiskMeasureClient.Batches("C", longPaths));
    }

    [Fact]
    public void A_caller_who_used_up_the_hours_measuring_time_is_refused_until_it_frees()
    {
        var now = new DateTime(2026, 12, 4, 10, 0, 0, DateTimeKind.Utc);
        var limiter = new RateLimiter(TimeSpan.FromHours(1), () => now);
        PolicyDecision Measure(CallerContext caller) => RequestPolicy.EvaluateRunAction(new Request
        {
            Type = RequestType.RunAction, Action = ToolbeltAction.MeasureDiskSpace, Drive = "C", ClosedPaths = new List<string> { @"C:\f" },
        }, caller, 0, new ServiceConfig(), null, new RateLimiter(TimeSpan.FromHours(1)), readOnlyLimiter: limiter);
        Assert.Equal(1, RequestPolicy.MeasureDiskTimeSteps(TimeSpan.FromSeconds(1)));
        Assert.Equal(60, RequestPolicy.MeasureDiskTimeSteps(TimeSpan.FromMinutes(10)));
        Assert.Equal(61, RequestPolicy.MeasureDiskTimeSteps(TimeSpan.FromMinutes(10) + TimeSpan.FromSeconds(1)));

        // Two runs of ten minutes: the second one uses up the hour.
        limiter.Record(RequestPolicy.MeasureDiskTimeKey(User().Sid), RequestPolicy.MeasureDiskTimeSteps(TimeSpan.FromMinutes(10)));
        Assert.True(Measure(User()).IsAccepted);
        limiter.Record(RequestPolicy.MeasureDiskTimeKey(User().Sid), RequestPolicy.MeasureDiskTimeSteps(TimeSpan.FromMinutes(10)));
        Assert.Equal(ResultCode.RateLimited, Measure(User()).Result);
        var other = new CallerContext("S-1-5-21-1-2-3-1002", 2, "other") { Groups = new[] { "S-1-5-32-545:7" } };
        Assert.True(Measure(other).IsAccepted);
        now = now.AddHours(1);
        Assert.True(Measure(User()).IsAccepted);
    }

    [Fact]
    public void The_service_counts_the_time_each_measurement_took()
    {
        using var folder = new TestFolder();
        var engine = folder.Combine("engine");
        Directory.CreateDirectory(engine);
        System.IO.File.WriteAllText(Path.Combine(Path.GetDirectoryName(engine), EndpointToolbelt.ProductInfo.EngineExecutable), "test");
        var paths = new EndpointToolbelt.Service.ServicePaths(folder.Combine("work"), engine);
        Directory.CreateDirectory(paths.WorkFolder);
        var log = new NullLog();
        var limiter = new RateLimiter(TimeSpan.FromHours(1));
        var runner = new FakeRunner { Behaviour = (_, _, _) => new EndpointToolbelt.Service.Engine.EngineRunResult { Outcome = EndpointToolbelt.Service.Engine.EngineOutcome.Exited, ExitCode = 0 } };
        var coordinator = new EndpointToolbelt.Service.ActionCoordinator(paths, runner, new EndpointToolbelt.Service.State.ResultStore(paths.ResultsFolder), log, log,
            () => new ServiceConfig(), new RateLimiter(TimeSpan.FromHours(1)), "1.0.0", () => folder.Combine("logs"), _ => null, () => "run00001", readOnlyLimiter: limiter);
        coordinator.RunAction(new Request { Type = RequestType.RunAction, Action = ToolbeltAction.MeasureDiskSpace, Drive = "C", ClosedPaths = new List<string> { @"C:\Locked" } },
            User(), 0, new CollectingSink());
        Assert.Equal(1, limiter.Used(RequestPolicy.MeasureDiskTimeKey(User().Sid)));
        // Another action is not counted as measuring time.
        coordinator.RunAction(new Request { Type = RequestType.RunAction, Action = ToolbeltAction.CheckDefenderBlocks }, User(), 0, new CollectingSink());
        Assert.Equal(1, limiter.Used(RequestPolicy.MeasureDiskTimeKey(User().Sid)));
    }

    /// <summary>An engine action that only keeps the run it was given.</summary>
    private sealed class KeepRun : EndpointToolbelt.Engine.IActionHandler
    {
        public EndpointToolbelt.Engine.RunContext Run { get; private set; }

        int? EndpointToolbelt.Engine.IActionHandler.Run(EndpointToolbelt.Engine.RunContext run)
        {
            Run = run;
            return 0;
        }
    }

    [Fact]
    public void The_folders_and_the_background_flag_the_service_writes_are_what_the_engine_reads()
    {
        using var folder = new TestFolder();
        var engine = folder.Combine("engine");
        Directory.CreateDirectory(engine);
        System.IO.File.WriteAllText(Path.Combine(Path.GetDirectoryName(engine), EndpointToolbelt.ProductInfo.EngineExecutable), "test");
        var paths = new EndpointToolbelt.Service.ServicePaths(folder.Combine("work"), engine);
        Directory.CreateDirectory(paths.WorkFolder);
        var log = new NullLog();
        var h = new EngineHarness();
        var keep = new KeepRun();
        var handlers = new Dictionary<string, EndpointToolbelt.Engine.IActionHandler>(StringComparer.Ordinal) { [nameof(ToolbeltAction.MeasureDiskSpace)] = keep };
        var runner = new FakeRunner
        {
            // The engine reads the very file the service wrote, as it does when the service starts it.
            Behaviour = (start, _, _) =>
            {
                EndpointToolbelt.Engine.RunFrame.Run(nameof(ToolbeltAction.MeasureDiskSpace), start.Arguments[start.Arguments.IndexOf("-RequestFile") + 1], handlers, h.Services);
                return new EndpointToolbelt.Service.Engine.EngineRunResult { Outcome = EndpointToolbelt.Service.Engine.EngineOutcome.Exited, ExitCode = 0 };
            },
        };
        var coordinator = new EndpointToolbelt.Service.ActionCoordinator(paths, runner, new EndpointToolbelt.Service.State.ResultStore(paths.ResultsFolder), log, log,
            () => new ServiceConfig(), new RateLimiter(TimeSpan.FromHours(1)), "1.0.0", () => folder.Combine("logs"), _ => null, () => "run00001");
        var named = new List<string> { @"C:\Locked", @"C:\Users\Bob", @"C:\Program Files\Contoso\Data" };
        coordinator.RunAction(new Request { Type = RequestType.RunAction, Action = ToolbeltAction.MeasureDiskSpace, Drive = "c", ClosedPaths = named, Light = true },
            User(), 0, new CollectingSink());
        Assert.NotNull(keep.Run);
        Assert.Equal(named, keep.Run.ClosedPaths);
        Assert.True(keep.Run.Light);
        Assert.Equal("C", keep.Run.Drive);

        // Without the background flag the engine reads it as off.
        coordinator.RunAction(new Request { Type = RequestType.RunAction, Action = ToolbeltAction.MeasureDiskSpace, Drive = "C", ClosedPaths = named },
            User(), 0, new CollectingSink());
        Assert.False(keep.Run.Light);
    }

    [Fact]
    public void Measured_sizes_arriving_in_batches_reorder_only_the_folders_that_grew_and_a_repeat_changes_nothing()
    {
        var scan = Scan(Drive());
        var users = scan.Root.Folders.Single(f => f.Name == "Users");
        var bob = new DiskMeasured { Path = @"C:\Users\Bob", Allocated = 9000, Files = 2, Complete = true };
        Assert.Equal(1, scan.ApplyMeasured(new[] { bob }));
        Assert.Equal("Bob", users.Folders[0].Name);
        Assert.Equal("Users", scan.Root.Folders[0].Name);
        var total = scan.Root.Allocated;
        Assert.Equal(1, scan.ApplyMeasured(new[] { new DiskMeasured { Path = @"c:\locked", Allocated = 50, Files = 1, Complete = true } }));
        Assert.Equal(total + 50, scan.Root.Allocated);
        // The final answer holds every size again: nothing is counted twice.
        Assert.Equal(0, scan.ApplyMeasured(new[] { bob, new DiskMeasured { Path = @"C:\Locked", Allocated = 50, Files = 1, Complete = true } }));
        Assert.Equal(total + 50, scan.Root.Allocated);
    }

    private sealed class FakeGateway : IServiceGateway
    {
        public readonly List<(List<string> Paths, bool Light)> Asked = new();
        public Func<int, RunOutcome> Answer;

        public StatusInfo GetStatus() => throw new NotSupportedException();
        public RunOutcome GetLastResult(out ReceivedFile file, string runId = null) { file = null; return null; }
        public void ReportEvent(int eventId, string text) { }
        public bool CancelRun(ToolbeltAction action, string runId = null) => false;

        public RunOutcome Run(ToolbeltAction action, bool confirmed, int confirmedOtherSessions, Action<EngineRecord> onRecord, out ReceivedFile file, Action<string> onAccepted = null,
            int interfaceIndex = 0, string drive = null, IReadOnlyList<string> closedPaths = null, bool light = false)
        {
            file = null;
            Asked.Add((closedPaths.ToList(), light));
            if (Answer != null) { return Answer(Asked.Count); }
            var outcome = new RunOutcome { Action = action, Result = ResultCode.Completed, ExitCode = EngineExitCode.Success };
            foreach (var path in closedPaths)
            {
                outcome.Records.Add(EngineRecord.Parse("{\"type\":\"disk-closed\",\"path\":" + Json(path) + ",\"bytes\":10,\"files\":1,\"complete\":true}"));
            }
            return outcome;
        }

        private static string Json(string text) => "\"" + text.Replace("\\", "\\\\") + "\"";
    }

    private sealed class Collect : IProgress<DiskMeasureBatch>
    {
        public readonly List<DiskMeasureBatch> Batches = new();
        public void Report(DiskMeasureBatch value) => Batches.Add(value);
    }

    [Fact]
    public void The_app_measures_in_batches_reports_each_and_reads_the_light_switch_before_each()
    {
        var gateway = new FakeGateway();
        var paths = Enumerable.Range(0, DiskMeasureClient.BatchSize * 2 + 3).Select(i => @"C:\f" + i).ToList();
        paths.Add(@"D:\elsewhere");
        paths.Add(@"C:\f0");
        var light = false;
        var progress = new Collect();
        var measured = DiskMeasureClient.Ask(gateway, @"C:\", paths, () => { var now = light; light = true; return now; }, progress, CancellationToken.None, out var note);
        Assert.Null(note);
        Assert.Equal(3, gateway.Asked.Count);
        Assert.Equal(new[] { DiskMeasureClient.BatchSize, DiskMeasureClient.BatchSize, 3 }, gateway.Asked.Select(a => a.Paths.Count).ToArray());
        Assert.Equal(new[] { false, true, true }, gateway.Asked.Select(a => a.Light).ToArray());
        Assert.Equal(DiskMeasureClient.BatchSize * 2 + 3, measured.Count);
        Assert.Equal(3, progress.Batches.Count);
        Assert.Equal(progress.Batches.Last().Total, progress.Batches.Last().Done);
        Assert.All(gateway.Asked, a => Assert.True(a.Paths.Count <= MeasurePaths.MaxPerRequest));
    }

    [Fact]
    public void A_refused_batch_or_a_stop_ends_the_measurement()
    {
        var paths = Enumerable.Range(0, DiskMeasureClient.BatchSize * 3).Select(i => @"C:\f" + i).ToList();
        var refused = new FakeGateway { Answer = n => new RunOutcome { Result = n == 2 ? ResultCode.RateLimited : ResultCode.Completed, ExitCode = EngineExitCode.Success } };
        DiskMeasureClient.Ask(refused, "C", paths, null, null, CancellationToken.None, out var note);
        Assert.Equal(2, refused.Asked.Count);
        Assert.Equal("the measuring limit for this hour is used up", note);

        using var stop = new CancellationTokenSource();
        var stopped = new FakeGateway();
        DiskMeasureClient.Ask(stopped, "C", paths, null, new StopAfterFirst(stop), stop.Token, out note);
        Assert.Single(stopped.Asked);
        Assert.Equal("the measurement was stopped", note);
    }

    private sealed class StopAfterFirst : IProgress<DiskMeasureBatch>
    {
        private readonly CancellationTokenSource _stop;
        public StopAfterFirst(CancellationTokenSource stop) => _stop = stop;
        public void Report(DiskMeasureBatch value) => _stop.Cancel();
    }

    [Fact]
    public void The_app_asks_for_the_closed_folders_in_the_largest_parents_first()
    {
        var scan = Scan(Drive());
        var paths = DiskMeasureClient.PathsToMeasure(scan.Closed);
        // Locked lies in the drive's root, which holds more than Users, Bob's parent.
        Assert.Equal(new[] { @"C:\Locked", @"C:\Users\Bob" }, paths.ToArray());
        scan.ApplyMeasured(new[] { new DiskMeasured { Path = @"C:\Locked", Allocated = 1, Files = 1, Complete = true } });
        Assert.Equal(new[] { @"C:\Users\Bob" }, DiskMeasureClient.PathsToMeasure(scan.Closed).ToArray());
    }

    private static string MeasureRequest(string paths, bool light) =>
        "{\"contractVersion\":1,\"runId\":\"r1\",\"action\":\"MeasureDiskSpace\",\"config\":{},\"callerSid\":\"S-1-5-21-1-2-3-1001\",\"drive\":\"C\"," +
        "\"callerGroups\":[\"S-1-5-32-545:7\"]," + (paths == null ? "" : "\"closedPaths\":" + paths + ",") + "\"light\":" + (light ? "true" : "false") + "}";

    [Fact]
    public void The_engine_measures_only_the_named_folders_at_lower_priority_and_refuses_a_bad_list()
    {
        using var folder = new TestFolder();
        var h = new EngineHarness();
        var drive = Drive();
        drive.Denied.Clear();
        bool? background = null;
        var handler = new EndpointToolbelt.Engine.Actions.MeasureDiskSpaceHandler
        {
            CreateSource = _ => drive,
            IsFixedDrive = _ => true,
            ClosedFor = _ => OtherProfiles(),
            LowerPriority = b => background = b,
        };
        var handlers = new Dictionary<string, EndpointToolbelt.Engine.IActionHandler>(StringComparer.Ordinal) { [nameof(ToolbeltAction.MeasureDiskSpace)] = handler };

        var file = EngineHarness.WriteRequest(folder, "req.json", MeasureRequest(@"[""C:\\Locked"",""C:\\Windows""]", light: true));
        EndpointToolbelt.Engine.RunFrame.Run(nameof(ToolbeltAction.MeasureDiskSpace), file, handlers, h.Services);
        Assert.True(background);
        Assert.Equal(new[] { @"C:\Locked" }, h.Records("disk-closed").Select(r => r.Str("path")).ToArray());
        Assert.Equal("1", h.Records("disk-measure").Single().Str("notMeasured"));

        // A list the policy would refuse, or none at all (the request of an older app), reads nothing.
        foreach (var paths in new[] { @"[""D:\\Locked""]", @"[""C:\\Locked"",""C:\\Locked""]", "[]", null })
        {
            h.Lines.Clear();
            background = null;
            drive.Listed.Clear();
            file = EngineHarness.WriteRequest(folder, "req.json", MeasureRequest(paths, light: false));
            EndpointToolbelt.Engine.RunFrame.Run(nameof(ToolbeltAction.MeasureDiskSpace), file, handlers, h.Services);
            Assert.Null(background);
            Assert.Empty(h.Records("disk-closed"));
            Assert.Empty(drive.Listed);
            Assert.Single(h.Findings("DISKMEASURE-NO-PATHS"));
        }
    }

    [Fact]
    public void Without_the_list_of_other_users_folders_the_engine_measures_nothing_and_says_why()
    {
        using var folder = new TestFolder();
        var h = new EngineHarness();
        var drive = Drive();
        drive.Denied.Clear();
        bool? background = null;
        var sourceMade = false;
        var handler = new EndpointToolbelt.Engine.Actions.MeasureDiskSpaceHandler
        {
            CreateSource = _ => { sourceMade = true; return drive; },
            IsFixedDrive = _ => true,
            ClosedFor = _ => throw new DiskScopesUnreadableException(new System.Security.SecurityException("refused")),
            LowerPriority = b => background = b,
        };
        var handlers = new Dictionary<string, EndpointToolbelt.Engine.IActionHandler>(StringComparer.Ordinal) { [nameof(ToolbeltAction.MeasureDiskSpace)] = handler };

        var file = EngineHarness.WriteRequest(folder, "req.json", MeasureRequest(@"[""C:\\Locked""]", light: false));
        EndpointToolbelt.Engine.RunFrame.Run(nameof(ToolbeltAction.MeasureDiskSpace), file, handlers, h.Services);

        Assert.Single(h.Findings("DISKMEASURE-NO-SCOPES"));
        Assert.False(sourceMade);
        Assert.Null(background);
        Assert.Empty(drive.Listed);
        Assert.Empty(h.Records("disk-closed"));
    }

    [Fact]
    public void The_service_passes_the_checked_folders_and_the_background_flag_to_the_engine()
    {
        using var folder = new TestFolder();
        var engine = folder.Combine("engine");
        Directory.CreateDirectory(engine);
        System.IO.File.WriteAllText(Path.Combine(Path.GetDirectoryName(engine), EndpointToolbelt.ProductInfo.EngineExecutable), "test");
        var paths = new EndpointToolbelt.Service.ServicePaths(folder.Combine("work"), engine);
        Directory.CreateDirectory(paths.WorkFolder);
        var log = new NullLog();
        var runner = new FakeRunner();
        var coordinator = new EndpointToolbelt.Service.ActionCoordinator(paths, runner, new EndpointToolbelt.Service.State.ResultStore(paths.ResultsFolder), log, log,
            () => new ServiceConfig(), new RateLimiter(TimeSpan.FromHours(1)), "1.0.0", () => folder.Combine("logs"), _ => null, () => "run00001");
        EndpointToolbelt.Service.Engine.EngineRequest seen = null;
        runner.Behaviour = (start, _, _) =>
        {
            seen = FakeRunner.ReadRequest(start);
            return new EndpointToolbelt.Service.Engine.EngineRunResult { Outcome = EndpointToolbelt.Service.Engine.EngineOutcome.Exited, ExitCode = 0 };
        };
        var request = new Request
        {
            Type = RequestType.RunAction, Action = ToolbeltAction.MeasureDiskSpace, Drive = "c",
            ClosedPaths = new List<string> { @"C:\Locked", @"C:\Users\Bob" }, Light = true,
        };
        coordinator.RunAction(request, User(), 0, new CollectingSink());
        Assert.NotNull(seen);
        Assert.Equal("C", seen.Drive);
        Assert.Equal(new[] { @"C:\Locked", @"C:\Users\Bob" }, seen.ClosedPaths.ToArray());
        Assert.True(seen.Light);

        // Another action carries neither.
        seen = null;
        coordinator.RunAction(new Request { Type = RequestType.RunAction, Action = ToolbeltAction.CheckDefenderBlocks }, User(), 0, new CollectingSink());
        Assert.NotNull(seen);
        Assert.Null(seen.ClosedPaths);
        Assert.False(seen.Light);
    }

    [Fact]
    public void A_measurement_returns_no_more_folder_records_than_the_service_keeps()
    {
        Assert.True(EndpointToolbelt.Engine.Actions.MeasureDiskSpaceHandler.RecordBudgetChars < EndpointToolbelt.Service.ActionCoordinator.MaxStoredRecordChars - EndpointToolbelt.Service.ActionCoordinator.ClosingRecordReserveChars - 16 * 1024);
    }
}

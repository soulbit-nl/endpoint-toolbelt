using EndpointToolbelt.App.Core;
using EndpointToolbelt.Engine.Disk;
using EndpointToolbelt.Platform;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using Xunit;

namespace EndpointToolbelt.Tests;

/// <summary>
/// The closed folders of Analyze disk space that come from the FSLogix settings: every local
/// folder a setting names (container storage, the Cloud Cache's local cache, write cache and proxy
/// folders) is shown by its name and size only, and no file name from inside one reaches the
/// scan's result, the view or the exported page. All settings and folders here are made up.
/// </summary>
public class DiskScopesTests
{
    private const string Profiles = @"SOFTWARE\FSLogix\Profiles";
    private const string Odfc = @"SOFTWARE\Policies\FSLogix\ODFC";
    private const string CacheService = @"SYSTEM\CurrentControlSet\Services\frxccd\Parameters";
    private const string CacheProxyService = @"SYSTEM\CurrentControlSet\Services\frxccds\Parameters";
    private const string Logging = @"SOFTWARE\FSLogix\Logging";

    /// <summary>Settings in memory, by key and value name, as the registry would give them unexpanded.</summary>
    private sealed class Settings
    {
        private readonly Dictionary<string, object> _values = new(StringComparer.OrdinalIgnoreCase);

        public Settings Set(string key, string name, object value)
        {
            _values[key + "|" + name] = value;
            return this;
        }

        public object Read(string key, string name) => _values.TryGetValue(key + "|" + name, out var value) ? value : null;

        public HashSet<string> Roots()
        {
            var roots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            DiskScopes.AddStorageSettings(roots, Read);
            return roots;
        }
    }

    [Theory]
    [InlineData(CacheService, "CacheDirectory", @"D:\ContosoFslCache", @"D:\ContosoFslCache")]
    [InlineData(CacheService, "CacheDirectory", @"D:\ContosoFslCache\", @"D:\ContosoFslCache")]
    [InlineData(CacheProxyService, "ProxyDirectory", @"E:\Contoso\Proxy", @"E:\Contoso\Proxy")]
    [InlineData(CacheProxyService, "WriteCacheDirectory", @"E:\Contoso\WriteCache\", @"E:\Contoso\WriteCache")]
    [InlineData(Profiles, "CacheDirectory", @"D:\ContosoFslCache", @"D:\ContosoFslCache")]
    [InlineData(Profiles, "DiffDiskParentFolderPath", @"D:\ContosoDiff", @"D:\ContosoDiff")]
    [InlineData(Logging, "LogDir", @"D:\ContosoFslLogs\", @"D:\ContosoFslLogs")]
    [InlineData(Odfc, "VHDLocations", @"D:\ContosoOffice\%USERNAME%", @"D:\ContosoOffice")]
    [InlineData(Odfc, "CCDLocations", @"type=smb,name=""Local"",connectionString=D:\ContosoOfficeCache", @"D:\ContosoOfficeCache")]
    [InlineData(Profiles, "VHDLocations", @"""D:\Contoso Profiles\%USERDOMAIN%\%USERNAME%""", @"D:\Contoso Profiles")]
    public void A_local_folder_a_setting_names_is_closed(string key, string name, string value, string expected)
    {
        var roots = new Settings().Set(key, name, value).Roots();
        Assert.Equal(expected, Assert.Single(roots));
    }

    [Fact]
    public void A_location_on_the_network_or_in_the_cloud_and_a_per_user_default_add_nothing()
    {
        var roots = new Settings()
            .Set(Profiles, "VHDLocations", new[] { @"\\server\profiles", @"\\server\profiles\%USERNAME%" })
            .Set(Profiles, "CCDLocations", @"type=smb,connectionString=\\server\profiles;type=azure,connectionString=""DefaultEndpointsProtocol=https;AccountName=contosofsl;AccountKey=bm90LWEta2V5;EndpointSuffix=example.invalid""")
            .Set(Odfc, "VHDLocations", @"\\server\office")
            .Set(Odfc, "DiffDiskParentFolderPath", "%TEMP%")
            .Set(CacheService, "CacheDirectory", "")
            .Set(CacheProxyService, "ProxyDirectory", "relative\\proxy")
            .Roots();
        Assert.Empty(roots);
    }

    [Fact]
    public void Every_setting_of_every_key_counts_and_a_list_of_locations_gives_each_local_one()
    {
        var roots = new Settings()
            .Set(CacheService, "CacheDirectory", @"D:\ContosoFslCache")
            .Set(CacheProxyService, "ProxyDirectory", @"E:\Contoso\Proxy")
            .Set(CacheProxyService, "WriteCacheDirectory", @"E:\Contoso\WriteCache")
            .Set(Profiles, "VHDLocations", new[] { @"\\server\profiles", @"F:\ContosoProfiles" })
            .Set(Odfc, "CCDLocations", @"type=smb,connectionString=G:\ContosoOffice;type=smb,connectionString=\\server\office")
            .Roots();
        Assert.Equal(
            new[] { @"D:\ContosoFslCache", @"E:\Contoso\Proxy", @"E:\Contoso\WriteCache", @"F:\ContosoProfiles", @"G:\ContosoOffice" },
            roots.OrderBy(r => r, StringComparer.Ordinal).ToArray());
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetShortPathNameW(string longPath, [Out] char[] shortPath, uint length);

    [Fact]
    public void A_short_name_in_a_setting_closes_the_folder_by_its_long_name()
    {
        var folder = Path.Combine(Path.GetTempPath(), "Contoso Fsl Cache " + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var buffer = new char[1024];
            var length = GetShortPathNameW(folder, buffer, (uint)buffer.Length);
            var shortName = length > 0 && length < buffer.Length ? new string(buffer, 0, (int)length) : folder;
            // A volume without short names has nothing to test here.
            if (shortName.IndexOf('~') < 0) { return; }
            var roots = new Settings().Set(CacheService, "CacheDirectory", shortName + "\\").Roots();
            Assert.Equal(DiskScopes.Normal(folder), Assert.Single(roots), StringComparer.OrdinalIgnoreCase);
            Assert.Contains("Contoso Fsl Cache", Assert.Single(roots));
        }
        finally { Directory.Delete(folder); }
    }

    /// <summary>A drive in memory that the user may list everywhere, as an administrator could.</summary>
    private sealed class OpenDrive : IDiskSource, IMeasureSource
    {
        public readonly Dictionary<string, List<DiskWalkEntry>> Folders = new(StringComparer.OrdinalIgnoreCase);
        public readonly List<string> Opened = new();
        public readonly List<string> Listed = new();

        private sealed class Handle : IDisposable
        {
            public string Path;
            public void Dispose() { }
        }

        public OpenDrive Folder(string path, params DiskWalkEntry[] entries)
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
            var path = DiskScan.Join(((Handle)parent).Path, name);
            lock (Opened) { Opened.Add(path); }
            refusal = Folders.ContainsKey(path) ? DiskWalkRefusal.None : DiskWalkRefusal.NotFound;
            return refusal == DiskWalkRefusal.None ? new Handle { Path = path } : null;
        }

        public List<DiskWalkEntry> List(IDisposable folder, out DiskWalkRefusal refusal)
        {
            var path = ((Handle)folder).Path;
            lock (Listed) { Listed.Add(path); }
            refusal = DiskWalkRefusal.None;
            return Folders.TryGetValue(path, out var entries) ? entries.ToList() : new List<DiskWalkEntry>();
        }

        public bool CallerMayList(IDisposable folder) => true;

        public bool IsPlainFolder(IDisposable folder) => true;

        public string FinalPath(IDisposable folder, string root) => ((Handle)folder).Path;

        public void Dispose() { }
    }

    private static DiskWalkEntry Dir(string name) => new() { Name = name, IsFolder = true };

    private static long _id;

    private static DiskWalkEntry File(string name, long allocated) => new() { Name = name, Allocated = allocated, Length = allocated, FileId = Interlocked.Increment(ref _id) };

    /// <summary>The names inside the Cloud Cache folders, which must never be shown.</summary>
    private static readonly string[] Hidden =
    {
        "S-1-5-21-1000-2000-3000-1104_AliceW", "Profile_AliceW.VHDX", "Profile_AliceW.VHDX.meta",
        "ODFC_BobK.VHDX", "proxy_BobK.VHDX", "writecache_BobK.bin", "diff_CarolM.vhdx",
    };

    private static OpenDrive CloudCacheDrive() => new OpenDrive()
        .Folder(@"D:\", Dir("ContosoFslCache"), Dir("Contoso"), Dir("Data"), File("notes.txt", 10))
        .Folder(@"D:\ContosoFslCache", Dir("S-1-5-21-1000-2000-3000-1104_AliceW"), File("ODFC_BobK.VHDX", 7000))
        .Folder(@"D:\ContosoFslCache\S-1-5-21-1000-2000-3000-1104_AliceW", File("Profile_AliceW.VHDX", 90000), File("Profile_AliceW.VHDX.meta", 5))
        .Folder(@"D:\Contoso", Dir("Proxy"), Dir("WriteCache"), Dir("Diff"), File("readme.txt", 20))
        .Folder(@"D:\Contoso\Proxy", File("proxy_BobK.VHDX", 300))
        .Folder(@"D:\Contoso\WriteCache", File("writecache_BobK.bin", 4000))
        .Folder(@"D:\Contoso\Diff", File("diff_CarolM.vhdx", 6000))
        .Folder(@"D:\Data", File("budget.xlsx", 50));

    private static HashSet<string> CloudCacheClosed() => new Settings()
        .Set(CacheService, "CacheDirectory", @"D:\ContosoFslCache\")
        .Set(CacheProxyService, "ProxyDirectory", @"D:\Contoso\Proxy")
        .Set(CacheProxyService, "WriteCacheDirectory", @"D:\Contoso\WriteCache")
        .Set(Profiles, "DiffDiskParentFolderPath", @"D:\Contoso\Diff")
        .Set(Profiles, "CCDLocations", @"type=smb,connectionString=\\server\profiles;type=azure,connectionString=""|contoso-profiles|""")
        .Roots();

    [Fact]
    public void A_custom_cloud_cache_folder_shows_by_name_and_size_only_in_the_scan_the_view_and_the_export()
    {
        var drive = CloudCacheDrive();
        var closed = CloudCacheClosed();
        var live = new DiskLive();
        var scan = DiskScan.Read(@"D:\", closed, null, CancellationToken.None, drive, live: live);

        // The user's own scan never opens or lists the closed folders, though it could.
        var closedPaths = new[] { @"D:\ContosoFslCache", @"D:\Contoso\Diff", @"D:\Contoso\Proxy", @"D:\Contoso\WriteCache" };
        Assert.Equal(closedPaths, scan.Closed.Select(c => c.Path).OrderBy(p => p, StringComparer.Ordinal).ToArray());
        foreach (var path in closedPaths)
        {
            Assert.DoesNotContain(drive.Listed, p => p.StartsWith(path, StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(drive.Opened, p => p.StartsWith(path + "\\", StringComparison.OrdinalIgnoreCase));
        }

        // The service measures them for their size and names nothing inside.
        var measure = new DiskMeasure(drive, closed, () => false);
        measure.Measure(@"D:\", scan.Closed.Select(c => c.Path));
        Assert.Equal(closedPaths, measure.Found.Select(f => f.Path).OrderBy(p => p, StringComparer.Ordinal).ToArray());
        Assert.Equal(97005, measure.Found.Single(f => f.Path == @"D:\ContosoFslCache").Allocated);
        Assert.Equal(3, measure.Found.Single(f => f.Path == @"D:\ContosoFslCache").Files);
        Assert.Equal(4, scan.ApplyMeasured(measure.Found.Select(f => new DiskMeasured { Path = f.Path, Allocated = f.Allocated, Files = f.Files, Complete = f.Complete })));

        var cache = scan.AllFolders().Single(f => f.Path == @"D:\ContosoFslCache");
        Assert.Equal(DiskAccess.Closed, cache.Access);
        Assert.True(cache.Measured);
        Assert.Equal(97005, cache.Allocated);
        Assert.Empty(cache.Folders);

        // What the view shows: the tree, the largest files and the file types, at the end and while the scan ran.
        var (liveLargest, liveTypes) = live.Tallies();
        var shown = scan.AllFolders().Select(f => f.Path)
            .Concat(scan.Largest.Select(f => f.Path))
            .Concat(liveLargest.Select(f => f.Path))
            .ToList();
        Assert.Contains(@"D:\Data\budget.xlsx", shown);
        Assert.DoesNotContain(scan.Types.Concat(liveTypes), t => t.Extension.Equals(".VHDX", StringComparison.OrdinalIgnoreCase) || t.Extension.Equals(".meta", StringComparison.OrdinalIgnoreCase));
        foreach (var name in Hidden)
        {
            Assert.DoesNotContain(shown, p => p.IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0);
        }

        // The exported page names the folder and its size, nothing inside it.
        scan.DriveTotal = 1000000;
        scan.DriveFree = 800000;
        var html = DiskReport.Build(scan, "Data (D:)", new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero), "1.2.3");
        Assert.Contains("ContosoFslCache", html);
        Assert.Contains("budget.xlsx", html);
        foreach (var name in Hidden.Concat(new[] { "AliceW", "BobK", "CarolM" }))
        {
            Assert.DoesNotContain(name, html, StringComparison.OrdinalIgnoreCase);
        }
    }
}

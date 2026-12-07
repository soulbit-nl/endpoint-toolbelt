using System;
using System.IO;
using EndpointToolbelt.Platform;
using Xunit;

namespace EndpointToolbelt.Tests;

/// <summary>How the disk analysis reaches a typed folder: part by part, never through a link.</summary>
public class DiskWalkTests
{
    [Fact]
    public void A_plain_folder_is_reached_by_its_long_names()
    {
        using var temp = new TestFolder();
        var folder = temp.Combine("Plain folder", "Inside");
        Directory.CreateDirectory(folder);
        var reached = DiskWalk.FolderWithoutLinks(folder, out var refusal);
        Assert.Equal(DiskWalkRefusal.None, refusal);
        Assert.NotNull(reached);
        Assert.EndsWith(@"\Plain folder\Inside", reached, StringComparison.OrdinalIgnoreCase);
        Assert.StartsWith(folder.Substring(0, 3), reached, StringComparison.OrdinalIgnoreCase);
        Assert.True(Directory.Exists(reached));
    }

    [Fact]
    public void A_short_name_is_spelled_out()
    {
        using var temp = new TestFolder();
        var folder = temp.Combine("A folder with a long name");
        Directory.CreateDirectory(folder);
        var shortName = ShortPath(folder);
        if (shortName == null || string.Equals(shortName, folder, StringComparison.OrdinalIgnoreCase)) { return; }
        var reached = DiskWalk.FolderWithoutLinks(shortName, out _);
        Assert.NotNull(reached);
        Assert.EndsWith(@"\A folder with a long name", reached, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void A_path_through_a_junction_is_refused_as_a_link()
    {
        using var temp = new TestFolder();
        var target = temp.Combine("Target");
        Directory.CreateDirectory(Path.Combine(target, "Inside"));
        var link = temp.Combine("Link");
        TestFolder.CreateJunction(link, target);
        Assert.Null(DiskWalk.FolderWithoutLinks(link, out var refusal));
        Assert.Equal(DiskWalkRefusal.Link, refusal);
        Assert.Null(DiskWalk.FolderWithoutLinks(Path.Combine(link, "Inside"), out refusal));
        Assert.Equal(DiskWalkRefusal.Link, refusal);
    }

    [Theory]
    [InlineData(@"C:\Windows\..\Users")]
    [InlineData(@"\\server\share")]
    [InlineData("relative")]
    [InlineData("")]
    public void A_path_with_dots_or_off_a_drive_is_refused(string path)
    {
        Assert.Null(DiskWalk.FolderWithoutLinks(path, out var refusal));
        Assert.NotEqual(DiskWalkRefusal.None, refusal);
    }

    [Fact]
    public void A_path_longer_than_the_first_buffer_is_still_reached()
    {
        using var temp = new TestFolder();
        var folder = temp.Path;
        while (folder.Length < 1300) { folder = Path.Combine(folder, new string('d', 60)); }
        Directory.CreateDirectory(@"\\?\" + folder);
        var reached = DiskWalk.FolderWithoutLinks(folder, out var refusal);
        Assert.Equal(DiskWalkRefusal.None, refusal);
        Assert.NotNull(reached);
        Assert.EndsWith(new string('d', 60), reached, StringComparison.Ordinal);
        Assert.True(reached.Length > 1024);
    }

    [Fact]
    public void The_scan_starts_from_the_folder_that_was_checked_and_refuses_one_reached_through_a_link()
    {
        using var temp = new TestFolder();
        var folder = temp.Combine("Checked");
        Directory.CreateDirectory(folder);
        using (var handle = DiskWalk.OpenFolderWithoutLinks(folder, out var path, out var refusal))
        {
            Assert.NotNull(handle);
            Assert.False(handle.IsInvalid);
            Assert.True(DiskWalk.IsPlainFolder(handle));
            Assert.EndsWith(@"\Checked", path, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(DiskWalkRefusal.None, refusal);
        }
        var link = temp.Combine("Swapped");
        TestFolder.CreateJunction(link, folder);
        Assert.Null(DiskWalk.OpenFolderWithoutLinks(Path.Combine(link, "."), out _, out var linkRefusal));
        Assert.NotEqual(DiskWalkRefusal.None, linkRefusal);
        Assert.Null(DiskWalk.OpenFolderWithoutLinks(link, out _, out linkRefusal));
        Assert.Equal(DiskWalkRefusal.Link, linkRefusal);
    }

    [Fact]
    public void The_scan_refuses_a_folder_whose_long_path_is_not_the_one_checked()
    {
        using var temp = new TestFolder();
        var folder = temp.Combine("A folder with a long name");
        Directory.CreateDirectory(folder);
        var checkedPath = DiskWalk.FolderWithoutLinks(folder, out _);
        var source = new EndpointToolbelt.App.Core.NativeDiskSource();
        using (var root = source.OpenRoot(checkedPath, out var refusal))
        {
            Assert.NotNull(root);
            Assert.Equal(DiskWalkRefusal.None, refusal);
        }
        // The same folder by another spelling than the checked long path: refused, never followed.
        var shortName = ShortPath(folder);
        if (shortName == null || string.Equals(shortName, checkedPath, StringComparison.OrdinalIgnoreCase)) { return; }
        Assert.Null(source.OpenRoot(shortName, out var other));
        Assert.Equal(DiskWalkRefusal.Link, other);
    }

    [Fact]
    public void A_missing_folder_is_not_found()
    {
        using var temp = new TestFolder();
        Assert.Null(DiskWalk.FolderWithoutLinks(temp.Combine("missing"), out var refusal));
        Assert.Equal(DiskWalkRefusal.NotFound, refusal);
    }

    [Theory]
    [InlineData(false, 0u, false)]
    [InlineData(true, 0xA0000003u, true)] // mount point (junction)
    [InlineData(true, 0xA000000Cu, true)] // symbolic link
    [InlineData(true, 0x9000001Au, false)] // cloud files placeholder
    [InlineData(true, 0x80000018u, false)] // container isolation (wcifs)
    [InlineData(true, 0u, true)] // a tag that cannot be read
    public void Only_a_name_surrogate_counts_as_a_link(bool reparse, uint tag, bool link) => Assert.Equal(link, DiskWalk.IsLinkTag(reparse, tag));

    private static string ShortPath(string path)
    {
        var buffer = new char[1024];
        var length = GetShortPathNameW(path, buffer, buffer.Length);
        return length > 0 && length < buffer.Length ? new string(buffer, 0, length) : null;
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern int GetShortPathNameW(string path, [System.Runtime.InteropServices.Out] char[] shortPath, int length);
}

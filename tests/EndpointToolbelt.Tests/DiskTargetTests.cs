using EndpointToolbelt.App.Core;
using System;
using System.Collections.Generic;
using System.IO;
using Xunit;

namespace EndpointToolbelt.Tests;

/// <summary>What the disk analysis may scan when a drive or a folder is chosen or typed, and the folders it offers while a path is typed.</summary>
public sealed class DiskTargetTests
{
    private static readonly string[] Roots = { @"C:\", @"D:\" };

    private static HashSet<string> Closed() =>
        new(StringComparer.OrdinalIgnoreCase) { @"C:\Users\Other", @"C:\Users\defaultuser0" };

    [Theory]
    [InlineData(@"C:\", @"C:\")]
    [InlineData("C:", @"C:\")]
    [InlineData(@"c:\Users\Public\", @"c:\Users\Public")]
    [InlineData(@"""D:\Data""", @"D:\Data")]
    [InlineData(@"  C:\Users\Me  ", @"C:\Users\Me")]
    public void A_drive_or_a_folder_on_a_fixed_drive_is_a_target(string typed, string expected)
    {
        Assert.Equal(expected, DiskTarget.Resolve(typed, Roots, Closed(), out var problem), ignoreCase: true);
        Assert.Null(problem);
    }

    [Theory]
    [InlineData("")]
    [InlineData(null)]
    [InlineData(@"\\server\share")]
    [InlineData(@"Users\Public")]
    [InlineData(@"E:\Data")]
    [InlineData(@"C:relative")]
    public void Anything_else_is_refused_with_a_reason(string typed)
    {
        Assert.Null(DiskTarget.Resolve(typed, Roots, Closed(), out var problem));
        Assert.False(string.IsNullOrEmpty(problem));
    }

    [Theory]
    [InlineData(@"C:\Users\Other")]
    [InlineData(@"C:\Users\Other\")]
    [InlineData(@"C:\users\other\Documents")]
    [InlineData(@"C:\Users\Other\AppData\..\Desktop")]
    public void A_closed_folder_and_everything_in_it_is_never_a_target(string typed)
    {
        Assert.Null(DiskTarget.Resolve(typed, Roots, Closed(), out var problem));
        Assert.Contains("another user", problem, StringComparison.Ordinal);
    }

    [Fact]
    public void A_folder_whose_name_only_starts_like_a_closed_one_stays_a_target()
    {
        Assert.Equal(@"C:\Users\Other2", DiskTarget.Resolve(@"C:\Users\Other2", Roots, Closed(), out _));
    }

    [Fact]
    public void Typing_offers_the_folders_that_start_with_what_follows_the_last_backslash()
    {
        var listed = new List<string>();
        IEnumerable<string> Names(string folder)
        {
            listed.Add(folder);
            return new[] { "Public", "Me", "Other", "defaultuser0", "Mine" };
        }
        Assert.Equal(new[] { @"C:\Users\defaultuser0", @"C:\Users\Me", @"C:\Users\Mine", @"C:\Users\Other", @"C:\Users\Public" },
            DiskTarget.Suggest(@"C:\Users\", Closed(), Names));
        Assert.Equal(new[] { @"C:\Users\Me", @"C:\Users\Mine" }, DiskTarget.Suggest(@"C:\Users\m", Closed(), Names));
        Assert.Equal(new[] { @"C:\Users\", @"C:\Users\" }, listed);
    }

    [Fact]
    public void Typing_inside_a_closed_folder_offers_nothing_and_lists_nothing()
    {
        var listed = 0;
        IEnumerable<string> Names(string folder)
        {
            listed++;
            return new[] { "Documents", "AppData" };
        }
        Assert.Empty(DiskTarget.Suggest(@"C:\Users\Other\", Closed(), Names));
        Assert.Empty(DiskTarget.Suggest(@"C:\Users\Other\Doc", Closed(), Names));
        Assert.Equal(0, listed);
    }

    [Fact]
    public void A_path_that_really_leads_into_a_closed_folder_offers_nothing()
    {
        var listed = 0;
        IEnumerable<string> Names(string folder)
        {
            listed++;
            return new[] { "Documents" };
        }
        // A link the user made, pointing into another profile.
        Assert.Empty(DiskTarget.Suggest(@"C:\Temp\Link\", Closed(), Names, _ => @"C:\Users\Other"));
        Assert.Empty(DiskTarget.Suggest(@"C:\Temp\Link\Doc", Closed(), Names, _ => @"\\?\C:\Users\Other\Docs"));
        // A path that cannot be opened.
        Assert.Empty(DiskTarget.Suggest(@"C:\Temp\Gone\", Closed(), Names, _ => null));
        Assert.Equal(0, listed);
        Assert.Equal(new[] { @"C:\Temp\Real\Documents" }, DiskTarget.Suggest(@"C:\Temp\Real\", Closed(), Names, p => p));
    }

    [Theory]
    [InlineData(@"C:\Users\Public\..\Other\")]
    [InlineData(@"C:\Users\Public\..\")]
    [InlineData(@"C:/Users/Other\")]
    [InlineData(@"C:\Users/Other\")]
    public void A_path_with_dots_or_forward_slashes_offers_nothing(string typed)
    {
        Assert.Empty(DiskTarget.Suggest(typed, Closed(), _ => new[] { "Documents" }, p => p));
    }

    [Theory]
    [InlineData("")]
    [InlineData("C")]
    [InlineData(@"\\server\share\")]
    [InlineData(@"Users\")]
    public void Typing_something_that_is_no_local_path_offers_nothing(string typed)
    {
        Assert.Empty(DiskTarget.Suggest(typed, Closed(), _ => new[] { "Anything" }));
    }

    [Fact]
    public void A_folder_that_cannot_be_listed_offers_nothing()
    {
        Assert.Empty(DiskTarget.Suggest(@"C:\Windows\", Closed(), _ => throw new UnauthorizedAccessException()));
        Assert.Empty(DiskTarget.Suggest(@"C:\Gone\", Closed(), _ => throw new DirectoryNotFoundException()));
    }
}

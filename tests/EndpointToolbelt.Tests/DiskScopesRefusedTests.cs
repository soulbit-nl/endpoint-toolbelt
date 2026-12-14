using System;
using System.Collections.Generic;
using System.Reflection;
using System.Windows.Controls;
using EndpointToolbelt.App.Ui;
using EndpointToolbelt.Platform;
using Xunit;

namespace EndpointToolbelt.Tests;

/// <summary>
/// When Windows refuses to read the list of user profiles or the FSLogix settings, the folders of
/// other users cannot be told apart: the disk space analysis then scans and measures nothing and
/// says why, instead of stopping on the refusal or opening a folder it should keep closed.
/// </summary>
public class DiskScopesRefusedTests
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    private const string ProfileList = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList";

    private static string[] SubKeys(string key) => key == ProfileList ? new[] { "S-1-5-21-1-2-3-1001", "S-1-5-21-1-2-3-1002" } : null;

    private static object Value(string key, string name, bool expand) =>
        name != "ProfileImagePath" ? null
        : key.EndsWith("1001", StringComparison.Ordinal) ? @"C:\Users\user01"
        : key.EndsWith("1002", StringComparison.Ordinal) ? @"C:\Users\user02" : null;

    [Fact]
    public void The_other_profiles_are_closed_and_a_missing_setting_is_no_refusal()
    {
        var closed = DiskScopes.Closed("S-1-5-21-1-2-3-1001", SubKeys, Value);
        Assert.Contains(@"C:\Users\user02", closed);
        Assert.DoesNotContain(@"C:\Users\user01", closed);
    }

    [Theory]
    [InlineData("list")]
    [InlineData("profile")]
    [InlineData("fslogix")]
    public void A_refused_read_of_the_profile_list_or_of_a_storage_setting_ends_the_list(string refused)
    {
        Func<string, string[]> subKeys = key => refused == "list" && key == ProfileList ? throw new System.Security.SecurityException("refused") : SubKeys(key);
        Func<string, string, bool, object> value = (key, name, expand) =>
            refused == "profile" && name == "ProfileImagePath" ? throw new UnauthorizedAccessException("refused")
            : refused == "fslogix" && key.IndexOf("FSLogix", StringComparison.OrdinalIgnoreCase) >= 0 ? throw new System.Security.SecurityException("refused")
            : Value(key, name, expand);

        var ex = Assert.Throws<DiskScopesUnreadableException>(() => DiskScopes.Closed("S-1-5-21-1-2-3-1001", subKeys, value));
        Assert.NotNull(ex.InnerException);
    }

    [Fact]
    public void The_view_lists_the_drives_but_scans_nothing_and_says_why()
    {
        MainWindowPagesTests.OnSta(() =>
        {
            MainWindowPagesTests.NewWindow();
            var view = new DiskAnalyzerView();
            typeof(DiskAnalyzerView).GetField("_closedFor", Private).SetValue(view, new Func<string, HashSet<string>>(_ => throw new DiskScopesUnreadableException(new System.Security.SecurityException("refused"))));
            typeof(DiskAnalyzerView).GetMethod("LoadDrives", Private).Invoke(view, null);

            Assert.NotEmpty((System.Collections.ICollection)typeof(DiskAnalyzerView).GetField("_drives", Private).GetValue(view));
            Assert.False(((Button)view.FindName("ScanButton")).IsEnabled);
            Assert.Equal(DiskAnalyzerView.ScopesUnreadableText, ((TextBlock)view.FindName("Status")).Text);

            // Enter in the box (or Scan this folder) asks for the target: refused with the same reason.
            var args = new object[] { null };
            Assert.Null(typeof(DiskAnalyzerView).GetMethod("Target", Private).Invoke(view, args));
            Assert.Equal(DiskAnalyzerView.ScopesUnreadableText, args[0]);
        });
    }
}

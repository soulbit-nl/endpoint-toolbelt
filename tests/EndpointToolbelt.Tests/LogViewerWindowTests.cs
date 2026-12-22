using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using EndpointToolbelt.App.Core;
using EndpointToolbelt.App.Ui;
using Xunit;

namespace EndpointToolbelt.Tests;

/// <summary>
/// The log viewer's window: a log file read, filtered and followed while it grows; the technical
/// log of the run on the main window in a window of its own that follows it; and the tool that
/// opens the viewer from For IT support.
/// </summary>
[Collection("Log viewer settings")]
public class LogViewerWindowTests
{
    // The windows keep their tabs in a folder of the test's own, never in the account's settings.
    static LogViewerWindowTests()
    {
        var folder = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "tb-logviewer-settings-" + Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(folder);
        EndpointToolbelt.App.Core.LogViewerSettings.FolderOverride = folder;
    }

    private static string Cm(string text, int type)
        => "<![LOG[" + text + "]LOG]!><time=\"10:16:22.000+000\" date=\"12-18-2026\" component=\"ContosoSetup\" context=\"\" type=\"" + type + "\" thread=\"1\" file=\"\">";

    private static ListBox List(Window window) => MainWindowPagesTests.Get<ListBox>(window, "EntryList");

    [Fact]
    public void A_log_file_opens_with_its_entries_filters_and_the_chosen_entry_and_follows_new_lines()
    {
        var path = Path.Combine(Path.GetTempPath(), "logviewer-window-" + Guid.NewGuid().ToString("N") + ".log");
        File.WriteAllLines(path, new[] { Cm("Installing Contoso Agent.", 1), Cm("A file is in use.", 2), Cm("Setup failed with exit code 1603.", 3) }, new UTF8Encoding(false));
        try
        {
            MainWindowPagesTests.OnSta(() =>
            {
                MainWindowPagesTests.NewWindow();
                var window = new LogViewerWindow(path)
                {
                    WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = -20000, ShowActivated = false, ShowInTaskbar = false,
                };
                try
                {
                    window.Show();
                    MainWindowPagesTests.WaitFor(() => List(window).Items.Count == 3);
                    Assert.Equal("Log viewer: " + Path.GetFileName(path), window.Title);
                    Assert.Equal("Errors (1)", MainWindowPagesTests.Get<Button>(window, "FilterErrors").Content);
                    Assert.Equal("Warnings and errors (2)", MainWindowPagesTests.Get<Button>(window, "FilterProblems").Content);
                    // A file has no findings or changes of a run.
                    Assert.Equal(Visibility.Collapsed, MainWindowPagesTests.Get<Button>(window, "FilterFindings").Visibility);
                    // The kind says what the file is, never the name of another program that opens it.
                    Assert.Contains("Log (", MainWindowPagesTests.Get<TextBlock>(window, "StatusText").Text);
                    Assert.DoesNotContain("CMTrace", MainWindowPagesTests.Get<TextBlock>(window, "StatusText").Text);

                    List(window).SelectedIndex = 2;
                    var entry = MainWindowPagesTests.Get<TextBox>(window, "EntryText").Text;
                    // The time is shown as written; a CMTrace offset of +000 is named as UTC on a PC in another zone.
                    Assert.StartsWith("2026-12-18 10:16:22", entry);
                    Assert.Contains("ERROR  ContosoSetup  line 3", entry);
                    Assert.Contains("Setup failed with exit code 1603.", entry);

                    MainWindowPagesTests.Get<Button>(window, "FilterErrors").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Assert.Single(List(window).Items.Cast<LogRow>());

                    // A line another program adds while the viewer is open.
                    MainWindowPagesTests.Get<Button>(window, "FilterAll").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    File.AppendAllLines(path, new[] { Cm("Retrying.", 1) });
                    MainWindowPagesTests.WaitFor(() => List(window).Items.Count == 4);
                }
                finally
                {
                    window.Close();
                }
            });
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void A_file_that_cannot_be_opened_says_why_and_the_window_stays_usable()
    {
        MainWindowPagesTests.OnSta(() =>
        {
            MainWindowPagesTests.NewWindow();
            var missing = Path.Combine(Path.GetTempPath(), "logviewer-missing-" + Guid.NewGuid().ToString("N") + ".log");
            var window = new LogViewerWindow(missing)
            {
                WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = -20000, ShowActivated = false, ShowInTaskbar = false,
            };
            try
            {
                window.Show();
                MainWindowPagesTests.WaitFor(() => MainWindowPagesTests.Get<TextBlock>(window, "StatusText").Text.Contains("does not exist"));
                Assert.Empty(List(window).Items);
                Assert.True(MainWindowPagesTests.Get<Button>(window, "OpenFileButton").IsEnabled);
                // Nothing to search in a file that did not open.
                Assert.False(MainWindowPagesTests.Get<TextBox>(window, "LogSearch").IsEnabled);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void A_viewer_that_could_not_read_the_last_session_leaves_its_tabs_in_the_settings()
    {
        var folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "logviewer-unread-" + Guid.NewGuid().ToString("N"))).FullName;
        var before = LogViewerSettings.FolderOverride;
        try
        {
            LogViewerSettings.FolderOverride = folder;
            var log = Path.Combine(folder, "contoso.log");
            var other = Path.Combine(folder, "other.log");
            File.WriteAllLines(log, new[] { Cm("x", 1) });
            File.WriteAllLines(other, new[] { Cm("y", 1) });
            Assert.True(LogViewerSettings.Update(s =>
            {
                s.Tabs.Add(new LogTabState { Path = log });
                s.Tabs[0].Bookmarks.Add(1);
            }));
            MainWindowPagesTests.OnSta(() =>
            {
                MainWindowPagesTests.NewWindow();
                foreach (var opened in new[] { null, other })
                {
                    var window = Hidden(opened);
                    using (new FileStream(Path.Combine(folder, LogViewerSettings.FileName), FileMode.Open, FileAccess.Read, FileShare.None)) { window.Show(); }
                    if (opened != null) { Call(window, "Remember", new object[] { new[] { opened } }); }
                    window.Close();
                    var tabs = LogViewerSettings.Load().Tabs;
                    Assert.Equal(opened == null ? new[] { log } : new[] { other, log }, tabs.Select(t => t.Path));
                    Assert.Equal(new[] { 1 }, tabs.Last().Bookmarks);
                    // Closing waits for the file just opened to be on the list of recent files.
                    Assert.Equal(opened == null ? 0 : 1, LogViewerSettings.Load().Recent.Count);
                }
            });
        }
        finally
        {
            LogViewerSettings.FolderOverride = before;
            Directory.Delete(folder, true);
        }
    }

    [Fact]
    public void Open_in_a_window_shows_the_runs_technical_log_and_follows_it_with_the_runs_own_filters()
    {
        MainWindowPagesTests.OnSta(() =>
        {
            var main = MainWindowPagesTests.NewWindow();
            var viewer = LogViewerWindow.ForRun("Sync clock");
            try
            {
                MainWindowPagesTests.SetField(main, "_runLogWindow", viewer);
                MainWindowPagesTests.Call(main, "AppendLog", "10:00:00 Reading the time source.");
                MainWindowPagesTests.Call(main, "AppendLog", "10:00:01 CHANGE: Set the clock.");
                Assert.Equal(2, List(viewer).Items.Count);
                // Always read as a run's log, also before its first typed line: a word in its text makes no error.
                MainWindowPagesTests.Call(main, "AppendLog", "10:00:01 No error was found.");
                Assert.Equal(LogKind.Info, List(viewer).Items.Cast<LogRow>().Last().Entry.Kind);
                MainWindowPagesTests.Call(main, "AppendLog", "10:00:02 WARNING: The time source answered late.");
                Assert.Equal(4, List(viewer).Items.Count);
                // Copied while the run goes on: its next line leaves the answer readable.
                var clipboard = LogViewerWindow.SetClipboard;
                try
                {
                    LogViewerWindow.SetClipboard = _ => { };
                    Call(viewer, "OnCopyShown", viewer, new RoutedEventArgs());
                }
                finally { LogViewerWindow.SetClipboard = clipboard; }
                MainWindowPagesTests.Call(main, "AppendLog", "10:00:03 Done.");
                Assert.Equal(5, List(viewer).Items.Count);
                Assert.Equal("4 entries copied.", MainWindowPagesTests.Get<TextBlock>(viewer, "StatusText").Text);
                // Another run's log says nothing about what was copied from this one.
                var shown = (System.Collections.Generic.List<string>)typeof(MainWindow).GetField("_shownLog", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).GetValue(main);
                viewer.ShowRunLines(new[] { "10:05:00 Another run.", "10:05:01 a", "10:05:02 b", "10:05:03 c", "10:05:04 d" });
                Assert.StartsWith("5 entries", MainWindowPagesTests.Get<TextBlock>(viewer, "StatusText").Text);
                viewer.ShowRunLines(shown);
                Assert.Equal("Changes (1)", MainWindowPagesTests.Get<Button>(viewer, "FilterChanges").Content);
                Assert.Equal(Visibility.Visible, MainWindowPagesTests.Get<Button>(viewer, "FilterFindings").Visibility);
                Assert.Equal(Visibility.Collapsed, MainWindowPagesTests.Get<Button>(viewer, "FilterErrors").Visibility);
                // A run has no file to choose.
                Assert.Equal(Visibility.Collapsed, MainWindowPagesTests.Get<DockPanel>(viewer, "FileBar").Visibility);
                Assert.StartsWith("Technical details", viewer.Title);
                // On top it says when the run ran, also once the run ends without a new line.
                var times = MainWindowPagesTests.Get<TextBlock>(viewer, "RunTimes");
                Assert.Equal(Visibility.Collapsed, times.Visibility);
                MainWindowPagesTests.Call(main, "StartCheck", "Check Microsoft connections");
                Assert.Equal(Visibility.Visible, times.Visibility);
                Assert.Matches(@"^Run started \d{4}-\d\d-\d\d \d\d:\d\d, still running$", times.Text);
                MainWindowPagesTests.Call(main, "FinishCheck");
                Assert.StartsWith("Run of ", times.Text);
                Assert.Equal(Visibility.Collapsed, MainWindowPagesTests.Get<StackPanel>(viewer, "StartHint").Visibility);
                // The drawer has the link that opens it.
                Assert.Equal("Open in a _window", MainWindowPagesTests.Get<Button>(main, "LogWindowButton").Content);
            }
            finally
            {
                viewer.Close();
            }
        });
    }

    [Fact]
    public void Empty_boxes_say_what_they_take_and_the_copy_buttons_explain_their_difference()
    {
        MainWindowPagesTests.OnSta(() =>
        {
            MainWindowPagesTests.NewWindow();
            var window = new LogViewerWindow
            {
                WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = -20000, ShowActivated = false, ShowInTaskbar = false,
            };
            try
            {
                window.Show();
                foreach (var (label, text) in new[] { ("KnownLogsLabel", "Known logs on this device"), ("GoToLabel", "line or time") })
                {
                    var hint = MainWindowPagesTests.Get<TextBlock>(window, label);
                    Assert.Equal(text, hint.Text);
                    Assert.Equal(Visibility.Visible, hint.Visibility);
                }
                MainWindowPagesTests.Get<ComboBox>(window, "KnownLogs").Text = @"C:\Contoso\setup.log";
                MainWindowPagesTests.Get<TextBox>(window, "GoToBox").Text = "12";
                window.UpdateLayout();
                Assert.Equal(Visibility.Collapsed, MainWindowPagesTests.Get<TextBlock>(window, "KnownLogsLabel").Visibility);
                Assert.Equal(Visibility.Collapsed, MainWindowPagesTests.Get<TextBlock>(window, "GoToLabel").Visibility);

                // The tooltip and the text for a screen reader say the same.
                foreach (var (name, says) in new[] { ("CopyButton", "as the viewer shows them"), ("CopyProofButton", "original lines from the file") })
                {
                    var button = MainWindowPagesTests.Get<Button>(window, name);
                    var tip = Assert.IsType<TextBlock>(Assert.IsType<ToolTip>(button.ToolTip).Content).Text;
                    Assert.Contains(says, tip);
                    Assert.Equal(System.Windows.Automation.AutomationProperties.GetHelpText(button), tip);
                }
            }
            finally { window.Close(); }
        });
    }

    private static LogViewerWindow Hidden(string path = null) => new(path)
    {
        WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = -20000, ShowActivated = false, ShowInTaskbar = false,
    };

    private static object Call(LogViewerWindow window, string method, params object[] args)
        => typeof(LogViewerWindow).GetMethod(method, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).Invoke(window, args);

    [Fact]
    public void Without_a_log_the_list_says_how_to_start_and_a_merged_timeline_has_a_way_back()
    {
        var folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "logviewer-start-" + Guid.NewGuid().ToString("N"))).FullName;
        var before = LogViewerSettings.FolderOverride;
        var a = Path.Combine(folder, "a.log");
        var b = Path.Combine(folder, "b.log");
        File.WriteAllLines(a, new[] { Cm("Installing Contoso Agent.", 1) });
        File.WriteAllLines(b, new[] { Cm("Contoso policy read.", 1) });
        try
        {
            LogViewerSettings.FolderOverride = folder;
            MainWindowPagesTests.OnSta(() =>
            {
                MainWindowPagesTests.NewWindow();
                var window = Hidden();
                try
                {
                    window.Show();
                    void Started(bool log)
                    {
                        Assert.Equal(log ? Visibility.Collapsed : Visibility.Visible, MainWindowPagesTests.Get<StackPanel>(window, "StartHint").Visibility);
                        foreach (var name in new[] { "LogSearch", "Filters", "CopyButton", "CopyProofButton", "ShowInFolderButton", "GoToBox", "FindBox", "HighlightButton" })
                        {
                            Assert.Equal(log, ((UIElement)window.FindName(name)).IsEnabled);
                        }
                    }
                    Started(false);
                    // No log: no tab bar. One log: the tab bar with its close button, without Merge tabs.
                    var tabBar = MainWindowPagesTests.Get<DockPanel>(window, "TabBar");
                    var merge = MainWindowPagesTests.Get<Button>(window, "MergeButton");
                    Assert.Equal(Visibility.Collapsed, tabBar.Visibility);
                    window.OpenFile(a);
                    Started(true);
                    MainWindowPagesTests.WaitFor(() => List(window).Items.Count == 1);
                    Assert.Equal(Visibility.Visible, tabBar.Visibility);
                    Assert.Equal(Visibility.Collapsed, merge.Visibility);
                    window.OpenFile(b);
                    MainWindowPagesTests.WaitFor(() => MainWindowPagesTests.Get<ListBox>(window, "TabStrip").Items.Count == 2);
                    Assert.Equal(Visibility.Visible, merge.Visibility);
                    MainWindowPagesTests.WaitFor(() => window.Title.EndsWith("b.log", StringComparison.Ordinal) && List(window).Items.Count == 1);
                    var bar = MainWindowPagesTests.Get<Border>(window, "MergeBar");
                    Assert.Equal(Visibility.Collapsed, bar.Visibility);

                    Call(window, "OnMerge", window, new RoutedEventArgs());
                    MainWindowPagesTests.WaitFor(() => List(window).Items.Count == 2);
                    Assert.Equal(Visibility.Visible, bar.Visibility);
                    Assert.Equal("Merged timeline of 2 logs", MainWindowPagesTests.Get<TextBlock>(window, "MergeBarText").Text);
                    // Merged already, so Merge tabs is off; the names of the logs take one width, so the texts line up.
                    Assert.False(MainWindowPagesTests.Get<Button>(window, "MergeButton").IsEnabled);
                    Assert.Equal(170d, List(window).Tag);
                    // Copy proof gives the line of the file, with the file's name, not the timeline's text.
                    var origin = List(window).Items.Cast<LogRow>().First(r => r.Entry.Component.StartsWith("a.log", StringComparison.Ordinal)).Entry;
                    var part = typeof(LogViewerWindow).GetMethod("MergedFrom", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).Invoke(window, new object[] { origin });
                    Assert.NotNull(part);
                    Assert.Equal(Cm("Installing Contoso Agent.", 1), part.GetType().GetMethod("Original").Invoke(part, new object[] { origin }));

                    MainWindowPagesTests.Get<Button>(window, "BackToTabButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    MainWindowPagesTests.WaitFor(() => List(window).Items.Count == 1);
                    Assert.Equal(Visibility.Collapsed, bar.Visibility);
                    Assert.EndsWith("b.log", window.Title);
                    Assert.True(MainWindowPagesTests.Get<Button>(window, "MergeButton").IsEnabled);
                    Assert.Equal(0d, List(window).Tag);

                    // A tab chosen while the timeline is shown leaves it too.
                    Call(window, "OnMerge", window, new RoutedEventArgs());
                    MainWindowPagesTests.WaitFor(() => bar.Visibility == Visibility.Visible);
                    // A timeline is no one file.
                    Assert.False(MainWindowPagesTests.Get<Button>(window, "ShowInFolderButton").IsEnabled);
                    MainWindowPagesTests.Get<ListBox>(window, "TabStrip").SelectedIndex = 0;
                    Assert.Equal(Visibility.Collapsed, bar.Visibility);

                    // Closing down to one log keeps its tab and close button; closing the last one shows the start again.
                    var strip = MainWindowPagesTests.Get<ListBox>(window, "TabStrip");
                    Call(window, "CloseTab", strip.Items[0]);
                    Assert.Equal(Visibility.Visible, tabBar.Visibility);
                    Assert.Equal(Visibility.Collapsed, merge.Visibility);
                    Call(window, "CloseTab", strip.Items[0]);
                    Assert.Equal(Visibility.Collapsed, tabBar.Visibility);
                    Started(false);
                }
                finally { window.Close(); }
            });
        }
        finally
        {
            LogViewerSettings.FolderOverride = before;
            Directory.Delete(folder, true);
        }
    }

    [Fact]
    public void Files_the_user_opened_are_listed_as_recent_first_and_can_be_cleared()
    {
        var folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "logviewer-recent-" + Guid.NewGuid().ToString("N"))).FullName;
        var before = LogViewerSettings.FolderOverride;
        var opened = Path.Combine(folder, "opened.log");
        var gone = Path.Combine(folder, "gone.log");
        File.WriteAllLines(opened, new[] { Cm("Installing Contoso Agent.", 1) });
        File.WriteAllLines(gone, new[] { Cm("x", 1) });
        try
        {
            LogViewerSettings.FolderOverride = folder;
            MainWindowPagesTests.OnSta(() =>
            {
                MainWindowPagesTests.NewWindow();
                // Open with: the file given at the start is remembered; one that is not there is not.
                var window = Hidden(opened);
                try
                {
                    window.Show();
                    MainWindowPagesTests.WaitFor(() => LogViewerSettings.Load().Recent.Count == 1);
                    Call(window, "Remember", new object[] { new[] { gone, Path.Combine(folder, "missing.log"), new string('\\', 2) + @"contoso.example\share\x.log" } });
                    MainWindowPagesTests.WaitFor(() => LogViewerSettings.Load().Recent.Count == 2);
                    Assert.Equal(new[] { gone, opened }, LogViewerSettings.Load().Recent);
                    File.Delete(gone);

                    var box = MainWindowPagesTests.Get<ComboBox>(window, "KnownLogs");
                    Call(window, "ListKnownLogs");
                    MainWindowPagesTests.WaitFor(() => box.Items.Count >= 2 && box.Items[0] is RecentLogItem);
                    Assert.Equal(opened, ((RecentLogItem)box.Items[0]).Path);
                    Assert.IsType<ClearRecentItem>(box.Items[1]);
                    Assert.Equal("Recent files", ((System.Windows.Data.CollectionViewGroup)box.Items.Groups[0]).Name);
                    // A typed word is never completed to the choice that clears the list.
                    box.Text = "C";
                    Assert.IsNotType<ClearRecentItem>(box.SelectedItem);

                    // A list that closes without a choice opens nothing, whatever was chosen before.
                    var tabs = MainWindowPagesTests.Get<ListBox>(window, "TabStrip").Items.Count;
                    File.WriteAllLines(gone, new[] { Cm("x", 1) });
                    box.SelectedItem = box.Items.Cast<object>().OfType<LogFileItem>().FirstOrDefault();
                    Call(window, "OnKnownLogsClosed", box, EventArgs.Empty);
                    Assert.Equal(tabs, MainWindowPagesTests.Get<ListBox>(window, "TabStrip").Items.Count);

                    // The session that closes keeps the list; the choice empties it.
                    Call(window, "SaveSession");
                    Assert.Equal(2, LogViewerSettings.Load().Recent.Count);
                    Call(window, "OpenChosen", box.Items[1]);
                    Assert.Empty(LogViewerSettings.Load().Recent);
                    Assert.Equal("Recent files cleared.", MainWindowPagesTests.Get<TextBlock>(window, "StatusText").Text);
                    MainWindowPagesTests.WaitFor(() => box.Items.Count == 0 || box.Items[0] is LogFileItem);
                }
                finally { window.Close(); }
            });
        }
        finally
        {
            LogViewerSettings.FolderOverride = before;
            Directory.Delete(folder, true);
        }
    }

    private static object Field(LogViewerWindow window, string name)
        => typeof(LogViewerWindow).GetField(name, System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).GetValue(window);

    [Fact]
    public void An_answer_to_the_user_stays_readable_while_the_open_log_is_followed()
    {
        var folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "logviewer-cleared-" + Guid.NewGuid().ToString("N"))).FullName;
        var before = LogViewerSettings.FolderOverride;
        var clipboard = LogViewerWindow.SetClipboard;
        var copied = "";
        var log = Path.Combine(folder, "followed.log");
        File.WriteAllLines(log, new[] { Cm("Installing Contoso Agent.", 1) });
        try
        {
            LogViewerSettings.FolderOverride = folder;
            MainWindowPagesTests.OnSta(() =>
            {
                MainWindowPagesTests.NewWindow();
                var window = Hidden(log);
                try
                {
                    window.Show();
                    MainWindowPagesTests.WaitFor(() => List(window).Items.Count == 1);
                    var status = MainWindowPagesTests.Get<TextBlock>(window, "StatusText");
                    var search = MainWindowPagesTests.Get<TextBox>(window, "LogSearch");
                    var hold = (System.Windows.Threading.DispatcherTimer)Field(window, "_hold");
                    var follow = (System.Windows.Threading.DispatcherTimer)Field(window, "_follow");
                    Assert.Equal(TimeSpan.FromSeconds(5), hold.Interval);

                    void Clear(TimeSpan time)
                    {
                        hold.Interval = time;
                        Call(window, "ClearRecent");
                        Assert.Equal("Recent files cleared.", status.Text);
                    }
                    void Grow(int entries)
                    {
                        File.AppendAllLines(log, new[] { Cm("Contoso line " + entries + ".", 1) });
                        MainWindowPagesTests.WaitFor(() => List(window).Items.Count == entries);
                    }
                    // Long enough for a slow machine.
                    var hour = TimeSpan.FromHours(1);

                    // New lines are read and shown, and the message stays.
                    Clear(hour);
                    Grow(2);
                    Assert.Equal("Recent files cleared.", status.Text);

                    // What the user does next says its own thing, and the message does not come back.
                    List(window).SelectedIndex = 0;
                    Call(window, "ToggleBookmark");
                    Assert.StartsWith("1 bookmark.", status.Text);
                    Grow(3);
                    Assert.StartsWith("1 bookmark.", status.Text);
                    Call(window, "OnNoiseChanged", window, new RoutedEventArgs());
                    MainWindowPagesTests.WaitFor(() => status.Text.StartsWith("3 entries", StringComparison.Ordinal));

                    // Every other answer stays too: copied, not copied, nothing to go to, and an error that a read clears.
                    var lines = 3;
                    void Stays(string says, Action act)
                    {
                        act();
                        Assert.Contains(says, status.Text);
                        var said = status.Text;
                        Grow(++lines);
                        Assert.Equal(said, status.Text);
                        Assert.True(hold.IsEnabled);
                    }
                    LogViewerWindow.SetClipboard = text => copied = text;
                    Stays("3 entries copied.", () => Call(window, "OnCopyShown", window, new RoutedEventArgs()));
                    Assert.Contains("Contoso line 3.", copied);
                    Stays("Proof copied: ", () => Call(window, "CopyProof", false));
                    // What Windows answers while another program holds the clipboard.
                    LogViewerWindow.SetClipboard = _ => System.Runtime.InteropServices.Marshal.ThrowExceptionForHR(unchecked((int)0x800401D0));
                    Stays("Nothing was copied", () => Call(window, "OnCopyShown", window, new RoutedEventArgs()));
                    Stays("The proof could not be copied", () => Call(window, "CopyProof", false));
                    Stays("No error after this entry", () => Call(window, "GoToError", 0, true));
                    Stays("contoso.log does not exist", () => Call(window, "ShowError", "contoso.log does not exist (any more)."));
                    // It is about what the user asked, not about the log: it does not come back.
                    Call(window, "HoldEnds");
                    Assert.StartsWith(lines + " entries", status.Text);

                    // Find again after a read leaves the message too; a search of the user does not, also when a read starts it again.
                    MainWindowPagesTests.Get<CheckBox>(window, "FindBox").IsChecked = true;
                    search.Text = "Contoso";
                    MainWindowPagesTests.WaitFor(() => status.Text.Contains(lines + " matches (F3)"));
                    Clear(hour);
                    var matches = Field(window, "_matches");
                    Call(window, "FindAgain");
                    MainWindowPagesTests.WaitFor(() => !ReferenceEquals(matches, Field(window, "_matches")));
                    Assert.Equal("Recent files cleared.", status.Text);
                    // Also when the filter hides every match.
                    search.Text = "Installing";
                    MainWindowPagesTests.WaitFor(() => status.Text.Contains("1 match (F3)"));
                    Call(window, "OnFilter", MainWindowPagesTests.Get<Button>(window, "FilterErrors"), new RoutedEventArgs());
                    MainWindowPagesTests.WaitFor(() => List(window).Items.Count == 0);
                    Clear(hour);
                    matches = Field(window, "_matches");
                    Call(window, "FindAgain");
                    MainWindowPagesTests.WaitFor(() => !ReferenceEquals(matches, Field(window, "_matches")));
                    Assert.Equal("Recent files cleared.", status.Text);
                    Call(window, "OnFilter", MainWindowPagesTests.Get<Button>(window, "FilterAll"), new RoutedEventArgs());
                    MainWindowPagesTests.WaitFor(() => List(window).Items.Count == lines);
                    Clear(hour);
                    search.Text = "line";
                    Call(window, "FindAgain");
                    MainWindowPagesTests.WaitFor(() => status.Text.Contains(lines - 1 + " matches (F3)"));

                    // When its time is over the usual line comes back, also without a read.
                    follow.Stop();
                    Clear(TimeSpan.FromMilliseconds(50));
                    MainWindowPagesTests.WaitFor(() => status.Text.StartsWith(lines + " entries", StringComparison.Ordinal));
                    Assert.False(hold.IsEnabled);

                    // So does an error that a read met meanwhile.
                    Clear(hour);
                    File.Delete(log);
                    Call(window, "ReadMore");
                    MainWindowPagesTests.WaitFor(() => ((string)Field(window, "_error")).Contains("is not there at the moment"));
                    Assert.Equal("Recent files cleared.", status.Text);
                    Call(window, "HoldEnds");
                    Assert.Contains("is not there at the moment", status.Text);
                }
                finally { window.Close(); }
            });
        }
        finally
        {
            LogViewerWindow.SetClipboard = clipboard;
            LogViewerSettings.FolderOverride = before;
            Directory.Delete(folder, true);
        }
    }

    [Fact]
    public void Files_dropped_beyond_the_limit_are_named_while_the_first_one_opens_and_not_again_later()
    {
        var folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "logviewer-drop-" + Guid.NewGuid().ToString("N"))).FullName;
        var before = LogViewerSettings.FolderOverride;
        var files = Enumerable.Range(0, LogViewerSettings.MaxTabs + 1).Select(i => Path.Combine(folder, "log" + i + ".log")).ToArray();
        foreach (var file in files) { File.WriteAllLines(file, new[] { Cm("Installing Contoso Agent.", 1) }); }
        try
        {
            LogViewerSettings.FolderOverride = folder;
            MainWindowPagesTests.OnSta(() =>
            {
                MainWindowPagesTests.NewWindow();
                var window = Hidden();
                try
                {
                    window.Show();
                    MainWindowPagesTests.Get<CheckBox>(window, "FollowBox").IsChecked = false;
                    ((System.Windows.Threading.DispatcherTimer)Field(window, "_hold")).Interval = TimeSpan.FromHours(1);
                    var status = MainWindowPagesTests.Get<TextBlock>(window, "StatusText");
                    var data = new DataObject(DataFormats.FileDrop, files);
                    var drop = (DragEventArgs)typeof(DragEventArgs).GetConstructors(System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)[0]
                        .Invoke(new object[] { data, DragDropKeyStates.None, DragDropEffects.Copy, window, new Point() });
                    drop.RoutedEvent = DragDrop.DropEvent;
                    window.RaiseEvent(drop);
                    MainWindowPagesTests.WaitFor(() => List(window).Items.Count == 1);
                    for (var i = 0; i < 20; i++) { MainWindowPagesTests.Drain(); }
                    Assert.StartsWith("1 file not opened: at most ", status.Text);
                    Call(window, "HoldEnds");
                    Assert.StartsWith("1 entry", status.Text);
                }
                finally { window.Close(); }
            });
        }
        finally
        {
            LogViewerSettings.FolderOverride = before;
            Directory.Delete(folder, true);
        }
    }

    [Fact]
    public void A_package_of_the_last_time_says_in_the_middle_that_it_waits_and_opens_from_there()
    {
        var folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "logviewer-waits-" + Guid.NewGuid().ToString("N"))).FullName;
        var before = LogViewerSettings.FolderOverride;
        var package = Path.Combine(folder, "contoso_package.zip");
        using (var file = new FileStream(package, FileMode.CreateNew))
        using (var zip = new System.IO.Compression.ZipArchive(file, System.IO.Compression.ZipArchiveMode.Create))
        using (var writer = new StreamWriter(zip.CreateEntry("notes.txt").Open())) { writer.WriteLine("Contoso"); }
        try
        {
            LogViewerSettings.FolderOverride = folder;
            Assert.True(LogViewerSettings.Update(s => s.Tabs.Add(new LogTabState { Path = package })));
            MainWindowPagesTests.OnSta(() =>
            {
                MainWindowPagesTests.NewWindow();
                var window = Hidden();
                try
                {
                    window.Show();
                    var title = MainWindowPagesTests.Get<TextBlock>(window, "StartHintTitle");
                    var text = MainWindowPagesTests.Get<TextBlock>(window, "StartHintText");
                    var open = MainWindowPagesTests.Get<Button>(window, "OpenWaitingButton");
                    var hint = MainWindowPagesTests.Get<StackPanel>(window, "StartHint");
                    var folderButton = MainWindowPagesTests.Get<Button>(window, "ShowInFolderButton");
                    Assert.Equal("No log is open", title.Text);
                    Assert.Equal(Visibility.Collapsed, open.Visibility);

                    MainWindowPagesTests.WaitFor(() => open.Visibility == Visibility.Visible);
                    Assert.Equal(Visibility.Visible, hint.Visibility);
                    Assert.Equal("This package is not opened yet", title.Text);
                    Assert.StartsWith("contoso_package.zip was open the last time.", text.Text);
                    Assert.Contains("press F5", text.Text);
                    // What a screen reader gets: the button's own words, and the package with its whole name.
                    var peer = new System.Windows.Automation.Peers.ButtonAutomationPeer(open);
                    Assert.Equal("Open this package", peer.GetName());
                    Assert.StartsWith("Opens contoso_package.zip,", peer.GetHelpText());
                    Assert.Contains("Press F5 to open it.", MainWindowPagesTests.Get<TextBlock>(window, "StatusText").Text);
                    Assert.False(folderButton.IsEnabled);
                    Assert.Empty(List(window).Items);

                    open.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    MainWindowPagesTests.WaitFor(() => List(window).Items.Count > 0);
                    Assert.Equal(Visibility.Collapsed, hint.Visibility);
                    Assert.True(folderButton.IsEnabled);

                    // Closed, the window is empty again and says how to start.
                    Call(window, "CloseTab", MainWindowPagesTests.Get<ListBox>(window, "TabStrip").Items[0]);
                    Assert.Equal(Visibility.Visible, hint.Visibility);
                    Assert.Equal("No log is open", title.Text);
                    Assert.Equal(Visibility.Collapsed, open.Visibility);
                    Assert.False(folderButton.IsEnabled);
                }
                finally { window.Close(); }
            });
        }
        finally
        {
            LogViewerSettings.FolderOverride = before;
            Directory.Delete(folder, true);
        }
    }

    [Fact]
    public void A_file_of_a_package_has_a_button_back_to_the_package_at_the_file_it_came_from()
    {
        var folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "logviewer-back-" + Guid.NewGuid().ToString("N"))).FullName;
        var package = Path.Combine(folder, "contoso_package.zip");
        using (var file = new FileStream(package, FileMode.CreateNew))
        using (var zip = new System.IO.Compression.ZipArchive(file, System.IO.Compression.ZipArchiveMode.Create))
        {
            using (var writer = new StreamWriter(zip.CreateEntry("notes.txt").Open())) { writer.WriteLine("Contoso"); }
            using (var writer = new StreamWriter(zip.CreateEntry("logs/contoso.log").Open()))
            {
                writer.WriteLine(Cm("Installing Contoso Agent.", 1));
                writer.WriteLine(Cm("Setup failed with exit code 1603.", 3));
            }
        }
        try
        {
            MainWindowPagesTests.OnSta(() =>
            {
                MainWindowPagesTests.NewWindow();
                var window = Hidden(package);
                try
                {
                    window.Show();
                    var back = MainWindowPagesTests.Get<Button>(window, "BackToPackageButton");
                    MainWindowPagesTests.WaitFor(() => List(window).Items.Cast<object>().Any(r => Opens(r) == "logs/contoso.log"));
                    // The package itself has no way back.
                    Assert.Equal(Visibility.Collapsed, back.Visibility);
                    var count = List(window).Items.Count;
                    MainWindowPagesTests.Get<TextBox>(window, "LogSearch").Text = "";

                    // A file of it opened (as Enter or a double-click does): the button says where it goes.
                    Call(window, "OpenPackageItem", "logs/contoso.log", "");
                    MainWindowPagesTests.WaitFor(() => List(window).Items.Count == 2 && List(window).Items.Cast<object>().All(r => Opens(r) == ""));
                    Assert.Equal(Visibility.Visible, back.Visibility);
                    Assert.True(back.IsTabStop);
                    var peer = new System.Windows.Automation.Peers.ButtonAutomationPeer(back);
                    Assert.Equal("← Back to package", peer.GetName());
                    Assert.Contains("contoso_package.zip", peer.GetHelpText());
                    Assert.Contains("Backspace does the same", peer.GetHelpText());
                    // The kind of the file names what it is, never another program.
                    Assert.DoesNotContain("CMTrace", MainWindowPagesTests.Get<TextBlock>(window, "StatusText").Text);

                    // The button goes back, to the row of the file it came from.
                    back.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    MainWindowPagesTests.WaitFor(() => List(window).Items.Count == count && back.Visibility == Visibility.Collapsed);
                    Assert.Equal("logs/contoso.log", Opens(List(window).SelectedItem));

                    // A file the package cannot show as text has the way back too, and so does Backspace.
                    Call(window, "OpenPackageItem", "notes.txt", "");
                    MainWindowPagesTests.WaitFor(() => back.Visibility == Visibility.Visible);
                    var key = new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice, PresentationSource.FromVisual(window), 0, System.Windows.Input.Key.Back)
                    {
                        RoutedEvent = System.Windows.Input.Keyboard.KeyDownEvent,
                    };
                    MainWindowPagesTests.Get<ListBox>(window, "EntryList").Focus();
                    Call(window, "OnWindowKey", window, key);
                    MainWindowPagesTests.WaitFor(() => List(window).Items.Count == count && back.Visibility == Visibility.Collapsed);
                    Assert.Equal("notes.txt", Opens(List(window).SelectedItem));
                }
                finally { window.Close(); }
            });
        }
        finally { Directory.Delete(folder, true); }
    }

    private static string Opens(object row) => ((LogRow)row).Entry.Opens;

    [Fact]
    public void A_highlight_rule_moves_both_ways_and_the_search_box_explains_itself()
    {
        MainWindowPagesTests.OnSta(() =>
        {
            MainWindowPagesTests.NewWindow();
            var rules = new HighlightRulesWindow(new[] { new HighlightRule { Search = "one" }, new HighlightRule { Search = "two", Tone = HighlightTone.Blue } });
            var field = typeof(HighlightRulesWindow).GetField("_list", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            var list = (ListBox)field.GetValue(rules);
            var move = typeof(HighlightRulesWindow).GetMethod("MoveBy", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            list.SelectedIndex = 0;
            move.Invoke(rules, new object[] { 1 });
            Assert.Equal(new[] { "two", "one" }, rules.Rules.Select(r => r.Search));
            move.Invoke(rules, new object[] { 1 });
            Assert.Equal(1, list.SelectedIndex);
            move.Invoke(rules, new object[] { -1 });
            Assert.Equal(new[] { "one", "two" }, rules.Rules.Select(r => r.Search));
            rules.Close();

            var window = Hidden();
            try
            {
                Assert.EndsWith("error -retry \"exit code\"", MainWindowPagesTests.Get<TextBlock>(window, "LogSearchLabel").Text);
                var search = MainWindowPagesTests.Get<TextBox>(window, "LogSearch");
                var tip = Assert.IsType<TextBlock>(Assert.IsType<ToolTip>(search.ToolTip).Content).Text;
                Assert.Contains("/pattern/", tip);
                Assert.Equal(System.Windows.Automation.AutomationProperties.GetHelpText(search), tip);
                Assert.False(MainWindowPagesTests.Get<ComboBox>(window, "EncodingBox").IsEditable);
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public void A_row_gives_its_whole_component_in_a_tooltip_and_a_rule_search_has_a_label()
    {
        MainWindowPagesTests.OnSta(() =>
        {
            MainWindowPagesTests.NewWindow();
            Assert.Equal("ContosoSetup.log / ContosoInstaller", new LogRow(new LogEntry { Component = "ContosoSetup.log / ContosoInstaller" }).ComponentToolTip);
            Assert.Null(new LogRow(new LogEntry()).ComponentToolTip);

            var rules = new HighlightRulesWindow(null);
            var add = ((Grid)rules.Content).Children.OfType<DockPanel>().Single();
            var label = add.Children.OfType<Label>().Single();
            Assert.Equal("_Search for:", label.Content);
            Assert.Same(add.Children.OfType<TextBox>().Single(), label.Target);
            rules.Close();
        });
    }

    [Fact]
    public void The_log_viewer_is_the_tool_of_Logs_that_opens_a_window_and_is_found_by_the_words_IT_support_uses()
    {
        var tool = ToolCatalog.ByButton("LogsButton");
        Assert.Equal("Log viewer", tool.Name);
        Assert.Equal("Open log viewer", tool.ButtonText);
        Assert.Equal(ToolGroup.Logs, tool.Group);
        Assert.True(tool.OpensOnly);
        // The organization's switch for it keeps its name, so a policy that switched it off still does.
        Assert.Equal(ToolPolicy.OpenImeLogs, tool.PolicyName);
        Assert.Contains("Changes nothing.", tool.Line);
        foreach (var word in new[] { "CMTrace", "PSADT", "log" })
        {
            Assert.Contains(tool, ToolCatalog.Search(word));
        }
    }

    [Fact]
    public void A_long_entry_shows_shortened_in_its_row_and_whole_below_and_a_folder_is_named_as_one()
    {
        var path = Path.Combine(Path.GetTempPath(), "logviewer-long-" + Guid.NewGuid().ToString("N") + ".log");
        var longText = "Contoso " + new string('x', 50000);
        File.WriteAllLines(path, new[] { Cm(longText, 3), Cm("Done.", 1) }, new UTF8Encoding(false));
        try
        {
            MainWindowPagesTests.OnSta(() =>
            {
                MainWindowPagesTests.NewWindow();
                var window = new LogViewerWindow(path)
                {
                    WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = -20000, ShowActivated = false, ShowInTaskbar = false,
                };
                try
                {
                    window.Show();
                    MainWindowPagesTests.WaitFor(() => List(window).Items.Count == 2);
                    var row = List(window).Items.Cast<LogRow>().First();
                    Assert.Equal(LogRow.MaxMessage + 1, row.Message.Length);
                    Assert.EndsWith("\u2026", row.Message);
                    Assert.True(row.Key.Length < 100);
                    Assert.NotEqual(row.Key, List(window).Items.Cast<LogRow>().Last().Key);
                    List(window).SelectedIndex = 0;
                    Assert.Contains(longText, MainWindowPagesTests.Get<TextBox>(window, "EntryText").Text);
                }
                finally
                {
                    window.Close();
                }
            });
        }
        finally
        {
            File.Delete(path);
        }

        var folder = Path.GetTempPath();
        Assert.EndsWith(" is a folder. Choose a log file in it.", LogViewerWindow.OpenError(folder, new UnauthorizedAccessException()));
        Assert.Contains("may not read it", LogViewerWindow.OpenError(Path.Combine(folder, "missing-" + Guid.NewGuid().ToString("N") + ".log"), new UnauthorizedAccessException()));
    }

    [Fact]
    public void A_window_closed_while_its_file_is_read_does_not_follow_the_file()
    {
        var path = Path.Combine(Path.GetTempPath(), "logviewer-closed-" + Guid.NewGuid().ToString("N") + ".log");
        File.WriteAllLines(path, Enumerable.Range(1, 20000).Select(i => Cm("Line " + i + ".", 1)), new UTF8Encoding(false));
        try
        {
            MainWindowPagesTests.OnSta(() =>
            {
                MainWindowPagesTests.NewWindow();
                var window = new LogViewerWindow(path)
                {
                    WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = -20000, ShowActivated = false, ShowInTaskbar = false,
                };
                window.Show();
                // Closed at once, while the first read runs in the background.
                window.Close();
                var follow = (System.Windows.Threading.DispatcherTimer)typeof(LogViewerWindow)
                    .GetField("_follow", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).GetValue(window);
                var until = DateTime.UtcNow.AddSeconds(3);
                while (DateTime.UtcNow < until)
                {
                    System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Background);
                    Assert.False(follow.IsEnabled);
                    System.Threading.Thread.Sleep(50);
                }
                Assert.Null(window.OpenPath);
            });
        }
        finally
        {
            File.Delete(path);
        }
    }
}

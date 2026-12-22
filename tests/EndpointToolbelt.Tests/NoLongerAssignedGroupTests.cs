using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using EndpointToolbelt.App.Core;
using EndpointToolbelt.App.Ui;
using Xunit;
using static EndpointToolbelt.Tests.MainWindowPagesTests;

namespace EndpointToolbelt.Tests;

/// <summary>
/// On the app path, the apps Intune no longer assigns wait in a group of their own at the bottom of the
/// full list, "No longer assigned (3)", collapsed until opened. The heading counts only the apps still
/// assigned; the search finds the others too; the report keeps every app.
/// </summary>
public class NoLongerAssignedGroupTests
{
    private static readonly string[] Installed = { "Contoso Agent", "Contoso Viewer", "Fabrikam Notes", "Fabrikam Drive Tool" };
    private static readonly string[] Gone = { "Litware Reader", "Litware Sync", "Litware Writer" };

    private static AppEvidence Record(int number, string name, string verdict = "OK", bool gone = false, string id = null)
    {
        var app = AppDiagnosisTests.App(verdict, id: id ?? "contoso-app-" + number.ToString("D2", System.Globalization.CultureInfo.InvariantCulture), name: name,
            code: verdict == "PACKAGING" ? "0x87D1041C" : "");
        if (gone)
        {
            app.Assignment = "gone";
            app.AssignFirstText = "2026-11-16T02:00:00Z";
            app.AssignLastText = "2026-11-16T11:00:00Z";
            app.AssignCount = 3;
        }
        return app;
    }

    /// <summary>The four installed apps, <paramref name="failed"/> of them failed, and the first <paramref name="gone"/> apps no longer assigned.</summary>
    private static RunOutcome Outcome(int gone, int failed = 0)
        => AppDiagnosisTests.Outcome(Installed.Select((n, i) => Record(i + 1, n, i < failed ? "PACKAGING" : "OK"))
            .Concat(Gone.Take(gone).Select((n, i) => Record(i + 11, n, gone: true))).ToArray());

    private static MainWindow WindowOnAppPath(int gone, int failed = 0)
    {
        var window = NewWindow();
        var outcome = Outcome(gone, failed);
        Call(window, "SetDiagnosis", AppDecisions.From(outcome, DateTime.UtcNow), outcome);
        Call(window, "ShowPage", PageValue("Apps"), false);
        return window;
    }

    private static List<string> Labels(MainWindow window, string list)
        => ((IEnumerable<AppRowView>)Get<ItemsControl>(window, list).ItemsSource).Select(r => r.Label).ToList();

    private static ToggleButton Toggle(MainWindow window)
    {
        var group = Get<Expander>(window, "AppGoneGroup");
        group.ApplyTemplate();
        return Assert.IsType<ToggleButton>(group.Template.FindName("Toggle", group));
    }

    private static FrameworkElement Body(MainWindow window)
    {
        var group = Get<Expander>(window, "AppGoneGroup");
        group.ApplyTemplate();
        return Assert.IsAssignableFrom<FrameworkElement>(group.Template.FindName("Body", group));
    }

    // --- The rules ------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(3)]
    public void The_full_list_splits_into_the_apps_still_assigned_and_those_no_longer_assigned(int gone)
    {
        var diagnosis = AppDecisions.From(Outcome(gone), DateTime.UtcNow);
        var (assigned, notAssigned) = AppDecisions.ListGroups(diagnosis.Apps);
        Assert.Equal(Installed.OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase), assigned.Select(a => a.App.Label));
        Assert.Equal(Gone.Take(gone), notAssigned.Select(a => a.App.Label));
        Assert.All(notAssigned, a => Assert.True(AppDecisions.InNoLongerAssignedGroup(a)));
        Assert.Equal("No longer assigned (" + gone + ")", AppDecisions.NoLongerAssignedGroup(gone));
    }

    [Fact]
    public void With_only_apps_no_longer_assigned_the_heading_counts_no_work_app()
        => Assert.Equal("No app needs attention.", AppDecisions.NothingNeedsAttention(0));

    // --- The page -------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(3)]
    public void The_heading_counts_the_apps_still_assigned_and_the_others_wait_in_a_collapsed_group_at_the_bottom(int gone)
    {
        OnSta(() =>
        {
            var window = WindowOnAppPath(gone);
            Assert.Equal("No app needs attention. Your 4 work apps:", Get<TextBlock>(window, "AppListHeading").Text);
            Assert.Equal(Installed.OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase), Labels(window, "AppList"));
            var group = Get<Expander>(window, "AppGoneGroup");
            Assert.Equal(gone == 0 ? Visibility.Collapsed : Visibility.Visible, group.Visibility);
            Assert.False(group.IsExpanded);
            Assert.Equal("No longer assigned (" + gone + ")", group.Header);
            Assert.Equal(Gone.Take(gone), Labels(window, "AppGoneList"));
        });
    }

    [Fact]
    public void The_group_is_one_toggle_with_its_name_and_state_and_stays_open_once_opened()
    {
        OnSta(() =>
        {
            var window = WindowOnAppPath(3);
            CompactLayoutTests.Fit(window, WindowLayout.DefaultClientWidth, 900);
            var toggle = Toggle(window);
            Assert.True(toggle.Focusable && toggle.IsTabStop);
            var peer = UIElementAutomationPeer.CreatePeerForElement(toggle);
            Assert.Equal("No longer assigned (3)", peer.GetName());
            Assert.Equal("Collapsed", AutomationProperties.GetItemStatus(toggle));
            Assert.NotNull(peer.GetPattern(PatternInterface.Toggle));
            Assert.False(toggle.IsChecked);
            Assert.Equal(Visibility.Collapsed, Body(window).Visibility);

            // Space or a click on the toggle opens it.
            toggle.IsChecked = true;
            CompactLayoutTests.Fit(window, WindowLayout.DefaultClientWidth, 900);
            Assert.True(Get<Expander>(window, "AppGoneGroup").IsExpanded);
            Assert.Equal("Expanded", AutomationProperties.GetItemStatus(toggle));
            Assert.Equal(Visibility.Visible, Body(window).Visibility);

            // A new look at the list (a new diagnosis) keeps it open.
            var outcome = Outcome(3);
            Call(window, "SetDiagnosis", AppDecisions.From(outcome, DateTime.UtcNow), outcome);
            Assert.True(Get<Expander>(window, "AppGoneGroup").IsExpanded);
        });
    }

    [Fact]
    public void The_search_finds_an_app_no_longer_assigned_and_lists_it_with_the_other_matches()
    {
        OnSta(() =>
        {
            var window = WindowOnAppPath(3);
            Get<TextBox>(window, "AppSearch").Text = "Litware Sync";
            Assert.Equal(new[] { "Litware Sync" }, Labels(window, "AppList"));
            Assert.Equal(Visibility.Visible, Get<Border>(window, "AppListHost").Visibility);
            // The group is not shown beside the matches: the match is in the list itself.
            Assert.Equal(Visibility.Collapsed, Get<Expander>(window, "AppGoneGroup").Visibility);

            Get<TextBox>(window, "AppSearch").Text = "Litware";
            Assert.Equal(Gone, Labels(window, "AppList"));
            Get<TextBox>(window, "AppSearch").Text = "";
            Assert.Equal(Visibility.Visible, Get<Expander>(window, "AppGoneGroup").Visibility);
        });
    }

    [Fact]
    public void All_apps_lists_the_apps_still_assigned_with_the_group_below_and_the_short_list_stays_as_it_was()
    {
        OnSta(() =>
        {
            var window = WindowOnAppPath(3, failed: 2);
            // The short list: only what needs attention; no group.
            Assert.Equal("Apps that need attention (2)", Get<TextBlock>(window, "AppListHeading").Text);
            Assert.Equal(Visibility.Collapsed, Get<Expander>(window, "AppGoneGroup").Visibility);

            Call(window, "OnAppListToggle", window, new RoutedEventArgs());
            Assert.Equal("All apps (7)", Get<TextBlock>(window, "AppListHeading").Text);
            Assert.Equal(4, Labels(window, "AppList").Count);
            Assert.Equal(Visibility.Visible, Get<Expander>(window, "AppGoneGroup").Visibility);
            Assert.False(Get<Expander>(window, "AppGoneGroup").IsExpanded);
            Assert.Equal(Gone, Labels(window, "AppGoneList"));
        });
    }

    [Fact]
    public void With_only_apps_no_longer_assigned_the_page_says_nothing_needs_attention_and_shows_the_group()
    {
        OnSta(() =>
        {
            var window = NewWindow();
            var outcome = AppDiagnosisTests.Outcome(Gone.Select((n, i) => Record(i + 11, n, gone: true)).ToArray());
            Call(window, "SetDiagnosis", AppDecisions.From(outcome, DateTime.UtcNow), outcome);
            Call(window, "ShowPage", PageValue("Apps"), false);
            Assert.Equal("No app needs attention.", Get<TextBlock>(window, "AppListHeading").Text);
            Assert.Equal(Visibility.Collapsed, Get<Border>(window, "AppListHost").Visibility);
            Assert.Equal(Visibility.Visible, Get<Expander>(window, "AppGoneGroup").Visibility);
            Assert.Equal("No longer assigned (3)", Get<Expander>(window, "AppGoneGroup").Header);
        });
    }

    [Fact]
    public void The_open_group_fits_the_narrow_default_window_in_every_theme()
    {
        OnSta(() =>
        {
            var window = WindowOnAppPath(3);
            Toggle(window).IsChecked = true;
            var dictionaries = Application.Current.Resources.MergedDictionaries;
            var light = dictionaries[0];
            try
            {
                foreach (var theme in new[] { "Light", "Dark", "HighContrast" })
                {
                    dictionaries[0] = new ResourceDictionary { Source = new Uri("pack://application:,,,/EndpointToolbelt;component/Ui/Themes/" + theme + ".xaml", UriKind.Absolute) };
                    Call(window, "OnThemeChanged");
                    CompactLayoutTests.Fit(window, WindowLayout.DefaultClientWidth, 900);
                    var toggle = Toggle(window);
                    // The theme's own text colour, not a fixed one.
                    Assert.Same(window.FindResource("TextPrimary"), toggle.Foreground);
                    var panel = Get<StackPanel>(window, "AppsListPanel");
                    var list = Get<ItemsControl>(window, "AppGoneList");
                    Assert.Equal(Visibility.Visible, Body(window).Visibility);
                    Assert.True(list.ActualWidth > 0, theme);
                    var right = list.TranslatePoint(new Point(list.ActualWidth, 0), panel).X;
                    Assert.True(right <= panel.ActualWidth + 0.5, theme + ": the group's list ends at " + right + " in a panel of " + panel.ActualWidth);
                    Assert.True(panel.ActualWidth <= WindowLayout.DefaultClientWidth, theme);
                }
            }
            finally
            {
                dictionaries[0] = light;
                Call(window, "OnThemeChanged");
            }
        });
    }

    [Fact]
    public void An_app_whose_namesake_is_no_longer_assigned_shows_its_name_alone_and_the_old_record_keeps_its_ID_in_the_group()
    {
        OnSta(() =>
        {
            const string InUse = "44444444-5555-6666-7777-888888888888";
            const string Old = "66666666-7777-8888-9999-aaaaaaaaaaaa";
            const string Remote = "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee";
            var outcome = AppDiagnosisTests.Outcome(
                Record(1, "Contoso Connect", id: InUse),
                Record(2, "Contoso Connect", gone: true, id: Old),
                Record(3, "Contoso Remote", gone: true, id: Remote));
            var diagnosis = AppDecisions.From(outcome, DateTime.UtcNow);
            // The diagnosis itself still knows the two records share a name.
            Assert.All(diagnosis.Apps.Where(a => a.App.Name == "Contoso Connect"), a => Assert.True(a.SameNameAsAnother));

            var window = NewWindow();
            Call(window, "SetDiagnosis", diagnosis, outcome);
            Call(window, "ShowPage", PageValue("Apps"), false);
            Assert.Equal("No app needs attention. Your work app:", Get<TextBlock>(window, "AppListHeading").Text);
            var row = Assert.Single((IEnumerable<AppRowView>)Get<ItemsControl>(window, "AppList").ItemsSource);
            Assert.Equal("Contoso Connect", row.RowLabel);
            Assert.DoesNotContain("ID ", row.AccessibleName);
            Assert.Equal("No longer assigned (2)", Get<Expander>(window, "AppGoneGroup").Header);
            var gone = ((IEnumerable<AppRowView>)Get<ItemsControl>(window, "AppGoneList").ItemsSource).ToList();
            Assert.Equal(new[] { "Contoso Connect (ID 66666666)", "Contoso Remote" }, gone.Select(r => r.RowLabel));

            // Where both records show in one list (a search), each keeps the start of its ID.
            Assert.All(diagnosis.Apps.Where(a => a.App.Name == "Contoso Connect"), a => Assert.True(AppDecisions.ShowIdInList(a, diagnosis.Apps)));
        });
    }

    // --- Everything else keeps every app --------------------------------------------------------------------

    [Fact]
    public void The_report_still_lists_every_app_also_those_no_longer_assigned()
    {
        var diagnosis = AppDecisions.From(Outcome(3), DateTime.UtcNow);
        var page = HtmlReport.Build(new DeviceFacts { ComputerName = "PC1" }, null, new List<HealthResult>(), Array.Empty<string>(), DateTimeOffset.UtcNow, "1.2.3", null, TimeZoneInfo.Utc, null, diagnosis);
        Assert.Contains("7 apps listed, none needs attention.", page);
        foreach (var name in Installed.Concat(Gone)) { Assert.Contains(name, page); }
        Assert.Contains("No longer assigned to this device", page);
    }
}

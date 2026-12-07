using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using EndpointToolbelt.App.Core;
using EndpointToolbelt.App.Ui;
using EndpointToolbelt.Protocol;
using Xunit;
using static EndpointToolbelt.Tests.MainWindowPagesTests;

namespace EndpointToolbelt.Tests;

/// <summary>
/// The status line's link to the page a result belongs to: "Show my apps" after the app diagnosis and
/// Retry work apps and settings, shown off that page and never while a run goes on; it opens the
/// list of apps that need attention from its top.
/// </summary>
public class StatusPageLinkTests
{
    [Fact]
    public void The_app_results_belong_to_the_attention_list_and_other_results_to_no_page()
    {
        Assert.Equal(ResultPage.AppsNeedingAttention, ResultLinks.PageOf(ToolbeltAction.DiagnoseApps));
        Assert.Equal(ResultPage.AppsNeedingAttention, ResultLinks.PageOf(ToolbeltAction.RetryAppsAndPolicies));
        Assert.Equal(ResultPage.None, ResultLinks.PageOf(ToolbeltAction.SyncClock));
        Assert.Equal(ResultPage.None, ResultLinks.PageOf(null));
        Assert.Equal("Show m_y apps", ResultLinks.Text(ResultPage.AppsNeedingAttention));
        Assert.True(ResultLinks.Shown(ResultPage.AppsNeedingAttention, running: false, onThatPage: false));
        Assert.False(ResultLinks.Shown(ResultPage.AppsNeedingAttention, running: true, onThatPage: false));
        Assert.False(ResultLinks.Shown(ResultPage.AppsNeedingAttention, running: false, onThatPage: true));
        Assert.False(ResultLinks.Shown(ResultPage.None, running: false, onThatPage: false));
    }

    [Fact]
    public void Show_apps_appears_beside_View_details_off_the_app_path_and_opens_the_attention_list_from_its_top()
    {
        OnSta(() =>
        {
            var window = NewWindow();
            var now = DateTime.UtcNow;
            var outcome = AppDetailBackTests.SevenApps(now, "diag0081");
            Invoke(window, "ApplyHealth", new StatusInfo(), false, CompactLayoutTests.Health(), new DsregInfo(), false);
            Call(window, "SetDiagnosis", AppDecisions.From(outcome, now), outcome);
            var link = Get<Button>(window, "StatusPageLink");
            var details = Get<Button>(window, "DetailsButton");
            Assert.Equal(Visibility.Collapsed, link.Visibility);

            // The app path was left in the all-apps view; the diagnosis's result is shown on Home.
            Call(window, "ShowPage", PageValue("Apps"), false);
            Call(window, "OnAppListToggle", window, new RoutedEventArgs());
            Call(window, "ShowPage", PageValue("Home"), false);
            Invoke(window, "ShowFinal", outcome, false);
            var word = Get<TextBlock>(window, "StatusWord").Text;
            var tone = Field(window, "_statusTone");
            Assert.Equal(Visibility.Visible, Get<StackPanel>(window, "StatusPanel").Visibility);
            Assert.Equal(Visibility.Visible, link.Visibility);
            Assert.Equal("Show m_y apps", link.Content);
            Assert.Equal("Show apps that need attention", AutomationProperties.GetName(link));
            Assert.False(string.IsNullOrEmpty(AutomationProperties.GetHelpText(link)));
            // Beside View details, before it for Tab, in the status line.
            var pair = (StackPanel)link.Parent;
            Assert.Same(pair, details.Parent);
            Assert.True(pair.Children.IndexOf(link) < pair.Children.IndexOf(details));
            // The result's word and tone stay as they were.
            Assert.Equal(word, Get<TextBlock>(window, "StatusWord").Text);
            Assert.Equal(tone, Field(window, "_statusTone"));

            // While a run goes on the link is hidden.
            SetField(window, "_busy", true);
            Call(window, "ShowStatusForPage");
            Assert.Equal(Visibility.Collapsed, link.Visibility);
            SetField(window, "_busy", false);
            Call(window, "ShowStatusForPage");
            Assert.Equal(Visibility.Visible, link.Visibility);

            // It opens the list of apps that need attention, not all apps and not one app, and focuses its first row.
            Call(window, "OnStatusPageLink", link, new RoutedEventArgs());
            CompactLayoutTests.Fit(window, WindowLayout.DefaultClientWidth, WindowLayout.CompactClientHeight);
            Drain();
            Assert.Equal("Apps", Field(window, "_page").ToString());
            Assert.Equal("Apps that need attention (2)", Get<TextBlock>(window, "AppListHeading").Text);
            Assert.False((bool)Field(window, "_showAllApps"));
            Assert.False((bool)Field(window, "_appDetailView"));
            Assert.Equal(Visibility.Collapsed, Get<Border>(window, "AppDetail").Visibility);
            Assert.Equal("", Get<TextBox>(window, "AppSearch").Text);
            var focused = Assert.IsAssignableFrom<FrameworkElement>(Field(window, "_focusRequested"));
            Assert.Equal("Contoso Agent", Assert.IsType<AppRowView>(focused.DataContext).Label);
            // On that page the link is not shown; Back returns to Home.
            Assert.Equal(Visibility.Collapsed, link.Visibility);
            Assert.Equal("Back to Home", AutomationProperties.GetName(Get<Button>(window, "BackButton")));
        });
    }

    [Fact]
    public void Show_my_apps_on_the_For_IT_list_returns_to_For_IT_with_Back()
    {
        OnSta(() =>
        {
            var window = NewWindow();
            var now = DateTime.UtcNow;
            var outcome = AppDetailBackTests.SevenApps(now, "diag0083");
            Invoke(window, "ApplyHealth", new StatusInfo(), false, CompactLayoutTests.Health(), new DsregInfo(), false);
            Call(window, "SetDiagnosis", AppDecisions.From(outcome, now), outcome);
            // The result is shown on For IT's list of tools, no tool's page open.
            Call(window, "ShowPage", PageValue("It"), false);
            Assert.Equal(Visibility.Collapsed, Get<FrameworkElement>(window, "ToolDetail").Visibility);
            Invoke(window, "ShowFinal", outcome, false);
            var link = Get<Button>(window, "StatusPageLink");
            Assert.Equal(Visibility.Visible, link.Visibility);

            Call(window, "OnStatusPageLink", link, new RoutedEventArgs());
            Assert.Equal("Apps", Field(window, "_page").ToString());
            Assert.Equal("Back to For IT support", AutomationProperties.GetName(Get<Button>(window, "BackButton")));
            Call(window, "OnPathBack", Get<Button>(window, "BackButton"), new RoutedEventArgs());
            Drain();
            Assert.Equal("It", Field(window, "_page").ToString());
            Assert.Same(Get<TextBox>(window, "ToolSearch"), Field(window, "_focusRequested"));
        });
    }

    [Fact]
    public void Show_apps_follows_the_result_of_Retry_work_apps_and_settings_and_no_other_tool()
    {
        OnSta(() =>
        {
            var window = NewWindow();
            var link = Get<Button>(window, "StatusPageLink");
            var retry = new RunOutcome { Action = ToolbeltAction.RetryAppsAndPolicies, RunId = "run31", Result = ResultCode.Completed, ExitCode = 0 };
            Call(window, "SetStatusTool", ToolCatalog.ByAction(ToolbeltAction.RetryAppsAndPolicies));
            Invoke(window, "ShowFinal", retry, false);
            Assert.Equal(Visibility.Visible, link.Visibility);

            // Another tool's result has no page of its own: no link.
            Call(window, "ClearResult");
            Call(window, "SetStatusTool", ToolCatalog.ByAction(ToolbeltAction.SyncClock));
            Invoke(window, "ShowFinal", new RunOutcome { Action = ToolbeltAction.SyncClock, RunId = "run32", Result = ResultCode.Completed, ExitCode = 0 }, false);
            Assert.Equal(Visibility.Collapsed, link.Visibility);
        });
    }

    [Fact]
    public void The_status_line_with_Show_apps_fits_the_narrow_default_window_at_every_scale()
    {
        OnSta(() =>
        {
            var window = NewWindow();
            var now = DateTime.UtcNow;
            var outcome = AppDetailBackTests.SevenApps(now, "diag0082");
            Invoke(window, "ApplyHealth", new StatusInfo(), false, CompactLayoutTests.Health(), new DsregInfo(), false);
            Call(window, "SetDiagnosis", AppDecisions.From(outcome, now), outcome);
            Invoke(window, "ShowFinal", outcome, false);
            var link = Get<Button>(window, "StatusPageLink");
            var details = Get<Button>(window, "DetailsButton");
            var label = Get<TextBlock>(window, "StatusLabel");
            var status = Get<StackPanel>(window, "StatusPanel");
            foreach (var scale in new[] { 1.0, 1.25, 1.5 })
            {
                CompactLayoutTests.Fit(window, WindowLayout.DefaultClientWidth, WindowLayout.CompactClientHeight, scale);
                // One line: the name of the run, then Show apps, then View details, all inside the status.
                var linkLeft = link.TranslatePoint(new Point(0, 0), status).X;
                var detailsLeft = details.TranslatePoint(new Point(0, 0), status).X;
                var detailsRight = details.TranslatePoint(new Point(details.ActualWidth, 0), status).X;
                Assert.True(linkLeft + link.ActualWidth <= detailsLeft, "Show apps overlaps View details at " + (scale * 100) + " %");
                Assert.True(detailsRight <= status.ActualWidth + 0.5, "View details ends at " + detailsRight + " of " + status.ActualWidth);
                Assert.Equal(link.TranslatePoint(new Point(0, 0), status).Y, details.TranslatePoint(new Point(0, 0), status).Y, 1);
                Assert.True(label.ActualWidth > 40, "the run's name keeps only " + label.ActualWidth + " px at " + (scale * 100) + " %");
            }
        });
    }
    [Fact]
    public void No_two_access_keys_shown_together_share_a_letter_with_Show_my_apps_in_the_status_line()
    {
        // The status line stays on the page a run ended on, any page: its link's letter is free on each of them.
        OnSta(() =>
        {
            var window = NewWindow();
            var link = Get<Button>(window, "StatusPageLink");
            foreach (var page in new[] { "Home", "Problems", "Problem", "It", "NotListed", "Ip", "Disk", "Windows", "Apps" })
            {
                Call(window, "ShowPage", PageValue(page), false);
                Get<StackPanel>(window, "StatusPanel").Visibility = Visibility.Visible;
                // The link never shows on the app path (the page it opens); everywhere else it may.
                link.Visibility = page == "Apps" ? Visibility.Collapsed : Visibility.Visible;
                var keys = new List<(char Key, string Text)>();
                // From the window's content: the window itself is never shown in a test.
                Collect((DependencyObject)window.Content, keys);
                var duplicates = keys.GroupBy(k => k.Key).Where(g => g.Count() > 1)
                    .Select(g => g.Key + ": " + string.Join(" | ", g.Select(k => k.Text))).ToList();
                Assert.True(duplicates.Count == 0, page + " shows the same access key twice: " + string.Join("; ", duplicates));
                if (page != "Apps") { Assert.Contains(keys, k => k.Key == 'Y'); }
            }
        });
    }

    // The access keys of the shown elements: a button's or a menu's text, and a row's AccessText.
    private static void Collect(DependencyObject element, List<(char Key, string Text)> keys)
    {
        if (element is UIElement ui && ui.Visibility != Visibility.Visible) { return; }
        var text = element switch
        {
            AccessText access => access.Text,
            HeaderedItemsControl headered => headered.Header as string,
            ContentControl control => control.Content as string,
            _ => null,
        };
        if (text != null)
        {
            var match = Regex.Match(text.Replace("__", ""), "_(.)", RegexOptions.None, TimeSpan.FromSeconds(1));
            if (match.Success) { keys.Add((char.ToUpperInvariant(match.Groups[1].Value[0]), text)); }
        }
        foreach (var child in LogicalTreeHelper.GetChildren(element).OfType<DependencyObject>()) { Collect(child, keys); }
    }
}

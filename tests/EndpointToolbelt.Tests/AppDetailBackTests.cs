using System;
using System.Collections.Generic;
using System.Linq;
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
/// On the app path, Back from an app's view (and from "My app is not in this list") returns to the
/// list the app was chosen from: the apps that need attention, all apps, or the search with its text,
/// at the same scroll position.
/// </summary>
public class AppDetailBackTests
{
    /// <summary>Seven apps, the first two failed: a search box (from five apps on) and Show all.</summary>
    internal static RunOutcome SevenApps(DateTime now, string diagnosisId = "diag0071")
    {
        var names = new[] { "Contoso Agent", "Contoso Drive Mappings", "Contoso Viewer", "Fabrikam Notes", "Fabrikam Drive Tool", "Litware Reader", "Litware Writer" };
        var records = names.Select((name, i) => new EngineRecord
        {
            Type = "app-diagnosis",
            Utc = now,
            App = new AppEvidence
            {
                DiagnosisId = diagnosisId, AppId = "contoso-app-" + (i + 1).ToString("D2", System.Globalization.CultureInfo.InvariantCulture), Name = name,
                Scope = "device", Intent = "required", Revision = 1, Verdict = i < 2 ? "PACKAGING" : "OK", Code = i < 2 ? "0x87D1041C" : "",
                ObservedText = now.AddMinutes(-5).ToString("yyyy-MM-ddTHH:mm:ssZ", System.Globalization.CultureInfo.InvariantCulture),
            },
        }).ToList();
        records.Add(new EngineRecord { Type = "apps-diagnosis", Closing = new DiagnosisClose { Present = true, Records = names.Length, Listed = names.Length, UserScope = true }, Utc = now });
        records.Add(new EngineRecord { Type = "summary", Exit = 0, Utc = now });
        return new RunOutcome { Action = ToolbeltAction.DiagnoseApps, RunId = diagnosisId, Result = ResultCode.Completed, ExitCode = 0 }.With(records);
    }

    private static MainWindow WindowOnAppPath()
    {
        var window = NewWindow();
        var now = DateTime.UtcNow;
        var outcome = SevenApps(now);
        Call(window, "SetDiagnosis", AppDecisions.From(outcome, now), outcome);
        Call(window, "ShowPage", PageValue("Apps"), false);
        return window;
    }

    private static List<AppRowView> Rows(MainWindow window) => ((IEnumerable<AppRowView>)Get<ItemsControl>(window, "AppList").ItemsSource).ToList();

    private static void Choose(MainWindow window, string label)
        => Call(window, "OnAppSelected", new Button { DataContext = Rows(window).Single(r => r.Label == label) }, new RoutedEventArgs());

    private static string BackName(MainWindow window) => AutomationProperties.GetName(Get<Button>(window, "BackButton"));

    [Fact]
    public void Open_in_Company_Portal_is_a_button_that_lines_up_with_Show_technical_details_when_it_is_the_only_action()
    {
        OnSta(() =>
        {
            var window = WindowOnAppPath();
            Choose(window, "Contoso Agent");
            var portal = Get<Button>(window, "AppPortalLink");
            var tech = Get<Button>(window, "AppTechToggle");
            // An action looks like the other secondary buttons; Show technical details stays a link.
            Assert.Same(window.FindResource("SecondaryButton"), portal.Style);
            Assert.Same(window.FindResource("LinkButton"), tech.Style);

            Get<Button>(window, "AppStepButton").Visibility = Visibility.Collapsed;
            Get<Button>(window, "CheckAgainButton").Visibility = Visibility.Collapsed;
            portal.Visibility = Visibility.Visible;
            CompactLayoutTests.Fit(window, WindowLayout.DefaultClientWidth, 900);
            var card = Get<Border>(window, "AppDetail");
            Assert.Equal(tech.TranslatePoint(new Point(0, 0), card).X, portal.TranslatePoint(new Point(0, 0), card).X, 1);

            // After another button, the portal button keeps its distance from it.
            var again = Get<Button>(window, "CheckAgainButton");
            again.Visibility = Visibility.Visible;
            CompactLayoutTests.Fit(window, WindowLayout.DefaultClientWidth, 900);
            Assert.True(portal.TranslatePoint(new Point(0, 0), again).X >= again.ActualWidth + 8 - 0.5);
        });
    }

    [Fact]
    public void Back_from_an_app_chosen_in_all_apps_returns_to_all_apps_at_the_same_scroll_position_and_focuses_its_row()
    {
        OnSta(() =>
        {
            var window = WindowOnAppPath();
            Call(window, "OnAppListToggle", window, new RoutedEventArgs());
            Assert.Equal("All apps (7)", Get<TextBlock>(window, "AppListHeading").Text);
            // A short window, scrolled down a little in the list.
            var scroll = Get<ScrollViewer>(window, "MainScroll");
            CompactLayoutTests.Fit(window, WindowLayout.DefaultClientWidth, 300);
            Assert.True(scroll.ScrollableHeight > 40, "the all-apps view should scroll in a short window, it can scroll " + scroll.ScrollableHeight + " px");
            scroll.ScrollToVerticalOffset(40);
            CompactLayoutTests.Fit(window, WindowLayout.DefaultClientWidth, 300);
            var offset = scroll.VerticalOffset;
            Assert.True(offset > 0);

            Choose(window, "Litware Reader");
            Assert.Equal(Visibility.Visible, Get<Border>(window, "AppDetail").Visibility);
            Assert.Equal("Back to all apps", BackName(window));
            Call(window, "OnPathBack", window, new RoutedEventArgs());
            CompactLayoutTests.Fit(window, WindowLayout.DefaultClientWidth, 300);
            Drain();
            CompactLayoutTests.Fit(window, WindowLayout.DefaultClientWidth, 300);
            Assert.Equal("All apps (7)", Get<TextBlock>(window, "AppListHeading").Text);
            Assert.Equal(7, Rows(window).Count);
            Assert.Equal(Visibility.Collapsed, Get<Border>(window, "AppDetail").Visibility);
            Assert.Equal(offset, scroll.VerticalOffset, 1);
            // The keyboard focus goes to the chosen app's row.
            var focused = Assert.IsAssignableFrom<FrameworkElement>(Field(window, "_focusRequested"));
            Assert.Equal("Litware Reader", Assert.IsType<AppRowView>(focused.DataContext).Label);

            // Back again leaves all apps for the apps that need attention.
            Call(window, "OnPathBack", window, new RoutedEventArgs());
            Assert.Equal("Apps that need attention (2)", Get<TextBlock>(window, "AppListHeading").Text);
        });
    }

    [Fact]
    public void Back_from_an_app_found_by_the_search_returns_to_the_search_with_its_text()
    {
        OnSta(() =>
        {
            var window = WindowOnAppPath();
            Call(window, "OnAppFind", window, new RoutedEventArgs());
            var search = Get<TextBox>(window, "AppSearch");
            search.Text = "drive";
            Assert.Equal(new[] { "Contoso Drive Mappings", "Fabrikam Drive Tool" }, Rows(window).Select(r => r.Label));
            Choose(window, "Fabrikam Drive Tool");
            Assert.Equal("Back to the app search", BackName(window));
            Call(window, "OnPathBack", window, new RoutedEventArgs());
            Drain();
            Assert.Equal("drive", search.Text);
            Assert.Equal(Visibility.Visible, Get<Grid>(window, "AppSearchBox").Visibility);
            Assert.Equal(new[] { "Contoso Drive Mappings", "Fabrikam Drive Tool" }, Rows(window).Select(r => r.Label));
            Assert.Equal("2 apps of 7 found.", Get<TextBlock>(window, "AppSearchResult").Text);

            // A search in the all-apps view: Back returns to all apps with the search still typed.
            Press(search, System.Windows.Input.Key.Escape);
            Press(search, System.Windows.Input.Key.Escape);
            Call(window, "OnAppListToggle", window, new RoutedEventArgs());
            search.Text = "litware";
            Choose(window, "Litware Writer");
            Assert.Equal("Back to all apps", BackName(window));
            Call(window, "OnPathBack", window, new RoutedEventArgs());
            Assert.True((bool)Field(window, "_showAllApps"));
            Assert.Equal("litware", search.Text);
            Assert.Equal(new[] { "Litware Reader", "Litware Writer" }, Rows(window).Select(r => r.Label));
        });
    }

    [Fact]
    public void Back_from_an_app_in_the_attention_list_and_from_My_app_is_not_in_this_list_returns_to_the_attention_list()
    {
        OnSta(() =>
        {
            var window = WindowOnAppPath();
            Choose(window, "Contoso Drive Mappings");
            Assert.Equal("Back to the apps that need attention", BackName(window));
            Call(window, "OnPathBack", window, new RoutedEventArgs());
            Assert.Equal("Apps that need attention (2)", Get<TextBlock>(window, "AppListHeading").Text);
            Assert.False((bool)Field(window, "_showAllApps"));

            // "My app is not in this list", opened from the search, returns to the search.
            Call(window, "OnAppFind", window, new RoutedEventArgs());
            Get<TextBox>(window, "AppSearch").Text = "notes";
            Call(window, "OnNotListed", window, new RoutedEventArgs());
            Assert.Equal(Visibility.Visible, Get<Border>(window, "AppDetail").Visibility);
            Call(window, "OnPathBack", window, new RoutedEventArgs());
            Assert.Equal("notes", Get<TextBox>(window, "AppSearch").Text);
            Assert.Equal(new[] { "Fabrikam Notes" }, Rows(window).Select(r => r.Label));

            // Leaving the app path forgets where the app was chosen.
            Choose(window, "Fabrikam Notes");
            Call(window, "ShowPage", PageValue("Home"), false);
            Assert.Equal("Attention", Field(window, "_appDetailFrom").ToString());
        });
    }
}

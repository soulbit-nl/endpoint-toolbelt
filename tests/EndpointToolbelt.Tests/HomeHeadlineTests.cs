using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using EndpointToolbelt.App.Core;
using EndpointToolbelt.Protocol;
using EndpointToolbelt.App.Ui;
using Xunit;

namespace EndpointToolbelt.Tests;

/// <summary>
/// Home's status names only what the user must act on now: an app that waits, or that only IT
/// support can help, never becomes the headline; Home then says calmly that there is nothing to do and
/// counts those apps on a calm line in the health card.
/// </summary>
public class HomeHeadlineTests
{
    private static AppFinding Finding(AppNextStep next, AppCase which = AppCase.InstallFailed, string name = "Contoso Agent", RemedyKind? remedy = null) => new()
    {
        Case = which,
        Next = next,
        Severity = FindingSeverity.Warning,
        Title = name + ": the install failed",
        Text = "The install failed on this device.",
        App = new AppEvidence { AppId = name.Replace(" ", "-").ToLowerInvariant(), Name = name, Scope = "device", Verdict = "RETRY-HELPS" },
        Remedy = remedy is RemedyKind kind ? new RemedyRecord { RemedyText = kind.ToString() } : null,
        AfterRemedy = remedy.HasValue ? PostCheckState.AwaitingEvidence : null,
    };

    private static AppDiagnosis Diagnosis(params AppFinding[] apps)
    {
        var diagnosis = new AppDiagnosis { Run = DiagnosisRunState.Finished, Present = true };
        diagnosis.Apps.AddRange(apps);
        return diagnosis;
    }

    [Theory]
    [InlineData(AppNextStep.Wait)]
    [InlineData(AppNextStep.CopyForIt)]
    [InlineData(AppNextStep.None)]
    public void An_app_that_waits_or_is_for_IT_support_is_no_headline(AppNextStep step)
    {
        var app = Finding(step);
        Assert.False(HomeSummary.UserMustAct(app));
        var home = HomeSummary.Build(CompactLayoutTests.Health(), Diagnosis(app), serviceMissing: false);
        Assert.Null(home.App);
        Assert.Equal(HomeSummary.CalmTitle, home.Title);
        Assert.Equal("", HomeSummary.SeverityWord(home));
        Assert.Equal(HomeStep.None, home.Step);
        Assert.Equal("", home.StepText);
        Assert.Equal(1, home.CalmApps);
        // The calm line's own Review is the way to the apps; "No app needs attention either" is never said.
        Assert.Equal(HomeLink.None, home.Link);
        Assert.DoesNotContain("No app needs attention", home.Text);
        Assert.Equal("1 work app needs attention", home.CalmLine);
        // The checks are fine and only an app is calm: the line says so, without "Choose it below".
        Assert.Equal(HomeSummary.CalmAppsOnlyText, home.Text);
        Assert.DoesNotContain("Choose it below", home.Text);
    }

    [Theory]
    [InlineData(AppNextStep.Restart)]
    [InlineData(AppNextStep.RetryAppsAndPolicies)]
    [InlineData(AppNextStep.ConnectivityTest)]
    public void An_app_that_needs_the_users_step_is_the_headline(AppNextStep step)
    {
        var app = Finding(step);
        Assert.True(HomeSummary.UserMustAct(app));
        var home = HomeSummary.Build(CompactLayoutTests.Health(), Diagnosis(app), serviceMissing: false);
        Assert.Same(app, home.App);
        Assert.Equal(step, home.AppStep);
        Assert.Equal(Words.WarningBadge, HomeSummary.SeverityWord(home));
        Assert.Equal(0, home.CalmApps);
        Assert.Equal("", home.CalmLine);
    }

    [Fact]
    public void Each_step_says_whether_the_user_must_act()
    {
        // The connection test only while the organization has not switched it off.
        Assert.False(HomeSummary.UserMustAct(Finding(AppNextStep.ConnectivityTest), new[] { ToolPolicy.CheckConnections }));
        // Company Portal only for an available app whose install failed; an app that is only offered there waits for the user's wish.
        Assert.True(HomeSummary.UserMustAct(Finding(AppNextStep.OpenCompanyPortal, AppCase.AvailableFailed)));
        Assert.False(HomeSummary.UserMustAct(Finding(AppNextStep.OpenCompanyPortal, AppCase.Offered)));
        // Check again after the user's own step; not after the handover to IT support.
        Assert.True(HomeSummary.UserMustAct(Finding(AppNextStep.CheckAgain, remedy: RemedyKind.RetryAppsAndPolicies)));
        Assert.True(HomeSummary.UserMustAct(Finding(AppNextStep.CheckAgain, remedy: RemedyKind.RestartAdvice)));
        Assert.False(HomeSummary.UserMustAct(Finding(AppNextStep.CheckAgain, remedy: RemedyKind.CopyForIt)));
        // Two apps of one name: the user chooses which one is meant.
        var same = Finding(AppNextStep.Wait);
        same.SameNameAsAnother = true;
        Assert.True(HomeSummary.UserMustAct(same));
        Assert.False(HomeSummary.UserMustAct(null));
    }

    [Fact]
    public void A_calm_app_first_and_an_actionable_one_after_it_makes_the_actionable_one_the_headline()
    {
        var waits = Finding(AppNextStep.Wait, name: "Contoso Agent");
        var forIt = Finding(AppNextStep.CopyForIt, name: "Contoso Viewer");
        var restart = Finding(AppNextStep.Restart, AppCase.RestartNeeded, name: "Contoso Notes");
        var home = HomeSummary.Build(CompactLayoutTests.Health(), Diagnosis(waits, forIt, restart), serviceMissing: false);
        Assert.Same(restart, home.App);
        Assert.Equal(AppNextStep.Restart, home.AppStep);
        // The other two are counted on the calm line, without the headline's app.
        Assert.Equal(2, home.CalmApps);
        Assert.Equal("2 other work apps need attention", home.CalmLine);
        Assert.Equal("1 other work app needs attention", HomeSummary.CalmAppsLine(1, other: true));
        Assert.Equal("2 work apps need attention", HomeSummary.CalmAppsLine(2));
    }

    [Fact]
    public void A_health_row_is_the_headline_only_with_a_step_for_the_user()
    {
        // A calm app and a clock that is off: the clock's fix is the headline, the app on the calm line.
        var home = HomeSummary.Build(CompactLayoutTests.Health(warn: HealthChecks.Clock), Diagnosis(Finding(AppNextStep.Wait)), serviceMissing: false);
        Assert.Equal(HealthChecks.Clock, home.Row);
        Assert.Equal(HealthFix.SyncClock, home.Fix);
        Assert.Equal(1, home.CalmApps);
        // Beside a health finding the app is not "other": no app is the title.
        Assert.Equal("1 work app needs attention", home.CalmLine);
        // Its fix switched off: nothing for the user to press, so Home stays calm.
        var off = HomeSummary.Build(CompactLayoutTests.Health(warn: HealthChecks.Clock), null, serviceMissing: false, new[] { nameof(ToolbeltAction.SyncClock) });
        Assert.Null(off.Row);
        Assert.Equal(HomeSummary.CalmTitle, off.Title);
        // A waiting restart is the user's step although no tool here restarts the device.
        var restart = HomeSummary.Build(CompactLayoutTests.Health(warn: HealthChecks.PendingRestart), null, serviceMissing: false);
        Assert.Equal(HealthChecks.PendingRestart, restart.Row);
        Assert.Equal("Your PC needs a restart", HomeSummary.PlainTitle(restart));
        // Configuration profiles and Windows Hello are for IT support: calm, with the link that fits.
        var profiles = HomeSummary.Build(CompactLayoutTests.Health(warn: HealthChecks.Profiles), null, serviceMissing: false);
        Assert.Equal(HomeSummary.CalmTitle, profiles.Title);
        Assert.Equal(HomeLink.ViewFailedSettings, profiles.Link);
        Assert.Equal(HomeSummary.CalmTitle, HomeSummary.Build(CompactLayoutTests.Health(fail: HealthChecks.WindowsHello), null, false).Title);
        // A problem row with a step comes before a warning with one.
        var both = HomeSummary.Build(CompactLayoutTests.Health(warn: HealthChecks.Clock, fail: HealthChecks.Connectivity), null, false);
        Assert.Equal(HealthChecks.Connectivity, both.Row);
    }

    [Fact]
    public void Nothing_found_keeps_its_clean_words_and_a_row_that_could_not_be_read_is_calm()
    {
        var clean = HomeSummary.Build(CompactLayoutTests.Health(), Diagnosis(), serviceMissing: false);
        Assert.Equal(HomeSummary.CleanTitle, clean.Title);
        Assert.Equal(HomeSummary.CleanAppsChecked, clean.Text);
        Assert.Equal(0, clean.CalmApps);
        Assert.Equal("", HomeSummary.CalmAppsLine(0));
        var unread = new HealthResult { Name = HealthChecks.PendingRestart, Status = HealthStatus.Warn, NotRead = true };
        Assert.False(HomeSummary.RowMustAct(unread));
        Assert.False(HomeSummary.RowMustAct(new HealthResult { Name = HealthChecks.Clock, Status = HealthStatus.Warn, ServiceUnavailable = true }));
        Assert.True(HomeSummary.RowMustAct(new HealthResult { Name = HealthChecks.WindowsHello, Status = HealthStatus.Warn, UserStep = true }));
        // The calm words name no technical word on Home's first screen.
        Assert.False(HomeSummary.HasTechnicalWords(HomeSummary.CalmTitle + " " + HomeSummary.CalmText));
    }

    public static IEnumerable<object[]> AppCheckProblems() => new[]
    {
        new object[] { "service not reached", "Your apps could not be checked" },
        new object[] { "service too old", "The app check is not available on this device yet" },
        new object[] { "did not finish", "The app check did not finish" },
        new object[] { "busy", "The app check did not finish" },
    };

    private static AppDiagnosis ProblemDiagnosis(string kind) => kind switch
    {
        "service not reached" => AppDecisions.From(null, DateTime.UtcNow),
        "service too old" => AppDecisions.From(new RunOutcome { Action = ToolbeltAction.DiagnoseApps, RunId = "diag0006", Result = ResultCode.InvalidRequest }, DateTime.UtcNow),
        "busy" => AppDecisions.From(new RunOutcome { Action = ToolbeltAction.DiagnoseApps, RunId = "diag0006", Result = ResultCode.Busy }, DateTime.UtcNow),
        _ => AppDecisions.From(new RunOutcome { Action = ToolbeltAction.DiagnoseApps, RunId = "diag0006", Result = ResultCode.Completed, ExitCode = 1 }, DateTime.UtcNow),
    };

    [Theory]
    [MemberData(nameof(AppCheckProblems))]
    public void An_app_check_that_did_not_run_through_is_said_calmly_and_never_claims_the_apps_were_checked(string kind, string line)
    {
        var diagnosis = ProblemDiagnosis(kind);
        Assert.NotNull(diagnosis.Problem);
        var home = HomeSummary.Build(CompactLayoutTests.Health(), diagnosis, serviceMissing: false);
        Assert.Null(home.App);
        Assert.Equal(HomeSummary.CalmTitle, home.Title);
        Assert.NotEqual(HomeSummary.CleanTitle, home.Title);
        Assert.Equal("", HomeSummary.SeverityWord(home));
        Assert.Equal(line, home.CalmLine);
        Assert.Equal(HomeSummary.CalmAppCheckText, home.Text);
        Assert.Contains("could not be checked", HomeSummary.PlainText(home));
        Assert.DoesNotContain("No app needs attention", home.Text);
        // The calm line's Review is the way to the app path; no second link beside Check again.
        Assert.Equal(HomeLink.None, home.Link);
        // With a health check for IT support too, the title stays calm and the line still says the app check.
        var withRow = HomeSummary.Build(CompactLayoutTests.Health(warn: HealthChecks.Profiles), diagnosis, false);
        Assert.Equal(HomeSummary.CalmTitle, withRow.Title);
        Assert.Equal(line, withRow.CalmLine);
        // With a step for the user, that step is the title and the line stays.
        var withFix = HomeSummary.Build(CompactLayoutTests.Health(warn: HealthChecks.Clock), diagnosis, false);
        Assert.Equal(HealthChecks.Clock, withFix.Row);
        Assert.Equal(line, withFix.CalmLine);
    }

    private static RunOutcome Outcome(DateTime now, params (string Id, string Name, string Verdict)[] apps)
    {
        var records = apps.Select(a => new EngineRecord
        {
            Type = "app-diagnosis",
            App = new AppEvidence
            {
                DiagnosisId = "diag0005", AppId = a.Id, Name = a.Name, Scope = "device", Intent = "required", Revision = 1, Verdict = a.Verdict, State = "a state", Code = "0x87D1041C",
                ObservedText = now.AddMinutes(-5).ToString("yyyy-MM-ddTHH:mm:ssZ", System.Globalization.CultureInfo.InvariantCulture),
            },
            Utc = now,
        }).ToList();
        records.Add(new EngineRecord { Type = "apps-diagnosis", Closing = new DiagnosisClose { Present = true, Records = apps.Length, Listed = apps.Length, UserScope = true }, Utc = now });
        records.Add(new EngineRecord { Type = "summary", Exit = 0, Utc = now });
        return new RunOutcome { Action = ToolbeltAction.DiagnoseApps, RunId = "diag0005", Result = ResultCode.Completed, ExitCode = 0 }.With(records);
    }

    [Fact]
    public void The_calm_line_sits_in_the_health_card_opens_the_apps_and_Home_still_fits()
    {
        MainWindowPagesTests.OnSta(() =>
        {
            var window = MainWindowPagesTests.NewWindow();
            var status = new StatusInfo { SupportText = "Contoso IT Service Desk - ext. 5555", SupportUrl = "https://support.contoso.example/" };
            MainWindowPagesTests.Invoke(window, "ApplyHealth", status, false, CompactLayoutTests.SandboxHealth(), new DsregInfo(), false);
            var now = DateTime.UtcNow;
            // A restart for one app (the headline) and two apps only IT support can help (the calm line).
            var outcome = Outcome(now, ("app-restart-0001", "Contoso Notes", "RESTART-FIRST"), ("app-package-0002", "Contoso Agent", "PACKAGING"), ("app-package-0003", "Contoso Viewer", "PACKAGING"));
            MainWindowPagesTests.Call(window, "SetDiagnosis", AppDecisions.From(outcome, now), outcome);
            MainWindowPagesTests.Call(window, "ShowPage", MainWindowPagesTests.PageValue("Home"), false);
            Assert.Equal("Contoso Notes: waits for a restart", MainWindowPagesTests.Get<TextBlock>(window, "MainFindingTitle").Text);
            var line = MainWindowPagesTests.Get<WrapPanel>(window, "CalmAppsLine");
            Assert.Equal(Visibility.Visible, line.Visibility);
            Assert.Equal("2 other work apps need attention", MainWindowPagesTests.Get<TextBlock>(window, "CalmAppsText").Text);
            // In the health card, under its verdict.
            Assert.True(IsInside(line, MainWindowPagesTests.Get<Border>(window, "HealthCard")));
            CompactLayoutTests.AssertFits(window, "Home with an app headline, the calm line and a support contact");
            // Review is a link of its own, with a gap a reader sees after the text (they would read as one otherwise).
            var text = MainWindowPagesTests.Get<TextBlock>(window, "CalmAppsText");
            var review = MainWindowPagesTests.Get<Button>(window, "CalmAppsLink");
            Assert.Equal("Review", review.Content);
            Assert.True(text.ActualWidth > 0);
            var gap = review.TranslatePoint(new Point(0, 0), text).X - text.ActualWidth;
            Assert.True(gap >= 6, "Review sits right against the calm line's text: " + gap.ToString(System.Globalization.CultureInfo.InvariantCulture) + " px");
            // Review opens the app path.
            MainWindowPagesTests.Call(window, "OnReviewCalmApps", window, new RoutedEventArgs());
            Assert.Equal(Visibility.Visible, MainWindowPagesTests.Get<FrameworkElement>(window, "AppsPage").Visibility);

            // Without apps that need attention the line is gone.
            var clean = Outcome(now, ("app-ok-0004", "Contoso Agent", "OK"));
            MainWindowPagesTests.Call(window, "SetDiagnosis", AppDecisions.From(clean, now), clean);
            MainWindowPagesTests.Call(window, "ShowPage", MainWindowPagesTests.PageValue("Home"), false);
            Assert.Equal(Visibility.Collapsed, line.Visibility);

            // An app check that did not finish: said on the same line, with Review.
            var failed = new RunOutcome { Action = ToolbeltAction.DiagnoseApps, RunId = "diag0007", Result = ResultCode.Completed, ExitCode = 1 };
            MainWindowPagesTests.Call(window, "SetDiagnosis", AppDecisions.From(failed, now), failed);
            MainWindowPagesTests.Call(window, "ShowPage", MainWindowPagesTests.PageValue("Home"), false);
            Assert.Equal(Visibility.Visible, line.Visibility);
            Assert.Equal("The app check did not finish", MainWindowPagesTests.Get<TextBlock>(window, "CalmAppsText").Text);
            // The device's own problems keep the title; it never says nothing was found.
            Assert.NotEqual(HomeSummary.CleanTitle, MainWindowPagesTests.Get<TextBlock>(window, "MainFindingTitle").Text);
        });
    }

    [Fact]
    public void Switching_off_the_disk_measurement_hides_Analyze_disk_space_on_Home_and_in_For_IT()
    {
        var off = new[] { nameof(ToolbeltAction.MeasureDiskSpace) };
        Assert.DoesNotContain(ToolCatalog.Search("disk", off), t => t.Button == "AnalyzeDiskTool");
        MainWindowPagesTests.OnSta(() =>
        {
            var window = MainWindowPagesTests.NewWindow();
            MainWindowPagesTests.Invoke(window, "ApplyHealth", new StatusInfo(), false, CompactLayoutTests.Health(), new DsregInfo(), false);
            var button = MainWindowPagesTests.Get<Button>(window, "AnalyzeDiskButton");
            Assert.Equal(Visibility.Visible, button.Visibility);
            MainWindowPagesTests.Invoke(window, "ApplyHealth", new StatusInfo { DisabledTools = off.ToList() }, false, CompactLayoutTests.Health(), new DsregInfo(), false);
            Assert.Equal(Visibility.Collapsed, button.Visibility);
            // Nothing opens, also not through the handler.
            MainWindowPagesTests.Call(window, "OnAnalyzeDisk", button, new RoutedEventArgs());
            Assert.Equal(Visibility.Collapsed, MainWindowPagesTests.Get<ContentControl>(window, "DiskPage").Visibility);
            // Switched on again, Home offers it again.
            MainWindowPagesTests.Invoke(window, "ApplyHealth", new StatusInfo(), false, CompactLayoutTests.Health(), new DsregInfo(), false);
            Assert.Equal(Visibility.Visible, button.Visibility);
        });
    }

    private static bool IsInside(DependencyObject element, DependencyObject container)
    {
        for (var at = element; at != null; at = LogicalTreeHelper.GetParent(at))
        {
            if (ReferenceEquals(at, container)) { return true; }
        }
        return false;
    }
}

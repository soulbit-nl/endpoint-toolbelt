using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Controls;
using EndpointToolbelt.App.Core;
using EndpointToolbelt.App.Ui;
using EndpointToolbelt.Protocol;
using Xunit;
using static EndpointToolbelt.Tests.MainWindowPagesTests;

namespace EndpointToolbelt.Tests;

/// <summary>
/// The status line after the app diagnosis follows Home's headline: a warning only when an app asks the
/// user for a step now; a calm line without a result word when no app asks the user for a step (IT
/// support, an app that is only offered, a switched-off connection check, the next try); a diagnosis that could not run keeps its warning.
/// </summary>
public class AppDiagnosisStatusToneTests
{
    private static RunOutcome Diagnosis(DateTime now, params (string Name, string Verdict, string Code)[] apps)
    {
        var records = apps.Select((a, i) => new EngineRecord
        {
            Type = "app-diagnosis",
            Utc = now,
            App = new AppEvidence
            {
                DiagnosisId = "diag0091", AppId = "contoso-app-" + (i + 1).ToString("D2", System.Globalization.CultureInfo.InvariantCulture), Name = a.Name,
                Scope = "device", Intent = "required", Revision = 1, Verdict = a.Verdict, Code = a.Code,
                ObservedText = now.AddMinutes(-5).ToString("yyyy-MM-ddTHH:mm:ssZ", System.Globalization.CultureInfo.InvariantCulture),
            },
        }).ToList();
        records.Add(new EngineRecord { Type = "apps-diagnosis", Closing = new DiagnosisClose { Present = true, Records = apps.Length, Listed = apps.Length, UserScope = true }, Utc = now });
        records.Add(new EngineRecord { Type = "summary", Exit = 0, Utc = now });
        return new RunOutcome { Action = ToolbeltAction.DiagnoseApps, RunId = "diag0091", Result = ResultCode.Completed, ExitCode = 0 }.With(records);
    }

    [Fact]
    public void An_app_only_IT_support_can_help_makes_a_calm_status_and_an_app_the_user_can_retry_a_warning()
    {
        var now = DateTime.UtcNow;
        var itOnly = AppDecisions.From(Diagnosis(now, ("Contoso Agent", "PACKAGING", "0x87D1041C")), now);
        Assert.False(HomeSummary.AnyUserMustAct(itOnly));
        Assert.Equal(("1 work app needs attention. Nothing for you to do now. Nothing was changed.", Tone.Neutral), AppDecisions.Status(itOnly));
        // Home says the same: nothing for the user to do.
        Assert.Equal(HomeSummary.CalmTitle, HomeSummary.Build(CompactLayoutTests.Health(), itOnly, false).Title);
        // The result of the run says it too, without a result word, also in the running list.
        var view = ResultPresenter.Final(Diagnosis(now, ("Contoso Agent", "PACKAGING", "0x87D1041C")));
        Assert.Equal(Tone.Neutral, view.Tone);
        Assert.Equal("", Words.ResultWord(view.Tone));

        var retry = AppDecisions.From(Diagnosis(now, ("Contoso Agent", "PACKAGING", "0x87D1041C"), ("Contoso Viewer", "RETRY-HELPS", "0x80070643")), now);
        Assert.True(HomeSummary.AnyUserMustAct(retry));
        Assert.Equal(("App diagnosis finished: 2 apps need attention. Nothing was changed.", Tone.Warning), AppDecisions.Status(retry));
        Assert.Equal(Words.WarningBadge, Words.ResultWord(ResultPresenter.Final(Diagnosis(now, ("Contoso Viewer", "RETRY-HELPS", "0x80070643"))).Tone));

        // A diagnosis that could not run keeps its warning.
        var notRun = AppDecisions.From(null, now);
        Assert.NotNull(notRun.Problem);
        Assert.Equal(Tone.Warning, AppDecisions.Status(notRun).Tone);
    }

    [Fact]
    public void The_calm_line_counts_the_apps_that_need_attention_and_the_apps_that_wait()
    {
        AppFinding App(AppNextStep next) => new() { App = new AppEvidence(), Next = next };
        Assert.Equal("1 work app needs attention. Nothing for you to do now.", AppDecisions.CalmText(new[] { App(AppNextStep.CopyForIt) }));
        Assert.Equal("2 work apps wait for their next try. Nothing for you to do now.", AppDecisions.CalmText(new[] { App(AppNextStep.Wait), App(AppNextStep.Wait) }));
        Assert.Equal("2 work apps need attention, 1 waits for its next try. Nothing for you to do now.",
            AppDecisions.CalmText(new[] { App(AppNextStep.CopyForIt), App(AppNextStep.None), App(AppNextStep.Wait) }));
    }

    public static TheoryData<AppNextStep, AppCase, string, bool, string> EveryNextStep => new()
    {
        // Next step, case, remedy, connection check switched off, the status (null: the warning).
        { AppNextStep.None, AppCase.UnknownState, "", false, "1 work app needs attention. Nothing for you to do now. Nothing was changed." },
        { AppNextStep.CopyForIt, AppCase.InstallFailed, "", false, "1 work app needs attention. Nothing for you to do now. Nothing was changed." },
        { AppNextStep.Wait, AppCase.DownloadError, "", false, "1 work app waits for its next try. Nothing for you to do now. Nothing was changed." },
        { AppNextStep.OpenCompanyPortal, AppCase.InstallFailed, "", false, "1 work app needs attention. Nothing for you to do now. Nothing was changed." },
        { AppNextStep.OpenCompanyPortal, AppCase.AvailableFailed, "", false, null },
        { AppNextStep.ConnectivityTest, AppCase.DownloadError, "", true, "1 work app needs attention. Nothing for you to do now. Nothing was changed." },
        { AppNextStep.ConnectivityTest, AppCase.DownloadError, "", false, null },
        { AppNextStep.CheckAgain, AppCase.InstallFailed, nameof(RemedyKind.CopyForIt), false, "1 work app needs attention. Nothing for you to do now. Nothing was changed." },
        { AppNextStep.CheckAgain, AppCase.InstallFailed, nameof(RemedyKind.RetryAppsAndPolicies), false, null },
        { AppNextStep.Restart, AppCase.InstallFailed, "", false, null },
        { AppNextStep.RetryAppsAndPolicies, AppCase.InstallFailed, "", false, null },
        { AppNextStep.ChooseApp, AppCase.InstallFailed, "", false, null },
    };

    [Theory]
    [MemberData(nameof(EveryNextStep))]
    public void Every_next_step_gives_the_calm_line_only_when_it_asks_nothing_of_the_user(AppNextStep next, AppCase appCase, string remedy, bool connectionCheckOff, string calm)
    {
        var diagnosis = new AppDiagnosis { Run = DiagnosisRunState.Finished, Present = true };
        diagnosis.Apps.Add(new AppFinding
        {
            App = new AppEvidence { AppId = "contoso-app-01", Name = "Contoso Agent", Verdict = "PACKAGING" },
            Case = appCase, Next = next,
            Remedy = remedy.Length == 0 ? null : new RemedyRecord { RemedyText = remedy },
        });
        var off = connectionCheckOff ? new[] { "CheckConnections" } : null;
        var (text, tone) = AppDecisions.Status(diagnosis, off);
        if (calm == null)
        {
            Assert.Equal(("App diagnosis finished: 1 app needs attention. Nothing was changed.", Tone.Warning), (text, tone));
        }
        else { Assert.Equal((calm, Tone.Neutral), (text, tone)); }
    }

    [Fact]
    public void A_calm_result_is_logged_so_Recent_runs_and_For_IT_say_it_without_a_warning()
    {
        var now = DateTime.UtcNow;
        var itOnly = Diagnosis(now, ("Contoso Agent", "PACKAGING", "0x87D1041C"));
        var retry = Diagnosis(now, ("Contoso Viewer", "RETRY-HELPS", "0x80070643"));
        Assert.True(AppDecisions.CalmResult(itOnly));
        Assert.False(AppDecisions.CalmResult(retry));
        Assert.False(AppDecisions.CalmResult(new RunOutcome { Action = ToolbeltAction.SyncClock, Result = ResultCode.Completed, ExitCode = 0 }));

        List<string> Log(RunOutcome outcome, bool calm)
        {
            var lines = new RunLogHeader { Outcome = outcome, Calm = calm, Zone = TimeZoneInfo.Utc, NowUtc = now }.Lines().ToList();
            lines.Add("----- RESULT -----");
            // The app's card keeps its own severity for IT support.
            lines.Add("[" + Words.WarningBadge + "] Contoso Agent");
            return lines;
        }
        var calmLog = Log(itOnly, AppDecisions.CalmResult(itOnly));
        Assert.Contains("Outcome   : " + ToolRuns.CalmOutcome, calmLog);
        var verdict = ToolRuns.Parse(calmLog);
        Assert.Equal(RunVerdict.Ended, verdict);
        Assert.Equal("Nothing for you to do", ToolRuns.OutcomeOf(verdict, calmLog));
        // A result that asks the user for a step keeps its warning.
        var warningLog = Log(retry, AppDecisions.CalmResult(retry));
        Assert.DoesNotContain(warningLog, l => l.StartsWith("Outcome   : ", StringComparison.Ordinal));
        Assert.Equal(RunVerdict.Check, ToolRuns.Parse(warningLog));
    }

    [Fact]
    public void A_post_check_warning_from_the_apps_alone_is_calm_when_the_user_has_nothing_to_do()
    {
        Assert.Equal(Tone.Neutral, PostCheck.CalmWhenNothingToDo(Tone.Warning, userMustAct: false, healthPoints: 0));
        Assert.Equal(Tone.Warning, PostCheck.CalmWhenNothingToDo(Tone.Warning, userMustAct: true, healthPoints: 0));
        // A warning from the health checks, a problem and a success stay.
        Assert.Equal(Tone.Warning, PostCheck.CalmWhenNothingToDo(Tone.Warning, userMustAct: false, healthPoints: 1));
        Assert.Equal(Tone.Error, PostCheck.CalmWhenNothingToDo(Tone.Error, userMustAct: false, healthPoints: 0));
        Assert.Equal(Tone.Success, PostCheck.CalmWhenNothingToDo(Tone.Success, userMustAct: false, healthPoints: 0));
    }

    [Fact]
    public void The_window_shows_the_calm_line_without_a_badge_with_Show_apps_on_Home_and_on_another_page()
    {
        OnSta(() =>
        {
            var window = NewWindow();
            var now = DateTime.UtcNow;
            var outcome = Diagnosis(now, ("Contoso Agent", "PACKAGING", "0x87D1041C"));
            Invoke(window, "ApplyHealth", new StatusInfo(), false, CompactLayoutTests.Health(), new DsregInfo(), false);
            foreach (var page in new[] { "Home", "Problems" })
            {
                Call(window, "ShowPage", PageValue(page), false);
                Call(window, "SetDiagnosis", AppDecisions.From(outcome, now), outcome);
                Invoke(window, "ShowFinal", outcome, false);
                var task = (System.Threading.Tasks.Task)Invoke(window, "ShowPostCheckStatusAsync", outcome, true);
                WaitFor(() => task.IsCompleted);
                Assert.Equal(System.Windows.Visibility.Collapsed, Get<Border>(window, "StatusWordBadge").Visibility);
                Assert.StartsWith("1 work app needs attention", Get<TextBlock>(window, "StatusLabel").Text, StringComparison.Ordinal);
                Assert.Equal(System.Windows.Visibility.Visible, Get<Button>(window, "StatusPageLink").Visibility);
            }

            // An app the user can retry: WARNING with the run's name.
            var retry = Diagnosis(now, ("Contoso Viewer", "RETRY-HELPS", "0x80070643"));
            Call(window, "SetDiagnosis", AppDecisions.From(retry, now), retry);
            Invoke(window, "ShowFinal", retry, false);
            Assert.Equal(Words.WarningBadge, Get<TextBlock>(window, "StatusWord").Text);
            Assert.Equal("App diagnosis", Get<TextBlock>(window, "StatusLabel").Text);
        });
    }
}

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.Serialization.Json;
using System.Text.RegularExpressions;
using EndpointToolbelt.App.Core;
using EndpointToolbelt.Engine.Diagnosis;
using EndpointToolbelt.Engine.Ime;
using PackageSheets = EndpointToolbelt.Engine.Support.PackageSheets;
using EndpointToolbelt.Platform;
using EndpointToolbelt.Protocol;
using Xunit;

namespace EndpointToolbelt.Tests;

/// <summary>
/// Acceptance tests for what the user and IT support see: a result claims only what the device
/// proves. The fixtures are synthetic; no service, live registry, network request, client log or
/// installed application is needed.
/// </summary>
public class FunctionalEvidenceTests
{
    private static readonly DateTime Now = new(2026, 12, 10, 10, 0, 0, DateTimeKind.Utc);
    private const string Id = "11111111-2222-3333-4444-555555555555";

    private static AppEvidence App(string intent = "required", string verdict = "RETRY-HELPS",
        string scope = "device", int revision = 3, int minutes = -5) => new()
    {
        DiagnosisId = "initial", AppId = Id, Name = "Contoso Viewer", Kind = "win32",
        Scope = scope, Intent = intent, Revision = revision, Verdict = verdict,
        ObservedText = Now.AddMinutes(minutes).ToString("o", CultureInfo.InvariantCulture),
    };

    private static AppFinding Decide(AppEvidence item, params AppEvidence[] others)
        => AppDecisions.Decide(item, new[] { item }.Concat(others).ToList(), Now, TimeZoneInfo.Utc);

    private static AppDiagnosis ReadAgain(params AppEvidence[] rows)
    {
        var outcome = new RunOutcome { RunId = "next", Result = ResultCode.Completed, ExitCode = 0 };
        foreach (var row in rows)
        {
            row.DiagnosisId = "next";
            outcome.Records.Add(new EngineRecord { Type = "app-diagnosis", App = row });
        }
        outcome.Records.Add(new EngineRecord
        {
            Type = "apps-diagnosis",
            Closing = new DiagnosisClose { Present = true, Records = rows.Length, Listed = rows.Length },
        });
        outcome.Records.Add(new EngineRecord { Type = "summary", Utc = Now.AddMinutes(40) });
        var result = AppDecisions.From(outcome, Now.AddMinutes(40), TimeZoneInfo.Utc);
        Assert.Equal(DiagnosisRunState.Finished, result.Run);
        return result;
    }

    private static PostCheckState AfterRetry(params AppEvidence[] rows)
    {
        var remedy = PostCheck.Remedy(Decide(App()), RemedyKind.RetryAppsAndPolicies, Now, "demo");
        return PostCheck.Compare(remedy, ReadAgain(rows)).State;
    }

    [Fact]
    public void A_new_detection_for_the_original_assignment_counts()
    {
        Assert.Equal(PostCheckState.Detected, AfterRetry(App(verdict: "OK", minutes: 10)));
    }

    [Fact]
    public void A_changed_device_revision_cannot_borrow_a_matching_user_revision()
    {
        var device = App(verdict: "OK", revision: 4, minutes: 1);
        var user = App(verdict: "OK", scope: "user", revision: 3, minutes: 10);
        Assert.Equal(PostCheckState.Unknown, AfterRetry(device, user));
    }

    [Fact]
    public void An_older_detection_cannot_prove_recovery_of_a_later_failure()
    {
        Assert.NotEqual(PostCheckState.Detected, AfterRetry(App(verdict: "OK", minutes: -15)));
    }

    [Fact]
    public void An_unchecked_user_rule_is_not_an_all_clear()
    {
        var item = App(verdict: "PACKAGING");
        item.Code = "0x87D1041C";
        item.RulesTotal = 1;
        item.RulesText = "Rule 1 of 1 not checked: a per-user rule.";
        item.RulesResultText = "notChecked";
        Assert.DoesNotContain("none fails now", Decide(item).Card().Detail);
    }

    [Fact]
    public void No_dependency_link_means_no_named_repair_target()
    {
        var unrelated = App("dependency", scope: "user");
        unrelated.Name = "Contoso Runtime";
        unrelated.AppId = "22222222-3333-4444-5555-666666666666";
        var result = Decide(App(verdict: "DEPENDENCY"), unrelated);
        Assert.DoesNotContain("It depends on " + unrelated.Name, result.Text);
        Assert.DoesNotContain("Select " + unrelated.Name, result.NextText);
    }

    private static AppEvidence WithTimer(string intent)
    {
        var item = App(intent);
        item.NextRetryText = Now.AddHours(2).ToString("o", CultureInfo.InvariantCulture);
        return item;
    }

    [Fact]
    public void Required_install_with_a_future_timer_shows_an_estimate()
    {
        var result = Decide(WithTimer("required"));
        Assert.Equal(AppCase.RetryPlanned, result.Case);
        Assert.Contains("estimate", result.Text);
    }

    [Fact]
    public void Available_failure_stays_in_Company_Portal_even_with_a_timer()
    {
        var item = WithTimer("available");
        Assert.Equal(AppNextStep.OpenCompanyPortal, Decide(item).Next);
        Assert.Empty(PostCheck.Retried(ReadAgain(item)));
    }

    [Fact]
    public void A_timer_without_known_assignment_does_not_promise_an_automatic_install()
    {
        Assert.NotEqual(AppCase.RetryPlanned, Decide(WithTimer("")).Case);
    }

    private static List<DiagnosisEvent> DetectionEvents(string verdict)
    {
        var apps = new AppStateReadout { Present = true };
        apps.Rows.Add(new AppStateRow
        {
            AppId = Id, ScopeId = AppState.DeviceScopeId, Intent = "Available",
            Verdict = verdict, ComplianceState = "Not detected", KeyWrittenUtc = Now,
        });
        var record = new CmTraceRecord
        {
            Utc = Now, Thread = 1,
            Message = "[Win32App][DetectionActionHandler] Detection for policy with id: " + Id
                + " resulted in action status: Success and detection state: NotDetected.",
        };
        var source = new DiagnosisSourceReference
        {
            Family = "AppWorkload", Name = "AppWorkload.log", Offset = 1,
            CreationUtc = Now.AddHours(-1).ToString("o", CultureInfo.InvariantCulture),
        };
        // Use the product's checked-in patterns, without a Windows file handle in this fixture.
        using var patterns = File.OpenRead(Path.Combine(EngineHarness.RepositoryRoot(), "src", "Engine", "ImeLogPatterns.json"));
        var table = (ImeLogPatternTable)new DataContractJsonSerializer(typeof(ImeLogPatternTable)).ReadObject(patterns);
        var rules = table.AppWorkload.Select(rule => new ImeAppRule
        {
            Id = rule.Id, Phase = rule.Phase, Result = rule.Result,
            Regex = new Regex(rule.Pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2)),
        }).ToList();
        Assert.Contains(rules, rule => rule.Phase == "Detection" && rule.Regex.IsMatch(record.Message));
        var observed = new List<DiagnosisEvent>();
        ImeAppEvents.Read(new[] { (record, source) }, rules, apps, (item, _) => observed.Add(item));
        return observed;
    }

    [Fact]
    public void An_unrequested_available_app_is_not_a_failed_install()
    {
        var current = AppState.Verdict(null, 2, 1, 0, null);
        Assert.Equal("AVAILABLE", current.Verdict);
        Assert.DoesNotContain(DetectionEvents(current.Verdict), item => item.Outcome == "failed");
    }

    [Fact]
    public void An_app_its_requirements_rule_out_is_not_a_failed_install()
    {
        // An update for an app that is not on the device: the IME's first detection does not find it,
        // then the requirement rules it out; nothing failed.
        Assert.DoesNotContain(DetectionEvents("NO-ACTION"), item => item.Outcome == "failed");
    }

    [Fact]
    public void A_requested_available_app_that_is_not_detected_still_failed()
    {
        Assert.Contains(DetectionEvents("RETRY-HELPS"), item => item.Outcome == "failed");
    }

    [Fact]
    public void The_workbook_does_not_schedule_a_portal_only_app()
    {
        var h = new EngineHarness();
        h.Clock.UtcNow = Now;
        var key = h.Services.ImePaths.Win32AppsKey + @"\" + AppState.DeviceScopeId + @"\GRS\hash";
        h.Registry.Put(key, Id, Now.AddMinutes(-5).ToString("o", CultureInfo.InvariantCulture));
        var run = h.NewRun();
        Assert.True(ImeLog.RetrySchedule(run).ContainsKey(Id));
        var apps = new AppStateReadout { Present = true };
        apps.Rows.Add(new AppStateRow
        {
            AppId = Id, ScopeId = AppState.DeviceScopeId, Intent = "Available", Verdict = "RETRY-HELPS",
        });
        var rows = PackageSheets.ImeLogSummaryRows(run, apps);
        Assert.DoesNotContain(rows, row => row.AppId == Id && !string.IsNullOrEmpty(row.NextRetryUtc));
    }

    [Fact]
    public void An_uninstall_assignment_and_an_unreadable_state_do_not_prove_absence()
    {
        var verdict = AppState.Verdict(null, 4, 4, 0, null);
        var item = App("uninstall", verdict.Verdict);
        item.State = verdict.State;
        Assert.NotEqual(AppObservation.NotInstalledAsAssigned, Decide(item).Observation);
    }

    [Fact]
    public void The_device_route_does_not_prove_the_user_route_works()
    {
        var target = new TargetResult { Target = ConnectivityTest.Management };
        target.Routes.Add(new RouteResult { Route = RouteKind.UserProxy, Outcome = RouteOutcome.ProxyAuthRequired, HttpStatus = 407 });
        target.Routes.Add(new RouteResult { Route = RouteKind.MachineProxy, Outcome = RouteOutcome.Answered, HttpStatus = 200 });
        Assert.NotEqual(HealthStatus.Pass, ConnectivityTest.HomeRow(target).Status);
    }

    private sealed class StillResetting : IOneDrive
    {
        public string Find() => "simulated";
        public bool IsRunning() => false;
        public IReadOnlyCollection<string> Running() => Array.Empty<string>();
        public ProgramRun Start(string path, string arguments, TimeSpan wait) => ProgramRun.StillRunning;
        public bool WaitUntilRunning(TimeSpan limit, IReadOnlyCollection<string> before) => false;
    }

    [Fact]
    public void A_running_reset_does_not_prove_a_restart()
    {
        var result = OneDriveReset.Run(new StillResetting());
        Assert.DoesNotContain("was reset and started again", OneDriveReset.Present(result).Card.Detail);
    }

    [Fact]
    public void A_missing_requested_device_report_must_be_accounted_for()
    {
        using var folder = new TestFolder();
        var input = folder.Combine("input.zip");
        using (var stream = File.Create(input))
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create))
        {
            archive.CreateEntry("placeholder.txt");
        }
        var result = SupportPackage.Save(new ReceivedFile { Path = input, Name = "input.zip" },
            folder.Path, Now, folder.Combine("missing.txt"), null, null, "", "");
        using var file = File.OpenRead(result.Path);
        using var zip = new ZipArchive(file, ZipArchiveMode.Read);
        Assert.Null(zip.GetEntry(SupportPackage.ReportEntry));
        Assert.Contains(SupportPackage.ReportEntry, result.NotAdded);
    }

    // --- A retry, followed to the words the user reads at the end --------------------------------

    /// <summary>Retry work apps and settings for the failed app of <paramref name="scope"/>, then the text after a new diagnosis of <paramref name="rows"/>.</summary>
    private static string DoneText(string scope, params AppEvidence[] rows)
    {
        var remedy = PostCheck.Remedy(Decide(App(scope: scope)), RemedyKind.RetryAppsAndPolicies, Now, "demo", "run0001");
        var checkedNow = PostCheck.Check(new[] { remedy }, ReadAgain(rows), Now.AddMinutes(40));
        Assert.Single(checkedNow);
        return ResultPresenter.RetryDone(0, 0, PostCheck.AfterRetry(PostCheck.RetryGroup(checkedNow, Now.AddMinutes(40)))).Text;
    }

    private static AppEvidence Ok(string scope = "device", int revision = 3, int? minutes = 10)
    {
        var row = App(verdict: "OK", scope: scope, revision: revision, minutes: minutes ?? 0);
        if (minutes == null) { row.ObservedText = ""; }
        return row;
    }

    [Fact]
    public void A_newer_detection_of_the_same_deployment_ends_in_Done()
    {
        Assert.StartsWith("Done.", DoneText("device", Ok()));
        Assert.StartsWith("Done.", DoneText("user", Ok("user")));
        // Detected for the device and for the user, the same revision: merged, and each scope still proves itself.
        Assert.StartsWith("Done.", DoneText("device", Ok(minutes: 10), Ok("user", minutes: 12)));
        Assert.StartsWith("Done.", DoneText("user", Ok(minutes: 12), Ok("user", minutes: 10)));
    }

    [Fact]
    public void Older_other_revision_or_other_scope_evidence_never_ends_in_Done()
    {
        Assert.DoesNotContain("Done", DoneText("device", Ok(minutes: -15)));
        Assert.DoesNotContain("Done", DoneText("device", Ok(revision: 4)));
        Assert.DoesNotContain("Done", DoneText("device", Ok("user")));
        Assert.DoesNotContain("Done", DoneText("user", Ok("device")));
        Assert.DoesNotContain("Done", DoneText("device", Ok(revision: 4, minutes: 1), Ok("user", minutes: 10)));
        Assert.DoesNotContain("Done", DoneText("user", Ok(minutes: 10), Ok("user", revision: 4, minutes: 1)));
        // The device failed again while the user is detected: two rows, and the device's failure counts.
        var failed = App(minutes: 10);
        failed.Code = "0x80070643";
        Assert.DoesNotContain("Done", DoneText("device", failed, Ok("user", minutes: 12)));
    }

    [Fact]
    public void The_same_record_time_counts_only_when_the_record_itself_changed_to_detected()
    {
        // The failure's own time, now detected: the IME rewrote the record without a new time (shared desktops).
        Assert.StartsWith("Done.", DoneText("device", Ok(minutes: -5)));
        // A record without a time that now says detected is the same kind of change in place.
        Assert.StartsWith("Done.", DoneText("device", Ok(minutes: null)));
        // The failure's own time, still failing: nothing new.
        Assert.DoesNotContain("Done", DoneText("device", App()));
    }

    // --- One judgement of the next attempt for the card, the ticket and the workbook ----------------

    private static string CardText(AppFinding finding)
    {
        var card = finding.Card();
        return string.Join(" ", card.Title, card.Detail, card.NextStep, card.Support);
    }

    [Theory]
    [InlineData("dependency")]
    [InlineData("")]
    [InlineData("uninstall")]
    [InlineData("available")]
    public void Only_a_failed_required_install_promises_an_automatic_attempt(string intent)
    {
        var finding = Decide(WithTimer(intent));
        Assert.NotEqual(AppCase.RetryPlanned, finding.Case);
        Assert.DoesNotContain("tries again by itself", CardText(finding));
        Assert.DoesNotContain("another attempt is planned", CardText(finding));
    }

    [Fact]
    public void An_unknown_assignment_says_the_next_attempt_is_not_known()
    {
        var finding = Decide(WithTimer(""));
        Assert.Equal(AppCase.InstallFailed, finding.Case);
        Assert.Contains("When the next attempt comes by itself is not known", CardText(finding));
    }

    [Fact]
    public void A_required_install_keeps_its_estimate_on_the_card_and_in_the_ticket()
    {
        var finding = Decide(WithTimer("required"));
        Assert.Equal(AppCase.RetryPlanned, finding.Case);
        Assert.Contains("tries again by itself around", CardText(finding));
        Assert.Contains("(an estimate)", CardText(finding));
    }

    private static List<EndpointToolbelt.Engine.Support.ImeLogSummaryRow> Workbook(string intent, string verdict)
    {
        var h = new EngineHarness();
        h.Clock.UtcNow = Now;
        var key = h.Services.ImePaths.Win32AppsKey + @"\" + AppState.DeviceScopeId + @"\GRS\hash";
        h.Registry.Put(key, Id, Now.AddMinutes(-5).ToString("o", CultureInfo.InvariantCulture));
        var apps = new AppStateReadout { Present = true };
        apps.Rows.Add(new AppStateRow { AppId = Id, ScopeId = AppState.DeviceScopeId, Intent = intent, Verdict = verdict });
        return PackageSheets.ImeLogSummaryRows(h.NewRun(), apps).Where(r => r.AppId == Id).ToList();
    }

    [Fact]
    public void The_workbook_estimates_only_a_failed_required_install_and_says_why_not_otherwise()
    {
        Assert.NotEqual("", Assert.Single(Workbook("Required", "RETRY-HELPS")).NextRetryUtc);
        var portal = Assert.Single(Workbook("Available", "RETRY-HELPS"));
        Assert.Equal("", portal.NextRetryUtc);
        Assert.Contains("offered in Company Portal", portal.Detail);
        var removal = Assert.Single(Workbook("Uninstall", "RETRY-HELPS"));
        Assert.Equal("", removal.NextRetryUtc);
        Assert.Contains("No retry estimate", removal.Detail);
    }

    // --- Detection rules: what was checked, what passed, what could not be checked -----------------

    private static string RulesCard(int total, params (string Line, string Result)[] rules)
    {
        var item = App(verdict: "PACKAGING");
        item.Code = "0x87D1041C";
        item.RulesTotal = total;
        item.RulesText = string.Join("\n", rules.Select(r => r.Line));
        item.RulesResultText = string.Join(",", rules.Select(r => r.Result));
        return Decide(item).Card().Detail;
    }

    [Fact]
    public void A_passing_rule_next_to_an_unchecked_one_is_no_all_clear()
    {
        var text = RulesCard(2, ("Rule 1 passes (file): notes.exe exists.", "pass"), ("Rule 2 not checked (registry): a per-user rule.", "notChecked"));
        Assert.DoesNotContain("None fails now", text);
        Assert.Contains("1 rule of 2 checked: 1 passes, 0 fail, 1 not checked.", text);
        Assert.Contains("Not checked: Rule 2 not checked (registry): a per-user rule.", text);
    }

    [Fact]
    public void A_failing_rule_stays_visible_when_another_could_not_be_checked()
    {
        var text = RulesCard(2, ("Rule 1 fails (file): notes.exe is missing.", "fail"), ("Rule 2 not checked (registry): a per-user rule.", "notChecked"));
        Assert.Contains("Rule 1 fails (file): notes.exe is missing.", text);
        Assert.Contains("1 rule of 2 checked: 0 pass, 1 fails, 1 not checked.", text);
        Assert.Contains("Not checked: Rule 2", text);
    }

    [Fact]
    public void A_list_cut_after_ten_rules_is_no_all_clear()
    {
        var rules = Enumerable.Range(1, 10).Select(i => ("Rule " + i + " passes (file): ok.", "pass")).ToArray();
        var text = RulesCard(12, rules);
        Assert.DoesNotContain("None fails now", text);
        Assert.Contains("10 rules of 12 checked: 10 pass, 0 fail, 2 not checked.", text);
    }

    [Fact]
    public void Only_a_whole_list_without_a_failure_reads_as_clear()
    {
        var text = RulesCard(2, ("Rule 1 passes (file): ok.", "pass"), ("Rule 2 passes (registry): ok.", "pass"));
        Assert.Contains("2 rules of 2 checked: 2 pass, 0 fail. None fails now.", text);
    }

    // --- A blocking dependency without a recorded link ----------------------------------------------

    private static AppEvidence Dependency(string name, string id, string scope = "device")
    {
        var d = App("dependency", scope: scope);
        d.Name = name;
        d.AppId = id;
        return d;
    }

    [Fact]
    public void Two_separate_chains_name_no_cause_and_read_the_same_in_any_order()
    {
        var viewer = App(verdict: "DEPENDENCY");
        var chat = App(verdict: "DEPENDENCY");
        chat.Name = "Contoso Chat";
        chat.AppId = "33333333-4444-5555-6666-777777777777";
        var runtime = Dependency("Contoso Runtime", "22222222-3333-4444-5555-666666666666");
        var codecs = Dependency("Contoso Codecs", "44444444-5555-6666-7777-888888888888");
        var list = new List<AppEvidence> { viewer, chat, runtime, codecs };
        var forward = AppDecisions.Decide(viewer, list, Now, TimeZoneInfo.Utc);
        list.Reverse();
        var backward = AppDecisions.Decide(viewer, list, Now, TimeZoneInfo.Utc);

        Assert.Equal(forward.Text, backward.Text);
        Assert.Equal(forward.NextText, backward.NextText);
        Assert.Equal(AppNextStep.CopyForIt, forward.Next);
        Assert.DoesNotContain("It depends on", forward.Text);
        Assert.Contains("your IT support can see it in Intune", forward.Text);
        Assert.Contains("Not confirmed: Contoso Codecs, Contoso Runtime are in this list", forward.Text);
        Assert.DoesNotContain("Select", forward.NextText);
    }

    [Fact]
    public void A_dependency_of_another_assignment_is_not_named_at_all()
    {
        var result = Decide(App(verdict: "DEPENDENCY"), Dependency("Contoso Runtime", "22222222-3333-4444-5555-666666666666", "user"));
        Assert.DoesNotContain("Contoso Runtime", result.Text);
        Assert.Contains("This device does not record which app that is", result.Text);
    }

    // --- The device report in a new support package ---------------------------------------------------

    private static string Input(TestFolder folder, string name)
    {
        var input = folder.Combine(name);
        using var stream = File.Create(input);
        using var archive = new ZipArchive(stream, ZipArchiveMode.Create);
        archive.CreateEntry("placeholder.txt");
        return input;
    }

    private static string Entry(string zipPath, string name)
    {
        using var zip = ZipFile.OpenRead(zipPath);
        var entry = zip.GetEntry(name);
        if (entry == null) { return null; }
        using var reader = new StreamReader(entry.Open());
        return reader.ReadToEnd();
    }

    [Fact]
    public void A_new_report_goes_in_even_when_an_old_read_only_report_file_is_there()
    {
        using var folder = new TestFolder();
        var old = folder.Combine("HealthReport.txt");
        File.WriteAllText(old, "Report of last week");
        File.SetAttributes(old, FileAttributes.ReadOnly);
        try
        {
            var result = SupportPackage.Save(new ReceivedFile { Path = Input(folder, "in.zip"), Name = "in.zip" }, folder.Combine("out"), Now,
                old, null, null, "", "", null, "Report of today");
            Assert.Empty(result.NotAdded);
            var report = Entry(result.Path, SupportPackage.ReportEntry);
            Assert.Contains("Report of today", report);
            Assert.DoesNotContain("last week", report);
            Assert.Null(Entry(result.Path, SupportPackage.NotAddedEntry));
            Assert.Equal(Tone.Success, SupportPackage.Shown(false, result.NotAdded).Tone);
        }
        finally { File.SetAttributes(old, FileAttributes.Normal); }
    }

    [Fact]
    public void A_package_without_its_report_says_so_inside_the_zip_and_on_screen()
    {
        using var folder = new TestFolder();
        var result = SupportPackage.Save(new ReceivedFile { Path = Input(folder, "in.zip"), Name = "in.zip" }, folder.Combine("out"), Now,
            null, null, null, "", "", null, null);
        Assert.Null(Entry(result.Path, SupportPackage.ReportEntry));
        Assert.Contains("- " + SupportPackage.ReportEntry, Entry(result.Path, SupportPackage.NotAddedEntry));
        // The parts that could be added are kept.
        Assert.NotNull(Entry(result.Path, "placeholder.txt"));
        var shown = SupportPackage.Shown(false, result.NotAdded);
        Assert.Equal(Tone.Warning, shown.Tone);
        Assert.Contains("parts are missing", shown.Status);
        Assert.Equal(FindingSeverity.Warning, shown.Severity);
    }

    [Fact]
    public void Two_packages_in_a_row_each_carry_only_their_own_report()
    {
        using var folder = new TestFolder();
        var first = SupportPackage.Save(new ReceivedFile { Path = Input(folder, "one.zip"), Name = "one.zip" }, folder.Combine("out"), Now,
            null, null, null, "", "", null, "First report");
        var second = SupportPackage.Save(new ReceivedFile { Path = Input(folder, "two.zip"), Name = "two.zip" }, folder.Combine("out"), Now,
            null, null, null, "", "", null, null);
        Assert.NotEqual(first.Path, second.Path);
        Assert.Contains("First report", Entry(first.Path, SupportPackage.ReportEntry));
        Assert.Null(Entry(second.Path, SupportPackage.ReportEntry));
        Assert.Contains(SupportPackage.ReportEntry, second.NotAdded);
    }

    // --- A removal: unknown, waiting and proven absent stay apart ----------------------------------

    private static AppEvidence Removal(string verdict, string state, int minutes = -5, string code = "")
    {
        var item = App("uninstall", verdict, minutes: minutes);
        item.State = state;
        item.Code = code;
        return item;
    }

    [Fact]
    public void A_removal_without_a_detection_result_or_with_a_read_error_is_not_confirmed()
    {
        foreach (var (compliance, why) in new[] { ((int?)null, "no detection result"), (4, "a compliance error") })
        {
            var verdict = AppState.Verdict(null, compliance, 4, 0, null);
            var finding = Decide(Removal(verdict.Verdict, verdict.State));
            Assert.True(finding.Observation == AppObservation.Unknown, why);
            Assert.Contains("removal not confirmed", finding.Title);
        }
    }

    [Fact]
    public void A_removal_still_detected_waits_and_one_not_detected_is_proven_absent()
    {
        var still = AppState.Verdict(null, 1, 4, 0, null);
        Assert.Equal(AppCase.WaitingForRemoval, Decide(Removal(still.Verdict, still.State)).Case);
        var gone = AppState.Verdict(null, 2, 4, 0, null);
        Assert.Equal(AppObservation.NotInstalledAsAssigned, Decide(Removal(gone.Verdict, gone.State)).Observation);
    }

    [Fact]
    public void A_retried_removal_that_now_succeeded_reads_App_removed_and_ends_in_Done()
    {
        var failed = Removal("RETRY-HELPS", "uninstall failed", code: "0x80070643");
        Assert.Equal(AppCase.RemovalFailed, Decide(failed).Case);
        var remedy = PostCheck.Remedy(Decide(failed), RemedyKind.RetryAppsAndPolicies, Now, "demo", "run0002");
        Assert.Equal("uninstall", remedy.Intent);

        var removed = AppState.Verdict(1000, 2, 4, 0, null);
        var after = ReadAgain(Removal(removed.Verdict, removed.State, minutes: 10));
        var (state, _, _) = PostCheck.Compare(remedy, after);
        Assert.Equal(PostCheckState.Detected, state);
        var shown = PostCheck.Overlay(after, new[] { remedy }, Now.AddMinutes(40), TimeZoneInfo.Utc).Apps.Single();
        Assert.StartsWith("App removed:", shown.Title);
        Assert.Equal("App removed", PostCheck.Word(shown));
        var checkedNow = PostCheck.Check(new[] { remedy }, after, Now.AddMinutes(40));
        Assert.StartsWith("Done.", ResultPresenter.RetryDone(0, 0, PostCheck.AfterRetry(checkedNow)).Text);
    }

    [Fact]
    public void A_retry_whose_app_is_now_assigned_the_other_way_is_not_known()
    {
        var remedy = PostCheck.Remedy(Decide(App()), RemedyKind.RetryAppsAndPolicies, Now, "demo", "run0003");
        var gone = AppState.Verdict(null, 2, 4, 0, null);
        var (state, reason, _) = PostCheck.Compare(remedy, ReadAgain(Removal(gone.Verdict, gone.State, minutes: 10)));
        Assert.Equal(PostCheckState.Unknown, state);
        Assert.Equal(PostCheckReason.IntentChanged, reason);
    }
}

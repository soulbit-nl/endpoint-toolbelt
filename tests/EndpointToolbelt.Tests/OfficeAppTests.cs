using System;
using System.Collections.Generic;
using System.Linq;
using EndpointToolbelt.App.Core;
using EndpointToolbelt.Engine;
using EndpointToolbelt.Engine.Actions;
using EndpointToolbelt.Engine.Ime;
using Xunit;

namespace EndpointToolbelt.Tests;

/// <summary>
/// Microsoft 365 Apps in the work apps, read-only: the Office CSP's installation records, what Click-to-Run has and
/// the failed commands in the MDM admin log, judged into one row per installation; the statuses of Microsoft's table in
/// words with one step each; an installation that succeeded while Intune keeps sending it handed to IT; and the card's
/// facts. The configuration XML never leaves the engine.
/// </summary>
public class OfficeAppTests
{
    private const string Install = "office-install-one";
    private const string RecordKey = OfficeApps.RecordsKey + "\\" + Install;
    private const string Config = "<Configuration><Add OfficeClientEdition=\"64\" Channel=\"Current\"><Product ID=\"O365ProPlusRetail\"><Language ID=\"en-us\" /></Product></Add>"
        + "<Property Name=\"SharedComputerLicensing\" Value=\"0\" /><Remove><Product ID=\"Groove\" /></Remove></Configuration>";
    private static readonly DateTime Now = new(2026, 12, 4, 12, 0, 0, DateTimeKind.Utc);
    private static readonly TimeZoneInfo Zone = TimeZoneInfo.CreateCustomTimeZone("Office app test zone", TimeSpan.FromHours(1), "Office app test zone", "Office app test zone");

    private readonly EngineHarness _h = new();

    public OfficeAppTests()
    {
        _h.Clock.UtcNow = Now;
    }

    private void Record(object status, object finalStatus, string config = Config, string id = Install)
    {
        var key = OfficeApps.RecordsKey + "\\" + id;
        _h.Registry.Put(key, "", config);
        if (status != null) { _h.Registry.Put(key, "Status", status); }
        if (finalStatus != null) { _h.Registry.Put(key, "FinalStatus", finalStatus); }
    }

    /// <summary>Add commands on the installation that the device answered "already exists" (0x82AA0002).</summary>
    private void AlreadyExists(int count, string id = Install, string command = "Add", string result = "0x82aa0002", double hoursApart = 1)
    {
        var list = Enumerable.Range(0, count).Select(i =>
        {
            var e = FakeMdmEvents.New(454, 500 + i, Now.AddHours(-0.5 - hoursApart * i), ("CommandType", command), ("CSPURI", "./Device/Vendor/MSFT/Office/Installation/" + id), ("Result", result));
            e.Level = 2;
            return e;
        }).ToList();
        var previous = _h.MdmEvents.LevelEvents;
        _h.MdmEvents.LevelEvents = log => previous(log).Concat(list).ToList();
    }

    private void ClickToRun(string products = "O365ProPlusRetail", string version = "16.0.18129.20158")
    {
        _h.Registry.Put(OfficeApps.ClickToRunKey, "ProductReleaseIds", products);
        _h.Registry.Put(OfficeApps.ClickToRunKey, "VersionToReport", version);
    }

    private void Failures(int count, string id = Install, string processId = "1", double hoursApart = 8, double startHoursAgo = 8)
    {
        var list = Enumerable.Range(0, count).Select(i =>
        {
            var e = FakeMdmEvents.New(454, 100 + i, Now.AddHours(-startHoursAgo - hoursApart * i), ("CSPURI", "./Device/Vendor/MSFT/Office/Installation/" + id + "/install"), ("Result", "0x86000002"));
            e.Level = 2;
            e.ProcessId = processId;
            return e;
        }).ToList();
        var previous = _h.MdmEvents.LevelEvents;
        _h.MdmEvents.LevelEvents = log => previous(log).Concat(list).ToList();
    }

    private List<JsonNode> Run()
    {
        var run = _h.NewRun("diag0158", "DiagnoseApps");
        Assert.Equal(EngineExitCode.Success, new DiagnoseAppsHandler().Run(run));
        return _h.Records("app-diagnosis").Where(a => a.Str("kind") == "office").ToList();
    }

    // --- Engine: the record, Click-to-Run and the log, judged -----------------------------------------------

    [Fact]
    public void An_installation_that_succeeded_is_one_installed_row_with_the_version_and_no_configuration()
    {
        Record(0, 70);
        ClickToRun();
        var app = Assert.Single(Run());
        Assert.Equal(Install, app.Str("app"));
        Assert.Equal("Microsoft 365 Apps", app.Str("name"));
        Assert.Equal("device", app.Str("scope"));
        Assert.Equal("OK", app.Str("verdict"));
        Assert.Equal("installed, version 16.0.18129.20158", app.Str("state"));
        Assert.Equal("16.0.18129.20158", app.Str("version"));
        Assert.Equal("true", app.Str("installed"));
        Assert.Equal("0", app.Str("failures"));
        Assert.Equal("1", Assert.Single(_h.Records("apps-diagnosis")).Str("office"));
        Assert.Equal("DIAG-APPS-OK", _h.Records("finding").Last().Str("id"));
        Assert.Contains("1 Microsoft 365 Apps installation record", _h.Records("finding").Last().Str("detail"), StringComparison.Ordinal);
        Assert.Empty(_h.Records("change"));
        var everything = string.Join("\n", _h.Lines);
        Assert.DoesNotContain("SharedComputerLicensing", everything, StringComparison.Ordinal);
        Assert.DoesNotContain("O365ProPlusRetail", everything, StringComparison.Ordinal);
    }

    [Fact]
    public void Intune_sending_an_installation_that_succeeded_again_and_again_needs_attention()
    {
        Record(0, 70);
        ClickToRun();
        Failures(14);
        var app = Assert.Single(Run());
        Assert.Equal("UNKNOWN", app.Str("verdict"));
        Assert.Equal("true", app.Str("repeats"));
        Assert.Equal("14", app.Str("failures"));
        Assert.Equal("2026-12-04T04:00:00Z", app.Str("faillast"));
        Assert.Equal("2026-11-29T20:00:00Z", app.Str("failfirst"));
        Assert.Contains("Intune sent it again and the device answered with an error 14 times in the last 7 days", app.Str("state"), StringComparison.Ordinal);
        Assert.Equal("DIAG-APPS-ATTENTION", _h.Records("finding").Last().Str("id"));
    }

    [Fact]
    public void A_run_again_with_Office_already_installed_counts_as_repeating_but_a_first_run_waits()
    {
        // Status 997 and no FinalStatus: a run goes on. With Office already there and the command failing again and
        // again, it is the same pattern; without Office it is a first installation that is still running.
        Record(997, null);
        ClickToRun();
        Failures(5);
        var again = Assert.Single(Run());
        Assert.Equal("UNKNOWN", again.Str("verdict"));
        Assert.StartsWith("the installation runs again; Office is installed (version 16.0.18129.20158)", again.Str("state"), StringComparison.Ordinal);

        var first = new EngineHarness();
        first.Clock.UtcNow = Now;
        first.Registry.Put(RecordKey, "", Config);
        first.Registry.Put(RecordKey, "Status", 997);
        var run = first.NewRun("diag0159", "DiagnoseApps");
        new DiagnoseAppsHandler().Run(run);
        var row = Assert.Single(first.Records("app-diagnosis"));
        Assert.Equal("IN-PROGRESS", row.Str("verdict"));
        Assert.Equal("being installed", row.Str("state"));
    }

    [Fact]
    public void A_few_failed_commands_or_ones_from_a_user_session_or_another_installation_do_not_count()
    {
        Record(0, 70);
        ClickToRun();
        Failures(2);
        Failures(9, processId: "4242");
        Failures(9, id: "other-installation");
        _h.ProcessControl.Sessions[4242] = 1;
        var app = Assert.Single(Run());
        Assert.Equal("OK", app.Str("verdict"));
        Assert.Equal("2", app.Str("failures"));
        Assert.Equal("false", app.Str("repeats"));
    }

    [Fact]
    public void Failures_that_stopped_before_a_later_success_or_the_errors_of_one_long_run_do_not_count()
    {
        // Failed on the first day, succeeded later, quiet since: the newest failure is more than 24 hours old.
        Record(0, 70);
        ClickToRun();
        Failures(6, startHoursAgo: 100);
        Assert.Equal("OK", Assert.Single(Run()).Str("verdict"));

        // One update of an installed Office that logs a few errors within an hour: not Intune sending it again.
        var update = new OfficeAppTests();
        update.Record(997, null);
        update.ClickToRun();
        update.Failures(5, hoursApart: 0.2, startHoursAgo: 0.5);
        var row = Assert.Single(update.Run());
        Assert.Equal("IN-PROGRESS", row.Str("verdict"));
        Assert.Equal("false", row.Str("repeats"));
    }

    [Fact]
    public void A_braced_id_in_the_log_matches_its_record_and_a_large_decimal_status_is_read()
    {
        Record("2147500037", "60");
        Failures(3, id: "{" + Install + "}");
        var app = Assert.Single(Run());
        Assert.Equal("3", app.Str("failures"));
        Assert.Equal("the installation failed: E_FAIL (status 0x80004005)", app.Str("state"));
    }

    [Fact]
    public void A_failed_removal_reads_as_a_removal()
    {
        var f = Card(() => Record(unchecked((int)0x8000FFFF), 60, "<Configuration><Remove All=\"TRUE\" /></Configuration>"));
        Assert.Equal("Microsoft 365 Apps: the removal failed", f.Title);
        Assert.StartsWith("The Office removal Intune sent failed (the removal failed: E_UNEXPECTED (status 0x8000FFFF)).", f.Text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(17006, "ERROR_SCENARIO_CANCELLED (status 17006)", "wait")]
    [InlineData(1460, "ERROR_TIMEOUT (status 1460)", "connectivity")]
    [InlineData(17000, "ERROR_PROCESSPOOL_INITIALIZATION (status 17000)", "restart")]
    [InlineData(1603, "ERROR_INSTALL_FAILURE (status 1603)", "it")]
    [InlineData(unchecked((int)0x80004005), "E_FAIL (status 0x80004005)", "it")]
    [InlineData(4321, "status 4321", "it")]
    public void A_failed_installation_names_its_status_and_its_step(int status, string name, string next)
    {
        Record(status, 60);
        var app = Assert.Single(Run());
        Assert.Equal("RETRY-HELPS", app.Str("verdict"));
        Assert.Equal("the installation failed: " + name, app.Str("state"));
        Assert.Equal(next, app.Str("codenext"));
        Assert.Equal(status == 1460, app.Str("download") == "true");
    }

    [Fact]
    public void A_failure_counts_even_with_many_failed_commands()
    {
        Record(17004, 60);
        ClickToRun();
        Failures(8);
        var app = Assert.Single(Run());
        Assert.Equal("RETRY-HELPS", app.Str("verdict"));
        Assert.Equal("false", app.Str("repeats"));
        Assert.Contains("Office is installed", app.Str("state"), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null, null, "NO-STATE", "no status recorded")]
    [InlineData("997", null, "IN-PROGRESS", "being installed")]
    [InlineData(null, "42", "UNKNOWN", "final status 42, status none")]
    public void Other_records_read_as_they_are(string status, string finalStatus, string verdict, string state)
    {
        Record(status, finalStatus);
        var app = Assert.Single(Run());
        Assert.Equal(verdict, app.Str("verdict"));
        Assert.Equal(state, app.Str("state"));
    }

    [Fact]
    public void A_configuration_that_only_removes_Office_is_a_removal()
    {
        Record(0, 70, "<Configuration><Remove All=\"TRUE\" /></Configuration>");
        var app = Assert.Single(Run());
        Assert.Equal("uninstall", app.Str("intent"));
        Assert.Equal("removed", app.Str("state"));
    }

    [Fact]
    public void Only_products_under_Add_must_be_installed_and_a_bad_configuration_has_none()
    {
        var (products, removes) = OfficeApps.Configuration(Config);
        Assert.Equal(new[] { "O365ProPlusRetail" }, products);
        Assert.True(removes);
        Assert.Empty(OfficeApps.Configuration("<Configuration><Add>").Products);
        Assert.Empty(OfficeApps.Configuration("<!DOCTYPE x [<!ENTITY e \"x\">]><Configuration><Add><Product ID=\"&e;\" /></Add></Configuration>").Products);
        Assert.Empty(OfficeApps.Configuration(null).Products);

        // Click-to-Run lacks a product: not installed, so no version either.
        Record(0, 70, "<Configuration><Add><Product ID=\"O365ProPlusRetail\" /><Product ID=\"VisioProRetail\" /></Add></Configuration>");
        ClickToRun();
        var app = Assert.Single(Run());
        Assert.Equal("", app.Str("version"));
        Assert.Equal("installed", app.Str("state"));
    }

    [Fact]
    public void A_record_key_that_is_not_an_installation_id_is_skipped_and_no_key_means_no_row()
    {
        Assert.Empty(Run());
        _h.Registry.Put(OfficeApps.RecordsKey + "\\not an id!", "Status", 0);
        Assert.Empty(Run());
        Assert.Equal(Install, OfficeApps.InstallationId("./Vendor/MSFT/Office/Installation/" + Install + "/install"));
        Assert.Equal(Install, OfficeApps.InstallationId("./User/Vendor/MSFT/Office/Installation/" + Install));
        Assert.Null(OfficeApps.InstallationId("./Vendor/MSFT/Office/Installation/..\\x/install"));
        Assert.Null(OfficeApps.InstallationId("./Vendor/MSFT/Policy/Config/Defender/AllowRealtimeMonitoring"));
    }

    [Fact]
    public void An_unreadable_log_keeps_the_row_without_failures()
    {
        Record(0, 70);
        _h.MdmEvents.LevelEvents = _ => throw new InvalidOperationException("The channel cannot be read.");
        var app = Assert.Single(Run());
        Assert.Equal("OK", app.Str("verdict"));
        Assert.Contains(_h.Lines, l => l.Contains("The MDM admin log could not be read for the Office installation"));
    }

    [Fact]
    public void Every_status_of_Microsofts_table_has_a_meaning_and_a_known_step()
    {
        foreach (var pair in OfficeApps.Codes)
        {
            var (status, code) = (pair.Key, pair.Value);
            Assert.NotEmpty(code.Meaning);
            Assert.Contains(code.Next, new[] { "it", "wait", "connectivity", "restart" });
            Assert.NotEmpty(code.Step);
            Assert.Equal(status, OfficeApps.ParseCode(OfficeApps.CodeText(status)));
        }
        Assert.Equal(15, OfficeApps.Codes.Count);
    }

    // --- App: the card ---------------------------------------------------------------------------------------

    private AppFinding Card(Action arrange)
    {
        arrange();
        Assert.Single(Run());
        var line = Assert.Single(_h.Lines, l => JsonNode.Parse(l) is JsonNode n && n.Str("type") == "app-diagnosis" && n.Str("kind") == "office");
        var app = EngineRecord.Parse(line).App;
        Assert.True(app.IsOffice);
        return AppDecisions.Decide(app, new[] { app }, Now, Zone);
    }

    [Fact]
    public void Installed_reads_as_installed_with_its_facts()
    {
        var f = Card(() => { Record(0, 70); ClickToRun(); });
        Assert.Equal(AppCase.Detected, f.Case);
        Assert.Equal("Microsoft 365 Apps: installed", f.Title);
        Assert.Equal(AppNextStep.None, f.Next);
        var facts = AppDecisions.DetailFacts(f, Zone).ToDictionary(x => x.Label, x => x.Value);
        Assert.Equal("Microsoft 365 Apps (Office CSP)", facts["Type"]);
        Assert.Equal(Install, facts["Installation"]);
        Assert.Equal("16.0.18129.20158", facts["Version installed"]);
        Assert.Equal("this device", facts["Installs for"]);
        Assert.False(facts.ContainsKey("Sent again"));
        Assert.False(AppDecisions.HasPortalPage(f));
    }

    [Fact]
    public void Sent_again_and_again_goes_to_IT_with_the_count_and_the_assignment_to_check()
    {
        var f = Card(() => { Record(0, 70); ClickToRun(); Failures(14); });
        Assert.Equal(AppCase.InstallFailed, f.Case);
        Assert.Equal(AppObservation.Failed, f.Observation);
        Assert.Equal(AppNextStep.CopyForIt, f.Next);
        Assert.Equal("Microsoft 365 Apps: Intune sends the installation again", f.Title);
        Assert.Contains("Office is installed (version 16.0.18129.20158). Intune sent the installation again and the device answered with an error", f.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("keeps sending", f.Text, StringComparison.Ordinal);
        Assert.Contains("14 times in the last 7 days, the newest 2026-12-04 05:00 (UTC+01:00)", f.Text, StringComparison.Ordinal);
        Assert.Contains("Nothing on this device changes that.", f.Text, StringComparison.Ordinal);
        var it = f.Card().Support;
        Assert.Contains("Check the Microsoft 365 Apps assignments in Intune", it, StringComparison.Ordinal);
        Assert.Contains("./Vendor/MSFT/Office/Installation/" + Install, it, StringComparison.Ordinal);
        Assert.EndsWith("Office CSP installation " + Install + ", version 16.0.18129.20158 installed.", it, StringComparison.Ordinal);
        var facts = AppDecisions.DetailFacts(f, Zone).ToDictionary(x => x.Label, x => x.Value);
        Assert.StartsWith("14 times with an error in the last 7 days, from ", facts["Sent again"], StringComparison.Ordinal);
        // Retry work apps and settings does not retry it: the IME does not install Office.
        Assert.True(f.App.IsMdmLob);
    }

    [Fact]
    public void Open_Office_apps_say_to_close_them_and_wait()
    {
        var f = Card(() => Record(17006, 60));
        Assert.Equal(AppNextStep.Wait, f.Next);
        Assert.Equal("Microsoft 365 Apps: the installation could not finish", f.Title);
        Assert.Contains("ERROR_SCENARIO_CANCELLED: open Office apps blocked the installation.", f.Text, StringComparison.Ordinal);
        Assert.StartsWith("Close Word, Excel, Outlook, PowerPoint", f.NextText, StringComparison.Ordinal);
    }

    [Fact]
    public void A_download_failure_leads_to_the_connection_check_and_a_restart_code_to_a_restart()
    {
        Assert.Equal(AppNextStep.ConnectivityTest, Card(() => Record(1460, 60)).Next);
        var restart = new OfficeAppTests();
        Assert.Equal(AppNextStep.Restart, restart.Card(() => restart.Record(17000, 60)).Next);
    }

    [Fact]
    public void A_prerequisite_failure_hands_over_to_IT_with_the_record()
    {
        var f = Card(() => { Record(1603, 60); ClickToRun(); });
        Assert.Equal(AppNextStep.CopyForIt, f.Next);
        Assert.Equal("Microsoft 365 Apps: the installation failed", f.Title);
        Assert.Contains("an MSI version of Office", f.Text, StringComparison.Ordinal);
        Assert.Equal("Office CSP record: the installation failed: ERROR_INSTALL_FAILURE (status 1603); Office is installed (version 16.0.18129.20158).", f.Record);
    }

    [Fact]
    public void A_running_installation_waits()
    {
        var f = Card(() => Record(997, null));
        Assert.Equal(AppCase.InProgress, f.Case);
        Assert.Equal(AppNextStep.Wait, f.Next);
        Assert.Equal("Microsoft 365 Apps: being installed", f.Title);
    }

    // --- "Already exists" answers and one verdict for the device ------------------------------------------------

    private const string Other = "office-install-two";

    /// <summary>The one Microsoft 365 Apps record of the run the card was made from.</summary>
    private JsonNode Office() => Assert.Single(_h.Records("app-diagnosis"), a => a.Str("kind") == "office");

    [Fact]
    public void Add_commands_answered_already_exists_are_no_failures()
    {
        // Dozens of Adds answered 0x82AA0002 on an installation that succeeded: the device has it; nothing repeats.
        var f = Card(() => { Record(0, 70); ClickToRun(); AlreadyExists(40, hoursApart: 4); });
        var app = Office();
        Assert.Equal("OK", app.Str("verdict"));
        Assert.Equal("0", app.Str("failures"));
        Assert.Equal("40", app.Str("exists"));
        Assert.Equal("false", app.Str("repeats"));
        Assert.Equal("DIAG-APPS-OK", _h.Records("finding").Last().Str("id"));
        Assert.Equal("Microsoft 365 Apps: installed", f.Title);
        Assert.Equal(AppNextStep.None, f.Next);
        Assert.DoesNotContain("sending", f.Text, StringComparison.Ordinal);
        var facts = AppDecisions.DetailFacts(f, Zone).ToDictionary(x => x.Label, x => x.Value);
        Assert.False(facts.ContainsKey("Sent again"));
        Assert.StartsWith("40 times in the last 7 days an Add was answered 0x82AA0002", facts["Already exists"], StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Add", "0x82AA0002", true)]
    [InlineData("Replace or Add", "0x82aa0002", true)]
    [InlineData("Add", "-2102788094", true)]
    [InlineData("Delete", "0x82AA0002", false)]
    [InlineData("Replace", "0x82AA0002", false)]
    [InlineData("Add", "0x86000002", false)]
    [InlineData("Additional", "0x82AA0002", false)]
    public void Only_an_Add_answered_already_exists_is_the_harmless_answer(string command, string result, bool harmless)
    {
        var e = FakeMdmEvents.New(454, 1, Now, ("CommandType", command), ("CSPURI", "./Vendor/MSFT/Office/Installation/" + Install), ("Result", result));
        Assert.Equal(harmless, OfficeApps.IsAlreadyExistsAnswer(e));
        Assert.False(OfficeApps.IsAlreadyExistsAnswer(FakeMdmEvents.New(454, 2, Now, ("Result", "0x82AA0002"))));
        Assert.False(OfficeApps.IsAlreadyExistsAnswer(null));
    }

    [Fact]
    public void Real_failures_still_repeat_next_to_already_exists_answers()
    {
        Record(0, 70);
        ClickToRun();
        Failures(4);
        AlreadyExists(30);
        var app = Assert.Single(Run());
        Assert.Equal("UNKNOWN", app.Str("verdict"));
        Assert.Equal("true", app.Str("repeats"));
        Assert.Equal("4", app.Str("failures"));
        Assert.Equal("30", app.Str("exists"));
        Assert.Contains("an error 4 times in the last 7 days", app.Str("state"), StringComparison.Ordinal);
    }

    [Fact]
    public void Office_installed_with_another_installation_that_failed_is_one_calm_row_for_IT()
    {
        var f = Card(() =>
        {
            Record(0, 70);
            Record(17002, 60, id: Other);
            ClickToRun();
            AlreadyExists(25, id: Install);
        });
        var record = Office();
        Assert.Equal(Install, record.Str("app"));
        Assert.Equal("OK", record.Str("verdict"));
        Assert.Equal("1", record.Str("others"));
        Assert.Equal("ERROR_COMPLETING_SCENARIO (status 17002)", record.Str("otherfailed"));
        Assert.Equal("1", Assert.Single(_h.Records("apps-diagnosis")).Str("office"));
        Assert.Contains("2 Microsoft 365 Apps installation records", _h.Records("finding").Last().Str("detail"), StringComparison.Ordinal);
        Assert.Equal("DIAG-APPS-OK", _h.Records("finding").Last().Str("id"));

        Assert.Equal(AppCase.Detected, f.Case);
        Assert.Equal(AppObservation.Detected, f.Observation);
        Assert.Equal(FindingSeverity.Info, f.Severity);
        Assert.Equal(AppNextStep.CopyForIt, f.Next);
        Assert.False(f.NeedsAttention);
        Assert.Equal("Microsoft 365 Apps: installed", f.Title);
        Assert.Contains("another Microsoft 365 Apps installation from Intune failed (ERROR_COMPLETING_SCENARIO (status 17002)); Office itself is not affected", f.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("keeps sending", f.Text, StringComparison.Ordinal);
        Assert.StartsWith("Nothing to do for Office.", f.NextText, StringComparison.Ordinal);
        Assert.StartsWith("Another Microsoft 365 Apps installation from Intune failed (ERROR_COMPLETING_SCENARIO (status 17002)), while Office is installed through installation " + Install, f.Support, StringComparison.Ordinal);
        Assert.Contains("Check for two Microsoft 365 Apps apps or assignments in Intune", f.Support, StringComparison.Ordinal);
        Assert.Contains("Other Office CSP records: installation " + Other + ": the installation failed: ERROR_COMPLETING_SCENARIO (status 17002)", f.Record, StringComparison.Ordinal);
        var facts = AppDecisions.DetailFacts(f, Zone).ToDictionary(x => x.Label, x => x.Value);
        Assert.StartsWith("installation " + Other + ": the installation failed", facts["Other record"], StringComparison.Ordinal);
    }

    [Fact]
    public void Two_failed_installations_stay_failed_as_one_row_and_point_at_two_apps()
    {
        var f = Card(() => { Record(17002, 60); Record(17004, 60, id: Other); });
        var record = Office();
        Assert.Equal("RETRY-HELPS", record.Str("verdict"));
        Assert.Equal("1", record.Str("others"));
        Assert.Equal(AppCase.InstallFailed, f.Case);
        Assert.Equal(FindingSeverity.Warning, f.Severity);
        Assert.Equal(AppNextStep.CopyForIt, f.Next);
        Assert.True(f.NeedsAttention);
        Assert.Contains("as well.", f.Text, StringComparison.Ordinal);
        Assert.Contains("Check for two Microsoft 365 Apps apps or assignments in Intune", f.Support, StringComparison.Ordinal);
    }

    [Fact]
    public void Office_installed_with_another_installation_running_stays_installed()
    {
        var f = Card(() => { Record(0, 70); Record(997, null, id: Other); ClickToRun(); });
        var record = Office();
        Assert.Equal("OK", record.Str("verdict"));
        Assert.Equal("true", record.Str("otherrunning"));
        Assert.Equal("", record.Str("otherfailed"));
        Assert.Equal(AppCase.Detected, f.Case);
        Assert.Equal(AppNextStep.None, f.Next);
        Assert.StartsWith("Another Microsoft 365 Apps installation from Intune is running on this device; Office stays installed meanwhile.", f.Evidence, StringComparison.Ordinal);
    }

    [Fact]
    public void Without_Office_installed_a_failed_installation_keeps_its_failure_beside_one_that_succeeded()
    {
        // The installation that succeeded added a product Click-to-Run no longer has: Office is not installed as Intune
        // sent it, so the failed installation decides the row.
        Record(0, 70, "<Configuration><Add><Product ID=\"O365ProPlusRetail\" /><Product ID=\"VisioProRetail\" /></Add></Configuration>");
        Record(17002, 60, id: Other);
        ClickToRun();
        var record = Assert.Single(Run());
        Assert.Equal(Other, record.Str("app"));
        Assert.Equal("RETRY-HELPS", record.Str("verdict"));
        Assert.StartsWith("installation " + Install + ": installed", record.Str("otherstate"), StringComparison.Ordinal);
    }

    [Fact]
    public void A_recent_running_installation_decides_over_one_that_failed_before_it()
    {
        Record(17002, 60);
        Record(997, null, id: Other);
        _h.Registry.WriteTimes[OfficeApps.RecordsKey + "\\" + Other] = Now.AddHours(-2);
        var running = Assert.Single(Run());
        Assert.Equal(Other, running.Str("app"));
        Assert.Equal("IN-PROGRESS", running.Str("verdict"));
        Assert.Equal("ERROR_COMPLETING_SCENARIO (status 17002)", running.Str("otherfailed"));
    }

    [Fact]
    public void A_stale_running_record_does_not_hide_a_failure()
    {
        // Status 997 written three days ago and never finished: the failed installation decides.
        Record(17002, 60);
        Record(997, null, id: Other);
        _h.Registry.WriteTimes[RecordKey] = Now.AddHours(-1);
        _h.Registry.WriteTimes[OfficeApps.RecordsKey + "\\" + Other] = Now.AddDays(-3);
        var row = Assert.Single(Run());
        Assert.Equal(Install, row.Str("app"));
        Assert.Equal("RETRY-HELPS", row.Str("verdict"));
        Assert.Equal("true", row.Str("otherrunning"));
    }

    [Fact]
    public void A_failed_removal_beside_installed_Office_stays_a_visible_failure()
    {
        var f = Card(() =>
        {
            Record(0, 70);
            Record(unchecked((int)0x8000FFFF), 60, "<Configuration><Remove All=\"TRUE\" /></Configuration>", Other);
            ClickToRun();
        });
        var record = Office();
        Assert.Equal(Other, record.Str("app"));
        Assert.Equal("RETRY-HELPS", record.Str("verdict"));
        Assert.Equal("true", record.Str("officeinstalled"));
        Assert.Equal(AppCase.InstallFailed, f.Case);
        Assert.True(f.NeedsAttention);
        Assert.Equal("Microsoft 365 Apps: the removal failed", f.Title);
        Assert.Contains("Office itself is installed (version 16.0.18129.20158) through another installation; this one did not remove it.", f.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void A_failed_installation_that_adds_a_product_Office_lacks_stays_a_visible_failure()
    {
        // Office is installed, but a later installation adds Visio, which Click-to-Run does not have: that failure is
        // real, whichever record is newer.
        foreach (var newer in new[] { Install, Other })
        {
            var t = new OfficeAppTests();
            var f = t.Card(() =>
            {
                t.Record(0, 70);
                t.Record(1603, 60, "<Configuration><Add><Product ID=\"O365ProPlusRetail\" /><Product ID=\"VisioProRetail\" /></Add></Configuration>", Other);
                t._h.Registry.WriteTimes[OfficeApps.RecordsKey + "\\" + newer] = Now.AddHours(-1);
                t._h.Registry.WriteTimes[OfficeApps.RecordsKey + "\\" + (newer == Install ? Other : Install)] = Now.AddDays(-30);
                t.ClickToRun();
            });
            var record = t.Office();
            Assert.Equal(Other, record.Str("app"));
            Assert.Equal("RETRY-HELPS", record.Str("verdict"));
            Assert.Equal("true", record.Str("officeinstalled"));
            Assert.Equal("16.0.18129.20158", record.Str("officeversion"));
            Assert.Equal(AppCase.InstallFailed, f.Case);
            Assert.Equal(FindingSeverity.Warning, f.Severity);
            Assert.True(f.NeedsAttention);
            Assert.Contains("Office itself is installed (version 16.0.18129.20158) through another installation; this one adds what is not there yet.", f.Text, StringComparison.Ordinal);
            Assert.Contains("installation " + Install + ": installed", record.Str("otherstate"), StringComparison.Ordinal);
        }
    }

    [Fact]
    public void A_removal_that_succeeded_does_not_hide_a_failed_installation()
    {
        Record(0, 70, "<Configuration><Remove All=\"TRUE\" /></Configuration>");
        Record(17002, 60, id: Other);
        _h.Registry.WriteTimes[RecordKey] = Now.AddHours(-1);
        _h.Registry.WriteTimes[OfficeApps.RecordsKey + "\\" + Other] = Now.AddDays(-2);
        var f = Card(() => { });
        var record = Office();
        Assert.Equal(Other, record.Str("app"));
        Assert.Equal("RETRY-HELPS", record.Str("verdict"));
        Assert.Equal(AppCase.InstallFailed, f.Case);
        Assert.Contains("installation " + Install + ": removed", f.Record, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("0x82AA0002")]
    [InlineData("0x82aa0002")]
    [InlineData("82AA0002")]
    [InlineData("2192179202")]
    [InlineData("-2102788094")]
    public void Every_form_of_the_already_exists_code_is_known(string result)
    {
        Assert.True(OfficeApps.IsAlreadyExistsAnswer(FakeMdmEvents.New(454, 1, Now, ("CommandType", "Add"), ("Result", result))));
        Assert.False(OfficeApps.IsAlreadyExistsAnswer(FakeMdmEvents.New(454, 1, Now, ("CommandType", "Add"), ("Result", "0x82AA0003"))));
    }
}

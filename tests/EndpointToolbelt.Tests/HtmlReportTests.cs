using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using EndpointToolbelt.App.Core;
using Xunit;

namespace EndpointToolbelt.Tests;

/// <summary>
/// The device report as a web page: one file that loads and runs nothing, encodes every value,
/// and carries the device facts, the health checks, every work app of the diagnosis and the
/// user's recent actions.
/// </summary>
public class HtmlReportTests
{
    private static readonly DateTimeOffset Generated = new(2026, 11, 19, 16, 20, 38, TimeSpan.Zero);

    private static AppFinding App(string id, string name, string verdict, AppObservation observation, string scope = "device")
        => new()
        {
            App = new AppEvidence { AppId = id, Name = name, Scope = scope, Verdict = verdict },
            Observation = observation,
            Severity = observation == AppObservation.Failed ? FindingSeverity.Error : FindingSeverity.Ok,
            Title = name + " title",
            Text = name + " text",
            NextText = observation == AppObservation.Failed ? "Hand this over to IT support" : "",
            Support = observation == AppObservation.Failed ? "Check the install command" : "",
        };

    private static AppDiagnosis Diagnosis(params AppFinding[] apps)
    {
        var diagnosis = new AppDiagnosis { Run = DiagnosisRunState.Finished, CapturedUtc = Generated.UtcDateTime, Present = true, Records = apps.Length, Listed = apps.Length };
        diagnosis.Apps.AddRange(apps);
        return diagnosis;
    }

    private static string Page(IEnumerable<HealthResult> health = null, IEnumerable<string> history = null, AppDiagnosis apps = null)
        => HtmlReport.Build(new DeviceFacts { ComputerName = "PC1" }, null, health ?? new List<HealthResult>(), history ?? Array.Empty<string>(), Generated, "1.2.3", null, TimeZoneInfo.Utc, null, apps);

    [Fact]
    public void The_page_is_one_file_that_runs_no_script_and_loads_nothing()
    {
        var page = Page(apps: Diagnosis(App("11111111-2222-3333-4444-555555555555", "Contoso Reader", "PACKAGING", AppObservation.Failed)));
        Assert.StartsWith("<!DOCTYPE html>", page);
        Assert.Contains("<meta http-equiv=\"Content-Security-Policy\" content=\"default-src 'none'; style-src 'unsafe-inline'\">", page);
        Assert.Contains("<meta charset=\"utf-8\">", page);
        foreach (var never in new[] { "<script", "<link", "<img", "<iframe", "<form", "src=", "url(", "@import", "javascript:", "http://", "https://", " on" + "click", " on" + "load", " on" + "error" })
        {
            Assert.DoesNotContain(never, page, StringComparison.OrdinalIgnoreCase);
        }
        // Its only links point inside the page: the side bar, the tabs and the overview's links.
        var body = page.Substring(page.IndexOf("<body>", StringComparison.Ordinal));
        var links = System.Text.RegularExpressions.Regex.Matches(body, "<a [^>]*>").Cast<System.Text.RegularExpressions.Match>().Select(m => m.Value).ToList();
        Assert.NotEmpty(links);
        Assert.All(links, l => Assert.Matches("^<a href=\"#[a-z0-9-]+\">$", l));
        Assert.Equal(links.Count, System.Text.RegularExpressions.Regex.Matches(body, "href=").Count);
    }

    [Fact]
    public void Every_value_from_outside_is_encoded()
    {
        var health = new List<HealthResult> { new() { Name = "Clock", Status = HealthStatus.Fail, Detail = "<b>off</b> & late", Support = "<i>look</i>" } };
        var history = new[] { "2026-11-19 16:00:00 +00:00;user;<u>Tool</u>;<s>done</s>" };
        var app = App("11111111-2222-3333-4444-555555555555", "<script>alert(1)</script>", "PACKAGING", AppObservation.Failed);
        app.Record = "</details><p>";
        var page = Page(health, history, Diagnosis(app));
        Assert.Contains("&lt;script&gt;alert(1)&lt;/script&gt;", page);
        Assert.Contains("&lt;b&gt;off&lt;/b&gt; &amp; late", page);
        Assert.Contains("&lt;i&gt;look&lt;/i&gt;", page);
        Assert.Contains("&lt;u&gt;Tool&lt;/u&gt;", page);
        Assert.Contains("&lt;/details&gt;&lt;p&gt;", page);
        foreach (var raw in new[] { "<script>", "<b>off", "<i>look", "<u>Tool", "<s>done", "</details><p>" }) { Assert.DoesNotContain(raw, page); }
        // Control characters of a log value are dropped; a quote cannot end an attribute.
        Assert.Equal("ab", HtmlReport.E("a\0\u001b\rb"));
        // Format characters (a direction override, a zero-width space) are dropped too.
        Assert.Equal("setupexe.txt", HtmlReport.E("setup‮exe.txt​"));
        Assert.DoesNotContain("\"", HtmlReport.E("a\"b"));
        Assert.Equal("", HtmlReport.E(null));
    }

    [Fact]
    public void The_device_facts_and_the_health_checks_are_those_of_the_text_report()
    {
        var health = new List<HealthResult>
        {
            new() { Name = "Clock", Status = HealthStatus.Fail, Detail = "10 minutes off" },
            new() { Name = "Disk space", Status = HealthStatus.Pass, Detail = "40 GB free" },
        };
        var page = Page(health);
        Assert.Contains("<title>Endpoint Toolbelt device report</title>", page);
        Assert.Contains("<p class=\"eyebrow\">Endpoint Toolbelt</p><h1>Device report</h1>", page);
        Assert.Contains("<p class=\"sub\">PC1 &#183; made 2026-11-19 16:20 (local time, UTC+00:00) &#183; Endpoint Toolbelt 1.2.3</p></header>", page);
        Assert.Contains("<tr><th>Generated</th><td>2026-11-19 16:20:38 +00:00 (Endpoint Toolbelt 1.2.3)</td></tr>", page);
        Assert.Contains("<tr><th>Device</th><td>PC1  |  Serial: Unknown  |  Model: Unknown</td></tr>", page);
        Assert.Contains("<tr><th>Service</th><td>Endpoint Toolbelt service not available</td></tr>", page);
        Assert.Contains("<p class=\"note\">1 OK &#183; 0 warnings &#183; 1 problem</p>", page);
        Assert.Contains("<tr><td class=\"st\"><span class=\"pill bad\">Problem</span></td><td>" + HealthChecks.ReportName("Clock") + "<span class=\"sup\">In the app: Clock</span></td><td>10 minutes off</td></tr>", page);
        Assert.Contains("<tr><td class=\"st\"><span class=\"pill ok\">OK</span></td><td>" + HealthChecks.ReportName("Disk space") + "</td><td>40 GB free</td></tr>", page);
        // Without the service there is no Intune connection section; the history says when it is empty.
        Assert.DoesNotContain("Intune connection</h2>", page);
        Assert.DoesNotContain("href=\"#intune\"", page);
        Assert.Contains("<p>No actions recorded yet.</p>", page);
        Assert.Contains("<p>The history could not be read.</p>", HtmlReport.Build(new DeviceFacts(), null, health, null, Generated, "1.2.3", null, TimeZoneInfo.Utc));
    }

    [Fact]
    public void Every_app_is_listed_and_the_ones_that_need_attention_come_first_and_open()
    {
        var failed = App("11111111-2222-3333-4444-555555555555", "Contoso Reader", "PACKAGING", AppObservation.Failed);
        var fine = App("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee", "Adatum Viewer", "INSTALLED", AppObservation.Detected, "user");
        var diagnosis = Diagnosis(fine, failed);
        diagnosis.OtherScopes = 2;
        var page = Page(apps: diagnosis);
        Assert.Contains("<p>2 apps listed, 1 needs attention. Apps of 2 other users of this device are not shown.</p>", page);
        Assert.Contains("<tr><td class=\"st\"><span class=\"pill bad\">Failed</span></td><td>Contoso Reader</td><td>this device</td><td>Hand this over to IT support</td></tr>", page);
        Assert.Contains("<tr><td class=\"st\"><span class=\"pill ok\">Installed</span></td><td>Adatum Viewer</td><td>this user</td><td></td></tr>", page);
        Assert.True(page.IndexOf("<td>Contoso Reader</td>", StringComparison.Ordinal) < page.IndexOf("<td>Adatum Viewer</td>", StringComparison.Ordinal));
        Assert.Contains("<details open><summary>Contoso Reader <span class=\"pill bad\">Failed</span></summary>", page);
        Assert.Contains("<details><summary>Adatum Viewer <span class=\"pill ok\">Installed</span></summary>", page);
        Assert.Contains("<p>Contoso Reader text</p>", page);
        Assert.Contains("<p>Next step: Hand this over to IT support</p>", page);
        Assert.Contains("<p>For IT support: Check the install command</p>", page);
        Assert.Contains("<tr><th>App ID</th><td>11111111-2222-3333-4444-555555555555</td></tr>", page);
        Assert.Contains("<tr><th>Assigned to</th><td>you</td></tr>", page);
    }

    [Fact]
    public void A_report_made_before_the_apps_were_read_says_so()
    {
        Assert.Contains("The work apps were not read before this report was made.", Page());
        Assert.Contains("The work apps were not read before this report was made.", Page(apps: new AppDiagnosis { Run = DiagnosisRunState.Running }));
        // No app block.
        var unread = Page();
        var apps = unread.Substring(unread.IndexOf("<section class=\"panel\" id=\"apps\">", StringComparison.Ordinal));
        Assert.DoesNotContain("<details", apps.Substring(0, apps.IndexOf("</section>", StringComparison.Ordinal)));
        // A diagnosis that could not read the apps shows its own finding.
        var offline = new AppDiagnosis { Run = DiagnosisRunState.Interrupted, Problem = new AppFinding { Title = "The apps could not be read", Text = "The service did not answer." } };
        var page = Page(apps: offline);
        Assert.Contains("<details open><summary>The apps could not be read</summary>", page);
        Assert.Contains("<p>The service did not answer.</p>", page);
        // The overview's tile tells the two apart.
        Assert.Contains("<div class=\"tile\"><b>-</b><span>work apps, could not be read</span></div>", page);
        Assert.Contains("<div class=\"tile\"><b>-</b><span>work apps, not read</span></div>", unread);
    }

    [Fact]
    public void Every_view_shows_where_tabs_cannot_work_and_a_printout_opens_folded_blocks()
    {
        var page = Page();
        Assert.Contains("@supports not selector(:has(*)){.panel{display:block;", page);
        Assert.Contains(".tabs{display:none}}", page);
        Assert.Contains("@media print{.panels details>*{display:revert}}", page);
    }

    [Fact]
    public void The_file_name_carries_the_time_and_a_line_splits_at_its_first_colon()
    {
        Assert.Equal("EndpointToolbelt-Report-20261119-162038", HtmlReport.FileName(new DateTime(2026, 11, 19, 16, 20, 38)));
        Assert.Equal(("Device", "PC1  |  Serial: 1"), HtmlReport.Pair("Device    : PC1  |  Serial: 1"));
        Assert.Equal(("", "no colon here"), HtmlReport.Pair(" no colon here "));
        Assert.Equal(("", ""), HtmlReport.Pair(null));
    }

    [Fact]
    public void For_IT_has_the_button_next_to_the_text_report()
    {
        var dir = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "EndpointToolbelt.slnx"))) { dir = dir.Parent; }
        Assert.NotNull(dir);
        var xaml = XDocument.Load(Path.Combine(dir.FullName, "src", "EndpointToolbelt.App", "Ui", "MainWindow.xaml"));
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var button = xaml.Descendants().Single(e => (string)e.Attribute(x + "Name") == "HtmlReportButton");
        Assert.Equal("_View device report", (string)button.Attribute("Content"));
        Assert.StartsWith("View device report: ", (string)button.Attributes().Single(a => a.Name.LocalName == "AutomationProperties.HelpText"));
        Assert.Equal("OnHtmlReport", (string)button.Attribute("Click"));
        Assert.Contains("Downloads", (string)button.Attributes().Single(a => a.Name.LocalName == "AutomationProperties.HelpText"));
        // The three report actions side by side in one row of equal widths (a uniform grid of three).
        var row = button.Parent;
        Assert.Equal("UniformGrid", row.Name.LocalName);
        Assert.Equal("3", (string)row.Attribute("Columns"));
        Assert.Equal(new[] { "HtmlReportButton", "PackageButton", "ReportButton" }, row.Elements().Select(e => (string)e.Attribute(x + "Name")));
        // A text wraps inside its button when the window is narrow; the row never breaks.
        Assert.All(row.Elements(), b => Assert.Equal("{StaticResource RowButton}", (string)b.Attribute("Style")));
    }

    private static List<ReportCheck> Checks()
    {
        var defender = ReportCheck.Ran("Check Defender blocks", "Microsoft Defender logged 2 rule blocks in the last 14 days.", Tone.Warning,
            new[]
            {
                ResultCard.From(FindingSeverity.Warning, "Blocked by Defender: <rule>", "c.exe was blocked twice.", "Copy details for IT.", "Rule c0033c00"),
                ResultCard.From(FindingSeverity.Ok, "Last quick scan: 2026-11-19 03:34"),
                ResultCard.NothingChanged(),
            }, Generated.UtcDateTime.AddMinutes(-2));
        var stored = new ReportCheck { Name = "Check Windows Update", NotRunBecause = "the hourly limit of read-only checks was reached", RanUtc = Generated.UtcDateTime.AddHours(-3), Status = "Windows Update works.", Tone = Tone.Success };
        var never = ReportCheck.Stored("Check compliance settings", ReportCheck.SwitchedOff, null);
        return new List<ReportCheck> { stored, defender, never };
    }

    [Fact]
    public void The_page_has_the_form_of_the_disk_page_with_an_overview_and_a_tab_for_each_view()
    {
        var failed = App("11111111-2222-3333-4444-555555555555", "Contoso Reader", "PACKAGING", AppObservation.Failed);
        var health = new List<HealthResult> { new() { Name = "Clock", Status = HealthStatus.Fail, Detail = "off" }, new() { Name = "Disk space", Status = HealthStatus.Pass, Detail = "ok" } };
        var page = HtmlReport.Build(new DeviceFacts { ComputerName = "PC1" }, null, health, Array.Empty<string>(), Generated, "1.2.3", null, TimeZoneInfo.Utc, null, Diagnosis(failed), Checks());
        // The side bar is the overview and the tabs; only the block about the page follows them.
        Assert.Contains("<span>Endpoint Toolbelt<span class=\"kind\">Device report</span></span></p><nav aria-label=\"Sections\"><ul><li><a href=\"#summary\">Overview</a></li><li><a href=\"#health\">Details</a></li></ul></nav>\r\n<div class=\"made\">", page);
        foreach (var id in new[] { "summary", "health", "checks", "apps", "device", "recent" }) { Assert.Contains("id=\"" + id + "\"", page); }
        Assert.DoesNotContain("href=\"#office\"", page);
        Assert.DoesNotContain("href=\"#intune\"", page);
        // The overview: four tiles, what needs attention and each part's result.
        Assert.Contains("<section class=\"card\" id=\"summary\">\r\n<h2>Overview</h2>\r\n<div class=\"tiles\"><div class=\"tile bad\"><b>3</b><span>need attention</span></div>", page);
        Assert.Contains("<div class=\"tile\"><b>1 of 2</b><span>health checks OK</span></div>", page);
        Assert.Contains("<div class=\"tile\"><b>1</b><span>work apps, 1 needs attention</span></div>", page);
        Assert.Contains("<div class=\"tile big\"><b title=\"PC1\">PC1</b>", page);
        // A tab for each view, in the order of the panels; the first is shown when no link points elsewhere.
        Assert.Contains("<nav class=\"tabs\" aria-label=\"Views\"><a href=\"#health\">Health checks</a><a href=\"#checks\">Checks</a><a href=\"#apps\">Work apps</a><a href=\"#device\">Device</a><a href=\"#recent\">Recent actions</a></nav>", page);
        foreach (var id in new[] { "health", "checks", "apps", "device", "recent" }) { Assert.Contains("<section class=\"panel\" id=\"" + id + "\">", page); }
        Assert.Contains(".panel:target,.panel:has(:target),.panels:not(:has(:target))>#health{display:block}", page);
        Assert.True(page.IndexOf("id=\"summary\"", StringComparison.Ordinal) < page.IndexOf("class=\"tabs\"", StringComparison.Ordinal));
        // Printed, every panel shows.
        Assert.Contains(".panel{display:block!important;", page);
        Assert.Contains("<tr><th><a href=\"#health\">Health checks</a></th><td class=\"bad\">1 OK, 0 warnings, 1 problem</td></tr>", page);
        Assert.Contains("<tr><th><a href=\"#apps\">Work apps</a></th><td class=\"warn\">1 app, 1 needs attention</td></tr>", page);
        Assert.Contains("<tr><th><a href=\"#check-check-defender-blocks\">Check Defender blocks</a></th><td class=\"warn\">Microsoft Defender logged 2 rule blocks in the last 14 days. (today 16:18)</td></tr>", page);
        Assert.Contains("<tr><th><a href=\"#check-check-windows-update\">Check Windows Update</a></th><td class=\"ok\">Windows Update works. (today 13:20, not run again)</td></tr>", page);
        // Check Defender blocks comes first among the checks in the summary.
        Assert.True(page.IndexOf("<tr><th><a href=\"#check-check-defender-blocks\">", StringComparison.Ordinal) < page.IndexOf("<tr><th><a href=\"#check-check-windows-update\">", StringComparison.Ordinal));
    }

    /// <summary>
    /// The summary starts with what needs attention: Defender's blocks first, then each health check
    /// that is not OK and each work app that needs attention, each linking to its section.
    /// </summary>
    [Fact]
    public void A_remediation_that_still_fails_is_named_in_what_needs_attention()
    {
        var ok = App("11111111-2222-3333-4444-555555555555", "Contoso Reader", "OK", AppObservation.Detected);
        var diagnosis = Diagnosis(ok);
        diagnosis.RemediationsFailing = 1;
        var page = HtmlReport.Build(new DeviceFacts { ComputerName = "PC1" }, null, new List<HealthResult>(), Array.Empty<string>(), Generated, "1.2.3", null, TimeZoneInfo.Utc, null, diagnosis);
        Assert.Contains(">Remediations</a>: 1 remediation fails or still finds its issue; a support package names it and the script that failed</li>", page);
        Assert.DoesNotContain("Nothing needs attention in these checks.", page);
        diagnosis.RemediationsFailing = 0;
        page = HtmlReport.Build(new DeviceFacts { ComputerName = "PC1" }, null, new List<HealthResult>(), Array.Empty<string>(), Generated, "1.2.3", null, TimeZoneInfo.Utc, null, diagnosis);
        Assert.DoesNotContain(">Remediations</a>", page);
    }

    [Fact]
    public void The_summary_starts_with_what_needs_attention_Defender_blocks_first()
    {
        var failed = App("11111111-2222-3333-4444-555555555555", "Contoso Reader", "PACKAGING", AppObservation.Failed);
        var health = new List<HealthResult> { new() { Name = "Clock", Status = HealthStatus.Fail, Detail = "off" }, new() { Name = "Disk space", Status = HealthStatus.Pass, Detail = "ok" } };
        var page = HtmlReport.Build(new DeviceFacts { ComputerName = "PC1" }, null, health, Array.Empty<string>(), Generated, "1.2.3", null, TimeZoneInfo.Utc, null, Diagnosis(failed), Checks());
        var start = page.IndexOf("<h3>Needs attention</h3>", StringComparison.Ordinal);
        Assert.True(start > page.IndexOf("id=\"summary\"", StringComparison.Ordinal));
        var list = page.Substring(start, page.IndexOf("</ul>", start, StringComparison.Ordinal) - start);
        var items = System.Text.RegularExpressions.Regex.Matches(list, "<li class=\"([a-z]+)\"><span class=\"w pill [a-z]+\">([A-Za-z]+)</span><a href=\"#([a-z0-9-]+)\">([^<]*)</a>").Cast<System.Text.RegularExpressions.Match>()
            .Select(m => m.Groups[1].Value + " " + m.Groups[2].Value + " " + m.Groups[3].Value + " " + m.Groups[4].Value).ToList();
        // Each item says its level in a word, so it reads without the colour.
        Assert.Equal(new[] { "warn Warning check-check-defender-blocks Check Defender blocks", "bad Problem health Time sync", "bad Problem apps Contoso Reader" }, items);
        Assert.Contains(": Microsoft Defender logged 2 rule blocks in the last 14 days.</li>", list);
        // An OK health check, an OK check and an app that needs nothing are not in it.
        Assert.DoesNotContain("Disk space", list);
        Assert.DoesNotContain("Check Windows Update", list);

        var calm = HtmlReport.Build(new DeviceFacts(), null, new List<HealthResult> { new() { Name = "Clock", Status = HealthStatus.Pass, Detail = "ok" } }, Array.Empty<string>(), Generated, "1.2.3", null, TimeZoneInfo.Utc);
        Assert.Contains("<h3>Needs attention</h3>\r\n<p class=\"calm\">Nothing needs attention in these checks.</p>", calm);
        Assert.Contains("<div class=\"tile ok\"><b>0</b><span>need attention</span></div>", calm);
    }

    /// <summary>
    /// The views are tabs, so nothing is folded to save room: every health check, every recent action
    /// and the device's facts are in their panels as they are.
    /// </summary>
    [Fact]
    public void The_views_show_their_content_without_folding()
    {
        var good = new List<HealthResult> { new() { Name = "Clock", Status = HealthStatus.Pass, Detail = "ok" }, new() { Name = "Disk space", Status = HealthStatus.Pass, Detail = "ok" } };
        var page = Page(health: good, history: new[] { "2026-11-19 10:00:00 +00:00  SyncClock;0" });
        Assert.DoesNotContain("class=\"fold\"", page);
        Assert.Contains("<section class=\"panel\" id=\"health\">\r\n<h2>Health checks</h2>\r\n<p class=\"note\">2 OK &#183; 0 warnings &#183; 0 problems</p>\r\n<table>", page);
        Assert.Contains("<h2>Recent Endpoint Toolbelt actions</h2>\r\n<ul class=\"history\">\r\n<li>", page);
        Assert.Contains("<section class=\"panel\" id=\"device\">\r\n<div class=\"cols\"><div>\r\n<h2>Device</h2>\r\n<table class=\"facts\">", page);
        // Microsoft 365 Apps is a work app: its facts are not in the Device tab.
        Assert.DoesNotContain("Microsoft 365 Apps</h2>", page);
    }

    private static readonly OfficeInstall Office = new() { Version = "16.0.18129.20158", Platform = "x64", Channel = "Current Channel" };

    private static string OfficePage(AppDiagnosis apps)
        => HtmlReport.Build(new DeviceFacts { ComputerName = "PC1", Office = Office }, null, new List<HealthResult>(), Array.Empty<string>(), Generated, "1.2.3", null, TimeZoneInfo.Utc, null, apps);

    private static string WorkApps(string page)
    {
        var start = page.IndexOf("<section class=\"panel\" id=\"apps\">", StringComparison.Ordinal);
        return page.Substring(start, page.IndexOf("</section>", start, StringComparison.Ordinal) - start);
    }

    /// <summary>Click-to-Run's facts (version, platform, channel, Quick Repair) belong to the Microsoft 365 Apps block of Work apps.</summary>
    [Fact]
    public void The_Office_facts_are_in_the_Microsoft_365_Apps_block_of_Work_apps()
    {
        var office = App("office-install-one", "Microsoft 365 Apps", "OK", AppObservation.Detected);
        office.App.Kind = "office";
        var page = OfficePage(Diagnosis(office, App("11111111-2222-3333-4444-555555555555", "Contoso Reader", "INSTALLED", AppObservation.Detected)));
        var apps = WorkApps(page);
        var block = apps.Substring(apps.IndexOf("<details><summary>Microsoft 365 Apps", StringComparison.Ordinal));
        block = block.Substring(0, block.IndexOf("</details>", StringComparison.Ordinal));
        Assert.Contains("<tr><th>Installation</th><td>office-install-one</td></tr>", block);
        Assert.Contains("<tr><th>Installed</th><td>16.0.18129.20158 (x64), Current Channel</td></tr>", block);
        Assert.Contains("<tr><th>Repair</th><td>Settings &gt; Apps &gt; Installed apps &gt; Microsoft 365 &gt; Modify &gt; Quick Repair (needs an administrator)</td></tr>", block);
        Assert.Equal(page.IndexOf("16.0.18129.20158 (x64)", StringComparison.Ordinal), page.LastIndexOf("16.0.18129.20158 (x64)", StringComparison.Ordinal));
        Assert.DoesNotContain("Microsoft 365 Apps on this device", page);

        // Without Click-to-Run Office the block says so in a labelled row.
        var without = WorkApps(Page(apps: Diagnosis(office)));
        Assert.Contains("<tr><th>Installed</th><td>no (no Click-to-Run Microsoft 365 Apps)</td></tr>", without);
        Assert.DoesNotContain("<th></th>", without);
    }

    /// <summary>Without a Microsoft 365 Apps row, Click-to-Run's facts close the Work apps panel, also when the apps were not read.</summary>
    [Fact]
    public void Without_a_Microsoft_365_Apps_row_its_facts_close_the_Work_apps_panel()
    {
        foreach (var apps in new[] { Diagnosis(App("11111111-2222-3333-4444-555555555555", "Contoso Reader", "INSTALLED", AppObservation.Detected)), Diagnosis(), null })
        {
            var panel = WorkApps(OfficePage(apps));
            var heading = panel.IndexOf("<h3 style=\"margin-top:18px\">Microsoft 365 Apps on this device</h3>\r\n<table class=\"facts\">\r\n<tr><th>Installed</th><td>16.0.18129.20158 (x64), Current Channel</td></tr>", StringComparison.Ordinal);
            Assert.True(heading > 0);
            Assert.DoesNotContain("<details", panel.Substring(heading), StringComparison.Ordinal);
        }
        // Without Click-to-Run Office and without a row, nothing about it.
        Assert.DoesNotContain("Microsoft 365 Apps on this device", Page(apps: Diagnosis()));
    }

    [Fact]
    public void Each_read_only_check_shows_when_it_ran_or_why_not_and_its_cards()
    {
        var page = HtmlReport.Build(new DeviceFacts(), null, new List<HealthResult>(), Array.Empty<string>(), Generated, "1.2.3", null, TimeZoneInfo.Utc, null, null, Checks());
        Assert.Contains("<h3 id=\"check-check-defender-blocks\">Check Defender blocks</h3>", page);
        Assert.Contains("<p class=\"note\">Run for this report, today 16:18.</p>", page);
        Assert.Contains("<p class=\"warn\">Microsoft Defender logged 2 rule blocks in the last 14 days.</p>", page);
        // A warning is open, a good card folded; a note about the run is not a card.
        Assert.Contains("<details open><summary><span class=\"warn\">WARNING</span> Blocked by Defender: &lt;rule&gt;</summary>", page);
        Assert.Contains("<p>Next step: Copy details for IT.</p>", page);
        Assert.Contains("<p>For IT support: Rule c0033c00</p>", page);
        Assert.Contains("<details><summary><span class=\"ok\">OK</span> Last quick scan: 2026-11-19 03:34</summary>", page);
        Assert.DoesNotContain(ResultCard.NothingChangedText, page);
        Assert.Contains("<p class=\"note\">Not run again for this report: the hourly limit of read-only checks was reached. The result below is the newest in your run history, from today 13:20.</p>", page);
        Assert.Contains("<p class=\"note\">Not run for this report: your organization switched this check off.</p>", page);
        // Without checks the section is not there.
        Assert.DoesNotContain("id=\"checks\"", Page());
    }

    [Fact]
    public void Apps_not_read_again_for_the_report_say_so_in_the_summary_and_never_read_as_a_fresh_OK()
    {
        // The service was busy: the export kept the window's reading of three hours before.
        var fine = App("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee", "Adatum Viewer", "INSTALLED", AppObservation.Detected);
        var earlier = Diagnosis(fine);
        earlier.CapturedUtc = Generated.UtcDateTime.AddHours(-3);
        var stale = HtmlReport.Build(new DeviceFacts(), null, new List<HealthResult>(), Array.Empty<string>(), Generated, "1.2.3", null, TimeZoneInfo.Utc, null, earlier, null, "another action was running");
        Assert.Contains("<tr><th><a href=\"#apps\">Work apps</a></th><td class=\"muted\">1 app, none needs attention (today 13:20, not read again)</td></tr>", stale);
        // Read for the report: green as before.
        var fresh = HtmlReport.Build(new DeviceFacts(), null, new List<HealthResult>(), Array.Empty<string>(), Generated, "1.2.3", null, TimeZoneInfo.Utc, null, earlier);
        Assert.Contains("<tr><th><a href=\"#apps\">Work apps</a></th><td class=\"ok\">1 app, none needs attention</td></tr>", fresh);
    }

    [Fact]
    public void The_sentence_above_the_checks_names_a_stored_result_when_there_is_one()
    {
        var mixed = HtmlReport.Build(new DeviceFacts(), null, new List<HealthResult>(), Array.Empty<string>(), Generated, "1.2.3", null, TimeZoneInfo.Utc, null, null, Checks());
        Assert.Contains("<p class=\"note\">The read-only checks the export ran before it wrote this page; for a check it could not run, the newest result from the run history, with when and why. They change nothing on the device.</p>", mixed);
        var allRan = new List<ReportCheck> { ReportCheck.Ran("Check Microsoft connections", "The 5 Microsoft services answered.", Tone.Success, null, Generated.UtcDateTime) };
        Assert.Contains("<p class=\"note\">The read-only checks the export ran before it wrote this page. They change nothing on the device.</p>",
            HtmlReport.Build(new DeviceFacts(), null, new List<HealthResult>(), Array.Empty<string>(), Generated, "1.2.3", null, TimeZoneInfo.Utc, null, null, allRan));
    }

    [Fact]
    public void The_apps_are_one_table_then_each_app_open_when_it_needs_attention()
    {
        var failed = App("11111111-2222-3333-4444-555555555555", "Contoso Reader", "PACKAGING", AppObservation.Failed);
        var fine = App("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee", "Adatum Viewer", "INSTALLED", AppObservation.Detected, "user");
        var page = Page(apps: Diagnosis(fine, failed));
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(page, "<tr><th>Status</th><th>App</th>"));
        var each = page.IndexOf("<h3 style=\"margin-top:18px\">Each app</h3>", StringComparison.Ordinal);
        Assert.True(each > page.IndexOf("<td>Adatum Viewer</td>", StringComparison.Ordinal));
        Assert.True(page.IndexOf("<details open><summary>Contoso Reader", StringComparison.Ordinal) > each);
        Assert.True(page.IndexOf("<details><summary>Adatum Viewer", StringComparison.Ordinal) > page.IndexOf("<details open><summary>Contoso Reader", StringComparison.Ordinal));
        Assert.DoesNotContain("class=\"rest\"", page);
        // An app diagnosis the service did not run again says so above the list.
        var notRun = HtmlReport.Build(new DeviceFacts(), null, new List<HealthResult>(), Array.Empty<string>(), Generated, "1.2.3", null, TimeZoneInfo.Utc, null, Diagnosis(fine), null, "another action was running");
        Assert.Contains("<p>The apps were not read again for this report: another action was running. The list below is the newest the app has.</p>", notRun);
    }
}

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Text;

namespace EndpointToolbelt.App.Core;

/// <summary>
/// The device report as one HTML page: the same facts, health checks and recent actions as the
/// text report, plus every work app of the app diagnosis the window shows, each with what the
/// device recorded, its next step and what IT support needs to find it in Intune, and the
/// read-only checks the export ran first. It has the form of the other exported pages: a side bar,
/// an overview with tiles and what needs attention, and a tab for each view (styles only).
/// The page is a file to hand to IT support, so it is made to be opened anywhere: one file,
/// no script, nothing loaded from elsewhere (its own policy forbids both; its only links point
/// inside the page), and every value is HTML-encoded, because app names and log values come
/// from outside this app.
/// </summary>
public static class HtmlReport
{
    /// <summary>The start of the file name in Downloads; the time of the report follows.</summary>
    public const string FileStem = "EndpointToolbelt-Report";

    /// <summary>"EndpointToolbelt-Report-20261119-162038": the stem with the report's local time.</summary>
    public static string FileName(DateTime local) => FileStem + "-" + local.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);

    /// <summary>How many of the user's newest actions the page lists.</summary>
    public const int HistoryLines = 20;

    /// <summary>The page forbids script and anything loaded from elsewhere; its own style block is all it needs.</summary>
    internal const string ContentPolicy = "default-src 'none'; style-src 'unsafe-inline'";

    /// <summary>The device page's own styles, after the shared ones: status words, the list of what needs attention, folded blocks.</summary>
    private static readonly string Style = ReportPage.BaseStyle
        + ".ok{color:var(--ok)}.warn{color:var(--warn)}.bad{color:var(--bad)}.info{color:var(--info)}"
        + ".pill{display:inline-block;padding:1px 9px;border-radius:999px;font-size:12px;font-weight:600;white-space:nowrap;color:var(--muted);background:var(--bar)}"
        + ".pill.ok{color:var(--ok);background:var(--ok-soft)}.pill.warn{color:var(--warn);background:var(--warn-soft)}.pill.bad{color:var(--bad);background:var(--bad-soft)}.pill.info{color:var(--info);background:var(--info-soft)}"
        + ".tile.ok b{color:var(--ok)}.tile.warn b{color:var(--warn)}.tile.bad b{color:var(--bad)}"
        + "table.facts{background:transparent}table.facts th{width:1%;color:var(--muted);font-weight:400;font-size:13px;vertical-align:top;background:none}table.facts td{vertical-align:top;overflow-wrap:anywhere}"
        + "td{vertical-align:top}td.st{width:1%}.sup{display:block;color:var(--muted);font-size:13px;margin-top:2px}"
        + "ul.attention{list-style:none;margin:0;padding:0}ul.attention li{margin:0 0 6px;padding:7px 10px;border-left:3px solid var(--line);background:var(--page)}"
        + "ul.attention li.bad{border-left-color:var(--bad);color:var(--text)}ul.attention li.warn{border-left-color:var(--warn);color:var(--text)}ul.attention a{font-weight:600}ul.attention .w{margin-right:8px}"
        + "p.calm{color:var(--ok);margin:0}"
        + ".panels details{border:1px solid var(--line);margin:8px 0;padding:8px 12px;background:var(--page)}"
        + ".panels summary{cursor:pointer;font-weight:600}.panels details p{margin:6px 0}.panels details table{margin-top:6px}"
        + ".check{border-top:1px solid var(--line);padding-top:12px;margin-top:12px}.note+.check{border-top:none;padding-top:0;margin-top:4px}"
        + ".check h3{color:var(--text);font-size:15px;margin:0 0 2px}"
        + "ul.history{margin:0;padding-left:18px}ul.history li{margin:3px 0}"
        // Printed, a folded block shows its content as well.
        + "@media print{.panels details>*{display:revert}}";

    /// <param name="status">The service's status, or null when the service could not be reached.</param>
    /// <param name="zone">The user's time zone (the local one when null); times on the page are in it.</param>
    /// <param name="firstLine">The first-line facts; null leaves them out.</param>
    /// <param name="apps">The app diagnosis as the window shows it; null when the apps were not read.</param>
    /// <param name="readOnlyChecks">The read-only checks the export ran first (or their newest results); null or empty leaves the section out.</param>
    /// <param name="appsNotRunBecause">Why the app diagnosis did not run for this report; null when it did or was not asked.</param>
    public static string Build(DeviceFacts facts, DsregInfo dsreg, IEnumerable<HealthResult> health, IEnumerable<string> history, DateTimeOffset generated, string productVersion,
        Protocol.StatusInfo status = null, TimeZoneInfo zone = null, FirstLineFacts firstLine = null, AppDiagnosis apps = null,
        IReadOnlyList<ReportCheck> readOnlyChecks = null, string appsNotRunBecause = null)
    {
        zone ??= TimeZoneInfo.Local;
        facts ??= new DeviceFacts();
        var checks = (health ?? Enumerable.Empty<HealthResult>()).ToList();
        var ran = (readOnlyChecks ?? Array.Empty<ReportCheck>()).Where(c => c != null).ToList();
        var nowUtc = generated.UtcDateTime;
        var local = TimeZoneInfo.ConvertTime(generated, zone);

        // The views, in the order of the page; the side bar is the overview and the views, each link opening its tab.
        var views = new List<(string Id, string Title)> { ("health", "Health checks") };
        if (ran.Count > 0) { views.Add(("checks", "Checks")); }
        views.Add(("apps", "Work apps"));
        views.Add(("device", "Device"));
        views.Add(("recent", "Recent actions"));
        // The side bar leads to the overview and to the views as one entry: the tabs above the views choose among them.
        var sections = new List<(string Id, string Title)> { ("summary", "Overview"), (views[0].Id, "Details") };

        var html = new StringBuilder(64 * 1024);
        ReportPage.Head(html, ProductInfo.DisplayName + " device report", Style + ReportPage.TabStyle(views.Select(v => v.Id).ToList()));
        ReportPage.Aside(html, "Device report", sections, productVersion);
        ReportPage.Header(html, "Device report",
            string.Join(" · ", new[] { facts.ComputerName, facts.User, "made " + ReportPage.When(local), ProductInfo.DisplayName + " " + productVersion }.Where(t => !string.IsNullOrWhiteSpace(t))));

        Overview(html, facts, checks, ran, apps, appsNotRunBecause, zone, nowUtc);

        ReportPage.Tabs(html, views);

        Panel(html, "health", "Health checks");
        HealthPanel(html, checks);
        html.Append("</section>\r\n");

        if (ran.Count > 0)
        {
            Panel(html, "checks", "Checks");
            html.Append("<p class=\"note\">").Append(E(ran.All(c => c.RanForReport)
                ? "The read-only checks the export ran before it wrote this page. They change nothing on the device."
                : "The read-only checks the export ran before it wrote this page; for a check it could not run, the newest result from the run history, with when and why. They change nothing on the device.")).Append("</p>\r\n");
            foreach (var check in ran) { Check(html, check, zone, nowUtc); }
            html.Append("</section>\r\n");
        }

        Panel(html, "apps", "Work apps");
        if (!string.IsNullOrWhiteSpace(appsNotRunBecause)) { Paragraph(html, "The apps were not read again for this report: " + appsNotRunBecause + ". The list below is the newest the app has."); }
        // Microsoft 365 Apps' own facts (Click-to-Run) go with its row; without one, at the end of the panel.
        if (!Apps(html, apps, zone, facts.Office) && facts.Office != null)
        {
            html.Append("<h3 style=\"margin-top:18px\">Microsoft 365 Apps on this device</h3>\r\n");
            FactTable(html, OfficeInstall.ReportLines(facts.Office));
        }
        html.Append("</section>\r\n");

        // The device's facts beside the Intune connection.
        html.Append("<section class=\"panel\" id=\"device\">\r\n<div class=\"cols\"><div>\r\n<h2>Device</h2>\r\n");
        FactTable(html, DeviceReport.HeaderLines(facts, dsreg, generated, productVersion, status, zone, firstLine));
        html.Append("</div><div>\r\n");
        if (status != null)
        {
            html.Append("<h2>Intune connection</h2>\r\n");
            FactTable(html, DeviceSettingRows.IntuneConnectionLines(status.Readouts?.IntuneConnection).Concat(new[] { DeviceSettingRows.MachineLine(status.Readouts?.Machine) }));
        }
        html.Append("</div></div>\r\n");
        // The deeper dsregcmd facts for a hard join or sign-in problem, each with what it means.
        html.Append("<h2 id=\"registration\" style=\"margin-top:28px\">").Append(E(DeviceRegistration.Heading)).Append("</h2>\r\n");
        var registration = DeviceRegistration.Lines(dsreg);
        if (registration.Count == 0) { Paragraph(html, "dsregcmd did not show these facts."); }
        else { FactTable(html, registration); }
        html.Append("</section>\r\n");

        Panel(html, "recent", "Recent " + ProductInfo.DisplayName + " actions");
        var recent = history?.ToList();
        if (recent == null) { Paragraph(html, "The history could not be read."); }
        else if (recent.Count == 0) { Paragraph(html, "No actions recorded yet."); }
        else
        {
            html.Append("<ul class=\"history\">\r\n");
            foreach (var line in recent) { html.Append("<li>").Append(E(RunWords.HistoryLine(line))).Append("</li>\r\n"); }
            html.Append("</ul>\r\n");
        }
        html.Append("</section>\r\n");
        ReportPage.End(html, productVersion);
        return html.ToString();
    }

    /// <summary>A view's panel with its heading; the caller closes it.</summary>
    private static void Panel(StringBuilder html, string id, string title)
        => html.Append("<section class=\"panel\" id=\"").Append(id).Append("\">\r\n<h2>").Append(E(title)).Append("</h2>\r\n");

    /// <summary>
    /// The top of the page: four tiles (what needs attention, the health checks, the work apps, the
    /// device), what needs attention with a link to each, and each part's result in a line.
    /// </summary>
    private static void Overview(StringBuilder html, DeviceFacts facts, List<HealthResult> health, List<ReportCheck> ran, AppDiagnosis apps, string appsNotRunBecause, TimeZoneInfo zone, DateTime nowUtc)
    {
        var items = AttentionItems(health, ran, apps);
        var problems = items.Count(i => i.Css == "bad");
        html.Append("<section class=\"card\" id=\"summary\">\r\n<h2>Overview</h2>\r\n<div class=\"tiles\">");
        Tile(html, items.Count.ToString(CultureInfo.InvariantCulture), items.Count == 1 ? "needs attention" : "need attention", problems > 0 ? "bad" : items.Count > 0 ? "warn" : "ok");
        var pass = health.Count(h => h.Status == HealthStatus.Pass);
        Tile(html, health.Count == 0 ? "-" : pass.ToString(CultureInfo.InvariantCulture) + " of " + health.Count.ToString(CultureInfo.InvariantCulture), "health checks OK", "");
        var appsRan = apps != null && apps.Run is not (DiagnosisRunState.NotRun or DiagnosisRunState.Running);
        var read = appsRan && apps.Problem == null;
        var attention = read ? apps.Apps.Count(a => a.NeedsAttention) : 0;
        Tile(html, read ? apps.Apps.Count.ToString(CultureInfo.InvariantCulture) : "-",
            !appsRan ? "work apps, not read" : !read ? "work apps, could not be read"
                : "work apps, " + (attention == 0 ? "none needs attention" : attention == 1 ? "1 needs attention" : attention.ToString(CultureInfo.InvariantCulture) + " need attention"), "");
        html.Append("<div class=\"tile big\"><b title=\"").Append(E(facts.ComputerName)).Append("\">").Append(E(string.IsNullOrWhiteSpace(facts.ComputerName) ? "-" : facts.ComputerName))
            .Append("</b><span>").Append(E(facts.OperatingSystem)).Append("</span></div></div>\r\n");

        html.Append("<div class=\"cols\"><div>\r\n<h3>Needs attention</h3>\r\n");
        Attention(html, items);
        html.Append("</div><div>\r\n<h3>Results</h3>\r\n");
        Summary(html, health, ran, apps, appsNotRunBecause, zone, nowUtc);
        html.Append("</div></div>\r\n</section>\r\n");
    }

    private static void Tile(StringBuilder html, string value, string label, string css)
        => html.Append("<div class=\"tile").Append(css.Length > 0 ? " " + css : "").Append("\"><b>").Append(E(value)).Append("</b><span>").Append(E(label)).Append("</span></div>");

    /// <summary>The health checks: a line with the counts, then every check with its status, what was found and the hint for IT support.</summary>
    private static void HealthPanel(StringBuilder html, List<HealthResult> checks)
    {
        if (checks.Count == 0)
        {
            Paragraph(html, "No health check was read.");
            return;
        }
        var pass = checks.Count(h => h.Status == HealthStatus.Pass);
        var warn = checks.Count(h => h.Status == HealthStatus.Warn);
        var fail = checks.Count - pass - warn;
        html.Append("<p class=\"note\">").Append(E(Words.Count(pass, "OK", "OK") + " · " + Words.Count(warn, "warning") + " · " + Words.Count(fail, "problem"))).Append("</p>\r\n");
        html.Append("<table>\r\n<tr><th>Status</th><th>Check</th><th>What was found</th></tr>\r\n");
        foreach (var r in checks)
        {
            html.Append("<tr><td class=\"st\"><span class=\"pill ").Append(HealthClass(r)).Append("\">").Append(E(r.StatusWord)).Append("</span></td><td>").Append(E(HealthChecks.ReportName(r.Name)))
                .Append(HealthView.InApp(r.Name) is string inApp && !string.Equals(inApp, HealthChecks.ReportName(r.Name), StringComparison.OrdinalIgnoreCase) ? "<span class=\"sup\">In the app: " + E(inApp) + "</span>" : "")
                .Append("</td><td>").Append(E(r.ReportDetail));
            if (!string.IsNullOrWhiteSpace(r.Support)) { html.Append("<span class=\"sup\">For IT support: ").Append(E(r.Support)).Append("</span>"); }
            html.Append("</td></tr>\r\n");
        }
        html.Append("</table>\r\n");
    }

    /// <summary>
    /// What needs attention: each read-only check (Defender blocks first) whose result is a warning
    /// or a problem, each health check that is not OK and each work app that needs attention.
    /// </summary>
    private static List<(string Anchor, string Name, string Text, string Css)> AttentionItems(List<HealthResult> health, List<ReportCheck> ran, AppDiagnosis apps)
    {
        var items = new List<(string Anchor, string Name, string Text, string Css)>();
        foreach (var check in DefenderFirst(ran).Where(c => c.Tone is Tone.Warning or Tone.Error))
        {
            items.Add((check.Anchor, check.Name, check.Status, check.Tone == Tone.Error ? "bad" : "warn"));
        }
        foreach (var r in health.Where(r => r.Status != HealthStatus.Pass))
        {
            items.Add(("health", HealthChecks.ReportName(r.Name), r.ReportDetail, HealthClass(r)));
        }
        if (apps != null && apps.Run is not (DiagnosisRunState.NotRun or DiagnosisRunState.Running) && apps.Problem == null)
        {
            foreach (var a in apps.Apps.Where(a => a.NeedsAttention).OrderBy(a => a.App.Label, StringComparer.OrdinalIgnoreCase))
            {
                items.Add(("apps", a.App.Label, StatusWord(a), AppClass(a)));
            }
            // A remediation that does not do its job is no app, but the service desk must not read "nothing needs attention".
            if (apps.RemediationsFailing > 0)
            {
                items.Add(("apps", "Remediations", RemediationsText(apps.RemediationsFailing), "warn"));
            }
        }
        return items;
    }

    /// <summary>The line for remediations that do not do their job; which ones and why is in the support package.</summary>
    internal static string RemediationsText(int failing)
        => EndpointToolbelt.Platform.TextFormat.Count(failing, "remediation") + (failing == 1 ? " fails" : " fail") + " or still finds its issue; a support package names " + (failing == 1 ? "it" : "them") + " and the script that failed";

    /// <summary>The list of what needs attention, each with its severity in a word and a link to it.</summary>
    private static void Attention(StringBuilder html, List<(string Anchor, string Name, string Text, string Css)> items)
    {
        if (items.Count == 0)
        {
            html.Append("<p class=\"calm\">Nothing needs attention in these checks.</p>\r\n");
            return;
        }
        html.Append("<ul class=\"attention\">\r\n");
        foreach (var (anchor, name, text, css) in items)
        {
            html.Append("<li class=\"").Append(css).Append("\"><span class=\"w pill ").Append(css).Append("\">").Append(AttentionWord(css)).Append("</span><a href=\"#").Append(anchor).Append("\">").Append(E(name)).Append("</a>");
            if (!string.IsNullOrWhiteSpace(text)) { html.Append(": ").Append(E(text.Trim())); }
            html.Append("</li>\r\n");
        }
        html.Append("</ul>\r\n");
    }

    /// <summary>The severity of an attention line in a word, so it does not rest on its colour alone.</summary>
    private static string AttentionWord(string css) => css switch
    {
        "bad" => "Problem",
        "warn" => "Warning",
        _ => "Check",
    };

    /// <summary>The read-only checks with Check Defender blocks first, the others in their order.</summary>
    private static IEnumerable<ReportCheck> DefenderFirst(IEnumerable<ReportCheck> ran)
        => ran.OrderByDescending(c => string.Equals(c.Name, DefenderCheck.Name, StringComparison.Ordinal));

    /// <summary>
    /// Each part's result in a line: the health checks in counts, the work apps that need attention,
    /// and each read-only check's result, each with a link to its view.
    /// </summary>
    private static void Summary(StringBuilder html, List<HealthResult> health, List<ReportCheck> ran, AppDiagnosis apps, string appsNotRunBecause, TimeZoneInfo zone, DateTime nowUtc)
    {
        html.Append("<table class=\"facts\">\r\n");
        var pass = health.Count(h => h.Status == HealthStatus.Pass);
        var warn = health.Count(h => h.Status == HealthStatus.Warn);
        var fail = health.Count - pass - warn;
        LinkRow(html, "Health checks", "health", health.Count == 0 ? "none read" : Words.Count(pass, "OK", "OK") + ", " + Words.Count(warn, "warning") + ", " + Words.Count(fail, "problem"),
            fail > 0 ? "bad" : warn > 0 ? "warn" : "ok");
        if (apps == null || apps.Run is DiagnosisRunState.NotRun or DiagnosisRunState.Running) { LinkRow(html, "Work apps", "apps", "not read", "muted"); }
        else if (apps.Problem != null) { LinkRow(html, "Work apps", "apps", apps.Problem.Title, "warn"); }
        else
        {
            var attention = apps.Apps.Count(a => a.NeedsAttention);
            var counts = Words.Count(apps.Apps.Count, "app") + ", " + (attention == 0 ? "none needs attention" : attention == 1 ? "1 needs attention" : attention.ToString(CultureInfo.InvariantCulture) + " need attention");
            // Not read again for this report: the row says from when its reading is, and is never shown as a fresh OK.
            var stale = !string.IsNullOrWhiteSpace(appsNotRunBecause);
            var read = stale ? " (" + (apps.CapturedUtc is DateTime captured ? ToolRuns.ShortWhen(captured, zone, nowUtc) + ", " : "") + "not read again)" : "";
            LinkRow(html, "Work apps", "apps", counts + read, attention > 0 ? "warn" : stale ? "muted" : "ok");
        }
        foreach (var check in DefenderFirst(ran))
        {
            var when = check.RanUtc is DateTime utc ? " (" + ToolRuns.ShortWhen(utc, zone, nowUtc) + (check.RanForReport ? "" : ", not run again") + ")" : "";
            LinkRow(html, check.Name, check.Anchor, (check.Status.Length > 0 ? check.Status : "no result") + when, ToneClass(check.Tone));
        }
        html.Append("</table>\r\n");
    }

    private static void LinkRow(StringBuilder html, string label, string id, string value, string css)
        => html.Append("<tr><th><a href=\"#").Append(id).Append("\">").Append(E(label)).Append("</a></th><td class=\"").Append(css).Append("\">").Append(E(value)).Append("</td></tr>\r\n");

    /// <summary>A read-only check: when it ran (or why not and from when its result is), its result and its cards.</summary>
    private static void Check(StringBuilder html, ReportCheck check, TimeZoneInfo zone, DateTime nowUtc)
    {
        html.Append("<div class=\"check\">\r\n<h3 id=\"").Append(check.Anchor).Append("\">").Append(E(check.Name)).Append("</h3>\r\n");
        html.Append("<p class=\"note\">").Append(E(check.When(zone, nowUtc))).Append("</p>\r\n");
        if (check.Status.Length > 0) { html.Append("<p class=\"").Append(ToneClass(check.Tone)).Append("\">").Append(E(check.Status)).Append("</p>\r\n"); }
        foreach (var card in check.Cards)
        {
            // A result in parts ("Last 3 days", "Earlier (up to 14 days)"): each part's heading before its first card.
            if (!string.IsNullOrWhiteSpace(card.Section)) { html.Append("<h4>").Append(E(card.Section)).Append("</h4>\r\n"); }
            var css = CardClass(card.Kind);
            html.Append(card.Kind is CardKind.Error or CardKind.Warning ? "<details open>" : "<details>").Append("<summary><span class=\"").Append(css).Append("\">")
                .Append(E(card.Word)).Append("</span> ").Append(E(card.Title)).Append("</summary>\r\n");
            foreach (var line in (card.Detail ?? "").Replace("\r\n", "\n").Split('\n')) { Paragraph(html, line); }
            if (!string.IsNullOrWhiteSpace(card.NextStep)) { Paragraph(html, "Next step: " + card.NextStep); }
            if (!string.IsNullOrWhiteSpace(card.Support)) { Paragraph(html, "For IT support: " + card.Support); }
            html.Append("</details>\r\n");
        }
        html.Append("</div>\r\n");
    }

    // The colour only repeats the word or sentence next to it.
    private static string ToneClass(Tone tone) => tone switch
    {
        Tone.Success => "ok",
        Tone.Warning => "warn",
        Tone.Error => "bad",
        Tone.Info => "info",
        _ => "muted",
    };

    private static string CardClass(CardKind kind) => kind switch
    {
        CardKind.Ok => "ok",
        CardKind.Warning => "warn",
        CardKind.Error => "bad",
        CardKind.Change => "info",
        _ => "info",
    };

    /// <summary>
    /// The apps of the diagnosis: the run, a table of every app, then each app's own block (open when it needs
    /// attention); the Microsoft 365 Apps block also has Click-to-Run's facts. True when a Microsoft 365 Apps block was written.
    /// </summary>
    private static bool Apps(StringBuilder html, AppDiagnosis apps, TimeZoneInfo zone, OfficeInstall office)
    {
        if (apps == null || apps.Run is DiagnosisRunState.NotRun or DiagnosisRunState.Running)
        {
            Paragraph(html, "The work apps were not read before this report was made. In the app, choose \"Check my apps\" on Home (it changes nothing), then save the report again.");
            return false;
        }
        Paragraph(html, AppDecisions.RunLine(apps, zone));
        if (apps.Problem != null) { Finding(html, apps.Problem, zone, open: true); }
        var list = apps.Apps.OrderByDescending(a => a.NeedsAttention).ThenBy(a => a.App.Label, StringComparer.OrdinalIgnoreCase).ThenBy(a => a.App.Scope, StringComparer.Ordinal).ToList();
        if (list.Count == 0)
        {
            if (apps.Problem == null) { Paragraph(html, apps.Present ? "No app is recorded for this device or this user." : "The Intune Management Extension has no app state on this device."); }
            return false;
        }
        var attention = list.Count(a => a.NeedsAttention);
        var counts = Words.Count(list.Count, "app") + " listed, " + (attention == 0 ? "none needs attention" : attention == 1 ? "1 needs attention" : attention.ToString(CultureInfo.InvariantCulture) + " need attention") + ".";
        if (apps.Records > apps.Listed && apps.Listed > 0) { counts += " The device has " + Words.Count(apps.Records, "app record") + "; the first " + apps.Listed.ToString(CultureInfo.InvariantCulture) + " are listed."; }
        if (apps.OtherScopes > 0) { counts += " Apps of " + Words.Count(apps.OtherScopes, "other user") + " of this device are not shown."; }
        if (!apps.UserScope) { counts += " The apps assigned to this user could not be read; only the device's apps are listed."; }
        Paragraph(html, counts);

        // Every app in one table, those that need attention first; then each app's own block, open
        // when it needs attention.
        AppTable(html, list);
        html.Append("<h3 style=\"margin-top:18px\">Each app</h3>\r\n");
        foreach (var a in list) { Finding(html, a, zone, open: a.NeedsAttention, office); }
        return list.Any(a => a.App.IsOffice);
    }

    private static void AppTable(StringBuilder html, IEnumerable<AppFinding> apps)
    {
        html.Append("<table>\r\n<tr><th>Status</th><th>App</th><th>Assigned to</th><th>Next step</th></tr>\r\n");
        foreach (var a in apps)
        {
            html.Append("<tr><td class=\"st\"><span class=\"pill ").Append(AppClass(a)).Append("\">").Append(E(StatusWord(a))).Append("</span></td><td>").Append(E(a.App.Label))
                .Append("</td><td>").Append(E(Where(a))).Append("</td><td>").Append(E(a.NextText)).Append("</td></tr>\r\n");
        }
        html.Append("</table>\r\n");
    }

    /// <summary>One app (or the diagnosis's own problem) with everything the app's card and Copy details for IT say about it.</summary>
    private static void Finding(StringBuilder html, AppFinding finding, TimeZoneInfo zone, bool open, OfficeInstall office = null)
    {
        var hasApp = !string.IsNullOrEmpty(finding.App?.AppId);
        html.Append(open ? "<details open>" : "<details>").Append("<summary>").Append(E(hasApp ? finding.App.Label : finding.Title));
        if (hasApp) { html.Append(" <span class=\"pill ").Append(AppClass(finding)).Append("\">").Append(E(StatusWord(finding))).Append("</span>"); }
        html.Append("</summary>\r\n");
        if (hasApp) { Paragraph(html, finding.Title); }
        foreach (var text in new[] { finding.Text, finding.Evidence, finding.Uncertainty, finding.Caveat }) { Paragraph(html, text); }
        if (!string.IsNullOrWhiteSpace(finding.NextText)) { Paragraph(html, "Next step: " + finding.NextText); }
        if (!string.IsNullOrWhiteSpace(finding.Support)) { Paragraph(html, "For IT support: " + finding.Support); }
        if (!string.IsNullOrWhiteSpace(finding.Record)) { Paragraph(html, finding.Record); }
        if (hasApp)
        {
            html.Append("<table class=\"facts\">\r\n");
            foreach (var (label, value) in AppDecisions.DetailFacts(finding, zone)) { FactRow(html, label, value); }
            // Microsoft 365 Apps: what Click-to-Run reports (version, platform, channel) and how to repair it.
            if (finding.App.IsOffice) { foreach (var (label, value) in OfficeInstall.ReportLines(office).Select(Pair)) { FactRow(html, label, value); } }
            html.Append("</table>\r\n");
            if (finding.NameFromEarlierLog) { Paragraph(html, "Name from an earlier IME log."); }
        }
        html.Append("</details>\r\n");
    }

    /// <summary>The state shown for an app: after a remedy what the check after it found, else the observed state.</summary>
    private static string StatusWord(AppFinding finding) => PostCheck.Word(finding);

    private static string Where(AppFinding finding)
    {
        var where = finding.ForBothScopes ? "this device and this user" : finding.App.Scope == "user" ? "this user" : "this device";
        return finding.App.KindWord.Length > 0 ? where + " (" + finding.App.KindWord + ")" : where;
    }

    // The colour only repeats the word next to it.
    private static string AppClass(AppFinding finding) => finding.Observation switch
    {
        AppObservation.Detected => "ok",
        AppObservation.Failed => finding.Severity == FindingSeverity.Error ? "bad" : "warn",
        AppObservation.AwaitingEvidence => "info",
        _ => finding.NeedsAttention ? "warn" : "muted",
    };

    private static string HealthClass(HealthResult row) => row.Status switch
    {
        HealthStatus.Pass => row.Info ? "info" : "ok",
        HealthStatus.Warn => "warn",
        _ => "bad",
    };

    private static void Paragraph(StringBuilder html, string text)
    {
        if (!string.IsNullOrWhiteSpace(text)) { html.Append("<p>").Append(E(text.Trim())).Append("</p>\r\n"); }
    }

    /// <summary>The report's "Label : text" lines as a two-column table; an empty line is left out.</summary>
    private static void FactTable(StringBuilder html, IEnumerable<string> lines)
    {
        html.Append("<table class=\"facts\">\r\n");
        foreach (var line in lines.Where(l => !string.IsNullOrWhiteSpace(l)))
        {
            var (label, value) = Pair(line);
            FactRow(html, label, value);
        }
        html.Append("</table>\r\n");
    }

    private static void FactRow(StringBuilder html, string label, string value)
        => html.Append("<tr><th>").Append(E(label)).Append("</th><td>").Append(E(value)).Append("</td></tr>\r\n");

    /// <summary>"Label   : text" split at its first colon; a line without one is all text.</summary>
    internal static (string Label, string Value) Pair(string line)
    {
        var colon = (line ?? "").IndexOf(':');
        return colon <= 0 ? ("", (line ?? "").Trim()) : (line.Substring(0, colon).Trim(), line.Substring(colon + 1).Trim());
    }

    /// <summary>HTML-encodes a value, and drops control characters a log value can carry.</summary>
    internal static string E(string text)
    {
        if (string.IsNullOrEmpty(text)) { return ""; }
        var clean = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            // Control characters except line breaks and tabs, and format characters (a direction
            // override or a zero-width character would make a value read differently than it is).
            if ((!char.IsControl(c) || c == '\n' || c == '\t') && CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.Format) { clean.Append(c); }
        }
        return WebUtility.HtmlEncode(clean.ToString());
    }
}

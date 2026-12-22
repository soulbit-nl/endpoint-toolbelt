using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using EndpointToolbelt.Protocol;

namespace EndpointToolbelt.App.Core;

/// <summary>
/// The support package's diagnosis for a person: Diagnosis.html, one page in the frame of the
/// exported report, and a short "Diagnosis" section for the device report in the package. Both are
/// views of the two JSON entries (the device's diagnosis/analysis.json and the user's
/// diagnosis/user.json), which stay the source. Every value from them is cleaned, cut and encoded,
/// and the lists are capped, so the page stays small whatever the entries hold.
/// </summary>
public static class DiagnosisPage
{
    public const string Entry = "Diagnosis.html";

    /// <summary>The device's diagnosis entry the service writes into the package.</summary>
    public const string DeviceEntry = "diagnosis/analysis.json";

    /// <summary>The heading of the section appended to the device report in the package.</summary>
    public const string TextHeading = "----- DIAGNOSIS -----";

    /// <summary>At most this many areas, issues and "not collected" lines are shown; the rest are counted.</summary>
    internal const int MaxAreas = 50;
    internal const int MaxIssues = 200;
    internal const int MaxMissing = 50;

    private static readonly string Style = ReportPage.BaseStyle
        + ".ok{color:var(--ok)}.warn{color:var(--warn)}.bad{color:var(--bad)}"
        + ".pill{display:inline-block;padding:1px 9px;border-radius:999px;font-size:12px;font-weight:600;white-space:nowrap;color:var(--muted);background:var(--bar)}"
        + ".pill.ok{color:var(--ok);background:var(--ok-soft)}.pill.warn{color:var(--warn);background:var(--warn-soft)}.pill.bad{color:var(--bad);background:var(--bad-soft)}"
        + ".tile.ok b{color:var(--ok)}.tile.warn b{color:var(--warn)}.tile.bad b{color:var(--bad)}"
        + ".tiles.five{grid-template-columns:repeat(5,minmax(0,1fr))}@media (max-width:900px){.tiles.five{grid-template-columns:repeat(2,1fr)}}"
        + "table.facts{background:transparent}table.facts th{width:1%;color:var(--muted);font-weight:400;font-size:13px;vertical-align:top;background:none}table.facts td{vertical-align:top;overflow-wrap:anywhere}"
        + "td{vertical-align:top;overflow-wrap:anywhere}td.st{width:1%}.sup{display:block;color:var(--muted);font-size:13px;margin-top:2px}"
        + "ul.attention{list-style:none;margin:0;padding:0}ul.attention li{margin:0 0 6px;padding:7px 10px;border-left:3px solid var(--line);background:var(--page)}"
        + "ul.attention li.bad{border-left-color:var(--bad)}ul.attention li.warn{border-left-color:var(--warn)}ul.attention .w{margin-right:8px}"
        + "p.calm{color:var(--ok);margin:0}ul.plain{margin:0;padding-left:18px}";

    private static readonly (string Id, string Title)[] Views = { ("areas", "Areas"), ("issues", "Issues"), ("device", "Device") };

    /// <summary>
    /// The page. <paramref name="device"/> is the device's analysis, null when it was not in the
    /// package or could not be read (<paramref name="deviceNote"/> says why); <paramref name="user"/>
    /// the user's, null when there is none. Times are shown in <paramref name="zone"/> (the local one
    /// when null) with their offset.
    /// </summary>
    public static string Html(DiagnosisAnalysis device, DiagnosisAnalysis user, string productVersion, TimeZoneInfo zone = null, string deviceNote = null)
    {
        // The version can come from the service's analysis; it is cut like every other value.
        productVersion = Clean(productVersion);
        zone ??= TimeZoneInfo.Local;
        var areas = Areas(device, user);
        var issues = (device?.Issues ?? new List<DiagnosisIssue>()).Where(i => i != null).ToList();
        var shownIssues = issues.Take(MaxIssues).ToList();
        var header = device?.Header ?? user?.Header;
        var measured = header?.MeasuredUtc;

        var html = new StringBuilder(32 * 1024);
        ReportPage.Head(html, ProductInfo.DisplayName + " diagnosis", Style + ReportPage.TabStyle(Views.Select(v => v.Id).ToList()));
        var sections = new List<(string Id, string Title)> { ("summary", "Overview") };
        sections.AddRange(Views);
        ReportPage.Aside(html, "Diagnosis", sections, productVersion ?? "");
        ReportPage.Header(html, "Diagnosis", string.Join(" · ", new[]
        {
            string.IsNullOrEmpty(measured) ? null : "measured " + When(measured, zone),
            ProductInfo.DisplayName + " " + (Clean(header?.ProductVersion) is { Length: > 0 } v ? v : productVersion),
        }.Where(t => !string.IsNullOrWhiteSpace(t))));

        // The overview: the counts, then what needs attention.
        html.Append("<section class=\"card\" id=\"summary\">\r\n<h2>Overview</h2>\r\n");
        if (device == null)
        {
            html.Append("<p class=\"note\">").Append(HtmlReport.E(DeviceMissingLine(deviceNote))).Append("</p>\r\n");
        }
        var open = issues.Count(Open);
        html.Append("<div class=\"tiles five\">");
        Tile(html, areas.Count(a => a.Area.Verdict == DiagnosisVerdicts.Problem), "problem", "problems", "bad");
        Tile(html, areas.Count(a => a.Area.Verdict == DiagnosisVerdicts.Warning), "warning", "warnings", "warn");
        Tile(html, areas.Count(a => a.Area.Verdict == DiagnosisVerdicts.Ok), "OK", "OK", "ok");
        Tile(html, areas.Count(a => a.Area.Verdict is not (DiagnosisVerdicts.Problem or DiagnosisVerdicts.Warning or DiagnosisVerdicts.Ok)), "unknown or not collected", "unknown or not collected", "");
        Tile(html, open, "open issue", "open issues", open > 0 ? "warn" : "ok");
        html.Append("</div>\r\n<h3>Needs attention</h3>\r\n");
        var attention = areas.Where(a => a.Area.Verdict is DiagnosisVerdicts.Problem or DiagnosisVerdicts.Warning)
            .OrderBy(a => a.Area.Verdict == DiagnosisVerdicts.Problem ? 0 : 1).ToList();
        var openIssues = shownIssues.Where(Open).ToList();
        if (attention.Count == 0 && openIssues.Count == 0)
        {
            html.Append("<p class=\"calm\">No area and no issue needs attention.</p>\r\n");
        }
        else
        {
            html.Append("<ul class=\"attention\">\r\n");
            foreach (var row in attention)
            {
                var css = VerdictCss(row.Area.Verdict);
                html.Append("<li class=\"").Append(css).Append("\"><span class=\"w ").Append(css).Append("\">").Append(HtmlReport.E(VerdictWord(row.Area.Verdict))).Append("</span><b>")
                    .Append(HtmlReport.E(AreaName(row.Area.Area))).Append("</b>: ").Append(HtmlReport.E(Clean(row.Area.Summary))).Append("</li>\r\n");
            }
            foreach (var issue in openIssues)
            {
                html.Append("<li class=\"warn\"><span class=\"w warn\">").Append(HtmlReport.E(StateWord(issue.State))).Append("</span><b>")
                    .Append(HtmlReport.E(IssueType(issue.Type))).Append("</b>: ").Append(HtmlReport.E(Subject(issue))).Append("</li>\r\n");
            }
            html.Append("</ul>\r\n");
        }
        html.Append("</section>\r\n");

        ReportPage.Tabs(html, Views);

        // The areas, the device's first, then the user's.
        html.Append("<section class=\"panel\" id=\"areas\">\r\n<h2>Areas</h2>\r\n");
        if (areas.Count == 0)
        {
            html.Append("<p class=\"note\">No area was in the package.</p>\r\n");
        }
        else
        {
            html.Append("<p class=\"note\">").Append(HtmlReport.E("Each area of the device, read as SYSTEM, and of the signed-in user, read by the app. Times in "
                + TimeText.ZoneLabel(zone, DateTime.UtcNow) + ".")).Append("</p>\r\n");
            html.Append("<table>\r\n<tr><th>Verdict</th><th>Area</th><th>What was found</th><th>Measured</th></tr>\r\n");
            foreach (var row in areas)
            {
                var a = row.Area;
                html.Append("<tr data-area=\"").Append(HtmlReport.E(Clean(a.Area))).Append("\"><td class=\"st\"><span class=\"pill ").Append(VerdictCss(a.Verdict)).Append("\">")
                    .Append(HtmlReport.E(VerdictWord(a.Verdict))).Append("</span></td><td>").Append(HtmlReport.E(AreaName(a.Area)))
                    .Append("<span class=\"sup\">").Append(HtmlReport.E(Clean(a.Area) + (row.FromUser ? " · user" : " · device"))).Append("</span></td><td>")
                    .Append(HtmlReport.E(Clean(a.Summary)));
                var evidence = Evidence(a);
                if (evidence.Length > 0) { html.Append("<span class=\"sup\">").Append(HtmlReport.E(evidence)).Append("</span>"); }
                var next = NextStep(a.Next);
                if (next.Length > 0) { html.Append("<span class=\"sup\">Next step: ").Append(HtmlReport.E(next)).Append("</span>"); }
                html.Append("</td><td>").Append(HtmlReport.E(string.IsNullOrEmpty(a.MeasuredUtc) ? "-" : When(a.MeasuredUtc, zone))).Append("</td></tr>\r\n");
            }
            html.Append("</table>\r\n");
        }
        html.Append("</section>\r\n");

        // The issues the device's analysis found.
        html.Append("<section class=\"panel\" id=\"issues\">\r\n<h2>Issues</h2>\r\n");
        if (device == null)
        {
            html.Append("<p class=\"note\">").Append(HtmlReport.E(DeviceMissingLine(deviceNote))).Append("</p>\r\n");
        }
        else if (issues.Count == 0)
        {
            html.Append("<p class=\"calm\">The device's analysis holds no issue.</p>\r\n");
        }
        else
        {
            html.Append("<table>\r\n<tr><th>State</th><th>Issue</th><th>Details</th><th>First seen</th><th>Last seen</th></tr>\r\n");
            foreach (var issue in shownIssues)
            {
                html.Append("<tr><td class=\"st\"><span class=\"pill ").Append(Open(issue) ? "warn" : "ok").Append("\">").Append(HtmlReport.E(StateWord(issue.State)))
                    .Append("</span></td><td>").Append(HtmlReport.E(Subject(issue))).Append("<span class=\"sup\">").Append(HtmlReport.E(IssueType(issue.Type))).Append("</span></td><td>");
                var details = IssueDetails(issue);
                html.Append(HtmlReport.E(details.Length == 0 ? "-" : details));
                foreach (var rule in RuleLines(issue, zone)) { html.Append("<span class=\"sup\">").Append(HtmlReport.E(rule)).Append("</span>"); }
                var next = NextStep(issue.Next);
                if (next.Length > 0) { html.Append("<span class=\"sup\">Next step: ").Append(HtmlReport.E(next)).Append("</span>"); }
                html.Append("</td><td>").Append(HtmlReport.E(string.IsNullOrEmpty(issue.FirstFailureUtc) ? "-" : When(issue.FirstFailureUtc, zone)))
                    .Append("</td><td>").Append(HtmlReport.E(string.IsNullOrEmpty(issue.LastFailureUtc) ? "-" : When(issue.LastFailureUtc, zone))).Append("</td></tr>\r\n");
            }
            html.Append("</table>\r\n");
            if (issues.Count > shownIssues.Count)
            {
                html.Append("<p class=\"note\">").Append(HtmlReport.E(Words.Count(issues.Count - shownIssues.Count, "more issue", "more issues") + " in " + DeviceEntry + ".")).Append("</p>\r\n");
            }
        }
        if (device?.Header is { IssuesTruncated: > 0 } truncated)
        {
            html.Append("<p class=\"note\">").Append(HtmlReport.E(Words.Count(truncated.IssuesTruncated, "issue was", "issues were") + " left out of the analysis to keep it within its size limit.")).Append("</p>\r\n");
        }
        html.Append("</section>\r\n");

        // The device's facts and what could not be collected.
        html.Append("<section class=\"panel\" id=\"device\">\r\n<h2>Device</h2>\r\n");
        if (device == null)
        {
            html.Append("<p class=\"note\">").Append(HtmlReport.E(DeviceMissingLine(deviceNote))).Append("</p>\r\n");
        }
        html.Append("<table class=\"facts\">\r\n");
        foreach (var (label, value) in Facts(device, user, zone))
        {
            html.Append("<tr><th>").Append(HtmlReport.E(label)).Append("</th><td>").Append(HtmlReport.E(value)).Append("</td></tr>\r\n");
        }
        html.Append("</table>\r\n<h3 style=\"margin-top:16px\">Not collected</h3>\r\n");
        var missing = Missing(device);
        if (device == null) { html.Append("<p class=\"note\">Not known: the device's analysis was not read.</p>\r\n"); }
        else if (missing.Count == 0) { html.Append("<p class=\"calm\">Every part of the package was collected.</p>\r\n"); }
        else
        {
            html.Append("<ul class=\"plain\">\r\n");
            foreach (var line in missing) { html.Append("<li>").Append(HtmlReport.E(line)).Append("</li>\r\n"); }
            html.Append("</ul>\r\n");
        }
        html.Append("<p class=\"note\" style=\"margin-top:16px\">").Append(HtmlReport.E("This page is a view of " + DeviceEntry + " and " + UserDiagnosis.Entry
            + " in the same package; those files are the source.")).Append("</p>\r\n");
        html.Append("</section>\r\n");

        ReportPage.End(html, productVersion ?? "");
        return html.ToString();
    }

    /// <summary>
    /// The short form for the device report: a heading, the areas (those that are not OK first),
    /// the issues and what could not be collected, one line each with indented details.
    /// </summary>
    public static string Text(DiagnosisAnalysis device, DiagnosisAnalysis user, TimeZoneInfo zone = null, string deviceNote = null)
    {
        zone ??= TimeZoneInfo.Local;
        var text = new StringBuilder(8 * 1024);
        text.Append(TextHeading).Append("\r\n");
        text.Append("From ").Append(DeviceEntry).Append(" and ").Append(UserDiagnosis.Entry).Append(" in this package; ").Append(Entry).Append(" shows the same as a page.\r\n");
        if (device == null) { text.Append(DeviceMissingLine(deviceNote)).Append("\r\n"); }
        var measured = (device?.Header ?? user?.Header)?.MeasuredUtc;
        if (!string.IsNullOrEmpty(measured)) { text.Append("Measured  : ").Append(When(measured, zone)).Append("\r\n"); }

        text.Append("\r\nAreas:\r\n");
        var areas = Areas(device, user);
        if (areas.Count == 0) { text.Append("  none\r\n"); }
        foreach (var row in areas.OrderBy(r => Rank(r.Area.Verdict)))
        {
            var a = row.Area;
            text.Append('[').Append(VerdictWord(a.Verdict)).Append("] ").Append(AreaName(a.Area)).Append(" (").Append(Clean(a.Area)).Append("): ").Append(Clean(a.Summary)).Append("\r\n");
            var evidence = Evidence(a);
            if (evidence.Length > 0) { text.Append("  Evidence: ").Append(evidence).Append("\r\n"); }
            var next = NextStep(a.Next);
            if (next.Length > 0) { text.Append("  Next step: ").Append(next).Append("\r\n"); }
        }

        text.Append("\r\nIssues:\r\n");
        var issues = (device?.Issues ?? new List<DiagnosisIssue>()).Where(i => i != null).ToList();
        if (device == null) { text.Append("  not known\r\n"); }
        else if (issues.Count == 0) { text.Append("  none\r\n"); }
        foreach (var issue in issues.Take(MaxIssues).OrderBy(i => Open(i) ? 0 : 1))
        {
            text.Append('[').Append(StateWord(issue.State)).Append("] ").Append(IssueType(issue.Type)).Append(": ").Append(Subject(issue)).Append("\r\n");
            var details = IssueDetails(issue);
            if (details.Length > 0) { text.Append("  ").Append(details).Append("\r\n"); }
            foreach (var rule in RuleLines(issue, zone)) { text.Append("  ").Append(rule).Append("\r\n"); }
            if (!string.IsNullOrEmpty(issue.FirstFailureUtc) || !string.IsNullOrEmpty(issue.LastFailureUtc))
            {
                text.Append("  First seen: ").Append(string.IsNullOrEmpty(issue.FirstFailureUtc) ? "-" : When(issue.FirstFailureUtc, zone))
                    .Append("; last seen: ").Append(string.IsNullOrEmpty(issue.LastFailureUtc) ? "-" : When(issue.LastFailureUtc, zone)).Append("\r\n");
            }
            var next = NextStep(issue.Next);
            if (next.Length > 0) { text.Append("  Next step: ").Append(next).Append("\r\n"); }
        }
        if (issues.Count > MaxIssues) { text.Append("  ").Append(Words.Count(issues.Count - MaxIssues, "more issue", "more issues")).Append(" in ").Append(DeviceEntry).Append("\r\n"); }

        text.Append("\r\nNot collected:\r\n");
        var missing = Missing(device);
        if (device == null) { text.Append("  not known\r\n"); }
        else if (missing.Count == 0) { text.Append("  nothing\r\n"); }
        foreach (var line in missing) { text.Append("  - ").Append(line).Append("\r\n"); }
        return text.ToString();
    }

    /// <summary>One area as shown, and whether it came from the user's entry.</summary>
    internal readonly struct AreaRow
    {
        public AreaRow(DiagnosisArea area, bool fromUser) { Area = area; FromUser = fromUser; }
        public DiagnosisArea Area { get; }
        public bool FromUser { get; }
    }

    /// <summary>
    /// The device's areas, each "notCollected" one replaced by the user's area of the same id; then
    /// the user's other areas. Capped at <see cref="MaxAreas"/>; one pass with a lookup, never a
    /// search per row.
    /// </summary>
    internal static List<AreaRow> Areas(DiagnosisAnalysis device, DiagnosisAnalysis user)
    {
        var userAreas = new Dictionary<string, DiagnosisArea>(StringComparer.Ordinal);
        var userOrder = new List<DiagnosisArea>();
        foreach (var area in (user?.Areas ?? new List<DiagnosisArea>()).Where(a => a != null).Take(MaxAreas))
        {
            userOrder.Add(area);
            var id = Clean(area.Area);
            if (!userAreas.ContainsKey(id)) { userAreas[id] = area; }
        }
        var used = new HashSet<DiagnosisArea>();
        var rows = new List<AreaRow>();
        foreach (var area in (device?.Areas ?? new List<DiagnosisArea>()).Where(a => a != null).Take(MaxAreas))
        {
            if (area.Verdict == DiagnosisVerdicts.NotCollected && userAreas.TryGetValue(Clean(area.Area), out var mine) && used.Add(mine))
            {
                rows.Add(new AreaRow(mine, true));
            }
            else
            {
                rows.Add(new AreaRow(area, false));
            }
        }
        foreach (var area in userOrder)
        {
            if (rows.Count >= MaxAreas * 2) { break; }
            if (!used.Contains(area)) { rows.Add(new AreaRow(area, true)); }
        }
        return rows;
    }

    private static List<string> Missing(DiagnosisAnalysis device) =>
        (device?.Header?.Missing ?? new List<string>()).Select(Clean).Where(m => m.Length > 0).Take(MaxMissing).ToList();

    private static IEnumerable<(string Label, string Value)> Facts(DiagnosisAnalysis device, DiagnosisAnalysis user, TimeZoneInfo zone)
    {
        var header = device?.Header;
        if (header != null)
        {
            yield return ("Product version", Dash(header.ProductVersion));
            yield return ("Measured", string.IsNullOrEmpty(header.MeasuredUtc) ? "-" : When(header.MeasuredUtc, zone));
            yield return ("Analysis", Dash(header.Status) + ", schema " + Dash(header.SchemaVersion) + ", rules " + Dash(header.RulesVersion));
            var d = header.Device;
            yield return ("Device ID", Dash(d?.DeviceId));
            yield return ("Tenant ID", Dash(d?.TenantId));
            yield return ("OS build", Dash(d?.OsBuild));
            yield return ("Enrollment ID", Dash(d?.EnrollmentId));
            yield return ("Time zone", Dash(d?.TimeZone));
        }
        if (user?.Header is { } mine)
        {
            yield return ("User areas measured", string.IsNullOrEmpty(mine.MeasuredUtc) ? "-" : When(mine.MeasuredUtc, zone));
        }
    }

    private static string DeviceMissingLine(string note) =>
        "The device's diagnosis (" + DeviceEntry + ") was not in the package or could not be read" + (string.IsNullOrWhiteSpace(note) ? "" : ": " + Clean(note)) + ". Only the user's areas are shown.";

    private static void Tile(StringBuilder html, int count, string one, string many, string css)
        => html.Append("<div class=\"tile").Append(css.Length > 0 ? " " + css : "").Append("\"><b>").Append(count.ToString(CultureInfo.InvariantCulture))
            .Append("</b><span>").Append(HtmlReport.E(count == 1 ? one : many)).Append("</span></div>");

    internal static bool Open(DiagnosisIssue issue) => issue.State is not (DiagnosisIssueStates.Resolved or DiagnosisIssueStates.ResolvedAfterStep);

    private static int Rank(string verdict) => verdict switch
    {
        DiagnosisVerdicts.Problem => 0,
        DiagnosisVerdicts.Warning => 1,
        DiagnosisVerdicts.Unknown => 2,
        DiagnosisVerdicts.NotCollected => 3,
        DiagnosisVerdicts.Ok => 4,
        _ => 2,
    };

    internal static string VerdictWord(string verdict) => verdict switch
    {
        DiagnosisVerdicts.Ok => "OK",
        DiagnosisVerdicts.Warning => "Warning",
        DiagnosisVerdicts.Problem => "Problem",
        DiagnosisVerdicts.Unknown => "Unknown",
        DiagnosisVerdicts.NotCollected => "Not collected",
        _ => Dash(verdict),
    };

    private static string VerdictCss(string verdict) => verdict switch
    {
        DiagnosisVerdicts.Ok => "ok",
        DiagnosisVerdicts.Warning => "warn",
        DiagnosisVerdicts.Problem => "bad",
        _ => "",
    };

    internal static string AreaName(string id) => id switch
    {
        DiagnosisAreaIds.Join => "Device join",
        DiagnosisAreaIds.ImeService => "Intune Management Extension service",
        DiagnosisAreaIds.MdmCertificate => "MDM device certificate",
        DiagnosisAreaIds.LastSync => "Last MDM sync",
        DiagnosisAreaIds.BitLocker => "BitLocker",
        DiagnosisAreaIds.Tpm => "TPM",
        DiagnosisAreaIds.SecureBoot => "Secure Boot",
        DiagnosisAreaIds.Firewall => "Windows Firewall",
        DiagnosisAreaIds.Clock => "Clock",
        DiagnosisAreaIds.FreeSpace => "Free space on the system drive",
        DiagnosisAreaIds.RestartPending => "Pending restart",
        DiagnosisAreaIds.SignInToken => "Single sign-on token (PRT)",
        DiagnosisAreaIds.WindowsHello => "Windows Hello for Business",
        DiagnosisAreaIds.Connectivity => "Device management connection",
        _ => Dash(id),
    };

    internal static string IssueType(string type) => type switch
    {
        DiagnosisIssueTypes.Win32Install => "Win32 app install",
        DiagnosisIssueTypes.Win32Removal => "Win32 app removal",
        DiagnosisIssueTypes.Win32Detection => "Win32 app detection",
        DiagnosisIssueTypes.ImeCheckIn => "IME check-in",
        DiagnosisIssueTypes.MdmSync => "MDM sync",
        DiagnosisIssueTypes.ConfigurationSetting => "Configuration setting",
        DiagnosisIssueTypes.MsiInstall => "MSI app install",
        DiagnosisIssueTypes.MsixInstall => "MSIX app install",
        DiagnosisIssueTypes.Remediation => "Remediation",
        DiagnosisIssueTypes.Esp => "Enrollment Status Page",
        _ => Dash(type),
    };

    internal static string StateWord(string state) => state switch
    {
        DiagnosisIssueStates.Failing => "Failing",
        DiagnosisIssueStates.LastFailedStateUnknown => "Failed, state now unknown",
        DiagnosisIssueStates.Waiting => "Waiting",
        DiagnosisIssueStates.InProgress => "In progress",
        DiagnosisIssueStates.Resolved => "Resolved",
        DiagnosisIssueStates.ResolvedAfterStep => "Resolved after a step",
        _ => Dash(state),
    };

    /// <summary>What the issue is about: its name, else its title, else its subject key.</summary>
    internal static string Subject(DiagnosisIssue issue) =>
        Clean(issue.Name) is { Length: > 0 } name ? name : Clean(issue.Title) is { Length: > 0 } title ? title : Dash(issue.SubjectKey);

    internal static string IssueDetails(DiagnosisIssue issue)
    {
        var parts = new List<string>(4);
        if (Clean(issue.SettingPath) is { Length: > 0 } path) { parts.Add("Setting path: " + path); }
        if (Clean(issue.ProductCode) is { Length: > 0 } code) { parts.Add("Product code: " + code); }
        if (Clean(issue.PackageFamilyName) is { Length: > 0 } family) { parts.Add("Package family name: " + family); }
        if (issue.ExitCode.HasValue) { parts.Add("Exit code: " + issue.ExitCode.Value.ToString(CultureInfo.InvariantCulture)); }
        return string.Join("; ", parts);
    }

    /// <summary>
    /// An app's checked detection rules, one line each ("Rule 2 fails (registry): ...: the key does
    /// not exist; similar: ..."), bounded and cleaned again, after a line with the time of the rule list.
    /// </summary>
    internal static List<string> RuleLines(DiagnosisIssue issue, TimeZoneInfo zone)
    {
        var lines = new List<string>();
        var rules = DiagnosisDetectionRuleBounds.Clean(issue?.DetectionRules);
        if (rules == null) { return lines; }
        lines.Add("Detection rules checked on this device" + (string.IsNullOrEmpty(issue.DetectionRulesUtc) ? "" : ", rule list of " + When(issue.DetectionRulesUtc, zone)) + ":");
        foreach (var rule in rules)
        {
            var result = rule.Result switch { DiagnosisDetectionRuleResults.Pass => "passes", DiagnosisDetectionRuleResults.Fail => "fails", _ => "not checked" };
            var line = "Rule " + rule.Index.ToString(CultureInfo.InvariantCulture) + " " + result + " (" + rule.Kind + "): " + Dash(rule.What) + ": " + Dash(rule.Found);
            if (rule.NearMisses.Count > 0) { line += "; similar: " + string.Join(", ", rule.NearMisses); }
            lines.Add(line);
        }
        return lines;
    }

    private static string Evidence(DiagnosisArea area) =>
        string.Join("; ", (area.Evidence ?? new List<DiagnosisPart>()).Where(p => p != null).Take(DiagnosisAreaBounds.MaxEvidence)
            .Select(p => (Clean(p.Kind), Clean(p.Value))).Where(p => p.Item2.Length > 0).Select(p => p.Item1.Length > 0 ? p.Item1 + ": " + p.Item2 : p.Item2));

    /// <summary>A next step in words: an action by the name the app gives it, IT support's text, or the kind.</summary>
    internal static string NextStep(DiagnosisNext next)
    {
        if (next == null) { return ""; }
        var text = Clean(next.Text);
        switch (next.Kind)
        {
            case DiagnosisNextKinds.Action:
                var action = Clean(next.Action);
                var name = Enum.TryParse<ToolbeltAction>(action, false, out var known) && Enum.IsDefined(typeof(ToolbeltAction), known) ? ActionText.Name(known) : Dash(action);
                return "Run " + name + (text.Length > 0 ? ". " + text : "");
            case DiagnosisNextKinds.Wait:
                return text.Length > 0 ? "Wait. " + text : "Wait, then check again.";
            case DiagnosisNextKinds.HandOver:
                return text.Length > 0 ? "Hand over to IT support. " + text : "Hand over to IT support.";
            case DiagnosisNextKinds.Support:
                return text.Length > 0 ? "For IT support: " + text : "For IT support.";
            case null:
            case "":
            case DiagnosisNextKinds.None:
                return text;
            default:
                return Clean(next.Kind) + (text.Length > 0 ? ": " + text : "");
        }
    }

    /// <summary>A contract time in the given zone with its offset ("2026-12-06 10:15 (UTC+01:00)"); the value itself when it is not a time.</summary>
    internal static string When(string iso, TimeZoneInfo zone)
    {
        var utc = TimeText.ParseUtc(Clean(iso));
        if (utc == null) { return Clean(iso); }
        zone ??= TimeZoneInfo.Local;
        if (!TimeText.TryLocal(utc.Value, zone, out var local)) { return utc.Value.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) + " UTC"; }
        return local.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) + " (UTC" + TimeText.Offset(zone.GetUtcOffset(utc.Value)) + ")";
    }

    /// <summary>A value from the JSON without control characters, trimmed and cut to the area bounds.</summary>
    private static string Clean(string value) => DiagnosisAreaBounds.Clean(value);

    private static string Dash(string value) => Clean(value) is { Length: > 0 } clean ? clean : "-";
}

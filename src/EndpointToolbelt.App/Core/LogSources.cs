using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using EndpointToolbelt.Platform;
using EndpointToolbelt.Protocol;

namespace EndpointToolbelt.App.Core;

/// <summary>
/// The log viewer's entries for what is not a text log: a saved event log, and a support or MDM
/// diagnostics package (its four cards first, then its files, each of which opens in the viewer).
/// </summary>
public static class LogSources
{
    /// <summary>The most bytes of a file in a package the viewer reads, as for a log file on disk.</summary>
    public const long MaxPackageFileBytes = LogFileReader.MaxRead;

    /// <summary>One entry per event, in the order the log holds them, with the event's own fields under it.</summary>
    public static List<LogEntry> FromEvents(IEnumerable<EventText> events)
    {
        var entries = new List<LogEntry>();
        if (events == null) { return entries; }
        foreach (var ev in events)
        {
            var entry = new LogEntry
            {
                Kind = ev.Level switch
                {
                    1 or 2 => LogKind.Error,
                    3 => LogKind.Warning,
                    _ => LogKind.Info,
                },
                Id = "Event " + ev.Id.ToString(CultureInfo.InvariantCulture),
                Component = ShortProvider(ev.Provider),
            };
            if (ev.TimeCreatedUtc.HasValue)
            {
                entry.Utc = DateTime.SpecifyKind(ev.TimeCreatedUtc.Value, DateTimeKind.Utc);
                // Shown in this PC's time zone, as Event Viewer does; the zone says so.
                var local = ev.TimeCreatedUtc.Value.ToLocalTime();
                entry.Date = local.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                entry.Time = local.ToString("HH:mm:ss", CultureInfo.InvariantCulture);
                entry.Zone = "this PC's time zone";
            }
            var fields = ev.Fields.Where(f => f.Value.Length > 0 && f.Value != "(null)").ToList();
            entry.Message = fields.Count == 0
                ? ev.LevelName + " event " + ev.Id.ToString(CultureInfo.InvariantCulture) + " without fields"
                : string.Join("; ", fields.Take(3).Select(f => f.Key + ": " + OneLine(f.Value)));
            foreach (var field in fields) { entry.Details.Add(field.Key + ": " + field.Value); }
            entry.Details.Add("Record " + ev.RecordId.ToString(CultureInfo.InvariantCulture) + (ev.Channel.Length > 0 ? " in " + ev.Channel : ""));
            entries.Add(entry);
        }
        return entries;
    }

    /// <summary>The package's four cards, then a marker, then one entry per file that opens it.</summary>
    public static List<LogEntry> FromPackage(PackageInventoryResult package)
    {
        var entries = new List<LogEntry>();
        if (package == null) { return entries; }
        foreach (var card in package.Cards)
        {
            var entry = new LogEntry
            {
                Kind = card.State switch
                {
                    CardState.Ok => LogKind.Ok,
                    CardState.Problem => LogKind.Error,
                    CardState.Warning => LogKind.Warning,
                    _ => LogKind.Info,
                },
                Component = "Package check",
                Message = card.Area + ": " + StateWords(card.State) + ". " + card.Summary,
            };
            if (card.Coverage.Length > 0) { entry.Details.Add(card.Coverage); }
            foreach (var proof in card.Proof)
            {
                entry.Details.Add(string.Join("  ", new[] { proof.Source, proof.Where, proof.Text }.Where(p => p.Length > 0)));
            }
            entries.Add(entry);
        }
        foreach (var note in package.Notes) { entries.Add(new LogEntry { Kind = LogKind.Warning, Component = "Package", Message = note }); }
        entries.AddRange(FromAnalysis(package));
        entries.Add(new LogEntry { Kind = LogKind.Marker, Message = "Files in the package (choose one and press Enter to open it)" });
        foreach (var item in package.Items)
        {
            var entry = new LogEntry
            {
                Kind = LogKind.Info,
                Component = item.Format,
                Message = item.Path + "  (" + Size(item.Length) + ")",
                // A refused file is not opened: its name may lead to another file of that name.
                Opens = item.Refused ? "" : item.Path,
            };
            if (item.Note.Length > 0) { entry.Details.Add(item.Note); }
            entries.Add(entry);
        }
        return entries;
    }

    /// <summary>The component of an entry that stands for an app or item the package's diagnosis judged.</summary>
    public const string AppCheck = "App check";

    /// <summary>
    /// The apps and items the device diagnosis in a Toolbelt support package judged, one entry each:
    /// the open ones first, with the verdict, its codes, the detection rules checked on the device and
    /// the next step, as the diagnosis wrote them. The viewer judges nothing itself here. An entry for
    /// a Win32 app opens the package's app install log with the app's ID searched.
    /// </summary>
    internal static List<LogEntry> FromAnalysis(PackageInventoryResult package)
    {
        var entries = new List<LogEntry>();
        var analysis = package?.Analysis;
        if (analysis == null)
        {
            if (package != null && package.AnalysisNote.Length > 0) { entries.Add(new LogEntry { Kind = LogKind.Warning, Component = "Package", Message = package.AnalysisNote + " The verdicts per app are not shown." }); }
            else if (package != null && package.Cards.Count > 0) { entries.Add(new LogEntry { Kind = LogKind.Info, Component = "Package", Message = "No " + ProductInfo.DisplayName + " diagnosis in this package, so no verdicts per app: they come with a support package from " + ProductInfo.DisplayName + "." }); }
            return entries;
        }
        var issues = (analysis.Issues ?? new List<DiagnosisIssue>()).Where(i => i != null).ToList();
        // Counted and ordered over the whole list before the cap, so resolved items never hide an open one.
        var open = issues.Count(DiagnosisPage.Open);
        var shown = issues.OrderBy(i => DiagnosisPage.Open(i) ? 0 : 1).Take(DiagnosisPage.MaxIssues).ToList();
        entries.Add(new LogEntry
        {
            Kind = LogKind.Marker,
            Message = "Apps and items judged on the device (" + open.ToString(CultureInfo.InvariantCulture) + (open == 1 ? " needs" : " need") + " attention; from " + PackageInventory.AnalysisEntry + ")",
        });
        var cut = analysis.Header?.IssuesTruncated ?? 0;
        if (cut > 0)
        {
            // The package left items out to stay within its size limit: the count above may miss some.
            entries.Add(new LogEntry { Kind = LogKind.Warning, Component = AppCheck, Message = Words.Count(cut, "item was", "items were") + " left out of the package's diagnosis to keep it within its size limit, so more may need attention than shown here." });
        }
        else if (issues.Count == 0) { entries.Add(new LogEntry { Kind = LogKind.Ok, Component = AppCheck, Message = "No app or item needed attention when the package was made." }); }
        var log = AppLog(package.Items);
        var zone = TimeZoneInfo.Local;
        foreach (var issue in shown)
        {
            var codes = (issue.LastFailure?.Codes ?? new List<DiagnosisCode>()).Where(c => c != null && !string.IsNullOrEmpty(c.Value)).Take(4).ToList();
            var message = IssueLine(issue);
            if (codes.Count > 0) { message += " (" + string.Join(", ", codes.Select(c => c.Value)) + ")"; }
            var entry = new LogEntry
            {
                Kind = issue.State switch
                {
                    DiagnosisIssueStates.Failing or DiagnosisIssueStates.LastFailedStateUnknown => LogKind.Error,
                    DiagnosisIssueStates.Waiting or DiagnosisIssueStates.InProgress => LogKind.Warning,
                    DiagnosisIssueStates.Resolved or DiagnosisIssueStates.ResolvedAfterStep => LogKind.Ok,
                    _ => LogKind.Warning,
                },
                Component = AppCheck,
                Message = message,
            };
            if (UtcOf(issue.LastFailureUtc ?? issue.LastConfirmed?.Utc) is { } utc)
            {
                entry.Utc = utc;
                var local = TimeZoneInfo.ConvertTimeFromUtc(utc, zone);
                entry.Date = local.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                entry.Time = local.ToString("HH:mm:ss", CultureInfo.InvariantCulture);
                entry.Zone = "this PC's time zone";
            }
            var scope = new List<string>(3);
            if (!string.IsNullOrEmpty(issue.Intent)) { scope.Add("Intent: " + issue.Intent); }
            if (issue.Revision.HasValue) { scope.Add("revision " + issue.Revision.Value.ToString(CultureInfo.InvariantCulture)); }
            if (issue.Attempts > 0) { scope.Add((issue.AttemptsLowerBound ? "at least " : "") + TextFormat.Count(issue.Attempts, "failed attempt")); }
            if (scope.Count > 0) { entry.Details.Add(string.Join(", ", scope)); }
            foreach (var code in codes) { entry.Details.Add(code.Value + ": " + (string.IsNullOrEmpty(code.Meaning) ? "no description known" : OneLine(code.Meaning))); }
            var details = DiagnosisPage.IssueDetails(issue);
            if (details.Length > 0) { entry.Details.Add(details); }
            entry.Details.AddRange(DiagnosisPage.RuleLines(issue, zone));
            if (!string.IsNullOrEmpty(issue.FirstFailureUtc) || !string.IsNullOrEmpty(issue.LastFailureUtc))
            {
                entry.Details.Add("First seen: " + (string.IsNullOrEmpty(issue.FirstFailureUtc) ? "-" : DiagnosisPage.When(issue.FirstFailureUtc, zone))
                    + "; last seen: " + (string.IsNullOrEmpty(issue.LastFailureUtc) ? "-" : DiagnosisPage.When(issue.LastFailureUtc, zone)));
            }
            var next = DiagnosisPage.NextStep(issue.Next);
            if (next.Length > 0) { entry.Details.Add("Next step: " + next); }
            if (AppId(issue) is { Length: > 0 } id && log.Length > 0)
            {
                entry.Opens = log;
                entry.Finds = id;
                entry.Details.Add("App ID " + id + "; Enter opens " + log + " with this ID searched.");
            }
            entries.Add(entry);
        }
        if (issues.Count > DiagnosisPage.MaxIssues) { entries.Add(new LogEntry { Kind = LogKind.Info, Component = AppCheck, Message = TextFormat.Count(issues.Count - DiagnosisPage.MaxIssues, "more item") + " in " + PackageInventory.AnalysisEntry + "." }); }
        return entries;
    }

    /// <summary>The app's ID from its subject key ("app:&lt;appId&gt;:device"), only when it is a GUID.</summary>
    /// <summary>
    /// "Subject: STATE. Type: title" for an issue with a name of its own; an issue known only by its title
    /// reads "Type: STATE. Title", so the title is not said twice.
    /// </summary>
    internal static string IssueLine(DiagnosisIssue issue)
    {
        var state = DiagnosisPage.StateWord(issue.State).ToUpperInvariant();
        var type = DiagnosisPage.IssueType(issue.Type);
        var title = string.IsNullOrEmpty(issue.Title) ? string.Empty : OneLine(issue.Title);
        var subject = DiagnosisPage.Subject(issue);
        if (title.Length > 0 && (DiagnosisAreaBounds.Clean(issue.Name) ?? string.Empty).Length == 0) { return type + ": " + state + ". " + title; }
        return subject + ": " + state + ". " + type + (title.Length > 0 ? ": " + title : string.Empty);
    }

    private static string AppId(DiagnosisIssue issue)
    {
        var key = issue.SubjectKey ?? "";
        if (!key.StartsWith("app:", StringComparison.Ordinal)) { return ""; }
        var end = key.IndexOf(':', 4);
        var id = end < 0 ? key.Substring(4) : key.Substring(4, end - 4);
        return Guid.TryParseExact(id, "D", out _) ? id : "";
    }

    /// <summary>The package's app install log: AppWorkload.log where the IME writes one, else the IME's own log.</summary>
    private static string AppLog(IReadOnlyList<PackageItem> items)
    {
        foreach (var name in AppLogNames)
        {
            var item = items.FirstOrDefault(i => !i.Refused && string.Equals(FileName(i.Path), name, StringComparison.OrdinalIgnoreCase));
            if (item != null) { return item.Path; }
        }
        return "";
    }

    private static readonly string[] AppLogNames = { "AppWorkload.log", "IntuneManagementExtension.log" };

    private static string FileName(string path) => path.Substring(path.LastIndexOf('/') + 1);

    private static DateTime? UtcOf(string iso) =>
        !string.IsNullOrEmpty(iso) && DateTime.TryParse(iso, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var utc)
            ? DateTime.SpecifyKind(utc, DateTimeKind.Utc) : null;

    /// <summary>A card's state in capitals, so it never depends on colour alone.</summary>
    public static string StateWords(CardState state) => state switch
    {
        CardState.Ok => "OK",
        CardState.Problem => "PROBLEM",
        CardState.NotPresent => "NOT PRESENT",
        CardState.LeftOut => "LEFT OUT",
        CardState.Warning => "WARNING",
        _ => "NOT PROVEN",
    };

    /// <summary>
    /// The bytes of a file in a package: <paramref name="path"/> as the package view lists it, with
    /// "MDMDiagnostics.zip/" in front for a file in the MDM package. Null when it is not there or refused.
    /// </summary>
    public static byte[] ReadFromPackage(string packagePath, string path, long maxBytes = MaxPackageFileBytes)
    {
        using var outer = SafeZipReader.Open(packagePath);
        var prefix = PackageInventory.MdmPackageName + "/";
        if (path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            var mdm = outer.Entries.FirstOrDefault(e => string.Equals(e.Path, PackageInventory.MdmPackageName, StringComparison.OrdinalIgnoreCase) && e.Refused.Length == 0);
            var inner = mdm == null ? null : outer.ReadBytes(mdm);
            if (inner == null) { return null; }
            using var zip = outer.OpenInner(inner);
            return zip.ReadBytes(zip.Find(path.Substring(prefix.Length)), maxBytes);
        }
        return outer.ReadBytes(outer.Find(path), maxBytes);
    }

    /// <summary>Text bytes as lines, decoded as a log file on disk is.</summary>
    public static List<string> Lines(byte[] bytes)
    {
        if (bytes == null || bytes.Length == 0) { return new List<string>(); }
        return LogFormats.Decode(bytes, bytes.Length).Split('\n').Select(l => l.TrimEnd('\r')).ToList();
    }

    private static string ShortProvider(string provider)
    {
        const string prefix = "Microsoft-Windows-";
        var name = provider ?? "";
        return name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ? name.Substring(prefix.Length) : name;
    }

    private static string OneLine(string text)
    {
        var line = (text ?? "").Replace('\r', ' ').Replace('\n', ' ').Trim();
        return line.Length <= 200 ? line : line.Substring(0, 200) + " ...";
    }

    private static string Size(long bytes)
    {
        if (bytes < 1024) { return bytes.ToString(CultureInfo.InvariantCulture) + " bytes"; }
        if (bytes < 1024 * 1024) { return (bytes / 1024.0).ToString("0.#", CultureInfo.InvariantCulture) + " KB"; }
        return (bytes / (1024.0 * 1024)).ToString("0.#", CultureInfo.InvariantCulture) + " MB";
    }
}

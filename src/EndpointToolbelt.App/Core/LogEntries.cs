using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace EndpointToolbelt.App.Core;

/// <summary>What one entry of the technical log is, for its type word and colour.</summary>
public enum LogKind
{
    Info,
    Step,
    Ok,
    Finding,
    Warning,
    Error,
    Change,
    App,
    Marker,
}

/// <summary>Which entries the technical log shows.</summary>
public enum LogFilter
{
    All,
    WarningsAndErrors,
    Errors,
    Findings,
    Changes,
}

/// <summary>
/// One entry of the technical log as a log reader shows it: its time, its type, its first line
/// and the lines that belong to it (a finding's detail, next step and text for IT support).
/// </summary>
public sealed class LogEntry
{
    /// <summary>The local time the timeline wrote (HH:mm:ss), or '' for a line without one.</summary>
    public string Time { get; set; } = "";

    public LogKind Kind { get; set; }

    /// <summary>The entry's own line, without its time and its type prefix.</summary>
    public string Message { get; set; } = "";

    /// <summary>The entry is a finding of the run (its kind is the finding's severity).</summary>
    public bool IsFinding { get; set; }

    /// <summary>The finding's ID ("DEFCHECK-BLOCK-2"), or ''.</summary>
    public string Id { get; set; } = "";

    /// <summary>The date the log wrote with the entry (as the log wrote it), or '' for a log that writes none.</summary>
    public string Date { get; set; } = "";

    /// <summary>What the date and time are measured in, where the log says or the format fixes it ("UTC", "+01:00", "local time"), or ''.</summary>
    public string Zone { get; set; } = "";

    /// <summary>The part of the program that wrote the entry (a log file's component column), or ''.</summary>
    public string Component { get; set; } = "";

    /// <summary>The entry's first line in its log file, from 1; 0 when it was not read from a file.</summary>
    public int Line { get; set; }

    /// <summary>The exact moment in UTC, with its fraction, where the log names one (UTC, an offset, an event's own time); null otherwise.</summary>
    public DateTime? Utc { get; set; }

    /// <summary>The date and time as the log wrote them, with the fraction, in the clock <see cref="Zone"/> names; null when not read.</summary>
    public DateTime? Wall { get; set; }

    /// <summary>For an entry of a merged timeline: its log and its place there, which stay when the timeline is put together again.</summary>
    public string Origin { get; set; } = "";

    /// <summary>The last line of a record written over several lines (a table record with a line break in a cell); 0 when it is one line.</summary>
    public int EndLine { get; set; }

    /// <summary>Why the entry is known noise (a line written as an error or warning on healthy devices), or '' when it is not.</summary>
    public string Noise { get; set; } = "";

    /// <summary>For an entry that stands for a file in a package: the file's path in the package, which the viewer opens; else ''.</summary>
    public string Opens { get; set; } = "";

    /// <summary>With <see cref="Opens"/>: what the search shows once that file is open (an app's ID), or ''.</summary>
    public string Finds { get; set; } = "";

    /// <summary>The lines written under the entry, in order.</summary>
    public List<string> Details { get; } = new();

    /// <summary>A copy with its own list of details, so the copy can grow while a search reads the original.</summary>
    public LogEntry Copy()
    {
        var copy = new LogEntry
        {
            Time = Time,
            Kind = Kind,
            Message = Message,
            IsFinding = IsFinding,
            Id = Id,
            Date = Date,
            Zone = Zone,
            Component = Component,
            Line = Line,
            EndLine = EndLine,
            Utc = Utc,
            Wall = Wall,
            Origin = Origin,
            Noise = Noise,
            Opens = Opens,
            Finds = Finds,
        };
        copy.Details.AddRange(Details);
        return copy;
    }

    /// <summary>The entry as the plain log wrote it: its lines joined, for the full text and the screen reader.</summary>
    public string FullText => Details.Count == 0 ? Message : Message + Environment.NewLine + string.Join(Environment.NewLine, Details);

    /// <summary>
    /// The type in one word, so the meaning never depends on colour alone; a finding that is a
    /// problem says PROBLEM, as its card does.
    /// </summary>
    public string Word => IsFinding && Kind == LogKind.Error ? FindingSeverityText.Word(FindingSeverity.Error) : LogEntries.Word(Kind);
}

/// <summary>
/// Reads the lines of the technical log (<see cref="Timeline"/>) back into entries, so the app can
/// show them as a log reader does: one row per entry with its time and type, filtered and
/// searched, and the whole entry below the list. The plain lines stay the one source: they are
/// what the run history and Open full log keep.
/// </summary>
public static class LogEntries
{
    private const int TimeLength = 8;

    public static List<LogEntry> Parse(IEnumerable<string> lines)
    {
        var entries = new List<LogEntry>();
        foreach (var raw in lines ?? Enumerable.Empty<string>())
        {
            var line = raw ?? "";
            if (line.Trim().Length == 0) { continue; }
            // A finding's other parts are indented under it, past its time.
            if (line.StartsWith("    ", StringComparison.Ordinal) && entries.Count > 0)
            {
                entries[entries.Count - 1].Details.Add(line.Trim());
                continue;
            }
            entries.Add(Entry(line));
        }
        return entries;
    }

    private static LogEntry Entry(string line)
    {
        if (line.StartsWith("----- ", StringComparison.Ordinal) && line.EndsWith(" -----", StringComparison.Ordinal))
        {
            return new LogEntry { Kind = LogKind.Marker, Message = line.Substring(6, line.Length - 12).Trim() };
        }
        var entry = new LogEntry();
        var text = line;
        if (HasTime(line))
        {
            entry.Time = line.Substring(0, TimeLength);
            text = line.Substring(TimeLength + 1);
        }
        if (Strip(ref text, "WARNING: ")) { entry.Kind = LogKind.Warning; }
        else if (Strip(ref text, "ERROR: ")) { entry.Kind = LogKind.Error; }
        else if (Strip(ref text, "CHANGE: ")) { entry.Kind = LogKind.Change; }
        else if (text.StartsWith("FINDING ", StringComparison.Ordinal) && text.IndexOf(": ", StringComparison.Ordinal) > 0)
        {
            // "FINDING WARNING DEFCHECK-BLOCK-2: title": the severity word, the ID, then the title.
            var colon = text.IndexOf(": ", StringComparison.Ordinal);
            var head = text.Substring(8, colon - 8);
            var space = head.IndexOf(' ');
            entry.Kind = FindingKind(space < 0 ? head : head.Substring(0, space));
            entry.IsFinding = true;
            entry.Id = space < 0 ? "" : head.Substring(space + 1).Trim();
            text = text.Substring(colon + 2);
        }
        else if (Strip(ref text, "APP ")) { entry.Kind = LogKind.App; }
        else if (text.StartsWith("== Step ", StringComparison.Ordinal))
        {
            entry.Kind = LogKind.Step;
            text = text.Trim().Trim('=').Trim();
        }
        entry.Message = text;
        return entry;
    }

    private static bool HasTime(string line)
        => line.Length > TimeLength && line[TimeLength] == ' '
            && DateTime.TryParseExact(line.Substring(0, TimeLength), "HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out _);

    private static bool Strip(ref string text, string prefix)
    {
        if (!text.StartsWith(prefix, StringComparison.Ordinal)) { return false; }
        text = text.Substring(prefix.Length);
        return true;
    }

    /// <summary>The kind of a finding by its severity word (<see cref="FindingSeverityText.Word"/>).</summary>
    private static LogKind FindingKind(string word)
    {
        if (word == FindingSeverityText.Word(FindingSeverity.Error)) { return LogKind.Error; }
        if (word == FindingSeverityText.Word(FindingSeverity.Warning)) { return LogKind.Warning; }
        if (word == FindingSeverityText.Word(FindingSeverity.Ok)) { return LogKind.Ok; }
        return LogKind.Finding;
    }

    public static string Word(LogKind kind) => kind switch
    {
        LogKind.Step => "STEP",
        LogKind.Ok => "OK",
        LogKind.Finding => "FINDING",
        LogKind.Warning => "WARNING",
        LogKind.Error => "ERROR",
        LogKind.Change => "CHANGE",
        LogKind.App => "APP",
        LogKind.Marker => "DATE",
        _ => "INFO",
    };

    /// <summary>Whether an entry is shown: by the filter, and by the search text in any of its lines (case ignored).</summary>
    public static bool Shows(LogEntry entry, LogFilter filter, string search)
    {
        if (entry == null) { return false; }
        var kept = filter switch
        {
            LogFilter.WarningsAndErrors => entry.Kind is LogKind.Warning or LogKind.Error,
            LogFilter.Errors => entry.Kind == LogKind.Error,
            LogFilter.Findings => entry.IsFinding,
            LogFilter.Changes => entry.Kind == LogKind.Change,
            _ => true,
        };
        if (!kept) { return false; }
        var term = (search ?? "").Trim();
        return term.Length == 0 || entry.FullText.IndexOf(term, StringComparison.OrdinalIgnoreCase) >= 0 || entry.Id.IndexOf(term, StringComparison.OrdinalIgnoreCase) >= 0
            || entry.Component.IndexOf(term, StringComparison.OrdinalIgnoreCase) >= 0;
    }

    /// <summary>How many entries each filter shows, for the counts on its button.</summary>
    public static int Count(IEnumerable<LogEntry> entries, LogFilter filter) => entries.Count(e => Shows(e, filter, ""));
}

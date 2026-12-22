using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security;
using System.Text;
using EndpointToolbelt.Platform;

namespace EndpointToolbelt.App.Core;

/// <summary>How a log file writes its entries.</summary>
public enum LogFormat
{
    /// <summary>Lines without a known layout: a date and time at the start when there is one, the type from words such as "error" and "warning".</summary>
    Plain,

    /// <summary>The layout of Configuration Manager, the Intune Management Extension and many installers: <c>&lt;![LOG[text]LOG]!&gt;&lt;time="" date="" component="" type="1"&gt;</c>.</summary>
    CmTrace,

    /// <summary>Fields in brackets and then the text: <c>[2026-12-18 10:16:22.123] [Install] [Component] [Warning] :: text</c>.</summary>
    Bracketed,

    /// <summary>The technical log of an Endpoint Toolbelt run, as Open full log and the run history keep it.</summary>
    Run,

    /// <summary>
    /// A format with documented lines of its own (Windows Installer, servicing, Windows Update, SetupAPI, W3C,
    /// JSON lines, CSV, a registry export and others), read line by line with its own rules.
    /// </summary>
    Structured,
}

/// <summary>
/// Reads the lines of a log file into entries for the log viewer, in the layouts IT support meets
/// most: Configuration Manager's (which the Intune Management Extension and many installers also
/// write), fields in brackets, Endpoint Toolbelt's own run logs and plain text. An entry keeps
/// every line of its own: a message over several lines and a stack trace stay one entry.
/// </summary>
public static class LogFile
{
    private const string CmStart = "<![LOG[";
    private const string CmEnd = "]LOG]!>";
    private const string RunHeader = "===== ENDPOINT TOOLBELT";

    /// <summary>The format in words, for the viewer's status line.</summary>
    public static string Name(LogFormat format) => format switch
    {
        LogFormat.CmTrace => LogFormats.CmTraceName,
        LogFormat.Bracketed => "bracketed log format",
        LogFormat.Run => ProductInfo.DisplayName + " run log",
        LogFormat.Structured => "a format of its own",
        _ => "plain text",
    };

    /// <summary>The format of the first lines that say something; plain text when none of them does.</summary>
    public static LogFormat Detect(IReadOnlyList<string> lines)
    {
        if (lines == null) { return LogFormat.Plain; }
        var seen = 0;
        int bracketed = 0, run = 0;
        foreach (var line in lines)
        {
            if (string.IsNullOrWhiteSpace(line)) { continue; }
            if (line.IndexOf(CmStart, StringComparison.Ordinal) >= 0) { return LogFormat.CmTrace; }
            // A saved run log starts with its header line.
            if (seen == 0 && line.TrimStart('\uFEFF').StartsWith(RunHeader, StringComparison.Ordinal)) { return LogFormat.Run; }
            if (Bracketed(line, out _)) { bracketed++; }
            if (IsRunLine(line)) { run++; }
            if (++seen >= 50) { break; }
        }
        if (run > 0 && run * 2 >= seen) { return LogFormat.Run; }
        if (bracketed > 0 && bracketed * 2 >= seen) { return LogFormat.Bracketed; }
        return LogFormat.Plain;
    }

    /// <summary>The entries of <paramref name="lines"/>; <paramref name="firstLine"/> is the line number of the first one in its file.</summary>
    public static List<LogEntry> Parse(IReadOnlyList<string> lines, LogFormat format, int firstLine = 1)
    {
        var entries = format switch
        {
            LogFormat.CmTrace => ParseCmTrace(lines, firstLine),
            LogFormat.Run => ParseRun(lines, firstLine),
            _ => ParseLines(lines, format, firstLine),
        };
        return entries;
    }

    // --- Endpoint Toolbelt's own run log ----------------------------------------------------

    /// <summary>A line of the technical log: its time, a space and then a type the log writes.</summary>
    private static bool IsRunLine(string line)
    {
        if (line.Length < 10 || line[8] != ' ' || !IsClock(line, 0)) { return false; }
        var rest = line.Substring(9);
        return rest.StartsWith("WARNING: ", StringComparison.Ordinal) || rest.StartsWith("ERROR: ", StringComparison.Ordinal)
            || rest.StartsWith("CHANGE: ", StringComparison.Ordinal) || rest.StartsWith("FINDING ", StringComparison.Ordinal)
            || rest.StartsWith("== Step ", StringComparison.Ordinal) || rest.StartsWith("APP ", StringComparison.Ordinal);
    }

    /// <summary>
    /// A run's technical log, or a saved run log: its header lines, its sections ("----- RESULT
    /// -----"), its result cards ("[WARNING] title" with their lines indented under them) and its
    /// timeline. A line that starts with a space belongs to the entry above it.
    /// </summary>
    private static List<LogEntry> ParseRun(IReadOnlyList<string> lines, int firstLine)
    {
        var entries = new List<LogEntry>();
        for (var i = 0; i < lines.Count; i++)
        {
            var line = (lines[i] ?? "").TrimStart('\uFEFF').TrimEnd('\r');
            if (line.Trim().Length == 0) { continue; }
            if (char.IsWhiteSpace(line[0]) && entries.Count > 0)
            {
                entries[entries.Count - 1].Details.Add(line.Trim());
                continue;
            }
            var entry = CardEntry(line) ?? LogEntries.Parse(new[] { line })[0];
            if (line.StartsWith("=====", StringComparison.Ordinal))
            {
                entry = new LogEntry { Kind = LogKind.Marker, Message = line.Trim('=', ' ') };
            }
            entry.Line = firstLine + i;
            entries.Add(entry);
        }
        return entries;
    }

    /// <summary>A result card of a saved run log, "[WARNING] title", by its word; null for another line.</summary>
    private static LogEntry CardEntry(string line)
    {
        if (!line.StartsWith("[", StringComparison.Ordinal)) { return null; }
        var close = line.IndexOf("] ", StringComparison.Ordinal);
        if (close < 2) { return null; }
        LogKind? kind = line.Substring(1, close - 1) switch
        {
            "PROBLEM" or "ERROR" => LogKind.Error,
            "WARNING" or "CHECK" => LogKind.Warning,
            "OK" => LogKind.Ok,
            "INFO" => LogKind.Info,
            "CHANGES" or "CHANGE" => LogKind.Change,
            _ => null,
        };
        var message = line.Substring(close + 2);
        // "[CHANGES] Nothing on this device was changed." is no change.
        if (kind == LogKind.Change && message.StartsWith("Nothing", StringComparison.Ordinal)) { kind = LogKind.Info; }
        return kind == null ? null : new LogEntry { Kind = kind.Value, Message = message };
    }

    // --- Configuration Manager's layout -----------------------------------------------------

    /// <summary>
    /// One entry from its start marker to the end of its attributes. The text between the markers
    /// can run over several lines; lines outside any entry (a header) become entries of their own.
    /// </summary>
    private static List<LogEntry> ParseCmTrace(IReadOnlyList<string> lines, int firstLine)
    {
        var entries = new List<LogEntry>();
        var i = 0;
        while (i < lines.Count)
        {
            var line = lines[i] ?? "";
            var start = line.IndexOf(CmStart, StringComparison.Ordinal);
            if (start < 0)
            {
                if (line.Trim().Length > 0) { entries.Add(new LogEntry { Kind = LogKind.Info, Message = line.Trim(), Line = firstLine + i }); }
                i++;
                continue;
            }
            var startLine = i;
            var text = new StringBuilder(line.Substring(start + CmStart.Length));
            var end = text.ToString().IndexOf(CmEnd, StringComparison.Ordinal);
            while (end < 0 && i + 1 < lines.Count && lines[i + 1].IndexOf(CmStart, StringComparison.Ordinal) < 0)
            {
                i++;
                // Only the new line can hold the end marker (it is never split over two lines).
                var at = (lines[i] ?? "").IndexOf(CmEnd, StringComparison.Ordinal);
                if (at >= 0) { end = text.Length + 1 + at; }
                text.Append('\n').Append(lines[i]);
            }
            var all = text.ToString();
            var message = end < 0 ? all : all.Substring(0, end);
            var attributes = end < 0 ? "" : all.Substring(end + CmEnd.Length);
            entries.Add(CmEntry(message, attributes, firstLine + startLine));
            i++;
        }
        return entries;
    }

    private static LogEntry CmEntry(string message, string attributes, int line)
    {
        var entry = new LogEntry { Line = line };
        var parts = message.Replace("\r", "").Split('\n');
        var first = 0;
        while (first < parts.Length - 1 && parts[first].Trim().Length == 0) { first++; }
        entry.Message = parts[first].TrimEnd();
        for (var p = first + 1; p < parts.Length; p++)
        {
            if (parts[p].Trim().Length > 0) { entry.Details.Add(parts[p].TrimEnd()); }
        }
        var time = Attribute(attributes, "time");
        // "13:45:12.3450000-060": the time without its fraction and its offset in minutes.
        entry.Time = time.Length >= 8 && IsClock(time, 0) ? time.Substring(0, 8) : "";
        entry.Date = Attribute(attributes, "date");
        CmExact(entry, time);
        // This layout writes the month first; the viewer shows every date it can read year first, like the reports.
        if (DateTime.TryParseExact(entry.Date, CmDates, CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)) { entry.Date = day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture); }
        entry.Component = Attribute(attributes, "component");
        entry.Kind = Attribute(attributes, "type") switch
        {
            "2" => LogKind.Warning,
            "3" => LogKind.Error,
            _ => LogKind.Info,
        };
        return entry;
    }

    /// <summary>The value of <c>name="value"</c> in the attributes of an entry (<c>&lt;time="" date=""&gt;</c>), or ''.</summary>
    private static string Attribute(string attributes, string name)
    {
        var key = name + "=\"";
        for (var at = attributes.IndexOf(key, StringComparison.Ordinal); at >= 0; at = attributes.IndexOf(key, at + 1, StringComparison.Ordinal))
        {
            if (at > 0 && attributes[at - 1] != ' ' && attributes[at - 1] != '<') { continue; }
            var from = at + key.Length;
            var to = attributes.IndexOf('"', from);
            return to < 0 ? "" : attributes.Substring(from, to - from);
        }
        return "";
    }

    // --- Bracketed fields and plain text ----------------------------------------------------

    /// <summary>
    /// Every line that starts an entry becomes one; an indented line, or a line that does not
    /// start the way the log's entries start, belongs to the entry above it (a stack trace).
    /// </summary>
    private static List<LogEntry> ParseLines(IReadOnlyList<string> lines, LogFormat format, int firstLine)
    {
        var entries = new List<LogEntry>();
        for (var i = 0; i < lines.Count; i++)
        {
            var line = (lines[i] ?? "").TrimEnd('\r');
            if (line.Trim().Length == 0) { continue; }
            var continues = entries.Count > 0 && (char.IsWhiteSpace(line[0]) || (format == LogFormat.Bracketed && !line.StartsWith("[", StringComparison.Ordinal)));
            if (continues)
            {
                var last = entries[entries.Count - 1];
                last.Details.Add(line.TrimEnd());
                if (format == LogFormat.Plain && last.Kind == LogKind.Info) { last.Kind = WordKind(line); }
                continue;
            }
            var entry = format == LogFormat.Bracketed && Bracketed(line, out var fields) ? BracketedEntry(fields) : PlainEntry(line);
            entry.Line = firstLine + i;
            entries.Add(entry);
        }
        return entries;
    }

    /// <summary>
    /// The fields of "[a] [b] [c] :: text" (the text last), when the line has at least two
    /// fields in brackets before " :: ".
    /// </summary>
    private static bool Bracketed(string line, out List<string> fields)
    {
        fields = new List<string>();
        var at = 0;
        while (at < line.Length && line[at] == '[')
        {
            var close = line.IndexOf(']', at + 1);
            if (close < 0) { return false; }
            fields.Add(line.Substring(at + 1, close - at - 1).Trim());
            at = close + 1;
            while (at < line.Length && line[at] == ' ') { at++; }
        }
        if (fields.Count < 2 || !line.Substring(at).StartsWith("::", StringComparison.Ordinal)) { return false; }
        fields.Add(line.Substring(at + 2).Trim());
        return true;
    }

    private static LogEntry BracketedEntry(List<string> fields)
    {
        var entry = new LogEntry { Message = fields[fields.Count - 1] };
        SplitStamp(fields[0], entry);
        // The type is the last field that names one; the field before it names the component.
        var typeAt = -1;
        for (var f = fields.Count - 2; f >= 1; f--)
        {
            if (TypeWord(fields[f]) != null) { typeAt = f; break; }
        }
        entry.Kind = typeAt < 0 ? WordKind(entry.Message) : TypeWord(fields[typeAt]).Value;
        var componentAt = typeAt < 0 ? fields.Count - 2 : typeAt - 1;
        if (componentAt >= 1) { entry.Component = fields[componentAt]; }
        return entry;
    }

    private static LogKind? TypeWord(string field) => field.ToUpperInvariant() switch
    {
        "ERROR" or "ERR" or "FATAL" or "CRITICAL" => LogKind.Error,
        "WARNING" or "WARN" => LogKind.Warning,
        "SUCCESS" or "OK" => LogKind.Ok,
        "INFO" or "INFORMATION" or "VERBOSE" or "DEBUG" or "TRACE" => LogKind.Info,
        _ => null,
    };

    /// <summary>A line of plain text: a date and time at its start when it has them, its type from its words.</summary>
    private static LogEntry PlainEntry(string line)
    {
        var entry = new LogEntry();
        var rest = line;
        var stampLength = StampLength(line);
        if (stampLength > 0)
        {
            SplitStamp(line.Substring(0, stampLength), entry);
            rest = line.Substring(stampLength).TrimStart(' ', ',', '\t', '-', ':', ']');
        }
        entry.Message = rest.Length == 0 ? line : rest;
        entry.Kind = WordKind(entry.Message);
        return entry;
    }

    /// <summary>
    /// The length of a date and time at the start of a line ("2026-12-18 10:16:22", with "T"
    /// between them, a fraction, a zone or "Z"; or a time alone), or 0 when it starts with none.
    /// </summary>
    private static int StampLength(string line)
    {
        var at = 0;
        if (line.Length >= 10 && IsDigits(line, 0, 4) && (line[4] == '-' || line[4] == '/') && IsDigits(line, 5, 2) && line[7] == line[4] && IsDigits(line, 8, 2))
        {
            at = 10;
            if (line.Length > at && (line[at] == ' ' || line[at] == 'T')) { at++; } else { return at; }
        }
        if (line.Length < at + 8 || !IsClock(line, at)) { return at > 0 ? at - 1 : 0; }
        at += 8;
        if (line.Length > at && (line[at] == '.' || line[at] == ','))
        {
            at++;
            while (at < line.Length && char.IsDigit(line[at])) { at++; }
        }
        if (line.Length > at && line[at] == 'Z') { at++; }
        else if (line.Length >= at + 6 && (line[at] == '+' || line[at] == '-') && IsDigits(line, at + 1, 2) && line[at + 3] == ':' && IsDigits(line, at + 4, 2)) { at += 6; }
        return at;
    }

    /// <summary>Puts a date and time stamp into the entry: the time as HH:mm:ss, the date as written.</summary>
    private static void SplitStamp(string stamp, LogEntry entry)
    {
        stamp = (stamp ?? "").Trim();
        for (var i = 0; i + 8 <= stamp.Length; i++)
        {
            if (IsClock(stamp, i) && (i == 0 || stamp[i - 1] == ' ' || stamp[i - 1] == 'T'))
            {
                entry.Time = stamp.Substring(i, 8);
                entry.Date = stamp.Substring(0, i).TrimEnd(' ', 'T');
                Exact(stamp, entry);
                return;
            }
        }
        entry.Date = stamp;
    }

    private static readonly string[] CmDates = { "M-d-yyyy", "MM-dd-yyyy" };
    private static readonly char[] FractionMarks = { '.', ',' };

    // A CMTrace time keeps its fraction and its bias (UTC = local time + bias in minutes) for the exact moment.
    private static void CmExact(LogEntry entry, string time)
    {
        if (entry.Time.Length != 8 || !DateTime.TryParseExact(entry.Date, CmDates, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)) { return; }
        if (!TimeSpan.TryParseExact(entry.Time, @"hh\:mm\:ss", CultureInfo.InvariantCulture, out var clock)) { return; }
        var at = 8;
        long ticks = 0;
        if (at < time.Length && time[at] == '.')
        {
            var digits = 0;
            for (at++; at < time.Length && char.IsDigit(time[at]); at++)
            {
                if (digits < 7) { ticks = ticks * 10 + (time[at] - '0'); digits++; }
            }
            for (; digits < 7 && digits > 0; digits++) { ticks *= 10; }
        }
        var wall = DateTime.SpecifyKind(date.Date + clock + TimeSpan.FromTicks(ticks), DateTimeKind.Unspecified);
        entry.Wall = wall;
        if (at < time.Length && (time[at] == '+' || time[at] == '-')
            && int.TryParse(time.Substring(at + 1), NumberStyles.None, CultureInfo.InvariantCulture, out var minutes) && minutes <= 14 * 60)
        {
            var bias = time[at] == '-' ? -minutes : minutes;
            // A moment past the first or last day a date can hold keeps its wall time only.
            if (wall.Ticks + TimeSpan.FromMinutes(bias).Ticks < DateTime.MinValue.Ticks || wall.Ticks + TimeSpan.FromMinutes(bias).Ticks > DateTime.MaxValue.Ticks) { return; }
            entry.Utc = DateTime.SpecifyKind(wall.AddMinutes(bias), DateTimeKind.Utc);
            var offset = TimeSpan.FromMinutes(-bias);
            entry.Zone = offset == TimeSpan.Zero ? "UTC" : (offset < TimeSpan.Zero ? "-" : "+") + offset.Duration().ToString(@"hh\:mm", CultureInfo.InvariantCulture);
        }
    }

    // DateTime reads at most seven fraction digits: more are cut, the zone after them stays.
    private static string SevenDigits(string stamp)
    {
        var dot = stamp.IndexOfAny(FractionMarks, Math.Min(stamp.Length, 19));
        if (dot < 0) { return stamp; }
        var end = dot + 1;
        while (end < stamp.Length && char.IsDigit(stamp[end])) { end++; }
        return end - dot - 1 > 7 ? stamp.Substring(0, dot + 8) + stamp.Substring(end) : stamp;
    }

    private static readonly string[] ZonedFormats = { "yyyy-MM-dd'T'HH:mm:ss.FFFFFFFK", "yyyy-MM-dd HH:mm:ss.FFFFFFFK", "yyyy/MM/dd HH:mm:ss.FFFFFFFK", "yyyy-MM-dd'T'HH:mm:ss,FFFFFFFK", "yyyy-MM-dd HH:mm:ss,FFFFFFFK" };
    private static readonly string[] WallFormats = { "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF", "yyyy-MM-dd HH:mm:ss.FFFFFFF", "yyyy/MM/dd HH:mm:ss.FFFFFFF", "yyyy-MM-dd'T'HH:mm:ss,FFFFFFF", "yyyy-MM-dd HH:mm:ss,FFFFFFF" };

    // The stamp's exact moment: with Z or an offset in UTC (and the zone says which), else the wall clock with its fraction.
    private static void Exact(string stamp, LogEntry entry)
    {
        stamp = SevenDigits(stamp);
        var last = stamp[stamp.Length - 1];
        var zoned = last == 'Z' || stamp.Length > 6 && (stamp[stamp.Length - 6] == '+' || stamp[stamp.Length - 6] == '-') && stamp[stamp.Length - 3] == ':';
        if (zoned && DateTimeOffset.TryParseExact(stamp, ZonedFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var instant))
        {
            entry.Utc = instant.UtcDateTime;
            entry.Wall = DateTime.SpecifyKind(instant.DateTime, DateTimeKind.Unspecified);
            entry.Zone = last == 'Z' || instant.Offset == TimeSpan.Zero ? "UTC" : stamp.Substring(stamp.Length - 6);
            return;
        }
        if (DateTime.TryParseExact(stamp, WallFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var wall))
        {
            entry.Wall = DateTime.SpecifyKind(wall, DateTimeKind.Unspecified);
        }
    }

    /// <summary>
    /// The type of a line of text by its words, as a log reader marks it: error, failed, fatal or
    /// an exception make it an error; warning a warning. A word counts only at its start, so
    /// "terror" is no error; "0 errors" is, as in other log readers. An exception counts anywhere,
    /// so "IOException" does too.
    /// </summary>
    public static LogKind WordKind(string text)
    {
        if (string.IsNullOrEmpty(text)) { return LogKind.Info; }
        if (HasWord(text, "error") || HasWord(text, "fail") || HasWord(text, "fatal") || text.IndexOf("exception", StringComparison.OrdinalIgnoreCase) >= 0) { return LogKind.Error; }
        if (HasWord(text, "warn")) { return LogKind.Warning; }
        return LogKind.Info;
    }

    private static bool HasWord(string text, string word)
    {
        for (var at = text.IndexOf(word, StringComparison.OrdinalIgnoreCase); at >= 0; at = text.IndexOf(word, at + 1, StringComparison.OrdinalIgnoreCase))
        {
            if (at == 0 || !char.IsLetter(text[at - 1])) { return true; }
        }
        return false;
    }

    private static bool IsClock(string text, int at)
        => text.Length >= at + 8 && IsDigits(text, at, 2) && text[at + 2] == ':' && IsDigits(text, at + 3, 2) && text[at + 5] == ':' && IsDigits(text, at + 6, 2);

    private static bool IsDigits(string text, int at, int count)
    {
        if (text.Length < at + count) { return false; }
        for (var i = at; i < at + count; i++)
        {
            if (text[i] < '0' || text[i] > '9') { return false; }
        }
        return true;
    }
}

/// <summary>
/// A log file as the viewer holds it: its lines and their entries. New lines at the end are
/// added without reading the whole file again; the last entry is read again with them, because
/// they can belong to it.
/// </summary>
public sealed class LogDocument
{
    private readonly List<string> _lines = new();

    public LogFormat Format { get; private set; } = LogFormat.Plain;

    /// <summary>What the lines are, in more detail than <see cref="Format"/>: the product or tool that writes them, and a note when one helps.</summary>
    public LogFormatGuess Guess { get; private set; } = new(LogFormatKind.Plain);

    /// <summary>The format in words for the status line: the detailed name where one is known.</summary>
    public string FormatName => _fixedName.Length > 0 ? _fixedName : Format switch
    {
        LogFormat.Structured => Guess.Name,
        LogFormat.CmTrace => Guess.Kind == LogFormatKind.CmTrace && Guess.Variant.Length > 0 ? Guess.Name : LogFile.Name(Format),
        LogFormat.Plain when Guess.Kind != LogFormatKind.Plain => Guess.Name + ", shown as text",
        _ => LogFile.Name(Format),
    };

    /// <summary>The file's name, for formats its name helps to recognise; set before <see cref="Load"/>.</summary>
    public string FileName { get; set; } = "";

    /// <summary>The file's last write time in UTC, for a year a format leaves out; set before <see cref="Load"/>.</summary>
    public DateTime? FileTimeUtc { get; set; }

    private LogLineReader _lineReader;
    private string _fixedName = "";

    // The lines a table or a W3C log starts with that only set the reader's state (the header, the
    // field list). When they are let go from the start, a fresh read is given them first, so the
    // columns stay named.
    private List<string> _prelude = new();
    private bool _preludeGone;
    private const int MaxPreludeLines = 32;

    /// <summary>
    /// Shows entries that do not come from text lines (a saved event log, a package's contents);
    /// <paramref name="formatName"/> says what they are. Lines cannot be added to them.
    /// </summary>
    public void LoadEntries(IEnumerable<LogEntry> entries, string formatName)
    {
        Changed(0);
        _lines.Clear();
        _chars = 0;
        _partialLine = null;
        _provisionalFrom = -1;
        _heldPartial = false;
        EndsPartial = false;
        _lineReader = null;
        _prelude = new List<string>();
        _preludeGone = false;
        FirstLine = 1;
        DroppedLines = 0;
        Format = LogFormat.Plain;
        Guess = new LogFormatGuess(LogFormatKind.Plain);
        Entries.Clear();
        Entries.AddRange(entries ?? Enumerable.Empty<LogEntry>());
        _fixedName = string.IsNullOrEmpty(formatName) ? "entries" : formatName;
    }

    public List<LogEntry> Entries { get; } = new();

    /// <summary>
    /// Goes up with every change to the entries, so work done on a copy of them (a search) can tell
    /// that what it read is no longer what is shown.
    /// </summary>
    public int Revision { get; private set; }

    // The latest changes: the revision each made and the first entry index it changed.
    private readonly List<(int Revision, int From)> _changes = new();

    private void Changed(int from)
    {
        Revision++;
        _changes.Add((Revision, from));
        if (_changes.Count > 64) { _changes.RemoveAt(0); }
    }

    /// <summary>
    /// The first entry index that changed since <paramref name="revision"/>: the entries before it
    /// are the same objects with the same content. 0 when everything may have changed (or the
    /// revision is too old to tell); the entry count when nothing changed.
    /// </summary>
    public int ChangedFrom(int revision)
    {
        if (revision == Revision) { return Entries.Count; }
        if (_changes.Count == 0 || _changes[0].Revision > revision + 1) { return 0; }
        return _changes.Where(c => c.Revision > revision).Min(c => c.From);
    }

    /// <summary>
    /// The entry's original lines as the file holds them, from its own line to the line before the
    /// next entry, at most <paramref name="maxLines"/> lines and <paramref name="maxChars"/>
    /// characters (a cut says so); null for an entry that was not read from this document's lines.
    /// </summary>
    public string Original(LogEntry entry, int maxLines = 50, int maxChars = 16 * 1024)
    {
        if (entry == null || entry.Line < FirstLine || _fixedName.Length > 0) { return null; }
        var start = entry.Line - FirstLine;
        // The last line, still being written, counts as a line of its own here, but only while an
        // entry is shown for it: a record held back is no part of the entry before it.
        var partialShown = _partialLine != null && _provisionalFrom >= 0 && _provisionalFrom < Entries.Count;
        var total = _lines.Count + (partialShown ? 1 : 0);
        string LineAt(int i) => i < _lines.Count ? _lines[i] : _partialLine;
        if (start >= total) { return null; }
        // The entries are in line order: the next one starts where this one ends.
        int low = 0, high = Entries.Count - 1, next = -1;
        while (low <= high)
        {
            var mid = (low + high) / 2;
            if (Entries[mid].Line > entry.Line) { next = mid; high = mid - 1; } else { low = mid + 1; }
        }
        var end = next >= 0 ? Math.Min(total, Entries[next].Line - FirstLine) : total;
        // An entry that names its last line owns exactly the lines up to it.
        if (entry.EndLine >= entry.Line && entry.EndLine > 0) { end = Math.Min(total, entry.EndLine - FirstLine + 1); }
        var text = new StringBuilder();
        var count = 0;
        for (var i = start; i < end; i++)
        {
            var line = LineAt(i);
            if (count == maxLines || text.Length + line.Length > maxChars)
            {
                text.Append("[cut: ").Append(TextFormat.Count(end - i, "more line")).Append(" of this entry]");
                break;
            }
            if (count > 0) { text.Append(Environment.NewLine); }
            text.Append(line);
            count++;
        }
        return text.ToString();
    }

    /// <summary>The number of the file's line that is the document's first line (later than 1 when only the end of a large file was read).</summary>
    public int FirstLine { get; private set; } = 1;

    public int LineCount => _lines.Count;

    /// <summary>The most lines added on the window's thread at once; more are added to a copy in the background.</summary>
    public const int LargeAppend = 20_000;

    /// <summary>The most lines kept: when a followed log grows past it, its oldest lines are let go.</summary>
    public const int MaxLines = 1_000_000;

    /// <summary>The most characters of text kept, for the same reason: a log of very long lines stays within memory too.</summary>
    public const long MaxChars = 64L * 1024 * 1024;

    // The characters the kept lines hold.
    private long _chars;

    // The last line while it is still being written (a structured format), and the index of the
    // entries read from it: they are shown, and read again once the line is complete.
    private string _partialLine;
    private int _provisionalFrom = -1;

    /// <summary>The number of lines let go from the start since the document was loaded, to keep it within <see cref="MaxLines"/>.</summary>
    public int DroppedLines { get; private set; }

    // A structured format reads a record only once it is complete: a last line still being written waits here.
    private bool _heldPartial;

    /// <summary>The last line of the document is still being written: it has no line break yet.</summary>
    public bool EndsPartial { get; private set; }

    /// <summary>Takes over everything another document read (loaded away from the window's thread).</summary>
    public void Adopt(LogDocument other)
    {
        if (other == null) { throw new ArgumentNullException(nameof(other)); }
        Changed(0);
        _lines.Clear();
        _lines.AddRange(other._lines);
        _chars = other._chars;
        _partialLine = other._partialLine;
        EndsPartial = other.EndsPartial;
        _provisionalFrom = other._provisionalFrom;
        Format = other.Format;
        Guess = other.Guess;
        FileName = other.FileName;
        FileTimeUtc = other.FileTimeUtc;
        FirstLine = other.FirstLine;
        DroppedLines = other.DroppedLines;
        RecordCut = other.RecordCut;
        _lineReader = other._lineReader;
        _fixedName = other._fixedName;
        _prelude = other._prelude;
        _preludeGone = other._preludeGone;
        _heldPartial = other._heldPartial;
        Entries.Clear();
        Entries.AddRange(other.Entries);
    }

    /// <summary>A copy to add lines to away from the window's thread; it has its own line reader.</summary>
    public LogDocument Clone()
    {
        var copy = new LogDocument();
        copy.Adopt(this);
        copy._lineReader = _lineReader?.Clone();
        return copy;
    }

    /// <summary>
    /// True when adding these lines reads the whole document again (it outgrows its limits, or a
    /// structured record is completed in a way that needs a fresh read): then the caller adds them
    /// to a <see cref="Clone"/> away from the window's thread.
    /// </summary>
    public bool AppendReloads(IReadOnlyList<string> lines, bool replaceLast)
    {
        if (lines == null || lines.Count == 0) { return false; }
        if (_lines.Count == 0 && !_heldPartial) { return true; }
        if (_lines.Count + lines.Count > MaxLines || _chars + Chars(lines) > MaxChars) { return true; }
        // Many lines at once (a log that grew a lot between two reads) are read away from the window's thread too.
        if (lines.Count > LargeAppend) { return true; }
        return Format == LogFormat.Structured && (replaceLast && !_heldPartial || _lineReader == null || Guess.Kind == LogFormatKind.RegistryExport);
    }

    private static long Chars(IEnumerable<string> lines)
    {
        long sum = 0;
        foreach (var line in lines) { sum += line?.Length ?? 0; }
        return sum;
    }

    // The entries read from the last line while it was still being written go; that line is read again whole.
    private void DropProvisional()
    {
        if (_provisionalFrom >= 0 && _provisionalFrom <= Entries.Count) { Entries.RemoveRange(_provisionalFrom, Entries.Count - _provisionalFrom); }
        _provisionalFrom = -1;
    }

    // The last line still being written is shown as it stands, read by a copy of the line reader, so
    // reading it again whole later starts from the same point. A complete record at the end of a file
    // that has no line break after it is shown this way too.
    private void ShowProvisional()
    {
        _provisionalFrom = Entries.Count;
        if (_partialLine == null || _lineReader == null || _partialLine.Trim().Length == 0) { return; }
        // Half a JSON record is not shown: it would read as text. A complete one is.
        if (Guess.Kind == LogFormatKind.JsonLines && JsonFlat.Pairs(_partialLine) == null) { return; }
        if (Guess.Kind == LogFormatKind.RegistryExport)
        {
            // The last value without a line break after it is read under its key.
            // The whole export is read again: a key that showed no values may now have one.
            var whole = StructuredFormats.Parse(_lines.Concat(new[] { _partialLine }).ToList(), Guess, null, FirstLine, null);
            Entries.Clear();
            Entries.AddRange(whole);
            _provisionalFrom = 0;
            return;
        }
        var probe = _lineReader.Clone();
        var entries = StructuredFormats.Parse(new[] { _partialLine }, Guess, probe, FirstLine + _lines.Count, null);
        if (!probe.Pending) { Entries.AddRange(entries); }
    }

    /// <summary>
    /// Reads the lines anew: the format (<paramref name="format"/>, or the one the lines show), then
    /// the entries. <paramref name="lastIsPartial"/> says the last line is still being written.
    /// </summary>
    public void Load(IEnumerable<string> lines, int firstLine = 1, LogFormat? format = null, bool lastIsPartial = false)
        => Load(lines, firstLine, format, lastIsPartial, null);

    /// <summary>
    /// Reads lines that start later in the file (its end, or a part): <paramref name="head"/> is the
    /// file's own first lines, so a table's header or a W3C field list names the columns of the part.
    /// </summary>
    public void Load(IEnumerable<string> lines, int firstLine, LogFormat? format, bool lastIsPartial, IReadOnlyList<string> head)
        => Load(lines, firstLine, format, lastIsPartial, head, null, null);

    /// <summary>
    /// As above, for a part of a table: <paramref name="startsInQuote"/> says whether its first line
    /// continues a quoted cell of a record that started before it (that record belongs to the part
    /// before), and <paramref name="after"/> holds the lines after the part, so its last record is read
    /// to its end.
    /// </summary>
    public void Load(IEnumerable<string> lines, int firstLine, LogFormat? format, bool lastIsPartial, IReadOnlyList<string> head, bool? startsInQuote, IReadOnlyList<string> after, bool afterCut = false)
    {
        _afterCut = afterCut;
        DroppedLines = 0;
        RecordCut = false;
        _head = firstLine > 1 ? head : null;
        _startsInQuote = firstLine > 1 ? startsInQuote : false;
        _after = after;
        try
        {
            Reload(lines, firstLine, format, lastIsPartial, null);
        }
        finally
        {
            _head = null;
            _startsInQuote = null;
            _after = null;
            _afterCut = false;
        }
    }

    /// <summary>The last record of a part runs on past the lines read after it, and is cut.</summary>
    public bool RecordCut { get; private set; }

    private bool? _startsInQuote;
    private bool _afterCut;
    private IReadOnlyList<string> _after;

    // The file's first lines while a later part is read; null otherwise.
    private IReadOnlyList<string> _head;

    // Reads the lines anew. With <paramref name="carry"/>, the document already read this file: the
    // format it found stays, and a table's header that was let go is given to the reader first.
    private void Reload(IEnumerable<string> lines, int firstLine, LogFormat? format, bool lastIsPartial, LogFormatGuess carry)
    {
        EndsPartial = lastIsPartial;
        Changed(0);
        _lines.Clear();
        _lines.AddRange(lines ?? Enumerable.Empty<string>());
        _chars = Chars(_lines);
        _fixedName = "";
        _heldPartial = false;
        _partialLine = null;
        _provisionalFrom = -1;
        // The format is read from the file's start: from its first lines when only a later part is
        // here, and before any line is let go, so a table's header still decides it.
        var sample = (_head ?? _lines).Take(LogFormats.SampleLines * 4).ToList();
        Format = format ?? LogFile.Detect(_head != null ? sample : _lines);
        Guess = carry ?? (format == LogFormat.Run ? new LogFormatGuess(LogFormatKind.Plain) : LogFormats.FromLines(sample, FileName));
        if (carry != null) { Format = LogFormat.Structured; }
        if (Format == LogFormat.Plain && format == null && StructuredFormats.Readable(Guess)) { Format = LogFormat.Structured; }
        var table = Format == LogFormat.Structured && Guess.Kind is LogFormatKind.Csv or LogFormatKind.W3c;
        if (carry == null)
        {
            _prelude = table ? Prelude(_head ?? _lines) : new List<string>();
            _preludeGone = _head != null && _prelude.Count > 0;
        }
        var drop = 0;
        var csv = Guess.Kind == LogFormatKind.Csv && Format == LogFormat.Structured;
        if (csv && _startsInQuote == true)
        {
            // The part starts inside a quoted cell of a record that started before it, and which the
            // part before reads to its end: the part starts after that cell closes.
            var quotes = 1;
            while (drop < _lines.Count && quotes % 2 == 1) { quotes += Quotes(_lines[drop++]); }
        }
        else if (csv && _head != null && _startsInQuote == null)
        {
            // Where the quotes before the part were not counted: it starts at its first whole record.
            drop = FirstRecord(_lines, _prelude);
        }
        if (csv && _after != null && _after.Count > 0)
        {
            // (A part's lines after it are read only while a quote is open.)
            // The part's last record is read to its end, from the lines after the part.
            var open = 0;
            for (var i = drop; i < _lines.Count; i++) { open += Quotes(_lines[i]); }
            var at = 0;
            while (open % 2 == 1 && at < _after.Count)
            {
                open += Quotes(_after[at]);
                _lines.Add(_after[at++]);
                _chars += _lines[_lines.Count - 1].Length;
            }
            RecordCut = open % 2 == 1;
        }
        else if (csv && _after != null)
        {
            // Nothing after the part could close an open quote: its last record is cut.
            var open = 0;
            for (var i = drop; i < _lines.Count; i++) { open += Quotes(_lines[i]); }
            RecordCut = open % 2 == 1 && _afterCut;
        }
        var recordStart = drop;
        drop = Math.Max(drop, _lines.Count - MaxLines);
        long kept = _chars;
        for (var i = 0; i < drop; i++) { kept -= _lines[i].Length; }
        while (kept > MaxChars && drop < _lines.Count - 1) { kept -= _lines[drop++].Length; }
        if (drop > 0 && _head == null && !_preludeGone && _prelude.Count > 0) { drop = Math.Max(drop, Math.Min(_prelude.Count, _lines.Count - 1)); }
        if (drop > 0 && Guess.Kind == LogFormatKind.Csv && Format == LogFormat.Structured)
        {
            // Whole records go: a quoted cell that runs over a line break is not cut in two.
            var quotes = 0;
            for (var i = recordStart; i < drop; i++) { quotes += Quotes(_lines[i]); }
            while (quotes % 2 == 1 && drop < _lines.Count - 1)
            {
                quotes += Quotes(_lines[drop++]);
            }
        }
        if (drop > 0)
        {
            for (var i = 0; i < drop; i++) { _chars -= _lines[i].Length; }
            _lines.RemoveRange(0, drop);
            firstLine += drop;
            DroppedLines += drop;
            if (_prelude.Count > 0) { _preludeGone = true; }
        }
        FirstLine = Math.Max(1, firstLine);
        Entries.Clear();
        if (Format == LogFormat.Structured)
        {
            if (lastIsPartial && _lines.Count > 0)
            {
                _partialLine = _lines[_lines.Count - 1];
                _chars -= _partialLine.Length;
                _lines.RemoveAt(_lines.Count - 1);
                _heldPartial = true;
            }
            _lineReader = new LogLineReader(Guess, FileName, FileTimeUtc);
            if (_preludeGone) { foreach (var line in _prelude) { _lineReader.Read(line); } }
            Entries.AddRange(StructuredFormats.Parse(_lines, Guess, _lineReader, FirstLine, null));
            ShowProvisional();
            return;
        }
        Entries.AddRange(LogFile.Parse(_lines, Format, FirstLine));
    }

    // The lines a table or W3C log starts with that only set the reader's state: read until the first record.
    private List<string> Prelude(IReadOnlyList<string> lines)
    {
        var reader = new LogLineReader(Guess, FileName, FileTimeUtc);
        var prelude = new List<string>();
        foreach (var line in lines.Take(MaxPreludeLines))
        {
            var text = (line ?? "").TrimEnd('\r');
            if ((text.Trim().Length > 0 || reader.Pending) && reader.Read(text) != null) { return prelude; }
            prelude.Add(line);
        }
        return prelude;
    }

    // The index of the first line of a part that is a whole table record, with as many cells as the header.
    private int FirstRecord(List<string> lines, List<string> prelude)
    {
        var separator = Guess.Variant == "tab" ? '\t' : Guess.Variant == "semicolon" ? ';' : ',';
        var header = prelude.LastOrDefault(l => (l ?? "").Trim().Length > 0);
        var columns = header == null ? -1 : LogLineReader.Cells(header, separator, out _).Count;
        for (var i = 0; i < lines.Count && i < 1000; i++)
        {
            var cells = LogLineReader.Cells(lines[i] ?? "", separator, out var open);
            if (!open && (columns < 0 || cells.Count == columns)) { return i; }
        }
        return 0;
    }

    private static int Quotes(string line)
    {
        var n = 0;
        foreach (var c in line) { if (c == '"') { n++; } }
        return n;
    }

    /// <summary>
    /// Adds lines at the end. With <paramref name="replaceLast"/>, the first of them completes the
    /// document's last line, which was read before its end was written. Returns the index of the
    /// first entry that is new or changed; the entries before it stay as they were.
    /// </summary>
    public int Append(IReadOnlyList<string> lines, bool replaceLast = false, bool lastIsPartial = false)
    {
        if (lines == null || lines.Count == 0) { return Entries.Count; }
        var from = AppendLines(lines, replaceLast, lastIsPartial);
        Changed(from);
        return from;
    }

    private int AppendLines(IReadOnlyList<string> lines, bool replaceLast, bool lastIsPartial)
    {
        EndsPartial = lastIsPartial;
        if (_lines.Count == 0 && !_heldPartial)
        {
            Reload(lines, FirstLine, null, lastIsPartial, null);
            return 0;
        }
        if (_lines.Count + lines.Count > MaxLines || _chars + Chars(lines) > MaxChars)
        {
            // Let the oldest lines go, and read what stays again from its start.
            var all = _lines.ToList();
            if (replaceLast && !_heldPartial && all.Count > 0) { all.RemoveAt(all.Count - 1); }
            all.AddRange(lines);
            var structured = Format == LogFormat.Structured;
            Reload(all, FirstLine, structured ? null : Format, lastIsPartial, structured ? Guess : null);
            return 0;
        }
        var add = lines.ToList();
        var held = _heldPartial;
        _heldPartial = false;
        DropProvisional();
        _partialLine = null;
        if (replaceLast && !held)
        {
            _chars += add[0].Length - _lines[_lines.Count - 1].Length;
            _lines[_lines.Count - 1] = add[0];
            add.RemoveAt(0);
        }
        if (Format == LogFormat.Structured)
        {
            // A registry value belongs to the key above it: an export is read again whole.
            if (replaceLast && !held || _lineReader == null || Guess.Kind == LogFormatKind.RegistryExport)
            {
                _lines.AddRange(add);
                Reload(_lines.ToList(), FirstLine, null, lastIsPartial, Guess);
                return 0;
            }
            if (lastIsPartial && add.Count > 0)
            {
                _partialLine = add[add.Count - 1];
                add.RemoveAt(add.Count - 1);
                _heldPartial = true;
            }
            var before = Entries.Count;
            var start = _lines.Count;
            _lines.AddRange(add);
            _chars += Chars(add);
            // The last entry may be continued: a copy grows, so a search reading the entries is not disturbed.
            if (before > 0) { Entries[before - 1] = Entries[before - 1].Copy(); }
            var last = before == 0 ? null : Entries[before - 1];
            Entries.AddRange(StructuredFormats.Parse(add, Guess, _lineReader, FirstLine + start, last));
            ShowProvisional();
            // A continued last entry changed too.
            return before == 0 ? 0 : before - 1;
        }
        _lines.AddRange(add);
        _chars += Chars(add);
        // A log opened with only a few lines may show its format only now: read it again whole when it does.
        if (_lines.Count <= 60 && LogFile.Detect(_lines) != Format)
        {
            Reload(_lines.ToList(), FirstLine, null, false, null);
            return 0;
        }
        // Read again from the last entry's first line: the new lines may continue it.
        var from = Entries.Count == 0 ? 0 : Math.Max(0, Entries[Entries.Count - 1].Line - FirstLine);
        var keep = Entries.Count == 0 ? 0 : Entries.Count - 1;
        Entries.RemoveRange(keep, Entries.Count - keep);
        Entries.AddRange(LogFile.Parse(_lines.Skip(from).ToList(), Format, FirstLine + from));
        return keep;
    }
}

/// <summary>What one read of a log file brought: new lines, or the file started again.</summary>
public sealed class LogRead
{
    public List<string> Lines { get; } = new();

    /// <summary>The first line completes the last line of the previous read.</summary>
    public bool ReplacesLast { get; set; }

    /// <summary>The file is shorter than what was read, or its start changed (it was emptied or replaced); read it from the start.</summary>
    public bool Restarted { get; set; }

    /// <summary>The last line has no line break yet: the next read completes it.</summary>
    public bool EndsPartial { get; set; }

    /// <summary>Bytes passed over because more was written since the last read than one read takes.</summary>
    public long SkippedBytes { get; set; }

    /// <summary>The file's line number of the first line, counted from the start of the file (1 when the read starts there).</summary>
    public int FirstLine { get; set; } = 1;

    /// <summary>The file's own first lines, when the read starts later in the file: a table's header names the columns.</summary>
    public List<string> Head { get; set; }

    /// <summary>The last line of a part ran past what a part reads on for it, and is cut.</summary>
    public bool LineCut { get; set; }

    /// <summary>
    /// For a read that starts later in the file: whether its first line starts inside a quoted text
    /// (an odd number of quote marks before it in the file); null when that was not counted.
    /// </summary>
    public bool? StartsInQuote { get; set; }

    /// <summary>
    /// For a part whose quote marks do not pair up: the lines after the part, within a limit, so a
    /// table record that starts in the part can be read to its end. Empty otherwise.
    /// </summary>
    public List<string> After { get; } = new();

    /// <summary>The lines after the part ran past the limit while a quoted text was still open.</summary>
    public bool AfterCut { get; set; }
}

/// <summary>
/// Reads a log file for the viewer, while other programs keep writing it: shared read access,
/// so a log in use opens; the end of a large file only; and later the lines added since the last
/// read. The text's encoding comes from its byte order mark; without one, UTF-8, or the system's
/// code page when the start is no valid UTF-8.
/// </summary>
public sealed class LogFileReader
{
    /// <summary>A larger file is read from this many bytes before its end.</summary>
    public const long MaxRead = 32L * 1024 * 1024;

    private long _offset;
    private Decoder _decoder;
    private Encoding _encoding;

    // Following has started: the offset, the tail and the decoder belong to the followed end of the file.
    private bool _following;
    private int _preamble;
    private string _tail = "";
    private byte[] _head = Array.Empty<byte>();

    /// <summary>The longest line kept while it is still being written; a longer one is broken there.</summary>
    public const int MaxLineChars = 1024 * 1024;

    /// <summary>The bytes passed over in total while following, because the file grew faster than one read takes.</summary>
    public long SkippedBytes { get; private set; }

    public LogFileReader(string path, long maxRead = MaxRead)
    {
        Path = path ?? throw new ArgumentNullException(nameof(path));
        _maxRead = Math.Max(1024, maxRead);
    }

    private readonly long _maxRead;

    public string Path { get; }

    /// <summary>The first read started after the start of the file, because the file is large; its first line was left out.</summary>
    public bool StartedLate { get; private set; }

    /// <summary>The file's size at the last read, in bytes.</summary>
    public long Length { get; private set; }

    /// <summary>The file's encoding, once read.</summary>
    public Encoding Encoding => _encoding;

    /// <summary>An encoding the user chose; null reads it from the file. A byte order mark that fits it is skipped.</summary>
    public Encoding ChosenEncoding { get; set; }

    /// <summary>
    /// The lines added since the last read (on the first read: the whole file, or its end). A
    /// last line without its line break yet is returned too, and completed by the next read.
    /// Throws what opening the file throws (not found, access denied).
    /// </summary>
    public LogRead ReadNew()
    {
        lock (_gate) { return ReadLocked(); }
    }

    private readonly object _gate = new();

    private LogRead ReadLocked()
    {
        var read = new LogRead();
        using var stream = new FileStream(Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096, FileOptions.SequentialScan);
        var length = stream.Length;
        if (_following && (length < _offset || !SameStart(stream)))
        {
            // Emptied or replaced (a log that rolled over): read it again from its start.
            read.Restarted = true;
            _following = false;
        }
        Length = length;
        // An empty file has no byte order mark yet: its encoding is decided at its first bytes.
        if (!_following && length == 0) { return read; }
        // A part read before (ReadPage) set the encoding but never where following starts: that is decided here.
        var first = !_following;
        if (first)
        {
            _following = true;
            _decoder = null;
            _tail = "";
            _partial = false;
            StartedLate = false;
            DetectEncoding(stream);
            _offset = _preamble;
            _head = Head(stream, length);
            if (length - _preamble > _maxRead)
            {
                _offset = length - _maxRead;
                // A two-byte encoding starts on a character.
                if (_encoding is UnicodeEncoding && (_offset - _preamble) % 2 != 0) { _offset++; }
                StartedLate = true;
            }
        }
        var skipped = false;
        if (!first && length - _offset > _maxRead)
        {
            // More was written than one read takes: pass over the middle and start at a line again.
            var from = length - _maxRead;
            if (_encoding is UnicodeEncoding && (from - _preamble) % 2 != 0) { from++; }
            read.SkippedBytes = from - _offset;
            SkippedBytes += read.SkippedBytes;
            _offset = from;
            _tail = "";
            _partial = false;
            _decoder.Reset();
            skipped = true;
        }
        if (length <= _offset) { return read; }
        var readStart = _offset;
        var midLine = (first && StartedLate || skipped) && !AtLineStart(stream, readStart);
        stream.Seek(_offset, SeekOrigin.Begin);
        var buffer = new byte[64 * 1024];
        var chars = new char[_encoding.GetMaxCharCount(buffer.Length)];
        var fresh = new StringBuilder();
        int got;
        var end = length;
        while (_offset < end && (got = stream.Read(buffer, 0, (int)Math.Min(buffer.Length, end - _offset))) > 0)
        {
            var count = _decoder.GetChars(buffer, 0, got, chars, 0);
            fresh.Append(chars, 0, count);
            _offset += got;
        }
        var text = fresh.ToString();
        if (midLine)
        {
            // The read started inside a line: leave that line out.
            var newline = text.IndexOf('\n');
            text = newline < 0 ? "" : text.Substring(newline + 1);
        }
        if (first && StartedLate)
        {
            // The line numbers stay the file's own: the lines before the read are counted, and the one left out.
            read.FirstLine = CountLines(stream, _preamble, readStart, out var before) + (midLine ? 2 : 1);
            read.Head = HeadLines(stream, length);
            var fragment = midLine ? fresh.ToString() : "";
            var cut = fragment.IndexOf('\n');
            if (midLine) { before += Quotes(cut < 0 ? fragment : fragment.Substring(0, cut + 1)); }
            read.StartsInQuote = before % 2 == 1;
        }
        var pieces = (_tail + text).Split('\n');
        read.ReplacesLast = _partial;
        for (var i = 0; i < pieces.Length - 1; i++) { read.Lines.Add(pieces[i].TrimEnd('\r')); }
        _tail = pieces[pieces.Length - 1];
        while (_tail.Length > MaxLineChars)
        {
            // A line without an end in sight: show what there is as lines of their own, so what is kept stays bounded.
            read.Lines.Add(_tail.Substring(0, MaxLineChars));
            _tail = _tail.Substring(MaxLineChars);
        }
        _partial = _tail.Length > 0;
        if (_partial) { read.Lines.Add(_tail.TrimEnd('\r')); }
        read.EndsPartial = _partial;
        return read;
    }

    /// <summary>How many parts of <see cref="MaxRead"/> bytes a file of this length has.</summary>
    public static int PageCount(long length, long maxRead = MaxRead)
        => (int)Math.Max(1, Math.Min(int.MaxValue, (length + maxRead - 1) / Math.Max(1024, maxRead)));

    /// <summary>The highest number of lines read past the end of a part to complete its last line.</summary>
    private const int PageOverrun = MaxLineChars * 2;

    /// <summary>
    /// One part of a large file, counted from its start: the lines that start in bytes
    /// [page × MaxRead, (page + 1) × MaxRead), the last one read on to its end, with the file's own
    /// line number of the first. A part is read, not followed. Throws what opening the file throws.
    /// </summary>
    public LogRead ReadPage(int page)
    {
        lock (_gate)
        {
            var read = new LogRead();
            using var stream = new FileStream(Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096, FileOptions.SequentialScan);
            var length = stream.Length;
            Length = length;
            if (length == 0) { return read; }
            DetectEncoding(stream);
            _head = Head(stream, length);
            // A part is read on its own: following, if it comes after, starts afresh.
            _following = false;
            page = Math.Max(0, Math.Min(page, PageCount(length - _preamble, _maxRead) - 1));
            var unit = Unit;
            var start = _preamble + (long)page * _maxRead;
            start -= (start - _preamble) % unit;
            var end = Math.Min(length, start + _maxRead);
            end -= (end - _preamble) % unit;
            stream.Seek(start, SeekOrigin.Begin);
            var bytes = new MemoryStream();
            var buffer = new byte[64 * 1024];
            int got;
            var at = start;
            while (at < end && (got = stream.Read(buffer, 0, (int)Math.Min(buffer.Length, end - at))) > 0)
            {
                bytes.Write(buffer, 0, got);
                at += got;
            }
            // A last line the part does not finish is read on to its end, within a limit; a part that ends
            // on a line break reads nothing more.
            if (end < length && !AtLineStart(stream, end))
            {
                var limit = Math.Min(length, end + (long)PageOverrun * unit);
                var finished = false;
                stream.Seek(end, SeekOrigin.Begin);
                var unitBytes = new byte[unit];
                while (at < limit && stream.Read(unitBytes, 0, unit) == unit)
                {
                    bytes.Write(unitBytes, 0, unit);
                    at += unit;
                    if (IsNewline(unitBytes, 0)) { finished = true; break; }
                }
                read.LineCut = !finished && at < length;
            }
            var text = _encoding.GetString(bytes.GetBuffer(), 0, (int)bytes.Length);
            long before = 0;
            if (page > 0)
            {
                // A part that starts inside a line leaves that line to the part before it.
                var midLine = !AtLineStart(stream, start);
                read.FirstLine = CountLines(stream, _preamble, start, out before) + (midLine ? 2 : 1);
                if (midLine)
                {
                    var newline = text.IndexOf('\n');
                    before += Quotes(newline < 0 ? text : text.Substring(0, newline + 1));
                    text = newline < 0 ? "" : text.Substring(newline + 1);
                }
                read.Head = HeadLines(stream, length);
            }
            read.StartsInQuote = before % 2 == 1;
            if ((before + Quotes(text)) % 2 == 1 && at < length && !read.LineCut)
            {
                // The quote marks do not pair up: a quoted text runs on past the part. The lines after it
                // are read, within a limit, for a reader that keeps records whole.
                ReadAfter(stream, at, length, before + Quotes(text), read);
            }
            var pieces = text.Split('\n');
            for (var i = 0; i < pieces.Length; i++)
            {
                if (i == pieces.Length - 1 && pieces[i].Length == 0) { break; }
                read.Lines.Add(pieces[i].TrimEnd('\r'));
            }
            return read;
        }
    }

    // Reads whole lines from a place in the file until the quote marks pair up, at most PageOverrun units.
    private void ReadAfter(FileStream stream, long from, long length, long quotes, LogRead read)
    {
        var unit = Unit;
        var limit = Math.Min(length, from + (long)PageOverrun * unit);
        stream.Seek(from, SeekOrigin.Begin);
        var line = new MemoryStream();
        var unitBytes = new byte[unit];
        var at = from;
        while (at < limit && stream.Read(unitBytes, 0, unit) == unit)
        {
            at += unit;
            if (IsNewline(unitBytes, 0))
            {
                var text = _encoding.GetString(line.GetBuffer(), 0, (int)line.Length).TrimEnd('\r');
                read.After.Add(text);
                line.SetLength(0);
                quotes += Quotes(text);
                if (quotes % 2 == 0) { return; }
                continue;
            }
            line.Write(unitBytes, 0, unit);
        }
        if (line.Length > 0 && at >= length)
        {
            var text = _encoding.GetString(line.GetBuffer(), 0, (int)line.Length).TrimEnd('\r');
            read.After.Add(text);
            quotes += Quotes(text);
        }
        read.AfterCut = quotes % 2 == 1 && at < length;
    }

    private static long Quotes(string text)
    {
        long n = 0;
        foreach (var c in text) { if (c == '"') { n++; } }
        return n;
    }

    /// <summary>The number of parts of this file, counted as <see cref="ReadPage"/> counts them.</summary>
    public int Pages => PageCount(Math.Max(0, Length - _preamble), _maxRead);

    // The bytes of one character unit in the file's encoding.
    private int Unit => _encoding is UnicodeEncoding ? 2 : 1;

    // A line break at this place in a buffer, as one whole code unit of the file's encoding.
    private bool IsNewline(byte[] bytes, int at)
        => _encoding is UnicodeEncoding
            ? (BigEndian ? bytes[at] == 0 && bytes[at + 1] == 0x0A : bytes[at] == 0x0A && bytes[at + 1] == 0)
            : bytes[at] == 0x0A;

    // True when the byte position starts a line: the file's start, or just after a line break.
    private bool AtLineStart(FileStream stream, long position)
    {
        var unit = Unit;
        if (position - unit < _preamble) { return true; }
        var bytes = new byte[unit];
        stream.Seek(position - unit, SeekOrigin.Begin);
        var ok = stream.Read(bytes, 0, unit) == unit;
        stream.Seek(position, SeekOrigin.Begin);
        return ok && IsNewline(bytes, 0);
    }

    /// <summary>The most bytes read for the file's own first lines.</summary>
    private const int HeadLineBytes = 64 * 1024;

    // The file's first whole lines, for a read that starts later in the file.
    private List<string> HeadLines(FileStream stream, long length)
    {
        var count = (int)Math.Min(HeadLineBytes, Math.Max(0, length - _preamble));
        count -= count % Unit;
        var bytes = new byte[count];
        stream.Seek(_preamble, SeekOrigin.Begin);
        var got = 0;
        int n;
        while (got < count && (n = stream.Read(bytes, got, count - got)) > 0) { got += n; }
        var lines = _encoding.GetString(bytes, 0, got - got % Unit).Split('\n').Select(l => l.TrimEnd('\r')).ToList();
        if (lines.Count > 1) { lines.RemoveAt(lines.Count - 1); }
        return lines;
    }

    /// <summary>The line breaks and the quote marks in bytes [from, to) of the file, in its encoding.</summary>
    private long CountLinesLong(FileStream stream, long from, long to, out long quotes)
    {
        quotes = 0;
        var utf16 = _encoding is UnicodeEncoding;
        var bigEndian = BigEndian;
        stream.Seek(from, SeekOrigin.Begin);
        var buffer = new byte[1024 * 1024];
        long count = 0;
        var at = from;
        int got;
        while (at < to && (got = stream.Read(buffer, 0, (int)Math.Min(buffer.Length, to - at))) > 0)
        {
            if (!utf16)
            {
                for (var i = 0; i < got; i++)
                {
                    if (buffer[i] == 0x0A) { count++; }
                    else if (buffer[i] == 0x22) { quotes++; }
                }
            }
            else
            {
                // A two-byte character: the newline is 0x0A next to 0x00, on a character's start.
                for (var i = 0; i + 1 < got; i += 2)
                {
                    if (bigEndian ? buffer[i] == 0 && buffer[i + 1] == 0x0A : buffer[i] == 0x0A && buffer[i + 1] == 0) { count++; }
                    else if (bigEndian ? buffer[i] == 0 && buffer[i + 1] == 0x22 : buffer[i] == 0x22 && buffer[i + 1] == 0) { quotes++; }
                }
            }
            at += got;
        }
        return count;
    }

    private bool BigEndian => _encoding is UnicodeEncoding && _encoding.GetBytes("\n")[0] == 0;

    private int CountLines(FileStream stream, long from, long to) => CountLines(stream, from, to, out _);

    // Counted from the file's start every time: a count kept from before could belong to a file that
    // changed with the same first bytes, length and write time.
    private int CountLines(FileStream stream, long from, long to, out long quotes)
        => (int)Math.Min(int.MaxValue - 2, CountLinesLong(stream, from, to, out quotes));

    /// <summary>The file's first bytes, to see later that it is still the same file.</summary>
    private static byte[] Head(FileStream stream, long length)
    {
        var head = new byte[(int)Math.Min(256, length)];
        stream.Seek(0, SeekOrigin.Begin);
        var got = 0;
        while (got < head.Length)
        {
            var read = stream.Read(head, got, head.Length - got);
            if (read <= 0) { break; }
            got += read;
        }
        Array.Resize(ref head, got);
        return head;
    }

    // The file still starts with the bytes it started with; a log replaced by a longer one does not.
    private bool SameStart(FileStream stream)
    {
        if (_head.Length == 0) { return true; }
        var now = Head(stream, Math.Min(stream.Length, _head.Length));
        if (now.Length < _head.Length) { return false; }
        for (var i = 0; i < _head.Length; i++)
        {
            if (now[i] != _head[i]) { return false; }
        }
        return true;
    }

    private bool _partial;

    private void DetectEncoding(FileStream stream)
    {
        var head = new byte[64 * 1024];
        stream.Seek(0, SeekOrigin.Begin);
        var got = stream.Read(head, 0, head.Length);
        if (ChosenEncoding != null)
        {
            var mark = ChosenEncoding.GetPreamble();
            var fits = mark.Length > 0 && got >= mark.Length && mark.Select((b, i) => head[i] == b).All(x => x);
            Use(ChosenEncoding, fits ? mark.Length : 0);
            return;
        }
        if (got >= 3 && head[0] == 0xEF && head[1] == 0xBB && head[2] == 0xBF) { Use(new UTF8Encoding(false), 3); }
        else if (got >= 2 && head[0] == 0xFF && head[1] == 0xFE) { Use(new UnicodeEncoding(false, false), 2); }
        else if (got >= 2 && head[0] == 0xFE && head[1] == 0xFF) { Use(new UnicodeEncoding(true, false), 2); }
        else if (LogFormats.LooksLikeUtf16WithoutBom(head, got)) { Use(new UnicodeEncoding(false, false), 0); }
        else if (IsUtf8(head, got)) { Use(new UTF8Encoding(false), 0); }
        else { Use(Encoding.Default, 0); }
    }

    private void Use(Encoding encoding, int preamble)
    {
        _encoding = encoding;
        _preamble = preamble;
        _decoder = encoding.GetDecoder();
    }

    /// <summary>The bytes are valid UTF-8, allowing a character cut off at the end.</summary>
    private static bool IsUtf8(byte[] bytes, int count)
    {
        try
        {
            var strict = new UTF8Encoding(false, true);
            var end = count;
            // Do not judge a character the read cut in two.
            var back = 0;
            while (back < 3 && end - back - 1 >= 0 && (bytes[end - back - 1] & 0xC0) == 0x80) { back++; }
            if (end - back - 1 >= 0 && bytes[end - back - 1] >= 0xC0) { end = end - back - 1; }
            strict.GetCharCount(bytes, 0, end);
            return true;
        }
        catch (DecoderFallbackException)
        {
            return false;
        }
    }
}

/// <summary>A folder where Windows and management tools keep their logs.</summary>
public sealed class LogPlace
{
    public LogPlace(string name, string folder)
    {
        Name = name;
        Folder = folder;
    }

    public string Name { get; }
    public string Folder { get; }
}

/// <summary>A log file the viewer offers to open, with its folder's name.</summary>
public sealed class LogFileItem
{
    public LogFileItem(LogPlace place, FileInfo file)
    {
        Place = place;
        Path = file.FullName;
        Name = file.Name;
        Written = file.LastWriteTime;
        Size = file.Length;
    }

    public LogPlace Place { get; }
    public string Path { get; }
    public string Name { get; }
    public DateTime Written { get; }
    public long Size { get; }

    /// <summary>"AppWorkload.log (Intune Management Extension)": what the list shows.</summary>
    public override string ToString() => Name + "  (" + Place.Name + ")";

    public string ListName => ToString();

    /// <summary>The heading the list puts it under when it also has recent files.</summary>
    public string Section { get; } = "Known logs";
}

/// <summary>The folders the log viewer offers, and their log files, newest first.</summary>
public static class LogPlaces
{
    public const string ImeName = "Intune Management Extension";

    /// <summary>The Intune Management Extension's logs: AppWorkload, AgentExecutor, IntuneManagementExtension and others.</summary>
    public static string ImeFolder => System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), @"Microsoft\IntuneManagementExtension\Logs");

    /// <summary>The folders, in the order the viewer lists them; some do not exist on every device.</summary>
    public static IReadOnlyList<LogPlace> Known()
    {
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        return new[]
        {
            new LogPlace(ImeName, ImeFolder),
            new LogPlace("App installations", System.IO.Path.Combine(windows, @"Logs\Software")),
            new LogPlace("Configuration Manager client", System.IO.Path.Combine(windows, @"CCM\Logs")),
            new LogPlace(ProductInfo.DisplayName + " runs", System.IO.Path.Combine(UserFiles.DataFolder(), RunLogStore.FolderName)),
        };
    }

    /// <summary>The log files of the folders that exist and can be read: <c>.log</c> and the rolled-over <c>.lo_</c>, newest first, at most <paramref name="max"/>.</summary>
    public static List<LogFileItem> Files(IEnumerable<LogPlace> places, int max = 200)
    {
        var items = new List<LogFileItem>();
        foreach (var place in places ?? Enumerable.Empty<LogPlace>())
        {
            try
            {
                var folder = new DirectoryInfo(place.Folder);
                if (!folder.Exists) { continue; }
                foreach (var file in folder.EnumerateFiles("*.lo*"))
                {
                    if (IsLogName(file.Name)) { items.Add(new LogFileItem(place, file)); }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
            {
                // A folder this user may not read is left out.
            }
        }
        return items.OrderByDescending(i => i.Written).Take(max).ToList();
    }

    /// <summary>A log by its extension: <c>.log</c>, or <c>.lo_</c> as Configuration Manager names a log it rolled over.</summary>
    public static bool IsLogName(string name)
        => name != null && (name.EndsWith(".log", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".lo_", StringComparison.OrdinalIgnoreCase));
}

/// <summary>
/// How the app is started as the log viewer alone: Open with in File Explorer or a file's path as its
/// one argument (the file opens), or <see cref="Argument"/> from the log viewer's shortcuts (the list
/// of known logs opens).
/// </summary>
public static class LogViewerStart
{
    /// <summary>The argument of the log viewer's shortcuts in the Start menu and the install folder.</summary>
    public const string Argument = "/logviewer";

    /// <summary>True when the app starts as the log viewer alone: a log file to open, or <see cref="Argument"/>.</summary>
    public static bool Requested(IReadOnlyList<string> args, out string file)
    {
        file = FileToOpen(args);
        if (file != null) { return true; }
        return args != null && args.Count == 1 && args[0] != null
            && (string.Equals(args[0].Trim(), Argument, StringComparison.OrdinalIgnoreCase)
                || string.Equals(args[0].Trim(), "-logviewer", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The log file to open in the log viewer alone, or null for the app's normal start (no argument, or one that is no file).</summary>
    public static string FileToOpen(IReadOnlyList<string> args)
    {
        if (args == null || args.Count != 1 || string.IsNullOrWhiteSpace(args[0])) { return null; }
        var path = args[0].Trim().Trim('"');
        try
        {
            return File.Exists(path) ? System.IO.Path.GetFullPath(path) : null;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException or SecurityException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}

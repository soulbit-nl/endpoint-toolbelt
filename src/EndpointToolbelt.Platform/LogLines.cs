using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace EndpointToolbelt.Platform;

/// <summary>How serious a log line says it is.</summary>
public enum LogLevel
{
    /// <summary>The line says nothing about how serious it is.</summary>
    None,
    Info,
    Ok,
    Warning,
    Error,
}

/// <summary>What a line's time is measured against.</summary>
public enum LogClock
{
    /// <summary>The line carries no time.</summary>
    None,

    /// <summary>The time is UTC.</summary>
    Utc,

    /// <summary>The time carries its own offset from UTC.</summary>
    Offset,

    /// <summary>The time is the writer's local time, without its offset.</summary>
    LocalTime,

    /// <summary>Local time whose date or year comes from the file name or the file time, not from the line.</summary>
    LocalInferred,
}

/// <summary>One line of a log as the log reader understood it.</summary>
public sealed class LogLine
{
    /// <summary>The line as written.</summary>
    public string Text { get; set; } = "";

    /// <summary>The message part of the line, without its time, level and component.</summary>
    public string Message { get; set; } = "";

    /// <summary>The date as the line writes it (normalised to yyyy-MM-dd where it could be read), or ''.</summary>
    public string Date { get; set; } = "";

    /// <summary>The time of day as the line writes it (HH:mm:ss, with a fraction when written), or ''.</summary>
    public string Time { get; set; } = "";

    /// <summary>The date and time the line names, as written (local or UTC per <see cref="Clock"/>); null when it names none.</summary>
    public DateTime? Stamp { get; set; }

    /// <summary>The exact moment, only for a UTC time or a time with its own offset.</summary>
    public DateTimeOffset? Instant { get; set; }

    public LogClock Clock { get; set; }

    public LogLevel Level { get; set; }

    /// <summary>The level token as the line writes it ("Error", "type=3", "[FAIL]", "500"), or ''.</summary>
    public string RawLevel { get; set; } = "";

    /// <summary>The part of the program that wrote the line, or ''.</summary>
    public string Component { get; set; } = "";

    /// <summary>Process and thread where the line names them, or ''.</summary>
    public string Thread { get; set; } = "";

    /// <summary>The named values of a structured line (a table row, a W3C record, a JSON object); null for a flat line.</summary>
    public IReadOnlyDictionary<string, string> Fields { get; set; }

    /// <summary>The line belongs to the entry before it (a continuation without its own time or level).</summary>
    public bool Continues { get; set; }
}

/// <summary>
/// Reads the lines of one log in order. It keeps what a line needs from the lines before it (the
/// columns of a W3C log or a table, the open section of a SetupAPI log), and reads a line of a format
/// it does not know with the generic rules: a common time at the start, and a level word that is not
/// negated ("0 errors" is not an error). Every pattern is anchored and has a time limit.
/// </summary>
public sealed class LogLineReader
{
    private static readonly char[] Space = { ' ' };

    private static readonly TimeSpan Limit = TimeSpan.FromMilliseconds(250);

    /// <summary>The longest part of a line the patterns look at; a longer line is still shown whole.</summary>
    public const int MatchLength = 8 * 1024;

    /// <summary>The longest table record kept while a quoted cell runs on over more lines; longer, it is shown as it stands.</summary>
    public const int MaxCsvRecord = 64 * 1024;

    /// <summary>The most columns of a table read; further cells are kept in the message only.</summary>
    public const int MaxCsvColumns = 256;

    private static Regex Pattern(string pattern, RegexOptions options = RegexOptions.None) => new(pattern, options | RegexOptions.CultureInvariant, Limit);

    private static readonly Regex Servicing = Pattern(@"^(?<date>\d{4}-\d{2}-\d{2}) (?<time>\d{2}:\d{2}:\d{2}), (?<level>Info|Warning|Error|Fatal)\s+(?<component>\S{1,40})\s+(?<message>.*)$");
    private static readonly Regex WindowsUpdate = Pattern(@"^(?<date>\d{4}/\d{2}/\d{2}) (?<time>\d{2}:\d{2}:\d{2}\.\d{7})\s+(?<pid>\d+)\s+(?<tid>\d+)\s+(?<component>\S{1,40})\s+(?<message>.*)$");
    private static readonly Regex SetupApiSection = Pattern(@"^>>>  Section start (?<date>\d{4}/\d{2}/\d{2}) (?<time>\d{2}:\d{2}:\d{2}\.\d{3})");
    private static readonly Regex SetupApiEnd = Pattern(@"^<<<  Section end (?<date>\d{4}/\d{2}/\d{2}) (?<time>\d{2}:\d{2}:\d{2}\.\d{3})");
    private static readonly Regex FsLogix = Pattern(@"^\[(?<time>\d{2}:\d{2}:\d{2}\.\d{3})\]\[tid:(?<thread>[0-9A-Fa-f]+\.[0-9A-Fa-f]+)\]\[(?<level>INFO|WARN|ERROR)(?::(?<code>[0-9A-Fa-f]{8}))?\]\s*(?<message>.*)$");
    private static readonly Regex Teams = Pattern(@"^(?<stamp>\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}\.\d{1,9}(?:Z|[+-]\d{2}:\d{2})) (?<thread>0x[0-9A-Fa-f]{8}) <(?<level>DBG|INFO|WARN|ERR|VERBOSE)> (?<message>.*)$");
    private static readonly Regex WinGet = Pattern(@"^(?<date>\d{4}-\d{2}-\d{2}) (?<time>\d{2}:\d{2}:\d{2}\.\d{3}) \[(?<tag>[A-Z ]{4})\] (?<message>.*)$");
    private static readonly Regex Defender = Pattern(@"^(?<stamp>\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}\.\d{3}Z) (?<message>.*)$");
    private static readonly Regex DefenderHr = Pattern(@"\bhr ?= ?0x(?<hr>[0-9A-Fa-f]{1,8})\b");
    private static readonly Regex Edge = Pattern(@"^\[(?<month>\d{2})(?<day>\d{2})/(?<time>\d{6}\.\d{3}):(?<level>VERBOSE\d*|INFO|WARNING|ERROR|FATAL):(?<component>[^:\]]{1,200}\(\d{1,7}\))\] (?<message>.*)$");
    private static readonly Regex ClickToRun = Pattern(@"^(?<date>\d{1,2}/\d{1,2}/\d{4}) (?<time>\d{2}:\d{2}:\d{2}\.\d{3})\t(?<process>[^\t]{1,200})\t(?<tid>[^\t]*)\t(?<area>[^\t]*)\t(?<category>[^\t]*)\t(?<id>[^\t]*)\t(?<level>[^\t]*)\t(?<message>.*)$");
    private static readonly Regex MsiTime = Pattern(@"^MSI \((?<side>[sc])\) \((?<thread>[0-9A-Fa-f]{2,}[:!][0-9A-Fa-f]{2,})\) \[(?<time>\d{2}:\d{2}:\d{2}):(?<ms>\d{3})\]: (?<message>.*)$");
    private static readonly Regex MsiAction = Pattern(@"^Action (?:start|ended) (?<time>\d{1,2}:\d{2}:\d{2}): ");
    private static readonly Regex MsiReturn = Pattern(@"\bReturn value (?<value>\d)\.");
    private static readonly Regex MsiErrorLine = Pattern(@"^(?:MSI \([sc]\) \([^)]{1,20}\) \[[^\]]{1,20}\]: )?(?:Product: .{0,200} -- )?Error (?<code>\d{4})[.:]");
    private static readonly Regex MsiEngine = Pattern(@"MainEngineThread is returning (?<code>\d{1,5})");

    // Times a log of an unknown format commonly starts with.
    private static readonly Regex GenericIso = Pattern(@"^\[?(?<date>\d{4}-\d{2}-\d{2})[T ](?<time>\d{2}:\d{2}:\d{2}(?:[.,]\d{1,9})?)(?<zone>Z|[+-]\d{2}:?\d{2})?\]?");
    private static readonly Regex GenericSlashYmd = Pattern(@"^\[?(?<date>\d{4}/\d{2}/\d{2}) (?<time>\d{2}:\d{2}:\d{2}(?:[.,:]\d{1,7})?)\]?");
    private static readonly Regex GenericSlashDmy = Pattern(@"^\[?(?<date>\d{1,2}[/.-]\d{1,2}[/.-]\d{4})[ T,]+(?<time>\d{1,2}:\d{2}(?::\d{2})?(?:[.,]\d{1,7})?)\]?");
    private static readonly Regex GenericTimeOnly = Pattern(@"^\[?(?<time>\d{2}:\d{2}:\d{2}(?:[.,]\d{1,7})?)\]?\s");

    // A level word as a token near the start of a line of an unknown format.
    private static readonly Regex GenericLevel = Pattern(@"^(?:\S+\s+){0,4}?[\[<(]?(?<level>FATAL|CRITICAL|CRIT|ERROR|ERR|E|WARNING|WARN|WRN|W|INFO|INF|I|DEBUG|DBG|TRACE|VERBOSE|SUCCESS|OK)[\]>):]?(?:\s|$)", RegexOptions.IgnoreCase);

    // A failure said in words, and the ways a log says that there was none.
    private static readonly Regex FailureWord = Pattern(@"\b(?:error|errors|failed|failure|fatal|exception)\b", RegexOptions.IgnoreCase);
    private static readonly Regex NoFailure = Pattern(
        @"\b(?:0|no|zero|without)\s+(?:errors?|failures?|exceptions?)\b|\b(?:errors?|failures?|failed)\s*[:=]\s*0\b|\b(?:error ?code|exit ?code|hresult|hr|result|status)\s*[:=]?\s*\[?(?:0x0+|0)\]?(?![\dxX])|\bexception(?:s)?\s*[:=]\s*(?:none|0)\b",
        RegexOptions.IgnoreCase);
    private static readonly Regex WarningWord = Pattern(@"\bwarn(?:ing)?s?\b", RegexOptions.IgnoreCase);
    private static readonly Regex NoWarning = Pattern(@"\b(?:0|no|zero)\s+warnings?\b|\bwarnings?\s*[:=]\s*0\b", RegexOptions.IgnoreCase);

    private readonly LogFormatGuess _format;
    private readonly DateTime? _fileTimeUtc;
    private readonly string _fileDate;
    private string[] _columns;
    private char _separator;
    private string _sectionDate = "";
    private string _sectionTime = "";
    // The lines of a table record that runs on, kept apart and joined once when it ends.
    private List<string> _pendingCsv;
    private int _pendingQuotes;
    private int _pendingLength;

    private static int Quotes(string text)
    {
        var n = 0;
        foreach (var c in text) { if (c == '"') { n++; } }
        return n;
    }

    /// <summary>A copy that reads on from the same point, so a line can be read ahead and read again later.</summary>
    public LogLineReader Clone()
    {
        var copy = (LogLineReader)MemberwiseClone();
        copy._pendingCsv = _pendingCsv == null ? null : new List<string>(_pendingCsv);
        return copy;
    }

    /// <summary>True while a record runs on over the next line (a quoted table cell with a line break).</summary>
    public bool Pending => _pendingCsv != null;

    /// <summary>The file line the pending record started on; set by whoever numbers the lines.</summary>
    public int PendingLine { get; set; }

    /// <param name="format">What the file is (from <see cref="LogFormats"/>).</param>
    /// <param name="fileName">The file's name, for a date that only the name carries (an FSLogix log).</param>
    /// <param name="fileTimeUtc">The file's last write time, for a year the lines leave out (the Edge installer log).</param>
    public LogLineReader(LogFormatGuess format, string fileName = "", DateTime? fileTimeUtc = null)
    {
        _format = format ?? new LogFormatGuess(LogFormatKind.Plain);
        _fileTimeUtc = fileTimeUtc;
        _fileDate = DateFromName(Path.GetFileName(fileName ?? ""));
        if (_format.Kind == LogFormatKind.Csv)
        {
            _separator = _format.Variant == "tab" ? '\t' : _format.Variant == "semicolon" ? ';' : ',';
        }
    }

    /// <summary>Reads the next line; null for a line that only carries the reader's state (a W3C directive, a table's header).</summary>
    public LogLine Read(string text)
    {
        text ??= "";
        var probe = text.Length > MatchLength ? text.Substring(0, MatchLength) : text;
        var line = new LogLine { Text = text, Message = text };
        switch (_format.Kind)
        {
            case LogFormatKind.Servicing: return ReadServicing(line, probe);
            case LogFormatKind.WindowsUpdate: return ReadWindowsUpdate(line, probe);
            case LogFormatKind.SetupApi: return ReadSetupApi(line, probe);
            case LogFormatKind.FsLogix: return ReadFsLogix(line, probe);
            case LogFormatKind.Teams: return ReadTeams(line, probe);
            case LogFormatKind.WinGet: return ReadWinGet(line, probe);
            case LogFormatKind.DefenderLog: return ReadDefender(line, probe);
            case LogFormatKind.EdgeInstaller: return ReadEdge(line, probe);
            case LogFormatKind.ClickToRun: return ReadClickToRun(line, probe);
            case LogFormatKind.MsiVerbose: return ReadMsi(line, probe);
            case LogFormatKind.W3c: return ReadW3c(line, probe);
            case LogFormatKind.Csv: return ReadCsv(line, text);
            case LogFormatKind.JsonLines: return ReadJsonLine(line, text);
            default: return ReadGeneric(line, probe);
        }
    }

    private static LogLine ReadServicing(LogLine line, string probe)
    {
        var m = TimedRegex.MatchOrEmpty(Servicing, probe);
        if (!m.Success) { line.Continues = true; return line; }
        SetLocal(line, m.Groups["date"].Value, m.Groups["time"].Value, "yyyy-MM-dd");
        line.RawLevel = m.Groups["level"].Value;
        line.Level = line.RawLevel == "Error" || line.RawLevel == "Fatal" ? LogLevel.Error : line.RawLevel == "Warning" ? LogLevel.Warning : LogLevel.Info;
        line.Component = m.Groups["component"].Value;
        line.Message = Rest(line.Text, m.Groups["message"]);
        return line;
    }

    private static LogLine ReadWindowsUpdate(LogLine line, string probe)
    {
        var m = TimedRegex.MatchOrEmpty(WindowsUpdate, probe);
        if (!m.Success) { line.Continues = true; return line; }
        SetLocal(line, m.Groups["date"].Value, m.Groups["time"].Value, "yyyy/MM/dd");
        line.Thread = m.Groups["pid"].Value + ":" + m.Groups["tid"].Value;
        line.Component = m.Groups["component"].Value;
        line.Message = Rest(line.Text, m.Groups["message"]);
        if (line.Message.IndexOf("*FAILED*", StringComparison.Ordinal) >= 0 || line.Message.StartsWith("ERROR:", StringComparison.Ordinal)) { line.Level = LogLevel.Error; line.RawLevel = "*FAILED*"; }
        else if (line.Message.StartsWith("WARNING:", StringComparison.Ordinal)) { line.Level = LogLevel.Warning; line.RawLevel = "WARNING"; }
        else { line.Level = LogLevel.Info; }
        return line;
    }

    private LogLine ReadSetupApi(LogLine line, string probe)
    {
        var start = TimedRegex.MatchOrEmpty(SetupApiSection, probe);
        var end = start.Success ? start : TimedRegex.MatchOrEmpty(SetupApiEnd, probe);
        if (end.Success)
        {
            _sectionDate = end.Groups["date"].Value;
            _sectionTime = end.Groups["time"].Value;
        }
        if (_sectionDate.Length > 0) { SetLocal(line, _sectionDate, _sectionTime, "yyyy/MM/dd"); }
        if (probe.StartsWith("!!!", StringComparison.Ordinal) || probe.StartsWith("<<<  [Exit status: FAILURE", StringComparison.Ordinal)) { line.Level = LogLevel.Error; line.RawLevel = "!!!"; }
        else if (probe.StartsWith("!", StringComparison.Ordinal)) { line.Level = LogLevel.Warning; line.RawLevel = "!"; }
        else if (probe.StartsWith("<<<  [Exit status: SUCCESS", StringComparison.Ordinal)) { line.Level = LogLevel.Ok; }
        else { line.Level = LogLevel.Info; }
        return line;
    }

    private LogLine ReadFsLogix(LogLine line, string probe)
    {
        var m = TimedRegex.MatchOrEmpty(FsLogix, probe);
        if (!m.Success) { line.Continues = true; return line; }
        line.Time = m.Groups["time"].Value;
        line.Thread = m.Groups["thread"].Value;
        line.RawLevel = m.Groups["level"].Value + (m.Groups["code"].Success ? ":" + m.Groups["code"].Value : "");
        line.Level = m.Groups["level"].Value == "ERROR" ? LogLevel.Error : m.Groups["level"].Value == "WARN" ? LogLevel.Warning : LogLevel.Info;
        line.Message = Rest(line.Text, m.Groups["message"]);
        if (_fileDate.Length > 0)
        {
            SetLocal(line, _fileDate, line.Time, "yyyy-MM-dd");
            line.Clock = LogClock.LocalInferred;
        }
        else
        {
            line.Clock = LogClock.LocalTime;
        }
        return line;
    }

    private static LogLine ReadTeams(LogLine line, string probe)
    {
        var m = TimedRegex.MatchOrEmpty(Teams, probe);
        if (!m.Success) { line.Continues = true; return line; }
        SetExact(line, m.Groups["stamp"].Value);
        line.Thread = m.Groups["thread"].Value;
        line.RawLevel = "<" + m.Groups["level"].Value + ">";
        line.Level = m.Groups["level"].Value == "ERR" ? LogLevel.Error : m.Groups["level"].Value == "WARN" ? LogLevel.Warning : LogLevel.Info;
        line.Message = Rest(line.Text, m.Groups["message"]);
        return line;
    }

    private static LogLine ReadWinGet(LogLine line, string probe)
    {
        var m = TimedRegex.MatchOrEmpty(WinGet, probe);
        if (!m.Success) { line.Continues = true; return line; }
        SetLocal(line, m.Groups["date"].Value, m.Groups["time"].Value, "yyyy-MM-dd");
        var tag = m.Groups["tag"].Value.Trim();
        line.Component = tag;
        line.RawLevel = "[" + m.Groups["tag"].Value + "]";
        line.Level = tag == "FAIL" ? LogLevel.Error : tag == "WARN" ? LogLevel.Warning : LogLevel.Info;
        line.Message = Rest(line.Text, m.Groups["message"]);
        return line;
    }

    private static LogLine ReadDefender(LogLine line, string probe)
    {
        var m = TimedRegex.MatchOrEmpty(Defender, probe);
        if (!m.Success) { line.Continues = true; return line; }
        SetExact(line, m.Groups["stamp"].Value);
        line.Message = Rest(line.Text, m.Groups["message"]);
        var hr = TimedRegex.MatchOrEmpty(DefenderHr, line.Message.Length > MatchLength ? line.Message.Substring(0, MatchLength) : line.Message);
        if (line.Message.StartsWith("ERROR", StringComparison.Ordinal)) { line.Level = LogLevel.Error; line.RawLevel = "ERROR"; }
        else if (hr.Success && !IsZero(hr.Groups["hr"].Value)) { line.Level = LogLevel.Error; line.RawLevel = "hr=0x" + hr.Groups["hr"].Value; }
        else { line.Level = LogLevel.Info; }
        return line;
    }

    private LogLine ReadEdge(LogLine line, string probe)
    {
        var m = TimedRegex.MatchOrEmpty(Edge, probe);
        if (!m.Success) { line.Continues = true; return line; }
        var month = int.Parse(m.Groups["month"].Value, CultureInfo.InvariantCulture);
        var day = int.Parse(m.Groups["day"].Value, CultureInfo.InvariantCulture);
        var raw = m.Groups["time"].Value;
        line.Time = raw.Substring(0, 2) + ":" + raw.Substring(2, 2) + ":" + raw.Substring(4);
        line.RawLevel = m.Groups["level"].Value;
        line.Level = line.RawLevel == "ERROR" || line.RawLevel == "FATAL" ? LogLevel.Error : line.RawLevel == "WARNING" ? LogLevel.Warning : LogLevel.Info;
        line.Component = m.Groups["component"].Value;
        line.Message = Rest(line.Text, m.Groups["message"]);
        line.Clock = LogClock.LocalInferred;
        if (_fileTimeUtc.HasValue && month >= 1 && month <= 12 && day >= 1 && day <= 31)
        {
            // The line has no year: take the file's, one less when the line is from a later month (written before New Year).
            var year = _fileTimeUtc.Value.Year - (month > _fileTimeUtc.Value.Month ? 1 : 0);
            if (day <= DateTime.DaysInMonth(year, month))
            {
                SetLocal(line, string.Format(CultureInfo.InvariantCulture, "{0:0000}-{1:00}-{2:00}", year, month, day), line.Time, "yyyy-MM-dd");
                line.Clock = LogClock.LocalInferred;
            }
        }
        return line;
    }

    private static LogLine ReadClickToRun(LogLine line, string probe)
    {
        var m = TimedRegex.MatchOrEmpty(ClickToRun, probe);
        if (!m.Success) { line.Continues = true; return line; }
        // Click-to-Run writes the date month first, whatever the device's language.
        SetLocal(line, m.Groups["date"].Value, m.Groups["time"].Value, "M/d/yyyy");
        line.Thread = m.Groups["process"].Value + " " + m.Groups["tid"].Value;
        line.Component = (m.Groups["area"].Value + " " + m.Groups["category"].Value).Trim();
        line.RawLevel = m.Groups["level"].Value;
        line.Level = line.RawLevel switch
        {
            "Unexpected" or "Error" or "Critical" => LogLevel.Error,
            "Monitorable" or "High" => LogLevel.Warning,
            _ => LogLevel.Info,
        };
        line.Message = Rest(line.Text, m.Groups["message"]);
        return line;
    }

    private static LogLine ReadMsi(LogLine line, string probe)
    {
        var m = TimedRegex.MatchOrEmpty(MsiTime, probe);
        if (m.Success)
        {
            line.Time = m.Groups["time"].Value + "." + m.Groups["ms"].Value;
            line.Clock = LogClock.LocalTime;
            line.Thread = m.Groups["thread"].Value;
            line.Component = m.Groups["side"].Value == "s" ? "MSI (server)" : "MSI (client)";
        }
        else
        {
            var action = TimedRegex.MatchOrEmpty(MsiAction, probe);
            if (action.Success) { line.Time = action.Groups["time"].Value; line.Clock = LogClock.LocalTime; }
        }
        var ret = TimedRegex.MatchOrEmpty(MsiReturn, probe);
        var error = TimedRegex.MatchOrEmpty(MsiErrorLine, probe);
        var engine = TimedRegex.MatchOrEmpty(MsiEngine, probe);
        if (ret.Success && ret.Groups["value"].Value == "3") { line.Level = LogLevel.Error; line.RawLevel = "Return value 3"; }
        else if (ret.Success && ret.Groups["value"].Value == "2") { line.Level = LogLevel.Warning; line.RawLevel = "Return value 2"; }
        else if (error.Success) { line.Level = LogLevel.Error; line.RawLevel = "Error " + error.Groups["code"].Value; }
        else if (engine.Success)
        {
            var code = engine.Groups["code"].Value;
            line.RawLevel = "returning " + code;
            line.Level = code == "0" || code == "3010" || code == "1641" ? LogLevel.Ok : code == "1602" ? LogLevel.Warning : LogLevel.Error;
        }
        else { line.Level = LogLevel.Info; }
        return line;
    }

    private LogLine ReadW3c(LogLine line, string probe)
    {
        if (probe.StartsWith("#", StringComparison.Ordinal))
        {
            if (probe.StartsWith("#Fields:", StringComparison.Ordinal))
            {
                _columns = probe.Substring(8).Trim().Split(Space, StringSplitOptions.RemoveEmptyEntries);
            }
            return null;
        }
        var cells = line.Text.Split(' ');
        var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (_columns != null)
        {
            for (var i = 0; i < _columns.Length && i < cells.Length; i++) { fields[_columns[i]] = cells[i]; }
        }
        line.Fields = fields;
        if (fields.TryGetValue("date", out var date) && fields.TryGetValue("time", out var time))
        {
            // W3C logs are always written in UTC.
            SetExact(line, date + "T" + time + "Z");
        }
        if (fields.TryGetValue("sc-status", out var status) && int.TryParse(status, NumberStyles.None, CultureInfo.InvariantCulture, out var code))
        {
            fields.TryGetValue("sc-substatus", out var sub);
            line.RawLevel = string.IsNullOrEmpty(sub) || sub == "0" || sub == "-" ? status : status + "." + sub;
            line.Level = code >= 500 ? LogLevel.Error : code >= 400 ? LogLevel.Warning : code >= 200 && code < 300 ? LogLevel.Ok : LogLevel.Info;
        }
        line.Message = fields.TryGetValue("cs-uri-stem", out var uri) ? (fields.TryGetValue("cs-method", out var method) ? method + " " : "") + uri : line.Text;
        return line;
    }

    private LogLine ReadCsv(LogLine line, string text)
    {
        var quotes = Quotes(text);
        if (_pendingCsv != null)
        {
            _pendingCsv.Add(text);
            _pendingLength += text.Length + 1;
            _pendingQuotes += quotes;
            // Still inside a quoted cell: the record is not put together until it closes.
            if (_pendingQuotes % 2 == 1 && _pendingLength < MaxCsvRecord) { return null; }
            text = string.Join("\n", _pendingCsv);
            quotes = _pendingQuotes;
            _pendingCsv = null;
        }
        var cells = Cells(text, _separator, out var open, MaxCsvColumns + 1);
        if (open && text.Length < MaxCsvRecord)
        {
            // A quoted cell runs on over the next line.
            _pendingCsv = new List<string> { text };
            _pendingQuotes = quotes;
            _pendingLength = text.Length;
            return null;
        }
        if (_columns == null)
        {
            _columns = cells.GetRange(0, Math.Min(cells.Count, MaxCsvColumns)).ToArray();
            return null;
        }
        var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < _columns.Length && i < cells.Count; i++) { fields[_columns[i]] = cells[i]; }
        line.Text = text;
        line.Fields = fields;
        line.Message = string.Join(" | ", cells);
        foreach (var name in new[] { "Severity", "Level" })
        {
            if (fields.TryGetValue(name, out var level) && level.Length > 0) { line.RawLevel = level; line.Level = WordLevel(level); break; }
        }
        if (line.Level == LogLevel.None)
        {
            foreach (var name in new[] { "Result", "Verdict", "Outcome", "Status" })
            {
                if (fields.TryGetValue(name, out var result) && result.Length > 0) { line.RawLevel = result; line.Level = ResultLevel(result); break; }
            }
        }
        ReadCsvTime(line, fields);
        return line;
    }

    /// <summary>Column names that hold the time of a record, in the order they are tried.</summary>
    private static readonly string[] CsvTimeColumns =
    {
        "@timestamp", "timestamp", "time", "datetime", "date time", "date/time", "date and time", "timegenerated",
        "timecreated", "eventtime", "createddatetime", "created", "logged", "when", "date",
    };

    /// <summary>
    /// The time of a table record: a column named for UTC first (its value is UTC even without a zone),
    /// then a column with a common time name, then a Date and a Time column together, then any other
    /// column whose name speaks of a time or date and whose value is a complete time stamp.
    /// </summary>
    private static void ReadCsvTime(LogLine line, Dictionary<string, string> fields)
    {
        foreach (var pair in fields)
        {
            if (pair.Key.EndsWith("Utc", StringComparison.OrdinalIgnoreCase) && DateTimeOffset.TryParse(pair.Value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var utc))
            {
                line.Instant = utc;
                line.Stamp = utc.UtcDateTime;
                line.Date = utc.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                line.Time = utc.UtcDateTime.ToString("HH:mm:ss", CultureInfo.InvariantCulture);
                line.Clock = LogClock.Utc;
                return;
            }
        }
        if (fields.TryGetValue("date", out var day) && fields.TryGetValue("time", out var clock) && day.Trim().Length > 0 && clock.Trim().Length > 0
            && clock.IndexOf(':') > 0 && day.IndexOf(':') < 0 && SetCsvStamp(line, day.Trim() + " " + clock.Trim()))
        {
            return;
        }
        foreach (var name in CsvTimeColumns)
        {
            if (fields.TryGetValue(name, out var stamp) && SetCsvStamp(line, stamp.Trim())) { return; }
        }
        foreach (var pair in fields)
        {
            if ((pair.Key.IndexOf("time", StringComparison.OrdinalIgnoreCase) >= 0 || pair.Key.IndexOf("date", StringComparison.OrdinalIgnoreCase) >= 0)
                && SetCsvStamp(line, pair.Value.Trim()))
            {
                return;
            }
        }
    }

    /// <summary>
    /// Takes a cell as the record's time only when it holds a date and a clock time: a cell with a bare
    /// number, a date alone or free text never moves a record on the timeline.
    /// </summary>
    private static bool SetCsvStamp(LogLine line, string stamp)
    {
        if (stamp.Length < 16 || stamp.Length > 64 || stamp.IndexOf(':') < 0) { return false; }
        // Year first (2026-12-18 or 2026/12/18): a date such as 12/18/2026 does not say which part is the month.
        for (var i = 0; i < 4; i++) { if (!char.IsDigit(stamp[i])) { return false; } }
        if (stamp[4] != '-' && stamp[4] != '/') { return false; }
        // 2026/12/18 with a zone keeps its zone: the date is read as 2026-12-18.
        var iso = stamp[4] == '/' && stamp.Length > 10 && stamp[7] == '/' ? stamp.Substring(0, 10).Replace('/', '-') + stamp.Substring(10) : stamp;
        if (iso[4] == '-' && SetExact(line, iso)) { return true; }
        var probe = new LogLine();
        SetLocalAny(probe, stamp);
        if (probe.Stamp == null) { return false; }
        line.Clock = probe.Clock;
        line.Stamp = probe.Stamp;
        line.Date = probe.Date;
        line.Time = probe.Time;
        return true;
    }

    private static LogLine ReadJsonLine(LogLine line, string text)
    {
        var fields = JsonFlat.Pairs(text);
        if (fields == null) { return ReadGeneric(line, text.Length > MatchLength ? text.Substring(0, MatchLength) : text); }
        line.Fields = fields;
        foreach (var name in new[] { "level", "severity", "lvl", "log.level", "@l" })
        {
            if (fields.TryGetValue(name, out var level) && level.Length > 0)
            {
                line.RawLevel = level;
                // A numeric level means different things to different loggers; it is shown, not judged.
                line.Level = int.TryParse(level, NumberStyles.Integer, CultureInfo.InvariantCulture, out _) ? LogLevel.None : WordLevel(level);
                break;
            }
        }
        foreach (var name in new[] { "@timestamp", "timestamp", "ts", "time", "@t", "datetime", "date" })
        {
            if (fields.TryGetValue(name, out var stamp) && stamp.Length > 0)
            {
                if (!SetExact(line, stamp)) { SetLocalAny(line, stamp); }
                break;
            }
        }
        foreach (var name in new[] { "msg", "message", "@m", "@mt", "text" })
        {
            if (fields.TryGetValue(name, out var message) && message.Length > 0) { line.Message = message; break; }
        }
        foreach (var name in new[] { "component", "logger", "source", "category", "module" })
        {
            if (fields.TryGetValue(name, out var component) && component.Length > 0) { line.Component = component; break; }
        }
        return line;
    }

    /// <summary>A line of a log without a known format: a common time at the start, and a level that is not negated.</summary>
    private static LogLine ReadGeneric(LogLine line, string probe)
    {
        var rest = probe;
        var iso = TimedRegex.MatchOrEmpty(GenericIso, probe);
        if (iso.Success)
        {
            var zone = iso.Groups["zone"].Value;
            var stamp = iso.Groups["date"].Value + "T" + iso.Groups["time"].Value.Replace(',', '.') + (zone.Length == 5 ? zone.Substring(0, 3) + ":" + zone.Substring(3) : zone);
            if (zone.Length == 0 || !SetExact(line, stamp)) { SetLocal(line, iso.Groups["date"].Value, iso.Groups["time"].Value.Replace(',', '.'), "yyyy-MM-dd"); }
            rest = probe.Substring(iso.Length);
        }
        else
        {
            var ymd = TimedRegex.MatchOrEmpty(GenericSlashYmd, probe);
            var any = ymd.Success ? ymd : TimedRegex.MatchOrEmpty(GenericSlashDmy, probe);
            if (any.Success)
            {
                SetLocalAny(line, any.Groups["date"].Value + " " + any.Groups["time"].Value);
                if (line.Time.Length == 0) { line.Time = any.Groups["time"].Value; line.Clock = LogClock.LocalTime; }
                rest = probe.Substring(any.Length);
            }
            else
            {
                var time = TimedRegex.MatchOrEmpty(GenericTimeOnly, probe);
                if (time.Success) { line.Time = time.Groups["time"].Value; line.Clock = LogClock.LocalTime; rest = probe.Substring(time.Length); }
            }
        }

        var token = TimedRegex.MatchOrEmpty(GenericLevel, rest.TrimStart(' ', '\t', '-', '|', ':'));
        if (token.Success && (token.Groups["level"].Value.Length > 1 || line.Time.Length > 0))
        {
            line.RawLevel = token.Groups["level"].Value;
            line.Level = WordLevel(line.RawLevel);
        }
        else
        {
            line.Level = SaysLevel(probe);
        }
        if (line.Time.Length == 0 && line.Level == LogLevel.None && probe.Length > 0 && (probe[0] == ' ' || probe[0] == '\t')) { line.Continues = true; }
        return line;
    }

    /// <summary>
    /// The level a line of prose says in words: an error or a failure unless it says there was none
    /// ("0 errors", "ErrorCode: 0", "exit code 0"), a warning likewise; None otherwise.
    /// </summary>
    public static LogLevel SaysLevel(string text)
    {
        if (string.IsNullOrEmpty(text)) { return LogLevel.None; }
        var probe = text.Length > MatchLength ? text.Substring(0, MatchLength) : text;
        if (TimedRegex.IsMatch(FailureWord, probe))
        {
            var cleaned = Remove(NoFailure, probe);
            if (TimedRegex.IsMatch(FailureWord, cleaned)) { return LogLevel.Error; }
        }
        if (TimedRegex.IsMatch(WarningWord, probe))
        {
            var cleaned = Remove(NoWarning, probe);
            if (TimedRegex.IsMatch(WarningWord, cleaned)) { return LogLevel.Warning; }
        }
        return LogLevel.None;
    }

    private static string Remove(Regex pattern, string text)
    {
        try { return pattern.Replace(text, " "); }
        catch (RegexMatchTimeoutException) { return text; }
    }

    /// <summary>The level a level word names.</summary>
    public static LogLevel WordLevel(string word)
    {
        switch ((word ?? "").Trim().Trim('[', ']', '<', '>', '(', ')', ':').ToUpperInvariant())
        {
            case "FATAL": case "CRITICAL": case "CRIT": case "ERROR": case "ERR": case "E": case "FAIL": case "FAILED": case "FAILURE":
                return LogLevel.Error;
            case "WARNING": case "WARN": case "WRN": case "W":
                return LogLevel.Warning;
            case "SUCCESS": case "OK": case "PASSED":
                return LogLevel.Ok;
            case "INFO": case "INF": case "I": case "INFORMATION": case "DEBUG": case "DBG": case "TRACE": case "VERBOSE":
                return LogLevel.Info;
            default:
                return LogLevel.None;
        }
    }

    private static LogLevel ResultLevel(string result)
    {
        var word = result.Trim().ToUpperInvariant();
        if (word == "FAILED" || word == "ERROR" || word == "STILL-FAILING" || word == "FAIL") { return LogLevel.Error; }
        if (word == "WARNING" || word == "RETRY-HELPS") { return LogLevel.Warning; }
        if (word == "OK" || word == "SUCCESS" || word == "DETECTED" || word == "INSTALLED" || word == "PASSED") { return LogLevel.Ok; }
        return LogLevel.None;
    }

    private static bool IsZero(string hex)
    {
        foreach (var c in hex)
        {
            if (c != '0') { return false; }
        }
        return true;
    }

    private static string Rest(string text, Group group) =>
        group.Index + group.Length <= MatchLength && text.Length > MatchLength ? text.Substring(group.Index) : group.Value;

    private static void SetLocal(LogLine line, string date, string time, string dateFormat)
    {
        line.Time = time;
        line.Clock = LogClock.LocalTime;
        if (DateTime.TryParseExact(date, dateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var day))
        {
            line.Date = day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            if (TimeSpan.TryParse(Fraction(time), CultureInfo.InvariantCulture, out var clock) && clock < TimeSpan.FromDays(1))
            {
                line.Stamp = DateTime.SpecifyKind(day + clock, DateTimeKind.Unspecified);
            }
        }
        else
        {
            line.Date = date;
        }
    }

    // TimeSpan reads at most seven fraction digits.
    private static string Fraction(string time)
    {
        var dot = time.IndexOf('.');
        return dot >= 0 && time.Length - dot - 1 > 7 ? time.Substring(0, dot + 8) : time;
    }

    private static readonly string[] AnyFormats =
    {
        "yyyy/MM/dd HH:mm:ss", "yyyy/MM/dd HH:mm:ss.fff", "yyyy/MM/dd HH:mm:ss:fff", "yyyy-MM-dd HH:mm:ss", "yyyy-MM-ddTHH:mm:ss",
        "yyyy-MM-dd HH:mm:ss.fff", "yyyy-MM-ddTHH:mm:ss.fff", "yyyy-MM-ddTHH:mm:ss.fffffff",
    };

    private static void SetLocalAny(LogLine line, string stamp)
    {
        line.Clock = LogClock.LocalTime;
        if (DateTime.TryParseExact(stamp.Replace(',', '.'), AnyFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var value))
        {
            line.Stamp = DateTime.SpecifyKind(value, DateTimeKind.Unspecified);
            line.Date = value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            line.Time = value.ToString(value.Millisecond == 0 ? "HH:mm:ss" : "HH:mm:ss.fff", CultureInfo.InvariantCulture);
        }
        else
        {
            // A date such as 12/18/2026 or 18-12-2026 is shown as written: which part is the month is not known.
            var space = stamp.IndexOf(' ');
            if (space > 0) { line.Date = stamp.Substring(0, space); line.Time = stamp.Substring(space + 1); }
        }
    }

    private static bool SetExact(LogLine line, string stamp)
    {
        var parse = stamp.Length > 0 && stamp[stamp.Length - 1] == 'Z' ? stamp : stamp;
        var dot = parse.IndexOf('.');
        if (dot >= 0)
        {
            // DateTimeOffset reads at most seven fraction digits.
            var end = dot + 1;
            while (end < parse.Length && char.IsDigit(parse[end])) { end++; }
            if (end - dot - 1 > 7) { parse = parse.Substring(0, dot + 8) + parse.Substring(end); }
        }
        if (!DateTimeOffset.TryParse(parse, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var value)) { return false; }
        parse = parse.Trim();
        var utc = parse.EndsWith("Z", StringComparison.OrdinalIgnoreCase);
        // Whether the stamp names a zone is what the parser found in it: Unspecified means none.
        var zoned = !DateTime.TryParse(parse, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var kind) || kind.Kind != DateTimeKind.Unspecified;
        if (!utc && !zoned)
        {
            // A time without a zone is the writer's wall clock: no moment is made up from this PC's zone.
            line.Instant = null;
            line.Clock = LogClock.LocalTime;
            line.Stamp = DateTime.SpecifyKind(value.DateTime, DateTimeKind.Unspecified);
            line.Date = value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            line.Time = value.ToString(value.Millisecond == 0 ? "HH:mm:ss" : "HH:mm:ss.fff", CultureInfo.InvariantCulture);
            return true;
        }
        line.Instant = value;
        line.Clock = utc ? LogClock.Utc : LogClock.Offset;
        line.Stamp = DateTime.SpecifyKind(value.DateTime, DateTimeKind.Unspecified);
        line.Date = value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        line.Time = value.ToString(value.Millisecond == 0 ? "HH:mm:ss" : "HH:mm:ss.fff", CultureInfo.InvariantCulture);
        return true;
    }

    private static readonly Regex NameDate = new(@"(?<!\d)(?<y>20\d{2})-?(?<m>\d{2})-?(?<d>\d{2})(?!\d)", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    private static string DateFromName(string name)
    {
        var m = TimedRegex.MatchOrEmpty(NameDate, name);
        if (!m.Success) { return ""; }
        var text = m.Groups["y"].Value + "-" + m.Groups["m"].Value + "-" + m.Groups["d"].Value;
        return DateTime.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _) ? text : "";
    }

    /// <summary>The cells of one table line (RFC 4180 quoting); <paramref name="open"/> when a quoted cell runs on.</summary>
    public static List<string> Cells(string line, char separator, out bool open, int maxCells = int.MaxValue)
    {
        var cells = new List<string>();
        var cell = new StringBuilder();
        var quoted = false;
        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (cells.Count >= maxCells - 1)
            {
                // Past the last cell kept: the rest stays as it is in that cell, and only the quotes are followed.
                if (c == '"') { quoted = !quoted; }
                cell.Append(c);
            }
            else if (quoted)
            {
                if (c == '"')
                {
                    if (i + 1 < line.Length && line[i + 1] == '"') { cell.Append('"'); i++; }
                    else { quoted = false; }
                }
                else { cell.Append(c); }
            }
            else if (c == '"') { quoted = true; }
            else if (c == separator) { cells.Add(cell.ToString()); cell.Clear(); }
            else if (c != '\r') { cell.Append(c); }
        }
        cells.Add(cell.ToString());
        open = quoted;
        return cells;
    }
}

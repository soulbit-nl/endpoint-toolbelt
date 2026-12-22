using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace EndpointToolbelt.Platform;

/// <summary>The kinds of log and diagnostic file the log reader recognises.</summary>
public enum LogFormatKind
{
    /// <summary>Text without a recognised line format.</summary>
    Plain,

    /// <summary>CMTrace records (Configuration Manager, the Intune Management Extension, PSADT).</summary>
    CmTrace,

    /// <summary>The older Configuration Manager format ($$&lt; separators).</summary>
    CmTraceLegacy,

    /// <summary>A Windows event log file (.evtx).</summary>
    EventLog,

    /// <summary>A zip archive, such as a support package or an MDM diagnostics package.</summary>
    Zip,

    /// <summary>A cabinet archive (.cab), recognised but not opened.</summary>
    Cabinet,

    /// <summary>A binary or encrypted file that is not a text log (trace, OneDrive log, encrypted bundle).</summary>
    Binary,

    /// <summary>A registry export (.reg).</summary>
    RegistryExport,

    /// <summary>A Windows Installer verbose log (msiexec /l*v).</summary>
    MsiVerbose,

    /// <summary>A W3C extended log (IIS).</summary>
    W3c,

    /// <summary>One JSON object per line.</summary>
    JsonLines,

    /// <summary>One JSON document.</summary>
    Json,

    /// <summary>An XML document, such as an MDM diagnostics report or a Windows Setup diagnostics file.</summary>
    Xml,

    /// <summary>An HTML document, read as text and never shown as a page.</summary>
    Html,

    /// <summary>Comma, semicolon or tab separated values.</summary>
    Csv,

    /// <summary>The SetupAPI device and application installation logs.</summary>
    SetupApi,

    /// <summary>WindowsUpdate.log as Get-WindowsUpdateLog writes it.</summary>
    WindowsUpdate,

    /// <summary>The servicing and setup logs that share one line format (CBS, DISM, Windows Setup).</summary>
    Servicing,

    /// <summary>The FSLogix profile and Office container logs.</summary>
    FsLogix,

    /// <summary>The logs of the new Microsoft Teams.</summary>
    Teams,

    /// <summary>The Windows Package Manager (WinGet) logs.</summary>
    WinGet,

    /// <summary>The Microsoft Defender support log (MPLog).</summary>
    DefenderLog,

    /// <summary>The log of the Microsoft Defender command-line tool (MpCmdRun.log).</summary>
    DefenderCommandLog,

    /// <summary>The installer and updater logs of Microsoft Edge and WebView2.</summary>
    EdgeInstaller,

    /// <summary>The Microsoft 365 Apps (Click-to-Run) logs.</summary>
    ClickToRun,
}

/// <summary>What the log reader made of a file: its kind, a variant within that kind and a note for the reader.</summary>
public sealed class LogFormatGuess
{
    public LogFormatGuess(LogFormatKind kind, string variant = "", string note = "")
    {
        Kind = kind;
        Variant = variant ?? "";
        Note = note ?? "";
    }

    public LogFormatKind Kind { get; }

    /// <summary>The variant within the kind ("Intune Management Extension", "CBS", "trace"), or ''.</summary>
    public string Variant { get; }

    /// <summary>A sentence for the reader about the file, such as why it is not shown as text, or ''.</summary>
    public string Note { get; }

    /// <summary>The file is shown as lines of text.</summary>
    public bool IsText => Kind != LogFormatKind.EventLog && Kind != LogFormatKind.Zip && Kind != LogFormatKind.Cabinet && Kind != LogFormatKind.Binary;

    /// <summary>
    /// A short name for the status bar and the package list ("Log (Intune Management Extension)"). A
    /// Configuration Manager style log is named after what writes it, not after its format, so the name
    /// is never taken for the program that opens it.
    /// </summary>
    public string Name => Kind == LogFormatKind.CmTrace && Variant.Length == 0 ? LogFormats.CmTraceName
        : Variant.Length == 0 ? LogFormats.Name(Kind) : LogFormats.Name(Kind) + " (" + Variant + ")";
}

/// <summary>
/// Recognises a log or diagnostic file: first from its first bytes (archives, event logs and other
/// binary files are never read as text), then from its first lines. A file name only decides between
/// formats that share one line format, and names a vendor's log whose line format is not published.
/// Every pattern is anchored, runs on a short sample and has a time limit.
/// </summary>
public static class LogFormats
{
    /// <summary>How many bytes of the start of a file the recognition reads.</summary>
    public const int HeadBytes = 64 * 1024;

    /// <summary>How many non-empty lines the recognition looks at.</summary>
    public const int SampleLines = 50;

    /// <summary>The longest part of one line the recognition looks at.</summary>
    public const int SampleLineLength = 4 * 1024;

    private static readonly TimeSpan Limit = TimeSpan.FromMilliseconds(100);

    private static readonly Regex MsiLine = Pattern(@"^MSI \([sc]\) \([0-9A-Fa-f]{2,}[:!][0-9A-Fa-f]{2,}\) \[\d{2}:\d{2}:\d{2}");
    private static readonly Regex WindowsUpdateLine = Pattern(@"^\d{4}/\d{2}/\d{2} \d{2}:\d{2}:\d{2}\.\d{7}\s+\d+\s+\d+\s+\S");
    private static readonly Regex ServicingLine = Pattern(@"^\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2}, (?:Info|Warning|Error|Fatal)\s+(?<component>[A-Za-z0-9_.-]{1,40})\s");
    private static readonly Regex FsLogixLine = Pattern(@"^\[\d{2}:\d{2}:\d{2}\.\d{3}\]\[tid:[0-9A-Fa-f]+\.[0-9A-Fa-f]+\]\[(?:INFO|WARN|ERROR)");
    private static readonly Regex TeamsLine = Pattern(@"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}\.\d{1,9}(?:Z|[+-]\d{2}:\d{2}) 0x[0-9A-Fa-f]{8} <(?:DBG|INFO|WARN|ERR|VERBOSE)> ");
    private static readonly Regex WinGetLine = Pattern(@"^\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2}\.\d{3} \[[A-Z ]{4}\] ");
    private static readonly Regex DefenderLine = Pattern(@"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}\.\d{3}Z ");
    private static readonly Regex EdgeLine = Pattern(@"^\[\d{4}/\d{6}\.\d{3}:(?:VERBOSE\d*|INFO|WARNING|ERROR|FATAL):[^:\]]{1,200}\(\d{1,7}\)\] ");
    private static readonly Regex ClickToRunLine = Pattern(@"^\d{1,2}/\d{1,2}/\d{4} \d{2}:\d{2}:\d{2}\.\d{3}\t[^\t]{1,200}\(0x[0-9A-Fa-f]+\)\t0x[0-9A-Fa-f]+\t");
    private static readonly Regex SetupApiLine = Pattern(@"^(?:\[Device Install Log\]|\[Boot Session:|>>>  \[|<<<  \[|!!!  [a-z]{3}: )");

    private static Regex Pattern(string pattern) => new(pattern, RegexOptions.CultureInvariant, Limit);

    /// <summary>The name of a Configuration Manager style log when nothing tells what wrote it.</summary>
    public const string CmTraceName = "Log (Configuration Manager format)";

    /// <summary>The name of a kind for the reader.</summary>
    public static string Name(LogFormatKind kind) => kind switch
    {
        LogFormatKind.CmTrace => "Log",
        LogFormatKind.CmTraceLegacy => "Configuration Manager (older format)",
        LogFormatKind.EventLog => "Event log",
        LogFormatKind.Zip => "Zip archive",
        LogFormatKind.Cabinet => "Cabinet archive",
        LogFormatKind.Binary => "Binary file",
        LogFormatKind.RegistryExport => "Registry export",
        LogFormatKind.MsiVerbose => "Windows Installer log",
        LogFormatKind.W3c => "W3C log",
        LogFormatKind.JsonLines => "JSON lines",
        LogFormatKind.Json => "JSON",
        LogFormatKind.Xml => "XML",
        LogFormatKind.Html => "HTML (read as text)",
        LogFormatKind.Csv => "Table",
        LogFormatKind.SetupApi => "SetupAPI",
        LogFormatKind.WindowsUpdate => "Windows Update",
        LogFormatKind.Servicing => "Servicing",
        LogFormatKind.FsLogix => "FSLogix",
        LogFormatKind.Teams => "Microsoft Teams",
        LogFormatKind.WinGet => "WinGet",
        LogFormatKind.DefenderLog => "Microsoft Defender",
        LogFormatKind.DefenderCommandLog => "Microsoft Defender command line",
        LogFormatKind.EdgeInstaller => "Microsoft Edge installer",
        LogFormatKind.ClickToRun => "Microsoft 365 Apps",
        _ => "Text",
    };

    /// <summary>
    /// The kind of a file from its first bytes and its name when that settles it without reading it
    /// as text (an archive, an event log, a binary or encrypted file); null for a text file.
    /// </summary>
    public static LogFormatGuess FromBytes(byte[] head, int length, string fileName)
    {
        if (head == null) { throw new ArgumentNullException(nameof(head)); }
        length = Math.Max(0, Math.Min(length, head.Length));
        var extension = Path.GetExtension(fileName ?? "").ToLowerInvariant();

        if (StartsWith(head, length, 0x45, 0x6C, 0x66, 0x46, 0x69, 0x6C, 0x65, 0x00)) { return new LogFormatGuess(LogFormatKind.EventLog); }
        if (StartsWith(head, length, 0x4D, 0x53, 0x43, 0x46))
        {
            return new LogFormatGuess(LogFormatKind.Cabinet, "", "Cabinet archives are not opened here. Extract it to a folder first (for example in File Explorer), then open that folder.");
        }
        if (StartsWith(head, length, 0x50, 0x4B, 0x03, 0x04) || StartsWith(head, length, 0x50, 0x4B, 0x05, 0x06)) { return new LogFormatGuess(LogFormatKind.Zip); }
        if (StartsWith(head, length, 0x45, 0x42, 0x46, 0x47, 0x4F, 0x4E, 0x45, 0x44))
        {
            return new LogFormatGuess(LogFormatKind.Binary, "OneDrive log", "OneDrive writes this log in its own binary format, which is not published; it cannot be read as text.");
        }
        if (extension == ".etl")
        {
            return new LogFormatGuess(LogFormatKind.Binary, "trace", "An event trace (.etl) is binary; open it in Windows Performance Analyzer, or convert it with tracerpt.");
        }
        if (extension == ".odl" || extension == ".odlgz" || extension == ".odlsent" || extension == ".aodl")
        {
            return new LogFormatGuess(LogFormatKind.Binary, "OneDrive log", "OneDrive writes this log in its own binary format, which is not published; it cannot be read as text.");
        }
        if (extension == ".enc2" || extension == ".binlog")
        {
            return new LogFormatGuess(LogFormatKind.Binary, "encrypted", "The vendor encrypts this file for its own support; it cannot be read here.");
        }

        if (Bom(head, length) != null) { return null; }
        if (LooksLikeUtf16WithoutBom(head, length)) { return null; }
        if (LooksBinary(head, length))
        {
            return new LogFormatGuess(LogFormatKind.Binary, "", "This file is not text, so it is not shown.");
        }
        return null;
    }

    /// <summary>The kind of a file from its first bytes: first what the bytes settle, then its first lines as text.</summary>
    public static LogFormatGuess Guess(byte[] head, int length, string fileName)
    {
        var bytes = FromBytes(head, length, fileName);
        if (bytes != null) { return bytes; }
        var lines = new List<string>(SampleLines);
        foreach (var line in Decode(head, length).Split('\n'))
        {
            var text = line.TrimEnd('\r');
            if (text.Length > SampleLineLength) { text = text.Substring(0, SampleLineLength); }
            lines.Add(text);
            if (lines.Count >= SampleLines * 4) { break; }
        }
        return FromLines(lines, fileName);
    }

    /// <summary>
    /// Bytes as text: by their byte order mark, as UTF-16 when they look like it without one, else as
    /// UTF-8 (which shows a legacy code page's few non-ASCII characters as replacement marks).
    /// </summary>
    public static string Decode(byte[] bytes, int length)
    {
        if (bytes == null) { return string.Empty; }
        length = Math.Max(0, Math.Min(length, bytes.Length));
        var bom = Bom(bytes, length);
        if (bom != null)
        {
            var skip = bom.GetPreamble().Length;
            return bom.GetString(bytes, skip, length - skip);
        }
        if (LooksLikeUtf16WithoutBom(bytes, length)) { return Encoding.Unicode.GetString(bytes, 0, length & ~1); }
        return new UTF8Encoding(false).GetString(bytes, 0, length);
    }

    /// <summary>The encoding a byte order mark at the start names, or null when there is none.</summary>
    public static Encoding Bom(byte[] head, int length)
    {
        if (head == null) { return null; }
        length = Math.Min(length, head.Length);
        if (StartsWith(head, length, 0xEF, 0xBB, 0xBF)) { return new UTF8Encoding(false); }
        if (StartsWith(head, length, 0xFF, 0xFE)) { return Encoding.Unicode; }
        if (StartsWith(head, length, 0xFE, 0xFF)) { return Encoding.BigEndianUnicode; }
        return null;
    }

    /// <summary>
    /// Text written as UTF-16 little-endian without a byte order mark: most odd bytes are zero and
    /// almost no even bytes are, as in ASCII text stored two bytes a character.
    /// </summary>
    public static bool LooksLikeUtf16WithoutBom(byte[] head, int length)
    {
        if (head == null) { return false; }
        length = Math.Min(Math.Min(length, head.Length), 4096) & ~1;
        if (length < 8) { return false; }
        int oddZero = 0, evenZero = 0;
        for (var i = 0; i < length; i += 2)
        {
            if (head[i] == 0) { evenZero++; }
            if (head[i + 1] == 0) { oddZero++; }
        }
        var pairs = length / 2;
        return oddZero * 10 >= pairs * 3 && evenZero * 50 < pairs;
    }

    private static bool LooksBinary(byte[] head, int length)
    {
        length = Math.Min(Math.Min(length, head.Length), 4096);
        if (length == 0) { return false; }
        var control = 0;
        for (var i = 0; i < length; i++)
        {
            var b = head[i];
            if (b == 0) { return true; }
            if (b < 0x09 || (b > 0x0D && b < 0x20)) { control++; }
        }
        return control * 5 > length;
    }

    private static bool StartsWith(byte[] head, int length, params byte[] magic)
    {
        if (length < magic.Length) { return false; }
        for (var i = 0; i < magic.Length; i++)
        {
            if (head[i] != magic[i]) { return false; }
        }
        return true;
    }

    /// <summary>
    /// The kind of a text file from its first lines and its name. Lines are trimmed to
    /// <see cref="SampleLineLength"/> and at most <see cref="SampleLines"/> non-empty ones are looked at.
    /// Plain when no format fits.
    /// </summary>
    public static LogFormatGuess FromLines(IReadOnlyList<string> lines, string fileName)
    {
        var sample = Sample(lines);
        var name = Path.GetFileName(fileName ?? "");
        var lower = name.ToLowerInvariant();
        var extension = Path.GetExtension(lower);
        if (sample.Count == 0) { return new LogFormatGuess(LogFormatKind.Plain, VendorTag(lower)); }

        var first = sample[0];
        if (first == "Windows Registry Editor Version 5.00" || first == "REGEDIT4" || RegFile.IsDump(sample)) { return new LogFormatGuess(LogFormatKind.RegistryExport); }

        for (var i = 0; i < Math.Min(20, sample.Count); i++)
        {
            if (sample[i].StartsWith("=== Verbose logging started:", StringComparison.Ordinal) || sample[i].StartsWith("=== Logging started:", StringComparison.Ordinal))
            {
                return new LogFormatGuess(LogFormatKind.MsiVerbose);
            }
        }
        if (Count(sample, MsiLine) >= 2) { return new LogFormatGuess(LogFormatKind.MsiVerbose); }

        foreach (var line in sample)
        {
            if (line.IndexOf("<![LOG[", StringComparison.Ordinal) >= 0) { return new LogFormatGuess(LogFormatKind.CmTrace, CmTraceVariant(lower, sample)); }
        }
        var legacy = 0;
        foreach (var line in sample)
        {
            if (line.IndexOf("$$<", StringComparison.Ordinal) >= 0 && line.IndexOf("><thread=", StringComparison.Ordinal) >= 0) { legacy++; }
        }
        if (legacy * 2 >= sample.Count) { return new LogFormatGuess(LogFormatKind.CmTraceLegacy); }

        var head = Math.Min(20, sample.Count);
        bool fields = false, version = false;
        for (var i = 0; i < head; i++)
        {
            if (sample[i].StartsWith("#Fields: ", StringComparison.Ordinal)) { fields = true; }
            if (sample[i].StartsWith("#Version: ", StringComparison.Ordinal) || sample[i].StartsWith("#Software: ", StringComparison.Ordinal)) { version = true; }
        }
        if (fields && version) { return new LogFormatGuess(LogFormatKind.W3c); }

        if (first.StartsWith("<?xml", StringComparison.OrdinalIgnoreCase) || (first.StartsWith("<", StringComparison.Ordinal) && extension == ".xml"))
        {
            return new LogFormatGuess(LogFormatKind.Xml, XmlVariant(lower, sample));
        }
        if (first.StartsWith("<!DOCTYPE html", StringComparison.OrdinalIgnoreCase) || first.StartsWith("<html", StringComparison.OrdinalIgnoreCase))
        {
            return new LogFormatGuess(LogFormatKind.Html, lower.StartsWith("mdmdiag", StringComparison.Ordinal) ? "MDM diagnostics report" : "", "HTML is shown as text and never opened as a page.");
        }

        if (IsJsonLines(sample, extension)) { return new LogFormatGuess(LogFormatKind.JsonLines); }
        if (extension == ".json" || (first.StartsWith("{", StringComparison.Ordinal) && !first.EndsWith("}", StringComparison.Ordinal)) || first == "[")
        {
            return new LogFormatGuess(LogFormatKind.Json, lower == "autopilotddsztdfile.json" ? "Autopilot profile" : "");
        }

        foreach (var line in sample.GetRange(0, Math.Min(30, sample.Count)))
        {
            if (TimedRegex.IsMatch(SetupApiLine, line)) { return new LogFormatGuess(LogFormatKind.SetupApi); }
        }

        if (Share(sample, WindowsUpdateLine, 40)) { return new LogFormatGuess(LogFormatKind.WindowsUpdate); }
        if (Share(sample, ServicingLine, 40)) { return new LogFormatGuess(LogFormatKind.Servicing, ServicingVariant(lower, sample)); }
        if (Share(sample, FsLogixLine, 40)) { return new LogFormatGuess(LogFormatKind.FsLogix); }
        if (Share(sample, TeamsLine, 40)) { return new LogFormatGuess(LogFormatKind.Teams); }
        if (Share(sample, WinGetLine, 40)) { return new LogFormatGuess(LogFormatKind.WinGet); }
        if (Share(sample, DefenderLine, 30) && (lower.StartsWith("mplog", StringComparison.Ordinal) || ContainsAny(sample, "[Cloud]", "[Engine]", "[NRI]", "Engine loaded", "MAPS Report")))
        {
            return new LogFormatGuess(LogFormatKind.DefenderLog);
        }
        if (ContainsAny(sample, "MpCmdRun: Command Line:", "MpEnsureProcessMitigationPolicy:")) { return new LogFormatGuess(LogFormatKind.DefenderCommandLog); }
        if (Share(sample, EdgeLine, 30)) { return new LogFormatGuess(LogFormatKind.EdgeInstaller, "", "These lines carry no year; it is taken from the file's last write time."); }
        if (Share(sample, ClickToRunLine, 30)) { return new LogFormatGuess(LogFormatKind.ClickToRun); }

        var separator = CsvSeparator(sample, extension);
        if (separator != '\0') { return new LogFormatGuess(LogFormatKind.Csv, separator == '\t' ? "tab" : separator == ';' ? "semicolon" : "comma"); }

        return new LogFormatGuess(LogFormatKind.Plain, VendorTag(lower), VendorTag(lower).Length == 0 ? "" : "This vendor does not publish its log's line format; lines are shown as written, with any Windows error codes in them explained.");
    }

    private static List<string> Sample(IReadOnlyList<string> lines)
    {
        var sample = new List<string>();
        if (lines == null) { return sample; }
        foreach (var raw in lines)
        {
            if (raw == null) { continue; }
            var line = raw.Length > SampleLineLength ? raw.Substring(0, SampleLineLength) : raw;
            line = line.TrimStart('\uFEFF', '\u200E', '\u200F').TrimEnd('\r');
            if (line.Trim().Length == 0) { continue; }
            sample.Add(line);
            if (sample.Count >= SampleLines) { break; }
        }
        return sample;
    }

    private static int Count(List<string> sample, Regex pattern)
    {
        var count = 0;
        foreach (var line in sample)
        {
            if (TimedRegex.IsMatch(pattern, line)) { count++; }
        }
        return count;
    }

    private static bool Share(List<string> sample, Regex pattern, int percent) => Count(sample, pattern) * 100 >= sample.Count * percent;

    private static bool ContainsAny(List<string> sample, params string[] words)
    {
        foreach (var line in sample)
        {
            foreach (var word in words)
            {
                if (line.IndexOf(word, StringComparison.Ordinal) >= 0) { return true; }
            }
        }
        return false;
    }

    private static readonly string[] ImeLogs =
    {
        "appworkload", "intunemanagementextension", "agentexecutor", "appactionprocessor", "healthscripts", "clienthealth",
        "sensor", "win32appinventory", "devicehealthmonitoring", "clientcertcheck", "notificationinfralogs",
    };

    private static string CmTraceVariant(string lowerName, List<string> sample)
    {
        foreach (var prefix in ImeLogs)
        {
            if (lowerName.StartsWith(prefix, StringComparison.Ordinal)) { return "Intune Management Extension"; }
        }
        if (ContainsAny(sample, "PSAppDeployToolkit", "Start-ADT", "Write-ADT", "Open-ADT", "Execute-Process", "Deploy-Application")) { return "PSADT"; }
        if (lowerName.StartsWith("endpointtoolbelt", StringComparison.Ordinal)) { return ProductInfo.DisplayName; }
        return "Configuration Manager";
    }

    private static string XmlVariant(string lowerName, List<string> sample)
    {
        if (lowerName.StartsWith("mdmdiagreport", StringComparison.Ordinal)) { return "MDM diagnostics report"; }
        if (lowerName == "diagerr.xml" || lowerName == "diagwrn.xml" || ContainsAny(sample, "<z:row ")) { return "Windows Setup diagnostics"; }
        return "";
    }

    private static string ServicingVariant(string lowerName, List<string> sample)
    {
        if (lowerName.StartsWith("cbs", StringComparison.Ordinal)) { return "CBS"; }
        if (lowerName.StartsWith("dism", StringComparison.Ordinal)) { return "DISM"; }
        if (lowerName == "setuperr.log") { return "Windows Setup errors"; }
        if (lowerName == "setupact.log") { return "Windows Setup"; }
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var line in sample)
        {
            var match = TimedRegex.MatchOrEmpty(ServicingLine, line);
            if (!match.Success) { continue; }
            var component = match.Groups["component"].Value;
            var family = component == "CBS" || component == "CSI" || component == "DPX" || component == "SFC" ? "CBS"
                : component.StartsWith("DISM", StringComparison.Ordinal) ? "DISM"
                : component == "MOUPG" || component == "SP" || component == "MIG" || component == "CONX" || component == "SYSPRP" ? "Windows Setup"
                : "";
            if (family.Length == 0) { continue; }
            counts.TryGetValue(family, out var n);
            counts[family] = n + 1;
        }
        var best = "";
        var bestCount = 0;
        foreach (var pair in counts)
        {
            if (pair.Value > bestCount) { best = pair.Key; bestCount = pair.Value; }
        }
        return best;
    }

    private static bool IsJsonLines(List<string> sample, string extension)
    {
        var head = Math.Min(20, sample.Count);
        var objects = 0;
        for (var i = 0; i < head; i++)
        {
            var line = sample[i].Trim();
            if (line.Length >= 2 && line[0] == '{' && line[line.Length - 1] == '}') { objects++; }
        }
        if (extension == ".jsonl" || extension == ".ndjson") { return objects >= 1; }
        return head >= 2 && objects * 10 >= head * 8;
    }

    private static char CsvSeparator(List<string> lines, string extension)
    {
        // A quoted cell may hold a line break: the columns are counted per record, not per line.
        var sample = CsvRecords(lines);
        var head = Math.Min(20, sample.Count);
        if (head < 2 && extension != ".csv" && extension != ".tsv") { return '\0'; }
        foreach (var separator in extension == ".tsv" ? new[] { '\t' } : new[] { '\t', ';', ',' })
        {
            var columns = Columns(sample[0], separator);
            if (columns < 3) { continue; }
            var same = true;
            for (var i = 1; i < head; i++)
            {
                if (Columns(sample[i], separator) != columns) { same = false; break; }
            }
            var named = extension == ".csv" || extension == ".tsv";
            if (same && (named || (LooksLikeHeader(sample[0], separator) && !(separator == ',' && ProseCommas(sample, head))))) { return separator; }
        }
        return '\0';
    }

    // The sample's lines joined into records where a quote is still open at a line's end.
    private static List<string> CsvRecords(List<string> lines)
    {
        var records = new List<string>();
        string open = null;
        foreach (var line in lines)
        {
            var text = open == null ? line : open + "\n" + line;
            var quotes = 0;
            foreach (var c in text) { if (c == '"') { quotes++; } }
            if (quotes % 2 == 1 && text.Length < LogLineReader.MaxCsvRecord) { open = text; continue; }
            open = null;
            records.Add(text);
        }
        if (open != null) { records.Add(open); }
        return records;
    }

    // Prose separates with ", "; a table written by a program rarely puts a space after its separator.
    private static bool ProseCommas(List<string> sample, int head)
    {
        int commas = 0, spaced = 0;
        for (var i = 0; i < head; i++)
        {
            var line = sample[i];
            for (var j = 0; j < line.Length; j++)
            {
                if (line[j] != ',') { continue; }
                commas++;
                if (j + 1 < line.Length && line[j + 1] == ' ') { spaced++; }
            }
        }
        return commas > 0 && spaced * 2 > commas;
    }

    private static int Columns(string line, char separator)
    {
        var count = 1;
        var quoted = false;
        foreach (var c in line)
        {
            if (c == '"') { quoted = !quoted; }
            else if (c == separator && !quoted) { count++; }
        }
        return quoted ? -1 : count;
    }

    private static bool LooksLikeHeader(string line, char separator)
    {
        foreach (var cell in line.Split(separator))
        {
            var name = cell.Trim().Trim('"');
            if (name.Length == 0 || name.Length > 64) { return false; }
            foreach (var c in name)
            {
                if (!char.IsLetterOrDigit(c) && c != ' ' && c != '_' && c != '-' && c != '.' && c != '(' && c != ')') { return false; }
            }
            if (!char.IsLetter(name[0])) { return false; }
        }
        return true;
    }

    /// <summary>The vendor a log belongs to by its file name, for logs whose line format is not published; '' otherwise.</summary>
    public static string VendorTag(string lowerName)
    {
        if (string.IsNullOrEmpty(lowerName)) { return ""; }
        if (lowerName.StartsWith("pangp", StringComparison.Ordinal)) { return "GlobalProtect"; }
        if (lowerName.StartsWith("zsa", StringComparison.Ordinal)) { return "Zscaler Client Connector"; }
        if (lowerName.StartsWith("teamviewer", StringComparison.Ordinal) || lowerName == "connections_incoming.txt") { return "TeamViewer"; }
        if (lowerName == "agentinstall.txt" || lowerName == "genevainstall.txt") { return "Azure Virtual Desktop agent"; }
        if (lowerName.StartsWith("mdmlogcollectorfootprint", StringComparison.Ordinal)) { return "MDM diagnostics collector"; }
        return "";
    }
}

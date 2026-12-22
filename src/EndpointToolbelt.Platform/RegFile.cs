using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace EndpointToolbelt.Platform;

/// <summary>One value of a registry export, with its data shown as text.</summary>
public sealed class RegValue
{
    /// <summary>The key the value is under, as written in the export.</summary>
    public string Key { get; set; } = string.Empty;

    /// <summary>The value's name; empty for the default value.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>The value's type: REG_SZ, REG_DWORD, REG_QWORD, REG_EXPAND_SZ, REG_MULTI_SZ, REG_BINARY or REG_NONE.</summary>
    public string Kind { get; set; } = string.Empty;

    /// <summary>The data as text: a string, a number in decimal with its hex form, or hex bytes.</summary>
    public string Data { get; set; } = string.Empty;

    /// <summary>True when the export removes the value instead of setting it.</summary>
    public bool Removed { get; set; }

    /// <summary>True when the export removes the key itself, with everything below it; <see cref="Removed"/> is true too.</summary>
    public bool RemovedKey { get; set; }

    /// <summary>True when a string of a dump has no closing quote: its data, or what follows it, may be wrong.</summary>
    public bool Unclosed { get; set; }

    /// <summary>The line number in the export where the value starts.</summary>
    public int Line { get; set; }
}

/// <summary>
/// Reads the text of a registry export (.reg, version 5 or REGEDIT4) into its keys and values,
/// without touching the registry. Continuation lines, escaped strings, DWORD, QWORD, expandable,
/// multi-string and binary data are read; anything else is kept as hex. The registry dump that
/// Windows' mdmdiagnosticstool writes is read too: it has no header, its values are indented, its
/// type names are in capitals, and its strings are written as they are, without escapes and over
/// several lines where the data has line breaks.
/// </summary>
public static class RegFile
{
    /// <summary>The most values read from one export.</summary>
    public const int MaxValues = 200_000;

    /// <summary>The most bytes of binary data shown for one value.</summary>
    public const int MaxBinaryShown = 256;

    private static readonly char[] Nul = { '\0' };

    /// <summary>True when the first line is a registry export header.</summary>
    public static bool IsHeader(string firstLine)
    {
        var text = (firstLine ?? string.Empty).TrimStart('\uFEFF').Trim();
        return text.Equals("Windows Registry Editor Version 5.00", StringComparison.Ordinal)
            || text.Equals("REGEDIT4", StringComparison.Ordinal);
    }

    /// <summary>
    /// True when the lines start as a registry dump without a header: the first line with text is a
    /// key under a registry hive, and the next one is an indented value or another such key.
    /// </summary>
    public static bool IsDump(IReadOnlyList<string> lines)
    {
        var first = true;
        foreach (var raw in lines ?? Array.Empty<string>())
        {
            var line = (raw ?? string.Empty).TrimStart('\uFEFF');
            if (line.Trim().Length == 0) { continue; }
            if (IsKeyLine(line))
            {
                if (!first) { return true; }
                first = false;
                continue;
            }
            return !first && IsDumpValue(line);
        }
        return false;
    }

    private static bool IsKeyLine(string line)
        => line.StartsWith("[HKEY_", StringComparison.Ordinal) && line.TrimEnd().EndsWith("]", StringComparison.Ordinal);

    private static bool IsDumpValue(string line)
    {
        if (line.Length == 0 || line[0] is not (' ' or '\t')) { return false; }
        var text = line.TrimStart();
        return text.StartsWith("@=", StringComparison.Ordinal)
            || text.StartsWith("\"", StringComparison.Ordinal) && text.IndexOf("\"=", 1, StringComparison.Ordinal) > 0;
    }

    /// <summary>The values of an export, in file order. Keys without values are listed with an empty name and kind.</summary>
    public static IReadOnlyList<RegValue> Read(IEnumerable<string> lines)
    {
        var list = new List<RegValue>();
        if (lines == null) { return list; }
        var key = string.Empty;
        var keyHasValue = false;
        var keyLine = 0;
        var removedKey = false;
        var number = 0;
        StringBuilder pending = null;
        var pendingLine = 0;
        var header = false;
        var started = false;
        // A string of a dump that may go on over the next lines, with what was read of it so far.
        RegValue open = null;
        StringBuilder openText = null;
        var closed = false;
        var blanks = 0;
        void End()
        {
            if (openText != null) { open.Data = openText.ToString(); }
            open.Unclosed = !closed;
            open = null;
            openText = null;
        }
        foreach (var raw in lines)
        {
            number++;
            var line = raw ?? string.Empty;
            if (!started) { line = line.TrimStart('\uFEFF', '\u200E', '\u200F'); }
            if (!started && line.Trim().Length > 0)
            {
                // The first line with text says which layout the file has.
                started = true;
                header = IsHeader(line);
                if (header) { continue; }
            }
            if (open != null)
            {
                // A string of a dump runs on until the line that ends with its quote; a new key or value ends it
                // too, so a string without its quote never takes what follows with it. Text after a string that
                // looked closed is its next line: the quote belonged to the data.
                if (IsKeyLine(line) || IsDumpValue(line)) { End(); }
                else if (closed && line.Trim().Length == 0)
                {
                    blanks++;
                    continue;
                }
                else
                {
                    openText ??= new StringBuilder(open.Data);
                    if (closed) { openText.Append('"').Append('\n', blanks); }
                    blanks = 0;
                    var end = line.TrimEnd();
                    closed = end.EndsWith("\"", StringComparison.Ordinal);
                    openText.Append('\n').Append(closed ? end.Substring(0, end.Length - 1) : line);
                    continue;
                }
            }
            if (!header && key.Length > 0 && IsDumpValue(line))
            {
                var value = ParseDumpValue(line.TrimStart(), key, number, out openText, out var quoted);
                if (quoted)
                {
                    open = value;
                    closed = openText == null;
                    blanks = 0;
                }
                if (!removedKey) { Add(list, value); }
                keyHasValue = true;
                if (list.Count >= MaxValues) { break; }
                continue;
            }
            if (pending != null)
            {
                var part = line.Trim();
                if (part.EndsWith("\\", StringComparison.Ordinal))
                {
                    pending.Append(part, 0, part.Length - 1);
                    continue;
                }
                pending.Append(part);
                if (!removedKey) { Add(list, ParseValue(pending.ToString(), key, pendingLine)); }
                pending = null;
                keyHasValue = true;
                if (list.Count >= MaxValues) { break; }
                continue;
            }
            var text = line.Trim();
            if (text.Length == 0 || text.StartsWith(";", StringComparison.Ordinal)) { continue; }
            if (text.StartsWith("[", StringComparison.Ordinal) && text.EndsWith("]", StringComparison.Ordinal))
            {
                if (key.Length > 0 && !keyHasValue) { Add(list, new RegValue { Key = key, Removed = removedKey, Line = keyLine }); }
                removedKey = text.StartsWith("[-", StringComparison.Ordinal);
                key = text.Substring(removedKey ? 2 : 1, text.Length - (removedKey ? 3 : 2));
                keyHasValue = removedKey;
                keyLine = number;
                if (removedKey) { Add(list, new RegValue { Key = key, Removed = true, RemovedKey = true, Line = number }); }
                continue;
            }
            if (key.Length == 0) { continue; }
            if (text.EndsWith("\\", StringComparison.Ordinal))
            {
                pending = new StringBuilder(text, 0, text.Length - 1, text.Length + 256);
                pendingLine = number;
                continue;
            }
            if (!removedKey) { Add(list, ParseValue(text, key, number)); }
            keyHasValue = true;
            if (list.Count >= MaxValues) { break; }
        }
        if (open != null) { End(); }
        if (pending != null && !removedKey) { Add(list, ParseValue(pending.ToString(), key, pendingLine)); keyHasValue = true; }
        if (key.Length > 0 && !keyHasValue && list.Count < MaxValues) { Add(list, new RegValue { Key = key, Removed = removedKey, Line = keyLine }); }
        return list;
    }

    private static void Add(List<RegValue> list, RegValue value)
    {
        if (value != null) { list.Add(value); }
    }

    /// <summary>
    /// One value line of a dump. <paramref name="rest"/> holds the text read so far when the value is
    /// a string that runs on over the next lines, and <paramref name="quoted"/> says that the value is in quotes. The strings have no escapes, so a string ends at the
    /// last quote of its line and a name at the first quote before an equals sign.
    /// </summary>
    private static RegValue ParseDumpValue(string text, string key, int line, out StringBuilder rest, out bool quoted)
    {
        rest = null;
        quoted = false;
        var standard = text.StartsWith("@=", StringComparison.Ordinal);
        var equals = standard ? 1 : text.IndexOf("\"=", 1, StringComparison.Ordinal) + 1;
        var value = new RegValue { Key = key, Name = standard ? string.Empty : text.Substring(1, equals - 2), Line = line };
        var data = text.Substring(equals + 1);
        var multi = data.StartsWith("multi_sz:", StringComparison.OrdinalIgnoreCase);
        if (multi) { data = data.Substring(9); }
        if (multi || data.StartsWith("\"", StringComparison.Ordinal))
        {
            value.Kind = multi ? "REG_MULTI_SZ" : "REG_SZ";
            var whole = data.TrimEnd();
            quoted = whole.StartsWith("\"", StringComparison.Ordinal);
            if (whole.Length > 1 && whole.EndsWith("\"", StringComparison.Ordinal)) { value.Data = whole.Substring(1, whole.Length - 2); }
            else if (whole.StartsWith("\"", StringComparison.Ordinal)) { rest = new StringBuilder(data, 1, data.Length - 1, data.Length + 256); }
            else { value.Data = whole; }
            return value;
        }
        if (data.StartsWith("qword:", StringComparison.OrdinalIgnoreCase))
        {
            var hex = data.Substring(6).Trim();
            value.Kind = "REG_QWORD";
            value.Data = ulong.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var qword)
                ? qword.ToString(CultureInfo.InvariantCulture) + " (0x" + qword.ToString("X16", CultureInfo.InvariantCulture) + ")"
                : hex;
            return value;
        }
        ParseData(value, data.Trim(), true);
        return value;
    }

    private static RegValue ParseValue(string text, string key, int line)
    {
        string name;
        int rest;
        if (text.StartsWith("@=", StringComparison.Ordinal))
        {
            name = string.Empty;
            rest = 2;
        }
        else if (text.StartsWith("\"", StringComparison.Ordinal))
        {
            var end = ClosingQuote(text, 1);
            if (end < 0 || end + 1 >= text.Length || text[end + 1] != '=') { return null; }
            name = Unescape(text.Substring(1, end - 1));
            rest = end + 2;
        }
        else
        {
            return null;
        }
        var value = new RegValue { Key = key, Name = name, Line = line };
        var data = text.Substring(rest).Trim();
        if (data == "-")
        {
            value.Removed = true;
            return value;
        }
        if (data.StartsWith("\"", StringComparison.Ordinal))
        {
            var end = ClosingQuote(data, 1);
            value.Kind = "REG_SZ";
            value.Data = Unescape(end < 0 ? data.Substring(1) : data.Substring(1, end - 1));
            value.Unclosed = end < 0;
            return value;
        }
        return ParseData(value, data, false) ? value : null;
    }

    /// <summary>The number and hex data of both layouts; a dump also writes strings and binary data by their type number. False when the data has no type at all.</summary>
    private static bool ParseData(RegValue value, string data, bool dump)
    {
        if (data.StartsWith("dword:", StringComparison.OrdinalIgnoreCase))
        {
            value.Kind = "REG_DWORD";
            var hex = data.Substring(6).Trim();
            value.Data = uint.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var dword)
                ? dword.ToString(CultureInfo.InvariantCulture) + " (0x" + dword.ToString("X8", CultureInfo.InvariantCulture) + ")"
                : hex;
            return true;
        }
        if (data.StartsWith("hex", StringComparison.OrdinalIgnoreCase))
        {
            var colon = data.IndexOf(':');
            if (colon < 0) { return false; }
            var type = data.Substring(3, colon - 3);
            var bytes = Bytes(data.Substring(colon + 1));
            switch (type.ToLowerInvariant())
            {
                case "":
                case "(3)" when dump:
                    value.Kind = "REG_BINARY";
                    value.Data = Hex(bytes);
                    break;
                case "(1)" when dump:
                    value.Kind = "REG_SZ";
                    value.Data = Utf16(bytes, false);
                    break;
                case "(2)":
                    value.Kind = "REG_EXPAND_SZ";
                    value.Data = Utf16(bytes, false);
                    break;
                case "(7)":
                    value.Kind = "REG_MULTI_SZ";
                    value.Data = Utf16(bytes, true);
                    break;
                case "(b)":
                    value.Kind = "REG_QWORD";
                    value.Data = bytes.Count == 8
                        ? Qword(bytes)
                        : Hex(bytes);
                    break;
                case "(4)":
                    value.Kind = "REG_DWORD";
                    value.Data = bytes.Count == 4 ? Dword(bytes) : Hex(bytes);
                    break;
                case "(0)":
                    value.Kind = "REG_NONE";
                    value.Data = Hex(bytes);
                    break;
                default:
                    value.Kind = "REG_TYPE" + type;
                    value.Data = Hex(bytes);
                    break;
            }
            return true;
        }
        value.Kind = "REG_UNKNOWN";
        value.Data = data;
        return true;
    }

    private static int ClosingQuote(string text, int start)
    {
        for (var i = start; i < text.Length; i++)
        {
            if (text[i] == '\\') { i++; continue; }
            if (text[i] == '"') { return i; }
        }
        return -1;
    }

    private static string Unescape(string text)
    {
        if (text.IndexOf('\\') < 0) { return text; }
        var sb = new StringBuilder(text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '\\' && i + 1 < text.Length) { i++; }
            sb.Append(text[i]);
        }
        return sb.ToString();
    }

    private static List<byte> Bytes(string text)
    {
        var list = new List<byte>();
        foreach (var part in text.Split(','))
        {
            var hex = part.Trim();
            if (hex.Length == 0) { continue; }
            if (byte.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var b)) { list.Add(b); }
        }
        return list;
    }

    private static string Hex(List<byte> bytes)
    {
        var shown = Math.Min(bytes.Count, MaxBinaryShown);
        var sb = new StringBuilder(shown * 3 + 32);
        for (var i = 0; i < shown; i++)
        {
            if (i > 0) { sb.Append(' '); }
            sb.Append(bytes[i].ToString("X2", CultureInfo.InvariantCulture));
        }
        if (bytes.Count > shown) { sb.Append(" ... (").Append(bytes.Count.ToString(CultureInfo.InvariantCulture)).Append(" bytes)"); }
        return sb.ToString();
    }

    private static string Dword(List<byte> bytes)
    {
        var value = (uint)(bytes[0] | bytes[1] << 8 | bytes[2] << 16 | bytes[3] << 24);
        return value.ToString(CultureInfo.InvariantCulture) + " (0x" + value.ToString("X8", CultureInfo.InvariantCulture) + ")";
    }

    private static string Qword(List<byte> bytes)
    {
        ulong value = 0;
        for (var i = 7; i >= 0; i--) { value = value << 8 | bytes[i]; }
        return value.ToString(CultureInfo.InvariantCulture) + " (0x" + value.ToString("X16", CultureInfo.InvariantCulture) + ")";
    }

    private static string Utf16(List<byte> bytes, bool multi)
    {
        var count = bytes.Count - bytes.Count % 2;
        var text = Encoding.Unicode.GetString(bytes.GetRange(0, count).ToArray());
        if (!multi) { return text.TrimEnd('\0'); }
        var parts = text.Split(Nul, StringSplitOptions.RemoveEmptyEntries);
        return string.Join(" | ", parts);
    }
}

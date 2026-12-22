using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Xml;

namespace EndpointToolbelt.Platform;

/// <summary>One event as Windows writes it in its XML form, with its own fields only.</summary>
public sealed class EventText
{
    /// <summary>The provider that wrote the event.</summary>
    public string Provider { get; set; } = string.Empty;

    /// <summary>The channel the event is in.</summary>
    public string Channel { get; set; } = string.Empty;

    /// <summary>The event id.</summary>
    public int Id { get; set; }

    /// <summary>The level: 1 critical, 2 error, 3 warning, 4 information, 5 verbose, 0 when not set.</summary>
    public int Level { get; set; }

    /// <summary>The record number in its channel.</summary>
    public long RecordId { get; set; }

    /// <summary>When the event was written, in UTC.</summary>
    public DateTime? TimeCreatedUtc { get; set; }

    /// <summary>The process that wrote the event, when recorded.</summary>
    public string ProcessId { get; set; } = string.Empty;

    /// <summary>The file the event was read from, so events of two files are never paired as one log; empty when not known.</summary>
    public string Source { get; set; } = string.Empty;

    /// <summary>The event's data: named fields by name, unnamed ones as Data1, Data2 and so on, user data by element name.</summary>
    public IReadOnlyList<KeyValuePair<string, string>> Fields { get; set; } = Array.Empty<KeyValuePair<string, string>>();

    /// <summary>The first field with this name, or null.</summary>
    public string Field(string name)
    {
        foreach (var pair in Fields)
        {
            if (string.Equals(pair.Key, name, StringComparison.OrdinalIgnoreCase)) { return pair.Value; }
        }
        return null;
    }

    /// <summary>The level as a word.</summary>
    public string LevelName => Level switch
    {
        1 => "Critical",
        2 => "Error",
        3 => "Warning",
        4 => "Information",
        5 => "Verbose",
        _ => "Information",
    };
}

/// <summary>
/// Reads the XML form of an event (what EventRecord.ToXml returns) with DTDs and external
/// resources refused. The rendered message is never used: it depends on the reading device's
/// installed providers, and the fields are the evidence.
/// </summary>
public static class EventXml
{
    /// <summary>The longest event XML read.</summary>
    public const int MaxLength = 256 * 1024;

    /// <summary>The most fields kept from one event.</summary>
    public const int MaxFields = 128;

    /// <summary>The longest field value kept.</summary>
    public const int MaxFieldLength = 8 * 1024;

    private const string EventNamespace = "http://schemas.microsoft.com/win/2004/08/events/event";

    /// <summary>The deepest element nesting read; an event is four levels deep.</summary>
    public const int MaxDepth = 16;

    /// <summary>
    /// The event, or null when the text is not one event. Read as a stream, never as a document:
    /// the text, each field, the number of fields and the nesting are all bounded, DTDs are refused
    /// and nothing outside the text is resolved.
    /// </summary>
    public static EventText Read(string xml)
    {
        if (string.IsNullOrEmpty(xml) || xml.Length > MaxLength) { return null; }
        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = MaxLength,
            IgnoreComments = true,
            IgnoreProcessingInstructions = true,
        };
        try
        {
            using var reader = XmlReader.Create(new StringReader(xml), settings);
            if (reader.MoveToContent() != XmlNodeType.Element || reader.LocalName != "Event" || reader.NamespaceURI != EventNamespace) { return null; }
            var ev = new EventText();
            var fields = new List<KeyValuePair<string, string>>();
            var unnamed = 0;
            var sawSystem = false;
            var section = string.Empty;
            while (reader.Read())
            {
                if (reader.Depth > MaxDepth) { return null; }
                if (reader.NodeType != XmlNodeType.Element) { continue; }
                if (reader.Depth == 1)
                {
                    section = reader.NamespaceURI == EventNamespace ? reader.LocalName : string.Empty;
                    sawSystem |= section == "System";
                    continue;
                }
                if (section == "System" && reader.Depth == 2)
                {
                    switch (reader.LocalName)
                    {
                        case "Provider": ev.Provider = reader.GetAttribute("Name") ?? string.Empty; break;
                        case "TimeCreated":
                            if (DateTime.TryParse(reader.GetAttribute("SystemTime"), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var time)) { ev.TimeCreatedUtc = time; }
                            break;
                        case "Execution": ev.ProcessId = reader.GetAttribute("ProcessID") ?? string.Empty; break;
                        case "Channel": ev.Channel = Content(reader).Trim(); break;
                        case "EventID":
                            if (int.TryParse(Content(reader).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var id)) { ev.Id = id; }
                            break;
                        case "Level":
                            if (int.TryParse(Content(reader).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var level)) { ev.Level = level; }
                            break;
                        case "EventRecordID":
                            if (long.TryParse(Content(reader).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var record)) { ev.RecordId = record; }
                            break;
                    }
                    continue;
                }
                if (fields.Count >= MaxFields) { continue; }
                if (section == "EventData" && reader.Depth == 2 && reader.LocalName == "Data")
                {
                    var name = reader.GetAttribute("Name");
                    if (string.IsNullOrEmpty(name)) { name = "Data" + (++unnamed).ToString(CultureInfo.InvariantCulture); }
                    fields.Add(new KeyValuePair<string, string>(name, Content(reader)));
                    continue;
                }
                if (section == "UserData" && reader.Depth == 3)
                {
                    var name = reader.LocalName;
                    fields.Add(new KeyValuePair<string, string>(name, Content(reader)));
                }
            }
            if (!sawSystem) { return null; }
            ev.Fields = fields;
            return ev;
        }
        catch (XmlException)
        {
            return null;
        }
    }

    /// <summary>The text inside the current element (and its children), at most the field limit; the reader ends on its end tag.</summary>
    private static string Content(XmlReader reader)
    {
        if (reader.IsEmptyElement) { return string.Empty; }
        var depth = reader.Depth;
        var text = new System.Text.StringBuilder();
        while (reader.Read())
        {
            if (reader.Depth > MaxDepth) { throw new XmlException("Too deep."); }
            if (reader.NodeType == XmlNodeType.EndElement && reader.Depth == depth) { break; }
            if ((reader.NodeType == XmlNodeType.Text || reader.NodeType == XmlNodeType.CDATA || reader.NodeType == XmlNodeType.SignificantWhitespace || reader.NodeType == XmlNodeType.Whitespace)
                && text.Length <= MaxFieldLength)
            {
                text.Append(reader.Value);
            }
        }
        return text.Length <= MaxFieldLength ? text.ToString() : text.ToString(0, MaxFieldLength) + " ...";
    }
}

/// <summary>
/// Reads the "name : value" lines of a dsregcmd /status output into fields, so the join and
/// sign-in state can be shown without running the tool again.
/// </summary>
public static class DsregStatus
{
    /// <summary>The fields in file order; a later field with the same name keeps the first value.</summary>
    public static IReadOnlyDictionary<string, string> Read(IEnumerable<string> lines)
    {
        var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (lines == null) { return fields; }
        foreach (var raw in lines)
        {
            var line = raw ?? string.Empty;
            var colon = line.IndexOf(" : ", StringComparison.Ordinal);
            if (colon <= 0) { continue; }
            var name = line.Substring(0, colon).Trim();
            if (name.Length == 0 || name.IndexOf(' ') >= 0 || fields.ContainsKey(name)) { continue; }
            fields[name] = line.Substring(colon + 3).Trim();
        }
        return fields;
    }

    /// <summary>
    /// When the output was collected, in UTC: the time with its offset that ends the first line
    /// Toolbelt writes above it ("Collected by ... at 2026-12-18 10:20:00 +01:00."); null without one.
    /// </summary>
    public static DateTime? CollectedUtc(IEnumerable<string> lines)
    {
        var first = (lines?.FirstOrDefault() ?? string.Empty).Trim('\uFEFF', ' ', '\r');
        var at = first.LastIndexOf(" at ", StringComparison.Ordinal);
        if (at < 0 || !first.StartsWith("Collected by ", StringComparison.Ordinal)) { return null; }
        return DateTimeOffset.TryParseExact(first.Substring(at + 4).TrimEnd('.'), "yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture, DateTimeStyles.None, out var time)
            ? time.UtcDateTime : null;
    }

    /// <summary>True when the field says YES, false when it says NO, null when it is missing.</summary>
    public static bool? YesNo(IReadOnlyDictionary<string, string> fields, string name)
    {
        if (fields == null || !fields.TryGetValue(name, out var value)) { return null; }
        if (string.Equals(value, "YES", StringComparison.OrdinalIgnoreCase)) { return true; }
        if (string.Equals(value, "NO", StringComparison.OrdinalIgnoreCase)) { return false; }
        return null;
    }
}

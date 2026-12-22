using System;
using System.Collections.Generic;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Xml;

namespace EndpointToolbelt.Platform;

/// <summary>
/// Reads one JSON object into flat name and value pairs ("outer.inner" for nested objects, "list[0]"
/// for array items), with the framework's own JSON reader and small limits: no types are created
/// from the input and nothing is generated at run time.
/// </summary>
public static class JsonFlat
{
    /// <summary>The longest JSON text read.</summary>
    public const int MaxLength = 1024 * 1024;

    /// <summary>The deepest nesting read.</summary>
    public const int MaxDepth = 16;

    /// <summary>The most pairs kept from one object.</summary>
    public const int MaxPairs = 512;

    /// <summary>The longest JSON text read when only some pairs are kept.</summary>
    public const int MaxFilteredLength = 16 * 1024 * 1024;

    /// <summary>The pairs of a JSON object; null when the text is not one JSON object.</summary>
    public static Dictionary<string, string> Pairs(string json) => Pairs(json, null);

    /// <summary>
    /// The pairs of a JSON object whose names <paramref name="keep"/> accepts (all when it is null),
    /// at most <see cref="MaxPairs"/>; a longer text is allowed when a filter is given, because only the
    /// kept pairs are held. Null when the text is not one JSON object.
    /// </summary>
    public static Dictionary<string, string> Pairs(string json, Func<string, bool> keep)
    {
        if (string.IsNullOrEmpty(json) || json.Length > (keep == null ? MaxLength : MaxFilteredLength)) { return null; }
        var trimmed = json.Trim();
        if (trimmed.Length < 2 || trimmed[0] != '{' || trimmed[trimmed.Length - 1] != '}') { return null; }
        var pairs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var quotas = new XmlDictionaryReaderQuotas
            {
                MaxDepth = MaxDepth + 2,
                MaxStringContentLength = MaxLength,
                MaxArrayLength = MaxLength,
                MaxBytesPerRead = 64 * 1024,
                MaxNameTableCharCount = 64 * 1024,
            };
            var bytes = Encoding.UTF8.GetBytes(trimmed);
            quotas.MaxStringContentLength = Math.Min(bytes.Length, MaxLength);
            quotas.MaxArrayLength = Math.Min(bytes.Length, MaxLength);
            using var reader = JsonReaderWriterFactory.CreateJsonReader(bytes, 0, bytes.Length, Encoding.UTF8, quotas, null);
            if (!reader.Read() || reader.NodeType != XmlNodeType.Element) { return null; }
            Walk(reader, "", pairs, 0, keep);
            return pairs;
        }
        catch (XmlException) { return null; }
        catch (InvalidOperationException) { return null; }
        catch (ArgumentException) { return null; }
    }

    private static void Walk(XmlDictionaryReader reader, string prefix, Dictionary<string, string> pairs, int depth, Func<string, bool> keep)
    {
        if (depth > MaxDepth) { throw new XmlException("Too deep."); }
        var type = reader.GetAttribute("type");
        if (reader.IsEmptyElement)
        {
            if (prefix.Length > 0 && pairs.Count < MaxPairs && (keep == null || keep(prefix))) { pairs[prefix] = type == "string" ? "" : type == "null" ? "null" : ""; }
            return;
        }
        if (type == "object" || type == "array")
        {
            var index = 0;
            while (reader.Read())
            {
                if (reader.NodeType == XmlNodeType.EndElement) { return; }
                if (reader.NodeType != XmlNodeType.Element) { continue; }
                // A JSON name that is not an XML name arrives as <a:item item="name">.
                var name = reader.LocalName == "item" && reader.GetAttribute("item") != null ? reader.GetAttribute("item") : reader.LocalName;
                var key = type == "array" ? prefix + "[" + index++ + "]" : prefix.Length == 0 ? name : prefix + "." + name;
                Walk(reader, key, pairs, depth + 1, keep);
            }
            return;
        }
        var wanted = prefix.Length > 0 && pairs.Count < MaxPairs && (keep == null || keep(prefix));
        var value = new StringBuilder();
        while (reader.Read())
        {
            if (reader.NodeType == XmlNodeType.EndElement) { break; }
            if (wanted && reader.NodeType == XmlNodeType.Text && value.Length < MaxLength) { value.Append(reader.Value); }
        }
        if (wanted) { pairs[prefix] = value.ToString(); }
    }
}

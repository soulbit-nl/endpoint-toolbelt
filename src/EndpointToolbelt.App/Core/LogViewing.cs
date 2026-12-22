using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using EndpointToolbelt.Platform;

namespace EndpointToolbelt.App.Core;

/// <summary>What the log viewer says about entries besides showing them: what they mean, the noise among them, the errors to go to, and the proof for IT.</summary>
public static class LogViewing
{
    /// <summary>Marks the entries from <paramref name="from"/> on that are known noise, with the reason.</summary>
    public static void MarkNoise(IReadOnlyList<LogEntry> entries, int from = 0)
    {
        if (entries == null) { return; }
        for (var i = Math.Max(0, from); i < entries.Count; i++)
        {
            var entry = entries[i];
            entry.Noise = entry.Kind is LogKind.Error or LogKind.Warning ? LogInsight.NoiseReason(entry.Message) ?? "" : "";
        }
    }

    /// <summary>What the entry's codes and wording mean, one note a line; empty when nothing is known.</summary>
    public static string Explanation(LogEntry entry)
    {
        if (entry == null) { return ""; }
        var notes = LogInsight.Explain(entry.FullText).ToList();
        if (entry.Noise.Length > 0 && !notes.Any(n => n.StartsWith("Known noise.", StringComparison.Ordinal))) { notes.Insert(0, "Known noise. " + entry.Noise); }
        if (notes.Count == 0) { return ""; }
        return "What this means:" + Environment.NewLine + string.Join(Environment.NewLine, notes.Select(n => "- " + n));
    }

    /// <summary>
    /// The index of the next error in <paramref name="entries"/> after <paramref name="from"/> (or before
    /// it, going back); -1 when there is none. From -1 forward is the first error.
    /// </summary>
    public static int NextError(IReadOnlyList<LogEntry> entries, int from, bool forward = true)
    {
        if (entries == null) { return -1; }
        if (forward)
        {
            for (var i = Math.Max(-1, from) + 1; i < entries.Count; i++) { if (entries[i].Kind == LogKind.Error) { return i; } }
            return -1;
        }
        for (var i = Math.Min(entries.Count, from < 0 ? entries.Count : from) - 1; i >= 0; i--) { if (entries[i].Kind == LogKind.Error) { return i; } }
        return -1;
    }

    /// <summary>The most entries one proof carries; the rest are counted.</summary>
    public const int MaxProofEntries = 200;

    /// <summary>
    /// The proof for IT: the source, the time the entries cover and in which clock, what the view
    /// leaves out (filter, search, hidden noise, the part of the file not read), and then the errors
    /// and warnings among <paramref name="shown"/> (or every shown entry when it has none). Each entry
    /// is given as its original lines in the file, with their line number, when it came from text;
    /// an event or a package check is given as read from its fields, and says so. Nothing is masked.
    /// </summary>
    public static string Proof(ProofContext context, IReadOnlyList<LogEntry> shown)
    {
        context ??= new ProofContext();
        shown ??= Array.Empty<LogEntry>();
        var problems = shown.Where(e => e.Kind is LogKind.Error or LogKind.Warning).ToList();
        var lines = problems.Count > 0 ? problems : shown.ToList();
        if (lines.Count > MaxProofEntries && problems.Count > 0)
        {
            // Errors first: the warnings fill what room is left, so a run of warnings never pushes out an error.
            var errors = problems.Where(e => e.Kind == LogKind.Error).Take(MaxProofEntries).ToList();
            var room = MaxProofEntries - errors.Count;
            var keep = new HashSet<LogEntry>(errors.Concat(problems.Where(e => e.Kind == LogKind.Warning).Take(room)));
            lines = problems.Where(keep.Contains).Concat(problems.Where(e => !keep.Contains(e))).ToList();
        }
        var stamped = shown.Where(e => e.Time.Length > 0).ToList();
        string Stamp(LogEntry e) => (e.Date + " " + e.Time).Trim() + (e.Zone.Length > 0 ? " (" + e.Zone + ")" : "");
        var text = new StringBuilder();
        text.AppendLine(LogInsight.Coverage(context.Source, stamped.Count > 0 ? Stamp(stamped[0]) : "", stamped.Count > 0 ? Stamp(stamped[stamped.Count - 1]) : "", shown.Count, context.StartedLate));
        var zones = shown.Select(e => e.Zone).Where(z => z.Length > 0).Distinct(StringComparer.Ordinal).ToList();
        text.AppendLine("Clock: " + (zones.Count == 0 ? "the times are as the log wrote them; it does not say in which time zone." : string.Join(", ", zones) + "."));
        var view = new List<string>();
        if (context.TotalEntries > shown.Count) { view.Add(TextFormat.Count(shown.Count, "entry", "entries") + " of " + TextFormat.Number(context.TotalEntries) + " shown"); }
        if (context.Filter.Length > 0) { view.Add("filter: " + context.Filter); }
        if (context.Search.Length > 0) { view.Add("search: " + context.Search); }
        if (context.HiddenNoise > 0) { view.Add(TextFormat.Count(context.HiddenNoise, "known-noise entry", "known-noise entries") + " hidden"); }
        if (context.SkippedBytes > 0) { view.Add(TextFormat.Number(Math.Ceiling(context.SkippedBytes / 1048576.0)) + " MB of the file passed over while following"); }
        if (context.DroppedLines > 0) { view.Add(TextFormat.Count(context.DroppedLines, "oldest line") + " let go"); }
        if (context.Incomplete.Length > 0) { view.Add("the search is incomplete: " + context.Incomplete.TrimEnd('.')); }
        // Lines count from where the reading started when the start of the file, or a part of it, was not read.
        if (context.StartedLate || context.SkippedBytes > 0) { view.Add("line numbers count from where the reading started, not from the start of the file"); }
        if (view.Count > 0) { text.AppendLine("View: " + string.Join("; ", view) + "."); }
        text.Append("Proof from ").Append(context.Source).AppendLine(problems.Count > 0 ? " (errors and warnings):" : ":");
        foreach (var entry in lines.Take(MaxProofEntries))
        {
            var original = context.Original?.Invoke(entry);
            if (!string.IsNullOrEmpty(original))
            {
                var log = context.Log?.Invoke(entry) ?? "";
                text.Append(log.Length > 0 ? log + ", line " : "Line ").Append(entry.Line.ToString(CultureInfo.InvariantCulture)).Append(": ").AppendLine(original.TrimEnd('\r', '\n'));
                continue;
            }
            text.Append((Stamp(entry) + "  " + entry.Word).Trim());
            if (entry.Component.Length > 0) { text.Append("  ").Append(entry.Component); }
            text.Append("  ").Append(entry.Id.Length > 0 ? entry.Id + "  " : "").Append(entry.FullText.Replace("\r\n", " ").Replace('\n', ' '));
            text.AppendLine(entry.Line > 0 ? "" : "  [read from its fields, not a line of text]");
        }
        if (lines.Count > MaxProofEntries) { text.AppendLine("... and " + TextFormat.Count(lines.Count - MaxProofEntries, "more entry", "more entries") + " not copied."); }
        return text.ToString();
    }
}

/// <summary>What a proof says about where its entries come from and what the view leaves out.</summary>
public sealed class ProofContext
{
    public string Source { get; set; } = "the log";

    /// <summary>Only the end of a larger file was read.</summary>
    public bool StartedLate { get; set; }

    public long SkippedBytes { get; set; }

    public int DroppedLines { get; set; }

    /// <summary>All entries the source holds, before the filter, search and hidden noise.</summary>
    public int TotalEntries { get; set; }

    public string Filter { get; set; } = "";

    public string Search { get; set; } = "";

    public int HiddenNoise { get; set; }

    /// <summary>Why the search stopped before it saw every entry, or empty.</summary>
    public string Incomplete { get; set; } = "";

    /// <summary>An entry's original lines in the file, or null for an entry not read from text.</summary>
    public Func<LogEntry, string> Original { get; set; }

    /// <summary>The name of the log an entry comes from, for a timeline of several logs; null or empty for one log.</summary>
    public Func<LogEntry, string> Log { get; set; }
}

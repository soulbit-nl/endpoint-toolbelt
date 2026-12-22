using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;

namespace EndpointToolbelt.App.Core;

/// <summary>The entries of one log, by the name the merged timeline shows for it.</summary>
public sealed class LogMergeSource
{
    public LogMergeSource(string name, IReadOnlyList<LogEntry> entries, string key = null)
    {
        Name = name ?? "";
        Entries = entries ?? Array.Empty<LogEntry>();
        Key = key;
    }

    public string Name { get; }

    /// <summary>What names this log in an entry's origin (its place among the logs when null); a log read again from its start gets a new one.</summary>
    public string Key { get; }

    public IReadOnlyList<LogEntry> Entries { get; }
}

/// <summary>
/// Several logs on one timeline, oldest first. Each entry is placed by its moment in UTC (a time
/// in UTC or with an offset exactly, a time without a clock as this PC's time); an entry without a
/// time stays right after the entry before it in its own log. Entries at the same moment keep the
/// order of their logs and of their lines. The merged entries are copies that name their log
/// before their component, so the originals stay as they are.
/// </summary>
public static class LogMerge
{
    /// <summary>The most entries a merged timeline holds; the oldest go first.</summary>
    public const int MaxEntries = LogDocument.MaxLines;

    public static List<LogEntry> Merge(IReadOnlyList<LogMergeSource> sources, TimeZoneInfo local = null) => Merge(sources, local, out _);

    /// <summary>The merged entries; <paramref name="dropped"/> says how many of the oldest were left out to stay within <see cref="MaxEntries"/>.</summary>
    public static List<LogEntry> Merge(IReadOnlyList<LogMergeSource> sources, TimeZoneInfo local, out int dropped)
        => Merge(sources, local, out dropped, CancellationToken.None);

    /// <summary>As above; <paramref name="cancel"/> stops the work between logs and while entries are put in order.</summary>
    public static List<LogEntry> Merge(IReadOnlyList<LogMergeSource> sources, TimeZoneInfo local, out int dropped, CancellationToken cancel)
    {
        // Each log is put in order on its own; then the newest entries are taken from the logs' ends,
        // so at most MaxEntries are copied, however many the logs hold together.
        var lists = new List<List<(DateTime Key, int Position)>>();
        var total = 0;
        for (var s = 0; s < (sources?.Count ?? 0); s++)
        {
            cancel.ThrowIfCancellationRequested();
            var source = sources[s];
            var carried = DateTime.MinValue;
            var keyed = new List<(DateTime Key, int Position)>(source.Entries.Count);
            for (var i = 0; i < source.Entries.Count; i++)
            {
                if ((i & 0x3FFF) == 0) { cancel.ThrowIfCancellationRequested(); }
                var moment = LogNavigation.Moment(source.Entries[i], local);
                if (moment.HasValue) { carried = moment.Value; }
                keyed.Add((carried, i));
            }
            // A stable sort: entries at the same moment keep the order of their lines. No log gives more than
            // the timeline holds, so only its newest that many are kept.
            cancel.ThrowIfCancellationRequested();
            var sorted = SortStable(keyed, cancel);
            total += sorted.Count;
            if (sorted.Count > MaxEntries) { sorted.RemoveRange(0, sorted.Count - MaxEntries); }
            lists.Add(sorted);
        }
        dropped = Math.Max(0, total - MaxEntries);
        var take = Math.Min(total - dropped, lists.Sum(l => l.Count));
        var picked = new List<(int Source, int Position)>(take);
        var ends = lists.Select(l => l.Count - 1).ToArray();
        while (picked.Count < take)
        {
            if ((picked.Count & 0xFFFF) == 0) { cancel.ThrowIfCancellationRequested(); }
            // The newest entry left: at the same moment the later log, then the later line, comes later.
            var best = -1;
            for (var s = 0; s < lists.Count; s++)
            {
                if (ends[s] < 0) { continue; }
                if (best < 0 || lists[s][ends[s]].Key >= lists[best][ends[best]].Key) { best = s; }
            }
            picked.Add((best, lists[best][ends[best]].Position));
            ends[best]--;
        }
        var merged = new List<LogEntry>(take);
        for (var i = picked.Count - 1; i >= 0; i--)
        {
            if ((i & 0x3FFF) == 0) { cancel.ThrowIfCancellationRequested(); }
            var (s, position) = picked[i];
            var entry = sources[s].Entries[position];
            var copy = entry.Copy();
            var name = sources[s].Name;
            copy.Component = name.Length == 0 ? copy.Component : copy.Component.Length == 0 ? name : name + " / " + copy.Component;
            // A file's entry is known by its line, which stays when older lines are let go; an event by its place.
            copy.Origin = (sources[s].Key ?? s.ToString(CultureInfo.InvariantCulture)) + ":" + (entry.Line > 0 ? "L" + entry.Line.ToString(CultureInfo.InvariantCulture) : "P" + position.ToString(CultureInfo.InvariantCulture));
            merged.Add(copy);
        }
        return merged;
    }

    // A stable sort by moment, then by line, that stops when the work is cancelled.
    private static List<(DateTime Key, int Position)> SortStable(List<(DateTime Key, int Position)> keyed, CancellationToken cancel)
    {
        var compared = 0;
        try
        {
            keyed.Sort((a, b) =>
            {
                if ((++compared & 0xFFFF) == 0) { cancel.ThrowIfCancellationRequested(); }
                var byKey = a.Key.CompareTo(b.Key);
                return byKey != 0 ? byKey : a.Position.CompareTo(b.Position);
            });
        }
        catch (InvalidOperationException ex) when (ex.InnerException is OperationCanceledException cancelled)
        {
            throw cancelled;
        }
        cancel.ThrowIfCancellationRequested();
        return keyed;
    }
}

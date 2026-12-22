using System;
using System.Collections.Generic;
using System.Globalization;

namespace EndpointToolbelt.App.Core;

/// <summary>
/// Moving through a log by what a reader knows: a line number or a time to go to, the next or
/// previous entry of a set (matches of a search, bookmarks), and the time between two entries.
/// Times are compared as the log wrote them, in its own clock; nothing is converted.
/// </summary>
public static class LogNavigation
{
    private static readonly string[] DateFormats =
    {
        "yyyy-MM-dd", "yyyy/MM/dd", "MM-dd-yyyy", "M-d-yyyy", "MM/dd/yyyy", "M/d/yyyy", "dd.MM.yyyy", "d.M.yyyy",
    };

    private static readonly char[] ClockEnd = { '+', '-', ' ' };

    private static readonly char[] FractionMark = { '.', ',' };

    private static readonly string[] TimeFormats =
    {
        "HH:mm:ss.FFFFFFF", "HH:mm:ss,FFFFFFF", "H:mm:ss.FFFFFFF", "HH:mm:ss", "H:mm:ss", "HH:mm", "H:mm",
    };

    /// <summary>
    /// The index in <paramref name="entries"/> to go to for <paramref name="target"/>: a line number
    /// (the first entry on or after that line), a time "HH:mm[:ss]" (the first entry at or after it)
    /// or a date and time "yyyy-MM-dd HH:mm[:ss]". -1 with <paramref name="problem"/> set when the
    /// target is not understood or nothing is at or after it.
    /// </summary>
    public static int GoTo(IReadOnlyList<LogEntry> entries, string target, out string problem)
    {
        problem = "";
        entries ??= Array.Empty<LogEntry>();
        var text = (target ?? "").Trim();
        if (text.Length == 0) { problem = "Type a line number or a time."; return -1; }
        if (int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var line))
        {
            for (var i = 0; i < entries.Count; i++)
            {
                if (entries[i].Line >= line) { return i; }
            }
            problem = "No entry on or after line " + line.ToString(CultureInfo.CurrentCulture) + " is shown.";
            return -1;
        }
        var space = text.LastIndexOf(' ');
        DateTime? date = null;
        var timeText = text;
        if (space > 0)
        {
            if (!TryDate(text.Substring(0, space), out var day)) { problem = "\"" + text + "\" is not a line number, a time (HH:mm:ss) or a date and time (yyyy-MM-dd HH:mm:ss)."; return -1; }
            date = day;
            timeText = text.Substring(space + 1);
        }
        if (!TryTime(timeText, out var time)) { problem = "\"" + text + "\" is not a line number, a time (HH:mm:ss) or a date and time (yyyy-MM-dd HH:mm:ss)."; return -1; }
        for (var i = 0; i < entries.Count; i++)
        {
            if (!TryTime(entries[i].Time, out var at)) { continue; }
            if (date.HasValue)
            {
                if (!TryDate(entries[i].Date, out var day)) { continue; }
                if (day.Date + at >= date.Value.Date + time) { return i; }
            }
            else if (at >= time) { return i; }
        }
        problem = "No entry with a time at or after " + text + " is shown.";
        return -1;
    }

    /// <summary>The position in the sorted <paramref name="set"/> after (or before) <paramref name="from"/>, wrapping around; -1 when the set is empty.</summary>
    public static int Next(IReadOnlyList<int> set, int from, bool forward)
    {
        if (set == null || set.Count == 0) { return -1; }
        if (forward)
        {
            for (var i = 0; i < set.Count; i++) { if (set[i] > from) { return set[i]; } }
            return set[0];
        }
        for (var i = set.Count - 1; i >= 0; i--) { if (set[i] < from) { return set[i]; } }
        return set[set.Count - 1];
    }

    /// <summary>The time from <paramref name="earlier"/> to <paramref name="later"/> in the log's own clock, or null when either has no readable time or their clocks differ.</summary>
    public static TimeSpan? Elapsed(LogEntry earlier, LogEntry later)
    {
        if (earlier == null || later == null || !string.Equals(earlier.Zone, later.Zone, StringComparison.Ordinal)) { return null; }
        if (!TryTime(earlier.Time, out var a) || !TryTime(later.Time, out var b)) { return null; }
        if (TryDate(earlier.Date, out var da) && TryDate(later.Date, out var db)) { return db.Date + b - (da.Date + a); }
        if (earlier.Date.Length > 0 || later.Date.Length > 0) { return null; }
        return b - a;
    }

    /// <summary>
    /// The entry's moment in UTC, for putting several logs on one timeline: a time in UTC or with
    /// an offset is converted exactly; a time without a clock is taken as <paramref name="local"/>
    /// (this PC's time zone when null). Null when the entry has no date and time.
    /// </summary>
    public static DateTime? Moment(LogEntry entry, TimeZoneInfo local = null)
    {
        if (entry == null) { return null; }
        // The exact moment the log named wins over the text shown, which may have lost its fraction or offset.
        if (entry.Utc.HasValue) { return DateTime.SpecifyKind(entry.Utc.Value, DateTimeKind.Utc); }
        DateTime wall;
        if (entry.Wall.HasValue) { wall = DateTime.SpecifyKind(entry.Wall.Value, DateTimeKind.Unspecified); }
        else if (TryDate(entry.Date, out var date) && TryTime(entry.Time, out var time)) { wall = DateTime.SpecifyKind(date.Date + time, DateTimeKind.Unspecified); }
        else { return null; }
        var zone = (entry.Zone ?? "").Trim();
        if (zone == "UTC") { return DateTime.SpecifyKind(wall, DateTimeKind.Utc); }
        if (zone.Length == 6 && (zone[0] == '+' || zone[0] == '-')
            && TimeSpan.TryParseExact(zone.Substring(1), @"hh\:mm", CultureInfo.InvariantCulture, out var offset))
        {
            return DateTime.SpecifyKind(zone[0] == '+' ? wall - offset : wall + offset, DateTimeKind.Utc);
        }
        try { return TimeZoneInfo.ConvertTimeToUtc(wall, local ?? TimeZoneInfo.Local); }
        catch (ArgumentException) { return DateTime.SpecifyKind(wall, DateTimeKind.Utc); }
    }

    /// <summary>A time span in words a reader takes in at once: "1.234 s", "2 min 5 s", "3 h 4 min".</summary>
    public static string Words(TimeSpan span)
    {
        var sign = span < TimeSpan.Zero ? "-" : "";
        var value = span.Duration();
        if (value.TotalSeconds < 60) { return sign + value.TotalSeconds.ToString("0.###", CultureInfo.CurrentCulture) + " s"; }
        if (value.TotalMinutes < 60) { return sign + ((int)value.TotalMinutes).ToString(CultureInfo.CurrentCulture) + " min " + value.Seconds.ToString(CultureInfo.CurrentCulture) + " s"; }
        if (value.TotalHours < 48) { return sign + ((int)value.TotalHours).ToString(CultureInfo.CurrentCulture) + " h " + value.Minutes.ToString(CultureInfo.CurrentCulture) + " min"; }
        return sign + ((int)value.TotalDays).ToString(CultureInfo.CurrentCulture) + " d " + value.Hours.ToString(CultureInfo.CurrentCulture) + " h";
    }

    /// <summary>Where an entry stands in time to another one: "+5 s after the entry above", or "5 s before the entry above" for an older one.</summary>
    public static string Since(TimeSpan span, string other)
        => span < TimeSpan.Zero ? Words(span.Duration()) + " before " + other : "+" + Words(span) + " after " + other;

    private static bool TryDate(string text, out DateTime date)
        => DateTime.TryParseExact((text ?? "").Trim(), DateFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out date);

    private static bool TryTime(string text, out TimeSpan time)
    {
        time = TimeSpan.Zero;
        var value = (text ?? "").Trim();
        // A CMTrace time carries more than seven fraction digits or a bias after a sign: keep the clock part.
        var cut = value.IndexOfAny(ClockEnd, Math.Min(value.Length, 5));
        if (cut > 0) { value = value.Substring(0, cut); }
        var dot = value.IndexOfAny(FractionMark);
        if (dot > 0 && value.Length - dot - 1 > 7) { value = value.Substring(0, dot + 8); }
        if (!DateTime.TryParseExact(value, TimeFormats, CultureInfo.InvariantCulture, DateTimeStyles.NoCurrentDateDefault, out var parsed)) { return false; }
        time = parsed.TimeOfDay;
        return true;
    }
}

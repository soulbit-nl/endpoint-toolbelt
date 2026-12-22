using System;
using System.Collections.Generic;
using System.Globalization;
using EndpointToolbelt.Platform;

namespace EndpointToolbelt.App.Core;

/// <summary>
/// The log viewer's entries for formats with documented lines of their own, read by the shared line
/// reader: each line's time with what it is measured in, its type from the format's own level or
/// result, its component, and lines that continue an entry kept under it.
/// </summary>
public static class StructuredFormats
{
    /// <summary>Whether the viewer reads this format line by line with its own rules.</summary>
    public static bool Readable(LogFormatGuess guess)
    {
        if (guess == null) { return false; }
        switch (guess.Kind)
        {
            case LogFormatKind.Servicing:
            case LogFormatKind.WindowsUpdate:
            case LogFormatKind.SetupApi:
            case LogFormatKind.FsLogix:
            case LogFormatKind.Teams:
            case LogFormatKind.WinGet:
            case LogFormatKind.DefenderLog:
            case LogFormatKind.EdgeInstaller:
            case LogFormatKind.ClickToRun:
            case LogFormatKind.MsiVerbose:
            case LogFormatKind.W3c:
            case LogFormatKind.Csv:
            case LogFormatKind.JsonLines:
            case LogFormatKind.RegistryExport:
                return true;
            default:
                return false;
        }
    }

    /// <summary>
    /// The entries of <paramref name="lines"/>. <paramref name="last"/> is the entry before them, which
    /// a first continuing line belongs to; <paramref name="reader"/> keeps a format's state (a W3C
    /// field list, a table's header) between calls.
    /// </summary>
    public static List<LogEntry> Parse(IReadOnlyList<string> lines, LogFormatGuess guess, LogLineReader reader, int firstLine, LogEntry last)
    {
        var entries = new List<LogEntry>();
        if (lines == null || guess == null) { return entries; }
        if (guess.Kind == LogFormatKind.RegistryExport) { return Registry(lines, firstLine); }
        reader ??= new LogLineReader(guess);
        for (var i = 0; i < lines.Count; i++)
        {
            var text = (lines[i] ?? "").TrimEnd('\r');
            if (text.Trim().Length == 0 && !reader.Pending) { continue; }
            var wasPending = reader.Pending;
            var line = reader.Read(text);
            if (!wasPending && reader.Pending) { reader.PendingLine = firstLine + i; }
            if (line == null) { continue; }
            var previous = entries.Count > 0 ? entries[entries.Count - 1] : last;
            if (line.Continues && previous != null)
            {
                previous.Details.Add(text);
                previous.EndLine = firstLine + i;
                if (previous.Kind == LogKind.Info && line.Level is LogLevel.Error or LogLevel.Warning) { previous.Kind = Kind(line.Level); }
                continue;
            }
            // A record written over several lines starts at its first line and ends at this one.
            var entry = Entry(line, wasPending && reader.PendingLine > 0 ? reader.PendingLine : firstLine + i);
            // Every entry names its own last line, so its proof never takes in a line it does not own.
            entry.EndLine = firstLine + i;
            entries.Add(entry);
        }
        return entries;
    }

    internal static LogEntry Entry(LogLine line, int number)
    {
        var entry = new LogEntry
        {
            Kind = Kind(line.Level),
            Message = line.Message.Length == 0 ? line.Text : line.Message,
            Component = line.Component,
            Date = line.Date,
            Time = line.Time.Length >= 8 ? line.Time.Substring(0, 8) : line.Time,
            Zone = Zone(line),
            Line = number,
            Utc = line.Instant?.UtcDateTime,
            Wall = line.Stamp.HasValue ? DateTime.SpecifyKind(line.Stamp.Value, DateTimeKind.Unspecified) : null,
        };
        if (line.RawLevel.Length > 0 && !string.Equals(line.RawLevel, entry.Word, StringComparison.OrdinalIgnoreCase)) { entry.Id = line.RawLevel; }
        return entry;
    }

    internal static LogKind Kind(LogLevel level) => level switch
    {
        LogLevel.Error => LogKind.Error,
        LogLevel.Warning => LogKind.Warning,
        LogLevel.Ok => LogKind.Ok,
        _ => LogKind.Info,
    };

    private static string Zone(LogLine line) => line.Clock switch
    {
        LogClock.Utc => "UTC",
        LogClock.Offset when line.Instant.HasValue => Offset(line.Instant.Value.Offset),
        LogClock.LocalTime => "local time",
        LogClock.LocalInferred => "local time, date from the file",
        _ => "",
    };

    private static string Offset(TimeSpan offset)
    {
        if (offset == TimeSpan.Zero) { return "UTC"; }
        var sign = offset < TimeSpan.Zero ? "-" : "+";
        var abs = offset.Duration();
        return sign + abs.Hours.ToString("00", CultureInfo.InvariantCulture) + ":" + abs.Minutes.ToString("00", CultureInfo.InvariantCulture);
    }

    /// <summary>A registry export: one entry per value (or key without values), its key as the component.</summary>
    private static List<LogEntry> Registry(IReadOnlyList<string> lines, int firstLine)
    {
        var entries = new List<LogEntry>();
        foreach (var value in RegFile.Read(lines))
        {
            string message;
            if (value.Kind.Length == 0) { message = value.Removed ? "Key removed" : "Key without values"; }
            else if (value.Removed) { message = (value.Name.Length == 0 ? "(Default)" : value.Name) + " removed"; }
            else { message = (value.Name.Length == 0 ? "(Default)" : value.Name) + " = " + value.Data + "  (" + value.Kind + ")"; }
            entries.Add(new LogEntry
            {
                Kind = value.Removed ? LogKind.Change : LogKind.Info,
                Component = value.Key,
                Message = message,
                Line = value.Line + firstLine - 1,
            });
        }
        return entries;
    }
}

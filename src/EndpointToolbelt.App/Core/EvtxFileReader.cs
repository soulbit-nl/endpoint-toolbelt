using System;
using System.Collections.Generic;
using System.Diagnostics.Eventing.Reader;
using System.IO;
using EndpointToolbelt.Platform;

namespace EndpointToolbelt.App.Core;

/// <summary>What was read from a saved event log file.</summary>
public sealed class EvtxFileResult
{
    /// <summary>The events in file order.</summary>
    public IReadOnlyList<EventText> Events { get; set; } = Array.Empty<EventText>();

    /// <summary>True when the file has more events than were read.</summary>
    public bool Truncated { get; set; }

    /// <summary>Why the file was not read; empty when it was.</summary>
    public string Refused { get; set; } = string.Empty;

    /// <summary>Events Windows could not turn into XML, counted and skipped.</summary>
    public int Unreadable { get; set; }
}

/// <summary>
/// Reads a saved event log (.evtx) in the user's own process through the Windows event log API and
/// each record's XML form only. The rendered message is never asked for: it needs the writer's
/// installed message files, which another device may not have, and the fields are the evidence.
/// </summary>
public static class EvtxFileReader
{
    /// <summary>The largest event log file read.</summary>
    public const long MaxFileBytes = 200L * 1024 * 1024;

    /// <summary>The most events read from one file.</summary>
    public const int MaxEvents = 50_000;

    private static readonly byte[] Signature = { 0x45, 0x6C, 0x66, 0x46, 0x69, 0x6C, 0x65, 0x00 };

    /// <summary>True when the bytes start with an event log file's signature.</summary>
    public static bool HasSignature(byte[] head)
    {
        if (head == null || head.Length < Signature.Length) { return false; }
        for (var i = 0; i < Signature.Length; i++)
        {
            if (head[i] != Signature[i]) { return false; }
        }
        return true;
    }

    /// <summary>Why a file of this size and with these first bytes is not read; empty when it can be.</summary>
    public static string Refusal(long length, byte[] head)
    {
        if (length > MaxFileBytes) { return "The event log is larger than " + (MaxFileBytes / (1024 * 1024)) + " MB."; }
        if (!HasSignature(head)) { return "The file is not a saved event log."; }
        return string.Empty;
    }

    /// <summary>Reads the events of a saved event log file.</summary>
    public static EvtxFileResult Read(string path)
    {
        var result = new EvtxFileResult();
        byte[] head;
        long length;
        using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            length = file.Length;
            head = new byte[Signature.Length];
            var read = file.Read(head, 0, head.Length);
            if (read < head.Length) { head = Array.Empty<byte>(); }
        }
        result.Refused = Refusal(length, head);
        if (result.Refused.Length > 0) { return result; }
        var events = new List<EventText>();
        try
        {
            using var reader = new EventLogReader(new EventLogQuery(path, PathType.FilePath));
            var attempted = 0;
            for (var record = reader.ReadEvent(); record != null; record = reader.ReadEvent())
            {
                using (record)
                {
                    // Every record counts, read or not, so a log of unreadable records ends as soon.
                    if (events.Count >= MaxEvents || ++attempted > MaxEvents * 2)
                    {
                        result.Truncated = true;
                        break;
                    }
                    EventText ev;
                    try
                    {
                        // One record's XML is bounded by the record (at most a 64 KB chunk of the file),
                        // before EventXml applies its own limit.
                        ev = EventXml.Read(record.ToXml());
                    }
                    catch (EventLogException)
                    {
                        ev = null;
                    }
                    if (ev == null) { result.Unreadable++; } else { events.Add(ev); }
                }
            }
        }
        catch (EventLogException ex)
        {
            result.Refused = "Windows could not read the event log: " + ex.Message;
        }
        catch (UnauthorizedAccessException)
        {
            result.Refused = "Windows refused access to the event log.";
        }
        result.Events = events;
        return result;
    }
}

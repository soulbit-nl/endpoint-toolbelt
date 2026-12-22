using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using EndpointToolbelt.Platform;
using EndpointToolbelt.Protocol;

namespace EndpointToolbelt.App.Core;

/// <summary>One file of a package as the package view lists it.</summary>
public sealed class PackageItem
{
    /// <summary>The file's path, with the inner package's name in front for a file inside MDMDiagnostics.zip.</summary>
    public string Path { get; set; } = string.Empty;

    public long Length { get; set; }

    /// <summary>The package refused this file (a clash, a link, a limit): it is listed, never opened.</summary>
    public bool Refused { get; set; }

    /// <summary>The recognised format, such as "Log (Intune Management Extension)" or "Event log".</summary>
    public string Format { get; set; } = string.Empty;

    /// <summary>Why the file is not read, or a note on its format; empty when there is nothing to say.</summary>
    public string Note { get; set; } = string.Empty;
}

/// <summary>What a package holds and what the four cards make of it.</summary>
public sealed class PackageInventoryResult
{
    public IReadOnlyList<PackageItem> Items { get; set; } = Array.Empty<PackageItem>();

    public IReadOnlyList<AreaCard> Cards { get; set; } = Array.Empty<AreaCard>();

    /// <summary>Notes on the package as a whole: cut listings, unreadable event logs, a package left out.</summary>
    public IReadOnlyList<string> Notes { get; set; } = Array.Empty<string>();

    /// <summary>The device diagnosis of a Toolbelt support package (its issues per app and item), or null.</summary>
    public DiagnosisAnalysis Analysis { get; set; }

    /// <summary>Why <see cref="Analysis"/> is null although the package holds the entry, or ''.</summary>
    public string AnalysisNote { get; set; } = string.Empty;
}

/// <summary>
/// Opens a Toolbelt support package or an MDM diagnostics package (a zip the user chose, in the
/// user's own process) and lists its files with their formats, then reads the evidence the four
/// cards need: dsregcmd /status, the registry exports, the Autopilot profile and the event logs of
/// device management, sign-in, Autopilot and provisioning. Event logs are written to a temporary
/// folder of their own only for the time it takes to read them.
/// </summary>
public static class PackageInventory
{
    /// <summary>The package Toolbelt's support package keeps the MDM diagnostics in.</summary>
    public const string MdmPackageName = "MDMDiagnostics.zip";

    /// <summary>The most bytes of one text file read for evidence.</summary>
    public const long MaxTextBytes = 32L * 1024 * 1024;

    // Only the event logs the cards read are unpacked; the file names MDM diagnostics gives them.
    private static readonly string[] CardLogNames =
    {
        "devicemanagement-enterprise-diagnostics-provider",
        "aad-operational",
        "moderndeployment-diagnostics-provider-autopilot",
        "provisioning-diagnostics-provider",
    };

    public static PackageInventoryResult Read(string path, Func<string, EvtxFileResult> readEventLog = null, string tempRoot = null)
    {
        using var outer = SafeZipReader.Open(path);
        return Read(outer, readEventLog ?? EvtxFileReader.Read, tempRoot);
    }

    public static PackageInventoryResult Read(SafeZipReader outer, Func<string, EvtxFileResult> readEventLog, string tempRoot = null)
    {
        if (outer == null) { throw new ArgumentNullException(nameof(outer)); }
        if (readEventLog == null) { throw new ArgumentNullException(nameof(readEventLog)); }
        var items = new List<PackageItem>();
        var notes = new List<string>();
        var parts = new List<(SafeZipReader Zip, string Prefix)> { (outer, string.Empty) };
        var gaps = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        SafeZipReader inner = null;
        try
        {
            // The MDM package is the one at the package's root, by its path: a file of that name in a folder is not it.
            var mdm = outer.Entries.FirstOrDefault(e => string.Equals(e.Path, MdmPackageName, StringComparison.OrdinalIgnoreCase) && e.Refused.Length == 0)
                ?? outer.Entries.FirstOrDefault(e => string.Equals(e.Path, MdmPackageName, StringComparison.OrdinalIgnoreCase));
            if (mdm != null)
            {
                var bytes = mdm.Refused.Length == 0 ? outer.ReadBytes(mdm) : null;
                if (bytes != null)
                {
                    try
                    {
                        inner = outer.OpenInner(bytes);
                        parts.Add((inner, MdmPackageName + "/"));
                    }
                    catch (InvalidDataException)
                    {
                        bytes = null;
                    }
                }
                if (bytes == null)
                {
                    notes.Add(MdmPackageName + " is in the package but could not be read.");
                    gaps[PackageCards.MdmGap] = MdmPackageName + " is in the package but could not be read.";
                }
            }
            var isToolbelt = outer.Find(SupportPackage.ReportEntry) != null || outer.Find("PackageIndex.txt") != null;
            var evidence = new PackageEvidence { MdmDiagnosticsLeftOut = isToolbelt && mdm == null && !outer.Truncated };
            var registry = new List<RegValue>();
            var anyRegistry = false;
            var traceOnly = false;
            var areas = new List<DatedArea>();
            DiagnosisAnalysis analysis = null;
            var analysisNote = string.Empty;
            var events = new Dictionary<string, List<EventText>>(StringComparer.OrdinalIgnoreCase);
            using var temp = new Lazy<TempFolder>(() => TempFolder.Create(tempRoot)).AsDisposable();
            foreach (var (zip, prefix) in parts)
            {
                if (zip.Truncated)
                {
                    var cut = (prefix.Length == 0 ? "The package" : prefix.TrimEnd('/')) + " has more than " + SafeZipReader.MaxEntries + " files; only the first are listed.";
                    notes.Add(cut);
                    gaps[PackageCards.PackageGap] = cut;
                }
                foreach (var entry in zip.Entries)
                {
                    var item = new PackageItem { Path = prefix + entry.Path, Length = entry.Length, Note = entry.Refused };
                    items.Add(item);
                    // Unread until its fields are: a file that is refused or damaged may still be a profile.
                    if (evidence.AutopilotProfile == null && string.Equals(entry.Name, "AutopilotDDSZTDFile.json", StringComparison.OrdinalIgnoreCase)) { evidence.AutopilotProfileUnread = true; }
                    if (prefix.Length == 0 && entry.Refused.Length == 0 && entry.Path.StartsWith(MdmPackageName + "/", StringComparison.OrdinalIgnoreCase))
                    {
                        // A folder named like the MDM package would read as a file inside it.
                        entry.Refused = "Its name clashes with a file in " + MdmPackageName + ".";
                        item.Note = entry.Refused;
                    }
                    if (entry.Refused.Length > 0)
                    {
                        item.Refused = true;
                        RefusedGap(gaps, entry);
                        // A refused copy of the MDM package leaves its evidence open: the copy that was read may not be the device's.
                        if (prefix.Length == 0 && string.Equals(entry.Name, MdmPackageName, StringComparison.OrdinalIgnoreCase))
                        {
                            Gap(gaps, PackageCards.MdmGap, MdmPackageName + ": " + entry.Refused);
                        }
                        continue;
                    }
                    if (prefix.Length == 0 && string.Equals(entry.Path, MdmPackageName, StringComparison.OrdinalIgnoreCase)) { item.Format = "Zip"; continue; }
                    var lower = entry.Name.ToLowerInvariant();
                    // A file the cards read is accounted for by its name, before its bytes say what it is.
                    var cardLog = lower.EndsWith(".evtx", StringComparison.Ordinal) && IsCardLog(lower);
                    var cardRegistry = lower.EndsWith(".reg", StringComparison.Ordinal);
                    var head = zip.ReadBytes(entry, LogFormats.HeadBytes);
                    if (head == null)
                    {
                        item.Note = "The file could not be read.";
                        SourceGap(gaps, lower, entry.Name + " could not be read.");
                        continue;
                    }
                    var guess = LogFormats.Guess(head, head.Length, entry.Name);
                    item.Format = guess.Name;
                    if (guess.Note.Length > 0) { item.Note = guess.Note; }
                    if (cardLog && guess.Kind != LogFormatKind.EventLog)
                    {
                        Gap(gaps, ChannelOf(lower, Array.Empty<EventText>()), entry.Name + " is not a readable event log.");
                        continue;
                    }
                    if (cardRegistry && guess.Kind != LogFormatKind.RegistryExport)
                    {
                        Gap(gaps, PackageCards.RegistryGap, entry.Name + " is not a readable registry export.");
                        continue;
                    }
                    if (guess.Kind == LogFormatKind.EventLog)
                    {
                        if (!IsCardLog(lower)) { continue; }
                        var named = ChannelOf(lower, Array.Empty<EventText>());
                        var file = zip.ExtractEventLog(entry, temp.Value, EvtxFileReader.MaxFileBytes);
                        if (file == null)
                        {
                            item.Note = "The event log could not be unpacked within the limits.";
                            Gap(gaps, named, entry.Name + " could not be unpacked within the limits.");
                            continue;
                        }
                        var result = readEventLog(file);
                        temp.Value.Delete(file);
                        var channel = ChannelOf(lower, result.Events);
                        // A file that holds events of several logs: each is read under its own log, and none counts as whole.
                        var channels = result.Events.Select(e => e.Channel).Where(c => c.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                        if (channels.Count > 1)
                        {
                            foreach (var c in channels) { Gap(gaps, c, entry.Name + " holds the events of " + channels.Count.ToString(CultureInfo.InvariantCulture) + " logs together."); }
                        }
                        // A file named for one log that holds another's events: both are incomplete, and each gap below names both.
                        var other = named.Length > 0 && channel.Length > 0 && !channels.Contains(named, StringComparer.OrdinalIgnoreCase) && !string.Equals(named, channel, StringComparison.OrdinalIgnoreCase) ? named : string.Empty;
                        if (other.Length > 0)
                        {
                            Gap(gaps, other, entry.Name + " is named for this log but holds events of " + channel + ".");
                            Gap(gaps, channel, entry.Name + " holds these events under the name of " + named + ".");
                        }
                        if (result.Refused.Length > 0)
                        {
                            item.Note = result.Refused;
                            Gap(gaps, channel.Length == 0 ? named : channel, entry.Name + ": " + result.Refused);
                            Gap(gaps, other, entry.Name + ": " + result.Refused);
                            if (result.Events.Count == 0) { continue; }
                        }
                        if (result.Truncated)
                        {
                            item.Note = "Only the first " + EvtxFileReader.MaxEvents + " events are read.";
                            Gap(gaps, channel, entry.Name + ": only the first " + EvtxFileReader.MaxEvents + " events are read, so newer events may be missing.");
                            Gap(gaps, other, entry.Name + ": only the first " + EvtxFileReader.MaxEvents + " events are read.");
                        }
                        if (result.Unreadable > 0)
                        {
                            notes.Add(entry.Name + ": " + TextFormat.Count(result.Unreadable, "event") + " could not be read.");
                            Gap(gaps, channel, entry.Name + ": " + TextFormat.Count(result.Unreadable, "event") + " could not be read.");
                            Gap(gaps, other, entry.Name + ": " + TextFormat.Count(result.Unreadable, "event") + " could not be read.");
                        }
                        if (channel.Length == 0) { continue; }
                        foreach (var ev in result.Events) { ev.Source = item.Path; }
                        foreach (var group in result.Events.GroupBy(e => e.Channel.Length > 0 ? e.Channel : channel, StringComparer.OrdinalIgnoreCase))
                        {
                            if (!events.TryGetValue(group.Key, out var list)) { events[group.Key] = list = new List<EventText>(); }
                            list.AddRange(group);
                        }
                        continue;
                    }
                    if (guess.Kind == LogFormatKind.RegistryExport)
                    {
                        anyRegistry = true;
                        var text = Lines(zip, entry, out var cutRegistry);
                        if (text == null)
                        {
                            Gap(gaps, PackageCards.RegistryGap, entry.Name + " could not be read.");
                            continue;
                        }
                        var values = RegFile.Read(text);
                        registry.AddRange(values);
                        var unclosed = values.Count(v => v.Unclosed);
                        if (unclosed > 0) { Gap(gaps, PackageCards.RegistryGap, entry.Name + " has " + TextFormat.Count(unclosed, "value") + " without an end, so what follows may be missing."); }
                        if (cutRegistry || values.Count >= RegFile.MaxValues)
                        {
                            Gap(gaps, PackageCards.RegistryGap, entry.Name + (values.Count >= RegFile.MaxValues ? " is read only up to " + RegFile.MaxValues + " values." : entry.Length > MaxTextBytes ? " is read only up to " + MaxTextBytes / (1024 * 1024) + " MB." : " is read only in part."));
                        }
                        continue;
                    }
                    if (lower == "dsregcmd_status.txt" && evidence.Dsreg == null)
                    {
                        var text = Lines(zip, entry, out var cut);
                        if (text == null || cut) { Gap(gaps, PackageCards.DsregGap, entry.Name + (text == null ? " could not be read." : " is read only in part.")); }
                        if (text == null) { continue; }
                        var content = text.ToList();
                        evidence.Dsreg = DsregStatus.Read(content);
                        evidence.DsregUtc = DsregStatus.CollectedUtc(content);
                        continue;
                    }
                    if (lower == "dsregcmd_status_user.txt" && evidence.DsregUser == null)
                    {
                        var text = Lines(zip, entry, out var cut);
                        if (text == null || cut) { Gap(gaps, PackageCards.DsregGap, entry.Name + (text == null ? " could not be read." : " is read only in part.")); }
                        if (text == null) { continue; }
                        evidence.DsregUser = DsregStatus.Read(text);
                        continue;
                    }
                    if (lower.EndsWith(".etl", StringComparison.Ordinal) && lower.IndexOf("autopilot", StringComparison.Ordinal) >= 0) { traceOnly = true; continue; }
                    if (prefix.Length == 0 && lower == "notadded.txt")
                    {
                        var left = (Lines(zip, entry, out _) ?? Enumerable.Empty<string>()).Count(l => l.Trim().Length > 0);
                        if (left > 0) { notes.Add("NotAdded.txt names " + TextFormat.Count(left, "line") + " about what the package could not add; open it to read why."); }
                        continue;
                    }
                    if (prefix.Length == 0 && (string.Equals(entry.Path, AnalysisEntry, StringComparison.OrdinalIgnoreCase) || string.Equals(entry.Path, UserDiagnosis.Entry, StringComparison.OrdinalIgnoreCase)))
                    {
                        if (string.Equals(entry.Path, AnalysisEntry, StringComparison.OrdinalIgnoreCase)) { (analysis, analysisNote) = ReadAnalysis(zip, entry); }
                        var pairs = JsonFlat.Pairs(string.Join("\n", Lines(zip, entry, out _) ?? Enumerable.Empty<string>()), KeepArea);
                        if (pairs == null) { notes.Add(entry.Path + " could not be read."); continue; }
                        areas.AddRange(AreasOf(pairs, entry.Path));
                        if (string.Equals(entry.Path, AnalysisEntry, StringComparison.OrdinalIgnoreCase) && pairs.TryGetValue("header.measuredUtc", out var made)
                            && DateTime.TryParse(made, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var utc)) { evidence.CapturedUtc = utc; }
                        continue;
                    }
                    if (lower == "autopilotddsztdfile.json" && evidence.AutopilotProfile == null)
                    {
                        var profile = JsonFlat.Pairs(string.Join("\n", Lines(zip, entry, out var cutProfile) ?? Enumerable.Empty<string>()));
                        evidence.AutopilotProfileUnread = cutProfile || profile == null || profile.Count == 0;
                        evidence.AutopilotProfile = profile ?? new Dictionary<string, string>();
                    }
                }
            }
            if (anyRegistry) { evidence.Registry = registry; }
            evidence.Areas = areas;
            evidence.AutopilotTraceOnly = traceOnly && !events.ContainsKey(PackageCards.AutopilotChannel);
            evidence.Events = events.ToDictionary(p => p.Key, p => (IReadOnlyList<EventText>)p.Value, StringComparer.OrdinalIgnoreCase);
            evidence.Gaps = gaps;
            return new PackageInventoryResult { Items = items, Cards = PackageCards.Evaluate(evidence), Notes = notes, Analysis = analysis, AnalysisNote = analysisNote };
        }
        finally
        {
            inner?.Dispose();
        }
    }

    /// <summary>The device diagnosis in a Toolbelt support package.</summary>
    public const string AnalysisEntry = "diagnosis/analysis.json";

    /// <summary>
    /// The device diagnosis as the package wrote it: null with the reason when it is over the size
    /// limit of the entry, not readable or of a schema this version does not read.
    /// </summary>
    internal static (DiagnosisAnalysis Analysis, string Note) ReadAnalysis(SafeZipReader zip, SafeZipEntry entry)
    {
        if (entry.Length > DiagnosisContract.MaxPackageBytes) { return (null, AnalysisEntry + " is over the size limit of the entry."); }
        try
        {
            var bytes = zip.ReadBytes(entry, DiagnosisContract.MaxPackageBytes);
            if (bytes == null || bytes.LongLength < entry.Length) { return (null, AnalysisEntry + " could not be read whole."); }
            var analysis = DiagnosisJson.Deserialize(bytes);
            if (analysis?.Header == null) { return (null, AnalysisEntry + " could not be read."); }
            if (!DiagnosisContract.SupportsSchema(analysis.Header.SchemaVersion)) { return (null, AnalysisEntry + " is of a schema this version does not read."); }
            return (analysis, string.Empty);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return (null, AnalysisEntry + " could not be read.");
        }
    }

    private static bool KeepArea(string name)
        => name == "header.measuredUtc" || name.StartsWith("areas[", StringComparison.Ordinal)
            && (name.EndsWith("].area", StringComparison.Ordinal) || name.EndsWith("].verdict", StringComparison.Ordinal)
                || name.EndsWith("].summary", StringComparison.Ordinal) || name.EndsWith("].measuredUtc", StringComparison.Ordinal));

    private static IEnumerable<DatedArea> AreasOf(Dictionary<string, string> pairs, string source)
    {
        for (var i = 0; pairs.TryGetValue("areas[" + i.ToString(CultureInfo.InvariantCulture) + "].area", out var id); i++)
        {
            var at = "areas[" + i.ToString(CultureInfo.InvariantCulture) + "].";
            yield return new DatedArea
            {
                Area = id,
                Verdict = pairs.TryGetValue(at + "verdict", out var v) ? v : string.Empty,
                Summary = pairs.TryGetValue(at + "summary", out var s) ? s : string.Empty,
                MeasuredUtc = pairs.TryGetValue(at + "measuredUtc", out var m) ? m : string.Empty,
                Source = source,
            };
        }
    }

    // Several gaps in one source are kept together.
    private static void Gap(Dictionary<string, string> gaps, string key, string reason)
    {
        if (key.Length == 0) { return; }
        gaps[key] = gaps.TryGetValue(key, out var before) ? before + " " + reason : reason;
    }

    // MDM diagnostics writes the slash of a channel as a dash in the file name, Windows itself as %4.
    private static string LogName(string lower) => lower.Replace("%4", "-");

    private static bool IsCardLog(string lower)
    {
        var name = LogName(lower);
        return CardLogNames.Any(n => name.IndexOf(n, StringComparison.Ordinal) >= 0);
    }

    // The channel the events name; for an empty log, the channel its file name stands for.
    private static string ChannelOf(string lowerName, IReadOnlyList<EventText> events)
    {
        var named = events.Select(e => e.Channel).FirstOrDefault(c => c.Length > 0);
        if (named != null) { return named; }
        lowerName = LogName(lowerName);
        if (lowerName.Contains("devicemanagement-enterprise-diagnostics-provider") && lowerName.Contains("admin")) { return PackageCards.AdminChannel; }
        if (lowerName.Contains("devicemanagement-enterprise-diagnostics-provider") && lowerName.Contains("sync")) { return PackageCards.SyncChannel; }
        if (lowerName.Contains("aad-operational")) { return PackageCards.AadChannel; }
        if (lowerName.Contains("moderndeployment-diagnostics-provider-autopilot")) { return PackageCards.AutopilotChannel; }
        if (lowerName.Contains("provisioning-diagnostics-provider")) { return PackageCards.ProvisioningChannel; }
        return string.Empty;
    }

    // A refused file the cards read from leaves its source incomplete.
    private static void RefusedGap(Dictionary<string, string> gaps, SafeZipEntry entry)
        => SourceGap(gaps, entry.Name.ToLowerInvariant(), entry.Name + ": " + entry.Refused);

    private static void SourceGap(Dictionary<string, string> gaps, string lower, string reason)
    {
        if (IsCardLog(lower)) { Gap(gaps, ChannelOf(lower, Array.Empty<EventText>()), reason); }
        else if (lower.EndsWith(".reg", StringComparison.Ordinal)) { Gap(gaps, PackageCards.RegistryGap, reason); }
        else if (lower.StartsWith("dsregcmd_status", StringComparison.Ordinal)) { Gap(gaps, PackageCards.DsregGap, reason); }
    }

    // The lines of a text file, or null when it could not be read; cut says fewer bytes were read than the file has.
    private static IEnumerable<string> Lines(SafeZipReader zip, SafeZipEntry entry, out bool cut)
    {
        var bytes = zip.ReadBytes(entry, MaxTextBytes);
        cut = bytes != null && bytes.LongLength < entry.Length;
        if (bytes == null) { return null; }
        return LogFormats.Decode(bytes, bytes.Length).Split('\n').Select(l => l.TrimEnd('\r'));
    }
}

internal static class LazyDisposable
{
    /// <summary>Disposes a lazily created value only when it was created.</summary>
    internal static Holder<T> AsDisposable<T>(this Lazy<T> lazy) where T : IDisposable => new(lazy);

    internal sealed class Holder<T> : IDisposable where T : IDisposable
    {
        private readonly Lazy<T> _lazy;

        internal Holder(Lazy<T> lazy)
        {
            _lazy = lazy;
        }

        internal T Value => _lazy.Value;

        public void Dispose()
        {
            if (_lazy.IsValueCreated) { _lazy.Value.Dispose(); }
        }
    }
}

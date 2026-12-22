using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using EndpointToolbelt.Protocol;

namespace EndpointToolbelt.App.Core;

/// <summary>Finishing the support package in the user's context and other files for Downloads.</summary>
public static class SupportPackage
{
    public const string ReportEntry = "HealthReport.txt";

    /// <summary>
    /// What the window says about a saved package: partial, with a warning, when the service left parts out
    /// (its exit code) or the window could not add one of its own; complete otherwise.
    /// </summary>
    public static (string Status, Tone Tone, string Title, FindingSeverity Severity) Shown(bool serviceLeftPartsOut, IReadOnlyCollection<string> notAdded)
        => serviceLeftPartsOut || notAdded is { Count: > 0 }
            ? ("Support package saved to your Downloads folder, but parts are missing. See the details.", Tone.Warning, "Support package saved, but parts are missing", FindingSeverity.Warning)
            : ("Support package saved to your Downloads folder.", Tone.Success, "Support package saved to your Downloads folder", FindingSeverity.Ok);

    /// <summary>The entry that names what the window could not add to the package; only there when something is missing.</summary>
    public const string NotAddedEntry = "NotAdded.txt";
    public const string HistoryEntry = "history.log";
    public const string DsregEntry = "dsregcmd_status_user.txt";

    /// <summary>
    /// Saves the package the service delivered to Downloads as Toolbelt_yyyyMMdd.zip (the date year
    /// first, in the user's clock; Toolbelt_yyyyMMdd-1.zip, -2 when that name exists). The user's own
    /// files are added: the device report,
    /// the action history, their own dsregcmd view and the user diagnosis (diagnosis/user.json, when
    /// <paramref name="userDiagnosis"/> is given; when building or serializing it fails, the package is
    /// saved without it and the entry is named in the list of what was not added). Short name on purpose: the MDM diagnostics
    /// inside hold long file names. Returns the path and the extra files that could not be added.
    /// </summary>
    /// <remarks>
    /// The new zip is written beside its final name and streamed entry by entry, never rewritten
    /// in place (which would hold the whole package in memory and leave a broken file behind on a
    /// failure). The received file is deleted only once the new one is complete; when saving
    /// fails, it stays where it is and the exception says so.
    /// <para>
    /// For a reader without tools the package also gets Diagnosis.html, a page of the device's
    /// diagnosis (the service's diagnosis/analysis.json) and the user's, and the device report in
    /// the package ends with the same in short. Both are written when the package holds either
    /// diagnosis; when the device's cannot be used (absent, over the size limit of an entry, not
    /// readable or of a schema this version does not know), they show the user's alone and say so.
    /// They never cost the package: what cannot be built is left out and named among what was not
    /// added, and the report on disk is never changed.
    /// </para>
    /// </remarks>
    /// <param name="reportFile">A device report on disk to add; only used when <paramref name="reportText"/> is null.</param>
    /// <param name="reportText">The device report built for this package. The window hands the new report over directly, so a
    /// report file that could not be written again (or one left from an earlier day) never travels with a new package.</param>
    public static (string Path, List<string> NotAdded) Save(ReceivedFile file, string downloads, DateTime localNow,
        string reportFile, string historyFile, string[] dsregLines, string userName, string computerName, Func<DiagnosisAnalysis> userDiagnosis = null,
        string reportText = null)
    {
        var notAdded = new List<string>();
        var ours = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ReportEntry, HistoryEntry, DsregEntry, UserDiagnosis.Entry, DiagnosisPage.Entry, NotAddedEntry };
        string destination = null, partial = null;
        try
        {
            Directory.CreateDirectory(downloads);
            // Short: Windows extracts a zip into a folder of its own name, and the MDM diagnostics inside have long names.
            // The day alone; a second package that day gets -1, a third -2.
            var day = "Toolbelt_" + localNow.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
            destination = Path.Combine(downloads, day + ".zip");
            for (var n = 1; File.Exists(destination) || Directory.Exists(destination); n++)
            {
                destination = Path.Combine(downloads, day + "-" + n.ToString(CultureInfo.InvariantCulture) + ".zip");
            }
            partial = destination + ".partial";
            using (var source = ZipFile.OpenRead(file.Path))
            using (var output = new FileStream(partial, FileMode.Create, FileAccess.Write, FileShare.None))
            using (var zip = new ZipArchive(output, ZipArchiveMode.Create))
            {
                // The two diagnoses, read and built once: the user's is the object user.json is written from.
                var (device, deviceNote, deviceEntry) = DeviceDiagnosis(source);
                var (user, userJson) = BuildUserDiagnosis(userDiagnosis);
                var readable = deviceEntry || user != null;
                foreach (var entry in source.Entries)
                {
                    // The user's own files are added below; a same-named entry is not copied twice.
                    if (ours.Contains(entry.FullName)) { continue; }
                    // Entries stored without compression (already compressed, such as the MDM
                    // diagnostics zip) are not compressed again.
                    var level = entry.CompressedLength >= entry.Length ? CompressionLevel.NoCompression : CompressionLevel.Optimal;
                    var copy = zip.CreateEntry(entry.FullName, level);
                    copy.LastWriteTime = entry.LastWriteTime;
                    using var from = entry.Open();
                    using var to = copy.Open();
                    from.CopyTo(to);
                }
                // The device report in the package ends with the diagnosis in short; the file on disk stays as it is.
                string section = null;
                var hasReport = reportText != null || (!string.IsNullOrEmpty(reportFile) && File.Exists(reportFile));
                if (readable && hasReport)
                {
                    section = Built(() => DiagnosisPage.Text(device, user, null, deviceNote));
                    if (section == null) { notAdded.Add(ReportSectionName); }
                }
                if (reportText != null) { AddText(zip, ReportEntry, reportText + (string.IsNullOrEmpty(section) ? "" : "\r\n" + section)); }
                else if (hasReport) { AddFile(zip, reportFile, ReportEntry, notAdded, section); }
                // A package without the device report says so, in the package and on screen.
                else { notAdded.Add(ReportEntry); }
                AddFile(zip, historyFile, HistoryEntry, notAdded);
                if (dsregLines != null && dsregLines.Length > 0)
                {
                    var header = string.Format(CultureInfo.InvariantCulture, "Collected by " + ProductInfo.DisplayName + " in the context of {0} on {1} at {2}.",
                        userName, computerName, new DateTimeOffset(localNow).ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture));
                    AddText(zip, DsregEntry, header + "\r\n" + string.Join("\r\n", dsregLines));
                }
                if (userDiagnosis != null)
                {
                    // Built and serialized before its entry exists: a failure leaves it out, never the package.
                    if (userJson == null) { notAdded.Add(UserDiagnosis.Entry); }
                    else
                    {
                        // Compressed with Deflate like every other entry; far below the size limit of an entry, so never ZIP64.
                        using var stream = zip.CreateEntry(UserDiagnosis.Entry, CompressionLevel.Optimal).Open();
                        stream.Write(userJson, 0, userJson.Length);
                    }
                }
                if (readable)
                {
                    // The page is built in full before its entry exists: a failure leaves it out, never the package.
                    var page = Built(() => DiagnosisPage.Html(device, user, user?.Header?.ProductVersion ?? device?.Header?.ProductVersion ?? "", null, deviceNote));
                    if (page == null) { notAdded.Add(DiagnosisPage.Entry); }
                    else { AddText(zip, DiagnosisPage.Entry, page); }
                }
                // What could not be added, named inside the package too, so whoever opens it knows what is missing.
                if (notAdded.Count > 0)
                {
                    AddText(zip, NotAddedEntry, "Not added to this support package by " + ProductInfo.DisplayName + ":\r\n"
                        + string.Join("\r\n", notAdded.Select(n => "- " + n)) + "\r\n");
                }
            }
            File.Move(partial, destination);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or OutOfMemoryException)
        {
            if (partial != null) { TryDelete(partial); }
            throw new PackageSaveException(file.Path, ex);
        }
        TryDelete(file.Path);
        return (destination, notAdded);
    }

    /// <summary>The name in the list of what was not added when the report's diagnosis section could not be built.</summary>
    public const string ReportSectionName = "the Diagnosis section of " + ReportEntry;

    /// <summary>
    /// The user diagnosis and its JSON; both null when it could not be built or is over the package
    /// limit, so the page never shows what user.json does not hold.
    /// </summary>
    private static (DiagnosisAnalysis Analysis, byte[] Json) BuildUserDiagnosis(Func<DiagnosisAnalysis> build)
    {
        if (build == null) { return (null, null); }
        try
        {
            var analysis = build();
            return analysis == null ? (null, null) : (analysis, UserDiagnosis.Serialize(analysis));
        }
        catch (Exception)
        {
            return (null, null);
        }
    }

    /// <summary>
    /// The service's diagnosis/analysis.json from the received package: null with the reason when it
    /// is absent, over the size limit of an entry (by its stated length or by what it holds), not
    /// readable or of a schema this version does not know. <c>Present</c> says the entry was there.
    /// </summary>
    internal static (DiagnosisAnalysis Analysis, string Note, bool Present) DeviceDiagnosis(ZipArchive source)
    {
        try
        {
            var entry = source.GetEntry(DiagnosisPage.DeviceEntry);
            if (entry == null) { return (null, "not in the package", false); }
            if (entry.Length > DiagnosisContract.MaxPackageBytes) { return (null, "over the size limit of an entry", true); }
            var buffer = new byte[(int)entry.Length];
            var read = 0;
            using (var from = entry.Open())
            {
                // At most the stated length; a stream that holds more than it said is refused.
                while (read < buffer.Length)
                {
                    var n = from.Read(buffer, read, buffer.Length - read);
                    if (n <= 0) { break; }
                    read += n;
                }
                if (read == buffer.Length && from.ReadByte() >= 0) { return (null, "over the size limit of an entry", true); }
            }
            if (read < buffer.Length) { Array.Resize(ref buffer, read); }
            var analysis = DiagnosisJson.Deserialize(buffer);
            if (analysis?.Header == null) { return (null, "not readable", true); }
            if (!DiagnosisContract.SupportsSchema(analysis.Header.SchemaVersion)) { return (null, "of a schema this version does not read", true); }
            return (analysis, null, true);
        }
        catch (Exception)
        {
            return (null, "not readable", true);
        }
    }

    /// <summary>A text built in full, or null when building it failed.</summary>
    private static string Built(Func<string> build)
    {
        try { return build(); }
        catch (Exception) { return null; }
    }

    /// <summary>
    /// The log of a run that failed or ended with warnings, for support:
    /// EndpointToolbelt_&lt;Action&gt;_&lt;run ID&gt;.log in Downloads, with a header that says
    /// which run it is, then the result cards and the timeline. Every run gets a file of its own, so
    /// a second run of the same action no longer replaces the first; only the same run written
    /// again replaces its own file. A run without an ID is named by its time instead (with _1, _2
    /// when that name exists).
    /// </summary>
    public static string SaveRunLog(RunLogHeader header, IEnumerable<string> lines, IEnumerable<ResultCard> cards, string downloads)
    {
        Directory.CreateDirectory(downloads);
        var stem = "EndpointToolbelt_" + RunLogStore.ActionPart(header) + "_";
        var id = RunLogStore.IdPart(header.RunId);
        var path = id.Length > 0
            ? Path.Combine(downloads, stem + id + ".log")
            : UserFiles.FreeName(downloads, stem + RunLogStore.TimePart(header.StartUtc ?? header.NowUtc), ".log");
        WriteRunLog(header, lines, cards, path);
        return path;
    }

    /// <summary>
    /// A run log (header, result cards, timeline) at <paramref name="path"/>: the Downloads copy,
    /// or last-run.log that "Open full log" shows.
    /// </summary>
    public static void WriteRunLog(RunLogHeader header, IEnumerable<string> lines, IEnumerable<ResultCard> cards, string path)
    {
        var text = new StringBuilder();
        foreach (var line in header.Lines()) { text.AppendLine(line); }
        text.AppendLine();
        text.AppendLine("----- RESULT -----");
        foreach (var card in cards)
        {
            // A part's heading ("== Last 3 days =="), read back by the run history.
            if (!string.IsNullOrWhiteSpace(card.Section)) { text.AppendLine(ReportCheck.SectionLine(card.Section)); }
            text.AppendLine("[" + card.Word + "] " + card.Title);
            if (!string.IsNullOrEmpty(card.Detail)) { text.AppendLine("  " + card.Detail.Replace("\r\n", "\n").Replace("\n", Environment.NewLine + "  ")); }
            if (!string.IsNullOrEmpty(card.NextStep)) { text.AppendLine("  Next step: " + card.NextStep); }
            if (!string.IsNullOrEmpty(card.Support)) { text.AppendLine("  For IT support: " + card.Support); }
        }
        text.AppendLine();
        text.AppendLine("----- TECHNICAL LOG (times in " + header.ZoneLabelAt(header.StartUtc ?? header.NowUtc) + ") -----");
        foreach (var line in lines) { text.AppendLine(line); }
        // Written beside its name and then swapped in, so a failed write never leaves half a log
        // where the previous one was.
        // A temporary name of its own per write, removed again when the write fails.
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, text.ToString(), new UTF8Encoding(true));
            // A short hold by another program (a scan right after the write) is waited out.
            FileSwap.Into(temp, path);
        }
        catch
        {
            TryDelete(temp);
            throw;
        }
    }

    /// <param name="append">Text added after the file's own content in the entry only (UTF-8, after a blank line); null adds nothing.</param>
    private static void AddFile(ZipArchive zip, string path, string entryName, List<string> notAdded, string append = null)
    {
        if (string.IsNullOrEmpty(path) || !File.Exists(path)) { return; }
        byte[] content;
        try
        {
            // Read first: a file that cannot be read is left out; a write error ends the save.
            content = File.ReadAllBytes(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            notAdded.Add(entryName);
            return;
        }
        using var stream = zip.CreateEntry(entryName, CompressionLevel.Optimal).Open();
        stream.Write(content, 0, content.Length);
        if (!string.IsNullOrEmpty(append))
        {
            var extra = new UTF8Encoding(false).GetBytes("\r\n" + append);
            stream.Write(extra, 0, extra.Length);
        }
    }

    private static void AddText(ZipArchive zip, string entryName, string text)
    {
        using var writer = new StreamWriter(zip.CreateEntry(entryName, CompressionLevel.Optimal).Open(), new UTF8Encoding(true));
        writer.Write(text);
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}

/// <summary>The header of a run log: what support needs to place the run.</summary>
public sealed class RunLogHeader
{
    public RunOutcome Outcome { get; set; }

    /// <summary>The run's result is the calm line of the status (the app diagnosis when no app asks the user for a step).</summary>
    public bool Calm { get; set; }

    /// <summary>A check that ran in the app itself (no service run): its name, local run ID and times.</summary>
    public LocalRun Check { get; set; }

    public string AppVersion { get; set; } = "";
    public string DeviceName { get; set; } = "";

    /// <summary>The signed-in user as DOMAIN\user.</summary>
    public string User { get; set; } = "";

    public TimeZoneInfo Zone { get; set; } = TimeZoneInfo.Local;

    /// <summary>The moment of this snapshot (UTC): when the header was written or copied.</summary>
    public DateTime NowUtc { get; set; } = DateTime.UtcNow;

    /// <summary>The name of what ran when it was not a service run and has no <see cref="Check"/> run.</summary>
    public string ActionName { get; set; } = "";

    /// <summary>The run's ID: the service's, or the app's own <c>local-</c> ID for a check in the app; null when there is none.</summary>
    public string RunId
    {
        get
        {
            var id = Outcome != null ? Outcome.RunId : Check?.RunId;
            return string.IsNullOrEmpty(id) ? null : id;
        }
    }

    /// <summary>The name of what ran, in words.</summary>
    public string Name => Outcome != null ? ActionText.Name(Outcome.Action) : (Check?.Name is { Length: > 0 } local ? local : ActionName);

    /// <summary>
    /// The run is still going at <see cref="NowUtc"/>: a service run the app is following, or a
    /// check in the app without its end.
    /// </summary>
    public bool Running => Outcome != null ? Outcome.InProgress : Check != null && !Check.EndedUtc.HasValue;

    /// <summary>
    /// The confirmed end: a service run's summary record, or the end of a check in the app
    /// that the app saw itself. Null while the run goes on, and for a run that stopped without its
    /// summary (crashed, interrupted, stopped at the time limit): its end is not confirmed, so the
    /// header says when it was captured instead. A summary without a time of its own takes the
    /// newest record time before it.
    /// </summary>
    public DateTime? EndedUtc
    {
        get
        {
            if (Running) { return null; }
            if (Outcome == null) { return Check?.EndedUtc; }
            var records = Outcome.Records;
            var at = -1;
            for (var i = records.Count - 1; i >= 0; i--)
            {
                if (records[i]?.Type == "summary") { at = i; break; }
            }
            if (at < 0) { return null; }
            for (var i = at; i >= 0; i--)
            {
                if (records[i]?.Utc is { } utc) { return utc; }
            }
            return null;
        }
    }

    public IEnumerable<string> Lines()
    {
        var outcome = Outcome;
        yield return string.Format(CultureInfo.InvariantCulture, "===== {0} {1} - RUN LOG =====", ProductInfo.DisplayName.ToUpperInvariant(), AppVersion);
        yield return "Device    : " + DeviceName;
        yield return "User      : " + User;
        yield return "Time zone : " + ZoneLabelAt(NowUtc) + ", now";
        if (outcome == null)
        {
            // A check that ran in the app itself: its own local run ID, no result codes or engine times.
            yield return "Action    : " + Name;
            yield return "Run ID    : " + (RunId ?? "none");
            // The outcome in words of a tool that ran in the app (Start requested, Reset requested), for Recent runs.
            if (!string.IsNullOrEmpty(Check?.Outcome)) { yield return "Outcome   : " + Check.Outcome; }
        }
        else
        {
            yield return string.Format(CultureInfo.InvariantCulture, "Action    : {0} ({1})", ActionText.Name(outcome.Action), outcome.Action);
            yield return "Run ID    : " + (RunId ?? "none");
            // A run that goes on has no result yet (its result code is only a default until then).
            yield return outcome.InProgress
                ? "Result    : still running (no result yet)"
                : string.Format(CultureInfo.InvariantCulture, "Result    : {0} (service result {1})", outcome.Result, (int)outcome.Result);
            yield return "Exit code : " + (outcome.ExitCode.HasValue && !outcome.InProgress ? RunWords.Code(outcome.ExitCode.Value) : "none");
            // A result the status shows as a calm line (no step for the user): Recent runs says so instead of a card's word.
            if (Calm) { yield return "Outcome   : " + ToolRuns.CalmOutcome; }
        }
        yield return "Started   : " + (StartUtc.HasValue ? Moment(StartUtc.Value) : "unknown");
        // "Ended" only with a confirmed end; otherwise the moment this log or copy was made.
        var ended = EndedUtc;
        yield return ended.HasValue ? "Ended     : " + Moment(ended.Value) : "Captured at : " + Moment(NowUtc);
    }

    /// <summary>When the run started: as the app or the service knew it, else its first record's time.</summary>
    public DateTime? StartUtc => Outcome == null ? Check?.StartedUtc : Outcome.StartedUtc ?? Outcome.Records.FirstOrDefault(r => r?.Utc != null)?.Utc;

    /// <summary>
    /// When the run ran, in one line in local time: its date with its start and end, that it still runs, or
    /// that its end is not known (also for a run the app lost sight of: <paramref name="lost"/>). Empty
    /// for an ended run without a start.
    /// </summary>
    public string TimesText(bool lost = false)
    {
        var running = Running && !lost;
        if (StartUtc is not { } started) { return running ? "Still running; its start is not known" : Running ? "The times of this run are not known" : ""; }
        string Local(DateTime utc, string format)
            => TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), Zone).ToString(format, CultureInfo.InvariantCulture);
        const string Day = "yyyy-MM-dd", Clock = "HH:mm";
        var from = Local(started, Day);
        if (EndedUtc is not { } ended)
        {
            return "Run started " + from + " " + Local(started, Clock) + (running ? ", still running" : "; its end is not known");
        }
        var to = Local(ended, Day);
        return to == from
            ? "Run of " + from + ", " + Local(started, Clock) + " to " + Local(ended, Clock)
            : "Run of " + from + " " + Local(started, Clock) + " to " + to + " " + Local(ended, Clock);
    }

    /// <summary>The time zone's label at a moment; the zone's ID when the moment cannot be placed in it.</summary>
    public string ZoneLabelAt(DateTime utc)
    {
        try { return TimeText.ZoneLabel(Zone, utc); }
        catch (ArgumentException) { return Zone.Id; }
    }

    /// <summary>A moment in the user's time to the minute with its offset ("2026-10-15 14:04 UTC+02:00"); in UTC when the calendar cannot hold it there.</summary>
    public string ShortMoment(DateTime utc)
    {
        utc = DateTime.SpecifyKind(utc, DateTimeKind.Utc);
        try
        {
            var offset = Zone.GetUtcOffset(utc);
            return new DateTimeOffset(utc).ToOffset(offset).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) + " UTC" + TimeText.Offset(offset);
        }
        catch (ArgumentException)
        {
            return utc.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) + " UTC";
        }
    }

    /// <summary>A moment in the user's time with its offset, and in UTC; one the calendar cannot hold there is shown in UTC only.</summary>
    private string Moment(DateTime utc)
    {
        utc = DateTime.SpecifyKind(utc, DateTimeKind.Utc);
        var inUtc = utc.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + " UTC";
        try
        {
            var local = new DateTimeOffset(utc).ToOffset(Zone.GetUtcOffset(utc));
            return local.ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture) + " (" + inUtc + ")";
        }
        catch (ArgumentException)
        {
            return inUtc;
        }
    }
}

/// <summary>The package could not be saved to Downloads; the received file is still at <see cref="ReceivedPath"/>.</summary>
public sealed class PackageSaveException : Exception
{
    public PackageSaveException(string receivedPath, Exception inner) : base(inner.Message, inner) => ReceivedPath = receivedPath;
    public string ReceivedPath { get; }
}

/// <summary>The app's own per-user settings: window placement and what was already shown.</summary>
[DataContract]
public sealed class AppSettings
{
    [DataMember] public double? Left { get; set; }
    [DataMember] public double? Top { get; set; }
    [DataMember] public double? Width { get; set; }
    [DataMember] public double? Height { get; set; }

    /// <summary>
    /// True when the user sized the window's height; otherwise the window opens as tall as
    /// its content and <see cref="Height"/> is not used.
    /// </summary>
    [DataMember] public bool HeightChosen { get; set; }

    /// <summary>The run whose result was last shown, so a result is shown once after a reopen.</summary>
    [DataMember] public string LastShownRunId { get; set; }

    /// <summary>
    /// The runs whose end the app took note of (recorded in the run history or shown), newest last,
    /// so a reopened app offers only the results it has not seen. At most <see cref="SeenRunsKept"/>.
    /// </summary>
    [DataMember] public List<string> SeenRunIds { get; set; }

    public const int SeenRunsKept = 30;

    /// <summary>Notes a run as seen; false when it already was.</summary>
    public bool See(string runId)
    {
        if (string.IsNullOrEmpty(runId)) { return false; }
        SeenRunIds ??= new List<string>();
        if (SeenRunIds.Contains(runId)) { return false; }
        SeenRunIds.Add(runId);
        while (SeenRunIds.Count > SeenRunsKept) { SeenRunIds.RemoveAt(0); }
        return true;
    }

    /// <summary>The app took note of this run's end already.</summary>
    public bool Saw(string runId) => !string.IsNullOrEmpty(runId) && (runId == LastShownRunId || (SeenRunIds?.Contains(runId) ?? false));

    /// <summary>When the app last read the version feed (UTC), so it looks at most once a day.</summary>
    [DataMember] public DateTime? UpdateCheckedUtc { get; set; }

    /// <summary>The newest version the feed named at that time; checked again before it is shown.</summary>
    [DataMember] public UpdateOffer UpdateOffer { get; set; }

    /// <summary>The user's own choice for the version check (About's check box); null: the device's value decides.</summary>
    [DataMember] public bool? UpdateCheckOn { get; set; }

    /// <summary>The version the start-up notice was last shown for, so it shows once per version.</summary>
    [DataMember] public string UpdateNoticeShownFor { get; set; }

    public static AppSettings Load(string path = null)
    {
        try
        {
            using var stream = File.OpenRead(path ?? UserFiles.SettingsFile());
            var settings = (AppSettings)new DataContractJsonSerializer(typeof(AppSettings)).ReadObject(stream) ?? new AppSettings();
            // A placement that is not a real number is dropped; the window then opens at its default.
            if (!IsFinite(settings.Left) || !IsFinite(settings.Top) || !IsFinite(settings.Width) || !IsFinite(settings.Height))
            {
                settings.Left = settings.Top = settings.Width = settings.Height = null;
            }
            return settings;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SerializationException)
        {
            return new AppSettings();
        }
    }

    private static bool IsFinite(double? value) => value == null || !(double.IsNaN(value.Value) || double.IsInfinity(value.Value));

    public void Save(string path = null)
    {
        try
        {
            // Written beside the file and then swapped in, so a crash never leaves half a file.
            path ??= UserFiles.SettingsFile();
            var temp = path + ".tmp";
            using (var stream = File.Create(temp))
            {
                new DataContractJsonSerializer(typeof(AppSettings)).WriteObject(stream, this);
            }
            if (File.Exists(path)) { File.Replace(temp, path, null); } else { File.Move(temp, path); }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Settings are a convenience.
        }
    }
}

/// <summary>Placement of a window inside the work area of a screen.</summary>
public static class WindowPlacement
{
    /// <summary>
    /// Clamps a window (left, top, width, height) to a work area, so it never opens or grows
    /// partly off screen or under the taskbar (for example on a 1366x768 display).
    /// </summary>
    public static (double Left, double Top, double Width, double Height) Clamp(double left, double top, double width, double height,
        double areaLeft, double areaTop, double areaWidth, double areaHeight, double minWidth, double minHeight)
    {
        // A value that is not a real number puts the window at the work area's corner.
        if (!IsReal(left)) { left = areaLeft; }
        if (!IsReal(top)) { top = areaTop; }
        if (!IsReal(width)) { width = minWidth; }
        if (!IsReal(height)) { height = minHeight; }
        width = Math.Max(Math.Min(width, areaWidth), Math.Min(minWidth, areaWidth));
        height = Math.Max(Math.Min(height, areaHeight), Math.Min(minHeight, areaHeight));
        if (left + width > areaLeft + areaWidth) { left = areaLeft + areaWidth - width; }
        if (top + height > areaTop + areaHeight) { top = areaTop + areaHeight - height; }
        if (left < areaLeft) { left = areaLeft; }
        if (top < areaTop) { top = areaTop; }
        return (left, top, width, height);
    }

    /// <summary>
    /// The window after its screen changed while it was open (the resolution, the display scale or
    /// the work area, as a remote desktop whose client window is resized does): the size the user gave
    /// it (<paramref name="wantedWidth"/>, <paramref name="wantedHeight"/>) where that still fits, else
    /// shrunk to the work area, and grown back to it when the screen grows again; its position kept, then
    /// moved inside the work area, so it is never partly off-screen or under the taskbar. All values in
    /// the window's own units (device-independent pixels at the new scale).
    /// </summary>
    public static (double Left, double Top, double Width, double Height) Refit(double left, double top, double wantedWidth, double wantedHeight,
        double areaLeft, double areaTop, double areaWidth, double areaHeight, double minWidth, double minHeight)
        => Clamp(left, top, wantedWidth, wantedHeight, areaLeft, areaTop, areaWidth, areaHeight, minWidth, minHeight);

    /// <summary>
    /// A work area in physical pixels (left, top, right, bottom) in the window's own units at a
    /// display scale (1.25 for 125 %): 1920 x 1040 pixels at 125 % are 1536 x 832.
    /// </summary>
    public static (double Left, double Top, double Width, double Height) Logical(int left, int top, int right, int bottom, double scale)
    {
        if (!IsReal(scale) || scale <= 0) { scale = 1; }
        return (left / scale, top / scale, (right - left) / scale, (bottom - top) / scale);
    }

    private static bool IsReal(double value) => !(double.IsNaN(value) || double.IsInfinity(value));
}

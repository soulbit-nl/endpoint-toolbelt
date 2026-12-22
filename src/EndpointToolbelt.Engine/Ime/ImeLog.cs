using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using EndpointToolbelt.Platform;

namespace EndpointToolbelt.Engine.Ime;

/// <summary>A compiled app rule of the pattern table.</summary>
public sealed class ImeAppRule
{
    public string Id { get; set; }
    public string Phase { get; set; }
    public string Result { get; set; }
    public Regex Regex { get; set; }
}

/// <summary>The pattern table as the engine uses it.</summary>
/// <summary>One IME check-in rule of the pattern table.</summary>
public sealed class ImeCheckInRule
{
    public string Id { get; set; }
    public string Kind { get; set; }
    public string Error { get; set; } = "";
    public Regex Regex { get; set; }
}

public sealed class ImeAppRules
{
    public int Version { get; set; }
    public IReadOnlyList<string> AppWorkloadFiles { get; set; }
    public IReadOnlyList<ImeAppRule> AppRules { get; set; }
    public int CheckInRuleCount { get; set; }

    /// <summary>The log files the check-in rules read (wildcards).</summary>
    public IReadOnlyList<string> CheckInFiles { get; set; } = Array.Empty<string>();

    /// <summary>The check-in rules, in table order: Kind "success", "failure", "start", "recovered", "attempt" or "ignored", the Error a failure gives without a code group.</summary>
    public IReadOnlyList<ImeCheckInRule> CheckInRules { get; set; } = Array.Empty<ImeCheckInRule>();

    /// <summary>The agent log files the detection rules read (wildcards).</summary>
    public IReadOnlyList<string> DetectionFiles { get; set; } = Array.Empty<string>();

    /// <summary>The detection-script rules, in table order: Kind "refusal" (with its reason in Error), "script", "begin", "bitness", "exit", "output" or "error".</summary>
    public IReadOnlyList<ImeCheckInRule> DetectionRules { get; set; } = Array.Empty<ImeCheckInRule>();

    /// <summary>The app log files that say which script of an app was saved for the next run (wildcards).</summary>
    public IReadOnlyList<string> ScriptKindFiles { get; set; } = Array.Empty<string>();

    /// <summary>The rules for those lines: Kind "requirement" or "detection", groups app and rev.</summary>
    public IReadOnlyList<ImeCheckInRule> ScriptKindRules { get; set; } = Array.Empty<ImeCheckInRule>();

    /// <summary>The IME logs that hold its Win32 app check-ins with their policy lists (wildcards).</summary>
    public IReadOnlyList<string> AssignmentFiles { get; set; } = Array.Empty<string>();

    /// <summary>The rules that tie a policy list to its scope, in table order: Kind "policies", "session", "required" or "available".</summary>
    public IReadOnlyList<ImeCheckInRule> AssignmentRules { get; set; } = Array.Empty<ImeCheckInRule>();
}

/// <summary>
/// The newest run of one app's detection script, from the IME's agent log: only these facts,
/// never the script, its output or a path beyond the app ID and revision in its file name.
/// </summary>
public sealed class ImeDetectionRun
{
    public string AppId { get; set; }
    public int Revision { get; set; } = -1;
    public DateTime Utc { get; set; }

    /// <summary>True: run as a 32-bit process on 64-bit Windows; false: 64-bit; null: not recorded.</summary>
    public bool? Ran32Bit { get; set; }

    /// <summary>The script's exit code; null when the log has none.</summary>
    public int? ExitCode { get; set; }

    /// <summary>The characters the script wrote to its output; null when the log has none.</summary>
    public int? OutputLength { get; set; }

    /// <summary>The script wrote something: more than a line break (two characters); null when unknown.</summary>
    public bool? Output => OutputLength is int length ? length > 2 : null;

    /// <summary>The characters the script wrote to standard error; null when the log has none.</summary>
    public int? ErrorLength { get; set; }

    /// <summary>The script wrote an error: more than a line break (two characters); null when unknown.</summary>
    public bool? Error => ErrorLength is int length ? length > 2 : null;

    /// <summary>
    /// Why Windows PowerShell refused to run the script, from its error: "unsigned" (the script is not
    /// signed and a policy allows only signed scripts), "disabled" (running scripts is disabled),
    /// "language" (the script ran in ConstrainedLanguage mode) or "policy"
    /// (another security refusal); "" when it was not refused. Only the reason, never the text.
    /// </summary>
    public string Refusal { get; set; } = "";

    /// <summary>The script never ran: PowerShell refused it, so its exit code says nothing about the app.</summary>
    public bool Refused => !string.IsNullOrEmpty(Refusal);

    /// <summary>
    /// The run says "not there": a non-zero exit code or no output (Intune needs both exit 0 and
    /// output). A refused run says nothing about the app, though Intune counts it as not detected.
    /// </summary>
    public bool NotPresent => !Refused && !MayBeRequirement && ((ExitCode is int code && code != 0) || Output == false);

    public const string DetectionKind = "detection";
    public const string RequirementKind = "requirement";

    /// <summary>
    /// Which script ran from the file: "detection" or "requirement" when the IME's app log says so
    /// (it saves the script before each run), '' when the app log no longer covers the run.
    /// </summary>
    public string Kind { get; set; } = "";

    /// <summary>
    /// The app also has a requirement script, which the IME runs from the same file name, and the logs
    /// no longer say which of the two this run was: its exit code says nothing about the app being there.
    /// </summary>
    public bool MayBeRequirement { get; set; }

    /// <summary>
    /// "machine" or "user": the session the IME launched the script in, from the app log's line after its
    /// save; "" when the app log does not cover the run. A script in the user's session runs with the
    /// signed-in user's credentials and under the user's execution policy.
    /// </summary>
    public string Session { get; set; } = "";

    /// <summary>The run's time was not the one in the agent log: written in the user's own time zone, or out of order.</summary>
    public bool ClockShifted { get; set; }

    /// <summary>The time of the agent log's line before the run's boundary (its process start), the earliest it can have run.</summary>
    internal DateTime? Before { get; set; }
}

/// <summary>The newest detection-script run per app (the dictionary) and the newest requirement-script run per app the app log names.</summary>
public sealed class ImeScriptRuns : Dictionary<string, ImeDetectionRun>
{
    public ImeScriptRuns() : base(StringComparer.Ordinal) { }

    /// <summary>The newest run per app that the app log names as its requirement script.</summary>
    public Dictionary<string, ImeDetectionRun> Requirement { get; } = new(StringComparer.Ordinal);
}

/// <summary>One line of the IME's app log that saves an app's script for the next run.</summary>
internal sealed class ImeScriptSave
{
    public string AppId { get; set; }
    public int Revision { get; set; }
    public DateTime Utc { get; set; }
    public bool Requirement { get; set; }

    /// <summary>"machine" or "user": the session the IME launched the script in; "" when the app log does not say.</summary>
    public string Session { get; set; } = "";
}

/// <summary>The newest attempt of one app, from the IME's app log.</summary>
public sealed class ImeAppAttempt
{
    public string AppId { get; set; }
    public DateTime StartUtc { get; set; }
    public DateTime LastSeenUtc { get; set; }

    /// <summary>Start, Download, Hash, Unzip, Install or Detection.</summary>
    public string Phase { get; set; } = "Start";

    /// <summary>Started, Progress, Done or Failed.</summary>
    public string Result { get; set; } = "Started";

    public string ExitCode { get; set; } = "";
    public long BytesDone { get; set; } = -1;
    public long BytesTotal { get; set; } = -1;
    public DateTime? BytesChangedUtc { get; set; }
    public bool? Detected { get; set; }

    /// <summary>When the install step of this attempt finished with success (the IME mapped its exit code as success); null otherwise.</summary>
    public DateTime? InstallDoneUtc { get; set; }

    /// <summary>When the install step of this attempt started (the IME invoked its installer); null when the log does not show it.</summary>
    public DateTime? InstallStartUtc { get; set; }

    public List<string> Rules { get; } = new();

    /// <summary>The newest record of the log that was read; "stuck" is measured against it.</summary>
    public DateTime? LogNewestUtc { get; set; }

    public ImeAppAttempt Copy() => (ImeAppAttempt)MemberwiseClone();
}

/// <summary>What the app log said about the apps that were looked up.</summary>
public sealed class ImeAttemptRead
{
    /// <summary>False when there is no log or no table: no evidence.</summary>
    public bool Available { get; set; }

    public int Files { get; set; }
    public Dictionary<string, ImeAppAttempt> Attempts { get; } = new(StringComparer.Ordinal);
    public string Reason { get; set; } = "";
    public DateTime? NewestUtc { get; set; }
}

/// <summary>A failed app's recorded failure and the IME's own next attempt (an estimate).</summary>
public sealed class ImeRetryEntry
{
    public DateTime FailedUtc { get; set; }
    public DateTime NextUtc { get; set; }
}

/// <summary>
/// IME log evidence (read-only): how far the newest attempt of each app got, and stuck
/// downloads. The IME's wording is not documented and changes between versions, so every
/// pattern lives in one table (ImeLogPatterns.json, shared with the service) and anything the
/// table does not recognise is "no evidence", never "OK".
/// </summary>
public static class ImeLog
{
    /// <summary>Phases in the order an attempt goes through them.</summary>
    public static readonly string[] PhaseOrder = { "Start", "Download", "Hash", "Unzip", "Install", "Detection" };

    public const int StuckDownloadMinutes = 15;
    public const int StuckStepMinutes = 30;

    /// <summary>At most this many of the newest log records are matched against the table.</summary>
    public const int MaxRecords = 30000;

    /// <summary>A failed app is retried by the IME on its own about this long after the failure it recorded (an estimate).</summary>
    public const int RetryHours = 24;

    public const string GuidPattern = "[0-9A-Fa-f]{8}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{12}";
    private static readonly Regex Guid = new(GuidPattern, RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    private static readonly string[] GrsFormats = { "M/d/yyyy h:mm:ss tt", "M/d/yyyy H:mm:ss", "MM/dd/yyyy HH:mm:ss", "yyyy-MM-ddTHH:mm:ss", "yyyy-MM-ddTHH:mm:ss.FFFFFFFK", "yyyy-MM-dd HH:mm:ss" };

    private static readonly object CacheLock = new();
    private static string _cachedPath;
    private static ImeAppRules _cached;

    /// <summary>The pattern table, loaded and compiled once. Throws when it is missing or damaged: the callers turn that into "no evidence".</summary>
    public static ImeAppRules Rules(string patternFile)
    {
        lock (CacheLock)
        {
            if (_cached != null && _cachedPath == patternFile) { return _cached; }
            var table = ImeLogPatternTable.Load(patternFile) ?? throw new InvalidOperationException("the IME log pattern table could not be read");
            const RegexOptions options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
            var rules = table.AppWorkload.Select(r => new ImeAppRule { Id = r.Id ?? "", Phase = r.Phase ?? "", Result = r.Result ?? "", Regex = new Regex(r.Pattern ?? "", options, TimeSpan.FromSeconds(2)) }).ToList();
            if (rules.Count == 0) { throw new InvalidOperationException("the IME log pattern table has no app rules"); }
            var checkIn = table.CheckIn.Select(r => new ImeCheckInRule { Id = r.Id ?? "", Kind = r.Kind ?? "", Error = r.Error ?? "", Regex = new Regex(r.Pattern ?? "", options, TimeSpan.FromSeconds(2)) }).ToList();
            var detection = (table.Detection ?? new List<ImeLogRule>()).Select(r => new ImeCheckInRule { Id = r.Id ?? "", Kind = r.Kind ?? "", Error = r.Error ?? "", Regex = new Regex(r.Pattern ?? "", options, TimeSpan.FromSeconds(2)) }).ToList();
            var scriptKind = (table.ScriptKind ?? new List<ImeLogRule>()).Select(r => new ImeCheckInRule { Id = r.Id ?? "", Kind = r.Kind ?? "", Regex = new Regex(r.Pattern ?? "", options, TimeSpan.FromSeconds(2)) }).ToList();
            var assignment = (table.Assignment ?? new List<ImeLogRule>()).Select(r => new ImeCheckInRule { Id = r.Id ?? "", Kind = r.Kind ?? "", Regex = new Regex(r.Pattern ?? "", options, TimeSpan.FromSeconds(2)) }).ToList();
            _cached = new ImeAppRules
            {
                Version = table.Version, AppWorkloadFiles = table.AppWorkloadFiles, AppRules = rules, CheckInRuleCount = table.CheckIn.Count, CheckInFiles = table.CheckInFiles, CheckInRules = checkIn,
                DetectionFiles = table.DetectionFiles ?? new List<string>(), DetectionRules = detection,
                ScriptKindFiles = table.ScriptKindFiles ?? new List<string>(), ScriptKindRules = scriptKind,
                AssignmentFiles = table.AssignmentFiles ?? new List<string>(), AssignmentRules = assignment,
            };
            _cachedPath = patternFile;
            return _cached;
        }
    }

    private static string Group(Match m, string name) => m.Groups[name] is Group g && g.Success ? g.Value : "";

    private static int Rank(string phase) => Array.IndexOf(PhaseOrder, phase);

    /// <summary>
    /// Applies one recognised record to an attempt. A line of an earlier phase never takes the
    /// attempt back, except a step that starts again: that is a new try, so what the earlier try
    /// recorded after that step is cleared. False when the record says nothing about the attempt
    /// (it is left as it was).
    /// </summary>
    internal static bool Update(ImeAppAttempt attempt, ImeAppRule rule, Match m, DateTime utc)
    {
        var newRank = Rank(rule.Phase);
        var oldRank = Rank(attempt.Phase);
        // The IME also runs detection before it installs, and again on its own between attempts:
        // only a detection after an install tells how that install ended. After an install that
        // failed, only a detection that finds the app does (the app is there after all); one that
        // does not find it adds nothing to the failure.
        if (rule.Phase == "Detection" && oldRank < Rank("Install")) { return false; }
        if (rule.Phase == "Detection" && oldRank == Rank("Install") && attempt.Result == "Failed" && Group(m, "state") != "Detected") { return false; }
        var finished = attempt.Result == "Done" || attempt.Result == "Failed";
        var again = rule.Result == "Started" && (newRank < oldRank || (newRank == oldRank && finished));
        if (newRank < oldRank && !again) { return false; }
        if (again)
        {
            attempt.ExitCode = "";
            attempt.Detected = null;
            if (newRank <= Rank("Install")) { attempt.InstallDoneUtc = null; attempt.InstallStartUtc = null; }
            if (rule.Phase == "Download")
            {
                attempt.BytesDone = -1;
                attempt.BytesTotal = -1;
                attempt.BytesChangedUtc = null;
            }
        }
        attempt.LastSeenUtc = utc;
        if (!attempt.Rules.Contains(rule.Id)) { attempt.Rules.Add(rule.Id); }
        attempt.Phase = rule.Phase;
        var code = Group(m, "code");
        if (code.Length > 0) { attempt.ExitCode = code; }
        // An exit code line only adds the code: it never undoes the verdict of the same step.
        if (!(rule.Result == "Progress" && newRank == oldRank && (attempt.Result == "Done" || attempt.Result == "Failed")))
        {
            attempt.Result = rule.Result;
        }
        if (rule.Phase == "Install")
        {
            // The proof an install finished with success, for "Intune does not detect this app".
            if (rule.Result == "Started") { attempt.InstallStartUtc = utc; }
            if (rule.Result == "Done") { attempt.InstallDoneUtc ??= utc; }
            else if (rule.Result == "Failed") { attempt.InstallDoneUtc = null; }
        }
        if (rule.Phase == "Detection")
        {
            var state = Group(m, "state");
            if (state == "Detected") { attempt.Detected = true; attempt.Result = "Done"; }
            else if (state == "NotDetected") { attempt.Detected = false; attempt.Result = "Failed"; }
        }
        var done = Group(m, "done");
        if (done.Length > 0 && long.TryParse(done, NumberStyles.Integer, CultureInfo.InvariantCulture, out var doneValue))
        {
            if (doneValue != attempt.BytesDone) { attempt.BytesChangedUtc = utc; }
            attempt.BytesDone = doneValue;
        }
        var total = Group(m, "total");
        if (total.Length > 0 && long.TryParse(total, NumberStyles.Integer, CultureInfo.InvariantCulture, out var totalValue)) { attempt.BytesTotal = totalValue; }
        return true;
    }

    /// <summary>
    /// The newest attempt per app ID from the IME's app log. Lines that do not name an app belong
    /// to the app the same thread last named. Only apps in <paramref name="appIds"/> are kept. A
    /// new block replaces an app's attempt only once it records a step beyond its start.
    /// </summary>
    public static ImeAttemptRead Attempts(RunContext run, IEnumerable<string> appIds, int days = 7, int maxSeconds = 20)
    {
        var result = new ImeAttemptRead();
        var started = run.Services.Clock.Elapsed;
        TimeSpan Elapsed() => run.Services.Clock.Elapsed - started;
        var wanted = new HashSet<string>((appIds ?? Enumerable.Empty<string>()).Where(i => !string.IsNullOrEmpty(i)).Select(i => i.ToLowerInvariant()), StringComparer.Ordinal);
        if (wanted.Count == 0) { result.Reason = "no apps to look up"; return result; }
        ImeAppRules table;
        try
        {
            table = Rules(run.Services.ImePaths.PatternFile);
        }
        catch (Exception)
        {
            result.Reason = "the pattern table could not be read";
            return result;
        }
        var notBefore = run.Services.Clock.UtcNow.AddDays(-days);
        CmTraceRead read = null;
        foreach (var filter in table.AppWorkloadFiles)
        {
            read = CmTraceReader.Read(run.Services.ImePaths.LogsFolder, filter, Elapsed, 3, 4L * 1024 * 1024, maxSeconds, notBefore);
            if (read.Files > 0) { break; }
        }
        if (read == null || read.Files == 0) { result.Reason = string.Format(CultureInfo.InvariantCulture, "no IME app log of the last {0} days could be read", days); return result; }
        result.Available = true;
        result.Files = read.Files;
        if (read.TimedOut) { result.Reason = "time limit reached"; }

        var threadApp = new Dictionary<string, string>(StringComparer.Ordinal);
        var pending = new Dictionary<string, ImeAppAttempt>(StringComparer.Ordinal);
        var records = read.Records;
        if (records.Count > MaxRecords) { records = records.GetRange(records.Count - MaxRecords, MaxRecords); }
        foreach (var record in records)
        {
            // Checked for every record: one record can hold the regex timeout once per rule.
            if (Elapsed().TotalSeconds >= maxSeconds) { result.Reason = "time limit reached"; break; }
            if (result.NewestUtc == null || record.Utc > result.NewestUtc) { result.NewestUtc = record.Utc; }
            foreach (var rule in table.AppRules)
            {
                Match m;
                // A pattern that times out on one message is no evidence for that message only.
                try { m = rule.Regex.Match(record.Message); }
                catch (RegexMatchTimeoutException) { if (Elapsed().TotalSeconds >= maxSeconds) { break; } continue; }
                if (!m.Success) { continue; }
                var id = Group(m, "app").ToLowerInvariant();
                var key = record.Thread.ToString(CultureInfo.InvariantCulture) + "|" + record.Source;
                if (rule.Phase == "Start")
                {
                    // A block (the IME's "subgraph": an app with its dependencies) starts a new
                    // attempt for every app it names.
                    var ids = Guid.Matches(Group(m, "apps")).Cast<Match>().Select(g => g.Value.ToLowerInvariant()).ToList();
                    if (id.Length > 0) { ids.Add(id); }
                    threadApp.Remove(key);
                    if (ids.Count == 1) { threadApp[key] = ids[0]; }
                    foreach (var blockId in ids)
                    {
                        if (wanted.Contains(blockId)) { pending[blockId] = new ImeAppAttempt { AppId = blockId, StartUtc = record.Utc, LastSeenUtc = record.Utc }; }
                    }
                    break;
                }
                // A line that names its app also tells which app its thread works on now.
                if (id.Length > 0) { threadApp[key] = id; }
                else if (threadApp.TryGetValue(key, out var known)) { id = known; }
                if (id.Length == 0 || !wanted.Contains(id)) { break; }
                if (pending.TryGetValue(id, out var fresh))
                {
                    // The new block recorded a step: from now on it is the newest attempt. A line
                    // that records no step (the detection pass the IME runs on its own for an app
                    // it does not install now) makes no new attempt, and it belongs to the new
                    // block, not to the attempt before it.
                    if (Update(fresh, rule, m, record.Utc))
                    {
                        result.Attempts[id] = fresh;
                        pending.Remove(id);
                    }
                    break;
                }
                if (!result.Attempts.TryGetValue(id, out var attempt))
                {
                    // The start of this attempt is older than the part of the log that was read; a
                    // line that records no step (a detection pass alone) is no attempt.
                    attempt = new ImeAppAttempt { AppId = id, StartUtc = record.Utc, LastSeenUtc = record.Utc };
                    if (Update(attempt, rule, m, record.Utc)) { result.Attempts[id] = attempt; }
                    break;
                }
                Update(attempt, rule, m, record.Utc);
                break;
            }
        }
        // An app whose only evidence is a block start: say that much rather than nothing.
        foreach (var pair in pending)
        {
            if (!result.Attempts.ContainsKey(pair.Key)) { result.Attempts[pair.Key] = pair.Value; }
        }
        foreach (var attempt in result.Attempts.Values) { attempt.LogNewestUtc = result.NewestUtc; }
        return result;
    }

    /// <summary>
    /// The newest detection-script run per app ID from the IME's agent log (and its rotated
    /// files): when, 32-bit or 64-bit, the exit code and how much output. A run is tied to its app by
    /// the script's file name (DetectionScripts\&lt;app&gt;_&lt;revision&gt;.ps1) and its lines by
    /// the thread that wrote them. The IME runs an app's requirement script from the same file name:
    /// its app log says which script it saved before each run, and where that covers a run the run is
    /// known as a detection or a requirement run (the requirement runs are in
    /// <see cref="ImeScriptRuns.Requirement"/>). Only apps in <paramref name="appIds"/> are kept;
    /// nothing else of the logs is kept.
    /// </summary>
    public static ImeScriptRuns DetectionRuns(RunContext run, IEnumerable<string> appIds, int days = 7, int maxSeconds = 10)
    {
        var result = new ImeScriptRuns();
        var wanted = new HashSet<string>((appIds ?? Enumerable.Empty<string>()).Where(i => !string.IsNullOrEmpty(i)).Select(i => i.ToLowerInvariant()), StringComparer.Ordinal);
        if (wanted.Count == 0) { return result; }
        var started = run.Services.Clock.Elapsed;
        TimeSpan Elapsed() => run.Services.Clock.Elapsed - started;
        ImeAppRules table;
        try { table = Rules(run.Services.ImePaths.PatternFile); }
        catch (Exception) { return result; }
        if (table.DetectionRules.Count == 0) { return result; }
        var notBefore = run.Services.Clock.UtcNow.AddDays(-days);
        var records = new List<CmTraceRecord>();
        foreach (var filter in table.DetectionFiles)
        {
            // Kept in the order the agent wrote them (oldest file first): its user-session runs write
            // another clock than its own, so only the file order is the order the runs happened in.
            var read = CmTraceReader.Read(run.Services.ImePaths.LogsFolder, filter, Elapsed, 3, 4L * 1024 * 1024, maxSeconds, notBefore);
            records.AddRange(read.Records);
        }
        var saves = ScriptSaves(run.Services.ImePaths.LogsFolder, table, notBefore, Elapsed, maxSeconds);
        return DetectionRuns(records, table.DetectionRules, wanted, () => Elapsed().TotalSeconds >= maxSeconds, saves, run.Services.Clock.UtcNow);
    }

    /// <summary>The text every script-file line of the app log holds, so the app log is filtered by line before it is parsed.</summary>
    internal const string ScriptFileMarker = "script file";

    /// <summary>The text of the app log's line that names the session a script is launched in.</summary>
    internal const string SessionMarker = "executor in";

    /// <summary>
    /// The app log's lines that say which script of an app it saved for the next run (a detection or a
    /// requirement script, both under DetectionScripts\&lt;app&gt;_&lt;revision&gt;.ps1), oldest first.
    /// Only lines with the marker are parsed: the app log holds policy lists of several MB.
    /// </summary>
    internal static List<ImeScriptSave> ScriptSaves(string logsFolder, ImeAppRules table, DateTime notBeforeUtc, Func<TimeSpan> elapsed, int maxSeconds)
    {
        var saves = new List<ImeScriptSave>();
        if (table.ScriptKindRules.Count == 0) { return saves; }
        var records = new List<CmTraceRecord>();
        foreach (var filter in table.ScriptKindFiles)
        {
            FileInfo[] files;
            try
            {
                files = new DirectoryInfo(logsFolder).GetFiles(filter)
                    .Where(f => (f.Attributes & FileAttributes.ReparsePoint) == 0 && f.LastWriteTimeUtc >= notBeforeUtc)
                    .OrderByDescending(f => f.LastWriteTimeUtc).Take(3).Reverse().ToArray();
            }
            catch (Exception) { continue; }
            foreach (var file in files)
            {
                if (elapsed().TotalSeconds >= maxSeconds) { break; }
                var lines = new List<string>();
                try
                {
                    lines.AddRange(SafeFileReader.FindLines(file.FullName, ScriptFileMarker, 16L * 1024 * 1024, 4000));
                    lines.AddRange(SafeFileReader.FindLines(file.FullName, SessionMarker, 16L * 1024 * 1024, 4000));
                }
                catch (Exception) { continue; }
                foreach (var line in lines)
                {
                    try { records.AddRange(CmTraceReader.ParseText(line, notBeforeUtc, file.Name, elapsed, maxSeconds)); }
                    catch (Exception) { }
                }
            }
        }
        return ScriptSaves(records, table.ScriptKindRules);
    }

    /// <summary>The script saves in the records (separate so it can be tested without files).</summary>
    internal static List<ImeScriptSave> ScriptSaves(IEnumerable<CmTraceRecord> records, IReadOnlyList<ImeCheckInRule> rules)
    {
        var saves = new List<ImeScriptSave>();
        // The app log writes the device's own clock throughout: its time order is the order of its lines.
        // A stable sort keeps a save before the session line written in the same tick.
        var ordered = (records ?? Enumerable.Empty<CmTraceRecord>()).Select((r, i) => (Record: r, Index: i))
            .OrderBy(x => x.Record.Utc).ThenBy(x => IsSessionLine(x.Record) ? 1 : 0).ThenBy(x => x.Index).Select(x => x.Record);
        foreach (var record in ordered)
        {
            foreach (var rule in rules)
            {
                Match m;
                try { m = rule.Regex.Match(record.Message ?? ""); }
                catch (RegexMatchTimeoutException) { continue; }
                if (!m.Success) { continue; }
                if (rule.Kind == "session")
                {
                    // The session belongs to the save just before it, written moments earlier; never to an older one.
                    var last = saves.Count > 0 ? saves[saves.Count - 1] : null;
                    if (last != null && last.Session.Length == 0 && record.Utc - last.Utc >= TimeSpan.Zero && record.Utc - last.Utc <= SameClock)
                        last.Session = Group(m, "session").ToLowerInvariant();
                    break;
                }
                if (!int.TryParse(Group(m, "rev"), NumberStyles.None, CultureInfo.InvariantCulture, out var revision)) { break; }
                saves.Add(new ImeScriptSave { AppId = Group(m, "app").ToLowerInvariant(), Revision = revision, Utc = record.Utc, Requirement = rule.Kind == "requirement" });
                break;
            }
        }
        return saves;
    }

    private static bool IsSessionLine(CmTraceRecord record)
        => (record.Message ?? "").IndexOf(SessionMarker, StringComparison.OrdinalIgnoreCase) >= 0
            && (record.Message ?? "").IndexOf(ScriptFileMarker, StringComparison.OrdinalIgnoreCase) < 0;

    /// <summary>A save and the agent's run of that file are this close when both write the same clock.</summary>
    internal static readonly TimeSpan SameClock = TimeSpan.FromMinutes(2);

    /// <summary>How far a run's first line may read before its save: the two logs round their times differently.</summary>
    internal static readonly TimeSpan SaveLead = TimeSpan.FromSeconds(1);

    /// <summary>
    /// The detection runs of the records in the order the agent wrote them (separate so it can be
    /// tested without files). With the app log's <paramref name="saves"/>, each run of a file is
    /// matched to the save before it, newest first, and is then known as a detection or a requirement
    /// run; a run of the user's session, written in the user's own time zone, gets the save's time.
    /// </summary>
    internal static ImeScriptRuns DetectionRuns(IEnumerable<CmTraceRecord> records, IReadOnlyList<ImeCheckInRule> rules, ISet<string> wanted, Func<bool> outOfTime = null,
        IReadOnlyList<ImeScriptSave> saves = null, DateTime? nowUtc = null)
    {
        var runs = new List<ImeDetectionRun>();
        var current = new Dictionary<string, ImeDetectionRun>(StringComparer.Ordinal);
        var bitness = new Dictionary<string, bool>(StringComparer.Ordinal);
        DateTime? previous = null;
        // The time of the line before the newest run boundary: written before the run's own process started,
        // so in the clock of the run before it, not in a user session's own.
        DateTime? boundary = null;
        foreach (var record in records)
        {
            if (outOfTime != null && outOfTime()) { break; }
            var key = record.Thread.ToString(CultureInfo.InvariantCulture) + "|" + record.Source;
            foreach (var rule in rules)
            {
                Match m;
                try { m = rule.Regex.Match(record.Message ?? ""); }
                catch (RegexMatchTimeoutException) { continue; }
                if (!m.Success) { continue; }
                switch (rule.Kind)
                {
                    case "script":
                        var id = Group(m, "app").ToLowerInvariant();
                        var revision = int.TryParse(Group(m, "rev"), NumberStyles.None, CultureInfo.InvariantCulture, out var rev) ? rev : -1;
                        // The IME names the script again within the same run (the file it prepares, its
                        // error text): that continues the open run instead of starting an empty one.
                        if (current.TryGetValue(key, out var same) && same.AppId == id && same.Revision == revision) { break; }
                        // Every app's run is followed, so the runs around a wanted one show its clock.
                        var detection = new ImeDetectionRun { AppId = id, Revision = revision, Utc = record.Utc, Before = boundary ?? previous };
                        // The bitness line can come just before the script's command line.
                        if (bitness.TryGetValue(key, out var wow)) { detection.Ran32Bit = wow; bitness.Remove(key); }
                        current[key] = detection;
                        runs.Add(detection);
                        break;
                    case "begin":
                        boundary = previous;
                        current.Remove(key);
                        bitness.Remove(key);
                        if (record.Thread == 0)
                        {
                            // A record whose thread attribute was lost (two writers at once): end every open run of its file.
                            var suffix = "|" + record.Source;
                            foreach (var stale in current.Keys.Where(k => k.EndsWith(suffix, StringComparison.Ordinal)).ToList()) { current.Remove(stale); bitness.Remove(stale); }
                        }
                        break;
                    case "bitness":
                        var is32 = string.Equals(Group(m, "wow"), "True", StringComparison.OrdinalIgnoreCase);
                        if (current.TryGetValue(key, out var open) && open.Ran32Bit == null) { open.Ran32Bit = is32; }
                        else { bitness[key] = is32; }
                        break;
                    case "exit":
                        if (current.TryGetValue(key, out var exited) && int.TryParse(Group(m, "code"), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var code)) { exited.ExitCode = code; }
                        break;
                    case "output":
                        if (current.TryGetValue(key, out var wrote) && int.TryParse(Group(m, "length"), NumberStyles.None, CultureInfo.InvariantCulture, out var length)) { wrote.OutputLength = length; }
                        break;
                    case "error":
                        if (current.TryGetValue(key, out var erred) && int.TryParse(Group(m, "length"), NumberStyles.None, CultureInfo.InvariantCulture, out var errorLength)) { erred.ErrorLength = errorLength; }
                        break;
                    case "refusal":
                        // The first reason of a run stands: its error text names it before the IME repeats the text.
                        // Only a run that failed: a script that ran and exited 0 was not refused.
                        if (current.TryGetValue(key, out var refused) && !refused.Refused && refused.ExitCode is int failed && failed != 0) { refused.Refusal = rule.Error ?? ""; }
                        break;
                }
                break;
            }
            previous = record.Utc;
        }
        var shift = MatchSaves(runs, saves, nowUtc);
        PlaceUnmatched(runs, shift, nowUtc);
        // A file the app log saved as a requirement script holds one: a run of it the app log does not name may be that script's.
        var hasRequirement = new HashSet<string>(
            (saves ?? Array.Empty<ImeScriptSave>()).Where(s => s.Requirement).Select(s => FileKey(s.AppId, s.Revision))
                .Concat(runs.Where(r => r.Kind == ImeDetectionRun.RequirementKind).Select(r => FileKey(r.AppId, r.Revision))),
            StringComparer.Ordinal);
        foreach (var r in runs.Where(r => r.Kind.Length == 0 && hasRequirement.Contains(FileKey(r.AppId, r.Revision)))) { r.MayBeRequirement = true; }
        var result = new ImeScriptRuns();
        foreach (var r in runs)
        {
            if (!wanted.Contains(r.AppId)) { continue; }
            // The newest run in the agent's own order; a requirement run never stands for the detection script.
            // The app log's pairs are always a file's newest runs, so an unnamed run never comes after a named one of its file.
            if (r.Kind == ImeDetectionRun.RequirementKind) { result.Requirement[r.AppId] = r; }
            else { result[r.AppId] = r; }
        }
        return result;
    }

    /// <summary>
    /// Pairs the runs of each script file with the app log's saves of that file, newest first, and
    /// stops at the first pair whose times do not agree: the app log is kept for minutes where the
    /// agent log is kept for a day, so only its newest runs have a save. A pair agrees when both
    /// write the same clock (within <see cref="SameClock"/>) or the run is a whole number of quarter
    /// hours off, at most 14 hours (the user's own time zone in a user-session run), and the save
    /// comes before the run. The newest saves of a file that come after its newest run in every clock
    /// that fits have no run in the agent log yet and are passed over. A pair in another clock is taken
    /// only for a run whose own time is out of the agent's order (ahead of a later run or of now, or
    /// behind an earlier run), so a run that reads right is never moved to a save an hour away.
    /// Returns that offset of the newest such pair, or zero.
    /// </summary>
    private static TimeSpan MatchSaves(List<ImeDetectionRun> runs, IReadOnlyList<ImeScriptSave> saves, DateTime? nowUtc)
    {
        var shift = TimeSpan.Zero;
        DateTime? shiftAt = null;
        if (saves == null || saves.Count == 0) { return shift; }
        var quarter = TimeSpan.FromMinutes(15).Ticks;
        // Out of order in the agent's own times, before any run is moved.
        var ahead = new HashSet<ImeDetectionRun>();
        var behind = new HashSet<ImeDetectionRun>();
        DateTime? later = nowUtc;
        for (var i = runs.Count - 1; i >= 0; i--)
        {
            if (later is DateTime l && runs[i].Utc > l + SameClock) { ahead.Add(runs[i]); }
            later = later is DateTime m && m < runs[i].Utc ? m : runs[i].Utc;
        }
        DateTime? earlier = null;
        foreach (var run in runs)
        {
            if (earlier is DateTime e && run.Utc < e - SameClock) { behind.Add(run); }
            earlier = earlier is DateTime m && m > run.Utc ? m : run.Utc;
        }
        foreach (var file in runs.GroupBy(r => FileKey(r.AppId, r.Revision), StringComparer.Ordinal))
        {
            var ofFile = file.ToList();
            var savesOfFile = saves.Where(s => FileKey(s.AppId, s.Revision) == file.Key).ToList();
            var paired = false;
            for (int i = ofFile.Count - 1, j = savesOfFile.Count - 1; i >= 0 && j >= 0; i--, j--)
            {
                var run = ofFile[i];
                var save = savesOfFile[j];
                var delta = run.Utc - save.Utc;
                var off = TimeSpan.FromTicks((long)Math.Round(delta.Ticks / (double)quarter, MidpointRounding.AwayFromZero) * quarter);
                // The save is written just before the run: a run that starts before its save is another run's.
                var sameClock = delta >= -SaveLead && delta <= SameClock;
                var shifted = off != TimeSpan.Zero && off.Duration() <= TimeSpan.FromHours(14) && delta - off >= -SaveLead && delta - off <= SameClock
                    && (off > TimeSpan.Zero ? ahead.Contains(run) : behind.Contains(run));
                // A newest save that only fits in another clock while the save before it fits this run in its own
                // clock: the newest save's run is not written yet, and a pair in the run's own clock always wins.
                if (!sameClock && shifted && !paired && j > 0 && run.Utc - savesOfFile[j - 1].Utc >= -SaveLead && run.Utc - savesOfFile[j - 1].Utc <= SameClock) { i++; continue; }
                if (!sameClock && !shifted)
                {
                    // A newest save after the newest run, in no clock that fits: the agent has not run it yet
                    // (or not written it). Only such saves at the end are passed over; any other mismatch stops.
                    if (!paired && delta < -SaveLead) { i++; continue; }
                    break;
                }
                paired = true;
                run.Kind = save.Requirement ? ImeDetectionRun.RequirementKind : ImeDetectionRun.DetectionKind;
                run.Session = save.Session;
                if (!sameClock)
                {
                    run.Utc -= off;
                    run.ClockShifted = true;
                    if (shiftAt == null || save.Utc > shiftAt) { shift = off; shiftAt = save.Utc; }
                }
            }
        }
        return shift;
    }

    private static string FileKey(string appId, int revision) => appId + "_" + revision.ToString(CultureInfo.InvariantCulture);

    /// <summary>
    /// A run the app log does not cover keeps its own time, unless that time cannot be right: the
    /// agent writes its runs in order, so a run that starts after the next run (or, for the newest,
    /// after now) was written in another clock. It gets the offset a matched user-session run showed
    /// when that puts it in order, else the time of the line before it, the earliest it can have run.
    /// </summary>
    private static void PlaceUnmatched(List<ImeDetectionRun> runs, TimeSpan shift, DateTime? nowUtc)
    {
        // A paired run behind its save shows a clock behind the device's: the runs ahead of their next are then the device's own.
        if (shift < TimeSpan.Zero) { PlaceBehind(runs, shift, nowUtc); return; }
        // Newest first. A run after the next run starts a block: it and the unplaced runs before it that
        // are after that next run too (a user session writes several runs in its own clock). The block
        // moves as a whole, so no run of it is checked against another run of the same wrong clock.
        for (var i = runs.Count - 1; i >= 0; i--)
        {
            var run = runs[i];
            if (run.ClockShifted || run.Kind.Length > 0) { continue; }
            var next = i + 1 < runs.Count ? runs[i + 1].Utc : nowUtc;
            if (next is not DateTime n || run.Utc <= n + SameClock) { continue; }
            var first = i;
            while (first > 0 && !runs[first - 1].ClockShifted && runs[first - 1].Kind.Length == 0 && runs[first - 1].Utc > n + SameClock) { first--; }
            var prior = first > 0 ? runs[first - 1].Utc : (DateTime?)null;
            var block = runs.GetRange(first, i - first + 1);
            if (shift > TimeSpan.Zero && block.All(r => r.Utc - shift <= n + SameClock && (prior == null || r.Utc - shift >= prior - SameClock)))
            {
                foreach (var r in block) { r.Utc -= shift; r.ClockShifted = true; }
            }
            else if (runs[first].Before is DateTime before && before <= n + SameClock && block.All(r => before <= r.Utc))
            {
                // The line before the block's first boundary was written before the session's process started.
                foreach (var r in block) { r.Utc = before; r.ClockShifted = true; }
            }
            i = first;
        }
    }

    /// <summary>The runs of a user session whose clock is behind the device's, as a paired run showed: moved forward by that offset when it puts them in order.</summary>
    private static void PlaceBehind(List<ImeDetectionRun> runs, TimeSpan shift, DateTime? nowUtc)
    {
        // A time zone west of the device's clock writes the user-session runs behind: oldest first. A run
        // before the run ahead of it starts a block, with the unplaced runs after it that are before that
        // run too, and the block moves as a whole.
        for (var i = 1; i < runs.Count; i++)
        {
            var run = runs[i];
            if (run.ClockShifted || run.Kind.Length > 0) { continue; }
            var prior = runs[i - 1].Utc;
            if (run.Utc >= prior - SameClock) { continue; }
            var last = i;
            while (last + 1 < runs.Count && !runs[last + 1].ClockShifted && runs[last + 1].Kind.Length == 0 && runs[last + 1].Utc < prior - SameClock) { last++; }
            var next = last + 1 < runs.Count ? runs[last + 1].Utc : nowUtc;
            var block = runs.GetRange(i, last - i + 1);
            if (block.All(r => r.Utc - shift >= prior - SameClock && (next == null || r.Utc - shift <= next + SameClock)))
            {
                foreach (var r in block) { r.Utc -= shift; r.ClockShifted = true; }
            }
            i = last;
        }
    }

    /// <summary>
    /// Why an attempt looks stuck, or '' when it does not. Measured against the newest line of the
    /// log, not the clock: while the IME was not writing, nothing counts as stuck.
    /// </summary>
    public static string Stuck(ImeAppAttempt attempt, DateTime? nowUtc = null)
    {
        var now = nowUtc ?? attempt.LogNewestUtc ?? DateTime.UtcNow;
        if (attempt.Result == "Done" || attempt.Result == "Failed") { return ""; }
        if (attempt.Phase == "Download")
        {
            if (attempt.BytesTotal > 0 && attempt.BytesDone >= attempt.BytesTotal) { return ""; }
            var since = attempt.BytesChangedUtc ?? attempt.LastSeenUtc;
            var minutes = (now - since).TotalMinutes;
            if (minutes >= StuckDownloadMinutes)
            {
                if (attempt.BytesTotal > 0 && attempt.BytesDone >= 0)
                {
                    return string.Format(CultureInfo.InvariantCulture, "the download has stayed at {0} of {1} MB for {2} min",
                        TextFormat.Number(attempt.BytesDone / 1048576d), TextFormat.Number(attempt.BytesTotal / 1048576d), (int)Math.Floor(minutes));
                }
                return string.Format(CultureInfo.InvariantCulture, "the download has not moved for {0} min", (int)Math.Floor(minutes));
            }
            return "";
        }
        if (attempt.Phase == "Hash" || attempt.Phase == "Unzip")
        {
            var minutes = (now - attempt.LastSeenUtc).TotalMinutes;
            if (minutes >= StuckStepMinutes)
            {
                var what = attempt.Phase == "Unzip" ? "unpacking the download" : "the hash check";
                return string.Format(CultureInfo.InvariantCulture, "{0} started {1} min ago and did not finish", what, (int)Math.Floor(minutes));
            }
        }
        return "";
    }

    /// <summary>One short phrase for an attempt, for the finding detail and the summary sheet.</summary>
    public static string FormatPhase(ImeAppAttempt attempt)
    {
        var mb = attempt.BytesTotal > 0 && attempt.BytesDone >= 0
            ? " (" + TextFormat.Number(attempt.BytesDone / 1048576d) + " of " + TextFormat.Number(attempt.BytesTotal / 1048576d) + " MB)"
            : "";
        switch (attempt.Phase)
        {
            case "Start":
                return "started, no step recorded yet";
            case "Download":
                return attempt.Result == "Failed" ? "download failed" + mb : attempt.Result == "Done" ? "downloaded" + mb : "downloading" + mb;
            case "Hash":
                return attempt.Result == "Failed" ? "hash check failed (the download does not match the package)" : attempt.Result == "Done" ? "hash check passed" : "checking the download (hash)";
            case "Unzip":
                return attempt.Result == "Failed" ? "unpacking failed" : attempt.Result == "Done" ? "unpacked" : "unpacking";
            case "Install":
            {
                var code = attempt.ExitCode.Length > 0 ? " with exit code " + attempt.ExitCode : "";
                return attempt.Result == "Failed" ? "install failed" + code : attempt.Result == "Done" ? "installer finished" + code : "installing";
            }
            case "Detection":
                return attempt.Detected == false ? "installed, but not detected after the install" : attempt.Detected == true ? "detected after the install" : "checking detection";
            default:
                return "no evidence";
        }
    }

    /// <summary>
    /// For the apps that need attention or are still in progress: logs how far each one's newest
    /// attempt got, adds a finding per stuck download, and returns the attempts of the apps that
    /// need attention (keyed by app ID). Never throws.
    /// </summary>
    public static Dictionary<string, ImeAppAttempt> WriteEvidence(RunContext run, IReadOnlyList<AppStateRow> rows, IReadOnlyList<AppStateRow> problems, ISet<string> exclude)
    {
        var attempts = new Dictionary<string, ImeAppAttempt>(StringComparer.Ordinal);
        try
        {
            var watch = rows.Where(r => r.Verdict == "IN-PROGRESS" || r.Verdict == "PENDING").Select(r => r.AppId);
            var ids = problems.Select(p => p.AppId).Concat(watch).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            // An app that another user also has: a log line could be their attempt, not this one.
            var shared = ids.Where(i => exclude != null && exclude.Contains(i)).ToList();
            if (shared.Count > 0)
            {
                run.Log("IME log: no evidence shown for " + TextFormat.Count(shared.Count, "app") +
                    ", because another user on this device has it too and the log does not always say whose attempt a line is.");
                ids = ids.Where(i => !exclude.Contains(i)).ToList();
            }
            if (ids.Count == 0) { return attempts; }
            var evidence = Attempts(run, ids);
            if (!evidence.Available)
            {
                run.Log("IME log: no evidence of the newest attempts (" + evidence.Reason + ").");
                return attempts;
            }
            var names = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var row in rows) { if (!string.IsNullOrEmpty(row.Name)) { names[row.AppId] = row.Name; } }
            var problemIds = new HashSet<string>(problems.Select(p => p.AppId), StringComparer.Ordinal);
            var found = 0;
            foreach (var id in ids)
            {
                if (!evidence.Attempts.TryGetValue(id, out var attempt)) { continue; }
                found++;
                var label = names.TryGetValue(id, out var name) ? name : id.Substring(0, 8);
                run.Log("  " + label + ": newest attempt " + RunContext.UserTime(attempt.LastSeenUtc, "yyyy-MM-dd HH:mm") + ", " + FormatPhase(attempt) + ".");
                if (problemIds.Contains(id)) { attempts[id] = attempt; }
                var stuck = Stuck(attempt);
                if (stuck.Length > 0)
                {
                    run.AddFinding(FindingLevel.Warning, "APP-DOWNLOAD-STUCK", label + ": the download looks stuck",
                        "In the IME log, " + stuck + ".",
                        "Use Clear downloaded app content, then Retry work apps and settings. If it gets stuck again, check the network or VPN and contact your IT support.",
                        "Check Delivery Optimization and the network path to the content (proxy, VPN split tunnel, bandwidth limits); AppWorkload.log in a support package shows the download.");
                }
            }
            var suffix = evidence.Reason.Length > 0 ? " (" + evidence.Reason + ")" : "";
            run.Log(string.Format(CultureInfo.InvariantCulture, "IME log: {0} of {1} found in {2}{3}.", found, TextFormat.Count(ids.Count, "app"), TextFormat.Count(evidence.Files, "log file"), suffix));
        }
        catch (Exception ex)
        {
            run.Log("The IME log could not be read for app attempts: " + ex.Message, LogSeverity.Warning);
        }
        return attempts;
    }

    /// <summary>A GRS timestamp (UTC), or null when it is empty, the zero date or not a time.</summary>
    public static DateTime? ParseGrsTime(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) { return null; }
        if (!DateTime.TryParseExact(text.Trim(), GrsFormats, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var parsed)) { return null; }
        if (parsed.Year < 2000) { return null; }
        return DateTime.SpecifyKind(parsed, DateTimeKind.Utc);
    }

    /// <summary>
    /// The IME's recorded retry times (GRS) per app, for the scopes this user may see. GRS keys are
    /// named after a hash of the app's block; the app ID is in a value name (newer IME versions) or
    /// the key name (older ones), the time in the value.
    /// </summary>
    public static Dictionary<string, ImeRetryEntry> RetrySchedule(RunContext run)
    {
        var map = new Dictionary<string, ImeRetryEntry>(StringComparer.Ordinal);
        var registry = run.Services.Registry;
        var root = run.Services.ImePaths.Win32AppsKey;
        if (!registry.KeyExists(root)) { return map; }
        var visible = AppState.VisibleScopes(run);
        foreach (var scope in SafeSubKeys(registry, root))
        {
            if (!visible.Contains(scope.ToLowerInvariant())) { continue; }
            var grs = root + "\\" + scope + "\\GRS";
            if (!registry.KeyExists(grs)) { continue; }
            foreach (var entry in SafeSubKeys(registry, grs))
            {
                var entryKey = grs + "\\" + entry;
                IReadOnlyList<string> names;
                try { names = registry.ValueNames(entryKey); }
                catch (Exception) { continue; }
                var keyMatch = Guid.Match(entry);
                var keyId = keyMatch.Success ? keyMatch.Value.ToLowerInvariant() : "";
                foreach (var name in names)
                {
                    var nameMatch = Guid.Match(name);
                    var id = nameMatch.Success ? nameMatch.Value.ToLowerInvariant() : keyId;
                    if (id.Length == 0) { continue; }
                    var failed = ParseGrsTime(MachineRegistry.AsText(SafeValue(registry, entryKey, name)));
                    if (failed == null) { continue; }
                    if (!map.TryGetValue(id, out var known) || failed > known.FailedUtc)
                    {
                        map[id] = new ImeRetryEntry { FailedUtc = failed.Value, NextUtc = failed.Value.AddHours(RetryHours) };
                    }
                }
            }
        }
        return map;
    }

    internal static IReadOnlyList<string> SafeSubKeys(IRegistry registry, string key)
    {
        try { return registry.SubKeyNames(key); }
        catch (Exception) { return Array.Empty<string>(); }
    }

    internal static object SafeValue(IRegistry registry, string key, string name)
    {
        try { return registry.GetValue(key, name); }
        catch (Exception) { return null; }
    }
}

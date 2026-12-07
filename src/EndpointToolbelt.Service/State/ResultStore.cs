using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using EndpointToolbelt.Protocol;
using EndpointToolbelt.Platform;

namespace EndpointToolbelt.Service.State;

/// <summary>
/// The results of each user's runs and the last produced file per user (SID), kept in the
/// SYSTEM-only working folder so a user can see their own results again after closing the app or
/// a restart. A user may have several runs at once: each run's result is stored under its run ID
/// (<c>&lt;SID&gt;.runs\&lt;run ID&gt;.json</c>), the newest few per user are kept, and "the last
/// result" is the one of the run that started last. Another user's result is never returned.
/// </summary>
public sealed class ResultStore
{
    /// <summary>The results kept per user; older ones that are no longer in progress are removed.</summary>
    public const int KeptRunsPerUser = 10;

    // \z, not $: "$" would also accept a trailing newline.
    private static readonly Regex SidPattern = new(@"^S-1-[0-9]+(-[0-9]+){1,14}\z", RegexOptions.CultureInvariant, TimedRegex.Limit);

    // A run ID as the service makes them; one from a request is checked against it before it names a file.
    private static readonly Regex RunIdPattern = new(@"^[A-Za-z0-9][A-Za-z0-9-]{0,63}\z", RegexOptions.CultureInvariant, TimedRegex.Limit);

    private readonly string _folder;
    private readonly object _lock = new();

    // Per user, the run that started last (its run ID and start), so "the last result" is one file
    // read and not a read of every stored run. Filled by each save and, after a start, by one look.
    private readonly Dictionary<string, (string RunId, string StartedUtc)> _newest = new(StringComparer.OrdinalIgnoreCase);

    // Per user, the kept runs that ended (run ID to action and start), so the status can list them
    // without reading every stored result each time. Filled by one look per user, then by each save.
    private readonly Dictionary<string, Dictionary<string, OwnRunInfo>> _ended = new(StringComparer.OrdinalIgnoreCase);

    public ResultStore(string folder)
    {
        _folder = folder;
        Directory.CreateDirectory(_folder);
    }

    public static bool IsValidSid(string sid) => sid != null && TimedRegex.IsMatch(SidPattern, sid);

    /// <summary>A run ID that may name a stored result (letters, digits and hyphens, at most 64).</summary>
    public static bool IsValidRunId(string runId) => runId != null && TimedRegex.IsMatch(RunIdPattern, runId) && !FileSystemSafety.IsReservedDeviceName(runId);

    /// <summary>The single result file of an older version of the service (one result per user).</summary>
    private string LegacyPath(string sid) => Path.Combine(_folder, CheckSid(sid) + ".json");

    private string RunsFolder(string sid) => Path.Combine(_folder, CheckSid(sid) + ".runs");

    private string RunPath(string sid, string runId) => Path.Combine(RunsFolder(sid), CheckRunId(runId) + ".json");

    public string FileFolder(string sid) => Path.Combine(_folder, CheckSid(sid) + ".files");

    private static string CheckSid(string sid) =>
        IsValidSid(sid) ? sid : throw new ArgumentException("Invalid SID.", nameof(sid));

    private static string CheckRunId(string runId) =>
        IsValidRunId(runId) ? runId : throw new ArgumentException("Invalid run ID.", nameof(runId));

    /// <summary>The user has a stored result (of any run).</summary>
    public bool Exists(string sid)
    {
        if (!IsValidSid(sid)) { return false; }
        lock (_lock)
        {
            if (File.Exists(LegacyPath(sid))) { return true; }
            var folder = RunsFolder(sid);
            if (!Directory.Exists(folder)) { return false; }
            using var files = Directory.EnumerateFiles(folder, "*.json").GetEnumerator();
            return files.MoveNext();
        }
    }

    public void Save(string sid, LastResultInfo result)
    {
        lock (_lock) { SaveLocked(sid, result); }
    }

    private void SaveLocked(string sid, LastResultInfo result)
    {
        byte[] bytes;
        lock (result.Records) { bytes = MessageFraming.Serialize(result); }
        var folder = RunsFolder(sid);
        Directory.CreateDirectory(folder);
        var path = RunPath(sid, result.RunId);
        Write(path, bytes);
        if (!_newest.TryGetValue(sid, out var newest) || string.CompareOrdinal(result.StartedUtc ?? "", newest.StartedUtc ?? "") >= 0)
        {
            _newest[sid] = (result.RunId, result.StartedUtc);
        }
        if (_ended.TryGetValue(sid, out var ended))
        {
            if (result.InProgress) { ended.Remove(result.RunId); }
            else { ended[result.RunId] = new OwnRunInfo { Action = result.Action, RunId = result.RunId, StartedUtc = result.StartedUtc }; }
        }
        // The older single result is replaced by the runs of this version: a newer run supersedes it.
        var legacy = LegacyPath(sid);
        if (File.Exists(legacy))
        {
            var old = TryRead(legacy);
            File.Delete(legacy);
            // Its result is gone: no longer offered among the runs that ended.
            if (old != null && !string.Equals(old.RunId, result.RunId, StringComparison.Ordinal) && old.RunId != null && _ended.TryGetValue(sid, out var gone)) { gone.Remove(old.RunId); }
        }
        // Pruned once a run has ended (not at every checkpoint of one in progress).
        if (!result.InProgress) { Prune(sid, result.RunId); }
    }

    private static void Write(string path, byte[] bytes)
    {
        var temp = path + ".tmp";
        // Written through to the disk before it replaces the old file, so a power loss leaves
        // either the old or the new result, never a torn or zero-filled one.
        using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
        {
            stream.Write(bytes, 0, bytes.Length);
            stream.Flush(flushToDisk: true);
        }
        if (File.Exists(path)) { File.Replace(temp, path, null); } else { File.Move(temp, path); }
    }

    /// <summary>Keeps the newest <see cref="KeptRunsPerUser"/> results of a user; never one in progress or the one just saved.</summary>
    private void Prune(string sid, string keep)
    {
        var paths = Directory.GetFiles(RunsFolder(sid), "*.json");
        if (paths.Length <= KeptRunsPerUser) { return; }
        var stored = new List<(string Path, LastResultInfo Result)>();
        foreach (var path in paths) { stored.Add((path, TryRead(path))); }
        // Oldest first; an unreadable file counts as the oldest.
        stored.Sort((a, b) => string.CompareOrdinal(a.Result?.StartedUtc ?? "", b.Result?.StartedUtc ?? ""));
        var remove = stored.Count - KeptRunsPerUser;
        foreach (var (path, result) in stored)
        {
            if (remove == 0) { break; }
            if (result != null && (result.InProgress || string.Equals(result.RunId, keep, StringComparison.Ordinal))) { continue; }
            try { File.Delete(path); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
            if (result != null && _ended.TryGetValue(sid, out var ended)) { ended.Remove(result.RunId); }
            remove--;
        }
    }

    private static LastResultInfo TryRead(string path)
    {
        try { return MessageFraming.Deserialize<LastResultInfo>(File.ReadAllBytes(path)); }
        catch (Exception) { return null; }
    }

    /// <summary>
    /// A stored result of this user: the run with <paramref name="runId"/>, or without one the run
    /// that started last. Null when there is none (also for a run ID that is not valid).
    /// </summary>
    public LastResultInfo Load(string sid, string runId = null)
    {
        lock (_lock)
        {
            if (!IsValidSid(sid)) { return null; }
            if (runId != null)
            {
                if (!IsValidRunId(runId)) { return null; }
                var path = RunPath(sid, runId);
                if (File.Exists(path)) { return TryRead(path); }
                var legacy = TryReadIfExists(LegacyPath(sid));
                return legacy != null && string.Equals(legacy.RunId, runId, StringComparison.Ordinal) ? legacy : null;
            }
            if (_newest.TryGetValue(sid, out var known) && IsValidRunId(known.RunId))
            {
                var path = RunPath(sid, known.RunId);
                if (File.Exists(path)) { return TryRead(path); }
            }
            var newest = NewestOnDisk(sid);
            if (newest != null && IsValidRunId(newest.RunId)) { _newest[sid] = (newest.RunId, newest.StartedUtc); }
            return newest;
        }
    }

    /// <summary>The run ID and start of the user's run that started last, or null; reads at most one file once the store knows it.</summary>
    public (string RunId, string StartedUtc)? Newest(string sid)
    {
        lock (_lock)
        {
            if (!IsValidSid(sid)) { return null; }
            if (_newest.TryGetValue(sid, out var known)) { return known; }
        }
        var result = Load(sid);
        return result == null ? null : (result.RunId, result.StartedUtc);
    }

    /// <summary>Reads every stored result of the user for the one that started last. Caller holds _lock.</summary>
    private LastResultInfo NewestOnDisk(string sid)
    {
        var newest = TryReadIfExists(LegacyPath(sid));
        var folder = RunsFolder(sid);
        if (Directory.Exists(folder))
        {
            foreach (var path in Directory.EnumerateFiles(folder, "*.json"))
            {
                var result = TryRead(path);
                if (result != null && (newest == null || string.CompareOrdinal(result.StartedUtc ?? "", newest.StartedUtc ?? "") > 0)) { newest = result; }
            }
        }
        return newest;
    }

    private static LastResultInfo TryReadIfExists(string path) => File.Exists(path) ? TryRead(path) : null;

    /// <summary>
    /// The user's kept runs that ended and started at or after <paramref name="sinceUtc"/>, newest
    /// first. Reads the stored results once per user; after that it is kept up to date by each save.
    /// </summary>
    public List<OwnRunInfo> Ended(string sid, DateTime sinceUtc)
    {
        var list = new List<OwnRunInfo>();
        lock (_lock)
        {
            if (!IsValidSid(sid)) { return list; }
            if (!_ended.TryGetValue(sid, out var ended))
            {
                ended = new Dictionary<string, OwnRunInfo>(StringComparer.Ordinal);
                var folder = RunsFolder(sid);
                var paths = new List<string>();
                if (Directory.Exists(folder)) { paths.AddRange(Directory.EnumerateFiles(folder, "*.json")); }
                if (File.Exists(LegacyPath(sid))) { paths.Add(LegacyPath(sid)); }
                foreach (var path in paths)
                {
                    var result = TryRead(path);
                    if (result == null || result.InProgress || !IsValidRunId(result.RunId)) { continue; }
                    ended[result.RunId] = new OwnRunInfo { Action = result.Action, RunId = result.RunId, StartedUtc = result.StartedUtc };
                }
                _ended[sid] = ended;
            }
            var since = sinceUtc.ToString("o", CultureInfo.InvariantCulture);
            foreach (var run in ended.Values)
            {
                if (string.CompareOrdinal(run.StartedUtc ?? "", since) >= 0) { list.Add(run); }
            }
        }
        list.Sort((a, b) => string.CompareOrdinal(b.StartedUtc ?? "", a.StartedUtc ?? ""));
        return list;
    }

    /// <summary>
    /// Marks every stored result that is still "in progress" as <see cref="ResultCode.Interrupted"/>,
    /// keeping its records. Called at service start, before any run can begin: a stored run in
    /// progress then belongs to a service process that no longer exists. Returns the changed results.
    /// </summary>
    /// <param name="onProblem">Told about each file that could not be read or rewritten; the others are still handled.</param>
    public List<LastResultInfo> MarkInterrupted(DateTime nowUtc, Action<string> onProblem = null)
    {
        var changed = new List<LastResultInfo>();
        lock (_lock)
        {
            // Runs change from in progress to ended here: the list of ended runs is read again.
            _ended.Clear();
            var files = new List<string>(Directory.EnumerateFiles(_folder, "*.json"));
            foreach (var folder in Directory.EnumerateDirectories(_folder, "*.runs"))
            {
                if (!IsValidSid(Path.GetFileNameWithoutExtension(folder))) { continue; }
                files.AddRange(Directory.EnumerateFiles(folder, "*.json"));
            }
            foreach (var path in files)
            {
                var name = Path.GetFileNameWithoutExtension(path);
                var inRuns = string.Equals(Path.GetExtension(Path.GetDirectoryName(path)), ".runs", StringComparison.OrdinalIgnoreCase);
                if (inRuns ? !IsValidRunId(name) : !IsValidSid(name)) { continue; }
                try
                {
                    var result = MessageFraming.Deserialize<LastResultInfo>(File.ReadAllBytes(path));
                    if (result == null || !result.InProgress) { continue; }
                    result.InProgress = false;
                    result.Result = ResultCode.Interrupted;
                    result.ExitCode = null;
                    result.EndedUtc = nowUtc.ToString("o", CultureInfo.InvariantCulture);
                    byte[] bytes;
                    lock (result.Records) { bytes = MessageFraming.Serialize(result); }
                    Write(path, bytes);
                    changed.Add(result);
                }
                catch (Exception ex)
                {
                    // For example a file left empty or zero-filled by a power loss. It is skipped
                    // (and reads as "no result"); a later run of that user replaces or prunes it.
                    onProblem?.Invoke($"{Path.GetFileName(path)} is unreadable and was skipped ({ex.GetType().Name}).");
                }
            }
        }
        return changed;
    }

    // Next to the stored file: the run ID of the run that produced it. The name has no ".zip", so
    // no produced file can take it.
    private const string OwnerFileName = "run-id";

    private static string OwnerPath(string fileFolder) => Path.Combine(fileFolder, OwnerFileName);

    /// <summary>
    /// Moves a produced file into the user's file folder, replacing the previous one (one file per
    /// user), and notes the run it belongs to, so an older run of the user never gets a newer run's file.
    /// </summary>
    public string StoreFile(string sid, string sourcePath, string fileName, string runId)
    {
        lock (_lock)
        {
            var folder = FileFolder(sid);
            if (Directory.Exists(folder)) { FileSystemSafety.DeleteTreeNoFollow(folder); }
            Directory.CreateDirectory(folder);
            // The run marker first: a file that is in place always names its run (a marker without the file finds nothing).
            Write(OwnerPath(folder), System.Text.Encoding.ASCII.GetBytes(CheckRunId(runId)));
            var target = Path.Combine(folder, fileName);
            File.Move(sourcePath, target);
            return target;
        }
    }

    /// <summary>
    /// The user's stored file by its name; with <paramref name="runId"/> only when it is that run's
    /// file (the folder holds the file of the user's last run that produced one). Null otherwise.
    /// </summary>
    public string GetFile(string sid, string fileName, string runId = null)
    {
        if (string.IsNullOrEmpty(fileName) || !IsValidSid(sid)) { return null; }
        lock (_lock)
        {
            var folder = FileFolder(sid);
            var path = Path.Combine(folder, fileName);
            if (!File.Exists(path)) { return null; }
            if (runId == null) { return path; }
            var owner = OwnerPath(folder);
            string stored;
            try { stored = File.Exists(owner) ? File.ReadAllText(owner).Trim() : null; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
            return string.Equals(stored, runId, StringComparison.Ordinal) ? path : null;
        }
    }
}

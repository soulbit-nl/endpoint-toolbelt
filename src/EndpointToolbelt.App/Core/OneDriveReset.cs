using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;

namespace EndpointToolbelt.App.Core;

/// <summary>How a started program went: Windows did not start it, it ended, or it still ran when the wait was over.</summary>
public enum ProgramRun
{
    NotStarted,
    Exited,
    StillRunning,
}

/// <summary>The OneDrive sync app as the reset needs it; the real one is <see cref="OneDriveOnThisPc"/>, tests use a fake.</summary>
public interface IOneDrive
{
    /// <summary>The full path of OneDrive.exe in one of the places Microsoft documents, or null when it is not installed.</summary>
    string Find();

    /// <summary>OneDrive runs in this user's session.</summary>
    bool IsRunning();

    /// <summary>The OneDrive processes in this user's session now, each as its ID and start time, so a new one is told from one that ran before.</summary>
    IReadOnlyCollection<string> Running();

    /// <summary>Starts the program with these arguments as the user and waits at most <paramref name="wait"/> for it to end.</summary>
    ProgramRun Start(string path, string arguments, TimeSpan wait);

    /// <summary>Waits until a OneDrive runs in this session that is not one of <paramref name="before"/>, at most <paramref name="limit"/>; true when one does.</summary>
    bool WaitUntilRunning(TimeSpan limit, IReadOnlyCollection<string> before);
}

/// <summary>
/// OneDrive as Microsoft's "Reset OneDrive" article names it, read-only until the user confirms:
/// <c>%LOCALAPPDATA%\Microsoft\OneDrive\onedrive.exe</c> (per user), then the per-machine installs under
/// Program Files and Program Files (x86). Only an existing file counts. When OneDrive runs in this
/// session from one of those places, that install is the one reset: a device with a per-machine
/// install (common on a virtual desktop) can keep an old per-user copy that is not the OneDrive in use.
/// </summary>
public sealed class OneDriveOnThisPc : IOneDrive
{
    private const string ProcessName = "OneDrive";

    public string Find()
    {
        var programFiles = Environment.GetEnvironmentVariable("ProgramW6432");
        if (string.IsNullOrEmpty(programFiles)) { programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles); }
        var documented = new List<string>();
        foreach (var root in new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "OneDrive"),
            Path.Combine(programFiles, "Microsoft OneDrive"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Microsoft OneDrive"),
        })
        {
            if (string.IsNullOrEmpty(root) || !Path.IsPathRooted(root)) { continue; }
            var path = OfficeSafeMode.CleanPath(Path.Combine(root, "OneDrive.exe"));
            if (path != null) { documented.Add(path); }
        }
        return Choose(documented, RunningPaths());
    }

    /// <summary>
    /// The install to reset: the first documented one that runs in this session, else the first
    /// documented one. A running OneDrive from anywhere else is never used.
    /// </summary>
    internal static string Choose(IReadOnlyList<string> documented, IEnumerable<string> running)
    {
        var inUse = new HashSet<string>(running ?? Enumerable.Empty<string>(), StringComparer.OrdinalIgnoreCase);
        return documented.FirstOrDefault(inUse.Contains) ?? (documented.Count > 0 ? documented[0] : null);
    }

    /// <summary>The full paths of the OneDrive processes in this user's session (those that can be read).</summary>
    private static List<string> RunningPaths()
    {
        int session;
        using (var self = Process.GetCurrentProcess()) { session = self.SessionId; }
        var paths = new List<string>();
        foreach (var p in Process.GetProcessesByName(ProcessName))
        {
            using (p)
            {
                if (p.SessionId != session) { continue; }
                try { if (p.MainModule?.FileName is string file) { paths.Add(file); } }
                catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or NotSupportedException) { }
            }
        }
        return paths;
    }

    public bool IsRunning() => Running().Count > 0;

    public IReadOnlyCollection<string> Running()
    {
        int session;
        using (var self = Process.GetCurrentProcess()) { session = self.SessionId; }
        var running = new List<string>();
        foreach (var p in Process.GetProcessesByName(ProcessName))
        {
            using (p)
            {
                if (p.SessionId != session) { continue; }
                // A process ID can be used again once its process ended; with the start time it names one process.
                string started;
                try { started = p.StartTime.ToUniversalTime().Ticks.ToString(CultureInfo.InvariantCulture); }
                catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or NotSupportedException) { started = "?"; }
                running.Add(p.Id.ToString(CultureInfo.InvariantCulture) + "@" + started);
            }
        }
        return running;
    }

    public ProgramRun Start(string path, string arguments, TimeSpan wait)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo(path, arguments ?? "") { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(path) ?? "" });
            if (process == null) { return ProgramRun.NotStarted; }
            if (wait <= TimeSpan.Zero) { return ProgramRun.StillRunning; }
            return process.WaitForExit((int)Math.Min(int.MaxValue, wait.TotalMilliseconds)) ? ProgramRun.Exited : ProgramRun.StillRunning;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or FileNotFoundException)
        {
            return ProgramRun.NotStarted;
        }
    }

    public bool WaitUntilRunning(TimeSpan limit, IReadOnlyCollection<string> before)
    {
        var clock = Stopwatch.StartNew();
        while (true)
        {
            if (Running().Any(p => !before.Contains(p))) { return true; }
            if (clock.Elapsed >= limit) { return false; }
            Thread.Sleep(TimeSpan.FromSeconds(5));
        }
    }
}

/// <summary>How a OneDrive reset went. Every reset that ran is "Reset requested"; whether files sync again is a separate outcome that is never claimed.</summary>
public enum OneDriveResetResult
{
    /// <summary>The reset ran and OneDrive started again by itself.</summary>
    ResetRequested,

    /// <summary>The reset ran; OneDrive did not start again within the wait, so the app started it.</summary>
    ResetRequestedStarted,

    /// <summary>The reset ran; OneDrive did not start again and Windows did not start it either.</summary>
    ResetRequestedNotRunning,
    NotInstalled,

    /// <summary>Windows did not start <c>onedrive.exe /reset</c>: nothing was reset.</summary>
    CouldNotReset,

    /// <summary>The reset command still ran when the wait was over: the reset is under way, a restart was not observed.</summary>
    ResetStillRunning,

    /// <summary>
    /// The reset command ended, but the OneDrive that ran before it still runs and no new one started:
    /// a reset closes OneDrive, so this one did not take place (OneDrive itself says it could not reset).
    /// </summary>
    NotReset,
}

/// <summary>One OneDrive reset: the result only; no account, path or file name.</summary>
public sealed class OneDriveResetOutcome
{
    public OneDriveResetResult Result { get; set; }
    public DateTime StartedUtc { get; set; }
    public DateTime EndedUtc { get; set; }
}

/// <summary>
/// "OneDrive doesn't sync": Microsoft's documented reset, <c>onedrive.exe /reset</c>, run as the
/// user after a confirmation (Cancel is its default), then OneDrive started again when it did not
/// restart itself within a few minutes, as the article says to do by hand. A paused OneDrive has no
/// documented user-level resume command, so the path says how to resume it from its icon instead.
/// </summary>
public static class OneDriveReset
{
    public const string ProblemTitle = "OneDrive doesn't sync";
    public const string ProblemSubtitle = "Files stay on 'pending' or show red crosses";
    public const string ToolName = "Reset OneDrive";
    public const string ShortName = "OneDrive";
    public const string HistoryName = "ResetOneDrive";
    public const string Argument = "/reset";
    public const string NotInstalledText = "Not available: OneDrive is not installed on this PC";

    /// <summary>How long the reset command itself may take before the app stops waiting for it.</summary>
    public static readonly TimeSpan ResetWait = TimeSpan.FromMinutes(2);

    /// <summary>How long OneDrive gets to start again by itself ("a few minutes") before the app starts it.</summary>
    public static readonly TimeSpan RestartWait = TimeSpan.FromMinutes(3);

    /// <summary>The confirmation's text, word for word.</summary>
    public const string ConfirmText = "Every OneDrive account on this PC, work and personal, connects again and syncs from the start. Your files stay where they are. This can take a while. " + ConnectionNeeds.OneDrive;

    /// <summary>The path's line about a paused OneDrive: no documented command resumes it, so the icon's own steps.</summary>
    public const string ResumeHint = "Try this first: select the cloud icon next to the clock. If it says that syncing is paused, resume it there. If it says that you are not signed in or that OneDrive is full, solve that first.";

    /// <summary>Runs the reset after the user confirmed; <paramref name="waiting"/> is told when the app waits for OneDrive to start again.</summary>
    public static OneDriveResetOutcome Run(IOneDrive oneDrive, Func<DateTime> utcNow = null, Action waiting = null)
    {
        var now = utcNow ?? (() => DateTime.UtcNow);
        var outcome = new OneDriveResetOutcome { StartedUtc = now() };
        OneDriveResetOutcome End(OneDriveResetResult result)
        {
            outcome.Result = result;
            outcome.EndedUtc = now();
            return outcome;
        }
        var path = oneDrive.Find();
        if (path == null) { return End(OneDriveResetResult.NotInstalled); }
        var before = oneDrive.Running();
        var reset = oneDrive.Start(path, Argument, ResetWait);
        if (reset == ProgramRun.NotStarted) { return End(OneDriveResetResult.CouldNotReset); }
        // The reset command still running counts as OneDrive running: no second instance is started,
        // and since no restart was observed, none is claimed.
        if (reset == ProgramRun.StillRunning) { return End(OneDriveResetResult.ResetStillRunning); }
        waiting?.Invoke();
        if (oneDrive.WaitUntilRunning(RestartWait, before)) { return End(OneDriveResetResult.ResetRequested); }
        // No new OneDrive: when the one from before the reset still runs, it was never closed, so nothing was reset.
        if (before.Count > 0 && oneDrive.Running().Any(before.Contains)) { return End(OneDriveResetResult.NotReset); }
        return End(oneDrive.Start(path, "", TimeSpan.Zero) == ProgramRun.NotStarted ? OneDriveResetResult.ResetRequestedNotRunning : OneDriveResetResult.ResetRequestedStarted);
    }

    public static string Slug(OneDriveResetResult result) => result switch
    {
        OneDriveResetResult.ResetRequested => "reset-requested",
        OneDriveResetResult.ResetRequestedStarted => "reset-requested-started",
        OneDriveResetResult.ResetRequestedNotRunning => "reset-requested-not-running",
        OneDriveResetResult.NotInstalled => "not-installed",
        OneDriveResetResult.ResetStillRunning => "reset-still-running",
        OneDriveResetResult.NotReset => "not-reset",
        _ => "could-not-reset",
    };

    /// <summary>The history code: 0 reset requested, 1 reset requested and started again, 2 reset requested but not running, 3 not installed, 4 could not reset, 5 the reset still running, 6 not reset (the OneDrive from before still runs).</summary>
    public static int Code(OneDriveResetResult result) => (int)result;

    /// <summary>What OneDrive did after the reset, for the run log: started by itself, started by the app, not running, or none.</summary>
    private static string Restart(OneDriveResetResult result) => result switch
    {
        OneDriveResetResult.ResetRequested => "self",
        OneDriveResetResult.ResetRequestedStarted => "started",
        OneDriveResetResult.ResetRequestedNotRunning => "failed",
        OneDriveResetResult.ResetStillRunning => "not-observed",
        OneDriveResetResult.NotReset => "old-running",
        _ => "none",
    };

    public static string ResultWords(string slug) => slug switch
    {
        "reset-requested" => "reset requested",
        "reset-requested-started" => "reset requested, OneDrive started again",
        "reset-requested-not-running" => "reset requested, OneDrive not running",
        "not-installed" => "not installed",
        "could-not-reset" => "could not reset",
        "reset-still-running" => "reset requested, still running",
        "not-reset" => "not reset, OneDrive kept running",
        _ => null,
    };

    /// <summary>The outcome in a few words, for Recent runs and the tool's row.</summary>
    public static string OutcomeWords(OneDriveResetResult result) => result switch
    {
        OneDriveResetResult.NotInstalled => "Not installed",
        OneDriveResetResult.CouldNotReset => "Could not reset",
        OneDriveResetResult.NotReset => "Not reset",
        _ => "Reset requested",
    };

    public static string HistoryResult(OneDriveResetOutcome outcome, string runId)
        => Code(outcome.Result).ToString(CultureInfo.InvariantCulture) + "|" + (string.IsNullOrEmpty(runId) ? "none" : runId) + "|" + Slug(outcome.Result);

    /// <summary>The run log line: the switch, the restart and the result; never an account, a path or a file name.</summary>
    public static string LogLine(OneDriveResetOutcome outcome, string runId)
        => string.Format(CultureInfo.InvariantCulture, "ONEDRIVE run={0} time={1:yyyy-MM-ddTHH:mm:ss.fffZ} context=user-app switch={2} restart={3} result={4}",
            string.IsNullOrEmpty(runId) ? "none" : runId, outcome.EndedUtc, Argument, Restart(outcome.Result), Slug(outcome.Result));

    /// <summary>The status, its tone and the card: "Reset requested", never that files sync again.</summary>
    public static (string Status, Tone Tone, ResultCard Card) Present(OneDriveResetOutcome outcome)
    {
        // OneDrive starts again also after a reset it could not do, and says so only in its own window: the
        // card never claims the reset worked.
        const string Syncing = "Whether the reset worked, OneDrive itself shows: after a reset it syncs every account again from the start, and files stay where they are. Whether a file that was stuck uploads now is not known yet.";
        const string Check = "Select the cloud icon next to the clock. If it says it couldn't reset, quit OneDrive from its settings and use Reset OneDrive again. If files still do not sync, contact your IT support and give them Copy details for IT.";
        ResultCard Requested(string detail, string next, string support = "") => new()
        {
            Kind = CardKind.Info,
            Word = "REQUESTED",
            Title = "Reset requested: OneDrive",
            Detail = detail,
            NextStep = next,
            Support = support,
        };
        switch (outcome.Result)
        {
            case OneDriveResetResult.ResetRequested:
                return ("OneDrive reset requested. It syncs all accounts again from the start; this can take a while.", Tone.Neutral,
                    Requested("The reset ran and OneDrive started again. " + Syncing, Check));
            case OneDriveResetResult.ResetStillRunning:
                return ("OneDrive reset requested. The reset was still running when this app stopped waiting; whether OneDrive started again was not seen.", Tone.Neutral,
                    Requested("The reset was still running after " + Words.Count((int)ResetWait.TotalMinutes, "minute") + ", so this app did not start a second OneDrive. Whether OneDrive started again was not seen. " + Syncing,
                        "Wait a few minutes, then look for the OneDrive icon next to the clock. If it is not there, type OneDrive in the Start menu search and open the OneDrive app. If files still do not sync, contact your IT support and give them Copy details for IT.",
                        "onedrive.exe /reset still ran in the user's context when the app's wait ended; no second instance was started and no restart was observed."));
            case OneDriveResetResult.ResetRequestedStarted:
                return ("OneDrive reset requested and OneDrive started again. It syncs all accounts again from the start.", Tone.Neutral,
                    Requested("The reset ran; OneDrive did not start again by itself within a few minutes, so it was started. " + Syncing, Check));
            case OneDriveResetResult.ResetRequestedNotRunning:
                return ("OneDrive reset requested, but OneDrive is not running. Start OneDrive from the Start menu.", Tone.Warning,
                    ResultCard.From(FindingSeverity.Warning, "OneDrive is not running after the reset",
                        "The reset ran, but OneDrive did not start again and Windows did not start it either. Files stay where they are.",
                        "Type OneDrive in the Start menu search and open the OneDrive app. If it does not start, contact your IT support and give them Copy details for IT.",
                        "onedrive.exe /reset ran in the user's context; OneDrive did not restart and a plain start failed."));
            case OneDriveResetResult.NotReset:
                return ("OneDrive was not reset: it kept running, so the reset did not take place. Nothing was changed.", Tone.Warning,
                    ResultCard.From(FindingSeverity.Warning, "OneDrive was not reset",
                        "The reset ran, but OneDrive was not closed and started again, so it did not reset. OneDrive may say it couldn't reset. Files stay where they are.",
                        "Quit OneDrive from its icon next to the clock (Settings, then Pause syncing, then Quit OneDrive), then use Reset OneDrive again. If it does not reset again, contact your IT support and give them Copy details for IT.",
                        "onedrive.exe /reset ended in the user's context, but the OneDrive process that ran before it still ran after the wait and no new one started."));
            case OneDriveResetResult.NotInstalled:
                return (NotInstalledText + ".", Tone.Neutral,
                    ResultCard.From(FindingSeverity.Info, NotInstalledText, "The OneDrive sync app is not in any of the places Microsoft documents. Nothing was changed."));
            default:
                return ("OneDrive could not be reset: Windows did not start the reset. Nothing was changed.", Tone.Error,
                    ResultCard.From(FindingSeverity.Error, "OneDrive could not be reset", "Windows did not start the reset. Nothing was changed.",
                        "Restart the device and try again. If it repeats, contact your IT support and give them Copy details for IT.",
                        "OneDrive is installed, but starting onedrive.exe /reset failed in the user's context."));
        }
    }
}

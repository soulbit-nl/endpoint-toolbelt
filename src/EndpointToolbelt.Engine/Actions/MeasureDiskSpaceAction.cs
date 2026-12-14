using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using EndpointToolbelt.Engine.Disk;
using EndpointToolbelt.Platform;

namespace EndpointToolbelt.Engine.Actions;

/// <summary>
/// The sizes of the folders the caller may not open, for Analyze disk space (see
/// <see cref="DiskMeasure"/>): the request names the folders the app's own scan could not open, and
/// the engine measures those it may name to the caller. Read-only: it lists folders and reads their
/// security descriptors, and changes nothing. It runs below normal priority, and in the background
/// (the lowest priority for processor, disk and memory) when the request asks for it. Each folder
/// comes back as one "disk-closed" record with its path and size; the run ends with one
/// "disk-measure" record of counts. Nothing about the folders goes to the engine log.
/// </summary>
public sealed class MeasureDiskSpaceHandler : IActionHandler
{
    /// <summary>
    /// The characters of folder records one run writes at most: the service keeps a run's records up
    /// to a size, and this leaves room for the summary and the findings.
    /// </summary>
    internal const int RecordBudgetChars = 200 * 1024;

    // A record's fields and names besides its path (a path's backslashes are escaped, so it counts twice).
    private const int RecordOverheadChars = 160;

    /// <summary>Makes the reader for a run; tests hand in one of their own.</summary>
    internal Func<RunContext, IMeasureSource> CreateSource { get; set; } = run => new NativeMeasureSource(run.CallerSid, run.CallerGroups);

    /// <summary>The drive is a fixed local drive with a file system that has security descriptors.</summary>
    internal Func<string, bool> IsFixedDrive { get; set; } = root =>
    {
        try
        {
            var drive = new DriveInfo(root);
            return drive.DriveType == DriveType.Fixed && drive.IsReady &&
                (string.Equals(drive.DriveFormat, "NTFS", StringComparison.OrdinalIgnoreCase) || string.Equals(drive.DriveFormat, "ReFS", StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException)
        {
            return false;
        }
    };

    /// <summary>Lowers the engine's own priority for the run; true asks for background priority. Tests hand in their own.</summary>
    internal Action<bool> LowerPriority { get; set; } = EnginePriority.Lower;

    /// <summary>The closed folders for the caller (other profiles, profile storage).</summary>
    internal Func<string, System.Collections.Generic.HashSet<string>> ClosedFor { get; set; } = sid => DiskScopes.Closed(sid);

    public int? Run(RunContext run)
    {
        run.StepHeader(1, 1, "Measure the folders you cannot open");
        var root = DiskScopes.RootOf(run.Drive);
        if (root == null || !IsFixedDrive(root))
        {
            run.AddFinding(FindingLevel.Error, "DISKMEASURE-NO-DRIVE", "That drive cannot be measured",
                "Only a fixed local drive with NTFS or ReFS can be measured. Nothing was read.");
            return EngineExitCode.Failed;
        }
        if (EndpointToolbelt.Protocol.MeasurePaths.Problem(run.Drive, run.ClosedPaths) != null)
        {
            run.AddFinding(FindingLevel.Error, "DISKMEASURE-NO-PATHS", "The folders to measure were not named correctly",
                "Only full paths of folders on the chosen drive can be measured, each once. Nothing was read.");
            return EngineExitCode.Failed;
        }
        if (string.IsNullOrEmpty(run.CallerSid) || run.CallerGroups.Count == 0)
        {
            run.AddFinding(FindingLevel.Error, "DISKMEASURE-NO-CALLER", "Your rights could not be read",
                "The sizes follow the rights of the person who asks, and the service could not read them. Nothing was read.");
            return EngineExitCode.Failed;
        }

        // Without the list of other users' folders the engine, which runs as SYSTEM, could not keep out
        // of them: it measures nothing.
        HashSet<string> closed;
        try { closed = ClosedFor(run.CallerSid); }
        catch (DiskScopesUnreadableException ex)
        {
            run.Log("The list of closed folders could not be read: " + (ex.InnerException?.GetType().Name ?? "refused"), LogSeverity.Warning);
            run.AddFinding(FindingLevel.Error, "DISKMEASURE-NO-SCOPES", "The folders of other users could not be told apart",
                "Windows refused to read the list of user profiles or the profile storage settings on this device. Without it no folder is measured, so nothing is shown that belongs to someone else. Nothing was read.");
            return EngineExitCode.Failed;
        }

        LowerPriority(run.Light);

        IMeasureSource source;
        try { source = CreateSource(run); }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or DllNotFoundException or EntryPointNotFoundException)
        {
            run.Log("The access check could not start: " + ex.Message, LogSeverity.Warning);
            run.AddFinding(FindingLevel.Error, "DISKMEASURE-NO-CHECK", "Windows could not check your rights",
                "Without that check no folder is measured, so nothing is shown that you may not see. Nothing was read.");
            return EngineExitCode.Failed;
        }

        // Leave a minute of the service's limit for the records and the summary.
        var budget = TimeSpan.FromMinutes(Math.Max(1, (run.TimeLimitMinutes > 0 ? run.TimeLimitMinutes : 10) - 1));
        var measure = new DiskMeasure(source, closed, () => run.Elapsed > budget);
        using (source) { measure.Measure(root, run.ClosedPaths); }

        // The service keeps a run's records up to a size; the largest folders go first, and the rest
        // are counted as not returned rather than cut off unseen.
        var notReturned = measure.NotReturned;
        var returned = new List<ClosedFolder>();
        var chars = 0;
        foreach (var item in measure.Found.OrderByDescending(f => f.Allocated))
        {
            var size = (item.Path?.Length ?? 0) * 2 + RecordOverheadChars;
            if (chars + size > RecordBudgetChars)
            {
                notReturned++;
                continue;
            }
            chars += size;
            returned.Add(item);
        }
        foreach (var item in returned)
        {
            run.WriteRecord("disk-closed",
                RunContext.Field("path", item.Path),
                RunContext.Field("bytes", item.Allocated),
                RunContext.Field("files", item.Files),
                RunContext.Field("complete", item.Complete));
        }
        var total = returned.Sum(f => f.Allocated);
        run.WriteRecord("disk-measure",
            RunContext.Field("drive", run.Drive),
            RunContext.Field("folders", returned.Count),
            RunContext.Field("notReturned", notReturned),
            RunContext.Field("bytes", total),
            RunContext.Field("cut", measure.Cut),
            RunContext.Field("notMeasured", measure.NotMeasured));
        // Counts only: the folder names stay out of the engine log.
        run.Log(string.Format(CultureInfo.InvariantCulture, "Measured {0} of {1} folders the caller cannot open on {2}, {3} bytes in all; {4} not returned, {5} not measured{6}{7}.",
            returned.Count, run.ClosedPaths.Count, root, total, notReturned, measure.NotMeasured, run.Light ? ", in the background" : "", measure.Cut ? ", stopped on its time limit" : ""));

        if (measure.Cut)
        {
            run.AddFinding(FindingLevel.Warning, "DISKMEASURE-CUT", "The measurement stopped on its time limit",
                "The folders measured until then are shown; the others have no size.");
            return EngineExitCode.Warnings;
        }
        run.AddFinding(FindingLevel.Ok, "DISKMEASURE-DONE", "The folders you cannot open were measured",
            string.Format(CultureInfo.InvariantCulture, "{0} of {1} folders, by name and size only.", measure.Found.Count, run.ClosedPaths.Count));
        return EngineExitCode.Success;
    }
}

/// <summary>The engine's own process priority for a long read-only run.</summary>
internal static class EnginePriority
{
    private const uint BelowNormalPriorityClass = 0x4000;
    private const uint ProcessModeBackgroundBegin = 0x00100000;

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetPriorityClass(IntPtr process, uint priorityClass);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    /// <summary>
    /// Below normal for the processor; with <paramref name="background"/> also the background mode,
    /// which lowers the process's disk and memory priority as well. Best effort: a refusal leaves the
    /// priority as it was.
    /// </summary>
    public static void Lower(bool background)
    {
        var process = GetCurrentProcess();
        SetPriorityClass(process, BelowNormalPriorityClass);
        if (background) { SetPriorityClass(process, ProcessModeBackgroundBegin); }
    }
}

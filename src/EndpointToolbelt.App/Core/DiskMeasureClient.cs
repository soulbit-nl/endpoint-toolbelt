using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using EndpointToolbelt.Protocol;

namespace EndpointToolbelt.App.Core;

/// <summary>The sizes one batch of a measurement gave, as they arrive.</summary>
internal sealed class DiskMeasureBatch
{
    /// <summary>The folders of this batch the service measured (the others of the batch got no size).</summary>
    public List<DiskMeasured> Measured { get; set; } = new();

    /// <summary>The folders asked for so far, this batch included, and in all.</summary>
    public int Done { get; set; }
    public int Total { get; set; }

    /// <summary>Why this batch gave no sizes and the measurement stops, in the user's words; null when it went well.</summary>
    public string Note { get; set; }
}

/// <summary>
/// Asks the service for the sizes of the folders the user may not open (the read-only action
/// Measure disk space) and turns its records into <see cref="DiskMeasured"/> items. The app names
/// the closed folders its own scan found; the service measures only those it may name to the user,
/// by name and size only. The folders go in batches, one request each, so sizes come in while the
/// rest is still measured, the user can stop between two batches, and the place the run takes
/// in the service's read pool is free for other callers in between.
/// </summary>
internal static class DiskMeasureClient
{
    /// <summary>The folders one request names at most (the service takes up to <see cref="MeasurePaths.MaxPerRequest"/>).</summary>
    public const int BatchSize = 50;

    // Room in a request for its other fields (the nonce, the flags) besides the paths.
    private const int RequestReserveBytes = 4 * 1024;

    /// <summary>
    /// The closed folders of a scan to ask for, without a size yet: the folders in the largest
    /// parents first, otherwise in the order the scan found them. A drive's root is left out.
    /// </summary>
    public static List<string> PathsToMeasure(IEnumerable<DiskNode> closed) =>
        closed?.Where(c => c != null && !c.Measured && c.Path != null && c.Path.Length > 3)
            .Select((c, i) => (Node: c, Index: i))
            .OrderByDescending(x => x.Node.Parent?.Allocated ?? 0)
            .ThenBy(x => x.Index)
            .Select(x => x.Node.Path)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList() ?? new List<string>();

    /// <summary>
    /// The paths in batches the service accepts: at most <see cref="BatchSize"/> each, and each
    /// request within the service's size limit. A path the service would refuse (not a plain full path on
    /// <paramref name="letter"/>, or too long to send) is left out and keeps no size.
    /// </summary>
    public static List<List<string>> Batches(string letter, IEnumerable<string> paths)
    {
        var batches = new List<List<string>>();
        var current = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in paths ?? Enumerable.Empty<string>())
        {
            if (!MeasurePaths.IsValid(letter, path) || !seen.Add(path)) { continue; }
            if (!Fits(letter, new List<string> { path })) { continue; }
            current.Add(path);
            if (current.Count > BatchSize || !Fits(letter, current))
            {
                current.RemoveAt(current.Count - 1);
                batches.Add(current);
                current = new List<string> { path };
            }
        }
        if (current.Count > 0) { batches.Add(current); }
        return batches;
    }

    private static bool Fits(string letter, List<string> paths) =>
        MessageFraming.Serialize(new Request { Type = RequestType.RunAction, Action = ToolbeltAction.MeasureDiskSpace, Drive = letter, ClosedPaths = paths, Light = true }).Length
            <= ProtocolInfo.MaxRequestBytes - RequestReserveBytes;

    /// <summary>
    /// Measures <paramref name="closedPaths"/> on <paramref name="drive"/> ("C:\" or "C") batch by
    /// batch, and returns every size that came back. Each batch is reported through
    /// <paramref name="progress"/> as it arrives. <paramref name="light"/> is read before each batch,
    /// so a switch to background measuring holds from the next batch on. <paramref name="token"/>
    /// stops the measurement between two batches. <paramref name="note"/> says why sizes are missing,
    /// in the user's words; null when every batch went well.
    /// </summary>
    public static List<DiskMeasured> Ask(IServiceGateway gateway, string drive, IReadOnlyList<string> closedPaths, Func<bool> light,
        IProgress<DiskMeasureBatch> progress, CancellationToken token, out string note)
    {
        note = null;
        var all = new List<DiskMeasured>();
        var letter = drive?.TrimEnd('\\', ':');
        if (gateway == null || letter == null || letter.Length != 1)
        {
            note = "the service was not asked";
            return all;
        }
        var batches = Batches(letter, closedPaths);
        var total = batches.Sum(b => b.Count);
        var done = 0;
        foreach (var batch in batches)
        {
            if (token.IsCancellationRequested)
            {
                note = "the measurement was stopped";
                break;
            }
            var outcome = gateway.Run(ToolbeltAction.MeasureDiskSpace, false, 0, null, out _, drive: letter, closedPaths: batch, light: light?.Invoke() == true);
            var items = Read(outcome);
            done += batch.Count;
            all.AddRange(items);
            var why = Why(outcome);
            progress?.Report(new DiskMeasureBatch { Measured = items, Done = done, Total = total, Note = why });
            if (why != null)
            {
                // The next batch would meet the same refusal (busy, rate limit, switched off, no check).
                note = why;
                break;
            }
        }
        return all;
    }

    /// <summary>The measured folders in a run's records.</summary>
    public static List<DiskMeasured> Read(RunOutcome outcome) =>
        outcome?.Records?.Where(r => r.Type == "disk-closed" && !string.IsNullOrEmpty(r.Path) && r.Bytes.HasValue && r.Bytes.Value >= 0)
            .Select(r => new DiskMeasured { Path = r.Path, Allocated = r.Bytes.Value, Files = Math.Max(0, r.Files ?? 0), Complete = r.Complete ?? true })
            .ToList() ?? new List<DiskMeasured>();

    /// <summary>Why no size came back, in the user's words; null when the run went well.</summary>
    public static string Why(RunOutcome outcome)
    {
        if (outcome == null) { return "the service did not answer"; }
        switch (outcome.Result)
        {
            case ResultCode.Completed:
                return outcome.ExitCode == EngineExitCode.Success || outcome.ExitCode == EngineExitCode.Warnings ? null : "the service could not measure them";
            case ResultCode.ToolSwitchedOff:
                return "your organization has switched this off";
            case ResultCode.Busy:
                return "the service is busy with another action";
            case ResultCode.RateLimited:
                return "the measuring limit for this hour is used up";
            case ResultCode.ServiceUnavailable:
            case ResultCode.ServerIdentityMismatch:
                return "the service is not available";
            default:
                return "the service refused it";
        }
    }
}

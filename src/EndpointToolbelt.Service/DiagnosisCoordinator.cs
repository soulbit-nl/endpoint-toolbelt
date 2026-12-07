using System;
using System.IO;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Threading;
using EndpointToolbelt.Protocol;
using EndpointToolbelt.Service.Engine;

namespace EndpointToolbelt.Service;

public sealed partial class ActionCoordinator
{
    internal event Action<Rules.CallerContext, Request, string, DateTime> RetryStarted;

    /// <summary>One device diagnosis in progress: a read in the pool of <see cref="ActionConflicts"/>.</summary>
    internal sealed class DiagnosisRun
    {
        public DiagnosisRun(string sid, string runId, string tempFolder)
        {
            Sid = sid;
            RunId = runId;
            TempFolder = tempFolder;
        }

        public string Sid { get; }

        /// <summary>Unique among the runs in progress.</summary>
        public string RunId { get; }

        /// <summary>The run's own temp folder below the work folder, named after <see cref="RunId"/>.</summary>
        public string TempFolder { get; }
        public CancellationTokenSource Cancellation { get; } = new();
    }

    /// <summary>The device diagnoses in progress; at most one per caller SID.</summary>
    private readonly System.Collections.Generic.List<DiagnosisRun> _diagnosisRuns = new();

    /// <summary>The device diagnosis in progress of this caller, or null. Caller holds _lock.</summary>
    private DiagnosisRun DiagnosisOf(string sid)
    {
        foreach (var run in _diagnosisRuns)
        {
            if (string.Equals(run.Sid, sid, StringComparison.OrdinalIgnoreCase)) { return run; }
        }
        return null;
    }

    /// <summary>A device diagnosis is going on now (for the status).</summary>
    public bool DeviceDiagnosisRunning()
    {
        lock (_lock) { return _diagnosisRuns.Count > 0; }
    }

    /// <summary>
    /// Takes a place in the read pool for a device diagnosis of this caller: Busy while the service
    /// stops, the caller runs something, a conflicting change runs or the pool is full (checked
    /// before the rate-limit token is taken); RateLimited after too many reads.
    /// </summary>
    internal ResultCode ReserveDiagnosis(string sid, out DiagnosisRun reservation)
    {
        reservation = null;
        lock (_lock)
        {
            if (_stopping || BusyReason(null, sid, out _) != null) return ResultCode.Busy;
            if (!_readOnlyLimiter.TryAcquire(sid, Rules.RequestPolicy.ReadOnlyRateLimitPerHour)) return ResultCode.RateLimited;
            var runId = NewUniqueRunId();
            reservation = new DiagnosisRun(sid, runId, Path.Combine(_paths.WorkFolder, "diagnosis-" + runId));
            _diagnosisRuns.Add(reservation);
            _idle.Reset();
            return ResultCode.Accepted;
        }
    }

    internal void ReleaseDiagnosis(DiagnosisRun reservation)
    {
        if (reservation == null) return;
        lock (_lock)
        {
            if (!_diagnosisRuns.Remove(reservation)) return;
            reservation.Cancellation.Dispose();
            SetIdleIfNothingRuns();
        }
    }

    internal DiagnosisAnalysis ReadDiagnosis(DiagnosisRun reservation, string id, string scopeSid, int depthSteps, DateTime cutoffUtc)
    {
        if (_validateEngine(_paths.EngineExecutable) != null) throw new InvalidDataException("Engine validation failed.");
        // Each diagnosis has a temp folder of its own: several reads run at once, and one must never
        // see or clean up another's files.
        var tempFolder = reservation.TempFolder;
        Directory.CreateDirectory(tempFolder);
        try { return ReadDiagnosisIn(tempFolder, id, scopeSid, depthSteps, cutoffUtc, reservation.Cancellation.Token); }
        finally
        {
            try { EndpointToolbelt.Platform.FileSystemSafety.DeleteTreeNoFollow(tempFolder); }
            catch (Exception ex) { _log.Warn($"Diagnosis {reservation.RunId}: could not remove the temp folder: {ex.Message}"); }
        }
    }

    private DiagnosisAnalysis ReadDiagnosisIn(string tempFolder, string id, string scopeSid, int depthSteps, DateTime cutoffUtc, CancellationToken cancellation)
    {
        var start = EngineLaunch.CreateDiagnosis(_paths.EngineExecutable, id, tempFolder);
        start.Environment["ENDPOINTTOOLBELT_DIAG_CUTOFF"] = cutoffUtc.ToString("o", System.Globalization.CultureInfo.InvariantCulture);
        start.Environment["ENDPOINTTOOLBELT_DIAG_DEPTH"] = depthSteps.ToString(System.Globalization.CultureInfo.InvariantCulture);
        start.Environment["ENDPOINTTOOLBELT_DIAG_SCOPE"] = scopeSid ?? "";
        start.Environment["ENDPOINTTOOLBELT_DIAG_VERSION"] = _productVersion;
        using var buffer = new MemoryStream();
        bool invalid = false;
        var result = _runner.Run(start, line =>
        {
            if (invalid) return;
            try
            {
                var chunk = MessageFraming.Deserialize<Response>(Encoding.UTF8.GetBytes(line));
                var bytes = Convert.FromBase64String(chunk.Data);
                if (bytes.Length > ProtocolInfo.FileChunkBytes || buffer.Length + bytes.Length > DiagnosisContract.MaxPackageBytes)
                    invalid = true;
                else buffer.Write(bytes, 0, bytes.Length);
            }
            catch (Exception) { invalid = true; }
        }, cancellation);
        if (invalid || result.Outcome != EngineOutcome.Exited || result.ExitCode != 0)
            throw new InvalidDataException("The diagnosis worker did not return a complete snapshot.");
        buffer.Position = 0;
        var serializer = new DataContractJsonSerializer(typeof(DiagnosisAnalysis),
            new DataContractJsonSerializerSettings { UseSimpleDictionaryFormat = true });
        var snapshot = (DiagnosisAnalysis)serializer.ReadObject(buffer);
        if (snapshot?.Header?.AnalysisId != id || snapshot.Events == null ||
            !DiagnosisContract.SupportsSchema(snapshot.Header.SchemaVersion))
            throw new InvalidDataException("Invalid diagnosis snapshot.");
        return snapshot;
    }
}

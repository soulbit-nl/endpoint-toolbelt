using System;
using System.IO;
using EndpointToolbelt.Engine.Ime;
using EndpointToolbelt.Engine.Support;
using EndpointToolbelt.Protocol;

namespace EndpointToolbelt.Engine.Diagnosis;

/// <summary>One read-only analysis inside the service's time-limited engine job.</summary>
internal static class DiagnosisWorker
{
    internal const string Switch = "-ReadDiagnosis";

    /// <summary>
    /// The live answer: the same analysis as the support package's, without the members only the
    /// package carries (an app's name, a setting's CSP path) and without the areas.
    /// </summary>
    internal static DiagnosisAnalysis LiveSnapshot(RunContext run, AppStateReadout apps, string analysisId, int depth, DateTime cutoff)
        => DeviceDiagnosis.Read(run, apps, analysisId, depth, retainConfirmed: true, cutoffUtc: cutoff);

    internal static int Run(string analysisId, TextWriter output)
    {
        if (!DiagnosisParameters.IsAnalysisId(analysisId)) return EngineExitCode.InvalidAction;
        var run = new RunContext(new EngineServices())
        {
            CallerSid = Environment.GetEnvironmentVariable("ENDPOINTTOOLBELT_DIAG_SCOPE") ?? "",
            ProductVersion = Environment.GetEnvironmentVariable("ENDPOINTTOOLBELT_DIAG_VERSION") ?? "",
        };
        AppStateReadout apps;
        try { apps = AppState.Read(run); }
        catch (Exception) { apps = null; }
        if (!int.TryParse(Environment.GetEnvironmentVariable("ENDPOINTTOOLBELT_DIAG_DEPTH"), out var depth) || depth < 1 || depth > 16)
            return EngineExitCode.InvalidAction;
        if (!DateTime.TryParseExact(Environment.GetEnvironmentVariable("ENDPOINTTOOLBELT_DIAG_CUTOFF"), "o",
            System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.RoundtripKind, out var cutoff))
            return EngineExitCode.InvalidAction;
        var snapshot = LiveSnapshot(run, apps, analysisId, depth, cutoff);
        using var buffer = new MemoryStream();
        DiagnosisSnapshot.Write(buffer, snapshot);
        var bytes = buffer.ToArray();
        for (int i = 0; i < bytes.Length; i += ProtocolInfo.FileChunkBytes)
        {
            var data = Convert.ToBase64String(bytes, i, Math.Min(ProtocolInfo.FileChunkBytes, bytes.Length - i));
            output.WriteLine("{\"Data\":\"" + data + "\"}");
        }
        return EngineExitCode.Success;
    }
}

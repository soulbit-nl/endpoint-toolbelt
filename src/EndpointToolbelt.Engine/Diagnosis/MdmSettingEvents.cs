using System;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using EndpointToolbelt.Engine.Ime;
using EndpointToolbelt.Platform;
using EndpointToolbelt.Protocol;

namespace EndpointToolbelt.Engine.Diagnosis;

internal static class MdmSettingEvents
{
    internal static DiagnosisEvent Recognise(MdmEvent record, Guid enrollment, int? writerSession, string generation) =>
        Recognise(record, enrollment, writerSession, generation, out _);

    /// <summary>As above; <paramref name="path"/> is the setting's CSP path when it was recognised, else null.</summary>
    internal static DiagnosisEvent Recognise(MdmEvent record, Guid enrollment, int? writerSession, string generation, out string path)
    {
        path = null;
        if (record == null || record.Id != 404 || record.Level != 2 || record.RecordId <= 0 ||
            writerSession.HasValue && writerSession.Value != 0 || string.IsNullOrEmpty(generation)) return null;

        var csp = record.Field("CSPURI");
        if (csp == null || csp.Length > 8192 || !csp.StartsWith("./Device/Vendor/MSFT/", StringComparison.OrdinalIgnoreCase) ||
            MdmSettingEvidence.KnownHarmless(csp)) return null;
        if (!Guid.TryParse(record.Field("EnrollmentID"), out var observed) || observed != enrollment) return null;
        var operation = record.Field("CommandType")?.ToLowerInvariant();
        if (operation != "add" && operation != "replace" && operation != "delete" &&
            operation != "exec" && operation != "get") return null;

        using var sha = SHA256.Create();
        var digest = sha.ComputeHash(Encoding.UTF8.GetBytes(csp));
        var hash = BitConverter.ToString(digest, 0, 16).Replace("-", "").ToLowerInvariant();
        var item = new DiagnosisEvent
        {
            EventId = "mdm_" + record.RecordId.ToString(CultureInfo.InvariantCulture),
            SubjectKey = "setting:" + enrollment.ToString("D") + ":" + hash + ":" + operation,
            AttemptId = "",
            Utc = record.TimeCreatedUtc.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture),
            SourceOrder = record.RecordId,
            Source = "mdmAdminLog",
            SourceRef = new DiagnosisSourceReference { Channel = Mdm.AdminLog, Generation = generation, RecordId = record.RecordId },
            Phase = "apply",
            Outcome = "failed",
            RuleId = "mdmAdmin.settingFailed",
            Confidence = writerSession.HasValue ? "high" : "low",
        };
        item.Parts.Add(new DiagnosisPart { Kind = "operation", Value = operation });
        path = csp;
        return item;
    }
}

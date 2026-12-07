using System;
using System.Globalization;
using EndpointToolbelt.Engine.Ime;
using EndpointToolbelt.Protocol;

namespace EndpointToolbelt.Engine.Diagnosis;

/// <summary>Projects the visible registry readout into facts without copying raw registry values.</summary>
internal static class AppStateEvidence
{
    internal static DiagnosisEvent Recognise(AppStateRow row, string visibleUserScope, int sourceOrder)
    {
        if (row == null || !Guid.TryParseExact(row.AppId, "D", out var appId) ||
            !row.KeyWrittenUtc.HasValue || sourceOrder < 0) return null;

        var device = row.ScopeId == AppState.DeviceScopeId;
        if (!device && (!Guid.TryParseExact(visibleUserScope, "D", out var userId) ||
            !Guid.TryParseExact(row.ScopeId, "D", out var scopeId) || userId != scopeId)) return null;

        var removing = row.Intent == "Uninstall";
        var phase = removing ? "remove" : "install";
        string outcome;
        if (row.Verdict == "RETRY-HELPS") outcome = "failed";
        else if (row.Verdict == "IN-PROGRESS") outcome = "started";
        else if (row.DesiredState == "Present" && row.ComplianceState == "Detected" ||
                 row.DesiredState == "Absent" && row.ComplianceState == "Not detected")
        {
            phase = "detect";
            outcome = "succeeded";
        }
        else return null;

        var item = new DiagnosisEvent
        {
            EventId = "app_" + sourceOrder.ToString(CultureInfo.InvariantCulture),
            SubjectKey = "app:" + appId.ToString("D") + (device ? ":device" : ":user"),
            AttemptId = "",
            Utc = row.KeyWrittenUtc.Value.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture),
            SourceOrder = sourceOrder,
            Source = "appState",
            SourceRef = new DiagnosisSourceReference { Family = "Win32Apps" },
            Phase = phase,
            Outcome = outcome,
            RuleId = "appState." + phase + "." + outcome,
            Confidence = "high",
        };
        if (outcome == "succeeded")
        {
            item.Parts.Add(new DiagnosisPart { Kind = "revision", Value = row.Revision.ToString(CultureInfo.InvariantCulture) });
            item.Parts.Add(new DiagnosisPart { Kind = "state", Value = row.DesiredState == "Absent" ? "absent" : "present" });
        }
        if (outcome == "failed" && row.ErrorCode?.Length == 10 &&
            row.ErrorCode.StartsWith("0x", StringComparison.OrdinalIgnoreCase) &&
            uint.TryParse(row.ErrorCode.Substring(2), NumberStyles.AllowHexSpecifier,
                CultureInfo.InvariantCulture, out var code))
            item.Parts.Add(new DiagnosisPart { Kind = "code", Value = "0x" + code.ToString("X8", CultureInfo.InvariantCulture) });
        return item;
    }
}

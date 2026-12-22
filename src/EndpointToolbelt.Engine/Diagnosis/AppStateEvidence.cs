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
        // The IME marks the app as failed with a code that does not say whether a retry helps (such as a
        // Store package that is not found): still a failure, with its code, never dropped.
        else if (row.Verdict == "UNKNOWN" && row.ComplianceState == "Error" && HasCode(row)) outcome = "failed";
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
        if (outcome == "failed") AddCode(item, row);
        return item;
    }

    private static bool HasCode(AppStateRow row)
    {
        var probe = new DiagnosisEvent();
        AddCode(probe, row);
        return probe.Parts.Count > 0 && probe.Parts[0].Value != "0x00000000";
    }

    /// <summary>The record's error code, when it is a well-formed 32-bit hex code, as a part of the event.</summary>
    internal static void AddCode(DiagnosisEvent item, AppStateRow row)
    {
        if (row.ErrorCode?.Length == 10 &&
            row.ErrorCode.StartsWith("0x", StringComparison.OrdinalIgnoreCase) &&
            uint.TryParse(row.ErrorCode.Substring(2), NumberStyles.AllowHexSpecifier,
                CultureInfo.InvariantCulture, out var code))
            item.Parts.Add(new DiagnosisPart { Kind = "code", Value = "0x" + code.ToString("X8", CultureInfo.InvariantCulture) });
    }

    /// <summary>
    /// An app whose installer reported success while its detection rule does not find it (the
    /// PACKAGING verdict), as a failed detection; null for any other row or a scope not visible.
    /// Only the support package's analysis uses it, next to the app's checked detection rules.
    /// </summary>
    internal static DiagnosisEvent NotDetected(AppStateRow row, string visibleUserScope, int sourceOrder)
    {
        if (row == null || row.Verdict != "PACKAGING" || !Guid.TryParseExact(row.AppId, "D", out var appId) ||
            !row.KeyWrittenUtc.HasValue || sourceOrder < 0) return null;
        var device = row.ScopeId == AppState.DeviceScopeId;
        if (!device && (!Guid.TryParseExact(visibleUserScope, "D", out var userId) ||
            !Guid.TryParseExact(row.ScopeId, "D", out var scopeId) || userId != scopeId)) return null;
        var item = new DiagnosisEvent
        {
            EventId = "appDetect_" + sourceOrder.ToString(CultureInfo.InvariantCulture),
            SubjectKey = "app:" + appId.ToString("D") + (device ? ":device" : ":user"),
            AttemptId = "",
            Utc = row.KeyWrittenUtc.Value.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture),
            SourceOrder = sourceOrder,
            Source = "appState",
            SourceRef = new DiagnosisSourceReference { Family = "Win32Apps" },
            Phase = "detect",
            Outcome = "failed",
            RuleId = "appState.detect.failed",
            Confidence = "high",
        };
        AddCode(item, row);
        return item;
    }
}

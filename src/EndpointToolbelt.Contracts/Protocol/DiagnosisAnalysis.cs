using System.Collections.Generic;
using System.Runtime.Serialization;

namespace EndpointToolbelt.Protocol;

[DataContract]
public sealed class DiagnosisAnalysis
{
    [DataMember(Name = "header")] public DiagnosisHeader Header { get; set; }
    [DataMember(Name = "issues", EmitDefaultValue = false)] public List<DiagnosisIssue> Issues { get; set; }
    [DataMember(Name = "coverage", EmitDefaultValue = false)] public List<DiagnosisCoverage> Coverage { get; set; }
    [DataMember(Name = "events", EmitDefaultValue = false)] public List<DiagnosisEvent> Events { get; set; }

    /// <summary>
    /// The state of each area of the device (or, in the app's user entry, of the user) with its
    /// verdict and evidence. An addition of schema 1.1: an older answer has none, and the live
    /// diagnosis route leaves it out.
    /// </summary>
    [DataMember(Name = "areas", EmitDefaultValue = false)] public List<DiagnosisArea> Areas { get; set; }
}

/// <summary>
/// One area's state: a stable id (<see cref="DiagnosisAreaIds"/>), a verdict
/// (<see cref="DiagnosisVerdicts"/>), one plain sentence for a technician, at most
/// <see cref="DiagnosisAreaBounds.MaxEvidence"/> evidence parts, when it was measured and the next step.
/// </summary>
[DataContract]
public sealed class DiagnosisArea
{
    [DataMember(Name = "area")] public string Area { get; set; }
    [DataMember(Name = "verdict")] public string Verdict { get; set; } = DiagnosisVerdicts.Unknown;
    [DataMember(Name = "summary")] public string Summary { get; set; } = "";
    [DataMember(Name = "evidence")] public List<DiagnosisPart> Evidence { get; set; } = new();
    [DataMember(Name = "measuredUtc", EmitDefaultValue = false)] public string MeasuredUtc { get; set; }
    [DataMember(Name = "next")] public DiagnosisNext Next { get; set; } = new();

    /// <summary>Adds one evidence part, cleaned and cut to the bounds; a part beyond the limit or without a value is left out.</summary>
    public DiagnosisArea With(string kind, string value)
    {
        var clean = DiagnosisAreaBounds.Clean(value);
        if (clean.Length > 0 && Evidence.Count < DiagnosisAreaBounds.MaxEvidence)
            Evidence.Add(new DiagnosisPart { Kind = DiagnosisAreaBounds.Clean(kind), Value = clean });
        return this;
    }
}

[DataContract]
public sealed class DiagnosisIssue
{
    [DataMember(Name = "subjectKey")] public string SubjectKey { get; set; }
    [DataMember(Name = "type")] public string Type { get; set; }
    [DataMember(Name = "title")] public string Title { get; set; }
    [DataMember(Name = "name")] public string Name { get; set; } = "";
    [DataMember(Name = "revision", EmitDefaultValue = false)] public int? Revision { get; set; }
    [DataMember(Name = "intent", EmitDefaultValue = false)] public string Intent { get; set; }
    [DataMember(Name = "state")] public string State { get; set; }
    [DataMember(Name = "evidenceLevel")] public string EvidenceLevel { get; set; }
    [DataMember(Name = "attempts")] public int Attempts { get; set; }
    [DataMember(Name = "attemptsLowerBound")] public bool AttemptsLowerBound { get; set; }
    [DataMember(Name = "firstFailureUtc")] public string FirstFailureUtc { get; set; }
    [DataMember(Name = "lastFailureUtc")] public string LastFailureUtc { get; set; }
    [DataMember(Name = "eventIds")] public List<string> EventIds { get; set; } = new();
    [DataMember(Name = "lastFailure")] public DiagnosisFailure LastFailure { get; set; }
    [DataMember(Name = "lastConfirmed", EmitDefaultValue = false)] public DiagnosisConfirmation LastConfirmed { get; set; }
    [DataMember(Name = "postCheck", EmitDefaultValue = false)] public DiagnosisPostCheck PostCheck { get; set; }
    [DataMember(Name = "next")] public DiagnosisNext Next { get; set; } = new();

    /// <summary>A configuration setting's readable CSP path, cut to 300 characters (schema 1.1).</summary>
    [DataMember(Name = "settingPath", EmitDefaultValue = false)] public string SettingPath { get; set; }

    /// <summary>An MSI line-of-business app's product code, lower case without braces (schema 1.1).</summary>
    [DataMember(Name = "productCode", EmitDefaultValue = false)] public string ProductCode { get; set; }

    /// <summary>An MSIX line-of-business app's package family name (schema 1.1).</summary>
    [DataMember(Name = "packageFamilyName", EmitDefaultValue = false)] public string PackageFamilyName { get; set; }

    /// <summary>A remediation's failing script exit code; <see cref="DiagnosisFailure.Phase"/> says which script (schema 1.1).</summary>
    [DataMember(Name = "exitCode", EmitDefaultValue = false)] public int? ExitCode { get; set; }

    /// <summary>
    /// A Win32 app that installed but is not detected: each detection rule checked against this
    /// device, read-only (schema 1.2, support package only). Bounded by <see cref="DiagnosisDetectionRuleBounds"/>.
    /// </summary>
    [DataMember(Name = "detectionRules", EmitDefaultValue = false)] public List<DiagnosisDetectionRule> DetectionRules { get; set; }

    /// <summary>When the Intune Management Extension logged the rule list that <see cref="DetectionRules"/> checks (schema 1.2).</summary>
    [DataMember(Name = "detectionRulesUtc", EmitDefaultValue = false)] public string DetectionRulesUtc { get; set; }
}

/// <summary>One detection rule of a Win32 app, checked read-only against this device (schema 1.2).</summary>
[DataContract]
public sealed class DiagnosisDetectionRule
{
    /// <summary>The rule's place in the app's rule list, from 1.</summary>
    [DataMember(Name = "index")] public int Index { get; set; }

    /// <summary>One of <see cref="DiagnosisDetectionRuleKinds.All"/>.</summary>
    [DataMember(Name = "kind")] public string Kind { get; set; }

    /// <summary>What the rule looks for, in words, profile paths shortened.</summary>
    [DataMember(Name = "what")] public string What { get; set; } = "";

    /// <summary>One of <see cref="DiagnosisDetectionRuleResults.All"/>.</summary>
    [DataMember(Name = "result")] public string Result { get; set; }

    /// <summary>What the device holds, in words; a value only where the rule compares it.</summary>
    [DataMember(Name = "found")] public string Found { get; set; } = "";

    /// <summary>Similar keys, paths or value names that do exist, best first; names only, never data.</summary>
    [DataMember(Name = "nearMisses")] public List<string> NearMisses { get; set; } = new();
}

[DataContract]
public sealed class DiagnosisNext
{
    [DataMember(Name = "kind")] public string Kind { get; set; } = "none";
    [DataMember(Name = "action", EmitDefaultValue = false)] public string Action { get; set; }

    /// <summary>For kind "support": one short sentence for the technician. An addition of schema 1.1.</summary>
    [DataMember(Name = "text", EmitDefaultValue = false)] public string Text { get; set; }
}

[DataContract]
public sealed class DiagnosisFailure
{
    [DataMember(Name = "utc")] public string Utc { get; set; }
    [DataMember(Name = "phase")] public string Phase { get; set; }
    [DataMember(Name = "codes")] public List<DiagnosisCode> Codes { get; set; } = new();
    [DataMember(Name = "eventId")] public string EventId { get; set; }
}

[DataContract]
public sealed class DiagnosisCode
{
    [DataMember(Name = "value")] public string Value { get; set; }
    [DataMember(Name = "meaning")] public string Meaning { get; set; } = "";
}

[DataContract]
public sealed class DiagnosisCoverage
{
    [DataMember(Name = "source")] public string Source { get; set; }
    [DataMember(Name = "readOldestUtc", EmitDefaultValue = false)] public string ReadOldestUtc { get; set; }
    [DataMember(Name = "readNewestUtc", EmitDefaultValue = false)] public string ReadNewestUtc { get; set; }

    public void Observe(System.DateTime time)
    {
        var utc = time.ToUniversalTime().ToString("o", System.Globalization.CultureInfo.InvariantCulture);
        if (ReadOldestUtc == null || string.CompareOrdinal(utc, ReadOldestUtc) < 0) ReadOldestUtc = utc;
        if (ReadNewestUtc == null || string.CompareOrdinal(utc, ReadNewestUtc) > 0) ReadNewestUtc = utc;
    }

    [DataMember(Name = "filesRead")] public int FilesRead { get; set; }
    [DataMember(Name = "filesSkipped")] public int FilesSkipped { get; set; }
    [DataMember(Name = "bytesRead")] public long BytesRead { get; set; }
    [DataMember(Name = "recordsRead")] public int RecordsRead { get; set; }
    [DataMember(Name = "recordsSkipped")] public int RecordsSkipped { get; set; }
    [DataMember(Name = "lowerBound")] public bool LowerBound { get; set; }
    [DataMember(Name = "unassignedErrorLines")] public int UnassignedErrorLines { get; set; }
    [DataMember(Name = "skipped")] public Dictionary<string, int> Skipped { get; set; } = new();
}

[DataContract]
public sealed class DiagnosisEvidencePage
{
    [DataMember(Name = "analysisId")] public string AnalysisId { get; set; }
    [DataMember(Name = "schemaVersion")] public string SchemaVersion { get; set; } = DiagnosisContract.SchemaVersion;
    [DataMember(Name = "rulesVersion")] public string RulesVersion { get; set; } = DiagnosisContract.RulesVersion;
    [DataMember(Name = "events")] public List<DiagnosisEvent> Events { get; set; }
    [DataMember(Name = "nextCursor")] public string NextCursor { get; set; }
}

[DataContract]
public sealed class DiagnosisConfirmation
{
    [DataMember(Name = "utc")] public string Utc { get; set; }
    [DataMember(Name = "state")] public string State { get; set; }
    [DataMember(Name = "eventId")] public string EventId { get; set; }
    [DataMember(Name = "evidenceLevel")] public string EvidenceLevel { get; set; }
}

[DataContract]
public sealed class DiagnosisPostCheck
{
    [DataMember(Name = "actionRunId")] public string ActionRunId { get; set; }
    [DataMember(Name = "startedUtc")] public string StartedUtc { get; set; }
    [DataMember(Name = "state")] public string State { get; set; }
    [DataMember(Name = "reason")] public string Reason { get; set; }
    [DataMember(Name = "measuredUtc")] public string MeasuredUtc { get; set; }
}

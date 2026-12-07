using System.Collections.Generic;
using System.Runtime.Serialization;

namespace EndpointToolbelt.Protocol;

[DataContract]
public sealed class DiagnosisHeader
{
    [DataMember(Name = "schemaVersion")] public string SchemaVersion { get; set; } = DiagnosisContract.SchemaVersion;
    [DataMember(Name = "rulesVersion")] public string RulesVersion { get; set; } = DiagnosisContract.RulesVersion;
    [DataMember(Name = "productVersion")] public string ProductVersion { get; set; }
    [DataMember(Name = "analysisId")] public string AnalysisId { get; set; }
    [DataMember(Name = "measuredUtc")] public string MeasuredUtc { get; set; }
    [DataMember(Name = "scope")] public string Scope { get; set; }
    [DataMember(Name = "otherUsers")] public int OtherUsers { get; set; }
    [DataMember(Name = "status")] public string Status { get; set; }
    [DataMember(Name = "eventsTruncated", EmitDefaultValue = false)] public int EventsTruncated { get; set; }
    [DataMember(Name = "issuesTruncated")] public int IssuesTruncated { get; set; }

    /// <summary>The device the analysis is about, as the engine read it itself (schema 1.1; the support package only).</summary>
    [DataMember(Name = "device", EmitDefaultValue = false)] public DiagnosisDevice Device { get; set; }

    /// <summary>The parts of the support package that could not be collected, as short phrases (schema 1.1; the support package only).</summary>
    [DataMember(Name = "missing", EmitDefaultValue = false)] public List<string> Missing { get; set; }
}

/// <summary>
/// Facts that name the device, read as SYSTEM. Each is left out when it could not be read. Never a
/// computer name, a user name or a sign-in name.
/// </summary>
[DataContract]
public sealed class DiagnosisDevice
{
    /// <summary>The Microsoft Entra device ID (dsregcmd's device section).</summary>
    [DataMember(Name = "deviceId", EmitDefaultValue = false)] public string DeviceId { get; set; }

    /// <summary>The Microsoft Entra tenant ID (dsregcmd's tenant section).</summary>
    [DataMember(Name = "tenantId", EmitDefaultValue = false)] public string TenantId { get; set; }

    /// <summary>The Windows build as "10.0.26100.2605".</summary>
    [DataMember(Name = "osBuild", EmitDefaultValue = false)] public string OsBuild { get; set; }

    /// <summary>The Intune MDM enrollment ID.</summary>
    [DataMember(Name = "enrollmentId", EmitDefaultValue = false)] public string EnrollmentId { get; set; }

    /// <summary>The Windows time zone ID, as "W. Europe Standard Time".</summary>
    [DataMember(Name = "timeZone", EmitDefaultValue = false)] public string TimeZone { get; set; }
}

[DataContract]
public sealed class DiagnosisPart
{
    [DataMember(Name = "kind")] public string Kind { get; set; }
    [DataMember(Name = "value")] public string Value { get; set; }
}

[DataContract]
public sealed class DiagnosisEvent
{
    [DataMember(Name = "eventId")] public string EventId { get; set; }
    [DataMember(Name = "subjectKey")] public string SubjectKey { get; set; }
    [DataMember(Name = "attemptId")] public string AttemptId { get; set; }
    [DataMember(Name = "utc")] public string Utc { get; set; }
    [DataMember(Name = "sourceOrder")] public long SourceOrder { get; set; }
    [DataMember(Name = "source")] public string Source { get; set; }
    [DataMember(Name = "sourceRef")] public DiagnosisSourceReference SourceRef { get; set; }
    [DataMember(Name = "phase")] public string Phase { get; set; }
    [DataMember(Name = "outcome")] public string Outcome { get; set; }
    [DataMember(Name = "ruleId")] public string RuleId { get; set; }
    [DataMember(Name = "confidence")] public string Confidence { get; set; }
    [DataMember(Name = "parts")] public List<DiagnosisPart> Parts { get; set; } = new();
    [DataMember(Name = "withheld")] public bool Withheld { get; set; }
}

[DataContract]
public sealed class DiagnosisSourceReference
{
    [DataMember(Name = "family", EmitDefaultValue = false)] public string Family { get; set; }
    [DataMember(Name = "name", EmitDefaultValue = false)] public string Name { get; set; }
    [DataMember(Name = "creationUtc", EmitDefaultValue = false)] public string CreationUtc { get; set; }
    [DataMember(Name = "length", EmitDefaultValue = false)] public long? Length { get; set; }
    [DataMember(Name = "offset", EmitDefaultValue = false)] public long? Offset { get; set; }
    [DataMember(Name = "channel", EmitDefaultValue = false)] public string Channel { get; set; }
    [DataMember(Name = "generation", EmitDefaultValue = false)] public string Generation { get; set; }
    [DataMember(Name = "recordId", EmitDefaultValue = false)] public long? RecordId { get; set; }
}

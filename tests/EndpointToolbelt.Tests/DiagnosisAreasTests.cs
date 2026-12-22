using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using EndpointToolbelt.App.Core;
using EndpointToolbelt.Engine;
using EndpointToolbelt.Engine.Diagnosis;
using EndpointToolbelt.Engine.Ime;
using EndpointToolbelt.Engine.Support;
using EndpointToolbelt.Protocol;
using Xunit;

namespace EndpointToolbelt.Tests;

/// <summary>A reader written against schema 1.0: it knows none of the members 1.1 added.</summary>
[DataContract]
internal sealed class SchemaOneZeroAnalysis
{
    [DataMember(Name = "header")] public SchemaOneZeroHeader Header { get; set; }
    [DataMember(Name = "issues")] public List<SchemaOneZeroIssue> Issues { get; set; }
}

[DataContract]
internal sealed class SchemaOneZeroHeader
{
    [DataMember(Name = "schemaVersion")] public string SchemaVersion { get; set; }
    [DataMember(Name = "analysisId")] public string AnalysisId { get; set; }
    [DataMember(Name = "status")] public string Status { get; set; }
    [DataMember(Name = "issuesTruncated")] public int IssuesTruncated { get; set; }
}

[DataContract]
internal sealed class SchemaOneZeroIssue
{
    [DataMember(Name = "subjectKey")] public string SubjectKey { get; set; }
    [DataMember(Name = "type")] public string Type { get; set; }
    [DataMember(Name = "name")] public string Name { get; set; }
    [DataMember(Name = "next")] public SchemaOneZeroNext Next { get; set; }
}

[DataContract]
internal sealed class SchemaOneZeroNext
{
    [DataMember(Name = "kind")] public string Kind { get; set; }
    [DataMember(Name = "action")] public string Action { get; set; }
}

public class DiagnosisAreasTests : IDisposable
{
    private static readonly DateTime Now = new(2026, 12, 6, 12, 0, 0, DateTimeKind.Utc);
    private const string DeviceId = "dddddddd-1111-2222-3333-444444444444";
    private const string TenantId = "eeeeeeee-1111-2222-3333-444444444444";
    private const string Enrollment = "aaaaaaaa-1111-2222-3333-444444444444";
    private const string Border = "+----------------------------------------------------------------------+";

    private readonly EngineHarness _h = new();
    private readonly TestFolder _folder = new();

    public void Dispose() => _folder.Dispose();

    private static DeviceAreaFacts Facts() => new()
    {
        NowUtc = Now,
        DsregLines = new[] { "AzureAdJoined : YES", "DomainJoined : NO", "DeviceId : " + DeviceId, "TenantId : " + TenantId },
        ImeRead = true, ImeStatus = "Running",
        CertificateRead = true, CertificateExpiryUtc = Now.AddDays(300),
        Sync = new DiagnosisReadNotes { SyncLogRead = true, EnrollmentId = Enrollment, LastSuccessfulSyncUtc = Now.AddHours(-2) },
        Readouts = new DeviceReadouts
        {
            Compliance = new ComplianceReadout { BitLocker = "on", RecoveryPassword = true, Tpm = "ready", TpmVersion = "2.0", SecureBoot = "on", FirewallDomain = "on", FirewallPrivate = "on", FirewallPublic = "on" },
            Clock = new ClockReadout { OffsetSeconds = 0.4, Source = "ntp" },
        },
        ReadoutsUtc = Now.AddMinutes(-3),
        FreeBytes = 60L * 1024 * 1024 * 1024,
        ServicingRestart = false,
        BootUtc = Now.AddDays(-1),
    };

    private static DiagnosisArea Find(IEnumerable<DiagnosisArea> areas, string id) => areas.Single(a => a.Area == id);

    // --- Schema -----------------------------------------------------------------------------------

    [Fact]
    public void The_schema_is_additive_and_a_1_0_reader_still_reads_it()
    {
        Assert.Equal("1.2", DiagnosisContract.SchemaVersion);
        Assert.True(DiagnosisContract.SupportsSchema(DiagnosisContract.SchemaVersion));
        var analysis = new DiagnosisAnalysis
        {
            Header = new DiagnosisHeader
            {
                AnalysisId = new string('a', 32), Status = "complete", MeasuredUtc = DiagnosisRules.Utc(Now), Scope = "device",
                Device = new DiagnosisDevice { DeviceId = DeviceId, TenantId = TenantId, OsBuild = "10.0.26100.2605", EnrollmentId = Enrollment, TimeZone = "W. Europe Standard Time" },
                Missing = new List<string> { "dsregcmd status" },
            },
            Issues = new List<DiagnosisIssue>
            {
                new() { SubjectKey = "msi:" + Enrollment + ":device", Type = DiagnosisIssueTypes.MsiInstall, Name = "Contoso Viewer", ProductCode = Enrollment,
                    Next = new DiagnosisNext { Kind = DiagnosisNextKinds.Support, Text = "Check it." }, SettingPath = "./Device/Vendor/MSFT/Policy/Config/Example" },
            },
            Areas = DeviceAreas.Build(Facts()),
        };
        var json = DiagnosisJson.Serialize(analysis);
        var old = (SchemaOneZeroAnalysis)new DataContractJsonSerializer(typeof(SchemaOneZeroAnalysis)).ReadObject(new MemoryStream(json));
        Assert.Equal(DiagnosisContract.SchemaVersion, old.Header.SchemaVersion);
        Assert.Equal("complete", old.Header.Status);
        Assert.Equal("Contoso Viewer", Assert.Single(old.Issues).Name);
        Assert.Equal("support", old.Issues[0].Next.Kind);

        // A 1.0 answer (no new members) reads into the 1.1 shape with them empty.
        var oneZero = Encoding.UTF8.GetBytes("{\"header\":{\"schemaVersion\":\"1.0\",\"analysisId\":\"" + new string('b', 32) + "\",\"status\":\"partial\",\"issuesTruncated\":0},\"issues\":[{\"subjectKey\":\"imeCheckIn:device\",\"type\":\"imeCheckIn\",\"next\":{\"kind\":\"none\"}}]}");
        var read = DiagnosisJson.Deserialize(oneZero);
        Assert.Null(read.Areas);
        Assert.Null(read.Header.Device);
        Assert.Null(read.Header.Missing);
        Assert.Null(read.Issues[0].Next.Text);
        Assert.Null(read.Issues[0].SettingPath);

        // New members that are empty are not written at all.
        var bare = Encoding.UTF8.GetString(DiagnosisJson.Serialize(new DiagnosisAnalysis { Header = new DiagnosisHeader(), Issues = new List<DiagnosisIssue> { new() } }));
        foreach (var name in new[] { "\"areas\"", "\"device\"", "\"missing\"", "\"settingPath\"", "\"productCode\"", "\"packageFamilyName\"", "\"exitCode\"", "\"text\"" })
            Assert.DoesNotContain(name, bare);
    }

    // --- The closed lists -----------------------------------------------------------------------

    [Fact]
    public void Every_area_verdict_issue_type_and_next_kind_emitted_is_in_the_closed_lists()
    {
        Assert.Equal(DiagnosisAreaIds.All.Count, DiagnosisAreaIds.All.Distinct().Count());
        var emptyFacts = new DeviceAreaFacts { NowUtc = Now };
        var bad = Facts();
        bad.DsregLines = new[] { "AzureAdJoined : NO", "DomainJoined : YES", "Error Phase : join", "Client ErrorCode : 0x801c03f2" };
        bad.ImeStatus = "Stopped";
        bad.CertificateExpiryUtc = Now.AddDays(-1);
        bad.Sync.LastSuccessfulSyncUtc = Now.AddDays(-20);
        bad.Readouts.Compliance = new ComplianceReadout { BitLocker = "off", Tpm = "missing", SecureBoot = "unsupported", FirewallDomain = "off", FirewallPrivate = "unknown", FirewallPublic = "on" };
        bad.Readouts.Clock = new ClockReadout { OffsetSeconds = 900, Source = "domain" };
        bad.FreeBytes = 1L * 1024 * 1024 * 1024;
        bad.ServicingRestart = true;
        var areas = new List<DiagnosisArea>();
        foreach (var facts in new[] { Facts(), emptyFacts, bad }) areas.AddRange(DeviceAreas.Build(facts));
        var dsreg = DsregInfo.Parse(new[] { "AzureAdJoined : YES", "AzureAdPrt : NO", "NgcSet : NO", "PolicyEnabled : YES", "DeviceEligible : YES", "SessionIsNotRemote : YES" });
        var rows = new List<HealthResult> { new() { Name = HealthChecks.Connectivity, Status = HealthStatus.Fail, Detail = "Not reachable", Outcome = "blocked" } };
        areas.AddRange(UserDiagnosis.Build(dsreg, rows, Now, "1.2.0", Now).Areas);
        areas.AddRange(UserDiagnosis.Build(null, null, null, "1.2.0", Now).Areas);
        areas.AddRange(UserDiagnosis.Build(DsregInfo.Parse(new[] { "AzureAdJoined : YES", "AzureAdPrt : YES", "NgcSet : YES" }), rows, Now, "1.2.0", Now).Areas);

        Assert.All(areas, a => Assert.Contains(a.Area, DiagnosisAreaIds.All));
        Assert.All(areas, a => Assert.Contains(a.Verdict, DiagnosisVerdicts.All));
        Assert.All(areas, a => Assert.Contains(a.Next.Kind, DiagnosisNextKinds.All));
        // An ok always carries the evidence it rests on.
        Assert.All(areas.Where(a => a.Verdict == "ok"), a => Assert.True(a.Evidence.Count > 0, a.Area));
        Assert.All(areas.Where(a => a.Next.Kind == "action"), a => Assert.True(Enum.TryParse<ToolbeltAction>(a.Next.Action, out _), a.Next.Action));
        // Every listed id is produced by the engine or the app.
        Assert.Empty(DiagnosisAreaIds.All.Except(areas.Select(a => a.Area)));

        // Every issue type, from what the engine emits: the live read's six and the package's four.
        var issues = EveryIssueTheEngineEmits();
        Assert.Equal(DiagnosisIssueTypes.All.OrderBy(t => t, StringComparer.Ordinal), issues.Select(i => i.Type).Distinct().OrderBy(t => t, StringComparer.Ordinal));
        Assert.Equal(DiagnosisIssueTypes.All.Count, DiagnosisIssueTypes.All.Distinct().Count());
        Assert.All(issues, i => Assert.Contains(i.Type, DiagnosisIssueTypes.All));
        Assert.All(issues, i => Assert.Contains(i.Next.Kind, DiagnosisNextKinds.All));
        Assert.All(issues, i => Assert.Contains(i.State, DiagnosisIssueStates.All));
        Assert.Equal(DiagnosisIssueStates.All.Count, DiagnosisIssueStates.All.Distinct().Count());
    }

    private const string AppInstall = "11111111-2222-3333-4444-555555555555";
    private const string AppRemoval = "22222222-3333-4444-5555-666666666666";
    private const string AppDetection = "33333333-4444-5555-6666-777777777777";

    /// <summary>One CMTrace record as the IME writes it, in the device's own clock.</summary>
    private static string ImeLine(string message, DateTime utc, int type = 1, int thread = 3)
    {
        var local = utc.ToLocalTime();
        return "<![LOG[" + message + "]LOG]!><time=\"" + local.ToString("HH:mm:ss.fffffff", System.Globalization.CultureInfo.InvariantCulture) + "\" date=\"" +
            local.ToString("M-d-yyyy", System.Globalization.CultureInfo.InvariantCulture) + "\" component=\"IntuneManagementExtension\" context=\"\" type=\"" +
            type.ToString(System.Globalization.CultureInfo.InvariantCulture) + "\" thread=\"" + thread.ToString(System.Globalization.CultureInfo.InvariantCulture) + "\" file=\"\">\r\n";
    }

    /// <summary>
    /// A device where each issue type has its failure: an app install and an app removal in the app
    /// state, a failed detection and a failed check-in in the IME log, a failed sync session and a
    /// failed setting in the MDM logs, and the package's state tables.
    /// </summary>
    private List<DiagnosisIssue> EveryIssueTheEngineEmits()
    {
        _h.Registry.Put(@"TEST\Enrollments\" + Enrollment, "ProviderID", "MS DM Server");
        _h.Registry.Put(@"TEST\Enrollments\" + Enrollment, "EnrollmentState", 1);
        var setting = FakeMdmEvents.New(404, 7, Now.AddHours(-1), ("EnrollmentID", Enrollment), ("CommandType", "Replace"),
            ("CSPURI", "./Device/Vendor/MSFT/Policy/Config/Contoso/Setting"));
        setting.Level = 2;
        var start = FakeMdmEvents.New(208, 20, Now.AddHours(-3), ("Message1", Enrollment));
        var end = FakeMdmEvents.New(209, 21, Now.AddHours(-3).AddMinutes(1), ("HRESULT", "0x80072EE2"));
        _h.MdmEvents.Events = (log, _) => log == Mdm.AdminLog ? new[] { setting } : log == Mdm.SyncLog ? new[] { start, end } : Array.Empty<MdmEvent>();
        var logs = _folder.Combine("imelogs");
        Directory.CreateDirectory(logs);
        File.WriteAllText(Path.Combine(logs, "IntuneManagementExtension.log"),
            ImeLine("Get policies = [{\"Id\":\"x\"}]", Now.AddHours(-4)) +
            ImeLine("[Win32App][DetectionActionHandler] Detection for policy with id: " + AppDetection + " resulted in action status: Success and detection state: NotDetected.", Now.AddHours(-2), thread: 5) +
            ImeLine("Failed to get AAD token. len = 0 using client id x and resource id y, errorCode = 5", Now.AddHours(-1), 3));
        _h.Services.ImePaths.LogsFolder = logs;
        var apps = new AppStateReadout { Present = true };
        apps.Rows.Add(new AppStateRow { AppId = AppInstall, ScopeId = AppState.DeviceScopeId, Verdict = "RETRY-HELPS", Intent = "Required", ErrorCode = "0x80070643", KeyWrittenUtc = Now.AddHours(-1) });
        apps.Rows.Add(new AppStateRow { AppId = AppRemoval, ScopeId = AppState.DeviceScopeId, Verdict = "RETRY-HELPS", Intent = "Uninstall", ErrorCode = "0x80070643", KeyWrittenUtc = Now.AddHours(-1) });
        apps.Rows.Add(new AppStateRow { AppId = AppDetection, ScopeId = AppState.DeviceScopeId, Verdict = "OK", Intent = "Required", KeyWrittenUtc = Now.AddHours(-5) });
        _h.Clock.UtcNow = Now;
        var issues = DeviceDiagnosis.Read(_h.NewRun(), apps, new string('a', 32), forPackage: true).Issues;
        issues.AddRange(PackageIssues.Build(FailedMsi(), FailedMsix(), FailedRemediations(), EspRows()));
        return issues;
    }

    [Fact]
    public void A_newer_log_detection_of_an_app_installed_but_not_detected_keeps_its_code_and_its_advice()
    {
        var logs = _folder.Combine("imelogs-packaging");
        Directory.CreateDirectory(logs);
        File.WriteAllText(Path.Combine(logs, "AppWorkload.log"),
            ImeLine("[Win32App][DetectionActionHandler] Detection for policy with id: " + AppDetection + " resulted in action status: Success and detection state: NotDetected.", Now.AddHours(-1), thread: 5));
        _h.Services.ImePaths.LogsFolder = logs;
        var apps = new AppStateReadout { Present = true };
        apps.Rows.Add(new AppStateRow { AppId = AppDetection, ScopeId = AppState.DeviceScopeId, Verdict = "PACKAGING", Intent = "Required", ErrorCode = "0x87D1041C", KeyWrittenUtc = Now.AddDays(-7) });
        _h.Clock.UtcNow = Now;

        var issue = Assert.Single(DeviceDiagnosis.Read(_h.NewRun(), apps, new string('a', 32)).Issues);

        Assert.Equal("The app installed, but its detection rule does not find it.", issue.Title);
        Assert.Equal("0x87D1041C", Assert.Single(issue.LastFailure.Codes).Value);
        Assert.Equal(DiagnosisNextKinds.Support, issue.Next.Kind);
    }

    [Fact]
    public void A_record_that_spans_several_lines_is_read_whole_and_never_counted_as_an_unknown_format()
    {
        var logs = _folder.Combine("imelogs-multiline");
        Directory.CreateDirectory(logs);
        File.WriteAllText(Path.Combine(logs, "AppWorkload.log"),
            ImeLine("Get policies = [{\"Id\":\"x\",\r\n\"Name\":\"Contoso Agent\"}]\r\nsecond line\r\nthird line", Now.AddHours(-2)) +
            ImeLine("[Win32App][DetectionActionHandler] Detection for policy with id: " + AppDetection + " resulted in action status: Success and detection state: NotDetected.", Now.AddHours(-1), thread: 5));
        _h.Services.ImePaths.LogsFolder = logs;
        var apps = new AppStateReadout { Present = true };
        apps.Rows.Add(new AppStateRow { AppId = AppDetection, ScopeId = AppState.DeviceScopeId, Verdict = "PACKAGING", Intent = "Required", ErrorCode = "0x87D1041C", KeyWrittenUtc = Now.AddDays(-7) });
        _h.Clock.UtcNow = Now;

        var analysis = DeviceDiagnosis.Read(_h.NewRun(), apps, new string('a', 32));

        var coverage = analysis.Coverage.Single(c => c.Source == "imeLog/AppWorkload");
        Assert.Equal(2, coverage.RecordsRead);
        Assert.False(coverage.Skipped.ContainsKey("unknownFormat"));
        Assert.Equal("The app installed, but its detection rule does not find it.", Assert.Single(analysis.Issues).Title);
    }

    // --- The device areas ------------------------------------------------------------------------

    [Fact]
    public void A_healthy_device_has_every_device_area_ok_and_the_user_areas_left_to_the_app()
    {
        var areas = DeviceAreas.Build(Facts());
        Assert.Equal(13, areas.Count);
        Assert.All(areas.Take(11), a => Assert.Equal("ok", a.Verdict));
        Assert.All(areas.Take(11), a => Assert.Equal("none", a.Next.Kind));
        foreach (var id in new[] { DiagnosisAreaIds.SignInToken, DiagnosisAreaIds.WindowsHello })
        {
            var user = Find(areas, id);
            Assert.Equal("notCollected", user.Verdict);
            Assert.Contains("diagnosis/user.json", user.Summary);
        }
        Assert.Equal("entra", Find(areas, "join").Evidence.Single(e => e.Kind == "joinType").Value);
        Assert.Equal(DiagnosisRules.Utc(Now.AddMinutes(-3)), Find(areas, "bitLocker").MeasuredUtc);
    }

    [Theory]
    [InlineData("AzureAdJoined : YES|DomainJoined : YES", "ok", "hybrid")]
    [InlineData("AzureAdJoined : NO|DomainJoined : YES|Error Phase : join|Client ErrorCode : 0x801c03f2", "warning", "domainOnly")]
    [InlineData("AzureAdJoined : NO|DomainJoined : NO", "warning", "none")]
    [InlineData("Device Name : x", "unknown", "unknown")]
    public void Join_reads_the_device_flags(string lines, string verdict, string join)
    {
        var facts = Facts();
        facts.DsregLines = lines.Split('|');
        var area = DeviceAreas.Join(facts);
        Assert.Equal(verdict, area.Verdict);
        Assert.Equal(join, area.Evidence.Single(e => e.Kind == "joinType").Value);
        if (join == "domainOnly")
        {
            Assert.Equal("join", area.Evidence.Single(e => e.Kind == "errorPhase").Value);
            Assert.Equal("0x801c03f2", area.Evidence.Single(e => e.Kind == "clientErrorCode").Value);
            Assert.Equal("support", area.Next.Kind);
        }
        facts.DsregLines = null;
        Assert.Equal("notCollected", DeviceAreas.Join(facts).Verdict);
    }

    [Fact]
    public void Ime_certificate_and_sync_follow_the_shared_rules()
    {
        var f = Facts();
        f.ImeStatus = "Stopped";
        Assert.Equal(("problem", "RetryAppsAndPolicies"), (DeviceAreas.ImeService(f).Verdict, DeviceAreas.ImeService(f).Next.Action));
        f.ImeStatus = null;
        Assert.Equal("problem", DeviceAreas.ImeService(f).Verdict);
        Assert.Equal("none", DeviceAreas.ImeService(f).Next.Kind);
        f.ImeRead = false;
        Assert.Equal("notCollected", DeviceAreas.ImeService(f).Verdict);

        foreach (var (days, verdict) in new[] { (90, "ok"), (45, "warning"), (10, "problem"), (-2, "problem") })
        {
            f.CertificateExpiryUtc = Now.AddDays(days).AddHours(1);
            Assert.Equal(verdict, DeviceAreas.Certificate(f).Verdict);
        }
        f.CertificateExpiryUtc = null;
        Assert.Equal("problem", DeviceAreas.Certificate(f).Verdict);
        f.CertificateRead = false;
        Assert.Equal("notCollected", DeviceAreas.Certificate(f).Verdict);

        foreach (var (hours, verdict) in new[] { (2, "ok"), (72, "warning"), (240, "problem") })
        {
            f.Sync.LastSuccessfulSyncUtc = Now.AddHours(-hours);
            var area = DeviceAreas.LastSync(f);
            Assert.Equal(verdict, area.Verdict);
            Assert.Equal(DiagnosisRules.Utc(Now.AddHours(-hours)), area.Evidence.Single(e => e.Kind == "lastSuccessUtc").Value);
        }
        f.Sync.LastSuccessfulSyncUtc = null;
        Assert.Equal("warning", DeviceAreas.LastSync(f).Verdict);
        f.Sync.SyncLogRead = false;
        Assert.Equal("notCollected", DeviceAreas.LastSync(f).Verdict);
        f.Sync = new DiagnosisReadNotes();
        Assert.Equal("unknown", DeviceAreas.LastSync(f).Verdict);
        f.Sync = null;
        Assert.Equal("notCollected", DeviceAreas.LastSync(f).Verdict);
    }

    [Fact]
    public void Device_settings_clock_space_and_restart_have_their_verdicts()
    {
        var f = Facts();
        f.Readouts.Compliance = new ComplianceReadout { BitLocker = "suspended", Tpm = "missing", SecureBoot = "unknown", FirewallDomain = "on", FirewallPrivate = "off", FirewallPublic = "on" };
        Assert.Equal("warning", DeviceAreas.BitLocker(f).Verdict);
        Assert.Equal("warning", DeviceAreas.Tpm(f).Verdict);
        Assert.Equal("unknown", DeviceAreas.SecureBoot(f).Verdict);
        Assert.Equal("warning", DeviceAreas.Firewall(f).Verdict);
        Assert.Contains("private", DeviceAreas.Firewall(f).Summary);

        foreach (var (offset, verdict) in new[] { (10.0, "ok"), (-120.0, "warning"), (600.0, "problem") })
        {
            f.Readouts.Clock = new ClockReadout { OffsetSeconds = offset, Source = "ntp" };
            Assert.Equal(verdict, DeviceAreas.Clock(f).Verdict);
            Assert.Equal(verdict == "ok" ? "none" : "action", DeviceAreas.Clock(f).Next.Kind);
        }
        // The Hyper-V host keeps the clock, but nothing measured it: never "ok" without a measurement.
        f.Readouts.Clock = new ClockReadout { Source = "ntp", Unavailable = "no-answer", HostTimeProvider = true };
        Assert.Equal("unknown", DeviceAreas.Clock(f).Verdict);
        Assert.Equal("hyperV", DeviceAreas.Clock(f).Evidence.Single(e => e.Kind == "source").Value);
        Assert.Equal("no-answer", DeviceAreas.Clock(f).Evidence.Single(e => e.Kind == "unavailable").Value);
        // The source is a fixed word, never a host name.
        foreach (var (token, kind) in new[] { ("domain", "domainHierarchy"), ("ntp", "ntpServer"), ("local", "local"), ("time.contoso.example", "other") })
        {
            f.Readouts.Clock = new ClockReadout { Source = token, OffsetSeconds = 1 };
            Assert.Equal(kind, DeviceAreas.Clock(f).Evidence.Single(e => e.Kind == "source").Value);
        }
        f.Readouts.Clock = new ClockReadout { Source = "ntp", Unavailable = "time.contoso.example" };
        Assert.Equal("other", DeviceAreas.Clock(f).Evidence.Single(e => e.Kind == "unavailable").Value);
        f.Readouts.Clock = new ClockReadout { Source = "ntp", Unavailable = "not-running" };
        Assert.Equal(("warning", "SyncClock"), (DeviceAreas.Clock(f).Verdict, DeviceAreas.Clock(f).Next.Action));
        f.Readouts.Clock = new ClockReadout { Source = "ntp", Unavailable = "no-answer" };
        Assert.Equal("unknown", DeviceAreas.Clock(f).Verdict);
        f.Readouts = null;
        foreach (var area in new[] { DeviceAreas.BitLocker(f), DeviceAreas.Tpm(f), DeviceAreas.SecureBoot(f), DeviceAreas.Firewall(f), DeviceAreas.Clock(f) })
            Assert.Equal("notCollected", area.Verdict);

        foreach (var (gb, verdict) in new[] { (50L, "ok"), (10L, "warning"), (2L, "problem") })
        {
            f.FreeBytes = gb * 1024 * 1024 * 1024;
            Assert.Equal(verdict, DeviceAreas.FreeSpace(f).Verdict);
        }
        Assert.Equal("FreeDiskSpace", DeviceAreas.FreeSpace(f).Next.Action);
        f.FreeBytes = null;
        Assert.Equal("unknown", DeviceAreas.FreeSpace(f).Verdict);

        f.ServicingRestart = true;
        Assert.Equal("servicing", DeviceAreas.Restart(f).Evidence.Single(e => e.Kind == "source").Value);
        f.ServicingRestart = false;
        f.MarkerUtc = Now.AddHours(-1);
        f.MarkerBy = "Full reset";
        Assert.Equal("warning", DeviceAreas.Restart(f).Verdict);
        Assert.Equal("Full reset", DeviceAreas.Restart(f).Evidence.Single(e => e.Kind == "by").Value);
        f.MarkerUtc = Now.AddDays(-2);
        Assert.Equal("ok", DeviceAreas.Restart(f).Verdict);
        Assert.Equal("none", DeviceAreas.Restart(f).Evidence.Single(e => e.Kind == "servicing").Value);
        Assert.Equal("beforeLastStart", DeviceAreas.Restart(f).Evidence.Single(e => e.Kind == "repairMarker").Value);
        Assert.Equal(DiagnosisRules.Utc(Now.AddDays(-1)), DeviceAreas.Restart(f).Evidence.Single(e => e.Kind == "lastStartUtc").Value);
        f.MarkerUtc = null;
        Assert.Equal("none", DeviceAreas.Restart(f).Evidence.Single(e => e.Kind == "repairMarker").Value);
        f.ServicingRestart = null;
        Assert.Equal("unknown", DeviceAreas.Restart(f).Verdict);
    }

    [Fact]
    public void The_header_device_takes_only_values_that_look_right()
    {
        var device = DeviceAreas.Device(new[] { "DeviceId : " + DeviceId.ToUpperInvariant(), "TenantId : not a guid" }, "10.0.26100.2605", Enrollment, "W. Europe Standard Time");
        Assert.Equal(DeviceId, device.DeviceId);
        Assert.Null(device.TenantId);
        Assert.Equal("10.0.26100.2605", device.OsBuild);
        Assert.Equal(Enrollment, device.EnrollmentId);
        Assert.Null(DeviceAreas.Device(null, "26100", "x", ""));
    }

    // --- Bounds ---------------------------------------------------------------------------------

    [Fact]
    public void An_area_keeps_at_most_8_evidence_parts_of_300_clean_characters()
    {
        var area = new DiagnosisArea { Area = "join" };
        for (var i = 0; i < 12; i++) area.With("part" + i, "value " + i);
        Assert.Equal(DiagnosisAreaBounds.MaxEvidence, area.Evidence.Count);
        var dirty = "line\r\none\ttab\u0007bell" + new string('x', 500);
        area = new DiagnosisArea().With("kind", dirty);
        var value = Assert.Single(area.Evidence).Value;
        Assert.Equal(300, value.Length);
        Assert.DoesNotContain(value, char.IsControl);
        Assert.StartsWith("lineonetabbell", value);
        Assert.Empty(new DiagnosisArea().With("empty", "\r\n").Evidence);

        // An area filled directly is bounded the same way before it is written.
        var raw = new DiagnosisArea { Area = "clock", Summary = "a\nb" + new string('s', 400), Evidence = Enumerable.Range(0, 20).Select(i => new DiagnosisPart { Kind = "k", Value = "v\u0000" + i }).ToList(), Next = new DiagnosisNext { Kind = "support", Text = new string('t', 400) } };
        DiagnosisAreaBounds.Bound(raw);
        Assert.Equal(8, raw.Evidence.Count);
        Assert.Equal(300, raw.Summary.Length);
        Assert.Equal(300, raw.Next.Text.Length);
        Assert.All(raw.Evidence, p => Assert.DoesNotContain(p.Value, char.IsControl));
    }

    [Fact]
    public void The_package_limit_drops_events_and_issues_but_keeps_the_header_and_the_areas()
    {
        var analysis = new DiagnosisAnalysis
        {
            Header = new DiagnosisHeader { AnalysisId = new string('c', 32), Device = new DiagnosisDevice { DeviceId = DeviceId } },
            Issues = Enumerable.Range(0, 3000).Select(i => new DiagnosisIssue { SubjectKey = "imeCheckIn:device", Title = new string('\u754c', 600) }).ToList(),
            Coverage = new List<DiagnosisCoverage>(),
            Events = Enumerable.Range(0, 500).Select(i => new DiagnosisEvent { EventId = "e_" + i, Utc = "2026-01-01T00:00:00.0000000Z", Parts = new List<DiagnosisPart> { new() { Kind = "appName", Value = new string('\u754c', 2000) } } }).ToList(),
            Areas = DeviceAreas.Build(Facts()),
        };
        using var buffer = new MemoryStream();
        DiagnosisSnapshot.Write(buffer, analysis);
        Assert.True(buffer.Length <= DiagnosisContract.MaxPackageBytes);
        Assert.Equal(500, analysis.Header.EventsTruncated);
        Assert.True(analysis.Header.IssuesTruncated > 0);
        var read = DiagnosisJson.Deserialize(buffer.ToArray());
        Assert.Equal(13, read.Areas.Count);
        Assert.Equal(DeviceId, read.Header.Device.DeviceId);
    }

    // --- Issues ---------------------------------------------------------------------------------

    private static MsiAppReadout FailedMsi()
    {
        var readout = new MsiAppReadout { Present = true };
        readout.Rows.Add(new MsiAppRow { ProductCode = "{cccccccc-dddd-eeee-ffff-000000000000}", Scope = "device", Name = "Contoso Agent", Verdict = "RETRY-HELPS", Code = "0x80070643", ObservedUtc = Now.AddHours(-1) });
        readout.Rows.Add(new MsiAppRow { ProductCode = "bbbbbbbb-dddd-eeee-ffff-000000000000", Scope = "user", Verdict = "OK" });
        return readout;
    }

    private static MsixAppReadout FailedMsix()
    {
        var readout = new MsixAppReadout { Present = true };
        readout.Rows.Add(new MsixAppRow { PackageFamilyName = "Contoso.Notes_8wekyb3d8bbwe", Scope = "user", Verdict = "RETRY-HELPS", Code = "0x80073CF5", Download = true, ObservedUtc = Now });
        readout.Rows.Add(new MsixAppRow { PackageFamilyName = "Contoso.Ok_8wekyb3d8bbwe", Scope = "device", Verdict = "IN-PROGRESS" });
        return readout;
    }

    private static RemediationState FailedRemediations()
    {
        var state = new RemediationState { Present = true };
        state.Rows.Add(new RemediationRow { PolicyId = "33333333-4444-5555-6666-777777777777", Version = 2, Verdict = "REMEDIATION-FAILED", DetectExit = 1, RemediationExit = 5, LastRun = "2026-12-06T08:00:00Z", RemediationErrorOutput = "secret script output" });
        state.Rows.Add(new RemediationRow { PolicyId = "44444444-4444-5555-6666-777777777777", Version = 1, Verdict = "DETECT-ERROR", DetectExit = -1 });
        state.Rows.Add(new RemediationRow { PolicyId = "55555555-4444-5555-6666-777777777777", Version = 1, Verdict = "OK" });
        return state;
    }

    private static List<EspRow> EspRows() => new()
    {
        new EspRow { Scope = "Device", Category = @"Setup\Apps\Tracking\Sidecar", Item = "Win32App_66666666-7777-8888-9999-000000000000_1", State = "Error", Raw = "4" },
        new EspRow { Scope = "User", Category = @"Setup\Apps\Tracking\Sidecar", Item = "Win32App_77777777-7777-8888-9999-000000000000_1", State = "In progress", Raw = "2" },
        new EspRow { Scope = "Device", Category = @"Setup\Apps\Tracking\Sidecar", Item = "Win32App_88888888-7777-8888-9999-000000000000_1", State = "Completed", Raw = "3" },
    };

    [Fact]
    public void Msi_msix_remediation_and_esp_failures_become_issues_without_script_output()
    {
        var issues = PackageIssues.Build(FailedMsi(), FailedMsix(), FailedRemediations(), EspRows());
        var msi = Assert.Single(issues, i => i.Type == "msiInstall");
        Assert.Equal("msi:cccccccc-dddd-eeee-ffff-000000000000:device", msi.SubjectKey);
        Assert.Equal("cccccccc-dddd-eeee-ffff-000000000000", msi.ProductCode);
        Assert.Equal("Contoso Agent", msi.Name);
        Assert.Equal("0x80070643", Assert.Single(msi.LastFailure.Codes).Value);
        Assert.Equal("RetryAppsAndPolicies", msi.Next.Action);

        var msix = Assert.Single(issues, i => i.Type == "msixInstall");
        Assert.Equal("msix:Contoso.Notes_8wekyb3d8bbwe:user", msix.SubjectKey);
        Assert.Equal("Contoso.Notes_8wekyb3d8bbwe", msix.PackageFamilyName);
        Assert.Equal("download", msix.LastFailure.Phase);

        var remediations = issues.Where(i => i.Type == "remediation").ToList();
        Assert.Equal(2, remediations.Count);
        Assert.Equal(("remediate", 5), (remediations[0].LastFailure.Phase, remediations[0].ExitCode.Value));
        Assert.Equal("2026-12-06T08:00:00.0000000Z", remediations[0].LastFailureUtc);
        Assert.Equal(("detect", -1), (remediations[1].LastFailure.Phase, remediations[1].ExitCode.Value));

        var esp = issues.Where(i => i.Type == "esp").ToList();
        Assert.Equal(new[] { "failing", "inProgress" }, esp.Select(i => i.State));
        Assert.StartsWith("esp:device:", esp[0].SubjectKey);
        Assert.StartsWith("esp:user:", esp[1].SubjectKey);

        var json = Encoding.UTF8.GetString(DiagnosisJson.Serialize(new DiagnosisAnalysis { Header = new DiagnosisHeader(), Issues = issues }));
        Assert.DoesNotContain("secret script output", json);
    }

    // A sync session as Windows logs it, from record `first` on: start, optionally throttled inside, end, optionally a retry.
    private static IEnumerable<MdmEvent> SyncSession(long first, DateTime end, string result, bool throttled = false, bool retry = false)
    {
        yield return FakeMdmEvents.New(208, first, end.AddMinutes(-1), ("Message1", Enrollment));
        if (throttled) yield return FakeMdmEvents.New(201, first + 1, end.AddSeconds(-30), ("HexInt1", "x"), ("HRESULT", "0x801901AD"));
        yield return FakeMdmEvents.New(209, first + 2, end, ("HRESULT", result));
        if (retry) yield return FakeMdmEvents.New(287, first + 3, end.AddSeconds(5), ("Message1", Enrollment), ("UInt1", "1"));
    }

    private (DiagnosisAnalysis Analysis, DiagnosisReadNotes Notes) ReadSync(params IEnumerable<MdmEvent>[] sessions)
    {
        _h.Registry.Put(@"TEST\Enrollments\" + Enrollment, "ProviderID", "MS DM Server");
        _h.Registry.Put(@"TEST\Enrollments\" + Enrollment, "EnrollmentState", 1);
        var events = sessions.SelectMany(e => e).ToArray();
        _h.MdmEvents.Events = (log, _) => log == Mdm.SyncLog ? events : Array.Empty<MdmEvent>();
        _h.Clock.UtcNow = Now;
        var notes = new DiagnosisReadNotes();
        return (DeviceDiagnosis.Read(_h.NewRun(), null, new string('f', 32), notes: notes, forPackage: true), notes);
    }

    [Fact]
    public void A_sync_the_service_throttled_with_a_queued_retry_is_information_within_a_day_of_a_successful_sync()
    {
        // Throttled in the session, Windows retries, a success 4 hours before: no issue, and the last-sync area names it.
        var (calm, notes) = ReadSync(SyncSession(10, Now.AddHours(-5), "0x0"), SyncSession(20, Now.AddHours(-1), "0x82AC000B", throttled: true, retry: true));
        Assert.DoesNotContain(calm.Issues, i => i.Type == DiagnosisIssueTypes.MdmSync);
        Assert.Equal(Now.AddHours(-1), notes.ThrottledSyncUtc);
        var area = DeviceAreas.LastSync(new DeviceAreaFacts { NowUtc = Now, Sync = notes });
        Assert.Equal("ok", area.Verdict);
        Assert.Contains("Intune asked this device to wait (throttled) at " + Now.AddHours(-1).ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture) + " UTC, and Windows retries by itself.", area.Summary);

        // The success more than a day before: a warning that waits for Windows' retry.
        var stale = Assert.Single(ReadSync(SyncSession(10, Now.AddHours(-30), "0x0"), SyncSession(20, Now.AddHours(-1), "0x82AC000B", throttled: true, retry: true)).Analysis.Issues, i => i.Type == DiagnosisIssueTypes.MdmSync);
        Assert.Equal(DiagnosisIssueStates.Waiting, stale.State);
        Assert.Contains("no sync succeeded in the 24 hours before", stale.Title);

        // No success in the log: a warning that claims no more than the log shows.
        var unknown = Assert.Single(ReadSync(SyncSession(20, Now.AddHours(-1), "0x82AC000B", throttled: true, retry: true)).Analysis.Issues, i => i.Type == DiagnosisIssueTypes.MdmSync);
        Assert.Equal(DiagnosisIssueStates.Waiting, unknown.State);
        Assert.Contains("the sync log shows no successful sync before it", unknown.Title);

        // Without throttling in the same session, or without a retry, the failure stands.
        foreach (var failed in new[]
        {
            SyncSession(20, Now.AddHours(-1), "0x82AC000B", retry: true),
            SyncSession(20, Now.AddHours(-1), "0x82AC000B", throttled: true),
        })
        {
            var issue = Assert.Single(ReadSync(SyncSession(10, Now.AddHours(-5), "0x0"), failed).Analysis.Issues, i => i.Type == DiagnosisIssueTypes.MdmSync);
            Assert.Equal(DiagnosisIssueStates.LastFailedStateUnknown, issue.State);
            Assert.Equal("The device management sync failed.", issue.Title);
        }

        // Throttling of an older session explains nothing about a newer failure.
        var older = Assert.Single(ReadSync(SyncSession(10, Now.AddHours(-5), "0x0"), SyncSession(20, Now.AddHours(-3), "0x82AC000B", throttled: true, retry: true),
            SyncSession(30, Now.AddHours(-1), "0x82AC000B")).Analysis.Issues, i => i.Type == DiagnosisIssueTypes.MdmSync);
        Assert.Equal(DiagnosisIssueStates.LastFailedStateUnknown, older.State);
    }

    [Fact]
    public void A_failed_setting_carries_its_readable_path_cut_to_300_characters()
    {
        _h.Registry.Put(@"TEST\Enrollments\" + Enrollment, "ProviderID", "MS DM Server");
        _h.Registry.Put(@"TEST\Enrollments\" + Enrollment, "EnrollmentState", 1);
        var path = "./Device/Vendor/MSFT/Policy/Config/Contoso/" + new string('S', 400);
        var record = FakeMdmEvents.New(404, 7, Now.AddHours(-1), ("EnrollmentID", Enrollment), ("CommandType", "Replace"), ("CSPURI", path));
        record.Level = 2;
        _h.MdmEvents.Events = (log, _) => log == Mdm.AdminLog ? new[] { record } : Array.Empty<MdmEvent>();
        _h.Clock.UtcNow = Now;
        var notes = new DiagnosisReadNotes();
        var analysis = DeviceDiagnosis.Read(_h.NewRun(), null, new string('d', 32), notes: notes, forPackage: true);
        var issue = Assert.Single(analysis.Issues, i => i.Type == "configurationSetting");
        Assert.Equal(300, issue.SettingPath.Length);
        Assert.Equal(path.Substring(0, 300), issue.SettingPath);
        Assert.DoesNotContain("Contoso", issue.SubjectKey);
        Assert.Equal(Enrollment, notes.EnrollmentId);
    }

    [Fact]
    public void A_failed_win32_app_issue_carries_the_app_name()
    {
        var apps = new AppStateReadout { Present = true };
        apps.Rows.Add(new AppStateRow
        {
            AppId = "11111111-2222-3333-4444-555555555555", ScopeId = AppState.DeviceScopeId, Verdict = "RETRY-HELPS", Intent = "Required",
            Name = "Contoso Viewer", ErrorCode = "0x80070643", KeyWrittenUtc = Now.AddHours(-1),
        });
        _h.Clock.UtcNow = Now;
        var analysis = DeviceDiagnosis.Read(_h.NewRun(), apps, new string('e', 32), forPackage: true);
        Assert.Equal("Contoso Viewer", Assert.Single(analysis.Issues).Name);
    }

    [Fact]
    public void The_live_answer_carries_neither_the_app_name_nor_the_setting_path()
    {
        _h.Registry.Put(@"TEST\Enrollments\" + Enrollment, "ProviderID", "MS DM Server");
        _h.Registry.Put(@"TEST\Enrollments\" + Enrollment, "EnrollmentState", 1);
        var record = FakeMdmEvents.New(404, 7, Now.AddHours(-1), ("EnrollmentID", Enrollment), ("CommandType", "Replace"),
            ("CSPURI", "./Device/Vendor/MSFT/Policy/Config/Contoso/Setting"));
        record.Level = 2;
        _h.MdmEvents.Events = (log, _) => log == Mdm.AdminLog ? new[] { record } : Array.Empty<MdmEvent>();
        var apps = new AppStateReadout { Present = true };
        apps.Rows.Add(new AppStateRow
        {
            AppId = "11111111-2222-3333-4444-555555555555", ScopeId = AppState.DeviceScopeId, Verdict = "RETRY-HELPS", Intent = "Required",
            Name = "Contoso Viewer", ErrorCode = "0x80070643", KeyWrittenUtc = Now.AddHours(-1),
        });
        _h.Clock.UtcNow = Now;
        // The live route's own analysis.
        var analysis = DiagnosisWorker.LiveSnapshot(_h.NewRun(), apps, new string('f', 32), 1, Now);
        Assert.Equal("", Assert.Single(analysis.Issues, i => i.Type == "win32Install").Name);
        var setting = Assert.Single(analysis.Issues, i => i.Type == "configurationSetting");
        Assert.Null(setting.SettingPath);
        Assert.Equal("", setting.Name);
        using var buffer = new MemoryStream();
        DiagnosisSnapshot.Write(buffer, analysis);
        var json = Encoding.UTF8.GetString(buffer.ToArray());
        Assert.DoesNotContain("Contoso", json);
        Assert.DoesNotContain("settingPath", json);
        Assert.Null(analysis.Areas);
    }

    // --- The package ------------------------------------------------------------------------------

    /// <summary>The compression method and whether a ZIP64 record is used, per entry, from the zip's central directory.</summary>
    internal static Dictionary<string, (int Method, bool Zip64)> CentralDirectory(string zipPath)
    {
        var bytes = File.ReadAllBytes(zipPath);
        var result = new Dictionary<string, (int, bool)>(StringComparer.Ordinal);
        var end = -1;
        for (var i = bytes.Length - 22; i >= 0; i--)
        {
            if (BitConverter.ToUInt32(bytes, i) == 0x06054b50) { end = i; break; }
        }
        Assert.True(end >= 0, "no end of central directory");
        // A ZIP64 end-of-central-directory locator would sit right before it.
        Assert.False(end >= 20 && BitConverter.ToUInt32(bytes, end - 20) == 0x07064b50, "ZIP64 end record");
        var offset = (int)BitConverter.ToUInt32(bytes, end + 16);
        var count = BitConverter.ToUInt16(bytes, end + 10);
        for (var n = 0; n < count; n++)
        {
            Assert.Equal(0x02014b50u, BitConverter.ToUInt32(bytes, offset));
            var method = BitConverter.ToUInt16(bytes, offset + 10);
            var nameLength = BitConverter.ToUInt16(bytes, offset + 28);
            var extraLength = BitConverter.ToUInt16(bytes, offset + 30);
            var commentLength = BitConverter.ToUInt16(bytes, offset + 32);
            var name = Encoding.UTF8.GetString(bytes, offset + 46, nameLength);
            var zip64 = false;
            for (var e = offset + 46 + nameLength; e + 4 <= offset + 46 + nameLength + extraLength;)
            {
                var id = BitConverter.ToUInt16(bytes, e);
                var size = BitConverter.ToUInt16(bytes, e + 2);
                zip64 |= id == 0x0001;
                e += 4 + size;
            }
            result[name] = (method, zip64);
            offset += 46 + nameLength + extraLength + commentLength;
        }
        return result;
    }

    [Fact]
    public void The_package_analysis_explains_the_device_with_app_names_areas_device_facts_and_missing_parts()
    {
        var (package, zipPath) = PackageWithFailures();
        Assert.Equal(EngineExitCode.Warnings, package.CollectDiag());
        var analysis = AnalysisIn(zipPath);
        Assert.Equal(DiagnosisContract.SchemaVersion, analysis.Header.SchemaVersion);
        var app = Assert.Single(analysis.Issues, i => i.Type == "win32Install");
        Assert.Equal("Contoso Viewer", app.Name);
        Assert.Contains(analysis.Issues, i => i.Type == "msiInstall");
        Assert.Contains(analysis.Issues, i => i.Type == "remediation");
        Assert.Contains(analysis.Issues, i => i.Type == "esp");
        Assert.Equal(DeviceId, analysis.Header.Device.DeviceId);
        Assert.Equal(TenantId, analysis.Header.Device.TenantId);
        Assert.Equal("10.0.26100.4061", analysis.Header.Device.OsBuild);
        Assert.Equal(Enrollment, analysis.Header.Device.EnrollmentId);
        Assert.Equal("W. Europe Standard Time", analysis.Header.Device.TimeZone);
        // The MSIX bridge did not answer: its part is missing, and the header says so.
        Assert.Contains("the MSIX line-of-business app installs", analysis.Header.Missing);
        Assert.Equal(13, analysis.Areas.Count);
        Assert.Equal("ok", analysis.Areas.Single(a => a.Area == "join").Verdict);
        Assert.Equal("ok", analysis.Areas.Single(a => a.Area == "imeService").Verdict);
        Assert.Equal("ok", analysis.Areas.Single(a => a.Area == "mdmCertificate").Verdict);
        Assert.Equal("ok", analysis.Areas.Single(a => a.Area == "bitLocker").Verdict);
        Assert.Equal("notCollected", analysis.Areas.Single(a => a.Area == "signInToken").Verdict);

        var entries = CentralDirectory(zipPath);
        Assert.Equal(8, entries["diagnosis/analysis.json"].Method);
        Assert.All(entries.Values, e => Assert.Contains(e.Method, new[] { 0, 8 }));
        Assert.All(entries.Values, e => Assert.False(e.Zip64));
    }

    /// <summary>A package of a device with failures in each table (the MSIX bridge does not answer), ready to collect.</summary>
    private (TestPackage Package, string ZipPath) PackageWithFailures()
    {
        var output = _folder.Combine("out");
        Directory.CreateDirectory(output);
        _h.Clock.UtcNow = Now;
        _h.CertificateExpiryUtc = Now.AddDays(200);
        _h.ServiceControl.States["IntuneManagementExtension"] = "Running";
        _h.ModernApps.DeviceFails = new InvalidOperationException("The MDM WMI Bridge is not available.");
        _h.Registry.Put(@"TEST\Enrollments\" + Enrollment, "ProviderID", "MS DM Server");
        _h.Registry.Put(@"TEST\Enrollments\" + Enrollment, "EnrollmentState", 1);
        _h.Processes.Respond = request => request.Label == "dsregcmd /status"
            ? FakeProcessRunner.Exit(0, string.Join("\r\n", Border, "| Device State                                                         |", Border, "AzureAdJoined : YES", "DomainJoined : NO",
                Border, "| Device Details                                                       |", Border, "DeviceId : " + DeviceId,
                Border, "| Tenant Details                                                       |", Border, "TenantId : " + TenantId))
            : throw new InvalidOperationException(request.Label + " must not run");
        var run = _h.NewRun();
        run.OutputDirectory = output;
        run.LogDirectory = _folder.Combine("no-logs");
        run.TimeLimitMinutes = 30;
        run.DeviceReadouts = Facts().Readouts;
        var apps = new AppStateReadout { Present = true, Scopes = 1 };
        apps.Rows.Add(new AppStateRow
        {
            AppId = "11111111-2222-3333-4444-555555555555", ScopeId = AppState.DeviceScopeId, ScopeRef = "Device", Verdict = "RETRY-HELPS", Intent = "Required",
            ErrorCode = "0x80070643", KeyWrittenUtc = Now.AddHours(-1),
        });
        var package = new TestPackage(run)
        {
            OnToolExists = _ => false,
            OnReadAppState = () => apps,
            OnAppNames = _ => new Dictionary<string, string> { ["11111111-2222-3333-4444-555555555555"] = "Contoso Viewer" },
            OnReadRemediations = FailedRemediations,
            OnReadMsiApps = FailedMsi,
            OnProfileErrors = () => new List<ProfileErrorRow>(),
            OnEspState = EspRows,
        };
        return (package, Path.Combine(output, EndpointToolbelt.Engine.Support.SupportPackage.PackageName));
    }

    private static DiagnosisAnalysis AnalysisIn(string zipPath)
    {
        using var zip = ZipFile.OpenRead(zipPath);
        using var stream = zip.GetEntry("diagnosis/analysis.json").Open();
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return DiagnosisJson.Deserialize(copy.ToArray());
    }

    [Fact]
    public void A_part_of_the_analysis_that_fails_is_left_out_and_the_rest_stays()
    {
        var (package, zipPath) = PackageWithFailures();
        package.OnTableIssues = table => table == "remediations" ? throw new InvalidOperationException("broken table") : null;
        package.OnAreaBuilders = builders => builders.Select(b => b.Id == DiagnosisAreaIds.Tpm
            ? (b.Id, (Func<DeviceAreaFacts, DiagnosisArea>)(_ => throw new InvalidOperationException("broken area"))) : b).ToList();
        package.OnHeaderDevice = () => throw new InvalidOperationException("broken device");
        Assert.Equal(EngineExitCode.Warnings, package.CollectDiag());
        var analysis = AnalysisIn(zipPath);
        // The failing area is unknown; every other area is still there.
        Assert.Equal(13, analysis.Areas.Count);
        var tpm = analysis.Areas.Single(a => a.Area == "tpm");
        Assert.Equal("unknown", tpm.Verdict);
        Assert.Equal(DeviceAreas.UnreadableSummary, tpm.Summary);
        Assert.Equal("ok", analysis.Areas.Single(a => a.Area == "bitLocker").Verdict);
        // The failing issues are left out and named; the other tables' issues stay.
        Assert.DoesNotContain(analysis.Issues, i => i.Type == "remediation");
        Assert.Contains(analysis.Issues, i => i.Type == "msiInstall");
        Assert.Contains(analysis.Issues, i => i.Type == "esp");
        Assert.Contains("diagnosis/analysis.json: remediation issues", analysis.Header.Missing);
        // The failing device block is left out.
        Assert.Null(analysis.Header.Device);
    }

    [Fact]
    public void The_service_readouts_reach_the_engine_through_the_request_as_tokens_only()
    {
        var request = new EndpointToolbelt.Service.Engine.EngineRequest
        {
            Action = "CollectDiag",
            DeviceReadouts = new DeviceReadouts
            {
                Compliance = new ComplianceReadout { BitLocker = "on", RecoveryPassword = false, Tpm = "ready", TpmVersion = "2.0", SecureBoot = "on", FirewallDomain = "on", FirewallPrivate = "off", FirewallPublic = "on c:\\x" },
                Clock = new ClockReadout { OffsetSeconds = -12.5, Source = "domain", HostTimeProvider = true },
            },
            DeviceReadoutsUtc = DiagnosisRules.Utc(Now),
        };
        var node = JsonNode.Parse(Encoding.UTF8.GetString(MessageFraming.Serialize(request)));
        var readouts = DeviceAreas.ReadoutsFrom(node.Get("deviceReadouts"));
        Assert.Equal("on", readouts.Compliance.BitLocker);
        Assert.False(readouts.Compliance.RecoveryPassword);
        Assert.Equal("off", readouts.Compliance.FirewallPrivate);
        Assert.Null(readouts.Compliance.FirewallPublic);
        Assert.Equal(-12.5, readouts.Clock.OffsetSeconds);
        Assert.True(readouts.Clock.HostTimeProvider);
        Assert.Null(DeviceAreas.ReadoutsFrom(JsonNode.Parse("{\"Other\":1}")));
    }

    // --- The user's entry ---------------------------------------------------------------------

    private static DsregInfo UserDsreg() => DsregInfo.Parse(new[]
    {
        "AzureAdJoined : YES", "DomainJoined : NO", "AzureAdPrt : YES", "AzureAdPrtUpdateTime : 2026-12-06 09:00:00.000 UTC",
        "TenantName : Contoso", "UserEmail : alex@contoso.example", "NgcSet : YES", "NgcKeyId : {99999999-aaaa-bbbb-cccc-dddddddddddd}",
        "PolicyEnabled : YES", "DeviceEligible : YES", "SessionIsNotRemote : YES", @"WorkplaceThumbprint : C:\Users\alex",
        "User SID : S-1-12-1-1111111111-2222222222-3333333333-4444444444",
    });

    [Fact]
    public void The_user_entry_holds_the_user_areas_and_nothing_that_names_the_user()
    {
        var rows = new List<HealthResult>
        {
            new() { Name = HealthChecks.Connectivity, Status = HealthStatus.Pass, Detail = "manage.microsoft.com answered through proxy.contoso.example (HTTP 200)", Outcome = "reachable" },
            WorkAccountRows.Hello(UserDsreg(), null, null),
        };
        var user = UserDiagnosis.Build(UserDsreg(), rows, Now.AddMinutes(-1), "1.2.0", Now);
        Assert.Equal("user", user.Header.Scope);
        Assert.Equal("complete", user.Header.Status);
        Assert.Equal(DiagnosisContract.SchemaVersion, user.Header.SchemaVersion);
        Assert.Null(user.Issues);
        Assert.Equal(new[] { "signInToken", "windowsHello", "connectivity" }, user.Areas.Select(a => a.Area));
        var token = user.Areas[0];
        Assert.Equal("ok", token.Verdict);
        Assert.Equal("yes", token.Evidence.Single(e => e.Kind == "azureAdPrt").Value);
        Assert.Equal("2026-12-06T09:00:00.0000000Z", token.Evidence.Single(e => e.Kind == "prtUpdatedUtc").Value);
        Assert.Equal("ok", user.Areas[1].Verdict);
        Assert.Equal("yes", user.Areas[1].Evidence.Single(e => e.Kind == "keyPresent").Value);
        Assert.Equal("ok", user.Areas[2].Verdict);
        Assert.Equal("reachable", user.Areas[2].Evidence.Single(e => e.Kind == "result").Value);
        Assert.Equal(DiagnosisRules.Utc(Now.AddMinutes(-1)), user.Areas[2].MeasuredUtc);

        var json = Encoding.UTF8.GetString(UserDiagnosis.Serialize(user));
        foreach (var never in new[] { "alex", "contoso.example", "S-1-", @"\Users", @"C:\", "Contoso", "99999999-aaaa" })
            Assert.DoesNotContain(never, json, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void User_areas_that_could_not_be_read_are_not_collected_and_a_missing_token_says_what_to_do()
    {
        var empty = UserDiagnosis.Build(new DsregInfo(), new List<HealthResult>(), null, "1.2.0", Now);
        Assert.Equal("partial", empty.Header.Status);
        Assert.All(empty.Areas, a => Assert.Equal("notCollected", a.Verdict));
        Assert.All(empty.Areas, a => Assert.Null(a.MeasuredUtc));

        var missing = UserDiagnosis.Build(DsregInfo.Parse(new[] { "AzureAdJoined : YES", "AzureAdPrt : NO", "NgcSet : NO", "PolicyEnabled : YES", "DeviceEligible : YES", "SessionIsNotRemote : YES" }),
            new List<HealthResult> { new() { Name = HealthChecks.Connectivity, Status = HealthStatus.Fail, Detail = "Not reachable: the connection timed out. Check the network or VPN", Outcome = "blocked" } }, Now, "1.2.0", Now);
        Assert.Equal(("warning", "support"), (missing.Areas[0].Verdict, missing.Areas[0].Next.Kind));
        Assert.Equal("warning", missing.Areas[1].Verdict);
        Assert.Contains("PIN", missing.Areas[1].Next.Text);
        Assert.Equal("problem", missing.Areas[2].Verdict);
        Assert.Equal("blocked", missing.Areas[2].Evidence.Single(e => e.Kind == "result").Value);

        var registered = UserDiagnosis.SignInToken(DsregInfo.Parse(new[] { "AzureAdJoined : NO", "DomainJoined : NO", "WorkplaceJoined : YES", "AzureAdPrt : NO" }), null);
        Assert.Equal("ok", registered.Verdict);
        Assert.Equal("registered", registered.Evidence.Single(e => e.Kind == "joinType").Value);
    }

    [Fact]
    public void The_connection_area_names_its_outcome_in_fixed_words_only()
    {
        foreach (var answer in (TargetAnswer[])Enum.GetValues(typeof(TargetAnswer)))
            Assert.Contains(ConnectivityTest.OutcomeWord(answer), new[] { "reachable", "inspected", "userOnly", "redirected", "blocked", "unknown" });
        var redirected = UserDiagnosis.Connectivity(new HealthResult
        {
            Name = HealthChecks.Connectivity, Status = HealthStatus.Fail, Outcome = ConnectivityTest.OutcomeWord(TargetAnswer.CaptivePortal),
            Detail = "Redirected to login.contoso.example. Sign in to the network in a browser",
        }, null);
        Assert.Equal("problem", redirected.Verdict);
        Assert.Equal("redirected", redirected.Evidence.Single(e => e.Kind == "result").Value);
        var json = Encoding.UTF8.GetString(DiagnosisJson.Serialize(new DiagnosisAnalysis { Header = new DiagnosisHeader(), Areas = new List<DiagnosisArea> { redirected } }));
        Assert.DoesNotContain("contoso", json, StringComparison.OrdinalIgnoreCase);
        // A row without a fixed outcome (an older row) is not known, never "ok".
        Assert.Equal("unknown", UserDiagnosis.Connectivity(new HealthResult { Name = HealthChecks.Connectivity, Status = HealthStatus.Pass, Detail = "answered" }, null).Verdict);
    }

    [Fact]
    public void The_windows_hello_verdict_follows_dsregcmd_and_the_check_status_not_the_rows_words()
    {
        var setUp = DsregInfo.Parse(new[] { "AzureAdJoined : YES", "NgcSet : YES", "SessionIsNotRemote : YES" });
        // Words that would once have read as "unknown" do not decide; dsregcmd does, and the evidence carries it.
        var area = UserDiagnosis.WindowsHello(setUp, new HealthResult { Name = HealthChecks.WindowsHello, Status = HealthStatus.Pass, Detail = "Unknown wording" }, null);
        Assert.Equal("ok", area.Verdict);
        Assert.Equal("yes", area.Evidence.Single(e => e.Kind == "ngcSet").Value);
        // Reworded rows cannot turn an unanswered or remote state into "ok".
        var remote = DsregInfo.Parse(new[] { "AzureAdJoined : YES", "NgcSet : YES", "SessionIsNotRemote : NO" });
        Assert.Equal("unknown", UserDiagnosis.WindowsHello(remote, new HealthResult { Name = HealthChecks.WindowsHello, Status = HealthStatus.Pass, Detail = "Fine" }, null).Verdict);
        var silent = DsregInfo.Parse(new[] { "AzureAdJoined : YES", "SessionIsNotRemote : YES" });
        Assert.Equal("unknown", UserDiagnosis.WindowsHello(silent, new HealthResult { Name = HealthChecks.WindowsHello, Status = HealthStatus.Pass, Detail = "Fine" }, null).Verdict);
        Assert.Equal("warning", UserDiagnosis.WindowsHello(setUp, new HealthResult { Name = HealthChecks.WindowsHello, Status = HealthStatus.Warn, Detail = "Fine" }, null).Verdict);
        // Every "ok" carries dsregcmd's answer as evidence.
        var notSetUp = UserDiagnosis.WindowsHello(DsregInfo.Parse(new[] { "AzureAdJoined : YES", "NgcSet : NO", "SessionIsNotRemote : YES" }), null, null);
        Assert.Equal("ok", notSetUp.Verdict);
        Assert.Equal("no", notSetUp.Evidence.Single(e => e.Kind == "ngcSet").Value);
    }

    [Fact]
    public void Saving_the_package_adds_the_user_entry_once_compressed_and_without_ZIP64()
    {
        var received = _folder.Combine("received.zip");
        using (var zip = ZipFile.Open(received, ZipArchiveMode.Create))
        {
            foreach (var name in new[] { "diagnosis/analysis.json", UserDiagnosis.Entry })
            {
                using var writer = new StreamWriter(zip.CreateEntry(name, CompressionLevel.Optimal).Open());
                writer.Write(name == UserDiagnosis.Entry ? "{\"from\":\"the service\"}" : "{\"header\":{}}");
            }
        }
        var downloads = _folder.Combine("downloads");
        var user = UserDiagnosis.Build(UserDsreg(), new List<HealthResult>(), Now, "1.2.0", Now);
        var (path, notAdded) = EndpointToolbelt.App.Core.SupportPackage.Save(new ReceivedFile { Name = "pkg.zip", Path = received }, downloads, Now, null, null, null, "CONTOSO\\alex", "PC-01", () => user, "Device report");
        Assert.Empty(notAdded);
        using (var zip = ZipFile.OpenRead(path))
        {
            Assert.Single(zip.Entries, e => e.FullName == UserDiagnosis.Entry);
            using var reader = new StreamReader(zip.GetEntry(UserDiagnosis.Entry).Open());
            var text = reader.ReadToEnd();
            Assert.DoesNotContain("the service", text);
            Assert.Equal("user", DiagnosisJson.Deserialize(Encoding.UTF8.GetBytes(text)).Header.Scope);
        }
        var entries = CentralDirectory(path);
        Assert.Equal(8, entries[UserDiagnosis.Entry].Method);
        Assert.Equal(8, entries["diagnosis/analysis.json"].Method);
        Assert.All(entries.Values, e => Assert.False(e.Zip64));
    }

    [Fact]
    public void A_user_entry_that_cannot_be_built_or_serialized_is_left_out_and_the_package_is_saved()
    {
        var oversized = UserDiagnosis.Build(UserDsreg(), new List<HealthResult>(), Now, "1.2.0", Now);
        oversized.Areas[0].Summary = new string('x', DiagnosisContract.MaxPackageBytes + 1);
        foreach (var build in new Func<DiagnosisAnalysis>[] { () => throw new InvalidOperationException("broken"), () => oversized })
        {
            var received = _folder.Combine(Guid.NewGuid().ToString("N") + ".zip");
            using (var zip = ZipFile.Open(received, ZipArchiveMode.Create))
            using (var writer = new StreamWriter(zip.CreateEntry("diagnosis/analysis.json").Open()))
                writer.Write("{\"header\":{}}");
            var (path, notAdded) = EndpointToolbelt.App.Core.SupportPackage.Save(new ReceivedFile { Name = "pkg.zip", Path = received }, _folder.Combine("downloads"), Now,
                null, null, null, "CONTOSO\\alex", "PC-01", build, "Device report");
            Assert.Equal(new[] { UserDiagnosis.Entry }, notAdded);
            using var saved = ZipFile.OpenRead(path);
            Assert.Null(saved.GetEntry(UserDiagnosis.Entry));
            Assert.NotNull(saved.GetEntry("diagnosis/analysis.json"));
            Assert.False(File.Exists(received));
        }
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using EndpointToolbelt.App.Core;
using EndpointToolbelt.Platform;
using Xunit;

namespace EndpointToolbelt.Tests;

public class PackageInventoryTests
{
    private static byte[] Zip(params (string Name, byte[] Data)[] entries)
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, data) in entries)
            {
                using var output = zip.CreateEntry(name).Open();
                output.Write(data, 0, data.Length);
            }
        }
        return stream.ToArray();
    }

    private static byte[] Utf8(string text) => Encoding.UTF8.GetBytes(text);

    private static byte[] Utf16(string text) => Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes(text)).ToArray();

    private static byte[] Evtx()
    {
        var bytes = new byte[128];
        Encoding.ASCII.GetBytes("ElfFile\0").CopyTo(bytes, 0);
        return bytes;
    }

    private static byte[] Mdm() => Zip(
        ("MdmDiagReport_RegistryDump.reg", Utf16(
            "Windows Registry Editor Version 5.00\r\n\r\n" +
            @"[HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Enrollments\{11111111-2222-3333-4444-555555555555}]" + "\r\n" +
            "\"ProviderID\"=\"MS DM Server\"\r\n\"EnrollmentState\"=dword:00000001\r\n\r\n" +
            @"[HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\Autopilot\EnrollmentStatusTracking\Device\Setup\Apps\Tracking\Sidecar\Win32App_Contoso]" + "\r\n" +
            "\"InstallationState\"=dword:00000003\r\n")),
        ("AutopilotDDSZTDFile.json", Utf8("{\"CloudAssignedOobeConfig\":1310}")),
        ("microsoft-windows-devicemanagement-enterprise-diagnostics-provider-admin.evtx", Evtx()),
        ("microsoft-windows-devicemanagement-enterprise-diagnostics-provider-sync.evtx", Evtx()),
        ("microsoft-windows-moderndeployment-diagnostics-provider-autopilot.evtx", Evtx()),
        ("microsoft-windows-bits-client-operational.evtx", Evtx()),
        ("MDMDiagHtmlReport.html", Utf8("<!DOCTYPE html><html><body>report</body></html>")));

    private static EvtxFileResult Fake(string path)
    {
        Assert.True(File.Exists(path));
        var bytes = File.ReadAllBytes(path);
        Assert.True(EvtxFileReader.HasSignature(bytes));
        return _byOrder.Count > 0 ? _byOrder.Dequeue() : new EvtxFileResult();
    }

    private static Queue<EvtxFileResult> _byOrder = new();

    private static EventText Ev(string channel, int id, long record, string hresult = null) => new()
    {
        Channel = channel,
        Provider = "Microsoft-Windows-DeviceManagement-Enterprise-Diagnostics-Provider",
        Id = id,
        Level = 4,
        RecordId = record,
        Fields = hresult == null ? new List<KeyValuePair<string, string>>() : new List<KeyValuePair<string, string>> { new("HRESULT", hresult) },
    };

    private static EventText Activity(EventText ev)
    {
        ev.TimeCreatedUtc = new DateTime(2026, 12, 17, 9, 0, 0, DateTimeKind.Utc);
        ev.Fields = new List<KeyValuePair<string, string>> { new("CSPURI", "./Device/Vendor/MSFT/Policy/Config/Contoso/Setting") };
        return ev;
    }

    [Fact]
    public void A_support_package_with_mdm_diagnostics_lists_its_files_and_fills_the_cards()
    {
        _byOrder = new Queue<EvtxFileResult>(new[]
        {
            new EvtxFileResult { Events = new[] { Activity(Ev(PackageCards.AdminChannel, 814, 1)) } },
            new EvtxFileResult { Events = new[] { Ev(PackageCards.SyncChannel, 208, 1), Ev(PackageCards.SyncChannel, 209, 2, "0x00000000") } },
            new EvtxFileResult { Events = new[] { Ev(PackageCards.AutopilotChannel, 100, 3) } },
        });
        var outer = Zip(
            ("HealthReport.txt", Utf8("report")),
            ("dsregcmd_status.txt", Utf8("             AzureAdJoined : YES\r\n")),
            ("dsregcmd_status_user.txt", Utf8("                AzureAdPrt : YES\r\n")),
            ("diagnosis/analysis.json", Utf8(Analysis("ok"))),
            ("IMELogs/IntuneManagementExtension.log", Utf8("<![LOG[Started]LOG]!><time=\"09:15:04.1234567\" date=\"12-18-2026\" component=\"AgentExecutor\" context=\"\" type=\"1\" thread=\"1\" file=\"\">")),
            ("MDMDiagnostics.zip", Mdm()));
        using var reader = SafeZipReader.Open(outer);
        var root = Path.Combine(Path.GetTempPath(), "tb-inventory-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var result = PackageInventory.Read(reader, Fake, root);
            Assert.Contains(result.Items, i => i.Path == "MDMDiagnostics.zip/MdmDiagReport_RegistryDump.reg" && i.Format.StartsWith("Registry"));
            Assert.Contains(result.Items, i => i.Path == "IMELogs/IntuneManagementExtension.log" && i.Format == "Log (Intune Management Extension)");
            Assert.All(result.Cards, c => Assert.Equal(CardState.Ok, c.State));
            var enrollment = result.Cards.Single(c => c.Area == "Enrollment");
            Assert.Contains(enrollment.Proof, p => p.Source == "diagnosis/analysis.json" && p.Text.Contains("2026-12-18T09:00:00Z"));
            Assert.Contains(enrollment.Proof, p => p.Where == "AzureAdPrt");
            Assert.Contains("dsregcmd_status_user.txt", enrollment.Coverage);
            Assert.Empty(_byOrder);
            Assert.Empty(Directory.GetFileSystemEntries(root));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void The_registry_dump_of_the_mdm_diagnostics_is_read_and_other_logs_of_the_autopilot_provider_are_no_gap()
    {
        _byOrder = new Queue<EvtxFileResult>(new[]
        {
            new EvtxFileResult { Events = new[] { Ev(PackageCards.AutopilotChannel, 100, 3) } },
        });
        var mdm = Zip(
            ("MdmDiagReport_RegistryDump.reg", Utf8(
                @"[HKEY_LOCAL_MACHINE\software\microsoft\enrollments\11111111-2222-3333-4444-555555555555]" + "\r\n" +
                "    \"EnrollmentState\"=DWORD:00000001\r\n    \"ProviderID\"=\"MS DM Server\"\r\n\r\n" +
                @"[HKEY_LOCAL_MACHINE\software\microsoft\windows\autopilot\EnrollmentStatusTracking]" + "\r\n\r\n")),
            ("microsoft-windows-moderndeployment-diagnostics-provider-autopilot.evtx", Evtx()),
            ("microsoft-windows-moderndeployment-diagnostics-provider-diagnostics.evtx", Evtx()),
            ("microsoft-windows-moderndeployment-diagnostics-provider-managementservice.evtx", Evtx()));
        using var reader = SafeZipReader.Open(Zip(("dsregcmd_status.txt", Utf8("             AzureAdJoined : YES\r\n")), ("MDMDiagnostics.zip", mdm)));
        var root = Path.Combine(Path.GetTempPath(), "tb-inventory-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var result = PackageInventory.Read(reader, Fake, root);
            Assert.Empty(_byOrder);
            Assert.Equal(CardState.Ok, result.Cards.Single(c => c.Area == "Enrollment").State);
            var autopilot = result.Cards.Single(c => c.Area == "Autopilot and ESP");
            Assert.Equal(CardState.NotPresent, autopilot.State);
            Assert.Contains("already in use", autopilot.Summary);
            Assert.All(result.Cards, c => Assert.DoesNotContain("Read only in part", c.Coverage));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void An_event_log_named_as_windows_names_it_counts_for_the_checks()
    {
        var error = Ev(PackageCards.AutopilotChannel, 100, 3);
        error.Level = 2;
        error.Provider = "Microsoft-Windows-ModernDeployment-Diagnostics-Provider";
        _byOrder = new Queue<EvtxFileResult>(new[] { new EvtxFileResult { Events = new[] { error } } });
        using var reader = SafeZipReader.Open(Zip(("dsregcmd_status.txt", Utf8("             AzureAdJoined : YES\r\n")),
            ("Microsoft-Windows-ModernDeployment-Diagnostics-Provider%4Autopilot.evtx", Evtx()), ("Microsoft-Windows-ModernDeployment-Diagnostics-Provider%4ManagementService.evtx", Evtx()),
            ("Microsoft-Windows-Provisioning-Diagnostics-Provider%4Admin.evtx", Utf8("not an event log"))));
        var root = Path.Combine(Path.GetTempPath(), "tb-inventory-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var autopilot = PackageInventory.Read(reader, Fake, root).Cards.Single(c => c.Area == "Autopilot and ESP");
            Assert.Empty(_byOrder);
            Assert.Equal(CardState.Problem, autopilot.State);
            Assert.Contains("Read only in part", autopilot.Coverage);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    private const string TrackedKey = @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\Autopilot\EnrollmentStatusTracking\Device\Setup\Apps\Tracking\Sidecar\Win32App_Contoso";
    private const string OtherKey = @"HKEY_LOCAL_MACHINE\SOFTWARE\Contoso";

    [Theory]
    // A file with only why the device has no profile, and no file at all.
    [InlineData("{\"ErrorCode\":1,\"ErrorReason\":\"Contoso\"}", "", CardState.Problem)]
    [InlineData(null, "", CardState.Problem)]
    // A cut or empty file may be a profile; a tracked item decides; a cut export may miss one.
    [InlineData("{\"CloudAssignedOobeConfig\":1310", "", CardState.NotProven)]
    [InlineData("", "", CardState.NotProven)]
    [InlineData(null, "\r\n[" + TrackedKey + "]\r\n\"InstallationState\"=dword:00000003\r\n", CardState.Ok)]
    [InlineData(null, "\r\n[" + OtherKey + "]\r\n\"Contoso\"=\"Contoso\r\n", CardState.NotProven)]
    public void A_fresh_device_preparation_failure_is_a_problem_only_when_the_package_is_read_whole(string profile, string more, CardState expected)
    {
        const string Key = @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Provisioning\AutopilotSettings\DevicePreparation";
        var files = new List<(string, byte[])>
        {
            ("MdmDiagReport_RegistryDump.reg", Utf16("Windows Registry Editor Version 5.00\r\n\r\n[" + Key + "]\r\n\"PageStatus\"=dword:00000004\r\n\"PageEnabled\"=dword:00000001\r\n\"PageErrorCode\"=dword:80004005\r\n\r\n["
                + Key + "\\MDMProvider]\r\n\"EndTimeInUtc\"=\"2026-12-18T08:40:00Z\"\r\n" + more)),
        };
        if (profile != null) { files.Add(("AutopilotDDSZTDFile.json", Utf8(profile))); }
        using var reader = SafeZipReader.Open(Zip(("diagnosis/analysis.json", Utf8(Analysis("ok"))), ("MDMDiagnostics.zip", Zip(files.ToArray()))));
        var card = PackageInventory.Read(reader, _ => new EvtxFileResult()).Cards.Single(c => c.Area == "Autopilot and ESP");
        Assert.Equal(expected, card.State);
        Assert.Contains(card.Proof, p => p.Text.StartsWith("Windows Autopilot device preparation failed on 2026-12-18 (0x80004005)", StringComparison.Ordinal));
    }

    private const string AppId = "22222222-3333-4444-5555-666666666666";

    private static string AppAnalysis() =>
        "{\"header\":{\"schemaVersion\":\"1.2\",\"measuredUtc\":\"2026-12-18T10:20:00Z\"},\"areas\":[],\"issues\":[" +
        "{\"subjectKey\":\"app:" + AppId + ":device\",\"type\":\"win32Detection\",\"title\":\"The app installed but its detection did not find it.\"," +
        "\"name\":\"Contoso Reader\",\"revision\":3,\"intent\":\"install\",\"state\":\"failing\",\"evidenceLevel\":\"observed\",\"attempts\":3,\"attemptsLowerBound\":false," +
        "\"firstFailureUtc\":\"2026-12-18T10:06:47Z\",\"lastFailureUtc\":\"2026-12-18T10:16:22Z\",\"eventIds\":[]," +
        "\"lastFailure\":{\"utc\":\"2026-12-18T10:16:22Z\",\"phase\":\"detection\",\"codes\":[{\"value\":\"0x87D1041C\",\"meaning\":\"The app was installed but detection did not find it.\"}]}," +
        "\"next\":{\"kind\":\"handOver\",\"reason\":\"packaging\",\"text\":\"Give this to the packaging team; a retry does not help.\"}," +
        "\"detectionRulesUtc\":\"2026-12-18T10:00:00Z\",\"detectionRules\":[" +
        "{\"index\":1,\"kind\":\"registry\",\"what\":\"HKLM SOFTWARE/Contoso/Reader Version at least 5.2 (64-bit view)\",\"result\":\"fail\",\"found\":\"the key does not exist\",\"nearMisses\":[\"the same key in the 32-bit view\"]}," +
        "{\"index\":2,\"kind\":\"file\",\"what\":\"reader.exe exists\",\"result\":\"pass\",\"found\":\"the file exists\",\"nearMisses\":[]}]}," +
        "{\"subjectKey\":\"mdmSync:11111111-2222-3333-4444-555555555555\",\"type\":\"mdmSync\",\"title\":\"The last sync worked.\",\"name\":\"\",\"state\":\"resolved\",\"evidenceLevel\":\"confirmed\",\"attempts\":0,\"attemptsLowerBound\":false,\"eventIds\":[],\"next\":{\"kind\":\"none\"}}]}";

    [Fact]
    public void The_verdicts_per_app_of_the_package_diagnosis_are_shown_with_rules_next_step_and_the_apps_own_log_lines()
    {
        using var reader = SafeZipReader.Open(Zip(
            ("PackageIndex.txt", Utf8("index")),
            ("diagnosis/analysis.json", Utf8(AppAnalysis())),
            ("IMELogs/IntuneManagementExtension.log", Utf8("<![LOG[Started]LOG]!><time=\"09:15:04.1234567\" date=\"12-18-2026\" component=\"AgentExecutor\" context=\"\" type=\"1\" thread=\"1\" file=\"\">")),
            ("IMELogs/AppWorkload.log", Utf8("<![LOG[" + AppId + " detection]LOG]!><time=\"10:16:22.1234567\" date=\"12-18-2026\" component=\"AppWorkload\" context=\"\" type=\"3\" thread=\"1\" file=\"\">"))));
        var result = PackageInventory.Read(reader, _ => new EvtxFileResult());
        Assert.NotNull(result.Analysis);
        var rows = LogSources.FromPackage(result);
        var marker = rows.Single(r => r.Kind == LogKind.Marker && r.Message.StartsWith("Apps and items", StringComparison.Ordinal));
        Assert.Contains("1 needs attention", marker.Message);
        var apps = rows.Where(r => r.Component == LogSources.AppCheck).ToList();
        Assert.Equal(2, apps.Count);
        // The open one first, as the diagnosis judged it: the viewer adds no verdict of its own.
        var app = apps[0];
        Assert.Equal(LogKind.Error, app.Kind);
        Assert.StartsWith("Contoso Reader: FAILING. Win32 app detection", app.Message);
        Assert.Contains("0x87D1041C", app.Message);
        Assert.Contains(app.Details, d => d.StartsWith("0x87D1041C: The app was installed", StringComparison.Ordinal));
        Assert.Contains(app.Details, d => d.StartsWith("Rule 1 fails (registry)", StringComparison.Ordinal) && d.Contains("similar: the same key in the 32-bit view"));
        Assert.Contains(app.Details, d => d.StartsWith("Rule 2 passes (file)", StringComparison.Ordinal));
        Assert.Contains(app.Details, d => d.StartsWith("Next step: Hand over to IT support. Give this to the packaging team", StringComparison.Ordinal));
        Assert.Contains(app.Details, d => d.Contains("3 failed attempts"));
        Assert.Equal(new DateTime(2026, 12, 18, 10, 16, 22, DateTimeKind.Utc), app.Utc);
        // Enter opens the app install log with the app's ID searched.
        Assert.Equal("IMELogs/AppWorkload.log", app.Opens);
        Assert.Equal(AppId, app.Finds);
        Assert.Equal(LogKind.Ok, apps[1].Kind);
        Assert.Empty(apps[1].Opens);
    }

    [Fact]
    public void An_open_item_after_many_resolved_ones_is_counted_and_shown_within_the_cap()
    {
        var resolved = string.Join(",", Enumerable.Range(0, DiagnosisPage.MaxIssues + 5).Select(i =>
            "{\"subjectKey\":\"esp:" + i + "\",\"type\":\"esp\",\"title\":\"Done.\",\"name\":\"Item " + i + "\",\"state\":\"resolved\",\"evidenceLevel\":\"confirmed\",\"attempts\":0,\"attemptsLowerBound\":false,\"eventIds\":[],\"next\":{\"kind\":\"none\"}}"));
        var failing = "{\"subjectKey\":\"esp:last\",\"type\":\"esp\",\"title\":\"Failed.\",\"name\":\"Last item\",\"state\":\"failing\",\"evidenceLevel\":\"observed\",\"attempts\":1,\"attemptsLowerBound\":false,\"eventIds\":[],\"next\":{\"kind\":\"none\"}}";
        var json = "{\"header\":{\"schemaVersion\":\"1.2\",\"issuesTruncated\":2},\"areas\":[],\"issues\":[" + resolved + "," + failing + "]}";
        using var reader = SafeZipReader.Open(Zip(("PackageIndex.txt", Utf8("index")), ("diagnosis/analysis.json", Utf8(json))));
        var rows = LogSources.FromPackage(PackageInventory.Read(reader, _ => new EvtxFileResult()));
        Assert.Contains("1 needs attention", rows.Single(r => r.Kind == LogKind.Marker && r.Message.StartsWith("Apps and items", StringComparison.Ordinal)).Message);
        Assert.StartsWith("Last item: FAILING", rows.First(r => r.Component == LogSources.AppCheck && r.Kind != LogKind.Warning).Message);
        Assert.Contains(rows, r => r.Component == LogSources.AppCheck && r.Message.StartsWith("6 more items", StringComparison.Ordinal));
        // Items the package itself left out are said, so the count is never read as complete.
        Assert.Contains(rows, r => r.Kind == LogKind.Warning && r.Message.StartsWith("2 items were left out of the package's diagnosis", StringComparison.Ordinal));
    }

    [Fact]
    public void A_package_without_a_readable_diagnosis_says_so_instead_of_showing_verdicts_per_app()
    {
        using var unreadable = SafeZipReader.Open(Zip(("PackageIndex.txt", Utf8("index")), ("diagnosis/analysis.json", Utf8("{\"header\":{\"schemaVersion\":\"9.0\"}}"))));
        var result = PackageInventory.Read(unreadable, _ => new EvtxFileResult());
        Assert.Null(result.Analysis);
        var rows = LogSources.FromPackage(result);
        Assert.Contains(rows, r => r.Kind == LogKind.Warning && r.Message.Contains("schema this version does not read") && r.Message.Contains("verdicts per app are not shown"));
        Assert.DoesNotContain(rows, r => r.Component == LogSources.AppCheck);

        using var none = SafeZipReader.Open(Zip(("PackageIndex.txt", Utf8("index"))));
        var plain = LogSources.FromPackage(PackageInventory.Read(none, _ => new EvtxFileResult()));
        Assert.Contains(plain, r => r.Message.StartsWith("No Endpoint Toolbelt diagnosis in this package", StringComparison.Ordinal));
    }

    private static string Analysis(string certificate) =>
        "{\"header\":{\"measuredUtc\":\"2026-12-18T09:30:00Z\"},\"issues\":[],\"areas\":[" +
        "{\"area\":\"mdmCertificate\",\"verdict\":\"" + certificate + "\",\"summary\":\"The Intune MDM device certificate is valid.\",\"measuredUtc\":\"2026-12-18T09:00:00Z\"}," +
        "{\"area\":\"tpm\",\"verdict\":\"problem\",\"summary\":\"Not on a card.\"}]}";

    [Fact]
    public void The_package_diagnosis_adds_dated_evidence_and_a_measured_problem_is_never_hidden()
    {
        using var reader = SafeZipReader.Open(Zip(
            ("PackageIndex.txt", Utf8("index")),
            ("NotAdded.txt", Utf8("MDMDiagnostics.zip: the collector timed out\r\n")),
            ("diagnosis/analysis.json", Utf8(Analysis("problem")))));
        var result = PackageInventory.Read(reader, _ => new EvtxFileResult());
        var enrollment = result.Cards.Single(c => c.Area == "Enrollment");
        Assert.Equal(CardState.Problem, enrollment.State);
        Assert.StartsWith("The Intune MDM device certificate", enrollment.Summary);
        Assert.DoesNotContain(result.Cards.SelectMany(c => c.Proof), p => p.Text.Contains("Not on a card"));
        Assert.Contains(result.Notes, n => n.StartsWith("NotAdded.txt names 1 line", StringComparison.Ordinal));
    }

    [Fact]
    public void An_autopilot_trace_without_its_event_log_is_named_not_proven()
    {
        using var reader = SafeZipReader.Open(Zip(("Autopilot.etl", new byte[] { 1, 2, 3, 4 })));
        var autopilot = PackageInventory.Read(reader, _ => new EvtxFileResult()).Cards.Single(c => c.Area == "Autopilot and ESP");
        Assert.Equal(CardState.NotProven, autopilot.State);
        Assert.Contains("ETL trace", autopilot.Summary);
    }

    [Fact]
    public void A_support_package_without_mdm_diagnostics_says_they_were_left_out()
    {
        using var reader = SafeZipReader.Open(Zip(("HealthReport.txt", Utf8("report")), ("PackageIndex.txt", Utf8("Endpoint Toolbelt support package"))));
        var result = PackageInventory.Read(reader, _ => throw new InvalidOperationException("no event log to read"));
        Assert.All(result.Cards.Where(c => c.Area != "Enrollment"), c => Assert.Equal(CardState.LeftOut, c.State));
    }

    [Fact]
    public void A_bare_zip_says_not_proven_never_ok()
    {
        using var reader = SafeZipReader.Open(Zip(("notes.txt", Utf8("hello"))));
        var result = PackageInventory.Read(reader, _ => new EvtxFileResult());
        Assert.All(result.Cards, c => Assert.Equal(CardState.NotProven, c.State));
        Assert.Equal("Text", result.Items.Single().Format);
    }

    [Fact]
    public void An_unreadable_mdm_package_is_not_called_left_out()
    {
        using var reader = SafeZipReader.Open(Zip(("PackageIndex.txt", Utf8("Endpoint Toolbelt support package")), (PackageInventory.MdmPackageName, Utf8("not a zip"))));
        var result = PackageInventory.Read(reader, _ => new EvtxFileResult());
        Assert.All(result.Cards, c => Assert.Equal(CardState.NotProven, c.State));
        Assert.Contains(result.Notes, n => n.Contains("could not be read"));
    }

    [Fact]
    public void Events_read_before_windows_stopped_are_kept_and_the_log_counts_as_read_in_part()
    {
        _byOrder = new Queue<EvtxFileResult>(new[]
        {
            new EvtxFileResult { Events = new[] { Activity(Ev(PackageCards.AdminChannel, 814, 1)) } },
            new EvtxFileResult { Refused = "Windows could not read the event log: Contoso test.", Events = new[] { Ev(PackageCards.SyncChannel, 208, 1), Ev(PackageCards.SyncChannel, 209, 2, "0x00000000") } },
            new EvtxFileResult { Events = new[] { Ev(PackageCards.AutopilotChannel, 100, 3) } },
        });
        using var reader = SafeZipReader.Open(Zip(("PackageIndex.txt", Utf8("index")), ("MDMDiagnostics.zip", Mdm())));
        var root = Path.Combine(Path.GetTempPath(), "tb-inventory-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var sync = PackageInventory.Read(reader, Fake, root).Cards.Single(c => c.Area == "Sync");
            Assert.Equal(CardState.NotProven, sync.State);
            Assert.Contains(sync.Proof, p => p.Text.StartsWith("Read only in part", StringComparison.Ordinal));
            Assert.Contains(sync.Proof, p => p.Text.StartsWith("Session ended", StringComparison.Ordinal));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void A_refused_copy_of_a_card_log_is_a_gap_and_a_package_cut_before_the_mdm_package_is_not_left_out()
    {
        using (var reader = SafeZipReader.Open(Zip(
            ("PackageIndex.txt", Utf8("index")),
            ("dsregcmd_status.txt", Utf8("             AzureAdJoined : YES\r\n")),
            ("DSREGCMD_STATUS.TXT", Utf8("             AzureAdJoined : NO\r\n")))))
        {
            var enrollment = PackageInventory.Read(reader, _ => new EvtxFileResult()).Cards.Single(c => c.Area == "Enrollment");
            Assert.Contains(enrollment.Proof, p => p.Text.StartsWith("Read only in part", StringComparison.Ordinal));
        }

        var many = new[] { ("PackageIndex.txt", Utf8("index")) }
            .Concat(Enumerable.Range(0, SafeZipReader.MaxEntries).Select(i => ("notes/" + i + ".txt", Utf8("x"))))
            .Concat(new[] { (PackageInventory.MdmPackageName, Mdm()) }).ToArray();
        using var cut = SafeZipReader.Open(Zip(many));
        var result = PackageInventory.Read(cut, _ => new EvtxFileResult());
        Assert.DoesNotContain(result.Cards, c => c.State == CardState.LeftOut);
        Assert.All(result.Cards, c => Assert.NotEqual(CardState.Ok, c.State));
    }

    [Fact]
    public void A_card_log_or_registry_export_that_cannot_be_read_is_a_gap_and_a_folder_named_like_the_mdm_package_is_refused()
    {
        _byOrder = new Queue<EvtxFileResult>(new[]
        {
            new EvtxFileResult { Events = new[] { Activity(Ev(PackageCards.AdminChannel, 814, 1)) } },
            new EvtxFileResult { Events = new[] { Ev(PackageCards.SyncChannel, 208, 1), Ev(PackageCards.SyncChannel, 209, 2, "0x00000000") } },
            new EvtxFileResult { Events = new[] { Ev(PackageCards.AutopilotChannel, 100, 3) } },
        });
        using var reader = SafeZipReader.Open(Zip(
            ("PackageIndex.txt", Utf8("index")),
            ("Logs/microsoft-windows-devicemanagement-enterprise-diagnostics-provider-sync.evtx", Utf8("not an event log")),
            ("Logs/extra.reg", Utf8("not a registry export")),
            ("MDMDiagnostics.zip/microsoft-windows-devicemanagement-enterprise-diagnostics-provider-sync.evtx", Evtx()),
            ("MDMDiagnostics.zip", Mdm())));
        var root = Path.Combine(Path.GetTempPath(), "tb-inventory-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var result = PackageInventory.Read(reader, Fake, root);
            var sync = result.Cards.Single(c => c.Area == "Sync");
            Assert.Equal(CardState.NotProven, sync.State);
            Assert.Contains(sync.Proof, p => p.Text.Contains("is not a readable event log"));
            Assert.Contains(result.Items, i => i.Path == "MDMDiagnostics.zip/microsoft-windows-devicemanagement-enterprise-diagnostics-provider-sync.evtx" && i.Note.Contains("clashes"));
            Assert.Contains(result.Cards.Single(c => c.Area == "Enrollment").Proof, p => p.Text.Contains("is not a readable registry export"));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void A_refused_copy_of_the_mdm_package_or_a_log_holding_another_logs_events_leaves_its_cards_open_and_refused_rows_never_open()
    {
        _byOrder = new Queue<EvtxFileResult>(new[]
        {
            new EvtxFileResult { Events = new[] { Activity(Ev(PackageCards.AdminChannel, 814, 1)) } },
            new EvtxFileResult { Events = new[] { Ev(PackageCards.SyncChannel, 208, 1), Ev(PackageCards.SyncChannel, 209, 2, "0x00000000") } },
            new EvtxFileResult { Events = new[] { Ev(PackageCards.AutopilotChannel, 100, 3) } },
        });
        using var reader = SafeZipReader.Open(Zip(
            ("PackageIndex.txt", Utf8("index")),
            ("MDMDiagnostics.zip", Mdm()),
            ("MDMDiagnostics.zip", Mdm())));
        var root = Path.Combine(Path.GetTempPath(), "tb-inventory-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var result = PackageInventory.Read(reader, Fake, root);
            Assert.NotEqual(CardState.Ok, result.Cards.Single(c => c.Area == "Sync").State);
            Assert.Contains(result.Items, i => i.Refused);
            var rows = LogSources.FromPackage(result);
            Assert.Equal(result.Items.Count(i => !i.Refused), rows.Count(r => r.Opens.Length > 0));
        }
        finally
        {
            Directory.Delete(root, true);
        }

        _byOrder = new Queue<EvtxFileResult>(new[]
        {
            new EvtxFileResult { Events = new[] { Activity(Ev(PackageCards.AdminChannel, 814, 1)) } },
            new EvtxFileResult { Events = new[] { Ev(PackageCards.AutopilotChannel, 100, 4) }, Unreadable = 1 },
            new EvtxFileResult { Events = new[] { Ev(PackageCards.AutopilotChannel, 100, 3) } },
        });
        using var other = SafeZipReader.Open(Zip(("PackageIndex.txt", Utf8("index")), ("MDMDiagnostics.zip", Mdm())));
        Directory.CreateDirectory(root);
        try
        {
            var result = PackageInventory.Read(other, Fake, root);
            var sync = result.Cards.Single(c => c.Area == "Sync");
            Assert.Equal(CardState.NotProven, sync.State);
            Assert.Contains(sync.Proof, p => p.Text.Contains("holds events of"));
        }
        finally
        {
            Directory.Delete(root, true);
        }

        // A file that holds the events of two logs: each is read under its own log, so a policy failure there is found.
        var policyFailure = Ev(PackageCards.AdminChannel, 404, 3);
        policyFailure.Fields = new List<KeyValuePair<string, string>> { new("CSPURI", "./Device/Vendor/MSFT/Policy/Config/Contoso/Setting"), new("CommandType", "Replace") };
        policyFailure.Level = 2;
        _byOrder = new Queue<EvtxFileResult>(new[]
        {
            new EvtxFileResult { Events = new[] { Activity(Ev(PackageCards.AdminChannel, 814, 1)) } },
            new EvtxFileResult { Events = new[] { Ev(PackageCards.SyncChannel, 208, 1), Ev(PackageCards.SyncChannel, 209, 2, "0x00000000"), policyFailure } },
            new EvtxFileResult { Events = new[] { Ev(PackageCards.AutopilotChannel, 100, 3) } },
        });
        using var mixed = SafeZipReader.Open(Zip(("PackageIndex.txt", Utf8("index")), ("MDMDiagnostics.zip", Mdm())));
        Directory.CreateDirectory(root);
        try
        {
            var result = PackageInventory.Read(mixed, Fake, root);
            Assert.Equal(CardState.Problem, result.Cards.Single(c => c.Area == "Policies").State);
            Assert.NotEqual(CardState.Ok, result.Cards.Single(c => c.Area == "Sync").State);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }
}

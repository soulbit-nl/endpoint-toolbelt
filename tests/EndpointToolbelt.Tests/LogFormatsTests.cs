using System.Text;
using EndpointToolbelt.Platform;
using Xunit;

namespace EndpointToolbelt.Tests;

public class LogFormatsTests
{
    private static LogFormatGuess Bytes(byte[] head, string name) => LogFormats.FromBytes(head, head.Length, name);

    private static LogFormatGuess Lines(string name, params string[] lines) => LogFormats.FromLines(lines, name);

    [Fact]
    public void Archives_event_logs_and_binary_files_are_recognised_by_their_first_bytes()
    {
        Assert.Equal(LogFormatKind.EventLog, Bytes(new byte[] { 0x45, 0x6C, 0x66, 0x46, 0x69, 0x6C, 0x65, 0x00, 1, 2 }, "Admin.evtx").Kind);
        Assert.Equal(LogFormatKind.Cabinet, Bytes(Encoding.ASCII.GetBytes("MSCF\0\0\0\0"), "diag.cab").Kind);
        Assert.Equal(LogFormatKind.Zip, Bytes(new byte[] { 0x50, 0x4B, 0x03, 0x04, 0x14, 0 }, "MDMDiagnostics.zip").Kind);
        Assert.Equal("OneDrive log", Bytes(Encoding.ASCII.GetBytes("EBFGONED\0\0\0"), "SyncEngine.odl").Variant);
        Assert.Equal("trace", Bytes(Encoding.ASCII.GetBytes("plain looking"), "WindowsUpdate.20261218.etl").Variant);
        Assert.Equal(LogFormatKind.Binary, Bytes(new byte[] { 0x01, 0x00, 0x7F, 0x02, 0x03 }, "unknown.bin").Kind);
    }

    [Fact]
    public void Text_with_a_byte_order_mark_or_without_one_is_left_to_the_line_rules()
    {
        Assert.Null(Bytes(new byte[] { 0xFF, 0xFE, (byte)'W', 0, (byte)'i', 0 }, "export.reg"));
        Assert.Null(Bytes(new byte[] { 0xEF, 0xBB, 0xBF, (byte)'a' }, "a.log"));
        Assert.Null(Bytes(Encoding.ASCII.GetBytes("2026-12-18 17:15:02, Info  CBS  Session"), "CBS.log"));
        // UTF-16 little-endian without a byte order mark has zero bytes but is text.
        Assert.Null(Bytes(Encoding.Unicode.GetBytes("=== Verbose logging started: 18-12-2026"), "install.log"));
    }

    [Fact]
    public void A_registry_export_and_a_windows_installer_log_are_told_apart()
    {
        Assert.Equal(LogFormatKind.RegistryExport, Lines("dump.reg", "Windows Registry Editor Version 5.00", "", @"[HKEY_LOCAL_MACHINE\SOFTWARE\Contoso]").Kind);
        Assert.Equal(LogFormatKind.RegistryExport, Lines("MdmDiagReport_RegistryDump.reg", @"[HKEY_LOCAL_MACHINE\software\contoso]", "", @"[HKEY_LOCAL_MACHINE\software\contoso\agent]", "    \"Enabled\"=DWORD:00000001").Kind);
        Assert.NotEqual(LogFormatKind.RegistryExport, Lines("agent.log", @"[HKEY_LOCAL_MACHINE\software\contoso]", "was read").Kind);
        Assert.Equal(LogFormatKind.MsiVerbose, Lines("install.log", "=== Verbose logging started: 18-12-2026  17:10:01  Build type: SHIP UNICODE 5.00.10011.00 ===", "MSI (c) (1A:2B) [17:10:01:112]: Resetting cached policy values").Kind);
        Assert.Equal(LogFormatKind.MsiVerbose, Lines("install.log",
            "MSI (s) (1A:2B) [17:10:05:112]: Doing action: InstallFinalize",
            "Action start 17:10:05: InstallFinalize.",
            "MSI (s) (1A:2B) [17:10:12:401]: Note: 1: 2203").Kind);
    }

    [Fact]
    public void Cmtrace_logs_are_named_by_their_writer()
    {
        const string ime = "<![LOG[[Win32App] Processing app]LOG]!><time=\"17:52:13.4382213\" date=\"12-18-2026\" component=\"AppWorkload\" context=\"\" type=\"1\" thread=\"4\" file=\"\">";
        const string ccm = "<![LOG[Process 8842 terminated with exitcode: 1603]LOG]!><time=\"10:14:39.008-060\" date=\"12-18-2026\" component=\"AppEnforce\" context=\"\" type=\"3\" thread=\"4120\" file=\"appenforce.cpp:945\">";
        const string psadt = "<![LOG[[Start-ADTProcess] Execution failed with exit code [1603].]LOG]!><time=\"17:20:04.123\" date=\"12-18-2026\" component=\"Start-ADTProcess\" context=\"\" type=\"3\" thread=\"1\" file=\"\">";

        Assert.Equal("Intune Management Extension", Lines("AppWorkload-20261218-175213.log", ime).Variant);
        Assert.Equal("Configuration Manager", Lines("AppEnforce.log", ccm).Variant);
        Assert.Equal("PSADT", Lines("Contoso_Agent_Install.log", psadt).Variant);
    }

    [Fact]
    public void Servicing_logs_that_share_one_line_format_are_told_apart_by_component_or_name()
    {
        const string cbs = "2026-12-18 17:15:04, Error                 CBS    Failed to internally open package. [HRESULT = 0x800f0805 - CBS_E_INVALID_PACKAGE]";
        const string dism = "2026-12-18 17:16:10, Info                  DISM   DISM.EXE: Executing command line: DISM.exe /Online /Cleanup-Image /RestoreHealth";
        const string setup = "2026-12-18 16:02:11, Info                  MOUPG  CSetupManager::ExecuteInstallMode: Starting.";

        Assert.Equal("CBS", Lines("CBS.log", dism).Variant);
        Assert.Equal("DISM", Lines("dism.log", cbs).Variant);
        Assert.Equal("Windows Setup errors", Lines("setuperr.log", setup).Variant);
        Assert.Equal("CBS", Lines("copy.txt", cbs, cbs).Variant);
        Assert.Equal("DISM", Lines("copy.txt", dism).Variant);
        Assert.Equal("Windows Setup", Lines("copy.txt", setup).Variant);
    }

    [Theory]
    [InlineData("setupapi.dev.log", ">>>  [Device Install (Hardware initiated) - PCI\\VEN_8086&DEV_0001\\CONTOSO]", LogFormatKind.SetupApi)]
    [InlineData("WindowsUpdate.log", "2026/12/18 17:40:18.9021144 1940  5112  Agent           *FAILED* [8024401C] Method failed", LogFormatKind.WindowsUpdate)]
    [InlineData("Profile-20261218.log", "[17:04:12.884][tid:00001204.00001208][ERROR:00000020] Error opening VHD(X) file", LogFormatKind.FsLogix)]
    [InlineData("MSTeams_2026-12-18_17-42-39.00.log", "2026-12-18T17:42:40.112004+01:00 0x00000824 <ERR> WIL: Exception(1) tid(824) 8007007A", LogFormatKind.Teams)]
    [InlineData("WinGet-2026-12-18-17-22-10.402.log", "2026-12-18 17:22:14.918 [FAIL] InstallFlow.cpp(142): ReturnHr(1) tid(9c4) 8A15001E", LogFormatKind.WinGet)]
    [InlineData("MPLog-20261218-173001.log", "2026-12-18T17:30:04.146Z MAPS Report Send (hr=0x80072ee2 httpcode=451).", LogFormatKind.DefenderLog)]
    [InlineData("MpCmdRun.log", "MpCmdRun: Command Line: \"MpCmdRun.exe\" -SignatureUpdate", LogFormatKind.DefenderCommandLog)]
    [InlineData("msedge_installer.log", "[1218/173208.905:ERROR:install_worker.cc(312)] Failed to install Edge. HRESULT=0x80070005", LogFormatKind.EdgeInstaller)]
    [InlineData("CONTOSO-0042-20261218-1710.log", "12/18/2026 17:10:19.882\tOFFICECL (0x1a20)\t0x1a24\t\tClick-To-Run Non Task Error\tay6bd\tUnexpected\tHttpTransport", LogFormatKind.ClickToRun)]
    public void Each_documented_line_format_is_recognised(string name, string line, LogFormatKind kind) =>
        Assert.Equal(kind, Lines(name, line).Kind);

    [Fact]
    public void Structured_text_formats_are_recognised()
    {
        Assert.Equal(LogFormatKind.W3c, Lines("u_ex261218.log", "#Software: Microsoft Internet Information Services 10.0", "#Version: 1.0", "#Fields: date time cs-method sc-status").Kind);
        Assert.Equal(LogFormatKind.JsonLines, Lines("events.log", "{\"level\":\"INFO\"}", "{\"level\":\"ERROR\"}").Kind);
        Assert.Equal(LogFormatKind.Json, Lines("AutopilotDDSZTDFile.json", "{", "  \"CloudAssignedDomainJoinMethod\": 0", "}").Kind);
        Assert.Equal(LogFormatKind.Xml, Lines("MDMDiagReport.xml", "<?xml version=\"1.0\"?>", "<MDMEnterpriseDiagnosticsReport>").Kind);
        Assert.Equal("MDM diagnostics report", Lines("MDMDiagHtmlReport.html", "<!DOCTYPE html>", "<html>").Variant);
        Assert.Equal("semicolon", Lines("export.txt", "Name;Result;Code", "Contoso Reader;Failed;0x87D1041C").Variant);
        Assert.Equal("comma", Lines("Win32AppState.csv", "\"App\",\"Result\",\"Code\"", "\"Contoso Reader, x64\",\"Failed\",\"0x87D1041C\"").Variant);
    }

    [Fact]
    public void A_prose_log_with_commas_stays_plain_and_a_vendor_without_a_published_format_is_named()
    {
        Assert.Equal(LogFormatKind.Plain, Lines("notes.log", "Started the run, then waited, then stopped.", "Stopped the run, then left, then came back.").Kind);
        var vendor = Lines("PanGPS.log", "(P2104-T3108)Error( 412): 12/18/26 17:15:02:114 Failed to connect to portal vpn.contoso.example");
        Assert.Equal(LogFormatKind.Plain, vendor.Kind);
        Assert.Equal("GlobalProtect", vendor.Variant);
        Assert.NotEqual("", vendor.Note);
    }

    [Fact]
    public void A_giant_line_is_only_sampled_in_part()
    {
        var giant = new string('x', 300_000);
        Assert.Equal(LogFormatKind.Plain, Lines("big.log", giant, giant).Kind);
    }
}

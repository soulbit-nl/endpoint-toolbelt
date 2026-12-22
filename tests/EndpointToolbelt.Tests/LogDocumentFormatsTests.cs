using System.Linq;
using EndpointToolbelt.App.Core;
using EndpointToolbelt.Platform;
using Xunit;

namespace EndpointToolbelt.Tests;

public class LogDocumentFormatsTests
{
    private static LogDocument Load(string fileName, params string[] lines)
    {
        var document = new LogDocument { FileName = fileName };
        document.Load(lines);
        return document;
    }

    [Fact]
    public void A_windows_installer_log_is_read_with_its_own_rules()
    {
        var document = Load("install.log",
            "=== Verbose logging started: 18-12-2026  17:10:10  Build type: SHIP UNICODE 5.00.10011.00  Calling process: C:\\Windows\\system32\\msiexec.exe ===",
            "MSI (s) (1A:2B) [17:10:11:000]: Product: Contoso Agent -- Error 1722. There is a problem with this Windows Installer package.",
            "MSI (s) (1A:2B) [17:10:12:401]: Note: 1: 2203 2: C:\\Windows\\Installer\\inprogressinstallinfo.ipi 3: -2147287038",
            "MSI (s) (1A:2B) [17:10:14:000]: MainEngineThread is returning 1603");
        Assert.Equal(LogFormat.Structured, document.Format);
        Assert.Equal(LogFormatKind.MsiVerbose, document.Guess.Kind);
        Assert.Equal(2, document.Entries.Count(e => e.Kind == LogKind.Error));
        Assert.Equal("17:10:11", document.Entries[1].Time);
        Assert.Equal(2, document.Entries[1].Line);
    }

    [Fact]
    public void A_servicing_log_names_its_clock()
    {
        var document = Load("CBS.log",
            "2026-12-18 17:15:04, Info                  CBS    Starting TrustedInstaller initialization.",
            "2026-12-18 17:15:05, Error                 CBS    Failed to internally open package. [HRESULT = 0x800f0805 - CBS_E_INVALID_PACKAGE]");
        Assert.Equal(LogFormat.Structured, document.Format);
        var error = document.Entries.Single(e => e.Kind == LogKind.Error);
        Assert.Equal("CBS", error.Component);
        Assert.Equal("local time", error.Zone);
        Assert.StartsWith("Servicing", document.FormatName);
    }

    [Fact]
    public void A_registry_export_shows_one_entry_per_value()
    {
        var document = Load("export.reg",
            "Windows Registry Editor Version 5.00",
            "",
            @"[HKEY_LOCAL_MACHINE\SOFTWARE\Contoso]",
            "\"Enabled\"=dword:00000001",
            "\"Gone\"=-");
        Assert.Equal(LogFormat.Structured, document.Format);
        Assert.Equal(2, document.Entries.Count);
        Assert.Equal("Enabled = 1 (0x00000001)  (REG_DWORD)", document.Entries[0].Message);
        Assert.Equal(4, document.Entries[0].Line);
        Assert.Equal(LogKind.Change, document.Entries[1].Kind);
    }

    [Fact]
    public void Lines_added_later_keep_a_w3c_logs_columns()
    {
        var document = Load("u_ex261218.log",
            "#Software: Microsoft Internet Information Services 10.0",
            "#Version: 1.0",
            "#Fields: date time cs-method cs-uri-stem sc-status",
            "2026-12-18 09:00:00 GET /index.htm 200");
        Assert.Equal(LogFormat.Structured, document.Format);
        var from = document.Append(new[] { "2026-12-18 09:00:01 GET /missing.htm 404", "2026-12-18 09:00:02 POST /api 500" });
        Assert.Equal(0, from);
        Assert.Equal(new[] { LogKind.Ok, LogKind.Warning, LogKind.Error }, document.Entries.Select(e => e.Kind).ToArray());
        Assert.Equal("UTC", document.Entries[2].Zone);
    }

    [Fact]
    public void A_cmtrace_log_names_who_writes_it()
    {
        var document = Load("AppWorkload.log", "<![LOG[Started]LOG]!><time=\"09:15:04.1234567\" date=\"12-18-2026\" component=\"AppWorkload\" context=\"\" type=\"1\" thread=\"1\" file=\"\">");
        Assert.Equal(LogFormat.CmTrace, document.Format);
        Assert.Equal("Log (Intune Management Extension)", document.FormatName);

        // Nothing says who wrote it: the format is named, never a program that opens it.
        var unknown = Load("contoso.log", "<![LOG[Started]LOG]!><time=\"09:15:04.1234567\" date=\"12-18-2026\" component=\"Contoso\" context=\"\" type=\"1\" thread=\"1\" file=\"\">");
        Assert.Equal(LogFormat.CmTrace, unknown.Format);
        Assert.Equal("Log (Configuration Manager)", unknown.FormatName);
    }

    [Fact]
    public void Plain_text_stays_plain()
    {
        var document = Load("notes.txt", "Just some words.", "And more of them.");
        Assert.Equal(LogFormat.Plain, document.Format);
        Assert.Equal("plain text", document.FormatName);
    }
}

using System;
using System.Linq;
using EndpointToolbelt.Platform;
using Xunit;

namespace EndpointToolbelt.Tests;

public class LogLinesTests
{
    private static LogLineReader Reader(LogFormatKind kind, string variant = "", string file = "", DateTime? fileTime = null) =>
        new(new LogFormatGuess(kind, variant), file, fileTime);

    [Fact]
    public void A_servicing_line_gives_its_local_time_level_and_component()
    {
        var line = Reader(LogFormatKind.Servicing, "CBS").Read("2026-12-18 17:15:04, Error                 CBS    Failed to internally open package. [HRESULT = 0x800f0805 - CBS_E_INVALID_PACKAGE]");
        Assert.Equal(LogLevel.Error, line.Level);
        Assert.Equal("CBS", line.Component);
        Assert.Equal("2026-12-18", line.Date);
        Assert.Equal("17:15:04", line.Time);
        Assert.Equal(LogClock.LocalTime, line.Clock);
        Assert.Null(line.Instant);
        Assert.StartsWith("Failed to internally open package.", line.Message);
    }

    [Fact]
    public void A_line_without_the_format_continues_the_entry_before_it()
    {
        var line = Reader(LogFormatKind.Servicing).Read("    continuation of the previous record");
        Assert.True(line.Continues);
    }

    [Fact]
    public void Windows_update_marks_failed_lines()
    {
        var line = Reader(LogFormatKind.WindowsUpdate).Read("2026/12/18 17:40:18.9021144 1940  5112  Agent           *FAILED* [8024401C] Method failed [CAgentServiceManager::Detect]");
        Assert.Equal(LogLevel.Error, line.Level);
        Assert.Equal("Agent", line.Component);
        Assert.Equal("1940:5112", line.Thread);
    }

    [Fact]
    public void Setupapi_takes_the_section_time_and_marks_its_prefixes()
    {
        var reader = Reader(LogFormatKind.SetupApi);
        reader.Read(">>>  [Device Install (Hardware initiated) - PCI\\VEN_8086&DEV_0001\\CONTOSO]");
        reader.Read(">>>  Section start 2026/12/18 15:08:27.157");
        var warning = reader.Read("!    sig: Verifying file against specific (valid) catalog failed.");
        var error = reader.Read("!!!  dvi: Driver installation failed. Error = 0xE000024B");
        var exit = reader.Read("<<<  [Exit status: FAILURE(0xe000024b)]");
        Assert.Equal(LogLevel.Warning, warning.Level);
        Assert.Equal(LogLevel.Error, error.Level);
        Assert.Equal(LogLevel.Error, exit.Level);
        Assert.Equal("15:08:27.157", error.Time);
        Assert.Equal("2026-12-18", error.Date);
    }

    [Fact]
    public void Fslogix_takes_its_date_from_the_file_name_and_its_code_from_the_level()
    {
        var line = Reader(LogFormatKind.FsLogix, "", "Profile-20261218.log").Read("[17:04:12.884][tid:00001204.00001208][ERROR:00000020] Error opening VHD(X) file");
        Assert.Equal(LogLevel.Error, line.Level);
        Assert.Equal("ERROR:00000020", line.RawLevel);
        Assert.Equal("2026-12-18", line.Date);
        Assert.Equal(LogClock.LocalInferred, line.Clock);
    }

    [Fact]
    public void Teams_and_defender_lines_carry_an_exact_moment()
    {
        var teams = Reader(LogFormatKind.Teams).Read("2026-12-18T17:42:40.112004+01:00 0x00000824 <ERR> WIL: Exception(1) tid(824) 8007007A");
        Assert.Equal(LogLevel.Error, teams.Level);
        Assert.Equal(LogClock.Offset, teams.Clock);
        Assert.Equal(new DateTimeOffset(2026, 12, 18, 16, 42, 40, TimeSpan.Zero), teams.Instant.Value.ToUniversalTime().AddTicks(-(teams.Instant.Value.Ticks % TimeSpan.TicksPerSecond)));

        var defender = Reader(LogFormatKind.DefenderLog).Read("2026-12-18T17:30:04.146Z MAPS Report Send (hr=0x80072ee2 httpcode=451).");
        Assert.Equal(LogLevel.Error, defender.Level);
        Assert.Equal(LogClock.Utc, defender.Clock);
        var benign = Reader(LogFormatKind.DefenderLog).Read("2026-12-18T17:30:01.493Z [Cloud] Start of cloud request. hr=0x0");
        Assert.Equal(LogLevel.Info, benign.Level);
    }

    [Fact]
    public void Winget_reads_its_tag_as_the_level()
    {
        var line = Reader(LogFormatKind.WinGet).Read("2026-12-18 17:22:14.918 [FAIL] InstallFlow.cpp(142): ReturnHr(1) tid(9c4) 8A15001E");
        Assert.Equal(LogLevel.Error, line.Level);
        Assert.Equal("FAIL", line.Component);
        var info = Reader(LogFormatKind.WinGet).Read("2026-12-18 17:22:10.402 [CLI ] WinGet, version [1.9.25200]");
        Assert.Equal(LogLevel.Info, info.Level);
    }

    [Fact]
    public void Edge_lines_take_their_year_from_the_file_time_across_new_year()
    {
        var reader = Reader(LogFormatKind.EdgeInstaller, "", "msedge_installer.log", new DateTime(2027, 1, 2, 9, 0, 0, DateTimeKind.Utc));
        var december = reader.Read("[1231/235959.100:ERROR:install_worker.cc(312)] Failed to install Edge. HRESULT=0x80070005");
        var january = reader.Read("[0102/080000.000:INFO:setup_main.cc(1480)] Command Line: setup.exe");
        Assert.Equal("2026-12-31", december.Date);
        Assert.Equal("2027-01-02", january.Date);
        Assert.Equal(LogLevel.Error, december.Level);
        Assert.Equal(LogClock.LocalInferred, december.Clock);
    }

    [Fact]
    public void Click_to_run_calls_unexpected_an_error()
    {
        var line = Reader(LogFormatKind.ClickToRun).Read("12/18/2026 17:10:19.882\tOFFICECL (0x1a20)\t0x1a24\tClick-To-Run Non Task Error\t\tay6bd\tUnexpected\tHttpTransport::DoLoadFiles {\"ErrorCode\":30183}");
        Assert.Equal(LogLevel.Error, line.Level);
        Assert.Equal("2026-12-18", line.Date);
        var medium = Reader(LogFormatKind.ClickToRun).Read("12/18/2026 17:10:02.415\tOFFICECL (0x1a20)\t0x1a24\tClick-To-Run Non Task Error\t\taoh85\tMedium\tExecuting command");
        Assert.Equal(LogLevel.Info, medium.Level);
    }

    [Fact]
    public void Msi_marks_return_value_3_and_errors_but_not_notes()
    {
        var reader = Reader(LogFormatKind.MsiVerbose);
        Assert.Equal(LogLevel.Info, reader.Read("MSI (s) (1A:2B) [17:10:12:401]: Note: 1: 2203 2: C:\\Windows\\Installer\\inprogressinstallinfo.ipi 3: -2147287038").Level);
        Assert.Equal(LogLevel.Error, reader.Read("Action ended 17:10:12: InstallFinalize. Return value 3.").Level);
        Assert.Equal(LogLevel.Error, reader.Read("MSI (s) (1A:2B) [17:10:11:000]: Product: Contoso Agent -- Error 1722. There is a problem with this Windows Installer package.").Level);
        Assert.Equal(LogLevel.Ok, reader.Read("MSI (s) (1A:2B) [17:10:14:000]: MainEngineThread is returning 3010").Level);
        Assert.Equal(LogLevel.Error, reader.Read("MSI (s) (1A:2B) [17:10:14:000]: MainEngineThread is returning 1603").Level);
        Assert.Equal("17:10:12.401", reader.Read("MSI (s) (1A:2B) [17:10:12:401]: Doing action: InstallFinalize").Time);
    }

    [Fact]
    public void W3c_reads_its_columns_from_the_fields_line_also_when_they_change()
    {
        var reader = Reader(LogFormatKind.W3c);
        Assert.Null(reader.Read("#Fields: date time cs-method cs-uri-stem sc-status sc-substatus"));
        var error = reader.Read("2026-12-18 17:00:19 POST /enrollment 500 19");
        Assert.Equal(LogLevel.Error, error.Level);
        Assert.Equal("500.19", error.RawLevel);
        Assert.Equal(LogClock.Utc, error.Clock);
        Assert.Equal("POST /enrollment", error.Message);
        Assert.Null(reader.Read("#Fields: date time sc-status cs-uri-stem"));
        var ok = reader.Read("2026-12-18 17:01:00 200 /api/health");
        Assert.Equal(LogLevel.Ok, ok.Level);
        Assert.Equal("/api/health", ok.Fields["cs-uri-stem"]);
    }

    [Fact]
    public void A_table_reads_its_header_quoted_cells_and_a_cell_over_two_lines()
    {
        var reader = Reader(LogFormatKind.Csv, "comma");
        Assert.Null(reader.Read("\"TimestampUtc\",\"AppName\",\"Result\",\"Message\""));
        var row = reader.Read("\"2026-12-18T17:48:00Z\",\"Contoso Reader, x64\",\"Failed\",\"App was \"\"not\"\" detected\"");
        Assert.Equal("Contoso Reader, x64", row.Fields["AppName"]);
        Assert.Equal("App was \"not\" detected", row.Fields["Message"]);
        Assert.Equal(LogLevel.Error, row.Level);
        Assert.Equal(LogClock.Utc, row.Clock);
        Assert.Null(reader.Read("\"2026-12-18T17:49:00Z\",\"Contoso Agent\",\"OK\",\"first line"));
        var joined = reader.Read("second line\"");
        Assert.Equal("first line\nsecond line", joined.Fields["Message"]);
        Assert.Equal(LogLevel.Ok, joined.Level);
    }

    [Fact]
    public void A_table_takes_its_time_from_a_Time_or_Timestamp_column_with_or_without_a_zone()
    {
        var reader = Reader(LogFormatKind.Csv, "comma");
        Assert.Null(reader.Read("Time,Source,Level,Message"));
        var utc = reader.Read("2026-12-18T10:01:41Z,ContosoSetup,Error,Detection failed");
        Assert.Equal(LogClock.Utc, utc.Clock);
        Assert.Equal(new DateTimeOffset(2026, 12, 18, 10, 1, 41, TimeSpan.Zero), utc.Instant);
        Assert.Equal("2026-12-18", utc.Date);
        Assert.Equal("10:01:41", utc.Time);

        var zoned = Reader(LogFormatKind.Csv, "semicolon");
        Assert.Null(zoned.Read("Timestamp;Message"));
        var offset = zoned.Read("2026-12-18 11:01:41+01:00;Installed");
        Assert.Equal(LogClock.Offset, offset.Clock);
        Assert.Equal(new DateTimeOffset(2026, 12, 18, 10, 1, 41, TimeSpan.Zero), offset.Instant.Value.ToUniversalTime());
        var slashed = zoned.Read("2026/12/18 11:01:41+01:00;Installed again");
        Assert.Equal(LogClock.Offset, slashed.Clock);
        Assert.Equal(new DateTimeOffset(2026, 12, 18, 10, 1, 41, TimeSpan.Zero), slashed.Instant.Value.ToUniversalTime());

        var local = Reader(LogFormatKind.Csv, "comma");
        Assert.Null(local.Read("EventTime,Message"));
        var wall = local.Read("2026/12/18 10:01:41,Started");
        Assert.Equal(LogClock.LocalTime, wall.Clock);
        Assert.Null(wall.Instant);
        Assert.Equal(new DateTime(2026, 12, 18, 10, 1, 41), wall.Stamp);
    }

    [Fact]
    public void A_table_joins_a_Date_and_a_Time_column_and_never_takes_a_bare_number_or_an_unclear_date()
    {
        var reader = Reader(LogFormatKind.Csv, "comma");
        Assert.Null(reader.Read("Date,Time,Message"));
        var row = reader.Read("2026-12-18,10:01:41,Started");
        Assert.Equal(new DateTime(2026, 12, 18, 10, 1, 41), row.Stamp);

        var plain = Reader(LogFormatKind.Csv, "comma");
        Assert.Null(plain.Read("RunTime,Updated,Message"));
        // A duration in seconds and a date that does not say which part is the month stay untimed.
        var untimed = plain.Read("42,12/11/2026 10:01:41,Done");
        Assert.Null(untimed.Stamp);
        Assert.Null(untimed.Instant);
    }

    [Fact]
    public void A_json_line_gives_its_level_time_and_message_and_a_numeric_level_is_not_judged()
    {
        var reader = Reader(LogFormatKind.JsonLines);
        var line = reader.Read("{\"ts\":\"2026-12-18T17:45:03.904Z\",\"level\":\"ERROR\",\"component\":\"sync\",\"msg\":\"HTTP 429\",\"detail\":{\"code\":\"0x801901AD\"}}");
        Assert.Equal(LogLevel.Error, line.Level);
        Assert.Equal(LogClock.Utc, line.Clock);
        Assert.Equal("HTTP 429", line.Message);
        Assert.Equal("sync", line.Component);
        Assert.Equal("0x801901AD", line.Fields["detail.code"]);
        var numeric = reader.Read("{\"level\":50,\"msg\":\"something\"}");
        Assert.Equal(LogLevel.None, numeric.Level);
        Assert.Equal("50", numeric.RawLevel);
    }

    [Fact]
    public void Json_that_is_too_deep_or_not_an_object_is_refused()
    {
        Assert.Null(JsonFlat.Pairs("[1,2]"));
        Assert.Null(JsonFlat.Pairs("{not json}"));
        var deep = string.Concat(Enumerable.Repeat("{\"a\":", 40)) + "1" + new string('}', 40);
        Assert.Null(JsonFlat.Pairs(deep));
    }

    [Theory]
    [InlineData("2026-12-18 17:52:13.123 ERROR Could not reach the server", LogLevel.Error, "17:52:13.123")]
    [InlineData("2026-12-18T17:52:13Z [WARN] Retrying", LogLevel.Warning, "17:52:13")]
    [InlineData("[2026/12/18 17:52:13] INFO Started", LogLevel.Info, "17:52:13")]
    [InlineData("17:52:13 E Disk full", LogLevel.Error, "17:52:13")]
    [InlineData("12/18/2026 17:52:13 Connection failed", LogLevel.Error, "17:52:13")]
    [InlineData("Finished with 0 errors and 0 warnings", LogLevel.None, "")]
    [InlineData("Install complete, exit code 0", LogLevel.None, "")]
    [InlineData("ErrorCode: 0x00000000", LogLevel.None, "")]
    [InlineData("Finished with 0 errors, then the upload failed", LogLevel.Error, "")]
    [InlineData("Some warnings were written", LogLevel.Warning, "")]
    public void A_log_of_an_unknown_format_gets_a_common_time_and_an_honest_level(string text, LogLevel level, string time)
    {
        var line = Reader(LogFormatKind.Plain).Read(text);
        Assert.Equal(level, line.Level);
        Assert.Equal(time, line.Time);
    }

    [Fact]
    public void An_unknown_format_with_an_offset_has_an_exact_moment_and_one_without_stays_local()
    {
        var withZone = Reader(LogFormatKind.Plain).Read("2026-12-18T17:52:13+0100 INFO ok");
        Assert.Equal(LogClock.Offset, withZone.Clock);
        Assert.NotNull(withZone.Instant);
        var local = Reader(LogFormatKind.Plain).Read("2026-12-18 17:52:13 INFO ok");
        Assert.Equal(LogClock.LocalTime, local.Clock);
        Assert.Null(local.Instant);
    }

    [Fact]
    public void A_giant_line_is_read_without_running_out_of_time()
    {
        var giant = "2026-12-18 17:52:13 ERROR " + new string('a', 400_000);
        var line = Reader(LogFormatKind.Plain).Read(giant);
        Assert.Equal(LogLevel.Error, line.Level);
        Assert.Equal(giant, line.Text);
    }

    [Fact]
    public void A_quoted_cell_that_never_closes_is_shown_once_it_reaches_the_limit()
    {
        var reader = new LogLineReader(new LogFormatGuess(LogFormatKind.Csv));
        Assert.Null(reader.Read("Time,Result,Message"));
        Assert.Null(reader.Read("2026-12-18,Failed,\"starts here"));
        LogLine shown = null;
        for (var i = 0; i < 100 && shown == null; i++) { shown = reader.Read(new string('x', 4096)); }
        Assert.NotNull(shown);
        Assert.True(shown.Text.Length >= LogLineReader.MaxCsvRecord);
    }
}

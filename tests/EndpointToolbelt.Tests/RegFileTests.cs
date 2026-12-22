using System.Linq;
using EndpointToolbelt.Platform;
using Xunit;

namespace EndpointToolbelt.Tests;

public class RegFileTests
{
    // An escaped backslash as an export writes it, built here so the source holds no doubled backslash.
    private static readonly string Pair = new string('\\', 2);

    private static readonly string[] Export =
    {
        "\uFEFFWindows Registry Editor Version 5.00",
        "",
        @"[HKEY_LOCAL_MACHINE\SOFTWARE\Contoso\Agent]",
        "\"Path\"=\"C:" + Pair + "Program Files" + Pair + "Contoso" + Pair + "agent.exe\"",
        "\"Quote\"=\"say \\\"hi\\\"\"",
        "@=\"default\"",
        "\"Enabled\"=dword:00000001",
        "\"Big\"=hex(b):00,00,00,00,01,00,00,00",
        "\"Expand\"=hex(2):25,00,54,00,45,00,4d,00,50,00,25,00,00,00",
        "\"Multi\"=hex(7):61,00,00,00,62,00,00,00,00,00",
        "\"Blob\"=hex:01,02,\\",
        "  03,04",
        "\"Gone\"=-",
        "",
        @"[HKEY_LOCAL_MACHINE\SOFTWARE\Contoso\Empty]",
        "",
        @"[-HKEY_LOCAL_MACHINE\SOFTWARE\Contoso\Old]",
        "\"Ignored\"=dword:00000002",
    };

    [Fact]
    public void Every_value_type_is_read_as_text()
    {
        var values = RegFile.Read(Export);
        RegValue Value(string name) => values.Single(v => v.Name == name);
        Assert.Equal(@"C:\Program Files\Contoso\agent.exe", Value("Path").Data);
        Assert.Equal("say \"hi\"", Value("Quote").Data);
        Assert.Equal("default", values.Single(v => v.Name.Length == 0 && v.Kind == "REG_SZ").Data);
        Assert.Equal("1 (0x00000001)", Value("Enabled").Data);
        Assert.Equal("REG_DWORD", Value("Enabled").Kind);
        Assert.Equal("4294967296 (0x0000000100000000)", Value("Big").Data);
        Assert.Equal("%TEMP%", Value("Expand").Data);
        Assert.Equal("a | b", Value("Multi").Data);
        Assert.Equal("01 02 03 04", Value("Blob").Data);
        Assert.Equal(11, Value("Blob").Line);
        Assert.True(Value("Gone").Removed);
        Assert.Equal(@"HKEY_LOCAL_MACHINE\SOFTWARE\Contoso\Agent", Value("Path").Key);
    }

    [Fact]
    public void Empty_and_removed_keys_are_listed_without_their_values()
    {
        var values = RegFile.Read(Export);
        Assert.Contains(values, v => v.Key.EndsWith(@"\Empty") && v.Name.Length == 0 && v.Kind.Length == 0);
        var old = values.Single(v => v.Key.EndsWith(@"\Old"));
        Assert.True(old.Removed);
        Assert.DoesNotContain(values, v => v.Name == "Ignored");
    }

    // The layout of mdmdiagnosticstool's registry dump: no header, lower-case keys, indented values, no escapes.
    private static readonly string[] Dump =
    {
        @"[HKEY_LOCAL_MACHINE\software\microsoft\contoso]",
        "",
        @"[HKEY_LOCAL_MACHINE\software\microsoft\contoso\agent]",
        "    @=\"default\"",
        @"    ""Path""=""C:\Program Files\Contoso\""",
        "    \"Xml\"=\"<enabled/><data id=\"Contoso\" value=\"2\" />\"",
        "    \"Lines\"=\"<group>",
        "  <member name=\"contoso\" />",
        "",
        "</group>\"",
        "    \"Empty\"=\"\"",
        "    \"Enabled\"=DWORD:00000001",
        "    \"Ticks\"=QWORD:1a",
        "    \"List\"=MULTI_SZ:\"https://contoso.example/a\"",
        "    \"Text\"=hex(1):61,00,62,00,00,00",
        "    \"Expand\"=hex(2):25,00,54,00,25,00,00,00",
        "    \"Hash\"=hex(3):01,ab",
        "",
        @"[HKEY_LOCAL_MACHINE\software\microsoft\contoso\open]",
        "    \"Never\"=\"<closed",
        "  text",
        @"[HKEY_LOCAL_MACHINE\software\microsoft\contoso\last]",
        "    \"After\"=DWORD:00000002",
    };

    [Fact]
    public void A_registry_dump_without_a_header_is_read_with_its_own_rules()
    {
        Assert.True(RegFile.IsDump(Dump));
        var values = RegFile.Read(Dump);
        RegValue Value(string name) => values.Single(v => v.Name == name);
        Assert.Equal("default", values.Single(v => v.Name.Length == 0 && v.Kind == "REG_SZ").Data);
        Assert.Equal(@"C:\Program Files\Contoso\", Value("Path").Data);
        Assert.Equal("<enabled/><data id=\"Contoso\" value=\"2\" />", Value("Xml").Data);
        Assert.Equal("<group>\n  <member name=\"contoso\" />\n\n</group>", Value("Lines").Data);
        Assert.Equal(7, Value("Lines").Line);
        Assert.Equal("", Value("Empty").Data);
        Assert.Equal("1 (0x00000001)", Value("Enabled").Data);
        Assert.Equal("26 (0x000000000000001A)", Value("Ticks").Data);
        Assert.Equal("REG_MULTI_SZ", Value("List").Kind);
        Assert.Equal("https://contoso.example/a", Value("List").Data);
        Assert.Equal("ab", Value("Text").Data);
        Assert.Equal("%T%", Value("Expand").Data);
        Assert.Equal("01 AB", Value("Hash").Data);
        Assert.Contains(values, v => v.Key.EndsWith(@"\contoso") && v.Kind.Length == 0);
    }

    [Fact]
    public void A_string_of_a_dump_without_its_closing_quote_ends_at_the_next_key()
    {
        var values = RegFile.Read(Dump);
        Assert.Equal("<closed\n  text", values.Single(v => v.Name == "Never").Data);
        Assert.Equal("Never", values.Single(v => v.Unclosed).Name);
        Assert.Equal(@"HKEY_LOCAL_MACHINE\software\microsoft\contoso\last", values.Single(v => v.Name == "After").Key);
        Assert.Equal("<closed\n  text", RegFile.Read(Dump.Take(Dump.Length - 2)).Last().Data);
    }

    [Fact]
    public void A_header_below_empty_lines_still_marks_an_export_and_the_lines_keep_their_numbers()
    {
        var values = RegFile.Read(new[] { "", "\u200E" }.Concat(Export).ToArray());
        Assert.Equal(@"C:\Program Files\Contoso\agent.exe", values.Single(v => v.Name == "Path").Data);
        Assert.Equal(13, values.Single(v => v.Name == "Blob").Line);
        // Indented values and all: the header below the mark decides, not the layout of the values.
        var indented = RegFile.Read(new[] { "\u200E" }.Concat(Export.Select(l => l.StartsWith("\"", System.StringComparison.Ordinal) ? "  " + l : l)).ToArray());
        Assert.Equal(@"C:\Program Files\Contoso\agent.exe", indented.Single(v => v.Name == "Path").Data);
    }

    [Fact]
    public void A_quoted_list_of_a_dump_runs_on_over_lines_as_a_string_does()
    {
        var values = RegFile.Read(new[]
        {
            @"[HKEY_LOCAL_MACHINE\software\contoso]",
            "    \"List\"=MULTI_SZ:\"first",
            "second\"",
            "    \"After\"=DWORD:00000002",
        });
        Assert.Equal("first\nsecond", values.Single(v => v.Name == "List").Data);
        Assert.DoesNotContain(values, v => v.Unclosed);
        Assert.Equal("2 (0x00000002)", values.Single(v => v.Name == "After").Data);
    }

    [Fact]
    public void A_dump_value_after_an_unclosed_string_is_read_and_a_quote_at_a_line_end_does_not_cut_a_string()
    {
        var values = RegFile.Read(new[]
        {
            @"[HKEY_LOCAL_MACHINE\software\contoso]",
            "    \"Description\"=\"unfinished",
            "    \"InstallationState\"=DWORD:00000004",
            "    \"Xml\"=\"<group name=\"Contoso\"",
            "",
            "  kind=\"a\"",
            "  size=\"1\" />\"",
            "",
            @"[HKEY_LOCAL_MACHINE\software\contoso\next]",
        });
        Assert.True(values.Single(v => v.Name == "Description").Unclosed);
        Assert.Equal("4 (0x00000004)", values.Single(v => v.Name == "InstallationState").Data);
        var xml = values.Single(v => v.Name == "Xml");
        Assert.Equal("<group name=\"Contoso\"\n\n  kind=\"a\"\n  size=\"1\" />", xml.Data);
        Assert.False(xml.Unclosed);
        Assert.EndsWith(@"\next", values[values.Count - 1].Key);
    }

    [Fact]
    public void An_export_with_a_header_keeps_its_own_types()
    {
        var values = RegFile.Read(new[] { "Windows Registry Editor Version 5.00", "", @"[HKEY_LOCAL_MACHINE\SOFTWARE\Contoso]", "\"A\"=hex(1):33,00,00,00", "  \"B\"=\"x" + Pair + "y\"" });
        Assert.Equal("REG_TYPE(1)", values[0].Kind);
        Assert.Equal("33 00 00 00", values[0].Data);
        Assert.Equal(@"x\y", values[1].Data);
    }

    [Fact]
    public void Only_a_key_with_indented_values_or_more_keys_is_a_dump()
    {
        Assert.False(RegFile.IsDump(null));
        Assert.False(RegFile.IsDump(new[] { @"[HKEY_LOCAL_MACHINE\software\contoso]" }));
        Assert.False(RegFile.IsDump(new[] { @"[HKEY_LOCAL_MACHINE\software\contoso]", "Started the service." }));
        Assert.False(RegFile.IsDump(new[] { "[Section]", "    \"Name\"=\"value\"" }));
        Assert.True(RegFile.IsDump(new[] { "", @"[HKEY_LOCAL_MACHINE\software\contoso]", "    \"Name\"=DWORD:00000001" }));
    }

    [Fact]
    public void Both_header_versions_are_known()
    {
        Assert.True(RegFile.IsHeader("REGEDIT4"));
        Assert.True(RegFile.IsHeader("\uFEFFWindows Registry Editor Version 5.00"));
        Assert.False(RegFile.IsHeader("=== Verbose logging started"));
    }

    [Fact]
    public void Long_binary_data_is_cut_with_its_size()
    {
        var bytes = string.Join(",", Enumerable.Repeat("ff", 300));
        var value = RegFile.Read(new[] { @"[HKEY_CURRENT_USER\Software\Contoso]", "\"Big\"=hex:" + bytes }).Single();
        Assert.EndsWith("... (300 bytes)", value.Data);
    }
}

public class EventXmlTests
{
    private const string Event =
        "<Event xmlns='http://schemas.microsoft.com/win/2004/08/events/event'><System>" +
        "<Provider Name='Microsoft-Windows-DeviceManagement-Enterprise-Diagnostics-Provider' Guid='{00000000-0000-0000-0000-000000000000}'/>" +
        "<EventID>404</EventID><Level>2</Level><TimeCreated SystemTime='2026-12-18T09:15:04.1234567Z'/>" +
        "<EventRecordID>77</EventRecordID><Execution ProcessID='1234' ThreadID='1'/>" +
        "<Channel>Microsoft-Windows-DeviceManagement-Enterprise-Diagnostics-Provider/Admin</Channel></System>" +
        "<EventData><Data Name='Message'>(null)</Data><Data Name='HRESULT'>0x82b00006</Data><Data>loose</Data></EventData></Event>";

    [Fact]
    public void The_system_part_and_named_fields_are_read()
    {
        var ev = EventXml.Read(Event);
        Assert.Equal(404, ev.Id);
        Assert.Equal(2, ev.Level);
        Assert.Equal("Error", ev.LevelName);
        Assert.Equal(77, ev.RecordId);
        Assert.Equal("1234", ev.ProcessId);
        Assert.EndsWith("/Admin", ev.Channel);
        Assert.Equal(new System.DateTime(2026, 12, 18, 9, 15, 4, System.DateTimeKind.Utc), ev.TimeCreatedUtc.Value.AddTicks(-(ev.TimeCreatedUtc.Value.Ticks % System.TimeSpan.TicksPerSecond)));
        Assert.Equal("0x82b00006", ev.Field("hresult"));
        Assert.Equal("loose", ev.Field("Data1"));
    }

    [Fact]
    public void Deep_nesting_a_dtd_and_long_fields_are_bounded()
    {
        var deep = "<Event xmlns='http://schemas.microsoft.com/win/2004/08/events/event'><System><EventID>1</EventID></System><UserData>"
            + string.Concat(System.Linq.Enumerable.Repeat("<a>", 5000)) + string.Concat(System.Linq.Enumerable.Repeat("</a>", 5000)) + "</UserData></Event>";
        Assert.Null(EventXml.Read(deep));
        Assert.Null(EventXml.Read("<!DOCTYPE Event [<!ENTITY x 'y'>]>" + Event));
        var longField = Event.Replace("loose", new string('x', EventXml.MaxFieldLength * 2));
        Assert.Equal(EventXml.MaxFieldLength + 4, EventXml.Read(longField).Field("Data1").Length);
        Assert.Null(EventXml.Read("<Other/>"));
    }

    [Fact]
    public void User_data_fields_are_read_by_element_name()
    {
        var xml = "<Event xmlns='http://schemas.microsoft.com/win/2004/08/events/event'><System><EventID>1</EventID><Channel>Contoso/Operational</Channel></System>" +
            "<UserData><Thing xmlns='urn:contoso'><Code>5</Code><Name>agent</Name></Thing></UserData></Event>";
        var ev = EventXml.Read(xml);
        Assert.Equal("5", ev.Field("Code"));
        Assert.Equal("agent", ev.Field("Name"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("<Event>")]
    [InlineData("<other/>")]
    [InlineData("<!DOCTYPE x [<!ENTITY e 'boom'>]><Event xmlns='http://schemas.microsoft.com/win/2004/08/events/event'><System/></Event>")]
    public void Anything_but_one_safe_event_gives_nothing(string xml)
    {
        Assert.Null(EventXml.Read(xml));
    }

    [Fact]
    public void Dsregcmd_fields_are_read_with_their_yes_and_no()
    {
        var fields = DsregStatus.Read(new[]
        {
            "+----------------------------------------------------------------------+",
            "| Device State                                                         |",
            "             AzureAdJoined : YES",
            "          EnterpriseJoined : NO",
            "                  TenantName : Contoso",
            "                AzureAdPrt : NO",
        });
        Assert.True(DsregStatus.YesNo(fields, "AzureAdJoined"));
        Assert.False(DsregStatus.YesNo(fields, "AzureAdPrt"));
        Assert.Null(DsregStatus.YesNo(fields, "DomainJoined"));
        Assert.Null(DsregStatus.CollectedUtc(new[] { "             AzureAdJoined : YES" }));
        Assert.Null(DsregStatus.CollectedUtc(null));
        Assert.Equal(new System.DateTime(2026, 12, 18, 9, 20, 0, System.DateTimeKind.Utc),
            DsregStatus.CollectedUtc(new[] { "\uFEFFCollected by Endpoint Toolbelt as SYSTEM on PC at Contoso at 2026-12-18 10:20:00 +01:00." }));
        Assert.Equal("Contoso", fields["TenantName"]);
    }
}

using System;
using System.Collections.Generic;
using EndpointToolbelt.Engine;
using EndpointToolbelt.Engine.Diagnosis;
using EndpointToolbelt.Platform;
using Xunit;

namespace EndpointToolbelt.Tests;

public class DiagnosisMdmTests
{
    [Theory]
    [InlineData(0, "high")]
    [InlineData(null, "low")]
    public void SettingIdentityUsesTheWholePathAndOnlyExposesAllowedParts(int? writerSession, string confidence)
    {
        var enrollment = Guid.Parse("aaaaaaaa-1111-2222-3333-444444444444");
        var record = new MdmEvent { Id = 404, Level = 2, RecordId = 3, TimeCreatedUtc = DateTime.UtcNow };
        record.Fields.Add(new KeyValuePair<string, string>("EnrollmentID", enrollment.ToString("D")));
        record.Fields.Add(new KeyValuePair<string, string>("CommandType", "Replace"));
        record.Fields.Add(new KeyValuePair<string, string>("CSPURI", "./Device/Vendor/MSFT/Policy/Config/Example/Setting"));
        var item = MdmSettingEvents.Recognise(record, enrollment, writerSession, "generation");
        Assert.Equal(confidence, item.Confidence);
        Assert.Equal("replace", Assert.Single(item.Parts).Value);
        Assert.DoesNotContain("Example", item.SubjectKey);
        Assert.Null(MdmSettingEvents.Recognise(record, enrollment, 2, "generation"));
        Assert.Null(MdmSettingEvents.Recognise(record, Guid.Empty, 0, "generation"));
        record.Fields[2] = new KeyValuePair<string, string>("CSPURI", "./User/Vendor/MSFT/Policy/Config/Example/Setting");
        Assert.Null(MdmSettingEvents.Recognise(record, enrollment, 0, "generation"));
    }

    [Theory]
    [InlineData("Replace", "replace")]
    [InlineData("Add: from Replace or Add", "add")]
    [InlineData("(Add: from Replace or Add)", "add")]
    [InlineData("Clear: first phase of Delete", "delete")]
    [InlineData("Delete", "delete")]
    [InlineData("Exec", "exec")]
    [InlineData("Get", "get")]
    [InlineData("Atomic", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void TheCommandTypeIsReadAsWindowsWritesIt(string commandType, string expected)
        => Assert.Equal(expected, MdmSettingEvidence.Operation(commandType));

    [Fact]
    public void AnAssignmentOrRemovalAsWindowsWritesItIsAFailedSetting()
    {
        var enrollment = Guid.Parse("aaaaaaaa-1111-2222-3333-444444444444");
        var add = Event(enrollment, "Add: from Replace or Add", "./Device/Vendor/MSFT/Policy/Config/Example/Setting");
        var clear = Event(enrollment, "Clear: first phase of Delete", "./Device/Vendor/MSFT/Policy/Config/Example/Setting");
        Assert.Equal("add", Assert.Single(MdmSettingEvents.Recognise(add, enrollment, 0, "generation").Parts).Value);
        Assert.Equal("delete", Assert.Single(MdmSettingEvents.Recognise(clear, enrollment, 0, "generation").Parts).Value);
    }

    [Fact]
    public void MicrosoftAppsAndWindowsHelloOnAMachineWithoutItAreNoFailedSettings()
    {
        var enrollment = Guid.Parse("aaaaaaaa-1111-2222-3333-444444444444");
        var office = Event(enrollment, "Add: from Replace or Add", "./Device/Vendor/MSFT/Office/Installation/Example/install");
        var hello = Event(enrollment, "Replace", "./Device/Vendor/MSFT/PassportForWork/Example/Policies/UsePassportForWork");
        Assert.Null(MdmSettingEvents.Recognise(office, enrollment, 0, "generation"));
        Assert.Null(MdmSettingEvents.Recognise(hello, enrollment, 0, "generation", noWindowsHello: true));
        Assert.NotNull(MdmSettingEvents.Recognise(hello, enrollment, 0, "generation", noWindowsHello: false));
    }

    private static MdmEvent Event(Guid enrollment, string commandType, string path)
    {
        var record = new MdmEvent { Id = 404, Level = 2, RecordId = 3, TimeCreatedUtc = DateTime.UtcNow };
        record.Fields.Add(new KeyValuePair<string, string>("EnrollmentID", enrollment.ToString("D")));
        record.Fields.Add(new KeyValuePair<string, string>("CommandType", commandType));
        record.Fields.Add(new KeyValuePair<string, string>("CSPURI", path));
        return record;
    }

    [Fact]
    public void TheCheckInReaderFindsEachRecordStartAndNeverALineEnd()
    {
        var text = "tail of a cut record\r\n<![LOG[first\r\nsecond line]LOG]!>\r\n<![LOG[next]LOG]!>";
        var bytes = System.Text.Encoding.UTF8.GetBytes(text);
        var first = ImeCheckInEvents.IndexOf(bytes, bytes.Length, 0);
        var second = ImeCheckInEvents.IndexOf(bytes, bytes.Length, first + 1);
        Assert.Equal(text.IndexOf("<![LOG[first", StringComparison.Ordinal), first);
        Assert.Equal(text.IndexOf("<![LOG[next", StringComparison.Ordinal), second);
        Assert.Equal(-1, ImeCheckInEvents.IndexOf(bytes, bytes.Length, second + 1));
        Assert.Equal(-1, ImeCheckInEvents.IndexOf(bytes, second + 3, second));
    }

    [Fact]
    public void TheDevicePreparationPageStatusIsNeverAFailedSetting()
    {
        var enrollment = Guid.Parse("aaaaaaaa-1111-2222-3333-444444444444");
        var page = Event(enrollment, "Get", "./Device/Vendor/MSFT/DevicePreparation/PageStatus");
        Assert.Null(MdmSettingEvents.Recognise(page, enrollment, 0, "generation"));
        Assert.True(MdmSettingEvidence.KnownHarmless("./Device/Vendor/MSFT/DevicePreparation/PageStatus"));
        Assert.Equal("pending", MdmSettingEvidence.CueState(" Pending "));
        Assert.Null(MdmSettingEvidence.CueState("done"));
        Assert.Null(MdmSettingEvidence.CueState(null));
    }
}

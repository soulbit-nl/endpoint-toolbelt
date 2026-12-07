using System;
using System.Collections.Generic;
using EndpointToolbelt.Engine;
using EndpointToolbelt.Engine.Diagnosis;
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
}

using System.Collections.Generic;
using EndpointToolbelt.Protocol;
using Xunit;

namespace EndpointToolbelt.Tests;

public class DiagnosisContractTests
{
    [Theory]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("1.0", true)]
    [InlineData("1.12", true)]
    [InlineData("2.0", false)]
    [InlineData("1.0.1", false)]
    [InlineData("1.0\n", false)]
    public void RecognisesCompatibleSchema(string version, bool supported)
    {
        Assert.Equal(supported, DiagnosisContract.SupportsSchema(version));
        Assert.Equal(1, ProtocolInfo.Version);
    }

    [Fact]
    public void EvidenceSelectionIsExclusiveAndBounded()
    {
        var request = new Request { AnalysisId = new string('a', 32), SubjectKey = "imeCheckIn:device" };
        Assert.True(DiagnosisParameters.IsValidEvidenceRequest(request));
        request.EventIds = new List<string> { "e_1" };
        Assert.False(DiagnosisParameters.IsValidEvidenceRequest(request));
        request.SubjectKey = null;
        while (request.EventIds.Count < 100) request.EventIds.Add("e-" + request.EventIds.Count);
        request.Cursor = new string('a', 512);
        Assert.True(DiagnosisParameters.IsValidEvidenceRequest(request));
        request.EventIds.Add("overflow");
        Assert.False(DiagnosisParameters.IsValidEvidenceRequest(request));
        request.EventIds.Clear();
        request.SubjectKey = "imeCheckIn:device";
        request.Cursor += "a";
        Assert.False(DiagnosisParameters.IsValidEvidenceRequest(request));
    }
}

using System;
using EndpointToolbelt.Engine.Diagnosis;
using EndpointToolbelt.Engine.Ime;
using Xunit;

namespace EndpointToolbelt.Tests;

public class DiagnosisAppStateTests
{
    private static AppStateRow Row() => new()
    {
        AppId = "aaaaaaaa-1111-2222-3333-444444444444",
        ScopeId = AppState.DeviceScopeId,
        Verdict = "RETRY-HELPS",
        KeyWrittenUtc = new DateTime(2026, 1, 1, 1, 0, 0, DateTimeKind.Utc),
    };

    [Fact]
    public void RemovalFailureOnlyCarriesTheTypedCode()
    {
        var row = Row();
        row.Intent = "Uninstall";
        row.ErrorCode = "0x80070005";
        var item = AppStateEvidence.Recognise(row, null, 2);
        Assert.Equal("remove", item.Phase);
        Assert.Equal("failed", item.Outcome);
        Assert.Equal("0x80070005", Assert.Single(item.Parts).Value);
        row.ErrorCode = "unstructured";
        Assert.Empty(AppStateEvidence.Recognise(row, null, 2).Parts);
    }

    [Fact]
    public void DetectionMustMatchTheWantedStateInTheVisibleScope()
    {
        var row = Row();
        row.ScopeId = "bbbbbbbb-1111-2222-3333-444444444444";
        row.Verdict = "OK";
        row.DesiredState = "Absent";
        row.ComplianceState = "Not detected";
        Assert.Null(AppStateEvidence.Recognise(row, null, 0));
        Assert.Equal("succeeded", AppStateEvidence.Recognise(row, row.ScopeId, 0).Outcome);
        row.DesiredState = "Present";
        Assert.Null(AppStateEvidence.Recognise(row, row.ScopeId, 0));
    }
}

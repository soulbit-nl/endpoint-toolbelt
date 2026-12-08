using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using EndpointToolbelt.Engine.Support;
using EndpointToolbelt.Protocol;
using EndpointToolbelt.Service.Pipe;
using EndpointToolbelt.Service.State;
using Xunit;

namespace EndpointToolbelt.Tests;

public class DiagnosisResponseTests
{
    private static DiagnosisStore.Entry Entry()
    {
        var store = new DiagnosisStore("1.0.0", () => DateTime.UtcNow);
        var entry = store.Start("caller", "device", "device", false, out _);
        entry.Snapshot = new DiagnosisAnalysis
        {
            Header = entry.Header, Issues = new List<DiagnosisIssue>(), Coverage = new List<DiagnosisCoverage>(),
            Events = new List<DiagnosisEvent>(),
        };
        return entry;
    }

    [Fact]
    public void SummaryUsesTheSerializedByteCountAndLeavesTheStoreIntact()
    {
        var entry = Entry();
        for (var i = 0; i < 150; i++)
            entry.Snapshot.Issues.Add(new DiagnosisIssue { Title = new string('\u754c', 2000) });
        var result = RequestHandler.Summary(entry);
        Assert.True(MessageFraming.Serialize(result).Length <= DiagnosisContract.MaxDiagnosisBytes);
        Assert.Null(result.Diagnosis.Events);
        Assert.True(result.Diagnosis.Header.IssuesTruncated > 0);
        Assert.Equal(150, result.Diagnosis.Issues.Count + result.Diagnosis.Header.IssuesTruncated);
        Assert.Equal(150, entry.Snapshot.Issues.Count);
    }

    [Fact]
    public void EvidenceCursorIsBoundToOneAnalysisAndPagesInSourceOrder()
    {
        var entry = Entry();
        for (var i = 100; i >= 0; i--)
            entry.Snapshot.Events.Add(new DiagnosisEvent
            {
                Source = "appState", EventId = "e_" + i, SubjectKey = "imeCheckIn:device", SourceOrder = i,
            });
        var request = new Request { AnalysisId = entry.Header.AnalysisId, SubjectKey = "imeCheckIn:device" };
        var first = RequestHandler.Evidence(entry, request);
        Assert.Equal(100, first.EvidencePage.Events.Count);
        Assert.Equal("e_0", first.EvidencePage.Events[0].EventId);
        request.Cursor = first.EvidencePage.NextCursor;
        var last = RequestHandler.Evidence(entry, request);
        Assert.Equal("e_100", Assert.Single(last.EvidencePage.Events).EventId);
        Assert.Equal("", last.EvidencePage.NextCursor);
        Assert.Equal(ResultCode.InvalidRequest, RequestHandler.Evidence(Entry(), request).Result);
    }

    [Fact]
    public void PackageDropsOldestEventsWhenTheirUtf8PayloadExceedsTheBudget()
    {
        var entry = Entry();
        for (var i = 0; i < 850; i++)
        {
            entry.Snapshot.Events.Add(new DiagnosisEvent
            {
                SourceOrder = i, EventId = "e_" + i, Utc = "2026-01-01T00:00:00.0000000Z",
                Parts = new List<DiagnosisPart> { new() { Kind = "appName", Value = new string('\u754c', 2000) } },
            });
        }
        using var buffer = new MemoryStream();
        DiagnosisSnapshot.Write(buffer, entry.Snapshot);
        Assert.True(buffer.Length <= DiagnosisContract.MaxPackageBytes);
        Assert.True(entry.Header.EventsTruncated > 0);
        Assert.Equal("e_849", entry.Snapshot.Events.Last().EventId);
        Assert.Contains("\"rulesVersion\":\"" + DiagnosisContract.RulesVersion + "\"", Encoding.UTF8.GetString(buffer.ToArray()));
    }
}

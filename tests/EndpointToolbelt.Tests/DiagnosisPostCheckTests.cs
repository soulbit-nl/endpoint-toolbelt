using System;
using System.Collections.Generic;
using EndpointToolbelt.Protocol;
using EndpointToolbelt.Service.State;
using Xunit;

namespace EndpointToolbelt.Tests;

public class DiagnosisPostCheckTests
{
    [Theory]
    [InlineData("3", "confirmed", "resolvedAfterStep")]
    [InlineData("4", "unknown", "lastFailedStateUnknown")]
    public void VerdictUsesTheRunAndRevisionOfTheChosenSubject(string revision, string verdict, string state)
    {
        var started = new DateTime(2026, 1, 1, 9, 0, 0, DateTimeKind.Utc);
        var store = new DiagnosisStore("1.0.0", () => started);
        var entry = store.Start("caller", "device", "device", false, out _);
        var key = "app:aaaaaaaa-1111-2222-3333-444444444444:device";
        var before = new DiagnosisIssue
        {
            SubjectKey = key, Intent = "install", Revision = 3, State = "lastFailedStateUnknown",
            LastFailure = new DiagnosisFailure { EventId = "failure" },
            Next = new DiagnosisNext { Kind = "action", Action = nameof(ToolbeltAction.RetryAppsAndPolicies) },
        };
        entry.Snapshot = new DiagnosisAnalysis
        {
            Header = entry.Header, Issues = new List<DiagnosisIssue> { before },
            Events = new List<DiagnosisEvent> { new() { SubjectKey = key, EventId = "failure" } },
        };
        store.TrackRetry("caller", "device", new Request { AnalysisId = entry.Header.AnalysisId, SubjectKey = key },
            "retryrun", started);
        var later = new DiagnosisAnalysis
        {
            Header = entry.Header, Issues = new List<DiagnosisIssue>(),
            Events = new List<DiagnosisEvent> { new()
            {
                SubjectKey = key, EventId = "observed", Phase = "detect", Outcome = "succeeded", Confidence = "high",
                Utc = started.AddMinutes(2).ToString("o", System.Globalization.CultureInfo.InvariantCulture),
                Parts = new List<DiagnosisPart> { new() { Kind = "state", Value = "present" }, new() { Kind = "revision", Value = revision } },
            } },
        };
        store.ApplyPostChecks("caller", "device", later);
        var issue = Assert.Single(later.Issues);
        Assert.Equal("retryrun", issue.PostCheck.ActionRunId);
        Assert.Equal(verdict, issue.PostCheck.State);
        Assert.Equal(state, issue.State);
        Assert.Contains(later.Events, e => e.EventId == issue.LastFailure.EventId);
    }
}

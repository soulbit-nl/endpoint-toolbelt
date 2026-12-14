using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using EndpointToolbelt.App.Core;
using EndpointToolbelt.Engine.Diagnosis;
using EndpointToolbelt.Engine.Ime;
using EndpointToolbelt.Protocol;
using Xunit;

namespace EndpointToolbelt.Tests;

/// <summary>
/// An app that fails, recovers and fails again: the newest event decides what the device's analysis,
/// its JSON, the HTML page and the text page say, and the history of the issue is kept. A failure
/// that recovers and stays recovered stays resolved.
/// </summary>
public sealed class RecurringFailureTests : IDisposable
{
    private static readonly DateTime Eight = new(2026, 12, 10, 8, 0, 0, DateTimeKind.Utc);
    private const string AppId = "11111111-2222-3333-4444-555555555555";
    private const string Subject = "app:" + AppId + ":device";
    private readonly EngineHarness _h = new();
    private readonly TestFolder _folder = new();

    public void Dispose() => _folder.Dispose();

    private static string ImeLine(string message, DateTime utc, int thread = 5)
    {
        var local = TimeZoneInfo.ConvertTimeFromUtc(utc, TimeZoneInfo.Local);
        return "<![LOG[" + message + "]LOG]!><time=\"" + local.ToString("HH:mm:ss.fffffff", System.Globalization.CultureInfo.InvariantCulture) + "\" date=\"" +
            local.ToString("M-d-yyyy", System.Globalization.CultureInfo.InvariantCulture) + "\" component=\"IntuneManagementExtension\" context=\"\" type=\"1\" thread=\"" +
            thread.ToString(System.Globalization.CultureInfo.InvariantCulture) + "\" file=\"\">\r\n";
    }

    private static string Detection(string state) => "[Win32App][DetectionActionHandler] Detection for policy with id: " + AppId + " resulted in action status: Success and detection state: " + state + ".";

    /// <summary>08:00 not detected, 08:01 detected in the IME log; the app's record as given.</summary>
    private DiagnosisAnalysis Read(AppStateRow record, DetectionCheck rules = null)
    {
        var logs = _folder.Combine("imelogs");
        Directory.CreateDirectory(logs);
        File.WriteAllText(Path.Combine(logs, "AppWorkload.log"),
            ImeLine(Detection("NotDetected"), Eight) + ImeLine(Detection("Detected"), Eight.AddMinutes(1), 6));
        _h.Services.ImePaths.LogsFolder = logs;
        _h.Clock.UtcNow = Eight.AddMinutes(10);
        var apps = new AppStateReadout { Present = true, Scopes = 1 };
        apps.Rows.Add(record);
        var checks = rules == null ? null : new Dictionary<string, DetectionCheck> { [AppId] = rules };
        return DeviceDiagnosis.Read(_h.NewRun(), apps, new string('a', 32), forPackage: true, ruleChecks: checks);
    }

    private static AppStateRow Record(string verdict, DateTime written, string code = "") => new()
    {
        AppId = AppId, ScopeId = AppState.DeviceScopeId, ScopeRef = "Device", Verdict = verdict, Intent = "Required", Name = "Contoso Notes",
        Revision = 3, ErrorCode = code, KeyWrittenUtc = written,
    };

    private static DetectionCheck FailingFileRule()
    {
        var check = new DetectionCheck { AppId = AppId, Total = 1, ListUtc = new DateTime(2026, 12, 10, 7, 0, 0, DateTimeKind.Utc) };
        check.Rules.Add(new DetectionRuleResult { Index = 1, Kind = "file", What = @"C:\Program Files\Contoso\Notes\notes.exe exists", Result = "fail", Found = "the file does not exist" });
        return check;
    }

    [Fact]
    public void A_failure_after_a_recovery_reopens_the_issue_with_its_time_and_advice()
    {
        var analysis = Read(Record("PACKAGING", Eight.AddMinutes(2), "0x87D1041C"), FailingFileRule());
        var issue = Assert.Single(analysis.Issues, i => i.SubjectKey == Subject);

        Assert.NotEqual(DiagnosisIssueStates.Resolved, issue.State);
        Assert.Equal(DiagnosisIssueTypes.Win32Detection, issue.Type);
        Assert.StartsWith("2026-12-10T08:02", issue.LastFailureUtc);
        Assert.StartsWith("2026-12-10T08:02", issue.LastFailure.Utc);
        Assert.Contains(issue.LastFailure.Codes, c => c.Value == "0x87D1041C");
        Assert.Equal(DiagnosisNextKinds.Support, issue.Next.Kind);
        // The history stays: the first failure and the recovery in between.
        Assert.StartsWith("2026-12-10T08:00", issue.FirstFailureUtc);
        Assert.StartsWith("2026-12-10T08:01", issue.LastConfirmed?.Utc);
        Assert.Equal("fail", Assert.Single(issue.DetectionRules).Result);

        var json = Encoding.UTF8.GetString(DiagnosisJson.Serialize(analysis));
        Assert.DoesNotContain("\"state\":\"resolved\"", json);
        Assert.Contains("0x87D1041C", json);

        var html = DiagnosisPage.Html(analysis, null, "1.2.2", TimeZoneInfo.Utc);
        var issues = html.Substring(html.IndexOf("id=\"issues\"", StringComparison.Ordinal));
        var row = issues.Substring(issues.IndexOf("Contoso Notes", StringComparison.Ordinal));
        row = row.Substring(0, row.IndexOf("</tr>", StringComparison.Ordinal));
        Assert.DoesNotContain("Resolved", row);
        Assert.Contains("Rule 1 fails (file)", row);
        Assert.Contains("Next step:", row);
        Assert.Contains("08:02", row);

        var text = DiagnosisPage.Text(analysis, null, TimeZoneInfo.Utc);
        var block = text.Substring(text.IndexOf("Contoso Notes", StringComparison.Ordinal));
        Assert.DoesNotContain("Resolved", block.Substring(0, Math.Min(block.Length, 600)));
    }

    [Fact]
    public void A_recovery_without_a_new_failure_stays_resolved()
    {
        var analysis = Read(Record("OK", Eight.AddMinutes(1)));
        var issue = Assert.Single(analysis.Issues, i => i.SubjectKey == Subject);
        Assert.Equal(DiagnosisIssueStates.Resolved, issue.State);
        Assert.StartsWith("2026-12-10T08:00", issue.LastFailureUtc);
        Assert.StartsWith("2026-12-10T08:01", issue.LastConfirmed.Utc);
        Assert.Contains("Resolved", DiagnosisPage.Html(analysis, null, "1.2.2", TimeZoneInfo.Utc));
    }
}

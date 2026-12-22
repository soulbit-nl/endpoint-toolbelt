using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using EndpointToolbelt.Engine.Ime;
using EndpointToolbelt.Protocol;
using EndpointToolbelt.Platform;

namespace EndpointToolbelt.Engine.Diagnosis;

/// <summary>What a read saw besides its issues, for the areas of the support package's analysis.</summary>
internal sealed class DiagnosisReadNotes
{
    /// <summary>The MDM sync log could be read.</summary>
    public bool SyncLogRead { get; set; }

    /// <summary>The end of the newest sync session of the Intune enrollment that succeeded and whose events a SYSTEM process wrote.</summary>
    public DateTime? LastSuccessfulSyncUtc { get; set; }

    /// <summary>The Intune enrollment ID, when there is exactly one.</summary>
    public string EnrollmentId { get; set; }

    /// <summary>
    /// The end of the newest session that the service throttled (HTTP 429 inside it) while Windows queued its own retry,
    /// within 24 hours of a successful sync: information, no issue.
    /// </summary>
    public DateTime? ThrottledSyncUtc { get; set; }
}

internal static class DeviceDiagnosis
{
    /// <summary>The issue of an app that installed while its detection rule does not find it.</summary>
    private const string PackagingTitle = "The app installed, but its detection rule does not find it.";

    private static DiagnosisNext PackagingNext() => new() { Kind = DiagnosisNextKinds.Support, Text = "Fix the app's package or its detection rule in Intune; another attempt repeats the same result." };

    private static readonly int[] SettingFailureIds = { 404 };

    /// <summary>A setting's readable path is cut to this many characters, as in the package's workbook.</summary>
    internal const int SettingPathLength = 300;

    /// <param name="forPackage">The support package's analysis: only then do issues carry an app's name and a setting's CSP path.
    /// The live answer, which any caller of the pipe can ask for, keeps both out.</param>
    internal static DiagnosisAnalysis Read(RunContext run, AppStateReadout apps, string analysisId, int depthSteps = 1, bool retainConfirmed = false, DateTime? cutoffUtc = null,
        DiagnosisReadNotes notes = null, bool forPackage = false, IReadOnlyDictionary<string, DetectionCheck> ruleChecks = null)
    {
        var cutoff = cutoffUtc ?? run.Services.Clock.UtcNow;
        var user = AppState.EntraObjectId(run.CallerSid);
        var appCoverage = new DiagnosisCoverage { Source = "appState" };
        var snapshot = new DiagnosisAnalysis
        {
            Header = new DiagnosisHeader
            {
                AnalysisId = analysisId, Scope = user.Length == 0 ? "device" : "deviceAndUser",
                MeasuredUtc = run.Services.Clock.UtcNow.ToString("o", CultureInfo.InvariantCulture),
                ProductVersion = run.ProductVersion, Status = "partial", OtherUsers = apps?.OtherScopes ?? 0,
            },
            Issues = new List<DiagnosisIssue>(), Coverage = new List<DiagnosisCoverage> { appCoverage },
            Events = new List<DiagnosisEvent>(),
        };
        if (apps == null || !apps.Present)
        {
            appCoverage.LowerBound = true;
            appCoverage.Skipped["readError"] = 1;
        }
        else
        {
            foreach (var row in apps.Rows)
            {
                if (row.KeyWrittenUtc > cutoff) continue;
                if (row.KeyWrittenUtc.HasValue) appCoverage.Observe(row.KeyWrittenUtc.Value);
                var item = AppStateEvidence.Recognise(row, user, appCoverage.RecordsRead++);
                if (item?.Outcome != "failed") continue;
                var removing = item.Phase == "remove";
                AddFailure(snapshot, item, removing ? "win32Removal" : "win32Install",
                    removing ? "The app failed to uninstall." : "The app failed to install.", row.Revision,
                    removing ? "remove" : "install", forPackage ? row.Name : null);
                // A retry is offered only where the IME itself says one helps; a failure whose code does
                // not say so goes to IT support, so nobody retries a package that cannot be found.
                if (row.Verdict == "RETRY-HELPS" && (row.Intent == "Required" || removing))
                    snapshot.Issues.Find(i => i.SubjectKey == item.SubjectKey).Next =
                        new DiagnosisNext { Kind = "action", Action = nameof(ToolbeltAction.RetryAppsAndPolicies) };
                else if (row.Verdict != "RETRY-HELPS")
                    snapshot.Issues.Find(i => i.SubjectKey == item.SubjectKey).Next = new DiagnosisNext
                    {
                        Kind = DiagnosisNextKinds.Support,
                        Text = "For IT support: the app's code does not say that a retry helps; check the app's assignment and package in Intune.",
                    };
            }
        }
        ReadMdmSettings(run, snapshot, depthSteps, cutoff, notes ?? new DiagnosisReadNotes(), forPackage);
        try
        {
            var checkIn = ImeCheckInEvents.Read(run, snapshot.Coverage, depthSteps, cutoff, apps, (item, row) =>
            {
                var removing = row.Intent == "Uninstall";
                if (item.Outcome == "succeeded") { Confirm(snapshot, item, removing ? "absent" : "present", true); return; }
                // An app whose installer reported success and that its rule still does not find: the log's
                // detection is that same failure, so it says so and carries the app's own code.
                var packaging = item.Phase == "detect" && row.Verdict == "PACKAGING";
                if (packaging && !item.Parts.Exists(p => p.Kind == "code")) AppStateEvidence.AddCode(item, row);
                AddFailure(snapshot, item, item.Phase == "detect" ? "win32Detection" : removing ? "win32Removal" : "win32Install",
                    packaging ? PackagingTitle : item.Phase == "detect" ? "Detection did not find the wanted app state." :
                    removing ? "The app failed to uninstall." : "The app failed to install.", row.Revision, removing ? "remove" : "install", forPackage ? row.Name : null);
                var issue = snapshot.Issues.Find(i => i.SubjectKey == item.SubjectKey);
                if (packaging && issue?.Title == PackagingTitle) issue.Next = PackagingNext();
            });
            if (checkIn != null) AddFailure(snapshot, checkIn, "imeCheckIn", "The management extension failed to check in.", null, null);
        }
        catch (Exception)
        {
            foreach (var entry in snapshot.Coverage.Where(c => c.Source.StartsWith("imeLog/", StringComparison.Ordinal)))
            {
                entry.LowerBound = true;
                entry.Skipped["readError"] = 1;
            }
        }
        if (apps != null)
        {
            foreach (var row in apps.Rows.Select((value, index) => (value, index)))
            {
                if (row.value.KeyWrittenUtc > cutoff) continue;
                var item = AppStateEvidence.Recognise(row.value, user, row.index);
                if (item?.Outcome != "succeeded") continue;
                if (snapshot.Issues.Exists(i => i.SubjectKey == item.SubjectKey))
                    Confirm(snapshot, item, row.value.DesiredState == "Absent" ? "absent" : "present", true);
                else if (retainConfirmed) snapshot.Events.Add(item);
            }
        }
        if (forPackage && ruleChecks != null && apps != null) AttachRules(snapshot, apps, user, cutoff, ruleChecks);
        if (snapshot.Coverage.All(c => !c.LowerBound)) snapshot.Header.Status = "complete";
        return snapshot;
    }

    /// <summary>
    /// The support package only: each app that installed but is not detected gets its checked
    /// detection rules, on its own issue or on a failed detection issue made for it. The live answer
    /// never carries them: a rule names keys and paths of this device.
    /// </summary>
    private static void AttachRules(DiagnosisAnalysis snapshot, AppStateReadout apps, string user, DateTime cutoff, IReadOnlyDictionary<string, DetectionCheck> ruleChecks)
    {
        foreach (var (row, index) in apps.Rows.Select((value, index) => (value, index)))
        {
            if (row.KeyWrittenUtc > cutoff || !ruleChecks.TryGetValue((row.AppId ?? "").ToLowerInvariant(), out var check) || check == null) continue;
            var item = AppStateEvidence.NotDetected(row, user, index);
            if (item == null) continue;
            var issue = snapshot.Issues.Find(i => i.SubjectKey == item.SubjectKey);
            // The record is the newest event of an issue the log already holds (a failure, or a failure and a
            // recovery after it): it decides the issue's state, time and advice, and the history stays.
            var newest = issue != null && string.CompareOrdinal(item.Utc, issue.LastFailureUtc) > 0
                && (issue.LastConfirmed == null || string.CompareOrdinal(item.Utc, issue.LastConfirmed.Utc) > 0);
            if (issue == null || newest)
            {
                AddFailure(snapshot, item, DiagnosisIssueTypes.Win32Detection, PackagingTitle, row.Revision, "install", row.Name);
                issue = snapshot.Issues.Find(i => i.SubjectKey == item.SubjectKey);
                issue.Next = PackagingNext();
            }
            issue.DetectionRules = DiagnosisDetectionRuleBounds.Clean(check.Rules.Select(r => new DiagnosisDetectionRule
            {
                Index = r.Index, Kind = r.Kind, What = r.What, Result = r.Result, Found = r.Found, NearMisses = r.NearMisses.ToList(),
            }));
            if (issue.DetectionRules != null && check.ListUtc.HasValue)
                issue.DetectionRulesUtc = check.ListUtc.Value.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture);
        }
    }

    private static void ReadMdmSettings(RunContext run, DiagnosisAnalysis snapshot, int depthSteps, DateTime cutoff, DiagnosisReadNotes notes, bool forPackage)
    {
        int maxRecords = 256 * depthSteps;
        var coverage = new DiagnosisCoverage { Source = "mdmAdminLog" };
        snapshot.Coverage.Add(coverage);
        try
        {
            if (!Guid.TryParse(Mdm.IntuneEnrollmentId(run), out var enrollment))
            {
                coverage.LowerBound = true;
                coverage.Skipped["privacyScope"] = 1;
                return;
            }
            notes.EnrollmentId = enrollment.ToString("D");
            var noWindowsHello = Mdm.NoWindowsHello(run);
            ReadSyncSessions(run, snapshot, enrollment, maxRecords, cutoff, notes);
            var records = run.Services.MdmEvents.Read(Mdm.AdminLog, Mdm.Provider, SettingFailureIds, maxRecords + 1);
            if (records.Count > maxRecords)
            {
                coverage.LowerBound = true;
                coverage.Skipped["volumeLimit"] = 1;
            }
            foreach (var record in records.Take(maxRecords).Where(r => r.TimeCreatedUtc <= cutoff).OrderBy(r => r.RecordId))
            {
                coverage.RecordsRead++;
                coverage.Observe(record.TimeCreatedUtc);
                int? session = int.TryParse(record.ProcessId, out var pid) && pid > 0
                    ? run.Services.ProcessControl.SessionId(pid) : null;
                if (session.HasValue && session.Value != 0)
                {
                    coverage.RecordsSkipped++;
                    coverage.Skipped.TryGetValue("privacyScope", out var count);
                    coverage.Skipped["privacyScope"] = count + 1;
                    continue;
                }
                var item = MdmSettingEvents.Recognise(record, enrollment, session,
                    record.TimeCreatedUtc.ToString("o", CultureInfo.InvariantCulture), noWindowsHello, out var path);
                if (item == null)
                {
                    coverage.UnassignedErrorLines++;
                    continue;
                }
                AddFailure(snapshot, item, "configurationSetting", "The device reported a failed setting.", null, null);
                if (!forPackage) continue;
                var setting = snapshot.Issues.Find(i => i.SubjectKey == item.SubjectKey);
                if (setting != null && setting.SettingPath == null) setting.SettingPath = ReadablePath(path);
            }
        }
        catch (Exception)
        {
            coverage.LowerBound = true;
            coverage.Skipped["readError"] = 1;
        }
    }

    /// <summary>A CSP path as the package's workbook shows it: plain text, at most <see cref="SettingPathLength"/> characters.</summary>
    internal static string ReadablePath(string path)
    {
        var text = RunContext.PlainText(path ?? "");
        return text.Length > SettingPathLength ? text.Substring(0, SettingPathLength) : text;
    }

    private static void ReadSyncSessions(RunContext run, DiagnosisAnalysis snapshot, Guid enrollment, int limit, DateTime cutoff, DiagnosisReadNotes notes)
    {
        var coverage = new DiagnosisCoverage { Source = "mdmSyncLog" };
        snapshot.Coverage.Add(coverage);
        try
        {
            var raw = run.Services.MdmEvents.Read(Mdm.SyncLog, Mdm.Provider, Mdm.SyncEventIds, limit + 1);
            coverage.RecordsRead = Math.Min(limit, raw.Count);
            if (raw.Count > limit) { coverage.LowerBound = true; coverage.Skipped["volumeLimit"] = 1; }
            foreach (var record in raw.Take(limit)) coverage.Observe(record.TimeCreatedUtc);
            var records = raw.Take(limit).Where(r => r.TimeCreatedUtc <= cutoff && Mdm.IsTrustedWriter(run, r.ProcessId)).ToArray();
            notes.SyncLogRead = true;
            foreach (var start in records.Where(r => r.Id == 208).OrderBy(r => r.RecordId))
            {
                var outcome = Mdm.SessionOutcome(records, start);
                if (!Guid.TryParse(outcome.Enrollment, out var observed) || observed != enrollment || outcome.HResult == null) continue;
                var end = outcome.Evidence.Find(e => e.Id == 209);
                if (end == null) continue;
                var success = outcome.Status == "VerifiedSuccess";
                // The same writer rule as the device report: a writer that already exited cannot be
                // checked and counts, a writer in a user session never does.
                var verified = outcome.Evidence.All(e => Mdm.IsTrustedWriter(run, e.ProcessId));
                var item = new DiagnosisEvent
                {
                    EventId = "sync_" + end.RecordId.ToString(CultureInfo.InvariantCulture),
                    AttemptId = "session_" + start.RecordId.ToString(CultureInfo.InvariantCulture),
                    SubjectKey = "mdmSync:" + enrollment.ToString("D"), Utc = end.TimeCreatedUtc.ToString("o", CultureInfo.InvariantCulture),
                    Source = "mdmAdminLog", SourceOrder = end.RecordId, Phase = "syncSession", Outcome = success ? "succeeded" : "failed",
                    SourceRef = new DiagnosisSourceReference { Channel = Mdm.SyncLog, RecordId = end.RecordId,
                        Generation = end.TimeCreatedUtc.ToString("o", CultureInfo.InvariantCulture) },
                    RuleId = "mdmSync.end", Confidence = verified ? "high" : "low",
                };
                if (success && verified && (notes.LastSuccessfulSyncUtc == null || end.TimeCreatedUtc > notes.LastSuccessfulSyncUtc))
                    notes.LastSuccessfulSyncUtc = end.TimeCreatedUtc;
                if (success) { Confirm(snapshot, item, "synced", verified); continue; }
                // The service asked the device to wait in this session itself (HTTP 429) and Windows queued its own
                // retry before the next session: the device does what Intune asked. That is information while a
                // sync succeeded in the 24 hours before it, and a warning when none did or the log shows none.
                var next = records.Where(r => r.Id == 208 && r.RecordId > end.RecordId).Select(r => (long?)r.RecordId).Min();
                var retried = outcome.Evidence.Any(e => e.Id == 287 && e.RecordId > end.RecordId && (next == null || e.RecordId < next));
                var throttled = outcome.Status == "Throttled" && retried;
                var last = notes.LastSuccessfulSyncUtc;
                if (throttled && last.HasValue && last.Value <= end.TimeCreatedUtc && end.TimeCreatedUtc - last.Value < TimeSpan.FromHours(24))
                {
                    if (notes.ThrottledSyncUtc == null || end.TimeCreatedUtc > notes.ThrottledSyncUtc) notes.ThrottledSyncUtc = end.TimeCreatedUtc;
                    continue;
                }
                item.Parts.Add(new DiagnosisPart { Kind = "code", Value = outcome.HResult });
                AddFailure(snapshot, item, "mdmSync", !throttled ? "The device management sync failed."
                    : last.HasValue ? "Intune asked this device to wait (throttled), and no sync succeeded in the 24 hours before; Windows retries by itself."
                    : "Intune asked this device to wait (throttled), and the sync log shows no successful sync before it; Windows retries by itself.", null, null);
                // Windows retries by itself: the issue waits for that retry rather than failing.
                var issue = throttled ? snapshot.Issues.Find(i => i.SubjectKey == item.SubjectKey && i.LastFailureUtc == item.Utc) : null;
                if (issue != null) issue.State = DiagnosisIssueStates.Waiting;
            }
        }
        catch (Exception) { coverage.LowerBound = true; coverage.Skipped["readError"] = 1; }
    }

    private static void Confirm(DiagnosisAnalysis snapshot, DiagnosisEvent item, string state, bool verified)
    {
        var issue = snapshot.Issues.Find(i => i.SubjectKey == item.SubjectKey);
        if (issue == null) return;
        snapshot.Events.Add(item);
        if (issue.EventIds.Count == 20) issue.EventIds.RemoveAt(0);
        issue.EventIds.Add(item.EventId);
        if (!verified || string.CompareOrdinal(item.Utc, issue.LastFailureUtc) <= 0) return;
        issue.LastConfirmed = new DiagnosisConfirmation { Utc = item.Utc, EventId = item.EventId, State = state, EvidenceLevel = "confirmed" };
        issue.State = "resolved";
        issue.EvidenceLevel = "confirmed";
        issue.Next = new DiagnosisNext();
    }

    private static void AddFailure(DiagnosisAnalysis snapshot, DiagnosisEvent item, string type, string title,
        int? revision, string intent, string name = null)
    {
        snapshot.Events.Add(item);
        var prior = snapshot.Issues.Find(i => i.SubjectKey == item.SubjectKey);
        // An app's name, as the app name lookup found it (visible scopes only: other users' rows never get here).
        var shown = string.IsNullOrWhiteSpace(name) ? "" : RunContext.PlainText(name.Trim());
        if (shown.Length > 200) shown = shown.Substring(0, 200);
        if (prior != null)
        {
            if (prior.Name.Length == 0) prior.Name = shown;
            if (item.AttemptId.Length > 0 && !snapshot.Events.Take(snapshot.Events.Count - 1).Any(e =>
                e.SubjectKey == item.SubjectKey && e.AttemptId == item.AttemptId && e.Outcome == "failed")) prior.Attempts++;
            if (string.CompareOrdinal(item.Utc, prior.FirstFailureUtc) < 0) prior.FirstFailureUtc = item.Utc;
            if (prior.EventIds.Count == 20) prior.EventIds.RemoveAt(0);
            prior.EventIds.Add(item.EventId);
            if (string.CompareOrdinal(item.Utc, prior.LastFailureUtc) < 0 || string.CompareOrdinal(item.Utc, prior.LastConfirmed?.Utc) < 0) return;
            prior.Type = type;
            prior.Title = title;
            prior.State = "lastFailedStateUnknown";
            prior.EvidenceLevel = item.Confidence == "low" ? "advisory" : "observed";
            prior.LastFailureUtc = item.Utc;
            prior.LastFailure = Failure(item);
            return;
        }
        snapshot.Issues.Add(new DiagnosisIssue
        {
            SubjectKey = item.SubjectKey, Type = type, Title = title, Intent = intent, Revision = revision,
            State = "lastFailedStateUnknown", EvidenceLevel = item.Confidence == "low" ? "advisory" : "observed", Attempts = 1, AttemptsLowerBound = true,
            FirstFailureUtc = item.Utc, LastFailureUtc = item.Utc, EventIds = new List<string> { item.EventId },
            LastFailure = Failure(item), Name = shown,
        });
    }

    private static DiagnosisFailure Failure(DiagnosisEvent item) => new()
    {
        Utc = item.Utc, Phase = item.Phase, EventId = item.EventId,
        Codes = item.Parts.Where(p => p.Kind == "code").Select(p => new DiagnosisCode { Value = p.Value, Meaning = CodeKnowledge.Get(p.Value)?.Meaning ?? "" }).ToList(),
    };
}

using System;
using System.Collections.Generic;
using System.Linq;
using EndpointToolbelt.Protocol;

namespace EndpointToolbelt.Service.State;

/// <summary>Scopes are server-derived identities. Only the public scope label leaves the service.</summary>
internal sealed class DiagnosisStore
{
    private readonly object _gate = new();
    private readonly Dictionary<string, List<Entry>> _byCaller = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (string Caller, DateTime Until)> _ended = new(StringComparer.Ordinal);
    private readonly Func<DateTime> _utcNow;
    private readonly string _productVersion;

    internal sealed class Entry
    {
        internal DateTime CreatedUtc;
        internal string ScopeIdentity;
        internal DiagnosisHeader Header;
        internal volatile DiagnosisAnalysis Snapshot;
        internal int DepthSteps;
        internal readonly Dictionary<string, (string Run, DateTime Started, DiagnosisIssue Issue)> Retries = new(StringComparer.Ordinal);
    }

    internal DiagnosisStore(string productVersion, Func<DateTime> utcNow)
    {
        _productVersion = productVersion;
        _utcNow = utcNow;
    }

    internal Entry Reusable(string caller, string scopeIdentity)
    {
        lock (_gate)
        {
            var now = _utcNow();
            Prune(now);
            if (!_byCaller.TryGetValue(caller, out var entries)) return null;
            EndChangedScope(caller, entries, scopeIdentity, now);
            var newest = entries.LastOrDefault();
            return newest != null && now - newest.CreatedUtc < TimeSpan.FromMinutes(5) ? newest : null;
        }
    }

    internal Entry Start(string caller, string scopeIdentity, string scopeLabel, bool reuse, out bool created)
    {
        lock (_gate)
        {
            var now = _utcNow();
            Prune(now);
            if (!_byCaller.TryGetValue(caller, out var entries))
                _byCaller.Add(caller, entries = new List<Entry>(2));
            EndChangedScope(caller, entries, scopeIdentity, now);
            var newest = entries.LastOrDefault();
            if (reuse && newest != null && now - newest.CreatedUtc < TimeSpan.FromMinutes(5))
            {
                created = false;
                return newest;
            }
            if (entries.Count == 2) End(caller, entries, entries[0], now);
            var entry = new Entry
            {
                CreatedUtc = now,
                ScopeIdentity = scopeIdentity,
                Header = new DiagnosisHeader
                {
                    AnalysisId = Guid.NewGuid().ToString("N"),
                    ProductVersion = _productVersion,
                    MeasuredUtc = now.ToString("o", System.Globalization.CultureInfo.InvariantCulture),
                    Scope = scopeLabel,
                    Status = "running",
                },
            };
            entries.Add(entry);
            created = true;
            return entry;
        }
    }

    internal ResultCode Find(string caller, string scopeIdentity, string id, out Entry entry)
    {
        lock (_gate)
        {
            entry = null;
            if (!DiagnosisParameters.IsAnalysisId(id)) return ResultCode.InvalidRequest;
            var now = _utcNow();
            Prune(now);
            if (_byCaller.TryGetValue(caller, out var entries))
            {
                EndChangedScope(caller, entries, scopeIdentity, now);
                entry = entries.Find(e => e.Header.AnalysisId == id);
                if (entry != null) return ResultCode.Completed;
            }
            return _ended.TryGetValue(id, out var ended) && ended.Caller == caller
                ? ResultCode.NoLongerAvailable : ResultCode.NotFound;
        }
    }

    internal void TrackRetry(string caller, string scope, Request request, string runId, DateTime started)
    {
        if (string.IsNullOrEmpty(request.AnalysisId) || string.IsNullOrEmpty(request.SubjectKey)) return;
        lock (_gate)
        {
            if (Find(caller, scope, request.AnalysisId, out var entry) != ResultCode.Completed) return;
            var subject = entry.Snapshot?.Issues?.Find(i => i.SubjectKey == request.SubjectKey &&
                i.Next?.Action == nameof(ToolbeltAction.RetryAppsAndPolicies));
            if (subject != null) entry.Retries[subject.SubjectKey] = (runId, started, subject);
        }
    }

    internal void ApplyPostChecks(string caller, string scope, DiagnosisAnalysis snapshot)
    {
        lock (_gate)
        {
            if (!_byCaller.TryGetValue(caller, out var entries)) return;
            foreach (var previous in entries.Where(e => e.ScopeIdentity == scope))
            {
                foreach (var (run, started, before) in previous.Retries.Values)
                {
                    var subject = snapshot.Issues.Find(i => i.SubjectKey == before.SubjectKey);
                    var startedUtc = started.ToString("o", System.Globalization.CultureInfo.InvariantCulture);
                    var observation = snapshot.Events.Where(e => e.SubjectKey == before.SubjectKey &&
                        e.Confidence == "high" && string.CompareOrdinal(e.Utc, startedUtc) >= 0)
                        .OrderByDescending(e => e.Utc, StringComparer.Ordinal).FirstOrDefault();
                    if (subject == null)
                    {
                        subject = MessageFraming.Deserialize<DiagnosisIssue>(MessageFraming.Serialize(before));
                        subject.EventIds.Clear();
                        // Preserve the original failure and its recorded evidence across the post-check.
                        if (previous.Snapshot?.Events.Find(e => e.EventId == before.LastFailure.EventId) is DiagnosisEvent failure)
                        {
                            var copy = MessageFraming.Deserialize<DiagnosisEvent>(MessageFraming.Serialize(failure));
                            copy.EventId = "prior_" + Guid.NewGuid().ToString("N");
                            subject.LastFailure.EventId = copy.EventId;
                            subject.EventIds.Add(copy.EventId);
                            snapshot.Events.Add(copy);
                        }
                        snapshot.Issues.Add(subject);
                    }
                    bool confirmed = observation?.Outcome == "succeeded" && observation.Phase == "detect" &&
                        observation.Parts.Any(p => p.Kind == "state" && p.Value == (before.Intent == "remove" ? "absent" : "present")) &&
                        observation.Parts.Any(p => p.Kind == "revision" && p.Value == before.Revision?.ToString(System.Globalization.CultureInfo.InvariantCulture));
                    subject.PostCheck = new DiagnosisPostCheck
                    {
                        ActionRunId = run, StartedUtc = startedUtc, MeasuredUtc = snapshot.Header.MeasuredUtc,
                        State = confirmed ? "confirmed" : observation?.Outcome == "failed" ? "notConfirmed" : "unknown",
                        Reason = confirmed ? "Detection confirmed the wanted state." : observation?.Outcome == "failed"
                            ? "The app failed again after the step." : "No later state was confirmed.",
                    };
                    if (!confirmed) continue;
                    subject.State = "resolvedAfterStep";
                    subject.EvidenceLevel = "confirmed";
                    subject.Next = new DiagnosisNext();
                    subject.LastConfirmed = new DiagnosisConfirmation
                    {
                        Utc = observation.Utc, State = subject.Intent == "remove" ? "absent" : "present",
                        EvidenceLevel = "confirmed", EventId = observation.EventId,
                    };
                    if (!subject.EventIds.Contains(observation.EventId))
                    {
                        if (subject.EventIds.Count == 20) subject.EventIds.RemoveAt(0);
                        subject.EventIds.Add(observation.EventId);
                    }
                }
            }
            var subjects = new HashSet<string>(snapshot.Issues.Select(i => i.SubjectKey), StringComparer.Ordinal);
            snapshot.Events.RemoveAll(e => !subjects.Contains(e.SubjectKey));
        }
    }

    private void EndChangedScope(string caller, List<Entry> entries, string scopeIdentity, DateTime now)
    {
        foreach (var old in entries.Where(e => e.ScopeIdentity != scopeIdentity).ToArray())
            End(caller, entries, old, now);
    }

    private void End(string caller, List<Entry> entries, Entry entry, DateTime now)
    {
        entries.Remove(entry);
        _ended[entry.Header.AnalysisId] = (caller, now.AddMinutes(30));
    }

    private void Prune(DateTime now)
    {
        foreach (var id in _ended.Where(pair => pair.Value.Until <= now).Select(pair => pair.Key).ToArray())
            _ended.Remove(id);
        foreach (var caller in _byCaller.Keys.ToArray())
        {
            var entries = _byCaller[caller];
            foreach (var expired in entries.Where(e => now - e.CreatedUtc >= TimeSpan.FromMinutes(30)).ToArray())
                End(caller, entries, expired, now);
            if (entries.Count == 0) _byCaller.Remove(caller);
        }
    }
}

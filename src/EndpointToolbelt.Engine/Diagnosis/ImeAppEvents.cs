using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using EndpointToolbelt.Engine.Ime;
using EndpointToolbelt.Protocol;

namespace EndpointToolbelt.Engine.Diagnosis;

internal static class ImeAppEvents
{
    internal static void Read(IEnumerable<(CmTraceRecord Record, DiagnosisSourceReference Source)> records,
        IReadOnlyList<ImeAppRule> rules, AppStateReadout apps, Action<DiagnosisEvent, AppStateRow> observe)
    {
        if (apps == null) return;
        var visible = apps.Rows.Where(r => !apps.OtherAppIds.Contains(r.AppId))
            .GroupBy(r => r.AppId, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() == 1)
            .ToDictionary(g => g.Key, g => g.Single(), StringComparer.OrdinalIgnoreCase);
        var threads = new Dictionary<(string, long), (string Id, string Attempt)>();
        foreach (var (record, source) in records)
        {
            var key = (source.Name, record.Thread);
            var position = source.Offset.Value.ToString(CultureInfo.InvariantCulture);
            foreach (var rule in rules)
            {
                Match hit;
                try { hit = rule.Regex.Match(record.Message); }
                catch (RegexMatchTimeoutException) { threads.Remove(key); break; }
                if (!hit.Success) continue;
                var id = hit.Groups["app"].Value;
                var creationTicks = DateTime.ParseExact(source.CreationUtc, "o", CultureInfo.InvariantCulture,
                    DateTimeStyles.RoundtripKind).Ticks;
                var eventId = (source.Family == "AppWorkload" ? "work_" : "agent_") +
                    creationTicks.ToString("x", CultureInfo.InvariantCulture) + "_" + position;
                if (rule.Phase == "Start")
                {
                    threads.Remove(key);
                    if (record.Thread != 0 && Guid.TryParseExact(hit.Groups["apps"].Value.Trim(), "D", out var only))
                        threads[key] = (only.ToString("D"), eventId);
                    break;
                }
                threads.TryGetValue(key, out var current);
                if (id.Length > 0 && !string.Equals(id, current.Id, StringComparison.OrdinalIgnoreCase))
                {
                    current = (id, "");
                    if (record.Thread != 0) threads[key] = current;
                }
                if (current.Id == null || !visible.TryGetValue(current.Id, out var row)) break;
                var detects = rule.Phase == "Detection" && rule.Result == "Result";
                var wanted = row.Intent == "Uninstall" ? "NotDetected" : "Detected";
                if (rule.Result != "Failed" && !detects) break;
                var outcome = detects && hit.Groups["state"].Value.Equals(wanted, StringComparison.OrdinalIgnoreCase)
                    ? "succeeded" : "failed";
                // The IME runs an app's detection before anything else, also for an app offered in Company Portal
                // that nobody asked to install and for an app its requirements then rule out (an update for an app
                // that is not there): that it is not found is then the app's normal state, not a failed install.
                if (detects && outcome == "failed" && (row.Verdict == "AVAILABLE" || row.Verdict == "NO-ACTION")) break;
                var item = new DiagnosisEvent
                {
                    EventId = eventId, SubjectKey = "app:" + row.AppId.ToLowerInvariant() +
                        (row.ScopeId == AppState.DeviceScopeId ? ":device" : ":user"),
                    AttemptId = current.Attempt ?? "", Utc = record.Utc.ToString("o", CultureInfo.InvariantCulture),
                    Source = "imeLog", SourceRef = source, SourceOrder = source.Offset.Value,
                    Phase = detects ? "detect" : rule.Phase.ToLowerInvariant(), Outcome = outcome,
                    Confidence = "high", RuleId = rule.Id,
                };
                if (int.TryParse(hit.Groups["code"].Value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var code))
                    item.Parts.Add(new DiagnosisPart { Kind = "code", Value = code.ToString(CultureInfo.InvariantCulture) });
                if (outcome == "succeeded")
                    item.Parts.Add(new DiagnosisPart { Kind = "state", Value = wanted == "Detected" ? "present" : "absent" });
                observe(item, row);
                break;
            }
        }
    }
}

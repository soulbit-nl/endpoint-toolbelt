using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using EndpointToolbelt.Engine.Ime;
using EndpointToolbelt.Platform;
using EndpointToolbelt.Protocol;

namespace EndpointToolbelt.Engine.Diagnosis;

internal static class ImeCheckInEvents
{
    internal static DiagnosisEvent Read(RunContext run, List<DiagnosisCoverage> coverage, int depthSteps, DateTime cutoff,
        AppStateReadout apps, Action<DiagnosisEvent, AppStateRow> observe)
    {
        var clock = Stopwatch.StartNew();
        var rows = new List<(CmTraceRecord Record, DiagnosisSourceReference Source)>();
        foreach (var family in new[] { "IntuneManagementExtension", "AppWorkload" })
        {
            var entry = new DiagnosisCoverage { Source = "imeLog/" + family };
            coverage.Add(entry);
            try
            {
                var files = new DirectoryInfo(run.Services.ImePaths.LogsFolder).EnumerateFiles(family + "*.log")
                    .Where(f => DiagnosisParameters.IsImeFileName(f.Name))
                    .OrderByDescending(f => f.LastWriteTimeUtc).Take(65).ToList();
                var remaining = depthSteps * 512L * 1024;
                foreach (var file in files)
                {
                    if (remaining <= 0 || clock.Elapsed.TotalSeconds >= 10)
                    {
                        entry.FilesSkipped++;
                        entry.LowerBound = true;
                        var reason = remaining <= 0 ? "volumeLimit" : "timeLimit";
                        entry.Skipped.TryGetValue(reason, out var count);
                        entry.Skipped[reason] = count + 1;
                        continue;
                    }
                    var before = entry.BytesRead;
                    ReadFile(run, family, file.Name, remaining, clock, rows, entry);
                    remaining -= entry.BytesRead - before;
                }
                if (files.Count == 0) { entry.LowerBound = true; entry.Skipped["readError"] = 1; }
            }
            catch (Exception)
            {
                entry.LowerBound = true;
                entry.Skipped["readError"] = 1;
            }
        }
        var table = ImeLog.Rules(run.Services.ImePaths.PatternFile);
        rows.RemoveAll(r => r.Record.Utc > cutoff);
        rows.Sort((a, b) => a.Record.Utc.CompareTo(b.Record.Utc));
        ImeAppEvents.Read(rows, table.AppRules, apps, observe);
        var rules = table.CheckInRules;
        var matchers = rules.Select(r => new ImeCheckInMatcher { Kind = r.Kind, Error = r.Error, Regex = r.Regex }).ToList();
        var facts = ImeCheckInEvidence.Evaluate(rows.Select(r => (r.Record.Utc, r.Record.Message)), matchers);
        if (!facts.LastFailureUtc.HasValue) return null;
        foreach (var row in rows.Where(r => r.Record.Utc == facts.LastFailureUtc.Value))
        {
            var rule = rules.FirstOrDefault(r => r.Regex.IsMatch(row.Record.Message));
            if (rule?.Kind != "failure") continue;
            return new DiagnosisEvent
            {
                EventId = "ime_checkin", SubjectKey = "imeCheckIn:device", AttemptId = "",
                Utc = row.Record.Utc.ToString("o", CultureInfo.InvariantCulture), Source = "imeLog", SourceRef = row.Source,
                SourceOrder = row.Source.Offset.Value, Phase = "checkIn", Outcome = "failed",
                RuleId = rule.Id, Confidence = "high",
            };
        }
        return null;
    }

    private static void ReadFile(RunContext run, string family, string name, long byteBudget, Stopwatch clock,
        List<(CmTraceRecord Record, DiagnosisSourceReference Source)> rows, DiagnosisCoverage entry)
    {
        using var file = NativeFile.OpenReadNoFollow(Path.Combine(run.Services.ImePaths.LogsFolder, name), out var creation);
        var length = file.Length;
        var start = Math.Max(0, length - byteBudget);
        file.Position = start;
        var bytes = new byte[(int)(length - start)];
        var read = 0;
        while (read < bytes.Length)
        {
            var n = file.Read(bytes, read, bytes.Length - read);
            if (n == 0) break;
            read += n;
        }
        entry.BytesRead += read;
        entry.FilesRead++;
        if (start > 0) { entry.LowerBound = true; entry.Skipped["volumeLimit"] = 1; }
        int lineStart = 0;
        for (int i = 0; i <= read; i++)
        {
            if (i < read && bytes[i] != 10) continue;
            if (clock.Elapsed.TotalSeconds >= 10)
            {
                entry.LowerBound = true;
                entry.Skipped["timeLimit"] = 1;
                break;
            }
            if ((start == 0 || lineStart != 0) && i > lineStart)
            {
                var text = Encoding.UTF8.GetString(bytes, lineStart, i - lineStart);
                var records = CmTraceReader.ParseText(text, DateTime.MinValue);
                if (records.Count == 0 && !string.IsNullOrWhiteSpace(text))
                {
                    entry.RecordsSkipped++;
                    entry.LowerBound = true;
                    entry.Skipped.TryGetValue("unknownFormat", out var count);
                    entry.Skipped["unknownFormat"] = count + 1;
                }
                foreach (var record in records)
                {
                    entry.RecordsRead++;
                    entry.Observe(record.Utc);
                    rows.Add((record, new DiagnosisSourceReference
                    {
                        Family = family, Name = name, CreationUtc = creation.ToString("o", CultureInfo.InvariantCulture),
                        Length = length, Offset = start + lineStart,
                    }));
                }
            }
            lineStart = i + 1;
        }
    }
}

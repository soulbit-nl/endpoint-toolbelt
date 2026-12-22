using System;
using System.Collections.Generic;
using System.Linq;
using EndpointToolbelt.App.Core;
using Xunit;

namespace EndpointToolbelt.Tests;

/// <summary>
/// The technical log read back into entries for the log reader: one entry per timeline line,
/// a finding's indented lines kept under it, the type from the line's prefix, and the filters,
/// search and counts the reader shows.
/// </summary>
public class LogEntriesTests
{
    private static readonly DateTime T0 = new(2026, 12, 17, 23, 59, 50, DateTimeKind.Utc);

    private static List<string> Lines() => new Timeline(TimeZoneInfo.Utc).Add(new List<EngineRecord>
    {
        new() { Type = "progress", Text = "== Step 1/2: Check ==", Utc = T0 },
        new() { Type = "progress", Text = "Reading the app installs.", Utc = T0.AddSeconds(1) },
        new() { Type = "finding", Severity = "error", Id = "DIAG-APP-1", Title = "Contoso Agent: the detection script did not run", Detail = "The script is not signed.\nThe device only runs signed scripts.", NextStep = "Sign the script.", Support = "Exit code 1.", Utc = T0.AddSeconds(5) },
        new() { Type = "finding", Severity = "info", Id = "DIAG-APPS-SUMMARY", Title = "Three apps read", Utc = T0.AddSeconds(6) },
        new() { Type = "warning", Text = "The service answered late.", Utc = T0.AddSeconds(7) },
        new() { Type = "progress", Text = "== Step 2/2: Repair ==", Utc = T0.AddSeconds(12) },
        new() { Type = "change", Text = "Restarted the agent service.", Utc = T0.AddSeconds(20) },
        new() { Type = "progress", Severity = "error", Text = "The check stopped.", Utc = T0.AddSeconds(21) },
    }).Lines;

    [Fact]
    public void Every_timeline_line_becomes_one_entry_and_a_findings_indented_lines_stay_under_it()
    {
        var entries = LogEntries.Parse(Lines());

        Assert.Equal(new[] { LogKind.Step, LogKind.Info, LogKind.Error, LogKind.Finding, LogKind.Warning, LogKind.Marker, LogKind.Step, LogKind.Change, LogKind.Error },
            entries.Select(e => e.Kind).ToArray());
        var finding = entries[2];
        Assert.True(finding.IsFinding);
        Assert.Equal("DIAG-APP-1", finding.Id);
        Assert.Equal("23:59:55", finding.Time);
        Assert.Equal("Contoso Agent: the detection script did not run", finding.Message);
        Assert.Equal("PROBLEM", finding.Word);
        Assert.Equal("ERROR", entries[8].Word);
        Assert.Equal(new[] { "The script is not signed.", "The device only runs signed scripts.", "Next step: Sign the script.", "For IT support: Exit code 1." }, finding.Details.ToArray());
        Assert.Contains("The device only runs signed scripts.", finding.FullText);
        Assert.Equal("Step 1/2: Check", entries[0].Message);
        Assert.Equal("The service answered late.", entries[4].Message);
        Assert.Equal("", entries[5].Time);
        Assert.StartsWith("2026-12-18", entries[5].Message);
        Assert.Equal("Restarted the agent service.", entries[7].Message);
    }

    [Fact]
    public void The_filters_show_warnings_and_errors_findings_or_changes_and_count_them()
    {
        var entries = LogEntries.Parse(Lines());

        Assert.Equal(9, LogEntries.Count(entries, LogFilter.All));
        Assert.Equal(3, LogEntries.Count(entries, LogFilter.WarningsAndErrors));
        Assert.Equal(2, LogEntries.Count(entries, LogFilter.Findings));
        Assert.Equal(1, LogEntries.Count(entries, LogFilter.Changes));
    }

    [Fact]
    public void The_search_reads_every_line_of_an_entry_and_its_id_with_case_ignored()
    {
        var entries = LogEntries.Parse(Lines());

        var signed = entries.Where(e => LogEntries.Shows(e, LogFilter.All, "NOT SIGNED")).ToList();
        Assert.Single(signed);
        Assert.Equal("DIAG-APP-1", signed[0].Id);
        Assert.Single(entries, e => LogEntries.Shows(e, LogFilter.Findings, "apps-summary"));
        Assert.DoesNotContain(entries, e => LogEntries.Shows(e, LogFilter.Changes, "signed"));
        Assert.Equal(9, entries.Count(e => LogEntries.Shows(e, LogFilter.All, "  ")));
    }

    [Fact]
    public void Every_type_has_its_own_word_so_the_meaning_never_rests_on_colour_alone()
    {
        var words = Enum.GetValues(typeof(LogKind)).Cast<LogKind>().Select(LogEntries.Word).ToList();

        Assert.Equal(words.Count, words.Distinct().Count());
        Assert.DoesNotContain(words, w => string.IsNullOrWhiteSpace(w));
    }
}

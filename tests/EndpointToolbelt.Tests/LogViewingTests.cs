using System.Collections.Generic;
using System.Linq;
using EndpointToolbelt.App.Core;
using Xunit;

namespace EndpointToolbelt.Tests;

public class LogViewingTests
{
    private static LogEntry E(LogKind kind, string message, string time = "", string component = "")
        => new() { Kind = kind, Message = message, Time = time, Date = time.Length > 0 ? "2026-12-18" : "", Component = component };

    [Fact]
    public void Known_noise_is_marked_only_on_errors_and_warnings()
    {
        var entries = new List<LogEntry>
        {
            E(LogKind.Error, "[Win32App] Found native machine from WoW64 process: 34404"),
            E(LogKind.Info, "[Win32App] Found native machine from WoW64 process: 34404"),
            E(LogKind.Error, "Detection failed"),
        };
        LogViewing.MarkNoise(entries);
        Assert.NotEmpty(entries[0].Noise);
        Assert.Empty(entries[1].Noise);
        Assert.Empty(entries[2].Noise);
        Assert.StartsWith("What this means:", LogViewing.Explanation(entries[0]));
        Assert.Empty(LogViewing.Explanation(entries[2]));
    }

    [Fact]
    public void A_code_in_an_entry_is_explained()
    {
        Assert.Contains("0x87D1041C", LogViewing.Explanation(E(LogKind.Error, "Error code = 0x87D1041C")));
    }

    [Fact]
    public void Errors_are_found_forward_and_back()
    {
        var entries = new List<LogEntry> { E(LogKind.Info, "a"), E(LogKind.Error, "b"), E(LogKind.Info, "c"), E(LogKind.Error, "d") };
        Assert.Equal(1, LogViewing.NextError(entries, -1));
        Assert.Equal(3, LogViewing.NextError(entries, 1));
        Assert.Equal(-1, LogViewing.NextError(entries, 3));
        Assert.Equal(1, LogViewing.NextError(entries, 3, forward: false));
        Assert.Equal(3, LogViewing.NextError(entries, -1, forward: false));
    }

    [Fact]
    public void The_proof_names_the_source_the_time_it_covers_and_only_the_problems_unmasked()
    {
        var entries = new List<LogEntry>
        {
            E(LogKind.Info, "Started", "09:00:00"),
            E(LogKind.Error, "Detection of app 11111111-2222-3333-4444-555555555555 failed", "09:00:05", "AppWorkload"),
            E(LogKind.Info, "Done", "09:01:00"),
        };
        var proof = LogViewing.Proof(new ProofContext { Source = "AppWorkload.log", TotalEntries = 5, HiddenNoise = 2 }, entries);
        Assert.StartsWith("AppWorkload.log: 3 entries, from 2026-12-18 09:00:00 to 2026-12-18 09:01:00.", proof);
        Assert.Contains("ERROR  AppWorkload  Detection of app 11111111-2222-3333-4444-555555555555 failed  [read from its fields", proof);
        Assert.Contains("View: 3 entries of 5 shown; 2 known-noise entries hidden.", proof);
        Assert.DoesNotContain("Started", proof);
    }

    [Fact]
    public void The_proof_gives_each_entry_as_its_original_lines_in_the_file()
    {
        var document = new LogDocument();
        document.Load(new[]
        {
            "<![LOG[Detection failed for app 11111111-2222-3333-4444-555555555555]LOG]!><time=\"09:00:05.1234567\" date=\"12-18-2026\" component=\"AppWorkload\" context=\"\" type=\"3\" thread=\"1\" file=\"\">",
            "<![LOG[Next]LOG]!><time=\"09:00:06.1234567\" date=\"12-18-2026\" component=\"AppWorkload\" context=\"\" type=\"1\" thread=\"1\" file=\"\">",
        });
        var proof = LogViewing.Proof(new ProofContext { Source = "AppWorkload.log", Original = entry => document.Original(entry) }, document.Entries);
        Assert.Contains("Line 1: <![LOG[Detection failed for app 11111111-2222-3333-4444-555555555555]LOG]!><time=\"09:00:05.1234567\"", proof);
        Assert.DoesNotContain("Next", proof);
        Assert.Null(document.Original(new LogEntry()));
    }

    [Fact]
    public void A_long_proof_keeps_every_error_before_the_warnings_and_names_an_incomplete_search()
    {
        var entries = Enumerable.Range(0, LogViewing.MaxProofEntries + 50).Select(i => new LogEntry { Kind = LogKind.Warning, Message = "warning " + i, Line = i + 1 }).ToList();
        entries.Add(new LogEntry { Kind = LogKind.Error, Message = "the deciding error", Line = 9999 });
        var proof = LogViewing.Proof(new ProofContext { Source = "AppWorkload.log", Incomplete = "The search took too long." }, entries);
        Assert.Contains("the deciding error", proof);
        Assert.Contains("the search is incomplete", proof);
    }
}

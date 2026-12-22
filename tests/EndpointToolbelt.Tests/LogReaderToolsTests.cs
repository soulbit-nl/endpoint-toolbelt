using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using EndpointToolbelt.App.Core;
using Xunit;

namespace EndpointToolbelt.Tests;

[Collection("Log viewer settings")]
public class LogReaderToolsTests
{
    private static LogEntry At(string date, string time, string zone, string message, string component = "")
        => new() { Date = date, Time = time, Zone = zone, Message = message, Component = component };

    [Fact]
    public void A_moment_is_read_in_utc_from_utc_an_offset_or_the_given_time_zone()
    {
        Assert.Equal(new DateTime(2026, 12, 18, 9, 0, 0, DateTimeKind.Utc), LogNavigation.Moment(At("2026-12-18", "09:00:00", "UTC", "a")));
        Assert.Equal(new DateTime(2026, 12, 18, 7, 0, 0, DateTimeKind.Utc), LogNavigation.Moment(At("2026-12-18", "09:00:00", "+02:00", "a")));
        Assert.Equal(new DateTime(2026, 12, 18, 10, 30, 0, DateTimeKind.Utc), LogNavigation.Moment(At("2026-12-18", "09:00:00", "-01:30", "a")));
        var plusOne = TimeZoneInfo.CreateCustomTimeZone("Contoso+1", TimeSpan.FromHours(1), "Contoso+1", "Contoso+1");
        Assert.Equal(new DateTime(2026, 12, 18, 8, 0, 0, DateTimeKind.Utc), LogNavigation.Moment(At("2026-12-18", "09:00:00", "local time", "a"), plusOne));
        Assert.Null(LogNavigation.Moment(At("", "09:00:00", "UTC", "a")));
    }

    [Fact]
    public void Recent_files_are_kept_newest_first_once_each_and_at_most_ten()
    {
        var settings = new LogViewerSettings();
        for (var i = 0; i < LogViewerSettings.MaxRecent + 3; i++) { settings.AddRecent(new[] { @"C:\Logs\contoso" + i + ".log" }); }
        settings.AddRecent(new[] { @"C:\Logs\new.log", @"c:\logs\CONTOSO9.log", "", @"C:\" + new string('a', LogViewerSettings.MaxPath) });
        Assert.Equal(LogViewerSettings.MaxRecent, settings.Recent.Count);
        Assert.Equal(new[] { @"C:\Logs\new.log", @"c:\logs\CONTOSO9.log", @"C:\Logs\contoso12.log" }, settings.Recent.Take(3));
        Assert.Single(settings.Recent, p => p.EndsWith("contoso9.log", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(settings.Recent, LogViewerSettings.Parse(settings.Format().Split('\n')).Recent);
        var odd = LogViewerSettings.Parse(new[] { "recent", "recent\t ", "recent\t" + new string('a', LogViewerSettings.MaxPath + 1), "recent\t" + @"C:\a.log", "recent\t" + @"c:\A.log" });
        Assert.Equal(new[] { @"C:\a.log" }, odd.Recent);
    }

    [Fact]
    public void Viewers_that_change_the_settings_at_once_lose_nothing_and_an_unreadable_file_is_left_alone()
    {
        var folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "logviewer-update-" + Guid.NewGuid().ToString("N"))).FullName;
        var before = LogViewerSettings.FolderOverride;
        try
        {
            LogViewerSettings.FolderOverride = folder;
            var saved = new bool[8];
            var viewers = Enumerable.Range(0, saved.Length).Select(i => new System.Threading.Thread(() => saved[i] = LogViewerSettings.Update(s => s.AddRecent(new[] { @"C:\Logs\contoso" + i + ".log" })))).ToList();
            viewers.ForEach(t => t.Start());
            viewers.ForEach(t => t.Join());
            Assert.All(saved, Assert.True);
            Assert.Equal(saved.Length, LogViewerSettings.Load().Recent.Count);
            using (new FileStream(Path.Combine(folder, LogViewerSettings.FileName), FileMode.Open, FileAccess.Read, FileShare.None))
            {
                Assert.False(LogViewerSettings.Update(s => s.Recent.Clear()));
            }
            Assert.Equal(saved.Length, LogViewerSettings.Load().Recent.Count);
            // A reader that lets the file be replaced does not stop a save.
            using (new FileStream(Path.Combine(folder, LogViewerSettings.FileName), FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
            {
                Assert.True(LogViewerSettings.Update(s => s.Rules.Add(new HighlightRule { Search = "kept" })));
            }
            // Too large, or not UTF-8: not read, and never written over.
            foreach (var bytes in new[] { new byte[LogViewerSettings.MaxFileBytes + 1], new byte[] { (byte)'r', 0xFF, 0xFE } })
            {
                var path = Path.Combine(folder, LogViewerSettings.FileName);
                File.WriteAllBytes(path, bytes);
                Assert.False(LogViewerSettings.TryLoad(out _));
                Assert.False(LogViewerSettings.Update(s => s.AddRecent(new[] { @"C:\Logs\new.log" })));
                Assert.Equal(bytes.Length, new FileInfo(path).Length);
            }
        }
        finally
        {
            LogViewerSettings.FolderOverride = before;
            Directory.Delete(folder, true);
        }
    }

    [Fact]
    public void Rules_changed_in_two_viewers_are_put_together_and_clearing_holds_for_files_opened_before_it()
    {
        HighlightRule Rule(string search) => new() { Search = search };
        string Words(IEnumerable<HighlightRule> rules) => string.Join(" ", rules.Select(r => r.Search));
        var before = new[] { Rule("a"), Rule("b") };
        // Nobody else changed anything: the rules as they are now, in their order.
        Assert.Equal("b a c", Words(LogViewerSettings.MergeRules(before, new[] { Rule("b"), Rule("a"), Rule("c") }, before)));
        // Another viewer added x and removed a; this one added c.
        Assert.Equal("b c x", Words(LogViewerSettings.MergeRules(before, new[] { Rule("a"), Rule("b"), Rule("c") }, new[] { Rule("b"), Rule("x") })));
        // This one removed all; the other's new rule stays.
        Assert.Equal("x", Words(LogViewerSettings.MergeRules(before, Array.Empty<HighlightRule>(), new[] { Rule("a"), Rule("b"), Rule("x") })));

        var settings = new LogViewerSettings();
        var opened = DateTime.UtcNow.AddSeconds(-5);
        settings.ClearRecent();
        settings = LogViewerSettings.Parse(settings.Format().Split('\n'));
        settings.AddRecent(new[] { @"C:\Logs\before.log" }, opened);
        Assert.Empty(settings.Recent);
        settings.AddRecent(new[] { @"C:\Logs\after.log" }, DateTime.UtcNow.AddSeconds(5));
        Assert.Single(settings.Recent);
        // A clock set back since does not shut the list.
        settings.RecentCleared = DateTime.UtcNow.AddDays(1).Ticks;
        settings.AddRecent(new[] { @"C:\Logs\later.log" }, DateTime.UtcNow);
        Assert.Equal(2, settings.Recent.Count);
    }

    [Fact]
    public void A_run_says_when_it_ran_in_local_time()
    {
        var zone = TimeZoneInfo.CreateCustomTimeZone("Contoso", TimeSpan.FromHours(1), "Contoso", "Contoso");
        LocalRun Run(DateTime? ended) => new() { Name = "Check", StartedUtc = new DateTime(2026, 12, 20, 13, 5, 0, DateTimeKind.Utc), EndedUtc = ended };
        string Text(LocalRun run) => new RunLogHeader { Check = run, Zone = zone }.TimesText();
        Assert.Equal("Run started 2026-12-20 14:05, still running", Text(Run(null)));
        Assert.Equal("Run of 2026-12-20, 14:05 to 14:07", Text(Run(new DateTime(2026, 12, 20, 13, 7, 0, DateTimeKind.Utc))));
        Assert.Equal("Run of 2026-12-20 14:05 to 2026-12-21 00:10", Text(Run(new DateTime(2026, 12, 20, 23, 10, 0, DateTimeKind.Utc))));
        Assert.Equal("", Text(null));
        // A run that stopped without its summary: its end is not known, and the line does not guess one.
        var stopped = new RunOutcome { StartedUtc = new DateTime(2026, 12, 20, 13, 5, 0, DateTimeKind.Utc) };
        Assert.Equal("Run started 2026-12-20 14:05; its end is not known", new RunLogHeader { Outcome = stopped, Zone = zone }.TimesText());
        // A run the app lost sight of no longer says that it runs; one without a known start says what is known.
        Assert.Equal("Run started 2026-12-20 14:05; its end is not known", new RunLogHeader { Check = Run(null), Zone = zone }.TimesText(lost: true));
        Assert.Equal("Still running; its start is not known", new RunLogHeader { Outcome = new RunOutcome { InProgress = true }, Zone = zone }.TimesText());
        Assert.Equal("The times of this run are not known", new RunLogHeader { Outcome = new RunOutcome { InProgress = true }, Zone = zone }.TimesText(lost: true));
    }

    [Fact]
    public void Merged_logs_are_ordered_by_their_moment_and_name_their_source()
    {
        var utc = TimeZoneInfo.Utc;
        var first = new LogMergeSource("agent.log", new[]
        {
            At("2026-12-18", "09:00:00", "UTC", "a1", "Agent"),
            At("", "", "", "a2 without a time"),
            At("2026-12-18", "09:10:00", "UTC", "a3"),
        });
        var second = new LogMergeSource("setup.log", new[]
        {
            At("2026-12-18", "11:05:00", "+02:00", "b1"),
            At("2026-12-18", "09:00:00", "UTC", "b2 same moment as a1"),
        });
        var merged = LogMerge.Merge(new[] { first, second }, utc, out var dropped);
        Assert.Equal(0, dropped);
        Assert.Equal(new[] { "a1", "a2 without a time", "b2 same moment as a1", "b1", "a3" }, merged.Select(e => e.Message).ToArray());
        Assert.Equal("agent.log / Agent", merged[0].Component);
        Assert.Equal("setup.log", merged[3].Component);
        Assert.Equal("Agent", first.Entries[0].Component);
    }

    [Fact]
    public void Viewer_settings_survive_a_round_trip_within_their_limits()
    {
        var settings = new LogViewerSettings { Current = 1 };
        for (var i = 0; i < LogViewerSettings.MaxRules + 5; i++) { settings.Rules.Add(new HighlightRule { Tone = HighlightTone.Orange, Search = "rule " + i }); }
        settings.Rules[0] = new HighlightRule { Tone = HighlightTone.Red, Search = "0x87d1041c\tand more" };
        var tab = new LogTabState { Path = @"C:\ProgramData\Contoso\agent.log", Encoding = 2, Page = 3, Filter = "Errors", FindMode = true, Search = "error -noise" };
        tab.Bookmarks.AddRange(new[] { 12, 40 });
        settings.Tabs.Add(new LogTabState { Path = @"C:\Windows\Logs\CBS\CBS.log" });
        settings.Tabs.Add(tab);
        var back = LogViewerSettings.Parse(settings.Format().Split('\n'));
        Assert.Equal(LogViewerSettings.MaxRules, back.Rules.Count);
        Assert.Equal(HighlightTone.Red, back.Rules[0].Tone);
        Assert.Equal("0x87d1041c and more", back.Rules[0].Search);
        Assert.Equal(2, back.Tabs.Count);
        Assert.Equal(1, back.Current);
        var read = back.Tabs[1];
        Assert.Equal(tab.Path, read.Path);
        Assert.Equal(2, read.Encoding);
        Assert.Equal(3, read.Page);
        Assert.Equal("Errors", read.Filter);
        Assert.True(read.FindMode);
        Assert.Equal("error -noise", read.Search);
        Assert.Equal(new[] { 12, 40 }, read.Bookmarks);
        Assert.Equal(-1, back.Tabs[0].Page);

        var odd = LogViewerSettings.Parse(new[] { "highlight\tPink\tx", "highlight\tRed\t ", "tab\t\t0\t-1\t\t0\t", "current\t9", "nonsense" });
        Assert.Empty(odd.Rules);
        Assert.Empty(odd.Tabs);
        Assert.Equal(0, odd.Current);
    }

    [Fact]
    public void A_large_file_is_read_in_parts_with_the_file_s_own_line_numbers()
    {
        var path = Path.Combine(Path.GetTempPath(), "logviewer-" + Guid.NewGuid().ToString("N") + ".log");
        try
        {
            File.WriteAllText(path, string.Concat(Enumerable.Range(0, 400).Select(i => "line " + i + "\n")));
            var length = new FileInfo(path).Length;
            var parts = LogFileReader.PageCount(length, 1024);
            Assert.True(parts > 2);
            var reader = new LogFileReader(path, 1024);
            var page0 = reader.ReadPage(0);
            Assert.Equal(1, page0.FirstLine);
            Assert.Equal("line 0", page0.Lines[0]);
            var page1 = reader.ReadPage(1);
            Assert.True(page1.FirstLine > 1);
            Assert.Equal("line " + (page1.FirstLine - 1), page1.Lines[0]);
            Assert.Equal(page0.Lines.Last(), "line " + (page1.FirstLine - 2));
            var last = reader.ReadPage(parts - 1);
            Assert.Equal("line 399", last.Lines.Last(l => l.Length > 0));

            var tail = new LogFileReader(path, 1024).ReadNew();
            Assert.True(tail.FirstLine > 1);
            Assert.Equal("line " + (tail.FirstLine - 1), tail.Lines[0]);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void The_last_registry_value_without_a_line_break_is_read_under_its_key()
    {
        var document = new LogDocument();
        document.Load(new[]
        {
            "Windows Registry Editor Version 5.00",
            "",
            @"[HKEY_LOCAL_MACHINE\SOFTWARE\Contoso]",
            "\"First\"=\"1\"",
            "\"Last\"=\"2\"",
        }, lastIsPartial: true);
        Assert.Contains(document.Entries, e => e.Component == @"HKEY_LOCAL_MACHINE\SOFTWARE\Contoso" && e.Message.StartsWith("Last = 2", StringComparison.Ordinal));
        document.Append(new[] { "\"Last\"=\"2\"", "\"Next\"=\"3\"" }, replaceLast: true);
        Assert.Contains(document.Entries, e => e.Component == @"HKEY_LOCAL_MACHINE\SOFTWARE\Contoso" && e.Message.StartsWith("Next = 3", StringComparison.Ordinal));
        Assert.Single(document.Entries, e => e.Message.StartsWith("Last = 2", StringComparison.Ordinal));
    }

    [Fact]
    public void Half_a_json_record_is_no_part_of_the_proof_of_the_record_before_it()
    {
        var document = new LogDocument();
        var records = Enumerable.Range(0, 5).Select(i => "{\"level\":\"error\",\"message\":\"record " + i + "\"}").ToList();
        document.Load(records.Concat(new[] { "{\"level\":\"info\",\"mess" }).ToList(), lastIsPartial: true);
        Assert.Equal(LogFormat.Structured, document.Format);
        Assert.Equal(5, document.Entries.Count);
        Assert.Equal(records[4], document.Original(document.Entries.Last()));
    }

    [Fact]
    public void A_table_keeps_its_header_when_its_first_lines_are_let_go()
    {
        var lines = new List<string>(LogDocument.MaxLines + 1) { "TimeUtc,Level,Message" };
        for (var i = 0; i < LogDocument.MaxLines - 1; i++) { lines.Add("2026-12-18T09:00:00Z,Info,row " + i); }
        var document = new LogDocument();
        document.Load(lines);
        Assert.Equal(LogDocument.MaxLines - 1, document.Entries.Count);
        document.Append(new[] { "2026-12-18T09:00:01Z,Error,\"new", "row\"", "2026-12-18T09:00:02Z,Error,last" });
        Assert.True(document.DroppedLines > 0);
        Assert.Equal(LogKind.Error, document.Entries.Last().Kind);
        Assert.Equal(LogKind.Error, document.Entries[document.Entries.Count - 2].Kind);
        Assert.Equal(document.LineCount - 1, document.Entries.Count);
    }

    [Fact]
    public void A_table_cut_at_its_first_load_keeps_its_header_and_a_part_starts_at_a_whole_record()
    {
        var lines = new List<string>(LogDocument.MaxLines + 4) { "TimeUtc,Level,Message", "2026-12-18T09:00:00Z,Error,first" };
        for (var i = 0; i < LogDocument.MaxLines; i++) { lines.Add(""); }
        lines.Add("2026-12-18T09:00:02Z,Error,last");
        var document = new LogDocument();
        document.Load(lines);
        Assert.True(document.DroppedLines > 0);
        Assert.Equal(LogKind.Error, document.Entries.Last().Kind);
        Assert.Equal("last", document.Entries.Last().Message.Split('|').Last().Trim());

        var part = new LogDocument();
        part.Load(new[] { "with a line break\",2026-12-18T09:00:03Z", "2026-12-18T09:00:04Z,Error,whole", "2026-12-18T09:00:05Z,Info,next" },
            200, null, false, new[] { "TimeUtc,Level,Message", "2026-12-18T09:00:00Z,Info,first" });
        Assert.Equal(201, part.FirstLine);
        Assert.Equal(2, part.Entries.Count);
        Assert.Equal(LogKind.Error, part.Entries[0].Kind);
        Assert.Equal(201, part.Entries[0].Line);
    }

    [Fact]
    public void A_record_still_open_is_no_part_of_the_proof_of_the_row_before_it()
    {
        var document = new LogDocument();
        document.Load(new[] { "TimeUtc,Level,Message", "2026-12-18T09:00:00Z,Info,one", "2026-12-18T09:00:01Z,Info,two" });
        document.Append(new[] { "2026-12-18T09:00:02Z,Error,\"opened" });
        var two = document.Entries.Last();
        Assert.Equal("2026-12-18T09:00:01Z,Info,two", document.Original(two));
    }

    [Fact]
    public void A_key_s_only_value_without_a_line_break_is_shown_as_its_value()
    {
        var document = new LogDocument();
        document.Load(new[] { "Windows Registry Editor Version 5.00", "", @"[HKEY_LOCAL_MACHINE\SOFTWARE\Contoso]", "\"Only\"=dword:00000001" }, lastIsPartial: true);
        Assert.Contains(document.Entries, e => e.Message.StartsWith("Only = ", StringComparison.Ordinal));
        Assert.DoesNotContain(document.Entries, e => e.Message == "Key without values");
    }

    [Fact]
    public void A_part_that_starts_on_a_line_break_keeps_its_first_line()
    {
        var path = Path.Combine(Path.GetTempPath(), "logviewer-" + Guid.NewGuid().ToString("N") + ".log");
        try
        {
            // 16 bytes a line: a part of 1,024 bytes holds 64 whole lines.
            File.WriteAllText(path, string.Concat(Enumerable.Range(0, 200).Select(i => "line " + i.ToString("0000000000") + "\n")));
            var reader = new LogFileReader(path, 1024);
            var first = reader.ReadPage(0);
            Assert.Equal(64, first.Lines.Count);
            Assert.Equal("line 0000000063", first.Lines.Last());
            var second = reader.ReadPage(1);
            Assert.Equal(65, second.FirstLine);
            Assert.Equal("line 0000000064", second.Lines[0]);
            Assert.False(second.LineCut);
            Assert.Equal(LogFileReader.PageCount(new FileInfo(path).Length, 1024), reader.Pages);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void A_time_with_an_offset_is_placed_by_its_exact_moment()
    {
        var document = new LogDocument();
        document.Load(new[] { "2026-12-18T10:00:00.800+02:00 first by the clock", "2026-12-18T08:00:00.100Z second by the clock" });
        var a = document.Entries[0];
        var b = document.Entries[1];
        Assert.Equal(new DateTime(2026, 12, 18, 8, 0, 0, 800, DateTimeKind.Utc), LogNavigation.Moment(a));
        Assert.True(LogNavigation.Moment(a) > LogNavigation.Moment(b));
        var merged = LogMerge.Merge(new[] { new LogMergeSource("a.log", new[] { a }), new LogMergeSource("b.log", new[] { b }) }, TimeZoneInfo.Utc, out _);
        Assert.Equal(new[] { "b.log", "a.log" }, merged.Select(e => e.Component.Split(' ')[0]).ToArray());
        Assert.NotEqual(merged[0].Origin, merged[1].Origin);
    }

    [Fact]
    public void Saving_the_settings_never_writes_through_a_file_that_was_there_and_odd_values_are_refused()
    {
        var folder = Path.Combine(Path.GetTempPath(), "tb-settings-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var before = LogViewerSettings.FolderOverride;
        try
        {
            LogViewerSettings.FolderOverride = folder;
            var planted = Path.Combine(folder, LogViewerSettings.FileName + ".tmp");
            File.WriteAllText(planted, "keep");
            var settings = new LogViewerSettings();
            settings.Rules.Add(new HighlightRule { Tone = HighlightTone.Blue, Search = "contoso" });
            Assert.True(settings.Save());
            Assert.Equal("keep", File.ReadAllText(planted));
            Assert.Single(LogViewerSettings.Load().Rules);
            Assert.Equal(2, Directory.GetFiles(folder).Length);

            var odd = LogViewerSettings.Parse(new[]
            {
                "highlight\tRed, Orange\tx",
                "highlight\t1\tx",
                "tab\t" + new string('a', LogViewerSettings.MaxPath + 1) + "\t0\t-1\t\t0\t",
                "tab\t" + @"C:\Logs\agent.log" + "\t0\t-1\tBogus\t0\t",
            });
            Assert.Empty(odd.Rules);
            Assert.Single(odd.Tabs);
            Assert.Equal("", odd.Tabs[0].Filter);
        }
        finally
        {
            LogViewerSettings.FolderOverride = before;
            Directory.Delete(folder, true);
        }
    }

    [Fact]
    public void A_quoted_record_across_a_part_boundary_is_read_whole_by_the_part_it_starts_in()
    {
        var path = Path.Combine(Path.GetTempPath(), "logviewer-" + Guid.NewGuid().ToString("N") + ".csv");
        try
        {
            var text = new System.Text.StringBuilder("TimeUtc,Level,Message\n");
            var row = 0;
            while (text.Length + 60 < 1024) { text.Append("2026-12-18T09:00:00Z,Info,row ").Append((row++).ToString("000")).Append('\n'); }
            // The quoted error starts exactly at the part boundary and closes on the next line.
            var fill = 1024 - text.Length - 27;
            text.Append("2026-12-18T09:00:00Z,Info,").Append(new string('p', fill)).Append('\n');
            Assert.Equal(1024, text.Length);
            text.Append("2026-12-18T09:00:01Z,Error,\"the error\n");
            text.Append("goes on here\"\n");
            text.Append("2026-12-18T09:00:02Z,Info,after\n");
            for (var i = 0; i < 40; i++) { text.Append("2026-12-18T09:00:03Z,Info,tail ").Append(i.ToString("000")).Append('\n'); }
            File.WriteAllText(path, text.ToString());
            var reader = new LogFileReader(path, 1024);
            var errors = 0;
            for (var page = 0; page < LogFileReader.PageCount(new FileInfo(path).Length, 1024); page++)
            {
                var read = reader.ReadPage(page);
                var document = new LogDocument { FileName = "contoso.csv" };
                document.Load(read.Lines, read.FirstLine, null, false, read.Head, read.StartsInQuote, read.After, read.AfterCut);
                errors += document.Entries.Count(e => e.Kind == LogKind.Error);
            }
            Assert.Equal(1, errors);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void A_quoted_record_that_runs_on_past_what_a_part_reads_after_it_is_named_as_cut()
    {
        var path = Path.Combine(Path.GetTempPath(), "logviewer-" + Guid.NewGuid().ToString("N") + ".csv");
        try
        {
            var text = new System.Text.StringBuilder("TimeUtc,Level,Message\n");
            var row = 0;
            while (text.Length + 100 < 1024) { text.Append("2026-12-18T09:00:00Z,Info,row ").Append((row++).ToString("000")).Append('\n'); }
            const string opening = "2026-12-18T09:00:01Z,Error,\"the error\n";
            var fill = 1024 - text.Length - opening.Length - 27;
            text.Append("2026-12-18T09:00:00Z,Info,").Append(new string('p', fill)).Append('\n');
            text.Append(opening);
            Assert.Equal(1024, text.Length);
            // The quote closes only after more than a part reads on for, on one long line.
            text.Append(new string('x', LogFileReader.MaxLineChars * 2 + 100)).Append("\"\n");
            File.WriteAllText(path, text.ToString());
            var read = new LogFileReader(path, 1024).ReadPage(0);
            Assert.True(read.AfterCut);
            var document = new LogDocument { FileName = "contoso.csv" };
            document.Load(read.Lines, read.FirstLine, null, false, read.Head, read.StartsInQuote, read.After, read.AfterCut);
            Assert.True(document.RecordCut);
            var copy = new LogDocument();
            copy.Adopt(document);
            Assert.True(copy.RecordCut);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Counted_lines_are_used_again_only_for_the_same_file_and_a_part_never_disturbs_following()
    {
        var path = Path.Combine(Path.GetTempPath(), "logviewer-" + Guid.NewGuid().ToString("N") + ".log");
        try
        {
            var head = new string('a', 300);
            File.WriteAllText(path, head + "\n" + new string('b', 800) + "\n" + new string('c', 1200) + "\n");
            var before = new LogFileReader(path, 1024).ReadPage(1).FirstLine;
            File.WriteAllText(path, head + "\n" + new string('b', 399) + "\n" + new string('b', 400) + "\n" + new string('c', 1200) + "\n");
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(1));
            var after = new LogFileReader(path, 1024).ReadPage(1).FirstLine;
            Assert.Equal(before + 1, after);

            File.WriteAllText(path, "2026-12-18T09:00:00Z first\n2026-12-18T09:00:01Z second\n", new System.Text.UTF8Encoding(true));
            var reader = new LogFileReader(path, 1024);
            reader.ReadPage(0);
            var read = reader.ReadNew();
            Assert.Equal("2026-12-18T09:00:00Z first", read.Lines[0]);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Fractions_offsets_and_wall_clocks_are_kept_for_the_timeline()
    {
        var cm = new LogDocument();
        cm.Load(new[]
        {
            "<![LOG[later]LOG]!><time=\"10:00:00.8000000+000\" date=\"12-18-2026\" component=\"Contoso\" context=\"\" type=\"1\" thread=\"1\" file=\"\">",
            "<![LOG[earlier]LOG]!><time=\"10:00:00.1000000+000\" date=\"12-18-2026\" component=\"Contoso\" context=\"\" type=\"1\" thread=\"1\" file=\"\">",
        });
        Assert.True(LogNavigation.Moment(cm.Entries[0]) > LogNavigation.Moment(cm.Entries[1]));

        var nine = new LogDocument();
        nine.Load(new[] { "2026-12-18T10:00:00.800000000+02:00 nine digits" });
        Assert.Equal(new DateTime(2026, 12, 18, 8, 0, 0, 800, DateTimeKind.Utc), LogNavigation.Moment(nine.Entries[0]));

        var json = new LogDocument();
        json.Load(Enumerable.Range(0, 8).Select(i => "{\"time\":\"2026-12-18T10:00:0" + i.ToString(System.Globalization.CultureInfo.InvariantCulture) + "\",\"level\":\"info\",\"msg\":\"entry " + i.ToString(System.Globalization.CultureInfo.InvariantCulture) + "\"}").ToList());
        var plusTwo = TimeZoneInfo.CreateCustomTimeZone("Contoso+2", TimeSpan.FromHours(2), "Contoso+2", "Contoso+2");
        Assert.Null(json.Entries[0].Utc);
        Assert.Equal(new DateTime(2026, 12, 18, 8, 0, 0, DateTimeKind.Utc), LogNavigation.Moment(json.Entries[0], plusTwo));

        // A zone in any spelling is kept: a small z, and an offset.
        var zoned = new LogDocument();
        zoned.Load(new[] { "2026-12-18T10:00:00z", "2026-12-18T10:00:00+02:00", "2026-12-18T10:00:00" }
            .Select((t, i) => "{\"time\":\"" + t + "\",\"level\":\"info\",\"msg\":\"entry " + i.ToString(System.Globalization.CultureInfo.InvariantCulture) + "\"}").ToList());
        Assert.Equal(new DateTime(2026, 12, 18, 10, 0, 0, DateTimeKind.Utc), LogNavigation.Moment(zoned.Entries[0], plusTwo));
        Assert.Equal(new DateTime(2026, 12, 18, 8, 0, 0, DateTimeKind.Utc), LogNavigation.Moment(zoned.Entries[1], plusTwo));
        Assert.Null(zoned.Entries[2].Utc);

        // An offset too large for a clock is not a zone, and never stops the reading.
        var wild = new LogDocument();
        wild.Load(new[] { "<![LOG[wild]LOG]!><time=\"10:00:00.000+99999999999\" date=\"12-18-2026\" component=\"Contoso\" context=\"\" type=\"1\" thread=\"1\" file=\"\">" });
        Assert.Single(wild.Entries);

        var a = new LogMergeSource("a.log", new[] { At("2026-12-18", "09:00:00", "UTC", "one") }, "0.0");
        var again = new LogMergeSource("a.log", new[] { At("2026-12-18", "09:00:00", "UTC", "one") }, "0.1");
        Assert.NotEqual(LogMerge.Merge(new[] { a }, TimeZoneInfo.Utc, out _)[0].Origin, LogMerge.Merge(new[] { again }, TimeZoneInfo.Utc, out _)[0].Origin);
    }

    [Fact]
    public void A_document_says_while_its_last_line_is_still_being_written()
    {
        var document = new LogDocument();
        document.Load(new[] { "2026-12-18 10:00:00 Contoso one", "2026-12-18 10:00:01 Contoso task" }, 1, null, lastIsPartial: true);
        Assert.True(document.EndsPartial);
        document.Append(new[] { "2026-12-18 10:00:01 Contoso task done" }, replaceLast: true);
        Assert.False(document.EndsPartial);
    }

    [Fact]
    public void A_path_too_long_to_save_is_left_out_and_a_run_only_filter_is_not_restored_for_a_file()
    {
        var settings = new LogViewerSettings();
        settings.Tabs.Add(new LogTabState { Path = @"C:\" + new string('a', LogViewerSettings.MaxPath) });
        settings.Tabs.Add(new LogTabState { Path = @"C:\Logs\contoso.log", Filter = "Errors" });
        var text = settings.Format();
        var back = LogViewerSettings.Parse(text.Split('\n'));
        Assert.Single(back.Tabs);
        Assert.Equal("Errors", back.Tabs[0].Filter);
        // The tab in front is counted among the tabs saved, not among those left out.
        settings.Current = 1;
        Assert.Equal(0, LogViewerSettings.Parse(settings.Format().Split('\n')).Current);
        var changes = LogViewerSettings.Parse(new[] { "tab\t" + @"C:\Logs\contoso.log" + "\t0\t-1\tChanges\t0\t" });
        Assert.Equal("", changes.Tabs[0].Filter);
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using EndpointToolbelt.App.Core;
using Xunit;

namespace EndpointToolbelt.Tests;

/// <summary>
/// The log viewer's reading of log files: the layouts it knows, one entry per entry also when its
/// text runs over several lines, the type from the log itself, a file that grows while it is open,
/// a file that starts again, a large file read from its end, and the start that opens a file.
/// </summary>
public class LogFileTests
{
    private static string Cm(string text, string time, string component, int type)
        => "<![LOG[" + text + "]LOG]!><time=\"" + time + "\" date=\"12-18-2026\" component=\"" + component + "\" context=\"\" type=\"" + type + "\" thread=\"7\" file=\"\">";

    [Fact]
    public void A_configuration_manager_log_gives_its_time_component_and_type_and_keeps_a_message_over_several_lines()
    {
        var lines = new List<string>
        {
            Cm("Starting the app check.", "10:16:22.1230000", "AppWorkload", 1),
            "<![LOG[The detection script failed:",
            "Exit code 1",
            "]LOG]!><time=\"10:16:23.0000000\" date=\"12-18-2026\" component=\"AgentExecutor\" context=\"\" type=\"3\" thread=\"9\" file=\"\">",
            Cm("Retry later.", "10:16:24.5-060", "AppWorkload", 2),
        };

        Assert.Equal(LogFormat.CmTrace, LogFile.Detect(lines));
        var entries = LogFile.Parse(lines, LogFormat.CmTrace);

        Assert.Equal(3, entries.Count);
        Assert.Equal(new[] { LogKind.Info, LogKind.Error, LogKind.Warning }, entries.Select(e => e.Kind).ToArray());
        Assert.Equal(new[] { "10:16:22", "10:16:23", "10:16:24" }, entries.Select(e => e.Time).ToArray());
        Assert.Equal("AgentExecutor", entries[1].Component);
        Assert.Equal("2026-12-18", entries[1].Date);
        Assert.Equal("The detection script failed:", entries[1].Message);
        Assert.Equal(new[] { "Exit code 1" }, entries[1].Details);
        Assert.Equal(new[] { 1, 2, 5 }, entries.Select(e => e.Line).ToArray());
    }

    [Fact]
    public void A_line_outside_any_configuration_manager_entry_is_an_entry_of_its_own()
    {
        var lines = new List<string> { "Log started", Cm("One.", "08:00:00.000", "Setup", 1) };

        var entries = LogFile.Parse(lines, LogFile.Detect(lines));

        Assert.Equal(new[] { "Log started", "One." }, entries.Select(e => e.Message).ToArray());
    }

    [Fact]
    public void Fields_in_brackets_give_the_date_time_component_and_type()
    {
        var lines = new List<string>
        {
            "[2026-12-18 10:16:22.123] [Install] [Start-Setup] [Info] :: Installing Contoso Agent.",
            "[2026-12-18 10:16:30.000] [Install] [Start-Process] [Error] :: Setup ended with exit code 1603.",
            "   at a line of a stack trace",
            "[2026-12-18 10:16:31.000] [Install] [Show-Prompt] [Warning] :: The user closed the prompt.",
            "[2026-12-18 10:16:40.000] [Install] [Close-Session] [Success] :: Done.",
        };

        Assert.Equal(LogFormat.Bracketed, LogFile.Detect(lines));
        var entries = LogFile.Parse(lines, LogFormat.Bracketed);

        Assert.Equal(new[] { LogKind.Info, LogKind.Error, LogKind.Warning, LogKind.Ok }, entries.Select(e => e.Kind).ToArray());
        Assert.Equal("Start-Process", entries[1].Component);
        Assert.Equal("2026-12-18", entries[1].Date);
        Assert.Equal("10:16:30", entries[1].Time);
        Assert.Equal("Setup ended with exit code 1603.", entries[1].Message);
        Assert.Equal(new[] { "   at a line of a stack trace" }, entries[1].Details);
    }

    [Fact]
    public void Plain_text_takes_a_leading_date_and_time_and_its_type_from_its_words()
    {
        var lines = new List<string>
        {
            "2026-12-18T10:16:22.5Z Service started",
            "2026-12-18 10:16:23 WARN: disk almost full",
            "10:16:24 Connection failed",
            "System.IO.IOException: The file is in use",
            "   at Contoso.Agent.Run()",
            "no stamp at all, terrorists and furthermore are no errors here",
        };

        Assert.Equal(LogFormat.Plain, LogFile.Detect(lines));
        var entries = LogFile.Parse(lines, LogFormat.Plain);

        Assert.Equal(5, entries.Count);
        Assert.Equal("2026-12-18", entries[0].Date);
        Assert.Equal("10:16:22", entries[0].Time);
        Assert.Equal("Service started", entries[0].Message);
        Assert.Equal(LogKind.Info, entries[0].Kind);
        Assert.Equal(LogKind.Warning, entries[1].Kind);
        Assert.Equal("WARN: disk almost full", entries[1].Message);
        Assert.Equal("10:16:24", entries[2].Time);
        Assert.Equal("", entries[2].Date);
        Assert.Equal(LogKind.Error, entries[2].Kind);
        Assert.Equal(LogKind.Error, entries[3].Kind);
        Assert.Equal(new[] { "   at Contoso.Agent.Run()" }, entries[3].Details);
        // "errors" counts as a word that starts with error, as in other log readers; "terrorists" does not.
        Assert.Equal(LogKind.Error, entries[4].Kind);
        Assert.Equal(LogKind.Info, LogFile.WordKind("terrorists and furthermore"));
        Assert.Equal(LogKind.Warning, LogFile.WordKind("Warning: low memory"));
    }

    [Fact]
    public void A_saved_run_log_is_read_as_the_technical_log_of_a_run()
    {
        var lines = new List<string>
        {
            "Endpoint Toolbelt run log",
            "10:00:00 == Step 1/1: Check ==",
            "10:00:01 Reading the apps.",
            "10:00:02 FINDING WARNING DIAG-APP-1: Contoso Agent is not detected",
            "    The detection script found nothing.",
            "10:00:03 CHANGE: Restarted the agent.",
        };

        Assert.Equal(LogFormat.Run, LogFile.Detect(lines));
        var entries = LogFile.Parse(lines, LogFormat.Run);

        Assert.Equal(new[] { LogKind.Info, LogKind.Step, LogKind.Info, LogKind.Warning, LogKind.Change }, entries.Select(e => e.Kind).ToArray());
        Assert.True(entries[3].IsFinding);
        Assert.Equal("DIAG-APP-1", entries[3].Id);
        Assert.Equal(new[] { "The detection script found nothing." }, entries[3].Details);
        Assert.Equal(4, entries[3].Line);
    }

    [Fact]
    public void A_saved_run_log_keeps_its_result_cards_with_their_lines_and_its_sections()
    {
        var lines = new List<string>
        {
            "\uFEFF===== ENDPOINT TOOLBELT 1.2.3 - RUN LOG =====",
            "Device    : CONTOSO-PC-01",
            "",
            "----- RESULT -----",
            "[WARNING] Blocked by Defender: Contoso Agent",
            "  Contoso Agent was blocked once.",
            "  Next step: Copy details for IT.",
            "[OK] Last quick scan: today",
            "[CHANGES] Nothing on this device was changed.",
            "",
            "----- TECHNICAL LOG (times in local time) -----",
            "11:09:09 == Step 1/1: Check ==",
            "11:09:10 FINDING WARNING DEFCHECK-BLOCK-1: Blocked by Defender: Contoso Agent",
            "             Contoso Agent was blocked once.",
        };

        Assert.Equal(LogFormat.Run, LogFile.Detect(lines));
        var entries = LogFile.Parse(lines, LogFormat.Run);

        Assert.Equal(new[] { LogKind.Marker, LogKind.Info, LogKind.Marker, LogKind.Warning, LogKind.Ok, LogKind.Info, LogKind.Marker, LogKind.Step, LogKind.Warning },
            entries.Select(e => e.Kind).ToArray());
        Assert.Equal("Blocked by Defender: Contoso Agent", entries[3].Message);
        Assert.Equal(new[] { "Contoso Agent was blocked once.", "Next step: Copy details for IT." }, entries[3].Details);
        Assert.Equal(new[] { "Contoso Agent was blocked once." }, entries[8].Details);
        Assert.Equal(0, LogEntries.Count(entries, LogFilter.Changes));
    }

    [Fact]
    public void The_filters_and_the_search_work_on_file_entries_and_errors_have_a_filter_of_their_own()
    {
        var entries = LogFile.Parse(new List<string>
        {
            Cm("One.", "08:00:00.000", "AppWorkload", 1),
            Cm("Two.", "08:00:01.000", "AgentExecutor", 2),
            Cm("Three.", "08:00:02.000", "AppWorkload", 3),
        }, LogFormat.CmTrace);

        Assert.Equal(2, LogEntries.Count(entries, LogFilter.WarningsAndErrors));
        Assert.Equal(1, LogEntries.Count(entries, LogFilter.Errors));
        // The search finds the component too.
        Assert.Single(entries, e => LogEntries.Shows(e, LogFilter.All, "agentexecutor"));
    }

    [Fact]
    public void Lines_added_to_a_document_continue_its_last_entry_and_keep_the_entries_before_it()
    {
        var document = new LogDocument();
        document.Load(new[] { Cm("One.", "08:00:00.000", "A", 1), "<![LOG[Two starts" });
        Assert.Equal(2, document.Entries.Count);
        var first = document.Entries[0];

        var from = document.Append(new[] { "and ends]LOG]!><time=\"08:00:01.000\" date=\"12-18-2026\" component=\"B\" context=\"\" type=\"3\" thread=\"1\" file=\"\">", Cm("Three.", "08:00:02.000", "A", 2) });

        Assert.Equal(1, from);
        Assert.Same(first, document.Entries[0]);
        Assert.Equal(3, document.Entries.Count);
        Assert.Equal(LogKind.Error, document.Entries[1].Kind);
        Assert.Equal(new[] { "and ends" }, document.Entries[1].Details);
        Assert.Equal(4, document.Entries[2].Line);
    }

    [Fact]
    public void A_log_opened_with_only_a_header_line_takes_its_format_when_its_first_entries_come()
    {
        var document = new LogDocument();
        document.Load(new[] { "Log started" });
        Assert.Equal(LogFormat.Plain, document.Format);

        var from = document.Append(new[] { Cm("One.", "08:00:00.000", "A", 3) });

        Assert.Equal(0, from);
        Assert.Equal(LogFormat.CmTrace, document.Format);
        Assert.Equal(LogKind.Error, document.Entries.Last().Kind);
        Assert.Equal("A", document.Entries.Last().Component);
    }

    [Fact]
    public void An_empty_file_gets_its_encoding_from_its_first_bytes()
    {
        var path = Path.Combine(Path.GetTempPath(), "logviewer-" + Guid.NewGuid().ToString("N") + ".log");
        try
        {
            File.WriteAllBytes(path, Array.Empty<byte>());
            var reader = new LogFileReader(path);
            Assert.Empty(reader.ReadNew().Lines);
            File.WriteAllText(path, "één\n", new UnicodeEncoding(false, true));
            Assert.Equal(new[] { "één" }, reader.ReadNew().Lines);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Following_takes_at_most_one_read_and_says_what_it_passed_over()
    {
        var path = Path.Combine(Path.GetTempPath(), "logviewer-" + Guid.NewGuid().ToString("N") + ".log");
        try
        {
            File.WriteAllText(path, "first\n");
            var reader = new LogFileReader(path, 1024);
            Assert.Equal(new[] { "first" }, reader.ReadNew().Lines);
            File.AppendAllText(path, string.Concat(Enumerable.Range(0, 400).Select(i => "line " + i + "\n")));
            var read = reader.ReadNew();
            Assert.True(read.SkippedBytes > 0);
            Assert.Equal("line 399", read.Lines.Last());
            Assert.True(read.Lines.Sum(l => l.Length + 1) <= 1024);
            Assert.StartsWith("line ", read.Lines.First());
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void A_log_replaced_by_a_longer_one_is_read_again_from_its_start()
    {
        var path = Path.Combine(Path.GetTempPath(), "logviewer-" + Guid.NewGuid().ToString("N") + ".log");
        try
        {
            File.WriteAllText(path, "old start\n");
            var reader = new LogFileReader(path);
            reader.ReadNew();
            File.WriteAllText(path, "new start of a longer log\nand more\n");
            var read = reader.ReadNew();
            Assert.True(read.Restarted);
            Assert.Equal(new[] { "new start of a longer log", "and more" }, read.Lines);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void A_line_without_an_end_is_broken_at_its_limit()
    {
        var path = Path.Combine(Path.GetTempPath(), "logviewer-" + Guid.NewGuid().ToString("N") + ".log");
        try
        {
            File.WriteAllText(path, new string('x', LogFileReader.MaxLineChars + 10));
            var read = new LogFileReader(path, 4L * LogFileReader.MaxLineChars).ReadNew();
            Assert.Equal(LogFileReader.MaxLineChars, read.Lines[0].Length);
            Assert.Equal(10, read.Lines[1].Length);
            Assert.True(read.EndsPartial);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void A_structured_record_is_read_once_its_line_is_complete()
    {
        var document = new LogDocument { FileName = "events.jsonl" };
        document.Load(new[] { "{\"time\":\"2026-12-18T08:00:00Z\",\"level\":\"info\",\"message\":\"One\"}", "{\"time\":\"2026-12-18T08:00:01Z\",\"le" }, lastIsPartial: true);
        Assert.Equal(LogFormat.Structured, document.Format);
        Assert.Single(document.Entries);
        document.Append(new[] { "{\"time\":\"2026-12-18T08:00:01Z\",\"level\":\"error\",\"message\":\"Two\"}" }, replaceLast: true);
        Assert.Equal(new[] { "One", "Two" }, document.Entries.Select(e => e.Message).ToArray());
    }

    [Fact]
    public void A_complete_last_record_without_a_line_break_is_shown_and_read_again_once_more_is_written()
    {
        var document = new LogDocument { FileName = "events.jsonl" };
        document.Load(new[] { "{\"time\":\"2026-12-18T08:00:00Z\",\"level\":\"info\",\"message\":\"One\"}", "{\"time\":\"2026-12-18T08:00:01Z\",\"level\":\"error\",\"message\":\"Two\"}" }, lastIsPartial: true);
        Assert.Equal(new[] { "One", "Two" }, document.Entries.Select(e => e.Message).ToArray());
        Assert.Contains("Two", document.Original(document.Entries[1]));
        var revision = document.Revision;
        var from = document.Append(new[] { "{\"time\":\"2026-12-18T08:00:01Z\",\"level\":\"error\",\"message\":\"Two\"}", "{\"time\":\"2026-12-18T08:00:02Z\",\"level\":\"info\",\"message\":\"Three\"}" }, replaceLast: true);
        Assert.Equal(new[] { "One", "Two", "Three" }, document.Entries.Select(e => e.Message).ToArray());
        Assert.True(document.Revision > revision);
        Assert.True(document.ChangedFrom(revision) <= from);
        Assert.Equal(document.Entries.Count, document.ChangedFrom(document.Revision));
    }

    [Fact]
    public void A_table_record_over_several_lines_keeps_its_first_and_last_line_for_the_proof()
    {
        var document = new LogDocument { FileName = "results.csv" };
        document.Load(new[] { "Time,Severity,Message", "2026-12-18 08:00:00,Error,\"first part", "second part\"", "2026-12-18 08:00:01,Info,next" });
        Assert.Equal(LogFormat.Structured, document.Format);
        var record = document.Entries[0];
        Assert.Equal(2, record.Line);
        Assert.Equal(3, record.EndLine);
        var original = document.Original(record);
        Assert.Contains("first part", original);
        Assert.Contains("second part", original);
    }

    [Fact]
    public void Following_a_structured_log_copies_the_entry_it_continues_so_a_search_reading_it_is_not_disturbed()
    {
        var document = new LogDocument { FileName = "CBS.log" };
        document.Load(new[] { "2026-12-18 08:00:00, Info                  CBS    Starting the check", "2026-12-18 08:00:01, Error                 CBS    The check failed" });
        Assert.Equal(LogFormat.Structured, document.Format);
        var last = document.Entries[document.Entries.Count - 1];
        document.Append(new[] { "the reason, on a line of its own" });
        Assert.Empty(last.Details);
        Assert.Single(document.Entries[document.Entries.Count - 1].Details);
    }

    [Fact]
    public void A_line_read_before_its_end_was_written_is_completed_by_the_next_read()
    {
        var document = new LogDocument();
        document.Load(new[] { "2026-12-18 08:00:00 One", "2026-12-18 08:00:01 Tw" });

        document.Append(new[] { "2026-12-18 08:00:01 Two failed", "2026-12-18 08:00:02 Three" }, replaceLast: true);

        Assert.Equal(new[] { "One", "Two failed", "Three" }, document.Entries.Select(e => e.Message).ToArray());
        Assert.Equal(LogKind.Error, document.Entries[1].Kind);
    }

    [Fact]
    public void The_reader_follows_a_file_that_another_program_keeps_writing()
    {
        var path = Path.Combine(Path.GetTempPath(), "logviewer-" + Guid.NewGuid().ToString("N") + ".log");
        try
        {
            using (var writer = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.ReadWrite))
            {
                void Write(string text)
                {
                    var bytes = Encoding.UTF8.GetBytes(text);
                    writer.Write(bytes, 0, bytes.Length);
                    writer.Flush();
                }
                Write("one\r\ntwo\r\nthr");
                var reader = new LogFileReader(path);

                // Opens while the writer still has it open; the line without its end is returned too.
                var first = reader.ReadNew();
                Assert.Equal(new[] { "one", "two", "thr" }, first.Lines);
                Assert.False(first.ReplacesLast);

                Write("ee\r\nfour\r\n");
                var second = reader.ReadNew();
                Assert.True(second.ReplacesLast);
                Assert.Equal(new[] { "three", "four" }, second.Lines);

                Assert.Empty(reader.ReadNew().Lines);
                Write("é and ü\n");
                Assert.Equal(new[] { "é and ü" }, reader.ReadNew().Lines);
            }

            // Emptied and written again, as a log that rolls over: read again from the start.
            File.WriteAllText(path, "new\n", new UTF8Encoding(false));
            var reader2 = new LogFileReader(path);
            reader2.ReadNew();
            File.WriteAllText(path, "", new UTF8Encoding(false));
            File.AppendAllText(path, "x\n");
            var again = reader2.ReadNew();
            Assert.True(again.Restarted);
            Assert.Equal(new[] { "x" }, again.Lines);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void The_reader_takes_the_encoding_from_the_byte_order_mark_and_the_system_code_page_for_text_that_is_no_utf8()
    {
        var path = Path.Combine(Path.GetTempPath(), "logviewer-" + Guid.NewGuid().ToString("N") + ".log");
        try
        {
            File.WriteAllText(path, "één\r\ntwee\r\n", new UnicodeEncoding(false, true));
            Assert.Equal(new[] { "één", "twee" }, new LogFileReader(path).ReadNew().Lines);

            File.WriteAllText(path, "één\n", new UTF8Encoding(true));
            Assert.Equal(new[] { "één" }, new LogFileReader(path).ReadNew().Lines);

            // 0xE9 alone is no UTF-8: the system's code page reads it.
            File.WriteAllBytes(path, new byte[] { 0x61, 0xE9, 0x0A });
            var reader = new LogFileReader(path);
            Assert.Single(reader.ReadNew().Lines);
            Assert.NotEqual("UTF-8", reader.Encoding.WebName.ToUpperInvariant());
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void A_large_file_is_read_from_its_end_without_the_line_it_starts_in()
    {
        var path = Path.Combine(Path.GetTempPath(), "logviewer-" + Guid.NewGuid().ToString("N") + ".log");
        try
        {
            var text = new StringBuilder();
            for (var i = 0; i < 1000; i++) { text.Append("line ").Append(i.ToString("D4", System.Globalization.CultureInfo.InvariantCulture)).Append('\n'); }
            File.WriteAllText(path, text.ToString(), new UTF8Encoding(false));
            var reader = new LogFileReader(path, maxRead: 1024 + 3);

            var read = reader.ReadNew();

            Assert.True(reader.StartedLate);
            Assert.Equal("line 0999", read.Lines.Last());
            // Every line returned is whole.
            Assert.All(read.Lines, l => Assert.Equal(9, l.Length));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void The_app_opens_the_log_viewer_alone_only_for_one_argument_that_is_a_file()
    {
        var path = Path.Combine(Path.GetTempPath(), "logviewer-" + Guid.NewGuid().ToString("N") + ".log");
        File.WriteAllText(path, "x");
        try
        {
            Assert.Equal(path, LogViewerStart.FileToOpen(new[] { "\"" + path + "\"" }));
            Assert.Null(LogViewerStart.FileToOpen(Array.Empty<string>()));
            Assert.Null(LogViewerStart.FileToOpen(new[] { path, "more" }));
            Assert.Null(LogViewerStart.FileToOpen(new[] { path + ".missing" }));
            Assert.Null(LogViewerStart.FileToOpen(new[] { "--something" }));

            // The shortcuts' argument starts the log viewer without a file; anything else starts the app.
            Assert.True(LogViewerStart.Requested(new[] { path }, out var file));
            Assert.Equal(path, file);
            Assert.True(LogViewerStart.Requested(new[] { LogViewerStart.Argument }, out file));
            Assert.Null(file);
            Assert.True(LogViewerStart.Requested(new[] { "/LOGVIEWER" }, out _));
            Assert.True(LogViewerStart.Requested(new[] { "-logviewer" }, out _));
            Assert.False(LogViewerStart.Requested(Array.Empty<string>(), out _));
            Assert.False(LogViewerStart.Requested(new[] { "/logviewer", "more" }, out _));
            Assert.False(LogViewerStart.Requested(new[] { "/hidden" }, out _));
            Assert.False(LogViewerStart.Requested(null, out _));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Only_log_files_are_offered_in_the_list_of_known_logs()
    {
        Assert.True(LogPlaces.IsLogName("AppWorkload.log"));
        Assert.True(LogPlaces.IsLogName("CcmExec.lo_"));
        Assert.False(LogPlaces.IsLogName("AppWorkload.logx"));
        Assert.False(LogPlaces.IsLogName("notes.txt"));
        Assert.Contains(LogPlaces.Known(), p => p.Name == LogPlaces.ImeName && p.Folder.EndsWith(Path.Combine("IntuneManagementExtension", "Logs"), StringComparison.OrdinalIgnoreCase));
    }
}

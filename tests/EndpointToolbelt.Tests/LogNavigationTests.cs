using System;
using System.Collections.Generic;
using EndpointToolbelt.App.Core;
using Xunit;

namespace EndpointToolbelt.Tests;

public class LogNavigationTests
{
    private static LogEntry E(int line, string date, string time, string zone = "") => new() { Line = line, Date = date, Time = time, Zone = zone };

    private static readonly List<LogEntry> Entries = new()
    {
        E(1, "12-18-2026", "09:00:00.1234567"),
        E(4, "12-18-2026", "09:15:04.5000000"),
        E(9, "12-19-2026", "08:00:00.0000000"),
    };

    [Fact]
    public void Go_to_a_line_a_time_or_a_date_and_time()
    {
        Assert.Equal(1, LogNavigation.GoTo(Entries, "3", out _));
        Assert.Equal(1, LogNavigation.GoTo(Entries, "09:10", out _));
        Assert.Equal(2, LogNavigation.GoTo(Entries, "2026-12-19 07:00:00", out _));
        Assert.Equal(-1, LogNavigation.GoTo(Entries, "99", out var none));
        Assert.StartsWith("No entry on or after line 99", none);
        Assert.Equal(-1, LogNavigation.GoTo(Entries, "soon", out var bad));
        Assert.Contains("not a line number", bad);
    }

    [Fact]
    public void An_entry_older_than_the_other_one_is_before_it_without_a_plus_and_a_minus()
    {
        Assert.Equal("+25 min 10 s after the entry above", LogNavigation.Since(TimeSpan.FromSeconds(1510), "the entry above"));
        Assert.Equal("25 min 10 s before the entry above", LogNavigation.Since(TimeSpan.FromSeconds(-1510), "the entry above"));
        Assert.Equal("+0 s after the bookmark", LogNavigation.Since(TimeSpan.Zero, "the bookmark"));
    }

    [Fact]
    public void Next_and_previous_wrap_around()
    {
        var set = new[] { 2, 5, 9 };
        Assert.Equal(5, LogNavigation.Next(set, 2, forward: true));
        Assert.Equal(2, LogNavigation.Next(set, 9, forward: true));
        Assert.Equal(9, LogNavigation.Next(set, 2, forward: false));
        Assert.Equal(-1, LogNavigation.Next(Array.Empty<int>(), 0, forward: true));
    }

    [Fact]
    public void Elapsed_time_is_given_only_within_one_clock()
    {
        Assert.Equal(TimeSpan.FromTicks(9_043_765_433), LogNavigation.Elapsed(Entries[0], Entries[1]));
        Assert.Equal(TimeSpan.FromHours(22) + TimeSpan.FromMinutes(44) + TimeSpan.FromSeconds(55.5), LogNavigation.Elapsed(Entries[1], Entries[2]));
        Assert.Null(LogNavigation.Elapsed(Entries[0], E(2, "12-18-2026", "09:00:01", "UTC")));
        Assert.Equal("15 min 4 s", LogNavigation.Words(TimeSpan.FromSeconds(904.4)));
    }
}

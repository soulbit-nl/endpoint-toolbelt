using EndpointToolbelt.App.Core;
using Xunit;

namespace EndpointToolbelt.Tests;

public class LogQueryTests
{
    private static LogEntry Entry(string message, LogKind kind = LogKind.Info, string component = "", int line = 0, params string[] details)
    {
        var entry = new LogEntry { Message = message, Kind = kind, Component = component, Line = line };
        entry.Details.AddRange(details);
        return entry;
    }

    [Theory]
    [InlineData("", true)]
    [InlineData("detection", true)]
    [InlineData("DETECTION failed", true)]
    [InlineData("failed detection", true)]
    [InlineData("detection timeout", false)]
    [InlineData("detection OR timeout", true)]
    [InlineData("timeout OR other", false)]
    [InlineData("detection -failed", false)]
    [InlineData("detection NOT failed", false)]
    [InlineData("detection -timeout", true)]
    [InlineData("\"detection failed\"", true)]
    [InlineData("\"failed detection\"", false)]
    [InlineData("-\"detection failed\"", false)]
    [InlineData("component:AppWorkload", true)]
    [InlineData("component:Agent", false)]
    [InlineData("type:error", true)]
    [InlineData("level:warn", false)]
    [InlineData("line:12", true)]
    [InlineData("line:1", false)]
    [InlineData("/detect\\w+ fail/", true)]
    [InlineData("-/0x[0-9a-f]{8}/", true)]
    [InlineData("-2016345060", true)]
    [InlineData("next line", true)]
    public void A_search_keeps_the_entries_it_describes(string search, bool kept)
    {
        var entry = Entry("App detection failed with -2016345060", LogKind.Error, "AppWorkload", 12, "next line");
        Assert.Equal(kept, LogQuery.Parse(search).Matches(entry));
    }

    [Fact]
    public void A_bad_pattern_is_named_and_searched_as_text()
    {
        var query = LogQuery.Parse("/[unclosed/");
        Assert.Contains("not a valid regular expression", query.Problem);
        Assert.True(query.Matches(Entry("this has /[unclosed/ in it")));
    }

    [Fact]
    public void Operators_alone_keep_everything()
    {
        Assert.True(LogQuery.Parse("OR AND").IsEmpty);
    }

    [Fact]
    public void A_search_is_bounded_in_length_words_and_pattern_size_and_says_so()
    {
        var many = LogQuery.Parse(string.Join(" ", System.Linq.Enumerable.Select(System.Linq.Enumerable.Range(0, LogQuery.MaxTerms + 5), i => "w" + i)));
        Assert.Contains("first " + LogQuery.MaxTerms + " words", many.Problem);
        var longText = LogQuery.Parse(new string('a', LogQuery.MaxLength + 10));
        Assert.Equal(LogQuery.MaxLength, longText.Text.Length);
        var pattern = LogQuery.Parse("/" + new string('a', LogQuery.MaxPatternLength + 1) + "/");
        Assert.Contains("searched as text", pattern.Problem);
        Assert.False(pattern.Begin().Stopped);
    }

    [Fact]
    public void Each_matching_job_has_its_own_budget_and_stop()
    {
        var slow = LogQuery.Parse("/(a+)+$/");
        var entry = Entry(new string('a', 40) + "!");
        var first = slow.Begin();
        Assert.False(first.Matches(entry));
        Assert.True(first.Stopped);
        Assert.Contains("incomplete", first.Problem);
        var second = slow.Begin();
        Assert.False(second.Stopped);
        Assert.True(second.Matches(Entry("aaa")));
    }

    [Fact]
    public void A_not_term_that_ran_out_of_time_is_no_match()
    {
        var pass = LogQuery.Parse("NOT /(a+)+$/").Begin();
        Assert.False(pass.Matches(Entry(new string('a', 40) + "!")));
        Assert.True(pass.Stopped);
        Assert.False(pass.Matches(Entry("b")));
    }
}

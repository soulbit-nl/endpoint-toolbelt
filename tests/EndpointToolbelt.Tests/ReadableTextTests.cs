using System;
using EndpointToolbelt.App.Core;
using Xunit;

namespace EndpointToolbelt.Tests;

/// <summary>A long detail text of a result card is shown one sentence per line, with its words unchanged.</summary>
public class ReadableTextTests
{
    [Fact]
    public void A_long_detail_is_one_sentence_per_line_with_the_same_words()
    {
        var text = "The detection script of Contoso Agent did not run. PowerShell refused it because it is not signed. "
            + "The device only runs signed scripts, so the app counts as not installed. Version 1.2.2. Sign the script, e.g. With the company certificate.";

        var shown = ReadableText.Sentences(text);

        var lines = shown.Split(new[] { Environment.NewLine }, StringSplitOptions.None);
        Assert.Equal(new[]
        {
            "The detection script of Contoso Agent did not run.",
            "PowerShell refused it because it is not signed.",
            "The device only runs signed scripts, so the app counts as not installed.",
            "Version 1.2.2.",
            "Sign the script, e.g. With the company certificate.",
        }, lines);
        Assert.Equal(text, string.Join(" ", lines));
    }

    [Theory]
    [InlineData("")]
    [InlineData("Short. Stays one line.")]
    [InlineData("A text that already has its own lines keeps them as they are, however long it is and however many sentences it has.\nSecond line. With more.")]
    public void A_short_text_or_one_with_its_own_lines_stays_as_it_is(string text)
    {
        Assert.Equal(text, ReadableText.Sentences(text));
    }
}

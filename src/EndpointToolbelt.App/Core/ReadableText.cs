using System;
using System.Text;

namespace EndpointToolbelt.App.Core;

/// <summary>
/// Lays out a long detail text of a result card for reading on screen: one sentence per line, so
/// the service desk and the user can follow it, instead of one block that wraps anywhere. The
/// words stay the same; Copy details and the logs keep the text as it was written.
/// </summary>
public static class ReadableText
{
    /// <summary>A text up to this length reads well as one block.</summary>
    public const int ShortText = 140;

    public static string Sentences(string text)
    {
        if (string.IsNullOrEmpty(text) || text.Length <= ShortText || text.IndexOf('\n') >= 0) { return text ?? ""; }
        var result = new StringBuilder(text.Length + 16);
        var start = 0;
        for (var i = 0; i < text.Length - 2; i++)
        {
            if (!EndsSentence(text, i)) { continue; }
            result.Append(text, start, i + 1 - start).Append(Environment.NewLine);
            start = i + 2;
        }
        result.Append(text, start, text.Length - start);
        return result.ToString();
    }

    /// <summary>
    /// A full stop, question or exclamation mark, a space and a capital letter, after a word of
    /// more than two letters: "e.g. Contoso" and "No. 5" are not sentence ends, and "1.2.2." is
    /// not split inside.
    /// </summary>
    private static bool EndsSentence(string text, int i)
    {
        if (text[i] is not ('.' or '?' or '!') || text[i + 1] != ' ' || !char.IsUpper(text[i + 2])) { return false; }
        var word = 0;
        for (var j = i - 1; j >= 0 && char.IsLetterOrDigit(text[j]); j--) { word++; }
        return word > 2 || (word > 0 && i > 0 && char.IsDigit(text[i - 1]));
    }
}

using System;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace EndpointToolbelt.App.Core;

/// <summary>
/// The publisher's logo in the exported pages: the word with Bit on the t, happy eyes, his grey block
/// as the dot on the i and "SOFTWARE" under the word. The two logo files (one for a light ground, one
/// for a dark ground) are carried in the app unchanged and written into the page as inline SVG, because
/// the page loads nothing. The page shows the one that suits its colours; on paper the light-ground one.
/// The files are drawn shapes only, so the logo stands still.
/// </summary>
internal static class PublisherMark
{
    /// <summary>The logo file for a light ground.</summary>
    internal const string OnLightFile = "soulbit-logo.svg";

    /// <summary>The logo file for a dark ground.</summary>
    internal const string OnDarkFile = "soulbit-logo-light.svg";

    private const string FileStart = "<svg xmlns=\"http://www.w3.org/2000/svg\" ";

    /// <summary>A logo file as the app carries it, byte for byte.</summary>
    internal static byte[] FileBytes(string file)
    {
        using var stream = typeof(PublisherMark).Assembly.GetManifestResourceStream("EndpointToolbelt.App.Assets.SoulBit." + file)
            ?? throw new InvalidOperationException("The logo file " + file + " is missing from the app.");
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return copy.ToArray();
    }

    private static readonly string OnLight = Load(OnLightFile);
    private static readonly string OnDark = Load(OnDarkFile);

    /// <summary>A logo file as text, checked to be the drawing the page expects: one svg element that starts as the files do.</summary>
    private static string Load(string file)
    {
        var svg = Encoding.UTF8.GetString(FileBytes(file)).Trim();
        if (!svg.StartsWith(FileStart, StringComparison.Ordinal) || !svg.EndsWith("</svg>", StringComparison.Ordinal))
        {
            throw new InvalidOperationException("The logo file " + file + " is not the expected drawing.");
        }
        return svg;
    }

    /// <summary>
    /// Which of the two logos shows: the light-ground one, unless the browser uses dark colours; printed,
    /// always the light-ground one, as the page takes the light colours on paper.
    /// </summary>
    internal const string Style =
        ".mark{display:inline-block;line-height:0;vertical-align:middle}.mark svg{display:block;width:auto}"
        + ".mark .on-dark{display:none}"
        + "@media (prefers-color-scheme:dark){.mark .on-light{display:none}.mark .on-dark{display:block}}"
        + "@media print{.mark .on-light{display:block}.mark .on-dark{display:none}}";

    /// <summary>
    /// The logo at the given height in pixels: both files, each with its own class, drawn as the file
    /// draws it. The files name the publisher for a screen reader; the hidden one is not read.
    /// </summary>
    internal static string Html(int height) =>
        "<span class=\"mark\">" + Inline(OnLight, "on-light", height) + Inline(OnDark, "on-dark", height) + "</span>";

    /// <summary>The file's own svg element with a class and a height: the size the file states gives way to the height, the drawing is kept whole.</summary>
    private static string Inline(string svg, string cssClass, int height)
    {
        var end = svg.IndexOf('>');
        var attributes = Regex.Replace(svg.Substring(FileStart.Length, end - FileStart.Length), " ?\\b(width|height)=\"[^\"]*\"", "",
            RegexOptions.None, TimeSpan.FromSeconds(1)).Trim();
        return "<svg class=\"" + cssClass + "\" " + attributes + " height=\"" + height + "\" focusable=\"false\"" + svg.Substring(end);
    }
}

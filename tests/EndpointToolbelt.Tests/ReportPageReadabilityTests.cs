using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using EndpointToolbelt.App.Core;
using Xunit;

namespace EndpointToolbelt.Tests;

/// <summary>
/// The exported pages stay readable in light and dark: every text colour holds 4.5:1 against the
/// surfaces it sits on, computed from the page's own colour variables, and the tabs stay in view
/// and look like buttons.
/// </summary>
public class ReportPageReadabilityTests
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(2);

    private static string DevicePage() => HtmlReport.Build(new DeviceFacts { ComputerName = "PC1", User = "user01@contoso.example" }, null,
        new List<HealthResult> { new() { Name = "Clock", Status = HealthStatus.Pass, Detail = "ok" } }, Array.Empty<string>(),
        new DateTimeOffset(2026, 11, 19, 16, 20, 38, TimeSpan.Zero), "1.2.3", null, TimeZoneInfo.Utc);

    public static IEnumerable<object[]> Pages() => new[] { new object[] { "device" }, new object[] { "disk" } };

    private static string Page(string which) => which == "device" ? DevicePage() : DiskScanTests.SamplePage();

    private static string Style(string page) =>
        Regex.Match(page, "<style>(.*?)</style>", RegexOptions.Singleline, Limit).Groups[1].Value;

    /// <summary>The colour variables of one scheme, later blocks overriding earlier ones as in the browser.</summary>
    private static Dictionary<string, string> Colours(string style, bool dark)
    {
        var colours = new Dictionary<string, string>(StringComparer.Ordinal);
        var blocks = dark
            ? Regex.Matches(style, @"@media \(prefers-color-scheme:dark\)\{:root\{([^}]*)\}\}", RegexOptions.None, Limit).Cast<Match>()
            : Regex.Matches(style, @"(?<!\{):root\{([^}]*)\}", RegexOptions.None, Limit).Cast<Match>();
        if (dark)
        {
            // The dark scheme starts from the light values and replaces what it names.
            foreach (var pair in Colours(style, dark: false)) { colours[pair.Key] = pair.Value; }
        }
        foreach (Match block in blocks)
        {
            foreach (Match v in Regex.Matches(block.Groups[1].Value, @"--([a-z0-9-]+):(#[0-9a-f]{6})", RegexOptions.None, Limit)) { colours[v.Groups[1].Value] = v.Groups[2].Value; }
        }
        return colours;
    }

    private static double Luminance(string hex)
    {
        double Channel(int at)
        {
            var c = int.Parse(hex.Substring(at, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture) / 255.0;
            return c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Channel(1) + 0.7152 * Channel(3) + 0.0722 * Channel(5);
    }

    internal static double Contrast(string a, string b)
    {
        var (x, y) = (Luminance(a), Luminance(b));
        return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
    }

    [Fact]
    public void The_contrast_is_computed_as_the_accessibility_guideline_does()
    {
        Assert.Equal(21.0, Contrast("#000000", "#ffffff"), 2);
        Assert.Equal(1.0, Contrast("#777777", "#777777"), 2);
        Assert.Equal(4.48, Contrast("#777777", "#ffffff"), 2);
    }

    [Theory]
    [MemberData(nameof(Pages))]
    public void Every_text_colour_holds_4_5_to_1_on_its_surfaces_in_light_and_dark(string which)
    {
        var style = Style(Page(which));
        var low = new List<string>();
        foreach (var dark in new[] { false, true })
        {
            var c = Colours(style, dark);
            void Check(string fore, string back)
            {
                var ratio = Contrast(c[fore], c[back]);
                if (ratio < 4.5) { low.Add((dark ? "dark " : "light ") + fore + " on " + back + ": " + ratio.ToString("0.00", CultureInfo.InvariantCulture)); }
            }
            // Text, quiet text, links and the status words on the page, the cards and the table heads.
            foreach (var fore in new[] { "text", "muted", "link", "warn", "ok", "bad", "info" })
            {
                foreach (var back in new[] { "page", "card", "head" }) { Check(fore, back); }
            }
            // The name on a tab, at rest and under the pointer.
            Check("text", "tab");
            Check("text", "tab-hover");
            // The status pills and the scan coverage box, on their soft colours.
            foreach (var tone in new[] { "warn", "ok", "bad", "info" })
            {
                foreach (var fore in new[] { tone, "text", "muted", "link" }) { Check(fore, tone + "-soft"); }
            }
            // The quiet and plain text of a pill without a status, on the bar colour.
            Check("muted", "bar");
            Check("text", "bar");
            // The side bar.
            Check("side-text", "side");
            Check("side-muted", "side");
            Check("side-text", "side-hover");
            // The publisher's logo in the panel about the page keeps the colours of its file for this ground: the word, the grey
            // block and "SOFTWARE" are a graphic (3:1) on the panel and the page. Bit keeps the logo's own orange, with his eyes in
            // dark grey on it.
            if (Contrast("#2f2f2f", "#ff914d") < 3) { low.Add((dark ? "dark " : "light ") + "Bit's eyes"); }
            foreach (var part in dark ? new[] { "#d6d6d6", "#a6a6a6", "#a9a9a9" } : new[] { "#545454", "#4e4e4e", "#6b6b6b" })
            {
                if (Contrast(part, c["card"]) < 3 || Contrast(part, c["page"]) < 3) { low.Add((dark ? "dark " : "light ") + "logo " + part); }
            }
            if (c.ContainsKey("map-text"))
            {
                // The names on the map, on each folder colour.
                for (var i = 0; i <= 6; i++) { Check("map-text", "c" + i.ToString(CultureInfo.InvariantCulture)); }
            }
        }
        Assert.Empty(low);
        // Those are the colours of the two logo files, and each scheme shows the file for its ground (on paper the light one).
        var onLight = System.Text.Encoding.UTF8.GetString(PublisherMark.FileBytes(PublisherMark.OnLightFile));
        var onDark = System.Text.Encoding.UTF8.GetString(PublisherMark.FileBytes(PublisherMark.OnDarkFile));
        foreach (var fill in new[] { "#545454", "#4e4e4e", "#6b6b6b", "#ff914d", "#2f2f2f" }) { Assert.Contains("\"" + fill + "\"", onLight); }
        foreach (var fill in new[] { "#d6d6d6", "#a6a6a6", "#a9a9a9", "#ff914d", "#2f2f2f" }) { Assert.Contains("\"" + fill + "\"", onDark); }
        Assert.Contains("@media (prefers-color-scheme:dark){.mark .on-light{display:none}.mark .on-dark{display:block}}", style);
        Assert.Contains("@media print{.mark .on-light{display:block}.mark .on-dark{display:none}}", style);
        // The open tab: near-black on orange.
        Assert.True(Contrast("#1a1a1a", Colours(style, dark: false)["accent"]) >= 4.5);
        Assert.True(Contrast("#1a1a1a", Colours(style, dark: true)["accent"]) >= 4.5);
    }

    [Fact]
    public void The_map_names_take_a_colour_that_suits_the_folder_colours_of_each_scheme()
    {
        var style = Style(DiskScanTests.SamplePage());
        Assert.Equal("#ffffff", Colours(style, dark: false)["map-text"]);
        Assert.Equal("#1a1a1a", Colours(style, dark: true)["map-text"]);
        Assert.Contains(".map text{fill:var(--map-text);", style);
        // A nested block is not faded: faded, its name would lose contrast.
        Assert.DoesNotContain("opacity:.82", style);
    }

    [Theory]
    [MemberData(nameof(Pages))]
    public void Printed_the_page_takes_the_light_status_colours(string which)
    {
        var style = Style(Page(which));
        var light = Colours(style, dark: false);
        var print = Regex.Match(style, @"@media print\{:root\{color-scheme:light;([^}]*)\}\}", RegexOptions.None, Limit).Groups[1].Value;
        foreach (var name in new[] { "text", "muted", "link", "warn", "ok", "bad", "info" })
        {
            Assert.Contains("--" + name + ":" + light[name] + ";", print + ";");
        }
    }

    [Theory]
    [MemberData(nameof(Pages))]
    public void The_tabs_stay_in_view_and_look_like_buttons(string which)
    {
        var style = Style(Page(which));
        // The row of tabs stays at the top of the window while its panel scrolls.
        Assert.Contains(".tabs{display:flex;flex-wrap:wrap;align-items:flex-end;gap:2px;margin:28px 0 0;border-bottom:3px solid var(--accent);position:sticky;top:0;z-index:2;background:var(--page)}", style);
        // Every place a link jumps to, and every element keyboard focus scrolls to, stops below the tabs, also when a narrow
        // window wraps them on two or three rows; no element sets a distance of its own.
        Assert.Contains("html{scroll-padding-top:var(--jump)}", style);
        Assert.Contains("--jump:60px", style);
        Assert.Contains("@media (max-width:640px){:root{--jump:104px}}@media (max-width:420px){:root{--jump:148px}}", style);
        Assert.DoesNotContain("scroll-margin", style);
        // The tabs share a block with the panels only (the panel about the page is the last of them), so they scroll away with the last panel.
        var page = Page(which);
        Assert.Contains("<div class=\"views\"><nav class=\"tabs\" aria-label=\"Views\">", page);
        Assert.Contains("</section>\r\n</div></div>\r\n</main>", page);
        // A tab is a framed button in a colour of its own, not the colour of the panel below it.
        Assert.Contains(".tabs a{display:block;padding:8px 18px;line-height:21px;color:var(--text);text-decoration:none;font-weight:600;white-space:nowrap;background:var(--tab);border:1px solid var(--line);border-bottom:none}", style);
        Assert.Contains(".tabs a:hover{background:var(--tab-hover)}", style);
        // The open tab is orange to its edge.
        Assert.Contains("{background:var(--accent);border-color:var(--accent);color:#1a1a1a}", style);
        // Keyboard focus is visible on every link, tab and folded block.
        Assert.Contains("a:focus-visible,summary:focus-visible{outline:2px solid var(--link);outline-offset:2px}", style);
        Assert.Contains(".tabs a:focus-visible{outline-color:currentColor;outline-offset:-4px}", style);
        Assert.Contains("aside a:focus-visible{outline:2px solid var(--accent);outline-offset:-2px}", style);
    }

    [Fact]
    public void The_focus_ring_stands_out_on_every_surface()
    {
        var style = Style(DevicePage());
        foreach (var dark in new[] { false, true })
        {
            var c = Colours(style, dark);
            foreach (var back in new[] { "page", "card", "head", "tab" }) { Assert.True(Contrast(c["link"], c[back]) >= 3, back); }
            Assert.True(Contrast(c["accent"], c["side"]) >= 3);
        }
    }

    [Fact]
    public void The_folder_tree_head_drops_its_share_column_with_the_rows_in_a_narrow_window()
    {
        var page = DiskScanTests.SamplePage();
        Assert.Contains("<div class=\"row head\"><span>Folder</span><span class=\"n\">Size</span><span class=\"sh\">Share</span><span class=\"n\">Files</span></div>", page);
        Assert.Contains("@media (max-width:900px){.row{grid-template-columns:minmax(0,1fr) 80px 70px}.row .sh{display:none}}", page);
        // The bars take their layout from the styles only, so the narrow rule can hide them.
        Assert.DoesNotContain("class=\"sh\" style=", page);
        Assert.Contains(".sh{display:flex;align-items:center;gap:8px}", page);
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using EndpointToolbelt.App.Core;
using Xunit;

namespace EndpointToolbelt.Tests;

/// <summary>
/// The frame both exported pages share: the side bar with the logo and, at its foot, the About link
/// and the version; the title block; the panel about the page with the publisher's mark, its licence
/// and trademarks; and the logos' movement, all without script, pictures or anything loaded from
/// elsewhere.
/// </summary>
public class ReportPageTests
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(2);

    private static string DevicePage() => HtmlReport.Build(new DeviceFacts { ComputerName = "PC1", User = "user01@contoso.example" }, null,
        new List<HealthResult> { new() { Name = "Clock", Status = HealthStatus.Pass, Detail = "ok" } }, Array.Empty<string>(),
        new DateTimeOffset(2026, 11, 19, 16, 20, 38, TimeSpan.Zero), "1.2.3", null, TimeZoneInfo.Utc);

    public static IEnumerable<object[]> Pages() => new[] { new object[] { "device" }, new object[] { "disk" } };

    private static string Page(string which) => which == "device" ? DevicePage() : DiskScanTests.SamplePage();

    private static string Style(string page) => Regex.Match(page, "<style>(.*?)</style>", RegexOptions.Singleline, Limit).Groups[1].Value;

    private static string Normalized(string svg) => Regex.Replace(svg.Trim(), @">\s+<", "><", RegexOptions.None, Limit);

    [Fact]
    public void The_logo_is_the_app_logo_file()
    {
        var file = File.ReadAllText(Path.Combine(EngineHarness.RepositoryRoot(), "src", "EndpointToolbelt.App", "Assets", "EndpointToolbelt.svg"));
        var inner = Regex.Match(file, "<svg[^>]*>(.*)</svg>", RegexOptions.Singleline, Limit).Groups[1].Value;
        Assert.Equal(ReportPage.LogoShapes, Normalized(inner));
        Assert.Contains("viewBox=\"0 0 256 256\"", file);
    }

    [Fact]
    public void The_licence_text_is_that_of_the_licence_file()
    {
        var license = File.ReadAllText(Path.Combine(EngineHarness.RepositoryRoot(), "LICENSE")).Replace("\r\n", "\n");
        Assert.Contains("\nCopyright (c) 2026 SoulBit Software B.V.\n", license);
        Assert.Contains(ReportPage.CopyrightLine + "\n", license);
        // The same holder in the About dialog, the assemblies' copyright and the repository's own notice.
        Assert.Contains(Environment.NewLine + ProductInfo.Copyright + Environment.NewLine, EndpointToolbelt.App.Ui.MainWindow.AboutBody("1.2.3"));
        Assert.Contains("<Copyright>" + ProductInfo.Copyright + "</Copyright>", File.ReadAllText(Path.Combine(EngineHarness.RepositoryRoot(), "Directory.Build.props")));
        Assert.Contains("[MIT](LICENSE) - " + ProductInfo.Copyright + "\n", File.ReadAllText(Path.Combine(EngineHarness.RepositoryRoot(), "README.md")).Replace("\r\n", "\n"));
        Assert.Contains("\n" + ReportPage.LicenseTerms, license);
        Assert.StartsWith("MIT License\n", license);
    }

    [Theory]
    [MemberData(nameof(Pages))]
    public void Both_pages_have_the_frame_with_logo_mark_and_licences(string which)
    {
        var page = Page(which);
        // The side bar: the moving logo, the name and the kind of page.
        var kind = which == "device" ? "Device report" : "Disk space report";
        Assert.Contains("<aside aria-label=\"Contents\"><p class=\"brand\">" + ReportPage.Logo(40, live: true) + "<span>Endpoint Toolbelt<span class=\"kind\">" + kind + "</span></span></p><nav aria-label=\"Sections\">", page);
        Assert.Contains("<header class=\"top\"><p class=\"eyebrow\">Endpoint Toolbelt</p><h1>" + kind + "</h1>", page);
        // The stripe under the title, once: there is no footer.
        Assert.Single(Regex.Matches(page, "<div class=\"stripe\" aria-hidden=\"true\">", RegexOptions.None, Limit).Cast<Match>());
        Assert.DoesNotContain("<footer", page);
        Assert.DoesNotContain("footer", Style(page));
        Assert.DoesNotContain("class=\"links\"", page);
        Assert.DoesNotContain(ProductInfo.NameWithPublisher, page);
        // The panel about the page: what made it, copyright, the licence folded with its full text, the third-party note and the trademarks.
        // It opens with the product's name and the publisher's mark ("Endpoint Toolbelt by" and the logo), then what made the page.
        Assert.Contains("<section class=\"panel about\" id=\"about\">\r\n<h2>About this page</h2>\r\n<p class=\"by\"><b>Endpoint Toolbelt</b> by " + PublisherMark.Html(30, live: true) + "</p>\r\n"
            + "<p>Made by Endpoint Toolbelt 1.2.3. " + ProductInfo.Description + ".</p>", page);
        Assert.Contains("<p>The page is one file: it runs no script and loads nothing from elsewhere.</p>", page);
        Assert.Contains("<h3 id=\"licences\">Licences and trademarks</h3>\r\n<p>Copyright (c) 2026 SoulBit Software B.V.</p>\r\n<p>Licensed under the MIT License.</p>", page);
        Assert.Contains("<details><summary>MIT License</summary><div class=\"license\">Copyright (c) 2026 SoulBit Software B.V.&#10;&#10;Permission is hereby granted", page);
        Assert.Contains("SOFTWARE.</div></details>", page);
        Assert.Contains("<p>No third-party components are distributed with Endpoint Toolbelt.</p>", page);
        Assert.Contains("is not affiliated with or endorsed by Microsoft. " + ProductInfo.TrademarkNotice + "</p>", page);
        Assert.Contains("<p>" + ProductInfo.PublisherTrademarkNotice + "</p>\r\n</section>", page);
        // It is the last panel, inside the block of panels, and nothing follows it in the main part.
        var about = page.IndexOf("<section class=\"panel about\" id=\"about\">", StringComparison.Ordinal);
        Assert.True(page.IndexOf("<div class=\"panels\">", StringComparison.Ordinal) < about);
        Assert.Equal(about, page.LastIndexOf("<section class=\"panel", StringComparison.Ordinal));
        Assert.Contains("</section>\r\n</div></div>\r\n</main>\r\n</div>\r\n</div>\r\n</body>", page);
    }

    [Fact]
    public void The_publisher_trademark_sentence_comes_from_the_product_names()
    {
        // The exact wording is held here once; the other assertions use the constants.
        Assert.Equal(ProductInfo.Publisher + " Software B.V.", ProductInfo.PublisherCompany);
        Assert.Equal("The SoulBit name and logo are trademarks of SoulBit Software B.V. and are not covered by the MIT License.", ProductInfo.PublisherTrademarkNotice);
        Assert.Contains(ProductInfo.PublisherTrademarkNotice, EndpointToolbelt.App.Ui.MainWindow.AboutBody("1.2.3"));
        // The repository's own notice says it too, under its own heading next to the licence.
        var readme = File.ReadAllText(Path.Combine(EngineHarness.RepositoryRoot(), "README.md")).Replace("\r\n", "\n");
        Assert.Contains("## Trademarks\n\n" + ProductInfo.PublisherTrademarkNotice + "\n", readme);
    }

    [Theory]
    [MemberData(nameof(Pages))]
    public void The_side_bar_ends_with_the_About_link_and_the_version_and_the_mark_opens_the_About_panel(string which)
    {
        var page = Page(which);
        var aside = page.Substring(page.IndexOf("<aside", StringComparison.Ordinal));
        aside = aside.Substring(0, aside.IndexOf("</aside>", StringComparison.Ordinal));
        // The product's name is at the top of the side bar already: its foot holds only the About link and the version.
        Assert.EndsWith("</ul></nav>\r\n<div class=\"made\"><a href=\"#about\">About</a><p class=\"ver\">Version 1.2.3</p></div>", aside);
        Assert.DoesNotContain("bit-logo", aside);
        Assert.DoesNotContain(" by", aside);
        // The publisher's mark is once on the page, in the panel about the page.
        Assert.Single(Regex.Matches(page, "<svg class=\"bit-logo", RegexOptions.None, Limit).Cast<Match>());
        var about = page.Substring(page.IndexOf("<section class=\"panel about\"", StringComparison.Ordinal));
        Assert.Contains("<p class=\"by\"><b>Endpoint Toolbelt</b> by <span class=\"mark\"><svg class=\"bit-logo live\"", about);
        // The mark names the publisher for a screen reader; it is the wordmark, Bit and the square, and links nowhere.
        var mark = PublisherMark.Html(30, live: true);
        Assert.StartsWith("<span class=\"mark\"><svg class=\"bit-logo live\" viewBox=\"37 39.5 338.5 95.7\" height=\"30\" role=\"img\" aria-label=\"SoulBit Software\" focusable=\"false\">", mark);
        Assert.Contains("<path class=\"bit-wm\" fill-rule=\"evenodd\" d=\"M66.92 134.67C", mark);
        Assert.Contains("<rect x=\"16\" y=\"36\" width=\"88\" height=\"74\" rx=\"18\" fill=\"#ff914d\"/>", mark);
        Assert.Contains("<g class=\"bit-hop\"><rect class=\"bit-grey\" x=\"-9\" y=\"-9\" width=\"18\" height=\"18\" rx=\"3.6\"/>", mark);
        // Under the word, "Software" in small spaced capitals, right-aligned, in the quiet text colour; part of the picture's name, so hidden from a screen reader.
        Assert.EndsWith("</svg><span class=\"software\" aria-hidden=\"true\">Software</span></span>", mark);
        Assert.Contains(".mark .software{position:absolute;right:.15em;top:calc(100% + 3px);font-size:10px;font-weight:600;line-height:1;letter-spacing:.2em;margin-right:-.2em;text-transform:uppercase;color:var(--muted);", Style(page));
        // Not a link and not a stop for the keyboard: the mark only plays again under the pointer.
        Assert.DoesNotContain("href", mark);
        Assert.DoesNotContain("tabindex", mark);
        // At the foot in a wide window; in a narrow one the side bar stands above the page and the block follows the section links, so it stays reachable.
        var style = Style(page);
        Assert.Contains("height:100vh;overflow-y:auto;display:flex;flex-direction:column}", style);
        Assert.Contains("aside .made{margin-top:auto;", style);
        Assert.Contains("@media (max-width:900px){.layout{grid-template-columns:1fr}aside{position:static;height:auto}aside .made{margin-top:0}", style);
        // On paper the side bar is left out; the panel about the page carries the version there.
        Assert.Contains("@media print{aside,.tabs{display:none}", style);
    }

    [Theory]
    [MemberData(nameof(Pages))]
    public void The_About_panel_opens_only_from_its_link_and_then_no_tab_is_open(string which)
    {
        var page = Page(which);
        var style = Style(page);
        // A panel shows only when a link points to it (or into it); the first panel shows when none does.
        Assert.Contains(".panel{display:none;", style);
        Assert.Contains(".panel:target,.panel:has(:target),.panels:not(:has(:target))>#", style);
        Assert.DoesNotContain("#about{", style);
        // No tab of its own.
        var tabs = page.Substring(page.IndexOf("<nav class=\"tabs\"", StringComparison.Ordinal));
        tabs = tabs.Substring(0, tabs.IndexOf("</nav>", StringComparison.Ordinal));
        Assert.DoesNotContain("#about", tabs);
        // The first tab is drawn open only while no place in the panels is the target; the panel about the page is one of
        // the panels, so while it is open the first tab is not, and every other tab is drawn open only for its own panel.
        var first = which == "device" ? "health" : "folders";
        Assert.Contains("main:not(:has(.panels :target)) .tabs a[href='#" + first + "']", style);
        Assert.DoesNotContain(":has(#about", style);
        // On paper every panel shows, this one last, with its folded licence open.
        Assert.Contains(".panel{display:block!important;", style);
        Assert.Contains(".about details>*{display:revert}", style);
        Assert.Contains("@media print{.about details::details-content{content-visibility:visible;display:block}}", style);
    }

    [Theory]
    [MemberData(nameof(Pages))]
    public void The_logo_moves_in_styles_only_and_stands_still_for_reduced_motion_and_print(string which)
    {
        var page = Page(which);
        Assert.Contains(ReportPage.LogoMotion, page);
        Assert.Contains("@keyframes logo-breathe", page);
        Assert.Contains("@keyframes logo-float", page);
        Assert.Contains("@keyframes logo-hop", page);
        Assert.Contains("@media (prefers-reduced-motion:reduce){.logo,.logo *{animation:none!important}}", page);
        Assert.Contains("@media print{.logo,.logo *{animation:none!important}}", page);
        Assert.Contains("@media print{aside,.tabs{display:none}", page);
        // Printed, the light colours, also when the screen is dark.
        Assert.Contains("@media print{:root{color-scheme:light;--text:#2f2f2f;", page);
        // The moving part is the logo's orange dot.
        Assert.Contains("fill=\"#FF914D\"", ReportPage.LogoShapes);
        Assert.Contains(".logo.live [fill='#FF914D']{animation:", page);
        // The publisher's mark plays its story; never under reduced motion or on paper.
        Assert.Contains(PublisherMark.Style, page);
        Assert.Contains("@media (prefers-reduced-motion:reduce){.bit-logo,.bit-logo *{animation:none!important}}", page);
        Assert.Contains("@media print{.bit-logo,.bit-logo *{animation:none!important}}", page);
    }

    [Fact]
    public void The_mark_plays_one_story_of_twenty_seconds_once_and_again_under_the_pointer_and_ends_at_rest()
    {
        var style = PublisherMark.Style;
        var parts = PublisherMark.Story.Select(s => s.Part).ToList();
        // The whole story: the thinking squares, the hop, the question mark, the check mark, the smile, the wink, the content end.
        Assert.Equal(new[] { "hop", "body", "eyes", "look", "blink", "wink", "happy", "smile", "think1", "think2", "think3", "ask", "done" }, parts);
        foreach (var (part, easing, frames) in PublisherMark.Story)
        {
            // Two identical sets of keyframes: the first play, and the play under the pointer.
            Assert.Contains("@keyframes bit-" + part + "{" + frames + "}", style);
            Assert.Contains("@keyframes bit-" + part + "-again{" + frames + "}", style);
            // Once, not over and over: played when the mark is shown, held at its end.
            var once = "bit-" + part + " 20s " + easing + " both";
            Assert.Contains(".bit-logo.live .bit-" + part + "{animation:" + once + "}", style);
            // The pointer adds the second play, which starts from the beginning; the first stays in the list, so leaving the mark does not start it again.
            Assert.Contains(".mark:hover .bit-logo.live .bit-" + part + "{animation:" + once + ",bit-" + part + "-again 20s " + easing + " both}", style);
            Assert.StartsWith("0%", frames);
            Assert.Contains("100%{", frames);
        }
        Assert.DoesNotContain("infinite", style);
        // Every movement of the mark is behind the "live" class.
        var moving = Regex.Matches(style, @"([^{}]*)\{animation:bit-", RegexOptions.None, Limit).Cast<Match>().ToList();
        Assert.Equal(2 * parts.Count, moving.Count);
        Assert.All(moving, m => Assert.Contains(".bit-logo.live .bit-", m.Groups[1].Value));

        // The story ends where the mark rests: the square on the i, Bit content and smiling, nothing else showing.
        string Frames(string part) => PublisherMark.Story.Single(s => s.Part == part).Frames;
        const string Dot = "transform:translate(325px,52px) rotate(0deg) scale(1.15)";
        Assert.Contains(".bit-logo .bit-hop{" + Dot + "}", style);
        Assert.StartsWith("0%,16%{" + Dot + "}", Frames("hop"));
        Assert.EndsWith("71%,100%{" + Dot + "}", Frames("hop"));
        Assert.Contains(".bit-logo .bit-eyes,.bit-logo .bit-wink,.bit-logo .bit-think,.bit-logo .bit-ask,.bit-logo .bit-done{opacity:0}", style);
        foreach (var hidden in new[] { "eyes", "wink", "think1", "think2", "think3", "ask", "done" }) { Assert.Matches(@"100%\{opacity:0[;}]", Frames(hidden).Substring(Frames(hidden).LastIndexOf("100%", StringComparison.Ordinal))); }
        foreach (var shown in new[] { "happy", "smile" }) { Assert.EndsWith("100%{opacity:1}", Frames(shown)); }
        // The square carries the question mark (22 to 34 %) and then the check mark (36 to 46 %); it sits on Bit from 20 to 65 %.
        Assert.Equal("0%,21.9%{opacity:0}22%,33.9%{opacity:1}34%,100%{opacity:0}", Frames("ask"));
        Assert.Equal("0%,35.9%{opacity:0}36%,45.9%{opacity:1}46%,100%{opacity:0}", Frames("done"));
        Assert.Contains("20%,46%{transform:translate(363px,-27px)", Frames("hop"));
        Assert.Contains("56%,65%{transform:translate(363px,-27px)", Frames("hop"));
        // The faces Bit's story needs, the thinking squares and the symbols are in the drawing.
        foreach (var part in new[] { "bit-eyes", "bit-wink", "bit-happy", "bit-smile", "bit-think1", "bit-think2", "bit-think3", "bit-ask", "bit-done" }) { Assert.Contains(part + "\"", PublisherMark.Bit); }
    }

    [Theory]
    [MemberData(nameof(Pages))]
    public void The_mark_rests_when_printed_or_with_reduced_motion_because_no_rule_outside_live_moves_it(string which)
    {
        var style = Style(Page(which));
        // Everything that moves the mark sits behind the "live" class, and both stops override every one of them.
        Assert.DoesNotMatch(@"(?<!live )\.bit-[a-z0-9]+\{animation:", Regex.Replace(style, @"\.bit-logo,\.bit-logo \*\{animation:none!important\}", "", RegexOptions.None, Limit));
        Assert.Contains("@media (prefers-reduced-motion:reduce){.bit-logo,.bit-logo *{animation:none!important}}", style);
        Assert.Contains("@media print{.bit-logo,.bit-logo *{animation:none!important}}", style);
    }

    [Theory]
    [MemberData(nameof(Pages))]
    public void Both_pages_run_nothing_load_nothing_and_link_only_inside(string which)
    {
        var page = Page(which);
        foreach (var never in new[] { "<script", "<img", "<link", "<iframe", "url(", "@import", "javascript:", "https://", "data:" })
        {
            Assert.DoesNotContain(never, page, StringComparison.OrdinalIgnoreCase);
        }
        var body = page.Substring(page.IndexOf("<body>", StringComparison.Ordinal));
        var hrefs = Regex.Matches(body, "href=\"([^\"]*)\"", RegexOptions.None, Limit).Cast<Match>().Select(m => m.Groups[1].Value).ToList();
        Assert.NotEmpty(hrefs);
        Assert.All(hrefs, h => Assert.StartsWith("#", h));
        // Every link points to a place on the page.
        Assert.All(hrefs.Distinct(), h => Assert.Contains("id=\"" + h.Substring(1) + "\"", page));
    }

    [Theory]
    [MemberData(nameof(Pages))]
    public void The_page_carries_no_notice_bar(string which)
    {
        var page = Page(which);
        Assert.DoesNotContain("only to your IT support", page, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("For IT support. This page names", page);
        Assert.DoesNotContain("This page names folders and files", page);
        // The title block holds one line below the title.
        var header = page.Substring(page.IndexOf("<header class=\"top\">", StringComparison.Ordinal));
        header = header.Substring(0, header.IndexOf("</header>", StringComparison.Ordinal));
        Assert.Single(Regex.Matches(header, "<p class=\"sub\">", RegexOptions.None, Limit).Cast<Match>());
    }
}

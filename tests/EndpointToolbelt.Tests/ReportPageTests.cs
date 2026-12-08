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
        Assert.Contains("<section class=\"panel about\" id=\"about\">\r\n<h2>About this page</h2>\r\n<p class=\"by\"><b>Endpoint Toolbelt</b> by " + PublisherMark.Html(60) + "</p>\r\n"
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
        Assert.DoesNotContain("class=\"mark\"", aside);
        Assert.DoesNotContain(" by", aside);
        // The publisher's logo is once on the page, in the panel about the page: the drawing for a light ground and the one for a dark ground.
        Assert.Single(Regex.Matches(page, "<span class=\"mark\">", RegexOptions.None, Limit).Cast<Match>());
        var about = page.Substring(page.IndexOf("<section class=\"panel about\"", StringComparison.Ordinal));
        Assert.Contains("<p class=\"by\"><b>Endpoint Toolbelt</b> by <span class=\"mark\"><svg class=\"on-light\"", about);
        var mark = PublisherMark.Html(60);
        Assert.StartsWith("<span class=\"mark\"><svg class=\"on-light\" viewBox=\"35.3 -18.2 350.9 190.8\" role=\"img\" aria-label=\"SoulBit Software\" height=\"60\" focusable=\"false\">", mark);
        Assert.Contains("<svg class=\"on-dark\" viewBox=\"35.3 -18.2 350.9 190.8\" role=\"img\" aria-label=\"SoulBit Software\" height=\"60\" focusable=\"false\">", mark);
        Assert.Equal(2, Regex.Matches(mark, "<svg ", RegexOptions.None, Limit).Count);
        Assert.EndsWith("</svg></span>", mark);
        // The light-ground drawing shows unless the browser uses dark colours; on paper always the light one.
        Assert.Contains(PublisherMark.Style, Style(page));
        // Not a link and not a stop for the keyboard.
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
        // The publisher's logo stands still: the page carries no movement for it.
        Assert.Contains(PublisherMark.Style, page);
        Assert.DoesNotContain("bit-logo", page);
    }

    [Fact]
    public void The_logo_files_are_carried_unchanged_and_are_still_drawings_with_happy_eyes()
    {
        var folder = Path.Combine(EngineHarness.RepositoryRoot(), "src", "EndpointToolbelt.App", "Assets", "SoulBit");
        foreach (var file in new[] { PublisherMark.OnLightFile, PublisherMark.OnDarkFile })
        {
            // The app carries the file byte for byte (the repository keeps it as binary, so no line ending changes it).
            Assert.Equal(File.ReadAllBytes(Path.Combine(folder, file)), PublisherMark.FileBytes(file));
            var svg = System.Text.Encoding.UTF8.GetString(PublisherMark.FileBytes(file));
            // Drawn shapes only: no script, picture, font, style or movement.
            foreach (var never in new[] { "<script", "<image", "<style", "<text", "@keyframes", "animation", "<animate", "href" }) { Assert.DoesNotContain(never, svg); }
            Assert.Contains("aria-label=\"SoulBit Software\"", svg);
            // Bit in the logo's orange with happy eyes (two arcs), no other face; the grey block is the dot on the i.
            Assert.Contains("<rect x=\"16\" y=\"36\" width=\"88\" height=\"74\" rx=\"18\" fill=\"#ff914d\"/>", svg);
            Assert.Contains("<path d=\"M36 56 Q42 47 48 56 M66 56 Q72 47 78 56\" fill=\"none\" stroke=\"#2f2f2f\"", svg);
            Assert.Contains("transform=\"translate(325 52)\"", svg);
        }
        // About in the app shows the pictures of the same logo, one per ground, carried in the app as resources.
        var project = File.ReadAllText(Path.Combine(EngineHarness.RepositoryRoot(), "src", "EndpointToolbelt.App", "EndpointToolbelt.App.csproj"));
        foreach (var dark in new[] { false, true })
        {
            var picture = EndpointToolbelt.App.Ui.MessageDialog.PublisherLogoFile(dark);
            Assert.Equal(dark ? "soulbit-logo-light-800.png" : "soulbit-logo-800.png", picture);
            Assert.True(File.Exists(Path.Combine(folder, picture)), picture);
            Assert.Contains(@"<Resource Include=""Assets\SoulBit\" + picture + @""" />", project);
        }
        // The page holds each drawing whole: everything after the file's own svg start tag, unchanged.
        var html = PublisherMark.Html(60);
        foreach (var file in new[] { PublisherMark.OnLightFile, PublisherMark.OnDarkFile })
        {
            var svg = System.Text.Encoding.UTF8.GetString(PublisherMark.FileBytes(file)).Trim();
            Assert.Contains(svg.Substring(svg.IndexOf('>')), html);
        }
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

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace EndpointToolbelt.App.Core;

/// <summary>
/// The frame the exported pages share: a dark side bar with the logo, the product's name and the
/// sections; a title block over a stripe in the logo's colours; cards and an overview of tiles; views
/// as tabs that work without script (a tab is a link to its panel; the panel a link points to is
/// shown, the first one when none is); a panel about the page, which opens with the publisher's mark
/// and holds the licence and trademarks; it has no tab and opens from the link at the foot of the side
/// bar, above the version. The logos are drawn in the page itself (inline SVG), because the page loads
/// nothing. Light and dark follow the browser in the app's own colours; a printed page shows every
/// panel, the one about the page last, and leaves the side bar, the tabs and every movement out.
/// </summary>
internal static class ReportPage
{
    /// <summary>
    /// The shapes of the product's logo, the same as the logo file of the app: a grey disc, a white
    /// wrench and an orange dot at the end of its handle.
    /// </summary>
    internal const string LogoShapes =
        "<circle cx=\"128\" cy=\"128\" r=\"124\" fill=\"#4E4E4E\"/>"
        + "<line x1=\"84\" y1=\"172\" x2=\"150\" y2=\"106\" stroke=\"#FFFFFF\" stroke-width=\"34\" stroke-linecap=\"round\"/>"
        + "<circle cx=\"164\" cy=\"92\" r=\"44\" fill=\"#FFFFFF\"/>"
        + "<path d=\"M 147.7 84.2 L 201.5 30.5 L 225.5 54.5 L 171.8 108.3 Z\" fill=\"#4E4E4E\"/>"
        + "<circle cx=\"84\" cy=\"172\" r=\"13\" fill=\"#FF914D\"/>";

    /// <summary>
    /// The logo moves as the app's helper character does at rest, in styles only: it breathes (a scale
    /// of 1.5 % from its foot, 3.2 seconds a breath), its orange dot floats a little (2.8 seconds a
    /// round) and now and then hops. The sizes follow the helper's bit, measured against the dot. No
    /// movement when the reader asks for less motion, and none on paper.
    /// </summary>
    internal const string LogoMotion =
        "@keyframes logo-breathe{from{transform:scale(1,1)}to{transform:scale(1.015,.985)}}"
        + "@keyframes logo-float{from{translate:0 0}to{translate:0 -8px}}"
        + "@keyframes logo-hop{0%,82%{transform:translateY(0)}85.3%{transform:translateY(-39px)}89.8%{transform:translateY(0)}92%{transform:translateY(-10px)}94.2%,100%{transform:translateY(0)}}"
        + ".logo.live{transform-origin:50% 92%;animation:logo-breathe 1.6s ease-in-out infinite alternate}"
        + ".logo.live [fill='#FF914D']{animation:logo-float 1.4s ease-in-out infinite alternate,logo-hop 9s ease-in-out infinite}"
        + "@media (prefers-reduced-motion:reduce){.logo,.logo *{animation:none!important}}"
        + "@media print{.logo,.logo *{animation:none!important}}";

    /// <summary>The styles every exported page uses; a page adds its own after them.</summary>
    internal static readonly string BaseStyle =
        ":root{color-scheme:light dark;--text:#2f2f2f;--muted:#616161;--line:#d9d9d9;--page:#ffffff;--card:#f4f4f4;--head:#e8e8e8;"
        + "--side:#2f2f2f;--side-text:#e6e6e6;--side-muted:#a6a6a6;--side-hover:#3d3d3d;"
        + "--accent:#ff914d;--link:#a14b0d;--grey-dark:#4e4e4e;--grey-light:#a6a6a6;--bar:#e3e3e3;"
        + "--warn:#8a5000;--warn-soft:#fff4e0;--ok:#19703a;--ok-soft:#e3f2e7;--bad:#b42828;--bad-soft:#fbe9e9;--info:#245f8f;--info-soft:#e6f0f8;"
        + "--tab:#ebebeb;--tab-hover:#dcdcdc;--mark-grey:#4e4e4e;--mark-soft:#a6a6a6;--jump:60px}"
        + "@media (prefers-color-scheme:dark){:root{--text:#e6e6e6;--muted:#b3b3b3;--line:#555555;--page:#1a1a1a;--card:#262626;--head:#303030;"
        + "--side:#111111;--side-text:#e6e6e6;--side-muted:#a6a6a6;--side-hover:#2a2a2a;"
        + "--link:#ff914d;--grey-dark:#6e6e6e;--grey-light:#a6a6a6;--bar:#3a3a3a;"
        + "--warn:#f0b45a;--warn-soft:#3d3320;--ok:#6ccb8a;--ok-soft:#1c3324;--bad:#f08a86;--bad-soft:#3a2120;--info:#7fb4f0;--info-soft:#1d2a3b;--tab:#333333;--tab-hover:#404040;--mark-grey:#a6a6a6;--mark-soft:#6b6b6b}}"
        + "*{box-sizing:border-box}body{margin:0;font:14px/1.5 'Segoe UI',system-ui,sans-serif;color:var(--text);background:var(--page)}"
        + "a{color:var(--link);text-decoration:underline;text-underline-offset:2px}"
        // Keyboard focus shows as a ring in the link colour, which holds 3:1 against every surface in both schemes.
        + "a:focus-visible,summary:focus-visible{outline:2px solid var(--link);outline-offset:2px}"
        // What a link jumps to, and what keyboard focus scrolls into view, stays clear of the tabs, which stay at the top of the window while the panels scroll.
        + "html{scroll-padding-top:var(--jump)}"
        + ".layout{display:grid;grid-template-columns:232px minmax(0,1fr);min-height:100vh}"
        + "aside{background:var(--side);color:var(--side-text);padding:22px 0;position:sticky;top:0;height:100vh;overflow-y:auto;display:flex;flex-direction:column}"
        + "aside .brand{display:flex;align-items:center;gap:12px;margin:0 20px 22px;font-weight:700;font-size:16px;line-height:1.2}"
        // A light ring sets the grey disc of the logo off against the dark side bar.
        + "aside .logo{flex:none;border-radius:50%;box-shadow:0 0 0 2px var(--side-text)}"
        + "aside .kind{display:block;font-weight:400;font-size:12px;color:var(--side-muted)}"
        + "aside ul{list-style:none;margin:0;padding:0}"
        + "aside a{display:block;padding:8px 20px;color:var(--side-text);text-decoration:none;border-left:3px solid transparent}"
        + "aside a:hover,aside a:focus-visible{background:var(--side-hover);border-left-color:var(--accent);color:#fff}aside a:focus-visible{outline:2px solid var(--accent);outline-offset:-2px}"
        + ".main{display:flex;flex-direction:column;min-width:0}"
        + "header.top{padding:28px 40px 18px}"
        + ".eyebrow{margin:0;color:var(--muted);font-weight:600}h1{font-size:34px;font-weight:700;margin:2px 0 6px;line-height:1.15}.sub{color:var(--muted);margin:0}"
        // The stripe in the logo's colours: orange, dark grey, light grey.
        + ".stripe{display:flex;height:6px;width:100%;-webkit-print-color-adjust:exact;print-color-adjust:exact}"
        + ".stripe i{display:block;height:100%}.stripe .s1{flex:7;background:var(--accent)}.stripe .s2{flex:2;background:var(--grey-dark)}.stripe .s3{flex:1;background:var(--grey-light)}"
        + "main{padding:8px 40px 36px;max-width:1200px;flex:1}"
        + ".card{background:var(--card);border-top:3px solid var(--accent);padding:16px 20px;margin:20px 0}"
        + "h2{font-size:18px;font-weight:700;margin:0 0 12px}h3{font-size:14px;font-weight:700;margin:0 0 8px}h4{font-size:13px;font-weight:700;margin:14px 0 6px}"
        + ".tiles{display:grid;grid-template-columns:repeat(4,minmax(0,1fr));gap:12px;margin-bottom:16px}"
        + ".tile{background:var(--page);padding:12px 14px;min-width:0;border-left:3px solid var(--grey-light)}"
        + ".tile b{display:block;font-size:26px;line-height:1.2;white-space:nowrap;overflow:hidden;text-overflow:ellipsis}.tile span{color:var(--muted);font-size:13px}"
        + ".tile.big b{font-size:17px;line-height:1.55}"
        + ".tile.bad{border-left-color:var(--bad)}.tile.warn{border-left-color:var(--warn)}.tile.ok{border-left-color:var(--ok)}.tile.free{border-left-color:var(--accent)}"
        + ".cols{display:grid;grid-template-columns:minmax(0,1fr) minmax(0,1fr);gap:20px}"
        + "table{border-collapse:collapse;width:100%;background:var(--page)}th,td{text-align:left;padding:7px 10px;border-bottom:1px solid var(--line);vertical-align:middle}"
        + "th{background:var(--head);font-weight:600;font-size:13px;white-space:nowrap}td.n,th.n{text-align:right;white-space:nowrap}"
        // The tabs: each one a framed button, the open one orange; the row stays at the top of the window while the panels scroll,
        // and scrolls away with the last panel (it sits in the views block with the panels only; the panel about the page is the last of them).
        + ".tabs{display:flex;flex-wrap:wrap;align-items:flex-end;gap:2px;margin:28px 0 0;border-bottom:3px solid var(--accent);position:sticky;top:0;z-index:2;background:var(--page)}"
        + ".tabs a{display:block;padding:8px 18px;line-height:21px;color:var(--text);text-decoration:none;font-weight:600;white-space:nowrap;background:var(--tab);border:1px solid var(--line);border-bottom:none}"
        + ".tabs a:hover{background:var(--tab-hover)}.tabs a:focus-visible{outline-color:currentColor;outline-offset:-4px}"
        + ".panel{display:none;background:var(--card);padding:16px 20px}"
        + ".panel h2{margin-bottom:6px}.note{color:var(--muted);font-size:13px;margin:0 0 10px}"
        + ".tag{color:var(--warn);font-size:12px;margin-left:8px}.muted{color:var(--muted)}"
        + ".about h3{margin-top:16px}.about p{margin:6px 0}"
        // The publisher's mark at the top of the panel about the page, with room above it for Bit's hops and below it for "Software".
        + ".about p.by{display:flex;flex-wrap:wrap;align-items:center;gap:8px;margin:34px 0 22px}"
        + ".about details{background:var(--page);border:1px solid var(--line);margin:8px 0;padding:8px 12px}.about summary{cursor:pointer;font-weight:600}"
        + ".license{font:12px/1.5 Consolas,'Cascadia Mono',monospace;white-space:pre-wrap;margin:8px 0 0}"
        // The foot of the side bar: the link to the panel about the page and the version.
        + "aside .made{margin-top:auto;padding-top:20px;font-size:13px;color:var(--side-muted)}"
        + "aside .made .ver{margin:4px 23px 0;font-size:12px}"
        + PublisherMark.Style
        + "@media (max-width:900px){.layout{grid-template-columns:1fr}aside{position:static;height:auto}aside .made{margin-top:0}.cols{grid-template-columns:1fr}.tiles{grid-template-columns:repeat(2,1fr)}"
        + "header.top,main{padding-left:18px;padding-right:18px}}"
        // A narrow window can wrap the tabs on two or three rows; what a link jumps to keeps clear of all of them.
        + "@media (max-width:640px){:root{--jump:104px}}@media (max-width:420px){:root{--jump:148px}}"
        // Paper is white: printed, the page takes the light colours whatever the screen uses.
        + "@media print{:root{color-scheme:light;--text:#2f2f2f;--muted:#616161;--line:#d9d9d9;--page:#ffffff;--card:#f4f4f4;--head:#e8e8e8;--link:#a14b0d;--grey-dark:#4e4e4e;--mark-grey:#4e4e4e;--mark-soft:#a6a6a6;--bar:#e3e3e3;"
        + "--warn:#8a5000;--warn-soft:#fff4e0;--ok:#19703a;--ok-soft:#e3f2e7;--bad:#b42828;--bad-soft:#fbe9e9;--info:#245f8f;--info-soft:#e6f0f8}}"
        + "@media print{aside,.tabs{display:none}.layout{display:block}main{max-width:none}.panel{display:block!important;margin-top:16px;break-inside:auto}"
        + ".card{break-inside:avoid}.about details>*{display:revert}a{color:inherit}}"
        // Printed, the licence text shows unfolded; a browser that hides a folded block's content in its own part needs that part shown (a rule of its own, so a browser that does not know the part keeps the rest).
        + "@media print{.about details::details-content{content-visibility:visible;display:block}}"
        // A browser that cannot choose the open panel shows every panel, one after the other, without tabs.
        + "@supports not selector(:has(*)){.panel{display:block;margin-top:16px}.tabs{display:none}}"
        + LogoMotion;

    /// <summary>
    /// The styles that show one panel at a time: the panel a link points to (or holds the place a
    /// link points to), the first panel when none is, and its tab drawn as the open one (orange).
    /// </summary>
    internal static string TabStyle(IReadOnlyList<string> panels)
    {
        if (panels == null || panels.Count == 0) { return ""; }
        var css = new StringBuilder();
        css.Append(".panel:target,.panel:has(:target),.panels:not(:has(:target))>#").Append(panels[0]).Append("{display:block}");
        css.Append("main:not(:has(.panels :target)) .tabs a[href='#").Append(panels[0]).Append("']");
        foreach (var id in panels)
        {
            css.Append(",main:has(#").Append(id).Append(":target) .tabs a[href='#").Append(id).Append("'],main:has(#").Append(id).Append(" :target) .tabs a[href='#").Append(id).Append("']");
        }
        css.Append("{background:var(--accent);border-color:var(--accent);color:#1a1a1a}");
        return css.ToString();
    }

    /// <summary>The logo as an inline picture of the given size; "live" ones move (see <see cref="LogoMotion"/>). It is decoration: the name stands beside it.</summary>
    internal static string Logo(int size, bool live) =>
        "<svg class=\"logo" + (live ? " live" : "") + "\" viewBox=\"0 0 256 256\" width=\"" + size + "\" height=\"" + size + "\" aria-hidden=\"true\" focusable=\"false\">" + LogoShapes + "</svg>";

    /// <summary>The start of a page up to its body: the policy that forbids script and loading, the title and the styles.</summary>
    internal static void Head(StringBuilder html, string title, string style)
    {
        html.Append("<!DOCTYPE html>\r\n<html lang=\"en\">\r\n<head>\r\n<meta charset=\"utf-8\">\r\n")
            .Append("<meta http-equiv=\"Content-Security-Policy\" content=\"").Append(HtmlReport.ContentPolicy).Append("\">\r\n")
            .Append("<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">\r\n")
            .Append("<title>").Append(HtmlReport.E(title)).Append("</title>\r\n<style>").Append(style).Append("</style>\r\n</head>\r\n<body>\r\n<div class=\"layout\">\r\n");
    }

    /// <summary>
    /// The side bar: the logo, the product's name with the kind of page below it, and a link to each
    /// section; at its foot the link to the panel about the page and the version.
    /// </summary>
    internal static void Aside(StringBuilder html, string kind, IEnumerable<(string Id, string Title)> sections, string version)
    {
        html.Append("<aside aria-label=\"Contents\"><p class=\"brand\">").Append(Logo(40, live: true)).Append("<span>").Append(HtmlReport.E(ProductInfo.DisplayName))
            .Append("<span class=\"kind\">").Append(HtmlReport.E(kind)).Append("</span></span></p><nav aria-label=\"Sections\"><ul>");
        foreach (var (id, title) in sections ?? Enumerable.Empty<(string, string)>())
        {
            html.Append("<li><a href=\"#").Append(id).Append("\">").Append(HtmlReport.E(title)).Append("</a></li>");
        }
        html.Append("</ul></nav>\r\n<div class=\"made\">")
            .Append("<a href=\"#about\">About</a><p class=\"ver\">").Append(HtmlReport.E("Version " + version)).Append("</p></div>")
            .Append("</aside>\r\n<div class=\"main\">\r\n");
    }

    /// <summary>The title block: the product's name, the page's title and one line of what it is about, then the stripe; the main part starts after it.</summary>
    internal static void Header(StringBuilder html, string title, string subline)
    {
        html.Append("<header class=\"top\"><p class=\"eyebrow\">").Append(HtmlReport.E(ProductInfo.DisplayName)).Append("</p><h1>").Append(HtmlReport.E(title)).Append("</h1>\r\n")
            .Append("<p class=\"sub\">").Append(HtmlReport.E(subline)).Append("</p></header>\r\n")
            .Append(Stripe).Append("\r\n<main>\r\n");
    }

    private const string Stripe = "<div class=\"stripe\" aria-hidden=\"true\"><i class=\"s1\"></i><i class=\"s2\"></i><i class=\"s3\"></i></div>";

    /// <summary>The tabs of the views; the panels follow in a "panels" block in the same order. Both sit in a "views" block, the reach of the tabs that stay in view.</summary>
    internal static void Tabs(StringBuilder html, IEnumerable<(string Id, string Title)> views)
    {
        html.Append("<div class=\"views\"><nav class=\"tabs\" aria-label=\"Views\">");
        foreach (var (id, title) in views ?? Enumerable.Empty<(string, string)>())
        {
            html.Append("<a href=\"#").Append(id).Append("\">").Append(HtmlReport.E(title)).Append("</a>");
        }
        html.Append("</nav>\r\n<div class=\"panels\">\r\n");
    }

    /// <summary>The copyright line, as in the licence file and the About dialog.</summary>
    internal const string CopyrightLine = ProductInfo.Copyright;

    /// <summary>The MIT License's terms below the copyright line, as in the licence file.</summary>
    internal const string LicenseTerms =
        "Permission is hereby granted, free of charge, to any person obtaining a copy\n"
        + "of this software and associated documentation files (the \"Software\"), to deal\n"
        + "in the Software without restriction, including without limitation the rights\n"
        + "to use, copy, modify, merge, publish, distribute, sublicense, and/or sell\n"
        + "copies of the Software, and to permit persons to whom the Software is\n"
        + "furnished to do so, subject to the following conditions:\n"
        + "\n"
        + "The above copyright notice and this permission notice shall be included in all\n"
        + "copies or substantial portions of the Software.\n"
        + "\n"
        + "THE SOFTWARE IS PROVIDED \"AS IS\", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR\n"
        + "IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,\n"
        + "FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE\n"
        + "AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER\n"
        + "LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,\n"
        + "OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE\n"
        + "SOFTWARE.";

    /// <summary>
    /// The end of the page: the last panel, about the page (the product's name with the publisher's
    /// mark, what made it, its copyright and licence with the full text folded, the third-party note
    /// and the trademarks). It has no tab: it opens
    /// from the link at the foot of the side bar, and while it is open no tab is drawn as open.
    /// </summary>
    internal static void End(StringBuilder html, string version)
    {
        html.Append("<section class=\"panel about\" id=\"about\">\r\n<h2>About this page</h2>\r\n")
            .Append("<p class=\"by\"><b>").Append(HtmlReport.E(ProductInfo.DisplayName)).Append("</b> by ").Append(PublisherMark.Html(30, live: true)).Append("</p>\r\n<p>")
            .Append(HtmlReport.E("Made by " + ProductInfo.DisplayName + " " + version + ". " + ProductInfo.Description + "."))
            .Append("</p>\r\n<p>The page is one file: it runs no script and loads nothing from elsewhere.</p>\r\n")
            .Append("<h3 id=\"licences\">Licences and trademarks</h3>\r\n<p>").Append(HtmlReport.E(CopyrightLine)).Append("</p>\r\n")
            .Append("<p>Licensed under the MIT License.</p>\r\n")
            .Append("<details><summary>MIT License</summary><div class=\"license\">").Append(HtmlReport.E(CopyrightLine)).Append("&#10;&#10;")
            .Append(string.Join("&#10;", LicenseTerms.Split('\n').Select(HtmlReport.E))).Append("</div></details>\r\n")
            .Append("<p>").Append(HtmlReport.E("No third-party components are distributed with " + ProductInfo.DisplayName + ".")).Append("</p>\r\n")
            .Append("<p>").Append(HtmlReport.E(ProductInfo.DisplayName + " is not affiliated with or endorsed by Microsoft. " + ProductInfo.TrademarkNotice)).Append("</p>\r\n")
            .Append("<p>").Append(HtmlReport.E(ProductInfo.PublisherTrademarkNotice)).Append("</p>\r\n")
            .Append("</section>\r\n</div></div>\r\n</main>\r\n")
            .Append("</div>\r\n</div>\r\n</body>\r\n</html>\r\n");
    }

    /// <summary>A time as the pages show it: local, with its offset.</summary>
    internal static string When(DateTimeOffset local) =>
        local.ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture) + " (local time, UTC" + local.ToString("zzz", System.Globalization.CultureInfo.InvariantCulture) + ")";
}

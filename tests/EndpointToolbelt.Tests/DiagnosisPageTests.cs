using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using EndpointToolbelt.App.Core;
using EndpointToolbelt.Protocol;
using Xunit;

namespace EndpointToolbelt.Tests;

/// <summary>The readable diagnosis in the support package: Diagnosis.html and the device report's Diagnosis section.</summary>
public sealed class DiagnosisPageTests : IDisposable
{
    private readonly TestFolder _folder = new();

    public void Dispose() => _folder.Dispose();

    private static readonly string[] AllEntries = { "a.txt" };

    private static DiagnosisArea Area(string id, string verdict, string summary = "Summary.") =>
        new DiagnosisArea { Area = id, Verdict = verdict, Summary = summary, MeasuredUtc = "2026-12-06T09:00:00.0000000Z" }.With("kind", "value-" + id);

    /// <summary>A device analysis with every verdict, every device area and every issue type.</summary>
    private static DiagnosisAnalysis Device()
    {
        var verdicts = DiagnosisVerdicts.All;
        var deviceIds = DiagnosisAreaIds.All.Except(new[] { DiagnosisAreaIds.SignInToken, DiagnosisAreaIds.WindowsHello, DiagnosisAreaIds.Connectivity }).ToList();
        var areas = deviceIds.Select((id, i) => Area(id, verdicts[i % verdicts.Count])).ToList();
        areas[0].Next = new DiagnosisNext { Kind = DiagnosisNextKinds.Action, Action = nameof(ToolbeltAction.SyncClock) };
        areas.Add(Area(DiagnosisAreaIds.SignInToken, DiagnosisVerdicts.NotCollected, "Read in the user's context."));
        areas.Add(Area(DiagnosisAreaIds.WindowsHello, DiagnosisVerdicts.NotCollected, "Read in the user's context."));
        var issues = DiagnosisIssueTypes.All.Select((type, i) => new DiagnosisIssue
        {
            Type = type, SubjectKey = "key:" + type, Name = "Contoso " + type, State = DiagnosisIssueStates.All[i % DiagnosisIssueStates.All.Count],
            FirstFailureUtc = "2026-12-01T08:00:00Z", LastFailureUtc = "2026-12-05T08:00:00Z",
            Next = new DiagnosisNext { Kind = DiagnosisNextKinds.Support, Text = "Look at the assignment." },
        }).ToList();
        issues.Single(i => i.Type == DiagnosisIssueTypes.ConfigurationSetting).SettingPath = "./Device/Vendor/MSFT/Policy/Config/Contoso";
        issues.Single(i => i.Type == DiagnosisIssueTypes.MsiInstall).ProductCode = "11111111-2222-3333-4444-555555555555";
        issues.Single(i => i.Type == DiagnosisIssueTypes.MsixInstall).PackageFamilyName = "Contoso.App_8wekyb3d8bbwe";
        issues.Single(i => i.Type == DiagnosisIssueTypes.Remediation).ExitCode = 3;
        return new DiagnosisAnalysis
        {
            Header = new DiagnosisHeader
            {
                ProductVersion = "1.2.0", MeasuredUtc = "2026-12-06T09:00:00Z", Scope = "device", Status = "partial",
                Device = new DiagnosisDevice { DeviceId = "dev-0001", TenantId = "ten-0002", OsBuild = "10.0.26100.2605", EnrollmentId = "enr-0003", TimeZone = "UTC" },
                Missing = new List<string> { "IME logs" },
            },
            Areas = areas,
            Issues = issues,
        };
    }

    private static DiagnosisAnalysis User() => new()
    {
        Header = new DiagnosisHeader { ProductVersion = "1.2.0", MeasuredUtc = "2026-12-06T09:05:00Z", Scope = "user", Status = "complete" },
        Areas = new List<DiagnosisArea>
        {
            Area(DiagnosisAreaIds.SignInToken, DiagnosisVerdicts.Ok, "The user's token is present."),
            Area(DiagnosisAreaIds.WindowsHello, DiagnosisVerdicts.Warning, "No PIN."),
            Area(DiagnosisAreaIds.Connectivity, DiagnosisVerdicts.Problem, "Blocked."),
        },
    };

    [Fact]
    public void Every_verdict_area_and_issue_type_renders_and_a_user_area_replaces_the_devices_not_collected_row()
    {
        var html = DiagnosisPage.Html(Device(), User(), "1.2.0", TimeZoneInfo.Utc);
        foreach (var verdict in DiagnosisVerdicts.All) { Assert.Contains(">" + DiagnosisPage.VerdictWord(verdict) + "</span>", html); }
        foreach (var id in DiagnosisAreaIds.All)
        {
            Assert.Contains("data-area=\"" + id + "\"", html);
            Assert.Contains(DiagnosisPage.AreaName(id), html);
        }
        foreach (var type in DiagnosisIssueTypes.All) { Assert.Contains(DiagnosisPage.IssueType(type), html); }
        foreach (var state in DiagnosisIssueStates.All) { Assert.Contains(DiagnosisPage.StateWord(state), html); }
        Assert.Contains("./Device/Vendor/MSFT/Policy/Config/Contoso", html);
        Assert.Contains("11111111-2222-3333-4444-555555555555", html);
        Assert.Contains("Contoso.App_8wekyb3d8bbwe", html);
        Assert.Contains("Exit code: 3", html);
        Assert.Contains("Run Sync clock", html);
        Assert.Contains("dev-0001", html);
        Assert.Contains("ten-0002", html);
        Assert.Contains("enr-0003", html);
        Assert.Contains("10.0.26100.2605", html);
        Assert.Contains("IME logs", html);
        Assert.Contains("2026-12-06 09:00 (UTC+00:00)", html);

        // One row per area id: the user's rows took the place of the device's notCollected ones.
        foreach (var id in DiagnosisAreaIds.All) { Assert.Single(Rows(html, id)); }
        Assert.Contains("The user&#39;s token is present.", Rows(html, DiagnosisAreaIds.SignInToken).Single());
        Assert.DoesNotContain("Read in the user", html);

        var rows = DiagnosisPage.Areas(Device(), User());
        Assert.Equal(DiagnosisAreaIds.All.Count, rows.Count);
        Assert.True(rows.Single(r => r.Area.Area == DiagnosisAreaIds.WindowsHello).FromUser);
        Assert.False(rows.Single(r => r.Area.Area == DiagnosisAreaIds.Join).FromUser);
    }

    private static List<string> Rows(string html, string id)
    {
        var rows = new List<string>();
        var marker = "data-area=\"" + id + "\"";
        for (var at = html.IndexOf(marker, StringComparison.Ordinal); at >= 0; at = html.IndexOf(marker, at + 1, StringComparison.Ordinal))
        {
            var end = html.IndexOf("</tr>", at, StringComparison.Ordinal);
            rows.Add(html.Substring(at, end - at));
        }
        return rows;
    }

    [Fact]
    public void Values_are_encoded_and_the_page_has_the_policy_and_no_script()
    {
        var device = Device();
        device.Areas[0].Summary = "<script>alert(\"x\")</script> & 'quoted'";
        device.Areas[0].Evidence[0].Value = "\"><img src=x>";
        device.Issues[0].Name = "<script>bad()</script>";
        device.Header.Device.DeviceId = "a&b\"c";
        device.Header.Missing.Add("<b>bold</b>");
        var html = DiagnosisPage.Html(device, User(), "1.2.0<script>", TimeZoneInfo.Utc);
        Assert.DoesNotContain("<script", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<img", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<b>bold", html);
        Assert.Contains("&lt;script&gt;alert(&quot;x&quot;)&lt;/script&gt; &amp; &#39;quoted&#39;", html);
        Assert.Contains("a&amp;b&quot;c", html);
        Assert.Contains("<meta http-equiv=\"Content-Security-Policy\" content=\"" + HtmlReport.ContentPolicy + "\">", html);
        Assert.DoesNotContain("http://", html);
        Assert.DoesNotContain("https://", html);
    }

    [Fact]
    public void The_page_and_the_text_stay_bounded_and_work_without_the_device()
    {
        var device = Device();
        var many = Enumerable.Range(0, 5000).Select(i => new DiagnosisIssue { Type = DiagnosisIssueTypes.Win32Install, Name = new string('&', 2000), State = DiagnosisIssueStates.Failing }).ToList();
        device.Issues = many;
        var html = DiagnosisPage.Html(device, User(), "1.2.0", TimeZoneInfo.Utc);
        Assert.True(html.Length < 2 * 1024 * 1024, html.Length.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Assert.Contains("4800 more issues", html);
        Assert.True(DiagnosisPage.Text(device, User(), TimeZoneInfo.Utc).Length < 1024 * 1024);
        var longVersion = DiagnosisPage.Html(Device(), null, new string('9', 1024 * 1024), TimeZoneInfo.Utc);
        Assert.True(longVersion.Length < 256 * 1024, longVersion.Length.ToString(System.Globalization.CultureInfo.InvariantCulture));

        var alone = DiagnosisPage.Html(null, User(), "1.2.0", TimeZoneInfo.Utc, "not in the package");
        Assert.Contains("was not in the package or could not be read: not in the package", alone);
        Assert.Contains("data-area=\"" + DiagnosisAreaIds.Connectivity + "\"", alone);
        var text = DiagnosisPage.Text(null, User(), TimeZoneInfo.Utc, "not readable");
        Assert.StartsWith(DiagnosisPage.TextHeading, text);
        Assert.Contains("could not be read: not readable", text);
    }

    [Fact]
    public void The_text_lists_areas_that_are_not_ok_first_then_issues_and_what_was_not_collected()
    {
        var text = DiagnosisPage.Text(Device(), User(), TimeZoneInfo.Utc);
        var lines = text.Split(new[] { "\r\n" }, StringSplitOptions.None);
        Assert.Equal(DiagnosisPage.TextHeading, lines[0]);
        var areaLines = lines.SkipWhile(l => l != "Areas:").Skip(1).TakeWhile(l => l.Length > 0).Where(l => l.StartsWith("[", StringComparison.Ordinal)).ToList();
        Assert.Equal(DiagnosisAreaIds.All.Count, areaLines.Count);
        Assert.StartsWith("[Problem]", areaLines[0]);
        Assert.StartsWith("[OK]", areaLines.Last());
        Assert.Contains("Issues:", lines);
        Assert.Contains("Not collected:", lines);
        Assert.Contains("  - IME logs", lines);
        Assert.Contains("Product code: 11111111-2222-3333-4444-555555555555", text);
    }

    private ReceivedFile Package(params (string Name, byte[] Content)[] entries)
    {
        var path = _folder.Combine(Guid.NewGuid().ToString("N") + ".zip");
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
        {
            foreach (var (name, content) in entries)
            {
                using var stream = zip.CreateEntry(name).Open();
                stream.Write(content, 0, content.Length);
            }
        }
        return new ReceivedFile { Name = "pkg.zip", Path = path };
    }

    private static string Read(ZipArchive zip, string name)
    {
        using var reader = new StreamReader(zip.GetEntry(name).Open(), Encoding.UTF8);
        return reader.ReadToEnd();
    }

    [Fact]
    public void Saving_adds_the_page_and_the_reports_section_and_leaves_the_report_on_disk_unchanged()
    {
        var report = _folder.Combine("HealthReport.txt");
        File.WriteAllText(report, "===== REPORT =====\r\n", new UTF8Encoding(true));
        var before = File.ReadAllBytes(report);
        var received = Package(("diagnosis/analysis.json", DiagnosisJson.Serialize(Device())), (DiagnosisPage.Entry, Encoding.UTF8.GetBytes("<script>from the service</script>")));
        var user = User();
        var built = 0;
        var (path, notAdded) = SupportPackage.Save(received, _folder.Combine("Downloads"), new DateTime(2026, 12, 6, 10, 0, 0), report, null, null,
            "CONTOSO\\alex", "PC-CONTOSO-01", () => { built++; return user; });
        Assert.Empty(notAdded);
        Assert.Equal(1, built);
        Assert.Equal(before, File.ReadAllBytes(report));
        using var zip = ZipFile.OpenRead(path);
        var page = Assert.Single(zip.Entries, e => e.FullName == DiagnosisPage.Entry);
        var html = Read(zip, DiagnosisPage.Entry);
        Assert.DoesNotContain("<script", html, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("data-area=\"join\"", html);
        Assert.Contains("data-area=\"connectivity\"", html);
        Assert.DoesNotContain("alex", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("PC-CONTOSO-01", html, StringComparison.OrdinalIgnoreCase);
        var text = Read(zip, SupportPackage.ReportEntry);
        Assert.StartsWith("===== REPORT =====", text);
        Assert.Contains("\r\n" + DiagnosisPage.TextHeading + "\r\n", text);
        Assert.True(text.IndexOf(DiagnosisPage.TextHeading, StringComparison.Ordinal) > text.IndexOf("REPORT", StringComparison.Ordinal));
        Assert.DoesNotContain("alex", text.Substring(text.IndexOf(DiagnosisPage.TextHeading, StringComparison.Ordinal)), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Device join", text);
    }

    [Fact]
    public void An_oversized_invalid_or_unknown_analysis_still_saves_the_package_with_the_users_page()
    {
        var future = Device();
        future.Header.SchemaVersion = "2.0";
        var cases = new[]
        {
            Encoding.UTF8.GetBytes("{ not json"),
            Encoding.UTF8.GetBytes(" ".PadRight(DiagnosisContract.MaxPackageBytes + 1)),
            DiagnosisJson.Serialize(future),
            Encoding.UTF8.GetBytes("{\"header\":{}}"),
        };
        var report = _folder.Combine("HealthReport.txt");
        File.WriteAllText(report, "report");
        foreach (var analysis in cases)
        {
            var (path, notAdded) = SupportPackage.Save(Package(("diagnosis/analysis.json", analysis)), _folder.Combine("Downloads"), DateTime.Now, report, null, null, "u", "pc", User);
            Assert.Empty(notAdded);
            using var zip = ZipFile.OpenRead(path);
            Assert.NotNull(zip.GetEntry("diagnosis/analysis.json"));
            var html = Read(zip, DiagnosisPage.Entry);
            Assert.Contains("was not in the package or could not be read", html);
            Assert.Contains("data-area=\"connectivity\"", html);
            Assert.DoesNotContain("data-area=\"join\"", html);
            Assert.Contains(DiagnosisPage.TextHeading, Read(zip, SupportPackage.ReportEntry));
        }
        Assert.Equal("report", File.ReadAllText(report));
    }

    [Fact]
    public void Without_any_diagnosis_no_page_is_written_and_a_service_page_is_never_copied()
    {
        var (path, notAdded) = SupportPackage.Save(Package(("a.txt", new byte[] { 1 }), (DiagnosisPage.Entry, Encoding.UTF8.GetBytes("theirs"))), _folder.Combine("Downloads"), DateTime.Now, null, null, null, "u", "pc");
        // No device report was handed over: it is named as missing, in the list and inside the package.
        Assert.Equal(new[] { SupportPackage.ReportEntry }, notAdded);
        using var zip = ZipFile.OpenRead(path);
        Assert.Equal(AllEntries.Concat(new[] { SupportPackage.NotAddedEntry }).ToArray(), zip.Entries.Select(e => e.FullName).ToArray());
    }

    [Fact]
    public void Odd_rows_render_and_a_user_entry_that_cannot_be_built_leaves_the_device_page()
    {
        // Null rows and an area without its lists still render.
        var odd = User();
        odd.Areas.Add(null);
        odd.Areas.Add(new DiagnosisArea { Area = null, Verdict = null, Summary = null, Evidence = null, Next = null });
        var html = DiagnosisPage.Html(null, odd, null, null);
        Assert.Contains("data-area=\"\"", html);

        // The user entry fails: it is named, and the page shows the device's areas only.
        var (path, notAdded) = SupportPackage.Save(Package(("diagnosis/analysis.json", DiagnosisJson.Serialize(Device()))), _folder.Combine("Downloads"), DateTime.Now, null, null, null, "u", "pc",
            () => throw new InvalidOperationException("broken"), "Device report");
        Assert.Equal(new[] { UserDiagnosis.Entry }, notAdded);
        using var zip = ZipFile.OpenRead(path);
        var page = Read(zip, DiagnosisPage.Entry);
        Assert.Contains("data-area=\"join\"", page);
        Assert.Contains("Read in the user", page);
    }
}

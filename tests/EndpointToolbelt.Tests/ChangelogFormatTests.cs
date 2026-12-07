using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using EndpointToolbelt.Engine;
using Xunit;

namespace EndpointToolbelt.Tests;

/// <summary>
/// The changelog's format check (build\Test-Changelog.ps1) and the release notes written from it
/// (build\New-ReleaseNotes.ps1). Both scripts run in Windows PowerShell on changelogs written by
/// the test, so the cases never depend on the repository's own changes; one case checks the
/// repository's own changelog, as the build does.
/// </summary>
public sealed class ChangelogFormatTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "etb-changelog-" + Guid.NewGuid().ToString("N"));

    public ChangelogFormatTests() => Directory.CreateDirectory(_folder);

    public void Dispose()
    {
        try { Directory.Delete(_folder, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private const string Head = "# Changelog\n\nIntro text that is not checked.\n\n";

    // A released section in the earlier, longer form: dated, so it is not checked.
    private const string Released =
        "## [1.0.0] - 2026-11-18\n\n### Added\n\n- **A long entry:** that goes on\n  over a second line.\n  - with a sub-bullet\n";

    private static string Script(string name) => Path.Combine(EngineHarness.RepositoryRoot(), "build", name);

    private static (int Exit, string Output) Run(string script, string arguments)
    {
        var info = new ProcessStartInfo(TestShell.WindowsPowerShell, "-NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"" + Script(script) + "\" " + arguments)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = EngineHarness.RepositoryRoot(),
        };
        using var process = Process.Start(info);
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        // A cold Windows PowerShell start on a CI runner can take over a minute.
        Assert.True(process.WaitForExit(180000), script + " did not end within 3 minutes");
        return (process.ExitCode, output.Result + error.Result);
    }

    private string Write(string content)
    {
        var path = Path.Combine(_folder, "CHANGELOG.md");
        File.WriteAllText(path, content.Replace("\n", "\r\n"), new UTF8Encoding(false));
        return path;
    }

    private (int Exit, string Output) Check(string unreleased, string more = "") =>
        Run("Test-Changelog.ps1", "-Path \"" + Write(Head + "## [Unreleased]\n\n" + unreleased + "\n" + Released) + "\" " + more);

    [Fact]
    public void A_changelog_of_one_line_changes_under_the_four_headings_passes()
    {
        var (exit, output) = Check(
            "### Security\n\n- Fix a path check in the service (CVE-2026-0001).\n\n### New\n\n- Analyze disk space.\n- 2 new checks.\n\n" +
            "### Improved\n\n- Home is calmer.\n\n### Fixed\n\n- The report no longer scrolls its tabs away.\n");
        Assert.True(exit == 0, output);
        Assert.Contains("format OK", output, StringComparison.Ordinal);
    }

    [Fact]
    public void An_empty_unreleased_section_passes() => Assert.Equal(0, Check("").Exit);

    [Theory]
    [InlineData("### Added\n\n- Something.\n", "is not one of")]
    [InlineData("### Fixed\n\n- A fix.\n\n### New\n\n- A feature.\n", "out of order")]
    [InlineData("### New\n\n- A feature.\n\n### New\n\n- Another.\n", "out of order")]
    [InlineData("### New\n\n### Fixed\n\n- A fix.\n", "has no changes")]
    [InlineData("- A change before any heading.\n\n### New\n\n- A feature.\n", "before the first heading")]
    [InlineData("### Fixed\n\n- \n", "is empty")]
    [InlineData("### Fixed\n\n-Fix a bug.\n", "a dash and a space")]
    [InlineData("### Fixed\n\n- a fix in lower case.\n", "capital letter")]
    [InlineData("### Fixed\n\n- **Bold lead-in:** a fix.\n", "capital letter")]
    [InlineData("### New\n\n- A feature that goes\n  on over a second line.\n", "no indented line")]
    [InlineData("### New\n\n- A feature.\n  - with a sub-bullet\n", "no indented line")]
    [InlineData("### New\n\nA paragraph of text.\n", "no indented line")]
    [InlineData("### New\n\n- A feature.\n\n#### Details\n", "no indented line")]
    public void A_change_that_breaks_the_format_fails_and_names_the_line(string unreleased, string expected)
    {
        var (exit, output) = Check(unreleased);
        Assert.NotEqual(0, exit);
        Assert.Contains(expected, output, StringComparison.Ordinal);
        Assert.Contains("CHANGELOG.md:", output, StringComparison.Ordinal);
    }

    [Fact]
    public void A_change_of_more_than_140_characters_fails()
    {
        var ok = "A" + new string('b', 139);
        Assert.Equal(0, Check("### Fixed\n\n- " + ok + "\n").Exit);
        var (exit, output) = Check("### Fixed\n\n- " + ok + "c\n");
        Assert.NotEqual(0, exit);
        Assert.Contains("141 characters", output, StringComparison.Ordinal);
    }

    [Fact]
    public void A_version_without_a_date_is_checked_and_a_dated_one_is_not()
    {
        var valid = Head + "## [Unreleased]\n\n## [1.2.0]\n\n### New\n\n- Something.\n\n### Fixed\n\n- A fix.\n\n" + Released;
        var (exit, output) = Run("Test-Changelog.ps1", "-Path \"" + Write(valid) + "\"");
        Assert.True(exit == 0, output);
        Assert.Contains("2 section(s) checked", output, StringComparison.Ordinal);

        var undated = Head + "## [Unreleased]\n\n## [1.1.0]\n\n### Added\n\n- Something.\n\n" + Released;
        (exit, output) = Run("Test-Changelog.ps1", "-Path \"" + Write(undated) + "\"");
        Assert.NotEqual(0, exit);
        Assert.Contains("is not one of", output, StringComparison.Ordinal);

        // Named with -Section, a dated section is checked as well.
        (exit, output) = Run("Test-Changelog.ps1", "-Path \"" + Write(Head + "## [Unreleased]\n\n" + Released) + "\" -Section 1.0.0");
        Assert.NotEqual(0, exit);
    }

    [Fact]
    public void A_version_heading_of_another_form_fails()
    {
        var (exit, output) = Run("Test-Changelog.ps1", "-Path \"" + Write(Head + "## Unreleased\n\n### New\n\n- A feature.\n") + "\"");
        Assert.NotEqual(0, exit);
        Assert.Contains("a version heading is", output, StringComparison.Ordinal);
    }

    [Fact]
    public void The_repository_changelog_passes()
    {
        var (exit, output) = Run("Test-Changelog.ps1", "");
        Assert.True(exit == 0, output);
    }

    [Fact]
    public void The_release_notes_hold_the_changes_and_the_fixed_blocks_and_stay_short()
    {
        var changelog = Write(Head + "## [Unreleased]\n\n## [1.2.0] - 2026-12-05\n\n" +
            "### Security\n\n- Fix a path check in the service (CVE-2026-0001).\n\n### New\n\n- Analyze disk space.\n- Run two tools at once.\n\n" +
            "### Fixed\n\n- The report no longer scrolls its tabs away.\n\n" + Released);
        var notes = Path.Combine(_folder, "1.2.0.md");
        var (exit, output) = Run("New-ReleaseNotes.ps1", "-Version 1.2.0 -Path \"" + changelog + "\" -OutFile \"" + notes + "\"");
        Assert.True(exit == 0, output);

        var text = File.ReadAllText(notes);
        var lines = File.ReadAllLines(notes);
        Assert.Equal("Endpoint Toolbelt 1.2.0 brings 1 security fix, 2 new features and 1 fix.", lines[0]);
        Assert.Contains("## Security\r\n- Fix a path check in the service (CVE-2026-0001).\r\n", text, StringComparison.Ordinal);
        Assert.Contains("## New\r\n- Analyze disk space.\r\n- Run two tools at once.\r\n", text, StringComparison.Ordinal);
        Assert.DoesNotContain("## Improved", text, StringComparison.Ordinal);
        Assert.True(text.IndexOf("## Security", StringComparison.Ordinal) < text.IndexOf("## New", StringComparison.Ordinal));
        Assert.True(text.IndexOf("## New", StringComparison.Ordinal) < text.IndexOf("## Fixed", StringComparison.Ordinal));
        Assert.Contains("EndpointToolbelt-1.2.0-x64.msi` and its `.sha256` are attached", text, StringComparison.Ordinal);
        Assert.Contains("Get-AuthenticodeSignature", text, StringComparison.Ordinal);
        Assert.Contains(ProductInfo.SourceUrl + "/blob/v1.2.0/docs/deployment.md", text, StringComparison.Ordinal);
        Assert.Contains(ProductInfo.SourceUrl + "/blob/v1.2.0/CHANGELOG.md", text, StringComparison.Ordinal);
        Assert.Contains(ProductInfo.SourceUrl + "/blob/v1.2.0/SECURITY.md", text, StringComparison.Ordinal);
        Assert.Contains("(" + ProductInfo.ProductsUrl + ")", text, StringComparison.Ordinal);
        Assert.True(lines.Length < 30, "the notes have " + lines.Length + " lines");
    }

    [Fact]
    public void Unsigned_notes_say_so_and_leave_out_the_signature_check()
    {
        var changelog = Write(Head + "## [Unreleased]\n\n### Fixed\n\n- A fix.\n\n" + Released);
        var notes = Path.Combine(_folder, "preview.md");
        var (exit, output) = Run("New-ReleaseNotes.ps1", "-Version 1.2.0 -Unreleased -Unsigned -Path \"" + changelog + "\" -OutFile \"" + notes + "\"");
        Assert.True(exit == 0, output);
        var text = File.ReadAllText(notes);
        Assert.StartsWith("Endpoint Toolbelt 1.2.0 brings 1 fix.", text, StringComparison.Ordinal);
        Assert.Contains("The MSI is not signed.", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Get-AuthenticodeSignature", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Release_notes_are_refused_for_a_section_that_breaks_the_format_or_is_missing()
    {
        var changelog = Write(Head + "## [Unreleased]\n\n" + Released);
        var notes = Path.Combine(_folder, "refused.md");
        Assert.NotEqual(0, Run("New-ReleaseNotes.ps1", "-Version 1.0.0 -Path \"" + changelog + "\" -OutFile \"" + notes + "\"").Exit);
        Assert.NotEqual(0, Run("New-ReleaseNotes.ps1", "-Version 9.9.9 -Path \"" + changelog + "\" -OutFile \"" + notes + "\"").Exit);
        Assert.False(File.Exists(notes));
    }

    [Fact]
    public void Release_notes_never_replace_a_file_without_Force()
    {
        var changelog = Write(Head + "## [Unreleased]\n\n## [1.2.0] - 2026-12-05\n\n### Fixed\n\n- A fix.\n\n" + Released);
        var notes = Path.Combine(_folder, "kept.md");
        File.WriteAllText(notes, "published");
        Assert.NotEqual(0, Run("New-ReleaseNotes.ps1", "-Version 1.2.0 -Path \"" + changelog + "\" -OutFile \"" + notes + "\"").Exit);
        Assert.Equal("published", File.ReadAllText(notes));
    }
}

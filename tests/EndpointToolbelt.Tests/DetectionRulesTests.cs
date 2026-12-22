using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.Serialization.Json;
using EndpointToolbelt.App.Core;
using EndpointToolbelt.App.Ui;
using EndpointToolbelt.Engine;
using EndpointToolbelt.Engine.Actions;
using EndpointToolbelt.Engine.Diagnosis;
using EndpointToolbelt.Engine.Ime;
using EndpointToolbelt.Protocol;
using Xunit;

namespace EndpointToolbelt.Tests;

/// <summary>
/// The detection rule check of an app that installs but is not detected: the rules from the IME's
/// policy list (JSON in JSON), each kind and operator checked read-only, near misses within their
/// bounds and names only, the support package's analysis (schema 1.2) and never the live answer,
/// the installer that stopped at once, and the app's finding and post-check for such an app.
/// </summary>
public sealed class DetectionRulesTests : IDisposable
{
    private const string AppId = "11111111-2222-3333-4444-555555555555";
    private const string NotesKey = @"SOFTWARE\Contoso\DetectionRule\ContosoNotes";
    private const string MsiCode = "{00000000-0000-0000-0000-000000000101}";

    private readonly EngineHarness _h = new();
    private FakeDetectionProbe Probe => _h.DetectionProbe;

    public void Dispose()
    {
        var logs = _h.Services.ImePaths.LogsFolder;
        if (Directory.Exists(logs)) { Directory.Delete(logs, true); }
    }

    // --- Helpers ----------------------------------------------------------------------------------

    /// <summary>A JSON string literal of <paramref name="text"/>.</summary>
    private static string Json(string text) => "\"" + text.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";

    private static string RegistryRule(string path, int type = 1, string value = "", int op = 0, string want = null, bool bits32 = false)
        => "{\"Check32BitOn64System\":" + (bits32 ? "true" : "false") + ",\"DetectionType\":" + type.ToString(CultureInfo.InvariantCulture)
            + ",\"Path\":" + Json(path) + ",\"KeyName\":" + Json(value) + ",\"Operator\":" + op.ToString(CultureInfo.InvariantCulture)
            + ",\"DetectionValue\":" + (want == null ? "null" : Json(want)) + "}";

    private static string FileRule(string folder, string item, int type = 1, int op = 0, string want = null, bool bits32 = false)
        => "{\"Check32BitOn64System\":" + (bits32 ? "true" : "false") + ",\"DetectionType\":" + type.ToString(CultureInfo.InvariantCulture)
            + ",\"Path\":" + Json(folder) + ",\"FileOrFolderName\":" + Json(item) + ",\"Operator\":" + op.ToString(CultureInfo.InvariantCulture)
            + ",\"DetectionValue\":" + (want == null ? "null" : Json(want)) + "}";

    private static string MsiRule(string code, int op = 0, string version = "")
        => "{\"ProductCode\":" + Json(code) + ",\"ProductVersionOperator\":" + op.ToString(CultureInfo.InvariantCulture) + ",\"ProductVersion\":" + Json(version) + "}";

    /// <summary>A policy's DetectionRule as the IME logs it: a JSON string of a list whose DetectionText is a JSON string again.</summary>
    private static string DetectionRule(params (int Type, string Body)[] rules)
        => Json("[" + string.Join(",", rules.Select(r => "{\"DetectionType\":" + r.Type.ToString(CultureInfo.InvariantCulture) + ",\"DetectionText\":" + Json(r.Body) + "}")) + "]");

    private static string PolicyList(params (int Type, string Body)[] rules)
        => "Get policies = [{\"Id\":\"" + AppId + "\",\"Name\":\"Contoso Notes\",\"Version\":3,\"Intent\":3,\"DetectionRule\":" + DetectionRule(rules) + "}]";

    private static DetectionPolicy Policy(params (int Type, string Body)[] rules)
    {
        var record = new CmTraceRecord { Message = PolicyList(rules), Utc = new DateTime(2026, 12, 1, 9, 0, 0, DateTimeKind.Utc) };
        return DetectionRules.Policies(new[] { record }, new HashSet<string> { AppId })[AppId];
    }

    private DetectionRules.Context Context(Func<string, string> environment = null) => new()
    {
        Probe = Probe,
        Environment = environment ?? (name => name switch
        {
            "ProgramFiles" => @"C:\Program Files",
            "ProgramFiles(x86)" => @"C:\Program Files (x86)",
            _ => null,
        }),
    };

    private DetectionRuleResult One(int type, string body, DetectionRules.Context context = null)
        => Assert.Single(DetectionRules.Check(Policy((type, body)), context ?? Context()).Rules);

    // --- The policy list --------------------------------------------------------------------------

    [Fact]
    public void The_rules_come_from_the_newest_policy_list_as_json_in_json()
    {
        var older = new CmTraceRecord { Message = PolicyList((0, RegistryRule(@"HKEY_LOCAL_MACHINE\SOFTWARE\Contoso\Old"))), Utc = new DateTime(2026, 11, 30, 9, 0, 0, DateTimeKind.Utc) };
        var newer = new CmTraceRecord
        {
            Message = PolicyList((0, RegistryRule(@"HKEY_LOCAL_MACHINE\" + NotesKey)), (2, FileRule(@"%ProgramFiles%\Contoso\Notes", "Notes.exe")), (1, MsiRule(MsiCode)), (3, "")),
            Utc = new DateTime(2026, 12, 1, 9, 0, 0, DateTimeKind.Utc),
        };
        var noise = new CmTraceRecord { Message = "Get policies = not a list", Utc = new DateTime(2026, 12, 2, 9, 0, 0, DateTimeKind.Utc) };

        var policies = DetectionRules.Policies(new[] { newer, older, noise }, new HashSet<string> { AppId });

        var policy = policies[AppId];
        Assert.Equal(newer.Utc, policy.Utc);
        Assert.Equal(new[] { 0, 2, 1, 3 }, policy.Rules.Select(r => r.Type));
        Assert.Equal(@"HKEY_LOCAL_MACHINE\" + NotesKey, policy.Rules[0].Body.Get("Path").AsText());
        Assert.Equal("Notes.exe", policy.Rules[1].Body.Get("FileOrFolderName").AsText());
        Assert.Equal(MsiCode, policy.Rules[2].Body.Get("ProductCode").AsText());
        Assert.Null(policy.Rules[3].Body);
        Assert.Empty(DetectionRules.Policies(new[] { newer }, new HashSet<string> { "99999999-2222-3333-4444-555555555555" }));
    }

    // --- Registry ---------------------------------------------------------------------------------

    [Fact]
    public void A_registry_rule_checks_hklm_only_and_never_a_per_user_hive()
    {
        Probe.Key(NotesKey).Value(NotesKey, "Version", "REG_SZ", "2.5.0");

        Assert.Equal(DetectionRules.Pass, One(0, RegistryRule(@"HKEY_LOCAL_MACHINE\" + NotesKey)).Result);
        Assert.Equal(DetectionRules.Pass, One(0, RegistryRule(@"HKLM\" + NotesKey, value: "Version")).Result);
        var missingValue = One(0, RegistryRule(@"HKLM\" + NotesKey, value: "Edition"));
        Assert.Equal(DetectionRules.Fail, missingValue.Result);
        Assert.Equal("the key exists, the value does not", missingValue.Found);
        Assert.Equal(DetectionRules.Fail, One(0, RegistryRule(@"HKLM\" + NotesKey, type: 2)).Result);
        Assert.Equal(DetectionRules.Pass, One(0, RegistryRule(@"HKLM\SOFTWARE\Contoso\Gone", type: 2)).Result);

        var user = One(0, RegistryRule(@"HKEY_CURRENT_USER\Software\Contoso\Notes"));
        Assert.Equal(DetectionRules.NotChecked, user.Result);
        Assert.Equal("not checked: a per-user rule", user.Found);
    }

    [Theory]
    [InlineData(3, 1, "2.5.0", "pass")]
    [InlineData(3, 2, "2.5.0", "fail")]
    [InlineData(3, 1, "2.5.1", "fail")]
    [InlineData(5, 1, "2.5", "pass")]
    [InlineData(5, 4, "2.4.9", "pass")]
    [InlineData(5, 5, "2.5.0.0", "pass")]
    [InlineData(5, 8, "2.5.0", "fail")]
    [InlineData(5, 9, "2.5.0", "pass")]
    [InlineData(5, 8, "10.0", "pass")]
    [InlineData(5, 7, "2.5.0", "notChecked")]
    public void String_and_version_rules_use_each_operator(int type, int op, string want, string result)
    {
        Probe.Value(NotesKey, "Version", "REG_SZ", "2.5.0");
        Assert.Equal(result, One(0, RegistryRule(@"HKLM\" + NotesKey, type, "Version", op, want)).Result);
    }

    [Theory]
    [InlineData(1, "7", "pass")]
    [InlineData(2, "7", "fail")]
    [InlineData(4, "6", "pass")]
    [InlineData(5, "8", "fail")]
    [InlineData(8, "8", "pass")]
    [InlineData(9, "6", "fail")]
    public void An_integer_rule_compares_numbers(int op, string want, string result)
    {
        Probe.Value(NotesKey, "Build", "REG_DWORD", 7);
        var rule = One(0, RegistryRule(@"HKLM\" + NotesKey, 4, "Build", op, want));
        Assert.Equal(result, rule.Result);
        Assert.Equal("the value is 7 (REG_DWORD)", rule.Found);
    }

    [Fact]
    public void An_integer_rule_on_a_string_value_compares_the_number_in_it_and_says_so()
    {
        Probe.Value(NotesKey, "Build", "REG_SZ", "7");
        var rule = One(0, RegistryRule(@"HKLM\" + NotesKey, 4, "Build", 1, "7"));
        Assert.Equal(DetectionRules.Pass, rule.Result);
        Assert.Contains("an integer rule on a REG_SZ value: the number in it is compared", rule.Found);

        Probe.Value(NotesKey, "Build", "REG_SZ", "seven");
        Assert.Equal(DetectionRules.Fail, One(0, RegistryRule(@"HKLM\" + NotesKey, 4, "Build", 1, "7")).Result);
    }

    [Fact]
    public void The_32_bit_setting_picks_the_registry_view_and_the_other_view_is_a_near_miss()
    {
        Probe.Key(NotesKey, view32: true);

        Assert.Equal(DetectionRules.Pass, One(0, RegistryRule(@"HKLM\" + NotesKey, bits32: true)).Result);
        var rule = One(0, RegistryRule(@"HKLM\" + NotesKey));
        Assert.Equal(DetectionRules.Fail, rule.Result);
        Assert.Contains(rule.NearMisses, n => n.Contains(NotesKey) && n.Contains("in the 32-bit view (check the rule's 32-bit setting)"));
        Assert.False(rule.NothingThere);

        // On 32-bit Windows there is one view only: the setting changes nothing.
        Probe.Is64BitWindows = false;
        Assert.Equal(DetectionRules.Fail, One(0, RegistryRule(@"HKLM\" + NotesKey, bits32: true)).Result);
    }

    // --- Near misses ------------------------------------------------------------------------------

    [Fact]
    public void A_key_with_a_typo_finds_the_key_that_exists()
    {
        Probe.Key(@"SOFTWARE\Contoso\Intune");
        var rule = One(0, RegistryRule(@"HKLM\SOFTWARE\Contoso\Inune"));
        Assert.Equal(DetectionRules.Fail, rule.Result);
        Assert.Equal(@"HKLM\SOFTWARE\Contoso\Intune (1 typo)", Assert.Single(rule.NearMisses));
        var line = DetectionRules.Line(rule, 1);
        Assert.Equal(@"Rule 1 of 1 fails: registry HKLM\SOFTWARE\Contoso\Inune (exists): the key does not exist; a similar key exists: HKLM\SOFTWARE\Contoso\Intune (1 typo).", line);
    }

    [Fact]
    public void Typos_on_two_levels_are_found_together()
    {
        Probe.Key(@"SOFTWARE\Contoso\Intune\DetectionRules");
        var rule = One(0, RegistryRule(@"HKLM\SOFTWARE\Contoso\Inune\DetectionRule"));
        Assert.Equal(@"HKLM\SOFTWARE\Contoso\Intune\DetectionRules (2 typos)", Assert.Single(rule.NearMisses));
    }

    [Fact]
    public void Near_misses_stop_at_four_typos_in_all_and_one_for_a_short_name()
    {
        Probe.Key(NotesKey).Key(@"SOFTWARE\Contoso\Apps");

        // Two levels with two typos each: four in all, found.
        Assert.Single(One(0, RegistryRule(@"HKLM\SOFTWARE\Contoso\DetectionRxlx\ContosoNxtxs")).NearMisses);
        // One more on a third level: five, too far.
        var far = One(0, RegistryRule(@"HKLM\SOFTWARE\Contosx\DetectionRxlx\ContosoNxtxs"));
        Assert.Empty(far.NearMisses);
        Assert.True(far.NothingThere);
        // A name of four characters allows one typo, not two.
        Assert.Single(One(0, RegistryRule(@"HKLM\SOFTWARE\Contoso\Appz")).NearMisses);
        Assert.Empty(One(0, RegistryRule(@"HKLM\SOFTWARE\Contoso\Axpz")).NearMisses);
    }

    [Fact]
    public void At_most_five_near_misses_best_first()
    {
        foreach (var name in new[] { "ContosoNotesA", "ContosoNotesB", "ContosoNotesC", "ContosoNotesD", "ContosoNotesE", "ContosoNotesF", "ContosoNotesXY", "ContosoNote" })
        {
            Probe.Key(@"SOFTWARE\Contoso\DetectionRule\" + name);
        }
        var rule = One(0, RegistryRule(@"HKLM\" + NotesKey));
        Assert.Equal(DetectionRules.MaxNearMisses, rule.NearMisses.Count);
        Assert.All(rule.NearMisses, n => Assert.EndsWith("(1 typo)", n));
        Assert.DoesNotContain(rule.NearMisses, n => n.Contains("ContosoNotesXY"));
    }

    [Fact]
    public void The_search_stops_at_its_count_and_time_limits()
    {
        Probe.Key(@"SOFTWARE\Contoso\Intune");
        var counted = Context();
        counted.Opened = DetectionRules.MaxOpenedPerApp;
        var check = DetectionRules.Check(Policy((0, RegistryRule(@"HKLM\SOFTWARE\Contoso\Inune"))), counted);
        Assert.Empty(check.Rules[0].NearMisses);
        Assert.True(check.CutShort);
        Assert.Equal(0, Probe.Listings);

        var timed = Context();
        timed.OutOfTime = () => Probe.Listings >= 1;
        check = DetectionRules.Check(Policy((0, RegistryRule(@"HKLM\SOFTWARE\Contoso\Inune"))), timed);
        Assert.True(check.CutShort);
        Assert.Equal(1, Probe.Listings);
        Assert.Empty(check.Rules[0].NearMisses);
    }

    [Fact]
    public void A_near_miss_names_keys_and_value_names_never_their_data()
    {
        Probe.Value(@"SOFTWARE\Contoso\Intune", "Version", "REG_SZ", "9.9.9-private");
        Probe.Value(NotesKey, "Verison", "REG_SZ", "8.8.8-private");
        var key = One(0, RegistryRule(@"HKLM\SOFTWARE\Contoso\Inune", 3, "Version", 1, "1.0"));
        Assert.Equal(@"HKLM\SOFTWARE\Contoso\Intune (1 typo, holds the value Version (REG_SZ))", Assert.Single(key.NearMisses));
        var value = One(0, RegistryRule(@"HKLM\" + NotesKey, 3, "Version", 1, "1.0"));
        Assert.Equal("value name", value.NearMissWord);
        Assert.Equal("Verison (1 typo, REG_SZ)", Assert.Single(value.NearMisses));

        var all = string.Join(" ", new[] { key, value }.SelectMany(r => new[] { r.What, r.Found }.Concat(r.NearMisses)));
        Assert.DoesNotContain("private", all);
    }

    // --- File, MSI and script --------------------------------------------------------------------

    [Fact]
    public void A_file_rule_expands_variables_and_a_32_bit_rule_reads_program_files_x86()
    {
        Probe.Path(@"C:\Program Files (x86)\Contoso\Notes\Notes.exe", DetectionPathKind.File);
        Probe.Versions[@"C:\Program Files (x86)\Contoso\Notes\Notes.exe"] = new Version(2, 5, 0, 0);

        Assert.Equal(DetectionRules.Pass, One(2, FileRule(@"%ProgramFiles%\Contoso\Notes", "Notes.exe", bits32: true)).Result);
        var version = One(2, FileRule(@"%ProgramFiles%\Contoso\Notes", "Notes.exe", 4, 5, "2.4", bits32: true));
        Assert.Equal(DetectionRules.Pass, version.Result);
        Assert.Equal("the file's version is 2.5.0.0", version.Found);
        Assert.Equal(DetectionRules.Fail, One(2, FileRule(@"%ProgramFiles%\Contoso\Notes", "Notes.exe", 4, 1, "3.0", bits32: true)).Result);

        // The same rule without the 32-bit setting looks in Program Files, where it is not.
        var wrongView = One(2, FileRule(@"%ProgramFiles%\Contoso\Notes", "Notes.exe"));
        Assert.Equal(DetectionRules.Fail, wrongView.Result);
        Assert.Equal("it does not exist", wrongView.Found);
    }

    [Fact]
    public void A_file_rule_finds_a_near_path_follows_no_link_and_skips_per_user_paths()
    {
        Probe.Path(@"C:\Program Files\Contoso\Notes\Notes.exe", DetectionPathKind.File);
        var near = One(2, FileRule(@"%ProgramFiles%\Contoso\Note", "Notes.exe"));
        Assert.Equal(DetectionRules.Fail, near.Result);
        Assert.Equal(@"C:\Program Files\Contoso\Notes\Notes.exe (1 typo)", Assert.Single(near.NearMisses));

        Probe.Path(@"C:\Program Files\Contoso\Linked", DetectionPathKind.Link);
        var link = One(2, FileRule(@"%ProgramFiles%\Contoso\Linked", "Notes.exe"));
        Assert.Equal(DetectionRules.NotChecked, link.Result);
        Assert.Contains("link", link.Found);

        var user = One(2, FileRule(@"%LOCALAPPDATA%\Contoso", "Notes.exe"));
        Assert.Equal(DetectionRules.NotChecked, user.Result);
        Assert.Equal("not checked: a per-user rule", user.Found);

        // Only "exists" and "version" are compared.
        Assert.Equal(DetectionRules.NotChecked, One(2, FileRule(@"%ProgramFiles%\Contoso\Notes", "Notes.exe", 2)).Result);
        Assert.Equal(DetectionRules.NotChecked, One(2, FileRule(@"%ProgramFiles%\Contoso\Gone", "Notes.exe", 5)).Result);
    }

    [Fact]
    public void An_msi_rule_reads_windows_installer_and_a_script_rule_uses_its_last_run()
    {
        Probe.Products[MsiCode] = new DetectionMsiProduct { State = 5, Version = "2.5.0" };
        Assert.Equal(DetectionRules.Pass, One(1, MsiRule(MsiCode)).Result);
        Assert.Equal(DetectionRules.Pass, One(1, MsiRule(MsiCode, 5, "2.5")).Result);
        Assert.Equal(DetectionRules.Fail, One(1, MsiRule(MsiCode, 4, "2.5")).Result);
        var unknown = One(1, MsiRule("{00000000-0000-0000-0000-000000000102}"));
        Assert.Equal(DetectionRules.Fail, unknown.Result);
        Assert.True(unknown.NothingThere);
        Assert.Equal(DetectionRules.NotChecked, One(1, MsiRule("not a code")).Result);

        var context = Context();
        Assert.Equal(DetectionRules.NotChecked, One(3, "", context).Result);
        context.ScriptRun = new ImeDetectionRun { AppId = AppId, ExitCode = 0, OutputLength = 0 };
        var script = One(3, "", context);
        Assert.Equal(DetectionRules.Fail, script.Result);
        Assert.Equal("its last run exited with code 0 and wrote no output", script.Found);

        // A run PowerShell refused never checked anything: the refusal is what the rule says.
        context.ScriptRun = new ImeDetectionRun { AppId = AppId, ExitCode = 1, OutputLength = 2, ErrorLength = 667, Refusal = "unsigned" };
        var refused = One(3, "", context);
        Assert.Equal(DetectionRules.NotChecked, refused.Result);
        Assert.StartsWith("Windows PowerShell refused to run the script from this file (the detection script, or the requirement script, which uses the same file name): the script is not signed", refused.Found);
    }

    [Fact]
    public void At_most_ten_rules_each_text_at_most_300_characters()
    {
        var rules = Enumerable.Range(0, 12).Select(i => (0, RegistryRule(@"HKLM\SOFTWARE\Contoso\" + new string('x', 400) + i.ToString(CultureInfo.InvariantCulture)))).ToArray();
        var check = DetectionRules.Check(Policy(rules), Context());
        Assert.Equal(12, check.Total);
        Assert.Equal(DetectionRules.MaxRules, check.Rules.Count);
        Assert.All(check.Rules, r => Assert.True(r.What.Length <= DetectionRules.MaxText));
        Assert.StartsWith("Rule 1 of 12 fails", check.Lines()[0]);
    }

    // --- The installer that stopped at once --------------------------------------------------------

    private static DetectionCheck NothingFound()
    {
        var check = new DetectionCheck { AppId = AppId, Total = 1 };
        check.Rules.Add(new DetectionRuleResult { Index = 1, Kind = "registry", Result = DetectionRules.Fail, NothingThere = true, ParentMissing = true });
        return check;
    }

    [Fact]
    public void Nothing_is_found_only_when_the_search_was_not_cut_short_and_the_parent_is_gone_too()
    {
        // A key whose parent exists, and one whose parent does not.
        Probe.Key(@"SOFTWARE\Contoso");
        var parentThere = DetectionRules.Check(Policy((0, RegistryRule(@"HKLM\SOFTWARE\Contoso\ContosoNotes"))), Context());
        Assert.True(parentThere.NothingFound);
        Assert.False(parentThere.Rules[0].ParentMissing);
        Assert.False(parentThere.NothingNear);
        var parentGone = DetectionRules.Check(Policy((0, RegistryRule(@"HKLM\SOFTWARE\ContosoRetired\ContosoNotes"))), Context());
        Assert.True(parentGone.Rules[0].ParentMissing);
        Assert.True(parentGone.NothingNear);

        // The same rule with the listing limit reached: the search proves nothing.
        var counted = Context();
        counted.Opened = DetectionRules.MaxOpenedPerApp;
        var cut = DetectionRules.Check(Policy((0, RegistryRule(@"HKLM\SOFTWARE\ContosoRetired\ContosoNotes"))), counted);
        Assert.True(cut.CutShort);
        Assert.False(cut.NothingFound);
        Assert.Null(InstallerStoppedAtOnce.Seconds(Attempt(2), cut));

        // A file rule: its folder there, or gone.
        Probe.Path(@"C:\Program Files\Contoso", DetectionPathKind.Folder);
        Assert.False(One(2, FileRule(@"%ProgramFiles%\Contoso", "Notes.exe")).ParentMissing);
        Assert.True(One(2, FileRule(@"%ProgramFiles%\ContosoRetired", "Notes.exe")).ParentMissing);
    }

    private static ImeAppAttempt Attempt(double seconds, string exit = "0", bool? detected = false)
    {
        var start = new DateTime(2026, 12, 1, 9, 0, 0, DateTimeKind.Utc);
        return new ImeAppAttempt { AppId = AppId, InstallStartUtc = start, InstallDoneUtc = start.AddSeconds(seconds), ExitCode = exit, Detected = detected };
    }

    [Fact]
    public void An_installer_that_stopped_within_seconds_with_nothing_there_is_said_so()
    {
        Assert.Equal(3, InstallerStoppedAtOnce.Seconds(Attempt(3.4), NothingFound()));
        Assert.Equal(InstallerStoppedAtOnce.MaxSeconds, InstallerStoppedAtOnce.Seconds(Attempt(InstallerStoppedAtOnce.MaxSeconds), NothingFound()));
    }

    [Fact]
    public void An_installer_that_ran_longer_failed_or_left_something_is_not()
    {
        Assert.Null(InstallerStoppedAtOnce.Seconds(Attempt(InstallerStoppedAtOnce.MaxSeconds + 1), NothingFound()));
        Assert.Null(InstallerStoppedAtOnce.Seconds(Attempt(2, exit: "1603"), NothingFound()));
        Assert.Null(InstallerStoppedAtOnce.Seconds(Attempt(2, detected: true), NothingFound()));
        Assert.Null(InstallerStoppedAtOnce.Seconds(new ImeAppAttempt { AppId = AppId, InstallDoneUtc = DateTime.UtcNow, ExitCode = "0" }, NothingFound()));
        Assert.Null(InstallerStoppedAtOnce.Seconds(Attempt(2), null));
        var near = NothingFound();
        near.Rules[0].NothingThere = false;
        Assert.Null(InstallerStoppedAtOnce.Seconds(Attempt(2), near));
        var partly = NothingFound();
        partly.Total = 2;
        Assert.Null(InstallerStoppedAtOnce.Seconds(Attempt(2), partly));
        // A fast installer that wrote next to where the rule looks (the key's parent exists) is not blamed.
        var close = NothingFound();
        close.Rules[0].ParentMissing = false;
        Assert.Null(InstallerStoppedAtOnce.Seconds(Attempt(2), close));
        var cut = NothingFound();
        cut.CutShort = true;
        Assert.Null(InstallerStoppedAtOnce.Seconds(Attempt(2), cut));
    }

    // --- The app diagnosis record ------------------------------------------------------------------

    private static string ImeLine(string message, DateTime utc)
    {
        var local = utc.ToLocalTime();
        return "<![LOG[" + message + "]LOG]!><time=\"" + local.ToString("HH:mm:ss.fffffff", CultureInfo.InvariantCulture) + "\" date=\"" +
            local.ToString("M-d-yyyy", CultureInfo.InvariantCulture) + "\" component=\"AppWorkload\" context=\"\" type=\"1\" thread=\"3\" file=\"\">\r\n";
    }

    [Fact]
    public void The_app_diagnosis_record_carries_each_rule_of_an_app_installed_but_not_detected()
    {
        var now = DateTime.UtcNow;
        _h.Clock.UtcNow = now;
        EngineAppDiagnosisTests.AddApp(_h.Registry, EngineAppDiagnosisTests.Device, AppId, 3, intent: 3, state: 5000, code: AppState.NotDetectedCode - 4294967296L);
        Directory.CreateDirectory(_h.Services.ImePaths.LogsFolder);
        File.WriteAllText(Path.Combine(_h.Services.ImePaths.LogsFolder, "AppWorkload.log"),
            ImeLine(PolicyList((0, RegistryRule(@"HKEY_LOCAL_MACHINE\SOFTWARE\Contoso\Inune"))), now.AddHours(-1)));
        Probe.Key(@"SOFTWARE\Contoso\Intune");

        var run = _h.NewRun("diag0001", "DiagnoseApps");
        Assert.Equal(EngineExitCode.Success, new DiagnoseAppsHandler().Run(run));

        var app = Assert.Single(_h.Records("app-diagnosis"));
        Assert.Equal("PACKAGING", app.Str("verdict"));
        Assert.Equal(@"Rule 1 of 1 fails: registry HKLM\SOFTWARE\Contoso\Inune (exists): the key does not exist; a similar key exists: HKLM\SOFTWARE\Contoso\Intune (1 typo).", app.Str("rules"));
        Assert.Equal("1", app.Str("rulestotal"));
        Assert.False(string.IsNullOrEmpty(app.Str("rulesutc")));
    }

    [Fact]
    public void A_policy_list_of_several_megabytes_on_one_line_far_from_the_end_of_the_log_is_read()
    {
        var now = DateTime.UtcNow;
        _h.Clock.UtcNow = now;
        // A tenant with many apps: the IME writes the whole list as one line of several MB, and more
        // than the list's own size of other records follows it in the same file.
        var others = string.Join(",", Enumerable.Range(0, 6000).Select(i =>
            "{\"Id\":\"" + i.ToString("x8", CultureInfo.InvariantCulture) + "-0000-0000-0000-000000000000\",\"Name\":\"Contoso App " + i.ToString(CultureInfo.InvariantCulture)
            + "\",\"Version\":1,\"Intent\":3,\"DetectionRule\":" + DetectionRule((0, RegistryRule(@"HKEY_LOCAL_MACHINE\SOFTWARE\Contoso\App" + i.ToString(CultureInfo.InvariantCulture)))) + ",\"InstallCommandLine\":\"" + new string('x', 400) + "\"}"));
        var wanted = "{\"Id\":\"" + AppId + "\",\"Name\":\"Contoso Notes\",\"Version\":3,\"Intent\":3,\"DetectionRule\":" + DetectionRule((0, RegistryRule(@"HKEY_LOCAL_MACHINE\" + NotesKey))) + "}";
        var list = "Get policies = [" + others + "," + wanted + "]";
        Assert.True(list.Length > 4 * 1024 * 1024);
        var log = new System.Text.StringBuilder();
        log.Append(ImeLine("Before the list", now.AddHours(-2)));
        log.Append(ImeLine(list, now.AddHours(-2)));
        var filler = ImeLine("[Win32App] other work " + new string('y', 200), now.AddHours(-1));
        while (log.Length < list.Length + 5 * 1024 * 1024) { log.Append(filler); }
        Directory.CreateDirectory(_h.Services.ImePaths.LogsFolder);
        File.WriteAllText(Path.Combine(_h.Services.ImePaths.LogsFolder, "AppWorkload.log"), log.ToString());

        var policies = DetectionRules.ReadPolicies(_h.NewRun(), new[] { AppId }, 30);

        var policy = policies[AppId];
        Assert.Equal(@"HKEY_LOCAL_MACHINE\" + NotesKey, Assert.Single(policy.Rules).Body.Get("Path").AsText());
    }

    // --- The support package's analysis and the live answer ------------------------------------------

    private static AppStateReadout PackagingApps(DateTime now)
    {
        var apps = new AppStateReadout { Present = true, Scopes = 1 };
        apps.Rows.Add(new AppStateRow
        {
            AppId = AppId, ScopeId = AppState.DeviceScopeId, ScopeRef = "Device", Verdict = "PACKAGING", Intent = "Required", Name = "Contoso Notes",
            Revision = 3, ErrorCode = "0x87D1041C", KeyWrittenUtc = now.AddHours(-1),
        });
        return apps;
    }

    private Dictionary<string, DetectionCheck> Checks()
    {
        Probe.Key(@"SOFTWARE\Contoso\Intune");
        var check = DetectionRules.Check(Policy((0, RegistryRule(@"HKLM\SOFTWARE\Contoso\Inune"))), Context());
        return new Dictionary<string, DetectionCheck> { [AppId] = check };
    }

    [Fact]
    public void The_package_analysis_carries_the_rules_on_a_detection_issue_and_the_live_answer_never()
    {
        var now = DateTime.UtcNow;
        _h.Clock.UtcNow = now;
        var checks = Checks();

        var package = DeviceDiagnosis.Read(_h.NewRun(), PackagingApps(now), new string('a', 32), forPackage: true, ruleChecks: checks);
        var issue = Assert.Single(package.Issues, i => i.SubjectKey == "app:" + AppId + ":device");
        Assert.Equal(DiagnosisIssueTypes.Win32Detection, issue.Type);
        Assert.Equal("Contoso Notes", issue.Name);
        Assert.Equal(DiagnosisNextKinds.Support, issue.Next.Kind);
        var rule = Assert.Single(issue.DetectionRules);
        Assert.Equal(1, rule.Index);
        Assert.Equal("registry", rule.Kind);
        Assert.Equal("fail", rule.Result);
        Assert.Equal("the key does not exist", rule.Found);
        Assert.Equal(@"HKLM\SOFTWARE\Contoso\Intune (1 typo)", Assert.Single(rule.NearMisses));
        Assert.Equal("2026-12-01T09:00:00.0000000Z", issue.DetectionRulesUtc);
        Assert.Contains("\"detectionRules\"", System.Text.Encoding.UTF8.GetString(DiagnosisJson.Serialize(package)));

        // The live answer, which any caller of the pipe can ask for: no rule, no issue made for one.
        var live = DeviceDiagnosis.Read(_h.NewRun(), PackagingApps(now), new string('b', 32), ruleChecks: checks);
        Assert.DoesNotContain(live.Issues, i => i.DetectionRules != null || i.SubjectKey == "app:" + AppId + ":device");
        var json = System.Text.Encoding.UTF8.GetString(DiagnosisJson.Serialize(live));
        Assert.DoesNotContain("detectionRules", json);
        Assert.DoesNotContain("Contoso", json);
    }

    // --- Schema 1.2 ---------------------------------------------------------------------------------

    [Fact]
    public void Schema_1_2_adds_detection_rules_and_a_reader_of_an_earlier_minor_still_reads_it()
    {
        Assert.Equal("1.2", DiagnosisContract.SchemaVersion);
        Assert.True(DiagnosisContract.SupportsSchema("1.1"));
        Assert.True(DiagnosisContract.SupportsSchema("1.2"));
        Assert.False(DiagnosisContract.SupportsSchema("2.0"));
        var analysis = new DiagnosisAnalysis
        {
            Header = new DiagnosisHeader { AnalysisId = new string('a', 32), Status = "complete", Scope = "device" },
            Issues = new List<DiagnosisIssue>
            {
                new()
                {
                    SubjectKey = "app:" + AppId + ":device", Type = DiagnosisIssueTypes.Win32Detection, Name = "Contoso Notes",
                    DetectionRulesUtc = "2026-12-01T09:00:00.0000000Z",
                    DetectionRules = new List<DiagnosisDetectionRule> { new() { Index = 1, Kind = "registry", What = @"registry HKLM\SOFTWARE\Contoso", Result = "fail", Found = "the key does not exist", NearMisses = new List<string> { @"HKLM\SOFTWARE\Contosoo (1 typo)" } } },
                },
            },
        };
        var bytes = DiagnosisJson.Serialize(analysis);
        var old = (SchemaOneZeroAnalysis)new DataContractJsonSerializer(typeof(SchemaOneZeroAnalysis)).ReadObject(new MemoryStream(bytes));
        Assert.Equal("1.2", old.Header.SchemaVersion);
        Assert.Equal("Contoso Notes", Assert.Single(old.Issues).Name);
        var back = DiagnosisJson.Deserialize(bytes);
        Assert.Equal("fail", Assert.Single(back.Issues[0].DetectionRules).Result);

        // Without rules the member is left out, as in 1.1.
        analysis.Issues[0].DetectionRules = null;
        analysis.Issues[0].DetectionRulesUtc = null;
        Assert.DoesNotContain("detectionRules", System.Text.Encoding.UTF8.GetString(DiagnosisJson.Serialize(analysis)));
    }

    [Fact]
    public void Detection_rules_keep_to_their_closed_lists_and_bounds()
    {
        var many = Enumerable.Range(1, 14).Select(i => new DiagnosisDetectionRule
        {
            Index = i, Kind = i == 2 ? "powershell" : "file", Result = i == 3 ? "maybe" : "fail", What = new string('w', 500) + "\u0007",
            Found = "found", NearMisses = Enumerable.Range(0, 8).Select(n => "near " + n.ToString(CultureInfo.InvariantCulture)).ToList(),
        }).ToList();
        var clean = DiagnosisDetectionRuleBounds.Clean(many);
        // Indexes 1 to 10 only, and index 3 has no known result.
        Assert.Equal(Enumerable.Range(1, 10).Where(i => i != 3), clean.Select(r => r.Index));
        Assert.DoesNotContain(clean, r => r.Index == 3);
        Assert.Equal("other", clean.Single(r => r.Index == 2).Kind);
        Assert.All(clean, r => Assert.Contains(r.Kind, DiagnosisDetectionRuleKinds.All));
        Assert.All(clean, r => Assert.Contains(r.Result, DiagnosisDetectionRuleResults.All));
        Assert.All(clean, r => Assert.Equal(DiagnosisDetectionRuleBounds.MaxText, r.What.Length));
        Assert.All(clean, r => Assert.Equal(DiagnosisDetectionRuleBounds.MaxNearMisses, r.NearMisses.Count));
        Assert.Null(DiagnosisDetectionRuleBounds.Clean(null));
        Assert.Equal(new[] { "registry", "file", "msi", "script", "other" }, DiagnosisDetectionRuleKinds.All);
        Assert.Equal(new[] { "pass", "fail", "notChecked" }, DiagnosisDetectionRuleResults.All);
    }

    [Fact]
    public void The_diagnosis_page_shows_each_rule_in_its_html_and_its_text()
    {
        var device = new DiagnosisAnalysis
        {
            Header = new DiagnosisHeader { AnalysisId = new string('a', 32), Status = "complete", Scope = "device", SchemaVersion = "1.2" },
            Issues = new List<DiagnosisIssue>
            {
                new()
                {
                    SubjectKey = "app:" + AppId + ":device", Type = DiagnosisIssueTypes.Win32Detection, Name = "Contoso Notes", State = "lastFailedStateUnknown",
                    DetectionRules = new List<DiagnosisDetectionRule> { new() { Index = 1, Kind = "registry", What = @"registry HKLM\SOFTWARE\Contoso\Inune (exists)", Result = "fail", Found = "the key does not exist", NearMisses = new List<string> { @"HKLM\SOFTWARE\Contoso\Intune (1 typo)" } } },
                },
            },
        };
        const string Line = @"Rule 1 fails (registry): registry HKLM\SOFTWARE\Contoso\Inune (exists): the key does not exist; similar: HKLM\SOFTWARE\Contoso\Intune (1 typo)";
        Assert.Contains(Line, DiagnosisPage.Text(device, null, TimeZoneInfo.Utc));
        Assert.Contains(HtmlReport.E(Line), DiagnosisPage.Html(device, null, "1.2.1", TimeZoneInfo.Utc));
    }

    // --- The app's finding --------------------------------------------------------------------------

    private static AppEvidence Packaging(string rules = "", int? quick = null, string problem = "", string results = null) => new()
    {
        RulesResultText = results ?? string.Join(",", rules.Split('\n').Where(l => l.Length > 0).Select(l => l.Contains(" fails:") ? "fail" : "pass")),
        DiagnosisId = "diag0001", AppId = AppId, Name = "Contoso Notes", Scope = "device", Intent = "required", Revision = 3, Verdict = "PACKAGING",
        State = "installed, but the detection rule does not find it", Code = "0x87D1041C", ObservedText = "2026-12-01T09:00:00Z",
        RulesText = rules, RulesListText = rules.Length > 0 ? "2026-12-01T08:55:00Z" : "", RulesTotal = rules.Length > 0 ? 2 : null, RulesProblem = problem, QuickStop = quick,
    };

    private const string FailLine = @"Rule 1 of 2 fails: registry HKLM\SOFTWARE\Contoso\Inune (exists): the key does not exist; a similar key exists: HKLM\SOFTWARE\Contoso\Intune (1 typo).";
    private const string PassLine = @"Rule 2 of 2 passes: MSI product {00000000-0000-0000-0000-000000000101} (installed): Windows Installer: installed.";

    [Fact]
    public void The_finding_shows_the_failing_rules_and_gives_it_all_rules()
    {
        var f = AppDecisions.Decide(Packaging(FailLine + "\n" + PassLine), Array.Empty<AppEvidence>(), new DateTime(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc), TimeZoneInfo.Utc);
        Assert.Equal(AppCase.InstalledNotDetected, f.Case);
        Assert.StartsWith("The installer finished, but Intune does not recognize the app", f.Text);
        Assert.Contains(FailLine, f.Evidence);
        Assert.DoesNotContain(PassLine, f.Evidence);
        Assert.Contains(FailLine, f.Record);
        Assert.Contains(PassLine, f.Record);
        var card = f.Card();
        Assert.Contains(FailLine, card.Detail);
        Assert.Contains(PassLine, card.Support);

        // The result field decides which rules fail, never the sentence.
        var byField = AppDecisions.Decide(Packaging(FailLine + "\n" + PassLine, results: "pass,fail"), Array.Empty<AppEvidence>(), new DateTime(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc), TimeZoneInfo.Utc);
        Assert.Contains(PassLine, byField.Evidence);
        Assert.DoesNotContain(FailLine, byField.Evidence);

        var none = AppDecisions.Decide(Packaging(problem: "no policy list of this app in the IME logs of the last 7 days"), Array.Empty<AppEvidence>(), new DateTime(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc), TimeZoneInfo.Utc);
        Assert.Contains("Detection rules not checked: no policy list", none.Record);
        Assert.DoesNotContain(AppDecisions.AvailableRulesHint, none.Record);
        // An app offered in Company Portal: its rules are not logged, but a fixed rule shows at the next check-in.
        var offered = Packaging(problem: "no policy list of this app in the IME logs of the last 7 days");
        offered.Intent = "available";
        var portal = AppDecisions.Decide(offered, Array.Empty<AppEvidence>(), new DateTime(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc), TimeZoneInfo.Utc);
        Assert.Contains(AppDecisions.AvailableRulesHint, portal.Record);
    }

    [Fact]
    public void An_installer_that_stopped_at_once_replaces_only_the_general_text()
    {
        var plain = AppDecisions.Decide(Packaging(FailLine), Array.Empty<AppEvidence>(), new DateTime(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc), TimeZoneInfo.Utc);
        var quick = AppDecisions.Decide(Packaging(FailLine, quick: 2), Array.Empty<AppEvidence>(), new DateTime(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc), TimeZoneInfo.Utc);
        Assert.StartsWith("The installer ended with success within 2 seconds, and nothing the app's detection rules look for exists", quick.Text);
        Assert.Contains("check that the app's package and its install command are complete", quick.Text);
        Assert.Equal(plain.Title, quick.Title);
        Assert.Equal(plain.NextText, quick.NextText);
        Assert.Equal(plain.Support, quick.Support);
        Assert.Equal(plain.Severity, quick.Severity);
        Assert.Equal(AppDecisions.InstallerStoppedText(0), AppDecisions.InstallerStoppedText(1));
        Assert.Contains("within 1 second,", AppDecisions.InstallerStoppedText(0));
    }

    [Fact]
    public void The_engine_record_reads_the_rules_and_drops_what_does_not_fit()
    {
        var json = "{\"type\":\"app-diagnosis\",\"utc\":\"2026-12-01T10:00:00.000Z\",\"diagnosis\":\"diag0001\",\"app\":\"" + AppId + "\",\"verdict\":\"PACKAGING\","
            + "\"rules\":\"" + string.Join("\\n", Enumerable.Range(1, 12).Select(i => "Rule " + i.ToString(CultureInfo.InvariantCulture) + " of 12 fails: " + new string('x', 400))) + "\","
            + "\"rulesresult\":\"fail,pass,maybe\",\"rulesutc\":\"2026-12-01T08:55:00Z\",\"rulestotal\":12,\"rulesproblem\":\"\",\"quickstop\":-4}";
        var app = EngineRecord.Parse(json).App;
        Assert.Equal(AppEvidence.MaxRules, app.RuleLines.Count);
        Assert.All(app.RuleLines, l => Assert.True(l.Length <= AppEvidence.MaxRuleText));
        Assert.Null(app.QuickStop);
        Assert.Equal(12, app.RulesTotal);
        Assert.Equal(new[] { "fail", "pass", "" }, app.RuleResults);
        Assert.Equal(new DateTime(2026, 12, 1, 8, 55, 0, DateTimeKind.Utc), app.RulesListUtc);
    }

    // --- The post-check -----------------------------------------------------------------------------

    private static AppDiagnosis Diagnosis(string id, DateTime at, AppEvidence app)
    {
        app.DiagnosisId = id;
        var records = new List<EngineRecord>
        {
            new() { Type = "app-diagnosis", App = app, Utc = at },
            new() { Type = "apps-diagnosis", Closing = new DiagnosisClose { Present = true, Records = 1, Listed = 1, UserScope = true }, Utc = at },
            new() { Type = "summary", Exit = 0, Utc = at },
        };
        var outcome = new RunOutcome { Action = ToolbeltAction.DiagnoseApps, RunId = id, Result = ResultCode.Completed, ExitCode = 0 }.With(records);
        return AppDecisions.From(outcome, at, TimeZoneInfo.Utc);
    }

    [Fact]
    public void After_a_step_an_app_whose_package_needs_fixing_keeps_its_own_finding_not_awaiting_evidence()
    {
        var t0 = new DateTime(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc);
        var before = Diagnosis("diag0001", t0, Packaging(FailLine));
        Assert.Contains(PostCheck.Retried(before), a => a.App.AppId == AppId);
        var remedy = PostCheck.Remedy(before.Apps[0], RemedyKind.RetryAppsAndPolicies, t0.AddMinutes(5), "S-1-5-21-1000-1000-1000-1001", "ab12cd34");

        // Right after the step, before any newer diagnosis: awaiting evidence, as for any app.
        var waiting = PostCheck.Overlay(before, new[] { remedy }, t0.AddMinutes(6), TimeZoneInfo.Utc).Apps.Single();
        Assert.Equal(PostCheckState.AwaitingEvidence, waiting.AfterRemedy);
        Assert.Equal(PostCheckReason.NotCheckedYet, waiting.AfterRemedyReason);
        Assert.Equal((PostCheckState.AwaitingEvidence, PostCheckReason.NotCheckedYet), (PostCheck.Compare(remedy, before).State, PostCheck.Compare(remedy, before).Reason));

        // A newer diagnosis with the same, unchanged record: the app keeps its own finding.
        var again = Diagnosis("diag0002", t0.AddMinutes(30), Packaging(FailLine));
        var shown = PostCheck.Overlay(again, new[] { remedy }, t0.AddMinutes(31), TimeZoneInfo.Utc).Apps.Single();
        Assert.Equal(PostCheckReason.PackageUnchanged, shown.AfterRemedyReason);
        Assert.NotEqual(PostCheckState.AwaitingEvidence, shown.AfterRemedy);
        Assert.Equal(again.Apps[0].Title, shown.Title);
        Assert.Equal(again.Apps[0].Text, shown.Text);
        Assert.Equal(again.Apps[0].NextText, shown.NextText);
        Assert.Equal(AppDecisions.Word(again.Apps[0]), PostCheck.Word(shown));
        Assert.NotEqual("Awaiting evidence", PostCheck.Word(shown));
        Assert.Contains("until its package or detection rule is fixed in Intune", shown.Evidence);
        Assert.True(shown.NeedsAttention);

        var (state, reason, _) = PostCheck.Compare(remedy, again);
        Assert.Equal((PostCheckState.Failed, PostCheckReason.PackageUnchanged), (state, reason));
        var checkedNow = PostCheck.Check(new[] { remedy }, again, t0.AddMinutes(30));
        var (text, _) = PostCheck.Status(checkedNow);
        Assert.Contains("Still not detected: Contoso Notes; its package needs fixing in Intune.", text);
        Assert.DoesNotContain("Awaiting evidence", text);
        Assert.DoesNotContain("Failed again", text);
        Assert.Contains("Still not detected", PostCheck.TicketLine(PostCheck.Overlay(again, new[] { remedy }, t0.AddMinutes(30), TimeZoneInfo.Utc).Apps.Single(), TimeZoneInfo.Utc));
    }

    [Fact]
    public void Another_app_after_a_step_still_awaits_evidence()
    {
        var t0 = new DateTime(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc);
        var app = Packaging();
        app.Verdict = "RETRY-HELPS";
        app.Code = "0x80070643";
        var before = Diagnosis("diag0001", t0, app);
        var remedy = PostCheck.Remedy(before.Apps[0], RemedyKind.RetryAppsAndPolicies, t0.AddMinutes(5), "S-1-5-21-1000-1000-1000-1001", "ab12cd34");
        var shown = PostCheck.Overlay(before, new[] { remedy }, t0.AddMinutes(6), TimeZoneInfo.Utc).Apps.Single();
        Assert.Equal(PostCheckState.AwaitingEvidence, shown.AfterRemedy);
        Assert.Equal("Awaiting evidence", PostCheck.Word(shown));
    }

    // --- Edges ------------------------------------------------------------------------------------

    [Fact]
    public void Apps_beyond_the_cap_say_why_they_have_no_rules()
    {
        var apps = Enumerable.Range(1, DetectionRules.MaxApps + 2)
            .Select(i => ("00000000-0000-0000-0000-" + i.ToString("D12", CultureInfo.InvariantCulture), 1)).ToList();
        var checks = DetectionRules.CheckApps(_h.NewRun(), apps);
        Assert.Equal(DetectionRules.MaxApps + 2, checks.Count);
        Assert.Equal("not checked: more apps than one diagnosis checks", checks[apps[DetectionRules.MaxApps].Item1].Problem);
        Assert.StartsWith("no policy list", checks[apps[0].Item1].Problem);
    }

    [Fact]
    public void A_32_bit_file_rule_sees_the_paths_a_32_bit_process_sees()
    {
        string Env(string name) => name switch
        {
            "windir" => @"C:\Windows",
            "ProgramFiles" => @"C:\Program Files",
            "ProgramFiles(x86)" => @"C:\Program Files (x86)",
            _ => null,
        };
        Assert.Equal(@"C:\Windows\SysWOW64\contoso.dll", DetectionRules.ExpandPath(@"%windir%\System32\contoso.dll", true, Env, out _));
        Assert.Equal(@"C:\Windows\SysWOW64", DetectionRules.ExpandPath(@"C:\Windows\System32", true, Env, out _));
        Assert.Equal(@"C:\Windows\System32\drivers\etc\hosts", DetectionRules.ExpandPath(@"%windir%\System32\drivers\etc\hosts", true, Env, out _));
        Assert.Equal(@"C:\Windows\System32\spool\contoso", DetectionRules.ExpandPath(@"%windir%\System32\spool\contoso", true, Env, out _));
        Assert.Equal(@"C:\Windows\System32\contoso.dll", DetectionRules.ExpandPath(@"%windir%\Sysnative\contoso.dll", true, Env, out _));
        Assert.Equal(@"C:\Windows\System32\contoso.dll", DetectionRules.ExpandPath(@"%windir%\System32\contoso.dll", false, Env, out _));
        Assert.Equal(@"C:\Program Files (x86)\Contoso;C:\Program Files (x86)\Contoso", DetectionRules.ExpandPath(@"%ProgramFiles%\Contoso;%PROGRAMFILES%\Contoso", true, Env, out _));
    }

    [Fact]
    public void A_key_that_cannot_be_read_is_not_checked_and_an_unset_default_value_is_said_so()
    {
        Probe.Key(NotesKey);
        Probe.UnreadableKeys.Add(NotesKey);
        var denied = One(0, RegistryRule(@"HKLM\" + NotesKey));
        Assert.Equal(DetectionRules.NotChecked, denied.Result);
        Assert.Equal("not checked: the key could not be read", denied.Found);
        Probe.UnreadableKeys.Clear();

        var unset = One(0, RegistryRule(@"HKLM\" + NotesKey, 3, "", 1, "2.5"));
        Assert.Equal(DetectionRules.Fail, unset.Result);
        Assert.Equal("the key's default value is not set", unset.Found);
        Probe.Value(NotesKey, "", "REG_SZ", "2.5");
        Assert.Equal(DetectionRules.Pass, One(0, RegistryRule(@"HKLM\" + NotesKey, 3, "", 1, "2.5")).Result);
    }

    [Fact]
    public void A_qword_above_the_signed_range_reads_as_the_unsigned_number_windows_stores()
    {
        Probe.Value(NotesKey, "Build", "REG_QWORD", unchecked((long)18446744073709551615UL));
        var rule = One(0, RegistryRule(@"HKLM\" + NotesKey, 4, "Build", 4, "1"));
        Assert.Equal(DetectionRules.Pass, rule.Result);
        Assert.Equal("the value is 18446744073709551615 (REG_QWORD)", rule.Found);
    }

    [Fact]
    public void A_rule_index_outside_the_bounds_is_left_out()
    {
        var clean = DiagnosisDetectionRuleBounds.Clean(new[]
        {
            new DiagnosisDetectionRule { Index = 0, Kind = "file", Result = "fail" },
            new DiagnosisDetectionRule { Index = 11, Kind = "file", Result = "fail" },
            new DiagnosisDetectionRule { Index = 3, Kind = "file", Result = "fail" },
        });
        Assert.Equal(3, Assert.Single(clean).Index);
    }

    [Fact]
    public void The_version_resource_is_read_from_the_open_file_as_windows_reads_it()
    {
        foreach (var path in new[] { typeof(DetectionRules).Assembly.Location, Path.Combine(Environment.SystemDirectory, "kernel32.dll") })
        {
            var info = System.Diagnostics.FileVersionInfo.GetVersionInfo(path);
            using var stream = File.OpenRead(path);
            Assert.Equal(new Version(info.FileMajorPart, info.FileMinorPart, info.FileBuildPart, info.FilePrivatePart), PeVersion.Read(stream));
        }
        using var text = new MemoryStream(System.Text.Encoding.ASCII.GetBytes(new string('x', 4096)));
        Assert.Null(PeVersion.Read(text));
        var machine = new MachineDetectionProbe();
        Assert.Equal(typeof(DetectionRules).Assembly.GetName().Version.Major, machine.FileVersion(typeof(DetectionRules).Assembly.Location)?.Major);
    }

    [Fact]
    public void A_damaged_or_hostile_pe_file_gives_no_version_and_no_exception()
    {
        var good = File.ReadAllBytes(typeof(DetectionRules).Assembly.Location);
        var pe = BitConverter.ToInt32(good, 0x3C);
        Version Read(byte[] bytes) { using var stream = new MemoryStream(bytes); return PeVersion.Read(stream); }
        byte[] With(Action<byte[]> change) { var copy = (byte[])good.Clone(); change(copy); return copy; }

        Assert.NotNull(Read(good));
        Assert.Null(Read(good.Take(pe + 30).ToArray()));
        Assert.Null(Read(good.Take(1024).ToArray()));
        Assert.Null(Read(With(b => BitConverter.GetBytes(0x7FFFFFF0).CopyTo(b, 0x3C))));
        Assert.Null(Read(With(b => BitConverter.GetBytes(-8).CopyTo(b, 0x3C))));
        Assert.Null(Read(With(b => BitConverter.GetBytes((ushort)0).CopyTo(b, pe + 6))));
        Assert.Null(Read(With(b => BitConverter.GetBytes(ushort.MaxValue).CopyTo(b, pe + 6))));
        _ = Read(With(b => BitConverter.GetBytes(ushort.MaxValue).CopyTo(b, pe + 20)));
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool CreateHardLink(string fileName, string existingFileName, IntPtr securityAttributes);

    [Fact]
    public void A_file_with_a_second_hard_link_gives_no_version()
    {
        var folder = Path.Combine(Path.GetTempPath(), "contoso-detect-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var file = Path.Combine(folder, "Contoso.App.exe");
            File.Copy(typeof(DetectionRules).Assembly.Location, file);
            var machine = new MachineDetectionProbe();
            Assert.NotNull(machine.FileVersion(file));

            var link = Path.Combine(folder, "Contoso.Linked.exe");
            Assert.True(CreateHardLink(link, file, IntPtr.Zero));
            Assert.Null(machine.FileVersion(file));
            Assert.Null(machine.FileVersion(link));

            File.Delete(link);
            Assert.NotNull(machine.FileVersion(file));
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }
}

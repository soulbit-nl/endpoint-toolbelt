using System;
using System.Collections.Generic;
using System.Linq;
using EndpointToolbelt.Platform;
using Xunit;

namespace EndpointToolbelt.Tests;

public class PackageCardsTests
{
    private const string Enrollment = @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Enrollments\{11111111-2222-3333-4444-555555555555}";

    private static long _record;

    private const string MdmProvider = "Microsoft-Windows-DeviceManagement-Enterprise-Diagnostics-Provider";

    private static EventText Ev(string channel, int id, int level, params (string Name, string Value)[] fields) => new()
    {
        Channel = channel,
        Provider = MdmProvider,
        Id = id,
        Level = level,
        RecordId = ++_record,
        Fields = fields.Select(f => new KeyValuePair<string, string>(f.Name, f.Value)).ToList(),
    };

    private static IReadOnlyList<RegValue> Registry(string provider = "MS DM Server", string state = "1 (0x00000001)") => new[]
    {
        new RegValue { Key = Enrollment, Name = "ProviderID", Kind = "REG_SZ", Data = provider },
        new RegValue { Key = Enrollment, Name = "EnrollmentState", Kind = "REG_DWORD", Data = state },
        new RegValue { Key = Enrollment + @"\FirstSync", Name = "IsSyncDone", Kind = "REG_DWORD", Data = "1 (0x00000001)" },
        Esp(@"Setup\Apps\Tracking\Sidecar\Win32App_Contoso", "3"),
    };

    private static RegValue Esp(string item, string state) => new()
    {
        Key = @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\Autopilot\EnrollmentStatusTracking\Device\" + item,
        Name = "InstallationState",
        Kind = "REG_DWORD",
        Data = state + " (0x0000000" + state + ")",
    };

    private static Dictionary<string, string> Joined(string value = "YES") => new(StringComparer.OrdinalIgnoreCase) { ["AzureAdJoined"] = value };

    private static PackageEvidence Healthy() => new()
    {
        Dsreg = Joined(),
        Registry = Registry(),
        AutopilotProfile = new Dictionary<string, string> { ["CloudAssignedOobeConfig"] = "1310" },
        Events = new Dictionary<string, IReadOnlyList<EventText>>(StringComparer.OrdinalIgnoreCase)
        {
            [PackageCards.AdminChannel] = new[]
            {
                Ev(PackageCards.AdminChannel, 404, 2, ("CSPURI", "./Device/Vendor/MSFT/Policy/ConfigOperations/ADMXInstall/Receiver/Properties/Policy/FakePolicy/Version"), ("CommandType", "Add")),
                Ev(PackageCards.AdminChannel, 404, 2, ("CSPURI", "./Device/Vendor/MSFT/Office/Installation/{x}/install"), ("CommandType", "Exec")),
                Dated(Ev(PackageCards.AdminChannel, 814, 4, ("CSPURI", "./Device/Vendor/MSFT/Policy/Config/Contoso/Setting")), new DateTime(2026, 12, 17, 9, 0, 0, DateTimeKind.Utc)),
            },
            [PackageCards.SyncChannel] = new[]
            {
                Ev(PackageCards.SyncChannel, 208, 4),
                Ev(PackageCards.SyncChannel, 209, 4, ("HRESULT", "0x00000000")),
            },
            [PackageCards.AutopilotChannel] = new[] { Ev(PackageCards.AutopilotChannel, 100, 4) },
        },
    };

    private static EventText Dated(EventText ev, DateTime utc)
    {
        ev.TimeCreatedUtc = utc;
        return ev;
    }

    private static void With(PackageEvidence evidence, string channel, params EventText[] events)
    {
        var copy = evidence.Events.ToDictionary(p => p.Key, p => p.Value, StringComparer.OrdinalIgnoreCase);
        copy[channel] = events;
        evidence.Events = copy;
    }

    private static AreaCard Card(PackageEvidence evidence, string area) => PackageCards.Evaluate(evidence).Single(c => c.Area == area);

    [Fact]
    public void A_healthy_package_is_ok_on_all_four_cards_with_proof()
    {
        var cards = PackageCards.Evaluate(Healthy());
        Assert.Equal(new[] { "Enrollment", "Autopilot and ESP", "Policies", "Sync" }, cards.Select(c => c.Area));
        Assert.All(cards, c => Assert.Equal(CardState.Ok, c.State));
        Assert.NotEmpty(Card(Healthy(), "Enrollment").Proof);
        Assert.Equal(2, Card(Healthy(), "Sync").Proof.Count);
    }

    [Fact]
    public void An_empty_package_is_never_ok()
    {
        var cards = PackageCards.Evaluate(new PackageEvidence());
        Assert.All(cards, c => Assert.Equal(CardState.NotProven, c.State));
    }

    [Fact]
    public void A_package_that_left_the_mdm_diagnostics_out_says_so()
    {
        var cards = PackageCards.Evaluate(new PackageEvidence { MdmDiagnosticsLeftOut = true });
        Assert.All(cards, c => Assert.Equal(CardState.LeftOut, c.State));
    }

    [Fact]
    public void An_unenrolled_device_without_autopilot_is_not_present_not_ok()
    {
        var evidence = new PackageEvidence
        {
            Dsreg = Joined("NO"),
            Registry = Array.Empty<RegValue>(),
            Events = new Dictionary<string, IReadOnlyList<EventText>>
            {
                [PackageCards.AdminChannel] = Array.Empty<EventText>(),
                [PackageCards.AutopilotChannel] = Array.Empty<EventText>(),
                [PackageCards.SyncChannel] = Array.Empty<EventText>(),
            },
        };
        Assert.Equal(CardState.NotPresent, Card(evidence, "Enrollment").State);
        Assert.Equal(CardState.NotPresent, Card(evidence, "Autopilot and ESP").State);
        Assert.Equal(CardState.NotProven, Card(evidence, "Sync").State);
    }

    [Fact]
    public void Enrollment_problems_are_named()
    {
        var stuck = Healthy();
        stuck.Registry = Registry(state: "6 (0x00000006)");
        Assert.Equal(CardState.Problem, Card(stuck, "Enrollment").State);
        Assert.Contains("state is 6", Card(stuck, "Enrollment").Summary);

        var notJoined = Healthy();
        notJoined.Dsreg = Joined("NO");
        Assert.Equal(CardState.Problem, Card(notJoined, "Enrollment").State);

        var device = Healthy();
        With(device, PackageCards.AadChannel, Ev(PackageCards.AadChannel, 1081, 2, ("Error", "AADSTS50155: Device authentication failed.")));
        var card = Card(device, "Enrollment");
        Assert.Equal(CardState.Problem, card.State);
        Assert.Contains("device sign-in error event", card.Summary);
        Assert.Contains(card.Proof, p => p.Text.Contains("AADSTS50155"));
    }

    private static Dictionary<string, string> SignedIn(string deviceAuth = "SUCCESS", string prt = "YES") => new(StringComparer.OrdinalIgnoreCase)
    {
        ["DeviceAuthStatus"] = deviceAuth,
        ["AzureAdPrt"] = prt,
    };

    [Fact]
    public void Sign_in_errors_of_apps_are_grouped_and_never_make_the_enrollment_a_problem()
    {
        var noisy = Healthy();
        noisy.DsregUser = SignedIn();
        var events = Enumerable.Range(0, 120)
            .Select(_ => Ev(PackageCards.AadChannel, 1098, 2, ("Error", "AADSTS50011: The redirect URI specified in the request does not match the redirect URIs configured for the application.")))
            .Concat(new[]
            {
                Ev(PackageCards.AadChannel, 1081, 2, ("Error", "AADSTS50126: Error validating credentials due to invalid username or password.")),
                Ev(PackageCards.AadChannel, 1081, 2, ("Error", "AADSTS50132: The session is not valid.")),
            }).ToArray();
        With(noisy, PackageCards.AadChannel, events);
        var card = Card(noisy, "Enrollment");
        Assert.Equal(CardState.Ok, card.State);
        Assert.Contains("122 other sign-in error events (3 codes, listed below); this check does not count them against the enrollment", card.Summary);
        var grouped = Assert.Single(card.Proof, p => p.Text.Contains("AADSTS50011"));
        Assert.Contains("120 events", grouped.Text);
        Assert.StartsWith("records ", grouped.Where);
        Assert.Equal(3, card.Proof.Count(p => p.Source == PackageCards.AadChannel));
    }

    [Fact]
    public void A_device_sign_in_error_is_a_problem_only_while_the_package_does_not_show_device_authentication_working()
    {
        var failed = new[] { Ev(PackageCards.AadChannel, 1081, 2, ("Error", "AADSTS50155: Device authentication failed.")), Ev(PackageCards.AadChannel, 1081, 2, ("Error", "AADSTS50155: Device authentication failed.")) };

        var recovered = Healthy();
        recovered.DsregUser = SignedIn();
        With(recovered, PackageCards.AadChannel, failed);
        var ok = Card(recovered, "Enrollment");
        Assert.Equal(CardState.Ok, ok.State);
        Assert.Contains("with no enrollment errors in the MDM admin log;", ok.Summary);
        Assert.Contains("The sign-in log has 2 device sign-in error events; dsregcmd shows device authentication working.", ok.Summary);
        Assert.DoesNotContain("no enrollment or device sign-in errors", ok.Summary);

        var failing = Healthy();
        failing.DsregUser = SignedIn(deviceAuth: "FAILED. Error: 0x80090016");
        With(failing, PackageCards.AadChannel, failed);
        Assert.Equal(CardState.Problem, Card(failing, "Enrollment").State);

        var noToken = Healthy();
        noToken.DsregUser = SignedIn(prt: "NO");
        With(noToken, PackageCards.AadChannel, failed);
        Assert.Equal(CardState.Problem, Card(noToken, "Enrollment").State);
    }

    [Fact]
    public void A_failed_device_authentication_test_is_a_problem_without_any_device_code_in_the_log()
    {
        var failed = Healthy();
        failed.DsregUser = SignedIn(deviceAuth: "FAILED. Device is either disabled or deleted");
        With(failed, PackageCards.AadChannel, Ev(PackageCards.AadChannel, 1098, 2, ("Error", "AADSTS50011: The redirect URI does not match.")));
        var card = Card(failed, "Enrollment");
        Assert.Equal(CardState.Problem, card.State);
        Assert.Contains("DeviceAuthStatus FAILED", card.Summary);
        Assert.Contains(card.Proof, p => p.Where == "DeviceAuthStatus" && p.Text.Contains("disabled or deleted"));

        // The test that could not run says nothing about the device.
        var notRun = Healthy();
        notRun.DsregUser = SignedIn(deviceAuth: "FAILED. ERROR");
        Assert.Equal(CardState.Ok, Card(notRun, "Enrollment").State);

        // A failure in one of the two outputs is not made up for by a success in the other.
        var both = Healthy();
        both.Dsreg = new Dictionary<string, string>(Joined(), StringComparer.OrdinalIgnoreCase) { ["DeviceAuthStatus"] = "FAILED. Device is either disabled or deleted" };
        both.DsregUser = SignedIn();
        Assert.Equal(CardState.Problem, Card(both, "Enrollment").State);
    }

    [Theory]
    [InlineData("AADSTS50011: The redirect URI does not match.", "AADSTS50155: Device authentication failed.")]
    [InlineData("AADSTS50011: The redirect URI does not match. AADSTS50155: Device authentication failed.", "")]
    public void A_device_code_counts_wherever_it_is_in_the_event(string error, string description)
    {
        var evidence = Healthy();
        With(evidence, PackageCards.AadChannel, Ev(PackageCards.AadChannel, 1098, 2, ("Error", error), ("Description", description)));
        var card = Card(evidence, "Enrollment");
        Assert.Equal(CardState.Problem, card.State);
        Assert.Contains("1 device sign-in error event in the sign-in log", card.Summary);
        Assert.Contains(card.Proof, p => p.Text.StartsWith("Device sign-in error AADSTS50155, 1 event.", StringComparison.Ordinal));
        Assert.Contains(card.Proof, p => p.Text.StartsWith("Other sign-in error, without a device code: AADSTS50011, 1 event.", StringComparison.Ordinal));
    }

    [Fact]
    public void The_latest_error_of_a_code_is_chosen_by_time_across_log_files()
    {
        var older = Dated(Ev(PackageCards.AadChannel, 1098, 2, ("Error", "AADSTS50011: older text")), new DateTime(2026, 12, 1, 9, 0, 0, DateTimeKind.Utc));
        older.RecordId = 900;
        older.Source = "old.evtx";
        var newer = Dated(Ev(PackageCards.AadChannel, 1098, 2, ("Error", "AADSTS50011: newer text")), new DateTime(2026, 12, 2, 9, 0, 0, DateTimeKind.Utc));
        newer.RecordId = 10;
        newer.Source = "new.evtx";
        var evidence = Healthy();
        With(evidence, PackageCards.AadChannel, newer, older);
        var proof = Assert.Single(Card(evidence, "Enrollment").Proof, p => p.Text.Contains("AADSTS50011"));
        Assert.EndsWith("Latest: AADSTS50011: newer text", proof.Text);
        Assert.Equal("record 10 of new.evtx, the latest in 2 log files", proof.Where);
    }

    [Fact]
    public void The_summary_says_how_many_codes_are_listed_when_there_are_more_than_fit()
    {
        var evidence = Healthy();
        With(evidence, PackageCards.AadChannel, Enumerable.Range(0, 40).Select(i => Ev(PackageCards.AadChannel, 1098, 2, ("Error", "AADSTS7000" + (10 + i) + ": Contoso app error."))).ToArray());
        var card = Card(evidence, "Enrollment");
        var listed = card.Proof.Count(p => p.Source == PackageCards.AadChannel);
        Assert.InRange(listed, 1, PackageCards.MaxProof);
        Assert.Contains("(40 codes, the " + listed + " most frequent listed below)", card.Summary);
    }

    [Fact]
    public void Device_sign_in_errors_stay_visible_beside_an_enrollment_error_while_device_authentication_works()
    {
        var evidence = Healthy();
        evidence.DsregUser = SignedIn();
        With(evidence, PackageCards.AdminChannel, Ev(PackageCards.AdminChannel, 72, 2, ("HRESULT", "0x80180014")));
        With(evidence, PackageCards.AadChannel, Ev(PackageCards.AadChannel, 1081, 2, ("Error", "AADSTS50155: Device authentication failed.")));
        var card = Card(evidence, "Enrollment");
        Assert.Equal("1 enrollment error in the MDM admin log.", card.Summary);
        Assert.Contains(card.Proof, p => p.Text.Contains("AADSTS50155"));
    }

    [Fact]
    public void An_enrollment_error_stays_a_problem_and_app_sign_in_errors_beside_it_are_named_apart()
    {
        var evidence = Healthy();
        evidence.DsregUser = SignedIn();
        With(evidence, PackageCards.AdminChannel, Ev(PackageCards.AdminChannel, 72, 2, ("HRESULT", "0x80180014")));
        With(evidence, PackageCards.AadChannel, Ev(PackageCards.AadChannel, 1098, 2, ("Error", "AADSTS50011: The redirect URI does not match.")));
        var card = Card(evidence, "Enrollment");
        Assert.Equal(CardState.Problem, card.State);
        Assert.Equal("1 enrollment error in the MDM admin log.", card.Summary);
        Assert.Contains(card.Proof, p => p.Text.StartsWith("Other sign-in error, without a device code: AADSTS50011", StringComparison.Ordinal));
    }

    [Fact]
    public void A_failed_setting_makes_policies_a_problem_but_harmless_ones_do_not()
    {
        var evidence = Healthy();
        var admin = evidence.Events[PackageCards.AdminChannel].ToList();
        admin.Add(Ev(PackageCards.AdminChannel, 404, 2, ("CSPURI", "./Device/Vendor/MSFT/Policy/Config/Contoso/Setting"), ("CommandType", "Add: from Replace or Add"), ("HRESULT", "0x82B00006")));
        With(evidence, PackageCards.AdminChannel, admin.ToArray());
        var card = Card(evidence, "Policies");
        Assert.Equal(CardState.Problem, card.State);
        Assert.StartsWith("1 setting failed to apply (event 404)", card.Summary);
        Assert.Contains("0x82B00006", card.Proof.First().Text);
        Assert.Contains(card.Proof, p => p.Text.StartsWith("1 Microsoft 365 Apps install command", StringComparison.Ordinal));
    }

    [Fact]
    public void Windows_hello_settings_do_not_count_on_a_device_that_cannot_use_it()
    {
        var hello = Ev(PackageCards.AdminChannel, 404, 2, ("CSPURI", "./Device/Vendor/MSFT/PassportForWork/{t}/Policies/UsePassportForWork"), ("CommandType", "Replace"));
        Assert.True(PackageCards.FailedSetting(hello, noWindowsHello: false));
        Assert.False(PackageCards.FailedSetting(hello, noWindowsHello: true));
    }

    [Fact]
    public void The_newest_complete_sync_session_decides_and_a_dangling_start_is_skipped()
    {
        var evidence = Healthy();
        With(evidence, PackageCards.SyncChannel,
            Ev(PackageCards.SyncChannel, 208, 4),
            Ev(PackageCards.SyncChannel, 209, 2, ("HRESULT", "0x80072F8F")),
            Ev(PackageCards.SyncChannel, 208, 4));
        var card = Card(evidence, "Sync");
        Assert.Equal(CardState.Problem, card.State);
        Assert.Contains("0x80072F8F", card.Summary);
    }

    [Fact]
    public void An_autopilot_error_is_a_problem_with_its_record()
    {
        var evidence = Healthy();
        With(evidence, PackageCards.ProvisioningChannel, Ev(PackageCards.ProvisioningChannel, 62407, 2, ("HRESULT", "-2147024894")));
        var card = Card(evidence, "Autopilot and ESP");
        Assert.Equal(CardState.Problem, card.State);
        Assert.Contains(card.Proof, p => p.Text.Contains("0x80070002") && p.Where.StartsWith("record ", StringComparison.Ordinal));
    }

    [Fact]
    public void Several_active_enrollments_are_a_warning_with_every_key_and_a_missing_sign_in_token_too()
    {
        var two = Healthy();
        var second = @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Enrollments\{66666666-2222-3333-4444-555555555555}";
        two.Registry = Registry().Concat(new[]
        {
            new RegValue { Key = second, Name = "ProviderID", Data = "MS DM Server" },
            new RegValue { Key = second, Name = "EnrollmentState", Data = "1 (0x00000001)" },
        }).ToList();
        var card = Card(two, "Enrollment");
        Assert.Equal(CardState.Warning, card.State);
        Assert.Equal(2, card.Proof.Count(p => p.Source == "registry export"));

        var noToken = Healthy();
        noToken.DsregUser = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["AzureAdPrt"] = "NO" };
        Assert.Equal(CardState.Warning, Card(noToken, "Enrollment").State);
        Assert.Contains("sign-in token", Card(noToken, "Enrollment").Summary);
    }

    [Fact]
    public void A_cached_autopilot_profile_without_errors_is_not_proof_that_setup_finished()
    {
        var evidence = Healthy();
        evidence.Registry = Registry().Where(v => v.Name != "InstallationState").ToList();
        Assert.Equal(CardState.NotProven, Card(evidence, "Autopilot and ESP").State);

        var running = Healthy();
        running.Registry = Registry().Concat(new[] { Esp(@"Setup\Apps\Tracking\Sidecar\Win32App_Other", "2") }).ToList();
        Assert.Equal(CardState.Warning, Card(running, "Autopilot and ESP").State);

        var failed = Healthy();
        failed.Registry = Registry().Concat(new[] { Esp(@"Setup\Apps\Tracking\Sidecar\Win32App_Other", "4") }).ToList();
        Assert.Equal(CardState.Problem, Card(failed, "Autopilot and ESP").State);
        Assert.Contains(Card(failed, "Autopilot and ESP").Proof, p => p.Text.Contains("Win32App_Other"));
    }

    [Fact]
    public void Policies_count_the_seven_days_before_the_package_and_need_activity_to_say_ok()
    {
        var evidence = Healthy();
        evidence.CapturedUtc = new DateTime(2026, 12, 18, 9, 0, 0, DateTimeKind.Utc);
        var old = Ev(PackageCards.AdminChannel, 404, 2, ("CSPURI", "./Device/Vendor/MSFT/Policy/Config/Contoso/Setting"), ("CommandType", "Replace"));
        old.TimeCreatedUtc = new DateTime(2026, 12, 1, 9, 0, 0, DateTimeKind.Utc);
        var recent = Ev(PackageCards.AdminChannel, 814, 4, ("CSPURI", "./Device/Vendor/MSFT/Policy/Config/Contoso/Other"));
        recent.TimeCreatedUtc = new DateTime(2026, 12, 17, 9, 0, 0, DateTimeKind.Utc);
        With(evidence, PackageCards.AdminChannel, old, recent);
        var card = Card(evidence, "Policies");
        Assert.Equal(CardState.Ok, card.State);
        Assert.Contains(card.Proof, p => p.Text.StartsWith("1 older failed setting", StringComparison.Ordinal));

        var quiet = Healthy();
        With(quiet, PackageCards.AdminChannel, Ev(PackageCards.AdminChannel, 404, 2, ("CSPURI", "./Device/Vendor/MSFT/Office/Installation/{x}/install"), ("CommandType", "Exec")));
        Assert.Equal(CardState.NotProven, Card(quiet, "Policies").State);
    }

    [Fact]
    public void Throttling_a_newer_unfinished_session_and_a_queued_retry_are_warnings_not_ok()
    {
        var throttled = Healthy();
        With(throttled, PackageCards.SyncChannel, Ev(PackageCards.SyncChannel, 208, 4), Ev(PackageCards.SyncChannel, 209, 3, ("HRESULT", "0x801901AD")));
        Assert.Equal(CardState.Warning, Card(throttled, "Sync").State);

        var unfinished = Healthy();
        With(unfinished, PackageCards.SyncChannel, Ev(PackageCards.SyncChannel, 208, 4), Ev(PackageCards.SyncChannel, 209, 4, ("HRESULT", "0x0")), Ev(PackageCards.SyncChannel, 208, 4));
        var card = Card(unfinished, "Sync");
        Assert.Equal(CardState.Warning, card.State);
        Assert.Contains(card.Proof, p => p.Text.StartsWith("A newer session", StringComparison.Ordinal));

        var retried = Healthy();
        var start = Ev(PackageCards.SyncChannel, 208, 4);
        var end = Ev(PackageCards.SyncChannel, 209, 4, ("HRESULT", "0x0"));
        end.TimeCreatedUtc = new DateTime(2026, 12, 18, 9, 0, 0, DateTimeKind.Utc);
        With(retried, PackageCards.SyncChannel, start, end);
        var retry = Ev(PackageCards.AdminChannel, 286, 3);
        retry.TimeCreatedUtc = end.TimeCreatedUtc.Value.AddMinutes(1);
        With(retried, PackageCards.AdminChannel, retried.Events[PackageCards.AdminChannel].Concat(new[] { retry }).ToArray());
        Assert.Equal(CardState.Warning, Card(retried, "Sync").State);
    }

    [Fact]
    public void A_sync_end_after_two_open_starts_is_not_paired_and_a_sync_log_retry_counts()
    {
        var overlap = Healthy();
        With(overlap, PackageCards.SyncChannel, Ev(PackageCards.SyncChannel, 208, 4), Ev(PackageCards.SyncChannel, 208, 4), Ev(PackageCards.SyncChannel, 209, 4, ("HRESULT", "0x0")));
        Assert.Equal(CardState.NotProven, Card(overlap, "Sync").State);

        var newerOverlap = Healthy();
        With(newerOverlap, PackageCards.SyncChannel, Ev(PackageCards.SyncChannel, 208, 4), Ev(PackageCards.SyncChannel, 209, 4, ("HRESULT", "0x0")),
            Ev(PackageCards.SyncChannel, 208, 4), Ev(PackageCards.SyncChannel, 208, 4), Ev(PackageCards.SyncChannel, 209, 4, ("HRESULT", "0x0")));
        Assert.Equal(CardState.Warning, Card(newerOverlap, "Sync").State);

        var noStatus = Healthy();
        With(noStatus, PackageCards.SyncChannel, Ev(PackageCards.SyncChannel, 208, 4), Ev(PackageCards.SyncChannel, 209, 4));
        Assert.Equal(CardState.NotProven, Card(noStatus, "Sync").State);

        var retried = Healthy();
        With(retried, PackageCards.SyncChannel, Ev(PackageCards.SyncChannel, 208, 4), Ev(PackageCards.SyncChannel, 209, 4, ("HRESULT", "0x0")), Ev(PackageCards.SyncChannel, 287, 4));
        Assert.Equal(CardState.Warning, Card(retried, "Sync").State);
    }

    [Fact]
    public void Policies_need_dated_activity_that_names_a_setting_inside_the_window()
    {
        var unnamed = Healthy();
        With(unnamed, PackageCards.AdminChannel, Dated(Ev(PackageCards.AdminChannel, 814, 4, ("Policy", "Contoso")), new DateTime(2026, 12, 17, 9, 0, 0, DateTimeKind.Utc)));
        Assert.Equal(CardState.NotProven, Card(unnamed, "Policies").State);

        var afterCapture = Healthy();
        afterCapture.CapturedUtc = new DateTime(2026, 12, 10, 9, 0, 0, DateTimeKind.Utc);
        Assert.Equal(CardState.NotProven, Card(afterCapture, "Policies").State);

        var ok = Card(Healthy(), "Policies");
        Assert.Equal(CardState.Ok, ok.State);
        Assert.Contains(ok.Proof, p => p.Text.StartsWith("Policy activity at 2026-12-17 09:00:00 UTC", StringComparison.Ordinal));
    }

    [Fact]
    public void Autopilot_is_ok_only_when_every_tracked_item_completed_and_no_phase_is_skipped()
    {
        var waiting = Healthy();
        waiting.Registry = Registry().Concat(new[] { Esp(@"Setup\Apps\Tracking\Sidecar\Win32App_Other", "1") }).ToList();
        Assert.Equal(CardState.NotProven, Card(waiting, "Autopilot and ESP").State);

        var skipped = Healthy();
        skipped.Registry = Registry().Concat(new[] { new RegValue { Key = Enrollment + @"\FirstSync", Name = "SkipUserStatusPage", Kind = "REG_DWORD", Data = "4294967295 (0xffffffff)" } }).ToList();
        Assert.Equal(CardState.NotProven, Card(skipped, "Autopilot and ESP").State);
        // Nor does a skipped phase without any item, profile or event say that there was no Autopilot.
        skipped.Registry = skipped.Registry.Where(v => v.Name != "InstallationState").ToList();
        skipped.AutopilotProfile = new Dictionary<string, string>();
        skipped.Events = skipped.Events.ToDictionary(e => e.Key, e => e.Key is PackageCards.AutopilotChannel or PackageCards.ProvisioningChannel ? System.Array.Empty<EventText>() : e.Value);
        Assert.Equal(CardState.NotProven, Card(skipped, "Autopilot and ESP").State);

        var ok = Card(Healthy(), "Autopilot and ESP");
        Assert.Equal(CardState.Ok, ok.State);
        Assert.Contains(ok.Proof, p => p.Text.StartsWith("Enrollment Status Page item completed", StringComparison.Ordinal));
    }

    [Fact]
    public void An_enrollment_error_is_a_problem_even_without_the_keys_and_ok_names_only_the_logs_read()
    {
        var bare = new PackageEvidence
        {
            Events = new Dictionary<string, IReadOnlyList<EventText>> { [PackageCards.AdminChannel] = new[] { Ev(PackageCards.AdminChannel, 72, 2, ("HRESULT", "0x80180014")) } },
        };
        Assert.Equal(CardState.Problem, Card(bare, "Enrollment").State);

        var noLogs = Healthy();
        noLogs.Events = new Dictionary<string, IReadOnlyList<EventText>>();
        var card = Card(noLogs, "Enrollment");
        Assert.Equal(CardState.Ok, card.State);
        Assert.Contains("errors there are not ruled out", card.Summary);
        Assert.DoesNotContain("with no enrollment or sign-in errors", card.Summary);
    }

    [Fact]
    public void Evidence_read_only_in_part_never_says_ok_or_not_present()
    {
        var cut = Healthy();
        cut.Gaps = new Dictionary<string, string> { [PackageCards.SyncChannel] = "Sync.evtx: only the first events are read." };
        var sync = Card(cut, "Sync");
        Assert.Equal(CardState.NotProven, sync.State);
        Assert.StartsWith("Read only in part", sync.Proof[0].Text, StringComparison.Ordinal);
        Assert.Contains("Read only in part", sync.Coverage);
        Assert.Equal(CardState.Ok, Card(cut, "Policies").State);

        var refused = Healthy();
        refused.Events = refused.Events.Where(p => p.Key != PackageCards.AdminChannel).ToDictionary(p => p.Key, p => p.Value, StringComparer.OrdinalIgnoreCase);
        refused.Gaps = new Dictionary<string, string> { [PackageCards.AdminChannel] = "Admin.evtx is too large." };
        var policies = Card(refused, "Policies");
        Assert.Equal(CardState.NotProven, policies.State);
        Assert.Contains("could not be read", policies.Summary);

        var failing = Healthy();
        failing.Gaps = new Dictionary<string, string> { [PackageCards.PackageGap] = "The package has more files than are listed." };
        With(failing, PackageCards.SyncChannel, Ev(PackageCards.SyncChannel, 208, 4), Ev(PackageCards.SyncChannel, 209, 2, ("HRESULT", "0x80070005")));
        Assert.Equal(CardState.Problem, Card(failing, "Sync").State);
        Assert.All(PackageCards.Evaluate(failing), c => Assert.NotEqual(CardState.Ok, c.State));
    }

    private const string Linked = "{77777777-2222-3333-4444-555555555555}";

    private const string Foreign = "{99999999-2222-3333-4444-555555555555}";

    private static IReadOnlyList<RegValue> WithLinked(bool listed = true)
    {
        var key = @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Enrollments\" + Linked;
        var values = Registry().Concat(new[]
        {
            new RegValue { Key = key, Name = "ProviderID", Data = "Microsoft Device Management" },
            new RegValue { Key = key, Name = "EnrollmentState", Data = "1 (0x00000001)" },
            new RegValue { Key = @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Enrollments\{88888888-2222-3333-4444-555555555555}", Name = "ProviderID", Data = "Contoso Authority" },
            new RegValue { Key = @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Enrollments\{99999999-2222-3333-4444-555555555555}", Name = "EnrollmentState", Data = "1 (0x00000001)" },
        }).ToList();
        if (listed) { values.Add(new RegValue { Key = @"HKEY_LOCAL_MACHINE\software\microsoft\declaredconfiguration\HostOS\Config\enrollments\" + Linked + @"\Device" }); }
        return values;
    }

    [Fact]
    public void The_declared_configuration_enrollment_beside_intune_is_not_a_second_intune_enrollment()
    {
        var evidence = Healthy();
        evidence.Registry = WithLinked();
        var card = Card(evidence, "Enrollment");
        Assert.Equal(CardState.Ok, card.State);
        Assert.StartsWith("One active Intune enrollment", card.Summary);
        Assert.Contains(card.Proof, p => p.Where.EndsWith(Linked) && p.Text.StartsWith("Windows declared configuration enrollment", StringComparison.Ordinal));
        Assert.Contains(card.Proof, p => p.Text == "2 other enrollment keys, not Intune enrollments (providers: Contoso Authority).");

        evidence.Registry = WithLinked(listed: false);
        Assert.DoesNotContain(Card(evidence, "Enrollment").Proof, p => p.Text.StartsWith("Windows declared", StringComparison.Ordinal));
    }

    private static EventText[] Session(string enrollment, string result) => new[]
    {
        Ev(PackageCards.SyncChannel, 208, 4, ("Message1", enrollment)),
        Ev(PackageCards.SyncChannel, 209, 4, ("HRESULT", result)),
    };

    private static AreaCard SyncOf(params EventText[][] events)
    {
        var evidence = Healthy();
        evidence.Registry = WithLinked();
        With(evidence, PackageCards.SyncChannel, events.SelectMany(e => e).ToArray());
        return Card(evidence, "Sync");
    }

    [Fact]
    public void Sessions_of_the_linked_enrollment_are_judged_beside_the_intune_sync_and_never_in_its_place()
    {
        const string own = "{11111111-2222-3333-4444-555555555555}";
        var ok = SyncOf(Session(own, "0x0"), Session(Linked, "0x0"));
        Assert.Equal(CardState.Ok, ok.State);
        Assert.Contains(ok.Proof, p => p.Text.StartsWith("For the linked declared configuration enrollment: the newest session ended with 0x00000000", StringComparison.Ordinal));
        Assert.Equal(CardState.Problem, SyncOf(Session(own, "0x80070005"), Session(Linked, "0x0")).State);
        Assert.Equal(CardState.NotProven, SyncOf(Session(Linked, "0x0")).State);
        Assert.Equal(CardState.Warning, SyncOf(Session(own, "0x0"), Session(Linked, "0x80070005")).State);
        Assert.Equal(CardState.Ok, SyncOf(Session(own, "0x0"), Session(Linked, "0x80070005"), Session(Linked, "0x0")).State);
        Assert.Equal(CardState.Warning, SyncOf(Session(own, "0x0"), Session(Linked, "0x0").Take(1).ToArray()).State);
        // A session of an enrollment that is neither is no sync of Intune, so it opens nothing.
        // Its failure is not lost without a complete Intune session either.
        var alone = SyncOf(Session(Linked, "0x80070005"));
        Assert.Equal(CardState.Warning, alone.State);
        Assert.Contains("0x80070005", alone.Summary);
        Assert.Equal(CardState.Warning, SyncOf(Session(Linked, "0x0").Take(1).ToArray()).State);
        Assert.Equal(CardState.Ok, SyncOf(Session(own, "0x0"), Session("{99999999-2222-3333-4444-555555555555}", "0x80070005")).State);
    }

    [Fact]
    public void Sessions_of_another_enrollment_never_decide_the_sync()
    {
        const string own = "{11111111-2222-3333-4444-555555555555}";
        EventText[] Overlap(string first, string second)
        {
            var start = Session(first, "0x0")[0];
            var inner = Session(second, "0x0");
            return new[] { start, inner[0], inner[1], Ev(PackageCards.SyncChannel, 209, 4, ("HRESULT", "0x0")) };
        }
        Assert.Equal(CardState.Ok, SyncOf(Session(own, "0x0"), Overlap(Foreign, Foreign)).State);
        Assert.Equal(CardState.Warning, SyncOf(Session(own, "0x0"), Overlap(own, Foreign)).State);

        // The keys name this enrollment as another management's, so its success is not Intune's.
        var none = Healthy();
        none.Registry = new[] { new RegValue { Key = @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Enrollments\" + Foreign, Name = "ProviderID", Data = "Contoso Authority" } };
        With(none, PackageCards.SyncChannel, Session(Foreign, "0x0"));
        Assert.Equal(CardState.NotProven, Card(none, "Sync").State);
    }

    [Fact]
    public void Sessions_and_retries_of_the_linked_enrollment_in_other_files_leave_sync_open_without_a_time()
    {
        const string own = "{11111111-2222-3333-4444-555555555555}";
        var at = new DateTime(2026, 12, 17, 9, 0, 0, DateTimeKind.Utc);
        EventText[] In(string file, DateTime? utc, EventText[] events)
        {
            foreach (var e in events)
            {
                e.Source = file;
                e.TimeCreatedUtc = utc;
            }
            return events;
        }
        EventText[] Intune() => In("a.evtx", at, Session(own, "0x0"));
        Assert.Equal(CardState.NotProven, SyncOf(Intune(), In("a.evtx", at, Session(Linked, "0x80070005")), In("b.evtx", null, Session(Linked, "0x0"))).State);
        Assert.Equal(CardState.NotProven, SyncOf(Intune(), In("a.evtx", at, Session(Linked, "0x0")), In("b.evtx", at, Session(Linked, "0x0"))).State);
        Assert.Equal(CardState.Warning, SyncOf(Intune(), In("a.evtx", at, Session(Linked, "0x0")), In("b.evtx", at.AddMinutes(1), Session(Linked, "0x80070005"))).State);
        EventText[] Retry() => new[] { Ev(PackageCards.SyncChannel, 287, 4, ("Message1", Linked)) };
        Assert.Equal(CardState.NotProven, SyncOf(Intune(), In("a.evtx", at, Session(Linked, "0x0")), In("b.evtx", null, Retry())).State);
        Assert.Equal(CardState.Warning, SyncOf(Intune(), In("a.evtx", at.AddMinutes(1), Retry())).State);
    }

    [Fact]
    public void Throttling_before_a_later_successful_sync_is_history_and_after_it_a_warning()
    {
        const string own = "{11111111-2222-3333-4444-555555555555}";
        EventText[] Throttle() => new[] { Ev(PackageCards.SyncChannel, 201, 3, ("HexInt1", "x"), ("HRESULT", "0x801901AD")) };
        var past = SyncOf(Throttle(), Throttle(), Session(own, "0x0"));
        Assert.Equal(CardState.Ok, past.State);
        Assert.Contains("throttled earlier attempts", past.Summary);
        Assert.Contains(past.Proof, p => p.Text.StartsWith("2 earlier events", StringComparison.Ordinal));
        Assert.Equal(CardState.Warning, SyncOf(Session(own, "0x0"), Throttle()).State);
        Assert.Equal(CardState.Warning, SyncOf(Session(own, "0x0"), Throttle(), Session(Linked, "0x0")).State);
        // Throttling inside a session belongs to that session's enrollment.
        EventText[] During(string enrollment)
        {
            var start = Ev(PackageCards.SyncChannel, 208, 4, ("Message1", enrollment));
            var throttle = Throttle();
            return new[] { start, throttle[0], Ev(PackageCards.SyncChannel, 209, 4, ("HRESULT", "0x801901AD")) };
        }
        Assert.Equal(CardState.Ok, SyncOf(Session(own, "0x0"), During(Linked), Session(Linked, "0x0")).State);
        Assert.Equal(CardState.Ok, SyncOf(Session(own, "0x0"), During(Foreign)).State);
        Assert.Equal(CardState.Warning, SyncOf(Throttle(), Session(own, "0x801901AD")).State);
    }

    [Fact]
    public void A_session_the_service_throttled_with_a_queued_retry_is_information_within_a_day_of_a_successful_sync()
    {
        const string own = "{11111111-2222-3333-4444-555555555555}";
        var at = new DateTime(2026, 12, 18, 9, 0, 0, DateTimeKind.Utc);
        EventText[] Dated(DateTime utc, params EventText[] events)
        {
            foreach (var e in events) { e.Source = "a.evtx"; e.TimeCreatedUtc = utc; }
            return events;
        }
        EventText Throttle() => Ev(PackageCards.SyncChannel, 201, 3, ("HexInt1", "x"), ("HRESULT", "0x801901AD"));
        EventText Retry(string enrollment = own) => Ev(PackageCards.SyncChannel, 287, 4, ("Message1", enrollment));
        // Started, throttled inside, ended with another code, then a retry: as Windows logs it.
        EventText[] Throttled(DateTime utc, bool retry = true) => Dated(utc, new[]
        {
            Ev(PackageCards.SyncChannel, 208, 4, ("Message1", own)), Throttle(), Ev(PackageCards.SyncChannel, 209, 2, ("HRESULT", "0x82AC000B")),
        }.Concat(retry ? new[] { Retry() } : Array.Empty<EventText>()).ToArray());
        EventText[] Ok(DateTime utc) => Dated(utc, Session(own, "0x0"));

        // A success 3 hours before: information, with the time of that success.
        var calm = SyncOf(Ok(at), Throttled(at.AddHours(3)));
        Assert.Equal(CardState.Ok, calm.State);
        Assert.Contains("Intune asked this device to wait (0x801901AD, throttled) in the newest sync session, and Windows queued its own retry.", calm.Summary);
        Assert.Contains("the last successful sync ended at 2026-12-18 09:00 UTC, 3 hours before it.", calm.Summary);
        Assert.Contains(calm.Proof, p => p.Text == "The last successful sync session of this enrollment ended.");
        Assert.Equal(CardState.Ok, SyncOf(Ok(at), Throttled(at.AddMinutes(30))).State);

        // The 24 hour edge: just under is information, a full day or more is a warning, also when throttled.
        Assert.Equal(CardState.Ok, SyncOf(Ok(at), Throttled(at.AddHours(24).AddMinutes(-1))).State);
        var stale = SyncOf(Ok(at), Throttled(at.AddHours(24)));
        Assert.Equal(CardState.Warning, stale.State);
        Assert.Contains("No sync succeeded in the 24 hours before it", stale.Summary);

        // No successful session in the log: a warning that claims no more than the log shows.
        var unknown = SyncOf(Throttled(at));
        Assert.Equal(CardState.Warning, unknown.State);
        Assert.Contains("The sync log shows no earlier successful session of this enrollment.", unknown.Summary);

        // Throttled without a queued retry: the failure stands.
        Assert.Equal(CardState.Problem, SyncOf(Ok(at), Throttled(at.AddHours(1), retry: false)).State);

        // A failure without throttling in the same session stays a problem; a 429 of an older session explains nothing.
        // (Each event gets its record number when it is made, so a session is made in the order of the log.)
        EventText[] Plain() => Dated(at.AddHours(2), Ev(PackageCards.SyncChannel, 208, 4, ("Message1", own)), Ev(PackageCards.SyncChannel, 209, 2, ("HRESULT", "0x82AC000B")), Retry());
        Assert.Equal(CardState.Problem, SyncOf(Ok(at), Plain()).State);
        var ok = Ok(at);
        var older = Dated(at.AddHours(1), Throttle());
        Assert.Equal(CardState.Problem, SyncOf(ok, older, Plain()).State);
        var first = Throttled(at.AddMinutes(10));
        var then = Ok(at.AddMinutes(20));
        Assert.Equal(CardState.Problem, SyncOf(first, then, Plain()).State);

        // A success of the linked declared configuration enrollment is no success of the Intune enrollment.
        var linkedOnly = SyncOf(Dated(at, Session(Linked, "0x0")), Throttled(at.AddHours(1)));
        Assert.Equal(CardState.Warning, linkedOnly.State);
        Assert.Contains("no earlier successful session of this enrollment", linkedOnly.Summary);

        // A newer session that started and did not finish says more than the wait before it.
        var later = SyncOf(Ok(at), Throttled(at.AddHours(3)), Dated(at.AddHours(4), Ev(PackageCards.SyncChannel, 208, 4, ("Message1", own))));
        Assert.Equal(CardState.Warning, later.State);
        Assert.Contains("A newer session started and did not finish.", later.Summary);

        // A success of an older Intune enrollment in the same log is no success of this one.
        const string old = "{66666666-2222-3333-4444-555555555555}";
        var twice = Healthy();
        var key = @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Enrollments\" + old;
        twice.Registry = WithLinked().Concat(new[]
        {
            new RegValue { Key = key, Name = "ProviderID", Data = "MS DM Server" },
            new RegValue { Key = key, Name = "EnrollmentState", Data = "3 (0x00000003)" },
        }).ToList();
        With(twice, PackageCards.SyncChannel, Dated(at, Session(old, "0x0")).Concat(Throttled(at.AddHours(1))).ToArray());
        var other = Card(twice, "Sync");
        Assert.Equal(CardState.Warning, other.State);
        Assert.Contains("no earlier successful session of this enrollment", other.Summary);
    }

    [Fact]
    public void Device_sign_in_errors_from_before_dsregcmd_showed_it_working_read_as_earlier()
    {
        var evidence = Healthy();
        evidence.DsregUser = SignedIn();
        evidence.Dsreg = new Dictionary<string, string>(Joined(), StringComparer.OrdinalIgnoreCase) { ["DeviceAuthStatus"] = "SUCCESS" };
        evidence.DsregUtc = new DateTime(2026, 12, 18, 9, 30, 0, DateTimeKind.Utc);
        EventText Failure(int minute) => Dated(Ev(PackageCards.AadChannel, 1081, 2, ("Error", "AADSTS50155: Device authentication failed.")), new DateTime(2026, 12, 18, 9, minute, 0, DateTimeKind.Utc));
        With(evidence, PackageCards.AadChannel, Failure(10), Failure(28));
        var card = Card(evidence, "Enrollment");
        Assert.Equal(CardState.Ok, card.State);
        Assert.Contains("2 earlier device sign-in error events", card.Summary);
        Assert.Contains(card.Proof, p => p.Text.StartsWith("Earlier device sign-in error AADSTS50155, 2 events, the latest at 2026-12-18 09:28 UTC; when dsregcmd ran at 2026-12-18 09:30 UTC, device authentication worked.", StringComparison.Ordinal));

        // One after it, or a file that does not say when it was made, leaves the order open.
        With(evidence, PackageCards.AadChannel, Failure(10), Failure(31));
        Assert.DoesNotContain("earlier", Card(evidence, "Enrollment").Summary);
        With(evidence, PackageCards.AadChannel, Failure(10));
        evidence.DsregUtc = null;
        Assert.DoesNotContain("earlier", Card(evidence, "Enrollment").Summary);
    }

    [Fact]
    public void A_device_in_use_without_tracked_setup_items_has_nothing_to_check_unless_a_log_has_an_error()
    {
        var evidence = Healthy();
        evidence.Registry = Registry().Where(v => v.Name != "InstallationState")
            .Append(new RegValue { Key = @"HKEY_LOCAL_MACHINE\software\microsoft\windows\autopilot\EnrollmentStatusTracking" }).ToList();
        var card = Card(evidence, "Autopilot and ESP");
        Assert.Equal(CardState.NotPresent, card.State);
        Assert.Contains("Autopilot log; the other log is not in the package", card.Summary);

        // A key whose name only starts the same does not show that the export covers Autopilot.
        var near = Healthy();
        near.Registry = Registry().Where(v => v.Name != "InstallationState")
            .Append(new RegValue { Key = @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\AutopilotBackup" }).ToList();
        Assert.Equal(CardState.NotProven, Card(near, "Autopilot and ESP").State);

        With(evidence, PackageCards.AutopilotChannel, Ev(PackageCards.AutopilotChannel, 100, 2));
        Assert.Equal(CardState.Problem, Card(evidence, "Autopilot and ESP").State);
    }

    [Fact]
    public void Policies_read_the_event_fields_of_newer_windows_versions()
    {
        var day = new DateTime(2026, 12, 17, 9, 0, 0, DateTimeKind.Utc);
        EventText Set(string enrollment) => Dated(Ev(PackageCards.AdminChannel, 813, 4, ("Message1", "ContosoPolicy"), ("Message2", "ContosoArea"), ("Message3", enrollment)), day);
        EventText Failed(string path) => Dated(Ev(PackageCards.AdminChannel, 404, 2, ("Message3", "Contoso"), ("InternalCmdType", "1"), ("Message5", path), ("HexInt1", "0x80070005")), day);
        var harmless = Failed("./Device/Vendor/MSFT/Policy/ConfigOperations/ADMXInstall/Receiver/Properties/Policy/FakePolicy/Version");

        var evidence = Healthy();
        With(evidence, PackageCards.AdminChannel, harmless, Set("11111111-2222-3333-4444-555555555555"),
            Dated(Ev(PackageCards.AdminChannel, 2903, 3), day), Dated(Ev(PackageCards.AdminChannel, 2903, 3), day), Dated(Ev(PackageCards.AdminChannel, 4242, 3), day));
        var ok = Card(evidence, "Policies");
        Assert.Equal(CardState.Ok, ok.State);
        Assert.Contains("BitLocker", ok.Summary);
        Assert.Contains(ok.Proof, p => p.Text.Contains("policy ContosoPolicy in area ContosoArea"));
        Assert.Contains(ok.Proof, p => p.Where == "event 2903" && p.Text.StartsWith("2 warnings: the Windows drive has another BitLocker", StringComparison.Ordinal));
        Assert.Contains(ok.Proof, p => p.Where == "event 4242" && p.Text.Contains("open the MDM admin log"));

        // Policies another enrollment set are no activity of Intune's.
        With(evidence, PackageCards.AdminChannel, Set(Foreign));
        Assert.Equal(CardState.NotProven, Card(evidence, "Policies").State);
        With(evidence, PackageCards.AdminChannel, Dated(Ev(PackageCards.AdminChannel, 813, 4, ("CSPURI", "./Device/Vendor/MSFT/Policy/Config/Contoso/Setting"), ("Message1", "P"), ("Message2", "A"), ("Message3", Foreign)), day));
        Assert.Equal(CardState.NotProven, Card(evidence, "Policies").State);

        // Without the keys the event's own word is enough, unless the package has them and they could not be read.
        var noKeys = Healthy();
        noKeys.Registry = null;
        With(noKeys, PackageCards.AdminChannel, Set(Foreign));
        Assert.Equal(CardState.Ok, Card(noKeys, "Policies").State);
        noKeys.Gaps = new Dictionary<string, string> { [PackageCards.RegistryGap] = "Contoso.reg is not a readable registry export." };
        Assert.Equal(CardState.NotProven, Card(noKeys, "Policies").State);

        With(evidence, PackageCards.AdminChannel, Set("11111111-2222-3333-4444-555555555555"), Failed("./Device/Vendor/MSFT/Policy/Config/Contoso/Setting"));
        var failed = Card(evidence, "Policies");
        Assert.Equal(CardState.Warning, failed.State);
        Assert.Contains(failed.Proof, p => p.Text.Contains("./Device/Vendor/MSFT/Policy/Config/Contoso/Setting (0x80070005)"));
    }

    [Fact]
    public void A_gap_that_several_cards_share_is_written_out_once()
    {
        var evidence = Healthy();
        evidence.Gaps = new Dictionary<string, string> { [PackageCards.RegistryGap] = "Contoso.reg is read only in part." };
        var cards = PackageCards.Evaluate(evidence);
        Assert.Single(cards.SelectMany(c => c.Proof), p => p.Text.Contains("Contoso.reg"));
        Assert.DoesNotContain(cards, c => c.Coverage.Contains("Contoso.reg"));
        Assert.Contains("Read only in part, as listed below.", cards[0].Coverage);
        Assert.Contains("Read only in part, as named under Enrollment.", cards[3].Coverage);
        Assert.Equal(CardState.NotProven, cards[3].State);
        Assert.Equal(CardState.Ok, cards[2].State);
    }

    [Fact]
    public void A_tls_error_is_a_problem_whatever_the_sessions_say()
    {
        const string own = "{11111111-2222-3333-4444-555555555555}";
        EventText[] Tls() => new[] { Ev(PackageCards.SyncChannel, 209, 2, ("HRESULT", "0x80072F8F")) };
        var ok = SyncOf(Tls(), Session(own, "0x0"));
        Assert.Equal(CardState.Problem, ok.State);
        Assert.Contains("TLS", ok.Summary);
        var throttled = SyncOf(Session(own, "0x0"), new[] { Ev(PackageCards.SyncChannel, 201, 3, ("HRESULT", "0x801901AD")) }, Tls());
        Assert.Equal(CardState.Problem, throttled.State);
    }

    [Fact]
    public void A_session_is_of_the_enrollment_its_start_or_its_end_names_and_of_neither_when_they_differ()
    {
        const string own = "{11111111-2222-3333-4444-555555555555}";
        EventText[] Named(string start, string end, string result) => new[]
        {
            start == null ? Ev(PackageCards.SyncChannel, 208, 4) : Ev(PackageCards.SyncChannel, 208, 4, ("Message1", start)),
            end == null ? Ev(PackageCards.SyncChannel, 209, 4, ("HRESULT", result)) : Ev(PackageCards.SyncChannel, 209, 4, ("Message1", end), ("HRESULT", result)),
        };
        Assert.Equal(CardState.Ok, SyncOf(Session(own, "0x0"), Named(null, Foreign, "0x80070005")).State);
        Assert.Equal(CardState.Warning, SyncOf(Session(own, "0x0"), Named(null, Linked, "0x80070005")).State);
        var mixed = SyncOf(Session(own, "0x0"), Named(own, Linked, "0x0"));
        Assert.Equal(CardState.Warning, mixed.State);
        Assert.Contains("names another enrollment at its end than at its start", mixed.Summary);
    }

    [Fact]
    public void A_sync_log_without_an_order_leaves_open_only_the_enrollments_it_is_about()
    {
        const string own = "{11111111-2222-3333-4444-555555555555}";
        EventText[] Unordered(string enrollment)
        {
            var session = Session(enrollment, "0x0");
            foreach (var e in session)
            {
                e.RecordId = 0;
                e.Source = "b.evtx";
            }
            return session;
        }
        Assert.Equal(CardState.Ok, SyncOf(Session(own, "0x0"), Unordered(Foreign)).State);
        Assert.Equal(CardState.NotProven, SyncOf(Session(own, "0x0"), Unordered(own)).State);
        Assert.Equal(CardState.NotProven, SyncOf(Session(own, "0x0"), Unordered(Linked)).State);
        // An end that names its enrollment is of that one only; throttling without a name can be anyone's.
        EventText[] Alone(params EventText[] events)
        {
            foreach (var e in events)
            {
                e.RecordId = 0;
                e.Source = "b.evtx";
            }
            return events;
        }
        Assert.Equal(CardState.Ok, SyncOf(Session(own, "0x0"), Alone(Ev(PackageCards.SyncChannel, 209, 4, ("Message1", Foreign), ("HRESULT", "0x80070005")))).State);
        Assert.Equal(CardState.NotProven, SyncOf(Session(own, "0x0"), Alone(Session(Foreign, "0x0")[0], Ev(PackageCards.SyncChannel, 201, 3, ("HRESULT", "0x801901AD")))).State);
        // Throttling in an end without a name can be anyone's, also beside another enrollment's start.
        Assert.Equal(CardState.NotProven, SyncOf(Session(own, "0x0"), Alone(Session(Foreign, "0x0")[0], Ev(PackageCards.SyncChannel, 209, 4, ("HRESULT", "0x801901AD")))).State);
        // An end that can be anyone's leaves the linked enrollment open too.
        Assert.Contains("linked declared configuration enrollment cannot be told", SyncOf(Session(own, "0x0"), Session(Linked, "0x80070005"), Alone(Ev(PackageCards.SyncChannel, 209, 4, ("HRESULT", "0x0")))).Summary);
        // A result in decimal without a sign is a result.
        Assert.Equal(CardState.Warning, SyncOf(Session(own, "0x0"), Session(Linked, "2147942405")).State);
        // A failure that is known stays one.
        Assert.Equal(CardState.Warning, SyncOf(Session(own, "0x0"), Session(Linked, "0x80070005"), Session(Linked, "0x0").Take(1).ToArray()).State);
    }

    [Fact]
    public void A_queued_retry_without_a_sync_log_is_named_and_proves_nothing()
    {
        var evidence = Healthy();
        evidence.Events = new Dictionary<string, IReadOnlyList<EventText>>(evidence.Events.Where(p => p.Key != PackageCards.SyncChannel).ToDictionary(p => p.Key, p => p.Value), StringComparer.OrdinalIgnoreCase)
        {
            [PackageCards.AdminChannel] = new[] { Ev(PackageCards.AdminChannel, 287, 4, ("Message1", "{11111111-2222-3333-4444-555555555555}")) },
        };
        evidence.MdmDiagnosticsLeftOut = true;
        var card = Card(evidence, "Sync");
        Assert.Equal(CardState.NotProven, card.State);
        Assert.Contains(card.Proof, p => p.Text.StartsWith("Windows queued a retry of the sync (event 287)", StringComparison.Ordinal));
    }

    [Fact]
    public void A_newer_unfinished_session_outweighs_an_earlier_result_that_cannot_be_read()
    {
        const string own = "{11111111-2222-3333-4444-555555555555}";
        Assert.Equal(CardState.NotProven, SyncOf(Session(own, "unreadable")).State);
        Assert.Equal(CardState.Warning, SyncOf(Session(own, "unreadable"), Session(own, "0x0").Take(1).ToArray()).State);
        Assert.Equal(CardState.Warning, SyncOf(Session(own, "0x0"), Session(Linked, "unreadable"), Session(Linked, "0x0").Take(1).ToArray()).State);
        Assert.Equal(CardState.NotProven, SyncOf(Session(own, "0x0"), Session(Linked, "unreadable")).State);
    }

    [Fact]
    public void An_undated_throttle_in_another_file_leaves_the_sync_open()
    {
        const string own = "{11111111-2222-3333-4444-555555555555}";
        var at = new DateTime(2026, 12, 17, 9, 0, 0, DateTimeKind.Utc);
        var throttle = From(Ev(PackageCards.SyncChannel, 201, 3, ("HRESULT", "0x801901AD")), "b.evtx");
        var session = Session(own, "0x0").Select(e => From(Dated(e, at), "a.evtx")).ToArray();
        Assert.Equal(CardState.NotProven, SyncOf(session, new[] { throttle }).State);
        Assert.Equal(CardState.Ok, SyncOf(session, new[] { Dated(throttle, at.AddMinutes(-5)) }).State);
    }

    [Fact]
    public void Only_keys_of_the_machines_own_hive_count_for_the_linked_enrollment_and_autopilot()
    {
        var evidence = Healthy();
        evidence.Registry = WithLinked(listed: false)
            .Append(new RegValue { Key = @"HKEY_LOCAL_MACHINE\SOFTWARE\Contoso\software\microsoft\declaredconfiguration\HostOS\Config\enrollments\" + Linked }).ToList();
        Assert.DoesNotContain(Card(evidence, "Enrollment").Proof, p => p.Text.StartsWith("Windows declared", StringComparison.Ordinal));
        evidence.Registry = Registry().Where(v => v.Name != "InstallationState")
            .Append(new RegValue { Key = @"HKEY_USERS\Contoso\SOFTWARE\Microsoft\Windows\Autopilot\EnrollmentStatusTracking" }).ToList();
        Assert.Equal(CardState.NotProven, Card(evidence, "Autopilot and ESP").State);
        // A finished item and an enrollment in a user's hive prove nothing for the device either.
        evidence.Registry = Registry().Select(v => new RegValue { Key = v.Key.Replace("HKEY_LOCAL_MACHINE", @"HKEY_USERS\Contoso"), Name = v.Name, Data = v.Data }).ToList();
        Assert.NotEqual(CardState.Ok, Card(evidence, "Autopilot and ESP").State);
        Assert.NotEqual(CardState.Ok, Card(evidence, "Enrollment").State);
    }

    [Fact]
    public void A_policy_event_of_another_enrollment_is_no_activity_also_without_its_other_names()
    {
        var evidence = Healthy();
        With(evidence, PackageCards.AdminChannel, Dated(Ev(PackageCards.AdminChannel, 814, 4, ("CSPURI", "./Device/Vendor/MSFT/Policy/Config/Contoso/Setting"), ("Message3", Foreign)), new DateTime(2026, 12, 17, 9, 0, 0, DateTimeKind.Utc)));
        Assert.Equal(CardState.NotProven, Card(evidence, "Policies").State);
    }

    private static EventText From(EventText ev, string source)
    {
        ev.Source = source;
        return ev;
    }

    [Fact]
    public void Sync_sessions_pair_only_within_one_file_for_the_device_s_own_enrollment_and_after_overlap_drains()
    {
        var twoFiles = Healthy();
        With(twoFiles, PackageCards.SyncChannel, From(Ev(PackageCards.SyncChannel, 208, 4), "a.evtx"), From(Ev(PackageCards.SyncChannel, 209, 4, ("HRESULT", "0x0")), "b.evtx"));
        Assert.Equal(CardState.NotProven, Card(twoFiles, "Sync").State);

        var foreign = Healthy();
        With(foreign, PackageCards.SyncChannel, Ev(PackageCards.SyncChannel, 208, 4, ("Message1", "{99999999-2222-3333-4444-555555555555}")), Ev(PackageCards.SyncChannel, 209, 4, ("HRESULT", "0x0")));
        Assert.Equal(CardState.NotProven, Card(foreign, "Sync").State);

        var own = Healthy();
        With(own, PackageCards.SyncChannel, Ev(PackageCards.SyncChannel, 208, 4, ("Message1", "{11111111-2222-3333-4444-555555555555}")), Ev(PackageCards.SyncChannel, 209, 4, ("HRESULT", "0x0")));
        Assert.Equal(CardState.Ok, Card(own, "Sync").State);

        var drained = Healthy();
        With(drained, PackageCards.SyncChannel, Ev(PackageCards.SyncChannel, 208, 4), Ev(PackageCards.SyncChannel, 208, 4), Ev(PackageCards.SyncChannel, 209, 4, ("HRESULT", "0x0")),
            Ev(PackageCards.SyncChannel, 209, 4, ("HRESULT", "0x0")), Ev(PackageCards.SyncChannel, 208, 4), Ev(PackageCards.SyncChannel, 209, 4, ("HRESULT", "0x0")));
        Assert.Equal(CardState.Ok, Card(drained, "Sync").State);

        var statusOnly = Healthy();
        With(statusOnly, PackageCards.SyncChannel, Ev(PackageCards.SyncChannel, 208, 4), Ev(PackageCards.SyncChannel, 209, 4, ("Status", "0x0")));
        Assert.Equal(CardState.NotProven, Card(statusOnly, "Sync").State);

        var otherProvider = Healthy();
        var end = Ev(PackageCards.SyncChannel, 209, 4, ("HRESULT", "0x0"));
        end.Provider = "Contoso-Agent";
        With(otherProvider, PackageCards.SyncChannel, Ev(PackageCards.SyncChannel, 208, 4), end);
        Assert.Equal(CardState.NotProven, Card(otherProvider, "Sync").State);
    }

    [Fact]
    public void A_critical_failed_setting_is_a_problem_and_app_installs_alone_are_not_policy_activity()
    {
        var critical = Healthy();
        With(critical, PackageCards.AdminChannel,
            Dated(Ev(PackageCards.AdminChannel, 404, 1, ("CSPURI", "./Device/Vendor/MSFT/Policy/Config/Contoso/Other"), ("CommandType", "Add")), new DateTime(2026, 12, 17, 8, 0, 0, DateTimeKind.Utc)),
            Dated(Ev(PackageCards.AdminChannel, 814, 4, ("CSPURI", "./Device/Vendor/MSFT/Policy/Config/Contoso/Setting")), new DateTime(2026, 12, 17, 9, 0, 0, DateTimeKind.Utc)));
        Assert.Equal(CardState.Problem, Card(critical, "Policies").State);

        var appsOnly = Healthy();
        With(appsOnly, PackageCards.AdminChannel,
            Dated(Ev(PackageCards.AdminChannel, 814, 4, ("CSPURI", "./Device/Vendor/MSFT/EnterpriseDesktopAppManagement/MSI/{x}/DownloadInstall")), new DateTime(2026, 12, 17, 9, 0, 0, DateTimeKind.Utc)));
        Assert.Equal(CardState.NotProven, Card(appsOnly, "Policies").State);
    }

    [Fact]
    public void The_esp_summary_names_only_the_logs_that_were_read()
    {
        var noAutopilotLog = Healthy();
        noAutopilotLog.Events = noAutopilotLog.Events.Where(p => p.Key != PackageCards.AutopilotChannel).ToDictionary(p => p.Key, p => p.Value, StringComparer.OrdinalIgnoreCase);
        var card = Card(noAutopilotLog, "Autopilot and ESP");
        Assert.Contains("the Autopilot and provisioning logs are not in the package", card.Summary);
        Assert.DoesNotContain("no errors in the", card.Summary);
    }

    [Fact]
    public void The_newest_sync_session_is_chosen_per_file_by_record_and_across_files_by_time()
    {
        var acrossFiles = Healthy();
        With(acrossFiles, PackageCards.SyncChannel,
            From(Dated(Ev(PackageCards.SyncChannel, 208, 4), new DateTime(2026, 12, 17, 9, 0, 0, DateTimeKind.Utc)), "b.evtx"),
            From(Dated(Ev(PackageCards.SyncChannel, 209, 2, ("HRESULT", "0x80070005")), new DateTime(2026, 12, 17, 9, 1, 0, DateTimeKind.Utc)), "b.evtx"),
            From(Dated(Ev(PackageCards.SyncChannel, 208, 4), new DateTime(2026, 12, 17, 10, 0, 0, DateTimeKind.Utc)), "a.evtx"),
            From(Dated(Ev(PackageCards.SyncChannel, 209, 4, ("HRESULT", "0x0")), new DateTime(2026, 12, 17, 10, 1, 0, DateTimeKind.Utc)), "a.evtx"));
        Assert.Equal(CardState.Ok, Card(acrossFiles, "Sync").State);

        var clockBack = Healthy();
        With(clockBack, PackageCards.SyncChannel,
            Dated(Ev(PackageCards.SyncChannel, 208, 4), new DateTime(2026, 12, 17, 10, 0, 0, DateTimeKind.Utc)),
            Dated(Ev(PackageCards.SyncChannel, 209, 4, ("HRESULT", "0x0")), new DateTime(2026, 12, 17, 10, 1, 0, DateTimeKind.Utc)),
            Dated(Ev(PackageCards.SyncChannel, 208, 4), new DateTime(2026, 12, 17, 9, 0, 0, DateTimeKind.Utc)),
            Dated(Ev(PackageCards.SyncChannel, 209, 2, ("HRESULT", "0x80070005")), new DateTime(2026, 12, 17, 9, 1, 0, DateTimeKind.Utc)));
        Assert.Equal(CardState.Problem, Card(clockBack, "Sync").State);

        var untimed = Healthy();
        With(untimed, PackageCards.SyncChannel,
            From(Ev(PackageCards.SyncChannel, 208, 4), "a.evtx"), From(Ev(PackageCards.SyncChannel, 209, 4, ("HRESULT", "0x0")), "a.evtx"),
            From(Ev(PackageCards.SyncChannel, 208, 4), "b.evtx"), From(Ev(PackageCards.SyncChannel, 209, 4, ("HRESULT", "0x0")), "b.evtx"));
        Assert.Equal(CardState.NotProven, Card(untimed, "Sync").State);

        var noWriter = Healthy();
        var end = Ev(PackageCards.SyncChannel, 209, 4, ("HRESULT", "0x0"));
        end.Provider = "";
        With(noWriter, PackageCards.SyncChannel, Ev(PackageCards.SyncChannel, 208, 4), end);
        Assert.Equal(CardState.NotProven, Card(noWriter, "Sync").State);

        var registryCut = Healthy();
        registryCut.Gaps = new Dictionary<string, string> { [PackageCards.RegistryGap] = "The registry export is read only in part." };
        Assert.Equal(CardState.NotProven, Card(registryCut, "Sync").State);
    }

    [Fact]
    public void An_unnamed_failed_command_keeps_policies_from_ok_and_an_app_install_failure_is_no_policy_problem()
    {
        var unnamed = Healthy();
        With(unnamed, PackageCards.AdminChannel,
            Dated(Ev(PackageCards.AdminChannel, 814, 4, ("CSPURI", "./Device/Vendor/MSFT/Policy/Config/Contoso/Setting")), new DateTime(2026, 12, 17, 9, 0, 0, DateTimeKind.Utc)),
            Dated(Ev(PackageCards.AdminChannel, 404, 1, ("CSPURI", "./Device/Vendor/MSFT/Policy/Config/Contoso/Setting"), ("HRESULT", "0x80070005")), new DateTime(2026, 12, 17, 9, 5, 0, DateTimeKind.Utc)));
        var card = Card(unnamed, "Policies");
        Assert.Equal(CardState.Warning, card.State);
        Assert.Contains(card.Proof, p => p.Text.StartsWith("A command of unknown type failed", StringComparison.Ordinal));

        var app = Healthy();
        With(app, PackageCards.AdminChannel,
            Dated(Ev(PackageCards.AdminChannel, 814, 4, ("CSPURI", "./Device/Vendor/MSFT/Policy/Config/Contoso/Setting")), new DateTime(2026, 12, 17, 9, 0, 0, DateTimeKind.Utc)),
            Dated(Ev(PackageCards.AdminChannel, 404, 2, ("CSPURI", "./Device/Vendor/MSFT/EnterpriseDesktopAppManagement/MSI/{x}/DownloadInstall"), ("CommandType", "Exec")), new DateTime(2026, 12, 17, 9, 5, 0, DateTimeKind.Utc)));
        var apps = Card(app, "Policies");
        Assert.Equal(CardState.Ok, apps.State);
        Assert.Contains(apps.Proof, p => p.Text.StartsWith("1 app install command failed", StringComparison.Ordinal));
    }

    [Fact]
    public void Sync_and_policies_judge_only_the_mdm_provider_and_keep_attempts_they_cannot_order_open()
    {
        var undatedElsewhere = Healthy();
        With(undatedElsewhere, PackageCards.SyncChannel,
            From(Dated(Ev(PackageCards.SyncChannel, 208, 4), new DateTime(2026, 12, 17, 10, 0, 0, DateTimeKind.Utc)), "a.evtx"),
            From(Dated(Ev(PackageCards.SyncChannel, 209, 4, ("HRESULT", "0x0")), new DateTime(2026, 12, 17, 10, 1, 0, DateTimeKind.Utc)), "a.evtx"),
            From(Ev(PackageCards.SyncChannel, 208, 4), "b.evtx"));
        Assert.Equal(CardState.NotProven, Card(undatedElsewhere, "Sync").State);

        var noRecords = Healthy();
        var start = Ev(PackageCards.SyncChannel, 208, 4);
        var end = Ev(PackageCards.SyncChannel, 209, 4, ("HRESULT", "0x0"));
        start.RecordId = 0;
        end.RecordId = 0;
        With(noRecords, PackageCards.SyncChannel, start, end);
        Assert.Equal(CardState.NotProven, Card(noRecords, "Sync").State);

        var lookalike = Healthy();
        var foreignStart = Ev(PackageCards.SyncChannel, 208, 4);
        var foreignEnd = Ev(PackageCards.SyncChannel, 209, 4, ("HRESULT", "0x0"));
        foreignStart.Provider = foreignEnd.Provider = "Contoso-" + MdmProvider;
        With(lookalike, PackageCards.SyncChannel, foreignStart, foreignEnd);
        Assert.NotEqual(CardState.Ok, Card(lookalike, "Sync").State);

        var foreignFailure = Healthy();
        var failure = Dated(Ev(PackageCards.AdminChannel, 404, 2, ("CSPURI", "./Device/Vendor/MSFT/Policy/Config/Contoso/Other"), ("CommandType", "Replace")), new DateTime(2026, 12, 17, 9, 5, 0, DateTimeKind.Utc));
        failure.Provider = "Contoso-Agent";
        With(foreignFailure, PackageCards.AdminChannel,
            Dated(Ev(PackageCards.AdminChannel, 814, 4, ("CSPURI", "./Device/Vendor/MSFT/Policy/Config/Contoso/Setting")), new DateTime(2026, 12, 17, 9, 0, 0, DateTimeKind.Utc)),
            failure);
        Assert.Equal(CardState.Ok, Card(foreignFailure, "Policies").State);

        // A failed session stays a problem next to an undated retry for another enrollment; one for
        // its own enrollment, in the sync or the admin log, leaves the newest outcome open.
        var own = Enrollment.Substring(Enrollment.LastIndexOf('\\') + 1);
        DeviceDiagnosisSync(out var failed, "0x80070005", own, "{22222222-3333-4444-5555-666666666666}", PackageCards.SyncChannel);
        Assert.Equal(CardState.Problem, Card(failed, "Sync").State);
        DeviceDiagnosisSync(out var ownRetry, "0x0", own, own, PackageCards.AdminChannel);
        Assert.NotEqual(CardState.Ok, Card(ownRetry, "Sync").State);
        // The proof names the log the retry is in.
        Assert.Contains(Card(ownRetry, "Sync").Proof, p => p.Source == PackageCards.AdminChannel && p.Text.Contains("c.evtx"));
    }

    private static void DeviceDiagnosisSync(out PackageEvidence evidence, string result, string enrollment, string retryEnrollment, string retryChannel)
    {
        evidence = Healthy();
        var retry = From(Ev(retryChannel, 287, 4, ("Message1", retryEnrollment)), "c.evtx");
        var session = new[]
        {
            From(Dated(Ev(PackageCards.SyncChannel, 208, 4, ("Message1", enrollment)), new DateTime(2026, 12, 17, 10, 0, 0, DateTimeKind.Utc)), "a.evtx"),
            From(Dated(Ev(PackageCards.SyncChannel, 209, 4, ("Message1", enrollment), ("HRESULT", result)), new DateTime(2026, 12, 17, 10, 1, 0, DateTimeKind.Utc)), "a.evtx"),
        };
        if (retryChannel == PackageCards.SyncChannel) { With(evidence, PackageCards.SyncChannel, session.Append(retry).ToArray()); }
        else
        {
            With(evidence, PackageCards.SyncChannel, session);
            With(evidence, PackageCards.AdminChannel, evidence.Events[PackageCards.AdminChannel].Append(retry).ToArray());
        }
    }

    [Fact]
    public void An_area_whose_evidence_failed_to_read_is_never_left_out()
    {
        var evidence = new PackageEvidence
        {
            MdmDiagnosticsLeftOut = true,
            Gaps = new Dictionary<string, string> { [PackageCards.SyncChannel] = "The sync log could not be read." },
        };
        var cards = PackageCards.Evaluate(evidence);
        Assert.Equal(CardState.NotProven, cards.Single(c => c.Area == "Sync").State);
        Assert.Equal(CardState.LeftOut, cards.Single(c => c.Area == "Policies").State);
    }

    private const string Preparation = @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Provisioning\AutopilotSettings\DevicePreparation";

    // A device set up with device preparation: its settings key, no Autopilot profile, no Enrollment Status Page items.
    private static PackageEvidence Prepared(string cue = "pending")
    {
        var evidence = Healthy();
        evidence.AutopilotProfile = new Dictionary<string, string>();
        evidence.Registry = Registry().Where(v => v.Name != "InstallationState")
            .Append(new RegValue { Key = Preparation, Name = "CueAutoLaunchConfig", Kind = "REG_SZ", Data = "Contoso" })
            .Append(new RegValue { Key = Preparation, Name = "CueAutoLaunchState", Kind = "REG_SZ", Data = cue }).ToList();
        return evidence;
    }

    private static bool UsesDevicePreparation(PackageEvidence evidence)
        => Card(evidence, "Autopilot and ESP").Proof.Any(p => p.Text.StartsWith("Windows Autopilot device preparation keeps", StringComparison.Ordinal));

    [Fact]
    public void A_device_set_up_with_device_preparation_is_named_as_such_not_as_one_without_autopilot()
    {
        var card = Card(Prepared(), "Autopilot and ESP");
        Assert.Equal(CardState.NotProven, card.State);
        Assert.StartsWith("Set up with Windows Autopilot device preparation", card.Summary);
        Assert.Contains("Company Portal shows their progress", card.Summary);
        Assert.DoesNotContain("not set up with Autopilot", card.Summary);
        Assert.Contains(card.Proof, p => p.Text.Contains("CueAutoLaunchConfig, CueAutoLaunchState"));
        Assert.Contains(card.Proof, p => p.Text.StartsWith("Company Portal has not opened the setup status by itself yet", StringComparison.Ordinal));

        // A value it does not know is no claim.
        var other = Card(Prepared("Contoso"), "Autopilot and ESP");
        Assert.Equal(CardState.NotProven, other.State);
        Assert.DoesNotContain(other.Proof, p => p.Text.StartsWith("Company Portal", StringComparison.Ordinal));

        // The Enrollment Status Page's own device preparation phase is the classic setup, not this:
        // completed, it stays OK; with the settings key and tracked items the page decides too.
        var classic = Healthy();
        classic.AutopilotProfile = new Dictionary<string, string>();
        classic.Registry = Registry().Where(v => v.Name != "InstallationState").Append(Esp(@"DevicePreparation\PolicyProviders\Sidecar", "3")).ToList();
        Assert.False(UsesDevicePreparation(classic));
        Assert.Equal(CardState.Ok, Card(classic, "Autopilot and ESP").State);
        var tracked = Prepared();
        tracked.Registry = tracked.Registry.Append(Esp(@"DevicePreparation\PolicyProviders\Contoso", "4")).ToList();
        Assert.Equal(CardState.Problem, Card(tracked, "Autopilot and ESP").State);
        Assert.DoesNotContain(Card(tracked, "Autopilot and ESP").Proof, p => p.Text.StartsWith("Company Portal", StringComparison.Ordinal));
        var failed = Prepared();
        With(failed, PackageCards.AutopilotChannel, Ev(PackageCards.AutopilotChannel, 100, 2));
        Assert.Equal(CardState.Problem, Card(failed, "Autopilot and ESP").State);

        // With an Autopilot profile the Enrollment Status Page decides, as before.
        var profile = Prepared();
        profile.AutopilotProfile = new Dictionary<string, string> { ["CloudAssignedOobeConfig"] = "1310" };
        profile.Registry = profile.Registry.Append(Esp(@"Setup\Apps\Tracking\Sidecar\Win32App_Contoso", "3")).ToList();
        Assert.Equal(CardState.Ok, Card(profile, "Autopilot and ESP").State);
    }

    [Fact]
    public void Device_preparation_is_read_from_a_parsed_export_only_where_its_evidence_is_whole()
    {
        PackageEvidence From(params string[] lines)
        {
            var evidence = Healthy();
            evidence.AutopilotProfile = new Dictionary<string, string>();
            evidence.Registry = Registry().Where(v => v.Name != "InstallationState").Concat(RegFile.Read(lines)).ToList();
            return evidence;
        }
        const string Key = @"[HKEY_LOCAL_MACHINE\software\microsoft\provisioning\autopilotsettings\devicepreparation]";

        // A key without values, or a key whose name only starts the same, is no sign.
        Assert.False(UsesDevicePreparation(From("Windows Registry Editor Version 5.00", "", Key, "")));
        Assert.False(UsesDevicePreparation(From("Windows Registry Editor Version 5.00", "", Key.TrimEnd(']') + "Backup]", "\"CueAutoLaunchState\"=\"pending\"")));
        // Mixed case and a real default value are.
        Assert.True(UsesDevicePreparation(From("Windows Registry Editor Version 5.00", "", Key, "@=\"Contoso\"")));
        var pending = From("Windows Registry Editor Version 5.00", "", Key, "\"CueAutoLaunchState\"=\"pending\"");
        Assert.Contains(Card(pending, "Autopilot and ESP").Proof, p => p.Text.StartsWith("Company Portal has not opened", StringComparison.Ordinal));
        // The same name in a key below says nothing about Company Portal.
        var below = From("Windows Registry Editor Version 5.00", "", Key, "\"CueAutoLaunchConfig\"=\"Contoso\"", "", Key.TrimEnd(']') + "\\Contoso]", "\"CueAutoLaunchState\"=\"pending\"");
        Assert.DoesNotContain(Card(below, "Autopilot and ESP").Proof, p => p.Text.StartsWith("Company Portal", StringComparison.Ordinal));
        // The classic Enrollment Status Page phase of the same name is no sign.
        var category = From(@"[HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\Autopilot\EnrollmentStatusTracking\Device\DevicePreparation\PolicyProviders]", "    \"Contoso\"=DWORD:00000001");
        Assert.False(UsesDevicePreparation(category));
        // A value written twice, or removed later, makes no claim about Company Portal.
        var twice = From("Windows Registry Editor Version 5.00", "", Key, "\"CueAutoLaunchState\"=\"pending\"", "", "Windows Registry Editor Version 5.00", "", Key, "\"CueAutoLaunchState\"=-");
        Assert.DoesNotContain(Card(twice, "Autopilot and ESP").Proof, p => p.Text.StartsWith("Company Portal", StringComparison.Ordinal));
        // A long or odd value name is shown short, without control characters, and a name of only those not at all.
        var odd = From("Windows Registry Editor Version 5.00", "", Key, "\"" + new string('C', 300) + "\"=\"Contoso\"", "\"Con\ttoso\"=\"Contoso\"", "\"\t\"=\"Contoso\"");
        var oddProof = Card(odd, "Autopilot and ESP").Proof.Single(p => p.Text.StartsWith("Windows Autopilot device preparation keeps", StringComparison.Ordinal)).Text;
        Assert.True(oddProof.Length < 300, oddProof);
        Assert.Contains(": CCCC", oddProof);
        Assert.Contains(", Contoso.", oddProof);
        Assert.DoesNotContain("\t", oddProof);
        Assert.Contains(Card(From("Windows Registry Editor Version 5.00", "", Key, "@=\"Contoso\""), "Autopilot and ESP").Proof, p => p.Text.EndsWith("on the device: (default).", StringComparison.Ordinal));

        // Only values on the key itself count, as the export leaves them.
        Assert.False(UsesDevicePreparation(From("Windows Registry Editor Version 5.00", "", Key, "", Key.TrimEnd(']') + "\\Contoso]", "\"Contoso\"=\"Contoso\"")));
        Assert.False(UsesDevicePreparation(From("Windows Registry Editor Version 5.00", "", Key, "\"CueAutoLaunchState\"=\"pending\"", "", @"[-HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Provisioning\AutopilotSettings]")));
        Assert.False(UsesDevicePreparation(twice));
        var replaced = From("Windows Registry Editor Version 5.00", "", Key, "\"CueAutoLaunchState\"=\"pending\"", "\"CueAutoLaunchState\"=\"Contoso\"");
        Assert.DoesNotContain(Card(replaced, "Autopilot and ESP").Proof, p => p.Text.StartsWith("Company Portal", StringComparison.Ordinal));
        // A cut string, a skipped phase or an Autopilot profile makes no claim about Company Portal either.
        var cutCue = From("Windows Registry Editor Version 5.00", "", Key, "\"CueAutoLaunchState\"=\"pending");
        Assert.True(UsesDevicePreparation(cutCue));
        Assert.DoesNotContain(Card(cutCue, "Autopilot and ESP").Proof, p => p.Text.StartsWith("Company Portal", StringComparison.Ordinal));
        var withProfile = From("Windows Registry Editor Version 5.00", "", Key, "\"CueAutoLaunchState\"=\"pending\"");
        withProfile.AutopilotProfile = new Dictionary<string, string> { ["CloudAssignedOobeConfig"] = "1310" };
        Assert.DoesNotContain(Card(withProfile, "Autopilot and ESP").Proof, p => p.Text.StartsWith("Company Portal", StringComparison.Ordinal));
    }

    [Fact]
    public void The_device_preparation_page_status_is_never_a_failed_setting()
    {
        var day = new DateTime(2026, 12, 17, 9, 0, 0, DateTimeKind.Utc);
        var pageStatus = Ev(PackageCards.AdminChannel, 404, 2, ("CSPURI", "./Device/Vendor/MSFT/DevicePreparation/PageStatus"), ("CommandType", "Add: from Replace or Add"));
        Assert.False(PackageCards.FailedSetting(pageStatus, noWindowsHello: false));

        // On a device without device preparation, with it, with a failed setup, and without a registry export.
        var noExport = Healthy();
        noExport.Registry = null;
        foreach (var evidence in new[] { Healthy(), Prepared(), FailedSetup("4", "0"), noExport })
        {
            With(evidence, PackageCards.AdminChannel, pageStatus, Dated(Ev(PackageCards.AdminChannel, 814, 4, ("CSPURI", "./Device/Vendor/MSFT/Policy/Config/Contoso/Setting")), day));
            var card = Card(evidence, "Policies");
            Assert.Equal(CardState.Ok, card.State);
            Assert.DoesNotContain(card.Proof, p => p.Text.Contains("PageStatus"));
        }
    }

    // A device whose device preparation failed: the page values and the end of the setup's MDM part.
    private static PackageEvidence FailedSetup(string status, string enabled, string ended = "2025-12-02T20:25:31.8068699Z", string code = "2147500037 (0x80004005)")
    {
        var evidence = Healthy();
        evidence.CapturedUtc = new DateTime(2026, 12, 18, 9, 0, 0, DateTimeKind.Utc);
        // The file as Windows leaves it on a device without a profile.
        evidence.AutopilotProfile = new Dictionary<string, string> { ["ErrorCode"] = "1", ["ErrorReason"] = "Contoso", ["PolicyDownloadDate"] = "2025-12-02", ["PolicyDownloadCorrelationVector"] = "Contoso" };
        var values = Registry().Where(v => v.Name != "InstallationState").ToList();
        void Add(string key, string name, string kind, string data) { if (data != null) { values.Add(new RegValue { Key = key, Name = name, Kind = kind, Data = data }); } }
        Add(Preparation, "PageStatus", "REG_DWORD", status);
        Add(Preparation, "PageEnabled", "REG_DWORD", enabled);
        Add(Preparation, "PageErrorCode", "REG_DWORD", code);
        Add(Preparation + @"\MDMProvider", "EndTimeInUtc", "REG_SZ", ended);
        evidence.Registry = values;
        return evidence;
    }

    [Fact]
    public void A_device_preparation_that_failed_long_ago_is_information_with_its_date_and_code()
    {
        var past = Card(FailedSetup("4 (0x00000004)", "0 (0x00000000)"), "Autopilot and ESP");
        Assert.Equal(CardState.NotProven, past.State);
        const string Text = "Windows Autopilot device preparation failed during setup on 2025-12-02 (0x80004005); its setup page is no longer shown.";
        Assert.StartsWith(Text, past.Summary);
        Assert.Contains(past.Proof, p => p.Text == Text);
        Assert.DoesNotContain(past.Proof, p => p.Text.StartsWith("An Autopilot profile is on the device", StringComparison.Ordinal));

        // A date that is no whole time in the past is left out, and so is a missing code.
        foreach (var ended in new[] { null, "", "Contoso", "12/2/2025 8:25 PM", "2027-12-02T20:25:31Z", "0001-01-01T00:00:00Z" })
        {
            Assert.StartsWith("Windows Autopilot device preparation failed during setup (0x80004005); its", Card(FailedSetup("4", "0", ended), "Autopilot and ESP").Summary);
        }
        Assert.StartsWith("Windows Autopilot device preparation failed during setup on 2025-12-02; its", Card(FailedSetup("4", "0", code: null), "Autopilot and ESP").Summary);
        // Without a word on the page it does not say how the setup went on; a page left on long after the end is past too.
        Assert.StartsWith("Windows Autopilot device preparation failed during setup on 2025-12-02 (0x80004005). Device", Card(FailedSetup("4", null), "Autopilot and ESP").Summary);
        Assert.Equal(CardState.NotProven, Card(FailedSetup("4", "1"), "Autopilot and ESP").State);

        // Any other status is no failure.
        foreach (var status in new[] { "0", "1", "2", "3", "Contoso" })
        {
            Assert.StartsWith("Set up with Windows Autopilot device preparation", Card(FailedSetup(status, "0"), "Autopilot and ESP").Summary);
        }
    }

    [Fact]
    public void A_device_preparation_that_fails_while_its_page_is_shown_is_a_problem()
    {
        const string Fresh = "2026-12-18T08:40:00Z";
        var card = Card(FailedSetup("4", "1", Fresh), "Autopilot and ESP");
        Assert.Equal(CardState.Problem, card.State);
        Assert.Equal("Windows Autopilot device preparation failed on 2026-12-18 (0x80004005) and its setup page is still shown.", card.Summary);

        // Without a certain time, or when the package does not say when it was made, it is information.
        foreach (var ended in new[] { null, "", "Contoso", "2099-12-02T20:25:31Z", "2026-12-18T08:40:00.Z" })
        {
            Assert.Equal(CardState.NotProven, Card(FailedSetup("4", "1", ended), "Autopilot and ESP").State);
        }
        var undated = FailedSetup("4", "1", Fresh);
        undated.CapturedUtc = null;
        Assert.Equal(CardState.NotProven, Card(undated, "Autopilot and ESP").State);
        Assert.DoesNotContain("2026-12-18", Card(undated, "Autopilot and ESP").Summary);

        // With an Autopilot profile, or a profile file that could not be read, something else may judge the setup.
        foreach (var fields in new[] { new Dictionary<string, string> { ["CloudAssignedOobeConfig"] = "1310" }, new Dictionary<string, string>() })
        {
            var profile = FailedSetup("4", "1", Fresh);
            profile.AutopilotProfile = fields;
            profile.AutopilotProfileUnread = fields.Count == 0;
            Assert.NotEqual(CardState.Problem, Card(profile, "Autopilot and ESP").State);
        }
        // A cut export may miss a tracked item.
        var cut = FailedSetup("4", "1", Fresh);
        cut.Gaps = new Dictionary<string, string> { [PackageCards.RegistryGap] = "Contoso.reg is read only in part." };
        Assert.Equal(CardState.NotProven, Card(cut, "Autopilot and ESP").State);
        // A tracked Enrollment Status Page item decides.
        var tracked = FailedSetup("4", "1", Fresh);
        tracked.Registry = tracked.Registry.Append(Esp(@"Setup\Apps\Tracking\Sidecar\Win32App_Contoso", "3")).ToList();
        Assert.Equal(CardState.Ok, Card(tracked, "Autopilot and ESP").State);
    }

    [Fact]
    public void A_failed_device_preparation_is_read_from_the_lines_of_an_export()
    {
        AreaCard From(params string[] lines)
        {
            var evidence = FailedSetup(null, null, null, null);
            evidence.Registry = evidence.Registry.Concat(RegFile.Read(new[] { "Windows Registry Editor Version 5.00", "", "[" + Preparation + "]" }.Concat(lines))).ToList();
            return Card(evidence, "Autopilot and ESP");
        }
        const string Status = "\"PageStatus\"=dword:00000004";
        const string Shown = "\"PageEnabled\"=dword:00000001";
        const string Hidden = "\"PageEnabled\"=dword:00000000";
        const string Code = "\"PageErrorCode\"=dword:80004005";
        var provider = "[" + Preparation + "\\MDMProvider]";

        Assert.StartsWith("Windows Autopilot device preparation failed during setup on 2025-12-02 (0x80004005); its", From(Status, Hidden, Code, "", provider, "\"EndTimeInUtc\"=\"2025-12-02T20:25:31.8068699Z\"").Summary);
        Assert.Equal(CardState.Problem, From(Status, Shown, Code, "", provider, "\"EndTimeInUtc\"=\"2026-12-18T08:40:00Z\"").State);
        // A cut time is no time.
        Assert.Equal(CardState.NotProven, From(Status, Shown, Code, "", provider, "\"EndTimeInUtc\"=\"2026-12-18T08:40:00Z").State);
        // Removing the default value removes nothing else; removing the status or the key does.
        Assert.StartsWith("Windows Autopilot device preparation failed", From(Status, Hidden, "@=-").Summary);
        Assert.StartsWith("Set up with", From(Status, Hidden, "\"PageStatus\"=-").Summary);
        Assert.DoesNotContain("failed", From(Status, Hidden, "", "[-" + Preparation + "]").Summary);
        // Text that is not a whole number is no status and no code.
        Assert.StartsWith("Set up with", From("\"PageStatus\"=\"4 unknown\"", Hidden).Summary);
        Assert.StartsWith("Set up with", From("\"PageStatus\"=\"4 (0x00000003)\"", Hidden).Summary);
        Assert.StartsWith("Windows Autopilot device preparation failed during setup; its", From(Status, Hidden, "\"PageErrorCode\"=\"4294967297\"").Summary);
    }
}

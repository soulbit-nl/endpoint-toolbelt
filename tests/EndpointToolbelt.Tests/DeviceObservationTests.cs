using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using EndpointToolbelt.App.Core;
using EndpointToolbelt.Engine;
using EndpointToolbelt.Engine.Actions;
using EndpointToolbelt.Engine.Ime;
using EndpointToolbelt.Platform;
using EndpointToolbelt.Protocol;
using EndpointToolbelt.Service.State;
using Xunit;

namespace EndpointToolbelt.Tests;

/// <summary>
/// What a virtual machine and a real device showed. Readable failed settings without a GUID,
/// Windows Hello and the clock on a virtual machine or a multi-session host, the IME row's wording,
/// the location service's fallback, an earlier revision's failed attempt, detection evidence,
/// "Not applicable", the plain post-check text, the Company Portal link and the full app ID.
/// Every ID here is made up for the test.
/// </summary>
public class DeviceObservationTests
{
    private static readonly DateTime Now = new(2026, 11, 12, 14, 0, 0, DateTimeKind.Utc);
    private static readonly TimeZoneInfo Amsterdam = TimeZoneInfo.CreateCustomTimeZone("Test+1", TimeSpan.FromHours(1), "Test+1", "Test+1");

    // A made-up tenant ID inside a Windows Hello path, and made-up app IDs.
    private const string TenantLike = "eeeeeeee-ffff-0000-1111-222222222222";
    private const string AppA = "99999999-8888-7777-6666-555555555555";
    private const string AppB = "77777777-6666-5555-4444-333333333333";

    private static StatusInfo Status(DeviceReadouts readouts) => new() { Readouts = readouts };

    // ---- 1. Machine kind -------------------------------------------------------------------

    [Theory]
    [InlineData("Microsoft Corporation", "Virtual Machine", true)]
    [InlineData(" microsoft corporation ", "virtual machine", true)]
    [InlineData("Contoso Ltd", "Contoso Laptop 13", false)]
    [InlineData("Microsoft Corporation", "Surface Laptop 7", false)]
    [InlineData(null, null, false)]
    public void A_virtual_machine_is_the_Hyper_V_manufacturer_and_model(string manufacturer, string model, bool expected)
        => Assert.Equal(expected, MachineProbe.IsVirtualMachine(manufacturer, model));

    [Theory]
    [InlineData("ServerRdsh", "Windows 10 Enterprise multi-session", true)]
    [InlineData("EnterpriseMultiSession", "Windows 11 Enterprise multi-session", true)]
    [InlineData("Enterprise", "Windows 11 Enterprise", false)]
    [InlineData("Professional", "Windows 11 Pro", false)]
    public void A_multi_session_host_is_its_edition_or_its_product_name(string edition, string product, bool expected)
        => Assert.Equal(expected, MachineProbe.IsMultiSession(edition, product));

    [Fact]
    public void Windows_Hello_cannot_apply_on_a_virtual_machine_or_a_multi_session_host()
    {
        Assert.True(MachineProbe.NoWindowsHello(new MachineReadout { VirtualMachine = true, MultiSession = false }));
        Assert.True(MachineProbe.NoWindowsHello(new MachineReadout { VirtualMachine = false, MultiSession = true }));
        Assert.False(MachineProbe.NoWindowsHello(new MachineReadout { VirtualMachine = false, MultiSession = false }));
        Assert.False(MachineProbe.NoWindowsHello(new MachineReadout()));
        Assert.False(MachineProbe.NoWindowsHello(null));
    }

    [Fact]
    public void The_device_report_says_the_machine_kind()
    {
        Assert.Equal("Machine kind   : virtual machine yes, multi-session host yes", DeviceSettingRows.MachineLine(new MachineReadout { VirtualMachine = true, MultiSession = true }));
        Assert.Equal("Machine kind   : virtual machine no, multi-session host no", DeviceSettingRows.MachineLine(new MachineReadout { VirtualMachine = false, MultiSession = false }));
        Assert.Equal("Machine kind   : virtual machine unknown, multi-session host unknown", DeviceSettingRows.MachineLine(null));
    }

    // ---- 1. Failed settings: no GUID, never cut inside a word, plain names ------------------

    [Fact]
    public void A_GUID_segment_never_reaches_the_setting_token()
    {
        var token = ProfileErrorsProbe.ShortSetting("./User/Vendor/MSFT/PassportForWork/" + TenantLike + "/Policies/PINComplexity/LowercaseLetters");
        Assert.Equal("PassportForWork/Policies/PINComplexity/LowercaseLetters", token);
        Assert.Equal("PassportForWork/Policies/UsePassportForWork",
            ProfileErrorsProbe.ShortSetting("./Device/Vendor/MSFT/PassportForWork/{" + TenantLike.ToUpperInvariant() + "}/Policies/UsePassportForWork"));
        Assert.DoesNotContain(TenantLike, token, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void A_long_path_loses_its_leading_segments_never_part_of_a_word()
    {
        var path = "./Device/Vendor/MSFT/ContosoAreaWithALongName/SomeGroupOfSettingsThatIsLong/AnotherNestedGroupOfSettings/TheFinalSettingName";
        var token = ProfileErrorsProbe.ShortSetting(path);
        Assert.True(token.Length <= ProfileErrorsProbe.MaxSettingLength, token);
        Assert.EndsWith("/TheFinalSettingName", token);
        // Every segment it keeps is a whole segment of the path.
        Assert.All(token.Split('/'), s => Assert.Contains("/" + s + "/", path + "/"));

        // One segment longer than the limit: cut before a word, never inside one.
        var single = ProfileErrorsProbe.ShortSetting("./Vendor/MSFT/" + string.Concat(Enumerable.Repeat("LowercaseLetters", 8)));
        Assert.True(single.Length <= ProfileErrorsProbe.MaxSettingLength);
        Assert.EndsWith("Letters", single);
    }

    [Theory]
    [InlineData("PassportForWork/Policies/PINComplexity/LowercaseLetters", "Windows Hello PIN: lowercase letters")]
    [InlineData("PassportForWork/Policies/PINComplexity/MinimumPINLength", "Windows Hello PIN: minimum PIN length")]
    [InlineData("PassportForWork/Policies/UseCertificateForOnPremAuth", "Windows Hello: use certificate for on prem auth")]
    [InlineData("BitLocker/RequireDeviceEncryption", "BitLocker: require device encryption")]
    [InlineData("Defender/AllowRealtimeMonitoring", "Microsoft Defender: allow realtime monitoring")]
    // Unknown areas: the last two segments with spaces between the words.
    [InlineData("ContosoArea/Policies/PINComplexity/LowercaseLetters", "PIN complexity: lowercase letters")]
    [InlineData("ContosoArea/SomeSetting", "Contoso area: some setting")]
    [InlineData("ContosoSetting", "Contoso setting")]
    public void A_failed_setting_reads_in_plain_words(string token, string expected)
        => Assert.Equal(expected, SettingNames.Friendly(token));

    [Fact]
    public void Windows_Hello_settings_on_a_virtual_machine_are_kept_apart_and_not_counted()
    {
        (int, int?, IEnumerable<object>) Event(string path) => (2, 4, new object[] { path, -2147024891 });
        var events = new List<(int Level, int? ProcessId, IEnumerable<object> Values)>
        {
            Event("./User/Vendor/MSFT/PassportForWork/" + TenantLike + "/Policies/PINComplexity/LowercaseLetters"),
            Event("./User/Vendor/MSFT/PassportForWork/" + TenantLike + "/Policies/PINComplexity/UppercaseLetters"),
        };
        var onVm = ProfileErrorsProbe.Summarize(events, _ => true, noWindowsHello: true);
        Assert.Equal(0, onVm.Errors);
        Assert.Empty(onVm.Settings);
        Assert.Equal(2, onVm.NotApplicableErrors);
        Assert.Equal(2, onVm.NotApplicable.Count);

        // A physical device: the same settings are failed settings.
        var physical = ProfileErrorsProbe.Summarize(events, _ => true);
        Assert.Equal(2, physical.Errors);
        Assert.Equal(2, physical.Settings.Count);
        Assert.Empty(physical.NotApplicable);
    }

    [Fact]
    public void A_command_on_an_Office_installation_is_no_failed_setting_whatever_its_status()
    {
        // Microsoft 365 Apps is an app: the work apps judge its installation with the Office CSP's own status,
        // so an error or warning on its Installation node never makes a failed setting, succeeded or not.
        (int, int?, IEnumerable<object>) Event(int level, string path) => (level, 4, new object[] { path, -2102722558 });
        var events = new List<(int Level, int? ProcessId, IEnumerable<object> Values)>
        {
            Event(2, "./Vendor/MSFT/Office/Installation/install-one/install"),
            Event(2, "./Device/Vendor/MSFT/Office/Installation/install-two/install"),
            Event(1, "./User/Vendor/MSFT/Office/Installation/install-three"),
            Event(3, "./Vendor/MSFT/Office/Installation/CurrentStatus"),
            Event(2, "./Vendor/MSFT/Policy/Config/Defender/AllowRealtimeMonitoring"),
        };
        var summary = ProfileErrorsProbe.SummarizeTimed(events.Select(e => (e.Item1, e.Item2, e.Item3, (DateTime?)null)), _ => true);
        Assert.Equal(4, summary.OfficeInstallation);
        Assert.Equal(1, summary.Errors);
        Assert.Equal(0, summary.Warnings);
        Assert.DoesNotContain(summary.Settings, s => s.IndexOf("Office", StringComparison.OrdinalIgnoreCase) >= 0);

        Assert.True(ProfileErrorsProbe.OfficeInstallation("./Vendor/MSFT/Office/Installation/x/install"));
        Assert.False(ProfileErrorsProbe.OfficeInstallation("./Vendor/MSFT/Office/Other"));
        Assert.False(ProfileErrorsProbe.OfficeInstallation("./Vendor/MSFT/Policy/Config/Defender/AllowRealtimeMonitoring"));
        Assert.False(ProfileErrorsProbe.OfficeInstallation(null));

        // The report says where they went; the row itself does not count them.
        Assert.Contains("1 MDM event on the Microsoft 365 Apps installation (judged with the work apps, not counted here)", DeviceSettingRows.OfficeReport(new ProfileErrorsReadout { OfficeInstallation = 1 }));
        Assert.Equal("", DeviceSettingRows.OfficeReport(new ProfileErrorsReadout()));
    }

    [Fact]
    public void Not_applicable_settings_make_an_Info_row_with_no_step_and_no_attention()
    {
        var readouts = new DeviceReadouts
        {
            Machine = new MachineReadout { VirtualMachine = true, MultiSession = true },
            Profiles = new ProfileErrorsReadout { NotApplicableErrors = 2, NotApplicable = new List<string> { "PassportForWork/Policies/PINComplexity/LowercaseLetters" } },
        };
        var row = DeviceSettingRows.Profiles(Status(readouts), readouts.Profiles);
        Assert.Equal(HealthStatus.Pass, row.Status);
        Assert.True(row.Info);
        Assert.Equal("Info", row.StatusWord);
        Assert.Equal(HealthFix.None, row.Fix);
        Assert.Equal("", HealthChecks.NextStep(row));
        Assert.Equal("Not applicable on this device: 1 Windows Hello setting", row.Detail);
        Assert.Contains("Windows Hello PIN: lowercase letters", row.ReportDetail);
        Assert.Contains("multi-session host", row.ReportDetail);

        // Home: not "to check", and the status line says healthy.
        var rows = HealthView.Rows(new[] { row });
        Assert.Equal("All 1 checks OK.", HealthView.Verdict(rows));
        Assert.Equal(Tone.Success, HealthChecks.Summary(new[] { row }).Tone);
        Assert.Empty(HealthChecks.Cards(new[] { row }));
        Assert.True(rows.Single().Info);
    }

    [Fact]
    public void Real_failures_still_count_and_read_plainly_without_a_GUID()
    {
        var readouts = new DeviceReadouts
        {
            Machine = new MachineReadout { VirtualMachine = false, MultiSession = false },
            Profiles = new ProfileErrorsReadout { Errors = 1, Settings = new List<string> { "PassportForWork/Policies/PINComplexity/LowercaseLetters" } },
        };
        var row = DeviceSettingRows.Profiles(Status(readouts), readouts.Profiles);
        Assert.Equal(HealthStatus.Warn, row.Status);
        Assert.False(row.Info);
        Assert.Equal("1 setting failed in the last 7 days: Windows Hello PIN: lowercase letters", row.Detail);
        Assert.Equal(HealthFix.RetryAppsAndPolicies, row.Fix);
        var card = HealthChecks.Card(row);
        Assert.DoesNotContain(TenantLike, card.Title + card.Detail, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void A_setting_that_failed_on_removal_reads_removing_failed_and_one_that_failed_to_apply_does_not()
    {
        const string certificate = "./Device/Vendor/MSFT/RootCATrustedCertificates/TrustedPublisher/abcdef0123456789abcdef0123456789abcdef01/EncodedCertificate";
        (int, int?, IEnumerable<object>) Event(string commandType, string path) =>
            (2, 4, new object[] { "Configuration source", "MDMDeviceWithAAD", "RootCATrustedCertificates", commandType, path, "Unknown Win32 Error code: 0x86000011" });
        var events = new List<(int Level, int? ProcessId, IEnumerable<object> Values)>
        {
            // Newest first: the removal of the certificate failed; the OOBE setting failed on Add.
            Event("Clear: first phase of Delete", certificate),
            Event("Add: from Replace or Add", "./Device/Vendor/MSFT/Policy/Config/System/AllowOOBEUpdates"),
            Event("Add: from Replace or Add", certificate),
        };
        var summary = ProfileErrorsProbe.Summarize(events, _ => true);
        Assert.Equal(3, summary.Errors);
        Assert.Equal(new[] { "TrustedPublisher/abcdef0123456789abcdef0123456789abcdef01/EncodedCertificate" }, summary.Removals);
        Assert.False(ProfileErrorsProbe.IsRemoval(new object[] { "Add: from Replace or Add", "./Vendor/MSFT/Policy/Config/A/B" }));
        Assert.True(ProfileErrorsProbe.IsRemoval(new object[] { "(Clear: first phase of Delete)" }));

        var readouts = new DeviceReadouts { Machine = new MachineReadout { VirtualMachine = false, MultiSession = false }, Profiles = summary };
        var row = DeviceSettingRows.Profiles(Status(readouts), readouts.Profiles);
        Assert.Equal("2 settings failed in the last 7 days: removing Trusted Publisher certificate ABCDEF01… (encoded certificate) failed; System: allow OOBE updates", row.Detail);
        Assert.Contains("settings: removing Trusted Publisher certificate ABCDEF01… (encoded certificate) (TrustedPublisher/abcdef0123456789abcdef0123456789abcdef01/EncodedCertificate) failed; System: allow OOBE updates (System/AllowOOBEUpdates)", row.ReportDetail, StringComparison.Ordinal);

        // An older service sends no removals: every setting reads as before.
        summary.Removals = null;
        Assert.Equal("2 settings failed in the last 7 days: Trusted Publisher certificate ABCDEF01… (encoded certificate); System: allow OOBE updates",
            DeviceSettingRows.Profiles(Status(readouts), summary).Detail);
    }

    [Fact]
    public void A_failed_setting_says_when_it_last_failed_and_the_hint_says_a_failure_stays_listed()
    {
        var newest = DateTime.UtcNow.AddHours(-2);
        (int, int?, IEnumerable<object>, DateTime?) Event(string path, DateTime? utc) =>
            (2, 4, new object[] { "Configuration source", "MDMDeviceWithAAD", "Policy", "Add: from Replace or Add", path, "Unknown Win32 Error code: 0x86000011" }, utc);
        var events = new List<(int Level, int? ProcessId, IEnumerable<object> Values, DateTime? Utc)>
        {
            // Newest first: the OOBE setting twice, the newest time is the one kept.
            Event("./Device/Vendor/MSFT/Policy/Config/System/AllowOOBEUpdates", newest),
            Event("./Device/Vendor/MSFT/Policy/Config/System/AllowOOBEUpdates", newest.AddDays(-1)),
            Event("./Device/Vendor/MSFT/Policy/Config/Update/ActiveHoursStart", null),
        };
        var summary = ProfileErrorsProbe.SummarizeTimed(events, _ => true);
        Assert.Equal(new[] { newest, DateTime.MinValue }, summary.SettingTimes);

        var readouts = new DeviceReadouts { Machine = new MachineReadout { VirtualMachine = false, MultiSession = false }, Profiles = summary };
        var row = DeviceSettingRows.Profiles(Status(readouts), readouts.Profiles);
        // The row names when each last failed; a setting without a time has no date.
        Assert.StartsWith("2 settings failed in the last 7 days: System: allow OOBE updates, last failed ", row.Detail, StringComparison.Ordinal);
        Assert.EndsWith(ToolRuns.ShortWhen(newest, TimeZoneInfo.Local, DateTime.UtcNow) + "; " + SettingNames.Friendly("Update/ActiveHoursStart"), row.Detail, StringComparison.Ordinal);
        Assert.Contains("(System/AllowOOBEUpdates), last failed " + ToolRuns.FullWhen(newest, TimeZoneInfo.Local), row.ReportDetail, StringComparison.Ordinal);
        // The hint promises no fix: a failure stays listed for 7 days, Retry asks for the current settings.
        Assert.Equal(HealthChecks.ProfilesFailedHint, HealthChecks.Hint(HealthChecks.Profiles, false));
        Assert.Contains("stays listed for 7 days", HealthChecks.ProfilesFailedHint, StringComparison.Ordinal);
        Assert.DoesNotContain("applies them again", HealthChecks.ProfilesFailedHint, StringComparison.Ordinal);
    }

    // ---- 2. The clock on a virtual machine ------------------------------------------------

    [Theory]
    [InlineData(true, 1, true)]
    [InlineData(true, 0, false)]
    [InlineData(false, 1, false)]
    public void The_host_keeps_the_clock_only_on_a_virtual_machine_with_the_Hyper_V_provider(bool vm, int enabled, bool expected)
        => Assert.Equal(expected, ClockProbe.HostTimeProvider(vm, enabled));

    [Fact]
    public void An_unknown_machine_kind_says_nothing_about_the_host_clock()
    {
        Assert.Null(ClockProbe.HostTimeProvider(null, 1));
        Assert.False(ClockProbe.HostTimeProvider(true, null));
    }

    [Theory]
    [InlineData("no-answer")]
    [InlineData("no-source")]
    public void A_virtual_machine_with_the_Hyper_V_time_provider_is_synced_by_its_host(string unavailable)
    {
        var row = DeviceSettingRows.Clock(Status(null), new ClockReadout { Source = "ntp", Unavailable = unavailable, HostTimeProvider = true });
        Assert.Equal(HealthStatus.Pass, row.Status);
        Assert.True(row.Info);
        Assert.Equal("Synced by the virtual machine host", row.Detail);
        Assert.Equal(HealthFix.None, row.Fix);
        Assert.Contains("Hyper-V time provider", row.ReportDetail);
    }

    [Fact]
    public void A_virtual_machine_without_the_provider_and_a_physical_device_keep_the_check()
    {
        var withoutProvider = DeviceSettingRows.Clock(Status(null), new ClockReadout { Source = "ntp", Unavailable = "no-answer", HostTimeProvider = false });
        Assert.Equal(HealthStatus.Warn, withoutProvider.Status);
        Assert.Equal("Unknown: the time source did not answer", withoutProvider.Detail);
        var physical = DeviceSettingRows.Clock(Status(null), new ClockReadout { Source = "ntp", Unavailable = "no-answer" });
        Assert.Equal(HealthStatus.Warn, physical.Status);
        Assert.False(physical.Info);
        // A stopped time service stays a check with Sync clock, also on a virtual machine.
        var stopped = DeviceSettingRows.Clock(Status(null), new ClockReadout { Source = "ntp", Unavailable = "not-running", HostTimeProvider = true });
        Assert.Equal(HealthStatus.Warn, stopped.Status);
        Assert.Equal(HealthFix.SyncClock, stopped.Fix);
        // A measured offset is judged as everywhere.
        var measured = DeviceSettingRows.Clock(Status(null), new ClockReadout { Source = "ntp", OffsetSeconds = 400, HostTimeProvider = true });
        Assert.Equal(HealthStatus.Fail, measured.Status);
    }

    // ---- 3. The IME row reads once ---------------------------------------------------------

    [Fact]
    public void A_failed_check_in_reads_once_in_the_row()
    {
        var status = new StatusInfo { Enrolled = true, ImeCheckInErrorUtc = "2026-11-12T13:22:00Z" };
        var source = new FakeHealthSource { Now = Now };
        var rows = HealthView.Rows(HealthChecks.Run(source, status, out _));
        var ime = rows.Single(r => r.Name == HealthView.AppInstaller);
        Assert.StartsWith("Last attempt failed (no error code in the log), ", ime.Detail);
        Assert.DoesNotContain("Last check-in: Last", ime.Detail);
        Assert.DoesNotContain("failed:", ime.Detail);

        // With a check-in before it, and a code.
        status.LastImeCheckInUtc = "2026-11-12T12:40:00Z";
        status.ImeCheckInError = "401";
        var withLast = HealthView.Rows(HealthChecks.Run(source, status, out _)).Single(r => r.Name == HealthView.AppInstaller);
        Assert.StartsWith("Last attempt failed (sign-in refused, 401), ", withLast.Detail);
        Assert.Contains(". Last check-in ", withLast.Detail);
    }

    // ---- 13. The location service's fallback is no failed check-in ---------------------------

    private static ImeCheckInFacts EvaluateCheckIn(params (DateTime Utc, string Message)[] records)
    {
        var table = ImeLogPatternTable.Load(PatternFile());
        var rules = ImeCheckInEvidence.Matchers(table.CheckIn);
        return ImeCheckInEvidence.Evaluate(records, rules);
    }

    [Fact]
    public void A_failure_followed_by_the_location_services_success_is_no_failure()
    {
        var t = Now.AddMinutes(-30);
        var result = EvaluateCheckIn(
            (t.AddHours(-2), "Get policies = [{\"Id\":\"" + AppA + "\"}]"),
            (t, "[Location Service] Failed to Get Endpoint From LocationServiceServiceAddressesController with url checkin.dm.contoso.example/RestUserAuthLocationService/RestUserAuthLocationService/Certificate/ServiceAddresses"),
            (t, "[Location Service] Calling LocationService ServiceAddresses Controller with https://manage.contoso.example/RestUserAuthLocationService/RestUserAuthLocationService/Certificate/ServiceAddresses"),
            (t, "[Location Service] Success!! LocationService ServiceAddresses Controller with https://manage.contoso.example/RestUserAuthLocationService/RestUserAuthLocationService/Certificate/ServiceAddresses statusCode = OK"),
            (t.AddSeconds(1), "Got address for service: SideCarGatewayService https://contoso.example/SideCar/"));
        Assert.Null(result.LastFailureUtc);
        Assert.Equal(t.AddHours(-2), result.LastSuccessUtc);
    }

    [Fact]
    public void A_failure_without_a_following_success_is_still_a_failure()
    {
        var t = Now.AddMinutes(-30);
        var result = EvaluateCheckIn(
            (t.AddHours(-2), "Get policies = [{\"Id\":\"" + AppA + "\"}]"),
            (t, "[Location Service] Failed to Get Endpoint From LocationServiceServiceAddressesController with url checkin.dm.contoso.example/RestUserAuthLocationService/ServiceAddresses"));
        Assert.Equal(t, result.LastFailureUtc);

        // A success before the failure does not cancel it.
        var earlier = EvaluateCheckIn(
            (t.AddMinutes(-10), "[Location Service] Success!! LocationService ServiceAddresses Controller statusCode = OK"),
            (t, "[Location Service] Failed to Get Endpoint From LocationServiceServiceAddressesController with url checkin.dm.contoso.example/x"));
        Assert.Equal(t, earlier.LastFailureUtc);

        // A later successful call (the next attempt) recovers it too; the success is no check-in itself.
        var later = EvaluateCheckIn(
            (t, "[Location Service] Failed to Get Endpoint From LocationServiceServiceAddressesController with url checkin.dm.contoso.example/x"),
            (t.AddMinutes(10), "[Location Service] Success!! LocationService ServiceAddresses Controller statusCode = OK"));
        Assert.Null(later.LastFailureUtc);
        Assert.Null(later.LastSuccessUtc);
    }

    private sealed class FakeHealthSource : IHealthSource
    {
        public DateTime Now { get; set; }

        public DateTime UtcNow => Now;
        public string ImeServiceStatus() => "Running";
        public DsregInfo Dsreg() => new() { AzureAdJoined = "YES", AzureAdPrt = "YES", TenantName = "Contoso" };
        public DateTime? MdmCertificateExpiryUtc() => Now.AddDays(300);
        public bool CanReach(string host, int port, int timeoutMs) => true;
        public double FreeSystemDriveGB() => 100;
        public bool ServicingRestartPending() => false;
    }

    private static string PatternFile()
    {
        var dir = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "EndpointToolbelt.slnx"))) { dir = dir.Parent; }
        Assert.True(dir != null, "Repository root not found.");
        return Path.Combine(dir.FullName, "src", "Engine", "ImeLogPatterns.json");
    }

    // ---- 12. A connect task that faults after the time-out is observed -----------------------

    // No GC.Collect / WaitForPendingFinalizers here: in a test process with WPF windows on STA
    // threads that wait can block for good (it hung a CI test run). The test checks
    // the mechanism instead: after a time-out a continuation reads the late fault, which observes it.
    [Fact]
    public async Task A_connect_task_that_faults_after_the_time_out_is_observed()
    {
        var pending = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        Assert.False(SystemHealthSource.WaitObserved(pending.Task, 10, out var observer));
        Assert.NotNull(observer);
        pending.SetException(new ObjectDisposedException("TcpClient", "connect ended after the client was disposed"));
        Assert.True(await Task.WhenAny(observer, Task.Delay(TimeSpan.FromSeconds(10))) == observer, "The continuation that observes the fault did not run.");
        Assert.Equal(TaskStatus.RanToCompletion, observer.Status);
        Assert.True(pending.Task.IsFaulted);
    }

    [Fact]
    public void A_connect_task_that_finishes_in_time_needs_no_observer()
    {
        var done = Task.FromResult(true);
        Assert.True(SystemHealthSource.WaitObserved(done, 10, out var observer));
        Assert.Null(observer);
    }

    // ---- 6. An earlier revision's failed attempt ---------------------------------------------

    // 0x8007EA68 as the IME writes it: a signed 32-bit number (60008, PSAppDeployToolkit's range).
    private const long PsadtSigned = -2146964888L;

    [Fact]
    public void The_engine_keeps_an_earlier_revisions_failed_attempt_as_evidence()
    {
        var h = new EngineHarness();
        var user = EngineAppDiagnosisTests.UserOne;
        EngineAppDiagnosisTests.AddApp(h.Registry, user, AppA, 1, intent: 1, state: 5000, code: PsadtSigned, updated: "11/11/2026 09:30:00");
        EngineAppDiagnosisTests.AddApp(h.Registry, user, AppA, 2, intent: 1, state: null, compliance: 2, updated: "11/11/2026 09:35:00");
        // Another app whose earlier revision succeeded: nothing to show.
        EngineAppDiagnosisTests.AddApp(h.Registry, user, AppB, 1, intent: 3, state: 1000, compliance: 1);
        EngineAppDiagnosisTests.AddApp(h.Registry, user, AppB, 2, intent: 3, state: null, compliance: 2);
        var run = h.NewRun("diag0057", "DiagnoseApps");
        run.CallerSid = EngineAppDiagnosisTests.EntraSid(user);

        Assert.Equal(EngineExitCode.Success, new DiagnoseAppsHandler().Run(run));

        var apps = h.Records("app-diagnosis");
        var a = apps.Single(x => x.Str("app") == AppA);
        Assert.Equal("2", a.Str("revision"));
        Assert.Equal("AVAILABLE", a.Str("verdict"));
        Assert.Equal("1", a.Str("earlierrev"));
        Assert.Equal("0x8007EA68", a.Str("earliercode"));
        Assert.Equal("2026-11-11T09:30:00Z", a.Str("earlierutc"));
        var b = apps.Single(x => x.Str("app") == AppB);
        Assert.Equal("", b.Str("earliercode"));
    }

    [Fact]
    public void An_earlier_versions_failure_shows_as_the_last_attempt_with_the_decoded_code()
    {
        var app = Evidence(verdict: "AVAILABLE", intent: "available");
        app.EarlierRevision = 1;
        app.EarlierCode = "0x8007EA68";
        app.EarlierText = "2026-11-11T09:30:00Z";
        var f = AppDecisions.Decide(app, new[] { app }, Now, Amsterdam);

        // The current revision's state stays the verdict.
        Assert.Equal(AppCase.Offered, f.Case);
        Assert.StartsWith("Last attempt (an earlier version of this app, 11 Nov): failed, exit code 60008.", f.Evidence);
        Assert.Contains("PSAppDeployToolkit's own range (60000 to 68999)", f.Evidence);
        Assert.Contains(@"%ProgramData%\Logs\Software", f.Support);
        // Copy details for IT carries it.
        var card = f.Card();
        Assert.Contains("exit code 60008", card.Detail);
        Assert.Contains(@"%WINDIR%\Logs\Software", card.Support);
    }

    [Theory]
    [InlineData("0x8007EA68", 60008)]
    [InlineData("0x80070643", 1603)]
    public void An_HRESULT_from_the_IME_carries_the_installers_exit_code(string code, int exit)
        => Assert.Equal(exit, AppDecisions.InstallerExitCode(code));

    [Fact]
    public void Only_the_PSAppDeployToolkit_range_is_named_and_no_code_gets_a_meaning()
    {
        Assert.Null(AppDecisions.InstallerExitCode("0x87D1041C"));
        Assert.Equal("", AppDecisions.PsadtSentence("0x80070643"));
        Assert.Equal("", AppDecisions.PsadtSentence("0x87D1041C"));
        Assert.NotEqual("", AppDecisions.PsadtSentence("0x8007EA68"));
        Assert.Equal("exit code 1603", AppDecisions.CodeWords("0x80070643"));
        Assert.Equal("error 0x87D1041C", AppDecisions.CodeWords("0x87D1041C"));
        // The current attempt's code is said the same way.
        var f = AppDecisions.Decide(Evidence(verdict: "RETRY-HELPS", code: "0x8007EA68"), Array.Empty<AppEvidence>(), Now, Amsterdam);
        Assert.Contains("(exit code 60008, 0x8007EA68)", f.Text);
        Assert.Contains("PSAppDeployToolkit", f.Evidence);
    }

    [Fact]
    public void A_current_attempt_hides_the_earlier_one()
    {
        var app = Evidence(verdict: "RETRY-HELPS", code: "0x80070643");
        app.Enforcement = 5000;
        app.EarlierRevision = 1;
        app.EarlierCode = "0x8007EA68";
        Assert.Equal("", AppDecisions.EarlierAttempt(app, Amsterdam));
    }

    // ---- 7. Detection evidence --------------------------------------------------------------

    private static CmTraceRecord Rec(string message, DateTime utc, long thread = 21) => new() { Message = message, Utc = utc, Thread = thread, Source = "AgentExecutor.log", Component = "AgentExecutor" };

    [Fact]
    public void The_newest_detection_script_run_is_read_from_the_agent_log()
    {
        var table = ImeLog.Rules(PatternFile());
        var t = Now.AddHours(-1);
        var records = new[]
        {
            Rec("ExecutorLog AgentExecutor gets invoked", t),
            Rec(@"cmd line for running powershell is -NoProfile -executionPolicy bypass -file  ""C:\Program Files (x86)\Microsoft Intune Management Extension\Content\DetectionScripts\" + AppA + @"_2.ps1"" ", t.AddSeconds(1)),
            Rec("runAs32BitOn64 = False, so Disable Wow64FsRedirection", t.AddSeconds(1)),
            Rec("Powershell exit code is 1", t.AddSeconds(3)),
            Rec("length of out=2", t.AddSeconds(3)),
            Rec("length of error=0", t.AddSeconds(3)),
            Rec("Powershell script is failed to execute", t.AddSeconds(3)),
            // Another app's script on another thread, and a remediation script that is no detection.
            Rec(@"cmd line for running powershell is -file ""C:\Windows\IMECache\DetectionScripts\" + AppB + @"_1.ps1""", t.AddSeconds(2), 22),
            Rec("runAs32BitOn64 = True, so Enable Wow64FsRedirection", t.AddSeconds(2), 22),
            Rec("Powershell exit code is 0", t.AddSeconds(4), 22),
            Rec("length of out=14", t.AddSeconds(4), 22),
            Rec("ExecutorLog AgentExecutor gets invoked", t.AddSeconds(10), 22),
            Rec(@"cmd line for running powershell is -file ""C:\Windows\IMECache\HealthScripts\remediate.ps1""", t.AddSeconds(11), 22),
            Rec("Powershell exit code is 5", t.AddSeconds(12), 22),
        };
        var runs = ImeLog.DetectionRuns(records, table.DetectionRules, new HashSet<string>(new[] { AppA, AppB }, StringComparer.Ordinal));

        var a = runs[AppA];
        Assert.Equal(2, a.Revision);
        Assert.False(a.Ran32Bit);
        Assert.Equal(1, a.ExitCode);
        Assert.False(a.Output);
        Assert.True(a.NotPresent);
        var b = runs[AppB];
        Assert.True(b.Ran32Bit);
        Assert.Equal(0, b.ExitCode);
        Assert.True(b.Output);
        Assert.False(b.NotPresent);
    }

    [Fact]
    public void A_detection_script_PowerShell_refused_keeps_its_exit_code_and_names_the_reason()
    {
        // The IME names the script's file again in the same run: in the lines that prepare it and in
        // the error text. Those lines continue the run; the error text gives the reason, not the text.
        var table = ImeLog.Rules(PatternFile());
        var t = Now.AddHours(-1);
        var script = @"C:\Program Files (x86)\Microsoft Intune Management Extension\Content\DetectionScripts\" + AppA + "_1.ps1";
        var records = new[]
        {
            Rec("ExecutorLog AgentExecutor gets invoked", t),
            Rec("Adding argument powershellDetection with value " + script + " to the named argument list.", t),
            Rec(script, t),
            Rec(script + "quotedResultFilePath.txt", t),
            Rec(@"cmd line for running powershell is -NoProfile -executionPolicy bypass -file  """ + script + @""" ", t.AddSeconds(1)),
            Rec("runAs32BitOn64 = False, so Disable Wow64FsRedirection", t.AddSeconds(1)),
            Rec("Powershell exit code is 1", t.AddSeconds(2)),
            Rec("length of out=2", t.AddSeconds(2)),
            Rec("length of error=667", t.AddSeconds(2)),
            Rec("error from script =File " + script + " cannot be loaded. The file " + script + " is not digitally signed. You cannot run this script on the current system.\n    + FullyQualifiedErrorId : UnauthorizedAccess", t.AddSeconds(2)),
            Rec("Powershell script is failed to execute", t.AddSeconds(2)),
            Rec("write output done. output = , error = File " + script + " cannot be loaded. The file " + script + " is not digitally signed.", t.AddSeconds(2)),
        };
        var runs = ImeLog.DetectionRuns(records, table.DetectionRules, new HashSet<string>(new[] { AppA }, StringComparer.Ordinal));

        var a = runs[AppA];
        Assert.Equal(1, a.Revision);
        Assert.False(a.Ran32Bit);
        Assert.Equal(1, a.ExitCode);
        Assert.Equal(667, a.ErrorLength);
        Assert.Equal("unsigned", a.Refusal);
        Assert.True(a.Refused);
        // A refused run says nothing about the app.
        Assert.False(a.NotPresent);
    }

    [Fact]
    public void Script_output_with_a_refusals_words_is_no_refusal()
    {
        // A detection script that prints a refusal's words to its output still ran.
        var table = ImeLog.Rules(PatternFile());
        var t = Now.AddHours(-1);
        var script = @"C:\Program Files (x86)\Microsoft Intune Management Extension\Content\DetectionScripts\" + AppA + "_1.ps1";
        var records = new[]
        {
            Rec("ExecutorLog AgentExecutor gets invoked", t.AddSeconds(1)),
            Rec(@"cmd line for running powershell is -NoProfile -executionPolicy bypass -file  """ + script + @""" ", t.AddSeconds(1)),
            Rec("Powershell exit code is 0", t.AddSeconds(2)),
            Rec("length of out=40", t.AddSeconds(2)),
            Rec("length of error=2", t.AddSeconds(2)),
            Rec("write output done. output = Contoso found; ConstrainedLanguage is not digitally signed, error = ", t.AddSeconds(2)),
            Rec("Agent executor completed.", t.AddSeconds(2)),
        };
        var a = ImeLog.DetectionRuns(records, table.DetectionRules, new HashSet<string>(new[] { AppA }, StringComparer.Ordinal))[AppA];
        Assert.Equal(0, a.ExitCode);
        Assert.True(a.Output);
        Assert.Equal("", a.Refusal);
        Assert.False(a.NotPresent);
    }

    /// <summary>
    /// As on a real device: the agent writes its SYSTEM runs in the device's clock and a user-session run
    /// in the user's own time zone without a bias, here an hour ahead. A detection run in SYSTEM, the
    /// requirement script refused in the user's session, and a later detection run in SYSTEM, in the
    /// order the agent wrote them.
    /// </summary>
    private static (CmTraceRecord[] Records, DateTime Start, string Script) UserSessionSequence()
    {
        var t = Now.AddHours(-3);
        var script = @"C:\Program Files (x86)\Microsoft Intune Management Extension\Content\DetectionScripts\" + AppA + "_1.ps1";
        var user = t.AddMinutes(1).AddHours(1);
        var records = new[]
        {
            Rec("ExecutorLog AgentExecutor gets invoked", t, 1),
            Rec("Adding argument powershellDetection with value " + script + " to the named argument list.", t, 1),
            Rec(@"cmd line for running powershell is -NoProfile -executionPolicy bypass -file  """ + script + @""" ", t, 1),
            Rec("Powershell exit code is 0", t.AddSeconds(1), 1),
            Rec("length of out=40", t.AddSeconds(1), 1),
            Rec("length of error=2", t.AddSeconds(1), 1),
            Rec("Agent executor completed.", t.AddSeconds(1), 1),
            Rec("ExecutorLog AgentExecutor gets invoked", user, 1),
            Rec("Adding argument powershellDetection with value " + script + " to the named argument list.", user, 1),
            Rec(@"cmd line for running powershell is -NoProfile -executionPolicy bypass -file  """ + script + @""" ", user, 1),
            Rec("Powershell exit code is 1", user, 1),
            Rec("length of out=2", user, 1),
            Rec("length of error=667", user, 1),
            Rec("error from script =File " + script + " cannot be loaded. The file " + script + " is not digitally signed.\n    + FullyQualifiedErrorId : UnauthorizedAccess", user, 1),
            Rec("write output done. output = , error = File " + script + " cannot be loaded.", user, 1),
            Rec("Agent executor completed.", user, 1),
            Rec("ExecutorLog AgentExecutor gets invoked", t.AddMinutes(2), 1),
            Rec(@"cmd line for running powershell is -NoProfile -executionPolicy bypass -file  """ + script + @""" ", t.AddMinutes(2), 1),
            Rec("Powershell exit code is 0", t.AddMinutes(2), 1),
            Rec("length of out=40", t.AddMinutes(2), 1),
            Rec("Agent executor completed.", t.AddMinutes(2), 1),
        };
        return (records, t, script);
    }

    private static CmTraceRecord AppLog(string message, DateTime utc) => new() { Message = message, Utc = utc, Thread = 12, Source = "AppWorkload.log", Component = "AppWorkload" };

    [Fact]
    public void Without_the_app_log_the_agents_own_order_decides_and_a_run_in_another_clock_is_placed_before_the_next()
    {
        // The app log that says which script ran has rotated away. The agent's order is the order the runs
        // happened in: the SYSTEM run after the user-session one is the newest, never the run that only
        // reads as later. The user-session run cannot be after the next run: it gets the line before it.
        var table = ImeLog.Rules(PatternFile());
        var (records, t, _) = UserSessionSequence();
        var runs = ImeLog.DetectionRuns(records, table.DetectionRules, new HashSet<string>(new[] { AppA }, StringComparer.Ordinal), nowUtc: Now);
        var a = runs[AppA];
        Assert.Equal(t.AddMinutes(2), a.Utc);
        Assert.Equal(0, a.ExitCode);
        Assert.Equal("", a.Kind);
        Assert.Empty(runs.Requirement);

        // Only the refused run: it stays a refusal, placed at the line before it, and nothing claims which script it was.
        var refusedOnly = records.Take(16).ToArray();
        var r = ImeLog.DetectionRuns(refusedOnly, table.DetectionRules, new HashSet<string>(new[] { AppA }, StringComparer.Ordinal), nowUtc: t.AddMinutes(5))[AppA];
        Assert.Equal("unsigned", r.Refusal);
        Assert.False(r.NotPresent);
        Assert.True(r.ClockShifted);
        Assert.Equal(t.AddSeconds(1), r.Utc);
        Assert.Equal("", r.Kind);
    }

    [Fact]
    public void The_app_log_names_the_requirement_run_and_its_user_session_clock()
    {
        // The app log saves each script before its run, in the device's clock: the refused user-session run
        // is the requirement script's, an hour off. It is kept apart and never stands for the detection script.
        var table = ImeLog.Rules(PatternFile());
        var (records, t, script) = UserSessionSequence();
        var saves = ImeLog.ScriptSaves(new[]
        {
            AppLog("[Win32App] Detection script file " + script + " is saved.", t.AddSeconds(-1)),
            AppLog("[Win32App] Detection script file " + script + " is deleted.", t.AddSeconds(2)),
            AppLog("[Win32App] Requirement script file " + script + " is saved.", t.AddMinutes(1).AddSeconds(-1)),
            AppLog("[Win32App] Detection script file " + script + " is saved.", t.AddMinutes(2).AddSeconds(-1)),
        }, table.ScriptKindRules);
        Assert.Equal(3, saves.Count);
        var runs = ImeLog.DetectionRuns(records, table.DetectionRules, new HashSet<string>(new[] { AppA }, StringComparer.Ordinal), saves: saves, nowUtc: Now);

        var detection = runs[AppA];
        Assert.Equal(ImeDetectionRun.DetectionKind, detection.Kind);
        Assert.Equal(t.AddMinutes(2), detection.Utc);
        Assert.Equal(0, detection.ExitCode);

        var requirement = runs.Requirement[AppA];
        Assert.Equal(ImeDetectionRun.RequirementKind, requirement.Kind);
        Assert.Equal("unsigned", requirement.Refusal);
        Assert.True(requirement.ClockShifted);
        Assert.Equal(t.AddMinutes(1), requirement.Utc);
    }

    [Fact]
    public void The_app_log_says_in_which_session_each_script_ran()
    {
        // After each save the app log names the session it launches the script in: the requirement script
        // here in the user's session (the requirement rule runs it with the user's credentials).
        var table = ImeLog.Rules(PatternFile());
        var (records, t, script) = UserSessionSequence();
        var saves = ImeLog.ScriptSaves(new[]
        {
            AppLog("[Win32App] Detection script file " + script + " is saved.", t.AddSeconds(-1)),
            AppLog("[Win32App] SideCarScriptDetectionManager Launch powershell executor in machine session", t.AddSeconds(-1)),
            AppLog("[Win32App] Requirement script file " + script + " is saved.", t.AddMinutes(1).AddSeconds(-1)),
            AppLog("[Win32App] SideCarScriptRequirementManager Launch powershell executor in user session", t.AddMinutes(1).AddSeconds(-1)),
            AppLog("[Win32App] Detection script file " + script + " is saved.", t.AddMinutes(2).AddSeconds(-1)),
            // A session line far from any save belongs to none.
            AppLog("[Win32App] SideCarScriptDetectionManager Launch powershell executor in user session", t.AddMinutes(30)),
        }, table.ScriptKindRules);
        Assert.Equal(new[] { "machine", "user", "" }, saves.Select(s => s.Session).ToArray());
        var runs = ImeLog.DetectionRuns(records, table.DetectionRules, new HashSet<string>(new[] { AppA }, StringComparer.Ordinal), saves: saves, nowUtc: Now);
        Assert.Equal("user", runs.Requirement[AppA].Session);
        Assert.Equal("", runs[AppA].Session);
    }

    [Fact]
    public void Pairing_with_the_app_log_stops_where_the_times_disagree()
    {
        // The newest save has no run in the agent log yet (and the one before it is minutes off): the
        // pairing stops there, and the runs keep an unknown script rather than a wrong one.
        var table = ImeLog.Rules(PatternFile());
        var (records, t, script) = UserSessionSequence();
        var saves = ImeLog.ScriptSaves(new[]
        {
            AppLog("[Win32App] Requirement script file " + script + " is saved.", t.AddMinutes(9)),
        }, table.ScriptKindRules);
        var runs = ImeLog.DetectionRuns(records, table.DetectionRules, new HashSet<string>(new[] { AppA }, StringComparer.Ordinal), saves: saves, nowUtc: Now);
        Assert.Equal("", runs[AppA].Kind);
        Assert.Empty(runs.Requirement);
    }

    [Fact]
    public void A_save_without_its_run_yet_is_never_paired_with_the_run_before_it()
    {
        // The app log has already saved the requirement script for the next run, half a minute after a
        // refused detection run, and the agent has not written that next run yet: the refused run stays
        // the detection script's.
        var table = ImeLog.Rules(PatternFile());
        var t = Now.AddHours(-1);
        var script = @"C:\Windows\IMECache\DetectionScripts\" + AppA + "_1.ps1";
        var records = new[]
        {
            Rec("ExecutorLog AgentExecutor gets invoked", t, 1),
            Rec(@"cmd line for running powershell is -file """ + script + @"""", t, 1),
            Rec("Powershell exit code is 1", t.AddSeconds(1), 1),
            Rec("error from script =File " + script + " cannot be loaded. The file is not digitally signed.", t.AddSeconds(1), 1),
            Rec("Agent executor completed.", t.AddSeconds(1), 1),
        };
        var saves = ImeLog.ScriptSaves(new[]
        {
            AppLog("[Win32App] Detection script file " + script + " is saved.", t.AddMilliseconds(-200)),
            AppLog("[Win32App] Requirement script file " + script + " is saved.", t.AddSeconds(30)),
        }, table.ScriptKindRules);
        var runs = ImeLog.DetectionRuns(records, table.DetectionRules, new HashSet<string>(new[] { AppA }, StringComparer.Ordinal), saves: saves, nowUtc: t.AddMinutes(1));
        Assert.Equal(ImeDetectionRun.DetectionKind, runs[AppA].Kind);
        Assert.Equal("unsigned", runs[AppA].Refusal);
        Assert.Empty(runs.Requirement);
    }

    [Fact]
    public void Two_user_session_runs_in_a_row_move_as_one_block()
    {
        // Runs at 11:00, then two user-session runs written as 12:01 and 12:02, then 11:03 and a paired
        // user-session run that shows the one-hour offset: both unpaired user-session runs move back an hour.
        var table = ImeLog.Rules(PatternFile());
        var t = Now.AddHours(-5);
        string File(string app) => @"C:\Windows\IMECache\DetectionScripts\" + app + "_1.ps1";
        CmTraceRecord[] Run(string app, DateTime at, int exit) => new[]
        {
            Rec("ExecutorLog AgentExecutor gets invoked", at, 1),
            Rec(@"cmd line for running powershell is -file """ + File(app) + @"""", at, 1),
            Rec("Powershell exit code is " + exit.ToString(CultureInfo.InvariantCulture), at, 1),
            Rec("Agent executor completed.", at, 1),
        };
        var records = Run(AppB, t, 0)
            .Concat(Run(AppA, t.AddMinutes(61), 1))
            .Concat(Run(AppA, t.AddMinutes(62), 0))
            .Concat(Run(AppB, t.AddMinutes(3), 0))
            .Concat(Run(AppB, t.AddMinutes(64), 0))
            .ToArray();
        var saves = ImeLog.ScriptSaves(new[] { AppLog("[Win32App] Requirement script file " + File(AppB) + " is saved.", t.AddMinutes(4)) }, table.ScriptKindRules);
        var runs = ImeLog.DetectionRuns(records, table.DetectionRules, new HashSet<string>(new[] { AppA, AppB }, StringComparer.Ordinal), saves: saves, nowUtc: t.AddMinutes(10));
        Assert.Equal(t.AddMinutes(2), runs[AppA].Utc);
        Assert.True(runs[AppA].ClockShifted);
        Assert.Equal(t.AddMinutes(4), runs.Requirement[AppB].Utc);
        Assert.Equal(t.AddMinutes(3), runs[AppB].Utc);
    }

    [Fact]
    public void A_run_in_its_own_clock_is_paired_with_its_own_save_rather_than_a_newer_one_an_hour_away()
    {
        // A user-session run of A written as 12:01 before a SYSTEM run of B at 11:02. B's detection save at
        // 11:02 is its own; the requirement save at 12:02 has no run yet, even though B reads as behind A.
        var table = ImeLog.Rules(PatternFile());
        var t = Now.AddHours(-3);
        string File(string app) => @"C:\Windows\IMECache\DetectionScripts\" + app + "_1.ps1";
        CmTraceRecord[] Run(string app, DateTime at, int exit) => new[]
        {
            Rec("ExecutorLog AgentExecutor gets invoked", at, 1),
            Rec(@"cmd line for running powershell is -file """ + File(app) + @"""", at, 1),
            Rec("Powershell exit code is " + exit.ToString(CultureInfo.InvariantCulture), at, 1),
            Rec("Agent executor completed.", at, 1),
        };
        var records = Run(AppA, t.AddMinutes(61), 0).Concat(Run(AppB, t.AddMinutes(2), 0)).ToArray();
        var saves = ImeLog.ScriptSaves(new[]
        {
            AppLog("[Win32App] Detection script file " + File(AppA) + " is saved.", t.AddMinutes(1)),
            AppLog("[Win32App] Detection script file " + File(AppB) + " is saved.", t.AddMinutes(2)),
            AppLog("[Win32App] Requirement script file " + File(AppB) + " is saved.", t.AddMinutes(62)),
        }, table.ScriptKindRules);
        var runs = ImeLog.DetectionRuns(records, table.DetectionRules, new HashSet<string>(new[] { AppA, AppB }, StringComparer.Ordinal), saves: saves, nowUtc: t.AddMinutes(63));
        Assert.Equal(t.AddMinutes(1), runs[AppA].Utc);
        Assert.Equal(ImeDetectionRun.DetectionKind, runs[AppB].Kind);
        Assert.Equal(t.AddMinutes(2), runs[AppB].Utc);
        Assert.Empty(runs.Requirement);
    }

    [Fact]
    public void Two_user_session_runs_behind_the_device_clock_move_as_one_block()
    {
        // Runs at 11:00, then two user-session runs written as 10:01 and 10:02, then 11:03 and a paired
        // user-session run that shows an offset of minus one hour: both unpaired runs move forward an hour.
        var table = ImeLog.Rules(PatternFile());
        var t = Now.AddHours(-5);
        string File(string app) => @"C:\Windows\IMECache\DetectionScripts\" + app + "_1.ps1";
        CmTraceRecord[] Run(string app, DateTime at, int exit) => new[]
        {
            Rec("ExecutorLog AgentExecutor gets invoked", at, 1),
            Rec(@"cmd line for running powershell is -file """ + File(app) + @"""", at, 1),
            Rec("Powershell exit code is " + exit.ToString(CultureInfo.InvariantCulture), at, 1),
            Rec("Agent executor completed.", at, 1),
        };
        var records = Run(AppB, t, 0)
            .Concat(Run(AppA, t.AddMinutes(-59), 1))
            .Concat(Run(AppA, t.AddMinutes(-58), 0))
            .Concat(Run(AppB, t.AddMinutes(3), 0))
            .Concat(Run(AppB, t.AddMinutes(-56), 0))
            .ToArray();
        var saves = ImeLog.ScriptSaves(new[] { AppLog("[Win32App] Requirement script file " + File(AppB) + " is saved.", t.AddMinutes(4)) }, table.ScriptKindRules);
        var runs = ImeLog.DetectionRuns(records, table.DetectionRules, new HashSet<string>(new[] { AppA, AppB }, StringComparer.Ordinal), saves: saves, nowUtc: t.AddMinutes(10));
        Assert.Equal(t.AddMinutes(2), runs[AppA].Utc);
        Assert.True(runs[AppA].ClockShifted);
        Assert.Equal(t.AddMinutes(4), runs.Requirement[AppB].Utc);
        Assert.Equal(t.AddMinutes(3), runs[AppB].Utc);
    }

    [Fact]
    public void A_user_session_run_behind_the_device_clock_is_paired_with_its_save()
    {
        // A time zone west of the device's clock: the user-session run of the requirement script reads an
        // hour before its save and before the SYSTEM run the agent wrote ahead of it, and no SYSTEM line
        // comes after it. It is still the requirement run, at the save's time.
        var table = ImeLog.Rules(PatternFile());
        var t = Now.AddHours(-1);
        var script = @"C:\Windows\IMECache\DetectionScripts\" + AppA + "_1.ps1";
        var other = @"C:\Windows\IMECache\DetectionScripts\" + AppB + "_1.ps1";
        var user = t.AddHours(-1).AddSeconds(1);
        var records = new[]
        {
            Rec("ExecutorLog AgentExecutor gets invoked", t.AddSeconds(-30), 1),
            Rec(@"cmd line for running powershell is -file """ + other + @"""", t.AddSeconds(-30), 1),
            Rec("Powershell exit code is 0", t.AddSeconds(-30), 1),
            Rec("Agent executor completed.", t.AddSeconds(-30), 1),
            Rec("ExecutorLog AgentExecutor gets invoked", user, 1),
            Rec(@"cmd line for running powershell is -file """ + script + @"""", user, 1),
            Rec("Powershell exit code is 1", user, 1),
            Rec("error from script =File " + script + " cannot be loaded. The file is not digitally signed.", user, 1),
            Rec("Agent executor completed.", user, 1),
        };
        var saves = ImeLog.ScriptSaves(new[] { AppLog("[Win32App] Requirement script file " + script + " is saved.", t) }, table.ScriptKindRules);
        var runs = ImeLog.DetectionRuns(records, table.DetectionRules, new HashSet<string>(new[] { AppA }, StringComparer.Ordinal), saves: saves, nowUtc: t.AddMinutes(1));
        Assert.False(runs.ContainsKey(AppA));
        Assert.Equal(t.AddSeconds(1), runs.Requirement[AppA].Utc);
        Assert.Equal("unsigned", runs.Requirement[AppA].Refusal);
    }

    [Fact]
    public void A_run_in_order_is_never_moved_to_a_save_an_hour_away()
    {
        // The run's own time fits the agent's order, and the only save of its file is a requirement save an
        // hour earlier: no pair. The file has a requirement script, so the unnamed run proves nothing about the app.
        var table = ImeLog.Rules(PatternFile());
        var t = Now.AddHours(-1);
        var script = @"C:\Windows\IMECache\DetectionScripts\" + AppA + "_1.ps1";
        var records = new[]
        {
            Rec("ExecutorLog AgentExecutor gets invoked", t, 1),
            Rec(@"cmd line for running powershell is -file """ + script + @"""", t, 1),
            Rec("Powershell exit code is 1", t, 1),
            Rec("length of out=2", t, 1),
            Rec("Agent executor completed.", t, 1),
        };
        var saves = ImeLog.ScriptSaves(new[] { AppLog("[Win32App] Requirement script file " + script + " is saved.", t.AddHours(-1)) }, table.ScriptKindRules);
        var runs = ImeLog.DetectionRuns(records, table.DetectionRules, new HashSet<string>(new[] { AppA }, StringComparer.Ordinal), saves: saves, nowUtc: t.AddMinutes(1));
        var a = runs[AppA];
        Assert.Equal("", a.Kind);
        Assert.Equal(t, a.Utc);
        Assert.False(a.ClockShifted);
        Assert.True(a.MayBeRequirement);
        Assert.False(a.NotPresent);
        Assert.Empty(runs.Requirement);

        // Without that save nothing says the app has a requirement script: the run says "not there".
        var alone = ImeLog.DetectionRuns(records, table.DetectionRules, new HashSet<string>(new[] { AppA }, StringComparer.Ordinal), nowUtc: t.AddMinutes(1))[AppA];
        Assert.False(alone.MayBeRequirement);
        Assert.True(alone.NotPresent);
    }

    [Fact]
    public void A_completed_line_without_its_thread_still_ends_the_open_run()
    {
        // Two writers at once can cut a record's thread attribute: the record reads as thread 0.
        var table = ImeLog.Rules(PatternFile());
        var t = Now.AddHours(-1);
        var script = @"C:\Windows\IMECache\DetectionScripts\" + AppA + "_1.ps1";
        var records = new[]
        {
            Rec(@"cmd line for running powershell is -file """ + script + @"""", t, 1),
            Rec("Powershell exit code is 0", t.AddSeconds(1), 1),
            Rec("length of out=14", t.AddSeconds(1), 1),
            Rec("Agent executor completed.", t.AddSeconds(1), 0),
            Rec("Powershell exit code is 1", t.AddSeconds(2), 1),
        };
        var a = ImeLog.DetectionRuns(records, table.DetectionRules, new HashSet<string>(new[] { AppA }, StringComparer.Ordinal))[AppA];
        Assert.Equal(0, a.ExitCode);
    }

    [Fact]
    public void A_later_run_after_the_agent_completed_is_a_new_run()
    {
        // Without a new "gets invoked" line, the agent's "completed" line still ends the refused run.
        var table = ImeLog.Rules(PatternFile());
        var t = Now.AddHours(-1);
        var script = @"C:\Windows\IMECache\DetectionScripts\" + AppA + "_1.ps1";
        var records = new[]
        {
            Rec(@"cmd line for running powershell is -file """ + script + @"""", t),
            Rec("Powershell exit code is 1", t.AddSeconds(1)),
            Rec("length of error=667", t.AddSeconds(1)),
            Rec("error from script =File " + script + " cannot be loaded. The file is not digitally signed.", t.AddSeconds(1)),
            Rec("Agent executor completed.", t.AddSeconds(1)),
            Rec(@"cmd line for running powershell is -file """ + script + @"""", t.AddMinutes(5)),
            Rec("Powershell exit code is 0", t.AddMinutes(5)),
            Rec("length of out=14", t.AddMinutes(5)),
        };
        var a = ImeLog.DetectionRuns(records, table.DetectionRules, new HashSet<string>(new[] { AppA }, StringComparer.Ordinal))[AppA];
        Assert.Equal(t.AddMinutes(5), a.Utc);
        Assert.Equal(0, a.ExitCode);
        Assert.False(a.Refused);
    }

    [Theory]
    [InlineData("File x.ps1 cannot be loaded because running scripts is disabled on this system.", "disabled")]
    [InlineData("Cannot invoke method. Method invocation is supported only on core types in this language mode.", "language")]
    [InlineData("+ FullyQualifiedErrorId : UnauthorizedAccess", "policy")]
    [InlineData("The term 'Get-Contoso' is not recognized as the name of a cmdlet.", "")]
    public void The_refusal_reason_comes_from_the_error_text(string error, string reason)
    {
        var table = ImeLog.Rules(PatternFile());
        var t = Now.AddHours(-1);
        var records = new[]
        {
            Rec("ExecutorLog AgentExecutor gets invoked", t),
            Rec(@"cmd line for running powershell is -file ""C:\Windows\IMECache\DetectionScripts\" + AppA + @"_2.ps1""", t.AddSeconds(1)),
            Rec("Powershell exit code is 1", t.AddSeconds(2)),
            Rec("length of out=2", t.AddSeconds(2)),
            Rec("length of error=90", t.AddSeconds(2)),
            Rec("error from script =" + error, t.AddSeconds(2)),
        };
        var a = ImeLog.DetectionRuns(records, table.DetectionRules, new HashSet<string>(new[] { AppA }, StringComparer.Ordinal))[AppA];
        Assert.Equal(reason, a.Refusal);
        Assert.True(a.Error);
        Assert.Equal(reason.Length == 0, a.NotPresent);
    }

    [Fact]
    public void A_refused_script_of_the_app_is_the_cause_on_the_card_and_for_IT()
    {
        var app = Evidence("PACKAGING", code: "0x87D1041C");
        app.DetectRevision = 3;
        app.DetectText = "2026-11-12T11:00:00Z";
        app.DetectExit = "1";
        app.DetectOutput = "no";
        app.DetectRefused = "unsigned";
        var f = AppDecisions.Decide(app, new[] { app }, Now, Amsterdam);
        Assert.Equal(AppCase.InstalledNotDetected, f.Case);
        Assert.Equal(AppNextStep.CopyForIt, f.Next);
        Assert.EndsWith("a script of this app was blocked", f.Title);
        Assert.Contains("refused to run a script of this app (its detection script or its requirement script): the script is not signed", f.Text);
        Assert.Contains("not digitally signed", f.Support);
        Assert.Contains("refused by Windows PowerShell (script not signed; detection or requirement script)", f.Evidence);
        Assert.Equal("", f.Caveat);
        // A refusal of an older or an unknown revision is no cause for this one.
        app.DetectRevision = 2;
        Assert.DoesNotContain("blocked", AppDecisions.Decide(app, new[] { app }, Now, Amsterdam).Title);
        app.DetectRevision = null;
        Assert.DoesNotContain("blocked", AppDecisions.Decide(app, new[] { app }, Now, Amsterdam).Title);
    }

    [Fact]
    public void A_refused_run_the_app_log_names_as_the_detection_script_says_so()
    {
        var app = Evidence("PACKAGING", code: "0x87D1041C");
        app.DetectRevision = 3;
        app.DetectText = "2026-11-12T11:00:00Z";
        app.DetectExit = "1";
        app.DetectRefused = "unsigned";
        app.DetectKind = "detection";
        var f = AppDecisions.Decide(app, new[] { app }, Now, Amsterdam);
        Assert.EndsWith("the detection script was blocked", f.Title);
        Assert.StartsWith("Windows PowerShell refused to run the app's detection script: the script is not signed", f.Text);
        Assert.Contains("So Intune cannot see whether the app is installed", f.Text);
        Assert.StartsWith("PowerShell's error says the app's detection script is not digitally signed", f.Support);
        Assert.Contains("Last detection run: ", f.Evidence);
        Assert.Contains("refused by Windows PowerShell (script not signed)", f.Evidence);
    }

    [Fact]
    public void A_requirement_script_refused_in_the_users_session_names_the_session_and_both_ways_out()
    {
        var app = Evidence("NOT-APPLICABLE");
        app.State = "not applicable: ScriptRequirementRuleNotMet";
        app.ReqRefused = "unsigned";
        app.ReqText = "2026-11-12T11:00:00Z";
        app.ReqSession = "user";
        var f = AppDecisions.Decide(app, new[] { app }, Now, Amsterdam);
        Assert.EndsWith("the requirement script was blocked", f.Title);
        Assert.Equal(AppObservation.Failed, f.Observation);
        Assert.EndsWith(AppDecisions.UserSessionText, f.Text);
        Assert.Contains("Run this script using the logged on credentials", f.Support);
        Assert.Contains("Sign the script, or run it as the system", f.Support);
        Assert.Contains("only if the script needs nothing of the user", f.Support);
    }

    [Theory]
    [InlineData("NO-ACTION", "not applicable: ScriptRequirementRuleNotMet")]
    [InlineData("NOT-APPLICABLE", "not applicable: ScriptRequirementRuleNotMet")]
    public void A_refused_requirement_script_is_no_app_that_is_not_meant_for_the_device(string verdict, string state)
    {
        // PowerShell refused the requirement script and Intune counts that as a requirement not met: the
        // card names the refusal instead of "not meant for this device", and IT gets what to change.
        var app = Evidence(verdict);
        app.State = state;
        app.ReqRefused = "unsigned";
        app.ReqText = "2026-11-12T11:00:00Z";
        var f = AppDecisions.Decide(app, new[] { app }, Now, Amsterdam);
        Assert.EndsWith("the requirement script was blocked", f.Title);
        Assert.Equal(FindingSeverity.Warning, f.Severity);
        Assert.Equal(AppNextStep.CopyForIt, f.Next);
        Assert.StartsWith("Windows PowerShell refused to run the app's requirement script: the script is not signed", f.Text);
        Assert.Contains("treats the app as not meant for this device", f.Text);
        Assert.StartsWith("PowerShell's error says the app's requirement script is not digitally signed", f.Support);
        Assert.Contains("Last requirement script run: ", f.Record);
        // A blocked script is a failure: the pill never says "Not applicable".
        Assert.Equal(AppObservation.Failed, f.Observation);
        Assert.DoesNotContain("user's session", f.Text);
        // It needs attention: the app is listed with the problems, not with the apps that are fine.
        Assert.True(f.NeedsAttention);
        // Without the refusal the card stays as it was.
        app.ReqRefused = "";
        Assert.DoesNotContain("blocked", AppDecisions.Decide(app, new[] { app }, Now, Amsterdam).Title);
    }

    [Theory]
    [InlineData("NO-ACTION")]
    [InlineData("NOT-APPLICABLE")]
    public void A_refused_script_the_logs_no_longer_name_on_an_app_whose_requirement_script_decided_needs_attention(string verdict)
    {
        // The IME says the requirement script decided, and PowerShell refused a run of this revision from the
        // app's script file that the logs no longer name: a refused script always needs attention.
        var app = Evidence(verdict);
        app.State = "not applicable: ScriptRequirementRuleNotMet";
        app.DetectRevision = 3;
        app.DetectText = "2026-11-12T11:00:00Z";
        app.DetectExit = "1";
        app.DetectRefused = "unsigned";
        var f = AppDecisions.Decide(app, new[] { app }, Now, Amsterdam);
        Assert.EndsWith("a script of this app was blocked", f.Title);
        Assert.Equal(FindingSeverity.Warning, f.Severity);
        Assert.Equal(AppNextStep.CopyForIt, f.Next);
        Assert.StartsWith("Windows PowerShell refused to run a script of this app (its detection script or its requirement script)", f.Text);
        Assert.Contains("Last script run (detection or requirement): ", f.Record);
        Assert.True(f.NeedsAttention);
    }

    [Fact]
    public void The_diagnosis_record_carries_the_detection_facts_only()
    {
        var h = new EngineHarness();
        var user = EngineAppDiagnosisTests.UserOne;
        EngineAppDiagnosisTests.AddApp(h.Registry, user, AppA, 2, intent: 1, state: null, compliance: 2);
        var run = h.NewRun("diag0058", "DiagnoseApps");
        run.CallerSid = EngineAppDiagnosisTests.EntraSid(user);
        var handler = new DiagnoseAppsHandler();
        handler.Parts.Detections = (_, ids) => ids.ToDictionary(i => i, i => new ImeDetectionRun { AppId = i, Revision = 2, Utc = Now.AddHours(-1), Ran32Bit = false, ExitCode = 1, OutputLength = 2 });
        Assert.Equal(EngineExitCode.Success, handler.Run(run));
        var a = h.Records("app-diagnosis").Single();
        Assert.Equal("2", a.Str("detectrev"));
        Assert.Equal("64", a.Str("detectbits"));
        Assert.Equal("1", a.Str("detectexit"));
        Assert.Equal("no", a.Str("detectoutput"));
        Assert.Equal("", a.Str("detectrefused"));
        Assert.Equal("", a.Str("detectkind"));
        Assert.Equal("", a.Str("detectmayreq"));
        Assert.Equal("", a.Str("reqrefused"));
        Assert.Equal("", a.Str("requtc"));
        Assert.Equal("2026-11-12T13:00:00Z", a.Str("detectutc"));
    }

    [Fact]
    public void An_unnamed_run_of_an_app_whose_requirement_script_decided_proves_nothing()
    {
        // The IME says the app's requirement script decided, and the logs do not say which script the newest run was.
        var h = new EngineHarness();
        var user = EngineAppDiagnosisTests.UserOne;
        EngineAppDiagnosisTests.AddApp(h.Registry, user, AppA, 2, intent: 1, state: null);
        var report = @"TEST\SideCarPolicies\StatusServiceReports\" + user + "\\" + AppA;
        h.Registry.Put(report, "Status", "NotApplicable");
        h.Registry.Put(report, "ApplicabilityCode", "ScriptRequirementRuleNotMet");
        var run = h.NewRun("diag0059", "DiagnoseApps");
        run.CallerSid = EngineAppDiagnosisTests.EntraSid(user);
        var handler = new DiagnoseAppsHandler();
        handler.Parts.Detections = (_, ids) => ids.ToDictionary(i => i, i => new ImeDetectionRun { AppId = i, Revision = 2, Utc = Now.AddHours(-1), ExitCode = 1, OutputLength = 2 });
        Assert.Equal(EngineExitCode.Success, handler.Run(run));
        var a = h.Records("app-diagnosis").Single();
        Assert.Equal("", a.Str("detectkind"));
        Assert.Equal("yes", a.Str("detectmayreq"));
    }

    [Fact]
    public void A_refused_requirement_run_is_named_only_while_the_requirement_script_decided()
    {
        // App A does not apply because of its requirement script; app B is held back by a dependency. Both
        // have a refused requirement run of their revision: only A's is the cause.
        var h = new EngineHarness();
        var user = EngineAppDiagnosisTests.UserOne;
        EngineAppDiagnosisTests.AddApp(h.Registry, user, AppA, 2, intent: 1, state: null);
        var report = @"TEST\SideCarPolicies\StatusServiceReports\" + user + "\\" + AppA;
        h.Registry.Put(report, "Status", "NotApplicable");
        h.Registry.Put(report, "ApplicabilityCode", "ScriptRequirementRuleNotMet");
        EngineAppDiagnosisTests.AddApp(h.Registry, user, AppB, 2, intent: 3, state: 6003);
        var run = h.NewRun("diag0060", "DiagnoseApps");
        run.CallerSid = EngineAppDiagnosisTests.EntraSid(user);
        var handler = new DiagnoseAppsHandler();
        handler.Parts.Detections = (_, ids) =>
        {
            var runs = new ImeScriptRuns();
            foreach (var i in ids) { runs.Requirement[i] = new ImeDetectionRun { AppId = i, Revision = 2, Utc = Now.AddHours(-1), ExitCode = 1, Refusal = "unsigned", Kind = ImeDetectionRun.RequirementKind }; }
            return runs;
        };
        Assert.Equal(EngineExitCode.Success, handler.Run(run));
        var records = h.Records("app-diagnosis").ToList();
        Assert.Equal("unsigned", records.Single(r => r.Str("app") == AppA).Str("reqrefused"));
        Assert.Equal("", records.Single(r => r.Str("app") == AppB).Str("reqrefused"));
    }

    [Fact]
    public void Intune_does_not_detect_this_app_only_on_proof()
    {
        // The facts on the card and in Copy details for IT, without a verdict of their own.
        var noInstall = Evidence(verdict: "AVAILABLE", intent: "available");
        Detected(noInstall, exit: "1", output: "no", revision: 3);
        var awaiting = AppDecisions.Decide(noInstall, new[] { noInstall }, Now, Amsterdam);
        Assert.Equal(AppCase.Offered, awaiting.Case);
        Assert.Contains("Last script run (detection or requirement): 2026-11-12 14:00 (UTC+01:00), 64-bit, exit code 1, no output.", awaiting.Evidence);
        Assert.Contains("exit code 1, no output", awaiting.Card().Detail);

        // An install of this revision finished with success, and a detection after it says "not there".
        var proven = Evidence(verdict: "IN-PROGRESS");
        proven.InstallOkText = "2026-11-12T12:50:00Z";
        Detected(proven, exit: "1", output: "no", revision: 3);
        var f = AppDecisions.Decide(proven, new[] { proven }, Now, Amsterdam);
        Assert.Equal(AppCase.NotDetectedByIntune, f.Case);
        Assert.Equal("Contoso Agent: Intune does not detect this app", f.Title);
        Assert.Equal("If the app is installed and works, there is nothing to do for you; tell your IT support.", f.NextText);
        Assert.Contains("WOW6432Node", f.Support);
        Assert.True(f.NeedsAttention);
        Assert.Contains("App ID " + AppA, f.Card().Support);

        // A detection of another revision, or before the install: no proof.
        var otherRevision = Evidence(verdict: "IN-PROGRESS");
        otherRevision.InstallOkText = "2026-11-12T12:50:00Z";
        Detected(otherRevision, exit: "1", output: "no", revision: 2);
        Assert.NotEqual(AppCase.NotDetectedByIntune, AppDecisions.Decide(otherRevision, new[] { otherRevision }, Now, Amsterdam).Case);
        var before = Evidence(verdict: "IN-PROGRESS");
        before.InstallOkText = "2026-11-12T13:10:00Z";
        Detected(before, exit: "1", output: "no", revision: 3);
        Assert.False(AppDecisions.ProvenNotDetected(before));
        // A detection that found it: no proof either.
        var found = Evidence(verdict: "IN-PROGRESS");
        found.InstallOkText = "2026-11-12T12:50:00Z";
        Detected(found, exit: "0", output: "yes", revision: 3);
        Assert.False(AppDecisions.ProvenNotDetected(found));
        // A run that may have been the app's requirement script's: no proof.
        var mayBeRequirement = Evidence(verdict: "IN-PROGRESS");
        mayBeRequirement.InstallOkText = "2026-11-12T12:50:00Z";
        Detected(mayBeRequirement, exit: "1", output: "no", revision: 3);
        mayBeRequirement.DetectMayReq = "yes";
        Assert.False(AppDecisions.ProvenNotDetected(mayBeRequirement));
    }

    private static void Detected(AppEvidence app, string exit, string output, int revision)
    {
        app.DetectText = "2026-11-12T13:00:00Z";
        app.DetectRevision = revision;
        app.DetectBits = "64";
        app.DetectExit = exit;
        app.DetectOutput = output;
    }

    // ---- 8. Revisions of an available app ----------------------------------------------------

    [Fact]
    public void A_new_revision_is_read_as_soon_as_the_IME_writes_it()
    {
        var h = new EngineHarness();
        var user = EngineAppDiagnosisTests.UserOne;
        EngineAppDiagnosisTests.AddApp(h.Registry, user, AppA, 1, intent: 1, state: null, compliance: 2);
        EngineAppDiagnosisTests.AddApp(h.Registry, user, AppA, 2, intent: 1, state: null, compliance: 2);
        var first = h.NewRun("diag0059", "DiagnoseApps");
        first.CallerSid = EngineAppDiagnosisTests.EntraSid(user);
        Assert.Equal(2, AppState.Read(first).Rows.Single().Revision);

        // The IME writes revision 3 between two reads (Check again, Reload the app list).
        EngineAppDiagnosisTests.AddApp(h.Registry, user, AppA, 3, intent: 1, state: null, compliance: 2);
        var second = h.NewRun("diag0060", "DiagnoseApps");
        second.CallerSid = EngineAppDiagnosisTests.EntraSid(user);
        Assert.Equal(3, AppState.Read(second).Rows.Single().Revision);
    }

    [Fact]
    public void The_revision_shows_its_day_and_an_available_app_may_have_a_newer_version()
    {
        var app = Evidence(verdict: "AVAILABLE", intent: "available", observed: "2026-11-11T09:35:00Z", revision: 2);
        var f = AppDecisions.Decide(app, new[] { app }, Now, Amsterdam, lastImeCheckInUtc: Now.AddMinutes(-20));
        Assert.Contains(AppDecisions.NewerVersionLine, f.Evidence);
        Assert.Contains("Revision: 2, last checked by the device on 11 Nov", AppDecisions.DetailState(f, Amsterdam));
        // Checked after the last check-in: no such line.
        var fresh = AppDecisions.Decide(app, new[] { app }, Now, Amsterdam, lastImeCheckInUtc: new DateTime(2026, 11, 11, 9, 0, 0, DateTimeKind.Utc));
        Assert.DoesNotContain(AppDecisions.NewerVersionLine, fresh.Evidence);
        // A required app: never.
        var required = Evidence(verdict: "IN-PROGRESS", observed: "2026-11-11T09:35:00Z");
        Assert.DoesNotContain(AppDecisions.NewerVersionLine, AppDecisions.Decide(required, new[] { required }, Now, Amsterdam, Now).Evidence);
    }

    // ---- 9. Not applicable instead of Unknown --------------------------------------------------

    [Theory]
    [InlineData("not applicable: ScriptRequirementRuleNotMet", "Not meant for this device: the app's requirement script said it does not apply here. Nothing to do.")]
    [InlineData("not applicable: MinimumOSVersionNotMet", "Not meant for this device: the app needs another Windows version. Nothing to do.")]
    [InlineData("not applicable: ProcessorArchitectureNotApplicable", "Not meant for this device: the app is for another processor architecture. Nothing to do.")]
    [InlineData("not applicable: MinimumDiskSpaceNotMet", "Not meant for this device: the app needs more free disk space than its requirement allows here. Nothing to do.")]
    [InlineData("not applicable: MinimumMemoryNotMet", "Not meant for this device: the app needs more memory than this device has. Nothing to do.")]
    [InlineData("not applicable: FileSystemRequirementRuleNotMet", "Not meant for this device: the app's file requirement is not met here. Nothing to do.")]
    [InlineData("not applicable: RegistryRequirementRuleNotMet", "Not meant for this device: the app's registry requirement is not met here. Nothing to do.")]
    [InlineData("not applicable: ContosoRuleNotMet", "Not meant for this device: one of the app's requirements is not met. Nothing to do.")]
    [InlineData("not applicable (IME status)", "Not meant for this device: one of the app's requirements is not met. Nothing to do.")]
    public void Not_applicable_says_plainly_that_the_app_is_not_meant_for_this_device(string state, string text)
    {
        var app = Evidence(verdict: "NO-ACTION");
        app.State = state;
        var f = AppDecisions.Decide(app, new[] { app }, Now, Amsterdam);
        Assert.Equal(AppCase.NotApplicable, f.Case);
        Assert.Equal(AppObservation.NotApplicable, f.Observation);
        Assert.Equal("Not applicable", AppDecisions.Word(f.Observation));
        Assert.Equal(text, f.Text);
        Assert.Equal(AppNextStep.None, f.Next);
        Assert.False(f.NeedsAttention);
        // The raw code only in View details and Copy details for IT.
        Assert.DoesNotContain("RuleNotMet", f.Text);
        Assert.Contains(state, f.Card().Support);
    }

    [Fact]
    public void A_genuinely_unknown_state_stays_Unknown()
    {
        var app = Evidence(verdict: "NO-ACTION");
        app.State = "no state recorded";
        var f = AppDecisions.Decide(app, new[] { app }, Now, Amsterdam);
        Assert.Equal(AppCase.NothingToDo, f.Case);
        Assert.Equal("Unknown", AppDecisions.Word(f.Observation));
    }

    // ---- 10. Plain post-check text ------------------------------------------------------------

    [Fact]
    public void After_opening_Company_Portal_nothing_new_is_said_plainly()
    {
        var t0 = new DateTime(2026, 11, 12, 13, 0, 0, DateTimeKind.Utc);
        var before = Diagnosis("diag0100", Evidence(verdict: "AVAILABLE", intent: "available", observed: "2026-11-12T12:00:00Z", scope: "user"));
        var finding = before.Apps.Single();
        var remedy = PostCheck.Remedy(finding, RemedyKind.CompanyPortal, t0, "S-1-12-1-1-2-3-4");
        var after = Diagnosis("diag0101", Evidence(verdict: "AVAILABLE", intent: "available", observed: "2026-11-12T12:00:00Z", scope: "user", diagnosis: "diag0101"));
        var view = PostCheck.Overlay(after, new[] { remedy }, t0.AddMinutes(5), Amsterdam);
        var shown = view.Apps.Single();
        Assert.Equal("Nothing new from this app since you opened Company Portal (2026-11-12 14:00 (UTC+01:00)).", shown.Text);
        Assert.Equal("Choose Install there, then Check this app again.", shown.NextText);
        // The precise times stay in View details and Copy details for IT.
        Assert.Contains("recorded 2026-11-12 13:00", PostCheck.Line(shown, Amsterdam));
        Assert.Contains("recorded 2026-11-12 13:00", PostCheck.TicketLine(shown, Amsterdam));
    }

    private static AppDiagnosis Diagnosis(string id, params AppEvidence[] apps)
    {
        var d = new AppDiagnosis { DiagnosisId = id, Run = DiagnosisRunState.Finished, CapturedUtc = Now, Present = true };
        foreach (var a in apps) { a.DiagnosisId = id; d.Apps.Add(AppDecisions.Decide(a, apps, Now, Amsterdam)); }
        return d;
    }

    // ---- 4 and 5. The Company Portal link and the full app ID -------------------------------------

    [Fact]
    public void The_Company_Portal_link_is_for_apps_assigned_to_the_user_in_every_state()
    {
        foreach (var verdict in new[] { "OK", "RETRY-HELPS", "AVAILABLE", "NO-ACTION" })
        {
            var user = AppDecisions.Decide(Evidence(verdict: verdict, scope: "user"), Array.Empty<AppEvidence>(), Now, Amsterdam);
            Assert.True(AppDecisions.HasPortalPage(user), verdict);
            Assert.True(AppDecisions.ShowPortalLink(user, AppNextStep.CheckAgain), verdict);
            Assert.True(AppDecisions.ShowPortalLink(user, AppNextStep.None), verdict);
            var device = AppDecisions.Decide(Evidence(verdict: verdict, scope: "device"), Array.Empty<AppEvidence>(), Now, Amsterdam);
            Assert.False(AppDecisions.HasPortalPage(device), verdict);
        }
        // Left out only while the step button is the same action.
        var offered = AppDecisions.Decide(Evidence(verdict: "AVAILABLE", intent: "available", scope: "user"), Array.Empty<AppEvidence>(), Now, Amsterdam);
        Assert.False(AppDecisions.ShowPortalLink(offered, AppNextStep.OpenCompanyPortal));
        // Not without a GUID app ID.
        var odd = AppDecisions.Decide(Evidence(verdict: "AVAILABLE", scope: "user", id: "not-a-guid"), Array.Empty<AppEvidence>(), Now, Amsterdam);
        Assert.False(AppDecisions.HasPortalPage(odd));
    }

    [Fact]
    public void An_app_without_a_name_keeps_its_short_label_and_the_card_carries_the_full_ID()
    {
        var app = Evidence(verdict: "AVAILABLE", intent: "available", name: "", scope: "user");
        var f = AppDecisions.Decide(app, new[] { app }, Now, Amsterdam);
        Assert.Equal("App 99999999", app.Label);
        var state = AppDecisions.DetailState(f, Amsterdam);
        Assert.Contains("App ID: " + AppA, state);
        Assert.Contains("Name: not known on this device", state);
        // The link's own label, never inside the facts.
        Assert.DoesNotContain("Company Portal", state);
        Assert.Equal("Open in Company Portal to see it", AppDecisions.PortalLinkText(f));
        Assert.Contains("App ID " + AppA, f.Card().Support);
        var device = Evidence(verdict: "AVAILABLE", name: "", scope: "device");
        var onDevice = AppDecisions.Decide(device, new[] { device }, Now, Amsterdam);
        Assert.Contains("Name: not known on this device", AppDecisions.DetailState(onDevice, Amsterdam));
        Assert.False(AppDecisions.HasPortalPage(onDevice));
    }

    private static AppEvidence Evidence(string verdict, string intent = "required", string code = "", string id = AppA, string name = "Contoso Agent",
        string observed = "2026-11-12T12:00:00Z", string scope = "device", int revision = 3, string diagnosis = "diag0001") => new()
    {
        DiagnosisId = diagnosis,
        AppId = id,
        Name = name,
        Scope = scope,
        Intent = intent,
        Revision = revision,
        Verdict = verdict,
        State = "a state",
        Code = code,
        ObservedText = observed,
    };
}

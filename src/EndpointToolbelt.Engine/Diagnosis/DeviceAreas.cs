using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using EndpointToolbelt.Protocol;

namespace EndpointToolbelt.Engine.Diagnosis;

/// <summary>
/// What the support package read as SYSTEM for the areas of its analysis. Each part says whether
/// it was read; a part that was not read becomes an area with the verdict "notCollected".
/// </summary>
internal sealed class DeviceAreaFacts
{
    public DateTime NowUtc { get; set; }

    /// <summary>The device sections of dsregcmd /status; null when dsregcmd could not be read.</summary>
    public IReadOnlyList<string> DsregLines { get; set; }

    /// <summary>The IME service could be asked for its state.</summary>
    public bool ImeRead { get; set; }

    /// <summary>The IME service's state ("Running", "Stopped", ...); null when it is not installed.</summary>
    public string ImeStatus { get; set; }

    /// <summary>The certificate store could be read.</summary>
    public bool CertificateRead { get; set; }

    public DateTime? CertificateExpiryUtc { get; set; }

    /// <summary>What the analysis read saw of the sync sessions; null when the analysis did not run.</summary>
    public DiagnosisReadNotes Sync { get; set; }

    /// <summary>The device readouts the service cached; null when the service gave none.</summary>
    public DeviceReadouts Readouts { get; set; }

    public DateTime? ReadoutsUtc { get; set; }

    /// <summary>The system drive as "C:", and its free bytes (null when unknown).</summary>
    public string SystemDrive { get; set; } = "C:";

    public long? FreeBytes { get; set; }

    /// <summary>Windows servicing waits for a restart; null when that could not be read.</summary>
    public bool? ServicingRestart { get; set; }

    /// <summary>This product's own restart marker, and what set it.</summary>
    public DateTime? MarkerUtc { get; set; }

    public string MarkerBy { get; set; }

    public DateTime? BootUtc { get; set; }
}

/// <summary>
/// The areas of the support package's analysis: one verdict per area of the device, with a sentence
/// for a technician, the evidence behind it and the next step. Pure: the facts are read elsewhere.
/// The thresholds are the shared rules the app's health view uses (<see cref="DiagnosisRules"/>).
/// </summary>
internal static class DeviceAreas
{
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
    private static readonly Regex Token = new(@"\A[A-Za-z0-9._-]{1,40}\z", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    /// <summary>The summary of a user area in the device's analysis: the app adds it.</summary>
    internal const string UserAreaSummary = "Read in the signed-in user's context: the app adds this area in diagnosis/user.json of the same package.";

    /// <summary>The summary of a device area whose builder failed.</summary>
    internal const string UnreadableSummary = "This area could not be read.";

    /// <summary>The device areas in their order, each with its builder.</summary>
    internal static readonly IReadOnlyList<(string Id, Func<DeviceAreaFacts, DiagnosisArea> Build)> DeviceBuilders = new (string, Func<DeviceAreaFacts, DiagnosisArea>)[]
    {
        (DiagnosisAreaIds.Join, Join), (DiagnosisAreaIds.ImeService, ImeService), (DiagnosisAreaIds.MdmCertificate, Certificate),
        (DiagnosisAreaIds.LastSync, LastSync), (DiagnosisAreaIds.BitLocker, BitLocker), (DiagnosisAreaIds.Tpm, Tpm),
        (DiagnosisAreaIds.SecureBoot, SecureBoot), (DiagnosisAreaIds.Firewall, Firewall), (DiagnosisAreaIds.Clock, Clock),
        (DiagnosisAreaIds.FreeSpace, FreeSpace), (DiagnosisAreaIds.RestartPending, Restart),
    };

    /// <summary>
    /// Every device area, then the user areas as not collected (the app adds them in its own entry).
    /// Each area is built on its own: one whose builder fails is "unknown" and the others stay.
    /// </summary>
    internal static List<DiagnosisArea> Build(DeviceAreaFacts facts, IReadOnlyList<(string Id, Func<DeviceAreaFacts, DiagnosisArea> Build)> builders = null)
    {
        var areas = new List<DiagnosisArea>();
        foreach (var (id, build) in builders ?? DeviceBuilders)
        {
            DiagnosisArea area;
            try { area = build(facts) ?? Area(id, DiagnosisVerdicts.Unknown, UnreadableSummary); }
            catch (Exception) { area = Area(id, DiagnosisVerdicts.Unknown, UnreadableSummary); }
            areas.Add(area);
        }
        areas.Add(new() { Area = DiagnosisAreaIds.SignInToken, Verdict = DiagnosisVerdicts.NotCollected, Summary = UserAreaSummary });
        areas.Add(new() { Area = DiagnosisAreaIds.WindowsHello, Verdict = DiagnosisVerdicts.NotCollected, Summary = UserAreaSummary });
        foreach (var area in areas) DiagnosisAreaBounds.Bound(area);
        return areas;
    }

    /// <summary>The device facts of the header from the same reads. Only values that look as they should; others are left out.</summary>
    internal static DiagnosisDevice Device(IReadOnlyList<string> dsregLines, string osBuild, string enrollmentId, string timeZone)
    {
        var dsreg = Dsreg(dsregLines);
        var device = new DiagnosisDevice
        {
            DeviceId = GuidOrNull(Value(dsreg, "DeviceId")),
            TenantId = GuidOrNull(Value(dsreg, "TenantId")),
            OsBuild = osBuild != null && Regex.IsMatch(osBuild, @"\A[0-9]{1,3}\.[0-9]{1,3}\.[0-9]{1,6}\.[0-9]{1,6}\z", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)) ? osBuild : null,
            EnrollmentId = GuidOrNull(enrollmentId),
            TimeZone = string.IsNullOrWhiteSpace(timeZone) ? null : DiagnosisAreaBounds.Clean(timeZone),
        };
        return device.DeviceId == null && device.TenantId == null && device.OsBuild == null && device.EnrollmentId == null && device.TimeZone == null ? null : device;
    }

    private static string GuidOrNull(string value) => Guid.TryParse((value ?? "").Trim('{', '}', ' '), out var id) ? id.ToString("D") : null;

    /// <summary>The key-value lines of dsregcmd's device sections ("AzureAdJoined : YES"); the first value of a key counts.</summary>
    internal static Dictionary<string, string> Dsreg(IReadOnlyList<string> lines)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var line in lines ?? Array.Empty<string>())
        {
            var at = (line ?? "").IndexOf(':');
            if (at <= 0) continue;
            var key = line.Substring(0, at).Trim();
            if (!values.ContainsKey(key)) values[key] = line.Substring(at + 1).Trim();
        }
        return values;
    }

    private static string Value(Dictionary<string, string> values, string key) => values.TryGetValue(key, out var value) ? value : "";

    private static DiagnosisArea Area(string id, string verdict, string summary, DateTime? measured = null) => new()
    {
        Area = id, Verdict = verdict, Summary = summary,
        MeasuredUtc = measured.HasValue ? DiagnosisRules.Utc(measured.Value) : null,
    };

    private static DiagnosisNext Action(ToolbeltAction action) => new() { Kind = DiagnosisNextKinds.Action, Action = action.ToString() };

    private static DiagnosisNext Support(string text) => new() { Kind = DiagnosisNextKinds.Support, Text = text };

    private static string Day(DateTime utc) => utc.ToString("yyyy-MM-dd", Invariant);

    private static string Age(TimeSpan age) => age.TotalHours < 48
        ? Count(Math.Max(0, (int)Math.Floor(age.TotalHours)), "hour")
        : Count((int)Math.Floor(age.TotalDays), "day");

    private static string Count(int count, string word) => count.ToString(Invariant) + " " + word + (count == 1 ? "" : "s");

    internal static DiagnosisArea Join(DeviceAreaFacts f)
    {
        if (f.DsregLines == null)
            return Area(DiagnosisAreaIds.Join, DiagnosisVerdicts.NotCollected, "dsregcmd could not be read as SYSTEM, so the join type is not known.");
        var dsreg = Dsreg(f.DsregLines);
        // As SYSTEM dsregcmd shows the device's join flags only; a work account registration is per user.
        var join = DiagnosisRules.Join(Value(dsreg, "AzureAdJoined"), Value(dsreg, "DomainJoined"), "");
        var phase = Value(dsreg, "Error Phase");
        var code = Value(dsreg, "Client ErrorCode");
        DiagnosisArea area;
        switch (join)
        {
            case "entra":
                area = Area(DiagnosisAreaIds.Join, DiagnosisVerdicts.Ok, "The device is Microsoft Entra joined.", f.NowUtc);
                break;
            case "hybrid":
                area = Area(DiagnosisAreaIds.Join, DiagnosisVerdicts.Ok, "The device is Microsoft Entra hybrid joined (joined to the domain and to Microsoft Entra ID).", f.NowUtc);
                break;
            case "domainOnly":
                area = Area(DiagnosisAreaIds.Join, DiagnosisVerdicts.Warning, phase.Length > 0 || code.Length > 0
                    ? "The device is domain joined, and its Microsoft Entra hybrid join did not complete (dsregcmd shows an error phase or client error code)."
                    : "The device is domain joined but not in Microsoft Entra ID, so single sign-on and Intune cannot use it yet.", f.NowUtc);
                area.Next = Support("Check that the computer object syncs to Microsoft Entra ID and the device registration, then sign out and in on the device.");
                break;
            case "none":
                area = Area(DiagnosisAreaIds.Join, DiagnosisVerdicts.Warning, "The device is not joined to Microsoft Entra ID or to a domain; a work account registration is per user and not read here.", f.NowUtc);
                area.Next = Support("Join the device to Microsoft Entra ID, or register the work account, as the organization does.");
                break;
            default:
                area = Area(DiagnosisAreaIds.Join, DiagnosisVerdicts.Unknown, "dsregcmd ran, but its device section did not show the join flags.", f.NowUtc);
                break;
        }
        area.With("joinType", join);
        foreach (var key in new[] { "AzureAdJoined", "DomainJoined", "EnterpriseJoined", "DeviceAuthStatus" })
        {
            var value = Value(dsreg, key);
            if (value.Length > 0) area.With(char.ToLowerInvariant(key[0]) + key.Substring(1), value);
        }
        if (join == "domainOnly")
        {
            if (phase.Length > 0) area.With("errorPhase", phase);
            if (code.Length > 0) area.With("clientErrorCode", code);
        }
        return area;
    }

    internal static DiagnosisArea ImeService(DeviceAreaFacts f)
    {
        if (!f.ImeRead)
            return Area(DiagnosisAreaIds.ImeService, DiagnosisVerdicts.NotCollected, "The state of the Intune Management Extension service could not be read.");
        DiagnosisArea area;
        if (f.ImeStatus == null)
        {
            area = Area(DiagnosisAreaIds.ImeService, DiagnosisVerdicts.Problem,
                "The Intune Management Extension is not installed; Intune installs it with the first Win32 app, script or remediation it assigns.", f.NowUtc);
            area.With("state", "missing");
            return area;
        }
        if (f.ImeStatus == "Running")
            return Area(DiagnosisAreaIds.ImeService, DiagnosisVerdicts.Ok, "The Intune Management Extension service is running.", f.NowUtc).With("state", "running");
        area = Area(DiagnosisAreaIds.ImeService, DiagnosisVerdicts.Problem, "The Intune Management Extension service is installed but not running.", f.NowUtc);
        area.With("state", f.ImeStatus == "Stopped" ? "stopped" : f.ImeStatus);
        area.Next = Action(ToolbeltAction.RetryAppsAndPolicies);
        return area;
    }

    internal static DiagnosisArea Certificate(DeviceAreaFacts f)
    {
        if (!f.CertificateRead)
            return Area(DiagnosisAreaIds.MdmCertificate, DiagnosisVerdicts.NotCollected, "The computer's certificate store could not be read.");
        if (f.CertificateExpiryUtc is not DateTime expiry)
        {
            var missing = Area(DiagnosisAreaIds.MdmCertificate, DiagnosisVerdicts.Problem, "No Intune MDM device certificate is in the computer's certificate store.", f.NowUtc);
            missing.Next = Action(ToolbeltAction.RetryAppsAndPolicies);
            return missing;
        }
        var days = DiagnosisRules.DaysLeft(expiry, f.NowUtc);
        var verdict = DiagnosisRules.Certificate(expiry, f.NowUtc);
        var area = Area(DiagnosisAreaIds.MdmCertificate, verdict, expiry <= f.NowUtc
            ? "The Intune MDM device certificate expired on " + Day(expiry) + "; it normally renews itself during syncs, so its renewal is failing."
            : "The Intune MDM device certificate expires on " + Day(expiry) + " (" + Count(days, "day") + " left)" +
              (verdict == DiagnosisVerdicts.Ok ? "." : "; it normally renews itself well before that, so its renewal is failing."), f.NowUtc);
        area.With("notAfterUtc", DiagnosisRules.Utc(expiry)).With("daysLeft", days.ToString(Invariant));
        if (verdict != DiagnosisVerdicts.Ok) area.Next = Action(ToolbeltAction.RetryAppsAndPolicies);
        return area;
    }

    internal static DiagnosisArea LastSync(DeviceAreaFacts f)
    {
        var sync = f.Sync;
        if (sync == null || !sync.SyncLogRead && sync.EnrollmentId != null)
            return Area(DiagnosisAreaIds.LastSync, DiagnosisVerdicts.NotCollected, "The MDM sync log could not be read.");
        if (sync.EnrollmentId == null)
            return Area(DiagnosisAreaIds.LastSync, DiagnosisVerdicts.Unknown, "The device has no single Intune enrollment, so no sync session could be matched to it.", f.NowUtc);
        DiagnosisArea area;
        if (sync.LastSuccessfulSyncUtc is not DateTime last)
        {
            area = Area(DiagnosisAreaIds.LastSync, DiagnosisVerdicts.Warning, "The MDM sync log that was read holds no successful sync session of the Intune enrollment.", f.NowUtc);
            area.With("enrollmentId", sync.EnrollmentId);
            area.Next = Action(ToolbeltAction.RetryAppsAndPolicies);
            return area;
        }
        var age = f.NowUtc - last;
        var verdict = DiagnosisRules.Age(age);
        // A newer session the service throttled while Windows queued its own retry, within a day of that success: information.
        var waited = sync.ThrottledSyncUtc is DateTime t && t > last
            ? " After it, Intune asked this device to wait (throttled) at " + t.ToString("yyyy-MM-dd HH:mm", Invariant) + " UTC, and Windows retries by itself."
            : "";
        area = Area(DiagnosisAreaIds.LastSync, verdict, "The last successful MDM sync ended " + Age(age) + " before the package was made." + waited, f.NowUtc);
        area.With("lastSuccessUtc", DiagnosisRules.Utc(last)).With("ageHours", Math.Max(0, (long)Math.Floor(age.TotalHours)).ToString(Invariant)).With("enrollmentId", sync.EnrollmentId);
        if (verdict != DiagnosisVerdicts.Ok) area.Next = Action(ToolbeltAction.RetryAppsAndPolicies);
        return area;
    }

    private const string NoReadouts = "The service had not read the device settings yet when the package was made.";

    internal static DiagnosisArea BitLocker(DeviceAreaFacts f)
    {
        var c = f.Readouts?.Compliance;
        if (c == null) return Area(DiagnosisAreaIds.BitLocker, DiagnosisVerdicts.NotCollected, NoReadouts);
        var verdict = DiagnosisRules.Setting(c.BitLocker, "on");
        var area = Area(DiagnosisAreaIds.BitLocker, verdict, verdict switch
        {
            DiagnosisVerdicts.Ok => "BitLocker protects the operating system volume.",
            DiagnosisVerdicts.Unknown => "The BitLocker state of the operating system volume could not be read.",
            _ => "BitLocker on the operating system volume is " + c.BitLocker + "; compliance policies that require encryption see it as not encrypted.",
        }, f.ReadoutsUtc);
        area.With("state", c.BitLocker ?? "unknown");
        if (c.RecoveryPassword.HasValue) area.With("recoveryPassword", c.RecoveryPassword.Value ? "yes" : "no");
        return area;
    }

    internal static DiagnosisArea Tpm(DeviceAreaFacts f)
    {
        var c = f.Readouts?.Compliance;
        if (c == null) return Area(DiagnosisAreaIds.Tpm, DiagnosisVerdicts.NotCollected, NoReadouts);
        var verdict = DiagnosisRules.Setting(c.Tpm, "ready");
        var area = Area(DiagnosisAreaIds.Tpm, verdict, verdict switch
        {
            DiagnosisVerdicts.Ok => "The TPM is present and ready.",
            DiagnosisVerdicts.Unknown => "The TPM state could not be read.",
            _ => c.Tpm == "missing" ? "The device has no TPM." : "The TPM is present but not ready.",
        }, f.ReadoutsUtc);
        area.With("state", c.Tpm ?? "unknown");
        if (!string.IsNullOrEmpty(c.TpmVersion)) area.With("version", c.TpmVersion);
        return area;
    }

    internal static DiagnosisArea SecureBoot(DeviceAreaFacts f)
    {
        var c = f.Readouts?.Compliance;
        if (c == null) return Area(DiagnosisAreaIds.SecureBoot, DiagnosisVerdicts.NotCollected, NoReadouts);
        var verdict = DiagnosisRules.Setting(c.SecureBoot, "on");
        return Area(DiagnosisAreaIds.SecureBoot, verdict, verdict switch
        {
            DiagnosisVerdicts.Ok => "Secure Boot is on.",
            DiagnosisVerdicts.Unknown => "The Secure Boot state could not be read.",
            _ => c.SecureBoot == "unsupported" ? "The device does not support UEFI Secure Boot." : "Secure Boot is off.",
        }, f.ReadoutsUtc).With("state", c.SecureBoot ?? "unknown");
    }

    internal static DiagnosisArea Firewall(DeviceAreaFacts f)
    {
        var c = f.Readouts?.Compliance;
        if (c == null) return Area(DiagnosisAreaIds.Firewall, DiagnosisVerdicts.NotCollected, NoReadouts);
        var profiles = new[] { ("domain", c.FirewallDomain), ("private", c.FirewallPrivate), ("public", c.FirewallPublic) };
        var off = profiles.Where(p => p.Item2 == "off").Select(p => p.Item1).ToList();
        var verdict = off.Count > 0 ? DiagnosisVerdicts.Warning : profiles.All(p => p.Item2 == "on") ? DiagnosisVerdicts.Ok : DiagnosisVerdicts.Unknown;
        var area = Area(DiagnosisAreaIds.Firewall, verdict, verdict switch
        {
            DiagnosisVerdicts.Ok => "Windows Firewall is on for the domain, private and public profiles.",
            DiagnosisVerdicts.Warning => "Windows Firewall is off for the " + string.Join(", ", off) + " profile" + (off.Count == 1 ? "." : "s."),
            _ => "The state of one or more Windows Firewall profiles could not be read.",
        }, f.ReadoutsUtc);
        foreach (var (name, state) in profiles) area.With(name, state ?? "unknown");
        return area;
    }

    internal static DiagnosisArea Clock(DeviceAreaFacts f)
    {
        var c = f.Readouts?.Clock;
        if (c == null) return Area(DiagnosisAreaIds.Clock, DiagnosisVerdicts.NotCollected, NoReadouts);
        var source = ClockSourceKind(c.Source, c.HostTimeProvider);
        DiagnosisArea area;
        if (c.OffsetSeconds is double offset)
        {
            var verdict = DiagnosisRules.ClockOffset(offset);
            var abs = Math.Abs(offset);
            area = Area(DiagnosisAreaIds.Clock, verdict, abs < 1
                ? "The clock is less than a second off its time source."
                : "The clock is " + (abs < 120 ? Count((int)Math.Round(abs), "second") : Count((int)Math.Round(abs / 60), "minute")) +
                  " off its time source" + (verdict == DiagnosisVerdicts.Problem ? "; sign-in and Intune fail beyond 5 minutes." : "."), f.ReadoutsUtc);
            area.With("offsetSeconds", offset.ToString("0.000", Invariant)).With("source", source);
            if (verdict != DiagnosisVerdicts.Ok) area.Next = Action(ToolbeltAction.SyncClock);
            return area;
        }
        if (c.HostTimeProvider == true && c.Unavailable is "no-answer" or "no-source")
        {
            // Not measured, so never "ok": the host is expected to keep the clock, but nothing compared it.
            area = Area(DiagnosisAreaIds.Clock, DiagnosisVerdicts.Unknown, "The virtual machine's host keeps its clock (Hyper-V time provider); its time source could not be compared.", f.ReadoutsUtc);
        }
        else if (c.Unavailable == "not-running")
        {
            area = Area(DiagnosisAreaIds.Clock, DiagnosisVerdicts.Warning, "The Windows Time service is not running, so the clock is not kept in sync.", f.ReadoutsUtc);
            area.Next = Action(ToolbeltAction.SyncClock);
        }
        else
        {
            area = Area(DiagnosisAreaIds.Clock, DiagnosisVerdicts.Unknown, "The clock could not be compared with its time source.", f.ReadoutsUtc);
        }
        area.With("source", source);
        if (!string.IsNullOrEmpty(c.Unavailable)) area.With("unavailable", UnavailableKind(c.Unavailable));
        return area;
    }

    /// <summary>The kind of time source as a fixed word, never a host name: domainHierarchy, ntpServer, hyperV, local or other.</summary>
    internal static string ClockSourceKind(string source, bool? hostTimeProvider)
    {
        if (hostTimeProvider == true) return "hyperV";
        return source switch { "domain" => "domainHierarchy", "ntp" => "ntpServer", "local" => "local", _ => "other" };
    }

    private static string UnavailableKind(string reason) => reason switch
    {
        "not-running" or "no-source" or "no-answer" or "unreadable" => reason,
        _ => "other",
    };

    internal static DiagnosisArea FreeSpace(DeviceAreaFacts f)
    {
        if (f.FreeBytes is not long bytes)
            return Area(DiagnosisAreaIds.FreeSpace, DiagnosisVerdicts.Unknown, "The free space on the system drive could not be read.", f.NowUtc).With("drive", f.SystemDrive);
        var gigabytes = Math.Round(bytes / (1024.0 * 1024 * 1024), 1);
        var verdict = DiagnosisRules.FreeSpace(gigabytes);
        var area = Area(DiagnosisAreaIds.FreeSpace, verdict, string.Format(Invariant, "{0} GB is free on the system drive{1}", gigabytes.ToString("0.0", Invariant),
            verdict == DiagnosisVerdicts.Ok ? "." : "; updates and app installs fail when they cannot stage."), f.NowUtc);
        area.With("drive", f.SystemDrive).With("freeBytes", bytes.ToString(Invariant));
        if (verdict != DiagnosisVerdicts.Ok) area.Next = Action(ToolbeltAction.FreeDiskSpace);
        return area;
    }

    internal static DiagnosisArea Restart(DeviceAreaFacts f)
    {
        // The product's marker counts only while it is newer than the last start, as the service shows it.
        var marker = f.MarkerUtc.HasValue && (f.BootUtc == null || f.MarkerUtc > f.BootUtc);
        DiagnosisArea area;
        if (f.ServicingRestart == true)
        {
            area = Area(DiagnosisAreaIds.RestartPending, DiagnosisVerdicts.Warning, "Windows servicing waits for a restart; installs and updates do not continue until the device restarts.", f.NowUtc);
            area.With("source", "servicing");
        }
        else if (marker)
        {
            area = Area(DiagnosisAreaIds.RestartPending, DiagnosisVerdicts.Warning, "A repair of this product needs a restart, which has not happened yet.", f.NowUtc);
            area.With("source", "repair").With("since", DiagnosisRules.Utc(f.MarkerUtc.Value));
            if (!string.IsNullOrWhiteSpace(f.MarkerBy)) area.With("by", f.MarkerBy);
        }
        else if (f.ServicingRestart == null)
        {
            return Area(DiagnosisAreaIds.RestartPending, DiagnosisVerdicts.Unknown, "The restart keys of Windows servicing could not be read.", f.NowUtc);
        }
        else
        {
            // An ok carries what it rests on: servicing waits for nothing, and the product's marker is
            // absent or older than the last start.
            var ok = Area(DiagnosisAreaIds.RestartPending, DiagnosisVerdicts.Ok, "No restart is waiting.", f.NowUtc)
                .With("servicing", "none")
                .With("repairMarker", f.MarkerUtc.HasValue ? "beforeLastStart" : "none");
            if (f.BootUtc.HasValue) ok.With("lastStartUtc", DiagnosisRules.Utc(f.BootUtc.Value));
            return ok;
        }
        area.Next = Support("Restart the device when the organization allows it, then check again.");
        return area;
    }

    /// <summary>
    /// The device readouts from the request the service wrote (the DeviceReadouts contract as JSON).
    /// Only short tokens are taken; anything else counts as not read.
    /// </summary>
    internal static DeviceReadouts ReadoutsFrom(JsonNode node)
    {
        if (node == null || node.Kind != JsonNode.NodeKind.Map) return null;
        string Tok(JsonNode parent, string name)
        {
            var value = parent?.Get(name);
            if (value == null || value.Kind != JsonNode.NodeKind.Text) return null;
            return Token.IsMatch(value.Text) ? value.Text : null;
        }
        bool? Flag(JsonNode parent, string name)
        {
            var value = parent?.Get(name);
            return value?.Kind == JsonNode.NodeKind.Boolean ? value.Text == "true" : null;
        }
        var readouts = new DeviceReadouts();
        var compliance = node.Get("Compliance");
        if (compliance?.Kind == JsonNode.NodeKind.Map)
        {
            readouts.Compliance = new ComplianceReadout
            {
                BitLocker = Tok(compliance, "BitLocker"), RecoveryPassword = Flag(compliance, "RecoveryPassword"),
                SecureBoot = Tok(compliance, "SecureBoot"), Tpm = Tok(compliance, "Tpm"), TpmVersion = Tok(compliance, "TpmVersion"),
                FirewallDomain = Tok(compliance, "FirewallDomain"), FirewallPrivate = Tok(compliance, "FirewallPrivate"),
                FirewallPublic = Tok(compliance, "FirewallPublic"), OsBuild = Tok(compliance, "OsBuild"), OsVersion = Tok(compliance, "OsVersion"),
            };
        }
        var clock = node.Get("Clock");
        if (clock?.Kind == JsonNode.NodeKind.Map)
        {
            var offset = clock.Get("OffsetSeconds");
            readouts.Clock = new ClockReadout
            {
                OffsetSeconds = offset?.Kind == JsonNode.NodeKind.Number && double.TryParse(offset.Text, NumberStyles.Float, Invariant, out var seconds) &&
                    !double.IsNaN(seconds) && !double.IsInfinity(seconds) ? seconds : null,
                Source = Tok(clock, "Source"), Unavailable = Tok(clock, "Unavailable"), HostTimeProvider = Flag(clock, "HostTimeProvider"),
            };
        }
        return readouts.Compliance == null && readouts.Clock == null ? null : readouts;
    }
}

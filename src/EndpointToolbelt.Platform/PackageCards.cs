using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace EndpointToolbelt.Platform;

/// <summary>What a card can say about one area of device management.</summary>
public enum CardState
{
    /// <summary>The evidence in the package shows the area working.</summary>
    Ok,

    /// <summary>The evidence shows a failure; the proof lines name it.</summary>
    Problem,

    /// <summary>The area is not in use on this device: no enrollment, no profile, no events.</summary>
    NotPresent,

    /// <summary>The package lacks the evidence to say either way.</summary>
    NotProven,

    /// <summary>The evidence was left out of this package on purpose (its index says so).</summary>
    LeftOut,

    /// <summary>The area works, but something needs a look: throttling or a retry after the newest sync, an unfinished step, an unclear choice.</summary>
    Warning,
}

/// <summary>One line of evidence behind a card.</summary>
public sealed class CardProof
{
    /// <summary>The file or event log the line comes from.</summary>
    public string Source { get; set; } = string.Empty;

    /// <summary>Where in the source: a line number, an event record number or a registry key.</summary>
    public string Where { get; set; } = string.Empty;

    /// <summary>What the evidence says, in plain words.</summary>
    public string Text { get; set; } = string.Empty;
}

/// <summary>The verdict for one area, with the lines that prove it.</summary>
public sealed class AreaCard
{
    public string Area { get; set; } = string.Empty;

    public CardState State { get; set; }

    public string Summary { get; set; } = string.Empty;

    /// <summary>Which evidence the card read and which it looked for but the package does not have.</summary>
    public string Coverage { get; set; } = string.Empty;

    public List<CardProof> Proof { get; } = new();
}

/// <summary>The evidence a package holds; a null or missing part means the package does not have it.</summary>
public sealed class PackageEvidence
{
    /// <summary>The device fields of dsregcmd /status (join state), or null.</summary>
    public IReadOnlyDictionary<string, string> Dsreg { get; set; }

    /// <summary>The signed-in user's dsregcmd /status (sign-in token, registration), or null.</summary>
    public IReadOnlyDictionary<string, string> DsregUser { get; set; }

    /// <summary>When <see cref="Dsreg"/> was collected, in UTC; null when its file does not say.</summary>
    public DateTime? DsregUtc { get; set; }

    /// <summary>The values of the package's registry exports, or null when it has none.</summary>
    public IReadOnlyList<RegValue> Registry { get; set; }

    /// <summary>The events by channel; a channel that is not a key is not in the package.</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<EventText>> Events { get; set; } = new Dictionary<string, IReadOnlyList<EventText>>(StringComparer.OrdinalIgnoreCase);

    /// <summary>The fields of the Autopilot profile file, or null when the package has none.</summary>
    public IReadOnlyDictionary<string, string> AutopilotProfile { get; set; }

    /// <summary>True when the package has the Autopilot profile file but its fields could not be read whole.</summary>
    public bool AutopilotProfileUnread { get; set; }

    /// <summary>True when the package says it left the MDM diagnostics out, so their absence is not a finding.</summary>
    public bool MdmDiagnosticsLeftOut { get; set; }

    /// <summary>True when the package has the Autopilot log only as an ETL trace, which is not read.</summary>
    public bool AutopilotTraceOnly { get; set; }

    /// <summary>True when the device cannot use Windows Hello for Business, so its settings cannot apply.</summary>
    public bool NoWindowsHello { get; set; }

    /// <summary>When the package was made, in UTC; null when the package does not say.</summary>
    public DateTime? CapturedUtc { get; set; }

    /// <summary>The device areas the package's own diagnosis measured (join, certificate, last sync, clock, sign-in token).</summary>
    public IReadOnlyList<DatedArea> Areas { get; set; } = Array.Empty<DatedArea>();

    /// <summary>
    /// Evidence the package has but that was read only in part or not at all, by what it is (an
    /// event channel, <see cref="PackageCards.RegistryGap"/>, <see cref="PackageCards.PackageGap"/>
    /// or <see cref="PackageCards.MdmGap"/>), with the reason. A card never says OK or NOT PRESENT on
    /// evidence it read only in part.
    /// </summary>
    public IReadOnlyDictionary<string, string> Gaps { get; set; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
}

/// <summary>One area of the diagnosis a package carries, with when it was measured.</summary>
public sealed class DatedArea
{
    /// <summary>The area's id, such as "mdmCertificate".</summary>
    public string Area { get; set; } = string.Empty;

    /// <summary>"ok", "warning", "problem", "unknown" or "notCollected".</summary>
    public string Verdict { get; set; } = string.Empty;

    public string Summary { get; set; } = string.Empty;

    public string MeasuredUtc { get; set; } = string.Empty;

    /// <summary>The file the area comes from.</summary>
    public string Source { get; set; } = string.Empty;
}

/// <summary>
/// Four cards over a support package or MDM diagnostics package: Enrollment, Autopilot and ESP,
/// Policies, and Sync. A card says OK only on positive evidence; missing evidence is NOT PROVEN (or
/// LEFT OUT when the package says so), and an unused area is NOT PRESENT. Every card names the
/// evidence it read and the evidence it missed.
/// </summary>
public static class PackageCards
{
    public const string AdminChannel = "Microsoft-Windows-DeviceManagement-Enterprise-Diagnostics-Provider/Admin";
    public const string SyncChannel = "Microsoft-Windows-DeviceManagement-Enterprise-Diagnostics-Provider/Sync";
    public const string AadChannel = "Microsoft-Windows-AAD/Operational";
    public const string AutopilotChannel = "Microsoft-Windows-ModernDeployment-Diagnostics-Provider/Autopilot";
    public const string ProvisioningChannel = "Microsoft-Windows-Provisioning-Diagnostics-Provider/Admin";

    /// <summary>A gap in the registry exports (cut at the size or value limit).</summary>
    public const string RegistryGap = "registry";

    /// <summary>A gap in the package itself (more files than are listed).</summary>
    public const string PackageGap = "package";

    /// <summary>The MDM diagnostics package is in the package but could not be read.</summary>
    public const string MdmGap = "mdm";

    /// <summary>A dsregcmd /status output that is in the package but could not be read.</summary>
    public const string DsregGap = "dsreg";

    /// <summary>The most proof lines kept on one card.</summary>
    public const int MaxProof = 20;

    /// <summary>How far back from the package's time the Policies card looks, as the device's own readout does.</summary>
    public static readonly TimeSpan PolicyWindow = TimeSpan.FromDays(7);

    /// <summary>TLS and certificate failures, shown under Enrollment or Sync when they occur.</summary>
    private static readonly uint[] TlsCodes = { 0x800B0109, 0x80072F0D, 0x80072F8F };

    /// <summary>The service asked the device to come back later (HTTP 429).</summary>
    private const uint Throttled = 0x801901AD;

    private static readonly int[] RetryEvents = { 286, 287 };

    private static readonly string[] CodeFields = { "HRESULT", "ErrorCode", "Status", "hr" };

    private static readonly string[] FailureCodeFields = { "HRESULT", "ErrorCode", "Status", "hr", "HexInt1" };

    private const string EnrollmentsKey = @"\SOFTWARE\Microsoft\Enrollments\";

    private const string AutopilotKey = @"\SOFTWARE\Microsoft\Windows\Autopilot";

    private const string EspKey = AutopilotKey + @"\EnrollmentStatusTracking\";

    /// <summary>What the Autopilot profile file holds when the device has no profile.</summary>
    private static readonly HashSet<string> NoProfileFields = new(StringComparer.OrdinalIgnoreCase)
    {
        "ErrorCode", "ErrorReason", "PolicyDownloadDate", "PolicyDownloadCorrelationVector",
    };

    private const string DeclaredEnrollmentsKey = @"\SOFTWARE\Microsoft\DeclaredConfiguration\HostOS\Config\enrollments\";

    public static IReadOnlyList<AreaCard> Evaluate(PackageEvidence evidence)
    {
        if (evidence == null) { throw new ArgumentNullException(nameof(evidence)); }
        var named = new Dictionary<string, string>(StringComparer.Ordinal);
        return new[]
        {
            Partial(WithAreas(Enrollment(evidence), evidence, "join", "mdmCertificate", "signInToken"), evidence, named, AadChannel, AdminChannel, RegistryGap, DsregGap),
            Partial(Autopilot(evidence), evidence, named, AutopilotChannel, ProvisioningChannel, RegistryGap),
            Partial(Policies(evidence, out var needsKeys), evidence, named, needsKeys ? new[] { AdminChannel, RegistryGap } : new[] { AdminChannel }),
            Partial(WithAreas(Sync(evidence), evidence, "lastSync", "clock"), evidence, named, SyncChannel, AdminChannel, RegistryGap),
        };
    }

    /// <summary>
    /// The gaps in the evidence a card reads. A card that read part of its evidence keeps a
    /// problem or warning it found there, but cannot say OK, NOT PRESENT or LEFT OUT: what was not
    /// read may hold the opposite. One list of sources per card decides this. A gap several cards
    /// share is written out once, on the first of them; <paramref name="named"/> holds which card that is.
    /// </summary>
    private static AreaCard Partial(AreaCard card, PackageEvidence evidence, Dictionary<string, string> named, params string[] keys)
    {
        var gaps = Gaps(evidence, keys);
        if (gaps.Count == 0) { return card; }
        var own = gaps.Where(g => !named.ContainsKey(g)).ToList();
        var earlier = gaps.Where(named.ContainsKey).Select(g => named[g]).Distinct(StringComparer.Ordinal).ToList();
        if (own.Count > 0) { card.Coverage += " Read only in part, as listed below."; }
        if (earlier.Count > 0) { card.Coverage += " Read only in part, as named under " + string.Join(" and ", earlier) + "."; }
        foreach (var gap in own) { named[gap] = card.Area; }
        foreach (var gap in own.AsEnumerable().Reverse()) { card.Proof.Insert(0, new CardProof { Source = "package", Text = "Read only in part: " + Short(gap, 1000) }); }
        while (card.Proof.Count > MaxProof) { card.Proof.RemoveAt(card.Proof.Count - 1); }
        // Nor LEFT OUT: part of what the card reads was in the package, and could not be read.
        if (card.State is CardState.Ok or CardState.NotPresent or CardState.LeftOut)
        {
            card.State = CardState.NotProven;
            card.Summary = "Part of the evidence could not be read, so the card cannot say " + (card.Summary.Length > 0 ? "this: " + card.Summary : "more.");
        }
        return card;
    }

    private static List<string> Gaps(PackageEvidence evidence, params string[] keys)
    {
        var list = new List<string>();
        if (evidence.Gaps == null) { return list; }
        foreach (var key in keys.Concat(new[] { PackageGap, MdmGap }).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (evidence.Gaps.TryGetValue(key, out var reason) && !string.IsNullOrWhiteSpace(reason) && !list.Contains(reason, StringComparer.Ordinal)) { list.Add(reason); }
        }
        return list;
    }

    /// <summary>
    /// Adds what the package's own diagnosis measured for these areas, dated, to a card. A problem
    /// it measured makes the card a problem; a warning lowers an OK card to a warning. A card is
    /// never raised by these areas: an OK area does not make up for missing evidence.
    /// </summary>
    private static AreaCard WithAreas(AreaCard card, PackageEvidence evidence, params string[] ids)
    {
        foreach (var area in (evidence.Areas ?? Array.Empty<DatedArea>()).Where(a => ids.Contains(a.Area, StringComparer.OrdinalIgnoreCase)))
        {
            if (area.Verdict is not ("ok" or "warning" or "problem")) { continue; }
            var when = area.MeasuredUtc.Length > 0 ? " (measured " + area.MeasuredUtc + " UTC)" : string.Empty;
            card.Proof.Insert(0, new CardProof { Source = area.Source, Where = area.Area, Text = area.Verdict.ToUpperInvariant() + ": " + Short(area.Summary) + when });
            if (area.Verdict == "problem" && card.State != CardState.Problem)
            {
                card.State = CardState.Problem;
                card.Summary = Short(area.Summary) + " " + card.Summary;
            }
            else if (area.Verdict == "warning" && card.State == CardState.Ok)
            {
                card.State = CardState.Warning;
                card.Summary = Short(area.Summary) + " " + card.Summary;
            }
        }
        while (card.Proof.Count > MaxProof) { card.Proof.RemoveAt(card.Proof.Count - 1); }
        return card;
    }

    private static AreaCard Enrollment(PackageEvidence evidence)
    {
        var card = new AreaCard { Area = "Enrollment" };
        card.Coverage = Coverage(("dsregcmd_status.txt", evidence.Dsreg != null), ("dsregcmd_status_user.txt", evidence.DsregUser != null),
            ("registry export of the enrollments", evidence.Registry != null), ("sign-in log", Has(evidence, AadChannel)), ("MDM admin log", Has(evidence, AdminChannel)));
        var joined = DsregStatus.YesNo(evidence.Dsreg, "AzureAdJoined");
        if (joined.HasValue)
        {
            card.Proof.Add(new CardProof { Source = "dsregcmd_status.txt", Where = "AzureAdJoined", Text = "Joined to Microsoft Entra ID: " + (joined.Value ? "yes" : "no") + "." });
        }
        var registered = DsregStatus.YesNo(evidence.DsregUser, "WorkplaceJoined");
        if (registered == true)
        {
            card.Proof.Add(new CardProof { Source = "dsregcmd_status_user.txt", Where = "WorkplaceJoined", Text = "The user's work account is registered (Microsoft Entra registered)." });
        }
        var prt = DsregStatus.YesNo(evidence.DsregUser, "AzureAdPrt");
        if (prt.HasValue)
        {
            card.Proof.Add(new CardProof { Source = "dsregcmd_status_user.txt", Where = "AzureAdPrt", Text = "The signed-in user has a sign-in token (primary refresh token): " + (prt.Value ? "yes" : "no") + "." });
        }
        var enrollments = Enrollments(evidence.Registry);
        foreach (var e in enrollments.Where(e => e.IsIntune))
        {
            card.Proof.Add(new CardProof { Source = "registry export", Where = e.Key, Text = "Provider " + e.Provider + ", enrollment state " + (e.State.Length == 0 ? "(none)" : e.State) + "." });
        }
        foreach (var e in enrollments.Where(e => e.Linked))
        {
            card.Proof.Add(new CardProof { Source = "registry export", Where = e.Key, Text = "Windows declared configuration enrollment, linked to the Intune enrollment (provider " + e.Provider + ", enrollment state " + e.State + "): a second key that belongs to the same management, not a second Intune enrollment." });
        }
        var others = enrollments.Where(e => !e.IsIntune && !e.Linked).ToList();
        if (others.Count > 0)
        {
            var providers = others.Where(e => e.Provider.Length > 0).Select(e => e.Provider).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            card.Proof.Add(new CardProof { Source = "registry export", Text = TextFormat.Count(others.Count, "other enrollment key") + ", not Intune enrollments" + (providers.Count > 0 ? " (providers: " + Short(string.Join(", ", providers)) + ")" : " (no provider)") + "." });
        }
        var errors = new List<CardProof>();
        foreach (var ev in Channel(evidence, AdminChannel).Where(e => e.Level is 1 or 2))
        {
            var code = Code(ev);
            if (code.HasValue && (code.Value & 0xFFFF0000) == 0x80180000) { errors.Add(Proof(AdminChannel, ev, "Enrollment error " + Hex(code.Value) + " (event " + ev.Id.ToString(CultureInfo.InvariantCulture) + ").")); }
            if (code.HasValue && TlsCodes.Contains(code.Value)) { errors.Add(Proof(AdminChannel, ev, "TLS or certificate error " + Hex(code.Value) + ".")); }
        }
        // dsregcmd's own test of the device's sign-in decides by itself when it failed, whatever the log
        // holds. The sign-in log has the errors of every sign-in on the device, most of them of apps: only
        // a code about the device's own authentication concerns the enrollment, and only while dsregcmd
        // does not show that authentication working with a sign-in token for the user.
        var deviceAuth = DeviceAuth(evidence);
        Add(card, deviceAuth.Proof);
        var signIn = SignInErrors(evidence);
        var deviceWorks = deviceAuth.Succeeded && !deviceAuth.Failed && prt == true;
        var deviceGroups = signIn.Where(g => g.Device).ToList();
        var otherGroups = signIn.Where(g => !g.Device).ToList();
        // The count is in the summary; a long list of errors leaves room for the sign-in lines.
        Add(card, errors.Take(8).ToList());
        var earlier = deviceWorks && deviceAuth.SucceededUtc.HasValue && deviceGroups.Count > 0
            && deviceGroups.SelectMany(g => g.Events).All(e => e.TimeCreatedUtc < deviceAuth.SucceededUtc);
        Add(card, deviceGroups.Select(g => earlier
            ? g.ToProof("Earlier device sign-in error ", "when dsregcmd ran at " + Minute(deviceAuth.SucceededUtc.Value) + " UTC, device authentication worked")
            : g.ToProof("Device sign-in error ")).ToList());
        // Room for what the package's own diagnosis adds to this card, so a group the text promises is there.
        var room = Math.Max(0, MaxProof - card.Proof.Count - (evidence.Areas?.Count ?? 0) - (evidence.Gaps?.Count ?? 0));
        var shownGroups = otherGroups.Take(room).ToList();
        Add(card, shownGroups.Select(g => g.ToProof("Other sign-in error, without a device code: ")).ToList());
        var active = enrollments.Where(e => e.IsIntune && e.State == "1").ToList();
        var problems = new List<string>();
        if (errors.Count > 0) { problems.Add(TextFormat.Count(errors.Count, "enrollment error") + " in the MDM admin log"); }
        if (deviceAuth.Failed) { problems.Add("dsregcmd says the device could not prove itself to Microsoft Entra ID (DeviceAuthStatus FAILED)"); }
        if (deviceGroups.Count > 0 && !deviceWorks)
        {
            problems.Add(TextFormat.Count(CountEvents(deviceGroups), "device sign-in error event") + " in the sign-in log, and the package does not show device authentication working now");
        }
        if (problems.Count > 0)
        {
            return Set(card, CardState.Problem, string.Join("; ", problems) + ".");
        }
        var noted = SignInNote(deviceGroups, otherGroups, shownGroups.Count, earlier);
        if (evidence.Registry == null && evidence.Dsreg == null)
        {
            return Missing(card, evidence, "The package has neither the enrollment keys nor dsregcmd /status.", RegistryGap, DsregGap);
        }
        if (evidence.Registry == null)
        {
            return Set(card, CardState.NotProven, "The package has no registry export of the enrollment keys.");
        }
        if (active.Count > 1)
        {
            return Set(card, CardState.Warning, TextFormat.Count(active.Count, "active Intune enrollment") + ": the package cannot show which one Windows uses. Every key is listed below.");
        }
        if (active.Count == 0)
        {
            var stuck = enrollments.FirstOrDefault(e => e.IsIntune);
            return stuck != null
                ? Set(card, CardState.Problem, "An Intune enrollment exists but its state is " + (stuck.State.Length == 0 ? "missing" : stuck.State) + ", not active (1).")
                : Set(card, CardState.NotPresent, "No Intune enrollment in this package.");
        }
        if (joined != true && registered != true)
        {
            return joined == false
                ? Set(card, CardState.Problem, "Enrolled in Intune, but dsregcmd says the device is not joined to Microsoft Entra ID" + (evidence.DsregUser == null ? "; the user's registration is not in the package." : " and the user's account is not registered."))
                : Set(card, CardState.NotProven, "Enrolled in Intune; the join state is not in the package.");
        }
        var how = joined == true ? "joined to Microsoft Entra ID" : "Microsoft Entra registered";
        if (prt == false)
        {
            return Set(card, CardState.Warning, "One active Intune enrollment and " + how + ", but the signed-in user has no sign-in token (primary refresh token).");
        }
        var logs = new List<string>();
        if (Has(evidence, AadChannel)) { logs.Add("sign-in log"); }
        if (Has(evidence, AdminChannel)) { logs.Add("MDM admin log"); }
        string checkedLogs;
        if (deviceGroups.Count > 0)
        {
            checkedLogs = Has(evidence, AdminChannel)
                ? ", with no enrollment errors in the MDM admin log"
                : "; the MDM admin log is not in the package, so enrollment errors are not ruled out";
        }
        else
        {
            checkedLogs = logs.Count == 0
                ? "; the sign-in and MDM admin logs are not in the package, so errors there are not ruled out"
                : logs.Count == 1 ? ", with no enrollment or device sign-in errors in the " + logs[0] + " (the other log is not in the package)"
                : ", with no enrollment or device sign-in errors in the sign-in and MDM admin logs";
        }
        return Set(card, CardState.Ok, "One active Intune enrollment and " + how + checkedLogs
            + (prt == true ? "; the signed-in user has a sign-in token." : "; the user's sign-in token is not in the package.") + noted);
    }

    private static AreaCard Autopilot(PackageEvidence evidence)
    {
        var card = new AreaCard { Area = "Autopilot and ESP" };
        var esp = EspStates(evidence.Registry);
        var skipped = SkippedPhases(evidence.Registry);
        card.Coverage = Coverage(("AutopilotDDSZTDFile.json", evidence.AutopilotProfile != null), ("Autopilot log", Has(evidence, AutopilotChannel)),
            ("provisioning log", Has(evidence, ProvisioningChannel)), ("registry export", evidence.Registry != null));
        // On a device without a profile Windows writes the file too, with only why it has none.
        var hasProfile = evidence.AutopilotProfile != null && evidence.AutopilotProfile.Keys.Any(k => !NoProfileFields.Contains(k));
        if (hasProfile) { card.Proof.Add(new CardProof { Source = "AutopilotDDSZTDFile.json", Text = "An Autopilot profile is on the device (a cached copy: it does not show that setup finished)." }); }
        var preparation = DevicePreparationValues(evidence.Registry);
        var prepared = preparation.Count > 0;
        var failure = FailedPreparation(evidence, preparation);
        if (preparation.Count > 0)
        {
            var names = preparation.Select(v => v.Name.Length == 0 ? "(default)" : Short(new string(v.Name.Where(c => !char.IsControl(c)).ToArray()), 100))
                .Where(n => n.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
            card.Proof.Add(new CardProof
            {
                Source = "registry export",
                Where = preparation[0].Key,
                Text = "Windows Autopilot device preparation keeps its settings on the device: " + string.Join(", ", names.Take(10)) + (names.Count > 10 ? " and " + (names.Count - 10).ToString(CultureInfo.InvariantCulture) + " more" : "") + ".",
            });
            // Only the value as the export leaves it, written out whole, says this, and only on a device the
            // Enrollment Status Page does not judge.
            var cue = preparation.LastOrDefault(v => string.Equals(v.Name, MdmSettingEvidence.CueAutoLaunchState, StringComparison.OrdinalIgnoreCase));
            if (cue != null && !cue.Unclosed && !hasProfile && esp.Count == 0 && skipped.Count == 0 && MdmSettingEvidence.CueState(cue.Data) == "pending")
            {
                card.Proof.Add(new CardProof { Source = "registry export", Where = cue.Key, Text = "Company Portal has not opened the setup status by itself yet (" + MdmSettingEvidence.CueAutoLaunchState + " is pending)." });
            }
        }
        // Only a setup that is going on and that nothing else judges makes a failure a problem; a past one is
        // information. What could not be read whole may hold a profile or a tracked item.
        var failing = failure is { Ongoing: true } && !hasProfile && !evidence.AutopilotProfileUnread && Gaps(evidence, RegistryGap).Count == 0 && skipped.Count == 0 && esp.Count == 0;
        if (failure != null) { card.Proof.Add(new CardProof { Source = "registry export", Where = preparation[0].Key, Text = failure.Text }); }
        foreach (var phase in skipped) { card.Proof.Add(new CardProof { Source = "registry export", Where = phase, Text = "The Enrollment Status Page " + (phase.EndsWith("SkipUserStatusPage", StringComparison.OrdinalIgnoreCase) ? "user" : "device") + " phase is skipped." }); }
        var present = Has(evidence, AutopilotChannel) || Has(evidence, ProvisioningChannel);
        var errors = Channel(evidence, AutopilotChannel).Concat(Channel(evidence, ProvisioningChannel))
            .Where(e => e.Level is 1 or 2)
            .Select(e => Proof(e.Channel, e, e.LevelName + " event " + e.Id.ToString(CultureInfo.InvariantCulture) + Detail(e)))
            .ToList();
        var failed = esp.Where(s => s.State == "4").ToList();
        var notRequired = esp.Where(s => s.State == "2" && s.Category.StartsWith("DevicePreparation", StringComparison.OrdinalIgnoreCase)).ToList();
        var running = esp.Where(s => s.State == "2" && !notRequired.Contains(s)).ToList();
        var done = esp.Where(s => s.State == "3").ToList();
        var open = esp.Where(s => s.State is not ("2" or "3" or "4")).ToList();
        errors.AddRange(failed.Select(s => new CardProof { Source = "registry export", Where = s.Key, Text = "Enrollment Status Page item failed: " + s.Item + "." }));
        Add(card, errors);
        Add(card, running.Select(s => new CardProof { Source = "registry export", Where = s.Key, Text = "Enrollment Status Page item still in progress: " + s.Item + "." }).ToList());
        Add(card, open.Select(s => new CardProof { Source = "registry export", Where = s.Key, Text = "Enrollment Status Page item not completed (state " + (s.State.Length == 0 ? "missing" : s.State) + "): " + s.Item + "." }).ToList());
        Add(card, done.Select(s => new CardProof { Source = "registry export", Where = s.Key, Text = "Enrollment Status Page item completed: " + s.Item + "." }).ToList());
        if (errors.Count > 0)
        {
            return Set(card, CardState.Problem, TextFormat.Count(errors.Count, "error") + " in the Autopilot, provisioning and Enrollment Status Page evidence.");
        }
        if (failing) { return Set(card, CardState.Problem, failure.Text); }
        var anyEvents = Channel(evidence, AutopilotChannel).Count + Channel(evidence, ProvisioningChannel).Count > 0;
        // Device preparation does not use the Enrollment Status Page: without an Autopilot profile and
        // without tracked items, no item can show that setup finished, and none is missing either.
        if (prepared && !hasProfile && skipped.Count == 0 && esp.Count == 0)
        {
            var read = new List<string>();
            // A log read only in part shows no absence of errors.
            if (Has(evidence, AutopilotChannel) && Gaps(evidence, AutopilotChannel).Count == 0) { read.Add("Autopilot log"); }
            if (Has(evidence, ProvisioningChannel) && Gaps(evidence, ProvisioningChannel).Count == 0) { read.Add("provisioning log"); }
            return Set(card, CardState.NotProven, (failure != null ? failure.Text + " Device preparation" : "Set up with Windows Autopilot device preparation, which") + " has no Enrollment Status Page, so the package cannot show that every app arrived. "
                + "Required apps outside its setup list install after the desktop appears, and Company Portal shows their progress; each app's own result is in the app list."
                + (read.Count == 0 ? "" : " No errors in the " + string.Join(" and ", read) + "."));
        }
        if (!hasProfile && !anyEvents && esp.Count == 0 && skipped.Count == 0 && (present || evidence.AutopilotProfile != null))
        {
            return Set(card, CardState.NotPresent, "No Autopilot profile, no Enrollment Status Page state and no Autopilot or provisioning events: the device was not set up with Autopilot.");
        }
        if (running.Count > 0)
        {
            return Set(card, CardState.Warning, TextFormat.Count(running.Count, "Enrollment Status Page item") + " still in progress when the package was made.");
        }
        if (open.Count > 0)
        {
            return Set(card, CardState.NotProven, TextFormat.Count(open.Count, "Enrollment Status Page item") + " not completed or in an unknown state, so the package does not show that setup finished.");
        }
        if (done.Count > 0 && skipped.Count > 0)
        {
            return Set(card, CardState.NotProven, TextFormat.Count(done.Count, "Enrollment Status Page item") + " completed, but " + (skipped.Count == 1 ? "a phase is" : "both phases are")
                + " skipped, so the package cannot show that the whole setup finished.");
        }
        if (done.Count > 0)
        {
            var read = new List<string>();
            if (Has(evidence, AutopilotChannel)) { read.Add("Autopilot log"); }
            if (Has(evidence, ProvisioningChannel)) { read.Add("provisioning log"); }
            var logs = read.Count == 2 ? " and no errors in the Autopilot and provisioning logs"
                : read.Count == 1 ? " and no errors in the " + read[0] + " (the " + (read[0] == "Autopilot log" ? "provisioning log" : "Autopilot log") + " is not in the package)"
                : "; the Autopilot and provisioning logs are not in the package";
            return Set(card, CardState.Ok, "Every item the Enrollment Status Page tracked is completed (" + TextFormat.Count(done.Count, "item") + "), with none failed" + logs + ".");
        }
        if (!present && esp.Count == 0)
        {
            return Missing(card, evidence, evidence.AutopilotTraceOnly
                ? "The package has the Autopilot log only as an ETL trace, which Toolbelt does not read."
                : hasProfile ? "An Autopilot profile is present, but the package has no Autopilot or provisioning event log." : "The package has neither the Autopilot profile nor its event logs.", AutopilotChannel, ProvisioningChannel);
        }
        // A device in use keeps no tracked items: with the export's Autopilot part read and no error anywhere, nothing is open.
        var covered = evidence.Registry != null && evidence.Registry.Any(v => !v.Removed && Under(v.Key + @"\", AutopilotKey + @"\") != null);
        if (covered && skipped.Count == 0 && esp.Count == 0)
        {
            return Set(card, CardState.NotPresent, "The Enrollment Status Page tracks no setup on this device, so there is nothing to check here on a device that is already in use. No errors in the "
                + (Has(evidence, AutopilotChannel) && Has(evidence, ProvisioningChannel) ? "Autopilot and provisioning logs." : (Has(evidence, AutopilotChannel) ? "Autopilot" : "provisioning") + " log; the other log is not in the package."));
        }
        return Set(card, CardState.NotProven, skipped.Count == 2
            ? "No errors, but both Enrollment Status Page phases are skipped, so the package cannot show that setup finished."
            : "No errors, but the package does not show that setup finished: it has no completed Enrollment Status Page items.");
    }

    /// <param name="evidence">The package's evidence.</param>
    /// <param name="needsKeys">The verdict rests only on events that name an enrollment, so it is as good as the enrollment keys read.</param>
    private static AreaCard Policies(PackageEvidence evidence, out bool needsKeys)
    {
        needsKeys = false;
        var card = new AreaCard { Area = "Policies" };
        card.Coverage = Coverage(("MDM admin log", Has(evidence, AdminChannel)));
        if (!Has(evidence, AdminChannel)) { return Missing(card, evidence, NoLog(evidence, AdminChannel, "MDM admin event log"), AdminChannel); }
        var all = Channel(evidence, AdminChannel);
        // The newest event of the MDM provider itself sets the window: another writer's clock does not move it.
        var newest = all.Where(AdminEvent).Select(e => e.TimeCreatedUtc).Where(t => t.HasValue).DefaultIfEmpty().Max();
        var reference = evidence.CapturedUtc ?? newest;
        var since = reference.HasValue ? reference.Value - PolicyWindow : (DateTime?)null;
        // A failure without a time is kept (it may be recent); activity counts only when it is dated inside the window.
        var window = all.Where(e => since == null || e.TimeCreatedUtc == null || e.TimeCreatedUtc >= since && e.TimeCreatedUtc <= reference).ToList();
        var failed = window.Where(e => FailedSetting(e, evidence.NoWindowsHello))
            .Select(e => Proof(AdminChannel, e, (MdmSettingEvidence.Operation(CommandType(e)) ?? "command") + " failed on " + Short(CspUri(e)) + Detail(e)))
            .ToList();
        Add(card, failed);
        // A failure whose command Windows did not name cannot be judged: it is shown and keeps the card from OK.
        var unresolved = window.Where(e => FailedOnPolicy(e, evidence.NoWindowsHello) && MdmSettingEvidence.Operation(CommandType(e)) == null)
            .Select(e => Proof(AdminChannel, e, "A command of unknown type failed on " + Short(CspUri(e)) + Detail(e)))
            .ToList();
        Add(card, unresolved);
        var apps = window.Count(e => e.Id == 404 && e.Level is 1 or 2 && AdminEvent(e) && AppInstallation(CspUri(e)));
        if (apps > 0) { card.Proof.Add(new CardProof { Source = AdminChannel, Text = TextFormat.Count(apps, "app install command") + " failed: an app install, judged by the app diagnosis, not a failed policy." }); }
        var older = all.Count(e => since != null && e.TimeCreatedUtc < since && FailedSetting(e, evidence.NoWindowsHello));
        var office = window.Count(e => e.Id == 404 && e.Level is 1 or 2 && AdminEvent(e) && MdmSettingEvidence.OfficeInstallation(CspUri(e)));
        var hello = window.Count(e => e.Id == 404 && e.Level is 1 or 2 && AdminEvent(e) && evidence.NoWindowsHello && MdmSettingEvidence.WindowsHelloSetting(CspUri(e)));
        var warnings = window.Where(e => e.Level == 3 && AdminEvent(e)).ToList();
        if (office > 0) { card.Proof.Add(new CardProof { Source = AdminChannel, Text = TextFormat.Count(office, "Microsoft 365 Apps install command") + " failed: an app install, judged by the app diagnosis, not a failed policy." }); }
        if (hello > 0) { card.Proof.Add(new CardProof { Source = AdminChannel, Text = TextFormat.Count(hello, "Windows Hello for Business setting") + " failed on a device that cannot use it: not applicable." }); }
        if (older > 0) { card.Proof.Add(new CardProof { Source = AdminChannel, Text = TextFormat.Count(older, "older failed setting") + " from before the 7 days, not counted." }); }
        if (warnings.Count > 0)
        {
            card.Proof.Add(new CardProof { Source = AdminChannel, Text = TextFormat.Count(warnings.Count, "warning") + " in the 7 days. These are notes of Windows itself, not failed settings. By kind:" });
            foreach (var kind in warnings.GroupBy(e => e.Id).OrderByDescending(g => BitLockerKinds.Contains(g.Key)).ThenByDescending(g => g.Count()).ThenBy(g => g.Key).Take(MaxWarningKinds))
            {
                card.Proof.Add(new CardProof { Source = AdminChannel, Where = "event " + kind.Key.ToString(CultureInfo.InvariantCulture), Text = TextFormat.Count(kind.Count(), "warning") + ": " + (WarningKinds.TryGetValue(kind.Key, out var text) ? text : "open the MDM admin log for its text") + "." });
            }
        }
        var span = reference.HasValue ? " in the 7 days before " + (evidence.CapturedUtc.HasValue ? "the package was made" : "the newest event") : string.Empty;
        var bitLocker = warnings.Any(e => BitLockerKinds.Contains(e.Id)) ? " Windows also notes a difference between the device's BitLocker encryption and its policy, listed below." : string.Empty;
        if (failed.Count > 0)
        {
            return Set(card, CardState.Problem, TextFormat.Count(failed.Count, "setting") + " failed to apply (event 404)" + span + "." + bitLocker);
        }
        if (unresolved.Count > 0)
        {
            return Set(card, CardState.Warning, TextFormat.Count(unresolved.Count, "command") + " of a type Windows did not name failed on a setting" + span + ", so check whether that setting applied." + bitLocker);
        }
        if (!reference.HasValue)
        {
            return Set(card, CardState.NotProven, "No failed settings, but no event in the MDM admin log has a time, so the package cannot show recent policy activity.");
        }
        // Policies set for another enrollment say nothing about Intune's; without the keys the event's own word is enough.
        var managed = evidence.Registry == null ? null : new EnrollmentRoles(evidence.Registry);
        var activity = window.Where(e => PolicyActivity(e, managed) && e.TimeCreatedUtc.HasValue).OrderByDescending(e => e.RecordId).ToList();
        needsKeys = activity.All(e => SetBy(e).Length > 0);
        if (activity.Count == 0)
        {
            return Set(card, CardState.NotProven, "No failed settings, but the MDM admin log shows no dated policy activity" + span + ", so this proves nothing either way." + bitLocker);
        }
        Add(card, activity.Take(3).Select(e => Proof(AdminChannel, e, "Policy activity at " + e.TimeCreatedUtc.Value.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + " UTC on " + Short(PolicyName(e)) + ".")).ToList());
        return Set(card, CardState.Ok, "No failed settings" + span + ", while the log recorded " + TextFormat.Count(activity.Count, "policy event") + " in that time; the ones Windows fails on every device are left out."
            + bitLocker);
    }

    /// <summary>
    /// An informational event of the MDM provider, in its admin log, that names a setting it worked
    /// on: not an app install, and not a path Windows writes on every device. Or one of the events that
    /// say a policy was set, with its policy, its area and an enrollment in <paramref name="managed"/>
    /// (null when the package does not have the enrollment keys).
    /// </summary>
    private static bool PolicyActivity(EventText ev, EnrollmentRoles managed)
    {
        if (ev.Level is not (4 or 0) || !AdminEvent(ev)) { return false; }
        var by = SetBy(ev);
        if (managed != null && by.Length > 0 && !managed.IsManaged(by)) { return false; }
        // A policy-set event that also names a path is judged by that path too.
        return by.Length > 0 && PolicySet(ev) && CspUri(ev).Length == 0 || PolicyPath(CspUri(ev), noWindowsHello: false);
    }

    /// <summary>The enrollment a policy-set event (813, 814, 815) says asked for the policy, or empty when it names none or is another event.</summary>
    private static string SetBy(EventText ev)
        => ev.Id is 813 or 814 or 815 && Guid.TryParse((ev.Field("Message3") ?? string.Empty).Trim().Trim('{', '}'), out var id) ? id.ToString("D") : string.Empty;

    /// <summary>A policy of type int, string or binary was set (813, 814, 815), with the policy and its area in the first two fields.</summary>
    private static bool PolicySet(EventText ev)
        => ev.Id is 813 or 814 or 815 && !string.IsNullOrWhiteSpace(ev.Field("Message1")) && !string.IsNullOrWhiteSpace(ev.Field("Message2"));

    private static string PolicyName(EventText ev)
    {
        var path = CspUri(ev);
        return path.Length > 0 ? path : "policy " + ev.Field("Message1").Trim() + " in area " + ev.Field("Message2").Trim();
    }

    /// <summary>
    /// The setting's path in an event of the MDM admin log: the field CSPURI, or on newer Windows
    /// versions, whose fields are only numbered, the field of a command failure (404) that holds a path.
    /// </summary>
    private static string CspUri(EventText ev)
    {
        var named = ev.Field("CSPURI");
        if (!string.IsNullOrWhiteSpace(named)) { return named; }
        return ev.Id == 404 ? Values(ev).Select(v => v.Trim()).FirstOrDefault(v => v.StartsWith("./", StringComparison.Ordinal)) ?? string.Empty : string.Empty;
    }

    // Newer Windows versions log the type only as a number, which Microsoft does not explain.
    private static string CommandType(EventText ev) => ev.Field("CommandType") ?? ev.Field("InternalCmdType");

    private const int MaxWarningKinds = 4;

    /// <summary>The warnings that say the drive's encryption is not what the policy asks for; listed first, because the summary names them.</summary>
    private static readonly int[] BitLockerKinds = { 2900, 2903 };

    /// <summary>What the frequent warnings of the MDM provider say, after the text Windows has for the event.</summary>
    private static readonly Dictionary<int, string> WarningKinds = new()
    {
        [1928] = "a status message about an app install could not be sent to the service",
        [2750] = "Windows could not read the state of a security provider",
        [2900] = "BitLocker says that a drive does not comply with the encryption policy",
        [2903] = "the Windows drive has another BitLocker encryption type than the policy asks for",
    };

    private const string MdmProviderName = "Microsoft-Windows-DeviceManagement-Enterprise-Diagnostics-Provider";

    // The MDM provider by its exact name: a writer whose name only contains it is another writer.
    private static bool MdmProvider(EventText ev) => string.Equals((ev.Provider ?? string.Empty).Trim(), MdmProviderName, StringComparison.OrdinalIgnoreCase);

    // An event of the MDM provider in the admin log: the only writer whose failures and activity the Policies card judges.
    private static bool AdminEvent(EventText ev)
        => string.Equals(ev.Channel, AdminChannel, StringComparison.OrdinalIgnoreCase) && MdmProvider(ev);

    /// <summary>A path of the app install configuration service providers: an app, judged by the app diagnosis.</summary>
    private static bool AppInstallation(string csp)
        => csp != null && csp.IndexOf("/EnterpriseDesktopAppManagement/", StringComparison.OrdinalIgnoreCase) >= 0
            || csp.IndexOf("/EnterpriseModernAppManagement/", StringComparison.OrdinalIgnoreCase) >= 0
            || csp.IndexOf("/EnterpriseAppManagement/", StringComparison.OrdinalIgnoreCase) >= 0;

    private static AreaCard Sync(PackageEvidence evidence)
    {
        var card = new AreaCard { Area = "Sync" };
        card.Coverage = Coverage(("MDM sync log", Has(evidence, SyncChannel)), ("MDM admin log", Has(evidence, AdminChannel)))
            + " Who wrote the events cannot be checked in a package.";
        var roles = new EnrollmentRoles(evidence.Registry);
        if (!Has(evidence, SyncChannel))
        {
            // Without the sync log nothing shows whether a later sync succeeded: a queued retry is named, not judged.
            var retry = Channel(evidence, AdminChannel).Where(e => RetryEvents.Contains(e.Id) && AdminEvent(e) && (roles.IsIntuneOrUnnamed(SessionEnrollment(e)) || roles.IsLinked(SessionEnrollment(e))))
                .OrderBy(e => e.TimeCreatedUtc ?? DateTime.MinValue).LastOrDefault();
            if (retry != null)
            {
                card.Proof.Add(Proof(AdminChannel, retry, "Windows queued a retry of the sync (event " + retry.Id.ToString(CultureInfo.InvariantCulture) + "); without the sync log the package does not show whether a later sync succeeded."));
                return Set(card, CardState.NotProven, "Windows queued a retry of the sync, and the package has no readable sync log to show whether a later sync succeeded.");
            }
            return Missing(card, evidence, evidence.Gaps != null && evidence.Gaps.ContainsKey(SyncChannel)
                ? NoLog(evidence, SyncChannel, "MDM sync event log")
                : "The package has no MDM sync event log; this build's MDM diagnostics may not include it.", SyncChannel, RegistryGap);
        }
        // Only events the MDM provider wrote to the sync channel count: a session is proven by its own writer.
        var events = Channel(evidence, SyncChannel).Where(e => string.Equals(e.Channel, SyncChannel, StringComparison.OrdinalIgnoreCase) && MdmProvider(e)).ToList();
        var tls = events.Where(e => e.Level is 1 or 2 && Code(e) is uint c && TlsCodes.Contains(c))
            .Select(e => Proof(SyncChannel, e, "TLS or certificate error " + Hex(Code(e).Value) + ".")).ToList();
        var files = new List<SyncFile>();
        // Each file is its own log: record numbers of two files are never compared. Within a file the
        // newest session is the last one by record order, whatever its clock says.
        var unordered = new List<UnorderedFile>();
        foreach (var file in events.GroupBy(e => e.Source, StringComparer.OrdinalIgnoreCase))
        {
            // Record numbers order a file only when every event has its own: a missing or repeated one leaves the order unknown.
            var list = file.ToList();
            if (list.Any(e => e.RecordId <= 0) || list.Select(e => e.RecordId).Distinct().Count() != list.Count)
            {
                unordered.Add(new UnorderedFile(file.Key, list));
                continue;
            }
            var spans = SyncSessions(list.OrderBy(e => e.RecordId).ToList(), out var open);
            files.Add(new SyncFile { Spans = spans, Open = open, Throttled = list.Where(e => Code(e) == Throttled).ToList() });
        }
        // The linked enrollment's sessions are judged beside the Intune sync: they never stand in for it,
        // and their failure is never hidden by it. Another enrollment's sessions are no sync of Intune at all.
        var intune = new SyncTrack(evidence, files, unordered, roles.IsIntuneOrUnnamed, present: true);
        var linked = new SyncTrack(evidence, files, unordered, roles.IsLinked, roles.HasLinked);
        var (linkedState, linkedText) = LinkedSync(linked);

        // What the linked enrollment adds: a warning to anything but a problem, an open question to an OK.
        AreaCard Finish(CardState state, string summary)
        {
            foreach (var p in linked.Proofs("the linked declared configuration enrollment")) { card.Proof.Add(p); }
            var past = intune.Past.Concat(linked.Past).Distinct().ToList();
            if (past.Count > 0)
            {
                // The newest of each file by record order; across files only a later time makes one the latest.
                var newestOf = past.GroupBy(e => e.Source, StringComparer.OrdinalIgnoreCase).Select(g => g.OrderBy(e => e.RecordId).Last()).OrderBy(e => e.TimeCreatedUtc ?? DateTime.MinValue).ToList();
                var last = newestOf[newestOf.Count - 1];
                var ordered = newestOf.All(e => e == last || After(last, e));
                card.Proof.Add(Proof(SyncChannel, last, TextFormat.Count(past.Count, "earlier event") + " of the service asking the device to come back later (" + Hex(Throttled) + ", throttled), "
                    + (ordered ? "the latest" : "one of them") + " shown here. A later sync succeeded, so nothing needs doing."));
            }
            Add(card, tls);
            if (linkedState == CardState.Warning && state != CardState.Problem) { state = CardState.Warning; }
            if (linkedState == CardState.NotProven && state == CardState.Ok) { state = CardState.NotProven; }
            if (linkedText.Length > 0) { summary += " " + linkedText; }
            if (tls.Count > 0 && state != CardState.Problem)
            {
                state = CardState.Problem;
                summary += " TLS or certificate errors were logged too.";
            }
            return Set(card, state, summary);
        }

        var newest = intune.Newest;
        foreach (var e in intune.Unplaced.Take(3)) { card.Proof.Add(Proof(e.Channel.Length > 0 ? e.Channel : SyncChannel, e, "A sync event in " + (e.Source.Length == 0 ? "another log" : e.Source) + " has no time to place it against the newest session.")); }
        if (intune.Unordered.Count > 0)
        {
            return Finish(CardState.NotProven, "The events of " + string.Join(", ", intune.Unordered.Take(3)) + " have no record numbers of their own, so the order of its sync sessions cannot be told.");
        }
        if (intune.Uncertain)
        {
            foreach (var c in intune.Candidates.Take(3)) { card.Proof.Add(Proof(SyncChannel, c.End, "A session ended in " + (c.End.Source.Length == 0 ? "a sync log" : c.End.Source) + "; the logs do not show which session was the newest.")); }
            return Finish(CardState.NotProven, "The package has sync sessions in several logs whose order cannot be told, so the newest one is not known.");
        }
        if (newest == null)
        {
            foreach (var s in intune.Sessions.Take(3)) { card.Proof.Add(Proof(SyncChannel, s.End, "A session " + s.Why + ", so its outcome cannot be paired.")); }
            if (tls.Count > 0) { return Finish(CardState.Problem, "No complete sync session, and TLS or certificate errors were logged."); }
            return Finish(CardState.NotProven, intune.Sessions.Count > 0 ? "The sync sessions in the log overlap, so no end can be paired with its start." : "The sync log has no complete session of the Intune enrollment.");
        }
        var enrollment = newest.Enrollment;
        card.Proof.Add(Proof(SyncChannel, newest.Start, "Session started" + (enrollment.Length > 0 ? " for enrollment " + enrollment : string.Empty) + "."));
        var code = intune.Code;
        card.Proof.Add(Proof(SyncChannel, newest.End, code.HasValue ? "Session ended with " + Hex(code.Value) + "." : "Session ended without a readable result (HRESULT)."));
        foreach (var p in intune.OpenProofs()) { card.Proof.Add(p); }
        // The service asked the device to wait in the newest session itself (0x801901AD inside it, or as its
        // result), and Windows queued its own retry: the device does what Intune asked. Information while a
        // sync of this enrollment succeeded in the 24 hours before it; a warning when none did or none shows.
        if (code.HasValue && code != 0 && tls.Count == 0 && intune.Retry != null && (code == Throttled || ThrottledIn(files, newest)))
        {
            const string Waited = "Intune asked this device to wait (0x801901AD, throttled) in the newest sync session, and Windows queued its own retry.";
            var success = LastSuccess(intune.Sessions, newest);
            if (success == null)
            {
                return Finish(CardState.Warning, Waited + " The sync log shows no earlier successful session of this enrollment.");
            }
            card.Proof.Add(Proof(SyncChannel, success.End, "The last successful sync session of this enrollment ended."));
            // A newer session whose outcome is unknown says more than the wait before it.
            if (intune.Later.Count > 0) { return Finish(CardState.Warning, Waited + " A newer session started and did not finish."); }
            if (intune.Overlapping.Count > 0) { return Finish(CardState.Warning, Waited + " A newer session " + intune.Overlapping[intune.Overlapping.Count - 1].Why + ", so its outcome is unknown."); }
            var gap = newest.End.TimeCreatedUtc.Value - success.End.TimeCreatedUtc.Value;
            var at = "the last successful sync ended at " + Minute(success.End.TimeCreatedUtc.Value) + " UTC";
            return gap < TimeSpan.FromHours(24)
                ? Finish(CardState.Ok, Waited + " Nothing needs doing: " + at + ", " + Before(gap) + " before it.")
                : Finish(CardState.Warning, Waited + " No sync succeeded in the 24 hours before it: " + at + ".");
        }
        if (code == Throttled)
        {
            return Finish(CardState.Warning, "The newest complete sync session was throttled by the service (" + Hex(Throttled) + "); Windows tries again later.");
        }
        if (code == 0 && tls.Count == 0)
        {
            if (intune.Later.Count > 0) { return Finish(CardState.Warning, "The newest complete sync session ended successfully, but a newer session started and did not finish."); }
            if (intune.Overlapping.Count > 0) { return Finish(CardState.Warning, "The newest sync session that can be paired ended successfully, but a newer session " + intune.Overlapping[intune.Overlapping.Count - 1].Why + ", so its outcome is unknown."); }
            if (intune.Retry != null) { return Finish(CardState.Warning, "The newest complete sync session ended successfully, but Windows queued a retry after it."); }
            if (intune.Pending.Count > 0) { return Finish(CardState.Warning, "The newest complete sync session ended successfully, but the service throttled the device after it."); }
            return Finish(CardState.Ok, "The newest complete sync session ended successfully" + (intune.Past.Count + linked.Past.Count > 0 ? "; the service throttled earlier attempts, which is over." : "."));
        }
        if (code.HasValue)
        {
            return Finish(CardState.Problem, code == 0 ? "The newest sync session ended successfully, but TLS or certificate errors were logged." : "The newest complete sync session failed with " + Hex(code.Value) + ".");
        }
        if (intune.Later.Count > 0) { return Finish(CardState.Warning, "The newest complete sync session has no readable result, and a newer session started and did not finish."); }
        if (intune.Retry != null) { return Finish(CardState.Warning, "The newest complete sync session has no readable result, and Windows queued a retry after it."); }
        return Finish(CardState.NotProven, "The newest complete sync session has no readable result.");
    }

    /// <summary>Whether the service throttled the session itself: a 0x801901AD event between its start and end in its own file.</summary>
    private static bool ThrottledIn(List<SyncFile> files, SyncSpan session)
        => session.Start != null && files.Any(f => f.Throttled.Any(t => string.Equals(t.Source, session.End.Source, StringComparison.OrdinalIgnoreCase)
            && t.RecordId > session.Start.RecordId && t.RecordId < session.End.RecordId));

    /// <summary>
    /// The newest session of the same management before <paramref name="session"/> that ended successfully, when both
    /// have a time; null when none does. Another enrollment's success never counts: the sessions are of one track.
    /// </summary>
    private static SyncSpan LastSuccess(List<SyncSpan> sessions, SyncSpan session)
    {
        if (!session.End.TimeCreatedUtc.HasValue) { return null; }
        // Only a success of the same enrollment: an older Intune enrollment in the log says nothing about this one.
        return sessions.Where(s => s != session && !s.Ambiguous && string.Equals(s.Enrollment, session.Enrollment, StringComparison.OrdinalIgnoreCase)
                && s.End.TimeCreatedUtc.HasValue && SessionCode(s.End) == 0 && After(session.End, s.End)
                && s.End.TimeCreatedUtc <= session.End.TimeCreatedUtc)
            .OrderBy(s => s.End.TimeCreatedUtc).ThenBy(s => s.End.RecordId).LastOrDefault();
    }

    /// <summary>A span in whole minutes up to two hours, else in whole hours.</summary>
    private static string Before(TimeSpan span)
        => span.TotalMinutes < 120 ? TextFormat.Count(Math.Max(0, (long)Math.Floor(span.TotalMinutes)), "minute") : TextFormat.Count((long)Math.Floor(span.TotalHours), "hour");

    /// <summary>What the linked enrollment's sessions say: a warning, not proven, or OK with no text when there is nothing to add.</summary>
    private static (CardState State, string Text) LinkedSync(SyncTrack linked)
    {
        const string Name = "the linked declared configuration enrollment";
        if (linked.Uncertain) { return (CardState.NotProven, "The order of the sessions of " + Name + " cannot be told, so its newest one is not known."); }
        if (linked.Newest != null && linked.Code.HasValue && linked.Code != 0) { return (CardState.Warning, "The newest session of " + Name + " failed with " + Hex(linked.Code.Value) + "."); }
        if (linked.Later.Count > 0) { return (CardState.Warning, "A session of " + Name + " started and did not finish."); }
        if (linked.Retry != null) { return (CardState.Warning, "Windows queued a retry for " + Name + "."); }
        if (linked.Newest != null && !linked.Code.HasValue) { return (CardState.NotProven, "The newest session of " + Name + " has no readable result."); }
        if (linked.Pending.Count > 0) { return (CardState.Warning, "The service throttled " + Name + ", and no later session of it succeeded."); }
        if (linked.Overlapping.Count > 0) { return (CardState.NotProven, "Sessions of " + Name + " overlap others, so their outcome is not known."); }
        return (CardState.Ok, string.Empty);
    }

    /// <summary>Which enrollments of the package are Intune's, which are linked to it, and which are another management's.</summary>
    private sealed class EnrollmentRoles
    {
        private readonly HashSet<string> _intune;
        private readonly HashSet<string> _linked;
        private readonly HashSet<string> _known;

        public EnrollmentRoles(IReadOnlyList<RegValue> registry)
        {
            var keys = Enrollments(registry);
            _intune = Ids(keys.Where(e => e.IsIntune));
            _linked = Ids(keys.Where(e => e.Linked));
            _known = Ids(keys);
        }

        private static HashSet<string> Ids(IEnumerable<EnrollmentKey> keys) => new(keys.Select(e => KeyGuid(e.Key)).Where(g => g.Length > 0), StringComparer.OrdinalIgnoreCase);

        /// <summary>The package has an enrollment linked to Intune's.</summary>
        public bool HasLinked => _linked.Count > 0;

        public bool IsLinked(string id) => _linked.Contains(id);

        public bool IsManaged(string id) => _intune.Contains(id) || _linked.Contains(id);

        /// <summary>An Intune enrollment, or one the package cannot name as another management's.</summary>
        public bool IsIntuneOrUnnamed(string id)
            => id.Length == 0 || _intune.Contains(id) || _intune.Count == 0 && !_known.Contains(id);
    }

    /// <summary>A sync log whose record numbers give its events no order, with the enrollments its sessions are of.</summary>
    private sealed class UnorderedFile
    {
        public readonly string Name;
        public readonly List<string> Enrollments;

        /// <summary>An event in the file can be of any enrollment, so it leaves the order of each one open.</summary>
        public readonly bool Anyone;

        public UnorderedFile(string source, List<EventText> events)
        {
            Name = source.Length == 0 ? "a sync log" : source;
            var sessions = events.Where(e => e.Id is 208 or 209 || Code(e) == Throttled).ToList();
            var starts = sessions.Any(e => e.Id == 208);
            // An event without a name may be of any enrollment; only an end without one, and without throttling, is of a start in the file.
            Anyone = sessions.Any(e => SessionEnrollment(e).Length == 0 && (e.Id != 209 || !starts || Code(e) == Throttled));
            Enrollments = sessions.Select(SessionEnrollment).Where(id => id.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }
    }

    private sealed class SyncFile
    {
        public List<SyncSpan> Spans;
        public List<EventText> Open;
        public List<EventText> Throttled;

        /// <summary>The enrollments of the session an event was written in; one empty name when no session says.</summary>
        public IEnumerable<string> Owners(EventText e)
        {
            var own = SessionEnrollment(e);
            if (own.Length > 0) { return new[] { own }; }
            var span = Spans.FirstOrDefault(s => s.Start.RecordId <= e.RecordId && e.RecordId <= s.End.RecordId);
            if (span != null) { return span.Ambiguous ? span.Group : new HashSet<string> { span.Enrollment }; }
            var open = Open.Where(s => s.RecordId <= e.RecordId).Select(SessionEnrollment).ToList();
            return open.Count > 0 ? open : new List<string> { string.Empty };
        }
    }

    /// <summary>
    /// The sessions, retries and throttling of one management (Intune, or the enrollment linked to it)
    /// in all sync logs of the package, and which of its sessions is the newest.
    /// </summary>
    private sealed class SyncTrack
    {
        /// <summary>The newest complete session, or null; meaningless when <see cref="Uncertain"/>.</summary>
        public SyncSpan Newest { get; }

        /// <summary>The logs do not show which session is the newest, or an event cannot be placed against it.</summary>
        public bool Uncertain { get; }

        public uint? Code { get; }

        /// <summary>The newest complete session of each file.</summary>
        public List<SyncSpan> Candidates { get; } = new();

        public List<SyncSpan> Sessions { get; } = new();

        /// <summary>The logs about this management whose events have no order.</summary>
        public List<string> Unordered { get; }

        /// <summary>Events without a time to place them against the newest session.</summary>
        public List<EventText> Unplaced { get; } = new();

        /// <summary>Sessions started after the newest complete one that did not finish.</summary>
        public List<EventText> Later { get; } = new();

        public List<SyncSpan> Overlapping { get; } = new();

        public EventText Retry { get; }

        /// <summary>Throttling after the newest successful session, or without one.</summary>
        public List<EventText> Pending { get; } = new();

        /// <summary>Throttling before the newest successful session: the device came back, as the service asked.</summary>
        public List<EventText> Past { get; } = new();

        public SyncTrack(PackageEvidence evidence, List<SyncFile> files, List<UnorderedFile> unordered, Func<string, bool> mine, bool present)
        {
            Unordered = unordered.Where(f => f.Anyone && present || f.Enrollments.Any(mine)).Select(f => f.Name).ToList();
            var unfinished = new List<EventText>();
            foreach (var file in files)
            {
                var spans = file.Spans.Where(s => s.Ambiguous ? s.Group.Any(mine) : mine(s.Enrollment)).ToList();
                Sessions.AddRange(spans);
                unfinished.AddRange(file.Open.Where(e => mine(SessionEnrollment(e))));
                var last = spans.LastOrDefault(s => !s.Ambiguous);
                if (last != null) { Candidates.Add(last); }
            }
            // Across files only a time orders sessions; without one, or with two at the same time, the order is not known.
            Uncertain = Unordered.Count > 0 || Candidates.Count > 1 && (Candidates.Any(c => !c.End.TimeCreatedUtc.HasValue)
                || Candidates.GroupBy(c => c.End.TimeCreatedUtc).Any(g => g.Count() > 1 && g.Key == Candidates.Max(c => c.End.TimeCreatedUtc)));
            Newest = Candidates.OrderBy(c => c.End.TimeCreatedUtc ?? DateTime.MinValue).LastOrDefault();
            var enrollment = Newest?.Enrollment ?? string.Empty;
            // Retries of the provider for the newest session's enrollment (or one either side does not
            // name), from the sync log and the admin log alike; another enrollment's retry says nothing here.
            var retries = Channel(evidence, SyncChannel).Where(e => RetryEvents.Contains(e.Id) && MdmProvider(e) && string.Equals(e.Channel, SyncChannel, StringComparison.OrdinalIgnoreCase))
                .Concat(Channel(evidence, AdminChannel).Where(e => RetryEvents.Contains(e.Id) && AdminEvent(e)))
                .Where(e => mine(SessionEnrollment(e)) && SameEnrollment(e, enrollment)).ToList();
            var throttled = files.SelectMany(f => f.Throttled.Where(e => f.Owners(e).Any(mine))).ToList();
            if (Newest == null)
            {
                Later.AddRange(unfinished);
                Overlapping.AddRange(Sessions);
                Retry = retries.OrderBy(e => e.TimeCreatedUtc ?? DateTime.MinValue).LastOrDefault();
                Pending.AddRange(throttled);
                return;
            }
            // Older than the newest session: by its own order, or because its file has a later session that is older too.
            bool Older(EventText e) => After(Newest.End, e) || Candidates.Any(c => c != Newest && string.Equals(c.End.Source, e.Source, StringComparison.OrdinalIgnoreCase) && After(c.End, e));
            // An event in another file that nothing places against the newest session may be newer: its outcome is not known.
            if (!Uncertain)
            {
                Unplaced.AddRange(unfinished.Concat(Sessions.Where(s => s.Ambiguous).Select(s => s.End)).Concat(retries).Concat(throttled).Distinct().Where(e => !Comparable(e, Newest.End) && !Older(e)));
                Uncertain = Unplaced.Count > 0;
            }
            Code = SessionCode(Newest.End);
            Later.AddRange(unfinished.Where(e => After(e, Newest.End)));
            Overlapping.AddRange(Sessions.Where(s => s.Ambiguous && After(s.End, Newest.End)));
            var ended = Newest.End.TimeCreatedUtc;
            Retry = retries.Where(e => string.Equals(e.Channel, SyncChannel, StringComparison.OrdinalIgnoreCase) ? After(e, Newest.End) : ended.HasValue && e.TimeCreatedUtc >= ended)
                .OrderBy(e => e.TimeCreatedUtc ?? DateTime.MinValue).LastOrDefault();
            foreach (var t in throttled) { (!Uncertain && Code == 0 && Older(t) ? Past : Pending).Add(t); }
        }

        /// <summary>The lines about what is still open after the newest session.</summary>
        public IEnumerable<CardProof> OpenProofs()
        {
            foreach (var attempt in Later.Take(3)) { yield return Proof(SyncChannel, attempt, Newest == null ? "A session started and did not finish." : "A newer session started and did not finish."); }
            foreach (var s in Overlapping.Take(3)) { yield return Proof(SyncChannel, s.End, "A " + (Newest == null ? string.Empty : "newer ") + "session " + s.Why + ", so its outcome cannot be paired."); }
            if (Retry != null) { yield return Proof(Retry.Channel.Length > 0 ? Retry.Channel : SyncChannel, Retry, "Windows queued a retry of the sync (event " + Retry.Id.ToString(CultureInfo.InvariantCulture) + ")."); }
            foreach (var t in Pending.Take(3)) { yield return Proof(SyncChannel, t, "The service asked the device to come back later (" + Hex(Throttled) + ", throttled)."); }
        }

        /// <summary>All lines of a track that is judged beside another, each with whose sessions they are.</summary>
        public IEnumerable<CardProof> Proofs(string whose)
        {
            var lines = new List<CardProof>();
            if (Uncertain)
            {
                lines.AddRange(Candidates.Take(3).Select(c => Proof(SyncChannel, c.End, "A session ended; the logs do not show which session was the newest.")));
                lines.AddRange(Unplaced.Take(3).Select(e => Proof(e.Channel.Length > 0 ? e.Channel : SyncChannel, e, "A sync event has no time to place it against the newest session.")));
            }
            else
            {
                if (Newest != null) { lines.Add(Proof(SyncChannel, Newest.End, "The newest session ended " + (Code.HasValue ? "with " + Hex(Code.Value) : "without a readable result") + ".")); }
                lines.AddRange(OpenProofs());
            }
            foreach (var line in lines) { line.Text = "For " + whose + ": " + char.ToLowerInvariant(line.Text[0]) + line.Text.Substring(1); }
            return lines;
        }
    }

    /// <summary>The session's result: the end event's HRESULT, as the device's own sync reads it.</summary>
    private static uint? SessionCode(EventText end)
    {
        return Number(end.Field("HRESULT"));
    }

    /// <summary>Whether <paramref name="later"/> comes after <paramref name="earlier"/>: by record in one file, by time across files.</summary>
    private static bool After(EventText later, EventText earlier)
        => string.Equals(later.Source, earlier.Source, StringComparison.OrdinalIgnoreCase)
            ? later.RecordId > earlier.RecordId
            : later.TimeCreatedUtc.HasValue && earlier.TimeCreatedUtc.HasValue && later.TimeCreatedUtc > earlier.TimeCreatedUtc;

    // Two events can be ordered: by record in one file, by a different time across files.
    private static bool Comparable(EventText a, EventText b)
        => string.Equals(a.Source, b.Source, StringComparison.OrdinalIgnoreCase) || a.TimeCreatedUtc.HasValue && b.TimeCreatedUtc.HasValue && a.TimeCreatedUtc != b.TimeCreatedUtc;

    private static string KeyGuid(string key)
    {
        var last = key.Substring(key.LastIndexOf('\\') + 1).Trim('{', '}');
        return Guid.TryParse(last, out var id) ? id.ToString("D") : string.Empty;
    }

    private sealed class SyncSpan
    {
        public EventText Start;
        public EventText End;

        /// <summary>How many sessions were open when the end came, or were open since the last time none was.</summary>
        public int Starts;

        /// <summary>The enrollments of all sessions that were open together, this one included.</summary>
        public HashSet<string> Group;

        /// <summary>The enrollment the start or the end names, or empty.</summary>
        public string Enrollment = string.Empty;

        /// <summary>The end cannot be tied to one start: sessions overlapped, or its start and end name different enrollments.</summary>
        public bool Ambiguous;

        /// <summary>Why an ambiguous session cannot be paired.</summary>
        public string Why => Starts > 1 ? "ended while " + TextFormat.Count(Starts, "session") + " were open" : "names another enrollment at its end than at its start";
    }

    /// <summary>
    /// One pass over one file's sync log in record order. A start (208) opens a session; an end
    /// (209) closes one open session. When more than one session is open, every end is ambiguous
    /// until none is open again: an end is never paired by guessing. Starts left open at the end of
    /// the log are unfinished.
    /// </summary>
    private static List<SyncSpan> SyncSessions(List<EventText> events, out List<EventText> unfinished)
    {
        var spans = new List<SyncSpan>();
        var open = new List<EventText>();
        var overlap = 0;
        var group = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in events)
        {
            if (e.Id == 208)
            {
                open.Add(e);
                group.Add(SessionEnrollment(e));
                overlap = Math.Max(overlap, open.Count);
                continue;
            }
            if (e.Id != 209 || open.Count == 0) { continue; }
            var start = open[0];
            open.RemoveAt(0);
            string from = SessionEnrollment(start), to = SessionEnrollment(e);
            if (to.Length > 0) { group.Add(to); }
            spans.Add(new SyncSpan
            {
                Start = start, End = e, Starts = overlap, Group = group, Enrollment = from.Length > 0 ? from : to,
                Ambiguous = overlap > 1 || from.Length > 0 && to.Length > 0 && !string.Equals(from, to, StringComparison.OrdinalIgnoreCase),
            });
            if (open.Count == 0)
            {
                overlap = 0;
                group = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            }
        }
        unfinished = open;
        return spans;
    }

    /// <summary>Whether an event may belong to an enrollment: it names the same one, or one side names none.</summary>
    private static bool SameEnrollment(EventText e, string enrollment)
    {
        var other = SessionEnrollment(e);
        return enrollment.Length == 0 || other.Length == 0 || string.Equals(other, enrollment, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The enrollment a sync event names in its first message field, without braces, or empty.</summary>
    private static string SessionEnrollment(EventText ev)
    {
        var text = (ev.Field("Message1") ?? string.Empty).Trim().Trim('{', '}');
        return Guid.TryParse(text, out var id) ? id.ToString("D") : string.Empty;
    }

    /// <summary>A failed setting by the same rules as the device report: 404 at error level with a known command, without the paths Windows fails on every device.</summary>
    /// <param name="ev">An event of the MDM admin log.</param>
    /// <param name="noWindowsHello">The device cannot use Windows Hello for Business.</param>
    public static bool FailedSetting(EventText ev, bool noWindowsHello)
        => FailedOnPolicy(ev, noWindowsHello) && MdmSettingEvidence.Operation(CommandType(ev)) != null;

    // A failure (404, critical or error) on a path the Policies card judges: one rule for failures and activity.
    private static bool FailedOnPolicy(EventText ev, bool noWindowsHello)
        => ev != null && ev.Id == 404 && ev.Level is 1 or 2 && AdminEvent(ev) && PolicyPath(CspUri(ev), noWindowsHello);

    /// <summary>A setting the Policies card judges: named, not written by Windows on every device, not an app install, and applicable.</summary>
    private static bool PolicyPath(string csp, bool noWindowsHello)
        => !string.IsNullOrWhiteSpace(csp) && !MdmSettingEvidence.KnownHarmless(csp) && !MdmSettingEvidence.OfficeInstallation(csp) && !AppInstallation(csp)
            && !(noWindowsHello && MdmSettingEvidence.WindowsHelloSetting(csp));

    private sealed class EnrollmentKey
    {
        public string Key = string.Empty;
        public string Provider = string.Empty;
        public string State = string.Empty;

        public bool IsIntune => string.Equals(Provider, "MS DM Server", StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// The second enrollment Windows makes for declared configuration beside an active Intune
        /// enrollment. It is recognised by its provider and by its place in Windows' own list of
        /// declared configuration enrollments, both: either alone proves nothing.
        /// </summary>
        public bool Linked;
    }

    private static List<EnrollmentKey> Enrollments(IReadOnlyList<RegValue> registry)
    {
        var keys = new Dictionary<string, EnrollmentKey>(StringComparer.OrdinalIgnoreCase);
        if (registry == null) { return keys.Values.ToList(); }
        foreach (var value in registry)
        {
            var rest = value.Removed ? null : Under(value.Key, EnrollmentsKey);
            if (string.IsNullOrEmpty(rest) || rest.IndexOf('\\') >= 0 || !Guid.TryParse(rest, out _)) { continue; }
            if (!keys.TryGetValue(value.Key, out var key)) { keys[value.Key] = key = new EnrollmentKey { Key = value.Key }; }
            if (string.Equals(value.Name, "ProviderID", StringComparison.OrdinalIgnoreCase)) { key.Provider = value.Data; }
            if (string.Equals(value.Name, "EnrollmentState", StringComparison.OrdinalIgnoreCase)) { key.State = FirstWord(value.Data); }
        }
        if (keys.Values.Any(k => k.IsIntune && k.State == "1"))
        {
            var declared = new HashSet<string>(registry.Where(v => !v.Removed).Select(v => Below(v.Key, DeclaredEnrollmentsKey)).Where(g => g.Length > 0), StringComparer.OrdinalIgnoreCase);
            foreach (var key in keys.Values)
            {
                key.Linked = key.State == "1" && string.Equals(key.Provider, "Microsoft Device Management", StringComparison.OrdinalIgnoreCase) && declared.Contains(KeyGuid(key.Key));
            }
        }
        return keys.Values.Where(k => k.Provider.Length > 0 || k.State.Length > 0).ToList();
    }

    /// <summary>The enrollment ID right below a key, or empty.</summary>
    private static string Below(string key, string parent)
    {
        var rest = Under(key, parent);
        return rest == null ? string.Empty : KeyGuid(rest.Split('\\')[0]);
    }

    /// <summary>What follows <paramref name="path"/> in a key of the machine's hive, or null for a key elsewhere.</summary>
    private static string Under(string key, string path)
    {
        var at = key.IndexOf('\\');
        return at > 0 && key.Substring(0, at).ToUpperInvariant() is "HKEY_LOCAL_MACHINE" or "HKLM" && string.Compare(key, at, path, 0, path.Length, StringComparison.OrdinalIgnoreCase) == 0
            ? key.Substring(at + path.Length)
            : null;
    }

    // LEFT OUT only when nothing of the area was found and nothing of it failed to read.
    private static AreaCard Missing(AreaCard card, PackageEvidence evidence, string summary, params string[] sources)
        => evidence.MdmDiagnosticsLeftOut && (evidence.Gaps == null || !sources.Concat(new[] { MdmGap, PackageGap }).Any(evidence.Gaps.ContainsKey))
            ? Set(card, CardState.LeftOut, "The MDM diagnostics were left out of this package.")
            : Set(card, CardState.NotProven, summary);

    /// <summary>The words for a log the package has not got: absent, or present but not readable.</summary>
    private static string NoLog(PackageEvidence evidence, string channel, string name)
        => evidence.Gaps != null && evidence.Gaps.ContainsKey(channel)
            ? "The package's " + name + " could not be read."
            : "The package has no " + name + ".";

    private static AreaCard Set(AreaCard card, CardState state, string summary)
    {
        card.State = state;
        card.Summary = summary;
        return card;
    }

    private static string Coverage(params (string Name, bool Present)[] parts)
    {
        var read = parts.Where(p => p.Present).Select(p => p.Name).ToList();
        var missing = parts.Where(p => !p.Present).Select(p => p.Name).ToList();
        return (read.Count > 0 ? "Read: " + string.Join(", ", read) + "." : "Read: nothing.")
            + (missing.Count > 0 ? " Not in the package: " + string.Join(", ", missing) + "." : string.Empty);
    }

    private sealed class EspState
    {
        public string Key = string.Empty;
        public string Category = string.Empty;
        public string Item = string.Empty;
        public string State = string.Empty;
    }

    /// <summary>
    /// The Enrollment Status Page's tracked items for the device (InstallationState: 1 not
    /// installed, 2 in progress, or not required for device preparation, 3 completed, 4 error).
    /// </summary>
    private static List<EspState> EspStates(IReadOnlyList<RegValue> registry)
    {
        var list = new List<EspState>();
        if (registry == null) { return list; }
        foreach (var value in registry)
        {
            if (value.Removed || !string.Equals(value.Name, "InstallationState", StringComparison.OrdinalIgnoreCase)) { continue; }
            var rest = Under(value.Key, EspKey);
            if (rest == null) { continue; }
            var parts = rest.Split('\\');
            if (parts.Length < 2) { continue; }
            list.Add(new EspState
            {
                Key = value.Key,
                Category = string.Join("\\", parts.Skip(1).Take(parts.Length - 2)),
                Item = parts[parts.Length - 1],
                State = FirstWord(value.Data),
            });
        }
        return list;
    }

    /// <summary>
    /// The values of the device preparation key itself, or of <paramref name="key"/> below it, as the export leaves them: read in order, a
    /// later entry replaces a value, and a removed value or a removed key (the key or one above it)
    /// takes them away. A key without values is listed in an export as an entry without a type: it is
    /// not a value, so it is left out. Keys below are not read, as on the device.
    /// </summary>
    private static List<RegValue> DevicePreparationValues(IReadOnlyList<RegValue> registry, string key = MdmSettingEvidence.DevicePreparationKey)
    {
        var values = new Dictionary<string, RegValue>(StringComparer.OrdinalIgnoreCase);
        if (registry == null) { return new List<RegValue>(); }
        var own = key + @"\";
        foreach (var v in registry)
        {
            var path = Under(v.Key, @"\");
            if (path == null) { continue; }
            if (v.RemovedKey && own.StartsWith(path.TrimEnd('\\') + @"\", StringComparison.OrdinalIgnoreCase)) { values.Clear(); continue; }
            if (!string.Equals(path.TrimEnd('\\'), key, StringComparison.OrdinalIgnoreCase)) { continue; }
            if (v.Removed) { values.Remove(v.Name); continue; }
            if (v.Kind.Length == 0) { continue; }
            values.Remove(v.Name);
            values[v.Name] = v;
        }
        return values.Values.ToList();
    }

    /// <summary>What device preparation kept about a setup that failed, or null.</summary>
    private static PreparationFailure FailedPreparation(PackageEvidence evidence, List<RegValue> preparation)
    {
        string Data(IEnumerable<RegValue> values, string name) => values.LastOrDefault(v => !v.Unclosed && string.Equals(v.Name, name, StringComparison.OrdinalIgnoreCase))?.Data;
        return MdmSettingEvidence.FailedPreparation(Data(preparation, "PageStatus"), Data(preparation, "PageEnabled"), Data(preparation, "PageErrorCode"),
            Data(DevicePreparationValues(evidence.Registry, MdmSettingEvidence.DevicePreparationProviderKey), "EndTimeInUtc"), evidence.CapturedUtc);
    }

    /// <summary>The FirstSync values of an Intune enrollment that skip an ESP phase (0xffffffff).</summary>
    private static List<string> SkippedPhases(IReadOnlyList<RegValue> registry)
    {
        if (registry == null) { return new List<string>(); }
        return registry.Where(v => !v.Removed && Under(v.Key, EnrollmentsKey) != null
                && v.Key.EndsWith(@"\FirstSync", StringComparison.OrdinalIgnoreCase)
                && (string.Equals(v.Name, "SkipDeviceStatusPage", StringComparison.OrdinalIgnoreCase) || string.Equals(v.Name, "SkipUserStatusPage", StringComparison.OrdinalIgnoreCase))
                && (v.Data.IndexOf("0xffffffff", StringComparison.OrdinalIgnoreCase) >= 0 || FirstWord(v.Data) == "4294967295"))
            .Select(v => v.Key + @"\" + v.Name).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static string FirstWord(string data)
    {
        var text = (data ?? string.Empty).Trim();
        var space = text.IndexOf(' ');
        return space > 0 ? text.Substring(0, space) : text;
    }

    /// <summary>
    /// Microsoft Entra ID codes about the device's own authentication (DeviceAuthenticationFailed,
    /// DeviceAuthenticationRequired, DeviceInformationNotProvided, KeyNotFound, a disabled device).
    /// This check does not count any other AADSTS code against the enrollment.
    /// </summary>
    private static readonly string[] DeviceCodes = { "AADSTS50155", "AADSTS50097", "AADSTS50187", "AADSTS135010", "AADSTS135011" };

    /// <summary>The error events of one AADSTS code in the sign-in log.</summary>
    private sealed class SignInGroup
    {
        public string Code { get; set; } = string.Empty;
        public bool Device { get; set; }
        public List<EventText> Events { get; } = new();

        public CardProof ToProof(string prefix, string since = null)
        {
            // Record numbers start again in another log file, so the time decides which event is the latest.
            var latest = Events.OrderBy(e => e.TimeCreatedUtc ?? DateTime.MinValue).ThenBy(e => e.RecordId).Last();
            var sources = Events.Select(e => e.Source).Distinct(StringComparer.OrdinalIgnoreCase).Count();
            var first = Events.Min(e => e.RecordId);
            var last = Events.Max(e => e.RecordId);
            var where = sources > 1
                ? "record " + Number(latest.RecordId) + " of " + latest.Source + ", the latest in " + TextFormat.Count(sources, "log file")
                : first == last ? "record " + Number(first) : "records " + Number(first) + " to " + Number(last);
            return new CardProof
            {
                Source = AadChannel,
                Where = where,
                Text = prefix + Code + ", " + TextFormat.Count(Events.Count, "event")
                    + (since == null ? string.Empty : ", the latest at " + Minute(latest.TimeCreatedUtc.Value) + " UTC; " + since) + ". Latest: " + Short(TextWith(latest, Code)),
            };
        }

        private static string Number(long value) => value.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// The level 1 and 2 events of the sign-in log that carry an AADSTS code, one group per code: device
    /// codes first, then the most frequent. An event with several codes is in the group of each.
    /// </summary>
    private static List<SignInGroup> SignInErrors(PackageEvidence evidence)
    {
        var groups = new Dictionary<string, SignInGroup>(StringComparer.OrdinalIgnoreCase);
        foreach (var ev in Channel(evidence, AadChannel).Where(e => e.Level is 1 or 2))
        {
            foreach (var code in AadstsCodes(ev))
            {
                if (!groups.TryGetValue(code, out var group))
                {
                    group = new SignInGroup { Code = code, Device = DeviceCodes.Contains(code, StringComparer.OrdinalIgnoreCase) };
                    groups[code] = group;
                }
                group.Events.Add(ev);
            }
        }
        return groups.Values.OrderByDescending(g => g.Device).ThenByDescending(g => g.Events.Count).ThenBy(g => g.Code, StringComparer.Ordinal).ToList();
    }

    /// <summary>The number of events in the groups; an event with several codes counts once.</summary>
    private static int CountEvents(IEnumerable<SignInGroup> groups) => groups.SelectMany(g => g.Events).Distinct().Count();

    private static IEnumerable<string> Values(EventText ev) => (ev.Fields ?? Array.Empty<KeyValuePair<string, string>>()).Select(f => f.Value ?? string.Empty);

    /// <summary>The event's first field text that holds the code.</summary>
    private static string TextWith(EventText ev, string code) => Values(ev).FirstOrDefault(v => CodesIn(v).Contains(code, StringComparer.Ordinal)) ?? string.Empty;

    /// <summary>The different AADSTS codes in all fields of an event; "AADSTS" alone only when no digits follow it anywhere.</summary>
    private static List<string> AadstsCodes(EventText ev)
    {
        var codes = Values(ev).SelectMany(CodesIn).Distinct(StringComparer.Ordinal).ToList();
        if (codes.Count > 1) { codes.Remove(Aadsts); }
        return codes;
    }

    private const string Aadsts = "AADSTS";

    /// <summary>Every "AADSTS" in a text with the digits after it.</summary>
    private static IEnumerable<string> CodesIn(string text)
    {
        var at = text.IndexOf(Aadsts, StringComparison.OrdinalIgnoreCase);
        while (at >= 0)
        {
            var start = at + Aadsts.Length;
            var end = start;
            while (end < text.Length && end - start < 9 && text[end] >= '0' && text[end] <= '9') { end++; }
            yield return Aadsts + text.Substring(start, end - start);
            at = text.IndexOf(Aadsts, end, StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>
    /// What dsregcmd, of the device and of the user, says about its test of the device's sign-in. "FAILED"
    /// with an error means that the test could not run, which says nothing about the device.
    /// </summary>
    private static (bool Succeeded, bool Failed, DateTime? SucceededUtc, List<CardProof> Proof) DeviceAuth(PackageEvidence evidence)
    {
        var succeeded = false;
        var failed = false;
        DateTime? when = null;
        var proof = new List<CardProof>();
        // The user's file says when the package was saved, which can be later than its test ran: only the device's has a time.
        foreach (var (source, fields, utc) in new[] { ("dsregcmd_status.txt", evidence.Dsreg, evidence.DsregUtc), ("dsregcmd_status_user.txt", evidence.DsregUser, (DateTime?)null) })
        {
            if (fields == null || !fields.TryGetValue("DeviceAuthStatus", out var raw) || string.IsNullOrWhiteSpace(raw)) { continue; }
            var value = raw.Trim();
            var notRun = value.StartsWith("FAILED", StringComparison.OrdinalIgnoreCase) && value.IndexOf("ERROR", StringComparison.OrdinalIgnoreCase) >= 0;
            var success = string.Equals(value, "SUCCESS", StringComparison.OrdinalIgnoreCase);
            succeeded |= success;
            if (success) { when ??= utc; }
            failed |= !notRun && value.StartsWith("FAILED", StringComparison.OrdinalIgnoreCase);
            proof.Add(new CardProof { Source = source, Where = "DeviceAuthStatus", Text = "Device authentication: " + Short(value) + (notRun ? " (the test could not run)." : ".") });
        }
        return (succeeded, failed, when, proof);
    }

    /// <summary>What an OK card adds about the sign-in errors it did not count against the enrollment; empty when there are none.</summary>
    private static string SignInNote(List<SignInGroup> device, List<SignInGroup> other, int shown, bool earlier)
    {
        var text = string.Empty;
        if (device.Count > 0)
        {
            text += " The sign-in log has " + TextFormat.Count(CountEvents(device), (earlier ? "earlier " : string.Empty) + "device sign-in error event")
                + (earlier ? ", from before dsregcmd showed device authentication working." : "; dsregcmd shows device authentication working.");
        }
        if (other.Count > 0)
        {
            var listed = shown == 0 ? string.Empty : shown < other.Count ? ", the " + shown.ToString(CultureInfo.InvariantCulture) + " most frequent listed below" : ", listed below";
            text += " The sign-in log has " + TextFormat.Count(CountEvents(other), "other sign-in error event")
                + " (" + TextFormat.Count(other.Count, "code") + listed + "); this check does not count them against the enrollment, because their codes are not among those of the device's own sign-in.";
        }
        return text;
    }

    private static string Minute(DateTime utc) => utc.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

    private static string Hex(uint code) => "0x" + code.ToString("X8", CultureInfo.InvariantCulture);

    private static bool Has(PackageEvidence evidence, string channel) => evidence.Events != null && evidence.Events.ContainsKey(channel);

    private static IReadOnlyList<EventText> Channel(PackageEvidence evidence, string channel)
        => evidence.Events != null && evidence.Events.TryGetValue(channel, out var list) && list != null ? list : Array.Empty<EventText>();

    private static void Add(AreaCard card, List<CardProof> proof)
    {
        foreach (var p in proof)
        {
            if (card.Proof.Count >= MaxProof) { break; }
            card.Proof.Add(p);
        }
    }

    private static CardProof Proof(string channel, EventText ev, string text) => new()
    {
        Source = channel,
        Where = "record " + ev.RecordId.ToString(CultureInfo.InvariantCulture),
        Text = text,
    };

    private static string Detail(EventText ev)
    {
        var code = Code(ev);
        return code.HasValue && code.Value != 0 ? " (" + Hex(code.Value) + ")." : ".";
    }

    private static string Short(string text, int length = 300)
    {
        var value = (text ?? string.Empty).Trim();
        return value.Length <= length ? value : value.Substring(0, length) + " ...";
    }

    /// <summary>The event's status code from HRESULT, ErrorCode or Status, in hex (0x...) or decimal.</summary>
    private static uint? Code(EventText ev)
    {
        // A command failure (404) of a newer Windows version has its result in a field named by its type.
        foreach (var name in ev.Id == 404 ? FailureCodeFields : CodeFields)
        {
            if (Number(ev.Field(name)) is uint code) { return code; }
        }
        return null;
    }

    // A status code in hex (0x...), or in decimal with or without a sign; null for anything else.
    private static uint? Number(string value)
    {
        var text = (value ?? string.Empty).Trim();
        if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            && uint.TryParse(text.Substring(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var hex)) { return hex; }
        if (int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var signed)) { return unchecked((uint)signed); }
        return uint.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var plain) ? plain : null;
    }
}

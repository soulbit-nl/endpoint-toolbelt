using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml;

namespace EndpointToolbelt.Engine.Ime;

/// <summary>One Microsoft 365 Apps installation that Intune sent through the Office CSP, as the device holds it.</summary>
public sealed class OfficeAppRow
{
    /// <summary>The installation's id: the name of its node and of its record key.</summary>
    public string Id { get; set; } = "";

    /// <summary>The CSP's Status (0 succeeded, 997 in progress, any other value a failure); null when it was not there.</summary>
    public int? Status { get; set; }

    /// <summary>The CSP's FinalStatus (70 succeeded, 60 failed); null while a run goes on or when it was not there.</summary>
    public int? FinalStatus { get; set; }

    /// <summary>The configuration removes Office (a Remove element) and adds no product.</summary>
    public bool Removal { get; set; }

    /// <summary>Click-to-Run has every product the configuration adds (false when it adds none).</summary>
    public bool ProductsInstalled { get; set; }

    /// <summary>The version Click-to-Run reports, when it has the products; '' otherwise.</summary>
    public string Version { get; set; } = "";

    /// <summary>The status as a code: the decimal number, or 0x and eight hex digits for an HRESULT; '' for none or success.</summary>
    public string Code { get; set; } = "";

    public string Verdict { get; set; } = "";
    public string State { get; set; } = "";

    /// <summary>A download problem (the Office Deployment Tool could not be downloaded).</summary>
    public bool Download { get; set; }

    /// <summary>Failed MDM commands on this installation in the last 7 days (the MDM admin log), and the first and newest of them.</summary>
    public int Failures { get; set; }
    public DateTime? FirstFailureUtc { get; set; }
    public DateTime? LastFailureUtc { get; set; }

    /// <summary>Intune sends this installation again and again, while it succeeded or is running with Office already installed.</summary>
    public bool Repeats { get; set; }

    /// <summary>
    /// Add commands on this installation in the last 7 days that the device answered with 0x82AA0002 (the node already
    /// exists): the answer to an Add of an installation the device already has, not a failure, so not in Failures.
    /// </summary>
    public int AlreadyExists { get; set; }

    /// <summary>The record says the run succeeded, failed or goes on (set by Judge).</summary>
    public bool Succeeded { get; set; }
    public bool Failed { get; set; }
    public bool Running { get; set; }

    /// <summary>A failed run's status in words ("ERROR_COMPLETING_SCENARIO (status 17002)"); '' when it did not fail.</summary>
    public string Failure { get; set; } = "";

    /// <summary>
    /// The device's other installation records, folded into this one row: how many, each as "installation id: state"
    /// for IT, the status in words of the newest one that failed (and whether that one is a removal), and whether one runs.
    /// </summary>
    public int Others { get; set; }
    public string OtherState { get; set; } = "";
    public string OtherFailed { get; set; } = "";
    public bool OtherFailedRemoval { get; set; }
    public bool OtherRunning { get; set; }

    /// <summary>
    /// Office is installed on the device by another record (an installation that succeeded and whose products
    /// Click-to-Run has), with the version Click-to-Run reports: set when this row is not that installation.
    /// </summary>
    public bool OfficeInstalled { get; set; }
    public string OfficeVersion { get; set; } = "";

    /// <summary>When the record was last written (UTC); null when unknown.</summary>
    public DateTime? ObservedUtc { get; set; }
}

public sealed class OfficeAppReadout
{
    /// <summary>The Office CSP's records could be read (the key exists).</summary>
    public bool Present { get; set; }

    /// <summary>One row for the device: the installation records judged together (see <see cref="OfficeApps.Combine"/>).</summary>
    public List<OfficeAppRow> Rows { get; } = new();

    /// <summary>How many installation records the device holds (read, at most <see cref="OfficeApps.MaxRows"/>).</summary>
    public int Records { get; set; }

    /// <summary>The MDM admin log could be read for the failed commands.</summary>
    public bool LogRead { get; set; }
}

/// <summary>One Office CSP status in words: its name, what it means, the step token, the user's step and IT's.</summary>
public sealed class OfficeCode
{
    public OfficeCode(string name, string meaning, string next, string step, string support)
    {
        Name = name;
        Meaning = meaning;
        Next = next;
        Step = step;
        Support = support;
    }

    public string Name { get; }
    public string Meaning { get; }

    /// <summary>"it", "wait", "connectivity", "restart" or "none" (the app's step tokens).</summary>
    public string Next { get; }

    public string Step { get; }
    public string Support { get; }
}

/// <summary>
/// Microsoft 365 Apps as Intune installs it: through the Office CSP on the MDM channel, not through the
/// Intune Management Extension. Read-only.
/// <para>
/// Sources: Microsoft Learn, "Office CSP" (the nodes ./Device/Vendor/MSFT/Office/Installation/{id} with Install,
/// Status and FinalStatus; Status 0 succeeded, 997 in progress, and the table of failure statuses; FinalStatus is
/// removed when a run starts and written at its end, 70 when it succeeded and 60 when it failed). The device keeps
/// each installation's record under HKLM\SOFTWARE\Microsoft\OfficeCSP\{id}: the configuration XML as its default
/// value, with Status and FinalStatus. Click-to-Run's own configuration
/// (HKLM\SOFTWARE\Microsoft\Office\ClickToRun\Configuration: ProductReleaseIds, VersionToReport) says which
/// products are installed. The MDM admin log (DeviceManagement-Enterprise-Diagnostics-Provider/Admin) records a
/// failed command on the installation's node each time the MDM client sends it again; an Add that the device answers
/// with 0x82AA0002 (the node already exists) is how it answers an installation it already has, on any CSP, and is no
/// failure.
/// </para>
/// <para>
/// The configuration XML is read for its product IDs only (under Add, and whether it removes Office); its other
/// values (such as a source path or a shared computer setting) are never kept or shown.
/// </para>
/// </summary>
public static class OfficeApps
{
    internal const string RecordsKey = @"SOFTWARE\Microsoft\OfficeCSP";
    internal const string ClickToRunKey = @"SOFTWARE\Microsoft\Office\ClickToRun\Configuration";

    /// <summary>The name Intune gives the app.</summary>
    public const string Name = "Microsoft 365 Apps";

    /// <summary>The most installations listed (a device has one or two).</summary>
    public const int MaxRows = 10;

    /// <summary>From how many failed commands in 7 days on an installation that succeeded the device counts as sending it again.</summary>
    public const int RepeatThreshold = 3;

    /// <summary>
    /// The failed commands must go on: the newest within this time before the reading, so failures that came before
    /// a later success and then stopped do not count.
    /// </summary>
    public static readonly TimeSpan RepeatRecent = TimeSpan.FromHours(24);

    /// <summary>
    /// The failed commands must span at least this long, more than one run of the installation takes, so the errors of one
    /// long run (an update of an installed Office) do not count; Intune sends again at its syncs, hours apart.
    /// </summary>
    public static readonly TimeSpan RepeatSpan = TimeSpan.FromHours(12);

    /// <summary>A running record (997) decides the device's row only when it was written within this time; an older one is stale.</summary>
    public static readonly TimeSpan RunningRecent = TimeSpan.FromHours(24);

    /// <summary>The MDM answer to an Add on a node that already exists.</summary>
    public const string AlreadyExistsCode = "0x82AA0002";

    private const int MaxEvents = 2000;
    private static readonly int[] ErrorLevels = { 1, 2 };

    private static readonly Regex IdPattern = new(@"\A[A-Za-z0-9{}-]{1,64}\z", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    private static readonly Regex AddCommand = new(@"\A(?:Replace or )?Add(?:\s*\(.*\))?\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    private static readonly Regex InstallationPath =
        new(@"^\./(?:Device/|User/)?Vendor/MSFT/Office/Installation/([A-Za-z0-9{}-]{1,64})(?:/|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    /// <summary>An installation's id in a CSP path (./Vendor/MSFT/Office/Installation/{id}/...), or null.</summary>
    public static string InstallationId(string path)
    {
        if (string.IsNullOrEmpty(path) || path.Length > 1024) { return null; }
        var m = InstallationPath.Match(path);
        return m.Success ? m.Groups[1].Value : null;
    }

    public static bool IsId(string id) => !string.IsNullOrEmpty(id) && IdPattern.IsMatch(id);

    /// <summary>
    /// The event is an Add (or "Replace or Add") command that the device answered with 0x82AA0002, the node already
    /// exists: the answer to an Add of something the device already has, which the MDM admin log records as a
    /// command failure for every CSP, not a failed installation.
    /// </summary>
    public static bool IsAlreadyExistsAnswer(MdmEvent e)
    {
        if (e == null) { return false; }
        var exists = false;
        var add = false;
        foreach (var value in e.Values)
        {
            var text = (value ?? "").Trim();
            if (text.Length == 0 || text.Length > 64) { continue; }
            if (IsAlreadyExistsCode(text)) { exists = true; }
            else if (AddCommand.IsMatch(text)) { add = true; }
        }
        return exists && add;
    }

    /// <summary>0x82AA0002 as the log may write it: with or without 0x (any case), or as a signed or unsigned decimal.</summary>
    internal static bool IsAlreadyExistsCode(string text)
    {
        text = (text ?? "").Trim();
        if (text.Length == 0) { return false; }
        var hex = text.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? text.Substring(2) : text;
        if (string.Equals(hex, AlreadyExistsCode.Substring(2), StringComparison.OrdinalIgnoreCase)) { return true; }
        return long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number)
            && (number == 0x82AA0002L || number == unchecked((int)0x82AA0002));
    }

    private const string ItStep = "Copy details for IT and send it to your IT support.";
    private const string NextSync = " Intune sends the installation again at a next sync.";

    /// <summary>The failure statuses of Microsoft's table (Office CSP, "Status code"), in words with a step each.</summary>
    internal static readonly IReadOnlyDictionary<long, OfficeCode> Codes = new Dictionary<long, OfficeCode>
    {
        [13] = new("ERROR_INVALID_DATA", "the signature of the downloaded Office Deployment Tool could not be verified.", "it", ItStep,
            "Check that the device downloads the Office Deployment Tool unchanged: a proxy or TLS inspection on the way can break its signature."),
        [1460] = new("ERROR_TIMEOUT", "the Office Deployment Tool could not be downloaded.", "connectivity", "Run Check Microsoft connections." + NextSync,
            "Check the network path to the Office content delivery network (proxy, VPN, firewall)."),
        [1602] = new("ERROR_INSTALL_USEREXIT", "the installation was canceled.", "wait", "Let the installation run when it starts again." + NextSync, ""),
        [1603] = new("ERROR_INSTALL_FAILURE", "a check before the installation failed: an MSI version of Office (2016 or older) is installed, or the installed Office has the other architecture (32-bit or 64-bit).", "it", ItStep,
            "Remove the MSI version of Office, or make the architecture in the Microsoft 365 Apps configuration match the Office on the device."),
        [17000] = new("ERROR_PROCESSPOOL_INITIALIZATION", "the Click-to-Run client could not start.", "restart", "Restart the device." + NextSync,
            "If it repeats after a restart, check the Microsoft Office Click-to-Run service and its logs."),
        [17001] = new("ERROR_QUEUE_SCENARIO", "the Click-to-Run client could not queue the installation.", "restart", "Restart the device." + NextSync,
            "If it repeats after a restart, check the Microsoft Office Click-to-Run service and its logs."),
        [17002] = new("ERROR_COMPLETING_SCENARIO", "the installation could not finish: it was canceled by the user or by another installation, the disk ran out of space, or a language is not known.", "it", ItStep,
            "Check the free space on the system drive, other Office installations at the same time, and the languages in the Microsoft 365 Apps configuration."),
        [17003] = new("ERROR_ANOTHER_RUNNING_SCENARIO", "another Office installation or update was running.", "wait", "Wait until it has finished." + NextSync, ""),
        [17004] = new("ERROR_COMPLETING_SCENARIO_NEED_CLEAN_UP", "the installation stopped and needs a clean-up: a product that is not known, content that is not on the Office content delivery network, a failed signature check, or a canceled installation.", "it", ItStep,
            "Check the products and languages in the Microsoft 365 Apps configuration, and the network path to the Office content delivery network."),
        [17005] = new("ERROR_SCENARIO_CANCELLED_AS_PLANNED", "the installation was canceled as planned.", "wait", "Check the apps again later." + NextSync, ""),
        [17006] = new("ERROR_SCENARIO_CANCELLED", "open Office apps blocked the installation.", "wait", "Close Word, Excel, Outlook, PowerPoint and the other Office apps." + NextSync, ""),
        [17007] = new("ERROR_REMOVE_INSTALLATION_NEEDED", "the Click-to-Run client asks for the installed Office to be removed and cleaned up first.", "it", ItStep,
            "Remove Office from the device before the installation runs again."),
        [17100] = new("ERROR_HANDLING_COMMAND_LINE", "the Click-to-Run client could not use its command line.", "it", ItStep,
            "Check the Microsoft 365 Apps configuration in Intune."),
        [0x80004005L] = new("E_FAIL", "the Office Deployment Tool cannot install a volume-licensed Office.", "it", ItStep,
            "The Office CSP installs Microsoft 365 Apps; install a volume-licensed Office another way."),
        [0x8000FFFFL] = new("E_UNEXPECTED", "a removal was asked while no Click-to-Run Office is on the device.", "it", ItStep,
            "Check the assignment that removes Microsoft 365 Apps in Intune."),
    };

    /// <summary>A failure status in words with its step; a status not in Microsoft's table goes to IT support.</summary>
    public static OfficeCode Code(long status)
        => Codes.TryGetValue(status, out var entry) ? entry : new OfficeCode("status " + CodeText(status), "", "it", ItStep, "Microsoft's Office CSP reference does not list this status.");

    /// <summary>A status as the record shows it: decimal for a small number, 0x and eight hex digits for an HRESULT.</summary>
    public static string CodeText(long status)
        => status >= 0 && status < 0x10000 ? status.ToString(CultureInfo.InvariantCulture) : "0x" + ((uint)status).ToString("X8", CultureInfo.InvariantCulture);

    /// <summary>A status code as the record holds it (CodeText), back as a number; null for anything else.</summary>
    public static long? ParseCode(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) { return null; }
        text = text.Trim();
        if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            return uint.TryParse(text.Substring(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var hex) ? hex : null;
        }
        return long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number : null;
    }

    /// <summary>
    /// The verdict the app list uses and the state in words, from the record, what Click-to-Run has and the failed
    /// commands. A run that succeeded (or runs again with Office already installed) while the device keeps failing
    /// the command Intune sends again is not settled: Intune does not see it as installed.
    /// </summary>
    public static void Judge(OfficeAppRow row, DateTime nowUtc)
    {
        var failed = row.FinalStatus == 60 || (row.Status is int s && s != 0 && s != 997);
        var succeeded = !failed && (row.FinalStatus == 70 || row.Status == 0);
        var running = !failed && !succeeded && row.Status == 997;
        row.Failed = failed;
        row.Succeeded = succeeded;
        row.Running = running;
        var installed = row.ProductsInstalled ? "Office is installed" + (row.Version.Length > 0 ? " (version " + row.Version + ")" : "") : "";
        row.Code = failed && row.Status is int code && code != 0 ? CodeText(Unsigned(code)) : "";
        row.Download = failed && row.Status == 1460;
        row.Repeats = !row.Removal && row.Failures >= RepeatThreshold && (succeeded || (running && row.ProductsInstalled))
            && row.LastFailureUtc is DateTime last && row.FirstFailureUtc is DateTime first
            && nowUtc - last <= RepeatRecent && last - first >= RepeatSpan;
        if (row.Repeats)
        {
            row.Verdict = "UNKNOWN";
            row.State = (succeeded ? "the installation succeeded" : "the installation runs again") + (installed.Length > 0 ? "; " + installed : "")
                + "; Intune sent it again and the device answered with an error " + Times(row.Failures) + " in the last 7 days";
            return;
        }
        if (failed)
        {
            row.Verdict = "RETRY-HELPS";
            var name = row.Status is int status && status != 0
                ? (Codes.TryGetValue(Unsigned(status), out var known) ? known.Name + " (status " + CodeText(Unsigned(status)) + ")" : "status " + CodeText(Unsigned(status)))
                : "final status 60";
            row.Failure = name;
            row.State = (row.Removal ? "the removal failed: " : "the installation failed: ") + name + (installed.Length > 0 ? "; " + installed : "");
            return;
        }
        if (succeeded)
        {
            row.Verdict = "OK";
            row.State = row.Removal ? "removed" : "installed" + (row.Version.Length > 0 && row.ProductsInstalled ? ", version " + row.Version : "");
            return;
        }
        if (running)
        {
            row.Verdict = "IN-PROGRESS";
            row.State = (row.Removal ? "being removed" : "being installed") + (installed.Length > 0 && !row.Removal ? "; " + installed + " already" : "");
            return;
        }
        if (row.Status == null && row.FinalStatus == null)
        {
            row.Verdict = "NO-STATE";
            row.State = "no status recorded";
            return;
        }
        row.Verdict = "UNKNOWN";
        row.State = "final status " + (row.FinalStatus?.ToString(CultureInfo.InvariantCulture) ?? "none") + ", status " + (row.Status?.ToString(CultureInfo.InvariantCulture) ?? "none");
    }

    /// <summary>A status as the table keys it: an HRESULT the registry holds as a negative DWord becomes its unsigned value.</summary>
    internal static long Unsigned(int status) => status < 0 ? (uint)status : status;

    private static string Times(int count) => count == 1 ? "once" : count.ToString(CultureInfo.InvariantCulture) + " times";

    /// <summary>The products a configuration adds (Product elements under Add), and whether it removes Office; empty when it is not XML.</summary>
    public static (List<string> Products, bool Removes) Configuration(string xml)
    {
        var products = new List<string>();
        var removes = false;
        if (string.IsNullOrWhiteSpace(xml) || xml.Length > 65536) { return (products, false); }
        try
        {
            var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, IgnoreComments = true };
            using var reader = XmlReader.Create(new StringReader(xml), settings);
            var parents = new Stack<string>();
            while (reader.Read())
            {
                if (reader.NodeType == XmlNodeType.EndElement) { if (parents.Count > 0) { parents.Pop(); } continue; }
                if (reader.NodeType != XmlNodeType.Element) { continue; }
                var name = reader.LocalName;
                if (name.Equals("Remove", StringComparison.OrdinalIgnoreCase)) { removes = true; }
                if (name.Equals("Product", StringComparison.OrdinalIgnoreCase) && parents.Count > 0 && parents.Peek().Equals("Add", StringComparison.OrdinalIgnoreCase))
                {
                    var id = (reader.GetAttribute("ID") ?? "").Trim();
                    if (id.Length > 0 && id.Length <= 64 && id.All(c => char.IsLetterOrDigit(c) || c == '_' || c == '-')) { products.Add(id); }
                }
                if (!reader.IsEmptyElement) { parents.Push(name); }
            }
        }
        catch (XmlException)
        {
            return (new List<string>(), false);
        }
        return (products, removes);
    }

    private static int? Number(object value) => value switch
    {
        int number => number,
        long number when number >= int.MinValue && number <= uint.MaxValue => unchecked((int)number),
        string text when long.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) && parsed >= int.MinValue && parsed <= uint.MaxValue => unchecked((int)parsed),
        string text when text.Trim().StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            && uint.TryParse(text.Trim().Substring(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var hex) => unchecked((int)hex),
        _ => null,
    };

    /// <summary>The installations the Office CSP recorded on this device, judged.</summary>
    public static OfficeAppReadout Read(RunContext run)
    {
        var result = new OfficeAppReadout();
        var registry = run.Services.Registry;
        IReadOnlyList<string> ids;
        try
        {
            if (!registry.KeyExists(RecordsKey)) { return result; }
            ids = registry.SubKeyNames(RecordsKey);
        }
        catch (Exception ex) when (ex is ArgumentException or UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            run.Log("The Office CSP's installation records could not be read (" + ex.Message + ").", Platform.LogSeverity.Warning);
            return result;
        }
        result.Present = true;
        var installedProducts = new HashSet<string>(((registry.GetValue(ClickToRunKey, "ProductReleaseIds") as string) ?? "")
            .Split(',').Select(p => p.Trim()).Where(p => p.Length > 0), StringComparer.OrdinalIgnoreCase);
        var version = ((registry.GetValue(ClickToRunKey, "VersionToReport") as string) ?? "").Trim();
        if (version.Length > 32 || !version.All(c => char.IsDigit(c) || c == '.')) { version = ""; }

        foreach (var id in ids.Where(IsId).OrderBy(i => i, StringComparer.OrdinalIgnoreCase).Take(MaxRows))
        {
            var key = RecordsKey + "\\" + id;
            var (products, removes) = Configuration(registry.GetValue(key, "") as string);
            var row = new OfficeAppRow
            {
                Id = id,
                Status = Number(registry.GetValue(key, "Status")),
                FinalStatus = Number(registry.GetValue(key, "FinalStatus")),
                Removal = removes && products.Count == 0,
                ProductsInstalled = products.Count > 0 && products.All(installedProducts.Contains),
                ObservedUtc = registry.KeyLastWriteUtc(key),
            };
            row.Version = row.ProductsInstalled ? version : "";
            result.Rows.Add(row);
        }
        if (result.Rows.Count == 0) { return result; }

        // The failed commands on each installation in the last 7 days; an event from a user session is never evidence.
        try
        {
            var now = run.Services.Clock.UtcNow;
            var events = run.Services.MdmEvents.ReadLevels(Mdm.AdminLog, Mdm.Provider, ErrorLevels, now.AddDays(-7), MaxEvents);
            result.LogRead = true;
            foreach (var e in events)
            {
                if (!Mdm.IsTrustedWriter(run, e.ProcessId)) { continue; }
                var id = e.Values.Select(InstallationId).FirstOrDefault(v => v != null);
                var row = id == null ? null : result.Rows.FirstOrDefault(r => string.Equals(r.Id.Trim('{', '}'), id.Trim('{', '}'), StringComparison.OrdinalIgnoreCase));
                if (row == null) { continue; }
                // "Already exists" to an Add: the device has the installation; not a failure.
                if (IsAlreadyExistsAnswer(e)) { row.AlreadyExists++; continue; }
                row.Failures++;
                if (row.FirstFailureUtc == null || e.TimeCreatedUtc < row.FirstFailureUtc) { row.FirstFailureUtc = e.TimeCreatedUtc; }
                if (row.LastFailureUtc == null || e.TimeCreatedUtc > row.LastFailureUtc) { row.LastFailureUtc = e.TimeCreatedUtc; }
            }
        }
        catch (Exception ex)
        {
            run.Log("The MDM admin log could not be read for the Office installation (" + ex.Message + ").", Platform.LogSeverity.Warning);
        }
        var nowUtc = run.Services.Clock.UtcNow;
        foreach (var row in result.Rows) { Judge(row, nowUtc); }
        result.Records = result.Rows.Count;
        var device = Combine(result.Rows, nowUtc);
        result.Rows.Clear();
        result.Rows.Add(device);
        return result;
    }

    /// <summary>
    /// One verdict for the device from its installation records, as one row, with the other records as facts for IT.
    /// Office is installed when an installation succeeded and Click-to-Run has its products. A failed record is covered
    /// when Office is installed and the record is an installation whose own products Click-to-Run has all (a duplicate
    /// of what is there); any other failed record (a removal, or one that adds a product Click-to-Run lacks, such as
    /// Visio added later) is a real failure. The row is the first of: Office installed when no real failure is left;
    /// a recent running record (written within <see cref="RunningRecent"/>, or at an unknown time); a real failed
    /// installation; a real failed removal; a failed record; a stale running record; one that succeeded; the newest.
    /// Every other record is named in OtherState, the newest other that failed in OtherFailed, and whether one runs in
    /// OtherRunning; a row that is not the installed Office says that Office is installed (OfficeInstalled).
    /// </summary>
    public static OfficeAppRow Combine(IReadOnlyList<OfficeAppRow> rows, DateTime nowUtc)
    {
        if (rows == null || rows.Count == 0) { return null; }
        var ordered = rows.OrderByDescending(r => r.ObservedUtc ?? DateTime.MinValue).ThenBy(r => r.Id, StringComparer.OrdinalIgnoreCase).ToList();
        var installed = ordered.FirstOrDefault(r => r.Succeeded && !r.Removal && r.ProductsInstalled);
        bool Covered(OfficeAppRow r) => installed != null && !r.Removal && r.ProductsInstalled;
        var real = ordered.Where(r => r.Failed && !Covered(r)).ToList();
        bool Recent(OfficeAppRow r) => r.ObservedUtc is not DateTime at || nowUtc - at <= RunningRecent;
        var primary = (real.Count == 0 ? installed : null)
            ?? ordered.FirstOrDefault(r => r.Running && Recent(r))
            ?? real.FirstOrDefault(r => !r.Removal)
            ?? real.FirstOrDefault()
            ?? ordered.FirstOrDefault(r => r.Failed)
            ?? ordered.FirstOrDefault(r => r.Running)
            ?? ordered.FirstOrDefault(r => r.Succeeded)
            ?? ordered[0];
        if (installed != null && !ReferenceEquals(primary, installed))
        {
            primary.OfficeInstalled = true;
            primary.OfficeVersion = installed.Version;
        }
        var others = ordered.Where(r => !ReferenceEquals(r, primary)).ToList();
        primary.Others = others.Count;
        primary.OtherState = string.Join("; ", others.Select(r => "installation " + r.Id + ": " + r.State));
        var failed = others.FirstOrDefault(r => r.Failed);
        primary.OtherFailed = failed?.Failure ?? "";
        primary.OtherFailedRemoval = failed?.Removal ?? false;
        primary.OtherRunning = others.Any(r => r.Running);
        return primary;
    }
}

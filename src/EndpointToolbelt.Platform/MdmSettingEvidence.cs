using System;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace EndpointToolbelt.Platform;

/// <summary>A failed Windows Autopilot device preparation, as the device kept it.</summary>
public sealed class PreparationFailure
{
    /// <summary>The setup is still going on (its page is shown); false for a failure in the past.</summary>
    public bool Ongoing { get; set; }

    /// <summary>The error code as 0x and eight digits, or empty.</summary>
    public string Code { get; set; } = "";

    /// <summary>The day the setup ended, in UTC as yyyy-MM-dd, or empty when it cannot be read with certainty.</summary>
    public string Date { get; set; } = "";

    /// <summary>One sentence for the reports.</summary>
    public string Text { get; set; } = "";
}

public static class MdmSettingEvidence
{
    /// <summary>
    /// CSP paths whose errors Windows writes on every enrolled device without a consequence, so
    /// they are not counted as failed settings (they stay in the support package, marked). The paths
    /// and their reasons:
    /// the ADMX ingestion receiver's "FakePolicy" (written by Windows itself, never assigned by an
    /// administrator), Windows Autopilot device preparation's page status (Windows tries to report it
    /// at every sync, long after the setup and also on a device that never used device preparation:
    /// a status, not a setting an administrator can repair), and the MDM client's certificate pinning
    /// rules (a DMClient node the service addresses on every device; not an assigned setting).
    /// Whether device preparation itself failed is read from what it kept (<see cref="FailedPreparation"/>).
    /// </summary>
    private static readonly string[] KnownHarmlessPaths =
    {
        "/Policy/ConfigOperations/ADMXInstall/Receiver/Properties/Policy/FakePolicy/",
        "/DevicePreparation/PageStatus",
        "/CertPinning/PinRules",
    };

    public static bool KnownHarmless(string path)
        => path != null && KnownHarmlessPaths.Any(p => path.IndexOf(p, StringComparison.OrdinalIgnoreCase) >= 0);

    /// <summary>
    /// The key below HKEY_LOCAL_MACHINE where Windows Autopilot device preparation keeps its settings
    /// on the device, among them whether Company Portal still opens with the setup status after the
    /// first sign-in. Its layout is not documented by Microsoft, so its presence and the value names
    /// are taken as evidence, and only the few values that say plainly what they are.
    /// </summary>
    public const string DevicePreparationKey = @"SOFTWARE\Microsoft\Provisioning\AutopilotSettings\DevicePreparation";

    /// <summary>The value of the device preparation key that says whether Company Portal still opens by itself after the first sign-in.</summary>
    public const string CueAutoLaunchState = "CueAutoLaunchState";

    /// <summary>
    /// CueAutoLaunchState's value as a word the product names: "pending" while Company Portal has not
    /// opened by itself yet; anything else, or a value that is not a short word, is no claim (null).
    /// </summary>
    public static string CueState(string value)
        => string.Equals((value ?? "").Trim(), "pending", StringComparison.OrdinalIgnoreCase) ? "pending" : null;

    /// <summary>The key below the device preparation key with the times of the setup's MDM part.</summary>
    public const string DevicePreparationProviderKey = DevicePreparationKey + @"\MDMProvider";

    /// <summary>How long after its end a failed setup still counts as going on while its page is shown.</summary>
    private static readonly TimeSpan FreshSetup = TimeSpan.FromDays(1);

    /// <summary>
    /// What device preparation kept about a setup that failed, or null when it kept no failure. The
    /// values have the names and numbers of the DevicePreparation CSP: page status 4 is an exit on
    /// failure, and the page is shown only while it is enabled. A failure is going on only when the page
    /// is enabled and the setup ended less than a day before; without a certain time it is past.
    /// </summary>
    /// <param name="pageStatus">The value PageStatus, as text.</param>
    /// <param name="pageEnabled">The value PageEnabled, as text.</param>
    /// <param name="pageErrorCode">The value PageErrorCode, as text.</param>
    /// <param name="ended">The value EndTimeInUtc of <see cref="DevicePreparationProviderKey"/>.</param>
    /// <param name="nowUtc">When the values were read; null when that is not known.</param>
    public static PreparationFailure FailedPreparation(string pageStatus, string pageEnabled, string pageErrorCode, string ended, DateTime? nowUtc)
    {
        if (Number(pageStatus) != 4) { return null; }
        var enabled = Number(pageEnabled);
        // A date is told only when it is a whole UTC time that can be true.
        var end = DateTime.TryParseExact((ended ?? "").Trim(), "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var parsed)
            && !ended.Contains(".Z") && parsed.Year >= 2020 && nowUtc.HasValue && parsed <= nowUtc.Value ? parsed : (DateTime?)null;
        var ongoing = enabled == 1 && end.HasValue && nowUtc.Value - end.Value < FreshSetup;
        var number = Number(pageErrorCode);
        var code = number is null or 0 or < int.MinValue or > uint.MaxValue ? "" : "0x" + unchecked((uint)number.Value).ToString("X8", CultureInfo.InvariantCulture);
        var date = end.HasValue ? end.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : "";
        var detail = (date.Length > 0 ? " on " + date : "") + (code.Length > 0 ? " (" + code + ")" : "");
        return new PreparationFailure
        {
            Ongoing = ongoing,
            Code = code,
            Date = date,
            Text = ongoing
                ? "Windows Autopilot device preparation failed" + detail + " and its setup page is still shown."
                : "Windows Autopilot device preparation failed during setup" + detail + (enabled == 0 ? "; its setup page is no longer shown." : "."),
        };
    }

    /// <summary>A whole number as the registry or an export shows it: "4", "-5" or "4 (0x00000004)" with the same number twice; null for anything else.</summary>
    private static long? Number(string value)
    {
        var text = (value ?? "").Trim();
        var space = text.IndexOf(' ');
        if (!long.TryParse(space > 0 ? text.Substring(0, space) : text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number)) { return null; }
        return space < 0 || text.Substring(space) == " (0x" + number.ToString("X8", CultureInfo.InvariantCulture) + ")" ? number : null;
    }

    private static readonly string[] Verbs = { "add", "replace", "delete", "exec", "get" };

    /// <summary>
    /// The command of an MDM event's CommandType, as one of add, replace, delete, exec or get; null
    /// for anything else. Windows writes more than the bare verb: an assignment as "Add: from Replace
    /// or Add" and a removal in two phases, "Clear: first phase of Delete" and then the Delete. Both
    /// phases of a removal are delete; the verb before the colon decides the rest.
    /// </summary>
    public static string Operation(string commandType)
    {
        if (commandType == null || commandType.Length > 200) { return null; }
        var text = commandType.Trim(' ', '(', ')');
        if (IsRemovalText(text)) { return "delete"; }
        var colon = text.IndexOf(':');
        var verb = (colon >= 0 ? text.Substring(0, colon) : text).Trim().ToLowerInvariant();
        return Verbs.Contains(verb) ? verb : null;
    }

    /// <summary>A command type that removes a setting: "Clear: first phase of Delete", or the Delete itself.</summary>
    public static bool IsRemovalText(string value)
    {
        if (value == null) { return false; }
        var text = value.Trim(' ', '(', ')');
        return (text.StartsWith("Clear", StringComparison.OrdinalIgnoreCase) || text.StartsWith("Delete", StringComparison.OrdinalIgnoreCase))
            && text.IndexOf("Delete", StringComparison.OrdinalIgnoreCase) >= 0;
    }

    private static readonly Regex OfficeInstallationPath =
        new(@"^\./(?:Device/|User/)?Vendor/MSFT/Office/Installation(?:/|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    /// <summary>
    /// A command on a Microsoft 365 Apps installation (./Vendor/MSFT/Office/Installation/&lt;id&gt;/...).
    /// Microsoft 365 Apps is an app: its installation is judged with the Office CSP's own status, so
    /// such a command is no failed setting.
    /// </summary>
    public static bool OfficeInstallation(string path)
        => path != null && OfficeInstallationPath.IsMatch(path);

    /// <summary>A Windows Hello for Business setting (the PassportForWork CSP, device or user).</summary>
    public static bool WindowsHelloSetting(string path)
        => path != null && path.IndexOf("/Vendor/MSFT/PassportForWork/", StringComparison.OrdinalIgnoreCase) >= 0;

    /// <summary>Hyper-V (and Azure) guests report the manufacturer "Microsoft Corporation" and the model "Virtual Machine".</summary>
    public static bool IsVirtualMachine(string manufacturer, string model)
        => string.Equals((manufacturer ?? "").Trim(), "Microsoft Corporation", StringComparison.OrdinalIgnoreCase)
            && string.Equals((model ?? "").Trim(), "Virtual Machine", StringComparison.OrdinalIgnoreCase);

    /// <summary>Windows Enterprise multi-session: the edition "ServerRdsh", or a product name that says multi-session.</summary>
    public static bool IsMultiSession(string editionId, string productName)
        => string.Equals((editionId ?? "").Trim(), "ServerRdsh", StringComparison.OrdinalIgnoreCase)
            || (productName ?? "").IndexOf("multi-session", StringComparison.OrdinalIgnoreCase) >= 0;
}

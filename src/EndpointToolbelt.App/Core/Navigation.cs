using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace EndpointToolbelt.App.Core;

/// <summary>
/// The seven groups of the tools in "For IT"; each tool is in exactly one. Every group's list fits the
/// default window with a status and its next step below it; a layout test keeps it so.
/// </summary>
public enum ToolGroup
{
    Apps,
    SignIn,
    Microsoft365,
    Windows,
    Defender,
    NetworkStorage,
    Logs,
}

/// <summary>One tool of "For IT": the button it has in the window, its texts and what a search finds it by.</summary>
public sealed class ToolInfo
{
    internal ToolInfo(string button, ToolGroup group, string name, string line, params string[] keywords)
    {
        Button = button;
        Group = group;
        Name = name;
        _line = line;
        Keywords = keywords;
    }

    /// <summary>The x:Name of the tool's button in the main window.</summary>
    public string Button { get; }
    public ToolGroup Group { get; }
    public string Name { get; }

    private readonly string _line;

    /// <summary>
    /// The tool's line on its row and detail page. A tool no problem page offers ends in
    /// <see cref="ToolCatalog.ItOnlyNote"/>: the other tools are also self-service on Choose a problem.
    /// </summary>
    public string Line => ToolCatalog.ForItOnly(this) ? _line + " " + ToolCatalog.ItOnlyNote : _line;

    /// <summary>What the tool does, without the sentence about IT support: the line on a row, which marks an IT tool beside its name.</summary>
    public string PlainLine => _line;

    private string _rowLine;

    /// <summary>The line on the tool's row in For IT support: shorter than the detail page's where several tools do the same; <see cref="PlainLine"/> when not set.</summary>
    public string RowLine
    {
        get => _rowLine ?? _line;
        internal set => _rowLine = value;
    }

    /// <summary>
    /// The text of the tool's button, on its detail page and on its row: the action it
    /// names ("Sync clock", "Check connections", "Choose a window"), never "Run" or "Open" alone. The
    /// tool's name when not set.
    /// </summary>
    public string ButtonText
    {
        get => _buttonText ?? Name;
        internal set => _buttonText = value;
    }

    private string _buttonText;

    /// <summary>
    /// The automation name of the tool's row button: its text and the tool's name ("Check connections:
    /// Check Microsoft connections", "Sync clock: Sync clock"), so it never shares a name with the tool's own
    /// button on its detail page.
    /// </summary>
    public string ButtonName => ButtonText + ": " + Name;

    /// <summary>Other words people use for it (aliases), found by the search too.</summary>
    public IReadOnlyList<string> Keywords { get; }

    /// <summary>The service action it runs (its run logs carry this name); null for a tool that runs in the app.</summary>
    public ToolbeltAction? Action { get; internal set; }

    /// <summary>The name a tool that runs in the app gives its run, so its run logs can be found; empty for a service action or a tool without a run.</summary>
    public string CheckName { get; internal set; } = "";

    /// <summary>Runs in the service (as SYSTEM) rather than as the signed-in user.</summary>
    public bool InService => Action.HasValue;

    /// <summary>
    /// The detail page's facts: how long it usually takes, only when that is a minute or
    /// longer (empty otherwise), and what it closes or changes, only when it closes or changes
    /// something (empty for a tool that only opens a folder or tests).
    /// </summary>
    public string Time { get; internal set; } = "";
    public string Changes { get; internal set; } = "";

    /// <summary>One of the two heavy tools (Full IME reset, Repair Windows Update): its buttons carry the red outline.</summary>
    public bool Heavy { get; internal set; }

    /// <summary>The tool opens something and leaves no run (the log viewer).</summary>
    public bool OpensOnly => !Action.HasValue && CheckName.Length == 0;

    /// <summary>The tool opens a page of its own where the user chooses before anything runs (Bring my window back); its button says Open.</summary>
    public bool OpensPage { get; internal set; }

    /// <summary>The name its run logs have in the run history, or empty when it leaves none.</summary>
    public string LogKey => Action.HasValue ? Action.Value.ToString() : RunLogStore.KeyFor(CheckName);

    /// <summary>The names its run logs had under an earlier name of the tool, so its last run is still found.</summary>
    public IReadOnlyList<string> EarlierLogKeys { get; internal set; } = Array.Empty<string>();

    /// <summary>
    /// The tool's name in the policy value <c>DisabledTools</c> (<see cref="ToolPolicy"/>): the
    /// contract's action name for a tool that runs in the service, a name of its own otherwise.
    /// </summary>
    public string PolicyName
    {
        get => Action.HasValue ? Action.Value.ToString() : _policyName ?? "";
        internal set => _policyName = value;
    }

    private string _policyName;

    /// <summary>The health row (<see cref="HealthView"/> name) this tool acts on; the result says its new state after the checks ran again. Empty for none.</summary>
    public string HealthRow { get; internal set; } = "";

    /// <summary>The Office desktop app the tool starts; it is offered only when that app is installed.</summary>
    public OfficeApp? Office { get; internal set; }

    /// <summary>The tool needs the OneDrive sync app; it is off and says so when OneDrive is not installed.</summary>
    public bool NeedsOneDrive { get; internal set; }

    /// <summary>The tool's name in Recent runs, where the outcome follows it ("Word" for Start Word in safe mode, "OneDrive" for Reset OneDrive); its name otherwise.</summary>
    public string ShortName
    {
        get => _shortName ?? Name;
        internal set => _shortName = value;
    }

    private string _shortName;

    /// <summary>The run log name belongs to this tool: its own or an earlier one.</summary>
    public bool OwnsLogKey(string key) => !string.IsNullOrEmpty(key) && LogKey.Length > 0 && (LogKey == key || EarlierLogKeys.Contains(key));
}

/// <summary>
/// The tools: each in exactly one group, each with one button in "For IT", and a
/// search that finds a tool by its name, its line or an alias ("Company Portal", "IME",
/// "BitLocker", "clock"). A query word matches the start of a word, so "ime" does not find "time".
/// </summary>
public static class ToolCatalog
{
    /// <summary>The words that end the line of a tool that only For IT support offers.</summary>
    public const string ItOnlyNote = "Use it when IT support asks.";

    /// <summary>The intro of For IT support: every tool is here; the ones for IT support only say so on their line.</summary>
    public const string ItIntro = "Every tool in one place. The ones marked IT are for when IT support asks.";

    /// <summary>
    /// A tool no problem page offers: not among the paths' tools, not the tool of the window page, the network
    /// adapter page or the disk analysis (Home offers it), not Retry work apps and settings (Home, the app path and the health rows offer it), and
    /// not a health row's fix (Home and Device health offer those). Its line says to use it
    /// when IT support asks. Every heavy tool (a long repair) says so too: a problem page shows it in its group "With IT support".
    /// </summary>
    public static bool ForItOnly(ToolInfo tool) => tool != null && (tool.Heavy || !SelfService.Value.Contains(tool.Button));

    private static readonly Lazy<HashSet<string>> SelfService = new(() => new HashSet<string>(
        ProblemPaths.All.SelectMany(p => p.Tools).Concat(new[] { "WindowBackButton", "RenewIpButton", "AnalyzeDiskTool", RetryTool.Button })
            .Concat(Enum.GetValues(typeof(HealthFix)).Cast<HealthFix>().Select(ForFix).Where(t => t != null).Select(t => t.Button)), StringComparer.Ordinal));

    // The words every safe-mode tool is found by; before All, which uses it while it is set up.
    private static readonly string[] OfficeWords = { "Office", "Microsoft 365", "crash", "closes", "safe mode", "add-in" };

    public static readonly IReadOnlyList<ToolInfo> All = new[]
    {
        // The app path's Retry, pressed at once. It cannot be switched off: its action is no tool of
        // ToolPolicy, so the policy value never names it.
        new ToolInfo(RetryTool.Button, ToolGroup.Apps, "Retry work apps and settings", "Tries every failed work app again, also a removal your IT support assigned, and asks Intune for all settings again.",
            "retry", "sync", "IME", "apps", "policies", "settings", "Company Portal")
            { Action = ToolbeltAction.RetryAppsAndPolicies, ButtonText = "Retry apps and settings", Changes = "Restarts the app installer (IME) and clears its waiting times." },
        new ToolInfo("ClearCacheButton", ToolGroup.Apps, "Clear downloaded app content", "Removes app content that installs left behind on this PC. Installed apps stay.",
            "IMECache", "cache", "download", "content", "app")
            { Action = ToolbeltAction.ClearAppCache, ButtonText = "Clear app content", Time = "A few minutes.", Changes = "Folders in use are left alone; an app downloads its content again when it next installs." },
        new ToolInfo("FullResetButton", ToolGroup.Apps, "Full IME reset", "Starts the Intune Management Extension (IME), which installs work apps, from scratch: it checks every app again.",
            "IME", "reset", "apps", "Win32")
            { Action = ToolbeltAction.FullReset, ButtonText = "Start full reset", Heavy = true, Time = "Several minutes.", Changes = "Removes all Intune app state on this device; every app is detected again. Asks before it closes Company Portal (never by force).", HealthRow = HealthView.AppInstaller },
        new ToolInfo("PortalButton", ToolGroup.Apps, "Reset Company Portal data", "Clears the Company Portal app's data, as Reset in its app settings does. You sign in to it again.",
            "Company Portal", "portal", "store", "reset")
            { CheckName = "Reset Company Portal data", ButtonText = "Reset Company Portal", PolicyName = ToolPolicy.ResetCompanyPortal, Time = "About a minute.", Changes = "Asks before it closes Company Portal (never by force). Installed apps stay." },
        new ToolInfo("RefreshSignInButton", ToolGroup.SignIn, "Refresh work account sign-in", "Renews your work account sign-in now. Start with this one.",
            "sign-in", "PRT", "token", "Entra", "account", "login")
            { CheckName = "Refresh work account sign-in", ButtonText = "Refresh sign-in", PolicyName = ToolPolicy.RefreshSignIn, Time = "Less than a minute.", Changes = "Renews the sign-in only: nothing is removed and no app is closed.", HealthRow = HealthView.WorkAccount },
        new ToolInfo("ResetSignInButton", ToolGroup.SignIn, "Reset sign-in cache", "Only when Refresh did not help: removes the cached sign-in of your Microsoft 365 apps. Afterwards, sign out of Windows and sign in again.",
            "sign-in", "Office", "Outlook", "Microsoft 365", "token", "login", "password")
            { CheckName = "Reset sign-in cache", PolicyName = ToolPolicy.ResetSignInCache, Time = "About a minute.", Changes = "Asks before it closes open Microsoft 365 apps. If one stays open after 20 seconds nothing is changed; no app is closed by force. You may have to confirm your sign-in (MFA) again.", HealthRow = HealthView.WorkAccount },
        new ToolInfo("TeamsCacheButton", ToolGroup.Microsoft365, "Clear Teams cache", "Clears what the new Teams keeps on this PC. Teams asks to close first.",
            "Teams", "cache", "Microsoft 365", "sign-in")
            { CheckName = "Clear Teams cache", PolicyName = ToolPolicy.ClearTeamsCache, RowLine = "Clears what new Teams keeps on this PC.", Time = "About a minute.", Changes = "Asks before Teams closes; a call or meeting ends then. Chats and files stay in Microsoft 365." },
        // Offered only when the Office desktop app is installed; they run as the user, in the app.
        SafeModeTool(OfficeApp.Word, "Word"),
        SafeModeTool(OfficeApp.Excel, "Excel"),
        SafeModeTool(OfficeApp.Outlook, "Outlook", "mail", "classic"),
        SafeModeTool(OfficeApp.PowerPoint, "PowerPoint", "slides", "presentation"),
        new ToolInfo("UpdateDefenderButton", ToolGroup.Defender, "Update Defender definitions", "Gets the latest virus definitions for Microsoft Defender now.",
            "Defender", "antivirus", "security", "signatures", "virus")
            { Action = ToolbeltAction.UpdateDefender, ButtonText = "Update definitions", Time = "A few minutes.", Changes = "Only the definitions (Windows calls them security intelligence); no Defender setting changes.", HealthRow = HealthChecks.Defender },
        // Read-only; it says which threats Microsoft Defender detected and what its attack surface
        // reduction rules, controlled folder access and network protection blocked, and changes no
        // rule, allowed app or exclusion.
        new ToolInfo("CheckDefenderButton", ToolGroup.Defender, DefenderCheck.Name, "Shows the threats Microsoft Defender found and what it blocked in the last 14 days; it warns only about the last 3. Changes nothing.",
            "Defender", "blocked", "block", "ASR", "attack surface reduction", "controlled folder access", "protected folder", "cannot save", "network protection", "website", "antivirus", "virus", "threat", "detection", "quarantine", "security")
            { Action = ToolbeltAction.CheckDefenderBlocks, ButtonText = "Check blocks", RowLine = "Threats and blocks of the last 14 days." },
        new ToolInfo("BackupKeyButton", ToolGroup.Defender, "Back up recovery key", "Saves the BitLocker recovery key of the Windows drive to your organization's Microsoft Entra ID.",
            "BitLocker", "recovery", "encryption", "key")
            { Action = ToolbeltAction.BackupRecoveryKey, ButtonText = "Back up recovery key", Time = "Less than a minute.", Changes = "Asks first. Nothing on the drive changes; other drives are not included." },
        new ToolInfo("SyncClockButton", ToolGroup.Windows, "Sync clock", "Sets this PC's clock to the right time.",
            "clock", "time", "date", "w32tm")
            { Action = ToolbeltAction.SyncClock, Time = "Less than a minute.", Changes = "The clock takes the time of the time server this PC already uses.", HealthRow = HealthChecks.Clock },
        // Read-only; it says why Windows does not update and which next step fits, and never repairs.
        new ToolInfo("CheckWuButton", ToolGroup.Windows, WuCheck.Name, "Reads why Windows does not update and names the next step. Changes nothing.",
            "Windows Update", "update", "updates", "patch", "cumulative", "WSUS", "policy", "pause", "check")
            { Action = ToolbeltAction.CheckWindowsUpdate },
        new ToolInfo("RepairWuButton", ToolGroup.Windows, "Repair Windows Update", "Finds what is broken in Windows Update and repairs only that. Keep the charger connected.",
            "Windows Update", "update", "updates", "patch", "cumulative")
            { Action = ToolbeltAction.RepairWU, Heavy = true, Time = "Seconds when nothing is wrong, usually 15 to 60 minutes for a repair; it stops after two hours.", Changes = "May reset Windows Update's files and install waiting updates. A restart may be needed afterwards.", HealthRow = HealthChecks.PendingRestart },
        new ToolInfo("ConnectivityButton", ToolGroup.NetworkStorage, ConnectivityTest.Name, "Checks whether the work services (Intune, sign-in, downloads and Outlook on the web) answer this PC. Changes nothing.",
            "network", "connect", "connection", "connectivity", "internet", "proxy", "VPN", "firewall", "offline", "Intune", "Outlook")
            { CheckName = ConnectivityTest.Name, ButtonText = "Check connections", PolicyName = ToolPolicy.CheckConnections, EarlierLogKeys = new[] { RunLogStore.KeyFor(ConnectivityTest.EarlierName) }, HealthRow = HealthView.Network },
        new ToolInfo("WindowBackButton", ToolGroup.Windows, WindowRescue.Name, "Moves an open window that is off-screen, for example after undocking, back onto your screen.",
            "window", "off-screen", "offscreen", "monitor", "screen", "display", "dock", "undock", "missing", "lost")
            { CheckName = WindowRescue.Name, PolicyName = ToolPolicy.BringWindowBack, OpensPage = true, ButtonText = "Choose a window" },
        // The read-only check of "My device is blocked or 'not compliant'"; it runs in the app.
        new ToolInfo("ComplianceButton", ToolGroup.Defender, CompliancePath.CheckName, "Reads the settings an organization usually requires and gives each one that is off its next step. Changes nothing. Company Portal shows whether the PC is compliant.",
            "compliance", "compliant", "not compliant", "blocked", "Conditional Access", "requirements", "BitLocker", "firewall", "Secure Boot", "TPM", "Company Portal")
            { CheckName = CompliancePath.CheckName, PolicyName = ToolPolicy.CheckCompliance, ButtonText = "Check compliance" },
        // Read-only; the user chooses a drive on its own page and sees which folders and files take the space.
        new ToolInfo("AnalyzeDiskTool", ToolGroup.NetworkStorage, "Analyze disk space", "Only looks: shows which folders and files take the most space. Changes nothing.",
            "disk", "space", "storage", "full", "folder", "size")
            { Action = ToolbeltAction.MeasureDiskSpace, OpensPage = true, ButtonText = "Open the analysis" },
        new ToolInfo("FreeSpaceButton", ToolGroup.NetworkStorage, "Free up disk space", "Deletes old temporary files and old Windows parts. Your documents, Downloads and Recycle Bin stay.",
            "disk", "storage", "space", "temp", "full", "update")
            { Action = ToolbeltAction.FreeDiskSpace, Time = "10 to 30 minutes.", Changes = "Removes temporary files not used for a day, stored update downloads (Delivery Optimization) and Windows parts that newer updates replaced.", HealthRow = HealthChecks.FreeSpace },
        // The user chooses the adapter on its own page; the service renews only that one.
        new ToolInfo("RenewIpButton", ToolGroup.NetworkStorage, IpRenewal.Name, "Asks the network for a new address, for when this PC is connected but has no working address.",
            "IP", "address", "DHCP", "lease", "renew", "ipconfig", "169.254", "APIPA", "network", "connect", "Wi-Fi", "Ethernet")
            { Action = ToolbeltAction.RenewIpAddress, OpensPage = true, ButtonText = "Choose an adapter", Time = "Less than a minute.", Changes = "You choose the Wi-Fi or cable connection; it drops for a moment.", HealthRow = HealthView.Network },
        // Microsoft's documented OneDrive reset, as the user, after a confirmation.
        new ToolInfo("ResetOneDriveButton", ToolGroup.Microsoft365, OneDriveReset.ToolName, "Connects every OneDrive account on this PC again, work and personal; each syncs from the start. Files stay where they are.",
            "OneDrive", "sync", "syncing", "pending", "upload", "red", "cross", "files", "reset", "Microsoft 365")
            { CheckName = OneDriveReset.ToolName, PolicyName = ToolPolicy.ResetOneDrive, NeedsOneDrive = true, ShortName = OneDriveReset.ShortName, RowLine = "Every account syncs again; files stay.", Time = "A few minutes; the sync after it can take longer.",
              Changes = "Asks first. OneDrive closes and starts again; until the sync is done, files may show as pending." },
        // Read-only; it opens the log viewer in a window of its own, which also opens any log file.
        new ToolInfo("LogsButton", ToolGroup.Logs, "Log viewer", "Opens the logs of work apps and device management with warnings and errors marked, and any other log file. The logs are technical. Changes nothing.",
            "IME", "logs", "log", "AppWorkload", "IntuneManagementExtension", "CMTrace", "PSADT", "viewer", "reader", "text")
            { PolicyName = ToolPolicy.OpenImeLogs, ButtonText = "Open log viewer" },
    };

    /// <summary>The safe-mode tool of one Office app, in Microsoft 365.</summary>
    private static ToolInfo SafeModeTool(OfficeApp app, params string[] words)
    {
        var name = OfficeSafeMode.AppName(app);
        var keywords = words.Concat(OfficeWords).ToArray();
        return new ToolInfo(OfficeSafeMode.Button(app), ToolGroup.Microsoft365, OfficeSafeMode.ToolName(app),
            "Starts " + name + " without add-ins (extra programs inside " + name + ") and with default settings, for one start. Nothing is changed.", keywords)
            // The row and the detail page already name the app; the button names the action.
            { CheckName = OfficeSafeMode.ToolName(app), Office = app, ShortName = name, PolicyName = SafeModePolicyName(app), ButtonText = "Start " + name, RowLine = "Without add-ins, for this start only." };
    }

    /// <summary>The policy name of an Office app's safe-mode tool.</summary>
    private static string SafeModePolicyName(OfficeApp app) => app switch
    {
        OfficeApp.Word => ToolPolicy.WordSafeMode,
        OfficeApp.Excel => ToolPolicy.ExcelSafeMode,
        OfficeApp.Outlook => ToolPolicy.OutlookSafeMode,
        _ => ToolPolicy.PowerPointSafeMode,
    };

    /// <summary>
    /// The tool is offered: the organization did not switch it off (<paramref name="switchedOff"/> null: none is off).
    /// A service action that is no tool of <see cref="ToolPolicy"/> (Retry work apps and settings) is never off.
    /// </summary>
    public static bool Offered(ToolInfo tool, IEnumerable<string> switchedOff)
        => tool != null && !(tool.InService ? ToolPolicy.IsOff(switchedOff, tool.Action.Value) : ToolPolicy.IsOff(switchedOff, tool.PolicyName));

    /// <summary>The tool with this button is offered; false for a button that is no tool.</summary>
    public static bool Offered(string button, IEnumerable<string> switchedOff) => Offered(ByButton(button), switchedOff);

    /// <summary>The tool a health row's fix link presses, or null (Retry work apps and settings: the row's fix presses the app path's Retry, which cannot be switched off).</summary>
    public static ToolInfo ForFix(HealthFix fix) => fix switch
    {
        HealthFix.ConnectivityTest => ByButton("ConnectivityButton"),
        HealthFix.SyncClock => ByButton("SyncClockButton"),
        HealthFix.UpdateDefender => ByButton("UpdateDefenderButton"),
        HealthFix.FreeDiskSpace => ByButton("FreeSpaceButton"),
        HealthFix.RefreshSignIn => ByButton("RefreshSignInButton"),
        _ => null,
    };

    /// <summary>The fix presses a tool the organization switched off.</summary>
    public static bool FixOff(HealthFix fix, IEnumerable<string> switchedOff) => ForFix(fix) is ToolInfo tool && !Offered(tool, switchedOff);

    /// <summary>The groups that have at least one tool on; a group whose tools are all off shows no tile.</summary>
    public static bool GroupOffered(ToolGroup group, IEnumerable<string> switchedOff) => InGroup(group, switchedOff).Count > 0;

    /// <summary>A group's heading as the window shows it, with its number of tools (the ones on).</summary>
    public static string Heading(ToolGroup group, IEnumerable<string> switchedOff = null) => GroupName(group) + " (" + InGroup(group, switchedOff).Count.ToString(CultureInfo.InvariantCulture) + ")";

    public static string GroupName(ToolGroup group) => group switch
    {
        ToolGroup.Apps => "Apps",
        ToolGroup.SignIn => "Sign-in",
        ToolGroup.Microsoft365 => "Microsoft 365",
        ToolGroup.Windows => "Windows",
        ToolGroup.Defender => "Defender & security",
        ToolGroup.Logs => "Logs",
        _ => "Network & storage",
    };

    public static ToolInfo ByButton(string button) => All.FirstOrDefault(t => t.Button == button);

    /// <summary>The tools of one group, in the order the window shows them, without the ones the organization switched off.</summary>
    public static List<ToolInfo> InGroup(ToolGroup group, IEnumerable<string> switchedOff = null) => All.Where(t => t.Group == group && Offered(t, switchedOff)).ToList();

    /// <summary>The tool whose run logs carry this name, or null.</summary>
    public static ToolInfo ByLogKey(string key) => string.IsNullOrEmpty(key) ? null : All.FirstOrDefault(t => t.OwnsLogKey(key));

    /// <summary>The tool a service action belongs to, or null (the support package and the app diagnosis are not tools of For IT).</summary>
    public static ToolInfo ByAction(ToolbeltAction action) => All.FirstOrDefault(t => t.Action == action);

    /// <summary>The tool that runs in the app under this check name, or null.</summary>
    public static ToolInfo ByCheckName(string name) => string.IsNullOrEmpty(name) ? null : All.FirstOrDefault(t => t.CheckName == name);

    /// <summary>
    /// The facts a tool's detail page shows: its typical time and what it closes or changes,
    /// each only when it says something; none shows no facts row. There is no admin-rights fact:
    /// no tool ever needs admin rights.
    /// </summary>
    public static List<(string Label, string Text)> Facts(ToolInfo tool)
    {
        var facts = new List<(string Label, string Text)>();
        if (tool.Time.Length > 0) { facts.Add(("TYPICAL TIME", tool.Time)); }
        if (tool.Changes.Length > 0) { facts.Add(("CLOSES OR CHANGES", tool.Changes)); }
        return facts;
    }

    /// <summary>
    /// The tools a query finds, best first: every word of the query must start a word of the tool's
    /// name, line, group or one of its aliases; a tool whose name matches comes before one that
    /// matches only elsewhere. An empty query finds every tool.
    /// </summary>
    public static List<ToolInfo> Search(string query, IEnumerable<string> switchedOff = null)
    {
        // A tool the organization switched off is never found.
        var tools = All.Where(t => Offered(t, switchedOff)).ToList();
        var terms = WordsOf(query).ToList();
        if (terms.Count == 0) { return tools; }
        return tools
            .Select((tool, index) => (Tool: tool, Index: index, Score: Score(tool, terms)))
            .Where(x => x.Score > 0)
            .OrderByDescending(x => x.Score)
            .ThenBy(x => x.Index)
            .Select(x => x.Tool)
            .ToList();
    }

    /// <summary>
    /// Why a search found the tool when its name and line do not say it: the keyword that matched, or the
    /// problem it helps with ("Found by: proxy"); empty when the reader can see it.
    /// </summary>
    public static string FoundBy(ToolInfo tool, string query)
    {
        if (tool == null) { return ""; }
        bool Starts(string text, string term) => WordsOf(text).Any(w => w.StartsWith(term, StringComparison.Ordinal));
        foreach (var term in WordsOf(query))
        {
            if (Starts(tool.Name, term) || Starts(tool.RowLine, term)) { continue; }
            // Only the detail page says it: the row names the word.
            if (WordsOf(tool.PlainLine).FirstOrDefault(w => w.StartsWith(term, StringComparison.Ordinal)) is string own) { return "Found by its description: " + own; }
            if (tool.Keywords.FirstOrDefault(k => Starts(k, term)) is string word) { return "Found by: " + word; }
            if (ProblemPaths.LeadingTo(tool.Button).FirstOrDefault(p => Starts(p.Title, term) || Starts(p.Subtitle, term)) is { } path) { return "Helps with: " + path.Title; }
            if (Starts(GroupName(tool.Group), term)) { return "Found by its group: " + GroupName(tool.Group); }
        }
        return "";
    }

    private static int Score(ToolInfo tool, List<string> terms)
    {
        var name = WordsOf(tool.Name).ToList();
        var other = WordsOf(tool.Line).Concat(WordsOf(GroupName(tool.Group))).Concat(tool.Keywords.SelectMany(WordsOf)).ToList();
        // The symptom words of the problem rows that lead to the tool find it too ("pending", "offline",
        // "monitor"), after a tool its own words find.
        var symptoms = ProblemPaths.LeadingTo(tool.Button).SelectMany(p => WordsOf(p.Title).Concat(WordsOf(p.Subtitle))).ToList();
        var score = 0;
        foreach (var term in terms)
        {
            if (name.Any(w => w.StartsWith(term, StringComparison.Ordinal))) { score += 4; }
            else if (other.Any(w => w.StartsWith(term, StringComparison.Ordinal))) { score += 2; }
            else if (symptoms.Any(w => w.StartsWith(term, StringComparison.Ordinal))) { score += 1; }
            else { return 0; }
        }
        return score;
    }

    /// <summary>The words of a text, lower case: letters and digits; "sign-in" is one word and "sign" and "in" too.</summary>
    private static IEnumerable<string> WordsOf(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) { yield break; }
        var current = new System.Text.StringBuilder();
        var hyphenated = new System.Text.StringBuilder();
        foreach (var raw in text + " ")
        {
            var c = char.ToLowerInvariant(raw);
            if (char.IsLetterOrDigit(c))
            {
                current.Append(c);
                hyphenated.Append(c);
                continue;
            }
            if (current.Length > 0) { yield return current.ToString(); current.Clear(); }
            if (c == '-' && hyphenated.Length > 0) { hyphenated.Append(c); continue; }
            if (hyphenated.Length > 0)
            {
                var whole = hyphenated.ToString().TrimEnd('-');
                if (whole.IndexOf('-') > 0) { yield return whole; }
                hyphenated.Clear();
            }
        }
    }
}

/// <summary>
/// The problems of "Choose a problem" (equal rows, from most to least common). The
/// order of the values is the order of the rows.
/// </summary>
public enum Problem
{
    AppWontInstall,
    CantSignIn,
    CantConnect,

    /// <summary>Shown only when at least one supported Office app is installed.</summary>
    OfficeCloses,

    /// <summary>Microsoft's documented OneDrive reset.</summary>
    OneDriveSync,

    /// <summary>"My device is blocked or 'not compliant'" (<see cref="CompliancePath"/>); a path of Choose a problem, not a Home tile.</summary>
    DeviceBlocked,

    WindowsWontUpdate,

    /// <summary>Bring my window back; its row opens the window page.</summary>
    WindowOffScreen,
}

/// <summary>What one problem path shows: its health rows and the tools it leads to.</summary>
public sealed class ProblemPath
{
    internal ProblemPath(Problem problem, string title, string subtitle, string intro, string[] tools, params string[] rows)
    {
        Problem = problem;
        Title = title;
        Subtitle = subtitle;
        Intro = intro;
        Tools = tools;
        Rows = rows;
    }

    public Problem Problem { get; }

    /// <summary>The row's title on Choose a problem, the path page's title, and "Copy details for IT: &lt;title&gt;".</summary>
    public string Title { get; }

    /// <summary>The row's one-line subtitle on Choose a problem.</summary>
    public string Subtitle { get; }

    public string Intro { get; }

    /// <summary>The row's automation name, "&lt;title&gt;. &lt;subtitle&gt;".</summary>
    public string AccessibleName => Title + ". " + Subtitle;

    /// <summary>
    /// The tools this problem leads to, by their button in "For IT" (each tool lives there only; the
    /// path links to it). The app path and the window path have their own pages and list none.
    /// </summary>
    public IReadOnlyList<string> Tools { get; }

    /// <summary>
    /// The tools the For IT search finds by this row's symptom words: its tools, or, for the two
    /// rows with a page of their own, the tools of that page.
    /// </summary>
    public IReadOnlyList<string> SearchTools { get; internal set; }

    /// <summary>The health rows (<see cref="HealthView"/> names) this problem looks at.</summary>
    public IReadOnlyList<string> Rows { get; }
}

public static class ProblemPaths
{
    /// <summary>The rows of Choose a problem in their order, with their titles and subtitles.</summary>
    public static readonly IReadOnlyList<ProblemPath> All = new[]
    {
        new ProblemPath(Problem.AppWontInstall, "An app from Company Portal won't install", "Stuck, failed, or not in the list",
            "Shows what Intune recorded for your apps. Looking changes nothing; Retry does.",
            Array.Empty<string>(), HealthView.AppInstaller, HealthView.IntuneConnection, HealthChecks.FreeSpace, HealthChecks.PendingRestart)
            { SearchTools = new[] { "ClearCacheButton", "LogsButton", "FullResetButton", "PortalButton" } },
        new ProblemPath(Problem.CantSignIn, "Teams or Office keeps asking me to sign in", "Or says your work account has a problem",
            "Checked: your work account, the clock (a wrong time breaks sign-in) and the connection to the sign-in service. Try the steps below in this order.",
            // Three tools at most; Sync clock and Check Microsoft connections are the fix links of the Clock and
            // network rows above them, and the search still finds all five by the row's words.
            new[] { "RefreshSignInButton", "ResetSignInButton", "TeamsCacheButton" }, HealthView.WorkAccount, HealthChecks.Clock, HealthView.Network)
            { SearchTools = new[] { "RefreshSignInButton", "ResetSignInButton", "TeamsCacheButton", "SyncClockButton", "ConnectivityButton" } },
        new ProblemPath(Problem.CantConnect, "No internet, or work apps can't connect", "Wi-Fi, network cable, or Teams and Outlook stay offline",
            "First check that airplane mode is off and that Wi-Fi or the network cable is connected. The checks below test the connection to Microsoft's work services.",
            // Get a new IP address shows only while an adapter needs one, and then it is the first step.
            new[] { "RenewIpButton", "ConnectivityButton" }, HealthView.Network, HealthView.IntuneConnection),
        new ProblemPath(Problem.OfficeCloses, OfficeSafeMode.ProblemTitle, OfficeSafeMode.ProblemSubtitle,
            "Safe mode starts the app without add-ins (extra programs inside the app), for one start. Nothing is changed. The new Outlook has no safe mode: use Outlook on the web and contact IT support.",
            OfficeSafeMode.Apps.Select(OfficeSafeMode.Button).ToArray()),
        new ProblemPath(Problem.OneDriveSync, OneDriveReset.ProblemTitle, OneDriveReset.ProblemSubtitle,
            OneDriveReset.ResumeHint,
            new[] { "ResetOneDriveButton" }, HealthChecks.FreeSpace, HealthView.Network),
        // Its rows are its own (CompliancePath.Rows), one per item the device can read itself.
        new ProblemPath(Problem.DeviceBlocked, CompliancePath.Title, CompliancePath.Subtitle, CompliancePath.NotKnown,
            new[] { "ComplianceButton", "UpdateDefenderButton", "RepairWuButton" }, CompliancePath.RowNames.ToArray()),
        new ProblemPath(Problem.WindowsWontUpdate, "Windows Update keeps failing", "Or the same update comes back every time",
            "Start with Check Windows Update: it changes nothing and names the next step. Free up disk space makes room for updates.",
            new[] { "CheckWuButton", "RepairWuButton", "FreeSpaceButton" }, HealthChecks.FreeSpace, HealthChecks.PendingRestart, HealthView.Network),
        new ProblemPath(Problem.WindowOffScreen, WindowRescue.ProblemTitle, WindowRescue.ProblemSubtitle,
            "Choose the window you can't see. Only that window is moved onto your screen; nothing else changes.",
            Array.Empty<string>())
            { SearchTools = new[] { "WindowBackButton" } },
    };

    /// <summary>The four problems Home shows as tiles under "Something not working?", with the same titles.</summary>
    public static readonly IReadOnlyList<Problem> HomeTiles = new[] { Problem.AppWontInstall, Problem.CantSignIn, Problem.CantConnect, Problem.WindowsWontUpdate };

    /// <summary>The paths Home shows as tiles (the compliance path is on Choose a problem only).</summary>
    public static IReadOnlyList<ProblemPath> OnHome => HomeTiles.Select(Get).ToList();

    /// <summary>The Office path (kept for the callers that name it).</summary>
    public static ProblemPath Office => Get(Problem.OfficeCloses);

    /// <summary>The usual install blockers, which "An app won't install" shows above its app list.</summary>
    public static readonly IReadOnlyList<string> InstallBlockers = new[] { HealthChecks.FreeSpace, HealthChecks.PendingRestart };

    public static ProblemPath Get(Problem problem) => All.First(p => p.Problem == problem);

    /// <summary>
    /// Whether a path's verdict line already says a check's answer, so the answer line below the status
    /// would say it twice (and push the page into scrolling): the Windows Update path says Check Windows
    /// Update's. The compliance path counts its rows and is no copy of Check compliance settings.
    /// </summary>
    public static bool VerdictSays(Problem problem, ToolbeltAction action) => problem == Problem.WindowsWontUpdate && action == ToolbeltAction.CheckWindowsUpdate;

    /// <summary>The rows whose symptom words find this tool in the For IT search.</summary>
    public static IEnumerable<ProblemPath> LeadingTo(string button) => All.Where(p => (p.SearchTools ?? p.Tools).Contains(button));

    /// <summary>
    /// The tools a path shows now: the safe-mode tools only for an installed app, and Get a new IP
    /// address on "I can't connect" only while an adapter needs a new address. <paramref name="offered"/>
    /// answers that per tool button. Never a tool the organization switched off.
    /// </summary>
    public static List<string> ToolsShown(ProblemPath path, Func<string, bool> offered, IEnumerable<string> switchedOff = null)
        => path.Tools.Where(b => (offered == null || offered(b)) && ToolCatalog.Offered(b, switchedOff)).ToList();

    /// <summary>
    /// A path shows its checks first, then at most this many tools as rows. The Office path is the
    /// one exception: one row per installed Office app (up to four), the same safe-mode tool for each app.
    /// </summary>
    public const int MaxTools = 3;

    /// <summary>
    /// A path's verdict from its health rows: what needs attention, or that these checks found
    /// nothing (the path still leads to its tools when everything is green). Once Check Windows
    /// Update has run, "Windows Update keeps failing" says what it found and its step first
    /// (<paramref name="wuCheck"/>), never "no problem" next to a check that found one.
    /// </summary>
    /// <summary>The heading above a path's tools: steps in their order, or for Office the one app to choose.</summary>
    public static string ToolsHeading(Problem problem, int count)
        => count == 1 ? "Try this" : problem == Problem.OfficeCloses ? "Choose the app that closes" : "Try these, in this order";

    /// <summary>What the red outline of the long repair means, and on a blocked device why it is there.</summary>
    public static string HeavyNote(Problem problem)
        => problem == Problem.DeviceBlocked ? "Only for an old Windows version; can take up to two hours." : "When IT support asks; can take up to two hours.";

    public static (string Text, Tone Tone) Verdict(ProblemPath path, IReadOnlyList<HealthResult> rows, WuPathCheck wuCheck = null)
    {
        // Its own rows (CompliancePath.Rows) and its own words: never a verdict of compliance.
        if (path.Problem == Problem.DeviceBlocked) { return CompliancePath.Verdict(rows); }
        var check = path.Problem == Problem.WindowsWontUpdate ? wuCheck : null;
        if (check is { Clean: false }) { return (check.Text, check.Tone); }
        var mine = (rows ?? Array.Empty<HealthResult>()).Where(r => path.Rows.Contains(r.Name)).ToList();
        if (mine.Count == 0) { return ("These checks have not run yet. Use Check this PC again on Home.", Tone.Neutral); }
        var fails = mine.Where(r => r.Status == HealthStatus.Fail).ToList();
        var warns = mine.Where(r => r.Status == HealthStatus.Warn).ToList();
        if (fails.Count > 0) { return ("Problem: " + string.Join(", ", fails.Select(r => HealthView.PlainName(r.Name))) + ". " + Hint(fails[0]), Tone.Error); }
        if (warns.Count > 0) { return ("To check: " + string.Join(", ", warns.Select(r => HealthView.PlainName(r.Name))) + ". " + Hint(warns[0]), Tone.Warning); }
        if (check != null) { return (WuCheck.Name + " and these checks found no problem. Does it still not work? Use Copy details for IT, at the top right.", Tone.Success); }
        return ("These checks are OK. Does it still not work? Try the steps below.", Tone.Success);
    }

    private static string Hint(HealthResult row) => string.IsNullOrEmpty(row.HintBelow) ? "" : row.HintBelow;
}

/// <summary>What the primary button of Home does.</summary>
public enum HomeStep
{
    None,

    /// <summary>The app finding's own step (<see cref="HomeFinding.AppStep"/>).</summary>
    App,

    /// <summary>A health row's fix (<see cref="HomeFinding.Fix"/>).</summary>
    HealthFix,
}

/// <summary>The link beside Check again on Home's status card: only one that fits the finding.</summary>
public enum HomeLink
{
    None,

    /// <summary>Review affected apps: for an app finding, the app installer or the Intune connection.</summary>
    ReviewApps,

    /// <summary>Check my apps: the same app check when nothing was found (or the checks still run), in words that claim no problem.</summary>
    CheckApps,

    /// <summary>View failed settings: opens the Configuration profiles row with its failed settings.</summary>
    ViewFailedSettings,
}

/// <summary>Home: one main finding and at most one primary next step.</summary>
public sealed class HomeFinding
{
    /// <summary>The link beside Check again; none when no link fits the finding.</summary>
    public HomeLink Link { get; set; } = HomeLink.ReviewApps;

    /// <summary>
    /// The step is the dark primary button. False where Retry work apps and settings is unlikely to help
    /// (configuration profiles): then Check again is the primary button and the step a plain link.
    /// </summary>
    public bool StepIsPrimary { get; set; } = true;

    public string Title { get; set; } = "";
    public string Text { get; set; } = "";
    public Tone Tone { get; set; }
    public HomeStep Step { get; set; }
    public AppNextStep AppStep { get; set; }
    public HealthFix Fix { get; set; }

    /// <summary>The primary button's text; empty when there is no step to press.</summary>
    public string StepText { get; set; } = "";

    /// <summary>The app finding Home shows (the same object "An app won't install" shows); null for a health finding.</summary>
    public AppFinding App { get; set; }

    /// <summary>The health row (a <see cref="HealthView"/> name) a health finding is about; null otherwise.</summary>
    public string Row { get; set; }

    /// <summary>The row's status (fail or warn) for a health finding.</summary>
    public HealthStatus RowStatus { get; set; }

    /// <summary>The row's own plain title and line for this state (<see cref="HealthResult.HomeTitle"/>); empty for the row's usual words.</summary>
    public string RowTitle { get; set; } = "";
    public string RowLine { get; set; } = "";

    /// <summary>The row is about the missing app installer (IME), which no action here installs.</summary>
    public bool RowImeNotInstalled { get; set; }

    /// <summary>The service cannot be reached.</summary>
    public bool ServiceMissing { get; set; }

    /// <summary>
    /// The apps that need attention but no step from the user now (they wait, or only IT support can
    /// help), without the app of this finding: Home counts them on a calm line of their own.
    /// </summary>
    public int CalmApps { get; set; }

    /// <summary>
    /// Home's calm line in the health card, with Review to the app path: the app check's own problem when
    /// it did not run through ("The app check did not finish"), else the count of <see cref="CalmApps"/>
    /// ("2 work apps need attention", "1 other work app" beside an app finding); empty for none.
    /// </summary>
    public string CalmLine { get; set; } = "";
}

public static class HomeSummary
{
    /// <summary>
    /// The main finding, only for something the user must act on now: the service being offline
    /// first (then nothing else is known), else the first app that needs a step from the user, else the
    /// worst health row with a step of its own. An app that only waits, or that only IT support can
    /// help, never becomes the headline: Home then says calmly that there is nothing to do, and counts
    /// those apps on a line of their own (<see cref="HomeFinding.CalmApps"/>).
    /// </summary>
    /// <param name="switchedOff">The tools the organization switched off; Home never offers one as its step.</param>
    public static HomeFinding Build(IReadOnlyList<HealthResult> rows, AppDiagnosis diagnosis, bool serviceMissing, IEnumerable<string> switchedOff = null)
    {
        if (serviceMissing)
        {
            return new HomeFinding
            {
                Title = "The " + ProductInfo.DisplayName + " service is not available",
                Text = "The checks that need it, the app diagnosis and the repairs cannot run. Restart the device; if it stays like this, copy details for IT and send it to your IT support.",
                Tone = Tone.Error,
                Step = HomeStep.App,
                AppStep = AppNextStep.CopyForIt,
                StepText = StepText(AppNextStep.CopyForIt),
                Link = HomeLink.None,
                ServiceMissing = true,
            };
        }
        var attention = diagnosis?.Attention.ToList() ?? new List<AppFinding>();
        var app = attention.FirstOrDefault(a => UserMustAct(a, switchedOff));
        // The apps that need attention but not from the user now: counted on Home's calm line.
        var calmApps = attention.Count(a => !ReferenceEquals(a, app));
        // A diagnosis that did not run through (not available, did not finish, service not reached) is no step
        // for the user either, but it is said: the apps were not checked.
        var problem = diagnosis?.Problem;
        var calmLine = problem != null ? ProblemLine(problem) : CalmAppsLine(calmApps, other: app != null);
        if (app != null)
        {
            var choose = app.SameNameAsAnother;
            var step = choose ? AppNextStep.ChooseApp : app.Next;
            return new HomeFinding
            {
                Title = choose ? "More than one app is called " + app.App.Label : app.Title,
                Text = choose ? "Open the list and choose the one you mean; each has its own next step." : app.Text,
                Tone = app.Severity == FindingSeverity.Error ? Tone.Error : app.AfterRemedy == PostCheckState.AwaitingEvidence ? Tone.Neutral : Tone.Warning,
                Step = HomeStep.App,
                AppStep = step,
                // Home names Retry work apps and settings in plain words; the app page keeps its name.
                StepText = step == AppNextStep.RetryAppsAndPolicies ? Words.RetryStep : StepText(step),
                App = app,
                CalmApps = calmApps,
                CalmLine = calmLine,
            };
        }
        var list = rows ?? Array.Empty<HealthResult>();
        var worst = list.FirstOrDefault(r => r.Status == HealthStatus.Fail && RowMustAct(r, switchedOff))
            ?? list.FirstOrDefault(r => r.Status == HealthStatus.Warn && RowMustAct(r, switchedOff));
        if (worst != null)
        {
            var fix = ToolCatalog.FixOff(worst.Fix, switchedOff) ? HealthFix.None : worst.Fix;
            return new HomeFinding
            {
                Title = worst.Name + ": " + worst.StatusWord,
                Text = string.IsNullOrEmpty(worst.HintBelow) ? worst.Detail : worst.HintBelow,
                Tone = worst.Status == HealthStatus.Fail ? Tone.Error : Tone.Warning,
                Step = fix == HealthFix.None ? HomeStep.None : HomeStep.HealthFix,
                Fix = fix,
                StepText = Words.FixText(fix),
                Link = LinkFor(worst.Name),
                Row = worst.Name,
                RowStatus = worst.Status,
                RowTitle = worst.HomeTitle ?? "",
                RowLine = worst.HomeLine ?? "",
                RowImeNotInstalled = worst.ImeNotInstalled,
                StepIsPrimary = fix != HealthFix.RetryAppsAndPolicies || RetryHelps(worst.Name),
                CalmApps = calmApps,
                CalmLine = calmLine,
            };
        }
        var calmRow = list.FirstOrDefault(r => r.Status == HealthStatus.Fail) ?? list.FirstOrDefault(r => r.Status == HealthStatus.Warn);
        if (list.Count > 0 && (calmRow != null || calmApps > 0 || problem != null))
        {
            // Something needs attention, but not from the user now: no severity word, no step. The
            // health card and the calm line say what; the link fits the row (View failed settings) or,
            // without one, the calm line's own Review is the way to the apps.
            var link = calmRow != null ? LinkFor(calmRow.Name) : HomeLink.None;
            if (link == HomeLink.ReviewApps && calmLine.Length > 0) { link = HomeLink.None; }
            return new HomeFinding
            {
                Title = CalmTitle,
                // The line fits what is calm: rows for IT support, apps that wait or are for IT, or an app check that did not run through.
                Text = calmRow != null ? CalmText : problem != null ? CalmAppCheckText : CalmAppsOnlyText,
                Tone = Tone.Neutral,
                Link = link,
                CalmApps = calmApps,
                CalmLine = calmLine,
            };
        }
        var appsChecked = diagnosis != null && diagnosis.Run == DiagnosisRunState.Finished;
        return new HomeFinding
        {
            // The title claims only what was checked, never "Everything looks fine" before the
            // app diagnosis ran; the line says what was not checked and the way in for a
            // complaint that is still there.
            Title = list.Count == 0 ? "Checking this device..." : CleanTitle,
            Text = list.Count == 0 ? "" : appsChecked ? CleanAppsChecked : CleanAppsNotChecked,
            Tone = list.Count == 0 || !appsChecked ? Tone.Neutral : Tone.Success,
            Link = HomeLink.CheckApps,
            CalmApps = calmApps,
            CalmLine = calmLine,
        };
    }

    /// <summary>
    /// The app needs a step from the user now: a restart, a retry, a connection test (unless it is
    /// switched off), Company Portal for an available app that failed, choosing between two apps of
    /// one name, or checking again after a step the user took. Not an app that only waits for its own
    /// attempt, one only IT support can help (Copy details for IT, also when an old record made that
    /// its step), or one without a step.
    /// </summary>
    public static bool UserMustAct(AppFinding app, IEnumerable<string> switchedOff = null)
    {
        if (app == null) { return false; }
        if (app.SameNameAsAnother) { return true; }
        return app.Next switch
        {
            AppNextStep.Restart or AppNextStep.RetryAppsAndPolicies or AppNextStep.ChooseApp => true,
            AppNextStep.ConnectivityTest => !ToolCatalog.FixOff(HealthFix.ConnectivityTest, switchedOff),
            AppNextStep.OpenCompanyPortal => app.Case == AppCase.AvailableFailed,
            AppNextStep.CheckAgain => app.Remedy?.Kind is RemedyKind k && k != RemedyKind.CopyForIt,
            _ => false,
        };
    }

    /// <summary>
    /// One of the apps that need attention asks the user for a step now (<see cref="UserMustAct"/>): Home's
    /// headline and the app diagnosis's status line then name it; otherwise both stay calm.
    /// </summary>
    public static bool AnyUserMustAct(AppDiagnosis diagnosis, IEnumerable<string> switchedOff = null)
        => diagnosis?.Attention.Any(a => UserMustAct(a, switchedOff)) == true;

    /// <summary>
    /// A health row that is not OK asks the user for a step now: it has a fix that is not switched off,
    /// it is the waiting restart, or its step is the user's own in Windows (set up a PIN). Not configuration profiles or Windows Hello (for IT support), not the
    /// missing app installer (nothing to do on this PC), and not a row that could not be read.
    /// </summary>
    public static bool RowMustAct(HealthResult row, IEnumerable<string> switchedOff = null)
    {
        if (row == null || row.Status == HealthStatus.Pass || row.ServiceUnavailable || row.NotRead || row.ImeNotInstalled) { return false; }
        if (row.UserStep) { return true; }
        if (row.Name is HealthChecks.Profiles or HealthChecks.WindowsHello) { return false; }
        if (row.Name == HealthChecks.PendingRestart) { return true; }
        return row.Fix != HealthFix.None && !ToolCatalog.FixOff(row.Fix, switchedOff);
    }

    /// <summary>Home's title when something needs attention, but not from the user now.</summary>
    public const string CalmTitle = "Nothing for you to do right now";

    /// <summary>The line under it when a health check needs IT support (or could not be read).</summary>
    public const string CalmText = "What still needs attention is for your IT support, or sorts itself out. Still a problem? Choose it below.";

    /// <summary>The line under it when the checks are fine and only work apps wait or need IT support.</summary>
    public const string CalmAppsOnlyText = "The checks of this PC are fine; the work apps below wait for their next try or need your IT support.";

    /// <summary>The line under it when the checks are fine but the app check did not run through; it claims nothing about the apps.</summary>
    public const string CalmAppCheckText = "The checks of this PC are fine, but your apps could not be checked this time.";

    /// <summary>
    /// Home's calm line for the apps that need attention but no step from the user ("2 work apps
    /// need attention"; "1 other work app needs attention" beside an app finding); empty for none.
    /// </summary>
    public static string CalmAppsLine(int apps, bool other = false) => apps <= 0 ? "" : Words.Count(apps, other ? "other work app" : "work app") + (apps == 1 ? " needs attention" : " need attention");

    /// <summary>Home's calm line for an app check that did not run through, by its kind; it never claims the apps were checked.</summary>
    public static string ProblemLine(AppFinding problem) => problem?.Case switch
    {
        null => "",
        AppCase.ServiceTooOld => "The app check is not available on this device yet",
        AppCase.ServiceOffline => "Your apps could not be checked",
        _ => "The app check did not finish",
    };

    /// <summary>Home's title when the checks found nothing: it claims only these checks.</summary>
    public const string CleanTitle = "No problems found in these checks";

    /// <summary>The line under it once the app check ran too.</summary>
    public const string CleanAppsChecked = "No app needs attention either. Still a problem? Choose it below.";

    /// <summary>The line under it while the apps were not checked.</summary>
    public const string CleanAppsNotChecked = "Your apps are not checked yet: choose Check my apps. Still a problem? Choose it below.";

    /// <summary>
    /// Retry work apps and settings is the primary button only where it can help: the app installer
    /// (IME) and the Intune connection (and an app finding, whose own step it is). For configuration
    /// profiles a sync is unlikely to help, so Check again is primary and Retry a plain link.
    /// </summary>
    public static bool RetryHelps(string row) => row is HealthView.AppInstaller or HealthView.IntuneConnection;

    /// <summary>The link that fits a health finding: Review affected apps for the rows about apps, View failed settings for profiles, else none.</summary>
    public static HomeLink LinkFor(string row) => row switch
    {
        HealthView.AppInstaller or HealthView.IntuneConnection => HomeLink.ReviewApps,
        HealthChecks.Profiles => HomeLink.ViewFailedSettings,
        _ => HomeLink.None,
    };

    /// <summary>
    /// Words a person who knows nothing about computers does not know; never on Home's first
    /// screen (its title and line). They stay in the rows' details, the help texts and For IT support.
    /// </summary>
    public static readonly IReadOnlyList<string> TechnicalWords = new[] { "IME", "MDM", "PRT", "Intune", "Entra", "Management Extension", "OMA", "CSP", "dsreg", "0x" };

    /// <summary>The text holds one of <see cref="TechnicalWords"/> (as a word; "0x" as the start of a code).</summary>
    public static bool HasTechnicalWords(string text)
    {
        if (string.IsNullOrEmpty(text)) { return false; }
        foreach (var word in TechnicalWords)
        {
            for (var at = text.IndexOf(word, StringComparison.Ordinal); at >= 0; at = text.IndexOf(word, at + 1, StringComparison.Ordinal))
            {
                var before = at == 0 || !char.IsLetterOrDigit(text[at - 1]);
                var end = at + word.Length;
                var after = word == "0x" || end >= text.Length || !char.IsLetter(text[end]);
                if (before && after) { return true; }
            }
        }
        return false;
    }

    /// <summary>
    /// Home's title in plain words: a health finding by what it means for the user ("Your PC needs
    /// a restart"), an app finding by its own title unless that names a technical word, the rest as built.
    /// </summary>
    public static string PlainTitle(HomeFinding finding)
    {
        if (finding == null) { return ""; }
        if (finding.Row != null) { return finding.RowTitle.Length > 0 ? finding.RowTitle : PlainRow(finding.Row, finding.RowStatus, finding.RowImeNotInstalled).Title; }
        if (finding.App != null && HasTechnicalWords(finding.Title))
        {
            var label = finding.App.App?.Label;
            return string.IsNullOrEmpty(label) ? "An app needs attention" : label + ": needs attention";
        }
        return finding.Title;
    }

    /// <summary>
    /// Home's one line in plain words: for a health finding what it means; for an app finding its
    /// next step's first sentence; otherwise the finding's first sentence; empty when that line would
    /// name a technical word.
    /// </summary>
    public static string PlainText(HomeFinding finding)
    {
        if (finding == null) { return ""; }
        if (finding.Row != null) { return finding.RowTitle.Length > 0 ? finding.RowLine : PlainRow(finding.Row, finding.RowStatus, finding.RowImeNotInstalled).Line; }
        var text = finding.App != null && !string.IsNullOrEmpty(finding.App.NextText) ? finding.App.NextText : finding.Text;
        var line = HealthResult.FirstSentence(text ?? "");
        return HasTechnicalWords(line) ? "" : line;
    }

    /// <summary>
    /// A health row's plain title and line on Home, by its status (a problem, or one to check). While the
    /// app installer (IME) is not installed no action here helps, so its row never asks for a new try.
    /// </summary>
    public static (string Title, string Line) PlainRow(string row, HealthStatus status, bool imeNotInstalled = false)
    {
        if (imeNotInstalled)
        {
            return ("Work apps can't be installed yet", "Your organization sets this up with the first work app it sends, so there is nothing to do on this PC.");
        }
        var fail = status == HealthStatus.Fail;
        return row switch
        {
            HealthView.IntuneConnection => (fail ? "This PC has lost its link to your organization" : "This PC has not checked in with your organization lately",
                "Work apps and settings may not arrive until this is fixed."),
            HealthView.AppInstaller => (fail ? "Work apps can't be installed right now" : "Work apps may install slowly right now",
                "The part of Windows that installs work apps needs a new try."),
            HealthView.WorkAccount => (fail ? "Your work account has a sign-in problem" : "Your work account needs a check",
                "Teams, Outlook and other work apps may keep asking you to sign in."),
            // The row's own words come from the row (WorkAccountRows.Hello); this is the fallback.
            HealthChecks.WindowsHello => ("Windows Hello needs a check", "Your IT support can see what is missing."),
            HealthView.Network => (fail ? "This PC can't reach work services" : "This PC has trouble reaching work services",
                "Check your Wi-Fi or network cable first."),
            HealthChecks.Profiles => (fail ? "Some work settings were not applied" : "Some work settings need a check",
                "Your IT support can see which ones."),
            HealthChecks.FreeSpace => (fail ? "Your disk is almost full" : "Your disk is getting full",
                "Free up space so apps and updates can install."),
            HealthChecks.PendingRestart => ("Your PC needs a restart",
                "Restart when you can, so updates and apps can finish."),
            HealthChecks.Clock => (fail ? "Your PC's clock is wrong" : "Your PC's clock is a bit off",
                "A wrong time can stop you from signing in."),
            HealthChecks.Defender => (fail ? "Virus protection needs attention" : "Virus protection needs a check",
                "Its protection may be out of date."),
            _ => (HealthView.PlainName(row) + (fail ? ": a problem" : ": " + Words.AWarning), ""),
        };
    }

    /// <summary>
    /// The severity word of Home's status card, written out so the coloured edge never
    /// carries it alone: "PROBLEM" for an error, "WARNING" for a warning (the word a row's badge and the count use), none otherwise.
    /// </summary>
    public static string SeverityWord(HomeFinding finding) => finding?.Tone switch
    {
        Tone.Error => "PROBLEM",
        Tone.Warning => Words.WarningBadge,
        _ => "",
    };

    /// <summary>The app page's button that reads the app again, and Home's step of the same name.</summary>
    public const string CheckAppAgain = "Check this app again";

    /// <summary>The primary button's text for an app step; empty for a step that is not a button.</summary>
    public static string StepText(AppNextStep step) => step switch
    {
        AppNextStep.CopyForIt => "Copy details for IT",
        AppNextStep.ConnectivityTest => "Check Microsoft connections",
        AppNextStep.RetryAppsAndPolicies => "Retry work apps and settings",
        AppNextStep.OpenCompanyPortal => "Open in Company Portal",
        AppNextStep.ChooseApp => "Choose the app",
        AppNextStep.CheckAgain => CheckAppAgain,
        _ => "",
    };
}

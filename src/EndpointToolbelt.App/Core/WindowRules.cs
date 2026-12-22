using System.Collections.Generic;
using EndpointToolbelt.Protocol;

namespace EndpointToolbelt.App.Core;

/// <summary>The window's buttons, for the rules about when they can be used.</summary>
public enum AppButton
{
    Retry,
    Package,
    Report,
    Logs,
    ClearCache,
    Connectivity,
    Portal,
    FullReset,
    RepairWu,
    Refresh,
    BackupKey,
    SyncClock,
    UpdateDefender,
    FreeSpace,
    RefreshSignIn,
    ResetSignIn,
    TeamsCache,

    /// <summary>The read-only app diagnosis: it runs in the service.</summary>
    Diagnose,

    /// <summary>Bring my window back (its tool button and Bring it back): it runs in the app, as the user.</summary>
    WindowBack,

    /// <summary>Start Word or Excel in safe mode: it runs in the app, as the user.</summary>
    WordSafe,
    ExcelSafe,

    /// <summary>Start Outlook (classic) or PowerPoint in safe mode, and Reset OneDrive: they run in the app, as the user.</summary>
    OutlookSafe,
    PowerPointSafe,
    ResetOneDrive,

    /// <summary>Get a new IP address (its tool button and Get a new address): the renew runs in the service.</summary>
    RenewIp,

    /// <summary>Check Windows Update: the read-only check runs in the service.</summary>
    CheckWu,

    /// <summary>Check Defender blocks: the read-only check runs in the service.</summary>
    CheckDefender,

    /// <summary>Check compliance settings: it reads in the app, as the user; the readouts come from the service's status.</summary>
    Compliance,

    /// <summary>
    /// Analyze disk space (Home's button and its tool) opens its page: the folder scan runs in the app, as
    /// the user, and the page's measurement in the service says itself when it has to wait.
    /// </summary>
    AnalyzeDisk,
}

/// <summary>
/// Which buttons can be used. Tools run beside each other: a run of the window's own in the service
/// moves to the Running list when another tool starts, so only the tool already running, a tool
/// that may not run beside a running action (the caller's own or anyone's, <see cref="ActionConflicts"/>)
/// and, past <see cref="ActionConflicts.RunsPerCaller"/> runs of the caller's own, the service's
/// tools wait. Work of the window's own that cannot move aside (a tool that works in the app, the
/// health checks, a confirmation) holds the status area: then only the service tools that start
/// straight into the Running list can be used. Repairs only while the service runs.
/// </summary>
public static class ButtonRules
{
    /// <summary>The action a button starts in the service; null for a button that works in the app only.</summary>
    public static ToolbeltAction? ServiceAction(AppButton button) => button switch
    {
        AppButton.Retry => ToolbeltAction.RetryAppsAndPolicies,
        AppButton.Package => ToolbeltAction.CollectDiag,
        AppButton.ClearCache => ToolbeltAction.ClearAppCache,
        AppButton.FullReset => ToolbeltAction.FullReset,
        AppButton.RepairWu => ToolbeltAction.RepairWU,
        AppButton.BackupKey => ToolbeltAction.BackupRecoveryKey,
        AppButton.SyncClock => ToolbeltAction.SyncClock,
        AppButton.UpdateDefender => ToolbeltAction.UpdateDefender,
        AppButton.FreeSpace => ToolbeltAction.FreeDiskSpace,
        AppButton.Diagnose => ToolbeltAction.DiagnoseApps,
        AppButton.RenewIp => ToolbeltAction.RenewIpAddress,
        AppButton.CheckWu => ToolbeltAction.CheckWindowsUpdate,
        AppButton.CheckDefender => ToolbeltAction.CheckDefenderBlocks,
        _ => null,
    };

    /// <summary>
    /// The service tools that can start while the window's status area is held by other work: they
    /// ask at most a confirmation and go straight into the Running list. The others first read or
    /// show something in the window (the support package builds the device report, the retry reads
    /// the apps, the app diagnosis fills the app list, the full reset closes Company Portal, the IP
    /// address renew has its adapter page).
    /// </summary>
    public static bool StartsBeside(AppButton button)
        => button is AppButton.CheckWu or AppButton.CheckDefender or AppButton.SyncClock or AppButton.UpdateDefender
            or AppButton.BackupKey or AppButton.ClearCache or AppButton.FreeSpace or AppButton.RepairWu;

    /// <summary>What a tool that waits for a running action says (on hover and to a screen reader).</summary>
    public static string WaitingText(ToolbeltAction running) =>
        "A conflicting action is running on this device (" + ActionText.Name(running) + "). This tool can start when it has finished.";

    /// <summary>The status line when a tool that waits is pressed for the user.</summary>
    public static string WaitStatus(ToolbeltAction running) =>
        "A conflicting action is running on this device (" + ActionText.Name(running) + "). Wait until it has finished.";

    /// <summary>What a tool says while it runs already (it does not start twice).</summary>
    public const string AlreadyRunningText = "This tool is running. You can follow it with the running button at the bottom of the window.";

    /// <summary>What the service tools say while the caller has as many runs as it may have.</summary>
    public static readonly string TooManyText =
        "You have " + ActionConflicts.RunsPerCaller.ToString(System.Globalization.CultureInfo.InvariantCulture) + " actions running. This tool can start when one of them has finished.";

    /// <summary>What a tool says while other work of the window holds the status area.</summary>
    public const string WindowBusyText = "Another tool is working in this window. This tool can start when it has finished.";

    /// <summary>The status line, and the help text of the repair buttons, while the service cannot be reached.</summary>
    public const string ServiceMissing =
        "The " + ProductInfo.DisplayName + " service is not available, so repairs cannot start. Press Check this PC again on Home, or restart the device; if this stays, contact your IT support. You can still view the device report.";

    /// <summary>The button starts work in the service (the engine), so it needs the service.</summary>
    public static bool NeedsService(AppButton button)
        => button is AppButton.Retry or AppButton.Package or AppButton.ClearCache or AppButton.FullReset or AppButton.RepairWu
            or AppButton.BackupKey or AppButton.SyncClock or AppButton.UpdateDefender or AppButton.FreeSpace or AppButton.Diagnose or AppButton.RenewIp or AppButton.CheckWu or AppButton.CheckDefender;

    /// <param name="button">The button.</param>
    /// <param name="busy">Work of the window's own holds the status area and cannot move aside.</param>
    /// <param name="serviceMissing">The service could not be reached.</param>
    /// <param name="waitsFor">The running action this button's action may not run beside (see <see cref="RunGate"/>), or null.</param>
    public static bool IsEnabled(AppButton button, bool busy, bool serviceMissing, ToolbeltAction? waitsFor = null)
        => !busy && !(serviceMissing && NeedsService(button)) && !(waitsFor.HasValue && ServiceAction(button).HasValue);
}

/// <summary>
/// What runs on the device by the service's status and the window's own runs, and which action
/// waits for which (one table with the service: <see cref="ActionConflicts"/>).
/// </summary>
public static class RunGate
{
    /// <summary>
    /// The actions running for others. An older service names one action only and runs one at a
    /// time: then every action waits for it (<paramref name="olderService"/>).
    /// </summary>
    public static List<ToolbeltAction> Others(StatusInfo status, out bool olderService)
    {
        olderService = false;
        var others = new List<ToolbeltAction>();
        if (status == null) { return others; }
        if (status.RunningActions == null)
        {
            olderService = status.RunningAction.HasValue;
            if (status.RunningAction.HasValue) { others.Add(status.RunningAction.Value); }
        }
        else { others.AddRange(status.RunningActions); }
        // The caller's own runs are not someone else's.
        foreach (var own in OwnRuns(status)) { others.Remove(own); }
        return others;
    }

    /// <summary>The caller's own runs that go on by the status (an older service runs one per caller).</summary>
    public static List<ToolbeltAction> OwnRuns(StatusInfo status)
    {
        var own = new List<ToolbeltAction>();
        if (status == null) { return own; }
        if (status.OwnRuns != null)
        {
            foreach (var run in status.OwnRuns) { own.Add(run.Action); }
        }
        else if (status.LastResultInProgress && status.LastResultAction.HasValue) { own.Add(status.LastResultAction.Value); }
        return own;
    }

    /// <summary>
    /// The running action <paramref name="action"/> may not run beside, or null: one running for
    /// others by the status, or one of the window's own runs (<paramref name="own"/>).
    /// </summary>
    public static ToolbeltAction? WaitsFor(ToolbeltAction action, StatusInfo status, IEnumerable<ToolbeltAction> own = null)
    {
        var others = Others(status, out var olderService);
        if (olderService && others.Count > 0) { return others[0]; }
        var running = new List<ToolbeltAction>(others);
        if (own != null)
        {
            foreach (var run in own)
            {
                // The same action is not a conflict but a run already going on (see ButtonState.Why).
                if (run != action) { running.Add(run); }
            }
        }
        return ActionConflicts.FirstConflict(action, running);
    }
}

/// <summary>Why a button cannot be used now; None when it can.</summary>
public enum ButtonBlock
{
    None,
    ServiceMissing,

    /// <summary>Work of the window that cannot move aside holds the status area.</summary>
    WindowBusy,

    /// <summary>The same tool runs already.</summary>
    AlreadyRunning,

    /// <summary>The caller has as many runs as it may have.</summary>
    TooMany,

    /// <summary>A running action it may not run beside (<see cref="ButtonState.WaitsFor"/>).</summary>
    Conflict,
}

/// <summary>
/// The window's state for its buttons: its own work in the status area (a run in the service that
/// can move to the Running list, or other work that cannot), its runs in the Running list and the
/// disk page's measurement, what runs on the device for others, and whether the service can be
/// reached. Changed only on the window's thread.
/// </summary>
public sealed class ButtonState
{
    private readonly List<ToolbeltAction> _aside = new();

    /// <summary>Work of the window's own holds the status area (a button handler runs).</summary>
    public bool Busy { get; set; }

    /// <summary>A run goes on in the service and the window follows it in the status area.</summary>
    public bool Following { get; private set; }

    /// <summary>
    /// The run in the service the status area shows now, while it goes on; it moves to the Running
    /// list when another tool starts. Null while no run is shown or the work cannot move aside.
    /// </summary>
    public ToolbeltAction? Shown { get; private set; }

    /// <summary>The service could not be reached: no repair can start.</summary>
    public bool ServiceMissing { get; private set; }

    /// <summary>The service's newest status, for what runs on the device; null before the first.</summary>
    public StatusInfo Running { get; private set; }

    /// <summary>Something runs for others on the device (the window then asks again now and then).</summary>
    public bool OthersRunning => RunGate.Others(Running, out _).Count > 0;

    /// <summary>The work in the status area is a run in the service that can move to the Running list.</summary>
    public bool CanMoveAside => (Busy || Following) && Shown.HasValue;

    /// <summary>Work of the window's own holds the status area and cannot move aside.</summary>
    public bool Occupied => (Busy || Following) && !Shown.HasValue;

    /// <summary>The window's own runs in the service now: the one shown, the Running list and the disk page's measurement.</summary>
    public List<ToolbeltAction> OwnRuns
    {
        get
        {
            var own = new List<ToolbeltAction>(_aside);
            if (Shown.HasValue) { own.Insert(0, Shown.Value); }
            return own;
        }
    }

    public bool IsEnabled(AppButton button) => Why(button) == ButtonBlock.None;

    /// <summary>Why the button cannot be used now, or None.</summary>
    public ButtonBlock Why(AppButton button)
    {
        if (ServiceMissing && ButtonRules.NeedsService(button)) { return ButtonBlock.ServiceMissing; }
        var action = ButtonRules.ServiceAction(button);
        if (Occupied && !(action.HasValue && ButtonRules.StartsBeside(button))) { return ButtonBlock.WindowBusy; }
        if (!action.HasValue) { return ButtonBlock.None; }
        var own = OwnRuns;
        if (own.Contains(action.Value)) { return ButtonBlock.AlreadyRunning; }
        if (own.Count >= ActionConflicts.RunsPerCaller) { return ButtonBlock.TooMany; }
        return WaitsFor(button).HasValue ? ButtonBlock.Conflict : ButtonBlock.None;
    }

    /// <summary>What a button that cannot be used says (on hover and to a screen reader); null when it can be used or says nothing.</summary>
    public string WhyText(AppButton button) => Why(button) switch
    {
        ButtonBlock.ServiceMissing => ButtonRules.ServiceMissing,
        ButtonBlock.AlreadyRunning => ButtonRules.AlreadyRunningText,
        ButtonBlock.TooMany => ButtonRules.TooManyText,
        ButtonBlock.Conflict => ButtonRules.WaitingText(WaitsFor(button).Value),
        ButtonBlock.WindowBusy => ButtonRules.WindowBusyText,
        _ => null,
    };

    /// <summary>The running action (anyone's, or the window's own) this button waits for, or null (also for a button that works in the app only).</summary>
    public ToolbeltAction? WaitsFor(AppButton button)
        => ButtonRules.ServiceAction(button) is ToolbeltAction action ? RunGate.WaitsFor(action, Running, OwnRuns) : null;

    /// <summary>A status of the service came in: what runs on the device now.</summary>
    public void SetRunning(StatusInfo status) => Running = status;

    /// <summary>The window's own runs besides the one shown: the Running list and the disk page's measurement.</summary>
    public void SetAside(IEnumerable<ToolbeltAction> runs)
    {
        _aside.Clear();
        if (runs != null) { _aside.AddRange(runs); }
    }

    /// <summary>The status area shows this run in the service now (null: none, or work that cannot move aside).</summary>
    public void Show(ToolbeltAction? action) => Shown = action;

    /// <summary>The button is off because the service is missing (it then says so).</summary>
    public bool OffForService(AppButton button) => ServiceMissing && ButtonRules.NeedsService(button);

    public void StartFollowing() => Following = true;

    /// <summary>The followed run ended (its result is in, the app stopped waiting for it, or it moved to the Running list).</summary>
    public void StopFollowing() => Following = false;

    /// <summary>
    /// The window stopped following a run because the service did not answer for a while: the
    /// service counts as missing until a status request or the watcher reaches it again.
    /// </summary>
    public void FollowingGaveUp()
    {
        Following = false;
        ServiceMissing = true;
    }

    /// <summary>A status request or the watcher reached the service.</summary>
    public void ServiceReached() => ServiceMissing = false;

    /// <summary>A status request found no service, or the watcher lost it.</summary>
    public void ServiceLost() => ServiceMissing = true;
}

/// <summary>What a status change is, for the decision whether a screen reader hears it.</summary>
public enum StatusChange
{
    /// <summary>Any status set once: a run starts or ends, a check, a message.</summary>
    Once,

    /// <summary>A repeated update while a run goes on (the minutes of a background run).</summary>
    LiveUpdate,

    /// <summary>
    /// A status a screen reader does not need: one put back after a short check, or one replaced
    /// at once by another status (which is announced).
    /// </summary>
    Quiet,
}

/// <summary>
/// Which status changes are announced. A long background run updates its status every minute;
/// a screen reader hears it at the start, at each new engine step and at the end, not every
/// minute (the visual status still updates).
/// </summary>
public static class Announcements
{
    /// <param name="change">What kind of status change it is.</param>
    /// <param name="announcedStep">The engine step that was last announced (null when none).</param>
    /// <param name="currentStep">The engine step the run is in now (null when none).</param>
    public static bool ShouldAnnounce(StatusChange change, string announcedStep, string currentStep) => change switch
    {
        StatusChange.Once => true,
        StatusChange.LiveUpdate => currentStep != null && currentStep != announcedStep,
        _ => false,
    };
}

/// <summary>The page a result belongs to, where the link beside View details leads.</summary>
public enum ResultPage
{
    /// <summary>No page of its own: the result stays on the page it ran on, and no link is shown.</summary>
    None,

    /// <summary>The app path's list "Apps that need attention" (never one app: several may fail).</summary>
    AppsNeedingAttention,
}

/// <summary>
/// The link in the status line to the page a result belongs to ("Show apps" after the app diagnosis):
/// shown only while no run goes on and the user is not on that page already. It never changes the
/// result's word or tone.
/// </summary>
public static class ResultLinks
{
    /// <summary>The page a run's result belongs to, by the action that ran; none for an action without one.</summary>
    public static ResultPage PageOf(ToolbeltAction? action) => action switch
    {
        ToolbeltAction.DiagnoseApps or ToolbeltAction.RetryAppsAndPolicies => ResultPage.AppsNeedingAttention,
        _ => ResultPage.None,
    };

    /// <summary>The link's text with its access key (Alt+Y); empty for none.</summary>
    public static string Text(ResultPage page) => page == ResultPage.AppsNeedingAttention ? "Show m_y apps" : "";

    /// <summary>The link's name for a screen reader.</summary>
    public static string Name(ResultPage page) => page == ResultPage.AppsNeedingAttention ? "Show apps that need attention" : "";

    /// <summary>What the link does, for a screen reader and on hover.</summary>
    public static string HelpText(ResultPage page) => page == ResultPage.AppsNeedingAttention
        ? "Opens the list of apps that need attention, where each app shows its state and its next step."
        : "";

    /// <summary>The link is shown: the result has a page, nothing runs, and that page is not the one shown.</summary>
    public static bool Shown(ResultPage page, bool running, bool onThatPage) => page != ResultPage.None && !running && !onThatPage;
}

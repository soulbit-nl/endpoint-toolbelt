using System;
using System.Collections.Generic;

namespace EndpointToolbelt;

/// <summary>
/// Which runs may go on at the same time. The service enforces it for every caller; the app uses
/// the same table to say which tools wait for a running one. Three rules:
/// <list type="bullet">
/// <item>Actions that change the device share one slot: at most one runs at a time, device-wide.</item>
/// <item>Reads (the read-only checks, the support package and the device diagnosis) run beside
/// each other, at most <see cref="ReadPoolSize"/> at a time device-wide.</item>
/// <item>A read does not run beside a change it would read in the middle of (the table below);
/// every read waits for Sync the clock and Get a new IP address, which change the time stamps and
/// the network every read relies on, and the support package waits for every change.</item>
/// </list>
/// A caller runs up to <see cref="RunsPerCaller"/> things at a time under the same rules, never
/// the same action twice; each run has a stored result of its own.
/// </summary>
public static class ActionConflicts
{
    /// <summary>Reads that may run at the same time on the device (each is one engine process).</summary>
    public const int ReadPoolSize = 3;

    /// <summary>Runs one caller (a user, or the trusted service caller) may have at a time, the device diagnosis included.</summary>
    public const int RunsPerCaller = 3;

    /// <summary>The changes every read waits for.</summary>
    private static readonly ToolbeltAction[] EveryRead = { ToolbeltAction.SyncClock, ToolbeltAction.RenewIpAddress };

    /// <summary>The changes the app diagnosis and the device diagnosis do not run beside: they would read app state in the middle of them.</summary>
    private static readonly ToolbeltAction[] AppState = { ToolbeltAction.RetryAppsAndPolicies, ToolbeltAction.ClearAppCache, ToolbeltAction.FullReset };

    /// <summary>Per read: the changes it does not run beside (on top of <see cref="EveryRead"/>).</summary>
    private static readonly Dictionary<ToolbeltAction, ToolbeltAction[]> ReadConflicts = new()
    {
        [ToolbeltAction.DiagnoseApps] = AppState,
        [ToolbeltAction.CheckWindowsUpdate] = new[] { ToolbeltAction.RepairWU },
        [ToolbeltAction.CheckDefenderBlocks] = new[] { ToolbeltAction.UpdateDefender },
        [ToolbeltAction.MeasureDiskSpace] = new[] { ToolbeltAction.FreeDiskSpace },
    };

    /// <summary>
    /// The action changes the device (it takes the one changing slot): not a read-only check and
    /// not the support package. An action this table does not know counts as a change.
    /// </summary>
    public static bool ChangesTheDevice(ToolbeltAction action)
    {
        if (!ActionCatalog.IsDefined(action)) { return true; }
        var info = ActionCatalog.Get(action);
        return !info.ReadOnly && !info.ProducesFile;
    }

    /// <summary>The two actions may not run at the same time (the order does not matter).</summary>
    public static bool Conflict(ToolbeltAction a, ToolbeltAction b)
    {
        var changesA = ChangesTheDevice(a);
        var changesB = ChangesTheDevice(b);
        if (changesA && changesB) { return true; }
        if (!changesA && !changesB) { return false; }
        return changesA ? ReadWaitsFor(b, a) : ReadWaitsFor(a, b);
    }

    /// <summary>The device diagnosis does not run beside this action (the same rule as the app diagnosis).</summary>
    public static bool ConflictsWithDeviceDiagnosis(ToolbeltAction action)
        => ChangesTheDevice(action) && (Array.IndexOf(EveryRead, action) >= 0 || Array.IndexOf(AppState, action) >= 0);

    /// <summary>The first of <paramref name="running"/> that <paramref name="requested"/> may not run beside, or null.</summary>
    public static ToolbeltAction? FirstConflict(ToolbeltAction requested, IEnumerable<ToolbeltAction> running)
    {
        if (running == null) { return null; }
        foreach (var other in running)
        {
            if (Conflict(requested, other)) { return other; }
        }
        return null;
    }

    private static bool ReadWaitsFor(ToolbeltAction read, ToolbeltAction change)
    {
        if (Array.IndexOf(EveryRead, change) >= 0) { return true; }
        // The support package, and a read this table does not name, wait for every change.
        if (!ReadConflicts.TryGetValue(read, out var changes)) { return true; }
        return Array.IndexOf(changes, change) >= 0;
    }
}

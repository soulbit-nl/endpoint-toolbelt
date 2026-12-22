using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using EndpointToolbelt.App.Core;
using EndpointToolbelt.Engine;
using EndpointToolbelt.Platform;
using EndpointToolbelt.Protocol;
using EndpointToolbelt.Service;
using EndpointToolbelt.Service.Configuration;
using EndpointToolbelt.Service.Engine;
using EndpointToolbelt.Service.Rules;
using EndpointToolbelt.Service.State;
using Xunit;

namespace EndpointToolbelt.Tests;

/// <summary>The table of which actions may run at the same time, shared by the service and the app.</summary>
public class ActionConflictTableTests
{
    private static readonly ToolbeltAction[] Changes =
    {
        ToolbeltAction.RetryAppsAndPolicies, ToolbeltAction.ClearAppCache, ToolbeltAction.FullReset, ToolbeltAction.RepairWU,
        ToolbeltAction.BackupRecoveryKey, ToolbeltAction.SyncClock, ToolbeltAction.UpdateDefender, ToolbeltAction.FreeDiskSpace,
        ToolbeltAction.RenewIpAddress,
    };

    private static readonly ToolbeltAction[] Reads =
    {
        ToolbeltAction.DiagnoseApps, ToolbeltAction.CheckWindowsUpdate, ToolbeltAction.CheckDefenderBlocks,
        ToolbeltAction.MeasureDiskSpace, ToolbeltAction.CollectDiag,
    };

    [Fact]
    public void Every_action_is_either_a_change_or_a_read()
    {
        Assert.Equal(ActionCatalog.All.OrderBy(a => a), Changes.Concat(Reads).OrderBy(a => a));
        Assert.All(Changes, a => Assert.True(ActionConflicts.ChangesTheDevice(a)));
        Assert.All(Reads, a => Assert.False(ActionConflicts.ChangesTheDevice(a)));
        // An action the table does not know is treated as a change.
        Assert.True(ActionConflicts.ChangesTheDevice((ToolbeltAction)99));
    }

    [Fact]
    public void Changes_share_one_slot_and_reads_run_beside_each_other()
    {
        foreach (var a in Changes) { Assert.All(Changes, b => Assert.True(ActionConflicts.Conflict(a, b))); }
        foreach (var a in Reads) { Assert.All(Reads, b => Assert.False(ActionConflicts.Conflict(a, b))); }
    }

    [Theory]
    [InlineData(ToolbeltAction.DiagnoseApps, new[] { ToolbeltAction.RetryAppsAndPolicies, ToolbeltAction.ClearAppCache, ToolbeltAction.FullReset })]
    [InlineData(ToolbeltAction.CheckWindowsUpdate, new[] { ToolbeltAction.RepairWU })]
    [InlineData(ToolbeltAction.CheckDefenderBlocks, new[] { ToolbeltAction.UpdateDefender })]
    [InlineData(ToolbeltAction.MeasureDiskSpace, new[] { ToolbeltAction.FreeDiskSpace })]
    public void A_read_waits_for_the_changes_it_would_read_in_the_middle_of_and_for_the_clock_and_the_network(ToolbeltAction read, ToolbeltAction[] own)
    {
        var expected = new HashSet<ToolbeltAction>(own) { ToolbeltAction.SyncClock, ToolbeltAction.RenewIpAddress };
        foreach (var change in Changes)
        {
            Assert.Equal(expected.Contains(change), ActionConflicts.Conflict(read, change));
            // The order does not matter.
            Assert.Equal(expected.Contains(change), ActionConflicts.Conflict(change, read));
        }
    }

    [Fact]
    public void The_support_package_waits_for_every_change()
    {
        Assert.All(Changes, c => Assert.True(ActionConflicts.Conflict(ToolbeltAction.CollectDiag, c)));
    }

    [Fact]
    public void The_device_diagnosis_follows_the_app_diagnosis()
    {
        foreach (var action in ActionCatalog.All)
        {
            Assert.Equal(ActionConflicts.Conflict(ToolbeltAction.DiagnoseApps, action), ActionConflicts.ConflictsWithDeviceDiagnosis(action));
        }
    }

    [Fact]
    public void First_conflict_names_the_running_action()
    {
        Assert.Equal(ToolbeltAction.UpdateDefender, ActionConflicts.FirstConflict(ToolbeltAction.CheckDefenderBlocks,
            new[] { ToolbeltAction.CheckWindowsUpdate, ToolbeltAction.UpdateDefender }));
        Assert.Null(ActionConflicts.FirstConflict(ToolbeltAction.CheckWindowsUpdate, new[] { ToolbeltAction.UpdateDefender }));
        Assert.Null(ActionConflicts.FirstConflict(ToolbeltAction.CheckWindowsUpdate, null));
    }
}

/// <summary>Several runs at once in the service: the changing slot, the read pool, one run per caller.</summary>
public class ConcurrentRunTests : IDisposable
{
    private readonly TestFolder _folder = new();
    private readonly NullLog _log = new();
    private readonly FakeRunner _runner = new();
    private readonly ServicePaths _paths;
    private readonly RateLimiter _readOnlyLimiter = new(TimeSpan.FromHours(1));
    private readonly ActionCoordinator _coordinator;
    private readonly ConcurrentDictionary<string, ManualResetEventSlim> _started = new();
    private readonly ManualResetEventSlim _release = new();
    private readonly ConcurrentDictionary<string, bool> _cancelled = new();
    private readonly List<Thread> _threads = new();
    private int _ids;

    public ConcurrentRunTests()
    {
        var engine = _folder.Combine("engine");
        Directory.CreateDirectory(engine);
        File.WriteAllText(Path.Combine(Path.GetDirectoryName(engine), ProductInfo.EngineExecutable), "test");
        _paths = new ServicePaths(_folder.Combine("work"), engine);
        Directory.CreateDirectory(_paths.WorkFolder);
        _coordinator = new ActionCoordinator(_paths, _runner, new ResultStore(_paths.ResultsFolder), _log, _log,
            () => new ServiceConfig(), new RateLimiter(TimeSpan.FromHours(1)), "1.0.0", () => _folder.Combine("logs"), _ => null,
            () => "run" + Interlocked.Increment(ref _ids).ToString("00000", System.Globalization.CultureInfo.InvariantCulture),
            readOnlyLimiter: _readOnlyLimiter, engineRecheckDelay: TimeSpan.Zero);
        // Each engine run blocks until released (or cancelled) and says which run it is.
        _runner.Behaviour = (start, _, token) =>
        {
            var key = start.Arguments.Contains("-ReadDiagnosis") ? "diagnosis" : FakeRunner.ReadRequest(start).Action;
            _started.GetOrAdd(key, _ => new ManualResetEventSlim()).Set();
            WaitHandle.WaitAny(new[] { _release.WaitHandle, token.WaitHandle }, TimeSpan.FromSeconds(20));
            if (token.IsCancellationRequested)
            {
                _cancelled[key] = true;
                return new EngineRunResult { Outcome = EngineOutcome.Cancelled };
            }
            return new EngineRunResult { Outcome = EngineOutcome.Exited, ExitCode = 0 };
        };
    }

    public void Dispose()
    {
        _release.Set();
        foreach (var t in _threads) { t.Join(TimeSpan.FromSeconds(20)); }
        _folder.Dispose();
    }

    private static CallerContext User(int n) => new("S-1-5-21-10-20-30-" + (1000 + n).ToString(System.Globalization.CultureInfo.InvariantCulture), n, "user" + n);

    private static Request Run(ToolbeltAction action) => new() { Type = RequestType.RunAction, Action = action };

    /// <summary>Starts a run on its own thread and waits until its engine runs.</summary>
    private CollectingSink Start(ToolbeltAction action, CallerContext caller)
    {
        var sink = new CollectingSink();
        var thread = new Thread(() => _coordinator.RunAction(Run(action), caller, 0, sink));
        _threads.Add(thread);
        thread.Start();
        Assert.True(_started.GetOrAdd(action.ToString(), _ => new ManualResetEventSlim()).Wait(TimeSpan.FromSeconds(10)), action + " did not start: " + string.Join(" | ", sink.Responses.Select(r => r.Result + " " + r.Message)));
        return sink;
    }

    /// <summary>Asks for a run that must be refused at once.</summary>
    private Response Refused(ToolbeltAction action, CallerContext caller)
    {
        var sink = new CollectingSink();
        _coordinator.RunAction(Run(action), caller, 0, sink);
        return Assert.Single(sink.Responses);
    }

    [Fact]
    public void Two_reads_run_beside_each_other()
    {
        Start(ToolbeltAction.DiagnoseApps, User(1));
        Start(ToolbeltAction.CheckWindowsUpdate, User(2));
        Assert.Equal(new[] { ToolbeltAction.DiagnoseApps, ToolbeltAction.CheckWindowsUpdate }, _coordinator.GetRunningActions());
        // For older callers: the oldest run while no change runs.
        Assert.Equal(ToolbeltAction.DiagnoseApps, _coordinator.GetRunning().Action);
        // Each caller sees only its own run.
        Assert.Equal(ToolbeltAction.DiagnoseApps, _coordinator.GetLastResult(User(1).Sid).Action);
        Assert.Equal(ToolbeltAction.CheckWindowsUpdate, _coordinator.GetLastResult(User(2).Sid).Action);
        Assert.Null(_coordinator.GetLastResult(User(3).Sid));
    }

    [Fact]
    public void A_read_runs_beside_a_change_it_does_not_conflict_with()
    {
        Start(ToolbeltAction.CheckWindowsUpdate, User(1));
        Start(ToolbeltAction.UpdateDefender, User(2));
        Start(ToolbeltAction.DiagnoseApps, User(3));
        // For older callers the change is the one that runs.
        Assert.Equal(ToolbeltAction.UpdateDefender, _coordinator.GetRunning().Action);
        Assert.Equal(3, _coordinator.GetRunningActions().Count);
    }

    [Fact]
    public void A_conflicting_request_gets_busy_naming_the_running_action_before_any_rate_limit_token_is_taken()
    {
        Start(ToolbeltAction.UpdateDefender, User(1));

        var read = Refused(ToolbeltAction.CheckDefenderBlocks, User(2));
        Assert.Equal(ResultCode.Busy, read.Result);
        Assert.Equal(ToolbeltAction.UpdateDefender, read.BusyWith);
        Assert.Contains("UpdateDefender", read.Message);
        Assert.DoesNotContain("S-1-5-21", read.Message);

        // A second change waits for the first.
        var change = Refused(ToolbeltAction.SyncClock, User(2));
        Assert.Equal(ResultCode.Busy, change.Result);
        Assert.Equal(ToolbeltAction.UpdateDefender, change.BusyWith);

        // The refusals cost no read-only token: all 30 are still there.
        for (var i = 0; i < RequestPolicy.ReadOnlyRateLimitPerHour; i++) { Assert.True(_readOnlyLimiter.TryAcquire(User(2).Sid, RequestPolicy.ReadOnlyRateLimitPerHour)); }
    }

    [Fact]
    public void A_read_holds_off_a_change_that_conflicts_and_the_change_gets_busy()
    {
        Start(ToolbeltAction.CollectDiag, User(1));
        var refused = Refused(ToolbeltAction.RetryAppsAndPolicies, User(2));
        Assert.Equal(ResultCode.Busy, refused.Result);
        Assert.Equal(ToolbeltAction.CollectDiag, refused.BusyWith);
        // The read was not stopped for it.
        Assert.False(_cancelled.ContainsKey("CollectDiag"));
    }

    [Fact]
    public void At_most_three_reads_run_at_once_but_a_change_still_has_its_slot()
    {
        Start(ToolbeltAction.DiagnoseApps, User(1));
        Start(ToolbeltAction.CheckWindowsUpdate, User(2));
        Start(ToolbeltAction.CheckDefenderBlocks, User(3));

        var fourth = Refused(ToolbeltAction.CheckWindowsUpdate, User(4));
        Assert.Equal(ResultCode.Busy, fourth.Result);
        Assert.Null(fourth.BusyWith);
        Assert.Contains("Several checks", fourth.Message);

        // Backing up the recovery key conflicts with none of these reads.
        Start(ToolbeltAction.BackupRecoveryKey, User(4));
        Assert.Equal(4, _coordinator.GetRunningActions().Count);
    }

    [Fact]
    public void A_caller_runs_several_actions_at_once_but_never_the_same_one_twice()
    {
        Start(ToolbeltAction.DiagnoseApps, User(1));
        Start(ToolbeltAction.CheckWindowsUpdate, User(1));
        Assert.Equal(new[] { ToolbeltAction.DiagnoseApps, ToolbeltAction.CheckWindowsUpdate }, _coordinator.GetRunningActions());

        var again = Refused(ToolbeltAction.CheckWindowsUpdate, User(1));
        Assert.Equal(ResultCode.Busy, again.Result);
        Assert.Equal(ToolbeltAction.CheckWindowsUpdate, again.BusyWith);
        Assert.Contains("Your earlier run of this action", again.Message);

        // The caller's own runs follow the conflict table too: the app diagnosis holds off a Retry.
        var conflicting = Refused(ToolbeltAction.RetryAppsAndPolicies, User(1));
        Assert.Equal(ToolbeltAction.DiagnoseApps, conflicting.BusyWith);

        // The status names the caller's own runs, oldest first, and nobody else's.
        var own = _coordinator.GetOwnRuns(User(1).Sid);
        Assert.Equal(new[] { ToolbeltAction.DiagnoseApps, ToolbeltAction.CheckWindowsUpdate }, own.Select(r => r.Action));
        Assert.Equal(new[] { "run00001", "run00002" }, own.Select(r => r.RunId));
        Assert.Empty(_coordinator.GetOwnRuns(User(2).Sid));
    }

    [Fact]
    public void A_caller_has_at_most_three_runs_the_device_diagnosis_included()
    {
        Start(ToolbeltAction.CheckWindowsUpdate, User(1));
        Start(ToolbeltAction.BackupRecoveryKey, User(1));
        Assert.Equal(ResultCode.Accepted, _coordinator.ReserveDiagnosis(User(1).Sid, out var diagnosis));

        var fourth = Refused(ToolbeltAction.CheckDefenderBlocks, User(1));
        Assert.Equal(ResultCode.Busy, fourth.Result);
        Assert.Null(fourth.BusyWith);
        Assert.Contains("You have " + ActionConflicts.RunsPerCaller + " actions running", fourth.Message);
        // Another caller is not held by this caller's cap.
        Start(ToolbeltAction.CheckDefenderBlocks, User(2));
        // A second device diagnosis of the same caller waits for the first.
        Assert.Equal(ResultCode.Busy, _coordinator.ReserveDiagnosis(User(1).Sid, out _));
        _coordinator.ReleaseDiagnosis(diagnosis);
    }

    [Fact]
    public void Each_run_has_its_own_result_and_a_caller_without_a_run_id_gets_the_newest()
    {
        Start(ToolbeltAction.DiagnoseApps, User(1));
        Start(ToolbeltAction.CheckWindowsUpdate, User(1));

        var first = _coordinator.GetLastResult(User(1).Sid, "run00001");
        var second = _coordinator.GetLastResult(User(1).Sid, "run00002");
        Assert.Equal(ToolbeltAction.DiagnoseApps, first.Action);
        Assert.Equal(ToolbeltAction.CheckWindowsUpdate, second.Action);
        Assert.True(first.InProgress && second.InProgress);
        // An older caller that sends no run ID gets the run that started last.
        Assert.Equal("run00002", _coordinator.GetLastResult(User(1).Sid).RunId);
        Assert.True(_coordinator.HasLastResult(User(1).Sid, "run00001"));

        // Another caller's run ID finds nothing, nor does one that is not a run ID.
        Assert.Null(_coordinator.GetLastResult(User(2).Sid, "run00001"));
        Assert.False(_coordinator.HasLastResult(User(2).Sid, "run00001"));
        Assert.Null(_coordinator.GetLastResult(User(1).Sid, @"..
un00001"));

        _release.Set();
        foreach (var t in _threads) { t.Join(TimeSpan.FromSeconds(10)); }
        // Stored per run: both results are still there after the runs ended.
        Assert.Equal(ToolbeltAction.DiagnoseApps, _coordinator.GetLastResult(User(1).Sid, "run00001").Action);
        Assert.False(_coordinator.GetLastResult(User(1).Sid, "run00001").InProgress);
        Assert.Equal(ToolbeltAction.CheckWindowsUpdate, _coordinator.GetLastResult(User(1).Sid).Action);
        Assert.Null(_coordinator.GetLastResult(User(2).Sid));
    }

    [Fact]
    public void A_run_is_stopped_by_its_run_id_only_for_its_own_caller()
    {
        var diagnose = Start(ToolbeltAction.DiagnoseApps, User(1));
        Start(ToolbeltAction.CheckWindowsUpdate, User(1));
        Start(ToolbeltAction.CheckDefenderBlocks, User(2));

        Response Cancel(string runId, CallerContext caller)
        {
            var answer = new CollectingSink();
            _coordinator.CancelRun(new Request { Type = RequestType.CancelRun, RunId = runId }, caller, answer);
            return Assert.Single(answer.Responses);
        }

        // Another caller naming this caller's run ID finds nothing, and nothing stops.
        Assert.Equal(ResultCode.NotFound, Cancel("run00001", User(2)).Result);
        Assert.Equal(ResultCode.NotFound, Cancel("run00003", User(1)).Result);
        Assert.Equal(ResultCode.InvalidRequest, Cancel("../run00001", User(1)).Result);
        Assert.Empty(_cancelled);

        var ack = Cancel("run00001", User(1));
        Assert.Equal(ResponseType.Ack, ack.Type);
        Assert.Equal(ToolbeltAction.DiagnoseApps, ack.Action);
        _threads[0].Join(TimeSpan.FromSeconds(10));
        Assert.Equal(ResultCode.Interrupted, diagnose.Responses.Last().Result);
        // Only that run stopped; the caller's other run goes on.
        Assert.True(_cancelled.ContainsKey("DiagnoseApps"));
        Assert.False(_cancelled.ContainsKey("CheckWindowsUpdate"));
        Assert.Equal(new[] { ToolbeltAction.CheckWindowsUpdate, ToolbeltAction.CheckDefenderBlocks }, _coordinator.GetRunningActions());
    }

    [Fact]
    public void A_change_is_not_stopped_by_its_run_id_either()
    {
        Start(ToolbeltAction.UpdateDefender, User(1));
        var answer = new CollectingSink();
        _coordinator.CancelRun(new Request { Type = RequestType.CancelRun, RunId = "run00001" }, User(1), answer);
        Assert.Equal(ResultCode.InvalidRequest, Assert.Single(answer.Responses).Result);
        Assert.Empty(_cancelled);
    }

    [Fact]
    public void Only_the_owner_stops_its_own_read_and_never_a_change()
    {
        var sink = Start(ToolbeltAction.DiagnoseApps, User(1));
        Start(ToolbeltAction.UpdateDefender, User(2));

        CollectingSink Cancel(ToolbeltAction action, CallerContext caller)
        {
            var answer = new CollectingSink();
            _coordinator.CancelRun(new Request { Type = RequestType.CancelRun, Action = action }, caller, answer);
            return answer;
        }

        // Another user, and the trusted service caller acting for that same user, find no run of theirs.
        Assert.Equal(ResultCode.NotFound, Assert.Single(Cancel(ToolbeltAction.DiagnoseApps, User(3)).Responses).Result);
        var trusted = new CallerContext("S-1-5-80-1-2-3-4-5", 1, "caller service", User(1).Sid, isTrustedServiceCaller: true);
        Assert.Equal(ResultCode.NotFound, Assert.Single(Cancel(ToolbeltAction.DiagnoseApps, trusted).Responses).Result);
        // A change is never stopped halfway, not even by its owner.
        Assert.Equal(ResultCode.InvalidRequest, Assert.Single(Cancel(ToolbeltAction.UpdateDefender, User(2)).Responses).Result);
        // The run's own caller, naming another action, stops nothing.
        Assert.Equal(ResultCode.NotFound, Assert.Single(Cancel(ToolbeltAction.CheckWindowsUpdate, User(1)).Responses).Result);
        Assert.Empty(_cancelled);

        Assert.Equal(ResponseType.Ack, Assert.Single(Cancel(ToolbeltAction.DiagnoseApps, User(1)).Responses).Type);
        _threads[0].Join(TimeSpan.FromSeconds(10));
        var completed = sink.Responses.Last();
        Assert.Equal(ResultCode.Interrupted, completed.Result);
        Assert.Contains("Stopped at your request", completed.Message);
        Assert.True(_cancelled.ContainsKey("DiagnoseApps"));
        Assert.False(_cancelled.ContainsKey("UpdateDefender"));
        Assert.Equal(new[] { ToolbeltAction.UpdateDefender }, _coordinator.GetRunningActions());
    }

    [Fact]
    public void Shutdown_cancels_every_run()
    {
        Start(ToolbeltAction.DiagnoseApps, User(1));
        Start(ToolbeltAction.CheckWindowsUpdate, User(2));
        Start(ToolbeltAction.UpdateDefender, User(3));
        Assert.Equal(ResultCode.Accepted, _coordinator.ReserveDiagnosis(User(4).Sid, out var diagnosis));

        _coordinator.BeginShutdown();
        Assert.True(diagnosis.Cancellation.IsCancellationRequested);
        Assert.False(_coordinator.WaitIdle(TimeSpan.FromMilliseconds(100)));
        _coordinator.ReleaseDiagnosis(diagnosis);
        Assert.True(_coordinator.WaitIdle(TimeSpan.FromSeconds(10)));
        Assert.Equal(3, _cancelled.Count);
        Assert.Equal(ResultCode.ServiceUnavailable, Refused(ToolbeltAction.CheckDefenderBlocks, User(5)).Result);
    }

    [Fact]
    public void The_device_diagnosis_takes_a_place_in_the_read_pool_and_follows_the_conflict_table()
    {
        // Beside a read and a change it does not conflict with.
        Start(ToolbeltAction.CheckWindowsUpdate, User(1));
        Start(ToolbeltAction.UpdateDefender, User(2));
        Assert.Equal(ResultCode.Accepted, _coordinator.ReserveDiagnosis(User(3).Sid, out var first));
        Assert.True(_coordinator.DeviceDiagnosisRunning());
        // One per caller.
        Assert.Equal(ResultCode.Busy, _coordinator.ReserveDiagnosis(User(3).Sid, out _));
        // The pool: one read and one diagnosis run; a second diagnosis fills it, a third read waits.
        Assert.Equal(ResultCode.Accepted, _coordinator.ReserveDiagnosis(User(5).Sid, out var second));
        Assert.Equal(ResultCode.Busy, _coordinator.ReserveDiagnosis(User(6).Sid, out _));
        Assert.Equal(ResultCode.Busy, Refused(ToolbeltAction.DiagnoseApps, User(6)).Result);
        _coordinator.ReleaseDiagnosis(first);
        _coordinator.ReleaseDiagnosis(second);
        Assert.False(_coordinator.DeviceDiagnosisRunning());
    }

    [Fact]
    public void A_change_that_conflicts_with_the_device_diagnosis_waits_for_it_and_one_that_does_not_runs()
    {
        Assert.Equal(ResultCode.Accepted, _coordinator.ReserveDiagnosis(User(1).Sid, out var diagnosis));
        var retry = Refused(ToolbeltAction.RetryAppsAndPolicies, User(2));
        Assert.Equal(ResultCode.Busy, retry.Result);
        Assert.Contains("device diagnosis", retry.Message);
        Start(ToolbeltAction.BackupRecoveryKey, User(2));
        _coordinator.ReleaseDiagnosis(diagnosis);
    }

    [Fact]
    public void A_change_the_device_diagnosis_conflicts_with_keeps_it_waiting()
    {
        Start(ToolbeltAction.SyncClock, User(1));
        Assert.Equal(ResultCode.Busy, _coordinator.ReserveDiagnosis(User(2).Sid, out var none));
        Assert.Null(none);
        // The refusal cost no read-only token.
        for (var i = 0; i < RequestPolicy.ReadOnlyRateLimitPerHour; i++) { Assert.True(_readOnlyLimiter.TryAcquire(User(2).Sid, RequestPolicy.ReadOnlyRateLimitPerHour)); }
    }

    [Fact]
    public void Each_device_diagnosis_reads_in_a_temp_folder_of_its_own()
    {
        var folders = new ConcurrentBag<string>();
        _runner.Behaviour = (start, _, _) =>
        {
            folders.Add(start.Environment["TEMP"]);
            Assert.True(Directory.Exists(start.Environment["TEMP"]));
            return new EngineRunResult { Outcome = EngineOutcome.Exited, ExitCode = 1 };
        };
        Assert.Equal(ResultCode.Accepted, _coordinator.ReserveDiagnosis(User(1).Sid, out var a));
        Assert.Equal(ResultCode.Accepted, _coordinator.ReserveDiagnosis(User(2).Sid, out var b));
        Assert.Throws<InvalidDataException>(() => _coordinator.ReadDiagnosis(a, "analysis1", null, 1, DateTime.UtcNow));
        Assert.Throws<InvalidDataException>(() => _coordinator.ReadDiagnosis(b, "analysis2", null, 1, DateTime.UtcNow));
        _coordinator.ReleaseDiagnosis(a);
        _coordinator.ReleaseDiagnosis(b);
        Assert.Equal(2, folders.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.All(folders, f => Assert.StartsWith(_paths.WorkFolder, f, StringComparison.OrdinalIgnoreCase));
        Assert.All(folders, f => Assert.False(Directory.Exists(f)));
    }

    [Fact]
    public void A_run_whose_package_still_streams_counts_for_its_caller_and_conflicts_but_frees_its_pool_place()
    {
        Start(ToolbeltAction.DiagnoseApps, User(1));
        Start(ToolbeltAction.CheckWindowsUpdate, User(2));
        var package = new byte[1000];
        var collect = _runner.Behaviour;
        _runner.Behaviour = (start, onRecord, token) =>
        {
            var request = FakeRunner.ReadRequest(start);
            if (request.Action != "CollectDiag") { return collect(start, onRecord, token); }
            File.WriteAllBytes(Path.Combine(request.OutputDirectory, "EndpointToolbelt_2026-10-15_1200.zip"), package);
            onRecord("{\"type\":\"file\",\"run\":\"" + request.RunId + "\",\"name\":\"EndpointToolbelt_2026-10-15_1200.zip\"}");
            return new EngineRunResult { Outcome = EngineOutcome.Exited, ExitCode = 0 };
        };
        using var streaming = new ManualResetEventSlim();
        using var sent = new ManualResetEventSlim();
        var sink = new CollectingSink
        {
            OnSend = r =>
            {
                if (r.Type == ResponseType.FileStart) { streaming.Set(); sent.Wait(TimeSpan.FromSeconds(10)); }
                return true;
            },
        };
        var t = new Thread(() => _coordinator.RunAction(Run(ToolbeltAction.CollectDiag), User(3), 0, sink));
        _threads.Add(t);
        t.Start();
        Assert.True(streaming.Wait(TimeSpan.FromSeconds(10)));

        // Its caller cannot start another package (its stored package is still being read).
        var own = Refused(ToolbeltAction.CollectDiag, User(3));
        Assert.Equal(ResultCode.Busy, own.Result);
        Assert.Equal(ToolbeltAction.CollectDiag, own.BusyWith);
        // A change it conflicts with still waits.
        var change = Refused(ToolbeltAction.BackupRecoveryKey, User(4));
        Assert.Equal(ResultCode.Busy, change.Result);
        Assert.Equal(ToolbeltAction.CollectDiag, change.BusyWith);
        Assert.Contains(ToolbeltAction.CollectDiag, _coordinator.GetRunningActions());
        Assert.False(_coordinator.WaitIdle(TimeSpan.Zero));
        // Its engine has ended: a third read has its place in the pool.
        Start(ToolbeltAction.CheckDefenderBlocks, User(5));

        sent.Set();
        t.Join(TimeSpan.FromSeconds(10));
        Assert.Equal(ResponseType.FileEnd, sink.Responses.Last().Type);
        Assert.DoesNotContain(ToolbeltAction.CollectDiag, _coordinator.GetRunningActions());
    }

    [Fact]
    public void A_change_still_counts_while_the_readouts_are_read_again_after_it()
    {
        using var refreshing = new ManualResetEventSlim();
        using var refreshed = new ManualResetEventSlim();
        var coordinator = new ActionCoordinator(_paths, _runner, new ResultStore(_paths.ResultsFolder), _log, _log,
            () => new ServiceConfig(), new RateLimiter(TimeSpan.FromHours(1)), "1.0.0", () => _folder.Combine("logs"), _ => null,
            () => "run" + Interlocked.Increment(ref _ids).ToString("00000", System.Globalization.CultureInfo.InvariantCulture),
            runEnded: _ => { refreshing.Set(); refreshed.Wait(TimeSpan.FromSeconds(10)); }, engineRecheckDelay: TimeSpan.Zero);
        _runner.Behaviour = (_, _, _) => new EngineRunResult { Outcome = EngineOutcome.Exited, ExitCode = 0 };
        var sink = new CollectingSink();
        var t = new Thread(() => coordinator.RunAction(Run(ToolbeltAction.SyncClock), User(1), 0, sink));
        _threads.Add(t);
        t.Start();
        Assert.True(refreshing.Wait(TimeSpan.FromSeconds(10)));

        var other = new CollectingSink();
        coordinator.RunAction(Run(ToolbeltAction.UpdateDefender), User(2), 0, other);
        Assert.Equal(ResultCode.Busy, Assert.Single(other.Responses).Result);
        Assert.Equal(ToolbeltAction.SyncClock, other.Responses[0].BusyWith);
        Assert.False(coordinator.WaitIdle(TimeSpan.Zero));

        refreshed.Set();
        t.Join(TimeSpan.FromSeconds(10));
        Assert.Equal(ResponseType.Completed, sink.Responses.Last().Type);
        Assert.True(coordinator.WaitIdle(TimeSpan.Zero));
    }

    [Fact]
    public void A_stop_after_the_result_is_in_says_not_found()
    {
        _runner.Behaviour = (start, onRecord, _) =>
        {
            var request = FakeRunner.ReadRequest(start);
            File.WriteAllBytes(Path.Combine(request.OutputDirectory, "EndpointToolbelt_2026-10-15_1200.zip"), new byte[10]);
            onRecord("{\"type\":\"file\",\"run\":\"" + request.RunId + "\",\"name\":\"EndpointToolbelt_2026-10-15_1200.zip\"}");
            return new EngineRunResult { Outcome = EngineOutcome.Exited, ExitCode = 0 };
        };
        var cancel = new CollectingSink();
        // The result is in and its package streams: the run is still listed, but finished.
        var sink = new CollectingSink
        {
            OnSend = r =>
            {
                if (r.Type == ResponseType.FileStart)
                {
                    _coordinator.CancelRun(new Request { Type = RequestType.CancelRun, Action = ToolbeltAction.CollectDiag }, User(1), cancel);
                }
                return true;
            },
        };
        _coordinator.RunAction(Run(ToolbeltAction.CollectDiag), User(1), 0, sink);
        Assert.Equal(ResultCode.NotFound, Assert.Single(cancel.Responses).Result);
        Assert.Equal(ResultCode.Completed, sink.Responses.Single(r => r.Type == ResponseType.Completed).Result);
        Assert.Equal(ResponseType.FileEnd, sink.Responses.Last().Type);
    }

    [Fact]
    public void A_run_is_released_before_its_caller_hears_the_end()
    {
        _runner.Behaviour = (_, _, _) => new EngineRunResult { Outcome = EngineOutcome.Exited, ExitCode = 0 };
        bool? ownRunAtEnd = null;
        var sink = new CollectingSink
        {
            OnSend = r =>
            {
                if (r.Type == ResponseType.Completed) { ownRunAtEnd = _coordinator.GetRunningActions().Count > 0; }
                return true;
            },
        };
        _coordinator.RunAction(Run(ToolbeltAction.DiagnoseApps), User(1), 0, sink);
        Assert.False(ownRunAtEnd);
    }

    [Fact]
    public void Runs_at_the_same_time_get_different_run_ids_and_work_folders()
    {
        // The generator gives an ID a run in progress already has: it is asked again.
        var ids = new Queue<string>(new[] { "same0001", "same0001", "other002" });
        var coordinator = new ActionCoordinator(_paths, _runner, new ResultStore(_paths.ResultsFolder), _log, _log,
            () => new ServiceConfig(), new RateLimiter(TimeSpan.FromHours(1)), "1.0.0", () => _folder.Combine("logs"), _ => null,
            () => { lock (ids) { return ids.Dequeue(); } }, engineRecheckDelay: TimeSpan.Zero);
        var temps = new ConcurrentBag<string>();
        using var both = new CountdownEvent(2);
        _runner.Behaviour = (start, _, _) =>
        {
            temps.Add(start.Environment["TEMP"]);
            both.Signal();
            _release.Wait(TimeSpan.FromSeconds(10));
            return new EngineRunResult { Outcome = EngineOutcome.Exited, ExitCode = 0 };
        };
        foreach (var (action, n) in new[] { (ToolbeltAction.DiagnoseApps, 1), (ToolbeltAction.CheckWindowsUpdate, 2) })
        {
            var t = new Thread(() => coordinator.RunAction(Run(action), User(n), 0, new CollectingSink()));
            _threads.Add(t);
            t.Start();
            // One after the other, so the IDs are taken in order.
            SpinWait.SpinUntil(() => temps.Count == n, TimeSpan.FromSeconds(10));
        }
        Assert.True(both.Wait(TimeSpan.FromSeconds(10)));
        Assert.Equal(2, temps.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Contains(temps, t => t.IndexOf("other002", StringComparison.Ordinal) >= 0);
    }
}

/// <summary>The lock the engines and the service share for the cooldown stamps and the log.</summary>
public class CrossProcessLockTests
{
    [Fact]
    public void One_holder_at_a_time_and_a_waiter_gives_up_after_its_time()
    {
        var name = "Test." + Guid.NewGuid().ToString("N").Substring(0, 8);
        using (var held = CrossProcessLock.Acquire(name, TimeSpan.FromSeconds(1)))
        {
            Assert.True(held.Held);
            bool? other = null;
            var t = new Thread(() =>
            {
                using var second = CrossProcessLock.Acquire(name, TimeSpan.FromMilliseconds(100));
                other = second.Held;
            });
            t.Start();
            t.Join();
            Assert.False(other);
        }
        using var again = CrossProcessLock.Acquire(name, TimeSpan.FromSeconds(1));
        Assert.True(again.Held);
    }

    [Fact]
    public void A_path_gives_the_same_name_in_any_case()
    {
        Assert.Equal(CrossProcessLock.ForPath("Log", @"C:\Logs\A.log"), CrossProcessLock.ForPath("Log", @"c:\logs\a.LOG"));
        Assert.NotEqual(CrossProcessLock.ForPath("Log", @"C:\Logs\A.log"), CrossProcessLock.ForPath("Log", @"C:\Logs\B.log"));
        Assert.Matches("^Log\\.[0-9a-f]{24}$", CrossProcessLock.ForPath("Log", @"C:\Logs\A.log"));
    }
}

/// <summary>Several engines write the shared log at once, each through its own <see cref="CmTraceFile"/>.</summary>
public sealed class SharedLogTests : IDisposable
{
    private readonly TestFolder _folder = new();

    public void Dispose() => _folder.Dispose();

    [Fact]
    public void Writers_in_different_processes_never_mix_their_records()
    {
        var path = _folder.Combine("EndpointToolbelt.log");
        // Two instances stand in for two processes: each has only its own in-process lock.
        var writers = new[] { new CmTraceFile(path), new CmTraceFile(path) };
        var threads = writers.Select((w, n) => new Thread(() =>
        {
            for (var i = 0; i < 200; i++) { w.Append("writer " + n + " line " + i, 1, "Engine", DateTimeOffset.Now, n); }
        })).ToList();
        threads.ForEach(t => t.Start());
        threads.ForEach(t => t.Join());

        var bytes = File.ReadAllBytes(path);
        // One byte order mark, at the start.
        Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, bytes.Take(3));
        var text = new System.Text.UTF8Encoding(false).GetString(bytes, 3, bytes.Length - 3);
        var where = new List<int>();
        for (var i = 0; i + 2 < bytes.Length; i++) { if (bytes[i] == 0xEF && bytes[i + 1] == 0xBB && bytes[i + 2] == 0xBF) { where.Add(i); } }
        Assert.True(where.Count == 1, string.Join(",", where) + " of " + bytes.Length + ": " + text.Substring(0, 400));
        var lines = text.Split(new[] { "\r\n" }, StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(400, lines.Length);
        Assert.All(lines, l => Assert.Matches(@"^<!\[LOG\[writer [01] line [0-9]+\]LOG\]!><time=.*file="""">$", l));
    }
}

/// <summary>Two engines that may run the same cooldown action at once: only one passes the check.</summary>
public class CooldownRaceTests
{
    [Fact]
    public void A_cooldown_check_and_its_stamp_are_one_step()
    {
        var h = new EngineHarness();
        var runs = Enumerable.Range(0, 6).Select(_ => h.NewRun()).ToList();
        var passed = 0;
        using var go = new ManualResetEventSlim();
        var threads = runs.Select(run => new Thread(() =>
        {
            go.Wait();
            using (run.State.CooldownLock())
            {
                if (!run.State.CooldownAllows("LastFullReset", 4, "Full IME reset")) { return; }
                // A slow check: without the lock every engine would pass before the first stamp.
                Thread.Sleep(30);
                run.State.StampProvisionally("LastFullReset");
                Interlocked.Increment(ref passed);
            }
        })).ToList();
        threads.ForEach(t => t.Start());
        go.Set();
        threads.ForEach(t => t.Join(TimeSpan.FromSeconds(20)));
        Assert.Equal(1, passed);
    }
}

/// <summary>The app's buttons by what runs on the device.</summary>
public class RunGateTests
{
    [Fact]
    public void A_tool_waits_only_for_an_action_it_may_not_run_beside()
    {
        var status = new StatusInfo { RunningActions = new List<ToolbeltAction> { ToolbeltAction.UpdateDefender } };
        Assert.Equal(ToolbeltAction.UpdateDefender, RunGate.WaitsFor(ToolbeltAction.CheckDefenderBlocks, status));
        Assert.Null(RunGate.WaitsFor(ToolbeltAction.CheckWindowsUpdate, status));
        Assert.Equal(ToolbeltAction.UpdateDefender, RunGate.WaitsFor(ToolbeltAction.SyncClock, status));

        var state = new ButtonState();
        state.SetRunning(status);
        Assert.False(state.IsEnabled(AppButton.CheckDefender));
        Assert.False(state.IsEnabled(AppButton.Package));
        Assert.True(state.IsEnabled(AppButton.CheckWu));
        Assert.True(state.IsEnabled(AppButton.Diagnose));
        // A tool that works in the app never waits for the service.
        Assert.True(state.IsEnabled(AppButton.Compliance));
        Assert.True(state.IsEnabled(AppButton.WordSafe));
        // Analyze disk space opens its page beside a clean-up; the page's measurement says itself when it waits.
        state.SetRunning(new StatusInfo { RunningActions = new List<ToolbeltAction> { ToolbeltAction.FreeDiskSpace } });
        Assert.True(state.IsEnabled(AppButton.AnalyzeDisk));
        Assert.False(ButtonRules.NeedsService(AppButton.AnalyzeDisk));
        state.SetRunning(status);
        Assert.True(state.OthersRunning);
        Assert.Contains("Update Defender definitions", ButtonRules.WaitingText(state.WaitsFor(AppButton.CheckDefender).Value), StringComparison.Ordinal);
    }

    [Fact]
    public void The_callers_own_run_is_not_someone_elses()
    {
        var status = new StatusInfo
        {
            RunningActions = new List<ToolbeltAction> { ToolbeltAction.UpdateDefender },
            LastResultAction = ToolbeltAction.UpdateDefender,
            LastResultInProgress = true,
        };
        Assert.Empty(RunGate.Others(status, out _));
        Assert.Null(RunGate.WaitsFor(ToolbeltAction.CheckDefenderBlocks, status));
        // An older service names the caller's one run by its last result.
        Assert.Equal(new[] { ToolbeltAction.UpdateDefender }, RunGate.OwnRuns(status));

        // A newer service names each of the caller's own runs; only the rest are someone else's.
        var newer = new StatusInfo
        {
            RunningActions = new List<ToolbeltAction> { ToolbeltAction.CheckWindowsUpdate, ToolbeltAction.UpdateDefender, ToolbeltAction.DiagnoseApps },
            OwnRuns = new List<OwnRunInfo> { new() { Action = ToolbeltAction.CheckWindowsUpdate, RunId = "run1" }, new() { Action = ToolbeltAction.DiagnoseApps, RunId = "run2" } },
            LastResultAction = ToolbeltAction.DiagnoseApps,
            LastResultInProgress = true,
        };
        Assert.Equal(new[] { ToolbeltAction.UpdateDefender }, RunGate.Others(newer, out _));
        Assert.Equal(new[] { ToolbeltAction.CheckWindowsUpdate, ToolbeltAction.DiagnoseApps }, RunGate.OwnRuns(newer));
    }

    [Fact]
    public void The_disk_pages_scan_never_turns_another_tool_off()
    {
        // The scan runs in the app and is no work of the window: nothing waits for it.
        var state = new ButtonState();
        foreach (AppButton button in Enum.GetValues(typeof(AppButton))) { Assert.True(state.IsEnabled(button), button.ToString()); }
        // Its measurement in the service is a run of the user's own: only the clean-up waits for it.
        state.SetAside(new[] { ToolbeltAction.MeasureDiskSpace });
        Assert.Equal(ButtonBlock.Conflict, state.Why(AppButton.FreeSpace));
        Assert.Contains("Analyze disk space", state.WhyText(AppButton.FreeSpace), StringComparison.Ordinal);
        Assert.True(state.IsEnabled(AppButton.CheckWu));
        Assert.True(state.IsEnabled(AppButton.RepairWu));
        Assert.True(state.IsEnabled(AppButton.Connectivity));
        Assert.True(state.IsEnabled(AppButton.AnalyzeDisk));
    }

    [Fact]
    public void Two_service_tools_of_the_window_run_beside_each_other_by_the_conflict_table()
    {
        var state = new ButtonState { Busy = true };
        // The status area shows Check Windows Update: it can move to the Running list.
        state.Show(ToolbeltAction.CheckWindowsUpdate);
        Assert.True(state.CanMoveAside);
        Assert.False(state.Occupied);
        Assert.Equal(ButtonBlock.AlreadyRunning, state.Why(AppButton.CheckWu));
        Assert.Equal(ButtonRules.AlreadyRunningText, state.WhyText(AppButton.CheckWu));
        // Its repair may not run beside the check; everything else can start.
        Assert.Equal(ButtonBlock.Conflict, state.Why(AppButton.RepairWu));
        Assert.True(state.IsEnabled(AppButton.CheckDefender));
        Assert.True(state.IsEnabled(AppButton.UpdateDefender));
        Assert.True(state.IsEnabled(AppButton.Diagnose));

        // It moved aside and Check Defender blocks started: Update Defender now waits for that check.
        state.Show(ToolbeltAction.CheckDefenderBlocks);
        state.SetAside(new[] { ToolbeltAction.CheckWindowsUpdate });
        Assert.Equal(ButtonBlock.Conflict, state.Why(AppButton.UpdateDefender));
        Assert.Equal(ButtonBlock.AlreadyRunning, state.Why(AppButton.CheckWu));
        Assert.True(state.IsEnabled(AppButton.Diagnose));

        // A third run reaches the user's cap: every other service tool waits, the app's own tools do not.
        state.SetAside(new[] { ToolbeltAction.CheckWindowsUpdate, ToolbeltAction.DiagnoseApps });
        Assert.Equal(ButtonBlock.TooMany, state.Why(AppButton.BackupKey));
        Assert.Equal(ButtonRules.TooManyText, state.WhyText(AppButton.BackupKey));
        Assert.True(state.IsEnabled(AppButton.Compliance));
        Assert.True(state.IsEnabled(AppButton.Report));
    }

    [Fact]
    public void A_tool_of_the_app_runs_beside_service_runs_and_holds_only_the_status_area()
    {
        var state = new ButtonState();
        state.SetAside(new[] { ToolbeltAction.RepairWU });
        // Beside a repair in the Running list, the app's own tools start.
        Assert.True(state.IsEnabled(AppButton.Connectivity));
        Assert.True(state.IsEnabled(AppButton.Compliance));
        Assert.True(state.IsEnabled(AppButton.Report));

        // The connectivity test holds the status area: other tools of the app wait for it, and the
        // service tools that start straight into the Running list can still start.
        state.Busy = true;
        Assert.True(state.Occupied);
        Assert.False(state.CanMoveAside);
        Assert.Equal(ButtonBlock.WindowBusy, state.Why(AppButton.Compliance));
        Assert.Equal(ButtonRules.WindowBusyText, state.WhyText(AppButton.Compliance));
        Assert.True(state.IsEnabled(AppButton.CheckDefender));
        // Two changes never run at once, beside the window's work or not.
        Assert.Equal(ButtonBlock.Conflict, state.Why(AppButton.SyncClock));
        Assert.Equal(ButtonBlock.WindowBusy, state.Why(AppButton.Package));
        Assert.Equal(ButtonBlock.WindowBusy, state.Why(AppButton.Diagnose));
        Assert.Equal(ButtonBlock.Conflict, state.Why(AppButton.CheckWu));
    }

    [Fact]
    public void The_running_list_counts_only_runs_that_go_on_and_finds_a_run_by_its_id()
    {
        var list = new RunningList();
        Assert.False(list.Visible);
        var started = DateTime.UtcNow.AddMinutes(-3);
        var check = list.Add(new RunOutcome { Action = ToolbeltAction.CheckWindowsUpdate, RunId = "run7", StartedUtc = started, InProgress = true });
        list.Add(new RunOutcome { Action = ToolbeltAction.CheckDefenderBlocks, StartedUtc = DateTime.UtcNow, InProgress = true });
        Assert.True(list.Visible);
        list.Tick(DateTime.UtcNow);
        Assert.Equal("running, 3 min", check.State);
        Assert.Equal("Show", check.ButtonText);
        Assert.Equal(check, list.ByRunId("run7"));
        Assert.Null(list.ByRunId("run8"));
        Assert.Equal(new[] { ToolbeltAction.CheckWindowsUpdate, ToolbeltAction.CheckDefenderBlocks }, list.RunningActions());

        check.End(new RunOutcome { Action = ToolbeltAction.CheckWindowsUpdate, RunId = "run7", Result = ResultCode.Completed, ExitCode = 0 }, null);
        Assert.True(check.Ended);
        Assert.StartsWith("ended", check.State, StringComparison.Ordinal);
        Assert.Equal("Show result", check.ButtonText);
        Assert.Contains("Check Windows Update", check.ButtonName, StringComparison.Ordinal);
        Assert.Equal(new[] { ToolbeltAction.CheckDefenderBlocks }, list.RunningActions());
        list.Remove(check);
        Assert.Single(list.Entries);
    }

    [Fact]
    public void An_older_service_runs_one_thing_so_every_action_waits()
    {
        var status = new StatusInfo { RunningAction = ToolbeltAction.CheckWindowsUpdate };
        Assert.Equal(ToolbeltAction.CheckWindowsUpdate, RunGate.WaitsFor(ToolbeltAction.CheckDefenderBlocks, status));
        Assert.Empty(RunGate.Others(new StatusInfo(), out var older));
        Assert.False(older);
    }

    [Theory]
    [InlineData(AppButton.Retry, ToolbeltAction.RetryAppsAndPolicies)]
    [InlineData(AppButton.Package, ToolbeltAction.CollectDiag)]
    [InlineData(AppButton.RenewIp, ToolbeltAction.RenewIpAddress)]
    [InlineData(AppButton.CheckDefender, ToolbeltAction.CheckDefenderBlocks)]
    public void A_service_button_starts_its_action(AppButton button, ToolbeltAction action)
    {
        Assert.Equal(action, ButtonRules.ServiceAction(button));
    }

    [Fact]
    public void Every_button_that_needs_the_service_names_its_action_and_no_other_does()
    {
        foreach (AppButton button in Enum.GetValues(typeof(AppButton)))
        {
            Assert.Equal(ButtonRules.NeedsService(button), ButtonRules.ServiceAction(button).HasValue);
        }
    }
}

/// <summary>Each run's result is stored on its own, per user, and an older single result is still read.</summary>
public class ResultStorePerRunTests : IDisposable
{
    private const string Sid = "S-1-5-21-10-20-30-1001";
    private readonly TestFolder _folder = new();

    public void Dispose() => _folder.Dispose();

    private static LastResultInfo Result(string runId, int minute, bool inProgress = false) => new()
    {
        Action = ToolbeltAction.CheckWindowsUpdate,
        RunId = runId,
        StartedUtc = new DateTime(2026, 11, 20, 9, minute, 0, DateTimeKind.Utc).ToString("o", System.Globalization.CultureInfo.InvariantCulture),
        InProgress = inProgress,
    };

    [Fact]
    public void Results_are_kept_per_run_the_newest_ten_and_never_one_in_progress()
    {
        var store = new ResultStore(_folder.Combine("Results"));
        store.Save(Sid, Result("first00", 0, inProgress: true));
        for (var i = 1; i <= 12; i++) { store.Save(Sid, Result("run" + i.ToString("00", System.Globalization.CultureInfo.InvariantCulture), i)); }

        // The last result is the run that started last, also for a new store after a restart.
        Assert.Equal("run12", store.Load(Sid).RunId);
        Assert.Equal("run12", new ResultStore(_folder.Combine("Results")).Load(Sid).RunId);
        Assert.Equal("run05", store.Load(Sid, "run05").RunId);
        // Pruned to the newest ten; the run in progress is never removed.
        Assert.Equal(ResultStore.KeptRunsPerUser, Directory.GetFiles(_folder.Combine("Results", Sid + ".runs"), "*.json").Length);
        Assert.NotNull(store.Load(Sid, "first00"));
        Assert.Null(store.Load(Sid, "run01"));
        // A run ID that is not one names no file.
        Assert.Null(store.Load(Sid, @"..\run05"));
        Assert.Null(store.Load(Sid, "CON"));
        Assert.False(ResultStore.IsValidRunId("run 05"));
        Assert.Null(store.Load("S-1-5-21-10-20-30-1002"));
    }

    [Fact]
    public void An_older_single_result_is_read_until_a_new_run_replaces_it()
    {
        var folder = _folder.Combine("Results");
        Directory.CreateDirectory(folder);
        File.WriteAllBytes(Path.Combine(folder, Sid + ".json"), MessageFraming.Serialize(Result("legacy1", 0)));
        var store = new ResultStore(folder);
        Assert.True(store.Exists(Sid));
        Assert.Equal("legacy1", store.Load(Sid).RunId);
        Assert.Equal("legacy1", store.Load(Sid, "legacy1").RunId);

        store.Save(Sid, Result("newer01", 5));
        Assert.Equal("newer01", store.Load(Sid).RunId);
        Assert.False(File.Exists(Path.Combine(folder, Sid + ".json")));
    }

    [Fact]
    public void An_older_single_result_that_a_new_run_removed_is_no_longer_listed_as_ended()
    {
        var folder = _folder.Combine("Results");
        Directory.CreateDirectory(folder);
        File.WriteAllBytes(Path.Combine(folder, Sid + ".json"), MessageFraming.Serialize(Result("legacy1", 0)));
        var store = new ResultStore(folder);
        var since = new DateTime(2026, 11, 20, 0, 0, 0, DateTimeKind.Utc);
        Assert.Equal(new[] { "legacy1" }, store.Ended(Sid, since).Select(r => r.RunId));
        store.Save(Sid, Result("newer01", 5));
        Assert.Equal(new[] { "newer01" }, store.Ended(Sid, since).Select(r => r.RunId));
    }

    [Fact]
    public void A_stored_package_is_given_only_to_the_run_that_made_it()
    {
        var store = new ResultStore(_folder.Combine("Results"));
        var source = _folder.Combine("first.zip");
        File.WriteAllText(source, "first");
        store.StoreFile(Sid, source, "package.zip", "pack01");
        Assert.NotNull(store.GetFile(Sid, "package.zip", "pack01"));

        // A later run's package replaces it: the earlier run no longer gets a file under that name.
        var newer = _folder.Combine("second.zip");
        File.WriteAllText(newer, "second");
        store.StoreFile(Sid, newer, "package.zip", "pack02");
        Assert.Null(store.GetFile(Sid, "package.zip", "pack01"));
        Assert.Equal("second", File.ReadAllText(store.GetFile(Sid, "package.zip", "pack02")));
        Assert.NotNull(store.GetFile(Sid, "package.zip"));
    }

    [Fact]
    public void The_runs_that_ended_are_listed_newest_first_without_one_in_progress_or_too_old()
    {
        var folder = _folder.Combine("Results");
        var store = new ResultStore(folder);
        store.Save(Sid, Result("old01", 0));
        store.Save(Sid, Result("ended02", 10));
        store.Save(Sid, Result("going03", 20, inProgress: true));
        store.Save(Sid, Result("ended04", 30));
        var since = new DateTime(2026, 11, 20, 9, 5, 0, DateTimeKind.Utc);
        Assert.Equal(new[] { "ended04", "ended02" }, store.Ended(Sid, since).Select(r => r.RunId));

        // Read from the disk by a new store, and kept up to date by each save after that.
        var again = new ResultStore(folder);
        Assert.Equal(new[] { "ended04", "ended02" }, again.Ended(Sid, since).Select(r => r.RunId));
        again.Save(Sid, Result("going03", 20));
        Assert.Equal(new[] { "ended04", "going03", "ended02" }, again.Ended(Sid, since).Select(r => r.RunId));
        Assert.Empty(again.Ended("S-1-5-21-10-20-30-1002", since));
    }
}

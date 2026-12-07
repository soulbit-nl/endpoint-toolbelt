using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using EndpointToolbelt.Protocol;

namespace EndpointToolbelt.App.Core;

/// <summary>
/// One run of the window's own in the service that goes on (or ended) while the status area shows
/// something else. The list row says what it is and how far it is; its button brings the run (or
/// its result) into the status area and the drawer.
/// </summary>
public sealed class RunningEntry : INotifyPropertyChanged
{
    private string _state = "";
    private Tone _tone = Tone.Neutral;

    public RunningEntry(RunOutcome outcome)
    {
        Outcome = outcome ?? throw new ArgumentNullException(nameof(outcome));
        Update(DateTime.UtcNow);
    }

    public event PropertyChangedEventHandler PropertyChanged;

    /// <summary>The run: while it goes on, the records so far (they grow under the window's live lock).</summary>
    public RunOutcome Outcome { get; private set; }

    public ToolbeltAction Action => Outcome.Action;

    public string Name => ActionText.Name(Outcome.Action);

    /// <summary>The package of a support package run that ended in the list; saved when its result is shown.</summary>
    public ReceivedFile File { get; private set; }

    /// <summary>The result is in; the run no longer counts as running.</summary>
    public bool Ended { get; private set; }

    /// <summary>
    /// Its connection ended before its result while it went on: the window asks the service for its
    /// stored result by its run ID now and then.
    /// </summary>
    public bool Polled { get; set; }

    /// <summary>
    /// A run of an earlier window of the app (it ended or went on while the window was closed): its
    /// end was not this window's to record, so only its result is offered.
    /// </summary>
    public bool Earlier { get; set; }

    /// <summary>Polls in a row that found nothing; the window gives up after a few.</summary>
    public int FailedPolls { get; set; }

    /// <summary>Work that belongs to the result and is done when it is shown (a card of the app's own part).</summary>
    public Action AfterShow { get; set; }

    /// <summary>The run's state in a few words: "running, 3 min" or the result word.</summary>
    public string State
    {
        get => _state;
        private set { if (_state != value) { _state = value; Changed(nameof(State)); Changed(nameof(AutomationName)); } }
    }

    /// <summary>The tone of the result (neutral while it runs).</summary>
    public Tone Tone
    {
        get => _tone;
        private set { if (_tone != value) { _tone = value; Changed(nameof(Tone)); } }
    }

    /// <summary>The row's button: Show while it runs, Show result once it ended.</summary>
    public string ButtonText => Ended ? "Show result" : "Show";

    /// <summary>The row's name for a screen reader: what ran and its state.</summary>
    public string AutomationName => Name + ": " + State;

    /// <summary>The button's name for a screen reader, with the tool it is for.</summary>
    public string ButtonName => (Ended ? "Show the result of " : "Show ") + Name;

    /// <summary>The state while it goes on, with the minutes it has run.</summary>
    public void Update(DateTime nowUtc)
    {
        if (Ended) { return; }
        var minutes = Outcome.StartedUtc.HasValue ? Math.Max(0, (int)(nowUtc - Outcome.StartedUtc.Value).TotalMinutes) : 0;
        State = minutes < 1 ? "running" : string.Format(CultureInfo.InvariantCulture, "running, {0} min", minutes);
    }

    /// <summary>The result is in: the row shows its word (OK, WARNING, PROBLEM) and offers Show result.</summary>
    /// <param name="switchedOff">The tools the organization switched off, so the word is the one the status will show.</param>
    public void End(RunOutcome outcome, ReceivedFile file, IEnumerable<string> switchedOff = null)
    {
        Outcome = outcome ?? Outcome;
        File = file;
        Ended = true;
        Polled = false;
        var view = ResultPresenter.Final(Outcome, switchedOff: switchedOff);
        Tone = view.Tone;
        var word = Words.ResultWord(view.Tone);
        State = word.Length > 0 ? "ended: " + word : "ended";
        Changed(nameof(Ended));
        Changed(nameof(ButtonText));
        Changed(nameof(ButtonName));
        Changed(nameof(Outcome));
    }

    private void Changed(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>
/// The Running list: the window's own runs in the service that go on beside what the status area
/// shows, and those that ended there until their result is shown. Each tool once; at most
/// <see cref="ActionConflicts.RunsPerCaller"/> running, as the service allows per user.
/// </summary>
public sealed class RunningList
{
    public ObservableCollection<RunningEntry> Entries { get; } = new();

    public RunningEntry Add(RunOutcome outcome)
    {
        var entry = new RunningEntry(outcome);
        Entries.Add(entry);
        return entry;
    }

    public void Remove(RunningEntry entry) => Entries.Remove(entry);

    /// <summary>The runs that still go on, oldest first.</summary>
    public List<ToolbeltAction> RunningActions() => Entries.Where(e => !e.Ended).Select(e => e.Action).ToList();

    /// <summary>The entry of this run (by its run ID), or null.</summary>
    public RunningEntry ByRunId(string runId)
        => string.IsNullOrEmpty(runId) ? null : Entries.FirstOrDefault(e => string.Equals(e.Outcome.RunId, runId, StringComparison.Ordinal));

    /// <summary>The list is offered (its button in the footer) while it has an entry.</summary>
    public bool Visible => Entries.Count > 0;

    /// <summary>The runs that still go on.</summary>
    public int RunningCount => Entries.Count(e => !e.Ended);

    /// <summary>The runs that ended and whose result waits to be shown.</summary>
    public int ResultCount => Entries.Count(e => e.Ended);

    /// <summary>The footer button's text: "● 2 running", "● 1 running · 1 result", "● 2 results"; empty while the list is empty.</summary>
    public string ButtonText => Summary(RunningCount, ResultCount, "● ", " · ");

    /// <summary>The footer button's name for a screen reader: "Running: 1 running, 1 result waiting".</summary>
    public string ButtonName => Visible ? "Running: " + Summary(RunningCount, ResultCount, "", ", ") + (ResultCount > 0 ? " waiting" : "") : "";

    private static string Summary(int running, int results, string mark, string between)
    {
        var parts = new List<string>();
        if (running > 0) { parts.Add(running.ToString(CultureInfo.InvariantCulture) + " running"); }
        if (results > 0) { parts.Add(Words.Count(results, "result")); }
        return parts.Count == 0 ? "" : mark + string.Join(between, parts);
    }

    /// <summary>Updates the running time of every run that goes on.</summary>
    public void Tick(DateTime nowUtc)
    {
        foreach (var entry in Entries) { entry.Update(nowUtc); }
    }
}

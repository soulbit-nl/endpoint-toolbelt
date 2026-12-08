using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using EndpointToolbelt.App.Core;
using EndpointToolbelt.App.Ui;
using Xunit;
using Xunit.Abstractions;
using Timeline = System.Windows.Media.Animation.Timeline;

namespace EndpointToolbelt.Tests;

/// <summary>
/// One calm, uniform app: one layout for the three tabs at every size (the
/// tabs at the top, one centered column, the mascot at the same place), a calmer Home and at most one
/// dark button per page, and a mascot that lives calmly: its state machine (idle, reactions first,
/// still without animation effects or in high contrast, paused while hidden), tested as logic.
/// </summary>
public class UniformLayoutAndMascotTests
{
    private readonly ITestOutputHelper _output;

    public UniformLayoutAndMascotTests(ITestOutputHelper output) => _output = output;

    private static readonly DateTime T0 = new(2026, 11, 13, 9, 0, 0, DateTimeKind.Utc);

    // --- The mascot's state machine ------------------------------------------------------------

    private static MascotBrain Moving(int seed = 1)
    {
        var brain = new MascotBrain(new Random(seed));
        Assert.True(brain.SetConditions(windowsAnimations: true, highContrast: false, shown: true, T0));
        return brain;
    }

    [Theory]
    [InlineData(false, false, true)]
    [InlineData(true, true, true)]
    [InlineData(true, false, false)]
    public void The_mascot_is_still_with_nothing_scheduled_without_animation_effects_in_high_contrast_or_hidden(bool animations, bool highContrast, bool shown)
    {
        var brain = new MascotBrain(new Random(1));
        brain.SetConditions(animations, highContrast, shown, T0);
        Assert.False(brain.Moving);
        Assert.Null(brain.NextDueUtc);
        // Nothing ever becomes due, and done starts no bounce.
        for (var t = T0; t < T0.AddMinutes(5); t = t.AddSeconds(1)) { Assert.Equal((false, MascotAction.None), brain.Tick(t)); }
        Assert.Equal(MascotAction.None, brain.SetMood(HelperMood.Done, T0.AddMinutes(5)));
        Assert.Equal(MascotAction.None, brain.Action);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(7)]
    [InlineData(42)]
    public void Idle_it_blinks_every_3_to_6_seconds_and_makes_one_small_action_every_3_to_6_seconds_never_two_at_once(int seed)
    {
        var brain = Moving(seed);
        var blinks = new List<DateTime>();
        var actions = new List<(DateTime At, MascotAction Action)>();
        for (var t = T0; t < T0.AddMinutes(20); t = t.AddMilliseconds(100))
        {
            // Someone uses the window now and then, so it stays awake (waiting is tested on its own).
            if (t.Second % 30 == 0 && t.Millisecond == 0) { brain.Input(t); }
            var before = brain.Action;
            var (blink, start) = brain.Tick(t);
            if (blink) { blinks.Add(t); }
            if (start != MascotAction.None)
            {
                // Never more than one action at a time: a new one only starts when none runs.
                Assert.True(before == MascotAction.None || t >= brain.ActionEndsUtc - MascotBrain.ActionLength);
                actions.Add((t, start));
            }
        }
        var gaps = blinks.Zip(blinks.Skip(1), (a, b) => (b - a).TotalSeconds).ToList();
        Assert.NotEmpty(gaps);
        Assert.All(gaps, g => Assert.InRange(g, 2.95, 6.15));
        // Each action starts 3 to 6 seconds after the previous one ended.
        var starts = actions.Select(a => a.At).ToList();
        Assert.InRange((starts[0] - T0).TotalSeconds, 2.95, 6.15);
        Assert.All(starts.Zip(starts.Skip(1), (a, b) => (b - a - MascotBrain.ActionLength).TotalSeconds), g => Assert.InRange(g, 2.95, 6.15));
        // Only the eight idle actions (look left or right, a wave, a tilt, a hop, the bit jumping, a smile, the squash jump), and over 20 minutes each of them.
        Assert.All(actions, a => Assert.Contains(a.Action, new[] { MascotAction.LookLeft, MascotAction.LookRight, MascotAction.Wave, MascotAction.Tilt, MascotAction.Hop, MascotAction.BitHop, MascotAction.Smile, MascotAction.SquashJump }));
        Assert.Equal(8, actions.Select(a => a.Action).Distinct().Count());
    }

    [Fact]
    public void A_click_makes_it_answer_only_when_it_may_move_and_never_on_top_of_another_action()
    {
        // Still (animations off): a click does nothing.
        var still = new MascotBrain(new Random(1));
        Assert.Equal(MascotAction.None, still.Poke(T0));
        // At rest: one of its answers; a second click during it is ignored.
        var brain = Moving();
        Assert.Contains(brain.Poke(T0), MascotBrain.ClickReactions);
        Assert.Equal(MascotAction.None, brain.Poke(T0.AddSeconds(1)));
        // After it ended the next idle action comes a calm pause later, not at once.
        brain.Tick(T0 + MascotBrain.ActionLength);
        Assert.True(brain.NextActionUtc >= T0 + MascotBrain.ActionLength + MascotBrain.ActionMin - TimeSpan.FromMilliseconds(1));
        Assert.Contains(brain.Poke(T0.AddSeconds(2)), MascotBrain.ClickReactions);
        // While it works, a click does nothing.
        var busy = Moving();
        busy.SetMood(HelperMood.Working, T0);
        Assert.Equal(MascotAction.None, busy.Poke(T0.AddSeconds(1)));
        // While it asks for attention or shows an error it still answers a click (a puzzled tilt or a look around);
        // its mood stays and a second click during the tilt is ignored.
        foreach (var mood in new[] { HelperMood.Attention, HelperMood.Error })
        {
            var worried = Moving();
            worried.SetMood(mood, T0);
            Assert.Contains(worried.Poke(T0.AddSeconds(1)), MascotBrain.CalmClickReactions);
            Assert.Equal(mood, worried.Mood);
            Assert.Equal(MascotAction.None, worried.Poke(T0.AddSeconds(1.5)));
            worried.Tick(T0.AddSeconds(1) + MascotBrain.ActionLength);
            Assert.Equal(MascotAction.None, worried.Action);
        }
        // Done: after its own bounce, a click gets one of the answers that move the whole figure.
        var done = Moving();
        Assert.Equal(MascotAction.Bounce, done.SetMood(HelperMood.Done, T0));
        Assert.Equal(MascotAction.None, done.Poke(T0.AddMilliseconds(100)));
        done.Tick(T0 + MascotBrain.BounceLength);
        Assert.Contains(done.Poke(T0 + MascotBrain.BounceLength + TimeSpan.FromMilliseconds(100)), MascotBrain.DoneClickReactions);
    }

    [Fact]
    public void A_reaction_stops_an_idle_action_and_only_calm_ones_follow_while_something_is_wrong()
    {
        var brain = Moving();
        // Run until an idle action is going.
        var t = T0;
        while (brain.Action == MascotAction.None) { t = t.AddMilliseconds(100); brain.Tick(t); }
        // Something runs: the working look takes over at once.
        Assert.Equal(MascotAction.None, brain.SetMood(HelperMood.Working, t));
        Assert.Equal(MascotAction.None, brain.Action);
        Assert.Null(brain.NextActionUtc);
        for (var end = t.AddMinutes(2); t < end; t = t.AddMilliseconds(250)) { Assert.Equal(MascotAction.None, brain.Tick(t).Start); }
        // It ended OK: the happy bounce, which is the one action now.
        Assert.Equal(MascotAction.Bounce, brain.SetMood(HelperMood.Done, t));
        Assert.Equal(MascotAction.Bounce, brain.Action);
        brain.Tick(t.AddSeconds(1));
        Assert.Equal(MascotAction.None, brain.Action);
        // The concerned look while the page shows a problem: only calm actions (a look aside, a tilt),
        // never a hop, wave or smile; the same for an error.
        foreach (var worried in new[] { HelperMood.Attention, HelperMood.Error })
        {
            t = t.AddSeconds(2);
            brain.SetMood(worried, t);
            Assert.InRange((brain.NextActionUtc.Value - t).TotalSeconds, 2.99, 6.01);
            var calm = new List<MascotAction>();
            for (var end = t.AddMinutes(2); t < end; t = t.AddMilliseconds(250))
            {
                var start = brain.Tick(t).Start;
                if (start != MascotAction.None) { calm.Add(start); }
            }
            Assert.NotEmpty(calm);
            Assert.All(calm, a => Assert.Contains(a, new[] { MascotAction.LookLeft, MascotAction.LookRight, MascotAction.Tilt }));
            brain.SetMood(HelperMood.Idle, t);
        }
        // Idle again: the next action comes after a calm pause, never at once.
        t = t.AddSeconds(2);
        brain.SetMood(HelperMood.Working, t);
        brain.SetMood(HelperMood.Idle, t);
        Assert.Equal(MascotAction.None, brain.Action);
        Assert.InRange((brain.NextActionUtc.Value - t).TotalSeconds, 2.99, 6.01);
        Assert.Equal(MascotAction.None, brain.Tick(t.AddSeconds(2.9)).Start);
    }

    [Fact]
    public void Hidden_it_pauses_with_nothing_scheduled_and_shown_again_it_starts_over_calmly()
    {
        var brain = Moving();
        var t = T0;
        while (brain.Action == MascotAction.None) { t = t.AddMilliseconds(100); brain.Tick(t); }
        // Minimized: still at once, the action stopped, nothing due.
        Assert.True(brain.SetConditions(true, false, shown: false, t));
        Assert.False(brain.Moving);
        Assert.Equal(MascotAction.None, brain.Action);
        Assert.Null(brain.NextDueUtc);
        // Shown again: a blink and an action are scheduled at their calm distances.
        Assert.True(brain.SetConditions(true, false, shown: true, t.AddMinutes(10)));
        Assert.InRange((brain.NextBlinkUtc.Value - t.AddMinutes(10)).TotalSeconds, 2.99, 6.01);
        Assert.InRange((brain.NextActionUtc.Value - t.AddMinutes(10)).TotalSeconds, 2.99, 6.01);
        // The same conditions again change nothing.
        Assert.False(brain.SetConditions(true, false, true, t.AddMinutes(11)));
    }

    // --- Answers to a click, and waiting while nobody uses the window ----------------------------

    /// <summary>Clicks one after another, each after the previous answer ended; the answers in order.</summary>
    private static List<MascotAction> Clicks(MascotBrain brain, DateTime from, int count)
    {
        var answers = new List<MascotAction>();
        var t = from;
        for (var i = 0; i < count; i++)
        {
            answers.Add(brain.Poke(t));
            t += MascotBrain.ActionLength;
            brain.Tick(t);
            t = t.AddMilliseconds(100);
        }
        return answers;
    }

    [Theory]
    [InlineData(1)]
    [InlineData(7)]
    [InlineData(42)]
    public void A_click_gets_each_of_its_answers_and_never_the_same_one_twice_in_a_row(int seed)
    {
        // At rest: all ten answers, each of them reached.
        var brain = Moving(seed);
        var answers = Clicks(brain, T0, 200);
        Assert.Equal(10, MascotBrain.ClickReactions.Count);
        Assert.Equal(MascotBrain.ClickReactions.OrderBy(a => a), answers.Distinct().OrderBy(a => a));
        Assert.All(answers.Zip(answers.Skip(1), (a, b) => (a, b)), p => Assert.NotEqual(p.a, p.b));
        // Done: the answers that move the whole figure; attention and error: the calm ones. Never twice in a row either.
        foreach (var (mood, set) in new[] { (HelperMood.Done, MascotBrain.DoneClickReactions), (HelperMood.Attention, MascotBrain.CalmClickReactions), (HelperMood.Error, MascotBrain.CalmClickReactions) })
        {
            var other = Moving(seed);
            other.SetMood(mood, T0);
            other.Tick(T0 + MascotBrain.BounceLength);
            var those = Clicks(other, T0.AddSeconds(1), 60);
            Assert.Equal(set.OrderBy(a => a), those.Distinct().OrderBy(a => a));
            Assert.All(those.Zip(those.Skip(1), (a, b) => (a, b)), p => Assert.NotEqual(p.a, p.b));
            Assert.Equal(mood, other.Mood);
        }
    }

    [Fact]
    public void Rapid_clicks_never_stack_an_answer_runs_to_its_end_and_the_clicks_during_it_are_ignored()
    {
        var brain = Moving();
        var first = brain.Poke(T0);
        Assert.NotEqual(MascotAction.None, first);
        var ends = brain.ActionEndsUtc;
        for (var t = T0.AddMilliseconds(50); t < ends; t = t.AddMilliseconds(50))
        {
            Assert.Equal(MascotAction.None, brain.Poke(t));
            Assert.Equal(first, brain.Action);
            Assert.Equal(ends, brain.ActionEndsUtc);
        }
        // An idle action that runs is not stacked on either.
        brain.Tick(ends);
        var t2 = ends;
        while (brain.Action == MascotAction.None) { t2 = t2.AddMilliseconds(100); brain.Tick(t2); }
        var idle = brain.Action;
        Assert.Equal(MascotAction.None, brain.Poke(t2.AddMilliseconds(100)));
        Assert.Equal(idle, brain.Action);
    }

    [Fact]
    public void At_rest_without_input_it_gets_impatient_after_a_minute_then_bored_after_three_and_input_wakes_it()
    {
        Assert.Equal(TimeSpan.FromMinutes(1), MascotBrain.ImpatientAfter);
        Assert.Equal(TimeSpan.FromMinutes(3), MascotBrain.BoredAfter);
        var brain = Moving(3);
        var seen = new List<(DateTime At, MascotIdleStage Stage, bool Blink, MascotAction Start)>();
        for (var t = T0; t < T0.AddMinutes(8); t = t.AddMilliseconds(100))
        {
            var (blink, start) = brain.Tick(t);
            seen.Add((t, brain.Stage, blink, start));
        }
        MascotIdleStage StageAt(double seconds) => seen.Last(s => s.At <= T0.AddSeconds(seconds)).Stage;
        Assert.Equal(MascotIdleStage.Awake, StageAt(59.9));
        Assert.Equal(MascotIdleStage.Impatient, StageAt(60));
        Assert.Equal(MascotIdleStage.Impatient, StageAt(179.9));
        Assert.Equal(MascotIdleStage.Bored, StageAt(180));
        Assert.Equal(MascotIdleStage.Bored, StageAt(479));
        var idle = new[] { MascotAction.LookLeft, MascotAction.LookRight, MascotAction.Wave, MascotAction.Tilt, MascotAction.Hop, MascotAction.BitHop, MascotAction.Smile, MascotAction.SquashJump };
        var started = seen.Where(s => s.Start != MascotAction.None).ToList();
        Assert.All(started.Where(s => s.Stage == MascotIdleStage.Awake), s => Assert.Contains(s.Start, idle));
        // Impatient: it looks around, taps its bit and checks its watch, all of them.
        var impatient = started.Where(s => s.Stage == MascotIdleStage.Impatient).Select(s => s.Start).ToList();
        Assert.Equal(MascotBrain.ImpatientActions.OrderBy(a => a), impatient.Distinct().OrderBy(a => a));
        // Bored: it yawns and dozes at a slower pace, and does not blink (its eyes are half closed).
        var bored = started.Where(s => s.Stage == MascotIdleStage.Bored).ToList();
        Assert.Equal(MascotBrain.BoredActions.OrderBy(a => a), bored.Select(s => s.Start).Distinct().OrderBy(a => a));
        Assert.All(bored.Zip(bored.Skip(1), (a, b) => (b.At - a.At - MascotBrain.ActionLength).TotalSeconds), g => Assert.InRange(g, 5.95, 12.15));
        Assert.DoesNotContain(seen, s => s.Stage == MascotIdleStage.Bored && s.Blink);
        // Input wakes it at once: a sign of waiting that runs stops, the next idle action comes a calm pause later.
        var now = T0.AddMinutes(8);
        while (brain.Action == MascotAction.None) { now = now.AddMilliseconds(100); brain.Tick(now); }
        Assert.Contains(brain.Action, MascotBrain.BoredActions);
        Assert.True(brain.Input(now));
        Assert.Equal(MascotIdleStage.Awake, brain.Stage);
        Assert.Equal(MascotAction.None, brain.Action);
        Assert.InRange((brain.NextActionUtc.Value - now).TotalSeconds, 2.99, 6.01);
        Assert.False(brain.Input(now.AddSeconds(1)));
        // The waiting starts over from the input: awake for a minute again.
        brain.Tick(now.AddSeconds(59));
        Assert.Equal(MascotIdleStage.Awake, brain.Stage);
        brain.Tick(now.AddSeconds(61));
        Assert.Equal(MascotIdleStage.Impatient, brain.Stage);
        // A click is input too.
        brain.Poke(now.AddSeconds(62));
        Assert.Equal(MascotIdleStage.Awake, brain.Stage);
    }

    [Fact]
    public void Waiting_shows_only_at_rest_while_it_moves()
    {
        // Another mood: never impatient or bored, and only its own actions.
        var brain = Moving(5);
        brain.SetMood(HelperMood.Attention, T0);
        for (var t = T0; t < T0.AddMinutes(5); t = t.AddMilliseconds(250))
        {
            var start = brain.Tick(t).Start;
            Assert.Equal(MascotIdleStage.Awake, brain.Stage);
            if (start != MascotAction.None) { Assert.Contains(start, new[] { MascotAction.LookLeft, MascotAction.LookRight, MascotAction.Tilt }); }
        }
        // Back at rest after five minutes without input: bored at the next tick; a mood change ends it.
        brain.SetMood(HelperMood.Idle, T0.AddMinutes(5));
        brain.Tick(T0.AddMinutes(5).AddSeconds(1));
        Assert.Equal(MascotIdleStage.Bored, brain.Stage);
        brain.SetMood(HelperMood.Working, T0.AddMinutes(5).AddSeconds(2));
        Assert.Equal(MascotIdleStage.Awake, brain.Stage);
        // Still (animations off, high contrast) or hidden: nothing ticks, so it never waits; shown again, it starts over.
        foreach (var (animations, highContrast, shown) in new[] { (false, false, true), (true, true, true), (true, false, false) })
        {
            var still = new MascotBrain(new Random(1));
            still.SetConditions(animations, highContrast, shown, T0);
            still.Tick(T0.AddMinutes(10));
            Assert.Equal(MascotIdleStage.Awake, still.Stage);
        }
        var hidden = Moving(5);
        hidden.Tick(T0.AddMinutes(4));
        Assert.Equal(MascotIdleStage.Bored, hidden.Stage);
        hidden.SetConditions(true, false, shown: false, T0.AddMinutes(4));
        Assert.Equal(MascotIdleStage.Awake, hidden.Stage);
        hidden.SetConditions(true, false, shown: true, T0.AddMinutes(30));
        hidden.Tick(T0.AddMinutes(30).AddSeconds(30));
        Assert.Equal(MascotIdleStage.Awake, hidden.Stage);
    }

    // --- The mascot control: storyboards, never a redraw timer -----------------------------------

    private static IEnumerable<System.Windows.Media.Animation.Timeline> All(System.Windows.Media.Animation.Timeline timeline)
    {
        yield return timeline;
        if (timeline is TimelineGroup group)
        {
            foreach (var child in group.Children.SelectMany(All)) { yield return child; }
        }
    }

    [Fact]
    public void The_mascot_moves_through_storyboards_at_a_low_frame_rate_and_never_flashes()
    {
        MainWindowPagesTests.OnSta(() =>
        {
            var mascot = new HelperCharacter(new Random(3)) { Name = "Mascot" };
            Assert.Empty(mascot.Running);
            mascot.AnimationsEnabled = true;
            Assert.True(mascot.IsAnimating);
            // Breathing runs; the next due moment has a one-shot timer, seconds away (not a redraw timer).
            Assert.NotEmpty(mascot.Running);
            Assert.True(mascot.Timer.IsEnabled);
            Assert.True(mascot.Timer.Interval >= MascotBrain.BlinkMin - TimeSpan.FromMilliseconds(100), mascot.Timer.Interval.ToString());
            foreach (var mood in new[] { HelperMood.Working, HelperMood.Scanning, HelperMood.Done, HelperMood.Attention, HelperMood.Error, HelperMood.Idle })
            {
                mascot.Mood = mood;
                foreach (var board in mascot.Running)
                {
                    // A low frame rate: the window redraws little.
                    Assert.InRange(Timeline.GetDesiredFrameRate(board) ?? 60, 1, HelperCharacter.ActionFrameRate);
                    // WCAG 2.3.1: nothing repeats faster than three times a second.
                    foreach (var part in All(board).Where(p => p.RepeatBehavior == RepeatBehavior.Forever))
                    {
                        Assert.True(part.Duration.HasTimeSpan && part.Duration.TimeSpan.TotalSeconds * (part.AutoReverse ? 2 : 1) >= 0.34, mood + ": " + part.Duration);
                    }
                }
            }
            // Back at rest after every mood: the breathing and the idle bit's float run (the working dots and a reaction ended with their mood).
            Assert.Equal(2, mascot.Running.Count);
            var drift = mascot.Running.SelectMany(All).OfType<DoubleAnimation>().Single(a => a.RepeatBehavior == RepeatBehavior.Forever && a.From == 0);
            // Big enough to see at the size the mascot is shown (48 of its 120 units): at least 2 px.
            Assert.True(Math.Abs(drift.To.Value) * 48 / 120 >= 2, drift.To.Value.ToString());
            // The breathing scale is 1 to 2 %.
            var breath = mascot.Running.SelectMany(All).OfType<DoubleAnimation>().Where(a => a.RepeatBehavior == RepeatBehavior.Forever && a.From == 1).ToList();
            Assert.Equal(2, breath.Count);
            Assert.All(breath, b => Assert.InRange(Math.Abs(b.To.Value - 1), 0.01, 0.02));
            // Each action ends where it started, so a stopped action leaves the still pose.
            foreach (var action in ((MascotAction[])Enum.GetValues(typeof(MascotAction))).Where(a => a != MascotAction.None))
            {
                var board = mascot.ActionStoryboard(action);
                Assert.NotEmpty(board.Children);
                // A move or turn ends at 0, a scale (the squash jump) at 1.
                Assert.All(board.Children.OfType<DoubleAnimationUsingKeyFrames>(), k => Assert.Equal(
                    Storyboard.GetTargetProperty(k).PathParameters.OfType<DependencyProperty>().Any(p => p.Name.StartsWith("Scale", StringComparison.Ordinal)) ? 1 : 0, k.KeyFrames[k.KeyFrames.Count - 1].Value));
                Assert.Equal(action == MascotAction.Bounce ? MascotBrain.BounceLength : MascotBrain.ActionLength, board.Children[0].Duration.TimeSpan);
            }
            // Big enough to see at 48 DIP (times 48/120): a look at least 6 DIP, a hop at least 10, a tilt at
            // least 12 degrees, reached within 0.25 s; the calm set (attention, error) about two thirds of that.
            double Peak(MascotAction action) => mascot.ActionStoryboard(action).Children.OfType<DoubleAnimationUsingKeyFrames>()
                .SelectMany(k => k.KeyFrames.Cast<DoubleKeyFrame>()).Max(f => Math.Abs(f.Value));
            Assert.True(Peak(MascotAction.LookLeft) * 48 / 120 >= 6);
            Assert.True(Peak(MascotAction.Hop) * 48 / 120 >= 10);
            Assert.True(Peak(MascotAction.Tilt) >= 12);
            Assert.All(new[] { MascotAction.LookLeft, MascotAction.Tilt, MascotAction.Hop },
                a => Assert.True(mascot.ActionStoryboard(a).Children.OfType<DoubleAnimationUsingKeyFrames>().First().KeyFrames[0].KeyTime.TimeSpan <= TimeSpan.FromSeconds(0.25)));
            Assert.InRange(HelperCharacter.LookCalm / HelperCharacter.LookIdle, 0.5, 0.75);
            Assert.InRange(HelperCharacter.TiltCalm / HelperCharacter.TiltIdle, 0.5, 0.75);
            // The bit sits 8 units below the figure's top; floating and jumping together it must stay inside the
            // mascot's 12 DIP top margin, or it is cut off.
            Assert.True((Peak(MascotAction.BitHop) + Math.Abs(drift.To.Value) - 8) * 48 / 120 <= 12);
            // Done starts the bounce at once (a reaction).
            mascot.Mood = HelperMood.Done;
            Assert.Equal(MascotAction.Bounce, mascot.Brain.Action);
            // Paused (the window minimized or hidden): every storyboard stops and nothing is scheduled.
            mascot.Paused = true;
            Assert.False(mascot.IsAnimating);
            Assert.Empty(mascot.Running);
            Assert.False(mascot.Timer.IsEnabled);
            mascot.Paused = false;
            Assert.True(mascot.IsAnimating);
            // High contrast: still too.
            mascot.HighContrast = true;
            Assert.False(mascot.IsAnimating);
            Assert.Empty(mascot.Running);
            Assert.False(mascot.Timer.IsEnabled);
            mascot.HighContrast = false;
            mascot.AnimationsEnabled = false;
            Assert.Empty(mascot.Running);
        });
    }

    [Fact]
    public void With_Windows_animations_off_a_click_shows_a_still_pose_for_a_moment()
    {
        // A remote session turns Windows animations off by default: a click still answers, without movement.
        MainWindowPagesTests.OnSta(() =>
        {
            var mascot = new HelperCharacter(new Random(5)) { AnimationsEnabled = false, Mood = HelperMood.Attention };
            mascot.Poke();
            Assert.True(mascot.StillPoseShown);
            Assert.Equal(-8, mascot.TiltAngle);
            Assert.Empty(mascot.Running);
            mascot.EndStillPose();
            Assert.False(mascot.StillPoseShown);
            Assert.Equal(0, mascot.TiltAngle);
            // At rest it smiles for a moment; a new mood ends the still pose.
            mascot.Mood = HelperMood.Idle;
            mascot.Poke();
            Assert.True(mascot.StillPoseShown);
            mascot.Mood = HelperMood.Working;
            Assert.False(mascot.StillPoseShown);
            // While it works, a click does nothing.
            mascot.Poke();
            Assert.False(mascot.StillPoseShown);
            Assert.Empty(mascot.Running);
        });
    }

    [Fact]
    public void A_tick_with_a_test_clock_starts_one_action_storyboard_and_ends_it()
    {
        MainWindowPagesTests.OnSta(() =>
        {
            var mascot = new HelperCharacter(new Random(5)) { AnimationsEnabled = true };
            var brain = mascot.Brain;
            var t = DateTime.UtcNow;
            while (brain.Action == MascotAction.None) { t = t.AddMilliseconds(250); mascot.Tick(t); }
            var action = mascot.CurrentAction;
            Assert.NotNull(action);
            Assert.Contains(action, mascot.Running);
            mascot.Tick(t.AddSeconds(2));
            Assert.Equal(MascotAction.None, brain.Action);
            Assert.Null(mascot.CurrentAction);
            Assert.DoesNotContain(action, mascot.Running);
            mascot.AnimationsEnabled = false;
        });
    }

    [Fact]
    public void Rapid_clicks_on_the_control_start_one_answer_and_never_stack_storyboards()
    {
        MainWindowPagesTests.OnSta(() =>
        {
            var mascot = new HelperCharacter(new Random(9)) { AnimationsEnabled = true };
            var t = DateTime.UtcNow;
            mascot.Poke(t);
            var answer = mascot.CurrentAction;
            Assert.NotNull(answer);
            var count = mascot.Running.Count;
            for (var i = 1; i <= 10; i++) { mascot.Poke(t.AddMilliseconds(100 * i)); }
            Assert.Same(answer, mascot.CurrentAction);
            Assert.Equal(count, mascot.Running.Count);
            // Every answer's storyboard is short, at the action frame rate, and nothing in it repeats.
            foreach (var reaction in MascotBrain.ClickReactions.Concat(new[] { MascotAction.PuzzledTilt }))
            {
                var board = mascot.ActionStoryboard(reaction);
                Assert.Equal(HelperCharacter.ActionFrameRate, Timeline.GetDesiredFrameRate(board));
                Assert.All(All(board), part => Assert.Equal(new RepeatBehavior(1), part.RepeatBehavior));
                Assert.InRange(board.Children.Max(c => c.Duration.TimeSpan.TotalSeconds), 1, 2);
            }
            mascot.AnimationsEnabled = false;
        });
    }

    [Fact]
    public void Bored_it_half_closes_its_eyes_and_input_wakes_it_with_no_timer_of_its_own()
    {
        MainWindowPagesTests.OnSta(() =>
        {
            var mascot = new HelperCharacter(new Random(11)) { AnimationsEnabled = true };
            var t = DateTime.UtcNow;
            var end = t + MascotBrain.BoredAfter + TimeSpan.FromSeconds(30);
            for (; t < end; t = t.AddMilliseconds(250)) { mascot.Tick(t); }
            Assert.Equal(MascotIdleStage.Bored, mascot.Brain.Stage);
            Assert.Equal(HelperCharacter.DrowsyLids, mascot.LidsScale);
            // Still the one one-shot timer, seconds away.
            Assert.True(mascot.Timer.IsEnabled);
            Assert.True(mascot.Timer.Interval >= TimeSpan.FromMilliseconds(50));
            // A sleepy action that runs stops at once when input comes, and the eyes open.
            while (mascot.CurrentAction == null) { t = t.AddMilliseconds(250); mascot.Tick(t); }
            mascot.NoteInput(t);
            Assert.Equal(MascotIdleStage.Awake, mascot.Brain.Stage);
            Assert.Equal(1, mascot.LidsScale);
            Assert.Null(mascot.CurrentAction);
            // Minimized while bored: nothing runs and the eyes are open.
            for (end = t + MascotBrain.BoredAfter + TimeSpan.FromSeconds(10); t < end; t = t.AddMilliseconds(500)) { mascot.Tick(t); }
            Assert.Equal(HelperCharacter.DrowsyLids, mascot.LidsScale);
            mascot.Paused = true;
            Assert.Equal(1, mascot.LidsScale);
            Assert.Empty(mascot.Running);
            mascot.Paused = false;
            // High contrast or Windows animations off: still, so it never gets sleepy and a click starts nothing.
            foreach (var setting in new Action[] { () => mascot.HighContrast = true, () => mascot.AnimationsEnabled = false })
            {
                mascot.HighContrast = false;
                mascot.AnimationsEnabled = true;
                setting();
                var later = t + MascotBrain.BoredAfter + TimeSpan.FromMinutes(1);
                mascot.Tick(later);
                Assert.Equal(1, mascot.LidsScale);
                Assert.Empty(mascot.Running);
                if (mascot.HighContrast)
                {
                    mascot.Poke(later);
                    Assert.Null(mascot.CurrentAction);
                    Assert.False(mascot.StillPoseShown);
                }
            }
            mascot.EndStillPose();
        });
    }

    [Fact]
    public void With_Windows_animations_off_a_click_at_rest_shows_one_of_four_still_poses_never_the_same_twice_in_a_row()
    {
        MainWindowPagesTests.OnSta(() =>
        {
            var mascot = new HelperCharacter(new Random(13)) { AnimationsEnabled = false };
            var poses = new List<MascotAction>();
            for (var i = 0; i < 40; i++)
            {
                mascot.Poke();
                Assert.True(mascot.StillPoseShown);
                var pose = mascot.Brain.LastReaction;
                poses.Add(pose);
                // The pose shows, without movement.
                Assert.Empty(mascot.Running);
                switch (pose)
                {
                    case MascotAction.HappyHop: Assert.True(mascot.SmileShown); break;
                    case MascotAction.Wink: Assert.Equal(HelperCharacter.WinkClosed, mascot.WinkScale); break;
                    case MascotAction.Heart: Assert.Equal(1, mascot.HeartOpacity); break;
                    case MascotAction.LookAround: Assert.Equal(-HelperCharacter.LookIdle, mascot.IdleLookX); break;
                    default: Assert.Fail("Unexpected still pose " + pose); break;
                }
                // A click while one shows is ignored.
                mascot.Poke();
                Assert.Equal(pose, mascot.Brain.LastReaction);
                mascot.EndStillPose();
                Assert.False(mascot.SmileShown);
                Assert.Equal(1, mascot.WinkScale);
                Assert.Equal(0, mascot.HeartOpacity);
                Assert.Equal(0, mascot.IdleLookX);
            }
            Assert.Equal(MascotBrain.StillClickPoses.OrderBy(a => a), poses.Distinct().OrderBy(a => a));
            Assert.All(poses.Zip(poses.Skip(1), (a, b) => (a, b)), p => Assert.NotEqual(p.a, p.b));
            // Done, attention and error keep the puzzled tilt.
            mascot.Mood = HelperMood.Done;
            mascot.Poke();
            Assert.Equal(-8, mascot.TiltAngle);
            mascot.EndStillPose();
        });
    }

    /// <summary>
    /// One tick of WPF's animation clock. A test window never renders, so nothing ticks on its own, and a
    /// storyboard's start, stop and removal only reach the animated values at the next tick.
    /// </summary>
    private static void AnimationTick()
    {
        const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic;
        var mediaContext = typeof(Visual).Assembly.GetType("System.Windows.Media.MediaContext");
        var context = mediaContext.GetMethod("From", Any | BindingFlags.Static).Invoke(null, new object[] { System.Windows.Threading.Dispatcher.CurrentDispatcher });
        var timeManager = mediaContext.GetProperty("TimeManager", Any | BindingFlags.Instance).GetValue(context);
        timeManager.GetType().GetMethod("Tick", Any | BindingFlags.Instance).Invoke(timeManager, null);
    }

    /// <summary>
    /// The actions that change an element of the figure (its opacity or visibility: the heart, the "z", a
    /// mouth, the happy eyes) besides its transforms. Storyboards on transforms (freezables) do not reach
    /// their values in a host that never renders, so only these show halfway in a test.
    /// </summary>
    private static readonly MascotAction[] ChangesAnElement =
    {
        MascotAction.Smile, MascotAction.Yawn, MascotAction.Doze, MascotAction.HappyHop, MascotAction.Stretch, MascotAction.Heart,
    };

    /// <summary>Moves the action that runs on <paramref name="mascot"/> 0.6 s in, where every action has moved something.</summary>
    private static void Midway(HelperCharacter mascot, MascotAction action)
    {
        Assert.Contains(mascot.CurrentAction, mascot.Running);
        AnimationTick();
        mascot.CurrentAction.SeekAlignedToLastTick(mascot, TimeSpan.FromSeconds(0.6), TimeSeekOrigin.BeginTime);
        AnimationTick();
        if (ChangesAnElement.Contains(action)) { Assert.False(mascot.AtRest, action + " changes nothing"); }
    }

    private static void StartMidway(HelperCharacter mascot, MascotAction action)
    {
        mascot.StartActionForTest(action);
        Midway(mascot, action);
    }

    [Fact]
    public void Every_action_stopped_halfway_by_a_new_mood_or_a_pause_leaves_the_mascot_at_rest()
    {
        MainWindowPagesTests.OnSta(() =>
        {
            var mascot = new HelperCharacter(new Random(17)) { AnimationsEnabled = true };
            Assert.True(mascot.AtRest);
            foreach (var action in ((MascotAction[])Enum.GetValues(typeof(MascotAction))).Where(a => a is not (MascotAction.None or MascotAction.Bounce)))
            {
                // Stopped by a new mood (something starts running).
                mascot.Mood = HelperMood.Idle;
                StartMidway(mascot, action);
                var board = mascot.CurrentAction;
                mascot.Mood = HelperMood.Working;
                Assert.Null(mascot.CurrentAction);
                Assert.DoesNotContain(board, mascot.Running);
                AnimationTick();
                Assert.True(mascot.AtRest, action + " after a new mood: " + string.Join(", ", mascot.NotAtRest));
                // Stopped by a pause (the window minimized).
                mascot.Mood = HelperMood.Idle;
                StartMidway(mascot, action);
                mascot.Paused = true;
                Assert.Empty(mascot.Running);
                AnimationTick();
                Assert.True(mascot.AtRest, action + " after a pause: " + string.Join(", ", mascot.NotAtRest));
                mascot.Paused = false;
            }
            mascot.AnimationsEnabled = false;
        });
    }

    [Theory]
    [InlineData(MascotAction.Tap)]
    [InlineData(MascotAction.CheckWatch)]
    [InlineData(MascotAction.Yawn)]
    [InlineData(MascotAction.Doze)]
    public void Input_during_a_sign_of_waiting_stops_it_at_once_and_leaves_the_mascot_at_rest(MascotAction sign)
    {
        MainWindowPagesTests.OnSta(() =>
        {
            var mascot = new HelperCharacter(new Random(19)) { AnimationsEnabled = true };
            var t = DateTime.UtcNow;
            var end = t.AddMinutes(30);
            while (mascot.Brain.Action != sign)
            {
                t = t.AddMilliseconds(250);
                Assert.True(t < end, sign + " never started");
                mascot.Tick(t);
            }
            Midway(mascot, sign);
            mascot.NoteInput(t.AddMilliseconds(100));
            Assert.Equal(MascotAction.None, mascot.Brain.Action);
            Assert.Null(mascot.CurrentAction);
            // A blink of 0.2 s that started before ends too.
            System.Threading.Thread.Sleep(300);
            AnimationTick();
            Assert.True(mascot.AtRest, string.Join(", ", mascot.NotAtRest));
            Assert.Equal(1, mascot.LidsScale);
            mascot.AnimationsEnabled = false;
        });
    }

    [Fact]
    public void A_new_mood_while_it_is_bored_opens_its_eyes()
    {
        MainWindowPagesTests.OnSta(() =>
        {
            var mascot = new HelperCharacter(new Random(23)) { AnimationsEnabled = true };
            mascot.Tick(DateTime.UtcNow + MascotBrain.BoredAfter + TimeSpan.FromSeconds(5));
            Assert.Equal(HelperCharacter.DrowsyLids, mascot.LidsScale);
            mascot.Mood = HelperMood.Working;
            Assert.Equal(MascotIdleStage.Awake, mascot.Brain.Stage);
            Assert.Equal(1, mascot.LidsScale);
            mascot.AnimationsEnabled = false;
        });
    }

    [Fact]
    public void Ending_a_still_pose_undoes_it_also_while_an_animation_turns_the_body()
    {
        MainWindowPagesTests.OnSta(() =>
        {
            var mascot = new HelperCharacter(new Random(13)) { AnimationsEnabled = false };
            foreach (var pose in MascotBrain.StillClickPoses)
            {
                // Click until this pose shows; an animation on the tilt runs when the pose ends.
                for (var i = 0; i < 20 && mascot.Brain.LastReaction != pose; i++) { mascot.EndStillPose(); mascot.Poke(); }
                Assert.Equal(pose, mascot.Brain.LastReaction);
                Assert.True(mascot.StillPoseShown);
                Assert.False(mascot.AtRest && !mascot.SmileShown);
                mascot.TiltTransform.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(0, 15, TimeSpan.FromSeconds(1)));
                Assert.True(mascot.TiltTransform.HasAnimatedProperties);
                mascot.EndStillPose();
                mascot.TiltTransform.BeginAnimation(RotateTransform.AngleProperty, null);
                Assert.True(mascot.AtRest, pose + ": " + string.Join(", ", mascot.NotAtRest));
                Assert.False(mascot.SmileShown);
            }
        });
    }

    // --- Scanning while Analyze disk space scans ------------------------------------------------------

    /// <summary>The length of the scanning round that runs now (the one repeating key-frame movement), or null.</summary>
    private static double? ScanRound(HelperCharacter mascot)
    {
        var rounds = mascot.Running.SelectMany(All).OfType<DoubleAnimationUsingKeyFrames>()
            .Where(k => k.RepeatBehavior == RepeatBehavior.Forever).Select(k => k.Duration.TimeSpan.TotalSeconds).Distinct().ToList();
        Assert.True(rounds.Count <= 1, string.Join(", ", rounds));
        return rounds.Count == 0 ? null : rounds[0];
    }

    /// <summary>The largest turn of the glass in the scanning round that runs now.</summary>
    private static double GlassTurn(HelperCharacter mascot) => mascot.Running.SelectMany(All).OfType<DoubleAnimationUsingKeyFrames>()
        .Where(k => Storyboard.GetTargetProperty(k).PathParameters.Contains(RotateTransform.AngleProperty))
        .SelectMany(k => k.KeyFrames.Cast<DoubleKeyFrame>()).Max(f => Math.Abs(f.Value));

    [Fact]
    public void The_brain_makes_no_actions_while_it_scans_and_a_click_does_nothing()
    {
        var brain = Moving(4);
        var t = T0;
        Assert.Equal(MascotAction.None, brain.SetMood(HelperMood.Scanning, t));
        Assert.Null(brain.NextActionUtc);
        for (var end = t.AddMinutes(2); t < end; t = t.AddMilliseconds(250)) { Assert.Equal(MascotAction.None, brain.Tick(t).Start); }
        Assert.Equal(MascotAction.None, brain.Poke(t));
        // The scan ends with its results: the happy bounce.
        Assert.Equal(MascotAction.Bounce, brain.SetMood(HelperMood.Done, t));
    }

    [Fact]
    public void While_it_scans_the_glass_sweeps_in_a_seamless_round_slower_on_a_light_scan_and_the_end_is_the_bounce()
    {
        MainWindowPagesTests.OnSta(() =>
        {
            var mascot = new HelperCharacter(new Random(7)) { AnimationsEnabled = true, Mood = HelperMood.Scanning };
            Assert.True(mascot.IsAnimating);
            Assert.Equal(HelperCharacter.ScanLoop, ScanRound(mascot).Value, 3);
            Assert.Equal(4, GlassTurn(mascot), 3);
            foreach (var board in mascot.Running) { Assert.InRange(Timeline.GetDesiredFrameRate(board) ?? 60, 1, HelperCharacter.ActionFrameRate); }
            // Every part of the round ends where it started, or is out of sight at the turn (a bit, at opacity 0).
            var keys = mascot.Running.SelectMany(All).OfType<DoubleAnimationUsingKeyFrames>().Where(k => k.RepeatBehavior == RepeatBehavior.Forever).ToList();
            var opacities = keys.Where(k => Storyboard.GetTargetProperty(k).PathParameters.Contains(UIElement.OpacityProperty)).ToList();
            Assert.Equal(3, opacities.Count);
            Assert.All(opacities, k => Assert.Equal(k.KeyFrames[0].Value, k.KeyFrames[k.KeyFrames.Count - 1].Value));
            // The glass sweeps 18 units each way and turns 4 degrees, the eyes look 6 each way: from the left end and back to it.
            foreach (var (target, property, size) in new (DependencyObject, DependencyProperty, double)[]
            {
                (mascot.ScanGlassMove, TranslateTransform.XProperty, 18),
                (mascot.ScanGlassTurn, RotateTransform.AngleProperty, 4),
                (mascot.ScanEyesLook, TranslateTransform.XProperty, 6),
            })
            {
                var sweep = keys.Single(k => ReferenceEquals(Storyboard.GetTarget(k), target) && Storyboard.GetTargetProperty(k).PathParameters.Contains(property));
                Assert.Equal(-size, sweep.KeyFrames[0].Value);
                Assert.Equal(size, sweep.KeyFrames.Cast<DoubleKeyFrame>().Max(f => f.Value));
                Assert.Equal(sweep.KeyFrames[0].Value, sweep.KeyFrames[sweep.KeyFrames.Count - 1].Value);
            }
            // A click while it scans does nothing.
            mascot.Poke();
            Assert.Equal(MascotAction.None, mascot.Brain.Action);
            // Light scan, also in the middle of a scan: a slower round and a smaller sweep, the one round replaced.
            mascot.LightScan = true;
            Assert.Equal(HelperCharacter.ScanLoopLight, ScanRound(mascot).Value, 3);
            Assert.Equal(3, GlassTurn(mascot), 3);
            mascot.LightScan = false;
            Assert.Equal(HelperCharacter.ScanLoop, ScanRound(mascot).Value, 3);
            // Minimized or hidden: nothing runs and nothing is scheduled; shown again, it scans on.
            mascot.Paused = true;
            Assert.Empty(mascot.Running);
            Assert.False(mascot.Timer.IsEnabled);
            mascot.Paused = false;
            Assert.Equal(HelperCharacter.ScanLoop, ScanRound(mascot).Value, 3);
            // High contrast: still (the window hides it as well).
            mascot.HighContrast = true;
            Assert.Empty(mascot.Running);
            mascot.HighContrast = false;
            // The scan ends with its results: the scanning round stops and the happy bounce plays once.
            mascot.Mood = HelperMood.Done;
            Assert.Null(ScanRound(mascot));
            Assert.Equal(MascotAction.Bounce, mascot.Brain.Action);
            mascot.AnimationsEnabled = false;
        });
    }

    [Fact]
    public void Without_Windows_animations_scanning_is_a_still_pose_with_one_bit_on_its_way_in()
    {
        MainWindowPagesTests.OnSta(() =>
        {
            var mascot = new HelperCharacter(new Random(7)) { AnimationsEnabled = false, Mood = HelperMood.Scanning };
            Assert.False(mascot.IsAnimating);
            Assert.Empty(mascot.Running);
            Assert.All(mascot.PoseParts, p => Assert.Equal(Visibility.Visible, p.Visibility));
            var gear = mascot.PoseParts.OfType<Canvas>().Single(c => c.Children.OfType<System.Windows.Shapes.Ellipse>().Any() || c.Children.OfType<Canvas>().Any());
            var bits = gear.Children.OfType<System.Windows.Shapes.Rectangle>().Where(r => r.Width == 9).ToList();
            Assert.Equal(new[] { 0.0, 1.0 }, bits.Select(b => b.Opacity).OrderBy(o => o));
            var glass = (TransformGroup)gear.Children.OfType<Canvas>().Single().RenderTransform;
            Assert.Equal(HelperCharacter.ScanStillAngle, ((RotateTransform)glass.Children[0]).Angle);
            Assert.Equal(HelperCharacter.ScanStillSweep, ((TranslateTransform)glass.Children[1]).X);
            // The same still pose on a light scan; a click shows no still pose of its own while it scans.
            mascot.LightScan = true;
            Assert.Empty(mascot.Running);
            mascot.Poke();
            Assert.False(mascot.StillPoseShown);
        });
    }

    [Fact]
    public void The_mascot_scans_while_Analyze_disk_space_scans_and_is_happy_when_the_scan_is_done()
    {
        MainWindowPagesTests.OnSta(() =>
        {
            var window = MainWindowPagesTests.NewWindow();
            window.WindowsAnimations = false;
            window.WindowShownOverride = true;
            MainWindowPagesTests.Invoke(window, "ApplyHealth", new Protocol.StatusInfo(), false, CompactLayoutTests.Health(), new DsregInfo(), false);
            var mascot = MainWindowPagesTests.Get<HelperCharacter>(window, "Mascot");
            void OpenDisk() => MainWindowPagesTests.Call(window, "OnAnalyzeDisk", MainWindowPagesTests.Get<Button>(window, "AnalyzeDiskButton"), new RoutedEventArgs());
            OpenDisk();
            var view = (DiskAnalyzerView)MainWindowPagesTests.Get<ContentControl>(window, "DiskPage").Content;
            var light = (CheckBox)view.FindName("LightScanBox");
            light.IsChecked = false;
            // The view's own state as a scan sets it (the scan itself is tested with the view), and the one event it raises.
            const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
            void Scan(bool running, bool endedWell = false)
            {
                typeof(DiskAnalyzerView).GetField("_scanCancel", Private).SetValue(view, running ? new System.Threading.CancellationTokenSource() : null);
                typeof(DiskAnalyzerView).GetProperty(nameof(DiskAnalyzerView.ScanEndedWell), BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public).SetValue(view, endedWell);
                var handler = (EventHandler)typeof(DiskAnalyzerView).GetField(nameof(DiskAnalyzerView.ScanStateChanged), Private).GetValue(view);
                typeof(DiskAnalyzerView).GetMethod("Raise", Private).Invoke(view, new object[] { handler });
            }
            try
            {
                Assert.NotEqual(HelperMood.Scanning, mascot.Mood);
                Scan(running: true);
                Assert.Equal(HelperMood.Scanning, mascot.Mood);
                Assert.False(mascot.LightScan);
                // Light scan in the middle of the scan: the slower round.
                light.IsChecked = true;
                Assert.True(mascot.LightScan);
                Assert.Equal(HelperMood.Scanning, mascot.Mood);
                light.IsChecked = false;
                Assert.False(mascot.LightScan);
                // Another run of the window outranks the scan: working.
                MainWindowPagesTests.SetField(window, "_busy", true);
                MainWindowPagesTests.Call(window, "ApplyHelpers");
                Assert.Equal(HelperMood.Working, mascot.Mood);
                MainWindowPagesTests.SetField(window, "_busy", false);
                MainWindowPagesTests.Call(window, "ApplyHelpers");
                Assert.Equal(HelperMood.Scanning, mascot.Mood);
                // On another page the mascot follows that page; back on the disk page it scans again.
                MainWindowPagesTests.Call(window, "ShowPage", MainWindowPagesTests.PageValue("Problems"), false);
                Assert.Equal(HelperMood.Idle, mascot.Mood);
                OpenDisk();
                Assert.Equal(HelperMood.Scanning, mascot.Mood);
                // The scan ends with its results: the happy bounce for a moment, then the page's own mood.
                Scan(running: false, endedWell: true);
                Assert.Equal(HelperMood.Done, mascot.Mood);
                // Switching Light scan after the scan does not start the bounce again.
                MainWindowPagesTests.SetField(window, "_scanDoneUntilUtc", DateTime.MinValue);
                light.IsChecked = true;
                light.IsChecked = false;
                Assert.Equal(HelperMood.Idle, mascot.Mood);
                // Stopped or failed: back to the page's own mood, no bounce.
                Scan(running: true);
                Assert.Equal(HelperMood.Scanning, mascot.Mood);
                Scan(running: false, endedWell: false);
                Assert.Equal(HelperMood.Idle, mascot.Mood);
                // A scan that ends while another page shows: no bounce there, and none on coming back.
                Scan(running: true);
                MainWindowPagesTests.Call(window, "ShowPage", MainWindowPagesTests.PageValue("Problems"), false);
                Scan(running: false, endedWell: true);
                Assert.Equal(HelperMood.Idle, mascot.Mood);
                OpenDisk();
                Assert.Equal(HelperMood.Idle, mascot.Mood);
                // Leaving the page during the bounce ends it; coming back does not play it again.
                Scan(running: true);
                Scan(running: false, endedWell: true);
                Assert.Equal(HelperMood.Done, mascot.Mood);
                MainWindowPagesTests.Call(window, "ShowPage", MainWindowPagesTests.PageValue("Problems"), false);
                OpenDisk();
                Assert.Equal(HelperMood.Idle, mascot.Mood);
            }
            finally
            {
                typeof(DiskAnalyzerView).GetField("_scanCancel", Private).SetValue(view, null);
                light.IsChecked = false;
            }
        });
    }

    [Fact]
    public void A_key_or_a_mouse_move_in_the_window_wakes_the_waiting_mascot()
    {
        MainWindowPagesTests.OnSta(() =>
        {
            var window = MainWindowPagesTests.NewWindow();
            window.WindowsAnimations = true;
            window.WindowShownOverride = true;
            MainWindowPagesTests.Invoke(window, "ApplyHealth", new Protocol.StatusInfo(), false, CompactLayoutTests.Health(), new DsregInfo(), false);
            MainWindowPagesTests.Call(window, "ShowPage", MainWindowPagesTests.PageValue("Problems"), false);
            MainWindowPagesTests.Call(window, "ApplyHelpers");
            var mascot = MainWindowPagesTests.Get<HelperCharacter>(window, "Mascot");
            try
            {
                Assert.Equal(HelperMood.Idle, mascot.Mood);
                Assert.True(mascot.IsAnimating);
                foreach (var input in new Action[]
                {
                    () => MainWindowPagesTests.Press(window, System.Windows.Input.Key.LeftShift),
                    () => window.RaiseEvent(new System.Windows.Input.MouseEventArgs(System.Windows.Input.Mouse.PrimaryDevice, 0) { RoutedEvent = System.Windows.Input.Mouse.PreviewMouseMoveEvent }),
                })
                {
                    mascot.Tick(DateTime.UtcNow + MascotBrain.BoredAfter + TimeSpan.FromSeconds(10));
                    Assert.Equal(MascotIdleStage.Bored, mascot.Brain.Stage);
                    input();
                    Assert.Equal(MascotIdleStage.Awake, mascot.Brain.Stage);
                    Assert.Equal(1, mascot.LidsScale);
                }
                // A move to the same place (WPF raises one after a layout change) is no input.
                mascot.Tick(DateTime.UtcNow + MascotBrain.BoredAfter + TimeSpan.FromSeconds(10));
                window.RaiseEvent(new System.Windows.Input.MouseEventArgs(System.Windows.Input.Mouse.PrimaryDevice, 0) { RoutedEvent = System.Windows.Input.Mouse.PreviewMouseMoveEvent });
                Assert.Equal(MascotIdleStage.Bored, mascot.Brain.Stage);
            }
            finally
            {
                window.WindowsAnimations = false;
                MainWindowPagesTests.Call(window, "ApplyHelpers");
            }
        });
    }

    // --- One layout at every size -----------------------------------------------------------------

    private static Rect Box(FrameworkElement element, FrameworkElement root)
        => element.TransformToAncestor(root).TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight));

    /// <summary>The views of the three tabs (and For IT support's list and detail, and a problem path).</summary>
    private static (string Label, Action Go)[] Views(MainWindow window) => new (string, Action)[]
    {
        ("Home", () => MainWindowPagesTests.Call(window, "ShowPage", MainWindowPagesTests.PageValue("Home"), false)),
        ("Choose a problem", () => MainWindowPagesTests.Call(window, "ShowPage", MainWindowPagesTests.PageValue("Problems"), false)),
        ("a problem path", () => MainWindowPagesTests.Call(window, "ShowProblem", Problem.CantSignIn, false)),
        ("the app path", () => MainWindowPagesTests.Call(window, "ShowPage", MainWindowPagesTests.PageValue("Apps"), false)),
        ("For IT support", () => MainWindowPagesTests.Call(window, "OnNavIt", window, new RoutedEventArgs())),
        ("For IT support, a group", () => MainWindowPagesTests.Call(window, "OnCategoryTile", MainWindowPagesTests.Get<Button>(window, "SignInTile"), new RoutedEventArgs())),
        ("For IT support, a tool", () => MainWindowPagesTests.Call(window, "OpenTool", ToolCatalog.ByButton("TeamsCacheButton"), true)),
    };

    [Theory]
    [InlineData(540)]
    [InlineData(900)]
    // The widest page area that is still one column (the wide layout starts at WideLayout.EnterWidth).
    [InlineData(1250)]
    public void Every_tab_has_one_centered_column_the_tabs_on_top_and_the_mascot_at_the_same_place(double width)
    {
        MainWindowPagesTests.OnSta(() =>
        {
            var window = MainWindowPagesTests.NewWindow();
            window.WindowShownOverride = true;
            MainWindowPagesTests.Invoke(window, "ApplyHealth", new Protocol.StatusInfo(), false, CompactLayoutTests.Health(warn: HealthChecks.Clock), new DsregInfo(), false);
            var outcome = MainWindowPagesTests.Diagnosis("diag0001", DateTime.UtcNow.AddMinutes(-1), "RETRY-HELPS", DateTime.UtcNow.AddHours(-1), "0x80070643");
            MainWindowPagesTests.Call(window, "SetDiagnosis", AppDecisions.From(outcome, DateTime.UtcNow), outcome);
            var root = (FrameworkElement)window.Content;
            var mascot = MainWindowPagesTests.Get<HelperCharacter>(window, "Mascot");
            var column = MainWindowPagesTests.Get<Grid>(window, "ContentGrid");
            var tabs = MainWindowPagesTests.Get<StackPanel>(window, "NavBar");
            var scroll = MainWindowPagesTests.Get<ScrollViewer>(window, "MainScroll");
            Rect? first = null;
            foreach (var (label, go) in Views(window))
            {
                go();
                CompactLayoutTests.Fit(window, width, 800);
                var where = width + " px, " + label;
                // The tabs in one row above the page, at every width.
                Assert.Equal(Orientation.Horizontal, tabs.Orientation);
                Assert.True(Box(tabs, root).Bottom <= Box(scroll, root).Top + 0.5, where + ": the tabs are not above the page");
                var home = Box(MainWindowPagesTests.Get<Button>(window, "HomeNav"), root);
                var it = Box(MainWindowPagesTests.Get<Button>(window, "ItNav"), root);
                Assert.True(Math.Abs(home.Top - it.Top) < 0.5 && it.Left > home.Left, where + ": the tabs are not in one row with For IT support last");
                // One column of at most 900, centered: equal room on both sides of a wide window.
                var box = Box(column, scroll);
                Assert.True(box.Width <= 900.5, where + ": the column is " + box.Width + " wide");
                Assert.True(Math.Abs(box.Left - (scroll.ViewportWidth - box.Right)) <= 1, where + ": the column is not centered");
                // No page shows two panes side by side: the parts of For IT support and the app path stack.
                foreach (var (a, b) in new[] { ("ToolListPanel", "ToolDetail"), ("CategoryTiles", "ToolDetail"), ("AppsListPanel", "AppDetail") })
                {
                    var one = (FrameworkElement)window.FindName(a);
                    var two = (FrameworkElement)window.FindName(b);
                    if (one.AllShown() && two.AllShown()) { Assert.True(Box(two, root).Top >= Box(one, root).Bottom - 0.5, where + ": " + a + " and " + b + " are side by side"); }
                }
                // The mascot: the same box (place and size) on every page, at the top right of the column.
                var m = Box(mascot, root);
                Assert.Equal(HelperRules.Size, m.Width, 1);
                Assert.True(Math.Abs(Box(column, root).Right - 24 - m.Right) <= 1, where + ": the mascot is not at the right of the column");
                first ??= m;
                Assert.True(Math.Abs(first.Value.X - m.X) <= 0.5 && Math.Abs(first.Value.Y - m.Y) <= 0.5, where + ": the mascot moved from " + first + " to " + m);
            }
        });
    }

    [Fact]
    public void On_a_wide_window_the_pages_without_a_list_beside_a_detail_keep_one_centered_column_of_900_and_one_mascot_place()
    {
        MainWindowPagesTests.OnSta(() =>
        {
            var window = MainWindowPagesTests.NewWindow();
            window.WindowShownOverride = true;
            MainWindowPagesTests.Invoke(window, "ApplyHealth", new Protocol.StatusInfo(), false, CompactLayoutTests.Health(warn: HealthChecks.Clock), new DsregInfo(), false);
            var root = (FrameworkElement)window.Content;
            var mascot = MainWindowPagesTests.Get<HelperCharacter>(window, "Mascot");
            var column = MainWindowPagesTests.Get<Grid>(window, "ContentGrid");
            var scroll = MainWindowPagesTests.Get<ScrollViewer>(window, "MainScroll");
            Rect? first = null;
            foreach (var (label, page) in new[] { ("Choose a problem", "Problems"), ("a problem path", "Problem"), ("My problem is not listed", "NotListed"), ("the window list", "Windows"), ("the network adapters", "Ip") })
            {
                if (page == "Problem") { MainWindowPagesTests.Call(window, "ShowProblem", Problem.CantSignIn, false); }
                else { MainWindowPagesTests.Call(window, "ShowPage", MainWindowPagesTests.PageValue(page), false); }
                CompactLayoutTests.Fit(window, 1700, 800);
                Assert.True(window.WideShown, label);
                var box = Box(column, scroll);
                Assert.True(box.Width <= 900.5, label + ": the column is " + box.Width + " wide");
                Assert.True(Math.Abs(box.Left - (scroll.ViewportWidth - box.Right)) <= 1, label + ": the column is not centered");
                // The tabs and the footer keep their readable width too.
                Assert.True(MainWindowPagesTests.Get<Grid>(window, "TabsGrid").ActualWidth <= 900.5, label + ": the tabs");
                Assert.True(MainWindowPagesTests.Get<Grid>(window, "FooterGrid").ActualWidth <= 900.5, label + ": the footer");
                var m = Box(mascot, root);
                Assert.True(Math.Abs(Box(column, root).Right - 24 - m.Right) <= 1, label + ": the mascot is not at the right of the column");
                first ??= m;
                Assert.True(Math.Abs(first.Value.X - m.X) <= 0.5 && Math.Abs(first.Value.Y - m.Y) <= 0.5, label + ": the mascot moved from " + first + " to " + m);
            }
        });
    }

    [Fact]
    public void Every_page_fits_the_compact_size_at_100_125_and_150_percent()
    {
        MainWindowPagesTests.OnSta(() =>
        {
            var window = MainWindowPagesTests.NewWindow();
            MainWindowPagesTests.Invoke(window, "ApplyHealth", new Protocol.StatusInfo { SupportText = "Contoso IT Service Desk - ext. 5555", SupportUrl = "https://support.contoso.example/" }, false,
                CompactLayoutTests.Health(warn: HealthChecks.ImeCheckIn), new DsregInfo(), false);
            foreach (var (label, go) in Views(window).Where(v => v.Label != "the app path"))
            {
                go();
                CompactLayoutTests.AssertFits(window, label);
            }
        });
    }

    // --- A calmer app -----------------------------------------------------------------------------

    /// <summary>The buttons a page shows, by kind: dark (filled), plain (outlined) and links.</summary>
    internal static (int Dark, int Plain, int Link, List<string> Names) CountButtons(MainWindow window)
    {
        var dark = new List<Color>();
        foreach (var key in new[] { "AccentBackground", "DangerBackground" })
        {
            if (window.TryFindResource(key) is SolidColorBrush brush) { dark.Add(brush.Color); }
        }
        var link = window.TryFindResource("LinkButton") as Style;
        int d = 0, p = 0, l = 0;
        var names = new List<string>();
        foreach (var button in Shown<Button>((FrameworkElement)window.Content))
        {
            var isLink = false;
            for (var style = button.Style; style != null; style = style.BasedOn) { isLink |= ReferenceEquals(style, link); }
            string kind;
            if (isLink) { l++; kind = "link"; }
            else if (button.Background is SolidColorBrush fill && dark.Contains(fill.Color)) { d++; kind = "dark"; }
            else { p++; kind = "plain"; }
            var name = AutomationProperties.GetName(button);
            names.Add(kind + ": " + (string.IsNullOrEmpty(name) ? button.Content?.ToString() ?? button.Name : name));
        }
        return (d, p, l, names);
    }

    /// <summary>The elements of a type whose every ancestor is shown.</summary>
    internal static IEnumerable<T> Shown<T>(DependencyObject root) where T : UIElement
    {
        var stack = new Stack<DependencyObject>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var current = stack.Pop();
            if (current is UIElement ui && ui.Visibility != Visibility.Visible) { continue; }
            if (current is T match) { yield return match; }
            for (var i = VisualTreeHelper.GetChildrenCount(current) - 1; i >= 0; i--) { stack.Push(VisualTreeHelper.GetChild(current, i)); }
        }
    }

    /// <summary>The pages of the window in their usual states, each laid out at the compact size.</summary>
    internal static IEnumerable<(string Page, Action Go)> Pages(MainWindow window) => new (string, Action)[]
    {
        ("Home, one finding", () =>
        {
            MainWindowPagesTests.Invoke(window, "ApplyHealth", new Protocol.StatusInfo(), false, CompactLayoutTests.Health(warn: HealthChecks.ImeCheckIn), new DsregInfo(), false);
            MainWindowPagesTests.Call(window, "ShowPage", MainWindowPagesTests.PageValue("Home"), false);
        }),
        ("Home, all OK", () =>
        {
            MainWindowPagesTests.Invoke(window, "ApplyHealth", new Protocol.StatusInfo(), false, CompactLayoutTests.Health(), new DsregInfo(), false);
            MainWindowPagesTests.Call(window, "ShowPage", MainWindowPagesTests.PageValue("Home"), false);
        }),
        ("Choose a problem", () => MainWindowPagesTests.Call(window, "ShowPage", MainWindowPagesTests.PageValue("Problems"), false)),
        ("Sign-in path", () => MainWindowPagesTests.Call(window, "ShowProblem", Problem.CantSignIn, false)),
        ("App path", () => MainWindowPagesTests.Call(window, "ShowPage", MainWindowPagesTests.PageValue("Apps"), false)),
        ("For IT tiles", () => MainWindowPagesTests.Call(window, "ShowPage", MainWindowPagesTests.PageValue("It"), false)),
        ("For IT list", () => MainWindowPagesTests.Call(window, "OnCategoryTile", MainWindowPagesTests.Get<Button>(window, "SignInTile"), new RoutedEventArgs())),
        ("For IT detail", () => MainWindowPagesTests.Call(window, "OpenTool", ToolCatalog.ByButton("TeamsCacheButton"), true)),
    };

    [Fact]
    public void Every_page_has_at_most_one_dark_button()
    {
        MainWindowPagesTests.OnSta(() =>
        {
            var window = MainWindowPagesTests.NewWindow();
            foreach (var (page, go) in Pages(window))
            {
                go();
                CompactLayoutTests.Fit(window, WindowLayout.DefaultClientWidth, WindowLayout.CompactClientHeight);
                var (dark, plain, link, names) = CountButtons(window);
                _output.WriteLine("{0}: {1} buttons ({2} dark, {3} plain, {4} links): {5}", page, dark + plain + link, dark, plain, link, string.Join("; ", names));
                Assert.True(dark <= 1, page + ": " + dark + " dark buttons: " + string.Join("; ", names.Where(n => n.StartsWith("dark", StringComparison.Ordinal))));
            }
        });
    }

    [Theory]
    [InlineData(HealthChecks.ImeService, true)]
    [InlineData(HealthChecks.ImeCheckIn, false)]
    [InlineData(HealthChecks.Enrollment, true)]
    [InlineData(HealthChecks.LastSync, false)]
    [InlineData(HealthChecks.MdmCertificate, true)]
    [InlineData(HealthChecks.Prt, true)]
    [InlineData(HealthChecks.EntraJoined, false)]
    [InlineData(HealthChecks.WindowsHello, false)]
    [InlineData(HealthChecks.Connectivity, true)]
    [InlineData(HealthChecks.Profiles, true)]
    [InlineData(HealthChecks.FreeSpace, false)]
    [InlineData(HealthChecks.PendingRestart, false)]
    [InlineData(HealthChecks.Clock, true)]
    [InlineData(HealthChecks.Defender, false)]
    [InlineData(null, false)]
    public void Homes_first_screen_has_no_technical_words(string check, bool fail)
    {
        MainWindowPagesTests.OnSta(() =>
        {
            var window = MainWindowPagesTests.NewWindow();
            var health = CompactLayoutTests.Health(warn: fail ? null : check, fail: fail ? check : null);
            MainWindowPagesTests.Invoke(window, "ApplyHealth", new Protocol.StatusInfo(), false, health, new DsregInfo(), false);
            AssertPlainHome(window, check ?? "all OK");
        });
    }

    [Fact]
    public void Homes_first_screen_has_no_technical_words_for_an_app_or_without_the_service()
    {
        MainWindowPagesTests.OnSta(() =>
        {
            var window = MainWindowPagesTests.NewWindow();
            var now = DateTime.UtcNow;
            foreach (var verdict in new[] { "RETRY-HELPS", "PACKAGING", "UNKNOWN", "DEPENDENCY", "RESTART-FIRST" })
            {
                var outcome = MainWindowPagesTests.Diagnosis("diag0002", now.AddMinutes(-1), verdict, now.AddHours(-1), "0x80070643");
                MainWindowPagesTests.Call(window, "SetDiagnosis", AppDecisions.From(outcome, now), outcome);
                MainWindowPagesTests.Call(window, "ShowPage", MainWindowPagesTests.PageValue("Home"), false);
                AssertPlainHome(window, verdict);
            }
            MainWindowPagesTests.Invoke(window, "ApplyHealth", null, true, CompactLayoutTests.Health(), new DsregInfo(), false);
            AssertPlainHome(window, "no service");
        });
    }

    /// <summary>Every text Home shows at the compact size before Show all (its first screen) is free of technical words.</summary>
    private static void AssertPlainHome(MainWindow window, string what)
    {
        CompactLayoutTests.Fit(window, WindowLayout.DefaultClientWidth, WindowLayout.CompactClientHeight);
        var home = MainWindowPagesTests.Get<FrameworkElement>(window, "HomePage");
        Assert.Equal(Visibility.Collapsed, MainWindowPagesTests.Get<ItemsControl>(window, "HealthList").Visibility);
        var texts = Shown<TextBlock>(home).Select(t => t.Text).Concat(Shown<AccessText>(home).Select(t => t.Text)).Where(t => !string.IsNullOrEmpty(t)).ToList();
        Assert.Contains(MainWindowPagesTests.Get<TextBlock>(window, "MainFindingTitle").Text, texts);
        var technical = texts.Where(HomeSummary.HasTechnicalWords).ToList();
        Assert.True(technical.Count == 0, what + ": " + string.Join(" | ", technical));
    }

    [Fact]
    public void The_technical_word_check_finds_whole_words_only()
    {
        Assert.True(HomeSummary.HasTechnicalWords("App installer (IME): Problem"));
        Assert.True(HomeSummary.HasTechnicalWords("Intune connection"));
        Assert.True(HomeSummary.HasTechnicalWords("error 0x80070643"));
        Assert.False(HomeSummary.HasTechnicalWords("Your PC needs a restart"));
        Assert.False(HomeSummary.HasTechnicalWords("TIME and PRINTER"));
        Assert.Equal(HomeSummary.CleanTitle, HomeSummary.Build(HealthView.Rows(CompactLayoutTests.Health()), null, false).Title);
    }

    [Fact]
    public void Home_shows_the_health_as_a_count_until_Show_all()
    {
        MainWindowPagesTests.OnSta(() =>
        {
            var window = MainWindowPagesTests.NewWindow();
            MainWindowPagesTests.Invoke(window, "ApplyHealth", new Protocol.StatusInfo(), false, CompactLayoutTests.Health(warn: HealthChecks.Clock, fail: HealthChecks.FreeSpace), new DsregInfo(), false);
            var list = MainWindowPagesTests.Get<ItemsControl>(window, "HealthList");
            var toggle = MainWindowPagesTests.Get<Button>(window, "HealthToggle");
            Assert.Equal(Visibility.Collapsed, list.Visibility);
            Assert.Equal("1 problem, 1 warning, 8 OK.", MainWindowPagesTests.Get<TextBlock>(window, "HealthVerdict").Text);
            Assert.Equal("Show all 10", toggle.Content);
            MainWindowPagesTests.Call(window, "OnHealthToggle", window, new RoutedEventArgs());
            Assert.Equal(Visibility.Visible, list.Visibility);
            Assert.Equal(10, list.Items.Count);
            // Show all opens the health view under Home's tab: Back instead of the link, the rest of Home hidden.
            Assert.Equal(Visibility.Collapsed, toggle.Visibility);
            Assert.Equal(Visibility.Visible, MainWindowPagesTests.Get<StackPanel>(window, "HealthViewHeader").Visibility);
            foreach (var part in new[] { "StatusCard", "StatusButtons", "HomeProblemsHeading", "HomeTiles", "HomePersonLine" })
            {
                Assert.Equal(Visibility.Collapsed, ((UIElement)window.FindName(part)).Visibility);
            }
            Assert.Equal("Back to Home", AutomationProperties.GetName(MainWindowPagesTests.Get<Button>(window, "HealthBackButton")));
            // The view's title says Device health; the card shows only its verdict there.
            Assert.Equal(Visibility.Collapsed, MainWindowPagesTests.Get<TextBlock>(window, "HealthCardTitle").Visibility);
            Assert.Equal("Selected", MainWindowPagesTests.Get<Button>(window, "HomeNav").Tag);
            // Back (and Alt+Left or Backspace) shows Home again, with the count.
            Assert.True((bool)MainWindowPagesTests.Invoke(window, "GoBack"));
            Assert.Equal(Visibility.Collapsed, list.Visibility);
            Assert.Equal(Visibility.Visible, toggle.Visibility);
            Assert.Equal(Visibility.Visible, MainWindowPagesTests.Get<System.Windows.Controls.Primitives.UniformGrid>(window, "HomeTiles").Visibility);
            Assert.Equal(Visibility.Collapsed, MainWindowPagesTests.Get<StackPanel>(window, "HealthViewHeader").Visibility);
            // The Home tab from the health view opens Home itself.
            MainWindowPagesTests.Call(window, "OnHealthToggle", window, new RoutedEventArgs());
            MainWindowPagesTests.Call(window, "OnNavHome", window, new RoutedEventArgs());
            Assert.Equal(Visibility.Visible, MainWindowPagesTests.Get<System.Windows.Controls.Primitives.UniformGrid>(window, "HomeTiles").Visibility);
        });
    }

    [Fact]
    public void A_path_shows_its_checks_first_then_at_most_three_tools_except_one_row_per_Office_app()
    {
        foreach (var path in ProblemPaths.All.Where(p => p.Problem != Problem.OfficeCloses))
        {
            Assert.True(path.Tools.Count <= ProblemPaths.MaxTools, path.Title + ": " + path.Tools.Count + " tools");
        }
        Assert.All(ProblemPaths.Office.Tools, b => Assert.NotNull(ToolCatalog.ByButton(b).Office));
        // The search still finds what the sign-in row's words found before (Sync clock, the connection check).
        Assert.Contains("SyncClockButton", ProblemPaths.Get(Problem.CantSignIn).SearchTools);
        Assert.Contains("ConnectivityButton", ProblemPaths.Get(Problem.CantSignIn).SearchTools);
        MainWindowPagesTests.OnSta(() =>
        {
            var window = MainWindowPagesTests.NewWindow();
            MainWindowPagesTests.Call(window, "ShowProblem", Problem.CantSignIn, false);
            var page = MainWindowPagesTests.Get<StackPanel>(window, "ProblemPage");
            var children = page.Children.Cast<FrameworkElement>().ToList();
            Assert.True(children.IndexOf(MainWindowPagesTests.Get<Border>(window, "ProblemChecksBox")) < children.IndexOf(MainWindowPagesTests.Get<ItemsControl>(window, "ProblemTools")));
            Assert.Equal(3, MainWindowPagesTests.Get<ItemsControl>(window, "ProblemTools").Items.Count);
        });
    }

    [Fact]
    public void Try_every_failed_app_again_is_one_line_with_Why_for_the_explanation()
    {
        MainWindowPagesTests.OnSta(() =>
        {
            var window = MainWindowPagesTests.NewWindow();
            MainWindowPagesTests.Call(window, "ShowPage", MainWindowPagesTests.PageValue("Apps"), false);
            var why = MainWindowPagesTests.Get<Button>(window, "RetryWhyLink");
            var caveat = MainWindowPagesTests.Get<TextBlock>(window, "RetryCaveatText");
            Assert.Equal(Visibility.Collapsed, caveat.Visibility);
            Assert.Equal(AppDecisions.RetryCaveat, caveat.Text);
            Assert.Equal("Why?", why.Content);
            MainWindowPagesTests.Call(window, "OnRetryWhy", why, new RoutedEventArgs());
            Assert.Equal(Visibility.Visible, caveat.Visibility);
            Assert.StartsWith("Hide why", AutomationProperties.GetName(why));
            MainWindowPagesTests.Call(window, "OnRetryWhy", why, new RoutedEventArgs());
            Assert.Equal(Visibility.Collapsed, caveat.Visibility);
            Assert.Equal("Why: Retry work apps and settings", AutomationProperties.GetName(why));
        });
    }

    [Fact]
    public void For_IT_support_is_the_last_tab_and_says_who_its_tools_are_for()
    {
        MainWindowPagesTests.OnSta(() =>
        {
            var window = MainWindowPagesTests.NewWindow();
            var tabs = MainWindowPagesTests.Get<StackPanel>(window, "NavBar").Children.Cast<Button>().ToList();
            Assert.Equal("ItNav", tabs.Last().Name);
            Assert.Equal("For IT support", AutomationProperties.GetName(tabs.Last()));
            Assert.Equal(ToolCatalog.ItIntro, MainWindowPagesTests.Get<TextBlock>(window, "ItIntro").Text);
            // A tool's detail opens in place with Back, at every size.
            MainWindowPagesTests.Call(window, "OpenTool", ToolCatalog.ByButton("TeamsCacheButton"), true);
            Assert.Equal(Visibility.Visible, MainWindowPagesTests.Get<DockPanel>(window, "ItBackBar").Visibility);
            Assert.Equal("Back to Microsoft 365", AutomationProperties.GetName(MainWindowPagesTests.Get<Button>(window, "ItBackButton")));
            Assert.Equal("For IT support · Microsoft 365", MainWindowPagesTests.Get<TextBlock>(window, "ToolDetailGroup").Text);
            // Opened from a problem page, the detail says which problem suggested it instead of the intro.
            MainWindowPagesTests.Call(window, "ShowProblem", Problem.CantSignIn, false);
            var row = ((System.Collections.Generic.IEnumerable<ToolRowView>)MainWindowPagesTests.Get<ItemsControl>(window, "ProblemTools").ItemsSource).First();
            MainWindowPagesTests.Call(window, "OnToolRow", new Button { DataContext = row }, new RoutedEventArgs());
            Assert.Equal("Suggested for: " + ProblemPaths.Get(Problem.CantSignIn).Title + ".", MainWindowPagesTests.Get<TextBlock>(window, "ItIntro").Text);
            // Back to the list: the intro again.
            MainWindowPagesTests.Call(window, "ItBack");
            Assert.Equal(ToolCatalog.ItIntro, MainWindowPagesTests.Get<TextBlock>(window, "ItIntro").Text);
        });
    }

    [Fact]
    public void Only_the_tools_no_problem_page_offers_say_to_use_them_when_IT_support_asks()
    {
        Assert.Equal(new[] { "ClearCacheButton", "LogsButton", "FullResetButton", "PortalButton", "CheckDefenderButton", "BackupKeyButton", "RepairWuButton" },
            ToolCatalog.All.Where(ToolCatalog.ForItOnly).Select(t => t.Button));
        Assert.EndsWith(ToolCatalog.ItOnlyNote, ToolCatalog.ByButton("FullResetButton").Line);
        Assert.DoesNotContain("IT support asks", ToolCatalog.ByButton("TeamsCacheButton").Line);
    }

    // --- One visual language ----------------------------------------------------------------------

    private static string Source(params string[] parts)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "EndpointToolbelt.slnx"))) { dir = dir.Parent; }
        return File.ReadAllText(Path.Combine(new[] { dir.FullName, "src", "EndpointToolbelt.App", "Ui" }.Concat(parts).ToArray()));
    }

    [Fact]
    public void Every_tool_rows_button_label_fits_the_one_fixed_button_column()
    {
        MainWindowPagesTests.OnSta(() =>
        {
            MainWindowPagesTests.NewWindow();
            var app = Application.Current;
            var column = (GridLength)app.FindResource("ToolRunColumnWidth");
            Assert.True(column.IsAbsolute);
            // The column holds the button and its 8 left margin.
            var room = column.Value - 8;
            foreach (var tool in ToolCatalog.All)
            {
                foreach (var key in new[] { "RunButton", "DangerRunButton" })
                {
                    var button = new Button { Style = (Style)app.FindResource(key), Content = tool.ButtonText, FontFamily = new FontFamily("Segoe UI"), FontSize = 13 };
                    button.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                    _output.WriteLine(tool.ButtonText + ": " + button.DesiredSize.Width.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture));
                    Assert.True(button.DesiredSize.Width <= room, tool.ButtonText + " is " + button.DesiredSize.Width + " wide, the column holds " + room);
                }
            }
        });
    }

    [Fact]
    public void The_shared_values_live_in_the_theme_not_per_page()
    {
        var window = Source("MainWindow.xaml");
        // No corner radius or title size of its own on any page: the theme's values.
        Assert.DoesNotMatch(new Regex("CornerRadius=\"[0-9]", RegexOptions.None, TimeSpan.FromSeconds(1)), window);
        Assert.DoesNotMatch(new Regex("FontSize=\"1[5-9]\"", RegexOptions.None, TimeSpan.FromSeconds(1)), window);
        var styles = Source("Themes", "Styles.xaml");
        Assert.DoesNotContain("x:Key=\"DangerButton\"", styles);
        // Every link to a web page (the support link) looks like the link buttons: underlined only while pointed at.
        Assert.Equal(Regex.Matches(window, "<Hyperlink ").Count, Regex.Matches(window, "<Hyperlink [^>]*Style=\"{StaticResource QuietHyperlink}\"").Count);
        // Home's rows are the same card, only lower (a sized TileButton).
        Assert.Matches(new Regex("x:Key=\"HomeTileButton\"[^>]*BasedOn=\"\\{StaticResource TileButton\\}\"", RegexOptions.None, TimeSpan.FromSeconds(1)), styles);
        // One primary, one secondary and one link style; the rest only size or outline them.
        foreach (var key in new[] { "PrimaryRunButton", "DangerPrimaryRunButton" }) { Assert.Matches(new Regex("x:Key=\"" + key + "\"[^>]*BasedOn=\"\\{StaticResource (PrimaryButton|PrimaryRunButton)\\}\"", RegexOptions.None, TimeSpan.FromSeconds(1)), styles); }
        foreach (var key in new[] { "DangerOutlineButton", "ChoiceButton", "CompactButton", "RunButton" }) { Assert.Matches(new Regex("x:Key=\"" + key + "\"[^>]*BasedOn=\"\\{StaticResource SecondaryButton\\}\"", RegexOptions.None, TimeSpan.FromSeconds(1)), styles); }
        MainWindowPagesTests.OnSta(() =>
        {
            MainWindowPagesTests.NewWindow();
            var app = Application.Current;
            Assert.Equal(900, (double)app.FindResource("ContentMaxWidth"));
            Assert.Equal(HelperRules.Size, (double)app.FindResource("MascotSize"));
            Assert.Equal(new[] { 4.0, 8, 12, 16, 24 }, new[] { "SpaceXS", "SpaceS", "SpaceM", "SpaceL", "SpaceXL" }.Select(k => (double)app.FindResource(k)));
            Assert.Equal(new Thickness(0, 0, (double)app.FindResource("MascotSize") + (double)app.FindResource("SpaceM"), 0), (Thickness)app.FindResource("BesideMascot"));
            Assert.Equal(app.FindResource("CardRadius"), ((Style)app.FindResource("Card")).Setters.OfType<Setter>().Single(s => s.Property == Border.CornerRadiusProperty).Value);
        });
    }

    [Fact]
    public void Every_check_box_takes_the_themes_text_colour()
    {
        // WPF's own check box style sets the system text colour: without a theme brush the label is dark
        // grey on the dark theme's background.
        var folder = Path.Combine(EngineHarness.RepositoryRoot(), "src", "EndpointToolbelt.App");
        var boxes = Directory.GetFiles(folder, "*.xaml", SearchOption.AllDirectories)
            .SelectMany(file => Regex.Matches(File.ReadAllText(file), @"<CheckBox\b[^>]*>").Cast<Match>().Select(m => (file, tag: m.Value)))
            .ToList();
        Assert.NotEmpty(boxes);
        Assert.All(boxes, b => Assert.Matches(@"Foreground=""\{DynamicResource \w+\}""", b.tag));
    }
}

internal static class VisibilityExtensions
{
    /// <summary>The element and every ancestor are Visible (a window that is never shown has IsVisible false).</summary>
    public static bool AllShown(this FrameworkElement element)
    {
        for (DependencyObject current = element; current != null; current = VisualTreeHelper.GetParent(current))
        {
            if (current is UIElement ui && ui.Visibility != Visibility.Visible) { return false; }
        }
        return true;
    }
}

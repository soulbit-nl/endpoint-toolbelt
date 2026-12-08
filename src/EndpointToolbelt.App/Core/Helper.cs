using System;
using System.Collections.Generic;

namespace EndpointToolbelt.App.Core;

/// <summary>The helper character's pose. Each is a distinct pose; none carries information alone.</summary>
public enum HelperMood
{
    /// <summary>Resting: eyes ahead, the bit above its head.</summary>
    Idle,

    /// <summary>A check or action runs: eyes up and left, three small squares pulse one after another.</summary>
    Working,

    /// <summary>It finished: happy eyes, the bit pops in with a check mark (with a short happy bounce).</summary>
    Done,

    /// <summary>Something needs attention: one raised eyebrow, the bit with a question mark.</summary>
    Attention,

    /// <summary>The service cannot be reached, or a run failed: eyes low, the bit on the ground.</summary>
    Error,

    /// <summary>
    /// A disk scan runs: a magnifying glass sweeps over a drive at its feet, the eyes follow it and
    /// small bits fly into the lens (slower and smaller while the scan goes easy on the PC).
    /// </summary>
    Scanning,
}

/// <summary>
/// One small movement of the mascot, at most one at a time: an idle action (a look to the left
/// or right, a small wave of its bit, a tilt), a sign that it waits while nobody uses the app, the
/// happy bounce when something ended well, or one of its answers to a click.
/// </summary>
public enum MascotAction
{
    None,
    LookLeft,
    LookRight,
    Wave,
    Tilt,
    Bounce,

    /// <summary>A small double hop in place (idle).</summary>
    Hop,

    /// <summary>The bit above the head jumps up and lands again (idle).</summary>
    BitHop,

    /// <summary>The eyes turn into happy arcs for a moment (idle).</summary>
    Smile,

    /// <summary>The whole body squashes, jumps stretched and squashes again as it lands (idle).</summary>
    SquashJump,

    /// <summary>Impatient: the bit taps on its head three times while the eyes look up at it.</summary>
    Tap,

    /// <summary>Impatient: it looks down at its wrist, as if at a watch, with a small tilt.</summary>
    CheckWatch,

    /// <summary>Bored: the eyes close, the mouth opens wide and the body stretches a little.</summary>
    Yawn,

    /// <summary>Bored: the eyes close and a small "z" floats up and fades.</summary>
    Doze,

    /// <summary>A click: a hop with happy eyes.</summary>
    HappyHop,

    /// <summary>A click: it turns around once, with a small hop.</summary>
    Spin,

    /// <summary>A click: one eye closes for a moment, the head tilted.</summary>
    Wink,

    /// <summary>A click: the bit bounces on its head, twice, and settles.</summary>
    BitBounce,

    /// <summary>A click: a happy squash and stretch in place, with happy eyes.</summary>
    Stretch,

    /// <summary>A click: the eyes look to one side, then to the other, and back.</summary>
    LookAround,

    /// <summary>A click: a small heart rises beside its head and fades.</summary>
    Heart,

    /// <summary>A click: the eyes squeeze, the head jerks forward and the bit jumps.</summary>
    Sneeze,

    /// <summary>A click: the eyes nod twice.</summary>
    Nod,

    /// <summary>A click: it juggles its bit from one side to the other, the eyes following it.</summary>
    Juggle,

    /// <summary>A click while something is wrong: a puzzled tilt, no hop and no happy eyes.</summary>
    PuzzledTilt,
}

/// <summary>How long the mascot has waited at rest without the user doing anything in the window.</summary>
public enum MascotIdleStage
{
    /// <summary>Someone used the window recently: the normal idle actions.</summary>
    Awake,

    /// <summary>No input for <see cref="MascotBrain.ImpatientAfter"/>: it looks around, taps and checks its watch.</summary>
    Impatient,

    /// <summary>No input for <see cref="MascotBrain.BoredAfter"/>: its eyes half closed, it yawns and dozes.</summary>
    Bored,
}

/// <summary>
/// When and how the helper character shows. It is decorative: the text and the progress
/// indicator always carry the information, so every rule here may hide it without losing any.
/// </summary>
public static class HelperRules
{
    /// <summary>
    /// Shown unless Windows uses a high contrast theme (its brand colours are not system colours). The
    /// helper is part of the brand, so neither the user nor the organization turns it off.
    /// </summary>
    public static bool Visible(bool highContrast) => !highContrast;

    /// <summary>Animated only when Windows shows animations; otherwise every mood is a still pose.</summary>
    public static bool Animate(bool windowsAnimations) => windowsAnimations;

    /// <summary>
    /// The one mascot's mood on every page, from the app's state; a reaction (anything but idle)
    /// stops the idle actions. Working while something runs (a tool, a check, the health checks);
    /// for a few seconds after something ended, the tone it ended with (done with a happy bounce,
    /// attention, error); scanning while the disk page shows a scan that runs; an error while the
    /// service cannot be reached; the concerned look ("?") while the page shows a problem; idle
    /// otherwise. Scanning ranks below a run and the tone a run just ended with (the status shows
    /// those), and above the service's absence and a page's problem: the scan reads the drive
    /// itself and is what the user is looking at.
    /// </summary>
    public static HelperMood ForPage(bool running, bool justEnded, Tone endedTone, bool serviceMissing, bool pageShowsProblem, bool scanning = false)
    {
        if (running) { return HelperMood.Working; }
        if (justEnded && endedTone is Tone.Success or Tone.Warning or Tone.Error) { return ForRun(false, endedTone); }
        if (scanning) { return HelperMood.Scanning; }
        if (serviceMissing) { return HelperMood.Error; }
        return pageShowsProblem ? HelperMood.Attention : HelperMood.Idle;
    }

    /// <summary>A run's mood: working while it runs, then the tone of how it ended.</summary>
    public static HelperMood ForRun(bool running, Tone tone)
    {
        if (running) { return HelperMood.Working; }
        return tone switch
        {
            Tone.Success => HelperMood.Done,
            Tone.Warning => HelperMood.Attention,
            Tone.Error => HelperMood.Error,
            _ => HelperMood.Idle,
        };
    }

    /// <summary>How long the mood after something ended lasts before the page's own mood returns.</summary>
    public static readonly TimeSpan EndedFor = TimeSpan.FromSeconds(4);

    /// <summary>The mascot's one size on every page (device-independent pixels), as the theme's MascotSize.</summary>
    public const double Size = 48;
}

/// <summary>
/// The mascot's calm life as a state machine, without any drawing, so tests can check it with a
/// clock and a seeded random of their own. It moves only while it may: Windows' animation effects on,
/// no high contrast, and shown (not minimized or hidden); otherwise it is static with nothing
/// scheduled. While it moves it breathes (a slow scale of 1 to 2 %), blinks every 3 to 6 seconds, and,
/// while idle, makes one small action every 3 to 6 seconds (its bit floats gently in between); never more than one action at a time. A
/// reaction (any mood but idle) takes priority: it stops an idle action; while it asks for attention
/// or shows an error it makes only calm actions (a look aside, a tilt) at the same pace, while it works
/// or scans none; done starts the happy bounce.
/// While it rests and nobody uses the window it shows that it waits: after <see cref="ImpatientAfter"/>
/// without input its actions turn impatient, after <see cref="BoredAfter"/> it gets sleepy (eyes half
/// closed, a yawn or a doze at a slower pace, no blinks). Any input wakes it at once. The stage is
/// checked when something is due anyway, so waiting needs no timer of its own.
/// </summary>
public sealed class MascotBrain
{
    public static readonly TimeSpan BlinkMin = TimeSpan.FromSeconds(3);
    public static readonly TimeSpan BlinkMax = TimeSpan.FromSeconds(6);
    public static readonly TimeSpan ActionMin = TimeSpan.FromSeconds(3);
    public static readonly TimeSpan ActionMax = TimeSpan.FromSeconds(6);

    /// <summary>The slower pace of the sleepy actions (a yawn, a doze).</summary>
    public static readonly TimeSpan BoredActionMin = TimeSpan.FromSeconds(6);
    public static readonly TimeSpan BoredActionMax = TimeSpan.FromSeconds(12);

    /// <summary>How long it rests without input in the window before it gets impatient, and before it gets bored.</summary>
    public static readonly TimeSpan ImpatientAfter = TimeSpan.FromMinutes(1);
    public static readonly TimeSpan BoredAfter = TimeSpan.FromMinutes(3);

    /// <summary>How long an action takes (an idle action, a sign of waiting, an answer to a click), and the bounce.</summary>
    public static readonly TimeSpan ActionLength = TimeSpan.FromSeconds(1.6);
    public static readonly TimeSpan BounceLength = TimeSpan.FromSeconds(0.6);

    private static readonly MascotAction[] IdleActions = { MascotAction.LookLeft, MascotAction.LookRight, MascotAction.Wave, MascotAction.Tilt, MascotAction.Hop, MascotAction.BitHop, MascotAction.Smile, MascotAction.SquashJump };

    /// <summary>The calm actions while it asks for attention or shows an error: it looks around or tilts its head, never hops, waves or smiles.</summary>
    private static readonly MascotAction[] CalmActions = { MascotAction.LookLeft, MascotAction.LookRight, MascotAction.Tilt };

    /// <summary>While it waits impatiently: it looks around, taps its bit and checks its watch.</summary>
    public static readonly IReadOnlyList<MascotAction> ImpatientActions = new[] { MascotAction.LookLeft, MascotAction.LookRight, MascotAction.Tap, MascotAction.CheckWatch };

    /// <summary>While it is bored: it yawns or dozes off.</summary>
    public static readonly IReadOnlyList<MascotAction> BoredActions = new[] { MascotAction.Yawn, MascotAction.Doze };

    /// <summary>Its ten answers to a click while it rests.</summary>
    public static readonly IReadOnlyList<MascotAction> ClickReactions = new[]
    {
        MascotAction.HappyHop, MascotAction.Spin, MascotAction.Wink, MascotAction.BitBounce, MascotAction.Stretch,
        MascotAction.LookAround, MascotAction.Heart, MascotAction.Sneeze, MascotAction.Nod, MascotAction.Juggle,
    };

    /// <summary>Its answers to a click while it shows done: the ones that move the whole figure (the done face and bit stay).</summary>
    public static readonly IReadOnlyList<MascotAction> DoneClickReactions = new[] { MascotAction.HappyHop, MascotAction.Spin, MascotAction.Stretch, MascotAction.Heart };

    /// <summary>Its answers to a click while it asks for attention or shows an error: calm, never happy.</summary>
    public static readonly IReadOnlyList<MascotAction> CalmClickReactions = new[] { MascotAction.PuzzledTilt, MascotAction.LookAround };

    /// <summary>The still poses a click shows while it rests and Windows animations are off (happy eyes, a wink, a heart, a look aside).</summary>
    public static readonly IReadOnlyList<MascotAction> StillClickPoses = new[] { MascotAction.HappyHop, MascotAction.Wink, MascotAction.Heart, MascotAction.LookAround };

    /// <summary>The moods with actions of their own: idle (all eight) and attention and error (the calm ones).</summary>
    private static bool Acts(HelperMood mood) => mood is HelperMood.Idle or HelperMood.Attention or HelperMood.Error;
    private readonly Random _random;

    public MascotBrain(Random random = null) => _random = random ?? new Random();

    public HelperMood Mood { get; private set; } = HelperMood.Idle;

    /// <summary>It may move now: animation effects on, no high contrast, shown. False: a still pose, nothing scheduled.</summary>
    public bool Moving { get; private set; }

    /// <summary>The one action running now, or none.</summary>
    public MascotAction Action { get; private set; }

    public DateTime ActionEndsUtc { get; private set; }

    public DateTime? NextBlinkUtc { get; private set; }

    /// <summary>When the next action starts; null while it does not move, works or shows done.</summary>
    public DateTime? NextActionUtc { get; private set; }

    /// <summary>The last input in the window (or when it started to move); the idle stage counts from here.</summary>
    public DateTime LastInputUtc { get; private set; }

    /// <summary>How long it has waited at rest, as of the last tick; awake in every other mood and while still.</summary>
    public MascotIdleStage Stage { get; private set; }

    /// <summary>The last answer to a click (moving or a still pose); the next one is always another, where there is a choice.</summary>
    public MascotAction LastReaction { get; private set; }

    /// <summary>The earliest moment something is due (a blink, an action's start or end); null when nothing is.</summary>
    public DateTime? NextDueUtc
    {
        get
        {
            DateTime? due = null;
            foreach (var at in new[] { NextBlinkUtc, NextActionUtc, Action == MascotAction.None ? (DateTime?)null : ActionEndsUtc })
            {
                if (at.HasValue && (!due.HasValue || at.Value < due.Value)) { due = at; }
            }
            return due;
        }
    }

    /// <summary>
    /// The conditions to move: Windows' animation effects, high contrast and whether the mascot is shown
    /// (the window not minimized or hidden). True when this changed whether it moves. Shown again, it
    /// starts over awake.
    /// </summary>
    public bool SetConditions(bool windowsAnimations, bool highContrast, bool shown, DateTime nowUtc)
    {
        var moving = HelperRules.Animate(windowsAnimations) && HelperRules.Visible(highContrast) && shown;
        if (moving == Moving) { return false; }
        Moving = moving;
        Action = MascotAction.None;
        Stage = MascotIdleStage.Awake;
        LastInputUtc = nowUtc;
        if (!moving)
        {
            NextBlinkUtc = null;
            NextActionUtc = null;
            return true;
        }
        NextBlinkUtc = nowUtc + Between(BlinkMin, BlinkMax);
        NextActionUtc = Acts(Mood) ? nowUtc + Between(ActionMin, ActionMax) : null;
        return true;
    }

    /// <summary>
    /// A new mood from the app's state. A reaction stops an idle action; done starts the bounce (only
    /// while it moves). Returns the action to start now, or none.
    /// </summary>
    public MascotAction SetMood(HelperMood mood, DateTime nowUtc)
    {
        if (mood == Mood) { return MascotAction.None; }
        Mood = mood;
        // Waiting shows only at rest; back at rest the stage is checked again at the next tick.
        if (mood != HelperMood.Idle) { Stage = MascotIdleStage.Awake; }
        if (!Moving) { return MascotAction.None; }
        if (mood == HelperMood.Idle)
        {
            // Back at rest: the next idle action comes after a calm pause, never at once.
            if (Action != MascotAction.Bounce) { Action = MascotAction.None; }
            NextActionUtc = nowUtc + Between(ActionMin, ActionMax);
            return MascotAction.None;
        }
        if (mood == HelperMood.Done)
        {
            NextActionUtc = null;
            Action = MascotAction.Bounce;
            ActionEndsUtc = nowUtc + BounceLength;
            return MascotAction.Bounce;
        }
        // Working or scanning: no action. Attention or error: the running action stops; a calm one comes after a pause.
        Action = MascotAction.None;
        NextActionUtc = Acts(mood) ? nowUtc + Between(ActionMin, ActionMax) : null;
        return MascotAction.None;
    }

    /// <summary>
    /// Input in the window (a key, the mouse, a click): the waiting starts over. When it was impatient or
    /// bored it wakes at once: a sign of waiting that runs stops, and the next idle action comes a calm
    /// pause later. True when it woke up.
    /// </summary>
    public bool Input(DateTime nowUtc)
    {
        LastInputUtc = nowUtc;
        if (Stage == MascotIdleStage.Awake) { return false; }
        Stage = MascotIdleStage.Awake;
        if (Action is MascotAction.Tap or MascotAction.CheckWatch or MascotAction.Yawn or MascotAction.Doze)
        {
            Action = MascotAction.None;
            if (Moving && Acts(Mood)) { NextActionUtc = nowUtc + Between(ActionMin, ActionMax); }
        }
        return true;
    }

    /// <summary>
    /// What is due at <paramref name="nowUtc"/>: a blink (none while it is bored), and an idle action to
    /// start (none while another action runs or a reaction shows). An action that has run its time ends
    /// first. At rest the idle stage follows the time since the last input.
    /// </summary>
    public (bool Blink, MascotAction Start) Tick(DateTime nowUtc)
    {
        if (!Moving) { return (false, MascotAction.None); }
        Stage = Mood != HelperMood.Idle ? MascotIdleStage.Awake
            : nowUtc - LastInputUtc >= BoredAfter ? MascotIdleStage.Bored
            : nowUtc - LastInputUtc >= ImpatientAfter ? MascotIdleStage.Impatient
            : MascotIdleStage.Awake;
        if (Action != MascotAction.None && nowUtc >= ActionEndsUtc)
        {
            Action = MascotAction.None;
            if (Acts(Mood) && NextActionUtc == null) { NextActionUtc = nowUtc + Between(ActionMin, ActionMax); }
        }
        var blink = false;
        if (NextBlinkUtc.HasValue && nowUtc >= NextBlinkUtc.Value)
        {
            // Half asleep, its eyes stay half closed.
            blink = Stage != MascotIdleStage.Bored;
            NextBlinkUtc = nowUtc + Between(BlinkMin, BlinkMax);
        }
        var start = MascotAction.None;
        if (Acts(Mood) && Action == MascotAction.None && NextActionUtc.HasValue && nowUtc >= NextActionUtc.Value)
        {
            IReadOnlyList<MascotAction> choice = Mood != HelperMood.Idle ? CalmActions : Stage switch
            {
                MascotIdleStage.Impatient => ImpatientActions,
                MascotIdleStage.Bored => BoredActions,
                _ => IdleActions,
            };
            start = choice[_random.Next(choice.Count)];
            Action = start;
            ActionEndsUtc = nowUtc + ActionLength;
            NextActionUtc = ActionEndsUtc + (Stage == MascotIdleStage.Bored ? Between(BoredActionMin, BoredActionMax) : Between(ActionMin, ActionMax));
        }
        return (blink, start);
    }

    /// <summary>
    /// A click on the mascot (input too: it wakes it). One of its answers, never the same twice in a
    /// row: any of the ten while it rests (<see cref="ClickReactions"/>), the ones that move the whole
    /// figure while it shows done, a puzzled tilt or a look around while it asks for attention or shows
    /// an error (it still answers, without looking happy), nothing while it works or scans. Only while
    /// it moves, and never on top of another action: a click during one is ignored, so clicks never
    /// stack. The next idle action comes a calm pause later. Returns the action to start, or none.
    /// </summary>
    public MascotAction Poke(DateTime nowUtc)
    {
        Input(nowUtc);
        if (!Moving || Action != MascotAction.None || Mood is HelperMood.Working or HelperMood.Scanning) { return MascotAction.None; }
        var reaction = Pick(Mood switch
        {
            HelperMood.Idle => ClickReactions,
            HelperMood.Done => DoneClickReactions,
            _ => CalmClickReactions,
        });
        Action = reaction;
        ActionEndsUtc = nowUtc + ActionLength;
        if (Acts(Mood)) { NextActionUtc = ActionEndsUtc + Between(ActionMin, ActionMax); }
        return reaction;
    }

    /// <summary>
    /// A click while it is still because Windows animations are off: the still pose to show for a moment,
    /// never the same twice in a row while it rests (happy eyes, a wink, a heart, a look aside); the
    /// puzzled tilt in done, attention and error; none while it works or scans.
    /// </summary>
    public MascotAction StillPoke()
    {
        if (Mood is HelperMood.Working or HelperMood.Scanning) { return MascotAction.None; }
        return Pick(Mood == HelperMood.Idle ? StillClickPoses : new[] { MascotAction.PuzzledTilt });
    }

    /// <summary>One of <paramref name="set"/> at random, but not the last answer to a click when there is another.</summary>
    private MascotAction Pick(IReadOnlyList<MascotAction> set)
    {
        var others = new List<MascotAction>(set.Count);
        foreach (var action in set)
        {
            if (action != LastReaction) { others.Add(action); }
        }
        if (others.Count == 0) { others.AddRange(set); }
        LastReaction = others[_random.Next(others.Count)];
        return LastReaction;
    }

    private TimeSpan Between(TimeSpan min, TimeSpan max) => min + TimeSpan.FromMilliseconds(_random.NextDouble() * (max - min).TotalMilliseconds);
}

/// <summary>
/// The window's sizes. One layout at every size: the tabs at the top and one centered
/// column of at most <see cref="ContentMaxWidth"/> (the theme's ContentMaxWidth); a larger or
/// maximized window only adds margin.
/// </summary>
public static class WindowLayout
{
    /// <summary>The widest the content column gets, its side margins included.</summary>
    public const double ContentMaxWidth = 900;

    /// <summary>
    /// The room Home and the For IT landing must fit in without a vertical scroll bar, in their
    /// normal states: the client area of the default window (540 wide) on a small screen. The
    /// window has one stable size, <see cref="DefaultWindowWidth"/> x <see cref="DefaultWindowHeight"/>
    /// by default (a client area of about 520 x 600, which fits a 1280 x 720 work area, 1920 x 1080 at
    /// 150 %, with room for the taskbar); it changes only when the user resizes or maximizes it, never
    /// with the page, and a page taller than the window scrolls inside it. A test lays out the pages
    /// at the client size.
    /// </summary>
    public const double DefaultClientWidth = 520;
    public const double CompactClientHeight = 600;
    public const double DefaultWindowWidth = 540;
    public const double DefaultWindowHeight = 640;
}

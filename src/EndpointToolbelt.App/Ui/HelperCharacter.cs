using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using EndpointToolbelt.App.Core;

namespace EndpointToolbelt.App.Ui;

/// <summary>
/// The helper character, the window's one mascot: a small figure drawn in vectors in a 120 x 120 box (a
/// rounded body, two eyes and a square "bit"), with one pose per <see cref="HelperMood"/>. It is
/// decorative: never focusable or clickable, no name, and its automation element is in the raw view
/// only (neither a control nor a content element), so a screen reader never meets it while a test can
/// still find it by its automation ID; the window hides it in high contrast.
/// It lives calmly through <see cref="MascotBrain"/>: it breathes, blinks and now and then makes one
/// small action (WPF storyboards on its transforms, never a timer that redraws; a one-shot timer only
/// starts the next storyboard when it is due), and reacts to the app's state. A mouse click gets one of
/// about ten short answers; at rest it shows, through the same timer, that nobody has used the window for
/// a while (impatient, then sleepy), and input wakes it. It moves only while
/// Windows' animation effects are on, outside high contrast and while it is shown; otherwise every
/// mood is a still pose and nothing is scheduled.
/// </summary>
public sealed class HelperCharacter : Viewbox
{
    public static readonly DependencyProperty MoodProperty = DependencyProperty.Register(
        nameof(Mood), typeof(HelperMood), typeof(HelperCharacter), new PropertyMetadata(HelperMood.Idle, (d, _) => ((HelperCharacter)d).OnMood()));

    /// <summary>The frame rates the storyboards ask for: low, so the window redraws little (breathing 12, the rest 30).</summary>
    internal const int BreathFrameRate = 12;
    internal const int ActionFrameRate = 30;

    private readonly Dictionary<HelperMood, UIElement[]> _poses = new();
    private readonly ScaleTransform _breath = new(1, 1, 60, 110);
    private readonly RotateTransform _tilt = new(0, 60, 110);
    // The squash jump scales the body from its feet, apart from the breathing (two storyboards never share a property).
    private readonly ScaleTransform _squash = new(1, 1, 60, 110);
    private readonly TranslateTransform _hop = new();
    private readonly List<ScaleTransform> _blinks = new();
    private readonly List<TranslateTransform> _looks = new();
    private readonly RotateTransform _wave = new(0, 84, 28);

    // The idle bit: a slow float while idle, and its jump (an idle action).
    private readonly TranslateTransform _bitFloat = new();
    private readonly TranslateTransform _bitHop = new();

    // The idle eyes, and the happy eyes that replace them for a moment (an idle action).
    private UIElement _idleEyes;
    private UIElement _smileEyes;

    // The answers to a click and the signs of waiting: the whole figure turns, one eye winks, the idle
    // eyes look aside or nod, their lids half close while it is bored, a heart rises, it yawns, a "z" floats up.
    private readonly ScaleTransform _turn = new(1, 1, 60, 0);
    private readonly ScaleTransform _wink = new(1, 1, 6, 8);
    private readonly ScaleTransform _lids = new(1, 1, 0, 62);
    private TranslateTransform _idleLook;
    private UIElement _idleMouth;
    private UIElement _yawnMouth;
    private readonly ScaleTransform _yawn = new(1, 1, 6, 7);
    private UIElement _heart;
    private readonly ScaleTransform _heartPop = new(1, 1, 30, 16);
    private readonly TranslateTransform _heartRise = new();
    private UIElement _snooze;
    private readonly TranslateTransform _snoozeRise = new();
    private readonly List<Rectangle> _dots = new();
    private readonly ScaleTransform _pop = new(1, 1, 69, 17);
    private readonly TranslateTransform _fall = new();

    // Scanning: the glass sweeps (turning about its lens), the eyes follow it, two bits fly into the lens.
    // The values set here are the still pose; the scanning storyboard moves them while it may.
    private readonly RotateTransform _glassTurn = new(ScanStillAngle, 60, 98);
    private readonly TranslateTransform _glassMove = new(ScanStillSweep, 0);
    private TranslateTransform _scanLook;
    private Ellipse _lens;
    private Rectangle _scanBitLeft;
    private Rectangle _scanBitRight;
    private readonly TranslateTransform _scanBitLeftMove = new();
    private readonly ScaleTransform _scanBitLeftScale = new(1, 1, 4.5, 4.5);
    private readonly TranslateTransform _scanBitRightMove = new(18, -14);
    private readonly ScaleTransform _scanBitRightScale = new(1, 1, 4.5, 4.5);
    private bool _lightScan;
    private readonly MascotBrain _brain;
    private readonly List<Storyboard> _running = new();
    private Storyboard _action;
    private Storyboard _moodBoard;
    private DispatcherTimer _timer;
    private bool _animationsEnabled;
    private bool _highContrast;
    private bool _paused;
    // The still pose a click shows while Windows animations are off, and how long it stays.
    private DispatcherTimer _stillTimer;
    private static readonly TimeSpan StillPoseLength = TimeSpan.FromSeconds(1.5);

    // An organization's own mascot: one image per mood in place of the drawn figure, inside the same
    // transforms, so it breathes, hops on a click and tilts as a whole image.
    private readonly DecorativeImage _customImage = new() { Width = 120, Height = 120, Stretch = Stretch.Uniform, Visibility = Visibility.Collapsed };
    // The drawn figure's parts, in two layers of the same size at the same place, so hiding a layer hides
    // every part whatever its own visibility (a storyboard may show a heart or a "z" for a moment).
    private readonly Canvas _drawnBody = new() { Width = 120, Height = 120 };
    private readonly Canvas _drawnBox = new() { Width = 120, Height = 120 };
    private IReadOnlyDictionary<HelperMood, ImageSource> _customMoods;

    public HelperCharacter() : this(null) { }

    /// <summary>A test passes its own seeded random.</summary>
    internal HelperCharacter(Random random)
    {
        _brain = new MascotBrain(random);
        Stretch = Stretch.Uniform;
        Focusable = false;
        // A mouse click gets a short answer (a small play); it is still decorative: no focus, no name,
        // nothing a keyboard or screen reader user misses.
        IsHitTestVisible = true;
        Cursor = System.Windows.Input.Cursors.Hand;
        MouseLeftButtonUp += (_, e) =>
        {
            Poke();
            e.Handled = true;
        };
        SnapsToDevicePixels = false;
        var box = new Canvas { Width = 120, Height = 120, RenderTransform = new TransformGroup { Children = { _turn, _hop } } };

        // The body breathes and tilts as a whole (eyes included); the bit moves on its own.
        var body = new Canvas { Width = 120, Height = 120, RenderTransform = new TransformGroup { Children = { _breath, _squash, _tilt } } };
        body.Children.Add(Shape(new Rectangle { Width = 88, Height = 74, RadiusX = 18, RadiusY = 18 }, 16, 36, "HelperBody"));
        var idleEyes = Eyes(38, 54, 66);
        // At rest the face smiles a little: nothing is wrong and nothing runs.
        var idleMouth = Stroke(new Path { Data = Geometry.Parse("M51,79 Q60,86 69,79") }, "HelperEye", 4);
        var smileEyes = Stroke(new Path { Data = Geometry.Parse("M37,62 Q44,52 51,62 M65,62 Q72,52 79,62") }, "HelperEye", 5);
        smileEyes.Visibility = Visibility.Collapsed;
        _idleEyes = idleEyes;
        _smileEyes = smileEyes;
        _idleLook = _looks[_looks.Count - 1];
        // The idle eyes' lids (half closed while it is bored) and the right eye's wink.
        ((TransformGroup)idleEyes.RenderTransform).Children.Insert(0, _lids);
        idleEyes.Children[1].RenderTransform = _wink;
        _idleMouth = idleMouth;
        // A yawn: the small smile gives way to an open mouth for a moment.
        var yawnMouth = Shape(new Ellipse { Width = 12, Height = 14, RenderTransform = _yawn }, 54, 74, "HelperEye");
        yawnMouth.Visibility = Visibility.Collapsed;
        _yawnMouth = yawnMouth;
        body.Children.Add(yawnMouth);
        var workingEyes = Eyes(34, 44, 62);
        var doneEyes = Stroke(new Path { Data = Geometry.Parse("M36,58 Q42,49 48,58 M66,58 Q72,49 78,58") }, "HelperEye", 5);
        var attentionEyes = Eyes(38, 46, 66);
        var brow = Shape(new Rectangle { Width = 14, Height = 4, RadiusX = 2, RadiusY = 2, RenderTransform = new RotateTransform(-14, 7, 2) }, 37, 38, "HelperEye");
        var errorEyes = Eyes(38, 70, 66, blink: false);
        // Scanning: the eyes a little lower, following the glass; no mouth (as while working).
        var scanningEyes = Eyes(38, 58, 66);
        _scanLook = _looks[_looks.Count - 1];
        _scanLook.X = ScanStillLook;
        foreach (var part in new UIElement[] { idleEyes, idleMouth, smileEyes, workingEyes, doneEyes, attentionEyes, brow, errorEyes, scanningEyes }) { body.Children.Add(part); }
        box.Children.Add(body);

        // Idle: the bit floats above the head; now and then it waves or jumps.
        var idleBit = Shape(new Rectangle { Width = 20, Height = 20, RadiusX = 4, RadiusY = 4 }, 74, 8, "HelperBit");
        idleBit.RenderTransform = new RotateTransform(8, 10, 10);
        var idleBitHolder = new Canvas { RenderTransform = new TransformGroup { Children = { _wave, _bitFloat, _bitHop } } };
        idleBitHolder.Children.Add(idleBit);

        // Working: three small squares that light up one after another.
        var dots = new Canvas();
        foreach (var (x, y, size, radius, brush) in new[] { (48.0, 20.0, 9.0, 2.0, "HelperSoft"), (62.0, 14.0, 10.0, 2.0, "HelperSoft"), (77.0, 6.0, 12.0, 2.5, "HelperBit") })
        {
            var dot = (Rectangle)Shape(new Rectangle { Width = size, Height = size, RadiusX = radius, RadiusY = radius }, x, y, brush);
            _dots.Add(dot);
            dots.Children.Add(dot);
        }

        // Done: the bit pops in with a check mark.
        var doneBit = new Canvas { RenderTransform = new TransformGroup { Children = { new RotateTransform(10, 69, 17), _pop } } };
        doneBit.Children.Add(Shape(new Rectangle { Width = 24, Height = 24, RadiusX = 5, RadiusY = 5 }, 57, 5, "HelperBit"));
        doneBit.Children.Add(Stroke(new Path { Data = Geometry.Parse("M62,17 L67,22 L76,12") }, "HelperMark", 4));

        // Attention: the bit with a question mark (the concerned look while a page shows a problem).
        var askBit = new Canvas { RenderTransform = new RotateTransform(8, 69, 17) };
        askBit.Children.Add(Shape(new Rectangle { Width = 24, Height = 24, RadiusX = 5, RadiusY = 5 }, 57, 5, "HelperBit"));
        askBit.Children.Add(Stroke(new Path { Data = Geometry.Parse("M64,13 Q64,9 69,9 Q74,9 74,13 Q74,16 69,18 L69,20") }, "HelperMark", 4));
        askBit.Children.Add(Shape(new Ellipse { Width = 4, Height = 4 }, 67, 23, "HelperMark"));

        // Error: the bit tumbled to the ground beside the body.
        var fallenBit = Shape(new Rectangle { Width = 13, Height = 13, RadiusX = 3, RadiusY = 3 }, 2, 97, "HelperBit");
        fallenBit.RenderTransform = new TransformGroup { Children = { new RotateTransform(25, 6.5, 6.5), _fall } };

        var scanGear = ScanGear();

        // A small heart beside the head (an answer to a click) and a "z" above it (dozing): unseen until they play.
        var heart = Shape(new Path { Data = Geometry.Parse("M30,12 C30,7 22,6 22,12 C22,17 28,20 30,23 C32,20 38,17 38,12 C38,6 30,7 30,12 Z") }, 0, 0, "HelperBit");
        heart.Opacity = 0;
        heart.RenderTransform = new TransformGroup { Children = { _heartPop, _heartRise } };
        _heart = heart;
        var snooze = Stroke(new Path { Data = Geometry.Parse("M100,22 L108,22 L100,30 L108,30") }, "HelperEye", 3);
        snooze.Opacity = 0;
        snooze.RenderTransform = _snoozeRise;
        _snooze = snooze;

        foreach (var part in new UIElement[] { idleBitHolder, dots, doneBit, askBit, fallenBit, scanGear, heart, snooze }) { box.Children.Add(part); }
        Move(body, _drawnBody, keep: null);
        Move(box, _drawnBox, keep: body);
        body.Children.Add(_customImage);
        body.Children.Add(_drawnBody);
        box.Children.Add(_drawnBox);
        Child = box;

        _poses[HelperMood.Idle] = new UIElement[] { idleEyes, idleMouth, idleBitHolder };
        _poses[HelperMood.Working] = new UIElement[] { workingEyes, dots };
        _poses[HelperMood.Done] = new UIElement[] { doneEyes, doneBit };
        _poses[HelperMood.Attention] = new UIElement[] { attentionEyes, brow, askBit };
        _poses[HelperMood.Error] = new UIElement[] { errorEyes, fallenBit };
        _poses[HelperMood.Scanning] = new UIElement[] { scanningEyes, scanGear };
        ShowPose();
    }

    public HelperMood Mood
    {
        get => (HelperMood)GetValue(MoodProperty);
        set => SetValue(MoodProperty, value);
    }

    /// <summary>
    /// The scan goes easy on the PC (Light scan): while scanning, the glass sweeps slower and less far.
    /// A change during a scan switches the timing at once; the still pose is the same.
    /// </summary>
    public bool LightScan
    {
        get => _lightScan;
        set
        {
            if (_lightScan == value) { return; }
            _lightScan = value;
            if (Mood == HelperMood.Scanning && _brain.Moving) { StartMoodStoryboards(); }
        }
    }

    /// <summary>Windows shows animations (<see cref="SystemParameters.ClientAreaAnimation"/>); false gives still poses.</summary>
    public bool AnimationsEnabled
    {
        get => _animationsEnabled;
        set { _animationsEnabled = value; ApplyConditions(); }
    }

    /// <summary>Windows uses a high contrast theme: still (the window also hides it).</summary>
    public bool HighContrast
    {
        get => _highContrast;
        set { _highContrast = value; ApplyConditions(); }
    }

    /// <summary>The window is minimized or not visible: every animation pauses and nothing is scheduled.</summary>
    public bool Paused
    {
        get => _paused;
        set { _paused = value; ApplyConditions(); }
    }

    /// <summary>It moves now: it breathes, and blinks and acts when due.</summary>
    public bool IsAnimating => _brain.Moving;

    /// <summary>The state machine, for tests.</summary>
    internal MascotBrain Brain => _brain;

    /// <summary>The scanning glass's sweep, its turn and the scanning eyes' look, for tests.</summary>
    internal TranslateTransform ScanGlassMove => _glassMove;
    internal RotateTransform ScanGlassTurn => _glassTurn;
    internal TranslateTransform ScanEyesLook => _scanLook;

    /// <summary>The storyboards running now (breathing, the mood's own, a blink, the one action), for tests.</summary>
    internal IReadOnlyList<Storyboard> Running => _running;

    /// <summary>The storyboard of the one action running now, or null, for tests.</summary>
    internal Storyboard CurrentAction => _action;

    /// <summary>The one-shot timer that starts the next due storyboard; null or stopped while still.</summary>
    internal DispatcherTimer Timer => _timer;

    /// <summary>The parts of the pose shown now, for tests: every other part is collapsed.</summary>
    internal IReadOnlyList<UIElement> PoseParts => _poses[Mood];

    /// <summary>An element in the raw view only, with an automation ID and no name, children or focus.</summary>
    protected override AutomationPeer OnCreateAutomationPeer() => new MascotAutomationPeer(this);

    /// <summary>What is due now; called by the one-shot timer, and by tests with their own clock.</summary>
    internal void Tick(DateTime nowUtc)
    {
        var (blink, start) = _brain.Tick(nowUtc);
        ApplyStage();
        if (_action != null && _brain.Action == MascotAction.None) { StopAction(); }
        if (blink) { Begin(BlinkStoryboard()); }
        if (start != MascotAction.None) { StartAction(start); }
        Schedule(nowUtc);
    }

    /// <summary>The lids' opening while it is bored (half closed), a still change without movement.</summary>
    internal const double DrowsyLids = 0.5;

    /// <summary>The idle eyes' lids: half closed while it is bored, open otherwise.</summary>
    private void ApplyStage()
    {
        var lids = _brain.Stage == MascotIdleStage.Bored ? DrowsyLids : 1;
        if (_lids.ScaleY != lids) { _lids.ScaleY = lids; }
    }

    /// <summary>
    /// Input in the window (a key, the mouse): the waiting starts over, and an impatient or bored mascot
    /// wakes at once. Cheap enough for every mouse move: it only notes the time unless it was waiting.
    /// </summary>
    internal void NoteInput() => NoteInput(DateTime.UtcNow);

    internal void NoteInput(DateTime nowUtc)
    {
        if (!_brain.Input(nowUtc)) { return; }
        ApplyStage();
        if (_action != null && _brain.Action == MascotAction.None) { StopAction(); }
        Schedule(nowUtc);
    }

    /// <summary>
    /// A click: one of its answers (never the same twice in a row) when it may move and no other action
    /// runs; a click during one is ignored, so clicks never stack. With Windows animations off it shows a
    /// still pose for a moment instead (no movement; a click while one shows is ignored); while it works
    /// or scans, nothing.
    /// </summary>
    internal void Poke() => Poke(DateTime.UtcNow);

    internal void Poke(DateTime nowUtc)
    {
        NoteInput(nowUtc);
        var start = _brain.Poke(nowUtc);
        if (start == MascotAction.None)
        {
            // Windows animations off (a remote session turns them off by default): a still pose instead.
            if (!_animationsEnabled && !_highContrast && !_paused && !StillPoseShown)
            {
                var pose = _brain.StillPoke();
                if (pose != MascotAction.None) { ShowStillPose(pose); }
            }
            return;
        }
        StartAction(start);
        Schedule(nowUtc);
    }

    /// <summary>
    /// The still pose a click shows for a moment, without movement: at rest happy eyes, a wink, a heart
    /// or a look aside; a puzzled tilt in the other moods.
    /// </summary>
    private void ShowStillPose(MascotAction pose)
    {
        switch (pose)
        {
            case MascotAction.HappyHop:
                _idleEyes.Visibility = Visibility.Collapsed;
                _smileEyes.Visibility = Visibility.Visible;
                break;
            case MascotAction.Wink:
                _wink.ScaleY = WinkClosed;
                break;
            case MascotAction.Heart:
                _heart.Opacity = 1;
                break;
            case MascotAction.LookAround:
                _idleLook.X = -LookIdle;
                break;
            default:
                _tilt.Angle = -8;
                break;
        }
        _stillTimer ??= new DispatcherTimer(DispatcherPriority.Background, Dispatcher) { Interval = StillPoseLength };
        _stillTimer.Tick -= OnStillPoseEnd;
        _stillTimer.Tick += OnStillPoseEnd;
        _stillTimer.Stop();
        _stillTimer.Start();
    }

    private void OnStillPoseEnd(object sender, EventArgs e) => EndStillPose();

    /// <summary>
    /// Back to the mood's own pose, upright: every change a still pose made is undone. These are base
    /// values, so a storyboard that runs on the same parts keeps showing its own values until it ends.
    /// </summary>
    internal void EndStillPose()
    {
        _stillTimer?.Stop();
        _tilt.Angle = 0;
        _wink.ScaleY = 1;
        _heart.Opacity = 0;
        _idleLook.X = 0;
        _smileEyes.Visibility = Visibility.Collapsed;
        ShowPose();
    }

    /// <summary>A still pose from a click shows now (Windows animations off), for tests.</summary>
    internal bool StillPoseShown => _stillTimer?.IsEnabled == true;

    /// <summary>The body's tilt now, for tests.</summary>
    internal double TiltAngle => _tilt.Angle;

    /// <summary>The body's tilt transform, for tests.</summary>
    internal RotateTransform TiltTransform => _tilt;

    /// <summary>The still parts a click may change, for tests: the happy eyes shown, the wink, the heart, the idle eyes' look; and the lids.</summary>
    internal bool SmileShown => _smileEyes.Visibility == Visibility.Visible;
    internal double WinkScale => _wink.ScaleY;
    internal double HeartOpacity => _heart.Opacity;
    internal double IdleLookX => _idleLook.X;
    internal double LidsScale => _lids.ScaleY;

    /// <summary>
    /// The parts an action moves that are not at rest now, by name, for tests: a part is at rest when no
    /// animation runs on it and its own value is its rest value (the turn, the hop, the squash, the tilt,
    /// the wink, the idle eyes' look, the bit's hop, the heart, the "z", the mouths, the eyes and the
    /// blinks). The lids follow the stage and are not part of this.
    /// </summary>
    internal IReadOnlyList<string> NotAtRest
    {
        get
        {
            var moved = new List<string>();
            void Check(string name, bool rest, params System.Windows.Media.Animation.IAnimatable[] parts)
            {
                if (!rest || Array.Exists(parts, p => p.HasAnimatedProperties)) { moved.Add(name); }
            }
            Check("turn", _turn.ScaleX == 1, _turn);
            Check("hop", _hop.Y == 0, _hop);
            Check("squash", _squash.ScaleX == 1 && _squash.ScaleY == 1, _squash);
            Check("tilt", _tilt.Angle == 0, _tilt);
            Check("wink", _wink.ScaleY == 1, _wink);
            Check("look", _idleLook.X == 0 && _idleLook.Y == 0, _idleLook);
            Check("bit", _bitHop.X == 0 && _bitHop.Y == 0, _bitHop);
            Check("heart", _heart.Opacity == 0 && _heartRise.Y == 0 && _heartPop.ScaleX == 1, _heart, _heartRise, _heartPop);
            Check("snooze", _snooze.Opacity == 0 && _snoozeRise.Y == 0, _snooze, _snoozeRise);
            Check("mouth", _yawnMouth.Visibility == Visibility.Collapsed && _yawn.ScaleY == 1, _yawnMouth, _yawn, _idleMouth);
            Check("eyes", _smileEyes.Visibility == Visibility.Collapsed, _smileEyes, _idleEyes);
            Check("blink", _blinks.TrueForAll(b => b.ScaleY == 1), _blinks.ToArray());
            return moved;
        }
    }

    internal bool AtRest => NotAtRest.Count == 0;

    /// <summary>Starts <paramref name="action"/>'s storyboard as the one action, for tests (the brain does not know it).</summary>
    internal void StartActionForTest(MascotAction action) => StartAction(action);

    private void OnMood()
    {
        if (StillPoseShown) { EndStillPose(); }
        ShowPose();
        var now = DateTime.UtcNow;
        var start = _brain.SetMood(Mood, now);
        ApplyStage();
        if (!_brain.Moving) { return; }
        // A reaction stops the idle action that runs (never two actions at a time).
        if (_brain.Action == MascotAction.None) { StopAction(); }
        StartMoodStoryboards();
        if (start != MascotAction.None) { StartAction(start); }
        Schedule(now);
    }

    private void ApplyConditions()
    {
        if (StillPoseShown) { EndStillPose(); }
        var now = DateTime.UtcNow;
        if (!_brain.SetConditions(_animationsEnabled, _highContrast, !_paused, now)) { return; }
        StopAll();
        ApplyStage();
        if (!_brain.Moving) { return; }
        Begin(Breathing());
        StartMoodStoryboards();
        Schedule(now);
    }

    /// <summary>The pose of the mood: its parts shown, every other part collapsed.</summary>
    /// <summary>
    /// The organization's own mascot, an image per mood (idle at least; a mood without one shows idle),
    /// in place of the drawn figure; null brings the drawn figure back.
    /// </summary>
    public void SetCustomImages(IReadOnlyDictionary<HelperMood, ImageSource> moods)
    {
        _customMoods = moods != null && moods.ContainsKey(HelperMood.Idle) ? moods : null;
        _drawnBody.Visibility = _drawnBox.Visibility = _customMoods == null ? Visibility.Visible : Visibility.Collapsed;
        ShowPose();
    }

    /// <summary>Moves a canvas's children (but <paramref name="keep"/>) into a layer, in their order and at their places.</summary>
    private static void Move(Canvas from, Canvas to, UIElement keep)
    {
        foreach (var part in from.Children.Cast<UIElement>().Where(p => !ReferenceEquals(p, keep)).ToList())
        {
            from.Children.Remove(part);
            to.Children.Add(part);
        }
    }

    /// <summary>An organization's own mascot is shown, for tests.</summary>
    internal bool ShowsCustomImage => _customImage.Visibility == Visibility.Visible;

    internal ImageSource CustomImageShown => _customImage.Source;

    private void ShowPose()
    {
        if (_customMoods != null)
        {
            _customImage.Source = _customMoods.TryGetValue(Mood, out var image) ? image : _customMoods[HelperMood.Idle];
            _customImage.Visibility = Visibility.Visible;
            return;
        }
        _customImage.Visibility = Visibility.Collapsed;
        _customImage.Source = null;
        foreach (var pose in _poses)
        {
            foreach (var part in pose.Value) { part.Visibility = Visibility.Collapsed; }
        }
        foreach (var part in _poses[Mood]) { part.Visibility = Visibility.Visible; }
    }

    /// <summary>The mood's own movement: the working dots pulse, the scanning glass sweeps; the done bit pops in and the error bit falls, once.</summary>
    private void StartMoodStoryboards()
    {
        // The previous mood's movement ends first (the working dots would pulse on, unseen).
        if (_moodBoard != null)
        {
            _moodBoard.Stop(this);
            _moodBoard.Remove(this);
            _running.Remove(_moodBoard);
            _moodBoard = null;
        }
        var calm = new SineEase { EasingMode = EasingMode.EaseInOut };
        var board = NewStoryboard(ActionFrameRate);
        switch (Mood)
        {
            case HelperMood.Idle:
                // The bit floats 6 units up and down (about 2.4 px at the 48 px it is shown), about 2.8 seconds a round: alive, never busy.
                Add(board, _bitFloat, TranslateTransform.YProperty, new DoubleAnimation(0, -6, TimeSpan.FromSeconds(1.4))
                {
                    AutoReverse = true,
                    RepeatBehavior = RepeatBehavior.Forever,
                    EasingFunction = calm,
                });
                break;
            case HelperMood.Working:
                for (var i = 0; i < _dots.Count; i++)
                {
                    Add(board, _dots[i], OpacityProperty, new DoubleAnimation(0.45, 1, TimeSpan.FromSeconds(0.9))
                    {
                        AutoReverse = true,
                        RepeatBehavior = RepeatBehavior.Forever,
                        BeginTime = TimeSpan.FromSeconds(0.3 * i),
                        EasingFunction = calm,
                    });
                }
                break;
            case HelperMood.Done:
                Add(board, _pop, ScaleTransform.ScaleXProperty, new DoubleAnimation(0, 1, TimeSpan.FromSeconds(0.6)) { EasingFunction = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.5 } });
                Add(board, _pop, ScaleTransform.ScaleYProperty, new DoubleAnimation(0, 1, TimeSpan.FromSeconds(0.6)) { EasingFunction = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.5 } });
                break;
            case HelperMood.Error:
                Add(board, _fall, TranslateTransform.YProperty, new DoubleAnimation(-88, 0, TimeSpan.FromSeconds(0.6)) { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseIn } });
                Add(board, _fall, TranslateTransform.XProperty, new DoubleAnimation(70, 0, TimeSpan.FromSeconds(0.6)));
                break;
            case HelperMood.Scanning:
                AddScanning(board, _lightScan);
                break;
            default:
                return;
        }
        _moodBoard = board;
        Begin(board);
    }

    // The scanning still pose (Windows animations off): the glass a little to the right and turned, the eyes after it.
    internal const double ScanStillSweep = 8;
    internal const double ScanStillAngle = 3;
    internal const double ScanStillLook = 3;

    /// <summary>One round of the scanning movement, in seconds: normal and light.</summary>
    internal const double ScanLoop = 4.8;
    internal const double ScanLoopLight = 7.2;

    /// <summary>
    /// The drive at its feet, the two bits that fly into the lens and the magnifying glass. They sit on
    /// the box, not on the body, so the breathing moves only the body and the eyes.
    /// </summary>
    private Canvas ScanGear()
    {
        var gear = new Canvas();
        gear.Children.Add(Shape(new Rectangle { Width = 100, Height = 12, RadiusX = 4, RadiusY = 4 }, 10, 104, "HelperSoft"));
        gear.Children.Add(Shape(new Rectangle { Width = 6, Height = 4, RadiusX = 1.5, RadiusY = 1.5 }, 96, 108, "HelperBit"));
        // Each bit sits where it lands; its move takes it out to where its flight starts.
        _scanBitLeft = (Rectangle)Shape(new Rectangle { Width = 9, Height = 9, RadiusX = 2, RadiusY = 2, Opacity = 0 }, 37.5, 93.5, "HelperBit");
        _scanBitLeft.RenderTransform = new TransformGroup { Children = { _scanBitLeftScale, _scanBitLeftMove } };
        _scanBitRight = (Rectangle)Shape(new Rectangle { Width = 9, Height = 9, RadiusX = 2, RadiusY = 2 }, 73.5, 93.5, "HelperBit");
        _scanBitRight.RenderTransform = new TransformGroup { Children = { _scanBitRightScale, _scanBitRightMove } };
        gear.Children.Add(_scanBitLeft);
        gear.Children.Add(_scanBitRight);
        // The glass turns about its lens's centre (60, 98), then moves.
        var glass = new Canvas { RenderTransform = new TransformGroup { Children = { _glassTurn, _glassMove } } };
        glass.Children.Add(Stroke(new Path { Data = Geometry.Parse("M67,91 L76,82") }, "HelperEye", 5));
        _lens = (Ellipse)Shape(new Ellipse { Width = 20, Height = 20, Opacity = 0.55 }, 50, 88, "HelperGlass");
        glass.Children.Add(_lens);
        var ring = new Ellipse { Width = 20, Height = 20, StrokeThickness = 4 };
        ring.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "HelperEye");
        Canvas.SetLeft(ring, 50);
        Canvas.SetTop(ring, 88);
        glass.Children.Add(ring);
        var glint = Stroke(new Path { Data = Geometry.Parse("M54.5,97 A6,6 0 0 1 59,92.5") }, "HelperGlass", 2);
        glint.Opacity = 0.9;
        glass.Children.Add(glint);
        gear.Children.Add(glass);
        return gear;
    }

    /// <summary>
    /// The scanning movement, one seamless round repeated: the glass sweeps from left to right and back
    /// (turning a little), the eyes follow it, and a bit flies into the lens as the glass reaches each
    /// end (in from the side, curving down, shrinking and fading as it lands), the lens lighting up
    /// after each landing. A light scan takes longer per round and moves less far.
    /// </summary>
    internal void AddScanning(Storyboard board, bool light)
    {
        var loop = light ? ScanLoopLight : ScanLoop;
        var half = loop / 2;
        var sweep = light ? 14.0 : 18.0;
        var angle = light ? 3.0 : 4.0;
        var look = light ? 5.0 : 6.0;
        var flight = light ? 1.6 : 1.2;
        // The landing places move with the sweep: the left bit lands 4 units further right on a light scan,
        // the right one 4 further left; both start from the same place.
        var shift = light ? 4.0 : 0.0;
        var startLeft = (light ? -44.0 : -40.0) + shift;
        var startRight = (light ? 44.0 : 40.0) - shift;
        IEasingFunction Sine() => new SineEase { EasingMode = EasingMode.EaseInOut };
        IEasingFunction In() => new QuadraticEase { EasingMode = EasingMode.EaseIn };
        IEasingFunction Out() => new QuadraticEase { EasingMode = EasingMode.EaseOut };
        DoubleAnimationUsingKeyFrames Keys(params (double Seconds, double Value, IEasingFunction Ease)[] frames)
        {
            var keys = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromSeconds(loop), RepeatBehavior = RepeatBehavior.Forever };
            foreach (var (seconds, value, ease) in frames)
            {
                keys.KeyFrames.Add(new EasingDoubleKeyFrame(value, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(seconds)), ease));
            }
            return keys;
        }
        Add(board, _glassMove, TranslateTransform.XProperty, Keys((0, -sweep, null), (half, sweep, Sine()), (loop, -sweep, Sine())));
        Add(board, _glassTurn, RotateTransform.AngleProperty, Keys((0, -angle, null), (half, angle, Sine()), (loop, -angle, Sine())));
        Add(board, _scanLook, TranslateTransform.XProperty, Keys((0, -look, null), (half, look, Sine()), (loop, -look, Sine())));
        Add(board, _lens, OpacityProperty, Keys((0, 0.55, null), (0.1, 0.85, Sine()), (0.5, 0.55, Sine()), (half, 0.55, null), (half + 0.1, 0.85, Sine()), (half + 0.5, 0.55, Sine()), (loop, 0.55, null)));
        // The left bit lands at the end of the round (the glass at the left), the right one halfway.
        var leftOff = loop - flight;
        var rightOff = half - flight;
        var seen = 0.15 * flight;
        var shrink = 0.3 * flight;
        Add(board, _scanBitLeftMove, TranslateTransform.XProperty, Keys((0, startLeft, null), (leftOff, startLeft, null), (loop, shift, Out())));
        Add(board, _scanBitLeftMove, TranslateTransform.YProperty, Keys((0, -16, null), (leftOff, -16, null), (loop, 0, In())));
        Add(board, _scanBitLeft, OpacityProperty, Keys((0, 0, null), (leftOff, 0, null), (leftOff + seen, 1, null), (loop - shrink, 1, null), (loop, 0, In())));
        Add(board, _scanBitLeftScale, ScaleTransform.ScaleXProperty, Keys((0, 1, null), (loop - shrink, 1, null), (loop, 0.3, In())));
        Add(board, _scanBitLeftScale, ScaleTransform.ScaleYProperty, Keys((0, 1, null), (loop - shrink, 1, null), (loop, 0.3, In())));
        Add(board, _scanBitRightMove, TranslateTransform.XProperty, Keys((0, startRight, null), (rightOff, startRight, null), (half, -shift, Out()), (loop, -shift, null)));
        Add(board, _scanBitRightMove, TranslateTransform.YProperty, Keys((0, -22, null), (rightOff, -22, null), (half, 0, In()), (loop, 0, null)));
        Add(board, _scanBitRight, OpacityProperty, Keys((0, 0, null), (rightOff, 0, null), (rightOff + seen, 1, null), (half - shrink, 1, null), (half, 0, In()), (loop, 0, null)));
        Add(board, _scanBitRightScale, ScaleTransform.ScaleXProperty, Keys((0, 1, null), (half - shrink, 1, null), (half, 0.3, In()), (loop, 0.3, null)));
        Add(board, _scanBitRightScale, ScaleTransform.ScaleYProperty, Keys((0, 1, null), (half - shrink, 1, null), (half, 0.3, In()), (loop, 0.3, null)));
    }

    /// <summary>Breathing: a slow scale of 1.5 %, about 3.2 seconds per breath, for as long as it moves.</summary>
    private static Storyboard BreathingOf(ScaleTransform breath)
    {
        var board = NewStoryboard(BreathFrameRate);
        Add(board, breath, ScaleTransform.ScaleXProperty, new DoubleAnimation(1, 1.015, TimeSpan.FromSeconds(1.6)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut } });
        Add(board, breath, ScaleTransform.ScaleYProperty, new DoubleAnimation(1, 0.985, TimeSpan.FromSeconds(1.6)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut } });
        return board;
    }

    private Storyboard Breathing() => BreathingOf(_breath);

    /// <summary>One blink: the eyes close and open in 0.2 seconds.</summary>
    private Storyboard BlinkStoryboard()
    {
        var board = NewStoryboard(ActionFrameRate);
        foreach (var blink in _blinks)
        {
            var keys = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromSeconds(0.2) };
            keys.KeyFrames.Add(new LinearDoubleKeyFrame(0.12, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(0.1))));
            keys.KeyFrames.Add(new LinearDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(0.2))));
            Add(board, blink, ScaleTransform.ScaleYProperty, keys);
        }
        return board;
    }

    // The sizes of the movements, in the figure's 120 units (48 DIP on screen: times 0.4).
    internal const double LookIdle = 18;
    internal const double LookCalm = 12;
    internal const double TiltIdle = 15;
    internal const double TiltCalm = 10;
    internal const double HopIdle = -28;

    /// <summary>The right eye's height while it winks (as a blink at its closest).</summary>
    internal const double WinkClosed = 0.12;

    /// <summary>One action's storyboard: it ends where it started, so a stopped action leaves the still pose.</summary>
    internal Storyboard ActionStoryboard(MascotAction action)
    {
        var board = NewStoryboard(ActionFrameRate);
        var length = action == MascotAction.Bounce ? MascotBrain.BounceLength : MascotBrain.ActionLength;
        DoubleAnimationUsingKeyFrames Keys(params (double Seconds, double Value)[] frames)
        {
            var keys = new DoubleAnimationUsingKeyFrames { Duration = length };
            foreach (var (seconds, value) in frames)
            {
                keys.KeyFrames.Add(new EasingDoubleKeyFrame(value, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(seconds)), new SineEase { EasingMode = EasingMode.EaseInOut }));
            }
            return keys;
        }
        ObjectAnimationUsingKeyFrames Show(params (double Seconds, Visibility Value)[] frames)
        {
            var keys = new ObjectAnimationUsingKeyFrames { Duration = length };
            foreach (var (seconds, value) in frames)
            {
                keys.KeyFrames.Add(new DiscreteObjectKeyFrame(value, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(seconds))));
            }
            return keys;
        }
        // Happy eyes for a moment while it rests (done has them already).
        void HappyEyes(double until)
        {
            if (Mood != HelperMood.Idle) { return; }
            Add(board, _idleEyes, VisibilityProperty, Show((0, Visibility.Collapsed), (until, Visibility.Visible)));
            Add(board, _smileEyes, VisibilityProperty, Show((0, Visibility.Visible), (until, Visibility.Collapsed)));
        }
        // Big enough to see at 48 of its 120 units while the user reads elsewhere, and quick to
        // start (0.2 s in); while it asks for attention or shows an error its look and tilt are about
        // two thirds of that, so the calm set stays calm.
        var calm = Mood is HelperMood.Attention or HelperMood.Error;
        switch (action)
        {
            case MascotAction.LookLeft:
            case MascotAction.LookRight:
                var side = (action == MascotAction.LookLeft ? -1 : 1) * (calm ? LookCalm : LookIdle);
                foreach (var look in _looks) { Add(board, look, TranslateTransform.XProperty, Keys((0.2, side), (1.2, side), (1.6, 0))); }
                break;
            case MascotAction.Wave:
                Add(board, _wave, RotateTransform.AngleProperty, Keys((0.2, -35), (0.6, 30), (1.0, -22), (1.4, 0), (1.6, 0)));
                break;
            case MascotAction.Tilt:
                var angle = calm ? TiltCalm : TiltIdle;
                Add(board, _tilt, RotateTransform.AngleProperty, Keys((0.25, angle), (1.1, angle), (1.6, 0)));
                break;
            case MascotAction.Bounce:
                Add(board, _hop, TranslateTransform.YProperty, Keys((0.2, -20), (0.6, 0)));
                break;
            case MascotAction.Hop:
                Add(board, _hop, TranslateTransform.YProperty, Keys((0.2, HopIdle), (0.45, 0), (0.65, -12), (0.9, 0), (1.6, 0)));
                break;
            case MascotAction.BitHop:
                Add(board, _bitHop, TranslateTransform.YProperty, Keys((0.3, -30), (0.7, 0), (0.9, -8), (1.1, 0), (1.6, 0)));
                break;
            case MascotAction.SquashJump:
                // Squash, jump stretched, squash as it lands, back: the whole body, from its feet.
                Add(board, _squash, ScaleTransform.ScaleXProperty, Keys((0.15, 1.14), (0.35, 0.9), (0.6, 1.0), (0.72, 1.12), (0.95, 1.0), (1.6, 1.0)));
                Add(board, _squash, ScaleTransform.ScaleYProperty, Keys((0.15, 0.84), (0.35, 1.12), (0.6, 1.0), (0.72, 0.88), (0.95, 1.0), (1.6, 1.0)));
                Add(board, _hop, TranslateTransform.YProperty, Keys((0.15, 0), (0.4, HopIdle), (0.65, 0), (1.6, 0)));
                break;
            case MascotAction.Smile:
                // The eyes turn into happy arcs for a moment, then back.
                Add(board, _idleEyes, VisibilityProperty, Show((0, Visibility.Collapsed), (1.3, Visibility.Visible)));
                Add(board, _smileEyes, VisibilityProperty, Show((0, Visibility.Visible), (1.3, Visibility.Collapsed)));
                break;
            case MascotAction.Tap:
                // Impatient: the bit taps on its head three times (2.5 a second), the eyes up at it.
                Add(board, _bitHop, TranslateTransform.YProperty, Keys((0.2, 8), (0.4, 0), (0.6, 8), (0.8, 0), (1.0, 8), (1.2, 0), (1.6, 0)));
                Add(board, _idleLook, TranslateTransform.XProperty, Keys((0.2, 6), (1.2, 6), (1.6, 0)));
                Add(board, _idleLook, TranslateTransform.YProperty, Keys((0.2, -4), (1.2, -4), (1.6, 0)));
                break;
            case MascotAction.CheckWatch:
                // Impatient: a look down at its wrist, the head tilted, as if at a watch.
                Add(board, _idleLook, TranslateTransform.XProperty, Keys((0.25, -12), (1.1, -12), (1.5, 0), (1.6, 0)));
                Add(board, _idleLook, TranslateTransform.YProperty, Keys((0.25, 9), (1.1, 9), (1.5, 0), (1.6, 0)));
                Add(board, _tilt, RotateTransform.AngleProperty, Keys((0.25, -6), (1.1, -6), (1.5, 0), (1.6, 0)));
                break;
            case MascotAction.Yawn:
                // Bored: the eyes close, the mouth opens wide and the body stretches up a little.
                Add(board, _idleMouth, VisibilityProperty, Show((0, Visibility.Collapsed), (1.5, Visibility.Visible)));
                Add(board, _yawnMouth, VisibilityProperty, Show((0, Visibility.Visible), (1.5, Visibility.Collapsed)));
                Add(board, _yawn, ScaleTransform.ScaleYProperty, Keys((0, 0.3), (0.5, 1), (1.1, 1), (1.5, 0.3), (1.6, 1)));
                foreach (var blink in _blinks) { Add(board, blink, ScaleTransform.ScaleYProperty, Keys((0.4, 0.2), (1.2, 0.2), (1.5, 1), (1.6, 1))); }
                Add(board, _squash, ScaleTransform.ScaleYProperty, Keys((0.5, 1.05), (1.1, 1.05), (1.5, 1), (1.6, 1)));
                break;
            case MascotAction.Doze:
                // Bored: the eyes close and a small "z" floats up and fades.
                foreach (var blink in _blinks) { Add(board, blink, ScaleTransform.ScaleYProperty, Keys((0.2, 0.12), (1.3, 0.12), (1.6, 1))); }
                Add(board, _snooze, OpacityProperty, Keys((0.3, 1), (1.0, 1), (1.4, 0), (1.6, 0)));
                Add(board, _snoozeRise, TranslateTransform.YProperty, Keys((0.3, -2), (1.4, -14), (1.6, 0)));
                Add(board, _snoozeRise, TranslateTransform.XProperty, Keys((0.3, 0), (1.4, 4), (1.6, 0)));
                break;
            case MascotAction.HappyHop:
                // A click: a hop, with happy eyes while it rests (done has them already).
                Add(board, _hop, TranslateTransform.YProperty, Keys((0.2, HopIdle), (0.45, 0), (0.65, -12), (0.9, 0), (1.6, 0)));
                HappyEyes(1.3);
                break;
            case MascotAction.Spin:
                // A click: it turns around once (narrowing to its side and back, mirrored on the way), with a small hop.
                Add(board, _turn, ScaleTransform.ScaleXProperty, Keys((0.55, -1), (1.1, 1), (1.6, 1)));
                Add(board, _hop, TranslateTransform.YProperty, Keys((0.3, -10), (0.6, 0), (1.6, 0)));
                break;
            case MascotAction.Wink:
                // A click: the right eye closes for a moment, the head tilted a little.
                Add(board, _wink, ScaleTransform.ScaleYProperty, Keys((0.15, WinkClosed), (0.9, WinkClosed), (1.1, 1), (1.6, 1)));
                Add(board, _tilt, RotateTransform.AngleProperty, Keys((0.2, 6), (1.0, 6), (1.4, 0), (1.6, 0)));
                break;
            case MascotAction.BitBounce:
                // A click: the bit drops onto its head, bounces up twice, lower each time, and settles.
                Add(board, _bitHop, TranslateTransform.YProperty, Keys((0.15, -8), (0.35, 8), (0.6, -20), (0.85, 8), (1.05, -8), (1.25, 0), (1.6, 0)));
                break;
            case MascotAction.Stretch:
                // A click: a happy squash and stretch in place, from its feet.
                Add(board, _squash, ScaleTransform.ScaleXProperty, Keys((0.25, 1.12), (0.6, 0.92), (0.95, 1.04), (1.2, 1.0), (1.6, 1.0)));
                Add(board, _squash, ScaleTransform.ScaleYProperty, Keys((0.25, 0.86), (0.6, 1.12), (0.95, 0.97), (1.2, 1.0), (1.6, 1.0)));
                HappyEyes(1.3);
                break;
            case MascotAction.LookAround:
                // A click: a look to one side, then the other, and back (smaller while something is wrong).
                var around = calm ? LookCalm : LookIdle;
                foreach (var look in _looks) { Add(board, look, TranslateTransform.XProperty, Keys((0.2, -around), (0.6, -around), (0.9, around), (1.3, around), (1.6, 0))); }
                break;
            case MascotAction.Heart:
                // A click: a small heart pops in beside its head, rises and fades, with happy eyes.
                Add(board, _heart, OpacityProperty, Keys((0.25, 1), (1.1, 1), (1.4, 0), (1.6, 0)));
                Add(board, _heartPop, ScaleTransform.ScaleXProperty, Keys((0, 0.4), (0.3, 1), (1.6, 1)));
                Add(board, _heartPop, ScaleTransform.ScaleYProperty, Keys((0, 0.4), (0.3, 1), (1.6, 1)));
                Add(board, _heartRise, TranslateTransform.YProperty, Keys((0.25, -2), (1.4, -10), (1.6, 0)));
                HappyEyes(1.3);
                break;
            case MascotAction.Sneeze:
                // A click: the eyes squeeze, the head leans back and jerks forward, and the bit jumps.
                foreach (var blink in _blinks) { Add(board, blink, ScaleTransform.ScaleYProperty, Keys((0.3, 0.12), (0.75, 0.12), (0.95, 1), (1.6, 1))); }
                Add(board, _tilt, RotateTransform.AngleProperty, Keys((0.45, -6), (0.65, 9), (0.95, 0), (1.6, 0)));
                Add(board, _bitHop, TranslateTransform.YProperty, Keys((0.6, 0), (0.8, -18), (1.1, 0), (1.6, 0)));
                break;
            case MascotAction.Nod:
                // A click: the eyes nod twice (2 a second).
                Add(board, _idleLook, TranslateTransform.YProperty, Keys((0.2, 7), (0.45, 0), (0.7, 7), (0.95, 0), (1.6, 0)));
                break;
            case MascotAction.Juggle:
                // A click: the bit goes up to the left, over to the right and back, the eyes following it.
                Add(board, _bitHop, TranslateTransform.XProperty, Keys((0.45, -14), (0.9, 10), (1.3, 0), (1.6, 0)));
                Add(board, _bitHop, TranslateTransform.YProperty, Keys((0.22, -24), (0.45, 0), (0.68, -24), (0.9, 0), (1.1, -12), (1.3, 0), (1.6, 0)));
                Add(board, _idleLook, TranslateTransform.XProperty, Keys((0.45, -8), (0.9, 6), (1.3, 0), (1.6, 0)));
                break;
            case MascotAction.PuzzledTilt:
                // A click while something is wrong: a puzzled tilt the other way, no hop and no happy eyes.
                Add(board, _tilt, RotateTransform.AngleProperty, Keys((0.3, -8), (1.0, -8), (1.4, 0), (1.6, 0)));
                break;
        }
        return board;
    }

    private void StartAction(MascotAction action)
    {
        StopAction();
        _action = ActionStoryboard(action);
        Begin(_action);
    }

    private void StopAction()
    {
        if (_action == null) { return; }
        _action.Stop(this);
        _action.Remove(this);
        _running.Remove(_action);
        _action = null;
    }

    /// <summary>The one-shot timer for the next due moment; stopped while still. Background priority: never ahead of input or layout.</summary>
    private void Schedule(DateTime nowUtc)
    {
        if (!_brain.Moving || _brain.NextDueUtc is not DateTime due)
        {
            _timer?.Stop();
            return;
        }
        if (_timer == null)
        {
            _timer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher);
            _timer.Tick += (_, _) =>
            {
                _timer.Stop();
                Tick(DateTime.UtcNow);
            };
        }
        _timer.Stop();
        var wait = due - nowUtc;
        _timer.Interval = wait > TimeSpan.FromMilliseconds(50) ? wait : TimeSpan.FromMilliseconds(50);
        _timer.Start();
    }

    /// <summary>Every storyboard stopped and removed (the transforms back to the still pose), and nothing scheduled.</summary>
    private void StopAll()
    {
        _timer?.Stop();
        foreach (var board in _running.ToArray())
        {
            board.Stop(this);
            board.Remove(this);
        }
        _running.Clear();
        _action = null;
        _moodBoard = null;
    }

    private void Begin(Storyboard board)
    {
        // Ended storyboards (a blink, a one-time movement) leave the list.
        board.Completed += (_, _) => _running.Remove(board);
        _running.Add(board);
        board.Begin(this, HandoffBehavior.SnapshotAndReplace, isControllable: true);
    }

    private static Storyboard NewStoryboard(int frameRate)
    {
        var board = new Storyboard { FillBehavior = FillBehavior.Stop };
        System.Windows.Media.Animation.Timeline.SetDesiredFrameRate(board, frameRate);
        return board;
    }

    private static void Add(Storyboard board, DependencyObject target, DependencyProperty property, AnimationTimeline animation)
    {
        Storyboard.SetTarget(animation, target);
        Storyboard.SetTargetProperty(animation, new PropertyPath(property));
        board.Children.Add(animation);
    }

    /// <summary>Two eyes (12 x 16, corner radius 3) at the same height; they blink unless <paramref name="blink"/> is false, and look aside.</summary>
    private Canvas Eyes(double left, double top, double right, bool blink = true)
    {
        var eyes = new Canvas();
        eyes.Children.Add(Shape(new Rectangle { Width = 12, Height = 16, RadiusX = 3, RadiusY = 3 }, left, top, "HelperEye"));
        eyes.Children.Add(Shape(new Rectangle { Width = 12, Height = 16, RadiusX = 3, RadiusY = 3 }, right, top, "HelperEye"));
        var look = new TranslateTransform();
        _looks.Add(look);
        var group = new TransformGroup();
        if (blink)
        {
            var scale = new ScaleTransform(1, 1, 0, top + 8);
            _blinks.Add(scale);
            group.Children.Add(scale);
        }
        group.Children.Add(look);
        eyes.RenderTransform = group;
        return eyes;
    }

    private static UIElement Shape(Shape shape, double left, double top, string brush)
    {
        shape.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, brush);
        Canvas.SetLeft(shape, left);
        Canvas.SetTop(shape, top);
        return shape;
    }

    private static UIElement Stroke(Path path, string brush, double thickness)
    {
        path.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, brush);
        path.StrokeThickness = thickness;
        path.StrokeStartLineCap = PenLineCap.Round;
        path.StrokeEndLineCap = PenLineCap.Round;
        path.StrokeLineJoin = PenLineJoin.Round;
        return path;
    }

    /// <summary>
    /// The mascot's automation element: in the raw view only (not a control or content element), so
    /// screen readers and Axe.Windows, which read the control view, never meet it; no name, no children,
    /// never focusable. Its automation ID (the element's name, "Mascot") lets a test find its place.
    /// </summary>
    /// <summary>The custom mascot's image: decorative like the drawn figure, so no automation element of its own.</summary>
    private sealed class DecorativeImage : Image
    {
        protected override AutomationPeer OnCreateAutomationPeer() => null;
    }

    internal sealed class MascotAutomationPeer : FrameworkElementAutomationPeer
    {
        public MascotAutomationPeer(HelperCharacter owner) : base(owner) { }

        protected override bool IsControlElementCore() => false;

        protected override bool IsContentElementCore() => false;

        protected override string GetNameCore() => "";

        protected override string GetClassNameCore() => nameof(HelperCharacter);

        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Image;

        protected override List<AutomationPeer> GetChildrenCore() => null;

        protected override bool IsKeyboardFocusableCore() => false;
    }
}

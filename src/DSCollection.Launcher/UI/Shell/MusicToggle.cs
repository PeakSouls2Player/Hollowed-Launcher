using Godot;

namespace DSCollection.Launcher.UI.Shell;

/// <summary>
/// Home's music switch, top right: a lyre that turns the music on or off (struck through when off), and the volume
/// slider beside it, shown only while the pointer is over the switch or it has focus (a pad).
/// The same <see cref="UiSettings.MusicOn"/> and <see cref="UiSettings.MusicVolume"/> as Settings, Sound.
/// </summary>
public partial class MusicToggle : HBoxContainer
{
    public event Action? Changed;

    readonly UiSettings _ui;
    LyreButton _note = null!;
    HSlider _volume = null!;
    bool _shown;
    double _hideIn = -1;

    public MusicToggle(UiSettings ui) => _ui = ui;

    public MusicToggle() : this(new UiSettings()) { }

    public override void _Ready()
    {
        AddThemeConstantOverride("separation", 12);
        Alignment = AlignmentMode.End;
        _volume = new HSlider { MinValue = 0, MaxValue = 1, Step = 0.01, CustomMinimumSize = new Vector2(160, 0), SizeFlagsVertical = SizeFlags.ShrinkCenter, MouseDefaultCursorShape = CursorShape.PointingHand, Modulate = new Color(1, 1, 1, 0), MouseFilter = MouseFilterEnum.Ignore, FocusMode = FocusModeEnum.None };
        _volume.ValueChanged += v => { _ui.MusicVolume = (float)v; Changed?.Invoke(); };
        _volume.DragEnded += _ => _ui.Save();
        AddChild(_volume);
        _note = new LyreButton { TooltipText = "Music", MouseDefaultCursorShape = CursorShape.PointingHand };
        _note.Pressed += () =>
        {
            _ui.MusicOn = !_ui.MusicOn;
            _ui.Save();
            Sync();
            Changed?.Invoke();
        };
        // On a pad, left and right on the focused note move the volume.
        _note.GuiInput += e =>
        {
            // A click leaves no focus behind, so the slider hides again once the pointer leaves.
            if (e is InputEventMouseButton { Pressed: false }) _note.CallDeferred(Control.MethodName.ReleaseFocus);
            if (!_ui.MusicOn) return;
            if (e.IsActionPressed("ui_left") || e.IsActionPressed("ui_right"))
            {
                _volume.Value += e.IsActionPressed("ui_left") ? -0.05 : 0.05;
                _ui.Save();
                _note.AcceptEvent();
            }
        };
        AddChild(_note);
        // Settings, Sound moves the same values.
        VisibilityChanged += () => { if (IsVisibleInTree()) Sync(); };
        Sync();
    }

    void Sync()
    {
        _note.Off = !_ui.MusicOn;
        _volume.SetValueNoSignal(_ui.MusicVolume);
        _volume.Editable = _ui.MusicOn;
    }

    public override void _Process(double delta)
    {
        bool want = _note.HasFocus() || GetGlobalRect().Grow(8).HasPoint(GetGlobalMousePosition()) && IsVisibleInTree();
        if (want) _hideIn = 0.4;
        else if (_hideIn >= 0) _hideIn -= delta;
        bool show = want || _hideIn > 0;
        if (show == _shown) return;
        _shown = show;
        _volume.MouseFilter = show ? MouseFilterEnum.Stop : MouseFilterEnum.Ignore;
        _volume.CreateTween().TweenProperty(_volume, "modulate:a", show ? (_ui.MusicOn ? 1f : 0.4f) : 0f, 0.2f).SetTrans(Tween.TransitionType.Sine);
    }

    /// <summary>The switch itself: a lyre, drawn; struck through when the music is off.</summary>
    partial class LyreButton : Button
    {
        bool _off;
        public bool Off { get => _off; set { _off = value; QueueRedraw(); } }

        public LyreButton()
        {
            Flat = true;
            CustomMinimumSize = new Vector2(52, 52);
            FocusMode = FocusModeEnum.All;
        }

        public override void _Draw()
        {
            bool lit = IsHovered() || HasFocus();
            // Gold like the nav's rules and diamonds; brighter under the pointer; dimmed and struck through when off.
            var color = _off ? new Color(LauncherTheme.Text, lit ? 0.5f : 0.32f) : lit ? LauncherTheme.Bone : LauncherTheme.Accent;
            var c = Size / 2;
            DrawLyre(c + new Vector2(0.8f, 1.2f), new Color(0, 0, 0, 0.45f));
            DrawLyre(c, color);
            if (_off)
                DrawLine(c + new Vector2(-14, 15), c + new Vector2(14, -15), new Color(LauncherTheme.Bone, lit ? 0.8f : 0.6f), 1.3f, true);
        }

        /// <summary>A lyre in thin line: two arms curling out at the top, a crossbar, a bowl at the foot and four strings.</summary>
        void DrawLyre(Vector2 c, Color color)
        {
            const float w = 1.3f;
            for (int side = -1; side <= 1; side += 2)
            {
                var arm = Bezier(c + new Vector2(side * 5, 14), c + new Vector2(side * 17, 8), c + new Vector2(side * 6, -10), c + new Vector2(side * 13, -16));
                DrawPolyline(arm, color, w, true);
                // The arm's tip turns back in, like a horn.
                DrawPolyline(Bezier(c + new Vector2(side * 13, -16), c + new Vector2(side * 15, -18), c + new Vector2(side * 16, -14), c + new Vector2(side * 14, -13)), color, w, true);
            }
            DrawPolyline(Bezier(c + new Vector2(-5, 14), c + new Vector2(-4, 18), c + new Vector2(4, 18), c + new Vector2(5, 14)), color, w, true);
            DrawLine(c + new Vector2(-10.5f, -9), c + new Vector2(10.5f, -9), color, w, true);
            for (int s = 0; s < 4; s++)
            {
                float x = -4.5f + s * 3f;
                DrawLine(c + new Vector2(x, -9), c + new Vector2(x, 14.5f), new Color(color, color.A * 0.8f), 1f, true);
            }
            // The shell's diamond marker crowns the crossbar.
            DrawColoredPolygon([c + new Vector2(0, -15), c + new Vector2(2.6f, -12), c + new Vector2(0, -9), c + new Vector2(-2.6f, -12)], color);
        }

        static Vector2[] Bezier(Vector2 a, Vector2 b, Vector2 c, Vector2 d, int n = 16)
        {
            var pts = new Vector2[n + 1];
            for (int i = 0; i <= n; i++) pts[i] = a.BezierInterpolate(b, c, d, (float)i / n);
            return pts;
        }
        public override void _Notification(int what)
        {
            if (what is (int)NotificationMouseEnter or (int)NotificationMouseExit or (int)NotificationFocusEnter or (int)NotificationFocusExit)
                QueueRedraw();
        }
    }
}

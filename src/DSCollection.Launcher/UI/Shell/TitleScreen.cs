using Godot;

namespace DSCollection.Launcher.UI.Shell;

/// <summary>
/// The opening: the world burns in out of black, the logotype rises, "Press any button" breathes. Any key, click or
/// pad button continues. Skippable in Settings.
/// </summary>
public partial class TitleScreen : Control
{
    public event Action? Continued;

    Control _logo = null!;
    SunEmblem _sun = null!;
    const float SunSize = 500;
    Label _prompt = null!;
    bool _ready, _done;

    public override void _Ready()
    {
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        MouseFilter = MouseFilterEnum.Stop;
        FocusMode = FocusModeEnum.All;

        // The Collection's sun (the launcher's icon) behind the wordmark: large, in worn gold and faint, a sigil in the
        // haze rather than a logo, the way the games set a mark behind their title. It breathes with the prompt.
        _sun = new SunEmblem { Colour = 0.22f, Strength = 0.26f, Modulate = new Color(1, 1, 1, 0) };
        _sun.AnchorLeft = _sun.AnchorRight = 0.5f;
        _sun.AnchorTop = _sun.AnchorBottom = 0.5f;
        _sun.OffsetLeft = -SunSize / 2; _sun.OffsetRight = SunSize / 2;
        _sun.OffsetTop = -SunSize / 2 - 150; _sun.OffsetBottom = SunSize / 2 - 150;
        AddChild(_sun);

        var center = new CenterContainer { AnchorRight = 1, AnchorBottom = 1, MouseFilter = MouseFilterEnum.Ignore };
        AddChild(center);
        var col = Ui.VBox(6);
        col.Alignment = BoxContainer.AlignmentMode.Center;
        col.MouseFilter = MouseFilterEnum.Ignore;
        center.AddChild(col);

        var dark = new Label { Text = "DARK SOULS", HorizontalAlignment = HorizontalAlignment.Center };
        dark.AddThemeFontOverride("font", LauncherTheme.Wordmark);
        dark.SetMeta("keep_caps", true);
        dark.AddThemeFontSizeOverride("font_size", 92);
        dark.AddThemeColorOverride("font_color", LauncherTheme.Bone);
        dark.AddThemeColorOverride("font_shadow_color", new Color(0, 0, 0, 0.75f));
        dark.AddThemeConstantOverride("shadow_offset_y", 4);
        dark.AddThemeConstantOverride("shadow_outline_size", 18);
        col.AddChild(dark);

        var ruleRow = new CenterContainer();
        ruleRow.AddChild(Ui.Rule(520, jewel: true));
        col.AddChild(ruleRow);

        var sub = new Label { Text = "HOLLOWED COLLECTION", HorizontalAlignment = HorizontalAlignment.Center };
        sub.AddThemeFontOverride("font", LauncherTheme.WordmarkWide);
        sub.SetMeta("keep_caps", true);
        sub.AddThemeFontSizeOverride("font_size", 24);
        sub.AddThemeColorOverride("font_color", LauncherTheme.Accent);
        col.AddChild(sub);

        var worlds = new Label { Text = "Lordran  ·  Drangleic  ·  Lothric", HorizontalAlignment = HorizontalAlignment.Center };
        worlds.AddThemeFontOverride("font", LauncherTheme.DisplayWide);
        worlds.AddThemeFontSizeOverride("font_size", 17);
        worlds.AddThemeColorOverride("font_color", LauncherTheme.TextDim);
        col.AddChild(Ui.Margin(worlds, 0, 18, 0, 0));
        _logo = col;

        _prompt = new Label { Text = "Press any button", HorizontalAlignment = HorizontalAlignment.Center, AnchorLeft = 0, AnchorRight = 1, AnchorTop = 1, AnchorBottom = 1, OffsetTop = -150, OffsetBottom = -110 };
        _prompt.AddThemeFontOverride("font", LauncherTheme.DisplayWide);
        _prompt.AddThemeFontSizeOverride("font_size", 20);
        _prompt.AddThemeColorOverride("font_color", LauncherTheme.Text);
        _prompt.Modulate = new Color(1, 1, 1, 0);
        AddChild(_prompt);

        var version = new Label { Text = $"v{LauncherRoot.CollectionVersion}", ThemeTypeVariation = "DimLabel", AnchorLeft = 1, AnchorRight = 1, AnchorTop = 1, AnchorBottom = 1, OffsetLeft = -200, OffsetTop = -40, OffsetRight = -24, OffsetBottom = -16, HorizontalAlignment = HorizontalAlignment.Right };
        AddChild(version);

        _logo.Modulate = new Color(1, 1, 1, 0);
        // The sun rises first, then the name over it.
        CreateTween().TweenProperty(_sun, "modulate:a", 1f, Accessibility.Seconds(2.4f)).SetTrans(Tween.TransitionType.Sine).SetDelay(0.3);
        var t = CreateTween();
        t.TweenInterval(0.9);
        t.TweenProperty(_logo, "modulate:a", 1f, Accessibility.Seconds(1.8f)).SetTrans(Tween.TransitionType.Sine);
        t.TweenCallback(Callable.From(() =>
        {
            _ready = true;
            var pulse = CreateTween().SetLoops();
            pulse.TweenProperty(_prompt, "modulate:a", 1f, 1.4f).SetTrans(Tween.TransitionType.Sine);
            pulse.TweenProperty(_prompt, "modulate:a", 0.25f, 1.4f).SetTrans(Tween.TransitionType.Sine);
        }));
        GrabFocus();
    }

    public override void _GuiInput(InputEvent e) => TryContinue(e);

    public override void _UnhandledInput(InputEvent e) => TryContinue(e);

    /// <summary>Gone at once, as if a button was pressed (the launcher coming up over a running game).</summary>
    public void Dismiss()
    {
        if (_done) return;
        Finish();
        Modulate = new Color(1, 1, 1, 0);
    }

    void TryContinue(InputEvent e)
    {
        bool press = e is InputEventKey { Pressed: true, Echo: false } or InputEventMouseButton { Pressed: true } or InputEventJoypadButton { Pressed: true };
        if (!press || _done) return;
        AcceptEvent();
        Finish();
    }

    void Finish()
    {
        if (!_ready)
        {
            // First press during the fade-in just finishes it.
            _logo.Modulate = Colors.White;
            _sun.Modulate = Colors.White;
            _ready = true;
        }
        _done = true;
        Continued?.Invoke();
        var t = CreateTween().SetParallel();
        t.TweenProperty(this, "modulate:a", 0f, Accessibility.Seconds(0.7f)).SetTrans(Tween.TransitionType.Sine);
        t.TweenProperty(_logo, "scale", new Vector2(1.04f, Accessibility.Seconds(1.04f)), 0.7f);
        _logo.PivotOffset = _logo.Size / 2;
        t.Chain().TweenCallback(Callable.From(QueueFree));
    }
}

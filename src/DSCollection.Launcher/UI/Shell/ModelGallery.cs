using DSCollection.Launcher.UI.Render;
using DSCollection.Launcher.UI.Shell.Pad;
using Godot;

namespace DSCollection.Launcher.UI.Shell;

/// <summary>
/// An item's 3D model over the page it was opened from (Character &gt; Inventory): the Codex's stage
/// (<see cref="CharacterView"/>, drag or right stick to turn, wheel or stick to zoom, the Codex's caption) on a dimmed
/// backdrop, the item's name and world above it. Opens with a short fade and scale; B, Esc, R3 or Back closes it the
/// same way and the page under it, which never changed, takes focus back.
/// </summary>
public sealed partial class ModelGallery : Control, IPadStick
{
    const float InSeconds = 0.2f, OutSeconds = 0.14f;

    readonly string _title, _subtitle;
    readonly Color _accent;
    readonly Func<Task<CodexModelAssets.ItemModel?>> _load;
    ColorRect _dim = null!;
    Control _panel = null!;
    CharacterView _stage = null!;
    Label _caption = null!;
    Button _back = null!;
    bool _closing;

    /// <summary>Raised once, when the gallery is gone (after the fade, or at once when the page hides).</summary>
    public event Action? Closed;

    /// <summary>The control a pad lands on while the gallery is open.</summary>
    public Control PadFocus => _back;

    ModelGallery(string title, string subtitle, Color accent, Func<Task<CodexModelAssets.ItemModel?>> load)
    {
        _title = title;
        _subtitle = subtitle;
        _accent = accent;
        _load = load;
    }

    /// <summary>Opens a gallery over <paramref name="host"/> (it fills the host) showing what <paramref name="load"/> brings.</summary>
    public static ModelGallery Open(Control host, string title, string subtitle, Color accent, Func<Task<CodexModelAssets.ItemModel?>> load)
    {
        var gallery = new ModelGallery(title, subtitle, accent, load);
        host.AddChild(gallery);
        return gallery;
    }

    public override void _Ready()
    {
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        MouseFilter = MouseFilterEnum.Stop;

        _dim = new ColorRect { Color = new Color(0.015f, 0.014f, 0.02f, 0.84f), MouseFilter = MouseFilterEnum.Stop };
        _dim.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        _dim.GuiInput += e =>
        {
            // A click on the backdrop, outside the stage, closes like Back.
            if (e is InputEventMouseButton { ButtonIndex: MouseButton.Left, Pressed: true }) Close();
        };
        AddChild(_dim);

        var frame = Ui.Margin(new Control { MouseFilter = MouseFilterEnum.Ignore }, 72, 36, 72, 30);
        frame.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        frame.MouseFilter = MouseFilterEnum.Ignore;
        frame.GetChild(0).QueueFree();
        AddChild(frame);

        // Opaque, unlike the page's translucent cards: the grid must not show through behind the model.
        var panel = new PanelContainer { MouseFilter = MouseFilterEnum.Stop };
        panel.AddThemeStyleboxOverride("panel", new StyleBoxFlat
        {
            BgColor = new Color("14120e"), BorderColor = new Color(LauncherTheme.Accent, 0.32f), BorderWidthTop = 1, BorderWidthBottom = 1,
            BorderWidthLeft = 1, BorderWidthRight = 1, CornerRadiusTopLeft = 3, CornerRadiusTopRight = 3, CornerRadiusBottomLeft = 3,
            CornerRadiusBottomRight = 3, ShadowColor = new Color(0, 0, 0, 0.6f), ShadowSize = 24,
        });
        _panel = panel;
        frame.AddChild(panel);
        var col = Ui.VBox(8);
        panel.AddChild(Ui.Margin(col, 22, 16, 22, 14));

        var name = Ui.Label(_title, "HeaderMedium");
        name.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        col.AddChild(name);
        var sub = Ui.Label(_subtitle, "Caption");
        sub.AddThemeColorOverride("font_color", _accent);
        col.AddChild(sub);
        col.AddChild(Ui.Rule(420, jewel: true));

        _stage = new CharacterView();
        col.AddChild(_stage);
        // The size line under the stage, not on it: a tall piece (a chest, a greatsword) would run into it.
        _caption = Ui.Label("", "Caption", HorizontalAlignment.Center);
        col.AddChild(_caption);

        var foot = Ui.HBox(10);
        var hint = Ui.Label("Drag or right stick to turn  ·  wheel to zoom  ·  double-click to reset", "DimLabel");
        hint.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        foot.AddChild(hint);
        foot.AddChild(new PadGlyph(PadButton.B));
        _back = new Button { Text = "BACK", FocusMode = FocusModeEnum.All, CustomMinimumSize = new Vector2(120, 0), TooltipText = "Back to the inventory (B, Esc)" };
        _back.AddThemeFontSizeOverride("font_size", 15);
        _back.Pressed += Close;
        // The one control here: the d-pad stays on it rather than wandering onto the page underneath.
        var self = new NodePath(".");
        _back.FocusNeighborLeft = _back.FocusNeighborRight = _back.FocusNeighborTop = _back.FocusNeighborBottom = self;
        _back.FocusNext = _back.FocusPrevious = self;
        foot.AddChild(_back);
        col.AddChild(foot);

        // Leaving the page (a tab or section switch) takes the gallery with it.
        VisibilityChanged += () => { if (!IsVisibleInTree()) Finish(); };

        // In: the backdrop fades, the stage rises out of a slight scale.
        _dim.Modulate = new Color(1, 1, 1, 0);
        _panel.Modulate = new Color(1, 1, 1, 0);
        Callable.From(() =>
        {
            if (!IsInstanceValid(this) || _closing) return;
            _panel.PivotOffset = _panel.Size / 2;
            _panel.Scale = new Vector2(0.96f, 0.96f);
            var tween = CreateTween().SetParallel().SetTrans(Tween.TransitionType.Cubic).SetEase(Tween.EaseType.Out);
            tween.TweenProperty(_dim, "modulate:a", 1f, InSeconds);
            tween.TweenProperty(_panel, "modulate:a", 1f, InSeconds);
            tween.TweenProperty(_panel, "scale", Vector2.One, InSeconds);
            _back.GrabFocus();
        }).CallDeferred();

        Load();
    }

    async void Load()
    {
        _stage.SetStatus("Loading model…");
        CodexModelAssets.ItemModel? model = null;
        try { model = await _load(); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            GD.PushWarning($"Model for {_title}: {ex.Message}");
        }
        if (!IsInstanceValid(this) || _closing) return;
        // The stage frames the item to its size: give it a laid-out frame first.
        await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        if (!IsInstanceValid(this) || _closing) return;
        if (model == null) _stage.SetStatus("No 3D model for this item in your game data.");
        else
        {
            _stage.ShowItem(model.Part, "");
            _caption.Text = CodexModelAssets.Caption(model, hint: false);
        }
    }

    /// <summary>Fades out (input goes through at once), then <see cref="Closed"/> fires and it frees itself.</summary>
    public void Close()
    {
        if (_closing) return;
        _closing = true;
        MouseFilter = MouseFilterEnum.Ignore;
        _dim.MouseFilter = MouseFilterEnum.Ignore;
        _panel.MouseFilter = MouseFilterEnum.Ignore;
        _stage.MouseFilter = MouseFilterEnum.Ignore;
        _panel.PivotOffset = _panel.Size / 2;
        var tween = CreateTween().SetParallel().SetTrans(Tween.TransitionType.Cubic).SetEase(Tween.EaseType.In);
        tween.TweenProperty(_dim, "modulate:a", 0f, OutSeconds);
        tween.TweenProperty(_panel, "modulate:a", 0f, OutSeconds);
        tween.TweenProperty(_panel, "scale", new Vector2(0.97f, 0.97f), OutSeconds);
        // Focus goes back as the fade ends, so the focus frame does not show through the fading panel.
        tween.Chain().TweenCallback(Callable.From(Finish));
    }

    /// <summary>Gone: <see cref="Closed"/>, then freed (at the end of the fade, or at once when the page went away).</summary>
    void Finish()
    {
        if (!IsInstanceValid(this) || IsQueuedForDeletion()) return;
        _closing = true;
        Closed?.Invoke();
        Closed = null;
        QueueFree();
    }

    public override void _UnhandledInput(InputEvent e)
    {
        if (_closing || !IsVisibleInTree()) return;
        if (e.IsActionPressed("ui_cancel") || e is InputEventJoypadButton { ButtonIndex: JoyButton.RightStick, Pressed: true })
        {
            Close();
            GetViewport().SetInputAsHandled();
        }
        // Modal: the page's X and Y (category, equip) wait until the gallery is closed.
        else if (e.IsActionPressed("pad_x") || e.IsActionPressed("pad_y")) GetViewport().SetInputAsHandled();
    }

    // The stage reads the right stick itself (turn and zoom); the page under the gallery must not scroll with it.
    public void PadStick(Vector2 stick, float delta) { }
}

using DSCollection.Core.Saves;
using DSCollection.Launcher.Model;
using Godot;

namespace DSCollection.Launcher.UI.Shell;

/// <summary>
/// "Choose your character": the card that makes one of the DS3 Collection save's characters the shared character.
/// Comes up when there is no shared character yet and that save holds at least one (typically right after the first
/// trip to Lothric, where the player made it). One row per character; A on a row chooses it, B or Later closes the
/// card until the next return from a game. Modal while it is up, like the welcome-back card.
/// </summary>
public partial class ChooseCharacterCard : Control
{
    /// <summary>The player picked a slot of the save. The owner makes it the character and calls <see cref="Done"/> or <see cref="Failed"/>.</summary>
    public event Action<CharacterSummary>? Chosen;
    /// <summary>"Make a new one": the owner closes the card and opens the launcher's character creator.</summary>
    public event Action? CreateRequested;
    /// <summary>"From another world": the owner closes the card and opens <see cref="BringInCard"/> (DS1, DS2 or Classic characters).</summary>
    public event Action? BringInRequested;
    /// <summary>The card closed without a choice (Later, B, Esc) or after one was made.</summary>
    public event Action? Closed;

    public bool ReduceMotion { get; set; }

    Control _panel = null!;
    VBoxContainer _rows = null!;
    Label _status = null!;
    Button _later = null!;
    readonly List<Button> _foot = [];
    bool _closing, _busy;

    public override void _Ready()
    {
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        MouseFilter = MouseFilterEnum.Stop;
        Visible = false;

        AddChild(new Scrim(0.82f));
        var center = new CenterContainer { AnchorRight = 1, AnchorBottom = 1, MouseFilter = MouseFilterEnum.Ignore };
        AddChild(center);
        var card = new PanelContainer { ThemeTypeVariation = "Card", CustomMinimumSize = new Vector2(720, 0) };
        _panel = card;
        center.AddChild(card);
        var col = Ui.VBox(8);
        card.AddChild(Ui.Margin(col, 22, 16, 22, 12));

        col.AddChild(Ui.Label("CROSS MODE  ·  YOUR SHARED CHARACTER", "Caption", HorizontalAlignment.Center));
        var heading = new Label { Text = "CHOOSE YOUR CHARACTER", HorizontalAlignment = HorizontalAlignment.Center };
        heading.AddThemeFontOverride("font", LauncherTheme.DisplayWide);
        heading.AddThemeFontSizeOverride("font_size", 30);
        heading.AddThemeColorOverride("font_color", LauncherTheme.Bone);
        col.AddChild(heading);
        var sub = Ui.Label("Who carries their souls, gear and spells into Drangleic and Lordran? The one you choose becomes the character of all three worlds. The others stay in Lothric as they are.", "ItalicLabel", HorizontalAlignment.Center);
        sub.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        sub.CustomMinimumSize = new Vector2(640, 0);
        col.AddChild(sub);
        var rule = new CenterContainer();
        rule.AddChild(Ui.Rule(460, jewel: true));
        col.AddChild(rule);

        _rows = Ui.VBox(6);
        col.AddChild(Ui.Margin(_rows, 0, 4, 0, 4));

        _status = Ui.Label("", "DimLabel", HorizontalAlignment.Center);
        _status.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _status.Visible = false;
        col.AddChild(_status);

        var foot = Ui.HBox(16);
        foot.Alignment = BoxContainer.AlignmentMode.Center;
        _later = new Button { Text = "LATER", ThemeTypeVariation = "NavButton", MouseDefaultCursorShape = CursorShape.PointingHand };
        _later.Pressed += Close;
        var create = new Button { Text = "MAKE A NEW ONE", ThemeTypeVariation = "NavButton", MouseDefaultCursorShape = CursorShape.PointingHand,
            TooltipText = "Create a new hero here in the launcher instead" };
        create.Pressed += () => { if (!_busy) { Close(); CreateRequested?.Invoke(); } };
        var bring = new Button { Text = "FROM ANOTHER WORLD", ThemeTypeVariation = "NavButton", MouseDefaultCursorShape = CursorShape.PointingHand,
            TooltipText = "Bring in a character from Lordran, Drangleic or a Classic save" };
        bring.Pressed += () => { if (!_busy) { Close(); BringInRequested?.Invoke(); } };
        foot.AddChild(create);
        foot.AddChild(bring);
        foot.AddChild(_later);
        _foot.AddRange([create, bring, _later]);
        col.AddChild(Ui.Margin(foot, 0, 6, 0, 0));
    }

    /// <summary>Shows the save's characters (those with a problem are listed but cannot be chosen).</summary>
    public void Open(IReadOnlyList<CharacterSummary> characters)
    {
        _closing = _busy = false;
        _status.Visible = false;
        foreach (var child in _rows.GetChildren()) child.QueueFree();
        Button? first = null;
        foreach (var c in characters)
        {
            var row = Row(c);
            _rows.AddChild(row);
            if (!row.Disabled) first ??= row;
        }
        Visible = true;
        Modulate = new Color(1, 1, 1, 0);
        var tween = CreateTween().SetParallel();
        tween.TweenProperty(this, "modulate:a", 1f, ReduceMotion ? 0.15f : 0.45f).SetTrans(Tween.TransitionType.Sine);
        if (!ReduceMotion)
        {
            _panel.PivotOffset = _panel.Size / 2;
            _panel.Scale = new Vector2(0.97f, 0.97f);
            tween.TweenProperty(_panel, "scale", Vector2.One, 0.5f).SetTrans(Tween.TransitionType.Cubic).SetEase(Tween.EaseType.Out);
        }
        (first ?? _later).CallDeferred(Control.MethodName.GrabFocus);
    }

    Button Row(CharacterSummary c)
    {
        var bits = new List<string>();
        if (c.StartingClass is { Length: > 0 } cls) bits.Add(cls);
        bits.Add($"Soul Level {c.SoulLevel}");
        if (c.PlayTimeSeconds is int t) bits.Add(Roster.PlayTime(t));
        var b = new Button
        {
            ThemeTypeVariation = "SlotButton", CustomMinimumSize = new Vector2(0, 64), Alignment = HorizontalAlignment.Left,
            MouseDefaultCursorShape = CursorShape.PointingHand, Disabled = c.Problem != null, FocusMode = FocusModeEnum.All,
            TooltipText = c.Problem ?? "",
        };
        var inner = Ui.HBox(14);
        inner.MouseFilter = MouseFilterEnum.Ignore;
        inner.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        inner.OffsetLeft = 18;
        inner.OffsetRight = -18;
        var text = Ui.VBox(0);
        text.MouseFilter = MouseFilterEnum.Ignore;
        text.Alignment = BoxContainer.AlignmentMode.Center;
        text.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        var name = Ui.Label(c.Name.Length > 0 ? c.Name : "Unnamed", "HeaderSmall");
        name.AddThemeFontSizeOverride("font_size", 22);
        name.AddThemeColorOverride("font_color", c.Problem == null ? LauncherTheme.Bone : LauncherTheme.TextDim);
        text.AddChild(name);
        text.AddChild(Ui.Label(c.Problem ?? string.Join("  ·  ", bits), "DimLabel"));
        inner.AddChild(text);
        var slot = Ui.Label($"SLOT {c.MenuPosition}", "Caption", HorizontalAlignment.Right);
        slot.SizeFlagsVertical = SizeFlags.ShrinkCenter;
        inner.AddChild(slot);
        b.AddChild(inner);
        b.Pressed += () =>
        {
            if (_busy || _closing) return;
            _busy = true;
            _status.Text = $"Making {c.Name} the shared character…";
            _status.RemoveThemeColorOverride("font_color");
            _status.Visible = true;
            Chosen?.Invoke(c);
        };
        return b;
    }

    /// <summary>The choice was made: say so briefly, then close.</summary>
    public void Done(string name)
    {
        _status.Text = $"{name} now travels between all three worlds.";
        _status.AddThemeColorOverride("font_color", LauncherTheme.Accent);
        GetTree().CreateTimer(ReduceMotion ? 0.6 : 1.4).Timeout += Close;
    }

    /// <summary>The choice was refused (e.g. a game is running): show why and let the player try again.</summary>
    public void Failed(string why)
    {
        _busy = false;
        _status.Text = why;
        _status.AddThemeColorOverride("font_color", LauncherTheme.Danger);
        _status.Visible = true;
    }

    void Close()
    {
        if (_closing || !Visible) return;
        _closing = true;
        var t = CreateTween();
        t.TweenProperty(this, "modulate:a", 0f, ReduceMotion ? 0.1f : 0.25f);
        t.TweenCallback(Callable.From(() =>
        {
            Visible = false;
            Closed?.Invoke();
        }));
    }

    public override void _Input(InputEvent e)
    {
        if (!Visible || _closing || e is InputEventMouse) return;
        // Modal: A/Enter press the focused row (the GUI does that), up/down move, B/Esc close.
        if (e.IsActionPressed("ui_cancel")) { if (!_busy) Close(); }
        else if (e.IsActionPressed("ui_accept"))
        {
            if (GetViewport().GuiGetFocusOwner() is not Button { } b || !IsAncestorOf(b)) _later.GrabFocus();
            return;
        }
        else if (e.IsActionPressed("ui_up") || e.IsActionPressed("ui_down") || e.IsActionPressed("ui_left") || e.IsActionPressed("ui_right"))
        {
            Move(e.IsActionPressed("ui_up") || e.IsActionPressed("ui_left") ? -1 : 1);
        }
        else if (!e.IsPressed()) return;
        GetViewport().SetInputAsHandled();
    }

    void Move(int step)
    {
        var all = _rows.GetChildren().OfType<Button>().Where(b => !b.Disabled).Cast<Control>().Concat(_foot).ToList();
        int at = all.IndexOf(GetViewport().GuiGetFocusOwner());
        all[((at < 0 ? 0 : at + step) % all.Count + all.Count) % all.Count].GrabFocus();
    }
}

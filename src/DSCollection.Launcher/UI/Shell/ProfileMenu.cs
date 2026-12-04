using Godot;

namespace DSCollection.Launcher.UI.Shell;

/// <summary>
/// The list that drops from the top bar's profile: every character to choose from, the one in play marked, each other one
/// a row to switch to. A framed plate like the games' own small menus, under the profile and flush with its right edge.
/// A click outside, B or Esc closes it. The root fills it and does the switch (LauncherRoot.Profile.cs).
/// </summary>
public partial class ProfileMenu : Control
{
    /// <summary>One character in the list. <paramref name="Why"/>: why it cannot be chosen now (a game is running), or null.</summary>
    public sealed record Row(string Id, string Name, string Detail, bool Active, string? Why = null);

    /// <summary>A character other than the one in play was chosen.</summary>
    public event Action<string>? Chosen;

    /// <summary>"Manage characters": Settings, Characters.</summary>
    public event Action? ManagePressed;

    PanelContainer _card = null!;
    VBoxContainer _rows = null!;
    Label _heading = null!, _note = null!;
    Tween? _fade;
    readonly Dictionary<string, TextureRect> _faces = new();

    /// <summary>The face of the row with this id, when its picture is ready (or was kept from before).</summary>
    public void SetPicture(string id, Texture2D? picture)
    {
        if (_faces.TryGetValue(id, out var face) && IsInstanceValid(face)) face.Texture = picture;
    }

    public bool IsOpen => Visible;

    public override void _Ready()
    {
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        // The whole window takes the click that closes it; the page under it is not pressed by the same click.
        MouseFilter = MouseFilterEnum.Stop;
        Visible = false;
        _card = new PanelContainer { CustomMinimumSize = new Vector2(340, 0) };
        _card.AddThemeStyleboxOverride("panel", MenuStyle.Panel(0.97f, true, 16));
        AddChild(_card);
        var col = Ui.VBox(6);
        _card.AddChild(col);
        _heading = Ui.Label("", "Caption");
        _heading.AddThemeColorOverride("font_color", LauncherTheme.Accent);
        col.AddChild(_heading);
        col.AddChild(Ui.Rule(300));
        _rows = Ui.VBox(2);
        col.AddChild(_rows);
        _note = Ui.Label("", "DimLabel");
        _note.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _note.CustomMinimumSize = new Vector2(300, 0);
        col.AddChild(_note);
        col.AddChild(Ui.Rule(300));
        var manage = new Button { Text = "Manage characters", ThemeTypeVariation = "NavButton", Alignment = HorizontalAlignment.Left, MouseDefaultCursorShape = CursorShape.PointingHand, TooltipText = "Settings, Characters: bring a character in, or see every one kept here." };
        manage.AddThemeFontSizeOverride("font_size", 13);
        manage.Pressed += () => { Close(); ManagePressed?.Invoke(); };
        col.AddChild(manage);
    }

    /// <summary>Opens the list under <paramref name="under"/> (the profile's rectangle on screen).</summary>
    public void Open(Rect2 under, string heading, IReadOnlyList<Row> rows, string note)
    {
        _heading.Text = heading;
        _note.Text = note;
        _note.Visible = note.Length > 0;
        foreach (var c in _rows.GetChildren()) { _rows.RemoveChild(c); c.QueueFree(); }
        _faces.Clear();
        Button? first = null;
        foreach (var row in rows)
        {
            var b = RowButton(row);
            _rows.AddChild(b);
            if (row.Active || first == null) first = b;
        }
        if (rows.Count == 0) _rows.AddChild(Ui.Label("No character yet.", "DimLabel"));
        Visible = true;
        Modulate = new Color(1, 1, 1, 0);
        _fade?.Kill();
        _fade = CreateTween();
        _fade.TweenProperty(this, "modulate:a", 1f, Accessibility.Seconds(0.14f));
        // Under the profile, its right edge on the profile's; kept inside the window.
        _card.ResetSize();
        var local = GetGlobalTransform().AffineInverse() * under.Position;
        var size = _card.GetCombinedMinimumSize();
        float x = Mathf.Clamp(local.X + under.Size.X - size.X, 12, Mathf.Max(12, Size.X - size.X - 12));
        _card.Position = new Vector2(x, local.Y + under.Size.Y + 10);
        first?.CallDeferred(Control.MethodName.GrabFocus);
    }

    Button RowButton(Row row)
    {
        bool can = !row.Active && row.Why == null;
        var b = new Button
        {
            CustomMinimumSize = new Vector2(360, 60), Disabled = row.Why != null && !row.Active,
            MouseDefaultCursorShape = can ? CursorShape.PointingHand : CursorShape.Arrow,
            TooltipText = row.Active ? "The character you are playing." : row.Why ?? $"Play {row.Name}. Your current character is kept and you can switch back.",
        };
        b.AddThemeStyleboxOverride("normal", new StyleBoxEmpty());
        b.AddThemeStyleboxOverride("disabled", new StyleBoxEmpty());
        b.AddThemeStyleboxOverride("pressed", MenuStyle.RowGlow(1f));
        b.AddThemeStyleboxOverride("hover", MenuStyle.RowGlow(0.6f));
        b.AddThemeStyleboxOverride("hover_pressed", MenuStyle.RowGlow(1f));
        b.AddThemeStyleboxOverride("focus", MenuStyle.RowGlow(0.85f));
        var line = Ui.HBox(10);
        line.MouseFilter = MouseFilterEnum.Ignore;
        line.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        line.OffsetLeft = 8;
        line.OffsetRight = -8;
        // The character's face (ProfilePortrait), in the same small frame as the bar's; the one in play has the gold line.
        var frame = new PanelContainer { CustomMinimumSize = new Vector2(48, 48), SizeFlagsVertical = SizeFlags.ShrinkCenter, MouseFilter = MouseFilterEnum.Ignore };
        var box = LauncherTheme.Box(new Color(0.05f, 0.042f, 0.035f, 0.95f), new Color(LauncherTheme.Accent, row.Active ? 0.9f : 0.35f), 1, 2, 0);
        box.SetContentMarginAll(2);
        frame.AddThemeStyleboxOverride("panel", box);
        var face = new TextureRect { ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.KeepAspectCovered, TextureFilter = TextureFilterEnum.LinearWithMipmaps, MouseFilter = MouseFilterEnum.Ignore };
        if (row.Why != null && !row.Active) face.Modulate = new Color(1, 1, 1, 0.55f);
        frame.AddChild(face);
        _faces[row.Id] = face;
        line.AddChild(frame);
        var text = Ui.VBox(0);
        text.Alignment = BoxContainer.AlignmentMode.Center;
        text.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        text.MouseFilter = MouseFilterEnum.Ignore;
        var name = Ui.Label(row.Name, "HeaderSmall");
        // A character called "MP" keeps its name (MenuType would set it "Mp").
        name.SetMeta("keep_caps", true);
        name.AddThemeColorOverride("font_color", row.Active ? LauncherTheme.Accent.Lightened(0.2f) : row.Why != null ? new Color(LauncherTheme.Text, 0.5f) : LauncherTheme.Bone);
        name.ClipText = true;
        name.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        text.AddChild(name);
        var detail = Ui.Label(row.Detail, "DimLabel");
        detail.AddThemeFontSizeOverride("font_size", 13);
        detail.ClipText = true;
        detail.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        text.AddChild(detail);
        line.AddChild(text);
        if (row.Active)
        {
            var playing = Ui.Label("PLAYING", "Caption", HorizontalAlignment.Right);
            playing.SizeFlagsVertical = SizeFlags.ShrinkCenter;
            line.AddChild(playing);
        }
        foreach (var l in new Control[] { name, detail }) l.MouseFilter = MouseFilterEnum.Ignore;
        b.AddChild(line);
        string id = row.Id;
        if (row.Active) b.Pressed += Close;
        else b.Pressed += () => { Close(); Chosen?.Invoke(id); };
        return b;
    }

    public void Close()
    {
        if (!Visible) return;
        _fade?.Kill();
        _fade = CreateTween();
        _fade.TweenProperty(this, "modulate:a", 0f, Accessibility.Seconds(0.12f));
        _fade.TweenCallback(Callable.From(() => Visible = false));
    }

    public override void _GuiInput(InputEvent e)
    {
        // A press anywhere outside the plate.
        if (e is InputEventMouseButton { Pressed: true }) { Close(); AcceptEvent(); }
    }

    public override void _Input(InputEvent e)
    {
        if (!Visible) return;
        if (e.IsActionPressed("ui_cancel")) { Close(); GetViewport().SetInputAsHandled(); }
    }
}

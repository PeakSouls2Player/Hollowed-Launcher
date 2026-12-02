using Godot;

namespace DSCollection.Launcher.UI.Shell;

/// <summary>
/// "Quit to desktop?": the games' own quit question, on their framed plate over a dimmed window. Opened by Exit (Home's
/// menu, the quick menu, System > Quit); Quit force-closes the launcher, the running game and every helper the launcher
/// started (LauncherRoot.ForceQuitAsync). Cancel or B or Esc keeps it open.
/// </summary>
public partial class QuitPrompt : Control
{
    /// <summary>Quit was chosen.</summary>
    public event Action? Confirmed;

    Button _quit = null!;
    Button _cancel = null!;
    Control _card = null!;
    Label _note = null!;

    public override void _Ready()
    {
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        MouseFilter = MouseFilterEnum.Stop;
        Visible = false;
        AddChild(new Scrim(0.7f));

        var center = new CenterContainer { MouseFilter = MouseFilterEnum.Ignore };
        center.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        AddChild(center);
        var card = new PanelContainer { CustomMinimumSize = new Vector2(440, 0) };
        card.AddThemeStyleboxOverride("panel", MenuStyle.Panel(0.95f, true, 30));
        _card = card;
        center.AddChild(card);

        var col = Ui.VBox(10);
        card.AddChild(col);
        col.AddChild(Ui.Label("THE COLLECTION", "Caption", HorizontalAlignment.Center));
        var heading = new Label { Text = "QUIT TO DESKTOP?", HorizontalAlignment = HorizontalAlignment.Center };
        heading.AddThemeFontOverride("font", LauncherTheme.DisplayWide);
        heading.AddThemeFontSizeOverride("font_size", 26);
        heading.AddThemeColorOverride("font_color", LauncherTheme.Bone);
        col.AddChild(heading);
        var rule = new CenterContainer();
        rule.AddChild(Ui.Rule(300, jewel: true));
        col.AddChild(rule);
        _note = Ui.Label(KeptNote, "ItalicLabel", HorizontalAlignment.Center);
        col.AddChild(_note);

        var buttons = Ui.HBox(18);
        buttons.Alignment = BoxContainer.AlignmentMode.Center;
        _quit = new Button { Text = "QUIT", ThemeTypeVariation = "PrimaryButton", CustomMinimumSize = new Vector2(150, 0), MouseDefaultCursorShape = CursorShape.PointingHand };
        _cancel = new Button { Text = "CANCEL", ThemeTypeVariation = "PrimaryButton", CustomMinimumSize = new Vector2(150, 0), MouseDefaultCursorShape = CursorShape.PointingHand };
        _quit.Pressed += () => { Visible = false; Confirmed?.Invoke(); };
        _cancel.Pressed += Close;
        buttons.AddChild(_quit);
        buttons.AddChild(_cancel);
        col.AddChild(Ui.Margin(buttons, 0, 12, 0, 0));
    }

    const string KeptNote = "Your character and saves are kept as they are.";

    /// <param name="runningGame">The game that is running, if any: it is closed too, at once.</param>
    public void Open(string? runningGame = null)
    {
        _note.Text = runningGame is { } g ? $"{g} closes too, at once. Your character keeps what the game last saved." : KeptNote;
        Visible = true;
        Modulate = new Color(1, 1, 1, 0);
        _card.PivotOffset = _card.Size / 2;
        var t = CreateTween().SetParallel();
        t.TweenProperty(this, "modulate:a", 1f, Accessibility.Seconds(0.18f));
        // Cancel first, as a stray A or Enter must not close the launcher.
        _cancel.GrabFocus();
    }

    void Close()
    {
        var t = CreateTween();
        t.TweenProperty(this, "modulate:a", 0f, Accessibility.Seconds(0.15f));
        t.TweenCallback(Callable.From(() => Visible = false));
    }

    public override void _UnhandledInput(InputEvent e)
    {
        if (!Visible) return;
        if (e.IsActionPressed("ui_cancel")) { Close(); AcceptEvent(); }
    }
}

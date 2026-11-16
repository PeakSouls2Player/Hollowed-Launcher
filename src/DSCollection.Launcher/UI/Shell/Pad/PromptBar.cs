using Godot;

namespace DSCollection.Launcher.UI.Shell.Pad;

/// <summary>
/// The strip under the pages naming what each button does right now ("A Select   B Back   LB RB Sections"), drawn for
/// the player's device. <see cref="Source"/> fills it; it is asked again when focus moves, the page or the device changes.
/// </summary>
public partial class PromptBar : PanelContainer
{
    public const float Height = 42;

    /// <summary>Fills the prompts for the current state.</summary>
    public Action<PadHints> Source = _ => { };

    HBoxContainer _row = null!;
    string _shown = "";
    double _poll;

    public override void _Ready()
    {
        CustomMinimumSize = new Vector2(0, Height);
        MouseFilter = MouseFilterEnum.Ignore;
        // A shade rising from the window's bottom edge, the world showing through it (the games' prompt strips), under a
        // hairline that fades out at both ends.
        AddThemeStyleboxOverride("panel", MenuStyle.Fade(0.3f, 0.78f));
        Resized += QueueRedraw;
        _row = Ui.HBox(22);
        _row.Alignment = BoxContainer.AlignmentMode.End;
        _row.MouseFilter = MouseFilterEnum.Ignore;
        AddChild(Ui.Margin(_row, 32, 0, 32, 0));
        PadInput.DeviceChanged += Refresh;
        GetViewport().GuiFocusChanged += _ => Refresh();
        Refresh();
    }

    // The hairline along the top (a container lays out its children, so it is drawn rather than added).
    public override void _Draw() => DrawTextureRect(MenuStyle.HairlineTexture, new Rect2(0, 0, Size.X, 1), false, new Color(LauncherTheme.Border, 0.6f));

    public override void _ExitTree() => PadInput.DeviceChanged -= Refresh;

    public override void _Process(double delta)
    {
        // Pages change what they offer without moving focus (a list filling in, a detail opening).
        if ((_poll += delta) < 0.25) return;
        _poll = 0;
        Refresh();
    }

    ColorRect? _dim;

    /// <summary>A modal covers the page above the strip: the strip dims with it (the scene shows through the strip on Home).</summary>
    public void Dim(bool on)
    {
        if (_dim == null)
        {
            _dim = new ColorRect { Color = new Color(0.02f, 0.016f, 0.012f, 0), MouseFilter = MouseFilterEnum.Ignore };
            AddChild(_dim);
        }
        CreateTween().TweenProperty(_dim, "color:a", on ? 0.86f : 0f, Accessibility.Seconds(0.18f));
    }

    public void Refresh()
    {
        if (_row == null) return;
        var hints = new PadHints();
        Source(hints);
        hints.Sort();
        string key = PadInput.Device + "|" + PadInput.Style + "|" + PadBindings.Revision + "|" + string.Join("|", hints.Items.Select(i => $"{i.Button}:{i.Label}"));
        if (key == _shown) return;
        _shown = key;
        _row.QueueFreeChildren();
        for (int i = 0; i < hints.Items.Count; i++)
        {
            var (button, label) = hints.Items[i];
            var item = Ui.HBox(8);
            item.MouseFilter = MouseFilterEnum.Ignore;
            item.AddChild(new PadGlyph(button));
            // Pairs (LB RB, LT RT) share one label: "LB RB  Sections".
            if (i + 1 < hints.Items.Count && hints.Items[i + 1].Label == label && Partner(button) == hints.Items[i + 1].Button)
            {
                item.AddChild(new PadGlyph(hints.Items[++i].Button));
            }
            var text = Ui.Label(label, "Caption");
            text.AddThemeColorOverride("font_color", new Color(LauncherTheme.Text, 0.82f));
            item.AddChild(text);
            _row.AddChild(item);
        }
    }

    static PadButton? Partner(PadButton b) => b switch
    {
        PadButton.LB => PadButton.RB,
        PadButton.LT => PadButton.RT,
        _ => null,
    };
}

using Godot;

namespace DSCollection.Launcher.UI.Shell;

/// <summary>
/// The top bar: the Collection's mark on the left, the pages in the middle with a gold thread that glides under the
/// current one, and the character on the right. Q / E or the shoulder buttons step through the pages.
/// </summary>
public partial class NavBar : Control
{
    public event Action<int>? PageChosen;

    readonly List<Button> _buttons = [];
    readonly string[] _pages;
    ColorRect _thread = null!;
    Control _row = null!;
    Label _who = null!, _whoSub = null!;
    int _current = -1;

    public NavBar(params string[] pages) => _pages = pages;

    public NavBar() : this([]) { }

    public override void _Ready()
    {
        var bg = new StyleBoxFlat { BgColor = new Color(0, 0, 0, 0.35f), BorderColor = LauncherTheme.Border };
        bg.BorderWidthBottom = 1;
        bg.SetContentMarginAll(0);
        CustomMinimumSize = new Vector2(0, 64);
        var panel = new PanelContainer { AnchorRight = 1, AnchorBottom = 1 };
        panel.AddThemeStyleboxOverride("panel", bg);
        AddChild(panel);

        var bar = Ui.HBox(0);
        panel.AddChild(Ui.Margin(bar, 32, 0, 32, 0));

        var mark = Ui.VBox(-4);
        mark.Alignment = BoxContainer.AlignmentMode.Center;
        mark.CustomMinimumSize = new Vector2(260, 0);
        var m1 = Ui.Label("DARK SOULS", "Caption");
        m1.AddThemeColorOverride("font_color", LauncherTheme.Bone);
        m1.AddThemeFontSizeOverride("font_size", 15);
        mark.AddChild(m1);
        mark.AddChild(Ui.Label("COLLECTION", "Caption"));
        bar.AddChild(mark);

        bar.AddChild(Ui.Spacer());
        var hintL = Ui.Label("Q", "Caption");
        hintL.CustomMinimumSize = new Vector2(28, 0);
        bar.AddChild(hintL);

        var row = Ui.HBox(36);
        row.Alignment = BoxContainer.AlignmentMode.Center;
        _row = row;
        for (int i = 0; i < _pages.Length; i++)
        {
            int index = i;
            var b = new Button { Text = _pages[i].ToUpperInvariant(), ThemeTypeVariation = "NavButton", FocusMode = FocusModeEnum.None, MouseDefaultCursorShape = CursorShape.PointingHand };
            b.Pressed += () => PageChosen?.Invoke(index);
            _buttons.Add(b);
            row.AddChild(b);
        }
        bar.AddChild(row);
        var hintR = Ui.Label("E", "Caption");
        hintR.CustomMinimumSize = new Vector2(28, 0);
        hintR.HorizontalAlignment = HorizontalAlignment.Right;
        bar.AddChild(hintR);
        bar.AddChild(Ui.Spacer());

        var who = Ui.VBox(-2);
        who.Alignment = BoxContainer.AlignmentMode.Center;
        who.CustomMinimumSize = new Vector2(260, 0);
        _who = Ui.Label("", "HeaderMedium", HorizontalAlignment.Right);
        _who.AddThemeFontSizeOverride("font_size", 20);
        _whoSub = Ui.Label("", "Caption", HorizontalAlignment.Right);
        who.AddChild(_who);
        who.AddChild(_whoSub);
        bar.AddChild(who);

        _thread = new ColorRect { Color = LauncherTheme.Accent, Size = new Vector2(0, 2), MouseFilter = MouseFilterEnum.Ignore };
        AddChild(_thread);
        Resized += () => CallDeferred(MethodName.PlaceThread, false);
    }

    public void SetCharacter(string name, string detail)
    {
        _who.Text = name;
        _whoSub.Text = detail.ToUpperInvariant();
    }

    public void Select(int index)
    {
        if (index == _current) return;
        _current = index;
        for (int i = 0; i < _buttons.Count; i++)
        {
            _buttons[i].ToggleMode = true;
            _buttons[i].SetPressedNoSignal(i == index);
        }
        CallDeferred(MethodName.PlaceThread, true);
    }

    void PlaceThread(bool animate)
    {
        if (_current < 0 || _current >= _buttons.Count) return;
        var b = _buttons[_current];
        float textW = b.GetThemeFont("font").GetStringSize(b.Text, HorizontalAlignment.Left, -1, b.GetThemeFontSize("font_size")).X;
        var rect = b.GetGlobalRect();
        var pos = new Vector2(rect.Position.X - GetGlobalRect().Position.X + (rect.Size.X - textW) / 2, Size.Y - 2);
        var size = new Vector2(textW, 2);
        if (!animate || _thread.Size.X == 0)
        {
            _thread.Position = pos;
            _thread.Size = size;
            return;
        }
        var t = CreateTween().SetParallel().SetTrans(Tween.TransitionType.Cubic).SetEase(Tween.EaseType.Out);
        t.TweenProperty(_thread, "position", pos, 0.35f);
        t.TweenProperty(_thread, "size", size, 0.35f);
    }
}

using Godot;

namespace DSCollection.Launcher.UI.Shell;

/// <summary>
/// The top bar: the Collection's mark on the left, the page groups in the middle with a gold thread that glides under
/// the current one, and the character on the right. A group with several pages (World: Bonfires, Map, Bosses) opens a
/// second row of tabs under the bar. LB / RB (Q / E) step the groups, LT / RT (Z / C) the tabs of the second row.
/// </summary>
public partial class NavBar : Control
{
    public event Action<int>? PageChosen;

    /// <summary>The launcher is up over a running game (the in-game overlay, F1). Set by LauncherRoot.Overlay.</summary>
    public bool InGame { get; set; }

    const float BarHeight = 64, SubHeight = 38;

    readonly List<Button> _buttons = [];
    readonly List<string> _groups = [];
    readonly Dictionary<string, int> _lastInGroup = new();
    readonly string[] _pages;
    readonly List<Button> _subButtons = [];
    readonly List<Control> _shoulderGlyphs = [];
    ColorRect _thread = null!;
    Control _row = null!;
    HBoxContainer _subRow = null!;
    Control _sub = null!;
    Label _who = null!, _whoSub = null!;
    // The play mode, always in sight: the edition under the mark and the bar's bottom edge in the mode's colour.
    Label _edition = null!;
    StyleBoxFlat _barStyle = null!;
    DSCollection.Launcher.Model.Launch.Classic.PlayMode _mode;

    /// <summary>The magnifier was clicked: open Search.</summary>
    public event Action? SearchPressed;

    /// <summary>The mode badge was clicked: open "How will you play?".</summary>
    public event Action? ModePressed;
    int _current = -1;
    string? _shownGroup;

    public NavBar(params string[] pages) => _pages = pages;

    /// <summary>
    /// The top-level group a page belongs to. Pages not listed are their own group. Other threads add pages to the
    /// flat list in LauncherRoot; this keeps the bar short.
    /// </summary>
    public static string GroupOf(string page) => page switch
    {
        "Bonfires" or "Map" or "Bosses" or "Merchants" => "World",
        "Planner" or "Respec" or "Appearance" or "Inventory" or "Covenants" => "Character",
        "Saves" => "Settings",
        "Multiplayer" or "PvP" => "Online",
        _ => page,
    };

    /// <summary>The label a page has in its group's second row.</summary>
    static string SubLabel(string page) => page switch
    {
        "Character" => "Equipment",
        "Settings" => "Options",
        "Multiplayer" => "Co-op",
        "PvP" => "PvP Arena",
        _ => page,
    };

    int[] PagesIn(string group) => Enumerable.Range(0, _pages.Length).Where(i => GroupOf(_pages[i]) == group).ToArray();

    public NavBar() : this([]) { }

    public override void _Ready()
    {
        // The window's title bar and taskbar entry carry the product name. Not project.godot's config/name: that names
        // Godot's user data folder, which the multiplayer mod root falls back to.
        GetWindow().Title = "Dark Souls Hollowed Collection";
        var bg = new StyleBoxFlat { BgColor = new Color(0, 0, 0, 0.35f), BorderColor = new Color(ModeStyle.Of(_mode), 0.55f) };
        bg.BorderWidthBottom = 2;
        _barStyle = bg;
        bg.SetContentMarginAll(0);
        CustomMinimumSize = new Vector2(0, BarHeight);
        var panel = new PanelContainer { AnchorRight = 1, OffsetBottom = BarHeight };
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
        // The edition being played is the mark itself: "Hollowed Collection" (Cross Mode, one character) or "Classic
        // Trilogy" (each game as it shipped), in the mode's colour; the tooltip says what it means. Click to change.
        _edition = Ui.Label("", "Caption");
        mark.AddChild(_edition);
        mark.MouseFilter = MouseFilterEnum.Stop;
        mark.MouseDefaultCursorShape = CursorShape.PointingHand;
        mark.TooltipText = "The version of the trilogy you are playing. Hollowed Collection (Cross Mode): one character across all three games. Classic Trilogy: each game with its own characters. Click to change it.";
        mark.GuiInput += e =>
        {
            if (e is InputEventMouseButton { ButtonIndex: MouseButton.Left, Pressed: true }) ModePressed?.Invoke();
        };
        mark.MouseEntered += () => mark.Modulate = new Color(1.15f, 1.15f, 1.15f);
        mark.MouseExited += () => mark.Modulate = Colors.White;
        bar.AddChild(mark);

        bar.AddChild(Ui.Spacer());
        bar.AddChild(Ui.Margin(Shoulder(Pad.PadButton.LB), 0, 0, 22, 0));

        var row = Ui.HBox(36);
        row.Alignment = BoxContainer.AlignmentMode.Center;
        _row = row;
        foreach (var group in _pages.Select(GroupOf).Distinct())
        {
            _groups.Add(group);
            var b = new Button { Text = group.ToUpperInvariant(), ThemeTypeVariation = "NavButton", FocusMode = FocusModeEnum.None, MouseDefaultCursorShape = CursorShape.PointingHand };
            // A group opens on the page last shown in it.
            b.Pressed += () => PageChosen?.Invoke(_lastInGroup.TryGetValue(group, out int last) ? last : PagesIn(group)[0]);
            _buttons.Add(b);
            row.AddChild(b);
        }
        bar.AddChild(row);
        bar.AddChild(Ui.Margin(Shoulder(Pad.PadButton.RB), 22, 0, 0, 0));
        bar.AddChild(Ui.Spacer());

        // Search, beside the character: a drawn magnifier (UI/Search/SearchPanel.cs).
        var search = new Button { Flat = true, FocusMode = FocusModeEnum.None, MouseDefaultCursorShape = CursorShape.PointingHand, CustomMinimumSize = new Vector2(40, 40), SizeFlagsVertical = SizeFlags.ShrinkCenter, TooltipText = "Search everything (Ctrl+K)" };
        var glass = new DSCollection.Launcher.UI.Search.SearchPanel.Magnifier { Colour = new Color(LauncherTheme.Bone, 0.7f) };
        glass.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        search.AddChild(glass);
        search.MouseEntered += () => { glass.Colour = LauncherTheme.Accent; glass.QueueRedraw(); };
        search.MouseExited += () => { glass.Colour = new Color(LauncherTheme.Bone, 0.7f); glass.QueueRedraw(); };
        search.Pressed += () => SearchPressed?.Invoke();
        bar.AddChild(search);

        var who = Ui.VBox(-2);
        who.Alignment = BoxContainer.AlignmentMode.Center;
        who.CustomMinimumSize = new Vector2(260, 0);
        _who = Ui.Label("", "HeaderMedium", HorizontalAlignment.Right);
        _who.AddThemeFontSizeOverride("font_size", 20);
        _whoSub = Ui.Label("", "Caption", HorizontalAlignment.Right);
        who.AddChild(_who);
        who.AddChild(_whoSub);
        bar.AddChild(who);

        // The group's own tabs, in a thin band under the bar; it slides open when the group has more than one page.
        var subBg = new StyleBoxFlat { BgColor = new Color(0, 0, 0, 0.22f), BorderColor = new Color(LauncherTheme.Border, 0.6f) };
        subBg.BorderWidthBottom = 1;
        var sub = new PanelContainer { AnchorRight = 1, OffsetTop = BarHeight, OffsetBottom = BarHeight + SubHeight, ClipContents = true, Modulate = new Color(1, 1, 1, 0) };
        sub.AddThemeStyleboxOverride("panel", subBg);
        _sub = sub;
        _subRow = Ui.HBox(30);
        _subRow.Alignment = BoxContainer.AlignmentMode.Center;
        sub.AddChild(_subRow);
        AddChild(sub);

        _thread = new ColorRect { Color = ModeStyle.Of(_mode), Size = new Vector2(0, 2), MouseFilter = MouseFilterEnum.Ignore };
        SetMode(_mode);
        AddChild(_thread);
        Resized += () => CallDeferred(MethodName.PlaceThread, false);
    }

    public void SetCharacter(string name, string detail)
    {
        // A save read that finishes after the bar was freed (closing, a rebuilt window) has nothing to update.
        if (!IsInstanceValid(this) || !IsInstanceValid(_who) || !IsInstanceValid(_whoSub)) return;
        _who.Text = name;
        _whoSub.Text = detail.ToUpperInvariant();
    }

    /// <summary>Shows the play mode: the badge, the bar's bottom edge and the gold (Cross) or steel (Classic) thread.</summary>
    public void SetMode(DSCollection.Launcher.Model.Launch.Classic.PlayMode mode)
    {
        _mode = mode;
        if (_edition == null || !IsInstanceValid(_edition)) return;
        _edition.Text = ModeStyle.Edition(mode).ToUpperInvariant();
        _edition.AddThemeColorOverride("font_color", ModeStyle.Of(mode));
        _barStyle.BorderColor = new Color(ModeStyle.Of(mode), 0.55f);
        _thread.Color = ModeStyle.Of(mode);
    }

    public void Select(int index)
    {
        if (index == _current || index < 0 || index >= _pages.Length) return;
        _current = index;
        string group = GroupOf(_pages[index]);
        _lastInGroup[group] = index;
        int g = _groups.IndexOf(group);
        for (int i = 0; i < _buttons.Count; i++)
        {
            _buttons[i].ToggleMode = true;
            _buttons[i].SetPressedNoSignal(i == g);
        }
        ShowSubRow(group);
        FadeShoulders();
        CallDeferred(MethodName.PlaceThread, true);
    }

    /// <summary>A bumper or trigger glyph of the bar, faded on a page that keeps those buttons for itself.</summary>
    Pad.PadGlyph Shoulder(Pad.PadButton button)
    {
        var glyph = new Pad.PadGlyph(button);
        _shoulderGlyphs.Add(glyph);
        return glyph;
    }

    /// <summary>Merchants keeps LT / RT (its worlds) for itself (MerchantsPage, IPadOwnTabs): the bar's trigger glyphs fade there.</summary>
    void FadeShoulders()
    {
        bool own = _current >= 0 && _pages[_current] == "Merchants";
        _shoulderGlyphs.RemoveAll(g => !IsInstanceValid(g) || g.IsQueuedForDeletion());
        // Only the triggers: LB / RB always step the sections, Merchants included.
        foreach (var g in _shoulderGlyphs) g.Modulate = new Color(1, 1, 1, own && g is Pad.PadGlyph { Button: Pad.PadButton.LT or Pad.PadButton.RT } ? 0.2f : 1);
    }

    /// <summary>The page LB / RB go to: the next group, on the page last shown in it.</summary>
    public int StepGroup(int dir)
    {
        if (_current < 0) return 0;
        int g = _groups.IndexOf(GroupOf(_pages[_current]));
        string next = _groups[((g + dir) % _groups.Count + _groups.Count) % _groups.Count];
        return _lastInGroup.TryGetValue(next, out int last) ? last : PagesIn(next)[0];
    }

    /// <summary>The page LT / RT go to inside the current group, or -1 when the group has one page.</summary>
    public int StepInGroup(int dir)
    {
        if (_current < 0) return -1;
        var pages = PagesIn(GroupOf(_pages[_current]));
        if (pages.Length < 2) return -1;
        int i = Array.IndexOf(pages, _current);
        return pages[((i + dir) % pages.Length + pages.Length) % pages.Length];
    }

    void ShowSubRow(string group)
    {
        var pages = PagesIn(group);
        bool open = pages.Length > 1;
        if (group != _shownGroup)
        {
            _shownGroup = group;
            _subRow.QueueFreeChildren();
            _subButtons.Clear();
            if (open) _subRow.AddChild(Shoulder(Pad.PadButton.LT));
            if (open)
                foreach (int i in pages)
                {
                    int index = i;
                    var b = new Button { Text = SubLabel(_pages[i]).ToUpperInvariant(), ThemeTypeVariation = "NavButton", FocusMode = FocusModeEnum.None, MouseDefaultCursorShape = CursorShape.PointingHand, ToggleMode = true };
                    b.AddThemeFontSizeOverride("font_size", 13);
                    b.Pressed += () => PageChosen?.Invoke(index);
                    b.SetMeta("page", index);
                    _subButtons.Add(b);
                    _subRow.AddChild(b);
                }
            if (open) _subRow.AddChild(Shoulder(Pad.PadButton.RT));
            var t = CreateTween().SetParallel().SetTrans(Tween.TransitionType.Cubic).SetEase(Tween.EaseType.Out);
            t.TweenProperty(this, "custom_minimum_size:y", open ? BarHeight + SubHeight : BarHeight, Accessibility.Seconds(0.3f));
            t.TweenProperty(_sub, "modulate:a", open ? 1f : 0f, Accessibility.Seconds(0.3f));
        }
        foreach (var b in _subButtons)
        {
            bool on = (int)b.GetMeta("page") == _current;
            b.SetPressedNoSignal(on);
            b.AddThemeColorOverride("font_color", on ? LauncherTheme.Bone : new Color(LauncherTheme.Text, 0.55f));
        }
    }

    void PlaceThread(bool animate)
    {
        int g = _current < 0 ? -1 : _groups.IndexOf(GroupOf(_pages[_current]));
        if (g < 0 || g >= _buttons.Count) return;
        var b = _buttons[g];
        float textW = b.GetThemeFont("font").GetStringSize(b.Text, HorizontalAlignment.Left, -1, b.GetThemeFontSize("font_size")).X;
        var rect = b.GetGlobalRect();
        var pos = new Vector2(rect.Position.X - GetGlobalRect().Position.X + (rect.Size.X - textW) / 2, BarHeight - 2);
        var size = new Vector2(textW, 2);
        if (!animate || _thread.Size.X == 0)
        {
            _thread.Position = pos;
            _thread.Size = size;
            return;
        }
        var t = CreateTween().SetParallel().SetTrans(Tween.TransitionType.Cubic).SetEase(Tween.EaseType.Out);
        t.TweenProperty(_thread, "position", pos, Accessibility.Seconds(0.35f));
        t.TweenProperty(_thread, "size", size, Accessibility.Seconds(0.35f));
    }
}

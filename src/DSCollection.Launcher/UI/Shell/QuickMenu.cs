using Godot;

namespace DSCollection.Launcher.UI.Shell;

/// <summary>
/// The quick menu (Start on a pad, Tab on the keyboard, the sun emblem in the header's corner): a strip of section
/// marks with the chosen section's name under it, as the games' own start menus, to jump between sections from
/// anywhere. Left and right choose, A opens, B or Start closes. Over a running game it is the way in: the bonfire and
/// Multiplayer are not offered there. Search and Exit (quit the launcher and the game) are its last entries.
/// </summary>
public partial class QuickMenu : Control
{
    /// <summary>An entry was opened: "Home", a section's name, "Search" or "Exit".</summary>
    public event Action<string>? Chosen;

    /// <summary>The selection moved (the shell plays its cursor sound).</summary>
    public event Action? Moved;

    /// <summary>Closed without a choice.</summary>
    public event Action? Cancelled;

    public bool ReduceMotion { get; set; }

    readonly List<(string Key, string Title, string Blurb, SectionIcon.Kind Icon)> _entries = [];
    readonly List<Tile> _tiles = [];
    HBoxContainer _strip = null!;
    Label _name = null!, _blurb = null!;
    Control _body = null!;
    int _index;
    ulong _openedAt;

    const float TileSize = 84;

    public override void _Ready()
    {
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        MouseFilter = MouseFilterEnum.Stop;
        Visible = false;
        AddChild(new Scrim(0.62f));

        var body = Ui.VBox(14);
        body.AnchorLeft = 0; body.AnchorRight = 1; body.AnchorTop = 0.2f; body.AnchorBottom = 0.2f;
        body.GrowVertical = GrowDirection.End;
        body.MouseFilter = MouseFilterEnum.Ignore;
        _body = body;
        AddChild(body);

        var rule = new CenterContainer { MouseFilter = MouseFilterEnum.Ignore };
        rule.AddChild(Ui.Rule(760));
        body.AddChild(rule);

        _strip = Ui.HBox(10);
        _strip.Alignment = BoxContainer.AlignmentMode.Center;
        _strip.MouseFilter = MouseFilterEnum.Ignore;
        body.AddChild(_strip);

        var rule2 = new CenterContainer { MouseFilter = MouseFilterEnum.Ignore };
        rule2.AddChild(Ui.Rule(760, jewel: true));
        body.AddChild(rule2);

        _name = new Label { HorizontalAlignment = HorizontalAlignment.Center, MouseFilter = MouseFilterEnum.Ignore };
        _name.AddThemeFontOverride("font", LauncherTheme.Serif);
        _name.AddThemeFontSizeOverride("font_size", 34);
        _name.AddThemeColorOverride("font_color", LauncherTheme.Bone);
        body.AddChild(_name);
        _blurb = Ui.Label("", "ItalicLabel", HorizontalAlignment.Center);
        _blurb.MouseFilter = MouseFilterEnum.Ignore;
        body.AddChild(_blurb);
    }

    public bool IsOpen => Visible;

    /// <summary>Opens on <paramref name="current"/> (a section's name, or "Home"); <paramref name="inGame"/> leaves the bonfire and Multiplayer out.</summary>
    public void Open(string current, bool inGame)
    {
        _entries.Clear();
        if (!inGame) _entries.Add(("Home", "Bonfire", "Back to the fire: travel, continue, choose a world", SectionIcon.Kind.Bonfire));
        foreach (var s in Sections.All)
            if (!(inGame && s == Sections.Multiplayer)) _entries.Add((s.Name, s.Name, s.Blurb, s.Icon));
        _entries.Add(("Search", "Search", "Find anything: a lord, an item, a bonfire, a page", SectionIcon.Kind.Search));
        _entries.Add(("Exit", "Exit", inGame ? "Close the game and the launcher" : "Close the launcher", SectionIcon.Kind.Exit));

        _strip.QueueFreeChildren();
        _tiles.Clear();
        for (int i = 0; i < _entries.Count; i++)
        {
            int index = i;
            var tile = new Tile(_entries[i].Icon) { CustomMinimumSize = new Vector2(TileSize, TileSize) };
            tile.MouseEntered += () => Select(index, sound: true);
            tile.GuiInput += e =>
            {
                if (e is InputEventMouseButton { ButtonIndex: MouseButton.Left, Pressed: true }) Choose();
            };
            _tiles.Add(tile);
            _strip.AddChild(tile);
        }
        _index = -1;
        Select(Math.Max(0, _entries.FindIndex(e => e.Key == current)), sound: false);

        _openedAt = Time.GetTicksMsec();
        Visible = true;
        Modulate = new Color(1, 1, 1, 0);
        _body.Position = new Vector2(_body.Position.X, _body.Position.Y);
        CreateTween().TweenProperty(this, "modulate:a", 1f, Accessibility.Seconds(0.14f));
    }

    public void Close()
    {
        if (!Visible) return;
        var t = CreateTween();
        t.TweenProperty(this, "modulate:a", 0f, Accessibility.Seconds(0.1f));
        t.TweenCallback(Callable.From(() => Visible = false));
    }

    void Select(int index, bool sound)
    {
        index = ((index % _entries.Count) + _entries.Count) % _entries.Count;
        if (index == _index) return;
        _index = index;
        for (int i = 0; i < _tiles.Count; i++) _tiles[i].Chosen = i == index;
        _name.Text = _entries[index].Title;
        _blurb.Text = _entries[index].Blurb;
        if (sound) Moved?.Invoke();
    }

    void Choose()
    {
        if (!Visible || _index < 0) return;
        string key = _entries[_index].Key;
        Visible = false;
        Chosen?.Invoke(key);
    }

    public override void _Input(InputEvent e)
    {
        if (!Visible) return;
        // The press that opened it (Start, Tab) is still on its way down the tree.
        bool fresh = Time.GetTicksMsec() - _openedAt < 120;
        if (e is InputEventMouseButton or InputEventMouseMotion) return;
        // Back to game (F1, View) is never swallowed by the menu: it closes and the press goes on to the overlay's keys.
        if (e is InputEventKey { Keycode: Key.F1 } or InputEventJoypadButton { ButtonIndex: JoyButton.Back }) { if (e.IsPressed()) Close(); return; }
        if (e.IsActionPressed("ui_left", true)) Select(_index - 1, sound: true);
        else if (e.IsActionPressed("ui_right", true)) Select(_index + 1, sound: true);
        else if (e.IsActionPressed("nav_prev")) Select(_index - 1, sound: true);
        else if (e.IsActionPressed("nav_next")) Select(_index + 1, sound: true);
        else if (e.IsActionPressed("ui_accept")) Choose();
        else if (!fresh && (e.IsActionPressed("ui_cancel") || e.IsActionPressed("pad_menu") || e is InputEventKey { Pressed: true, Echo: false, Keycode: Key.Tab }))
        {
            Close();
            Cancelled?.Invoke();
        }
        // Nothing under the menu reacts while it is up.
        if (e is InputEventKey or InputEventJoypadButton or InputEventJoypadMotion or InputEventAction) GetViewport().SetInputAsHandled();
    }

    public override void _GuiInput(InputEvent e)
    {
        // A click beside the strip closes it.
        if (e is InputEventMouseButton { Pressed: true })
        {
            Close();
            Cancelled?.Invoke();
            AcceptEvent();
        }
    }

    /// <summary>One mark of the strip: a small plate, lit with the ember glow and a gold frame when chosen.</summary>
    sealed partial class Tile : Control
    {
        readonly SectionIcon _icon;
        bool _chosen;
        static readonly StyleBox Rest = MenuStyle.Small(0.86f, 0, 0), Lit = MenuStyle.Lit(0);

        public Tile(SectionIcon.Kind kind)
        {
            MouseFilter = MouseFilterEnum.Stop;
            MouseDefaultCursorShape = CursorShape.PointingHand;
            _icon = new SectionIcon(kind) { Colour = new Color(LauncherTheme.Accent, 0.6f) };
            _icon.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
            _icon.OffsetLeft = _icon.OffsetTop = 18;
            _icon.OffsetRight = _icon.OffsetBottom = -18;
            AddChild(_icon);
        }

        public bool Chosen
        {
            get => _chosen;
            set
            {
                _chosen = value;
                _icon.Colour = value ? LauncherTheme.Bone.Lerp(LauncherTheme.Accent, 0.35f) : new Color(LauncherTheme.Accent, 0.6f);
                QueueRedraw();
            }
        }

        public override void _Draw() => DrawStyleBox(_chosen ? Lit : Rest, new Rect2(Vector2.Zero, Size));
    }
}

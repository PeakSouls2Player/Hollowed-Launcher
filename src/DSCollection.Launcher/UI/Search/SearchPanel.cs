using DSCollection.Core.Model;
using DSCollection.Launcher.Model;
using DSCollection.Launcher.Model.Map;
using DSCollection.Launcher.Model.Search;
using DSCollection.Launcher.UI.Codex;
using DSCollection.Launcher.UI.Shell;
using DSCollection.Launcher.UI.Shell.Pad;
using Godot;

namespace DSCollection.Launcher.UI.Search;

/// <summary>
/// Search, over every page: one box for the items, spells, lords, NPCs, bonfires, areas and map pins of all three worlds
/// and the launcher's own pages (<see cref="GlobalSearch"/>). Results come as you type, best first, each with its world's
/// emblem; the last row hands the words to the Codex's wiki. Opened with Ctrl+K or "/" (keyboard), View (pad, outside a
/// game), R3 where the page does not use it, or the magnifier on the top bar. Up / down (d-pad) pick, Enter (A) opens,
/// Tab / LT / RT change the filter, Esc (B) closes. Modal while open.
/// </summary>
public partial class SearchPanel : Control
{
    /// <summary>A result was chosen; the shell goes there.</summary>
    public event Action<SearchEntry>? Chosen;
    /// <summary>"Search the wiki for ..." was chosen.</summary>
    public event Action<string>? WikiRequested;

    public bool ReduceMotion { get; set; }
    /// <summary>The page names (LauncherRoot.Pages), for the Launcher rows.</summary>
    public IReadOnlyList<string> Pages { get; init; } = [];
    public LauncherSettings Settings { get; init; } = new();
    /// <summary>The world shown in the shell: its results come first when two worlds share a name.</summary>
    public Func<Game> World { get; init; } = () => Game.Ds3;

    sealed record Filter(string Label, SearchKind[]? Kinds);

    static readonly Filter[] Filters =
    [
        new("All", null),
        new("Lords", [SearchKind.Boss]),
        new("People", [SearchKind.Npc]),
        new("Places", [SearchKind.Bonfire, SearchKind.Area]),
        new("Spells", [SearchKind.Spell]),
        new("Gear", [SearchKind.Weapon, SearchKind.Armor, SearchKind.Ring]),
        new("Items", [SearchKind.Item]),
        new("Pins", [SearchKind.Pin]),
        new("Launcher", [SearchKind.Page]),
    ];

    const int MaxRows = 30;

    GlobalSearch? _index;          // pages, lords, bonfires, areas, NPCs, then the games' item names once read
    bool _itemsLoaded, _itemsLoading;
    string? _itemsProblem;
    readonly SearchHistory _history = SearchHistory.Default();

    Control _card = null!;
    LineEdit _box = null!;
    Label _status = null!;
    VBoxContainer _list = null!;
    ScrollContainer _scroll = null!;
    readonly List<Button> _chips = [];
    readonly List<(Button Row, Action Open)> _rows = [];
    int _filter, _selected;
    bool _closing;
    double _searchDelay = -1;

    public override void _Ready()
    {
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        Visible = false;
        MouseFilter = MouseFilterEnum.Stop;

        // The page behind, dimmed; a click there closes.
        var shade = new ColorRect { Color = new Color(0.02f, 0.018f, 0.015f, 0.72f), MouseFilter = MouseFilterEnum.Stop };
        shade.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        shade.GuiInput += e => { if (e is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left }) Close(); };
        AddChild(shade);

        var center = new CenterContainer { MouseFilter = MouseFilterEnum.Ignore };
        center.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        center.UseTopLeft = false;
        AddChild(center);
        var holder = new Control { CustomMinimumSize = new Vector2(900, 640), MouseFilter = MouseFilterEnum.Ignore };
        center.AddChild(holder);

        var card = new PanelContainer { ThemeTypeVariation = "Card" };
        card.AddThemeStyleboxOverride("panel", LauncherTheme.Box(new Color(0.06f, 0.054f, 0.045f, 0.97f), new Color(LauncherTheme.Accent, 0.35f), 1, 4, 0));
        card.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        holder.AddChild(card);
        _card = card;
        var col = Ui.VBox(0);
        card.AddChild(col);

        // The box: a drawn magnifier, the words, the shortcut that closes it.
        var head = Ui.HBox(14);
        head.AddChild(new Magnifier { CustomMinimumSize = new Vector2(30, 30), SizeFlagsVertical = SizeFlags.ShrinkCenter, Colour = LauncherTheme.Accent });
        _box = new LineEdit
        {
            PlaceholderText = "Search items, spells, lords, people, bonfires, pins…",
            Flat = true,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            CaretBlink = true,
            ClearButtonEnabled = true,
            ContextMenuEnabled = false,
        };
        _box.AddThemeFontOverride("font", LauncherTheme.Serif);
        _box.AddThemeFontSizeOverride("font_size", 28);
        _box.AddThemeColorOverride("font_color", LauncherTheme.Bone);
        _box.AddThemeColorOverride("font_placeholder_color", new Color(LauncherTheme.TextDim, 0.75f));
        _box.AddThemeColorOverride("caret_color", LauncherTheme.Accent);
        _box.AddThemeStyleboxOverride("focus", new StyleBoxEmpty());
        _box.TextChanged += _ => _searchDelay = 0.06; // a beat after the last key, so fast typing stays smooth
        head.AddChild(_box);
        var esc = new PadGlyph(PadButton.B) { SizeFlagsVertical = SizeFlags.ShrinkCenter };
        head.AddChild(esc);
        col.AddChild(Ui.Margin(head, 26, 18, 22, 14));
        col.AddChild(Ui.Rule(900));

        // Filters.
        var chips = Ui.HBox(16);
        chips.AddChild(new PadGlyph(PadButton.LT) { SizeFlagsVertical = SizeFlags.ShrinkCenter });
        var group = new ButtonGroup();
        for (int i = 0; i < Filters.Length; i++)
        {
            int index = i;
            var chip = new Button { Text = Filters[i].Label.ToUpperInvariant(), ThemeTypeVariation = "NavButton", ToggleMode = true, ButtonGroup = group, FocusMode = FocusModeEnum.None, MouseDefaultCursorShape = CursorShape.PointingHand };
            chip.AddThemeFontSizeOverride("font_size", 13);
            chip.Pressed += () => SetFilter(index);
            _chips.Add(chip);
            chips.AddChild(chip);
        }
        chips.AddChild(new PadGlyph(PadButton.RT) { SizeFlagsVertical = SizeFlags.ShrinkCenter });
        _chips[0].SetPressedNoSignal(true);
        col.AddChild(Ui.Margin(chips, 22, 6, 22, 6));

        _scroll = new ScrollContainer { SizeFlagsVertical = SizeFlags.ExpandFill, HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled, FollowFocus = false };
        _list = Ui.VBox(2);
        _list.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        var listMargin = Ui.Margin(_list, 12, 4, 12, 8);
        listMargin.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        _scroll.AddChild(listMargin);
        col.AddChild(_scroll);

        _status = Ui.Label("", "DimLabel");
        _status.ClipText = true;
        _status.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        var foot = Ui.HBox(10);
        foot.AddChild(_status);
        _status.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        foot.AddChild(Ui.Label("CTRL+K  ·  /", "Caption", HorizontalAlignment.Right));
        col.AddChild(Ui.Margin(foot, 26, 6, 26, 12));
    }

    public bool IsOpen => Visible && !_closing;

    /// <summary>Opens over the page, with <paramref name="text"/> in the box when given.</summary>
    public void Open(string? text = null)
    {
        if (IsOpen) { _box.GrabFocus(); return; }
        _closing = false;
        _returnTo = GetViewport().GuiGetFocusOwner();
        Visible = true;
        EnsureIndex();
        _box.Text = text ?? "";
        _box.CaretColumn = _box.Text.Length;
        if (text == null) _box.SelectAll();
        Rebuild();
        _box.CallDeferred(Control.MethodName.GrabFocus);

        Modulate = new Color(1, 1, 1, 0);
        var t = CreateTween().SetParallel();
        t.TweenProperty(this, "modulate:a", 1f, 0.16f).SetTrans(Tween.TransitionType.Cubic).SetEase(Tween.EaseType.Out);
        if (!ReduceMotion)
        {
            _card.PivotOffset = _card.Size / 2;
            _card.Scale = new Vector2(0.97f, 0.97f);
            _card.Position = new Vector2(0, -14);
            t.TweenProperty(_card, "scale", Vector2.One, 0.22f).SetTrans(Tween.TransitionType.Cubic).SetEase(Tween.EaseType.Out);
            t.TweenProperty(_card, "position", Vector2.Zero, 0.22f).SetTrans(Tween.TransitionType.Cubic).SetEase(Tween.EaseType.Out);
        }
    }

    public void Close()
    {
        if (!Visible || _closing) return;
        _closing = true;
        _box.ReleaseFocus();
        var t = CreateTween();
        t.TweenProperty(this, "modulate:a", 0f, ReduceMotion ? 0.08f : 0.14f);
        t.TweenCallback(Callable.From(() => { Visible = false; _closing = false; ReturnFocus(); }));
    }

    Control? _returnTo;

    /// <summary>
    /// Closed without going anywhere: the pad's focus goes back where it was (else the page's own default), so the
    /// next press still lands on something. A result that opened a page leaves that page's focus alone.
    /// </summary>
    void ReturnFocus()
    {
        var back = _returnTo;
        _returnTo = null;
        if (PadInput.Device == InputDevice.Mouse || GetViewport().GuiGetFocusOwner() != null) return;
        if (back != null && IsInstanceValid(back) && back.IsVisibleInTree()) back.GrabFocus();
        else FocusLost?.Invoke();
    }

    /// <summary>Closed with nothing to give the focus back to: the shell puts it on the page's default.</summary>
    public event Action? FocusLost;

    // ---- The index

    void EnsureIndex()
    {
        if (_index == null)
        {
            _index = new GlobalSearch(SearchSources.Basic(Pages));
        }
        if (_itemsLoaded || _itemsLoading) return;
        // The games' own item and spell names come from the Codex's read of the installs (loaded once, shared).
        _itemsLoading = true;
        var index = _index;
        CodexData.Shared(Settings).ContinueWith(t => Callable.From(() =>
        {
            _itemsLoading = false;
            if (!IsInstanceValid(this)) return;
            if (t.IsCompletedSuccessfully)
            {
                var items = SearchSources.Items(t.Result.GameText).ToList();
                index.AddRange(items);
                _itemsLoaded = true;
                if (items.Count == 0) _itemsProblem = "Item and spell names come from your installed games; none were found (see Settings).";
            }
            else _itemsProblem = "Could not read item names: " + (t.Exception?.InnerException?.Message ?? "unknown error");
            if (IsOpen) Rebuild();
        }).CallDeferred());
    }

    // ---- Results

    void SetFilter(int index)
    {
        _filter = (index % Filters.Length + Filters.Length) % Filters.Length;
        for (int i = 0; i < _chips.Count; i++) _chips[i].SetPressedNoSignal(i == _filter);
        Rebuild();
    }

    public override void _Process(double delta)
    {
        if (_searchDelay < 0 || !Visible) return;
        _searchDelay -= delta;
        if (_searchDelay < 0) Rebuild();
    }

    void Rebuild()
    {
        _searchDelay = -1;
        foreach (var c in _list.GetChildren()) c.QueueFree();
        _rows.Clear();
        string query = _box.Text.Trim();
        var kinds = Filters[_filter].Kinds is { } k ? new HashSet<SearchKind>(k) : null;

        if (query.Length == 0)
        {
            var recent = _history.Recent.Where(r => kinds == null || kinds.Contains(r.Kind)).ToList();
            if (recent.Count > 0)
            {
                _list.AddChild(Section("RECENT"));
                foreach (var r in recent) AddRow(r, query);
            }
            _list.AddChild(Section("TRY"));
            foreach (var hint in new[] { "Artorias", "Dark Orb ds3", "Majula", "Siegward", "stats", "Havel's Ring" })
            {
                string h = hint;
                AddLink($"“{hint}”", () => { _box.Text = h; _box.CaretColumn = h.Length; Rebuild(); });
            }
            _status.Text = ItemsNote() ?? "Everything in the three worlds: type a name, part of it, or add ds1, ds2 or ds3.";
            Select(0, scroll: true);
            return;
        }

        var hits = new List<SearchHit>(_index!.Find(query, MaxRows * 2, kinds));
        // The player's pins are read fresh each search: they change on the Map page.
        if (kinds == null || kinds.Contains(SearchKind.Pin))
            hits.AddRange(new GlobalSearch(SearchSources.Pins(MapPins.Shared.All)).Find(query, MaxRows, kinds));
        var world = World();
        var ordered = hits.OrderByDescending(h => h.Score + (h.Entry.Game == world ? 0.05 : 0)).ThenBy(h => h.Entry.Title.Length).Take(MaxRows).ToList();

        foreach (var hit in ordered) AddRow(hit.Entry, query);
        AddLink($"Search the wiki for “{query}”", () => { Close(); WikiRequested?.Invoke(query); }, wiki: true);
        _status.Text = ItemsNote() ?? (ordered.Count == 0 ? "Nothing by that name. The wiki may know it." : $"{ordered.Count}{(ordered.Count == MaxRows ? "+" : "")} found");
        Select(0, scroll: true);
    }

    string? ItemsNote() => _itemsLoading ? "Reading item and spell names from your games…" : _itemsProblem;

    static Control Section(string text)
    {
        var l = Ui.Label(text, "Caption");
        l.AddThemeFontSizeOverride("font_size", 11);
        return Ui.Margin(l, 14, 10, 0, 2);
    }

    void AddRow(SearchEntry e, string query)
    {
        var row = RowButton();
        var box = Ui.HBox(14);
        box.MouseFilter = MouseFilterEnum.Ignore;
        box.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        box.OffsetLeft = 14; box.OffsetRight = -14;
        if (e.Game is { } g) box.AddChild(GameEmblem.Rect(g, 26));
        else box.AddChild(new TextureRect { Texture = LauncherTheme.Diamond(12, LauncherTheme.Accent), CustomMinimumSize = new Vector2(26, 26), StretchMode = TextureRect.StretchModeEnum.KeepCentered, MouseFilter = MouseFilterEnum.Ignore });

        var text = Ui.VBox(-3);
        text.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        text.Alignment = BoxContainer.AlignmentMode.Center;
        text.MouseFilter = MouseFilterEnum.Ignore;
        var title = new RichTextLabel { BbcodeEnabled = true, FitContent = true, ScrollActive = false, AutowrapMode = TextServer.AutowrapMode.Off, MouseFilter = MouseFilterEnum.Ignore, Text = Highlight(e.Title, query) };
        title.AddThemeFontOverride("normal_font", LauncherTheme.Serif);
        title.AddThemeFontSizeOverride("normal_font_size", 21);
        title.AddThemeColorOverride("default_color", LauncherTheme.Bone);
        title.ClipContents = true;
        text.AddChild(title);
        if (e.Detail.Length > 0)
        {
            var detail = Ui.Label(e.Detail, "DimLabel");
            detail.ClipText = true;
            detail.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
            detail.MouseFilter = MouseFilterEnum.Ignore;
            text.AddChild(detail);
        }
        box.AddChild(text);

        var kind = Ui.Label((GlobalSearch.KindName(e.Kind) + (e.Game is { } gg ? "  ·  " + CodexUi.Short(gg) : "")).ToUpperInvariant(), "Caption", HorizontalAlignment.Right);
        kind.AddThemeFontSizeOverride("font_size", 11);
        kind.AddThemeColorOverride("font_color", KindColour(e.Kind));
        kind.MouseFilter = MouseFilterEnum.Ignore;
        box.AddChild(kind);
        row.AddChild(box);
        void Go()
        {
            _history.Remember(e);
            Close();
            Chosen?.Invoke(e);
        }
        Track(row, Go);
    }

    void AddLink(string text, Action open, bool wiki = false)
    {
        var row = RowButton();
        row.CustomMinimumSize = new Vector2(0, 40);
        var box = Ui.HBox(14);
        box.MouseFilter = MouseFilterEnum.Ignore;
        box.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        box.OffsetLeft = 14;
        var icon = new Magnifier { CustomMinimumSize = new Vector2(26, 26), Colour = wiki ? LauncherTheme.Accent : LauncherTheme.TextDim, SizeFlagsVertical = SizeFlags.ShrinkCenter, MouseFilter = MouseFilterEnum.Ignore };
        box.AddChild(icon);
        var l = Ui.Label(text, wiki ? "BodyLabel" : "ItalicLabel");
        l.MouseFilter = MouseFilterEnum.Ignore;
        if (wiki) l.AddThemeColorOverride("font_color", LauncherTheme.Accent);
        box.AddChild(l);
        row.AddChild(box);
        Track(row, open);
    }

    static Button RowButton()
    {
        var b = new Button
        {
        FocusMode = FocusModeEnum.None, // the box keeps the focus; the selection is drawn
        CustomMinimumSize = new Vector2(0, 58),
        SizeFlagsHorizontal = SizeFlags.ExpandFill,
        MouseDefaultCursorShape = CursorShape.PointingHand,
        };
        foreach (var state in new[] { "normal", "hover", "pressed", "hover_pressed", "focus" }) b.AddThemeStyleboxOverride(state, Plain);
        return b;
    }

    static readonly StyleBoxEmpty Plain = new();

    void Track(Button row, Action open)
    {
        int index = _rows.Count;
        _rows.Add((row, open));
        row.Pressed += open;
        row.MouseEntered += () => { if (PadInput.Device == InputDevice.Mouse) Select(index, scroll: false); };
        _list.AddChild(row);
    }

    static readonly StyleBoxFlat SelectedStyle = MakeSelected();

    static StyleBoxFlat MakeSelected()
    {
        var s = LauncherTheme.Box(new Color(LauncherTheme.Accent, 0.13f), new Color(LauncherTheme.Accent, 0.55f), 0, 3, 0);
        s.BorderWidthLeft = 3;
        return s;
    }

    void Select(int index, bool scroll)
    {
        if (_rows.Count == 0) return;
        _selected = Math.Clamp(index, 0, _rows.Count - 1);
        for (int i = 0; i < _rows.Count; i++)
        {
            var b = _rows[i].Row;
            if (i == _selected) { b.AddThemeStyleboxOverride("normal", SelectedStyle); b.AddThemeStyleboxOverride("hover", SelectedStyle); }
            else { b.AddThemeStyleboxOverride("normal", Plain); b.AddThemeStyleboxOverride("hover", Plain); }
        }
        if (scroll) Callable.From(() => { if (_selected < _rows.Count && IsInstanceValid(_rows[_selected].Row)) _scroll.EnsureControlVisible(_rows[_selected].Row); }).CallDeferred();
    }

    /// <summary>The query's words in gold inside the title.</summary>
    static string Highlight(string title, string query)
    {
        string safe(string s) => s.Replace("[", "[lb]");
        var words = GlobalSearch.Normalize(query).Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(w => w.Length >= 2 && GlobalSearch.GameWord(w) == null).ToList();
        if (words.Count == 0) return safe(title);
        var marks = new bool[title.Length];
        string lower = title.ToLowerInvariant();
        foreach (var w in words)
            for (int at = lower.IndexOf(w, StringComparison.Ordinal); at >= 0; at = lower.IndexOf(w, at + 1, StringComparison.Ordinal))
                for (int i = at; i < at + w.Length && i < marks.Length; i++) marks[i] = true;
        var sb = new System.Text.StringBuilder();
        string gold = LauncherTheme.Accent.Lightened(0.15f).ToHtml(false);
        for (int i = 0; i < title.Length;)
        {
            int j = i;
            while (j < title.Length && marks[j] == marks[i]) j++;
            string part = safe(title[i..j]);
            sb.Append(marks[i] ? $"[color=#{gold}]{part}[/color]" : part);
            i = j;
        }
        return sb.ToString();
    }

    static Color KindColour(SearchKind kind) => kind switch
    {
        SearchKind.Boss => LauncherTheme.Accent,
        SearchKind.Npc => new Color("9fc3a8"),
        SearchKind.Bonfire or SearchKind.Area => new Color("ffad55"),
        SearchKind.Spell => new Color("9fb4e0"),
        SearchKind.Pin => new Color("e08a6a"),
        SearchKind.Page => LauncherTheme.Bone,
        _ => LauncherTheme.TextDim,
    };

    // ---- Keys and pad (modal)

    public override void _Input(InputEvent e)
    {
        if (!Visible || _closing) return;
        if (e is InputEventMouse) return;
        bool handled = true;
        if (e is InputEventKey { Pressed: true } k)
        {
            switch (k.Keycode)
            {
                case Key.Escape: Close(); break;
                case Key.Down: Select(_selected + 1, true); break;
                case Key.Up: Select(_selected - 1, true); break;
                case Key.Pagedown: Select(_selected + 8, true); break;
                case Key.Pageup: Select(_selected - 8, true); break;
                case Key.Enter or Key.KpEnter: OpenSelected(); break;
                case Key.Tab: SetFilter(_filter + (k.ShiftPressed ? -1 : 1)); break;
                case Key.K when k.CtrlPressed: _box.SelectAll(); break;
                default: handled = false; break; // typing goes to the box
            }
        }
        else if (e is InputEventKey) handled = false;
        else if (e.IsActionPressed("ui_cancel") || e is InputEventJoypadButton { ButtonIndex: JoyButton.Back or JoyButton.RightStick, Pressed: true }) Close();
        else if (e.IsActionPressed("ui_down")) Select(_selected + 1, true);
        else if (e.IsActionPressed("ui_up")) Select(_selected - 1, true);
        else if (e.IsActionPressed("ui_accept")) OpenSelected();
        else if (e.IsActionPressed("nav_sub_prev") || e.IsActionPressed("ui_left")) SetFilter(_filter - 1);
        else if (e.IsActionPressed("nav_sub_next") || e.IsActionPressed("ui_right")) SetFilter(_filter + 1);
        else if (e.IsActionPressed("pad_y")) { _box.Text = ""; Rebuild(); }
        // Every other pad press (bumpers, Menu ...) stays here: the shell must not change page under the panel.
        if (handled || e is InputEventJoypadButton or InputEventJoypadMotion) GetViewport().SetInputAsHandled();
    }

    void OpenSelected()
    {
        if (_searchDelay >= 0) Rebuild(); // Enter right after typing searches the latest words first
        if (_selected >= 0 && _selected < _rows.Count) _rows[_selected].Open();
    }

    /// <summary>Pad prompts while the panel is up (the shell's prompt bar asks).</summary>
    public void AddPadHints(PadHints hints)
    {
        hints.Add(PadButton.DPadV, "Choose").Add(PadButton.A, "Open").Add(PadButton.LT, "Filter").Add(PadButton.RT, "Filter");
        if (_box.Text.Length > 0) hints.Add(PadButton.Y, "Clear");
        hints.Add(PadButton.B, "Close");
    }

    /// <summary>A drawn magnifying glass (no icon font needed).</summary>
    public sealed partial class Magnifier : Control
    {
        public Color Colour { get; set; } = LauncherTheme.Accent;

        public override void _Ready() => MouseFilter = MouseFilterEnum.Ignore;

        public override void _Draw()
        {
            float s = Mathf.Min(Size.X, Size.Y);
            var c = Size / 2 + new Vector2(-s * 0.08f, -s * 0.08f);
            float r = s * 0.28f;
            DrawArc(c, r, 0, Mathf.Tau, 32, Colour, Mathf.Max(1.5f, s * 0.07f), true);
            var from = c + new Vector2(r, r) * 0.72f;
            DrawLine(from, from + new Vector2(s, s) * 0.2f, Colour, Mathf.Max(2f, s * 0.1f), true);
        }
    }
}

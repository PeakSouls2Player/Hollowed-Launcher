using DSCollection.Core.Maps;
using DSCollection.Core.Model;
using DSCollection.Launcher.Model.Map;
using Godot;

namespace DSCollection.Launcher.UI.Shell;

/// <summary>
/// Map pins and notes: the player's own marks ("come back with a key"), kept in map-pins.json for all three worlds
/// (<see cref="MapPins"/>). On the real map: right-click (or A on a pad, at the crosshair) pins a spot, a click on a pin
/// opens it. On the routes view an area's panel can hold notes too. The Pins toolbar view lists the world's pins; choosing
/// one finds it on the map. Search finds pins by their words.
/// </summary>
public partial class MapPage
{
    readonly MapPins _pins = MapPins.Shared;
    Button _pinsButton = null!;
    bool _pinList;
    /// <summary>The pin being written in the side panel (a new one has no entry in the store yet).</summary>
    MapPin? _editing;

    /// <summary>Called from Toolbar(): the Pins view toggle.</summary>
    void AddPinsToolbar(HBoxContainer row)
    {
        _pinsButton = new Button { Text = "Pins", ThemeTypeVariation = "NavButton", ToggleMode = true, MouseDefaultCursorShape = CursorShape.PointingHand, TooltipText = "Your pins and notes in this world. Right-click the map to add one." };
        _pinsButton.Toggled += SetPinList;
        row.AddChild(_pinsButton);
        _pins.Changed += OnPinsChanged;
        TreeExiting += () => _pins.Changed -= OnPinsChanged;
        // Screenshot hook DSC_MAP_PINS=list | new | <pin id>: the pin list, a new pin's editor, or that pin open.
        if (DevHooks.Enabled && System.Environment.GetEnvironmentVariable("DSC_MAP_PINS") is { Length: > 0 } shot)
            Callable.From(() => GetTree().CreateTimer(1.5).Timeout += () =>
            {
                if (!IsInstanceValid(this)) return;
                if (shot == "list") SetPinList(true);
                else if (shot == "new") NewPin(null, null, SelectedArea);
                else OpenPin(shot);
            }).CallDeferred();
    }

    void OnPinsChanged() => Callable.From(() =>
    {
        if (!IsInstanceValid(this)) return;
        UpdateAtlasPins();
        _canvas?.QueueRedraw();
        if (_pinList && _editing == null) ShowPinList();
    }).CallDeferred();

    /// <summary>Called from ShowAtlas() when a real map is made: its pins and the place / click wiring.</summary>
    void WireAtlasPins(AtlasView view)
    {
        view.PlaceRequested += (pos, map) => NewPin(pos, map);
        view.PinClicked += pin => EditPin(pin);
        UpdateAtlasPins();
    }

    void UpdateAtlasPins()
    {
        if (_atlasView == null) return;
        _atlasView.Pins = _pins.Of(_game);
        _atlasView.QueueRedraw();
    }

    void SetPinList(bool on)
    {
        _pinList = on;
        _pinsButton.SetPressedNoSignal(on);
        _editing = null;
        if (on)
        {
            if (_checklist) { _checklist = false; _checklistButton.SetPressedNoSignal(false); }
            ShowPinList();
        }
        else ShowDetail(_view?.Node(SelectedArea ?? ""));
    }

    /// <summary>From Search: this world's pin, found on the map and open in the panel.</summary>
    public void OpenPin(string id)
    {
        if (_pins.Find(id) is not { } pin) return;
        if (pin.Game != _game) Show(pin.Game);
        if (pin.OnRealMap && _atlasView != null)
        {
            if (_schematic) { _schematic = false; _realButton.ButtonPressed = true; ShowAtlas(); }
            Callable.From(() => { if (IsInstanceValid(_atlasView)) _atlasView!.FocusPin(pin); }).CallDeferred();
        }
        else if (pin.Area != null) Select(pin.Area, focus: false);
        EditPin(pin);
    }

    /// <summary>From Search: an area (or a bonfire's area) picked on the map.</summary>
    public void OpenArea(Game game, string area)
    {
        if (game != _game) Show(game);
        if (_pinList) SetPinList(false);
        if (_checklist) SetChecklist(false);
        Select(area);
    }

    // ---- The list

    void ShowPinList()
    {
        _detail.QueueFreeChildren();
        var pins = _pins.Of(_game);
        var top = Ui.HBox(8);
        var caption = Ui.Label("PINS AND NOTES", "Caption");
        caption.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        top.AddChild(caption);
        var count = Ui.Label(pins.Count == 0 ? "" : $"{pins.Count(p => !p.Done)} OPEN", "Caption", HorizontalAlignment.Right);
        count.AddThemeColorOverride("font_color", LauncherTheme.Accent);
        top.AddChild(count);
        _detail.AddChild(top);
        var title = Ui.Label(WorldStyle.For(_game).Realm, "HeaderMedium");
        title.AddThemeColorOverride("font_color", LauncherTheme.Bone);
        _detail.AddChild(title);
        var how = Ui.Label(_atlasView != null
            ? "Right-click the map to pin a spot; on a pad, aim the crosshair and press A."
            : "Choose an area and add a note to it. Draw the map to pin exact spots.", "ItalicLabel");
        how.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _detail.AddChild(how);
        _detail.AddChild(new ColorRect { Color = new Color(WorldStyle.For(_game).Glow, 0.5f), CustomMinimumSize = new Vector2(0, 2) });

        var scroll = new ScrollContainer { SizeFlagsVertical = SizeFlags.ExpandFill, HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
        var list = Ui.VBox(2);
        list.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        scroll.AddChild(list);
        _detail.AddChild(scroll);
        if (pins.Count == 0)
            list.AddChild(Ui.Label("No pins here yet.", "DimLabel"));
        bool doneHeading = false;
        foreach (var pin in pins)
        {
            if (pin.Done && !doneHeading)
            {
                doneHeading = true;
                list.AddChild(new Control { CustomMinimumSize = new Vector2(0, 6) });
                list.AddChild(Ui.Label("DEALT WITH", "Caption"));
            }
            list.AddChild(PinRow(pin));
        }
        if (_atlasView == null && SelectedArea is { } area)
        {
            var add = new Button { Text = $"Add a note to {area}", ThemeTypeVariation = "NavButton", MouseDefaultCursorShape = CursorShape.PointingHand, FocusMode = FocusModeEnum.All };
            add.Pressed += () => NewPin(null, null, area);
            _detail.AddChild(add);
        }
        Ui.EnterPage(_detail, reduceMotion: true);
    }

    Button PinRow(MapPin pin)
    {
        var b = new Button
        {
            Flat = true,
            MouseDefaultCursorShape = CursorShape.PointingHand,
            FocusMode = FocusModeEnum.All,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            CustomMinimumSize = new Vector2(0, 50),
            TooltipText = pin.OnRealMap ? "Find it on the map" : pin.Area ?? "",
        };
        var row = Ui.HBox(10);
        row.MouseFilter = MouseFilterEnum.Ignore;
        row.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        row.AddChild(new PinIcon { Kind = pin.Kind, Done = pin.Done, CustomMinimumSize = new Vector2(26, 26), SizeFlagsVertical = SizeFlags.ShrinkCenter });
        var text = Ui.VBox(-4);
        text.MouseFilter = MouseFilterEnum.Ignore;
        text.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        text.Alignment = BoxContainer.AlignmentMode.Center;
        var note = Ui.Label(pin.Title, "BodyLabel");
        note.AddThemeColorOverride("font_color", pin.Done ? new Color(LauncherTheme.Text, 0.55f) : LauncherTheme.Bone);
        note.ClipText = true;
        note.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        note.MouseFilter = MouseFilterEnum.Ignore;
        text.AddChild(note);
        var where = Ui.Label($"{MapPins.KindName(pin.Kind)}{(pin.Area is { } a ? "  ·  " + a : "")}  ·  {pin.Created.LocalDateTime:d MMM}", "DimLabel");
        where.ClipText = true;
        where.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        where.MouseFilter = MouseFilterEnum.Ignore;
        text.AddChild(where);
        row.AddChild(text);
        b.AddChild(row);
        b.Pressed += () => OpenPin(pin.Id);
        return b;
    }

    // ---- The editor

    void NewPin(System.Numerics.Vector3? pos, AtlasMap? map, string? area = null)
    {
        area ??= map == null ? SelectedArea : _view?.Nodes.FirstOrDefault(n => map.Areas.Contains(n.Area))?.Area ?? map.Areas.FirstOrDefault();
        var pin = new MapPin { Game = _game, Area = area, Map = map?.Id, X = pos?.X, Y = pos?.Y, Z = pos?.Z, Kind = PinKind.ComeBack };
        EditPin(pin, isNew: true);
    }

    void EditPin(MapPin pin, bool isNew = false)
    {
        _editing = pin;
        if (_atlasView != null) { _atlasView.SelectedPin = isNew ? null : pin.Id; _atlasView.QueueRedraw(); }
        _detail.QueueFreeChildren();
        var kind = pin.Kind;

        var top = Ui.HBox(8);
        var caption = Ui.Label(isNew ? "NEW PIN" : "PIN", "Caption");
        caption.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        top.AddChild(caption);
        if (pin.Area != null) top.AddChild(Ui.Label(pin.Area.ToUpperInvariant(), "Caption", HorizontalAlignment.Right));
        _detail.AddChild(top);

        // The kind, as six marked buttons.
        var kinds = new HFlowContainer();
        kinds.AddThemeConstantOverride("h_separation", 6);
        kinds.AddThemeConstantOverride("v_separation", 6);
        var kindButtons = new Dictionary<PinKind, Button>();
        var quick = new HFlowContainer();
        quick.AddThemeConstantOverride("h_separation", 6);
        quick.AddThemeConstantOverride("v_separation", 6);
        var box = new LineEdit { Text = pin.Note, PlaceholderText = "What is here? (optional)", MaxLength = MapPins.MaxNote, ClearButtonEnabled = true, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        box.AddThemeFontOverride("font", LauncherTheme.Serif);
        box.AddThemeFontSizeOverride("font_size", 19);

        void FillQuick()
        {
            quick.QueueFreeChildren();
            foreach (var q in MapPins.QuickNotes(kind))
            {
                string text = q;
                var chip = Pill(q, false);
                chip.Pressed += () => { box.Text = text; box.CaretColumn = text.Length; };
                quick.AddChild(chip);
            }
        }
        foreach (var k in Enum.GetValues<PinKind>())
        {
            var kk = k;
            var b = Pill(MapPins.KindName(k), k == kind);
            b.Icon = null;
            var icon = new PinIcon { Kind = k, CustomMinimumSize = new Vector2(18, 18), MouseFilter = MouseFilterEnum.Ignore };
            b.AddThemeConstantOverride("h_separation", 6);
            var inner = Ui.HBox(6);
            inner.MouseFilter = MouseFilterEnum.Ignore;
            b.Text = "";
            inner.AddChild(icon);
            var l = Ui.Label(MapPins.KindName(k), "BodyLabel");
            l.AddThemeFontSizeOverride("font_size", 15);
            l.MouseFilter = MouseFilterEnum.Ignore;
            inner.AddChild(l);
            b.AddChild(Ui.Margin(inner, 10, 3, 10, 3));
            b.CustomMinimumSize = new Vector2(Mathf.Ceil(LauncherTheme.Serif.GetStringSize(MapPins.KindName(k), fontSize: 15).X) + 50, 32);
            b.Pressed += () =>
            {
                kind = kk;
                foreach (var (other, ob) in kindButtons) ob.SetPressedNoSignal(other == kk);
                FillQuick();
            };
            kindButtons[k] = b;
            kinds.AddChild(b);
        }
        _detail.AddChild(kinds);
        _detail.AddChild(box);
        _detail.AddChild(Ui.Label("OR PICK ONE", "Caption"));
        FillQuick();
        _detail.AddChild(quick);
        _detail.AddChild(Ui.Spacer(horizontal: false));

        var buttons = Ui.HBox(26);
        buttons.Alignment = BoxContainer.AlignmentMode.Center;
        var save = new Button { Text = isNew ? "Pin it" : "Save", ThemeTypeVariation = "PrimaryButton", MouseDefaultCursorShape = CursorShape.PointingHand, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        void Save()
        {
            var saved = _pins.Put(pin with { Kind = kind, Note = box.Text });
            _editing = null;
            if (_atlasView != null) _atlasView.SelectedPin = saved.Id;
            if (!_pinList) { _pinList = true; _pinsButton.SetPressedNoSignal(true); if (_checklist) { _checklist = false; _checklistButton.SetPressedNoSignal(false); } }
            ShowPinList();
        }
        save.Pressed += Save;
        box.TextSubmitted += _ => Save();
        _detail.AddChild(save);
        if (!isNew)
        {
            var done = new Button { Text = pin.Done ? "Not done" : "Done", ThemeTypeVariation = "NavButton", MouseDefaultCursorShape = CursorShape.PointingHand, TooltipText = "Dealt with: kept, but faded" };
            done.Pressed += () => { _editing = null; _pins.SetDone(pin.Id, !pin.Done); ShowPinList(); };
            buttons.AddChild(done);
            var delete = new Button { Text = "Delete", ThemeTypeVariation = "NavButton", MouseDefaultCursorShape = CursorShape.PointingHand };
            delete.AddThemeColorOverride("font_color", LauncherTheme.Danger);
            delete.Pressed += () => { _editing = null; _pins.Remove(pin.Id); if (_atlasView != null) _atlasView.SelectedPin = null; ShowPinList(); };
            buttons.AddChild(delete);
        }
        var cancel = new Button { Text = "Cancel", ThemeTypeVariation = "NavButton", MouseDefaultCursorShape = CursorShape.PointingHand };
        cancel.Pressed += () =>
        {
            _editing = null;
            if (_atlasView != null) { _atlasView.SelectedPin = null; _atlasView.QueueRedraw(); }
            if (_pinList) ShowPinList(); else ShowDetail(_view?.Node(SelectedArea ?? ""));
        };
        buttons.AddChild(cancel);
        _detail.AddChild(buttons);
        Ui.EnterPage(_detail, reduceMotion: true);
        // A mouse player types at once; a pad lands on the first kind (typing needs a keyboard).
        if (PadInput_IsMouseOrKeys()) box.CallDeferred(Control.MethodName.GrabFocus);
        else kindButtons[kind].CallDeferred(Control.MethodName.GrabFocus);
    }

    static bool PadInput_IsMouseOrKeys() => Pad.PadInput.Device != Pad.InputDevice.Pad;

    /// <summary>A rounded, focusable choice button for the editor.</summary>
    static Button Pill(string text, bool pressed)
    {
        var b = new Button { Text = text, ToggleMode = true, ButtonPressed = pressed, MouseDefaultCursorShape = CursorShape.PointingHand, FocusMode = FocusModeEnum.All };
        b.AddThemeFontOverride("font", LauncherTheme.Serif);
        b.AddThemeFontSizeOverride("font_size", 15);
        StyleBoxFlat Box(Color bg, Color border, int width = 1)
        {
            var box = LauncherTheme.Box(bg, border, width, 12, 4);
            box.ContentMarginLeft = box.ContentMarginRight = 12;
            return box;
        }
        b.AddThemeStyleboxOverride("normal", Box(new Color(0, 0, 0, 0.3f), LauncherTheme.Border));
        b.AddThemeStyleboxOverride("hover", Box(new Color("1d1913"), LauncherTheme.AccentDim));
        b.AddThemeStyleboxOverride("pressed", Box(new Color("2f281c"), LauncherTheme.Accent));
        b.AddThemeStyleboxOverride("hover_pressed", Box(new Color("2f281c"), LauncherTheme.Accent));
        b.AddThemeStyleboxOverride("focus", Box(new Color(0, 0, 0, 0), LauncherTheme.Bone, 2));
        b.AddThemeColorOverride("font_color", LauncherTheme.Text);
        b.AddThemeColorOverride("font_pressed_color", LauncherTheme.Bone);
        return b;
    }

    // ---- Area panel and schematic

    /// <summary>Called from ShowDetail(): the area's pins and notes, and a way to add one.</summary>
    void AddAreaPins(MapNode node)
    {
        var pins = _pins.InArea(node.Game, node.Area);
        var head = Ui.HBox(8);
        var c = Ui.Label("YOUR PINS", "Caption");
        c.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        head.AddChild(c);
        var add = new Button { Text = "+ Note", ThemeTypeVariation = "NavButton", MouseDefaultCursorShape = CursorShape.PointingHand, TooltipText = _atlasView != null ? "A note for the whole area (right-click the map to pin a spot)" : "A note for this area" };
        add.AddThemeFontSizeOverride("font_size", 13);
        add.Pressed += () => NewPin(null, null, node.Area);
        head.AddChild(add);
        _detail.AddChild(head);
        foreach (var pin in pins.Take(4)) _detail.AddChild(PinRow(pin));
        if (pins.Count > 4) _detail.AddChild(Ui.Label($"and {pins.Count - 4} more in Pins", "DimLabel"));
    }

    /// <summary>Called from MapCanvas._Draw(): a small pin with the count beside an area that holds open pins.</summary>
    void DrawAreaPins(CanvasItem canvas, MapNode node, Vector2 p, float radius)
    {
        var open = _pins.InArea(node.Game, node.Area).Where(x => !x.Done).ToList();
        if (open.Count == 0) return;
        var head = p + new Vector2(-radius - 12, -radius - 8);
        var colour = AtlasView.PinColour(open[0].Kind);
        canvas.DrawLine(head + new Vector2(0, 5), head + new Vector2(0, 12), colour, 1.5f, true);
        canvas.DrawCircle(head, 6.5f, new Color(0, 0, 0, 0.8f));
        canvas.DrawCircle(head, 5.5f, colour.Darkened(0.5f));
        canvas.DrawArc(head, 5.5f, 0, Mathf.Tau, 20, colour, 1.2f, true);
        if (open.Count > 1)
            canvas.DrawString(LauncherTheme.Display, head + new Vector2(-18, 4), open.Count.ToString(), fontSize: 11, modulate: colour);
    }

    /// <summary>A pin's kind mark in a ring, for lists and the editor.</summary>
    sealed partial class PinIcon : Control
    {
        public PinKind Kind { get; set; }
        public bool Done { get; set; }

        public override void _Ready() => MouseFilter = MouseFilterEnum.Ignore;

        public override void _Draw()
        {
            var c = Size / 2;
            float r = Mathf.Min(Size.X, Size.Y) / 2 - 1;
            var colour = AtlasView.PinColour(Kind);
            float a = Done ? 0.45f : 1f;
            DrawCircle(c, r, new Color(colour.Darkened(0.55f), 0.95f * a));
            DrawArc(c, r, 0, Mathf.Tau, 24, new Color(colour, a), 1.4f, true);
            AtlasView.DrawPinMark(this, c, r * 0.55f, Kind, new Color(colour.Lightened(0.25f), a));
        }
    }
}

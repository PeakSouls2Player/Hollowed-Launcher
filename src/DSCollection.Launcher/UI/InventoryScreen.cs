using DSCollection.Core.Model;
using DSCollection.Core.Saves;
using DSCollection.Core.Stats;
using DSCollection.Launcher.Model;
using DSCollection.Launcher.Model.Inventory;
using DSCollection.Launcher.Model.Items;
using DSCollection.Launcher.Model.Launch;
using DSCollection.Launcher.Model.Launch.Classic;
using DSCollection.Launcher.Model.Saves;
using DSCollection.Launcher.Model.Stats;
using DSCollection.Launcher.UI.Inventory;
using DSCollection.Launcher.UI.Render;
using DSCollection.Launcher.UI.Shell;
using Godot;

namespace DSCollection.Launcher.UI;

/// <summary>
/// The Character page, laid out like DS3's equipment menu. Left: the equipment as icon tiles (hands, armor, rings,
/// spells). Middle: the character in 3D, with DS3 / DS2 / DS1 to choose whose body it is drawn on. Right: Status
/// (attributes, totals) or the item browser for a slot or category, with tabs, sort, filter, and a detail panel
/// that compares the highlighted item with what is equipped. There is one character, the DS3 one; edits stay in a
/// <see cref="LoadoutDraft"/> and Travel takes them along (<see cref="RequestFor"/>). Nothing here writes a save.
/// Pad: the tiles take focus; A picks a slot, then A on an item equips it, B goes back.
/// </summary>
public partial class InventoryScreen : Control
{
    // Cross Mode: the one character, DS3's. Classic Mode: the game whose own character the switcher shows.
    // Over a running game (LiveEquip): that game's own character, as it is equipped right now.
    Game Home => _live ?? (_mode == PlayMode.Classic ? _classicGame : Game.Ds3);
    /// <summary>A game's own character is shown, read-only: Classic Mode, or over a running game (<see cref="ShowLive"/>).</summary>
    bool OwnView => _mode == PlayMode.Classic || _live != null;
    /// <summary>Over a running game that takes equipment changes (its DLL said "equip"): EQUIP / Remove change it in the game.</summary>
    bool LiveEdits => _live is Game g && EquipSlotInGame != null && EquipsInGame?.Invoke(g) == true;
    /// <summary>Nothing on the page can be changed: Classic Mode's saves, or a running game that takes no changes.</summary>
    bool ReadOnly => OwnView && !LiveEdits;

    // Classic Mode (each game its own characters): a game switcher, the game's own save, nothing editable.
    PlayMode _mode;
    Game _classicGame = Game.Ds3;
    PanelContainer _modeInfo = null!;
    CharacterTabs _gameRow = null!;
    Button _otherSave = null!;
    Control _presentationRow = null!;

    /// <summary>Classic Mode: the save holding a game's own characters (LauncherRoot: ClassicSaves.PathOf).</summary>
    public Func<Game, string?> ClassicSaveOf { get; set; } = _ => null;
    /// <summary>Classic Mode: the slot last shown for a game, and where a new choice goes.</summary>
    public Func<Game, int?> ClassicSlotOf { get; set; } = _ => null;
    public event Action<Game, int>? ClassicSlotChosen;
    public event Action<Game>? ClassicGameChosen;
    /// <summary>
    /// Collection: the name of the shared character set aside in this DS3 slot of this save (LauncherRoot:
    /// <see cref="Model.OneCharacter.SavedCharacters.SetAsideAt(int, string?)"/>), or null. Picking such a slot in the
    /// character picker switches to that character (<see cref="SharedCharacterPicked"/>): a launch always plays the
    /// shared character in play, never the slot the picker shows.
    /// </summary>
    public Func<int, string, string?> SetAsideCharacterAt { get; set; } = (_, _) => null;
    /// <summary>Collection: the shared character in play's DS3 slot and save, which the picker shows when it opens.</summary>
    public Func<(int Slot, string? SavePath)?> ActiveSharedSlot { get; set; } = () => null;
    /// <summary>The player picked a set-aside shared character's DS3 slot (slot, save). The root switches to it and
    /// answers with <see cref="SharedCharacterSwitched"/>.</summary>
    public event Action<int, string>? SharedCharacterPicked;
    /// <summary>The per-game characters for the switcher's labels; set by the root.</summary>
    public Roster? Roster { get; set; }

    enum Tab { Status, Weapons, Armor, Rings, Spells, Items }

    static readonly (Tab Tab, string Title)[] Tabs =
        [(Tab.Status, "Status"), (Tab.Weapons, "Weapons"), (Tab.Armor, "Armor"), (Tab.Rings, "Rings"), (Tab.Spells, "Spells"), (Tab.Items, "Items")];

    enum Sort { Name, Weight, Power, Newest, Tier, Rarity, Favorites }

    LauncherSettings _settings = null!;
    GameLauncher _launcher = null!;
    readonly CharacterLoader _loader = new();
    static EquipmentRules _rules => CharacterAssets.Rules;

    // State
    IReadOnlyList<LoadedCharacter> _characters = [];
    LoadedCharacter? _current;
    LoadoutDraft? _draft;
    // Over a running game: which game, its character as its save holds it, the equip ids it last sent, and the Cross
    // Mode character the page showed before (Travel's requests still name it).
    Game? _live;
    LoadedCharacter? _liveBase, _beforeLive;
    IReadOnlyList<uint>? _liveIds;
    Loadout? _liveGear;
    // ... and the inventory it last sent: as received, and as the page's character holds it (held + the game's box).
    (IReadOnlyList<LiveItem> Items, bool BoxKnown)? _liveRaw;
    IReadOnlyList<InventoryItem>? _liveItems;
    EquipSlot? _selectedSlot;
    Tab _tab = Tab.Status;
    Sort _sort = Sort.Name;
    InventoryItem? _highlighted;
    readonly List<InventoryItem> _listed = [];
    int _listVersion;
    bool _launching;

    // Widgets
    Label _name = null!, _subtitle = null!, _slotTitle = null!, _slotItem = null!;
    Shell.HumanityBadge _humanity = null!;
    VBoxContainer _equipBox = null!;
    readonly Dictionary<EquipSlot, ItemTile> _slotTiles = new();
    CharacterView _view = null!;
    OptionButton _characterPicker = null!;
    readonly Dictionary<Game, Button> _presentation = new();
    readonly Dictionary<Tab, Button> _tabButtons = new();
    Control _statusView = null!, _browseView = null!;
    Label _browseTitle = null!;
    OptionButton _sortPicker = null!;
    LineEdit _filter = null!;
    GridContainer _itemGrid = null!;
    ScrollContainer _itemScroll = null!;
    VBoxContainer _detail = null!;
    Button _equip = null!, _unequip = null!, _inspect = null!;
    VBoxContainer _statusBody = null!;
    Label _status = null!, _pickNote = null!;
    LoadoutsPanel _loadouts = null!;

    /// <summary>
    /// The loadout being edited (DS3's one character), shared with the Inventory page's Equip: both change this draft,
    /// and Travel takes it along. Null until a character is read.
    /// </summary>
    public LoadoutDraft? Draft => OwnView ? null : _draft;

    /// <summary>Fires when the draft is replaced (another character read) or one of its slots changes.</summary>
    public event Action? DraftChanged;

    /// <summary>Set by the root before the screen enters the tree.</summary>
    public void Initialize(LauncherSettings settings, GameLauncher launcher)
    {
        _settings = settings;
        _launcher = launcher;
        _mode = settings.PlayMode;
    }

    /// <summary>
    /// Cross Mode shows and edits the one shared character. Classic Mode shows each game's own character from its own
    /// save, one game at a time (the switcher), read-only: Classic plays the save as it is.
    /// </summary>
    public void SetMode(PlayMode mode, Game? classicGame = null)
    {
        bool changed = mode != _mode || (classicGame is { } g0 && g0 != _classicGame);
        _mode = mode;
        if (classicGame is { } g) _classicGame = g;
        if (_name == null) return;
        ApplyModeChrome();
        if (changed) LoadCharacters();
    }

    void ApplyModeChrome()
    {
        bool classic = _mode == PlayMode.Classic, own = OwnView;
        ModeStyle.PaintInfo(_modeInfo, _mode, _live is Game live
            ? LiveEdits
                ? $"Live from {GameInfo.Of(live).Name}: what your character has on and carries in the game right now. Pick a slot and EQUIP: it changes inside the game at once and travels with you."
                : $"Live from {GameInfo.Of(live).Name}: what your character has on and carries in the game right now. Change it in the game's own menus; it shows here at once and travels with you. {SharedBoxService.WaitsFor(live)}"
            : classic
            ? "Each of the three games keeps its own characters. Shown as their saves hold them; nothing here changes them."
            : "One character shared across all three games. Changes here travel with it.");
        _gameRow.Visible = classic && _live == null;
        // Its holder too: an empty holder kept 18 px at the top that the note at the foot of the column needs.
        if (_gameRow.GetParent() is Control holder) holder.Visible = classic && _live == null;
        _gameRow.Select(_classicGame);
        _gameRow.SetAccent(ModeStyle.Of(_mode));
        _otherSave.Visible = !own;
        _presentationRow.Visible = !own;
        if (_live != null) _characterPicker.Visible = false;
        _characterPicker.TooltipText = classic ? $"{ModeStyle.Short(_classicGame)}'s default character in Classic Mode (every page shows it; also in Options)" : "Character slot in your DS3 save";
        _equip.Visible = _unequip.Visible = !ReadOnly;
        if (_loadouts.GetParent() is Control loadouts) loadouts.Visible = !own;
        // Back in Cross Mode the shared character is drawn on the body last chosen below the stage.
        if (!own && _presentation.FirstOrDefault(kv => kv.Value.ButtonPressed) is { Value: not null, Key: var shown } && shown != _view.Presentation) SetPresentation(shown);
        UpdateGameButtons();
    }

    /// <summary>The switcher's labels: each game's own character, as the roster read it.</summary>
    void UpdateGameButtons()
    {
        if (!IsInstanceValid(_gameRow)) return;
        foreach (var style in WorldStyle.All)
        {
            var c = Roster?.Of(style.Game)?.Character;
            _gameRow.SetCharacter(style.Game, c?.Name, c?.SoulLevel, Roster?.Loaded ?? false);
        }
    }

    /// <summary>Settings changed <paramref name="game"/>'s default character: show it if that game is the one on screen.</summary>
    public void ClassicDefaultChanged(Game game)
    {
        if (_mode == PlayMode.Classic && game == _classicGame) LoadCharacters();
    }

    void ChooseClassicGame(Game game)
    {
        if (game == _classicGame && _current?.Character.Game == game) return;
        _classicGame = game;
        ClassicGameChosen?.Invoke(game);
        ApplyModeChrome();
        LoadCharacters();
    }

    public override void _Ready()
    {
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        CharacterAssets.Configure(_settings);
        InventoryData.Configure(_settings);
        InventoryData.Loaded += OnDataLoaded;
        if (ItemIcons.Instance == null) AddChild(new ItemIcons { Name = "ItemIcons" });
        BuildLayout();
        ApplyModeChrome();
        if (Roster != null) Roster.Changed += UpdateGameButtons;
        LoadCharacters();
        // DSC_INVENTORY_SLOT=<n> opens the browser on the n-th slot (for screenshots).
        if (int.TryParse(System.Environment.GetEnvironmentVariable("DSC_INVENTORY_SLOT"), out int n) && n < _slotTiles.Count)
            GetTree().CreateTimer(1.0).Timeout += () => _slotTiles.Values.ElementAt(n).ButtonPressed = true;
    }

    public override void _ExitTree()
    {
        InventoryData.Loaded -= OnDataLoaded;
        if (Roster != null) Roster.Changed -= UpdateGameButtons;
    }

    void OnDataLoaded()
    {
        RefreshSlotIcons();
        RefreshBrowser();
        RefreshStatus();
        if (InventoryData.Problem is { } p) SetStatus(p);
    }

    // ================================================================ layout

    void BuildLayout()
    {
        // The character stands behind the whole page, under the slot tiles and the card: framed in the middle pane as
        // before, but a greatsword's tip, a raised arm or a close zoom carries on over the slots instead of being cut off
        // at the pane's edges. The page's own rows let the pointer through to it, so dragging and zooming work as before.
        _view = new CharacterView { StatusLift = 122 };
        _view.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        AddChild(_view);
        var page = Ui.VBox(0);
        page.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        page.MouseFilter = MouseFilterEnum.Ignore;
        AddChild(page);
        page.AddChild(new Control { CustomMinimumSize = new Vector2(0, 4), MouseFilter = MouseFilterEnum.Ignore });
        var row = Ui.HBox(0);
        row.SizeFlagsVertical = SizeFlags.ExpandFill;
        row.MouseFilter = MouseFilterEnum.Ignore;
        page.AddChild(row);
        row.AddChild(BuildEquipment());
        row.AddChild(BuildCenter());
        row.AddChild(BuildRight());
        // The play mode as a hover note in the left gutter: which character(s) this page is about.
        _modeInfo = ModeStyle.InfoIcon(_mode, "");
        AddChild(_modeInfo);
    }

    Control BuildEquipment()
    {
        var col = Ui.VBox(6);
        col.CustomMinimumSize = new Vector2(540, 0);
        // Classic Mode: a quiet tab per game, each leading with that game's own character.
        _gameRow = new CharacterTabs();
        _gameRow.Chosen += ChooseClassicGame;
        col.AddChild(Ui.Margin(_gameRow, 0, 0, 0, 18));
        _name = Ui.Label("—", "TitleLabel");
        _name.AddThemeFontSizeOverride("font_size", 38);
        col.AddChild(_name);
        _subtitle = Ui.Label("", "ItalicLabel");
        col.AddChild(_subtitle);
        _humanity = Shell.HumanityBadge.After(_subtitle);
        col.AddChild(Ui.Margin(Ui.Rule(460), 0, 4, 0, 6));
        _equipBox = Ui.VBox(4);
        col.AddChild(_equipBox);
        _loadouts = new LoadoutsPanel(_rules);
        col.AddChild(Ui.Margin(_loadouts, 0, 8, 0, 0));
        col.AddChild(Ui.Spacer(horizontal: false));
        _slotTitle = Ui.Label("", "Caption");
        col.AddChild(_slotTitle);
        _slotItem = Ui.Label("", "HeaderMedium");
        _slotItem.ClipText = true;
        _slotItem.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        col.AddChild(_slotItem);
        _status = Ui.Label("", "DimLabel");  // a sentence, not a heading: no capitals and tracking
        // One quiet line inside the page; a longer note ends in an ellipsis and reads in full under the pointer.
        _status.ClipText = true;
        _status.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        _status.MouseFilter = MouseFilterEnum.Stop;
        _status.AddThemeFontOverride("font", LauncherTheme.SerifItalic);
        _status.CustomMinimumSize = new Vector2(460, 0);
        _status.SizeFlagsHorizontal = SizeFlags.Fill;
        col.AddChild(Ui.Margin(_status, 0, 0, 0, 0));
        SetStatus("");
        var column = Ui.Margin(col, 48, 12, 12, 22);
        PassThrough(column);
        return column;
    }

    /// <summary>Space between the save picker's foot and the top of the character's frame.</summary>
    const float PickerAir = 12;

    Control BuildCenter()
    {
        // The middle pane: where the character is framed (the view itself lies behind the whole page, BuildLayout). The
        // pane lets the pointer through to the view under it. The caption sits above the body switch (which lies over the
        // pane's foot), not under the page's bottom edge.
        var stage = new Control { SizeFlagsHorizontal = SizeFlags.ExpandFill, MouseFilter = MouseFilterEnum.Ignore };
        // Top: the DS3 character slot and save.
        var top = Ui.HBox(8);
        // The character is framed in the stage below the picker row (with a little air), its foot where it was: framed in the
        // whole stage, the head stood behind the slot picker and the save buttons. A tall crown may still reach up behind them.
        void Reframe()
        {
            if (!IsInstanceValid(_view) || !_view.IsInsideTree() || !stage.IsInsideTree()) return;
            var at = _view.GetGlobalTransform().AffineInverse() * stage.GetGlobalTransform();
            float skip = top.IsInsideTree() ? Mathf.Clamp(top.Position.Y + top.Size.Y + PickerAir, 0, stage.Size.Y * 0.5f) : 0;
            _view.Frame = new Rect2(at * new Vector2(0, skip), new Vector2(stage.Size.X, stage.Size.Y - skip));
        }
        stage.ItemRectChanged += Reframe;
        _view.ItemRectChanged += Reframe;
        top.ItemRectChanged += Reframe;
        top.SetAnchorsAndOffsetsPreset(LayoutPreset.TopWide);
        top.OffsetTop = 16;
        top.OffsetLeft = 16;
        top.OffsetRight = -16;
        top.Alignment = BoxContainer.AlignmentMode.End;
        // Wider than the stage (a long character name, Cinzel's wide capitals): it reaches left over the open stage, never under the status card.
        top.GrowHorizontal = GrowDirection.Begin;
        _characterPicker = new OptionButton { TooltipText = "Character slot in your DS3 save" };
        _characterPicker.ItemSelected += i => SelectCharacter((int)i, picked: true);
        top.AddChild(_characterPicker);
        var pick = _otherSave = new Button { Text = "Other save…", TooltipText = "Open a different DS3 save (.sl2)" };
        pick.Pressed += PickSaveFile;
        top.AddChild(pick);
        var reload = new Button { Text = "Reload", TooltipText = "Read the save again (after playing)" };
        reload.Pressed += LoadCharacters;
        top.AddChild(reload);
        stage.AddChild(top);
        // Under the picker: what picking another shared character did (switched, or why not). The status line at the foot
        // of the left column is below the fold on a 1380 px window, so this sits where the player just clicked.
        _pickNote = Ui.Label("", "BodyLabel");
        _pickNote.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _pickNote.HorizontalAlignment = HorizontalAlignment.Right;
        _pickNote.SetAnchorsAndOffsetsPreset(LayoutPreset.TopRight);
        _pickNote.GrowHorizontal = GrowDirection.Begin;
        _pickNote.CustomMinimumSize = new Vector2(520, 0);
        _pickNote.OffsetTop = 60;
        _pickNote.OffsetRight = -16;
        _pickNote.Visible = false;
        stage.AddChild(_pickNote);

        // Bottom: whose body the one character is drawn on. On a dark plate of its own: the names sat straight on the
        // character's legs and shield and could not be read there.
        var plate = new PanelContainer { MouseFilter = MouseFilterEnum.Ignore };
        plate.SetAnchorsAndOffsetsPreset(LayoutPreset.CenterBottom);
        plate.GrowHorizontal = GrowDirection.Both;
        plate.OffsetTop = -122;
        plate.OffsetBottom = -86;
        // The stage runs on under the card on the right: the row sits left of centre so its last entry is not under it.
        plate.OffsetLeft = plate.OffsetRight = -70;
        var plateBox = LauncherTheme.Box(new Color(0.035f, 0.03f, 0.025f, 0.72f), new Color(LauncherTheme.Border, 0.5f), 1, 2, 0);
        plateBox.ContentMarginLeft = plateBox.ContentMarginRight = 12;
        plateBox.ContentMarginTop = plateBox.ContentMarginBottom = 2;
        plate.AddThemeStyleboxOverride("panel", plateBox);
        var bottom = Ui.HBox(18);
        // The same row as every page's world switch (ViewSwitch): LT / RT step it.
        bottom.AddChild(new Shell.Pad.PadGlyph(Shell.Pad.PadButton.LT));
        bottom.Alignment = BoxContainer.AlignmentMode.Center;
        plate.AddChild(bottom);
        var group = new ButtonGroup();
        foreach (var style in WorldStyle.All)
        {
            var g = style.Game;
            var b = new Button
            {
                Text = WorldSwitch.Name(g), ToggleMode = true, ButtonGroup = group,
                TooltipText = $"Show your character as it looks in {style.Realm}", FocusMode = FocusModeEnum.None,
            };
            ViewSwitch.Style(b, 16);
            GameEmblem.OnButton(b, g, 18, dimIdle: true);
            b.Pressed += () => SetPresentation(g);
            _presentation[g] = b;
            bottom.AddChild(b);
        }
        bottom.AddChild(new Shell.Pad.PadGlyph(Shell.Pad.PadButton.RT));
        _presentation[_view.Presentation].SetPressedNoSignal(true);
        _presentationRow = plate;
        stage.AddChild(plate);
        return stage;
    }

    Control BuildRight()
    {
        var card = new PanelContainer { ThemeTypeVariation = "Card", CustomMinimumSize = new Vector2(500, 0) };
        var col = Ui.VBox(10);
        card.AddChild(col);

        var tabs = Ui.HBox(18);
        var group = new ButtonGroup();
        foreach (var (tab, title) in Tabs)
        {
            var t = tab;
            var b = new Button { Text = title, ThemeTypeVariation = "NavButton", ToggleMode = true, ButtonGroup = group, FocusMode = FocusModeEnum.None };
            b.AddThemeFontSizeOverride("font_size", 13);
            b.Pressed += () => ShowTab(t, slot: null);
            _tabButtons[tab] = b;
            tabs.AddChild(b);
        }
        col.AddChild(tabs);
        col.AddChild(Ui.Rule(460));

        // Status
        var statusScroll = new ScrollContainer { SizeFlagsVertical = SizeFlags.ExpandFill, HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
        _statusBody = Ui.VBox(8);
        _statusBody.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        statusScroll.AddChild(_statusBody);
        _statusView = statusScroll;
        col.AddChild(_statusView);

        // Browser
        var browse = Ui.VBox(8);
        browse.SizeFlagsVertical = SizeFlags.ExpandFill;
        var head = Ui.HBox(8);
        _browseTitle = Ui.Label("", "HeaderSmall");
        _browseTitle.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        head.AddChild(_browseTitle);
        _sortPicker = new OptionButton { TooltipText = "Sort", FocusMode = FocusModeEnum.None };
        foreach (var s in new[] { "By name", "By weight", "By power", "Newest first", "By tier", "By rarity", "Favorites first" }) _sortPicker.AddItem(s);
        _sortPicker.ItemSelected += i => { _sort = (Sort)(int)i; RefreshBrowser(); };
        head.AddChild(BuildShowPicker());
        head.AddChild(_sortPicker);
        browse.AddChild(head);
        _filter = new LineEdit { PlaceholderText = "Search", ClearButtonEnabled = true };
        _filter.TextChanged += _ => RefreshBrowser();
        browse.AddChild(_filter);
        _itemScroll = new ScrollContainer { CustomMinimumSize = new Vector2(0, 160), HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
        _itemGrid = new GridContainer { Columns = 6 };
        _itemGrid.AddThemeConstantOverride("h_separation", 8);
        _itemGrid.AddThemeConstantOverride("v_separation", 8);
        _itemScroll.AddChild(_itemGrid);
        browse.AddChild(_itemScroll);
        browse.AddChild(Ui.Rule(460));
        var detailScroll = new ScrollContainer { SizeFlagsVertical = SizeFlags.ExpandFill, HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
        _detail = Ui.VBox(4);
        _detail.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        detailScroll.AddChild(_detail);
        browse.AddChild(detailScroll);
        var buttons = Ui.HBox(8);
        _equip = new Button { Text = "EQUIP", ThemeTypeVariation = "PrimaryButton", SizeFlagsHorizontal = SizeFlags.ExpandFill, Disabled = true };
        _equip.AddThemeFontSizeOverride("font_size", 15);
        _equip.Pressed += () => { if (_highlighted != null) EquipItem(_highlighted); };
        _unequip = new Button { Text = "Remove", Disabled = true };
        _unequip.Pressed += () => { if (_selectedSlot is EquipSlot s && _draft != null) RemoveFrom(s); };
        _inspect = new Button { Text = "Inspect", Disabled = true, TooltipText = "Turn the item alone on the stage" };
        _inspect.Pressed += InspectHighlighted;
        buttons.AddChild(_equip);
        buttons.AddChild(_unequip);
        buttons.AddChild(_inspect);
        browse.AddChild(buttons);
        _browseView = browse;
        col.AddChild(_browseView);

        ShowTab(Tab.Status, null);
        return Ui.Margin(card, 0, 20, 28, 20);
    }

    // ================================================================ loading (one character: DS3's)

    /// <summary>
    /// The shared character in play changed (the top bar's list or Settings, Characters): the save is read again and the
    /// page shows the character of the slot the settings now name, instead of the one picked before the switch.
    /// </summary>
    public void CharacterSwitched()
    {
        if (IsNodeReady()) LoadCharacters();
    }

    void LoadCharacters()
    {
        // Over a running game the page stays on it: its save is read again, its live gear put back on.
        if (_live is Game liveGame && (_liveIds != null || _liveRaw != null))
        {
            var (ids, raw) = (_liveIds, _liveRaw);
            _liveBase = null;
            if (ids != null) ShowLive(liveGame, ids);
            if (raw is { } r) ShowLiveInventory(liveGame, r.Items, r.BoxKnown);
            return;
        }
        if (_mode == PlayMode.Classic)
        {
            LoadClassicCharacters();
            return;
        }
        var save = SaveLocator.Pick(Home, _settings.For(Home).SavePath, SaveLocator.Find(Home));
        _characters = [];
        _characterPicker.Clear();
        _characterPicker.Visible = false;
        if (save == null)
        {
            SetStatus("No DS3 save yet.  \"Other save…\" opens one by hand.");
            ShowCharacter(null);
            return;
        }
        var result = _loader.Load(Home, save.Path);
        // The shared character wears its loadout as the launcher holds it now, not what DS3 last saw (SharedLook).
        DSCollection.Core.Migration.LauncherCharacter? master = null;
        try { master = Roster?.Store?.Load(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException) { GD.Print($"Equipment: {ex.Message}"); }
        _characters = result.Characters.Select(c => c with { Character = SharedLook.Wearing(c.Character, master) }).ToList();
        foreach (var c in _characters) _characterPicker.AddItem(c.Label);
        _characterPicker.Visible = _characters.Count > 0;
        if (result.Errors.Count > 0) SetStatus(string.Join("  ·  ", result.Errors.Take(2)));
        if (_characters.Count == 0)
        {
            ShowCharacter(null);
            return;
        }
        int wanted = _settings.For(Home).Slot is int slot ? Math.Max(0, _characters.ToList().FindIndex(c => c.Character.Slot == slot)) : 0;
        // The shared character in play is the one a launch plays: when its DS3 slot is in this save, show that slot, not a
        // slot the settings remember from before a switch.
        if (ActiveSharedSlot() is { } inPlay && SameSave(inPlay.SavePath, save.Path)
            && _characters.ToList().FindIndex(c => c.Character.Slot == inPlay.Slot) is >= 0 and var active)
            wanted = active;
        // DSC_CHARACTER=<name> (automated runs): show that character of the save, without remembering the choice.
        if (DevHooks.Enabled && System.Environment.GetEnvironmentVariable("DSC_CHARACTER") is { Length: > 0 } named
            && _characters.ToList().FindIndex(c => c.Character.Name.Equals(named, StringComparison.OrdinalIgnoreCase)) is >= 0 and var byName)
        {
            _characterPicker.Select(byName);
            ShowCharacter(_characters[byName]);
            return;
        }
        _characterPicker.Select(wanted);
        SelectCharacter(wanted);
    }

    /// <param name="picked">The player chose it in the picker (not the automatic choice when the save is read).</param>
    void SelectCharacter(int index, bool picked = false)
    {
        if (index < 0 || index >= _characters.Count) return;
        var c = _characters[index];
        if (_mode == PlayMode.Classic)
        {
            // Classic's own save is never configured or written: only which character to show is remembered.
            ClassicSlotChosen?.Invoke(_classicGame, c.Character.Slot);
            ShowCharacter(c);
            return;
        }
        // Another shared character's slot: playing it means switching to that character (Michael, 2026-11-16: picking
        // MASTER and booting DS3 loaded MP). The root switches, then this page reads the save again.
        if (picked && SharedCharacterPicked != null && SetAsideCharacterAt(c.Character.Slot, c.SavePath) is { } name)
        {
            ShowPickNote($"Switching to {name}…");
            SharedCharacterPicked.Invoke(c.Character.Slot, c.SavePath);
            return;
        }
        _settings.For(Home).Slot = c.Character.Slot;
        _settings.For(Home).SavePath = c.SavePath;
        SaveSettings();
        ShowCharacter(c);
    }

    /// <summary>
    /// The root's answer to <see cref="SharedCharacterPicked"/>. Either way the picker goes back to the shared character in
    /// play (the new one after a switch, the old one when the switch was refused) and the line says what happened.
    /// </summary>
    public void SharedCharacterSwitched(bool ok, string message)
    {
        if (!ok) LoadCharacters();   // a switch that worked has already reloaded the page (CharacterSwitched)
        ShowPickNote(ok ? message : $"{message}  Still playing the character shown.");
    }

    static bool SameSave(string? a, string b)
    {
        if (string.IsNullOrEmpty(a)) return true;
        try { return string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return string.Equals(a, b, StringComparison.OrdinalIgnoreCase); }
    }

    /// <summary>Classic Mode: the chosen game's own characters, from the save its Classic launches play.</summary>
    void LoadClassicCharacters()
    {
        var game = _classicGame;
        _characters = [];
        _characterPicker.Clear();
        _characterPicker.Visible = false;
        SetStatus("");
        string? path = null;
        try { path = ClassicSaveOf(game); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException) { SetStatus(ex.Message); }
        if (path == null)
        {
            SetStatus($"No save of {ModeStyle.Short(game)}'s own found. Its first Classic journey starts one at the game's title screen.");
            ShowCharacter(null);
            return;
        }
        var result = _loader.Load(game, path);
        _characters = result.Characters;
        foreach (var c in _characters) _characterPicker.AddItem(c.Label);
        _characterPicker.Visible = _characters.Count > 0;
        if (result.Errors.Count > 0) SetStatus(string.Join("  ·  ", result.Errors.Take(2)));
        if (_characters.Count == 0)
        {
            ShowCharacter(null);
            return;
        }
        int wanted = ClassicSlotOf(game) is int slot ? Math.Max(0, _characters.ToList().FindIndex(c => c.Character.Slot == slot)) : 0;
        _characterPicker.Select(wanted);
        ShowCharacter(_characters[wanted]);
    }

    void PickSaveFile()
    {
        var dialog = new FileDialog
        {
            FileMode = FileDialog.FileModeEnum.OpenFile,
            Access = FileDialog.AccessEnum.Filesystem,
            Filters = ["*.sl2 ; Dark Souls III saves"],
            Title = "Open a DS3 save",
            UseNativeDialog = true,
        };
        dialog.FileSelected += path =>
        {
            _settings.For(Home).SavePath = path;
            _settings.For(Home).Slot = null;
            LoadCharacters();
            dialog.QueueFree();
        };
        dialog.Canceled += dialog.QueueFree;
        AddChild(dialog);
        dialog.PopupCentered(new Vector2I(900, 600));
    }

    void ShowCharacter(LoadedCharacter? c)
    {
        _current = c;
        if (_draft != null) _draft.Changed -= OnDraftChanged;
        _draft = c == null ? null : new LoadoutDraft(c.Character, _rules);
        // DSC_BARE_HEAD=1 takes the helmet off (for screenshots of the head and neck).
        if (_draft != null && System.Environment.GetEnvironmentVariable("DSC_BARE_HEAD") == "1") _draft.Unequip(new EquipSlot(SlotKind.Head, 0));
        if (_draft != null) _draft.Changed += OnDraftChanged;
        // Saved loadouts belong to the shared character: none in Classic.
        _loadouts.Bind(OwnView ? null : _draft);
        // Classic: each game's own character on its own game's body.
        if (OwnView && c != null) SetPresentation(c.Character.Game);
        _selectedSlot = null;
        _highlighted = null;
        if (c == null)
        {
            _name.Text = "No character";
            _subtitle.Text = _mode == PlayMode.Classic ? "" : "Made on your first journey to Lothric";
            _humanity.Show(null);
        }
        else
        {
            var ch = c.Character;
            _name.Text = ch.Name;
            _subtitle.Text = $"{c.StartingClass ?? "Class unknown"}  ·  Soul Level {ch.SoulLevel}" + (ch.NewGamePlus is int ng and > 0 ? $"  ·  NG+{ng}" : "");
            _humanity.Show(c.Humanity);
        }
        BuildEquipment(c);
        // Whose body the character is drawn on means nothing without a character.
        if (_presentationRow != null) _presentationRow.Visible = c != null && !OwnView;
        DraftChanged?.Invoke();
        ShowTab(Tab.Status, null);
        RefreshStatus();
        RefreshPreview();
        // Ids the save names but the held inventory lacks: for the log, not a line on the page.
        if (_draft?.Notes.Count > 0) foreach (var note in _draft.Notes) GD.Print($"[equipment] {note}");
    }

    /// <summary>Only the look changes: the same character drawn on another game's body, face and skeleton.</summary>
    void SetPresentation(Game game)
    {
        LauncherMood.Set(game);
        _view.SetPresentation(game);
    }

    // ================================================================ equipment tiles

    void BuildEquipment(LoadedCharacter? c)
    {
        _equipBox.QueueFreeChildren();
        _slotTiles.Clear();
        if (_draft == null) return;
        var group = new ButtonGroup { AllowUnpress = true };

        HBoxContainer Row(params (string Caption, IEnumerable<EquipSlot> Slots, float Size)[] parts)
        {
            var row = Ui.HBox(28);
            foreach (var (caption, slots, size) in parts)
            {
                var list = slots.ToList();
                if (list.Count == 0) continue;
                var block = Ui.VBox(8);  // room for the focus brackets, which reach past the tile, under the caption
                block.AddChild(Ui.Label(caption, "Caption"));
                var tiles = Ui.HBox(8);
                foreach (var slot in list)
                {
                    var tile = new ItemTile(size, ShortLabel(slot)) { ButtonGroup = group, TooltipText = slot.Label };
                    var s = slot;
                    tile.Toggled += on => { if (on) SelectSlot(s); };
                    tile.FocusEntered += () => HoverSlot(s);
                    tile.MouseEntered += () => HoverSlot(s);
                    tile.GuiInput += e =>
                    {
                        if (e is InputEventMouseButton { ButtonIndex: MouseButton.Right, Pressed: true } && !ReadOnly && _draft?[s] != null) RemoveFrom(s);
                    };
                    _slotTiles[slot] = tile;
                    tiles.AddChild(tile);
                }
                block.AddChild(tiles);
                row.AddChild(block);
            }
            return row;
        }

        _equipBox.AddChild(Row(("RIGHT HAND", _draft.Slots.Where(s => s.Kind == SlotKind.RightHand), 70),
                               ("LEFT HAND", _draft.Slots.Where(s => s.Kind == SlotKind.LeftHand), 70)));
        _equipBox.AddChild(Ui.Margin(Row(("ARMOR", _draft.Slots.Where(s => s.IsArmor), 70)), 0, 4, 0, 0));
        _equipBox.AddChild(Ui.Margin(Row(("RINGS", _draft.Slots.Where(s => s.Kind == SlotKind.Ring), 70)), 0, 4, 0, 0));
        var spells = _draft.Slots.Where(s => s.Kind == SlotKind.Spell).ToList();
        _equipBox.AddChild(Ui.Margin(Row(("ATTUNED SPELLS", spells.Take(5), 52)), 0, 4, 0, 0));
        if (spells.Count > 5) _equipBox.AddChild(Row(("", spells.Skip(5), 52)));
        foreach (var slot in _slotTiles.Keys) UpdateSlotTile(slot);
        PassThrough(_equipBox);
        CallDeferred(MethodName.FocusFirstSlot);
    }

    /// <summary>
    /// The layout boxes of the slot column let the pointer through to the character behind the page (BuildLayout), so a
    /// drag that starts on the model where it reaches over the column still turns it; tiles and buttons keep their clicks.
    /// </summary>
    static void PassThrough(Control root)
    {
        // Plain boxes only: a box of the page's own (the humanity badge, with its tooltip) keeps its pointer.
        var type = root.GetType();
        bool plain = type == typeof(VBoxContainer) || type == typeof(HBoxContainer) || type == typeof(MarginContainer);
        if (plain && root.MouseFilter == MouseFilterEnum.Pass) root.MouseFilter = MouseFilterEnum.Ignore;
        foreach (var child in root.GetChildren())
            if (child is Control c) PassThrough(c);
    }

    void FocusFirstSlot()
    {
        if (IsVisibleInTree() && _slotTiles.Count > 0 && GetViewport().GuiGetFocusOwner() == null) _slotTiles.Values.First().GrabFocus();
    }

    static string ShortLabel(EquipSlot slot) => slot.Kind switch
    {
        SlotKind.RightHand => $"R{slot.Index + 1}",
        SlotKind.LeftHand => $"L{slot.Index + 1}",
        SlotKind.Ring => $"Ring {slot.Index + 1}",
        SlotKind.Spell => $"{slot.Index + 1}",
        _ => slot.Kind.ToString(),
    };

    void UpdateSlotTile(EquipSlot slot)
    {
        if (!_slotTiles.TryGetValue(slot, out var tile) || _draft == null) return;
        var item = _draft[slot];
        tile.Clear();
        if (item == null) return;
        tile.SetItem(item.Upgrade > 0 ? $"+{item.Upgrade}" : item.Quantity > 1 && item.Category is ItemCategory.Goods ? item.Quantity.ToString() : "", false);
        bool unusable = Unusable(item);
        tile.SetUnusable(unusable);
        tile.TooltipText = $"{slot.Label}: {ItemText(item)}" + (unusable ? "\nRequirements not met" : "");
        InventoryData.Icon(_draft.Game, item, tex =>
        {
            if (_draft != null && _draft[slot] == item) tile.SetIcon(tex);
        });
    }

    void RefreshSlotIcons()
    {
        foreach (var slot in _slotTiles.Keys) UpdateSlotTile(slot);
    }

    void HoverSlot(EquipSlot slot)
    {
        _slotTitle.Text = slot.Label;
        _slotItem.Text = _draft?[slot] is { } item ? ItemText(item) : "Empty";
    }

    void SelectSlot(EquipSlot slot)
    {
        _selectedSlot = slot;
        ShowTab(TabFor(slot), slot);
        // Pad: straight into the list.
        CallDeferred(MethodName.FocusFirstItem);
    }

    static Tab TabFor(EquipSlot slot) => slot.Kind switch
    {
        SlotKind.RightHand or SlotKind.LeftHand => Tab.Weapons,
        SlotKind.Ring => Tab.Rings,
        SlotKind.Spell => Tab.Spells,
        _ => Tab.Armor,
    };

    /// <summary>The character's DS3 stats fall short of the item's requirements (the games' X).</summary>
    bool Unusable(InventoryItem item) => !Requirements.Check(Home, InventoryData.Ready?.Details(item), RequirementsView.ForChecks(_current?.Character)).Met;

    void OnDraftChanged(EquipSlot slot)
    {
        DraftChanged?.Invoke();
        UpdateSlotTile(slot);
        HoverSlot(slot);
        RefreshBrowser();
        RefreshStatus();
        if (slot.IsArmor || (slot.Kind is SlotKind.RightHand or SlotKind.LeftHand && slot.Index == 0)) RefreshPreview();
    }

    // ================================================================ tabs and the item browser

    void ShowTab(Tab tab, EquipSlot? slot)
    {
        _tab = tab;
        if (slot == null)
        {
            _selectedSlot = null;
            foreach (var t in _slotTiles.Values) t.SetPressedNoSignal(false);
        }
        _tabButtons[tab].SetPressedNoSignal(true);
        _statusView.Visible = tab == Tab.Status;
        _browseView.Visible = tab != Tab.Status;
        if (tab != Tab.Status)
        {
            _filter.Text = "";
            RefreshBrowser();
        }
    }

    IEnumerable<InventoryItem> ItemsForTab()
    {
        if (_draft == null) return [];
        if (_selectedSlot is EquipSlot slot) return _draft.Candidates(slot);
        return _draft.Held.Where(i => _tab switch
        {
            Tab.Weapons => i.Category == ItemCategory.Weapon,
            Tab.Armor => i.Category == ItemCategory.Armor,
            Tab.Rings => i.Category == ItemCategory.Ring,
            Tab.Spells => i.Category == ItemCategory.Spell,
            _ => i.Category is ItemCategory.Goods or ItemCategory.Ammo or ItemCategory.Other,
        });
    }

    double Power(InventoryItem item)
    {
        var d = InventoryData.Ready?.Details(item);
        if (d == null) return 0;
        return item.Category switch
        {
            ItemCategory.Weapon => d.Stats.Where(s => s.Group == "Attack").Sum(s => s.Value),
            ItemCategory.Armor => d.Stats.Where(s => s.Group == "Absorption").Sum(s => s.Value),
            _ => 0,
        };
    }

    void RefreshBrowser()
    {
        if (_itemGrid == null || _tab == Tab.Status) return;
        _itemGrid.QueueFreeChildren();
        _listed.Clear();
        int version = ++_listVersion;
        string filter = _filter.Text.Trim();
        _browseTitle.Text = _selectedSlot is EquipSlot slot ? slot.Label : Tabs.First(t => t.Tab == _tab).Title;
        _unequip.Disabled = _selectedSlot is not EquipSlot s2 || _draft?[s2] == null;
        var items = ItemsForTab().Where(i => (filter.Length == 0 || ItemText(i).Contains(filter, StringComparison.OrdinalIgnoreCase)) && PassesShow(i));
        items = _sort switch
        {
            Sort.Weight => items.OrderBy(i => InventoryData.Ready?.Details(i)?.Weight ?? 0).ThenBy(ItemText),
            Sort.Power => items.OrderByDescending(Power).ThenBy(ItemText),
            Sort.Newest => items.Reverse(),
            Sort.Tier => items.OrderBy(i => TierOf(i)?.Tier ?? 99).ThenBy(ItemText),
            Sort.Rarity => items.OrderByDescending(i => TierOf(i) is { } t ? (int)t.Rarity : -1).ThenBy(i => TierOf(i)?.Tier ?? 99).ThenBy(ItemText),
            Sort.Favorites => items.OrderByDescending(IsFavorite).ThenBy(ItemText),
            _ => items.OrderBy(i => i.Name ?? "￿").ThenBy(i => i.Id),
        };
        var group = new ButtonGroup();
        foreach (var item in items)
        {
            var where = _draft!.SlotOf(item);
            bool unusable = Unusable(item);
            var tile = new ItemTile(68)
            {
                ButtonGroup = group,
                TooltipText = ItemText(item) + (where is EquipSlot w ? $"  (equipped: {w.Label})" : "") + TierTooltip(item) + (unusable ? "\nRequirements not met" : ""),
            };
            tile.SetItem(item.Upgrade > 0 ? $"+{item.Upgrade}" : item.Quantity > 1 && item.Category != ItemCategory.Weapon ? item.Quantity.ToString() : "", where != null);
            tile.SetUnusable(unusable);
            AddTileMarks(tile, item);
            var it = item;
            tile.FocusEntered += () => Highlight(it);
            tile.MouseEntered += () => Highlight(it);
            tile.Pressed += () =>
            {
                if (_selectedSlot != null) EquipItem(it);
                else Highlight(it);
            };
            _itemGrid.AddChild(tile);
            _listed.Add(item);
            InventoryData.Icon(_draft.Game, item, tex => { if (version == _listVersion) tile.SetIcon(tex); });
        }
        if (_listed.Count == 0)
        {
            var empty = Ui.Label(_selectedSlot != null ? "Nothing you carry fits this slot." : "Nothing here.", "ItalicLabel");
            _itemGrid.AddChild(empty);
        }
        // Keep the detail on the equipped item of the slot, or the first one listed.
        var show = _selectedSlot is EquipSlot sel && _draft?[sel] is { } eq ? eq : _listed.FirstOrDefault();
        Highlight(show);
    }

    void FocusFirstItem()
    {
        if (_itemGrid.GetChildCount() > 0 && _itemGrid.GetChild(0) is ItemTile t) t.GrabFocus();
    }

    void Highlight(InventoryItem? item)
    {
        _highlighted = item;
        _equip.Disabled = item == null || _selectedSlot == null || (_selectedSlot is EquipSlot s && _draft?[s] == item)
            // Over a running game: only the slots its equip calls take (spells stay in its own menu).
            || (_live is Game g && _selectedSlot is EquipSlot ls && LiveEquipSlots.IndexOf(g, ls) == null);
        _inspect.Disabled = item == null || CharacterAssets.Ds3Row(Home, item) == null || item.Category is not (ItemCategory.Weapon or ItemCategory.Armor);
        ShowDetail(item);
    }

    void EquipItem(InventoryItem item)
    {
        if (_draft == null || _selectedSlot is not EquipSlot slot) return;
        if (LiveEdits)
        {
            // The game puts it on; its next equip message shows it here (ShowLive).
            if (_draft[slot] != item && _rules.Fits(_draft.Game, slot, item)) ApplyInGame(slot, item);
            return;
        }
        if (OwnView) return;
        if (!_draft.Equip(slot, item)) return;
        RefreshPreview();
        // Back to the slot, as in the game.
        if (_slotTiles.TryGetValue(slot, out var tile)) tile.GrabFocus();
    }

    /// <summary>
    /// The Inventory tab's Equip: the browser opens on the slot <paramref name="item"/> is in (else the first it fits),
    /// with the item highlighted, so A (or EQUIP) puts it on.
    /// </summary>
    public void OpenFor(InventoryItem item)
    {
        if (_draft == null || _draft.Held.FirstOrDefault(i => i == item) is not { } held) return;
        var slot = _draft.SlotOf(held) ?? _draft.Slots.Cast<EquipSlot?>().FirstOrDefault(s => _rules.Fits(_draft.Game, s!.Value, held));
        if (slot is not EquipSlot s) return;
        if (_slotTiles.TryGetValue(s, out var slotTile)) slotTile.SetPressedNoSignal(true);
        _selectedSlot = s;
        ShowTab(TabFor(s), s);
        Highlight(held);
        int index = _listed.IndexOf(held);
        var tiles = _itemGrid.GetChildren().OfType<ItemTile>().Where(t => !t.IsQueuedForDeletion()).ToList();
        if (index >= 0 && index < tiles.Count)
        {
            tiles[index].SetPressedNoSignal(true);
            Callable.From(() => { if (IsInstanceValid(tiles[index])) tiles[index].GrabFocus(); }).CallDeferred();
        }
    }

    void InspectHighlighted()
    {
        if (_highlighted is { } item) _view.ShowItem(Home, item, ItemText(item));
    }

    public override void _UnhandledInput(InputEvent e)
    {
        if (!IsVisibleInTree()) return;
        if (e.IsActionPressed("ui_cancel") && _tab != Tab.Status)
        {
            var back = _selectedSlot is EquipSlot s && _slotTiles.TryGetValue(s, out var tile) ? tile : null;
            ShowTab(Tab.Status, null);
            RefreshPreview();
            back?.GrabFocus();
            AcceptEvent();
        }
    }

    // ================================================================ item detail (and compare)

    void ShowDetail(InventoryItem? item)
    {
        _detail.QueueFreeChildren();
        if (item == null) return;
        var catalog = InventoryData.Ready;
        var d = catalog?.Details(item);
        // Compare with what the selected slot holds now.
        var equipped = _selectedSlot is EquipSlot slot ? _draft?[slot] : null;
        var e = equipped != null && equipped != item ? catalog?.Details(equipped) : null;

        var head = Ui.HBox(14);
        var icon = new TextureRect { CustomMinimumSize = new Vector2(96, 96), ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered };
        InventoryData.Icon(Home, item, tex => { if (_highlighted == item) icon.Texture = tex; });
        head.AddChild(icon);
        var titles = Ui.VBox(0);
        titles.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        var name = Ui.Label(ItemText(item), "HeaderMedium");
        name.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        titles.AddChild(name);
        titles.AddChild(Ui.Label(d?.Kind ?? item.Category.ToString(), "ItalicLabel"));
        AddTierLine(titles, item);
        if (d != null && d.Weight > 0) titles.AddChild(Ui.Label($"Weight {d.Weight:0.0}" + Delta(d.Weight, e?.Weight, lowerIsBetter: true, "0.0"), "BodyLabel"));
        if (_draft?.SlotOf(item) is EquipSlot w) titles.AddChild(Ui.Label($"EQUIPPED  ·  {w.Label}", "Caption"));
        head.AddChild(titles);
        _detail.AddChild(head);

        if (d == null)
        {
            _detail.AddChild(Ui.Label(catalog == null ? "Reading item data…" : "No DS3 data for this item.", "DimLabel"));
            return;
        }

        // Requirements first, where a shortfall is seen without scrolling.
        RequirementsView.Add(_detail, Home, d, _current?.Character);
        AddEquipPreview(item);

        foreach (var group in d.Stats.GroupBy(s => s.Group))
        {
            _detail.AddChild(Ui.Margin(Ui.Label(group.Key, "Caption"), 0, 8, 0, 0));
            // Two stats per row: name, value, change against the equipped item.
            var grid = new GridContainer { Columns = 6 };
            grid.AddThemeConstantOverride("h_separation", 10);
            foreach (var stat in group)
            {
                var other = e?.Stats.FirstOrDefault(x => x.Group == stat.Group && x.Name == stat.Name);
                grid.AddChild(Ui.Label(stat.Name, "BodyLabel"));
                var v = Ui.Label(stat.Text, "ValueLabel", HorizontalAlignment.Right);
                v.CustomMinimumSize = new Vector2(46, 0);
                grid.AddChild(v);
                var delta = Ui.Label(Delta(stat.Value, other?.Value, stat.LowerIsBetter, stat.Format), "BodyLabel");
                delta.CustomMinimumSize = new Vector2(64, 0);
                ColorDelta(delta, stat.Value, other?.Value, stat.LowerIsBetter);
                grid.AddChild(delta);
            }
            _detail.AddChild(grid);
        }


        if (d.Effect is { Length: > 0 } effect)
        {
            var l = Ui.Label(effect, "BodyLabel");
            l.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            _detail.AddChild(Ui.Margin(l, 0, 8, 0, 0));
        }
        if (d.Lore is { Length: > 0 } lore)
        {
            var l = Ui.Label(lore, "ItalicLabel");
            l.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            _detail.AddChild(Ui.Margin(l, 0, 8, 0, 0));
        }
    }

    IReadOnlyDictionary<string, int> CharacterStats() =>
        _current?.Character.Stats.ToDictionary(kv => kv.Key.ToUpperInvariant(), kv => kv.Value) ?? new Dictionary<string, int>();

    /// <summary>Your status with the draft as it is, or with <paramref name="item"/> put in <paramref name="slot"/>.</summary>
    IReadOnlyList<ItemStat>? StatusWith(EquipSlot? slot, InventoryItem? item)
    {
        if (InventoryData.Ready is not { } catalog || _draft is not { } draft) return null;
        return LoadoutStats.Of(catalog, draft.Slots, s => slot is EquipSlot target && s == target ? item : draft[s], CharacterStats());
    }

    /// <summary>
    /// The game's equip preview: what equipping the item in the chosen slot does to your status (attack rating,
    /// absorption, resistances, poise, weight), each change with an arrow, green when better and red when worse.
    /// </summary>
    void AddEquipPreview(InventoryItem item)
    {
        if (_selectedSlot is not EquipSlot slot || _draft is not { } draft || draft[slot] == item) return;
        if (!draft.Candidates(slot).Contains(item)) return;
        var before = StatusWith(null, null);
        var after = StatusWith(slot, item);
        if (before == null || after == null) return;
        var changes = after.Select(a => (After: a, Before: before.FirstOrDefault(b => b.Group == a.Group && b.Name == a.Name)))
            .Where(x => x.Before == null || Math.Abs(x.Before.Value - x.After.Value) >= 0.05).ToList();
        _detail.AddChild(Ui.Margin(Ui.Label($"IF EQUIPPED  ·  {slot.Label}", "Caption"), 0, 8, 0, 0));
        if (changes.Count == 0)
        {
            _detail.AddChild(Ui.Label("No change to your status.", "DimLabel"));
            return;
        }
        var grid = new GridContainer { Columns = 4 };
        grid.AddThemeConstantOverride("h_separation", 12);
        foreach (var (a, b) in changes)
        {
            var name = Ui.Label(a.Group is "Absorption" or "Resistance" or "Equipment" ? a.Name : $"{a.Group} {a.Name.ToLowerInvariant()}", "BodyLabel");
            name.CustomMinimumSize = new Vector2(150, 0);
            grid.AddChild(name);
            var was = Ui.Label(b?.Text ?? "–", "DimLabel", HorizontalAlignment.Right);
            was.CustomMinimumSize = new Vector2(46, 0);
            grid.AddChild(was);
            bool better = b == null || (a.LowerIsBetter ? a.Value < b.Value : a.Value > b.Value);
            var arrow = Ui.Label(better ? "▲" : "▼", "BodyLabel", HorizontalAlignment.Center);
            var color = better ? LauncherTheme.Good : LauncherTheme.Danger;
            arrow.AddThemeColorOverride("font_color", color);
            grid.AddChild(arrow);
            var now = Ui.Label(a.Text, "ValueLabel", HorizontalAlignment.Right);
            now.AddThemeColorOverride("font_color", color);
            now.CustomMinimumSize = new Vector2(46, 0);
            grid.AddChild(now);
        }
        _detail.AddChild(grid);
    }

    static string Delta(double value, double? other, bool lowerIsBetter, string format)
    {
        if (other is not double o || Math.Abs(value - o) < 0.05) return "";
        double diff = value - o;
        return $"  {(diff > 0 ? "▲" : "▼")} {Math.Abs(diff).ToString(format)}";
    }

    static void ColorDelta(Label label, double value, double? other, bool lowerIsBetter)
    {
        if (other is not double o || Math.Abs(value - o) < 0.05) return;
        bool better = lowerIsBetter ? value < o : value > o;
        label.AddThemeColorOverride("font_color", better ? LauncherTheme.Good : LauncherTheme.Danger);
    }

    // ================================================================ status

    void RefreshStatus()
    {
        if (_statusBody == null) return;
        _statusBody.QueueFreeChildren();
        if (_current == null)
        {
            // A quiet line, not an empty panel: what this sheet will hold once there is a character.
            var none = Ui.Label("Attributes, defences and what your character carries in each world appear here.", "ItalicLabel");
            none.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            _statusBody.AddChild(Ui.Margin(none, 0, 12, 0, 0));
            return;
        }
        var sheet = StatSheet.From(_current);
        var ch = _current.Character;

        // The one character's own numbers (DS3); the other worlds' versions follow below.
        _statusBody.AddChild(Ui.Label("ATTRIBUTES", "Caption"));
        var attrs = new GridContainer { Columns = 4 };
        attrs.AddThemeConstantOverride("h_separation", 22);
        foreach (var (stat, value) in ch.Stats)
        {
            var name = Ui.Label(stat, "BodyLabel");
            name.CustomMinimumSize = new Vector2(70, 0);
            attrs.AddChild(name);
            var v = Ui.Label(value.ToString(), "ValueLabel", HorizontalAlignment.Right);
            v.CustomMinimumSize = new Vector2(40, 0);
            attrs.AddChild(v);
        }
        _statusBody.AddChild(attrs);

        // The shared character as the other worlds see it: Cross Mode only (Classic characters are each their own).
        if (!OwnView) _statusBody.AddChild(Ui.Margin(Ui.Label("IN THE OTHER WORLDS", "Caption"), 0, 10, 0, 0));
        foreach (var g in GameInfo.All.Where(g => g.Game != Home && !OwnView))
        {
            if (!sheet.Games.TryGetValue(g.Game, out var view)) continue;
            var row = Ui.HBox(12);
            var title = Ui.Label(WorldStyle.For(g.Game).Realm, "BodyLabel");
            title.CustomMinimumSize = new Vector2(100, 0);
            row.AddChild(title);
            row.AddChild(Ui.Label($"SL {view.SoulLevel}", "ValueLabel"));
            var line = Ui.Label(string.Join("  ", view.Stats.Select(kv => $"{kv.Key}{(char)0xA0}{kv.Value}")), "DimLabel");
            line.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            line.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            row.AddChild(line);
            _statusBody.AddChild(row);
        }

        // Totals from what is equipped.
        var catalog = InventoryData.Ready;
        if (catalog != null && _draft != null && _draft.Game == Game.Ds3)
        {
            var equipped = _draft.Slots.Select(s => _draft[s]).OfType<InventoryItem>().Select(catalog.Details).OfType<ItemDetails>().ToList();
            var armor = equipped.Where(x => x.Category == ItemCategory.Armor).ToList();
            double weight = equipped.Where(x => x.Category is ItemCategory.Weapon or ItemCategory.Armor or ItemCategory.Ring).Sum(x => x.Weight);
            double poise = armor.Sum(x => x.Stats.FirstOrDefault(s => s.Name == "Poise")?.Value ?? 0);
            // Absorption stacks multiplicatively, as in the game.
            double Absorb(string kind) => (1 - armor.Aggregate(1.0, (acc, x) => acc * (1 - (x.Stats.FirstOrDefault(s => s.Group == "Absorption" && s.Name == kind)?.Value ?? 0) / 100))) * 100;
            _statusBody.AddChild(Ui.Margin(Ui.Label("EQUIPMENT", "Caption"), 0, 10, 0, 0));
            var totals = new GridContainer { Columns = 4 };
            totals.AddThemeConstantOverride("h_separation", 22);
            void T(string label, string value)
            {
                totals.AddChild(Ui.Label(label, "BodyLabel"));
                totals.AddChild(Ui.Label(value, "ValueLabel", HorizontalAlignment.Right));
            }
            T("Weight", weight.ToString("0.0"));
            T("Poise", poise.ToString("0.0"));
            foreach (var kind in new[] { "Physical", "Magic", "Fire", "Lightning", "Dark" }) T(kind, $"{Absorb(kind):0.0}%");
            _statusBody.AddChild(totals);
        }

        _statusBody.AddChild(Ui.Margin(Ui.Label("JOURNEY", "Caption"), 0, 10, 0, 0));
        var journey = new List<string> { $"{ch.Souls:N0} souls" };
        if (ch.Deaths is int deaths) journey.Add($"{deaths} deaths");
        journey.Add(ch.BossesDefeated.Count == 1 ? "1 lord felled" : $"{ch.BossesDefeated.Count} lords felled");
        if (ch.PlayTimeSeconds is int t) journey.Add(Roster.PlayTime(t));
        _statusBody.AddChild(Ui.Label(string.Join("  ·  ", journey), "BodyLabel"));
        if (sheet.Points == null && sheet.Notes.Count > 0)
        {
            var note = Ui.Label(sheet.Notes[0], "DimLabel");
            note.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            _statusBody.AddChild(note);
        }
    }

    // ================================================================ 3D preview

    void RefreshPreview()
    {
        if (_draft == null || _current == null) _view.ShowMannequin(_mode == PlayMode.Classic ? "No character in this save yet." : "Your character stands here after the first journey to Lothric.");
        else _view.ShowLoadout(_draft);
    }

    static string ItemText(InventoryItem item)
    {
        string name = item.Name ?? $"#{item.Id}";
        if (item.Infusion is { Length: > 0 } inf && !name.StartsWith(inf, StringComparison.OrdinalIgnoreCase)) name = $"{inf} {name}";
        if (item.Upgrade > 0) name += $" +{item.Upgrade}";
        return name;
    }

    // ================================================================ launch

    /// <summary>
    /// What to launch <paramref name="game"/> with: always the one DS3 character and its edited loadout; the save writer
    /// translates it into the other games. Without a character, that game's configured save and slot.
    /// </summary>
    public LaunchRequest RequestFor(Game game)
    {
        // Classic plays the game's own save as it is: no character, no loadout goes along.
        if (_mode == PlayMode.Classic) return new LaunchRequest(game, _settings.For(game).SavePath, _settings.For(game).Slot, null);
        // Over a running game the page shows that game's character, which nobody edits here: the request is the Cross
        // Mode one, with no loadout (the save writer writes the master's own, read back from the game just played).
        var current = _live != null ? _beforeLive : _current;
        // Only a loadout the player changed here goes along. An untouched draft is the save as this page last read it,
        // which can be older than what was played since (gear changed in DSR, then Travel to DS3 put the old gear back
        // on: Michael, 2026-11-18).
        var edited = _live == null && _draft is { Edited: true } d ? d.ToLoadout() : null;
        if (current != null && game == Game.Ds3)
            return new LaunchRequest(game, current.SavePath, current.Character.Slot, edited);
        if (current != null)
            return new LaunchRequest(game, _settings.For(game).SavePath, _settings.For(game).Slot, edited);
        return new LaunchRequest(game, _settings.For(game).SavePath, _settings.For(game).Slot, null);
    }

    /// <summary>Launches through the shared launcher and reports in the status line. The shell's Travel uses RequestFor directly.</summary>
    public async Task LaunchAsync(Game game)
    {
        if (_launching) return;
        _launching = true;
        try
        {
            SetStatus($"Preparing {GameInfo.Of(game).Name}…");
            var outcome = await _launcher.LaunchAsync(RequestFor(game));
            SetStatus(string.Join("  ·  ", outcome.Log));
        }
        finally { _launching = false; }
    }

    // DSC_EQUIP_NOTE=<text> (screenshots): that note instead, to check a long one stays inside the page.
    void SetStatus(string text)
    {
        if (DevHooks.Enabled && System.Environment.GetEnvironmentVariable("DSC_EQUIP_NOTE") is { Length: > 0 } forced) text = forced;
        // Several notes read as one line here; each on its own line under the pointer.
        _status.Text = text.ReplaceLineEndings("  ·  ");
        _status.TooltipText = text;
    }

    /// <summary>
    /// Where a game's own character is for the live view: Collection, the save and slot the launcher last wrote for it
    /// (its sync record); set by the root. Classic Mode uses <see cref="ClassicSaveOf"/> / <see cref="ClassicSlotOf"/>.
    /// </summary>
    public Func<Game, (string Path, int Slot)?> LiveSlotOf { get; set; } = _ => null;

    /// <summary>Whether a running game takes equipment changes from the launcher (set by the root).</summary>
    public Func<Game, bool>? EquipsInGame { get; set; }

    /// <summary>
    /// Puts an item into a slot inside the running game, or (item null) takes off the slot's piece (the last argument),
    /// through the game's own equip calls; runs off the main thread (set by the root).
    /// </summary>
    public Func<Game, EquipSlot, InventoryItem?, InventoryItem?, (bool Ok, string Message)>? EquipSlotInGame { get; set; }

    bool _liveApplying;

    /// <summary>Remove: from the draft, or over a running game inside the game.</summary>
    void RemoveFrom(EquipSlot slot)
    {
        if (_draft == null) return;
        if (LiveEdits) { if (_draft[slot] != null) ApplyInGame(slot, null); return; }
        if (!OwnView) _draft.Unequip(slot);
    }

    /// <summary>One change inside the running game, off the main thread; the answer goes in the status line.</summary>
    void ApplyInGame(EquipSlot slot, InventoryItem? item)
    {
        if (_liveApplying || _live is not Game game || EquipSlotInGame is not { } apply || _draft == null) return;
        if (LiveEquipSlots.IndexOf(game, slot) == null) { SetStatus($"{slot.Label} is set in {GameInfo.Of(game).Name}'s own menu."); return; }
        var worn = _draft[slot];
        _liveApplying = true;
        SetStatus(item != null ? $"Putting on {ItemText(item)} in {GameInfo.Of(game).Name}…" : $"Taking off {(worn != null ? ItemText(worn) : slot.Label)} in {GameInfo.Of(game).Name}…");
        _ = Task.Run(() =>
        {
            (bool Ok, string Message) r;
            try { r = apply(game, slot, item, worn); }
            catch (Exception ex) { r = (false, $"Not changed: {ex.Message}"); }
            Callable.From(() =>
            {
                _liveApplying = false;
                if (!IsInstanceValid(this)) return;
                SetStatus(r.Message);
                if (r.Ok && _slotTiles.TryGetValue(slot, out var tile) && item != null) tile.GrabFocus();
            }).CallDeferred();
        });
    }

    /// <summary>The game whose live equipment the page shows, or null.</summary>
    public Game? LiveGame => _live;

    /// <summary>The equip ids the running game last sent (its save's slot order), or null.</summary>
    public IReadOnlyList<uint>? LiveEquipIds => _live != null ? _liveIds : null;

    /// <summary>
    /// What the player has equipped in the running game right now (the overlay's "equip" message, sent on every change).
    /// The page shows that game's own character, from its save, wearing exactly this, read-only (the game holds the save);
    /// it stays live until <see cref="EndLive"/>. Michael, 2026-11-18: the overlay must read what is equipped at all times.
    /// </summary>
    public void ShowLive(Game game, IReadOnlyList<uint> ids)
    {
        if (!EnsureLiveBase(game)) return;
        var gear = LiveEquipment.ToLoadout(game, ids, _liveBase!.Character.Equipped?.Spells);
        if (gear == null) return;
        _liveIds = ids;
        if (_live == game && LiveEquipment.SameGear(gear, _liveGear)) return;
        _liveGear = gear;
        GD.Print($"Equipment: live {game}: R {string.Join(",", gear.RightHand)} L {string.Join(",", gear.LeftHand)} head {gear.Head} chest {gear.Chest} hands {gear.Hands} legs {gear.Legs} rings {string.Join(",", gear.Rings)}");
        ApplyLive(game);
    }

    /// <summary>
    /// What the player carries in the running game right now (the overlay's "inv" batch, sent on every change): held
    /// items and, when the DLL reads it, the game's own box. The page's character gets exactly these items (converted
    /// with its save reader's rules, <see cref="LiveInventory"/>); without the game's box the save's box stays.
    /// </summary>
    public void ShowLiveInventory(Game game, IReadOnlyList<LiveItem> items, bool boxKnown)
    {
        if (!EnsureLiveBase(game)) return;
        _liveRaw = (items, boxKnown);
        var converted = LiveInventory.Merge(_liveBase!.Character.Inventory, LiveInventory.ToItems(game, items), boxKnown);
        if (_live == game && LiveInventory.Same(converted, _liveItems)) return;
        _liveItems = converted;
        GD.Print($"Inventory: live {game}: {converted.Count(i => !i.InStorage)} held, {converted.Count(i => i.InStorage)} in the box{(boxKnown ? "" : " (the save's box: the game's is not read)")}");
        ApplyLive(game);
    }

    /// <summary>The game's own character as its save holds it, read once per live session (again after <see cref="LoadCharacters"/>).</summary>
    bool EnsureLiveBase(Game game)
    {
        if (_name == null) return false;
        if (_live == game && _liveBase != null) return true;
        string? path = null;
        int? slot = null;
        try
        {
            if (_mode == PlayMode.Classic) { path = ClassicSaveOf(game); slot = ClassicSlotOf(game); }
            else if (LiveSlotOf(game) is { } where) { path = where.Path; slot = where.Slot; }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException) { GD.Print($"Equipment: live: {ex.Message}"); }
        if (path == null || !File.Exists(path)) { GD.Print($"Equipment: live {game}: no save known for it; the page stays as it was"); return false; }
        var read = _loader.Load(game, path);
        var c = slot is int s ? read.Characters.FirstOrDefault(x => x.Character.Slot == s) : read.Characters.FirstOrDefault();
        if (c == null) { GD.Print($"Equipment: live {game}: slot {slot} not in {path}; the page stays as it was"); return false; }
        if (_live == null) _beforeLive = _current;
        if (_live != null && _live != game) { _liveIds = null; _liveRaw = null; }
        _liveBase = c;
        _liveGear = null;
        _liveItems = null;
        return true;
    }

    /// <summary>Shows the save's character with the live gear and items it has so far, and tells the root (<see cref="LiveCharacterChanged"/>).</summary>
    void ApplyLive(Game game)
    {
        bool entering = _live != game;
        _live = game;
        if (entering) ApplyModeChrome();
        // The same tab and selection stay when only a piece changed.
        var tab = _tab;
        var ch = _liveBase!.Character;
        var shown = _liveBase with { Character = ch with { Equipped = _liveGear ?? ch.Equipped, Inventory = _liveItems ?? ch.Inventory } };
        ShowCharacter(shown);
        if (_live != null) _characterPicker.Visible = false;
        if (!entering && tab != Tab.Status) ShowTab(tab, null);
        SetStatus($"Live from {GameInfo.Of(game).Name}");
        LiveCharacterChanged?.Invoke(game, shown);
    }

    /// <summary>
    /// The running game's character as the page shows it now (save + live gear + live items), on every change; null when
    /// the live view ends. The root hands it to the other pages (Roster, the box) in memory only: nothing is saved.
    /// </summary>
    public event Action<Game, LoadedCharacter?>? LiveCharacterChanged;

    /// <summary>The game is gone (its save read back): the page shows the shared character again, read afresh.</summary>
    public void EndLive()
    {
        if (_live is not Game ended) return;
        _live = null;
        _liveBase = _beforeLive = null;
        _liveIds = null;
        _liveGear = null;
        _liveItems = null;
        _liveRaw = null;
        LiveCharacterChanged?.Invoke(ended, null);
        ApplyModeChrome();
        LoadCharacters();
    }

    /// <summary>
    /// A game session ended and its save was read back. Over no game any more: the live view ends. Either way an
    /// untouched draft is read again, so the page (and what Travel takes along) is never older than the saves.
    /// </summary>
    public void SessionEnded(bool gameStillRunning)
    {
        if (_name == null || gameStillRunning) return;
        if (_live != null) { EndLive(); return; }
        if (_draft is not { Edited: true }) LoadCharacters();
    }

    /// <summary>
    /// Over a running game the figure stands on that game's body (Dark Souls II's over DS2), as the player sees it there;
    /// the save read stays the same, and LT / RT still switch the body. Classic Mode shows each game's own character.
    /// </summary>
    public void ShowBodyOf(Game game)
    {
        if (OwnView || !_presentation.TryGetValue(game, out var button) || _view.Presentation == game) return;
        foreach (var (g, b) in _presentation) b.SetPressedNoSignal(g == game);
        SetPresentation(game);
    }

    /// <summary>The line under the character picker (also the status line); it fades after 12 s.</summary>
    void ShowPickNote(string text)
    {
        SetStatus(text);
        _pickNote.Text = text;
        _pickNote.Visible = text.Length > 0;
        if (text.Length > 0 && IsInsideTree()) GetTree().CreateTimer(12).Timeout += () => { if (IsInstanceValid(_pickNote) && _pickNote.Text == text) _pickNote.Visible = false; };
    }

    void SaveSettings()
    {
        try { _settings.Save(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { SetStatus($"Could not save your settings: {ex.Message}"); }
    }
}

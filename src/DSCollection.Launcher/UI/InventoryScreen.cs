using DSCollection.Core.Model;
using DSCollection.Core.Stats;
using DSCollection.Launcher.Model;
using DSCollection.Launcher.Model.Inventory;
using DSCollection.Launcher.Model.Launch;
using DSCollection.Launcher.Model.Models;
using DSCollection.Launcher.Model.Saves;
using DSCollection.Launcher.Model.Stats;
using DSCollection.Launcher.UI.Render;
using Godot;

namespace DSCollection.Launcher.UI;

/// <summary>
/// The launcher's main screen: equipment slots on the left, the character in 3D in the middle, the item chooser and
/// stats on the right, and the three games along the bottom. Pick a slot, pick an item, then pick a game.
/// Edits stay in a <see cref="LoadoutDraft"/>; launching records it for the save writer. Nothing here writes a save.
/// </summary>
public partial class InventoryScreen : Control
{
    LauncherSettings _settings = null!;
    GameLauncher _launcher = null!;
    readonly CharacterLoader _loader = new();
    static EquipmentRules _rules => CharacterAssets.Rules;

    // State
    Game _shownGame;
    IReadOnlyList<LoadedCharacter> _characters = [];
    LoadedCharacter? _current;
    LoadoutDraft? _draft;
    EquipSlot? _selectedSlot;
    readonly List<InventoryItem> _listed = [];
    int _listVersion;
    bool _launching;

    // Widgets
    readonly Dictionary<Game, Button> _sourceButtons = new();
    OptionButton _characterPicker = null!;
    Label _savePath = null!;
    Label _name = null!, _subtitle = null!;
    VBoxContainer _slotsBox = null!;
    readonly Dictionary<EquipSlot, Button> _slotButtons = new();
    CharacterView _view = null!;
    Label _chooserTitle = null!;
    LineEdit _filter = null!;
    ItemList _items = null!;
    Button _equip = null!, _unequip = null!;
    Label _itemDetail = null!;
    GridContainer _launcherStats = null!, _nativeStats = null!;
    Label _statNote = null!;
    Label _vitals = null!;
    readonly Dictionary<Game, Button> _gameButtons = new();
    Label _status = null!;

    /// <summary>Set by the root before the screen enters the tree.</summary>
    public void Initialize(LauncherSettings settings, GameLauncher launcher)
    {
        _settings = settings;
        _launcher = launcher;
        _shownGame = settings.ShownGame;
    }

    public override void _Ready()
    {
        SetAnchorsPreset(LayoutPreset.FullRect);
        CharacterAssets.Configure(_settings);
        if (ItemIcons.Instance == null) AddChild(new ItemIcons { Name = "ItemIcons" });
        BuildLayout();
        LoadGame(_shownGame);
    }

    // ================================================================ layout

    void BuildLayout()
    {
        var root = new VBoxContainer { AnchorRight = 1, AnchorBottom = 1 };
        root.AddThemeConstantOverride("separation", 0);
        AddChild(root);

        root.AddChild(BuildTopBar());

        var body = new HBoxContainer { SizeFlagsVertical = SizeFlags.ExpandFill };
        body.AddThemeConstantOverride("separation", 0);
        root.AddChild(body);
        body.AddChild(BuildEquipmentPanel());
        body.AddChild(BuildCenter());
        body.AddChild(BuildRightPanel());

        root.AddChild(BuildGameBar());
    }

    Control BuildTopBar()
    {
        var bar = new PanelContainer { ThemeTypeVariation = "BarPanel" };
        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", 10);
        bar.AddChild(row);

        row.AddChild(new Label { Text = "Character from", ThemeTypeVariation = "DimLabel", VerticalAlignment = VerticalAlignment.Center });
        var group = new ButtonGroup();
        foreach (var g in GameInfo.All)
        {
            var b = new Button { Text = g.Short, ToggleMode = true, ButtonGroup = group, TooltipText = $"Show the character from your {g.Name} save" + (g.Game == Game.Ds3 ? " (home game)" : "") };
            var game = g.Game;
            b.Pressed += () => { if (_shownGame != game) LoadGame(game); };
            _sourceButtons[game] = b;
            row.AddChild(b);
        }

        _characterPicker = new OptionButton { CustomMinimumSize = new Vector2(280, 0), TooltipText = "Character slot in this save" };
        _characterPicker.ItemSelected += i => SelectCharacter((int)i);
        row.AddChild(_characterPicker);

        _savePath = new Label { ThemeTypeVariation = "DimLabel", SizeFlagsHorizontal = SizeFlags.ExpandFill, ClipText = true, VerticalAlignment = VerticalAlignment.Center };
        row.AddChild(_savePath);

        var pick = new Button { Text = "Other save…", TooltipText = "Open a different .sl2 for this game" };
        pick.Pressed += PickSaveFile;
        row.AddChild(pick);
        var reload = new Button { Text = "Reload", TooltipText = "Read the save again (after playing)" };
        reload.Pressed += () => LoadGame(_shownGame);
        row.AddChild(reload);
        return bar;
    }

    Control BuildEquipmentPanel()
    {
        var panel = new PanelContainer { CustomMinimumSize = new Vector2(330, 0) };
        var scroll = new ScrollContainer { HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
        panel.AddChild(scroll);
        _slotsBox = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _slotsBox.AddThemeConstantOverride("separation", 6);
        scroll.AddChild(_slotsBox);
        return panel;
    }

    Control BuildCenter()
    {
        var center = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsStretchRatio = 1.4f };
        center.AddThemeConstantOverride("separation", 0);

        var header = new VBoxContainer();
        header.AddThemeConstantOverride("separation", 0);
        var margin = new MarginContainer();
        margin.AddThemeConstantOverride("margin_left", 20);
        margin.AddThemeConstantOverride("margin_top", 12);
        margin.AddChild(header);
        _name = new Label { ThemeTypeVariation = "HeaderLarge", Text = "—" };
        _subtitle = new Label { ThemeTypeVariation = "DimLabel" };
        header.AddChild(_name);
        header.AddChild(_subtitle);
        center.AddChild(margin);

        _view = new CharacterView();
        center.AddChild(_view);
        return center;
    }

    Control BuildRightPanel()
    {
        var panel = new PanelContainer { CustomMinimumSize = new Vector2(400, 0) };
        var col = new VBoxContainer();
        col.AddThemeConstantOverride("separation", 8);
        panel.AddChild(col);

        _chooserTitle = new Label { ThemeTypeVariation = "HeaderSmall", Text = "Select a slot" };
        col.AddChild(_chooserTitle);
        _filter = new LineEdit { PlaceholderText = "Filter by name", ClearButtonEnabled = true };
        _filter.TextChanged += _ => RefreshItemList();
        col.AddChild(_filter);

        _items = new ItemList
        {
            SizeFlagsVertical = SizeFlags.ExpandFill, CustomMinimumSize = new Vector2(0, 220), AllowReselect = true,
            FixedIconSize = new Vector2I(56, 56), IconMode = ItemList.IconModeEnum.Left,
        };
        _items.ItemSelected += i => ShowItemDetail((int)i);
        _items.ItemActivated += i => EquipListed((int)i);
        col.AddChild(_items);

        var buttons = new HBoxContainer();
        _equip = new Button { Text = "Equip", SizeFlagsHorizontal = SizeFlags.ExpandFill, Disabled = true };
        _equip.Pressed += () => { if (_items.GetSelectedItems() is { Length: > 0 } s) EquipListed(s[0]); };
        _unequip = new Button { Text = "Remove", SizeFlagsHorizontal = SizeFlags.ExpandFill, Disabled = true };
        _unequip.Pressed += () => { if (_selectedSlot is EquipSlot slot && _draft != null) _draft.Unequip(slot); };
        buttons.AddChild(_equip);
        buttons.AddChild(_unequip);
        col.AddChild(buttons);
        _itemDetail = new Label { ThemeTypeVariation = "DimLabel", AutowrapMode = TextServer.AutowrapMode.WordSmart, CustomMinimumSize = new Vector2(0, 36) };
        col.AddChild(_itemDetail);

        col.AddChild(new HSeparator());
        col.AddChild(new Label { ThemeTypeVariation = "HeaderSmall", Text = "Attributes" });
        _launcherStats = new GridContainer { Columns = 4 };
        _launcherStats.AddThemeConstantOverride("h_separation", 14);
        col.AddChild(_launcherStats);
        _nativeStats = new GridContainer { Columns = 4 };
        _nativeStats.AddThemeConstantOverride("h_separation", 14);
        col.AddChild(_nativeStats);
        _statNote = new Label { ThemeTypeVariation = "DimLabel", AutowrapMode = TextServer.AutowrapMode.WordSmart };
        col.AddChild(_statNote);
        _vitals = new Label { ThemeTypeVariation = "DimLabel", AutowrapMode = TextServer.AutowrapMode.WordSmart };
        col.AddChild(_vitals);
        return panel;
    }

    Control BuildGameBar()
    {
        var bar = new PanelContainer { ThemeTypeVariation = "BarPanel" };
        var col = new VBoxContainer();
        bar.AddChild(col);
        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", 12);
        col.AddChild(row);
        foreach (var g in GameInfo.All)
        {
            var b = new Button
            {
                ThemeTypeVariation = "GameButton",
                Text = g.Game switch { Game.Ds3 => "DARK SOULS III", Game.Ds2 => "DARK SOULS II", _ => "DARK SOULS" },
                TooltipText = $"Start {g.Name}" + (g.Game == Game.Ds3 ? " (home game)" : ""),
                SizeFlagsHorizontal = SizeFlags.ExpandFill,
                CustomMinimumSize = new Vector2(0, 64),
            };
            var game = g.Game;
            b.Pressed += () => _ = LaunchAsync(game);
            _gameButtons[game] = b;
            row.AddChild(b);
        }
        _status = new Label { ThemeTypeVariation = "DimLabel", AutowrapMode = TextServer.AutowrapMode.WordSmart };
        col.AddChild(_status);
        return bar;
    }

    // ================================================================ loading

    void LoadGame(Game game)
    {
        _shownGame = game;
        _settings.ShownGame = game;
        SaveSettings();
        _sourceButtons[game].SetPressedNoSignal(true);
        foreach (var (g, b) in _gameButtons)
            b.Text = (g switch { Game.Ds3 => "DARK SOULS III", Game.Ds2 => "DARK SOULS II", _ => "DARK SOULS" }) + (g == game ? "  ◆" : "");

        var found = SaveLocator.Find(game);
        var save = SaveLocator.Pick(game, _settings.For(game).SavePath, found);
        _characters = [];
        _characterPicker.Clear();
        if (save == null)
        {
            _savePath.Text = $"No {GameInfo.Of(game).Short} save found. Use \"Other save…\" to pick one.";
            ShowCharacter(null);
            return;
        }
        _savePath.Text = save.Path;
        var result = _loader.Load(game, save.Path);
        _characters = result.Characters;
        foreach (var c in _characters) _characterPicker.AddItem(c.Label);
        if (result.Errors.Count > 0) SetStatus(string.Join("  ·  ", result.Errors.Take(2)));
        if (_characters.Count == 0)
        {
            ShowCharacter(null);
            return;
        }
        int wanted = _settings.For(game).Slot is int slot ? Math.Max(0, _characters.ToList().FindIndex(c => c.Character.Slot == slot)) : 0;
        _characterPicker.Select(wanted);
        SelectCharacter(wanted);
    }

    void SelectCharacter(int index)
    {
        if (index < 0 || index >= _characters.Count) return;
        var c = _characters[index];
        _settings.For(c.Game).Slot = c.Character.Slot;
        _settings.For(c.Game).SavePath = c.SavePath;
        SaveSettings();
        ShowCharacter(c);
    }

    void PickSaveFile()
    {
        var dialog = new FileDialog
        {
            FileMode = FileDialog.FileModeEnum.OpenFile,
            Access = FileDialog.AccessEnum.Filesystem,
            Filters = ["*.sl2 ; Dark Souls saves", "*.dscol ; Seamless Co-op saves"],
            Title = $"Open a {GameInfo.Of(_shownGame).Short} save",
            UseNativeDialog = true,
        };
        dialog.FileSelected += path =>
        {
            _settings.For(_shownGame).SavePath = path;
            _settings.For(_shownGame).Slot = null;
            LoadGame(_shownGame);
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
        if (_draft != null) _draft.Changed += OnDraftChanged;
        _selectedSlot = null;

        if (c == null)
        {
            _name.Text = "No character";
            _subtitle.Text = "";
        }
        else
        {
            var ch = c.Character;
            _name.Text = ch.Name;
            _subtitle.Text = $"{GameInfo.Of(ch.Game).Name}  ·  {c.StartingClass ?? "class unknown"}  ·  Soul Level {ch.SoulLevel}  ·  slot {c.MenuPosition}";
        }
        BuildSlots();
        RefreshItemList();
        RefreshStats();
        RefreshPreview();
        if (_draft?.Notes.Count > 0) SetStatus(string.Join("  ·  ", _draft.Notes.Take(2)));
    }

    // ================================================================ equipment slots

    void BuildSlots()
    {
        foreach (var child in _slotsBox.GetChildren()) child.QueueFree();
        _slotButtons.Clear();
        if (_draft == null)
        {
            _slotsBox.AddChild(new Label { Text = "Nothing to show.", ThemeTypeVariation = "DimLabel" });
            return;
        }
        var group = new ButtonGroup { AllowUnpress = true };
        void Section(string title, IEnumerable<EquipSlot> slots, int columns)
        {
            var list = slots.ToList();
            if (list.Count == 0) return;
            _slotsBox.AddChild(new Label { Text = title, ThemeTypeVariation = "HeaderSmall" });
            var grid = new GridContainer { Columns = columns, SizeFlagsHorizontal = SizeFlags.ExpandFill };
            grid.AddThemeConstantOverride("h_separation", 6);
            grid.AddThemeConstantOverride("v_separation", 6);
            foreach (var slot in list)
            {
                var b = new Button
                {
                    ThemeTypeVariation = "SlotButton",
                    ToggleMode = true,
                    ButtonGroup = group,
                    SizeFlagsHorizontal = SizeFlags.ExpandFill,
                    CustomMinimumSize = new Vector2(0, 58),
                    Alignment = HorizontalAlignment.Left,
                    TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
                    ClipText = true,
                };
                var s = slot;
                b.Toggled += on => { if (on) SelectSlot(s); else if (_selectedSlot == s) SelectSlot(null); };
                b.GuiInput += e =>
                {
                    if (e is InputEventMouseButton { ButtonIndex: MouseButton.Right, Pressed: true }) _draft?.Unequip(s);
                };
                _slotButtons[slot] = b;
                grid.AddChild(b);
                UpdateSlotButton(slot);
            }
            _slotsBox.AddChild(grid);
        }
        Section("Right Hand", _draft.Slots.Where(s => s.Kind == SlotKind.RightHand), 1);
        Section("Left Hand", _draft.Slots.Where(s => s.Kind == SlotKind.LeftHand), 1);
        Section("Armor", _draft.Slots.Where(s => s.IsArmor), 2);
        Section("Rings", _draft.Slots.Where(s => s.Kind == SlotKind.Ring), 2);
        Section("Spells", _draft.Slots.Where(s => s.Kind == SlotKind.Spell), 2);
        _slotsBox.AddChild(new Label { Text = "Right-click a slot to empty it.", ThemeTypeVariation = "DimLabel" });
    }

    void UpdateSlotButton(EquipSlot slot)
    {
        if (!_slotButtons.TryGetValue(slot, out var b) || _draft == null) return;
        var item = _draft[slot];
        string label = slot.Kind is SlotKind.Head or SlotKind.Chest or SlotKind.Hands or SlotKind.Legs ? slot.Kind.ToString() : $"{slot.Index + 1}";
        b.Text = item == null ? $"{label}\n—" : $"{label}\n{ItemText(item)}";
        b.TooltipText = item == null ? $"{slot.Label}: empty" : $"{slot.Label}: {ItemText(item)} (id {item.Id})";
        b.AddThemeColorOverride("font_color", item == null ? LauncherTheme.TextDim : LauncherTheme.Text);
    }

    void SelectSlot(EquipSlot? slot)
    {
        _selectedSlot = slot;
        _filter.Text = "";
        RefreshItemList();
        RefreshPreview();
    }

    void OnDraftChanged(EquipSlot slot)
    {
        UpdateSlotButton(slot);
        RefreshItemList();
        if (slot.IsArmor || (slot.Kind is SlotKind.RightHand or SlotKind.LeftHand && slot.Index == 0)) RefreshPreview();
    }

    // ================================================================ item chooser

    void RefreshItemList()
    {
        _items.Clear();
        _listed.Clear();
        _itemDetail.Text = "";
        _equip.Disabled = true;
        if (_draft == null || _selectedSlot is not EquipSlot slot)
        {
            _chooserTitle.Text = "Select a slot";
            _unequip.Disabled = true;
            return;
        }
        _chooserTitle.Text = slot.Label;
        _unequip.Disabled = _draft[slot] == null;
        string filter = _filter.Text.Trim();
        var candidates = _draft.Candidates(slot)
            .Where(i => filter.Length == 0 || (i.Name ?? "").Contains(filter, StringComparison.OrdinalIgnoreCase))
            .OrderBy(i => i.Name ?? "￿").ThenBy(i => i.Id);
        int version = ++_listVersion;
        foreach (var item in candidates)
        {
            var where = _draft.SlotOf(item);
            string suffix = where is EquipSlot w ? (w == slot ? "   ◆ equipped" : $"   ({w.Label})") : "";
            int index = _items.AddItem(ItemText(item) + suffix);
            if (where == slot) _items.SetItemCustomFgColor(index, LauncherTheme.Accent);
            _listed.Add(item);
            ItemIcons.Instance?.Request(_draft.Game, item, tex =>
            {
                // The list may have been rebuilt while the icon rendered.
                if (version == _listVersion && index < _items.ItemCount) _items.SetItemIcon(index, tex);
            });
        }
        if (_listed.Count == 0) _items.AddItem("Nothing in your inventory fits this slot.", selectable: false);
    }

    void ShowItemDetail(int index)
    {
        if (index < 0 || index >= _listed.Count) return;
        var item = _listed[index];
        _equip.Disabled = false;
        var parts = new List<string> { $"{item.Category} · id {item.Id}" };
        if (item.Quantity > 1) parts.Add($"×{item.Quantity}");
        bool modeled = item.Category is ItemCategory.Weapon or ItemCategory.Armor && _current != null && CharacterAssets.Ds3Row(_current.Game, item) != null;
        if (item.Category is ItemCategory.Weapon or ItemCategory.Armor && !modeled) parts.Add("no DS3 model to preview");
        _itemDetail.Text = string.Join("  ·  ", parts);
        // Inspect: the item alone on the stage, turning. Equipping (or Back) returns to the character.
        if (modeled && _current != null) _view.ShowItem(_current.Game, item, ItemText(item));
    }

    void EquipListed(int index)
    {
        if (_draft == null || _selectedSlot is not EquipSlot slot || index < 0 || index >= _listed.Count) return;
        _draft.Equip(slot, _listed[index]);
        RefreshPreview();
    }

    static string ItemText(InventoryItem item)
    {
        string name = item.Name ?? $"#{item.Id}";
        if (item.Infusion is { Length: > 0 } inf && !name.StartsWith(inf, StringComparison.OrdinalIgnoreCase)) name = $"{inf} {name}";
        if (item.Upgrade > 0) name += $" +{item.Upgrade}";
        return name;
    }

    // ================================================================ stats

    void RefreshStats()
    {
        foreach (var child in _launcherStats.GetChildren()) child.QueueFree();
        foreach (var child in _nativeStats.GetChildren()) child.QueueFree();
        _statNote.Text = "";
        _vitals.Text = "";
        if (_current == null) return;

        var sheet = StatSheet.From(_current);
        if (sheet.Points is LauncherPoints p)
        {
            foreach (var stat in Enum.GetValues<LauncherStat>())
            {
                _launcherStats.AddChild(new Label { Text = LauncherPoints.NameOf(stat), ThemeTypeVariation = "DimLabel" });
                _launcherStats.AddChild(new Label { Text = p[stat].ToString(), ThemeTypeVariation = "ValueLabel" });
            }
        }

        // Soul level in each game, home game first.
        _nativeStats.Columns = 3;
        foreach (var g in GameInfo.All)
        {
            if (!sheet.Games.TryGetValue(g.Game, out var view)) continue;
            _nativeStats.AddChild(new Label { Text = g.Short, ThemeTypeVariation = "HeaderSmall" });
            _nativeStats.AddChild(new Label { Text = $"SL {view.SoulLevel}", ThemeTypeVariation = "ValueLabel" });
            _nativeStats.AddChild(new Label
            {
                Text = string.Join(" ", view.Stats.Select(kv => $"{kv.Key} {kv.Value}")),
                ThemeTypeVariation = "DimLabel",
                AutowrapMode = TextServer.AutowrapMode.WordSmart,
                SizeFlagsHorizontal = SizeFlags.ExpandFill,
                TooltipText = view.FromSave ? "As the save holds it" : "What the launcher would write into this game (StatTranslator)",
            });
        }
        if (sheet.Points == null) _statNote.Text = string.Join(" ", sheet.Notes.Take(1));

        var ch = _current.Character;
        var vitals = new List<string> { $"Souls {ch.Souls:N0}" };
        if (ch.Deaths is int d) vitals.Add($"Deaths {d}");
        vitals.Add($"Bosses {ch.BossesDefeated.Count}");
        if (ch.PlayTimeSeconds is int t) vitals.Add($"Played {t / 3600}:{t / 60 % 60:D2}");
        if (ch.NewGamePlus is int ng && ng > 0) vitals.Add($"NG+{ng}");
        _vitals.Text = string.Join("  ·  ", vitals);
    }

    // ================================================================ 3D preview

    void RefreshPreview()
    {
        if (_draft == null || _current == null) _view.ShowMannequin("No character loaded.");
        else _view.ShowLoadout(_draft);
    }

    // ================================================================ launch

    async Task LaunchAsync(Game game)
    {
        if (_launching) return;
        _launching = true;
        foreach (var b in _gameButtons.Values) b.Disabled = true;
        try
        {
            bool same = _current != null && _current.Game == game;
            var request = new LaunchRequest(game, same ? _current!.SavePath : _settings.For(game).SavePath,
                same ? _current!.Character.Slot : _settings.For(game).Slot, same ? _draft?.ToLoadout() : null);
            SetStatus($"Preparing {GameInfo.Of(game).Name}…");
            var outcome = await _launcher.LaunchAsync(request);
            var lines = outcome.Log.ToList();
            if (!same && _current != null) lines.Insert(0, $"Loadout edits apply to {GameInfo.Of(_current.Game).Short}; carrying them into {GameInfo.Of(game).Short} waits for the save sync.");
            SetStatus(string.Join("  ·  ", lines));
        }
        finally
        {
            _launching = false;
            foreach (var b in _gameButtons.Values) b.Disabled = false;
        }
    }

    // ================================================================ helpers

    void SetStatus(string text) => _status.Text = text;

    void SaveSettings()
    {
        try { _settings.Save(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { SetStatus($"Could not save launcher.json: {ex.Message}"); }
    }
}

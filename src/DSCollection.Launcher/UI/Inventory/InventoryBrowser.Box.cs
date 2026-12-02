using DSCollection.Core.Migration;
using DSCollection.Core.Model;
using DSCollection.Launcher.Model.Inventory;
using DSCollection.Launcher.UI.Shell;
using DSCollection.Launcher.UI.Shell.Pad;
using Godot;

namespace DSCollection.Launcher.UI.Inventory;

/// <summary>
/// The shared Bottomless Box (Michael 2026-11-18): one box for the one character, the same in all three worlds. The rail's
/// "Bag | Bottomless Box" switch flips the grid between what the saves hold and what the box holds (character.json, read
/// through <see cref="SharedBoxService"/>). The card puts the selected bag item in the box, or takes a boxed one out; a
/// stack can move in part. A move changes only the character file: every world's save follows on the next travel, so the
/// bag view hides what went in (until a write takes it out of the save). Works the same in the in-game overlay. Hidden in
/// Classic play, where each game keeps its own character and box.
/// </summary>
public partial class InventoryBrowser
{
    /// <summary>The character's box. Set by the root; without it the page has no box.</summary>
    public SharedBoxService? Box { get; set; }

    bool _boxView;
    BoxState? _boxState;
    int _boxVersion;
    readonly Dictionary<OwnedItem, BoxEntry> _boxEntryOf = new(ReferenceEqualityComparer.Instance);
    // Each bag entry's save record by (world, position in the save), so Put in box moves what the save holds even where
    // the view shows less (part of the stack went in already) or a draft copy of the entry.
    readonly Dictionary<(Game, int), InventoryItem> _bagRecordOf = new();
    readonly Dictionary<Game, GameInventory> _rawByGame = new();
    List<OwnedItem> _boxItems = [];
    Button? _bagTab, _boxTab;
    Control? _boxSwitch, _bagTabRow;
    Label? _boxNote;
    (bool Ok, string Message)? _boxFlash;
    // The card's Put in box / Take out button while one is shown (pad Y focuses it).
    Button? _boxMove;

    Control BuildBoxSwitch()
    {
        var col = Ui.VBox(4);
        var row = Ui.HBox(4);
        var group = new ButtonGroup();
        Button Tab(string text, string tip, bool box)
        {
            var b = new Button
            {
                Text = text, ThemeTypeVariation = "NavButton", ToggleMode = true, ButtonGroup = group, FocusMode = FocusModeEnum.All,
                SizeFlagsHorizontal = SizeFlags.ExpandFill, TooltipText = tip, MouseDefaultCursorShape = CursorShape.PointingHand,
            };
            b.AddThemeFontSizeOverride("font_size", 15);
            b.Pressed += () => SetBoxView(box);
            row.AddChild(b);
            return b;
        }
        _bagTab = Tab("Bag", "What you carry in each world", false);
        _boxTab = Tab("Bottomless Box", "One box for your character, the same in every world", true);
        _bagTab.SetPressedNoSignal(true);
        _bagTabRow = row;
        col.AddChild(row);
        col.AddChild(BuildSplitToggle());
        _boxNote = Ui.Label("", "DimLabel");
        _boxNote.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _boxNote.AddThemeFontSizeOverride("font_size", 13);
        _boxNote.Visible = false;
        col.AddChild(_boxNote);
        _boxSwitch = col;
        // DSC_INV_BOX=1 opens on the box (screenshots).
        if (System.Environment.GetEnvironmentVariable("DSC_INV_BOX") == "1") _boxView = true;
        return col;
    }

    void PaintBoxTabs()
    {
        _bagTab?.SetPressedNoSignal(!_boxView);
        _boxTab?.SetPressedNoSignal(_boxView);
    }

    /// <summary>Whether equipment changes apply inside the running game (set by the root; DS3 so far).</summary>
    public Func<Game, bool>? EquipsInGame { get; set; }

    /// <summary>Puts the item on (true) or takes it off (false) inside the running game; confirmed by its equip stream. Off the main thread.</summary>
    public Func<Game, OwnedItem, bool, (bool Ok, string Message)>? EquipInGame { get; set; }

    static readonly HashSet<OwnedCategory> EquipKinds =
        [OwnedCategory.Weapons, OwnedCategory.Shields, OwnedCategory.Catalysts, OwnedCategory.Head, OwnedCategory.Chest, OwnedCategory.Hands, OwnedCategory.Legs, OwnedCategory.Rings];

    bool BoxAvailable => Box != null && !Classic;

    void SetBoxView(bool box)
    {
        if (box && !BoxAvailable) box = false;
        _boxView = box;
        _boxFlash = null;
        PaintBoxTabs();
        _selected = null;
        RefreshGrid();
    }

    /// <summary>Reads the box (off the main thread: character.json is 1-2 MB), then refreshes the grid.</summary>
    void ReloadBox()
    {
        if (_boxSwitch != null) _boxSwitch.Visible = BoxAvailable;
        if (!BoxAvailable) { _boxState = null; _boxView = false; return; }
        int version = ++_boxVersion;
        var service = Box!;
        Task.Run(service.Load).ContinueWith(t => Callable.From(() =>
        {
            if (version != _boxVersion || !IsInstanceValid(this)) return;
            _boxState = t.IsCompletedSuccessfully ? t.Result : new BoxState([], null, t.Exception?.GetBaseException().Message, null);
            BuildBoxItems();
            ApplyBoxToBag();
            ApplyDraft();
            if (SplitActive) _boxView = false;
            PaintBoxTabs();
            RefreshGrid();
        }).CallDeferred());
    }

    void BuildBoxItems()
    {
        _boxEntryOf.Clear();
        _boxItems = [];
        if (_boxState == null) return;
        int order = 0;
        foreach (var e in _boxState.Items)
        {
            var it = OwnedItems.Classify(e.Native, e.Item, order++, false, _catalog, _rules);
            _boxEntryOf[it] = e;
            _boxItems.Add(it);
        }
        if (_boxTab != null) _boxTab.Text = _boxItems.Count > 0 ? $"Bottomless Box  {_boxItems.Count}" : "Bottomless Box";
    }

    /// <summary>
    /// The bag view leaves out what went in the box since each save was last written (the save still holds it until the
    /// next travel), and remembers each shown entry's save record for Put in box.
    /// </summary>
    void ApplyBoxToBag()
    {
        _bagRecordOf.Clear();
        var master = _boxState?.Master;
        foreach (var (g, inv) in _rawByGame)
        {
            foreach (var i in inv.Items) _bagRecordOf[(g, i.Order)] = i.Item;
            _byGame[g] = inv;
            if (master == null || Classic) continue;
            var still = SharedBox.StillInSlot(master, g).ToList();
            if (still.Count == 0) continue;
            var items = new List<OwnedItem>(inv.Items.Count);
            foreach (var i in inv.Items)
            {
                var r = i.Item;
                if (r.InStorage) { items.Add(i); continue; }
                bool stack = r.Category is ItemCategory.Goods or ItemCategory.Ammo;
                int k = still.FindIndex(s => s.Category == r.Category && s.Id == r.Id && (stack || (s.Upgrade == r.Upgrade && string.Equals(s.Infusion, r.Infusion, StringComparison.OrdinalIgnoreCase))));
                if (k < 0) { items.Add(i); continue; }
                if (!stack) { still.RemoveAt(k); continue; }
                int boxed = 0;
                for (int j = still.Count - 1; j >= 0; j--)
                    if (still[j].Category == r.Category && still[j].Id == r.Id) { boxed += still[j].Count; still.RemoveAt(j); }
                if (boxed >= r.Quantity) continue;
                items.Add(i with { Item = r with { Quantity = r.Quantity - boxed } });
            }
            _byGame[g] = inv with { Items = items };
        }
    }

    IEnumerable<OwnedItem> BoxInWorld() => _boxItems.Where(i => _world == null || i.HeldIn == _world);

    string BoxEmptyText()
    {
        if (_boxState?.Missing is { } why) return why;
        if (_boxState == null) return "Opening the box…";
        if (_boxItems.Count == 0) return "The box is empty. Pick something in your bag and put it in: it waits here for you in every world.";
        return _search.Text.Trim().Length > 0 ? $"Nothing in the box matches \"{_search.Text.Trim()}\"." : "Nothing of this kind in the box.";
    }

    void UpdateBoxNote()
    {
        if (_boxNote == null) return;
        if (PaintSplitNote()) { _boxNote.Visible = false; return; }
        string? text = _boxFlash?.Message ?? (!_boxView ? null
            : _boxState?.Blocked ?? (_boxItems.Count > 0 ? "The same box in every world. What you take out is in your bag the next time you travel." : null));
        _boxNote.Text = text ?? "";
        _boxNote.Visible = text != null;
        if (_boxFlash is { Ok: false }) _boxNote.AddThemeColorOverride("font_color", UnusableMark.Crimson.Lightened(0.25f));
        else _boxNote.RemoveThemeColorOverride("font_color");
    }

    /// <summary>True when the running game itself puts this item on or takes it off (live, stage 2b).</summary>
    bool EquipsLive(OwnedItem item) => !item.Item.InStorage && EquipsLiveAnywhere(item);

    /// <summary>The same, wherever the item is in that game (from its box: TAKE OUT AND EQUIP).</summary>
    bool EquipsLiveAnywhere(OwnedItem item) =>
        BoxAvailable && !_boxView && Loadout?.LiveGame == item.HeldIn && Box!.MovesInGame?.Invoke(item.HeldIn) == true
        && EquipInGame != null && EquipsInGame?.Invoke(item.HeldIn) == true && EquipKinds.Contains(item.Category);

    /// <summary>Put in box / Take out, under the card (nothing in Classic play or without a character).</summary>
    void AddBoxActions(OwnedItem? item)
    {
        _boxMove = null;
        // Over a game that takes box moves (DSR: stage 2 of live sync): its own bag and box items move inside it, now,
        // with or without a shared character.
        if (item != null && BoxAvailable && !_boxView && Loadout?.LiveGame == item.HeldIn && Box!.MovesInGame?.Invoke(item.HeldIn) == true)
        {
            string world = DSCollection.Launcher.Model.GameInfo.Of(item.HeldIn).Name;
            int count = item.Stackable ? Math.Max(1, item.Item.Quantity) : 1;
            // Equipment, inside the game too where it takes equipment changes (DS3: stage 2b).
            if (EquipsLive(item) && EquipInGame is { } equip)
                AddMoveRow(item.Equipped ? "TAKE OFF" : "EQUIP", 1, item.Equipped ? $"Off, in {world}, now" : $"On, in {world}, now", _ => equip(item.HeldIn, item, !item.Equipped));
            // Gear still in the box: out through the game's own box code, then on through its equip code, one press.
            if (item.Item.InStorage && EquipsLiveAnywhere(item) && EquipInGame is { } boxEquip)
                AddMoveRow("TAKE OUT AND EQUIP", 1, $"Out of the box and on, in {world}, now", _ =>
                {
                    var taken = Box.WithdrawRecord(item.HeldIn, item.Item, 1);
                    if (!taken.Ok) return taken;
                    var on = boxEquip(item.HeldIn, item, true);
                    return on.Ok ? (true, $"{item.Name} came out of the box and is on in {world}, now.")
                        : (false, $"{item.Name} is out of the box, but not on: {on.Message}");
                });
            if (item.Item.InStorage)
                AddMoveRow("TAKE OUT", count, $"Back in your bag in {world}, now", n => Box.WithdrawRecord(item.HeldIn, item.Item, n));
            else if (item.Equipped)
                AddDim($"Equipped in {world}: take it off before it can go in the box.");
            else
                AddMoveRow("PUT IN BOX", count, $"Into the box in {world}, now", n => Box.DepositRecord(item.HeldIn, item.Item, n));
            return;
        }
        if (item == null || !BoxAvailable || _boxState?.Master is not { } master) return;
        if (IsBoxed(item))
        {
            var e = _boxEntryOf[item];
            AddMoveRow("TAKE OUT", e.Stackable && e.Quantity > 1 ? e.Quantity : 1, $"Back in your bag in every world from the next time you travel", n => Box!.Withdraw(e.Uid, n));
            if (e.InSlot.Count > 0)
                AddDim($"Still in your {Words(e.InSlot.Select(ChipLabel).ToList())} bag until you next travel there.");
            return;
        }
        if (item.Item.InStorage)
        {
            AddDim("In the shared Bottomless Box. Every game's own box is this box, so it is there in all three games, the launcher and the overlay.");
            if (item.HeldIn == Game.Ds3 && item.Item.Category is ItemCategory.Goods or ItemCategory.Ammo)
                AddDim("DS3: with the storage box's Auto-refill on, resting at a bonfire moves consumables from the box back into your bag.");
            return;
        }
        if (!_bagRecordOf.TryGetValue((item.HeldIn, item.Order), out var record)) return;
        var probe = SharedBox.UidOf(master, item.HeldIn, record);
        if (probe == null)
        {
            if (item.Catalog?.Scope == ItemScope.GameBound) AddDim("Stays in its own world, so it cannot go in the shared box.");
            return;
        }
        bool stack = item.Stackable && item.Item.Quantity > 1;
        // Part of a stack that went in already is not offered again (the view shows what is left).
        record = record with { Quantity = item.Item.Quantity };
        AddMoveRow("PUT IN BOX", stack ? item.Item.Quantity : 1,
            item.Equipped ? "It comes off and waits in the box, in every world" : "It leaves your bag in every world and waits in the box",
            n => Box!.DepositRecord(item.HeldIn, record, stack ? n : null));
    }

    static string Words(List<string> xs) => xs.Count <= 1 ? string.Join("", xs) : $"{string.Join(", ", xs.SkipLast(1))} and {xs[^1]}";

    void AddDim(string text)
    {
        var l = Ui.Label(text, "DimLabel");
        l.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _actions.AddChild(l);
    }

    void AddMoveRow(string text, int max, string tip, Func<int, (bool Ok, string Message)> move)
    {
        var row = Ui.HBox(8);
        SpinBox? count = null;
        if (max > 1)
        {
            count = new SpinBox { MinValue = 1, MaxValue = max, Value = max, Step = 1, Rounded = true, TooltipText = "How many", CustomMinimumSize = new Vector2(110, 0) };
            row.AddChild(count);
        }
        var b = new Button { Text = text, SizeFlagsHorizontal = SizeFlags.ExpandFill, TooltipText = tip, FocusMode = FocusModeEnum.All, MouseDefaultCursorShape = CursorShape.PointingHand };
        b.AddThemeFontSizeOverride("font_size", 15);
        _boxMove = b;
        // A stack dropped side by side (or Y on it): this row asks how many, all of it to start with; Enter moves.
        if (count != null && _askFor != null && ReferenceEquals(_askFor, _selected))
        {
            var ask = Ui.Label(PadInput.Device == InputDevice.Pad ? "How many? All of the stack to start with; A moves them." : "How many? All of the stack to start with; Enter moves them.", "BodyLabel");
            ask.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            ask.AddThemeColorOverride("font_color", LauncherTheme.Accent);
            _actions.AddChild(ask);
            b.ThemeTypeVariation = "PrimaryButton";
            var edit = count.GetLineEdit();
            edit.TextSubmitted += _ => { count.Apply(); if (!b.Disabled) b.EmitSignal(BaseButton.SignalName.Pressed); };
            // A pad's A types in a text field: it gets the button (all of the stack), the count one step left.
            bool pad = PadInput.Device == InputDevice.Pad;
            Callable.From(() => { if (pad) { if (IsInstanceValid(b)) b.GrabFocus(); } else if (IsInstanceValid(edit)) { edit.GrabFocus(); edit.SelectAll(); } }).CallDeferred();
        }
        b.Pressed += () =>
        {
            _askFor = null;
            b.Disabled = true;
            int n = count == null ? 1 : (int)count.Value;
            Task.Run(() => move(n)).ContinueWith(t => Callable.From(() =>
            {
                if (!IsInstanceValid(this)) return;
                var (ok, message) = t.IsCompletedSuccessfully ? t.Result : (false, t.Exception?.GetBaseException().Message ?? "failed");
                ShowBoxResult(ok, message);
            }).CallDeferred());
        };
        row.AddChild(b);
        _actions.AddChild(row);
    }

    void ShowBoxResult(bool ok, string message)
    {
        _selected = null;
        _boxFlash = (ok, message);
        UpdateBoxNote();
        if (ok) ReloadBox();
        else ShowActions(_selected);
    }
}

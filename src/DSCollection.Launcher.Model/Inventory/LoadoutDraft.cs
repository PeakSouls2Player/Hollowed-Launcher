using System.Text.Json;
using DSCollection.Core.Model;

namespace DSCollection.Launcher.Model.Inventory;

/// <summary>
/// The loadout being edited in the inventory screen. It starts from what the save has equipped and only
/// changes in memory. <see cref="ToLoadout"/> gives the Core <see cref="Loadout"/> the save writer applies
/// before a game starts; nothing here writes a save.
/// </summary>
public sealed class LoadoutDraft
{
    readonly Dictionary<EquipSlot, InventoryItem?> _equipped = new();
    readonly EquipmentRules _rules;

    public Game Game { get; }
    /// <summary>The character as its save holds it (the draft's changes are not applied to it).</summary>
    public GameCharacter Character { get; }
    public IReadOnlyList<EquipSlot> Slots { get; }
    /// <summary>Everything the character holds (not the storage box), in save order.</summary>
    public IReadOnlyList<InventoryItem> Held { get; }
    /// <summary>Equipped ids the save names but the held inventory does not contain (shown, but flagged).</summary>
    public IReadOnlyList<string> Notes { get; }

    public event Action<EquipSlot>? Changed;

    /// <summary>
    /// The player changed a slot since the draft was made from the save. Only an edited draft goes along with a launch
    /// (InventoryScreen.RequestFor): an untouched one is just the save as last read, possibly older than the game played since.
    /// </summary>
    public bool Edited { get; private set; }

    public LoadoutDraft(GameCharacter character, EquipmentRules rules)
    {
        Game = character.Game;
        Character = character;
        _rules = rules;
        Held = character.Inventory.Where(i => !i.InStorage).ToList();
        Slots = SlotLayout.For(Game, character.Equipped);
        foreach (var s in Slots) _equipped[s] = null;

        var notes = new List<string>();
        var lo = character.Equipped;
        if (lo != null)
        {
            var taken = new HashSet<InventoryItem>(ReferenceEqualityComparer.Instance);
            void Seed(EquipSlot slot, int? id)
            {
                if (id is not int v || !_equipped.ContainsKey(slot)) return;
                var match = Held.FirstOrDefault(i => i.Id == v && !taken.Contains(i) && _rules.Fits(Game, slot, i))
                            ?? Held.FirstOrDefault(i => i.Id == v && _rules.Fits(Game, slot, i));
                if (match == null)
                {
                    notes.Add($"{slot.Label}: id {v} is equipped in the save but not in the held inventory");
                    match = new InventoryItem(CategoryOf(slot), v, 1);
                }
                taken.Add(match);
                _equipped[slot] = match;
            }
            for (int i = 0; i < lo.RightHand.Length; i++) Seed(new(SlotKind.RightHand, i), lo.RightHand[i]);
            for (int i = 0; i < lo.LeftHand.Length; i++) Seed(new(SlotKind.LeftHand, i), lo.LeftHand[i]);
            Seed(new(SlotKind.Head, 0), lo.Head);
            Seed(new(SlotKind.Chest, 0), lo.Chest);
            Seed(new(SlotKind.Hands, 0), lo.Hands);
            Seed(new(SlotKind.Legs, 0), lo.Legs);
            for (int i = 0; i < lo.Rings.Length; i++) Seed(new(SlotKind.Ring, i), lo.Rings[i]);
            for (int i = 0; i < lo.Spells.Length; i++) Seed(new(SlotKind.Spell, i), lo.Spells[i]);
        }
        Notes = notes;
    }

    public InventoryItem? this[EquipSlot slot] => _equipped.GetValueOrDefault(slot);

    /// <summary>Held items that can go in <paramref name="slot"/>.</summary>
    public IEnumerable<InventoryItem> Candidates(EquipSlot slot) => Held.Where(i => _rules.Fits(Game, slot, i));

    /// <summary>The slot an item is in, if any (items are matched by reference: two Longswords are two items).</summary>
    public EquipSlot? SlotOf(InventoryItem item)
    {
        foreach (var (slot, it) in _equipped)
            if (ReferenceEquals(it, item)) return slot;
        return null;
    }

    /// <summary>
    /// Puts <paramref name="item"/> in <paramref name="slot"/>. An item can only be in one slot, so equipping it
    /// somewhere else moves it, as in the games. Returns false when the item does not fit.
    /// </summary>
    public bool Equip(EquipSlot slot, InventoryItem item)
    {
        if (!_equipped.ContainsKey(slot) || !_rules.Fits(Game, slot, item)) return false;
        if (SlotOf(item) is EquipSlot from && from != slot)
        {
            _equipped[from] = null;
            Changed?.Invoke(from);
        }
        _equipped[slot] = item;
        Edited = true;
        Changed?.Invoke(slot);
        return true;
    }

    public void Unequip(EquipSlot slot)
    {
        if (_equipped.TryGetValue(slot, out var it) && it != null)
        {
            _equipped[slot] = null;
            Edited = true;
            Changed?.Invoke(slot);
        }
    }

    public Loadout ToLoadout()
    {
        int?[] Ids(SlotKind kind) => Slots.Where(s => s.Kind == kind).OrderBy(s => s.Index).Select(s => _equipped[s]?.Id).ToArray();
        int? One(SlotKind kind) => _equipped[new EquipSlot(kind, 0)]?.Id;
        // Spells are packed: an attunement list has no gaps.
        var spells = Ids(SlotKind.Spell).Where(i => i != null).ToArray();
        return new Loadout(Ids(SlotKind.RightHand), Ids(SlotKind.LeftHand), One(SlotKind.Head), One(SlotKind.Chest),
            One(SlotKind.Hands), One(SlotKind.Legs), Ids(SlotKind.Ring), spells);
    }

    static ItemCategory CategoryOf(EquipSlot slot) => slot.Kind switch
    {
        SlotKind.RightHand or SlotKind.LeftHand => ItemCategory.Weapon,
        SlotKind.Ring => ItemCategory.Ring,
        SlotKind.Spell => ItemCategory.Spell,
        _ => ItemCategory.Armor,
    };
}

/// <summary>
/// The edited loadout the save writer should apply before launch, stored as
/// %LocalAppData%\DSCollection\pending-loadout-&lt;game&gt;.json. The save writer (owned by the launcher
/// core work) reads it; the UI only writes it.
/// </summary>
public sealed record PendingLoadout(Game Game, string SavePath, int Slot, Loadout Loadout, DateTime SavedUtc)
{
    static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static string PathFor(Game game, string? directory = null) =>
        System.IO.Path.Combine(directory ?? LauncherSettings.DefaultDirectory, $"pending-loadout-{GameInfo.Of(game).Short.ToLowerInvariant()}.json");

    public void Save(string? directory = null)
    {
        string path = PathFor(Game, directory);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        File.WriteAllText(path, JsonSerializer.Serialize(this, Json));
    }

    public static PendingLoadout? Load(Game game, string? directory = null)
    {
        string path = PathFor(game, directory);
        if (!File.Exists(path)) return null;
        try { return JsonSerializer.Deserialize<PendingLoadout>(File.ReadAllText(path), Json); }
        catch (JsonException) { return null; }
    }
}

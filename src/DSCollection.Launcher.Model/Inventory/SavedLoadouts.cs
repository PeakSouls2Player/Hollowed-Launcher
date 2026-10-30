using System.Text.Json;
using System.Text.Json.Serialization;
using DSCollection.Core.Model;

namespace DSCollection.Launcher.Model.Inventory;

/// <summary>One slot of a saved loadout: the item by param row id, with the upgrade and infusion that pick the copy.</summary>
public sealed record SavedSlot(SlotKind Kind, int Index, int Id, int Upgrade = 0, string? Infusion = null, string? Name = null)
{
    [JsonIgnore] public EquipSlot Slot => new(Kind, Index);

    [JsonIgnore] public string Text => (Name ?? $"#{Id}") + (Upgrade > 0 ? $" +{Upgrade}" : "");
}

/// <summary>A named set of equipment of the one character. Slots it does not list are empty in it.</summary>
public sealed record SavedLoadout(string Name, Game Game, IReadOnlyList<SavedSlot> Slots, DateTime SavedUtc);

/// <summary>What <see cref="SavedLoadouts.Apply"/> did: how many slots it filled and which items it could not put on.</summary>
public sealed record LoadoutApplyResult(int Equipped, IReadOnlyList<SavedSlot> Missing)
{
    public string Summary(string name) => Missing.Count switch
    {
        0 => $"“{name}” equipped",
        // The highlighted chip already names the loadout: the one line under it is for what is missing.
        1 => $"1 item missing: {Missing[0].Text}",
        int n => $"{n} items missing: {string.Join(", ", Missing.Take(3).Select(m => m.Text))}{(n > 3 ? "…" : "")}",
    };
}

/// <summary>
/// The player's named loadouts, kept in loadouts.json in the launcher folder (beside character.json). Saving takes what
/// a <see cref="LoadoutDraft"/> has on; applying puts it back on a draft through <see cref="LoadoutDraft.Equip"/>, so
/// Travel carries it into the saves like any other edit. Items the character no longer holds (sold, dropped, in
/// storage) are skipped and reported. Nothing here writes a game save.
/// </summary>
public sealed class SavedLoadouts
{
    public const string FileName = "loadouts.json";
    public const int MaxNameLength = 32;

    static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };

    readonly List<SavedLoadout> _items = [];

    public string Path { get; }
    public IReadOnlyList<SavedLoadout> Items => _items;
    /// <summary>Why the file could not be read or written, if it could not (the list then starts empty).</summary>
    public string? Problem { get; private set; }

    public event Action? Changed;

    public SavedLoadouts(string? directory = null)
    {
        Path = System.IO.Path.Combine(directory ?? LauncherSettings.DefaultDirectory, FileName);
    }

    public static SavedLoadouts Load(string? directory = null)
    {
        var s = new SavedLoadouts(directory);
        if (!File.Exists(s.Path)) return s;
        try
        {
            var file = JsonSerializer.Deserialize<LoadoutsFile>(File.ReadAllText(s.Path), Json);
            if (file?.Loadouts != null) s._items.AddRange(file.Loadouts.Where(l => !string.IsNullOrWhiteSpace(l.Name) && l.Slots != null));
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            s.Problem = $"Could not read {FileName}: {ex.Message}";
        }
        return s;
    }

    public IEnumerable<SavedLoadout> For(Game game) => _items.Where(l => l.Game == game);

    /// <summary>A free name like "Loadout 3".</summary>
    public string NextName()
    {
        for (int n = _items.Count + 1; ; n++)
            if (Find($"Loadout {n}") == null) return $"Loadout {n}";
    }

    public SavedLoadout? Find(string name) => _items.FirstOrDefault(l => string.Equals(l.Name, name.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>The draft's equipment as a loadout. A name already used is replaced (saving again overwrites it).</summary>
    public SavedLoadout Save(string name, LoadoutDraft draft, DateTime? now = null)
    {
        name = CleanName(name) ?? NextName();
        var slots = new List<SavedSlot>();
        foreach (var s in draft.Slots)
            if (draft[s] is { } it) slots.Add(new SavedSlot(s.Kind, s.Index, it.Id, it.Upgrade, it.Infusion, it.Name));
        var loadout = new SavedLoadout(name, draft.Game, slots, now ?? DateTime.UtcNow);
        int at = _items.FindIndex(l => string.Equals(l.Name, name, StringComparison.OrdinalIgnoreCase));
        if (at >= 0) _items[at] = loadout;
        else _items.Add(loadout);
        Persist();
        return loadout;
    }

    /// <summary>Renames a loadout. False when the new name is empty or another loadout has it.</summary>
    public bool Rename(SavedLoadout loadout, string newName)
    {
        int at = _items.IndexOf(loadout);
        if (at < 0 || CleanName(newName) is not { } name) return false;
        if (_items.Any(l => !ReferenceEquals(l, loadout) && string.Equals(l.Name, name, StringComparison.OrdinalIgnoreCase))) return false;
        _items[at] = loadout with { Name = name };
        Persist();
        return true;
    }

    public bool Delete(SavedLoadout loadout)
    {
        if (!_items.Remove(loadout)) return false;
        Persist();
        return true;
    }

    /// <summary>
    /// Puts <paramref name="loadout"/> on <paramref name="draft"/>: slots it leaves empty are emptied, slots it fills get
    /// the held copy that matches best (same id, upgrade and infusion, else the same id). An item the character no
    /// longer holds, or a slot the draft does not have, is skipped and that slot keeps what it had.
    /// </summary>
    public static LoadoutApplyResult Apply(SavedLoadout loadout, LoadoutDraft draft, EquipmentRules rules)
    {
        var missing = new List<SavedSlot>();
        if (loadout.Game != draft.Game) return new LoadoutApplyResult(0, loadout.Slots.ToList());

        var wanted = loadout.Slots.GroupBy(s => s.Slot).ToDictionary(g => g.Key, g => g.First());
        // Pick each slot's copy first, so two Longswords go to two hands, then empty, then equip.
        var picks = new Dictionary<EquipSlot, InventoryItem>();
        var taken = new HashSet<InventoryItem>(ReferenceEqualityComparer.Instance);
        foreach (var (slot, want) in wanted)
        {
            if (!draft.Slots.Contains(slot)) { missing.Add(want); continue; }
            var fits = draft.Held.Where(i => i.Id == want.Id && !taken.Contains(i) && rules.Fits(draft.Game, slot, i)).ToList();
            var pick = fits.FirstOrDefault(i => i.Upgrade == want.Upgrade && i.Infusion == want.Infusion && ReferenceEquals(draft[slot], i))
                       ?? fits.FirstOrDefault(i => i.Upgrade == want.Upgrade && i.Infusion == want.Infusion)
                       ?? fits.OrderByDescending(i => i.Upgrade).FirstOrDefault();
            if (pick == null) { missing.Add(want); continue; }
            taken.Add(pick);
            picks[slot] = pick;
        }
        foreach (var slot in draft.Slots)
            if (!wanted.ContainsKey(slot) || (picks.TryGetValue(slot, out var p) && !ReferenceEquals(draft[slot], p)))
                draft.Unequip(slot);
        foreach (var (slot, item) in picks)
            if (!ReferenceEquals(draft[slot], item)) draft.Equip(slot, item);
        return new LoadoutApplyResult(picks.Count, missing);
    }

    static string? CleanName(string? name)
    {
        name = name?.Trim();
        if (string.IsNullOrEmpty(name)) return null;
        return name.Length > MaxNameLength ? name[..MaxNameLength].TrimEnd() : name;
    }

    void Persist()
    {
        try
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
            string tmp = Path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(new LoadoutsFile(1, _items), Json));
            File.Move(tmp, Path, overwrite: true);
            Problem = null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Problem = $"Could not save {FileName}: {ex.Message}";
        }
        Changed?.Invoke();
    }

    sealed record LoadoutsFile(int Version, List<SavedLoadout> Loadouts);
}

using System.Text.Json;
using System.Text.Json.Serialization;
using DSCollection.Core.Model;
using DSCollection.Core.Stats;

namespace DSCollection.Core.Migration;

// The master character the launcher keeps between games, and its versioned JSON file.
// Design and rules: docs/migration.md. Every list here is plain data; Migrator does the work.

/// <summary>
/// The one shared character: launcher stat points, souls, canonical inventory (catalog keys), per-game vaults,
/// canonical loadout, and a per-game link (slot, class baseline, what was last written) plus history.
/// Mutable for System.Text.Json; Migrator never changes the instance it is given (it works on <see cref="Clone"/>).
/// </summary>
public sealed class LauncherCharacter
{
    public const string FormatName = "dscollection-launcher-character";
    /// <summary>2: items classified by the item standard (stack quantities in standard units, links with SlotOwn and
    /// Conversion). A version 1 file is read as is and upgraded by Migrator (ItemCatalogUpgrade.UpgradeLauncherFile) before
    /// Plan and ReadBack; the committed master is version 2.</summary>
    public const int CurrentFormatVersion = ItemCatalogUpgrade.LauncherFileVersion;

    public string Format { get; set; } = FormatName;
    public int FormatVersion { get; set; } = CurrentFormatVersion;

    public string Name { get; set; } = "";
    /// <summary>Launcher stat points in <see cref="LauncherStat"/> order (VGR END VIT ATN STR DEX ADP INT FTH LCK).</summary>
    public int[] Points { get; set; } = new int[LauncherPoints.StatCount];
    public long Souls { get; set; }

    /// <summary>Increases whenever the master's content changes (import, read-back with changes). A game's link is
    /// current only when it was written or read at this revision; Migrator refuses to read items back from a stale slot.</summary>
    public int Revision { get; set; } = 1;
    /// <summary>Next <see cref="LauncherItem.Uid"/> to hand out.</summary>
    public int NextUid { get; set; } = 1;

    /// <summary>Canonical (shared) items. Game-bound and unknown items never appear here: they stay in their game's vault.</summary>
    public List<LauncherItem> Inventory { get; set; } = [];
    public LauncherLoadout Loadout { get; set; } = new();

    public Dictionary<Game, GameLink> Links { get; set; } = new();
    public Dictionary<Game, GameVault> Vaults { get; set; } = new();
    public Dictionary<Game, GameHistory> History { get; set; } = new();
    /// <summary>Estus Shards and Undead Bone Shards used, counted in any game (EstusProgress: one flask, DS3 totals).
    /// Only goes up: carry-over keeps the highest progress read from any linked game.</summary>
    public EstusProgress Estus { get; set; } = EstusProgress.None;
    /// <summary>Items the player starred in the launcher (catalog keys; an item the catalog does not know as
    /// "dsr|ds2|ds3:family:base id"). The character's, so they carry across every world. Launcher-only: no game reads it,
    /// the migrator copies it as is and it does not change <see cref="Revision"/>. Absent (null) until the first star.</summary>
    public List<string>? Favorites { get; set; }

    [JsonIgnore] public LauncherPoints LauncherPoints => new(Points);

    public GameVault Vault(Game game) => Vaults.TryGetValue(game, out var v) ? v : Vaults[game] = new GameVault();
    public GameHistory HistoryOf(Game game) => History.TryGetValue(game, out var h) ? h : History[game] = new GameHistory();
    public LauncherItem? Item(int uid) => Inventory.FirstOrDefault(i => i.Uid == uid);

    // ------------------------------------------------------------------ JSON

    static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() },
    };

    public string ToJson() => JsonSerializer.Serialize(this, Json);

    /// <summary>Reads a launcher file. Refuses another format, a newer format version, or a structurally broken file.</summary>
    public static LauncherCharacter FromJson(string json)
    {
        using (var doc = JsonDocument.Parse(json))
        {
            var root = doc.RootElement;
            if (!root.TryGetProperty("format", out var f) || f.GetString() != FormatName)
                throw new InvalidDataException($"not a launcher character file (format must be '{FormatName}')");
            if (!root.TryGetProperty("formatVersion", out var v) || v.ValueKind != JsonValueKind.Number)
                throw new InvalidDataException("launcher character file has no formatVersion");
            int ver = v.GetInt32();
            if (ver > CurrentFormatVersion) throw new InvalidDataException($"launcher character file version {ver} is newer than this build ({CurrentFormatVersion})");
            if (ver < 1) throw new InvalidDataException($"launcher character file version {ver} is invalid");
        }
        var c = JsonSerializer.Deserialize<LauncherCharacter>(json, Json) ?? throw new InvalidDataException("empty launcher character file");
        c.Validate();
        return c;
    }

    public void Save(string path)
    {
        string tmp = path + ".tmp";
        File.WriteAllText(tmp, ToJson());
        File.Move(tmp, path, overwrite: true);
    }

    public static LauncherCharacter Load(string path) => FromJson(File.ReadAllText(path));

    public LauncherCharacter Clone() => JsonSerializer.Deserialize<LauncherCharacter>(ToJson(), Json)!;

    /// <summary>Structural checks: points, unique uids, loadout references.</summary>
    public void Validate()
    {
        if (Points.Length != LauncherPoints.StatCount) throw new InvalidDataException($"points has {Points.Length} entries, expected {LauncherPoints.StatCount}");
        if (Points.Any(p => p < 0 || p > LauncherPoints.MaxPerStat)) throw new InvalidDataException("a launcher stat is outside 0-98 points");
        var uids = new HashSet<int>();
        foreach (var i in Inventory)
        {
            if (!uids.Add(i.Uid)) throw new InvalidDataException($"duplicate item uid {i.Uid}");
            if (i.Uid >= NextUid) throw new InvalidDataException($"item uid {i.Uid} is not below nextUid {NextUid}");
            if (string.IsNullOrEmpty(i.Key)) throw new InvalidDataException($"item {i.Uid} has no catalog key");
            if (i.Quantity < 1) throw new InvalidDataException($"item {i.Uid} has quantity {i.Quantity}");
        }
        foreach (var u in Loadout.AllUids())
            if (!uids.Contains(u)) throw new InvalidDataException($"loadout refers to missing item {u}");
        foreach (var u in Loadout.AllUids())
            if (Item(u)!.InBox) throw new InvalidDataException($"loadout equips item {u}, which is in the Bottomless Box");
    }
}

/// <summary>One canonical inventory entry. Weapons, armor, rings and spells: one entry per copy. Goods and ammo: one stack
/// per key and native item (game, id), so a standard item that merges several native items of one game (Humanity and Twin
/// Humanities) still goes home as the items it was read as.</summary>
public sealed class LauncherItem
{
    public int Uid { get; set; }
    /// <summary>Catalog key: a master-items.tsv canonical_key (weapons, armor, spells) or an item-standard.tsv std_id
    /// (goods, rings, ammo, covenants).</summary>
    public string Key { get; set; } = "";
    /// <summary>Copies, or for a stack its size in standard units (one Twin Humanities = 2 units of restore.living).</summary>
    public int Quantity { get; set; } = 1;
    /// <summary>The item as the game it was last read from (or changed in) stores it. Written back to that game exactly;
    /// other games get a mapped level and infusion (UpgradeRules), so a round trip never drifts.</summary>
    public NativeState Native { get; set; } = new();
    /// <summary>In the shared Bottomless Box (<see cref="SharedBox"/>): carried by the master in every game, but not in the
    /// held inventory of any. A game with a located storage box (<see cref="SharedBox.NativeBox"/>) gets it in its own box;
    /// the others leave it out of the slot. Never equipped. Absent (false) in files written before 2026-11-18.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool InBox { get; set; }
    /// <summary>When it was put in the box (null when not in it). A move newer than a slot's last sync beats that slot's loadout.</summary>
    public DateTimeOffset? BoxedUtc { get; set; }
}

/// <summary>An item in one game's own terms (reader convention: <see cref="InventoryItem"/>).</summary>
public sealed class NativeState
{
    public Game Game { get; set; }
    public int Id { get; set; }
    public int Level { get; set; }
    public string? Infusion { get; set; }
}

/// <summary>Equipped slots as item uids. Sized for the largest game (3 per hand, 4 rings); smaller games use the first ones.</summary>
public sealed class LauncherLoadout
{
    public int?[] RightHand { get; set; } = new int?[3];
    public int?[] LeftHand { get; set; } = new int?[3];
    public int? Head { get; set; }
    public int? Chest { get; set; }
    public int? Hands { get; set; }
    public int? Legs { get; set; }
    public int?[] Rings { get; set; } = new int?[4];
    /// <summary>Attuned spells, recorded only (WritePlan has no spell slots).</summary>
    public int?[] Spells { get; set; } = [];

    public IEnumerable<int> AllUids() =>
        RightHand.Concat(LeftHand).Append(Head).Append(Chest).Append(Hands).Append(Legs).Concat(Rings).Concat(Spells)
            .Where(u => u != null).Select(u => u!.Value);

    /// <summary>
    /// Whether two loadouts equip the same items in the same places. Arrays are compared padded with empty places, and
    /// spells as their attuned list (an empty spell array and fourteen empty places are the same loadout).
    /// </summary>
    public bool SameAs(LauncherLoadout other)
    {
        static bool Same(int?[] a, int?[] b)
        {
            for (int i = 0; i < Math.Max(a.Length, b.Length); i++)
                if (a.ElementAtOrDefault(i) != b.ElementAtOrDefault(i)) return false;
            return true;
        }
        return Head == other.Head && Chest == other.Chest && Hands == other.Hands && Legs == other.Legs
            && Same(RightHand, other.RightHand) && Same(LeftHand, other.LeftHand) && Same(Rings, other.Rings)
            && Spells.Where(s => s != null).SequenceEqual(other.Spells.Where(s => s != null));
    }

    public void Remove(int uid)
    {
        for (int i = 0; i < RightHand.Length; i++) if (RightHand[i] == uid) RightHand[i] = null;
        for (int i = 0; i < LeftHand.Length; i++) if (LeftHand[i] == uid) LeftHand[i] = null;
        for (int i = 0; i < Rings.Length; i++) if (Rings[i] == uid) Rings[i] = null;
        for (int i = 0; i < Spells.Length; i++) if (Spells[i] == uid) Spells[i] = null;
        if (Head == uid) Head = null;
        if (Chest == uid) Chest = null;
        if (Hands == uid) Hands = null;
        if (Legs == uid) Legs = null;
    }
}

/// <summary>The master's link to one slot of one game: the class baseline and what the slot held after the last write/read.</summary>
public sealed class GameLink
{
    public int Slot { get; set; }
    public string ClassName { get; set; } = "";
    public int[] BaselineStats { get; set; } = [];
    public int BaselineSoulLevel { get; set; }
    /// <summary>Native stats the slot holds as far as the launcher knows (written, or read at import/read-back).</summary>
    public int[]? WrittenStats { get; set; }
    public int? WrittenSoulLevel { get; set; }
    /// <summary>False when the slot's items were not planned (no existing character given): read-back then leaves items alone.</summary>
    public bool ItemsTracked { get; set; } = true;
    /// <summary>Canonical entries the slot holds, as written (or as read).</summary>
    public List<WrittenItem> WrittenItems { get; set; } = [];
    /// <summary>The slot's own multiplayer items from before the master was written there (standard rule native, category
    /// multiplayer, e.g. DS3 Way of White Circlet): left in the slot like game-bound items, never the master's.</summary>
    public List<NativeItem> SlotOwn { get; set; } = [];
    /// <summary>Soul items converted by value into this slot's own soul items (item standard rule "value"), or null.</summary>
    public SoulConversion? Conversion { get; set; }
    /// <summary>Equipped game-bound items (e.g. a DS3 covenant), by slot name ("R1", "Ring 1", ...), as native ids.</summary>
    public Dictionary<string, int> NativeEquipped { get; set; } = new();
    /// <summary><see cref="LauncherCharacter.Revision"/> at which this slot was last written or read.</summary>
    public int AtRevision { get; set; }
    public DateTimeOffset? LastSyncUtc { get; set; }

    public NativeBaseline Baseline(Game game) => new() { Game = game, ClassName = ClassName, Stats = BaselineStats, SoulLevel = BaselineSoulLevel };
}

/// <summary>One canonical entry as a slot holds it.</summary>
public sealed class WrittenItem
{
    public int Uid { get; set; }
    public string Key { get; set; } = "";
    public ItemCategory Category { get; set; }
    public int Id { get; set; }
    public int Upgrade { get; set; }
    public string? Infusion { get; set; }
    /// <summary>Items written (for a stack, what the slot holds of this entry).</summary>
    public int Quantity { get; set; }
    /// <summary>Standard units one written item stands for (1 unless the item standard says otherwise, e.g. Twin Humanities 2).</summary>
    public int Units { get; set; } = 1;
    /// <summary>Units of the canonical stack NOT written (over the game's hold cap, or less than one target item); they stay on the master.</summary>
    public int HeldBack { get; set; }
    /// <summary>Written to the game's own storage box (the shared Bottomless Box, SharedBox.NativeBox), not the held inventory.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool InBox { get; set; }
}

/// <summary>
/// Soul items (item standard rule "value") the target had no same-value item for, converted by soul value into the target's
/// own soul items, greedily from the largest, with the remainder added to the souls written. The original entries stay on
/// the master (in the target's stash). On read-back an untouched conversion is taken out again (souls minus
/// <see cref="SoulsAdded"/>, the converted items ignored), so the originals go home exactly; a conversion the player used
/// (fewer converted items, or fewer souls than were added) is settled: the originals leave the master and what is left of
/// the converted items becomes the master's.
/// </summary>
public sealed class SoulConversion
{
    public List<int> SourceUids { get; set; } = [];
    /// <summary>Total soul value of the source entries.</summary>
    public long Value { get; set; }
    public List<ConvertedStack> Items { get; set; } = [];
    /// <summary>Souls added to the souls written (the value the target's soul items could not hold).</summary>
    public long SoulsAdded { get; set; }
}

/// <summary>One target soul item written by a <see cref="SoulConversion"/>.</summary>
public sealed class ConvertedStack
{
    public string Key { get; set; } = "";
    public ItemCategory Category { get; set; }
    public int Id { get; set; }
    public int Quantity { get; set; }
    public long SoulValue { get; set; }
}

/// <summary>What the master keeps for one game that is not (or not all) in that game's slot. Nothing here is ever deleted by the migrator.</summary>
public sealed class GameVault
{
    /// <summary>Canonical items the last plan for this game could not write (no id there, mods off, inferred id...).</summary>
    public List<VaultEntry> Held { get; set; } = [];
    /// <summary>This game's own items that have no shared catalog row (keys, Estus, covenant items, unknown ids), as last seen in the slot.</summary>
    public List<NativeItem> NativeOnly { get; set; } = [];
    /// <summary>Items that were in the slot before the master character was first written over it (another character's gear).</summary>
    public List<NativeItem> Displaced { get; set; } = [];
    /// <summary>Items in the slot's storage box when last read (not migrated; the writers leave storage alone).</summary>
    public List<NativeItem> Storage { get; set; } = [];
}

public sealed class VaultEntry
{
    public int Uid { get; set; }
    public string Key { get; set; } = "";
    public string Reason { get; set; } = "";
}

/// <summary>An item in one game's own ids (as <see cref="InventoryItem"/>).</summary>
public sealed class NativeItem
{
    public ItemCategory Category { get; set; }
    public int Id { get; set; }
    public int Quantity { get; set; }
    public int Upgrade { get; set; }
    public string? Infusion { get; set; }
    public string? Name { get; set; }
    public string? Key { get; set; }
    public string Reason { get; set; } = "";

    public static NativeItem From(InventoryItem i, string? key, string reason) =>
        new() { Category = i.Category, Id = i.Id, Quantity = i.Quantity, Upgrade = i.Upgrade, Infusion = i.Infusion, Name = i.Name, Key = key, Reason = reason };
}

/// <summary>What the master character did in one game, as last read.</summary>
public sealed class GameHistory
{
    public int? Slot { get; set; }
    public string? SlotName { get; set; }
    public int? SoulLevel { get; set; }
    public int? Deaths { get; set; }
    public int? PlayTimeSeconds { get; set; }
    public int? NewGamePlus { get; set; }
    public long? SoulMemory { get; set; }
    public List<string> BossesDefeated { get; set; } = [];
    /// <summary>Estus shards and bones held in the slot when last read, by standard id (estus.shard, estus.bone). Information
    /// only: Estus belongs to the spells thread, and the migrator keeps each slot's own Estus items as they are.</summary>
    public Dictionary<string, int>? EstusItems { get; set; }
    /// <summary>Lit bonfires as last read (GameCharacter.BonfiresLit); like bosses, they only accumulate.</summary>
    public List<int> BonfiresLit { get; set; } = [];
    public List<string> LastSyncNotes { get; set; } = [];
    public DateTimeOffset? LastReadUtc { get; set; }
}

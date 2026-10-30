namespace DSCollection.Core.Model;

public enum Game { Dsr, Ds2, Ds3 }

public enum ItemCategory { Weapon, Armor, Ring, Goods, Spell, Ammo, Other }

/// <summary>One inventory or storage entry as the game stores it. Id is the game's own param row id.</summary>
public sealed record InventoryItem(
    ItemCategory Category,
    int Id,
    int Quantity,
    int Upgrade = 0,
    string? Infusion = null,
    string? Name = null,
    bool InStorage = false);

/// <summary>Equipped loadout, as param row ids (null = empty slot).</summary>
public sealed record Loadout(
    int?[] RightHand,
    int?[] LeftHand,
    int? Head,
    int? Chest,
    int? Hands,
    int? Legs,
    int?[] Rings,
    int?[] Spells);

/// <summary>
/// Invasion results as the save counts them. Null = the save does not keep that count (the Collection's own server
/// will have to count it). As invader: hosts felled (won) and deaths (lost); as host: invaders felled (defended) and
/// deaths to one (lost). <see cref="CoopSuccesses"/> = co-op sessions completed as a summon.
/// </summary>
public sealed record PvpCounts(int? InvasionsWon, int? InvasionsLost, int? DefendedWon, int? DefendedLost, int? CoopSuccesses = null);

/// <summary>A character exactly as one game's save holds it, in that game's own terms.</summary>
public sealed record GameCharacter
{
    public required Game Game { get; init; }
    public required int Slot { get; init; }
    public required string Name { get; init; }
    public required int SoulLevel { get; init; }
    /// <summary>Native attribute names in the game's menu order (e.g. DS2: VGR END VIT ATN STR DEX ADP INT FTH) to value.</summary>
    public required IReadOnlyList<KeyValuePair<string, int>> Stats { get; init; }
    public long Souls { get; init; }
    public long? SoulMemory { get; init; }
    public int? Deaths { get; init; }
    public int? PlayTimeSeconds { get; init; }
    public int? NewGamePlus { get; init; }
    public IReadOnlyList<InventoryItem> Inventory { get; init; } = [];
    public Loadout? Equipped { get; init; }
    /// <summary>Boss ids (see data/bosses/&lt;game&gt;.tsv) whose defeat flag is set.</summary>
    public IReadOnlyList<string> BossesDefeated { get; init; } = [];
    /// <summary>Lit bonfires (see data/difficulty/bonfires.tsv): DS2 MapObjectBonfireParam ids, DS3 BonfireWarpParam rows. DSR: not read yet.</summary>
    public IReadOnlyList<int> BonfiresLit { get; init; } = [];
    /// <summary>
    /// Raw id of the bonfire the character last rested at, as the save stores it (DSR/DS3: the u32 after the death
    /// counter's 0xFFFFFFFF sentinel). Null when not read. The Map page turns it into an area.
    /// </summary>
    public int? LastBonfire { get; init; }
    /// <summary>Invasion counters the save keeps (DS3 only so far). Null when the reader has none.</summary>
    public PvpCounts? Pvp { get; init; }
    /// <summary>Anything the reader could not decode with confidence, so callers never mistake a guess for a fact.</summary>
    public IReadOnlyList<string> Warnings { get; init; } = [];
}

public interface ISaveReader
{
    Game Game { get; }
    /// <summary>Reads every non-empty character slot. Never writes to <paramref name="path"/>.</summary>
    IReadOnlyList<GameCharacter> Read(string path);
}

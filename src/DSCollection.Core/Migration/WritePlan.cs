using DSCollection.Core.Model;

namespace DSCollection.Core.Migration;

/// <summary>
/// One item the target game should hold after a write, in the TARGET game's own ids
/// (already mapped by the migrator). Upgrade/Infusion use the target game's encoding rules. <paramref name="InStorage"/>:
/// the item goes in the game's own storage box (DSR Bottomless Box, DS2 item box, DS3 storage), only with
/// <see cref="WritePlan.ReplaceStorage"/>.
/// </summary>
public sealed record PlannedItem(ItemCategory Category, int Id, int Quantity, int Upgrade = 0, string? Infusion = null, string? CanonicalKey = null, bool InStorage = false);

/// <summary>Equipped slots, as indexes into <see cref="WritePlan.Items"/> (null = empty).
/// Arrows / Bolts: the two arrow and two bolt slots (DS3 writer only); left null, the writer keeps what the slot has.</summary>
public sealed record PlannedLoadout(
    int?[] RightHand,
    int?[] LeftHand,
    int? Head,
    int? Chest,
    int? Hands,
    int? Legs,
    int?[] Rings,
    int?[]? Arrows = null,
    int?[]? Bolts = null);

/// <summary>
/// Everything a writer needs to put the shared character into one slot of one game's save.
/// Fields left null mean "keep what the slot already has".
/// </summary>
public sealed record WritePlan
{
    public required Game Game { get; init; }
    public required int Slot { get; init; }
    public string? Name { get; init; }
    /// <summary>Native attributes in the game's own order (StatTranslator.StatNames(game)).</summary>
    public IReadOnlyList<int>? Stats { get; init; }
    public int? SoulLevel { get; init; }
    public long? Souls { get; init; }
    /// <summary>When set, the slot's inventory becomes exactly this list (key items and progression goods the migrator marks as kept are included by the migrator).</summary>
    public IReadOnlyList<PlannedItem>? Items { get; init; }
    /// <summary>With <see cref="Items"/>: the slot's storage box becomes exactly the items marked
    /// <see cref="PlannedItem.InStorage"/> (the shared Bottomless Box, docs/shared-box.md). False: the writer leaves the box
    /// as it is and refuses plan items marked InStorage.</summary>
    public bool ReplaceStorage { get; init; }
    public PlannedLoadout? Equipped { get; init; }
    /// <summary>When set, the slot's attuned spells become exactly these spell (goods) ids, in slot order; each must be
    /// held after the write. DS3, DS2 and DSR writers (docs/research/ds3-attunement.md, ds2-attunement.md, dsr-attunement.md).</summary>
    public IReadOnlyList<int>? Attuned { get; init; }
    /// <summary>DSR only, with <see cref="Attuned"/>: remaining uses per attuned spell id, written as the record's 3 x uses
    /// (dsr-attunement.md). A spell not listed is written with 0, which the game shows and casts as no uses until a
    /// bonfire rest refills it (run 22 boot dc05, 2026-11-17: a vanilla catalyst with Soul Arrow (3000, 0) did a melee
    /// R1 and the HUD showed no use count; p12/p13 rested at a bonfire before casting).</summary>
    public IReadOnlyDictionary<int, int>? AttunedUses { get; init; }
    /// <summary>When true, the writer marks <see cref="Slot"/> as the last-played slot so the game's own "Continue" loads it (needed by the auto-boot in Core/Launch).</summary>
    public bool MakeLastPlayed { get; init; }
    /// <summary>When set, the slot's living/hollow state (docs/hollowing.md), in the target game's terms
    /// (HumanityCarry.Carry). DS2 writes the hollowing counter, DS3 the Embered flag (its hollow level is not located and
    /// stays as it is), DSR the Human/Hollow form (+0xF4; its humanity count stays). DSR writes it only while
    /// <see cref="Saves.HumanityReader.DsrHumanityWriteConfirmed"/>.</summary>
    public Saves.HumanityState? Humanity { get; init; }
    /// <summary>When set (DSR only), the slot is written to stand at this bonfire's spawn point: map, position, facing and
    /// last bonfire, so the game's first load lands there and the boot needs no warp (warp preload,
    /// docs/research/warp-preload.md). The DS2 and DS3 writers refuse a plan with a spawn.</summary>
    public Launch.BonfireSpawn? Spawn { get; init; }
}

/// <summary>Outcome of a write: what changed, and the self-checks that ran.</summary>
public sealed record WriteResult(
    bool Ok,
    string OutputPath,
    IReadOnlyList<string> ChangedEntries,
    IReadOnlyList<string> Checks,
    IReadOnlyList<string> Problems,
    IReadOnlyList<string> Warnings)
{
    /// <summary>Indexes into the plan's <see cref="WritePlan.Items"/> that the writer left out of the save although the plan
    /// had them (the DS2 writer's item-type guard: an id that is not in the Collection's DS2). The caller keeps them on the
    /// launcher character, in the target game's vault (<see cref="Migrator.VaultNotWritten"/>), not as written.</summary>
    public IReadOnlyList<int> NotWritten { get; init; } = [];
}

public interface ISaveWriter
{
    Game Game { get; }

    /// <summary>
    /// Reads <paramref name="inputPath"/>, applies <paramref name="plan"/>, writes the result to
    /// <paramref name="outputPath"/>, then re-reads the output with the game's reader and verifies it.
    /// Never writes to <paramref name="inputPath"/>; refuses when outputPath equals inputPath.
    /// </summary>
    WriteResult Write(string inputPath, string outputPath, WritePlan plan);
}

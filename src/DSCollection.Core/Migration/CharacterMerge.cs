using DSCollection.Core.Model;

namespace DSCollection.Core.Migration;

/// <summary>What <see cref="CharacterMerge.Apply"/> added to the shared character.</summary>
/// <param name="Items">Item entries added (weapons, armour, rings and spells one per copy; a stack counts once).</param>
/// <param name="Spells">Of those, spells (sorceries, miracles, pyromancies, hexes).</param>
/// <param name="Stacks">Goods and ammunition added onto a stack the shared character already had.</param>
/// <param name="Souls">Souls added (after the cap).</param>
/// <param name="Left">Items that stay with the other character: its keys, Estus and other world-bound items.</param>
public sealed record MergeSummary(int Items, int Spells, int Stacks, long Souls, int Left)
{
    public override string ToString() =>
        $"{Items} item(s) ({Spells} spell(s)), {Stacks} stack(s) topped up, {Souls:N0} souls; {Left} world-bound item(s) stay with the other character";
}

/// <summary>
/// Merge another character into the shared one (Michael, 2026-11-08: "Merge this character"): its shared items, spells and
/// souls are added to the master. The master keeps its own name, stats, level, loadout and world progress; the other
/// character's world-bound items (keys, Estus, covenant items: its game's vault after an import) stay in its own save,
/// because they belong to that world's progress. Nothing is written to a save here: as with <see cref="Respec"/>, the merge
/// raises <see cref="LauncherCharacter.Revision"/>, so every linked slot is written over with the merged character on its
/// next launch (SaveWriteStep checks first that the slot still holds what the launcher last wrote).
/// </summary>
public static class CharacterMerge
{
    /// <summary>The games' soul counters hold at most this (DSR, DS2 and DS3 all cap at 999,999,999).</summary>
    public const long SoulCap = 999_999_999;

    /// <summary>
    /// The master with <paramref name="other"/>'s shared items and souls added, a new revision and a note in each linked game's
    /// history. <paramref name="other"/> is a fresh import of the other character (<see cref="Migrator.Import"/>). Neither
    /// instance is changed.
    /// </summary>
    public static (LauncherCharacter Merged, MergeSummary Summary) Apply(LauncherCharacter master, LauncherCharacter other, ItemCatalog catalog, string? otherLabel = null)
    {
        var ch = master.Clone();
        int items = 0, spells = 0, stacks = 0;
        foreach (var it in other.Inventory)
        {
            bool stackable = catalog[it.Key]?.Stackable == true;
            if (stackable && ch.Inventory.FirstOrDefault(e => e.Key == it.Key && e.Native.Game == it.Native.Game && e.Native.Id == it.Native.Id) is { } have)
            {
                have.Quantity += it.Quantity;
                stacks++;
                continue;
            }
            ch.Inventory.Add(new LauncherItem
            {
                Uid = ch.NextUid++,
                Key = it.Key,
                Quantity = it.Quantity,
                Native = new NativeState { Game = it.Native.Game, Id = it.Native.Id, Level = it.Native.Level, Infusion = it.Native.Infusion },
            });
            items++;
            if (catalog[it.Key]?.Category == CatalogCategory.Spell) spells++;
        }
        long before = ch.Souls;
        ch.Souls = Math.Min(SoulCap, Math.Max(0, ch.Souls) + Math.Max(0, other.Souls));
        int left = other.Vaults.Values.Sum(v => v.NativeOnly.Count);
        var summary = new MergeSummary(items, spells, stacks, ch.Souls - before, left);
        if (items + stacks == 0 && ch.Souls == before) return (ch, summary);
        ch.Revision++;
        string note = $"merged {(otherLabel ?? $"'{other.Name}'")} in the launcher: {summary}; written on the next launch";
        foreach (var g in ch.Links.Keys) ch.HistoryOf(g).LastSyncNotes = [note];
        ch.Validate();
        return (ch, summary);
    }
}

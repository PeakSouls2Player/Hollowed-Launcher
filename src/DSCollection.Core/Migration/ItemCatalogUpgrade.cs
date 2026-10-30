using DSCollection.Core.Model;

namespace DSCollection.Core.Migration;

// The one-time upgrade of a launcher file (LauncherCharacter) to the current item catalog: formatVersion 1 -> 2.
// Rules and the history behind each step: docs/migration.md, section 3 ("Launcher file versions").

/// <summary>What <see cref="ItemCatalogUpgrade.UpgradeLauncherFile"/> did to one launcher file.</summary>
/// <param name="FromVersion">The file's formatVersion before the upgrade.</param>
/// <param name="Renamed">Keys renamed through key-aliases.tsv (old catalog keys and standard ids the standard renamed).</param>
/// <param name="AdoptedAsSlotOwn">Items a linked slot kept as game-bound when it was last synced that the catalog shares now:
/// they stay the slot's own (<see cref="GameLink.SlotOwn"/>), never the master's.</param>
/// <param name="NowGameBound">Master entries whose item is game-bound now (rule world): they left the master; the slot keeps
/// its copy as a game-bound item (listed in <see cref="GameVault.NativeOnly"/>), and units no tracked slot holds are recorded in
/// <see cref="GameVault.Displaced"/> of the entry's game.</param>
/// <param name="SlotOwnNowGameBound">Slot-own items that are game-bound now: moved from SlotOwn to the game's NativeOnly vault.</param>
public sealed record LauncherFileUpgradeResult(int FromVersion, int Renamed, int AdoptedAsSlotOwn, int NowGameBound, int SlotOwnNowGameBound, IReadOnlyList<string> Notes)
{
    /// <summary>True when the file's content changed (its version, a key, or an item's classification).</summary>
    public bool Changed => FromVersion != ItemCatalogUpgrade.LauncherFileVersion || Renamed + AdoptedAsSlotOwn + NowGameBound + SlotOwnNowGameBound > 0;
}

/// <summary>
/// Re-classifies a launcher file's items by the current catalog, so that a file written by an older build reads as
/// unchanged and is never refused for it. Version 1 files come in two kinds, and both are handled:
/// <list type="bullet">
/// <item>written before the item standard (milestone 2): old catalog keys (<c>humanity</c>, <c>havels-ring-plus-2</c>), stacks
/// counted in items, and items that were game-bound then and are shared now (Darksign, Black Separation Crystal, the DS3
/// covenant accessories, Way of White Circlet...) listed in the vault's NativeOnly instead of the snapshot. Those items were
/// never the master's: they become the slot's own (<see cref="GameLink.SlotOwn"/>), so the slot keeps them and reads as
/// unchanged instead of "changed since the launcher last wrote it";</item>
/// <item>written with the first item standard (round 3): standard ids the standard renamed since (<c>goods.ds3.loretta-s-bone</c>
/// -> <c>world.ds3.loretta-s-bone</c>, data/items/standard-renames.tsv), and master entries of items that are game-bound
/// (rule world) now (King's Ring, Dark Sigil, Soul Vessel, Loretta's Bone...). Such an entry leaves the master: the slot keeps
/// its copy as a game-bound item (listed in its game's NativeOnly vault, as every game-bound item of a slot is), and units
/// of the entry no tracked slot holds are recorded in its game's Displaced vault (never deleted).</item>
/// </list>
/// Every step is idempotent, so the upgrade can run on every use (Migrator does, before Plan and ReadBack); it never changes
/// <see cref="LauncherCharacter.Revision"/>, so no link becomes stale. A file the upgrade changed is written back as
/// <see cref="LauncherFileVersion"/> the next time it is committed.
/// </summary>
public static class ItemCatalogUpgrade
{
    /// <summary>The launcher-file version whose items are classified by the item standard: stack quantities in standard
    /// units, links with SlotOwn and Conversion, standard ids as keys.</summary>
    public const int LauncherFileVersion = 2;

    /// <summary>Upgrades <paramref name="ch"/> in place (callers pass a clone) to the current catalog and sets its
    /// formatVersion to <see cref="LauncherFileVersion"/> (a newer version is left alone).</summary>
    public static LauncherFileUpgradeResult UpgradeLauncherFile(this ItemCatalog catalog, LauncherCharacter ch)
    {
        int from = ch.FormatVersion;
        var notes = new List<string>();
        int renamed = RenameKeys(catalog, ch);
        int adopted = AdoptNowSharedAsSlotOwn(catalog, ch);
        int bound = DropNowGameBound(catalog, ch, out int ownBound);
        if (renamed > 0) notes.Add($"{renamed} item key(s) from an older catalog renamed to standard ids (data/items/key-aliases.tsv)");
        if (adopted > 0) notes.Add($"{adopted} item(s) the linked slots kept as game-bound when last synced are shared now; they stay the slots' own (not the master's)");
        if (bound > 0) notes.Add($"{bound} master item(s) are game-bound now (item standard rule world); they left the master and stay in their game's slot (vault NativeOnly; units no tracked slot held: vault Displaced)");
        if (ownBound > 0) notes.Add($"{ownBound} slot-own item(s) are game-bound now; they are kept with the slot's other game-bound items (vault NativeOnly)");
        if (ch.FormatVersion < LauncherFileVersion)
        {
            notes.Add($"launcher file formatVersion {ch.FormatVersion} -> {LauncherFileVersion} (items re-classified by the item standard)");
            ch.FormatVersion = LauncherFileVersion;
        }
        return new LauncherFileUpgradeResult(from, renamed, adopted, bound, ownBound, notes);
    }

    /// <summary>The current key of <paramref name="key"/>: null when it is current or unknown. A per-game alias
    /// (<c>old-key@dsr</c>, an old row the standard split) wins over the plain one.</summary>
    public static string? CurrentKey(ItemCatalog catalog, string key, Game? game)
    {
        if (catalog.Contains(key)) return null;
        if (game is Game g && catalog.Aliases.TryGetValue($"{key}@{ItemCatalog.GameToken(g)}", out var kg) && catalog.Contains(kg)) return kg;
        return catalog.Aliases.TryGetValue(key, out var k) && catalog.Contains(k) ? k : null;
    }

    /// <summary>An old catalog key (kebab case, no dot) was counted in items; a standard id (it has a dot) already in units.</summary>
    static bool CountedInItems(string oldKey) => !oldKey.Contains('.', StringComparison.Ordinal);

    static int RenameKeys(ItemCatalog catalog, LauncherCharacter ch)
    {
        int renamed = 0;
        var gameOf = new Dictionary<int, Game>();
        foreach (var e in ch.Inventory) gameOf.TryAdd(e.Uid, e.Native.Game);
        foreach (var e in ch.Inventory)
        {
            if (CurrentKey(catalog, e.Key, e.Native.Game) is not { } k) continue;
            bool items = CountedInItems(e.Key);
            e.Key = k;
            renamed++;
            var item = catalog[k]!;
            // A stack of a multi-unit item (Twin Humanities) was counted in items before the standard; it is held in units now.
            if (items && item.Stackable && item.Standard?.Native(e.Native.Game, e.Native.Id) is { Units: > 1 } row) e.Quantity *= row.Units;
        }
        foreach (var (game, link) in ch.Links)
            foreach (var w in link.WrittenItems)
                if (CurrentKey(catalog, w.Key, gameOf.TryGetValue(w.Uid, out var wg) ? wg : game) is { } k)
                {
                    bool items = CountedInItems(w.Key);
                    w.Key = k;
                    if (items && catalog[k]!.Standard?.Native(game, w.Id) is { Units: > 1 } row) { w.Units = row.Units; w.HeldBack *= row.Units; }
                }
        foreach (var v in ch.Vaults.Values)
            foreach (var h in v.Held)
                if (CurrentKey(catalog, h.Key, gameOf.TryGetValue(h.Uid, out var hg) ? hg : null) is { } k) h.Key = k;
        foreach (var (game, v) in ch.Vaults)
            foreach (var x in v.NativeOnly.Concat(v.Displaced).Concat(v.Storage))
                if (x.Key != null && CurrentKey(catalog, x.Key, game) is { } k) x.Key = k;
        foreach (var (game, link) in ch.Links)
            foreach (var x in link.SlotOwn)
                if (x.Key != null && CurrentKey(catalog, x.Key, game) is { } k) x.Key = k;
        return renamed;
    }

    /// <summary>
    /// Items a slot kept as game-bound when it was last synced (vault NativeOnly) that the catalog shares now were never the
    /// master's, so they stay the slot's own, as before. Otherwise the slot reads as changed (every plan refused), and reading
    /// it back makes each linked slot's copy a new master entry (one Darksign more per slot ever linked).
    /// </summary>
    static int AdoptNowSharedAsSlotOwn(ItemCatalog catalog, LauncherCharacter ch)
    {
        int adopted = 0;
        foreach (var (game, link) in ch.Links)
        {
            if (!link.ItemsTracked || !ch.Vaults.TryGetValue(game, out var vault)) continue;
            var own = link.SlotOwn.Select(x => (x.Category, x.Id)).ToList();
            foreach (var x in vault.NativeOnly)
            {
                if (own.Remove((x.Category, x.Id))) continue;
                if (catalog.Find(game, x.Category, x.Id)?.Item is not { Scope: ItemScope.Shared } item) continue;
                link.SlotOwn.Add(new NativeItem
                {
                    Category = x.Category, Id = x.Id, Quantity = x.Quantity, Upgrade = x.Upgrade, Infusion = x.Infusion, Name = x.Name, Key = item.Key,
                    Reason = $"the slot's own {item.Name}: game-bound when the slot was last synced, shared by the catalog now; left in the slot, not the master's",
                });
                adopted++;
            }
        }
        return adopted;
    }

    /// <summary>
    /// Master entries whose item is game-bound now (the item standard made it rule world) leave the master. The linked slot
    /// that holds the entry keeps its copy as a game-bound item: the copy leaves the link's snapshot (so the slot reads as
    /// unchanged) and is listed in that game's NativeOnly vault. Units held back on the master, and an entry no tracked slot
    /// holds, are recorded in the Displaced vault of the entry's own game, so nothing is lost: NativeOnly is "as last seen in the
    /// slot" and is rebuilt from the slot by the next Plan or ReadBack of that game, which would drop a record of units the slot
    /// does not hold; Displaced is only ever appended to (verification of round 4, observed). Held-vault entries and
    /// the loadout slot of the entry go; Plan re-equips a game-bound item from the slot itself. Slot-own items that are
    /// game-bound now move from SlotOwn to the NativeOnly vault (<paramref name="slotOwnMoved"/>).
    /// </summary>
    static int DropNowGameBound(ItemCatalog catalog, LauncherCharacter ch, out int slotOwnMoved)
    {
        int dropped = 0;
        foreach (var e in ch.Inventory.ToList())
        {
            if (catalog[e.Key] is not { Scope: ItemScope.GameBound } item) continue;
            var row = item.Standard?.Native(e.Native.Game, e.Native.Id);
            int units = row?.Units ?? 1;
            int recorded = 0;
            foreach (var (game, link) in ch.Links)
            {
                foreach (var w in link.WrittenItems.Where(w => w.Uid == e.Uid).ToList())
                {
                    link.WrittenItems.Remove(w);
                    if (!link.ItemsTracked) continue;
                    ch.Vault(game).NativeOnly.Add(new NativeItem
                    {
                        Category = w.Category, Id = w.Id, Quantity = w.Quantity, Upgrade = w.Upgrade, Infusion = w.Infusion, Name = item.Name, Key = item.Key,
                        Reason = $"game-bound ({item.Subtype}): the item standard made {item.Name} rule world; it was a master item, the slot keeps its copy",
                    });
                    recorded += w.Quantity * Math.Max(1, w.Units);
                }
            }
            int rest = e.Quantity - recorded;
            if (rest > 0)
                ch.Vault(e.Native.Game).Displaced.Add(new NativeItem
                {
                    Category = row?.ReaderCategory ?? item.ModelCategory, Id = e.Native.Id, Quantity = Math.Max(1, rest / Math.Max(1, units)), Upgrade = e.Native.Level,
                    Infusion = e.Native.Infusion, Name = item.Name, Key = item.Key,
                    Reason = $"game-bound ({item.Subtype}): the item standard made {item.Name} rule world; {rest} unit(s) of the master's entry were in no tracked slot; kept on the master here (game-bound, never written)",
                });
            foreach (var v in ch.Vaults.Values) v.Held.RemoveAll(h => h.Uid == e.Uid);
            ch.Loadout.Remove(e.Uid);
            ch.Inventory.Remove(e);
            dropped++;
        }
        slotOwnMoved = 0;
        foreach (var (game, link) in ch.Links)
            foreach (var x in link.SlotOwn.ToList())
            {
                if (catalog.Find(game, x.Category, x.Id)?.Item is not { Scope: ItemScope.GameBound } item) continue;
                link.SlotOwn.Remove(x);
                var vault = ch.Vault(game);
                if (!vault.NativeOnly.Any(n => n.Category == x.Category && n.Id == x.Id))
                    vault.NativeOnly.Add(new NativeItem
                    {
                        Category = x.Category, Id = x.Id, Quantity = x.Quantity, Upgrade = x.Upgrade, Infusion = x.Infusion, Name = x.Name, Key = item.Key,
                        Reason = $"game-bound ({item.Subtype}): was a slot-own item, the item standard made {item.Name} rule world",
                    });
                slotOwnMoved++;
            }
        return dropped;
    }
}

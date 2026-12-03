using DSCollection.Core.Games.Ds2;
using DSCollection.Core.Games.Ds3;
using DSCollection.Core.Games.Dsr;
using DSCollection.Core.Model;
using DSCollection.Core.Stats;

namespace DSCollection.Core.Migration;

/// <summary>Options for <see cref="Migrator.Plan"/>. Defaults follow Michael's decisions (docs/migration.md).</summary>
public sealed record MigrationOptions
{
    /// <summary>Write items that exist only with Michael's mods (Bonfire Collection DS3 rows, Echoes ids from his table).
    /// Default true: Michael's mods are required. A vanilla id always wins over a mod id.</summary>
    public bool AllowModItems { get; init; } = true;
    /// <summary>Also write Echoes ids derived from the id pattern (3 samples). Default false: they are vaulted.</summary>
    public bool WriteInferredModIds { get; init; }
    /// <summary>Class of the target slot, needed when the master is not yet linked to that slot (read it with
    /// <see cref="MigrationSaves.StartingClass"/>). The stats are built on that class row.</summary>
    public string? TargetClass { get; init; }
    /// <summary>Passed to <see cref="WritePlan.MakeLastPlayed"/>.</summary>
    public bool MakeLastPlayed { get; init; }
    /// <summary>Overwrite a linked slot even though it changed since the launcher last wrote or read it (those changes are lost
    /// unless read back first). Default false: the plan is refused.</summary>
    public bool DiscardUnsyncedTargetChanges { get; init; }
}

/// <summary>One step that changes or drops something (lossy), with the item it concerns.</summary>
public sealed record LossyStep(string Kind, string? Key, string Detail)
{
    public override string ToString() => Key == null ? $"{Kind}: {Detail}" : $"{Kind} [{Key}]: {Detail}";
}

/// <summary>What <see cref="Migrator.Plan"/> decided. Write only when <see cref="Ok"/>; after the writer returns Ok, save <see cref="Committed"/>.</summary>
public sealed record MigrationReport
{
    public required bool Ok { get; init; }
    public required Game Target { get; init; }
    public required int Slot { get; init; }
    public IReadOnlyList<string> Problems { get; init; } = [];
    public IReadOnlyList<LossyStep> Lossy { get; init; } = [];
    /// <summary>Things only the game can confirm (mod rows, inferred limits): Michael checks them in game.</summary>
    public IReadOnlyList<string> NeedsInGameCheck { get; init; } = [];
    public IReadOnlyList<string> Notes { get; init; } = [];
    /// <summary>Canonical items written (uid -> planned item index).</summary>
    public IReadOnlyDictionary<int, int> Written { get; init; } = new Dictionary<int, int>();
    public IReadOnlyList<VaultEntry> Vaulted { get; init; } = [];
    /// <summary>Target slot items kept as they are (keys, Estus, game-bound and unknown items).</summary>
    public IReadOnlyList<PlannedItem> Kept { get; init; } = [];
    /// <summary>Soul items converted by value (item standard rule "value"): also in <see cref="Vaulted"/>, because the
    /// originals wait in the target's stash while the converted items and <see cref="SoulsAdded"/> are written.</summary>
    public IReadOnlyList<VaultEntry> Converted { get; init; } = [];
    /// <summary>Souls added to the written souls by the soul-value conversion (the remainder no soul item could hold).</summary>
    public long SoulsAdded { get; init; }
    /// <summary>The master character to save once the write succeeded (link, snapshot and vault updated). Null when not Ok.</summary>
    public LauncherCharacter? Committed { get; init; }
}

/// <summary>What <see cref="Migrator.ReadBackDetailed"/> found.</summary>
public sealed record ReadBackReport(LauncherCharacter Character, SyncKind Stats, IReadOnlyList<string> Notes, IReadOnlyList<string> Problems, bool Changed);

/// <summary>Refusal of an import (the save does not add up).</summary>
public sealed class MigrationRefusedException(string message) : Exception(message);

/// <summary>
/// Moves the shared character between DSR, DS2 and DS3. Pure: reads <see cref="GameCharacter"/>s, returns new
/// <see cref="LauncherCharacter"/>s and <see cref="WritePlan"/>s; never touches a save. Rules: docs/migration.md.
/// </summary>
public sealed class Migrator
{
    readonly ItemCatalog _catalog;

    public Migrator(ItemCatalog catalog) => _catalog = catalog;

    /// <summary>Uses the repo catalog (data/items/master-items.tsv).</summary>
    public Migrator() : this(ItemCatalog.Default ?? throw new FileNotFoundException($"{ItemCatalog.RelativePath} not found")) { }

    public ItemCatalog Catalog => _catalog;

    /// <summary>Hand slots and ring slots per game (DSR 2/2: DsrSaveReader; DS2 and DS3 3/4: Ds2SaveReader, Ds3SaveReader).</summary>
    public static (int Hands, int Rings) SlotCounts(Game game) => game == Game.Dsr ? (2, 2) : (3, 4);

    /// <summary>Attunement records the DS3 and DS2 writers fill (Ds3SlotLayout.AttunementSlots, Ds2SaveLayout.EquipSpellCount).</summary>
    const int AttunementRecords = 14;

    /// <summary>
    /// Stack limit of the held inventory for target id <paramref name="id"/>: the item standard's max_num of that row
    /// (observed in the params), never above the target writer's stack cap (<see cref="ItemCatalog.HoldCapOf"/>). The rest of
    /// a bigger canonical stack stays on the master (held back), never lost.
    /// </summary>
    public static int StackLimit(Game game, CatalogItem item, int id) => item.HoldCap(game, id);

    // ================================================================== Import

    /// <summary>
    /// First link: turns one game's character into the master character. <paramref name="className"/> is the slot's
    /// starting class (the import baseline; read it with <see cref="MigrationSaves.StartingClass"/>). Stats go through
    /// StatTranslator.Import (every point above the class row goes to its home launcher stat). Throws
    /// <see cref="MigrationRefusedException"/> when the stats do not add up.
    /// </summary>
    public LauncherCharacter Import(GameCharacter character, Game game, string className)
    {
        if (character.Game != game) throw new ArgumentException($"character is from {character.Game}, not {game}", nameof(character));
        var baseline = StatClassTables.Baseline(game, className);
        var read = StatTranslator.StatsOf(character);
        var sync = StatTranslator.Import(game, baseline, read, character.SoulLevel);
        if (!sync.Accepted) throw new MigrationRefusedException($"{game} slot {character.Slot} '{character.Name}': {string.Join(" ", sync.Warnings)}");

        var ch = new LauncherCharacter
        {
            Name = character.Name,
            Points = sync.Points.Values.ToArray(),
            Souls = character.Souls,
        };
        var notes = new List<string>(sync.Warnings);
        var link = new GameLink
        {
            Slot = character.Slot,
            ClassName = baseline.ClassName,
            BaselineStats = baseline.Stats.ToArray(),
            BaselineSoulLevel = baseline.SoulLevel,
            WrittenStats = read,
            WrittenSoulLevel = character.SoulLevel,
            AtRevision = ch.Revision,
            LastSyncUtc = DateTimeOffset.UtcNow,
        };
        ch.Links[game] = link;
        var uidOf = AbsorbInventory(ch, game, character, link, notes, snapshot: null);
        ch.Loadout = LoadoutFrom(game, character, uidOf, link, ch);
        RecordHistory(ch, game, character, notes);
        ch.Validate();
        return ch;
    }

    // ================================================================== Plan

    /// <summary>
    /// Plans writing the master into <paramref name="targetSlot"/> of <paramref name="target"/>. <paramref name="existingTarget"/>
    /// is that slot as the reader sees it now: its key items, progression goods, Estus and every other game-bound or unknown
    /// item are KEPT exactly. Without it only name, stats and souls are planned (items and equipment stay as they are).
    /// </summary>
    public (WritePlan Plan, MigrationReport Report) Plan(LauncherCharacter character, Game target, int targetSlot,
        GameCharacter? existingTarget = null, MigrationOptions? options = null)
    {
        options ??= new MigrationOptions();
        var ch = character.Clone();
        var problems = new List<string>();
        var lossy = new List<LossyStep>();
        var check = new List<string>();
        var notes = new List<string>();
        NormalizeKeys(ch, notes);

        if (existingTarget != null && (existingTarget.Game != target || existingTarget.Slot != targetSlot))
            problems.Add($"existing target character is {existingTarget.Game} slot {existingTarget.Slot}, not {target} slot {targetSlot}");

        ch.Links.TryGetValue(target, out var oldLink);
        bool sameSlot = oldLink != null && oldLink.Slot == targetSlot;
        if (oldLink != null && !sameSlot)
            notes.Add($"the master was linked to {target} slot {oldLink.Slot}; this plan links slot {targetSlot} instead");

        // ---- stats
        NativeBaseline? baseline = null;
        if (sameSlot) baseline = oldLink!.Baseline(target);
        else if (options.TargetClass != null)
        {
            try { baseline = StatClassTables.Baseline(target, options.TargetClass); }
            catch (ArgumentException ex) { problems.Add(ex.Message); }
        }
        else problems.Add($"{target} slot {targetSlot} is not linked yet: pass MigrationOptions.TargetClass (the slot's starting class, MigrationSaves.StartingClass) so the stats are built on its class row");

        NativeBuild? build = null;
        if (baseline != null)
        {
            build = StatTranslator.ToNative(target, ch.LauncherPoints, baseline);
            if (build.UnplacedPoints > 0)
                lossy.Add(new("stats", null, $"{build.UnplacedPoints} launcher point(s) have no room in {target} (every stat on the overflow chain is 99); they stay on the master"));
            foreach (var w in build.Warnings) if (!notes.Contains(w)) notes.Add(w);
        }

        // ---- the slot must still hold what the launcher last wrote or read
        if (existingTarget != null && sameSlot && oldLink!.ItemsTracked && !options.DiscardUnsyncedTargetChanges)
        {
            var diff = UnsyncedChanges(target, oldLink, existingTarget, ch.Vault(target).Storage);
            if (diff.Count > 0)
                problems.Add($"{target} slot {targetSlot} changed since the launcher last wrote or read it ({string.Join("; ", diff.Take(5))}{(diff.Count > 5 ? $"; {diff.Count - 5} more" : "")}): read it back first (Migrator.ReadBack), or set DiscardUnsyncedTargetChanges");
        }
        if (oldLink != null && sameSlot && oldLink.AtRevision != ch.Revision)
            notes.Add($"{target} slot {targetSlot} was last synced at revision {oldLink.AtRevision}; the master is at {ch.Revision} (changed in another game since): this write brings it up to date");

        // ---- items
        List<PlannedItem>? items = null;
        PlannedLoadout? equipped = null;
        List<int>? attuned = null;
        var written = new Dictionary<int, int>();
        var writtenItems = new List<WrittenItem>();
        var vaulted = new List<VaultEntry>();
        var kept = new List<PlannedItem>();
        var displaced = new List<NativeItem>();
        var keptNative = new List<NativeItem>();
        var storage = new List<NativeItem>();
        var nativeEquipped = new Dictionary<string, int>();
        var converted = new List<VaultEntry>();
        var slotOwnItems = new List<NativeItem>();
        SoulConversion? conversion = null;
        long soulsAdded = 0;
        int inBox = 0, boxNotHere = 0;

        if (existingTarget != null)
        {
            items = [];
            // 1. Keep every game-bound / unknown item of the slot exactly (keys, Estus, Darksign, covenants, gestures...).
            var keptIndexOfInventory = new Dictionary<InventoryItem, int>(ReferenceEqualityComparer.Instance);
            // What the launcher put in this slot last time (a linked slot): those records are the master's own items.
            var known = new Dictionary<string, int>();
            // The game's own storage box holds the shared Bottomless Box (SharedBox.NativeBox): the records the launcher put
            // there last time are the master's boxed entries; any other record is the slot's own and stays in the box.
            bool nativeBox = SharedBox.NativeBox(target);
            var knownBox = new Dictionary<string, int>();
            if (sameSlot && oldLink!.ItemsTracked)
                foreach (var w in oldLink.WrittenItems)
                {
                    bool st = _catalog[w.Key]?.Stackable == true;
                    string k = Sig(w.Category, w.Id, w.Upgrade, w.Infusion, st);
                    var into = w.InBox ? knownBox : known;
                    into[k] = into.GetValueOrDefault(k) + (st ? w.Quantity : 1);
                }
            if (sameSlot && oldLink!.ItemsTracked && oldLink.Conversion is { } oc)
                foreach (var cs in oc.Items)
                {
                    string k = Sig(cs.Category, cs.Id, 0, null, true);
                    known[k] = known.GetValueOrDefault(k) + cs.Quantity;
                }
            var slotOwnLeft = sameSlot && oldLink!.ItemsTracked ? oldLink.SlotOwn.Select(x => (x.Category, x.Id)).ToList() : null;
            // A first write keeps the slot's own multiplayer items only when the master has none of that item: the master's
            // own copy (a DS3 character going to another DS3 slot) takes its place, else the slot would list it twice.
            var masterKeys = ch.Inventory.Select(e => e.Key).ToHashSet(StringComparer.Ordinal);
            foreach (var it in existingTarget.Inventory)
            {
                if (it.InStorage)
                {
                    var sh = _catalog.Find(target, it);
                    if (!nativeBox) { storage.Add(NativeItem.From(it, sh?.Item.Key, "storage box (left alone)")); continue; }
                    bool st = sh?.Item.Stackable ?? it.Category is ItemCategory.Goods or ItemCategory.Ammo;
                    string k = Sig(it.Category, it.Id, it.Upgrade, it.Infusion, st);
                    int have = knownBox.GetValueOrDefault(k), q = st ? it.Quantity : 1;
                    knownBox[k] = Math.Max(0, have - q);
                    if (q <= have) continue;   // the master's boxed entry: planned again below
                    var own = st ? it with { Quantity = q - have } : it;
                    if (!InGame(target, it.Id))
                    {
                        displaced.Add(NativeItem.From(own, sh?.Item.Key, $"in the {target} slot {targetSlot} storage box, not an item of the Collection's {target}: left the box"));
                        continue;
                    }
                    var p = new PlannedItem(own.Category, own.Id, own.Quantity, own.Upgrade, own.Infusion, sh?.Item.Key, InStorage: true);
                    items.Add(p);
                    kept.Add(p);
                    storage.Add(NativeItem.From(own, sh?.Item.Key, "the slot's own storage box item (not the shared character's): kept in the box"));
                    continue;
                }
                var hit = _catalog.Find(target, it);
                // The slot's own multiplayer items (DS3 Way of White Circlet...) stay in the slot, as before the item standard:
                // the DS3 writer keeps an item one of the unknown extra records points at, so displacing it cannot be written.
                bool slotOwn = hit != null && (slotOwnLeft == null ? IsSlotOwnKind(hit.Item, target) && !masterKeys.Contains(hit.Item.Key) : slotOwnLeft.Remove((it.Category, it.Id)));
                if (slotOwn)
                {
                    keptIndexOfInventory[it] = items.Count;
                    var p = new PlannedItem(it.Category, it.Id, it.Quantity, it.Upgrade, it.Infusion, hit!.Item.Key);
                    items.Add(p);
                    kept.Add(p);
                    var ni = NativeItem.From(it, hit.Item.Key, $"the slot's own {hit.Item.Name} (standard rule native, multiplayer): left in the slot, not the master's");
                    keptNative.Add(ni);
                    slotOwnItems.Add(ni);
                    continue;
                }
                // A record that is not an item of the Collection's DS2 (an Echoes of Lordran id written before 2026-11-03, or
                // any id outside its pack) leaves the slot and waits on the master in the vault, never kept or written back.
                // In a linked slot the records the launcher wrote last time are the master's own entries (they stay on the
                // master and go to the vault through the plan below); only the rest is displaced.
                if (!InGame(target, it.Id))
                {
                    bool st = hit?.Item.Stackable ?? it.Category is ItemCategory.Goods or ItemCategory.Ammo;
                    string k = Sig(it.Category, it.Id, it.Upgrade, it.Infusion, st);
                    int have = sameSlot && oldLink!.ItemsTracked ? known.GetValueOrDefault(k) : 0, q = st ? it.Quantity : 1;
                    known[k] = Math.Max(0, have - q);
                    if (q > have)
                        displaced.Add(NativeItem.From(it with { Quantity = st ? q - have : it.Quantity }, hit?.Item.Key,
                            $"in {target} slot {targetSlot}, not an item of the Collection's {target} (Echoes of Lordran, or not in its pack): left the slot"));
                    continue;
                }
                if (hit == null || hit.Item.Scope == ItemScope.GameBound)
                {
                    keptIndexOfInventory[it] = items.Count;
                    var p = new PlannedItem(it.Category, it.Id, it.Quantity, it.Upgrade, it.Infusion, hit?.Item.Key);
                    items.Add(p);
                    kept.Add(p);
                    keptNative.Add(NativeItem.From(it, hit?.Item.Key, hit == null ? "no catalog row" : $"game-bound ({hit.Item.Subtype})"));
                }
                else if (!sameSlot || !oldLink!.ItemsTracked)
                    displaced.Add(NativeItem.From(it, hit.Item.Key, $"in {target} slot {targetSlot} before the master was first written there"));
                else
                {
                    // A linked slot: anything beyond the last snapshot changed in the slot since (only reached with
                    // DiscardUnsyncedTargetChanges). It leaves the slot but is kept in the vault, never lost.
                    string k = Sig(it.Category, it.Id, it.Upgrade, it.Infusion, hit.Item.Stackable);
                    int have = known.GetValueOrDefault(k), q = hit.Item.Stackable ? it.Quantity : 1;
                    known[k] = Math.Max(0, have - q);
                    if (q > have)
                        displaced.Add(NativeItem.From(it with { Quantity = hit.Item.Stackable ? q - have : it.Quantity }, hit.Item.Key,
                            $"changed in {target} slot {targetSlot} after the last sync; discarded from the slot (DiscardUnsyncedTargetChanges)"));
                }
            }
            if (displaced.Count > 0)
                lossy.Add(new("displaced", null, $"{displaced.Count} shared item record(s) in {target} slot {targetSlot} that are not the master's leave the slot; they are kept on the master in the {target} vault (Displaced)"));

            // 2. The master's canonical items. Stacks (goods, ammo) that land on the same target id are merged into one
            //    planned stack; each entry's share is recorded on the link, so read-back can split the stack again.
            var stackIndex = new Dictionary<(ItemCategory, int), int>();
            var boxIndex = new Dictionary<(ItemCategory, int), int>();   // boxed stacks: one per item, apart from the held one
            var shares = new List<StackShare>();
            var pool = new List<(LauncherItem E, CatalogItem Item)>();
            foreach (var e in ch.Inventory)
            {
                // The shared Bottomless Box: carried by the master, never in the held inventory. With the game's own box it
                // is written there (SharedBox.NativeBox); else the launcher keeps it.
                if (e.InBox && !nativeBox) { inBox++; continue; }
                var item = _catalog[e.Key];
                if (item == null && e.InBox) { boxNotHere++; continue; }
                if (item == null) { vaulted.Add(new VaultEntry { Uid = e.Uid, Key = e.Key, Reason = "catalog key not found (catalog changed?)" }); lossy.Add(new("vault", e.Key, "not in the item catalog; kept on the master")); continue; }
                if (item.Standard is { Rule: StandardRule.Value } && e.Native.Game != target && !StandardTargets(item, target, options).Any())
                {
                    if (e.InBox) { boxNotHere++; continue; }   // a boxed soul item is not converted: it waits in the launcher's box
                    pool.Add((e, item));   // converted by soul value below
                    continue;
                }
                (int Id, int Level, string? Infusion, ItemCategory Cat, int Units)? r = null;
                if (item.Standard != null) r = ResolveStandard(e, item, target, options, lossy, check);
                else if (Resolve(e, item, target, options, lossy, check) is { } rr) r = (rr.Id, rr.Level, rr.Infusion, item.ModelCategory, 1);
                if (r == null && e.InBox) { boxNotHere++; continue; }
                if (r == null)
                {
                    string reason = item.Standard != null ? StandardVaultReason(item, target, options) : VaultReason(item, target, options);
                    var conv = _catalog.ConversionFor(item.Key, target);
                    if (conv != null) reason += $"; Michael's closest item in {target}: {conv.ToKey} ({conv.Why}), not applied";
                    vaulted.Add(new VaultEntry { Uid = e.Uid, Key = e.Key, Reason = reason });
                    lossy.Add(new("vault", e.Key, $"{item.Name}: {reason}; kept on the master in the {target} vault"));
                    continue;
                }
                var (id, level, infusion, cat, units) = r.Value;
                if (!item.Stackable)
                {
                    written[e.Uid] = items.Count;
                    items.Add(new PlannedItem(cat, id, 1, level, infusion, item.Key, e.InBox));
                    writtenItems.Add(new WrittenItem { Uid = e.Uid, Key = e.Key, Category = cat, Id = id, Upgrade = level, Infusion = infusion, Quantity = 1, InBox = e.InBox });
                    continue;
                }
                int qty = e.Quantity / units, rest = e.Quantity % units;
                if (qty == 0 && e.InBox) { boxNotHere++; continue; }
                if (qty == 0)
                {
                    string reason = $"{e.Quantity} unit(s) are less than one {target} item of {units} units";
                    vaulted.Add(new VaultEntry { Uid = e.Uid, Key = e.Key, Reason = reason });
                    lossy.Add(new("vault", e.Key, $"{item.Name}: {reason}; kept on the master in the {target} vault"));
                    continue;
                }
                if (rest > 0) lossy.Add(new("units", e.Key, $"{item.Name}: {e.Quantity} units -> {qty} {target} item(s) of {units} units; {rest} unit(s) stay on the master"));
                var at = e.InBox ? boxIndex : stackIndex;
                if (!at.TryGetValue((cat, id), out int idx))
                {
                    at[(cat, id)] = idx = items.Count;
                    items.Add(new PlannedItem(cat, id, 0, 0, null, item.Key, e.InBox));
                }
                shares.Add(new StackShare(e, item, idx, cat, id, qty, units, rest));
            }

            // Hold cap: a planned stack above the target's limit keeps the shares read from this game whole and holds the
            // rest of the other shares back (they stay on the master, in the stash).
            foreach (var grp in shares.GroupBy(sh => sh.Index))
            {
                var first = grp.First();
                var (limit, basis) = ItemCatalog.HoldCapOf(target, first.Item, first.Id);
                int over = grp.Sum(sh => sh.Qty) - limit;
                foreach (var sh in grp.Where(sh => sh.E.Native.Game != target).Reverse())
                {
                    if (over <= 0) break;
                    int cut = Math.Min(over, sh.Qty);
                    sh.Qty -= cut;
                    sh.HeldBack += cut * sh.Units;
                    over -= cut;
                    lossy.Add(new("stack", sh.E.Key, $"{sh.Item.Name} x{sh.E.Quantity}: {target} holds at most {limit} ({basis switch { "max_num" => "max_num in the item standard", "writer" => "the writer's stack cap", _ => "assumed limit" }}); {cut * sh.Units} unit(s) stay on the master"));
                    if (basis == "assumed") check.Add($"{sh.Item.Name}: stack limit {limit} in {target} is assumed (the item standard has no max_num for it)");
                }
            }

            // Soul items without a same-value item in the target: their value is converted greedily into the target's own
            // soul items (largest first, within the hold cap), the remainder goes to the souls. The originals stay in the stash.
            if (pool.Count > 0)
            {
                long value = pool.Sum(x => x.E.Quantity * (x.Item.Standard!.SoulValue ?? 0));
                long left = value;
                var made = new List<ConvertedStack>();
                foreach (var (soul, row) in SoulItems(target, options))
                {
                    long v = soul.Standard!.SoulValue!.Value;
                    if (left < v) continue;
                    var key = (row.ReaderCategory, row.Id!.Value);
                    int have = stackIndex.TryGetValue(key, out int si) ? shares.Where(x => x.Index == si).Sum(x => x.Qty) : 0;
                    int room = Math.Max(0, StackLimit(target, soul, row.Id.Value) - have);
                    int n = (int)Math.Min(room, left / v);
                    if (n <= 0) continue;
                    if (!stackIndex.TryGetValue(key, out si))
                    {
                        stackIndex[key] = si = items.Count;
                        items.Add(new PlannedItem(row.ReaderCategory, row.Id.Value, 0, 0, null, soul.Key));
                    }
                    made.Add(new ConvertedStack { Key = soul.Key, Category = row.ReaderCategory, Id = row.Id.Value, Quantity = n, SoulValue = v });
                    left -= (long)n * v;
                }
                soulsAdded = left;
                conversion = new SoulConversion { SourceUids = pool.Select(x => x.E.Uid).ToList(), Value = value, Items = made, SoulsAdded = left };
                string into = made.Count == 0 ? "no soul item" : string.Join(", ", made.Select(m => $"{_catalog[m.Key]?.Standard?.In(target).FirstOrDefault(n => n.Id == m.Id)?.Name ?? m.Key} x{m.Quantity}"));
                foreach (var (e, item) in pool)
                {
                    var ve = new VaultEntry { Uid = e.Uid, Key = e.Key, Reason = $"converted by soul value ({target} has no {item.Standard!.SoulValue}-soul item): the original waits in the {target} stash and comes home" };
                    vaulted.Add(ve);
                    converted.Add(ve);
                }
                lossy.Add(new("soul value", null, $"{string.Join(", ", pool.Select(x => $"{x.Item.Name} x{x.E.Quantity}"))} ({value} souls) -> {target} {into}{(left > 0 ? $" + {left} souls" : "")}; the originals stay on the master in the {target} stash"));
            }

            // The planned stacks, with each share recorded on the link.
            foreach (var grp in shares.GroupBy(sh => sh.Index))
            {
                int total = grp.Sum(sh => sh.Qty) + (items[grp.Key].InStorage ? 0 : conversion?.Items.Where(c => (c.Category, c.Id) == (grp.First().Cat, grp.First().Id)).Sum(c => c.Quantity) ?? 0);
                items[grp.Key] = items[grp.Key] with { Quantity = total };
                foreach (var sh in grp)
                {
                    if (sh.Qty == 0)
                    {
                        var ve = new VaultEntry { Uid = sh.E.Uid, Key = sh.E.Key, Reason = $"the {target} stack is full (hold cap {StackLimit(target, sh.Item, sh.Id)}); it waits in the stash" };
                        vaulted.Add(ve);
                        continue;
                    }
                    written[sh.E.Uid] = grp.Key;
                    writtenItems.Add(new WrittenItem { Uid = sh.E.Uid, Key = sh.E.Key, Category = sh.Cat, Id = sh.Id, Quantity = sh.Qty, Units = sh.Units, HeldBack = sh.HeldBack, InBox = sh.E.InBox });
                }
            }
            foreach (var c in conversion?.Items ?? [])
            {
                int si = stackIndex[(c.Category, c.Id)];
                if (shares.All(sh => sh.Index != si)) items[si] = items[si] with { Quantity = items[si].Quantity + c.Quantity };
            }

            // 2b. Room: DSR's inventory array has a fixed number of records. A character that does not fit keeps its most
            //     needed items in the slot and the rest in the DSR vault (Held), as for items with no DSR version.
            if (inBox > 0) notes.Add($"{inBox} item(s) in the shared Bottomless Box are not written to the held inventory ({SharedBox.Where(target)})");
            if (boxNotHere > 0) notes.Add($"{boxNotHere} item(s) in the shared Bottomless Box have no {target} version: the launcher keeps them in the box, they are not in {target}'s own box");
            if (nativeBox) FitBox(ch, target, items, written, writtenItems, keptIndexOfInventory, notes);

            if (target == Game.Dsr && items.Count(p => !p.InStorage) > DsrRecordBudget)
                TrimToRecordBudget(ch, target, items, written, writtenItems, keptIndexOfInventory, conversion, vaulted, lossy);

            // 3. Equipment.
            equipped = PlanLoadout(ch, target, existingTarget, items, written, keptIndexOfInventory, lossy, nativeEquipped);
            // Attunement: every writer writes it (DSR since 2026-11-05: its record decoded from game-written saves and a
            // writer-made save attuned and cast in game, docs/research/dsr-attunement.md; DSR's own Attune Magic menu lists
            // only vanilla spell ids, so for a GearPort port the save is the way in). The master's attuned spells, in loadout
            // order, become the ids they were written as in the target: the same spell, or its GearPort port (the catalog's mod
            // id, from GearPort's spells.tsv via data/items/spell-ports.tsv). A spell with no counterpart there is vaulted and
            // skipped. With none, the slot keeps its own.
            var attunedUids = ch.Loadout.Spells.Where(u => u != null).Select(u => u!.Value).ToList();
            int attunementRecords = target == Game.Dsr ? Games.Dsr.DsrSaveLayout.AttunedRecords : AttunementRecords;
            if (attunedUids.Count > 0)
            {
                var ids = new List<int>();
                foreach (int u in attunedUids)
                {
                    string name = ch.Item(u) is { } li ? _catalog[li.Key]?.Name ?? li.Key : $"uid {u}";
                    if (!written.TryGetValue(u, out int pi) || items[pi].Category != ItemCategory.Spell)
                        lossy.Add(new("attunement", ch.Item(u)?.Key, $"{name}: no counterpart written to {target}, not attuned there"));
                    else if (ids.Contains(items[pi].Id))
                        lossy.Add(new("attunement", ch.Item(u)?.Key, $"{name}: attuned twice; {target} gets it once"));
                    else if (ids.Count == attunementRecords)
                        lossy.Add(new("attunement", ch.Item(u)?.Key, $"{name}: {target} has {attunementRecords} attunement records; not attuned there"));
                    else ids.Add(items[pi].Id);
                }
                if (ids.Count > 0) attuned = ids;
            }
        }
        else
            notes.Add("no existing target character given: items and equipment are not planned (the slot keeps its own); read-back will not reconcile items for this slot");

        bool ok = problems.Count == 0;
        var plan = new WritePlan
        {
            Game = target,
            Slot = targetSlot,
            Name = ch.Name,
            Stats = build?.Stats,
            SoulLevel = build?.SoulLevel,
            Souls = ch.Souls + soulsAdded,
            Items = items,
            ReplaceStorage = items != null && SharedBox.NativeBox(target),
            Equipped = equipped,
            Attuned = attuned,
            MakeLastPlayed = options.MakeLastPlayed,
        };
        if (options.MakeLastPlayed) check.Add($"{target}: the title screen's Continue loads slot {targetSlot} (MakeLastPlayed)");
        if (ch.Name.Length > 16) check.Add($"name '{ch.Name}' is longer than 16 characters; the writer may refuse or cut it");

        LauncherCharacter? committed = null;
        if (ok && baseline != null && build != null)
        {
            var link = new GameLink
            {
                Slot = targetSlot,
                ClassName = baseline.ClassName,
                BaselineStats = baseline.Stats.ToArray(),
                BaselineSoulLevel = baseline.SoulLevel,
                WrittenStats = build.Stats.ToArray(),
                WrittenSoulLevel = build.SoulLevel,
                // Without an existing character the slot keeps its items: still tracked only when the old snapshot is current.
                ItemsTracked = existingTarget != null || (sameSlot && oldLink!.ItemsTracked && oldLink.AtRevision == ch.Revision),
                WrittenItems = existingTarget != null ? writtenItems : sameSlot ? oldLink!.WrittenItems : [],
                NativeEquipped = nativeEquipped,
                Conversion = existingTarget != null ? conversion : sameSlot ? oldLink!.Conversion : null,
                SlotOwn = existingTarget != null ? slotOwnItems : sameSlot ? oldLink!.SlotOwn : [],
                AtRevision = ch.Revision,
                LastSyncUtc = DateTimeOffset.UtcNow,
            };
            ch.Links[target] = link;
            var vault = ch.Vault(target);
            if (existingTarget != null)
            {
                vault.Held = vaulted;
                vault.NativeOnly = keptNative;
                vault.Storage = storage;
                vault.Displaced.AddRange(displaced);
            }
            committed = ch;
        }
        var report = new MigrationReport
        {
            Ok = ok,
            Target = target,
            Slot = targetSlot,
            Problems = problems,
            Lossy = lossy,
            NeedsInGameCheck = check.Distinct().ToList(),
            Notes = notes,
            Written = written,
            Vaulted = vaulted,
            Kept = kept,
            Converted = converted,
            SoulsAdded = soulsAdded,
            Committed = committed,
        };
        return (plan, report);
    }

    /// <summary>
    /// After a write that left planned items out (<see cref="WriteResult.NotWritten"/>): the master entries planned at those
    /// indexes are not in the slot, so they leave the link's written snapshot (a read-back would otherwise take them as used
    /// up or dropped) and wait in the target's vault like any item the plan could not write. Changes
    /// <see cref="MigrationReport.Committed"/>; returns the master entries moved.
    /// </summary>
    /// <summary>
    /// Records a DSR plan may use: the 2048-record inventory array less the 64-record key block (counted as used, so key
    /// items never push the total over) and a margin for the records the game itself adds while playing (pickups, Fists
    /// and naked placeholders). Michael's MASTER (2026-11-16, ~1900 items with GearPort ports) did not fit at all.
    /// </summary>
    public const int DsrRecordBudget = Games.Dsr.DsrSaveLayout.InventoryCapacity - 64 - DsrRecordHeadroom;

    /// <summary>Records left free for the game (pickups, placeholders) when a DSR plan has to be trimmed.</summary>
    public const int DsrRecordHeadroom = 48;

    /// <summary>Records each game's own storage box holds (DSR: its Bottomless Box array; DS2: the box shares the main list,
    /// counted there by the writer; DS3: the storage list).</summary>
    public static int BoxCapacity(Game game) => game switch
    {
        Game.Dsr => Games.Dsr.DsrSaveLayout.BoxCapacity,
        Game.Ds3 => Games.Ds3.Ds3SlotLayout.CommonCap,
        _ => int.MaxValue,
    };

    /// <summary>
    /// A shared box with more records than <paramref name="target"/>'s own box holds: the last boxed entries (newest in)
    /// are not written there. They stay in the shared box on the master (not in the written snapshot, so a read-back leaves
    /// them alone) and are in every other game's box that has room.
    /// </summary>
    static void FitBox(LauncherCharacter ch, Game target, List<PlannedItem> items, Dictionary<int, int> written, List<WrittenItem> writtenItems,
        Dictionary<InventoryItem, int> keptIndexOfInventory, List<string> notes)
    {
        int cap = BoxCapacity(target);
        var box = Enumerable.Range(0, items.Count).Where(i => items[i].InStorage).ToList();
        if (box.Count <= cap) return;
        // The slot's own box records (no master entry) stay; then the master's, oldest in first.
        var ownIdx = box.Where(i => !written.ContainsValue(i)).ToHashSet();
        var masterIdx = box.Where(i => !ownIdx.Contains(i))
            .OrderBy(i => written.Where(w => w.Value == i).Select(w => ch.Item(w.Key)?.BoxedUtc ?? DateTimeOffset.MinValue).DefaultIfEmpty(DateTimeOffset.MinValue).Min())
            .ToList();
        var drop = masterIdx.Skip(Math.Max(0, cap - ownIdx.Count)).ToHashSet();
        if (drop.Count == 0) return;
        var map = new Dictionary<int, int>();
        var keep = new List<PlannedItem>();
        for (int i = 0; i < items.Count; i++)
        {
            if (drop.Contains(i)) continue;
            map[i] = keep.Count;
            keep.Add(items[i]);
        }
        foreach (var (uid, idx) in written.ToList())
        {
            if (map.TryGetValue(idx, out int n)) { written[uid] = n; continue; }
            written.Remove(uid);
            writtenItems.RemoveAll(w => w.Uid == uid);
        }
        foreach (var k in keptIndexOfInventory.Keys.ToList()) keptIndexOfInventory[k] = map[keptIndexOfInventory[k]];
        items.Clear();
        items.AddRange(keep);
        notes.Add($"{drop.Count} item(s) of the shared Bottomless Box do not fit {target}'s own box ({cap} records): the launcher keeps them in the box, they are not in {target}'s box");
    }

    /// <summary>
    /// Trims a DSR plan to <see cref="DsrRecordBudget"/> records. The slot's own kept records always stay; the master's
    /// records are kept by priority: (1) equipped or attuned, and stacks that carry a soul conversion; (2) non-stacking goods
    /// (keys, progression); (3) items read from DSR itself; (4) consumables and ammo; (5) everything else (GearPort ports and
    /// other cross-game gear), taken round-robin by category so every kind keeps some. What does not fit goes to the DSR
    /// vault (Held) with its reason, so read-back keeps it on the master instead of treating it as gone.
    /// </summary>
    void TrimToRecordBudget(LauncherCharacter ch, Game target, List<PlannedItem> items, Dictionary<int, int> written, List<WrittenItem> writtenItems,
        Dictionary<InventoryItem, int> keptIndexOfInventory, SoulConversion? conversion, List<VaultEntry> vaulted, List<LossyStep> lossy)
    {
        var uidsAt = written.GroupBy(kv => kv.Value).ToDictionary(g => g.Key, g => g.Select(kv => kv.Key).ToList());
        var equippedUids = ch.Loadout.AllUids().ToHashSet();
        var convertedAt = conversion == null ? new HashSet<(ItemCategory, int)>() : conversion.Items.Select(c => (c.Category, c.Id)).ToHashSet();
        int Rank(int index)
        {
            var p = items[index];
            if (convertedAt.Contains((p.Category, p.Id))) return 1;
            var uids = uidsAt.GetValueOrDefault(index) ?? [];
            if (uids.Any(equippedUids.Contains)) return 1;
            var entries = uids.Select(u => ch.Item(u)).Where(e => e != null).ToList();
            bool stack = entries.Any(e => _catalog[e!.Key]?.Stackable == true);
            if (p.Category == ItemCategory.Goods && !stack) return 2;
            if (entries.Count > 0 && entries.All(e => e!.Native.Game == target)) return 3;
            if (stack) return 4;
            return 5;
        }
        // Boxed items are in DSR's own Bottomless Box array, not in the inventory array: never trimmed here.
        var mine = uidsAt.Keys.Where(i => i < items.Count && !items[i].InStorage).ToList();
        int keptCount = items.Count(p => !p.InStorage) - mine.Count;
        int room = Math.Max(0, DsrRecordBudget - keptCount);
        if (mine.Count <= room) return;

        // Rank 1-4 in plan order, then rank 5 round-robin by category (in plan order within a category).
        var ranked = mine.Select(i => (Index: i, Rank: Rank(i))).ToList();
        var order = ranked.Where(r => r.Rank < 5).OrderBy(r => r.Rank).ThenBy(r => r.Index).Select(r => r.Index).ToList();
        var queues = ranked.Where(r => r.Rank == 5).GroupBy(r => items[r.Index].Category).OrderBy(g => g.Key)
            .Select(g => new Queue<int>(g.Select(r => r.Index).OrderBy(i => i))).ToList();
        while (queues.Any(q => q.Count > 0))
            foreach (var q in queues) if (q.Count > 0) order.Add(q.Dequeue());
        var dropped = order.Skip(room).ToHashSet();
        if (dropped.Count == 0) return;

        // Rebuild the plan without the dropped records; every index that points into it moves with it.
        var map = new Dictionary<int, int>();
        var kept = new List<PlannedItem>();
        for (int i = 0; i < items.Count; i++)
        {
            if (dropped.Contains(i)) continue;
            map[i] = kept.Count;
            kept.Add(items[i]);
        }
        int droppedUids = 0;
        foreach (var (uid, idx) in written.ToList())
        {
            if (map.TryGetValue(idx, out int n)) { written[uid] = n; continue; }
            written.Remove(uid);
            writtenItems.RemoveAll(w => w.Uid == uid);
            var e = ch.Item(uid);
            vaulted.Add(new VaultEntry { Uid = uid, Key = e?.Key ?? "", Reason = $"{target}'s inventory holds {Games.Dsr.DsrSaveLayout.InventoryCapacity} records and this character has more: it waits in the {target} stash" });
            droppedUids++;
        }
        foreach (var k in keptIndexOfInventory.Keys.ToList()) keptIndexOfInventory[k] = map[keptIndexOfInventory[k]];
        items.Clear();
        items.AddRange(kept);
        lossy.Add(new("room", null, $"{droppedUids} item(s) kept in the vault: {target}'s inventory holds {Games.Dsr.DsrSaveLayout.InventoryCapacity} records " +
            $"({DsrRecordBudget} for the character after the key block and {DsrRecordHeadroom} left free); {kept.Count} record(s) written, equipped, key, {target}-native and consumable items first"));
    }

    public static IReadOnlyList<VaultEntry> VaultNotWritten(MigrationReport report, WriteResult result)
    {
        if (result.NotWritten.Count == 0 || report.Committed is not { } ch || !ch.Links.TryGetValue(report.Target, out var link)) return [];
        var refused = result.NotWritten.ToHashSet();
        var uids = report.Written.Where(w => refused.Contains(w.Value)).Select(w => w.Key).ToHashSet();
        var vault = ch.Vault(report.Target);
        var moved = new List<VaultEntry>();
        foreach (var w in link.WrittenItems.Where(w => uids.Contains(w.Uid)).ToList())
        {
            link.WrittenItems.Remove(w);
            if (vault.Held.Any(v => v.Uid == w.Uid) || moved.Any(v => v.Uid == w.Uid)) continue;
            moved.Add(new VaultEntry { Uid = w.Uid, Key = w.Key, Reason = $"the {report.Target} writer refused {w.Category} {w.Id}: not an item of the Collection's {report.Target}" });
        }
        vault.Held.AddRange(moved);
        return moved;
    }

    string VaultReason(CatalogItem item, Game target, MigrationOptions o)
    {
        var mod = item.ModFor(target);
        if (mod.Present && mod.IsInferred && !o.WriteInferredModIds) return $"only an inferred Echoes id ({mod.Id}) exists in {target}; not written (WriteInferredModIds is off)";
        if (mod.Present && !o.AllowModItems) return $"exists in {target} only with Michael's mod ({ItemCatalog.SourceToken(mod.Source)} {mod.Id}); mod items are off";
        if (mod.Present && Collides(item)) return $"its Bonfire Collection row {mod.Id} is also a vanilla DS3 row; never written";
        return $"no {target} equivalent in the item catalog";
    }

    static bool Collides(CatalogItem item) => item.Notes.Contains("never written", StringComparison.Ordinal);

    /// <summary>Whether <paramref name="id"/> is an item of <paramref name="game"/> as the Collection ships it. DS2: not an Echoes
    /// of Lordran id (<see cref="ItemCatalog.ExcludedDs2Ids"/>) and in the pack's ItemParam (<see cref="Ds2ItemTypes"/>, when present).</summary>
    bool InGame(Game game, int id) => game != Game.Ds2 || (!_catalog.ExcludedDs2Ids.Contains(id) && Ds2ItemTypes.InGame(id));

    /// <summary>A multiplayer item of <paramref name="game"/> only (standard rule native): kept in a slot written over the first time.</summary>
    static bool IsSlotOwnKind(CatalogItem item, Game game) =>
        item.Standard is { Rule: StandardRule.Native, Category: "multiplayer" } s && s.Natives.All(n => n.Game == game);

    /// <summary>One master stack's share of a planned stack.</summary>
    sealed class StackShare(LauncherItem e, CatalogItem item, int index, ItemCategory cat, int id, int qty, int units, int heldBack)
    {
        public LauncherItem E { get; } = e;
        public CatalogItem Item { get; } = item;
        public int Index { get; } = index;
        public ItemCategory Cat { get; } = cat;
        public int Id { get; } = id;
        public int Qty { get; set; } = qty;
        public int Units { get; } = units;
        public int HeldBack { get; set; } = heldBack;
    }

    // ================================================================== the item standard (goods, rings, ammo, covenants)

    /// <summary>The rows of a standard item the plan may write in <paramref name="target"/>: "both" and tier rows with an
    /// id, vanilla first; a mod-only row (DS2 Echoes arrows) only with <see cref="MigrationOptions.AllowModItems"/>, and an
    /// Echoes id inferred from the id pattern (no standard row) only with <see cref="MigrationOptions.WriteInferredModIds"/> too.</summary>
    static IEnumerable<StandardNative> StandardTargets(CatalogItem item, Game target, MigrationOptions o) =>
        item.Standard!.In(target).Where(n => (n.Writable || (n.Inferred && o.WriteInferredModIds)) && (!n.IsMod || o.AllowModItems))
            .OrderBy(n => n.IsMod).ThenBy(n => n.Inferred);

    /// <summary>
    /// Target id, category and units per item of a standard item, or null (stash). Origin rule first: back in the game it
    /// was read from, the entry is written as that game stored it, whatever the row's direction. Otherwise the target's
    /// "both" row; a "+N" source picks the target tier N, else the highest tier below it, else the base row (lossy).
    /// </summary>
    (int Id, int Level, string? Infusion, ItemCategory Cat, int Units)? ResolveStandard(LauncherItem e, CatalogItem item, Game target, MigrationOptions o, List<LossyStep> lossy, List<string> check)
    {
        var std = item.Standard!;
        var n = e.Native;
        if (n.Game == target && InGame(target, n.Id))
        {
            var row = std.Native(target, n.Id);
            return (n.Id, 0, null, row?.ReaderCategory ?? item.ModelCategory, row?.Units ?? 1);
        }
        var src = std.Native(n.Game, n.Id);
        int tier = src?.Tier ?? 0;
        var rows = StandardTargets(item, target, o).ToList();
        if (rows.Count == 0) return null;
        bool vanilla = rows.Any(r => !r.IsMod);
        var pick = rows.Where(r => r.IsMod != vanilla).ToList();
        var chosen = pick.FirstOrDefault(r => r.Tier == tier)
            ?? pick.Where(r => r.Tier < tier).OrderByDescending(r => r.Tier).ThenBy(r => r.Direction == StandardDirection.Both ? 0 : 1).FirstOrDefault()
            ?? pick.FirstOrDefault(r => r.Direction == StandardDirection.Both) ?? pick[0];
        if (chosen.Tier != tier)
            lossy.Add(new(item.Category == CatalogCategory.Ring ? "ring tier" : "tier", item.Key,
                $"{src?.Name ?? item.Name}: {target} has no +{tier} row; written as {chosen.Name} (the master keeps {src?.Name ?? item.Name})"));
        if (chosen.IsMod) check.Add($"{chosen.Name}: {(target == Game.Ds2 ? "Echoes of Lordran" : "Bonfire Collection")} {(chosen.Inferred ? "id inferred from the id pattern" : "row")} {chosen.Id} (no vanilla row name; load {target} with the mod)");
        if (std.Rule == StandardRule.Owned) check.Add($"{chosen.Name}: the standard marks {item.Name} as owned by the {(std.Owner.Length > 0 ? std.Owner : "owning thread")} ({std.Balance}); written 1:1");
        return (chosen.Id!.Value, 0, null, chosen.ReaderCategory, chosen.Units);
    }

    string StandardVaultReason(CatalogItem item, Game target, MigrationOptions o)
    {
        var std = item.Standard!;
        var rows = std.In(target).Where(r => !r.Inferred).ToList();
        string rule = ItemStandard.StandardRuleToken(std.Rule);
        if (std.In(target).FirstOrDefault(r => r.Inferred) is { } inf && rows.Count == 0)
            return $"only an inferred Echoes id ({inf.Id}) exists in {target}; not written (WriteInferredModIds is off)";
        if (rows.Count == 0)
            return std.Rule == StandardRule.Native
                ? $"{item.Name} exists only in {string.Join("/", std.Natives.Where(x => !x.Inferred).Select(x => x.Game).Distinct())}: it waits in the {target} stash (standard rule native)"
                : $"no {target} row in the item standard (rule {rule}); it waits in the {target} stash";
        if (rows.Any(r => r.Writable && r.IsMod) && !o.AllowModItems)
            return $"exists in {target} only with Michael's mod ({string.Join(", ", rows.Where(r => r.IsMod).Select(r => r.Id))}); mod items are off";
        if (rows.All(r => r.Direction == StandardDirection.NewRow))
            return $"{target} has no row for {item.Name} yet (the standard marks it new-row: it needs a new param row); it waits in the stash";
        return $"the standard marks the {target} rows of {item.Name} read-only ({string.Join(", ", rows.Select(r => $"{r.Id} {r.Name}"))}); it waits in the stash";
    }

    /// <summary>The soul items (rule value) <paramref name="target"/> can be written, largest value first, with the row written.</summary>
    IEnumerable<(CatalogItem Item, StandardNative Row)> SoulItems(Game target, MigrationOptions o) =>
        _catalog.Items.Where(i => i.Standard is { Rule: StandardRule.Value, SoulValue: > 0 })
            .Select(i => (Item: i, Row: StandardTargets(i, target, o).FirstOrDefault(r => r.Direction == StandardDirection.Both)))
            .Where(x => x.Row != null)
            .OrderByDescending(x => x.Item.Standard!.SoulValue)
            .Select(x => (x.Item, x.Row!));

    /// <summary>
    /// Brings a launcher file written by an older build up to the current catalog (formatVersion 1 -> 2,
    /// <see cref="ItemCatalogUpgrade.UpgradeLauncherFile"/>): old keys renamed, items that became shared kept as the slots' own,
    /// items that became game-bound moved off the master. Idempotent; the committed master is written as version 2.
    /// </summary>
    void NormalizeKeys(LauncherCharacter ch, List<string> notes) => notes.AddRange(_catalog.UpgradeLauncherFile(ch).Notes);

    /// <summary>The target id, level and infusion of a canonical entry, or null when it goes to the vault.</summary>
    (int Id, int Level, string? Infusion)? Resolve(LauncherItem e, CatalogItem item, Game target, MigrationOptions o, List<LossyStep> lossy, List<string> check)
    {
        var n = e.Native;
        // Origin rule: back in the game it was read from, an item is written exactly as that game stored it (unless that id is
        // no longer an item of the game: an Echoes of Lordran id read from DS2 before 2026-11-03 is mapped like any other item).
        if (n.Game == target && InGame(target, n.Id)) return (n.Id, n.Level, n.Infusion);

        var v = item.For(target);
        var mod = item.ModFor(target);
        bool useMod = false;
        int baseId;
        if (!v.Present && !mod.Present && RingTierBase(item) is { } tierBase && tierBase.For(target).Present)
        {
            // A ring tier the target lacks (DS3 Havel's Ring+2 in DSR): the base ring, written as such (DS2/DS3 +N rings are their own rows).
            lossy.Add(new("ring tier", item.Key, $"{item.Name}: {target} has no {item.Name}; written as {tierBase.Name} (the master keeps {item.Name})"));
            return (tierBase.For(target).Id!.Value, 0, null);
        }
        if (v.Present) baseId = v.Id!.Value;
        else if (mod.Present && o.AllowModItems && (!mod.IsInferred || o.WriteInferredModIds) && !(target == Game.Ds3 && Collides(item)))
        {
            baseId = mod.Id!.Value;
            useMod = true;
        }
        else return null;

        string from = $"{n.Game}";
        if (item.Category != CatalogCategory.Armor && !item.IsWeaponFamily)
        {
            if (useMod) check.Add($"{item.Name}: {ModName(mod)} id {baseId} (load {target} with the mod)");
            return (baseId, 0, null);
        }

        if (item.Category == CatalogCategory.Armor)
        {
            if (n.Level > 0) lossy.Add(new("upgrade", item.Key, $"{item.Name} +{n.Level} ({from}): armor reinforcement does not cross games; written +0 in {target} (the master keeps +{n.Level})"));
            if (useMod) check.Add($"{item.Name}: {ModName(mod)} armor row {baseId} (load {target} with the mod)");
            return (baseId, 0, null);
        }

        // Weapons, shields, catalysts.
        if (useMod)
        {
            // Infusion (Michael 2026-11-10: infusions carry across games, closest match): the mapped infusion when the mod row
            // has that infused row: a DSR GearPort port is its template's family (infusable when the template is), DS2 stores
            // the infusion in the record (a +10 mod weapon takes one, like vanilla), DS3 lists its infused mod rows
            // (Ds3ModInfusions, from GearPort ds3-infusions). Echoes/Bonfire rows without such a fact stay uninfused.
            string? mInf = n.Game == Game.Dsr && !item.Dsr.Infusable ? null : n.Infusion;
            string? modInf = null;
            int modInfIndex = 0;
            if (mInf != null && mInf != "Normal")
            {
                var (mapped, why) = UpgradeRules.MapInfusion(n.Game, mInf, target);
                int idx = mapped == null ? 0 : UpgradeRules.InfusionIndex(target, mapped);
                bool canInfuse = idx > 0 && target switch
                {
                    Game.Dsr => GearPorts.WeaponFamily(Game.Dsr, baseId) != null && Games.Dsr.DsrItemTable.FindWeaponFamily(baseId) is { Infusable: true },
                    Game.Ds3 => Ds3ModInfusions.Has(baseId, idx),
                    _ => item.Category != CatalogCategory.Catalyst && ModWeaponMax.Get(Game.Ds2, baseId) == 10,
                };
                if (canInfuse)
                {
                    modInf = mapped; modInfIndex = idx;
                    if (!string.Equals(mapped, mInf, StringComparison.OrdinalIgnoreCase))
                        lossy.Add(new("infusion", item.Key, $"{item.Name}: {from} {mInf} -> {target} {mapped} ({why})"));
                }
                else
                    lossy.Add(new("infusion", item.Key, mapped == null
                        ? $"{item.Name}: {from} {mInf} has no {target} equivalent ({why}); written without infusion"
                        : $"{item.Name}: {ModName(mod)} row {baseId} takes no {mapped} infusion in {target}; {from} {mInf} dropped (the master keeps it)"));
            }

            // The level: the mod row's maximum comes from the installed Collection params (ModWeaponMax); every game stores a
            // weapon's level the same way for vanilla and mod rows. A DSR infusion path sets its own maximum.
            int modLevel = 0;
            if (n.Level > 0)
            {
                int? fromMax = UpgradeRules.MaxLevel(n.Game, item, mInf);
                int? toMax = target == Game.Dsr && modInfIndex > 0 ? UpgradeRules.DsrPathMax[modInfIndex] : ModWeaponMax.Get(target, baseId);
                if (fromMax == null || toMax == null)
                    lossy.Add(new("upgrade", item.Key, $"{item.Name} +{n.Level} ({from}): maximum level of {ModName(mod)} row {baseId} unknown; written +0 (the master keeps +{n.Level})"));
                else
                {
                    modLevel = UpgradeRules.MapLevel(n.Level, fromMax.Value, toMax.Value);
                    if (modLevel != n.Level || fromMax != toMax)
                        lossy.Add(new("upgrade", item.Key, $"{item.Name} +{n.Level}/{fromMax} ({from}) -> +{modLevel}/{toMax} ({target}, {ModName(mod)} row {baseId}), fraction of the maximum"));
                }
            }
            check.Add($"{item.Name}: {ModName(mod)} weapon row {baseId}{(modInf != null ? $" {modInf}" : "")}{(modLevel > 0 ? $" +{modLevel}" : "")} (load {target} with the mod)");
            return (ItemCatalog.PlannedId(target, ItemCategory.Weapon, baseId, modLevel, modInfIndex), modLevel, modInf);
        }

        // A DSR row that takes no infusion has no infusion, whatever its hundreds digit says: the boss-soul weapon
        // variants (Smough's Hammer 856400, Dragonslayer Spear 1051300; DSRSave items.json) read with a path name.
        string? nInf = n.Game == Game.Dsr && !item.Dsr.Infusable ? null : n.Infusion;

        // Infusion: explicit table, then the target weapon must take infusions at all.
        string? inf = null;
        if (nInf != null && nInf != "Normal")
        {
            var (mapped, why) = UpgradeRules.MapInfusion(n.Game, nInf, target);
            bool canInfuse = target switch
            {
                Game.Dsr => item.Dsr.Infusable,
                Game.Ds3 => item.Ds3.Infusable,
                _ => item.Category != CatalogCategory.Catalyst && item.Ds2.MaxUpgrade == 10,
            };
            if (mapped != null && canInfuse)
            {
                inf = mapped;
                if (!string.Equals(mapped, nInf, StringComparison.OrdinalIgnoreCase))
                    lossy.Add(new("infusion", item.Key, $"{item.Name}: {from} {nInf} -> {target} {mapped} ({why})"));
                if (target == Game.Ds2) check.Add($"{item.Name}: DS2 infusion {mapped} on a weapon whose DS2 infusability is inferred");
            }
            else
                lossy.Add(new("infusion", item.Key, mapped == null
                    ? $"{item.Name}: {from} {nInf} has no {target} equivalent ({why}); written without infusion"
                    : $"{item.Name}: {target} {item.Name} takes no infusion; {from} {nInf} dropped"));
        }

        int level = 0;
        if (n.Level > 0)
        {
            int? fromMax = UpgradeRules.MaxLevel(n.Game, item, nInf);
            int? toMax = UpgradeRules.MaxLevel(target, item, inf);
            if (fromMax == null || toMax == null)
                lossy.Add(new("upgrade", item.Key, $"{item.Name} +{n.Level} ({from}): maximum level unknown in {(fromMax == null ? from : target.ToString())}; written +0 (the master keeps +{n.Level})"));
            else
            {
                level = UpgradeRules.MapLevel(n.Level, fromMax.Value, toMax.Value);
                if (level != n.Level || fromMax != toMax)
                    lossy.Add(new("upgrade", item.Key, $"{item.Name} +{n.Level}/{fromMax} ({from}) -> +{level}/{toMax} ({target}), fraction of the maximum"));
                if (target == Game.Ds2) check.Add($"{item.Name}: DS2 maximum +{toMax} is inferred");
            }
        }
        int infIndex = inf == null ? 0 : UpgradeRules.InfusionIndex(target, inf);
        if (infIndex < 0) { inf = null; infIndex = 0; }
        return (ItemCatalog.PlannedId(target, ItemCategory.Weapon, baseId, level, infIndex), level, inf);
    }

    /// <summary>The base ring of a "+N" ring row (key "...-plus-N"), when the catalog has it.</summary>
    CatalogItem? RingTierBase(CatalogItem item)
    {
        if (item.Category != CatalogCategory.Ring) return null;
        var m = System.Text.RegularExpressions.Regex.Match(item.Key, "^(.+)-plus-[0-9]$");
        return m.Success ? _catalog[m.Groups[1].Value] : null;
    }

    static string ModName(GameMapping m) => m.Source switch
    {
        MappingSource.ModBonfire => "Bonfire Collection",
        MappingSource.ModEchoes => "Echoes of Lordran",
        MappingSource.ModEchoesInferred => "Echoes of Lordran (inferred id)",
        MappingSource.ModGearPort => "GearPort port",
        _ => "mod",
    };

    static string Describe(NativeState n) => $"{(n.Infusion != null ? n.Infusion + " " : "")}+{n.Level}";

    PlannedLoadout PlanLoadout(LauncherCharacter ch, Game target, GameCharacter existing, List<PlannedItem> items,
        Dictionary<int, int> written, Dictionary<InventoryItem, int> keptIndex, List<LossyStep> lossy, Dictionary<string, int> nativeEquipped)
    {
        var (hands, rings) = SlotCounts(target);
        var lo = ch.Loadout;
        var used = new HashSet<int>();

        // Game-bound items the slot has equipped now (a DS3 covenant ring, say): re-equipped where the master's slot is empty.
        var nativeNow = new Dictionary<string, int>();
        if (existing.Equipped is { } eq)
        {
            void Native(string slot, int? id, ItemCategory kind)
            {
                if (id is not int v) return;
                var inv = existing.Inventory.FirstOrDefault(i => !i.InStorage && i.Id == v && SameKind(kind, i.Category) && keptIndex.ContainsKey(i) && !nativeNow.ContainsValue(keptIndex[i]));
                if (inv != null) nativeNow[slot] = keptIndex[inv];
            }
            for (int i = 0; i < eq.RightHand.Length; i++) Native($"R{i + 1}", eq.RightHand[i], ItemCategory.Weapon);
            for (int i = 0; i < eq.LeftHand.Length; i++) Native($"L{i + 1}", eq.LeftHand[i], ItemCategory.Weapon);
            Native("Head", eq.Head, ItemCategory.Armor); Native("Chest", eq.Chest, ItemCategory.Armor);
            Native("Hands", eq.Hands, ItemCategory.Armor); Native("Legs", eq.Legs, ItemCategory.Armor);
            for (int i = 0; i < eq.Rings.Length; i++) Native($"Ring {i + 1}", eq.Rings[i], ItemCategory.Ring);
        }

        int? Slot(string name, int? uid, Func<CatalogItem, bool> fits)
        {
            if (uid is int u)
            {
                var e = ch.Item(u);
                var item = e == null ? null : _catalog[e.Key];
                if (e == null || item == null) { lossy.Add(new("equipment", null, $"{name}: item {u} is missing")); }
                else if (!written.TryGetValue(u, out int idx)) lossy.Add(new("equipment", e.Key, e.InBox ? $"{name}: {item.Name} is in the Bottomless Box; slot left empty" : $"{name}: {item.Name} is in the {target} vault; slot left empty"));
                else if (!fits(item) || (name.StartsWith("Ring", StringComparison.Ordinal) && items[idx].Category != ItemCategory.Ring && e.Native.Game != target))
                    lossy.Add(new("equipment", e.Key, $"{name}: {item.Name} does not fit this slot in {target}; slot left empty"));
                else if (!used.Add(idx)) lossy.Add(new("equipment", e.Key, $"{name}: {item.Name} is already equipped in another slot"));
                else return idx;
            }
            if (nativeNow.TryGetValue(name, out int k) && used.Add(k))
            {
                var p = items[k];
                nativeEquipped[name] = p.Id;
                return k;
            }
            return null;
        }

        static bool Hand(CatalogItem i) => i.IsWeaponFamily;
        static bool Ring(CatalogItem i) => i.Category == CatalogCategory.Ring;
        static Func<CatalogItem, bool> Armor(string sub) => i => i.Category == CatalogCategory.Armor && i.Subtype == sub;

        var right = new int?[hands];
        var left = new int?[hands];
        var ringSlots = new int?[rings];
        for (int i = 0; i < hands; i++)
        {
            right[i] = Slot($"R{i + 1}", i < lo.RightHand.Length ? lo.RightHand[i] : null, Hand);
            left[i] = Slot($"L{i + 1}", i < lo.LeftHand.Length ? lo.LeftHand[i] : null, Hand);
        }
        for (int i = hands; i < lo.RightHand.Length; i++)
            if (lo.RightHand[i] is int u && ch.Item(u) is { } e) lossy.Add(new("equipment", e.Key, $"R{i + 1}: {target} has {hands} right-hand slots; {_catalog[e.Key]?.Name} stays in the inventory unequipped"));
        for (int i = hands; i < lo.LeftHand.Length; i++)
            if (lo.LeftHand[i] is int u && ch.Item(u) is { } e) lossy.Add(new("equipment", e.Key, $"L{i + 1}: {target} has {hands} left-hand slots; {_catalog[e.Key]?.Name} stays in the inventory unequipped"));
        for (int i = 0; i < rings; i++) ringSlots[i] = Slot($"Ring {i + 1}", i < lo.Rings.Length ? lo.Rings[i] : null, Ring);
        for (int i = rings; i < lo.Rings.Length; i++)
            if (lo.Rings[i] is int u && ch.Item(u) is { } e) lossy.Add(new("equipment", e.Key, $"Ring {i + 1}: {target} has {rings} ring slots; {_catalog[e.Key]?.Name} stays in the inventory unequipped"));

        return new PlannedLoadout(right, left,
            Slot("Head", lo.Head, Armor("head")), Slot("Chest", lo.Chest, Armor("chest")),
            Slot("Hands", lo.Hands, Armor("hands")), Slot("Legs", lo.Legs, Armor("legs")),
            ringSlots);
    }

    static bool SameKind(ItemCategory slotKind, ItemCategory itemKind) => slotKind switch
    {
        ItemCategory.Weapon => itemKind is ItemCategory.Weapon or ItemCategory.Ammo,
        ItemCategory.Ring => itemKind is ItemCategory.Ring or ItemCategory.Other, // DS3 covenants are accessory rows read as Other
        _ => itemKind == slotKind,
    };

    /// <summary>Differences between what the launcher last wrote/read for a slot and what the slot holds now (empty = in sync).</summary>
    List<string> UnsyncedChanges(Game game, GameLink link, GameCharacter now, IReadOnlyList<NativeItem> ownStorage)
    {
        var diff = new List<string>();
        if (link.WrittenStats is { } ws)
        {
            var read = StatTranslator.StatsOf(now);
            if (!read.SequenceEqual(ws)) diff.Add($"stats [{string.Join(" ", ws)}] -> [{string.Join(" ", read)}]");
        }
        bool nativeBox = SharedBox.NativeBox(game);
        var expected = link.WrittenItems.GroupBy(w => (w.InBox ? "box " : "") + Sig(w.Category, w.Id, w.Upgrade, w.Infusion, _catalog[w.Key]?.Stackable == true))
            .ToDictionary(g => g.Key, g => g.Sum(w => w.Quantity));
        foreach (var c in link.Conversion?.Items ?? [])
        {
            string k = Sig(c.Category, c.Id, 0, null, true);
            expected[k] = expected.GetValueOrDefault(k) + c.Quantity;
        }
        var actual = new Dictionary<string, int>();
        var own = link.SlotOwn.Select(x => (x.Category, x.Id)).ToList();
        foreach (var it in now.Inventory.Where(i => !i.InStorage))
        {
            var hit = _catalog.Find(game, it);
            if (hit == null || hit.Item.Scope == ItemScope.GameBound || own.Remove((it.Category, it.Id))) continue;
            string s = Sig(it.Category, it.Id, it.Upgrade, it.Infusion, hit.Item.Stackable);
            actual[s] = actual.GetValueOrDefault(s) + (hit.Item.Stackable ? it.Quantity : 1);
        }
        if (nativeBox)
        {
            var ownLeft = ownStorage.Select(CopyOf).ToList();
            foreach (var it in now.Inventory.Where(i => i.InStorage))
            {
                var hit = _catalog.Find(game, it);
                if (hit == null || hit.Item.Scope == ItemScope.GameBound) continue;
                int q = hit.Item.Stackable ? it.Quantity : 1;
                q -= TakeOwn(ownLeft, it, hit.Item.Stackable);
                if (q <= 0) continue;
                string s = "box " + Sig(it.Category, it.Id, it.Upgrade, it.Infusion, hit.Item.Stackable);
                actual[s] = actual.GetValueOrDefault(s) + q;
            }
        }
        foreach (var k in expected.Keys.Union(actual.Keys).OrderBy(k => k, StringComparer.Ordinal))
        {
            int a = expected.GetValueOrDefault(k), b = actual.GetValueOrDefault(k);
            if (a != b) diff.Add($"{k} x{a} -> x{b}");
        }
        return diff;
    }

    static NativeItem CopyOf(NativeItem o) => new()
    {
        Category = o.Category, Id = o.Id, Quantity = o.Quantity, Upgrade = o.Upgrade, Infusion = o.Infusion, Name = o.Name, Key = o.Key, Reason = o.Reason,
    };

    /// <summary>How much of storage record <paramref name="it"/> is the slot's own (<paramref name="own"/>: the vault's
    /// Storage as last read, consumed as matched).</summary>
    static int TakeOwn(List<NativeItem> own, InventoryItem it, bool stackable)
    {
        int took = 0;
        for (int k = 0; k < own.Count; k++)
        {
            var o = own[k];
            if (o.Category != it.Category || o.Id != it.Id) continue;
            if (!stackable && (o.Upgrade != it.Upgrade || !string.Equals(o.Infusion, it.Infusion, StringComparison.OrdinalIgnoreCase))) continue;
            int want = (stackable ? it.Quantity : 1) - took;
            int n = stackable ? Math.Min(want, o.Quantity) : 1;
            took += n;
            if (stackable && o.Quantity > n) { o.Quantity -= n; own[k] = o; }
            else { own.RemoveAt(k); k--; }
            if (took >= (stackable ? it.Quantity : 1)) break;
        }
        return took;
    }

    static string Sig(ItemCategory cat, int id, int upgrade, string? infusion, bool stackable) =>
        stackable ? $"{cat} {id}" : $"{cat} {id} +{upgrade}{(infusion != null ? " " + infusion : "")}";

    // ================================================================== ReadBack

    /// <summary>After a session: folds what the game's slot holds now back into the master (stats via StatTranslator.ReadBack).</summary>
    public LauncherCharacter ReadBack(LauncherCharacter character, Game game, GameCharacter afterPlay) =>
        ReadBackDetailed(character, game, afterPlay).Character;

    /// <summary>
    /// Like <see cref="ReadBack"/>, with the report. Items written by the launcher are matched back by uid: a changed
    /// level or infusion updates the canonical entry (now native to this game), a missing one was used, sold or dropped
    /// in game and leaves the master, new shared items become canonical entries, and this game's own items (keys, Estus)
    /// refresh its vault. Items held in the vault for this game are untouched. Refused (problems, master unchanged) when
    /// the slot is not the linked one, or is stale (the master changed in another game since this slot was written).
    /// </summary>
    public ReadBackReport ReadBackDetailed(LauncherCharacter character, Game game, GameCharacter afterPlay)
    {
        var ch = character.Clone();
        var notes = new List<string>();
        var problems = new List<string>();
        NormalizeKeys(ch, notes);
        if (afterPlay.Game != game) throw new ArgumentException($"character is from {afterPlay.Game}, not {game}", nameof(afterPlay));
        if (!ch.Links.TryGetValue(game, out var link))
            return new ReadBackReport(character, SyncKind.Refused, notes, [$"the master is not linked to {game}; use Import or Plan first"], false);
        if (afterPlay.Slot != link.Slot)
            return new ReadBackReport(character, SyncKind.Refused, notes, [$"the master is linked to {game} slot {link.Slot}, not slot {afterPlay.Slot}"], false);
        if (link.AtRevision != ch.Revision)
            return new ReadBackReport(character, SyncKind.Refused, notes,
                [$"{game} slot {link.Slot} is stale: it was written at revision {link.AtRevision} but the master is at revision {ch.Revision} (it changed in another game since). Write the master to {game} first."], false);

        bool changed = false;

        // ---- stats
        var read = StatTranslator.StatsOf(afterPlay);
        var sync = StatTranslator.ReadBack(game, ch.LauncherPoints, link.Baseline(game), link.WrittenStats, read, afterPlay.SoulLevel);
        notes.AddRange(sync.Warnings);
        if (sync.Accepted)
        {
            if (!sync.Points.Equals(ch.LauncherPoints)) changed = true;
            ch.Points = sync.Points.Values.ToArray();
            link.WrittenStats = read;
            link.WrittenSoulLevel = afterPlay.SoulLevel;
        }
        else problems.Add($"stats not read back: {string.Join(" ", sync.Warnings)}");

        // ---- items (before the souls: an untouched soul conversion takes its added souls out again)
        long soulsLent = 0;
        if (link.ItemsTracked)
        {
            int before = ch.Inventory.Count;
            var beforeSig = string.Join("|", ch.Inventory.Select(i => $"{i.Uid}:{i.Key}:{i.Quantity}:{i.Native.Game}:{i.Native.Id}:{i.Native.Level}:{i.Native.Infusion}"));
            var uidOf = AbsorbInventory(ch, game, afterPlay, link, notes, snapshot: link.WrittenItems);
            soulsLent = link.Conversion?.SoulsAdded ?? 0;
            var loadout = LoadoutFrom(game, afterPlay, uidOf, link, ch, keepOtherGames: true);
            // A boxed item the slot has equipped. Put in the box from the launcher or the overlay after this slot was last
            // written or read: that move is newer than the slot's loadout, so the item stays in the box and the slot is left
            // empty. Otherwise the game's choice wins and it comes back out (an equipped item is never in the box).
            foreach (int u in loadout.AllUids().ToList())
                if (ch.Item(u) is { InBox: true } boxed)
                {
                    string name = _catalog[boxed.Key]?.Name ?? boxed.Key;
                    if (boxed.BoxedUtc is { } at && (link.LastSyncUtc == null || at > link.LastSyncUtc))
                    {
                        loadout.Remove(u);
                        notes.Add($"{name} was put in the Bottomless Box after {game} was last synced: it stays there, unequipped");
                    }
                    else
                    {
                        boxed.InBox = false;
                        boxed.BoxedUtc = null;
                        notes.Add($"{name} is equipped in {game}: taken back out of the Bottomless Box");
                    }
                }
            if (!loadout.SameAs(ch.Loadout)) { changed = true; notes.Add($"equipment changed in {game}"); }
            ch.Loadout = loadout;
            var afterSig = string.Join("|", ch.Inventory.Select(i => $"{i.Uid}:{i.Key}:{i.Quantity}:{i.Native.Game}:{i.Native.Id}:{i.Native.Level}:{i.Native.Infusion}"));
            if (beforeSig != afterSig) changed = true;
        }
        else notes.Add($"{game} slot items were not written by the launcher (no existing character at plan time); items not read back");

        // ---- souls
        long souls = afterPlay.Souls - soulsLent;
        if (ch.Souls != souls) { changed = true; notes.Add($"souls {ch.Souls} -> {souls}{(soulsLent > 0 ? $" ({afterPlay.Souls} held, {soulsLent} of them added by the soul-value conversion)" : "")}"); }
        ch.Souls = souls;

        RecordHistory(ch, game, afterPlay, notes);
        if (changed) ch.Revision++;
        link.AtRevision = ch.Revision;
        link.LastSyncUtc = DateTimeOffset.UtcNow;
        ch.Validate();
        return new ReadBackReport(ch, sync.Kind, notes, problems, changed);
    }

    /// <summary>
    /// A stale slot (written at an older revision; the master changed in another game since) whose items changed in the
    /// game after the launcher wrote it: what changed there is folded into the master as changes, so that
    /// <see cref="Plan"/> can then write the master over the slot without losing it (the slot's real contents win for
    /// items, as in a read-back). A full read-back cannot be used: the master's newer stats, souls and loadout must stay.
    /// Changes are taken against what the launcher wrote (the link's snapshot), never as absolute amounts, so items used up
    /// or sold in another game since are not brought back: a written copy that is gone leaves the master, an upgraded one
    /// takes the game's level, a stack takes the difference, anything new joins the master. Refused (problems, master
    /// unchanged) when the slot's stats changed or a soul-value conversion is unsettled: those cannot be matched up safely.
    /// With nothing changed it returns the character as it is (Changed false).
    /// </summary>
    public ReadBackReport ReconcileStaleItems(LauncherCharacter character, Game game, GameCharacter now)
    {
        var notes = new List<string>();
        if (now.Game != game || !character.Links.TryGetValue(game, out var link0) || link0.Slot != now.Slot || !link0.ItemsTracked)
            return new ReadBackReport(character, SyncKind.Unchanged, notes, [], false);
        var ch = character.Clone();
        NormalizeKeys(ch, notes);
        var link = ch.Links[game];
        var vault = ch.Vault(game);
        if (UnsyncedChanges(game, link, now, vault.Storage).Count == 0) return new ReadBackReport(character, SyncKind.Unchanged, [], [], false);
        if (link.WrittenStats is { } ws && !StatTranslator.StatsOf(now).SequenceEqual(ws))
            return new ReadBackReport(character, SyncKind.Refused, notes, [$"{game} slot {link.Slot}: its stats changed in the game since the launcher wrote it, and the master changed in another game since, so the two cannot be matched up"], false);
        if (link.Conversion != null)
            return new ReadBackReport(character, SyncKind.Refused, notes, [$"{game} slot {link.Slot}: an unsettled soul-value conversion is in the slot"], false);

        // What the slot holds now, read as UnsyncedChanges reads it (the slot's own items and game-bound ones left out).
        bool nativeBox = SharedBox.NativeBox(game);
        var actual = new List<(InventoryItem It, CatalogItem Item, int Qty)>();
        var own = link.SlotOwn.Select(x => (x.Category, x.Id)).ToList();
        foreach (var it in now.Inventory.Where(i => !i.InStorage))
        {
            var hit = _catalog.Find(game, it);
            if (hit == null || hit.Item.Scope == ItemScope.GameBound || own.Remove((it.Category, it.Id))) continue;
            actual.Add((it, hit.Item, hit.Item.Stackable ? it.Quantity : 1));
        }
        if (nativeBox)
        {
            var ownLeft = vault.Storage.Select(CopyOf).ToList();
            foreach (var it in now.Inventory.Where(i => i.InStorage))
            {
                var hit = _catalog.Find(game, it);
                if (hit == null || hit.Item.Scope == ItemScope.GameBound) continue;
                int q = (hit.Item.Stackable ? it.Quantity : 1) - TakeOwn(ownLeft, it, hit.Item.Stackable);
                if (q > 0) actual.Add((it, hit.Item, q));
            }
        }

        var newWritten = new List<WrittenItem>();
        var used = new HashSet<InventoryItem>(ReferenceEqualityComparer.Instance);
        bool changed = false;

        // ---- one copy: the same record, then the same item changed in the game, else gone
        var copies = link.WrittenItems.Where(w => _catalog[w.Key]?.Stackable != true).ToList();
        var left = new List<WrittenItem>();
        foreach (var w in copies)
        {
            bool Exact((InventoryItem It, CatalogItem Item, int Qty) a) => !used.Contains(a.It) && !a.Item.Stackable && a.It.Category == w.Category
                && a.It.Id == w.Id && a.It.Upgrade == w.Upgrade && a.It.Infusion == w.Infusion;
            var hit = actual.FirstOrDefault(a => Exact(a) && a.It.InStorage == w.InBox);
            if (hit.It == null) hit = actual.FirstOrDefault(Exact);
            if (hit.It == null) { left.Add(w); continue; }
            used.Add(hit.It);
            newWritten.Add(Written(w.Uid, w.Key, hit.It));
            if (hit.It.InStorage != w.InBox && ch.Item(w.Uid) is { } moved)
            {
                moved.InBox = hit.It.InStorage;
                moved.BoxedUtc = moved.InBox ? DateTimeOffset.UtcNow : null;
                changed = true;
                notes.Add($"{hit.Item.Name} was {(moved.InBox ? "put in" : "taken out of")} the {game} box");
            }
        }
        foreach (var w in left)
        {
            var e = ch.Item(w.Uid);
            var hit = actual.FirstOrDefault(a => !used.Contains(a.It) && !a.Item.Stackable && (a.Item.Key == w.Key ||
                (a.It.Category == w.Category && ItemCatalog.BaseId(game, a.It.Category, a.It.Id) == ItemCatalog.BaseId(game, w.Category, w.Id))));
            string name = _catalog[w.Key]?.Name ?? w.Key;
            if (hit.It != null)
            {
                used.Add(hit.It);
                if (e != null)
                {
                    e.Native = new NativeState { Game = game, Id = hit.It.Id, Level = hit.It.Upgrade, Infusion = hit.It.Infusion };
                    e.InBox = hit.It.InStorage;
                    newWritten.Add(Written(e.Uid, e.Key, hit.It));
                    notes.Add($"{name}: +{w.Upgrade} -> +{hit.It.Upgrade}{(hit.It.Infusion != null ? " " + hit.It.Infusion : "")} in {game}");
                }
                else used.Remove(hit.It);   // its entry left the master since: the record is new to it below
                changed = true;
                continue;
            }
            if (e != null)
            {
                ch.Inventory.Remove(e);
                ch.Loadout.Remove(e.Uid);
                notes.Add($"{name}{(w.Upgrade > 0 ? $" +{w.Upgrade}" : "")} is gone from {game} (sold, dropped or used there): removed from the master");
                changed = true;
            }
        }

        // ---- stacks: the difference against what was written, per item and place (bag or the game's box)
        var stackWritten = link.WrittenItems.Where(w => _catalog[w.Key]?.Stackable == true).ToList();
        var stackKeys = stackWritten.Select(w => (Category: w.Category, Id: w.Id, InBox: w.InBox))
            .Union(actual.Where(a => a.Item.Stackable).Select(a => (Category: a.It.Category, Id: a.It.Id, InBox: a.It.InStorage))).ToList();
        foreach (var k in stackKeys)
        {
            var recs = actual.Where(a => a.Item.Stackable && !used.Contains(a.It) && (a.It.Category, a.It.Id, a.It.InStorage) == k).ToList();
            foreach (var r in recs) used.Add(r.It);
            int found = recs.Sum(r => r.Qty);
            var mine = stackWritten.Where(w => (w.Category, w.Id, w.InBox) == k).OrderBy(w => ch.Item(w.Uid)?.Native.Game == game ? 0 : 1).ToList();
            int delta = found - mine.Sum(w => w.Quantity);
            foreach (var w in mine)
            {
                var e = ch.Item(w.Uid);
                int q = w.Quantity;
                if (delta < 0)
                {
                    int cut = Math.Min(-delta, q);
                    q -= cut;
                    delta += cut;
                    if (e != null && cut > 0)
                    {
                        e.Quantity -= cut * w.Units;
                        notes.Add($"{_catalog[w.Key]?.Name ?? w.Key}: {cut} fewer in {game}");
                        if (e.Quantity <= 0) { ch.Inventory.Remove(e); ch.Loadout.Remove(e.Uid); }
                        changed = true;
                    }
                }
                else if (delta > 0 && e != null)
                {
                    e.Quantity += delta * w.Units;
                    q += delta;
                    notes.Add($"{_catalog[w.Key]?.Name ?? w.Key}: {delta} more in {game}");
                    delta = 0;
                    changed = true;
                }
                if (q > 0 && ch.Item(w.Uid) != null)
                    newWritten.Add(new WrittenItem { Uid = w.Uid, Key = w.Key, Category = w.Category, Id = w.Id, Quantity = q, Units = w.Units, HeldBack = w.HeldBack, InBox = w.InBox });
            }
            if (delta > 0 && recs.Count > 0)
            {
                var r0 = recs[0];
                int units = UnitsOf(r0.Item, game, r0.It.Id);
                var s = AddStack(ch, game, r0.Item, r0.It.Id, delta * units, k.InBox);
                var w = newWritten.FirstOrDefault(x => x.Uid == s.Uid);
                if (w != null) w.Quantity += delta;
                else newWritten.Add(new WrittenItem { Uid = s.Uid, Key = s.Key, Category = k.Category, Id = k.Id, Quantity = delta, Units = units, InBox = k.InBox });
                notes.Add($"new in {game}: {r0.Item.Name} x{delta}");
                changed = true;
            }
        }

        // ---- copies the launcher never wrote: new to the master
        foreach (var (it, item, _) in actual)
        {
            if (used.Contains(it) || item.Stackable) continue;
            used.Add(it);
            var e = new LauncherItem
            {
                Uid = ch.NextUid++, Key = item.Key, Quantity = 1,
                Native = new NativeState { Game = game, Id = it.Id, Level = it.Upgrade, Infusion = it.Infusion },
                InBox = it.InStorage, BoxedUtc = it.InStorage ? DateTimeOffset.UtcNow : null,
            };
            ch.Inventory.Add(e);
            newWritten.Add(Written(e.Uid, e.Key, it));
            notes.Add($"new in {game}: {item.Name}{(it.Upgrade > 0 ? $" +{it.Upgrade}" : "")}");
            changed = true;
        }

        link.WrittenItems = newWritten;
        var held = newWritten.Select(w => w.Uid).ToHashSet();
        vault.Held = vault.Held.Where(v => !held.Contains(v.Uid) && ch.Item(v.Uid) != null).ToList();
        if (changed) ch.Revision++;
        ch.Validate();
        return new ReadBackReport(ch, SyncKind.Unchanged, notes, [], changed);

        static WrittenItem Written(int uid, string key, InventoryItem it) => new()
        {
            Uid = uid, Key = key, Category = it.Category, Id = it.Id, Upgrade = it.Upgrade, Infusion = it.Infusion, Quantity = 1, InBox = it.InStorage,
        };
    }

    // ================================================================== shared steps

    /// <summary>
    /// Reads a slot's held inventory into the master. With <paramref name="snapshot"/> null (import) every shared item
    /// becomes a new entry. With a snapshot (read-back) the snapshot's entries are matched first: one copy by its exact
    /// record, then by key; a stack by its written (category, id), split back among the entries that shared it. Updates the
    /// game's vault (NativeOnly, Storage), the link's WrittenItems and its soul conversion. Returns, per inventory record,
    /// the uid it became (for the loadout).
    /// </summary>
    Dictionary<InventoryItem, int> AbsorbInventory(LauncherCharacter ch, Game game, GameCharacter c, GameLink link, List<string> notes, List<WrittenItem>? snapshot)
    {
        var uidOf = new Dictionary<InventoryItem, int>(ReferenceEqualityComparer.Instance);
        var vault = ch.Vault(game);
        // The game's own storage box holds the shared Bottomless Box (SharedBox.NativeBox): its records are the master's
        // boxed entries, except the slot's own ones from before (the vault's Storage as last read), which stay the slot's.
        bool nativeBox = SharedBox.NativeBox(game);
        var priorOwn = vault.Storage.Select(CopyOf).ToList();
        vault.NativeOnly = [];
        vault.Storage = [];
        var shared = new List<(InventoryItem It, CatalogItem Item)>();
        var estus = new Dictionary<string, int>(StringComparer.Ordinal);
        var ownLeft = snapshot != null ? link.SlotOwn.Select(x => (x.Category, x.Id)).ToList() : [];
        var ownNow = new List<NativeItem>();
        foreach (var rec in c.Inventory)
        {
            var it = rec;
            var hit = _catalog.Find(game, it);
            if (it.InStorage)
            {
                if (!nativeBox) { vault.Storage.Add(NativeItem.From(it, hit?.Item.Key, "storage box (not migrated)")); continue; }
                if (hit == null || hit.Item.Scope == ItemScope.GameBound)
                { vault.Storage.Add(NativeItem.From(it, hit?.Item.Key, hit == null ? "storage box, no catalog row (kept in the game's box)" : "storage box, game-bound (kept in the game's box)")); continue; }
                int q = hit.Item.Stackable ? it.Quantity : 1;
                int own = TakeOwn(priorOwn, it, hit.Item.Stackable);
                if (own > 0) vault.Storage.Add(NativeItem.From(hit.Item.Stackable ? it with { Quantity = own } : it, hit.Item.Key, "the slot's own storage box item (not the shared character's): kept in the box"));
                if (own >= q) continue;
                if (own > 0) it = it with { Quantity = q - own };
                shared.Add((it, hit.Item));
                continue;
            }
            // The held flask's +N is Estus progress (bones used); its charges are not read yet, so shards only come from games
            // that store them in the flask (none yet). Highest across games wins.
            if (it.Category == ItemCategory.Goods && EstusProgress.FlaskLevel(game, it.Id) is int level)
                ch.Estus = ch.Estus.Max(EstusProgress.From(game, new GameFlask(0, level)));
            if (hit == null) { vault.NativeOnly.Add(NativeItem.From(it, null, "no catalog row")); continue; }
            if (ownLeft.Remove((it.Category, it.Id)))
            {
                var ni = NativeItem.From(it, hit.Item.Key, $"the slot's own {hit.Item.Name}: left in the slot, not the master's");
                vault.NativeOnly.Add(ni);
                ownNow.Add(ni);
                continue;
            }
            if (hit.Item.Scope == ItemScope.GameBound)
            {
                vault.NativeOnly.Add(NativeItem.From(it, hit.Item.Key, $"game-bound ({hit.Item.Subtype})"));
                if (hit.Item.Key is ItemStandard.EstusShard or ItemStandard.EstusBone)
                    estus[hit.Item.Key] = estus.GetValueOrDefault(hit.Item.Key) + it.Quantity * UnitsOf(hit.Item, game, it.Id);
                continue;
            }
            shared.Add((it, hit.Item));
        }
        if (vault.Storage.Count > 0) notes.Add(nativeBox
            ? $"{vault.Storage.Count} item(s) in the {game} storage box are the slot's own, not the shared character's (kept in the box)"
            : $"{vault.Storage.Count} item(s) in the {game} storage box are not migrated (kept in the game)");
        // Estus shards and bones are recorded for information only (the spells thread owns Estus).
        ch.HistoryOf(game).EstusItems = estus.Count > 0 ? estus : null;

        var consumed = new HashSet<InventoryItem>(ReferenceEqualityComparer.Instance);
        var newWritten = new List<WrittenItem>();
        if (snapshot != null)
        {
            // ---- one copy (weapons, armor, rings, spells)
            foreach (var w in snapshot)
            {
                var e = ch.Item(w.Uid);
                if (e == null) continue; // removed from the master since (should not happen on a current slot)
                var item = _catalog[w.Key];
                if (item == null || item.Stackable) continue;
                // A record matches an entry by catalog key, or by the id that was written (a ring tier written as its base ring).
                bool Same((InventoryItem It, CatalogItem Item) s) => s.Item.Key == w.Key ||
                    (s.It.Category == w.Category && ItemCatalog.BaseId(game, s.It.Category, s.It.Id) == ItemCatalog.BaseId(game, w.Category, w.Id));
                // The exact record first, then the same item with another level/infusion (upgraded in game).
                // Where it was written (held or the game's box) first: a copy of the same item elsewhere is another entry's.
                bool Exact((InventoryItem It, CatalogItem Item) s) => !consumed.Contains(s.It) && s.It.Category == w.Category && s.It.Id == w.Id && s.It.Upgrade == w.Upgrade && s.It.Infusion == w.Infusion;
                var exact = shared.FirstOrDefault(s => Exact(s) && s.It.InStorage == w.InBox);
                if (exact.It == null) exact = shared.FirstOrDefault(Exact);
                var any = exact.It != null ? exact : shared.FirstOrDefault(s => !consumed.Contains(s.It) && Same(s) && s.It.InStorage == w.InBox);
                if (any.It == null) any = shared.FirstOrDefault(s => !consumed.Contains(s.It) && Same(s));
                if (any.It == null)
                {
                    notes.Add($"{item.Name} {(w.Upgrade > 0 ? $"+{w.Upgrade} " : "")}is gone from {game} (sold, dropped or used): removed from the master");
                    ch.Inventory.Remove(e);
                    ch.Loadout.Remove(e.Uid);
                    continue;
                }
                consumed.Add(any.It);
                uidOf[any.It] = e.Uid;
                if (any.It.InStorage != w.InBox)
                {
                    // Moved between the bag and the game's own box in game: the shared box follows (it is the same box).
                    e.InBox = any.It.InStorage;
                    e.BoxedUtc = e.InBox ? DateTimeOffset.UtcNow : null;
                    notes.Add(e.InBox ? $"{item.Name} was put in the {game} box: it is in the shared Bottomless Box" : $"{item.Name} was taken out of the {game} box: it is out of the shared Bottomless Box");
                }
                if (exact.It == null && any.Item.Key != w.Key)
                {
                    // Written as a stand-in (base ring) and changed in game: the master now holds the game's item.
                    notes.Add($"{item.Name} (written as {any.Item.Name}) changed in {game}: the master now holds {any.Item.Name} {(any.It.Upgrade > 0 ? $"+{any.It.Upgrade}" : "")}");
                    e.Key = any.Item.Key;
                    e.Native = new NativeState { Game = game, Id = any.It.Id, Level = any.It.Upgrade, Infusion = any.It.Infusion };
                }
                else if (exact.It == null)
                {
                    notes.Add($"{item.Name}: {(w.Infusion != null ? w.Infusion + " " : "")}+{w.Upgrade} -> {(any.It.Infusion != null ? any.It.Infusion + " " : "")}+{any.It.Upgrade} in {game}");
                    e.Native = new NativeState { Game = game, Id = any.It.Id, Level = any.It.Upgrade, Infusion = any.It.Infusion };
                }
                // Unchanged: the entry keeps its native state (it may be native to another game; the round trip stays exact).
                newWritten.Add(new WrittenItem { Uid = e.Uid, Key = e.Key, Category = any.It.Category, Id = any.It.Id, Upgrade = any.It.Upgrade, Infusion = any.It.Infusion, Quantity = 1, InBox = any.It.InStorage });
            }

            // ---- stacks, by the (category, id) written: shares of master entries, plus a soul-value conversion
            var conv = link.Conversion;
            var convLeft = new Dictionary<(ItemCategory, int), int>();
            foreach (var cs in conv?.Items ?? []) convLeft[(cs.Category, cs.Id)] = convLeft.GetValueOrDefault((cs.Category, cs.Id)) + cs.Quantity;
            bool convUsed = false;
            // One group per (item, held or the game's box): a stack split between the bag and the box is two groups.
            var groups = snapshot.Where(w => _catalog[w.Key]?.Stackable == true && ch.Item(w.Uid) != null)
                .GroupBy(w => (w.Category, w.Id, w.InBox)).Select(g => g.Key).Union(convLeft.Keys.Select(k => (k.Item1, k.Item2, false))).ToList();
            foreach (var key in groups)
            {
                var ck = (key.Item1, key.Item2);
                bool boxGroup = key.Item3;
                var recs = shared.Where(s => !consumed.Contains(s.It) && s.Item.Stackable && s.It.Category == key.Item1 && s.It.Id == key.Item2 && s.It.InStorage == boxGroup).ToList();
                int found = recs.Sum(s => s.It.Quantity);
                // Shares: entries read from this game first, then the others; the conversion is reduced last.
                var mine = snapshot.Where(w => (w.Category, w.Id) == ck && w.InBox == boxGroup && _catalog[w.Key]?.Stackable == true && ch.Item(w.Uid) != null)
                    .OrderBy(w => ch.Item(w.Uid)!.Native.Game == game ? 0 : 1).ToList();
                int conversionQty = boxGroup ? 0 : convLeft.GetValueOrDefault(ck);
                int expected = mine.Sum(w => w.Quantity) + conversionQty;
                foreach (var s in recs) { consumed.Add(s.It); if (mine.Count > 0) uidOf[s.It] = mine[0].Uid; }
                int deficit = Math.Max(0, expected - found), excess = Math.Max(0, found - expected);
                foreach (var w in mine)
                {
                    var e = ch.Item(w.Uid)!;
                    var item = _catalog[w.Key]!;
                    int cut = Math.Min(deficit, w.Quantity);
                    deficit -= cut;
                    int add = 0;
                    if (excess > 0 && (e.Native.Game == game || w == mine[^1] || mine.All(x => ch.Item(x.Uid)!.Native.Game != game))) { add = excess; excess = 0; }
                    int keep = w.Quantity - cut + add;
                    int total = keep * w.Units + w.HeldBack;
                    if (cut == 0 && add == 0 && total == e.Quantity)
                    {
                        newWritten.Add(new WrittenItem { Uid = e.Uid, Key = e.Key, Category = w.Category, Id = w.Id, Quantity = w.Quantity, Units = w.Units, HeldBack = w.HeldBack, InBox = w.InBox });
                        continue;   // untouched: the entry keeps its origin, so it goes home without the stack limit
                    }
                    notes.Add($"{item.Name}: x{e.Quantity} -> x{total}{(w.HeldBack > 0 ? $" (incl. {w.HeldBack} held back)" : "")}");
                    if (total <= 0) { ch.Inventory.Remove(e); ch.Loadout.Remove(e.Uid); continue; }
                    e.Quantity = total;
                    // Changed here: the stack is now native to this game.
                    e.Native = new NativeState { Game = game, Id = w.Id };
                    if (keep > 0) newWritten.Add(new WrittenItem { Uid = e.Uid, Key = e.Key, Category = w.Category, Id = w.Id, Quantity = keep, Units = w.Units, HeldBack = w.HeldBack, InBox = w.InBox });
                }
                if (conversionQty > 0)
                {
                    int cut = Math.Min(deficit, conversionQty);
                    deficit -= cut;
                    if (cut > 0) { convUsed = true; convLeft[ck] = conversionQty - cut; }
                }
                if (excess > 0)
                {
                    // More than written and no entry to give it to (only the conversion wrote this id): a new stack.
                    var s0 = recs[0];
                    var e = AddStack(ch, game, s0.Item, s0.It.Id, excess * UnitsOf(s0.Item, game, s0.It.Id), boxGroup);
                    uidOf[s0.It] = e.Uid;
                    notes.Add(boxGroup ? $"{s0.Item.Name} x{excess} put in the {game} box: in the shared Bottomless Box" : $"new in {game}: {s0.Item.Name} x{excess}");
                    newWritten.Add(new WrittenItem { Uid = e.Uid, Key = e.Key, Category = key.Item1, Id = key.Item2, Quantity = excess, Units = UnitsOf(s0.Item, game, s0.It.Id), InBox = boxGroup });
                }
            }

            if (conv != null)
            {
                if (convUsed || c.Souls < conv.SoulsAdded)
                {
                    // The player used the converted soul items (or the souls added): the conversion is settled. The originals
                    // leave the master; what is left of the converted items is the master's, native to this game.
                    foreach (var uid in conv.SourceUids)
                        if (ch.Item(uid) is { } src) { ch.Inventory.Remove(src); ch.Loadout.Remove(uid); }
                    foreach (var ((cat, id), left) in convLeft)
                    {
                        if (left <= 0) continue;
                        var item = _catalog.Find(game, cat, id)?.Item;
                        if (item == null) continue;
                        var e = AddStack(ch, game, item, id, left);
                        var w = newWritten.FirstOrDefault(x => x.Uid == e.Uid);
                        if (w != null) w.Quantity += left;
                        else newWritten.Add(new WrittenItem { Uid = e.Uid, Key = e.Key, Category = cat, Id = id, Quantity = left });
                    }
                    notes.Add($"soul-value conversion settled in {game}: the {conv.SourceUids.Count} original soul item stack(s) were used here as {game} soul items; the master keeps what is left ({string.Join(", ", convLeft.Where(x => x.Value > 0).Select(x => $"{x.Key.Item2} x{x.Value}"))}) and the souls held");
                    link.Conversion = null;
                }
            }
        }

        // Everything not matched is new to the master.
        foreach (var (it, item) in shared)
        {
            if (consumed.Contains(it)) continue;
            consumed.Add(it);
            if (item.Stackable)
            {
                int units = UnitsOf(item, game, it.Id);
                // One stack per key and native item: an entry of the same item from this game's same row takes it.
                // One stack per key, native item and place (the bag or the shared box): an entry of the same item from this
                // game's same row takes it.
                var stack = ch.Inventory.FirstOrDefault(x => x.InBox == it.InStorage && x.Key == item.Key && x.Native.Game == game && x.Native.Id == it.Id);
                if (stack != null)
                {
                    stack.Quantity += it.Quantity * units;
                    uidOf[it] = stack.Uid;
                    if (snapshot != null) notes.Add($"{item.Name} x{it.Quantity} found in {game}{(it.InStorage ? "'s box" : "")}: added to the master's {(it.InStorage ? "boxed " : "")}stack");
                    var w = newWritten.FirstOrDefault(x => x.Uid == stack.Uid);
                    if (w != null) w.Quantity += it.Quantity;
                    else newWritten.Add(new WrittenItem { Uid = stack.Uid, Key = stack.Key, Category = it.Category, Id = it.Id, Quantity = it.Quantity, Units = units, HeldBack = Math.Max(0, stack.Quantity - it.Quantity * units), InBox = it.InStorage });
                    continue;
                }
                var ns = AddStack(ch, game, item, it.Id, it.Quantity * units, it.InStorage);
                uidOf[it] = ns.Uid;
                if (snapshot != null) notes.Add(it.InStorage ? $"{item.Name} x{it.Quantity} in the {game} box: in the shared Bottomless Box" : $"new in {game}: {item.Name} x{it.Quantity}");
                newWritten.Add(new WrittenItem { Uid = ns.Uid, Key = ns.Key, Category = it.Category, Id = it.Id, Quantity = it.Quantity, Units = units, InBox = it.InStorage });
                continue;
            }
            var e = new LauncherItem
            {
                Uid = ch.NextUid++,
                Key = item.Key,
                Quantity = 1,
                Native = new NativeState { Game = game, Id = it.Id, Level = it.Upgrade, Infusion = it.Infusion },
                InBox = it.InStorage,
                BoxedUtc = it.InStorage ? DateTimeOffset.UtcNow : null,
            };
            ch.Inventory.Add(e);
            uidOf[it] = e.Uid;
            if (snapshot != null) notes.Add(it.InStorage ? $"{item.Name}{(it.Upgrade > 0 ? $" +{it.Upgrade}" : "")} in the {game} box: in the shared Bottomless Box" : $"new in {game}: {item.Name}{(it.Upgrade > 0 ? $" +{it.Upgrade}" : "")}");
            if (it.Quantity > 1) notes.Add($"{item.Name}: a non-stackable record holds quantity {it.Quantity}; read as one copy");
            newWritten.Add(new WrittenItem { Uid = e.Uid, Key = e.Key, Category = it.Category, Id = it.Id, Upgrade = it.Upgrade, Infusion = it.Infusion, Quantity = 1, InBox = it.InStorage });
        }

        // The slot now holds exactly these canonical entries (and the unsettled conversion's soul items).
        link.WrittenItems = newWritten;
        link.SlotOwn = ownNow;
        // Vaulted canonical entries for this game are the ones the slot does not hold.
        var held = link.WrittenItems.Select(w => w.Uid).ToHashSet();
        vault.Held = vault.Held.Where(v => !held.Contains(v.Uid) && ch.Item(v.Uid) != null).ToList();
        return uidOf;
    }

    /// <summary>Standard units of one <paramref name="id"/> item in <paramref name="game"/> (1 unless the standard says otherwise).</summary>
    static int UnitsOf(CatalogItem item, Game game, int id) => item.Standard?.Native(game, id)?.Units ?? 1;

    /// <summary>Adds <paramref name="units"/> to the master's stack of (key, game, id), creating it when needed.</summary>
    static LauncherItem AddStack(LauncherCharacter ch, Game game, CatalogItem item, int id, int units, bool inBox = false)
    {
        var e = ch.Inventory.FirstOrDefault(x => x.InBox == inBox && x.Key == item.Key && x.Native.Game == game && x.Native.Id == id);
        if (e != null) { e.Quantity += units; return e; }
        e = new LauncherItem { Uid = ch.NextUid++, Key = item.Key, Quantity = units, Native = new NativeState { Game = game, Id = id }, InBox = inBox, BoxedUtc = inBox ? DateTimeOffset.UtcNow : null };
        ch.Inventory.Add(e);
        return e;
    }

    /// <summary>The canonical loadout from a slot's equipment. With <paramref name="keepOtherGames"/> (read-back), a slot the
    /// game does not have (DSR has 2 hand and 2 ring slots) keeps the master's previous choice, and so does a slot the game
    /// shows empty while the master's item for it is not in this game at all (vaulted here): the plan had to leave that
    /// slot empty, so the empty slot is no choice of the player's, and the item is equipped again when it returns.</summary>
    LauncherLoadout LoadoutFrom(Game game, GameCharacter c, Dictionary<InventoryItem, int> uidOf, GameLink link, LauncherCharacter ch, bool keepOtherGames = false)
    {
        var old = ch.Loadout;
        var lo = new LauncherLoadout();
        link.NativeEquipped = new Dictionary<string, int>();
        if (c.Equipped is not { } eq) return keepOtherGames ? old : lo;
        var taken = new HashSet<InventoryItem>(ReferenceEqualityComparer.Instance);
        int? Uid(string slot, int? id, ItemCategory kind)
        {
            if (id is not int v) return null;
            var inv = c.Inventory.FirstOrDefault(i => !i.InStorage && i.Id == v && SameKind(kind, i.Category) && !taken.Contains(i));
            if (inv == null) return null;
            taken.Add(inv);
            if (uidOf.TryGetValue(inv, out int u)) return u;
            link.NativeEquipped[slot] = v;   // game-bound / unknown equipped item: remembered for this game only
            return null;
        }
        var (hands, rings) = SlotCounts(game);
        // Uids the slot holds now (uidOf is complete for the slot's shared records).
        var here = uidOf.Values.ToHashSet();
        // Read-back: an empty slot keeps the master's item when that item is not in this game (it was vaulted here).
        int? Keep(int? now, int? before) => now == null && keepOtherGames && before is int b && !here.Contains(b) ? b : now;
        for (int i = 0; i < 3; i++)
        {
            lo.RightHand[i] = i < hands && i < eq.RightHand.Length ? Keep(Uid($"R{i + 1}", eq.RightHand[i], ItemCategory.Weapon), old.RightHand.ElementAtOrDefault(i)) : keepOtherGames ? old.RightHand.ElementAtOrDefault(i) : null;
            lo.LeftHand[i] = i < hands && i < eq.LeftHand.Length ? Keep(Uid($"L{i + 1}", eq.LeftHand[i], ItemCategory.Weapon), old.LeftHand.ElementAtOrDefault(i)) : keepOtherGames ? old.LeftHand.ElementAtOrDefault(i) : null;
        }
        lo.Head = Keep(Uid("Head", eq.Head, ItemCategory.Armor), old.Head);
        lo.Chest = Keep(Uid("Chest", eq.Chest, ItemCategory.Armor), old.Chest);
        lo.Hands = Keep(Uid("Hands", eq.Hands, ItemCategory.Armor), old.Hands);
        lo.Legs = Keep(Uid("Legs", eq.Legs, ItemCategory.Armor), old.Legs);
        for (int i = 0; i < 4; i++)
            lo.Rings[i] = i < rings && i < eq.Rings.Length ? Keep(Uid($"Ring {i + 1}", eq.Rings[i], ItemCategory.Ring), old.Rings.ElementAtOrDefault(i)) : keepOtherGames ? old.Rings.ElementAtOrDefault(i) : null;
        lo.Spells = eq.Spells.Select(s => s is int v ? Uid("Spell", v, ItemCategory.Spell) : null).ToArray();
        // A uid kept from the old loadout may have left the inventory or be equipped twice now.
        var live = ch.Inventory.Select(i => i.Uid).ToHashSet();
        var seen = new HashSet<int>();
        for (int i = 0; i < 3; i++)
        {
            if (lo.RightHand[i] is int r && (!live.Contains(r) || !seen.Add(r))) lo.RightHand[i] = null;
            if (lo.LeftHand[i] is int l && (!live.Contains(l) || !seen.Add(l))) lo.LeftHand[i] = null;
        }
        for (int i = 0; i < 4; i++) if (lo.Rings[i] is int g && (!live.Contains(g) || !seen.Add(g))) lo.Rings[i] = null;
        if (lo.Head is int h && (!live.Contains(h) || !seen.Add(h))) lo.Head = null;
        if (lo.Chest is int c2 && (!live.Contains(c2) || !seen.Add(c2))) lo.Chest = null;
        if (lo.Hands is int h2 && (!live.Contains(h2) || !seen.Add(h2))) lo.Hands = null;
        if (lo.Legs is int l2 && (!live.Contains(l2) || !seen.Add(l2))) lo.Legs = null;
        return lo;
    }

    static void RecordHistory(LauncherCharacter ch, Game game, GameCharacter c, List<string> notes)
    {
        var h = ch.HistoryOf(game);
        h.Slot = c.Slot;
        h.SlotName = c.Name;
        h.SoulLevel = c.SoulLevel;
        h.Deaths = c.Deaths;
        h.PlayTimeSeconds = c.PlayTimeSeconds;
        h.NewGamePlus = c.NewGamePlus;
        h.SoulMemory = c.SoulMemory;
        // Boss defeats only accumulate: a flag the reader cannot see now is not a boss coming back to life.
        foreach (var b in c.BossesDefeated) if (!h.BossesDefeated.Contains(b)) h.BossesDefeated.Add(b);
        foreach (var b in c.BonfiresLit) if (!h.BonfiresLit.Contains(b)) h.BonfiresLit.Add(b);
        h.LastSyncNotes = notes.ToList();
        h.LastReadUtc = DateTimeOffset.UtcNow;
    }
}

/// <summary>Reads what a <see cref="GameCharacter"/> lacks but migration needs: the slot's starting class. Read-only.</summary>
public static class MigrationSaves
{
    /// <summary>DS2 class byte ids (same table as the dsc CLI, ShowReport.Ds2ClassIds: Michael's SaveDev and sl2-analyzer).</summary>
    static readonly Dictionary<int, string> Ds2ClassIds = new()
    {
        [1] = "Warrior", [2] = "Knight", [4] = "Bandit", [6] = "Cleric", [7] = "Sorcerer", [8] = "Explorer", [9] = "Swordsman", [10] = "Deprived",
    };

    /// <summary>The starting class of a slot (DSR class byte, DS2 class byte +0x404, DS3 USER_DATA010 class byte), or null.</summary>
    public static string? StartingClass(Game game, string savePath, int slot)
    {
        switch (game)
        {
            case Game.Dsr:
                return new DsrSaveReader().ReadDetails(DsrSaveFile.Open(savePath), slot)?.ClassName;
            case Game.Ds2:
            {
                var ch = Ds2SaveFile.Open(savePath).Character(slot);
                if (ch == null || ch.Length <= Ds2SaveLayout.StartingClass) return null;
                return Ds2ClassIds.GetValueOrDefault(ch[Ds2SaveLayout.StartingClass]);
            }
            case Game.Ds3:
            {
                var sd = Ds3SaveFile.Open(savePath).SummaryData;
                if (sd == null || sd.Length < Ds3Summary.EntryBase + Ds3Summary.EntryStride * Ds3SaveFile.SlotCount) return null;
                int id = new Ds3Summary(sd).StartingClass(slot);
                return id < Ds3Summary.ClassNames.Count ? Ds3Summary.ClassNames[id] : null;
            }
        }
        return null;
    }

    /// <summary>Reads every character of a save with the game's reader (read-only).</summary>
    public static IReadOnlyList<GameCharacter> Read(Game game, string savePath) => game switch
    {
        Game.Dsr => new DsrSaveReader().Read(savePath),
        Game.Ds2 => new Ds2SaveReader().Read(savePath),
        Game.Ds3 => new Ds3SaveReader().Read(savePath),
        _ => throw new ArgumentOutOfRangeException(nameof(game)),
    };
}

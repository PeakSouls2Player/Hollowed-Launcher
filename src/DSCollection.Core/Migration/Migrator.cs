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

    /// <summary>
    /// Stack limit of the held inventory (INFERRED from the wikis, not checked in game): DSR ammo 999, every other stack 99.
    /// The rest of a bigger canonical stack stays on the master (held back), never lost.
    /// </summary>
    public static int StackLimit(Game game, CatalogItem item) => game == Game.Dsr && item.Category == CatalogCategory.Ammo ? 999 : 99;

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
            var diff = UnsyncedChanges(target, oldLink, existingTarget);
            if (diff.Count > 0)
                problems.Add($"{target} slot {targetSlot} changed since the launcher last wrote or read it ({string.Join("; ", diff.Take(5))}{(diff.Count > 5 ? $"; {diff.Count - 5} more" : "")}): read it back first (Migrator.ReadBack), or set DiscardUnsyncedTargetChanges");
        }
        if (oldLink != null && sameSlot && oldLink.AtRevision != ch.Revision)
            notes.Add($"{target} slot {targetSlot} was last synced at revision {oldLink.AtRevision}; the master is at {ch.Revision} (changed in another game since): this write brings it up to date");

        // ---- items
        List<PlannedItem>? items = null;
        PlannedLoadout? equipped = null;
        var written = new Dictionary<int, int>();
        var writtenItems = new List<WrittenItem>();
        var vaulted = new List<VaultEntry>();
        var kept = new List<PlannedItem>();
        var displaced = new List<NativeItem>();
        var keptNative = new List<NativeItem>();
        var storage = new List<NativeItem>();
        var nativeEquipped = new Dictionary<string, int>();

        if (existingTarget != null)
        {
            items = [];
            // 1. Keep every game-bound / unknown item of the slot exactly (keys, Estus, Darksign, covenants, gestures...).
            var keptIndexOfInventory = new Dictionary<InventoryItem, int>(ReferenceEqualityComparer.Instance);
            // What the launcher put in this slot last time (a linked slot): those records are the master's own items.
            var known = new Dictionary<string, int>();
            if (sameSlot && oldLink!.ItemsTracked)
                foreach (var w in oldLink.WrittenItems)
                {
                    bool st = _catalog[w.Key]?.Stackable == true;
                    string k = Sig(w.Category, w.Id, w.Upgrade, w.Infusion, st);
                    known[k] = known.GetValueOrDefault(k) + (st ? w.Quantity : 1);
                }
            foreach (var it in existingTarget.Inventory)
            {
                if (it.InStorage) { storage.Add(NativeItem.From(it, _catalog.Find(target, it)?.Item.Key, "storage box (left alone)")); continue; }
                var hit = _catalog.Find(target, it);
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

            // 2. The master's canonical items.
            foreach (var e in ch.Inventory)
            {
                var item = _catalog[e.Key];
                if (item == null) { vaulted.Add(new VaultEntry { Uid = e.Uid, Key = e.Key, Reason = "catalog key not found (catalog changed?)" }); lossy.Add(new("vault", e.Key, "not in the item catalog; kept on the master")); continue; }
                var r = Resolve(e, item, target, options, lossy, check);
                if (r == null)
                {
                    string reason = VaultReason(item, target, options);
                    var conv = _catalog.ConversionFor(item.Key, target);
                    if (conv != null) reason += $"; Michael's closest item in {target}: {conv.ToKey} ({conv.Why}), not applied";
                    vaulted.Add(new VaultEntry { Uid = e.Uid, Key = e.Key, Reason = reason });
                    lossy.Add(new("vault", e.Key, $"{item.Name}: {reason}; kept on the master in the {target} vault"));
                    continue;
                }
                var (id, level, infusion) = r.Value;
                int qty = e.Quantity, heldBack = 0;
                if (item.Stackable && e.Native.Game != target)   // a stack read from this game already fits this game
                {
                    int limit = StackLimit(target, item);
                    if (qty > limit)
                    {
                        heldBack = qty - limit;
                        qty = limit;
                        lossy.Add(new("stack", e.Key, $"{item.Name} x{e.Quantity}: {target} holds at most {limit} (inferred limit); {heldBack} stay on the master"));
                        check.Add($"{item.Name}: stack limit {limit} in {target} is inferred from wikis");
                    }
                }
                written[e.Uid] = items.Count;
                var cat = item.ModelCategory;
                items.Add(new PlannedItem(cat, id, qty, level, infusion, item.Key));
                writtenItems.Add(new WrittenItem { Uid = e.Uid, Key = e.Key, Category = cat, Id = id, Upgrade = level, Infusion = infusion, Quantity = qty, HeldBack = heldBack });
            }

            // 3. Equipment.
            equipped = PlanLoadout(ch, target, existingTarget, items, written, keptIndexOfInventory, lossy, nativeEquipped);
            // WritePlan has no spell slots: the slot's own attunement is left to the writer. Spells attuned in another game
            // (or vaulted here) cannot be attuned by the plan.
            var foreign = ch.Loadout.Spells.Where(u => u is int x && (!written.ContainsKey(x) || ch.Item(x)?.Native.Game != target)).ToList();
            if (foreign.Count > 0)
                lossy.Add(new("attunement", null, $"{foreign.Count} attuned spell(s) are not attuned in {target} (WritePlan has no spell slots); attune them in game"));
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
            Souls = ch.Souls,
            Items = items,
            Equipped = equipped,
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
            Committed = committed,
        };
        return (plan, report);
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

    /// <summary>The target id, level and infusion of a canonical entry, or null when it goes to the vault.</summary>
    (int Id, int Level, string? Infusion)? Resolve(LauncherItem e, CatalogItem item, Game target, MigrationOptions o, List<LossyStep> lossy, List<string> check)
    {
        var n = e.Native;
        // Origin rule: back in the game it was read from, an item is written exactly as that game stored it.
        if (n.Game == target) return (n.Id, n.Level, n.Infusion);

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
            if (n.Level > 0 || n.Infusion != null)
                lossy.Add(new("upgrade", item.Key, $"{item.Name} {Describe(n)} ({from}): written +0 without infusion as {ModName(mod)} row {baseId}; the mod's upgrade/infusion encoding is unverified (the master keeps {Describe(n)})"));
            check.Add($"{item.Name}: {ModName(mod)} weapon row {baseId} (load {target} with the mod)");
            return (baseId, 0, null);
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
                else if (!written.TryGetValue(u, out int idx)) lossy.Add(new("equipment", e.Key, $"{name}: {item.Name} is in the {target} vault; slot left empty"));
                else if (!fits(item)) lossy.Add(new("equipment", e.Key, $"{name}: {item.Name} does not fit this slot; slot left empty"));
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
    List<string> UnsyncedChanges(Game game, GameLink link, GameCharacter now)
    {
        var diff = new List<string>();
        if (link.WrittenStats is { } ws)
        {
            var read = StatTranslator.StatsOf(now);
            if (!read.SequenceEqual(ws)) diff.Add($"stats [{string.Join(" ", ws)}] -> [{string.Join(" ", read)}]");
        }
        var expected = link.WrittenItems.GroupBy(w => Sig(w.Category, w.Id, w.Upgrade, w.Infusion, _catalog[w.Key]?.Stackable == true))
            .ToDictionary(g => g.Key, g => g.Sum(w => w.Quantity));
        var actual = new Dictionary<string, int>();
        foreach (var it in now.Inventory.Where(i => !i.InStorage))
        {
            var hit = _catalog.Find(game, it);
            if (hit == null || hit.Item.Scope == ItemScope.GameBound) continue;
            string s = Sig(it.Category, it.Id, it.Upgrade, it.Infusion, hit.Item.Stackable);
            actual[s] = actual.GetValueOrDefault(s) + (hit.Item.Stackable ? it.Quantity : 1);
        }
        foreach (var k in expected.Keys.Union(actual.Keys).OrderBy(k => k, StringComparer.Ordinal))
        {
            int a = expected.GetValueOrDefault(k), b = actual.GetValueOrDefault(k);
            if (a != b) diff.Add($"{k} x{a} -> x{b}");
        }
        return diff;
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

        if (ch.Souls != afterPlay.Souls) { changed = true; notes.Add($"souls {ch.Souls} -> {afterPlay.Souls}"); }
        ch.Souls = afterPlay.Souls;

        // ---- items
        if (link.ItemsTracked)
        {
            int before = ch.Inventory.Count;
            var beforeSig = string.Join("|", ch.Inventory.Select(i => $"{i.Uid}:{i.Key}:{i.Quantity}:{i.Native.Game}:{i.Native.Id}:{i.Native.Level}:{i.Native.Infusion}"));
            var uidOf = AbsorbInventory(ch, game, afterPlay, link, notes, snapshot: link.WrittenItems);
            ch.Loadout = LoadoutFrom(game, afterPlay, uidOf, link, ch, keepOtherGames: true);
            var afterSig = string.Join("|", ch.Inventory.Select(i => $"{i.Uid}:{i.Key}:{i.Quantity}:{i.Native.Game}:{i.Native.Id}:{i.Native.Level}:{i.Native.Infusion}"));
            if (beforeSig != afterSig) changed = true;
        }
        else notes.Add($"{game} slot items were not written by the launcher (no existing character at plan time); items not read back");

        RecordHistory(ch, game, afterPlay, notes);
        if (changed) ch.Revision++;
        link.AtRevision = ch.Revision;
        link.LastSyncUtc = DateTimeOffset.UtcNow;
        ch.Validate();
        return new ReadBackReport(ch, sync.Kind, notes, problems, changed);
    }

    // ================================================================== shared steps

    /// <summary>
    /// Reads a slot's held inventory into the master. With <paramref name="snapshot"/> null (import) every shared item
    /// becomes a new entry. With a snapshot (read-back) the snapshot's entries are matched first. Updates the game's vault
    /// (NativeOnly, Storage) and the link's WrittenItems. Returns, per inventory record, the uid it became (for the loadout).
    /// </summary>
    Dictionary<InventoryItem, int> AbsorbInventory(LauncherCharacter ch, Game game, GameCharacter c, GameLink link, List<string> notes, List<WrittenItem>? snapshot)
    {
        var uidOf = new Dictionary<InventoryItem, int>(ReferenceEqualityComparer.Instance);
        var vault = ch.Vault(game);
        vault.NativeOnly = [];
        vault.Storage = [];
        var shared = new List<(InventoryItem It, CatalogItem Item)>();
        foreach (var it in c.Inventory)
        {
            var hit = _catalog.Find(game, it);
            if (it.InStorage) { vault.Storage.Add(NativeItem.From(it, hit?.Item.Key, "storage box (not migrated)")); continue; }
            if (hit == null) { vault.NativeOnly.Add(NativeItem.From(it, null, "no catalog row")); continue; }
            if (hit.Item.Scope == ItemScope.GameBound) { vault.NativeOnly.Add(NativeItem.From(it, hit.Item.Key, $"game-bound ({hit.Item.Subtype})")); continue; }
            shared.Add((it, hit.Item));
        }
        if (vault.Storage.Count > 0) notes.Add($"{vault.Storage.Count} item(s) in the {game} storage box are not migrated (kept in the game)");

        var consumed = new HashSet<InventoryItem>(ReferenceEqualityComparer.Instance);
        if (snapshot != null)
        {
            foreach (var w in snapshot)
            {
                var e = ch.Item(w.Uid);
                if (e == null) continue; // removed from the master since (should not happen on a current slot)
                var item = _catalog[w.Key];
                if (item == null) continue;
                // A record matches an entry by catalog key, or by the id that was written (a ring tier written as its base ring).
                bool Same((InventoryItem It, CatalogItem Item) s) => s.Item.Key == w.Key ||
                    (s.It.Category == w.Category && ItemCatalog.BaseId(game, s.It.Category, s.It.Id) == ItemCatalog.BaseId(game, w.Category, w.Id));
                if (item.Stackable)
                {
                    var stacks = shared.Where(s => Same(s) && !consumed.Contains(s.It)).ToList();
                    int found = stacks.Sum(s => s.It.Quantity);
                    foreach (var s in stacks) { consumed.Add(s.It); uidOf[s.It] = e.Uid; }
                    int total = found + w.HeldBack;
                    if (total != e.Quantity) notes.Add($"{item.Name}: x{e.Quantity} -> x{total}{(w.HeldBack > 0 ? $" (incl. {w.HeldBack} held back)" : "")}");
                    if (total <= 0) { ch.Inventory.Remove(e); ch.Loadout.Remove(e.Uid); continue; }
                    e.Quantity = total;
                    // The stack becomes native to this game only when it changed here (another record id, or a quantity
                    // other than written): an untouched stack keeps its origin, so it goes home without the stack limit.
                    if (stacks.Count > 0 && (stacks[0].It.Id != w.Id || (found != w.Quantity && e.Native.Game != game)))
                        e.Native = new NativeState { Game = game, Id = stacks[0].It.Id };
                    continue;
                }
                // One copy: the exact record first, then the same item with another level/infusion (upgraded in game).
                var exact = shared.FirstOrDefault(s => !consumed.Contains(s.It) && s.It.Category == w.Category && s.It.Id == w.Id && s.It.Upgrade == w.Upgrade && s.It.Infusion == w.Infusion);
                var any = exact.It != null ? exact : shared.FirstOrDefault(s => !consumed.Contains(s.It) && Same(s));
                if (any.It == null)
                {
                    notes.Add($"{item.Name} {(w.Upgrade > 0 ? $"+{w.Upgrade} " : "")}is gone from {game} (sold, dropped or used): removed from the master");
                    ch.Inventory.Remove(e);
                    ch.Loadout.Remove(e.Uid);
                    continue;
                }
                consumed.Add(any.It);
                uidOf[any.It] = e.Uid;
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
            }
        }

        // Everything not matched is new to the master.
        foreach (var (it, item) in shared)
        {
            if (consumed.Contains(it)) continue;
            if (item.Stackable)
            {
                var stack = ch.Inventory.FirstOrDefault(x => x.Key == item.Key);
                if (stack != null && snapshot == null) { stack.Quantity += it.Quantity; uidOf[it] = stack.Uid; continue; }
                if (stack != null)
                {
                    // A stack the master holds but did not write here (vaulted for this game, e.g. none of it fit): add to it.
                    stack.Quantity += it.Quantity;
                    uidOf[it] = stack.Uid;
                    notes.Add($"{item.Name} x{it.Quantity} found in {game}: added to the master's stack");
                    continue;
                }
            }
            var e = new LauncherItem
            {
                Uid = ch.NextUid++,
                Key = item.Key,
                Quantity = item.Stackable ? it.Quantity : 1,
                Native = new NativeState { Game = game, Id = it.Id, Level = it.Upgrade, Infusion = it.Infusion },
            };
            ch.Inventory.Add(e);
            uidOf[it] = e.Uid;
            if (snapshot != null) notes.Add($"new in {game}: {item.Name}{(it.Upgrade > 0 ? $" +{it.Upgrade}" : "")}{(item.Stackable ? $" x{it.Quantity}" : "")}");
            if (!item.Stackable && it.Quantity > 1) notes.Add($"{item.Name}: a non-stackable record holds quantity {it.Quantity}; read as one copy");
        }

        // The slot now holds exactly these canonical entries.
        link.WrittenItems = [];
        foreach (var grp in uidOf.GroupBy(kv => kv.Value))
        {
            var e = ch.Item(grp.Key)!;
            var first = grp.First().Key;
            var item = _catalog[e.Key]!;
            int qty = item.Stackable ? grp.Sum(kv => kv.Key.Quantity) : 1;
            int heldBack = item.Stackable ? Math.Max(0, e.Quantity - qty) : 0;
            link.WrittenItems.Add(new WrittenItem { Uid = e.Uid, Key = e.Key, Category = first.Category, Id = first.Id, Upgrade = first.Upgrade, Infusion = first.Infusion, Quantity = qty, HeldBack = heldBack });
        }
        // Vaulted canonical entries for this game are the ones the slot does not hold.
        var held = link.WrittenItems.Select(w => w.Uid).ToHashSet();
        vault.Held = vault.Held.Where(v => !held.Contains(v.Uid) && ch.Item(v.Uid) != null).ToList();
        return uidOf;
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

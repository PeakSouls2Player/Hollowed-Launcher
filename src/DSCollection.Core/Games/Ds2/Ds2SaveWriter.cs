using System.Text;
using System.Text.Json;
using DSCollection.Core.Common;
using DSCollection.Core.Migration;
using DSCollection.Core.Model;
using DSCollection.Core.Stats;
using L = DSCollection.Core.Games.Ds2.Ds2SaveLayout;

namespace DSCollection.Core.Games.Ds2;

/// <summary>Settings for <see cref="Ds2SaveWriter"/>. The defaults are what <c>new Ds2SaveWriter()</c> uses.</summary>
public sealed record Ds2WriterOptions
{
    /// <summary>
    /// Accept ids that the DS2S row names do not name when they are rows of the Collection's DS2 pack: GearPort's ports
    /// (<see cref="Ds2SaveWriter.IsModRange"/>). Such items exist in game only with the pack. Default true (Michael: his mods
    /// are required). Echoes of Lordran's ranges are not accepted since 2026-11-03 (the Collection's DS2 ships none of it).
    /// </summary>
    public bool AllowModIds { get; init; } = true;

    /// <summary>
    /// The item types of the Collection's DS2 pack (id -> ItemTypeParam.itemCateType, <see cref="Ds2ItemTypes"/>). When set,
    /// no record whose id it does not list is written (a new one is not added, one the slot held leaves it: both are reported
    /// in the warnings and listed in <see cref="WriteResult"/> warnings as "not in this game"), every kept record goes to the
    /// list its type says, and the written slot is checked against it. Default: data/ref/ds2-item-types.tsv; null = no guard.
    /// </summary>
    public IReadOnlyDictionary<int, byte>? ItemTypes { get; init; } = Ds2ItemTypes.Table;

    /// <summary>
    /// Durability (f32 at record +8) for a NEW weapon, armor piece or ring whose id no occupied slot of the input file holds
    /// (when one does, the highest durability stored for that id is used). The save does not hold maximum durabilities and
    /// no param file is available here, so this is a placeholder; resting at a bonfire restores durability
    /// (darksouls2.wiki.gg/wiki/Durability). Null = refuse such items instead.
    /// </summary>
    public float? NewItemDurability { get; init; } = 30f;

    /// <summary>Full durability by ItemParam id; takes precedence over values in the file and <see cref="NewItemDurability"/>.
    /// Null with <see cref="UseDefaultParamTables"/> = <see cref="Ds2ParamTables.Default"/> (the Collection's DS2 pack).</summary>
    public IReadOnlyDictionary<int, float>? Durability { get; init; }

    /// <summary>When <see cref="Durability"/> is null, use <see cref="Ds2ParamTables.Default"/> (run 22, 2026-11-15). False keeps
    /// the old behaviour (the file's values, else <see cref="NewItemDurability"/>).</summary>
    public bool UseDefaultParamTables { get; init; } = true;

    /// <summary>Main-list items DS2's bag holds: 1,788 in the vanilla game, 3,836 with the Collection's invcap loader. A save over
    /// the limit makes every pickup fail. Less than the layout's room (<see cref="Ds2SaveLayout.InventoryCapacity"/>).</summary>
    public const int VanillaMainListCapacity = 1788, CollectionMainListCapacity = 3836;

    /// <summary>The most main-list records a write may leave; more are refused. Default the vanilla bag
    /// (<see cref="VanillaMainListCapacity"/>); Collection writes pass <see cref="CollectionMainListCapacity"/>.</summary>
    public int MainListCapacity { get; init; } = VanillaMainListCapacity;

    /// <summary>When a written file fails a check, keep it as &lt;output&gt;.rejected for inspection (never at the output path).</summary>
    public bool KeepRejectedOutput { get; init; } = true;
}

/// <summary>
/// Writes a <see cref="WritePlan"/> into one character slot (1-10, the Data List slot, as <see cref="Ds2SaveReader"/> numbers
/// them) of a Dark Souls II: Scholar of the First Sin save, as a NEW file. The input is opened read-only and never written.
/// Only the entries that change are re-encrypted (same length, the entry's own IV, a new MD5); every other byte of the file
/// is copied. The output is re-read with <see cref="Ds2SaveReader"/> and checked field by field before it is kept.
/// What is written where, the checks and the refusals: docs/research/write-ds2.md.
/// </summary>
public sealed class Ds2SaveWriter : ISaveWriter
{
    readonly Ds2ItemNames _names;
    readonly Ds2WriterOptions _opt;

    public Ds2SaveWriter(Ds2ItemNames? names = null, Ds2WriterOptions? options = null)
    {
        _names = names ?? new Ds2ItemNames();
        _opt = options ?? new Ds2WriterOptions();
    }

    public Game Game => Game.Ds2;

    /// <summary>
    /// Ids that go to the key-item list (character +0x10E34) when added: the union of sl2-analyzer <c>db_ds2/key.json</c> and
    /// alfizari <c>Resources/Json/key.json</c>, minus the ones the sample save's game-played character keeps in the main list
    /// (spices, Smooth &amp; Silky Stones, Soul Vessel, Eye of the Priestess). Gestures (63M) are key-list too but are never added.
    /// Only a fallback when data/ref/ds2-item-types.tsv and data/ref/ds2-key-items.tsv are missing: see <see cref="GoesToKeyList"/>.
    /// </summary>
    public static IReadOnlySet<int> KeyListIds { get; } = new HashSet<int>
    {
        50_600_000, 50_610_000, 50_640_000, 50_650_000, 50_800_000, 50_810_000, 50_820_000, 50_830_000, 50_840_000, 50_850_000,
        50_860_000, 50_870_000, 50_890_000, 50_900_000, 50_910_000, 50_920_000, 50_930_000, 50_940_000, 50_950_000, 50_970_000,
        50_990_000, 51_000_000, 51_030_000, 52_000_000, 52_100_000, 52_200_000, 52_300_000, 52_400_000, 52_500_000, 52_600_000,
        52_650_000,
    };

    /// <summary>
    /// True for a mod id of the Collection's DS2 (see <see cref="Ds2WriterOptions.AllowModIds"/>): a row of its pack
    /// (data/ref/ds2-item-types.tsv: GearPort's DS3 weapons, armour and spells), or without that table one of GearPort's spell
    /// ports listed in data/items/spell-ports.tsv. Echoes of Lordran's ranges (weapons 7-10M, shields 17-20M, goods 52-60M and
    /// 66M, rings 43M, DS1 spells 31.5M+) left with the rest of Echoes' content on 2026-11-03.
    /// </summary>
    public static bool IsModRange(ItemCategory category, int id) => IsModRange(category, id, Ds2ItemTypes.Table);

    static bool IsModRange(ItemCategory category, int id, IReadOnlyDictionary<int, byte>? types) =>
        types != null ? types.ContainsKey(id) : category == ItemCategory.Spell && SpellPorts.Contains(Game.Ds2, id);

    static Dictionary<int, int>? _weaponMax;

    /// <summary>The weapon's maximum reinforcement from data/ref/ds2-weapon-max.tsv (WeaponReinforceParam.maxLevel), or null
    /// when the table or the row is missing.</summary>
    static int? WeaponMax(int id)
    {
        if (_weaponMax == null)
        {
            var t = new Dictionary<int, int>();
            if (Common.RepoPaths.FindUp(Path.Combine("data", "ref", "ds2-weapon-max.tsv"), Common.RepoPaths.Kind.File) is { } path)
                foreach (var line in File.ReadLines(path))
                {
                    var f = line.Split('\t');
                    if (f.Length == 2 && int.TryParse(f[0], out int k) && int.TryParse(f[1], out int v)) t[k] = v;
                }
            _weaponMax = t;
        }
        return _weaponMax.TryGetValue(id, out int m) ? m : null;
    }

    static HashSet<int>? _keyItems;

    /// <summary>The ids the game treats as key items (ItemTypeParam.itemCateType 1): from data/ref/ds2-item-types.tsv, else the
    /// older data/ref/ds2-key-items.tsv (read from the Echoes wall12 pack), or null when both are missing.</summary>
    public static IReadOnlySet<int>? KeyItemIds
    {
        get
        {
            if (_keyItems == null && Ds2ItemTypes.Table is { } types)
                _keyItems = types.Where(x => x.Value == Ds2ItemTypes.KeyCate).Select(x => x.Key).ToHashSet();
            if (_keyItems == null && Common.RepoPaths.FindUp(Path.Combine("data", "ref", "ds2-key-items.tsv"), Common.RepoPaths.Kind.File) is { } path)
                _keyItems = File.ReadLines(path).Where(l => l.Length > 0 && l[0] != '#').Select(l => int.Parse(l.Split('\t')[0])).ToHashSet();
            return _keyItems;
        }
    }

    /// <summary>
    /// Whether a new record of <paramref name="id"/> goes to the key-item list. On load DS2 files every record by its item type
    /// (ItemTypeParam.itemCateType 1 = key pool, with no range check), not by the list the save holds it in, so a key-typed item
    /// in the main list corrupts the inventory and crashes the load. The regulation's type table decides; without it, a list
    /// some slot of the file already holds the id in (<paramref name="observedKey"/>), then <see cref="KeyListIds"/>.
    /// </summary>
    public static bool GoesToKeyList(int id, bool? observedKey) =>
        KeyItemIds is { } k ? k.Contains(id) : observedKey ?? KeyListIds.Contains(id);

    static bool IsGesture(int id) => id is >= 63_000_000 and < 64_000_000;
    static bool Stackable(ItemCategory c) => c is ItemCategory.Goods or ItemCategory.Ammo or ItemCategory.Other;
    const int MaxStack = 99, MaxUpgrade = 10;

    // DS2 class byte (+0x404) -> StatClassTables name.
    static readonly Dictionary<int, string> ClassById = new()
    {
        [1] = "Warrior", [2] = "Knight", [4] = "Bandit", [6] = "Cleric", [7] = "Sorcerer", [8] = "Explorer", [9] = "Swordsman", [10] = "Deprived",
    };

    // Save offsets of the nine attributes in StatTranslator.StatNames(Ds2) (menu) order: VGR END VIT ATN STR DEX ADP INT FTH.
    static readonly int[] StatOffsets =
        [L.Vigor, L.Endurance, L.Vitality, L.Attunement, L.Strength, L.Dexterity, L.Adaptability, L.Intelligence, L.Faith];

    sealed class Rec
    {
        public bool Key;              // the list the record is written to
        public bool OldKey;           // the list the slot held it in
        public int OldPos = -1;       // -1 = new record
        public byte[] B = new byte[L.RecordSize];
        public int NewPos = -1;
        public int Id => BitConverter.ToInt32(B, 0);
        /// <summary>In the item box (L.RecInBox, main list only).</summary>
        public bool InBox => !Key && B[L.RecInBox] == 1;
        public int OldGlobal => Ds2EquipTable.GlobalIndex(OldKey, OldPos);
        public int NewGlobal => Ds2EquipTable.GlobalIndex(Key, NewPos);
    }

    sealed class PItem
    {
        public required int Index;
        public required PlannedItem P;
        public ItemCategory Cat;
        public int Id, Qty, Upgrade;
        public byte Infusion;
        public bool InBox;
        public Rec? Rec;
    }

    sealed class Ctx
    {
        public readonly List<string> Problems = [], Warnings = [], Checks = [], Changed = [];
        /// <summary>Indexes of the caller's plan items the type guard left out (<see cref="WriteResult.NotWritten"/>).</summary>
        public readonly List<int> NotWritten = [];
        public bool Fail(string p) { Problems.Add(p); return false; }
    }

    // =====================================================================================================================

    /// <summary>
    /// The plan that reproduces <paramref name="slot"/> exactly: its name, stats, souls, every inventory record in save order
    /// and its hand/armor/ring loadout as indexes into that list. Writing it changes no byte. A migrator can start from it.
    /// </summary>
    public static WritePlan CurrentPlan(string path, int slot)
    {
        var file = Ds2SaveFile.Open(path);
        if (!Ds2SaveReader.IsSlotOccupied(file, slot)) throw new InvalidOperationException($"slot {slot} is empty");
        byte[] c = file.Character(slot)!;
        var recs = new List<Rec>();
        foreach (bool key in new[] { false, true })
            recs.AddRange(ReadList(c, key, null));
        var items = recs.Select(r => ToPlanned(r)).ToList();
        var byGlobal = recs.Select((r, i) => (r.OldGlobal, i)).ToDictionary(x => x.OldGlobal, x => x.i);
        int? At(Ds2EquipSlot s)
        {
            int idx = U16(c, L.EquipIndexTable + 2 * s.TablePos);
            return idx != 0xFFFF && byGlobal.TryGetValue(idx, out int i) ? i : null;
        }
        var loadout = new PlannedLoadout(
            [At(Ds2EquipTable.Right(0)), At(Ds2EquipTable.Right(1)), At(Ds2EquipTable.Right(2))],
            [At(Ds2EquipTable.Left(0)), At(Ds2EquipTable.Left(1)), At(Ds2EquipTable.Left(2))],
            At(Ds2EquipTable.Armor(0)), At(Ds2EquipTable.Armor(1)), At(Ds2EquipTable.Armor(2)), At(Ds2EquipTable.Armor(3)),
            [At(Ds2EquipTable.Ring(0)), At(Ds2EquipTable.Ring(1)), At(Ds2EquipTable.Ring(2)), At(Ds2EquipTable.Ring(3))]);
        // Name / Stats / SoulLevel are left out where the writer would refuse them, so that the plan always writes (review fix):
        // stats whose soul level is not sum - 53 (Michael's slot 4), and a slot whose summaries do not mirror the character
        // (the sample's edited Nele; SaveDev's rule).
        int[] stats = StatOffsets.Select(o => (int)U16(c, o)).ToArray();
        int sl = (int)U32(c, L.SoulLevel);
        bool statsOk = sl == stats.Sum() - 53 && sl >= 1 && stats.All(v => v is >= 1 and <= 99);
        string name = ReadName(c, L.Name);
        bool mirror = true;
        foreach (var (h, rec) in new[] { (file.Header, L.SummaryBase), (file.Entry(L.Header2Entry), L.Summary2Base) })
        {
            int r = rec + L.SummaryStride * (slot - 1);
            if (h == null || h.Length < r + 0x90 || ReadName(h, r + L.SumName) != name || !h.AsSpan(r + L.SumStats, 18).SequenceEqual(c.AsSpan(L.Stats, 18))) mirror = false;
        }
        return new WritePlan
        {
            Game = Game.Ds2,
            Slot = slot,
            Name = mirror ? name : null,
            Stats = mirror && statsOk ? stats : null,
            SoulLevel = mirror && statsOk ? sl : null,
            Souls = U32(c, L.Souls),
            Items = items,
            ReplaceStorage = true,   // the plan lists the item box's records as they are
            Equipped = loadout,
        };
    }

    static PlannedItem ToPlanned(Rec r)
    {
        var cat = Ds2ItemNames.Categorize(r.Id);
        int qty = Stackable(cat) ? Math.Max(1, (int)U16(r.B, L.RecCount)) : 1;
        int upg = cat is ItemCategory.Weapon or ItemCategory.Armor ? r.B[L.RecUpgrade] : 0;
        string? inf = null;
        if (cat == ItemCategory.Weapon && r.B[L.RecInfusion] > 0)
            inf = r.B[L.RecInfusion] < Ds2SaveReader.InfusionNames.Count ? Ds2SaveReader.InfusionNames[r.B[L.RecInfusion]] : $"Unknown({r.B[L.RecInfusion]})";
        return new PlannedItem(cat, r.Id, qty, upg, inf, InStorage: r.InBox);
    }

    // =====================================================================================================================

    public WriteResult Write(string inputPath, string outputPath, WritePlan plan)
    {
        var ctx = new Ctx();
        try
        {
            return WriteCore(inputPath, outputPath, plan, ctx);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            ctx.Problems.Add($"{e.GetType().Name}: {e.Message}");
            return Result(ctx, outputPath);
        }
    }

    static WriteResult Result(Ctx ctx, string outputPath) =>
        new(ctx.Problems.Count == 0, outputPath, ctx.Changed, ctx.Checks, ctx.Problems, ctx.Warnings) { NotWritten = ctx.NotWritten };

    WriteResult WriteCore(string inputPath, string outputPath, WritePlan plan, Ctx ctx)
    {
        // ---- plan-level checks that need no file
        if (plan.Game != Game.Ds2) ctx.Fail($"plan is for {plan.Game}, this writer writes Dark Souls II SotFS");
        if (plan.Spawn is { } sp && sp.Game != Game.Ds2) ctx.Fail($"Spawn: a {sp.Game} spawn, not DS2");
        if (plan.Attuned != null) CheckAttunedIds(plan.Attuned, ctx);
        if (plan.Humanity is { } hum && (hum.Game != Game.Ds2 || hum.HollowLevel is not (>= 0 and <= 255) || hum.IsHuman != (hum.HollowLevel == 0)))
            ctx.Fail($"Humanity: {hum.Game} state \"{hum.Label}\" is not a DS2 hollowing level 0-255 (carry it with HumanityCarry.Carry first)");
        if (plan.Slot is < 1 or > L.SlotCount) ctx.Fail($"slot {plan.Slot} is outside 1-{L.SlotCount} (the Data List slot, as Ds2SaveReader numbers it)");
        string inFull = Path.GetFullPath(inputPath), outFull = Path.GetFullPath(outputPath);
        if (string.Equals(inFull, outFull, StringComparison.OrdinalIgnoreCase)) ctx.Fail("output path is the input path; the input is never written");
        else if (string.Equals(RealPath(inFull), RealPath(outFull), StringComparison.OrdinalIgnoreCase))
            ctx.Fail("output path reaches the input file through a link (file or directory symlink); the input is never written");
        if (ctx.Problems.Count > 0) return Result(ctx, outputPath);

        // ---- read and validate the container
        byte[] raw = Sl2Io.ReadAllShared(inFull);
        byte[] inputCopy = (byte[])raw.Clone();
        Ds2SaveFile file;
        try { file = Ds2SaveFile.Parse(raw, inFull); }
        catch (InvalidDataException e) { ctx.Fail(e.Message); return Result(ctx, outputPath); }
        foreach (var p in file.Problems) ctx.Fail("input container: " + p);
        var box = Ds2SaveContainer.Locate(raw);
        foreach (var p in box.Problems) ctx.Fail("input container: " + p);
        if (ctx.Problems.Count > 0) return Result(ctx, outputPath);
        ctx.Checks.Add($"input: BND4 with {file.EntryNames.Count} entries, every MD5 matches, every blob found exactly once");

        if (!Ds2SaveReader.IsSlotOccupied(file, plan.Slot))
        {
            ctx.Fail($"slot {plan.Slot} is empty (Data List soul level 0); the writer never creates a character: provision the slot first (Ds2SlotProvisioner; for the master, Migration.NewSlotWriter)");
            return Result(ctx, outputPath);
        }
        string chrName = L.CharacterEntry(plan.Slot);
        byte[] chr0 = file.Character(plan.Slot)!, h00 = file.Header!, h220 = file.Entry(L.Header2Entry) ?? [];
        int rec0 = L.SummaryBase + L.SummaryStride * (plan.Slot - 1), rec22 = L.Summary2Base + L.SummaryStride * (plan.Slot - 1);
        if (chr0.Length < L.GestureIndexTable + 2 * L.GestureIndexCount) ctx.Fail($"{chrName} is only {chr0.Length} bytes");
        if (h00.Length < rec0 + 0x90) ctx.Fail($"{L.HeaderEntry} is only {h00.Length} bytes");
        if (h220.Length < rec22 + 0x90) ctx.Fail($"{L.Header2Entry} is missing or too small");
        if (ctx.Problems.Count > 0) return Result(ctx, outputPath);

        byte[] chr = (byte[])chr0.Clone(), h0 = (byte[])h00.Clone(), h22 = (byte[])h220.Clone();
        var summaries = new[] { (Entry: L.HeaderEntry, Data: h0, Rec: rec0), (Entry: L.Header2Entry, Data: h22, Rec: rec22) };

        var reader = new Ds2SaveReader(_names);
        var before = reader.ReadSlot(file, plan.Slot)!;

        // ---- name, stats, souls
        if (plan.Name != null || plan.Stats != null || plan.SoulLevel != null)
        {
            // Michael's SaveDev refuses when a summary does not mirror the character; so does this writer.
            string cur = ReadName(chr0, L.Name);
            foreach (var (entry, data, rec) in summaries)
            {
                if (ReadName(data, rec + L.SumName) != cur) ctx.Fail($"{entry}: summary name \"{ReadName(data, rec + L.SumName)}\" is not the character's \"{cur}\"; layout unknown, refusing");
                for (int k = 0; k < 9; k++)
                    if (U16(data, rec + L.SumStats + 2 * k) != U16(chr0, L.Stats + 2 * k)) { ctx.Fail($"{entry}: summary attributes differ from the character's; layout unknown, refusing"); break; }
            }
        }
        // A plan that repeats the current name (even a blank one, like Michael's slot 4) is not an edit.
        if (plan.Name != null && plan.Name != ReadName(chr0, L.Name)) ApplyName(plan.Name, chr, summaries, ctx);
        if (plan.Stats != null || plan.SoulLevel != null) ApplyStats(plan, chr, summaries, before, ctx);
        if (plan.Souls != null) ApplySouls(plan.Souls.Value, chr, ctx);
        // Hollowing counter (docs/hollowing.md): 0 = Human, as a Human Effigy leaves it.
        if (plan.Humanity is { HollowLevel: int hollowing }) chr[Saves.HumanityReader.Ds2HollowLevel] = (byte)hollowing;
        // Warp preload (docs/research/warp-preload.md): the character stands at the bonfire before the game loads.
        string worldName = L.WorldEntry(plan.Slot);
        byte[]? world0 = file.Entry(worldName), world = world0 == null ? null : (byte[])world0.Clone();
        if (plan.Spawn is { } spawn) ApplySpawn(spawn, chr0, chr, summaries, world, ctx);

        // ---- inventory and equipment
        List<PItem>? planned = null;
        List<Rec>? newMain = null, newKey = null;
        if (plan.Items != null && _opt.ItemTypes is { } types) plan = WithoutForeignItems(plan, types, chr0, ctx);
        if (plan.Items != null || plan.Equipped != null)
            (planned, newMain, newKey) = ApplyItems(plan, file, chr0, chr, ctx);
        if (plan.Attuned != null && ctx.Problems.Count == 0) ApplyAttunement(plan.Attuned, chr, ctx);

        // equip-id mirror in the summaries (USER_DATA022 copies character 0x190-0x240 at record - 0xB0; USER_DATA000 holds a
        // bare/naked pattern instead on every slot seen, and is left alone unless it mirrors too)
        if (!chr.AsSpan(L.EquipIdsStart, L.EquipIdsLength).SequenceEqual(chr0.AsSpan(L.EquipIdsStart, L.EquipIdsLength)))
        {
            foreach (var (entry, data, rec) in summaries)
            {
                int at = rec + L.SummaryEquipMirror;
                if (at < 0) continue;
                if (data.AsSpan(at, L.EquipIdsLength).SequenceEqual(chr0.AsSpan(L.EquipIdsStart, L.EquipIdsLength)))
                {
                    chr.AsSpan(L.EquipIdsStart, L.EquipIdsLength).CopyTo(data.AsSpan(at));
                    ctx.Checks.Add($"{entry}: summary equip-id copy (record - 0xB0) mirrored the character before; updated to the new equipment");
                }
                else ctx.Warnings.Add($"{entry}: summary equip ids (record - 0xB0) did not mirror the character before the write; left unchanged (the title-screen preview may show other gear until the game saves)");
            }
        }

        // ---- last-played slot
        if (plan.MakeLastPlayed) ApplyLastPlayed(plan.Slot, file, h0, h22, ctx);

        if (ctx.Problems.Count > 0) return Result(ctx, outputPath);

        // ---- re-encrypt changed entries
        var edited = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase)
        {
            [chrName] = chr, [L.HeaderEntry] = h0, [L.Header2Entry] = h22,
        };
        if (world != null) edited[worldName] = world;
        byte[] output = (byte[])raw.Clone();
        var changedSpans = new List<(int Offset, int Length)>();
        foreach (var (name, plain) in edited)
        {
            if (plain.AsSpan().SequenceEqual(file.Entry(name)!)) continue;
            var (off, len) = box.Blobs[name];
            byte[] blob = Ds2SaveContainer.Encrypt(raw, off, len, plain);
            blob.CopyTo(output, off);
            changedSpans.Add((off, len));
            ctx.Changed.Add(name);
        }
        if (!RegionsOk(chr0, chr, CharacterAllowed(plan), chrName, ctx)) return Result(ctx, outputPath);
        if (world != null && !RegionsOk(world0!, world, plan.Spawn != null ? [(L.LastBonfire, L.LastBonfire + 4, "last bonfire")] : [], worldName, ctx)) return Result(ctx, outputPath);
        foreach (var (entry, data, rec) in summaries)
            if (!RegionsOk(entry == L.HeaderEntry ? h00 : h220, data, SummaryAllowed(entry == L.HeaderEntry ? L.SummaryBlock : L.Summary2Block, rec, plan.Spawn != null), entry, ctx))
                return Result(ctx, outputPath);
        ctx.Checks.Add($"edited plaintexts change only allowed byte ranges ({string.Join(", ", ctx.Changed.DefaultIfEmpty("no entry changed"))})");

        // ---- write a temporary file, re-read it, verify, then move it into place
        string tmp = outFull + ".ds2w-tmp";
        Directory.CreateDirectory(Path.GetDirectoryName(outFull)!);
        try
        {
            File.WriteAllBytes(tmp, output);
            if (!raw.AsSpan().SequenceEqual(inputCopy)) ctx.Fail("internal: the input buffer changed during the write");
            if (!File.ReadAllBytes(inFull).AsSpan().SequenceEqual(inputCopy)) ctx.Fail("the input file changed on disk during the write");
            Verify(tmp, raw, output, changedSpans, file, edited, plan, planned, newMain, newKey, before, ctx);

            if (ctx.Problems.Count > 0)
            {
                if (_opt.KeepRejectedOutput)
                {
                    File.Move(tmp, outFull + ".rejected", overwrite: true);
                    ctx.Warnings.Add($"the written file failed its checks and was kept as {outFull}.rejected (not at the output path)");
                }
                return Result(ctx, outputPath);
            }
            File.Move(tmp, outFull, overwrite: true);
        }
        finally
        {
            // review fix: an exception (e.g. the output path is a directory) used to leave the temporary file behind
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
        ctx.Warnings.Add("Needs an in-game check: load this slot in DS2 SotFS (with Michael's mods when mod ids were written) and compare the menu with the plan; see docs/research/write-ds2.md.");
        return Result(ctx, outputPath);
    }

    // =====================================================================================================================
    // name / stats / souls

    static void ApplyName(string name, byte[] chr, (string Entry, byte[] Data, int Rec)[] summaries, Ctx ctx)
    {
        if (name.Length is 0 or > L.NameMaxChars) { ctx.Fail($"name must be 1-{L.NameMaxChars} UTF-16 characters (SaveDev / the game's limit); \"{name}\" has {name.Length}"); return; }
        if (name.Any(ch => ch == '\0' || char.IsControl(ch))) { ctx.Fail("name contains a NUL or control character"); return; }
        if (name.Any(char.IsSurrogate)) { ctx.Fail("name contains characters outside the Basic Multilingual Plane"); return; }
        string old = ReadName(chr, L.Name);
        WriteName(chr, L.Name, old, name);
        foreach (var (_, data, rec) in summaries) WriteName(data, rec + L.SumName, old, name);
    }

    static void ApplyStats(WritePlan plan, byte[] chr, (string Entry, byte[] Data, int Rec)[] summaries, GameCharacter before, Ctx ctx)
    {
        int[] stats;
        if (plan.Stats != null)
        {
            if (plan.Stats.Count != 9) { ctx.Fail($"Stats must have 9 values ({string.Join(" ", StatTranslator.StatNames(Game.Ds2))}); got {plan.Stats.Count}"); return; }
            stats = [.. plan.Stats];
            for (int k = 0; k < 9; k++)
                if (stats[k] is < 1 or > 99) ctx.Fail($"{StatTranslator.StatNames(Game.Ds2)[k]} {stats[k]} is outside 1-99");
        }
        else stats = StatOffsets.Select(o => (int)U16(chr, o)).ToArray();
        int sl = stats.Sum() - 53;
        if (sl < 1) ctx.Fail($"attributes sum to {stats.Sum()}: soul level would be {sl} (DS2: SL = sum - 53, at least 1)");
        if (plan.SoulLevel != null && plan.SoulLevel != sl)
            ctx.Fail(plan.Stats != null
                ? $"SoulLevel {plan.SoulLevel} does not match the stats: DS2 SL = sum - 53 = {sl}"
                : $"SoulLevel {plan.SoulLevel} without Stats must match the slot's attributes (sum - 53 = {sl}); the writer never writes an SL that disagrees with the stats");
        if (ctx.Problems.Count > 0) return;
        if (plan.Stats == null) return; // SL matches what is there (or would have been refused)
        for (int k = 0; k < 9; k++) BitConverter.TryWriteBytes(chr.AsSpan(StatOffsets[k]), (ushort)stats[k]);
        BitConverter.TryWriteBytes(chr.AsSpan(L.SoulLevel), sl);
        foreach (var (_, data, rec) in summaries)
        {
            // The summary copies the save order (character +0x24..+0x36), not the menu order.
            chr.AsSpan(L.Stats, 18).CopyTo(data.AsSpan(rec + L.SumStats));
            BitConverter.TryWriteBytes(data.AsSpan(rec + L.SumSoulLevel), (ushort)sl);
        }
        int cls = chr[L.StartingClass];
        if (ClassById.TryGetValue(cls, out var className))
        {
            var start = StatClassTables.Baseline(Game.Ds2, className).Stats;
            var below = Enumerable.Range(0, 9).Where(k => stats[k] < start[k]).Select(k => $"{StatTranslator.StatNames(Game.Ds2)[k]} {stats[k]} < {start[k]}").ToList();
            if (below.Count > 0) ctx.Warnings.Add($"stats below the {className} starting values ({string.Join(", ", below)}): the game never produces this (in-game check: the level-up / Soul Vessel menus)");
        }
        int atnOld = before.Stats.First(s => s.Key == "ATN").Value;
        if (stats[3] < atnOld && before.Equipped?.Spells.Any(s => s != null) == true)
            ctx.Warnings.Add($"ATN goes down ({atnOld} -> {stats[3]}) while spells are attuned; the game decides what happens to spells beyond the new slot count (in-game check)");
    }

    /// <summary>Where a DS2 character entry says the character stands: map, position, facing angle (from the direction), and
    /// the second spot block. Null when a field does not look like the layout seen on every real slot (1.0 after the position,
    /// a unit direction with y = 0, maps with the low 16 bits clear and an area of 10-99).</summary>
    public static (uint Map, float X, float Y, float Z, float Angle, uint SpotMap)? ReadSpawn(byte[] chr)
    {
        if (chr.Length < L.SpotAngle + 4) return null;
        float F(int at) => BitConverter.ToSingle(chr, at);
        uint map = BitConverter.ToUInt32(chr, L.Map), spotMap = BitConverter.ToUInt32(chr, L.SpotMap);
        float x = F(L.Position), y = F(L.Position + 4), z = F(L.Position + 8), dx = F(L.Facing), dy = F(L.Facing + 4), dz = F(L.Facing + 8);
        bool MapOk(uint m) => (m & 0xFFFF) == 0 && (m >> 24) is >= 10 and <= 99;
        if (F(L.PositionOne) != 1f || dy != 0f || !float.IsFinite(x) || !float.IsFinite(y) || !float.IsFinite(z)) return null;
        float len = MathF.Sqrt(dx * dx + dz * dz);
        if (len is < 0.95f or > 1.05f || !MapOk(map) || !MapOk(spotMap)) return null;
        return (map, x, y, z, MathF.Atan2(dx, dz), spotMap);
    }

    /// <summary>Warp preload: the character entry's map, position and facing, its second spot block, the summaries' map when
    /// the map changes, and the world entry's last bonfire when it differs. Refuses (the whole write) on an unknown layout.</summary>
    static void ApplySpawn(Launch.BonfireSpawn s, byte[] chr0, byte[] chr, (string Entry, byte[] Data, int Rec)[] summaries, byte[]? world, Ctx ctx)
    {
        if (ReadSpawn(chr0) is not { } cur) { ctx.Fail($"Spawn: the character's position block (+0x{L.Position:X}/+0x{L.SpotMap:X}) is not recognised; nothing written"); return; }
        if (world == null || world.Length < L.LastBonfire + 4) { ctx.Fail("Spawn: the slot's world entry is missing; nothing written"); return; }
        if (world[L.LastBonfire + 1] is < 10 or > 99 && BitConverter.ToUInt16(world, L.LastBonfire + 2) != 0)
        { ctx.Fail($"Spawn: the world entry's last bonfire (+0x{L.LastBonfire:X}) does not look like [block][area][id]; nothing written"); return; }
        if (s.Area is < 10 or > 99 || s.Block is < 0 or > 99 || s.SaveId is <= 0 or > ushort.MaxValue) { ctx.Fail($"Spawn: {s} is not a DS2 bonfire spawn"); return; }
        void F(int at, float v) => BitConverter.TryWriteBytes(chr.AsSpan(at), v);
        void U(byte[] b, int at, uint v) => BitConverter.TryWriteBytes(b.AsSpan(at), v);
        F(L.Position, s.X); F(L.Position + 4, s.Y); F(L.Position + 8, s.Z);
        F(L.Facing, MathF.Sin(s.AngleRad)); F(L.Facing + 4, 0f); F(L.Facing + 8, MathF.Cos(s.AngleRad)); F(L.Facing + 12, 0f);
        U(chr, L.Map, s.MapId);
        U(chr, L.SpotMap, s.MapId);
        F(L.SpotPosition, s.X); F(L.SpotPosition + 4, s.Y); F(L.SpotPosition + 8, s.Z); F(L.SpotAngle, s.AngleRad);
        if (cur.Map != s.MapId)
        {
            int oldDecimal = (int)(cur.Map >> 24) * 1_000_000 + (int)(cur.Map >> 16 & 0xFF) * 10_000;
            foreach (var (entry, data, rec) in summaries)
            {
                int was = BitConverter.ToInt32(data, rec + L.SumMap);
                if (was == oldDecimal) U(data, rec + L.SumMap, (uint)s.Ds2SummaryMap);
                else ctx.Warnings.Add($"Spawn: {entry} summary map {was} is not the character's ({oldDecimal}); left as it is");
            }
        }
        if (BitConverter.ToUInt16(world, L.LastBonfire + 2) != s.SaveId)
        {
            world[L.LastBonfire] = (byte)s.Block;
            world[L.LastBonfire + 1] = (byte)s.Area;
            BitConverter.TryWriteBytes(world.AsSpan(L.LastBonfire + 2), (ushort)s.SaveId);
        }
        ctx.Checks.Add($"spawn: the character stands at {s} (was 0x{cur.Map:X8} ({cur.X}, {cur.Y}, {cur.Z}) facing {cur.Angle})");
    }

    static void ApplySouls(long souls, byte[] chr, Ctx ctx)
    {
        if (souls is < 0 or > L.SoulsMax) { ctx.Fail($"souls {souls} outside 0-{L.SoulsMax:N0} (SaveDev's cap)"); return; }
        long old = U32(chr, L.Souls);
        BitConverter.TryWriteBytes(chr.AsSpan(L.Souls), (uint)souls);
        // SaveDev adds the souls it gives to both soul-memory counters. Here only an INCREASE counts as earned (so a plan that
        // repeats the current souls changes nothing), then each counter is kept >= souls.
        long gained = Math.Max(0, souls - old);
        foreach (int at in new[] { L.SoulMemory1, L.SoulMemory2 })
        {
            long m = U32(chr, at);
            // Never lower a counter: one already above the cap (an edited save) is kept as it is (review fix; before it, a
            // plan that repeated the current souls lowered such a counter to 999,999,999).
            long n = Math.Max(m, Math.Max(souls, Math.Min(L.SoulsMax, m + gained)));
            BitConverter.TryWriteBytes(chr.AsSpan(at), (uint)n);
        }
    }

    // =====================================================================================================================
    // inventory

    /// <summary>
    /// The plan without the items that are not in the Collection's DS2 (ids <paramref name="types"/> does not list: Echoes of
    /// Lordran ids, or anything else outside the pack): none of them reaches the save. One the slot held leaves it (displaced:
    /// the launcher keeps it in the DS2 vault); a new one is not added (lossy: it stays on the launcher character). A loadout
    /// slot that pointed at one is left empty. The 11-03 boot wrote Echoes ids back into DS2 slot 4 through kept records.
    /// </summary>
    static WritePlan WithoutForeignItems(WritePlan plan, IReadOnlyDictionary<int, byte> types, byte[] chr0, Ctx ctx)
    {
        var held = ReadList(chr0, false, null).Concat(ReadList(chr0, true, null)).Select(r => r.Id).ToHashSet();
        var keep = new List<PlannedItem>();
        var index = new int?[plan.Items!.Count];
        for (int i = 0; i < plan.Items.Count; i++)
        {
            var p = plan.Items[i];
            if (types.ContainsKey(p.Id)) { index[i] = keep.Count; keep.Add(p); continue; }
            ctx.NotWritten.Add(i);
            ctx.Warnings.Add(held.Contains(p.Id)
                ? $"displaced: Items[{i}] ({p.Category} {p.Id}{(p.CanonicalKey != null ? " " + p.CanonicalKey : "")}) is not an item of the Collection's DS2 (not in {Ds2ItemTypes.RelativePath}); the slot's record leaves it, the launcher keeps it in the DS2 vault"
                : $"lossy: Items[{i}] ({p.Category} {p.Id}{(p.CanonicalKey != null ? " " + p.CanonicalKey : "")}) is not an item of the Collection's DS2 (not in {Ds2ItemTypes.RelativePath}); not written, it stays in the launcher's DS2 vault");
        }
        if (keep.Count == plan.Items.Count) return plan;
        int?[] Map(int?[] slots) => slots.Select(s => s is int x && x >= 0 && x < index.Length ? index[x] : s).ToArray();
        int? One(int? s) => s is int x && x >= 0 && x < index.Length ? index[x] : s;
        var e = plan.Equipped;
        var lost = e == null ? [] : e.RightHand.Concat(e.LeftHand).Concat(e.Rings).Append(e.Head).Append(e.Chest).Append(e.Hands).Append(e.Legs)
            .Where(s => s is int x && x >= 0 && x < index.Length && index[x] == null).ToList();
        if (lost.Count > 0) ctx.Warnings.Add($"{lost.Count} loadout slot(s) held an item that is not in the Collection's DS2; left empty");
        return plan with
        {
            Items = keep,
            Equipped = e == null ? null : e with
            {
                RightHand = Map(e.RightHand), LeftHand = Map(e.LeftHand), Rings = Map(e.Rings),
                Head = One(e.Head), Chest = One(e.Chest), Hands = One(e.Hands), Legs = One(e.Legs),
            },
        };
    }

    static List<Rec> ReadList(byte[] c, bool key, Ctx? ctx)
    {
        int start = key ? L.KeyInventoryStart : L.InventoryStart, cap = key ? L.KeyInventoryCapacity : L.InventoryCapacity;
        var list = new List<Rec>();
        int holes = 0, last = -1;
        for (int p = 0; p < cap; p++)
        {
            var span = c.AsSpan(start + L.RecordSize * p, L.RecordSize);
            if (!span.ContainsAnyExcept((byte)0)) continue;
            int id = BitConverter.ToInt32(span);
            if (id is 0 or -1) { ctx?.Fail($"{(key ? "key" : "main")} inventory record {p} has id {id} but other bytes set; layout unknown"); continue; }
            if (p != last + 1) holes++;
            last = p;
            list.Add(new Rec { Key = key, OldKey = key, OldPos = p, B = span.ToArray() });
        }
        if (holes > 0) ctx?.Warnings.Add($"the {(key ? "key" : "main")} inventory list had {holes} gap(s) of empty records (the game itself writes the lists without gaps); the rewrite closes them");
        return list;
    }

    (List<PItem>?, List<Rec>?, List<Rec>?) ApplyItems(WritePlan plan, Ds2SaveFile file, byte[] chr0, byte[] chr, Ctx ctx)
    {
        if (plan.Items == null) { ctx.Fail("Equipped needs Items (its values are indexes into Items)"); return (null, null, null); }
        int problemsBefore = ctx.Problems.Count;

        // ---- parse and validate what the slot holds
        if (BitConverter.ToUInt32(chr0, L.InventoryBlockHeader) != 0x0A || BitConverter.ToUInt32(chr0, L.InventoryBlockHeader + 8) != 0x100BC)
            ctx.Fail($"inventory block header at +0x{L.InventoryBlockHeader:X} is not (0x0A, *, 0x100BC); layout unknown");
        if (chr0.AsSpan(L.InventoryEnd, L.KeyInventoryStart - L.InventoryEnd - 4).ContainsAnyExcept((byte)0))
            ctx.Fail("bytes between the main and key inventory lists are not zero; layout unknown");
        var main = ReadList(chr0, false, ctx);
        var keys = ReadList(chr0, true, ctx);
        var all = main.Concat(keys).ToList();
        var byGlobal = all.ToDictionary(r => r.OldGlobal);
        var tab = Enumerable.Range(0, L.EquipIndexCount).Select(i => U16(chr0, L.EquipIndexTable + 2 * i)).ToArray();
        var gest = Enumerable.Range(0, L.GestureIndexCount).Select(i => U16(chr0, L.GestureIndexTable + 2 * i)).ToArray();
        foreach (var s in Ds2EquipTable.Slots)
        {
            ushort idx = tab[s.TablePos];
            uint eq = U32(chr0, s.IdOffset);
            if (idx == 0xFFFF)
            {
                if (!s.IsEmptyId(eq)) ctx.Fail($"equip slot {s.Name}: index table empty but id {eq} stored; layout unknown");
                continue;
            }
            if (!byGlobal.TryGetValue(idx, out var r)) { ctx.Fail($"equip slot {s.Name}: index 0x{idx:X} points at no inventory record; layout unknown"); continue; }
            if (r.Id != s.RecordId(eq)) ctx.Fail($"equip slot {s.Name}: index 0x{idx:X} holds {r.Id}, the id array says {s.RecordId(eq)}; layout unknown");
        }
        foreach (ushort g in gest)
            if (g != 0xFFFF && (!byGlobal.TryGetValue(g, out var r) || !r.Key || !IsGesture(r.Id)))
                ctx.Fail($"gesture shortcut 0x{g:X} does not point at a gesture in the key list; layout unknown");
        if (ctx.Problems.Count > problemsBefore) return (null, null, null);
        ctx.Checks.Add($"input inventory validates: {main.Count} main + {keys.Count} key records, all 42 equip index entries and 8 gesture shortcuts point at matching records");

        // ---- what other occupied slots of this file hold (for durability / spell / list placement of new records)
        var fileRecs = new List<Rec>();
        for (int s = 1; s <= L.SlotCount; s++)
            if (Ds2SaveReader.IsSlotOccupied(file, s))
                foreach (bool key in new[] { false, true }) fileRecs.AddRange(ReadList(file.Character(s)!, key, null));
        var heldHere = all.Select(r => r.Id).ToHashSet();

        // ---- resolve the plan
        var items = new List<PItem>();
        var modIds = new SortedSet<int>();
        for (int i = 0; i < plan.Items.Count; i++)
        {
            var p = plan.Items[i];
            var it = new PItem { Index = i, P = p, Cat = p.Category, Id = p.Id, Qty = p.Quantity, Upgrade = p.Upgrade, InBox = p.InStorage };
            if (p.InStorage && !plan.ReplaceStorage) { ctx.Fail($"Items[{i}]: InStorage needs ReplaceStorage (the item box is left alone otherwise)"); continue; }
            items.Add(it);
            string what = $"Items[{i}] ({p.Category} {p.Id})";
            var cat = Ds2ItemNames.Categorize(p.Id);
            if (cat == ItemCategory.Other && !IsGesture(p.Id) && !heldHere.Contains(p.Id)) { ctx.Fail($"{what}: id is in no DS2 item range"); continue; }
            if (cat != p.Category) { ctx.Fail($"{what}: a DS2 id in this range is {cat}, not {p.Category}"); continue; }
            bool named = _names.Get(p.Id) != null;
            if (!named && !heldHere.Contains(p.Id))
            {
                if (_opt.AllowModIds && IsModRange(cat, p.Id, _opt.ItemTypes)) modIds.Add(p.Id);
                else { ctx.Fail($"{what}: unknown id (not in the DS2S row names, not held by this slot{(IsModRange(cat, p.Id, _opt.ItemTypes) ? ", mod ids not allowed by the options" : ", not a row of the Collection's DS2 pack")})"); continue; }
            }
            if (IsGesture(p.Id) && !heldHere.Contains(p.Id)) { ctx.Fail($"{what}: gestures are learned in game, not added by the writer"); continue; }
            if (Stackable(cat))
            {
                // A stack the slot already holds may keep a larger count (e.g. 903 arrows on the sample's edited character).
                int cap = Math.Max(MaxStack, all.Where(r => r.Id == p.Id).Select(r => ToPlanned(r).Quantity).DefaultIfEmpty(0).Max());
                if (p.Quantity < 1 || p.Quantity > cap) ctx.Fail($"{what}: quantity {p.Quantity} outside 1-{cap} (alfizari's editor caps every stack at 99)");
            }
            else if (p.Quantity != 1) ctx.Fail($"{what}: quantity {p.Quantity}; a {cat} is one record per piece, list each piece as its own PlannedItem");
            if (cat is ItemCategory.Weapon or ItemCategory.Armor)
            {
                if (p.Upgrade is < 0 or > MaxUpgrade) ctx.Fail($"{what}: upgrade +{p.Upgrade} outside 0-{MaxUpgrade}");
                // Above the weapon's WeaponReinforceParam maximum the game crashes on load (MASTER's DS2 slot, 2026-11-03).
                else if (cat == ItemCategory.Weapon && WeaponMax(p.Id) is int wmax && p.Upgrade > wmax)
                    ctx.Fail($"{what}: upgrade +{p.Upgrade} is above this weapon's maximum +{wmax} (data/ref/ds2-weapon-max.tsv)");
            }
            else if (p.Upgrade != 0) ctx.Fail($"{what}: a {cat} has no upgrade byte (rings carry their +N in the id)");
            if (!ParseInfusion(p.Infusion, out byte inf)) ctx.Fail($"{what}: unknown infusion \"{p.Infusion}\" (DS2: {string.Join(", ", Ds2SaveReader.InfusionNames)})");
            else if (inf != 0 && cat != ItemCategory.Weapon) ctx.Fail($"{what}: only weapons take an infusion");
            else if (inf >= Ds2SaveReader.InfusionNames.Count && !all.Any(r => Ds2ItemNames.Categorize(r.Id) == ItemCategory.Weapon && r.B[L.RecInfusion] == inf))
                ctx.Fail($"{what}: infusion \"{p.Infusion}\" is not a known DS2 infusion and no weapon of this slot holds that byte (review fix: it was written as given)");
            it.Infusion = inf;
            if (cat == ItemCategory.Armor && p.Id % 100 > 3) ctx.Fail($"{what}: armor id must end in 00-03 (head/chest/hands/legs)");
        }
        var high = items.Where(x => x.Cat == ItemCategory.Weapon && x.Upgrade > 5 && WeaponMax(x.Id) == null).Select(x => x.Id).Distinct().ToList();
        if (high.Count > 0)
            ctx.Warnings.Add($"weapons above +5 ({string.Join(", ", high)}): the writer does not know each weapon's maximum (boss-soul and other special weapons stop at +5); check they are regular weapons");
        foreach (var dup in items.Where(x => Stackable(x.Cat)).GroupBy(x => (x.Id, x.InBox)).Where(g => g.Count() > 1))
            ctx.Fail($"goods id {dup.Key.Id} is listed {dup.Count()} times{(dup.Key.InBox ? " in the item box" : "")}; DS2 keeps one stack per id (and one in the box: merge the quantities)");
        if (modIds.Count > 0)
            ctx.Warnings.Add($"ids not in the DS2S row names, accepted as rows of the Collection's DS2 pack (GearPort; they exist in game only with the pack): {string.Join(", ", modIds)}");

        // ---- planned loadout
        var plannedSlots = new List<(Ds2EquipSlot Slot, int Item)>();
        var e = plan.Equipped;
        if (e != null)
        {
            if (e.RightHand.Length != 3 || e.LeftHand.Length != 3 || e.Rings.Length != 4)
                ctx.Fail($"Equipped needs 3 right-hand, 3 left-hand and 4 ring slots (got {e.RightHand.Length}/{e.LeftHand.Length}/{e.Rings.Length})");
            else
            {
                void Add(Ds2EquipSlot s, int? i) { if (i != null) plannedSlots.Add((s, i.Value)); }
                for (int k = 0; k < 3; k++) { Add(Ds2EquipTable.Right(k), e.RightHand[k]); Add(Ds2EquipTable.Left(k), e.LeftHand[k]); }
                Add(Ds2EquipTable.Armor(0), e.Head); Add(Ds2EquipTable.Armor(1), e.Chest); Add(Ds2EquipTable.Armor(2), e.Hands); Add(Ds2EquipTable.Armor(3), e.Legs);
                for (int k = 0; k < 4; k++) Add(Ds2EquipTable.Ring(k), e.Rings[k]);
                // optional ammo slots (as in the DS3 writer): left null, the slots keep what they hold
                if (e.Arrows is { Length: > 2 } || e.Bolts is { Length: > 2 }) ctx.Fail($"Equipped: DS2 has 2 arrow and 2 bolt slots, the plan gives {e.Arrows?.Length ?? 0} / {e.Bolts?.Length ?? 0}");
                for (int k = 0; k < 2; k++) { Add(Ds2EquipTable.Ammo(k), e.Arrows?.ElementAtOrDefault(k)); Add(Ds2EquipTable.Ammo(2 + k), e.Bolts?.ElementAtOrDefault(k)); }
                foreach (var (s, i) in plannedSlots)
                {
                    if (i < 0 || i >= items.Count) { ctx.Fail($"Equipped {s.Name}: index {i} is outside Items (0-{items.Count - 1})"); continue; }
                    var it = items[i];
                    var need = s.Kind switch { Ds2EquipKind.Hand => ItemCategory.Weapon, Ds2EquipKind.Armor => ItemCategory.Armor, Ds2EquipKind.Ammo => ItemCategory.Ammo, _ => ItemCategory.Ring };
                    if (it.InBox) ctx.Fail($"Equipped {s.Name}: Items[{i}] is in the item box; a boxed item cannot be equipped");
                    else if (it.Cat != need) ctx.Fail($"Equipped {s.Name}: Items[{i}] is {it.Cat} {it.Id}, the slot takes {need}");
                    else if (s.Kind == Ds2EquipKind.Armor && it.Id % 100 != s.Piece) ctx.Fail($"Equipped {s.Name}: armor {it.Id} is not a {s.Name.ToLowerInvariant()} piece (id ends in {it.Id % 100:D2})");
                }
                foreach (var g in plannedSlots.GroupBy(x => x.Item).Where(g => g.Count() > 1))
                    ctx.Fail($"Items[{g.Key}] is equipped in {string.Join(" and ", g.Select(x => x.Slot.Name))}; one piece can fill one slot");
                var rings = plannedSlots.Where(x => x.Slot.Kind == Ds2EquipKind.Ring && x.Item >= 0 && x.Item < items.Count).Select(x => items[x.Item].Id / 10).ToList();
                if (rings.Count != rings.Distinct().Count())
                    ctx.Warnings.Add("two equipped rings share a base ring (only the +N differs); the game may not allow it (in-game check)");
                if (plannedSlots.Any(x => x.Slot.Kind == Ds2EquipKind.Hand))
                    ctx.Warnings.Add("weapon stat requirements, two-handing and equip load are not checked by the writer (the game applies them)");
            }
        }
        if (ctx.Problems.Count > problemsBefore) return (null, null, null);

        // ---- match plan items to the records the slot holds
        var claimed = new HashSet<Rec>();
        void Claim(PItem it, Rec r) { it.Rec = r; claimed.Add(r); }
        foreach (var (s, i) in plannedSlots) // 1: the record already in the slot the plan equips the item into
        {
            ushort idx = tab[s.TablePos];
            if (idx != 0xFFFF && items[i].Rec == null && byGlobal.TryGetValue(idx, out var r) && r.Id == items[i].Id && !claimed.Contains(r)) Claim(items[i], r);
        }
        var equippedRecs = tab.Where(t => t != 0xFFFF).Select(t => byGlobal[t]).ToHashSet();
        foreach (var it in items.Where(x => x.Rec == null)) // 2: a currently equipped record of the same id
        {
            var r = all.FirstOrDefault(r => r.Id == it.Id && !claimed.Contains(r) && equippedRecs.Contains(r));
            if (r != null) Claim(it, r);
        }
        // With ReplaceStorage a record in the right place (bag or item box) first; the flag is set below either way.
        if (plan.ReplaceStorage)
            foreach (var it in items.Where(x => x.Rec == null)) // 3a: same id and place, same upgrade and infusion
            {
                var r = all.FirstOrDefault(r => r.Id == it.Id && r.InBox == it.InBox && !claimed.Contains(r) && Same(ToPlanned(r), it));
                if (r != null) Claim(it, r);
            }
        foreach (var it in items.Where(x => x.Rec == null)) // 3: same id, same upgrade and infusion
        {
            var r = all.FirstOrDefault(r => r.Id == it.Id && !claimed.Contains(r) && Same(ToPlanned(r), it) && (!plan.ReplaceStorage || r.InBox == it.InBox));
            if (r != null) Claim(it, r);
        }
        if (plan.ReplaceStorage)
            foreach (var it in items.Where(x => x.Rec == null)) // 3b: same id and place
            {
                var r = all.FirstOrDefault(r => r.Id == it.Id && r.InBox == it.InBox && !claimed.Contains(r));
                if (r != null) Claim(it, r);
            }
        foreach (var it in items.Where(x => x.Rec == null)) // 4: same id
        {
            var r = all.FirstOrDefault(r => r.Id == it.Id && !claimed.Contains(r));
            if (r != null) Claim(it, r);
        }
        var autoKept = keys.Where(r => IsGesture(r.Id) && !claimed.Contains(r)).ToList();
        if (_opt.ItemTypes is { } types && autoKept.Where(r => !types.ContainsKey(r.Id)).ToList() is { Count: > 0 } foreign)
        {
            autoKept.RemoveAll(foreign.Contains);
            ctx.Warnings.Add($"displaced: {foreign.Count} gesture record(s) not in the Collection's DS2 ({string.Join(", ", foreign.Select(r => r.Id))}) leave the slot");
        }
        if (autoKept.Count > 0) ctx.Warnings.Add($"{autoKept.Count} gesture(s) not in the plan were kept (gestures are learned, not carried): {string.Join(", ", autoKept.Select(r => r.Id))}");
        var removed = all.Where(r => !claimed.Contains(r) && !autoKept.Contains(r)).ToList();

        // ---- edit reused records, build new ones
        foreach (var it in items)
        {
            string what = $"Items[{it.Index}] ({it.Cat} {it.Id})";
            if (it.Rec != null)
            {
                var r = it.Rec;
                var cur = ToPlanned(r);
                if (Stackable(it.Cat) && cur.Quantity != it.Qty)
                {
                    if (r.B[10] != 0 || r.B[11] != 0 || U16(r.B, L.RecCount) == 0)
                        ctx.Fail($"{what}: record +8 is not a plain count ({Convert.ToHexString(r.B, 8, 4)}: Estus charges or an f32 durability), so its quantity is not changed by the writer");
                    else BitConverter.TryWriteBytes(r.B.AsSpan(L.RecCount), (ushort)it.Qty);
                }
                if (it.Cat is ItemCategory.Weapon or ItemCategory.Armor) r.B[L.RecUpgrade] = (byte)it.Upgrade;
                if (it.Cat == ItemCategory.Weapon) r.B[L.RecInfusion] = it.Infusion;
                // The item box flag (ReplaceStorage; else the record keeps its own, as before the box was decoded).
                if (plan.ReplaceStorage) r.B[L.RecInBox] = it.InBox ? (byte)1 : (byte)0;
                continue;
            }
            var n = new Rec();
            BitConverter.TryWriteBytes(n.B.AsSpan(0), it.Id);
            var same = fileRecs.Where(x => x.Id == it.Id).ToList();
            switch (it.Cat)
            {
                case ItemCategory.Goods or ItemCategory.Ammo or ItemCategory.Other:
                    BitConverter.TryWriteBytes(n.B.AsSpan(L.RecCount), (uint)it.Qty);
                    if (it.Id is >= 60_155_000 and < 60_155_100 or 60_156_000) ctx.Fail($"{what}: the Estus Flask record holds its charges in +10/+11 and an unverified byte +12; the writer only keeps an Estus Flask the slot already has");
                    break;
                case ItemCategory.Spell:
                    // +8 is the casts left (u32: a Soul Arrow record holds 30, its DS2 casts). A spell no slot holds yet starts
                    // with 1 cast; resting at a bonfire refills it to what the game's params and attunement give.
                    if (same.Count == 0) { BitConverter.TryWriteBytes(n.B.AsSpan(L.RecCount), 1u); ctx.Warnings.Add($"{what}: new spell, written with 1 cast left (no slot of this file holds it to copy from); rest at a bonfire to refill it"); break; }
                    Array.Copy(same[0].B, 8, n.B, 8, 4);
                    break;
                default: // weapon, armor, ring: f32 durability
                    var durs = same.Select(x => BitConverter.ToSingle(x.B, L.RecCount)).Where(f => float.IsFinite(f) && f is > 0 and < 10000).ToList();
                    var table = _opt.Durability ?? (_opt.UseDefaultParamTables ? Ds2ParamTables.Default?.Durability : null);
                    float? full = table != null && table.TryGetValue(it.Id, out var fd) ? fd : null;
                    float? d = full ?? (durs.Count > 0 ? durs.Max() : _opt.NewItemDurability);
                    if (d == null) { ctx.Fail($"{what}: no slot of this file holds this item, so its durability is unknown (Ds2WriterOptions.NewItemDurability is null)"); break; }
                    if (full == null && durs.Count == 0) ctx.Warnings.Add($"{what}: durability {d} is a placeholder (no record of this id in the file); rest at a bonfire to restore it");
                    BitConverter.TryWriteBytes(n.B.AsSpan(L.RecCount), d.Value);
                    break;
            }
            if (it.Cat is ItemCategory.Weapon or ItemCategory.Armor) n.B[L.RecUpgrade] = (byte)it.Upgrade;
            if (it.Cat == ItemCategory.Weapon) n.B[L.RecInfusion] = it.Infusion;
            if (it.InBox) n.B[L.RecInBox] = 1;
            var where = same.FirstOrDefault();
            n.Key = KeyByType(it.Id) ?? GoesToKeyList(it.Id, where?.Key);
            if (n.Key && it.InBox) ctx.Fail($"{what}: a key-list item; the item box is in the main list only");
            it.Rec = n;
        }
        if (ctx.Problems.Count > problemsBefore) return (null, null, null);

        // ---- new lists: kept records in their old order, then new ones in plan order
        var keep = claimed.Concat(autoKept).ToHashSet();
        // A kept record goes to the list its item type says: the game files it by type on load, so one in the other list
        // (written before the type table, or by another editor) corrupts the inventory.
        foreach (var r in all.Where(keep.Contains))
            if (KeyByType(r.Id) is bool k && k != r.Key)
            {
                r.Key = k;
                ctx.Warnings.Add($"moved: record {r.Id} was in the {(k ? "main" : "key")} list; its item type ({Ds2ItemTypes.RelativePath}) files it in the {(k ? "key" : "main")} list");
            }
        var newMain = all.Where(r => keep.Contains(r) && !r.Key).Concat(items.Select(x => x.Rec!).Where(r => r.OldPos < 0 && !r.Key)).ToList();
        var newKey = keys.Concat(main).Where(r => keep.Contains(r) && r.Key).Concat(items.Select(x => x.Rec!).Where(r => r.OldPos < 0 && r.Key)).ToList();
        int mainCap = Math.Min(_opt.MainListCapacity, L.InventoryCapacity);
        if (newMain.Count > mainCap) ctx.Fail($"{newMain.Count} items for the main inventory list, which holds {mainCap}");
        if (newKey.Count > L.KeyInventoryCapacity) ctx.Fail($"{newKey.Count} items for the key list, which holds {L.KeyInventoryCapacity}");
        if (ctx.Problems.Count > problemsBefore) return (null, null, null);
        for (int i = 0; i < newMain.Count; i++) newMain[i].NewPos = i;
        for (int i = 0; i < newKey.Count; i++) newKey[i].NewPos = i;

        // ---- equip table and id array
        var planFor = plannedSlots.ToDictionary(x => x.Slot.TablePos, x => items[x.Item].Rec!);
        var unequipped = new List<string>();
        foreach (var s in Ds2EquipTable.Slots)
        {
            ushort old = tab[s.TablePos];
            ushort idx = old;
            uint id = U32(chr0, s.IdOffset);
            // ammo slots are planned only when the plan gives that array (arrows: Arrow1-2, bolts: Bolt1-2); a null in it empties the slot
            bool planned = e != null && (s.Kind is Ds2EquipKind.Hand or Ds2EquipKind.Armor or Ds2EquipKind.Ring
                || (s.Kind == Ds2EquipKind.Ammo && (s.Piece < 2 ? e.Arrows : e.Bolts) != null));
            if (planned)
            {
                if (planFor.TryGetValue(s.TablePos, out var r)) { idx = (ushort)r.NewGlobal; id = s.EquipId(r.Id); }
                else if (old != 0xFFFF) { idx = 0xFFFF; id = s.EmptyId; }
            }
            else if (old != 0xFFFF)
            {
                var r = byGlobal[old];
                if (keep.Contains(r)) idx = (ushort)r.NewGlobal;
                else { idx = 0xFFFF; id = s.EmptyId; unequipped.Add($"{s.Name} ({r.Id})"); }
            }
            BitConverter.TryWriteBytes(chr.AsSpan(L.EquipIndexTable + 2 * s.TablePos), idx);
            BitConverter.TryWriteBytes(chr.AsSpan(s.IdOffset), id);
        }
        if (unequipped.Count > 0) ctx.Warnings.Add($"removed items were unequipped: {string.Join(", ", unequipped)}");
        for (int g = 0; g < L.GestureIndexCount; g++)
        {
            ushort old = gest[g];
            if (old == 0xFFFF) continue;
            var r = byGlobal[old];
            BitConverter.TryWriteBytes(chr.AsSpan(L.GestureIndexTable + 2 * g), keep.Contains(r) ? (ushort)r.NewGlobal : (ushort)0xFFFF);
        }

        // ---- records
        foreach (var (list, start, cap) in new[] { (newMain, L.InventoryStart, L.InventoryCapacity), (newKey, L.KeyInventoryStart, L.KeyInventoryCapacity) })
        {
            chr.AsSpan(start, cap * L.RecordSize).Clear();
            foreach (var r in list) r.B.CopyTo(chr, start + r.NewPos * L.RecordSize);
        }
        int added = items.Count(x => x.Rec!.OldPos < 0);
        ctx.Checks.Add($"inventory rebuilt: {newMain.Count} main + {newKey.Count} key records ({claimed.Count} kept from the slot, {added} new, {removed.Count} removed, {autoKept.Count} gestures kept)");
        return (items, newMain, newKey);
    }

    /// <summary>The list <paramref name="id"/>'s item type files it in (true = key list), from <see cref="Ds2WriterOptions.ItemTypes"/>;
    /// null when there is no table or it does not list the id.</summary>
    bool? KeyByType(int id) => _opt.ItemTypes is { } t && t.TryGetValue(id, out byte c) ? c == Ds2ItemTypes.KeyCate : null;

    static bool Same(PlannedItem cur, PItem it) =>
        cur.Upgrade == it.Upgrade && (ParseInfusion(cur.Infusion, out byte b) ? b : (byte)255) == it.Infusion;

    static bool ParseInfusion(string? s, out byte id)
    {
        id = 0;
        if (string.IsNullOrEmpty(s)) return true;
        for (int i = 0; i < Ds2SaveReader.InfusionNames.Count; i++)
            if (string.Equals(s, Ds2SaveReader.InfusionNames[i], StringComparison.OrdinalIgnoreCase)) { id = (byte)i; return true; }
        if (s.StartsWith("Unknown(") && s.EndsWith(')') && byte.TryParse(s[8..^1], out id)) return true;
        return false;
    }

    // =====================================================================================================================
    // last-played slot

    static void ApplyLastPlayed(int slot, Ds2SaveFile file, byte[] h0, byte[] h22, Ctx ctx)
    {
        // Inferred, no source: u32 at Data List block + 0x20, the u32 before the slot count (10). Michael's save reads 1 (slot 2,
        // ACHILLES, the most-played character, last edited and then loaded, since the game re-saved its bonfire table); the
        // alfizari sample reads 5 (slot 6 "final test", its last-created character). Both copies agree on both saves.
        int a0 = L.SummaryBlock + L.SummaryBlockLastSlot, a22 = L.Summary2Block + L.SummaryBlockLastSlot;
        foreach (var (data, blk, name) in new[] { (h0, L.SummaryBlock, L.HeaderEntry), (h22, L.Summary2Block, L.Header2Entry) })
            if (BitConverter.ToUInt32(data, blk) != 4 || BitConverter.ToUInt32(data, blk + 8) != 0x1370 || BitConverter.ToUInt32(data, blk + 0x24) != L.SlotCount)
            { ctx.Fail($"MakeLastPlayed: {name} Data List block header is not (4, *, 0x1370) with slot count 10 at +0x24; the last-slot field cannot be located"); return; }
        uint v0 = BitConverter.ToUInt32(h0, a0), v22 = BitConverter.ToUInt32(h22, a22);
        if (v0 != v22) { ctx.Fail($"MakeLastPlayed: the two copies of the last-slot field disagree ({v0} / {v22}); refusing"); return; }
        if (v0 >= L.SlotCount) { ctx.Fail($"MakeLastPlayed: the last-slot field reads {v0}, not a slot index 0-9; refusing"); return; }
        if (!Ds2SaveReader.IsSlotOccupied(file, (int)v0 + 1)) ctx.Warnings.Add($"MakeLastPlayed: the field named slot {v0 + 1}, which is empty");
        BitConverter.TryWriteBytes(h0.AsSpan(a0), (uint)(slot - 1));
        BitConverter.TryWriteBytes(h22.AsSpan(a22), (uint)(slot - 1));
        ctx.Warnings.Add($"MakeLastPlayed: wrote {slot - 1} (0-based slot index) to {L.HeaderEntry}+0x{a0:X} and {L.Header2Entry}+0x{a22:X} (was {v0}). Location inferred from two saves, no source: needs an in-game check that Continue loads slot {slot}");
    }

    // =====================================================================================================================
    // attunement (docs/research/ds2-attunement.md)

    // Spell k is the u32 id at +0x208 + 4k and the u16 global record index at index-table position 28 + k, packed from the
    // first; empty = (-1, 0xFFFF). Observed game-written: Michael's Sorcerer (Soul Arrow) and the alfizari sample (4 spells,
    // Sunlight Blade twice from two records). The selected-spell byte is set to 0 when it does not point at an attuned spell.
    static readonly Ds2EquipSlot[] SpellSlots = [.. Ds2EquipTable.Slots.Where(s => s.Kind == Ds2EquipKind.Spell)];

    void CheckAttunedIds(IReadOnlyList<int> spells, Ctx ctx)
    {
        if (spells.Count > L.EquipSpellCount) ctx.Fail($"Attuned lists {spells.Count} spells; DS2 has {L.EquipSpellCount} attunement records");
        foreach (var g in spells.GroupBy(x => x).Where(g => g.Count() > 1))
            ctx.Fail($"Attuned lists spell {g.Key} {g.Count()} times (the game can attune two records of one spell; WritePlan lists ids, so once)");
        foreach (int id in spells.Distinct())
        {
            if (Ds2ItemNames.Categorize(id) != ItemCategory.Spell) ctx.Fail($"Attuned: {id} is not a DS2 spell id (31M-39.99M)");
            else if (_names.Get(id) == null && !(_opt.AllowModIds && IsModRange(ItemCategory.Spell, id, _opt.ItemTypes)))
                ctx.Fail($"Attuned: {id} is not a spell of the DS2S row names{(_opt.AllowModIds ? " nor of the Collection's DS2 pack" : " (mod ids not allowed by the options)")}");
        }
    }

    /// <summary>Rewrites the 14 spell slots of <paramref name="chr"/> (inventory already final) to <paramref name="spells"/>.</summary>
    void ApplyAttunement(IReadOnlyList<int> spells, byte[] chr, Ctx ctx)
    {
        int before = ctx.Problems.Count;
        var held = new Dictionary<int, int>();   // main-list position -> id, after the write (spells are main-list items)
        for (int p = 0; p < L.InventoryCapacity; p++)
        {
            int id = BitConverter.ToInt32(chr, L.InventoryStart + L.RecordSize * p);
            if (id is not (0 or -1)) held[p] = id;
        }
        var current = SpellSlots.Select(s => (int)U16(chr, L.EquipIndexTable + 2 * s.TablePos)).ToList();
        foreach (var s in SpellSlots)
        {
            int idx = current[s.Piece];
            uint eq = U32(chr, s.IdOffset);
            if (idx == 0xFFFF ? !s.IsEmptyId(eq) : !held.TryGetValue(idx, out int hid) || hid != (int)eq)
                ctx.Fail($"Attuned: {s.Name} holds id {(int)eq} and index 0x{idx:X}, which do not match; layout unknown");
        }
        if (ctx.Problems.Count > before) return;

        // each spell takes the record its id already has in a spell slot, else the first held record of that id
        var chosen = new List<int>();
        foreach (int id in spells)
        {
            int pos = current.FirstOrDefault(i => i != 0xFFFF && held.GetValueOrDefault(i) == id && !chosen.Contains(i), -1);
            if (pos < 0) pos = held.Where(x => x.Value == id && !chosen.Contains(x.Key)).Select(x => x.Key).DefaultIfEmpty(-1).Min();
            if (pos < 0) { ctx.Fail($"Attuned: spell {id} ({_names.Get(id) ?? "unnamed"}) is not held after the write; a spell must be in the inventory to be attuned"); continue; }
            chosen.Add(pos);
        }
        if (ctx.Problems.Count > before) return;

        for (int k = 0; k < SpellSlots.Length; k++)
        {
            var s = SpellSlots[k];
            BitConverter.TryWriteBytes(chr.AsSpan(L.EquipIndexTable + 2 * s.TablePos), k < chosen.Count ? (ushort)chosen[k] : (ushort)0xFFFF);
            BitConverter.TryWriteBytes(chr.AsSpan(s.IdOffset), k < chosen.Count ? (uint)spells[k] : s.EmptyId);
        }
        // An empty list keeps the byte (0 stays 0, as on characters that unattuned everything; 0xFF stays 0xFF).
        if (spells.Count > 0 && chr[L.SelectedSpell] >= spells.Count) chr[L.SelectedSpell] = 0;

        int atn = U16(chr, L.Attunement), slots = Planner.GameRules.AttunementSlots(Game.Ds2, atn);
        if (spells.Count > slots)
            ctx.Warnings.Add($"Attuned: {spells.Count} spells at ATN {atn}, which gives {slots} slot(s) without the Southern Ritual Band or Black Witch Hat, and some spells take more than one; how the game treats too many is unknown (in-game check)");
        ctx.Checks.Add($"attunement: {spells.Count} spell(s) packed into the 14 spell slots, each pointing at a held record of its id; selected spell {chr[L.SelectedSpell]}");
    }

    void VerifyAttunement(byte[] c, GameCharacter g, IReadOnlyList<int> spells, Ctx ctx)
    {
        int before = ctx.Problems.Count;
        for (int k = 0; k < SpellSlots.Length; k++)
        {
            var s = SpellSlots[k];
            ushort idx = U16(c, L.EquipIndexTable + 2 * s.TablePos);
            uint eq = U32(c, s.IdOffset);
            if (k >= spells.Count) { if (idx != 0xFFFF || eq != s.EmptyId) ctx.Fail($"re-read: {s.Name} should be empty, holds ({(int)eq}, 0x{idx:X})"); continue; }
            int off = Ds2EquipTable.RecordOffset(idx);
            if (eq != (uint)spells[k] || idx >= L.InventoryCapacity || BitConverter.ToInt32(c, off) != spells[k])
                ctx.Fail($"re-read: {s.Name} holds ({(int)eq}, 0x{idx:X}), planned spell {spells[k]}");
        }
        var got = (g.Equipped?.Spells ?? []).Where(x => x != null).Select(x => x!.Value).ToList();
        if (!got.SequenceEqual(spells)) ctx.Fail($"re-read: the reader's attuned spells {string.Join(",", got)} != Attuned {string.Join(",", spells)}");
        if (spells.Count > 0 && c[L.SelectedSpell] >= spells.Count) ctx.Fail($"re-read: selected spell {c[L.SelectedSpell]} is outside the {spells.Count} attuned");
        if (ctx.Problems.Count == before) ctx.Checks.Add($"re-read attunement: {spells.Count} spell(s) in order, each on a held record of its id, the rest empty");
    }

    // =====================================================================================================================
    // allowed byte ranges

    static List<(int Start, int End, string What)> CharacterAllowed(WritePlan plan)
    {
        var a = new List<(int, int, string)>();
        if (plan.Stats != null) { a.Add((L.Stats, L.Stats + 18, "attributes")); a.Add((L.SoulLevel, L.SoulLevel + 4, "soul level")); }
        if (plan.Souls != null) a.Add((L.Souls, L.SoulMemory2 + 4, "souls + soul memory"));
        if (plan.Name != null) a.Add((L.Name, L.Name + 2 * 17, "name"));
        if (plan.Humanity != null) a.Add((Saves.HumanityReader.Ds2HollowLevel, Saves.HumanityReader.Ds2HollowLevel + 1, "hollowing"));
        if (plan.Spawn != null) { a.Add((L.Position, L.Map + 4, "spawn position, facing, map")); a.Add((L.SpotMap, L.SpotAngle + 4, "spawn spot block")); }
        if (plan.Items != null)
        {
            a.Add((L.EquipIdsStart, L.EquipIdsStart + L.EquipIdsLength, "equip ids"));
            a.Add((L.InventoryStart, L.InventoryEnd, "main inventory"));
            a.Add((L.KeyInventoryStart, L.KeyInventoryEnd, "key inventory"));
            a.Add((L.EquipIndexTable, L.GestureIndexTable + 2 * L.GestureIndexCount, "equip index table"));
        }
        if (plan.Attuned != null)
        {
            var first = SpellSlots[0];
            a.Add((L.EquipSpells, L.EquipSpells + 4 * L.EquipSpellCount, "attuned spell ids"));
            a.Add((L.EquipIndexTable + 2 * first.TablePos, L.EquipIndexTable + 2 * (first.TablePos + L.EquipSpellCount), "spell index entries"));
            a.Add((L.SelectedSpell, L.SelectedSpell + 1, "selected spell"));
        }
        return a;
    }

    static List<(int Start, int End, string What)> SummaryAllowed(int block, int rec, bool spawn = false) =>
    [
        .. (spawn ? new[] { (rec + L.SumMap, rec + L.SumMap + 4, "summary map") } : []),
        (rec + L.SumStats, rec + L.SumStats + 18, "summary attributes"),
        (rec + L.SumName, rec + L.SumPlayTime, "summary name"),
        (rec + L.SumSoulLevel, rec + L.SumSoulLevel + 2, "summary soul level"),
        (rec + L.SummaryEquipMirror, rec, "summary equip ids"),
        (block + L.SummaryBlockLastSlot, block + L.SummaryBlockLastSlot + 4, "last-played slot"),
    ];

    static bool RegionsOk(byte[] before, byte[] after, List<(int Start, int End, string What)> allowed, string entry, Ctx ctx)
    {
        if (before.Length != after.Length) return ctx.Fail($"{entry}: plaintext length changed");
        for (int i = ByteDiff.NextDifference(before, after, 0); i >= 0; i = ByteDiff.NextDifference(before, after, i + 1))
        {
            if (!allowed.Any(r => i >= r.Start && i < r.End))
                return ctx.Fail($"{entry}: byte +0x{i:X} changed outside every range this plan may touch (internal error; nothing written)");
        }
        return true;
    }

    // =====================================================================================================================
    // verification of the written file

    void Verify(string tmp, byte[] inputRaw, byte[] output, List<(int Offset, int Length)> changedSpans, Ds2SaveFile input,
        Dictionary<string, byte[]> edited, WritePlan plan, List<PItem>? items, List<Rec>? newMain, List<Rec>? newKey,
        GameCharacter before, Ctx ctx)
    {
        byte[] back = File.ReadAllBytes(tmp);
        if (!back.AsSpan().SequenceEqual(output)) { ctx.Fail("re-read: the file on disk differs from the bytes written"); return; }
        if (back.Length != inputRaw.Length) ctx.Fail("re-read: file length changed");
        int outside = 0;
        if (back.Length == inputRaw.Length)
            outside = ByteDiff.CountOutside(inputRaw, back, changedSpans.Select(s => ((long)s.Offset, (long)s.Offset + s.Length)));
        else
            for (int i = 0; i < back.Length; i++)
                if (back[i] != inputRaw[i] && !changedSpans.Any(s => i >= s.Offset && i < s.Offset + s.Length)) outside++;
        if (outside > 0) ctx.Fail($"re-read: {outside} bytes differ outside the re-encrypted entries");
        else ctx.Checks.Add($"raw file: same length; every byte outside the {changedSpans.Count} re-encrypted entr{(changedSpans.Count == 1 ? "y" : "ies")} is identical");

        Ds2SaveFile outFile;
        try { outFile = Ds2SaveFile.Parse(back, tmp); }
        catch (InvalidDataException e) { ctx.Fail("re-read: " + e.Message); return; }
        foreach (var p in outFile.Problems) ctx.Fail("re-read container: " + p);
        var outBox = Ds2SaveContainer.Locate(back);
        foreach (var p in outBox.Problems) ctx.Fail("re-read container: " + p);
        int same = 0;
        foreach (var name in input.EntryNames)
        {
            byte[] want = edited.TryGetValue(name, out var e) ? e : input.Entry(name)!;
            byte[]? got = outFile.Entry(name);
            if (got == null || !got.AsSpan().SequenceEqual(want)) ctx.Fail($"re-read: {name} does not decrypt to the {(ctx.Changed.Contains(name) ? "plaintext the writer built" : "input's plaintext")}");
            else if (!ctx.Changed.Contains(name)) same++;
            if (!ctx.Changed.Contains(name) && outBox.Blobs.TryGetValue(name, out var b) && !back.AsSpan(b.Offset, b.Length).SequenceEqual(inputRaw.AsSpan(b.Offset, b.Length)))
                ctx.Fail($"re-read: untouched entry {name} is not byte-identical");
            if (ctx.Changed.Contains(name) && outBox.Blobs.TryGetValue(name, out var c) && !back.AsSpan(c.Offset + 16, 16).SequenceEqual(inputRaw.AsSpan(c.Offset + 16, 16)))
                ctx.Fail($"re-read: {name} lost its IV");
        }
        if (ctx.Problems.Count > 0) return;
        ctx.Checks.Add($"re-read container: every MD5 valid; {same} untouched entries byte-identical (encrypted and decrypted); {ctx.Changed.Count} edited entries decrypt to exactly the built plaintext and keep their IV");

        // ---- the reader's view
        var reader = new Ds2SaveReader(_names);
        GameCharacter? got1 = reader.ReadSlot(outFile, plan.Slot);
        if (got1 == null) { ctx.Fail($"re-read: slot {plan.Slot} reads as empty"); return; }
        var g = got1;
        if (plan.Name != null && g.Name != plan.Name) ctx.Fail($"re-read: name \"{g.Name}\", planned \"{plan.Name}\"");
        if (plan.Name != null && g.Warnings.Any(w => w.StartsWith("name \""))) ctx.Fail("re-read: the summary name differs from the character name");
        if (plan.Stats != null)
        {
            var names = StatTranslator.StatNames(Game.Ds2);
            for (int k = 0; k < 9; k++)
            {
                int v = g.Stats.First(s => s.Key == names[k]).Value;
                if (v != plan.Stats[k]) ctx.Fail($"re-read: {names[k]} {v}, planned {plan.Stats[k]}");
            }
            if (g.SoulLevel != plan.Stats.Sum() - 53) ctx.Fail($"re-read: SL {g.SoulLevel} != sum - 53");
            if (g.Warnings.Any(w => w.StartsWith("Data List summary attributes"))) ctx.Fail("re-read: summary attributes differ from the character's");
            foreach (var (entry, data, rec) in new[] { (L.HeaderEntry, outFile.Header!, L.SummaryBase), (L.Header2Entry, outFile.Entry(L.Header2Entry)!, L.Summary2Base) })
            {
                int r = rec + L.SummaryStride * (plan.Slot - 1);
                if (U16(data, r + L.SumSoulLevel) != g.SoulLevel) ctx.Fail($"re-read: {entry} summary SL differs");
                if (!data.AsSpan(r + L.SumStats, 18).SequenceEqual(outFile.Character(plan.Slot)!.AsSpan(L.Stats, 18))) ctx.Fail($"re-read: {entry} summary attributes differ");
            }
        }
        if (plan.Souls != null)
        {
            if (g.Souls != plan.Souls) ctx.Fail($"re-read: souls {g.Souls}, planned {plan.Souls}");
            byte[] c = outFile.Character(plan.Slot)!;
            if (U32(c, L.SoulMemory1) < g.Souls || U32(c, L.SoulMemory2) < g.Souls) ctx.Fail("re-read: a soul-memory counter is below the souls held");
            if (g.SoulMemory < before.SoulMemory) ctx.Fail("re-read: soul memory went down");
        }
        if (items != null) VerifyItems(outFile, g, plan, items, newMain!, newKey!, ctx);
        if (plan.Attuned != null) VerifyAttunement(outFile.Character(plan.Slot)!, g, plan.Attuned, ctx);
        if (plan.Spawn is { } spawn)
        {
            var at = ReadSpawn(outFile.Character(plan.Slot)!);
            byte[]? w = outFile.Entry(L.WorldEntry(plan.Slot));
            bool lastOk = w != null && BitConverter.ToUInt16(w, L.LastBonfire + 2) == spawn.SaveId;
            if (at is not { } a || a.Map != spawn.MapId || a.SpotMap != spawn.MapId || a.X != spawn.X || a.Y != spawn.Y || a.Z != spawn.Z
                || MathF.Abs(a.Angle - spawn.AngleRad) > 1e-4f || !lastOk)
                ctx.Fail($"re-read: spawn planned {spawn}, read back {(at is { } r ? $"0x{r.Map:X8} ({r.X}, {r.Y}, {r.Z}) facing {r.Angle}" : "an unrecognised block")}, last bonfire {(lastOk ? "ok" : "wrong")}");
            else ctx.Checks.Add($"re-read: spawn {spawn}");
        }
        if (plan.Humanity is { HollowLevel: int wantHollow })
        {
            var h = Saves.HumanityReader.ReadDs2(outFile, plan.Slot);
            if (h?.HollowLevel != wantHollow) ctx.Fail($"re-read: hollowing {h?.HollowLevel}, planned {wantHollow}");
            else ctx.Checks.Add($"re-read: hollowing {wantHollow} ({h.Label})");
        }
        if (plan.MakeLastPlayed)
        {
            uint v0 = BitConverter.ToUInt32(outFile.Header!, L.SummaryBlock + L.SummaryBlockLastSlot);
            uint v22 = BitConverter.ToUInt32(outFile.Entry(L.Header2Entry)!, L.Summary2Block + L.SummaryBlockLastSlot);
            if (v0 != plan.Slot - 1 || v22 != plan.Slot - 1) ctx.Fail($"re-read: last-slot field {v0}/{v22}, planned {plan.Slot - 1}");
        }
        // every other slot reads exactly as before
        var opts = new JsonSerializerOptions { WriteIndented = false };
        int others = 0;
        for (int s = 1; s <= L.SlotCount; s++)
        {
            if (s == plan.Slot) continue;
            string a = JsonSerializer.Serialize(reader.ReadSlot(input, s), opts), b = JsonSerializer.Serialize(reader.ReadSlot(outFile, s), opts);
            if (a != b) ctx.Fail($"re-read: slot {s} reads differently after the write");
            else others++;
        }
        if (ctx.Problems.Count == 0)
            ctx.Checks.Add($"re-read with Ds2SaveReader: every planned field matches; the other {others} slots read exactly as before");
    }

    void VerifyItems(Ds2SaveFile outFile, GameCharacter g, WritePlan plan, List<PItem> items, List<Rec> newMain, List<Rec> newKey, Ctx ctx)
    {
        static string K(ItemCategory c, int id, int q, int u, string? inf, bool box = false) =>
            $"{(box ? "box " : "")}{c}:{id}:x{q}:+{u}:{(string.IsNullOrEmpty(inf) || inf == "Normal" ? "" : inf)}";
        // The plan's infusion as the reader names it (review fix: "fire" was accepted, written as Fire, then failed this check).
        static string? InfName(byte b) => b == 0 ? null : b < Ds2SaveReader.InfusionNames.Count ? Ds2SaveReader.InfusionNames[b] : $"Unknown({b})";
        // Without ReplaceStorage a kept record keeps its own box flag: compare without the place then.
        bool place = plan.ReplaceStorage;
        var want = items.Select(x => K(x.Cat, x.Id, Stackable(x.Cat) ? x.Qty : 1, x.Cat is ItemCategory.Weapon or ItemCategory.Armor ? x.Upgrade : 0, x.Cat == ItemCategory.Weapon ? InfName(x.Infusion) : null, place && x.InBox)).ToList();
        var keptGestures = newKey.Where(r => IsGesture(r.Id) && !items.Any(x => ReferenceEquals(x.Rec, r))).Select(r => K(ItemCategory.Other, r.Id, Math.Max(1, (int)U16(r.B, 8)), 0, null));
        want.AddRange(keptGestures);
        var got = g.Inventory.Select(x => K(x.Category, x.Id, x.Quantity, x.Upgrade, x.Infusion, place && x.InStorage)).ToList();
        var missing = Diff(want, got); var extra = Diff(got, want);
        if (missing.Count > 0 || extra.Count > 0)
            ctx.Fail($"re-read inventory differs from the plan: missing [{string.Join(", ", missing.Take(8))}] extra [{string.Join(", ", extra.Take(8))}]");

        byte[] c = outFile.Character(plan.Slot)!;
        int mainCount = Enumerable.Range(0, L.InventoryCapacity).Count(p => c.AsSpan(L.InventoryStart + 16 * p, 16).ContainsAnyExcept((byte)0));
        int keyCount = Enumerable.Range(0, L.KeyInventoryCapacity).Count(p => c.AsSpan(L.KeyInventoryStart + 16 * p, 16).ContainsAnyExcept((byte)0));
        if (mainCount != newMain.Count || keyCount != newKey.Count) ctx.Fail("re-read: record counts differ from the rebuilt lists");
        for (int i = 0; i < newMain.Count; i++) if (!c.AsSpan(L.InventoryStart + 16 * i, 16).SequenceEqual(newMain[i].B)) ctx.Fail($"re-read: main record {i} differs");
        for (int i = 0; i < newKey.Count; i++) if (!c.AsSpan(L.KeyInventoryStart + 16 * i, 16).SequenceEqual(newKey[i].B)) ctx.Fail($"re-read: key record {i} differs");

        // every record of the written slot is an item of the Collection's DS2, in the list its type says
        if (_opt.ItemTypes is { } types)
        {
            var bad = new List<string>();
            foreach (var (key, start, cap) in new[] { (false, L.InventoryStart, L.InventoryCapacity), (true, L.KeyInventoryStart, L.KeyInventoryCapacity) })
                for (int p = 0; p < cap; p++)
                {
                    var span = c.AsSpan(start + L.RecordSize * p, L.RecordSize);
                    if (!span.ContainsAnyExcept((byte)0)) continue;
                    int id = BitConverter.ToInt32(span);
                    if (!types.TryGetValue(id, out byte cate)) bad.Add($"{id} (not in the table)");
                    else if ((cate == Ds2ItemTypes.KeyCate) != key) bad.Add($"{id} (type {cate} in the {(key ? "key" : "main")} list)");
                }
            if (bad.Count > 0) ctx.Fail($"re-read: {bad.Count} record(s) are not items of the Collection's DS2 or sit in the wrong list: {string.Join(", ", bad.Take(8))}");
            else ctx.Checks.Add($"re-read: every record is an item of the Collection's DS2 pack, in the list its type says ({Ds2ItemTypes.RelativePath})");
        }

        // the equip table must validate again, and planned slots must hold exactly the planned records
        foreach (var s in Ds2EquipTable.Slots)
        {
            ushort idx = U16(c, L.EquipIndexTable + 2 * s.TablePos);
            uint eq = U32(c, s.IdOffset);
            if (idx == 0xFFFF) { if (!s.IsEmptyId(eq)) ctx.Fail($"re-read: {s.Name} empty in the table but id {eq} stored"); continue; }
            int off = Ds2EquipTable.RecordOffset(idx);
            if (off < 0 || BitConverter.ToInt32(c, off) != s.RecordId(eq)) ctx.Fail($"re-read: {s.Name} index 0x{idx:X} does not hold id {s.RecordId(eq)}");
        }
        for (int k = 0; k < L.GestureIndexCount; k++)
        {
            ushort idx = U16(c, L.GestureIndexTable + 2 * k);
            if (idx == 0xFFFF) continue;
            int off = Ds2EquipTable.RecordOffset(idx);
            if (off < 0 || idx < L.KeyIndexBase || !IsGesture(BitConverter.ToInt32(c, off))) ctx.Fail($"re-read: gesture shortcut {k} does not point at a gesture");
        }
        var e = plan.Equipped;
        if (e != null && e.RightHand.Length == 3 && e.LeftHand.Length == 3 && e.Rings.Length == 4)
        {
            void Check(Ds2EquipSlot s, int? i, int? readerId)
            {
                int? wantId = i == null ? null : items[i.Value].Id;
                if (readerId != wantId) ctx.Fail($"re-read: {s.Name} reads {readerId?.ToString() ?? "empty"}, planned {wantId?.ToString() ?? "empty"}");
                ushort idx = U16(c, L.EquipIndexTable + 2 * s.TablePos);
                if (i != null && idx != items[i.Value].Rec!.NewGlobal) ctx.Fail($"re-read: {s.Name} index 0x{idx:X} is not the record of Items[{i}]");
            }
            var lo = g.Equipped!;
            for (int k = 0; k < 3; k++) { Check(Ds2EquipTable.Right(k), e.RightHand[k], lo.RightHand[k]); Check(Ds2EquipTable.Left(k), e.LeftHand[k], lo.LeftHand[k]); }
            Check(Ds2EquipTable.Armor(0), e.Head, lo.Head); Check(Ds2EquipTable.Armor(1), e.Chest, lo.Chest);
            Check(Ds2EquipTable.Armor(2), e.Hands, lo.Hands); Check(Ds2EquipTable.Armor(3), e.Legs, lo.Legs);
            for (int k = 0; k < 4; k++) Check(Ds2EquipTable.Ring(k), e.Rings[k], lo.Rings[k]);
            // ammo (the reader's loadout has no ammo): the id array and the table entry, read straight from the bytes
            void CheckAmmo(Ds2EquipSlot s, int? i)
            {
                uint id = U32(c, s.IdOffset);
                ushort idx = U16(c, L.EquipIndexTable + 2 * s.TablePos);
                if (i == null) { if (idx != 0xFFFF || !s.IsEmptyId(id)) ctx.Fail($"re-read: {s.Name} should be empty (index 0x{idx:X}, id {id})"); return; }
                if ((int)id != items[i.Value].Id || idx != items[i.Value].Rec!.NewGlobal) ctx.Fail($"re-read: {s.Name} holds id {id} / index 0x{idx:X}, planned Items[{i}] ({items[i.Value].Id})");
            }
            if (e.Arrows != null) for (int k = 0; k < 2; k++) CheckAmmo(Ds2EquipTable.Ammo(k), e.Arrows.ElementAtOrDefault(k));
            if (e.Bolts != null) for (int k = 0; k < 2; k++) CheckAmmo(Ds2EquipTable.Ammo(2 + k), e.Bolts.ElementAtOrDefault(k));
        }
        if (ctx.Problems.Count == 0)
            ctx.Checks.Add($"re-read inventory: exactly the planned {items.Count} items (+{want.Count - items.Count} kept gestures); equip index table and gesture shortcuts validate{(e != null ? "; every planned slot holds the planned record" : "")}");
    }

    static List<string> Diff(List<string> a, List<string> b)
    {
        var rest = b.GroupBy(x => x).ToDictionary(x => x.Key, x => x.Count());
        var outp = new List<string>();
        foreach (var x in a)
        {
            if (rest.TryGetValue(x, out int n) && n > 0) rest[x] = n - 1;
            else outp.Add(x);
        }
        return outp;
    }

    // =====================================================================================================================

    /// <summary>
    /// The path with every symbolic link resolved, in every component (review fix: the old check resolved only a link at the
    /// last component, so an output path through a symlinked DIRECTORY that leads to the input's folder was accepted, and the
    /// final rename then replaced the input file). Missing components are kept as they are. A hard link is a second name of
    /// the same file; the writer never opens the output for writing (it renames a temporary file onto it), so the input's
    /// bytes cannot change through one.
    /// </summary>
    static string RealPath(string path, int depth = 0)
    {
        string full = Path.GetFullPath(path);
        if (depth > 40) return full;
        string root = Path.GetPathRoot(full) ?? "";
        string[] parts = full[root.Length..].Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string cur = root;
        for (int i = 0; i < parts.Length; i++)
        {
            if (parts[i].Length == 0) continue;
            string next = Path.Combine(cur, parts[i]);
            string? target = null;
            try
            {
                FileSystemInfo fi = Directory.Exists(next) ? new DirectoryInfo(next) : new FileInfo(next);
                if (fi.Exists || fi.LinkTarget != null) target = fi.LinkTarget;
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            if (target != null)
            {
                string rest = string.Join(Path.DirectorySeparatorChar, parts.Skip(i + 1));
                string resolved = Path.GetFullPath(target, cur);
                return RealPath(rest.Length > 0 ? Path.Combine(resolved, rest) : resolved, depth + 1);
            }
            cur = next;
        }
        return cur;
    }

    static ushort U16(byte[] b, int at) => BitConverter.ToUInt16(b, at);
    static uint U32(byte[] b, int at) => BitConverter.ToUInt32(b, at);

    static string ReadName(byte[] b, int at) => Ds2SaveReader.ReadName(b, at);

    /// <summary>SaveDev.WriteName: clear the old name (and its terminator) and the new one's span, then write it 0-terminated.</summary>
    static void WriteName(byte[] b, int at, string old, string name)
    {
        b.AsSpan(at, 2 * (Math.Max(old.Length, name.Length) + 1)).Clear();
        Encoding.Unicode.GetBytes(name).CopyTo(b, at);
    }
}

using System.Text;
using DSCollection.Core.Migration;
using DSCollection.Core.Model;
using DSCollection.Core.Planner;
using DSCollection.Core.Stats;

namespace DSCollection.Core.Games.Ds3;

/// <summary>Options for <see cref="Ds3SaveWriter"/>. The defaults are what the launcher should use.</summary>
public sealed record Ds3WriterOptions
{
    /// <summary>Allow ids that exist only as DS2-in-DS3 mod rows (Bonfire Collection, 40000000+ weapons, 120000000+ armour).
    /// null (default): allowed unless the file is named DS30000.sl2 (the vanilla game's save).</summary>
    public bool? AllowModIds { get; init; }

    /// <summary>Durability written into a new weapon/armour gaitem when neither <see cref="Durability"/> nor any gaitem entry
    /// of the same row in the input file gives one. 1 can never exceed a row's maximum (a guessed higher value could); the
    /// item starts almost broken and resting at a bonfire is expected to repair it (inferred, needs in-game check; see
    /// docs/research/write-ds3.md). Observed: gaitem +0x08 equals the param durability on unworn items and is lower on worn
    /// ones (Long Sword 66 of 70, Knight Gauntlets 369 of 370 in DS30000 slot 0).</summary>
    public int FallbackDurability { get; init; } = 1;

    /// <summary>Optional EquipParamWeapon/EquipParamProtector durability by base row (from the mod's params, e.g. exported
    /// with Smithbox). Takes precedence over values observed in the save.</summary>
    public IReadOnlyDictionary<int, int>? Durability { get; init; }

    /// <summary>When <see cref="Durability"/> / <see cref="SortIds"/> are null, use <see cref="Ds3ParamTables.Default"/> (the
    /// Collection's DS3 build, else the installed game). Default true: without it every added weapon and armour piece got
    /// <see cref="FallbackDurability"/> 1 and showed DS3's "about to break" crack (run 22, 2026-11-15). False keeps the old fallback.</summary>
    public bool UseDefaultParamTables { get; init; } = true;

    /// <summary>Optional param sortId by row (weapons and armour: the base row; goods and rings: the id). Used for the
    /// inventory sort key of a new entry when the save holds no entry of the same row to copy it from.</summary>
    public IReadOnlyDictionary<int, int>? SortIds { get; init; }

    /// <summary>When a written file fails verification it is renamed to outputPath + ".rejected" (true) or deleted (false).</summary>
    public bool KeepRejectedOutput { get; init; } = true;
}

/// <summary>
/// Writes a <see cref="WritePlan"/> into one character slot of a Dark Souls III .sl2 (DS30000.sl2 or a mod's copy such as
/// BonfireCollection.sl2), as a NEW file. The input is opened read-only and never written.
///
/// What is written where, the checks, the refusals and the in-game checks are documented in docs/research/write-ds3.md.
/// In short:
///  - only the target USER_DATA00N entry and USER_DATA010 (load-screen summary) can change; they are re-encrypted with
///    their original IV, so their stored size stays the same; every other byte of the file is copied unchanged;
///  - inside the slot, every byte that is not a recorded write or a gaitem insertion is proved identical to the input;
///  - the output is re-read with <see cref="Ds3SaveReader"/> and every planned field is compared.
/// Anything the writer cannot do on verified or consistent layout facts is refused (Ok = false, Problems) before
/// anything is written.
/// </summary>
public sealed class Ds3SaveWriter : ISaveWriter
{
    // ---------------- facts (observed on Michael's saves unless noted) ----------------
    const uint TypeWeapon = 0x80000000, TypeArmor = 0x90000000, TypeRing = 0xA0000000, TypeGoods = 0xB0000000;
    /// <summary>Flag bits every observed weapon/armour handle carries (all 6 slots; er-save-manager _WA_HANDLE_FLAGS).</summary>
    const uint GaitemHandleFlags = 0x00800000;
    const uint EmptyId = 0xFFFFFFFF;
    const uint PlaceholderHandle = 0xB0FFFFFF;
    const int CommonIndexBase = 0x80;
    const int MaxStat = 99;
    const long MaxSouls = 999_999_999; // er-save-manager MAX_SOULS (source)
    const int MaxWeaponUpgrade = 10;
    /// <summary>Largest held stack of any goods or ammo row (EquipParamGoods/EquipParamWeapon maxNum, from the er-save-manager
    /// catalog max_quantity column: the largest value is 99, many rows are lower, e.g. 1, 5, 10 or 20). Per-row caps are not
    /// known here, so a quantity between a row's own cap and 99 is written as given (source; needs in-game check).</summary>
    const int MaxHeldStack = 99;
    /// <summary>
    /// Goods the game keeps in the key-item list (EquipParamGoods goodsType "key item"). Source: the key_item column of
    /// er-save-manager's DS3 catalog (src/er_save_manager/games/DS3/data/items.csv, generated from the vanilla regulation
    /// params; commit ae8fd9c, read only, no file copied). Observed: Coiled Sword 2137 sits in the key list of Michael's
    /// DS30000 slot 0 Knight; every other goods entry in his 6 slots is in the common list and none of them is in this set.
    /// Not a simple id range: Estus Shard 2141, Undead Bone Shard 2143 and Loretta's Bone 2118 are common items, while
    /// Fire Keeper Soul 390 and Dark Sigil 490 are key items. A mod can change goodsType (unknown for Bonfire Collection).
    /// </summary>
    static readonly HashSet<int> KeyGoods =
    [
        390, 490, 2001, 2005, 2007, 2008, 2009, 2010, 2011, 2012, 2013, 2014, 2015, 2102, 2103, 2104, 2105, 2106, 2107, 2108,
        2109, 2110, 2111, 2112, 2113, 2114, 2115, 2116, 2117, 2119, 2120, 2121, 2123, 2124, 2125, 2126, 2127, 2128, 2129,
        2130, 2131, 2132, 2133, 2134, 2135, 2137, 2138, 2139, 2140, 2142, 2144, 2145, 2146, 2147, 2148, 2149, 2150, 2151,
        2152, 2153, 2154, 2155, 2156, 2157, 2158, 2159,
    ];

    /// <summary>True when DS3 keeps goods <paramref name="goodsId"/> in the key-item list (see <see cref="KeyGoods"/>).</summary>
    public static bool IsKeyGoods(int goodsId) => KeyGoods.Contains(goodsId);
    /// <summary>Observed index sort keys of the placeholder entries (Fists 0xFB180 = 220000*100 mod 2^20; bare armour 0x995C0).</summary>
    const uint FistsSortKey = 0xFB180, BareArmorSortKey = 0x995C0;
    /// <summary>Player block u8: highest weapon upgrade level reached (er-save-manager _WEAPON_LEVEL_REL; source only).</summary>
    const int RelWeaponLevelReached = 0xA3;

    readonly Ds3ItemNames _names;
    readonly Ds3WriterOptions _opt;

    public Ds3SaveWriter(Ds3ItemNames? names = null, Ds3WriterOptions? options = null)
    {
        _names = names ?? new Ds3ItemNames();
        _opt = options ?? new Ds3WriterOptions();
    }

    public Game Game => Game.Ds3;

    // ---------------- internal model ----------------

    /// <summary>One held entry (common or key list) of the input slot.</summary>
    sealed record Entry(bool Key, int Position, uint Handle, uint TypedId, uint Quantity, uint Index, bool Storage = false)
    {
        public int Kind => (int)(TypedId >> 28);
        public int Id => (int)(TypedId & 0x0FFFFFFF);
        public uint IndexPos => Index & 0xFFF;
        public bool IsWeaponOrArmor => (Handle & 0xF0000000) is TypeWeapon or TypeArmor;
    }

    /// <summary>A plan item resolved to the DS3 id it will be stored as.</summary>
    sealed record Resolved(int PlanIndex, ItemCategory Category, int Kind, int StoredId, int BaseRow, int Upgrade, int Infusion,
        int Quantity, bool Key, bool Mod, int? ArmorPiece)
    {
        public uint Typed => ((uint)Kind << 28) | (uint)StoredId;
        public bool NeedsGaitem => Kind is 0 or 1;
        public bool IsAmmo => Kind == 0 && StoredId is >= 400000 and < 500000;
    }

    /// <summary>A final held entry: existing (kept, maybe with a new id/quantity) or new.</summary>
    sealed class Final
    {
        public required bool Key;
        public required int Position;
        public required uint Handle;
        public required uint TypedId;
        public required uint Quantity;
        public required uint Index;
        public Entry? Original;           // null for a new entry
        public Resolved? Plan;             // null for placeholders and auto-kept entries
        public int? NewGaitemPos;          // gaitem table position allocated for this entry
        public uint Durability;
        public bool Placeholder;
        public bool Storage;               // an entry of the storage box (the shared Bottomless Box), not held
        public uint IndexPos => Index & 0xFFF;
        public bool IsGaitemItem => (Handle & 0xF0000000) is TypeWeapon or TypeArmor;
    }

    sealed class Ctx
    {
        public required List<string> Problems, Warnings, Checks;
        /// <summary>Indexes of plan items left out because the held inventory has no room (<see cref="WriteResult.NotWritten"/>).</summary>
        public readonly List<int> NotWritten = [];
        /// <summary>Per-item notes of the same kind, reported as one warning each (a migration can add hundreds of items).</summary>
        public readonly Dictionary<string, List<string>> Grouped = new();
        public void Group(string what, string item)
        {
            if (!Grouped.TryGetValue(what, out var l)) Grouped[what] = l = [];
            l.Add(item);
        }
        public void FlushGroups()
        {
            foreach (var (what, items) in Grouped)
                Warnings.Add($"{what}: {items.Count} item(s): {string.Join("; ", items.Take(8))}{(items.Count > 8 ? $"; ... {items.Count - 8} more" : "")}");
            Grouped.Clear();
        }
    }

    // =====================================================================================================
    public WriteResult Write(string inputPath, string outputPath, WritePlan plan)
    {
        // Any exception (a self-check that fired, or a bug: NullReferenceException, KeyNotFoundException, ...) becomes a
        // Problem. Every exit after the output file exists goes through verification, which catches its own exceptions and
        // moves the file aside, so nothing unverified is left at outputPath (adversarial review 2026-10-29: a null
        // PlannedItem used to escape as a NullReferenceException).
        try { return WriteCore(inputPath, outputPath, plan); }
        catch (Exception ex)
        {
            return new WriteResult(false, outputPath, [], [], [$"internal check failed, nothing written: {ex.GetType().Name}: {ex.Message}"], []);
        }
    }

    WriteResult WriteCore(string inputPath, string outputPath, WritePlan plan)
    {
        var problems = new List<string>();
        var warnings = new List<string>();
        var checks = new List<string>();
        var changed = new List<string>();
        WriteResult Refuse() => new(false, outputPath, changed, checks, problems, warnings);

        if (plan == null) { problems.Add("plan is null"); return Refuse(); }
        if (string.IsNullOrWhiteSpace(inputPath) || string.IsNullOrWhiteSpace(outputPath)) { problems.Add("input and output paths are required"); return Refuse(); }
        string inFull = Path.GetFullPath(inputPath), outFull = Path.GetFullPath(outputPath);
        if (string.Equals(inFull, outFull, StringComparison.OrdinalIgnoreCase) ||
            (File.Exists(outFull) && SameFile(inFull, outFull)))
        { problems.Add("output path is the input path; the writer never writes its input"); return Refuse(); }
        if (plan.Game != Game.Ds3) problems.Add($"plan is for {plan.Game}, this writer writes {Game.Ds3}");
        if (plan.Spawn is { } sp && sp.Game != Game.Ds3) problems.Add($"Spawn: a {sp.Game} spawn, not DS3");
        if (plan.Slot is < 0 or >= Ds3SaveFile.SlotCount) problems.Add($"slot {plan.Slot} is outside 0-{Ds3SaveFile.SlotCount - 1}");
        if (problems.Count > 0) return Refuse();

        Ds3SaveFile file;
        try { file = Ds3SaveFile.Open(inFull); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException)
        { problems.Add($"cannot open input: {ex.Message}"); return Refuse(); }
        foreach (var p in file.Problems) problems.Add($"input container does not validate: {p}");
        if (problems.Count > 0) return Refuse();
        checks.Add($"input container: {file.EntryNames.Count} entries, every MD5 and length prefix valid, every BND4 data offset checked");

        string slotName = Ds3SaveFile.SlotEntry(plan.Slot);
        byte[] slotOrig = file.Slot(plan.Slot)!;
        byte[]? sumOrig = file.SummaryData;
        if (file.EntryLocation(slotName) == null || (sumOrig != null && file.EntryLocation(Ds3SaveFile.SummaryEntry) == null))
        { problems.Add("BND4 entry location missing"); return Refuse(); }
        if (sumOrig == null || sumOrig.Length < Ds3Summary.EntryBase + Ds3Summary.EntryStride * Ds3SaveFile.SlotCount)
        { problems.Add("USER_DATA010 (load-screen directory) is missing or too short; the menu could not be kept in sync"); return Refuse(); }
        if (!Ds3SaveReader.IsSlotOccupied(file, plan.Slot))
        { problems.Add($"slot {plan.Slot} is free (load-screen in-use byte 0 or blank data); the writer never creates a character: provision the slot first (Ds3SlotProvisioner, a restore only; for the master, Migration.NewSlotWriter)"); return Refuse(); }

        Ds3SlotLayout L;
        try { L = Ds3SlotLayout.Parse(slotOrig); }
        catch (InvalidDataException ex) { problems.Add($"slot {plan.Slot} layout does not validate: {ex.Message}"); return Refuse(); }
        if (L.Version != Ds3SlotLayout.ExpectedVersion)
        { problems.Add($"slot version 0x{L.Version:X}; only 0x{Ds3SlotLayout.ExpectedVersion:X} (game 1.15.x) was checked"); return Refuse(); }
        uint sizeField = Ds3SlotLayout.U32(slotOrig, Ds3SlotLayout.SizeField);
        int editEnd = 4 + (int)sizeField;
        checks.Add($"slot {plan.Slot} layout anchors resolve (directory chain, gaitem walk, FACE block, gesture list); version 0x{L.Version:X}");

        var ctx = new Ctx { Problems = problems, Warnings = warnings, Checks = checks };
        var summary = new Ds3Summary(sumOrig);
        if (plan.MakeLastPlayed)
        {
            int lastNow = summary.LastLoadedSlot;
            if (lastNow is < -1 or >= Ds3SaveFile.SlotCount)
                problems.Add($"MakeLastPlayed: USER_DATA010 +0x{Ds3Summary.LastSlotField:X} holds {lastNow}, not a slot index (-1..9); the last-loaded-slot field does not validate here, so it is not written");
            else if (lastNow >= 0 && !summary.InUse(lastNow))
                problems.Add($"MakeLastPlayed: USER_DATA010 +0x{Ds3Summary.LastSlotField:X} names slot {lastNow}, which the load screen does not list; the field does not validate here, so it is not written");
        }

        // ------------------------- validate scalar fields -------------------------
        string? newName = null;
        if (plan.Name != null)
        {
            newName = plan.Name;
            if (newName.Length == 0) problems.Add("Name is empty");
            else if (newName.Length > Ds3SlotLayout.NameChars) problems.Add($"Name '{newName}' has {newName.Length} UTF-16 units; DS3 holds at most {Ds3SlotLayout.NameChars}");
            else if (newName.Any(c => c == '\0' || char.IsControl(c))) problems.Add("Name contains a NUL or control character");
            else if (!IsWellFormedUtf16(newName)) problems.Add("Name contains an unpaired UTF-16 surrogate; it cannot be stored and read back unchanged");
            else if (newName.Trim() != newName) warnings.Add("Name has leading or trailing spaces; the game's name entry may not allow that");
        }

        int[]? newStats = null;
        int curSl = L.Player(Ds3SlotLayout.RelSoulLevel);
        int[] curStats = StatRel.Select(r => L.Player(r)).ToArray();
        int? newSl = null;
        if (plan.Stats != null)
        {
            if (plan.Stats.Count != StatRel.Length)
                problems.Add($"Stats has {plan.Stats.Count} values; DS3 has {StatRel.Length} ({string.Join(" ", Ds3SaveReader.StatNames)})");
            else
            {
                newStats = plan.Stats.ToArray();
                for (int i = 0; i < newStats.Length; i++)
                    if (newStats[i] is < 1 or > MaxStat) problems.Add($"{Ds3SaveReader.StatNames[i]} = {newStats[i]} is outside 1-{MaxStat}");
                int sl = newStats.Sum() - 89;
                if (plan.SoulLevel is int psl && psl != sl) problems.Add($"SoulLevel {psl} does not match the stats (sum {newStats.Sum()} - 89 = {sl})");
                if (sl < 1) problems.Add($"stats give soul level {sl}; DS3's lowest is 1");
                newSl = sl;
                int cls = slotOrig[L.GaitemEnd + Ds3SlotLayout.RelClass];
                var classNames = StatClassTables.ClassNames(Game.Ds3);
                if (cls < classNames.Count)
                {
                    var b = StatClassTables.Baseline(Game.Ds3, classNames[cls]);
                    var low = newStats.Select((v, i) => (v, i)).Where(t => t.v < b.Stats[t.i]).Select(t => $"{Ds3SaveReader.StatNames[t.i]} {t.v} < {b.Stats[t.i]}").ToList();
                    if (low.Count > 0) warnings.Add($"stats below the {classNames[cls]} starting values ({string.Join(", ", low)}); the game never produces that (needs in-game check)");
                }
            }
        }
        else if (plan.SoulLevel is int onlySl && onlySl != curStats.Sum() - 89)
            problems.Add($"SoulLevel {onlySl} without Stats: DS3 soul level is always sum - 89 (currently {curStats.Sum() - 89}); pass the stats");

        if (plan.Souls is long souls && souls is < 0 or > MaxSouls) problems.Add($"Souls {souls} is outside 0-{MaxSouls}");
        if (plan.Humanity is { } hum && hum.Game != Game.Ds3) problems.Add($"Humanity: a {hum.Game} state, not DS3 (carry it with HumanityCarry.Carry first)");
        else if (plan.Humanity is { HollowLevel: > 0 } deep)
            warnings.Add($"Humanity: hollowing {deep.HollowLevel} is not written (DS3 keeps it outside the located save fields); only Embered/Unembered is");

        // ------------------------- items and equipment -------------------------
        bool allowMod = _opt.AllowModIds ?? !string.Equals(Path.GetFileName(inFull), "DS30000.sl2", StringComparison.OrdinalIgnoreCase);
        ItemPlan? ip = null;
        if (plan.Items != null || plan.Equipped != null)
        {
            if (plan.Equipped != null && plan.Items == null)
                problems.Add("Equipped is set but Items is null; loadout indexes refer to WritePlan.Items");
            else
                ip = PlanItems(ctx, file, L, plan, allowMod);
            ctx.FlushGroups();
        }
        int[]? newAttuned = plan.Attuned == null ? null : PlanAttunement(ctx, L, plan.Attuned, ip, allowMod, newStats?[1] ?? curStats[1]);
        if (problems.Count > 0) return Refuse();

        // ------------------------- apply -------------------------
        var ed = new Ds3ByteEditor(slotOrig, editEnd);
        if (ip != null && ip.Allocations.Count > 0)
        {
            // Grow: each new weapon/armour turns a free 8-byte gaitem entry into a 60-byte one (insert 52 bytes after it).
            const int grow = Ds3SlotLayout.GaitemLarge - Ds3SlotLayout.GaitemSmall;
            int growth = ip.Allocations.Count * grow;
            if (L.UsedEnd + growth > editEnd)
            { problems.Add($"no room for {ip.Allocations.Count} new gaitem entries ({growth} bytes) after the last section"); return Refuse(); }
            var origOffs = GaitemOffsets(slotOrig, L);
            foreach (var pos in ip.Allocations.Select(a => a.NewGaitemPos!.Value).OrderByDescending(p => p))
            {
                int at = origOffs[pos] + Ds3SlotLayout.GaitemSmall;
                ed.Insert(at, grow);
                ShiftDirectory(ed, at, grow);
            }
            ed.RecordDirectChanges(slotOrig, 0x60);
            foreach (var f in ip.Allocations) ed.WriteBytes(ed.MapOriginal(origOffs[f.NewGaitemPos!.Value]), GaitemBody(f));
        }
        if (ip != null && ip.Repairs.Count > 0)
        {
            var origOffs = GaitemOffsets(slotOrig, L);
            foreach (var (pos, dur) in ip.Repairs) ed.WriteBytes(ed.MapOriginal(origOffs[pos] + 8), BitConverter.GetBytes(dur));
        }
        Ds3SlotLayout NL;
        try { NL = Ds3SlotLayout.Parse(ed.Data); }
        catch (InvalidDataException ex) { problems.Add($"slot no longer parses after gaitem growth: {ex.Message}"); return Refuse(); }

        if (ip != null) ApplyItems(ed, NL, ip);
        int G = NL.GaitemEnd;
        if (ip != null)
        {
            // Player block +0xA3: highest weapon upgrade reached, used for weapon-level matchmaking; the game raises it on an
            // upgrade and never lowers it (er-save-manager slot.py _WEAPON_LEVEL_REL; 0 in all of Michael's slots, so
            // unverified). The writer does not touch it; it only says when the written weapons go above it.
            int reached = ed.Data[G + RelWeaponLevelReached];
            int top = ip.Finals.Where(f => f.Plan is { Kind: 0, IsAmmo: false }).Select(f => f.Plan!.Upgrade).DefaultIfEmpty(0).Max();
            if (top > reached)
                warnings.Add($"a written weapon is +{top} but the slot's highest-upgrade-reached byte (player block +0xA3, source er-save-manager, unverified) is {reached}; it is left as is (it only affects weapon-level matchmaking online)");
        }
        if (newName != null) ed.WriteBytes(G + Ds3SlotLayout.RelName, NameBytes(newName, 34));
        if (newStats != null)
        {
            for (int i = 0; i < StatRel.Length; i++) ed.WriteU32(G + StatRel[i], (uint)newStats[i]);
            ed.WriteU32(G + Ds3SlotLayout.RelSoulLevel, (uint)newSl!.Value);
            if (!newStats.SequenceEqual(curStats))
            {
                // FP: DS3 keeps the saved max FP (batch test 2026-11-03: ATN 99 written, max FP stayed the old 72), so the
                // current, max and base max FP are set for the new Attunement (Ds3Fp).
                if (newStats[1] != curStats[1])
                {
                    int fp = Ds3Fp.MaxFp(newStats[1]);
                    foreach (int rel in new[] { Ds3SlotLayout.RelFp, Ds3SlotLayout.RelMaxFp, Ds3SlotLayout.RelBaseMaxFp }) ed.WriteU32(G + rel, (uint)fp);
                    warnings.Add($"FP set to {fp} (current, max and base max) for ATN {newStats[1]}: DS3 keeps the saved max FP (observed); values from Fextralife's Attunement table, interpolated (docs/research/ds3-casts.md)");
                }
                // HP and stamina: the same (in game 2026-11-09: Vigor/Endurance 99 written, the menu still showed the old 454 HP
                // and 95 stamina), so current, max and base max are set for the new Vigor / Endurance (Ds3HpStamina).
                if (newStats[0] != curStats[0])
                {
                    int hp = Ds3HpStamina.MaxHp(newStats[0]);
                    foreach (int rel in new[] { Ds3SlotLayout.RelHp, Ds3SlotLayout.RelMaxHp, Ds3SlotLayout.RelBaseMaxHp }) ed.WriteU32(G + rel, (uint)hp);
                    warnings.Add($"HP set to {hp} (current, max and base max) for Vigor {newStats[0]}: DS3 keeps the saved max HP (observed); values from Fextralife's Vigor table");
                }
                if (newStats[2] != curStats[2])
                {
                    int st = Ds3HpStamina.MaxStamina(newStats[2]);
                    foreach (int rel in new[] { Ds3SlotLayout.RelStamina, Ds3SlotLayout.RelMaxStamina, Ds3SlotLayout.RelBaseMaxStamina }) ed.WriteU32(G + rel, (uint)st);
                    warnings.Add($"stamina set to {st} (current, max and base max) for Endurance {newStats[2]}: DS3 keeps the saved max stamina (observed); values from Fextralife's Endurance table, interpolated");
                }
                if (newSl > curSl) warnings.Add($"soul memory ({(uint)L.Player(Ds3SlotLayout.RelSoulMemory)}) was not raised for the higher soul level; it only affects matchmaking");
            }
        }
        if (plan.Souls is long s2) ed.WriteU32(G + Ds3SlotLayout.RelSouls, (uint)s2);
        // Embered flag (docs/hollowing.md): written only when it differs, so an unchanged state leaves the slot untouched.
        if (plan.Humanity is { } emb && ed.Data[G + Saves.HumanityReader.Ds3EmberedRel] != (emb.IsHuman ? 1 : 0))
            ed.WriteBytes(G + Saves.HumanityReader.Ds3EmberedRel, [emb.IsHuman ? (byte)1 : (byte)0]);
        if (newAttuned != null) WriteAttunement(ed, NL, newAttuned);
        if (plan.Spawn is { } spawn && ApplySpawn(ed, NL, spawn, plan.Slot, checks) is { } spawnProblem) { problems.Add(spawnProblem); return Refuse(); }

        bool slotChanged = ed.Changed;
        var sed = new Ds3ByteEditor(sumOrig, sumOrig.Length);
        if (slotChanged || plan.MakeLastPlayed) SyncSummary(sed, ed.Data, plan.Slot);
        if (plan.MakeLastPlayed)
        {
            // USER_DATA010 +0xFE8, i32 index of the slot the game last loaded (-1 = none). Source: er-save-manager
            // games/DS3/save.py _LAST_SLOT_OFFSET. Consistent with Michael's saves: 2 in DS30000.sl2, 0 in
            // BonfireCollection.sl2, both in-use slots, and it is the only u32 before the summary entries that differs
            // between the two files. Whether Continue loads it is an in-game check (docs/research/write-ds3.md).
            sed.WriteI32(Ds3Summary.LastSlotField, plan.Slot);
            checks.Add(summary.LastLoadedSlot == plan.Slot
                ? $"MakeLastPlayed: USER_DATA010 +0x{Ds3Summary.LastSlotField:X} already holds slot {plan.Slot}"
                : $"MakeLastPlayed: USER_DATA010 +0x{Ds3Summary.LastSlotField:X} (last loaded slot) {summary.LastLoadedSlot} -> {plan.Slot}");
            warnings.Add("MakeLastPlayed: the last-loaded-slot field has one source (er-save-manager) and is consistent with both real saves; that the title screen's Continue loads it needs an in-game check");
        }

        // ------------------------- encrypt, patch, write -------------------------
        byte[] raw = file.RawCopy();
        var edited = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        if (slotChanged) edited[slotName] = ed.Data;
        if (sed.Changed) edited[Ds3SaveFile.SummaryEntry] = sed.Data;
        foreach (var (name, plain) in edited)
        {
            var (off, size) = file.EntryLocation(name)!.Value;
            var iv = raw.AsSpan((int)off + 16, 16).ToArray();
            byte[] blob = Ds3SaveFile.EncryptEntry(plain, iv);
            if (blob.Length != size) { problems.Add($"{name}: re-encrypted size {blob.Length} != stored size {size}"); return Refuse(); }
            blob.CopyTo(raw, (int)off);
            changed.Add(name);
        }
        if (changed.Count == 0) checks.Add("plan changes nothing: output is a byte-for-byte copy of the input");

        string tmp = outFull + ".tmp-" + Environment.ProcessId;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(outFull)!);
            File.WriteAllBytes(tmp, raw);
            File.Move(tmp, outFull, overwrite: true);
        }
        catch (Exception ex)
        {
            try { File.Delete(tmp); } catch (Exception) { }
            problems.Add($"cannot write output: {ex.Message}");
            return Refuse();
        }

        // ------------------------- verify -------------------------
        try { Verify(ctx, file, inFull, outFull, plan, ip, ed, sed, slotOrig, sumOrig, edited, newName, newStats, newSl); }
        catch (Exception ex)
        { problems.Add($"verification could not finish: {ex.GetType().Name}: {ex.Message}"); }
        if (problems.Count > 0)
        {
            try
            {
                if (_opt.KeepRejectedOutput) { File.Move(outFull, outFull + ".rejected", overwrite: true); problems.Add($"verification failed; output moved to {outFull}.rejected"); }
                else { File.Delete(outFull); problems.Add("verification failed; output deleted"); }
            }
            catch (Exception ex) { problems.Add($"verification failed and the output could not be moved away: {ex.Message}"); }
            return new WriteResult(false, outputPath, changed, checks, problems, warnings);
        }
        return new WriteResult(true, outputPath, changed, checks, problems, warnings) { NotWritten = ctx.NotWritten };
    }

    // Attunement (docs/research/ds3-attunement.md): 14 records right after the held inventory, then the s32 selected
    // record. Empty = (0xFFFFFFFF, 0), observed in every slot on disk. An attuned record = (spell id, 0xFFFFFFFF), packed
    // from the first: er-save-manager's encoding, not yet seen in a game-written save.
    const uint AttunedTail = 0xFFFFFFFF;
    const uint GoodsTyped = 0x40000000;  // type nibble of a goods id in the inventory

    int[]? PlanAttunement(Ctx c, Ds3SlotLayout L, IReadOnlyList<int> spells, ItemPlan? ip, bool allowMod, int atn)
    {
        if (spells.Count > Ds3SlotLayout.AttunementSlots)
        { c.Problems.Add($"Attuned lists {spells.Count} spells; DS3 has {Ds3SlotLayout.AttunementSlots} attunement records"); return null; }
        var held = ip != null
            ? ip.Finals.Where(f => !f.Placeholder).Select(f => f.TypedId).ToHashSet()
            : L.Entries(Ds3ItemList.Held).Select(e => e.TypedId).ToHashSet();
        int before = c.Problems.Count;
        foreach (var g in spells.GroupBy(x => x).Where(g => g.Count() > 1))
            c.Problems.Add($"Attuned lists spell {g.Key} {g.Count()} times");
        foreach (int id in spells)
        {
            if (id is <= 0 or > 0x0FFFFFFF) { c.Problems.Add($"Attuned: {id} is not a goods id"); continue; }
            // A non-vanilla spell only when it is a listed port (data/items/spell-ports.tsv) and mod ids are allowed: no arbitrary ids.
            if (!_names.IsMagicRow(id) && !(allowMod && Migration.SpellPorts.Contains(Game.Ds3, id)))
                c.Problems.Add(allowMod ? $"Attuned: {id} is neither a Magic row of the vanilla regulation nor a listed spell port (data/items/spell-ports.tsv)"
                                        : $"Attuned: {id} is not a Magic row of the vanilla regulation (allow mod ids to write a modded spell)");
            if (!held.Contains(GoodsTyped | (uint)id)) c.Problems.Add($"Attuned: spell {Describe(GoodsTyped | (uint)id)} is not held after the write; a spell must be in the inventory to be attuned");
        }
        if (c.Problems.Count > before) return null;
        int slots = GameRules.AttunementSlots(Game.Ds3, atn);
        if (spells.Count > slots)
            c.Warnings.Add($"Attuned: {spells.Count} spells at ATN {atn}, which gives {slots} slot(s) without rings, and some spells take more than one; how the game treats too many is unknown (needs in-game check)");
        c.Warnings.Add("Attuned: the attuned-record encoding (spell id, 0xFFFFFFFF) comes from er-save-manager and has not been seen in a game-written save (docs/research/ds3-attunement.md)");
        return spells.ToArray();
    }

    static void WriteAttunement(Ds3ByteEditor ed, Ds3SlotLayout L, int[] spells)
    {
        for (int k = 0; k < Ds3SlotLayout.AttunementSlots; k++)
        {
            ed.WriteU32(L.Attunement + 8 * k, k < spells.Length ? (uint)spells[k] : EmptyId);
            ed.WriteU32(L.Attunement + 8 * k + 4, k < spells.Length ? AttunedTail : 0);
        }
        int selField = L.Attunement + Ds3SlotLayout.AttunementSlots * 8;
        int sel = (int)Ds3SlotLayout.U32(ed.Data, selField);
        ed.WriteI32(selField, spells.Length == 0 ? -1 : sel >= 0 && sel < spells.Length ? sel : 0);
    }

    static readonly int[] StatRel =
    [
        Ds3SlotLayout.RelVigor, Ds3SlotLayout.RelAttunement, Ds3SlotLayout.RelEndurance, Ds3SlotLayout.RelVitality,
        Ds3SlotLayout.RelStrength, Ds3SlotLayout.RelDexterity, Ds3SlotLayout.RelIntelligence, Ds3SlotLayout.RelFaith,
        Ds3SlotLayout.RelLuck,
    ];

    static bool SameFile(string a, string b)
    {
        try
        {
            var fa = new FileInfo(a); var fb = new FileInfo(b);
            if (fa.LinkTarget != null || fb.LinkTarget != null)
                return string.Equals(Path.GetFullPath(fa.ResolveLinkTarget(true)?.FullName ?? a), Path.GetFullPath(fb.ResolveLinkTarget(true)?.FullName ?? b), StringComparison.Ordinal);
            return false;
        }
        catch (IOException) { return false; }
    }

    static bool IsWellFormedUtf16(string s)
    {
        for (int i = 0; i < s.Length; i++)
        {
            if (char.IsHighSurrogate(s[i])) { if (i + 1 >= s.Length || !char.IsLowSurrogate(s[i + 1])) return false; i++; }
            else if (char.IsLowSurrogate(s[i])) return false;
        }
        return true;
    }

    static byte[] NameBytes(string name, int bytes)
    {
        var b = new byte[bytes];
        Encoding.Unicode.GetBytes(name).CopyTo(b, 0);
        return b;
    }

    static int[] GaitemOffsets(byte[] d, Ds3SlotLayout L)
    {
        var offs = new int[Ds3SlotLayout.GaitemCount];
        int o = L.GaitemStart;
        for (int k = 0; k < Ds3SlotLayout.GaitemCount; k++)
        {
            offs[k] = o;
            uint h = Ds3SlotLayout.U32(d, o);
            o += h != 0 && (h & 0xF0000000) is TypeWeapon or TypeArmor ? Ds3SlotLayout.GaitemLarge : Ds3SlotLayout.GaitemSmall;
        }
        return offs;
    }

    /// <summary>Directory pairs: a section that starts at or after the insertion moves; one that contains it grows
    /// (er-save-manager slot.py _shift_directory; the 0x20 pair is not a section and is left alone).</summary>
    static void ShiftDirectory(Ds3ByteEditor ed, int at, int delta)
    {
        foreach (int f in Ds3SlotLayout.DirectoryFields)
        {
            uint off = ed.U32(f), size = ed.U32(f + 4);
            if (off >= at) off += (uint)delta;
            else if (at < off + size) size += (uint)delta;
            // Write directly: the header is never shifted, and the final values are recorded as touched below.
            BitConverter.TryWriteBytes(ed.Data.AsSpan(f), off);
            BitConverter.TryWriteBytes(ed.Data.AsSpan(f + 4), size);
        }
    }

    /// <summary>New 60-byte gaitem entry: handle, id, durability, u32 0, u32 1, 5 empty gem slots (0x80000000, 0).
    /// Observed layout of every weapon/armour entry in Michael's saves; er-save-manager _alloc_gaitem writes the same.</summary>
    static byte[] GaitemBody(Final f)
    {
        var body = new byte[Ds3SlotLayout.GaitemLarge];
        BitConverter.TryWriteBytes(body.AsSpan(0), f.Handle);
        BitConverter.TryWriteBytes(body.AsSpan(4), f.TypedId);
        BitConverter.TryWriteBytes(body.AsSpan(8), f.Durability);
        BitConverter.TryWriteBytes(body.AsSpan(12), 0u);
        BitConverter.TryWriteBytes(body.AsSpan(16), 1u);
        for (int g = 0; g < 5; g++) { BitConverter.TryWriteBytes(body.AsSpan(20 + 8 * g), 0x80000000u); BitConverter.TryWriteBytes(body.AsSpan(24 + 8 * g), 0u); }
        return body;
    }

    // =====================================================================================================
    // Item planning

    sealed class ItemPlan
    {
        public required List<Entry> Existing;        // held common + key entries of the input
        public required List<Final> Finals;          // everything held after the write (placeholders included)
        public required List<Entry> Removed;
        public required List<Final> Allocations;     // new entries that get a gaitem entry
        public List<(int Pos, uint Durability)> Repairs = new();   // existing gaitems whose durability 1 is raised to the param's
        public required Dictionary<int, Final> ByPlanIndex;
        public required Final?[] Equip;              // final target of each of the 22 equip slots (null = empty)
        public required bool[] EquipChanged;
        public required List<int> QuickToClear;      // quick slots whose item is removed
        public required List<(int Slot, uint Typed)> QuickIdCopy; // quick slots whose entry flipped Estus id (id copy follows)
        public required List<Final> AutoKept;
        public required List<Resolved> Resolved;
        public required int HeldCountDelta, KeyCountDelta;
        public required uint NewLastIndex;
        public required bool ItemsSet;
        // The storage box (ReplaceStorage): its entries after the write, the input's entries it drops, its last-index field.
        public bool StorageSet;
        public List<Final> StorageFinals = [];
        public List<Entry> StorageRemoved = [];
        public uint StorageLastIndex;
        public List<Resolved> StorageResolved = [];
    }

    static readonly int[] RightHandSlots = [1, 3, 5], LeftHandSlots = [0, 2, 4], RingSlots = [17, 18, 19, 20];
    static readonly int[] ArrowSlots = [6, 8], BoltSlots = [7, 9];
    static bool IsAmmoSlot(int k) => k is >= 6 and <= 9;
    const int HeadSlot = 12;
    /// <summary>Equip slot of the covenant item. Covenants belong to each save: the entry worn there is never removed.</summary>
    public const int CovenantSlot = 21;

    static bool IsHandSlot(int k) => k is >= 0 and <= 5;
    static bool IsArmorSlot(int k) => k is >= 12 and <= 15;

    static List<Entry> ReadList(byte[] d, int countField, int cap, bool key)
    {
        var list = new List<Entry>();
        for (int p = 0; p < cap; p++)
        {
            int o = countField + 4 + p * Ds3SlotLayout.EntrySize;
            uint h = Ds3SlotLayout.U32(d, o);
            if (h == 0) continue;
            list.Add(new Entry(key, p, h, Ds3SlotLayout.U32(d, o + 4), Ds3SlotLayout.U32(d, o + 8), Ds3SlotLayout.U32(d, o + 12)));
        }
        return list;
    }

    static bool IsPlaceholderEntry(Entry e) =>
        e.Handle == PlaceholderHandle ||
        (e.Kind == 0 && e.Id == Ds3ItemNames.FistsId) ||
        (e.Kind == 1 && e.Id is >= Ds3ItemNames.BareArmorFirst and <= Ds3ItemNames.BareArmorLast && e.Id % 1000 == 0) ||
        (e.Kind == 4 && e.Id == Ds3ItemNames.HiddenDummyGoods);

    ItemPlan? PlanItems(Ctx c, Ds3SaveFile file, Ds3SlotLayout L, WritePlan plan, bool allowMod)
    {
        byte[] d = L.Data;
        var held = ReadList(d, L.HeldInventory, Ds3SlotLayout.CommonCap, false);
        var key = ReadList(d, L.HeldInventory + Ds3SlotLayout.KeyCountRel, Ds3SlotLayout.KeyCap, true);
        var existing = held.Concat(key).ToList();
        int G = L.GaitemEnd;

        // --- structure checks before touching anything ---
        var malformed = existing.Where(e => e.Handle != PlaceholderHandle && HandleTypeFor(e.Kind) != (e.Handle & 0xF0000000)).ToList();
        if (malformed.Count > 0) { c.Problems.Add($"{malformed.Count} held entr(ies) whose handle type does not match the item id type; inventory does not validate"); return null; }
        uint keyCount = Ds3SlotLayout.U32(d, L.HeldInventory + Ds3SlotLayout.KeyCountRel);
        if (keyCount != key.Count) { c.Problems.Add($"key-item count {keyCount} != {key.Count} key entries; key list does not validate"); return null; }
        uint thirdCount = Ds3SlotLayout.U32(d, L.HeldInventory + Ds3SlotLayout.ThirdCountRel);
        if (thirdCount != 0 || L.Entries(Ds3ItemList.Third).Any()) { c.Problems.Add("third item list is not empty; its purpose is unknown, so the inventory is not rewritten"); return null; }
        uint storageCount = Ds3SlotLayout.U32(d, L.Storage);
        var stored = ReadList(d, L.Storage, Ds3SlotLayout.CommonCap, false).Select(e => e with { Storage = true }).ToList();
        if (!plan.ReplaceStorage)
        {
            if (storageCount != 0 || L.Entries(Ds3ItemList.Storage).Any())
            { c.Problems.Add($"storage box holds {storageCount} item(s) and the plan does not list the box (ReplaceStorage), so the inventory is not rewritten"); return null; }
            if (plan.Items?.Any(p => p.InStorage) == true) { c.Problems.Add("plan items marked InStorage need ReplaceStorage"); return null; }
        }
        else
        {
            // The storage block has the held block's shape (decoded 2026-11-18 from items put in the box in game): count =
            // its entries, then 0x780 records (handle, typed id, quantity, index), an empty key list and third list, and a
            // last-index field (0x80 + the last position used).
            if (storageCount != stored.Count) { c.Problems.Add($"storage count {storageCount} != {stored.Count} storage entries; the box does not validate"); return null; }
            if (Ds3SlotLayout.U32(d, L.Storage + Ds3SlotLayout.KeyCountRel) != 0 || Ds3SlotLayout.U32(d, L.Storage + Ds3SlotLayout.ThirdCountRel) != 0)
            { c.Problems.Add("the storage box's second or third list is not empty; their purpose is unknown, so the box is not rewritten"); return null; }
            var badStore = stored.Where(e => HandleTypeFor(e.Kind) != (e.Handle & 0xF0000000)).ToList();
            if (badStore.Count > 0) { c.Problems.Add($"{badStore.Count} storage entr(ies) whose handle type does not match the item id type; the box does not validate"); return null; }
        }
        var gaitemIds = new Dictionary<uint, uint>();
        {
            int o = L.GaitemStart;
            for (int k = 0; k < Ds3SlotLayout.GaitemCount; k++)
            {
                uint h = Ds3SlotLayout.U32(d, o);
                bool large = h != 0 && (h & 0xF0000000) is TypeWeapon or TypeArmor;
                if (large) gaitemIds[h] = Ds3SlotLayout.U32(d, o + 4);
                o += large ? Ds3SlotLayout.GaitemLarge : Ds3SlotLayout.GaitemSmall;
            }
        }
        foreach (var e in existing.Concat(plan.ReplaceStorage ? stored : []).Where(e => e.IsWeaponOrArmor))
            if (!gaitemIds.TryGetValue(e.Handle, out uint gid) || gid != e.TypedId)
            { c.Problems.Add($"{(e.Storage ? "storage" : "held")} entry {e.Position} (handle 0x{e.Handle:X8}) has no matching gaitem entry; inventory does not validate"); return null; }
        var byIndex = held.GroupBy(e => e.IndexPos).ToDictionary(g => g.Key, g => g.ToList());
        if (byIndex.Values.Any(g => g.Count > 1)) { c.Problems.Add("two held entries share an index position; inventory does not validate"); return null; }
        foreach (var e in held)
            if (e.IndexPos != CommonIndexBase + e.Position) { c.Problems.Add($"held entry {e.Position} has index position 0x{e.IndexPos:X} (0x{CommonIndexBase + e.Position:X} expected)"); return null; }

        // Equip triples and the id copy must agree with the inventory.
        var curEquip = new Entry?[Ds3SlotLayout.EquipSlotCount];
        for (int k = 0; k < Ds3SlotLayout.EquipSlotCount; k++)
        {
            var (index, id, handle) = L.Equip(k);
            uint copy = Ds3SlotLayout.U32(d, L.IdCopy + 4 * k);
            if (index == EmptyId)
            {
                if (id != EmptyId || handle != 0 || copy != EmptyId) { c.Problems.Add($"equip slot {k} is empty but holds id 0x{id:X}/handle 0x{handle:X}/copy 0x{copy:X}"); return null; }
                continue;
            }
            if (!byIndex.TryGetValue(index, out var hit)) { c.Problems.Add($"equip slot {k} points at index 0x{index:X}, which no held entry has"); return null; }
            var e = hit[0];
            if ((e.TypedId & 0x0FFFFFFF) != id || e.Handle != handle || copy != e.TypedId)
            { c.Problems.Add($"equip slot {k} does not agree with held entry {e.Position} (id/handle/second id copy)"); return null; }
            curEquip[k] = e;
        }
        var quick = new (uint Handle, uint Index)[Ds3SlotLayout.QuickSlots];
        for (int k = 0; k < quick.Length; k++)
        {
            quick[k] = (Ds3SlotLayout.U32(d, L.QuickItems + 8 * k), Ds3SlotLayout.U32(d, L.QuickItems + 8 * k + 4));
            uint copy = Ds3SlotLayout.U32(d, L.IdCopy + 4 * (Ds3SlotLayout.EquipSlotCount + k));
            if (quick[k].Handle == 0) { if (copy != EmptyId) { c.Problems.Add($"quick slot {k} is empty but its id copy is 0x{copy:X}"); return null; } continue; }
            if (!byIndex.TryGetValue(quick[k].Index, out var qh) || qh[0].TypedId != copy)
            { c.Problems.Add($"quick slot {k} (handle 0x{quick[k].Handle:X8}, index 0x{quick[k].Index:X}) does not agree with the inventory/id copy"); return null; }
        }
        var extraRefs = new HashSet<uint>();
        for (int k = 0; k < Ds3SlotLayout.ExtraItemSlots; k++)
        {
            uint h = Ds3SlotLayout.U32(d, L.ExtraItems + 8 * k), idx = Ds3SlotLayout.U32(d, L.ExtraItems + 8 * k + 4);
            if (h == 0) continue;
            if (!byIndex.TryGetValue(idx, out var xh)) { c.Problems.Add($"extra item slot {k} points at index 0x{idx:X}, which no held entry has"); return null; }
            extraRefs.Add(idx);
        }
        var attuned = plan.Attuned ?? L.AttunedSpells();
        c.Checks.Add($"inventory validates: {held.Count} held + {key.Count} key entries, handles match gaitem ids, index = 0x80 + position, 22 equip slots and 10 quick slots agree with the inventory and the second id copy");

        // --- resolve the plan's items ---
        var items = plan.Items ?? [];
        var resolved = new List<Resolved>();
        var storeResolved = new List<Resolved>();
        for (int i = 0; i < items.Count; i++)
        {
            if (items[i] is null) { c.Problems.Add($"Items[{i}] is null"); continue; }
            var r = Resolve(c, items[i], i, allowMod);
            if (r != null) (items[i].InStorage ? storeResolved : resolved).Add(r);
        }
        foreach (var list in new[] { resolved, storeResolved })
            foreach (var g in list.Where(r => r.Kind == 4 || r.IsAmmo || r.Kind == 2).GroupBy(r => r.Typed))
                if (g.Count() > 1) c.Problems.Add($"item 0x{g.Key:X8} is listed {g.Count()} times{(list == storeResolved ? " in the storage box" : "")}; list a stackable item or a ring once");
        foreach (var r in storeResolved.Where(r => r.Key)) c.Problems.Add($"Items[{r.PlanIndex}] {Describe(r.Typed)} is a key item; key items do not go in the storage box");
        if (c.Problems.Count > 0) return null;

        // --- match plan items with existing entries ---
        var real = existing.Where(e => !IsPlaceholderEntry(e)).ToList();
        var placeholders = existing.Where(IsPlaceholderEntry).ToList();
        var matched = new Dictionary<int, Entry>();   // plan index -> existing entry
        var used = new HashSet<Entry>();
        bool itemsSet = plan.Items != null;
        if (itemsSet)
        {
            foreach (var r in resolved)
            {
                var e = real.FirstOrDefault(x => !used.Contains(x) && x.TypedId == r.Typed);
                if (e != null) { matched[r.PlanIndex] = e; used.Add(e); }
            }
            // Estus refill/empty: the same flask level has two goods ids (odd = holds charges, even = empty). The game flips
            // the id in place when the flask is emptied or refilled: observed on Michael's Knight, held entry 11 is
            // Estus 150 x1 in DS30000.sl2 slot 0 and Estus 151 x3 in the later BonfireCollection.sl2 slot 0, same position
            // and index (0x7DA08B), the quick slot record keeps handle 0xB0000097 in both files, and only the quick slot's
            // id copy follows the entry (0x40000096 -> 0x40000097). So a plan that lists the other id of a held flask
            // keeps that entry (and its quick slot) instead of removing it and adding a new one (adversarial review
            // 2026-10-29; before, the quick slot was cleared).
            foreach (var r in resolved.Where(r => r.Kind == 4 && Ds3ItemNames.IsEstus(r.StoredId) && !matched.ContainsKey(r.PlanIndex)))
            {
                var e = real.FirstOrDefault(x => !used.Contains(x) && !x.Key && x.Kind == 4 && Ds3ItemNames.IsEstus(x.Id) && x.Id / 2 == r.StoredId / 2);
                if (e != null) { matched[r.PlanIndex] = e; used.Add(e); }
            }
            foreach (var r in resolved.Where(r => r.Kind == 0 && !r.IsAmmo && !matched.ContainsKey(r.PlanIndex)))
            {
                var e = real.FirstOrDefault(x => !used.Contains(x) && x.Kind == 0 && x.Id is not (>= 400000 and < 500000) &&
                                                 x.Id - x.Id % 10000 == r.BaseRow);
                if (e != null) { matched[r.PlanIndex] = e; used.Add(e); }
            }
        }
        else
        {
            // Items null but Equipped set cannot happen (refused above); keep everything.
            foreach (var e in real) used.Add(e);
        }

        var finals = new List<Final>();
        Final FromExisting(Entry e) => new()
        {
            Key = e.Key, Position = e.Position, Handle = e.Handle, TypedId = e.TypedId, Quantity = e.Quantity, Index = e.Index,
            Original = e, Placeholder = IsPlaceholderEntry(e),
        };
        foreach (var e in placeholders) finals.Add(FromExisting(e));
        var removed = new List<Entry>();
        var autoKept = new List<Final>();
        foreach (var e in real.Where(x => !used.Contains(x)))
        {
            if (!e.Key && extraRefs.Contains(e.IndexPos))
            {
                var f = FromExisting(e);
                finals.Add(f); autoKept.Add(f);
                c.Warnings.Add($"kept {Describe(e.TypedId)} (held entry {e.Position}) although the plan does not list it: one of the six extra item records after the quick slots points at it and their purpose is unknown");
                continue;
            }
            // The covenant this save has joined is its own (never synced or mapped from another game): a plan that drops the
            // worn covenant item, say because the shared master does not hold it, keeps the entry and the slot as they are.
            if (curEquip[CovenantSlot] == e)
            {
                var f = FromExisting(e);
                finals.Add(f); autoKept.Add(f);
                c.Warnings.Add($"kept {Describe(e.TypedId)} (held entry {e.Position}) although the plan does not list it: it is the covenant this save has joined, and covenants are never synced between games");
                continue;
            }
            if (e.Kind == 4 && _names.IsMagicRow(e.Id) && attuned.Contains(e.Id))
            {
                c.Problems.Add(plan.Attuned != null
                    ? $"the plan removes spell {Describe(e.TypedId)}, which Attuned lists; drop it from Attuned or keep the spell"
                    : $"the plan removes attuned spell {Describe(e.TypedId)}; list the spells that stay attuned in Attuned, or keep the spell");
                return null;
            }
            removed.Add(e);
        }

        // The held list holds CommonCap entries. A plan with more new items than there is room for (the master test
        // character holds every item of three games, 2026-11-09) leaves the last ones out: they wait in the launcher's DS3
        // vault (NotWritten) instead of refusing the whole write. Equipped and attuned items are never the ones left out.
        if (itemsSet)
        {
            // Free positions are the ones no held entry uses plus the removed entries' (as the allocation below takes them);
            // a few stay free for the Fists and bare-armour placeholders an empty equip slot gets.
            const int PlaceholderReserve = 8;
            var fresh = resolved.Where(r => !r.Key && !matched.ContainsKey(r.PlanIndex)).ToList();
            // Never below 0: a slot already within the reserve of the cap (the installed master, 1918 held) adds no new item
            // but still writes the ones it holds.
            int room = Math.Max(0, Ds3SlotLayout.CommonCap - held.Count + removed.Count(e => !e.Key) - PlaceholderReserve);
            if (fresh.Count > room)
            {
                var keep = new HashSet<int>();
                if (plan.Equipped is { } pe)
                    foreach (var x in pe.RightHand.Concat(pe.LeftHand).Concat(pe.Rings).Concat(pe.Arrows ?? []).Concat(pe.Bolts ?? []).Append(pe.Head).Append(pe.Chest).Append(pe.Hands).Append(pe.Legs))
                        if (x is int xi) keep.Add(xi);
                var drop = fresh.Where(r => !keep.Contains(r.PlanIndex) && !(r.Kind == 4 && attuned.Contains(r.StoredId)))
                    .Reverse().Take(fresh.Count - room).ToHashSet();
                if (fresh.Count - drop.Count > room) { c.Problems.Add($"held inventory is full ({Ds3SlotLayout.CommonCap} entries)"); return null; }
                resolved.RemoveAll(drop.Contains);
                c.NotWritten.AddRange(drop.Select(r => r.PlanIndex).Order());
                c.Warnings.Add($"lossy: {drop.Count} item(s) do not fit DS3's held inventory ({Ds3SlotLayout.CommonCap} entries); not written, they stay in the launcher's DS3 vault");
            }
        }

        // Existing entries the plan keeps, with their new quantity/id.
        var byPlan = new Dictionary<int, Final>();
        // run 22 (2026-11-15): earlier writes gave weapons and armour without a known durability the fallback 1, and DS3 drew its
        // "about to break" crack over every one of them. A kept weapon / armour gaitem that still holds exactly 1 gets the
        // param's full durability back (what resting at a bonfire does); any other value is the player's and stays.
        var repairs = new List<(int Pos, uint Durability)>();
        var gaitemOffs = GaitemOffsets(d, L);
        (int, uint)? RepairFor(Resolved r, uint handle)
        {
            int pos = (int)(handle & 0x007FFFFF);
            if (pos < 0 || pos >= gaitemOffs.Length || Ds3SlotLayout.U32(d, gaitemOffs[pos]) != handle) return null;
            if (Ds3SlotLayout.U32(d, gaitemOffs[pos] + 8) != 1) return null;
            int key = r.Kind == 0 ? r.BaseRow : r.StoredId;
            return DurabilityTable is { } dt && dt.TryGetValue(key, out int full) && full > 1 ? (pos, (uint)full) : null;
        }
        foreach (var r in resolved)
        {
            if (!matched.TryGetValue(r.PlanIndex, out var e)) continue;
            var f = FromExisting(e);
            f.Plan = r;
            if (r.Kind is 4 || r.IsAmmo) f.Quantity = (uint)r.Quantity;
            if (f.TypedId != r.Typed && r.Kind == 4)
            {
                // Estus flip (see the matching above): new id and the handle that goes with it; position and index stay.
                f.TypedId = r.Typed;
                f.Handle = TypeGoods | (uint)r.StoredId;
            }
            else if (f.TypedId != r.Typed)
            {
                // Weapon level/infusion change: same gaitem handle, new id. Sort key: old key - old level + new level
                // (er-save-manager set_weapon_level; the key is param sortId*100 + level, observed for Fists).
                int oldLevel = e.Id % 100;
                uint sort = ((e.Index >> 12) - (uint)oldLevel + (uint)r.Upgrade) & 0xFFFFF;
                f.TypedId = r.Typed;
                f.Index = (sort << 12) | e.IndexPos;
                if (e.Id % 10000 / 100 != r.Infusion)
                    c.Warnings.Add($"{Describe(r.Typed)}: infusion changed on an existing weapon; the inventory sort key keeps the old row's sortId (sort order only)");
            }
            finals.Add(f);
            byPlan[r.PlanIndex] = f;
            if (r.NeedsGaitem && !r.IsAmmo && RepairFor(r, f.Handle) is { } fix) repairs.Add(fix);
        }
        foreach (var e in real.Where(x => used.Contains(x) && !matched.ContainsValue(x)))
            finals.Add(FromExisting(e)); // only when Items is null

        // --- new entries ---
        var freeCommon = new Queue<int>(Enumerable.Range(0, Ds3SlotLayout.CommonCap)
            .Where(p => !held.Any(e => e.Position == p))
            .Concat(removed.Where(e => !e.Key).Select(e => e.Position).OrderBy(p => p)));
        var freeKey = new Queue<int>(Enumerable.Range(0, Ds3SlotLayout.KeyCap)
            .Where(p => !key.Any(e => e.Position == p))
            .Concat(removed.Where(e => e.Key).Select(e => e.Position).OrderBy(p => p)));
        var gaitemFree = FreeGaitemPositions(d, L);
        int gaitemNext = 0;
        var allocations = new List<Final>();
        var facts = new ObservedFacts(file);
        uint lastIndex = Ds3SlotLayout.U32(d, L.HeldInventory + Ds3SlotLayout.LastIndexRel);

        Final? NewEntry(Resolved? r, uint typed, uint qty, bool keyList, uint durability, uint sort)
        {
            int pos;
            if (keyList) { if (!freeKey.TryDequeue(out pos)) { c.Problems.Add($"key-item list is full ({Ds3SlotLayout.KeyCap} entries)"); return null; } }
            else if (!freeCommon.TryDequeue(out pos)) { c.Problems.Add($"held inventory is full ({Ds3SlotLayout.CommonCap} entries)"); return null; }
            int kind = (int)(typed >> 28);
            uint handle;
            int? gpos = null;
            if (kind is 0 or 1)
            {
                if (gaitemNext >= gaitemFree.Count) { c.Problems.Add($"gaitem table is full ({Ds3SlotLayout.GaitemCount} entries)"); return null; }
                gpos = gaitemFree[gaitemNext++];
                handle = (kind == 0 ? TypeWeapon : TypeArmor) | GaitemHandleFlags | (uint)gpos.Value;
            }
            else handle = (kind == 2 ? TypeRing : TypeGoods) | (typed & 0x0FFFFFFF);
            uint indexPos = keyList ? (uint)pos : (uint)(CommonIndexBase + pos);
            var f = new Final
            {
                Key = keyList, Position = pos, Handle = handle, TypedId = typed, Quantity = qty,
                Index = ((sort & 0xFFFFF) << 12) | indexPos, Plan = r, NewGaitemPos = gpos, Durability = durability,
            };
            if (!keyList) lastIndex = Math.Max(lastIndex, indexPos);
            finals.Add(f);
            if (gpos != null) allocations.Add(f);
            return f;
        }

        foreach (var r in resolved.Where(r => !matched.ContainsKey(r.PlanIndex)))
        {
            uint durability = r.NeedsGaitem ? DurabilityFor(c, r, facts) : 0;
            uint sort = SortKeyFor(c, r, facts);
            var f = NewEntry(r, r.Typed, (uint)r.Quantity, r.Key, durability, sort);
            if (f == null) return null;
            byPlan[r.PlanIndex] = f;
        }

        // --- the storage box (ReplaceStorage): it becomes exactly the plan's InStorage items ---
        var storeFinals = new List<Final>();
        var storeRemoved = new List<Entry>();
        uint storeLast = Ds3SlotLayout.U32(d, L.Storage + Ds3SlotLayout.LastIndexRel);
        if (plan.ReplaceStorage)
        {
            var storeUsed = new HashSet<Entry>();
            var storeAt = new Dictionary<int, Entry>();
            foreach (var r in storeResolved)
            {
                var e = stored.FirstOrDefault(x => !storeUsed.Contains(x) && x.TypedId == r.Typed);
                if (e != null) { storeAt[r.PlanIndex] = e; storeUsed.Add(e); }
            }
            storeRemoved = stored.Where(e => !storeUsed.Contains(e)).ToList();
            var freeStore = new Queue<int>(Enumerable.Range(0, Ds3SlotLayout.CommonCap).Where(p => !stored.Any(e => e.Position == p))
                .Concat(storeRemoved.Select(e => e.Position).OrderBy(p => p)));
            foreach (var r in storeResolved)
            {
                if (storeAt.TryGetValue(r.PlanIndex, out var e))
                {
                    var f = FromExisting(e);
                    f.Storage = true;
                    f.Plan = r;
                    if (r.Kind is 4 || r.IsAmmo) f.Quantity = (uint)r.Quantity;
                    storeFinals.Add(f);
                    continue;
                }
                if (!freeStore.TryDequeue(out int pos)) { c.Problems.Add($"the storage box is full ({Ds3SlotLayout.CommonCap} entries)"); return null; }
                uint handle;
                int? gpos = null;
                if (r.NeedsGaitem)
                {
                    if (gaitemNext >= gaitemFree.Count) { c.Problems.Add($"gaitem table is full ({Ds3SlotLayout.GaitemCount} entries)"); return null; }
                    gpos = gaitemFree[gaitemNext++];
                    handle = (r.Kind == 0 ? TypeWeapon : TypeArmor) | GaitemHandleFlags | (uint)gpos.Value;
                }
                else handle = HandleTypeFor(r.Kind) | (uint)r.StoredId;
                uint indexPos = (uint)(CommonIndexBase + pos);
                // Part of a stack that is also held (goods share one handle between the bag and the box): the game's box
                // record copies the held record's index (2026-11-18 deposit, Throwing Knife 0x018240A0 in both). A box
                // record with its own 0x80 + box position index was merged back into the held stack at load (2026-12-01).
                var heldTwin = r.NeedsGaitem ? null : finals.FirstOrDefault(f => !f.Key && f.Handle == handle);
                var nf = new Final
                {
                    Key = false, Position = pos, Handle = handle, TypedId = r.Typed, Quantity = (uint)r.Quantity,
                    Index = heldTwin?.Index ?? (((SortKeyFor(c, r, facts) & 0xFFFFF) << 12) | indexPos), Plan = r, NewGaitemPos = gpos,
                    Durability = r.NeedsGaitem ? DurabilityFor(c, r, facts) : 0, Storage = true,
                };
                storeLast = Math.Max(storeLast, indexPos);
                storeFinals.Add(nf);
                if (gpos != null) allocations.Add(nf);
            }
            c.Checks.Add($"storage box: {storeResolved.Count} item(s) -> {storeAt.Count} kept on their entry, {storeResolved.Count - storeAt.Count} new, {storeRemoved.Count} taken out");
        }

        // --- equipment ---
        var removedSet = removed.ToHashSet();
        Final? FinalOf(Entry? e) => e == null ? null : finals.FirstOrDefault(f => f.Original == e);
        var equip = new Final?[Ds3SlotLayout.EquipSlotCount];
        for (int k = 0; k < equip.Length; k++) equip[k] = curEquip[k] != null && !removedSet.Contains(curEquip[k]!) ? FinalOf(curEquip[k]) : null;
        var wanted = new Final?[Ds3SlotLayout.EquipSlotCount];
        var decided = new bool[Ds3SlotLayout.EquipSlotCount];
        var lo = plan.Equipped;
        if (lo != null)
        {
            void Assign(int[] slots, int?[]? idx, string what)
            {
                idx ??= [];
                if (idx.Length > slots.Length) { c.Problems.Add($"Equipped.{what} has {idx.Length} entries; DS3 has {slots.Length}"); return; }
                for (int j = 0; j < slots.Length; j++) AssignOne(slots[j], j < idx.Length ? idx[j] : null, $"{what}[{j}]");
            }
            void AssignOne(int k, int? index, string what)
            {
                decided[k] = true;
                if (index == null) { wanted[k] = null; return; }
                if (index < 0 || index >= items.Count) { c.Problems.Add($"Equipped.{what} = {index} is not an index into Items (0-{items.Count - 1})"); return; }
                if (!byPlan.TryGetValue(index.Value, out var f)) { c.Problems.Add($"Equipped.{what} = {index}: that item was refused"); return; }
                var r = f.Plan!;
                bool ok = IsHandSlot(k) ? r.Kind == 0 && !r.IsAmmo
                    : IsAmmoSlot(k) ? r.IsAmmo
                    : IsArmorSlot(k) ? r.Kind == 1 && r.ArmorPiece == k - HeadSlot
                    : r.Kind == 2 && r.StoredId >= 20000;
                if (!ok) { c.Problems.Add($"Equipped.{what}: {Describe(r.Typed)} ({r.Category}) does not fit equip slot {k} ({SlotName(k)})"); return; }
                wanted[k] = f;
            }
            Assign(RightHandSlots, lo.RightHand, "RightHand");
            Assign(LeftHandSlots, lo.LeftHand, "LeftHand");
            AssignOne(12, lo.Head, "Head");
            AssignOne(13, lo.Chest, "Chest");
            AssignOne(14, lo.Hands, "Hands");
            AssignOne(15, lo.Legs, "Legs");
            Assign(RingSlots, lo.Rings, "Rings");
            if (lo.Arrows != null) Assign(ArrowSlots, lo.Arrows, "Arrows");
            if (lo.Bolts != null) Assign(BoltSlots, lo.Bolts, "Bolts");
            foreach (var g in Enumerable.Range(0, equip.Length).Where(k => decided[k] && wanted[k] != null).GroupBy(k => wanted[k]))
                if (g.Count() > 1) c.Problems.Add($"Equipped puts the same item ({Describe(g.Key!.TypedId)}) in slots {string.Join(", ", g.Select(SlotName))}");
            var ringIds = Enumerable.Range(17, 4).Where(k => wanted[k] != null).GroupBy(k => wanted[k]!.TypedId).Where(g => g.Count() > 1);
            foreach (var g in ringIds) c.Problems.Add($"the same ring {Describe(g.Key)} is equipped twice");
            if (c.Problems.Count > 0) return null;
        }
        // Slots the plan does not decide keep their item unless it was removed.
        for (int k = 0; k < equip.Length; k++)
        {
            if (decided[k]) continue;
            wanted[k] = equip[k];
            if (curEquip[k] != null && removedSet.Contains(curEquip[k]!))
            {
                decided[k] = true;
                c.Warnings.Add($"equip slot {k} ({SlotName(k)}) held {Describe(curEquip[k]!.TypedId)}, which the plan removes; the slot is emptied");
                if (k is 10 or 11 or 16) { c.Problems.Add($"equip slot {k} is of unknown purpose and points at a removed item"); return null; }
            }
        }
        // Empty hands hold a Fists entry, empty armour slots a bare-armour entry (observed: every empty hand points at its
        // own Fists entry; every empty armour slot at the bare piece). Reuse those entries, add one only when needed.
        var takenFists = new HashSet<Final>();
        for (int k = 0; k < equip.Length; k++)
            if (!decided[k] && wanted[k] is { } w && w.Placeholder && w.TypedId == Ds3ItemNames.FistsId) takenFists.Add(w);
        var fists = finals.Where(f => f.Placeholder && f.TypedId == Ds3ItemNames.FistsId && f.Original != null).ToList();
        for (int k = 0; k < equip.Length; k++)
        {
            if (!decided[k] || wanted[k] != null) continue;
            if (IsHandSlot(k))
            {
                Final? pick = equip[k] is { } cur && cur.Placeholder && cur.TypedId == Ds3ItemNames.FistsId && !takenFists.Contains(cur) ? cur
                    : fists.FirstOrDefault(f => !takenFists.Contains(f) && !Enumerable.Range(0, 6).Any(j => !decided[j] && equip[j] == f));
                if (pick == null)
                {
                    pick = NewEntry(null, Ds3ItemNames.FistsId, 1, false, 1, facts.SortKey(Ds3ItemNames.FistsId, 0) ?? FistsSortKey);
                    if (pick == null) return null;
                    pick.Placeholder = true;
                    fists.Add(pick);
                }
                takenFists.Add(pick);
                wanted[k] = pick;
            }
            else if (IsArmorSlot(k))
            {
                uint bare = (1u << 28) | (uint)(Ds3ItemNames.BareArmorFirst + 1000 * (k - HeadSlot));
                var pick = finals.FirstOrDefault(f => f.Placeholder && f.TypedId == bare);
                if (pick == null)
                {
                    pick = NewEntry(null, bare, 1, false, 1, facts.SortKey(bare, 0) ?? BareArmorSortKey);
                    if (pick == null) return null;
                    pick.Placeholder = true;
                }
                wanted[k] = pick;
            }
        }
        var equipChanged = new bool[equip.Length];
        for (int k = 0; k < equip.Length; k++)
            equipChanged[k] = wanted[k] != (curEquip[k] == null ? null : FinalOf(curEquip[k])) || (wanted[k] != null && wanted[k]!.TypedId != curEquip[k]?.TypedId);

        // Quick slots whose item is removed are cleared (er-save-manager set_quick_item(None): handle 0, index 0xFFFFFFFF).
        var quickClear = new List<int>();
        var quickCopy = new List<(int, uint)>();
        for (int k = 0; k < quick.Length; k++)
            if (quick[k].Handle != 0 && byIndex.TryGetValue(quick[k].Index, out var qf) && FinalOf(qf[0]) is { } fq && fq.TypedId != qf[0].TypedId)
                quickCopy.Add((k, fq.TypedId));
        for (int k = 0; k < quick.Length; k++)
            if (quick[k].Handle != 0 && byIndex.TryGetValue(quick[k].Index, out var qe) && removedSet.Contains(qe[0]))
            {
                quickClear.Add(k);
                c.Warnings.Add($"quick item slot {k} held {Describe(qe[0].TypedId)}, which the plan removes; the quick slot is cleared");
            }

        if (allocations.Count > 0)
            if (repairs.Count > 0) c.Checks.Add($"{repairs.Count} kept weapon/armour gaitem(s) at durability 1 (an earlier write's fallback) given their full durability back");
            c.Checks.Add($"{allocations.Count} new gaitem entr(ies) at free table positions {string.Join(", ", allocations.Select(a => a.NewGaitemPos))} (after the highest position in use, as er-save-manager allocates)");

        int heldAdded = finals.Count(f => f.Original == null && !f.Key), keyAdded = finals.Count(f => f.Original == null && f.Key);
        return new ItemPlan
        {
            Existing = existing, Finals = finals, Removed = removed, Allocations = allocations, ByPlanIndex = byPlan,
            Equip = wanted, EquipChanged = equipChanged, QuickToClear = quickClear, QuickIdCopy = quickCopy, AutoKept = autoKept, Resolved = resolved,
            HeldCountDelta = heldAdded - removed.Count(e => !e.Key), KeyCountDelta = keyAdded - removed.Count(e => e.Key),
            NewLastIndex = lastIndex, ItemsSet = itemsSet, Repairs = repairs,
            StorageSet = plan.ReplaceStorage, StorageFinals = storeFinals, StorageRemoved = storeRemoved, StorageLastIndex = storeLast,
            StorageResolved = storeResolved,
        };
    }

    static uint HandleTypeFor(int kind) => kind switch { 0 => TypeWeapon, 1 => TypeArmor, 2 => TypeRing, 4 => TypeGoods, _ => 0 };

    static string SlotName(int k) => k switch
    {
        0 => "L1", 1 => "R1", 2 => "L2", 3 => "R2", 4 => "L3", 5 => "R3", 6 => "arrow 1", 7 => "bolt 1", 8 => "arrow 2", 9 => "bolt 2",
        12 => "head", 13 => "chest", 14 => "hands", 15 => "legs", 17 => "ring 1", 18 => "ring 2", 19 => "ring 3", 20 => "ring 4",
        21 => "covenant", _ => $"unknown {k}",
    };

    string Describe(uint typed)
    {
        var info = _names.Describe(typed, modded: true);
        string n = info.Name ?? "unnamed";
        if (info.Infusion != null) n = $"{info.Infusion} {n}";
        if (info.Upgrade > 0) n += $" +{info.Upgrade}";
        return $"{n} (0x{typed:X8})";
    }

    static List<int> FreeGaitemPositions(byte[] d, Ds3SlotLayout L)
    {
        var offs = GaitemOffsets(d, L);
        var handles = offs.Select(o => Ds3SlotLayout.U32(d, o)).ToArray();
        int start = 0;
        for (int k = handles.Length - 1; k >= 0; k--) if (handles[k] != 0) { start = k + 1; break; }
        // er-save-manager _alloc_gaitem: continue after the highest position in use, then wrap to the first free one.
        // A free entry is handle 0 and id 0xFFFFFFFF (observed in all 6 slots).
        return Enumerable.Range(start, handles.Length - start).Concat(Enumerable.Range(0, start))
            .Where(k => handles[k] == 0 && Ds3SlotLayout.U32(d, offs[k] + 4) == EmptyId).ToList();
    }

    /// <summary>Values observed in the input file (all slots): gaitem durability by row, inventory sort keys by row.</summary>
    sealed class ObservedFacts
    {
        readonly Dictionary<int, uint> _durability = new();   // weapon base row / armour id -> max durability seen
        readonly Dictionary<uint, uint> _sortExact = new();   // typed id - level -> sort key - level
        readonly Dictionary<uint, uint> _sortBase = new();    // weapon base row typed -> sort key - level

        public ObservedFacts(Ds3SaveFile file)
        {
            for (int s = 0; s < Ds3SaveFile.SlotCount; s++)
            {
                var d = file.Slot(s);
                if (d == null || Ds3SlotLayout.IsEmptySlot(d)) continue;
                Ds3SlotLayout L;
                try { L = Ds3SlotLayout.Parse(d); } catch (InvalidDataException) { continue; }
                int o = L.GaitemStart;
                for (int k = 0; k < Ds3SlotLayout.GaitemCount; k++)
                {
                    uint h = Ds3SlotLayout.U32(d, o);
                    bool large = h != 0 && (h & 0xF0000000) is TypeWeapon or TypeArmor;
                    if (large)
                    {
                        uint id = Ds3SlotLayout.U32(d, o + 4);
                        int row = RowKey(id);
                        uint dur = Ds3SlotLayout.U32(d, o + 8);
                        _durability[row] = Math.Max(_durability.GetValueOrDefault(row), dur);
                    }
                    o += large ? Ds3SlotLayout.GaitemLarge : Ds3SlotLayout.GaitemSmall;
                }
                foreach (var list in new[] { Ds3ItemList.Held, Ds3ItemList.Key, Ds3ItemList.Storage })
                    foreach (var e in L.Entries(list))
                    {
                        uint sort = e.Index >> 12;
                        int level = e.Kind == 0 && !IsAmmoId(e.Id) ? e.Id % 100 : 0;
                        uint flat = (sort - (uint)level) & 0xFFFFF;
                        _sortExact.TryAdd(e.TypedId - (uint)level, flat);
                        if (e.Kind == 0 && !IsAmmoId(e.Id)) _sortBase.TryAdd((uint)(e.Id - e.Id % 10000), flat);
                    }
            }
        }

        static bool IsAmmoId(int id) => id is >= 400000 and < 500000;
        /// <summary>Durability key: weapons by base row (level and infusion do not change it: inferred), else the id.</summary>
        public static int RowKey(uint typed)
        {
            int id = (int)(typed & 0x0FFFFFFF);
            return (typed >> 28) == 0 && !IsAmmoId(id) ? (id - id % 10000) : id | (int)((typed >> 28) << 28);
        }
        public uint? Durability(uint typed) => _durability.TryGetValue(RowKey(typed), out var v) ? v : null;
        /// <summary>Sort key for <paramref name="typed"/> at <paramref name="level"/>, copied from an entry of the same row.</summary>
        public uint? SortKey(uint typed, int level)
        {
            if (_sortExact.TryGetValue(typed - (uint)level, out var v)) return (v + (uint)level) & 0xFFFFF;
            return null;
        }
        public uint? SortKeyBase(int baseRow, int level) => _sortBase.TryGetValue((uint)baseRow, out var v) ? (v + (uint)level) & 0xFFFFF : null;
    }

    // the options' tables, else (UseDefaultParamTables) the Collection's DS3 build params (Ds3ParamTables.Default)
    IReadOnlyDictionary<int, int>? DurabilityTable => _opt.Durability ?? (_opt.UseDefaultParamTables ? Ds3ParamTables.Default?.Durability : null);
    IReadOnlyDictionary<int, int>? SortIdTable => _opt.SortIds ?? (_opt.UseDefaultParamTables ? Ds3ParamTables.Default?.SortIds : null);

    uint DurabilityFor(Ctx c, Resolved r, ObservedFacts facts)
    {
        if (r.IsAmmo) return 0; // observed: Standard Bolt gaitem durability 0
        int key = r.Kind == 0 ? r.BaseRow : r.StoredId;
        if (DurabilityTable is { } dt && dt.TryGetValue(key, out int dv) && dv >= 0) return (uint)dv;
        if (facts.Durability(r.Typed) is uint ov && ov > 0) return ov;
        c.Group($"durability unknown (no Durability table given, no gaitem of the same row in this file), wrote {_opt.FallbackDurability}; resting at a bonfire should repair it (needs in-game check)", Describe(r.Typed));
        return (uint)Math.Max(0, _opt.FallbackDurability);
    }

    uint SortKeyFor(Ctx c, Resolved r, ObservedFacts facts)
    {
        bool wa = r.Kind is 0 or 1 && !r.IsAmmo;
        if (facts.SortKey(r.Typed, r.Kind == 0 && !r.IsAmmo ? r.Upgrade : 0) is uint s) return s;
        int row = r.Kind == 0 ? r.BaseRow : r.StoredId;
        if (SortIdTable is { } st && st.TryGetValue(row, out int sid))
            return wa ? (uint)(sid * 100 + r.Upgrade) & 0xFFFFF : (uint)sid & 0xFFFFF;
        if (r.Kind == 0 && !r.IsAmmo && facts.SortKeyBase(r.BaseRow, r.Upgrade) is uint sb)
        {
            if (r.Infusion != 0) c.Group("inventory sort key copied from the uninfused row of the same weapon (menu sort order only)", Describe(r.Typed));
            return sb;
        }
        c.Group("inventory sort key unknown (no entry of the same row in this file, no SortIds table), wrote 0; expected to change only where the menu lists the item (needs in-game check)", Describe(r.Typed));
        return 0;
    }

    Resolved? Resolve(Ctx c, PlannedItem p, int i, bool allowMod)
    {
        string where = $"Items[{i}] ({p.Category} {p.Id})";
        if (p.Quantity < 1) { c.Problems.Add($"{where}: quantity {p.Quantity} < 1"); return null; }
        int infIdx = 0;
        if (!string.IsNullOrEmpty(p.Infusion) && !string.Equals(p.Infusion, "Normal", StringComparison.OrdinalIgnoreCase))
        {
            infIdx = Ds3ItemNames.InfusionNames.ToList().FindIndex(n => n.Length > 0 && string.Equals(n, p.Infusion, StringComparison.OrdinalIgnoreCase));
            if (infIdx <= 0) { c.Problems.Add($"{where}: unknown DS3 infusion '{p.Infusion}'"); return null; }
        }
        bool hasInf = infIdx > 0;
        switch (p.Category)
        {
            case ItemCategory.Weapon:
            case ItemCategory.Ammo:
            {
                if (p.Id is >= 400000 and < 500000 || p.Category == ItemCategory.Ammo)
                {
                    bool ammoPort = !_names.IsVanillaWeaponRow(p.Id) && Migration.GoodsPorts.Get(Game.Ds3, p.Id) != null;
                    if (p.Id is not (>= 400000 and < 500000) || !_names.IsVanillaWeaponRow(p.Id) && !ammoPort) { c.Problems.Add($"{where}: not a DS3 ammo row"); return null; }
                    if (ammoPort && !allowMod) { c.Problems.Add($"{where}: {p.Id} is a GearPort ammo port, which exists only in the Bonfire Collection build; this file is the vanilla DS30000.sl2 (pass AllowModIds to override)"); return null; }
                    if (p.Upgrade != 0 || hasInf) { c.Problems.Add($"{where}: ammo has no upgrade or infusion"); return null; }
                    if (p.Quantity > MaxHeldStack) { c.Problems.Add($"{where}: quantity {p.Quantity} is above {MaxHeldStack}, the most DS3 lets a character hold of any item; cap it and send the rest to the vault"); return null; }
                    return new Resolved(i, ItemCategory.Ammo, 0, p.Id, p.Id, 0, 0, p.Quantity, false, ammoPort, null);
                }
                if (p.Quantity != 1) { c.Problems.Add($"{where}: a weapon entry holds one weapon; list each copy separately"); return null; }
                if (p.Id == Ds3ItemNames.FistsId) { c.Problems.Add($"{where}: Fists is an equip placeholder the writer manages; leave it out"); return null; }
                if (p.Id < 0 || p.Id > 0x0FFFFFFF) { c.Problems.Add($"{where}: id out of range"); return null; }
                int idUp = p.Id % 100, idInf = p.Id % 10000 / 100, baseRow = p.Id - p.Id % 10000;
                if (idUp != 0 && p.Upgrade != 0 && idUp != p.Upgrade) { c.Problems.Add($"{where}: id says +{idUp} but Upgrade is {p.Upgrade}"); return null; }
                if (idInf != 0 && hasInf && idInf != infIdx) { c.Problems.Add($"{where}: id says infusion {idInf} but Infusion is '{p.Infusion}'"); return null; }
                int up = p.Upgrade != 0 ? p.Upgrade : idUp;
                int inf = hasInf ? infIdx : idInf;
                if (up is < 0 or > MaxWeaponUpgrade) { c.Problems.Add($"{where}: upgrade +{up} is outside 0-{MaxWeaponUpgrade}"); return null; }
                if (inf >= Ds3ItemNames.InfusionNames.Count) { c.Problems.Add($"{where}: infusion digit {inf} is not a DS3 infusion"); return null; }
                int stored = baseRow + inf * 100 + up;
                bool vanilla = _names.IsVanillaWeaponRow(baseRow);
                bool mod = !vanilla && _names.IsModWeaponRow(baseRow);
                if (!vanilla && !mod) { c.Problems.Add($"{where}: base row {baseRow} is neither a DS3 weapon row nor a DS2-in-DS3 mod row"); return null; }
                if (mod && !allowMod) { c.Problems.Add($"{where}: row {baseRow} exists only in the Bonfire Collection mod; this file is the vanilla DS30000.sl2 (pass AllowModIds to override)"); return null; }
                if (mod && inf != 0 && !Migration.Ds3ModInfusions.Has(baseRow, inf)) { c.Problems.Add($"{where}: mod weapon row {baseRow} has no {Ds3ItemNames.InfusionNames[inf]} row in the build (data/ref/ds3-mod-infusions.tsv, from GearPort ds3-infusions); refused"); return null; }
                if (vanilla && inf != 0 && !_names.IsVanillaWeaponRow(baseRow + inf * 100)) { c.Problems.Add($"{where}: row {baseRow + inf * 100} does not exist, so this weapon cannot take infusion {Ds3ItemNames.InfusionNames[inf]}"); return null; }
                if (up > 5) c.Group("upgrade above +5: boss and unique weapons stop at +5 and the writer cannot check a weapon's reinforce type without params", $"{where} +{up}");
                if (mod && Migration.ModWeaponMax.Get(Game.Ds3, baseRow) is int modMax && up > modMax) { c.Problems.Add($"{where}: upgrade +{up} is above this mod weapon's maximum +{modMax} (data/ref/ds3-weapon-max.tsv, from the Bonfire Collection build's ReinforceParamWeapon)"); return null; }
                if (mod && up > 0) c.Group("upgrade on a mod weapon row, stored base + level like every DS3 weapon, within the row's maximum from the Bonfire Collection build's params (needs in-game check)", $"{where} +{up}");
                return new Resolved(i, ItemCategory.Weapon, 0, stored, baseRow, up, inf, 1, false, mod, null);
            }
            case ItemCategory.Armor:
            {
                if (p.Quantity != 1) { c.Problems.Add($"{where}: an armour entry holds one piece"); return null; }
                if (p.Upgrade != 0 || hasInf) { c.Problems.Add($"{where}: DS3 armour has no upgrade or infusion"); return null; }
                if (p.Id is >= Ds3ItemNames.BareArmorFirst and <= Ds3ItemNames.BareArmorLast && p.Id % 1000 == 0) { c.Problems.Add($"{where}: bare armour is an equip placeholder the writer manages; leave it out"); return null; }
                bool vanilla = _names.IsVanillaArmorRow(p.Id);
                bool modRow = _names.IsModArmorRow(p.Id);
                if (!vanilla && !modRow) { c.Problems.Add($"{where}: not a DS3 armour row nor a DS2-in-DS3 mod row"); return null; }
                if (!vanilla && !allowMod) { c.Problems.Add($"{where}: row {p.Id} exists only in the Bonfire Collection mod; this file is the vanilla DS30000.sl2"); return null; }
                bool useMod = modRow && allowMod;
                if (vanilla && modRow && allowMod) c.Warnings.Add($"{where}: id {p.Id} is both a vanilla row and a mod row; written as the mod's piece (slot from ds2-armor-rows.tsv)");
                int piece = useMod ? _names.ModArmorSlot(p.Id) ?? -1 : p.Id / 1000 % 10;
                if (piece is < 0 or > 3) { c.Problems.Add($"{where}: cannot tell which armour piece row {p.Id} is"); return null; }
                return new Resolved(i, ItemCategory.Armor, 1, p.Id, p.Id, 0, 0, 1, false, !vanilla, piece);
            }
            case ItemCategory.Ring:
            case ItemCategory.Other:
            {
                if (p.Quantity != 1) { c.Problems.Add($"{where}: a ring entry holds one ring"); return null; }
                if (p.Upgrade != 0 || hasInf) { c.Problems.Add($"{where}: rings have no upgrade or infusion"); return null; }
                // A GearPort ring port (data/items/ring-ports.tsv, rows 25000+ of the Bonfire Collection build; 2026-11-10 the in-game
                // check found every one refused here)
                bool ringPort = !_names.IsAccessoryRow(p.Id) && p.Category == ItemCategory.Ring && Migration.RingPorts.Get(Game.Ds3, p.Id) != null;
                if (!_names.IsAccessoryRow(p.Id) && !ringPort) { c.Problems.Add($"{where}: not a DS3 ring/covenant row"); return null; }
                if (ringPort && !allowMod) { c.Problems.Add($"{where}: {p.Id} is a GearPort ring port, which exists only in the Bonfire Collection build; this file is the vanilla DS30000.sl2 (pass AllowModIds to override)"); return null; }
                if (p.Category == ItemCategory.Other && p.Id >= 20000) { c.Problems.Add($"{where}: category Other is only for covenant items (accessory rows below 20000)"); return null; }
                if (p.Category == ItemCategory.Ring && p.Id < 20000) { c.Problems.Add($"{where}: accessory rows below 20000 are covenants (category Other)"); return null; }
                return new Resolved(i, p.Category, 2, p.Id, p.Id, 0, 0, 1, false, ringPort, null);
            }
            case ItemCategory.Goods:
            case ItemCategory.Spell:
            {
                if (p.Upgrade != 0 || hasInf) { c.Problems.Add($"{where}: goods have no upgrade or infusion"); return null; }
                if (p.Id == Ds3ItemNames.HiddenDummyGoods) { c.Problems.Add($"{where}: goods 94 is a hidden placeholder the writer manages; leave it out"); return null; }
                if (!_names.IsGoodsRow(p.Id) && Migration.SpellPorts.Get(Game.Ds3, p.Id) is { } port)
                {
                    // A GearPort port (DS1/DS2 spell): a Magic + goods row of the Bonfire Collection build only.
                    if (!allowMod) { c.Problems.Add($"{where}: {port.Name} is a GearPort spell port, which exists only in the Bonfire Collection build; this file is the vanilla DS30000.sl2 (pass AllowModIds to override)"); return null; }
                    if (p.Quantity != 1) { c.Problems.Add($"{where}: a spell is held once"); return null; }
                    return new Resolved(i, ItemCategory.Spell, 4, p.Id, p.Id, 0, 0, 1, false, false, null);
                }
                if (!_names.IsGoodsRow(p.Id) && p.Category == ItemCategory.Goods && Migration.GoodsPorts.Get(Game.Ds3, p.Id) is { } gport)
                {
                    // A GearPort goods port (data/items/goods-ports.tsv, goods 1300+ of the Bonfire Collection build)
                    if (!allowMod) { c.Problems.Add($"{where}: {gport.Name} is a GearPort goods port, which exists only in the Bonfire Collection build; this file is the vanilla DS30000.sl2 (pass AllowModIds to override)"); return null; }
                    if (p.Quantity > MaxHeldStack) { c.Problems.Add($"{where}: quantity {p.Quantity} is above {MaxHeldStack}, the most DS3 lets a character hold of any item; cap it and send the rest to the vault"); return null; }
                    return new Resolved(i, ItemCategory.Goods, 4, p.Id, p.Id, 0, 0, p.Quantity, false, true, null);
                }
                if (!_names.IsGoodsRow(p.Id)) { c.Problems.Add($"{where}: not a DS3 goods/spell row"); return null; }
                if (p.Category == ItemCategory.Spell && !_names.IsMagicRow(p.Id)) { c.Problems.Add($"{where}: category Spell but {p.Id} is not a Magic row"); return null; }
                if (p.Quantity > MaxHeldStack) { c.Problems.Add($"{where}: quantity {p.Quantity} is above {MaxHeldStack}, the most DS3 lets a character hold of any item; cap it and send the rest to the vault"); return null; }
                bool key = KeyGoods.Contains(p.Id);
                if (Ds3ItemNames.IsEstus(p.Id)) c.Group("Estus quantity is the charges left until the next rest, not the flask's capacity (odd id = holds charges, even = empty)", where);
                return new Resolved(i, _names.IsMagicRow(p.Id) ? ItemCategory.Spell : ItemCategory.Goods, 4, p.Id, p.Id, 0, 0, p.Quantity, key, false, null);
            }
            default:
                c.Problems.Add($"{where}: unsupported category");
                return null;
        }
    }

    // =====================================================================================================
    // Applying

    void ApplyItems(Ds3ByteEditor ed, Ds3SlotLayout L, ItemPlan ip)
    {
        int held = L.HeldInventory, keyBase = L.HeldInventory + Ds3SlotLayout.KeyCountRel;
        int EntryOff(bool key, int pos) => (key ? keyBase : held) + 4 + pos * Ds3SlotLayout.EntrySize;

        var offs = GaitemOffsets(ed.Data, L);
        // 2. Id changes of kept weapons: the gaitem entry keeps its handle and takes the new id (er-save-manager set_weapon_id).
        foreach (var f in ip.Finals.Where(f => f.Original != null && f.TypedId != f.Original.TypedId && f.IsGaitemItem))
        {
            int pos = (int)(f.Handle & 0xFFFF);
            int o = offs[pos];
            if (ed.U32(o) != f.Handle) throw new InvalidOperationException("gaitem handle moved");
            ed.WriteU32(o + 4, f.TypedId);
        }
        // 3. Removed entries: handle 0, id 0xFFFFFFFF, quantity 0; common entries keep index 0x80 + position (the pattern
        //    the game leaves where an item was used up: observed in 4 slots); key entries get index 0 (observed key lists).
        foreach (var e in ip.Removed)
        {
            int o = EntryOff(e.Key, e.Position);
            ed.WriteU32(o, 0); ed.WriteU32(o + 4, EmptyId); ed.WriteU32(o + 8, 0);
            ed.WriteU32(o + 12, e.Key ? 0u : (uint)(CommonIndexBase + e.Position));
        }
        // 4. Kept and new entries.
        foreach (var f in ip.Finals)
        {
            if (f.Original != null && f.Original.TypedId == f.TypedId && f.Original.Quantity == f.Quantity && f.Original.Index == f.Index) continue;
            int o = EntryOff(f.Key, f.Position);
            ed.WriteU32(o, f.Handle); ed.WriteU32(o + 4, f.TypedId); ed.WriteU32(o + 8, f.Quantity); ed.WriteU32(o + 12, f.Index);
        }
        // 4b. The storage box: removed entries as the game leaves them (handle 0, id 0xFFFFFFFF, quantity 0, index 0: observed
        //     where it moved items out of the held list into the box), kept and new entries, count = entries, last index.
        if (ip.StorageSet)
        {
            int sb = L.Storage;
            int StoreOff(int pos) => sb + 4 + pos * Ds3SlotLayout.EntrySize;
            foreach (var e in ip.StorageRemoved)
            {
                int o = StoreOff(e.Position);
                ed.WriteU32(o, 0); ed.WriteU32(o + 4, EmptyId); ed.WriteU32(o + 8, 0); ed.WriteU32(o + 12, 0);
            }
            foreach (var f in ip.StorageFinals)
            {
                if (f.Original != null && f.Original.TypedId == f.TypedId && f.Original.Quantity == f.Quantity && f.Original.Index == f.Index) continue;
                int o = StoreOff(f.Position);
                ed.WriteU32(o, f.Handle); ed.WriteU32(o + 4, f.TypedId); ed.WriteU32(o + 8, f.Quantity); ed.WriteU32(o + 12, f.Index);
            }
            if (ed.U32(sb) != (uint)ip.StorageFinals.Count) ed.WriteU32(sb, (uint)ip.StorageFinals.Count);
            if (ed.U32(sb + Ds3SlotLayout.LastIndexRel) != ip.StorageLastIndex) ed.WriteU32(sb + Ds3SlotLayout.LastIndexRel, ip.StorageLastIndex);
        }
        // 5. Counters: held count moves by the number of entries added/removed (it is real entries + 2 in every slot seen);
        //    key count is the exact key entry count; the held last-index field is the high-water mark of 0x80 + position.
        ed.WriteU32(held, (uint)(ed.U32(held) + ip.HeldCountDelta));
        ed.WriteU32(keyBase, (uint)(ed.U32(keyBase) + ip.KeyCountDelta));
        ed.WriteU32(held + Ds3SlotLayout.LastIndexRel, ip.NewLastIndex);
        // 6. Equipment: index position, id without nibble, handle; plus the typed id in the second id copy.
        int G = L.GaitemEnd;
        for (int k = 0; k < Ds3SlotLayout.EquipSlotCount; k++)
        {
            var f = ip.Equip[k];
            uint index = f == null ? EmptyId : f.IndexPos, id = f == null ? EmptyId : f.TypedId & 0x0FFFFFFF, handle = f?.Handle ?? 0;
            uint copy = f == null ? EmptyId : f.TypedId;
            ed.WriteU32(G + Ds3SlotLayout.RelEquipIndexes + 4 * k, index);
            ed.WriteU32(G + Ds3SlotLayout.RelEquipIds + 4 * k, id);
            ed.WriteU32(G + Ds3SlotLayout.RelEquipHandles + 4 * k, handle);
            ed.WriteU32(L.IdCopy + 4 * k, copy);
        }
        // 7. Quick slots whose item went away.
        // 7a. Quick slots on an entry whose id flipped (Estus): the id copy follows, the record's handle stays (observed).
        foreach (var (k, typed) in ip.QuickIdCopy)
            ed.WriteU32(L.IdCopy + 4 * (Ds3SlotLayout.EquipSlotCount + k), typed);
        foreach (int k in ip.QuickToClear)
        {
            ed.WriteU32(L.QuickItems + 8 * k, 0);
            ed.WriteU32(L.QuickItems + 8 * k + 4, EmptyId);
            ed.WriteU32(L.IdCopy + 4 * (Ds3SlotLayout.EquipSlotCount + k), EmptyId);
        }
    }

    /// <summary>Load-screen entry of the slot: name, level, play time (slot ms / 1000), soul memory, the 22 equipped ids and
    /// their typed form (handle type nibble | id &amp; 0x7FFFFF, 0 when empty: er-save-manager character_ops.py; this formula
    /// reproduces the stored values in all 6 of Michael's slots).</summary>
    /// <summary>Slot header (u32 offset, u32 size) of the section that starts with the position: the same layout as DSR's
    /// (f32 x, y, z at +4, 1.0 at +0x10, facing in radians at +0x18). Michael's MP (slot 0) stood exactly at Firelink's
    /// SpawnPoint region 4002950 there, and the section moved with the save's layout (docs/research/warp-preload.md).</summary>
    public const int HeaderMap = 0x08, HeaderPositionSection = 0x48, PosX = 0x04, PosOne = 0x10, PosAngle = 0x18, PosSectionMin = 0x1C;

    /// <summary>Where a DS3 slot says the character stands, or null when the section is not recognised.</summary>
    public static (uint Map, int Section, float X, float Y, float Z, float Angle)? ReadSpawn(byte[] slot)
    {
        if (slot.Length < HeaderPositionSection + 8) return null;
        uint map = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(slot.AsSpan(HeaderMap));
        int sect = System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(slot.AsSpan(HeaderPositionSection));
        int size = System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(slot.AsSpan(HeaderPositionSection + 4));
        if (sect < 0x1000 || size < PosSectionMin || (long)sect + size > slot.Length) return null;
        float F(int at) => System.Buffers.Binary.BinaryPrimitives.ReadSingleLittleEndian(slot.AsSpan(sect + at));
        float x = F(PosX), y = F(PosX + 4), z = F(PosX + 8), angle = F(PosAngle);
        if (F(PosOne) != 1f || !float.IsFinite(x) || !float.IsFinite(y) || !float.IsFinite(z) || !float.IsFinite(angle) || MathF.Abs(angle) > 7f) return null;
        if ((map & 0xFFFF) != 0 || (map >> 24) is < 30 or > 99) return null;
        return (map, sect, x, y, z, angle);
    }

    /// <summary>Warp preload: the slot (after any gaitem growth, so the header is the edited one) stands at the spawn: header
    /// map, position, facing, and the last bonfire (the save's candidate field, the bonfire entity) when it differs.
    /// Returns a problem (the write is refused) when the section or the last-bonfire field is not recognised.</summary>
    static string? ApplySpawn(Ds3ByteEditor ed, Ds3SlotLayout layout, Launch.BonfireSpawn s, int slot, List<string> checks)
    {
        if (ReadSpawn(ed.Data) is not { } cur) return $"Spawn: slot {slot}'s position section (header +0x{HeaderPositionSection:X}) is not recognised; nothing written";
        if (layout.LastBonfireCandidate is not int last || last is < 3_000_000 or > 5_999_999)
            return $"Spawn: slot {slot}'s last-bonfire field does not hold a bonfire entity; nothing written";
        if (s.Area is < 30 or > 99 || s.Block is < 0 or > 9) return $"Spawn: {s} is not a DS3 map position";
        if (cur.Map != s.MapId) ed.WriteU32(HeaderMap, s.MapId);
        ed.WriteU32(cur.Section + PosX, BitConverter.SingleToUInt32Bits(s.X));
        ed.WriteU32(cur.Section + PosX + 4, BitConverter.SingleToUInt32Bits(s.Y));
        ed.WriteU32(cur.Section + PosX + 8, BitConverter.SingleToUInt32Bits(s.Z));
        ed.WriteU32(cur.Section + PosAngle, BitConverter.SingleToUInt32Bits(s.AngleRad));
        if (last != s.LastBonfire) ed.WriteI32(layout.DeathsSentinelField + 4, s.LastBonfire);
        checks.Add($"spawn: slot {slot} set to stand at {s} (position section +0x{cur.Section:X}, was 0x{cur.Map:X8} ({cur.X}, {cur.Y}, {cur.Z}); last bonfire {last})");
        return null;
    }

    static void SyncSummary(Ds3ByteEditor sed, byte[] slot, int slotIndex)
    {
        var L = Ds3SlotLayout.Parse(slot);
        int e = Ds3Summary.EntryBase + Ds3Summary.EntryStride * slotIndex;
        int G = L.GaitemEnd;
        sed.WriteBytes(e + Ds3Summary.EntName, slot.AsSpan(G + Ds3SlotLayout.RelName, 34));
        sed.WriteU32(e + Ds3Summary.EntLevel, (uint)L.Player(Ds3SlotLayout.RelSoulLevel));
        sed.WriteU32(e + Ds3Summary.EntPlayTimeSeconds, L.PlayTimeMs / 1000);
        sed.WriteU32(e + Ds3Summary.EntSoulMemory, (uint)L.Player(Ds3SlotLayout.RelSoulMemory));
        for (int k = 0; k < Ds3SlotLayout.EquipSlotCount; k++)
        {
            var (_, id, handle) = L.Equip(k);
            sed.WriteU32(e + Ds3Summary.EntEquipIds + 4 * k, id);
            sed.WriteU32(e + Ds3Summary.EntTypedEquipIds + 4 * k, id == EmptyId ? 0 : (handle & 0xF0000000) | (id & 0x7FFFFF));
        }
    }

    // =====================================================================================================
    // Verification

    void Verify(Ctx c, Ds3SaveFile input, string inFull, string outFull, WritePlan plan, ItemPlan? ip, Ds3ByteEditor ed, Ds3ByteEditor sed,
        byte[] slotOrig, byte[] sumOrig, Dictionary<string, byte[]> edited, string? newName, int[]? newStats, int? newSl)
    {
        ReadOnlySpan<byte> inRaw = input.RawSpan;
        byte[] outRaw;
        try { outRaw = File.ReadAllBytes(outFull); } catch (IOException ex) { c.Problems.Add($"cannot re-read output: {ex.Message}"); return; }
        if (outRaw.Length != inRaw.Length) { c.Problems.Add($"output is {outRaw.Length} bytes, input {inRaw.Length}"); return; }

        // (a) every byte outside the re-encrypted entries is identical; inside them the IV is unchanged.
        var ranges = edited.Keys.Select(n => input.EntryLocation(n)!.Value).OrderBy(r => r.Offset).ToList();
        long pos = 0;
        foreach (var (off, size) in ranges)
        {
            if (!inRaw.Slice((int)pos, (int)(off - pos)).SequenceEqual(outRaw.AsSpan((int)pos, (int)(off - pos)))) { c.Problems.Add($"bytes 0x{pos:X}-0x{off:X} outside the edited entries differ"); return; }
            if (!inRaw.Slice((int)off + 16, 16).SequenceEqual(outRaw.AsSpan((int)off + 16, 16))) { c.Problems.Add("an edited entry's IV changed"); return; }
            pos = off + size;
        }
        if (!inRaw.Slice((int)pos).SequenceEqual(outRaw.AsSpan((int)pos))) { c.Problems.Add("bytes after the last edited entry differ"); return; }
        c.Checks.Add($"raw file: same length ({outRaw.Length} bytes); every byte outside {(edited.Count == 0 ? "(no entry)" : string.Join(", ", edited.Keys))} identical to the input; edited entries keep their offset, size and IV");

        // (b) the container decrypts, MD5s match, untouched entries decrypt to the same plaintext.
        Ds3SaveFile output;
        try { output = Ds3SaveFile.Parse(outRaw, outFull); } catch (InvalidDataException ex) { c.Problems.Add($"output does not open: {ex.Message}"); return; }
        foreach (var p in output.Problems) c.Problems.Add($"output container: {p}");
        if (c.Problems.Count > 0) return;
        int same = 0;
        foreach (var name in input.EntryNames)
        {
            var a = input.Entry(name)!; var b = output.Entry(name);
            if (b == null) { c.Problems.Add($"{name} missing from output"); return; }
            if (edited.TryGetValue(name, out var want))
            {
                if (!b.AsSpan().SequenceEqual(want)) { c.Problems.Add($"{name}: decrypted output differs from the edited plaintext"); return; }
            }
            else if (!a.AsSpan().SequenceEqual(b)) { c.Problems.Add($"{name}: untouched entry changed"); return; }
            else same++;
        }
        c.Checks.Add($"output container: every MD5 valid; {same} untouched entr(ies) decrypt byte-identical; {edited.Count} edited entr(ies) decrypt to exactly the edited plaintext");

        // (c) inside the edited entries: only recorded writes and gaitem insertions differ.
        if (edited.ContainsKey(Ds3SaveFile.SlotEntry(plan.Slot)))
        {
            string? why = ed.VerifyOnlyRecordedChanges(slotOrig, ed.Data, out int w, out int ins, out int dropped);
            if (why != null) { c.Problems.Add($"slot diff: {why}"); return; }
            var NLtail = Ds3SlotLayout.Parse(ed.Data);
            if (dropped != ins) { c.Problems.Add($"slot diff: {dropped} bytes dropped for {ins} inserted"); return; }
            var OL = Ds3SlotLayout.Parse(slotOrig);
            if (ins > 0 && OL.UsedEnd + ins != NLtail.UsedEnd) { c.Problems.Add("slot diff: directory end did not move by the inserted size"); return; }
            if (ins > 0 && ed.EditEnd - ins < OL.UsedEnd) { c.Problems.Add("slot diff: dropped bytes overlap a directory section"); return; }
            c.Checks.Add($"slot diff: {w} byte(s) written in place, {ins} byte(s) inserted (gaitem growth; the same number of stale bytes dropped from after the last section at 0x{OL.UsedEnd:X}); every other byte identical to the input");
        }
        if (edited.ContainsKey(Ds3SaveFile.SummaryEntry))
        {
            string? why = sed.VerifyOnlyRecordedChanges(sumOrig, sed.Data, out int w, out _, out _);
            if (why != null) { c.Problems.Add($"USER_DATA010 diff: {why}"); return; }
            int lo = Ds3Summary.EntryBase + Ds3Summary.EntryStride * plan.Slot, hi = lo + Ds3Summary.EntryStride;
            bool InLastSlotField((int Offset, int Length) t) =>
                plan.MakeLastPlayed && t.Offset >= Ds3Summary.LastSlotField && t.Offset + t.Length <= Ds3Summary.LastSlotField + 4;
            if (sed.Touched.Any(t => (t.Offset < lo || t.Offset + t.Length > hi) && !InLastSlotField(t)))
            { c.Problems.Add("USER_DATA010: a write fell outside the slot's summary entry and the last-loaded-slot field"); return; }
            c.Checks.Add($"USER_DATA010 diff: {w} byte(s) changed, all inside summary entry {plan.Slot}{(plan.MakeLastPlayed ? " or the last-loaded-slot field" : "")}");
        }

        // (d) re-read with the reader and compare every planned field.
        var reader = new Ds3SaveReader(_names);
        GameCharacter? ch;
        try { ch = reader.ReadSlot(output, plan.Slot); }
        catch (InvalidDataException ex) { c.Problems.Add($"reader cannot read the written slot: {ex.Message}"); return; }
        if (ch == null) { c.Problems.Add("reader reports the slot as free after the write"); return; }
        var NL = Ds3SlotLayout.Parse(output.Slot(plan.Slot)!);
        int fieldsChecked = 0;
        if (newName != null) { fieldsChecked++; if (ch.Name != newName) c.Problems.Add($"re-read name '{ch.Name}' != '{newName}'"); }
        if (newStats != null)
        {
            fieldsChecked++;
            var got = ch.Stats.Select(s => s.Value).ToArray();
            if (!got.SequenceEqual(newStats)) c.Problems.Add($"re-read stats {string.Join(" ", got)} != {string.Join(" ", newStats)}");
            if (ch.SoulLevel != newSl) c.Problems.Add($"re-read soul level {ch.SoulLevel} != {newSl}");
        }
        if (plan.Souls is long s) { fieldsChecked++; if (ch.Souls != s) c.Problems.Add($"re-read souls {ch.Souls} != {s}"); }
        if (plan.Spawn is { } wantS)
        {
            fieldsChecked++;
            var at = output.Slot(plan.Slot) is { } os ? ReadSpawn(os) : null;
            var lay = output.Slot(plan.Slot) is { } os2 ? Ds3SlotLayout.Parse(os2) : null;
            if (at is not { } a || a.Map != wantS.MapId || a.X != wantS.X || a.Y != wantS.Y || a.Z != wantS.Z || a.Angle != wantS.AngleRad || lay?.LastBonfireCandidate != wantS.LastBonfire)
                c.Problems.Add($"re-read: spawn planned {wantS}, read back {(at is { } r ? $"0x{r.Map:X8} ({r.X}, {r.Y}, {r.Z}) facing {r.Angle}" : "no position section")}, last bonfire {lay?.LastBonfireCandidate}");
        }
        if (plan.Humanity is { } wantH && ch != null)
        {
            fieldsChecked++;
            if (Saves.HumanityReader.ReadDs3(output, ch)?.IsHuman != wantH.IsHuman) c.Problems.Add($"re-read: Embered is not {wantH.IsHuman}");
        }
        if (plan.Attuned != null)
        {
            fieldsChecked++;
            var got = NL.AttunedSpells();
            if (!got.SequenceEqual(plan.Attuned)) c.Problems.Add($"re-read attuned {string.Join(",", got)} != {string.Join(",", plan.Attuned)}");
            var spells = (ch.Equipped?.Spells ?? []).Where(x => x != null).Select(x => x!.Value).ToList();
            if (!spells.SequenceEqual(plan.Attuned)) c.Problems.Add($"re-read loadout spells {string.Join(",", spells)} != Attuned");
            for (int k = 0; k < Ds3SlotLayout.AttunementSlots; k++)
            {
                uint id = Ds3SlotLayout.U32(NL.Data, NL.Attunement + 8 * k), tail = Ds3SlotLayout.U32(NL.Data, NL.Attunement + 8 * k + 4);
                bool ok = k < plan.Attuned.Count ? id == (uint)plan.Attuned[k] && tail == AttunedTail : id == EmptyId && tail == 0;
                if (!ok) c.Problems.Add($"attunement record {k} reads back (0x{id:X}, 0x{tail:X})");
            }
            int sel = (int)Ds3SlotLayout.U32(NL.Data, NL.Attunement + Ds3SlotLayout.AttunementSlots * 8);
            if (plan.Attuned.Count == 0 ? sel != -1 : sel < 0 || sel >= plan.Attuned.Count)
                c.Problems.Add($"selected attunement record {sel} is outside the {plan.Attuned.Count} attuned");
            else c.Checks.Add($"attunement: {plan.Attuned.Count} record(s) read back in order, the rest empty, selected record {sel}");
        }
        if (ch.Warnings.Any(w => w.StartsWith("soul level") && w.Contains("attribute sum"))) c.Problems.Add("re-read: soul level != attribute sum - 89");
        foreach (var w in ch.Warnings.Where(w => w.Contains("do not match the held inventory") || w.Contains("differ from their gaitem entry") || (edited.Count > 0 && w.StartsWith("load-screen"))))
            c.Problems.Add($"re-read warning: {w}");

        if (ip != null)
        {
            if (ip.ItemsSet)
            {
                fieldsChecked++;
                var expect = ip.Resolved.Select(r => ((int)(r.Typed & 0x0FFFFFFF), r.Quantity))
                    .Concat(ip.AutoKept.Select(f => ((int)(f.TypedId & 0x0FFFFFFF), (int)f.Quantity)))
                    .OrderBy(x => x).ToList();
                var got = ch.Inventory.Where(x => !x.InStorage).Select(x => (x.Id, x.Quantity)).OrderBy(x => x).ToList();
                if (!expect.SequenceEqual(got))
                {
                    var missing = expect.Except(got).Take(5); var extra = got.Except(expect).Take(5);
                    c.Problems.Add($"re-read inventory != plan (missing {string.Join(", ", missing)}; extra {string.Join(", ", extra)})");
                }
                if (ip.StorageSet)
                {
                    var wantBox = ip.StorageResolved.Select(r => ((int)(r.Typed & 0x0FFFFFFF), r.Quantity)).OrderBy(x => x).ToList();
                    var gotBox = ch.Inventory.Where(x => x.InStorage).Select(x => (x.Id, x.Quantity)).OrderBy(x => x).ToList();
                    if (!wantBox.SequenceEqual(gotBox))
                        c.Problems.Add($"re-read storage box != plan (missing {string.Join(", ", wantBox.Except(gotBox).Take(5))}; extra {string.Join(", ", gotBox.Except(wantBox).Take(5))})");
                    uint sc = Ds3SlotLayout.U32(NL.Data, NL.Storage);
                    if (sc != NL.Entries(Ds3ItemList.Storage).Count()) c.Problems.Add($"storage count {sc} != storage entries");
                    uint sl = Ds3SlotLayout.U32(NL.Data, NL.Storage + Ds3SlotLayout.LastIndexRel);
                    if (ip.StorageFinals.Any(f => f.Original == null && (f.Index & 0xFFF) == CommonIndexBase + f.Position && (f.Index & 0xFFF) > sl)) c.Problems.Add("a new storage entry's index is above the storage last-index field");
                    if (c.Problems.Count == 0) c.Checks.Add($"storage box: {gotBox.Count} entr(ies) read back as planned, count {sc}, last index 0x{sl:X}");
                }
                foreach (var r in ip.Resolved)
                {
                    var hit = ch.Inventory.FirstOrDefault(x => !x.InStorage && x.Id == r.StoredId);
                    if (hit != null && r.Kind == 0 && !r.IsAmmo && (hit.Upgrade != r.Upgrade || (hit.Infusion ?? "") != (r.Infusion == 0 ? "" : Ds3ItemNames.InfusionNames[r.Infusion])))
                        c.Problems.Add($"re-read {hit.Name}: upgrade/infusion {hit.Upgrade}/{hit.Infusion} != {r.Upgrade}/{r.Infusion}");
                }
            }
            // Equip slots: the written triple must match the final entries, and the reader's loadout must match the plan.
            for (int k = 0; k < Ds3SlotLayout.EquipSlotCount; k++)
            {
                var f = ip.Equip[k];
                var (index, id, handle) = NL.Equip(k);
                bool ok = f == null ? index == EmptyId && id == EmptyId && handle == 0
                    : index == f.IndexPos && id == (f.TypedId & 0x0FFFFFFF) && handle == f.Handle;
                if (!ok) c.Problems.Add($"equip slot {k} reads back (0x{index:X}, 0x{id:X}, 0x{handle:X})");
                if (Ds3SlotLayout.U32(NL.Data, NL.IdCopy + 4 * k) != (f == null ? EmptyId : f.TypedId)) c.Problems.Add($"equip slot {k}: second id copy wrong");
            }
            if (plan.Equipped is { } lo)
            {
                fieldsChecked++;
                int? Want(int? idx) => idx is int i && ip.ByPlanIndex.TryGetValue(i, out var f) ? (int)(f.TypedId & 0x0FFFFFFF) : null;
                int?[] Pad(int?[]? a, int n) => Enumerable.Range(0, n).Select(j => a != null && j < a.Length ? Want(a[j]) : null).ToArray();
                var e = ch.Equipped!;
                bool same3(int?[] a, int?[] b) => a.SequenceEqual(b);
                if (!same3(e.RightHand, Pad(lo.RightHand, 3))) c.Problems.Add($"re-read right hand {Fmt(e.RightHand)} != {Fmt(Pad(lo.RightHand, 3))}");
                if (!same3(e.LeftHand, Pad(lo.LeftHand, 3))) c.Problems.Add($"re-read left hand {Fmt(e.LeftHand)} != {Fmt(Pad(lo.LeftHand, 3))}");
                if (e.Head != Want(lo.Head) || e.Chest != Want(lo.Chest) || e.Hands != Want(lo.Hands) || e.Legs != Want(lo.Legs))
                    c.Problems.Add($"re-read armour {e.Head}/{e.Chest}/{e.Hands}/{e.Legs} != {Want(lo.Head)}/{Want(lo.Chest)}/{Want(lo.Hands)}/{Want(lo.Legs)}");
                if (!same3(e.Rings, Pad(lo.Rings, 4))) c.Problems.Add($"re-read rings {Fmt(e.Rings)} != {Fmt(Pad(lo.Rings, 4))}");
            }
            // Gaitem: new entries hold what was planned; every weapon/armour entry resolves.
            foreach (var f in ip.Allocations)
                if (NL.GaitemItemId(f.Handle) != f.TypedId) c.Problems.Add($"new gaitem 0x{f.Handle:X8} does not read back");
            // Counters.
            int realHeld = NL.Entries(Ds3ItemList.Held).Count() + ReadList(NL.Data, NL.HeldInventory, Ds3SlotLayout.CommonCap, false).Count(x => x.Handle == PlaceholderHandle);
            int origReal = ip.Existing.Count(x => !x.Key);
            uint origCount = Ds3SlotLayout.U32(slotOrig, Ds3SlotLayout.Parse(slotOrig).HeldInventory);
            uint newCount = Ds3SlotLayout.U32(NL.Data, NL.HeldInventory);
            if (newCount - realHeld != origCount - origReal) c.Problems.Add($"held count {newCount} breaks the count - entries invariant ({origCount} - {origReal} before)");
            uint keyCount = Ds3SlotLayout.U32(NL.Data, NL.HeldInventory + Ds3SlotLayout.KeyCountRel);
            if (keyCount != NL.Entries(Ds3ItemList.Key).Count()) c.Problems.Add($"key count {keyCount} != key entries");
            uint last = Ds3SlotLayout.U32(NL.Data, NL.HeldInventory + Ds3SlotLayout.LastIndexRel);
            if (NL.Entries(Ds3ItemList.Held).Any(x => (x.Index & 0xFFF) > last)) c.Problems.Add("an entry's index is above the last-index field");
            c.Checks.Add($"counters: held count {newCount} (entries + {newCount - realHeld}, as before), key count {keyCount}, last index 0x{last:X}");
        }
        // Summary agrees with the slot.
        var sum = new Ds3Summary(output.SummaryData!);
        if (edited.Count > 0)
        {
            if (sum.Name(plan.Slot) != ch.Name || sum.Level(plan.Slot) != ch.SoulLevel || sum.PlayTimeSeconds(plan.Slot) != (int)(NL.PlayTimeMs / 1000) || sum.SoulMemory(plan.Slot) != ch.SoulMemory)
                c.Problems.Add("load-screen summary does not agree with the slot (name/level/play time/soul memory)");
            for (int k = 0; k < Ds3SlotLayout.EquipSlotCount; k++)
                if (Ds3SlotLayout.U32(output.SummaryData!, Ds3Summary.EntryBase + Ds3Summary.EntryStride * plan.Slot + Ds3Summary.EntEquipIds + 4 * k) != NL.Equip(k).Id)
                { c.Problems.Add($"load-screen equip id {k} does not match the slot"); break; }
            c.Checks.Add($"load-screen summary {plan.Slot}: name '{sum.Name(plan.Slot)}', level {sum.Level(plan.Slot)}, play time {sum.PlayTimeSeconds(plan.Slot)} s, soul memory {sum.SoulMemory(plan.Slot)} and the 22 equip ids agree with the slot");
        }
        if (plan.MakeLastPlayed)
        {
            if (sum.LastLoadedSlot != plan.Slot) c.Problems.Add($"MakeLastPlayed: re-read last-loaded slot is {sum.LastLoadedSlot}, not {plan.Slot}");
            else c.Checks.Add($"MakeLastPlayed: re-read USER_DATA010 +0x{Ds3Summary.LastSlotField:X} = {plan.Slot}");
        }
        else if (sum.LastLoadedSlot != new Ds3Summary(input.SummaryData!).LastLoadedSlot)
            c.Problems.Add("last-loaded slot changed although MakeLastPlayed is false");
        // The other slots still read as before.
        var oldReader = new Ds3SaveReader(_names);
        for (int s2 = 0; s2 < Ds3SaveFile.SlotCount; s2++)
        {
            if (s2 == plan.Slot) continue;
            if (Ds3SaveReader.IsSlotOccupied(input, s2) != Ds3SaveReader.IsSlotOccupied(output, s2)) c.Problems.Add($"slot {s2} occupancy changed");
        }
        if (c.Problems.Count == 0) c.Checks.Add($"re-read with Ds3SaveReader: {fieldsChecked} planned field group(s) match");
        _ = oldReader; _ = inFull;
    }

    static string Fmt(int?[] a) => "[" + string.Join(", ", a.Select(x => x?.ToString() ?? "-")) + "]";
}

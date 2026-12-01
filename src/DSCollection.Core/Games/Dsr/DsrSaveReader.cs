using System.Text;
using DSCollection.Core.Model;
using L = DSCollection.Core.Games.Dsr.DsrSaveLayout;

namespace DSCollection.Core.Games.Dsr;

/// <summary>DSR-only values that GameCharacter has no field for.</summary>
public sealed record DsrSlotDetails(
    int Slot,
    int Humanity,
    int ClassId,
    string? ClassName,
    int Gender,
    int Covenant,
    long SoulsEarned,
    int AnchorShift);

/// <summary>
/// Reads characters from a Dark Souls Remastered save (DRAKS0005.sl2, normally
/// Documents/NBGI/DARK SOULS REMASTERED/&lt;id&gt;/). Read-only: it never writes.
///
/// UNVERIFIED: no real DSR save has been read by this code yet. The container and crypto are cross-checked against five
/// open-source tools and exercised by a synthetic round trip (<see cref="DsrSyntheticSave"/>); every field offset comes
/// from those tools (docs/research/save-dsr.md) and is reported as unverified in GameCharacter.Warnings until
/// <see cref="DsrSaveLayout.VerifiedAgainstRealSave"/> is set.
///
/// Slots are numbered 1-10 = USER_DATA000-009 = the load menu's order. Item ids are param row ids with the upgrade level
/// removed (weapon infusion paths stay in the id, as the params key them). Boss/event flags: <see cref="IsFlagSet"/>.
/// </summary>
public sealed class DsrSaveReader : ISaveReader
{
    /// <summary>Level-up menu order (Vitality, Attunement, Endurance, Strength, Dexterity, Resistance, Intelligence, Faith).</summary>
    public static IReadOnlyList<string> StatNames { get; } = ["VIT", "ATN", "END", "STR", "DEX", "RES", "INT", "FTH"];

    static readonly int[] StatOffsets = [L.Vitality, L.Attunement, L.Endurance, L.Strength, L.Dexterity, L.Resistance, L.Intelligence, L.Faith];

    /// <summary>Class ids 0-9 (DSRSave PlayerClass, sl2-analyzer DS1_CLASS, DSR-Gadget Classes.txt agree).</summary>
    public static IReadOnlyList<string> ClassNames { get; } =
        ["Warrior", "Knight", "Wanderer", "Thief", "Bandit", "Hunter", "Sorcerer", "Pyromancer", "Cleric", "Deprived"];

    /// <summary>(starting SL, sum of the 8 starting attributes) per class, from docs/research/stats-dsr.md (2 wikis agree).</summary>
    static readonly (int Sl, int Sum)[] ClassStart = [(4, 86), (5, 86), (3, 86), (5, 86), (4, 86), (4, 86), (3, 82), (1, 84), (2, 84), (6, 88)];

    /// <summary>(starting SL, sum of the 8 starting attributes) of class id 0-9, or null for another id.</summary>
    public static (int Sl, int Sum)? ClassStartOf(int classId) => classId >= 0 && classId < ClassStart.Length ? ClassStart[classId] : null;

    /// <summary>One warning per layout field group, added to every character until the layout is checked on one of Michael's saves.</summary>
    public static IReadOnlyList<string> UnverifiedLayoutWarnings { get; } =
    [
        "DSR layout not yet compared with the game screen: offsets come from open-source editors, checked on a third-party sample and read consistently on Michael's own save (5 characters, 2026-10-29); see docs/research/save-dsr.md and docs/milestone1-results.md.",
        "Name/stats/SL/souls/humanity/class/gender: character entry +0x90 (VIT) .. +0x11E (class); 4 sources agree and the real third-party save reads a consistent Warrior; not checked on Michael's saves.",
        "NewGamePlus: alfizari's fixed spot (anchor + 0x1E3A7) and DSRSave's pattern1 - 0xBC0 are both read and must agree; both read 0 on the one real save (an NG character), so a non-zero NG+ has never been checked.",
        "Deaths: u32 found by searching for [deaths][FFFFFFFF][last bonfire][2048] (sl2-analyzer's struct; it moves between saves). er-save-manager locates the flags from the same record, and Elden Ring's equivalent field is total_deaths_count; values on Michael's saves are plausible (0-55), but no die-once diff yet.",
        "PlayTime: menu entry USER_DATA010 record +40, record stride 400; matched name/SL/occupancy on the real third-party save; not checked on Michael's saves.",
        "Inventory: fixed 2048-record array at +0x360 (key items at 0-63, Fists at 64); checked on the real third-party save; not on Michael's saves.",
        "Equipped: item-id array at +0x304 with index array at +0x298 (DSRSave); indices matched the inventory on the real third-party save (weapons and armor only; rings were empty there). Attuned spells are not located: Equipped.Spells is always empty.",
        "BossesDefeated: event-flag region = deaths + 0x11 (searched per save) with DSR-Gadget's addressing. On the real third-party save only Asylum Demon (flag 16) is set, consistent with its items; 8-digit boss flags were never seen set on a real save here.",
    ];

    readonly DsrItemNames _names;
    readonly DsrBossTable _bosses;
    readonly IReadOnlyList<Difficulty.BonfireTier> _bonfires;

    public DsrSaveReader(DsrItemNames? names = null, DsrBossTable? bosses = null, IReadOnlyList<Difficulty.BonfireTier>? bonfires = null)
    {
        _names = names ?? new DsrItemNames();
        _bosses = bosses ?? new DsrBossTable();
        // The 21 warp-menu bonfires and their event flags (data/difficulty/bonfires.tsv).
        _bonfires = (bonfires ?? Difficulty.TierTable.Load().Bonfires).Where(b => b.Game == Game.Dsr && b.LitFlag != null).ToList();
    }

    public Game Game => Game.Dsr;

    /// <summary>
    /// Is event flag <paramref name="flagId"/> set in a slot's decrypted character entry (<see cref="DsrSaveFile.Character"/>,
    /// length prefix included)? Rule (DSR-Gadget): id as 8 digits G AAA S NNN; region offset =
    /// groupBase[G] + areaIndex[AAA]*0x500 + S*128 + (NNN - NNN%32)/8; bit 0x80000000 &gt;&gt; (NNN%32) of that LE u32.
    /// The region is located per save (deaths struct + 0x11; it moves). Checked on one real third-party save only.
    /// Throws ArgumentException for unknown group/area, InvalidDataException if the region cannot be located.
    /// </summary>
    public static bool IsFlagSet(byte[] slotData, int flagId) => DsrEventFlags.IsFlagSet(slotData, flagId);

    public IReadOnlyList<GameCharacter> Read(string path) => Read(DsrSaveFile.Open(path));

    public IReadOnlyList<GameCharacter> Read(DsrSaveFile file)
    {
        var list = new List<GameCharacter>();
        for (int slot = 1; slot <= L.SlotCount; slot++)
        {
            var c = ReadSlot(file, slot);
            if (c != null) list.Add(c);
        }
        return list;
    }

    /// <summary>
    /// True if the load menu marks the slot used (USER_DATA010 +0xB4 + slot-1 non-zero). Without a menu entry, falls back to
    /// "the character anchor is found with sane stats".
    /// </summary>
    public static bool IsSlotOccupied(DsrSaveFile file, int slot)
    {
        var c = file.Character(slot);
        if (c == null) return false;
        var m = file.Menu;
        if (m != null && L.MenuOccupancy + L.SlotCount <= m.Length) return m[L.MenuOccupancy + slot - 1] != 0;
        return FindAnchor(c) != null;
    }

    /// <summary>Where the 21-byte anchor actually is: the fixed spot if it matches, else the first match with sane stats (sl2-analyzer's search).</summary>
    public static int? FindAnchor(byte[] c)
    {
        var pat = L.AnchorPattern;
        if (L.Anchor + pat.Length <= c.Length && c.AsSpan(L.Anchor, pat.Length).SequenceEqual(pat) && StatsSane(c, 0)) return L.Anchor;
        int from = 0;
        while (from < c.Length)
        {
            int i = c.AsSpan(from).IndexOf(pat);
            if (i < 0) return null;
            int at = from + i;
            if (StatsSane(c, at - L.Anchor)) return at;
            from = at + 1;
        }
        return null;
    }

    static bool StatsSane(byte[] c, int shift)
    {
        uint sl = DsrSaveFile.U32(c, L.SoulLevel + shift);
        if (sl is < 1 or > 838) return false;
        foreach (int o in StatOffsets)
        {
            int at = o + shift;
            if (at < 0 || at + 4 > c.Length) return false;
            uint v = DsrSaveFile.U32(c, at);
            if (v is < 1 or > 99) return false;
        }
        return true;
    }

    /// <summary>DSR-only values for one slot, or null if empty. Unverified like everything else here.</summary>
    public DsrSlotDetails? ReadDetails(DsrSaveFile file, int slot)
    {
        if (!IsSlotOccupied(file, slot)) return null;
        var c = file.Character(slot)!;
        int shift = (FindAnchor(c) ?? L.Anchor) - L.Anchor;
        int cls = Byte(c, L.Class + shift);
        return new DsrSlotDetails(slot, (int)DsrSaveFile.U32(c, L.Humanity + shift), cls,
            cls < ClassNames.Count ? ClassNames[cls] : null, Byte(c, L.Gender + shift), Byte(c, L.Covenant + shift),
            DsrSaveFile.U32(c, L.SoulsEarned + shift), shift);
    }

    /// <summary>
    /// One slot (1-10) as a GameCharacter, or null if the slot is empty. Throws <see cref="InvalidDataException"/> for an
    /// occupied slot that cannot be read: no anchor and stats outside 1-99 at the fixed offsets (a slot of noise), or a value
    /// that overflows while it is read. Callers report that slot as unreadable (SaveReaders.IsSlotFailure) and go on with the others.
    /// </summary>
    public GameCharacter? ReadSlot(DsrSaveFile file, int slot)
    {
        if (slot is < 1 or > L.SlotCount) throw new ArgumentOutOfRangeException(nameof(slot));
        if (!IsSlotOccupied(file, slot)) return null;
        byte[] c = file.Character(slot)!;
        // A slot whose block is noise has no anchor, and its fixed offsets hold no stats: unreadable, not a character with
        // garbage values. Before (round 3, observed on a copy of DRAKS0005.sl2 with slot 5 overwritten) the checked attribute
        // sum below threw OverflowException, which no caller expected, and every dsc command exited 134.
        if (FindAnchor(c) == null && !StatsSane(c, 0))
            throw new InvalidDataException($"DSR slot {slot} (USER_DATA{slot - 1:D3}) is unreadable: the load menu marks it used, but its character block has no anchor pattern with sane stats and the fixed offsets hold no stats in 1-99 (the data is not a character)");
        try { return ReadOccupiedSlot(file, slot, c); }
        catch (ArithmeticException ex)
        {
            throw new InvalidDataException($"DSR slot {slot} (USER_DATA{slot - 1:D3}) is unreadable: {ex.Message}", ex);
        }
    }

    GameCharacter ReadOccupiedSlot(DsrSaveFile file, int slot, byte[] c)
    {
        var warn = new List<string>();
        if (!L.VerifiedAgainstRealSave) warn.AddRange(UnverifiedLayoutWarnings);
        warn.AddRange(file.Problems.Select(p => "save container: " + p));
        if (file.Menu == null) warn.Add("menu entry USER_DATA010 missing: occupancy guessed from the character block, no play time");

        // Character block position.
        int? anchor = FindAnchor(c);
        int shift = 0;
        if (anchor == null) warn.Add($"character anchor pattern not found with sane stats; reading the fixed offsets anyway (values may be garbage)");
        else if (anchor != L.Anchor)
        {
            shift = anchor.Value - L.Anchor;
            warn.Add($"character block is shifted by {shift:+#;-#} bytes from the expected +0x{L.Anchor:X} (anchor search); read relative to the anchor");
        }

        string name = ReadName(c, L.Name + shift);
        string copy = ReadName(c, L.NameCopy + shift);
        if (name.Length == 0) warn.Add("character name is empty");
        if (copy != name) warn.Add($"name \"{name}\" differs from the second copy \"{copy}\" at +0x{L.NameCopy + shift:X}");

        var stats = new List<KeyValuePair<string, int>>();
        for (int k = 0; k < StatNames.Count; k++)
        {
            int v = (int)DsrSaveFile.U32(c, StatOffsets[k] + shift);
            if (v is < 1 or > 99) warn.Add($"{StatNames[k]} reads {v}, outside 1-99");
            stats.Add(new(StatNames[k], v));
        }
        int sl = (int)DsrSaveFile.U32(c, L.SoulLevel + shift);
        int cls = Byte(c, L.Class + shift);
        long sum = stats.Sum(s => (long)s.Value);
        if (cls < ClassStart.Length)
        {
            long expect = ClassStart[cls].Sl + sum - ClassStart[cls].Sum;
            if (expect != sl) warn.Add($"soul level {sl} != {ClassNames[cls]} start SL {ClassStart[cls].Sl} + (attribute sum {sum} - start sum {ClassStart[cls].Sum}) = {expect}: edited, or a field is mislocated");
        }
        else warn.Add($"class byte reads {cls} (expected 0-9)");

        long souls = DsrSaveFile.U32(c, L.Souls + shift);
        int humanity = (int)DsrSaveFile.U32(c, L.Humanity + shift);
        if (humanity > 99) warn.Add($"humanity reads {humanity} (> 99)");

        var world = DsrEventFlags.FindWorldBlock(c);
        if (world == null) warn.Add($"deaths and bosses not read: no [deaths][FFFFFFFF][..][2048] struct in +0x{L.WorldSearchStart:X}..+0x{L.WorldSearchEnd:X}");
        else warn.AddRange(world.Notes.Select(n => "world block: " + n));

        int? ngPlus = ReadNgPlus(c, shift, world, warn);

        int? deaths = world == null ? null : (int)DsrSaveFile.U32(c, world.Deaths);

        int? playTime = ReadPlayTime(file.Menu, slot, name, sl, warn);

        var unnamed = new SortedSet<string>();
        var inventory = ReadInventory(c, unnamed, warn);
        var equipped = ReadLoadout(c, inventory, unnamed, warn);
        if (unnamed.Count > 0) warn.Add($"ids with no name in the DS1R row names: {string.Join(", ", unnamed)}");
        if (!_names.Loaded) warn.Add($"item names not loaded: {DsrItemNames.RelativeDir} not found");

        var bosses = ReadBosses(c, world, warn);
        var bonfires = ReadBonfires(c, world, warn);

        return new GameCharacter
        {
            Game = Game.Dsr,
            Slot = slot,
            Name = name,
            SoulLevel = sl,
            Stats = stats,
            Souls = souls,
            SoulMemory = null, // DS1 has no soul memory; +0xE8 "souls earned" is exposed via ReadDetails only.
            Deaths = deaths,
            LastBonfire = world == null ? null : (int)DsrSaveFile.U32(c, world.Deaths + 8),
            PlayTimeSeconds = playTime,
            NewGamePlus = ngPlus,
            Inventory = inventory.Items,
            Equipped = equipped,
            BossesDefeated = bosses,
            BonfiresLit = bonfires,
            Warnings = warn,
        };
    }

    /// <summary>
    /// NG+ from alfizari's fixed spot (anchor + 0x1E3A7) and DSRSave's pattern1 - 0xBC0. These are different bytes on most
    /// saves; both read 0 on the one real save checked. Reported only when they agree (or only one is available).
    /// </summary>
    static int? ReadNgPlus(byte[] c, int shift, DsrWorldBlock? world, List<string> warn)
    {
        int alfAt = L.NewGamePlus + shift;
        int? alf = alfAt >= 0 && alfAt < c.Length ? c[alfAt] : null;
        int? p1At = world?.Pattern1 is int p1 ? p1 + L.Pattern1ToNgPlus : null;
        int? dsr = p1At is int at && at >= 0 && at < c.Length ? c[at] : null;
        int? ng;
        if (alf != null && dsr != null && alf != dsr)
        {
            warn.Add($"NG+ not reported: alfizari's byte +0x{alfAt:X} reads {alf} but DSRSave's pattern1 - 0xBC0 (+0x{p1At:X}) reads {dsr}; the sources disagree (open question)");
            return null;
        }
        ng = alf ?? dsr;
        if (dsr == null && alf != null) warn.Add("NG+ read from alfizari's fixed spot only (no pattern1 anchor to cross-check)");
        if (ng > 7) warn.Add($"NG+ byte reads {ng}; DSR stops scaling at NG+6, so the offset may be wrong");
        return ng;
    }

    static int? ReadPlayTime(byte[]? m, int slot, string name, int sl, List<string> warn)
    {
        if (m == null) return null;
        int rec = L.MenuRecordBase + L.MenuRecordStride * (slot - 1);
        if (rec + L.MenuPlayTime + 4 <= m.Length && ReadName(m, rec + L.MenuName) == name && DsrSaveFile.U32(m, rec + L.MenuSoulLevel) == sl)
            return (int)DsrSaveFile.U32(m, rec + L.MenuPlayTime);
        // sl2-analyzer's approach: find the record by name, accept it only if the level beside it matches.
        if (name.Length > 0)
        {
            byte[] want = Encoding.Unicode.GetBytes(name + "\0");
            int from = 0;
            while (from < m.Length)
            {
                int i = m.AsSpan(from).IndexOf(want);
                if (i < 0) break;
                int at = from + i;
                if (DsrSaveFile.U32(m, at + L.MenuSoulLevel) == sl)
                {
                    warn.Add($"menu record for slot {slot} found by name at +0x{at:X}, not at the expected +0x{rec:X}");
                    return (int)DsrSaveFile.U32(m, at + L.MenuPlayTime);
                }
                from = at + 2;
            }
        }
        warn.Add("play time not read: no menu record with this name and soul level");
        return null;
    }

    sealed record InventoryRead(List<InventoryItem> Items, Dictionary<int, (uint Type, int Id)> Records, int? Base);

    /// <summary>Where record 0 of the inventory array is: the fixed +0x360 if Fists is at index 64 there, else from the Fists anchor scan.</summary>
    public static int? FindInventoryBase(byte[] c, out bool usedFallback)
    {
        usedFallback = false;
        if (IsFists(c, L.InventoryBase + L.FistsIndex * L.RecordSize)) return L.InventoryBase;
        var anchor = L.InventoryAnchor;
        int scanEnd = Math.Min(c.Length, L.InventoryScanStart + L.InventoryScanWindow + anchor.Length);
        int hit = L.InventoryScanStart < scanEnd ? c.AsSpan(L.InventoryScanStart, scanEnd - L.InventoryScanStart).IndexOf(anchor) : -1;
        if (hit < 0) return null;
        usedFallback = true;
        return L.InventoryScanStart + hit + L.InventoryAnchorToRecord - L.FistsIndex * L.RecordSize;
    }

    static bool IsFists(byte[] c, int o) =>
        o >= 0 && o + L.RecordSize <= c.Length && DsrSaveFile.U32(c, o + L.RecType) == L.TypeWeapon && DsrSaveFile.U32(c, o + L.RecId) == L.FistsId;

    InventoryRead ReadInventory(byte[] c, SortedSet<string> unnamed, List<string> warn)
    {
        var items = new List<InventoryItem>();
        var byIndex = new Dictionary<int, (uint, int)>();
        int? baseAt = FindInventoryBase(c, out bool fallback);
        if (baseAt == null)
        {
            warn.Add($"inventory not read: no Fists record at index {L.FistsIndex} of +0x{L.InventoryBase:X}, and no Fists anchor in +0x{L.InventoryScanStart:X}..+0x{L.InventoryScanStart + L.InventoryScanWindow:X}");
            return new(items, byIndex, null);
        }
        if (fallback) warn.Add($"inventory array found by the Fists anchor at +0x{baseAt:X}, not at the expected +0x{L.InventoryBase:X}");
        int odd = 0;
        for (int i = 0; i < L.InventoryCapacity; i++)
        {
            int o = baseAt.Value + i * L.RecordSize;
            if (o < 0 || o + L.RecordSize > c.Length) break;
            uint type = DsrSaveFile.U32(c, o + L.RecType);
            int id = (int)DsrSaveFile.U32(c, o + L.RecId);
            if (type == 0xFFFFFFFF || id == -1) continue; // empty record
            if ((type & 0x0FFFFFFF) != 0 || (type >> 28) is not (0 or 1 or 2 or 4)) { odd++; continue; }
            if (DsrSaveFile.U32(c, o + L.RecExists) == 0) continue;
            int qty = (int)DsrSaveFile.U32(c, o + L.RecQuantity);
            byIndex[i] = (type, id);
            if (type == L.TypeWeapon && id == L.FistsId) continue;                                   // bare-hand placeholder
            if (type == L.TypeArmor && id is >= L.NakedArmorFirst and <= L.NakedArmorLast) continue;   // "naked" placeholders
            var d = _names.Decode(type, id);
            if (d.Name == null && _names.Loaded) unnamed.Add($"{type >> 28:X}:{id}");
            items.Add(new InventoryItem(d.Category, d.RowId, qty, d.Level, d.Infusion, d.Name));
        }
        if (odd > 0) warn.Add($"inventory: {odd} records with a type that is not weapon/armor/ring/goods were skipped (layout suspect)");
        ReadBox(c, baseAt.Value + (L.BoxBase - L.InventoryBase), items, unnamed, warn);
        return new(items, byIndex, baseAt);
    }

    /// <summary>The Bottomless Box array (L.BoxBase, decoded 2026-11-18 from in-game deposits): its records as
    /// <see cref="InventoryItem.InStorage"/> items. A record that is neither the empty pattern nor a plausible item is
    /// skipped with a warning.</summary>
    void ReadBox(byte[] c, int at, List<InventoryItem> items, SortedSet<string> unnamed, List<string> warn)
    {
        if (at < 0 || at + L.BoxCapacity * L.BoxRecordSize > c.Length) { warn.Add("Bottomless Box not read: the slot is too short for the box array"); return; }
        int odd = 0;
        for (int i = 0; i < L.BoxCapacity; i++)
        {
            int o = at + i * L.BoxRecordSize;
            uint typed = DsrSaveFile.U32(c, o + L.BoxTyped);
            if (typed == 0xFFFFFFFF) continue;   // empty
            uint type = typed & 0xF0000000;
            int id = (int)(typed & 0x0FFFFFFF);
            if ((type >> 28) is not (0 or 1 or 2 or 4) || BitConverter.ToUInt16(c, o + L.BoxInUse) != 1) { odd++; continue; }
            int qty = BitConverter.ToUInt16(c, o + L.BoxQuantity);
            var d = _names.Decode(type, id);
            if (d.Name == null && _names.Loaded) unnamed.Add($"{type >> 28:X}:{id}");
            items.Add(new InventoryItem(d.Category, d.RowId, qty, d.Level, d.Infusion, d.Name, InStorage: true));
        }
        if (odd > 0) warn.Add($"Bottomless Box: {odd} record(s) are neither empty nor an item record (layout suspect); skipped");
    }

    Loadout ReadLoadout(byte[] c, InventoryRead inv, SortedSet<string> unnamed, List<string> warn)
    {
        int mismatches = 0, checks = 0;
        int? Id(int at, char kind)
        {
            int v = (int)DsrSaveFile.U32(c, at);
            // Cross-check against the parallel inventory-index array (index into the inventory array; real save: all match).
            int idx = (int)DsrSaveFile.U32(c, at - L.EquipIndexToIds);
            if (idx >= 0 && v != -1 && inv.Base != null)
            {
                checks++;
                if (!inv.Records.TryGetValue(idx, out var r) || r.Id != v) mismatches++;
            }
            if (v == -1 || v == 0) return null;
            if (kind == 'w' && v == L.FistsId) return null;
            if (kind == 'a' && v is >= L.NakedArmorFirst and <= L.NakedArmorLast) return null;
            uint type = kind switch { 'w' => L.TypeWeapon, 'a' => L.TypeArmor, _ => L.TypeRing };
            var d = _names.Decode(type, v);
            if (d.Name == null && _names.Loaded) unnamed.Add($"{type >> 28:X}:{v}");
            return d.RowId;
        }
        int?[] left = [Id(L.EquipLeft1, 'w'), Id(L.EquipLeft2, 'w')];
        int?[] right = [Id(L.EquipRight1, 'w'), Id(L.EquipRight2, 'w')];
        var lo = new Loadout(right, left,
            Id(L.EquipHead, 'a'), Id(L.EquipChest, 'a'), Id(L.EquipHands, 'a'), Id(L.EquipLegs, 'a'),
            [Id(L.EquipRing1, 'r'), Id(L.EquipRing2, 'r')], []);
        if (mismatches > 0)
            warn.Add($"equipment: {mismatches} of {checks} slots' item ids do not match the inventory record their index points at; the equipment offsets are suspect");
        return lo;
    }

    IReadOnlyList<string> ReadBosses(byte[] c, DsrWorldBlock? world, List<string> warn)
    {
        if (!_bosses.Loaded) { warn.Add($"bosses not read: {DsrBossTable.RelativePath} not found or has no usable flags"); return []; }
        if (_bosses.Skipped.Count > 0) warn.Add($"boss rows without an addressable flag: {string.Join(", ", _bosses.Skipped)}");
        if (world == null) return []; // already warned
        if (!DsrEventFlags.RegionLooksSane(c, world.EventFlags, out double density))
        {
            warn.Add($"bosses not read: event-flag region at +0x{world.EventFlags:X} has bit density {density:0.###} (> {L.EventFlagRegionMaxDensity}), so it is probably not the flag region");
            return [];
        }
        var list = new List<string>();
        foreach (var (boss, flag) in _bosses.Bosses)
            if (DsrEventFlags.TryIsFlagSet(c, flag, world.EventFlags, out bool set) && set) list.Add(boss);
        return list;
    }

    /// <summary>
    /// Lit bonfires: only the 21 the warp menu lists are kept in the save, as event flags 200-220 (Piroshkiv/DSRSave's warp
    /// bits at pattern1 + 0x6B..0x6D, which are flag region bytes 0x18-0x1A). On Michael's save (2026-10-30) each of four
    /// characters had Firelink Shrine's flag set and the flags of the bonfires around where it last rested.
    /// </summary>
    IReadOnlyList<int> ReadBonfires(byte[] c, DsrWorldBlock? world, List<string> warn)
    {
        if (_bonfires.Count == 0) { warn.Add($"BonfiresLit empty: no DSR rows in {Difficulty.TierTable.BonfiresRelativePath}"); return []; }
        if (world == null || !DsrEventFlags.RegionLooksSane(c, world.EventFlags, out _)) return []; // already warned
        var list = new List<int>();
        foreach (var b in _bonfires)
            if (DsrEventFlags.TryIsFlagSet(c, b.LitFlag!.Value, world.EventFlags, out bool set) && set && !list.Contains(b.Id)) list.Add(b.Id);
        return list;
    }

    static int Byte(byte[] b, int at) => at >= 0 && at < b.Length ? b[at] : -1;

    internal static string ReadName(byte[] b, int at)
    {
        var sb = new StringBuilder();
        for (int i = 0; i < L.NameMaxChars + 1 && at + 2 * i + 2 <= b.Length && at >= 0; i++)
        {
            char ch = (char)BitConverter.ToUInt16(b, at + 2 * i);
            if (ch == 0) break;
            sb.Append(ch);
        }
        return sb.ToString();
    }
}

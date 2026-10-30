using DSCollection.Core.Model;
using DSCollection.Core.Common;

namespace DSCollection.Core.Games.Ds3;

/// <summary>
/// Reads Dark Souls III characters from DS30000.sl2 (or a mod's copy such as BonfireCollection.sl2). Read-only.
///
/// <see cref="GameCharacter.Slot"/> is the 0-based slot index: slot N is entry USER_DATA00N and load-screen position N+1.
/// <see cref="InventoryItem.Id"/> is the item id without its type nibble: the param row id, plus infusion*100 + upgrade
/// for weapons. Loadout ids are the same kind of id; empty hands (Fists 110000) and bare armor (900000-903000) are null.
/// Equip-slot placeholders (Fists, bare armor) and the hidden goods 94 every character carries are left out of
/// <see cref="GameCharacter.Inventory"/>.
///
/// Boss flags: <see cref="IsFlagSet"/> / <see cref="Ds3EventFlags"/>. If data/bosses/ds3.tsv is found (columns boss_id,
/// defeat_flag), <see cref="GameCharacter.BossesDefeated"/> lists the boss ids whose defeat flag is set.
/// Layout, anchors and verification status: docs/research/save-ds3.md.
/// </summary>
public sealed class Ds3SaveReader : ISaveReader
{
    public const string BossTableRelativePath = "data/bosses/ds3.tsv";

    /// <summary>Native attribute names in DS3 menu order.</summary>
    public static IReadOnlyList<string> StatNames { get; } = ["VGR", "ATN", "END", "VIT", "STR", "DEX", "INT", "FTH", "LCK"];

    static readonly int[] StatRel =
    [
        Ds3SlotLayout.RelVigor, Ds3SlotLayout.RelAttunement, Ds3SlotLayout.RelEndurance, Ds3SlotLayout.RelVitality,
        Ds3SlotLayout.RelStrength, Ds3SlotLayout.RelDexterity, Ds3SlotLayout.RelIntelligence, Ds3SlotLayout.RelFaith,
        Ds3SlotLayout.RelLuck,
    ];

    readonly Ds3ItemNames _names;
    readonly IReadOnlyList<(string BossId, int Flag)>? _bosses;
    readonly bool? _modded;

    /// <param name="names">Item name tables (default: found by walking up from the app/current directory).</param>
    /// <param name="bossTablePath">data/bosses/ds3.tsv; default: found the same way. Missing table = no BossesDefeated.</param>
    /// <param name="modded">true: resolve ids with the DS2-in-DS3 mod tables first; false: vanilla only;
    /// null (default): mod tables only when the slot holds an id that exists only as a mod row.</param>
    public Ds3SaveReader(Ds3ItemNames? names = null, string? bossTablePath = null, bool? modded = null)
    {
        _names = names ?? new Ds3ItemNames();
        _bosses = LoadBossTable(bossTablePath ?? FindUp(BossTableRelativePath));
        _modded = modded;
        _bonfires = Difficulty.TierTable.Load().Bonfires.Where(b => b.Game == Game.Ds3).ToList();
    }

    readonly IReadOnlyList<Difficulty.BonfireTier> _bonfires;

    public Game Game => Game.Ds3;

    /// <summary>Event flag lookup on a decrypted slot (see <see cref="Ds3EventFlags"/> for the bit layout).</summary>
    public static bool IsFlagSet(byte[] slotData, int flagId) => Ds3EventFlags.IsFlagSet(slotData, flagId);

    /// <summary>Event flag lookup that returns null instead of throwing for unmapped flag ids.</summary>
    public static bool? TryIsFlagSet(byte[] slotData, int flagId) => Ds3EventFlags.TryIsFlagSet(slotData, flagId);

    public IReadOnlyList<GameCharacter> Read(string path)
    {
        var file = Ds3SaveFile.Open(path);
        var list = new List<GameCharacter>();
        for (int slot = 0; slot < Ds3SaveFile.SlotCount; slot++)
        {
            var c = ReadSlot(file, slot);
            if (c != null) list.Add(c);
        }
        return list;
    }

    /// <summary>True when the load screen lists <paramref name="slot"/> (USER_DATA010 in-use byte) and its data is not blank.</summary>
    public static bool IsSlotOccupied(Ds3SaveFile file, int slot)
    {
        var data = file.Slot(slot);
        if (data == null || Ds3SlotLayout.IsEmptySlot(data)) return false;
        var sum = file.SummaryData;
        if (sum == null || sum.Length < Ds3Summary.EntryBase + Ds3Summary.EntryStride * Ds3SaveFile.SlotCount) return true;
        return new Ds3Summary(sum).InUse(slot);
    }

    /// <summary>One slot (0-9) as a GameCharacter, or null when the slot is free. Throws InvalidDataException on a layout it cannot anchor.</summary>
    public GameCharacter? ReadSlot(Ds3SaveFile file, int slot)
    {
        if (!IsSlotOccupied(file, slot)) return null;
        var data = file.Slot(slot)!;
        var warn = new List<string>();
        foreach (var p in file.Problems) warn.Add($"save container: {p}");

        Ds3SlotLayout L;
        try { L = Ds3SlotLayout.Parse(data); }
        catch (InvalidDataException ex)
        {
            throw new InvalidDataException($"{file.Path} slot {slot} ({Ds3SaveFile.SlotEntry(slot)}): {ex.Message}", ex);
        }
        warn.AddRange(L.Notes);

        Ds3Summary? summary = file.SummaryData is { } sd && sd.Length >= Ds3Summary.EntryBase + Ds3Summary.EntryStride * Ds3SaveFile.SlotCount
            ? new Ds3Summary(sd) : null;
        if (summary == null) warn.Add("USER_DATA010 (load-screen directory) missing: slot occupancy taken from slot data only");

        // --- identity, stats, souls ---
        string name = L.Name;
        var stats = new List<KeyValuePair<string, int>>();
        for (int i = 0; i < StatNames.Count; i++) stats.Add(new(StatNames[i], L.Player(StatRel[i])));
        int sl = L.Player(Ds3SlotLayout.RelSoulLevel);
        int sum = stats.Sum(s => s.Value);
        if (sum - 89 != sl) warn.Add($"soul level {sl} != attribute sum {sum} - 89 (modded class table, or misread stats)");
        long souls = (uint)L.Player(Ds3SlotLayout.RelSouls);
        long soulMemory = (uint)L.Player(Ds3SlotLayout.RelSoulMemory);
        int playSeconds = (int)(L.PlayTimeMs / 1000);

        if (summary != null)
        {
            if (summary.Name(slot) != name) warn.Add($"load-screen name '{summary.Name(slot)}' differs from slot name '{name}'");
            if (summary.Level(slot) != sl) warn.Add($"load-screen level {summary.Level(slot)} differs from slot level {sl}");
            if (summary.SoulMemory(slot) != soulMemory) warn.Add($"load-screen soul memory {summary.SoulMemory(slot)} differs from slot value {soulMemory}");
            if (Math.Abs(summary.PlayTimeSeconds(slot) - playSeconds) > 60) warn.Add($"load-screen play time {summary.PlayTimeSeconds(slot)} s differs from slot {playSeconds} s");
        }

        // --- NG+: two published locations, arbitrated with the one-hot cycle flags 50-56 ---
        // er-save-manager: last u32 of directory section 0x30. alfizari and sl2-analyzer: the u16 right after that
        // section (sl2-analyzer reports reading 1 there on a real NG+1 character). Both read 0 on Michael's saves.
        int ngA = L.NgPlus;
        int? ngB = L.NgPlusAlt;
        int? lap = null;
        for (int n = 0; n <= 6; n++)
            if (Ds3EventFlags.TryIsFlagSet(data, 50 + n) == true) { if (lap == null) lap = n; else { lap = -1; break; } }
        int ng = ngA;
        if (ngB is int b2 && b2 != ngA)
        {
            if (lap is >= 0 && Math.Min(b2, 6) == lap && Math.Min(ngA, 6) != lap) ng = b2;
            warn.Add($"NG+ locations disagree: section 0x30 u32 = {ngA} (er-save-manager), u16 after it = {b2} (alfizari/sl2-analyzer); " +
                     $"cycle flags give {(lap is >= 0 ? (lap == 6 ? "6 or more" : lap.ToString()) : "nothing usable")}; using {ng}");
        }
        int cycleFlag = 50 + Math.Min(ng, 6);
        if (Ds3EventFlags.TryIsFlagSet(data, cycleFlag) != true)
            warn.Add($"NG+ counter {ng} but cycle flag {cycleFlag} is not set; NG+ value uncertain");
        if (ng > 0)
            warn.Add($"NewGamePlus {ng}: only NG (0) was seen on Michael's saves; the two published counter locations (er-save-manager, alfizari/sl2-analyzer) are unverified here for values above 0");

        // --- inventory and storage ---
        var allEntries = L.Entries(Ds3ItemList.Held).Concat(L.Entries(Ds3ItemList.Key)).Concat(L.Entries(Ds3ItemList.Third))
            .Concat(L.Entries(Ds3ItemList.Storage)).ToList();
        bool modded = _modded ?? allEntries.Any(e => _names.IsUnambiguouslyModded(e.TypedId));
        if (modded) warn.Add("DS2-in-DS3 mod item ids present: weapon/armor names come from data/ref/ds2-weapon-rows.tsv and ds2-armor-rows.tsv; upgrade/infusion digits of mod weapons are unverified");

        var items = new List<InventoryItem>();
        int stored = 0, spells = 0, third = 0, upgraded = 0, unnamed = 0, idMismatch = 0;
        var emptyFlasks = new List<string>();
        foreach (var e in allEntries)
        {
            var info = _names.Describe(e.TypedId, modded);
            if (IsPlaceholder(e.Kind, info.Id)) continue;
            if (e.Kind is 0 or 1 && L.GaitemItemId(e.Handle) is uint gid && gid != e.TypedId) idMismatch++;
            if (e.List == Ds3ItemList.Storage) stored++;
            if (e.List == Ds3ItemList.Third) third++;
            if (info.Category == ItemCategory.Spell) spells++;
            if (info.Category == ItemCategory.Weapon && (info.Upgrade > 0 || info.Infusion != null)) upgraded++;
            if (info.Name == null) unnamed++;
            if (e.Kind == 4 && Ds3ItemNames.IsEmptyEstus(info.Id)) emptyFlasks.Add($"{info.Name ?? "flask"} (goods {info.Id})");
            if (info.Note != null && info.Note.Contains("both vanilla")) warn.Add(info.Note);
            items.Add(new InventoryItem(info.Category, info.Id, (int)e.Quantity, info.Upgrade, info.Infusion, info.Name,
                InStorage: e.List == Ds3ItemList.Storage));
        }
        if (stored > 0) warn.Add($"{stored} storage box item(s): storage layout from er-save-manager/alfizari, anchored by FACE + gesture checks, but Michael's saves have empty boxes, so stored-item decoding is unverified");
        if (spells > 0) warn.Add($"{spells} spell(s): spells read as goods ids that exist in Magic.json; no spell was present in Michael's saves (unverified)");
        if (third > 0) warn.Add($"{third} item(s) in the third inventory list, whose purpose is unknown");
        if (upgraded > 0) warn.Add($"{upgraded} weapon(s) with upgrade/infusion: decoded with base + infusion*100 + level (rule checked on param row names and reported by sl2-analyzer on its author's saves, e.g. Deep Battle Axe +1 = 7010901; not on Michael's saves)");
        if (items.Any(i => i.Category == ItemCategory.Goods && Ds3ItemNames.IsEstus(i.Id)))
            warn.Add("Estus quantity is the charges left until the next bonfire rest, not the flask's capacity; each flask level has two ids, odd = holds charges, even = empty" +
                     (emptyFlasks.Count > 0 ? $" (empty now: {string.Join(", ", emptyFlasks)}; its quantity field is not a charge count)" : "") +
                     ". Odd/even rule: er-save-manager catalog.py, consistent with Michael's saves and a fresh character (151 x3, 191 x1)");
        if (unnamed > 0) warn.Add($"{unnamed} item id(s) have no row name");
        if (idMismatch > 0) warn.Add($"{idMismatch} weapon/armor inventory id(s) differ from their gaitem entry");

        // --- equipment ---
        int? Eq(int k)
        {
            uint id = L.Equip(k).Id;
            if (id == 0xFFFFFFFF) return null;
            int v = (int)(id & 0x0FFFFFFF);
            if (v == Ds3ItemNames.FistsId || v is >= Ds3ItemNames.BareArmorFirst and <= Ds3ItemNames.BareArmorLast && v % 1000 == 0) return null;
            return v;
        }
        // Each equip slot stores (inventory index, item id, handle); check they agree with the held inventory.
        var byIndex = L.Entries(Ds3ItemList.Held).GroupBy(x => x.Index & 0xFFF).ToDictionary(g => g.Key, g => g.First());
        int equipMismatch = 0;
        for (int k = 0; k < Ds3SlotLayout.EquipSlotCount; k++)
        {
            var (index, id, handle) = L.Equip(k);
            if (index == 0xFFFFFFFF) continue;
            if (!byIndex.TryGetValue(index, out var held) || (held.TypedId & 0x0FFFFFFF) != (id & 0x0FFFFFFF) || held.Handle != handle) equipMismatch++;
        }
        if (equipMismatch > 0) warn.Add($"{equipMismatch} equip slot(s) do not match the held inventory entry they point at; Equipped may be wrong");
        var attuned = L.AttunedSpells();
        if (attuned.Count > 0) warn.Add("attuned spells: attunement record layout from er-save-manager; unverified (no attuned spells in Michael's saves)");
        var loadout = new Loadout(
            RightHand: [Eq(1), Eq(3), Eq(5)],
            LeftHand: [Eq(0), Eq(2), Eq(4)],
            Head: Eq(12), Chest: Eq(13), Hands: Eq(14), Legs: Eq(15),
            Rings: [Eq(17), Eq(18), Eq(19), Eq(20)],
            Spells: attuned.Select(s => (int?)s).ToArray());

        // --- bosses ---
        var bosses = new List<string>();
        if (_bosses == null) warn.Add($"BossesDefeated empty: {BossTableRelativePath} not found");
        else
        {
            bool unverifiedBlock = false;
            foreach (var (id, flag) in _bosses)
            {
                var set = Ds3EventFlags.TryIsFlagSet(data, flag);
                if (set == null) { warn.Add($"boss {id}: flag {flag} is outside the mapped flag blocks"); continue; }
                if (Ds3EventFlags.BlockOf(flag) is int b && !Ds3EventFlags.VerifiedBlocks.Contains(b)) unverifiedBlock = true;
                if (set == true) bosses.Add(id);
            }
            if (unverifiedBlock)
                warn.Add("BossesDefeated: flag bit layout verified on Michael's saves for Cemetery of Ash/Firelink (block 18) and High Wall (block 3) only; for the other maps, er-save-manager's block numbers agree byte-for-byte and bit-for-bit with the boss tables of alfizari and sl2-analyzer (all 25 bosses), but no save of Michael's has been there (unverified here)");
        }
        // --- lit bonfires (BonfireWarpParam eventflagId, data/difficulty/bonfires.tsv) ---
        var bonfires = new List<int>();
        foreach (var b in _bonfires)
            if (b.LitFlag is int f && Ds3EventFlags.TryIsFlagSet(data, f) == true && !bonfires.Contains(b.Id)) bonfires.Add(b.Id);
        if (_bonfires.Count == 0) warn.Add($"BonfiresLit empty: {Difficulty.TierTable.BonfiresRelativePath} not found");

        if (!string.Equals(Path.GetFileName(file.Path), "DS30000.sl2", StringComparison.OrdinalIgnoreCase))
            warn.Add("file is not named DS30000.sl2 (a mod save?): a mod can change item rows and boss event flags, so names and bosses may not match the mod's content");

        int? deaths = L.DeathCountCandidate;
        if (deaths is int dc && dc is >= 0 and < 1_000_000)
            warn.Add($"Deaths {dc}: u32 at event-flag section offset - 0x{Ds3SlotLayout.DeathsBeforeFlagSection:X}, followed by 0xFFFFFFFF and the last bonfire id: " +
                     "the same [deaths][-1][bonfire] record DSR keeps before its flags and Elden Ring's parsed layout names total_deaths_count (er-save-manager). " +
                     "It rose 4 -> 36 with play on one of Michael's characters; no die-once diff yet, and it may be GameDataMan's Death Num or True Death Num");
        else
        {
            deaths = null;
            warn.Add("Deaths: the candidate death-count field has no 0xFFFFFFFF sentinel after it (layout moved?), so Deaths is null");
        }

        return new GameCharacter
        {
            Game = Game.Ds3,
            Slot = slot,
            Name = name,
            SoulLevel = sl,
            Stats = stats,
            Souls = souls,
            SoulMemory = soulMemory,
            Deaths = deaths,
            PlayTimeSeconds = playSeconds,
            NewGamePlus = ng,
            Inventory = items,
            Equipped = loadout,
            BossesDefeated = bosses,
            BonfiresLit = bonfires,
            LastBonfire = L.LastBonfireCandidate,
            // Hosts felled as an invader and dark spirits felled (as host); deaths in either role are not counted by the game.
            Pvp = new PvpCounts(L.Player(Ds3SlotLayout.RelHostDefeat), null, L.Player(Ds3SlotLayout.RelDarkSpiritDefeat), null, L.Player(Ds3SlotLayout.RelCoopSuccess)),
            Warnings = warn,
        };
    }

    static bool IsPlaceholder(int kind, int id) => kind switch
    {
        0 => id == Ds3ItemNames.FistsId,
        1 => id is >= Ds3ItemNames.BareArmorFirst and <= Ds3ItemNames.BareArmorLast && id % 1000 == 0,
        4 => id == Ds3ItemNames.HiddenDummyGoods,
        _ => false,
    };

    static IReadOnlyList<(string, int)>? LoadBossTable(string? path)
    {
        if (path == null || !File.Exists(path)) return null;
        var rows = new List<(string, int)>();
        int idCol = -1, flagCol = -1;
        foreach (var line in File.ReadLines(path))
        {
            if (line.Length == 0 || line[0] == '#') continue;
            var cols = line.Split('\t');
            if (idCol < 0)
            {
                idCol = Array.IndexOf(cols, "boss_id");
                flagCol = Array.IndexOf(cols, "defeat_flag");
                if (idCol < 0 || flagCol < 0) return null;
                continue;
            }
            if (cols.Length > Math.Max(idCol, flagCol) && int.TryParse(cols[flagCol], out int flag))
                rows.Add((cols[idCol], flag));
        }
        return rows;
    }

    static string? FindUp(string relative) => RepoPaths.FindUp(relative, RepoPaths.Kind.File);
}

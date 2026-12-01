using System.Text;
using DSCollection.Core.Model;
using L = DSCollection.Core.Games.Ds2.Ds2SaveLayout;

namespace DSCollection.Core.Games.Ds2;

/// <summary>
/// Reads characters from a Dark Souls II: Scholar of the First Sin save (DS2SOFS0000.sl2). Read-only: it never writes.
/// Layout and evidence: docs/research/save-ds2.md. Item ids are ItemParam ids (equipped armor is converted from its
/// ArmorParam id). Boss/event flags: <see cref="IsFlagSet"/> and <see cref="Ds2EventFlags"/>.
/// </summary>
public sealed class Ds2SaveReader : ISaveReader
{
    /// <summary>Start of the note added when the character has spells attuned: it describes what was read, not a doubt about
    /// the slot, so the slot provisioner does not count it as a new warning (a template stored before the note existed lacks it).</summary>
    public const string AttunedSpellsNote = "Attuned spells:";

    /// <summary>DS2 infusion ids (inventory record byte +13). DS2S-META DS2SInfusion.cs and sl2-analyzer agree.</summary>
    public static IReadOnlyList<string> InfusionNames { get; } =
        ["Normal", "Fire", "Magic", "Lightning", "Dark", "Poison", "Bleed", "Raw", "Enchanted", "Mundane"];

    /// <summary>Menu order of the nine attributes, as GameCharacter.Stats lists them.</summary>
    public static IReadOnlyList<string> StatNames { get; } = ["VGR", "END", "VIT", "ATN", "STR", "DEX", "ADP", "INT", "FTH"];

    static readonly int[] StatOffsets =
        [L.Vigor, L.Endurance, L.Vitality, L.Attunement, L.Strength, L.Dexterity, L.Adaptability, L.Intelligence, L.Faith];

    readonly Ds2ItemNames _names;

    public Ds2SaveReader(Ds2ItemNames? names = null) => _names = names ?? new Ds2ItemNames();

    public Game Game => Game.Ds2;

    /// <summary>
    /// Is event flag <paramref name="flagId"/> set in a slot's decrypted world entry (<see cref="Ds2SaveFile.World"/>)?
    /// Only global flags 100000-109999 and 200000-209999 are located in the save; others throw NotSupportedException.
    /// Bit rule: byte (id % 10000) >> 3 of the category's array, mask 0x80 >> (id &amp; 7).
    /// </summary>
    public static bool IsFlagSet(byte[] worldData, int flagId) => Ds2EventFlags.IsFlagSet(worldData, flagId);

    public IReadOnlyList<GameCharacter> Read(string path)
    {
        var file = Ds2SaveFile.Open(path);
        var list = new List<GameCharacter>();
        for (int slot = 1; slot <= L.SlotCount; slot++)
        {
            var c = ReadSlot(file, slot);
            if (c != null) list.Add(c);
        }
        return list;
    }

    /// <summary>True if the Data List shows a character in <paramref name="slot"/> (summary soul level ≥ 1).</summary>
    public static bool IsSlotOccupied(Ds2SaveFile file, int slot)
    {
        var h = file.Header;
        int rec = L.SummaryBase + L.SummaryStride * (slot - 1);
        return h != null && rec + L.SumSoulLevel + 2 <= h.Length && BitConverter.ToUInt16(h, rec + L.SumSoulLevel) > 0
               && file.Character(slot) != null;
    }

    /// <summary>One slot (1-10) as a GameCharacter, or null if the slot is empty.</summary>
    public GameCharacter? ReadSlot(Ds2SaveFile file, int slot)
    {
        if (slot is < 1 or > L.SlotCount) throw new ArgumentOutOfRangeException(nameof(slot));
        if (!IsSlotOccupied(file, slot)) return null;
        byte[] c = file.Character(slot)!;
        byte[] h = file.Header!;
        byte[]? world = file.World(slot);
        int rec = L.SummaryBase + L.SummaryStride * (slot - 1);
        var warn = new List<string>(file.Problems.Select(p => "save container: " + p));
        if (c.Length < L.KeyInventoryEnd) { warn.Add($"character entry is only {c.Length} bytes"); }

        string name = ReadName(c, L.Name);
        string sumName = ReadName(h, rec + L.SumName);
        if (name != sumName) warn.Add($"name \"{name}\" differs from the Data List summary \"{sumName}\"");
        if (name.Length == 0) warn.Add("character name is empty (the in-game name field is blank)");

        var stats = new List<KeyValuePair<string, int>>();
        for (int k = 0; k < 9; k++) stats.Add(new(StatNames[k], U16(c, StatOffsets[k])));
        int sl = (int)U32(c, L.SoulLevel);
        int sum = stats.Sum(s => s.Value);
        if (sl != sum - 53) warn.Add($"soul level {sl} != sum of attributes - 53 ({sum - 53}): attributes or level were not set by normal play (save editor or mod)");
        for (int k = 0; k < 9; k++)
            if (U16(h, rec + L.SumStats + 2 * k) != U16(c, L.Stats + 2 * k)) { warn.Add("Data List summary attributes differ from the character entry"); break; }

        long souls = U32(c, L.Souls);
        long memory = Math.Max(U32(c, L.SoulMemory1), U32(c, L.SoulMemory2));
        if (souls > memory) warn.Add($"souls {souls} exceed soul memory {memory}");

        int deaths = (int)U32(c, L.Deaths);
        uint deathsMirror = U32(c, L.DeathsMirror);
        warn.Add(deathsMirror == (uint)deaths
            ? "Deaths: u32 at character +0x6C, matches its mirror at +0xBC (corroborated on Michael's saves, pending a die-once diff)."
            : $"Deaths: +0x6C reads {deaths} but its mirror +0xBC reads {deathsMirror}; the value may be wrong.");

        int? ngPlus = null;
        int cycle = U16(c, L.Playthrough);
        if (cycle is >= 1 and <= 100) ngPlus = cycle - 1;
        else warn.Add($"playthrough counter at +0x408 reads {cycle}; NG+ unknown");
        if (cycle > 1) warn.Add("NewGamePlus > 0 read from +0x408 (alfizari editor, sl2-analyzer); Michael's saves only show NG (1), so NG+ values are unverified on his data.");

        int playTime = (int)U32(h, rec + L.SumPlayTime);

        var unnamed = new SortedSet<int>();
        var inventory = ReadInventory(c, unnamed, warn);
        var equipped = ReadLoadout(c, unnamed, warn);
        if (unnamed.Count > 0)
            warn.Add($"item ids with no name in the DS2S row names (modded or cut items?): {string.Join(", ", unnamed)}");
        if (!_names.Loaded) warn.Add($"item names not loaded: {Ds2ItemNames.RelativeDir} not found");

        IReadOnlyList<string> bosses = [];
        IReadOnlyList<int> bonfires = [];
        int? lastBonfire = null;
        if (world != null && world.Length > L.BonfireLevels)
        {
            bonfires = Ds2EventFlags.Bonfires(world).Where(b => b.Level > 0).Select(b => (int)b.Id).ToList();
            bosses = Ds2BossFlags.Read(world).Where(s => s.Defeated).Select(s => s.BossId).ToList();
            // Only trusted when it looks like a bonfire id: DS2's BB*1000 + 650 + 5k, or Bonfire Collection's Lordran
            // 40000-48999 ending 50-95 (Firelink 40250). Not required to be lit: Michael's slot 2 rested at 40250, unlisted.
            if (world.Length >= L.LastBonfire + 4 && (world[L.LastBonfire + 3] << 8 | world[L.LastBonfire + 2]) is int last and > 0
                && (last % 1000 >= 650 || last is >= 40000 and < 49000 && last % 100 >= 50 && last % 5 == 0))
                lastBonfire = last;
            warn.Add("BossesDefeated: all 41 DS2 bosses read from once-killed flags and kill counts (rule observed on one third-party save and Michael's saves; NG+ behaviour unknown)");
        }
        else warn.Add("world entry missing or too small: bosses not read");

        if (equipped.Spells.Any(s => s != null))
            warn.Add(AttunedSpellsNote + " the 14-entry array at +0x208 (its length matches the 14 spell entries of the equip index table; slots seen used: 1 on Michael's save, 4 on a sample save).");

        return new GameCharacter
        {
            Game = Game.Ds2,
            Slot = slot,
            Name = name,
            SoulLevel = sl,
            Stats = stats,
            Souls = souls,
            SoulMemory = memory,
            Deaths = deaths,
            PlayTimeSeconds = playTime,
            NewGamePlus = ngPlus,
            Inventory = inventory,
            Equipped = equipped,
            BossesDefeated = bosses,
            BonfiresLit = bonfires,
            LastBonfire = lastBonfire,
            Warnings = warn,
        };
    }

    List<InventoryItem> ReadInventory(byte[] c, SortedSet<int> unnamed, List<string> warn)
    {
        var items = new List<InventoryItem>();
        foreach (var (start, end) in new[] { (L.InventoryStart, L.InventoryEnd), (L.KeyInventoryStart, L.KeyInventoryEnd) })
        {
            for (int o = start; o + L.RecordSize <= Math.Min(end, c.Length); o += L.RecordSize)
            {
                int id = (int)U32(c, o + L.RecId);
                if (id == 0 || id == -1) continue;
                var cat = Ds2ItemNames.Categorize(id);
                string? itemName = _names.Get(id);
                if (itemName == null) unnamed.Add(id);
                int upgrade = c[o + L.RecUpgrade];
                int infusionId = c[o + L.RecInfusion];
                string? infusion = null;
                int qty = 1;
                switch (cat)
                {
                    case ItemCategory.Weapon:
                        if (infusionId > 0)
                        {
                            infusion = infusionId < InfusionNames.Count ? InfusionNames[infusionId] : $"Unknown({infusionId})";
                            if (infusionId >= InfusionNames.Count) warn.Add($"item {id}: unknown infusion id {infusionId}");
                        }
                        break;
                    case ItemCategory.Armor:
                        if (infusionId != 0) warn.Add($"armor {id}: unexpected byte +13 = {infusionId}");
                        break;
                    case ItemCategory.Goods or ItemCategory.Ammo or ItemCategory.Other:
                        // Count is the low u16 of +8; the Estus Flask keeps current/max charges in the high two bytes.
                        // Reusable goods (Dragon Head/Torso Stone) hold an f32 durability there instead (00 00 0C 42 =
                        // 35.0, low u16 = 0): a record that exists is at least one item.
                        qty = Math.Max(1, (int)U16(c, o + L.RecCount));
                        upgrade = 0;
                        break;
                    default: // rings (the +N is in the id) and spells (+8 holds casts, not a count)
                        upgrade = 0;
                        break;
                }
                // The item box shares the main list: a record with the box flag is in the box (L.RecInBox).
                bool inBox = start == L.InventoryStart && c[o + L.RecInBox] == 1;
                items.Add(new InventoryItem(cat, id, qty, upgrade, infusion, itemName) { InStorage = inBox });
            }
        }
        return items;
    }

    Loadout ReadLoadout(byte[] c, SortedSet<int> unnamed, List<string> warn)
    {
        int? Id(int at, bool armor = false)
        {
            int v = (int)U32(c, at);
            if (v is 0 or -1 || v == L.BareHandId) return null;
            if (armor)
            {
                if (v is >= L.NakedArmorFirst and <= L.NakedArmorLast) return null;
                v += L.ArmorParamToItemParam;
            }
            if (_names.Get(v) == null) unnamed.Add(v);
            return v;
        }
        // Six hand slots, interleaved L1 R1 L2 R2 L3 R3.
        int?[] left = [Id(L.EquipHands), Id(L.EquipHands + 8), Id(L.EquipHands + 16)];
        int?[] right = [Id(L.EquipHands + 4), Id(L.EquipHands + 12), Id(L.EquipHands + 20)];
        int?[] rings = [.. Enumerable.Range(0, 4).Select(i => Id(L.EquipRings + 4 * i))];
        int?[] spells = [.. Enumerable.Range(0, L.EquipSpellCount).Select(i => Id(L.EquipSpells + 4 * i))];
        foreach (var s in spells)
            if (s != null && Ds2ItemNames.Categorize(s.Value) != ItemCategory.Spell) warn.Add($"attuned-spell array holds non-spell id {s}");
        return new Loadout(right, left,
            Id(L.EquipArmor, true), Id(L.EquipArmor + 4, true), Id(L.EquipArmor + 8, true), Id(L.EquipArmor + 12, true),
            rings, spells);
    }

    static ushort U16(byte[] b, int at) => at + 2 <= b.Length ? BitConverter.ToUInt16(b, at) : (ushort)0;
    static uint U32(byte[] b, int at) => at + 4 <= b.Length ? BitConverter.ToUInt32(b, at) : 0u;

    internal static string ReadName(byte[] b, int at)
    {
        var sb = new StringBuilder();
        for (int i = 0; i < 16 && at + 2 * i + 2 <= b.Length; i++)
        {
            char ch = (char)BitConverter.ToUInt16(b, at + 2 * i);
            if (ch == 0) break;
            sb.Append(ch);
        }
        return sb.ToString();
    }
}

namespace DSCollection.Core.Games.Ds2;

/// <summary>
/// Byte offsets inside the decrypted entries of a Dark Souls II: Scholar of the First Sin save (DS2SOFS0000.sl2).
/// Offsets are into the plaintext exactly as <c>SoulsFormats.Cryptography.SL2Decryptor.DecryptSL2File</c> returns it,
/// i.e. INCLUDING the 4-byte length prefix at +0. Tools that strip that prefix (sl2-analyzer, alfizari's editor) quote
/// every offset 4 lower. See docs/research/save-ds2.md for the evidence behind each value.
/// </summary>
public static class Ds2SaveLayout
{
    // ---- entries
    /// <summary>Data List (title screen) summaries, first copy.</summary>
    public const string HeaderEntry = "USER_DATA000";
    /// <summary>Data List summaries, second copy (records at <see cref="Summary2Base"/>).</summary>
    public const string Header2Entry = "USER_DATA022";
    public const int SlotCount = 10;
    /// <summary>Character entry of Data List slot n (1-10) is USER_DATA00n / USER_DATA010.</summary>
    public static string CharacterEntry(int slot) => $"USER_DATA{slot:D3}";
    /// <summary>World (map/event) entry of slot n is USER_DATA0(10+n).</summary>
    public static string WorldEntry(int slot) => $"USER_DATA{10 + slot:D3}";

    // ---- Data List summary records (USER_DATA000)
    public const int SummaryBase = 0x4D4, Summary2Base = 0x188, SummaryStride = 0x1F0;
    public const int SumStats = 0x20, SumName = 0x36, SumPlayTime = 0x78, SumMap = 0x7C, SumSoulLevel = 0x80;

    // ---- character entry (USER_DATA001..010)
    /// <summary>u16 x9 starting here. Save order is VGR END VIT ATN STR DEX INT FTH ADP (not menu order).</summary>
    public const int Stats = 0x24;
    public const int Vigor = 0x24, Endurance = 0x26, Vitality = 0x28, Attunement = 0x2A, Strength = 0x2C,
        Dexterity = 0x2E, Intelligence = 0x30, Faith = 0x32, Adaptability = 0x34;
    public const int SoulLevel = 0x3C, Souls = 0x40, SoulMemory1 = 0x44, SoulMemory2 = 0x48, CurrentHp = 0x4C;
    /// <summary>u32 total deaths (one source: sl2-analyzer differential). Unverified on Michael's saves.</summary>
    public const int Deaths = 0x6C;
    /// <summary>Second copy of the death count; equal to <see cref="Deaths"/> on all 4 of Michael's characters (bosses thread, 2026-10-30). +0x1C6C is not a mirror.</summary>
    public const int DeathsMirror = 0xBC;
    /// <summary>u16 playthrough number, 1 = first playthrough (NG), 2 = NG+1 ...</summary>
    public const int Playthrough = 0x408;
    /// <summary>u8 starting class id (1 Warrior, 2 Knight, 4 Bandit, 6 Cleric, 7 Sorcerer, 8 Explorer, 9 Swordsman, 10 Deprived).</summary>
    public const int StartingClass = 0x404;
    /// <summary>UTF-16LE, 0-terminated, at most 13 characters in game.</summary>
    public const int Name = 0x3C4;

    // equipped (all u32 ids; -1 = empty)
    /// <summary>Six u32 hand slots in the order L1 R1 L2 R2 L3 R3 (ItemParam ids; 3400000 = bare hand).</summary>
    public const int EquipHands = 0x190;
    /// <summary>Head, chest, hands, legs as ArmorParam ids (= ItemParam id - 10,000,000; 11001100..11001103 = naked).</summary>
    public const int EquipArmor = 0x1A8;
    /// <summary>Four u32: arrow 1, arrow 2, bolt 1, bolt 2 (ItemParam ids).</summary>
    public const int EquipAmmo = 0x1C0;
    /// <summary>Four u32 ring ids (RingParam = ItemParam ids, the +N is in the id).</summary>
    public const int EquipRings = 0x1D0;
    /// <summary>Ten u32 quick-item (belt) ids.</summary>
    public const int EquipQuickItems = 0x1E0;
    /// <summary>u32 attuned spell ids, 14 entries up to 0x23C, packed from the first, -1 = empty (0 on never-saved characters).
    /// Each has its record in the equip index table (spell 1-14). docs/research/ds2-attunement.md.</summary>
    public const int EquipSpells = 0x208, EquipSpellCount = 14;
    /// <summary>u8 index of the selected attuned spell; 0xFF on a character that never attuned one, 0 once one is
    /// (observed on 3 game-written attuned characters; er-save-manager). Inside the inventory block, between the two lists.</summary>
    public const int SelectedSpell = 0x10E31;
    public const byte NoSelectedSpell = 0xFF;

    public const int BareHandId = 3_400_000;
    public const int ArmorParamToItemParam = 10_000_000;
    public const int NakedArmorFirst = 11_001_100, NakedArmorLast = 11_001_103;

    // inventory: 16-byte records { u32 id, u32 0, u32 qty-or-durability, u8 upgrade, u8 infusion, u16 0 }
    public const int InventoryStart = 0x1E30, InventoryEnd = 0x10E20;
    /// <summary>Key items and gestures.</summary>
    public const int KeyInventoryStart = 0x10E34, KeyInventoryEnd = 0x11DF4;
    public const int RecordSize = 16, RecId = 0, RecCount = 8, RecUpgrade = 12, RecInfusion = 13;
    /// <summary>Item box flag: 1 = the record is in the item box (Bottomless Box), 0 = carried. Decoded 2026-11-18 from items
    /// put in the box in game on a copy of a real save (docs/shared-box.md): the u32 at +4 went 0 -> 0x100 and nothing else
    /// changed; a part of a stack put in the box is a second record of the same id with the flag set. Main list only.</summary>
    public const int RecInBox = 5;

    // ---- world entry (USER_DATA011..020)
    /// <summary>Global event-flag section: category 10 (flags 100000-109999) at +0, category 20 at +0x4E4.</summary>
    public const int FlagSection = 0x26D34, FlagCategoryStride = 0x4E4, FlagCategoryBytes = 1250;
    /// <summary>u16 bonfireIds[256] (sorted, 0-terminated), then u8 levels[256] at +0x200.</summary>
    public const int BonfireTable = 0x282CC, BonfireLevels = 0x284CC, BonfireCapacity = 256;
    /// <summary>The bonfire last rested at: u8 BB, u8 AA, u16 bonfire id (data/ref/michael-code/ds2-re-notes.md, session 4).</summary>
    public const int LastBonfire = 0x28ECE;

    // ---- where the character stands (warp preload, docs/research/warp-preload.md; Michael's save, 2026-11-07)
    /// <summary>Character entry: f32 x, y, z, then 1.0 at +0x0C. A real warp to Fire Keeper's Dwelling set (-180.41, 12.02,
    /// -139.61); MP saved at the Far Fire stood at (10.53, 5.92, -16.26), the spot 1.1 m in front of that bonfire.</summary>
    public const int Position = 0x3A0, PositionOne = 0x3AC;
    /// <summary>Character entry: facing as a direction f32 (sin a, 0, cos a, 0); 135 deg after the warp read (0.707, 0, -0.707).</summary>
    public const int Facing = 0x3B0;
    /// <summary>Character entry: u32 map, bytes [0][0][block][area] (m10_02 = 0x0A020000), right before the name.</summary>
    public const int Map = 0x3C0;
    /// <summary>Character entry: a second (u32 map, f32 x, y, z, f32 angle) at +0x1840. It equals the position after the warp;
    /// otherwise it lags behind (MP: the Far Fire while the character stood 3.5 m away). The preload writes both.</summary>
    public const int SpotMap = 0x1840, SpotPosition = 0x1844, SpotAngle = 0x1850;

    // ---- writer-side layout (docs/research/write-ds2.md; observed on Michael's 4 slots and the alfizari sample's 6)
    /// <summary>Block header of the inventory block in the character entry: u32 type 0x0A, u32 version 0x6C, u32 size 0x100BC.</summary>
    public const int InventoryBlockHeader = 0x1E10;
    /// <summary>Records the layout has room for: 3839 in the main list (0x1E30-0x10E20, as sl2-analyzer/alfizari) and 252 in the key
    /// list. The game's bag holds fewer main-list items than the layout has room for (1,788 vanilla, 3,836 with the Collection's
    /// invcap loader; past that every pickup fails), so the writer caps the list at <see cref="Ds2WriterOptions.MainListCapacity"/>.</summary>
    public const int InventoryCapacity = (InventoryEnd - InventoryStart) / RecordSize, KeyInventoryCapacity = (KeyInventoryEnd - KeyInventoryStart) / RecordSize;
    /// <summary>Global record index of key-list record 0 in the equip index table (0x0F00 + k).</summary>
    public const int KeyIndexBase = 0xF00;
    /// <summary>
    /// u16 global record index per equip slot (0xFFFF = empty), 42 entries in this order: R1 L1 R2 L2 R3 L3, head chest hands
    /// legs, ring 1-4, arrow 1-2, bolt 1-2, quick item 1-10, spell 1-14. Then 8 u16 gesture-shortcut indexes (0x0F00 + key index).
    /// </summary>
    public const int EquipIndexTable = 0x11E34, EquipIndexCount = 42, GestureIndexTable = 0x11E88, GestureIndexCount = 8;
    /// <summary>USER_DATA022's summary record mirrors character bytes 0x190-0x240 (equip ids) at record base - 0xB0.</summary>
    public const int SummaryEquipMirror = -0xB0, EquipIdsStart = 0x190, EquipIdsLength = 0xB0;
    /// <summary>Data List block header (u32 type 4, u32 version, u32 size 0x1370) in USER_DATA000 / USER_DATA022.</summary>
    public const int SummaryBlock = 0x350, Summary2Block = 0x4;
    /// <summary>u32 at summary block + 0x20: the last-played slot as a 0-based index (inferred from two saves, no source).</summary>
    public const int SummaryBlockLastSlot = 0x20;
    public const int NameMaxChars = 13;
    public const long SoulsMax = 999_999_999;
}

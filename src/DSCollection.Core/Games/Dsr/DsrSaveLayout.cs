namespace DSCollection.Core.Games.Dsr;

/// <summary>
/// Every offset the Dark Souls Remastered reader uses, in one place. Evidence for each: docs/research/save-dsr.md.
///
/// NOT YET CHECKED AGAINST ONE OF MICHAEL'S SAVES (he has none). Each value comes from open-source save editors / memory
/// tools; most were then checked on one real third-party save (Piroshkiv/DSRSave's sample DRAKS0005.sl2, one early-game
/// Warrior), which refuted three published constants (world-state position, inventory start, equipment index grid).
/// The reader adds a GameCharacter.Warnings entry for every field group while <see cref="VerifiedAgainstRealSave"/> is false.
///
/// Offset convention (same as the DS2 reader): offsets are relative to the decrypted entry plaintext INCLUDING its 4-byte
/// length prefix, i.e. exactly what SoulsFormats' SL2Decryptor.DecryptSL2File returns. sl2-analyzer, souls_givifier and
/// alfizari quote offsets without the prefix, so most constants are written as <c>P + sourceOffset</c>; DSRSave (C# and web)
/// quotes them 0x10 higher than this frame (its first 16 bytes are a phantom AES block).
/// </summary>
public static class DsrSaveLayout
{
    /// <summary>
    /// Flip to true only after the offsets below have been confirmed on one of Michael's own DSR saves. Most of them have
    /// been checked on ONE real third-party save (the sample DRAKS0005.sl2 in Piroshkiv/DSRSave, an early-game Warrior);
    /// that is recorded per field in docs/research/save-dsr.md but is not enough to flip this.
    /// </summary>
    public const bool VerifiedAgainstRealSave = false;

    /// <summary>Length prefix at plaintext +0.</summary>
    public const int P = 4;

    // ---- Container (5 sources agree; see doc) ----
    public const string DefaultFileName = "DRAKS0005.sl2";
    public const int EntryCount = 11;          // USER_DATA000..USER_DATA010
    public const int SlotCount = 10;           // USER_DATA000..009 = load-menu slots 1..10
    public const int MenuEntryIndex = 10;      // USER_DATA010 = load-menu summaries
    public const int FirstEntryDataOffset = 0x2C0; // pawREP unpacker, DSRSave
    public const int EntryStride = 0x60030;    // 16 MD5 + 16 IV + 0x60010 ciphertext (pawREP, DSRSave, sl2-analyzer)
    public const int FileSize = 0x4204D0;      // 0x2C0 + 11 * 0x60030
    public const int ExpectedDataLength = 0x60000; // value of the length prefix (sl2-analyzer: "393216-byte slot")

    public static string EntryName(int index) => $"USER_DATA{index:D3}";
    /// <summary>Character entry name of load-menu slot 1..10.</summary>
    public static string CharacterEntry(int slot) => EntryName(slot - 1);
    public static string MenuEntry => EntryName(MenuEntryIndex);

    // ---- Menu entry USER_DATA010 (souls_givifier + SL2Bonfire agree on 0xB0/0xC0/400; sl2-analyzer on +36/+40) ----
    public const int MenuOccupancy = P + 0xB0;   // u8[10], non-zero = slot used
    public const int MenuRecordBase = P + 0xC0;
    public const int MenuRecordStride = 400;     // 0x190 (PtDE uses 0x170 per dsfp; DSR uses 400 per two sources)
    public const int MenuName = 0x00;            // UTF-16, 13 chars max
    public const int MenuSoulLevel = 36;         // u32 (sl2-analyzer)
    public const int MenuPlayTime = 40;          // u32 seconds (sl2-analyzer)
    public const int NameMaxChars = 13;          // SL2Bonfire MaxCharacterNameLength, souls_givifier name_max_len

    // ---- Character entry USER_DATA00(slot-1) ----
    // The character block is a copy of the game's PlayerGameData at data +0x4C: DSR-Gadget's memory offsets
    // (Vitality 0x40 ... Class 0xCE) + 0x4C reproduce the save offsets of DSRSave, alfizari and sl2-analyzer exactly.
    public const int PlayerGameDataInSlot = 0x4C;
    public const int Vitality = P + 0x8C;
    public const int Attunement = P + 0x94;
    public const int Endurance = P + 0x9C;
    public const int Strength = P + 0xA4;
    public const int Dexterity = P + 0xAC;
    public const int Intelligence = P + 0xB4;
    public const int Faith = P + 0xBC;
    public const int Humanity = P + 0xD0;
    public const int Resistance = P + 0xD4;
    public const int SoulLevel = P + 0xDC;
    public const int Souls = P + 0xE0;
    public const int SoulsEarned = P + 0xE4;     // dsfp "earned (could be exp)"; souls_givifier raises it with souls. Not exported.
    public const int Name = P + 0xF4;            // UTF-16
    public const int Gender = P + 0x116;         // u8, 1 = male (alfizari + dsfp + DSR-Gadget 0xCA)
    public const int Class = P + 0x11A;          // u8, 0 Warrior .. 9 Deprived (DSRSave, alfizari, DSR-Gadget 0xCE)
    public const int Covenant = P + 0x15F;       // u8 (DSRSave only)
    public const int NameCopy = P + 0x178;       // second UTF-16 name (DSRSave 0x18C-0x14, alfizari magic-139)

    /// <summary>21-byte pattern that alfizari and sl2-analyzer locate the character block by.</summary>
    public static ReadOnlySpan<byte> AnchorPattern =>
        [0x00, 0xFF, 0xFF, 0xFF, 0xFF, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0xFF, 0xFF, 0xFF, 0xFF];
    /// <summary>Where the anchor sits when the block is at the fixed offsets above (name = anchor - 271).</summary>
    public const int Anchor = Name + 271;        // P + 0x203

    public const int NewGamePlus = Anchor + 0x1E3A7; // u8, P + 0x1E5AA (alfizari ng_distance; sl2-analyzer)

    // ---- Inventory ----
    // A fixed array of 2048 28-byte records at P + 0x35C (DSRSave web editor INVENTORY_START 0x370 in its +0x10 frame;
    // DSRSave C# 0x370 - 30*28 counts the same array from 30 records earlier). The equipment index array (+0x298) holds
    // indices into THIS array: on the real third-party save (docs/research/save-dsr.md, "Real save") all 9 equipped slots'
    // indices point at a record with the same id, and Fists sits at index 64; indices 0..63 hold key items.
    public const int InventoryBase = P + 0x35C;   // 0x360
    public const int InventoryCapacity = 2048;    // DSRSave MAX_SLOTS; 0x360 + 2048*28 = 0xE360 (real save: array ends there)
    public const int FistsIndex = 64;             // real save; first index after the key-item block
    /// <summary>Fallback only (block moved): alfizari/sl2-analyzer find the Fists record by this pattern after +0x98C.</summary>
    public const int InventoryScanStart = P + 0x988;
    public const int InventoryScanWindow = 0x200;
    /// <summary>[previous record's last u32 = 0][type 0 = weapon][id 900000 = Fists].</summary>
    public static ReadOnlySpan<byte> InventoryAnchor => [0, 0, 0, 0, 0, 0, 0, 0, 0xA0, 0xBB, 0x0D, 0x00];
    public const int InventoryAnchorToRecord = 4;
    public const int RecordSize = 28;
    public const int RecType = 0, RecId = 4, RecQuantity = 8, RecOrder = 12, RecExists = 16, RecDurability = 20;

    public const uint TypeWeapon = 0x00000000, TypeArmor = 0x10000000, TypeRing = 0x20000000, TypeGoods = 0x40000000;

    // ---- Equipment (DSRSave lineage; real save: R1/L1/L2/R2, armor, legs, quick-item indices all point at matching records). ----
    // Item id array; the parallel inventory-index array (indices into InventoryBase) is at -0x6C.
    public const int EquipIds = P + 0x300;
    public const int EquipIndexToIds = 0x6C;
    public const int EquipLeft1 = EquipIds + 0x00, EquipRight1 = EquipIds + 0x04, EquipLeft2 = EquipIds + 0x08, EquipRight2 = EquipIds + 0x0C;
    public const int EquipHead = EquipIds + 0x20, EquipChest = EquipIds + 0x24, EquipHands = EquipIds + 0x28, EquipLegs = EquipIds + 0x2C;
    public const int EquipRing1 = EquipIds + 0x34, EquipRing2 = EquipIds + 0x38;
    public const int FistsId = 900000;
    public const int NakedArmorFirst = 900000, NakedArmorLast = 903000;

    // ---- World state: deaths counter + event-flag region. These MOVE between saves. ----
    // sl2-analyzer publishes fixed offsets (deaths data 0x1F2D8, flags data 127721) measured on its own saves, but on the
    // real third-party save the same struct ([deaths][0xFFFFFFFF][u32][2048], flags 0x11 after deaths) sits 0x9C bytes
    // earlier, at +0x1F240. DSRSave's web editor finds world flags relative to "pattern1", the last
    // FFFFFFFF 00000000 FFFFFFFF 00000000 in its 0x1F000..0x1FFFF window, and on the real save deaths = pattern1 + 0x42.
    // So the reader searches for the struct and cross-checks it against pattern1 instead of using a constant.
    public const int Sl2AnalyzerDeaths = P + 0x1F2D8;       // sl2-analyzer's constant, kept for reference / docs
    public const int DeathsSentinelDelta = 4;               // u32 0xFFFFFFFF right after deaths
    public const int DeathsMarkerDelta = 12;                // u32 2048 (sl2-analyzer; real save agrees)
    public const uint DeathsMarker = 2048;
    public const int DeathsToEventFlags = 0x11;             // sl2-analyzer 127721 - 0x1F2D8; real save agrees
    public const int WorldSearchStart = P + 0x1E000, WorldSearchEnd = P + 0x21000;
    public static ReadOnlySpan<byte> Pattern1 => [0xFF, 0xFF, 0xFF, 0xFF, 0, 0, 0, 0, 0xFF, 0xFF, 0xFF, 0xFF, 0, 0, 0, 0];
    public const int Pattern1SearchStart = P + 0x1EFEC;     // DSRSave web 0x1F000 in its +0x10 frame
    public const int Pattern1SearchEnd = P + 0x1FFEB;       // last byte the pattern may cover (web 0x1FFFF)
    public const int Pattern1ToDeaths = 0x42;               // real save: 0x1F1FE -> 0x1F240
    public const int Pattern1ToEventFlags = 0x53;           // DSRSave npc_data.json bits (Quelaag 0x55.6, O&S 0x55.3, Gwyndolin 0x46C6.3, Artorias 0x2356.6)
    public const int Pattern1ToNgPlus = -0xBC0;             // DSRSave web NG_PLUS_RELATIVE_OFFSET; disagrees with alfizari's fixed spot on some saves
    public const int EventFlagRegionSanitySpan = 23156;     // sl2-analyzer DS1_FLAG_SPAN
    public const double EventFlagRegionMaxDensity = 0.05;

    // ---- Used by DsrSaveWriter only (docs/research/write-dsr.md). Same frame: decrypted entry incl. the length prefix. ----
    // Observed = seen on Michael's DRAKS0005.sl2 (5 characters) and the DSRSave sample; source = named tool.
    /// <summary>u8 "weapon level": the highest weapon level ever held (DSRSave web Inventory.weaponLevel 0x179, -0x10 frame).
    /// Observed: equals DSRSave's weapon-level formula over the held weapons on all 6 characters.</summary>
    public const int WeaponLevel = 0x169;
    /// <summary>u64 FILETIME of the slot's last save, followed by the ASCII game version "1.03.1" (observed on all 6
    /// characters; the newest one, 2026-10-29 15:55, is 12 minutes before Michael copied the file). No source.</summary>
    public const int SaveTimestamp = 0x1A0;
    public const int SaveVersionText = 0x1A8;
    /// <summary>i32 equipment arrays: inventory index at <see cref="EquipIndex"/> + 4k, stored id at <see cref="EquipIds"/> + 4k.</summary>
    public const int EquipIndex = EquipIds - EquipIndexToIds; // 0x298
    /// <summary>Equipment slot numbers k (DSRSave EQUIPMENT_SLOTS for 0-3; the rest observed on Michael's saves).</summary>
    public const int SlotL1 = 0, SlotR1 = 1, SlotL2 = 2, SlotR2 = 3, SlotArrow1 = 4, SlotBolt1 = 5, SlotArrow2 = 6, SlotBolt2 = 7,
        SlotHead = 8, SlotChest = 9, SlotHands = 10, SlotLegs = 11, SlotHair = 12, SlotRing1 = 13, SlotRing2 = 14, SlotQuick1 = 15;
    public const int QuickSlots = 5, EquipSlotCount = 20;
    /// <summary>u32 counts of used inventory records: non-key (64+) and key (0-63); then u32 2048 (capacity). Observed exact on
    /// all 5 of Michael's characters (the DSRSave sample, edited by that editor, does not match).</summary>
    public const int NonKeyCount = P + 0x350, KeyCount = P + 0x354, CapacityField = P + 0x358;
    /// <summary>u32 after the inventory array: highest record index in use (DSRSave web updateItemsNumber at 0xE370, -0x10 frame).
    /// Observed: equals the highest used index on long-played characters; 76 on two fresh Warriors whose highest is 73/74.</summary>
    public const int InventoryHighWater = InventoryBase + InventoryCapacity * RecordSize; // 0xE360

    // ---- Bottomless Box (2026-11-18: items put in the box in game on a copy of a real save, before/after diff,
    // docs/shared-box.md). A separate array of 2048 32-byte records at P + 0xE490 (all 2048 either used or exactly the empty
    // pattern), then a u32 high-water mark (the last index used, like the inventory's). A record: +0 typed id (type nibble |
    // id), +4 order (sort key << 12 | the inventory index it came from), +8 u16 quantity, +0xA u16 1, +0xC durability,
    // +0x10 the inventory record's last u32, the rest 0. Empty: FFFFFFFF FFFFFFFF 00000000 FFFFFFFF, 16 zero bytes.
    public const int BoxBase = P + 0xE490;        // 0xE494
    public const int BoxCapacity = 2048;
    public const int BoxRecordSize = 32;
    public const int BoxHighWater = BoxBase + BoxCapacity * BoxRecordSize; // 0x1E494
    public const int BoxTyped = 0x00, BoxOrder = 0x04, BoxQuantity = 0x08, BoxInUse = 0x0A, BoxDurability = 0x0C, BoxLast = 0x10;
    /// <summary>The attuned spells: 12 x (u32 spell id, u32 remaining uses × 3), packed to the front, empty = (-1, 0).
    /// OBSERVED in game-written saves of the DSR kit boots (2026-11-05): p9/p11 (3000, 87) / (3000, 90) for Soul Arrow
    /// (29 / 30 uses), p12 (4990, 12) (5990, 18) (3000, 90) = Floating Chaos 4 uses, Lightning Arrow 6, Soul Arrow 30; a
    /// save with pairs written as (id, 0) loaded attuned at full uses and cast (p12). docs/research/dsr-attunement.md.</summary>
    public const int Attuned = InventoryHighWater + 4, AttunedRecords = 12; // 0xE364
    /// <summary>i32 after the attunement: the selected pair (OBSERVED: 0 once a spell is attuned, -1 with none).</summary>
    public const int AttunedSelected = Attuned + AttunedRecords * 8; // 0xE3C4
    /// <summary>Old names (before the record was decoded).</summary>
    public const int AttunementCandidate = Attuned, AttunementCandidateCount = AttunedRecords, AfterAttunement = AttunedSelected;
    /// <summary>6 x i32: copies of the 5 quick-item inventory indices, then the selected one (observed on all 5 characters).</summary>
    public const int QuickIndexCopy = AfterAttunement + 4; // 0xE3C8
    /// <summary>Menu entry: u8 index (0-9) of the slot the game saved last (inferred; see write-dsr.md, "Last-played slot").</summary>
    public const int MenuLastSlot = P + 0x45;
    /// <summary>Menu record: u32 copy of the character's souls-earned field (+0xE8). Observed equal on all 6 characters.</summary>
    public const int MenuSoulsEarned = 44;

    // ---- Where the character stands (warp preload, docs/research/warp-preload.md; Michael's save, 2026-11-07) ----
    /// <summary>Slot header u32: the map the character stands in, bytes [0][0][block][area] (m10_02 = 0x0A020000). Observed on
    /// all six of Michael's characters, agreeing with where each was; a boot warp from m10_02 to Firelink changed only this
    /// block's play time, position and facing.</summary>
    public const int HeaderMap = 0x08;
    /// <summary>Slot header (u32 offset, u32 size) of the section that starts with the position; it moves with the world
    /// block (0x35F1E..0x35FD6 on Michael's six slots).</summary>
    public const int HeaderPositionSection = 0x48;
    /// <summary>In the position section: f32 x, y, z at +4, f32 1.0 at +0x10, f32 facing (radians about Y) at +0x18.</summary>
    public const int PosX = 0x04, PosOne = 0x10, PosAngle = 0x18, PosSectionMin = 0x1C;
    /// <summary>Menu record: u32 map (as <see cref="HeaderMap"/>) at +0x30 and u32 place id at +0x34 (area*100 + block*10 on
    /// all six records; the load menu's place name).</summary>
    public const int MenuMap = 0x30, MenuPlace = 0x34;
    public const int MenuNameBytes = 28; // 13 UTF-16 units + terminator; record +28 is another field (4 on the DSRSave sample)
    public const int FistsSortKey = 175000; // observed: Fists record order 0x2AB98xxx on every character
    /// <summary>u32 current / max / base max HP and stamina. Observed on all 6 characters: base = DSRSave VIT_TO_HP[VIT] and
    /// END_TO_STAMINA[END]; max = base unless an effect applies (MIKEBTC 903 vs 821); current at most max. DSRSave writes
    /// +0x6C/+0x68 (its 0x7C/0x78) and +0x88 (its 0x98) from those tables. +0x70..+0x78 follow ATN (8 per point, observed,
    /// no source) and are never written.</summary>
    public const int HpCurrent = 0x64, HpMax = 0x68, HpBase = 0x6C, StaminaCurrent = 0x80, StaminaMax = 0x84, StaminaBase = 0x88;
}

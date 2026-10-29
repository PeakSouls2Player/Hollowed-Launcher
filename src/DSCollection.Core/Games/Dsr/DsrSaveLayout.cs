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
}

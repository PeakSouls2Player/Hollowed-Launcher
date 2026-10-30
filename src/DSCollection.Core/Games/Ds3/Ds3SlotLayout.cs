using System.Buffers.Binary;
using System.Text;

namespace DSCollection.Core.Games.Ds3;

/// <summary>Which of the four 16-byte item lists an entry came from.</summary>
public enum Ds3ItemList
{
    /// <summary>Held inventory, common list (0x780 entries).</summary>
    Held,
    /// <summary>Held inventory, key-item list (0x80 entries).</summary>
    Key,
    /// <summary>Third list after the key items (0x80 entries); empty in every save seen so far.</summary>
    Third,
    /// <summary>Storage box (bottomless box), common list.</summary>
    Storage,
}

/// <summary>One raw inventory / storage entry: [u32 handle][u32 typed item id][u32 quantity][u32 index].</summary>
public readonly record struct Ds3InventoryEntry(uint Handle, uint TypedId, uint Quantity, uint Index, int Offset, int Position, Ds3ItemList List)
{
    /// <summary>Item id without the type nibble (the param row id plus infusion*100 + upgrade for weapons).</summary>
    public int Id => (int)(TypedId & 0x0FFFFFFF);
    /// <summary>Type nibble of the item id: 0 weapon, 1 armor, 2 ring, 4 goods.</summary>
    public int Kind => (int)(TypedId >> 28);
    public bool IsEmpty => Handle == 0 || TypedId == 0xFFFFFFFF;
}

/// <summary>
/// Resolved offsets inside one decrypted DS3 character slot (USER_DATA000-009, length prefix included).
///
/// DS3 slot data is variable-length (the gaitem table grows by 52 bytes per weapon/armor piece, and a count-prefixed
/// table sits between the held inventory and the storage box), so nothing past the header is at a fixed offset.
/// Anchors, each one checked before use:
///  1. Section directory at 0x10-0x5F: (u32 offset, u32 size) pairs that must chain contiguously.
///  2. Gaitem table: 6144 entries walked from directory[0x10].offset + 4; every used entry's handle has its slot index in
///     its low 16 bits (checked).
///  3. Player block at the gaitem end: name, stats, equipment, then the held inventory (fixed size 0x8810).
///  4. Storage box count field = table1 + 4 + 8 * table1Count + 0x18C, confirmed by the "FACE" appearance block that
///     must end exactly there.
///  5. Gesture list right after the storage box: 41 x (u16 2*(k+1)+unlocked, u16 k), a self-describing pattern that
///     confirms the whole chain.
///  6. NG+ counter = last u32 of directory section 0x30 (er-save-manager) or the u16 right after that section
///     (alfizari, sl2-analyzer); both are read and the reader arbitrates with the cycle flags 50-56.
///     Event flags = directory section 0x38 + 4.
///  7. Death-count candidate: u32 at directory section 0x38 offset - 0x11, followed by a 0xFFFFFFFF sentinel
///     (inferred from 7 real slots; unverified, see docs/research/save-ds3.md).
/// See docs/research/save-ds3.md for the sources and what was verified against Michael's saves.
/// </summary>
public sealed class Ds3SlotLayout
{
    // --- slot header ---
    public const int SizeField = 0x00;
    public const int VersionField = 0x04;
    public const int PlayTimeMsField = 0x0C;
    public const uint ExpectedVersion = 0x62;
    /// <summary>Directory pair fields, in file order (each is u32 offset, u32 size).</summary>
    public static readonly int[] DirectoryFields = [0x10, 0x18, 0x28, 0x30, 0x38, 0x40, 0x48, 0x50, 0x58];
    public const int DirPlayerData = 0x10, DirPlayerGameData = 0x18, DirBeforeNg = 0x28, DirNg = 0x30, DirEventFlags = 0x38;

    // --- gaitem table ---
    public const int GaitemCount = 6144;
    public const int GaitemSmall = 8, GaitemLarge = 60;

    // --- player block, relative to the gaitem end ---
    public const int RelHp = 0x08, RelMaxHp = 0x0C, RelBaseMaxHp = 0x10;
    public const int RelFp = 0x14, RelMaxFp = 0x18, RelBaseMaxFp = 0x1C;
    public const int RelStamina = 0x24, RelMaxStamina = 0x28, RelBaseMaxStamina = 0x2C;
    public const int RelVigor = 0x34, RelAttunement = 0x38, RelEndurance = 0x3C, RelStrength = 0x40, RelDexterity = 0x44,
        RelIntelligence = 0x48, RelFaith = 0x4C, RelLuck = 0x50, RelVitality = 0x5C;
    public const int RelSoulLevel = 0x60, RelSouls = 0x64, RelSoulMemory = 0x68;
    public const int RelName = 0x78, NameChars = 16;
    /// <summary>
    /// Online counters (PlayerGameData; save rel = memory offset - 0x10, the same shift as SL 0x70 -> 0x60 and name
    /// 0x88 -> 0x78). Memory offsets from The Grand Archives' DS3 CT @6f6a1e0 (GameDataMan+0x10: MultiPlay 0xB4,
    /// CoopPlaySuccess 0xB8, ThiefInvadePlaySuccess 0xBC, DarkSpiritDefeat 0x11C, HostDefeatCount 0x120). Single
    /// source; Michael's saves have no online play, so all read 0 there.
    /// </summary>
    public const int RelMultiPlayCount = 0xA4, RelCoopSuccess = 0xA8, RelInvadeSuccess = 0xAC, RelDarkSpiritDefeat = 0x10C, RelHostDefeat = 0x110;
    public const int RelBodyType = 0x9A, RelClass = 0x9E;
    public const int RelEquipIndexes = 0x1F0, RelEquipIds = 0x264, RelEquipHandles = 0x2BC, EquipSlotCount = 22;
    public const int RelHeldInventory = 0x318;

    // --- item lists (relative to a list's first count field) ---
    public const int EntrySize = 16;
    public const int CommonCap = 0x780, KeyCap = 0x80, ThirdCap = 0x80;
    public const int KeyCountRel = 4 + CommonCap * EntrySize;            // 0x7804
    public const int ThirdCountRel = KeyCountRel + 4 + KeyCap * EntrySize; // 0x8008
    public const int LastIndexRel = ThirdCountRel + 4 + ThirdCap * EntrySize; // 0x880C
    public const int InventoryBytes = LastIndexRel + 4;                  // 0x8810

    // --- after the held inventory ---
    public const int AttunementSlots = 14;
    /// <summary>Quick item records (u32 handle, u32 index position) after the 14 attunement records and the s32 selected record.</summary>
    public const int QuickSlots = 10;
    /// <summary>Six more (handle, index) records after the quick items and one u32 (Darksign, Black Separation Crystal and
    /// White Circlet on new characters). Purpose unknown (er-save-manager: "unknown item slots").</summary>
    public const int ExtraItemSlots = 6;
    /// <summary>Records in the second item-id copy that follows table1: 22 equip slots, 10 quick items, 6 extra item slots.</summary>
    public const int IdCopyCount = EquipSlotCount + QuickSlots + ExtraItemSlots;
    public const int Table1FromInventoryEnd = 0x118;
    public const int StorageFromTable1End = 0x18C;
    public const int GestureCount = 41;
    public const int FaceBlockSize = 0xF4;

    // --- before the event-flag section (relative to directory section 0x38's offset) ---
    /// <summary>Death-count candidate: u32 this many bytes before the event-flag section. Unverified inference.</summary>
    public const int DeathsBeforeFlagSection = 0x11;
    /// <summary>u32 0xFFFFFFFF expected right after the death-count candidate.</summary>
    public const int DeathsSentinelBeforeFlagSection = 0x0D;

    public byte[] Data { get; }
    public uint Version { get; }
    public uint PlayTimeMs { get; }
    public int PlayerData { get; }
    public int GaitemStart { get; }
    public int GaitemEnd { get; }
    public int HeldInventory { get; }
    public int Attunement { get; }
    public int Table1 { get; }
    public int Table1Count { get; }
    public int Face { get; }
    public int Storage { get; }
    public int Gestures { get; }
    /// <summary>First quick-item record (10 x [u32 handle][u32 index position]).</summary>
    public int QuickItems => Attunement + AttunementSlots * 8 + 4;
    /// <summary>First of the six extra (handle, index) records (after the quick items and one u32).</summary>
    public int ExtraItems => QuickItems + QuickSlots * 8 + 4;
    /// <summary>Second copy of the item ids with type nibble (22 equip, 10 quick, 6 extra), right after table1.</summary>
    public int IdCopy => Table1 + 4 + Table1Count * 8;
    /// <summary>End of the last directory section; the bytes after it up to the size field's end are stale buffer content.</summary>
    public int UsedEnd { get { var (o, sz) = Dir(Data, DirectoryFields[^1]); return o + sz; } }
    public int NgPlusField { get; }
    /// <summary>The u16 right after directory section 0x30: where alfizari and sl2-analyzer read NG+.</summary>
    public int NgPlusAltField { get; }
    /// <summary>Death-count candidate field (unverified; see <see cref="DeathsBeforeFlagSection"/>).</summary>
    public int DeathsField { get; }
    public int DeathsSentinelField { get; }
    public int EventFlags { get; }
    public int EventFlagsLength { get; }
    /// <summary>Non-fatal oddities found while resolving the layout.</summary>
    public IReadOnlyList<string> Notes { get; }

    Ds3SlotLayout(byte[] data, List<string> notes, int playerData, int gaitemEnd, int table1Count, int face, int storage)
    {
        Data = data;
        Notes = notes;
        Version = U32(data, VersionField);
        PlayTimeMs = U32(data, PlayTimeMsField);
        PlayerData = playerData;
        GaitemStart = playerData + 4;
        GaitemEnd = gaitemEnd;
        HeldInventory = gaitemEnd + RelHeldInventory;
        Attunement = HeldInventory + InventoryBytes;
        Table1 = Attunement + Table1FromInventoryEnd;
        Table1Count = table1Count;
        Face = face;
        Storage = storage;
        Gestures = storage + InventoryBytes;
        var (ngOff, ngSize) = Dir(data, DirNg);
        NgPlusField = ngOff + ngSize - 4;
        NgPlusAltField = ngOff + ngSize;
        var (efOff, efSize) = Dir(data, DirEventFlags);
        DeathsField = efOff - DeathsBeforeFlagSection;
        DeathsSentinelField = efOff - DeathsSentinelBeforeFlagSection;
        EventFlags = efOff + 4;
        EventFlagsLength = efSize - 4;
    }

    public static uint U32(byte[] d, int o) => BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(o, 4));
    public static (int Offset, int Size) Dir(byte[] d, int field) => ((int)U32(d, field), (int)U32(d, field + 4));

    /// <summary>A never-used slot: 0xC0000 size field and nothing after it.</summary>
    public static bool IsEmptySlot(byte[] data) => data.Length < 0x60 || data.AsSpan(4, 0x5C).IndexOfAnyExcept((byte)0) < 0;

    /// <summary>Resolves every anchor; throws <see cref="InvalidDataException"/> naming the first check that failed.</summary>
    public static Ds3SlotLayout Parse(byte[] data)
    {
        var notes = new List<string>();
        if (data.Length < 0x100) throw new InvalidDataException("slot is too short");
        uint size = U32(data, SizeField);
        if (size > data.Length - 4) throw new InvalidDataException($"size field 0x{size:X} exceeds the slot");
        uint version = U32(data, VersionField);
        if (version != ExpectedVersion) notes.Add($"slot version 0x{version:X} (only 0x{ExpectedVersion:X}, game 1.15.x, was checked)");

        // 1. Directory: 0x10/0x18 start together; 0x18 -> 0x28 -> 0x30 chain inside 0x10; 0x10 -> 0x38 -> ... -> 0x58 contiguous.
        var pairs = DirectoryFields.Select(f => Dir(data, f)).ToArray();
        if (pairs[0].Offset != pairs[1].Offset) throw new InvalidDataException("section directory: 0x10 and 0x18 do not start together");
        static void Chain((int Offset, int Size) a, (int Offset, int Size) b, string what)
        {
            if (a.Offset + a.Size != b.Offset) throw new InvalidDataException($"section directory: {what} is not contiguous");
        }
        Chain(pairs[1], pairs[2], "0x18->0x28");
        Chain(pairs[2], pairs[3], "0x28->0x30");
        Chain(pairs[0], pairs[4], "0x10->0x38");
        for (int i = 4; i < pairs.Length - 1; i++) Chain(pairs[i], pairs[i + 1], $"0x{DirectoryFields[i]:X}->0x{DirectoryFields[i + 1]:X}");
        var last = pairs[^1];
        if (last.Offset + last.Size > data.Length) throw new InvalidDataException("section directory runs past the slot");
        int playerData = pairs[0].Offset;
        int pgdEnd = pairs[1].Offset + pairs[1].Size;

        // 2. Gaitem table walk; entry k's handle carries k in its low 16 bits.
        int o = playerData + 4;
        for (int k = 0; k < GaitemCount; k++)
        {
            uint h = U32(data, o);
            uint type = h & 0xF0000000;
            if (h != 0 && (h & 0xFFFF) != k) throw new InvalidDataException($"gaitem entry {k} has handle 0x{h:X8}; table walk is off");
            o += h != 0 && (type == 0x80000000 || type == 0x90000000) ? GaitemLarge : GaitemSmall;
            if (o > pgdEnd) throw new InvalidDataException("gaitem table runs past its section");
        }
        int gaitemEnd = o;

        // 3./4. Held inventory is fixed-size; table1 is count-prefixed; storage follows the FACE block.
        int held = gaitemEnd + RelHeldInventory;
        int table1 = held + InventoryBytes + Table1FromInventoryEnd;
        if (table1 + 4 > pgdEnd) throw new InvalidDataException("held inventory runs past the player game data section");
        uint t1 = U32(data, table1);
        if (t1 > 0x10000) throw new InvalidDataException($"table before the storage box has impossible count {t1}");
        int table1End = table1 + 4 + (int)t1 * 8;
        int storage = table1End + StorageFromTable1End;
        // Bounds first, so a bad count gives InvalidDataException instead of an out-of-range read.
        if ((long)storage + InventoryBytes + GestureCount * 4 > pgdEnd)
            throw new InvalidDataException($"storage box at 0x{storage:X} (table count {t1}) falls outside the player game data section");
        int face = storage - FaceBlockSize;
        if (!(data.AsSpan(face, 4).SequenceEqual("FACE"u8) && U32(data, face + 8) == FaceBlockSize))
        {
            // Fall back to searching: the FACE block must end exactly at the storage count field.
            int found = data.AsSpan(table1End, storage - table1End).IndexOf("FACE"u8);
            if (found < 0) throw new InvalidDataException("no FACE block before the storage box");
            face = table1End + found;
            if (face + (int)U32(data, face + 8) != storage)
                throw new InvalidDataException("FACE block does not end at the storage box count field");
            notes.Add($"FACE block size 0x{U32(data, face + 8):X} (0x{FaceBlockSize:X} expected)");
        }

        // 5. Gesture list after the storage box (in bounds: checked above).
        int gestures = storage + InventoryBytes;
        for (int k = 0; k < GestureCount; k++)
        {
            ushort value = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(gestures + 4 * k));
            ushort order = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(gestures + 4 * k + 2));
            if (order != k || value >> 1 != k + 1) throw new InvalidDataException($"gesture {k} does not match; storage box offset chain is off");
        }

        return new Ds3SlotLayout(data, notes, playerData, gaitemEnd, (int)t1, face, storage);
    }

    // ---------------- field readers ----------------

    public int Player(int rel) => (int)U32(Data, GaitemEnd + rel);

    public string Name
    {
        get
        {
            var span = Data.AsSpan(GaitemEnd + RelName, NameChars * 2);
            string s = Encoding.Unicode.GetString(span);
            int nul = s.IndexOf('\0');
            return nul >= 0 ? s[..nul] : s;
        }
    }

    /// <summary>NG+ counter as er-save-manager reads it (last u32 of directory section 0x30).</summary>
    public int NgPlus => (int)U32(Data, NgPlusField);

    /// <summary>NG+ counter as alfizari / sl2-analyzer read it (u16 right after directory section 0x30), or null if out of the slot.</summary>
    public int? NgPlusAlt => NgPlusAltField + 2 <= Data.Length ? BinaryPrimitives.ReadUInt16LittleEndian(Data.AsSpan(NgPlusAltField)) : null;

    /// <summary>Death-count candidate, or null when the 0xFFFFFFFF sentinel after it is missing. Unverified inference.</summary>
    public int? DeathCountCandidate =>
        DeathsField >= 0 && DeathsSentinelField + 4 <= Data.Length && U32(Data, DeathsSentinelField) == 0xFFFFFFFF
            ? (int)U32(Data, DeathsField) : null;

    /// <summary>Last rested bonfire candidate: the u32 after the death counter's sentinel (Elden Ring keeps its last grace there too).</summary>
    public int? LastBonfireCandidate => DeathCountCandidate != null && DeathsSentinelField + 8 <= Data.Length ? (int)U32(Data, DeathsSentinelField + 4) : null;

    /// <summary>Equip slot k (0-21): (inventory index or 0xFFFFFFFF, item id without type nibble, gaitem/goods handle).</summary>
    public (uint Index, uint Id, uint Handle) Equip(int k) =>
        (U32(Data, GaitemEnd + RelEquipIndexes + 4 * k), U32(Data, GaitemEnd + RelEquipIds + 4 * k), U32(Data, GaitemEnd + RelEquipHandles + 4 * k));

    /// <summary>Attuned spell ids (goods ids without the type nibble), in slot order.</summary>
    public IReadOnlyList<int> AttunedSpells()
    {
        var list = new List<int>();
        for (int k = 0; k < AttunementSlots; k++)
        {
            uint id = U32(Data, Attunement + 8 * k);
            if (id != 0xFFFFFFFF && id != 0) list.Add((int)id);
        }
        return list;
    }

    /// <summary>All non-empty entries of one list. Entries with the new-character placeholder handle 0xB0FFFFFF are skipped.</summary>
    public IEnumerable<Ds3InventoryEntry> Entries(Ds3ItemList list)
    {
        (int countField, int cap) = list switch
        {
            Ds3ItemList.Held => (HeldInventory, CommonCap),
            Ds3ItemList.Key => (HeldInventory + KeyCountRel, KeyCap),
            Ds3ItemList.Third => (HeldInventory + ThirdCountRel, ThirdCap),
            Ds3ItemList.Storage => (Storage, CommonCap),
            _ => throw new ArgumentOutOfRangeException(nameof(list)),
        };
        int b = countField + 4;
        for (int p = 0; p < cap; p++)
        {
            int off = b + p * EntrySize;
            var e = new Ds3InventoryEntry(U32(Data, off), U32(Data, off + 4), U32(Data, off + 8), U32(Data, off + 12), off, p, list);
            if (e.IsEmpty || e.Handle == 0xB0FFFFFF) continue;
            yield return e;
        }
    }

    Dictionary<uint, uint>? _gaitems;

    /// <summary>Item id stored in the gaitem table for a weapon/armor handle, or null when the handle is not there.</summary>
    public uint? GaitemItemId(uint handle)
    {
        if (_gaitems == null)
        {
            var map = new Dictionary<uint, uint>();
            int o = GaitemStart;
            for (int k = 0; k < GaitemCount; k++)
            {
                uint h = U32(Data, o);
                uint type = h & 0xF0000000;
                bool large = h != 0 && (type == 0x80000000 || type == 0x90000000);
                if (large) map[h] = U32(Data, o + 4);
                o += large ? GaitemLarge : GaitemSmall;
            }
            _gaitems = map;
        }
        return _gaitems.TryGetValue(handle, out var id) ? id : null;
    }
}

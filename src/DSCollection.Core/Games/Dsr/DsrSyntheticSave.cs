using System.Buffers.Binary;
using System.Text;
using L = DSCollection.Core.Games.Dsr.DsrSaveLayout;

namespace DSCollection.Core.Games.Dsr;

/// <summary>One character for <see cref="DsrSyntheticSave.Build"/>.</summary>
/// <param name="Stats">Eight attributes in <see cref="DsrSaveReader.StatNames"/> order.</param>
/// <param name="Items">Inventory records as stored: record type (0x00000000 weapon, 0x10000000 armor, 0x20000000 ring,
/// 0x40000000 goods), stored id (upgrade baked in), quantity. A Fists record is always written first.</param>
/// <param name="Equip">Stored ids for LH1, RH1, LH2, RH2, head, chest, hands, legs, ring 1, ring 2 (-1 = empty).
/// Each must also be in <paramref name="Items"/> (or be Fists / naked armor) so the index array can point at it.</param>
/// <param name="Shift">Moves the whole character block (name..NG+) by this many bytes, to exercise the anchor search.</param>
/// <param name="WorldShift">Moves the deaths/event-flag block (and DSRSave's pattern1 before it) away from sl2-analyzer's
/// constant, as it moves on real saves (-0x9C on the real third-party save).</param>
/// <param name="KeyItems">Goods records written at inventory indices 0.. (the key-item block before Fists at index 64).</param>
public sealed record DsrSyntheticCharacter(
    string Name,
    int[] Stats,
    int SoulLevel,
    int Souls,
    int Humanity,
    int ClassId,
    int NewGamePlus,
    int Deaths,
    int PlayTimeSeconds,
    (uint Type, int Id, int Quantity)[] Items,
    int[] Equip,
    int[] SetFlags,
    int Shift = 0,
    int WorldShift = 0,
    int[]? KeyItems = null);

/// <summary>
/// Builds an encrypted, DSR-shaped .sl2 IN MEMORY for tests: BND4 with 11 entries at 0x2C0 + i*0x60030, each
/// MD5(IV+ciphertext) + IV + AES-128-CBC(length + 0x60000 bytes + padding) under the DSR key, with fields written at
/// <see cref="DsrSaveLayout"/>'s offsets. It proves the container/crypto path and that the reader parses what the layout
/// says; it cannot prove the layout matches the real game (both sides use the same offsets). Never writes to disk.
/// </summary>
public static class DsrSyntheticSave
{
    public static byte[] Build(IReadOnlyDictionary<int, DsrSyntheticCharacter> slots)
    {
        var entries = new byte[L.EntryCount][];
        var menu = new byte[L.P + L.ExpectedDataLength];
        for (int i = 0; i < L.SlotCount; i++)
        {
            var data = new byte[L.P + L.ExpectedDataLength];
            if (slots.TryGetValue(i + 1, out var ch))
            {
                WriteCharacter(data, ch);
                menu[L.MenuOccupancy + i] = 1;
                int rec = L.MenuRecordBase + L.MenuRecordStride * i;
                WriteName(menu, rec + L.MenuName, ch.Name);
                W32(menu, rec + L.MenuSoulLevel, ch.SoulLevel);
                W32(menu, rec + L.MenuPlayTime, ch.PlayTimeSeconds);
            }
            entries[i] = DsrSaveCrypto.EncryptEntry(data.AsSpan(L.P));
        }
        entries[L.MenuEntryIndex] = DsrSaveCrypto.EncryptEntry(menu.AsSpan(L.P));
        return WriteBnd4(entries);
    }

    static void WriteCharacter(byte[] c, DsrSyntheticCharacter ch)
    {
        int s = ch.Shift;
        int[] statOffsets = [L.Vitality, L.Attunement, L.Endurance, L.Strength, L.Dexterity, L.Resistance, L.Intelligence, L.Faith];
        for (int k = 0; k < 8; k++) W32(c, statOffsets[k] + s, ch.Stats[k]);
        W32(c, L.Humanity + s, ch.Humanity);
        W32(c, L.SoulLevel + s, ch.SoulLevel);
        W32(c, L.Souls + s, ch.Souls);
        W32(c, L.SoulsEarned + s, ch.Souls);
        WriteName(c, L.Name + s, ch.Name);
        WriteName(c, L.NameCopy + s, ch.Name);
        c[L.Gender + s] = 1;
        c[L.Class + s] = (byte)ch.ClassId;
        L.AnchorPattern.CopyTo(c.AsSpan(L.Anchor + s));
        c[L.NewGamePlus + s] = (byte)ch.NewGamePlus;

        // Inventory: fixed array at +0x360; key items from index 0, Fists at index 64, then the normal items.
        for (int i = 0; i < L.InventoryCapacity; i++)
        {
            W32(c, L.InventoryBase + i * L.RecordSize + L.RecType, -1);
            W32(c, L.InventoryBase + i * L.RecordSize + L.RecId, -1);
        }
        var keys = ch.KeyItems ?? [];
        for (int i = 0; i < keys.Length; i++)
        {
            int o = L.InventoryBase + i * L.RecordSize;
            W32(c, o + L.RecType, (int)L.TypeGoods); W32(c, o + L.RecId, keys[i]); W32(c, o + L.RecQuantity, 1); W32(c, o + L.RecExists, 1);
        }
        int first = L.InventoryBase + L.FistsIndex * L.RecordSize;
        W32(c, first - 4, 0); // last u32 of record 63, part of the Fists anchor pattern the fallback scan uses
        var records = new List<(uint Type, int Id, int Qty)> { (L.TypeWeapon, L.FistsId, 1) };
        records.AddRange(ch.Items);
        var indexOf = new Dictionary<(uint, int), int>();
        for (int i = 0; i < records.Count; i++)
        {
            int o = first + i * L.RecordSize;
            var (t, id, q) = records[i];
            W32(c, o + L.RecType, (int)t);
            W32(c, o + L.RecId, id);
            W32(c, o + L.RecQuantity, q);
            W32(c, o + L.RecOrder, 0x40 + i);
            W32(c, o + L.RecExists, 1);
            W32(c, o + L.RecDurability, t is L.TypeWeapon or L.TypeArmor ? 100 : 0);
            indexOf.TryAdd((t, id), (o - L.InventoryBase) / L.RecordSize);
        }

        int[] equipAt = [L.EquipLeft1, L.EquipRight1, L.EquipLeft2, L.EquipRight2, L.EquipHead, L.EquipChest, L.EquipHands, L.EquipLegs, L.EquipRing1, L.EquipRing2];
        uint[] equipType = [L.TypeWeapon, L.TypeWeapon, L.TypeWeapon, L.TypeWeapon, L.TypeArmor, L.TypeArmor, L.TypeArmor, L.TypeArmor, L.TypeRing, L.TypeRing];
        for (int k = 0; k < equipAt.Length; k++)
        {
            int id = ch.Equip[k];
            W32(c, equipAt[k], id);
            W32(c, equipAt[k] - L.EquipIndexToIds, id != -1 && indexOf.TryGetValue((equipType[k], id), out int idx) ? idx : -1);
        }

        int deaths = L.Sl2AnalyzerDeaths + ch.WorldShift;
        int p1 = deaths - L.Pattern1ToDeaths;
        L.Pattern1.CopyTo(c.AsSpan(p1));
        c[p1 + L.Pattern1ToNgPlus] = (byte)ch.NewGamePlus; // DSRSave's NG+ spot, kept equal to alfizari's
        W32(c, deaths, ch.Deaths);
        W32(c, deaths + L.DeathsSentinelDelta, -1);
        W32(c, deaths + 8, 1_500_000);
        W32(c, deaths + L.DeathsMarkerDelta, (int)L.DeathsMarker);
        foreach (int flag in ch.SetFlags)
        {
            var (at, mask) = DsrEventFlags.Locate(flag, deaths + L.DeathsToEventFlags);
            c[at] |= mask;
        }
    }

    /// <summary>BND4 header exactly as pawREP's fixed geometry implies (data at 0x2C0), shaped like the DS3 PC save header
    /// (Unicode names, Names1 format, 0x20-byte file headers) with the all-zero version sl2-analyzer expects for DSR.</summary>
    static byte[] WriteBnd4(byte[][] entries)
    {
        var raw = new byte[L.FirstEntryDataOffset + entries.Sum(e => e.Length)];
        Encoding.ASCII.GetBytes("BND4").CopyTo(raw, 0);
        raw[0x0A] = 1;                           // !BitBigEndian
        W32(raw, 0x0C, entries.Length);
        W64(raw, 0x10, 0x40);
        // 0x18: version, 8 zero bytes for DSR
        W64(raw, 0x20, 0x20);                    // file header size
        W64(raw, 0x28, L.FirstEntryDataOffset);  // headers end
        raw[0x30] = 1;                           // Unicode
        raw[0x31] = 0x20;                        // Names1 (bit-reversed on disk)
        int nameAt = 0x40 + entries.Length * 0x20, dataAt = L.FirstEntryDataOffset;
        for (int i = 0; i < entries.Length; i++)
        {
            int h = 0x40 + i * 0x20;
            raw[h] = 0x50;
            W32(raw, h + 4, -1);
            W64(raw, h + 8, entries[i].Length);
            W32(raw, h + 16, dataAt);
            W32(raw, h + 20, nameAt);
            byte[] name = Encoding.Unicode.GetBytes(L.EntryName(i) + "\0");
            name.CopyTo(raw, nameAt);
            nameAt += name.Length;
            entries[i].CopyTo(raw, dataAt);
            dataAt += entries[i].Length;
        }
        if (nameAt > L.FirstEntryDataOffset) throw new InvalidOperationException("names overflow the header");
        return raw;
    }

    static void WriteName(byte[] b, int at, string name)
    {
        if (name.Length > L.NameMaxChars) throw new ArgumentException($"DSR names are at most {L.NameMaxChars} characters");
        Encoding.Unicode.GetBytes(name).CopyTo(b, at);
    }

    static void W32(byte[] b, int at, int v) => BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(at), v);
    static void W64(byte[] b, int at, long v) => BinaryPrimitives.WriteInt64LittleEndian(b.AsSpan(at), v);
}

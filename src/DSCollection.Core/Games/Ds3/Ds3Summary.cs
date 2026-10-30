using System.Buffers.Binary;
using System.Text;

namespace DSCollection.Core.Games.Ds3;

/// <summary>
/// USER_DATA010, the load-screen character directory (offsets include the 4-byte length prefix).
///   0x0FE8  i32   index of the slot the game last loaded, -1 for none (single source: er-save-manager)
///   0x1098  10 x u8  slot in use (1) / free (0). A slot deleted on the load screen keeps its USER_DATA00N bytes but
///                    shows 0 here, so this flag, not the slot data, decides occupancy.
///   0x10A2 + 0x22A * slot: per-slot summary entry
///     +0x000  UTF-16LE name, 16 chars + terminator
///     +0x022  u32 soul level       +0x026 u32 play time, whole seconds   +0x02A u32 soul memory
///     +0x03A  FACE block copy      +0x1AA 22 x u32 equip item ids (copy of the slot's block)
///     +0x21E  u8 body type         +0x21F u8 starting class (0 Knight ... 9 Deprived)
/// Name, level, play time and soul memory were cross-checked against the slots of both of Michael's saves.
/// </summary>
public sealed class Ds3Summary
{
    public const int LastSlotField = 0x0FE8;
    public const int InUseField = 0x1098;
    public const int EntryBase = 0x10A2;
    public const int EntryStride = 0x22A;
    public const int EntName = 0x00, EntLevel = 0x22, EntPlayTimeSeconds = 0x26, EntSoulMemory = 0x2A;
    public const int EntBodyType = 0x21E, EntClass = 0x21F;
    /// <summary>22 x u32 equipped item ids, a copy of the slot's id block (verified: equal in all 6 of Michael's slots).</summary>
    public const int EntEquipIds = 0x1AA;
    /// <summary>22 x u32 typed equip ids: handle type nibble | (id &amp; 0x7FFFFF), 0 when empty (er-save-manager
    /// character_ops.py DIR_TYPED_IDS_OFFSET; the formula reproduces the stored values in all 6 of Michael's slots).</summary>
    public const int EntTypedEquipIds = 0x152;

    public static readonly IReadOnlyList<string> ClassNames =
        ["Knight", "Mercenary", "Warrior", "Herald", "Thief", "Assassin", "Sorcerer", "Pyromancer", "Cleric", "Deprived"];

    readonly byte[] _d;

    public Ds3Summary(byte[] data)
    {
        if (data.Length < EntryBase + EntryStride * Ds3SaveFile.SlotCount)
            throw new InvalidDataException($"USER_DATA010 is {data.Length} bytes; too short for the slot directory");
        _d = data;
    }

    public bool InUse(int slot) => _d[InUseField + slot] != 0;

    public int LastLoadedSlot => BinaryPrimitives.ReadInt32LittleEndian(_d.AsSpan(LastSlotField));

    int Ent(int slot) => EntryBase + EntryStride * slot;

    public string Name(int slot)
    {
        string s = Encoding.Unicode.GetString(_d, Ent(slot) + EntName, 32);
        int nul = s.IndexOf('\0');
        return nul >= 0 ? s[..nul] : s;
    }

    public int Level(int slot) => (int)Ds3SlotLayout.U32(_d, Ent(slot) + EntLevel);
    public int PlayTimeSeconds(int slot) => (int)Ds3SlotLayout.U32(_d, Ent(slot) + EntPlayTimeSeconds);
    public long SoulMemory(int slot) => Ds3SlotLayout.U32(_d, Ent(slot) + EntSoulMemory);
    public int StartingClass(int slot) => _d[Ent(slot) + EntClass];
    public int BodyType(int slot) => _d[Ent(slot) + EntBodyType];
}

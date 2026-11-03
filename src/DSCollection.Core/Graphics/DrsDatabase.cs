using System.Text;

namespace DSCollection.Core.Graphics;

/// <summary>One dword setting record in the driver database. <paramref name="Flags"/>: 0x1000 the driver's own value,
/// 0x1002 user-set (NVIDIA App, Profile Inspector, NVAPI SetSetting).</summary>
public sealed record DrsRecord(int Offset, string Profile, uint Id, uint Flags, uint Value)
{
    public bool UserSet => (Flags & 0x2) != 0;
}

/// <summary>
/// Read-only reader for the driver's settings database (C:\ProgramData\NVIDIA Corporation\Drs\nvdrsdb0.bin or 1,
/// nvdrssel.bin picks which). NVAPI hides some settings from EnumSettings and GetSetting (Smooth Motion's 0x5F543 on
/// driver 617), but they are plain records in the file. Layout, as read from driver 617.42: a profile is a header
/// <c>53 00 | u16 | u32 | u32 record count | u32 name offset</c> followed by its records, each
/// <c>u16 tag (0xA4 dword, 0xA5 string) | u16 size | id | flags | value...</c>, then the profile name in UTF-16.
/// Never writes; fails soft (null or nothing found) on any other layout.
/// </summary>
public static class DrsDatabase
{
    public const string DefaultFolder = @"C:\ProgramData\NVIDIA Corporation\Drs";
    const ushort ProfileTag = 0x53, DwordTag = 0xA4;
    const int HeaderSize = 16, MaxRecords = 4096, MaxProfileBytes = 0x10000;

    /// <summary>The database file the driver reads now (nvdrssel.bin holds 0 or 1).</summary>
    public static string CurrentFile(string? folder = null)
    {
        folder ??= DefaultFolder;
        int sel = 0;
        try { sel = Read(Path.Combine(folder, "nvdrssel.bin")) is [1, ..] ? 1 : 0; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return Path.Combine(folder, $"nvdrsdb{sel}.bin");
    }

    /// <summary>The current database's bytes, or null when there is none or it can't be read.</summary>
    public static byte[]? ReadCurrent(string? folder = null)
    {
        try { return Read(CurrentFile(folder)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    // The driver may be writing the other file at the same time; share everything so neither side waits.
    static byte[] Read(string path)
    {
        using var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var m = new MemoryStream();
        f.CopyTo(m);
        return m.ToArray();
    }

    /// <summary>Every dword record for <paramref name="id"/>, with the name of the profile that holds it ("?" when the
    /// header is not where this layout puts it).</summary>
    public static IEnumerable<DrsRecord> Records(byte[] db, uint id)
    {
        for (int at = 0; at + 16 <= db.Length; at += 4)
            if (U16(db, at) == DwordTag && U16(db, at + 2) == 16 && U32(db, at + 4) == id)
                yield return new DrsRecord(at, ProfileOf(db, at) ?? "?", id, U32(db, at + 8), U32(db, at + 12));
    }

    /// <summary>The record for <paramref name="id"/> in <paramref name="profile"/> (a user-set one first), or null.</summary>
    public static DrsRecord? Find(byte[] db, string profile, uint id) =>
        Records(db, id).Where(r => r.Profile == profile).OrderByDescending(r => r.UserSet).FirstOrDefault();

    /// <summary>The name of the profile whose record list holds the record at <paramref name="record"/>: the nearest
    /// header before it whose records, walked by their sizes, land on it.</summary>
    static string? ProfileOf(byte[] db, int record)
    {
        for (int h = record - HeaderSize; h >= 0 && h > record - MaxProfileBytes; h -= 4)
        {
            if (U16(db, h) != ProfileTag) continue;
            uint count = U32(db, h + 8);
            if (count is 0 or > MaxRecords) continue;
            int r = h + HeaderSize;
            bool hit = false;
            for (uint i = 0; i < count && r + 4 <= db.Length && r <= record; i++)
            {
                if ((U16(db, r) & 0xFFF0) != 0xA0) break;
                if (r == record) { hit = true; break; }
                int size = U16(db, r + 2);
                if (size < 16 || size % 4 != 0) break;
                r += size;
            }
            if (hit) return U32(db, h + 12) is var name && name < db.Length ? Utf16(db, (int)name) : null;
        }
        return null;
    }

    static string? Utf16(byte[] db, int at)
    {
        if (at <= 0 || at >= db.Length) return null;
        int end = at;
        while (end + 1 < db.Length && (db[end] | db[end + 1]) != 0 && end - at < 512) end += 2;
        string s = Encoding.Unicode.GetString(db, at, end - at);
        return s.Length == 0 || s.Any(char.IsControl) ? null : s;
    }

    static ushort U16(byte[] db, int at) => BitConverter.ToUInt16(db, at);
    static uint U32(byte[] db, int at) => BitConverter.ToUInt32(db, at);
}

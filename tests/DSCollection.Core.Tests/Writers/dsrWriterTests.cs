using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using DSCollection.Core.Games.Dsr;
using DSCollection.Core.Migration;
using DSCollection.Core.Model;
using Xunit.Abstractions;

namespace DSCollection.Core.Tests.Writers;

// Adversarial harness for DsrSaveWriter (docs/research/write-dsr.md).
//
// Inputs: COPIES of every DSR save in data/saves (Michael's DRAKS0005.sl2; gitignored) plus any DSR save in the directory
// named by DSRW_EXTRA (e.g. DSRSave's public sample), copied into a temp directory. Every test SKIPS when data/saves has no
// DSR save. Every in-use slot of every input is exercised. data/saves is hashed before and after: it must not change.
//
// Every output is checked three ways:
//  - DsrIndep (below): an independent decoder written from docs/research/save-dsr.md and write-dsr.md. Own BND4 header walk,
//    own AES-128-CBC + MD5, own field offsets. It does not call DsrSaveFile, DsrSaveContainer, DsrSaveLayout or the writer;
//  - a byte-diff whitelist: a plaintext byte may only differ inside the fields the plan touches; every other entry must be
//    raw-identical; the IV, offset and size of every entry are kept;
//  - DsrRef: what Piroshkiv/DSRSave's web editor (@ 69f926a, Apache-2.0; Character.ts, Inventory.ts, constants.ts) would
//    write for the same edit, in this repo's frame (its offsets are 0x10 higher). The two must agree byte for byte outside
//    a short, documented list of deliberate differences (DsrRef.Divergence);
//  - DsrSaveReader re-reads the output and must agree with the plan.
//
// Iterations: DSRW_SCALAR (random name/stats/souls plans per slot, default 40), DSRW_INV (random inventory+equip plans per
// slot, default 24), DSRW_CHAIN (chained random writes per slot, default 10); DSRW_SEED sets the seed; DSRW_KEEP=1 keeps the
// temp directory.

public sealed class DsrSavesFactAttribute : FactAttribute
{
    public DsrSavesFactAttribute()
    {
        if (DsrW.SavesDir == null || DsrW.SaveFiles.Count == 0) Skip = "no DSR save in data/saves (Michael's DRAKS0005.sl2 is gitignored)";
    }
}

static class DsrW
{
    public static string? RepoRoot { get; } = FindRepoRoot();
    public static string? SavesDir { get; } = RepoRoot is { } r && Directory.Exists(Path.Combine(r, "data", "saves")) ? Path.Combine(r, "data", "saves") : null;

    /// <summary>Every .sl2 in data/saves (and DSRW_EXTRA) that is a DSR save by size and by decrypting with the DSR key.</summary>
    public static IReadOnlyList<string> SaveFiles { get; } = FindSaves();

    static List<string> FindSaves()
    {
        var dirs = new List<string>();
        if (SavesDir != null) dirs.Add(SavesDir);
        if (Environment.GetEnvironmentVariable("DSRW_EXTRA") is { Length: > 0 } extra && Directory.Exists(extra)) dirs.Add(extra);
        var list = new List<string>();
        foreach (var d in dirs)
            foreach (var f in Directory.GetFiles(d, "*.sl2").OrderBy(x => x, StringComparer.Ordinal))
                if (new FileInfo(f).Length == 0x4204D0 && DsrIndep.TryOpen(File.ReadAllBytes(f)) != null) list.Add(f);
        return list;
    }

    static string? FindRepoRoot()
    {
        foreach (var start in new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory() })
            for (var d = new DirectoryInfo(start); d != null; d = d.Parent)
                if (File.Exists(Path.Combine(d.FullName, "DSCollection.slnx"))) return d.FullName;
        return null;
    }

    public static int Env(string name, int dflt) => int.TryParse(Environment.GetEnvironmentVariable(name), out int v) && v >= 0 ? v : dflt;
}

/// <summary>Copies the DSR saves into a temp directory; checks at the end that data/saves is unchanged.</summary>
public sealed class DsrWriterFixture : IDisposable
{
    public string Work { get; }
    public List<(string Label, string Path)> Inputs { get; } = [];
    readonly Dictionary<string, string> _sha = [];
    public DsrItemNames Names { get; } = new();
    internal DsrPool Pool { get; }

    public DsrWriterFixture()
    {
        Work = Path.Combine(Path.GetTempPath(), $"dsc-dsrw-{Environment.ProcessId}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path.Combine(Work, "in"));
        Pool = new DsrPool(Names);
        foreach (var src in DsrW.SaveFiles)
        {
            _sha[src] = Sha(src);
            string label = Path.GetFileName(Path.GetDirectoryName(src)!) + "-" + Path.GetFileName(src);
            string dst = Path.Combine(Work, "in", label);
            File.Copy(src, dst);
            File.SetAttributes(dst, FileAttributes.ReadOnly);
            Inputs.Add((label, dst));
        }
    }

    public static string Sha(string p) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(p)));

    public void Dispose()
    {
        foreach (var (src, sha) in _sha) Assert.Equal(sha, Sha(src));
        if (Environment.GetEnvironmentVariable("DSRW_KEEP") != "1")
            try
            {
                foreach (var f in Directory.GetFiles(Work, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
                Directory.Delete(Work, true);
            }
            catch (IOException) { }
    }
}

// ============================================================================================ independent decoder

/// <summary>One decrypted entry and where it sits in the file.</summary>
sealed record IndepEntry(string Name, int Offset, int Size, byte[] Iv, bool Md5Ok, byte[] Plain);

/// <summary>
/// Independent DSR container + field decoder, written from docs/research/save-dsr.md and write-dsr.md (offsets in the frame
/// "decrypted entry including its 4-byte length prefix"). BND4: u32 count at 0x0C, 0x20-byte entry headers from 0x40
/// (+0x08 i64 size, +0x10 i32 data offset, +0x14 i32 UTF-16 name offset). Entry: MD5(IV + ciphertext) + IV + AES-128-CBC.
/// </summary>
static class DsrIndep
{
    static readonly byte[] Key = Convert.FromHexString("0123456789ABCDEFFEDCBA9876543210");

    public static List<IndepEntry>? TryOpen(byte[] raw)
    {
        try { return Open(raw); } catch (Exception) { return null; }
    }

    public static List<IndepEntry> Open(byte[] raw)
    {
        if (raw.Length < 0x40 || Encoding.ASCII.GetString(raw, 0, 4) != "BND4") throw new InvalidDataException("not BND4");
        int n = BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(0x0C));
        var list = new List<IndepEntry>();
        using var aes = Aes.Create();
        aes.Key = Key;
        for (int i = 0; i < n; i++)
        {
            int h = 0x40 + 0x20 * i;
            int size = (int)BinaryPrimitives.ReadInt64LittleEndian(raw.AsSpan(h + 8));
            int off = BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(h + 0x10));
            int no = BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(h + 0x14));
            var sb = new StringBuilder();
            for (int p = no; ; p += 2) { char c = (char)BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(p)); if (c == 0) break; sb.Append(c); }
            var enc = raw.AsSpan(off, size);
            byte[] iv = enc.Slice(16, 16).ToArray();
            bool md5 = MD5.HashData(enc[16..]).AsSpan().SequenceEqual(enc[..16]);
            byte[] plain = aes.DecryptCbc(enc[32..], iv, PaddingMode.None);
            list.Add(new IndepEntry(sb.ToString(), off, size, iv, md5, plain));
        }
        if (list.Count != 11 || list[0].Name != "USER_DATA000") throw new InvalidDataException("not a DSR save");
        if (BinaryPrimitives.ReadInt32LittleEndian(list[0].Plain) != 0x60000) throw new InvalidDataException("not the DSR key");
        return list;
    }

    /// <summary>Encrypts a plaintext with a given IV the way the doc describes (for crafting bad inputs).</summary>
    public static byte[] Encrypt(byte[] plain, byte[] iv)
    {
        using var aes = Aes.Create();
        aes.Key = Key;
        var ct = aes.EncryptCbc(plain, iv, PaddingMode.None);
        var o = new byte[32 + ct.Length];
        iv.CopyTo(o, 16); ct.CopyTo(o, 32);
        MD5.HashData(o.AsSpan(16)).CopyTo(o, 0);
        return o;
    }

    // ---- character entry fields (write-dsr.md / save-dsr.md) ----
    public const int Name = 0xF8, NameCopy = 0x17C, SoulLevel = 0xE0, Souls = 0xE4, Earned = 0xE8, Class = 0x11E, WeaponLevel = 0x169;
    public const int Stamp = 0x1A0, Version = 0x1A8, EquipIdx = 0x298, EquipId = 0x304, NonKey = 0x354, KeyCnt = 0x358, Cap = 0x35C;
    public const int Inv = 0x360, Rec = 28, Cap2048 = 2048, HighWater = 0xE360, Attune = 0xE364, QuickCopy = 0xE3C8;
    public const int HpCur = 0x64, HpMax = 0x68, HpBase = 0x6C, StCur = 0x80, StMax = 0x84, StBase = 0x88;
    public static readonly int[] Stats = [0x90, 0x98, 0xA0, 0xA8, 0xB0, 0xD8, 0xB8, 0xC0]; // VIT ATN END STR DEX RES INT FTH

    /// <summary>The byte holding event flag 719 (bonfire "Attune Magic", bit 0x01), found without the product's code: the
    /// struct [deaths][FFFFFFFF][u32][2048] in +0x1E000..+0x21000, region = deaths + 0x11, flag 719 = u32 at region + 88,
    /// mask 0x80000000 >> 15 = byte +2, bit 0x01. -1 when the struct is not found.</summary>
    public static int AttuneFlagByte(byte[] c)
    {
        for (int i = 0x1E000; i + 16 < Math.Min(c.Length, 0x21000); i++)
            if (U32(c, i) == 0xFFFFFFFF && U32(c, i + 8) == 2048 && i >= 4) return i - 4 + 0x11 + 88 + 2;
        return -1;
    }
    // stats-dsr.md class table (2 wikis): (start SL, start sum of the 8 attributes).
    public static readonly (int Sl, int Sum)[] ClassStart = [(4, 86), (5, 86), (3, 86), (5, 86), (4, 86), (4, 86), (3, 82), (1, 84), (2, 84), (6, 88)];
    // ---- menu entry USER_DATA010 ----
    public const int Occupancy = 0xB4, MenuRec = 0xC4, MenuStride = 400, MenuSl = 36, MenuPlay = 40, MenuEarned = 44, LastSlot = 0x49;

    public static uint U32(byte[] b, int o) => BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(o));
    public static int I32(byte[] b, int o) => BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan(o));

    public static string Str(byte[] b, int o, int maxUnits = 14)
    {
        var sb = new StringBuilder();
        for (int i = 0; i < maxUnits; i++) { char c = (char)BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(o + 2 * i)); if (c == 0) break; sb.Append(c); }
        return sb.ToString();
    }

    public readonly record struct R(uint Type, uint Id, uint Qty, uint Order, uint Exists, uint Dur, uint Last)
    {
        public bool Used => Exists != 0;
        public int Nib => (int)(Type >> 28);
        public bool Fists => Used && Type == 0 && Id == 900000;
        public bool Naked => Used && Type == 0x10000000 && Id is 900000 or 901000 or 902000 or 903000;
    }

    public static R Record(byte[] c, int i)
    {
        int o = Inv + i * Rec;
        return new R(U32(c, o), U32(c, o + 4), U32(c, o + 8), U32(c, o + 12), U32(c, o + 16), U32(c, o + 20), U32(c, o + 24));
    }

    public static int[] Idx(byte[] c) => Enumerable.Range(0, 20).Select(k => I32(c, EquipIdx + 4 * k)).ToArray();
    public static int[] Ids(byte[] c) => Enumerable.Range(0, 20).Select(k => I32(c, EquipId + 4 * k)).ToArray();

    /// <summary>Structural rules of the inventory (write-dsr.md "the inventory must validate"). Returns the broken rules.</summary>
    public static List<string> InventoryRules(byte[] c, ISet<uint> keyGoods)
    {
        var bad = new List<string>();
        int key = 0, other = 0, max = -1;
        for (int i = 0; i < Cap2048; i++)
        {
            var r = Record(c, i);
            if (!r.Used) continue;
            max = i;
            if (i < 64) key++; else other++;
            if (r.Nib is not (0 or 1 or 2 or 4) || (r.Type & 0x0FFFFFFF) != 0) bad.Add($"record {i} type {r.Type:X}");
            if ((r.Order & 0xFFF) != i) bad.Add($"record {i} order {r.Order:X}");
            bool isKey = r.Nib == 4 && keyGoods.Contains(r.Id);
            if (i < 64 && !isKey) bad.Add($"record {i} in the key area is not a key item ({r.Nib}:{r.Id})");
            if (i >= 64 && isKey) bad.Add($"key item {r.Id} at record {i}");
        }
        if (U32(c, NonKey) != other || U32(c, KeyCnt) != key) bad.Add($"counters {U32(c, NonKey)}/{U32(c, KeyCnt)} vs {other}/{key}");
        if (U32(c, Cap) != 2048) bad.Add("capacity field");
        if (U32(c, HighWater) < max) bad.Add($"high-water {U32(c, HighWater)} < {max}");
        var idx = Idx(c); var ids = Ids(c);
        for (int k = 0; k < 20; k++)
        {
            if (k == 12) continue; // hair part
            if (idx[k] < 0)
            {
                if (ids[k] != -1) bad.Add($"equip {k}: no index, id {ids[k]}");
                if (k is < 4 or (>= 8 and <= 11)) bad.Add($"equip {k} empty (hands/armour need a placeholder)");
                continue;
            }
            var r = Record(c, idx[k]);
            if (!r.Used || r.Id != (uint)ids[k]) bad.Add($"equip {k}: record {idx[k]} does not hold {ids[k]}");
            if (k < 4 && r.Type != 0) bad.Add($"hand {k} holds type {r.Type:X}");
            if (k is >= 8 and <= 11 && (r.Type != 0x10000000 || r.Id % 10000 / 1000 != k - 8)) bad.Add($"armour slot {k} holds {r.Nib}:{r.Id}");
            if (k is 13 or 14 && r.Type != 0x20000000) bad.Add($"ring slot {k} holds {r.Nib}:{r.Id}");
        }
        var hands = new[] { 0, 1, 2, 3 }.Select(k => idx[k]).ToList();
        if (hands.Distinct().Count() != 4) bad.Add("two hands share a record");
        for (int q = 0; q < 5; q++) if (I32(c, QuickCopy + 4 * q) != idx[15 + q]) bad.Add($"quick copy {q}");
        int sel = I32(c, QuickCopy + 20);
        if (sel != -1 && !Enumerable.Range(15, 5).Any(k => idx[k] == sel)) bad.Add($"selected quick item {sel}");
        return bad;
    }

    /// <summary>The held items (placeholders excluded) as (type nibble, stored id, quantity) signatures.</summary>
    public static List<string> Held(byte[] c)
    {
        var l = new List<string>();
        for (int i = 0; i < Cap2048; i++)
        {
            var r = Record(c, i);
            if (!r.Used || r.Fists || r.Naked) continue;
            l.Add($"{r.Nib}:{r.Id}:{r.Qty}");
        }
        l.Sort(StringComparer.Ordinal);
        return l;
    }

    public static int ExpectedSl(byte[] c, int[] stats) { var s = ClassStart[c[Class]]; return s.Sl + stats.Sum() - s.Sum; }
}

// ============================================================================================ item pool + table

/// <summary>DsrItemTable's data, parsed from the source TEXT (the generated table that this repo checked against DSRSave
/// items.json; not the writer's code) + the DS1R row names, as a pool of items the writer must accept.</summary>
sealed class DsrPool
{
    public sealed record T(int Nib, int Id, int MaxStack, int MaxUp, int Dur, bool Key, bool Inf, bool Spell, bool Ammo);
    public Dictionary<(int, int), T> Table { get; } = [];
    public List<PlannedItem> Weapons { get; } = [];
    public List<PlannedItem> Armor { get; } = [];
    public List<PlannedItem> Rings { get; } = [];
    public List<PlannedItem> Goods { get; } = [];
    public List<PlannedItem> Spells { get; } = [];
    public List<PlannedItem> Ammo { get; } = [];
    public List<PlannedItem> KeyItems { get; } = [];
    public HashSet<uint> KeyGoods { get; } = [];
    public static readonly string[] Inf = ["Normal", "Crystal", "Lightning", "Raw", "Magic", "Enchanted", "Divine", "Occult", "Fire", "Chaos"];

    public DsrPool(DsrItemNames names)
    {
        if (DsrW.RepoRoot == null) return;
        string src = File.ReadAllText(Path.Combine(DsrW.RepoRoot, "src", "DSCollection.Core", "Games", "Dsr", "DsrItemTable.cs"));
        string data = src.Split("const string Data = \"\"\"")[1].Split("\"\"\"")[0];
        foreach (var line in data.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var f = line.Split(' ');
            var t = new T(int.Parse(f[0]), int.Parse(f[1]), int.Parse(f[2]), int.Parse(f[3]), int.Parse(f[4]), f[5].Contains('k'), f[5].Contains('i'), f[5].Contains('s'), f[5].Contains('a'));
            Table[(t.Nib, t.Id)] = t;
            if (t.Key) KeyGoods.Add((uint)t.Id);
        }
        foreach (var t in Table.Values)
        {
            switch (t.Nib)
            {
                case 0 when t.Ammo: if (names.HasRow(ItemCategory.Ammo, t.Id)) Ammo.Add(new(ItemCategory.Ammo, t.Id, 1)); break;
                case 0:
                    if (t.Id == 900000) break;
                    if (names.HasRow(ItemCategory.Weapon, t.Id)) Weapons.Add(new(ItemCategory.Weapon, t.Id, 1));
                    if (t.Inf) for (int p = 1; p <= 9; p++) if (names.HasRow(ItemCategory.Weapon, t.Id + 100 * p)) Weapons.Add(new(ItemCategory.Weapon, t.Id + 100 * p, 1, 0, Inf[p]));
                    break;
                case 1: if (t.Id is < 900000 or > 903000 && names.HasRow(ItemCategory.Armor, t.Id)) Armor.Add(new(ItemCategory.Armor, t.Id, 1)); break;
                case 2: if (names.HasRow(ItemCategory.Ring, t.Id)) Rings.Add(new(ItemCategory.Ring, t.Id, 1)); break;
                case 4 when t.Spell: if (names.HasRow(ItemCategory.Spell, t.Id)) Spells.Add(new(ItemCategory.Spell, t.Id, 1)); break;
                case 4:
                    if (!names.HasRow(ItemCategory.Goods, t.Id)) break;
                    (t.Key ? KeyItems : Goods).Add(new(ItemCategory.Goods, t.Id, 1));
                    break;
            }
        }
    }

    /// <summary>A boss/unique weapon variant row: the base is not infusable and reinforces to +5 or not at all (DSRSave
    /// items.json), so the hundreds digit is not an infusion (row names "Lifehunt Scythe [Whip]"; the cursed Artorias range).</summary>
    public bool Variant(int row) => row is >= 311000 and <= 312799 ||
        row % 1000 / 100 != 0 && row is not (>= 1330000 and <= 1332500) && Family(row) is { Inf: false, MaxUp: <= 5 };

    /// <summary>The table row of a weapon's family: its base (row rounded to 000), else the only table row in that
    /// thousand-block (items.json lists 1412400 and 1508400 without a base row).</summary>
    public T? Family(int row)
    {
        int b = row - row % 1000;
        if (Table.TryGetValue((0, b), out var t)) return t;
        var l = Table.Values.Where(x => x.Nib == 0 && !x.Ammo && x.Id - x.Id % 1000 == b).ToList();
        return l.Count == 1 ? l[0] : null;
    }

    /// <summary>Max upgrade per DSRSave getMaxUpgradeForInfusion; Pyromancy Flame 15, Ascended 5.</summary>
    public int MaxUpgrade(PlannedItem p)
    {
        if (p.Category == ItemCategory.Armor) return Math.Max(0, Table[(1, p.Id - p.Id % 1000)].MaxUp);
        if (p.Category != ItemCategory.Weapon) return 0;
        if (p.Id == 1330000) return 15;
        if (p.Id == 1332000) return 5;
        int path = Variant(p.Id) ? 0 : p.Id % 1000 / 100;
        int m = Math.Max(0, Family(p.Id)!.MaxUp);
        return path switch { 0 => m, 1 or 2 or 3 or 5 or 7 or 9 => Math.Min(5, m), _ => Math.Min(10, m) };
    }

    public int StackCap(PlannedItem p) => p.Category switch
    {
        ItemCategory.Ammo => Math.Max(1, Table[(0, p.Id)].MaxStack),
        ItemCategory.Goods or ItemCategory.Spell => Math.Max(1, Table[(4, p.Id)].MaxStack),
        _ => 1,
    };

    public static int Nibble(ItemCategory c) => c switch { ItemCategory.Weapon or ItemCategory.Ammo => 0, ItemCategory.Armor => 1, ItemCategory.Ring => 2, _ => 4 };

    /// <summary>Stored id, written independently from save-dsr.md / DSRSave upgradeLevel: weapon row + level (Pyromancy
    /// Flames row + 100 x level), armour row + level, everything else the id.</summary>
    public static int Stored(PlannedItem p) => p.Category switch
    {
        ItemCategory.Weapon when p.Id is 1330000 or 1332000 => p.Id + 100 * p.Upgrade,
        ItemCategory.Weapon or ItemCategory.Armor => p.Id + p.Upgrade,
        _ => p.Id,
    };

    public static string Sig(PlannedItem p) => $"{Nibble(p.Category)}:{Stored(p)}:{p.Quantity}";

    /// <summary>A plan item from a held record (independent of the reader).</summary>
    public PlannedItem FromRecord(DsrIndep.R r, DsrItemNames names)
    {
        int id = (int)r.Id;
        switch (r.Nib)
        {
            case 0 when id is >= 2_000_000 and < 2_200_000: return new(ItemCategory.Ammo, id, (int)r.Qty);
            case 0 when id is >= 1330000 and <= 1331500: return new(ItemCategory.Weapon, 1330000, 1, (id - 1330000) / 100);
            case 0 when id is >= 1332000 and <= 1332500: return new(ItemCategory.Weapon, 1332000, 1, (id - 1332000) / 100);
            case 0:
            {
                int row = id - id % 100;
                int path = Variant(row) ? 0 : row % 1000 / 100;
                return new(ItemCategory.Weapon, row, 1, id % 100, path == 0 ? null : Inf[path]);
            }
            case 1: return new(ItemCategory.Armor, id - id % 100, 1, id % 100);
            case 2: return new(ItemCategory.Ring, id, 1);
            default: return new(names.HasRow(ItemCategory.Spell, id) ? ItemCategory.Spell : ItemCategory.Goods, id, (int)r.Qty);
        }
    }
}

// ============================================================================================ DSRSave reference model

/// <summary>
/// What Piroshkiv/DSRSave's web editor (ds1-save-editor/src/apps/ds1/lib @ 69f926a, Apache-2.0) writes for the same edit,
/// with its offsets moved into this repo's frame (DSRSave reads every entry 0x10 bytes late; SaveFileEditor.ts says so).
/// </summary>
static class DsrRef
{
    // constants.ts VIT_TO_HP / END_TO_STAMINA (DSRSave, Apache-2.0).
    public static readonly int[] VitToHp = [0, 400, 415, 433, 451, 471, 490, 511, 531, 552, 573, 594, 616, 638, 659, 682, 698, 719, 742, 767, 793, 821, 849, 878, 908, 938, 970, 1001, 1034, 1066, 1100,
        1123, 1147, 1170, 1193, 1216, 1239, 1261, 1283, 1304, 1325, 1346, 1366, 1386, 1405, 1424, 1442, 1458, 1474, 1489, 1500, 1508, 1517, 1526, 1535, 1544, 1553, 1562, 1571, 1580, 1588,
        1597, 1606, 1615, 1623, 1632, 1641, 1649, 1658, 1666, 1675, 1683, 1692, 1700, 1709, 1717, 1725, 1734, 1742, 1750, 1758, 1767, 1775, 1783, 1791, 1799, 1807, 1814, 1822, 1830, 1837,
        1845, 1852, 1860, 1867, 1874, 1881, 1888, 1894, 1900];
    public static readonly int[] EndToStamina = [0, 80, 81, 82, 83, 84, 86, 87, 88, 90, 91, 93, 95, 97, 98, 100, 102, 104, 106, 108, 110, 112, 115, 117, 119, 121, 124, 126, 129, 131, 133,
        136, 139, 141, 144, 146, 149, 152, 154, 157, 160, .. Enumerable.Repeat(160, 59)];

    /// <summary>Character.name setter: clear 34 bytes at 0x108/0x18C (here 0xF8/0x17C), write the characters.</summary>
    public static void Name(byte[] c, string n)
    {
        foreach (int o in new[] { DsrIndep.Name, DsrIndep.NameCopy })
        {
            Array.Clear(c, o, 34);
            Encoding.Unicode.GetBytes(n[..Math.Min(n.Length, 16)]).CopyTo(c, o);
        }
    }

    /// <summary>setStat (one byte per stat) + level (two bytes) + safe-mode HP (VIT) and stamina (END).</summary>
    public static void Stats(byte[] c, int[] stats, int sl)
    {
        int vit0 = c[DsrIndep.Stats[0]], end0 = c[DsrIndep.Stats[2]];
        for (int i = 0; i < 8; i++) c[DsrIndep.Stats[i]] = (byte)stats[i];
        c[DsrIndep.SoulLevel] = (byte)sl; c[DsrIndep.SoulLevel + 1] = (byte)(sl >> 8);
        if (stats[0] != vit0)
        {
            int hp = VitToHp[stats[0]];
            BinaryPrimitives.WriteUInt16LittleEndian(c.AsSpan(DsrIndep.HpBase), (ushort)hp);
            BinaryPrimitives.WriteUInt16LittleEndian(c.AsSpan(DsrIndep.HpMax), (ushort)hp);
            c[DsrIndep.HpCur] = 10; c[DsrIndep.HpCur + 1] = 10;
        }
        if (stats[2] != end0) c[DsrIndep.StBase] = (byte)EndToStamina[stats[2]];
    }

    public static void Souls(byte[] c, uint souls) => BinaryPrimitives.WriteUInt32LittleEndian(c.AsSpan(DsrIndep.Souls), souls);

    /// <summary>Inventory.addItem for an item not yet held (Key collection in 0-63, else 64+; first empty record; order = index;
    /// durability, Crystal a tenth; updateItemsNumber; then calibrateWeaponLevel(false)). Returns the record index.</summary>
    public static int AddItem(byte[] c, PlannedItem p, DsrPool pool)
    {
        int nib = DsrPool.Nibble(p.Category);
        bool key = nib == 4 && pool.KeyGoods.Contains((uint)p.Id);
        int lo = key ? 0 : 64, hi = key ? 64 : 2048;
        for (int i = lo; i < hi; i++)
        {
            int o = DsrIndep.Inv + i * DsrIndep.Rec;
            var r = DsrIndep.Record(c, i);
            bool empty = r.Exists == 0 || c.AsSpan(o, 28).ToArray().All(b => b is 0 or 0xFF);
            if (!empty) continue;
            int dur = 0;
            if (p.Category is ItemCategory.Weapon or ItemCategory.Armor)
            {
                // DSRSave looks the item up by its catalogue entry (the row it lists, e.g. 1508400), durability from there
                var t = p.Category == ItemCategory.Armor ? pool.Table[(1, p.Id - p.Id % 1000)] : pool.Table.TryGetValue((0, p.Id), out var own) ? own : pool.Family(p.Id)!;
                dur = t.Dur < 0 ? 0 : t.Dur;
                if (p.Category == ItemCategory.Weapon && p.Infusion == "Crystal") dur /= 10;
            }
            BinaryPrimitives.WriteUInt32LittleEndian(c.AsSpan(o), (uint)nib << 28);
            BinaryPrimitives.WriteInt32LittleEndian(c.AsSpan(o + 4), DsrPool.Stored(p));
            BinaryPrimitives.WriteInt32LittleEndian(c.AsSpan(o + 8), Math.Min(p.Quantity, pool.StackCap(p)));
            BinaryPrimitives.WriteInt32LittleEndian(c.AsSpan(o + 12), i);
            BinaryPrimitives.WriteInt32LittleEndian(c.AsSpan(o + 16), 1);
            BinaryPrimitives.WriteInt32LittleEndian(c.AsSpan(o + 20), dur);
            if (DsrIndep.U32(c, DsrIndep.HighWater) < i) BinaryPrimitives.WriteInt32LittleEndian(c.AsSpan(DsrIndep.HighWater), i);
            return i;
        }
        return -1;
    }

    /// <summary>Inventory.getWeaponLevel over every held weapon; calibrateWeaponLevel(exact: false) only raises.</summary>
    /// With <paramref name="family"/>, a weapon whose base row is not in the catalogue (1412xxx, 1508xxx) is rated by its
    /// family row (the writer's rule) instead of 0 (DSRSave's catalogue miss).
    public static void CalibrateWeaponLevel(byte[] c, DsrPool pool, bool family = false)
    {
        int max = 0;
        for (int i = 0; i < 2048; i++)
        {
            var r = DsrIndep.Record(c, i);
            if (!r.Used || r.Type != 0 || r.Id is >= 2_000_000 and < 2_200_000) continue;
            int id = (int)r.Id, wl;
            if (id is >= 1332000 and <= 1332500) wl = 15;
            else if (id is >= 1330000 and < 1332000) wl = (id - 1330000) / 100;
            else
            {
                bool art = id is >= 311000 and <= 312705;
                int baseId = art ? 311000 : id - id % 100 - (id - id % 100) % 1000;
                var t = pool.Table.TryGetValue((0, baseId), out var bt) ? bt : family ? pool.Family(baseId) : null;
                if (t == null || t.MaxUp <= 0) continue;
                int up = id % 100, inf = art ? 0 : (id - id % 100) % 1000 / 100;
                if (t.MaxUp == 5) wl = 5 + up * 2;
                else
                {
                    int m = inf switch { 0 => t.MaxUp, 1 or 2 or 3 or 5 or 7 or 9 => Math.Min(5, t.MaxUp), 4 or 6 or 8 => Math.Min(10, t.MaxUp), _ => t.MaxUp };
                    wl = m switch { 15 => up, 5 => 10 + up, 10 => 5 + up, _ => up };
                }
            }
            max = Math.Max(max, wl);
        }
        if (max > c[DsrIndep.WeaponLevel]) c[DsrIndep.WeaponLevel] = (byte)max;
    }
}

// ============================================================================================ the tests

public sealed class DsrWriterTests(DsrWriterFixture fx, ITestOutputHelper log) : IClassFixture<DsrWriterFixture>
{
    // The random tests exercise the MakeLastPlayed write path on purpose (AllowUnconfirmedLastPlayed); the launcher's default
    // writer writes it there with a warning (MakeLastPlayedWritesTheTargetWhenTheReadingIsAmbiguous).
    readonly DsrSaveWriter _w = new(fx.Names, new DsrWriterOptions { AllowUnconfirmedLastPlayed = true });
    readonly DsrSaveWriter _wDefault = new(fx.Names);
    readonly DsrSaveReader _reader = new(fx.Names);
    int _n;

    string Out(string tag) => Path.Combine(fx.Work, "out", $"{tag}-{Interlocked.Increment(ref _n):D5}.sl2");

    IEnumerable<(string Label, string Path, int Slot)> Slots()
    {
        foreach (var (label, path) in fx.Inputs)
        {
            var e = DsrIndep.Open(File.ReadAllBytes(path));
            for (int s = 1; s <= 10; s++) if (e[10].Plain[DsrIndep.Occupancy + s - 1] != 0) yield return (label, path, s);
        }
    }

    static Random Rng(string salt) => new(HashCode.Combine(DsrW.Env("DSRW_SEED", 20261029), salt.GetHashCode(StringComparison.Ordinal)) & 0x7FFFFFFF);

    bool InventoryValid(byte[] c) => DsrIndep.InventoryRules(c, fx.Pool.KeyGoods).Count == 0;

    // ------------------------------------------------------------------ (a) no-op and identity

    [DsrSavesFact]
    public void NoOpAndIdentityPlansAreByteIdentical()
    {
        int n = 0;
        foreach (var (label, path, slot) in Slots())
        {
            byte[] raw = File.ReadAllBytes(path);
            var c = DsrIndep.Open(raw)[slot - 1].Plain;
            var o1 = Out("noop");
            var r1 = _w.Write(path, o1, new WritePlan { Game = Game.Dsr, Slot = slot });
            Assert.True(r1.Ok, string.Join(" | ", r1.Problems));
            Assert.Equal(raw, File.ReadAllBytes(o1));
            Assert.Empty(r1.ChangedEntries);

            var (items, loadout) = Identity(c);
            var ch = _reader.ReadSlot(DsrSaveFile.Open(path), slot)!;
            var plan = new WritePlan
            {
                Game = Game.Dsr, Slot = slot, Name = ch.Name, Stats = ch.Stats.Select(s => s.Value).ToList(), SoulLevel = ch.SoulLevel, Souls = ch.Souls,
                Items = items, Equipped = loadout,
            };
            var o2 = Out("ident");
            var r2 = _w.Write(path, o2, plan);
            if (!InventoryValid(c)) { Assert.False(r2.Ok); Assert.False(File.Exists(o2)); continue; }
            Assert.True(r2.Ok, $"{label} slot {slot}: {string.Join(" | ", r2.Problems)}");
            Assert.Equal(raw, File.ReadAllBytes(o2));
            n++;
        }
        log.WriteLine($"{n} identity plans byte-identical");
    }

    /// <summary>The slot's held items in record order and its loadout as indexes into that list (from the independent decode).</summary>
    (List<PlannedItem>, PlannedLoadout) Identity(byte[] c)
    {
        var items = new List<PlannedItem>();
        var planOf = new Dictionary<int, int>();
        for (int i = 0; i < 2048; i++)
        {
            var r = DsrIndep.Record(c, i);
            if (!r.Used || r.Fists || r.Naked) continue;
            planOf[i] = items.Count;
            items.Add(fx.Pool.FromRecord(r, fx.Names));
        }
        var idx = DsrIndep.Idx(c);
        int? P(int k) => idx[k] >= 0 && planOf.TryGetValue(idx[k], out int p) ? p : null;
        return (items, new PlannedLoadout([P(1), P(3)], [P(0), P(2)], P(8), P(9), P(10), P(11), [P(13), P(14)]));
    }

    // ------------------------------------------------------------------ (b) random scalar plans

    [DsrSavesFact]
    public void RandomScalarPlansMatchTheModelAndDsrSave()
    {
        int per = DsrW.Env("DSRW_SCALAR", 40), ok = 0;
        foreach (var (label, path, slot) in Slots())
        {
            var rng = Rng($"scalar-{label}-{slot}");
            byte[] raw = File.ReadAllBytes(path);
            var c0 = DsrIndep.Open(raw)[slot - 1].Plain;
            for (int it = 0; it < per; it++)
            {
                int[] stats = DsrIndep.Stats.Select(o => (int)DsrIndep.U32(c0, o)).ToArray();
                var plan = new WritePlan { Game = Game.Dsr, Slot = slot };
                if (rng.Next(3) > 0) plan = plan with { Name = RandomName(rng) };
                if (rng.Next(3) > 0)
                {
                    int mode = rng.Next(4);
                    for (int i = 0; i < 8; i++)
                        stats[i] = mode switch { 0 => rng.Next(1, 100), 1 => Math.Clamp(stats[i] + rng.Next(-3, 6), 1, 99), 2 => rng.Next(2) == 0 ? 1 : 99, _ => Math.Min(99, stats[i] + (i is 0 or 2 ? 1 : 0)) };
                    int sl = DsrIndep.ExpectedSl(c0, stats);
                    plan = plan with { Stats = stats, SoulLevel = rng.Next(2) == 0 ? sl : null };
                    if (sl < 1) { var bad = _w.Write(path, Out("sl0"), plan); Assert.False(bad.Ok); continue; }
                }
                if (rng.Next(3) > 0) plan = plan with { Souls = rng.Next(5) switch { 0 => 0, 1 => 999_999_999, 2 => DsrIndep.U32(c0, DsrIndep.Souls) + rng.Next(1, 100000), _ => rng.Next(0, 999_999_999) } };
                plan = plan with { MakeLastPlayed = rng.Next(4) == 0 };
                var o = Out("scalar");
                var res = _w.Write(path, o, plan);
                Assert.True(res.Ok, $"{label} slot {slot} plan {Describe(plan)}: {string.Join(" | ", res.Problems)}");
                CheckOutput(raw, File.ReadAllBytes(o), plan, null, label);
                CompareWithDsrSaveScalar(c0, DsrIndep.Open(File.ReadAllBytes(o))[slot - 1].Plain, plan);
                ok++;
            }
        }
        log.WriteLine($"{ok} random scalar plans verified");
    }

    static string RandomName(Random rng)
    {
        const string alpha = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789 -_'.!ÄÖÜßéñ鬼神ΩЖ";
        int len = rng.Next(1, 14);
        var sb = new StringBuilder();
        for (int i = 0; i < len; i++) sb.Append(alpha[rng.Next(alpha.Length)]);
        string s = sb.ToString();
        return s.Trim().Length == 0 ? "X" : s;
    }

    static string Describe(WritePlan p) =>
        $"name={p.Name ?? "-"} stats={(p.Stats == null ? "-" : string.Join(",", p.Stats))} sl={p.SoulLevel?.ToString() ?? "-"} souls={p.Souls?.ToString() ?? "-"} items={p.Items?.Count.ToString() ?? "-"} last={p.MakeLastPlayed}";

    /// <summary>DSRSave's name/stats/souls edits applied to the input must equal the writer's output outside the documented
    /// differences: name tails after the terminator (DSRSave zero-fills 34 bytes, the writer leaves the game's leftovers),
    /// souls earned (+0xE8, raised by the writer as souls_givifier does; DSRSave does not), current HP (DSRSave writes
    /// 0x0A0A and relies on the game clamping it), current/max stamina, max HP when a ring modifier is active, the save stamp.</summary>
    void CompareWithDsrSaveScalar(byte[] c0, byte[] got, WritePlan plan)
    {
        var refc = (byte[])c0.Clone();
        if (plan.Name != null) DsrRef.Name(refc, plan.Name);
        if (plan.Stats != null) DsrRef.Stats(refc, plan.Stats.ToArray(), DsrIndep.ExpectedSl(c0, plan.Stats.ToArray()));
        if (plan.Souls is long s) DsrRef.Souls(refc, (uint)s);
        bool modifier = DsrIndep.U32(c0, DsrIndep.HpMax) != DsrIndep.U32(c0, DsrIndep.HpBase);
        var skip = new List<(int, int)>
        {
            (DsrIndep.Earned, 4), (DsrIndep.HpCur, 4), (DsrIndep.StCur, 8), (DsrIndep.Stamp, 8),
        };
        if (modifier) skip.Add((DsrIndep.HpMax, 4));
        // HP/stamina are compared only when the input follows DSRSave's tables (observed on every character here).
        bool tables = DsrIndep.U32(c0, DsrIndep.HpBase) == DsrRef.VitToHp[c0[DsrIndep.Stats[0]]] && DsrIndep.U32(c0, DsrIndep.StBase) == DsrRef.EndToStamina[c0[DsrIndep.Stats[2]]];
        if (!tables || Environment.GetEnvironmentVariable("DSRW_NOHP") == "1") { skip.Add((DsrIndep.HpCur, 12)); skip.Add((DsrIndep.StCur, 12)); }
        if (plan.Name != null)
        {
            int units = plan.Name.Length + 1;
            skip.Add((DsrIndep.Name + 2 * units, 34 - 2 * units));
            skip.Add((DsrIndep.NameCopy + 2 * units, 34 - 2 * units));
        }
        for (int i = 0; i < got.Length; i++)
        {
            if (got[i] == refc[i] || skip.Any(r => i >= r.Item1 && i < r.Item1 + r.Item2)) continue;
            Assert.Fail($"slot byte +0x{i:X} is {got[i]:X2}, DSRSave would write {refc[i]:X2} (plan {Describe(plan)})");
        }
    }

    // ------------------------------------------------------------------ the general output check

    /// <summary>Checks one successful write against the input with the independent decoder. <paramref name="expectRecords"/>
    /// optionally pins records (index -> record) the plan must produce.</summary>
    void CheckOutput(byte[] inRaw, byte[] outRaw, WritePlan plan, Action<byte[], byte[]>? extra, string label)
    {
        string ctx = $"{label} slot {plan.Slot} ({Describe(plan)})";
        Assert.Equal(inRaw.Length, outRaw.Length);
        var a = DsrIndep.Open(inRaw);
        var b = DsrIndep.Open(outRaw);
        Assert.True(inRaw.AsSpan(0, a[0].Offset).SequenceEqual(outRaw.AsSpan(0, a[0].Offset)), $"{ctx}: BND4 header changed");
        for (int e = 0; e < 11; e++)
        {
            Assert.Equal(a[e].Name, b[e].Name);
            Assert.Equal(a[e].Offset, b[e].Offset);
            Assert.Equal(a[e].Size, b[e].Size);
            Assert.True(b[e].Md5Ok, $"{ctx}: {b[e].Name} MD5 invalid");
            Assert.Equal(a[e].Iv, b[e].Iv);
            Assert.Equal(0x60000, DsrIndep.I32(b[e].Plain, 0));
            Assert.True(b[e].Plain.AsSpan(b[e].Plain.Length - 12).ToArray().All(x => x == 0x0C), $"{ctx}: {b[e].Name} padding");
            bool mayChange = e == plan.Slot - 1 || e == 10;
            bool plainSame = a[e].Plain.AsSpan().SequenceEqual(b[e].Plain);
            if (!mayChange) Assert.True(plainSame, $"{ctx}: {a[e].Name} changed");
            if (plainSame) Assert.True(inRaw.AsSpan(a[e].Offset, a[e].Size).SequenceEqual(outRaw.AsSpan(a[e].Offset, a[e].Size)), $"{ctx}: {a[e].Name} re-encrypted without a change");
        }
        int last = a[^1].Offset + a[^1].Size;
        Assert.True(inRaw.AsSpan(last).SequenceEqual(outRaw.AsSpan(last)), $"{ctx}: bytes after the last entry changed");

        byte[] c0 = a[plan.Slot - 1].Plain, c1 = b[plan.Slot - 1].Plain, m0 = a[10].Plain, m1 = b[10].Plain;
        int rec = DsrIndep.MenuRec + DsrIndep.MenuStride * (plan.Slot - 1);

        // ---- byte whitelist in the slot ----
        var allowed = new List<(int At, int Len, string What)>();
        if (plan.Name != null) { allowed.Add((DsrIndep.Name, 28, "name")); allowed.Add((DsrIndep.NameCopy, 28, "name copy")); }
        if (plan.Stats != null || plan.SoulLevel != null)
        {
            allowed.AddRange(DsrIndep.Stats.Select(o => (o, 4, "stat")));
            allowed.Add((DsrIndep.SoulLevel, 4, "SL"));
            allowed.Add((DsrIndep.HpCur, 12, "HP")); allowed.Add((DsrIndep.StCur, 12, "stamina"));
        }
        if (plan.Souls != null) allowed.Add((DsrIndep.Souls, 8, "souls + earned"));
        if (plan.MakeLastPlayed) allowed.Add((DsrIndep.Stamp, 8, "stamp"));
        if (plan.Items != null)
        {
            allowed.Add((DsrIndep.WeaponLevel, 1, "weapon level"));
            allowed.Add((DsrIndep.EquipIdx, 0x304 + 80 - 0x298, "equipment"));
            allowed.Add((DsrIndep.NonKey, 8, "counters"));
            allowed.Add((DsrIndep.Inv, 2048 * 28 + 4, "records + high-water"));
            allowed.Add((DsrIndep.QuickCopy, 24, "quick copy"));
            // a slot given spells gets event flag 719 (bonfire Attune Magic), that bit only
            if (plan.Items.Any(p => p.Category == ItemCategory.Spell) && DsrIndep.AttuneFlagByte(c0) is int af and >= 0)
            {
                allowed.Add((af, 1, "event flag 719"));
                Assert.True((c1[af] & 0x01) != 0, $"{ctx}: spells written but event flag 719 (Attune Magic) is off");
                Assert.Equal(c0[af] | 0x01, c1[af]);
            }
        }
        for (int i = 0; i < c0.Length; i++)
            if (c0[i] != c1[i] && !allowed.Any(r => i >= r.At && i < r.At + r.Len))
                Assert.Fail($"{ctx}: slot byte +0x{i:X} changed outside every planned field");
        // equipment hair part (k = 12) is never written
        Assert.Equal(DsrIndep.I32(c0, DsrIndep.EquipIdx + 48), DsrIndep.I32(c1, DsrIndep.EquipIdx + 48));
        Assert.Equal(DsrIndep.I32(c0, DsrIndep.EquipId + 48), DsrIndep.I32(c1, DsrIndep.EquipId + 48));

        // ---- byte whitelist in the menu ----
        for (int i = 0; i < m0.Length; i++)
        {
            if (m0[i] == m1[i]) continue;
            bool ok = (i >= rec && i < rec + 28 && plan.Name != null) || (i >= rec + DsrIndep.MenuSl && i < rec + DsrIndep.MenuSl + 4 && (plan.Stats != null || plan.SoulLevel != null))
                || (i >= rec + DsrIndep.MenuEarned && i < rec + DsrIndep.MenuEarned + 4 && plan.Souls != null) || (i == DsrIndep.LastSlot && plan.MakeLastPlayed);
            Assert.True(ok, $"{ctx}: menu byte +0x{i:X} changed outside the plan's fields");
        }

        // ---- values ----
        string name = plan.Name ?? DsrIndep.Str(c0, DsrIndep.Name);
        Assert.Equal(name, DsrIndep.Str(c1, DsrIndep.Name));
        Assert.Equal(name, DsrIndep.Str(c1, DsrIndep.NameCopy));
        Assert.Equal(name, DsrIndep.Str(m1, rec));
        if (plan.Name != null && plan.Name != DsrIndep.Str(c0, DsrIndep.Name))
            Assert.True(m1.AsSpan(rec + 2 * plan.Name.Length, 28 - 2 * plan.Name.Length).ToArray().All(x => x == 0), $"{ctx}: menu name not zero-filled");
        int[] stats0 = DsrIndep.Stats.Select(o => (int)DsrIndep.U32(c0, o)).ToArray();
        int[] stats1 = DsrIndep.Stats.Select(o => (int)DsrIndep.U32(c1, o)).ToArray();
        Assert.Equal(plan.Stats?.ToArray() ?? stats0, stats1);
        if (plan.Stats != null || plan.SoulLevel != null) Assert.Equal((uint)DsrIndep.ExpectedSl(c0, stats1), DsrIndep.U32(c1, DsrIndep.SoulLevel));
        Assert.Equal(DsrIndep.U32(c1, DsrIndep.SoulLevel), DsrIndep.U32(m1, rec + DsrIndep.MenuSl));
        uint souls0 = DsrIndep.U32(c0, DsrIndep.Souls), earned0 = DsrIndep.U32(c0, DsrIndep.Earned);
        uint souls1 = plan.Souls is long ps ? (uint)ps : souls0;
        Assert.Equal(souls1, DsrIndep.U32(c1, DsrIndep.Souls));
        Assert.Equal(earned0 + (souls1 > souls0 ? souls1 - souls0 : 0), DsrIndep.U32(c1, DsrIndep.Earned));
        Assert.Equal(DsrIndep.U32(c1, DsrIndep.Earned), DsrIndep.U32(m1, rec + DsrIndep.MenuEarned));
        Assert.Equal(DsrIndep.U32(m0, rec + DsrIndep.MenuPlay), DsrIndep.U32(m1, rec + DsrIndep.MenuPlay));
        if (Environment.GetEnvironmentVariable("DSRW_NOHP") != "1") CheckHpStamina(c0, c1, ctx);

        // ---- last-played ----
        if (plan.MakeLastPlayed)
        {
            Assert.Equal(plan.Slot - 1, m1[DsrIndep.LastSlot]);
            long mine = BinaryPrimitives.ReadInt64LittleEndian(c1.AsSpan(DsrIndep.Stamp));
            for (int s = 1; s <= 10; s++)
                if (s != plan.Slot && m1[DsrIndep.Occupancy + s - 1] != 0)
                    Assert.True(BinaryPrimitives.ReadInt64LittleEndian(b[s - 1].Plain.AsSpan(DsrIndep.Stamp)) < mine, $"{ctx}: slot {s} has a stamp at least as new");
        }
        else Assert.Equal(m0[DsrIndep.LastSlot], m1[DsrIndep.LastSlot]);

        // ---- inventory ----
        if (plan.Items != null)
        {
            var broken = DsrIndep.InventoryRules(c1, fx.Pool.KeyGoods);
            Assert.True(broken.Count == 0, $"{ctx}: output inventory rules: {string.Join("; ", broken.Take(6))}");
            var want = plan.Items.Select(DsrPool.Sig).OrderBy(x => x, StringComparer.Ordinal).ToList();
            Assert.Equal(want, DsrIndep.Held(c1));
            Assert.True(DsrIndep.U32(c1, DsrIndep.HighWater) >= DsrIndep.U32(c0, DsrIndep.HighWater), $"{ctx}: high-water lowered");
            Assert.True(c1[DsrIndep.WeaponLevel] >= c0[DsrIndep.WeaponLevel], $"{ctx}: weapon level lowered");
            var wl = (byte[])c1.Clone(); wl[DsrIndep.WeaponLevel] = c0[DsrIndep.WeaponLevel];
            DsrRef.CalibrateWeaponLevel(wl, fx.Pool, family: true);
            Assert.True(wl[DsrIndep.WeaponLevel] == c1[DsrIndep.WeaponLevel], $"{ctx}: weapon level {c1[DsrIndep.WeaponLevel]}, DSRSave's calibrate gives {wl[DsrIndep.WeaponLevel]}");
            for (int i = 0; i < 2048; i++)
            {
                var r0 = DsrIndep.Record(c0, i); var r1 = DsrIndep.Record(c1, i);
                if (r0 == r1) continue;
                if (r0.Used && !r1.Used)
                    Assert.True(r1 == new DsrIndep.R(0xFFFFFFFF, 0xFFFFFFFF, 0, (uint)i, 0, 0, 0), $"{ctx}: removed record {i} is not the game's hole pattern: {r1}");
                else if (r0.Used && r1.Used)
                {
                    // kept record: same type, order, durability, last field; id may change only within its row (reinforcement), quantity for stackables
                    Assert.True(r0.Type == r1.Type && r0.Order == r1.Order && r0.Dur == r1.Dur && r0.Last == r1.Last, $"{ctx}: record {i} rewritten {r0} -> {r1}");
                    if (r0.Id != r1.Id) Assert.True(r0.Type is 0 or 0x10000000 && Row(r0) == Row(r1), $"{ctx}: record {i} changed item {r0.Id} -> {r1.Id}");
                }
                else if (!r0.Used && r1.Used)
                {
                    Assert.Equal(i, (int)(r1.Order & 0xFFF));
                    Assert.Equal(0u, r1.Last);
                    var p = r1.Fists || r1.Naked ? null : fx.Pool.FromRecord(r1, fx.Names);
                    if (p != null && p.Category is ItemCategory.Weapon or ItemCategory.Armor)
                    {
                        var t = p.Category == ItemCategory.Armor ? fx.Pool.Table[(1, p.Id - p.Id % 1000)] : p.Id is 1330000 or 1332000 ? fx.Pool.Table[(0, p.Id)] : fx.Pool.Family(p.Id)!;
                        int dur = Math.Max(0, t.Dur);
                        if (p.Infusion == "Crystal") dur /= 10;
                        Assert.True(dur == (int)r1.Dur, $"{ctx}: new record {i} durability {r1.Dur}, DSRSave addItem gives {dur}");
                    }
                    else if (p != null) Assert.Equal(0u, r1.Dur);
                }
                else Assert.Fail($"{ctx}: unused record {i} rewritten");
            }
            // kept records do not move: for each item key, records holding it at the same index as before = min(before, after)
            var k0 = Enumerable.Range(0, 2048).Select(i => DsrIndep.Record(c0, i)).ToArray();
            var k1 = Enumerable.Range(0, 2048).Select(i => DsrIndep.Record(c1, i)).ToArray();
            foreach (var g in Enumerable.Range(0, 2048).Where(i => k1[i].Used && !k1[i].Fists && !k1[i].Naked).GroupBy(i => (k1[i].Type, k1[i].Id)))
            {
                int had = k0.Count(r => r.Used && r.Type == g.Key.Type && r.Id == g.Key.Id);
                int stayed = g.Count(i => k0[i].Used && k0[i].Type == g.Key.Type && k0[i].Id == g.Key.Id);
                Assert.True(stayed == Math.Min(had, g.Count()), $"{ctx}: item {g.Key.Type >> 28}:{g.Key.Id} moved records ({stayed} of {Math.Min(had, g.Count())} stayed)");
            }
            if (plan.Equipped is { } eq)
            {
                var idx = DsrIndep.Idx(c1);
                void Slot(int k, int? pi)
                {
                    if (pi is int p) Assert.Equal((uint)DsrPool.Stored(plan.Items[p]), DsrIndep.Record(c1, idx[k]).Id);
                    else
                    {
                        var r = DsrIndep.Record(c1, idx.ElementAt(k));
                        if (k < 4) Assert.True(r.Fists, $"{ctx}: empty hand {k} does not hold Fists");
                        else if (k is >= 8 and <= 11) Assert.True(r.Naked, $"{ctx}: empty armour slot {k} does not hold the bare piece");
                        else Assert.Equal(-1, idx[k]);
                    }
                }
                Slot(1, eq.RightHand.ElementAtOrDefault(0)); Slot(3, eq.RightHand.ElementAtOrDefault(1));
                Slot(0, eq.LeftHand.ElementAtOrDefault(0)); Slot(2, eq.LeftHand.ElementAtOrDefault(1));
                Slot(8, eq.Head); Slot(9, eq.Chest); Slot(10, eq.Hands); Slot(11, eq.Legs);
                if (eq.Rings.ElementAtOrDefault(0) is int r0i) Assert.Equal((uint)plan.Items[r0i].Id, DsrIndep.Record(c1, idx[13]).Id); else Assert.Equal(-1, idx[13]);
                if (eq.Rings.ElementAtOrDefault(1) is int r1i) Assert.Equal((uint)plan.Items[r1i].Id, DsrIndep.Record(c1, idx[14]).Id); else Assert.Equal(-1, idx[14]);
                if (eq.Arrows != null) { Slot(4, eq.Arrows.ElementAtOrDefault(0)); Slot(6, eq.Arrows.ElementAtOrDefault(1)); } // ammo: arrows 4/6, bolts 5/7
                if (eq.Bolts != null) { Slot(5, eq.Bolts.ElementAtOrDefault(0)); Slot(7, eq.Bolts.ElementAtOrDefault(1)); }
            }
            // an empty hand that pointed at a Fists record keeps that record (no reshuffle of placeholders)
            var i0 = DsrIndep.Idx(c0); var i1 = DsrIndep.Idx(c1);
            for (int k = 0; k < 4; k++)
                if (i0[k] >= 0 && DsrIndep.Record(c0, i0[k]).Fists && DsrIndep.Record(c1, i1[k]).Fists)
                    Assert.True(i0[k] == i1[k], $"{ctx}: hand {k} moved from Fists record {i0[k]} to {i1[k]}");
        }
        else
        {
            Assert.True(c0.AsSpan(DsrIndep.EquipIdx, 0x304 + 80 - 0x298).SequenceEqual(c1.AsSpan(DsrIndep.EquipIdx, 0x304 + 80 - 0x298)));
            Assert.True(c0.AsSpan(DsrIndep.NonKey, 2048 * 28 + 12).SequenceEqual(c1.AsSpan(DsrIndep.NonKey, 2048 * 28 + 12)));
        }
        // attunement candidate and the i32 after it are never written
        Assert.True(c0.AsSpan(DsrIndep.Attune, 100).SequenceEqual(c1.AsSpan(DsrIndep.Attune, 100)));

        // ---- the repo's reader agrees ----
        var file = DsrSaveFile.Parse(outRaw);
        Assert.Empty(file.Problems);
        var before = _reader.ReadSlot(DsrSaveFile.Parse(inRaw), plan.Slot)!;
        var after = _reader.ReadSlot(file, plan.Slot)!;
        Assert.Equal(name, after.Name);
        Assert.Equal(stats1, after.Stats.Select(s => s.Value).ToArray());
        Assert.Equal(souls1, (uint)after.Souls);
        Assert.Equal(before.PlayTimeSeconds, after.PlayTimeSeconds);
        Assert.Equal(before.Deaths, after.Deaths);
        Assert.Equal(before.BossesDefeated, after.BossesDefeated);
        Assert.Empty(after.Warnings.Except(before.Warnings));
        if (plan.Items != null) Assert.Equal(plan.Items.Count, after.Inventory.Count);
        extra?.Invoke(c0, c1);
    }

    static int Row(DsrIndep.R r) => r.Id is >= 1330000 and <= 1331500 ? 1330000 : r.Id is >= 1332000 and <= 1332500 ? 1332000 : (int)(r.Id - r.Id % 100);

    /// <summary>HP and stamina (write-dsr.md): base max HP +0x6C = DSRSave VIT_TO_HP[VIT] and base max stamina +0x88 =
    /// END_TO_STAMINA[END] whenever the input satisfied those rules (observed on every character read); max HP/stamina
    /// follow the base when the input had no modifier; current values never exceed the max and stay full when they were.</summary>
    static void CheckHpStamina(byte[] c0, byte[] c1, string ctx)
    {
        int vit0 = (int)DsrIndep.U32(c0, DsrIndep.Stats[0]), end0 = (int)DsrIndep.U32(c0, DsrIndep.Stats[2]);
        int vit1 = (int)DsrIndep.U32(c1, DsrIndep.Stats[0]), end1 = (int)DsrIndep.U32(c1, DsrIndep.Stats[2]);
        foreach (var (val0, val1, cur, max, bas, table, what) in new[]
        {
            (vit0, vit1, DsrIndep.HpCur, DsrIndep.HpMax, DsrIndep.HpBase, DsrRef.VitToHp, "HP"),
            (end0, end1, DsrIndep.StCur, DsrIndep.StMax, DsrIndep.StBase, DsrRef.EndToStamina, "stamina"),
        })
        {
            uint b0 = DsrIndep.U32(c0, bas), m0 = DsrIndep.U32(c0, max), cu0 = DsrIndep.U32(c0, cur);
            uint b1 = DsrIndep.U32(c1, bas), m1 = DsrIndep.U32(c1, max), cu1 = DsrIndep.U32(c1, cur);
            if (val0 == val1 || b0 != table[val0])
            {
                Assert.True(b0 == b1 && m0 == m1 && cu0 == cu1, $"{ctx}: {what} fields changed without a reason");
                continue;
            }
            Assert.True(b1 == table[val1], $"{ctx}: base {what} {b1}, table gives {table[val1]}");
            if (m0 == b0) Assert.True(m1 == b1, $"{ctx}: max {what} {m1} does not follow the base {b1}");
            else Assert.True(m1 == m0, $"{ctx}: max {what} with a modifier changed");
            Assert.True(cu1 <= Math.Max(m1, cu0 > m0 ? cu0 : 0), $"{ctx}: current {what} above max");
            if (cu0 == m0) Assert.True(cu1 == m1, $"{ctx}: full {what} did not stay full");
        }
    }

    // ------------------------------------------------------------------ (c)+(d) random inventory and equipment plans

    [DsrSavesFact]
    public void RandomInventoryAndEquipPlans()
    {
        int per = DsrW.Env("DSRW_INV", 24), ok = 0, refused = 0;
        foreach (var (label, path, slot) in Slots())
        {
            var rng = Rng($"inv-{label}-{slot}");
            byte[] raw = File.ReadAllBytes(path);
            var c0 = DsrIndep.Open(raw)[slot - 1].Plain;
            for (int it = 0; it < per; it++)
            {
                var plan = RandomInventoryPlan(c0, slot, rng, it);
                var o = Out("inv");
                var res = _w.Write(path, o, plan);
                if (!InventoryValid(c0)) { Assert.False(res.Ok); Assert.False(File.Exists(o)); refused++; continue; }
                Assert.True(res.Ok, $"{label} slot {slot} it {it}: {string.Join(" | ", res.Problems)}");
                CheckOutput(raw, File.ReadAllBytes(o), plan, null, label);
                ok++;
            }
        }
        log.WriteLine($"{ok} random inventory plans verified, {refused} refused on inputs whose inventory does not validate");
    }

    /// <summary>Starts from the held list; removes some (never spells), changes quantities and levels, adds pool items,
    /// optionally a random loadout.</summary>
    WritePlan RandomInventoryPlan(byte[] c0, int slot, Random rng, int it, bool allowSpells = true)
    {
        var (held, _) = Identity(c0);
        var items = new List<PlannedItem>();
        for (int i = 0; i < held.Count; i++)
        {
            var p = held[i];
            if (p.Category != ItemCategory.Spell && rng.Next(5) == 0) continue; // removed
            if (p.Category is ItemCategory.Goods or ItemCategory.Ammo && rng.Next(3) == 0) p = p with { Quantity = rng.Next(1, fx.Pool.StackCap(p) + 1) };
            if (p.Category is ItemCategory.Weapon or ItemCategory.Armor && rng.Next(4) == 0) p = p with { Upgrade = rng.Next(0, fx.Pool.MaxUpgrade(p) + 1) };
            items.Add(p);
        }
        int adds = it % 6 == 5 ? rng.Next(100, 400) : rng.Next(0, 25);
        var seen = new HashSet<string>(items.Where(x => x.Category is ItemCategory.Goods or ItemCategory.Spell or ItemCategory.Ammo).Select(x => $"{x.Category}:{x.Id}"));
        for (int a = 0; a < adds; a++)
        {
            var pools = allowSpells ? new[] { fx.Pool.Weapons, fx.Pool.Armor, fx.Pool.Rings, fx.Pool.Goods, fx.Pool.Spells, fx.Pool.Ammo, fx.Pool.KeyItems }
                : new[] { fx.Pool.Weapons, fx.Pool.Armor, fx.Pool.Rings, fx.Pool.Goods, fx.Pool.Ammo, fx.Pool.KeyItems };
            var pool = pools[rng.Next(pools.Length)];
            var p = pool[rng.Next(pool.Count)];
            if (p.Category is ItemCategory.Goods or ItemCategory.Spell or ItemCategory.Ammo)
            {
                if (!seen.Add($"{p.Category}:{p.Id}")) continue;
                p = p with { Quantity = rng.Next(1, fx.Pool.StackCap(p) + 1) };
            }
            else p = p with { Upgrade = rng.Next(0, fx.Pool.MaxUpgrade(p) + 1) };
            items.Insert(rng.Next(items.Count + 1), p);
        }
        var plan = new WritePlan { Game = Game.Dsr, Slot = slot, Items = items };
        int mode = rng.Next(3);
        if (mode == 0) return plan; // no loadout: removed equipment is emptied
        // a random valid loadout
        var weapons = Enumerable.Range(0, items.Count).Where(i => items[i].Category == ItemCategory.Weapon).OrderBy(_ => rng.Next()).ToList();
        int? W(int n) => n < weapons.Count && rng.Next(4) > 0 ? weapons[n] : null;
        int? A(int piece)
        {
            var l = Enumerable.Range(0, items.Count).Where(i => items[i].Category == ItemCategory.Armor && items[i].Id % 10000 / 1000 == piece).ToList();
            return l.Count > 0 && rng.Next(4) > 0 ? l[rng.Next(l.Count)] : null;
        }
        var rings = Enumerable.Range(0, items.Count).Where(i => items[i].Category == ItemCategory.Ring).GroupBy(i => items[i].Id).Select(g => g.First()).OrderBy(_ => rng.Next()).ToList();
        int? Rg(int n) => n < rings.Count && rng.Next(3) > 0 ? rings[n] : null;
        var ammo = Enumerable.Range(0, items.Count).Where(i => items[i].Category == ItemCategory.Ammo).OrderBy(_ => rng.Next()).ToList();
        int? Am(int n) => n < ammo.Count && rng.Next(3) > 0 ? ammo[n] : null;
        bool keepAmmo = rng.Next(3) == 0; // null arrays: the slots keep what they hold
        return plan with { Equipped = new PlannedLoadout([W(0), W(1)], [W(2), W(3)], A(0), A(1), A(2), A(3), [Rg(0), Rg(1)], keepAmmo ? null : [Am(0), Am(1)], keepAmmo ? null : [Am(2), Am(3)]) };
    }

    // ------------------------------------------------------------------ add-only plans vs DSRSave's addItem

    [DsrSavesFact]
    public void AddOnlyPlansMatchDsrSaveAddItem()
    {
        int ok = 0;
        foreach (var (label, path, slot) in Slots())
        {
            byte[] raw = File.ReadAllBytes(path);
            var c0 = DsrIndep.Open(raw)[slot - 1].Plain;
            if (!InventoryValid(c0)) continue;
            var rng = Rng($"add-{label}-{slot}");
            for (int it = 0; it < 6; it++)
            {
                var (held, _) = Identity(c0);
                var heldKeys = new HashSet<string>(held.Select(p => $"{p.Category}:{p.Id}"));
                var add = new List<PlannedItem>();
                var pools = new[] { fx.Pool.Weapons, fx.Pool.Armor, fx.Pool.Rings, fx.Pool.Goods, fx.Pool.Ammo, fx.Pool.KeyItems, fx.Pool.Spells };
                for (int a = 0; a < 30; a++)
                {
                    var pool = pools[rng.Next(pools.Length)];
                    var p = pool[rng.Next(pool.Count)];
                    if (p.Category is not (ItemCategory.Weapon or ItemCategory.Armor or ItemCategory.Ring) && !heldKeys.Add($"{p.Category}:{p.Id}")) continue;
                    p = p.Category is ItemCategory.Weapon or ItemCategory.Armor ? p with { Upgrade = rng.Next(0, fx.Pool.MaxUpgrade(p) + 1) } : p with { Quantity = rng.Next(1, fx.Pool.StackCap(p) + 1) };
                    add.Add(p);
                }
                var plan = new WritePlan { Game = Game.Dsr, Slot = slot, Items = [.. held, .. add] };
                var o = Out("add");
                var res = _w.Write(path, o, plan);
                Assert.True(res.Ok, string.Join(" | ", res.Problems));
                byte[] outRaw = File.ReadAllBytes(o);
                CheckOutput(raw, outRaw, plan, null, label);
                var got = DsrIndep.Open(outRaw)[slot - 1].Plain;
                var refc = (byte[])c0.Clone();
                foreach (var p in add) Assert.True(DsrRef.AddItem(refc, p, fx.Pool) >= 0);
                DsrRef.CalibrateWeaponLevel(refc, fx.Pool);
                // The writer also sets event flag 719 (bonfire Attune Magic) when the slot holds a spell (2026-11-05); DSRSave
                // does not, so the reference gets the same bit.
                if (plan.Items.Any(p => p.Category == ItemCategory.Spell) && DsrIndep.AttuneFlagByte(refc) is int af and >= 0) refc[af] |= 0x01;
                // Deliberate differences: the writer maintains the two counters (DSRSave does not) and stores the sort key
                // found in the file in the order field's high 20 bits (DSRSave stores 0).
                for (int i = 0; i < got.Length; i++)
                {
                    if (got[i] == refc[i]) continue;
                    if (i >= DsrIndep.NonKey && i < DsrIndep.NonKey + 8) continue;
                    if (i == DsrIndep.WeaponLevel && add.Any(p => p.Category == ItemCategory.Weapon && p.Id / 1000 is 1412 or 1508)) continue; // DSRSave rates these 0 (catalogue miss)
                    int r = (i - DsrIndep.Inv) / 28, f = (i - DsrIndep.Inv) % 28;
                    if (i >= DsrIndep.Inv && r < 2048 && f is >= 12 and < 16 && (DsrIndep.U32(got, DsrIndep.Inv + r * 28 + 12) & 0xFFF) == (DsrIndep.U32(refc, DsrIndep.Inv + r * 28 + 12) & 0xFFF)) continue;
                    Assert.Fail($"{label} slot {slot}: add-only byte +0x{i:X} = {got[i]:X2}, DSRSave addItem gives {refc[i]:X2}");
                }
                ok++;
            }
        }
        log.WriteLine($"{ok} add-only plans equal DSRSave's addItem (outside counters and sort keys)");
    }

    // ------------------------------------------------------------------ array limits

    [DsrSavesFact]
    public void ArrayLimits()
    {
        foreach (var (label, path, slot) in Slots())
        {
            byte[] raw = File.ReadAllBytes(path);
            var c0 = DsrIndep.Open(raw)[slot - 1].Plain;
            if (!InventoryValid(c0)) continue;
            var (held, _) = Identity(c0);
            int usedOther = Enumerable.Range(64, 1984).Count(i => DsrIndep.Record(c0, i).Used);
            int free = 1984 - usedOther;
            var dagger = fx.Pool.Weapons.First(w => w.Id == 100000);
            // exactly full
            var full = new WritePlan { Game = Game.Dsr, Slot = slot, Items = [.. held, .. Enumerable.Repeat(dagger, free)] };
            var o = Out("full");
            var r = _w.Write(path, o, full);
            Assert.True(r.Ok, $"{label} slot {slot}: {free} daggers fill the array exactly: {string.Join(" | ", r.Problems)}");
            CheckOutput(raw, File.ReadAllBytes(o), full, null, label);
            var c1 = DsrIndep.Open(File.ReadAllBytes(o))[slot - 1].Plain;
            Assert.Equal(2047u, DsrIndep.U32(c1, DsrIndep.HighWater));
            Assert.Equal(1984u, DsrIndep.U32(c1, DsrIndep.NonKey));
            // one more: refused, nothing written
            var o2 = Out("over");
            var r2 = _w.Write(path, o2, full with { Items = [.. full.Items!, dagger] });
            Assert.False(r2.Ok);
            Assert.False(File.Exists(o2));
            // full array + an empty hand that needs a new Fists record: refused, not guessed
            var o3 = Out("fists");
            var r3 = _w.Write(path, o3, full with { Equipped = new PlannedLoadout([null, null], [null, null], null, null, null, null, [null, null]) });
            int fists = Enumerable.Range(64, 1984).Count(i => DsrIndep.Record(c0, i).Fists);
            int bare = new[] { 900000u, 901000u, 902000u, 903000u }.Count(id => Enumerable.Range(64, 1984).Any(i => DsrIndep.Record(c0, i) is { Used: true, Type: 0x10000000 } r && r.Id == id));
            if (fists >= 4 && bare == 4) { Assert.True(r3.Ok, string.Join(" | ", r3.Problems)); CheckOutput(raw, File.ReadAllBytes(o3), full with { Equipped = new PlannedLoadout([null, null], [null, null], null, null, null, null, [null, null]) }, null, label); }
            else { Assert.False(r3.Ok); Assert.False(File.Exists(o3)); }
            // every key item at once (44 in the table): fits in 0-63
            var keys = fx.Pool.KeyItems.Where(k => !held.Any(h => h.Category == ItemCategory.Goods && h.Id == k.Id)).ToList();
            var kp = new WritePlan { Game = Game.Dsr, Slot = slot, Items = [.. held, .. keys] };
            var o4 = Out("keys");
            var r4 = _w.Write(path, o4, kp);
            Assert.True(r4.Ok, string.Join(" | ", r4.Problems));
            CheckOutput(raw, File.ReadAllBytes(o4), kp, null, label);
            // empty inventory (no spells held): only placeholders stay
            if (!held.Any(h => h.Category == ItemCategory.Spell))
            {
                var ep = new WritePlan { Game = Game.Dsr, Slot = slot, Items = [] };
                var o5 = Out("empty");
                var r5 = _w.Write(path, o5, ep);
                Assert.True(r5.Ok, string.Join(" | ", r5.Problems));
                CheckOutput(raw, File.ReadAllBytes(o5), ep, null, label);
            }
        }
    }

    // ------------------------------------------------------------------ chained writes

    [DsrSavesFact]
    public void ChainedRandomWritesStayValid()
    {
        int steps = DsrW.Env("DSRW_CHAIN", 10), ok = 0;
        foreach (var (label, path, slot) in Slots())
        {
            var rng = Rng($"chain-{label}-{slot}");
            string cur = path;
            if (!InventoryValid(DsrIndep.Open(File.ReadAllBytes(path))[slot - 1].Plain)) continue;
            for (int s = 0; s < steps; s++)
            {
                byte[] raw = File.ReadAllBytes(cur);
                var c0 = DsrIndep.Open(raw)[slot - 1].Plain;
                var plan = RandomInventoryPlan(c0, slot, rng, s, allowSpells: false);
                int[] st = DsrIndep.Stats.Select(o => Math.Clamp((int)DsrIndep.U32(c0, o) + rng.Next(-2, 4), 1, 99)).ToArray();
                if (DsrIndep.ExpectedSl(c0, st) >= 1) plan = plan with { Stats = st };
                plan = plan with { Souls = rng.Next(0, 2_000_000), Name = rng.Next(3) == 0 ? RandomName(rng) : null, MakeLastPlayed = rng.Next(3) == 0 };
                string o = Out("chain");
                var r = _w.Write(cur, o, plan);
                Assert.True(r.Ok, $"{label} slot {slot} step {s}: {string.Join(" | ", r.Problems)}");
                CheckOutput(raw, File.ReadAllBytes(o), plan, null, label + $" step {s}");
                cur = o;
                ok++;
            }
            // and back: the original list and loadout restore the original inventory records exactly (no drift)
            var orig = DsrIndep.Open(File.ReadAllBytes(path))[slot - 1].Plain;
            var (items, lo) = Identity(orig);
            var back = Out("back");
            var rb = _w.Write(cur, back, new WritePlan { Game = Game.Dsr, Slot = slot, Items = items, Equipped = lo });
            Assert.True(rb.Ok, string.Join(" | ", rb.Problems));
            Assert.Equal(DsrIndep.Held(orig), DsrIndep.Held(DsrIndep.Open(File.ReadAllBytes(back))[slot - 1].Plain));
        }
        log.WriteLine($"{ok} chained writes verified");
    }

    // ------------------------------------------------------------------ (e) invalid plans and inputs

    /// <summary>GearPort's weapon and armour ports (data/items/gear-ports.tsv) are written only with AllowModIds, with their
    /// template row's table facts (DS3 Lothric Knight Sword 7006000 from Long Sword; Fallen Knight Helm 8000000 from Brass Helm),
    /// and read back as the same ids.</summary>
    [DsrSavesFact]
    public void GearPortsAreWrittenOnlyWithModIds()
    {
        var (label, path, slot) = Slots().First();
        var c0 = DsrIndep.Open(File.ReadAllBytes(path))[slot - 1].Plain;
        var (held, _) = Identity(c0);
        var plan = new WritePlan { Game = Game.Dsr, Slot = slot, Items =
            [.. held, new(ItemCategory.Weapon, 7006000, 1, 3), new(ItemCategory.Weapon, 7006800, 1, 2, "Fire"), new(ItemCategory.Armor, 8000000, 1)] };
        var refused = _w.Write(path, Out("gp-refused"), plan);
        Assert.False(refused.Ok);
        Assert.Contains(refused.Problems, p => p.Contains("GearPort port"));

        var w = new DsrSaveWriter(fx.Names, new DsrWriterOptions { AllowUnconfirmedLastPlayed = true, AllowModIds = true });
        Assert.False(w.Write(path, Out("gp-armour-level"), plan with { Items = [.. held, new(ItemCategory.Armor, 8000000, 1, 1)] }).Ok);
        var o = Out("gp");
        var res = w.Write(path, o, plan);
        Assert.True(res.Ok, string.Join(" | ", res.Problems));
        var items = _reader.Read(o).Single(ch => ch.Slot == slot).Inventory;
        Assert.Contains(items, i => i.Category == ItemCategory.Weapon && i.Id == 7006000 && i.Upgrade == 3);
        Assert.Contains(items, i => i.Category == ItemCategory.Weapon && i.Id == 7006800 && i.Upgrade == 2);
        Assert.Contains(items, i => i.Category == ItemCategory.Armor && i.Id == 8000000);
        log.WriteLine($"{label} slot {slot}: GearPort ports written and read back");
    }

    /// <summary>Every DSR port row the Collection adds (gear-ports, ring-ports, goods-ports incl. the ammo ports, spell ports)
    /// decodes with a name. 2026-11-16: ammo 2020000+/2120000+ and goods 1200+ had none, so the writer's re-read warned "ids
    /// with no name in the DS1R row names" and its final verify refused every write of a character holding one.</summary>
    [Fact]
    public void EveryDsrPortDecodesWithAName()
    {
        var names = new DsrItemNames();
        if (!names.Loaded) return;
        var missing = new List<string>();
        int n = 0;
        void Check(uint type, int id, string what) { n++; if (names.Decode(type, id).Name == null) missing.Add($"{what} {id}"); }
        foreach (var g in GearPorts.All.Where(p => p.Game == Game.Dsr))
            Check(g.IsArmor ? DsrSaveLayout.TypeArmor : DsrSaveLayout.TypeWeapon, g.Id, "gear");
        foreach (var r in RingPorts.All.Where(p => p.Game == Game.Dsr)) Check(DsrSaveLayout.TypeRing, r.Id, "ring");
        foreach (var g in GoodsPorts.All.Where(p => p.Game == Game.Dsr))
            Check(g.Id is >= 2_000_000 and < 2_200_000 ? DsrSaveLayout.TypeWeapon : DsrSaveLayout.TypeGoods, g.Id, "goods");
        foreach (var s in SpellPorts.All.Where(p => p.Game == Game.Dsr)) Check(DsrSaveLayout.TypeGoods, s.Id, "spell");
        Assert.True(n > 0, "no DSR ports found");
        Assert.True(missing.Count == 0, $"{missing.Count} of {n} DSR ports decode without a name: {string.Join(", ", missing.Take(20))}");
        log.WriteLine($"{n} DSR ports decode with names");
    }

    /// <summary>A character holding ported weapons, a ported ring, ported goods and ported ammo (MASTER-like) writes with
    /// AllowModIds and reads back with every id and no unnamed-id warning (the writer's final verify).</summary>
    [DsrSavesFact]
    public void RingGoodsAndAmmoPortsRoundTrip()
    {
        var (label, path, slot) = Slots().First();
        var c0 = DsrIndep.Open(File.ReadAllBytes(path))[slot - 1].Plain;
        var (held, _) = Identity(c0);
        PlannedItem[] ports =
        [
            new(ItemCategory.Weapon, 7006000, 1, 3), new(ItemCategory.Ring, 200, 1), new(ItemCategory.Goods, 1200, 3),
            new(ItemCategory.Ammo, 2020000, 20), new(ItemCategory.Ammo, 2120000, 15),
        ];
        var plan = new WritePlan { Game = Game.Dsr, Slot = slot, Items = [.. held.Where(h => !ports.Any(p => p.Category == h.Category && p.Id == h.Id)), .. ports] };
        var w = new DsrSaveWriter(fx.Names, new DsrWriterOptions { AllowUnconfirmedLastPlayed = true, AllowModIds = true });
        var o = Out("ports-rt");
        var res = w.Write(path, o, plan);
        Assert.True(res.Ok, string.Join(" | ", res.Problems));
        var ch = _reader.Read(o).Single(c => c.Slot == slot);
        foreach (var p in ports) Assert.Contains(ch.Inventory, i => i.Category == p.Category && i.Id == p.Id && i.Name != null);
        Assert.DoesNotContain(ch.Warnings, x => x.Contains("no name"));
        // and a second write over the output (the character already holds the ports) verifies too
        var o2 = Out("ports-rt2");
        var res2 = w.Write(o, o2, plan);
        Assert.True(res2.Ok, string.Join(" | ", res2.Problems));
        log.WriteLine($"{label} slot {slot}: ring, goods and ammo ports written twice and read back named");
    }

    [DsrSavesFact]
    public void InvalidPlansAreRefusedAndWriteNothing()
    {
        int n = 0;
        foreach (var (label, path, slot) in Slots())
        {
            byte[] raw = File.ReadAllBytes(path);
            var c0 = DsrIndep.Open(raw)[slot - 1].Plain;
            var (held, lo) = Identity(c0);
            int[] st = DsrIndep.Stats.Select(o => (int)DsrIndep.U32(c0, o)).ToArray();
            int sl = DsrIndep.ExpectedSl(c0, st);
            var P = new WritePlan { Game = Game.Dsr, Slot = slot };
            int heldSpell = held.FindIndex(h => h.Category == ItemCategory.Spell);
            var spell = fx.Pool.Spells[0];
            var withSpell = new List<PlannedItem>(held) { spell };
            int wpn = held.FindIndex(h => h.Category == ItemCategory.Weapon), arm = held.FindIndex(h => h.Category == ItemCategory.Armor), ring = held.FindIndex(h => h.Category == ItemCategory.Ring);
            var cases = new List<(string, WritePlan)>
            {
                ("game", P with { Game = Game.Ds3 }), ("slot 0", P with { Slot = 0 }), ("slot 11", P with { Slot = 11 }),
                ("empty name", P with { Name = "" }), ("14 units", P with { Name = new string('A', 14) }), ("NUL", P with { Name = "A\0B" }),
                ("control", P with { Name = "A\nB" }), ("surrogate", P with { Name = "A😀" }),
                ("7 stats", P with { Stats = st.Take(7).ToList() }), ("9 stats", P with { Stats = [.. st, 10] }),
                ("stat 0", P with { Stats = [0, .. st.Skip(1)] }), ("stat 100", P with { Stats = [100, .. st.Skip(1)] }),
                ("SL+1", P with { Stats = st, SoulLevel = sl + 1 }), ("SL only wrong", P with { SoulLevel = sl - 1 }),
                ("SL < 1", P with { Stats = Enumerable.Repeat(1, 8).ToList() }),
                ("souls -1", P with { Souls = -1 }), ("souls 1e9", P with { Souls = 1_000_000_000 }),
                ("equip w/o items", P with { Equipped = lo }),
                ("DS3 id", P with { Items = [.. held, new(ItemCategory.Weapon, 40000000, 1)] }),
                ("DS2 armour id", P with { Items = [.. held, new(ItemCategory.Armor, 11010100, 1)] }),
                ("unknown goods", P with { Items = [.. held, new(ItemCategory.Goods, 123456, 1)] }),
                ("spell as goods", P with { Items = [.. held, spell with { Category = ItemCategory.Goods }] }),
                ("goods as spell", P with { Items = [.. held, fx.Pool.Goods[0] with { Category = ItemCategory.Spell }] }),
                ("ammo as weapon", P with { Items = [.. held, fx.Pool.Ammo[0] with { Category = ItemCategory.Weapon }] }),
                ("weapon as ammo", P with { Items = [.. held, new(ItemCategory.Ammo, 100000, 1)] }),
                ("flame level row", P with { Items = [.. held, new(ItemCategory.Weapon, 1330300, 1)] }),
                ("flame +16", P with { Items = [.. held, new(ItemCategory.Weapon, 1330000, 1, 16)] }),
                ("ascended +6", P with { Items = [.. held, new(ItemCategory.Weapon, 1332000, 1, 6)] }),
                ("dagger +16", P with { Items = [.. held, new(ItemCategory.Weapon, 100000, 1, 16)] }),
                ("crystal +6", P with { Items = [.. held, new(ItemCategory.Weapon, 100100, 1, 6, "Crystal")] }),
                ("fire +11", P with { Items = [.. held, new(ItemCategory.Weapon, 100800, 1, 11, "Fire")] }),
                ("boss weapon +6", P with { Items = [.. held, new(ItemCategory.Weapon, 102000, 1, 6)] }),
                ("infusion mismatch", P with { Items = [.. held, new(ItemCategory.Weapon, 100100, 1, 0, "Fire")] }),
                ("infusion on plain row", P with { Items = [.. held, new(ItemCategory.Weapon, 100000, 1, 0, "Fire")] }),
                ("infused row, no name", P with { Items = [.. held, new(ItemCategory.Weapon, 100800, 1)] }),
                ("uninfusable infused", P with { Items = [.. held, new(ItemCategory.Weapon, 102100, 1, 0, "Crystal")] }),
                ("level in id", P with { Items = [.. held, new(ItemCategory.Weapon, 100003, 1)] }),
                ("armour +11", P with { Items = [.. held, new(ItemCategory.Armor, fx.Pool.Armor.First(a => fx.Pool.MaxUpgrade(a) == 10).Id, 1, 11)] }),
                ("armour infusion", P with { Items = [.. held, fx.Pool.Armor[0] with { Infusion = "Fire" }] }),
                ("ring upgrade", P with { Items = [.. held, fx.Pool.Rings[0] with { Upgrade = 1 }] }),
                ("goods upgrade", P with { Items = [.. held, fx.Pool.Goods[0] with { Upgrade = 1 }] }),
                ("ammo infusion", P with { Items = [.. held, fx.Pool.Ammo[0] with { Infusion = "Fire" }] }),
                ("fists", P with { Items = [.. held, new(ItemCategory.Weapon, 900000, 1)] }),
                ("bare head", P with { Items = [.. held, new(ItemCategory.Armor, 900000, 1)] }),
                ("qty 0", P with { Items = [.. held, fx.Pool.Goods[0] with { Quantity = 0 }] }),
                ("qty over cap", P with { Items = [.. held, fx.Pool.Goods.First(g => fx.Pool.StackCap(g) == 99) with { Quantity = 100 }] }),
                ("ammo over cap", P with { Items = [.. held, fx.Pool.Ammo[0] with { Quantity = 1000 }] }),
                ("weapon qty 2", P with { Items = [.. held, new(ItemCategory.Weapon, 100000, 2)] }),
                ("ring qty 2", P with { Items = [.. held, fx.Pool.Rings[0] with { Quantity = 2 }] }),
                ("stack twice", P with { Items = [.. held, fx.Pool.Goods[3], fx.Pool.Goods[3]] }),
                ("equip index out", P with { Items = held, Equipped = lo with { Head = held.Count } }),
                ("equip negative", P with { Items = held, Equipped = lo with { Head = -1 } }),
                ("3 right hands", P with { Items = held, Equipped = lo with { RightHand = [null, null, null] } }),
                ("3 rings", P with { Items = held, Equipped = lo with { Rings = [null, null, null] } }),
                ("removing a spell", heldSpell >= 0 ? P with { Items = held.Where((_, i) => i != heldSpell).ToList() } : P with { Items = [.. held, spell, spell] }),
                ("output = input", P),
                ("bad category", P with { Items = [.. held, new(ItemCategory.Other, 1, 1)] }),
            };
            if (wpn >= 0)
            {
                cases.Add(("weapon in two hands", P with { Items = held, Equipped = lo with { RightHand = [wpn, null], LeftHand = [wpn, null] } }));
                cases.Add(("weapon as helm", P with { Items = held, Equipped = lo with { Head = wpn } }));
                cases.Add(("weapon as ring", P with { Items = held, Equipped = lo with { Rings = [wpn, null] } }));
            }
            if (arm >= 0)
            {
                int other = (held[arm].Id % 10000 / 1000 + 1) % 4;
                cases.Add(("armour in a hand", P with { Items = held, Equipped = lo with { RightHand = [arm, null] } }));
                var wrong = other switch { 0 => lo with { Head = arm }, 1 => lo with { Chest = arm }, 2 => lo with { Hands = arm }, _ => lo with { Legs = arm } };
                cases.Add(("armour in the wrong slot", P with { Items = held, Equipped = wrong }));
            }
            if (ring >= 0)
            {
                cases.Add(("same ring twice (one record)", P with { Items = held, Equipped = lo with { Rings = [ring, ring] } }));
                cases.Add(("same ring id twice", P with { Items = [.. held, held[ring]], Equipped = lo with { Rings = [ring, held.Count] } }));
                cases.Add(("ring in a hand", P with { Items = held, Equipped = lo with { LeftHand = [ring, null] } }));
            }
            int ammo = held.FindIndex(h => h.Category == ItemCategory.Ammo);
            if (ammo >= 0) cases.Add(("ammo in a hand", P with { Items = held, Equipped = lo with { RightHand = [ammo, null] } }));
            if (wpn >= 0) cases.Add(("weapon in an arrow slot", P with { Items = held, Equipped = lo with { Arrows = [wpn] } }));
            cases.Add(("3 bolts", P with { Items = held, Equipped = lo with { Bolts = [null, null, null] } }));
            foreach (var (what, plan) in cases)
            {
                string o = what == "output = input" ? path : Out("bad");
                var r = _w.Write(path, o, plan);
                Assert.False(r.Ok, $"{label} slot {slot}: '{what}' was accepted");
                Assert.NotEmpty(r.Problems);
                if (o != path) Assert.False(File.Exists(o) || File.Exists(o + ".rejected"), $"'{what}' left a file");
                n++;
            }
        }
        // a free slot, and a missing input
        foreach (var (label, path) in fx.Inputs)
        {
            var m = DsrIndep.Open(File.ReadAllBytes(path))[10].Plain;
            int free = Enumerable.Range(1, 10).FirstOrDefault(s => m[DsrIndep.Occupancy + s - 1] == 0);
            if (free > 0) { var o = Out("free"); Assert.False(_w.Write(path, o, new WritePlan { Game = Game.Dsr, Slot = free, Souls = 5 }).Ok); Assert.False(File.Exists(o)); n++; }
        }
        Assert.False(_w.Write(Path.Combine(fx.Work, "nope.sl2"), Out("nope"), new WritePlan { Game = Game.Dsr, Slot = 1 }).Ok);
        log.WriteLine($"{n} invalid plans refused");
    }

    /// <summary>
    /// On every file seen so far the menu byte +0x49 equals the index of the slot saved last AND of the highest occupied slot
    /// AND the character count - 1, so the "last played" reading is unconfirmed. Until 2026-11-16 the default writer refused
    /// there, which halted every skip-title DSR trip of a character in another slot (Michael's MASTER, slot 6 of 7). It now
    /// writes the target as when the field does not validate (+0x49 = target - 1, the target's stamp the newest) with a
    /// warning, and the no-op on the slot that is already last still writes nothing.
    /// </summary>
    [DsrSavesFact]
    public void MakeLastPlayedWritesTheTargetWhenTheReadingIsAmbiguous()
    {
        foreach (var (label, path) in fx.Inputs)
        {
            byte[] raw = File.ReadAllBytes(path);
            var e = DsrIndep.Open(raw);
            var occ = Enumerable.Range(1, 10).Where(s => e[10].Plain[DsrIndep.Occupancy + s - 1] != 0).ToList();
            int newest = occ.MaxBy(s => BinaryPrimitives.ReadInt64LittleEndian(e[s - 1].Plain.AsSpan(DsrIndep.Stamp)));
            // A file whose +0x49 does not name the newest slot is written for the target instead
            // (MakeLastPlayedWritesTheTargetWhenTheFieldDoesNotValidate); this test is about files where it does.
            if (e[10].Plain[DsrIndep.LastSlot] != newest - 1) { log.WriteLine($"{label}: field does not validate; covered elsewhere"); continue; }
            bool discriminates = newest != occ.Max() && newest != occ.Count;
            foreach (int slot in occ)
            {
                var o = Out("lastdefault");
                var r = _wDefault.Write(path, o, new WritePlan { Game = Game.Dsr, Slot = slot, MakeLastPlayed = true });
                bool noop = slot == newest && e[10].Plain[DsrIndep.LastSlot] == slot - 1;
                if (noop) { Assert.True(r.Ok, string.Join(" | ", r.Problems)); Assert.Equal(raw, File.ReadAllBytes(o)); }
                else if (!discriminates)
                {
                    Assert.True(r.Ok, $"{label} slot {slot}: {string.Join(" | ", r.Problems)}");
                    Assert.Contains(r.Warnings, w => w.Contains("highest occupied slot", StringComparison.Ordinal) && w.Contains($"set to slot {slot}", StringComparison.Ordinal));
                    var outE = DsrIndep.Open(File.ReadAllBytes(o));
                    Assert.Equal(slot - 1, outE[10].Plain[DsrIndep.LastSlot]);
                    long St(int s) => BinaryPrimitives.ReadInt64LittleEndian(outE[s - 1].Plain.AsSpan(DsrIndep.Stamp));
                    foreach (int s in occ.Where(s => s != slot)) Assert.True(St(slot) > St(s), $"{label}: slot {slot}'s stamp is not the newest");
                }
                else { Assert.True(r.Ok, string.Join(" | ", r.Problems)); CheckOutput(raw, File.ReadAllBytes(o), new WritePlan { Game = Game.Dsr, Slot = slot, MakeLastPlayed = true }, null, label); }
            }
        }
    }

    /// <summary>
    /// USER_DATA010 +0x49 that does not name the newest-stamped slot (Michael's save since 2026-11-06: it read 0 while slot 6
    /// held the newest stamp, so every skip-title Continue loaded slot 1 and the launcher refused DSR trips): MakeLastPlayed
    /// writes the TARGET slot anyway (+0x49 = target - 1, its stamp made the newest) with the default writer; a free target
    /// slot is still refused; a field that validates behaves as before (the no-op stays a no-op).
    /// </summary>
    [DsrSavesFact]
    public void MakeLastPlayedWritesTheTargetWhenTheFieldDoesNotValidate()
    {
        foreach (var (label, path) in fx.Inputs)
        {
            byte[] raw = File.ReadAllBytes(path);
            var ents = DsrIndep.Open(raw);
            var occ = Enumerable.Range(1, 10).Where(s => ents[10].Plain[DsrIndep.Occupancy + s - 1] != 0).ToList();
            long Stamp(List<IndepEntry> e, int s) => BinaryPrimitives.ReadInt64LittleEndian(e[s - 1].Plain.AsSpan(DsrIndep.Stamp));
            int newest = occ.MaxBy(s => Stamp(ents, s));
            // An input whose field does not name the newest slot: the file as it is if it already disagrees, else a copy with
            // the field moved to another slot.
            byte[] bad = raw;
            if (ents[10].Plain[DsrIndep.LastSlot] == newest - 1)
            {
                bad = (byte[])raw.Clone();
                var m = (byte[])ents[10].Plain.Clone();
                m[DsrIndep.LastSlot] = (byte)(newest == 1 ? 1 : 0);
                DsrIndep.Encrypt(m, ents[10].Iv).CopyTo(bad, ents[10].Offset);
            }
            string inp = Path.Combine(fx.Work, $"lastbad-{Interlocked.Increment(ref _n):D5}.sl2");
            File.WriteAllBytes(inp, bad);
            int badField = DsrIndep.Open(bad)[10].Plain[DsrIndep.LastSlot];
            foreach (int target in occ)
            {
                var o = Out("lastbad");
                var r = _wDefault.Write(inp, o, new WritePlan { Game = Game.Dsr, Slot = target, MakeLastPlayed = true });
                Assert.True(r.Ok, $"{label} target {target}: {string.Join(" | ", r.Problems)}");
                Assert.Contains(r.Checks, c => c.Contains($"last-played field did not validate (read {badField}", StringComparison.Ordinal) &&
                                               c.Contains($"wrote target slot {target}", StringComparison.Ordinal));
                var outE = DsrIndep.Open(File.ReadAllBytes(o));
                Assert.Equal(target - 1, outE[10].Plain[DsrIndep.LastSlot]);
                foreach (int s in occ.Where(s => s != target)) Assert.True(Stamp(outE, target) > Stamp(outE, s), $"{label}: target {target}'s stamp is not the newest");
            }
            // A free target slot: refused, nothing written.
            int free = Enumerable.Range(1, 10).FirstOrDefault(s => !occ.Contains(s));
            if (free != 0)
            {
                var o = Out("lastfree");
                var r = _wDefault.Write(inp, o, new WritePlan { Game = Game.Dsr, Slot = free, MakeLastPlayed = true });
                Assert.False(r.Ok, $"{label}: free slot {free} accepted");
                Assert.False(File.Exists(o));
            }
            // The field validating: unchanged behaviour (the newest slot is a no-op that writes nothing new).
            if (ents[10].Plain[DsrIndep.LastSlot] == newest - 1 && occ.Count(s => Stamp(ents, s) == Stamp(ents, newest)) == 1)
            {
                var o = Out("lastgood");
                var r = _wDefault.Write(path, o, new WritePlan { Game = Game.Dsr, Slot = newest, MakeLastPlayed = true });
                Assert.True(r.Ok, string.Join(" | ", r.Problems));
                Assert.Equal(raw, File.ReadAllBytes(o));
                Assert.DoesNotContain(r.Checks, c => c.Contains("did not validate", StringComparison.Ordinal));
            }
            log.WriteLine($"{label}: field {badField}, newest slot {newest}; every occupied target written; free slot {(free == 0 ? "none" : free.ToString())} refused");
        }
    }

    /// <summary>Crafted inputs (built with the independent encoder from copies) that the writer must refuse.</summary>
    [DsrSavesFact]
    public void CraftedBadInputsAreRefused()
    {
        var (label, path) = fx.Inputs[0];
        byte[] raw = File.ReadAllBytes(path);
        var ents = DsrIndep.Open(raw);
        int slot = Enumerable.Range(1, 10).First(s => ents[10].Plain[DsrIndep.Occupancy + s - 1] != 0);
        var e = ents[slot - 1];
        var plan = new WritePlan { Game = Game.Dsr, Slot = slot, Souls = 1234 };
        var (held, _) = Identity(e.Plain);
        var cases = new List<(string What, byte[] File, WritePlan Plan)>();
        byte[] With(int entry, Action<byte[]> edit)
        {
            var copy = (byte[])raw.Clone();
            var p = (byte[])ents[entry].Plain.Clone();
            edit(p);
            DsrIndep.Encrypt(p, ents[entry].Iv).CopyTo(copy, ents[entry].Offset);
            return copy;
        }
        var md5 = (byte[])raw.Clone(); md5[e.Offset + 40] ^= 1; cases.Add(("ciphertext bit flipped (MD5)", md5, plan));
        var hdr = (byte[])raw.Clone(); hdr[e.Offset] ^= 1; cases.Add(("stored MD5 flipped", hdr, plan));
        cases.Add(("truncated", raw[..^16], plan));
        var notBnd = (byte[])raw.Clone(); notBnd[0] = (byte)'X'; cases.Add(("not BND4", notBnd, plan));
        cases.Add(("length prefix", With(slot - 1, p => p[0] = 1), plan));
        cases.Add(("names differ", With(slot - 1, p => p[DsrIndep.NameCopy] ^= 1), plan));
        cases.Add(("class byte 10", With(slot - 1, p => p[DsrIndep.Class] = 10), plan));
        cases.Add(("menu SL differs", With(10, m => m[DsrIndep.MenuRec + 400 * (slot - 1) + DsrIndep.MenuSl] ^= 1), plan));
        cases.Add(("menu earned differs", With(10, m => m[DsrIndep.MenuRec + 400 * (slot - 1) + DsrIndep.MenuEarned] ^= 1), plan));
        cases.Add(("anchor shifted", With(slot - 1, p => p[0x208] ^= 0xFF), plan));
        cases.Add(("Fists not at 64", With(slot - 1, p => p[DsrIndep.Inv + 64 * 28 + 4] ^= 1), plan));
        var items = plan with { Items = held };
        cases.Add(("counter off by one", With(slot - 1, p => p[DsrIndep.NonKey]++), items));
        cases.Add(("key counter off", With(slot - 1, p => p[DsrIndep.KeyCnt]++), items));
        cases.Add(("high-water below", With(slot - 1, p => BinaryPrimitives.WriteInt32LittleEndian(p.AsSpan(DsrIndep.HighWater), 10)), items));
        cases.Add(("order field", With(slot - 1, p => p[DsrIndep.Inv + 64 * 28 + 12] ^= 1), items));
        cases.Add(("equip pointer", With(slot - 1, p => p[DsrIndep.EquipId + 4] ^= 1), items));
        cases.Add(("quick copy", With(slot - 1, p => p[DsrIndep.QuickCopy] ^= 1), items));
        cases.Add(("record type", With(slot - 1, p => p[DsrIndep.Inv + 64 * 28 + 3] = 0x30), items));
        // "last slot byte" (+0x49 not naming the newest-stamped slot) and "stamp tie" are no longer refused: MakeLastPlayed then
        // writes the target slot (MakeLastPlayedWritesTheTargetWhenTheFieldDoesNotValidate).
        cases.Add(("stamp missing", With(slot - 1, p => p[DsrIndep.Version] = 0), plan with { MakeLastPlayed = true }));
        int i = 0;
        foreach (var (what, bytes, p) in cases)
        {
            string inp = Path.Combine(fx.Work, $"crafted-{i++}.sl2");
            File.WriteAllBytes(inp, bytes);
            var o = Out("crafted");
            var r = _w.Write(inp, o, p);
            Assert.False(r.Ok, $"crafted '{what}' was accepted");
            Assert.False(File.Exists(o));
        }
        log.WriteLine($"{cases.Count} crafted inputs refused");
    }
}

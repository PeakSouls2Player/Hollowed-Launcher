using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DSCollection.Core.Games.Ds3;
using DSCollection.Core.Migration;
using DSCollection.Core.Model;

namespace DSCollection.Core.Tests.Writers;

// Adversarial harness for Ds3SaveWriter (docs/research/write-ds3.md).
//
// Every test runs on COPIES of Michael's two DS3 saves (data/saves/DS30000.sl2 and BonfireCollection.sl2, gitignored) in a
// temp directory, for every in-use slot, and SKIPS when the saves are absent. Every output is checked twice:
//  - with the repo's reader (Ds3SaveReader), and
//  - with Ds3Indep below: an independent decoder written from docs/research/save-ds3.md (own BND4 header walk, own AES/MD5,
//    own slot walk). It does not call Ds3SaveFile, Ds3SlotLayout, Ds3Summary or the writer's helpers.
// The checks are deliberately stricter than the writer's own: a byte may only differ where the plan's fields live
// (name, stats, souls, equip blocks, inventory, quick slots, id copy, the slot's own load-screen fields, 0xFE8), everything
// else (including every section after the player data, shifted by the gaitem growth) must be identical.
//
// Iteration counts: DS3W_SCALAR (random name/stat/souls plans per slot, default 20) and DS3W_INVENTORY (random inventory
// + equip plans per slot, default 8); DS3W_SEED sets the random seed. DS3W_KEEP=1 keeps the temp directory.

public sealed class Ds3SavesFactAttribute : FactAttribute
{
    public Ds3SavesFactAttribute()
    {
        if (Ds3W.SavesDir == null) Skip = "data/saves/DS30000.sl2 and BonfireCollection.sl2 (Michael's real saves, gitignored) are not present";
    }
}

static class Ds3W
{
    public static readonly string[] SaveNames = ["DS30000.sl2", "BonfireCollection.sl2"];

    public static string? RepoRoot { get; } = FindRepoRoot();
    public static string? SavesDir { get; } =
        RepoRoot is { } r && SaveNames.All(n => File.Exists(Path.Combine(r, "data", "saves", n))) ? Path.Combine(r, "data", "saves") : null;

    static string? FindRepoRoot()
    {
        foreach (var start in new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory() })
            for (var d = new DirectoryInfo(start); d != null; d = d.Parent)
                if (File.Exists(Path.Combine(d.FullName, "DSCollection.slnx"))) return d.FullName;
        return null;
    }

    public static int Env(string name, int dflt) => int.TryParse(Environment.GetEnvironmentVariable(name), out int v) && v >= 0 ? v : dflt;
}

/// <summary>Copies the saves into a temp directory once; checks at the end that data/saves is unchanged.</summary>
public sealed class Ds3WriterFixture : IDisposable
{
    public string Work { get; }
    public string InDir { get; }
    public Dictionary<string, string> OriginalSha { get; } = new();
    public Ds3ItemNames Names { get; } = new();
    public Pools Pools { get; }

    public Ds3WriterFixture()
    {
        Work = Path.Combine(Path.GetTempPath(), $"dsc-ds3w-{Environment.ProcessId}-{Guid.NewGuid():N}");
        InDir = Path.Combine(Work, "in");
        Directory.CreateDirectory(InDir);
        Pools = new Pools(Ds3W.RepoRoot);
        if (Ds3W.SavesDir == null) return;
        foreach (var n in Ds3W.SaveNames)
        {
            string src = Path.Combine(Ds3W.SavesDir, n);
            OriginalSha[n] = Sha(src);
            File.Copy(src, Path.Combine(InDir, n));
        }
    }

    public static string Sha(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));

    public void AssertSavesUnchanged()
    {
        foreach (var (n, sha) in OriginalSha)
        {
            Assert.Equal(sha, Sha(Path.Combine(Ds3W.SavesDir!, n)));
            Assert.Equal(sha, Sha(Path.Combine(InDir, n)));
        }
    }

    public void Dispose()
    {
        if (Environment.GetEnvironmentVariable("DS3W_KEEP") == "1") return;
        try { Directory.Delete(Work, true); } catch (IOException) { }
    }
}

/// <summary>Valid item ids for random plans, read from the row-name JSON and the mod tsv files (not from the writer).</summary>
public sealed class Pools
{
    public List<int> WeaponRows = [], InfusableRows = [], Armor = [], Rings = [], Goods = [], Ammo = [];
    public List<int> ModWeapons = [];
    public List<(int Id, int Piece)> ModArmor = [];
    public HashSet<int> WeaponNamed = [];

    public Pools(string? root)
    {
        if (root == null) return;
        string dir = Path.Combine(root, "data", "ref", "rownames", "DS3", "Param Row Names", "English");
        static bool Junk(string n) => n.Length == 0 || n.Contains("Test", StringComparison.OrdinalIgnoreCase) || n.Contains("Ghost") ||
                                      n.Contains("Load") || n.Contains("ummy") || n.Contains("for PC") || n.Contains("Unused", StringComparison.OrdinalIgnoreCase);
        IEnumerable<(int Id, string Name)> Rows(string f)
        {
            string p = Path.Combine(dir, f);
            if (!File.Exists(p)) yield break;
            using var doc = JsonDocument.Parse(File.ReadAllBytes(p));
            foreach (var e in doc.RootElement.GetProperty("Entries").EnumerateArray())
            {
                string n = e.TryGetProperty("Entries", out var a) && a.GetArrayLength() > 0 ? (a[0].GetString() ?? "").Trim() : "";
                yield return (e.GetProperty("ID").GetInt32(), n);
            }
        }
        foreach (var (id, n) in Rows("EquipParamWeapon.json"))
        {
            if (n.Length > 0) WeaponNamed.Add(id);
            if (Junk(n)) continue;
            if (id is >= 400000 and < 500000) Ammo.Add(id);
            else if (id >= 1000000 && id % 10000 == 0) WeaponRows.Add(id);
        }
        InfusableRows = WeaponRows.Where(r => WeaponNamed.Contains(r + 100)).ToList();
        foreach (var (id, n) in Rows("EquipParamProtector.json"))
            if (!Junk(n) && id >= 1000000 && id < 80000000 && id % 1000 == 0 && id / 1000 % 10 <= 3) Armor.Add(id);
        foreach (var (id, n) in Rows("EquipParamAccessory.json"))
            if (!Junk(n) && id >= 20000) Rings.Add(id);
        foreach (var (id, n) in Rows("EquipParamGoods.json"))
            if (!Junk(n) && id != 94 && id is not (>= 150 and <= 211)) Goods.Add(id);
        foreach (var line in File.ReadLines(Path.Combine(root, "data", "ref", "ds2-weapon-rows.tsv")))
        {
            var c = line.Split('\t');
            if (line.StartsWith('#') || c.Length < 4 || !int.TryParse(c[1], out int r)) continue;
            if (c[3] != "UNKNOWN") ModWeapons.Add(r);
        }
        foreach (var line in File.ReadLines(Path.Combine(root, "data", "ref", "ds2-armor-rows.tsv")))
        {
            var c = line.Split('\t');
            if (line.StartsWith('#') || c.Length < 4 || !int.TryParse(c[1], out int r) || !int.TryParse(c[2], out int s)) continue;
            if (c[3] != "UNKNOWN" && !c[3].StartsWith("Balance")) ModArmor.Add((r, s));
        }
    }
}

// =====================================================================================================================
// Independent decoder (from docs/research/save-ds3.md; no repo code)
// =====================================================================================================================

static class Ds3Indep
{
    static readonly byte[] Key = Convert.FromHexString("FD464D695E69A39A10E319A7ACE8B7FA"); // DS3 save key (er-save-manager parser.py, SoulsFormats)

    public static uint U32(byte[] d, int o) => BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(o, 4));
    public static int I32(byte[] d, int o) => BinaryPrimitives.ReadInt32LittleEndian(d.AsSpan(o, 4));

    public sealed record Ent(string Name, int HeaderPos, int Offset, int Size, bool Md5Ok, byte[] Iv, byte[] Plain);

    public static List<Ent> Container(byte[] raw)
    {
        if (raw.Length < 0x40 || !raw.AsSpan(0, 4).SequenceEqual("BND4"u8)) throw new InvalidDataException("not BND4");
        int n = (int)U32(raw, 0x0C);
        long stride = BinaryPrimitives.ReadInt64LittleEndian(raw.AsSpan(0x20));
        if (stride != 0x20) throw new InvalidDataException($"entry header stride {stride}");
        var list = new List<Ent>();
        for (int i = 0; i < n; i++)
        {
            int p = 0x40 + i * 0x20;
            int size = (int)BinaryPrimitives.ReadInt64LittleEndian(raw.AsSpan(p + 8));
            int off = (int)U32(raw, p + 0x10), nameOff = (int)U32(raw, p + 0x14);
            int e = nameOff; while (raw[e] != 0 || raw[e + 1] != 0) e += 2;
            string name = Encoding.Unicode.GetString(raw, nameOff, e - nameOff);
            var blob = raw.AsSpan(off, size);
            bool md5 = MD5.HashData(blob[16..]).AsSpan().SequenceEqual(blob[..16]);
            using var aes = Aes.Create();
            aes.Key = Key;
            byte[] plain = aes.DecryptCbc(blob[32..], blob.Slice(16, 16), PaddingMode.None);
            list.Add(new Ent(name, p, off, size, md5, blob.Slice(16, 16).ToArray(), plain));
        }
        return list;
    }

    public static readonly int[] DirFields = [0x10, 0x18, 0x28, 0x30, 0x38, 0x40, 0x48, 0x50, 0x58];

    public sealed class Slot
    {
        public byte[] D = [];
        public (int Off, int Size)[] Dir = [];
        public int GStart, G, Inv, Attune, Table1, T1n, IdCopy, Storage, Quick, Extra, Gest, UsedEnd;
        public List<(int K, int Off, uint H, uint Id, bool Large)> Gaitems = [];
        public int LargeCount => Gaitems.Count(g => g.Large);

        public static Slot Parse(byte[] d)
        {
            var s = new Slot { D = d, Dir = DirFields.Select(f => ((int)U32(d, f), (int)U32(d, f + 4))).ToArray() };
            var x = s.Dir;
            if (x[0].Off != x[1].Off) throw new InvalidDataException("dir 0x10/0x18");
            if (x[1].Off + x[1].Size != x[2].Off || x[2].Off + x[2].Size != x[3].Off) throw new InvalidDataException("dir 0x18-0x30 chain");
            if (x[0].Off + x[0].Size != x[4].Off) throw new InvalidDataException("dir 0x10->0x38");
            for (int i = 4; i < 8; i++) if (x[i].Off + x[i].Size != x[i + 1].Off) throw new InvalidDataException("dir chain");
            s.UsedEnd = x[8].Off + x[8].Size;
            if (s.UsedEnd > 4 + U32(d, 0)) throw new InvalidDataException("used end past size field");
            int pgdEnd = x[1].Off + x[1].Size;
            s.GStart = x[0].Off + 4;
            int o = s.GStart;
            for (int k = 0; k < 6144; k++)
            {
                uint h = U32(d, o);
                if (h != 0 && (h & 0xFFFF) != k) throw new InvalidDataException($"gaitem {k} handle {h:X8}");
                bool large = h != 0 && (h >> 28) is 8 or 9;
                s.Gaitems.Add((k, o, h, U32(d, o + 4), large));
                o += large ? 60 : 8;
                if (o > pgdEnd) throw new InvalidDataException("gaitem past section");
            }
            s.G = o;
            s.Inv = s.G + 0x318;
            s.Attune = s.Inv + 0x8810;
            s.Quick = s.Attune + 14 * 8 + 4;
            s.Extra = s.Quick + 80 + 4;
            s.Table1 = s.Attune + 0x118;
            s.T1n = (int)U32(d, s.Table1);
            if (s.T1n > 0x10000) throw new InvalidDataException("table1 count");
            s.IdCopy = s.Table1 + 4 + 8 * s.T1n;
            s.Storage = s.IdCopy + 0x18C;
            if (!d.AsSpan(s.Storage - 0xF4, 4).SequenceEqual("FACE"u8) || U32(d, s.Storage - 0xF4 + 8) != 0xF4) throw new InvalidDataException("FACE");
            s.Gest = s.Storage + 0x8810;
            for (int k = 0; k < 41; k++)
            {
                ushort v = BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(s.Gest + 4 * k)), ord = BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(s.Gest + 4 * k + 2));
                if (ord != k || v >> 1 != k + 1) throw new InvalidDataException($"gesture {k}");
            }
            return s;
        }

        public (int Pos, uint H, uint Id, uint Q, uint Idx) Entry(int countField, int p)
        {
            int o = countField + 4 + 16 * p;
            return (p, U32(D, o), U32(D, o + 4), U32(D, o + 8), U32(D, o + 12));
        }
        public IEnumerable<(int Pos, uint H, uint Id, uint Q, uint Idx)> Held() => Enumerable.Range(0, 0x780).Select(p => Entry(Inv, p));
        public IEnumerable<(int Pos, uint H, uint Id, uint Q, uint Idx)> KeyList() => Enumerable.Range(0, 0x80).Select(p => Entry(Inv + 0x7804, p));
        public (uint Index, uint Id, uint Handle) Equip(int k) => (U32(D, G + 0x1F0 + 4 * k), U32(D, G + 0x264 + 4 * k), U32(D, G + 0x2BC + 4 * k));
        public int P(int rel) => (int)U32(D, G + rel);
        public string Name { get { var s = Encoding.Unicode.GetString(D, G + 0x78, 32); int z = s.IndexOf('\0'); return z >= 0 ? s[..z] : s; } }
    }

    public static bool IsEstus(int id) => id is >= 150 and <= 171 or >= 190 and <= 211;

    public static bool Placeholder(uint h, uint typed)
    {
        int id = (int)(typed & 0x0FFFFFFF), kind = (int)(typed >> 28);
        return h == 0xB0FFFFFF || (kind == 0 && id == 110000) || (kind == 1 && id is >= 900000 and <= 903000 && id % 1000 == 0) || (kind == 4 && id == 94);
    }

    static readonly string[] Inf = ["", "Heavy", "Sharp", "Refined", "Simple", "Crystal", "Fire", "Chaos", "Lightning", "Deep", "Dark", "Poison", "Blood", "Raw", "Blessed", "Hollow"];

    public static uint Kind(ItemCategory c) => c switch { ItemCategory.Weapon or ItemCategory.Ammo => 0u, ItemCategory.Armor => 1u, ItemCategory.Ring or ItemCategory.Other => 2u, _ => 4u };

    /// <summary>The typed id a plan item must be stored as (docs: weapon = base row + infusion*100 + level).</summary>
    public static uint StoredTyped(PlannedItem p)
    {
        int id = p.Id;
        if (Kind(p.Category) == 0 && id is not (>= 400000 and < 500000))
        {
            int baseRow = id - id % 10000, up = p.Upgrade != 0 ? p.Upgrade : id % 100;
            int inf = string.IsNullOrEmpty(p.Infusion) || p.Infusion == "Normal" ? id % 10000 / 100 : Array.FindIndex(Inf, n => n.Equals(p.Infusion, StringComparison.OrdinalIgnoreCase));
            id = baseRow + inf * 100 + up;
        }
        return (Kind(p.Category) << 28) | (uint)id;
    }

    // -----------------------------------------------------------------------------------------------------------------
    /// <summary>
    /// Full independent check of one write. Returns the list of failures (empty = pass).
    /// </summary>
    public static List<string> Check(byte[] inRaw, string outPath, WritePlan plan, WriteResult res, int? expectGrowthEntries = null)
    {
        var F = new List<string>();
        void Fail(string s) { if (F.Count < 60) F.Add(s); }
        if (!res.Ok) { Fail("write not Ok: " + string.Join(" | ", res.Problems)); return F; }
        if (!File.Exists(outPath)) { Fail("no output file"); return F; }
        byte[] outRaw = File.ReadAllBytes(outPath);
        if (outRaw.Length != inRaw.Length) { Fail($"length {outRaw.Length} != {inRaw.Length}"); return F; }

        var ci = Container(inRaw); var co = Container(outRaw);
        int headerEnd = ci.Min(e => e.Offset);
        if (!inRaw.AsSpan(0, headerEnd).SequenceEqual(outRaw.AsSpan(0, headerEnd))) Fail("BND4 header/entry table bytes changed");
        string slotName = $"USER_DATA{plan.Slot:D3}";
        var differ = new List<string>();
        for (int i = 0; i < ci.Count; i++)
        {
            var a = ci[i]; var b = co[i];
            if (a.Name != b.Name || a.Offset != b.Offset || a.Size != b.Size) Fail($"entry {i} moved/renamed");
            if (!b.Md5Ok) Fail($"{b.Name}: MD5 invalid");
            if (!a.Iv.AsSpan().SequenceEqual(b.Iv)) Fail($"{b.Name}: IV changed");
            bool same = inRaw.AsSpan(a.Offset, a.Size).SequenceEqual(outRaw.AsSpan(b.Offset, b.Size));
            if (!same) differ.Add(a.Name);
            if (!same && a.Name != slotName && a.Name != "USER_DATA010") Fail($"{a.Name} changed although the plan is for {slotName}");
        }
        // gaps between entries (padding) identical
        var sorted = ci.OrderBy(e => e.Offset).ToList();
        for (int i = 0; i < sorted.Count; i++)
        {
            int s0 = sorted[i].Offset + sorted[i].Size, s1 = i + 1 < sorted.Count ? sorted[i + 1].Offset : inRaw.Length;
            if (!inRaw.AsSpan(s0, s1 - s0).SequenceEqual(outRaw.AsSpan(s0, s1 - s0))) Fail("bytes between entries changed");
        }
        if (!differ.OrderBy(x => x).SequenceEqual(res.ChangedEntries.OrderBy(x => x), StringComparer.OrdinalIgnoreCase))
            Fail($"ChangedEntries [{string.Join(",", res.ChangedEntries)}] != entries that differ [{string.Join(",", differ)}]");

        var slotIn = ci.First(e => e.Name == slotName).Plain;
        var slotOut = co.First(e => e.Name == slotName).Plain;
        var sumIn = ci.First(e => e.Name == "USER_DATA010").Plain;
        var sumOut = co.First(e => e.Name == "USER_DATA010").Plain;
        Slot I, O;
        try { I = Slot.Parse(slotIn); O = Slot.Parse(slotOut); }
        catch (InvalidDataException ex) { Fail("independent slot walk failed: " + ex.Message); return F; }

        CheckSlotBytes(I, O, plan, expectGrowthEntries, Fail);
        CheckInventory(I, O, plan, Fail);
        CheckSummary(sumIn, sumOut, O, plan, differ.Contains(slotName), Fail);
        CheckPlanFields(I, O, plan, Fail);

        // Re-read with the repo reader too: it must accept the slot and agree with the independent decode.
        try
        {
            var file = Ds3SaveFile.Open(outPath);
            if (file.Problems.Count > 0) Fail("reader container problems: " + string.Join("; ", file.Problems));
            var ch = new Ds3SaveReader().ReadSlot(file, plan.Slot);
            if (ch == null) Fail("reader: slot free");
            else
            {
                if (ch.Name != O.Name) Fail("reader name != independent name");
                if (ch.Souls != (uint)O.P(0x64)) Fail("reader souls != independent souls");
                var mine = O.Held().Concat(O.KeyList()).Where(e => e.H != 0 && !Placeholder(e.H, e.Id)).Select(e => ((int)(e.Id & 0x0FFFFFFF), (int)e.Q)).OrderBy(x => x).ToList();
                var rd = ch.Inventory.Where(x => !x.InStorage).Select(x => (x.Id, x.Quantity)).OrderBy(x => x).ToList();
                if (!mine.SequenceEqual(rd)) Fail("reader inventory != independent inventory");
                foreach (var w in ch.Warnings.Where(w => w.Contains("differ from their gaitem") || w.Contains("do not match the held") || w.StartsWith("load-screen") || w.StartsWith("soul level")))
                    Fail("reader warning: " + w);
            }
        }
        catch (Exception ex) { Fail("reader threw: " + ex.Message); }
        return F;
    }

    static void CheckSlotBytes(Slot I, Slot O, WritePlan plan, int? expectGrowthEntries, Action<string> Fail)
    {
        byte[] a = I.D, b = O.D;
        int size = (int)U32(a, 0) + 4;
        if (U32(b, 0) != U32(a, 0)) Fail("slot size field changed");
        if (!a.AsSpan(0, 0x10).SequenceEqual(b.AsSpan(0, 0x10))) Fail("slot header 0x00-0x0F changed (version/play time)");
        if (!a.AsSpan(size).SequenceEqual(b.AsSpan(size))) Fail("AES padding after the size field changed");
        int newLarge = O.LargeCount - I.LargeCount;
        if (newLarge < 0) Fail("large gaitem entries disappeared");
        if (expectGrowthEntries is int eg && eg != newLarge) Fail($"{newLarge} new gaitem entries, expected {eg}");
        int g = newLarge * 52;
        // directory: 0x10 and 0x18 grow, every other section moves
        for (int i = 0; i < 9; i++)
        {
            var (io, isz) = I.Dir[i]; var (oo, osz) = O.Dir[i];
            bool grows = i <= 1;
            if (grows ? (oo != io || osz != isz + g) : (oo != io + g || osz != isz)) Fail($"directory 0x{DirFields[i]:X}: ({io:X},{isz:X}) -> ({oo:X},{osz:X}) with growth {g}");
        }
        if (!a.AsSpan(0x20, 8).SequenceEqual(b.AsSpan(0x20, 8))) Fail("directory pair 0x20 (not a section) changed");
        if (!a.AsSpan(0x60, I.GStart - 0x60).SequenceEqual(b.AsSpan(0x60, O.GStart - 0x60))) Fail("bytes between directory and gaitem table changed");
        // stale tail: what follows the last section is the old tail minus g bytes
        if (!a.AsSpan(I.UsedEnd, size - I.UsedEnd - g).SequenceEqual(b.AsSpan(O.UsedEnd, size - O.UsedEnd))) Fail("stale tail after the last section is not the input tail shifted by the growth");

        // gaitem table entry by entry
        for (int k = 0; k < 6144; k++)
        {
            var x = I.Gaitems[k]; var y = O.Gaitems[k];
            if (x.Large)
            {
                if (!y.Large || y.H != x.H) { Fail($"gaitem {k}: existing entry 0x{x.H:X8} replaced"); continue; }
                var ab = a.AsSpan(x.Off, 60).ToArray(); var bb = b.AsSpan(y.Off, 60).ToArray();
                if (x.Id != y.Id)
                {
                    int i0 = (int)(x.Id & 0x0FFFFFFF), i1 = (int)(y.Id & 0x0FFFFFFF);
                    if (x.Id >> 28 != 0 || y.Id >> 28 != 0 || i0 - i0 % 10000 != i1 - i1 % 10000) Fail($"gaitem {k}: id 0x{x.Id:X8} -> 0x{y.Id:X8} is not a level/infusion change");
                    BinaryPrimitives.WriteUInt32LittleEndian(ab.AsSpan(4), y.Id);
                }
                if (!ab.AsSpan().SequenceEqual(bb)) Fail($"gaitem {k}: body changed");
            }
            else if (y.Large)
            {
                if (x.H != 0 || x.Id != 0xFFFFFFFF) Fail($"gaitem {k}: a used 8-byte entry (0x{x.H:X8}) became a weapon/armour entry");
                uint want = ((y.Id >> 28) == 0 ? 0x80000000u : 0x90000000u) | 0x00800000u | (uint)k;
                if ((y.Id >> 28) > 1 || y.H != want) Fail($"gaitem {k}: new handle 0x{y.H:X8} id 0x{y.Id:X8} (expected 0x{want:X8})");
                if (U32(b, y.Off + 12) != 0 || U32(b, y.Off + 16) != 1) Fail($"gaitem {k}: new entry +0x0C/+0x10 not 0/1");
                for (int j = 0; j < 5; j++) if (U32(b, y.Off + 20 + 8 * j) != 0x80000000 || U32(b, y.Off + 24 + 8 * j) != 0) Fail($"gaitem {k}: gem slot {j} not empty");
            }
            else if (!a.AsSpan(x.Off, 8).SequenceEqual(b.AsSpan(y.Off, 8))) Fail($"gaitem {k}: 8-byte entry changed");
        }

        // everything from the gaitem end to the end of the last section, compared at the same G-relative offset
        bool items = plan.Items != null;
        var allowed = new List<(int From, int To, string What)>();
        if (plan.Stats != null) { allowed.Add((O.G + 0x34, O.G + 0x54, "stats")); allowed.Add((O.G + 0x5C, O.G + 0x64, "VIT/SL")); allowed.Add((O.G + 0x14, O.G + 0x20, "FP (current, max, base max) for a new ATN"));
            // be28c54: HP and stamina (current, max, base max) follow a new Vigor / Endurance; CheckPlanFields checks the values
            allowed.Add((O.G + 0x08, O.G + 0x14, "HP for a new Vigor")); allowed.Add((O.G + 0x24, O.G + 0x30, "stamina for a new Endurance")); }
        if (plan.Souls != null) allowed.Add((O.G + 0x64, O.G + 0x68, "souls"));
        if (plan.Name != null) allowed.Add((O.G + 0x78, O.G + 0x9A, "name"));
        if (items)
        {
            allowed.Add((O.G + 0x1F0, O.G + 0x318, "equip blocks"));
            allowed.Add((O.Inv, O.Inv + 0x8810, "inventory"));
            allowed.Add((O.Quick, O.Quick + 80, "quick slots"));
            allowed.Add((O.IdCopy, O.IdCopy + 4 * 32, "id copy (equip + quick)"));
        }
        if (plan.Attuned is { } att)
        {
            allowed.Add((O.Attune, O.Attune + 14 * 8 + 4, "attunement"));
            // independent decode: (id, FFFFFFFF) packed from the first, then (FFFFFFFF, 0), then the selected record
            for (int k = 0; k < 14; k++)
            {
                uint id = U32(b, O.Attune + 8 * k), tail = U32(b, O.Attune + 8 * k + 4);
                bool ok = k < att.Count ? id == (uint)att[k] && tail == 0xFFFFFFFF : id == 0xFFFFFFFF && tail == 0;
                if (!ok) Fail($"attunement record {k}: (0x{id:X}, 0x{tail:X})");
            }
            int sel = (int)U32(b, O.Attune + 14 * 8), selIn = (int)U32(a, I.Attune + 14 * 8);
            int want = att.Count == 0 ? -1 : selIn >= 0 && selIn < att.Count ? selIn : 0;
            if (sel != want) Fail($"selected attunement record {sel}, expected {want}");
        }
        if (O.UsedEnd - O.G != I.UsedEnd - I.G) Fail("player data length changed");
        int bad = 0;
        for (int q = O.G; q < O.UsedEnd; q++)
        {
            if (b[q] == a[q - g]) continue;
            if (allowed.Any(r => q >= r.From && q < r.To)) continue;
            if (bad++ < 3) Fail($"slot byte G+0x{q - O.G:X} (out 0x{q:X}) changed outside the planned fields");
        }
        if (bad > 3) Fail($"... {bad} bytes changed outside the planned fields");
    }

    static void CheckInventory(Slot I, Slot O, WritePlan plan, Action<string> Fail)
    {
        byte[] d = O.D;
        var large = O.Gaitems.Where(x => x.Large).ToDictionary(x => x.H, x => x.Id);
        uint TypeOf(uint typed) => (typed >> 28) switch { 0 => 0x80000000u, 1 => 0x90000000u, 2 => 0xA0000000u, 4 => 0xB0000000u, _ => 1u };
        var handles = new HashSet<uint>();
        int nonEmpty = 0, maxIdx = 0;
        foreach (var e in O.Held())
        {
            if (e.H == 0)
            {
                if (e.Id != 0xFFFFFFFF || e.Q != 0) Fail($"held {e.Pos}: empty entry not (0, FFFFFFFF, 0)");
                if (e.Idx != 0 && e.Idx != 0x80 + (uint)e.Pos) Fail($"held {e.Pos}: empty entry index 0x{e.Idx:X} is neither 0 nor 0x80+pos (the two patterns the game leaves)");
                continue;
            }
            nonEmpty++;
            if ((e.Idx & 0xFFF) != 0x80 + e.Pos) Fail($"held {e.Pos}: index 0x{e.Idx:X} not 0x80+pos");
            maxIdx = Math.Max(maxIdx, 0x80 + e.Pos);
            if (e.H == 0xB0FFFFFF) continue;
            if ((e.H & 0xF0000000) != TypeOf(e.Id)) Fail($"held {e.Pos}: handle 0x{e.H:X8} type != id 0x{e.Id:X8} type");
            if ((e.Id >> 28) is 0 or 1)
            {
                if (!large.TryGetValue(e.H, out var gid) || gid != e.Id) Fail($"held {e.Pos}: handle 0x{e.H:X8} has no gaitem entry with id 0x{e.Id:X8}");
                if (!handles.Add(e.H)) Fail($"held {e.Pos}: handle 0x{e.H:X8} used twice");
                if (e.Q != 1 && !((e.Id & 0x0FFFFFFF) is >= 400000 and < 500000)) Fail($"held {e.Pos}: weapon/armour quantity {e.Q}");
            }
            else
            {
                if (e.H != (TypeOf(e.Id) | (e.Id & 0x0FFFFFFF))) Fail($"held {e.Pos}: goods/ring handle 0x{e.H:X8} != type | id");
                if (!handles.Add(e.H)) Fail($"held {e.Pos}: goods/ring 0x{e.Id:X8} listed twice");
            }
            if (e.Q is 0 or > 99) Fail($"held {e.Pos}: quantity {e.Q}");
        }
        int keyNon = 0;
        foreach (var e in O.KeyList())
        {
            if (e.H == 0) { if (e.Id != 0xFFFFFFFF || e.Q != 0 || e.Idx != 0) Fail($"key {e.Pos}: empty entry not (0, FFFFFFFF, 0, 0)"); continue; }
            keyNon++;
            if ((e.Idx & 0xFFF) != e.Pos) Fail($"key {e.Pos}: index 0x{e.Idx:X} low bits != position");
            if ((e.Id >> 28) != 4 || e.H != (0xB0000000 | (e.Id & 0x0FFFFFFF))) Fail($"key {e.Pos}: not a goods entry");
            if (!handles.Add(e.H)) Fail($"key {e.Pos}: goods 0x{e.Id:X8} also held elsewhere");
        }
        int inNon = I.Held().Count(e => e.H != 0);
        if ((int)U32(d, O.Inv) - nonEmpty != (int)U32(I.D, I.Inv) - inNon) Fail($"held count {U32(d, O.Inv)} with {nonEmpty} entries breaks count - entries = {(int)U32(I.D, I.Inv) - inNon}");
        if (U32(d, O.Inv + 0x7804) != keyNon) Fail($"key count {U32(d, O.Inv + 0x7804)} != {keyNon}");
        uint last = U32(d, O.Inv + 0x880C);
        if (last < maxIdx || last < U32(I.D, I.Inv + 0x880C)) Fail($"last index 0x{last:X} below max 0x{maxIdx:X} or below the input's");
        if (U32(d, O.Inv + 0x8008) != 0) Fail("third list count not 0");

        // equip slots: (index, id, handle) + typed copy all agree with one held common entry
        var byIdx = O.Held().Where(e => e.H != 0).ToDictionary(e => 0x80u + (uint)e.Pos);
        var seen = new Dictionary<uint, int>();
        for (int k = 0; k < 22; k++)
        {
            var (idx, id, h) = O.Equip(k);
            uint copy = U32(d, O.IdCopy + 4 * k);
            if (idx == 0xFFFFFFFF)
            {
                if (id != 0xFFFFFFFF || h != 0 || copy != 0xFFFFFFFF) Fail($"equip {k}: empty slot not (FFFFFFFF, FFFFFFFF, 0) + copy FFFFFFFF");
                if (k is >= 0 and <= 5 or >= 12 and <= 15) Fail($"equip {k}: hand/armour slot empty (the game always points them at Fists/bare armour)");
                continue;
            }
            if (!byIdx.TryGetValue(idx, out var e)) { Fail($"equip {k}: index 0x{idx:X} points at no held entry"); continue; }
            if (e.H != h || (e.Id & 0x0FFFFFFF) != id || copy != e.Id) Fail($"equip {k}: triple/copy disagree with held entry {e.Pos}");
            if (seen.TryGetValue(idx, out int other)) Fail($"equip {k}: same entry as slot {other}");
            seen[idx] = k;
            int iid = (int)(e.Id & 0x0FFFFFFF), kind = (int)(e.Id >> 28);
            bool ammo = iid is >= 400000 and < 500000;
            bool fits = k switch
            {
                <= 5 => kind == 0 && !ammo,
                <= 9 => kind == 0 && ammo,
                >= 12 and <= 15 => kind == 1,
                >= 17 and <= 20 => kind == 2 && iid >= 20000,
                21 => kind == 2 && iid < 20000,
                _ => true,
            };
            if (!fits) Fail($"equip {k}: 0x{e.Id:X8} does not fit the slot");
        }
        var ringIds = Enumerable.Range(17, 4).Select(k => O.Equip(k).Id).Where(x => x != 0xFFFFFFFF).ToList();
        if (ringIds.Distinct().Count() != ringIds.Count) Fail("one ring id worn twice");
        // quick slots and extra records
        for (int k = 0; k < 10; k++)
        {
            uint h = U32(d, O.Quick + 8 * k), idx = U32(d, O.Quick + 8 * k + 4), copy = U32(d, O.IdCopy + 88 + 4 * k);
            if (h == 0) { if (idx != 0xFFFFFFFF || copy != 0xFFFFFFFF) Fail($"quick {k}: empty record not (0, FFFFFFFF) + copy FFFFFFFF"); continue; }
            // Observed (DS30000 slot 0): after the Knight drank the last charge, the entry and the id copy read Estus 150
            // (empty flask) while the quick record kept the handle of 151 (full flask). So for Estus the record's handle may
            // be the other id of the same flask level; everywhere else it equals the entry's handle.
            bool HandleOk(uint entryH) => entryH == h || (IsEstus((int)(entryH & 0xFFFFFF)) && (entryH ^ 1) == h);
            if (!byIdx.TryGetValue(idx, out var e) || !HandleOk(e.H) || e.Id != copy) Fail($"quick {k}: does not point at a held entry with the same handle/id");
        }
        for (int k = 0; k < 6; k++)
        {
            uint h = U32(d, O.Extra + 8 * k), idx = U32(d, O.Extra + 8 * k + 4);
            if (h != 0 && (!byIdx.TryGetValue(idx, out var e) || e.H != h)) Fail($"extra record {k}: points at no held entry with handle 0x{h:X8}");
        }
        // placeholders of the input are all still there
        foreach (var e in I.Held().Concat(I.KeyList()).Where(e => e.H != 0 && Placeholder(e.H, e.Id)))
        {
            var o = O.Entry(I.KeyList().Contains(e) ? O.Inv + 0x7804 : O.Inv, e.Pos);
            if (o.H != e.H || o.Id != e.Id) Fail($"placeholder entry 0x{e.Id:X8} at {e.Pos} removed");
        }
    }

    static void CheckSummary(byte[] a, byte[] b, Slot O, WritePlan plan, bool slotChanged, Action<string> Fail)
    {
        int e = 0x10A2 + 0x22A * plan.Slot;
        var allowed = new List<(int, int)>();
        if (slotChanged || plan.MakeLastPlayed)
            allowed.AddRange([(e, e + 0x22), (e + 0x22, e + 0x2E), (e + 0x152, e + 0x1AA + 88)]);
        if (plan.MakeLastPlayed) allowed.Add((0xFE8, 0xFEC));
        for (int q = 0; q < a.Length; q++)
            if (a[q] != b[q] && !allowed.Any(r => q >= r.Item1 && q < r.Item2)) { Fail($"USER_DATA010 byte 0x{q:X} changed outside the slot's name/level/time/SM/equip fields and 0xFE8"); break; }
        if (plan.MakeLastPlayed && I32(b, 0xFE8) != plan.Slot) Fail($"0xFE8 = {I32(b, 0xFE8)}, not {plan.Slot}");
        if (!plan.MakeLastPlayed && I32(b, 0xFE8) != I32(a, 0xFE8)) Fail("0xFE8 changed without MakeLastPlayed");
        if (b[0x1098 + plan.Slot] != 1) Fail("slot no longer in use on the load screen");
        if (!slotChanged && !plan.MakeLastPlayed) return;
        if (!b.AsSpan(e, 34).SequenceEqual(O.D.AsSpan(O.G + 0x78, 34))) Fail("summary name != slot name bytes");
        if (U32(b, e + 0x22) != U32(O.D, O.G + 0x60)) Fail("summary level != slot SL");
        if (U32(b, e + 0x26) != U32(O.D, 0x0C) / 1000) Fail("summary play time != slot ms / 1000");
        if (U32(b, e + 0x2A) != U32(O.D, O.G + 0x68)) Fail("summary soul memory != slot");
        for (int k = 0; k < 22; k++)
        {
            var (_, id, h) = O.Equip(k);
            if (U32(b, e + 0x1AA + 4 * k) != id) Fail($"summary equip id {k} != slot");
            uint typed = id == 0xFFFFFFFF ? 0 : (h & 0xF0000000) | (id & 0x7FFFFF);
            if (U32(b, e + 0x152 + 4 * k) != typed) Fail($"summary typed equip id {k} != formula");
        }
    }

    static void CheckPlanFields(Slot I, Slot O, WritePlan plan, Action<string> Fail)
    {
        if (plan.Name != null && O.Name != plan.Name) Fail($"name '{O.Name}' != '{plan.Name}'");
        int[] rel = [0x34, 0x38, 0x3C, 0x5C, 0x40, 0x44, 0x48, 0x4C, 0x50]; // VGR ATN END VIT STR DEX INT FTH LCK
        var stats = rel.Select(O.P).ToArray();
        if (plan.Stats != null && !stats.SequenceEqual(plan.Stats)) Fail($"stats {string.Join(" ", stats)} != plan");
        // FP: set from Ds3Fp when ATN changed (DS3 keeps the saved max FP), else untouched
        int atnIn = I.P(0x38), atnOut = stats[1];
        int[] fpOut = [O.P(0x14), O.P(0x18), O.P(0x1C)], fpIn = [I.P(0x14), I.P(0x18), I.P(0x1C)];
        if (atnOut != atnIn && fpOut.Any(v => v != DSCollection.Core.Games.Ds3.Ds3Fp.MaxFp(atnOut))) Fail($"FP {string.Join("/", fpOut)} != Ds3Fp({atnOut}) {DSCollection.Core.Games.Ds3.Ds3Fp.MaxFp(atnOut)}");
        if (atnOut == atnIn && !fpOut.SequenceEqual(fpIn)) Fail("FP changed without an ATN change");
        // HP and stamina: set from Ds3HpStamina when Vigor / Endurance changed (DS3 keeps the saved maxima), else untouched
        int vgrIn = I.P(0x34), vgrOut = stats[0], endIn = I.P(0x3C), endOut = stats[2];
        int[] hpOut = [O.P(0x08), O.P(0x0C), O.P(0x10)], hpIn = [I.P(0x08), I.P(0x0C), I.P(0x10)];
        int[] stOut = [O.P(0x24), O.P(0x28), O.P(0x2C)], stIn = [I.P(0x24), I.P(0x28), I.P(0x2C)];
        if (vgrOut != vgrIn && hpOut.Any(v => v != DSCollection.Core.Games.Ds3.Ds3HpStamina.MaxHp(vgrOut))) Fail($"HP {string.Join("/", hpOut)} != Ds3HpStamina({vgrOut})");
        if (vgrOut == vgrIn && !hpOut.SequenceEqual(hpIn)) Fail("HP changed without a Vigor change");
        if (endOut != endIn && stOut.Any(v => v != DSCollection.Core.Games.Ds3.Ds3HpStamina.MaxStamina(endOut))) Fail($"stamina {string.Join("/", stOut)} != Ds3HpStamina({endOut})");
        if (endOut == endIn && !stOut.SequenceEqual(stIn)) Fail("stamina changed without an Endurance change");
        if (O.P(0x60) != stats.Sum() - 89) Fail($"SL {O.P(0x60)} != sum - 89");
        if (plan.SoulLevel is int sl && O.P(0x60) != sl) Fail("SL != plan");
        if (plan.Souls is long s && (uint)O.P(0x64) != s) Fail("souls != plan");
        if (O.P(0x68) != I.P(0x68)) Fail("soul memory changed");
        if (plan.Items == null) return;

        // inventory multiset = plan + extra-record items the plan leaves out
        var outItems = O.Held().Concat(O.KeyList()).Where(e => e.H != 0 && !Placeholder(e.H, e.Id)).Select(e => (e.Id, e.Q)).ToList();
        var want = plan.Items.Select(p => (Id: StoredTyped(p), Q: (uint)p.Quantity)).ToList();
        var planIds = want.Select(w => w.Id).ToList();
        for (int k = 0; k < 6; k++)
        {
            uint h = U32(I.D, I.Extra + 8 * k), idx = U32(I.D, I.Extra + 8 * k + 4);
            if (h == 0) continue;
            var e = I.Held().First(x => x.H != 0 && 0x80u + (uint)x.Pos == idx);
            if (!planIds.Remove(e.Id)) want.Add((e.Id, e.Q));
        }
        var A = outItems.OrderBy(x => x).ToList(); var B = want.OrderBy(x => x).ToList();
        if (!A.SequenceEqual(B)) Fail($"inventory != plan: extra [{string.Join(",", A.Except(B).Take(4).Select(x => $"{x.Id:X8}x{x.Q}"))}] missing [{string.Join(",", B.Except(A).Take(4).Select(x => $"{x.Id:X8}x{x.Q}"))}]");

        // equipment
        var held = O.Held().Where(e => e.H != 0).ToDictionary(e => 0x80u + (uint)e.Pos);
        uint? EquippedTyped(int k) { var (idx, _, _) = O.Equip(k); return idx == 0xFFFFFFFF ? null : held.TryGetValue(idx, out var e) ? e.Id : null; }
        if (plan.Equipped is { } lo)
        {
            uint? T(int? i) => i is int x ? StoredTyped(plan.Items[x]) : null;
            void Exp(int k, uint? want, uint placeholder)
            {
                var got = EquippedTyped(k);
                if (got != (want ?? (placeholder == 0 ? null : placeholder))) Fail($"equip {k}: 0x{got:X8} != planned 0x{want:X8}");
            }
            for (int j = 0; j < 3; j++) { Exp(1 + 2 * j, T(j < lo.RightHand.Length ? lo.RightHand[j] : null), 110000); Exp(2 * j, T(j < lo.LeftHand.Length ? lo.LeftHand[j] : null), 110000); }
            Exp(12, T(lo.Head), 0x10000000 | 900000); Exp(13, T(lo.Chest), 0x10000000 | 901000);
            Exp(14, T(lo.Hands), 0x10000000 | 902000); Exp(15, T(lo.Legs), 0x10000000 | 903000);
            for (int j = 0; j < 4; j++) Exp(17 + j, T(j < lo.Rings.Length ? lo.Rings[j] : null), 0);
        }
        else
        {
            // slots keep their entry (same handle) unless the plan removed it
            var outHandles = O.Held().Where(e => e.H != 0).Select(e => e.H).ToHashSet();
            for (int k = 0; k < 22; k++)
            {
                var (ii, _, ih) = I.Equip(k); var (oi, _, oh) = O.Equip(k);
                if (ii == 0xFFFFFFFF) { if (oi != 0xFFFFFFFF) Fail($"equip {k}: filled although the plan has no loadout"); continue; }
                if (outHandles.Contains(ih) && oh != ih) Fail($"equip {k}: kept item moved out of its slot");
            }
        }
    }
}

// =====================================================================================================================
// Tests
// =====================================================================================================================

[CollectionDefinition("ds3-writer", DisableParallelization = true)]
public sealed class Ds3WriterCollection;

[Collection("ds3-writer")]
public sealed class Ds3WriterTests(Ds3WriterFixture fx) : IClassFixture<Ds3WriterFixture>
{
    static readonly int Seed = Ds3W.Env("DS3W_SEED", 20261029);

    IEnumerable<(string Save, string Path, int Slot)> Slots()
    {
        foreach (var n in Ds3W.SaveNames)
        {
            string p = Path.Combine(fx.InDir, n);
            foreach (var c in new Ds3SaveReader().Read(p)) yield return (n, p, c.Slot);
        }
    }

    string Out(string tag) => Path.Combine(fx.Work, "out", $"{tag}-{Guid.NewGuid():N}.sl2");

    static List<PlannedItem> Current(GameCharacter c) =>
        c.Inventory.Where(i => !i.InStorage).Select(i => new PlannedItem(i.Category, i.Id, i.Quantity, i.Upgrade, i.Infusion)).ToList();

    static PlannedLoadout CurrentLoadout(GameCharacter c, List<PlannedItem> items)
    {
        var used = new HashSet<int>();
        int? Find(int? id) { if (id is not int x) return null; for (int i = 0; i < items.Count; i++) if (items[i].Id == x && used.Add(i)) return i; return null; }
        var e = c.Equipped!;
        return new PlannedLoadout(e.RightHand.Select(Find).ToArray(), e.LeftHand.Select(Find).ToArray(), Find(e.Head), Find(e.Chest), Find(e.Hands), Find(e.Legs), e.Rings.Select(Find).ToArray());
    }

    GameCharacter Read(string path, int slot) => new Ds3SaveReader().ReadSlot(Ds3SaveFile.Open(path), slot)!;

    (WriteResult Res, List<string> Fail) Run(string input, WritePlan plan, string tag, Ds3WriterOptions? opt = null, int? growth = null)
    {
        string o = Out(tag);
        var res = new Ds3SaveWriter(fx.Names, opt).Write(input, o, plan);
        var fail = Ds3Indep.Check(File.ReadAllBytes(input), o, plan, res, growth);
        return (res, fail);
    }

    static void AssertAll(List<string> failures, int runs)
    {
        Assert.True(failures.Count == 0, $"{failures.Count} failure(s) in {runs} write(s):\n" + string.Join("\n", failures.Take(40)));
    }

    // ---------------------------------------------------------------------------------------------------------------
    // run 22 (2026-11-15): earlier writes left weapons / armour at the fallback durability 1 and DS3 drew its "about to break"
    // crack over each. A kept gaitem at exactly 1 gets the param's full durability back; the other bytes stay as they were.
    [Ds3SavesFact]
    public void Kept_weapon_at_durability_1_gets_its_full_durability_back()
    {
        var table = Ds3ParamTables.Default;
        if (table == null) return; // no DS3 regulation (Bonfire build or install) to read durabilities from
        int tried = 0;
        foreach (var (save, path, slot) in Slots())
        {
            var file = Ds3SaveFile.Open(path);
            var plain = (byte[])file.Slot(slot)!.Clone();
            var L = Ds3SlotLayout.Parse(plain);
            // a held weapon whose gaitem holds the param's full durability
            var offs = new Dictionary<uint, int>(); int o = L.GaitemStart;
            for (int k = 0; k < Ds3SlotLayout.GaitemCount; k++)
            {
                uint h = Ds3SlotLayout.U32(plain, o); bool large = h != 0 && (h & 0xF0000000) is 0x80000000 or 0x90000000;
                if (large) offs[h] = o;
                o += large ? Ds3SlotLayout.GaitemLarge : Ds3SlotLayout.GaitemSmall;
            }
            var pick = L.Entries(Ds3ItemList.Held).Where(e => (e.Handle & 0xF0000000) == 0x80000000 && offs.ContainsKey(e.Handle))
                .Select(e => (e, full: table!.Durability.GetValueOrDefault(e.Id - e.Id % 10000)))
                .FirstOrDefault(x => x.full > 1 && Ds3SlotLayout.U32(plain, offs[x.e.Handle] + 8) == (uint)x.full);
            if (pick.full == 0) continue;
            tried++;
            int at = offs[pick.e.Handle] + 8;
            BitConverter.TryWriteBytes(plain.AsSpan(at), 1u);
            var raw = file.RawCopy();
            var (loc, size) = file.EntryLocation(Ds3SaveFile.SlotEntry(slot))!.Value;
            var enc = Ds3SaveFile.EncryptEntry(plain, raw.AsSpan((int)loc + 16, 16));
            Assert.Equal(size, enc.Length);
            enc.CopyTo(raw, loc);
            string input = Path.Combine(fx.Work, $"dur1-{save}-{slot}-{Guid.NewGuid():N}.sl2");
            File.WriteAllBytes(input, raw);

            var c = Read(input, slot);
            var cur = Current(c);
            string output = Out("dur1");
            var res = new Ds3SaveWriter(fx.Names).Write(input, output, new WritePlan { Game = Game.Ds3, Slot = slot, Items = cur, Equipped = CurrentLoadout(c, cur) });
            Assert.True(res.Ok, string.Join("; ", res.Problems));
            var outPlain = Ds3SaveFile.Open(output).Slot(slot)!;
            Assert.Equal((uint)pick.full, Ds3SlotLayout.U32(outPlain, at));
            // everything else is the input's (the gaitem table did not move: no new entries)
            var diff = Enumerable.Range(0, plain.Length).Where(i => plain[i] != outPlain[i]).ToList();
            Assert.True(diff.All(i => i >= at && i < at + 4), $"{save} slot {slot}: bytes changed outside the durability: {string.Join(", ", diff.Take(10).Select(i => $"0x{i:X}"))}");
            if (tried >= 2) break;
        }
        Assert.True(tried > 0, "no held weapon at full durability found in the saves");
    }
    // ---------------------------------------------------------------------------------------------------------------
    [Ds3SavesFact]
    public void NoOp_Identity_And_Shuffled_Identity_Are_Byte_Identical()
    {
        var fails = new List<string>(); int runs = 0;
        var rng = new Random(Seed);
        foreach (var (save, path, slot) in Slots())
        {
            var c = Read(path, slot);
            var cur = Current(c);
            var shuffled = cur.OrderBy(_ => rng.Next()).ToList();
            var plans = new (string, WritePlan)[]
            {
                ("noop", new WritePlan { Game = Game.Ds3, Slot = slot }),
                ("identity", new WritePlan { Game = Game.Ds3, Slot = slot, Name = c.Name, Stats = c.Stats.Select(s => s.Value).ToList(), SoulLevel = c.SoulLevel, Souls = c.Souls, Items = cur, Equipped = CurrentLoadout(c, cur) }),
                ("shuffled", new WritePlan { Game = Game.Ds3, Slot = slot, Items = shuffled, Equipped = CurrentLoadout(c, shuffled) }),
            };
            foreach (var (tag, plan) in plans)
            {
                runs++;
                var (res, f) = Run(path, plan, $"{save}-{slot}-{tag}");
                fails.AddRange(f.Select(x => $"{save} slot {slot} {tag}: {x}"));
                if (res.Ok && !File.ReadAllBytes(path).AsSpan().SequenceEqual(File.ReadAllBytes(res.OutputPath)))
                    fails.Add($"{save} slot {slot} {tag}: output not byte-identical");
                if (res.ChangedEntries.Count != 0) fails.Add($"{save} slot {slot} {tag}: ChangedEntries not empty");
            }
        }
        AssertAll(fails, runs);
        fx.AssertSavesUnchanged();
    }

    static string RandomName(Random r)
    {
        const string pool = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789 -_.'!éßñÆøЖжあいう火の騎士";
        int n = r.Next(1, 17);
        var sb = new StringBuilder();
        for (int i = 0; i < n; i++) sb.Append(pool[r.Next(pool.Length)]);
        string s = sb.ToString();
        return s.Trim().Length == 0 ? "X" : s;
    }

    [Ds3SavesFact]
    public void Random_Name_Stats_Souls_Plans()
    {
        int per = Ds3W.Env("DS3W_SCALAR", 20);
        var fails = new List<string>(); int runs = 0;
        var rng = new Random(Seed + 1);
        foreach (var (save, path, slot) in Slots())
            for (int i = 0; i < per; i++)
            {
                int[] st = Enumerable.Range(0, 9).Select(_ => rng.Next(4) == 0 ? rng.Next(1, 100) : rng.Next(5, 40)).ToArray();
                var plan = new WritePlan
                {
                    Game = Game.Ds3, Slot = slot,
                    Name = rng.Next(3) > 0 ? RandomName(rng) : null,
                    Stats = rng.Next(4) > 0 ? st : null,
                    Souls = rng.Next(3) > 0 ? (rng.Next(5) == 0 ? (rng.Next(2) == 0 ? 0 : 999_999_999) : rng.Next(0, 2_000_000)) : null,
                    MakeLastPlayed = rng.Next(4) == 0,
                };
                if (plan.Stats != null && rng.Next(2) == 0) plan = plan with { SoulLevel = st.Sum() - 89 };
                runs++;
                var (res, f) = Run(path, plan, $"{save}-{slot}-scalar{i}");
                fails.AddRange(f.Select(x => $"{save} slot {slot} scalar {i}: {x}"));
                if (res.Ok) File.Delete(res.OutputPath);
            }
        AssertAll(fails, runs);
        fx.AssertSavesUnchanged();
    }

    // ---------------------------------------------------------------------------------------------------------------
    PlannedItem RandomNew(Random r, bool mod)
    {
        var P = fx.Pools;
        switch (r.Next(mod ? 7 : 5))
        {
            case 0:
            {
                if (r.Next(3) == 0 && P.InfusableRows.Count > 0)
                    return new PlannedItem(ItemCategory.Weapon, P.InfusableRows[r.Next(P.InfusableRows.Count)], 1, r.Next(0, 6), new[] { "Heavy", "Sharp", "Refined", "Crystal", "Fire", "Dark" }[r.Next(6)]);
                return new PlannedItem(ItemCategory.Weapon, P.WeaponRows[r.Next(P.WeaponRows.Count)], 1, r.Next(0, 6));
            }
            case 1: return new PlannedItem(ItemCategory.Armor, P.Armor[r.Next(P.Armor.Count)], 1);
            case 2: return new PlannedItem(ItemCategory.Ring, P.Rings[r.Next(P.Rings.Count)], 1);
            case 3: return new PlannedItem(ItemCategory.Goods, P.Goods[r.Next(P.Goods.Count)], r.Next(4) == 0 ? 99 : r.Next(1, 6));
            case 4: return new PlannedItem(ItemCategory.Ammo, P.Ammo[r.Next(P.Ammo.Count)], r.Next(1, 100));
            case 5: return new PlannedItem(ItemCategory.Weapon, P.ModWeapons[r.Next(P.ModWeapons.Count)], 1, r.Next(0, 6));
            default: { var a = P.ModArmor[r.Next(P.ModArmor.Count)]; return new PlannedItem(ItemCategory.Armor, a.Id, 1); }
        }
    }

    int ArmorPiece(PlannedItem p) => fx.Pools.ModArmor.Any(a => a.Id == p.Id) ? fx.Pools.ModArmor.First(a => a.Id == p.Id).Piece : p.Id / 1000 % 10;

    PlannedLoadout RandomLoadout(Random r, List<PlannedItem> items)
    {
        var used = new HashSet<int>();
        int? Pick(Func<PlannedItem, bool> ok)
        {
            if (r.Next(4) == 0) return null;
            var c = Enumerable.Range(0, items.Count).Where(i => !used.Contains(i) && ok(items[i])).ToList();
            if (c.Count == 0) return null;
            int x = c[r.Next(c.Count)]; used.Add(x); return x;
        }
        bool Hand(PlannedItem p) => p.Category == ItemCategory.Weapon;
        var rh = Enumerable.Range(0, r.Next(0, 4)).Select(_ => Pick(Hand)).ToArray();
        var lh = Enumerable.Range(0, r.Next(0, 4)).Select(_ => Pick(Hand)).ToArray();
        int? Arm(int piece) => Pick(p => p.Category == ItemCategory.Armor && ArmorPiece(p) == piece);
        var head = Arm(0); var chest = Arm(1); var hands = Arm(2); var legs = Arm(3);
        var ringIds = new HashSet<int>();
        var rings = Enumerable.Range(0, r.Next(0, 5)).Select(_ => Pick(p => p.Category == ItemCategory.Ring && !ringIds.Contains(p.Id)) is int x && ringIds.Add(items[x].Id) ? x : (int?)null).ToArray();
        return new PlannedLoadout(rh, lh, head, chest, hands, legs, rings);
    }

    List<PlannedItem> RandomInventory(Random r, List<PlannedItem> cur, bool mod, int adds)
    {
        var list = new List<PlannedItem>();
        foreach (var it in cur)
        {
            int roll = r.Next(10);
            if (roll == 0) continue; // remove
            if (roll == 1 && it.Category is ItemCategory.Goods or ItemCategory.Ammo) { list.Add(it with { Quantity = r.Next(1, 100) }); continue; }
            if (roll == 2 && it.Category == ItemCategory.Weapon && it.Id < 40000000) { list.Add(it with { Upgrade = r.Next(0, 6), Id = it.Id - it.Id % 100 }); continue; }
            list.Add(it);
        }
        for (int i = 0; i < adds; i++)
        {
            var n = RandomNew(r, mod);
            if (n.Category is ItemCategory.Goods or ItemCategory.Ammo or ItemCategory.Ring && list.Any(x => Ds3Indep.Kind(x.Category) == Ds3Indep.Kind(n.Category) && x.Id == n.Id)) continue;
            list.Add(n);
        }
        return list.OrderBy(_ => r.Next()).ToList();
    }

    [Ds3SavesFact]
    public void Random_Inventory_And_Equip_Plans_Chained()
    {
        int per = Ds3W.Env("DS3W_INVENTORY", 8);
        var fails = new List<string>(); int runs = 0;
        var rng = new Random(Seed + 2);
        foreach (var (save, path, slot) in Slots())
        {
            bool mod = save != "DS30000.sl2";
            string input = path;
            for (int i = 0; i < per; i++)
            {
                var c = Read(input, slot);
                var items = RandomInventory(rng, Current(c), mod, rng.Next(0, 25));
                var plan = new WritePlan { Game = Game.Ds3, Slot = slot, Items = items, Equipped = rng.Next(5) > 0 ? RandomLoadout(rng, items) : null, MakeLastPlayed = rng.Next(3) == 0 };
                if (rng.Next(3) == 0) plan = plan with { Stats = c.Stats.Select(s => Math.Min(99, s.Value + rng.Next(0, 5))).ToList(), Souls = rng.Next(0, 100000) };
                runs++;
                var (res, f) = Run(input, plan, $"{save}-{slot}-inv{i}");
                fails.AddRange(f.Select(x => $"{save} slot {slot} inventory {i}: {x}"));
                if (res.Ok) input = res.OutputPath; // chain: the next plan starts from this output
            }
            // and back to the original inventory, every slot empty
            if (input != path)
            {
                var orig = Current(Read(path, slot));
                var plan = new WritePlan { Game = Game.Ds3, Slot = slot, Items = orig, Equipped = new PlannedLoadout([], [], null, null, null, null, []) };
                runs++;
                var (res, f) = Run(input, plan, $"{save}-{slot}-restore");
                fails.AddRange(f.Select(x => $"{save} slot {slot} restore: {x}"));
            }
        }
        AssertAll(fails, runs);
        fx.AssertSavesUnchanged();
    }

    [Ds3SavesFact]
    public void Equip_Changes_Every_Slot()
    {
        var fails = new List<string>(); int runs = 0;
        foreach (var (save, path, slot) in Slots())
        {
            var c = Read(path, slot);
            var cur = Current(c);
            var P = fx.Pools;
            var items = cur.ToList();
            int Add(PlannedItem p) { items.Add(p); return items.Count - 1; }
            int w1 = Add(new(ItemCategory.Weapon, 2010000, 1, 3)), w2 = Add(new(ItemCategory.Weapon, 2010000, 1, 0, "Sharp")), w3 = Add(new(ItemCategory.Weapon, 7010000, 1));
            int s1 = Add(new(ItemCategory.Weapon, 20030000, 1)), s2 = Add(new(ItemCategory.Weapon, 21040000, 1)), w4 = Add(new(ItemCategory.Weapon, 6020000, 1, 5, "Heavy"));
            int h = Add(new(ItemCategory.Armor, 19500000, 1)), ch = Add(new(ItemCategory.Armor, 19501000, 1)), ha = Add(new(ItemCategory.Armor, 19502000, 1)), le = Add(new(ItemCategory.Armor, 19503000, 1));
            int r1 = Add(new(ItemCategory.Ring, 20000, 1)), r2 = Add(new(ItemCategory.Ring, 20010, 1)), r3 = Add(new(ItemCategory.Ring, 20020, 1)), r4 = Add(new(ItemCategory.Ring, 20050, 1));
            int a1 = Add(new(ItemCategory.Ammo, 400000, 50)), a2 = Add(new(ItemCategory.Ammo, 400100, 20)), b1 = Add(new(ItemCategory.Ammo, 404000, 30));
            items = items.GroupBy(x => (x.Category, x.Id)).SelectMany(g => g.Key.Category is ItemCategory.Ring or ItemCategory.Goods or ItemCategory.Ammo ? g.Take(1) : g).ToList();
            int Ix(int cat, int id) => items.FindIndex(x => (int)x.Category == cat && x.Id == id);
            w1 = items.FindIndex(x => x.Id == 2010000 && x.Upgrade == 3); w2 = items.FindIndex(x => x.Id == 2010000 && x.Infusion == "Sharp");
            w3 = items.FindIndex(x => x.Id == 7010000); s1 = items.FindIndex(x => x.Id == 20030000); s2 = items.FindIndex(x => x.Id == 21040000); w4 = items.FindIndex(x => x.Id == 6020000);
            h = Ix(1, 19500000); ch = Ix(1, 19501000); ha = Ix(1, 19502000); le = Ix(1, 19503000);
            r1 = Ix(2, 20000); r2 = Ix(2, 20010); r3 = Ix(2, 20020); r4 = Ix(2, 20050);
            a1 = items.FindIndex(x => x.Category == ItemCategory.Ammo && x.Id == 400000); a2 = items.FindIndex(x => x.Category == ItemCategory.Ammo && x.Id == 400100); b1 = items.FindIndex(x => x.Category == ItemCategory.Ammo && x.Id == 404000);
            var loadouts = new[]
            {
                new PlannedLoadout([w1], [], null, null, null, null, [], [a1, a2], [b1]),
                new PlannedLoadout([w1], [], null, null, null, null, [], [a2, null], [null, b1]),
                new PlannedLoadout([w1], [], null, null, null, null, [], [], []),
                new PlannedLoadout([w1, w2, w3], [s1, s2, w4], h, ch, ha, le, [r1, r2, r3, r4]),
                new PlannedLoadout([], [], null, null, null, null, []),
                new PlannedLoadout([w4], [w1], null, ch, null, le, [null, r3]),
                new PlannedLoadout([null, null, w2], [null, s1], h, null, ha, null, [r4, null, null, r1]),
                new PlannedLoadout([s2, s1, w3], [w2, w1, w4], h, ch, ha, le, [r2, r1, r4, r3]),
            };
            string input = path;
            for (int i = 0; i < loadouts.Length; i++)
            {
                var plan = new WritePlan { Game = Game.Ds3, Slot = slot, Items = items, Equipped = loadouts[i] };
                runs++;
                var (res, f) = Run(input, plan, $"{save}-{slot}-eq{i}");
                fails.AddRange(f.Select(x => $"{save} slot {slot} loadout {i}: {x}"));
                if (res.Ok) input = res.OutputPath;
            }
            // remove the equipped items without a loadout: hands -> Fists, armour -> bare, rings empty, quick slots cleared
            var keep = items.Where((x, i) => i != w1 && i != h && i != r1 && x.Category != ItemCategory.Goods).ToList();
            runs++;
            var (res2, f2) = Run(input, new WritePlan { Game = Game.Ds3, Slot = slot, Items = keep }, $"{save}-{slot}-unequip");
            fails.AddRange(f2.Select(x => $"{save} slot {slot} remove-equipped: {x}"));
            if (res2.Ok && !res2.Warnings.Any(w => w.Contains("emptied"))) fails.Add($"{save} slot {slot}: no warning for emptied equip slots");
        }
        AssertAll(fails, runs);
        fx.AssertSavesUnchanged();
    }

    [Ds3SavesFact]
    public void Array_Limits()
    {
        var fails = new List<string>(); int runs = 0;
        var P = fx.Pools;
        foreach (var (save, path, slot) in Slots())
        {
            var c = Read(path, slot);
            var cur = Current(c);
            var I = Ds3Indep.Slot.Parse(Ds3Indep.Container(File.ReadAllBytes(path)).First(e => e.Name == $"USER_DATA{slot:D3}").Plain);
            int heldNow = I.Held().Count(e => e.H != 0);
            // aed5d32: the writer keeps 8 held entries free for the Fists and bare-armour placeholders, so a plan fills 1920 - 8
            const int PlaceholderReserve = 8;
            int free = 0x780 - PlaceholderReserve - heldNow;
            // Fill the common list exactly: weapons, armour and goods (the writer adds no placeholder because no loadout is set).
            var rng = new Random(Seed + slot);
            var fill = cur.ToList();
            var goods = P.Goods.Where(g => !fill.Any(x => x.Category is ItemCategory.Goods or ItemCategory.Spell && x.Id == g)).ToList();
            int nWeapons = 0;
            var key = new HashSet<int> { 390, 490 }; key.UnionWith(Enumerable.Range(2001, 159)); // superset of the key-goods range: never placed in the common list here
            foreach (var g in goods.Where(g => !key.Contains(g)).Take(free / 3)) fill.Add(new PlannedItem(ItemCategory.Goods, g, 1));
            while (fill.Count - cur.Count < free) { fill.Add(new PlannedItem(nWeapons % 2 == 0 ? ItemCategory.Weapon : ItemCategory.Armor, nWeapons % 2 == 0 ? P.WeaponRows[rng.Next(P.WeaponRows.Count)] : P.Armor[rng.Next(P.Armor.Count)], 1)); nWeapons++; }
            var plan = new WritePlan { Game = Game.Ds3, Slot = slot, Items = fill };
            runs++;
            var (res, f) = Run(path, plan, $"{save}-{slot}-full", growth: nWeapons);
            fails.AddRange(f.Select(x => $"{save} slot {slot} full list: {x}"));
            if (res.Ok)
            {
                var O = Ds3Indep.Slot.Parse(Ds3Indep.Container(File.ReadAllBytes(res.OutputPath)).First(e => e.Name == $"USER_DATA{slot:D3}").Plain);
                if (O.Held().Count(e => e.H != 0) != 0x780 - PlaceholderReserve) fails.Add($"{save} slot {slot}: full list holds {O.Held().Count(e => e.H != 0)} entries, not {0x780 - PlaceholderReserve}");
                // one more item no longer fits: since aed5d32 it is left out (it waits in the launcher's DS3 vault), not refused
                var over = fill.Append(new PlannedItem(ItemCategory.Weapon, 2010000, 1)).ToList();
                var r2 = new Ds3SaveWriter(fx.Names).Write(res.OutputPath, Out("over"), new WritePlan { Game = Game.Ds3, Slot = slot, Items = over });
                runs++;
                if (!r2.Ok) fails.Add($"{save} slot {slot}: one item over the room refused the write: {string.Join("; ", r2.Problems)}");
                else
                {
                    if (!r2.NotWritten.SequenceEqual([over.Count - 1])) fails.Add($"{save} slot {slot}: item over the room: NotWritten [{string.Join(",", r2.NotWritten)}], expected [{over.Count - 1}]");
                    if (!r2.Warnings.Any(w => w.Contains("do not fit"))) fails.Add($"{save} slot {slot}: item over the room left out without a lossy warning");
                    var O2 = Ds3Indep.Slot.Parse(Ds3Indep.Container(File.ReadAllBytes(r2.OutputPath)).First(e => e.Name == $"USER_DATA{slot:D3}").Plain);
                    if (O2.Held().Count(e => e.H != 0) != 0x780 - PlaceholderReserve) fails.Add($"{save} slot {slot}: over write holds {O2.Held().Count(e => e.H != 0)} entries");
                    File.Delete(r2.OutputPath);
                }
                // and from the full list back to the original one
                runs++;
                var (r3, f3) = Run(res.OutputPath, new WritePlan { Game = Game.Ds3, Slot = slot, Items = cur }, $"{save}-{slot}-unfill");
                fails.AddRange(f3.Select(x => $"{save} slot {slot} unfill: {x}"));
                // full list plus a loadout that needs a new Fists entry has no room left
                File.Delete(res.OutputPath);
            }
            // every key good once (the key list cannot be filled with valid plans: 66 key goods exist)
            var allKey = fx.Pools.Goods.Where(Ds3SaveWriter.IsKeyGoods).Where(g => !cur.Any(x => x.Id == g && x.Category is ItemCategory.Goods)).Select(g => new PlannedItem(ItemCategory.Goods, g, 1));
            runs++;
            var (rk, fk) = Run(path, new WritePlan { Game = Game.Ds3, Slot = slot, Items = cur.Concat(allKey).ToList() }, $"{save}-{slot}-keys");
            fails.AddRange(fk.Select(x => $"{save} slot {slot} key goods: {x}"));
            if (rk.Ok) File.Delete(rk.OutputPath);
        }
        AssertAll(fails, runs);
        fx.AssertSavesUnchanged();
    }

    [Ds3SavesFact]
    public void Mod_Items_Allowed_In_BonfireCollection_Only()
    {
        var fails = new List<string>(); int runs = 0;
        var P = fx.Pools;
        foreach (var (save, path, slot) in Slots())
        {
            var cur = Current(Read(path, slot));
            var items = cur.ToList();
            items.Add(new PlannedItem(ItemCategory.Weapon, P.ModWeapons[0], 1, 2));
            int wi = items.Count - 1;
            var helm = P.ModArmor.First(a => a.Piece == 0); var chest = P.ModArmor.First(a => a.Piece == 1);
            items.Add(new PlannedItem(ItemCategory.Armor, helm.Id, 1)); int hi = items.Count - 1;
            items.Add(new PlannedItem(ItemCategory.Armor, chest.Id, 1)); int ci = items.Count - 1;
            var plan = new WritePlan { Game = Game.Ds3, Slot = slot, Items = items, Equipped = new PlannedLoadout([wi], [], hi, ci, null, null, []) };
            runs++;
            if (save == "DS30000.sl2")
            {
                var o = Out("mod-vanilla");
                var r = new Ds3SaveWriter(fx.Names).Write(path, o, plan);
                if (r.Ok || File.Exists(o)) fails.Add($"{save} slot {slot}: mod ids accepted in DS30000.sl2");
            }
            else
            {
                // 3 mod pieces, plus the placeholders the plan's empty slots need (null = empty: Fists in the five other hands,
                // bare hands and legs); the independent check verifies each new entry and the equip slots.
                var (r, f) = Run(path, plan, $"{save}-{slot}-mod");
                fails.AddRange(f.Select(x => $"{save} slot {slot} mod: {x}"));
            }
        }
        AssertAll(fails, runs);
    }

    [Ds3SavesFact]
    public void MakeLastPlayed_Writes_Only_0xFE8_When_The_Slot_Is_In_Sync()
    {
        var fails = new List<string>(); int runs = 0;
        foreach (var (save, path, slot) in Slots())
        {
            runs++;
            var plan = new WritePlan { Game = Game.Ds3, Slot = slot, MakeLastPlayed = true };
            var (res, f) = Run(path, plan, $"{save}-{slot}-last");
            fails.AddRange(f.Select(x => $"{save} slot {slot} last-played: {x}"));
            if (!res.Ok) continue;
            var a = Ds3Indep.Container(File.ReadAllBytes(path)).First(e => e.Name == "USER_DATA010").Plain;
            var b = Ds3Indep.Container(File.ReadAllBytes(res.OutputPath)).First(e => e.Name == "USER_DATA010").Plain;
            int diff = Enumerable.Range(0, a.Length).Count(i => a[i] != b[i] && (i < 0xFE8 || i >= 0xFEC));
            int e0 = 0x10A2 + 0x22A * slot;
            bool lag = Ds3Indep.U32(a, e0 + 0x26) != Ds3Indep.U32(Ds3Indep.Container(File.ReadAllBytes(path)).First(e => e.Name == $"USER_DATA{slot:D3}").Plain, 0x0C) / 1000;
            if (diff != 0 && !lag) fails.Add($"{save} slot {slot}: MakeLastPlayed changed {diff} byte(s) besides 0xFE8");
        }
        AssertAll(fails, runs);
    }

    // ---------------------------------------------------------------------------------------------------------------
    [Ds3SavesFact]
    public void Invalid_Plans_Are_Refused_And_Write_Nothing()
    {
        var fails = new List<string>(); int runs = 0;
        foreach (var (save, path, slot) in Slots())
        {
            var c = Read(path, slot);
            var cur = Current(c);
            var st = c.Stats.Select(s => s.Value).ToList();
            int w = cur.FindIndex(x => x.Category == ItemCategory.Weapon);
            WritePlan B() => new() { Game = Game.Ds3, Slot = slot };
            List<PlannedItem> With(PlannedItem a, PlannedItem? b = null) => b == null ? cur.Append(a).ToList() : cur.Append(a).Append(b).ToList();
            var cases = new List<(string, WritePlan)>
            {
                ("wrong game", B() with { Game = Game.Ds2 }),
                ("slot -1", B() with { Slot = -1 }), ("slot 10", B() with { Slot = 10 }), ("free slot 5", B() with { Slot = 5 }),
                ("empty name", B() with { Name = "" }), ("17 units", B() with { Name = new string('A', 17) }),
                ("NUL in name", B() with { Name = "A\0B" }), ("control char", B() with { Name = "A\nB" }), ("lone surrogate", B() with { Name = "A\uD800B" }),
                ("8 stats", B() with { Stats = st.Take(8).ToList() }), ("10 stats", B() with { Stats = st.Append(10).ToList() }),
                ("stat 0", B() with { Stats = st.Select((v, i) => i == 0 ? 0 : v).ToList() }), ("stat 100", B() with { Stats = st.Select((v, i) => i == 0 ? 100 : v).ToList() }),
                ("negative stat", B() with { Stats = st.Select((v, i) => i == 3 ? -5 : v).ToList() }),
                ("SL mismatch", B() with { Stats = st, SoulLevel = st.Sum() - 88 }), ("SL alone", B() with { SoulLevel = c.SoulLevel + 1 }),
                ("souls -1", B() with { Souls = -1 }), ("souls 1e9", B() with { Souls = 1_000_000_000 }), ("souls 2^32", B() with { Souls = 1L << 32 }),
                ("null item", B() with { Items = cur.Append(null!).ToList() }),
                ("unknown weapon", B() with { Items = With(new(ItemCategory.Weapon, 33330000, 1)) }),
                ("unknown mod-range weapon", B() with { Items = With(new(ItemCategory.Weapon, 49990000, 1)) }),
                ("unknown armour", B() with { Items = With(new(ItemCategory.Armor, 1234000, 1)) }),
                ("unknown ring", B() with { Items = With(new(ItemCategory.Ring, 29999, 1)) }),
                ("unknown goods", B() with { Items = With(new(ItemCategory.Goods, 987654, 1)) }),
                ("negative id", B() with { Items = With(new(ItemCategory.Weapon, -10000, 1)) }),
                ("ring as goods", B() with { Items = With(new(ItemCategory.Goods, 20000, 1)) }),
                ("weapon as armour", B() with { Items = With(new(ItemCategory.Armor, 2010000, 1)) }),
                ("bad infusion name", B() with { Items = With(new(ItemCategory.Weapon, 2010000, 1, 0, "Shiny")) }),
                ("infusion without row", B() with { Items = With(new(ItemCategory.Weapon, 1070000, 1, 0, "Heavy")) }),
                ("+11", B() with { Items = With(new(ItemCategory.Weapon, 2010000, 1, 11)) }),
                ("-1 upgrade", B() with { Items = With(new(ItemCategory.Weapon, 2010000, 1, -1)) }),
                ("armour +1", B() with { Items = With(new(ItemCategory.Armor, 19500000, 1, 1)) }),
                ("ring +1", B() with { Items = With(new(ItemCategory.Ring, 20000, 1, 1)) }),
                ("goods infusion", B() with { Items = With(new(ItemCategory.Goods, 1000, 1, 0, "Heavy")) }),
                ("ammo +1", B() with { Items = With(new(ItemCategory.Ammo, 400000, 5, 1)) }),
                ("quantity 0", B() with { Items = With(new(ItemCategory.Goods, 1000, 0)) }),
                ("quantity -3", B() with { Items = With(new(ItemCategory.Goods, 1000, -3)) }),
                ("goods 100", B() with { Items = With(new(ItemCategory.Goods, 1000, 100)) }),
                ("ammo 108", B() with { Items = With(new(ItemCategory.Ammo, 400000, 108)) }),
                ("weapon x2", B() with { Items = With(new(ItemCategory.Weapon, 2010000, 2)) }),
                ("ring twice", B() with { Items = With(new(ItemCategory.Ring, 20000, 1), new(ItemCategory.Ring, 20000, 1)) }),
                ("goods twice", B() with { Items = With(new(ItemCategory.Goods, 1000, 1), new(ItemCategory.Goods, 1000, 1)) }),
                ("fists", B() with { Items = With(new(ItemCategory.Weapon, 110000, 1)) }),
                ("bare armour", B() with { Items = With(new(ItemCategory.Armor, 900000, 1)) }),
                ("goods 94", B() with { Items = With(new(ItemCategory.Goods, 94, 1)) }),
                ("equipped without items", B() with { Equipped = new PlannedLoadout([0], [], null, null, null, null, []) }),
                ("equip index out of range", B() with { Items = cur, Equipped = new PlannedLoadout([cur.Count], [], null, null, null, null, []) }),
                ("equip negative index", B() with { Items = cur, Equipped = new PlannedLoadout([-1], [], null, null, null, null, []) }),
                ("4 right hands", B() with { Items = cur, Equipped = new PlannedLoadout([null, null, null, null], [], null, null, null, null, []) }),
                ("5 rings", B() with { Items = cur, Equipped = new PlannedLoadout([], [], null, null, null, null, [null, null, null, null, null]) }),
                ("one weapon two hands", B() with { Items = cur, Equipped = new PlannedLoadout([w], [w], null, null, null, null, []) }),
                ("helm in chest", B() with { Items = With(new(ItemCategory.Armor, 19500000, 1)), Equipped = new PlannedLoadout([], [], null, cur.Count, null, null, []) }),
                ("ring in hand", B() with { Items = With(new(ItemCategory.Ring, 20000, 1)), Equipped = new PlannedLoadout([cur.Count], [], null, null, null, null, []) }),
                ("weapon in ring", B() with { Items = With(new(ItemCategory.Weapon, 2010000, 1)), Equipped = new PlannedLoadout([], [], null, null, null, null, [cur.Count]) }),
                ("ammo in hand", B() with { Items = With(new(ItemCategory.Ammo, 400000, 5)), Equipped = new PlannedLoadout([cur.Count], [], null, null, null, null, []) }),
                ("weapon in arrow slot", B() with { Items = With(new(ItemCategory.Weapon, 2010000, 1)), Equipped = new PlannedLoadout([], [], null, null, null, null, [], [cur.Count]) }),
                ("3 bolts", B() with { Items = cur, Equipped = new PlannedLoadout([], [], null, null, null, null, [], null, [null, null, null]) }),
                ("same ring id twice worn", B() with { Items = With(new(ItemCategory.Ring, 20000, 1)), Equipped = new PlannedLoadout([], [], null, null, null, null, [cur.Count, cur.Count]) }),
                // 41660000 (Bonfire DS2 row, weaponCategory 8): no infusable DS3 template, so data/ref/ds3-mod-infusions.tsv gives it no infused rows
                ("mod weapon infusion", B() with { Items = With(new(ItemCategory.Weapon, 41660000, 1, 0, "Heavy")) }),
            };
            if (save == "DS30000.sl2") cases.Add(("mod id in vanilla file", B() with { Items = With(new(ItemCategory.Weapon, 40000000, 1)) }));
            foreach (var (tag, plan) in cases)
            {
                runs++;
                string o = Out($"bad-{save}-{slot}");
                WriteResult r;
                try { r = new Ds3SaveWriter(fx.Names).Write(path, o, plan); }
                catch (Exception ex) { fails.Add($"{save} slot {slot} '{tag}': threw {ex.GetType().Name}: {ex.Message}"); continue; }
                if (r.Ok) fails.Add($"{save} slot {slot} '{tag}': accepted");
                else if (r.Problems.Count == 0) fails.Add($"{save} slot {slot} '{tag}': refused without a Problem");
                if (File.Exists(o) || File.Exists(o + ".rejected") || Directory.Exists(Path.GetDirectoryName(o)) && Directory.GetFiles(Path.GetDirectoryName(o)!, Path.GetFileName(o) + ".tmp*").Length > 0)
                    fails.Add($"{save} slot {slot} '{tag}': refused write left a file");
            }
            // output = input
            runs++;
            var same = new Ds3SaveWriter(fx.Names).Write(path, path, new WritePlan { Game = Game.Ds3, Slot = slot, Souls = 5 });
            if (same.Ok) fails.Add($"{save}: output = input accepted");
        }
        AssertAll(fails, runs);
        fx.AssertSavesUnchanged();
    }

    [Ds3SavesFact]
    public void Damaged_Inputs_Are_Refused()
    {
        var fails = new List<string>();
        string src = Path.Combine(fx.InDir, "BonfireCollection.sl2");
        byte[] raw = File.ReadAllBytes(src);
        var ents = Ds3Indep.Container(raw);
        var e1 = ents.First(e => e.Name == "USER_DATA001");
        var e10 = ents.First(e => e.Name == "USER_DATA010");
        var cases = new List<(string, byte[], int)>();
        { var b = (byte[])raw.Clone(); b[e1.Offset + 40] ^= 1; cases.Add(("ciphertext bit flip (bad MD5)", b, 1)); }
        { var b = (byte[])raw.Clone(); b[e1.Offset + 3] ^= 1; cases.Add(("stored MD5 bit flip", b, 1)); }
        { var b = (byte[])raw.Clone(); b[0] = (byte)'X'; cases.Add(("not BND4", b, 1)); }
        { var b = raw.AsSpan(0, raw.Length / 2).ToArray(); cases.Add(("truncated", b, 1)); }
        // a slot whose plaintext is re-encrypted with a broken directory (valid MD5): layout anchors must refuse
        {
            var plain = (byte[])e1.Plain.Clone();
            BinaryPrimitives.WriteUInt32LittleEndian(plain.AsSpan(0x3C), BinaryPrimitives.ReadUInt32LittleEndian(plain.AsSpan(0x3C)) + 4);
            var b = (byte[])raw.Clone(); Reencrypt(b, e1, plain); cases.Add(("broken directory chain", b, 1));
        }
        {
            var plain = (byte[])e10.Plain.Clone();
            BinaryPrimitives.WriteInt32LittleEndian(plain.AsSpan(0xFE8), 77);
            var b = (byte[])raw.Clone(); Reencrypt(b, e10, plain); cases.Add(("0xFE8 = 77 with MakeLastPlayed", b, -1));
        }
        {
            var plain = (byte[])e10.Plain.Clone();
            BinaryPrimitives.WriteInt32LittleEndian(plain.AsSpan(0xFE8), 7);
            var b = (byte[])raw.Clone(); Reencrypt(b, e10, plain); cases.Add(("0xFE8 names a free slot", b, -1));
        }
        var S1 = Ds3Indep.Slot.Parse(e1.Plain);
        {
            var plain = (byte[])e1.Plain.Clone();
            BinaryPrimitives.WriteUInt32LittleEndian(plain.AsSpan(4), 0x61);
            var b = (byte[])raw.Clone(); Reencrypt(b, e1, plain); cases.Add(("slot version 0x61", b, 1));
        }
        {
            var plain = (byte[])e1.Plain.Clone();
            int o = S1.Inv + 4 + 16 * 11; // a goods entry (Estus) gets a ring handle type
            BinaryPrimitives.WriteUInt32LittleEndian(plain.AsSpan(o), (BinaryPrimitives.ReadUInt32LittleEndian(plain.AsSpan(o)) & 0x0FFFFFFF) | 0xA0000000);
            var b = (byte[])raw.Clone(); Reencrypt(b, e1, plain); cases.Add(("handle type != id type", b, 2));
        }
        {
            var plain = (byte[])e1.Plain.Clone();
            BinaryPrimitives.WriteUInt32LittleEndian(plain.AsSpan(S1.Inv + 0x7804), 5);
            var b = (byte[])raw.Clone(); Reencrypt(b, e1, plain); cases.Add(("key count 5 with no key entries", b, 2));
        }
        {
            var plain = (byte[])e1.Plain.Clone();
            BinaryPrimitives.WriteUInt32LittleEndian(plain.AsSpan(S1.G + 0x264 + 4), 2010000); // R1 id disagrees with its entry
            var b = (byte[])raw.Clone(); Reencrypt(b, e1, plain); cases.Add(("equip id disagrees with the entry", b, 2));
        }
        var curItems = Current(Read(src, 1));
        foreach (var (tag, bytes, mode) in cases)
        {
            string ip = Path.Combine(fx.Work, "bad-in-" + Guid.NewGuid().ToString("N") + ".sl2");
            File.WriteAllBytes(ip, bytes);
            string o = Out("bad-input");
            WriteResult r;
            var plan = mode == 2 ? new WritePlan { Game = Game.Ds3, Slot = 1, Items = curItems } : new WritePlan { Game = Game.Ds3, Slot = 1, Souls = 7, MakeLastPlayed = mode == -1 };
            try { r = new Ds3SaveWriter(fx.Names).Write(ip, o, plan); }
            catch (Exception ex) { fails.Add($"'{tag}': threw {ex.GetType().Name}"); continue; }
            if (r.Ok) fails.Add($"'{tag}': accepted");
            if (File.Exists(o)) fails.Add($"'{tag}': left an output");
        }
        Assert.True(fails.Count == 0, string.Join("\n", fails));
    }

    [Ds3SavesFact]
    public void Estus_Refill_Flips_In_Place_Like_The_Game()
    {
        // The game's own before/after: DS30000.sl2 slot 0 holds Estus 150 x1 (emptied); the later BonfireCollection.sl2
        // slot 0 (same character) holds 151 x3 at the same position, with the same quick slot record. A plan that refills
        // the flask must give exactly the game's bytes for the entry, the quick record and its id copy.
        string path = Path.Combine(fx.InDir, "DS30000.sl2");
        var c = Read(path, 0);
        var items = Current(c).Select(i => i.Category == ItemCategory.Goods && i.Id == 150 ? i with { Id = 151, Quantity = 3 } : i).ToList();
        Assert.Contains(items, i => i.Id == 151);
        var (res, f) = Run(path, new WritePlan { Game = Game.Ds3, Slot = 0, Items = items }, "estus");
        Assert.True(f.Count == 0, string.Join("\n", f));
        Assert.DoesNotContain(res.Warnings, w => w.Contains("quick item slot"));
        var O = Ds3Indep.Slot.Parse(Ds3Indep.Container(File.ReadAllBytes(res.OutputPath)).First(e => e.Name == "USER_DATA000").Plain);
        var Gm = Ds3Indep.Slot.Parse(Ds3Indep.Container(File.ReadAllBytes(Path.Combine(fx.InDir, "BonfireCollection.sl2"))).First(e => e.Name == "USER_DATA000").Plain);
        Assert.Equal(Gm.Entry(Gm.Inv, 11), O.Entry(O.Inv, 11));
        Assert.Equal(Gm.D.AsSpan(Gm.Quick, 80).ToArray(), O.D.AsSpan(O.Quick, 80).ToArray());
        Assert.Equal(Gm.D.AsSpan(Gm.IdCopy + 88, 40).ToArray(), O.D.AsSpan(O.IdCopy + 88, 40).ToArray());
        // and back: emptying the flask again restores the input bytes of the slot exactly
        var back = Current(Read(res.OutputPath, 0)).Select(i => i.Id == 151 && i.Category == ItemCategory.Goods ? i with { Id = 150, Quantity = 1 } : i).ToList();
        var (r2, f2) = Run(res.OutputPath, new WritePlan { Game = Game.Ds3, Slot = 0, Items = back }, "estus-back");
        Assert.True(f2.Count == 0, string.Join("\n", f2));
        var a = Ds3Indep.Container(File.ReadAllBytes(path)).First(e => e.Name == "USER_DATA000").Plain;
        var b = Ds3Indep.Container(File.ReadAllBytes(r2.OutputPath)).First(e => e.Name == "USER_DATA000").Plain;
        Assert.True(a.AsSpan().SequenceEqual(b), "150 -> 151 -> 150 does not give back the input slot");
    }

    [Ds3SavesFact]
    public void Attuned_Writes_Reads_Back_And_Refuses_Bad_Lists()
    {
        var fails = new List<string>();
        int runs = 0;
        foreach (var (save, path, slot) in Slots())
        {
            var cur = Current(Read(path, slot));
            var items = cur.Append(new PlannedItem(ItemCategory.Spell, 1300000, 1)).Append(new PlannedItem(ItemCategory.Spell, 3500000, 1)).ToList();
            // 1. two spells attuned, in order; the reader's loadout follows
            var (r, f) = Run(path, new WritePlan { Game = Game.Ds3, Slot = slot, Items = items, Attuned = [3500000, 1300000] }, "attune");
            runs++;
            fails.AddRange(f.Select(x => $"{save} s{slot} attune: {x}"));
            if (!r.Ok) continue;
            var spells = Read(r.OutputPath, slot).Equipped!.Spells;
            if (!spells.SequenceEqual(new int?[] { 3500000, 1300000 })) fails.Add($"{save} s{slot}: loadout spells {string.Join(",", spells)}");
            // 2. drop Heal from both the items and Attuned: allowed; keep it in Attuned only: refused
            var (r2, f2) = Run(r.OutputPath, new WritePlan { Game = Game.Ds3, Slot = slot, Items = items.Take(items.Count - 1).ToList(), Attuned = [1300000] }, "unattune");
            runs++;
            fails.AddRange(f2.Select(x => $"{save} s{slot} unattune: {x}"));
            var bad = new Ds3SaveWriter(fx.Names).Write(r.OutputPath, Out("bad"), new WritePlan { Game = Game.Ds3, Slot = slot, Items = items.Take(items.Count - 1).ToList(), Attuned = [1300000, 3500000] });
            if (bad.Ok) fails.Add($"{save} s{slot}: Attuned with a spell the plan removes was not refused");
            // 3. clear: every record empty, selected -1
            var (r3, f3) = Run(r.OutputPath, new WritePlan { Game = Game.Ds3, Slot = slot, Attuned = [] }, "clear");
            runs++;
            fails.AddRange(f3.Select(x => $"{save} s{slot} clear: {x}"));
            // 4. refusals: a spell not held, a duplicate, 15 spells
            foreach (var (what, list) in new (string, int[])[] { ("not held", [1301000]), ("duplicate", [1300000, 1300000]), ("15", Enumerable.Repeat(1300000, 15).ToArray()) })
                if (new Ds3SaveWriter(fx.Names).Write(r.OutputPath, Out("refuse"), new WritePlan { Game = Game.Ds3, Slot = slot, Attuned = list }).Ok)
                    fails.Add($"{save} s{slot}: Attuned {what} was not refused");
        }
        AssertAll(fails, runs);
    }

    [Ds3SavesFact]
    public void Attuned_A_Ds2_Port_With_Mod_Ids_Only()
    {
        // Soul Flash: GearPort's DS2 -> DS3 port 8005000 (data/items/spell-ports.tsv), a row of the Bonfire Collection build.
        var fails = new List<string>();
        int runs = 0;
        foreach (var (save, path, slot) in Slots().Take(2))
        {
            var cur = Current(Read(path, slot));
            var items = cur.Append(new PlannedItem(ItemCategory.Spell, 1300000, 1)).Append(new PlannedItem(ItemCategory.Spell, 8005000, 1)).ToList();
            var plan = new WritePlan { Game = Game.Ds3, Slot = slot, Items = items, Attuned = [8005000, 1300000] };
            var mods = new Ds3WriterOptions { AllowModIds = true };
            var (r, f) = Run(path, plan, "attune-port", mods);
            runs++;
            fails.AddRange(f.Select(x => $"{save} s{slot} port: {x}"));
            if (r.Ok && !Read(r.OutputPath, slot).Equipped!.Spells.SequenceEqual(new int?[] { 8005000, 1300000 }))
                fails.Add($"{save} s{slot}: loadout spells {string.Join(",", Read(r.OutputPath, slot).Equipped!.Spells)}");
            // without mod ids: refused; an id no port lists (8999000): refused even with mod ids
            if (new Ds3SaveWriter(fx.Names, new Ds3WriterOptions { AllowModIds = false }).Write(path, Out("noport"), plan).Ok)
                fails.Add($"{save} s{slot}: a port was written without mod ids");
            var bogus = plan with { Items = items.Append(new PlannedItem(ItemCategory.Spell, 8999000, 1)).ToList(), Attuned = [8999000] };
            if (new Ds3SaveWriter(fx.Names, mods).Write(path, Out("bogus"), bogus).Ok)
                fails.Add($"{save} s{slot}: an id that is no listed port was written");
        }
        AssertAll(fails, runs);
    }

    [Ds3SavesFact]
    public void Gear_Ports_With_Mod_Ids_Only()
    {
        // GearPort's DS1 -> DS3 ports (data/items/gear-ports.tsv), rows of the Bonfire Collection build: Ghost Blade 60000000
        // and Paladin Gauntlets 110002000 (piece from the thousands digit).
        var fails = new List<string>();
        int runs = 0;
        foreach (var (save, path, slot) in Slots().Take(2))
        {
            var cur = Current(Read(path, slot));
            var items = cur.Append(new PlannedItem(ItemCategory.Weapon, 60000000, 1, 3)).Append(new PlannedItem(ItemCategory.Armor, 110002000, 1)).ToList();
            var plan = new WritePlan { Game = Game.Ds3, Slot = slot, Items = items };
            var (r, f) = Run(path, plan, "gear-port", new Ds3WriterOptions { AllowModIds = true });
            runs++;
            fails.AddRange(f.Select(x => $"{save} s{slot} gear port: {x}"));
            if (r.Ok)
            {
                var back = Read(r.OutputPath, slot).Inventory;
                if (!back.Any(i => i.Category == ItemCategory.Weapon && i.Id == 60000003)) fails.Add($"{save} s{slot}: Ghost Blade +3 not read back");
                if (!back.Any(i => i.Category == ItemCategory.Armor && i.Id == 110002000)) fails.Add($"{save} s{slot}: Paladin Gauntlets not read back");
            }
            if (new Ds3SaveWriter(fx.Names, new Ds3WriterOptions { AllowModIds = false }).Write(path, Out("nogear"), plan).Ok)
                fails.Add($"{save} s{slot}: a gear port was written without mod ids");
        }
        AssertAll(fails, runs);
    }

    [Ds3SavesFact]
    public void Ring_Goods_And_Ammo_Ports_With_Mod_Ids_Only()
    {
        // GearPort port-rings / port-goods / port-ammo rows of the Bonfire Collection build (data/items/ring-ports.tsv,
        // goods-ports.tsv): Second Dragon Ring 25010, Lifegem 1300, Lightning Arrow 400800. The 11-10 in-game check found the
        // writer refusing every one of them ("not a DS3 ring/covenant row").
        var fails = new List<string>();
        int runs = 0;
        foreach (var (save, path, slot) in Slots().Take(2))
        {
            var cur = Current(Read(path, slot));
            // 2026-11-15: every ring in every game adds 25090-25330; Agape Ring 25140 (real effect) and Dark Wood Grain Ring 25090 (inert)
            var items = cur.Append(new PlannedItem(ItemCategory.Ring, 25010, 1)).Append(new PlannedItem(ItemCategory.Goods, 1300, 3))
                .Append(new PlannedItem(ItemCategory.Ring, 25140, 1)).Append(new PlannedItem(ItemCategory.Ring, 25090, 1))
                .Append(new PlannedItem(ItemCategory.Ammo, 400800, 20)).ToList();
            var plan = new WritePlan { Game = Game.Ds3, Slot = slot, Items = items };
            var (r, f) = Run(path, plan, "ring-goods-ammo-port", new Ds3WriterOptions { AllowModIds = true });
            runs++;
            fails.AddRange(f.Select(x => $"{save} s{slot} ports: {x}"));
            if (r.Ok)
            {
                var back = Read(r.OutputPath, slot).Inventory;
                if (!back.Any(i => i.Id == 25010)) fails.Add($"{save} s{slot}: Second Dragon Ring not read back");
                foreach (int ring in new[] { 25140, 25090 })
                    if (!back.Any(i => i.Category == ItemCategory.Ring && i.Id == ring)) fails.Add($"{save} s{slot}: ring port {ring} not read back");
                if (!back.Any(i => i.Id == 1300 && i.Quantity == 3)) fails.Add($"{save} s{slot}: Lifegem x3 not read back");
                if (!back.Any(i => i.Id == 400800 && i.Quantity == 20)) fails.Add($"{save} s{slot}: Lightning Arrow x20 not read back");
            }
            if (new Ds3SaveWriter(fx.Names, new Ds3WriterOptions { AllowModIds = false }).Write(path, Out("noports"), plan).Ok)
                fails.Add($"{save} s{slot}: ports were written without mod ids");
        }
        AssertAll(fails, runs);
    }

    [Fact]
    public void A_Ds3_Id_Is_Refused_By_The_Ds2_Writer()
    {
        // DS2 writes attunement but 1300000 (DS3 Soul Arrow) is a DS2 weapon id, refused before the file is read. (The DSR
        // writer writes attunement since 2026-11-05: DsrAttunementTests.)
        string none = Path.Combine(Path.GetTempPath(), "no-such-save.sl2");
        var ds2 = new DSCollection.Core.Games.Ds2.Ds2SaveWriter().Write(none, none + ".out", new WritePlan { Game = Game.Ds2, Slot = 1, Attuned = [1300000] });
        Assert.Contains(ds2.Problems, p => p.StartsWith("Attuned: 1300000 is not a DS2 spell id"));
    }

    [Ds3SavesFact]
    public void Crafted_Storage_Attunement_And_LastSlot_States()
    {
        var fails = new List<string>();
        string src = Path.Combine(fx.InDir, "BonfireCollection.sl2");
        byte[] raw = File.ReadAllBytes(src);
        var ents = Ds3Indep.Container(raw);
        var e1 = ents.First(e => e.Name == "USER_DATA001");
        var e10 = ents.First(e => e.Name == "USER_DATA010");
        var S = Ds3Indep.Slot.Parse(e1.Plain);
        string Put(byte[] r) { string p = Path.Combine(fx.Work, "crafted-" + Guid.NewGuid().ToString("N") + ".sl2"); File.WriteAllBytes(p, r); return p; }
        var cur = Current(Read(src, 1));
        // 1. one item in the storage box: Items plans refused, a scalar plan still fine
        {
            var plain = (byte[])e1.Plain.Clone();
            BinaryPrimitives.WriteUInt32LittleEndian(plain.AsSpan(S.Storage), 1);
            int o = S.Storage + 4;
            BinaryPrimitives.WriteUInt32LittleEndian(plain.AsSpan(o), 0xB00003E8); BinaryPrimitives.WriteUInt32LittleEndian(plain.AsSpan(o + 4), 0x400003E8);
            BinaryPrimitives.WriteUInt32LittleEndian(plain.AsSpan(o + 8), 3); BinaryPrimitives.WriteUInt32LittleEndian(plain.AsSpan(o + 12), 0x3E8080);
            var b = (byte[])raw.Clone(); Reencrypt(b, e1, plain); string ip = Put(b);
            var r = new Ds3SaveWriter(fx.Names).Write(ip, Out("storage"), new WritePlan { Game = Game.Ds3, Slot = 1, Items = cur });
            if (r.Ok || !r.Problems.Any(p => p.Contains("storage"))) fails.Add("storage item: Items plan not refused");
            var (r2, f2) = Run(ip, new WritePlan { Game = Game.Ds3, Slot = 1, Souls = 77 }, "storage-scalar");
            fails.AddRange(f2.Select(x => "storage + scalar: " + x));
        }
        // 2. an attuned spell that the plan removes: refused; kept: written
        {
            var withSpell = cur.Append(new PlannedItem(ItemCategory.Spell, 1300000, 1)).ToList();
            var (r, f) = Run(src, new WritePlan { Game = Game.Ds3, Slot = 1, Items = withSpell }, "spell");
            fails.AddRange(f.Select(x => "add spell: " + x));
            if (r.Ok)
            {
                var ob = File.ReadAllBytes(r.OutputPath);
                var oe = Ds3Indep.Container(ob);
                var s1 = oe.First(e => e.Name == "USER_DATA001");
                var plain = (byte[])s1.Plain.Clone();
                var SO = Ds3Indep.Slot.Parse(plain);
                BinaryPrimitives.WriteUInt32LittleEndian(plain.AsSpan(SO.Attune), 1300000);
                BinaryPrimitives.WriteUInt32LittleEndian(plain.AsSpan(SO.Attune + 4), 0xFFFFFFFF);
                Reencrypt(ob, s1, plain); string ip = Put(ob);
                var rr = new Ds3SaveWriter(fx.Names).Write(ip, Out("unattune"), new WritePlan { Game = Game.Ds3, Slot = 1, Items = cur });
                if (rr.Ok || !rr.Problems.Any(p => p.Contains("attuned"))) fails.Add("removing an attuned spell was not refused");
                var (rk, fk) = Run(ip, new WritePlan { Game = Game.Ds3, Slot = 1, Items = withSpell, Souls = 1 }, "attuned-kept");
                fails.AddRange(fk.Select(x => "attuned spell kept: " + x));
            }
        }
        // 3. 0xFE8 = -1 (no last slot): MakeLastPlayed writes the slot
        {
            var plain = (byte[])e10.Plain.Clone();
            BinaryPrimitives.WriteInt32LittleEndian(plain.AsSpan(0xFE8), -1);
            var b = (byte[])raw.Clone(); Reencrypt(b, e10, plain); string ip = Put(b);
            var (r, f) = Run(ip, new WritePlan { Game = Game.Ds3, Slot = 2, MakeLastPlayed = true }, "last-none");
            fails.AddRange(f.Select(x => "0xFE8 = -1: " + x));
        }
        Assert.True(fails.Count == 0, string.Join("\n", fails));
    }

    [Ds3SavesFact]
    public void Worn_Covenant_Is_Kept_When_The_Plan_Drops_It()
    {
        // Covenants belong to each save. Craft a slot that wears Warrior of Sunlight (accessory 10040) in equip slot 21, then
        // write a plan without it (what a shared master that never held it would send): the entry and slot 21 stay.
        string src = Path.Combine(fx.InDir, "BonfireCollection.sl2");
        var cur = Current(Read(src, 1));
        var (added, fa) = Run(src, new WritePlan { Game = Game.Ds3, Slot = 1, Items = [.. cur, new PlannedItem(ItemCategory.Other, 10040, 1)] }, "covenant-add");
        Assert.True(fa.Count == 0, string.Join("\n", fa));
        var ob = File.ReadAllBytes(added.OutputPath);
        var s1 = Ds3Indep.Container(ob).First(e => e.Name == "USER_DATA001");
        var plain = (byte[])s1.Plain.Clone();
        var S = Ds3Indep.Slot.Parse(plain);
        var cov = S.Held().Single(e => e.Id == 0x20000000u + 10040);
        const int k = Ds3SaveWriter.CovenantSlot;
        BinaryPrimitives.WriteUInt32LittleEndian(plain.AsSpan(S.G + 0x1F0 + 4 * k), cov.Idx & 0xFFF);
        BinaryPrimitives.WriteUInt32LittleEndian(plain.AsSpan(S.G + 0x264 + 4 * k), 10040);
        BinaryPrimitives.WriteUInt32LittleEndian(plain.AsSpan(S.G + 0x2BC + 4 * k), cov.H);
        BinaryPrimitives.WriteUInt32LittleEndian(plain.AsSpan(S.IdCopy + 4 * k), cov.Id);
        Reencrypt(ob, s1, plain);
        string worn = Path.Combine(fx.Work, "crafted-covenant-" + Guid.NewGuid().ToString("N") + ".sl2");
        File.WriteAllBytes(worn, ob);
        var before = Ds3SlotLayout.Parse(Ds3SaveFile.Open(worn).Slot(1)!);
        Assert.Equal(10040, before.Player(Ds3SlotLayout.RelEquipIds + 4 * k));

        var r = new Ds3SaveWriter(fx.Names).Write(worn, Out("covenant-drop"), new WritePlan { Game = Game.Ds3, Slot = 1, Items = cur, Souls = 1234 });
        Assert.True(r.Ok, string.Join("\n", r.Problems));
        Assert.Contains(r.Warnings, w => w.Contains("covenant this save has joined"));
        var after = Ds3SlotLayout.Parse(Ds3SaveFile.Open(r.OutputPath).Slot(1)!);
        foreach (int rel in new[] { Ds3SlotLayout.RelEquipIndexes, Ds3SlotLayout.RelEquipIds, Ds3SlotLayout.RelEquipHandles })
            Assert.Equal(before.Player(rel + 4 * k), after.Player(rel + 4 * k));
        Assert.Contains(Read(r.OutputPath, 1).Inventory, i => i.Category == ItemCategory.Other && i.Id == 10040);
        Assert.Equal(1234, Read(r.OutputPath, 1).Souls);
    }

    static void Reencrypt(byte[] raw, Ds3Indep.Ent e, byte[] plain)
    {
        using var aes = Aes.Create();
        aes.Key = Convert.FromHexString("FD464D695E69A39A10E319A7ACE8B7FA");
        var ct = aes.EncryptCbc(plain, e.Iv, PaddingMode.None);
        ct.CopyTo(raw, e.Offset + 32);
        MD5.HashData(raw.AsSpan(e.Offset + 16, e.Size - 16)).CopyTo(raw, e.Offset);
    }
}

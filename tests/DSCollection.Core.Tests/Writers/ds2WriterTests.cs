using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DSCollection.Core.Games.Ds2;
using DSCollection.Core.Migration;
using DSCollection.Core.Model;

namespace DSCollection.Core.Tests.Writers;

// Adversarial harness for Ds2SaveWriter (docs/research/write-ds2.md).
//
// Inputs: COPIES of data/saves/DS2SOFS0000.sl2 (Michael's real save, gitignored), plus any extra DS2 SotFS saves listed in
// the DS2W_EXTRA_SAVES environment variable (path-separator separated; e.g. the alfizari sample rebuilt as a BND4). The tests
// SKIP when data/saves/DS2SOFS0000.sl2 is absent. Every test runs on EVERY occupied slot of EVERY input copy.
//
// Every written file is checked three ways:
//  - Ds2Indep below: an independent decoder written from docs/research/save-ds2.md and write-ds2.md (own BND4 header walk,
//    own AES-128-CBC + MD5, own field offsets, own expected-state model). It does not call Ds2SaveFile, Ds2SaveContainer,
//    Ds2SaveLayout, Ds2EquipTable or any writer helper.
//  - Ds2SaveReader (the repo's reader), cross-checked against Ds2Indep.
//  - Reference editors: the character-entry edits of alfizari's editor (src/ds2.py change_name / change_stats / change_souls /
//    add_items, commit 4a804908) and the summary edits of Michael's SaveDev.cs, re-implemented here from their source.
// The byte-range rule is stricter than the writer's own: a byte may differ only where a field the plan sets lives.
//
// Iterations: DS2W_SCALAR (random name/stats/souls plans per slot, default 30), DS2W_INVENTORY (random inventory + equip plans
// per slot, default 10), DS2W_SEED (random seed). DS2W_KEEP=1 keeps the temp directory.

public sealed class Ds2SavesFactAttribute : FactAttribute
{
    public Ds2SavesFactAttribute()
    {
        if (Ds2V.RealSave == null) Skip = "data/saves/DS2SOFS0000.sl2 (Michael's real save, gitignored) is not present";
    }
}

static class Ds2V
{
    public static string? RepoRoot { get; } = FindRepoRoot();
    public static string? RealSave { get; } =
        RepoRoot is { } r && File.Exists(Path.Combine(r, "data", "saves", "DS2SOFS0000.sl2")) ? Path.Combine(r, "data", "saves", "DS2SOFS0000.sl2") : null;

    /// <summary>(label, original path) of every input: the real save, then DS2W_EXTRA_SAVES.</summary>
    public static IReadOnlyList<(string Label, string Path)> Inputs { get; } = BuildInputs();

    static List<(string, string)> BuildInputs()
    {
        var l = new List<(string, string)>();
        if (RealSave != null) l.Add(("real", RealSave));
        int n = 0;
        foreach (var p in (Environment.GetEnvironmentVariable("DS2W_EXTRA_SAVES") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            if (File.Exists(p)) l.Add(($"extra{++n}", p));
        return l;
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

/// <summary>Copies the inputs into a temp directory once; checks at the end that the originals are unchanged.</summary>
public sealed class Ds2WriterFixture : IDisposable
{
    public string Work { get; }
    public List<(string Label, string Path)> Inputs { get; } = [];
    public Dictionary<string, string> OriginalSha { get; } = new();
    public Ds2Pools Pools { get; }

    public Ds2WriterFixture()
    {
        Work = Path.Combine(Path.GetTempPath(), $"dsc-ds2w-{Environment.ProcessId}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path.Combine(Work, "in"));
        Pools = new Ds2Pools(Ds2V.RepoRoot);
        foreach (var (label, src) in Ds2V.Inputs)
        {
            OriginalSha[src] = Sha(src);
            string dst = Path.Combine(Work, "in", label + ".sl2");
            File.Copy(src, dst);
            Inputs.Add((label, dst));
        }
    }

    public static string Sha(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));

    public void AssertOriginalsUnchanged()
    {
        foreach (var (p, sha) in OriginalSha) Assert.Equal(sha, Sha(p));
        foreach (var (label, p) in Inputs) Assert.Equal(OriginalSha[Ds2V.Inputs.First(x => x.Label == label).Path], Sha(p));
    }

    public void Dispose()
    {
        if (Environment.GetEnvironmentVariable("DS2W_KEEP") == "1") return;
        try { Directory.Delete(Work, true); } catch (IOException) { }
    }
}

/// <summary>Item ids for random plans, read from the row-name JSON (not from the writer or Ds2ItemNames).</summary>
public sealed class Ds2Pools
{
    public readonly Dictionary<int, string> Named = [];
    public readonly List<int> Weapons = [], Armor = [], Rings = [], Goods = [], Ammo = [], Keys = [];

    public Ds2Pools(string? root)
    {
        if (root == null) return;
        string dir = Path.Combine(root, "data", "ref", "rownames", "DS2S", "Param Row Names", "English");
        string p = Path.Combine(dir, "ItemParam.json");
        if (!File.Exists(p)) return;
        using var doc = JsonDocument.Parse(File.ReadAllBytes(p));
        foreach (var e in doc.RootElement.GetProperty("Entries").EnumerateArray())
        {
            string n = e.TryGetProperty("Entries", out var a) && a.GetArrayLength() > 0 ? (a[0].GetString() ?? "").Trim() : "";
            if (n.Length == 0 || n is "UNKNOWN" or "Empty" || n.Contains(" -- ")) continue;
            Named.TryAdd(e.GetProperty("ID").GetInt32(), n);
        }
        foreach (var (id, _) in Named)
        {
            switch (Ds2Indep.Category(id))
            {
                case ItemCategory.Weapon: Weapons.Add(id); break;
                case ItemCategory.Armor when id % 100 <= 3: Armor.Add(id); break;
                case ItemCategory.Ring: Rings.Add(id); break;
                case ItemCategory.Ammo: Ammo.Add(id); break;
                case ItemCategory.Goods when id is >= 60_155_000 and < 60_155_100 or 60_156_000: break; // Estus: never added
                case ItemCategory.Goods when Ds2SaveWriter.GoesToKeyList(id, null): Keys.Add(id); break;
                case ItemCategory.Goods: Goods.Add(id); break;
            }
        }
        foreach (var l in new[] { Weapons, Armor, Rings, Goods, Ammo, Keys }) l.Sort();
    }
}

// =========================================================================================================================
// Independent decoder (from the docs, not the writer's code)

public sealed class Ds2Indep
{
    // SoulsFormats SL2Decryptor scholarSaveKey; also alfizari src/pc.py. Written out here so this decoder does not call it.
    static readonly byte[] Key = [0x59, 0x9F, 0x9B, 0x69, 0x96, 0x40, 0xA5, 0x52, 0x36, 0xEE, 0x2D, 0x70, 0x83, 0x5E, 0xC7, 0x44];

    public required byte[] Raw;
    public required List<(string Name, int Off, int Size)> Entries;
    public required Dictionary<string, byte[]> Plain;
    public required List<string> Problems;
    public int DataStart;

    public static Ds2Indep Load(string path) => Load(File.ReadAllBytes(path));

    public static Ds2Indep Load(byte[] raw)
    {
        if (raw.Length < 0x40 || Encoding.ASCII.GetString(raw, 0, 4) != "BND4") throw new InvalidDataException("not BND4");
        int count = BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(0x0C));
        long fhs = BinaryPrimitives.ReadInt64LittleEndian(raw.AsSpan(0x20));
        var entries = new List<(string, int, int)>();
        var plain = new Dictionary<string, byte[]>();
        var problems = new List<string>();
        int dataStart = int.MaxValue;
        for (int i = 0; i < count; i++)
        {
            int h = 0x40 + (int)(i * fhs);
            int size = (int)BinaryPrimitives.ReadInt64LittleEndian(raw.AsSpan(h + 8));
            int off = BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(h + 16));
            int nameOff = BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(h + 20));
            int e = nameOff;
            while (raw[e] != 0 || raw[e + 1] != 0) e += 2;
            string name = Encoding.Unicode.GetString(raw, nameOff, e - nameOff);
            entries.Add((name, off, size));
            dataStart = Math.Min(dataStart, off);
            var blob = raw.AsSpan(off, size);
            if (!MD5.HashData(blob[16..]).AsSpan().SequenceEqual(blob[..16])) problems.Add($"{name}: MD5");
            using var aes = Aes.Create();
            aes.Key = Key;
            var p = aes.DecryptCbc(blob[32..], blob.Slice(16, 16), PaddingMode.None);
            uint len = BinaryPrimitives.ReadUInt32LittleEndian(p);
            if (len == 0 || len > p.Length - 4) problems.Add($"{name}: length prefix {len}");
            plain[name] = p;
        }
        return new Ds2Indep { Raw = raw, Entries = entries, Plain = plain, Problems = problems, DataStart = dataStart };
    }

    /// <summary>Re-encrypts one entry with its own IV and a new MD5 (used only to build unusual test inputs).</summary>
    public static byte[] Patch(byte[] raw, string entry, byte[] newPlain)
    {
        var d = Load(raw);
        var (_, off, size) = d.Entries.First(x => x.Name == entry);
        byte[] outp = (byte[])raw.Clone();
        using var aes = Aes.Create();
        aes.Key = Key;
        byte[] ct = aes.EncryptCbc(newPlain, raw.AsSpan(off + 16, 16), PaddingMode.None);
        Assert.Equal(size - 32, ct.Length);
        ct.CopyTo(outp, off + 32);
        MD5.HashData(outp.AsSpan(off + 16, size - 16)).CopyTo(outp, off);
        return outp;
    }

    // ---- layout, from save-ds2.md / write-ds2.md (offsets include the 4-byte length prefix)
    public const int OName = 0x3C4, OStats = 0x24, OSl = 0x3C, OSouls = 0x40, OSm1 = 0x44, OSm2 = 0x48;
    public const int OMain = 0x1E30, MainCap = 3839, OKey = 0x10E34, KeyCap = 252, OTable = 0x11E34, OGest = 0x11E88;
    public const int OIds = 0x190, IdsLen = 0xB0;
    public const int Sum0 = 0x4D4, Sum22 = 0x188, SumStride = 0x1F0, SName = 0x36, SStats = 0x20, SSl = 0x80, SMirror = -0xB0;
    public const int Last0 = 0x370, Last22 = 0x24;
    /// <summary>Menu order (VGR END VIT ATN STR DEX ADP INT FTH) -> character offset (save order VGR END VIT ATN STR DEX INT FTH ADP).</summary>
    public static readonly int[] MenuToOffset = [0x24, 0x26, 0x28, 0x2A, 0x2C, 0x2E, 0x34, 0x30, 0x32];

    /// <summary>Index-table position -> (id-array offset, kind). Hands: table R1 L1 R2 L2 R3 L3, id array L1 R1 L2 R2 L3 R3.</summary>
    public static readonly (int IdOff, string Kind, int Piece)[] Slots = BuildSlots();
    static (int, string, int)[] BuildSlots()
    {
        var s = new List<(int, string, int)>();
        for (int k = 0; k < 3; k++) { s.Add((0x190 + 8 * k + 4, "R", k)); s.Add((0x190 + 8 * k, "L", k)); }
        for (int k = 0; k < 4; k++) s.Add((0x1A8 + 4 * k, "armor", k));
        for (int k = 0; k < 4; k++) s.Add((0x1D0 + 4 * k, "ring", k));
        for (int k = 0; k < 4; k++) s.Add((0x1C0 + 4 * k, "ammo", k));
        for (int k = 0; k < 10; k++) s.Add((0x1E0 + 4 * k, "quick", k));
        for (int k = 0; k < 14; k++) s.Add((0x208 + 4 * k, "spell", k));
        return [.. s];
    }
    public static int TablePosRight(int k) => 2 * k;
    public static int TablePosLeft(int k) => 2 * k + 1;

    public static bool IsEmptyEquip(uint v) => v is 0 or 0xFFFFFFFF or 3_400_000 or (>= 11_001_100 and <= 11_001_103);

    public static ItemCategory Category(int id) => id switch
    {
        >= 1_000_000 and < 10_000_000 or >= 11_000_000 and < 20_000_000 => ItemCategory.Weapon,
        >= 21_000_000 and < 30_000_000 => ItemCategory.Armor,
        >= 31_000_000 and < 40_000_000 => ItemCategory.Spell,
        >= 40_000_000 and < 50_000_000 => ItemCategory.Ring,
        >= 60_760_000 and < 60_970_000 => ItemCategory.Ammo,
        >= 63_000_000 and < 64_000_000 => ItemCategory.Other,
        >= 50_000_000 and < 70_000_000 => ItemCategory.Goods,
        _ => ItemCategory.Other,
    };
    public static bool Stackable(int id) => Category(id) is ItemCategory.Goods or ItemCategory.Ammo or ItemCategory.Other;
    public static bool IsGesture(int id) => id is >= 63_000_000 and < 64_000_000;

    public byte[] Chr(int slot) => Plain[$"USER_DATA{slot:D3}"];
    public byte[] H0 => Plain["USER_DATA000"];
    public byte[] H22 => Plain["USER_DATA022"];
    public bool Occupied(int slot) => U16(H0, Sum0 + SumStride * (slot - 1) + SSl) > 0;

    public static ushort U16(byte[] b, int o) => BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(o));
    public static uint U32(byte[] b, int o) => BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(o));
    public static string Name(byte[] b, int o)
    {
        var sb = new StringBuilder();
        for (int i = 0; i < 16; i++) { char c = (char)U16(b, o + 2 * i); if (c == 0) break; sb.Append(c); }
        return sb.ToString();
    }

    public sealed record Rec(bool Key, int Pos, byte[] B)
    {
        public int Id => BinaryPrimitives.ReadInt32LittleEndian(B);
        public int Global => Key ? 0xF00 + Pos : Pos;
        /// <summary>(id, quantity, upgrade, infusion) normalised the way the writer documents it.</summary>
        public string Norm => NormKey(Id, Stackable(Id) ? Math.Max(1, (int)U16(B, 8)) : 1,
            Category(Id) is ItemCategory.Weapon or ItemCategory.Armor ? B[12] : 0, Category(Id) == ItemCategory.Weapon ? B[13] : 0);
    }
    public static string NormKey(int id, int q, int u, int inf) => $"{id}:x{q}:+{u}:i{inf}";

    public static List<Rec> List(byte[] c, bool key)
    {
        var l = new List<Rec>();
        int start = key ? OKey : OMain, cap = key ? KeyCap : MainCap;
        for (int p = 0; p < cap; p++)
        {
            var s = c.AsSpan(start + 16 * p, 16);
            if (s.ContainsAnyExcept((byte)0)) l.Add(new Rec(key, p, s.ToArray()));
        }
        return l;
    }

    public static Rec? AtGlobal(byte[] c, int g)
    {
        if (g is >= 0 and < MainCap) { var s = c.AsSpan(OMain + 16 * g, 16); return s.ContainsAnyExcept((byte)0) ? new Rec(false, g, s.ToArray()) : null; }
        int k = g - 0xF00;
        if (k is >= 0 and < KeyCap) { var s = c.AsSpan(OKey + 16 * k, 16); return s.ContainsAnyExcept((byte)0) ? new Rec(true, k, s.ToArray()) : null; }
        return null;
    }

    public static int RecordIdForSlot(int tablePos, uint equipId) => Slots[tablePos].Kind == "armor" ? (int)equipId + 10_000_000 : (int)equipId;
}

// =========================================================================================================================

public sealed class Ds2WriterTests : IClassFixture<Ds2WriterFixture>
{
    readonly Ds2WriterFixture _fx;
    readonly Ds2Pools _pools;
    static readonly string ChrEntry1 = "USER_DATA001";

    public Ds2WriterTests(Ds2WriterFixture fx) { _fx = fx; _pools = fx.Pools; }

    IEnumerable<(string Label, string Path, int Slot)> AllSlots()
    {
        foreach (var (label, path) in _fx.Inputs)
        {
            var d = Ds2Indep.Load(path);
            for (int s = 1; s <= 10; s++) if (d.Occupied(s)) yield return (label, path, s);
        }
    }

    string Out(string tag) => Path.Combine(_fx.Work, "out", $"{tag}-{Guid.NewGuid():N}.sl2");

    static int Seed => Ds2V.Env("DS2W_SEED", 20261029);

    // ---------------------------------------------------------------------------------------------------------------------
    // the full independent check of one successful write

    sealed record Expect
    {
        public Ds2WriterOptions Options { get; init; } = new();
    }

    WriteResult WriteOk(string input, WritePlan plan, string tag, Ds2WriterOptions? opt = null, bool idempotence = true)
    {
        opt ??= new Ds2WriterOptions();
        string outp = Out(tag);
        var res = new Ds2SaveWriter(null, opt).Write(input, outp, plan);
        Assert.True(res.Ok, $"{tag}: refused: {string.Join(" | ", res.Problems)}");
        Assert.True(File.Exists(outp));
        Assert.False(File.Exists(outp + ".ds2w-tmp"), "temp file left");
        Assert.False(File.Exists(outp + ".rejected"));
        CheckWritten(input, outp, plan, res, opt, tag);
        if (idempotence)
        {
            // the same plan applied to the output changes nothing
            string again = Out(tag + "-again");
            var res2 = new Ds2SaveWriter(null, opt).Write(outp, again, plan);
            Assert.True(res2.Ok, $"{tag}: re-apply refused: {string.Join(" | ", res2.Problems)}");
            Assert.True(res2.ChangedEntries.Count == 0, $"{tag}: re-applying the plan changed {string.Join(",", res2.ChangedEntries)}");
            Assert.True(File.ReadAllBytes(outp).AsSpan().SequenceEqual(File.ReadAllBytes(again)), $"{tag}: re-apply not byte-identical");
            File.Delete(again);
        }
        return res;
    }

    void CheckWritten(string input, string output, WritePlan plan, WriteResult res, Ds2WriterOptions opt, string tag)
    {
        var a = Ds2Indep.Load(input);
        var b = Ds2Indep.Load(output);
        int slot = plan.Slot;
        string chrName = $"USER_DATA{slot:D3}";

        // ---- container
        Assert.Empty(b.Problems);
        Assert.Equal(a.Raw.Length, b.Raw.Length);
        Assert.True(a.Raw.AsSpan(0, a.DataStart).SequenceEqual(b.Raw.AsSpan(0, b.DataStart)), $"{tag}: BND4 header changed");
        Assert.Equal(a.Entries, b.Entries);
        var changed = new List<string>();
        var inBlob = new bool[a.Raw.Length];
        foreach (var (name, off, size) in a.Entries)
        {
            bool same = a.Raw.AsSpan(off, size).SequenceEqual(b.Raw.AsSpan(off, size));
            if (!same)
            {
                changed.Add(name);
                Assert.True(a.Raw.AsSpan(off + 16, 16).SequenceEqual(b.Raw.AsSpan(off + 16, 16)), $"{tag}: {name} IV changed");
                Assert.Equal(a.Plain[name].Length, b.Plain[name].Length);
                int len = (int)Ds2Indep.U32(a.Plain[name], 0);
                Assert.Equal((uint)len, Ds2Indep.U32(b.Plain[name], 0));
                Assert.True(a.Plain[name].AsSpan(4 + len).SequenceEqual(b.Plain[name].AsSpan(4 + len)), $"{tag}: {name} padding changed");
                for (int i = off; i < off + size; i++) inBlob[i] = true;
            }
            else Assert.True(a.Plain[name].AsSpan().SequenceEqual(b.Plain[name]));
        }
        for (int i = 0; i < a.Raw.Length; i++)
            if (!inBlob[i] && a.Raw[i] != b.Raw[i]) Assert.Fail($"{tag}: raw byte 0x{i:X} changed outside the re-encrypted entries");
        Assert.Subset(new HashSet<string> { chrName, "USER_DATA000", "USER_DATA022" }, changed.ToHashSet());
        Assert.Equal(changed.OrderBy(x => x), res.ChangedEntries.OrderBy(x => x));

        // ---- byte ranges a plan may touch (stricter than the writer's own list)
        var ca = a.Chr(slot); var cb = b.Chr(slot);
        int r0 = Ds2Indep.Sum0 + Ds2Indep.SumStride * (slot - 1), r22 = Ds2Indep.Sum22 + Ds2Indep.SumStride * (slot - 1);
        var chrOk = new List<(int, int)>();
        var sumOk0 = new List<(int, int)>(); var sumOk22 = new List<(int, int)>();
        if (plan.Stats != null)
        {
            chrOk.Add((0x24, 0x36)); chrOk.Add((0x3C, 0x40));
            foreach (var (l, r) in new[] { (sumOk0, r0), (sumOk22, r22) }) { l.Add((r + 0x20, r + 0x32)); l.Add((r + 0x80, r + 0x82)); }
        }
        if (plan.Souls != null) chrOk.Add((0x40, 0x4C));
        if (plan.Name != null)
        {
            chrOk.Add((0x3C4, 0x3C4 + 34));
            foreach (var (l, r) in new[] { (sumOk0, r0), (sumOk22, r22) }) l.Add((r + 0x36, r + 0x36 + 34));
        }
        if (plan.Items != null)
        {
            chrOk.Add((0x190, 0x240)); chrOk.Add((0x1E30, 0x10E20)); chrOk.Add((0x10E34, 0x11DF4)); chrOk.Add((0x11E34, 0x11E98));
            sumOk22.Add((r22 - 0xB0, r22));
        }
        if (plan.MakeLastPlayed) { sumOk0.Add((0x370, 0x374)); sumOk22.Add((0x24, 0x28)); }
        // attunement (docs/research/ds2-attunement.md): 14 u32 ids at +0x208, index-table positions 28-41, the selected byte
        var attOk = new List<(int, int)> { (0x208, 0x240), (0x11E34 + 2 * 28, 0x11E34 + 2 * 42), (0x10E31, 0x10E32) };
        if (plan.Attuned != null)
        {
            chrOk.AddRange(attOk);
            sumOk22.Add((r22 - 0xB0, r22));
            // the writer updates USER_DATA000's copy too when it mirrored the character (seen on a launcher-written MASTER slot)
            if (a.H0.AsSpan(r0 - 0xB0, 0xB0).SequenceEqual(ca.AsSpan(0x190, 0xB0))) sumOk0.Add((r0 - 0xB0, r0));
        }
        AssertOnlyIn(ca, cb, chrOk, $"{tag} {chrName}");
        AssertOnlyIn(a.H0, b.H0, sumOk0, $"{tag} USER_DATA000");
        AssertOnlyIn(a.H22, b.H22, sumOk22, $"{tag} USER_DATA022");

        // ---- expected scalar state (own model)
        string oldName = Ds2Indep.Name(ca, 0x3C4);
        string wantName = plan.Name ?? oldName;
        Assert.Equal(wantName, Ds2Indep.Name(cb, 0x3C4));
        if (plan.Name != null && plan.Name != oldName)
        {
            Assert.Equal(wantName, Ds2Indep.Name(b.H0, r0 + 0x36));
            Assert.Equal(wantName, Ds2Indep.Name(b.H22, r22 + 0x36));
        }
        int[] wantStats = new int[9];
        for (int k = 0; k < 9; k++) wantStats[k] = plan.Stats?[k] ?? Ds2Indep.U16(ca, Ds2Indep.MenuToOffset[k]);
        for (int k = 0; k < 9; k++) Assert.Equal(wantStats[k], Ds2Indep.U16(cb, Ds2Indep.MenuToOffset[k]));
        if (plan.Stats != null)
        {
            int sl = wantStats.Sum() - 53;
            Assert.Equal((uint)sl, Ds2Indep.U32(cb, 0x3C));
            foreach (var (h, r) in new[] { (b.H0, r0), (b.H22, r22) })
            {
                Assert.True(h.AsSpan(r + 0x20, 18).SequenceEqual(cb.AsSpan(0x24, 18)), $"{tag}: summary stats do not mirror");
                Assert.Equal((ushort)sl, Ds2Indep.U16(h, r + 0x80));
            }
        }
        if (plan.Souls != null)
        {
            long souls = plan.Souls.Value, old = Ds2Indep.U32(ca, 0x40), gain = Math.Max(0, souls - old);
            Assert.Equal((uint)souls, Ds2Indep.U32(cb, 0x40));
            foreach (int o in new[] { 0x44, 0x48 })
            {
                long m = Ds2Indep.U32(ca, o);
                long want = Math.Max(m, Math.Max(souls, Math.Min(999_999_999, m + gain))); // documented rule; never lowered
                Assert.True(want == Ds2Indep.U32(cb, o), $"{tag}: soul memory +0x{o:X} {Ds2Indep.U32(cb, o)}, want {want} (old {m}, souls {old}->{souls})");
            }
        }
        if (plan.MakeLastPlayed)
        {
            Assert.Equal((uint)(slot - 1), Ds2Indep.U32(b.H0, 0x370));
            Assert.Equal((uint)(slot - 1), Ds2Indep.U32(b.H22, 0x24));
        }

        // ---- reference editors (alfizari character edits + SaveDev summary edits) for the scalar fields
        if (plan.Items == null)
        {
            var (refChr, ref0, ref22) = ReferenceScalarEdit(a, plan);
            // alfizari clears 16 characters; the writer (= SaveDev) clears max(old, new) + 1. They agree when the old name's
            // tail is zero, which is checked here instead of assumed.
            bool tailZero = !ca.AsSpan(0x3C4 + 2 * (oldName.Length + 1), Math.Max(0, 32 - 2 * (oldName.Length + 1))).ContainsAnyExcept((byte)0);
            if (plan.Name == null || plan.Name == oldName || tailZero)
            {
                if (plan.Name != null && plan.Name != oldName) refChr.AsSpan(0x3C4 + 32, 2).Clear(); // SaveDev also clears a 16-char name's terminator slot
                AssertSameExcept(refChr, cb, [(0x44, 0x4C), .. (plan.Attuned != null ? attOk : [])], $"{tag}: character entry vs alfizari reference");
            }
            AssertSameExcept(ref0, b.H0, [(0x370, 0x374), .. (plan.Attuned != null ? [(r0 - 0xB0, r0)] : Array.Empty<(int, int)>())], $"{tag}: USER_DATA000 vs SaveDev reference");
            AssertSameExcept(ref22, b.H22, [(0x24, 0x28), .. (plan.Attuned != null ? [(r22 - 0xB0, r22)] : Array.Empty<(int, int)>())], $"{tag}: USER_DATA022 vs SaveDev reference");
        }

        // ---- inventory and equipment (own model)
        if (plan.Items != null) CheckInventory(a, b, plan, opt, tag);
        else if (plan.Attuned != null) AssertOnlyIn(ca.AsSpan(0, 0x11E98).ToArray(), cb.AsSpan(0, 0x11E98).ToArray(), [.. chrOk.Where(r => r.Item1 >= 0x190)], $"{tag}: equipment and inventory");
        else
        {
            Assert.True(ca.AsSpan(0x190, 0xB0).SequenceEqual(cb.AsSpan(0x190, 0xB0)));
            Assert.True(ca.AsSpan(0x1E30, 0x11E98 - 0x1E30).SequenceEqual(cb.AsSpan(0x1E30, 0x11E98 - 0x1E30)));
        }
        if (plan.Attuned != null) CheckAttuned(a, b, plan, tag);

        // ---- the repo's reader agrees with the independent decode
        CrossCheckReader(output, slot, b, tag);
        // ---- every other slot is untouched (character entries are covered by the entry check; summaries here)
        for (int s = 1; s <= 10; s++)
        {
            if (s == slot) continue;
            int o0 = Ds2Indep.Sum0 + Ds2Indep.SumStride * (s - 1) - 0x154, o22 = Ds2Indep.Sum22 + Ds2Indep.SumStride * (s - 1) - 0x154;
            Assert.True(a.H0.AsSpan(o0, 0x154 + 0x90).SequenceEqual(b.H0.AsSpan(o0, 0x154 + 0x90)), $"{tag}: summary of slot {s} changed");
            Assert.True(a.H22.AsSpan(o22, 0x154 + 0x90).SequenceEqual(b.H22.AsSpan(o22, 0x154 + 0x90)), $"{tag}: summary copy of slot {s} changed");
        }
    }

    static void AssertOnlyIn(byte[] a, byte[] b, List<(int Start, int End)> ok, string what)
    {
        Assert.Equal(a.Length, b.Length);
        for (int i = 0; i < a.Length; i++)
            if (a[i] != b[i] && !ok.Any(r => i >= r.Start && i < r.End)) Assert.Fail($"{what}: byte +0x{i:X} changed outside the plan's fields");
    }

    static void AssertSameExcept(byte[] want, byte[] got, (int, int)[] skip, string what)
    {
        for (int i = 0; i < want.Length; i++)
            if (want[i] != got[i] && !skip.Any(r => i >= r.Item1 && i < r.Item2)) Assert.Fail($"{what}: byte +0x{i:X} is {got[i]:X2}, the reference wrote {want[i]:X2}");
    }

    /// <summary>
    /// alfizari src/ds2.py (offsets there are 4 lower): change_name writes 32 bytes (the name, zero-padded); change_stats writes
    /// each u16 at Vigor 32 ... Adaptability 48 and "Level" at 0x38 (u16); change_souls writes souls at 60. SaveDev.cs: both
    /// summaries get the name (WriteName), the 9 stats (+0x20, character order) and the SL (u16 +0x80).
    /// </summary>
    static (byte[] Chr, byte[] H0, byte[] H22) ReferenceScalarEdit(Ds2Indep a, WritePlan plan)
    {
        int slot = plan.Slot;
        byte[] c = (byte[])a.Chr(slot).Clone(), h0 = (byte[])a.H0.Clone(), h22 = (byte[])a.H22.Clone();
        string old = Ds2Indep.Name(c, 0x3C4);
        if (plan.Name != null && plan.Name != old)
        {
            var nb = new byte[32];
            Encoding.Unicode.GetBytes(plan.Name).CopyTo(nb, 0);
            nb.CopyTo(c, 960 + 4);
            foreach (var (h, r) in new[] { (h0, Ds2Indep.Sum0), (h22, Ds2Indep.Sum22) })
            {
                int at = r + Ds2Indep.SumStride * (slot - 1) + 0x36;
                h.AsSpan(at, 2 * (Math.Max(old.Length, plan.Name.Length) + 1)).Clear();
                Encoding.Unicode.GetBytes(plan.Name).CopyTo(h, at);
            }
        }
        if (plan.Stats != null)
        {
            // alfizari's names: Vigor 32, Endurance 34, Vitality 36, Attunement 38, Strength 40, Dexterity 42, Intelligence 44,
            // Faith 46, Adaptability 48. Plan (menu) order: VGR END VIT ATN STR DEX ADP INT FTH.
            int[] alf = [32, 34, 36, 38, 40, 42, 48, 44, 46];
            for (int k = 0; k < 9; k++) BinaryPrimitives.WriteUInt16LittleEndian(c.AsSpan(alf[k] + 4), (ushort)plan.Stats[k]);
            int sl = plan.Stats.Sum() - 53;
            BinaryPrimitives.WriteUInt16LittleEndian(c.AsSpan(0x38 + 4), (ushort)sl);
            foreach (var (h, r) in new[] { (h0, Ds2Indep.Sum0), (h22, Ds2Indep.Sum22) })
            {
                int at = r + Ds2Indep.SumStride * (slot - 1);
                c.AsSpan(0x24, 18).CopyTo(h.AsSpan(at + 0x20));
                BinaryPrimitives.WriteUInt16LittleEndian(h.AsSpan(at + 0x80), (ushort)sl);
            }
        }
        if (plan.Souls != null) BinaryPrimitives.WriteUInt32LittleEndian(c.AsSpan(60 + 4), (uint)plan.Souls.Value);
        return (c, h0, h22);
    }

    void CheckInventory(Ds2Indep a, Ds2Indep b, WritePlan plan, Ds2WriterOptions opt, string tag)
    {
        int slot = plan.Slot;
        var ca = a.Chr(slot); var cb = b.Chr(slot);
        var inMain = Ds2Indep.List(ca, false); var inKey = Ds2Indep.List(ca, true);
        var outMain = Ds2Indep.List(cb, false); var outKey = Ds2Indep.List(cb, true);
        var inAll = inMain.Concat(inKey).ToList(); var outAll = outMain.Concat(outKey).ToList();

        // contiguous lists
        Assert.True(outMain.Select((r, i) => r.Pos == i).All(x => x), $"{tag}: main list has gaps");
        Assert.True(outKey.Select((r, i) => r.Pos == i).All(x => x), $"{tag}: key list has gaps");
        for (int i = 0x10E20; i < 0x10E34; i++)
            Assert.True(ca[i] == cb[i] || plan.Attuned != null && i == 0x10E31, $"{tag}: byte +0x{i:X} between the lists changed");

        // multiset = plan + kept gestures
        var want = plan.Items!.Select(p => Ds2Indep.NormKey(p.Id, Ds2Indep.Stackable(p.Id) ? p.Quantity : 1,
            p.Category is ItemCategory.Weapon or ItemCategory.Armor ? p.Upgrade : 0, p.Category == ItemCategory.Weapon ? Inf(p.Infusion) : 0)).ToList();
        foreach (var g in inKey.Where(r => Ds2Indep.IsGesture(r.Id)).GroupBy(r => r.Id))
        {
            int planned = plan.Items!.Count(p => p.Id == g.Key);
            want.AddRange(g.Skip(planned).Select(r => r.Norm));
        }
        var got = outAll.Select(r => r.Norm).ToList();
        Assert.True(Same(want, got), $"{tag}: inventory multiset differs: missing [{string.Join(",", Minus(want, got).Take(6))}] extra [{string.Join(",", Minus(got, want).Take(6))}]");

        // every output record is an input record (bytes 0-8 and 14-16 kept; +8 kept unless a stack count changed) or a new one
        var pool = inAll.ToList();
        var fileRecs = new List<Ds2Indep.Rec>();
        for (int s = 1; s <= 10; s++) if (a.Occupied(s)) { fileRecs.AddRange(Ds2Indep.List(a.Chr(s), false)); fileRecs.AddRange(Ds2Indep.List(a.Chr(s), true)); }
        foreach (var (list, key) in new[] { (outMain, false), (outKey, true) })
        {
            int lastOld = -1; bool inNew = false;
            foreach (var r in list)
            {
                var src = !inNew ? pool.FirstOrDefault(x => x.Key == key && x.Pos > lastOld && x.Id == r.Id && x.B.AsSpan(0, 8).SequenceEqual(r.B.AsSpan(0, 8))
                    && x.B.AsSpan(14, 2).SequenceEqual(r.B.AsSpan(14, 2))
                    && (x.B.AsSpan(8, 4).SequenceEqual(r.B.AsSpan(8, 4)) || Ds2Indep.Stackable(r.Id) && x.B.AsSpan(10, 2).SequenceEqual(r.B.AsSpan(10, 2)) && Ds2Indep.U16(x.B, 8) != 0)
                    && (Ds2Indep.Category(r.Id) is ItemCategory.Weapon or ItemCategory.Armor || x.B[12] == r.B[12])
                    && (Ds2Indep.Category(r.Id) == ItemCategory.Weapon || x.B[13] == r.B[13])) : null;
                if (src != null) { pool.Remove(src); lastOld = src.Pos; continue; }
                inNew = true; // kept records come first in their old order, then new ones
                Assert.True(Ds2Indep.U32(r.B, 4) == 0 && r.B[14] == 0 && r.B[15] == 0, $"{tag}: new record {r.Id} has +4/+14 set");
                var same = fileRecs.Where(x => x.Id == r.Id).ToList();
                bool expectKey = Ds2SaveWriter.GoesToKeyList(r.Id, same.Count > 0 ? same[0].Key : null);
                Assert.True(expectKey == key, $"{tag}: new record {r.Id} in the {(key ? "key" : "main")} list");
                switch (Ds2Indep.Category(r.Id))
                {
                    case ItemCategory.Goods or ItemCategory.Ammo or ItemCategory.Other:
                        Assert.True(r.B[10] == 0 && r.B[11] == 0 && r.B[12] == 0 && r.B[13] == 0, $"{tag}: new stack {r.Id} has extra bytes");
                        break;
                    case ItemCategory.Spell:
                        Assert.True(same.Count > 0 && same[0].B.AsSpan(8, 4).SequenceEqual(r.B.AsSpan(8, 4)), $"{tag}: new spell {r.Id} +8 not copied");
                        break;
                    default:
                        float d = BitConverter.ToSingle(r.B, 8);
                        var durs = same.Select(x => BitConverter.ToSingle(x.B, 8)).Where(f => float.IsFinite(f) && f > 0 && f < 10000).ToList();
                        var table = opt.Durability ?? (opt.UseDefaultParamTables ? Ds2ParamTables.Default?.Durability : null);
                        float wantD = table != null && table.TryGetValue(r.Id, out var full) ? full : durs.Count > 0 ? durs.Max() : opt.NewItemDurability!.Value;
                        Assert.True(d == wantD, $"{tag}: new {r.Id} durability {d}, want {wantD}");
                        if (Ds2Indep.Category(r.Id) == ItemCategory.Ring) Assert.True(r.B[12] == 0 && r.B[13] == 0);
                        break;
                }
            }
        }

        // equip table: every entry points at a record of the id array's id; no record twice; gestures point at gestures
        var used = new HashSet<int>();
        for (int t = 0; t < 42; t++)
        {
            uint id = Ds2Indep.U32(cb, Ds2Indep.Slots[t].IdOff);
            int idx = Ds2Indep.U16(cb, 0x11E34 + 2 * t);
            if (idx == 0xFFFF) { Assert.True(Ds2Indep.IsEmptyEquip(id), $"{tag}: table pos {t} empty but id {id}"); continue; }
            var r = Ds2Indep.AtGlobal(cb, idx);
            Assert.True(r != null && r.Id == Ds2Indep.RecordIdForSlot(t, id), $"{tag}: table pos {t} index 0x{idx:X} does not hold {id}");
            Assert.True(used.Add(idx), $"{tag}: record 0x{idx:X} equipped twice");
        }
        for (int g = 0; g < 8; g++)
        {
            int idx = Ds2Indep.U16(cb, 0x11E88 + 2 * g);
            if (idx == 0xFFFF) continue;
            var r = Ds2Indep.AtGlobal(cb, idx);
            Assert.True(idx >= 0xF00 && r != null && Ds2Indep.IsGesture(r.Id), $"{tag}: gesture shortcut {g} broken");
        }
        // gestures shortcuts that pointed at a kept gesture still point at the same gesture id
        for (int g = 0; g < 8; g++)
        {
            int i0 = Ds2Indep.U16(ca, 0x11E88 + 2 * g), i1 = Ds2Indep.U16(cb, 0x11E88 + 2 * g);
            if (i0 == 0xFFFF) { Assert.Equal(0xFFFF, i1); continue; }
            Assert.Equal(Ds2Indep.AtGlobal(ca, i0)!.Id, Ds2Indep.AtGlobal(cb, i1)!.Id);
        }

        // planned loadout
        var e = plan.Equipped;
        var plannedPos = new HashSet<int>();
        if (e != null)
        {
            void Check(int t, int? i)
            {
                plannedPos.Add(t);
                uint id = Ds2Indep.U32(cb, Ds2Indep.Slots[t].IdOff);
                int idx = Ds2Indep.U16(cb, 0x11E34 + 2 * t);
                if (i == null) { Assert.True(idx == 0xFFFF && Ds2Indep.IsEmptyEquip(id), $"{tag}: pos {t} should be empty"); return; }
                var p = plan.Items![i.Value];
                Assert.Equal(p.Id, Ds2Indep.RecordIdForSlot(t, id));
                var r = Ds2Indep.AtGlobal(cb, idx)!;
                Assert.Equal(Ds2Indep.NormKey(p.Id, Ds2Indep.Stackable(p.Id) ? p.Quantity : 1, p.Category is ItemCategory.Weapon or ItemCategory.Armor ? p.Upgrade : 0,
                    p.Category == ItemCategory.Weapon ? Inf(p.Infusion) : 0), r.Norm);
            }
            for (int k = 0; k < 3; k++) { Check(Ds2Indep.TablePosRight(k), e.RightHand[k]); Check(Ds2Indep.TablePosLeft(k), e.LeftHand[k]); }
            Check(6, e.Head); Check(7, e.Chest); Check(8, e.Hands); Check(9, e.Legs);
            for (int k = 0; k < 4; k++) Check(10 + k, e.Rings[k]);
            if (e.Arrows != null) for (int k = 0; k < 2; k++) Check(14 + k, e.Arrows.ElementAtOrDefault(k)); // ammo: table 14-15 arrows, 16-17 bolts
            if (e.Bolts != null) for (int k = 0; k < 2; k++) Check(16 + k, e.Bolts.ElementAtOrDefault(k));
        }
        if (plan.Attuned != null) for (int t = 28; t < 42; t++) plannedPos.Add(t); // CheckAttuned
        // unplanned slots: same id or emptied; emptied only when copies of that id were removed
        var inCount = inAll.GroupBy(r => r.Id).ToDictionary(g => g.Key, g => g.Count());
        var outCount = outAll.GroupBy(r => r.Id).ToDictionary(g => g.Key, g => g.Count());
        for (int t = 0; t < 42; t++)
        {
            if (plannedPos.Contains(t)) continue;
            uint id0 = Ds2Indep.U32(ca, Ds2Indep.Slots[t].IdOff), id1 = Ds2Indep.U32(cb, Ds2Indep.Slots[t].IdOff);
            int idx0 = Ds2Indep.U16(ca, 0x11E34 + 2 * t), idx1 = Ds2Indep.U16(cb, 0x11E34 + 2 * t);
            if (idx0 == 0xFFFF) { Assert.Equal(0xFFFF, idx1); Assert.Equal(id0, id1); continue; }
            if (idx1 != 0xFFFF) { Assert.Equal(id0, id1); continue; }
            int rid = Ds2Indep.RecordIdForSlot(t, id0);
            Assert.True(outCount.GetValueOrDefault(rid) < inCount.GetValueOrDefault(rid), $"{tag}: pos {t} ({rid}) unequipped although no copy was removed");
        }

        // USER_DATA022 keeps mirroring the character's equip ids when it did before; USER_DATA000's pattern is untouched
        int r22 = Ds2Indep.Sum22 + Ds2Indep.SumStride * (slot - 1), r0 = Ds2Indep.Sum0 + Ds2Indep.SumStride * (slot - 1);
        if (a.H22.AsSpan(r22 - 0xB0, 0xB0).SequenceEqual(ca.AsSpan(0x190, 0xB0)))
            Assert.True(b.H22.AsSpan(r22 - 0xB0, 0xB0).SequenceEqual(cb.AsSpan(0x190, 0xB0)), $"{tag}: USER_DATA022 equip copy no longer mirrors");
        else Assert.True(a.H22.AsSpan(r22 - 0xB0, 0xB0).SequenceEqual(b.H22.AsSpan(r22 - 0xB0, 0xB0)));
        if (a.H0.AsSpan(r0 - 0xB0, 0xB0).SequenceEqual(ca.AsSpan(0x190, 0xB0)) && plan.Attuned != null)
            Assert.True(b.H0.AsSpan(r0 - 0xB0, 0xB0).SequenceEqual(cb.AsSpan(0x190, 0xB0)), $"{tag}: USER_DATA000 equip copy no longer mirrors");
        else Assert.True(a.H0.AsSpan(r0 - 0xB0, 0xB0).SequenceEqual(b.H0.AsSpan(r0 - 0xB0, 0xB0)));
    }

    /// <summary>Own model of the attunement write: spells packed from slot 1, each id at +0x208 + 4k and its index-table entry
    /// (position 28 + k) on a main-list record of that id, no record twice, the rest (-1, 0xFFFF); a spell attuned before the
    /// write keeps its record when the inventory is not rewritten; the selected byte stays when in range, else 0.</summary>
    static void CheckAttuned(Ds2Indep a, Ds2Indep b, WritePlan plan, string tag)
    {
        var ca = a.Chr(plan.Slot); var cb = b.Chr(plan.Slot);
        var want = plan.Attuned!;
        var recs = new HashSet<int>();
        for (int k = 0; k < 14; k++)
        {
            uint id = Ds2Indep.U32(cb, 0x208 + 4 * k);
            int idx = Ds2Indep.U16(cb, 0x11E34 + 2 * (28 + k));
            if (k >= want.Count) { Assert.True(id == 0xFFFFFFFF && idx == 0xFFFF, $"{tag}: spell slot {k} should be empty, holds ({(int)id}, 0x{idx:X})"); continue; }
            Assert.True(id == (uint)want[k], $"{tag}: spell slot {k} id {(int)id}, planned {want[k]}");
            var r = Ds2Indep.AtGlobal(cb, idx);
            Assert.True(idx < 0xF00 && r != null && r.Id == want[k], $"{tag}: spell slot {k} index 0x{idx:X} is not a main-list record of {want[k]}");
            Assert.True(recs.Add(idx), $"{tag}: record 0x{idx:X} attuned twice");
            if (plan.Items == null)
                for (int j = 0; j < 14; j++)
                    if (Ds2Indep.U32(ca, 0x208 + 4 * j) == (uint)want[k])
                    { Assert.True(Ds2Indep.U16(ca, 0x11E34 + 2 * (28 + j)) == idx, $"{tag}: spell {want[k]} moved to another record"); break; }
        }
        byte sel0 = ca[0x10E31], sel1 = cb[0x10E31];
        Assert.True(want.Count == 0 ? sel1 == sel0 : sel1 == (sel0 < want.Count ? sel0 : 0), $"{tag}: selected spell byte {sel0:X2} -> {sel1:X2} for {want.Count} spell(s)");
    }

    static int Inf(string? s)
    {
        if (string.IsNullOrEmpty(s)) return 0;
        string[] names = ["Normal", "Fire", "Magic", "Lightning", "Dark", "Poison", "Bleed", "Raw", "Enchanted", "Mundane"];
        int i = Array.FindIndex(names, n => string.Equals(n, s, StringComparison.OrdinalIgnoreCase));
        if (i >= 0) return i;
        if (s.StartsWith("Unknown(") && int.TryParse(s[8..^1], out int v)) return v;
        throw new ArgumentException(s);
    }

    static bool Same(List<string> a, List<string> b) => Minus(a, b).Count == 0 && Minus(b, a).Count == 0;
    static List<string> Minus(List<string> a, List<string> b)
    {
        var rest = b.GroupBy(x => x).ToDictionary(g => g.Key, g => g.Count());
        var o = new List<string>();
        foreach (var x in a) { if (rest.TryGetValue(x, out int n) && n > 0) rest[x] = n - 1; else o.Add(x); }
        return o;
    }

    static void CrossCheckReader(string output, int slot, Ds2Indep b, string tag)
    {
        var g = new Ds2SaveReader().ReadSlot(Ds2SaveFile.Open(output), slot)!;
        var c = b.Chr(slot);
        Assert.Equal(Ds2Indep.Name(c, 0x3C4), g.Name);
        string[] menu = ["VGR", "END", "VIT", "ATN", "STR", "DEX", "ADP", "INT", "FTH"];
        for (int k = 0; k < 9; k++) Assert.Equal(Ds2Indep.U16(c, Ds2Indep.MenuToOffset[k]), g.Stats.First(s => s.Key == menu[k]).Value);
        Assert.Equal((int)Ds2Indep.U32(c, 0x3C), g.SoulLevel);
        Assert.Equal(Ds2Indep.U32(c, 0x40), g.Souls);
        Assert.Equal(Math.Max(Ds2Indep.U32(c, 0x44), Ds2Indep.U32(c, 0x48)), g.SoulMemory);
        string[] inf = ["Normal", "Fire", "Magic", "Lightning", "Dark", "Poison", "Bleed", "Raw", "Enchanted", "Mundane"];
        var mine = Ds2Indep.List(c, false).Concat(Ds2Indep.List(c, true)).Where(r => r.Id is not (0 or -1)).Select(r =>
        {
            var cat = Ds2Indep.Category(r.Id);
            string? i = cat == ItemCategory.Weapon && r.B[13] > 0 ? (r.B[13] < 10 ? inf[r.B[13]] : $"Unknown({r.B[13]})") : null;
            return $"{cat}:{r.Id}:{(Ds2Indep.Stackable(r.Id) ? Math.Max(1, (int)Ds2Indep.U16(r.B, 8)) : 1)}:{(cat is ItemCategory.Weapon or ItemCategory.Armor ? r.B[12] : 0)}:{i}";
        }).ToList();
        var theirs = g.Inventory.Select(x => $"{x.Category}:{x.Id}:{x.Quantity}:{x.Upgrade}:{x.Infusion}").ToList();
        Assert.True(Same(mine, theirs), $"{tag}: reader inventory differs from the independent decode");
        int? Id(int t)
        {
            uint v = Ds2Indep.U32(c, Ds2Indep.Slots[t].IdOff);
            return Ds2Indep.IsEmptyEquip(v) ? null : Ds2Indep.RecordIdForSlot(t, v);
        }
        var lo = g.Equipped!;
        for (int k = 0; k < 3; k++) { Assert.Equal(Id(2 * k), lo.RightHand[k]); Assert.Equal(Id(2 * k + 1), lo.LeftHand[k]); }
        Assert.Equal(Id(6), lo.Head); Assert.Equal(Id(7), lo.Chest); Assert.Equal(Id(8), lo.Hands); Assert.Equal(Id(9), lo.Legs);
        for (int k = 0; k < 4; k++) Assert.Equal(Id(10 + k), lo.Rings[k]);
        for (int k = 0; k < 14; k++) Assert.Equal(Id(28 + k), lo.Spells[k]);
    }

    void Refused(string input, WritePlan plan, string tag, string? expect = null, Ds2WriterOptions? opt = null)
    {
        string outp = Out(tag);
        var res = new Ds2SaveWriter(null, opt).Write(input, outp, plan);
        Assert.False(res.Ok, $"{tag}: was accepted");
        Assert.NotEmpty(res.Problems);
        if (expect != null) Assert.True(res.Problems.Any(p => p.Contains(expect, StringComparison.OrdinalIgnoreCase)), $"{tag}: problems [{string.Join(" | ", res.Problems)}] do not mention \"{expect}\"");
        Assert.False(File.Exists(outp), $"{tag}: a refused plan left a file at the output path");
        Assert.False(File.Exists(outp + ".ds2w-tmp"), $"{tag}: temp file left");
    }

    // =====================================================================================================================
    // (a) no-op

    [Ds2SavesFact]
    public void A_NoOpAndIdentityPlans_AreByteIdentical()
    {
        foreach (var (label, path, slot) in AllSlots())
        {
            string outp = Out($"noop-{label}-{slot}");
            var res = new Ds2SaveWriter().Write(path, outp, new WritePlan { Game = Game.Ds2, Slot = slot });
            Assert.True(res.Ok, string.Join("|", res.Problems));
            Assert.Empty(res.ChangedEntries);
            Assert.True(File.ReadAllBytes(path).AsSpan().SequenceEqual(File.ReadAllBytes(outp)), $"noop {label} {slot}");

            // a no-op MakeLastPlayed on the slot the field already names, and the identity plan
            var plan = Ds2SaveWriter.CurrentPlan(path, slot);
            var a = Ds2Indep.Load(path);
            var ca = a.Chr(slot);
            var inAll = Ds2Indep.List(ca, false).Concat(Ds2Indep.List(ca, true)).ToList();
            bool gaps = inAll.Where(r => !r.Key).Select((r, i) => r.Pos != i).Any(x => x) || inAll.Where(r => r.Key).Select((r, i) => r.Pos != i).Any(x => x);
            bool summariesMirror = new[] { (a.H0, Ds2Indep.Sum0), (a.H22, Ds2Indep.Sum22) }.All(x =>
                x.Item1.AsSpan(x.Item2 + Ds2Indep.SumStride * (slot - 1) + 0x20, 18).SequenceEqual(ca.AsSpan(0x24, 18)));
            if (!summariesMirror) plan = plan with { Name = null, Stats = null, SoulLevel = null }; // refused by design (SaveDev's rule)
            string outI = Out($"identity-{label}-{slot}");
            var r2 = new Ds2SaveWriter().Write(path, outI, plan);
            Assert.True(r2.Ok, $"identity {label} {slot}: {string.Join("|", r2.Problems)}");
            if (!gaps) Assert.True(File.ReadAllBytes(path).AsSpan().SequenceEqual(File.ReadAllBytes(outI)), $"identity {label} {slot} changed bytes");
            else
            {
                Assert.Equal([$"USER_DATA{slot:D3}"], r2.ChangedEntries);
                CheckWritten(path, outI, plan, r2, new Ds2WriterOptions(), $"identity-{label}-{slot}");
            }
        }
        _fx.AssertOriginalsUnchanged();
    }

    // =====================================================================================================================
    // (b) random name / stats / souls / last-played plans

    static readonly string NameChars = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789 -_.'!äöüßéçñ漢字カタカナ한국";

    static string RandomName(Random rng) => new(Enumerable.Range(0, rng.Next(1, 14)).Select(_ => NameChars[rng.Next(NameChars.Length)]).ToArray());

    [Ds2SavesFact]
    public void B_RandomScalarPlans_EverySlot()
    {
        var rng = new Random(Seed);
        int n = Ds2V.Env("DS2W_SCALAR", 30);
        int written = 0;
        foreach (var (label, path, slot) in AllSlots())
        {
            var a = Ds2Indep.Load(path);
            var ca = a.Chr(slot);
            bool mirrors = new[] { (a.H0, Ds2Indep.Sum0), (a.H22, Ds2Indep.Sum22) }.All(x =>
            {
                int r = x.Item2 + Ds2Indep.SumStride * (slot - 1);
                return x.Item1.AsSpan(r + 0x20, 18).SequenceEqual(ca.AsSpan(0x24, 18)) && Ds2Indep.Name(x.Item1, r + 0x36) == Ds2Indep.Name(ca, 0x3C4);
            });
            for (int i = 0; i < n; i++)
            {
                int[] stats;
                do stats = Enumerable.Range(0, 9).Select(_ => rng.Next(4) == 0 ? rng.Next(1, 100) : rng.Next(1, 40)).ToArray(); while (stats.Sum() - 53 < 1);
                var plan = new WritePlan
                {
                    Game = Game.Ds2,
                    Slot = slot,
                    Name = rng.Next(3) == 0 ? null : RandomName(rng),
                    Stats = rng.Next(3) == 0 ? null : stats,
                    Souls = rng.Next(3) == 0 ? null : rng.Next(5) switch { 0 => 0, 1 => 999_999_999, _ => rng.NextInt64(0, 1_000_000_000) },
                    MakeLastPlayed = rng.Next(3) == 0,
                };
                if (plan.Stats != null && rng.Next(2) == 0) plan = plan with { SoulLevel = plan.Stats.Sum() - 53 };
                string tag = $"scalar-{label}-{slot}-{i}";
                if (!mirrors && (plan.Name != null || plan.Stats != null))
                {
                    Refused(path, plan, tag, "summary");
                    continue;
                }
                WriteOk(path, plan, tag, idempotence: i % 3 == 0);
                written++;
            }
            // edges: 13-character name, 1-character name, rename then rename back, souls to 0 and back
            if (mirrors)
            {
                WriteOk(path, new WritePlan { Game = Game.Ds2, Slot = slot, Name = "ABCDEFGHIJKLM" }, $"name13-{label}-{slot}");
                WriteOk(path, new WritePlan { Game = Game.Ds2, Slot = slot, Name = "Z" }, $"name1-{label}-{slot}");
                WriteOk(path, new WritePlan { Game = Game.Ds2, Slot = slot, Stats = [99, 99, 99, 99, 99, 99, 99, 99, 99], SoulLevel = 838 }, $"max-{label}-{slot}");
            }
            WriteOk(path, new WritePlan { Game = Game.Ds2, Slot = slot, Souls = 0 }, $"souls0-{label}-{slot}");
            written += 4;
        }
        Assert.True(written >= Math.Min(n, 1));
        _fx.AssertOriginalsUnchanged();
    }

    // =====================================================================================================================
    // (c) inventory edits up to the list limits, (d) equipment

    PlannedLoadout RandomLoadout(Random rng, IReadOnlyList<PlannedItem> items)
    {
        var used = new HashSet<int>();
        int? Pick(Func<PlannedItem, bool> f)
        {
            if (rng.Next(4) == 0) return null;
            var c = items.Select((p, i) => (p, i)).Where(x => f(x.p) && !used.Contains(x.i)).ToList();
            if (c.Count == 0) return null;
            int i = c[rng.Next(c.Count)].i;
            used.Add(i);
            return i;
        }
        bool W(PlannedItem p) => p.Category == ItemCategory.Weapon;
        bool A(PlannedItem p, int piece) => p.Category == ItemCategory.Armor && p.Id % 100 == piece;
        return new PlannedLoadout(
            [Pick(W), Pick(W), Pick(W)], [Pick(W), Pick(W), Pick(W)],
            Pick(p => A(p, 0)), Pick(p => A(p, 1)), Pick(p => A(p, 2)), Pick(p => A(p, 3)),
            [Pick(p => p.Category == ItemCategory.Ring), Pick(p => p.Category == ItemCategory.Ring), Pick(p => p.Category == ItemCategory.Ring), Pick(p => p.Category == ItemCategory.Ring)],
            // ammo: left null (slots kept) a third of the time, else two arrow and two bolt picks
            rng.Next(3) == 0 ? null : [Pick(p => p.Category == ItemCategory.Ammo), Pick(p => p.Category == ItemCategory.Ammo)],
            rng.Next(3) == 0 ? null : [Pick(p => p.Category == ItemCategory.Ammo), Pick(p => p.Category == ItemCategory.Ammo)]);
    }

    List<PlannedItem> RandomItems(Random rng, string path, int slot, Ds2Indep a, int adds)
    {
        var cur = Ds2SaveWriter.CurrentPlan(path, slot).Items!.ToList();
        var ca = a.Chr(slot);
        var recs = Ds2Indep.List(ca, false).Concat(Ds2Indep.List(ca, true)).ToList();
        string[] inf = ["Normal", "Fire", "Magic", "Lightning", "Dark", "Poison", "Bleed", "Raw", "Enchanted", "Mundane"];
        var items = new List<PlannedItem>();
        for (int i = 0; i < cur.Count; i++)
        {
            var p = cur[i];
            if (rng.Next(5) == 0 && !Ds2Indep.IsGesture(p.Id)) continue; // drop
            if (p.Category is ItemCategory.Weapon or ItemCategory.Armor && rng.Next(4) == 0) p = p with { Upgrade = rng.Next(0, 11) };
            if (p.Category == ItemCategory.Weapon && rng.Next(5) == 0) p = p with { Infusion = rng.Next(3) == 0 ? null : inf[rng.Next(inf.Length)] };
            var r = recs[i];
            bool plainCount = r.B[10] == 0 && r.B[11] == 0 && Ds2Indep.U16(r.B, 8) != 0;
            if (Ds2Indep.Stackable(p.Id) && !Ds2Indep.IsGesture(p.Id) && plainCount && rng.Next(3) == 0) p = p with { Quantity = rng.Next(1, 100) };
            items.Add(p);
        }
        var spells = new List<int>();
        for (int s = 1; s <= 10; s++) if (a.Occupied(s)) spells.AddRange(Ds2Indep.List(a.Chr(s), false).Select(r => r.Id).Where(id => Ds2Indep.Category(id) == ItemCategory.Spell));
        for (int k = 0; k < adds; k++)
        {
            int kind = rng.Next(9);
            PlannedItem? p = kind switch
            {
                0 or 1 when _pools.Weapons.Count > 0 => new(ItemCategory.Weapon, _pools.Weapons[rng.Next(_pools.Weapons.Count)], 1, rng.Next(0, 11), rng.Next(3) == 0 ? inf[rng.Next(inf.Length)] : null),
                2 when _pools.Armor.Count > 0 => new(ItemCategory.Armor, _pools.Armor[rng.Next(_pools.Armor.Count)], 1, rng.Next(0, 11)),
                3 when _pools.Rings.Count > 0 => new(ItemCategory.Ring, _pools.Rings[rng.Next(_pools.Rings.Count)], 1),
                4 when _pools.Goods.Count > 0 => new(ItemCategory.Goods, _pools.Goods[rng.Next(_pools.Goods.Count)], rng.Next(1, 100)),
                5 when _pools.Ammo.Count > 0 => new(ItemCategory.Ammo, _pools.Ammo[rng.Next(_pools.Ammo.Count)], rng.Next(1, 100)),
                6 when _pools.Keys.Count > 0 => new(ItemCategory.Goods, _pools.Keys[rng.Next(_pools.Keys.Count)], 1),
                7 when spells.Count > 0 => new(ItemCategory.Spell, spells[rng.Next(spells.Count)], 1),
                8 => rng.Next(2) == 0 ? new(ItemCategory.Weapon, 7_000_000 + 100 * rng.Next(1, 999), 1) : new(ItemCategory.Goods, 66_000_000 + 100 * rng.Next(1, 999), rng.Next(1, 10)),
                _ => null,
            };
            if (p == null) continue;
            if (Ds2Indep.Stackable(p.Id) && items.Any(x => x.Id == p.Id)) continue;
            items.Add(p);
        }
        return items.OrderBy(_ => rng.Next(4) == 0 ? rng.Next() : 0).ToList(); // occasionally shuffled
    }

    [Ds2SavesFact]
    public void C_RandomInventoryAndEquipPlans_EverySlot()
    {
        var rng = new Random(Seed + 1);
        int n = Ds2V.Env("DS2W_INVENTORY", 10);
        foreach (var (label, path, slot) in AllSlots())
        {
            var a = Ds2Indep.Load(path);
            for (int i = 0; i < n; i++)
            {
                var items = RandomItems(rng, path, slot, a, rng.Next(0, 12));
                var plan = new WritePlan
                {
                    Game = Game.Ds2,
                    Slot = slot,
                    Items = items,
                    Equipped = rng.Next(4) == 0 ? null : RandomLoadout(rng, items),
                    MakeLastPlayed = rng.Next(4) == 0,
                    Souls = rng.Next(4) == 0 ? rng.Next(0, 100000) : null,
                };
                WriteOk(path, plan, $"inv-{label}-{slot}-{i}", idempotence: i % 2 == 0);
            }
            // empty inventory: only the gestures remain, everything is unequipped
            WriteOk(path, new WritePlan { Game = Game.Ds2, Slot = slot, Items = [] }, $"inv-empty-{label}-{slot}");
            WriteOk(path, new WritePlan { Game = Game.Ds2, Slot = slot, Items = [], Equipped = new PlannedLoadout([null, null, null], [null, null, null], null, null, null, null, [null, null, null, null]) }, $"inv-empty-eq-{label}-{slot}");
        }
        _fx.AssertOriginalsUnchanged();
    }

    [Ds2SavesFact]
    public void D_ListLimits_FillMainListExactly()
    {
        int dagger = 1_000_000; // Dagger (named in ItemParam; a fresh Sorcerer holds one, so its durability is copied)
        Assert.True(_pools.Named.ContainsKey(dagger));
        foreach (var (label, path, slot) in AllSlots())
        {
            var a = Ds2Indep.Load(path);
            var cur = Ds2SaveWriter.CurrentPlan(path, slot).Items!.ToList();
            var ca = a.Chr(slot);
            int main = Ds2Indep.List(ca, false).Count;
            var full = cur.Concat(Enumerable.Repeat(new PlannedItem(ItemCategory.Weapon, dagger, 1), 3839 - main)).ToList();
            var plan = new WritePlan { Game = Game.Ds2, Slot = slot, Items = full };
            // The layout's own limit (the bag caps: Ds2WriterRefusalTests), so this writer may fill the whole list.
            var layout = new Ds2WriterOptions { MainListCapacity = Ds2SaveLayout.InventoryCapacity };
            WriteOk(path, plan, $"full-{label}-{slot}", layout, idempotence: slot == 1);
            Refused(path, plan with { Items = full.Append(new PlannedItem(ItemCategory.Weapon, dagger, 1)).ToList() }, $"overfull-{label}-{slot}", "holds 3839", layout);
            // every key item the tables know, on top of what the slot has
            var keys = cur.Concat(_pools.Keys.Where(k => !cur.Any(c => c.Id == k)).Select(k => new PlannedItem(ItemCategory.Goods, k, 1))).ToList();
            WriteOk(path, new WritePlan { Game = Game.Ds2, Slot = slot, Items = keys }, $"keys-{label}-{slot}", idempotence: false);
        }
        _fx.AssertOriginalsUnchanged();
    }

    // =====================================================================================================================
    // reference editor (alfizari add_items) for one appended record

    [Ds2SavesFact]
    public void E_AddOneItem_MatchesAlfizariAddItems()
    {
        foreach (var (label, path, slot) in AllSlots())
        {
            var a = Ds2Indep.Load(path);
            var ca = a.Chr(slot);
            var main = Ds2Indep.List(ca, false);
            var key = Ds2Indep.List(ca, true);
            if (main.Select((r, i) => r.Pos != i).Any(x => x) || key.Select((r, i) => r.Pos != i).Any(x => x)) continue; // alfizari fills the first hole
            var cur = Ds2SaveWriter.CurrentPlan(path, slot).Items!.ToList();
            // goods: alfizari _build_slot "40 05 99 03 00 00 00 00 01 00 ..." with id at +0 and the u32 count at +8
            int goods = _pools.Goods.First(g => !cur.Any(c => c.Id == g) && !FileHolds(a, g));
            string tag = $"alf-goods-{label}-{slot}";
            var res = WriteOk(path, new WritePlan { Game = Game.Ds2, Slot = slot, Items = cur.Append(new PlannedItem(ItemCategory.Goods, goods, 7)).ToList() }, tag, idempotence: false);
            byte[] want = (byte[])ca.Clone();
            var rec = new byte[16];
            BinaryPrimitives.WriteInt32LittleEndian(rec, goods);
            BinaryPrimitives.WriteUInt32LittleEndian(rec.AsSpan(8), 7);
            rec.CopyTo(want, 0x1E30 + 16 * main.Count);
            var got = Ds2Indep.Load(res.OutputPath).Chr(slot);
            AssertSameExcept(want, got, [], tag);
            // weapon: alfizari copies +4/+8 from the character's FIRST weapon record (durability of another weapon); the writer
            // uses the same id's durability from the file, else the placeholder. Everything but +8 must agree.
            int weapon = _pools.Weapons.First(w => !FileHolds(a, w));
            tag = $"alf-weapon-{label}-{slot}";
            res = WriteOk(path, new WritePlan { Game = Game.Ds2, Slot = slot, Items = cur.Append(new PlannedItem(ItemCategory.Weapon, weapon, 1)).ToList() }, tag, idempotence: false);
            want = (byte[])ca.Clone();
            rec = new byte[16];
            BinaryPrimitives.WriteInt32LittleEndian(rec, weapon);
            var first = main.FirstOrDefault(r => Ds2Indep.Category(r.Id) == ItemCategory.Weapon);
            if (first != null) Array.Copy(first.B, 4, rec, 4, 8); else BinaryPrimitives.WriteSingleLittleEndian(rec.AsSpan(8), 40f);
            rec.CopyTo(want, 0x1E30 + 16 * main.Count);
            got = Ds2Indep.Load(res.OutputPath).Chr(slot);
            // +4: alfizari copies it from that other weapon too (0 in every game-written record); +8: durability (see above)
            AssertSameExcept(want, got, [(0x1E30 + 16 * main.Count + 4, 0x1E30 + 16 * main.Count + 12)], tag);
            Assert.Equal(30f, BinaryPrimitives.ReadSingleLittleEndian(got.AsSpan(0x1E30 + 16 * main.Count + 8)));
            // key item: alfizari writes keys into the key list, +8 = 1
            int k = _pools.Keys.FirstOrDefault(x => !cur.Any(c => c.Id == x) && !FileHolds(a, x));
            if (k != 0)
            {
                tag = $"alf-key-{label}-{slot}";
                res = WriteOk(path, new WritePlan { Game = Game.Ds2, Slot = slot, Items = cur.Append(new PlannedItem(ItemCategory.Goods, k, 1)).ToList() }, tag, idempotence: false);
                want = (byte[])ca.Clone();
                rec = new byte[16];
                BinaryPrimitives.WriteInt32LittleEndian(rec, k);
                BinaryPrimitives.WriteUInt32LittleEndian(rec.AsSpan(8), 1);
                rec.CopyTo(want, 0x10E34 + 16 * key.Count);
                AssertSameExcept(want, Ds2Indep.Load(res.OutputPath).Chr(slot), [], tag);
            }
        }
        _fx.AssertOriginalsUnchanged();
    }

    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Ds2Indep, HashSet<int>> HeldCache = new();
    static bool FileHolds(Ds2Indep a, int id) => HeldCache.GetValue(a, x =>
    {
        var h = new HashSet<int>();
        for (int s = 1; s <= 10; s++)
            if (x.Occupied(s)) foreach (var r in Ds2Indep.List(x.Chr(s), false).Concat(Ds2Indep.List(x.Chr(s), true))) h.Add(r.Id);
        return h;
    }).Contains(id);

    // =====================================================================================================================
    // (e) invalid plans

    [Ds2SavesFact]
    public void F_InvalidPlans_AreRefused_AndWriteNothing()
    {
        string input = _fx.Inputs[0].Path;
        var d = Ds2Indep.Load(input);
        int slot = 1; // MIKE on Michael's save
        var cur = Ds2SaveWriter.CurrentPlan(input, slot);
        var items = cur.Items!.ToList();
        int wIdx = items.FindIndex(p => p.Category == ItemCategory.Weapon);
        int aIdx = items.FindIndex(p => p.Category == ItemCategory.Armor && p.Id % 100 == 0);
        int rIdx = items.FindIndex(p => p.Category == ItemCategory.Ring);
        int gIdx = items.FindIndex(p => p.Category == ItemCategory.Goods && !Ds2Indep.IsGesture(p.Id));
        WritePlan P(Func<WritePlan, WritePlan> f) => f(new WritePlan { Game = Game.Ds2, Slot = slot });
        List<PlannedItem> With(params PlannedItem[] extra) => items.Concat(extra).ToList();
        PlannedLoadout Empty() => new([null, null, null], [null, null, null], null, null, null, null, [null, null, null, null]);
        int empty = Enumerable.Range(1, 10).First(s => !d.Occupied(s));
        // The writer's own id checks; with the item-type table an id outside the pack never reaches them (it is dropped).
        var NoTypes = new Ds2WriterOptions { ItemTypes = null };

        var cases = new List<(string Tag, WritePlan Plan, string Expect, Ds2WriterOptions? Opt)>
        {
            ("wrong-game", P(p => p with { Game = Game.Ds3 }), "Ds3", null),
            ("slot0", P(p => p with { Slot = 0 }), "outside", null),
            ("slot11", P(p => p with { Slot = 11 }), "outside", null),
            ("empty-slot", P(p => p with { Slot = empty }), "empty", null),
            ("name-empty", P(p => p with { Name = "" }), "1-13", null),
            ("name-14", P(p => p with { Name = "ABCDEFGHIJKLMN" }), "1-13", null),
            ("name-nul", P(p => p with { Name = "AB\0C" }), "NUL", null),
            ("name-ctrl", P(p => p with { Name = "AB\nC" }), "control", null),
            ("name-surrogate", P(p => p with { Name = "A😀" }), "Plane", null),
            ("stats-8", P(p => p with { Stats = [10, 10, 10, 10, 10, 10, 10, 10] }), "9 values", null),
            ("stats-10", P(p => p with { Stats = [10, 10, 10, 10, 10, 10, 10, 10, 10, 10] }), "9 values", null),
            ("stats-100", P(p => p with { Stats = [100, 10, 10, 10, 10, 10, 10, 10, 10] }), "outside 1-99", null),
            ("stats-0", P(p => p with { Stats = [0, 10, 10, 10, 10, 10, 10, 10, 10] }), "outside 1-99", null),
            ("stats-negative", P(p => p with { Stats = [-5, 10, 10, 10, 10, 10, 10, 10, 10] }), "outside 1-99", null),
            ("sl-low", P(p => p with { Stats = [6, 6, 6, 6, 6, 6, 6, 6, 5] }), "at least 1", null),
            ("sl-mismatch", P(p => p with { Stats = [10, 10, 10, 10, 10, 10, 10, 10, 10], SoulLevel = 38 }), "does not match", null),
            ("sl-without-stats", P(p => p with { SoulLevel = 500 }), "without Stats", null),
            ("souls-neg", P(p => p with { Souls = -1 }), "outside", null),
            ("souls-1e9", P(p => p with { Souls = 1_000_000_000 }), "outside", null),
            ("equipped-without-items", P(p => p with { Equipped = Empty() }), "needs Items", null),
            ("unknown-weapon", P(p => p with { Items = With(new PlannedItem(ItemCategory.Weapon, 1_234_567, 1)) }), "unknown id", NoTypes),
            ("unknown-goods", P(p => p with { Items = With(new PlannedItem(ItemCategory.Goods, 61_234_000, 1)) }), "unknown id", NoTypes),
            ("no-range", P(p => p with { Items = With(new PlannedItem(ItemCategory.Other, 123, 1)) }), "no DS2 item range", NoTypes),
            ("negative-id", P(p => p with { Items = With(new PlannedItem(ItemCategory.Other, -5, 1)) }), "no DS2 item range", NoTypes),
            ("bare-hand", P(p => p with { Items = With(new PlannedItem(ItemCategory.Weapon, 3_400_000, 1)) }), "unknown id", NoTypes),
            ("naked-armor", P(p => p with { Items = With(new PlannedItem(ItemCategory.Armor, 21_001_101, 1)) }), "unknown id", NoTypes),
            ("mod-disallowed", P(p => p with { Items = With(new PlannedItem(ItemCategory.Weapon, 9_004_000, 1)) }), "mod ids not allowed", new Ds2WriterOptions { AllowModIds = false }),
            ("no-durability", P(p => p with { Items = With(new PlannedItem(ItemCategory.Weapon, _pools.Weapons.First(w => !FileHolds(d, w)), 1)) }), "durability", new Ds2WriterOptions { NewItemDurability = null }),
            ("wrong-category", P(p => p with { Items = With(new PlannedItem(ItemCategory.Armor, 1_000_000, 1)) }), "not Armor", null),
            ("weapon-x2", P(p => p with { Items = With(new PlannedItem(ItemCategory.Weapon, 1_000_000, 2)) }), "one record per piece", null),
            ("weapon-x0", P(p => p with { Items = With(new PlannedItem(ItemCategory.Weapon, 1_000_000, 0)) }), "one record per piece", null),
            ("weapon+11", P(p => p with { Items = With(new PlannedItem(ItemCategory.Weapon, 1_000_000, 1, 11)) }), "outside 0-10", null),
            ("weapon-1", P(p => p with { Items = With(new PlannedItem(ItemCategory.Weapon, 1_000_000, 1, -1)) }), "outside 0-10", null),
            ("ring+1", P(p => p with { Items = With(new PlannedItem(ItemCategory.Ring, _pools.Rings[0], 1, 1)) }), "no upgrade", null),
            ("goods+1", P(p => p with { Items = With(new PlannedItem(ItemCategory.Goods, _pools.Goods[0], 1, 1)) }), "no upgrade", null),
            ("goods-100", P(p => p with { Items = With(new PlannedItem(ItemCategory.Goods, _pools.Goods.First(g => !items.Any(i => i.Id == g)), 100)) }), "outside 1-", null),
            ("goods-0", P(p => p with { Items = With(new PlannedItem(ItemCategory.Goods, _pools.Goods.First(g => !items.Any(i => i.Id == g)), 0)) }), "outside 1-", null),
            ("goods-dup", P(p => p with { Items = With(new PlannedItem(ItemCategory.Goods, _pools.Goods[1], 1), new PlannedItem(ItemCategory.Goods, _pools.Goods[1], 2)) }), "listed 2 times", null),
            ("infusion-crystal", P(p => p with { Items = With(new PlannedItem(ItemCategory.Weapon, 1_000_000, 1, 0, "Crystal")) }), "unknown infusion", null),
            ("infusion-armor", P(p => p with { Items = With(new PlannedItem(ItemCategory.Armor, _pools.Armor[0], 1, 0, "Fire")) }), "only weapons", null),
            ("infusion-unknown-not-held", P(p => p with { Items = With(new PlannedItem(ItemCategory.Weapon, 1_000_000, 1, 0, "Unknown(200)")) }), "infusion", null),
            ("armor-piece-04", P(p => p with { Items = With(new PlannedItem(ItemCategory.Armor, _pools.Armor[0] / 100 * 100 + 4, 1)) }), "", null),
            ("estus", P(p => p with { Items = With(new PlannedItem(ItemCategory.Goods, 60_155_000, 1)) }), "Estus", null),
            ("gesture-add", P(p => p with { Items = With(new PlannedItem(ItemCategory.Other, _pools.Named.Keys.First(g => Ds2Indep.IsGesture(g) && !FileHolds(d, g)), 1)) }), "gestures are learned", null),
            ("spell-not-in-file", P(p => p with { Items = With(new PlannedItem(ItemCategory.Spell, _pools.Named.Keys.First(g => Ds2Indep.Category(g) == ItemCategory.Spell && !FileHolds(d, g)), 1)) }), "no slot of this file holds this spell", null),
            ("spell-x2", P(p => p with { Items = With(new PlannedItem(ItemCategory.Spell, 31_010_000, 2)) }), "one record per piece", null),
        };
        if (wIdx >= 0)
        {
            var two = new PlannedLoadout([wIdx, wIdx, null], [null, null, null], null, null, null, null, [null, null, null, null]);
            cases.Add(("same-item-two-slots", P(p => p with { Items = items, Equipped = two }), "one piece", null));
            cases.Add(("index-999", P(p => p with { Items = items, Equipped = Empty() with { Head = 999 } }), "outside Items", null));
            cases.Add(("index-neg", P(p => p with { Items = items, Equipped = Empty() with { Head = -1 } }), "outside Items", null));
            cases.Add(("weapon-on-head", P(p => p with { Items = items, Equipped = Empty() with { Head = wIdx } }), "takes Armor", null));
            cases.Add(("weapon-in-arrow-slot", P(p => p with { Items = items, Equipped = Empty() with { Arrows = [wIdx] } }), "takes Ammo", null));
            cases.Add(("3-bolts", P(p => p with { Items = items, Equipped = Empty() with { Bolts = [null, null, null] } }), "2 arrow and 2 bolt slots", null));
            cases.Add(("hand-arrays", P(p => p with { Items = items, Equipped = Empty() with { RightHand = [wIdx] } }), "3 right-hand", null));
            cases.Add(("ring-arrays", P(p => p with { Items = items, Equipped = Empty() with { Rings = [null, null] } }), "4 ring", null));
        }
        if (aIdx >= 0) cases.Add(("helm-in-chest", P(p => p with { Items = items, Equipped = Empty() with { Chest = aIdx } }), "not a chest", null));
        if (rIdx >= 0) cases.Add(("ring-in-hand", P(p => p with { Items = items, Equipped = Empty() with { RightHand = [rIdx, null, null] } }), "takes Weapon", null));
        if (gIdx >= 0) cases.Add(("goods-x100-held", P(p => p with { Items = items.Select((x, i) => i == gIdx && x.Quantity <= 99 ? x with { Quantity = 100 } : x).ToList() }), "outside 1-", null));

        foreach (var (tag, plan, expect, opt) in cases)
            Refused(input, plan, $"bad-{tag}", expect.Length == 0 ? null : expect, opt);

        // files: output = input; another game's file; a corrupted MD5
        var same = new Ds2SaveWriter().Write(input, input, P(p => p));
        Assert.False(same.Ok);
        if (_fx.Inputs.Count > 0 && Ds2V.RepoRoot != null)
            foreach (var other in new[] { "DS30000.sl2", "DRAKS0005.sl2", "BonfireCollection.sl2" })
            {
                string o = Path.Combine(Ds2V.RepoRoot, "data", "saves", other);
                if (!File.Exists(o)) continue;
                string copy = Path.Combine(_fx.Work, "in", "other-" + other);
                if (!File.Exists(copy)) File.Copy(o, copy);
                Refused(copy, P(p => p with { Slot = 1 }), $"file-{other}", "not a DS2 SotFS save");
            }
        byte[] bad = File.ReadAllBytes(input);
        var dd = Ds2Indep.Load(bad);
        var e1 = dd.Entries.First(x => x.Name == ChrEntry1);
        bad[e1.Off + 100] ^= 0xFF; // ciphertext byte: the stored MD5 no longer matches
        string badPath = Path.Combine(_fx.Work, "in", "bad-md5.sl2");
        File.WriteAllBytes(badPath, bad);
        Refused(badPath, P(p => p with { Slot = 1, Souls = 5 }), "bad-md5", "MD5");
        _fx.AssertOriginalsUnchanged();
    }

    // =====================================================================================================================
    // targeted probes of suspected defects

    [Ds2SavesFact]
    public void G_OutputThroughDirectorySymlink_DoesNotReplaceTheInput()
    {
        string dir = Path.Combine(_fx.Work, "link-in");
        Directory.CreateDirectory(dir);
        string input = Path.Combine(dir, "save.sl2");
        File.Copy(_fx.Inputs[0].Path, input, true);
        string sha = Ds2WriterFixture.Sha(input);
        string link = Path.Combine(_fx.Work, "link-dir");
        if (!Directory.Exists(link)) Directory.CreateSymbolicLink(link, dir);
        var res = new Ds2SaveWriter().Write(input, Path.Combine(link, "save.sl2"), new WritePlan { Game = Game.Ds2, Slot = 1, Souls = 1234 });
        Assert.False(res.Ok, "an output path that reaches the input through a directory link was accepted");
        Assert.Equal(sha, Ds2WriterFixture.Sha(input));
        // a symlink to the input file itself
        string fileLink = Path.Combine(_fx.Work, "file-link.sl2");
        if (!File.Exists(fileLink)) File.CreateSymbolicLink(fileLink, input);
        Assert.False(new Ds2SaveWriter().Write(input, fileLink, new WritePlan { Game = Game.Ds2, Slot = 1, Souls = 1234 }).Ok);
        Assert.Equal(sha, Ds2WriterFixture.Sha(input));
        // the input given through a link, the output being the real file
        Assert.False(new Ds2SaveWriter().Write(fileLink, input, new WritePlan { Game = Game.Ds2, Slot = 1, Souls = 1234 }).Ok);
        Assert.Equal(sha, Ds2WriterFixture.Sha(input));
        // a hard link to the input: accepted, but the output is renamed into place, so the input's bytes cannot change
        string hard = Path.Combine(_fx.Work, "hard-link.sl2");
        if (!OperatingSystem.IsWindows() && !File.Exists(hard))
        {
            using var ln = System.Diagnostics.Process.Start("ln", [input, hard]);
            ln.WaitForExit();
        }
        if (File.Exists(hard))
        {
            var rh = new Ds2SaveWriter().Write(input, hard, new WritePlan { Game = Game.Ds2, Slot = 1, Souls = 1234 });
            Assert.True(rh.Ok, string.Join("|", rh.Problems));
            Assert.Equal(sha, Ds2WriterFixture.Sha(input));
        }
        // an output path that is a directory: refused, and no temporary file is left
        string asDir = Path.Combine(_fx.Work, "out-is-dir.sl2");
        Directory.CreateDirectory(asDir);
        var rd = new Ds2SaveWriter().Write(input, asDir, new WritePlan { Game = Game.Ds2, Slot = 1, Souls = 1234 });
        Assert.False(rd.Ok);
        Assert.False(File.Exists(asDir + ".ds2w-tmp"), "temp file left after a failed move");
        Assert.Equal(sha, Ds2WriterFixture.Sha(input));
    }

    [Ds2SavesFact]
    public void H_InfusionNames_AreCaseInsensitive_AndUnknownOnlyWhenHeld()
    {
        foreach (var (label, path, slot) in AllSlots())
        {
            var cur = Ds2SaveWriter.CurrentPlan(path, slot).Items!.ToList();
            WriteOk(path, new WritePlan { Game = Game.Ds2, Slot = slot, Items = cur.Append(new PlannedItem(ItemCategory.Weapon, 1_000_000, 1, 2, "fire")).ToList() }, $"inf-lower-{label}-{slot}", idempotence: false);
            WriteOk(path, new WritePlan { Game = Game.Ds2, Slot = slot, Items = cur.Append(new PlannedItem(ItemCategory.Weapon, 1_000_000, 1, 2, "Normal")).ToList() }, $"inf-normal-{label}-{slot}", idempotence: false);
            Refused(path, new WritePlan { Game = Game.Ds2, Slot = slot, Items = cur.Append(new PlannedItem(ItemCategory.Weapon, 1_000_000, 1, 0, "Unknown(77)")).ToList() }, $"inf-unknown-{label}-{slot}", "infusion");
        }
    }

    [Ds2SavesFact]
    public void I_SoulMemoryAboveTheCap_IsNeverLowered()
    {
        string input = _fx.Inputs[0].Path;
        var d = Ds2Indep.Load(input);
        byte[] c = (byte[])d.Chr(1).Clone();
        BinaryPrimitives.WriteUInt32LittleEndian(c.AsSpan(0x44), 1_500_000_000);
        BinaryPrimitives.WriteUInt32LittleEndian(c.AsSpan(0x48), 1_200_000_000);
        string crafted = Path.Combine(_fx.Work, "in", "sm-above-cap.sl2");
        File.WriteAllBytes(crafted, Ds2Indep.Patch(d.Raw, ChrEntry1, c));
        uint souls = Ds2Indep.U32(c, 0x40);
        WriteOk(crafted, new WritePlan { Game = Game.Ds2, Slot = 1, Souls = souls }, "sm-same");
        WriteOk(crafted, new WritePlan { Game = Game.Ds2, Slot = 1, Souls = souls + 1000 }, "sm-up");
        WriteOk(crafted, new WritePlan { Game = Game.Ds2, Slot = 1, Souls = 0 }, "sm-down");
    }

    [Ds2SavesFact]
    public void J_CurrentPlan_ReproducesEverySlot()
    {
        foreach (var (label, path, slot) in AllSlots())
        {
            var a = Ds2Indep.Load(path);
            var ca = a.Chr(slot);
            bool mirrors = new[] { (a.H0, Ds2Indep.Sum0), (a.H22, Ds2Indep.Sum22) }.All(x =>
                x.Item1.AsSpan(x.Item2 + Ds2Indep.SumStride * (slot - 1) + 0x20, 18).SequenceEqual(ca.AsSpan(0x24, 18)));
            bool gaps = Ds2Indep.List(ca, false).Select((r, i) => r.Pos != i).Any(x => x) || Ds2Indep.List(ca, true).Select((r, i) => r.Pos != i).Any(x => x);
            if (!mirrors || gaps) continue; // refused by SaveDev's rule / closes the gaps (A covers both)
            var plan = Ds2SaveWriter.CurrentPlan(path, slot);
            string outp = Out($"current-{label}-{slot}");
            var res = new Ds2SaveWriter().Write(path, outp, plan);
            Assert.True(res.Ok, $"CurrentPlan of {label} slot {slot} is refused: {string.Join(" | ", res.Problems)}");
            Assert.True(File.ReadAllBytes(path).AsSpan().SequenceEqual(File.ReadAllBytes(outp)));
        }
    }

    // =====================================================================================================================
    // (k) attunement (WritePlan.Attuned, docs/research/ds2-attunement.md)

    [Ds2InputsFact]
    public void K_Attuned_Writes_Reads_Back_And_Refuses_Bad_Lists()
    {
        int attunedSlots = 0, addedSlots = 0;
        foreach (var (label, path, slot) in AllSlots())
        {
            var a = Ds2Indep.Load(path);
            var ca = a.Chr(slot);
            string tag = $"attune-{label}-{slot}";
            var held = Ds2Indep.List(ca, false).Where(r => Ds2Indep.Category(r.Id) == ItemCategory.Spell).Select(r => r.Id).Distinct().ToList();
            var fileSpell = Enumerable.Range(1, 10).Where(a.Occupied).SelectMany(s => Ds2Indep.List(a.Chr(s), false))
                .Select(r => r.Id).FirstOrDefault(id => Ds2Indep.Category(id) == ItemCategory.Spell);

            // 1. Attuned alone: the held spells in reverse order, then cleared
            if (held.Count > 0)
            {
                var order = Enumerable.Reverse(held).Take(14).ToList();
                var r1 = WriteOk(path, new WritePlan { Game = Game.Ds2, Slot = slot, Attuned = order }, tag);
                WriteOk(r1.OutputPath!, new WritePlan { Game = Game.Ds2, Slot = slot, Attuned = [] }, tag + "-clear");
                attunedSlots++;
            }

            // 2. Items + Attuned: the slot's own items plus a spell another record of the file holds (its +8 is copied)
            var a2 = Ds2Indep.Load(path);
            bool mirrors = new[] { (a2.H0, Ds2Indep.Sum0), (a2.H22, Ds2Indep.Sum22) }.All(x =>
                x.Item1.AsSpan(x.Item2 + Ds2Indep.SumStride * (slot - 1) + 0x20, 18).SequenceEqual(ca.AsSpan(0x24, 18)));
            if (fileSpell != 0 && mirrors)
            {
                var cur = Ds2SaveWriter.CurrentPlan(path, slot);
                var items = cur.Items!.ToList();
                if (!held.Contains(fileSpell)) items.Add(new PlannedItem(ItemCategory.Spell, fileSpell, 1, 0, null));
                // no pack-type guard: it would displace the slot's unnamed ids (7204000 ...), which CheckInventory counts as lost
                WriteOk(path, cur with { Items = items, Attuned = [fileSpell] }, tag + "-items", new Ds2WriterOptions { ItemTypes = null }, idempotence: false);
                addedSlots++;

                // 3. a spell the plan removes cannot stay attuned
                var without = cur.Items!.Where(p => p.Id != fileSpell).ToList();
                if (without.Count < cur.Items!.Count)
                    Refused(path, cur with { Items = without, Equipped = null, Attuned = [fileSpell] }, tag + "-removed", "not held after the write");
                else Refused(path, new WritePlan { Game = Game.Ds2, Slot = slot, Attuned = [fileSpell] }, tag + "-notheld", "not held after the write");
            }

            // 4. bad lists, refused before anything is written
            int s0 = fileSpell != 0 ? fileSpell : 31_010_000;
            Refused(path, new WritePlan { Game = Game.Ds2, Slot = slot, Attuned = [1_300_000] }, tag + "-weapon", "not a DS2 spell id");
            Refused(path, new WritePlan { Game = Game.Ds2, Slot = slot, Attuned = [s0, s0] }, tag + "-dup", "2 times");
            Refused(path, new WritePlan { Game = Game.Ds2, Slot = slot, Attuned = [.. Enumerable.Range(0, 15).Select(i => 31_010_000 + 10_000 * i)] }, tag + "-15", "14 attunement records");
            Refused(path, new WritePlan { Game = Game.Ds2, Slot = slot, Attuned = [39_990_000] }, tag + "-unknown", "not a spell of the DS2S row names",
                new Ds2WriterOptions { AllowModIds = false });
        }
        Assert.True(attunedSlots + addedSlots > 0, "no slot of the inputs holds a spell, and no file has one to add: nothing was attuned");
        _fx.AssertOriginalsUnchanged();
    }
}

public sealed class Ds2PortAttuneTests : IClassFixture<Ds2WriterFixture>
{
    readonly Ds2WriterFixture _fx;
    public Ds2PortAttuneTests(Ds2WriterFixture fx) => _fx = fx;

    /// <summary>Farron Dart: GearPort's DS3 -> DS2 port 31330000 (data/items/spell-ports.tsv, a row of the Collection's DS2
    /// pack). Attuned with mod ids allowed (the default); refused without them, and an id that is no port is refused.</summary>
    [Ds2InputsFact]
    public void L_Attuned_A_Ds3_Port_With_Mod_Ids_Only()
    {
        int written = 0;
        foreach (var (label, path) in _fx.Inputs)
        {
            var d = Ds2Indep.Load(path);
            int slot = Enumerable.Range(1, 10).First(d.Occupied);
            var cur = Ds2SaveWriter.CurrentPlan(path, slot);
            var plan = cur with { Items = [.. cur.Items!, new PlannedItem(ItemCategory.Spell, 31330000, 1)], Attuned = [31330000] };
            string outp = Path.Combine(_fx.Work, "out", $"port-{label}-{Guid.NewGuid():N}.sl2");
            var res = new Ds2SaveWriter().Write(path, outp, plan);
            Assert.True(res.Ok, $"{label} s{slot}: {string.Join(" | ", res.Problems)}");
            var g = new Ds2SaveReader().ReadSlot(Ds2SaveFile.Open(outp), slot)!;
            Assert.Equal([31330000], g.Equipped!.Spells.Where(s => s != null).Select(s => s!.Value).ToArray());
            Assert.Contains(g.Inventory, i => i.Id == 31330000);
            written++;
            Assert.False(new Ds2SaveWriter(null, new Ds2WriterOptions { AllowModIds = false }).Write(path, outp + ".nomods", plan).Ok, "a port was written without mod ids");
            var bogus = cur with { Items = [.. cur.Items!, new PlannedItem(ItemCategory.Spell, 39990000, 1)], Attuned = [39990000] };
            Assert.False(new Ds2SaveWriter().Write(path, outp + ".bogus", bogus).Ok, "an id that is no port was written");
        }
        Assert.True(written > 0);
        _fx.AssertOriginalsUnchanged();
    }
}

/// <summary>Runs when any DS2 input is present: the real save or a DS2W_EXTRA_SAVES copy.</summary>
public sealed class Ds2InputsFactAttribute : FactAttribute
{
    public Ds2InputsFactAttribute()
    {
        if (Ds2V.Inputs.Count == 0) Skip = "no DS2 save: data/saves/DS2SOFS0000.sl2 is absent and DS2W_EXTRA_SAVES lists none";
    }
}

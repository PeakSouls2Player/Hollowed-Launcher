using System.Buffers.Binary;
using SoulsFormats;

namespace GearPort.MovesetsDs3;

/// <summary>
/// Registers new animation categories in DS3's player behaviour (c0000.behbnd.dcx), additively (research
/// ds3-target-movesets.md T1-T6, B1-B4):
/// <list type="bullet">
/// <item><b>Behaviours\c0000.hkx</b> (file 7000500): every played animation is an hkbClipGenerator (name
/// "aCCC_LLLLLL_hkx_AutoSet_00", animationName "aCCC_LLLLLL") that is a child of a CustomManualSelectorGenerator (CMSG) whose
/// animId is LLLLLL; the CMSG's offsetType says which category it selects by (13 right weapon, 14 left weapon, 16 both
/// hands / right; 11 idle). Each CMSG lists one child per category that has the animation (e.g. AttackRightLight1_CMSG has
/// 55 children a020_030000 … a191_030000), including override categories (a074, a158). For a new category C and local
/// id L, every CMSG of animId L that has a child of the template category gets a clone of that child named for C.</item>
/// <item><b>Characters\c0000.hkx</b> (7000400): hkbCharacterStringData.animationNames (+0xE8, 5721 names) gets "aCCC_LLLLLL".</item>
/// <item><b>Export\c0000.hkx</b> (7000300): hkbProjectStringData.animationFilenames (+0x10, 6929 paths) gets
/// "..\..\..\..\Model\chr\c0000\hkx\aCCC\aCCC_LLLLLL.hkx".</item>
/// </list>
/// The edits are appends (<see cref="HkPackEdit"/>): each vanilla object keeps its bytes and offset; the grown arrays get
/// new payloads after the data and the old payloads stay unreferenced. The .hkt tagfiles (7000000-7000200) are not
/// touched (U-B1: if the game read those instead, the new categories would be absent and the weapons would fall back to
/// their class moveset, the pre-port behaviour).
/// </summary>
public sealed class Ds3Behavior
{
    public const int BehaviorId = 7000500, CharacterId = 7000400, ProjectId = 7000300;
    public const int CmsgSize = 0x100, ClipGenSize = 0x160;
    /// <summary>offsetType values whose children are per weapon category (right, left, both hands).</summary>
    public static readonly HashSet<int> WeaponOffsetTypes = [13, 14, 16];

    public sealed record Cmsg(int Offset, string Name, int OffsetType, int AnimId, List<int> Children);

    readonly BND4 bnd;
    readonly HkPackEdit beh;
    public readonly List<Cmsg> Cmsgs = [];
    public readonly Dictionary<int, string> ClipAnim = [];   // clip generator offset → animationName
    readonly Dictionary<int, List<Cmsg>> byAnim = [];

    public Ds3Behavior(BND4 behbnd)
    {
        bnd = behbnd;
        beh = new HkPackEdit(bnd.Files.First(f => f.ID == BehaviorId).Bytes);
        var pf = beh.Packfile;
        var cls = pf.Objects.ToDictionary(o => o.Offset, o => o.Class);
        var glob = beh.Globals.ToDictionary(g => g.Src, g => g.Dst);
        foreach (var (off, c) in pf.Objects)
            if (c == "hkbClipGenerator" && beh.LocalDst(off + 0x90) is int an) ClipAnim[off] = beh.CString(an);
        foreach (var (off, c) in pf.Objects)
        {
            if (c != "CustomManualSelectorGenerator") continue;
            string name = beh.LocalDst(off + 0x38) is int nm ? beh.CString(nm) : "";
            int n = beh.ReadI32(off + 0x90);
            var kids = new List<int>();
            if (n > 0 && beh.LocalDst(off + 0x88) is int arr)
                for (int i = 0; i < n; i++) kids.Add(glob.TryGetValue(arr + 8 * i, out int g) ? g : -1);
            var m = new Cmsg(off, name, beh.Bytes(off + 0x98, 1)[0], beh.ReadI32(off + 0x9C), kids);
            Cmsgs.Add(m);
            if (!byAnim.TryGetValue(m.AnimId, out var l)) byAnim[m.AnimId] = l = [];
            l.Add(m);
        }
    }

    public static string AnimName(int cat, int local) => $"a{cat:D3}_{local:D6}";

    /// <summary>run 17: the most clips (children) one attack selector may hold. DS3 stores the chosen child's position as a
    /// signed byte (CMSG +0xed; DarkSoulsIII.exe 0x140f171e0 / 0x140f17400 / 0x140f16dfb, static disassembly 2026-11-10):
    /// positions 128-255 read before the array (crash exe+0xf1745b on R1, exe+0xf16e18 on R2), 256+ wrap to another clip, and
    /// a category with no child in a selector of more than 128 falls back to count-1 (negative: crash). Vanilla's largest is
    /// 98; kept at 127 so every position stays 0-126.</summary>
    public const int MaxCmsgChildren = 127;

    /// <summary>run 17: hard build error when any CMSG of <paramref name="behbnd"/> holds more than <see cref="MaxCmsgChildren"/>
    /// children. Returns the largest count (for the log).</summary>
    public static int CheckCapacity(BND4 behbnd, string where)
    {
        var b = new Ds3Behavior(behbnd);
        var over = b.Cmsgs.Where(m => m.Children.Count > MaxCmsgChildren).OrderByDescending(m => m.Children.Count).ToList();
        if (over.Count > 0)
            throw new InvalidDataException($"{where}: {over.Count} behaviour attack selector(s) hold more than {MaxCmsgChildren} clips " +
                $"(DS3 indexes them with a signed byte: crash or the wrong animation): {string.Join(", ", over.Take(8).Select(m => $"{m.Name} {m.Children.Count}"))}");
        return b.Cmsgs.Count == 0 ? 0 : b.Cmsgs.Max(m => m.Children.Count);
    }

    /// <summary>Categories that already have any clip generator (vanilla categories).</summary>
    public HashSet<int> UsedCategories() => ClipAnim.Values.Where(a => a.Length >= 4 && a[0] == 'a' && int.TryParse(a[1..4], out _)).Select(a => int.Parse(a[1..4])).ToHashSet();

    /// <summary>The weapon CMSGs of animId <paramref name="local"/> and, for each, the child to clone for a new category:
    /// the child of <paramref name="templateCats"/> (first that has one), else the CMSG's first weapon-category child.</summary>
    public List<(Cmsg M, int Child)> Hosts(int local, IReadOnlyList<int> templateCats)
    {
        var res = new List<(Cmsg, int)>();
        if (!byAnim.TryGetValue(local, out var ms)) return res;
        foreach (var m in ms)
        {
            if (!WeaponOffsetTypes.Contains(m.OffsetType)) continue;
            int pick = -1;
            foreach (int t in templateCats)
            {
                string want = AnimName(t, local);
                pick = m.Children.FirstOrDefault(k => k >= 0 && ClipAnim.GetValueOrDefault(k) == want, -1);
                if (pick >= 0) break;
            }
            if (pick < 0) pick = m.Children.FirstOrDefault(k => k >= 0 && ClipAnim.TryGetValue(k, out var a) && !a.StartsWith("a000_") && !a.StartsWith("a002_") && !a.StartsWith("a003_"), -1);
            if (pick >= 0) res.Add((m, pick));
        }
        return res;
    }

    /// <summary>ClipName (2026-12-03, binding cap): the clone's animationName when it is not its own name: an entry whose TAE
    /// plays another, already registered clip (an hkx import or a TAE import) points its clip generator at that clip's name, so
    /// it adds no animation name (DS3 binds only the first ~6643 names of hkbCharacterStringData, scratch\everyitem\hks\SURVEY.md).
    /// The selector name (+0x38) stays aCCC_LLLLLL so the CMSG still finds the category, and the TAE events stay aCCC's.</summary>
    public sealed record Registration(int Category, int Local, IReadOnlyList<int> TemplateCats, string? ClipName = null);

    /// <summary>Adds the registrations; returns per registration the number of CMSGs it was added to (0 = the behaviour has
    /// no weapon CMSG for that animation: the engine cannot play it, the caller drops the entry).</summary>
    public Dictionary<(int, int), int> Register(IEnumerable<Registration> regs, out List<string> names)
    {
        names = [];
        var counts = new Dictionary<(int, int), int>();
        var clones = new Dictionary<(int Child, int Cat), int>();
        var adds = new Dictionary<int, List<int>>();          // CMSG offset → new child offsets
        var cmsgOf = Cmsgs.ToDictionary(m => m.Offset);
        foreach (var r in regs)
        {
            var hosts = Hosts(r.Local, r.TemplateCats);
            counts[(r.Category, r.Local)] = hosts.Count;
            if (hosts.Count == 0) continue;
            string an = AnimName(r.Category, r.Local);
            if (r.ClipName == null) names.Add(an);
            foreach (var (m, child) in hosts)
            {
                if (!clones.TryGetValue((child, r.Category), out int nc))
                {
                    nc = CloneClip(child, an, r.ClipName ?? an);
                    clones[(child, r.Category)] = nc;
                }
                if (!adds.TryGetValue(m.Offset, out var l)) adds[m.Offset] = l = [];
                if (!l.Contains(nc)) l.Add(nc);
            }
        }
        foreach (var (off, extra) in adds.OrderBy(kv => kv.Key))
        {
            var m = cmsgOf[off];
            var all = m.Children.Concat(extra).ToList();
            int at = beh.Append(new byte[8 * all.Count], 16);
            for (int i = 0; i < all.Count; i++) beh.AddGlobal(at + 8 * i, all[i]);
            if (beh.LocalDst(off + 0x88) is int) beh.RetargetLocal(off + 0x88, at); else beh.AddLocal(off + 0x88, at);
            beh.PatchI32(off + 0x90, all.Count);
            beh.PatchI32(off + 0x94, all.Count | unchecked((int)0x80000000));
        }
        return counts;
    }

    /// <summary>2026-12-03 (ds3-category-trim): removes every selector child whose animationName is in <paramref name="anims"/>
    /// (the array is rewritten without them, as <see cref="Register"/> rewrites it with additions; the clip generators stay,
    /// unreferenced). Returns the number of children removed.</summary>
    public int RemoveChildren(IReadOnlySet<string> anims)
    {
        int removed = 0;
        foreach (var m in Cmsgs)
        {
            var keep = m.Children.Where(k => !(k >= 0 && ClipAnim.TryGetValue(k, out var a) && anims.Contains(a))).ToList();
            if (keep.Count == m.Children.Count) continue;
            removed += m.Children.Count - keep.Count;
            int at = beh.Append(new byte[8 * Math.Max(1, keep.Count)], 16);
            for (int i = 0; i < keep.Count; i++) beh.AddGlobal(at + 8 * i, keep[i]);
            beh.RetargetLocal(m.Offset + 0x88, at);
            beh.PatchI32(m.Offset + 0x90, keep.Count);
            beh.PatchI32(m.Offset + 0x94, keep.Count | unchecked((int)0x80000000));
        }
        return removed;
    }

    int CloneClip(int child, string animName, string clipName)
    {
        var bytes = beh.Bytes(child, ClipGenSize);
        int at = beh.Append(bytes, 16);
        var (sec, nameOff) = beh.ClassNameOf(child);
        beh.AddVirtual(at, sec, nameOff);
        foreach (var (s, _, d) in beh.Globals.Where(g => g.Src >= child && g.Src < child + ClipGenSize).ToList()) beh.AddGlobal(at + (s - child), d);
        foreach (var (s, d) in beh.Locals.Where(l => l.Src >= child && l.Src < child + ClipGenSize).ToList())
        {
            int rel = s - child;
            if (rel == 0x38) beh.AddLocal(at + rel, beh.AppendString(animName + "_hkx_AutoSet_00"));
            else if (rel == 0x90) beh.AddLocal(at + rel, beh.AppendString(clipName));
            else beh.AddLocal(at + rel, d);
        }
        return at;
    }

    /// <summary>Appends names to a string-pointer array field (hkArray&lt;hkStringPtr&gt;) of the first object of a class.</summary>
    static byte[] GrowStrings(byte[] file, string cls, int field, IEnumerable<string> add)
    {
        var e = new HkPackEdit(file);
        int obj = e.Packfile.Objects.First(o => o.Class == cls).Offset;
        int n = e.ReadI32(obj + field + 8);
        int arr = e.LocalDst(obj + field) ?? throw new InvalidDataException($"{cls}: empty array at +0x{field:X}");
        var old = Enumerable.Range(0, n).Select(i => e.LocalDst(arr + 8 * i) ?? -1).ToList();
        var news = add.ToList();
        int at = e.Append(new byte[8 * (n + news.Count)], 16);
        for (int i = 0; i < n; i++) if (old[i] >= 0) e.AddLocal(at + 8 * i, old[i]);
        for (int i = 0; i < news.Count; i++) e.AddLocal(at + 8 * (n + i), e.AppendString(news[i]));
        e.RetargetLocal(obj + field, at);
        e.PatchI32(obj + field + 8, n + news.Count);
        e.PatchI32(obj + field + 12, (n + news.Count) | unchecked((int)0x80000000));
        return e.Write();
    }

    /// <summary>The edited behbnd files (the binder keeps every other file).</summary>
    public void Save(List<string> animNames)
    {
        bnd.Files.First(f => f.ID == BehaviorId).Bytes = beh.Write();
        var ch = bnd.Files.First(f => f.ID == CharacterId);
        ch.Bytes = GrowStrings(ch.Bytes, "hkbCharacterStringData", 0xE8, animNames);
        var pr = bnd.Files.First(f => f.ID == ProjectId);
        pr.Bytes = GrowStrings(pr.Bytes, "hkbProjectStringData", 0x10, animNames.Select(a => $"..\\..\\..\\..\\Model\\chr\\c0000\\hkx\\{a[..4]}\\{a}.hkx"));
    }

    // ------------------------------------------------------------------ reading back (verify)

    /// <summary>All (CMSG name, child animationName) pairs of a behaviour file, plus the animation-name list.</summary>
    public static (List<(string Cmsg, int AnimId, string Anim)> Children, List<string> CharNames, List<string> ProjFiles) Read(BND4 behbnd)
    {
        var b = new Ds3Behavior(behbnd);
        var kids = new List<(string, int, string)>();
        foreach (var m in b.Cmsgs) foreach (var k in m.Children) kids.Add((m.Name, m.AnimId, k >= 0 ? b.ClipAnim.GetValueOrDefault(k, "?") : "null"));
        return (kids, StringArray(behbnd.Files.First(f => f.ID == CharacterId).Bytes, "hkbCharacterStringData", 0xE8),
                StringArray(behbnd.Files.First(f => f.ID == ProjectId).Bytes, "hkbProjectStringData", 0x10));
    }

    public static List<string> StringArray(byte[] file, string cls, int field)
    {
        var pf = new Lordran.Tools.Formats.Havok.HkPackfile(file);
        var d = pf.Sections.First(s => s.Name == "__data__");
        int obj = pf.Objects.First(o => o.Class == cls).Offset;
        int n = BinaryPrimitives.ReadInt32LittleEndian(file.AsSpan(d.Start + obj + field + 8));
        int arr = d.Local[obj + field];
        var l = new List<string>(n);
        for (int i = 0; i < n; i++)
        {
            int s = d.Start + d.Local[arr + 8 * i]; int e2 = s; while (file[e2] != 0) e2++;
            l.Add(System.Text.Encoding.ASCII.GetString(file, s, e2 - s));
        }
        return l;
    }
}

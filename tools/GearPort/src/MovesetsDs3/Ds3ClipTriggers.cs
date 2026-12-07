using SoulsFormats;

namespace GearPort.MovesetsDs3;

/// <summary><c>ds3-clip-triggers BEHBND aCCC_LLLLLL[,..]</c> (2026-11-16, spell-look): the behaviour clip triggers of DS3 clip
/// generators (hkbClipGenerator → hkbClipTriggerArray: per trigger localTime f32 @0, event id i32 @8, relativeToEndOfClip
/// @0x18; element size 0x20, hk2014 64-bit) with the event names (hkbBehaviorGraphStringData.eventNames). DS3 fires spells
/// from such behaviour events, not from the TAE. Read-only.</summary>
public static class Ds3ClipTriggers
{
    public static Dictionary<string, List<(float Time, int Event, string Name, bool FromEnd)>> Read(BND4 behbnd, IEnumerable<string> anims)
    {
        var beh = new HkPackEdit(behbnd.Files.First(f => f.ID == Ds3Behavior.BehaviorId).Bytes);
        var pf = beh.Packfile;
        float F32(int o) => BitConverter.ToSingle(beh.Bytes(o, 4));
        var globals = beh.Globals.GroupBy(g => g.Src).ToDictionary(g => g.Key, g => g.First().Dst);
        var cls = pf.Objects.ToDictionary(o => o.Offset, o => o.Class);
        // event names
        var names = new List<string>();
        foreach (var (off, c) in pf.Objects.Where(o => o.Class == "hkbBehaviorGraphStringData"))
            if (beh.LocalDst(off + 0x10) is int arr)
            {
                int n = beh.ReadI32(off + 0x18);
                for (int i = 0; i < n; i++) names.Add(beh.LocalDst(arr + 8 * i) is int s ? beh.CString(s) : "");
                break;
            }
        var want = anims.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var o = new Dictionary<string, List<(float, int, string, bool)>>(StringComparer.OrdinalIgnoreCase);
        foreach (var (off, c) in pf.Objects.Where(x => x.Class == "hkbClipGenerator"))
        {
            if (beh.LocalDst(off + 0x90) is not int an) continue;
            string anim = beh.CString(an);
            if (!want.Contains(anim)) continue;
            var list = o.TryGetValue(anim, out var l0) ? l0 : o[anim] = [];
            if (Environment.GetEnvironmentVariable("CLIPTRIG_DEBUG") == "1")
                Console.WriteLine($"  {anim} @{off:X}: globals " + string.Join(" ", Enumerable.Range(0, Ds3Behavior.ClipGenSize / 8).Select(i => off + 8 * i).Where(globals.ContainsKey).Select(k => $"+{k - off:X}->{(cls.TryGetValue(globals[k], out var cc) ? cc : "?")}"))
                    + " locals " + string.Join(" ", beh.Locals.Where(x => x.Src >= off && x.Src < off + Ds3Behavior.ClipGenSize).Select(x => $"+{x.Src - off:X}")));
            for (int k = off; k < off + Ds3Behavior.ClipGenSize; k += 8)
            {
                if (!globals.TryGetValue(k, out int dst) || !cls.TryGetValue(dst, out var dc) || dc != "hkbClipTriggerArray") continue;
                if (beh.LocalDst(dst + 0x10) is not int arr) continue;
                int n = beh.ReadI32(dst + 0x18);
                for (int i = 0; i < n; i++)
                {
                    int t = arr + 0x20 * i, ev = beh.ReadI32(t + 8);
                    list.Add((F32(t), ev, ev >= 0 && ev < names.Count ? names[ev] : "?", beh.Bytes(t + 0x18, 1)[0] != 0));
                }
            }
        }
        return o;
    }

    public static int Run(string[] args)
    {
        var pos = Program.WithoutOptions(args);
        var b = File.ReadAllBytes(pos[1]);
        var bnd = BND4.Read(DCX.Is(b) ? DCX.Decompress(b).ToArray() : b);
        if (pos[2].StartsWith("clips:"))
        {
            var d = new Ds3Behavior(bnd);
            var re = new System.Text.RegularExpressions.Regex(pos[2][6..]);
            var parentOf = d.Cmsgs.SelectMany(m => m.Children.Select(c => (c, m.Name))).GroupBy(x => x.c).ToDictionary(g => g.Key, g => string.Join("|", g.Select(x => x.Name).Distinct()));
            foreach (var (off, a) in d.ClipAnim.Where(kv => re.IsMatch(kv.Value)).OrderBy(kv => kv.Value))
                Console.WriteLine($"{a}\t{parentOf.GetValueOrDefault(off, "(no CMSG)")}");
            return 0;
        }
        if (pos[2] == "charstring")
        {
            // 2026-12-03: every array field (local fixup + count) of hkbCharacterStringData in Characters\c0000.hkx
            var ch = new HkPackEdit(bnd.Files.First(f => f.ID == Ds3Behavior.CharacterId).Bytes);
            foreach (var (off, c) in ch.Packfile.Objects.Where(x => x.Class == "hkbCharacterStringData"))
                for (int k = 0; k < 0x180; k += 8)
                    if (ch.LocalDst(off + k) is int d)
                    {
                        int n = ch.ReadI32(off + k + 8);
                        string first = ch.LocalDst(d) is int s0 ? ch.CString(s0) : "";
                        Console.WriteLine($"+0x{k:X}\tcount {n}\tfirst {first}");
                    }
            return 0;
        }
        if (pos[2].StartsWith("charnames:"))
        {
            // 2026-12-03: index of matching names in hkbCharacterStringData.animationNames and hkbProjectStringData.animationFilenames
            var (_, chars, proj) = Ds3Behavior.Read(bnd);
            var re = new System.Text.RegularExpressions.Regex(pos[2][10..]);
            Console.WriteLine($"animationNames {chars.Count}, animationFilenames {proj.Count}");
            for (int i = 0; i < chars.Count; i++) if (re.IsMatch(chars[i])) Console.WriteLine($"char\t{i}\t{chars[i]}");
            for (int i = 0; i < proj.Count; i++) if (re.IsMatch(proj[i])) Console.WriteLine($"proj\t{i}\t{proj[i]}");
            return 0;
        }
        if (pos[2].StartsWith("clipraw:"))
        {
            // 2026-12-03 (dscboot ds3_category_hook): raw tail of matching hkbClipGenerators, +0xA0..+0xE0 (animationInternalId
            // word +0xBC, mode byte +0xBE, runtime binding +0xD0; DS3's isValid needs +0xD0 or +0xBC != -1)
            var beh = new HkPackEdit(bnd.Files.First(f => f.ID == Ds3Behavior.BehaviorId).Bytes);
            var re = new System.Text.RegularExpressions.Regex(pos[2][8..]);
            foreach (var (off, c) in beh.Packfile.Objects.Where(x => x.Class == "hkbClipGenerator"))
            {
                if (beh.LocalDst(off + 0x90) is not int an) continue;
                string anim = beh.CString(an);
                if (!re.IsMatch(anim)) continue;
                string nm = beh.LocalDst(off + 0x38) is int nn ? beh.CString(nn) : "?";
                Console.WriteLine($"{anim}\t{nm}\t@{off:X}\t{Convert.ToHexString(beh.Bytes(off + 0xA0, 0x40))}");
            }
            return 0;
        }
        if (pos[2].StartsWith("cmsg:"))
        {
            var d = new Ds3Behavior(bnd);
            string q = pos[2][5..];
            foreach (var m in d.Cmsgs.Where(m => m.Name.Contains(q, StringComparison.OrdinalIgnoreCase) || m.Children.Any(c => d.ClipAnim.TryGetValue(c, out var a) && a.Contains(q, StringComparison.OrdinalIgnoreCase))))
                Console.WriteLine($"{m.Name} offsetType {m.OffsetType} animId {m.AnimId}: {string.Join(" ", m.Children.Select(c => d.ClipAnim.GetValueOrDefault(c, "?")))}");
            return 0;
        }
        var r = Read(bnd, pos[2].Split(','));
        foreach (var (anim, l) in r.OrderBy(kv => kv.Key))
            Console.WriteLine($"{anim}: {string.Join(" ", l.OrderBy(x => x.Time).Select(x => $"{x.Name}({x.Event})@{x.Time:0.00}{(x.FromEnd ? "e" : "")}"))}");
        return 0;
    }
}

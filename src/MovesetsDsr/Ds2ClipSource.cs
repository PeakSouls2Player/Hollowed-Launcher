using System.Text.RegularExpressions;
using Lordran.Tools.Formats;
using Lordran.Tools.Formats.Morpheme;
using SoulsFormats;

namespace GearPort.MovesetsDsr;

/// <summary>
/// DS2 player clips for the DSR moveset port: c0001.anibnd.dcx (Morpheme: NMB + NSA clips, BND id = clip index) and
/// timeact\chr\c000100_pl.tae (anim id = WeaponAttackMotionParam.attackAnim; event 2200 = hit window). An attackAnim
/// CC·10⁶ + HH·10⁴ + NNNN plays the clip named aCC_HH_NNNN_* in the NMB file-name table (ds2-movesets.md; the network's
/// class leaves carry these names); a class without its own clip uses the nearest class's (MV4b). Each clip's channel map
/// is the one its network leaf (node type 104, attrib 21) names at +0x78.
/// </summary>
public sealed class Ds2ClipSource
{
    public SrcSkeleton Skeleton = null!;
    NmbRig rig = null!;
    readonly Dictionary<int, byte[]> nsa = [];
    readonly Dictionary<int, uint> mapOfClip = [];
    readonly Dictionary<uint, NmbChannelMap> maps = [];
    readonly Dictionary<(int Hh, int Nnnn), List<(int Cc, int Clip)>> byNumber = [];
    Ds2TaeFile pl = null!;
    public int ClipCount => nsa.Count;

    public static Ds2ClipSource Open(string ds2DataDir)
    {
        string ani = Path.Combine(ds2DataDir, "morpheme4", "chr", "c0001.anibnd.dcx"), tae = Path.Combine(ds2DataDir, "timeact", "chr", "c000100_pl.tae");
        foreach (var p in new[] { ani, tae })
            if (!File.Exists(p)) throw new FileNotFoundException($"DS2 file missing: {p} (Michael's PC: C:\\Modding\\BonfireCollection\\data\\ds2\\{Path.GetRelativePath(ds2DataDir, p)})");
        var s = new Ds2ClipSource();
        var raw = File.ReadAllBytes(ani);
        if (DCX.Is(raw)) raw = DCX.Decompress(raw);
        var bnd = BND4.Read(raw);
        var nmbFile = bnd.Files.First(f => f.Name.EndsWith(".nmb", StringComparison.OrdinalIgnoreCase));
        var nmb = NmbFile.Read(nmbFile.Bytes);
        s.rig = NmbRig.Read(nmb.Bundles[nmb.IndexOf(1)].Data);
        s.Skeleton = SrcSkeleton.FromMorpheme(s.rig);
        foreach (var b in nmb.Bundles.Where(x => x.Type == 2)) s.maps[b.AssetId] = NmbChannelMap.Read(b.Data);
        var names = NmbFileNamesFull.Read(nmb.Bundles[nmb.IndexOf(13)].Data);
        foreach (var f in bnd.Files.Where(f => f.Name.EndsWith(".nsa", StringComparison.OrdinalIgnoreCase))) s.nsa[f.ID] = f.Bytes;
        var net = new NmbNetClone(nmbFile.Bytes).View();
        foreach (var node in net.Nodes())
        {
            if (node.Type != 104 || NmbNetwork.Find(node, 21) is not { } sa) continue;
            int ci = net.ClipIndex(sa);
            s.mapOfClip.TryAdd(ci, net.U32(sa.Offset + 0x78));
        }
        var re = new Regex(@"^a(\d\d)_(\d\d)_(\d\d\d\d)_", RegexOptions.IgnoreCase);
        for (int i = 0; i < names.Files.Count; i++)
        {
            var m = re.Match(Path.GetFileName(names.Files[i].Replace('\\', '/')));
            if (!m.Success || !s.nsa.ContainsKey(i)) continue;
            var k = (int.Parse(m.Groups[2].Value), int.Parse(m.Groups[3].Value));
            if (!s.byNumber.TryGetValue(k, out var l)) s.byNumber[k] = l = [];
            l.Add((int.Parse(m.Groups[1].Value), i));
        }
        s.pl = Ds2TaeFile.Read(File.ReadAllBytes(tae));
        return s;
    }

    /// <summary>The clip index that attackAnim <paramref name="anim"/> plays and how it was found; −1 when none.</summary>
    public (int Clip, string How) ClipOf(int anim)
    {
        int cc = anim / 1_000_000, hh = anim / 10_000 % 100, nn = anim % 10_000;
        if (!byNumber.TryGetValue((hh, nn), out var l) || l.Count == 0) return (-1, $"no clip a??_{hh:D2}_{nn:D4} in c0001");
        var withMap = l.Where(x => mapOfClip.ContainsKey(x.Clip)).ToList();
        if (withMap.Count == 0) return (-1, $"clips a??_{hh:D2}_{nn:D4} have no network leaf (no channel map)");
        if (withMap.Where(x => x.Cc == cc).ToList() is { Count: > 0 } own) return (own[0].Clip, $"clip {own[0].Clip} a{cc:D2}_{hh:D2}_{nn:D4}");
        var pick = withMap.OrderBy(x => Math.Abs(x.Cc - cc)).ThenBy(x => x.Cc).First();
        return (pick.Clip, $"clip {pick.Clip} a{pick.Cc:D2}_{hh:D2}_{nn:D4} (no a{cc:D2} clip: nearest class, MV4b)");
    }

    public SrcClip Clip(int clipIndex)
    {
        var a = NsaCodec.Decode(NsaFile.Parse(nsa[clipIndex]));
        var map = maps[mapOfClip[clipIndex]];
        return SrcClip.FromNsa(a, Skeleton, map.AnimToRig);
    }

    /// <summary>c000100_pl hit windows (event 2200, seconds of the clip at speed 1) of attackAnim <paramref name="anim"/>.</summary>
    public List<(double S, double E)> Hits(int anim)
    {
        var a = pl.Find(anim);
        return a == null ? [] : Ds2TaeFile.Events(a).Where(e => e.Type == 2200).Select(e => ((double)e.Start, (double)e.End)).OrderBy(x => x.Item1).ToList();
    }

    public bool HasTae(int anim) => pl.Find(anim) != null;

    /// <summary>Every named clip: class, group, number, clip index.</summary>
    public IEnumerable<(int Cc, int Hh, int Nn, int Clip)> Named() => byNumber.SelectMany(kv => kv.Value.Select(v => (v.Cc, kv.Key.Hh, kv.Key.Nnnn, v.Clip)));

    /// <summary>Every c000100_pl event of attackAnim <paramref name="anim"/> (type, seconds at speed 1).</summary>
    public List<(int Type, double S, double E)> Events(int anim)
    {
        var a = pl.Find(anim);
        return a == null ? [] : Ds2TaeFile.Events(a).Select(e => ((int)e.Type, (double)e.Start, (double)e.End)).OrderBy(x => x.Item2).ToList();
    }
}

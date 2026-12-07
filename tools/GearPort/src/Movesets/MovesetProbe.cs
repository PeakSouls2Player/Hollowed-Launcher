using Lordran.Tools.Build.Chr;
using SoulsFormats;

namespace GearPort.Movesets;

/// <summary><c>moveset-probe SPATK MOTION LOCAL...</c>: how a DS3 weapon's local animation ids resolve (TAE, clip), the
/// clip's length, root motion end, hit (event 1) and JumpTable (event 0) windows. Evidence for the slot table of
/// <see cref="Ds2MovesetPorter"/>.</summary>
public static class MovesetProbe
{
    public static int Run(string[] args)
    {
        var src = Ds3AnimSource.Open(Ds2MovesetPorter.Ds3ChrDir());
        int sp = int.Parse(args[1]), motion = int.Parse(args[2]);
        Console.WriteLine($"DS3 skeleton: {src.Skeleton.Names.Count} bones; first {string.Join(",", src.Skeleton.Names.Take(10))}");
        foreach (string l in args.Skip(3))
        {
            Ds3AnimSource.Resolved? r;
            try { r = src.Resolve(sp, motion, int.Parse(l)); } catch (Exception e) { Console.WriteLine($"{l}: {e.Message}"); continue; }
            if (r == null) { Console.WriteLine($"{l}: not in a{sp} / a{motion}"); continue; }
            var s = src.Samples(r.ClipId, out var clip);
            var rf = clip.RefFrame;
            string root = rf.Count > 0 ? $"root end ({rf[^1][0]:0.00},{rf[^1][1]:0.00},{rf[^1][2]:0.00}) yaw {rf[^1][3] * 180 / Math.PI:0}°" : "no root motion";
            var ev = r.Entry.Events.OrderBy(e => e.StartTime).ToList();
            string hits = string.Join(" ", ev.Where(e => e.Type == 1).Select(e => $"[{e.StartTime:0.00}-{e.EndTime:0.00}]"));
            string jt = string.Join(" ", ev.Where(e => e.Type == 0).Select(e => $"{BitConverter.ToInt32(e.GetParameterBytes(false), 0)}[{e.StartTime:0.00}-{e.EndTime:0.00}]"));
            // pelvis travel in the bone tracks (root motion must be in the reference frame only)
            int pel = src.Skeleton.Names.IndexOf("Pelvis"), rp = src.Skeleton.Names.IndexOf("RootPos");
            string bones = "";
            foreach (int b in new[] { 0, rp, pel })
                if (b >= 0 && s.Tracks.TryGetValue(b, out var tr)) bones += $" {src.Skeleton.Names[b]} t0 ({tr[0].T[0]:0.00},{tr[0].T[1]:0.00},{tr[0].T[2]:0.00}) tN ({tr[^1].T[0]:0.00},{tr[^1].T[1]:0.00},{tr[^1].T[2]:0.00});";
            Console.WriteLine($"{l}: {r.How} clip {r.ClipId}: {clip.Duration:0.00}s {clip.NumFrames}f; {root}; hits {hits}; JT {jt};{bones}");
            // GEARPORT_PROBE_EVENTS=1 (queue 2026-12-03, Sanctum Repeating Crossbow): every TAE event of the entry (type, window,
            // first int params), e.g. to see how a crossbow shot fires its bolts
            if (Environment.GetEnvironmentVariable("GEARPORT_PROBE_EVENTS") == "1")
                foreach (var e in ev.Where(e => e.Type != 0))
                {
                    var pb = e.GetParameterBytes(false);
                    var ints = Enumerable.Range(0, Math.Min(6, pb.Length / 4)).Select(i => BitConverter.ToInt32(pb, i * 4));
                    Console.WriteLine($"    event {e.Type} [{e.StartTime:0.000}-{e.EndTime:0.000}] {string.Join(" ", ints)}");
                }
            // world-rotation speed of the arm bones per frame (a decode glitch shows as a spike that returns; a swing as a ramp)
            var br = Ds1AnimBridge.Bridge(s);
            var pose = Lordran.Tools.Formats.Morpheme.MorphemePose.From(Ds1RigAnims.WithDs2Names(br.Skeleton));
            foreach (string bn in new[] { "R_UpperArm", "R_Forearm" })
            {
                int bi = pose.Index(bn); var steps = new List<string>();
                Lordran.Tools.Formats.Morpheme.Q4? prev = null;
                for (int f = 0; f < br.Anim.Frames; f++)
                {
                    var q = pose.World(br.Anim, f, false).Rot[bi];
                    if (prev is { } pq) steps.Add($"{Lordran.Tools.Formats.Morpheme.MorphemeMath.AngleDeg(pq, q):0}");
                    prev = q;
                }
                Console.WriteLine($"   {bn} °/frame: {string.Join(" ", steps)} (blocks of {clip.MaxFramesPerBlock}, {clip.Kind})");
            }
        }
        return 0;
    }
}

/// <summary><c>moveset-netdiff A.anibnd.dcx B.anibnd.dcx</c>: where two c0001 builds differ (binder files, NMB bundles,
/// network items by kind / node index). Used to check NmbNetClone.CloneBatch against the sequential clones.</summary>
public static class MovesetNetDiff
{
    public static int Run(string[] args)
    {
        static (SoulsFormats.BND4, Lordran.Tools.Formats.Morpheme.NmbFile) Read(string p)
        {
            var raw = File.ReadAllBytes(p);
            if (DCX.Is(raw)) raw = DCX.Decompress(raw);
            var b = BND4.Read(raw);
            return (b, Lordran.Tools.Formats.Morpheme.NmbFile.Read(b.Files.First(f => f.Name.EndsWith(".nmb", StringComparison.OrdinalIgnoreCase)).Bytes));
        }
        var (ba, na) = Read(args[1]); var (bb, nb) = Read(args[2]);
        int fd = 0;
        for (int i = 0; i < Math.Min(ba.Files.Count, bb.Files.Count); i++)
            if (ba.Files[i].Name != bb.Files[i].Name || ba.Files[i].ID != bb.Files[i].ID || (!ba.Files[i].Name.EndsWith(".nmb") && !ba.Files[i].Bytes.AsSpan().SequenceEqual(bb.Files[i].Bytes))) { if (fd++ < 5) Console.WriteLine($"file {i}: {ba.Files[i].Name} vs {bb.Files[i].Name}"); }
        Console.WriteLine($"binder: {ba.Files.Count} vs {bb.Files.Count} files, {fd} differ (NMB excluded)");
        int bd = 0;
        for (int i = 0; i < Math.Min(na.Bundles.Count, nb.Bundles.Count); i++)
        {
            var x = na.Bundles[i]; var y = nb.Bundles[i];
            if (x.AssetId != y.AssetId || x.Type != y.Type || !x.Data.AsSpan().SequenceEqual(y.Data)) { if (bd++ < 8) Console.WriteLine($"bundle {i}: type {x.Type}/{y.Type} id {x.AssetId:X8}/{y.AssetId:X8} len {x.Data.Length}/{y.Data.Length}"); }
        }
        Console.WriteLine($"NMB: {na.Bundles.Count} vs {nb.Bundles.Count} bundles, {bd} differ");
        var ia = Lordran.Tools.Formats.Morpheme.NmbNetEdit.BuildItems(na.Bundles[na.IndexOf(10)].Data);
        var ib = Lordran.Tools.Formats.Morpheme.NmbNetEdit.BuildItems(nb.Bundles[nb.IndexOf(10)].Data);
        Console.WriteLine($"network items {ia.Count} vs {ib.Count}");
        int id = 0;
        for (int i = 0; i < Math.Min(ia.Count, ib.Count); i++)
            if (ia[i].Kind != ib[i].Kind || ia[i].Idx != ib[i].Idx || !ia[i].Data.AsSpan().SequenceEqual(ib[i].Data))
            {
                if (id++ < 12)
                {
                    int k = 0; while (k < Math.Min(ia[i].Data.Length, ib[i].Data.Length) && ia[i].Data[k] == ib[i].Data[k]) k++;
                    // the rest after skipping 0xCD padding on both sides
                    int ka = k, kb = k;
                    while (ka < ia[i].Data.Length && ia[i].Data[ka] == 0xCD) ka++;
                    while (kb < ib[i].Data.Length && ib[i].Data[kb] == 0xCD) kb++;
                    bool restSame = ia[i].Data.AsSpan(ka).SequenceEqual(ib[i].Data.AsSpan(kb));
                    Console.WriteLine($"item {i}: {ia[i].Kind} {ia[i].Idx} vs {ib[i].Kind} {ib[i].Idx}, len {ia[i].Data.Length}/{ib[i].Data.Length}, first diff at 0x{k:X}; past 0xCD padding ({ka - k} / {kb - k} bytes) the rest is {(restSame ? "identical" : "different")}");
                }
            }
        Console.WriteLine($"{id} items differ");
        return 0;
    }
}

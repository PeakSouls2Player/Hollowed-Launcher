using System.Globalization;
using System.Numerics;
using Lordran.Tools.Build.Chr;
using Lordran.Tools.Formats.Havok;
using Lordran.Tools.Formats.Morpheme;
using SoulsFormats;

namespace Lordran.Tools.Commands;

/// <summary>
/// Commands for the 1:1 DS1 character pipeline (session 8, track chr step 2; see Build/Chr/Ds1Rig*.cs):
/// <list type="bullet">
/// <item><c>clip-survey SRC [--ds1 SKELETON] [--filter A00_]</c>: per clip of a DS1 anibnd (DSR chr/cNNNN.anibnd.dcx) or a
/// DS2 anibnd: frames, duration, root motion (end position in Morpheme space, yaw), character-root / pelvis / head
/// heights at the start and end, loop closure (largest bone-rotation change from the first to the last frame) and the
/// stance-foot speed with the trajectory applied. The evidence for the DS1 → DS2 clip role table.</item>
/// <item><c>clip-vs-bind</c>, <c>param-row</c>, <c>tae-roundtrip</c>, <c>steps-calib</c>: evidence lookups (see each method).</item>
/// <item><c>ds1rig-build OUTDIR</c> / <c>ds1rig-check OUTDIR [-v] [--pack DIR]</c>: the 1:1 unarmed Asylum Hollow without a pack,
/// and its validation (rig, channel map, clips, SourceAnim attribs, FLVER vs rig, ragdoll, per-clip foot planting vs the
/// DS1 source, TAEs, a built pack's files and EnemyParam rows).</item>
/// <item><c>pose-view MODEL.bnd ANIBND CLIP OUT.png</c>: the model skinned by a clip the way DS2 binds it, rendered.</item>
/// </list>
/// </summary>
public static class Ds1ChrTools
{
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    static string F(double v, string f = "0.###") => v.ToString(f, Inv);

    public sealed record ClipStats(string Name, int Frames, double Fps, double Duration, V3 RootEnd, double YawDeg,
        double RootZ0, double RootZ1, double PelvisZ1, double HeadZ0, double HeadZ1, double MinFootZ, double LoopDeg, double StanceSpeed, double FootDrift)
    {
        public V3 HeadEnd, HeadLean; public double FaceZ;
    }

    /// <summary>Stats of one decoded clip on its rig (names: character root, pelvis, head, L/R foot).</summary>
    public static ClipStats Stats(string name, NsaAnim a, MorphemePose pose, string root, string pelvis, string head, string lfoot, string rfoot)
    {
        int ri = pose.Index(root), pi = pose.Index(pelvis), hi = pose.Index(head), li = pose.Index(lfoot), rf = pose.Index(rfoot);
        int nf = a.Frames;
        var w0 = pose.World(a, 0, false); var w1 = pose.World(a, nf - 1, false);
        double loop = 0;
        for (int c = 2; c < a.ChannelCount; c++) loop = Math.Max(loop, MorphemeMath.AngleDeg(a.Rot[c][0], a.Rot[c][nf - 1]));
        double minFoot = double.MaxValue, stance = 0, drift = 0;
        V3? pl = null, pr = null;
        for (int f = 0; f < nf; f++)
        {
            var w = pose.World(a, f, true);
            minFoot = Math.Min(minFoot, Math.Min(w.Pos[li].Z, w.Pos[rf].Z));
            if (pl is { } l && pr is { } r)
            {
                double sl = MorphemePose.Dist(l, w.Pos[li]) * a.Fps, sr = MorphemePose.Dist(r, w.Pos[rf]) * a.Fps;
                stance += Math.Min(sl, sr);
            }
            pl = w.Pos[li]; pr = w.Pos[rf];
        }
        // drift of the lower foot between the first and last frame without trajectory (in-place clips: should be ~0)
        drift = Math.Min(MorphemePose.Dist(w0.Pos[li], w1.Pos[li]), MorphemePose.Dist(w0.Pos[rf], w1.Pos[rf]));
        var q = a.RootRot[^1];
        double yaw = 2 * Math.Atan2(q.Z, q.W) * 180 / Math.PI;
        // head: end offset from the start (trajectory applied), largest horizontal lean, and where the face points at the end
        var h0 = pose.World(a, 0, true); var h1 = pose.World(a, nf - 1, true);
        V3 lean = new(0, 0, 0); double best = -1;
        for (int f = 0; f < nf; f++)
        {
            var w = pose.World(a, f, false);
            double dx = w.Pos[hi].X - w0.Pos[hi].X, dy = w.Pos[hi].Y - w0.Pos[hi].Y;
            if (dx * dx + dy * dy > best) { best = dx * dx + dy * dy; lean = new V3(dx, dy, w.Pos[hi].Z - w0.Pos[hi].Z); }
        }
        // face direction: the bind-pose forward (-Y) carried by the head's rotation change since frame 0
        var dq = MorphemeMath.Mul(h1.Rot[hi], MorphemeMath.Conj(h0.Rot[hi]));
        var face = MorphemeMath.Rotate(dq, new V3(0, -1, 0));
        return new ClipStats(name, nf, a.Fps, (nf - 1) / a.Fps, a.RootPos[^1], yaw, w0.Pos[ri].Z, w1.Pos[ri].Z, w1.Pos[pi].Z, w0.Pos[hi].Z, w1.Pos[hi].Z,
            minFoot, loop, nf > 1 ? stance / (nf - 1) : 0, drift)
        { HeadEnd = new V3(h1.Pos[hi].X - h0.Pos[hi].X, h1.Pos[hi].Y - h0.Pos[hi].Y, h1.Pos[hi].Z - h0.Pos[hi].Z), HeadLean = lean, FaceZ = face.Z };
    }

    public static string Line(ClipStats s) =>
        $"{s.Name,-34} {s.Frames,4}f {F(s.Fps, "0.##"),5}fps {F(s.Duration, "0.000"),6}s root({F(s.RootEnd.X, "0.00"),6},{F(s.RootEnd.Y, "0.00"),6},{F(s.RootEnd.Z, "0.00"),6}) yaw {F(s.YawDeg, "0"),5} "
        + $"rootZ {F(s.RootZ0, "0.00")}->{F(s.RootZ1, "0.00")} pelvisZ1 {F(s.PelvisZ1, "0.00")} headZ {F(s.HeadZ0, "0.00")}->{F(s.HeadZ1, "0.00")} footZmin {F(s.MinFootZ, "0.00")} loop {F(s.LoopDeg, "0")}deg stance {F(s.StanceSpeed, "0.00")}m/s drift {F(s.FootDrift, "0.000")}"
        + $" headEnd({F(s.HeadEnd.X, "0.00")},{F(s.HeadEnd.Y, "0.00")}) lean({F(s.HeadLean.X, "0.00")},{F(s.HeadLean.Y, "0.00")},{F(s.HeadLean.Z, "0.00")}) faceZ {F(s.FaceZ, "0.00")}";

    /// <summary><c>param-row dsr|ds2 PARAM ID...</c>: every non-zero field of the rows (evidence lookups, e.g. the DS1
    /// SpEffect a TAE event adds).</summary>
    public static int ParamRow(string[] args)
    {
        var store = args[1].ToLowerInvariant() == "dsr" ? Formats.ParamStore.LoadDsr(Program.DefaultDsrRoot) : Formats.ParamStore.LoadDs2(Program.DefaultDs2Root, ExtractDs2.DefaultOut);
        foreach (int id in args.Skip(3).Select(int.Parse))
        {
            var row = store.Params[args[2]][id];
            if (row == null) { Console.WriteLine($"{id}: no row"); continue; }
            Console.WriteLine($"{id} {store.RowName(args[2], id)}: " + string.Join(" ", row.Cells.Where(c => Convert.ToString(c.Value, Inv) is not ("0" or "-1" or "")).Select(c => $"{c.Def.InternalName}={(c.Value is byte[] b ? Convert.ToHexString(b) : Convert.ToString(c.Value, Inv))}")));
        }
        return 0;
    }

    /// <summary><c>clip-vs-bind ANIBND CLIP [OTHER]</c>: per channel, the largest rotation difference of CLIP's frames from
    /// the rig bind pose (and from OTHER's frame 0): tells full-pose clips from bind-relative (additive) ones.</summary>
    public static int ClipVsBind(string[] args)
    {
        var files = MorphemeTools.LoadFiles(args[1]);
        var nmb = NmbFile.Read(files.First(f => f.Name.EndsWith(".nmb", StringComparison.OrdinalIgnoreCase)).Bytes);
        var rig = NmbRig.Read(nmb.Bundles[nmb.IndexOf(1)].Data);
        var map = NmbChannelMap.Read(nmb.Bundles[nmb.IndexOf(2)].Data);
        NsaAnim Clip(string sub) => NsaCodec.Decode(NsaFile.Parse(files.First(f => f.Name.Contains(sub, StringComparison.OrdinalIgnoreCase) && f.Name.EndsWith(".nsa")).Bytes));
        var a = Clip(args[2]);
        var o = args.Length > 3 ? Clip(args[3]) : null;
        double sumB = 0, sumO = 0;
        for (int c = 0; c < a.ChannelCount; c++)
        {
            int b = map.AnimToRig[c];
            var bq = new Q4(rig.BindRot[b][3], rig.BindRot[b][0], rig.BindRot[b][1], rig.BindRot[b][2]);
            double db = 0, dO = 0;
            for (int f = 0; f < a.Frames; f++)
            {
                db = Math.Max(db, MorphemeMath.AngleDeg(a.Rot[c][f], bq));
                if (o != null) dO = Math.Max(dO, MorphemeMath.AngleDeg(a.Rot[c][f], o.Rot[c][0]));
            }
            sumB += db; sumO += dO;
            Console.WriteLine($"  ch {c,2} {rig.Names[b],-16} vs bind {F(db, "0.0"),6} deg{(o != null ? $"  vs other f0 {F(dO, "0.0"),6} deg" : "")}  t=({F(a.Pos[c][0].X)},{F(a.Pos[c][0].Y)},{F(a.Pos[c][0].Z)}) bindT=({F(rig.BindPos[b][0])},{F(rig.BindPos[b][1])},{F(rig.BindPos[b][2])})");
        }
        Console.WriteLine($"mean max angle vs bind {F(sumB / a.ChannelCount, "0.0")} deg{(o != null ? $", vs other {F(sumO / a.ChannelCount, "0.0")} deg" : "")}");
        return 0;
    }

    /// <summary><c>tae-roundtrip FILE...</c>: SoulsFormats TAE read → write byte comparison (DS2 SOTFS TAEs are written by
    /// the 1:1 pipeline, so the writer has to be exact on vanilla files first).</summary>
    public static int TaeRoundtrip(string[] args)
    {
        int ok = 0, n = 0;
        foreach (var path in args.Skip(1).SelectMany(p => Directory.Exists(p) ? Directory.GetFiles(p, "*.tae") : [p]))
        {
            n++;
            byte[] a = File.ReadAllBytes(path);
            try
            {
                byte[] b = TAE.Read(a).Write();
                bool same = a.AsSpan().SequenceEqual(b);
                ok += same ? 1 : 0;
                if (!same)
                {
                    int i = 0; while (i < Math.Min(a.Length, b.Length) && a[i] == b[i]) i++;
                    Console.WriteLine($"  {Path.GetFileName(path)}: DIFF (len {a.Length}/{b.Length}, first diff 0x{i:X})");
                }
            }
            catch (Exception e) { Console.WriteLine($"  {Path.GetFileName(path)}: {e.GetType().Name} {e.Message}"); }
        }
        Console.WriteLine($"TAE round trip byte-identical {ok}/{n}");
        return 0;
    }

    /// <summary><c>ds1rig-build OUTDIR</c>: builds the 1:1 unarmed Asylum Hollow (ChrPorter.AsylumHollow.Rig) without a
    /// pack: every file under OUTDIR/gamedata/..., the build report (report.txt) and the clip role table (roles.md).</summary>
    public static int Ds1RigBuild(string[] args)
    {
        string outDir = args.Length > 1 ? args[1] : throw new ArgumentException("usage: ds1rig-build OUTDIR");
        var o = Build.Chr.ChrPorter.AsylumHollow;
        var r = Build.Chr.Ds1RigChr.Build(Program.DefaultDsrRoot, ExtractDs2.DefaultOut, o, o.Rig!);
        foreach (var (path, bytes) in r.Files)
        {
            string p = Path.Combine(outDir, "gamedata", path.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(p)!);
            File.WriteAllBytes(p, bytes);
            Console.WriteLine($"  {path} ({bytes.Length:N0} bytes)");
        }
        File.WriteAllLines(Path.Combine(outDir, "report.txt"), r.Report);
        var rows = new List<string>
        {
            "| DS2 slot (c1030 NSA) | DS2 TAE id(s) | DS2 s | DS2 root end | DS1 clip | DS1 s | DS1 root end | role | status | DS1 TAE events |",
            "|---|---|---|---|---|---|---|---|---|---|",
        };
        rows.AddRange(Build.Chr.Ds1RigAnims.TableRows(r.Anims));
        File.WriteAllLines(Path.Combine(outDir, "roles.md"), rows);
        File.WriteAllLines(Path.Combine(outDir, "steps.txt"), r.Anims.Clips.OrderBy(c => c.Name, StringComparer.Ordinal).Select(c => $"{c.Name} <- {(c.Ds1Id == -1 ? "bind" : Build.Chr.Ds1ChrSource.ClipName(c.Ds1Id))}: {c.Steps}"));
        // fix pass: every event track each slot rewrote, DS2's events → ours (rules C11/C12)
        File.WriteAllLines(Path.Combine(outDir, "tracks.txt"), r.Anims.Clips.OrderBy(c => c.Name, StringComparer.Ordinal).SelectMany(c =>
            new[] { $"{c.Name} <- {(c.Ds1Id == -1 ? "bind" : Build.Chr.Ds1ChrSource.ClipName(c.Ds1Id))} (DS1 cancel {F(c.Cancel, "0.###")}, death {F(c.DeathState, "0.###")}, no-gravity {string.Join(" ", c.NoGravity.Select(w => $"{F(w.S, "0.###")}-{F(w.E, "0.###")}"))}{(c.NoAttack ? ", no attack" : "")})" }
            .Concat(c.TrackLog.Order(StringComparer.Ordinal).Select(t => "    " + t))));
        r.Anims.Rig.Save(Path.Combine(outDir, "skeleton.json"));
        foreach (var l in r.Report) Console.WriteLine(l);
        return 0;
    }

    /// <summary>
    /// <c>ds1rig-check OUTDIR</c>: validation of a ds1rig-build output.
    /// <list type="number">
    /// <item>anibnd: rig bone count / names = skeleton.json, channel map = bone c+1, every NSA decodes with 54 channels,
    /// every anim node's SourceAnim duration and trajectory end equal its NSA, TimeAct ids;</item>
    /// <item>FLVER (.flv in the bnd): loads with SoulsFormats, nodes 0..53 = rig bones 1..54 by name and parent, mesh palettes
    /// only on rig bones, flvpwv node count;</item>
    /// <item>ragdoll: animation skeleton = rig minus CharacterWorldSpaceTM, mapper indices in range; every constraint's two
    /// entities set and among its ragdoll instance's / physics system's bodies, the instance's ragdoll constraints with their
    /// 3 motors, cone limits at DS2's runtime offset 56, DS2 npData/dispatchType (session 8: the s8-6 crash);</item>
    /// <item>per clip: the decoded output NSA vs the DS1 source bridged at full precision (no quantisation): largest L/R
    /// foot world-position difference (root motion applied) over all frames; locomotion loops against the source started
    /// at its left touchdown, and that phase shift checked independently (ball paths = the original cycle re-based);</item>
    /// <item>event tracks as built (fix pass, session 8), read back from the NMB: every sync track partitions [0,1]; in
    /// every blend with a locomotion loop the children have equal sync counts and sync event k is the same foot's
    /// touchdown (measured on the NSA); every foot-lock window keeps the ball joint within the lock tolerance; no-attack
    /// slots carry no attack-family event and return to base at once; DamageDuration / return to base / DieControl follow
    /// the DS1 TAE flags;</item>
    /// <item>TAE: SoulsFormats reads the edited files; lengths = DS1 frames at 30 fps.</item>
    /// </list>
    /// </summary>
    public static int Ds1RigCheck(string[] args)
    {
        string dir = args[1];
        string gd = Path.Combine(dir, "gamedata");
        var skel = MorphemeSkeleton.Load(Path.Combine(dir, "skeleton.json"));
        int fails = 0;
        void Check(bool ok, string what) { Console.WriteLine($"  [{(ok ? "ok" : "FAIL")}] {what}"); if (!ok) fails++; }
        // ---- 1. anibnd
        string anibnd = Directory.GetFiles(Path.Combine(gd, "morpheme4", "chr"), "*.anibnd.dcx").Single();
        var files = MorphemeTools.LoadFiles(anibnd);
        var nmbBytes = files.First(f => f.Name.EndsWith(".nmb")).Bytes;
        var nmb = NmbFile.Read(nmbBytes);
        var rig = NmbRig.Read(nmb.Bundles[nmb.IndexOf(1)].Data);
        var map = NmbChannelMap.Read(nmb.Bundles[nmb.IndexOf(2)].Data);
        Console.WriteLine($"{Path.GetFileName(anibnd)}: {files.Count} files, NMB {nmbBytes.Length} bytes, {nmb.Bundles.Count} bundles");
        Check(rig.Names.SequenceEqual(skel.Names) && rig.Parents.SequenceEqual(skel.Parents), $"rig = DS1 rig ({rig.Names.Count} bones, trajectory {rig.Traj} {rig.Names[rig.Traj]}, root {rig.Root} {rig.Names[rig.Root]})");
        Check(map.AnimToRig.Count == rig.Names.Count - 1 && map.AnimToRig.Select((v, c) => v == c + 1).All(x => x), $"channel map: {map.AnimToRig.Count} channels, channel c = rig bone c+1");
        var net = new NmbNetwork(nmb.Bundles[nmb.IndexOf(10)].Data);
        Check(net.U32(0x118) == rig.Names.Count, $"network header bone count {net.U32(0x118)}");
        Check(nmb.Rebuild().AsSpan().SequenceEqual(nmbBytes), "NMB bundles re-emit byte-identically");
        var fn = NmbFileNames.Read(nmb.Bundles[nmb.IndexOf(13)].Data).Anims;
        var clips = new Dictionary<string, NsaAnim>();
        int decoded = 0;
        foreach (var (name, b) in files.Where(f => f.Name.EndsWith(".nsa")))
        {
            try { var a = NsaCodec.Decode(NsaFile.Parse(b)); if (a.ChannelCount == rig.Names.Count - 1) decoded++; clips[name] = a; }
            catch (Exception e) { Console.WriteLine($"    {name}: {e.Message}"); }
        }
        Check(decoded == clips.Count && clips.Count == files.Count - 1, $"every NSA decodes with {rig.Names.Count - 1} channels: {decoded}/{files.Count - 1}");
        int nodes = 0, durOk = 0, trajOk = 0;
        foreach (var node in net.Nodes().Where(x => x.Type == 104))
        {
            var sa = NmbNetwork.Find(node, 21); if (sa == null) continue;
            int ci = net.ClipIndex(sa);
            string nm = fn[ci];
            var a = clips.FirstOrDefault(kv => kv.Key.Equals(nm, StringComparison.OrdinalIgnoreCase) || Path.GetFileNameWithoutExtension(kv.Key) == nm).Value;
            if (a == null) continue;
            nodes++;
            double d = (a.Frames - 1) / a.Fps;
            if (Math.Abs(net.ClipDuration(sa) - d) < 1e-4) durOk++;
            var e = a.RootPos[^1];
            if (Math.Abs(net.F32(sa.Offset + 0x40) - e.X) < 1e-4 && Math.Abs(net.F32(sa.Offset + 0x44) - e.Y) < 1e-4 && Math.Abs(net.F32(sa.Offset + 0x48) - e.Z) < 1e-4) trajOk++;
        }
        Check(durOk == nodes, $"SourceAnim durations = NSA durations on {durOk}/{nodes} anim nodes");
        Check(trajOk == nodes, $"SourceAnim trajectory ends = NSA trajectory ends on {trajOk}/{nodes} anim nodes");
        // ---- 2. FLVER
        string bndPath = Directory.GetFiles(Path.Combine(gd, "model", "chr"), "*.bnd").Single();
        var bnd = BND4.Read(bndPath);
        var flv = FLVER2.Read(bnd.Files.First(f => f.Name.EndsWith(".flv") && !f.Name.EndsWith("_s.flv")).Bytes);
        var rigBones = skel.Names.Skip(1).ToList();
        bool namesOk = flv.Nodes.Take(rigBones.Count).Select(x => x.Name).SequenceEqual(rigBones);
        bool parentsOk = Enumerable.Range(0, rigBones.Count).All(i => flv.Nodes[i].ParentIndex == skel.Parents[i + 1] - 1);
        Check(namesOk && parentsOk, $"FLVER {flv.Nodes.Count} nodes: nodes 0..{rigBones.Count - 1} = rig bones 1..{rigBones.Count} (names {(namesOk ? "equal" : "DIFFER")}, parents {(parentsOk ? "equal" : "DIFFER")})");
        Check(flv.Meshes.All(m => m.BoneIndices.All(b => b >= 0 && b < rigBones.Count)), $"{flv.Meshes.Count} meshes skinned only to rig bones ({flv.Meshes.Sum(m => m.Vertices.Count)} vertices)");
        var w = ChrCompare.World(flv);
        var rp = MorphemePose.From(skel).BindWorld();
        double maxd = 0; string worst = "";
        for (int i = 0; i < rigBones.Count; i++)
        {
            var r3 = rp[i + 1];
            double dd = System.Numerics.Vector3.Distance(w[i].Translation, new System.Numerics.Vector3((float)r3.X, (float)r3.Z, (float)r3.Y));
            if (dd > maxd && !rigBones[i].EndsWith("Nub")) { maxd = dd; worst = rigBones[i]; }
        }
        Check(maxd < 0.005, $"FLVER bind vs rig bind (Havok reference pose) max {maxd * 1000:0.00} mm ({worst}; nubs excluded)");
        var pwv = bnd.Files.First(f => f.Name.EndsWith(".flvpwv")).Bytes;
        Check(BitConverter.ToUInt16(pwv, 6) == flv.Nodes.Count && pwv.Length == 20 + 148 * flv.Nodes.Count, $"flvpwv: {BitConverter.ToUInt16(pwv, 6)} records for {flv.Nodes.Count} nodes");
        // ---- 3. ragdoll
        var hk = new Formats.Havok.HkPackfile(bnd.Files.First(f => f.Name.EndsWith("_Ragdoll.hkx")).Bytes);
        var sk = hk.Objects.Where(x => x.Class == "hkaSkeleton").Select(x => hk.ReadObject(x.Offset)).ToList();
        var anim = sk.First(s => ((System.Collections.IEnumerable)s["bones"]!).Cast<Formats.Havok.HkPObj>().Any(b => b["name"] as string == "Pelvis"));
        var an = anim.List("bones").Cast<Formats.Havok.HkPObj>().Select(b => b["name"] as string).ToList();
        Check(an.SequenceEqual(rigBones), $"ragdoll animation skeleton '{anim["name"]}' = rig minus CharacterWorldSpaceTM ({an.Count} bones)");
        int bad = 0, total = 0;
        foreach (var mp in hk.Objects.Where(x => x.Class == "hkaSkeletonMapper").Select(x => hk.ReadObject(x.Offset)))
        {
            var d = mp.Get("mapping");
            int na = ((System.Collections.IList)((Formats.Havok.HkPObj)d["skeletonA"]!)["bones"]!).Count, nbb = ((System.Collections.IList)((Formats.Havok.HkPObj)d["skeletonB"]!)["bones"]!).Count;
            foreach (var s in d.List("simpleMappings").Cast<Formats.Havok.HkPObj>()) { total++; if ((short)s["boneA"]! >= na || (short)s["boneB"]! >= nbb) bad++; }
        }
        Check(bad == 0, $"skeleton mappers: {total} simple mappings, all indices in range");
        // constraints (session 8, crash s8-6: the converter wrote every C-array pointer null, so all 36 constraints had
        // entities [null, null] and DS2's hkaRagdollInstance::clone crashed in the hkpConstraintInstance constructor)
        var hkObjs = hk.Objects.Select(x => hk.ReadObject(x.Offset)).ToList();
        bool Linked(HashSet<object?> bodies, Formats.Havok.HkPObj c) => c["entities"] is System.Collections.IList en && en.Count == 2
            && en[0] is Formats.Havok.HkPObj ea && en[1] is Formats.Havok.HkPObj eb && !ReferenceEquals(ea, eb) && bodies.Contains(ea) && bodies.Contains(eb);
        var ri = hkObjs.First(x => x.Class == "hkaRagdollInstance");
        var riBodies = new HashSet<object?>(ri.List("rigidBodies"), ReferenceEqualityComparer.Instance);
        var riCons = ri.List("constraints").Cast<Formats.Havok.HkPObj>().ToList();
        Check(riCons.Count > 0 && riCons.All(c => Linked(riBodies, c)), $"ragdoll instance: {riCons.Count(c => Linked(riBodies, c))}/{riCons.Count} constraints with both entities set, distinct and among its {riBodies.Count} rigid bodies");
        int sysCons = 0, sysOk = 0;
        foreach (var ps in hkObjs.Where(x => x.Class == "hkpPhysicsSystem"))
        {
            var set = new HashSet<object?>(ps.List("rigidBodies"), ReferenceEqualityComparer.Instance);
            foreach (var c in ps.List("constraints").Cast<Formats.Havok.HkPObj>()) { sysCons++; if (Linked(set, c)) sysOk++; }
        }
        Check(sysOk == sysCons, $"physics systems: {sysOk}/{sysCons} constraints with both entities set, distinct and among the system's rigid bodies");
        var riRag = riCons.Select(c => c["data"]).OfType<Formats.Havok.HkPObj>().Where(d => d.Class == "hkpRagdollConstraintData").ToList();
        int motored = riRag.Count(d => d.Get("atoms").Get("ragdollMotors")["motors"] is System.Collections.IList m && m.Count == 3 && m.Cast<object?>().All(x => x is Formats.Havok.HkPObj));
        Check(motored == riRag.Count, $"ragdoll instance: {motored}/{riRag.Count} ragdoll constraints with 3 motors (DS2 and DS1 alike)");
        var allRag = hkObjs.Where(x => x.Class == "hkpRagdollConstraintData").ToList();
        int cone56 = allRag.Count(d => System.Convert.ToInt64(d.Get("atoms").Get("coneLimit")["memOffsetToAngleOffset"] ?? 0L) == 56);
        Check(cone56 == allRag.Count, $"ragdoll constraint data: cone limit memOffsetToAngleOffset 56 (DS2's Havok 2014 runtime) on {cone56}/{allRag.Count}");
        var rbs = hkObjs.Where(x => x.Class == "hkpRigidBody").ToList();
        int npOk = rbs.Count(b => (System.Convert.ToInt64(b["npData"] ?? 0L) & 0xFFFFFFFFL) == 0xFFFFFFFFL);
        var shapes = hkObjs.Where(x => x["dispatchType"] is { } v && v is not string).ToList();
        int dispOk = shapes.Count(x => System.Convert.ToInt64(x["dispatchType"]) == 4);
        Check(npOk == rbs.Count && dispOk == shapes.Count, $"DS2 physics conventions: npData 0xFFFFFFFF on {npOk}/{rbs.Count} bodies, dispatchType 4 on {dispOk}/{shapes.Count} shapes");
        // ---- 4. foot positions vs the DS1 source (locomotion loops: vs the source started at its left touchdown)
        var ds1 = Build.Chr.Ds1ChrSource.Load(Program.DefaultDsrRoot, "c2500");
        var pose = MorphemePose.From(skel);
        int lf = pose.Index("L_Foot"), rf = pose.Index("R_Foot");
        int lb = pose.Index(Build.Chr.Ds1RigAnims.LockJointL), rb = pose.Index(Build.Chr.Ds1RigAnims.LockJointR);
        var roleOf = Build.Chr.Ds1RigAnims.HollowUnarmed;
        double worstPos = 0, worstShift = 0; string worstClip = "";
        int compared = 0, loops = 0;
        var shiftSeen = new HashSet<int>();
        var cmpSeen = new HashSet<(int, bool)>();
        var srcOf = new Dictionary<string, NsaAnim>();   // full-precision DS1 source of each slot, as the build saw it
        foreach (var (name, a) in clips.OrderBy(k => k.Key, StringComparer.Ordinal))
        {
            var role = Build.Chr.Ds1RigAnims.RoleFor(roleOf, name);
            int id = role?.Ds1.FirstOrDefault(x => x == -1 || ds1.Has(x), int.MinValue) ?? int.MinValue;
            if (id < 0) continue;
            var orig = ds1.Bridge(id).Anim;
            var src = orig;
            if (role!.Loop)
            {
                int k = Build.Chr.Ds1RigAnims.CycleStart(orig, pose);
                src = Build.Chr.Ds1RigAnims.PhaseShift(orig, k);
                // independent check of the phase shift: the shifted clip's ball paths = the original's cyclic path from frame k,
                // re-based on the original's trajectory transform at k
                if (shiftSeen.Add(id))
                {
                    loops++;
                    var tk = orig.RootPos[k]; var qk = MorphemeMath.Conj(orig.RootRot[k]);
                    foreach (int j in new[] { lb, rb })
                    {
                        var po = Build.Chr.Ds1RigAnims.JointPath(orig, pose, j, true);
                        for (int f = 0; f < src.Frames; f++)
                        {
                            var want = MorphemeMath.Rotate(qk, new V3(po[k + f].X - tk.X, po[k + f].Y - tk.Y, po[k + f].Z - tk.Z));
                            worstShift = Math.Max(worstShift, MorphemePose.Dist(want, pose.World(src, f, true).Pos[j]));
                        }
                    }
                }
            }
            srcOf[name] = src;
            if (!cmpSeen.Add((id, role.Loop))) continue;
            if (src.Frames != a.Frames) { Console.WriteLine($"    {name}: frame count {a.Frames} vs DS1 {src.Frames}"); fails++; continue; }
            double dp = 0;
            for (int f = 0; f < a.Frames; f++)
            {
                var wo = pose.World(a, f, true); var ws = pose.World(src, f, true);
                dp = Math.Max(dp, Math.Max(MorphemePose.Dist(wo.Pos[lf], ws.Pos[lf]), MorphemePose.Dist(wo.Pos[rf], ws.Pos[rf])));
            }
            compared++;
            if (dp > worstPos) { worstPos = dp; worstClip = Build.Chr.Ds1ChrSource.ClipName(id) + (role.Loop ? " (loop)" : ""); }
            if (args.Contains("-v")) Console.WriteLine($"    {Build.Chr.Ds1ChrSource.ClipName(id)}{(role.Loop ? " loop" : "")} ({name[..11]}): feet vs DS1 max {dp * 1000:0.00} mm");
        }
        Check(worstPos < 0.005, $"foot positions vs DS1 source on {compared} DS1 clips: max {worstPos * 1000:0.00} mm ({worstClip})");
        Check(worstShift < 1e-6, $"locomotion loops started at the left touchdown: {loops} DS1 clips, ball paths = the original cycle re-based, max {worstShift * 1000:0.000000} mm");

        // ---- 5. event tracks as built (fix pass): read back from the NMB, per anim node
        var trackOf = new Dictionary<uint, NmbEventTrack>();
        foreach (var b in nmb.Bundles.Where(b => b.Type is 3 or 4 or 5)) trackOf[b.AssetId] = NmbEventTrack.Read(b.Data, b.Type);
        var nodeClip = new Dictionary<int, string>();
        var nodeTracks = new Dictionary<int, List<(Build.Chr.Ds1RigAnims.TrackKind Kind, NmbEventTrack T, uint Id)>>();
        foreach (var node in net.Nodes().Where(x => x.Type == 104))
        {
            var sa = NmbNetwork.Find(node, 21); var et = NmbNetwork.Find(node, 23);
            if (sa == null) continue;
            nodeClip[node.Index] = fn[net.ClipIndex(sa)];
            var l = nodeTracks[node.Index] = [];
            if (et == null) continue;
            int si = net.SyncTrackIndex(sa), disc = 0;
            foreach (var (g, tid, _) in net.Tracks(et))
            {
                bool isSync = g == 0 && disc++ == si;
                if (trackOf.TryGetValue(tid, out var t)) l.Add((Build.Chr.Ds1RigAnims.KindOf(t, isSync), t, tid));
            }
        }
        NsaAnim ClipFor(string nm) => clips.First(kv => kv.Key.Equals(nm, StringComparison.OrdinalIgnoreCase) || Path.GetFileNameWithoutExtension(kv.Key) == nm).Value;
        Build.Chr.Ds1RigAnims.Role? RoleOfClip(string nm) => Build.Chr.Ds1RigAnims.RoleFor(roleOf, nm);

        // 5a. sync tracks partition [0,1] with no gap, no event shorter than 2 frames
        int syncTracks = 0, syncBad = 0; string syncWorst = "";
        foreach (var (ni, l) in nodeTracks)
            foreach (var (kind, t, _) in l.Where(x => x.Kind == Build.Chr.Ds1RigAnims.TrackKind.Sync))
            {
                syncTracks++;
                var a = ClipFor(nodeClip[ni]); double P = a.Frames - 1;
                var ev = t.Events.OrderBy(e => e.Start).ToList();
                bool ok = ev.Count > 0 && Math.Abs(ev[0].Start) < 1e-4 && Math.Abs(ev[^1].Start + ev[^1].Duration - 1) < 1e-4
                    && ev.Zip(ev.Skip(1)).All(p => Math.Abs(p.First.Start + p.First.Duration - p.Second.Start) < 1e-4)
                    && ev.All(e => e.Duration * P >= Math.Min(2, P) - 1e-3);
                if (!ok) { syncBad++; syncWorst = $"{nodeClip[ni][..11]} ({P} frame intervals) {string.Join(" ", ev.Select(e => $"{e.Start:0.###}+{e.Duration:0.###}"))}"; if (args.Contains("-v")) Console.WriteLine("    bad sync: " + syncWorst); }
            }
        Check(syncBad == 0, $"sync tracks: {syncTracks} node references, every one partitions [0,1] with no gap and no event under 2 frames (or the whole clip){(syncBad > 0 ? $" - {syncBad} bad, e.g. {syncWorst}" : "")}");

        // 5b. blends: anim children of every Blend2/BlendN (through PlaySpeed/pass-through/mirror/filter wrappers) that include
        // a locomotion loop have equal sync counts, and at each sync event the same foot touches down in every loop child
        List<int> Leaves(int i, int depth)
        {
            var n = net.GetNode(i);
            if (n.Type == 104) return nodeTracks.ContainsKey(i) ? [i] : [];
            if (depth > 3 || n.Type is not (125 or 134 or 135 or 105)) return [];
            return n.Children.SelectMany(c => Leaves(c, depth + 1)).ToList();
        }
        int blends = 0, blendBad = 0; var blendNotes = new List<string>();
        var footSeq = new Dictionary<string, string>();
        string FeetAtSync(int leaf)
        {
            string nm = nodeClip[leaf];
            if (footSeq.TryGetValue(nm, out var s)) return s;
            var a = ClipFor(nm); int P = a.Frames - 1;
            var syncT = nodeTracks[leaf].First(x => x.Kind == Build.Chr.Ds1RigAnims.TrackKind.Sync).T;
            var dl = Build.Chr.Ds1RigAnims.PlantRuns(Build.Chr.Ds1RigAnims.JointPath(a, pose, lb, true), P, true, a.Fps).Select(r => r.A).ToList();
            var dr = Build.Chr.Ds1RigAnims.PlantRuns(Build.Chr.Ds1RigAnims.JointPath(a, pose, rb, true), P, true, a.Fps).Select(r => r.A).ToList();
            // touchdowns measured on the output NSA itself, independent of the tracks
            s = string.Concat(syncT.Events.OrderBy(e => e.Start).Select(e => { int f = (int)Math.Round(e.Start * P); return dl.Contains(f) ? 'L' : dr.Contains(f) ? 'R' : '-'; }));
            return footSeq[nm] = s;
        }
        foreach (var node in net.Nodes().Where(x => x.Type is 107 or 108))
        {
            var leaves = node.Children.SelectMany(c => Leaves(c, 0)).Distinct().Where(x => nodeTracks[x].Any(t => t.Kind == Build.Chr.Ds1RigAnims.TrackKind.Sync)).ToList();
            if (leaves.Count < 2 || !leaves.Any(x => RoleOfClip(nodeClip[x])?.Loop == true)) continue;
            blends++;
            var counts = leaves.Select(x => nodeTracks[x].First(t => t.Kind == Build.Chr.Ds1RigAnims.TrackKind.Sync).T.Events.Count).Distinct().ToList();
            var seqs = leaves.Where(x => RoleOfClip(nodeClip[x])?.Loop == true).Select(FeetAtSync).Distinct().ToList();
            bool ok = counts.Count == 1 && seqs.Count == 1 && seqs[0].All(c => c != '-') && seqs[0].StartsWith('L');
            if (!ok) blendBad++;
            if (blendNotes.Count < 12) blendNotes.Add($"node {node.Index}: {leaves.Count} children, sync counts {string.Join("/", counts)}, loop feet {string.Join("/", seqs)}");
        }
        Check(blendBad == 0 && blends > 0, $"locomotion blends: {blends} Blend2/BlendN nodes with a loop child; all children have equal sync counts and every loop child's sync event k is the same foot's touchdown (measured on the NSA){(blendBad > 0 ? $" - {blendBad} bad" : "")}");
        if (args.Contains("-v")) foreach (var n in blendNotes) Console.WriteLine("    " + n);

        // 5c. foot-lock windows: the ball joint stays within the lock tolerance of its window-start position, in the output NSA
        double worstBall = 0, worstBallSrc = 0, worstAnkle = 0; string worstLock = "", worstAnkleAt = ""; int windows = 0;
        var lockSeen = new HashSet<(uint, string)>();
        foreach (var (ni, l) in nodeTracks)
            foreach (var (kind, t, tid) in l.Where(x => x.Kind is Build.Chr.Ds1RigAnims.TrackKind.LeftFoot or Build.Chr.Ds1RigAnims.TrackKind.RightFoot))
            {
                string nm = nodeClip[ni];
                if (!lockSeen.Add((tid, nm))) continue;
                var a = ClipFor(nm); int P = a.Frames - 1;
                bool cyc = RoleOfClip(nm)?.Loop == true;
                int ball = kind == Build.Chr.Ds1RigAnims.TrackKind.LeftFoot ? lb : rb, ankle = kind == Build.Chr.Ds1RigAnims.TrackKind.LeftFoot ? lf : rf;
                var pb = Build.Chr.Ds1RigAnims.JointPath(a, pose, ball, cyc); var pa = Build.Chr.Ds1RigAnims.JointPath(a, pose, ankle, cyc);
                V3[]? ps = srcOf.TryGetValue(nm, out var src) ? Build.Chr.Ds1RigAnims.JointPath(src, pose, ball, cyc) : null;
                foreach (var (s, d, _) in t.Events)
                {
                    if (d <= 0) continue;
                    if (RoleOfClip(nm)?.Ds1.FirstOrDefault() == -1) continue;   // additive bind-pose slots: static, both feet locked
                    windows++;
                    int fa = (int)Math.Round(s * P), fb = (int)Math.Round((s + d) * P);
                    if (!cyc) fb = Math.Min(fb, P);
                    double db = Build.Chr.Ds1RigAnims.WindowDrift(pb, fa, fb);
                    if (db > worstBall) { worstBall = db; worstLock = $"{nm[..11]} {kind} {s:0.###}+{d:0.###}"; }
                    if (ps != null) worstBallSrc = Math.Max(worstBallSrc, Build.Chr.Ds1RigAnims.WindowDrift(ps, fa, fb));
                    double dA = Build.Chr.Ds1RigAnims.WindowDrift(pa, fa, fb);
                    if (dA > worstAnkle) { worstAnkle = dA; worstAnkleAt = $"{nm[..11]} {kind} {s:0.###}+{d:0.###}"; }
                }
            }
        Check(worstBall <= Build.Chr.Ds1RigAnims.LockTolerance + 1e-4, $"foot-lock windows: {windows} windows; ball joint drift from the window start at most {worstBall * 1000:0.0} mm in the output NSA ({worstLock}), {worstBallSrc * 1000:0.0} mm in the full-precision DS1 source (tolerance {Build.Chr.Ds1RigAnims.LockTolerance * 1000:0} mm; ankle drift, the foot rolling or pivoting about the ball, up to {worstAnkle * 1000:0.0} mm: {worstAnkleAt})");

        // 5d. no-attack slots: no attack-family event left, return to base over the whole clip
        int naSlots = 0, naBad = 0; string naNote = "";
        foreach (var (ni, l) in nodeTracks)
        {
            var role = RoleOfClip(nodeClip[ni]);
            if (role?.NoAttack != true) continue;
            naSlots++;
            bool attackLeft = l.Any(x => x.T.Events.Any(e => e.Value >= 100 && e.Value < 200));
            bool rtbOk = l.Where(x => x.Kind == Build.Chr.Ds1RigAnims.TrackKind.ReturnToBase || x.T.Events.Any(e => e.Value == 80) && x.T.Events.All(e => e.Value == 80))
                .All(x => x.T.Events.Count == 1 && x.T.Events[0].Start == 0 && Math.Abs(x.T.Events[0].Duration - 1) < 1e-6);
            if (attackLeft || !rtbOk) { naBad++; naNote = nodeClip[ni][..11]; }
        }
        Check(naBad == 0, $"no-attack slots: {naSlots} node references, no event value 100-199 on any track, return-to-base (80) over the whole clip where the node has that track{(naBad > 0 ? $" - {naBad} bad, e.g. {naNote}" : "")}");

        // 5e. DS1 TAE gameplay flags → tracks: DamageDuration ends at DS1's AI cancel, return to base never before it,
        // DieControl starts at DS1's Death State / Throw Death Transition
        int tChecked = 0, tBad = 0; string tNote = "";
        foreach (var (ni, l) in nodeTracks)
        {
            string nm = nodeClip[ni];
            var role = RoleOfClip(nm);
            int id = role?.Ds1.FirstOrDefault(x => x == -1 || ds1.Has(x), int.MinValue) ?? int.MinValue;
            if (id < 0 || role!.NoAttack) continue;
            var tae = ds1.TaeAnim(id); var a = ClipFor(nm); double dur = (a.Frames - 1) / a.Fps;
            var j78 = Build.Chr.Ds1RigAnims.JumpTable(tae, 78); var j79 = Build.Chr.Ds1RigAnims.JumpTable(tae, 79); var j23 = Build.Chr.Ds1RigAnims.JumpTable(tae, 23);
            var cl = j78.Count > 0 ? j78 : j79.Count > 0 ? j79 : j23;
            double cancel = cl.Count > 0 ? Math.Clamp(cl[0].S / dur, 0, 1) : -1;
            var dj = Build.Chr.Ds1RigAnims.JumpTable(tae, 12).Concat(Build.Chr.Ds1RigAnims.JumpTable(tae, 69)).OrderBy(x => x.S).ToList();
            double death = dj.Count > 0 ? Math.Clamp(dj[0].S / dur, 0, 1) : -1;
            foreach (var (kind, t, tid) in l)
            {
                bool shared = nodeTracks.Any(kv => kv.Key != ni && nodeClip[kv.Key] != nm && kv.Value.Any(x => x.Id == tid));
                bool? ok = kind switch
                {
                    Build.Chr.Ds1RigAnims.TrackKind.Damage when cancel >= 0 => shared ? t.Events[0].Duration >= cancel - 1e-4 : Math.Abs(t.Events[0].Duration - cancel) < 1e-4,
                    Build.Chr.Ds1RigAnims.TrackKind.ReturnToBase when cancel >= 0 => t.Events.All(e => e.Start >= cancel - 1e-4),
                    Build.Chr.Ds1RigAnims.TrackKind.Die when death >= 0 => shared ? t.Events[0].Start >= death - 1e-4 : Math.Abs(t.Events[0].Start - death) < 1e-4,
                    _ => null,
                };
                if (ok == null) continue;
                tChecked++;
                if (ok == false) { tBad++; tNote = $"{nm[..11]} {kind} {string.Join(" ", t.Events.Select(e => $"{e.Start:0.###}+{e.Duration:0.###}"))} (DS1 cancel {cancel:0.###}, death {death:0.###})"; }
            }
        }
        Check(tBad == 0 && tChecked > 0, $"DS1 TAE flags → tracks: {tChecked} track references (DamageDuration end = DS1 AI Movement Cancel, return to base ≥ it, DieControl = DS1 Death State / Throw Death Transition; shared tracks: the merged window covers each slot's){(tBad > 0 ? $" - {tBad} bad, e.g. {tNote}" : "")}");
        // ---- 6. TAE
        foreach (var tf in Directory.GetFiles(Path.Combine(gd, "timeact", "chr"), "*.tae"))
        {
            try
            {
                var tae = TAE.Read(tf);
                Check(true, $"{Path.GetFileName(tf)}: SoulsFormats reads {tae.Animations.Count} animations, {tae.Animations.Sum(x => x.Events.Count)} events");
            }
            catch (Exception e) { Check(false, $"{Path.GetFileName(tf)}: {e.Message}"); }
        }
        // ---- 7. a built pack (--pack DIR): the 1:1 files are in it, EnemyParam 250000 points at them
        string packDir = args.SkipWhile(a => a != "--pack").Skip(1).FirstOrDefault() ?? "";
        if (packDir != "")
        {
            foreach (var f in Directory.GetFiles(gd, "*", SearchOption.AllDirectories))
            {
                string rel = Path.GetRelativePath(gd, f);
                string pf = Path.Combine(packDir, "gamedata", rel);
                Check(File.Exists(pf) && new FileInfo(pf).Length > 0, $"pack has gamedata/{rel.Replace('\\', '/')} ({(File.Exists(pf) ? new FileInfo(pf).Length : 0):N0} bytes)");
            }
            var reg = BND4.Read(Formats.Ds2Regulation.Decrypt(Path.Combine(packDir, "title", "enc_regulation.bnd.dcx")));
            var defs = Directory.GetFiles(Path.Combine(Formats.ParamStore.SmithboxParams, "DS2S", "Defs"), "*.xml").Select(p => PARAMDEF.XmlDeserialize(p)).ToList();
            var ep = PARAM.Read(reg.Files.First(f => Path.GetFileNameWithoutExtension(f.Name) == "EnemyParam").Bytes);
            ep.ApplyParamdefCarefully(defs);
            foreach (int id in new[] { 250000, 250010, 250040 })
            {
                var row = ep[id];
                Console.WriteLine($"    EnemyParam {id}: modelId {row?["modelId"].Value} animId {row?["animId"].Value}");
            }
            var r1 = ep[250000];
            Check(r1 != null && Convert.ToInt32(r1["modelId"].Value) == 2501 && Convert.ToInt32(r1["animId"].Value) == 250100, "pack EnemyParam 250000 (unarmed Asylum Hollow) = model 2501, animId 250100");
            var r2 = ep[250010];
            Check(r2 != null && Convert.ToInt32(r2["modelId"].Value) == 2500 && Convert.ToInt32(r2["animId"].Value) == 103010, "pack EnemyParam 250010 (sword Hollow) still on the interim port (model 2500, animId 103010)");
        }
        Console.WriteLine(fails == 0 ? "ALL CHECKS PASSED" : $"{fails} CHECK(S) FAILED");
        return fails == 0 ? 0 : 2;
    }

    /// <summary><c>steps-calib ANIBND</c>: our foot-plant detector (Ds1RigAnims.Planted) run on a DS2 anibnd's own clips
    /// and compared with DS2's authored LeftSteps/RightSteps windows (intersection over union of the window coverage), for
    /// a few speed/height thresholds: calibration evidence for the DS1 → DS2 foot-window rule.</summary>
    public static int StepsCalib(string[] args)
    {
        var files = MorphemeTools.LoadFiles(args[1]);
        var nmb = NmbFile.Read(files.First(f => f.Name.EndsWith(".nmb")).Bytes);
        var rig = NmbRig.Read(nmb.Bundles[nmb.IndexOf(1)].Data);
        var map = NmbChannelMap.Read(nmb.Bundles[nmb.IndexOf(2)].Data);
        var pose = MorphemePose.From(rig, map);
        int lf = pose.Index("L_Foot"), rf = pose.Index("R_Foot");
        var net = new NmbNetwork(nmb.Bundles[nmb.IndexOf(10)].Data);
        var fn = NmbFileNames.Read(nmb.Bundles[nmb.IndexOf(13)].Data).Anims;
        var tracks = new Dictionary<uint, NmbEventTrack>();
        foreach (var b in nmb.Bundles.Where(b => b.Type is 3 or 4 or 5)) tracks[b.AssetId] = NmbEventTrack.Read(b.Data, b.Type);
        var authored = new Dictionary<int, (List<(float, float, int)> L, List<(float, float, int)> R)>();
        foreach (var node in net.Nodes().Where(x => x.Type == 104))
        {
            var sa = NmbNetwork.Find(node, 21); var et = NmbNetwork.Find(node, 23);
            if (sa == null || et == null) continue;
            int ci = net.ClipIndex(sa);
            if (authored.ContainsKey(ci)) continue;
            List<(float, float, int)>? L = null, R = null;
            foreach (var (_, tid, _) in net.Tracks(et))
                if (tracks.TryGetValue(tid, out var t)) { if (t.Name == "LeftSteps") L = t.Events; else if (t.Name == "RightSteps") R = t.Events; }
            if (L != null && R != null) authored[ci] = (L, R);
        }
        double Cover(List<(float S, float D, int V)> ev, double x) => ev.Any(e => x >= e.S - 1e-6 && x <= e.S + e.D + 1e-6) ? 1 : 0;
        var clipsOf = new Dictionary<int, NsaAnim>();
        foreach (var ci in authored.Keys)
        {
            var a = NsaCodec.Decode(NsaFile.Parse(files.First(f => f.Name.Equals(fn[ci], StringComparison.OrdinalIgnoreCase) || Path.GetFileNameWithoutExtension(f.Name) == fn[ci]).Bytes));
            if (a.Frames >= 3) clipsOf[ci] = a;
        }
        Console.WriteLine("(1) the session-8 step-2 detector (speed + height only):");
        foreach (var (spd, hgt) in new[] { (0.2, 0.03), (0.35, 0.05), (0.5, 0.05), (0.5, 0.08), (0.8, 0.08) })
        {
            double inter = 0, uni = 0; int n = 0;
            foreach (var (ci, (L, R)) in authored)
            {
                if (!clipsOf.TryGetValue(ci, out var a)) continue;
                var pl = Build.Chr.Ds1RigAnims.Planted(a, pose, lf, spd, hgt); var pr = Build.Chr.Ds1RigAnims.Planted(a, pose, rf, spd, hgt);
                double last = a.Frames - 1;
                for (int f = 0; f < a.Frames; f++)
                {
                    double x = f / last;
                    bool dl = pl.Any(r => f >= r.A && f <= r.B), dr = pr.Any(r => f >= r.A && f <= r.B);
                    bool al = Cover(L, x) > 0, ar = Cover(R, x) > 0;
                    inter += (dl && al ? 1 : 0) + (dr && ar ? 1 : 0); uni += (dl || al ? 1 : 0) + (dr || ar ? 1 : 0);
                }
                n++;
            }
            Console.WriteLine($"  speed < {spd} m/s, height < min + {hgt} m: {n} clips with authored windows, coverage IoU {inter / Math.Max(1, uni):0.000}");
        }

        // (2) fix pass: how still DS2 keeps each candidate lock joint inside its own authored windows (drift from the joint's
        // position at the window start, trajectory applied; a cyclic clip's window may run past its end into the next cycle)
        bool Cyclic(NsaAnim a)
        {
            int P = a.Frames - 1;
            for (int c = 2; c < a.ChannelCount; c++) if (MorphemeMath.AngleDeg(a.Rot[c][0], a.Rot[c][P]) > 2.0) return false;
            return true;
        }
        static string Dist(List<double> v) { if (v.Count == 0) return "-"; var s = v.Order().ToList(); double Q(double q) => s[Math.Min(s.Count - 1, (int)(q * s.Count))] * 1000; return $"median {Q(0.5):0.0} mm, p75 {Q(0.75):0.0}, p90 {Q(0.9):0.0}, max {s[^1] * 1000:0.0} ({v.Count} windows)"; }
        Console.WriteLine("(2) drift of each chain joint inside DS2's authored LeftSteps/RightSteps windows (LOCK_FOOT_CHAIN: thigh, calf, ankle, ball, toe):");
        foreach (var (jl, jr) in new[] { ("L_Foot", "R_Foot"), ("L_Toe0", "R_Toe0"), ("L_Toe0Nub", "R_Toe0Nub") })
        {
            int il = pose.Index(jl), ir = pose.Index(jr);
            if (il < 0 || ir < 0) continue;
            var drift = new List<double>();
            var perClip = new List<string>();
            foreach (var (ci, (L, R)) in authored)
            {
                if (!clipsOf.TryGetValue(ci, out var a)) continue;
                bool cyc = Cyclic(a); int P = a.Frames - 1;
                double worst = 0;
                foreach (var (ev, j) in new[] { (L, il), (R, ir) })
                {
                    var path = Build.Chr.Ds1RigAnims.JointPath(a, pose, j, cyc);
                    foreach (var (s, d, _) in ev)
                    {
                        if (d <= 0) continue;
                        int fa = (int)Math.Round(s * P), fb = (int)Math.Round((s + d) * P);
                        if (!cyc) fb = Math.Min(fb, P);
                        double dr = Build.Chr.Ds1RigAnims.WindowDrift(path, fa, fb);
                        drift.Add(dr); worst = Math.Max(worst, dr);
                    }
                }
                perClip.Add($"{fn[ci][..Math.Min(30, fn[ci].Length)]}{(cyc ? " (cyclic)" : "")} {worst * 1000:0.0}");
            }
            Console.WriteLine($"  {jl}/{jr}: {Dist(drift)}");
            if (args.Contains("-v")) Console.WriteLine("     worst per clip (mm): " + string.Join("; ", perClip));
        }

        // (3) fix pass: the windows our rule builds (Ds1RigAnims.LockWindows) on the same clips, per lock joint and tolerance
        Console.WriteLine("(3) Ds1RigAnims.LockWindows (touchdown = speed < 0.35 m/s and within 5 cm of the lowest point; window = while within tol of the touchdown position):");
        foreach (var (jl, jr) in new[] { ("L_Toe0", "R_Toe0"), ("L_Foot", "R_Foot") })
            foreach (double tol in new[] { 0.01, 0.015, 0.02, 0.03 })
            {
                int il = pose.Index(jl), ir = pose.Index(jr);
                double inter = 0, uni = 0; var drift = new List<double>(); int n = 0;
                foreach (var (ci, (L, R)) in authored)
                {
                    if (!clipsOf.TryGetValue(ci, out var a)) continue;
                    bool cyc = Cyclic(a); int P = a.Frames - 1; n++;
                    foreach (var (ev, j) in new[] { (L, il), (R, ir) })
                    {
                        var path = Build.Chr.Ds1RigAnims.JointPath(a, pose, j, cyc);
                        var w = Build.Chr.Ds1RigAnims.LockWindows(path, P, cyc, a.Fps, tol: tol);
                        foreach (var (s, e) in w) drift.Add(Build.Chr.Ds1RigAnims.WindowDrift(path, s, e));
                        int frames = cyc ? P : P + 1;
                        for (int f = 0; f < frames; f++)
                        {
                            bool dw = w.Any(x => (f >= x.A && f <= x.B) || (cyc && f + P >= x.A && f + P <= x.B));
                            double xf = (double)f / P;
                            bool aw = ev.Any(e => e.Item2 > 0 && ((xf >= e.Item1 - 1e-6 && xf <= e.Item1 + e.Item2 + 1e-6) || (cyc && xf + 1 >= e.Item1 - 1e-6 && xf + 1 <= e.Item1 + e.Item2 + 1e-6)));
                            inter += dw && aw ? 1 : 0; uni += dw || aw ? 1 : 0;
                        }
                    }
                }
                Console.WriteLine($"  {jl}/{jr} tol {tol * 1000:0} mm: {n} clips, coverage IoU {inter / Math.Max(1, uni):0.000}; drift in our windows {Dist(drift)}");
            }
        return 0;
    }

    /// <summary>
    /// <c>pose-view MODEL.bnd ANIBND CLIP OUT.png [--frames 0,10,20] [--side] [--size N]</c>: the model skinned by a clip,
    /// bound the way DS2 binds it (FLVER node ← Morpheme rig bone of the same name; rig pose mapped to FLVER space by the
    /// reflection (x, y, z) → (x, z, y); linear blend skinning with the FLVER bind), rendered like flver-view, one tile per
    /// frame (no root motion). Offline check for "stretched / T-posed" before the game.
    /// </summary>
    public static int PoseView(string[] args)
    {
        var pos = args.Skip(1).Where((a, i) => !a.StartsWith("--") && (i == 0 || !args[i].StartsWith("--frames") && !args[i].StartsWith("--size"))).ToList();
        string modelPath = args[1], anibnd = args[2], clipName = args[3], outPng = args[4];
        bool side = args.Contains("--side");
        int size = args.SkipWhile(a => a != "--size").Skip(1).Select(int.Parse).FirstOrDefault(320);
        byte[] mb = File.ReadAllBytes(modelPath);
        if (DCX.Is(mb)) mb = DCX.Decompress(mb);
        var flv = FLVER2.Read(BND4.Read(mb).Files.First(f => f.Name.EndsWith(".flv") && !f.Name.EndsWith("_s.flv")).Bytes);
        var files = MorphemeTools.LoadFiles(anibnd);
        var nmb = NmbFile.Read(files.First(f => f.Name.EndsWith(".nmb")).Bytes);
        var rig = NmbRig.Read(nmb.Bundles[nmb.IndexOf(1)].Data);
        var map = NmbChannelMap.Read(nmb.Bundles[nmb.IndexOf(2)].Data);
        var pose = MorphemePose.From(rig, map);
        var clip = NsaCodec.Decode(NsaFile.Parse(files.First(f => f.Name.Contains(clipName, StringComparison.OrdinalIgnoreCase) && f.Name.EndsWith(".nsa")).Bytes));
        var frames = args.SkipWhile(a => a != "--frames").Skip(1).FirstOrDefault() is { } fs ? fs.Split(',').Select(int.Parse).ToList() : [0, clip.Frames / 4, clip.Frames / 2, 3 * clip.Frames / 4, clip.Frames - 1];
        var bind = ChrCompare.World(flv);
        var inv = bind.Select(m => Matrix4x4.Invert(m, out var i) ? i : Matrix4x4.Identity).ToArray();
        var rigIndex = flv.Nodes.Select(n => rig.Names.IndexOf(n.Name)).ToArray();
        int bound = rigIndex.Count(i => i >= 0);
        var sheet = new Textures.Image(size * frames.Count, size);
        for (int i = 0; i < sheet.Pixels.Length; i++) sheet.Pixels[i] = new Textures.Rgba(30, 30, 40, 255);
        var depth = new float[sheet.Pixels.Length];
        Array.Fill(depth, float.MinValue);
        float scale = size / 2.2f;
        double maxStretch = 0;
        var ratios = new List<double>();
        for (int k = 0; k < frames.Count; k++)
        {
            int f = Math.Clamp(frames[k], 0, clip.Frames - 1);
            var (wp, wq) = pose.World(clip, f, false);
            var skin = new Matrix4x4[flv.Nodes.Count];
            for (int i = 0; i < flv.Nodes.Count; i++)
            {
                int r = rigIndex[i];
                if (r < 0) { skin[i] = Matrix4x4.Identity; continue; }
                var q = wq[r]; var p = wp[r];
                var qf = new System.Numerics.Quaternion((float)-q.X, (float)-q.Z, (float)-q.Y, (float)q.W); // S q S: (w, -x, -z, -y)
                var anim = Matrix4x4.CreateFromQuaternion(qf) * Matrix4x4.CreateTranslation((float)p.X, (float)p.Z, (float)p.Y);
                skin[i] = inv[i] * anim;
            }
            float ox = k * size;
            (float X, float Y, float Z) Proj(Vector3 v) => side ? (ox + size / 2f + v.Z * scale, size - 4 - v.Y * scale, v.X) : (ox + size / 2f - v.X * scale, size - 4 - v.Y * scale, -v.Z);
            foreach (var m in flv.Meshes)
            {
                var sv = m.Vertices.Select(v =>
                {
                    var acc = Vector3.Zero; var nrm = Vector3.Zero; float ws = 0;
                    for (int j = 0; j < 4; j++)
                    {
                        float wgt = v.BoneWeights[j];
                        if (wgt <= 0) continue;
                        int node = m.BoneIndices.Count > 0 ? m.BoneIndices[v.BoneIndices[j]] : v.BoneIndices[j];
                        acc += wgt * Vector3.Transform(v.Position, skin[node]);
                        nrm += wgt * Vector3.TransformNormal(v.Normal, skin[node]);
                        ws += wgt;
                    }
                    return ws > 0 ? (acc / ws, Vector3.Normalize(nrm)) : (v.Position, v.Normal);
                }).ToList();
                // edge stretch vs bind (rigid parts should keep their edge lengths)
                foreach (var fsx in m.FaceSets.Where(x => x.Flags == FLVER2.FaceSet.FSFlags.None).Take(1))
                {
                    var idx = fsx.Triangulate(m.Vertices.Count < ushort.MaxValue);
                    for (int i = 0; i + 2 < idx.Count; i += 3)
                    {
                        var (a, na) = sv[idx[i]]; var (b, nb) = sv[idx[i + 1]]; var (c, nc) = sv[idx[i + 2]];
                        float l0 = Vector3.Distance(m.Vertices[idx[i]].Position, m.Vertices[idx[i + 1]].Position), l1 = Vector3.Distance(a, b);
                        if (l0 > 0.01f) { ratios.Add(l1 / l0); maxStretch = Math.Max(maxStretch, l1 / l0); } // edges of 1 cm or more
                        var nn = Vector3.Normalize(na + nb + nc);
                        var light = Vector3.Normalize(side ? new Vector3(0.3f, 0.6f, 1) : new Vector3(-0.4f, 0.6f, -1));
                        float lt = Math.Clamp(0.25f + 0.75f * Math.Max(0, Vector3.Dot(nn, light)), 0, 1);
                        TriClip(sheet, depth, Proj(a), Proj(b), Proj(c), new Textures.Rgba((byte)(200 * lt), (byte)(190 * lt), (byte)(170 * lt), 255), ox, ox + size);
                    }
                }
            }
        }
        Textures.Png.Save(sheet, outPng);
        Console.WriteLine($"{outPng}: {frames.Count} frames of {clipName} ({clip.Frames} frames @ {F(clip.Fps)} fps), {bound}/{flv.Nodes.Count} FLVER nodes bound to rig bones by name, edge length vs bind (edges ≥ 1 cm): max {F(maxStretch, "0.00")}x, 99th percentile {F(ratios.Count > 0 ? ratios.Order().ElementAt((int)(ratios.Count * 0.99)) : 0, "0.00")}x");
        return 0;
    }

    static void TriClip(Textures.Image img, float[] depth, (float X, float Y, float Z) a, (float X, float Y, float Z) b, (float X, float Y, float Z) c, Textures.Rgba col, float x0, float x1)
    {
        int minX = (int)Math.Max(x0, Math.Floor(Math.Min(a.X, Math.Min(b.X, c.X)))), maxX = (int)Math.Min(x1 - 1, Math.Ceiling(Math.Max(a.X, Math.Max(b.X, c.X))));
        int minY = (int)Math.Max(0, Math.Floor(Math.Min(a.Y, Math.Min(b.Y, c.Y)))), maxY = (int)Math.Min(img.Height - 1, Math.Ceiling(Math.Max(a.Y, Math.Max(b.Y, c.Y))));
        float d = (b.Y - c.Y) * (a.X - c.X) + (c.X - b.X) * (a.Y - c.Y);
        if (Math.Abs(d) < 1e-6f) return;
        for (int y = minY; y <= maxY; y++)
            for (int x = minX; x <= maxX; x++)
            {
                float l1 = ((b.Y - c.Y) * (x - c.X) + (c.X - b.X) * (y - c.Y)) / d, l2 = ((c.Y - a.Y) * (x - c.X) + (a.X - c.X) * (y - c.Y)) / d, l3 = 1 - l1 - l2;
                if (l1 < 0 || l2 < 0 || l3 < 0) continue;
                float z = l1 * a.Z + l2 * b.Z + l3 * c.Z;
                int k = y * img.Width + x;
                if (z <= depth[k]) continue;
                depth[k] = z;
                img[x, y] = col;
            }
    }

    public static int ClipSurvey(string[] args)
    {
        string src = args[1];
        string filter = args.SkipWhile(a => a != "--filter").Skip(1).FirstOrDefault() ?? "";
        byte[] raw = File.ReadAllBytes(src);
        if (DCX.Is(raw)) raw = DCX.Decompress(raw);
        if (BND3.Is(raw))
        {
            var ds1 = Ds1ChrSource.FromAnibnd(BND3.Read(raw));
            foreach (int id in ds1.ClipIds)
            {
                string name = Ds1ChrSource.ClipName(id);
                if (filter != "" && !name.Contains(filter, StringComparison.OrdinalIgnoreCase)) continue;
                var res = ds1.Bridge(id);
                var pose = MorphemePose.From(res.Skeleton);
                var s = Stats(name, res.Anim, pose, "Master", "Pelvis", "Head", "L Foot", "R Foot");
                string tae = ds1.Tae?.Animations.FirstOrDefault(x => x.ID == id) is { } ta ? $" tae[{string.Join(",", ta.Events.Select(e => e.Type).Distinct().OrderBy(x => x))}]" : " (no TAE entry)";
                Console.WriteLine(Line(s) + tae);
            }
            return 0;
        }
        var files = BND4.Read(raw).Files;
        var nmbBytes = files.First(f => f.Name.EndsWith(".nmb", StringComparison.OrdinalIgnoreCase)).Bytes;
        var nmb = NmbFile.Read(nmbBytes);
        var rig = NmbRig.Read(nmb.Bundles[nmb.IndexOf(1)].Data);
        var map = NmbChannelMap.Read(nmb.Bundles[nmb.IndexOf(2)].Data);
        var p2 = MorphemePose.From(rig, map);
        string Pick(params string[] c) => c.First(x => rig.Names.Contains(x));
        string root = Pick("Root", "Master"), pel = Pick("Pelvis"), head = Pick("Head"), lf = Pick("L_Foot", "L Foot"), rf2 = Pick("R_Foot", "R Foot");
        foreach (var f in files.Where(f => f.Name.EndsWith(".nsa", StringComparison.OrdinalIgnoreCase)).OrderBy(f => f.Name, StringComparer.Ordinal))
        {
            string name = Path.GetFileName(f.Name.Replace('\\', '/'));
            if (filter != "" && !name.Contains(filter, StringComparison.OrdinalIgnoreCase)) continue;
            var a = NsaCodec.Decode(NsaFile.Parse(f.Bytes));
            Console.WriteLine(Line(Stats(name.Length > 34 ? name[..34] : name, a, p2, root, pel, head, lf, rf2)));
        }
        return 0;
    }
}

using System.Buffers.Binary;
using Lordran.Tools.Commands;
using Lordran.Tools.Formats;
using Lordran.Tools.Formats.Morpheme;
using SoulsFormats;
using static GearPort.Cells;

namespace GearPort.Movesets;

public static partial class Ds2MovesetPorter
{
    /// <summary>DS3 chr folder (c0000*.anibnd.dcx, c0000.chrbnd.dcx): --ds3-chr, else data\ds3\chr.</summary>
    public static string Ds3ChrDir() => Program.Paths.TryGetValue("ds3-chr", out var p) ? p : Path.Combine(Program.Paths["data"], "ds3", "chr");
    /// <summary>DS2 base data holding morpheme4\chr\c0001.anibnd.dcx and timeact\chr\c000100_*.tae (vanilla, or a pack's
    /// gamedata whose c0001 already carries other additive content): --ds2-data, else data\ds2.</summary>
    public static string Ds2DataDir() => Program.Paths.TryGetValue("ds2-data", out var p) ? p : Path.Combine(Program.Paths["data"], "ds2");

    public sealed class Verify
    {
        public List<string> Report = [];
        public List<string> Problems = [];
    }

    /// <summary>
    /// Offline checks (no game): (1) <see cref="VerifyAdditive"/> against the base files; (2) every new clip read back from
    /// the written anibnd decodes with the frame count, unit rotations and root-motion end of the encoder's own decode;
    /// (3) the chain WeaponParam → WAC → WAM → attackAnim → SM 1610 number → state → leaf (new clip, TimeAct = attackAnim)
    /// → c000100_pl animation (2200 window = DS3's event-1 window) resolves for every ported slot, in the files as written.
    /// </summary>
    public static Verify VerifyAll(Build b, string regPath)
    {
        var v = VerifyAdditive(b);
        void Bad(string s) => v.Problems.Add(s);
        var (nb, _, nn) = ReadAnibnd(b.Files["morpheme4/chr/c0001.anibnd.dcx"]);
        var nNmb = NmbFile.Read(nn.Bytes);
        var x = nNmb.Bundles[nNmb.IndexOf(10)].Data;
        var net = new NmbNetwork(x);
        var names = NmbFileNamesFull.Read(nNmb.Bundles[nNmb.IndexOf(13)].Data);
        var numbers = Numbers(x);
        var pl = Ds2TaeFile.Read(b.Files["timeact/chr/c000100_pl.tae"]);
        var ds2 = GameParams.LoadDs2(regPath, Program.Paths["smithbox"]);
        var (_, _, baseNmb) = ReadAnibnd(File.ReadAllBytes(AnibndPath));
        var bn = NmbFile.Read(baseNmb.Bytes);
        var numbersOfBase = Numbers(bn.Bundles[bn.IndexOf(10)].Data);
        int clipsOk = 0, chainsOk = 0;
        // (2) clips, once per port
        foreach (var p in b.Ports)
        {
            var f = nb.Files.FirstOrDefault(ff => ff.ID == p.ClipIndex);
            if (f == null || !f.Name.EndsWith(p.ClipName, StringComparison.OrdinalIgnoreCase) || names.Files[p.ClipIndex] != p.ClipName) { Bad($"{p.FirstUse}: clip {p.ClipIndex} not in the binder / file names"); continue; }
            var d = NsaCodec.Decode(NsaFile.Parse(f.Bytes));
            bool unit = true;
            for (int c = 0; c < d.ChannelCount; c++)
                foreach (var q in d.Rot[c])
                {
                    double len = Math.Sqrt(q.W * q.W + q.X * q.X + q.Y * q.Y + q.Z * q.Z);
                    if (double.IsNaN(len) || Math.Abs(len - 1) > 1e-3) unit = false;
                }
            var e0 = d.RootPos[^1]; var e1 = p.Back.RootPos[^1];
            bool same = d.Frames == p.Back.Frames && Math.Abs(e0.X - e1.X) + Math.Abs(e0.Y - e1.Y) + Math.Abs(e0.Z - e1.Z) < 1e-6;
            if (!unit || !same || d.ChannelCount != p.Back.ChannelCount) Bad($"{p.FirstUse}: clip {p.ClipName} decodes differently (unit {unit}, same {same})");
            else clipsOk++;
            if (Math.Abs(p.Clip.MaxStepDeg - p.Clip.MaxStepSrcDeg) > 10) Bad($"{p.FirstUse}: {p.Clip.MaxStepBone} turns {p.Clip.MaxStepDeg:0.#}° in one frame, DS3's own {p.Clip.MaxStepSrcDeg:0.#}° (retarget flip?)");
            // forward = Morpheme -Y (Ds1AnimBridge): a lunge must go the way the DS2 template's goes
            if (p.TemplateRootEnd is { } te && Math.Abs(te.Y) > 0.2 && Math.Abs(e1.Y) > 0.2 && Math.Sign(te.Y) != Math.Sign(e1.Y)) Bad($"{p.FirstUse}: root motion {e1.Y:0.00} m against the template's {te.Y:0.00} m");
        }
        // (3) chain, per weapon slot
        int nUses = 0;
        foreach (var w in b.Weapons)
        {
            if (!w.Ported)
            {
                if (ds2["WeaponParam"][w.Ds2Item] is { } r0 && I(r0, "weaponActionCategoryId") == w.NewWac) Bad($"{w.Name}: not ported but WeaponParam {w.Ds2Item} points at WAC {w.NewWac}");
                continue;
            }
            int wacId = I(ds2["WeaponParam"][w.Ds2Item]!, "weaponActionCategoryId");
            if (wacId != w.NewWac) Bad($"{w.Name}: WeaponParam {w.Ds2Item} → WAC {wacId}, expected {w.NewWac}");
            var wac = ds2["WeaponActionCategoryParam"][wacId];
            foreach (var u in w.Uses)
            {
                var p = u.P;
                nUses++;
                var errs = new List<string>();
                foreach (string slot in u.Slot.Ds2Slots) if (wac == null || I(wac, slot) != u.NewWam) errs.Add($"WAC {wacId}.{slot} != {u.NewWam}");
                var wam = ds2["WeaponAttackMotionParam"][u.NewWam];
                if (wam == null) errs.Add($"no WAM {u.NewWam}");
                else
                {
                    if (I(wam, "attackAnim") != p.NewAnim) errs.Add($"WAM {u.NewWam}.attackAnim {I(wam, "attackAnim")}");
                    for (int j = 1; j <= 3; j++) { int dId = I(wam, $"damageId{j:D2}"); if (dId > 0 && ds2["PlayerDamageParam"][dId] == null) errs.Add($"no PlayerDamageParam {dId}"); }
                }
                if (!numbers.TryGetValue(p.NewAnim % 1_000_000, out var routes)) errs.Add($"no SM {AttackSm} state for number {p.NewAnim % 1_000_000}");
                else
                {
                    var hubs = routes.Select(r => r.Src).Order().ToList();
                    var want = numbersOfBase[p.TemplateNumber].Select(r => r.Src).Order().ToList();
                    if (!hubs.SequenceEqual(want)) errs.Add($"number {p.NewNumber} entered from hubs [{string.Join(",", hubs)}], template from [{string.Join(",", want)}]");
                    foreach (int st in routes.Select(r => r.State).Distinct())
                    {
                        var leaves = Owned(net, st).Where(n => net.GetNode(n).Type == 104 && net.GetNode(n).Attribs.Where(a => a.Type == 21).All(a => net.ClipIndex(a) == p.ClipIndex)).ToList();
                        if (leaves.Count == 0) errs.Add($"state {st}: no leaf on clip {p.ClipIndex}");
                        foreach (int leaf in leaves)
                        {
                            var ta = TimeActOf(nNmb, net, leaf);
                            if (ta != p.NewAnim) errs.Add($"leaf {leaf}: TimeAct {ta}");
                        }
                    }
                }
                var a = pl.Find(p.NewAnim);
                if (a == null) errs.Add($"c000100_pl has no {p.NewAnim}");
                else if (!double.IsNaN(p.Ds3Hit.S))
                {
                    var hits = Ds2TaeFile.Events(a).Where(e => e.Type == 2200).ToList();
                    if (hits.Count == 0 || Math.Abs(hits.Min(e => e.Start) - p.Ds3Hit.S) > 1e-3 || Math.Abs(hits.Max(e => e.End) - p.Ds3Hit.E) > 1e-3)
                        errs.Add($"c000100_pl {p.NewAnim}: 2200 {string.Join(" ", hits.Select(e => $"{e.Start:0.###}-{e.End:0.###}"))} != DS3 {p.Ds3Hit.S:0.###}-{p.Ds3Hit.E:0.###}");
                }
                if (errs.Count > 0) Bad($"{w.Name} {u.Slot.Name}: chain: {string.Join("; ", errs)}");
                else chainsOk++;
            }
            foreach (var (s, fu) in w.Aliases)
                foreach (string slot in s.Ds2Slots)
                    if (I(ds2["WeaponActionCategoryParam"][w.NewWac]!, slot) != fu.NewWam) Bad($"{w.Name}: WAC {w.NewWac}.{slot} is not {fu.Slot.Name}'s WAM {fu.NewWam}");
        }
        v.Report.Add($"verify: {clipsOk}/{b.Ports.Count} new clips decode back from the written anibnd (frames, unit rotations, root end); {chainsOk}/{nUses} weapon slots resolve param → network → clip → TAE");
        v.Report.Add(v.Problems.Count == 0 ? "verify: OK" : $"verify: {v.Problems.Count} PROBLEMS");
        return v;
    }


    static List<int> Owned(NmbNetwork net, int root)
    {
        var o = new List<int>(); var st = new Stack<int>(); st.Push(root);
        while (st.Count > 0)
        {
            int i = st.Pop(); o.Add(i);
            foreach (int c in net.GetNode(i).Children) if (c != 0xFFFF && net.GetNode(c).Parent == i) st.Push(c);
        }
        return o;
    }

    static long TimeActOf(NmbFile nmb, NmbNetwork net, int leaf)
    {
        foreach (var et in net.GetNode(leaf).Attribs.Where(a => a.Type == 23))
            foreach (var (_, tid, _) in net.Tracks(et))
            {
                var bb = nmb.Bundles.First(x => x.AssetId == tid && x.Type is 3 or 4 or 5);
                var tr = NmbEventTrack.Read(bb.Data, bb.Type);
                if (tr.Name == "TimeAct" && tr.Events.Count > 0) return tr.Events[0].Value;
            }
        return -1;
    }

    /// <summary>
    /// Echoes Ds1Gestures.VerifyAdditive, for SM 1610: the build only ADDS to c0001.anibnd.dcx and c000100_pl/_snd/_sfx.tae.
    /// (1) binder: every base file (id, name, bytes) kept but the NMB, new files only NSAs at ids ≥ the base clip count;
    /// (2) NMB: every base bundle kept byte-identical but the network (10) and file names (13), new bundles only event
    /// tracks; (3) the base file-name entries are a prefix; (4) every base node block byte-identical except SM 1610, whose
    /// state/condition/exit lists and child list keep every base entry as a prefix; (5) every base AttackID_Number routes to
    /// the same states / transitions / hubs; new numbers are exactly the ported ones; (6) nmb-runtime-check: 0 violations;
    /// (7) TAEs: every base animation identical up to relocation, added ids exactly the ported attackAnims, stable re-emit.
    /// </summary>
    public static Verify VerifyAdditive(Build built)
    {
        var r = new Verify();
        void Bad(string s) => r.Problems.Add(s);
        var (vb, _, vn) = ReadAnibnd(File.ReadAllBytes(AnibndPath));
        var (nb, _, nn) = ReadAnibnd(built.Files["morpheme4/chr/c0001.anibnd.dcx"]);
        var newById = nb.Files.Where(f => f != nn).ToDictionary(f => f.ID);
        int keptFiles = 0;
        foreach (var f in vb.Files.Where(f => f != vn))
            if (!newById.TryGetValue(f.ID, out var g) || g.Name != f.Name || !g.Bytes.AsSpan().SequenceEqual(f.Bytes)) Bad($"binder file {f.ID} {f.Name} changed or missing");
            else keptFiles++;
        var vNmb = NmbFile.Read(vn.Bytes); var nNmb = NmbFile.Read(nn.Bytes);
        var vNames = NmbFileNamesFull.Read(vNmb.Bundles[vNmb.IndexOf(13)].Data);
        var nNames = NmbFileNamesFull.Read(nNmb.Bundles[nNmb.IndexOf(13)].Data);
        int vClips = vNames.Files.Count;
        var added = nb.Files.Where(f => f != nn && !vb.Files.Any(o => o != vn && o.ID == f.ID)).ToList();
        foreach (var f in added) if (!f.Name.EndsWith(".nsa", StringComparison.OrdinalIgnoreCase) || f.ID < vClips) Bad($"added binder file {f.ID} {f.Name} is not a new clip");
        r.Report.Add($"verify: binder {keptFiles}/{vb.Files.Count - 1} base files byte-identical, {added.Count} NSAs added (ids {(added.Count > 0 ? $"{added.Min(f => f.ID)}..{added.Max(f => f.ID)}" : "-")}), NMB id {vn.ID} → {nn.ID}");
        var vIds = vNmb.Bundles.Select(b => b.AssetId).ToHashSet();
        int keptB = 0;
        foreach (var b in vNmb.Bundles)
        {
            var m = nNmb.Bundles.FirstOrDefault(x => x.AssetId == b.AssetId && x.Type == b.Type);
            if (m == null) { Bad($"bundle 0x{b.AssetId:X8} type {b.Type} missing"); continue; }
            if (b.Type is 10 or 13) continue;
            if (!m.Guid.AsSpan().SequenceEqual(b.Guid) || !m.Data.AsSpan().SequenceEqual(b.Data)) Bad($"base bundle 0x{b.AssetId:X8} type {b.Type} changed");
            else keptB++;
        }
        var newB = nNmb.Bundles.Where(b => !vIds.Contains(b.AssetId)).ToList();
        foreach (var b in newB) if (b.Type is not (3 or 4 or 5)) Bad($"new bundle 0x{b.AssetId:X8} has type {b.Type} (only event tracks may be added)");
        r.Report.Add($"verify: NMB {keptB}/{vNmb.Bundles.Count - 2} base bundles byte-identical (+ network, file names), {newB.Count} new event-track bundles");
        bool prefix = nNames.Files.Count >= vClips;
        for (int i = 0; i < vClips && prefix; i++)
            prefix = nNames.Files[i] == vNames.Files[i] && nNames.Formats[i] == vNames.Formats[i] && nNames.Sources[i] == vNames.Sources[i] && nNames.Takes[i] == vNames.Takes[i] && nNames.Hashes[i] == vNames.Hashes[i];
        if (!prefix) Bad("file-name table: the base entries are not a prefix");
        r.Report.Add($"verify: file names {vClips} base entries kept as a prefix: {prefix}; {nNames.Files.Count - vClips} appended");
        var vx = vNmb.Bundles[vNmb.IndexOf(10)].Data; var nx = nNmb.Bundles[nNmb.IndexOf(10)].Data;
        var vItems = NmbNetEdit.BuildItems(vx).Where(i => i.Kind == "node").ToDictionary(i => i.Idx);
        var nItems = NmbNetEdit.BuildItems(nx).Where(i => i.Kind == "node").ToDictionary(i => i.Idx);
        int same = 0;
        // SM 1610 (attacks) always grows; SM 4620 (spell casts, Ds2SpellCastPort SC2) when the spell step ran
        var grown = built.SpellNumbers.Count > 0 ? new[] { AttackSm, SpellSm } : [AttackSm];
        foreach (var (idx, it) in vItems)
        {
            if (grown.Contains(idx)) continue;
            if (!nItems.TryGetValue(idx, out var m) || !SameBlock(it.Data, m.Data)) Bad($"base node {idx} changed");
            else same++;
        }
        var vnet = new NmbNetwork(vx); var nnet = new NmbNetwork(nx);
        static bool Pre<T>(List<T> a, List<T> b) => b.Count >= a.Count && a.SequenceEqual(b.Take(a.Count));
        var smNotes = new List<string>();
        foreach (int smNode in grown)
        {
            var vsm = NmbNetEdit.ReadSmDef(vx, vnet.GetNode(smNode).Attribs.First(a => a.Type == 38).Offset);
            var nsm = NmbNetEdit.ReadSmDef(nx, nnet.GetNode(smNode).Attribs.First(a => a.Type == 38).Offset);
            bool smOk = nsm.Default == vsm.Default && nsm.States.Count >= vsm.States.Count && nsm.Conds.Count >= vsm.Conds.Count && nnet.GetNode(smNode).Parent == vnet.GetNode(smNode).Parent;
            for (int k = 0; k < vsm.States.Count && smOk; k++)
            {
                var a = vsm.States[k]; var b = nsm.States[k];
                smOk = a.Node == b.Node && a.Src == b.Src && a.Dst == b.Dst && a.U20 == b.U20 && a.Entry.SequenceEqual(b.Entry) && Pre(a.ExitConds, b.ExitConds) && Pre(a.ExitTrans, b.ExitTrans);
            }
            for (int k = 0; k < vsm.Conds.Count && smOk; k++) smOk = vsm.Conds[k].AsSpan().SequenceEqual(nsm.Conds[k]);
            smOk &= Pre(vsm.Glob.ExitConds, nsm.Glob.ExitConds) && Pre(vsm.Glob.ExitTrans, nsm.Glob.ExitTrans);
            smOk &= Pre(vnet.GetNode(smNode).Children.ToList(), nnet.GetNode(smNode).Children.ToList());
            if (!smOk) Bad($"SM {smNode}: a base state, condition or list entry changed");
            smNotes.Add($"SM {smNode}: base {vsm.States.Count} records / {vsm.Conds.Count} conditions kept as prefixes (+{nsm.States.Count - vsm.States.Count} / +{nsm.Conds.Count - vsm.Conds.Count}): {smOk}");
        }
        r.Report.Add($"verify: network nodes {vnet.NodeCount} → {nnet.NodeCount}; {same}/{vItems.Count - 1} base node blocks byte-identical (all but SM {string.Join(", ", grown)}); {string.Join("; ", smNotes)}");
        if (built.SpellNumbers.Count > 0)
        {
            var vs = NumbersOf(vx, SpellSm); var ns = NumbersOf(nx, SpellSm);
            foreach (var (val, t) in vs)
                if (!ns.TryGetValue(val, out var u) || !u.SequenceEqual(t)) Bad($"base spell AttackID_Number {val} routes differently");
            var newSpell = ns.Keys.Except(vs.Keys).Order().ToList();
            if (!newSpell.SequenceEqual(built.SpellNumbers.Distinct().Order())) Bad($"new spell AttackID_Number values [{string.Join(",", newSpell)}] != the spell ports' [{string.Join(",", built.SpellNumbers.Distinct().Order())}]");
            r.Report.Add($"verify: SM {SpellSm}: {vs.Count} base spell numbers route identically; new {newSpell.Count} ({string.Join(",", newSpell)})");
        }
        var vc = Numbers(vx); var nc = Numbers(nx);
        foreach (var (val, t) in vc)
            if (!nc.TryGetValue(val, out var u) || !u.SequenceEqual(t)) Bad($"base AttackID_Number {val} routes differently");
        var newNums = nc.Keys.Except(vc.Keys).Order().ToList();
        var want = built.Ports.Select(p => p.NewNumber).Order().ToList();
        if (!newNums.SequenceEqual(want)) Bad($"new AttackID_Number values [{string.Join(",", newNums)}] != ported [{string.Join(",", want)}]");
        r.Report.Add($"verify: {vc.Count} base AttackID_Number values route identically (state, transition, hub); new {string.Join(",", newNums)}");
        var rc = NmbRuntimeCheck.Check(nn.Bytes, "c0001 (movesets)");
        var rcBase = NmbRuntimeCheck.Check(vn.Bytes, "c0001 (base)");
        if (rc.Violations > 0) Bad($"nmb-runtime-check: {rc.Violations} violations ({string.Join("; ", rc.Samples.Where(kv => !kv.Key.StartsWith('W')).Select(kv => kv.Key + ": " + string.Join(" | ", kv.Value)))})");
        r.Report.Add($"verify: nmb-runtime-check {rc.Nodes} nodes, {rc.Violations} violations, {rc.Warnings} warnings (base: {rcBase.Nodes} nodes, {rcBase.Violations} violations, {rcBase.Warnings} warnings)");
        var newAnims = built.Ports.Select(p => (long)p.NewAnim).Concat(built.SpellAnims).Order().ToList();
        foreach (var kind in new[] { "pl", "sfx", "snd" })
        {
            var v = Ds2TaeFile.Read(File.ReadAllBytes(TaePath(kind)));
            var n = Ds2TaeFile.Read(built.Files[$"timeact/chr/c000100_{kind}.tae"]);
            var nById = n.Anims.ToDictionary(a => a.Id);
            int ok = 0;
            foreach (var a in v.Anims)
                if (!nById.TryGetValue(a.Id, out var b) || !Normal(a).AsSpan().SequenceEqual(Normal(b)) || !Rel(a.Record, a.BlobStart).AsSpan().SequenceEqual(Rel(b.Record, b.BlobStart))) Bad($"c000100_{kind} animation {a.Id} changed");
                else ok++;
            var extra = n.Anims.Select(a => a.Id).Except(v.Anims.Select(a => a.Id)).Order().ToList();
            if (extra.Except(newAnims).Any()) Bad($"c000100_{kind}: unexpected added animations {string.Join(",", extra.Except(newAnims))}");
            if (!n.Write().AsSpan().SequenceEqual(built.Files[$"timeact/chr/c000100_{kind}.tae"])) Bad($"c000100_{kind}: not a stable re-emit");
            r.Report.Add($"verify: c000100_{kind}.tae re-reads; {ok}/{v.Anims.Count} base animations identical (record + blob up to relocation), +{extra.Count} ({string.Join(",", extra)})");
        }
        return r;

        static bool SameBlock(byte[] a, byte[] b)
        {
            int n = Math.Min(a.Length, b.Length);
            if (!a.AsSpan(0, n).SequenceEqual(b.AsSpan(0, n))) return false;
            var tail = a.Length > n ? a.AsSpan(n) : b.AsSpan(n);
            foreach (byte t in tail) if (t != 0xCD) return false;
            return tail.Length < 16;
        }
        static byte[] Normal(Ds2TaeFile.Anim a)
        {
            var b = (byte[])a.Blob.Clone();
            foreach (int f in a.BlobPtrs) BinaryPrimitives.WriteInt64LittleEndian(b.AsSpan(f), BinaryPrimitives.ReadInt64LittleEndian(b.AsSpan(f)) - a.BlobStart);
            return b;
        }
        static byte[] Rel(byte[] rec, long start)
        {
            var b = (byte[])rec.Clone();
            for (int f = 0; f < 4; f++) { long v = BinaryPrimitives.ReadInt64LittleEndian(b.AsSpan(8 * f)); if (v != 0) BinaryPrimitives.WriteInt64LittleEndian(b.AsSpan(8 * f), v - start); }
            return b;
        }
    }
}

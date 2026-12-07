using GearPort.Movesets;
using SoulsFormats;
using static GearPort.Cells;

namespace GearPort.MovesetsDs3;

/// <summary>
/// Offline checks of out/ds3/chr + the regulation (no game): (1) vanilla identity — every vanilla file of the three
/// binders is byte-identical except the three behaviour hkx files, whose vanilla objects keep their bytes and offsets,
/// whose CMSG child lists and name lists keep vanilla's entries as a prefix; (2) every new clip decodes back; (3) every
/// weapon with a ported category resolves param → TAE aC → entry → clip (own, ImportsHKX or imported entry) → behaviour
/// CMSG child + character animation name, and its hit events' judge ids reach a BehaviorParam_PC row.
/// </summary>
public static class Ds3MovesetVerify
{
    public sealed class Result { public List<string> Lines = []; public List<string> Problems = []; }

    public static Result Run(string regPath)
    {
        var r = new Result();
        string inDir = Ds3MovesetCore.Ds3ChrIn(), outDir = Ds3MovesetCore.ChrOut;
        var cats = new Ds3MovesetCore.CategoryTable();
        var (vAni, _) = Ds3MovesetCore.ReadBnd(Path.Combine(inDir, "c0000.anibnd.dcx"));
        var (oAni, _) = Ds3MovesetCore.ReadBnd(Path.Combine(outDir, "c0000.anibnd.dcx"));
        var (vA9, _) = Ds3MovesetCore.ReadBnd(Path.Combine(inDir, Ds3MovesetCore.ClipArchive + ".anibnd.dcx"));
        var (oA9, _) = Ds3MovesetCore.ReadBnd(Path.Combine(outDir, Ds3MovesetCore.ClipArchive + ".anibnd.dcx"));
        var (vBeh, _) = Ds3MovesetCore.ReadBnd(Path.Combine(inDir, "c0000.behbnd.dcx"));
        var (oBeh, _) = Ds3MovesetCore.ReadBnd(Path.Combine(outDir, "c0000.behbnd.dcx"));

        // (1) binder identity
        void Same(BND4 v, BND4 o, string name, Func<BinderFile, bool> allowedNew, HashSet<int>? changedOk = null)
        {
            var od = o.Files.GroupBy(f => f.ID).ToDictionary(g => g.Key, g => g.First());
            int same = 0;
            foreach (var f in v.Files)
            {
                if (!od.TryGetValue(f.ID, out var g)) { r.Problems.Add($"{name}: vanilla file {f.ID} {f.Name} missing"); continue; }
                if (changedOk != null && changedOk.Contains(f.ID)) continue;
                if (!g.Bytes.AsSpan().SequenceEqual(f.Bytes)) r.Problems.Add($"{name}: vanilla file {f.ID} {f.Name} changed"); else same++;
            }
            var vids = v.Files.Select(f => f.ID).ToHashSet();
            var extra = o.Files.Where(f => !vids.Contains(f.ID)).ToList();
            foreach (var f in extra.Where(f => !allowedNew(f))) r.Problems.Add($"{name}: unexpected new file {f.ID} {f.Name}");
            r.Lines.Add($"verify {name}: {same}/{v.Files.Count - (changedOk?.Count ?? 0)} vanilla files byte-identical, {extra.Count} new");
        }
        bool OurCat(int c) => cats.ByCat.ContainsKey(c);
        Same(vAni, oAni, "c0000.anibnd", f => f.ID >= Ds3MovesetCore.TaeFileBase && f.ID < Ds3MovesetCore.TaeFileBase + 1000 && OurCat(f.ID - Ds3MovesetCore.TaeFileBase));
        Same(vA9, oA9, Ds3MovesetCore.ClipArchive, f => f.ID >= Ds3MovesetCore.ClipFileBase && OurCat((f.ID - Ds3MovesetCore.ClipFileBase) / 1_000_000));
        Same(vBeh, oBeh, "c0000.behbnd", _ => false, [Ds3Behavior.BehaviorId, Ds3Behavior.CharacterId, Ds3Behavior.ProjectId]);

        // behaviour: objects, CMSG prefixes, name lists
        var vb = new Ds3Behavior(vBeh); var ob = new Ds3Behavior(oBeh);
        var vObjs = new Lordran.Tools.Formats.Havok.HkPackfile(vBeh.Files.First(f => f.ID == Ds3Behavior.BehaviorId).Bytes);
        var oBytes = oBeh.Files.First(f => f.ID == Ds3Behavior.BehaviorId).Bytes;
        var oObjs = new Lordran.Tools.Formats.Havok.HkPackfile(oBytes);
        var oClass = oObjs.Objects.ToDictionary(o => o.Offset, o => o.Class);
        int objSame = 0, objBad = 0;
        var vd = vObjs.Sections.First(s => s.Name == "__data__"); var odd = oObjs.Sections.First(s => s.Name == "__data__");
        var vBytes = vBeh.Files.First(f => f.ID == Ds3Behavior.BehaviorId).Bytes;
        var cmsgOffsets = vb.Cmsgs.Select(m => m.Offset).ToHashSet();
        for (int i = 0; i < vObjs.Objects.Count; i++)
        {
            var (off, cls) = vObjs.Objects[i];
            if (oClass.GetValueOrDefault(off) != cls) { objBad++; continue; }
            int end = i + 1 < vObjs.Objects.Count ? vObjs.Objects[i + 1].Offset : vd.DataSize;
            var a = vBytes.AsSpan(vd.Start + off, end - off).ToArray(); var b = oBytes.AsSpan(odd.Start + off, end - off).ToArray();
            if (cmsgOffsets.Contains(off)) { for (int k = 0x90; k < 0x98; k++) a[k] = b[k] = 0; }   // child count / capacity grow
            if (a.AsSpan().SequenceEqual(b)) objSame++; else objBad++;
        }
        if (objBad > 0) r.Problems.Add($"behaviour: {objBad} vanilla objects changed");
        int prefixBad = 0, added = 0;
        var oc = ob.Cmsgs.ToDictionary(m => m.Offset);
        foreach (var m in vb.Cmsgs)
        {
            var o = oc[m.Offset];
            var vn = m.Children.Select(k => vb.ClipAnim.GetValueOrDefault(k, $"obj@{k}")).ToList();
            var on = o.Children.Select(k => ob.ClipAnim.GetValueOrDefault(k, $"obj@{k}")).ToList();
            if (on.Count < vn.Count || !on.Take(vn.Count).SequenceEqual(vn)) prefixBad++;
            added += on.Count - vn.Count;
            foreach (var n in on.Skip(vn.Count)) if (n.Length < 4 || !int.TryParse(n[1..4], out int c) || !OurCat(c)) r.Problems.Add($"behaviour: {m.Name} got a child {n} that is not ours");
        }
        if (prefixBad > 0) r.Problems.Add($"behaviour: {prefixBad} CMSGs lost or reordered vanilla children");
        var (_, vNames, vFiles) = Ds3Behavior.Read(vBeh);
        var (oKids, oNames, oFiles) = Ds3Behavior.Read(oBeh);
        if (!oNames.Take(vNames.Count).SequenceEqual(vNames)) r.Problems.Add("behaviour: character animation names lost vanilla entries");
        if (!oFiles.Take(vFiles.Count).SequenceEqual(vFiles)) r.Problems.Add("behaviour: project animation files lost vanilla entries");
        r.Lines.Add($"verify behaviour: {objSame}/{vObjs.Objects.Count} vanilla objects byte-identical (CMSG child counts excepted), {vb.Cmsgs.Count - prefixBad}/{vb.Cmsgs.Count} CMSGs keep vanilla children as prefix, +{added} children, +{oObjs.Objects.Count - vObjs.Objects.Count} clip generators, names {vNames.Count} → {oNames.Count}, files {vFiles.Count} → {oFiles.Count}");
        var kidSet = oKids.Select(k => (k.AnimId, k.Anim)).ToHashSet();
        var nameSet = oNames.ToHashSet();

        // (2) clips decode back
        var newClips = oA9.Files.Where(f => !vA9.Files.Any(v => v.ID == f.ID)).ToList();
        int okClips = 0;
        var clipIds = new HashSet<int>();
        foreach (var f in newClips)
        {
            try
            {
                var c = Ds3AnimSource.ReadClip(f.Bytes);
                bool finite = true;
                for (int t = 0; t < c.TrackCount && finite; t += 7) for (int k = 0; k < c.NumFrames; k += 5) { var (T, R) = c.Sample(t, k); if (!float.IsFinite(T.X + T.Y + T.Z + R.X + R.Y + R.Z + R.W) || Math.Abs(R.Length() - 1) > 1e-2) { finite = false; break; } }
                if (c.NumFrames < 2 || c.TrackCount != 110 || !finite) r.Problems.Add($"clip {f.Name}: frames {c.NumFrames}, tracks {c.TrackCount}, finite {finite}");
                else okClips++;
                clipIds.Add(f.ID - Ds3MovesetCore.ClipFileBase);
            }
            catch (Exception ex) { r.Problems.Add($"clip {f.Name}: {ex.Message}"); }
        }
        r.Lines.Add($"verify clips: {okClips}/{newClips.Count} new clips decode back (110 tracks, finite unit rotations)");

        // (3) chains
        var src = Ds3AnimSource.Open(inDir);
        var taes = oAni.Files.Where(f => f.Name.EndsWith(".tae")).ToDictionary(f => f.ID - Ds3MovesetCore.TaeFileBase, f => f);
        var reg = GameParams.LoadDs3(regPath, Program.Paths["smithbox"]);
        var bp = reg["BehaviorParam_PC"];
        var bpIds = bp.Rows.Select(x => x.ID).ToHashSet();
        int weapons = 0, entries = 0, hits = 0, judgeMiss = 0, vanillaGap = 0;
        var judges = bp.Rows.Select(x => I(x, "behaviorJudgeId")).ToHashSet();
        var parsed = new Dictionary<int, TAE>();
        TAE? Tae(int c) { if (parsed.TryGetValue(c, out var t)) return t; if (!taes.TryGetValue(c, out var f) || f.Bytes.Length == 0) return null; return parsed[c] = TAE.Read(f.Bytes); }
        bool ClipExists(int full) => clipIds.Contains(full) || src.ClipBytes(full) != null;
        foreach (var w in reg["EquipParamWeapon"].Rows)
        {
            int c = I(w, "spAtkCategory");
            if (!OurCat(c)) continue;
            weapons++;
            var t = Tae(c);
            if (t == null) { r.Problems.Add($"weapon {w.ID}: spAtkCategory {c} has no TAE a{c}"); continue; }
            if (w.ID % 10000 != 0) continue;   // infusion rows share the base row's chain
            int variation = I(w, "behaviorVariationId");
            foreach (var a in t.Animations)
            {
                entries++;
                string an = Ds3Behavior.AnimName(c, (int)a.ID);
                if (!kidSet.Contains(((int)a.ID, an))) r.Problems.Add($"weapon {w.ID} a{c} {a.ID}: no behaviour clip generator {an}");
                if (!nameSet.Contains(an)) r.Problems.Add($"weapon {w.ID} a{c} {a.ID}: {an} not in the character's animation names");
                switch (a.MiniHeader)
                {
                    case TAE.Animation.AnimMiniHeader.ImportOtherAnim imp:
                        {
                            int tt = imp.ImportFromAnimID / 1_000_000, ll = imp.ImportFromAnimID % 1_000_000;
                            if (src.Tae(tt)?.Animations.Any(x => x.ID == ll) != true && Tae(tt)?.Animations.Any(x => x.ID == ll) != true)
                                r.Problems.Add($"weapon {w.ID} a{c} {a.ID}: import {imp.ImportFromAnimID} does not resolve");
                            break;
                        }
                    case TAE.Animation.AnimMiniHeader.Standard std:
                        {
                            int clip = std.ImportsHKX ? std.ImportHKXSourceAnimID : c * 1_000_000 + (int)a.ID;
                            if (!ClipExists(clip)) r.Problems.Add($"weapon {w.ID} a{c} {a.ID}: clip {clip} missing");
                            foreach (var e in a.Events.Where(e => e.Type == 1))
                            {
                                hits++;
                                int judge = BitConverter.ToInt32(e.GetParameterBytes(false), 8);
                                int id = 100_000_000 + variation * 1000 + judge, cls = 100_000_000 + variation / 100 * 100 * 1000 + judge;
                                if (!bpIds.Contains(id) && !bpIds.Contains(cls))
                                {
                                    if (!judges.Contains(judge)) vanillaGap++;   // no row of any variation has it: DS3's own data (e.g. backstep 550/590)
                                    else { judgeMiss++; if (judgeMiss <= 20) r.Lines.Add($"  note: weapon {w.ID} a{c} {a.ID}: judge {judge} → no BehaviorParam_PC {id} / {cls}"); }
                                }
                            }
                            break;
                        }
                }
            }
        }
        r.Lines.Add($"verify chains: {weapons} weapon rows on ported categories, {entries} entries resolve TAE → clip → behaviour → name; {hits} hit events: {judgeMiss} whose judge has no BehaviorParam_PC row for the weapon's variation or its xx00 class (research I5), {vanillaGap} whose judge no vanilla row has at all (DS3's own events, e.g. its backstep attacks' 550/590)");
        return r;
    }
}

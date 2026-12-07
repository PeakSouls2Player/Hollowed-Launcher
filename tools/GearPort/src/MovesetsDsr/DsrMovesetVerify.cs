using Lordran.Tools.Formats.Havok;
using SoulsFormats;
using static GearPort.Cells;

namespace GearPort.MovesetsDsr;

/// <summary>
/// Checks of port-dsr-movesets' output (also run alone as verify-dsr-movesets):
/// (1) additive: every vanilla file of c0000.anibnd.dcx and c0000_dlc.anibnd.dcx is present with the same id, name and bytes,
/// and the only new files are TAEs on allocated categories and clips a{C}_{L}; (2) every new TAE re-reads and re-writes to the
/// same bytes; (3) every new clip decodes (TAG0 → hkaSplineCompressedAnimation, 61 tracks, finite samples, reference frame);
/// (4) every ported weapon's rows carry its category, and every entry of its TAE resolves to a clip (own, imported hkx or
/// ImportOtherAnim chain) that exists; (5) EquipParamWeapon differs from its state before the run only in spAtkcategory.
/// </summary>
public static class DsrMovesetVerify
{
    public static int Command()
    {
        var report = new List<string>();
        var d = DsrInputs.Open();
        var main = BND3.Read(DsrWeapons.OutDsr("chr", "c0000.anibnd.dcx"));
        var dlc = BND3.Read(DsrWeapons.OutDsr("chr", "c0000_dlc.anibnd.dcx"));
        var b = new DsrMovesetPorter.Build();
        foreach (var f in main.Files.Where(f => f.ID >= 5000000 && f.ID < 6000000 && !d.Taes.ContainsKey(f.ID - 5000000))) b.Taes[f.ID - 5000000] = DsrTae.Read(f.Bytes);
        var vanillaDlc = d.ReadDlc().Files.Select(f => f.ID).ToHashSet();
        foreach (var f in dlc.Files.Where(f => !vanillaDlc.Contains(f.ID))) b.Clips[f.ID] = f.Bytes;
        b.Main = File.ReadAllBytes(DsrWeapons.OutDsr("chr", "c0000.anibnd.dcx")); b.Dlc = File.ReadAllBytes(DsrWeapons.OutDsr("chr", "c0000_dlc.anibnd.dcx"));
        var dsr = GameParams.LoadDsr(DsrWeapons.OutDsr("param", "GameParam", "GameParam.parambnd.dcx"), Program.Paths["smithbox"]);
        var members = File.ReadLines(DsrWeapons.OutDsr("movesets", "movesets.tsv")).Skip(1).Select(l => l.Split('\t')).Select(c => new DsrMovesetPorter.Member
        {
            Game = c[0], SrcId = int.Parse(c[1]), Name = c[2], DsrId = int.Parse(c[3]), TemplateId = int.Parse(c[4]), TSp = int.Parse(c[5]), TMotion = int.Parse(c[6]),
            Category = int.Parse(c[7]), Status = c[8],
            Rows = dsr["EquipParamWeapon"].Rows.Where(r => r.ID >= int.Parse(c[3]) && r.ID < int.Parse(c[3]) + 1000).Select(r => r.ID).ToList(),
        }).ToList();
        bool ok = Run(d, b, members, dsr["EquipParamWeapon"], report);
        foreach (var l in report) Console.WriteLine(l);
        return ok ? 0 : 2;
    }

    public static bool Run(DsrInputs d, DsrMovesetPorter.Build b, List<DsrMovesetPorter.Member> members, PARAM wp, List<string> report)
    {
        var errs = new List<string>();
        void Bad(string s) { if (errs.Count < 200) errs.Add(s); }

        // (1) additive
        var main = BND3.Read(b.Main); var dlc = BND3.Read(b.Dlc);
        foreach (var (name, van, outB, isNew) in new[] { ("c0000.anibnd", d.ReadMain(), main, (Func<BinderFile, bool>)(f => f.ID >= 5000000 && f.ID < 6000000 && b.Taes.ContainsKey(f.ID - 5000000))),
                                                        ("c0000_dlc.anibnd", d.ReadDlc(), dlc, f => b.Clips.ContainsKey(f.ID)) })
        {
            var byId = outB.Files.GroupBy(f => f.ID).ToDictionary(g => g.Key, g => g.ToList());
            int same = 0;
            foreach (var f in van.Files)
            {
                if (!byId.TryGetValue(f.ID, out var l) || l.Count != 1) { Bad($"{name}: vanilla file {f.ID} {f.Name} missing or duplicated"); continue; }
                if (l[0].Name != f.Name || !l[0].Bytes.AsSpan().SequenceEqual(f.Bytes)) Bad($"{name}: vanilla file {f.ID} {f.Name} changed");
                else same++;
            }
            var vanIds = van.Files.Select(f => f.ID).ToHashSet();
            var extra = outB.Files.Where(f => !vanIds.Contains(f.ID)).ToList();
            foreach (var f in extra.Where(f => !isNew(f))) Bad($"{name}: unexpected new file {f.ID} {f.Name}");
            report.Add($"verify {name}: {same}/{van.Files.Count} vanilla files byte-identical, {extra.Count} new");
        }
        // (2) TAEs
        foreach (var f in main.Files.Where(f => f.ID >= 5000000 && f.ID < 6000000 && b.Taes.ContainsKey(f.ID - 5000000)))
        {
            var t = DsrTae.Read(f.Bytes);
            if (!t.Write().AsSpan().SequenceEqual(f.Bytes)) Bad($"TAE a{f.ID - 5000000}: re-write differs");
            if (t.Id != 2000 + f.ID - 5000000) Bad($"TAE a{f.ID - 5000000}: header id {t.Id}");
        }
        // (3) clips
        int decoded = 0;
        foreach (var f in dlc.Files.Where(f => b.Clips.ContainsKey(f.ID)))
        {
            try
            {
                var tag = new HkTagfile(f.Bytes);
                var a = new HkSplineAnim(tag);
                if (a.TrackCount != d.Skeleton.Names.Count) { Bad($"clip {f.ID}: {a.TrackCount} tracks"); continue; }
                for (int t = 0; t < a.TrackCount; t++)
                    for (int fr = 0; fr < a.NumFrames; fr += Math.Max(1, a.NumFrames / 8))
                    {
                        var (T, R, _) = a.Sample(t, fr);
                        if (!float.IsFinite(T.X + T.Y + T.Z + R.X + R.Y + R.Z + R.W) || Math.Abs(R.Length() - 1) > 0.01) { Bad($"clip {f.ID}: bad sample track {t} frame {fr}"); goto next; }
                    }
                if (Lordran.Tools.Build.Chr.Ds1AnimBridge.ReadReferenceFrame(tag) is not { } rf || rf.Samples.Count == 0) { Bad($"clip {f.ID}: no reference frame"); continue; }
                decoded++;
            }
            catch (Exception e) { Bad($"clip {f.ID}: {e.Message}"); }
        next:;
        }
        report.Add($"verify clips: {decoded}/{b.Clips.Count} new clips decode (61 tracks, finite unit samples, reference frame)");
        // (4) chain param → TAE → clip
        var allClips = d.ClipIds.ToHashSet(); allClips.UnionWith(b.Clips.Keys);
        var taes = new Dictionary<int, DsrTae>(d.Taes); foreach (var (c, t) in b.Taes) taes[c] = t;
        int chains = 0, entries = 0;
        bool Resolves(int cat, DsrTae.Anim a, int motion, int depth, out string why)
        {
            why = "";
            if (depth > 4) { why = "import chain too deep"; return false; }
            if (a.FileType == 1)
            {
                int tt = a.ImportFromId / 10000, ll = a.ImportFromId % 10000;
                if (!taes.TryGetValue(tt, out var t2) || t2.Find(ll) is not { } a2) { why = $"imports {a.ImportFromId}: missing"; return false; }
                return Resolves(tt, a2, motion, depth + 1, out why);
            }
            int clip = a.ImportsHkx ? a.ImportHkxSourceId : cat * 10000 + (int)a.Id;
            if (allClips.Contains(clip) || (!a.ImportsHkx && allClips.Contains(motion * 10000 + (int)a.Id))) return true;
            why = $"clip {clip} missing"; return false;
        }
        foreach (var m in members.Where(m => m.Status == "ok"))
        {
            if (!taes.TryGetValue(m.Category, out var tae) || !b.Taes.ContainsKey(m.Category)) { Bad($"{m.Name}: category {m.Category} has no new TAE"); continue; }
            foreach (int id in m.Rows)
                if (wp[id] is { } r && I(r, "spAtkcategory") != m.Category) Bad($"{m.Name}: row {id} spAtkcategory {I(r, "spAtkcategory")}, expected {m.Category}");
            if (m.Rows.Count == 0) Bad($"{m.Name}: no EquipParamWeapon rows at {m.DsrId}");
            foreach (var a in tae.Anims)
            {
                entries++;
                if (!Resolves(m.Category, a, m.TMotion, 0, out var why)) Bad($"{m.Name}: a{m.Category} {a.Id}: {why}");
            }
            if (!m.Unique && !tae.Anims.Any(a => a.FileType == 0 && !a.ImportsHkx && b.Clips.ContainsKey(m.Category * 10000 + (int)a.Id)) && !tae.Anims.Any(a => a.ImportsHkx && b.Clips.ContainsKey(a.ImportHkxSourceId)))
                Bad($"{m.Name}: a{m.Category} plays no new clip");
            chains++;
        }
        report.Add($"verify chains: {chains} ported weapons, {entries} weapon×entry resolutions (param → TAE → clip)");
        // (5) params
        string before = DsrWeapons.OutDsr("movesets", "EquipParamWeapon.before.param");
        if (File.Exists(before))
        {
            var p0 = PARAM.Read(File.ReadAllBytes(before)); p0.ApplyParamdef(wp.AppliedParamdef);
            int changed = 0;
            foreach (var r0 in p0.Rows)
            {
                var r1 = wp[r0.ID];
                if (r1 == null) { Bad($"EquipParamWeapon {r0.ID} removed"); continue; }
                foreach (var c in r0.Cells)
                {
                    var v1 = r1[c.Def.InternalName]!.Value;
                    if (c.Value is byte[] x0 && v1 is byte[] x1 ? !x0.AsSpan().SequenceEqual(x1) : !Equals(c.Value, v1))
                    {
                        if (c.Def.InternalName != "spAtkcategory") Bad($"EquipParamWeapon {r0.ID}.{c.Def.InternalName} changed");
                        else changed++;
                    }
                }
            }
            if (p0.Rows.Count != wp.Rows.Count) Bad($"EquipParamWeapon rows {p0.Rows.Count} → {wp.Rows.Count}");
            report.Add($"verify params: EquipParamWeapon {wp.Rows.Count} rows; {changed} spAtkcategory cells changed, nothing else");
        }
        foreach (var e in errs) report.Add("  VERIFY ERROR " + e);
        report.Add(errs.Count == 0 ? "verify: OK" : $"verify: {errs.Count} error(s)");
        return errs.Count == 0;
    }
}

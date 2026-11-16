using Lordran.Tools.Formats.Havok;
using SoulsFormats;

namespace Lordran.Tools.Build.Chr;

/// <summary>
/// A 1:1 DS1 character for DS2 (session 8, track chr step 2): DS1's body on DS1's skeleton (<see cref="Ds1RigModel"/>)
/// driven by a DS2 network running DS1's own clips (<see cref="Ds1RigAnims"/>). First user: the Asylum's unarmed Hollow
/// (DS1 c2500, NpcParam 250020) as model c2501 / animId 250100, in place of the interim template port.
/// <para><b>Files</b> (all keyed by the EnemyParam: modelId picks model/chr/cNNNN.bnd + .texbnd, animId picks the anibnd
/// cAAAA (AAAA = animId / 100), the extanibnd, timeact/chr/c{animId}_pl/_sfx/_snd.tae and sound/frpg2_cAAAA.bnd; run s5-26
/// log_opens, HANDOFF session 5):</para>
/// <list type="bullet">
/// <item>model/chr/c2501.bnd: the template's (c1030) archive layout with DS1's FLVER (twice: .flv and _s.flv, as the interim
/// port), DS1's ragdoll + its hkxpwv, our flvpwv, the template's ACB renamed;</item>
/// <item>model/chr/c2501.texbnd: the template's texture names for c2501 with DS1 pixels (ChrPorter.WriteTexbnd);</item>
/// <item>morpheme4/chr/c2501.anibnd.dcx: c1030's network on the DS1 rig, DS1 clips;</item>
/// <item>morpheme4/chr/c0001/c0001_c2501.extanibnd.dcx: copy of c1030's (the player's own catch animation against this
/// enemy type: player rig, DS2 rules);</item>
/// <item>timeact/chr/c250100_pl|sfx|snd.tae: the template variant's (c103000_*) edited in place;</item>
/// <item>sound/frpg2_c2501.bnd: copy of c1030's bank (no _snd events reference it yet; kept so the per-type load finds it).</item>
/// </list>
/// The model id is the DS1 id + 1 while the interim port of the same DS1 model (c2500: the sword and bow Hollows on c1030's
/// body) still exists; DSR has no c2501..c2508 (chr folder), DS2 no c25xx.
/// </summary>
public static class Ds1RigChr
{
    public sealed class Result
    {
        public Dictionary<string, byte[]> Files = [];
        public Ds1RigAnims.Result Anims = null!;
        public Ds1RigModel.Result Model = null!;
        public List<string> Report = [];
    }

    public static Result Build(string dsrRoot, string ds2Data, ChrPorter.Options o, ChrPorter.OneToOne r)
    {
        var res = new Result();
        string t = o.TemplateChr, n = $"c{r.Model:D4}", animChr = $"c{r.AnimId / 100:D4}";
        // ---- DS1 sources
        var ds1Src = Ds1ChrSource.Load(dsrRoot, o.Ds1Chr);
        var chrbnd = BND3.Read(Path.Combine(dsrRoot, "chr", o.Ds1Chr + ".chrbnd.dcx"));
        byte[] Ds1File(string ext) => chrbnd.Files.First(f => f.Name.EndsWith(ext, StringComparison.OrdinalIgnoreCase)).Bytes;
        var ds1Flver = FLVER2.Read(Ds1File(".flver"));

        // ---- animations first (the rig comes from DS1's Skeleton.hkx)
        var anims = Ds1RigAnims.BuildAnibnd(File.ReadAllBytes(Path.Combine(ds2Data, "morpheme4", "chr", t + ".anibnd.dcx")), ds1Src, r.Roles, o.Ds1Chr, animChr);
        res.Anims = anims;
        res.Report.AddRange(anims.Report);
        res.Files[$"morpheme4/chr/{animChr}.anibnd.dcx"] = anims.Anibnd;
        res.Files[$"morpheme4/chr/c0001/c0001_{animChr}.extanibnd.dcx"] = File.ReadAllBytes(Path.Combine(ds2Data, "morpheme4", "chr", "c0001", $"c0001_{t}.extanibnd.dcx"));
        string taeT = $"c{r.TemplateAnimId:D6}", taeN = $"c{r.AnimId:D6}";
        foreach (var kind in new[] { "pl", "sfx", "snd" })
        {
            var (bytes, rep) = Ds1RigAnims.EditTae(File.ReadAllBytes(Path.Combine(ds2Data, "timeact", "chr", $"{taeT}_{kind}.tae")), anims, gameplay: kind == "pl");
            res.Files[$"timeact/chr/{taeN}_{kind}.tae"] = bytes;
            res.Report.Add($"{taeN}_{kind}.tae (from {taeT}): {rep}");
        }
        res.Files[$"sound/frpg2_{animChr}.bnd"] = File.ReadAllBytes(Path.Combine(ds2Data, "sound", $"frpg2_{t}.bnd"));

        // ---- model archive: the template's layout with DS1 content
        var bnd = BND4.Read(Path.Combine(ds2Data, "model", "chr", t + ".bnd"));
        var templateFlv = FLVER2.Read(bnd.Files.First(f => f.Name.EndsWith($"{t}.flv", StringComparison.OrdinalIgnoreCase)).Bytes);
        var model = Ds1RigModel.Build(ds1Flver, templateFlv, anims.Rig, anims.Ds1Names, o, t, n);
        res.Model = model;
        res.Report.AddRange(model.Report);
        byte[] flv = model.Flver.Write();
        var templateRagdoll = new HkPackfile(bnd.Files.First(f => f.Name.EndsWith("_Ragdoll.hkx", StringComparison.OrdinalIgnoreCase)).Bytes);
        var (rag, ragPwv, ragRep) = Ds1RigModel.Ragdoll(Ds1File(".hkx"), Ds1File(".hkxpwv"), templateRagdoll, anims.Rig, anims.Ds1Names);
        res.Report.AddRange(ragRep);
        bnd.Files.RemoveAll(f => Path.GetFileName(f.Name).Contains("_Cloth", StringComparison.OrdinalIgnoreCase));
        foreach (var f in bnd.Files)
        {
            string name = Path.GetFileName(f.Name);
            if (name.EndsWith(".flv", StringComparison.OrdinalIgnoreCase)) f.Bytes = flv;
            else if (name.EndsWith(".acb", StringComparison.OrdinalIgnoreCase)) f.Bytes = ChrPorter.RewriteAcb(f.Bytes, t, n, false);
            else if (name.EndsWith("_Ragdoll.hkx", StringComparison.OrdinalIgnoreCase)) f.Bytes = rag;
            else if (name.EndsWith("_Ragdoll.hkxpwv", StringComparison.OrdinalIgnoreCase)) f.Bytes = ragPwv;
            else if (name.EndsWith(".flvpwv", StringComparison.OrdinalIgnoreCase)) f.Bytes = model.Flvpwv;
            else f.Bytes = ChrPorter.ReplaceAscii(f.Bytes, t, n);
            f.Name = f.Name.Replace(t, n);
        }
        res.Files[$"model/chr/{n}.bnd"] = bnd.Write();
        var ds1Tex = ChrPorter.LoadDs1Textures(dsrRoot, o);
        var missing = model.TexUse.Values.Where(x => !ds1Tex.ContainsKey(x)).Distinct().ToList();
        if (missing.Count > 0) throw new InvalidDataException($"{o.Ds1Chr}: DS1 textures not found: {string.Join(", ", missing)}");
        res.Files[$"model/chr/{n}.texbnd"] = ChrPorter.WriteTexbnd(ds2Data, t, n, o, model.TexUse, [], ds1Tex);
        res.Report.Add($"textures: " + string.Join(", ", model.TexUse.Select(kv => $"{kv.Key}←{kv.Value}")));
        return res;
    }
}

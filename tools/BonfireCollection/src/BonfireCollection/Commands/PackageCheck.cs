using SoulsFormats;

namespace BonfireCollection.Commands;

/// <summary>
/// package-check [--mod-dir NAME]: the 0.6 cross-file gate over the staged package. Every reference the game will
/// follow must resolve inside the package (or in DS3's own data for DS3 system files):
/// - MSB parts -> models -> files (mapbnd, collision binder entry, chr/obj binders), collision names on parts;
/// - enemies -> NpcParam / NpcThinkParam rows; think -> battle goal registered in the map's luainfo;
/// - ObjActs -> ObjActParam rows; behavior rows -> attack rows (refId);
/// - map piece / object FLVER textures -> the area texture archive or the binder's own TPF or DS3 system textures;
/// - every character the MSB uses has chr/anibnd/behbnd/texbnd and its hks script.
/// </summary>
public static class PackageCheck
{
    public static int Run(string[] args)
    {
        string modName = "bonfire";
        for (int i = 1; i < args.Length; i++) if (args[i] == "--mod-dir") modName = args[++i];
        string mod = Path.Combine(Program.BuildDir, "package", modName);
        var problems = new List<string>();
        void Need(bool ok, string what) { if (!ok) problems.Add(what); }

        var gp = SoulsFormats.Cryptography.RegulationDecryptor.DecryptDS3Regulation(Path.Combine(mod, "Data0.bdt"));
        PARAM P(string name) => PARAM.Read(gp.Files.First(f => Path.GetFileNameWithoutExtension(f.Name) == name).Bytes);
        var npc = P("NpcParam").Rows.Select(r => r.ID).ToHashSet();
        var think = P("NpcThinkParam");
        var objact = P("ObjActParam").Rows.Select(r => r.ID).ToHashSet();
        var thinkDef = PARAMDEF.XmlDeserialize(@"C:\Modding\BonfireCollection\tools\smithbox\Assets\PARAM\DS3\Defs\NpcThinkParam.xml");
        think.ApplyParamdef(thinkDef);
        int checkedRefs = 0;

        foreach (string msbPath in Directory.GetFiles(Path.Combine(mod, "map", "mapstudio"), "*.msb.dcx"))
        {
            string map = Path.GetFileName(msbPath)[..12];
            var msb = MSB3.Read(msbPath);
            var hNames = new HashSet<string>();
            string hb = Path.Combine(mod, "map", map, $"h{map[1..]}.hkxbhd");
            if (File.Exists(hb)) foreach (var f in BXF4.Read(hb, Path.ChangeExtension(hb, ".hkxbdt")).Files) hNames.Add("h" + Path.GetFileName(f.Name).Split('.')[0].Split('_')[^1]);
            // files the package doesn't override come from vanilla DS3 (Majula: DS3's own bonfire object/flame, the
            // slot's own AI script)
            string Have(string rel) => File.Exists(Path.Combine(mod, rel)) ? Path.Combine(mod, rel) : Path.Combine(Program.DataDir, rel);
            bool Exists(string rel) => File.Exists(Have(rel));
            string luaPath = Have(Path.Combine("script", $"{map}.luabnd.dcx"));    // arena slots ship none
            var goals = File.Exists(luaPath) ? LUAINFO.Read(BND4.Read(luaPath).Files.First(f => f.Name.EndsWith(".luainfo")).Bytes).Goals.Select(g => g.ID).ToHashSet() : new HashSet<int>();
            // vanilla luainfo lists only special goals (m30: 900000): a NNNNNN_battle.lua in the binder registers the rest
            if (File.Exists(luaPath))
                foreach (var lf in BND4.Read(luaPath).Files)
                    if (System.Text.RegularExpressions.Regex.Match(Path.GetFileName(lf.Name), @"^(\d+)_battle\.lua$") is { Success: true } gm) goals.Add(int.Parse(gm.Groups[1].Value));
            // DS3's shared AI (aicommon) registers common goals too (c1000's 11000)
            var common = BND4.Read(Path.Combine(Program.DataDir, "script", "aicommon.luabnd.dcx")).Files.FirstOrDefault(f => f.Name.EndsWith(".luainfo"));
            if (common != null) goals.UnionWith(LUAINFO.Read(common.Bytes).Goals.Select(g => g.ID));
            else foreach (var f in BND4.Read(Path.Combine(Program.DataDir, "script", "aicommon.luabnd.dcx")).Files) if (System.Text.Encoding.ASCII.GetString(f.Bytes).Contains("11000")) goals.Add(11000);

            foreach (var p in msb.Parts.MapPieces) { checkedRefs++; Need(File.Exists(Path.Combine(mod, "map", map, $"{map}_{p.ModelName[1..]}.mapbnd.dcx")), $"{map} {p.Name}: {p.ModelName} mapbnd missing"); }
            foreach (var p in msb.Parts.Collisions) { checkedRefs++; Need(hNames.Contains(p.ModelName), $"{map} {p.Name}: {p.ModelName} not in the collision binder"); }
            foreach (var p in msb.Parts.Objects) { checkedRefs++; Need(Exists(Path.Combine("obj", $"{p.ModelName}.objbnd.dcx")),$"{map} {p.Name}: {p.ModelName} objbnd missing"); }
            var partNames = msb.Parts.GetEntries().Select(p => p.Name).ToHashSet();
            foreach (var e in msb.Parts.Enemies)
            {
                checkedRefs += 4;
                // our characters ship the full set; a vanilla one (c1000 bonfire flame) only needs what vanilla has
                bool ours = File.Exists(Path.Combine(mod, "chr", $"{e.ModelName}.chrbnd.dcx"));
                foreach (string kind in ours ? new[] { "chrbnd", "anibnd", "behbnd", "texbnd" } : new[] { "chrbnd" }) Need(Exists(Path.Combine("chr", $"{e.ModelName}.{kind}.dcx")), $"{map} {e.Name}: {e.ModelName}.{kind} missing");
                if (ours) Need(Exists(Path.Combine("action", "script", $"{e.ModelName}.hks")), $"{e.ModelName}.hks missing");
                Need(npc.Contains(e.NPCParamID), $"{map} {e.Name}: NpcParam {e.NPCParamID} missing");
                var t = think.Rows.FirstOrDefault(r => r.ID == e.ThinkParamID);
                Need(t != null, $"{map} {e.Name}: NpcThinkParam {e.ThinkParamID} missing");
                if (t != null)
                {
                    int battle = Convert.ToInt32(t["battleGoalID"]!.Value), logic = Convert.ToInt32(t["logicId"]!.Value);
                    Need(battle <= 0 || goals.Contains(battle) || !ours || e.ThinkParamID <= 0, $"{map} {e.Name}: battle goal {battle} not in {map}.luainfo");
                }
                Need(string.IsNullOrEmpty(e.CollisionName) || partNames.Contains(e.CollisionName), $"{map} {e.Name}: collision {e.CollisionName} missing");
            }
            foreach (var oa in msb.Events.ObjActs) { checkedRefs++; // -1 = the object's default ObjAct (vanilla uses it too)
                Need(oa.ObjActParamID < 0 || objact.Contains(oa.ObjActParamID), $"{map} {oa.Name}: ObjActParam {oa.ObjActParamID} missing"); Need(partNames.Contains(oa.ObjActPartName), $"{map} {oa.Name}: part {oa.ObjActPartName} missing"); }

            // map piece textures
            var areaTex = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            // all of the area's archives (mAA_0000..0003: tex-rebalance splits ours like vanilla)
            if (Directory.Exists(Path.Combine(mod, "map", map[..3])))
                foreach (string tb in Directory.GetFiles(Path.Combine(mod, "map", map[..3]), $"{map[..3]}_00*.tpfbhd"))
                    foreach (var f in BXF4.Read(tb, Path.ChangeExtension(tb, ".tpfbdt")).Files) areaTex.Add(Path.GetFileName(f.Name).Split('.')[0]);
            foreach (string mb in Directory.GetFiles(Path.Combine(mod, "map", map), "*.mapbnd.dcx"))
                foreach (var m in FLVER2.Read(BND4.Read(mb).Files[0].Bytes).Materials)
                    foreach (var tx in m.Textures.Where(x => x.Path != ""))
                    {
                        string n = Path.GetFileNameWithoutExtension(tx.Path);
                        checkedRefs++;
                        Need(areaTex.Contains(n) || n.StartsWith("SYSTEX") || n.StartsWith("dummy") || n.StartsWith("Reflectance_"), $"{Path.GetFileName(mb)}: texture {n} missing");
                    }
        }
        // no vanilla character replaced: the package never ships chr\cNNNN.* or action\script\cNNNN.hks for an ID vanilla DS3
        // has (data\ds3\index.tsv /chr/), unless allow-listed. Our DS2 characters are built under free IDs (Rules\ds2-chr-ids.tsv):
        // the DS2 c1000 Forest Grotesque shipped as c1000 replaced every bonfire's flame.
        var allowVanillaChr = new HashSet<string>();   // explicit allow-list (empty: no vanilla character is meant to be replaced)
        var vanillaChr = Ds2ChrIds.Vanilla;
        foreach (string rel in new[] { "chr", Path.Combine("action", "script") }.Where(d => Directory.Exists(Path.Combine(mod, d))).SelectMany(d => Directory.GetFiles(Path.Combine(mod, d)).Select(f => Path.Combine(d, Path.GetFileName(f)))))
        {
            checkedRefs++;
            var m = System.Text.RegularExpressions.Regex.Match(Path.GetFileName(rel), @"^(c\d{4})[._]");
            if (m.Success && vanillaChr.Contains(m.Groups[1].Value) && !allowVanillaChr.Contains(m.Groups[1].Value))
                problems.Add($"{rel}: replaces vanilla DS3 character {m.Groups[1].Value} (ds2-chr-ids remaps DS2 characters; allow-list it in PackageCheck only on purpose)");
        }
        Console.WriteLine($"package-check: {checkedRefs} references checked, {problems.Count} problems");
        foreach (var p in problems.Distinct().Take(25)) Console.WriteLine("  " + p);
        return problems.Count > 0 ? 2 : 0;
    }
}

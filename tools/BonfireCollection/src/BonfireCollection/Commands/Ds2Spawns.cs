using Lordran.Tools.Formats;

namespace BonfireCollection.Commands;

/// <summary>
/// ds2-spawns mAA_BB_00_00: a DS2 map's characters as rows for Rules\ds2-npcs.tsv / ds2-enemies.tsv (printed, not
/// written). Most DS2 maps ship no GeneratorParam_MAP (Majula does), so GeneratorLocation_MAP rows (position, yaw) are
/// matched to GeneratorRegistParam_MAP rows (EnemyId -> chr cNNNN = EnemyId / 100, startUpStateType) by their
/// community name, in id order (DS2 keeps one generator per story state: Strowen x3 -> only the first is kept for an
/// NPC, and of an NPC's models the lowest id; every enemy generator is kept). NPC = chr c7000-c7999 (DS2's human NPC range), friendly NpcParam 25000; others
/// hostile 110000; ThinkParam 0 (no AI yet), TalkID 0. Phantoms, the start-sequence player and invader rows are left out.
/// </summary>
public static class Ds2Spawns
{
    public static int Run(string[] args)
    {
        string map = args[1];
        var ds2 = ParamStore.LoadDs2(ExtractDs2.DefaultGame, Ds2Collision.DefaultData);
        var loc = ds2.Params[$"generatorlocation_{map}"];
        // SotFS's regulation overrides some maps' generator params; the rest (the Forest) are loose files in param\
        SoulsFormats.PARAM? Load(string name, string def)
        {
            if (ds2.Params.TryGetValue(name, out var p)) return p;
            string path = Path.Combine(Ds2Collision.DefaultData, "param", name + ".param");
            if (!File.Exists(path)) return null;
            var lp = SoulsFormats.PARAM.Read(path);
            // loose files are the original DS2 layout: try its paramdef, then SotFS's
            foreach (string game in new[] { "DS2", "DS2S" })
            {
                string dp = Path.Combine(ParamStore.SmithboxParams, game, "Defs", def + ".xml");
                try { if (File.Exists(dp)) { lp = SoulsFormats.PARAM.Read(path); lp.ApplyParamdef(SoulsFormats.PARAMDEF.XmlDeserialize(dp)); return lp; } }
                catch (InvalidDataException) { }
            }
            // neither layout fits the original files: a minimal paramdef with just the fields we read (EnemyId first in
            // a regist row; GeneratorRegistParam at +8 in a generator row) and the rest as padding
            var raw = SoulsFormats.PARAM.Read(path);
            var md = new SoulsFormats.PARAMDEF { ParamType = raw.ParamType, Fields = new() };
            int used = 0;
            void F(SoulsFormats.PARAMDEF.DefType t, string n, int size) { md.Fields.Add(new SoulsFormats.PARAMDEF.Field(md, t, n)); used += size; }
            if (def == "GENERATOR_PARAM") { for (int i = 0; i < 4; i++) F(SoulsFormats.PARAMDEF.DefType.u8, $"b{i}", 1); F(SoulsFormats.PARAMDEF.DefType.u32, "respawnDisableFlag", 4); F(SoulsFormats.PARAMDEF.DefType.s32, "GeneratorRegistParam", 4); }
            else { F(SoulsFormats.PARAMDEF.DefType.s32, "EnemyId", 4); F(SoulsFormats.PARAMDEF.DefType.s32, "HighLogicId", 4); F(SoulsFormats.PARAMDEF.DefType.s32, "LowLogicId", 4); F(SoulsFormats.PARAMDEF.DefType.u8, "startUpStateType", 1); }
            var pad = new SoulsFormats.PARAMDEF.Field(md, SoulsFormats.PARAMDEF.DefType.dummy8, "rest") { ArrayLength = (int)raw.DetectedSize - used };
            md.Fields.Add(pad);
            raw.ApplyParamdef(md);
            return raw;
        }
        var reg = Load($"generatorregistparam_{map}", "GENERATOR_REGIST_PARAM") ?? ds2.Params["EnemyParam"];
        string regParam = reg == ds2.Params["EnemyParam"] ? "EnemyParam" : $"generatorregistparam_{map}";
        // GeneratorParam_MAP (same row id as the location) names the regist row exactly: preferred over name matching
        var gen = Load($"generatorparam_{map}", "GENERATOR_PARAM");
        // community names read "[GEN:15] Milibeth" / "[REG:72300000] Milibeth": the text after the tag is the key
        string Name(string param, int id) { string n = ds2.RowName(param, id) ?? ""; int b = n.IndexOf("] "); return b >= 0 ? n[(b + 2)..] : n; }
        var regByName = reg.Rows.OrderBy(r => r.ID).GroupBy(r => Name(regParam, r.ID)).ToDictionary(g => g.Key, g => g.ToList());
        var used = new Dictionary<string, int>();
        var npcSeen = new HashSet<string>();
        var aiRules = File.ReadLines(Path.Combine(AppContext.BaseDirectory, "Rules", "ds2-enemy-ai.tsv")).Where(x => x.Length > 0 && !x.StartsWith('#')).Select(x => x.Split('\t')).ToList();
        var chrMasks = File.Exists(Path.Combine(AppContext.BaseDirectory, "Rules", "ds2-chr-masks.tsv"))
            ? File.ReadLines(Path.Combine(AppContext.BaseDirectory, "Rules", "ds2-chr-masks.tsv")).Where(x => x.Length > 0 && !x.StartsWith('#')).Select(x => x.Split('\t')).ToDictionary(x => (x[0], int.Parse(x[1])), x => int.Parse(x[2]))
            : new();
        // NpcParam variants (DS3 AI template + weapon masks), stable across runs: Rules\ds2-npc-variants.tsv
        string variantPath = Path.Combine(AppContext.BaseDirectory, "Rules", "ds2-npc-variants.tsv");
        var variants = File.Exists(variantPath) ? File.ReadLines(variantPath).Where(x => x.Length > 0 && !x.StartsWith('#')).Select(x => x.Split('\t')).ToDictionary(x => x[1], x => int.Parse(x[0])) : new Dictionary<string, int>();
        var npcRows = new List<(string Name, string Chr, string Row)>(); var enemies = new List<string>();
        foreach (var l in loc.Rows.OrderBy(r => r.ID))
        {
            string name = Name($"generatorlocation_{map}", l.ID);
            if (name.Contains("Phantom") || name.Contains("Start Sequence") || name.Contains("Foreign")) continue;
            SoulsFormats.PARAM.Row? r = null;
            if (gen?[l.ID] is { } g && reg[Convert.ToInt32(g["GeneratorRegistParam"]!.Value)] is { } byGen) r = byGen;
            else if (name != "" && regByName.TryGetValue(name, out var regs)) { int n = used.GetValueOrDefault(name); used[name] = n + 1; r = regs[Math.Min(n, regs.Count - 1)]; }
            if (r == null) continue;
            if (name == "") name = ds2.RowName("EnemyParam", Convert.ToInt32(r["EnemyId"]!.Value)) is { Length: > 0 } en ? en[(en.IndexOf("] ") + 1)..].Trim() : $"gen {l.ID}";
            int enemy = regParam == "EnemyParam" ? Convert.ToInt32(r["modelId"]!.Value) * 100 : Convert.ToInt32(r["EnemyId"]!.Value);
            if (enemy <= 0) continue;
            string chr = $"c{enemy / 100:0000}";
            bool npc = enemy / 100 is >= 7000 and < 8000;
            if (npc && !npcSeen.Add(name + chr)) continue;
            float F(string f) => Convert.ToSingle(l[f]!.Value);
            // enemies: the DS3 AI that fights like this DS2 variant (Rules\ds2-enemy-ai.tsv, by EnemyParam name)
            string variant = ds2.RowName("EnemyParam", enemy) ?? "";
            var ai = aiRules.FirstOrDefault(a => System.Text.RegularExpressions.Regex.IsMatch(variant, a[0]));
            string npcParam = npc ? "25000" : ai?[1] ?? "110000", think = npc ? "0" : ai?[2] ?? "110000";
            // its weapons: EnemyParam defaultEquipWeapon -> equipWeaponAId0N -> EnemyEquipWeaponParam cullingId00/01 ->
            // the display masks ds2-chr-masks gave those parts; the NpcParam becomes a variant row with those masks on
            if (!npc && ds2.Params["EnemyParam"][enemy] is { } ep)
            {
                int dflt = Convert.ToInt32(ep["defaultEquipWeapon"]!.Value);
                var masks = new SortedSet<int>();
                if (dflt is >= 0 and <= 5 && ds2.Params["EnemyEquipWeaponParam"][Convert.ToInt32(ep[$"equipWeaponAId0{dflt}"]!.Value)] is { } eq)
                    foreach (string cf in new[] { "cullingId00", "cullingId01" })
                        if (Convert.ToInt32(eq[cf]!.Value) is >= 0 and var cull && chrMasks.TryGetValue((chr, cull), out int mk)) masks.Add(mk);
                if (masks.Count > 0)
                {
                    string key = $"{npcParam}:{string.Join(",", masks)}";
                    if (!variants.TryGetValue(key, out int vid)) { vid = 5390000 + variants.Count * 10; variants[key] = vid; }
                    npcParam = vid.ToString();
                }
            }
            string row = $"{map}\t{Ds2ChrIds.ToDs3(chr)}\t{name}{(npc ? "" : $" gen {l.ID}")}\t{F("PositionX"):0.####}\t{F("PositionY"):0.####}\t{F("PositionZ"):0.####}\t{F("RotationY"):0.####}\t{npcParam}\t{think}\t0\t{(r.Cells.Any(x => x.Def.InternalName == "startUpStateType") ? r["startUpStateType"]!.Value : 0)}\t{(r.Cells.Any(x => x.Def.InternalName == "HighLogicId") ? r["HighLogicId"]!.Value : 0)}\t{enemy}";
            if (npc) npcRows.Add((name, chr, row)); else enemies.Add(row);
        }
        // an NPC with several models (Strowen c7050 / c7055: story states) keeps its base model, the lowest id
        var vlines = new List<string> { "# DS3 NpcParam variant rows for DS2 enemies (ds2-spawns; created by ds2-npc-variants): a copy of the AI template row with display masks on", "# id\ttemplate:masks" };
        vlines.AddRange(variants.OrderBy(v => v.Value).Select(v => $"{v.Value}\t{v.Key}"));
        File.WriteAllLines(variantPath, vlines);
        File.WriteAllLines(@"C:\Modding\BonfireCollection\src\BonfireCollection\Rules\ds2-npc-variants.tsv", vlines);
        Console.WriteLine("# NPCs (Rules\\ds2-npcs.tsv)");
        foreach (var g in npcRows.GroupBy(x => x.Name)) Console.WriteLine(g.OrderBy(x => x.Chr).First().Row);
        Console.WriteLine("# enemies (Rules\\ds2-enemies.tsv)");
        enemies.ForEach(Console.WriteLine);
        return 0;
    }
}

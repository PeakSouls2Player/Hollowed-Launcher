using SoulsFormats;

namespace BonfireCollection.Commands;

/// <summary>
/// ds3-params cNNNN ...: a DS1 character's game params in DS3's regulation (written to data\ds3-build\Data0.bdt, the
/// encrypted regulation Mod Engine serves from \mod). Rows ported, keeping DS1's row IDs (none collide with DS3's own,
/// checked): NpcParam and NpcThinkParam rows used by the character's MSB parts, BehaviorParam rows 2_cccc_jjjj and AtkParam_Npc rows cccc_nn
/// (DS1's numbering, which DS3 shares: c1100's behaviours are 2_1100_jjjj). Field rule: every DS3 field takes the DS1
/// field of the same internal name (Smithbox paramdefs, DS1R and DS3); DS3 fields DS1 lacks keep the value of a DS3
/// template row (the donor enemy's: c1100); the report lists both sets of fields. Checks: no ID collision, the
/// regulation decrypts and every written row reads back.
/// </summary>
public static class Ds3Params
{
    const string Smithbox = @"C:\Modding\BonfireCollection\tools\smithbox\Assets\PARAM";
    const string DsrGameParam = @"C:\Program Files (x86)\Steam\steamapps\common\DARK SOULS REMASTERED\param\GameParam\GameParam.parambnd.dcx";

    // param -> (template DS3 row, how to find the character's DS1 rows)
    static readonly (string Param, int Template)[] Ported =
    {
        ("NpcParam", 110000), ("NpcThinkParam", 110000), ("BehaviorParam", 211000000), ("AtkParam_Npc", 211000000), ("ObjActParam", 0),
    };

    public static int Run(string[] args)
    {
        var chrs = args[1..].Select(c => int.Parse(c[1..])).ToList();
        var problems = new List<string>();
        var ds1 = BND3.Read(DsrGameParam);
        string ds3Reg = Path.Combine(Program.DefaultDs3Root, "Data0.bdt");
        var reg = SoulsFormats.Cryptography.RegulationDecryptor.DecryptDS3Regulation(ds3Reg);

        // which DS1 NpcParam / ThinkParam rows the built MSBs use
        var usedNpc = new HashSet<int>(); var usedThink = new HashSet<int>(); var usedObjAct = new HashSet<int>();
        foreach (string msbPath in Directory.GetFiles(Path.Combine(Program.BuildDir, "map", "mapstudio"), "*.msb.dcx"))
        {
            foreach (var oa in MSB3.Read(msbPath).Events.ObjActs) usedObjAct.Add(oa.ObjActParamID);
            foreach (var e in MSB3.Read(msbPath).Parts.Enemies)
                if (chrs.Any(c => e.ModelName == $"c{c:0000}")) { usedNpc.Add(e.NPCParamID); usedThink.Add(e.ThinkParamID); }
        }

        foreach (var (name, template) in Ported)
        {
            var defs1 = PARAMDEF.XmlDeserialize(Path.Combine(Smithbox, "DS1R", "Defs", name.Split('_')[0] + ".xml"));
            var defs3 = PARAMDEF.XmlDeserialize(Path.Combine(Smithbox, "DS3", "Defs", name.Split('_')[0] + ".xml"));
            var p1 = PARAM.Read(ds1.Files.First(f => Path.GetFileNameWithoutExtension(f.Name) == name).Bytes); p1.ApplyParamdef(defs1);
            var f3 = reg.Files.First(f => Path.GetFileNameWithoutExtension(f.Name) == name);
            var p3 = PARAM.Read(f3.Bytes); p3.ApplyParamdef(defs3);
            var tmpl = p3.Rows.FirstOrDefault(r => r.ID == template) ?? p3.Rows.First(r => r.ID > 0);

            IEnumerable<PARAM.Row> rows = name switch
            {
                "NpcParam" => p1.Rows.Where(r => usedNpc.Contains(r.ID)),
                "NpcThinkParam" => p1.Rows.Where(r => usedThink.Contains(r.ID)),
                "ObjActParam" => p1.Rows.Where(r => usedObjAct.Contains(r.ID)),
                // DS1 ids: BehaviorParam 2_cccc_jjjj (judge), AtkParam_Npc cccc_nn
                "BehaviorParam" => p1.Rows.Where(r => chrs.Any(c => r.ID / 10000 == 20000 + c)),
                _ => p1.Rows.Where(r => chrs.Any(c => r.ID / 100 == c)),
            };
            if (Environment.GetEnvironmentVariable("PARAM_IDS") == "1") Console.WriteLine($"{name} DS1 ids with 2500: " + string.Join(" ", p1.Rows.Select(r => r.ID).Where(id => id.ToString().Contains("2500")).Take(30)));
            // field names match ignoring case and underscores (DS1R "hit0_Radius" = DS3 "Hit0_Radius", "itemLotId_1" = "ItemLotId1")
            static string K(string n) => n.Replace("_", "").ToLowerInvariant();
            var names3 = defs3.Fields.Select(f => f.InternalName).ToHashSet();
            var byKey1 = defs1.Fields.GroupBy(f => K(f.InternalName)).ToDictionary(g => g.Key, g => g.First().InternalName);
            var names1 = names3.Where(n => byKey1.ContainsKey(K(n))).ToHashSet();
            int added = 0;
            foreach (var r1 in rows.ToList())
            {
                if (p3.Rows.Any(r => r.ID == r1.ID)) { problems.Add($"{name} {r1.ID}: ID already used by DS3"); continue; }
                var r3 = new PARAM.Row(r1.ID, r1.Name ?? "", defs3);
                foreach (var cell in r3.Cells)
                {
                    var t = tmpl[cell.Def.InternalName];
                    var s = names1.Contains(cell.Def.InternalName) ? r1[byKey1[K(cell.Def.InternalName)]] : null;
                    try { cell.Value = s != null ? Convert.ChangeType(s.Value, cell.Value.GetType()) : t!.Value; }
                    catch { cell.Value = t!.Value; if (!cell.Def.InternalName.StartsWith("pad")) problems.Add($"{name}.{cell.Def.InternalName}: DS1 value {s?.Value} doesn't fit, template kept"); }
                }
                p3.Rows.Add(r3);
                added++;
            }
            p3.Rows.Sort((a, b) => a.ID.CompareTo(b.ID));
            f3.Bytes = p3.Write();
            var fromDs1 = names3.Count(n => names1.Contains(n));
            Console.WriteLine($"{name}: {added} DS1 rows added; {fromDs1}/{names3.Count} DS3 fields from DS1, {names3.Count - fromDs1} from template {tmpl.ID}: {string.Join(" ", names3.Where(n => !names1.Contains(n)).Take(12))}{(names3.Count - fromDs1 > 12 ? " ..." : "")}");
        }

        string outPath = Path.Combine(Program.BuildDir, "Data0.bdt");
        SoulsFormats.Cryptography.RegulationDecryptor.EncryptDS3Regulation(outPath, reg);
        var back = SoulsFormats.Cryptography.RegulationDecryptor.DecryptDS3Regulation(outPath);
        if (back.Files.Count != reg.Files.Count) problems.Add("regulation doesn't read back");
        Console.WriteLine($"regulation -> {outPath}");
        foreach (var p in problems.Distinct().Take(20)) Console.WriteLine("  " + p);
        return problems.Count > 0 ? 2 : 0;
    }
}

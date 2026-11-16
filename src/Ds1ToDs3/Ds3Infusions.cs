using SoulsFormats;
using static GearPort.Cells;

namespace GearPort.Ds1ToDs3;

/// <summary>
/// ds3-infusions --build DIR [--gear-ports FILE] [--apply 1] [--table FILE] (2026-11-10, Michael: infusions carry across
/// games): gives the ported weapons in the live DS3 build (Bonfire's data\ds3-build) DS3's infusion rows, so the
/// Blacksmith infuses them and a weapon infused in another game arrives infused.
/// <list type="bullet">
/// <item>Which rows: every mod base row (id ending 0000) of GearPort's DS1 block (<see cref="Ids.InWeapons"/>) and of
/// Bonfire's DS2 block (40M-59.99M) that reinforces to +10 (regular weapons; +5 uniques and boss weapons stay without, as
/// in DS3) and has no infused row yet.</item>
/// <item>Template: the DS3 row the port was cloned from (gear-ports.tsv, column template) when that row has infused rows;
/// else the vanilla base row with infused rows of the same weaponCategory (and wepmotionCategory when one exists) nearest
/// in physical attack. No template = no infusion (DS3 bows, crossbows and catalysts take none either).</item>
/// <item>Each infused row k (id + 100·k) is a clone of OUR base row (model, moveset, hitboxes, art, status and every port
/// fix stay); the fields in which the template's infused row k differs from the template's base row are then applied:
/// attack and scaling as ours × the template's infused/base ratio (an element the infusion adds: the template's infused
/// value × our/the template's physical attack), originEquipWep* remapped into our family, every other differing field
/// (reinforceTypeId, materialSetId, on-hit and resident SpEffects of Poison/Blood/Simple/Blessed …) the template's.</item>
/// <item>The base row takes the template's disableGemAttr; names "Heavy X" … go into FMG 11 of the msgbnd holding X.</item>
/// </list>
/// Without --apply 1 nothing is written (report only). --table (default OUT/ds3-mod-infusions.tsv) lists every mod base row
/// of the build and the infusion indices it holds after the run: DSCollection's data/ref/ds3-mod-infusions.tsv.
/// Backup: BUILD\..\ds3-build-backup-before-infusions-YYYYMMDD-HHmm (Data0.bdt + msgbnds).
/// </summary>
public static class Infusions
{
    static readonly string[] AtkFields =
        ["atkBasePhysics", "atkBaseMagic", "atkBaseFire", "atkBaseThunder", "atkBaseDark", "atkBaseStamina",
         "correctStrength", "correctAgility", "corretMagic", "corretFaith", "correctLuck"];
    static readonly string[] KeepOurs = ["equipModelId", "weight", "durability", "durabilityMax", "durailityMax", "iconId", "sortId",
        "properStrength", "properAgility", "properMagic", "properFaith", "properLuck", "spAtkCategory", "wepmotionCategory",
        "behaviorVariationId", "disableGemAttr"];
    static readonly string[] Prefix =
        ["", "Heavy", "Sharp", "Refined", "Simple", "Crystal", "Fire", "Chaos", "Lightning", "Deep", "Dark", "Poison", "Blood", "Raw", "Blessed", "Hollow"];

    public static bool InBonfireDs2(int id) => id >= 40_000_000 && id < 60_000_000;

    public static int Run()
    {
        if (!Program.Paths.TryGetValue("build", out string? build) || !File.Exists(Path.Combine(build, "Data0.bdt")))
        { Console.Error.WriteLine("ds3-infusions needs --build DIR (ds3-build with Data0.bdt)"); return 1; }
        bool apply = Program.Paths.GetValueOrDefault("apply") == "1";
        string outFile = Program.Paths.GetValueOrDefault("table", Path.Combine(Program.Paths.GetValueOrDefault("out", "out"), "ds3-mod-infusions.tsv"));
        string Dst(params string[] p) => Path.Combine([build, .. p]);
        string[] msgs = Directory.Exists(Dst("msg", "engus")) ? Directory.GetFiles(Dst("msg", "engus"), "item*.msgbnd.dcx").Select(Path.GetFileName).ToArray()! : [];

        var portTemplate = new Dictionary<int, int>();
        if (Program.Paths.TryGetValue("gear-ports", out string? gp) && File.Exists(gp))
            foreach (var l in File.ReadLines(gp).Where(l => l.StartsWith("ds3\t")))
            {
                var c = l.Split('\t');
                if (c.Length >= 8 && c[3] != "armor" && int.TryParse(c[1], out int id) && int.TryParse(c[7], out int t) && t > 0) portTemplate[id] = t;
            }

        var reg = new Ds3Regulation(Dst("Data0.bdt"));
        var w = reg["EquipParamWeapon"];
        var reinforce = reg["ReinforceParamWeapon"].Rows.Select(r => r.ID).ToHashSet();
        int MaxLevel(PARAM.Row r) { int t = I(r, "reinforceTypeId"), l = 0; while (l < 15 && reinforce.Contains(t + l + 1)) l++; return l; }
        var byId = w.Rows.ToDictionary(r => r.ID);
        bool IsMod(int id) => Ids.InWeapons(id) || InBonfireDs2(id);
        List<int> InfusedOf(int b) => Enumerable.Range(1, 15).Where(k => byId.ContainsKey(b + 100 * k)).ToList();

        var vanillaInfusable = w.Rows.Where(r => r.ID % 10000 == 0 && !IsMod(r.ID) && InfusedOf(r.ID).Count > 0).ToList();
        PARAM.Row? Template(PARAM.Row ours)
        {
            if (portTemplate.TryGetValue(ours.ID, out int t) && byId.TryGetValue(t - t % 10000, out var pt) && InfusedOf(pt.ID).Count > 0) return pt;
            var same = vanillaInfusable.Where(r => I(r, "weaponCategory") == I(ours, "weaponCategory")).ToList();
            if (same.Count == 0) return null;
            var motion = same.Where(r => I(r, "wepmotionCategory") == I(ours, "wepmotionCategory")).ToList();
            return (motion.Count > 0 ? motion : same).OrderBy(r => Math.Abs(Get(r, "atkBasePhysics") - Get(ours, "atkBasePhysics"))).ThenBy(r => r.ID).First();
        }

        var text3 = ItemText.FromBinders(msgs.Select(m => Dst("msg", "engus", m)).Where(File.Exists).ToArray());
        var log = new List<string> { "baseId\tsource\tname\tmax\ttemplate\tresult" };
        var newRows = new List<PARAM.Row>();
        var names = new List<(int Id, string Text, int BaseId)>();
        int ported = 0, gemFixed = 0;
        bool changedOnly = false;
        foreach (var ours in w.Rows.Where(r => r.ID % 10000 == 0 && IsMod(r.ID)).ToList())
        {
            string src = Ids.InWeapons(ours.ID) ? "gearport" : "bonfire";
            string name = text3.Get(11, ours.ID);
            int max = MaxLevel(ours);
            void Log(string tpl, string res) => log.Add($"{ours.ID}\t{src}\t{name}\t{max}\t{tpl}\t{res}");
            if (InfusedOf(ours.ID) is { Count: > 0 } existing)
            {
                // runs before 2026-11-10 05Z left disableGemAttr 1 on the infused rows: they take the base's (the template's)
                int fixedRows = 0;
                foreach (int k in existing)
                {
                    if (byId[ours.ID + 100 * k] is var r && I(r, "disableGemAttr") != I(ours, "disableGemAttr")) { if (apply) Set(r, "disableGemAttr", I(ours, "disableGemAttr")); fixedRows++; }
                    if (name.Length > 0 && Ids.InWeapons(ours.ID) | InBonfireDs2(ours.ID)) names.Add((ours.ID + 100 * k, $"{Prefix[k]} {name}", ours.ID));
                }
                if (fixedRows > 0) { gemFixed += fixedRows; changedOnly = true; }
                Log("-", $"has infused rows{(fixedRows > 0 ? $"; disableGemAttr fixed on {fixedRows}" : "")}");
                continue;
            }
            if (max != 10) { Log("-", $"+{max} weapon: no infusion (DS3 uniques)"); continue; }
            var t = Template(ours);
            if (t == null) { Log("-", $"no infusable DS3 row of weaponCategory {I(ours, "weaponCategory")}"); continue; }
            var ks = InfusedOf(t.ID);
            foreach (int k in ks)
            {
                var ti = byId[t.ID + 100 * k];
                var ri = Clone(w, ours, ours.ID + 100 * k, $"{Prefix[k]} {name}".Trim());
                foreach (var cell in ti.Cells)
                {
                    string f = cell.Def.InternalName;
                    if (Equals(cell.Value, t[f]!.Value) || KeepOurs.Contains(f)) continue;
                    if (f.StartsWith("originEquipWep"))
                    {
                        int o = Convert.ToInt32(cell.Value);
                        Set(ri, f, o >= t.ID && o < t.ID + 10000 ? ours.ID + (o - t.ID) : o);
                    }
                    else if (AtkFields.Contains(f))
                    {
                        double baseT = Get(t, f), infT = Get(ti, f), our = Get(ours, f);
                        double phT = Get(t, "atkBasePhysics");
                        Set(ri, f, Math.Round(baseT > 0 ? our * infT / baseT : infT * (phT > 0 ? Get(ours, "atkBasePhysics") / phT : 1)));
                    }
                    else ri[f]!.Value = cell.Value;
                }
                Set(ri, "disableGemAttr", I(ti, "disableGemAttr"));   // re-infusable at the Blacksmith like DS3's own infused rows
                newRows.Add(ri);
                if (name.Length > 0) names.Add((ri.ID, $"{Prefix[k]} {name}", ours.ID));
            }
            if (apply) Set(ours, "disableGemAttr", I(t, "disableGemAttr"));
            Log($"{t.ID} {text3.Get(11, t.ID)}", $"+{ks.Count} infused rows ({string.Join(",", ks)})");
            ported++;
        }

        // the size the game holds after decompression, before and after
        long Size()
        {
            var b = reg.Bnd; var stored = b.Compression; b.Compression = new DCX.NoCompressionInfo();
            long n = b.Write().Length; b.Compression = stored; return n;
        }
        long before = Size();
        Console.WriteLine($"DS3 mod weapons: {ported} get {newRows.Count} infused rows, disableGemAttr fixed on {gemFixed} existing infused rows; regulation {before:N0} bytes decompressed before (vanilla 13,445,834)");

        if (apply && newRows.Count == 0 && changedOnly)
        {
            string backup0 = Path.GetFullPath(Path.Combine(build, "..", $"ds3-build-backup-before-infusions-{DateTime.Now:yyyyMMdd-HHmm}"));
            Directory.CreateDirectory(backup0);
            File.Copy(Dst("Data0.bdt"), Path.Combine(backup0, "Data0.bdt"));
            reg.Save("EquipParamWeapon");
            Console.WriteLine($"disableGemAttr fix written; backup {backup0}");
        }
        if (apply && newRows.Count > 0)
        {
            string backup = Path.GetFullPath(Path.Combine(build, "..", $"ds3-build-backup-before-infusions-{DateTime.Now:yyyyMMdd-HHmm}"));
            Directory.CreateDirectory(backup);
            File.Copy(Dst("Data0.bdt"), Path.Combine(backup, "Data0.bdt"));
            w.Rows.AddRange(newRows);
            w.Rows = w.Rows.OrderBy(r => r.ID).ToList();
            foreach (var f in reg.Bnd.Files.Where(f => Path.GetFileNameWithoutExtension(f.Name.Replace('\\', '/')).Equals("EquipParamWeapon", StringComparison.OrdinalIgnoreCase)))
                f.Bytes = w.Write();
            Console.WriteLine($"regulation {Size():N0} bytes decompressed after");
            reg.Save("EquipParamWeapon");

            File.WriteAllLines(Path.Combine(backup, "infusions.log"), log);
        }

        // names "Heavy X" ... into FMG 11 of the msgbnd holding X: an in-place add of ids that have no name yet (idempotent)
        if (apply && names.Count > 0)
        {
            string mbackup = Path.GetFullPath(Path.Combine(build, "..", $"ds3-build-backup-before-infusion-names-{DateTime.Now:yyyyMMdd-HHmm}"));
            Directory.CreateDirectory(mbackup);
            foreach (string m in msgs.Where(m => File.Exists(Dst("msg", "engus", m)))) File.Copy(Dst("msg", "engus", m), Path.Combine(mbackup, m), overwrite: true);
            foreach (string m in msgs)
            {
                if (!File.Exists(Dst("msg", "engus", m))) continue;
                var b = BND4.Read(Dst("msg", "engus", m));
                var f = b.Files.FirstOrDefault(x => x.ID == 11);
                if (f == null) continue;
                var fmg = FMG.Read(f.Bytes);
                var holds = fmg.Entries.Where(e => !string.IsNullOrEmpty(e.Text)).Select(e => e.ID).ToHashSet();
                var put = names.Where(n => holds.Contains(n.BaseId) && !holds.Contains(n.Id)).ToList();
                if (put.Count == 0) continue;
                fmg.Entries.RemoveAll(e => put.Any(p => p.Id == e.ID));
                fmg.Entries.AddRange(put.Select(p => new FMG.Entry(p.Id, p.Text)));
                fmg.Entries.Sort((a, c) => a.ID.CompareTo(c.ID));
                f.Bytes = fmg.Write();
                b.Write(Dst("msg", "engus", m), new DCX.DcxDfltCompressionInfo(DCX.DfltCompressionPreset.DCX_DFLT_10000_44_9));
                Console.WriteLine($"{m}: +{put.Count} names");
            }
        }
        var table = new List<string> { "baseId\tsource\tinfusions" };
        var have = (apply ? w.Rows : w.Rows.Concat(newRows)).Select(r => r.ID).ToHashSet();
        foreach (var r in w.Rows.Where(r => r.ID % 10000 == 0 && IsMod(r.ID)))
        {
            var ks = Enumerable.Range(1, 15).Where(k => have.Contains(r.ID + 100 * k)).ToList();
            if (ks.Count > 0) table.Add($"{r.ID}\t{(Ids.InWeapons(r.ID) ? "gearport" : "bonfire")}\t{string.Join(",", ks)}");
        }
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outFile))!);
        File.WriteAllLines(outFile, table);
        File.WriteAllLines(Path.ChangeExtension(outFile, ".log.tsv"), log);
        Console.WriteLine($"{(apply ? "written" : "report only (--apply 1 writes)")}; {table.Count - 1} mod rows with infusions -> {outFile}");
        return 0;
    }
}

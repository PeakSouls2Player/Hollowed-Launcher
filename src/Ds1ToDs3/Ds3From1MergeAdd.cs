using SoulsFormats;

namespace GearPort.Ds1ToDs3;

/// <summary>
/// merge-ds3-from-ds1-add --from DIR --build DIR (2026-11-09): adds the DS1 → DS3 armour an out folder built elsewhere
/// (DIR\ds3: map-ds3-from-ds1 + port-ds3-from-ds1-armor with --out DIR --prev out) to the live DS3 build (Bonfire's
/// data\ds3-build), keeping everything the build already holds (the moveset spAtk edits, spells, difficulty, Dark Fog...):
/// <list type="bullet">
/// <item>Data0.bdt: EquipParamProtector rows of the DS1 armour block (<see cref="Ids.InArmor"/>) whose id the build lacks.</item>
/// <item>msg\engus\item_dlc1/2.msgbnd.dcx: DIR\ds3\text-armor.tsv entries whose id the FMG lacks or holds empty.</item>
/// <item>parts: DIR\ds3\parts files the build does not have (a file it has is never replaced).</item>
/// </list>
/// The build's Data0.bdt and msgbnds are saved once to BUILD\..\ds3-build-backup-before-ds1-split.
/// --kinds armor,weapons,spells (2026-11-09, default armor): weapons adds EquipParamWeapon rows of the DS1 weapon/shield
/// block (<see cref="Ids.InWeapons"/>) with text-weapons.tsv, and gives each one the build's spAtkCategory of the ported
/// weapon that shares its DS1 moveset (DS1 spAtkcategory), so it swings like its twin after the DS3 moveset port;
/// spells adds Magic/EquipParamGoods rows of the 4M block and the Bullet/AtkParam_Pc/SpEffectParam rows of the 14M block
/// with text-spells.tsv. Those runs back up to BUILD\..\ds3-build-backup-before-ds1-add-YYYYMMDD-HHmm.
/// </summary>
public static class MergeAdd
{
    public static int Run()
    {
        if (!Program.Paths.TryGetValue("from", out string? from) || !Directory.Exists(Path.Combine(from, "ds3")) || !Program.Paths.TryGetValue("build", out string? build) || !File.Exists(Path.Combine(build, "Data0.bdt")))
        { Console.Error.WriteLine("merge-ds3-from-ds1-add needs --from DIR (an out folder with ds3\\) and --build DIR (ds3-build with Data0.bdt)"); return 1; }
        string Src(params string[] p) => Path.Combine([from, "ds3", .. p]);
        string Dst(params string[] p) => Path.Combine([build, .. p]);
        string[] msgs = ["item_dlc1.msgbnd.dcx", "item_dlc2.msgbnd.dcx"];
        var kinds = Program.Paths.GetValueOrDefault("kinds", "armor").Split(',', StringSplitOptions.RemoveEmptyEntries).ToHashSet();
        string backup = Path.GetFullPath(Path.Combine(build, "..", kinds.SetEquals(["armor"]) ? "ds3-build-backup-before-ds1-split" : $"ds3-build-backup-before-ds1-add-{DateTime.Now:yyyyMMdd-HHmm}"));
        if (!Directory.Exists(backup))
        {
            Directory.CreateDirectory(Path.Combine(backup, "msg", "engus"));
            File.Copy(Dst("Data0.bdt"), Path.Combine(backup, "Data0.bdt"));
            foreach (string m in msgs.Where(m => File.Exists(Dst("msg", "engus", m)))) File.Copy(Dst("msg", "engus", m), Path.Combine(backup, "msg", "engus", m));
        }
        var log = new List<string>();

        var reg = new Ds3Regulation(Dst("Data0.bdt"));
        var mine = GameParams.LoadDs3(Src("Data0.bdt"), Program.Paths["smithbox"]);
        var addedIds = new HashSet<int>();
        var changed = new List<string>();
        var textFiles = new List<string>();
        List<PARAM.Row> AddRows(string param, Func<int, bool> inRange)
        {
            var dst = reg[param];
            var have = dst.Rows.Select(r => r.ID).ToHashSet();
            var add = mine[param].Rows.Where(r => inRange(r.ID) && !have.Contains(r.ID)).ToList();
            var made = add.Select(r => Cells.Clone(dst, r, r.ID, r.Name ?? "")).ToList();
            dst.Rows.AddRange(made);
            dst.Rows = dst.Rows.OrderBy(r => r.ID).ToList();
            if (add.Count > 0) changed.Add(param);
            foreach (var r in add) addedIds.Add(r.ID);
            log.Add($"{param}: +{add.Count} rows{(add.Count > 0 && add.Count <= 12 ? " (" + string.Join(", ", add.Select(r => r.ID)) + ")" : "")}");
            return made;
        }
        if (kinds.Contains("armor")) { AddRows("EquipParamProtector", Ids.InArmor); textFiles.Add("text-armor.tsv"); }
        if (kinds.Contains("weapons"))
        {
            var made = AddRows("EquipParamWeapon", Ids.InWeapons);
            textFiles.Add("text-weapons.tsv");
            // the DS3 moveset port (port-ds3-movesets) sets spAtkCategory on the build's rows; a new row takes its DS1 twin's
            var map = new Ds3From1.Table(Src("ds1-to-ds3-weapons.tsv"));
            var news = map.Rows.Where(c => c[map["result"]] == "new").Select(c => (Ds1Sp: int.Parse(c[map["ds1SpAtk"]]), Id: int.Parse(c[map["ds3Id"]]))).ToList();
            foreach (var row in made)
            {
                int sp1 = news.FirstOrDefault(n => n.Id == row.ID).Ds1Sp;
                if (sp1 == 0) continue;
                var twin = news.Where(n => n.Ds1Sp == sp1 && n.Id != row.ID && !addedIds.Contains(n.Id)).Select(n => reg["EquipParamWeapon"][n.Id]).FirstOrDefault(r => r != null);
                if (twin == null) continue;
                Cells.Set(row, "spAtkCategory", Cells.I(twin, "spAtkCategory"));
                log.Add($"  {row.ID}: spAtkCategory {Cells.I(twin, "spAtkCategory")} from {twin.ID} (same DS1 moveset {sp1})");
            }
        }
        if (kinds.Contains("spells"))
        {
            AddRows("Magic", Ids.InSpells); AddRows("EquipParamGoods", Ids.InSpells);
            AddRows("Bullet", Ids.InSpellRefs); AddRows("AtkParam_Pc", Ids.InSpellRefs); AddRows("SpEffectParam", Ids.InSpellRefs);
            textFiles.Add("text-spells.tsv");
        }
        if (changed.Count > 0) reg.Save(changed.ToArray());

        var text = textFiles.Where(f => File.Exists(Src(f))).SelectMany(f => File.ReadLines(Src(f)).Skip(1)).Where(l => l.Length > 0).Select(l => l.Split('\t', 3))
            .Select(c => (Fmg: int.Parse(c[0]), Id: int.Parse(c[1]), Text: WeaponParams.Unesc(c[2]))).ToList();
        foreach (string m in msgs)
        {
            if (!File.Exists(Dst("msg", "engus", m))) continue;
            var b = BND4.Read(Dst("msg", "engus", m));
            int n = 0;
            foreach (var g in text.Where(t => addedIds.Contains(t.Id)).GroupBy(t => t.Fmg))
            {
                var f = b.Files.FirstOrDefault(x => x.ID == g.Key);
                if (f == null) continue;
                var fmg = FMG.Read(f.Bytes);
                var filled = fmg.Entries.Where(e => !string.IsNullOrEmpty(e.Text)).Select(e => e.ID).ToHashSet();
                var put = g.Where(t => !filled.Contains(t.Id)).ToList();
                fmg.Entries.RemoveAll(e => put.Any(t => t.Id == e.ID));
                fmg.Entries.AddRange(put.Select(t => new FMG.Entry(t.Id, t.Text)));
                fmg.Entries.Sort((a, c) => a.ID.CompareTo(c.ID));
                f.Bytes = fmg.Write();
                n += put.Count;
            }
            if (n > 0) b.Write(Dst("msg", "engus", m), new DCX.DcxDfltCompressionInfo(DCX.DfltCompressionPreset.DCX_DFLT_10000_44_9));
            log.Add($"{m}: +{n} entries");
        }

        int copied = 0, left = 0;
        if (Directory.Exists(Src("parts")))
            foreach (string f in Directory.EnumerateFiles(Src("parts")))
            {
                string to = Dst("parts", Path.GetFileName(f));
                if (File.Exists(to)) continue;
                if (Program.OutOfTime) { left++; continue; }
                File.Copy(f, to + ".tmp", overwrite: true);
                File.Move(to + ".tmp", to);
                copied++;
            }
        log.Add($"parts: +{copied} files{(left > 0 ? $", {left} left (run again)" : "")}");
        foreach (string l in log) Console.WriteLine(l);
        File.AppendAllLines(Path.Combine(backup, "merge-add.log"), new[] { $"{DateTime.Now:yyyy-MM-dd HH:mm} from {from}" }.Concat(log));
        return left > 0 ? 3 : 0;
    }
}

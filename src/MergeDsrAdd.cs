using SoulsFormats;

namespace GearPort;

/// <summary>
/// merge-dsr-add --from DIR (2026-11-09): adds what an out folder built elsewhere (DIR\dsr, e.g. the DS3 DLC gear and the
/// per-game armour ported with --out DIR --prev out) has and out\dsr lacks, keeping everything out\dsr already holds
/// (the spell, difficulty and moveset patches made on it after the gear steps):
/// <list type="bullet">
/// <item>GameParam: EquipParamWeapon and EquipParamProtector rows whose id out\dsr does not have.</item>
/// <item>item.msgbnd: FMG entries whose id is missing or empty in out\dsr.</item>
/// <item>parts: files out\dsr\parts does not have (a file it has is never replaced).</item>
/// </list>
/// out\dsr's GameParam and item.msgbnd are saved once to out\dsr\backup-pre-dsr-add. Running it twice adds nothing.
/// </summary>
public static class MergeDsrAdd
{
    static readonly string[] Params = ["EquipParamWeapon", "EquipParamProtector"];

    public static int Run()
    {
        if (!Program.Paths.TryGetValue("from", out string? from) || !Directory.Exists(Path.Combine(from, "dsr")))
        { Console.Error.WriteLine("merge-dsr-add needs --from DIR (an out folder with a dsr folder)"); return 1; }
        string Src(params string[] p) => Path.Combine([from, "dsr", .. p]);
        string paramRel = Path.Combine("param", "GameParam", "GameParam.parambnd.dcx"), msgRel = Path.Combine("msg", "ENGLISH", "item.msgbnd.dcx");
        string backup = DsrWeapons.OutDsr("backup-pre-dsr-add");
        if (!Directory.Exists(backup))
            foreach (string rel in new[] { paramRel, msgRel })
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(backup, rel))!);
                File.Copy(DsrWeapons.OutDsr(rel), Path.Combine(backup, rel));
            }

        // params
        var log = new List<string>();
        var bnd = BND3.Read(DsrWeapons.OutDsr(paramRel));
        var dst = GameParams.LoadDsr(DsrWeapons.OutDsr(paramRel), Program.Paths["smithbox"]);
        var src = GameParams.LoadDsr(Src(paramRel), Program.Paths["smithbox"]);
        int rows = 0;
        foreach (string p in Params)
        {
            var have = dst[p].Rows.Select(r => r.ID).ToHashSet();
            var add = src[p].Rows.Where(r => !have.Contains(r.ID)).ToList();
            foreach (var r in add) dst[p].Rows.Add(Cells.Clone(dst[p], r, r.ID, r.Name ?? ""));
            dst[p].Rows = dst[p].Rows.OrderBy(r => r.ID).ToList();
            log.Add($"{p}: +{add.Count} rows");
            rows += add.Count;
            foreach (var f in bnd.Files.Where(f => Path.GetFileNameWithoutExtension(f.Name.Replace('\\', '/')) == p)) f.Bytes = dst[p].Write();
        }
        AtomicFile.Save(DsrWeapons.OutDsr(paramRel), t => bnd.Write(t));

        // text
        var msg = BND3.Read(DsrWeapons.OutDsr(msgRel));
        var srcMsg = BND3.Read(Src(msgRel)).Files.ToDictionary(f => f.ID, f => FMG.Read(f.Bytes));
        int entries = 0;
        foreach (var f in msg.Files)
        {
            if (!srcMsg.TryGetValue(f.ID, out var s)) continue;
            var fmg = FMG.Read(f.Bytes);
            var have = fmg.Entries.Where(e => !string.IsNullOrEmpty(e.Text)).Select(e => e.ID).ToHashSet();
            var add = s.Entries.Where(e => !string.IsNullOrEmpty(e.Text) && !have.Contains(e.ID)).ToList();
            if (add.Count == 0) continue;
            fmg.Entries.RemoveAll(e => add.Any(a => a.ID == e.ID));
            fmg.Entries.AddRange(add.Select(e => new FMG.Entry(e.ID, e.Text)));
            fmg.Entries = fmg.Entries.OrderBy(e => e.ID).ToList();
            f.Bytes = fmg.Write();
            entries += add.Count;
        }
        AtomicFile.Save(DsrWeapons.OutDsr(msgRel), t => msg.Write(t));
        log.Add($"item.msgbnd: +{entries} entries");

        // parts
        int copied = 0, left = 0;
        if (Directory.Exists(Src("parts")))
            foreach (string f in Directory.EnumerateFiles(Src("parts")))
            {
                string to = DsrWeapons.OutDsr("parts", Path.GetFileName(f));
                if (File.Exists(to)) continue;
                if (Program.OutOfTime) { left++; continue; }
                File.Copy(f, to + ".tmp", overwrite: true);
                File.Move(to + ".tmp", to);
                copied++;
            }
        log.Add($"parts: +{copied} files{(left > 0 ? $", {left} left (run again)" : "")}");
        log.Insert(0, $"merge-dsr-add {DateTime.Now:yyyy-MM-dd HH:mm} from {from}: {rows} rows");
        File.AppendAllLines(DsrWeapons.OutDsr("merge-add.log"), log);
        foreach (string l in log) Console.WriteLine(l);
        return left > 0 ? 3 : 0;
    }
}

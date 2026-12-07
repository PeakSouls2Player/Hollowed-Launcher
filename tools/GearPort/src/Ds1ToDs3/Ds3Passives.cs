using SoulsFormats;
using static GearPort.Cells;

namespace GearPort.Ds1ToDs3;

/// <summary>
/// port-ds3-passives --build DIR [--apply 1] (2026-11-10): DS1 weapons' passive effects (residentSpEffectId: Sanctus's
/// regeneration, the dragon weapons' magic/fire defence, the gargoyle weapons' and Bloodshield's resistances) on their
/// DS3 ports, which port-ds3-from-ds1-params left without (logged "DS1 passive effect not ported"). Rules/passive-ports-ds3.tsv:
/// one SpEffectParam row per line (15,000,000 + k·10, a clone of a DS3 weapon passive with the DS1 values set), given to
/// the port's whole family (base + infused rows) in its first free residentSpEffectId slot (2, 1, 0). Rerunnable: rows it
/// made are replaced. Without --apply 1 nothing is written. Backup: BUILD\..\ds3-build-backup-before-passives-YYYYMMDD-HHmm.
/// </summary>
public static class Passives
{
    public const int Base = 15_000_000;

    public static int Run()
    {
        if (!Program.Paths.TryGetValue("build", out string? build) || !File.Exists(Path.Combine(build, "Data0.bdt")))
        { Console.Error.WriteLine("port-ds3-passives needs --build DIR (ds3-build with Data0.bdt)"); return 1; }
        bool apply = Program.Paths.GetValueOrDefault("apply") == "1";
        var lines = File.ReadLines(Path.Combine(AppContext.BaseDirectory, "Rules", "passive-ports-ds3.tsv"))
            .Where(l => l.Length > 0 && !l.StartsWith('#')).Select(l => l.Split('\t')).Where(c => c.Length >= 5 && int.TryParse(c[0], out _)).ToList();
        var reg = new Ds3Regulation(Path.Combine(build, "Data0.bdt"));
        var w = reg["EquipParamWeapon"];
        var sp = reg["SpEffectParam"];
        var log = new List<string>();
        int failed = 0;
        for (int k = 0; k < lines.Count; k++)
        {
            var c = lines[k];
            int id = int.Parse(c[0]), spId = Base + k * 10, tid = int.Parse(c[3]);
            var t = sp[tid];
            var family = w.Rows.Where(r => r.ID >= id && r.ID < id + 10000).ToList();
            if (t == null || family.Count == 0) { log.Add($"{c[1]}: FAILED ({(t == null ? $"template SpEffect {tid} missing" : $"no weapon row {id}")})"); failed++; continue; }
            if (sp[spId] is { } old && old.Name?.StartsWith("GearPort passive") != true) { log.Add($"{c[1]}: FAILED (SpEffect {spId} is not GearPort's)"); failed++; continue; }
            sp.Rows.RemoveAll(r => r.ID == spId);
            var s = Clone(sp, t, spId, $"GearPort passive {c[1]}");
            var notes = new List<string>();
            foreach (var kv in c[4].Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(x => x.Split('=')))
            {
                if (!Has(s, kv[0])) { notes.Add($"{kv[0]} not a DS3 field"); continue; }
                Set(s, kv[0], double.Parse(kv[1], System.Globalization.CultureInfo.InvariantCulture));
            }
            sp.Rows.Add(s);
            int set = 0;
            foreach (var r in family)
            {
                var slots = new[] { "residentSpEffectId2", "residentSpEffectId1", "residentSpEffectId0" };
                if (slots.Any(f => I(r, f) == spId)) { set++; continue; }
                var free = slots.FirstOrDefault(f => I(r, f) is -1 or 0);
                if (free == null) { notes.Add($"row {r.ID}: no free residentSpEffectId slot"); continue; }
                Set(r, free, spId); set++;
            }
            log.Add($"{c[1]} ({id}): SpEffect {spId} from {tid}, on {set}/{family.Count} rows{(notes.Count > 0 ? "; " + string.Join("; ", notes) : "")}");
        }
        sp.Rows = sp.Rows.OrderBy(r => r.ID).ToList();
        foreach (string l in log) Console.WriteLine(l);
        if (apply && failed == 0)
        {
            string backup = Path.GetFullPath(Path.Combine(build, "..", $"ds3-build-backup-before-passives-{DateTime.Now:yyyyMMdd-HHmm}"));
            Directory.CreateDirectory(backup);
            File.Copy(Path.Combine(build, "Data0.bdt"), Path.Combine(backup, "Data0.bdt"));
            reg.Save("EquipParamWeapon", "SpEffectParam");
            File.WriteAllLines(Path.Combine(backup, "passives.log"), log);
            Console.WriteLine($"written; backup {backup}");
        }
        else Console.WriteLine(apply ? $"{failed} failed: nothing written" : "report only (--apply 1 writes)");
        return failed > 0 ? 2 : 0;
    }
}

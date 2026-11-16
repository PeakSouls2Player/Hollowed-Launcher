using SoulsFormats;
using static GearPort.Cells;

namespace GearPort;

/// <summary>
/// The shared spell standard (DSCollection, Rules/spell-standard.tsv): every spell has one slot size and one casts value
/// in all three games. DSR uses the casts flat (its Magic maxQuantity), DS2 scales them by attunement tier
/// (SpellParam usageCountLv1..10 = casts × <see cref="TierFactor"/>), DS3 counts them in dscboot.dll (casts.cpp, the same
/// factors per ATN point) from the table <see cref="RunDs3"/> writes.
/// </summary>
public static class SpellStandard
{
    public sealed record Entry(string Name, string School, int Slots, int Casts, int Dsr, int Ds2, int Ds3);

    /// <summary>Casts multiplier per DS2 attunement tier (usageCountLv1..10): ×0.6 at the lowest tier, ×1.0 at tier 6
    /// (about ATN 30), ×1.5 at the top. Assumed: the tiers follow DS2's slot thresholds (not confirmed in game).</summary>
    public static readonly double[] TierFactor = [0.6, 0.65, 0.7, 0.8, 0.9, 1.0, 1.1, 1.25, 1.35, 1.5];

    public static List<Entry> Load() =>
        File.ReadLines(Path.Combine(AppContext.BaseDirectory, "Rules", "spell-standard.tsv"))
            .Where(l => l.Length > 0 && !l.StartsWith('#') && !l.StartsWith("name\t")).Select(l => l.Split('\t'))
            .Select(c => new Entry(c[0], c[1], int.Parse(c[2]), int.Parse(c[3]), Id(c[4]), Id(c[5]), Id(c[6]))).ToList();

    static int Id(string s) => s == "-" ? 0 : int.Parse(s);

    public static int Ds2Casts(int casts, int tier) => (int)Math.Clamp(Math.Round(casts * TierFactor[tier - 1]), 1, 99);

    /// <summary>Writes slots and casts into DS2 SpellParam. <paramref name="ported"/> maps DS3 Magic ids to the DS2 rows
    /// GearPort made for them. Returns one log line per row changed.</summary>
    public static List<string> ApplyDs2(PARAM spellParam, IReadOnlyDictionary<int, int> ported)
    {
        var log = new List<string>();
        foreach (var e in Load())
        {
            int id = e.Ds2 != 0 ? e.Ds2 : e.Ds3 != 0 && ported.TryGetValue(e.Ds3, out int p) ? p : 0;
            if (id == 0 || spellParam[id] is not { } row) continue;
            string before = $"slots {I(row, "equipSlotNum")}, casts {I(row, "usageCountLv1")}-{I(row, "usageCountLv10")}";
            Set(row, "equipSlotNum", e.Slots);
            for (int lv = 1; lv <= 10; lv++) Set(row, $"usageCountLv{lv}", Ds2Casts(e.Casts, lv));
            log.Add($"{id}\t{e.Name}\t{before}\tslots {e.Slots}, casts {Ds2Casts(e.Casts, 1)}-{Ds2Casts(e.Casts, 10)}");
        }
        return log;
    }

    /// <summary>dsr-spells [--dsr-param GameParam.parambnd.dcx]: DSR Magic maxQuantity and slotLength from the standard,
    /// written to out/dsr/param/GameParam/GameParam.parambnd.dcx (the game's own file is only read).</summary>
    public static int RunDsr()
    {
        string input = Program.Paths["dsr-param"];
        var bnd = BND3.Read(input);
        var dsr = GameParams.LoadDsr(input, Program.Paths["smithbox"]);
        var magic = dsr["Magic"];
        var log = new List<string> { "dsrId\tname\tbefore\tafter" };
        int missing = 0;
        foreach (var e in Load().Where(e => e.Dsr != 0))
        {
            if (magic[e.Dsr] is not { } row) { log.Add($"{e.Dsr}\t{e.Name}\tMISSING\t"); missing++; continue; }
            string before = $"slots {I(row, "slotLength")}, uses {I(row, "maxQuantity")}";
            Set(row, "slotLength", e.Slots);
            Set(row, "maxQuantity", e.Casts);
            log.Add($"{e.Dsr}\t{e.Name}\t{before}\tslots {e.Slots}, uses {e.Casts}");
        }
        foreach (var f in bnd.Files)
            if (Path.GetFileNameWithoutExtension(f.Name.Replace('\\', '/')).Equals("Magic", StringComparison.OrdinalIgnoreCase)) f.Bytes = magic.Write();
        string outDir = Path.Combine(Program.Paths["out"], "dsr", "param", "GameParam");
        Directory.CreateDirectory(outDir);
        bnd.Write(Path.Combine(outDir, "GameParam.parambnd.dcx"));
        File.WriteAllLines(Path.Combine(Program.Paths["out"], "dsr", "spells.tsv"), log);
        Console.WriteLine($"DSR spells: {log.Count - 1 - missing} set, {missing} missing → {outDir}");
        return missing == 0 ? 0 : 2;
    }

    /// <summary>DS3 FP cost × casts, per school (ezStateBehaviorType 0 sorcery, 1 miracle, 2 pyromancy), for DS3 spells the
    /// standard does not list: the median of DSR uses × DS3 FP over the spells both games have.</summary>
    static readonly int[] Ds3CastsTimesFp = [150, 120, 82];

    /// <summary>ds3-spells: the DS3 side of the standard, on out/ds3/Data0.bdt (the DS1 → DS3 port's regulation):
    /// Magic slotLength from the standard, every weapon art at 0 FP (SwordArtsParam useMagicPoint_*: FP now only counts
    /// casts), and out/ds3/dscboot-casts.tsv (spell id, casts at ATN 30, FP cost, name) for dscboot.dll's cast counter.
    /// Run it after the other ds3-from-ds1 steps, before installing.</summary>
    public static int RunDs3()
    {
        var reg = Ds1ToDs3.Ds3Regulation.Open();
        var entries = Load();
        var byDs3 = entries.Where(e => e.Ds3 != 0).ToDictionary(e => e.Ds3);
        var byDsr = entries.Where(e => e.Dsr != 0).ToDictionary(e => e.Dsr);
        // DS1 spells the port added: out/ds3/spells.tsv (ds1Id, name, ds3Id, result)
        string ported = Path.Combine(Ds1ToDs3.Ds3From1.OutDir, "spells.tsv");
        if (File.Exists(ported))
            foreach (var c in File.ReadLines(ported).Skip(1).Select(l => l.Split('\t')).Where(c => c.Length > 3 && c[3] == "ok"))
                if (byDsr.TryGetValue(int.Parse(c[0]), out var e)) byDs3.TryAdd(int.Parse(c[2]), e);
        // DS2 spells the DS2 → DS3 step added: out/ds3/ds2-spells.tsv (ds2Id, name, ds3Id, result)
        var byDs2 = entries.Where(e => e.Ds2 != 0).GroupBy(e => e.Ds2).ToDictionary(g => g.Key, g => g.First());
        if (File.Exists(Ds1ToDs3.SpellsFromDs2.LogTsv))
            foreach (var c in File.ReadLines(Ds1ToDs3.SpellsFromDs2.LogTsv).Skip(1).Select(l => l.Split('\t')).Where(c => c.Length > 3 && c[3] == "ok"))
                if (byDs2.TryGetValue(int.Parse(c[0]), out var e)) byDs3.TryAdd(int.Parse(c[2]), e);

        var magic = reg["Magic"];
        var casts = new List<string> { "# dscboot casts table (GearPort ds3-spells): DS3 Magic id, casts at ATN 30, FP cost, name", "id\tcasts\tfp\tname" };
        int standard = 0, estimated = 0, slots = 0;
        foreach (var row in magic.Rows)
        {
            int fp = I(row, "refIdFpCost1");
            if (fp <= 0) continue;
            string name = reg.Params.RowName("Magic", row.ID);
            if (byDs3.TryGetValue(row.ID, out var e))
            {
                if (I(row, "slotLength") != e.Slots) { Set(row, "slotLength", e.Slots); slots++; }
                casts.Add($"{row.ID}\t{e.Casts}\t{fp}\t{e.Name}");
                standard++;
            }
            else if (name != "")
            {
                int school = Math.Clamp(I(row, "ezStateBehaviorType"), 0, 2);
                casts.Add($"{row.ID}\t{Math.Clamp((int)Math.Round(Ds3CastsTimesFp[school] / (double)fp), 1, 99)}\t{fp}\t{name}");
                estimated++;
            }
        }
        int arts = 0;
        foreach (var row in reg["SwordArtsParam"].Rows)
            foreach (string f in new[] { "useMagicPoint_L1", "useMagicPoint_L2", "useMagicPoint_R1", "useMagicPoint_R2" })
                if (Has(row, f) && I(row, f) != 0) { Set(row, f, 0); arts++; }
        reg.Save("Magic", "SwordArtsParam");
        string table = Path.Combine(Ds1ToDs3.Ds3From1.OutDir, "dscboot-casts.tsv");
        File.WriteAllLines(table, casts);
        Console.WriteLine($"DS3 spells: {standard} from the standard, {estimated} estimated from FP, {slots} slot sizes changed, " +
                          $"{arts} weapon-art FP costs set to 0 → {Ds1ToDs3.Ds3From1.RegOut}, {table}");
        return 0;
    }
}

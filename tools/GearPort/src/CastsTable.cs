namespace GearPort;

/// <summary>
/// ds3-casts-table [out.tsv]: out/ds3/dscboot-casts.tsv (written by ds3-spells) with a 5th column, the spell's school
/// (DS3 Magic ezStateBehaviorType of out/ds3/Data0.bdt: 0 sorcery, 1 miracle, 2 pyromancy), for dscboot's batch self-test
/// (self_test_by_school picks the catalyst by it). Older dscboot builds read the first four columns only. Read-only: the
/// regulation and ds3-spells' table are not changed.
/// </summary>
public static class CastsTable
{
    public static int Run(string[] args)
    {
        string src = Path.Combine(Ds1ToDs3.Ds3From1.OutDir, "dscboot-casts.tsv");
        string dst = args.Length > 1 ? args[1] : Path.Combine(Ds1ToDs3.Ds3From1.OutDir, "dscboot-casts-schools.tsv");
        if (!File.Exists(src)) { Console.Error.WriteLine($"{src} missing: run ds3-spells first"); return 2; }
        var magic = Ds1ToDs3.Ds3Regulation.Open()["Magic"];
        var lines = new List<string>();
        int n = 0, missing = 0;
        foreach (string l in File.ReadLines(src))
        {
            var c = l.Split('\t');
            if (l.StartsWith('#')) { lines.Add(l + ", school (Magic ezStateBehaviorType: 0 sorcery, 1 miracle, 2 pyromancy)"); continue; }
            if (c.Length < 4 || !int.TryParse(c[0], out int id)) { lines.Add(c.Length >= 4 ? string.Join('\t', c.Take(4)) + "\tschool" : l); continue; }
            var row = magic[id];
            if (row == null) { missing++; lines.Add(string.Join('\t', c.Take(4))); continue; }
            lines.Add(string.Join('\t', c.Take(4)) + "\t" + Math.Clamp(Cells.I(row, "ezStateBehaviorType"), 0, 2));
            n++;
        }
        File.WriteAllLines(dst, lines);
        Console.WriteLine($"casts table with schools: {n} spells, {missing} not in Magic (no school) -> {dst}");
        return 0;
    }
}

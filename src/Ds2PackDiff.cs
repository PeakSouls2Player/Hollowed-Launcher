using Lordran.Tools.Formats;
using SoulsFormats;

namespace GearPort;

/// <summary>ds2-pack-diff --pack DIR [--params A,B] [--set ITEM:FIELD,...]: GearPort's out\ds2\regulation.bnd against the
/// pack's regulation, for its non-vanilla rows of each param: how many the pack lacks, holds alike, or holds with other values
/// (each differing field listed). 2026-11-09, to install a moveset rebuild without disturbing the shipped rows.</summary>
public static class Ds2PackDiff
{
    static bool Same(object a, object b) => a is byte[] x && b is byte[] y ? x.AsSpan().SequenceEqual(y) : Equals(a, b);

    public static int Run()
    {
        string pack = Program.Paths["pack"];
        var reg = BND4.Read(Ds2RegulationCipher.Decrypt(File.ReadAllBytes(Path.Combine(pack, "title", "enc_regulation.bnd.dcx"))));
        var target = GameParams.LoadDs2(reg, Program.Paths["smithbox"]);
        var mine = GameParams.LoadDs2(Path.Combine(Program.Paths["out"], "ds2", "regulation.bnd"), Program.Paths["smithbox"]);
        var vanilla = GameParams.LoadDs2(Program.Paths["ds2-reg"], Program.Paths["smithbox"]);
        string[] names = Program.Paths.GetValueOrDefault("params", "WeaponParam,WeaponActionCategoryParam,WeaponAttackMotionParam,PlayerDamageParam").Split(',');
        foreach (string n in names)
        {
            int lack = 0, same = 0, differ = 0;
            var lines = new List<string>();
            foreach (var row in mine[n].Rows)
            {
                var v = vanilla[n][row.ID];
                var t = target[n][row.ID];
                if (t == null) { lack++; lines.Insert(0, $"  {n} {row.ID}: pack lacks{(v != null ? " (vanilla row)" : "")}"); continue; }
                var diffs = row.Cells.Zip(t.Cells).Where(c => !Same(c.First.Value, c.Second.Value)).Select(c => $"{c.First.Def.InternalName} pack {c.Second.Value} out {c.First.Value}").ToList();
                if (v != null && diffs.Count == 0) continue;
                if (diffs.Count == 0) same++; else { differ++; lines.Add($"  {n} {row.ID}: {string.Join("; ", diffs.Take(6))}{(diffs.Count > 6 ? $" (+{diffs.Count - 6})" : "")}"); }
            }
            Console.WriteLine($"{n}: pack lacks {lack}, same {same}, differ {differ}");
            foreach (string l in lines.Take(int.Parse(Program.Paths.GetValueOrDefault("show", "40")))) Console.WriteLine(l);
        }
        return 0;
    }
}

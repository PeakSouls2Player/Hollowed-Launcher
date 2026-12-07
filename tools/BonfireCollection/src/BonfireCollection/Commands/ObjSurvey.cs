using Lordran.Tools.Formats.Havok;
using SoulsFormats;

namespace BonfireCollection.Commands;

/// <summary>
/// obj-survey mAA_BB_00_00: every DS1 object model the map's MSB places: how many, the binder's files (FLVERs, TPF,
/// physics hkx, anibnd), the physics shape classes and rigid-body motion types, and whether DS3 has an object of the
/// same role (by the brief's L4 list). Scoping input for the object converter.
/// </summary>
public static class ObjSurvey
{
    const string DsrObj = @"C:\Program Files (x86)\Steam\steamapps\common\DARK SOULS REMASTERED\obj";

    public static int Run(string[] args)
    {
        var msb = MSB1.Read(Path.Combine(Ds1Collision.DsrMap, "MapStudio", args[1] + ".msb"));
        foreach (var g in msb.Parts.Objects.GroupBy(o => o.ModelName).OrderBy(g => g.Key))
        {
            string path = Path.Combine(DsrObj, g.Key + ".objbnd.dcx");
            if (!File.Exists(path)) { Console.WriteLine($"{g.Key} x{g.Count()}: no objbnd"); continue; }
            var bnd = BND3.Read(path);
            var kinds = bnd.Files.GroupBy(f => Path.GetExtension(f.Name).ToLowerInvariant()).Select(x => $"{x.Key.TrimStart('.')}x{x.Count()}");
            var shapes = new SortedDictionary<string, int>();
            foreach (var f in bnd.Files.Where(f => f.Name.EndsWith(".hkx", StringComparison.OrdinalIgnoreCase)))
            {
                try
                {
                    var tag = new HkTagfile(f.Bytes);
                    foreach (var it in tag.Items.Where(i => i.Type != null && i.IsPtr))
                    {
                        string n = it.Type!.Name;
                        if (n.Contains("Shape") || n.Contains("RigidBody") || n.Contains("Constraint") || n.Contains("Animation") || n.Contains("Skeleton"))
                            shapes[n] = shapes.GetValueOrDefault(n) + 1;
                    }
                }
                catch { shapes["(unreadable)"] = 1; }
            }
            string names = string.Join(",", g.Select(o => o.Name).Take(3));
            Console.WriteLine($"{g.Key} x{g.Count()} ({names}...): {string.Join(" ", kinds)} | {string.Join(" ", shapes.Select(s => $"{s.Key}:{s.Value}"))}");
        }
        return 0;
    }
}

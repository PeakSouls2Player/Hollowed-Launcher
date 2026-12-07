using SoulsFormats;

namespace BonfireCollection.Commands;

/// <summary>param-rows PARAM [REGULATION] [ID...]: row count, first/last IDs, and whether the given IDs exist, in one
/// param of a DS3 regulation (default: vanilla data\ds3\Data0.bdt; "build" = our data\ds3-build\Data0.bdt). With
/// Smithbox's paramdef the given rows' fields are compared side by side (only differing fields; --all for every field).</summary>
public static class ParamRows
{
    public static int Run(string[] args)
    {
        string reg = args.Length > 2 && !int.TryParse(args[2], out _) ? (args[2] == "build" ? Path.Combine(Program.BuildDir, "Data0.bdt") : args[2]) : Path.Combine(Program.DataDir, "Data0.bdt");
        if (!File.Exists(reg)) reg = Path.Combine(Program.DefaultDs3Root, "Data0.bdt");
        var bnd = SoulsFormats.Cryptography.RegulationDecryptor.DecryptDS3Regulation(reg);
        var p = PARAM.Read(bnd.Files.First(f => Path.GetFileNameWithoutExtension(f.Name) == args[1]).Bytes);
        Console.WriteLine($"{args[1]}: {p.Rows.Count} rows, ids {string.Join(" ", p.Rows.Take(12).Select(r => r.ID))} ... {string.Join(" ", p.Rows.TakeLast(5).Select(r => r.ID))}");
        // with Smithbox's paramdef: present rows field by field (fields that differ between the given rows are marked *)
        string defPath = Path.Combine(@"C:\Modding\BonfireCollection\tools\smithbox\Assets\PARAM\DS3\Defs", args[1] + ".xml");
        var asked = args.Skip(2).Where(a => int.TryParse(a, out _)).Select(int.Parse).ToList();
        var rows = asked.Select(id => p.Rows.FirstOrDefault(r => r.ID == id)).ToList();
        foreach (var (id, r) in asked.Zip(rows)) Console.WriteLine($"  {id}: {(r != null ? "present" : "missing")}");
        if (File.Exists(defPath) && rows.Any(r => r != null))
        {
            p.ApplyParamdef(PARAMDEF.XmlDeserialize(defPath));
            var present = rows.Where(r => r != null).ToList();
            foreach (var cell in present[0]!.Cells)
            {
                var vals = present.Select(r => r![cell.Def.InternalName]!.Value?.ToString() ?? "").ToList();
                bool differs = vals.Distinct().Count() > 1;
                if (differs || args.Contains("--all")) Console.WriteLine($"  {(differs ? "*" : " ")} {cell.Def.InternalName,-32} {string.Join(" | ", vals)}");
            }
        }
        return 0;
    }
}

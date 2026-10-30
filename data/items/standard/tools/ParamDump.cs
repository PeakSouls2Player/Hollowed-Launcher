using GearPort; using SoulsFormats; using System.Text.RegularExpressions;
// dump <game> <file> <defsDir> <outDir> <paramRegex>
var (game, file, defs, outDir, rx) = (args[0], args[1], args[2], args[3], new Regex(args[4]));
if (game == "DS2ENC") { var raw = Lordran.Tools.Formats.Ds2RegulationCipher.Decrypt(File.ReadAllBytes(file)); file = Path.Combine(outDir + ".bnd"); File.WriteAllBytes(file, SoulsFormats.DCX.Decompress(raw).ToArray()); game = "DS2S"; }
var gp = game switch { "DS3" => GameParams.LoadDs3(file, defs), "DS2S" => GameParams.LoadDs2(file, defs), _ => GameParams.LoadDsr(file, defs) };
Directory.CreateDirectory(outDir);
File.WriteAllLines(Path.Combine(outDir, "_params.txt"), gp.Params.Select(p => $"{p.Key}\t{p.Value.Rows.Count}"));
foreach (var (name, p) in gp.Params)
{
    if (!rx.IsMatch(name)) continue;
    var cols = p.AppliedParamdef.Fields.Where(f => !f.InternalName.StartsWith("pad") && !f.InternalName.StartsWith("unk") || true).Select(f => f.InternalName).ToList();
    using var w = new StreamWriter(Path.Combine(outDir, name + ".tsv"));
    w.WriteLine("id\tname\t" + string.Join("\t", cols));
    foreach (var r in p.Rows)
        w.WriteLine($"{r.ID}\t{(gp.RowName(name, r.ID) is { Length: > 0 } n ? n : r.Name)}\t" + string.Join("\t", r.Cells.Select(c => c.Value is byte[] b ? Convert.ToHexString(b) : c.Value?.ToString())));
}
Console.WriteLine($"{game}: {gp.Params.Count} params");

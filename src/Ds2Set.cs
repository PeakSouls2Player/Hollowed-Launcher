using Lordran.Tools.Formats;
using SoulsFormats;

namespace GearPort;

/// <summary>ds2-set IN OUT PARAM ID FIELD VALUE [PARAM ID FIELD VALUE ...] (2026-12-03, anim-survey queue): a copy of a DS2
/// enc_regulation.bnd.dcx with the given cells changed, for TEST packages only (e.g. queue\ds2-left2h-probe: which WAC field
/// a left-hand two-handed shield's LT / RT / RB reads). Same IV as IN, fresh tag. Converter changes belong in the rules.</summary>
public static class Ds2Set
{
    public static int Run(string[] args)
    {
        args = Program.WithoutOptions(args);
        if (args.Length < 7 || (args.Length - 3) % 4 != 0) { Console.Error.WriteLine("ds2-set IN OUT PARAM ID FIELD VALUE [...]"); return 1; }
        byte[] encrypted = File.ReadAllBytes(args[1]);
        var reg = BND4.Read(Ds2RegulationCipher.Decrypt(encrypted));
        var ds2 = GameParams.LoadDs2(reg, Program.Paths["smithbox"]);
        var touched = new HashSet<string>();
        for (int i = 3; i < args.Length; i += 4)
        {
            if (args[i + 2] == "+from")   // PARAM NEWID +from SRCID: a nameless copy of row SRCID (later quads set its cells)
            {
                var pp = ds2[args[i]];
                int nid = int.Parse(args[i + 1]), from = int.Parse(args[i + 3]);
                if (pp[nid] != null) throw new ArgumentException($"{args[i]} already has row {nid}");
                var src = pp[from] ?? throw new ArgumentException($"{args[i]} has no row {from}");
                pp.Rows.Add(Cells.Clone(pp, src, nid, ""));
                pp.Rows.Sort((x, y) => x.ID.CompareTo(y.ID));
                touched.Add(args[i]);
                Console.WriteLine($"{args[i]} {nid}: added as a copy of {from}");
                continue;
            }
            var p = ds2[args[i]];
            var row = p[int.Parse(args[i + 1])] ?? throw new ArgumentException($"{args[i]} has no row {args[i + 1]}");
            var cell = row.Cells.FirstOrDefault(c => c.Def.InternalName == args[i + 2]) ?? throw new ArgumentException($"{args[i]} has no field {args[i + 2]}");
            object before = cell.Value;
            cell.Value = Convert.ChangeType(args[i + 3], cell.Value.GetType(), System.Globalization.CultureInfo.InvariantCulture);
            touched.Add(args[i]);
            Console.WriteLine($"{args[i]} {args[i + 1]} {args[i + 2]}: {before} -> {cell.Value}");
        }
        foreach (var f in reg.Files)
            if (touched.Contains(Path.GetFileNameWithoutExtension(f.Name.Replace('\\', '/'))))
                f.Bytes = ds2[Path.GetFileNameWithoutExtension(f.Name.Replace('\\', '/'))].Write();
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(args[2]))!);
        File.WriteAllBytes(args[2], Ds2RegulationCipher.Encrypt(Ds2RegulationCipher.WriteBnd(reg), encrypted));
        Console.WriteLine($"written {args[2]}");
        return 0;
    }
}

using static GearPort.Cells;

namespace GearPort;

/// <summary>dsr-rows PARAM FROM TO [field...]: DSR rows in an id range with chosen fields (diagnostics).</summary>
public static class DsrProbe
{
    public static int Run(string[] args)
    {
        args = Program.WithoutOptions(args);
        // ds3-rows: DS3 vanilla rows (ds3-reg: Bonfire's Data0.before-equipment.bdt)
        var dsr = args[0] == "ds3-rows" ? GameParams.LoadDs3(Program.Paths.GetValueOrDefault("ds3-rows-reg") ?? Program.Paths["ds3-reg"], Program.Paths["smithbox"])
            : args[0] == "ds2-rows" ? (Path.GetFileName(Program.Paths["ds2-reg"]).StartsWith("enc_", StringComparison.OrdinalIgnoreCase) ? GameParams.LoadDs2(SoulsFormats.BND4.Read(Lordran.Tools.Formats.Ds2RegulationCipher.Decrypt(File.ReadAllBytes(Program.Paths["ds2-reg"]))), Program.Paths["smithbox"]) : GameParams.LoadDs2(Program.Paths["ds2-reg"], Program.Paths["smithbox"])) : GameParams.LoadDsr(Program.Paths.GetValueOrDefault("dsr-param", "/home/user/data/dsr/param/GameParam.parambnd.dcx"), Program.Paths["smithbox"]);
        if (args.Length < 4) { Console.WriteLine(string.Join(" ", dsr.Params.Keys.Order())); return 0; }
        int from = int.Parse(args[2]), to = int.Parse(args[3]);
        foreach (var r in dsr[args[1]].Rows.Where(r => r.ID >= from && r.ID <= to))
            Console.WriteLine($"{r.ID}\t{(args[0] == "ds2-rows" ? dsr.RowName("ItemParam", r.ID) : dsr.RowName(args[1], r.ID))}\t" + string.Join("\t", args.Skip(4).Select(f => $"{f}={Get(r, f)}")));
        return 0;
    }
}

/// <summary>dsr-set PARAM ID FIELD VALUE OUT --dsr-param IN: a copy of a DSR GameParam with one cell changed (test builds,
/// e.g. a test weapon's spAtkcategory set to a ported moveset).</summary>
public static class DsrSet
{
    public static int Run(string[] args)
    {
        string input = Program.Paths["dsr-param"];
        var dsr = GameParams.LoadDsr(input, Program.Paths["smithbox"]);
        // 2026-11-13: dsr-set OUT.dcx PARAM ID FIELD VALUE [PARAM ID FIELD VALUE ...] --dsr-param IN, many cells in one write;
        // FIELD "+from" adds row ID as a copy of row VALUE (sorted in), as ds3-set (the attune test's ShopLineupParam rows)
        var pos = Program.WithoutOptions(args);
        if (pos.Length > 1 && pos[1].EndsWith(".dcx", StringComparison.OrdinalIgnoreCase))
        {
            var changed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 2; i + 3 < pos.Length; i += 4)
            {
                var p = dsr[pos[i]];
                int id = int.Parse(pos[i + 1]);
                if (pos[i + 2] == "+from")
                {
                    if (p[id] != null) throw new ArgumentException($"{pos[i]} already has row {id}");
                    var src = p[int.Parse(pos[i + 3])] ?? throw new ArgumentException($"{pos[i]} has no row {pos[i + 3]}");
                    Ds1ToDs3.Ds3From1.AddRow(p, src, id, dsr.RowName(pos[i], src.ID) is { Length: > 0 } n ? n : "");
                    Console.WriteLine($"{pos[i]} {id}: added as a copy of {pos[i + 3]}");
                }
                else
                {
                    var r = p[id] ?? throw new ArgumentException($"{pos[i]} has no row {id}");
                    Console.WriteLine($"{pos[i]} {id} {pos[i + 2]}: {Get(r, pos[i + 2])} -> {pos[i + 3]}");
                    Set(r, pos[i + 2], double.Parse(pos[i + 3], System.Globalization.CultureInfo.InvariantCulture));
                }
                changed.Add(pos[i]);
            }
            var b3 = SoulsFormats.BND3.Read(input);
            foreach (var f in b3.Files)
            {
                string n = Path.GetFileNameWithoutExtension(f.Name.Replace('\\', '/'));
                if (changed.Contains(n)) f.Bytes = dsr[n].Write();
            }
            b3.Write(pos[1]);
            return 0;
        }
        var param = dsr[args[1]];
        var row = param[int.Parse(args[2])] ?? throw new ArgumentException($"{args[1]} has no row {args[2]}");
        Console.WriteLine($"{args[1]} {args[2]} {args[3]}: {Get(row, args[3])} -> {args[4]}");
        Set(row, args[3], int.Parse(args[4]));
        var bnd = SoulsFormats.BND3.Read(input);
        foreach (var f in bnd.Files)
            if (Path.GetFileNameWithoutExtension(f.Name.Replace('\\', '/')) == args[1]) f.Bytes = param.Write();
        bnd.Write(args[5]);
        return 0;
    }
}

/// <summary>dsr-text FMGID FROM TO: DSR item text entries (diagnostics).</summary>
public static class DsrTextProbe
{
    public static int Run(string[] args)
    {
        var t = SoulsFormats.BND3.Read(Environment.GetEnvironmentVariable("DSR_MSG") ?? "/home/user/data/dsr/msg/item.msgbnd.dcx");
        var fmg = SoulsFormats.FMG.Read(t.Files.First(f => f.ID == int.Parse(args[1])).Bytes);
        foreach (var e in fmg.Entries.Where(e => e.ID >= int.Parse(args[2]) && e.ID <= int.Parse(args[3]))) Console.WriteLine($"{e.ID}\t{e.Text}");
        return 0;
    }
}

/// <summary>msg-find MSGBND FROM TO: entries in an id range across every FMG of a BND3/BND4 msgbnd (diagnostics).</summary>
public static class MsgFind
{
    public static int Run(string[] args)
    {
        int from = int.Parse(args[2]), to = int.Parse(args[3]);
        if (args[1].EndsWith(".fmg", StringComparison.OrdinalIgnoreCase))
        {   // a loose FMG (DS2 detailedexplanation.fmg): every entry in the range, whole text
            foreach (var x in SoulsFormats.FMG.Read(args[1]).Entries.Where(x => x.ID >= from && x.ID <= to)) Console.WriteLine($"{x.ID}: {x.Text}");
            return 0;
        }
        SoulsFormats.IBinder b = SoulsFormats.BND4.IsRead(args[1], out SoulsFormats.BND4 b4) ? b4 : SoulsFormats.BND3.Read(args[1]);
        foreach (var f in b.Files)
        {
            var e = SoulsFormats.FMG.Read(f.Bytes).Entries.Where(x => x.ID >= from && x.ID <= to).ToList();
            if (e.Count > 0) Console.WriteLine($"FMG {f.ID}: {e.Count} entries, {e.Count(x => !string.IsNullOrEmpty(x.Text))} with text; first {e[0].ID} {e[0].Text}");
        }
        return 0;
    }
}

namespace GearPort;

/// <summary>row-diff PARAM ID ID... [--ds3-reg FILE]: every field (pads and Rate fields too) where the DS3 rows differ, one line
/// per field with each row's value; --all 1 prints every field (diagnostics, e.g. a port that won't cast vs its template).</summary>
public static class RowDiff
{
    public static int Run(string[] args)
    {
        bool all = Program.Paths.GetValueOrDefault("all") == "1";
        args = Program.WithoutOptions(args);
        var ds3 = GameParams.LoadDs3(Program.Paths["ds3-reg"], Program.Paths["smithbox"]);
        var param = ds3[args[1]];
        var rows = args.Skip(2).Select(id => param[int.Parse(id)] ?? throw new ArgumentException($"{args[1]} has no row {id}")).ToList();
        Console.WriteLine("field\t" + string.Join("\t", rows.Select(r => $"{r.ID} {ds3.RowName(args[1], r.ID)}")));
        for (int i = 0; i < rows[0].Cells.Count; i++)
        {
            var values = rows.Select(r => Convert.ToString(r.Cells[i].Value, System.Globalization.CultureInfo.InvariantCulture)).ToList();
            if (all || values.Distinct().Count() > 1) Console.WriteLine($"{rows[0].Cells[i].Def.InternalName}\t" + string.Join("\t", values));
        }
        return 0;
    }
}

/// <summary>ds3-regdiff A B: every difference between two DS3 regulations (Data0.bdt): params only in one, rows added or
/// removed, and every changed cell (param, row, field, a -> b). The count is on the last line.</summary>
public static class Ds3RegDiff
{
    public static int Run(string[] args)
    {
        args = Program.WithoutOptions(args);
        // ds2-regdiff A B (2026-11-15): two DS2 regulations, encrypted (enc_regulation.bnd.dcx) or plain BND4
        static GameParams Ds2(string p) => GameParams.LoadDs2(Path.GetFileName(p).StartsWith("enc_", StringComparison.OrdinalIgnoreCase)
            ? SoulsFormats.BND4.Read(Lordran.Tools.Formats.Ds2RegulationCipher.Decrypt(File.ReadAllBytes(p))) : SoulsFormats.BND4.Read(p), Program.Paths["smithbox"]);
        bool ds2 = args[0] == "ds2-regdiff";
        var a = ds2 ? Ds2(args[1]) : GameParams.LoadDs3(args[1], Program.Paths["smithbox"]);
        var b = ds2 ? Ds2(args[2]) : GameParams.LoadDs3(args[2], Program.Paths["smithbox"]);
        int n = 0;
        foreach (var name in a.Params.Keys.Union(b.Params.Keys).OrderBy(x => x))
        {
            if (!a.Params.ContainsKey(name) || !b.Params.ContainsKey(name)) { Console.WriteLine($"{name}: only in {(a.Params.ContainsKey(name) ? "A" : "B")}"); n++; continue; }
            var pa = a[name]; var pb = b[name];
            var ida = pa.Rows.Select(r => r.ID).ToHashSet(); var idb = pb.Rows.Select(r => r.ID).ToHashSet();
            foreach (var id in ida.Except(idb)) { Console.WriteLine($"{name} {id}: removed"); n++; }
            foreach (var id in idb.Except(ida)) { Console.WriteLine($"{name} {id}: added"); n++; }
            foreach (var ra in pa.Rows)
            {
                var rb = pb[ra.ID];
                if (rb == null) continue;
                for (int i = 0; i < ra.Cells.Count; i++)
                {
                    string va = Convert.ToString(ra.Cells[i].Value, System.Globalization.CultureInfo.InvariantCulture);
                    string vb = Convert.ToString(rb.Cells[i].Value, System.Globalization.CultureInfo.InvariantCulture);
                    if (va != vb) { Console.WriteLine($"{name} {ra.ID} {ra.Cells[i].Def.InternalName}: {va} -> {vb}"); n++; }
                }
            }
        }
        Console.WriteLine($"{n} difference(s)");
        return 0;
    }
}

/// <summary>ds3-set IN OUT PARAM ID FIELD VALUE [PARAM ID FIELD VALUE ...]: a copy of a DS3 regulation (Data0.bdt) with the
/// given cells changed (test variants, e.g. a port with its template's FP cost and stat requirements). FIELD "+from" adds
/// row ID as a copy of row VALUE (2026-11-08: a child bullet for the Gravelord blades); later quads can then set its cells.</summary>
public static class Ds3Set
{
    public static int Run(string[] args)
    {
        args = Program.WithoutOptions(args);
        var bnd = SoulsFormats.Cryptography.RegulationDecryptor.DecryptDS3Regulation(args[1]);
        var ds3 = GameParams.LoadDs3(args[1], Program.Paths["smithbox"]);
        var changed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 3; i + 3 < args.Length; i += 4)
        {
            if (args[i + 2] == "+from")
            {
                var p = ds3[args[i]];
                int nid = int.Parse(args[i + 1]), from = int.Parse(args[i + 3]);
                if (p[nid] != null) throw new ArgumentException($"{args[i]} already has row {nid}");
                var src = p[from] ?? throw new ArgumentException($"{args[i]} has no row {from}");
                Ds1ToDs3.Ds3From1.AddRow(p, src, nid, ds3.RowName(args[i], from) is { Length: > 0 } n ? n : "");
                Console.WriteLine($"{args[i]} {nid}: added as a copy of {from}");
                changed.Add(args[i]);
                continue;
            }
            var row = ds3[args[i]][int.Parse(args[i + 1])] ?? throw new ArgumentException($"{args[i]} has no row {args[i + 1]}");
            Console.WriteLine($"{args[i]} {args[i + 1]} {args[i + 2]}: {Cells.Get(row, args[i + 2])} -> {args[i + 3]}");
            Cells.Set(row, args[i + 2], double.Parse(args[i + 3], System.Globalization.CultureInfo.InvariantCulture));
            changed.Add(args[i]);
        }
        foreach (var f in bnd.Files)
        {
            string n = Path.GetFileNameWithoutExtension(f.Name.Replace('\\', '/'));
            if (changed.Contains(n)) f.Bytes = ds3[n].Write();
        }
        SoulsFormats.Cryptography.RegulationDecryptor.EncryptDS3Regulation(args[2], bnd);
        return 0;
    }
}

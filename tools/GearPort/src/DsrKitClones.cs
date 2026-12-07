using SoulsFormats;
using static GearPort.Cells;

namespace GearPort;

/// <summary>dsr-kit-clones OUTDIR NEWID:SRCID[:NAME]...: test copies of out\dsr's GameParam and item.msgbnd in OUTDIR\param\GameParam
/// and OUTDIR\msg\ENGLISH (out\dsr itself is not written), each NEWID an exact copy of SRCID's Magic and EquipParamGoods rows
/// (goods magicId = NEWID) and of its spell texts (renamed NAME when given). For the DSR kit's attune-list controls
/// (2026-11-05 p11: the ports were in the inventory but not in Attune Magic's list). Also prints, for every id given, the
/// spell text entries each spell FMG holds, so a missing name/info/caption shows.</summary>
public static class DsrKitClones
{
    public static int Run(string[] args)
    {
        if (args.Length < 3) { Console.Error.WriteLine("usage: dsr-kit-clones OUTDIR [--mtrl-ports] [--mtrl ID,...] [--unique-sort] [--keep-sort ID,...] NEWID:SRCID[:NAME]..."); return 1; }
        // --mtrl-ports: an EquipMtrlSetParam row (row id = the spell, materialId01 = the spell, itemNum01 = 1, as every vanilla
        // spell has) for every Magic row whose goods row exists and that has none; --mtrl ID,...: the same for the listed ids
        // (2026-11-05 p12: the Attune Magic list held only vanilla ids; INFERRED filter, tested by a kit boot).
        bool mtrlPorts = args.Contains("--mtrl-ports");
        var mtrlIds = args.SkipWhile(a => a != "--mtrl").Skip(1).Take(1).SelectMany(a => a.Split(',', StringSplitOptions.RemoveEmptyEntries)).Select(int.Parse).ToHashSet();
        // --unique-sort: every non-vanilla Magic row (ports and the clones) gets a unique sortId (DsrSortIds), except --keep-sort ids
        bool uniqueSort = args.Contains("--unique-sort");
        var keepSort = args.SkipWhile(a => a != "--keep-sort").Skip(1).Take(1).SelectMany(a => a.Split(',', StringSplitOptions.RemoveEmptyEntries)).Select(int.Parse).ToHashSet();
        args = args.Where((a, i) => a is not ("--mtrl-ports" or "--mtrl" or "--unique-sort" or "--keep-sort") && !(i > 0 && args[i - 1] is "--mtrl" or "--keep-sort")).ToArray();
        string outDir = args[1];
        string paramPath = DsrWeapons.OutDsr("param", "GameParam", "GameParam.parambnd.dcx"), msgPath = DsrWeapons.OutDsr("msg", "ENGLISH", "item.msgbnd.dcx");
        var paramBnd = BND3.Read(paramPath);
        var dsr = GameParams.LoadDsr(paramPath, Program.Paths["smithbox"]);
        var msg = new DsrMsg(msgPath);
        var magic = dsr["Magic"]; var goods = dsr["EquipParamGoods"];
        var ids = new List<int>();
        foreach (string a in args.Skip(2))
        {
            var p = a.Split(':', 3);
            int id = int.Parse(p[0]), src = int.Parse(p[1]);
            if (magic[id] != null || goods[id] != null) { Console.Error.WriteLine($"{id}: already used, refusing"); return 2; }
            if (magic[src] is not { } m || goods[src] is not { } g) { Console.Error.WriteLine($"{src}: no Magic/goods row"); return 2; }
            var m2 = Clone(magic, m, id, $"GearPort kit clone of {src}"); magic.Rows.Add(m2);
            var g2 = Clone(goods, g, id, $"GearPort kit clone of {src}"); if (Has(g2, "magicId")) Set(g2, "magicId", id); goods.Rows.Add(g2);
            string name = p.Length > 2 ? p[2] : "";
            foreach (int f in DsrMsg.SpellFmgs.Where(msg.Ids.Contains))
            {
                string t = msg.Get(f, src);
                if (t != "") msg.Set(f, id, name != "" && t == msg.Get(14, src) ? name : t);
            }
            ids.Add(src); ids.Add(id);
            Console.WriteLine($"{id}: copy of {src} ({msg.Get(14, src)}) as '{(name != "" ? name : msg.Get(14, src))}'");
        }
        magic.Rows = magic.Rows.OrderBy(r => r.ID).ToList();
        goods.Rows = goods.Rows.OrderBy(r => r.ID).ToList();
        if (uniqueSort)
        {
            string stock = Path.Combine(Program.Paths["dsr"], "param", "GameParam", "GameParam.parambnd.dcx.before-spells");   // the install's stock copy, read only
            var vanilla = GameParams.LoadDsr(stock, Program.Paths["smithbox"])["Magic"].Rows.Select(r => r.ID).ToHashSet();
            var ch = DsrSortIds.Assign(magic, goods, magic.Rows.Select(r => r.ID).Where(i => !vanilla.Contains(i)), keepSort);
            Console.WriteLine($"sortId: {ch.Count} row(s) changed (vanilla Magic rows: {vanilla.Count}); e.g. " + string.Join(", ", ch.Take(8).Select(c => $"{c.Id} {c.Old}->{c.New}")));
            var all = magic.Rows.Select(r => I(r, "sortId")).Where(v => v >= 0).GroupBy(v => v).Where(g => g.Count() > 1).Select(g => g.Key).ToList();
            Console.WriteLine($"Magic sortIds still shared: {string.Join(" ", all)}");
        }
        var mtrl = dsr["EquipMtrlSetParam"];
        var tmpl = mtrl[3000] ?? throw new InvalidOperationException("no EquipMtrlSetParam 3000 (Soul Arrow) to copy");
        var want = magic.Rows.Where(r => goods[r.ID] != null && mtrl[r.ID] == null && (mtrlPorts || mtrlIds.Contains(r.ID))).Select(r => r.ID).ToList();
        foreach (int id in want) { var r = Clone(mtrl, tmpl, id, $"GearPort spell {id}"); Set(r, "materialId01", id); mtrl.Rows.Add(r); }
        mtrl.Rows = mtrl.Rows.OrderBy(r => r.ID).ToList();
        Console.WriteLine($"EquipMtrlSetParam: {want.Count} row(s) added ({string.Join(" ", want.Take(40))}{(want.Count > 40 ? " ..." : "")})");
        foreach (var f in paramBnd.Files)
        {
            string n = Path.GetFileNameWithoutExtension(f.Name.Replace('\\', '/'));
            if (n is "Magic" or "EquipParamGoods" or "EquipMtrlSetParam") f.Bytes = dsr[n].Write();
        }
        string op = Path.Combine(outDir, "param", "GameParam", "GameParam.parambnd.dcx"), om = Path.Combine(outDir, "msg", "ENGLISH", "item.msgbnd.dcx");
        Directory.CreateDirectory(Path.GetDirectoryName(op)!); Directory.CreateDirectory(Path.GetDirectoryName(om)!);
        if (File.Exists(op)) File.Delete(op);   // a hard link to out\dsr's file must not be written through
        if (File.Exists(om)) File.Delete(om);
        AtomicFile.Save(op, t => paramBnd.Write(t));
        msg.Write(om);
        Console.WriteLine($"wrote {op}\nwrote {om}");
        Console.WriteLine("spell texts per FMG (id: fmg=chars):");
        foreach (int id in ids.Distinct())
            Console.WriteLine($"  {id}: " + string.Join(" ", DsrMsg.SpellFmgs.Where(msg.Ids.Contains).Select(f => $"{f}={msg.Get(f, id).Length}")));
        return 0;
    }

    /// <summary>dsr-params-with ID...: every param of out\dsr's GameParam that has a row for each given id (e.g. which params
    /// list the vanilla spells besides Magic and EquipParamGoods), with its row count and id range.</summary>
    public static int ParamsWith(string[] args)
    {
        var dsr = GameParams.LoadDsr(DsrWeapons.OutDsr("param", "GameParam", "GameParam.parambnd.dcx"), Program.Paths["smithbox"]);
        var ids = args.Skip(1).Select(int.Parse).ToList();
        foreach (var (name, p) in dsr.Params)
        {
            int have = ids.Count(i => p[i] != null);
            if (have > 0 && p.Rows.Count > 0) Console.WriteLine($"{name}: {have}/{ids.Count} ids; {p.Rows.Count} rows, {p.Rows.Min(r => r.ID)}..{p.Rows.Max(r => r.ID)}");
        }
        return 0;
    }

    /// <summary>dsr-spell-names MSGBND OUT: "id TAB name" for every Magic name (FMG 14) with an id 3000-5999 in an
    /// item.msgbnd (out\dsr's or a kit source's), for dscboot's ATTUNE page (dscboot-spells.tsv next to the DLL).</summary>
    public static int Names(string[] args)
    {
        var msg = new DsrMsg(args[1]);
        var lines = new List<string>();
        for (int id = 3000; id < 6000; id++)
        {
            string n = msg.Get(14, id);
            if (n != "") lines.Add($"{id}\t{n}");
        }
        File.WriteAllLines(args[2], lines);
        Console.WriteLine($"{lines.Count} spell names -> {args[2]}");
        return 0;
    }

    /// <summary>dsr-spell-texts ID...: the spell FMG entries of out\dsr's item.msgbnd for each id (length per FMG).</summary>
    public static int Texts(string[] args)
    {
        var msg = new DsrMsg(DsrWeapons.OutDsr("msg", "ENGLISH", "item.msgbnd.dcx"));
        foreach (int id in args.Skip(1).Select(int.Parse))
            Console.WriteLine($"{id} '{msg.Get(14, id)}': " + string.Join(" ", DsrMsg.SpellFmgs.Where(msg.Ids.Contains).Select(f => $"{f}={msg.Get(f, id).Length}")));
        return 0;
    }
}


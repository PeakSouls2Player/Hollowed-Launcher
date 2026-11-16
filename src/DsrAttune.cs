using SoulsFormats;
using static GearPort.Cells;

namespace GearPort;

/// <summary>
/// dsr-attune-rows [--dsr-param IN] [--attune-out DIR] [--talk-range 1] (2026-11-13): makes GearPort's DSR spell ports
/// attunable at a bonfire. How DSR builds Attune Magic's list (scratch\attune-menu-re\FINDINGS.md, 2026-11-13, OBSERVED in
/// the exe): FrpgMenuDlgMagicEquip walks ShopLineupParam ids [first, last) given by the bonfire talk script's cmd 1:28(10000,
/// 10099), keeps rows with shopType 2 / equipType 4 ("[Attunement] spell", vanilla 10000-10076), and lists the row's equipId
/// if the player holds every material of EquipMtrlSetParam[mtrlId] (vanilla: row = spell id, material01 = the spell x 1).
/// No port had either row, so none was listed. This step adds, for every port in spells.tsv / ds2-spells.tsv (result ok):
///   EquipMtrlSetParam row = the port id (copy of Soul Arrow's 3000, material01 = the port id), and
///   ShopLineupParam row 10100 + n (copy of [Attunement] Soul Arrow 10000, equipId = mtrlId = the port id), ports by id.
/// Rerun-safe: our earlier rows (ShopLineupParam 10100-10298 with shopType 2 / equipType 4, EquipMtrlSetParam rows of port
/// ids) are replaced. Rows 10100+ are outside the vanilla range, so with --talk-range 1 (opt in) the bonfire talk scripts
/// are also written: every cmd 1:28(10000, 10099) becomes (10000, 10299) (byte patch of that one argument; every other byte of
/// each ESD kept; binders from the game's script\talk, written to DIR\script\talk). Default DIR = out\dsr (GameParam in place).
/// </summary>
public static class DsrAttune
{
    const int FirstRow = 10100, RangeLast = 10299, VanillaLast = 10099;

    public static int Run(string[] args)
    {
        string inParam = Program.Paths.GetValueOrDefault("dsr-param") ?? DsrWeapons.OutDsr("param", "GameParam", "GameParam.parambnd.dcx");
        string outDir = Program.Paths.GetValueOrDefault("attune-out") ?? DsrWeapons.OutDsr();
        bool talk = Program.Paths.GetValueOrDefault("talk-range") == "1";
        var ports = new SortedSet<int>();
        foreach (var tsv in new[] { DsrWeapons.OutDsr("spells.tsv"), DsrWeapons.OutDsr("ds2-spells.tsv") })
        {
            if (!File.Exists(tsv)) { Console.Error.WriteLine($"missing {tsv}: run port-dsr-spells / port-dsr-ds2-spells first"); return 1; }
            var lines = File.ReadAllLines(tsv); var head = lines[0].Split('\t');
            int r = Array.IndexOf(head, "result"), d = Array.IndexOf(head, "dsrId");
            foreach (var l in lines.Skip(1)) { var c = l.Split('\t'); if (c.Length > Math.Max(r, d) && c[r] == "ok" && int.TryParse(c[d], out int id)) ports.Add(id); }
        }
        var dsr = GameParams.LoadDsr(inParam, Program.Paths["smithbox"]);
        PARAM shop = dsr["ShopLineupParam"], mtrl = dsr["EquipMtrlSetParam"], magic = dsr["Magic"];
        var shopTpl = shop[10000] ?? throw new InvalidOperationException("no [Attunement] Soul Arrow row 10000");
        var mtrlTpl = mtrl[3000] ?? throw new InvalidOperationException("no EquipMtrlSetParam 3000");
        if (I(shopTpl, "shopType") != 2 || I(shopTpl, "equipType") != 4 || I(shopTpl, "equipId") != 3000) throw new InvalidOperationException("row 10000 is not [Attunement] Soul Arrow");
        var vanillaAttune = shop.Rows.Where(r => r.ID < FirstRow && I(r, "shopType") == 2 && I(r, "equipType") == 4).Select(r => I(r, "equipId")).ToHashSet();
        int removed = shop.Rows.RemoveAll(r => r.ID >= FirstRow && r.ID <= RangeLast - 1 && I(r, "shopType") == 2 && I(r, "equipType") == 4);
        var todo = ports.Where(id => magic[id] != null && !vanillaAttune.Contains(id)).ToList();
        if (todo.Count > RangeLast - FirstRow) { Console.Error.WriteLine($"{todo.Count} ports do not fit 10100-{RangeLast - 1}"); return 1; }
        int n = 0, mtrlAdded = 0;
        var log = new List<string> { "shopRow\tspell\tname" };
        foreach (int id in todo)
        {
            if (mtrl[id] is { } old && I(old, "materialId01") != id) { Console.Error.WriteLine($"EquipMtrlSetParam {id} exists and is not this spell's: refused"); return 1; }
            if (mtrl[id] == null) { var m = Ds1ToDs3.Ds3From1.AddRow(mtrl, mtrlTpl, id, dsr.RowName("Magic", id) ?? ""); Set(m, "materialId01", id); mtrlAdded++; }
            int rowId = FirstRow + n++;
            var s = Ds1ToDs3.Ds3From1.AddRow(shop, shopTpl, rowId, $"[Attunement] {dsr.RowName("Magic", id)}");
            Set(s, "equipId", id); Set(s, "mtrlId", id);
            log.Add($"{rowId}\t{id}\t{dsr.RowName("Magic", id)}");
        }
        var bnd = BND3.Read(inParam);
        foreach (var f in bnd.Files)
        {
            string name = Path.GetFileNameWithoutExtension(f.Name.Replace('\\', '/'));
            if (name == "ShopLineupParam") f.Bytes = shop.Write();
            else if (name == "EquipMtrlSetParam") f.Bytes = mtrl.Write();
        }
        string outParam = Path.Combine(outDir, "param", "GameParam", "GameParam.parambnd.dcx");
        Directory.CreateDirectory(Path.GetDirectoryName(outParam)!);
        bnd.Write(outParam);
        File.WriteAllLines(Path.Combine(outDir, "attune-rows.tsv"), log);
        Console.WriteLine($"attune rows: {n} ShopLineupParam rows {FirstRow}-{FirstRow + n - 1} ({removed} earlier ones replaced), {mtrlAdded} EquipMtrlSetParam rows; {ports.Count - todo.Count} ports skipped (no Magic row or already attunable)  {outParam}");
        if (!talk) { Console.WriteLine($"talk scripts unchanged: rows {FirstRow}+ are listed only with --talk-range 1 (bonfires pass 10000-{VanillaLast})"); return 0; }
        return WidenTalk(Path.Combine(outDir, "script", "talk"));
    }

    // EzState int literal: 0x82 + int32 LE; an argument expression ends with 0xA1
    static byte[] Lit(int v) { var b = new byte[6]; b[0] = 0x82; BitConverter.GetBytes(v).CopyTo(b, 1); b[5] = 0xA1; return b; }

    static int WidenTalk(string outTalk)
    {
        string gameTalk = Path.Combine(Program.Paths["dsr"], "script", "talk");
        byte[] from = Lit(VanillaLast), to = Lit(RangeLast), first = Lit(10000);
        int files = 0, esds = 0, cmds = 0;
        Directory.CreateDirectory(outTalk);
        foreach (var path in Directory.GetFiles(gameTalk, "*.talkesdbnd.dcx"))
        {
            var bnd = BND3.Read(path); bool any = false;
            foreach (var f in bnd.Files.Where(f => f.Name.EndsWith(".esd")))
            {
                ESD esd; try { esd = ESD.Read(f.Bytes); } catch { continue; }
                int want = esd.StateGroups.Values.SelectMany(g => g.Values).SelectMany(s => s.EntryCommands.Concat(s.WhileCommands).Concat(s.ExitCommands))
                    .Count(c => c.CommandBank == 1 && c.CommandID == 28 && c.Arguments.Count == 2 && c.Arguments[0].SequenceEqual(first) && c.Arguments[1].SequenceEqual(from));
                if (want == 0) continue;
                // patch exactly those arguments: the (10000, 10099) pair as it sits in the file, first literal then second
                var bytes = f.Bytes; int hits = 0;
                for (int i = 0; i + 12 <= bytes.Length; i++)
                    if (bytes.AsSpan(i, 6).SequenceEqual(from) && FirstBefore(bytes, i, first)) { to.CopyTo(bytes, i); hits++; i += 5; }
                if (hits != want) throw new InvalidOperationException($"{Path.GetFileName(path)} {f.Name}: {want} cmd 1:28(10000, 10099), {hits} byte matches: refused");
                f.Bytes = bytes; any = true; esds++; cmds += hits;
            }
            if (!any) continue;
            bnd.Write(Path.Combine(outTalk, Path.GetFileName(path))); files++;
        }
        Console.WriteLine($"talk range: {cmds} cmd 1:28(10000, 10099) -> (10000, {RangeLast}) in {esds} ESDs, {files} binders  {outTalk}");
        return 0;
    }

    /// <summary>dsr-attune-check DIR: DIR\script\talk binders against the game's: same files and names, every non-ESD file
    /// byte-equal, every ESD the same length and differing only in the 4 bytes of each patched literal (10099 -> 10299).</summary>
    public static int Check(string[] args)
    {
        string dir = Path.Combine(Program.WithoutOptions(args)[1], "script", "talk"), gameTalk = Path.Combine(Program.Paths["dsr"], "script", "talk");
        int bad = 0, files = 0, patched = 0;
        foreach (var path in Directory.GetFiles(dir, "*.talkesdbnd.dcx"))
        {
            var a = BND3.Read(Path.Combine(gameTalk, Path.GetFileName(path))); var b = BND3.Read(path); files++;
            if (a.Files.Count != b.Files.Count) { Console.WriteLine($"{Path.GetFileName(path)}: {a.Files.Count} vs {b.Files.Count} files"); bad++; continue; }
            for (int k = 0; k < a.Files.Count; k++)
            {
                var fa = a.Files[k]; var fb = b.Files[k];
                if (fa.Name != fb.Name || fa.ID != fb.ID || fa.Bytes.Length != fb.Bytes.Length) { Console.WriteLine($"{Path.GetFileName(path)} {fa.Name}: name / id / length differ"); bad++; continue; }
                var diffs = Enumerable.Range(0, fa.Bytes.Length).Where(i => fa.Bytes[i] != fb.Bytes[i]).ToList();
                if (diffs.Count == 0) continue;
                // every differing byte must lie in a 10099 literal of the original that is 10299 in the copy
                var lits = new HashSet<int>();
                foreach (int i in diffs)
                {
                    int s = Enumerable.Range(Math.Max(0, i - 5), 6).FirstOrDefault(j => j + 6 <= fa.Bytes.Length && fa.Bytes.AsSpan(j, 6).SequenceEqual(Lit(VanillaLast)) && fb.Bytes.AsSpan(j, 6).SequenceEqual(Lit(RangeLast)), -1);
                    if (s < 0) { Console.WriteLine($"{Path.GetFileName(path)} {fa.Name}: byte 0x{i:X} differs outside a patched literal"); bad++; break; }
                    lits.Add(s);
                }
                patched += lits.Count;
            }
        }
        Console.WriteLine($"attune check: {files} binders, {patched} literals 10099 -> {RangeLast}, {bad} problems");
        return bad == 0 ? 0 : 1;
    }

    // the 10000 literal is the command's first argument: within 64 bytes before the second one (argument table entries sit between)
    static bool FirstBefore(byte[] b, int i, byte[] first)
    {
        for (int j = Math.Max(0, i - 64); j + first.Length <= i; j++) if (b.AsSpan(j, first.Length).SequenceEqual(first)) return true;
        return false;
    }
}

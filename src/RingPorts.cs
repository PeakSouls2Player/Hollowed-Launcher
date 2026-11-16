using SoulsFormats;
using static GearPort.Cells;

namespace GearPort;

/// <summary>
/// port-rings [--to dsr|ds3|ds2|all] [--build DS3BUILD] [--pack PACK --sandbox DIR] (2026-11-10): the DSR ↔ DS3 rings of Rules/ring-ports.tsv as new rings
/// in the target game. Each one clones the target's template ring (EquipParamAccessory + its SpEffectParam row), points it
/// at its own SpEffect row with the line's fields written, and gets the source game's name and descriptions.
/// <list type="bullet">
/// <item>DSR: out\dsr\param\GameParam\GameParam.parambnd.dcx and out\dsr\msg\ENGLISH\item.msgbnd.dcx (FMG 13 name, 23 short,
/// 27 long), saved first to out\dsr\backup-pre-rings-TIME.</item>
/// <item>DS3: BUILD\Data0.bdt (Bonfire's data\ds3-build) and BUILD\msg\engus\item_dlc1/2.msgbnd.dcx (same FMG ids), saved
/// first to BUILD\..\ds3-build-backup-before-rings-TIME.</item>
/// </list>
/// Add-only and repeatable: a row at the line's id is replaced only when it is GearPort's (row name "GearPort ring ..."),
/// any other row there stops the run. Writes out\ring-ports.tsv (one line per ring and target).
/// <para>Every ring in every game (2026-11-15, Michael: special abilities carry over where possible; only a truly impossible
/// effect gets a tag, and the ring still exists in the game's inventory): a line with a no_effect reason (10th column) is
/// an INERT carry: the template's accessory row with no effect (DS3: refId -1; DSR: its own SpEffect row, the template's
/// reset by the line's sets, see <see cref="Line.OwnSpEffect"/>), its own name and texts, and the long
/// description ends with "No effect in DS1: why" (DS3 likewise). A set "acc.FIELD=value" writes the accessory row instead
/// of the SpEffect (acc.accessoryGroup=-1: a port cloned from DS3's Life Ring would otherwise share its ring group).
/// With --pack PACK --sandbox DIR the same run also does port-rings-ds2 (the DS3 rings in the Collection DS2 pack).</para>
/// </summary>
public static class RingPorts
{
    public sealed record Line(string StdId, string Name, string From, int FromId, string To, int ToId, int Template, string Sets, string Why, string NoEffect = "", string Note = "")
    {
        public bool Inert => NoEffect.Length > 0;
        /// <summary>Whether the ring gets its own SpEffect row. DSR: yes, even an inert carry (every vanilla DSR ring has a refId, none
        /// -1, so the carry keeps the template's row reset to no effect by its sets); DS3: not for an inert carry (refId -1, as DS3's
        /// covenant accessories 10040-10080).</summary>
        public bool OwnSpEffect => !Inert || To == "dsr";
    }

    /// <summary>"DS1" / "DS2" / "DS3": the game's name in the item texts (the item standard's labels).</summary>
    public static string Label(string game) => game switch { "dsr" => "DS1", "ds2" => "DS2", _ => "DS3" };

    /// <summary>The long description of a port whose effect is not the source's exactly (note column, 2026-11-16, Michael: flag
    /// approximations in the ring's text): the source text, then "In DS1: note".</summary>
    public static string NoteText(string description, string game, string note) =>
        (description.TrimEnd().Length > 0 ? description.TrimEnd() + "\n\n" : "") + $"In {Label(game)}: {note}";

    /// <summary>The long description of an inert carry: the source text, then "No effect in GAME: why".</summary>
    public static string NoEffectText(string description, string game, string why) =>
        (description.TrimEnd().Length > 0 ? description.TrimEnd() + "\n\n" : "") + $"No effect in {Label(game)}: {why}";

    public static int DsrSp(int toId) => 2400 + (toId - 200);
    public static int Ds3Sp(int toId) => 112_500_000 + (toId - 25000) * 100;
    static readonly int[] Fmgs = [13, 23, 27];   // accessory name, short description, long description (DSR and DS3)

    public static List<Line> Load() =>
        File.ReadLines(Path.Combine(AppContext.BaseDirectory, "Rules", "ring-ports.tsv")).Where(l => l.Length > 0 && !l.StartsWith('#'))
            .Select(l => l.Split('\t')).Select(c => new Line(c[0], c[1], c[2], int.Parse(c[3]), c[4], int.Parse(c[5]), int.Parse(c[6]), c[7], c[8], c.Length > 9 ? c[9].Trim() : "", c.Length > 10 ? c[10].Trim() : "")).ToList();

    public static int Run()
    {
        string to = Program.Paths.GetValueOrDefault("to", "all");
        if (to == "ds2") return RingPortsDs2.Run();
        var lines = Load().Where(l => to == "all" || l.To == to).ToList();
        var dsrText = Ds1ToDs3.Ds3From1.Ds1Text();
        var ds3Text = ItemText.FromBinders(Program.Paths["ds3-msg"]);
        // DS2 rings (2026-11-10): DS2's own item FMGs (vanilla extract, data\ds2\menu\text\english): name, short, long
        var ds2Fmg = new Dictionary<int, FMG?>();
        FMG? Ds2Fmg(int fmg) => ds2Fmg.TryGetValue(fmg, out var f) ? f : ds2Fmg[fmg] =
            (fmg switch { 13 => "itemname", 23 => "simpleexplanation", _ => "detailedexplanation" }) is var n
            && Path.Combine(Program.Paths["data"], "ds2", "menu", "text", "english", n + ".fmg") is var path && File.Exists(path) ? FMG.Read(path) : null;
        string Text(Line l, int fmg) => l.From switch
        {
            "dsr" => dsrText.Get(fmg, l.FromId),
            // a DS2 +N ring (Dispelling Ring+1, 40140001) has no text of its own: its base ring's (40140000), 2026-11-16
            "ds2" => (Ds2Fmg(fmg)?.Entries.FirstOrDefault(e => e.ID == l.FromId)?.Text?.Trim() is { Length: > 0 } t0 ? t0
                      : Ds2Fmg(fmg)?.Entries.FirstOrDefault(e => e.ID == l.FromId - l.FromId % 10)?.Text?.Trim()) ?? "",
            _ => ds3Text.GetDs3(fmg, l.FromId),
        };
        var log = new List<string> { "std_id\tname\tfrom\tfromId\tto\ttoId\tspEffect\tresult\tnotes" };
        string stamp = DateTime.Now.ToString("yyyyMMdd-HHmm");
        int failed = 0;

        if (lines.Any(l => l.To == "dsr"))
        {
            string paramPath = DsrWeapons.OutDsr("param", "GameParam", "GameParam.parambnd.dcx"), msgPath = DsrWeapons.OutDsr("msg", "ENGLISH", "item.msgbnd.dcx");
            string backup = DsrWeapons.OutDsr($"backup-pre-rings-{stamp}");
            Directory.CreateDirectory(backup);
            File.Copy(paramPath, Path.Combine(backup, "GameParam.parambnd.dcx"));
            File.Copy(msgPath, Path.Combine(backup, "item.msgbnd.dcx"));
            var bnd = BND3.Read(paramPath);
            var dsr = GameParams.LoadDsr(paramPath, Program.Paths["smithbox"]);
            var msg = new DsrMsg(msgPath);
            failed += Port(lines.Where(l => l.To == "dsr"), dsr["EquipParamAccessory"], dsr["SpEffectParam"], "refId", DsrSp, Text,
                (fmg, id, t) => msg.Set(fmg, id, t), log);
            foreach (var f in bnd.Files)
                if (Path.GetFileNameWithoutExtension(f.Name.Replace('\\', '/')) is "EquipParamAccessory" or "SpEffectParam" && dsr.Params.TryGetValue(Path.GetFileNameWithoutExtension(f.Name.Replace('\\', '/')), out var p))
                    f.Bytes = p.Write();
            AtomicFile.Save(paramPath, t => bnd.Write(t));
            msg.Write(msgPath);
        }

        if (lines.Any(l => l.To == "ds3"))
        {
            if (!Program.Paths.TryGetValue("build", out var build) || !File.Exists(Path.Combine(build, "Data0.bdt")))
            { Console.Error.WriteLine("port-rings --to ds3 needs --build DIR (ds3-build with Data0.bdt)"); return 1; }
            string backup = Path.GetFullPath(Path.Combine(build, "..", $"ds3-build-backup-before-rings-{stamp}"));
            Directory.CreateDirectory(Path.Combine(backup, "msg", "engus"));
            File.Copy(Path.Combine(build, "Data0.bdt"), Path.Combine(backup, "Data0.bdt"));
            string[] msgs = ["item_dlc1.msgbnd.dcx", "item_dlc2.msgbnd.dcx"];
            foreach (string m in msgs.Where(m => File.Exists(Path.Combine(build, "msg", "engus", m)))) File.Copy(Path.Combine(build, "msg", "engus", m), Path.Combine(backup, "msg", "engus", m));
            var reg = new Ds1ToDs3.Ds3Regulation(Path.Combine(build, "Data0.bdt"));
            var put = new List<(int Fmg, int Id, string Text)>();
            failed += Port(lines.Where(l => l.To == "ds3"), reg["EquipParamAccessory"], reg["SpEffectParam"], "refId", Ds3Sp, Text, (fmg, id, t) => put.Add((fmg, id, t)), log);
            reg.Save("EquipParamAccessory", "SpEffectParam");
            foreach (string m in msgs)
            {
                string path = Path.Combine(build, "msg", "engus", m);
                if (!File.Exists(path)) continue;
                var b = BND4.Read(path);
                foreach (var g in put.GroupBy(x => x.Fmg))
                {
                    var f = b.Files.FirstOrDefault(x => x.ID == g.Key);
                    if (f == null) continue;
                    var fmg = FMG.Read(f.Bytes);
                    fmg.Entries.RemoveAll(e => g.Any(x => x.Id == e.ID));
                    fmg.Entries.AddRange(g.Select(x => new FMG.Entry(x.Id, x.Text)));
                    fmg.Entries.Sort((a, c) => a.ID.CompareTo(c.ID));
                    f.Bytes = fmg.Write();
                }
                b.Write(path, new DCX.DcxDfltCompressionInfo(DCX.DfltCompressionPreset.DCX_DFLT_10000_44_9));
            }
        }

        string outLog = Path.Combine(Program.Paths["out"], "ring-ports.tsv");
        File.WriteAllLines(outLog, log);
        Console.WriteLine($"rings: {log.Count - 1 - failed} ported ({lines.Count(l => l.Inert)} of them inert carries), {failed} failed → {outLog}");
        // 2026-11-15: one run makes every game's rings: the DS2 pack's too when its sandbox is given
        if (to == "all" && Program.Paths.ContainsKey("pack") && Program.Paths.ContainsKey("sandbox"))
        {
            Console.WriteLine("== port-rings-ds2");
            if (RingPortsDs2.Run() is int rc and not 0) return rc;
        }
        return failed > 0 ? 2 : 0;
    }

    static int Port(IEnumerable<Line> lines, PARAM acc, PARAM sp, string refField, Func<int, int> spId, Func<Line, int, string> text, Action<int, int, string> setText, List<string> log)
    {
        int failed = 0;
        // menu order (2026-11-16): ported rings list after the game's own rings, by origin game then origin id. They used to
        // keep the template ring's sortId (duplicates among the natives; a save writer without the key stored 0).
        int nativeMax = acc.Rows.Where(r => r.Name?.StartsWith("GearPort ring") != true && Has(r, "sortId")).Select(r => I(r, "sortId")).DefaultIfEmpty(0).Max();
        var rank = lines.OrderBy(x => x.From switch { "dsr" => 0, "ds2" => 1, _ => 2 }).ThenBy(x => x.FromId).Select((x, i) => (x.ToId, i)).ToDictionary(t => t.ToId, t => t.i);
        foreach (var l in lines)
        {
            string Log(string result, string notes) => $"{l.StdId}\t{l.Name}\t{l.From}\t{l.FromId}\t{l.To}\t{l.ToId}\t{(l.OwnSpEffect ? spId(l.ToId) : "-")}\t{result}\t{notes}";
            int sid = spId(l.ToId);
            var tAcc = acc[l.Template]; var tSp = tAcc == null ? null : sp[I(tAcc, refField)];
            if (tAcc == null || tSp == null && l.OwnSpEffect) { log.Add(Log("FAILED", $"template ring {l.Template} or its SpEffect missing")); failed++; continue; }
            if (acc[l.ToId] is { } a0 && a0.Name?.StartsWith("GearPort ring") != true || sp[sid] is { } s0 && s0.Name?.StartsWith("GearPort ring") != true)
            { log.Add(Log("FAILED", $"id {l.ToId} or SpEffect {sid} is taken by a row that is not GearPort's")); failed++; continue; }
            acc.Rows.RemoveAll(r => r.ID == l.ToId); sp.Rows.RemoveAll(r => r.ID == sid);
            var a = Clone(acc, tAcc, l.ToId, $"GearPort ring {l.Name}");
            // a real port (and a DSR inert carry, see OwnSpEffect) gets its own SpEffect row; a DS3 inert carry none (refId -1)
            var s = l.OwnSpEffect ? Clone(sp, tSp!, sid, $"GearPort ring {l.Name}") : null;
            Set(a, refField, s == null ? -1 : sid);
            if (Has(a, "sortId")) Set(a, "sortId", nativeMax + 100 + rank[l.ToId]);
            foreach (string f in new[] { "vagrantItemLotId", "vagrantBonusEneDropItemLotId", "vagrantItemEneDropItemLotId" }) if (Has(a, f)) Set(a, f, -1);
            var notes = new List<string> { $"template {l.Template}" };
            if (l.Inert) notes.Add("INERT: no effect");
            foreach (var kv in l.Sets.Split(';', StringSplitOptions.RemoveEmptyEntries).Select(x => x.Split('=')))
            {
                // acc.FIELD: the accessory row (ring group etc.); otherwise the SpEffect row
                var row = kv[0].StartsWith("acc.") ? a : s;
                string field = kv[0].StartsWith("acc.") ? kv[0][4..] : kv[0];
                if (row == null) { notes.Add($"field {field} skipped: an inert carry has no SpEffect"); continue; }
                if (!Has(row, field)) { notes.Add($"field {field} not in this game: skipped"); continue; }
                Set(row, field, double.Parse(kv[1], System.Globalization.CultureInfo.InvariantCulture));
            }
            acc.Rows.Add(a);
            if (s != null) sp.Rows.Add(s);
            acc.Rows = acc.Rows.OrderBy(r => r.ID).ToList(); sp.Rows = sp.Rows.OrderBy(r => r.ID).ToList();
            foreach (int fmg in Fmgs)
            {
                string t = text(l, fmg);
                if (fmg == 13 && t == "") t = l.Name;
                if (fmg == 27 && l.Inert) t = NoEffectText(t, l.To, l.NoEffect);
                else if (fmg == 27 && l.Note.Length > 0) t = NoteText(t, l.To, l.Note);
                if (t != "") setText(fmg, l.ToId, t);
                else notes.Add($"no source text in FMG {fmg}");
            }
            notes.Add("icon: the template's (FALLBACK)");
            log.Add(Log("ok", string.Join("; ", notes)));
        }
        return failed;
    }

    static PARAM.Row Clone(PARAM p, PARAM.Row src, int id, string name)
    {
        var r = new PARAM.Row(id, name, p.AppliedParamdef);
        for (int i = 0; i < src.Cells.Count; i++) r.Cells[i].Value = src.Cells[i].Value;
        return r;
    }
}

using Lordran.Tools.Formats;
using SoulsFormats;
using static GearPort.Cells;

namespace GearPort;

/// <summary>
/// port-goods [--to dsr|ds3|all] --build DS3BUILD (2026-11-10): consumables a game lacks, from Rules/goods-ports.tsv, the
/// way port-rings does rings. Each line clones a target-game goods row (the template: use animation, weight, sort,
/// icon, behaviour) and, when the template's effect is a SpEffect (refCategory 2), that SpEffect too, then writes the
/// line's sets ("sp.field=value" on the cloned SpEffect, "g.field=value" on the goods row; target-game field names).
/// A bullet template (thrown items) keeps the template's bullet. Text (name, short, long) is the source game's.
/// Ids: DSR goods 1200+ (SpEffect 2600 + (id - 1200)), DS3 goods 1300+ (SpEffect 112,600,000 + (id - 1300) x 100).
/// A row is replaced only when its name starts with "GearPort goods". Backups like port-rings'; log out\goods-ports.tsv.
/// "award:GOODS[xN]" in sets (2026-11-16, <see cref="GoodsAward"/>): using the item gives N of the target's goods GOODS
/// through an ItemLotParam row (DSR 9,570,000 + (id - 1200), DS3 9,570,000 + (id - 1300)) and common event 9570, written
/// to out\dsr\event\common.emevd.dcx (from the DSR install's stock file, --dsr-common) and BUILD\event\common.emevd.dcx
/// (from Bonfire's data\ds3\event, --ds3-common); the long description ends "Use to receive: NAME.".
/// </summary>
public static class GoodsPorts
{
    public sealed record Line(string StdId, string Name, string From, int FromId, string To, int ToId, int Template, string Sets, string Why)
    {
        /// <summary>"award:GOODS[xN]" in sets (2026-11-16): using the item awards N of the target game's goods GOODS (see
        /// <see cref="GoodsAward"/>); the template must be a usable SpEffect item (DSR Purging Stone 274, DS3 Forked Pale Tongue 368).</summary>
        public (int Goods, int Num)? Award => Sets.Split(';', StringSplitOptions.TrimEntries).FirstOrDefault(s => s.StartsWith("award:")) is { } a
            ? (a[6..].Split('x') is var p ? (int.Parse(p[0]), p.Length > 1 ? int.Parse(p[1]) : 1) : default) : null;
    }

    /// <summary>A game's item lots for award goods: the lot cloned (goods category, one item, no get-flag so it repeats),
    /// its item id and count fields, the lot id of a goods id, the target game's goods name, and the awards made.</summary>
    public sealed record Lots(PARAM Lot, int Template, string ItemField, string NumField, Func<int, int> Id, Func<int, string> GoodsName, List<GoodsAward.Award> Made);
    public static int DsrLot(int toId) => 9_570_000 + (toId - 1200);
    public static int Ds3Lot(int toId) => 9_570_000 + (toId - 1300);

    public static int DsrSp(int toId) => 2600 + (toId - 1200);
    public static int Ds3Sp(int toId) => 112_600_000 + (toId - 1300) * 100;
    /// <summary>A thrown item's own bullets and attacks (DSR Bullet / AtkParam_Pc ids; the hit bullet is id + 1).</summary>
    public static int DsrBullet(int toId) => 9_500_000 + (toId - 1200) * 10;

    /// <summary>A game's bullet and attack params for thrown goods (template refCategory 1 = a Bullet id): the item gets its
    /// own copy of the template's bullet (id), its hit bullet (id + 1) and their attacks (same ids in AtkParam_Pc), so
    /// "b.field" (bullet), "h.field" (hit bullet, else the bullet) and "a.field" (the attack that hits) change only it.</summary>
    public sealed record Shots(PARAM Bullet, PARAM Atk, Func<int, int> Id, string HitField, string AtkField);
    static int[] Fmgs = [10, 20, 24];   // goods name, short description, long description (DSR and DS3); weapons 11, 21, 25
    /// <summary>port-ammo (2026-11-10): the same port for arrows and bolts, EquipParamWeapon rows (Rules/ammo-ports.tsv,
    /// "g.field" sets on the weapon row: damage atkBase*/attackBase*, status spEffectBehaviorId0).</summary>
    static bool Ammo;

    public static int RunAmmo() { Ammo = true; Fmgs = [11, 21, 25]; return Run(); }

    public static List<Line> Load() =>
        File.ReadLines(Path.Combine(AppContext.BaseDirectory, "Rules", Ammo ? "ammo-ports.tsv" : "goods-ports.tsv")).Where(l => l.Length > 0 && !l.StartsWith('#'))
            .Select(l => l.Split('\t')).Select(c => new Line(c[0], c[1], c[2], int.Parse(c[3]), c[4], int.Parse(c[5]), int.Parse(c[6]), c[7], c[8])).ToList();

    public static int Run()
    {
        string to = Program.Paths.GetValueOrDefault("to", "all");
        var lines = Load().Where(l => to == "all" || l.To == to).ToList();
        var dsrText = Ds1ToDs3.Ds3From1.Ds1Text();
        var ds3Text = ItemText.FromBinders(Program.Paths["ds3-msg"]);
        var ds2Fmg = new Dictionary<int, FMG?>();
        FMG? Ds2Fmg(int fmg) => ds2Fmg.TryGetValue(fmg, out var f) ? f : ds2Fmg[fmg] =
            (fmg switch { 10 or 11 => "itemname", 20 or 21 => "simpleexplanation", _ => "detailedexplanation" }) is var n
            && Path.Combine(Program.Paths["data"], "ds2", "menu", "text", "english", n + ".fmg") is var path && File.Exists(path) ? FMG.Read(path) : null;
        string Text(Line l, int fmg) => l.From switch
        {
            "dsr" => dsrText.Get(fmg, l.FromId),
            "ds2" => Ds2Fmg(fmg)?.Entries.FirstOrDefault(e => e.ID == l.FromId)?.Text?.Trim() ?? "",
            _ => ds3Text.GetDs3(fmg, l.FromId),
        };
        var log = new List<string> { "std_id\tname\tfrom\tfromId\tto\ttoId\tspEffect\tresult\tnotes" };
        string stamp = DateTime.Now.ToString("yyyyMMdd-HHmm");
        int failed = 0;

        if (lines.Any(l => l.To == "dsr"))
        {
            string paramPath = DsrWeapons.OutDsr("param", "GameParam", "GameParam.parambnd.dcx"), msgPath = DsrWeapons.OutDsr("msg", "ENGLISH", "item.msgbnd.dcx");
            string backup = DsrWeapons.OutDsr($"backup-pre-goods-{stamp}");
            Directory.CreateDirectory(backup);
            File.Copy(paramPath, Path.Combine(backup, "GameParam.parambnd.dcx"));
            File.Copy(msgPath, Path.Combine(backup, "item.msgbnd.dcx"));
            var bnd = BND3.Read(paramPath);
            var dsr = GameParams.LoadDsr(paramPath, Program.Paths["smithbox"]);
            var msg = new DsrMsg(msgPath);
            // award goods: lot cloned from Eingyi's Egg Vermifuge lot 1280 (goods, 1 item, getItemFlagId -1)
            var lots = new Lots(dsr["ItemLotParam"], 1280, "lotItemId01", "lotItemNum01", DsrLot, id => dsrText.Get(10, id), []);
            failed += Port(lines.Where(l => l.To == "dsr"), dsr[Ammo ? "EquipParamWeapon" : "EquipParamGoods"], dsr["SpEffectParam"], "refId", DsrSp, Text, (fmg, id, t) => msg.Set(fmg, id, t), log,
                new Shots(dsr["Bullet"], dsr["AtkParam_Pc"], DsrBullet, "HitBulletID", "atkId_Bullet"), Ammo ? null : lots);
            foreach (var f in bnd.Files)
                if (Path.GetFileNameWithoutExtension(f.Name.Replace('\\', '/')) is "EquipParamGoods" or "EquipParamWeapon" or "SpEffectParam" or "Bullet" or "AtkParam_Pc" or "ItemLotParam" && dsr.Params.TryGetValue(Path.GetFileNameWithoutExtension(f.Name.Replace('\\', '/')), out var p))
                    f.Bytes = p.Write();
            AtomicFile.Save(paramPath, t => bnd.Write(t));
            msg.Write(msgPath);
            // the award event: out\dsr\event\common.emevd.dcx, rebuilt from the install's stock file (read only)
            string evOut = DsrWeapons.OutDsr("event", "common.emevd.dcx");
            if (!Ammo && (lots.Made.Count > 0 || File.Exists(evOut)))
            {
                if (File.Exists(evOut)) File.Copy(evOut, Path.Combine(backup, "common.emevd.dcx"));
                Console.WriteLine(GoodsAward.Dsr(Program.Paths.GetValueOrDefault("dsr-common", Path.Combine(Ds1ToDs3.Ds3From1.Dsr, "event", "common.emevd.dcx")), evOut, lots.Made));
            }
        }

        if (lines.Any(l => l.To == "ds3"))
        {
            if (!Program.Paths.TryGetValue("build", out var build) || !File.Exists(Path.Combine(build, "Data0.bdt")))
            { Console.Error.WriteLine("port-goods --to ds3 needs --build DIR (ds3-build with Data0.bdt)"); return 1; }
            string backup = Path.GetFullPath(Path.Combine(build, "..", $"ds3-build-backup-before-goods-{stamp}"));
            Directory.CreateDirectory(Path.Combine(backup, "msg", "engus"));
            File.Copy(Path.Combine(build, "Data0.bdt"), Path.Combine(backup, "Data0.bdt"));
            string[] msgs = ["item_dlc1.msgbnd.dcx", "item_dlc2.msgbnd.dcx"];
            foreach (string m in msgs.Where(m => File.Exists(Path.Combine(build, "msg", "engus", m)))) File.Copy(Path.Combine(build, "msg", "engus", m), Path.Combine(backup, "msg", "engus", m));
            var reg = new Ds1ToDs3.Ds3Regulation(Path.Combine(build, "Data0.bdt"));
            var put = new List<(int Fmg, int Id, string Text)>();
            // award goods: lot cloned from vanilla 4500 (Forked Pale Tongue's Pale Tongue lot: goods, getItemFlagId -1)
            var lots = new Lots(reg["ItemLotParam"], 4500, "ItemLotId1", "LotItemNum1", Ds3Lot, id => ds3Text.GetDs3(10, id), []);
            failed += Port(lines.Where(l => l.To == "ds3"), reg[Ammo ? "EquipParamWeapon" : "EquipParamGoods"], reg["SpEffectParam"], "refId_default", Ds3Sp, Text, (fmg, id, t) => put.Add((fmg, id, t)), log,
                new Shots(reg["Bullet"], reg["AtkParam_Pc"], Ds3Sp, "hitBulletId", "atkBullet_Id"), Ammo ? null : lots);
            reg.Save(Ammo ? "EquipParamWeapon" : "EquipParamGoods", "SpEffectParam", "Bullet", "AtkParam_Pc", "ItemLotParam");
            // the award event: BUILD\event\common.emevd.dcx, rebuilt from Bonfire's extracted stock data\ds3\event\common.emevd.dcx
            string evOut = Path.Combine(build, "event", "common.emevd.dcx");
            if (!Ammo && (lots.Made.Count > 0 || File.Exists(evOut)))
            {
                if (File.Exists(evOut)) File.Copy(evOut, Path.Combine(backup, "common.emevd.dcx"));
                Console.WriteLine(GoodsAward.Ds3(Program.Paths.GetValueOrDefault("ds3-common", Path.Combine(Program.Paths["data"], "ds3", "event", "common.emevd.dcx")), evOut, lots.Made));
            }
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

        string outLog = Path.Combine(Program.Paths["out"], Ammo ? "ammo-ports.tsv" : "goods-ports.tsv");
        File.WriteAllLines(outLog, log);
        foreach (string x in log.Skip(1)) Console.WriteLine(x);
        Console.WriteLine($"goods: {log.Count - 1 - failed} ported, {failed} failed → {outLog}");
        return failed > 0 ? 2 : 0;
    }

    static int Port(IEnumerable<Line> lines, PARAM goods, PARAM sp, string refField, Func<int, int> spId, Func<Line, int, string> text, Action<int, int, string> setText, List<string> log, Shots? shots = null, Lots? lots = null)
    {
        int failed = 0;
        foreach (var l in lines)
        {
            int sid = spId(l.ToId);
            string Log(string result, string notes) => $"{l.StdId}\t{l.Name}\t{l.From}\t{l.FromId}\t{l.To}\t{l.ToId}\t{sid}\t{result}\t{notes}";
            var tG = goods[l.Template];
            if (tG == null) { log.Add(Log("FAILED", $"template goods {l.Template} missing")); failed++; continue; }
            bool spRef = I(tG, "refCategory") == 2;
            var tSp = spRef ? sp[I(tG, refField)] : null;
            if (spRef && tSp == null) { log.Add(Log("FAILED", $"template SpEffect {I(tG, refField)} missing")); failed++; continue; }
            if (goods[l.ToId] is { } g0 && g0.Name?.StartsWith("GearPort goods") != true || spRef && sp[sid] is { } s0 && s0.Name?.StartsWith("GearPort goods") != true)
            { log.Add(Log("FAILED", $"id {l.ToId} or SpEffect {sid} is taken by a row that is not GearPort's")); failed++; continue; }
            var award = l.Award;
            PARAM.Row? lotRow = null;
            if (award is { } aw)
            {
                int lotId = lots?.Id(l.ToId) ?? 0;
                if (lots == null) { log.Add(Log("FAILED", "award: not for this kind of port")); failed++; continue; }
                if (!spRef) { log.Add(Log("FAILED", $"award: template {l.Template} is not a SpEffect item (refCategory 2)")); failed++; continue; }
                if (lots.Lot[lotId] is { } l0 && l0.Name?.StartsWith("GearPort goods") != true) { log.Add(Log("FAILED", $"award: lot {lotId} is taken by a row that is not GearPort's")); failed++; continue; }
                if (lots.Lot[lots.Template] is not { } tl) { log.Add(Log("FAILED", $"award: template lot {lots.Template} missing")); failed++; continue; }
                if (goods[aw.Goods] == null || lots.GoodsName(aw.Goods) == "") { log.Add(Log("FAILED", $"award: goods {aw.Goods} is not in this game")); failed++; continue; }
                lots.Lot.Rows.RemoveAll(r => r.ID == lotId);
                lotRow = Clone(lots.Lot, tl, lotId, $"GearPort goods {l.Name} award");
                Set(lotRow, lots.ItemField, aw.Goods);
                Set(lotRow, lots.NumField, aw.Num);
            }
            // an award row rebuilt over GearPort's own keeps the icon and sort a later step gave it (port-dsr-icons)
            (int Icon, int Sort)? keep = award != null && goods[l.ToId] is { } old ? (I(old, "iconId"), I(old, "sortId")) : null;
            goods.Rows.RemoveAll(r => r.ID == l.ToId);
            if (spRef) sp.Rows.RemoveAll(r => r.ID == sid);
            var g = Clone(goods, tG, l.ToId, $"GearPort goods {l.Name}");
            PARAM.Row? s = spRef ? Clone(sp, tSp!, sid, $"GearPort goods {l.Name}") : null;
            if (s != null) Set(g, refField, sid);
            var sets = l.Sets.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(x => x.Split('=')).ToList();
            PARAM.Row? b = null, h = null, a = null;
            if (!spRef && I(tG, "refCategory") == 1 && shots != null && sets.Any(kv => kv[0][..2] is "b." or "h." or "a."))
            {
                string? why = CloneShot(shots, I(tG, refField), shots.Id(l.ToId), l.Name, out b, out h, out a);
                if (why != null) { log.Add(Log("FAILED", why)); failed++; continue; }
                Set(g, refField, shots.Id(l.ToId));
            }
            var notes = new List<string> { $"template {l.Template}" + (spRef ? "" : b != null ? $" (own bullets {shots!.Id(l.ToId)}+)" : " (bullet/none: template's effect kept)") };
            foreach (var kv in sets.Where(kv => !kv[0].StartsWith("award:")))
            {
                var (row, field) = kv[0][..2] switch
                {
                    "g." => (g, kv[0][2..]), "b." => (b, kv[0][2..]), "h." => (h ?? b, kv[0][2..]), "a." => (a, kv[0][2..]),
                    _ => (s, kv[0].StartsWith("sp.") ? kv[0][3..] : kv[0]),
                };
                if (row == null) { notes.Add($"{kv[0]}: no row to set (template is not a SpEffect / bullet item)"); continue; }
                if (!Has(row, field)) { notes.Add($"field {field} not in this game: skipped"); continue; }
                Set(row, field, double.Parse(kv[1], System.Globalization.CultureInfo.InvariantCulture));
            }
            if (keep is { } k) { Set(g, "iconId", k.Icon); Set(g, "sortId", k.Sort); }
            if (lotRow != null)
            {
                lots!.Lot.Rows.Add(lotRow);
                lots.Lot.Rows = lots.Lot.Rows.OrderBy(r => r.ID).ToList();
                lots.Made.Add(new GoodsAward.Award(l.ToId, lotRow.ID, sid));
                notes.Add($"award: lot {lotRow.ID} = goods {award!.Value.Goods} {lots.GoodsName(award.Value.Goods)} x{award.Value.Num}" + (keep != null ? "; icon/sort kept" : ""));
            }
            goods.Rows.Add(g);
            goods.Rows = goods.Rows.OrderBy(r => r.ID).ToList();
            if (s != null) { sp.Rows.Add(s); sp.Rows = sp.Rows.OrderBy(r => r.ID).ToList(); }
            foreach (int fmg in Fmgs)
            {
                string t = text(l, fmg);
                if (fmg == 10 && t == "") t = l.Name;
                // an inert carry (why starts "No effect in GAME: ...") says so in its long description, as ring ports do (2026-11-16)
                if (fmg == Fmgs[2] && l.Why.StartsWith("No effect in", StringComparison.OrdinalIgnoreCase))
                    t = (t.TrimEnd() + "\n\n" + l.Why.Split(". ")[0].TrimEnd('.') + ".").TrimStart('\n');
                if (fmg == Fmgs[2] && award is { } a2)
                    t = (t.TrimEnd() + "\n\nUse to receive: " + lots!.GoodsName(a2.Goods) + (a2.Num > 1 ? $" x{a2.Num}" : "") + ".").TrimStart('\n');
                if (t != "") setText(fmg, l.ToId, t);
                else notes.Add($"no source text in FMG {fmg}");
            }
            notes.Add("icon: the template's (FALLBACK)");
            log.Add(Log("ok", string.Join("; ", notes)));
        }
        return failed;
    }

    /// <summary>Copies the template bullet (and its hit bullet) and the attack that hits to the item's own ids; replaces
    /// only rows GearPort made before. Returns why not, or null.</summary>
    static string? CloneShot(Shots x, int templateBullet, int id, string name, out PARAM.Row? b, out PARAM.Row? h, out PARAM.Row? a)
    {
        b = h = a = null;
        var tb = x.Bullet[templateBullet];
        if (tb == null) return $"template bullet {templateBullet} missing";
        var th = I(tb, x.HitField) is int hid and > 0 ? x.Bullet[hid] : null;
        var hitter = th ?? tb;
        var ta = I(hitter, x.AtkField) is int aid and > 0 ? x.Atk[aid] : null;
        foreach (var (p, i) in new[] { (x.Bullet, id), (x.Bullet, id + 1), (x.Atk, id), (x.Atk, id + 1) })
            if (p[i] is { } r && r.Name?.StartsWith("GearPort goods") != true) return $"{(p == x.Bullet ? "Bullet" : "AtkParam_Pc")} {i} is taken by a row that is not GearPort's";
        x.Bullet.Rows.RemoveAll(r => r.ID == id || r.ID == id + 1);
        x.Atk.Rows.RemoveAll(r => r.ID == id || r.ID == id + 1);
        b = Clone(x.Bullet, tb, id, $"GearPort goods {name}");
        if (th != null) { h = Clone(x.Bullet, th, id + 1, $"GearPort goods {name} hit"); Set(b, x.HitField, id + 1); x.Bullet.Rows.Add(h); }
        if (ta != null)
        {
            a = Clone(x.Atk, ta, id + 1, $"GearPort goods {name}");
            Set(hitter == tb ? b : h!, x.AtkField, id + 1);
            if (th != null && I(tb, x.AtkField) == ta.ID) Set(b, x.AtkField, id + 1);   // DS3 urns: the flying urn hits with the same attack
            x.Atk.Rows.Add(a);
        }
        x.Bullet.Rows.Add(b);
        x.Bullet.Rows = x.Bullet.Rows.OrderBy(r => r.ID).ToList();
        x.Atk.Rows = x.Atk.Rows.OrderBy(r => r.ID).ToList();
        return null;
    }

    static PARAM.Row Clone(PARAM p, PARAM.Row src, int id, string name)
    {
        var r = new PARAM.Row(id, name, p.AppliedParamdef);
        for (int i = 0; i < src.Cells.Count; i++) r.Cells[i].Value = src.Cells[i].Value;
        return r;
    }
}

using System.Text.RegularExpressions;
using SoulsFormats;
using static GearPort.Cells;

namespace GearPort;

/// <summary>
/// spell-look-audit OUT.tsv (2026-11-15, Michael: "the spell animations ported dont match the original game and the icons for
/// the spells dont match the source game"): one row per ported spell per host game, read-only. Hosts as installed: DSR =
/// out\dsr GameParam, DS3 = --ds3-host (BonfireCollection ds3-build Data0.bdt), DS2 = --ds2-host (Ds2Collection pack
/// title\enc_regulation.bnd.dcx). Sources = the vanilla params (DSR install, ds3-reg, ds2-reg).
/// Per port: the icon (own vs the template's), the host's cast motion and hand / projectile effect (the template's or not),
/// the source spell's own motion / hand FX / projectile FX and how many vanilla spells of the source game share each
/// ("unique" = 1, "few" = 2-3, "generic" = more): DSR / DS3 cast motion = Magic.refType (Motion Category: an animation slot
/// per school in the player's anibnd), hand FX = DSR sfxVariationId / DS3 CastSfx1, projectile FX = the first bullet's
/// sfxId_Bullet / sfxIdBullet; DS2 cast motion = SpellParam single1HNormalAnimIdSpellCasting (+ chanting), hand FX = sfx0Id.
/// </summary>
public static class SpellLookAudit
{
    record Row(string Host, int Id, string Name, string Src, int SrcId, int Template);

    public static int Run(string[] args)
    {
        string outPath = Program.WithoutOptions(args)[1];
        string dsrVanilla = Path.Combine(Program.Paths["dsr"], "param", "GameParam", "GameParam.parambnd.dcx");
        string ds3Host = Program.Paths.GetValueOrDefault("ds3-host", @"C:\Modding\BonfireCollection\data\ds3-build\Data0.bdt");
        string ds2Host = Program.Paths.GetValueOrDefault("ds2-host", @"C:\Modding\Ds2Collection\pack\title\enc_regulation.bnd.dcx");
        string sb = Program.Paths["smithbox"];
        var s1 = GameParams.LoadDsr(dsrVanilla, sb);
        var s3 = GameParams.LoadDs3(Program.Paths["ds3-reg"], sb);
        var s2 = GameParams.LoadDs2(Program.Paths["ds2-reg"], sb);
        var hR = GameParams.LoadDsr(DsrWeapons.OutDsr("param", "GameParam", "GameParam.parambnd.dcx"), sb);
        var h3 = GameParams.LoadDs3(ds3Host, sb);
        var h2 = GameParams.LoadDs2(BND4.Read(Lordran.Tools.Formats.Ds2RegulationCipher.Decrypt(File.ReadAllBytes(ds2Host))), sb);

        // ---- the port lists
        var rows = new List<Row>();
        List<string[]> Tsv(string p) => File.ReadAllLines(p).Where(l => l.Length > 0 && !l.StartsWith('#')).Select(l => l.Split('\t')).ToList();
        int Lead(string s) => int.TryParse(Regex.Match(s ?? "", @"-?\d+").Value, out int v) ? v : 0;
        foreach (var (file, src) in new[] { ("spells.tsv", "ds3"), ("ds2-spells.tsv", "ds2") })
            foreach (var c in Tsv(DsrWeapons.OutDsr(file)).Skip(1).Where(c => c.Length > 4 && c[2] == "ok"))
                rows.Add(new("dsr", int.Parse(c[3]), c[1], src, int.Parse(c[0]), Lead(c[4])));
        string ds3Out = Path.Combine(Program.Paths["out"], "ds3");
        foreach (var (file, src) in new[] { ("spells.tsv", "ds1"), ("ds2-spells.tsv", "ds2") })
            foreach (var c in Tsv(Path.Combine(ds3Out, file)).Skip(1).Where(c => c.Length > 4 && c[3] == "ok"))
                rows.Add(new("ds3", int.Parse(c[2]), c[1], src, int.Parse(c[0]), Lead(Regex.Match(c[4], @"template (\d+)").Groups[1].Value)));
        foreach (var c in Tsv(Path.Combine(Program.Paths["out"], "ds2", "spells.tsv")).Skip(1).Where(c => c.Length > 4 && c[2] == "ok"))
            rows.Add(new("ds2", int.Parse(c[3]), c[1], "ds3", int.Parse(c[0]), Lead(c[4])));
        // the 20 DS1 -> DS2 ports (Echoes' SpellPorter, Ds2Collection ds1spells): source by name in DSR, template unknown
        int[] ds1InDs2 = [31650000, 31705000, 31760000, 31800000, 31805000, 31850000, 32550000, 32555000, 32600000, 32850000, 32900000,
                          32905000, 32955000, 33525000, 33680000, 33700000, 33760000, 33765000, 34860000, 34870000];
        var dsrByName = s1["Magic"].Rows.GroupBy(r => s1.RowName("Magic", r.ID) ?? "").Where(g => g.Key.Length > 0).ToDictionary(g => g.Key, g => g.First().ID, StringComparer.OrdinalIgnoreCase);
        // their sources (2026-11-15): DSCollection's data\items\spell-ports.tsv ("ds2 ITEM key dsr DSRID Name ...")
        var ds1Src = new Dictionary<int, (int Id, string Name)>();
        string catalog = Program.Paths.GetValueOrDefault("spell-ports", @"C:\Modding\DSCollection\data\items\spell-ports.tsv");
        if (File.Exists(catalog))
            foreach (var c in File.ReadLines(catalog).Where(l => !l.StartsWith('#')).Select(l => l.Split('\t')))
                if (c.Length > 5 && c[0] == "ds2" && c[3] == "dsr" && int.TryParse(c[1], out int it) && int.TryParse(c[4], out int sid)) ds1Src[it] = (sid, c[5]);
        foreach (int id in ds1InDs2)
        {
            string n = ds1Src.TryGetValue(id, out var m) ? m.Name : h2.RowName("ItemParam", id) ?? "";
            rows.Add(new("ds2", id, n, "ds1", ds1Src.TryGetValue(id, out var m2) ? m2.Id : dsrByName.TryGetValue(n, out int sid) ? sid : 0, 0));
        }

        // ---- source-side shares
        Dictionary<int, int> Count(IEnumerable<int> vals) => vals.Where(v => v > 0).GroupBy(v => v).ToDictionary(g => g.Key, g => g.Count());
        int B1(PARAM.Row m) => I(m, "refCategory") == 1 && s1["Bullet"][I(m, "refId")] is { } b ? I(b, "sfxId_Bullet") : -1;
        int B3(GameParams g, PARAM.Row m) { for (int k = 1; k <= 4; k++) if (I(m, $"refCategory{k}") == 1 && g["Bullet"][I(m, $"refId{k}")] is { } b) return I(b, "sfxIdBullet"); return -1; }
        var mag1 = s1["Magic"].Rows.Where(r => r.ID >= 3000 && r.ID < 6000).ToList();
        var mot1 = Count(mag1.Select(r => I(r, "refType") + 1)); var hand1 = Count(mag1.Select(r => I(r, "sfxVariationId"))); var proj1 = Count(mag1.Select(B1));
        var mag3 = s3["Magic"].Rows.Where(r => s3["EquipParamGoods"][r.ID] != null).ToList();
        var mot3 = Count(mag3.Select(r => I(r, "refType") + 1)); var hand3 = Count(mag3.Select(r => I(r, "CastSfx1"))); var proj3 = Count(mag3.Select(r => B3(s3, r)));
        var sp2 = s2["SpellParam"].Rows.ToList();
        var mot2 = Count(sp2.Select(r => I(r, "single1HNormalAnimIdSpellCasting"))); var hand2 = Count(sp2.Select(r => I(r, "sfx0Id")));
        string Share(Dictionary<int, int> d, int v) => v <= 0 ? "none" : d.GetValueOrDefault(v) switch { <= 1 => "unique", <= 3 => "few", _ => "generic" };

        var outL = new List<string> { "host\tid\tname\tsourceGame\tsourceId\ttemplate\ticonNow\ticonState\tmotionNow\tmotionState\thandFxNow\thandFxState\tprojFxNow\tprojFxState\tsrcMotion\tsrcMotionShare\tsrcHandFx\tsrcHandFxShare\tsrcProjFx\tsrcProjFxShare" };
        foreach (var r in rows)
        {
            string iconNow = "", iconState = "", motNow = "", motState = "", handNow = "", handState = "", projNow = "", projState = "";
            if (r.Host == "dsr" && hR["Magic"][r.Id] is { } m)
            {
                var t = hR["Magic"][r.Template];
                iconNow = I(m, "iconId").ToString(); iconState = t != null && I(t, "iconId") == I(m, "iconId") ? "template" : "own";
                motNow = I(m, "refType").ToString(); motState = t != null && I(t, "refType") == I(m, "refType") ? "template" : "other";
                handNow = I(m, "sfxVariationId").ToString(); handState = t != null && I(t, "sfxVariationId") == I(m, "sfxVariationId") ? "template" : "other";
                int pb = I(m, "refCategory") == 1 && hR["Bullet"][I(m, "refId")] is { } b ? I(b, "sfxId_Bullet") : -1;
                int tb = t != null && I(t, "refCategory") == 1 && hR["Bullet"][I(t, "refId")] is { } tb0 ? I(tb0, "sfxId_Bullet") : -1;
                projNow = pb.ToString(); projState = pb <= 0 ? "none" : pb == tb ? "template" : "other";
            }
            else if (r.Host == "ds3" && h3["Magic"][r.Id] is { } m3)
            {
                var t = h3["Magic"][r.Template];
                int gi = h3["EquipParamGoods"][r.Id] is { } g ? I(g, "iconId") : -1, ti = h3["EquipParamGoods"][r.Template] is { } tg ? I(tg, "iconId") : -2;
                iconNow = gi.ToString(); iconState = gi == ti ? "template" : "own";
                motNow = I(m3, "refType").ToString(); motState = t != null && I(t, "refType") == I(m3, "refType") ? "template" : "other";
                handNow = I(m3, "CastSfx1").ToString(); handState = t != null && I(t, "CastSfx1") == I(m3, "CastSfx1") ? "template" : "other";
                int pb = B3(h3, m3), tb = t != null ? B3(h3, t) : -1;
                projNow = pb.ToString(); projState = pb <= 0 ? "none" : pb == tb ? "template" : "other";
            }
            else if (r.Host == "ds2" && h2["SpellParam"][r.Id] is { } s)
            {
                var item = h2["ItemParam"][r.Id];
                int ic = item != null ? I(item, "iconId") : -1;
                iconNow = ic.ToString(); iconState = ic == r.Id ? "own" : "template";
                var t = r.Template > 0 ? h2["SpellParam"][r.Template] : null;
                motNow = $"{I(s, "single1HNormalAnimIdSpellChanting")}/{I(s, "single1HNormalAnimIdSpellCasting")}";
                int cast = I(s, "single1HNormalAnimIdSpellCasting");
                motState = t != null ? (I(t, "single1HNormalAnimIdSpellCasting") == cast ? "template" : "other") : (mot2.GetValueOrDefault(cast) > 0 ? "a DS2 spell's" : "own");
                handNow = I(s, "sfx0Id").ToString();
                handState = t != null ? (I(t, "sfx0Id") == I(s, "sfx0Id") ? "template" : "other") : (hand2.GetValueOrDefault(I(s, "sfx0Id")) > 0 ? "a DS2 spell's" : "own");
                projNow = "-"; projState = "n/a (DS2 BulletParam effects not compared)";
            }
            else { iconState = "host row missing"; }
            // source side
            string sMot = "", sMotSh = "", sHand = "", sHandSh = "", sProj = "", sProjSh = "";
            if (r.Src == "ds1" && s1["Magic"][r.SrcId] is { } d1)
            {
                sMot = I(d1, "refType").ToString(); sMotSh = Share(mot1, I(d1, "refType") + 1);
                sHand = I(d1, "sfxVariationId").ToString(); sHandSh = Share(hand1, I(d1, "sfxVariationId"));
                sProj = B1(d1).ToString(); sProjSh = Share(proj1, B1(d1));
            }
            else if (r.Src == "ds3" && s3["Magic"][r.SrcId] is { } d3)
            {
                sMot = I(d3, "refType").ToString(); sMotSh = Share(mot3, I(d3, "refType") + 1);
                sHand = I(d3, "CastSfx1").ToString(); sHandSh = Share(hand3, I(d3, "CastSfx1"));
                sProj = B3(s3, d3).ToString(); sProjSh = Share(proj3, B3(s3, d3));
            }
            else if (r.Src == "ds2" && s2["SpellParam"][r.SrcId] is { } d2)
            {
                int cast = I(d2, "single1HNormalAnimIdSpellCasting");
                sMot = $"{I(d2, "single1HNormalAnimIdSpellChanting")}/{cast}"; sMotSh = Share(mot2, cast);
                sHand = I(d2, "sfx0Id").ToString(); sHandSh = Share(hand2, I(d2, "sfx0Id"));
                sProj = "-"; sProjSh = "n/a";
            }
            else sMot = "source row not found";
            outL.Add(string.Join('\t', r.Host, r.Id, r.Name, r.Src, r.SrcId, r.Template, iconNow, iconState, motNow, motState, handNow, handState, projNow, projState, sMot, sMotSh, sHand, sHandSh, sProj, sProjSh));
        }
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outPath))!);
        File.WriteAllLines(outPath, outL);
        Console.WriteLine($"spell-look-audit: {rows.Count} ports -> {outPath}");
        foreach (var g in rows.GroupBy(r => (r.Host, r.Src))) Console.WriteLine($"  {g.Key.Src} -> {g.Key.Host}: {g.Count()}");
        return 0;
    }
}

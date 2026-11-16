using SoulsFormats;
using static GearPort.Cells;

namespace GearPort;

/// <summary>
/// port-dsr-spells: the DS3 spells DSR lacks, after port-dsr-armor (reads and rewrites out\dsr).
/// <list type="bullet">
/// <item>A DSR spell is a Magic row (refId = its bullet or effect, refType) plus a goods row of the same id (goodsType 5,
/// the item that is attuned or sold). OBSERVED: Soul Arrow 3000 = Magic 3000 (refId 3000) = goods 3000.</item>
/// <item>Each new spell clones the DSR template of Rules/ds3-dsr-spell-templates.tsv (hand-picked, same school; the
/// cast, projectile and damage stay the template's) at a free id of the template's own thousand block, step 10 (INFERRED:
/// sorceries 3xxx, pyromancies 4xxx, miracles 5xxx), so the school's casting tool still applies.</item>
/// <item>Numbers from DS3: requirements and slots as they are; casts = template casts × √(DS3 FP of the template's DS3
/// namesake ÷ DS3 FP of the spell), clamped to 0.5-1.5× (as the DS2 port), when the template has a DS3 namesake.</item>
/// <item>Behaviour from DS3: the template's bullet chain (Magic refId → HitBulletID ...) and their AtkParam_Pc rows are
/// cloned at <see cref="RefBase"/> + spell id × 100 + j (tagged "GearPort ...", removed on a rerun), and each cloned
/// bullet takes the DS3 spell's bullet behaviour at the same place in the chain (Ds1ToDs3.Spells.BulletBehaviour, the
/// same field map read the other way: flight, homing, hit size, spread, damping). Damage: the template's × DS3 attack
/// of the spell ÷ DS3 attack of the template's DS3 namesake (largest AtkParam_Pc total along the chain), when there is
/// one. The template's cast animation, FFX and sounds stay (FALLBACK).</item>
/// <item>Text: names, and the long description from DS3's caption; sold by Griggs, Laurentius and Petrus (free rows of
/// their shop blocks), DSR's own template price.</item>
/// </list>
/// </summary>
public static class DsrSpells
{
    /// <summary>First id of GearPort's cloned spell bullets and attacks in DSR Bullet / AtkParam_Pc (+ spell id × 100 + j).
    /// DSR's own rows stay below it (checked on every run).</summary>
    public const int RefBase = 90_000_000;
    static readonly string[] AtkR = ["atkPhys", "atkMag", "atkFire", "atkThun"];
    static readonly string[] Atk3 = ["AtkPhys", "AtkMag", "AtkFire", "AtkThun", "atkDark"];

    /// <summary>The optional 4th rule column "cast": a DSR spell whose cast effect (Magic sfxVariationId: Soul Arrow 90, Dark
    /// Bead 6, Gravelord Sword Dance 45, ...) the port takes instead of its template's, where the template's does not fit the
    /// source spell's colour (2026-11-03 cast-effect audit). "-" or empty = the template's.</summary>
    internal static Dictionary<string, string> CastRules(string path) =>
        WeaponMap.Tsv(path).Skip(1).Where(c => c.Length > 3 && c[3] is { Length: > 0 } v && v != "-")
            .ToDictionary(c => Survey.Norm(c[0]), c => c[3]);

    /// <summary>2026-11-11: a port must not inherit its DSR template's covenant lock (Darkmoon Blade 5910: vowType8 only, so
    /// Dark Weapon / Resonant Weapon cast for Darkmoon members alone; cast kit r9). Sets every vowType0-15 the template has to 1;
    /// returns a note when something changed, else "".</summary>
    internal static string OpenCovenants(PARAM.Row m)
    {
        int opened = 0;
        for (int v = 0; v <= 15; v++)
            if (Has(m, $"vowType{v}") && I(m, $"vowType{v}") == 0) { Set(m, $"vowType{v}", 1); opened++; }
        return opened > 0 ? $"template's covenant lock removed ({opened} vowType flags on)" : "";
    }

    internal static string Cast(PARAM.Row m, Dictionary<string, string> casts, Dictionary<string, PARAM.Row> dsrByName, string name)
    {
        if (!casts.TryGetValue(Survey.Norm(name), out var c)) return "";
        if (!dsrByName.TryGetValue(Survey.Norm(c), out var from)) return $"; cast: no DSR spell \"{c}\" (the template's)";
        int was = I(m, "sfxVariationId");
        Set(m, "sfxVariationId", I(from, "sfxVariationId"));
        return $"; cast effect of {from.ID} {c} (sfxVariationId {was}→{I(m, "sfxVariationId")})";
    }

    /// <summary>DSR bullets of a Magic row in firing order (refCategory 1: refId, then each HitBulletID).</summary>
    public static List<PARAM.Row> DsrChain(GameParams dsr, PARAM.Row magic)
    {
        var list = new List<PARAM.Row>();
        if (I(magic, "refCategory") != 1) return list;
        for (int id = I(magic, "refId"); id > 0 && list.Count < 6 && dsr["Bullet"][id] is { } b && !list.Contains(b); id = I(b, "HitBulletID")) list.Add(b);
        return list;
    }

    /// <summary>DS3 bullets of a Magic row in firing order (the first bullet ref, then each hitBulletId).</summary>
    public static List<PARAM.Row> Ds3Chain(GameParams ds3, PARAM.Row magic)
    {
        var list = new List<PARAM.Row>();
        for (int s = 1; s <= 4 && list.Count == 0; s++)
        {
            if (I(magic, $"refCategory{s}") != 1) continue;
            for (int id = I(magic, $"refId{s}"); id > 0 && list.Count < 6 && ds3["Bullet"][id] is { } b && !list.Contains(b); id = I(b, "hitBulletId")) list.Add(b);
        }
        return list;
    }

    static double Ds3Atk(GameParams ds3, List<PARAM.Row> chain) =>
        chain.Select(b => ds3["AtkParam_Pc"][I(b, "atkBullet_Id")] is { } a ? Atk3.Sum(f => Get(a, f)) : 0).DefaultIfEmpty(0).Max();

    /// <summary>Clones the template's DSR bullet chain for spell <paramref name="spellId"/> with the DS3 spell's behaviour
    /// and scaled damage; returns the new first bullet id (or 0: nothing to clone) and a note.</summary>
    static (int First, string Note) CloneBehaviour(GameParams dsr, GameParams ds3, PARAM.Row template, PARAM.Row? template3, PARAM.Row src, int spellId, string name)
    {
        var cR = DsrChain(dsr, template);
        var c3 = Ds3Chain(ds3, src);
        if (cR.Count == 0) return (0, c3.Count > 0 ? "behaviour: the template's (it fires no bullet)" : "behaviour: the template's (no bullet)");
        if (c3.Count == 0) return (0, "behaviour: the template's (the DS3 spell fires no bullet)");
        double a3 = Ds3Atk(ds3, c3), aT = template3 != null ? Ds3Atk(ds3, Ds3Chain(ds3, template3)) : 0;
        double k = a3 > 0 && aT > 0 ? a3 / aT : 1;
        PARAM bullet = dsr["Bullet"], atk = dsr["AtkParam_Pc"];
        int baseId = RefBase + spellId * 100, j = 0;
        var newIds = cR.Select(_ => baseId + j++).ToList();
        // Magic refId is an s16 (2026-11-04 verify-dsr-spells: 29 ports held 32767, the clamped RefBase id, so they pointed at no
        // bullet): the first bullet takes the first free Bullet id after the spell id in its thousand block, as DSR's own
        // spells keep their bullet near their id (Soul Arrow 3000 -> Bullet 3000). The rest of the chain (s32 links) stays at RefBase.
        int first = spellId + 1, blockEnd = spellId / 1000 * 1000 + 1000;
        while (first < blockEnd && bullet[first] != null) first++;
        if (first >= blockEnd || first > short.MaxValue) throw new InvalidOperationException($"{name}: no free Bullet id after {spellId} in its block for the s16 refId");
        newIds[0] = first;
        var atkIds = new Dictionary<int, int>();
        int paired = 0;
        for (int i = 0; i < cR.Count; i++)
        {
            var b = Clone(bullet, cR[i], newIds[i], $"GearPort {name} (Bullet from {cR[i].ID})");
            if (i < c3.Count)
            {
                foreach (var (f3, fR) in Ds1ToDs3.Spells.BulletBehaviour)
                    if (Has(b, fR) && Has(c3[i], f3)) Set(b, fR, Get(c3[i], f3));
                paired++;
            }
            Set(b, "HitBulletID", i + 1 < cR.Count ? newIds[i + 1] : I(cR[i], "HitBulletID"));
            int oldAtk = I(cR[i], "atkId_Bullet");
            if (oldAtk > 0 && atk[oldAtk] is { } ta)
            {
                if (!atkIds.TryGetValue(oldAtk, out int na))
                {
                    na = baseId + j++;
                    if (j > 100) throw new InvalidOperationException($"{name}: more than 100 cloned rows");
                    var a = Clone(atk, ta, na, $"GearPort {name} (AtkParam_Pc from {oldAtk})");
                    foreach (string f in AtkR) Set(a, f, Math.Round(Get(ta, f) * k));
                    atk.Rows.Add(a);
                    atkIds[oldAtk] = na;
                }
                Set(b, "atkId_Bullet", na);
            }
            bullet.Rows.Add(b);
        }
        string chain = cR.Count != c3.Count ? $", chain DSR {cR.Count} vs DS3 {c3.Count}: {paired} paired" : "";
        return (newIds[0], $"behaviour: DS3's own on {paired} bullet(s){chain}; attack ×{k:0.###}" + (aT > 0 ? $" (DS3 {a3} vs template's namesake {aT})" : " (template's)"));
    }

    public static int Run()
    {
        var ds3 = GameParams.LoadDs3(Program.Paths["ds3-reg"], Program.Paths["smithbox"]);
        var ds3Text = ItemText.FromBinders(Program.Paths["ds3-msg"]);
        string paramPath = DsrWeapons.OutDsr("param", "GameParam", "GameParam.parambnd.dcx"), msgPath = DsrWeapons.OutDsr("msg", "ENGLISH", "item.msgbnd.dcx");
        if (!File.Exists(paramPath)) { Console.Error.WriteLine("run port-dsr-weapons first"); return 1; }
        var paramBnd = BND3.Read(paramPath);
        var dsr = GameParams.LoadDsr(paramPath, Program.Paths["smithbox"]);
        var msg = new DsrMsg(msgPath);
        var magic = dsr["Magic"]; var goods = dsr["EquipParamGoods"]; var shop = dsr["ShopLineupParam"];
        // a rerun starts from no GearPort spells: they are the rows tagged in their name
        magic.Rows.RemoveAll(r => r.Name?.StartsWith("GearPort ") == true);
        goods.Rows.RemoveAll(r => r.Name?.StartsWith("GearPort ") == true);
        dsr["Bullet"].Rows.RemoveAll(r => r.Name?.StartsWith("GearPort ") == true);
        dsr["AtkParam_Pc"].Rows.RemoveAll(r => r.Name?.StartsWith("GearPort ") == true);
        if (dsr["Bullet"].Rows.Any(r => r.ID >= RefBase) || dsr["AtkParam_Pc"].Rows.Any(r => r.ID >= RefBase))
        { Console.Error.WriteLine($"DSR Bullet/AtkParam_Pc already has rows at {RefBase}+ that are not GearPort's: refusing"); return 2; }
        var ours = magic.Rows.Select(r => r.ID).ToHashSet();

        var dsrByName = magic.Rows.Where(r => r.ID < 10000 && msg.Get(14, r.ID) != "").GroupBy(r => Survey.Norm(msg.Get(14, r.ID))).ToDictionary(g => g.Key, g => g.First());
        var ds3Spells = ds3["Magic"].Rows.Select(r => (Row: r, Name: ds3Text.GetDs3(10, r.ID))).Where(t => t.Name != "")
            .OrderBy(t => ds3Text.IsDs3Dlc(10, t.Row.ID)).ThenBy(t => t.Row.ID).ToList();
        var ds3ByName = ds3Spells.GroupBy(t => Survey.Norm(t.Name)).ToDictionary(g => g.Key, g => g.First().Row);
        var rules = WeaponMap.Tsv(Path.Combine(AppContext.BaseDirectory, "Rules", "ds3-dsr-spell-templates.tsv")).Skip(1).ToDictionary(c => Survey.Norm(c[0]), c => c[1]);
        var casts = CastRules(Path.Combine(AppContext.BaseDirectory, "Rules", "ds3-dsr-spell-templates.tsv"));

        var standard = File.Exists(Path.Combine(AppContext.BaseDirectory, "Rules", "spell-standard.tsv")) ? SpellStandard.Load() : new();
        var lines = new List<string> { "ds3Id\tname\tresult\tdsrId\ttemplate\tnotes" };
        var shopItems = new Dictionary<int, List<(int, int, int, string)>>();   // school → items
        int ok = 0, same = 0, missing = 0;
        foreach (var (src, name) in ds3Spells.GroupBy(t => Survey.Norm(t.Name)).Select(g => g.First()))
        {
            if (dsrByName.TryGetValue(Survey.Norm(name), out var own)) { lines.Add($"{src.ID}\t{name}\tsame\t{own.ID}\t\t"); same++; continue; }
            if (!rules.TryGetValue(Survey.Norm(name), out string? tName) || !dsrByName.TryGetValue(Survey.Norm(tName), out var t))
            { lines.Add($"{src.ID}\t{name}\tno template\t\t\tadd it to Rules/ds3-dsr-spell-templates.tsv"); missing++; continue; }
            // DLC spells fill the block from the top down, so the ids given to the base game's spells and to the DS2 port
            // (port-dsr-ds2-spells, which takes the next free ids after this step) stay where they were.
            bool dlc = ds3Text.IsDs3Dlc(10, src.ID);
            int block = t.ID / 1000 * 1000, id = dlc ? block + 990 : block, step = dlc ? -10 : 10;
            while (id >= block && id < block + 1000 && (magic[id] != null || goods[id] != null)) id += step;
            if (id < block || id >= block + 1000) { lines.Add($"{src.ID}\t{name}\tno free id\t\t{t.ID} {tName}\t"); missing++; continue; }

            var m = Clone(magic, t, id, "GearPort " + name);
            Set(m, "requirementIntellect", I(src, "requirementIntellect")); Set(m, "requirementFaith", I(src, "requirementFaith"));
            Set(m, "slotLength", Math.Max(1, I(src, "slotLength")));
            string note = OpenCovenants(m);
            string castNote = Cast(m, casts, dsrByName, name);
            if (ds3ByName.TryGetValue(Survey.Norm(tName), out var t3) && Get(t3, "refIdFpCost1") > 0 && Get(src, "refIdFpCost1") > 0)
            {
                double k = Math.Clamp(Math.Sqrt(Get(t3, "refIdFpCost1") / Get(src, "refIdFpCost1")), 0.5, 1.5);
                Set(m, "maxQuantity", Math.Max(1, Math.Round(Get(t, "maxQuantity") * k)));
                note = $"casts {I(t, "maxQuantity")}→{I(m, "maxQuantity")} (FP {I(src, "refIdFpCost1")} vs {tName} {I(t3, "refIdFpCost1")})";
            }
            // the shared spell standard (Rules/spell-standard.tsv, DSCollection) wins: flat slots and casts
            if ((standard.FirstOrDefault(e => e.Ds3 == src.ID) ?? standard.FirstOrDefault(e => Survey.Norm(e.Name) == Survey.Norm(name))) is { } st)
            { Set(m, "slotLength", st.Slots); Set(m, "maxQuantity", st.Casts); note = $"standard: slots {st.Slots}, casts {st.Casts}"; }
            // stock DSR spells take 1 or 2 slots (2026-11-04 verify-dsr-spells: DS2 Climax came in with 4)
            if (I(m, "slotLength") > 2) { note += $"; slots {I(m, "slotLength")} -> 2 (DSR's largest)"; Set(m, "slotLength", 2); }
            ds3ByName.TryGetValue(Survey.Norm(tName), out var tm3);
            var (first, bnote) = CloneBehaviour(dsr, ds3, t, tm3, src, id, name);
            if (first > 0) Set(m, "refId", first);
            note = note == "" ? bnote : $"{note}; {bnote}";
            magic.Rows.Add(m);
            // The spell's goods row: magicId = the port's Magic row, refId stays the template's -1 as on every vanilla spell
            // goods row (2026-11-05 p9: with refId = the id, the ports were in the inventory but not in Attune Magic's list,
            // where vanilla Soul Arrow was; INFERRED to be the filter, the only functional difference).
            if (goods[t.ID] is { } tg) { var g = Clone(goods, tg, id, "GearPort " + name); Set(g, "refId", -1); if (Has(g, "magicId")) Set(g, "magicId", id); goods.Rows.Add(g); }

            string caption = DsrMsg.Caption(ds3Text.GetDs3(24, src.ID));
            foreach (int f in DsrMsg.SpellFmgs.Where(msg.Ids.Contains))
            {
                string text = msg.Get(f, t.ID);
                if (text == "") continue;
                msg.Set(f, id, text == tName ? name : text.Contains('\n') && caption != "" ? caption : text.Replace(tName, name));
            }
            (shopItems.TryGetValue(block, out var l) ? l : shopItems[block] = new()).Add((id, 3, DsrShop.Price(shop, t.ID, 3, 2000), name));
            lines.Add($"{src.ID}\t{name}\tok\t{id}\t{t.ID} {tName}\treq int {I(m, "requirementIntellect")} fth {I(m, "requirementFaith")}, slots {I(m, "slotLength")}; {note}{castNote}");
            ok++;
        }
        magic.Rows = magic.Rows.OrderBy(r => r.ID).ToList();
        goods.Rows = goods.Rows.OrderBy(r => r.ID).ToList();
        shop.Rows.RemoveAll(r => I(r, "equipType") == 3 && magic[I(r, "equipId")] is { } mr && mr.Name?.StartsWith("GearPort ") == true);
        if (Program.TestShops)
        {
            var log = new List<string>();
            foreach (var (block, items) in shopItems)
                log.AddRange(block switch
                {
                    3000 => DsrShop.Add(shop, items, (2000, 2099, "Griggs of Vinheim"), (5000, 5099, "Griggs of Vinheim - Logan in DA")),
                    4000 => DsrShop.Add(shop, items, (3000, 3099, "Laurentius"), (3400, 3499, "Quelana of Izalith")),
                    _ => DsrShop.Add(shop, items, (4000, 4099, "Petrus of Thorolund"), (4200, 4299, "Rhea of Thorolund")),
                });
            File.WriteAllLines(DsrWeapons.OutDsr("spell-shops.tsv"), log);
        }
        foreach (var f in paramBnd.Files)
        {
            string n = Path.GetFileNameWithoutExtension(f.Name.Replace('\\', '/'));
            if (n is "Magic" or "EquipParamGoods" or "ShopLineupParam" or "Bullet" or "AtkParam_Pc")
            {
                if (n is "Bullet" or "AtkParam_Pc") dsr[n].Rows = dsr[n].Rows.OrderBy(r => r.ID).ToList();
                f.Bytes = dsr[n].Write();
            }
        }
        AtomicFile.Save(paramPath, t => paramBnd.Write(t));
        msg.Write(msgPath);
        File.WriteAllLines(DsrWeapons.OutDsr("spells.tsv"), lines);
        Console.WriteLine($"DSR spells: {ok} new, {same} already in DSR, {missing} without a template → {DsrWeapons.OutDsr("spells.tsv")}");
        return 0;
    }
}

using SoulsFormats;
using static GearPort.Cells;

namespace GearPort;

/// <summary>
/// verify-dsr-spells: static checks of every GearPort spell in out\dsr (the DS3 and DS2 ports), against the stock DSR params
/// (the install's GameParam.parambnd.dcx.before-spells, read only). Per spell: the Magic refId and the bullet chain resolve
/// (atkId_Bullet, HitBulletID, spEffect ids; a ref that dangles in stock DSR too is a warning), the goods row exists and points
/// back, the school fits the id block (3xxx sorcery = catalyst, 4xxx pyromancy = flame, 5xxx miracle = talisman), requirements
/// slots and casts are sane, the name and a description are in the msg, sfxVariationId is a stock DSR value (the cast rule's
/// source when the rules give one), and no id collides with a stock row. out\dsr\verify-spells.tsv; exit 0 = no failure.
/// </summary>
public static class VerifySpells
{
    public static int Dsr()
    {
        string paramPath = DsrWeapons.OutDsr("param", "GameParam", "GameParam.parambnd.dcx");
        string stockPath = Path.Combine(Program.Paths["dsr"], "param", "GameParam", "GameParam.parambnd.dcx.before-spells");
        if (!File.Exists(stockPath)) stockPath = Path.Combine(Program.Paths["dsr"], "param", "GameParam", "GameParam.parambnd.dcx");
        var dsr = GameParams.LoadDsr(paramPath, Program.Paths["smithbox"]);
        var stock = GameParams.LoadDsr(stockPath, Program.Paths["smithbox"]);
        var msg = new DsrMsg(DsrWeapons.OutDsr("msg", "ENGLISH", "item.msgbnd.dcx"));
        string rules = Path.Combine(AppContext.BaseDirectory, "Rules");
        var casts = DsrSpells.CastRules(Path.Combine(rules, "ds3-dsr-spell-templates.tsv"))
            .Concat(DsrSpells.CastRules(Path.Combine(rules, "ds2-dsr-spell-templates.tsv"))).GroupBy(kv => kv.Key).ToDictionary(g => g.Key, g => g.First().Value);
        var stockMagicByName = stock["Magic"].Rows.Where(r => msg.Get(14, r.ID) != "").GroupBy(r => Survey.Norm(msg.Get(14, r.ID))).ToDictionary(g => g.Key, g => g.First());
        var stockSfxVar = stock["Magic"].Rows.Select(r => I(r, "sfxVariationId")).ToHashSet();
        string sp = dsr.Params.ContainsKey("SpEffectParam") ? "SpEffectParam" : "SpEffect";

        var lines = new List<string> { "id\tname\tresult\tdetail" };
        int ok = 0, warn = 0, fail = 0;
        foreach (var m in dsr["Magic"].Rows.Where(r => r.Name?.StartsWith("GearPort ") == true))
        {
            string name = m.Name!.Replace("GearPort DS2 ", "").Replace("GearPort ", "");
            var f = new List<string>(); var w = new List<string>();
            // refs: a missing row is a warning when the stock param has the same dangling value somewhere (inherited)
            bool StockDangles(string param, string field, int v) =>
                stock[param].Rows.Any(r => Has(r, field) && I(r, field) == v);
            void Ref(string what, string param, string field, int v, string owner)
            {
                if (v <= 0 || dsr[param][v] != null) return;
                if (StockDangles(owner, field, v)) w.Add($"{what} {v} dangles as in stock DSR"); else f.Add($"{what} {v} missing in {param}");
            }
            int refId = I(m, "refId");
            if (refId > 0 && dsr["Bullet"][refId] == null && dsr[sp][refId] == null && dsr["BehaviorParam_PC"]?[refId] == null)
            { if (StockDangles("Magic", "refId", refId)) w.Add($"refId {refId} dangles as in stock DSR"); else f.Add($"refId {refId} resolves nowhere"); }
            foreach (var b in DsrSpells.DsrChain(dsr, m))
            {
                Ref($"bullet {b.ID} atkId_Bullet", "AtkParam_Pc", "atkId_Bullet", I(b, "atkId_Bullet"), "Bullet");
                Ref($"bullet {b.ID} HitBulletID", "Bullet", "HitBulletID", I(b, "HitBulletID"), "Bullet");
                foreach (string s in new[] { "spEffectIDForShooter", "spEffectId0", "spEffectId1", "spEffectId2", "spEffectId3", "spEffectId4" })
                    Ref($"bullet {b.ID} {s}", sp, s, I(b, s), "Bullet");
            }
            // goods
            if (dsr["EquipParamGoods"][m.ID] is not { } g) f.Add("no goods row");
            // as every vanilla spell goods row: magicId = the Magic row, refId -1 (2026-11-05: refId = the id, as this check
            // used to require, kept the ports out of Attune Magic's list in game; DS2 ports also kept the template's magicId)
            else
            {
                if (Has(g, "magicId") && I(g, "magicId") != m.ID) f.Add($"goods magicId {I(g, "magicId")} != {m.ID}");
                if (I(g, "refId") != -1) f.Add($"goods refId {I(g, "refId")} != -1 (vanilla spell goods)");
            }
            // school vs block (the catalyst that casts it)
            int school = I(m, "ezStateBehaviorType"), block = m.ID / 1000;
            int want = block switch { 3 => 0, 4 => 2, 5 => 1, _ => -1 };
            if (want < 0) f.Add($"id {m.ID} outside the 3xxx-5xxx spell blocks");
            else if (school != want) f.Add($"school {school} but block {block}xxx expects {want}");
            // numbers
            int rInt = I(m, "requirementIntellect"), rFth = I(m, "requirementFaith"), slots = I(m, "slotLength"), qty = I(m, "maxQuantity");
            if (rInt > 99 || rFth > 99) f.Add($"requirements INT {rInt} FTH {rFth} above 99");
            else if (rInt > 60 || rFth > 60) w.Add($"requirements INT {rInt} FTH {rFth} above 60");
            if (slots is < 1 or > 2) f.Add($"slots {slots} (stock DSR: 1 or 2)");
            if (qty is < 1 or > 99) f.Add($"casts {qty}");
            // text
            if (msg.Get(14, m.ID) == "" && msg.Get(10, m.ID) == "") f.Add("no name in the msg (FMG 10 / 14)");
            if (new[] { 20, 24, 28, 29 }.All(id => msg.Get(id, m.ID) == "")) w.Add("no description (FMG 20 / 24 / 28 / 29)");
            // hand effect (cast effect variant)
            int sv = I(m, "sfxVariationId");
            if (!stockSfxVar.Contains(sv)) f.Add($"sfxVariationId {sv} is no stock DSR value");
            if (casts.TryGetValue(Survey.Norm(name), out var cn))
            {
                if (!stockMagicByName.TryGetValue(Survey.Norm(cn), out var cr)) f.Add($"cast rule names no DSR spell \"{cn}\"");
                else if (I(cr, "sfxVariationId") != sv) f.Add($"sfxVariationId {sv} but the cast rule ({cn}) gives {I(cr, "sfxVariationId")}");
            }
            // collisions with stock rows
            if (stock["Magic"][m.ID] != null) f.Add("Magic id is a stock row");
            if (stock["EquipParamGoods"][m.ID] != null) f.Add("goods id is a stock row");
            foreach (var b in DsrSpells.DsrChain(dsr, m).Where(b => b.Name?.StartsWith("GearPort ") == true && stock["Bullet"][b.ID] != null)) f.Add($"bullet {b.ID} is a stock row");

            string result = f.Count > 0 ? "FAIL" : w.Count > 0 ? "WARN" : "OK";
            if (f.Count > 0) fail++; else if (w.Count > 0) warn++; else ok++;
            lines.Add($"{m.ID}\t{name}\t{result}\t{string.Join("; ", f.Concat(w))}");
        }
        string outPath = DsrWeapons.OutDsr("verify-spells.tsv");
        File.WriteAllLines(outPath, lines);
        Console.WriteLine($"verify-dsr-spells: {ok} OK, {warn} warnings, {fail} failures (of {ok + warn + fail} GearPort spells; stock {Path.GetFileName(stockPath)})  {outPath}");
        foreach (var l in lines.Skip(1).Where(l => !l.Contains("\tOK\t"))) Console.WriteLine("  " + l);
        return fail == 0 ? 0 : 1;
    }

    /// <summary>
    /// verify-ds2-spells --pack DIR [--spell-ports TSV]: static checks of every DS2 spell port in the Collection DS2 pack (what
    /// players get: its decrypted regulation and text), the ids from DSCollection's data/items/spell-ports.tsv (GearPort's DS3
    /// ports and the Collection's DS1 ports). Per spell: the SpellParam and ItemParam rows exist and are not vanilla rows; the
    /// bullet / damage / soul-consume refs and every bullet's child bullet and damage resolve (a ref that dangles in vanilla too
    /// is a warning); spellCategory 0-4; requirements and slots (1-4, DS2's range) and casts sane; name and description in
    /// the pack's FMGs; sfx0Id is a vanilla hand effect, the cast= source's for GearPort lines that give one. Exit 0 = no failure.
    /// </summary>
    public static int Ds2()
    {
        string pack = Program.Paths["pack"];
        byte[] plain = Lordran.Tools.Formats.Ds2RegulationCipher.Decrypt(File.ReadAllBytes(Path.Combine(pack, "title", "enc_regulation.bnd.dcx")));
        var reg = GameParams.LoadDs2(BND4.Read(plain), Program.Paths["smithbox"]);
        var vanilla = GameParams.LoadDs2(Program.Paths["ds2-reg"], Program.Paths["smithbox"]);
        string text = Path.Combine(pack, "gamedata", "menu", "text", "english");
        var names = FMG.Read(Path.Combine(text, "itemname.fmg"));
        var descs = FMG.Read(Path.Combine(text, "detailedexplanation.fmg"));
        string portsPath = Program.Paths.GetValueOrDefault("spell-ports") ?? @"C:\Modding\DSCollection\data\items\spell-ports.tsv";
        var ports = File.ReadLines(portsPath).Where(l => l.StartsWith("ds2\t")).Select(l => l.Split('\t'))
            .Select(c => (Id: int.Parse(c[1]), From: c[3], Name: c[5])).ToList();
        // cast= ops of GearPort's DS3 -> DS2 rules, by DS3 name
        var castOps = Ds1ToDs3.Ds3From1.Tsv(Path.Combine(AppContext.BaseDirectory, "Rules", "ds3-ds2-spell-templates.tsv"))
            .Where(c => c.Length > 5 && c[5].Contains("cast=")).ToDictionary(c => Survey.Norm(c[1]), c => int.Parse(c[5].Split(',').First(o => o.StartsWith("cast="))[5..]));
        var vanillaSfx = vanilla["SpellParam"].Rows.Select(r => I(r, "sfx0Id")).ToHashSet();
        bool VanillaDangles(string param, string field, int v) => vanilla[param].Rows.Any(r => Has(r, field) && I(r, field) == v);

        var lines = new List<string> { "id\tname\tfrom\tresult\tdetail" };
        int ok = 0, warn = 0, fail = 0;
        foreach (var (id, from, name) in ports)
        {
            var f = new List<string>(); var w = new List<string>();
            var s = reg["SpellParam"][id];
            if (s == null) f.Add("no SpellParam row in the pack");
            if (reg["ItemParam"][id] == null) f.Add("no ItemParam row in the pack");
            if (vanilla["SpellParam"][id] != null || vanilla["ItemParam"][id] != null) f.Add("the id is a vanilla row");
            if (s != null)
            {
                void Ref(string what, string param, string owner, string field, int v)
                {
                    if (v <= 0 || reg[param][v] != null) return;
                    if (VanillaDangles(owner, field, v)) w.Add($"{what} {v} dangles as in vanilla"); else f.Add($"{what} {v} missing in {param}");
                }
                foreach (var (fld, p) in new[] { ("baseSpellBulletId", "BulletParam"), ("baseLeftHandSpellBulletId", "BulletParam"),
                             ("baseSpellDamageId", "PlayerDamageParam"), ("baseLeftHandSpellDamageId", "PlayerDamageParam"), ("soulConsumeParamId", "SpellSoulConsumeParam") })
                    if (Has(s, fld) && reg.Params.ContainsKey(p)) Ref(fld, p, "SpellParam", fld, I(s, fld));
                var seen = new HashSet<int>();
                foreach (string start in new[] { "baseSpellBulletId", "baseLeftHandSpellBulletId" })
                    for (int b = I(s, start); b > 0 && seen.Add(b) && reg["BulletParam"][b] is { } br; b = I(br, "childeBulletId"))
                    {
                        Ref($"bullet {b} childeBulletId", "BulletParam", "BulletParam", "childeBulletId", I(br, "childeBulletId"));
                        Ref($"bullet {b} childeDamageId", "PlayerDamageParam", "BulletParam", "childeDamageId", I(br, "childeDamageId"));
                    }
                int cat = I(s, "spellCategory"), slots = I(s, "equipSlotNum"), casts = I(s, "usageCountLv1");
                if (cat is < 0 or > 4) f.Add($"spellCategory {cat}");
                if (I(s, "intelligence") > 99 || I(s, "faith") > 99) f.Add($"requirements INT {I(s, "intelligence")} FTH {I(s, "faith")} above 99");
                else if (I(s, "intelligence") > 60 || I(s, "faith") > 60) w.Add($"requirements INT {I(s, "intelligence")} FTH {I(s, "faith")} above 60");
                if (slots is < 1 or > 4) f.Add($"slots {slots} (DS2: 1-4)");
                if (casts < 1) f.Add($"casts {casts}");
                int sfx = I(s, "sfx0Id");
                if (!vanillaSfx.Contains(sfx)) f.Add($"sfx0Id {sfx} is no vanilla hand effect");
                if (from == "ds3" && castOps.TryGetValue(Survey.Norm(name), out int castFrom) && vanilla["SpellParam"][castFrom] is { } cs && I(cs, "sfx0Id") != sfx)
                    f.Add($"sfx0Id {sfx} but cast={castFrom} gives {I(cs, "sfx0Id")}");
            }
            if (string.IsNullOrEmpty(names[id])) f.Add("no name in itemname.fmg");
            if (string.IsNullOrEmpty(descs[id])) w.Add("no description in detailedexplanation.fmg");
            string result = f.Count > 0 ? "FAIL" : w.Count > 0 ? "WARN" : "OK";
            if (f.Count > 0) fail++; else if (w.Count > 0) warn++; else ok++;
            lines.Add($"{id}\t{name}\t{from}\t{result}\t{string.Join("; ", f.Concat(w))}");
        }
        string outPath = Path.Combine(Program.Paths["out"], "ds2", "verify-pack-spells.tsv");
        File.WriteAllLines(outPath, lines);
        Console.WriteLine($"verify-ds2-spells: {ok} OK, {warn} warnings, {fail} failures (of {ports.Count} DS2 spell ports in {pack})  {outPath}");
        foreach (var l in lines.Skip(1).Where(l => !l.Contains("\tOK\t"))) Console.WriteLine("  " + l);
        return fail == 0 ? 0 : 1;
    }
}

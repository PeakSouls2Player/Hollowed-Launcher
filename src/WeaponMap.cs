using SoulsFormats;
using static GearPort.Cells;

namespace GearPort;

/// <summary>
/// map-ds2: every DS3 player weapon → its DS2 class (WeaponTypeParam) and DS2 template weapon (moveset, hitbox, menus),
/// plus the ids it takes in DS2. Writes out/ds3-to-ds2-weapons.tsv, the input of the port step.
/// <list type="bullet">
/// <item>Class: Rules/ds3-ds2-overrides.tsv, else the DS2 weapon of the same English name (shared weapons keep DS2's own
/// moveset), else Rules/ds3-ds2-weapon-types.tsv by DS3 weaponCategory/wepmotionCategory.</item>
/// <item>Template: within that DS2 type, a player weapon with a plain moveset (no specials of its own, as Echoes'
/// WeaponPorter.PlainMoveset), nearest by weight; a type with no plain weapon takes its nearest weapon.</item>
/// <item>Ids (free in vanilla DS2 and in Echoes of Lordran's 7M/17M/18M ranges): weapons ItemParam/WeaponParam
/// 9,000,000 + 1000·k, model wp_7800 + k; shields 19,000,000 + 1000·k, model sd_9000 + k; WeaponReinforceParam 90000 + n.</item>
/// </list>
/// What the template cannot carry (DS3 unique attacks: spAtkCategory ≠ 0; weapon arts; DS3 paired weapons) is listed
/// in the "missing" column for the animation phase.
/// </summary>
public static class WeaponMap
{
    public sealed record Rule(int Category, int Motion, string Match, int Ds2Type, string Note);

    /// <summary>Whether DS3's wp_a_NNNN part has any vertices.</summary>
    static bool HasMesh(int ds3Model)
    {
        string path = Path.Combine(Program.Paths["data"], "ds3", "parts", $"wp_a_{ds3Model:0000}.partsbnd.dcx");
        if (!File.Exists(path)) return true;   // reported by the model step
        var bnd = SoulsFormats.BND4.Read(path);
        return bnd.Files.FirstOrDefault(f => f.ID == 200) is { } f && SoulsFormats.FLVER2.Read(f.Bytes).Meshes.Any(m => m.Vertices.Count > 0);
    }

    public static int Run()
    {
        var ds3 = GameParams.LoadDs3(Program.Paths["ds3-reg"], Program.Paths["smithbox"]);
        var text = ItemText.FromBinders(Program.Paths["ds3-msg"]);
        var ds2 = GameParams.LoadDs2(Program.Paths["ds2-reg"], Program.Paths["smithbox"]);
        string rules = Path.Combine(AppContext.BaseDirectory, "Rules");
        var typeRules = Tsv(Path.Combine(rules, "ds3-ds2-weapon-types.tsv"))
            .Select(c => new Rule(int.Parse(c[0]), int.Parse(c[1]), c[2], int.Parse(c[3]), c.Length > 4 ? c[4] : "")).ToList();
        var overrides = Tsv(Path.Combine(rules, "ds3-ds2-overrides.tsv")).ToDictionary(c => c[0], c => int.Parse(c[1]), StringComparer.OrdinalIgnoreCase);
        // 2026-12-01 rule: behaviour templates (BehaviourFields.Ds2Weapon: moveset and weapon type) by name
        // (Rules/ds3-ds2-behaviour.tsv) or by a type-rule line whose match starts with "behaviour "; numbers stay the class template's
        string bPath = Path.Combine(rules, "ds3-ds2-behaviour.tsv");
        var behaviourByName = File.Exists(bPath) ? Tsv(bPath).ToDictionary(c => c[0], c => int.Parse(c[1]), StringComparer.OrdinalIgnoreCase) : new();

        // DS2 player weapons (vanilla ranges only: Echoes' DS1 ports at 7M/18M are not templates)
        var players = ds2["ItemParam"].Rows
            .Where(r => (r.ID < 6_000_000 || r.ID is >= 11_000_000 and < 12_000_000) && I(r, "weaponParamId") > 0)
            .Select(r => (Item: r, W: ds2["WeaponParam"][I(r, "weaponParamId")]))
            .Where(t => t.W != null && ds2["WeaponReinforceParam"][I(t.W, "weaponReinforceId")] != null)
            .Select(t => (t.Item, W: t.W!, Name: ds2.RowName("ItemParam", t.Item.ID))).Where(t => t.Name != "").ToList();
        var byName = players.GroupBy(t => Survey.Norm(t.Name)).ToDictionary(g => g.Key, g => g.First());
        var plain = new PlainMovesets(ds2);

        // ids already handed out stay (saves carry them): the previous map's ds3Id -> item/model/reinforce; weapons it lacked
        // (2026-11-09: the DS3 DLC weapons, whose names are only in the DLC FMGs, were skipped before) get the next free ones
        string prevPath = Path.Combine(Program.Paths["out"], "ds3-to-ds2-weapons.tsv");
        var prev = new Dictionary<int, (int Item, int Model, int Reinforce)>();
        if (File.Exists(prevPath))
        {
            var ph = File.ReadLines(prevPath).First().Split('\t');
            int P(string n) => Array.IndexOf(ph, n);
            foreach (var c in Tsv(prevPath).Skip(1))
                if (c.Length > P("ds2Reinforce") && int.TryParse(c[P("ds2Item")], out int pi) && int.TryParse(c[P("ds2Model")], out int pm) && int.TryParse(c[P("ds2Reinforce")], out int pr))
                    prev[int.Parse(c[P("ds3Id")])] = (pi, pm, pr);
        }
        int nextWeapon = prev.Values.Where(v => v.Item is >= 9_000_000 and < 10_000_000).Select(v => (v.Item - 9_000_000) / 1000 + 1).DefaultIfEmpty(0).Max();
        int nextShield = prev.Values.Where(v => v.Item is >= 19_000_000 and < 20_000_000).Select(v => (v.Item - 19_000_000) / 1000 + 1).DefaultIfEmpty(0).Max();
        int nextReinforce = prev.Values.Select(v => v.Reinforce - 90000 + 1).DefaultIfEmpty(0).Max();
        var lines = new List<string> { "ds3Id\tname\tkind\tds2Type\tds2TypeName\ttemplateItem\ttemplateName\thow\tds2Item\tds2Model\tds2Reinforce\tspAtkCategory\tweaponArt\tmissing\tds3Model\ttemplateModel\tbehaviourItem\tbehaviourType" };
        int weapons = 0, shields = 0, reinforce = 0, unmapped = 0;
        foreach (var r in ds3["EquipParamWeapon"].Rows.Where(r => r.ID % 10000 == 0 && r.ID < 40_000_000).OrderBy(r => r.ID))
        {
            string name = text.GetDs3(11, r.ID);   // DLC weapons: names only in FMG 211/251
            if (name == "" || name.Contains('?') || I(r, "weaponCategory") is 13 or 14) continue;   // ammo ports separately
            int cat = I(r, "weaponCategory"), motion = I(r, "wepmotionCategory");
            bool shield = cat == 12;
            if (shield && motion == 49) { lines.Add($"{r.ID}\t{name}\ttorch\t\t\t\t\tskip: DS2's torch is a tool, not a weapon\t\t\t\t\t\t"); continue; }

            (SoulsFormats.PARAM.Row Item, SoulsFormats.PARAM.Row W, string Name)? template = null, behaviour = null;
            string how;
            int type;
            if (overrides.TryGetValue(name, out int forced))
            {
                template = players.First(p => p.Item.ID == forced); type = I(template.Value.W, "weaponTypeId"); how = "override";
            }
            else if (byName.TryGetValue(Survey.Norm(name), out var same))
            {
                template = same; type = I(same.W, "weaponTypeId"); how = "same weapon in DS2";
            }
            else
            {
                var rule = typeRules.FirstOrDefault(x => x.Category == cat && x.Motion == motion && !x.Match.StartsWith("behaviour ") && Matches(x.Match, r, name));
                if (rule == null) { unmapped++; lines.Add($"{r.ID}\t{name}\t\t\t\t\t\tUNMAPPED cat {cat} motion {motion}\t\t\t\t\t\t"); continue; }
                type = rule.Ds2Type; how = "class: " + rule.Note;
                double weight = Get(r, "weight");
                var ofType = players.Where(p => I(p.W, "weaponTypeId") == type).ToList();
                var pool = ofType.Where(p => plain.IsPlain(p.W)).ToList();
                if (pool.Count == 0) pool = ofType;
                if (pool.Count > 0) template = pool.OrderBy(p => Math.Abs(Get(p.W, "weight") - weight)).First();
                else how += " (no DS2 weapon of this type)";
                var bRule = typeRules.FirstOrDefault(x => x.Category == cat && x.Motion == motion && x.Match.StartsWith("behaviour ") && Matches(x.Match["behaviour ".Length..], r, name));
                if (bRule != null && bRule.Ds2Type != type)
                {
                    var bType = players.Where(p => I(p.W, "weaponTypeId") == bRule.Ds2Type).ToList();
                    var bPool = bType.Where(p => plain.IsPlain(p.W)).ToList();
                    if (bPool.Count == 0) bPool = bType;
                    if (bPool.Count > 0) { behaviour = bPool.OrderBy(p => Math.Abs(Get(p.W, "weight") - weight)).First(); how += $"; behaviour: {bRule.Note}"; }
                }
            }
            if (behaviourByName.TryGetValue(name, out int bItem) && players.Any(p => p.Item.ID == bItem)) { behaviour = players.First(p => p.Item.ID == bItem); how += "; behaviour override"; }

            int item, model, reinf;
            if (prev.TryGetValue(r.ID, out var kept)) { (item, model, reinf) = kept; if (shield) shields++; else weapons++; }
            else
            {
                int k = shield ? nextShield++ : nextWeapon++;
                if (shield) shields++; else weapons++;
                item = shield ? 19_000_000 + k * 1000 : 9_000_000 + k * 1000;
                model = shield ? 9000 + k : 7800 + k;
                reinf = 90000 + nextReinforce++;
            }
            if (r.ID == 110000) how = "skip: DS2's own bare hands";
            else if (template != null && !how.StartsWith("same") && !prev.ContainsKey(r.ID) && !HasMesh(I(r, "equipModelId")))
            {
                // DS3 draws nothing (Dark Hand: the caster's own hand and an effect): keep the DS2 template's model
                model = I(template.Value.W, "weaponModelId");
                how += " (no DS3 mesh: the template's model)";
            }
            var missing = new List<string>();
            if (I(r, "spAtkCategory") != 0) missing.Add("DS3 unique attacks");
            if (I(r, "swordArtsParamId") > 0 && !shield && cat != 8) missing.Add("weapon art");
            if (I(r, "isDualBlade") != 0) missing.Add("paired weapon (DS2 holds one)");
            if (how.StartsWith("same weapon")) missing.Clear();   // DS2's own version of the weapon brings its own moveset
            string kind = shield ? "shield" : cat == 8 ? "catalyst" : cat is 10 or 11 ? "ranged" : "melee";
            lines.Add($"{r.ID}\t{name}\t{kind}\t{type}\t{ds2.RowName("WeaponTypeParam", type)}\t{template?.Item.ID}\t{template?.Name}\t{how}\t{item}\t{model}\t{reinf}\t{I(r, "spAtkCategory")}\t{I(r, "swordArtsParamId")}\t{string.Join("; ", missing)}\t{I(r, "equipModelId")}\t{(template == null ? "" : I(template.Value.W, "weaponModelId"))}\t{behaviour?.Item.ID}\t{(behaviour == null ? "" : I(behaviour.Value.W, "weaponTypeId"))}");
        }
        File.WriteAllLines(Path.Combine(Program.Paths["out"], "ds3-to-ds2-weapons.tsv"), lines);
        Console.WriteLine($"DS3 → DS2: {weapons} weapons, {shields} shields mapped, {unmapped} unmapped → out/ds3-to-ds2-weapons.tsv");
        return unmapped > 0 ? 2 : 0;
    }

    static bool Matches(string match, SoulsFormats.PARAM.Row r, string name) => match switch
    {
        "*" => true,
        "parry" => I(r, "enableParry") != 0,
        "dual" => I(r, "isDualBlade") != 0,
        // 2026-12-01: the DS3 weapon art (SwordArtsParam id), e.g. art:90 = DS3's small-shield Parry
        _ when match.StartsWith("art:") => I(r, "swordArtsParamId") == int.Parse(match[4..]),
        _ when match.StartsWith("name:") => name.Contains(match[5..], StringComparison.OrdinalIgnoreCase),
        _ when match.StartsWith("weight>=") => Get(r, "weight") >= double.Parse(match[8..], System.Globalization.CultureInfo.InvariantCulture),
        _ => throw new FormatException("rule match " + match),
    };

    public static IEnumerable<string[]> Tsv(string path) =>
        File.ReadLines(path).Where(l => l.Length > 0 && !l.StartsWith('#')).Select(l => l.Split('\t'));
}

/// <summary>
/// Echoes of Lordran's rule (WeaponPorter.PlainMoveset): a DS2 moveset is plain when every attack slot of its
/// WeaponActionCategoryParam row is an ordinary 10xxxxxx attack that at least two movesets share; a template must not
/// bring its own special into a ported weapon.
/// </summary>
public sealed class PlainMovesets(GameParams ds2)
{
    Dictionary<long, int>? users;

    static IEnumerable<long> Slots(PARAM.Row moveset) => moveset.Cells
        .Where(c => c.Def.InternalName is var n && (n.StartsWith("atkIdSingle") || n.StartsWith("atkIdDual") || n.StartsWith("atkIdLeft")))
        .Select(c => Convert.ToInt64(c.Value));

    public bool IsPlain(PARAM.Row weapon)
    {
        users ??= ds2["WeaponActionCategoryParam"].Rows.SelectMany(r => Slots(r).Distinct()).GroupBy(v => v).ToDictionary(g => g.Key, g => g.Count());
        var m = ds2["WeaponActionCategoryParam"][I(weapon, "weaponActionCategoryId")];
        return m != null && Slots(m).All(v => v <= 0 || (v is >= 10_000_000 and < 20_000_000 && users.GetValueOrDefault(v) >= 2));
    }
}

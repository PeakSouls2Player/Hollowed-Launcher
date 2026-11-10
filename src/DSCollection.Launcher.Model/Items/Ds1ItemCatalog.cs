using DSCollection.Core.Model;
using SoulsFormats;

namespace DSCollection.Launcher.Model.Items;

/// <summary>
/// DS1 (DSR) item numbers and texts from GameParam.parambnd.dcx (with the install's own paramdef.paramdefbnd.dcx) and
/// msg\ENGLISH\item.msgbnd.dcx, the way the game's equipment menu shows them. Weapons: attack and guard at the item's
/// upgrade level (ReinforceParamWeapon), stability, durability, requirements, scaling letters. Armor: defence and the
/// strike/slash/thrust modifiers at its level (ReinforceParamProtector), resistances, poise. Rings, spells, goods: their
/// effect line and lore. Several parambnds and msgbnds may be given (a mod's first, then the install): the first that
/// has a row or text wins. Read-only.
/// </summary>
public sealed class Ds1ItemCatalog : IItemCatalog
{
    readonly Dictionary<int, PARAM.Row> _weapons = new(), _reinforce = new(), _armor = new(), _armorReinforce = new(), _rings = new(), _goods = new(), _magic = new();
    // FMG file name (Weapon_description_ ...) -> id -> text; the DLC patch files (ids 100+) are read first.
    readonly Dictionary<string, Dictionary<int, string>> _text = new(StringComparer.OrdinalIgnoreCase);

    public Ds1ItemCatalog(IEnumerable<string> gameParams, string paramdefBnd, IEnumerable<string> msgbnds)
    {
        var defs = BND3.Read(paramdefBnd).Files.Select(f => PARAMDEF.Read(f.Bytes)).ToDictionary(d => d.ParamType, d => d);
        foreach (var path in gameParams.Where(File.Exists))
        {
            var bnd = BND3.Read(path);
            void Load(string name, Dictionary<int, PARAM.Row> into)
            {
                var file = bnd.Files.FirstOrDefault(f => f.Name.EndsWith(name + ".param", StringComparison.OrdinalIgnoreCase));
                if (file == null) return;
                var p = PARAM.Read(file.Bytes);
                if (!defs.TryGetValue(p.ParamType, out var def)) return;
                p.ApplyParamdef(def);
                foreach (var row in p.Rows) into.TryAdd(row.ID, row);
            }
            Load("EquipParamWeapon", _weapons);
            Load("ReinforceParamWeapon", _reinforce);
            Load("EquipParamProtector", _armor);
            Load("ReinforceParamProtector", _armorReinforce);
            Load("EquipParamAccessory", _rings);
            Load("EquipParamGoods", _goods);
            Load("Magic", _magic);
        }
        foreach (var path in msgbnds.Where(File.Exists))
            foreach (var f in BND3.Read(path).Files.OrderBy(f => f.ID < 100))
            {
                string name = Path.GetFileNameWithoutExtension(f.Name);
                if (!_text.TryGetValue(name, out var into)) _text[name] = into = new();
                foreach (var e in FMG.Read(f.Bytes).Entries)
                    if (!string.IsNullOrWhiteSpace(e.Text)) into.TryAdd(e.ID, e.Text.Trim());
            }
    }

    public int Rows => _weapons.Count + _armor.Count + _rings.Count + _goods.Count + _magic.Count;

    string? Text(string fmg, int id) => _text.GetValueOrDefault(fmg)?.GetValueOrDefault(id);

    /// <summary>The row and the upgrade level it is at: a stored id may still carry its level (row + level).</summary>
    (PARAM.Row Row, int Level)? Find(ItemCategory category, int id, int upgrade)
    {
        var table = category switch
        {
            ItemCategory.Weapon or ItemCategory.Ammo => _weapons,
            ItemCategory.Armor => _armor,
            ItemCategory.Ring => _rings,
            ItemCategory.Spell => _magic,
            _ => _goods,
        };
        if (table.TryGetValue(id, out var row)) return (row, upgrade);
        if (category is ItemCategory.Weapon or ItemCategory.Ammo or ItemCategory.Armor && table.TryGetValue(id - id % 100, out row))
            return (row, Math.Max(upgrade, id % 100));
        // DS1 files spells as goods: a spell the save reader did not tell apart still has its goods row.
        if (category == ItemCategory.Spell && _goods.TryGetValue(id, out row)) return (row, 0);
        return null;
    }

    static double Num(PARAM.Row? row, string field) =>
        row?.Cells.FirstOrDefault(c => c.Def.InternalName == field)?.Value is { } v ? Math.Round(Convert.ToDouble(v), 4) : 0;

    public int IconId(ItemCategory category, int id)
    {
        if (Find(category, id, 0) is not var (row, _)) return -1;
        return (int)(category == ItemCategory.Armor ? Num(row, "iconIdM") : Num(row, "iconId"));
    }

    public ItemDetails? Details(InventoryItem item)
    {
        if (Find(item.Category, item.Id, item.Upgrade) is not var (row, level)) return null;
        bool isMagic = item.Category == ItemCategory.Spell && _magic.ContainsKey(row.ID);
        return item.Category switch
        {
            ItemCategory.Weapon or ItemCategory.Ammo => Weapon(item, row, level),
            ItemCategory.Armor => Armor(item, row, level),
            ItemCategory.Ring => Simple(item, row, "Ring", "Accessory"),
            ItemCategory.Spell when isMagic => Spell(item, row),
            _ => Simple(item, row, "Item", "Item"),
        };
    }

    ItemDetails Simple(InventoryItem item, PARAM.Row row, string kind, string fmg) =>
        new(row.ID, item.Category, kind, IconId(item.Category, row.ID), Num(row, "weight"), [], [], [],
            Text(fmg + "_description_", row.ID), Text(fmg + "_long_desc_", row.ID));

    ItemDetails Spell(InventoryItem item, PARAM.Row row)
    {
        var stats = new List<ItemStat>();
        if (Num(row, "slotLength") is var slots and > 0) stats.Add(new("Spell", "Slots", slots));
        if (Num(row, "maxQuantity") is var uses and > 0) stats.Add(new("Spell", "Uses", uses));
        var reqs = new List<(string, int)>();
        if (Num(row, "requirementIntellect") is var ri and > 0) reqs.Add(("INT", (int)ri));
        if (Num(row, "requirementFaith") is var rf and > 0) reqs.Add(("FTH", (int)rf));
        return new ItemDetails(row.ID, item.Category, "Spell", (int)Num(row, "iconId"), 0, stats, reqs, [],
            Text("Magic_description_", row.ID), Text("Magic_long_desc_", row.ID));
    }

    ItemDetails Weapon(InventoryItem item, PARAM.Row row, int level)
    {
        var rf = _reinforce.GetValueOrDefault((int)Num(row, "reinforceTypeId") + level) ?? _reinforce.GetValueOrDefault((int)Num(row, "reinforceTypeId"));
        double R(string field) => rf == null ? 1 : Num(rf, field);
        var stats = new List<ItemStat>();
        void Atk(string name, string baseField, string rateField)
        {
            double v = Math.Floor(Num(row, baseField) * R(rateField));
            if (v > 0 || name == "Physical") stats.Add(new("Attack", name, v));
        }
        Atk("Physical", "attackBasePhysics", "physicsAtkRate");
        Atk("Magic", "attackBaseMagic", "magicAtkRate");
        Atk("Fire", "attackBaseFire", "fireAtkRate");
        Atk("Lightning", "attackBaseThunder", "thunderAtkRate");
        void Guard(string name, string field, string rateField)
        {
            double v = Math.Round(Num(row, field) * R(rateField), 1);
            if (v > 0) stats.Add(new("Guard", name, v, "0.#"));
        }
        Guard("Physical", "physGuardCutRate", "physicsGuardCutRate");
        Guard("Magic", "magGuardCutRate", "magicGuardCutRate");
        Guard("Fire", "fireGuardCutRate", "fireGuardCutRate");
        Guard("Lightning", "thunGuardCutRate", "thunderGuardCutRate");
        if (Math.Floor(Num(row, "staminaGuardDef") * R("staminaGuardDefRate")) is var stability and > 0) stats.Add(new("Guard", "Stability", stability));
        if (Num(row, "durabilityMax") is var durability and > 0) stats.Add(new("Other", "Durability", durability));

        var scaling = new List<(string, string)>();
        void Scale(string stat, string field, string rateField)
        {
            double v = Num(row, field) * R(rateField);
            if (v > 0) scaling.Add((stat, Ds3ItemCatalog.Grade(v)));
        }
        Scale("STR", "correctStrength", "correctStrengthRate");
        Scale("DEX", "correctAgility", "correctAgilityRate");
        Scale("INT", "correctMagic", "correctMagicRate");
        Scale("FTH", "correctFaith", "correctFaithRate");

        var reqs = new List<(string, int)>();
        foreach (var (stat, field) in new[] { ("STR", "properStrength"), ("DEX", "properAgility"), ("INT", "properMagic"), ("FTH", "properFaith") })
            if (Num(row, field) is var n and > 0) reqs.Add((stat, (int)n));

        // The short description is the weapon type ("Straight Sword"); the long one opens with "Weapon type: …" and
        // "Attack type: …" lines before the lore.
        int baseRow = row.ID - row.ID % 1000;
        string? kindText = Text("Weapon_description_", row.ID) ?? Text("Weapon_description_", baseRow);
        var (header, lore) = SplitHeader(Text("Weapon_long_desc_", row.ID) ?? Text("Weapon_long_desc_", baseRow));
        string kind = kindText ?? header.GetValueOrDefault("Weapon type") ?? (item.Category == ItemCategory.Ammo ? "Ammunition" : "Weapon");
        if (header.GetValueOrDefault("Attack type") is { Length: > 0 } attack && !attack.Equals("none", StringComparison.OrdinalIgnoreCase)) kind += $"  ·  {attack}";
        return new ItemDetails(row.ID, item.Category, kind, (int)Num(row, "iconId"), Num(row, "weight"), stats, reqs, scaling, null, lore);
    }

    ItemDetails Armor(InventoryItem item, PARAM.Row row, int level)
    {
        var rf = _armorReinforce.GetValueOrDefault((int)Num(row, "reinforceTypeId") + level) ?? _armorReinforce.GetValueOrDefault((int)Num(row, "reinforceTypeId"));
        double R(string field) => rf == null ? 1 : Num(rf, field);
        var stats = new List<ItemStat>();
        void Def(string name, string field, string rateField) => stats.Add(new("Defense", name, Math.Floor(Num(row, field) * R(rateField))));
        Def("Physical", "defensePhysics", "physicsDefRate");
        // Strike, slash and thrust are stored as modifiers on the physical defence, and the menu lists them that way.
        void Vs(string name, string field, string rateField)
        {
            double v = Math.Floor(Num(row, field) * R(rateField));
            stats.Add(new("Defense", name, v, Shown: v > 0 ? $"+{v}" : v.ToString()));
        }
        Vs("vs Strike", "defenseBlow", "blowDefRate");
        Vs("vs Slash", "defenseSlash", "slashDefRate");
        Vs("vs Thrust", "defenseThrust", "thrustDefRate");
        Def("Magic", "defenseMagic", "magicDefRate");
        Def("Fire", "defenseFire", "fireDefRate");
        Def("Lightning", "defenseThunder", "thunderDefRate");
        void Res(string name, string field, string rateField) => stats.Add(new("Resistance", name, Math.Floor(Num(row, field) * R(rateField))));
        Res("Bleed", "resistBlood", "resistBloodRate");
        Res("Poison", "resistPoison", "resistPoisonRate");
        Res("Toxic", "resistDisease", "resistDiseaseRate");
        Res("Curse", "resistCurse", "resistCurseRate");
        stats.Add(new("Other", "Poise", Num(row, "saDurability")));
        if (Num(row, "durabilityMax") is var durability and > 0) stats.Add(new("Other", "Durability", durability));
        string kind = Num(row, "headEquip") != 0 ? "Head" : Num(row, "bodyEquip") != 0 ? "Chest" : Num(row, "armEquip") != 0 ? "Hands" : "Legs";
        return new ItemDetails(row.ID, item.Category, kind, (int)Num(row, "iconIdM"), Num(row, "weight"), stats, [], [],
            Text("Armor_description_", row.ID), Text("Armor_long_desc_", row.ID));
    }

    /// <summary>A DS1 long description's leading "Label: value" lines (and blank lines), then the rest.</summary>
    public static (Dictionary<string, string> Header, string? Body) SplitHeader(string? text)
    {
        var header = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (text == null) return (header, null);
        var lines = text.Replace("\r", "").Split('\n').ToList();
        // The Collection's origin tag ("From DS1", OriginTags) sits above the header: keep it as the lore's first line.
        string? tag = lines.Count > 0 && System.Text.RegularExpressions.Regex.IsMatch(lines[0], "^From DS[123]$") ? lines[0] : null;
        if (tag != null) lines.RemoveAt(0);
        while (lines.Count > 0 && (lines[0].Length == 0 || lines[0].IndexOf(':') > 0 && lines[0].Length < 48))
        {
            int at = lines[0].IndexOf(':');
            if (at > 0) header[lines[0][..at].Trim()] = lines[0][(at + 1)..].Trim();
            lines.RemoveAt(0);
        }
        string rest = string.Join("\n", lines).Trim();
        if (tag != null) rest = rest.Length > 0 ? tag + "\n" + rest : tag;
        return (header, rest.Length > 0 ? rest : null);
    }
}

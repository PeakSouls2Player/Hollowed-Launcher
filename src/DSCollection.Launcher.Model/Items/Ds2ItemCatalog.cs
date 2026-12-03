using DSCollection.Core.Model;
using SoulsFormats;

namespace DSCollection.Launcher.Model.Items;

/// <summary>
/// DS2 item numbers and texts from a regulation (the Echoes of Lordran pack's enc_regulation.bnd.dcx, decrypted; or an
/// unencrypted regulation.bnd) with data/ref/paramdefs/DS2S, and the unpacked menu\text\english FMGs (itemname, simpleexplanation,
/// detailedexplanation), keyed by the ItemParam id the save stores. ItemParam links each item to its WeaponParam,
/// ArmorParam, RingParam or SpellParam row.
/// Weapons: attack per element (WeaponReinforceParam's minimum at +0 and maximum at its last level, times the element's
/// rate), stability at the item's level, durability, requirements. DS2 keeps no scaling letters in its params, so none
/// are shown. Armor: defences (ArmorReinforceParam min at +0, max at its last level; the elements and resistances times
/// its menuResistanceScale), poise, durability, requirements. Between +0 and the last level only the two ends are
/// read, so those levels show "+0 → +max". Rings, spells, goods: weight, slots and casts, and the game's texts.
/// Several regulations and text folders may be given (a mod's first): the first that has a row or text wins.
/// </summary>
public sealed class Ds2ItemCatalog : IItemCatalog
{
    readonly Dictionary<int, PARAM.Row> _items = new(), _weapons = new(), _weaponReinforce = new(), _armor = new(), _armorReinforce = new(),
        _rings = new(), _spells = new();
    readonly Dictionary<int, string> _effect = new(), _lore = new();

    public Ds2ItemCatalog(IEnumerable<string> regulations, string paramdefDir, IEnumerable<string> textDirs)
    {
        var defs = Directory.GetFiles(paramdefDir, "*.xml").Select(p => PARAMDEF.XmlDeserialize(p)).ToDictionary(d => d.ParamType, d => d);
        foreach (var path in regulations.Where(File.Exists))
        {
            BND4 reg;
            // The Echoes of Lordran pack's title\enc_regulation.bnd.dcx is encrypted like the game's (it holds the DS1 ports'
            // rows, ids 24xxxxxx, and their iconIds): decrypted here as Ds2ParamTables does.
            try { reg = BND4.Read(DSCollection.Core.Games.Ds2.Ds2ParamTables.Plain(File.ReadAllBytes(path))); }
            catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException or ArgumentException or NotSupportedException) { continue; }  // unreadable
            void Load(string name, Dictionary<int, PARAM.Row> into)
            {
                var file = reg.Files.FirstOrDefault(f => Path.GetFileNameWithoutExtension(f.Name.Replace('\\', '/')).Equals(name, StringComparison.OrdinalIgnoreCase));
                if (file == null) return;
                var p = PARAM.Read(file.Bytes);
                if (!defs.TryGetValue(p.ParamType, out var def) || !p.ApplyParamdefCarefully(def)) return;
                foreach (var row in p.Rows) into.TryAdd(row.ID, row);
            }
            Load("ItemParam", _items);
            Load("WeaponParam", _weapons);
            Load("WeaponReinforceParam", _weaponReinforce);
            Load("ArmorParam", _armor);
            Load("ArmorReinforceParam", _armorReinforce);
            Load("RingParam", _rings);
            Load("SpellParam", _spells);
        }
        foreach (var dir in textDirs.Where(Directory.Exists))
        {
            void Read(string name, Dictionary<int, string> into)
            {
                string path = Path.Combine(dir, name + ".fmg");
                if (!File.Exists(path)) return;
                foreach (var e in FMG.Read(path).Entries)
                    if (!string.IsNullOrWhiteSpace(e.Text)) into.TryAdd(e.ID, e.Text.Trim());
            }
            Read("simpleexplanation", _effect);
            Read("detailedexplanation", _lore);
        }
    }

    public int Rows => _items.Count;

    static double Num(PARAM.Row? row, string field) =>
        row?.Cells.FirstOrDefault(c => c.Def.InternalName == field)?.Value is { } v ? Math.Round(Convert.ToDouble(v), 4) : 0;

    static int Link(PARAM.Row item, string field) => (int)Num(item, field);

    public int IconId(ItemCategory category, int id) =>
        _items.GetValueOrDefault(id) is { } row && Num(row, "iconId") is var icon and > 0 ? (int)icon : -1;

    public ItemDetails? Details(InventoryItem item)
    {
        if (!_items.TryGetValue(item.Id, out var row)) return null;
        string? effect = _effect.GetValueOrDefault(item.Id), lore = _lore.GetValueOrDefault(item.Id);
        int icon = IconId(item.Category, item.Id);
        if (_weapons.GetValueOrDefault(Link(row, "weaponParamId")) is { } weapon) return Weapon(item, weapon, icon, effect, lore);
        if (_armor.GetValueOrDefault(Link(row, "armorParamId")) is { } armor) return Armor(item, armor, icon, effect, lore);
        if (_rings.GetValueOrDefault(Link(row, "ringParamId")) is { } ring)
            return new ItemDetails(item.Id, item.Category, "Ring", icon, Num(ring, "weight"), [], [], [], effect, lore);
        if (_spells.GetValueOrDefault(Link(row, "spellParamId")) is { } spell)
        {
            var stats = new List<ItemStat>();
            if (Num(spell, "equipSlotNum") is var slots and > 0) stats.Add(new("Spell", "Slots", slots));
            if (Num(spell, "usageCountLv1") is var uses and > 0) stats.Add(new("Spell", "Casts", uses));
            var reqs = new List<(string, int)>();
            if (Num(spell, "intelligence") is var ri and > 0) reqs.Add(("INT", (int)ri));
            if (Num(spell, "faith") is var rf and > 0) reqs.Add(("FTH", (int)rf));
            return new ItemDetails(item.Id, item.Category, "Spell", icon, 0, stats, reqs, [], effect, lore);
        }
        return new ItemDetails(item.Id, item.Category, "", icon, Num(row, "weight"), [], [], [], effect, lore);
    }

    /// <summary>A value at <paramref name="level"/> when it is one the params hold (+0, the last), else "+0 → last".</summary>
    static ItemStat Ranged(string group, string name, double min, double max, int level, int maxLevel, string format = "0")
    {
        if (level <= 0 || maxLevel <= 0 || min == max) return new(group, name, min, format);
        if (level >= maxLevel) return new(group, name, max, format);
        return new(group, name, min, format, Shown: $"{min.ToString(format)} → {max.ToString(format)}");
    }

    static string GroupAt(string group, int level, int maxLevel) =>
        level > 0 && level < maxLevel ? $"{group}  +0 → +{maxLevel}" : group;

    ItemDetails Weapon(InventoryItem item, PARAM.Row weapon, int icon, string? effect, string? lore)
    {
        var rf = _weaponReinforce.GetValueOrDefault((int)Num(weapon, "weaponReinforceId"));
        int maxLevel = (int)Num(rf, "maxLevel"), level = Math.Clamp(item.Upgrade, 0, Math.Max(0, maxLevel));
        var stats = new List<ItemStat>();
        // An infusion moves damage between elements through other params (CustomAttrSpecParam), not read here: an infused
        // weapon shows no attack rather than its plain one.
        if (rf != null && item.Infusion is not { Length: > 0 })
        {
            string attack = GroupAt("Attack", level, maxLevel);
            foreach (var (name, field) in new[] { ("Physical", "Physical"), ("Magic", "Magic"), ("Fire", "Fire"), ("Lightning", "Thunder"), ("Dark", "Dark") })
            {
                double rate = Num(rf, field.ToLowerInvariant() + "Rate") / 100;
                double min = Math.Floor(Num(rf, "minimum" + field) * rate), max = Math.Floor(Num(rf, "maximum" + field) * rate);
                if (min > 0 || max > 0 || name == "Physical") stats.Add(Ranged(attack, name, min, max, level, maxLevel));
            }
        }
        if (rf != null && Num(rf, $"stabilityRate{level}") is var stability and > 0) stats.Add(new("Guard", "Stability", stability));
        if (Num(weapon, "durability") is var durability and > 0) stats.Add(new("Other", "Durability", durability));
        var reqs = new List<(string, int)>();
        foreach (var (stat, field) in new[] { ("STR", "requiredStrength"), ("DEX", "requiredDexterity"), ("INT", "requiredIntelligence"), ("FTH", "requiredFaith") })
            if (Num(weapon, field) is var n and > 0) reqs.Add((stat, (int)n));
        return new ItemDetails(item.Id, item.Category, "", icon, Num(weapon, "weight"), stats, reqs, [], effect, lore);
    }

    ItemDetails Armor(InventoryItem item, PARAM.Row armor, int icon, string? effect, string? lore)
    {
        var rf = _armorReinforce.GetValueOrDefault((int)Num(armor, "armorReinforceId"));
        int maxLevel = (int)Num(rf, "maxLevel"), level = Math.Clamp(item.Upgrade, 0, Math.Max(0, maxLevel));
        double scale = Num(rf, "menuResistanceScale") is var s and > 0 ? s : 1;
        var stats = new List<ItemStat>();
        if (rf != null)
        {
            string defense = GroupAt("Defense", level, maxLevel), resistance = GroupAt("Resistance", level, maxLevel);
            void Add(string group, string name, string field, double k) =>
                stats.Add(Ranged(group, name, Math.Floor(Num(rf, "min" + field) * k), Math.Floor(Num(rf, "max" + field) * k), level, maxLevel));
            Add(defense, "Physical", "Physical", 1);
            Add(defense, "Strike", "Strike", 1);
            Add(defense, "Slash", "Slash", 1);
            Add(defense, "Thrust", "Thrust", 1);
            Add(defense, "Magic", "Magic", scale);
            Add(defense, "Fire", "Fire", scale);
            Add(defense, "Lightning", "Thunder", scale);
            Add(defense, "Dark", "Dark", scale);
            Add(resistance, "Poison", "Poison", scale);
            Add(resistance, "Bleed", "Bleeding", scale);
            Add(resistance, "Petrify", "Petrifaction", scale);
            Add(resistance, "Curse", "Curse", scale);
        }
        stats.Add(new("Other", "Poise", Num(armor, "strong"), "0.#"));
        if (Num(armor, "durability") is var durability and > 0) stats.Add(new("Other", "Durability", durability));
        var reqs = new List<(string, int)>();
        foreach (var (stat, field) in new[] { ("STR", "prerequisiteStrength"), ("DEX", "prerequisiteDexterity"), ("INT", "prerequisiteIntelligence"), ("FTH", "prerequisiteFaith") })
            if (Num(armor, field) is var n and > 0) reqs.Add((stat, (int)n));
        return new ItemDetails(item.Id, item.Category, "", icon, Num(armor, "weight"), stats, reqs, [], effect, lore);
    }
}

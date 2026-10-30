using DSCollection.Core.Model;
using SoulsFormats;

namespace DSCollection.Launcher.Model.Items;

/// <summary>
/// One line of an item's numbers, e.g. ("Physical", 110). Higher is better unless <see cref="LowerIsBetter"/>.
/// <see cref="Shown"/> replaces the formatted value where one number says too little (DS2's "57 → 115").
/// </summary>
public sealed record ItemStat(string Group, string Name, double Value, string Format = "0", bool LowerIsBetter = false, string? Shown = null)
{
    public string Text => Shown ?? Value.ToString(Format);
}

/// <summary>What the inventory shows about an item: its numbers, requirements, icon and the game's own texts.</summary>
public sealed record ItemDetails(
    int Row, ItemCategory Category, string Kind, int IconId, double Weight,
    IReadOnlyList<ItemStat> Stats,
    IReadOnlyList<(string Stat, int Needed)> Requirements,
    IReadOnlyList<(string Stat, string Grade)> Scaling,
    string? Effect, string? Lore);

/// <summary>One game's item numbers and texts, looked up by the ids its save stores (<see cref="InventoryItem.Id"/>).</summary>
public interface IItemCatalog
{
    /// <summary>The game's own icon number for the item (what its menu draws), or -1.</summary>
    int IconId(ItemCategory category, int id);

    ItemDetails? Details(InventoryItem item);
}

/// <summary>
/// DS3 item numbers and texts from a regulation (Data0.bdt) and an unpacked msg\engus\item_dlc2.msgbnd.dcx, the way
/// the game's equipment menu shows them. Weapons: base damage at the item's upgrade level (from ReinforceParamWeapon),
/// scaling grades, requirements, guard absorption. Armor: absorption, resistances, poise. Rings, spells, goods: their
/// effect line and lore. Read-only; with Bonfire Collection's regulation this covers its DS2 rows too.
/// </summary>
public sealed class Ds3ItemCatalog : IItemCatalog
{
    readonly Dictionary<int, PARAM.Row> _weapons = new(), _reinforce = new(), _armor = new(), _rings = new(), _goods = new(), _magic = new();
    readonly Dictionary<int, string> _info = new(), _lore = new();
    // CalcCorrectGraph rows (stat -> scaling %) and AttackElementCorrectParam rows (which stats scale which element),
    // read raw: neither has a paramdef in data/ref.
    readonly Dictionary<int, float[]> _graphs = new();
    readonly Dictionary<int, uint> _elementCorrect = new();

    public Ds3ItemCatalog(string regulation, string? msgbnd, string? paramdefDir = null)
    {
        paramdefDir ??= DataFiles.FindUp(Path.Combine("data", "ref", "paramdefs", "DS3"))
                        ?? throw new DirectoryNotFoundException("data/ref/paramdefs/DS3 not found");
        var reg = SoulsFormats.Cryptography.RegulationDecryptor.DecryptDS3Regulation(regulation);
        void Load(string name, Dictionary<int, PARAM.Row> into)
        {
            var def = Path.Combine(paramdefDir, name + ".xml");
            var file = reg.Files.FirstOrDefault(f => f.Name.EndsWith(name + ".param", StringComparison.OrdinalIgnoreCase));
            if (file == null || !File.Exists(def)) return;
            var p = PARAM.Read(file.Bytes);
            p.ApplyParamdef(PARAMDEF.XmlDeserialize(def));
            foreach (var row in p.Rows) into.TryAdd(row.ID, row);
        }
        Load("EquipParamWeapon", _weapons);
        Load("ReinforceParamWeapon", _reinforce);
        Load("EquipParamProtector", _armor);
        Load("EquipParamAccessory", _rings);
        Load("EquipParamGoods", _goods);
        Load("Magic", _magic);
        foreach (var (id, raw) in Raw(reg, "CalcCorrectGraph", 80))
            _graphs[id] = Enumerable.Range(0, 15).Select(i => BitConverter.ToSingle(raw, i * 4)).ToArray();
        foreach (var (id, raw) in Raw(reg, "AttackElementCorrectParam", 128))
            _elementCorrect[id] = BitConverter.ToUInt32(raw, 0);

        if (msgbnd != null && File.Exists(msgbnd))
        {
            foreach (var f in BND4.Read(msgbnd).Files)
            {
                // Base game: 20-23 info, 28 magic info; 24-27 lore, 29 magic lore. dlc1 at 217..226, dlc2 at 257..266.
                var target = f.ID switch
                {
                    20 or 21 or 22 or 23 or 28 or 217 or 220 or 225 or 257 or 260 or 265 => _info,
                    24 or 25 or 26 or 27 or 29 or 221 or 222 or 223 or 224 or 226 or 261 or 262 or 263 or 264 or 266 => _lore,
                    _ => null,
                };
                if (target == null) continue;
                foreach (var e in FMG.Read(f.Bytes).Entries)
                    if (!string.IsNullOrWhiteSpace(e.Text)) target.TryAdd(e.ID + KindOffset(f.ID), e.Text.Trim());
            }
        }
    }

    static IEnumerable<(int Id, byte[] Raw)> Raw(BND4 reg, string name, int size)
    {
        var file = reg.Files.FirstOrDefault(f => f.Name.EndsWith(name + ".param", StringComparison.OrdinalIgnoreCase));
        if (file == null) yield break;
        var p = PARAM.Read(file.Bytes);
        var def = new PARAMDEF { ParamType = p.ParamType, DataVersion = p.ParamdefDataVersion, Unicode = true, Fields = [] };
        def.Fields.Add(new PARAMDEF.Field(def, PARAMDEF.DefType.dummy8, "raw") { ArrayLength = size });
        if (!p.ApplyParamdefCarefully(def)) yield break;
        foreach (var row in p.Rows) yield return (row.ID, (byte[])row.Cells[0].Value);
    }

    // Texts of different kinds share ids (a ring and a spell can both be 100), so each kind gets its own key space.
    static int KindOffset(int fmgId) => fmgId switch
    {
        20 or 24 or 217 or 221 or 257 or 261 => GoodsKey,
        23 or 27 or 220 or 224 or 260 or 264 => RingKey,
        28 or 29 or 225 or 226 or 265 or 266 => MagicKey,
        _ => 0,
    };

    const int GoodsKey = 1 << 30, RingKey = 1 << 29, MagicKey = (1 << 30) | (1 << 29);

    public bool Has(ItemCategory category, int id) => Find(category, id) != null;

    PARAM.Row? Find(ItemCategory category, int id) => category switch
    {
        ItemCategory.Weapon => _weapons.GetValueOrDefault(WeaponRow(id)) ?? _weapons.GetValueOrDefault(id - id % 10000),
        ItemCategory.Armor => _armor.GetValueOrDefault(id),
        ItemCategory.Ring => _rings.GetValueOrDefault(id),
        ItemCategory.Spell => _goods.GetValueOrDefault(id) ?? _magic.GetValueOrDefault(id),
        _ => _goods.GetValueOrDefault(id),
    };

    /// <summary>A weapon id is base row + infusion * 100 + level; the infused row exists, the level does not.</summary>
    public static int WeaponRow(int id) => id - id % 100;

    static double Num(PARAM.Row row, string field) =>
        row.Cells.FirstOrDefault(c => c.Def.InternalName == field)?.Value is { } v ? Math.Round(Convert.ToDouble(v), 4) : 0;

    public int IconId(ItemCategory category, int id)
    {
        var row = Find(category, id);
        if (row == null) return -1;
        return (int)(category == ItemCategory.Armor ? Num(row, "iconIdM") : Num(row, "iconId"));
    }

    public ItemDetails? Details(InventoryItem item)
    {
        var row = Find(item.Category, item.Id);
        if (row == null) return null;
        return item.Category switch
        {
            ItemCategory.Weapon => Weapon(item, row),
            ItemCategory.Armor => Armor(item, row),
            ItemCategory.Ring => Simple(item, row, "Ring", RingKey),
            ItemCategory.Spell => Simple(item, row, "Spell", _magic.ContainsKey(item.Id) && !_goods.ContainsKey(item.Id) ? MagicKey : GoodsKey),
            _ => Simple(item, row, "Item", GoodsKey),
        };
    }

    ItemDetails Simple(InventoryItem item, PARAM.Row row, string kind, int key)
    {
        var stats = new List<ItemStat>();
        double weight = Num(row, "weight");
        if (kind == "Spell")
        {
            if (Num(row, "slotLength") is var slots and > 0) stats.Add(new("Spell", "Slots", slots));
            if (Num(row, "refIdFpCost1") is var fp and > 0) stats.Add(new("Spell", "FP cost", fp, LowerIsBetter: true));
        }
        var reqs = new List<(string, int)>();
        if (Num(row, "requirementIntellect") is var ri and > 0) reqs.Add(("INT", (int)ri));
        if (Num(row, "requirementFaith") is var rf and > 0) reqs.Add(("FTH", (int)rf));
        if (Num(row, "requirementLuck") is var rl and > 0) reqs.Add(("LCK", (int)rl));
        return new ItemDetails(row.ID, item.Category, kind, IconId(item.Category, item.Id), weight, stats, reqs, [],
            _info.GetValueOrDefault(row.ID + key), _lore.GetValueOrDefault(row.ID + key));
    }

    ItemDetails Weapon(InventoryItem item, PARAM.Row row)
    {
        int level = Math.Max(0, item.Upgrade);
        var rf = _reinforce.GetValueOrDefault((int)Num(row, "reinforceTypeId") + level)
                 ?? _reinforce.GetValueOrDefault((int)Num(row, "reinforceTypeId"));
        double R(string field) => rf == null ? 1 : Num(rf, field);
        var stats = new List<ItemStat>();
        void Atk(string name, string baseField, string rateField)
        {
            double v = Math.Floor(Num(row, baseField) * R(rateField));
            if (v > 0 || name == "Physical") stats.Add(new("Attack", name, v));
        }
        Atk("Physical", "atkBasePhysics", "physicsAtkRate");
        Atk("Magic", "atkBaseMagic", "magicAtkRate");
        Atk("Fire", "atkBaseFire", "fireAtkRate");
        Atk("Lightning", "atkBaseThunder", "thunderAtkRate");
        Atk("Dark", "atkBaseDark", "darkAtkRate");
        stats.Add(new("Guard", "Physical", Num(row, "physGuardCutRate"), "0.0"));
        if (Num(row, "magGuardCutRate") > 0) stats.Add(new("Guard", "Magic", Num(row, "magGuardCutRate"), "0.0"));
        if (Num(row, "fireGuardCutRate") > 0) stats.Add(new("Guard", "Fire", Num(row, "fireGuardCutRate"), "0.0"));
        if (Num(row, "thunGuardCutRate") > 0) stats.Add(new("Guard", "Lightning", Num(row, "thunGuardCutRate"), "0.0"));
        if (Num(row, "darkGuardCutRate") > 0) stats.Add(new("Guard", "Dark", Num(row, "darkGuardCutRate"), "0.0"));
        stats.Add(new("Guard", "Stability", Num(row, "staminaGuardDef")));
        stats.Add(new("Other", "Durability", Num(row, "durability")));

        var scaling = new List<(string, string)>();
        void Scale(string stat, string field, string rateField)
        {
            double v = Num(row, field) * R(rateField);
            if (v > 0) scaling.Add((stat, Grade(v)));
        }
        Scale("STR", "correctStrength", "correctStrengthRate");
        Scale("DEX", "correctAgility", "correctAgilityRate");
        Scale("INT", "corretMagic", "correctMagicRate");
        Scale("FTH", "corretFaith", "correctFaithRate");
        Scale("LCK", "correctLuck", "correctLuckRate");

        var reqs = new List<(string, int)>();
        foreach (var (stat, field) in new[] { ("STR", "properStrength"), ("DEX", "properAgility"), ("INT", "properMagic"), ("FTH", "properFaith"), ("LCK", "properLuck") })
            if (Num(row, field) is var n and > 0) reqs.Add((stat, (int)n));

        int baseRow = (int)(item.Id - item.Id % 10000);
        return new ItemDetails(row.ID, item.Category, WeaponKind((int)Num(row, "weaponCategory")), IconId(item.Category, item.Id),
            Num(row, "weight"), stats, reqs, scaling,
            _info.GetValueOrDefault(baseRow) ?? _info.GetValueOrDefault(row.ID),
            _lore.GetValueOrDefault(baseRow) ?? _lore.GetValueOrDefault(row.ID));
    }

    ItemDetails Armor(InventoryItem item, PARAM.Row row)
    {
        var stats = new List<ItemStat>();
        // Absorption is stored as the fraction that gets through (0.93 = 7% absorbed).
        void Cut(string name, string field) => stats.Add(new("Absorption", name, Math.Round((1 - Num(row, field)) * 100, 1), "0.0"));
        Cut("Physical", "PhysDamageCutRate");
        Cut("Strike", "StrikeDamageCutRate");
        Cut("Slash", "SlashDamageCutRate");
        Cut("Thrust", "ThrustDamageCutRate");
        Cut("Magic", "MagicDamageCutRate");
        Cut("Fire", "FireDamageCutRate");
        Cut("Lightning", "ThunderDamageCutRate");
        Cut("Dark", "DarkDamageCutRate");
        stats.Add(new("Resistance", "Bleed", Num(row, "resistBlood")));
        stats.Add(new("Resistance", "Poison", Num(row, "resistPoison")));
        stats.Add(new("Resistance", "Frost", Num(row, "resistFrost")));
        stats.Add(new("Resistance", "Curse", Num(row, "resistCurse")));
        stats.Add(new("Other", "Poise", Math.Round((1 - Num(row, "toughnessDamageCutRate")) * 100, 1), "0.0"));
        string kind = Num(row, "headEquip") != 0 ? "Head" : Num(row, "bodyEquip") != 0 ? "Chest" : Num(row, "armEquip") != 0 ? "Hands" : "Legs";
        return new ItemDetails(row.ID, item.Category, kind, IconId(item.Category, item.Id), Num(row, "weight"), stats, [], [],
            _info.GetValueOrDefault(row.ID), _lore.GetValueOrDefault(row.ID));
    }

    /// <summary>
    /// A stat's scaling percentage on a CalcCorrectGraph curve: five break points (stat values) with the percentage at
    /// each, and an exponent per segment that bends it (negative bends the other way).
    /// </summary>
    double Graph(int id, int stat)
    {
        if (!_graphs.TryGetValue(id, out var g)) return 0;
        // g[0..4] stat break points, g[5..9] percentage at each, g[10..14] the exponent of each segment.
        if (stat <= g[0]) return g[5];
        for (int i = 1; i < 5; i++)
        {
            if (stat > g[i] && i < 4) continue;
            double x0 = g[i - 1], x1 = g[i], y0 = g[i + 4], y1 = g[i + 5], exp = g[i + 9];
            double t = x1 > x0 ? Math.Clamp((stat - x0) / (x1 - x0), 0, 1) : 1;
            t = exp > 0 ? Math.Pow(t, exp) : 1 - Math.Pow(1 - t, -exp);
            return y0 + (y1 - y0) * t;
        }
        return g[9];
    }

    static readonly string[] ScalingStats = ["STR", "DEX", "INT", "FTH", "LCK"];

    /// <summary>
    /// A weapon's attack rating per element for a character's stats, as the game's status screen shows it (one-handed):
    /// base damage at the weapon's level plus each scaling stat's share, using the weapon's correction curves and which
    /// stats its infusion lets touch each element. A stat below the weapon's requirement adds nothing.
    /// </summary>
    public IReadOnlyList<ItemStat> AttackRating(InventoryItem weapon, IReadOnlyDictionary<string, int> stats)
    {
        var row = Find(ItemCategory.Weapon, weapon.Id);
        if (row == null) return [];
        int level = Math.Max(0, weapon.Upgrade);
        var rf = _reinforce.GetValueOrDefault((int)Num(row, "reinforceTypeId") + level)
                 ?? _reinforce.GetValueOrDefault((int)Num(row, "reinforceTypeId"));
        double R(string field) => rf == null ? 1 : Num(rf, field);
        double[] correct =
        [
            Num(row, "correctStrength") * R("correctStrengthRate"), Num(row, "correctAgility") * R("correctAgilityRate"),
            Num(row, "corretMagic") * R("correctMagicRate"), Num(row, "corretFaith") * R("correctFaithRate"),
            Num(row, "correctLuck") * R("correctLuckRate"),
        ];
        string[] properFields = ["properStrength", "properAgility", "properMagic", "properFaith", "properLuck"];
        bool[] met = properFields.Select((f, i) => stats.GetValueOrDefault(ScalingStats[i]) >= Num(row, f)).ToArray();
        uint bits = _elementCorrect.GetValueOrDefault((int)Num(row, "attackElementCorrectId"), 0b00000_00000_00000_00100_00011u);
        var result = new List<ItemStat>();
        (string Name, string Base, string Rate, string Graph)[] elements =
        [
            ("Physical", "atkBasePhysics", "physicsAtkRate", "correctType"),
            ("Magic", "atkBaseMagic", "magicAtkRate", "correctType_Magic"),
            ("Fire", "atkBaseFire", "fireAtkRate", "correctType_Fire"),
            ("Lightning", "atkBaseThunder", "thunderAtkRate", "correctType_Thunder"),
            ("Dark", "atkBaseDark", "darkAtkRate", "correctType_Dark"),
        ];
        for (int e = 0; e < elements.Length; e++)
        {
            var (name, baseField, rateField, graphField) = elements[e];
            double basis = Num(row, baseField) * R(rateField);
            if (basis <= 0) continue;
            double bonus = 0;
            for (int s = 0; s < 5; s++)
            {
                // Element e, stat s: bit e * 5 + s says whether the stat scales that element.
                if ((bits >> (e * 5 + s) & 1) == 0 || !met[s] || correct[s] <= 0) continue;
                bonus += basis * correct[s] / 100 * Graph((int)Num(row, graphField), stats.GetValueOrDefault(ScalingStats[s])) / 100;
            }
            result.Add(new("Attack", name, Math.Floor(basis + bonus)));
        }
        return result;
    }

    /// <summary>DS3's scaling letters from the effective correction value.</summary>
    public static string Grade(double v) => v >= 175 ? "S" : v >= 140 ? "A" : v >= 90 ? "B" : v >= 60 ? "C" : v >= 25 ? "D" : "E";

    // EquipParamWeapon.weaponCategory groups whole families (greatswords count as swords), checked against the names.
    static string WeaponKind(int category) => category switch
    {
        0 => "Dagger", 1 => "Sword", 2 => "Thrusting Sword", 3 => "Curved Sword", 4 => "Axe", 5 => "Hammer",
        6 => "Spear", 7 => "Halberd", 8 => "Catalyst", 9 => "Fist", 10 => "Bow", 11 => "Crossbow",
        12 => "Shield", 13 => "Arrow",
        _ => "Weapon",
    };
}

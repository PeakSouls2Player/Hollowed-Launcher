using DSCollection.Core.Games.Ds3;
using DSCollection.Core.Model;
using DSCollection.Core.Stats;
using SoulsFormats;

namespace DSCollection.Launcher.Model.OneCharacter;

/// <summary>
/// One DS3 starting class as the game's CharaInitParam row 3000 + id holds it: soul level, the nine stats, the gear the
/// character starts with equipped and the goods in the bag. Stats and SL also come from <see cref="StatClassTables"/> when no
/// regulation can be read (then <see cref="HasGear"/> is false and a new character keeps its template's starting gear).
/// </summary>
public sealed record Ds3ClassStart(int Id, string Name, int SoulLevel, int[] Stats)
{
    public IReadOnlyList<InventoryItem> Items { get; init; } = [];
    public Loadout? Equipped { get; init; }
    public bool HasGear => Equipped != null;

    /// <summary>Base max HP for the class's Vigor (<see cref="Ds3ClassStarts.HpFor"/>).</summary>
    public int Hp => Ds3ClassStarts.HpFor(Stats[0]);
    /// <summary>Base max stamina for the class's Endurance (<see cref="Ds3ClassStarts.StaminaFor"/>), null outside the known table.</summary>
    public int? Stamina => Ds3ClassStarts.StaminaFor(Stats[2]);

    /// <summary>Short gear line for the class card, e.g. "Long Sword, Knight Shield, Knight set". Null without gear.</summary>
    public string? GearLine { get; init; }
}

/// <summary>The ten DS3 classes (ids 0-9, Ds3Summary.ClassNames order: Knight ... Deprived).</summary>
public static class Ds3ClassStarts
{
    public const int FirstRow = 3000;

    /// <summary>
    /// DS3 base max HP by Vigor: CalcCorrectGraph row 100 of the regulation (stages 1/15/27/50/99 -> 300/550/1000/1300/1400,
    /// exponents 2/-1.2/-1.5/-1.2), the game's usual graph rule, rounded down. Checked against the saves: VGR 12 = 454 and
    /// VGR 18 = 681 (the slots' base max HP), and Fextralife's Vigor table (10 = 403, 20 = 764).
    /// </summary>
    public static int HpFor(int vigor)
    {
        double[] x = [1, 15, 27, 50, 99], y = [300, 550, 1000, 1300, 1400], e = [2, -1.2, -1.5, -1.2, 1];
        vigor = Math.Clamp(vigor, 1, 99);
        int i = 0;
        while (i < 3 && vigor > x[i + 1]) i++;
        double r = (vigor - x[i]) / (x[i + 1] - x[i]);
        double g = e[i] > 0 ? Math.Pow(r, e[i]) : 1 - Math.Pow(1 - r, -e[i]);
        return (int)Math.Floor(y[i] + (y[i + 1] - y[i]) * g + 1e-6);
    }

    /// <summary>DS3 base max stamina for Endurance 9-20 (Fextralife's Endurance table; END 11 = 95 and 12 = 97 checked on the saves). Null outside.</summary>
    public static int? StaminaFor(int endurance) => endurance is >= 9 and <= 20 ? StaminaTable[endurance - 9] : null;
    static readonly int[] StaminaTable = [92, 94, 95, 97, 98, 100, 102, 104, 106, 108, 110, 112];

    /// <summary>The classes from <see cref="StatClassTables"/> alone (stats and SL, no gear).</summary>
    public static IReadOnlyList<Ds3ClassStart> FromTables() =>
        Ds3Summary.ClassNames.Select((n, i) =>
        {
            var b = StatClassTables.Baseline(Game.Ds3, n);
            return new Ds3ClassStart(i, n, b.SoulLevel, b.Stats.ToArray());
        }).ToList();

    /// <summary>
    /// The classes with their gear from a DS3 regulation (Data0.bdt; the Collection's own build first, see
    /// LauncherSettings.ResolveDs3Regulation) laid out by data/ref/paramdefs/DS3/CharaInitParam.xml. A row whose stats do not
    /// match the class table (another mod's classes) is used as the regulation says: the game makes characters from it.
    /// Falls back to <see cref="FromTables"/> when the regulation or the paramdef cannot be read.
    /// </summary>
    public static IReadOnlyList<Ds3ClassStart> Load(string? regulation, string? paramdefDir, Func<ItemCategory, int, string?>? names = null)
    {
        var tables = FromTables();
        if (regulation == null || paramdefDir == null || !File.Exists(regulation)) return tables;
        string def = Path.Combine(paramdefDir, "CharaInitParam.xml");
        if (!File.Exists(def)) return tables;
        try
        {
            var reg = SoulsFormats.Cryptography.RegulationDecryptor.DecryptDS3Regulation(regulation);
            var file = reg.Files.FirstOrDefault(f => f.Name.EndsWith("CharaInitParam.param", StringComparison.OrdinalIgnoreCase));
            if (file == null) return tables;
            var p = PARAM.Read(file.Bytes);
            p.ApplyParamdef(PARAMDEF.XmlDeserialize(def));
            var list = new List<Ds3ClassStart>();
            foreach (var t in tables)
            {
                var row = p.Rows.FirstOrDefault(r => r.ID == FirstRow + t.Id);
                list.Add(row == null ? t : FromRow(t, row, names));
            }
            return list;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or EndOfStreamException or FormatException or OverflowException or InvalidCastException)
        { return tables; }
    }

    static Ds3ClassStart FromRow(Ds3ClassStart t, PARAM.Row row, Func<ItemCategory, int, string?>? names)
    {
        int I(string f) => row[f] is { } c ? Convert.ToInt32(c.Value) : -1;
        // CharaInitParam's DS3 meaning (checked on the Collection's regulation: Knight row 3000 = 12 10 11 15 13 12 9 9 7, SL 9):
        // baseVit = Vigor, baseWil = Attunement, baseEnd = Endurance, baseDurability = Vitality, baseStr, baseDex,
        // baseMag = Intelligence, baseFai, baseLuc. Ds3SaveReader order: VGR ATN END VIT STR DEX INT FTH LCK.
        int[] stats = [I("baseVit"), I("baseWil"), I("baseEnd"), I("baseDurability"), I("baseStr"), I("baseDex"), I("baseMag"), I("baseFai"), I("baseLuc")];
        int sl = I("soulLvl");
        if (stats.Any(s => s is < 1 or > 99) || sl < 1 || sl != stats.Sum() - 89) { stats = t.Stats; sl = t.SoulLevel; }

        var items = new List<InventoryItem>();
        string? N(ItemCategory c, int id) => names?.Invoke(c, id);
        int? Weapon(string f)
        {
            int id = I(f);
            if (id <= 0) return null;
            items.Add(new InventoryItem(ItemCategory.Weapon, id, 1, Name: N(ItemCategory.Weapon, id)));
            return id;
        }
        int? Armor(string f)
        {
            int id = I(f);
            if (id <= 0) return null;
            items.Add(new InventoryItem(ItemCategory.Armor, id, 1, Name: N(ItemCategory.Armor, id)));
            return id;
        }
        int?[] right = [Weapon("equip_Wep_Right"), Weapon("equip_Subwep_Right"), null];
        int?[] left = [Weapon("equip_Wep_Left"), Weapon("equip_Subwep_Left"), null];
        int? head = Armor("equip_Helm"), chest = Armor("equip_Armor"), hands = Armor("equip_Gaunt"), legs = Armor("equip_Leg");
        var rings = new int?[4];
        for (int k = 0; k < 4; k++)
        {
            int id = I($"equip_Accessory{k + 1}");
            if (id > 0) { rings[k] = id; items.Add(new InventoryItem(ItemCategory.Ring, id, 1, Name: N(ItemCategory.Ring, id))); }
        }
        var spells = new List<int?>();
        for (int k = 1; k <= 7; k++)
        {
            int id = I($"equip_Spell_{k:D2}");
            if (id > 0) { spells.Add(id); items.Add(new InventoryItem(ItemCategory.Spell, id, 1, Name: N(ItemCategory.Spell, id))); }
        }
        // Ammunition only where the row gives a count (the Thief's arrows; every row names default arrows and bolts).
        foreach (var (f, n) in new[] { ("equip_Arrow", "arrowNum"), ("equip_Bolt", "boltNum"), ("equip_SubArrow", "subArrowNum"), ("equip_SubBolt", "subBoltNum") })
        {
            int id = I(f), q = I(n);
            if (id > 0 && q > 0) items.Add(new InventoryItem(ItemCategory.Ammo, id, q, Name: N(ItemCategory.Ammo, id)));
        }
        for (int k = 1; k <= 10; k++)
        {
            int id = I($"Item_{k:D2}"), q = I($"itemNum_{k:D2}");
            if (id > 0 && q > 0) items.Add(new InventoryItem(ItemCategory.Goods, id, q, Name: N(ItemCategory.Goods, id)));
        }
        for (int k = 1; k <= 8; k++)
        {
            int id = I($"SecondaryItem_{k:D2}"), q = I($"secondaryItemNum_{k:D2}");
            if (id > 0 && q > 0) items.Add(new InventoryItem(ItemCategory.Goods, id, q, Name: N(ItemCategory.Goods, id)));
        }
        // One entry per row: the same goods named twice (a row's item and secondary item) stack.
        var merged = items.GroupBy(i => (i.Category, i.Id))
            .Select(g => g.First() with { Quantity = g.Key.Category is ItemCategory.Goods or ItemCategory.Ammo ? g.Sum(x => x.Quantity) : 1 }).ToList();

        var gear = new[] { right[0], left[0] }.OfType<int>().Select(id => N(ItemCategory.Weapon, id)).OfType<string>().ToList();
        string? chestName = chest is int c ? N(ItemCategory.Armor, c) : null;
        if (chestName != null) gear.Add(chestName);
        if (spells.Count > 0 && spells[0] is int s0 && N(ItemCategory.Spell, s0) is { } sn) gear.Add(sn);

        return t with
        {
            SoulLevel = sl, Stats = stats, Items = merged,
            Equipped = new Loadout(right, left, head, chest, hands, legs, rings, spells.ToArray()),
            GearLine = gear.Count > 0 ? string.Join(", ", gear) : null,
        };
    }

    /// <summary>
    /// Writer tables from the same regulation: EquipParamWeapon/Protector durability by base row, and sortId by base row
    /// (weapons, armour) or id (goods, spells, rings), so the gear a new character starts with is whole and sorted like
    /// the game's own. Null when the regulation can't be read (the writer then uses its fallbacks).
    /// </summary>
    public static Core.Games.Ds3.Ds3WriterOptions? WriterOptions(string? regulation, string? paramdefDir)
    {
        if (regulation == null || paramdefDir == null || !File.Exists(regulation)) return null;
        try
        {
            var reg = SoulsFormats.Cryptography.RegulationDecryptor.DecryptDS3Regulation(regulation);
            PARAM? Read(string name)
            {
                var file = reg.Files.FirstOrDefault(f => f.Name.EndsWith("\\" + name + ".param", StringComparison.OrdinalIgnoreCase) || f.Name.EndsWith("/" + name + ".param", StringComparison.OrdinalIgnoreCase));
                string def = Path.Combine(paramdefDir, name + ".xml");
                if (file == null || !File.Exists(def)) return null;
                var p = PARAM.Read(file.Bytes);
                p.ApplyParamdef(PARAMDEF.XmlDeserialize(def));
                return p;
            }
            var dur = new Dictionary<int, int>(); var sort = new Dictionary<int, int>();
            void Take(PARAM? p, bool durability)
            {
                if (p == null) return;
                foreach (var r in p.Rows)
                {
                    if (r["sortId"] is { } sc) sort.TryAdd(r.ID, Convert.ToInt32(sc.Value));
                    if (durability && r["durability"] is { } dc && Convert.ToInt32(dc.Value) is int d && d > 0) dur.TryAdd(r.ID, d);
                }
            }
            Take(Read("EquipParamWeapon"), true);
            Take(Read("EquipParamProtector"), true);
            Take(Read("EquipParamGoods"), false);
            Take(Read("EquipParamAccessory"), false);
            return dur.Count == 0 && sort.Count == 0 ? null : new Core.Games.Ds3.Ds3WriterOptions { Durability = dur, SortIds = sort };
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or EndOfStreamException or FormatException or OverflowException or InvalidCastException)
        { return null; }
    }
}

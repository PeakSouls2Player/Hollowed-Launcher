namespace DSCollection.Launcher.Model.Npcs;

/// <summary>What a ware is (data/npcs/ware-kinds.tsv): finer than the game text's category, so shields, catalysts and spell schools part.</summary>
public enum WareKind { Weapon, Bow, Shield, Catalyst, Talisman, Flame, Ammo, Armor, Ring, Sorcery, Miracle, Pyromancy, Hex, Consumable, Upgrade, Tool }

/// <summary>The goods filters of the Merchants page, in the order their chips stand.</summary>
public enum GoodsGroup { Weapons, Shields, Catalysts, Armor, Rings, Spells, Ammo, Consumables, Upgrades, Tools, Trades }

/// <summary>What an NPC does besides selling (data/npcs/services.tsv), in the order their chips stand.</summary>
public enum ServiceKind { Reinforce, Infuse, Armor, Repair, Souls, Level, Estus, Cleanse }

/// <summary>One service an NPC offers.</summary>
/// <param name="Max">The highest level it reaches ("+15"), or a short limit ("15 infusions"); empty when it has none.</param>
/// <param name="Options">Paths, infusions or what it does, in our words.</param>
/// <param name="Cost">What it costs: titanite, embers, souls.</param>
/// <param name="Unlock">What opens it, in our words; empty when it is there from the start.</param>
/// <param name="Bosses">data/bosses ids that must be felled first.</param>
/// <param name="Needs">Items the NPC must be given (embers, coals, the kiln): goods ids (DS2 item ids).</param>
public sealed record NpcService(ServiceKind Kind, string Name, string Max, string Options, string Cost, string Unlock,
    IReadOnlyList<string> Bosses, IReadOnlyList<int> Needs);

/// <summary>
/// The Merchants page's filters: goods chips and service chips, any of which may match (an NPC who sells rings OR
/// spells OR reinforces). Locked stock (waiting on a lord this character has not felled) counts unless left out.
/// </summary>
public sealed record MerchantFilter(IReadOnlySet<GoodsGroup> Goods, IReadOnlySet<ServiceKind> Services, bool IncludeLocked = true)
{
    public static readonly MerchantFilter None = new(new HashSet<GoodsGroup>(), new HashSet<ServiceKind>());

    public bool Active => Goods.Count > 0 || Services.Count > 0;

    /// <summary>The page's filter button: "All merchants", or what is asked for ("Rings · Reinforce"), and "unlocked only" when locked stock is left out.</summary>
    public string Summary
    {
        get
        {
            var parts = Goods.Order().Select(Title).Concat(Services.Order().Select(Title)).ToList();
            if (parts.Count == 0) parts.Add("All merchants");
            if (!IncludeLocked) parts.Add("unlocked only");
            return string.Join(" · ", parts);
        }
    }

    /// <summary>The groups a ware falls in: its kind's group, and Trades as well when it is bought with a boss soul.</summary>
    public static IEnumerable<GoodsGroup> GroupsOf(ShopLine line)
    {
        yield return GroupOf(line.Kind);
        if (line.Trade) yield return GoodsGroup.Trades;
    }

    public static GoodsGroup GroupOf(WareKind kind) => kind switch
    {
        WareKind.Weapon or WareKind.Bow => GoodsGroup.Weapons,
        WareKind.Shield => GoodsGroup.Shields,
        WareKind.Catalyst or WareKind.Talisman or WareKind.Flame => GoodsGroup.Catalysts,
        WareKind.Ammo => GoodsGroup.Ammo,
        WareKind.Armor => GoodsGroup.Armor,
        WareKind.Ring => GoodsGroup.Rings,
        WareKind.Sorcery or WareKind.Miracle or WareKind.Pyromancy or WareKind.Hex => GoodsGroup.Spells,
        WareKind.Consumable => GoodsGroup.Consumables,
        WareKind.Upgrade => GoodsGroup.Upgrades,
        _ => GoodsGroup.Tools,
    };

    public static bool IsSpell(WareKind kind) => kind is WareKind.Sorcery or WareKind.Miracle or WareKind.Pyromancy or WareKind.Hex;

    /// <summary>A boss soul trade is a service too: Straid, Ornifex and Ludleth list it, the DSR Giant Blacksmith only as a service.</summary>
    static bool CountsAs(GoodsGroup group, NpcService service) => group == GoodsGroup.Trades && service.Kind == ServiceKind.Souls;

    /// <summary>The wares of a group this merchant has (open ones only when <paramref name="includeLocked"/> is false).</summary>
    public static int Count(Merchant m, GoodsGroup group, Func<ShopLine, bool> open, bool includeLocked = true) =>
        m.Stock.Count(l => GroupsOf(l).Contains(group) && (includeLocked || open(l)));

    /// <summary>Whether the merchant offers the group at all: wares, or the service that stands for it.</summary>
    public static bool Offers(Merchant m, GoodsGroup group, Func<ShopLine, bool> open, bool includeLocked = true) =>
        Count(m, group, open, includeLocked) > 0 || m.Services.Any(s => CountsAs(group, s) && (includeLocked || ServiceOpen(s, open)));

    public static bool Offers(Merchant m, ServiceKind kind, Func<ShopLine, bool> open, bool includeLocked = true) =>
        m.Services.Any(s => s.Kind == kind && (includeLocked || ServiceOpen(s, open)));

    /// <summary>A service is open when no lord stands in its way (the same test the page uses for a ware).</summary>
    static bool ServiceOpen(NpcService s, Func<ShopLine, bool> open) =>
        open(new ShopLine(0, Core.Model.ItemCategory.Other, 0, 0, null, 0, -1, "", s.Bosses));

    /// <summary>Any selected chip matches; nothing selected matches everyone.</summary>
    public bool Matches(Merchant m, Func<ShopLine, bool> open) =>
        !Active
        || Goods.Any(g => Offers(m, g, open, IncludeLocked))
        || Services.Any(s => Offers(m, s, open, IncludeLocked));

    /// <summary>Why a merchant matched: each selected goods group they have (with its count) and each selected service.</summary>
    public IEnumerable<(string Label, int Count)> Reasons(Merchant m, Func<ShopLine, bool> open)
    {
        foreach (var g in Goods.Order())
        {
            int n = Count(m, g, open, IncludeLocked);
            if (n > 0) yield return (Title(g), n);
            else if (Offers(m, g, open, IncludeLocked)) yield return (Title(g), 0);
        }
        foreach (var s in Services.Order())
            if (m.Services.FirstOrDefault(x => x.Kind == s && (IncludeLocked || ServiceOpen(x, open))) is { } service)
                yield return (service.Max.StartsWith('+') ? $"{Title(s)} {service.Max}" : Title(s), 0);
    }

    /// <summary>Spells by school: how many of each this merchant (or a whole world) sells.</summary>
    public static IReadOnlyList<(WareKind School, int Count)> Schools(IEnumerable<Merchant> merchants, Func<ShopLine, bool> open, bool includeLocked = true) =>
        merchants.SelectMany(m => m.Stock).Where(l => IsSpell(l.Kind) && (includeLocked || open(l)))
            .GroupBy(l => l.Kind).OrderBy(g => g.Key).Select(g => (g.Key, g.Count())).ToList();

    /// <summary>Parses "rings,spells,reinforce,locked=0" (DSC_NPC_FILTER) into a filter; unknown words are skipped.</summary>
    public static MerchantFilter Parse(string text)
    {
        var goods = new HashSet<GoodsGroup>();
        var services = new HashSet<ServiceKind>();
        bool locked = true;
        foreach (var word in text.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            string w = word.ToLowerInvariant();
            if (w is "locked=0" or "nolocked") locked = false;
            else if (Enum.TryParse<GoodsGroup>(w, true, out var g)) goods.Add(g);
            else if (Enum.TryParse<ServiceKind>(w, true, out var s)) services.Add(s);
            else if (w switch { "spell" => GoodsGroup.Spells, "ring" => GoodsGroup.Rings, "weapon" => GoodsGroup.Weapons, "shield" => GoodsGroup.Shields,
                         "catalyst" or "talismans" => GoodsGroup.Catalysts, "upgrade" or "materials" => GoodsGroup.Upgrades, "keys" => GoodsGroup.Tools,
                         "trade" or "soultrades" => GoodsGroup.Trades, _ => (GoodsGroup?)null } is { } alias) goods.Add(alias);
            else if (w switch { "ascend" or "infusion" => ServiceKind.Infuse, "levelup" => ServiceKind.Level, "transpose" => ServiceKind.Souls, _ => (ServiceKind?)null } is { } salias) services.Add(salias);
        }
        return new MerchantFilter(goods, services, locked);
    }

    public static string Title(GoodsGroup g) => g switch
    {
        GoodsGroup.Weapons => "Weapons",
        GoodsGroup.Shields => "Shields",
        GoodsGroup.Catalysts => "Catalysts & Talismans",
        GoodsGroup.Armor => "Armor",
        GoodsGroup.Rings => "Rings",
        GoodsGroup.Spells => "Spells",
        GoodsGroup.Ammo => "Ammo",
        GoodsGroup.Consumables => "Consumables",
        GoodsGroup.Upgrades => "Upgrade materials",
        GoodsGroup.Tools => "Keys & Tools",
        _ => "Boss soul trades",
    };

    public static string Title(ServiceKind s) => s switch
    {
        ServiceKind.Reinforce => "Reinforce",
        ServiceKind.Infuse => "Infuse & Ascend",
        ServiceKind.Armor => "Reinforce armor",
        ServiceKind.Repair => "Repair",
        ServiceKind.Souls => "Soul trades",
        ServiceKind.Level => "Level up",
        ServiceKind.Estus => "Estus",
        _ => "Curse & Sin",
    };

    public static string Title(WareKind school) => school switch
    {
        WareKind.Sorcery => "Sorcery",
        WareKind.Miracle => "Miracles",
        WareKind.Pyromancy => "Pyromancy",
        WareKind.Hex => "Hexes",
        _ => school.ToString(),
    };
}

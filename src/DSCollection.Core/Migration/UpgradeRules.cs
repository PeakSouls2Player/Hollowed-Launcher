using DSCollection.Core.Model;

namespace DSCollection.Core.Migration;

/// <summary>
/// Reinforcement and infusion rules per game, and how a level or an infusion maps from one game to another.
/// Rules (labels as in docs/migration.md):
/// <list type="bullet">
/// <item>DSR: normal path +15 for regular weapons, +5 for special (boss/unique) weapons; the infusion path is in the id
/// (hundreds digit, DsrItemNames.InfusionNames) and sets its own maximum: Crystal 5, Lightning 5, Raw 5, Magic 10,
/// Enchanted 5, Divine 10, Occult 5, Fire 10, Chaos 5. The path table is the well-known DS1 upgrade tree (wiki
/// knowledge, inferred; not checked against params here). Which weapons are regular is observed: the row names list
/// "[Crystal]".."[Chaos]" rows only for infusable (regular) weapons.</item>
/// <item>DS2: +10 regular / +5 special; infusion is a separate record byte (Ds2SaveReader.InfusionNames).</item>
/// <item>DS3: +10 regular / +5 special; id = base + infusion*100 + level (Ds3ItemNames.InfusionNames). Armor cannot be
/// reinforced in DS3 (max 0).</item>
/// </list>
/// A level maps as a fraction of the maximum: round(level * toMax / fromMax), at least +1 when the source is above +0
/// and the target can be reinforced at all. The migrator applies these only when an item changes game; an item written
/// back to the game it was read from keeps its exact native id, level and infusion (Migrator, "origin" rule).
/// Labels: the DSR path maxima and the DS2/DS3 +10/+5 split are wiki rules (inferred, not checked against params here);
/// which weapons are regular is observed in the row names (infused rows exist); the infusion table is a design choice.
/// </summary>
public static class UpgradeRules
{
    /// <summary>DSR max level per infusion path (index = DsrItemNames.InfusionNames); index 0 (Normal) uses the row's own max.</summary>
    public static readonly IReadOnlyList<int> DsrPathMax = [15, 5, 5, 5, 10, 5, 10, 5, 10, 5];

    public static IReadOnlyList<string> InfusionNames(Game game) => game switch
    {
        Game.Dsr => Games.Dsr.DsrItemNames.InfusionNames,
        Game.Ds2 => Games.Ds2.Ds2SaveReader.InfusionNames,
        Game.Ds3 => Games.Ds3.Ds3ItemNames.InfusionNames,
        _ => throw new ArgumentOutOfRangeException(nameof(game)),
    };

    /// <summary>Index of a native infusion name (0 = none/Normal); -1 if the game has no such infusion.</summary>
    public static int InfusionIndex(Game game, string? name)
    {
        if (string.IsNullOrEmpty(name) || name is "Normal") return 0;
        var names = InfusionNames(game);
        for (int i = 1; i < names.Count; i++)
            if (string.Equals(names[i], name, StringComparison.OrdinalIgnoreCase)) return i;
        return -1;
    }

    /// <summary>
    /// The highest level of <paramref name="item"/> in <paramref name="game"/> with infusion <paramref name="infusion"/>
    /// (native name; null = none). Null when the catalog does not know it.
    /// </summary>
    public static int? MaxLevel(Game game, CatalogItem item, string? infusion)
    {
        var m = item.For(game);
        if (m.MaxUpgrade is not int baseMax) return null;
        if (game == Game.Dsr && item.IsWeaponFamily)
        {
            int path = InfusionIndex(Game.Dsr, infusion);
            if (path > 0) return DsrPathMax[path];
        }
        return baseMax;
    }

    /// <summary>Maps a level as a fraction of the maximum.</summary>
    public static int MapLevel(int level, int fromMax, int toMax)
    {
        if (level <= 0 || toMax <= 0) return 0;
        if (fromMax <= 0) return Math.Min(level, toMax);
        int v = (int)Math.Round((double)level * toMax / fromMax, MidpointRounding.AwayFromZero);
        return Math.Clamp(v, 1, toMax);
    }

    // ------------------------------------------------------------------ infusions

    /// <summary>
    /// One row of the explicit infusion table: a native infusion and its closest native infusion in each game
    /// (null = none). Design choice (manual), documented in docs/migration.md; every non-identity step is reported as lossy.
    /// </summary>
    public sealed record InfusionRow(Game Game, string Name, string? Dsr, string? Ds2, string? Ds3, string Why);

    public static readonly IReadOnlyList<InfusionRow> InfusionTable =
    [
        // DSR (DsrItemNames.InfusionNames)
        new(Game.Dsr, "Crystal", "Crystal", "Raw", "Raw", "DS1 Crystal = more physical damage; closest: Raw (DS3 Crystal is an INT/magic infusion, a false friend)"),
        new(Game.Dsr, "Lightning", "Lightning", "Lightning", "Lightning", "same element"),
        new(Game.Dsr, "Raw", "Raw", "Raw", "Raw", "same name and role"),
        new(Game.Dsr, "Magic", "Magic", "Magic", "Crystal", "DS3 has no Magic infusion; Crystal adds magic damage with INT scaling"),
        new(Game.Dsr, "Enchanted", "Enchanted", "Enchanted", "Crystal", "INT-scaling magic; DS3 Crystal is the closest"),
        new(Game.Dsr, "Divine", "Divine", "Lightning", "Blessed", "FTH magic; DS2 has no faith infusion, its Lightning scales with FTH; DS3 Blessed scales with FTH"),
        new(Game.Dsr, "Occult", "Occult", "Dark", "Blessed", "FTH-scaling; DS2 Dark (INT/FTH) closest, DS3 Blessed closest"),
        new(Game.Dsr, "Fire", "Fire", "Fire", "Fire", "same element"),
        new(Game.Dsr, "Chaos", "Chaos", "Fire", "Chaos", "fire with humanity scaling; DS2 Fire, DS3 Chaos (fire, INT/FTH)"),
        // DS2 (Ds2SaveReader.InfusionNames)
        new(Game.Ds2, "Fire", "Fire", "Fire", "Fire", "same element"),
        new(Game.Ds2, "Magic", "Magic", "Magic", "Crystal", "DS3 has no Magic infusion"),
        new(Game.Ds2, "Lightning", "Lightning", "Lightning", "Lightning", "same element"),
        new(Game.Ds2, "Dark", "Occult", "Dark", "Dark", "DSR has no dark infusion; Occult (FTH-scaling) closest"),
        new(Game.Ds2, "Poison", null, "Poison", "Poison", "DSR has no poison infusion"),
        new(Game.Ds2, "Bleed", null, "Bleed", "Blood", "DSR has no bleed infusion; DS3 calls it Blood"),
        new(Game.Ds2, "Raw", "Raw", "Raw", "Raw", "same name and role"),
        new(Game.Ds2, "Enchanted", "Enchanted", "Enchanted", "Crystal", "INT-scaling magic"),
        new(Game.Ds2, "Mundane", null, "Mundane", "Refined", "scales with the lowest stat; DS3 Refined (balanced STR/DEX) closest, DSR none"),
        // DS3 (Ds3ItemNames.InfusionNames)
        new(Game.Ds3, "Heavy", null, null, "Heavy", "STR scaling: no equivalent infusion"),
        new(Game.Ds3, "Sharp", null, null, "Sharp", "DEX scaling: no equivalent infusion"),
        new(Game.Ds3, "Refined", null, "Mundane", "Refined", "balanced scaling: DS2 Mundane closest, DSR none"),
        new(Game.Ds3, "Simple", null, null, "Simple", "FP regen: no equivalent"),
        new(Game.Ds3, "Crystal", "Enchanted", "Enchanted", "Crystal", "magic damage that scales with INT: DS1/DS2 Enchanted (not DS1 Crystal, a false friend)"),
        new(Game.Ds3, "Fire", "Fire", "Fire", "Fire", "same element"),
        new(Game.Ds3, "Chaos", "Chaos", "Fire", "Chaos", "fire family"),
        new(Game.Ds3, "Lightning", "Lightning", "Lightning", "Lightning", "same element"),
        new(Game.Ds3, "Deep", "Occult", "Dark", "Deep", "dark damage; DSR Occult closest"),
        new(Game.Ds3, "Dark", "Occult", "Dark", "Dark", "dark damage; DSR Occult closest"),
        new(Game.Ds3, "Poison", null, "Poison", "Poison", "poison"),
        new(Game.Ds3, "Blood", null, "Bleed", "Blood", "bleed"),
        new(Game.Ds3, "Raw", "Raw", "Raw", "Raw", "same name and role"),
        new(Game.Ds3, "Blessed", "Divine", "Lightning", "Blessed", "FTH scaling; DS2 Lightning scales with FTH"),
        new(Game.Ds3, "Hollow", null, null, "Hollow", "LCK scaling: no equivalent"),
    ];

    /// <summary>Maps a native infusion of <paramref name="from"/> to <paramref name="to"/>. Returns (null, null) for none.</summary>
    public static (string? Infusion, string? Why) MapInfusion(Game from, string? infusion, Game to)
    {
        if (string.IsNullOrEmpty(infusion) || infusion == "Normal") return (null, null);
        if (from == to) return (infusion, null);
        var row = InfusionTable.FirstOrDefault(r => r.Game == from && string.Equals(r.Name, infusion, StringComparison.OrdinalIgnoreCase));
        if (row == null) return (null, $"{from} infusion '{infusion}' is not in the infusion table");
        string? target = to switch { Game.Dsr => row.Dsr, Game.Ds2 => row.Ds2, _ => row.Ds3 };
        return (target, row.Why);
    }
}

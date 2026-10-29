using DSCollection.Core.Model;

namespace DSCollection.Core.Stats;

/// <summary>
/// Starting-class rows for the three games, in each game's <see cref="StatTranslator.StatNames"/> order.
/// Sources (see docs/research/stats-*.md):
/// DSR: wikidot + Fextralife class pages (2 sources agree; no DSR save to check against, so unverified against a save).
/// DS2: Fandom Classes (Dark Souls II) (1 source); Swordsman and Sorcerer rows confirmed on Michael's real save.
/// DS3: Fextralife Classes (1 source); Knight row confirmed on Michael's real save.
/// </summary>
public static class StatClassTables
{
    /// <summary>DSR order: VIT ATN END STR DEX RES INT FTH. SL is the class's starting SL (DSR SL depends on class).</summary>
    static readonly (string Name, int Sl, int[] Stats)[] Dsr =
    [
        ("Warrior", 4, [11, 8, 12, 13, 13, 11, 9, 9]),
        ("Knight", 5, [14, 10, 10, 11, 11, 10, 9, 11]),
        ("Wanderer", 3, [10, 11, 10, 10, 14, 12, 11, 8]),
        ("Thief", 5, [9, 11, 9, 9, 15, 10, 12, 11]),
        ("Bandit", 4, [12, 8, 14, 14, 9, 11, 8, 10]),
        ("Hunter", 4, [11, 9, 11, 12, 14, 11, 9, 9]),
        ("Sorcerer", 3, [8, 15, 8, 9, 11, 8, 15, 8]),
        ("Pyromancer", 1, [10, 12, 11, 12, 9, 12, 10, 8]),
        ("Cleric", 2, [11, 11, 9, 12, 8, 11, 8, 14]),
        ("Deprived", 6, [11, 11, 11, 11, 11, 11, 11, 11]),
    ];

    /// <summary>DS2 menu order: VGR END VIT ATN STR DEX ADP INT FTH. SL = sum - 53 for every class.</summary>
    static readonly (string Name, int Sl, int[] Stats)[] Ds2 =
    [
        ("Warrior", 12, [7, 6, 6, 5, 15, 11, 5, 5, 5]),
        ("Knight", 13, [12, 6, 7, 4, 11, 8, 9, 3, 6]),
        ("Swordsman", 12, [4, 8, 4, 6, 9, 16, 6, 7, 5]),
        ("Bandit", 11, [9, 7, 11, 2, 9, 14, 3, 1, 8]),
        ("Cleric", 14, [10, 3, 8, 10, 11, 5, 4, 4, 12]),
        ("Sorcerer", 11, [5, 6, 5, 12, 3, 7, 8, 14, 4]),
        ("Explorer", 10, [7, 6, 9, 7, 6, 6, 12, 5, 5]),
        ("Deprived", 1, [6, 6, 6, 6, 6, 6, 6, 6, 6]),
    ];

    /// <summary>DS3 order: VGR ATN END VIT STR DEX INT FTH LCK. SL = sum - 89 for every class.</summary>
    static readonly (string Name, int Sl, int[] Stats)[] Ds3 =
    [
        ("Knight", 9, [12, 10, 11, 15, 13, 12, 9, 9, 7]),
        ("Mercenary", 8, [11, 12, 11, 10, 10, 16, 10, 8, 9]),
        ("Warrior", 7, [14, 6, 12, 11, 16, 9, 8, 9, 11]),
        ("Herald", 9, [12, 10, 9, 12, 12, 11, 8, 13, 11]),
        ("Thief", 5, [10, 11, 10, 9, 9, 13, 10, 8, 14]),
        ("Assassin", 10, [10, 14, 11, 10, 10, 14, 11, 9, 10]),
        ("Sorcerer", 6, [9, 16, 9, 7, 7, 12, 16, 7, 12]),
        ("Pyromancer", 8, [11, 12, 10, 8, 12, 9, 14, 14, 7]),
        ("Cleric", 7, [10, 14, 9, 7, 12, 8, 7, 16, 13]),
        ("Deprived", 1, [10, 10, 10, 10, 10, 10, 10, 10, 10]),
    ];

    static (string Name, int Sl, int[] Stats)[] Table(Game game) => game switch
    {
        Game.Dsr => Dsr,
        Game.Ds2 => Ds2,
        Game.Ds3 => Ds3,
        _ => throw new ArgumentOutOfRangeException(nameof(game)),
    };

    /// <summary>Class names of a game, in the order above.</summary>
    public static IReadOnlyList<string> ClassNames(Game game) => Table(game).Select(c => c.Name).ToArray();

    /// <summary>The unlevelled class row as a baseline. Case-insensitive name. Throws for an unknown class.</summary>
    public static NativeBaseline Baseline(Game game, string className)
    {
        foreach (var c in Table(game))
            if (string.Equals(c.Name, className, StringComparison.OrdinalIgnoreCase))
                return new NativeBaseline { Game = game, ClassName = c.Name, Stats = c.Stats.ToArray(), SoulLevel = c.Sl };
        throw new ArgumentException($"unknown {game} class '{className}'", nameof(className));
    }

    /// <summary>Deprived: the recommended class for a new shared character (DSR 11s / SL 6, DS2 6s / SL 1, DS3 10s / SL 1).</summary>
    public static NativeBaseline Deprived(Game game) => Baseline(game, "Deprived");

    /// <summary>Starting SL and attribute sum of a class, or null when the class is unknown.</summary>
    public static (int Sl, int Sum)? Start(Game game, string className)
    {
        foreach (var c in Table(game))
            if (string.Equals(c.Name, className, StringComparison.OrdinalIgnoreCase))
                return (c.Sl, c.Stats.Sum());
        return null;
    }
}

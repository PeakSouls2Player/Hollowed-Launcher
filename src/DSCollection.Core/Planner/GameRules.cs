using DSCollection.Core.Model;

namespace DSCollection.Core.Planner;

/// <summary>How fast the character rolls at a load ratio, per game.</summary>
public enum RollClass { Light, Medium, Heavy, Overloaded }

/// <summary>
/// The per-game rules the planner needs that are not in the gear params: equip load, roll thresholds, attunement slots,
/// level-up costs. Sources are in docs/research/stats-{dsr,ds2,ds3}.md; DS2 level costs come from the regulation.
/// </summary>
public static class GameRules
{
    /// <summary>Base equip load before ring multipliers. DS3: 40 + VIT. DSR: 40 + END. DS2: 38.5 + a banded VIT curve.</summary>
    public static double EquipLoad(Game game, NativeStats s) => game switch
    {
        Game.Ds3 => 40 + s["VIT"],
        Game.Dsr => 40 + s["END"],
        Game.Ds2 => Ds2Load(s["VIT"]),
        _ => 0,
    };

    // wiki.gg Vitality table: +1.5 per point to 29, +1 to 49, +0.5 to 69, +0.25 to 97, +0.5 for 98-99 (120.0 at 99).
    static double Ds2Load(int vit)
    {
        double load = 38.5;
        for (int v = 1; v <= Math.Min(vit, 99); v++)
            load += v <= 29 ? 1.5 : v <= 49 ? 1.0 : v <= 69 ? 0.5 : v <= 97 ? 0.25 : 0.5;
        return load;
    }

    /// <summary>
    /// Roll class from the load ratio. DS3: light to 30%, medium to 70%, heavy to 100%. DSR: light below 25%, medium to 50%,
    /// heavy to 100%. DS2: the speed of the roll comes from Agility; load only splits normal (to 70%) from slow (to 100%).
    /// </summary>
    public static RollClass Roll(Game game, double ratio)
    {
        if (ratio > 1.0) return RollClass.Overloaded;
        return game switch
        {
            Game.Ds3 => ratio <= 0.3 ? RollClass.Light : ratio <= 0.7 ? RollClass.Medium : RollClass.Heavy,
            Game.Dsr => ratio < 0.25 ? RollClass.Light : ratio <= 0.5 ? RollClass.Medium : RollClass.Heavy,
            _ => ratio <= 0.7 ? RollClass.Medium : RollClass.Heavy,
        };
    }

    /// <summary>DS2 Agility: investment = floor((3·ADP + ATN) / 4); returns the menu value and roll i-frames (frame-data sheet in stats-ds2.md).</summary>
    public static (int Agility, int RollFrames) Ds2Agility(int adp, int atn)
    {
        int inv = (3 * adp + atn) / 4;
        int agl = inv < 5 ? 85 : inv <= 30 ? 80 + inv : 110 + (inv - 30) / 7;
        int frames = inv switch
        {
            <= 1 => 6, <= 4 => 7, <= 7 => 8, <= 11 => 9, <= 15 => 10, <= 18 => 11, <= 24 => 12, <= 32 => 13, <= 52 => 14, <= 71 => 15, _ => 16,
        };
        return (Math.Min(agl, 120), frames);
    }

    /// <summary>Ring slots: DSR has two, DS2 and DS3 four.</summary>
    public static int RingSlots(Game game) => game == Game.Dsr ? 2 : 4;

    /// <summary>The catalyst kinds that cast a school. Hexes (DS2's dark school) take a staff or a chime/talisman.</summary>
    public static GearKind[] CatalystsFor(string school) => school switch
    {
        "sorcery" => [GearKind.Staff],
        "miracle" => [GearKind.Talisman],
        "pyromancy" => [GearKind.Flame],
        "hex" => [GearKind.Staff, GearKind.Talisman],
        _ => [],
    };

    /// <summary>Does this game count ring weight toward equip load? DS3 and DS2 do; DSR rings weigh nothing.</summary>
    public static bool RingsCount(Game game) => game != Game.Dsr;

    static readonly int[] Ds3Slots = [10, 14, 18, 24, 30, 40, 50, 60, 80, 99];
    static readonly int[] Ds2Slots = [10, 13, 16, 20, 25, 30, 40, 50, 60, 75];
    static readonly int[] DsrSlots = [10, 12, 14, 16, 19, 23, 28, 34, 41, 50];

    /// <summary>Attunement slots from ATN alone (rings and hats that add slots are not counted).</summary>
    public static int AttunementSlots(Game game, int atn) =>
        (game switch { Game.Ds3 => Ds3Slots, Game.Ds2 => Ds2Slots, _ => DsrSlots }).Count(t => atn >= t);

    // DS3 and DSR share the same level-up curve (Fextralife DS3 Level; wikidot DS1 soul level): levels 2-12 from a
    // table, then floor(0.02x^3 + 3.06x^2 + 105.6x - 895) to reach level x.
    static readonly int[] LowLevels = [0, 0, 673, 689, 706, 723, 740, 757, 775, 793, 811, 829, 847];

    /// <summary>Souls to go from soul level <paramref name="from"/> to <paramref name="to"/>; 0 when not higher; null when unknown.</summary>
    public static long? SoulsBetween(Game game, int from, int to, PlannerData? data = null)
    {
        long total = 0;
        for (int level = from; level < to; level++)
        {
            if (game == Game.Ds2)
            {
                if (data?.Ds2LevelCost(level) is not long c) return null;
                total += c;
            }
            else
            {
                int x = level + 1;
                total += x < LowLevels.Length ? LowLevels[x] : (long)Math.Floor(0.02 * x * x * x + 3.06 * x * x + 105.6 * x - 895);
            }
        }
        return total;
    }
}

/// <summary>A game's native stats by name (VGR, END, ...), from a <see cref="Stats.NativeBuild"/>.</summary>
public sealed class NativeStats
{
    readonly Dictionary<string, int> _v;
    public NativeStats(IEnumerable<KeyValuePair<string, int>> stats) => _v = stats.ToDictionary(k => k.Key, k => k.Value);
    public int this[string stat] => _v.GetValueOrDefault(stat);
    public bool Has(string stat) => _v.ContainsKey(stat);
    public IReadOnlyDictionary<string, int> All => _v;
}

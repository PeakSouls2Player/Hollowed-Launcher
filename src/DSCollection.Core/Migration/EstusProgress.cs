using DSCollection.Core.Model;

namespace DSCollection.Core.Migration;

// One Estus Flask for the shared character (spell standard, decision doc section 5): the launcher keeps two numbers,
// shards used (0-11) and bones used (0-10), at DS3's totals. Each game's flask is rebuilt from them; how much one sip
// heals stays each game's own. Pure logic, no save access: readers and writers call it.

/// <summary>A game's own flask, as that game counts it.</summary>
/// <param name="Charges">Uses per rest. DSR has no flask capacity: it is the kindle level written to every lit bonfire (5, 10, 15, 20).</param>
/// <param name="Level">The flask's +N (DS3 +0..+10, DS2 +0..+5 Sublime Bone Dust, DSR +0..+7 Fire Keeper Souls).</param>
public readonly record struct GameFlask(int Charges, int Level);

/// <summary>Estus Shards and Undead Bone Shards used by the one character, counted in any game.</summary>
public sealed record EstusProgress(int Shards, int Bones)
{
    public const int MaxShards = 11, MaxBones = 10;
    /// <summary>DS2 Estus charges with every Estus Flask Shard used (1 to start + 12 shards). Inferred from the wikis,
    /// not read from DS2 yet.</summary>
    public const int Ds2MaxCharges = 13;
    public const int Ds2MaxLevel = 5, DsrMaxLevel = 7;

    public static readonly EstusProgress None = new(0, 0);

    /// <summary>Clamped to the DS3 totals: shards or bones beyond them stay in the inventory as items.</summary>
    public EstusProgress Clamped() => new(Math.Clamp(Shards, 0, MaxShards), Math.Clamp(Bones, 0, MaxBones));

    /// <summary>Carry-over keeps the highest progress seen in any linked game (it never goes down).</summary>
    public EstusProgress Max(EstusProgress other) => new(Math.Max(Shards, other.Shards), Math.Max(Bones, other.Bones));

    /// <summary>The flask this progress gives in <paramref name="game"/>.</summary>
    public GameFlask For(Game game)
    {
        var p = Clamped();
        return game switch
        {
            // Ashen Estus is removed: its starting charge is folded in, so the start is 3 + 1.
            Game.Ds3 => new(4 + p.Shards, p.Bones),
            Game.Ds2 => new(1 + Round(p.Shards * (Ds2MaxCharges - 1) / (double)MaxShards), Round(p.Bones / 2.0)),
            Game.Dsr => new(DsrKindle(p.Shards), Round(p.Bones * 0.7)),
            _ => throw new ArgumentOutOfRangeException(nameof(game)),
        };
    }

    /// <summary>DSR kindle level on every lit bonfire: 5 (0-2 shards), 10 (3-6), 15 (7-9), 20 (10-11).</summary>
    public static int DsrKindle(int shards) => shards switch { <= 2 => 5, <= 6 => 10, <= 9 => 15, _ => 20 };

    /// <summary>The smallest progress that gives at least <paramref name="flask"/> in <paramref name="game"/> (carry-over of a
    /// character made before the launcher). A part that is unknown is passed as -1 and reads as 0.</summary>
    public static EstusProgress From(Game game, GameFlask flask)
    {
        int shards = 0, bones = 0;
        while (shards < MaxShards && new EstusProgress(shards, 0).For(game).Charges < flask.Charges) shards++;
        while (bones < MaxBones && new EstusProgress(0, bones).For(game).Level < flask.Level) bones++;
        return new(shards, bones);
    }

    /// <summary>The +N of a flask goods id, or null for an id that is not that game's Estus Flask. DSR 200-215 and DS3
    /// 150-171 hold two ids per level (filled and drained); DS2 60155000 + 10 x level. Ashen Estus (DS3 190-211) is not
    /// the shared flask and gives null.</summary>
    public static int? FlaskLevel(Game game, int goodsId) => game switch
    {
        Game.Dsr when goodsId is >= 200 and <= 215 => (goodsId - 200) / 2,
        Game.Ds3 when goodsId is >= 150 and <= 171 => (goodsId - 150) / 2,
        Game.Ds2 when goodsId is >= 60_155_000 and <= 60_155_000 + 10 * Ds2MaxLevel && goodsId % 10 == 0 => (goodsId - 60_155_000) / 10,
        _ => null,
    };

    static int Round(double v) => (int)Math.Round(v, MidpointRounding.AwayFromZero);
}

using System.Globalization;
using DSCollection.Core.Model;

namespace DSCollection.Launcher.Model.Pvp;

/// <summary>
/// One boss a player can fight as in Boss Mode (arena only, never in a playthrough or normal multiplayer).
/// Each boss is fought inside its own game, so the game is the mode: DS3 bosses in DS3, DS1 bosses in DSR, DS2 in DS2.
/// Every boss has <see cref="BossRoster.ArenaHp"/>; <see cref="DamageScale"/> evens out damage per second of commitment
/// (tools/ArenaSheet). <see cref="BossId"/> is the boss's id in data/bosses/&lt;game&gt;.tsv (model, wiki page).
/// </summary>
public sealed record BossFighter(
    Game Game, string BossId, string Name, int NpcId, string Chr, string Role,
    float DamageScale, int Poise, int TurnSpeed, int Attacks, int VanillaHp, string Blurb)
{
    /// <summary>The loadout id the lobby and server carry: "ds3:iudex-gundyr".</summary>
    public string Id => $"{BossRoster.GameKey(Game)}:{BossId}";

    /// <summary>0..1 bars for the picker, against the toughest, fastest and widest-moveset boss on the roster.</summary>
    public float PoiseBar => Math.Clamp(Poise / 350f, 0, 1);
    public float SpeedBar => Math.Clamp(TurnSpeed / 120f, 0, 1);
    public float MovesBar => Math.Clamp(Attacks / 63f, 0, 1);
}

public static class BossRoster
{
    /// <summary>Every boss's health in the arena, whatever it has in its own fight.</summary>
    public const int ArenaHp = 2000;

    /// <summary>The games Boss Mode runs in, in picker order. A game shows only once it has a roster row.</summary>
    public static readonly Game[] Games = [Game.Ds3, Game.Dsr, Game.Ds2];

    static IReadOnlyList<BossFighter>? _all;

    /// <summary>Every boss in data/pvp/boss-roster.tsv (empty when the file is missing).</summary>
    public static IReadOnlyList<BossFighter> All => _all ??= Load(DataFiles.FindUp(Path.Combine("data", "pvp", "boss-roster.tsv")));

    public static IEnumerable<BossFighter> Of(Game game) => All.Where(b => b.Game == game);

    /// <summary>The games that have bosses yet.</summary>
    public static IEnumerable<Game> PlayableGames => Games.Where(g => All.Any(b => b.Game == g));

    /// <summary>The boss for a loadout id ("ds3:iudex-gundyr"), or null.</summary>
    public static BossFighter? ById(string? id) => id is null ? null : All.FirstOrDefault(b => b.Id == id);

    public static string GameKey(Game game) => game switch { Game.Dsr => "dsr", Game.Ds2 => "ds2", _ => "ds3" };

    public static string GameTitle(Game game) => game switch
    {
        Game.Dsr => "Dark Souls Remastered",
        Game.Ds2 => "Dark Souls II",
        _ => "Dark Souls III",
    };

    static Game? ParseGame(string s) => s switch { "dsr" => Game.Dsr, "ds2" => Game.Ds2, "ds3" => Game.Ds3, _ => null };

    /// <summary>Reads the roster. Lines starting with # and the header are skipped, as are rows with a bad game or number.</summary>
    public static IReadOnlyList<BossFighter> Load(string? path)
    {
        if (path is null || !File.Exists(path)) return [];
        var list = new List<BossFighter>();
        var inv = CultureInfo.InvariantCulture;
        foreach (var line in File.ReadLines(path))
        {
            if (line.Length == 0 || line[0] == '#' || line.StartsWith("game\t", StringComparison.Ordinal)) continue;
            var f = line.Split('\t');
            if (f.Length < 12 || ParseGame(f[0]) is not { } game) continue;
            if (!int.TryParse(f[3], inv, out int npc) || !float.TryParse(f[6], NumberStyles.Float, inv, out float scale)
                || !int.TryParse(f[7], inv, out int poise) || !int.TryParse(f[8], inv, out int turn)
                || !int.TryParse(f[9], inv, out int attacks) || !int.TryParse(f[10], inv, out int hp)) continue;
            list.Add(new BossFighter(game, f[1], f[2], npc, f[4], f[5], scale, poise, turn, attacks, hp, f[11]));
        }
        return list;
    }
}

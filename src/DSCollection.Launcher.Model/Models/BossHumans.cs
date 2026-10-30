using DSCollection.Core.Model;

namespace DSCollection.Launcher.Model.Models;

/// <summary>
/// One armoured human of a boss fight, in the gear the game gives them: DS3 EquipParamProtector / EquipParamWeapon
/// rows, or DS2 part model numbers (hd_XXXX_m, wp_XXXX_m). Empty slots are bare or empty-handed. DS2 figures may be
/// <paramref name="Female"/> (the _f parts and body) and name their own <paramref name="Face"/> (fc_XXXX).
/// </summary>
public sealed record HumanFigure(string Name, int? Head, int? Chest, int? Hands, int? Legs, int? Right, int? Left, bool Female = false, int? Face = null)
{
    /// <summary>A DS3 or DSR NPC's own look (face and hair parts, colours, sex), from their game's face params.</summary>
    public Appearance? Look { get; init; }
}

/// <summary>
/// data/bosses/humans.tsv: the bosses that are armoured humans rather than creatures (Halflight, the Prowling Magus,
/// the Graverobber trio), each figure on its own row: game, boss_id, name, head, chest, hands, legs, right, left
/// ("-" for none). The Bosses page draws them as players in that gear instead of a stand-in.
/// </summary>
public sealed class BossHumans
{
    readonly Dictionary<(Game, string), List<HumanFigure>> _figures = new();

    public BossHumans(string? tablePath)
    {
        if (tablePath == null || !File.Exists(tablePath)) return;
        foreach (var line in File.ReadLines(tablePath).Skip(1))
        {
            var f = line.Split('\t');
            if (f.Length < 9 || f[0].StartsWith('#')) continue;
            Game? game = f[0] switch { "dsr" => Game.Dsr, "ds2" => Game.Ds2, "ds3" => Game.Ds3, _ => null };
            if (game == null) continue;
            static int? Id(string s) => int.TryParse(s.Trim(), out int v) ? v : null;
            var key = (game.Value, f[1].Trim());
            if (!_figures.TryGetValue(key, out var list)) _figures[key] = list = [];
            list.Add(new HumanFigure(f[2].Trim(), Id(f[3]), Id(f[4]), Id(f[5]), Id(f[6]), Id(f[7]), Id(f[8])));
        }
    }

    /// <summary>The fight's armoured humans, or none.</summary>
    public IReadOnlyList<HumanFigure> Of(Game game, string bossId) => _figures.TryGetValue((game, bossId), out var l) ? l : [];
}

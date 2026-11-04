namespace DSCollection.Launcher.Model.Pvp;

/// <summary>
/// The phantom aura a team shows in the arena: Dark Souls' own phantom colours, so a team reads the way summons and
/// invaders always have. Rgb is the launcher's swatch for the aura (DS3 PhantomParam tints, eyeballed from the games).
/// </summary>
public enum PhantomAura { White, Gold, Red, Blue, Purple }

public static class PhantomAuras
{
    /// <summary>Team colours in the order teams are given them: blue first (Darkmoon), then red (invader), gold (Sunlight), purple (Mad Spirit).</summary>
    public static readonly PhantomAura[] TeamOrder = [PhantomAura.Blue, PhantomAura.Red, PhantomAura.Gold, PhantomAura.Purple];

    public static string Name(PhantomAura aura) => aura switch
    {
        PhantomAura.White => "White phantom",
        PhantomAura.Gold => "Sunlight gold",
        PhantomAura.Red => "Dark spirit red",
        PhantomAura.Blue => "Darkmoon blue",
        PhantomAura.Purple => "Mad spirit purple",
        _ => aura.ToString(),
    };

    public static string TeamName(PhantomAura aura) => aura switch
    {
        PhantomAura.White => "White",
        PhantomAura.Gold => "Gold",
        PhantomAura.Red => "Red",
        PhantomAura.Blue => "Blue",
        PhantomAura.Purple => "Purple",
        _ => aura.ToString(),
    };

    /// <summary>The swatch as 0..1 RGB.</summary>
    public static (float R, float G, float B) Rgb(PhantomAura aura) => aura switch
    {
        PhantomAura.White => (0.86f, 0.88f, 0.92f),
        PhantomAura.Gold => (0.96f, 0.72f, 0.30f),
        PhantomAura.Red => (0.88f, 0.26f, 0.20f),
        PhantomAura.Blue => (0.38f, 0.56f, 0.98f),
        PhantomAura.Purple => (0.70f, 0.42f, 0.92f),
        _ => (1, 1, 1),
    };
}

/// <summary>
/// One way to play a match: a duel, teams of equal size, or a free-for-all. <see cref="TeamSizes"/> holds one entry per
/// team; a free-for-all has every player on a team of one (and everyone sees everyone else as a red phantom).
/// </summary>
/// <param name="Bosses">Boss Mode: every player fights as a boss (data/pvp/boss-roster.tsv) inside that boss's own game.</param>
public sealed record MatchMode(string Id, string Name, string Blurb, int[] TeamSizes, bool FreeForAll = false, bool Bosses = false)
{
    /// <summary>DS3 keeps at most six players in one world (host, three summons, two invaders).</summary>
    public const int EngineLimit = 6;

    public int Players => TeamSizes.Sum();
    public int Teams => TeamSizes.Length;

    /// <summary>More players than DS3 holds in one world: shown in the lobby, playable once the session-size patch lands.</summary>
    public bool NeedsEnginePatch => Players > EngineLimit;

    /// <summary>"2v2v2" style label; "Free-for-all · 6" for a free-for-all.</summary>
    public string Short => FreeForAll ? $"FFA · {Players}" : string.Join("v", TeamSizes);

    /// <summary>The aura of team <paramref name="team"/> as seen by a player on <paramref name="viewerTeam"/>.</summary>
    public PhantomAura AuraOf(int team, int viewerTeam = -1) =>
        FreeForAll ? (team == viewerTeam ? PhantomAura.White : PhantomAura.Red) : PhantomAuras.TeamOrder[team % PhantomAuras.TeamOrder.Length];
}

public static class MatchModes
{
    public static readonly MatchMode Duel = new("duel", "Duel", "One on one. The classic.", [1, 1]);

    public static readonly IReadOnlyList<MatchMode> All =
    [
        Duel,
        new("2v2", "Team Duel", "Two teams of two.", [2, 2]),
        new("3v3", "Skirmish", "Two teams of three.", [3, 3]),
        new("4v4", "Battle", "Two teams of four.", [4, 4]),
        new("2v2v2", "Three Ways", "Three teams of two.", [2, 2, 2]),
        new("3v3v3", "Three Armies", "Three teams of three.", [3, 3, 3]),
        new("2v2v2v2", "Four Banners", "Four teams of two.", [2, 2, 2, 2]),
        Ffa(4), Ffa(5), Ffa(6), Ffa(7), Ffa(8),
        new("boss-duel", "Boss Duel", "Boss against boss, one on one. Every boss evened out.", [1, 1], Bosses: true),
        new("boss-2v2", "Boss Brawl", "Two bosses a side.", [2, 2], Bosses: true),
    ];

    static MatchMode Ffa(int n) => new($"ffa{n}", "Free-for-all", $"{n} players, every one for themselves.", Enumerable.Repeat(1, n).ToArray(), FreeForAll: true);

    public static MatchMode ById(string? id) => All.FirstOrDefault(m => m.Id == id) ?? Duel;

    /// <summary>The Quick Match playlists: what random matchmaking queues for.</summary>
    public static readonly IReadOnlyList<Playlist> Playlists =
    [
        new("duels", "Duels", "1v1 in the Undead Match arenas.", ["duel"]),
        new("teams", "Team Fights", "2v2 and 3v3, teams in phantom colours.", ["2v2", "3v3"]),
        new("multi", "Multi-team", "2v2v2: three teams, one arena.", ["2v2v2"]),
        new("ffa", "Free-for-all", "Up to six, last one standing.", ["ffa4", "ffa5", "ffa6"]),
        new("bosses", "Boss Mode", "Fight as a boss from its own game, evened out.", ["boss-duel", "boss-2v2"]),
    ];
}

/// <summary>A Quick Match queue: the modes it may put you in.</summary>
public sealed record Playlist(string Id, string Name, string Blurb, string[] ModeIds)
{
    public IEnumerable<MatchMode> Modes => ModeIds.Select(MatchModes.ById);

    /// <summary>The modes in a few characters: "2v2 · 3v3", "FFA 4-6".</summary>
    public string Short => Modes.All(m => m.FreeForAll)
        ? $"FFA {Modes.Min(m => m.Players)}-{Modes.Max(m => m.Players)}"
        : string.Join(" · ", Modes.Select(m => m.Short));

    /// <summary>The arenas this playlist rotates through: those that suit its largest match.</summary>
    public IEnumerable<Arena> Arenas => ArenaCatalog.All.Where(a => a.Suits(Modes.First()) && a.SuggestedMax >= Modes.Max(m => m.Players));
}

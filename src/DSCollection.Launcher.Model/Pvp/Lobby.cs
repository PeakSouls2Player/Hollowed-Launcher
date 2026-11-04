namespace DSCollection.Launcher.Model.Pvp;

/// <summary>Which loadouts a lobby allows.</summary>
public enum LoadoutRule { Any, OwnOnly, PresetsOnly }

/// <summary>Who hears a player's voice.</summary>
public enum VoiceChannel { Off, Team, All }

/// <summary>
/// The custom-game rules a host sets, like a custom match lobby: mode, arena (or random per round), rounds, lives,
/// round time, estus, loadouts and the level bracket. Immutable; edits make a new copy (<c>with</c>).
/// Lives: a player who loses their last life becomes a see-through spectator ghost until the round ends.
/// </summary>
public sealed record LobbySettings
{
    public string ModeId { get; init; } = MatchModes.Duel.Id;
    public string ArenaId { get; init; } = ArenaCatalog.Random;
    /// <summary>Rounds to win the match (best of 2n-1): 1, 2 or 3.</summary>
    public int RoundsToWin { get; init; } = 2;
    /// <summary>Lives per player per round; 0 = unlimited (respawn until time runs out, most kills wins).</summary>
    public int Lives { get; init; } = 1;
    /// <summary>Round length in seconds; 0 = no limit.</summary>
    public int RoundSeconds { get; init; } = 180;
    /// <summary>Estus flasks per round (shared between the Estus and Ashen Estus slots).</summary>
    public int Estus { get; init; } = 3;
    public LoadoutRule Loadouts { get; init; } = LoadoutRule.Any;
    /// <summary>Only players within this many difficulty tiers of the host (0 = off). Tiers are the shared area tiers 1-10.</summary>
    public int TierBracket { get; init; }
    public bool FriendlyFire { get; init; }
    /// <summary>Private lobbies are joined only by code; public ones show in the browser and take Quick Match fills.</summary>
    public bool Private { get; init; } = true;
    public VoiceChannel Voice { get; init; } = VoiceChannel.All;

    public MatchMode Mode => MatchModes.ById(ModeId);
    public Arena? Arena => ArenaCatalog.ById(ArenaId);

    public static readonly int[] RoundChoices = [1, 2, 3];
    public static readonly int[] LivesChoices = [1, 2, 3, 5, 0];
    public static readonly int[] TimeChoices = [120, 180, 300, 600, 0];
    public static readonly int[] EstusChoices = [0, 1, 3, 5];
    public static readonly int[] BracketChoices = [0, 1, 2, 3];

    public static string RoundsText(int toWin) => toWin == 1 ? "Single round" : $"Best of {toWin * 2 - 1}";
    public static string LivesText(int lives) => lives == 0 ? "Unlimited" : lives == 1 ? "1 life" : $"{lives} lives";
    public static string TimeText(int s) => s == 0 ? "No limit" : $"{s / 60}:{s % 60:00}";
    public static string EstusText(int n) => n == 0 ? "No estus" : $"{n} estus";
    public static string BracketText(int n) => n == 0 ? "Any tier" : $"Tier ±{n}";
    public static string LoadoutText(LoadoutRule r) => r switch
    {
        LoadoutRule.OwnOnly => "Own characters only",
        LoadoutRule.PresetsOnly => "Preset classes only",
        _ => "Own or preset",
    };
    public static string VoiceText(VoiceChannel v) => v switch { VoiceChannel.Off => "Voice off", VoiceChannel.Team => "Team voice", _ => "Everyone" };

    /// <summary>Whether <paramref name="loadout"/> is allowed here.</summary>
    public bool Allows(Loadout loadout) => Mode.Bosses ? BossRoster.ById(loadout.BossId) != null : !loadout.IsBoss && Loadouts switch
    {
        LoadoutRule.OwnOnly => loadout.IsOwn,
        LoadoutRule.PresetsOnly => !loadout.IsOwn,
        _ => true,
    };
}

/// <summary>One player in a lobby. <see cref="Team"/> is -1 while unassigned (free-for-all puts each on their own).</summary>
public sealed record LobbyPlayer(string Id, string Name, int Team, Loadout Loadout, bool Ready, bool Host, int Tier, int Level, int PingMs)
{
    public bool Talking { get; init; }
    public bool Muted { get; init; }
    /// <summary>What the lobby stage draws for this player (their gear rows and face); null until their client sends it.</summary>
    public PlayerLook? Look { get; init; }
}

public enum LobbyPhase { Gathering, Countdown, Loading, InMatch, Results }

/// <summary>A lobby as the server (or the offline preview) last told it: code, rules, the players, and the phase.</summary>
public sealed record Lobby(string Code, LobbySettings Settings, IReadOnlyList<LobbyPlayer> Players, LobbyPhase Phase, string LocalId)
{
    /// <summary>Seconds left on the start countdown (Countdown phase).</summary>
    public int Countdown { get; init; }

    public LobbyPlayer? Local => Players.FirstOrDefault(p => p.Id == LocalId);
    public bool IsHost => Local?.Host == true;
    public int Capacity => Settings.Mode.Players;
    public bool Full => Players.Count >= Capacity;

    public IEnumerable<LobbyPlayer> OnTeam(int team) => Players.Where(p => p.Team == team);

    /// <summary>Why the host cannot start yet, or null when everyone is ready, the teams are full and the engine can hold them.</summary>
    public string? StartBlocker()
    {
        var mode = Settings.Mode;
        if (mode.NeedsEnginePatch) return $"{mode.Short} needs more than {MatchMode.EngineLimit} players in one world. Coming with the session-size patch.";
        if (Players.Count < 2) return "Waiting for players.";
        if (!mode.FreeForAll)
            for (int t = 0; t < mode.Teams; t++)
                if (OnTeam(t).Count() != mode.TeamSizes[t]) return "Teams are not full yet.";
        if (mode.FreeForAll && Players.Count < Capacity) return $"Waiting for players ({Players.Count}/{Capacity}).";
        if (Players.FirstOrDefault(p => !Settings.Allows(p.Loadout)) is { } bad) return $"{bad.Name}'s loadout is not allowed in this lobby.";
        if (Settings.Arena is { } chosen && !chosen.Suits(mode))
            return chosen.ForBosses ? "Boss arenas are for Boss Mode only." : "Boss Mode plays in the boss arenas.";
        if (mode.Bosses && Players.Select(p => BossRoster.ById(p.Loadout.BossId)?.Game).Distinct().Count() > 1)
            return "Every boss must come from the same game.";
        if (Players.FirstOrDefault(p => !p.Ready && !p.Host) is { } waiting) return $"Waiting for {waiting.Name} to ready up.";
        return null;
    }

    /// <summary>The first team with a free seat, for a player who joins (free-for-all: the next free number).</summary>
    public int OpenTeam()
    {
        var mode = Settings.Mode;
        for (int t = 0; t < mode.Teams; t++)
            if (OnTeam(t).Count() < mode.TeamSizes[t]) return t;
        return -1;
    }

    /// <summary>The players re-seated for a new mode: kept on their team where it still has room, the rest filled into open seats in order.</summary>
    public static IReadOnlyList<LobbyPlayer> Reseat(IReadOnlyList<LobbyPlayer> players, MatchMode mode)
    {
        var counts = new int[mode.Teams];
        var seated = new List<LobbyPlayer>();
        var later = new List<LobbyPlayer>();
        foreach (var p in players)
            if (!mode.FreeForAll && p.Team >= 0 && p.Team < mode.Teams && counts[p.Team] < mode.TeamSizes[p.Team]) { counts[p.Team]++; seated.Add(p); }
            else later.Add(p);
        foreach (var p in later)
        {
            int t = Array.FindIndex(counts, c => c == 0) is var empty && mode.FreeForAll ? empty : -1;
            if (!mode.FreeForAll)
                for (int i = 0; i < mode.Teams; i++)
                    if (counts[i] < mode.TeamSizes[i]) { t = i; break; }
            if (t >= 0) counts[t]++;
            seated.Add(p with { Team = t, Ready = p.Host });
        }
        return players.Select(p => seated.First(s => s.Id == p.Id)).ToList();
    }
}

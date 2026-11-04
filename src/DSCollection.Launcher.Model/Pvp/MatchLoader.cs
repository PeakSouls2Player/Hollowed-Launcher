namespace DSCollection.Launcher.Model.Pvp;

/// <summary>Everything one player needs to load into a started match.</summary>
public sealed record MatchPlan(
    string MatchId, Arena Arena, ArenaSpawn Spawn, string HostSteamId, bool IsHost, int Team, Loadout Loadout, LobbySettings Rules)
{
    /// <summary>The plan for the local player of a match the server started, or null when the arena is unknown here.</summary>
    public static MatchPlan? For(Core.Online.PvpMatchStart start, string localId)
    {
        if (ArenaCatalog.ById(start.Arena) is not { } arena) return null;
        var seat = start.Lobby.Seats.FirstOrDefault(s => s.SteamId == localId);
        if (seat is null) return null;
        return new MatchPlan(start.MatchId, arena, arena.SpawnFor(Math.Max(0, seat.Team)), start.HostSteamId, start.HostSteamId == localId,
            seat.Team, new Loadout(seat.Loadout.PresetId, seat.Loadout.BossId), PvpWire.FromWire(start.Lobby.Rules));
    }
}

/// <summary>
/// Prepares the character a player fights as. The match loader calls the one whose <see cref="Handles"/> matches the
/// loadout during <see cref="MatchLoadStep.Character"/>: own characters play a copy of the shared save (never the live
/// one), presets a temporary arena character, and Boss Mode its boss (BossRoster's own implementation).
/// </summary>
public interface IMatchCharacter
{
    bool Handles(Loadout loadout);
    Task PrepareAsync(MatchPlan plan, CancellationToken ct);
}

/// <summary>
/// Takes a started match from "found" to standing in the arena, step by step (<see cref="MatchLoadSteps.Order"/>):
/// mount the arena, prepare the character, start DS3, join the host's world, warp to the team's spawn.
/// </summary>
public interface IMatchLoader
{
    Task RunAsync(MatchPlan plan, IProgress<MatchLoadStep> progress, CancellationToken ct);
}

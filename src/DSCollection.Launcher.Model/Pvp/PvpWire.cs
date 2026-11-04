using DSCollection.Core.Online;
using DSCollection.Launcher.Model.Models;

namespace DSCollection.Launcher.Model.Pvp;

/// <summary>Converts the launcher's PvP model to the server's wire types and back.</summary>
public static class PvpWire
{
    public static PvpRules ToWire(LobbySettings s) => new(s.ModeId, s.ArenaId, s.RoundsToWin, s.Lives, s.RoundSeconds, s.Estus,
        s.Loadouts.ToString(), s.TierBracket, s.FriendlyFire, s.Private, s.Voice.ToString());

    public static LobbySettings FromWire(PvpRules r) => new()
    {
        ModeId = r.Mode,
        ArenaId = r.Arena,
        RoundsToWin = r.RoundsToWin,
        Lives = r.Lives,
        RoundSeconds = r.RoundSeconds,
        Estus = r.Estus,
        Loadouts = Enum.TryParse<LoadoutRule>(r.Loadouts, out var l) ? l : LoadoutRule.Any,
        TierBracket = r.TierBracket,
        FriendlyFire = r.FriendlyFire,
        Private = r.Private,
        Voice = Enum.TryParse<VoiceChannel>(r.Voice, out var v) ? v : VoiceChannel.All,
    };

    public static PvpLook? ToWire(PlayerLook? l) => l is null ? null
        : new PvpLook(l.Head, l.Chest, l.Hands, l.Legs, l.Right, l.Left, l.Female, l.Face is { } f ? ToWire(f) : null);

    public static PlayerLook? FromWire(PvpLook? l) => l is null ? null
        : new PlayerLook(l.Head, l.Chest, l.Hands, l.Legs, l.Right, l.Left, l.Female) { Face = l.Face is { } f ? FromWire(f) : null };

    static PvpFace ToWire(Appearance a) => new(a.Face, a.Hair, a.EyeL, a.EyeR, a.Brow, a.Beard,
        [Pack(a.Skin), Pack(a.HairColor), Pack(a.EyeLColor), Pack(a.EyeRColor), Pack(a.BrowColor), Pack(a.BeardColor)], a.Female);

    static Appearance? FromWire(PvpFace f)
    {
        if (f.Colors is not { Length: 6 } c) return null;
        return new Appearance(f.Face, f.Hair, f.EyeL, f.EyeR, f.Brow, f.Beard,
            Unpack(c[0]), Unpack(c[1]), Unpack(c[2]), Unpack(c[3]), Unpack(c[4]), Unpack(c[5])) { Female = f.Female };
    }

    static int Pack(Rgb c) => c.R << 16 | c.G << 8 | c.B;
    static Rgb Unpack(int v) => new((byte)(v >> 16), (byte)(v >> 8), (byte)v);

    public static PvpLoadout ToWire(Loadout loadout, int tier, int level, PlayerLook? look) =>
        new(loadout.PresetId, tier, level, ToWire(look), loadout.BossId);

    public static LobbyPhase FromWire(PvpPhase p) => p switch
    {
        PvpPhase.Countdown => LobbyPhase.Countdown,
        PvpPhase.Started => LobbyPhase.Loading,
        _ => LobbyPhase.Gathering,
    };

    /// <summary>The server's lobby as the page draws it; talking and muted come from this client's own voice state.</summary>
    public static Lobby FromWire(PvpLobbyState s, string localId, Func<string, bool>? talking = null, Func<string, bool>? muted = null) =>
        new(s.Code, FromWire(s.Rules),
            s.Seats.Select(seat => new LobbyPlayer(seat.SteamId, seat.Name, seat.Team, new Loadout(seat.Loadout.PresetId, seat.Loadout.BossId),
                seat.Ready, seat.Host, seat.Loadout.Tier, seat.Loadout.Level, seat.PingMs)
            {
                Look = FromWire(seat.Loadout.Look),
                Talking = talking?.Invoke(seat.SteamId) == true,
                Muted = muted?.Invoke(seat.SteamId) == true,
            }).ToList(),
            FromWire(s.Phase), localId)
        { Countdown = s.Countdown };
}

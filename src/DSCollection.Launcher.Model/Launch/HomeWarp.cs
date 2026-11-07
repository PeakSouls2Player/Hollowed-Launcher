using DSCollection.Core.Model;
using DSCollection.Launcher.Model.Launch.Classic;

namespace DSCollection.Launcher.Model.Launch;

/// <summary>
/// The bonfire a plain Travel (Home, Continue, the map) warps to when no bonfire was picked. DSR loads at the save's
/// stored position, which is not always the last bonfire (real run 2026-11-06: Firelink m10_02 by the arch, last
/// bonfire Undead Parish), so its boot warps to the last bonfire; the DLL still checks it is lit. DS3 and DS2 already
/// load at their last bonfire. Classic plays the games' own characters and never warps.
/// </summary>
public static class HomeWarp
{
    /// <summary>The DSR save id (entity id + 1000) the boot warps to, or null for no warp.</summary>
    public static int? For(Game game, PlayMode playMode, int? lastBonfire) =>
        game == Game.Dsr && playMode != PlayMode.Classic && lastBonfire is int id ? id : null;
}

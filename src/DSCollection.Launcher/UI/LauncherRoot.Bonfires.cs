using DSCollection.Core.Difficulty;
using DSCollection.Core.Launch;
using DSCollection.Core.Model;
using DSCollection.Launcher.Model.Launch.Classic;
using DSCollection.Launcher.UI.Shell;
using Godot;

namespace DSCollection.Launcher.UI;

/// <summary>
/// Travel by bonfire: the Bonfires page asks for a world and one of its kindled bonfires; the trip is a plain Travel
/// whose boot warps to that bonfire (<see cref="BonfireBoot"/>; the DLL checks it is lit and otherwise leaves the
/// character where the save rested). Collection play only: Classic plays the games' own characters.
/// </summary>
public partial class LauncherRoot
{
    BonfiresPage _bonfires = null!;
    (Game Game, BonfireTier Bonfire)? _warp;

    void WireBonfires(BonfiresPage page)
    {
        _bonfires = page;
        page.TravelRequested += (game, bonfire) =>
        {
            _warp = bonfire != null && _settings.PlayMode != PlayMode.Classic ? (game, bonfire) : null;
            RequestTravel(game);
        };
        // Any other Travel (Home, Continue, the map) goes to the bonfire the save rested at.
        _home.TravelRequested += _ => _warp = null;
        _map.TravelRequested += _ => _warp = null;
    }

    /// <summary>The boot settings with the bonfire picked on the Bonfires page, once: the next boot of that game warps there.</summary>
    AutoBootSettings WithBonfireWarp(Game game, AutoBootSettings settings)
    {
        if (_warp is not { } warp) return settings;
        _warp = null;
        if (warp.Game != game || _settings.PlayMode == PlayMode.Classic) return settings;
        try
        {
            return game switch
            {
                Game.Ds3 when warp.Bonfire.LitFlag is int flag => BonfireBoot.Ds3(settings, (uint)flag),
                Game.Ds2 => BonfireBoot.Ds2(settings, warp.Bonfire.Id),
                Game.Dsr => BonfireBoot.Dsr(settings, warp.Bonfire.Id),
                _ => settings,
            };
        }
        catch (ArgumentOutOfRangeException ex)
        {
            GD.PushWarning($"Bonfire travel: {ex.Message} Booting to the last bonfire instead.");
            return settings;
        }
    }

    /// <summary>The loading screen's destination while a bonfire trip is pending: the bonfire's name and warp picture.</summary>
    (string? Name, Texture2D? Picture)? WarpPlace(Game game) =>
        _warp is { } warp && warp.Game == game && _settings.PlayMode != PlayMode.Classic
            ? (warp.Bonfire.Name, BonfiresPage.PictureOfBonfire(_settings, game, warp.Bonfire.Id))
            : null;
}

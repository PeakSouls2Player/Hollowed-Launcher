using DSCollection.Core.Model;
using DSCollection.Launcher.Model.Journey;
using DSCollection.Launcher.Model.Launch.Classic;
using DSCollection.Launcher.UI.Shell;
using Godot;

namespace DSCollection.Launcher.UI;

/// <summary>
/// Home's "Continue where you left off": the world the journey journal saw played last (<see cref="ContinuePoint"/>),
/// with the bonfire its save rested at when the bonfire tables name it. Pressing it is a plain Travel there, so the game
/// loads the save where the character quit, under the same curtain and play mode as any Travel.
/// </summary>
public partial class LauncherRoot
{
    void WireContinue()
    {
        _home.ContinueFor = OfferContinue;
        PlayModeChanged += _ => _home.RefreshContinue();
        _home.ContinueRequested += RequestTravel;
        _roster.Changed += _home.RefreshContinue;
        _journey.Changed += () => PerfProbe.Deferred("LauncherRoot.Continue:22", _home.RefreshContinue).CallDeferred();
        // DS3's bonfire names come with the warp-menu table, read in the background.
        _ = BonfiresPage.Images(_settings).ContinueWith(_ => PerfProbe.Deferred("LauncherRoot.Continue:24", _home.RefreshContinue).CallDeferred());
    }

    ContinueOffer? OfferContinue()
    {
        var point = ContinuePoint.Latest(_journey.Journal);
        // DSC_PREVIEW_CONTINUE=ds3|ds2|dsr offers that world as if played an hour ago (for screenshots).
        if (DevHooks.Enabled && System.Environment.GetEnvironmentVariable("DSC_PREVIEW_CONTINUE") is { Length: > 0 } preview)
            point = new ContinuePoint(preview.ToLowerInvariant() switch { "ds2" => Game.Ds2, "dsr" or "ds1" => Game.Dsr, _ => Game.Ds3 }, DateTimeOffset.Now.AddHours(-1));
        if (point == null) return null;
        // Classic plays the game's own characters: the Collection save's bonfire says nothing about where they are.
        if (_settings.PlayMode == PlayMode.Classic) return new ContinueOffer(point.Game, null, ContinuePoint.Ago(point.At, DateTimeOffset.Now));
        // DS3: the bonfire's name and its warp-menu picture; DS2 and DSR: the name from the bonfire list, for the character
        // the Continue boots (the shared one, as the Travel's warp and loading screen), not the roster's first slot.
        var (place, picture) = point.Game == Game.Ds3 ? TravelPlace(Game.Ds3)
            : (ContinuePoint.BonfireName(point.Game, SharedLastBonfire(point.Game), JourneyAtlas.Default), null);
        // DSC_PREVIEW_CONTINUE_PLACE=<name> shows that bonfire name on the card (screenshots of the long names).
        if (DevHooks.Enabled && System.Environment.GetEnvironmentVariable("DSC_PREVIEW_CONTINUE_PLACE") is { Length: > 0 } forced)
            place = forced;
        return new ContinueOffer(point.Game, place, ContinuePoint.Ago(point.At, DateTimeOffset.Now), picture);
    }
}

using DSCollection.Core.Model;
using DSCollection.Launcher.Model.Journey;
using DSCollection.Launcher.Model.Launch.Classic;
using DSCollection.Launcher.Model.OneCharacter;
using DSCollection.Launcher.Model.Stats;
using DSCollection.Launcher.UI.Shell;
using Godot;

namespace DSCollection.Launcher.UI;

/// <summary>
/// The player's profile in the top bar (Michael, 2026-11-15): the character's face, name and level as they are in the
/// game played last (the DS2 body's face and the DS2 level after a DS2 session), and under a click the list of
/// characters to switch to: the same switch as Settings, Characters (<see cref="SwitchCharacter"/>).
/// Classic Mode keeps each game's own character, so there the profile is the chosen world's and the list is the three
/// worlds.
/// </summary>
public partial class LauncherRoot
{
    ProfilePortrait _portrait = null!;
    ProfileMenu _profileMenu = null!;

    /// <summary>Called once from _Ready, after the bar, the roster and the journey exist.</summary>
    void SetUpProfile()
    {
        _portrait = new ProfilePortrait();
        AddChild(_portrait);
        _portrait.Rendered += picture => _nav.SetPortrait(picture);
        _profileMenu = new ProfileMenu();
        AddChild(_profileMenu);
        _profileMenu.Chosen += ChooseProfile;
        _profileMenu.ManagePressed += () => GoToPage("Settings");
        _nav.ProfilePressed += () => { if (_profileMenu.IsOpen) _profileMenu.Close(); else OpenProfileMenu(""); };
        // The game played last changes when a session is read back.
        _journey.Changed += () => Callable.From(UpdateCharacterChip).CallDeferred();
        _roster.Changed += () => Callable.From(UpdateCharacterChip).CallDeferred();
        // DSC_PREVIEW_PROFILE=1 opens the list for screenshots.
        if (DevHooks.Enabled && System.Environment.GetEnvironmentVariable("DSC_PREVIEW_PROFILE") == "1")
            GetTree().CreateTimer(6).Timeout += () => OpenProfileMenu("");
    }

    /// <summary>The game whose face and level the profile shows: the one played last, or the chosen world before any play.</summary>
    Game ProfileGame()
    {
        // DSC_PREVIEW_CONTINUE=ds2|dsr names it for a screenshot, as for Home's Continue card.
        if (DevHooks.Enabled && System.Environment.GetEnvironmentVariable("DSC_PREVIEW_CONTINUE") is { Length: > 0 } preview)
            return preview.ToLowerInvariant() switch { "ds2" => Game.Ds2, "dsr" or "ds1" => Game.Dsr, _ => Game.Ds3 };
        return _journey != null && ContinuePoint.Latest(_journey.Journal) is { } point ? point.Game : _world;
    }

    /// <summary>The profile's name, level line and face for the roster as it is now.</summary>
    void UpdateProfile()
    {
        if (_settings.PlayMode == PlayMode.Classic)
        {
            // Each game its own character: the chosen world's, named with its game.
            var own = _roster.Of(_world);
            if (own == null)
            {
                _nav.SetCharacter("", _roster.Loaded ? $"no {ModeStyle.Short(_world)} character" : "");
                _portrait?.Clear();
                return;
            }
            _nav.SetCharacter(own.Character.Name, $"{WorldStyle.For(_world).Title}  ·  Soul level {own.Character.SoulLevel}");
            _portrait?.Render(own, null);
            return;
        }
        // One character across the Collection: the home game's, shown as the game played last has it.
        var home = _roster.Home;
        if (home == null)
        {
            _nav.SetCharacter("", _roster.Loaded ? "no character found" : "");
            _portrait?.Clear();
            return;
        }
        var game = ProfileGame();
        // The shared character's level in that game (its stats carried over), as the Equipment page's "In the other worlds".
        int level = home.Character.SoulLevel;
        if (game != Game.Ds3 && StatSheet.From(home).Games.TryGetValue(game, out var there)) level = there.SoulLevel;
        _nav.SetCharacter(home.Character.Name, $"{WorldStyle.For(game).Title}  ·  Soul level {level}");
        _portrait?.Render(home, game);
    }

    void OpenProfileMenu(string note)
    {
        if (_settings.PlayMode == PlayMode.Classic)
        {
            var worlds = WorldStyle.All.Select(w =>
            {
                var c = _roster.Of(w.Game);
                return new ProfileMenu.Row("world:" + w.Game, c?.Character.Name ?? "No character", c == null ? w.Title : $"{w.Title}  ·  Soul level {c.Character.SoulLevel}",
                    w.Game == _world, c == null ? $"No character in {w.Title} yet." : null);
            }).ToList();
            _profileMenu.Open(_nav.ProfileRect, "Classic characters", worlds, note);
            return;
        }
        IReadOnlyList<SavedCharacter> saved = [];
        try { saved = _savedCharacters?.List() ?? []; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { GD.PushWarning($"Profile: {ex.Message}"); }
        string? why = _launching || _inGame ? "Close the game first, then switch." : null;
        var rows = saved.Select(c => new ProfileMenu.Row(c.Id, c.Name,
            string.Join("  ·  ", new[] { c.ClassName, c.Ds3Slot is int s ? $"DS3 slot {s + 1}" : null, $"{c.Items:N0} items" }.Where(x => x != null)),
            c.Active, why)).ToList();
        if (note.Length == 0 && why != null && rows.Count > 1) note = why;
        _profileMenu.Open(_nav.ProfileRect, "Your characters", rows, note);
    }

    void ChooseProfile(string id)
    {
        if (id.StartsWith("world:", StringComparison.Ordinal))
        {
            // Classic: the world's own character comes with the world.
            if (Enum.TryParse<Game>(id["world:".Length..], out var game) && game != _world) SetWorld(game);
            return;
        }
        // A failed switch says why in the list itself.
        SwitchCharacter(id, (ok, message) => { if (!ok) OpenProfileMenu(message); });
    }
}

using DSCollection.Core.Model;
using DSCollection.Launcher.Model.OneCharacter;
using DSCollection.Launcher.UI.Shell;
using Godot;

namespace DSCollection.Launcher.UI;

/// <summary>
/// Settings > Characters (<see cref="SavedCharacters"/>): switching the shared character in play. Like the creator, the DS3
/// save and slot settings follow the new character's origin, and every page reads the roster again.
/// </summary>
public partial class LauncherRoot
{
    SavedCharacters? _savedCharacters;

    void WireSavedCharacters(SettingsPage page)
    {
        _savedCharacters = new SavedCharacters(_characters);
        page.Characters = _savedCharacters;
        page.CharacterSwitchRequested += id => SwitchCharacter(id, page.CharacterSwitched);
    }

    /// <summary>Switches the shared character in play; <paramref name="answer"/> gets whether it worked and the line to show.</summary>
    void SwitchCharacter(string id, Action<bool, string> answer)
    {
        if (_savedCharacters == null) return;
        if (_launching || _inGame) { answer(false, "Close the game first, then switch."); return; }
        SwitchOutcome r;
        try { r = _savedCharacters.SwitchTo(id); }
        catch (TimeoutException ex) { r = new(false, ex.Message, null); }
        if (r.Ok)
        {
            if (r.Origin is { } o)
            {
                _settings.For(Game.Ds3).SavePath = o.SavePath;
                _settings.For(Game.Ds3).Slot = o.Slot;
                try { _settings.Save(); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { GD.PushWarning(ex.Message); }
            }
            _audio.Confirm();
            _ = _roster.RefreshAsync(a => Callable.From(a).CallDeferred());
            // Equipment keeps its own pick of the save's characters: it follows the switch too.
            _inventory.CharacterSwitched();
            _home.ShowPlayMode(_settings.PlayMode);
        }
        answer(r.Ok, r.Message);
    }
}

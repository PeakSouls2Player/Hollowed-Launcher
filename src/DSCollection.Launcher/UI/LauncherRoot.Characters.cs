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
        page.CharacterSwitchRequested += id => SwitchCharacter(page, id);
    }

    void SwitchCharacter(SettingsPage page, string id)
    {
        if (_savedCharacters == null) return;
        if (_launching || _inGame) { page.CharacterSwitched(false, "Close the game first, then switch."); return; }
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
            _home.ShowPlayMode(_settings.PlayMode);
        }
        page.CharacterSwitched(r.Ok, r.Message);
    }
}

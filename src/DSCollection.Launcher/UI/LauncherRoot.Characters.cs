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
        WireInventoryCharacters();
    }

    /// <summary>
    /// The Equipment page's character picker: picking the DS3 slot of a character set aside switches to it (the same switch
    /// as Settings), because a launch plays the shared character in play, never the slot the picker shows. Before this,
    /// picking MASTER only changed launcher.json's DS3 slot and DS3 still booted MP (2026-11-16).
    /// </summary>
    void WireInventoryCharacters()
    {
        _inventory.SetAsideCharacterAt = (slot, save) =>
        {
            try { return _savedCharacters?.SetAsideAt(slot, save)?.Name; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { GD.PushWarning($"Characters: {ex.Message}"); return null; }
        };
        _inventory.ActiveSharedSlot = () =>
        {
            try { return _savedCharacters?.List().FirstOrDefault(c => c.Active) is { Ds3Slot: int s } a ? (s, a.Ds3SavePath) : null; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { GD.PushWarning($"Characters: {ex.Message}"); return null; }
        };
        _inventory.SharedCharacterPicked += (slot, save) =>
        {
            SavedCharacter? c = null;
            try { c = _savedCharacters?.SetAsideAt(slot, save); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _inventory.SharedCharacterSwitched(false, ex.Message); return; }
            if (c == null) { _inventory.SharedCharacterSwitched(false, "That character is not set aside any more."); return; }
            SwitchCharacter(c.Id, _inventory.SharedCharacterSwitched);
        };
        // The page may have read the save before the characters were known: show the one in play.
        _inventory.SharedCharacterChanged();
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
            _inventory.SharedCharacterChanged();
        }
        answer(r.Ok, r.Message);
    }
}

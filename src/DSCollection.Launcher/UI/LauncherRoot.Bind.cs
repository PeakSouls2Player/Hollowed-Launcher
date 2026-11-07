using DSCollection.Core.Model;
using DSCollection.Core.Saves;
using DSCollection.Launcher.Model.OneCharacter;
using DSCollection.Launcher.UI.Shell;
using DSCollection.Launcher.UI.Shell.Pad;
using Godot;

namespace DSCollection.Launcher.UI;

/// <summary>
/// First run in Cross Mode: there is no shared character until one of DS3's Collection save characters is chosen. The
/// player makes it in Lothric on the first Travel (DS3 starts with its own save then); back in the launcher, the
/// "Choose your character" card lists that save's characters and makes the chosen one the shared character
/// (<see cref="OneCharacterService.Create"/>, which only reads the save and writes character.json). Later puts the card
/// away until the next return from a game.
/// </summary>
public partial class LauncherRoot
{
    ChooseCharacterCard _bindCard = null!;
    string? _bindDismissedFor;
    string? _bindSave;

    /// <summary>Called from _Ready right after the welcome-back card, so a pending welcome-back shows first.</summary>
    void AddBindCard()
    {
        _bindCard = new ChooseCharacterCard { ReduceMotion = _ui.ReduceMotion };
        AddChild(_bindCard);
        _bindCard.Chosen += c => _ = BindAsync(c);
        _bindCard.Closed += () =>
        {
            _bindDismissedFor ??= BindKey();
            // The card took focus; give it back to the page so the keys and the pad move Home's worlds again.
            if (!_inGame && PadInput.Device != InputDevice.Mouse) PerfProbe.Deferred("LauncherRoot.Bind:33", () => _pad.FocusDefault()).CallDeferred();
        };
        _roster.Changed += () => PerfProbe.Deferred("LauncherRoot.Bind:35", ShowBindIfNeeded).CallDeferred();
        _recapCard.Closed += () => PerfProbe.Deferred("LauncherRoot.Bind:36", ShowBindIfNeeded).CallDeferred();

        // DSC_PREVIEW_BIND=1 shows sample characters (screenshots); choosing one there writes nothing.
        if (AutomatedRun && System.Environment.GetEnvironmentVariable("DSC_PREVIEW_BIND") == "1")
            GetTree().CreateTimer(1.5).Timeout += () => _bindCard.Open(
            [
                new(Game.Ds3, 0, "Ashen One", 34, new StartingClassInfo("Knight", 0, null), 6 * 3600 + 1260),
                new(Game.Ds3, 1, "Lothric Alt", 9, new StartingClassInfo("Sorcerer", 7, null), 1980),
                new(Game.Ds3, 2, "", 1, StartingClassInfo.None, null, "This slot's character could not be read"),
            ]);
    }

    /// <summary>The Collection save and its write time: the card stays away after Later until this changes (a new trip).</summary>
    string? BindKey() => _bindSave is { } s && File.Exists(s) ? $"{s}|{File.GetLastWriteTimeUtc(s).Ticks}" : null;

    void ShowBindIfNeeded()
    {
        // Not over the title screen: its Continued asks again once Home is up.
        if (AutomatedRun || !IsInstanceValid(this) || _titleShowing || SetupShowing || _bindCard.Visible || _recapCard.Visible) return;
        if (_launching || _inGame || _curtain.Visible || _chooser.Visible || RunningGame() is not null) return;
        if (IsClassic(Game.Ds3)) return;
        var one = _wiring.OneCharacter;
        _ = Task.Run(() =>
        {
            if (one.Status().State != OneCharacterState.NoCharacter) return;
            if (one.FindSaveOnDisk(Game.Ds3) is not { } save) return;
            IReadOnlyList<CharacterSummary> list;
            try { list = one.Candidates(save); }
            catch (Exception ex) { GD.PushWarning($"choose character: {ex.Message}"); return; }
            if (!list.Any(c => c.Problem == null)) return;
            PerfProbe.Deferred("LauncherRoot.Bind:66", () =>
            {
                _bindSave = save;
                if (_bindDismissedFor != null && _bindDismissedFor == BindKey()) return;
                if (_titleShowing || SetupShowing || _bindCard.Visible || _recapCard.Visible || _launching || _inGame || _curtain.Visible || _chooser.Visible) return;
                _bindDismissedFor = null;
                _bindCard.ReduceMotion = _ui.ReduceMotion;
                _bindCard.Open(list);
                _audio.Move();
            }).CallDeferred();
        });
    }

    async Task BindAsync(CharacterSummary c)
    {
        if (AutomatedRun || _bindSave is not { } save)
        {
            _bindCard.Done(c.Name);
            return;
        }
        var one = _wiring.OneCharacter;
        CreateResult r;
        try { r = await Task.Run(() => one.Create(save, c.Slot)); }
        catch (Exception ex) { r = CreateResult.Refused(ex.Message); }
        if (!IsInstanceValid(this)) return;
        if (!r.Ok)
        {
            _bindCard.Failed(r.Message);
            return;
        }
        // The Collection save and the chosen slot are what Home, Character and Travel show and use from now on.
        _settings.For(Game.Ds3).SavePath = save;
        _settings.For(Game.Ds3).Slot = c.Slot;
        try { _settings.Save(); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { GD.PushWarning(ex.Message); }
        _audio.Confirm();
        _bindDismissedFor = null;
        _bindCard.Done(c.Name);
        _ = _roster.RefreshAsync(a => PerfProbe.Deferred("LauncherRoot.Bind:103", a).CallDeferred());
    }
}

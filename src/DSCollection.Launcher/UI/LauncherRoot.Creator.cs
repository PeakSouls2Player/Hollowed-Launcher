using DSCollection.Core.Model;
using DSCollection.Launcher.Model.OneCharacter;
using DSCollection.Launcher.UI.Looks;
using DSCollection.Launcher.UI.Shell.Pad;
using Godot;

namespace DSCollection.Launcher.UI;

/// <summary>
/// The launcher's character creator (<see cref="CharacterCreator"/>, <see cref="NewCharacterService"/>): the one shared
/// character made in the launcher instead of DS3's own menu. Opened from the setup wizard's character step, the
/// "Choose your character" card and Character > Appearance's New character. DSC_PREVIEW_CREATOR=name|class|look|seal opens
/// it on that step for screenshots and never writes.
/// </summary>
public partial class LauncherRoot
{
    CharacterCreator _creator = null!;
    bool _creatorPadWrapped;

    bool CreatorShowing => _creator is { } c && IsInstanceValid(c) && c.Visible;

    void AddCharacterCreator()
    {
        _creator = new CharacterCreator { ReduceMotion = _ui.ReduceMotion, Settings = _settings };
        AddChild(_creator);
        var one = _wiring.OneCharacter;
        _creator.Service = () => new NewCharacterService(one);
        _creator.Created += name =>
        {
            _settings.For(Game.Ds3).SavePath = one.Status().Origin?.SavePath ?? _settings.For(Game.Ds3).SavePath;
            _settings.For(Game.Ds3).Slot = one.Status().Origin?.Slot ?? _settings.For(Game.Ds3).Slot;
            try { _settings.Save(); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { GD.PushWarning(ex.Message); }
            _audio.Confirm();
            if (SetupShowing) _setup.CharacterDone(name);
            _ = _roster.RefreshAsync(a => PerfProbe.Deferred("LauncherRoot.Creator:35", a).CallDeferred());
            AfterCreator();
        };
        _creator.Cancelled += AfterCreator;
        _setup.Paused = () => CreatorShowing;
        _setup.CreateRequested += () => OpenCreator();
        _bindCard.CreateRequested += () => OpenCreator();

        if (DevHooks.Enabled && System.Environment.GetEnvironmentVariable("DSC_PREVIEW_CREATOR") is { Length: > 0 } step)
            GetTree().CreateTimer(1.5).Timeout += () => OpenCreator(step, preview: true);
    }

    void OpenCreator(string? step = null, bool preview = false)
    {
        if (CreatorShowing || _launching || _inGame) return;
        if (!_creatorPadWrapped && _pad != null)
        {
            _creatorPadWrapped = true;
            var blocked = _pad.Blocked;
            _pad.Blocked = () => blocked() || CreatorShowing;
        }
        // Over everything else on the shell, the wizard included; under the focus frame and the curtain.
        int top = GetChildren().OfType<FocusFrame>().FirstOrDefault()?.GetIndex() ?? _curtain.GetIndex();
        MoveChild(_creator, Math.Max(0, top - 1));
        if (_creator.GetIndex() < _setup.GetIndex()) MoveChild(_creator, _setup.GetIndex());
        var status = preview ? null : _wiring.OneCharacter.Status();
        _creator.Replaces = status?.State is OneCharacterState.Ready or OneCharacterState.LegacyMaster ? status.Name : null;
        _creator.PreviewOnly = preview || AutomatedRun;
        _creator.ReduceMotion = _ui.ReduceMotion;
        _creator.Open(step);
        _audio.Move();
    }

    void AfterCreator()
    {
        if (SetupShowing) { PerfProbe.Deferred("LauncherRoot.Creator:70", _setup.Resume).CallDeferred(); return; }
        if (!_inGame && PadInput.Device != InputDevice.Mouse) PerfProbe.Deferred("LauncherRoot.Creator:71", () => _pad.FocusDefault()).CallDeferred();
    }
}

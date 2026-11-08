using DSCollection.Core.Model;
using DSCollection.Launcher.Model.Launch;
using DSCollection.Launcher.Model.OneCharacter;
using DSCollection.Launcher.UI.Shell;
using DSCollection.Launcher.UI.Shell.Pad;
using Godot;

namespace DSCollection.Launcher.UI;

/// <summary>
/// "Bring a character in" (<see cref="BringInCard"/>, <see cref="CrossGameConverter"/>): a character that was never the shared
/// one (DS1, DS2, another DS3 slot or a Classic DS3 character) becomes it, or is merged into it. Opened from Settings > Cross
/// Mode character and from the choose-character card's FROM ANOTHER WORLD. An automated run only previews it.
/// DSC_PREVIEW_BRINGIN=list|merge|make opens it on sample characters for screenshots and never writes.
/// </summary>
public partial class LauncherRoot
{
    BringInCard _bringIn = null!;
    bool _bringInPadWrapped;

    bool BringInShowing => _bringIn is { } c && IsInstanceValid(c) && c.Visible;

    /// <summary>Called from _Ready after the creator, so the card sits over the choose-character card.</summary>
    void AddBringInCard()
    {
        _bringIn = new BringInCard { ReduceMotion = _ui.ReduceMotion };
        AddChild(_bringIn);
        _bringIn.Done += (who, merged) =>
        {
            // A new shared character: its DS3 slot is what Home, Character and Travel show and use from now on.
            if (!merged && _wiring.OneCharacter.Status().Games.FirstOrDefault(g => g.Game == Game.Ds3) is { Slot: int slot, SavePath: { } save })
            {
                _settings.For(Game.Ds3).SavePath = save;
                _settings.For(Game.Ds3).Slot = slot;
                try { _settings.Save(); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { GD.PushWarning(ex.Message); }
            }
            _audio.Confirm();
            _ = _roster.RefreshAsync(a => Callable.From(a).CallDeferred());
        };
        _bringIn.Closed += () =>
        {
            if (!_inGame && PadInput.Device != InputDevice.Mouse) Callable.From(() => _pad.FocusDefault()).CallDeferred();
        };
        _bindCard.BringInRequested += OpenBringIn;

        if (DevHooks.Enabled && System.Environment.GetEnvironmentVariable("DSC_PREVIEW_BRINGIN") is { Length: > 0 } step)
            GetTree().CreateTimer(1.5).Timeout += () => PreviewBringIn(step);
    }

    CrossGameConverter MakeConverter() => new(_wiring.OneCharacter)
    {
        ClassicSaveOf = g => TravelBackupStep.ClassicSaveOf(g, _settings, _profiles),
        ClassicInPlace = _profiles.NeedsSwitchBack,
    };

    void PlaceBringIn()
    {
        if (!_bringInPadWrapped && _pad != null)
        {
            _bringInPadWrapped = true;
            var blocked = _pad.Blocked;
            _pad.Blocked = () => blocked() || BringInShowing;
        }
        int top = GetChildren().OfType<FocusFrame>().FirstOrDefault()?.GetIndex() ?? _curtain.GetIndex();
        MoveChild(_bringIn, Math.Max(0, top - 1));
        _bringIn.ReduceMotion = _ui.ReduceMotion;
    }

    void OpenBringIn()
    {
        if (BringInShowing || _launching || _inGame) return;
        PlaceBringIn();
        if (AutomatedRun) { PreviewBringIn("list"); return; }
        _bringIn.PreviewOnly = false;
        _bringIn.Open(MakeConverter);
        _audio.Move();
    }

    /// <summary>Sample characters for screenshots; "merge" / "make" also open the confirm line on the first DSR character.</summary>
    void PreviewBringIn(string step)
    {
        PlaceBringIn();
        string ds3 = "BonfireCollection.sl2", classic = "DS30000.sl2", dsr = "DRAKS0005.sl2", ds2 = "DS2SOFS0000.sl2";
        var list = new ConvertList(
        [
            new(Game.Ds3, ConvertSaveKind.Collection, ds3, 0, "MP", 9, "Knight", 1233),
            new(Game.Ds3, ConvertSaveKind.Classic, classic, 2, "Lothric Alt", 17, "Warrior", 15380),
            new(Game.Dsr, ConvertSaveKind.Collection, dsr, 1, "Plato", 14, "Knight", 9366),
            new(Game.Dsr, ConvertSaveKind.Collection, dsr, 4, "MIKEBTC", 25, "Warrior", 20112),
            new(Game.Ds2, ConvertSaveKind.Collection, ds2, 1, "MIKE", 12, "Swordsman", 5274),
            new(Game.Ds2, ConvertSaveKind.Collection, ds2, 3, "", 1, null, null, "Its starting class can't be read, so its stats can't be carried."),
        ], step == "first" ? null : "Ashen One", null);
        _bringIn.OpenPreview(list);
        if (step is "merge" or "make")
            GetTree().CreateTimer(0.8).Timeout += () => _bringIn.PreviewAsk(list.Characters[2], merge: step == "merge");
    }
}

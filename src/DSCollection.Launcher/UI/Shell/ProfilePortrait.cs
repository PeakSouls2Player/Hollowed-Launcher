using DSCollection.Core.Model;
using DSCollection.Launcher.Model.Inventory;
using DSCollection.Launcher.Model.Saves;
using DSCollection.Launcher.UI.Render;
using Godot;

namespace DSCollection.Launcher.UI.Shell;

/// <summary>
/// The top bar's profile picture: the character's face, taken once from a small 3D stage (a <see cref="CharacterView"/>
/// off screen, helmet off, the camera close on the head) and kept as a still. The stage is freed as soon as the picture
/// is taken, so nothing renders for it afterwards. <see cref="Rendered"/> gives the picture, or null when the games'
/// files have no model to draw (the bar then shows the name alone).
/// </summary>
public partial class ProfilePortrait : Control
{
    /// <summary>Pixels a side of the picture as rendered; the bar shows it smaller, so it stays sharp at 4K.</summary>
    public const int Pixels = 192;

    /// <summary>From how far the camera looks at the face, and turned how much: the face fills the square.</summary>
    const float Distance = 0.52f, Yaw = 16f;

    /// <summary>The middle of the face, metres up each game's body (measured on the three bodies, 2026-11-15).</summary>
    static float HeadHeight(Game body) => body switch { Game.Ds2 => 1.58f, Game.Dsr => 1.565f, _ => 1.62f };

    public event Action<Texture2D?>? Rendered;

    CharacterView? _view;
    string _key = "";
    double _settle = -1, _giveUp;

    public ProfilePortrait()
    {
        // Off screen: the stage needs to be in the tree and shown to render, never to be seen.
        Position = new Vector2(-4000, -4000);
        Size = new Vector2(Pixels, Pixels);
        MouseFilter = MouseFilterEnum.Ignore;
    }

    /// <summary>
    /// Takes the picture of <paramref name="character"/>; with <paramref name="body"/> the shared character is drawn on
    /// that game's body and face (Cross Mode). A call for the same character, look and body as the last is ignored.
    /// </summary>
    public void Render(LoadedCharacter character, Game? body)
    {
        string key = $"{character.Game}|{body}|{character.Character.Name}|{character.Character.GetHashCode()}";
        if (key == _key) return;
        _key = key;
        Drop();
        var view = _view = new CharacterView { Showcase = true, ShowHint = false, MouseFilter = MouseFilterEnum.Ignore };
        view.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        _giveUp = 25;
        _settle = -1;
        view.Shown += () => { if (view == _view) { view.SweepCamera(new System.Numerics.Vector3(0, HeadHeight(body ?? character.Game), 0), Distance, Yaw); _settle = 1.4; } };
        view.Ready += () =>
        {
            if (view != _view) return;
            view.Caption = "";
            if (body is Game b) view.SetPresentation(b);
            var draft = new LoadoutDraft(character.Character, CharacterAssets.Rules);
            // A face, not a helmet: the profile shows who the character is.
            draft.Unequip(new EquipSlot(SlotKind.Head, 0));
            // Nothing held either: a raised shield or a blade across the frame hides the face.
            foreach (var kind in new[] { SlotKind.RightHand, SlotKind.LeftHand })
                for (int i = 0; i < 3; i++) draft.Unequip(new EquipSlot(kind, i));
            view.ShowLoadout(draft);
        };
        AddChild(view);
    }

    /// <summary>No character: the picture goes.</summary>
    public void Clear()
    {
        if (_key.Length == 0) return;
        _key = "";
        Drop();
        Rendered?.Invoke(null);
    }

    void Drop()
    {
        if (_view != null && IsInstanceValid(_view)) _view.QueueFree();
        _view = null;
        _settle = -1;
    }

    public override void _Process(double delta)
    {
        if (_view == null) return;
        if (_settle >= 0)
        {
            // The stage's fade-in and the model's textures settle first.
            if ((_settle -= delta) > 0) return;
            var image = _view.StageTexture.GetImage();
            Drop();
            Rendered?.Invoke(image == null || image.IsEmpty() ? null : ImageTexture.CreateFromImage(image));
            return;
        }
        if ((_giveUp -= delta) > 0) return;
        Drop();
        Rendered?.Invoke(null);
    }
}

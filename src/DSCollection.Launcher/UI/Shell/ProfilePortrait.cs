using DSCollection.Core.Model;
using DSCollection.Launcher.Model.Inventory;
using DSCollection.Launcher.Model.Saves;
using DSCollection.Launcher.UI.Render;
using Godot;

namespace DSCollection.Launcher.UI.Shell;

/// <summary>
/// The profile pictures of the top bar and its character list: a character's face, taken once from a small 3D stage (a
/// <see cref="CharacterView"/> off screen, helmet and weapons off, the camera close on the head) and kept as a still.
/// One stage at a time: requests wait their turn, each picture is kept by its key, and the stage is freed after every
/// shot, so nothing renders for it afterwards. A request answers with the picture, or null when the games' files have
/// no model to draw (the bar and the list then show the name alone).
///
/// Quality (Michael, 2026-11-16: "as high quality as possible"): the stage is 640 layout pixels a side, so the face is
/// rendered at 768 px on a 1080p window and 1024 px at 1440p with 4x MSAA, and the still carries mipmaps, so it is
/// filtered down to the small frame instead of skipping pixels (which made the first version look blocky).
/// </summary>
public partial class ProfilePortrait : Control
{
    /// <summary>Layout pixels a side of the stage; the picture is that times the UI scale.</summary>
    public const int Pixels = 640;

    /// <summary>From how far the camera looks at the face, and turned how much: the face fills the square.</summary>
    const float Distance = 0.52f, Yaw = 16f;

    /// <summary>The middle of the face, metres up each game's body (measured on the three bodies, 2026-11-15).</summary>
    static float HeadHeight(Game body) => body switch { Game.Ds2 => 1.58f, Game.Dsr => 1.565f, _ => 1.62f };

    sealed record Job(string Key, LoadedCharacter Character, Game? Body);

    readonly Dictionary<string, Texture2D?> _done = new();
    readonly Dictionary<string, List<Action<Texture2D?>>> _waiting = new();
    readonly Queue<Job> _queue = new();
    Job? _job;
    CharacterView? _view;
    double _settle = -1, _giveUp;

    public ProfilePortrait()
    {
        // Off screen: the stage needs to be in the tree and shown to render, never to be seen.
        Position = new Vector2(-8000, -8000);
        Size = new Vector2(Pixels, Pixels);
        MouseFilter = MouseFilterEnum.Ignore;
    }

    /// <summary>What tells two pictures apart: the character as read from its save, and the body it is drawn on.</summary>
    public static string KeyOf(LoadedCharacter character, Game? body) =>
        $"{character.Game}|{body}|{character.SavePath}|{character.Character.Slot}|{character.Character.Name}|{character.Character.GetHashCode()}";

    /// <summary>
    /// The picture of <paramref name="character"/>, given to <paramref name="done"/> now when it was taken before, else
    /// when its turn on the stage is over. With <paramref name="body"/> the shared character is drawn on that game's
    /// body and face (Cross Mode).
    /// </summary>
    public void Request(LoadedCharacter character, Game? body, Action<Texture2D?> done)
    {
        string key = KeyOf(character, body);
        if (_done.TryGetValue(key, out var have)) { done(have); return; }
        if (_waiting.TryGetValue(key, out var others)) { others.Add(done); return; }
        _waiting[key] = [done];
        _queue.Enqueue(new Job(key, character, body));
    }

    void Start(Job job)
    {
        _job = job;
        var view = _view = new CharacterView { Showcase = true, ShowHint = false, MouseFilter = MouseFilterEnum.Ignore };
        view.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        _giveUp = 25;
        _settle = -1;
        view.Shown += () =>
        {
            if (view != _view) return;
            view.SweepCamera(new System.Numerics.Vector3(0, HeadHeight(job.Body ?? job.Character.Game), 0), Distance, Yaw);
            // The stage's fade-in and the model's textures settle before the shot.
            _settle = 1.4;
        };
        view.Ready += () =>
        {
            if (view != _view) return;
            view.Caption = "";
            if (job.Body is Game b) view.SetPresentation(b);
            var draft = new LoadoutDraft(job.Character.Character, CharacterAssets.Rules);
            // A face, not a helmet: the profile shows who the character is.
            draft.Unequip(new EquipSlot(SlotKind.Head, 0));
            // Nothing held either: a raised shield or a blade across the frame hides the face.
            foreach (var kind in new[] { SlotKind.RightHand, SlotKind.LeftHand })
                for (int i = 0; i < 3; i++) draft.Unequip(new EquipSlot(kind, i));
            view.ShowLoadout(draft);
        };
        AddChild(view);
    }

    void Finish(Texture2D? picture)
    {
        if (_view != null && IsInstanceValid(_view)) _view.QueueFree();
        _view = null;
        _settle = -1;
        if (_job is not { } job) return;
        _job = null;
        _done[job.Key] = picture;
        if (_waiting.Remove(job.Key, out var asked))
            foreach (var done in asked) done(picture);
    }

    public override void _Process(double delta)
    {
        if (_job == null)
        {
            if (_queue.Count > 0) Start(_queue.Dequeue());
            return;
        }
        if (_view == null) { Finish(null); return; }
        if (_settle >= 0)
        {
            if ((_settle -= delta) > 0) return;
            var image = _view.StageTexture.GetImage();
            if (image == null || image.IsEmpty()) { Finish(null); return; }
            // Mipmaps: the frame shows the picture at a fraction of its size.
            image.GenerateMipmaps();
            Finish(ImageTexture.CreateFromImage(image));
            return;
        }
        if ((_giveUp -= delta) <= 0) Finish(null);
    }
}

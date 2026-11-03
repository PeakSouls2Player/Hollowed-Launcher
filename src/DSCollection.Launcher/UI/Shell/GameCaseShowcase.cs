using DSCollection.Core.Model;
using Godot;

namespace DSCollection.Launcher.UI.Shell;

/// <summary>
/// A game case in 3D beside "Choose your world": the hovered world's box art on the front of a black case that turns
/// slowly and catches the fire's light, swapping with a quick turn when another world is hovered. The art is the
/// player's own: themes\&lt;ds3|ds2|dsr&gt;\boxart.png / .jpg (kept on their PC, never shipped); a world without one
/// shows no case.
/// </summary>
public partial class GameCaseShowcase : SubViewportContainer
{
    // A DVD-style keep case, in metres: 135 x 190 x 14 mm, scaled up.
    const float W = 1.35f, H = 1.9f, D = 0.15f;

    SubViewport _viewport = null!;
    Node3D _case = null!;
    StandardMaterial3D _front = null!;
    Game? _shown;
    float _baseYaw, _time;
    bool _open;
    Tween? _tween;
    static readonly Dictionary<Game, Texture2D?> Art = new();

    public override void _Ready()
    {
        Stretch = true;
        MouseFilter = MouseFilterEnum.Ignore;
        Modulate = new Color(1, 1, 1, 0);
        _viewport = new SubViewport { TransparentBg = true, OwnWorld3D = true, Msaa3D = Viewport.Msaa.Msaa4X };
        AddChild(_viewport);

        var env = new Godot.Environment
        {
            BackgroundMode = Godot.Environment.BGMode.ClearColor,
            AmbientLightSource = Godot.Environment.AmbientSource.Color,
            AmbientLightColor = new Color(0.5f, 0.42f, 0.36f), AmbientLightEnergy = 0.35f,
            TonemapMode = Godot.Environment.ToneMapper.Filmic,
        };
        _viewport.AddChild(new WorldEnvironment { Environment = env });
        _viewport.AddChild(new Camera3D { Position = new Vector3(0, 0, 4.2f), Fov = 34 });
        // Fire light from below-left (the bonfire is there), a cool fill from the right and a rim behind.
        _viewport.AddChild(new OmniLight3D { Position = new Vector3(-2.4f, -1.2f, 2.2f), LightColor = new Color(1f, 0.62f, 0.32f), LightEnergy = 3.2f, OmniRange = 9 });
        _viewport.AddChild(new DirectionalLight3D { RotationDegrees = new Vector3(-20, 35, 0), LightColor = new Color(0.75f, 0.8f, 0.9f), LightEnergy = 0.55f });
        _viewport.AddChild(new OmniLight3D { Position = new Vector3(1.6f, 1.8f, -1.6f), LightColor = new Color(1f, 0.85f, 0.65f), LightEnergy = 2.2f, OmniRange = 6 });

        _case = new Node3D();
        _viewport.AddChild(_case);
        var plastic = new StandardMaterial3D { AlbedoColor = new Color(0.035f, 0.033f, 0.032f), Roughness = 0.38f, MetallicSpecular = 0.6f, ClearcoatEnabled = true, Clearcoat = 0.5f };
        _case.AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = new Vector3(W, H, D) }, MaterialOverride = plastic });
        // The sleeve under the clear front: the art, a hair proud of the case, with a glossy coat for the plastic over it.
        _front = new StandardMaterial3D { Roughness = 0.22f, ClearcoatEnabled = true, Clearcoat = 1f, ClearcoatRoughness = 0.08f, MetallicSpecular = 0.7f };
        _case.AddChild(new MeshInstance3D { Mesh = new QuadMesh { Size = new Vector2(W - 0.03f, H - 0.03f) }, Position = new Vector3(0.012f, 0, D / 2 + 0.002f), MaterialOverride = _front });
        // The hinge ridge along the spine.
        _case.AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = new Vector3(0.05f, H - 0.04f, D + 0.012f) }, Position = new Vector3(-W / 2 + 0.06f, 0, 0), MaterialOverride = plastic });
    }

    static Texture2D? ArtOf(Game game)
    {
        if (Art.TryGetValue(game, out var cached)) return cached;
        Texture2D? tex = null;
        string dir = ThemeAssets.FolderOf(game);
        string? path = new[] { "boxart.png", "boxart.jpg", "boxart.jpeg", "boxart.webp" }.Select(n => Path.Combine(dir, n)).FirstOrDefault(File.Exists);
        if (path != null && Image.LoadFromFile(path) is { } img)
        {
            img.GenerateMipmaps();
            tex = ImageTexture.CreateFromImage(img);
        }
        return Art[game] = tex;
    }

    /// <summary>Shows <paramref name="game"/>'s case (turning in from the side), or hides the showcase when it has no art.</summary>
    public void Show(Game game)
    {
        var art = ArtOf(game);
        if (art == null) { Hide(); return; }
        _open = true;
        _tween?.Kill();
        _tween = CreateTween().SetParallel();
        _tween.TweenProperty(this, "modulate:a", 1f, Accessibility.Seconds(0.35f));
        if (_shown == game) return;
        bool first = _shown == null || Modulate.A < 0.05f;
        _shown = game;
        if (first)
        {
            _front.AlbedoTexture = art;
            _baseYaw = -1.2f;
            _tween.TweenProperty(this, "_baseYaw", 0f, Accessibility.Seconds(0.7f)).SetTrans(Tween.TransitionType.Cubic).SetEase(Tween.EaseType.Out);
            return;
        }
        // A half turn to the edge, the sleeve swaps out of sight, and back round.
        var swap = CreateTween();
        swap.TweenProperty(this, "_baseYaw", 1.5f, Accessibility.Seconds(0.18f)).SetTrans(Tween.TransitionType.Sine).SetEase(Tween.EaseType.In);
        swap.TweenCallback(Callable.From(() => { _front.AlbedoTexture = art; _baseYaw = -1.5f; }));
        swap.TweenProperty(this, "_baseYaw", 0f, Accessibility.Seconds(0.45f)).SetTrans(Tween.TransitionType.Cubic).SetEase(Tween.EaseType.Out);
    }

    public new void Hide()
    {
        if (!_open) return;
        _open = false;
        _tween?.Kill();
        _tween = CreateTween();
        _tween.TweenProperty(this, "modulate:a", 0f, Accessibility.Seconds(0.4f));
    }

    public override void _Process(double delta)
    {
        if (Modulate.A <= 0.001f) return;
        _time += (float)delta;
        // Turned a little towards the list, swaying as if held up to the fire.
        _case.Rotation = new Vector3(0.05f * Mathf.Sin(_time * 0.7f), -0.38f + _baseYaw + 0.12f * Mathf.Sin(_time * 0.45f), 0.02f * Mathf.Sin(_time * 0.5f));
        _case.Position = new Vector3(0, 0.03f * Mathf.Sin(_time * 0.9f), 0);
    }
}

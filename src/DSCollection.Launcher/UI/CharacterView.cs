using DSCollection.Launcher.Model.Inventory;
using DSCollection.Launcher.Model.Models;
using DSCollection.Launcher.Model.Saves;
using DSCollection.Launcher.UI.Render;
using DSCollection.Launcher.UI.Shell;
using Godot;

namespace DSCollection.Launcher.UI;

/// <summary>
/// The 3D stage in the middle of the inventory screen: the character (or one item) in its own world, lit like the
/// games' equipment screens, drawn over the shell's backdrop (the viewport is transparent, with no sky or background).
/// Drag (or the right stick) to turn, scroll (or the triggers) to zoom, double-click to reset. Without DS3 data it shows a plain mannequin and says why.
/// </summary>
public partial class CharacterView : SubViewportContainer
{
    const float DefaultDistance = 3.1f, MinDistance = 0.8f, MaxDistance = 6f;

    SubViewport _viewport = null!;
    Godot.Environment _env = null!;
    DirectionalLight3D _key = null!, _rim = null!;
    OmniLight3D _fill = null!;
    Node3D _turntable = null!;
    Node3D _stage = null!;
    Camera3D _camera = null!;
    Label _status = null!;
    float _yaw, _targetYaw, _homeYaw, _distance = DefaultDistance, _targetDistance = DefaultDistance, _maxZoom = MaxDistance, _height = 1.05f, _lookY = 1.0f;
    bool _dragging, _idleSpin;
    BonfireScene? _bonfire;
    float _keyScale = 1f, _rimScale = 1f;
    Tween? _moodTween;
    int _generation;

    static PartMeshes Meshes => CharacterAssets.Meshes;

    public override void _Ready()
    {
        Stretch = true;
        MouseFilter = MouseFilterEnum.Stop;
        SizeFlagsHorizontal = SizeFlags.ExpandFill;
        SizeFlagsVertical = SizeFlags.ExpandFill;

        _viewport = new SubViewport
        {
            OwnWorld3D = true,
            TransparentBg = true,
            Msaa3D = Viewport.Msaa.Msaa4X,
            ScreenSpaceAA = Viewport.ScreenSpaceAAEnum.Disabled,
            HandleInputLocally = false,
            RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled,
            Size = new Vector2I(2, 2),
        };
        AddChild(_viewport);

        // Ambient and tonemap only: the shell draws the backdrop behind this viewport.
        _env = new Godot.Environment
        {
            BackgroundMode = Godot.Environment.BGMode.ClearColor,
            AmbientLightSource = Godot.Environment.AmbientSource.Color,
            AmbientLightColor = new Color("8a8170"),
            AmbientLightEnergy = 0.45f,
            TonemapMode = Godot.Environment.ToneMapper.Agx,
            SsaoEnabled = false,
            SsaoRadius = 0.6f,
            SsaoIntensity = 1.4f,
        };
        _viewport.AddChild(new WorldEnvironment { Environment = _env });

        // Key from the front low left, rim from behind right, a soft fill near the floor. Colours come from the
        // shell's mood (ApplyMood below); these are neutral starting values.
        _key = new DirectionalLight3D
        {
            LightColor = Colors.White, LightEnergy = 1.7f, ShadowEnabled = true,
            DirectionalShadowMode = DirectionalLight3D.ShadowMode.Orthogonal, ShadowBlur = 1.5f,
            RotationDegrees = new Vector3(-28, -35, 0),
        };
        _rim = new DirectionalLight3D
        {
            LightColor = Colors.White, LightEnergy = 1.4f,
            RotationDegrees = new Vector3(-15, 150, 0),
        };
        _fill = new OmniLight3D
        {
            LightColor = Colors.White, LightEnergy = 0.5f, OmniRange = 3.5f,
            Position = new Vector3(0.7f, 0.2f, 1.0f),
        };
        _viewport.AddChild(_key);
        _viewport.AddChild(_rim);
        _viewport.AddChild(_fill);

        // A floor that only shows the character's shadow, so the backdrop stays visible around it.
        _viewport.AddChild(new MeshInstance3D
        {
            Mesh = new PlaneMesh { Size = new Vector2(6, 6) },
            MaterialOverride = new StandardMaterial3D
            {
                ShadowToOpacity = true,
                AlbedoColor = new Color(0, 0, 0, 1),
                Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
                Roughness = 1,
            },
        });

        _turntable = new Node3D();
        _viewport.AddChild(_turntable);
        // DS3 characters face -Z in their own space; turn them to face the camera on +Z.
        _stage = new Node3D { RotationDegrees = new Vector3(0, 180, 0) };
        _turntable.AddChild(_stage);

        // Far enough for a hub's sky dome and sea (thousands of metres out).
        _camera = new Camera3D { Fov = 32, Current = true, Far = 20000f };
        _viewport.AddChild(_camera);
        UpdateCamera();

        _status = new Label
        {
            ThemeTypeVariation = "DimLabel",
            HorizontalAlignment = HorizontalAlignment.Center,
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            AnchorLeft = 0, AnchorRight = 1, AnchorTop = 1, AnchorBottom = 1,
            OffsetTop = -54, OffsetBottom = -12, OffsetLeft = 16, OffsetRight = -16,
            MouseFilter = MouseFilterEnum.Ignore,
        };
        AddChild(_status);

        ApplyMood(LauncherMood.Current, 0.01f);
        LauncherMood.Changed += OnMood;
    }

    public override void _ExitTree() => LauncherMood.Changed -= OnMood;

    void OnMood(Mood mood) => Callable.From(() => ApplyMood(mood, 1f)).CallDeferred();

    public void ApplyMood(Mood mood, float seconds) => ApplyMood(mood.KeyColor, mood.RimColor, mood.AmbientColor, mood.Energy, seconds);

    /// <summary>Shows a character from a save, wearing what the save has equipped (for views other than the inventory).</summary>
    public void ShowCharacter(LoadedCharacter character) => ShowLoadout(new LoadoutDraft(character.Character, CharacterAssets.Rules));

    /// <summary>
    /// Shows the character wearing <paramref name="draft"/>. Builds in the background; a newer call wins over an
    /// older one still loading.
    /// </summary>
    public async void ShowLoadout(LoadoutDraft draft)
    {
        _shownDraft = draft;
        int generation = ++_generation;
        SetStatus("Loading model…");
        AssembledCharacter? built = null;
        string? error = null;
        try { built = await CharacterAssets.AssembleAsync(draft, Pose, Presentation); }
        catch (Exception ex) { error = ex.Message; }
        if (generation != _generation || !IsInsideTree()) return;
        if (built != null) ShowCharacter(built);
        else ShowMannequin(error ?? CharacterAssets.Problem ?? "3D preview unavailable.");
    }

    /// <summary>Shows one inventory item on its own (the inspect view).</summary>
    public async void ShowItem(DSCollection.Core.Model.Game game, DSCollection.Core.Model.InventoryItem item, string caption)
    {
        int generation = ++_generation;
        PartModel? part = null;
        try { part = await CharacterAssets.ItemPartAsync(game, item); }
        catch (Exception ex) when (ex is IOException or InvalidDataException) { }
        if (generation != _generation || !IsInsideTree()) return;
        if (part == null) { SetStatus($"{caption}: no 3D model"); return; }
        ShowItem(part, caption);
    }

    /// <summary>
    /// Seats the character at a bonfire (Home): the fire becomes the main light, the camera frames both, and dragging
    /// turns the whole scene. The inventory keeps the plain stage.
    /// </summary>
    /// <summary>The bonfire scene, once <see cref="UseBonfireScene"/> has set it up.</summary>
    public BonfireScene? Bonfire => _bonfire;

    public void UseBonfireScene()
    {
        if (_bonfire != null) return;
        _bonfire = new BonfireScene();
        _turntable.AddChild(_bonfire);
        _stage.Position = BonfireScene.SeatPosition;
        _stage.Rotation = new Vector3(0, BonfireScene.SeatYaw, 0);
        _keyScale = 0.35f;
        _status.Visible = false;
        // Inside a real hub the fire is nearly the only light, and the camera stands back to show the place.
        _bonfire.FramingChanged += () =>
        {
            _keyScale = _bonfire.InHub ? 0.12f : 0.35f;
            _rimScale = _bonfire.InHub ? 0.2f : 1f;
            ApplyMood(LauncherMood.Current, 0.6f);
            ResetCamera();
            _distance = _targetDistance;
        };
        // Resting at the fire: DS3's own bonfire sit, weapons put down.
        Pose = Pose.BonfireSit;
        ApplyMood(LauncherMood.Current, 0.01f);
        ResetCamera();
        _distance = _targetDistance;
    }

    public void SetStatus(string text) => _status.Text = text;

    /// <summary>
    /// The game whose body, face and skeleton the one (DS3) character is drawn on; the gear and stats stay the same.
    /// DS2 and DSR draw that game's body with GearPort's versions of the gear.
    /// </summary>
    // DSC_PRESENTATION=ds2|dsr starts on that game's body (for screenshots).
    public DSCollection.Core.Model.Game Presentation { get; private set; } = System.Environment.GetEnvironmentVariable("DSC_PRESENTATION")?.ToLowerInvariant() switch
    {
        "ds2" => DSCollection.Core.Model.Game.Ds2,
        "dsr" or "ds1" => DSCollection.Core.Model.Game.Dsr,
        _ => DSCollection.Core.Model.Game.Ds3,
    };

    LoadoutDraft? _shownDraft;
    Pose? _pose;

    /// <summary>
    /// The pose the character is drawn in; null is the game's standing idle. Poses sampled on DS3's skeleton
    /// (<see cref="Pose.BonfireSit"/>) are carried over to the DS2 and DSR bodies. Setting it redraws the shown loadout.
    /// </summary>
    public Pose? Pose
    {
        get => _pose;
        set
        {
            if (ReferenceEquals(_pose, value)) return;
            _pose = value;
            if (_shownDraft != null) ShowLoadout(_shownDraft);
        }
    }

    /// <summary>Switches the body the character is drawn on, redrawing the shown loadout if there is one.</summary>
    public void SetPresentation(DSCollection.Core.Model.Game game)
    {
        if (Presentation == game) return;
        Presentation = game;
        if (_shownDraft != null) ShowLoadout(_shownDraft);
    }

    /// <summary>
    /// Re-lights the stage for a game's mood (the shell calls this when the game changes): bonfire key, rim and
    /// ambient colours, overall energy, blended over <paramref name="seconds"/>.
    /// </summary>
    public void ApplyMood(Color key, Color rim, Color ambient, float energy, float seconds = 1f)
    {
        _moodTween?.Kill();
        _moodTween = CreateTween().SetParallel().SetTrans(Tween.TransitionType.Sine).SetEase(Tween.EaseType.InOut);
        _moodTween.TweenProperty(_key, "light_color", key, seconds);
        _moodTween.TweenProperty(_key, "light_energy", 1.7f * energy * _keyScale, seconds);
        // The fill only lifts the shadows, so it takes the mood's ambient colour and adds no tint of its own.
        _moodTween.TweenProperty(_fill, "light_color", ambient, seconds);
        _moodTween.TweenProperty(_rim, "light_color", rim, seconds);
        _moodTween.TweenProperty(_rim, "light_energy", 1.4f * energy * _rimScale, seconds);
        _moodTween.TweenProperty(_env, "ambient_light_color", ambient, seconds);
    }

    public override void _GuiInput(InputEvent e)
    {
        switch (e)
        {
            case InputEventMouseButton { ButtonIndex: MouseButton.Left } b:
                _dragging = b.Pressed;
                if (b.DoubleClick) ResetCamera();
                AcceptEvent();
                break;
            case InputEventMouseButton { ButtonIndex: MouseButton.WheelUp, Pressed: true }:
                _targetDistance = Mathf.Clamp(_targetDistance * 0.9f, MinDistance, _maxZoom); AcceptEvent();
                break;
            case InputEventMouseButton { ButtonIndex: MouseButton.WheelDown, Pressed: true }:
                _targetDistance = Mathf.Clamp(_targetDistance * 1.1f, MinDistance, _maxZoom); AcceptEvent();
                break;
            case InputEventMouseMotion m when _dragging:
                _targetYaw += m.Relative.X * 0.01f;
                _height = Mathf.Clamp(_height + m.Relative.Y * 0.004f, 0.3f, 1.8f);
                AcceptEvent();
                break;
        }
    }

    public override void _Process(double delta)
    {
        // A hidden or collapsed page gives the viewport a size near zero, and Godot's SSAO and screen-space AA fail
        // on that every frame. Stop rendering while tiny; turn the effects on only once the stage is a real size.
        var size = Size;
        bool tiny = size.X < 8 || size.Y < 8;
        _viewport.RenderTargetUpdateMode = tiny ? SubViewport.UpdateMode.Disabled : SubViewport.UpdateMode.Always;
        bool big = size.X >= 64 && size.Y >= 64;
        if (_env.SsaoEnabled != big) _env.SsaoEnabled = big;
        var aa = big ? Viewport.ScreenSpaceAAEnum.Fxaa : Viewport.ScreenSpaceAAEnum.Disabled;
        if (_viewport.ScreenSpaceAA != aa) _viewport.ScreenSpaceAA = aa;
        if (tiny) return;

        // Ease the camera instead of snapping, so turning and zooming feel weighted.
        float k = 1f - Mathf.Exp(-10f * (float)delta);
        if (_idleSpin && !_dragging) _targetYaw += 0.35f * (float)delta;
        // Controller: right stick turns (left/right) and zooms (up/down) the view while it is on screen; the triggers
        // belong to the launcher's tabs.
        if (IsVisibleInTree() && Input.GetConnectedJoypads().Count > 0)
        {
            float rx = Input.GetJoyAxis(0, JoyAxis.RightX), ry = Input.GetJoyAxis(0, JoyAxis.RightY);
            if (Mathf.Abs(rx) > 0.15f) _targetYaw += rx * 2.6f * (float)delta;
            if (Mathf.Abs(ry) > 0.15f) _targetDistance = Mathf.Clamp(_targetDistance * (1f + ry * 0.9f * (float)delta), MinDistance, _maxZoom);
        }
        _yaw = Mathf.Lerp(_yaw, _targetYaw, k);
        _distance = Mathf.Lerp(_distance, _targetDistance, k);
        UpdateCamera();
    }

    /// <summary>Turns the stage to <paramref name="yaw"/> radians at once, without easing there.</summary>
    public void FaceYaw(float yaw)
    {
        _yaw = _targetYaw = yaw;
        UpdateCamera();
    }

    void ResetCamera()
    {
        _targetYaw = _homeYaw;
        _targetDistance = _bonfire != null ? _bonfire.Framing.Distance : DefaultDistance;
        _height = _bonfire != null ? _bonfire.Framing.Height : 1.05f;
        if (_bonfire != null) _lookY = _bonfire.Framing.Look;
        _camera.Fov = _bonfire != null ? _bonfire.Framing.Fov : 32f;
    }

    void UpdateCamera()
    {
        if (_turntable == null) return;
        _turntable.Rotation = new Vector3(0, _yaw, 0);
        _camera.Position = new Vector3(0, _height, _distance);
        _camera.LookAt(new Vector3(0, Mathf.Lerp(_lookY, _height, 0.4f), 0));
        // Off-centre framing (Home's bonfire sits in the gap between the menu and the card): slide the view sideways.
        if (_bonfire != null && Size.Y > 0)
            _camera.HOffset = -(BonfireScene.FrameCentreX - 0.5f) * 2f * _distance * Mathf.Tan(Mathf.DegToRad(_camera.Fov * 0.5f)) * Size.X / Size.Y;
    }

    void Clear()
    {
        _maxZoom = MaxDistance;
        _homeYaw = 0;
        ItemMesh = null;
        foreach (var child in _stage.GetChildren()) child.QueueFree();
    }

    /// <summary>A plain stand-in figure, for when no DS3 data is available.</summary>
    public void ShowMannequin(string why)
    {
        _generation++;
        Clear();
        _idleSpin = false;
        var mat = new StandardMaterial3D { AlbedoColor = new Color("4a443b"), Roughness = 0.8f };
        void Piece(Mesh mesh, Vector3 at, Vector3? rot = null) =>
            _stage.AddChild(new MeshInstance3D { Mesh = mesh, Position = at, RotationDegrees = rot ?? Vector3.Zero, MaterialOverride = mat });
        Piece(new SphereMesh { Radius = 0.11f, Height = 0.24f }, new Vector3(0, 1.62f, 0));
        Piece(new CapsuleMesh { Radius = 0.19f, Height = 0.66f }, new Vector3(0, 1.22f, 0));
        Piece(new CapsuleMesh { Radius = 0.07f, Height = 0.62f }, new Vector3(0.27f, 1.12f, 0), new Vector3(0, 0, 12));
        Piece(new CapsuleMesh { Radius = 0.07f, Height = 0.62f }, new Vector3(-0.27f, 1.12f, 0), new Vector3(0, 0, -12));
        Piece(new CapsuleMesh { Radius = 0.09f, Height = 0.9f }, new Vector3(0.11f, 0.46f, 0));
        Piece(new CapsuleMesh { Radius = 0.09f, Height = 0.9f }, new Vector3(-0.11f, 0.46f, 0));
        SetStatus(why);
    }

    /// <summary>Replaces the stage with the character. Call on the main thread; the parts are already decoded and posed.</summary>
    public void ShowCharacter(AssembledCharacter character)
    {
        _generation++;
        Clear();
        _idleSpin = false;
        _lookY = _bonfire != null ? _bonfire.Framing.Look : 1.0f;
        if (_targetDistance < 2f) _targetDistance = DefaultDistance;
        foreach (var part in character.Parts)
        {
            if (Meshes.Build(part.Model, part.Meshes, character.Look) is not { } mesh) continue;
            _stage.AddChild(new MeshInstance3D { Name = part.Role, Mesh = mesh, Transform = PartMeshes.ToTransform(part.Transform) });
        }
        // At the bonfire, set the character down on the floor: its lowest point (a seated pose's hips or feet) at zero.
        if (_bonfire != null) _stage.Position = BonfireScene.SeatPosition with { Y = -LowestPoint() };
        FadeIn();
        SetStatus(character.Notes.Count == 0 ? "Drag to turn · scroll to zoom · double-click to reset" : string.Join("\n", character.Notes.Take(3)));
    }

    /// <summary>Shows assembled figures (a fight of armoured humans) centred and framed to fit them all.</summary>
    public void ShowFigures(AssembledCharacter figures, string caption)
    {
        ShowCharacter(figures);
        // The cleared stage's old children are only queued for freeing, so skip them.
        var shown = _stage.GetChildren().OfType<MeshInstance3D>().Where(m => m.Mesh != null && !m.IsQueuedForDeletion()).ToList();
        if (shown.Count == 0) { SetStatus(caption); return; }
        var aabb = shown[0].Transform * shown[0].Mesh.GetAabb();
        foreach (var m in shown.Skip(1)) aabb = aabb.Merge(m.Transform * m.Mesh.GetAabb());
        var centre = aabb.GetCenter();
        foreach (var m in shown) m.Position -= new Vector3(centre.X, 0, centre.Z);
        float size = Mathf.Max(aabb.Size.X, aabb.Size.Y);
        _lookY = aabb.Position.Y + aabb.Size.Y * 0.5f;
        _height = _lookY + size * 0.1f;
        _targetDistance = _distance = Mathf.Clamp(size * 2.4f, MinDistance, MaxDistance * 2f);
        _maxZoom = Mathf.Max(MaxDistance, _targetDistance);
        SetStatus(caption);
    }

    /// <summary>Shows one item on its own, slowly turning, framed to its size (the item inspect view).</summary>
    /// <param name="startYaw">Where the turn starts, in radians (a boss's view_yaw); null carries on from the last.</param>
    public void ShowItem(PartModel model, string caption, float? startYaw = null)
    {
        _generation++;
        Clear();
        if (startYaw is { } yaw) { _homeYaw = yaw; FaceYaw(yaw); }
        if (Meshes.Build(model, model.Meshes) is not { } mesh) { SetStatus($"{caption}: no model"); return; }
        var aabb = mesh.GetAabb();
        var holder = new Node3D();
        // Stand the item on the floor, centred.
        holder.Position = new Vector3(-aabb.GetCenter().X, -aabb.Position.Y + 0.05f, -aabb.GetCenter().Z);
        holder.AddChild(ItemMesh = new MeshInstance3D { Mesh = mesh });
        _stage.AddChild(holder);
        float size = Mathf.Max(aabb.Size.X, Mathf.Max(aabb.Size.Y, aabb.Size.Z));
        // Aimed a little below the middle, so a tall boss's feet clear the caption under the stage.
        _lookY = 0.05f + aabb.Size.Y * 0.46f;
        _height = _lookY + size * 0.15f;
        // Fitted to the model's height and the circle it sweeps turning: flat, wide bosses (dragons) come closer.
        float aspect = Size.Y > 0 ? Size.X / Size.Y : 1f;
        _targetDistance = Mathf.Clamp(StageFraming.Distance(new System.Numerics.Vector3(aabb.Size.X, aabb.Size.Y, aabb.Size.Z), _camera.Fov, aspect, size * 2.4f),
            MinDistance, MaxDistance);
        _idleSpin = true;
        FadeIn();
        SetStatus(caption);
    }

    /// <summary>
    /// The one item (or boss) <see cref="ShowItem(PartModel, string, float?)"/> put on the stage, one surface per part
    /// mesh, in the part's own space; null once the stage shows something else. Effects are added beside it.
    /// </summary>
    public MeshInstance3D? ItemMesh { get; private set; }

    /// <summary>The lowest point of what is on the stage, in the stage's own space.</summary>
    float LowestPoint()
    {
        float low = float.MaxValue;
        foreach (var child in _stage.GetChildren())
        {
            if (child is not MeshInstance3D { Mesh: { } mesh } mi) continue;
            var box = mesh.GetAabb();
            for (int i = 0; i < 8; i++) low = Mathf.Min(low, (mi.Transform * box.GetEndpoint(i)).Y);
        }
        return low == float.MaxValue ? 0 : low;
    }

    void FadeIn()
    {
        Modulate = new Color(1, 1, 1, 0.35f);
        CreateTween().TweenProperty(this, "modulate", Colors.White, 0.25f);
    }
}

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
/// Drag (or the right stick) to turn, with a little inertia on release, scroll (or the triggers) to zoom, double-click
/// to reset. Without DS3 data it shows a plain mannequin and says why. A <see cref="Showcase"/> stage (the Bosses page,
/// the Codex) adds a studio light rig, a soft contact shadow, a fade-in, a "Summoning…" placeholder and a small hint.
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
    // Where double-click returns to: the framing of what is shown.
    float _homeDistance = DefaultDistance, _homeHeight = 1.05f, _homeLook = 1.0f, _minZoom = MinDistance;
    // Inertia: the turn speed while dragging, carried on after release. _calm: seconds since the viewer last touched it.
    float _velocity, _dragDelta, _spin, _calm = 99f;
    bool _showcase, _studio;
    DirectionalLight3D? _head;
    MeshInstance3D? _contact;
    Label? _hint, _pending;
    Tween? _pendingTween;
    int _pendingGeneration = -1;
    static bool _hintSeen;

    /// <summary>False for small stages (lobby seats, boss cards): no "drag to turn" line, ever.</summary>
    public bool ShowHint { get; set; } = true;

    /// <summary>Seconds after the viewer lets go before the idle turn starts again, and its speeds (radians a second).</summary>
    const float IdleResume = 4f, IdleSpeed = 0.35f, ShowcaseSpeed = 0.22f;

    static PartMeshes Meshes => CharacterAssets.Meshes;

    public override void _Ready()
    {
        // Not stretched: a stretched container renders at the layout's size, which at a UI scale above 1 (1080p is 1.2,
        // 1440p 1.6) is fewer pixels than the stage covers, and Godot refuses a manual size while stretch is on. The
        // viewport sits one node down, so the container neither draws nor sizes it; SizeViewport keeps it at the stage's
        // real on-screen pixels and _Draw lays it over the stage 1:1.
        Stretch = false;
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
        var holder = new Node { Name = "Stage" };
        AddChild(holder);
        holder.AddChild(_viewport);
        Resized += SizeViewport;
        FitScale.Changed += SizeViewport;
        SizeViewport();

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
            // Metal needs something to reflect: a soft studio sky, used for reflections only (the background stays
            // clear). Reflecting the clear colour, blades and plate armour came out near black.
            Sky = new Sky { SkyMaterial = StudioSky },
            ReflectedLightSource = Godot.Environment.ReflectionSource.Sky,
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
        // The rim and the fill cast shadows too: unshadowed, the rim lit the chest's edge through the arm in a white
        // streak, and the low fill lit the face inside closed helms (Black Knight Helm's mouth, bright in the opening).
        _rim = new DirectionalLight3D
        {
            LightColor = Colors.White, LightEnergy = 1.4f, ShadowEnabled = true, LightCullMask = 1,
            DirectionalShadowMode = DirectionalLight3D.ShadowMode.Orthogonal, ShadowBlur = 1.5f,
            RotationDegrees = new Vector3(-15, 150, 0),
        };
        _fill = new OmniLight3D
        {
            LightColor = Colors.White, LightEnergy = 0.5f, OmniRange = 3.5f, ShadowEnabled = true, ShadowBlur = 1.5f, LightCullMask = 1,
            Position = new Vector3(0.7f, 0.2f, 1.0f),
        };
        _viewport.AddChild(_key);
        _viewport.AddChild(_rim);
        _viewport.AddChild(_fill);

        // A floor that only shows the character's shadow, so the backdrop stays visible around it. It is on a layer of its
        // own that only the key light reaches: one shadow on the ground, not three.
        _viewport.AddChild(new MeshInstance3D
        {
            Layers = 2,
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
            // A caption of several lines grows upward from its foot, never down past the stage's bottom edge.
            GrowVertical = GrowDirection.Begin,
            MouseFilter = MouseFilterEnum.Ignore,
        };
        // Read over the model's legs or a bright floor: a soft dark edge round the letters.
        _status.AddThemeColorOverride("font_outline_color", new Color(0, 0, 0, 0.7f));
        _status.AddThemeConstantOverride("outline_size", 5);
        AddChild(_status);
        PlaceStatus();
        StatusInCorner = _statusInCorner;

        SetUpShowcase();
        ApplyMood(LauncherMood.Current, 0.01f);
        LauncherMood.Changed += OnMood;
    }

    /// <summary>
    /// A showcase stage (the Bosses page, the Codex): a soft light from the camera and more ambient so dark armour and
    /// creatures never read as black silhouettes, a stronger rim, a little bloom on what glows, a soft contact shadow
    /// under the model, a fade-in, a "Summoning…" placeholder while a model loads and a small hint until first touched.
    /// Set before the stage enters the tree (or any time after).
    /// </summary>
    public bool Showcase
    {
        get => _showcase;
        set
        {
            _showcase = value;
            if (IsNodeReady()) { SetUpShowcase(); ApplyMood(LauncherMood.Current, 0.3f); }
        }
    }

    /// <summary>
    /// How far a <see cref="Studio"/> stage turns the fire's key light toward white (the rim half as far): 0.7 for items.
    /// A character's skin is judged by it too: under near-white light DS3's default skin (145, 130, 120) read ashen grey
    /// on the Appearance page beside the same character's living tone on the Equipment page.
    /// </summary>
    public float StudioWhite { get; set; } = 0.7f;

    /// <summary>A studio look for items: the key and rim lights near white instead of the game's bonfire colours.</summary>
    public bool Studio
    {
        get => _studio;
        set
        {
            if (_studio == value) return;
            _studio = value;
            if (IsNodeReady()) ApplyMood(LauncherMood.Current, 0.4f);
        }
    }

    void SetUpShowcase()
    {
        if (!_showcase || _head != null) return;
        // A soft light from the camera fills whatever faces the viewer; the key still shapes and shadows.
        _head = new DirectionalLight3D { LightEnergy = 0.3f, LightSpecular = 0.3f, ShadowEnabled = false };
        _camera.AddChild(_head);
        _env.AmbientLightEnergy = 0.7f;
        // Bloom only on what glows (a Smelter Demon's seams, a catalyst's gem): lit armour stays under the threshold.
        _env.GlowEnabled = true;
        _env.GlowIntensity = 0.6f;
        _env.GlowBloom = 0f;
        _env.GlowHdrThreshold = 1.0f;

        _contact = new MeshInstance3D
        {
            Mesh = new PlaneMesh { Size = Vector2.One },
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            Position = new Vector3(0, 0.004f, 0),
            MaterialOverride = new ShaderMaterial { Shader = ContactShader },
            Visible = false,
        };
        _viewport.AddChild(_contact);

        _hint = new Label
        {
            Text = "Drag to turn  ·  scroll to zoom  ·  double-click to reset",
            // A sentence in the serif, not Cinzel capitals: as a caption it ran wider than a narrow stage and over the page's own title.
            ThemeTypeVariation = "DimLabel",
            HorizontalAlignment = HorizontalAlignment.Right,
            AnchorLeft = 0, AnchorRight = 1, AnchorTop = 0, AnchorBottom = 0,
            OffsetLeft = 16, OffsetRight = -16, OffsetTop = 12, OffsetBottom = 32,
            MouseFilter = MouseFilterEnum.Ignore,
            Modulate = new Color(1, 1, 1, 0.55f),
            Visible = ShowHint && !_hintSeen && Shell.Pad.PadInput.Device == Shell.Pad.InputDevice.Mouse,
        };
        AddChild(_hint);
        // The hint is for a mouse: it goes while a pad or the keyboard is in use (the prompt bar names their keys) and returns with the mouse.
        void SyncHint() { if (IsInstanceValid(_hint)) _hint.Visible = ShowHint && !_hintSeen && Shell.Pad.PadInput.Device == Shell.Pad.InputDevice.Mouse; }
        Shell.Pad.PadInput.DeviceChanged += SyncHint;
        TreeExiting += () => Shell.Pad.PadInput.DeviceChanged -= SyncHint;
        TreeEntered += () => { Shell.Pad.PadInput.DeviceChanged -= SyncHint; Shell.Pad.PadInput.DeviceChanged += SyncHint; SyncHint(); };

        _pending = new Label
        {
            Text = "Summoning…",
            ThemeTypeVariation = "ItalicLabel",
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            MouseFilter = MouseFilterEnum.Ignore,
            Visible = false,
        };
        _pending.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        AddChild(_pending);
    }

    /// <summary>The rendered stage's size in pixels (0 while it is not drawing).</summary>
    public int StagePixels => IsInstanceValid(_viewport) && _viewport.RenderTargetUpdateMode != SubViewport.UpdateMode.Disabled ? _viewport.Size.X * _viewport.Size.Y : 0;

    /// <summary>Saves the 3D stage alone (no pages over it) as a PNG (DSC_SCREENSHOT_3D).</summary>
    public void SaveStage(string path) => _viewport.GetTexture().GetImage().SavePng(path);

    // Screenshot runs hold the model at its starting view (a boss's view_yaw), so shots show what a visitor sees first.
    static readonly bool Still = System.Environment.GetEnvironmentVariable("DSC_SCREENSHOT") is { Length: > 0 };

    static ProceduralSkyMaterial? _studioSky;

    /// <summary>A neutral studio for reflections: a soft top, a bright horizon band, a grey floor, a small sun as a highlight.</summary>
    static ProceduralSkyMaterial StudioSky => _studioSky ??= new ProceduralSkyMaterial
    {
        SkyTopColor = new Color(0.42f, 0.41f, 0.40f),
        SkyHorizonColor = new Color(0.78f, 0.75f, 0.70f),
        SkyCurve = 0.12f,
        // A lit studio floor: a vertical blade seen from a little above reflects mostly the ground, and a dark one
        // left the Long Sword black.
        GroundHorizonColor = new Color(0.60f, 0.57f, 0.52f),
        GroundBottomColor = new Color(0.30f, 0.28f, 0.26f),
        GroundCurve = 0.05f,
        SunAngleMax = 12f,
        SunCurve = 0.08f,
        EnergyMultiplier = 1.0f,
    };

    static Shader? _contactShader;

    /// <summary>A round, soft shadow where the model meets the floor, darkest at the middle.</summary>
    static Shader ContactShader => _contactShader ??= new Shader
    {
        Code = """
            shader_type spatial;
            render_mode unshaded, blend_mix, depth_draw_never, cull_disabled, shadows_disabled;
            uniform float strength = 0.5;
            void fragment() {
                float r = length(UV - vec2(0.5)) * 2.0;
                ALBEDO = vec3(0.0);
                ALPHA = strength * pow(clamp(1.0 - r, 0.0, 1.0), 1.6);
            }
            """,
    };

    /// <summary>Lays the contact shadow under a model standing at the stage's middle, <paramref name="width"/> metres across.</summary>
    void SetContact(float width)
    {
        if (_contact == null) return;
        _contact.Scale = new Vector3(Mathf.Max(width, 0.01f), 1, Mathf.Max(width, 0.01f));
        _contact.Visible = width > 0;
    }

    /// <summary>
    /// Says a model is on its way: a showcase stage fades in a pulsing <paramref name="text"/> over the stage, only if
    /// nothing has been shown 200 ms later (quick loads show no placeholder at all); other stages put it in the caption.
    /// </summary>
    public async void ShowPending(string text = "Summoning…")
    {
        if (!_showcase || _pending == null) { SetStatus(text); return; }
        int generation = _generation;
        _pendingGeneration = generation;
        if (!IsInsideTree()) return;
        await ToSignal(GetTree().CreateTimer(0.2), SceneTreeTimer.SignalName.Timeout);
        if (!IsInsideTree() || _pendingGeneration != generation || _generation != generation) return;
        _pending.Text = text;
        _pending.Visible = true;
        _pending.Modulate = new Color(1, 1, 1, 0);
        _pendingTween?.Kill();
        _pendingTween = CreateTween().SetLoops().SetTrans(Tween.TransitionType.Sine).SetEase(Tween.EaseType.InOut);
        _pendingTween.TweenProperty(_pending, "modulate:a", 0.85f, 0.7f);
        _pendingTween.TweenProperty(_pending, "modulate:a", 0.3f, 0.7f);
    }

    void HidePending()
    {
        _pendingGeneration = -1;
        _pendingTween?.Kill();
        _pendingTween = null;
        if (_pending != null) _pending.Visible = false;
    }

    /// <summary>The viewer handled the stage: the idle turn pauses, and the hint goes for the rest of the session.</summary>
    void Touched()
    {
        _calm = 0;
        if (_hint is not { Visible: true } hint) return;
        _hintSeen = true;
        var t = CreateTween();
        t.TweenProperty(hint, "modulate:a", 0f, 0.4f);
        t.TweenCallback(Callable.From(() => hint.Visible = false));
    }

    public override void _ExitTree()
    {
        LauncherMood.Changed -= OnMood;
        FitScale.Changed -= SizeViewport;
    }

    /// <summary>
    /// Layout pixels the bonfire scene also renders above and below the view, so the scene carries on under the window's
    /// translucent top and bottom bars (Home; <see cref="Shell.StageBleed"/> draws them there). The camera widens to
    /// match, so the view itself frames exactly what it would without them.
    /// </summary>
    public float Bleed
    {
        get => _bleed;
        set
        {
            if (Mathf.IsEqualApprox(_bleed, value)) return;
            _bleed = value;
            SizeViewport();
        }
    }

    float _bleed;

    /// <summary>The bleed in use: only the bonfire scene carries on under the bars.</summary>
    public float StageBleed => _bonfire != null ? _bleed : 0;

    /// <summary>
    /// Where the model is framed, in this view's own coordinates; null frames it in the whole view. A page that lays the
    /// view over all of itself (the Equipment page: the character behind the slot tiles, never cut off at its pane's edges)
    /// gives the pane here: the camera frames the model in that rect exactly as a view of the pane's size would, and the
    /// rest of the view shows whatever reaches past it (a greatsword's tip, a raised arm, a close zoom).
    /// </summary>
    public Rect2? Frame
    {
        get => _frame;
        set
        {
            if (_frame == value) return;
            _frame = value;
            if (_status != null) PlaceStatus();
            UpdateCamera();
        }
    }

    Rect2? _frame;

    /// <summary>The frame in use: none while the bonfire scene is shown, or while the rect is empty.</summary>
    Rect2? ActiveFrame => _bonfire == null && _frame is { } f && f.Size.X >= 8 && f.Size.Y >= 8 ? f : null;

    /// <summary>The framed area's size: the frame's, or the whole view's.</summary>
    Vector2 FramedSize => ActiveFrame?.Size ?? Size;

    /// <summary>The rendered stage, <see cref="StageBleed"/> taller than the view at each end.</summary>
    public Texture2D StageTexture => _viewport.GetTexture();

    // The stage's size in screen pixels: layout size times the window's content scale (FitScale).
    void SizeViewport()
    {
        if (!IsInstanceValid(_viewport) || !IsInsideTree()) return;
        float f = GetTree().Root.ContentScaleFactor;
        var want = (Vector2I)((Size + new Vector2(0, 2 * StageBleed)) * Mathf.Max(f, 0.25f)).Round();
        want = new Vector2I(Math.Max(want.X, 2), Math.Max(want.Y, 2));
        if (_viewport.Size != want) _viewport.Size = want;
        if (_bonfire != null && _camera != null)
        {
            _camera.Fov = Widened(_bonfire.Framing.Fov);
            UpdateCamera();
        }
        QueueRedraw();
    }

    // The vertical field of view that shows the view's own height plus the bleed at each end at the same scale.
    float Widened(float fov) => StageBleed <= 0 || Size.Y <= 0 ? fov
        : Mathf.RadToDeg(2f * Mathf.Atan(Mathf.Tan(Mathf.DegToRad(fov * 0.5f)) * (Size.Y + 2 * StageBleed) / Size.Y));

    public override void _Draw()
    {
        if (StageBleed <= 0) { DrawTextureRect(_viewport.GetTexture(), new Rect2(Vector2.Zero, Size), false); return; }
        // The middle of the taller stage: the bleed above and below is drawn under the bars by StageBleed.
        var full = (Vector2)_viewport.Size;
        float k = full.Y / (Size.Y + 2 * StageBleed);
        DrawTextureRectRegion(_viewport.GetTexture(), new Rect2(Vector2.Zero, Size), new Rect2(0, StageBleed * k, full.X, Size.Y * k));
    }

    void OnMood(Mood mood) => Callable.From(() => ApplyMood(mood, 1f)).CallDeferred();

    public void ApplyMood(Mood mood, float seconds) => ApplyMood(mood.KeyColor, mood.RimColor, mood.AmbientColor, mood.Energy, seconds);

    /// <summary>Shows a character from a save, wearing what the save has equipped (for views other than the inventory).</summary>
    public void ShowCharacter(LoadedCharacter character)
    {
        var draft = new LoadoutDraft(character.Character, CharacterAssets.Rules);
        // DSC_BARE_HEAD=1 (screenshot runs checking faces): the helmet off here too, as on the Inventory page.
        if (DevHooks.Enabled && System.Environment.GetEnvironmentVariable("DSC_BARE_HEAD") == "1")
            draft.Unequip(new DSCollection.Launcher.Model.Inventory.EquipSlot(DSCollection.Launcher.Model.Inventory.SlotKind.Head, 0));
        // DSC_BARE_ALL=1 (screenshot runs checking skin, arms and hands): nothing worn or held.
        if (DevHooks.Enabled && System.Environment.GetEnvironmentVariable("DSC_BARE_ALL") == "1")
            foreach (var kind in new[] { DSCollection.Launcher.Model.Inventory.SlotKind.Head, DSCollection.Launcher.Model.Inventory.SlotKind.Chest,
                         DSCollection.Launcher.Model.Inventory.SlotKind.Hands, DSCollection.Launcher.Model.Inventory.SlotKind.Legs,
                         DSCollection.Launcher.Model.Inventory.SlotKind.RightHand, DSCollection.Launcher.Model.Inventory.SlotKind.LeftHand })
                for (int i = 0; i < 3; i++) draft.Unequip(new DSCollection.Launcher.Model.Inventory.EquipSlot(kind, i));
        ShowLoadout(draft);
    }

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
        var perfSw = System.Diagnostics.Stopwatch.StartNew();
        var pose = Pose;
        var body = Presentation;
        try
        {
            built = await Task.Run(async () =>
            {
                var b = await CharacterAssets.AssembleAsync(draft, pose, body).ConfigureAwait(false);
                // Its textures decoded here too, so ShowCharacter on the main thread only uploads them.
                if (b != null)
                    try { Meshes.Prepare(b.Parts.Select(p => (p.Model, p.Meshes))); }
                    catch (Exception ex) { GD.PushWarning($"Character textures not prepared ahead: {ex.Message}"); }
                return b;
            });
        }
        catch (Exception ex) { error = ex.Message; }
        if (generation != _generation || !IsInsideTree()) return;
        PerfProbe.Note($"view {Name} assemble (await) {draft.Game}", perfSw.Elapsed.TotalMilliseconds);
        if (built != null)
        {
            PerfProbe.Timed($"view {Name} ShowCharacter main thread ({built.Parts.Count} parts)", () => ShowCharacter(built));
            Hollowing.Apply(_stage, Presentation, Hollowing.Of(draft.Character));
        }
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
        SizeViewport();
        // At the fire, metal reflects the dark place, not a studio.
        _env.ReflectedLightSource = Godot.Environment.ReflectionSource.Bg;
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

    // DSC_STAGE_CAPTION=<line|line|line> (screenshots): that caption instead, to check a long one fits.
    public void SetStatus(string text) => _status.Text = DevHooks.Enabled && System.Environment.GetEnvironmentVariable("DSC_STAGE_CAPTION") is { Length: > 0 } forced ? forced.Replace('|', '\n') : text;

    /// <summary>
    /// Pixels the bottom caption is raised by, so it sits above controls a page lays over the stage's bottom edge (the
    /// showcase pages' "Read the lore" / "BROWSE THE SHOP") instead of under them.
    /// </summary>
    public float StatusLift
    {
        get => _statusLift;
        set
        {
            _statusLift = value;
            if (_status != null) PlaceStatus();
        }
    }
    float _statusLift;

    /// <summary>
    /// The bottom caption as a label in the stage's bottom right corner instead of centred under the model: for the
    /// showcase pages, whose button sits bottom left. Centred and raised over the button, the line ("5.7 m long")
    /// floated in the middle of the stage, across the model's feet.
    /// </summary>
    public bool StatusInCorner
    {
        get => _statusInCorner;
        set
        {
            _statusInCorner = value;
            if (_status == null) return;
            _status.HorizontalAlignment = value ? HorizontalAlignment.Right : HorizontalAlignment.Center;
            _status.VerticalAlignment = value ? VerticalAlignment.Bottom : VerticalAlignment.Top;
        }
    }
    bool _statusInCorner;

    void PlaceStatus()
    {
        // Under a frame the caption stays under the framed pane, not centred on the whole view.
        float left = 0, right = 0, foot = 0;
        if (_frame is { } f && f.Size.X >= 8 && f.Size.Y >= 8)
        {
            left = f.Position.X;
            right = f.End.X - Size.X;
            foot = f.End.Y - Size.Y;
        }
        _status.OffsetLeft = 16 + left;
        _status.OffsetRight = -16 + right;
        _status.OffsetTop = -54 - _statusLift + foot;
        _status.OffsetBottom = -12 - _statusLift + foot;
    }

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
        if (_studio)
        {
            key = key.Lerp(Colors.White, StudioWhite);
            rim = rim.Lerp(Colors.White, StudioWhite * 5f / 7f);
        }
        float rimBoost = _showcase ? 1.3f : 1f;
        if (_head != null)
        {
            _moodTween.TweenProperty(_head, "light_color", key.Lerp(Colors.White, 0.6f), seconds);
            _moodTween.TweenProperty(_head, "light_energy", 0.3f * energy, seconds);
        }
        _moodTween.TweenProperty(_key, "light_color", key, seconds);
        _moodTween.TweenProperty(_key, "light_energy", 1.7f * energy * _keyScale, seconds);
        // The fill only lifts the shadows, so it takes the mood's ambient colour and adds no tint of its own.
        _moodTween.TweenProperty(_fill, "light_color", ambient, seconds);
        _moodTween.TweenProperty(_rim, "light_color", rim, seconds);
        _moodTween.TweenProperty(_rim, "light_energy", 1.4f * energy * _rimScale * rimBoost, seconds);
        // In a hub the place's own ambient (BonfireScene's look) stays: the mood's replaced it after every re-frame.
        if (_bonfire?.InHub != true) _moodTween.TweenProperty(_env, "ambient_light_color", ambient, seconds);
    }

    public override void _GuiInput(InputEvent e)
    {
        switch (e)
        {
            case InputEventMouseButton { ButtonIndex: MouseButton.Left } b:
                _dragging = b.Pressed;
                if (b.Pressed) { _velocity = 0; _dragDelta = 0; Touched(); }
                if (b.DoubleClick) ResetCamera();
                AcceptEvent();
                break;
            case InputEventMouseButton { ButtonIndex: MouseButton.WheelUp, Pressed: true }:
                _targetDistance = Mathf.Clamp(_targetDistance * 0.9f, _minZoom, _maxZoom); Touched(); AcceptEvent();
                break;
            case InputEventMouseButton { ButtonIndex: MouseButton.WheelDown, Pressed: true }:
                _targetDistance = Mathf.Clamp(_targetDistance * 1.1f, _minZoom, _maxZoom); Touched(); AcceptEvent();
                break;
            case InputEventMouseMotion m when _dragging:
                _targetYaw += m.Relative.X * 0.01f;
                _dragDelta += m.Relative.X * 0.01f;
                _height = Mathf.Clamp(_height + m.Relative.Y * 0.004f, 0.3f, 1.8f);
                AcceptEvent();
                break;
        }
    }

    public override void _Process(double delta)
    {
        // The blank Images that model loaders decode textures into off the main thread are made here, on it.
        PartMeshes.RefillBlanks();
        // A hidden or collapsed page gives the viewport a size near zero, and Godot's SSAO and screen-space AA fail
        // on that every frame. Stop rendering while tiny; turn the effects on only once the stage is a real size.
        // A page that was shown and then left keeps its size: it stops rendering too while it is not visible, or every
        // stage ever opened (Home, Equipment, Appearance, Bosses, Merchants, ...) went on drawing, SSAO and shadows
        // included, behind the page in front.
        var size = Size;
        bool tiny = size.X < 8 || size.Y < 8 || !IsVisibleInTree();
        _viewport.RenderTargetUpdateMode = tiny ? SubViewport.UpdateMode.Disabled : SubViewport.UpdateMode.Always;
        bool big = size.X >= 64 && size.Y >= 64;
        if (_env.SsaoEnabled != big) _env.SsaoEnabled = big;
        var aa = big ? Viewport.ScreenSpaceAAEnum.Fxaa : Viewport.ScreenSpaceAAEnum.Disabled;
        if (_viewport.ScreenSpaceAA != aa) _viewport.ScreenSpaceAA = aa;
        if (tiny) return;

        // Ease the camera instead of snapping, so turning and zooming feel weighted.
        float dt = (float)delta;
        float k = 1f - Mathf.Exp(-10f * dt);
        _calm += dt;
        // A flick keeps turning after release and slows to a stop.
        if (_dragging)
        {
            _velocity = Mathf.Lerp(_velocity, Mathf.Clamp(_dragDelta / Mathf.Max(dt, 0.001f), -9f, 9f), 0.5f);
            _dragDelta = 0;
            _calm = 0;
        }
        else if (Mathf.Abs(_velocity) > 0.02f)
        {
            _targetYaw += _velocity * dt;
            _velocity *= Mathf.Exp(-3.2f * dt);
        }
        else _velocity = 0;
        // The idle turn pauses while the viewer handles the model and eases back in a few seconds after.
        float idle = _idleSpin && !_dragging && _calm > IdleResume && !Still ? (_showcase ? ShowcaseSpeed : IdleSpeed) : 0;
        _spin = Mathf.Lerp(_spin, idle, 1f - Mathf.Exp(-1.5f * dt));
        _targetYaw += _spin * dt;
        // Controller: right stick turns (left/right) and zooms (up/down) the view while it is on screen; the triggers
        // belong to the launcher's tabs.
        if (IsVisibleInTree() && Shell.Pad.PadGate.AnyPad)
        {
            float rx = Shell.Pad.PadGate.Axis(0, JoyAxis.RightX), ry = Shell.Pad.PadGate.Axis(0, JoyAxis.RightY);
            if (Mathf.Abs(rx) > 0.15f) { _targetYaw += rx * 2.6f * dt; Touched(); }
            if (Mathf.Abs(ry) > 0.15f) { _targetDistance = Mathf.Clamp(_targetDistance * (1f + ry * 0.9f * dt), _minZoom, _maxZoom); Touched(); }
        }
        _yaw = Mathf.Lerp(_yaw, _targetYaw, k);
        _distance = Mathf.Lerp(_distance, _targetDistance, k);
        UpdateCamera();
    }

    /// <summary>
    /// Automated item sweeps only (DSC_ITEM_SWEEP, <see cref="Dev.ItemSweep"/>): the camera set outright on
    /// <paramref name="focus"/> (character space, metres) from <paramref name="distance"/> metres, the character turned
    /// <paramref name="yawDegrees"/> (0 = face on).
    /// </summary>
    public void SweepCamera(System.Numerics.Vector3 focus, float distance, float yawDegrees)
    {
        // The stage is turned half round to face the camera: this puts the focus on the turntable's axis.
        _stage.Position = new Vector3(focus.X, 0, focus.Z);
        _height = _lookY = focus.Y;
        _minZoom = 0.05f;
        _distance = _targetDistance = distance;
        _velocity = _spin = 0;
        _idleSpin = false;
        FaceYaw(Mathf.DegToRad(yawDegrees));
    }

    /// <summary>Automated item sweeps: the bounds (character space) of the shown part with this role ("RightWeapon", "Chest"), or null.</summary>
    public Aabb? SweepBounds(string role)
    {
        var shown = _stage.GetChildren().OfType<MeshInstance3D>().Where(m => m.Name.ToString().StartsWith(role, StringComparison.Ordinal) && m.Mesh != null && !m.IsQueuedForDeletion()).ToList();
        if (shown.Count == 0) return null;
        var box = shown[0].Transform * shown[0].Mesh.GetAabb();
        foreach (var m in shown.Skip(1)) box = box.Merge(m.Transform * m.Mesh.GetAabb());
        return box;
    }

    /// <summary>Turns the stage to <paramref name="yaw"/> radians at once, without easing there.</summary>
    public void FaceYaw(float yaw)
    {
        _yaw = _targetYaw = yaw;
        UpdateCamera();
    }

    void ResetCamera()
    {
        // Back to the start by the short way round, not unwinding every turn the idle spin made.
        _targetYaw = _homeYaw + Mathf.Round((_yaw - _homeYaw) / Mathf.Tau) * Mathf.Tau;
        _velocity = 0;
        _targetDistance = _bonfire != null ? _bonfire.Framing.Distance : _homeDistance;
        _height = _bonfire != null ? _bonfire.Framing.Height : _homeHeight;
        _lookY = _bonfire != null ? _bonfire.Framing.Look : _homeLook;
        _camera.Fov = _bonfire != null ? Widened(_bonfire.Framing.Fov) : 32f;
    }

    /// <summary>Remembers the framing just set up as where double-click returns to.</summary>
    void SetHome()
    {
        _homeDistance = _targetDistance;
        _homeHeight = _height;
        _homeLook = _lookY;
    }

    void UpdateCamera()
    {
        if (_turntable == null) return;
        _turntable.Rotation = new Vector3(0, _yaw, 0);
        _camera.Position = new Vector3(0, _height, _distance);
        _camera.LookAt(new Vector3(0, Mathf.Lerp(_lookY, _height, 0.4f), 0));
        // A showcase sets the model a little above the middle, so its feet clear the caption under it.
        if (_showcase) _camera.VOffset = -0.1f * _distance * Mathf.Tan(Mathf.DegToRad(_camera.Fov * 0.5f));
        // Off-centre framing (Home's bonfire sits in the gap between the menu and the card): slide the view sideways.
        if (_bonfire != null && Size.Y > 0)
            _camera.HOffset = -(BonfireScene.FrameCentreX - 0.5f) * 2f * _distance * Mathf.Tan(Mathf.DegToRad(_camera.Fov * 0.5f)) * Size.X / (Size.Y + 2 * StageBleed);
        FrameCamera();
    }

    /// <summary>
    /// With a <see cref="Frame"/>: an off-axis lens, so the model is drawn at the same size and place as a view of the
    /// frame's size would draw it, and the whole view around the frame is drawn too. The camera's field of view stays the
    /// frame's (what the framing code reads); only the projection widens and shifts.
    /// </summary>
    void FrameCamera()
    {
        if (ActiveFrame is not { } f || Size.Y <= 0)
        {
            if (_camera.Projection != Camera3D.ProjectionType.Perspective) _camera.Projection = Camera3D.ProjectionType.Perspective;
            return;
        }
        // Near-plane units per layout pixel, from the frame's height and the field of view.
        float near = _camera.Near;
        float unit = 2f * near * Mathf.Tan(Mathf.DegToRad(_camera.Fov * 0.5f)) / f.Size.Y;
        var off = (Size * 0.5f - f.GetCenter()) * unit;
        _camera.Projection = Camera3D.ProjectionType.Frustum;
        _camera.Size = Size.Y * unit;
        _camera.FrustumOffset = new Vector2(off.X, -off.Y);
    }

    void Clear()
    {
        _maxZoom = MaxDistance;
        _minZoom = MinDistance;
        _homeYaw = 0;
        SetContact(0);
        ItemMesh = null;
        foreach (var child in _stage.GetChildren()) child.QueueFree();
    }

    /// <summary>
    /// No model to show (no game data, no character): the stage stays empty and the caption says why. An empty stage reads
    /// as intended; the grey stand-in figure it replaced looked unfinished.
    /// </summary>
    public void ShowMannequin(string why)
    {
        _generation++;
        Clear();
        _idleSpin = false;
        if (_hint != null) _hint.Visible = false;   // nothing to turn
        HidePending();
        // A showcase says why in the middle of its empty stage, quietly, where the model would stand; a caption
        // under nothing read as a leftover.
        if (_showcase && _pending != null && why.Length > 0)
        {
            SetStatus("");
            _pending.Text = why;
            _pending.Visible = true;
            _pending.Modulate = new Color(1, 1, 1, 0);
            _pendingTween = CreateTween();
            _pendingTween.TweenProperty(_pending, "modulate:a", 0.5f, Accessibility.Seconds(0.5f));
            return;
        }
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
        if (_bonfire == null) { _homeDistance = DefaultDistance; _homeHeight = 1.05f; _homeLook = 1.0f; }
        // DSC_DUMP_PARTS=1 (screenshot runs checking the body): every part, its meshes' materials and textures, on stdout.
        if (DevHooks.Enabled && System.Environment.GetEnvironmentVariable("DSC_DUMP_PARTS") == "1")
        {
            GD.Print($"[parts] {Name}: {character.Parts.Count} parts; skin {character.Look?.Skin}; hair {character.Look?.HairColor}; brow {character.Look?.BrowColor}; face map {character.Look?.FaceMap?.Length ?? 0}; notes: {string.Join(" | ", character.Notes)}");
            // DSC_DUMP_PARTS: the look's FaceGen colour map too (RGB8, ratio/2), beside the screenshot, for checking face colour detail.
            if (character.Look?.FaceMap is { } fm && System.Environment.GetEnvironmentVariable("DSC_SCREENSHOT") is { Length: > 0 } shotPath)
            {
                int side = (int)Math.Round(Math.Sqrt(fm.Length / 3.0));
                if (side * side * 3 == fm.Length)
                    Image.CreateFromData(side, side, false, Image.Format.Rgb8, fm).SavePng(System.IO.Path.ChangeExtension(shotPath, null) + $"-facemap-{Name.ToString().Replace("@", "")}.png");
            }
            foreach (var part in character.Parts)
                foreach (int i in part.VisibleMeshes)
                {
                    var pm = part.Model.Meshes[i];
                    var mat = pm.Material < part.Model.Materials.Count ? part.Model.Materials[pm.Material] : null;
                    GD.Print($"[parts]   {part.Role} {part.Model.Name} mesh {i} group {pm.MaskGroup} mat '{mat?.Name}' mtd '{mat?.Mtd}' albedo '{mat?.Albedo}' "
                        + $"(found {(mat?.Albedo is { } a && part.Model.Textures.ContainsKey(a))}) normal '{mat?.Normal}' refl '{mat?.Reflectance}' gloss '{mat?.Shininess}'");
                }
        }
        bool onDs3Body = BakedSkin.OnDs3Body(character.Parts);
        foreach (var part in character.Parts)
        {
            if (Meshes.Build(part.Model, part.Meshes, character.Look, onDs3Body) is not { } mesh) continue;
            _stage.AddChild(new MeshInstance3D { Name = part.Role, Mesh = mesh, Transform = PartMeshes.ToTransform(part.Transform) });
        }
        // At the bonfire, set the character down on the floor: its lowest point (a seated pose's hips or feet) at zero.
        if (_bonfire != null) _stage.Position = BonfireScene.SeatPosition with { Y = -LowestPoint() };
        // DSC_STAGE_FACE=1 (screenshot runs checking faces and skin): close on the character's head too.
        if (FaceShot && _bonfire == null)
        {
            _lookY = _height = 1.62f;
            _distance = _targetDistance = MinDistance;
            // DSC_STAGE_YAW (degrees) and DSC_STAGE_DISTANCE (metres): a 3/4 or closer look at the face's edges.
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            if (float.TryParse(System.Environment.GetEnvironmentVariable("DSC_STAGE_DISTANCE"), System.Globalization.NumberStyles.Float, inv, out float d) && d > 0.1f)
                _distance = _targetDistance = d;
            if (float.TryParse(System.Environment.GetEnvironmentVariable("DSC_STAGE_YAW"), System.Globalization.NumberStyles.Float, inv, out float yaw))
                FaceYaw(Mathf.DegToRad(yaw));
            // DSC_STAGE_LOOKY (metres): look at that height instead of the head (1.0 is about the hands at rest).
            if (float.TryParse(System.Environment.GetEnvironmentVariable("DSC_STAGE_LOOKY"), System.Globalization.NumberStyles.Float, inv, out float lookY) && lookY > 0)
                _lookY = _height = lookY;
        }
        FadeIn();
        // A showcase stage has its own hint at the top; the caption under the model would say it twice.
        // The build's notes (which piece came from which game, a part not found) are for the log, not the player.
        foreach (var note in character.Notes) GD.Print($"[stage] {note}");
        SetStatus(Caption ?? (_hint != null || Shell.Pad.PadInput.Device != Shell.Pad.InputDevice.Mouse ? "" : "Drag to turn · scroll to zoom · double-click to reset"));
        Shown?.Invoke();
    }
    /// <summary>A character has been put on the stage (after <see cref="ShowLoadout"/> or <see cref="ShowCharacter(AssembledCharacter)"/> built it).</summary>
    public event Action? Shown;


    /// <summary>A fixed caption for every character shown (the Appearance page's), in place of the stage's own notes.</summary>
    public string? Caption { get; set; }

    /// <summary>
    /// Shows assembled figures (a fight of armoured humans, a Codex NPC) centred and framed full length to fit them
    /// all, with room over the head; a showcase stage turns them slowly, starting face on.
    /// </summary>
    public void ShowFigures(AssembledCharacter figures, string caption)
    {
        ShowCharacter(figures);
        if (_showcase) { _idleSpin = true; FaceYaw(0); }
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
        // Fitted like a boss: full height with room above and below, and the sweep of outstretched weapons.
        float aspect = FramedSize.Y > 0 ? FramedSize.X / FramedSize.Y : 1f;
        _targetDistance = Mathf.Clamp(StageFraming.Distance(new System.Numerics.Vector3(aabb.Size.X, aabb.Size.Y, aabb.Size.Z), _camera.Fov, aspect, size * 2.4f),
            MinDistance, MaxDistance * 2f);
        // DSC_STAGE_FACE=1 (screenshot runs checking NPC faces): close on the head of a single figure instead.
        if (FaceShot && aabb.Size.Y < 2.6f)
        {
            _lookY = aabb.End.Y - 0.17f;
            _height = _lookY;
            _targetDistance = MinDistance;
        }
        if (!_showcase) _distance = _targetDistance;
        _maxZoom = Mathf.Max(MaxDistance, _targetDistance);
        SetHome();
        SetContact(Mathf.Max(0.8f, Mathf.Max(aabb.Size.X, aabb.Size.Z) * 1.3f));
        SetStatus(caption);
    }

    static readonly bool FaceShot = DevHooks.Enabled && System.Environment.GetEnvironmentVariable("DSC_STAGE_FACE") == "1";

    static Shader? _phantomShader;
    ShaderMaterial? _phantom;

    /// <summary>
    /// Draws what the stage shows as the phantom it is in game (an invader, a summon, a mad spirit): an added pass over
    /// every mesh with a rim in the phantom's edge colour, a faint body light and a slow shimmer, so face and gear still
    /// read. Off restores the plain model. Call after the model is shown.
    /// </summary>
    public void SetPhantomGlow(Color rim, Color tint, bool on)
    {
        _phantomShader ??= new Shader
        {
            Code = """
                shader_type spatial;
                render_mode blend_add, unshaded, depth_draw_never, cull_back;
                uniform vec3 rim_color : source_color = vec3(1.0, 0.0, 0.0);
                uniform vec3 tint_color : source_color = vec3(1.0, 0.0, 0.0);
                void fragment() {
                    float facing = clamp(dot(normalize(NORMAL), normalize(VIEW)), 0.0, 1.0);
                    float rim = pow(1.0 - facing, 2.2);
                    // A slow shimmer running up the body, as the game's phantoms flicker.
                    float shimmer = 0.85 + 0.15 * sin(TIME * 1.7 + (INV_VIEW_MATRIX * vec4(VERTEX, 1.0)).y * 5.0);
                    ALBEDO = (rim_color * rim * 1.3 + tint_color * 0.12) * shimmer;
                }
                """,
        };
        _phantom ??= new ShaderMaterial { Shader = _phantomShader };
        _phantom.SetShaderParameter("rim_color", rim);
        _phantom.SetShaderParameter("tint_color", tint);
        foreach (var mesh in _stage.FindChildren("*", nameof(MeshInstance3D), recursive: true, owned: false).OfType<MeshInstance3D>())
            if (!mesh.IsQueuedForDeletion()) mesh.MaterialOverlay = on ? _phantom : null;
    }

    /// <summary>Shows one item on its own, slowly turning, framed to its size (the item inspect view).</summary>
    /// <param name="startYaw">Where the turn starts, in radians (a boss's view_yaw); null carries on from the last.</param>
    /// <param name="frameAs">Frames the model as if its longest side were this many metres (at least its own), so a
    /// dagger stands smaller on the stage than a greatsword; null fills the stage.</param>
    /// <param name="focus">A part of the model to frame and turn about instead of the whole (in the model's space): the
    /// Nameless King on his dragon's neck, which would leave him a speck in the 48 m of dragon.</param>
    public void ShowItem(PartModel model, string caption, float? startYaw = null, float? frameAs = null, Aabb? focus = null)
    {
        _generation++;
        Clear();
        if (startYaw is { } yaw) { _homeYaw = yaw; FaceYaw(yaw); }
        if (Meshes.Build(model, model.Meshes) is not { } mesh) { SetStatus($"{caption}: no model"); return; }
        var aabb = mesh.GetAabb();
        var holder = new Node3D();
        // Stand the item on the floor, centred (on the focus, when there is one).
        var axis = (focus ?? aabb).GetCenter();
        holder.Position = new Vector3(-axis.X, -aabb.Position.Y + 0.05f, -axis.Z);
        holder.AddChild(ItemMesh = new MeshInstance3D { Mesh = mesh });
        _stage.AddChild(holder);
        var framed = focus ?? aabb;
        float size = Mathf.Max(framed.Size.X, Mathf.Max(framed.Size.Y, framed.Size.Z));
        float frame = Mathf.Max(size, frameAs ?? size);
        float grow = size > 0 ? frame / size : 1f;
        // Aimed a little below the middle, so a tall boss's feet clear the caption under the stage.
        _lookY = 0.05f + (focus is { } f ? f.GetCenter().Y - aabb.Position.Y : aabb.Size.Y * 0.46f);
        // A focus (a rider) is seen from above, over the body around it.
        _height = _lookY + frame * (focus != null ? 0.55f : 0.15f);
        // Fitted to the model's height and the circle it sweeps turning: flat, wide bosses (dragons) come closer.
        float aspect = FramedSize.Y > 0 ? FramedSize.X / FramedSize.Y : 1f;
        _minZoom = Mathf.Clamp(size * 0.45f, 0.25f, MinDistance);
        _targetDistance = Mathf.Clamp(StageFraming.Distance(new System.Numerics.Vector3(framed.Size.X, framed.Size.Y, framed.Size.Z) * grow, _camera.Fov, aspect, frame * 2.4f),
            _minZoom, MaxDistance);
        // StageFraming leaves room for any model; a showcase can stand a little closer and let it fill the stage.
        if (_showcase) _targetDistance = Mathf.Max(_minZoom, _targetDistance * 0.88f);
        SetHome();
        SetContact(Mathf.Max(aabb.Size.X, aabb.Size.Z) * 1.25f);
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

    Tween? _fade;

    void FadeIn()
    {
        if (_hint != null && ShowHint && !_hintSeen && Shell.Pad.PadInput.Device == Shell.Pad.InputDevice.Mouse) { _hint.Visible = true; _hint.Modulate = new Color(1, 1, 1, 0.55f); }
        HidePending();
        _fade?.Kill();
        if (!_showcase)
        {
            Modulate = new Color(1, 1, 1, 0.35f);
            _fade = CreateTween();
            _fade.TweenProperty(this, "modulate", Colors.White, 0.25f);
            return;
        }
        // Rises into view: from nothing and a touch smaller, growing from its feet.
        Modulate = new Color(1, 1, 1, 0);
        _turntable.Scale = Vector3.One * 0.94f;
        _fade = CreateTween().SetParallel().SetTrans(Tween.TransitionType.Cubic).SetEase(Tween.EaseType.Out);
        _fade.TweenProperty(this, "modulate", Colors.White, 0.45f);
        _fade.TweenProperty(_turntable, "scale", Vector3.One, 0.6f);
    }
}

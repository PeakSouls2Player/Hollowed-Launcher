using DSCollection.Core.Model;
using DSCollection.Launcher.Model;
using DSCollection.Launcher.Model.Hubs;
using DSCollection.Launcher.UI.Render;
using Godot;

namespace DSCollection.Launcher.UI.Shell;

/// <summary>
/// Home's resting place: a bonfire (an ash mound with bones, the coiled sword, a living fire, embers rising) for the
/// character to sit at. It sits inside CharacterView's turntable, so dragging turns the fire and the character
/// together. The fire is the scene's main light and flickers; the coiled sword glows where it meets the embers.
/// When the world's hub can be read from the player's own unpacked game data (DS3: Firelink Shrine), the real map and
/// its bonfire are placed around the fire instead of the drawn mound and ground (<see cref="ShowHubAsync"/>).
/// </summary>
public partial class BonfireScene : Node3D
{
    /// <summary>The fire's place on the floor, in front of and to the left of the seated character as the camera sees it.</summary>
    public static readonly Vector3 FirePosition = new(-0.46f, 0, 0.26f);

    /// <summary>Where the seated character's root goes: 1.1 m from the fire, so the sitting feet (0.55 m ahead of the root) stay clear of the ash.</summary>
    public static readonly Vector3 SeatPosition = new(0.54f, 0, -0.2f);

    /// <summary>The character's turn about Y so that it faces the fire (characters face -Z in their own space).</summary>
    public static float SeatYaw
    {
        get
        {
            var d = (FirePosition - SeatPosition).Normalized();
            return Mathf.Atan2(-d.X, -d.Z);
        }
    }

    /// <summary>Camera framing for this scene: eye height, distance and the height it looks at.</summary>
    public const float CameraHeight = 1.0f, CameraDistance = 4.0f, LookHeight = 0.42f;

    /// <summary>Where across the view the scene is centred: Home's gap between the world menu and the character card.</summary>
    public const float FrameCentreX = 0.555f;

    static readonly Color FireColor = new("ff9a4a");
    const float LightEnergy = 1.5f, LightHeight = 0.55f;
    float _lightEnergy = LightEnergy;

    OmniLight3D _light = null!, _bounce = null!;
    // The hub's daylight (Majula's sunset, the shrines' grey sky); off with the drawn bonfire.
    DirectionalLight3D _sky = null!;
    Node3D _fire = null!, _drawn = null!;
    readonly Dictionary<Game, Node3D> _hubs = new();
    Game? _wantedHub;

    /// <summary>Whether a real hub is shown (rather than the drawn bonfire).</summary>
    public bool InHub { get; private set; }

    /// <summary>The camera's eye height, distance, look height and vertical field of view for what is shown now.</summary>
    public (float Height, float Distance, float Look, float Fov) Framing { get; private set; } = (CameraHeight, CameraDistance, LookHeight, 32f);

    /// <summary>Raised when the scene switches between the drawn bonfire and a hub (the view re-frames and re-lights).</summary>
    public event Action? FramingChanged;


    static IReadOnlyList<string> _ds3Dirs = [], _ds2Dirs = [], _dsrDirs = [];
    static readonly Dictionary<Game, Task<HubMap?>> Loads = new();

    /// <summary>Where the hubs are read from (the unpacked DS3 data folders). Call once at startup.</summary>
    public static void Configure(LauncherSettings settings)
    {
        _ds3Dirs = settings.ResolveDs3DataDirs();
        _ds2Dirs = settings.ResolveDs2DataDirs();
        _dsrDirs = settings.ResolveDsrDataDirs();
    }

    /// <summary>The hub drawn for a world, if one is known for it.</summary>
    /// DSC_HUBS=0 turns them off (the plain bonfire on black).
    static HubSpec? SpecFor(Game game) => System.Environment.GetEnvironmentVariable("DSC_HUBS") == "0" ? null : game switch
    {
        Game.Ds3 => HubMaps.Ds3Firelink,
        Game.Ds2 => HubMaps.Ds2Majula,
        Game.Dsr => HubMaps.DsrFirelink,
        _ => null,
    };

    /// <summary>Starts reading a world's hub in the background (once; later calls share the result).</summary>
    public static Task<HubMap?> Load(Game game)
    {
        if (Loads.TryGetValue(game, out var task)) return task;
        var spec = SpecFor(game);
        var dirs = game switch { Game.Ds2 => _ds2Dirs, Game.Dsr => _dsrDirs, _ => _ds3Dirs };
        task = spec == null || dirs.Count == 0
            ? Task.FromResult<HubMap?>(null)
            : Task.Run(() =>
            {
                try
                {
                    return game switch
                    {
                        Game.Ds2 => HubMaps.LoadDs2(dirs, spec),
                        Game.Dsr => HubMaps.LoadDsr(dirs, spec),
                        _ => HubMaps.LoadDs3(dirs, spec),
                    };
                }
                catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
                {
                    GD.PushWarning($"Hub {spec.Title}: {ex.Message}");
                    return null;
                }
            });
        return Loads[game] = task;
    }
    readonly FastNoiseLite _noise = new() { NoiseType = FastNoiseLite.NoiseTypeEnum.Simplex, Frequency = 1f };
    float _time;

    public override void _Ready()
    {
        var fire = _fire = new Node3D { Position = FirePosition };
        AddChild(fire);

        // The drawn bonfire and ground, shown until (or unless) a real hub replaces them.
        _drawn = new Node3D();
        fire.AddChild(_drawn);
        var ground = Ground();
        ground.Position -= FirePosition;
        _drawn.AddChild(ground);
        _drawn.AddChild(LightPool());
        _drawn.AddChild(AshMound());
        foreach (var bone in Bones()) _drawn.AddChild(bone);
        _drawn.AddChild(CoiledSword());
        foreach (var flame in Flames()) fire.AddChild(flame);
        fire.AddChild(Embers());

        _light = new OmniLight3D
        {
            LightColor = FireColor, LightEnergy = LightEnergy, OmniRange = 5f, OmniAttenuation = 1.1f,
            ShadowEnabled = true, ShadowBlur = 2f, Position = new Vector3(0, LightHeight, 0),
        };
        fire.AddChild(_light);
        // A low second light so the fire also lights the floor and the underside of the character.
        _bounce = new OmniLight3D
        {
            LightColor = new Color("ff7a30"), LightEnergy = 0.6f, OmniRange = 2.2f, Position = new Vector3(0, 0.08f, 0),
        };
        fire.AddChild(_bounce);
        _sky = new DirectionalLight3D { Visible = false, ShadowEnabled = true, DirectionalShadowMaxDistance = 40f };
        AddChild(_sky);
    }

    /// <summary>How a world's hub is seen and lit.</summary>
    /// <param name="Yaw">The hub's turn about the bonfire, choosing what is behind the fire (degrees).</param>
    /// <param name="Seat">Distance from the seated character to the bonfire's centre (DS3's bowl is wide).</param>
    /// <param name="Contrast">The area's tone correction (DS1 ToneCorrectBank), with <paramref name="Saturation"/>.</param>
    /// <param name="Fov">The camera's vertical field of view; with <paramref name="CamHeight"/> and <paramref name="CamDistance"/>
    /// it decides how much of the place shows above the fire.</param>
    /// <param name="Dol">DS3's baked DOL light (<see cref="DolLook"/>); null for hubs lit another way.</param>
    /// <param name="FireAttenuation">How fast the fire's light falls off across the hub (higher: a tighter pool).</param>
    readonly record struct HubLook(float Yaw, float Seat, Color Ambient, float AmbientEnergy, Color Fog, float FogDensity,
        Color Sun, float SunEnergy, Vector3 SunAngles, float FireEnergy, float Contrast = 1f, float Saturation = 1f,
        float Fov = 32f, float CamHeight = 2.3f, float CamDistance = 8.5f, float CamLook = 0.9f,
        DolLook? Dol = null, float FireAttenuation = 1.4f);

    /// <summary>
    /// How DS3's baked DOL maps are drawn in a hub: <paramref name="Weights"/> = sun map, bounce map and the scene's own
    /// lamps (the fire) on the stone; the sun map raised to <paramref name="Curve"/> (above 1: lit patches stay, the
    /// rest falls dark) and tinted <paramref name="SunTint"/>, the bounce tinted <paramref name="BounceTint"/>.
    /// </summary>
    readonly record struct DolLook(Vector3 Weights, Color SunTint, Color BounceTint, float Curve);

    static HubLook LookOf(Game game) => game switch
    {
        // Majula: the game's own baked light and sky; the sun and ambient only light what has no baked light (the
        // rocks round the fire, the character). The view looks out past the cliffs to the sunset sky.
        // A wider, lower view than the others, as the game's own camera sees it: the obelisk on its steps stands over the fire.
        // The sun and ambient are kept low and warm so the rocks and grass the game left unbaked sit with their baked
        // neighbours (at 2.2 and a pale ambient they stood out white).
        Game.Ds2 => new(215f, 1.25f, new Color("6a4a30"), 0.7f, new Color("b07a48"), 0.0006f, new Color("ffb466"), 1.6f, new Vector3(-12, 120, 0), 2.2f,
            Fov: 50f, CamHeight: 1.1f, CamDistance: 5.5f, CamLook: 1.5f),
        // DSR's Firelink: grey overcast daylight. Its draw params (a10 LightBank/FogBank/ToneCorrectBank row 20: white
        // sun at 1.5, white-cyan ambient at 0.4, grey-teal mist by 70 m, contrast 1.15, saturation 1.2) taken as they
        // are drew a dark teal night here, since the game brightens them with its own exposure: the sun and ambient are
        // raised, and the mist is a pale grey-green, thinner and no longer graded up.
        Game.Dsr => new(0f, 1.25f, new Color(245 / 255f, 1f, 1f), 1.2f, new Color(0.58f, 0.62f, 0.6f), 0.006f, Colors.White, 2.6f, new Vector3(-40, -75, 0), 2.6f, 1.05f),
        // DS3's Firelink: a dark hall of cold stone round a pale ash floor, lit by its fire. The baked DOL light does
        // most of the work, as in the game: the bounce map (cold blue-grey, from the roof and windows) lights the ash and
        // stone evenly, the sun map adds the brighter patches under the broken roof, and the fire is a warm pool round
        // the bowl that falls off within a few metres. A thin blue-grey haze (not a wall of fog) keeps the far arches and
        // the cliffs outside readable. The old look (dense dark fog, the bounce at a quarter, the fire reaching across
        // the hall) drew a murky brown room.
        _ => new(0f, 2.3f, new Color("303a48"), 0.6f, new Color("2a3240"), 0.008f, new Color("aab8cc"), 0.6f, new Vector3(-55, -30, 0), 4f,
            Contrast: 1.16f, Saturation: 1.05f, FireAttenuation: 2.6f,
            Dol: new DolLook(new Vector3(1.6f, 0.9f, 0.8f), new Color("a0b8ff"), new Color("9fb0cc"), 1.6f)),
    };

    /// <summary>
    /// DSC_HUB_LOOK=key=value;... overrides parts of the shown hub's look for tuning against the game: ambient, ambientE,
    /// fog, fogD, sun, sunE, fire, fireAtt, contrast, sat, dol (x/y/z), dolSun, dolBounce, curve. Colours are hex.
    /// </summary>
    static HubLook Tuned(HubLook look)
    {
        var spec = System.Environment.GetEnvironmentVariable("DSC_HUB_LOOK");
        var dol = look.Dol ?? new DolLook(PartMeshes.DolWeights, Colors.White, Colors.White, 1f);
        if (PartMeshes.DolOverride is { } w) dol = dol with { Weights = w };
        if (!string.IsNullOrWhiteSpace(spec))
        {
            static float F(string v) => float.Parse(v, System.Globalization.CultureInfo.InvariantCulture);
            foreach (var pair in spec.Split(';', StringSplitOptions.RemoveEmptyEntries))
            {
                var kv = pair.Split('=', 2);
                if (kv.Length != 2) continue;
                string k = kv[0].Trim(), v = kv[1].Trim();
                look = k switch
                {
                    "ambient" => look with { Ambient = new Color(v) },
                    "ambientE" => look with { AmbientEnergy = F(v) },
                    "fog" => look with { Fog = new Color(v) },
                    "fogD" => look with { FogDensity = F(v) },
                    "sun" => look with { Sun = new Color(v) },
                    "sunE" => look with { SunEnergy = F(v) },
                    "fire" => look with { FireEnergy = F(v) },
                    "fireAtt" => look with { FireAttenuation = F(v) },
                    "contrast" => look with { Contrast = F(v) },
                    "sat" => look with { Saturation = F(v) },
                    _ => look,
                };
                dol = k switch
                {
                    "dol" when v.Split('/') is { Length: 3 } d => dol with { Weights = new Vector3(F(d[0]), F(d[1]), F(d[2])) },
                    "dolSun" => dol with { SunTint = new Color(v) },
                    "dolBounce" => dol with { BounceTint = new Color(v) },
                    "curve" => dol with { Curve = F(v) },
                    _ => dol,
                };
            }
        }
        return look.Dol != null || PartMeshes.DolOverride != null || !string.IsNullOrWhiteSpace(spec) ? look with { Dol = dol } : look;
    }

    readonly HashSet<Game> _dolApplied = new();

    /// <summary>
    /// Puts the look's DOL light on the hub's baked pieces (once per hub; the hub's cached materials carry the defaults).
    /// </summary>
    void ApplyDol(Game game, Node3D hub, DolLook? dol)
    {
        if (dol is not { } d || !_dolApplied.Add(game)) return;
        var seen = new HashSet<ShaderMaterial>();
        foreach (var mi in hub.FindChildren("*", "MeshInstance3D", true, false).OfType<MeshInstance3D>())
        {
            if (mi.Mesh is not { } mesh) continue;
            for (int s = 0; s < mesh.GetSurfaceCount(); s++)
            {
                if (mesh.SurfaceGetMaterial(s) is not ShaderMaterial sm || !seen.Add(sm) || !sm.GetShaderParameter("has_dol").AsBool()) continue;
                sm.SetShaderParameter("dol_weights", d.Weights);
                sm.SetShaderParameter("dol_sun_tint", new Vector3(d.SunTint.R, d.SunTint.G, d.SunTint.B));
                sm.SetShaderParameter("dol_bounce_tint", new Vector3(d.BounceTint.R, d.BounceTint.G, d.BounceTint.B));
                sm.SetShaderParameter("dol_curve", d.Curve);
            }
        }
    }

    public override void _Process(double delta)
    {
        _time += (float)delta;
        // Two speeds of noise: the fire's slow breathing and its quick licks.
        float slow = _noise.GetNoise1D(_time * 1.3f), quick = _noise.GetNoise1D(100 + _time * 9f);
        float flicker = 0.84f + 0.12f * slow + 0.07f * quick;
        _light.LightEnergy = _lightEnergy * flicker;
        _bounce.LightEnergy = 0.6f * flicker;
        _light.Position = new Vector3(0.025f * _noise.GetNoise1D(200 + _time * 3f), LightHeight + 0.03f * quick, 0.025f * _noise.GetNoise1D(300 + _time * 3f));
    }

    /// <summary>The camera's view into a hub: the hub is turned by this about the bonfire (degrees).</summary>
    static float ViewYaw(Game game) =>
        float.TryParse(System.Environment.GetEnvironmentVariable("DSC_HUB_YAW"), out var y) ? y : LookOf(game).Yaw;

    /// <summary>
    /// Shows <paramref name="game"/>'s hub round the fire, reading and building it the first time (the build is spread
    /// over frames so the launcher keeps moving). Worlds without a hub, or without game data, keep the drawn bonfire.
    /// Returns once the scene shows what was asked for, or a newer call took over.
    /// </summary>
    public async Task ShowHubAsync(Game game)
    {
        _wantedHub = game;
        if (!_hubs.ContainsKey(game))
        {
            await EnsureHub(game);
            if (_wantedHub != game || !IsInsideTree()) return;
        }
        foreach (var (g, node) in _hubs) node.Visible = g == game;
        bool real = _hubs.ContainsKey(game);
        _drawn.Visible = !real;
        // The fire moves back along the same line so the seated character clears the bowl; it lights a whole room.
        var look = Tuned(LookOf(game));
        if (real) ApplyDol(game, _hubs[game], look.Dol);
        var toFire = (FirePosition - SeatPosition) with { Y = 0 };
        _fire.Position = real ? SeatPosition + toFire.Normalized() * look.Seat : FirePosition;
        _light.OmniRange = real ? 20f : 5f;
        _light.OmniAttenuation = real ? look.FireAttenuation : 1.1f;
        _lightEnergy = real ? look.FireEnergy : LightEnergy;
        _sky.Visible = real;
        _sky.LightColor = look.Sun;
        _sky.LightEnergy = look.SunEnergy;
        _sky.RotationDegrees = look.SunAngles;
        if (GetViewport()?.GetChildren().OfType<WorldEnvironment>().FirstOrDefault()?.Environment is { } env)
        {
            // The world's own light, so every texture reads, with haze for depth.
            env.AmbientLightSource = real ? Godot.Environment.AmbientSource.Color : env.AmbientLightSource;
            if (real) env.AmbientLightColor = look.Ambient;
            env.AmbientLightEnergy = real ? look.AmbientEnergy : 0.45f;
            env.FogEnabled = real;
            env.FogLightColor = look.Fog;
            env.FogDensity = look.FogDensity;
            // Contact shadows in corners and under stones (Forward+ only; ignored elsewhere).
            env.SsaoEnabled = real;
            env.SsaoRadius = 1.2f;
            env.SsaoIntensity = 1.6f;
            env.AdjustmentEnabled = real && (look.Contrast != 1f || look.Saturation != 1f);
            env.AdjustmentContrast = look.Contrast;
            env.AdjustmentSaturation = look.Saturation;
        }
        var framing = real ? (look.CamHeight, look.CamDistance, look.CamLook, look.Fov) : (CameraHeight, CameraDistance, LookHeight, 32f);
        // DSC_HUB_FRAMING=height,distance,look,fov tries another view.
        if (real && System.Environment.GetEnvironmentVariable("DSC_HUB_FRAMING")?.Split(',').Select(v => float.Parse(v, System.Globalization.CultureInfo.InvariantCulture)).ToArray() is { Length: 4 } f)
            framing = (f[0], f[1], f[2], f[3]);
        if (InHub != real || Framing != framing)
        {
            Framing = framing;
            InHub = real;
            FramingChanged?.Invoke();
        }
    }

    readonly Dictionary<Game, Task> _hubBuilds = new();
    readonly Dictionary<Game, Task> _hubSaves = new();

    /// <summary>
    /// Gets a world's hub ready round the fire while it stays hidden, so the drawn bonfire and the character keep the
    /// stage until the swap. Done at once for a world without a hub or game data.
    /// </summary>
    public Task ReadyHubAsync(Game game) => SpecFor(game) == null ? Task.CompletedTask : EnsureHub(game);

    /// <summary>
    /// Puts a world's hub (hidden) round the fire: from its cache when there is one, else read and built, then cached.
    /// Once per world; a second call waits on the first. Nothing happens for a world without a hub or game data.
    /// </summary>
    Task EnsureHub(Game game)
    {
        if (_hubBuilds.TryGetValue(game, out var running)) return running;
        return _hubBuilds[game] = BuildOrRestore(game);
    }

    async Task BuildOrRestore(Game game)
    {
        ulong t0 = Time.GetTicksMsec();
        if (await CachedScene(game) is { } packed && IsInsideTree() && packed.Instantiate() is Node3D cached)
        {
            AddHub(game, cached);
            GD.Print($"Hub {game}: shown from the cache in {Time.GetTicksMsec() - t0} ms");
            return;
        }
        var map = await Load(game);
        if (map == null || map.Pieces.Count == 0 || !IsInsideTree()) return;
        var content = new Node3D { Name = "Content" };
        AddHub(game, content);
        t0 = Time.GetTicksMsec();
        await BuildHub(content, map, game);
        if (!IsInsideTree()) return;
        GD.Print($"Hub {map.Name}: {map.Pieces.Count} pieces built in {Time.GetTicksMsec() - t0} ms");
        // Saved after the hub is shown, not before: the first start shows Firelink as soon as it is built.
        _hubSaves[game] = SaveCacheAsync(game, content);
    }

    void AddHub(Game game, Node3D content)
    {
        var node = new Node3D { Name = $"Hub_{game}", Visible = false, RotationDegrees = new Vector3(0, ViewYaw(game), 0) };
        node.AddChild(content);
        _fire.AddChild(node);
        _hubs[game] = node;
    }

    /// <summary>
    /// After the shown world's hub is up: the other worlds' hubs get ready one by one in the background (from their
    /// caches, or built and cached), so switching worlds on Home is instant.
    /// </summary>
    public async Task PrepareOtherHubsAsync(Game shown)
    {
        // Screenshot runs show one world and quit; building the others would only slow them down.
        if (System.Environment.GetEnvironmentVariable("DSC_SCREENSHOT") is { Length: > 0 }) return;
        foreach (var game in new[] { Game.Ds3, Game.Ds2, Game.Dsr })
        {
            if (game == shown || SpecFor(game) == null) continue;
            // One hub at a time: the shown world's cache is written before the next build starts.
            foreach (var save in _hubSaves.Values.ToList()) await save;
            if (!await Prepare(game) || !IsInsideTree()) continue;
            await EnsureHub(game);
            if (!IsInsideTree()) return;
        }
    }

    // The games brighten their baked light with their own exposure and grading; this matches it on our tonemapping.
    static float BakedGain => float.TryParse(System.Environment.GetEnvironmentVariable("DSC_BAKED_GAIN"), System.Globalization.CultureInfo.InvariantCulture, out var g) ? g : 2.0f;

    // DSC_HUB_HIDE=m1604,kumo_04_d leaves out those models, or meshes with those textures (finding a stray piece).
    static readonly string[] HubHide = (System.Environment.GetEnvironmentVariable("DSC_HUB_HIDE") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries);
    static bool HiddenForDebug(string model, string albedo) =>
        HubHide.Any(h => h.Equals(model, StringComparison.OrdinalIgnoreCase) || h.Equals(albedo, StringComparison.OrdinalIgnoreCase));

    async Task BuildHub(Node3D root, HubMap map, Game game)
    {
        var meshes = new Dictionary<Model.Models.PartModel, ArrayMesh?>();
        // DSC_HUB_DUMP: how each model's meshes were built (map materials or lit like the character), for HubDump.
        var built = new Dictionary<Model.Models.PartModel, (bool Map, HashSet<Model.Models.PartMesh> Drawn)>();
        // The bonfire's ash is lit like the ground it lies on: the baked light read off the ground round it (off the main thread).
        var groundSpots = await Task.Run(() => GroundSpots(map));
        if (!IsInsideTree()) return;
        var groundLight = GroundLightOf(groundSpots);
        CharacterAssets.Meshes.ForgetTexels();
        var started = Time.GetTicksMsec();
        foreach (var piece in map.Pieces)
        {
            if (IsBonfire(piece))
            {
                // The ash (mound, skirt, decal, bones) in the map shader with the ground's light; the sword lit as an object.
                var parts = piece.Model.Meshes.Where(m => m.Material < piece.Model.Materials.Count && piece.Model.Materials[m.Material].Albedo != null).ToList();
                var ash = parts.Where(m => HubGround.IsAsh(m)).ToList();
                var rest = parts.Where(m => !HubGround.IsAsh(m)).ToList();
                if (HubDump.Enabled) built[piece.Model] = (true, new HashSet<Model.Models.PartMesh>(parts, ReferenceEqualityComparer.Instance));
                foreach (var part in new[] { ash.Count > 0 ? CharacterAssets.Meshes.BuildMap(piece.Model, ash, false, BakedGain, groundLight) : null,
                                              rest.Count > 0 ? CharacterAssets.Meshes.Build(piece.Model, rest) : null })
                    if (part != null) root.AddChild(new MeshInstance3D { Mesh = part, Transform = PartMeshes.ToTransform(piece.Transform) });
                foreach (var m in rest) if (PartMeshes.DrawnLog is { } log) lock (log) log[(piece.Model, m)] = new HubDump.Drawn("character-lit", false);
                continue;
            }
            // Meshes without a texture are the map's helper geometry (shadow casters, occluders): not drawn.
            if (!meshes.TryGetValue(piece.Model, out var mesh))
            {
                var drawn = piece.Model.Meshes.Where(m => m.Material < piece.Model.Materials.Count && piece.Model.Materials[m.Material].Albedo != null
                    && !HiddenForDebug(piece.Model.Name, piece.Model.Materials[m.Material].Albedo!)).ToList();
                // Pieces with the game's baked light, and the sky, sea and distant views, are drawn the game's way;
                // the rest (objects) are lit by the scene like the character.
                bool baked = piece.Model.Materials.Any(m => m.Lightmap != null)
                    // Pieces painting two textures by vertex alpha (DS1's M[DB][M]: Firelink's tree trunks and walls fading
                    // into the ground) need the map shader's blend even without baked light.
                    || piece.Model.Materials.Any(m => m.Albedo2 != null) && piece.Model.Meshes.Any(m => m.Colors != null)
                    // DS1's light shafts and mist cards: soft unlit layers (PartMeshes.IsEffect).
                    || piece.Model.Materials.Any(m => PartMeshes.IsEffect(m.MtdFile));
                if (HubDump.Enabled) built[piece.Model] = (baked || piece.Far, new HashSet<Model.Models.PartMesh>(drawn, ReferenceEqualityComparer.Instance));
                meshes[piece.Model] = mesh = baked || piece.Far
                    ? CharacterAssets.Meshes.BuildMap(piece.Model, drawn, piece.Far, BakedGain)
                    : CharacterAssets.Meshes.Build(piece.Model, drawn);
            }
            if (mesh != null)
                root.AddChild(new MeshInstance3D
                {
                    Mesh = mesh, Transform = PartMeshes.ToTransform(piece.Transform),
                    CastShadow = piece.Far || piece.Model.Materials.All(m => PartMeshes.IsEffect(m.MtdFile))
                        ? GeometryInstance3D.ShadowCastingSetting.Off : GeometryInstance3D.ShadowCastingSetting.On,
                    // The sky dome and the sea reach thousands of metres; never culled by the camera's range.
                    ExtraCullMargin = piece.Far ? 16384f : 0f,
                });
            // Keep each frame short: building meshes and decoding textures happens here, on the main thread.
            if (Time.GetTicksMsec() - started > 12)
            {
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                if (!IsInsideTree()) return;
                started = Time.GetTicksMsec();
            }
        }
        if (!HubDump.Enabled) return;
        try
        {
            HubDump.Write(game.ToString().ToLowerInvariant(), map, (model, m) =>
            {
                if (!built.TryGetValue(model, out var b) || !b.Drawn.Contains(m)) return null;
                if (!b.Map) return new HubDump.Drawn("character-lit", false);
                lock (PartMeshes.DrawnLog!) return PartMeshes.DrawnLog.TryGetValue((model, m), out var d) ? d : new HubDump.Drawn("map-?", false);
            });
            GD.Print($"Hub {map.Name}: dumped to {HubDump.Dir}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { GD.PushWarning($"Hub dump: {ex.Message}"); }
    }

    /// <summary>
    /// The bonfire object itself: placed at the hub's origin (the bonfire), an object with no baked light of its own.
    /// DS1's o0200, DS2's o00_0100 and DS3's o400100 bowl.
    /// </summary>
    static bool IsBonfire(HubPiece piece) =>
        !piece.Far && piece.Transform.Translation.LengthSquared() < 0.01f && piece.Model.Name.StartsWith('o')
        && !piece.Model.Materials.Any(m => m.Lightmap != null);

    /// <summary>
    /// Where the ground's baked light is read round the bonfire: a ring a little past the ash (under the mound the bake
    /// holds the bonfire's own shadow), up to a metre above the fire's foot.
    /// </summary>
    static List<HubGround.LightSpot> GroundSpots(HubMap map)
    {
        var spots = new List<HubGround.LightSpot>();
        for (int i = 0; i < 12; i++)
        {
            float a = i * MathF.Tau / 12;
            if (HubGround.Under(map, 1.1f * MathF.Cos(a), 1.1f * MathF.Sin(a), top: 1f) is { } s) spots.Add(s);
        }
        return spots;
    }

    /// <summary>The ground light the ash takes: the texels at the spots averaged, as DS3's DOL or DS2's GI map holds them.</summary>
    static PartMeshes.GroundLight GroundLightOf(List<HubGround.LightSpot> spots)
    {
        var dol = spots.Where(s => s.Material.Lightmap2 != null).ToList();
        if (dol.Count > 0)
        {
            var sum = Vector4.Zero;
            int n = 0;
            foreach (var s in dol)
                if (CharacterAssets.Meshes.Texel(s.Model, s.Material.Lightmap!, s.U, s.V) is { } sun
                    && CharacterAssets.Meshes.Texel(s.Model, s.Material.Lightmap2!, s.U, s.V) is { } bounce)
                {
                    sum += new Vector4(sun.R, sun.G, sun.B, bounce.G);
                    n++;
                }
            if (n > 0) return new PartMeshes.GroundLight(true, false, sum / n);
        }
        var gi = Vector4.Zero;
        int count = 0;
        foreach (var s in spots.Where(s => s.Material.Lightmap2 == null))
            if (CharacterAssets.Meshes.Texel(s.Model, s.Material.Lightmap!, s.U, s.V) is { } g)
            {
                gi += new Vector4(g.R, g.G, g.B, g.A);
                count++;
            }
        return count > 0 ? new PartMeshes.GroundLight(false, true, gi / count) : PartMeshes.GroundLight.Unbaked;
    }

    // ---- pieces --------------------------------------------------------------------------------------------------

    static MeshInstance3D Ground() => new()
    {
        // Dark packed earth under the fire, lit by it and fading out into the backdrop, so the scene stands on something.
        Mesh = new PlaneMesh { Size = new Vector2(5.5f, 5.5f) },
        Position = new Vector3(FirePosition.X * 0.4f, -0.003f, FirePosition.Z * 0.4f),
        CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
        MaterialOverride = new ShaderMaterial { Shader = Shader(GroundShader) },
    };

    static MeshInstance3D LightPool() => new()
    {
        // The warm pool the fire throws on the ground, additive so the backdrop shows through.
        Mesh = new PlaneMesh { Size = new Vector2(2.6f, 2.6f) },
        Position = new Vector3(0, 0.004f, 0),
        CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
        MaterialOverride = new ShaderMaterial { Shader = Shader(PoolShader) },
    };

    static MeshInstance3D AshMound()
    {
        var mound = new MeshInstance3D
        {
            Mesh = new SphereMesh { Radius = 0.42f, Height = 0.84f, RadialSegments = 64, Rings = 32 },
            Scale = new Vector3(1, 0.16f, 1),
            Position = new Vector3(0, -0.015f, 0),
            MaterialOverride = new ShaderMaterial { Shader = Shader(AshShader) },
        };
        return mound;
    }

    static IEnumerable<MeshInstance3D> Bones()
    {
        var bone = new StandardMaterial3D { AlbedoColor = new Color("221e19"), Roughness = 0.9f };
        var charred = new StandardMaterial3D { AlbedoColor = new Color("0e0c0a"), Roughness = 1f };
        // Long bones and charred stubs half sunk in the ash, laid around the sword at odd angles.
        (float angle, float dist, float len, float tilt, bool burnt)[] pieces =
        [
            (20, 0.24f, 0.30f, 8, false), (95, 0.27f, 0.22f, -5, true), (160, 0.22f, 0.26f, 12, false),
            (215, 0.28f, 0.18f, 4, true), (290, 0.23f, 0.28f, -10, false), (330, 0.30f, 0.16f, 6, true),
        ];
        foreach (var (angle, dist, len, tilt, burnt) in pieces)
        {
            float a = Mathf.DegToRad(angle);
            yield return new MeshInstance3D
            {
                Mesh = new CapsuleMesh { Radius = burnt ? 0.016f : 0.011f, Height = len },
                Position = new Vector3(Mathf.Cos(a) * dist, 0.025f, Mathf.Sin(a) * dist),
                // Lying down (capsules stand on Y), pointing roughly around the mound.
                RotationDegrees = new Vector3(90 + tilt, -angle + 70, 0),
                MaterialOverride = burnt ? charred : bone,
            };
        }
        yield return new MeshInstance3D
        {
            // A skull, face down in the ash.
            Mesh = new SphereMesh { Radius = 0.045f, Height = 0.08f },
            Position = new Vector3(-0.2f, 0.04f, 0.2f),
            Scale = new Vector3(1, 0.85f, 1.15f),
            MaterialOverride = bone,
        };
    }

    static Node3D CoiledSword()
    {
        var sword = new Node3D { RotationDegrees = new Vector3(6, 25, -7) };
        var iron = new ShaderMaterial { Shader = Shader(IronShader) };
        void Part(Mesh mesh, Vector3 at, Vector3? rot = null) =>
            sword.AddChild(new MeshInstance3D { Mesh = mesh, Position = at, RotationDegrees = rot ?? Vector3.Zero, MaterialOverride = iron });

        // Blade sunk into the ash, a plain cross guard, wrapped grip and a round pommel.
        Part(new PrismMesh { Size = new Vector3(0.055f, 0.08f, 0.012f) }, new Vector3(0, -0.04f, 0), new Vector3(180, 0, 0));
        Part(new BoxMesh { Size = new Vector3(0.055f, 0.82f, 0.012f) }, new Vector3(0, 0.41f, 0));
        Part(new BoxMesh { Size = new Vector3(0.24f, 0.032f, 0.045f) }, new Vector3(0, 0.835f, 0));
        Part(new CylinderMesh { TopRadius = 0.016f, BottomRadius = 0.018f, Height = 0.17f, RadialSegments = 12 }, new Vector3(0, 0.935f, 0));
        Part(new SphereMesh { Radius = 0.03f, Height = 0.06f, RadialSegments = 16, Rings = 8 }, new Vector3(0, 1.035f, 0));
        // The coil: a twisted strip wound round the lower blade.
        sword.AddChild(new MeshInstance3D { Mesh = Coil(), MaterialOverride = iron });
        return sword;
    }

    /// <summary>A tube that winds round the blade from the ash up to about two thirds of its length.</summary>
    static ArrayMesh Coil()
    {
        const int turns = 7, steps = turns * 28, sides = 8;
        const float bottom = 0.02f, top = 0.6f, radius = 0.036f, tube = 0.0085f;
        var st = new SurfaceTool();
        st.Begin(Mesh.PrimitiveType.Triangles);
        Vector3 Centre(float t)
        {
            float a = t * turns * Mathf.Tau;
            // The coil flattens a little against the blade's faces.
            return new Vector3(Mathf.Cos(a) * radius, Mathf.Lerp(bottom, top, t), Mathf.Sin(a) * radius * 0.7f);
        }
        for (int i = 0; i <= steps; i++)
        {
            float t = i / (float)steps;
            var c = Centre(t);
            var tangent = (Centre(Mathf.Min(1, t + 0.001f)) - Centre(Mathf.Max(0, t - 0.001f))).Normalized();
            var outward = new Vector3(c.X, 0, c.Z).Normalized();
            var binormal = tangent.Cross(outward).Normalized();
            var normal = binormal.Cross(tangent).Normalized();
            // Thicker in the middle of its run, thinner where it ends.
            float r = tube * (0.6f + 0.4f * Mathf.Sin(t * Mathf.Pi));
            for (int s = 0; s <= sides; s++)
            {
                float b = s / (float)sides * Mathf.Tau;
                var n = normal * Mathf.Cos(b) + binormal * Mathf.Sin(b);
                st.SetNormal(n);
                st.SetUV(new Vector2(s / (float)sides, t));
                st.AddVertex(c + n * r);
            }
        }
        for (int i = 0; i < steps; i++)
        for (int s = 0; s < sides; s++)
        {
            int a = i * (sides + 1) + s, b = a + sides + 1;
            st.AddIndex(a); st.AddIndex(b); st.AddIndex(a + 1);
            st.AddIndex(a + 1); st.AddIndex(b); st.AddIndex(b + 1);
        }
        return st.Commit();
    }

    static IEnumerable<MeshInstance3D> Flames()
    {
        // Three billboards: a wide dim body, a tall bright core, and thin licks; each its own noise seed.
        (float w, float h, float seed, float intensity, float speed)[] layers =
        [
            (0.86f, 0.95f, 0.0f, 0.55f, 0.9f),
            (0.62f, 0.88f, 0.31f, 0.8f, 1.1f),
            (0.44f, 0.80f, 0.57f, 1.0f, 1.3f),
            (0.34f, 1.10f, 0.83f, 0.55f, 1.6f),
        ];
        foreach (var (w, h, seed, intensity, speed) in layers)
        {
            var mat = new ShaderMaterial { Shader = Shader(FlameShader) };
            mat.SetShaderParameter("noise_tex", FlameNoise);
            mat.SetShaderParameter("seed", seed);
            mat.SetShaderParameter("intensity", intensity);
            mat.SetShaderParameter("speed", speed);
            yield return new MeshInstance3D
            {
                Mesh = new QuadMesh { Size = new Vector2(w, h), CenterOffset = new Vector3(0, h * 0.5f, 0) },
                Position = new Vector3(0, 0.03f, 0),
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
                MaterialOverride = mat,
            };
        }
        // A soft halo round the fire, standing in for bloom.
        var halo = new ShaderMaterial { Shader = Shader(HaloShader) };
        yield return new MeshInstance3D
        {
            Mesh = new QuadMesh { Size = new Vector2(1.5f, 1.5f) },
            Position = new Vector3(0, 0.35f, 0),
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            MaterialOverride = halo,
        };
    }

    static CpuParticles3D Embers()
    {
        var mat = new StandardMaterial3D
        {
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            BlendMode = BaseMaterial3D.BlendModeEnum.Add,
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
            BillboardMode = BaseMaterial3D.BillboardModeEnum.Particles,
            VertexColorUseAsAlbedo = true,
            AlbedoTexture = EmberDot(),
        };
        var ramp = new Gradient();
        ramp.SetColor(0, new Color(1f, 0.85f, 0.5f, 1));
        ramp.SetColor(1, new Color(1f, 0.3f, 0.05f, 0));
        ramp.AddPoint(0.35f, new Color(1f, 0.6f, 0.2f, 1));
        var scale = new Curve();
        scale.AddPoint(new Vector2(0, 1));
        scale.AddPoint(new Vector2(1, 0.3f));
        return new CpuParticles3D
        {
            Amount = 48,
            Lifetime = 3.2f,
            Preprocess = 3f,
            Mesh = new QuadMesh { Size = new Vector2(0.018f, 0.018f), Material = mat },
            Position = new Vector3(0, 0.25f, 0),
            EmissionShape = CpuParticles3D.EmissionShapeEnum.Sphere,
            EmissionSphereRadius = 0.16f,
            Direction = Vector3.Up,
            Spread = 22,
            Gravity = new Vector3(0.05f, 0.22f, 0),
            InitialVelocityMin = 0.25f,
            InitialVelocityMax = 0.6f,
            DampingMin = 0.05f,
            DampingMax = 0.25f,
            TangentialAccelMin = -0.3f,
            TangentialAccelMax = 0.3f,
            ScaleAmountMin = 0.5f,
            ScaleAmountMax = 1.4f,
            ScaleAmountCurve = scale,
            ColorRamp = ramp,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
        };
    }

    static ImageTexture EmberDot()
    {
        const int size = 16;
        var img = Image.CreateEmpty(size, size, false, Image.Format.Rgba8);
        for (int y = 0; y < size; y++)
        for (int x = 0; x < size; x++)
        {
            float d = new Vector2(x - size / 2f + 0.5f, y - size / 2f + 0.5f).Length() / (size / 2f);
            float a = Mathf.Clamp(1 - d, 0, 1);
            img.SetPixel(x, y, new Color(1, 1, 1, a * a));
        }
        return ImageTexture.CreateFromImage(img);
    }

    /// <summary>
    /// Smooth, tiling fractal noise the flames are torn and shaped by. Sampled from a texture (filtered and
    /// mip-mapped) rather than computed per pixel, so the flame edges stay soft at any screen size.
    /// </summary>
    static readonly NoiseTexture2D FlameNoise = new()
    {
        Width = 512, Height = 512, Seamless = true, GenerateMipmaps = true,
        Noise = new FastNoiseLite
        {
            NoiseType = FastNoiseLite.NoiseTypeEnum.SimplexSmooth, Frequency = 0.012f,
            FractalType = FastNoiseLite.FractalTypeEnum.Fbm, FractalOctaves = 5, FractalGain = 0.5f,
        },
    };

    static readonly Dictionary<string, Shader> Shaders = new();

    static Shader Shader(string code)
    {
        if (!Shaders.TryGetValue(code, out var shader)) Shaders[code] = shader = new Shader { Code = code };
        return shader;
    }

    // ---- shaders -------------------------------------------------------------------------------------------------

    const string Noise = """
        float hash(vec2 p) { return fract(sin(dot(p, vec2(127.1, 311.7))) * 43758.5453); }
        float noise(vec2 p) {
            vec2 i = floor(p), f = fract(p);
            vec2 u = f * f * (3.0 - 2.0 * f);
            return mix(mix(hash(i), hash(i + vec2(1, 0)), u.x), mix(hash(i + vec2(0, 1)), hash(i + vec2(1, 1)), u.x), u.y);
        }
        float fbm(vec2 p) {
            float v = 0.0, a = 0.5;
            for (int i = 0; i < 4; i++) { v += a * noise(p); p *= 2.03; a *= 0.5; }
            return v;
        }
        """;

    // Y-axis billboard (the quad turns to the camera but stays upright).
    const string BillboardY = """
        void vertex() {
            MODELVIEW_MATRIX = VIEW_MATRIX * mat4(
                vec4(normalize(cross(vec3(0.0, 1.0, 0.0), INV_VIEW_MATRIX[2].xyz)), 0.0),
                vec4(0.0, 1.0, 0.0, 0.0),
                vec4(normalize(cross(INV_VIEW_MATRIX[0].xyz, vec3(0.0, 1.0, 0.0))), 0.0),
                MODEL_MATRIX[3]);
        }
        """;

    const string FlameShader = "shader_type spatial;\nrender_mode unshaded, blend_add, cull_disabled, depth_draw_never, shadows_disabled;\n"
        + "uniform sampler2D noise_tex : filter_linear_mipmap, repeat_enable;\nuniform float seed = 0.0;\nuniform float intensity = 1.0;\nuniform float speed = 1.0;\n" + BillboardY + """
        void fragment() {
            float y = 1.0 - UV.y;            // 0 at the base, 1 at the tip
            float x = (UV.x - 0.5) * 2.0;    // -1..1 across
            float t = TIME * speed;
            // Two layers of smooth noise rising at different speeds; the slow one sways the flame, the fast one tears it.
            vec2 base = vec2(UV.x * 0.55 + seed, UV.y * 0.7);
            float slow = texture(noise_tex, base + vec2(0.0, t * 0.22)).r;
            float fast = texture(noise_tex, base * 2.1 + vec2(seed * 3.0, t * 0.55)).r;
            float sway = (slow - 0.5) * 0.9 * y * y + sin(t * 1.3 + seed * 6.0) * 0.04 * y;
            float xs = x + sway;
            // A teardrop: wide and round at the base, drawn to a point; the torn edge eats in more towards the tip.
            float width = mix(0.78, 0.0, pow(y, 0.85)) * (0.85 + 0.3 * slow);
            float edge = smoothstep(width, width * 0.25, abs(xs));
            float rise = 1.0 - smoothstep(0.25, 1.0, y + (fast - 0.5) * 0.75 * (0.4 + y));
            float body = edge * rise * smoothstep(0.0, 0.12, y);
            body = clamp(body * (0.75 + 0.6 * fast), 0.0, 1.0);
            float core = smoothstep(0.55, 1.0, body) * (1.0 - smoothstep(0.1, 0.6, y));
            // Deep red at the thin edges, orange in the body, a pale gold core near the base.
            vec3 col = mix(vec3(0.55, 0.08, 0.01), vec3(1.0, 0.42, 0.08), smoothstep(0.05, 0.55, body));
            col = mix(col, vec3(1.0, 0.82, 0.5), core);
            ALBEDO = col * (1.0 + core * 0.6);
            ALPHA = clamp(pow(body, 1.2) * intensity, 0.0, 1.0);
        }
        """;

    const string HaloShader = "shader_type spatial;\nrender_mode unshaded, blend_add, cull_disabled, depth_draw_never, shadows_disabled;\n" + BillboardY + """
        void fragment() {
            float d = length(UV - vec2(0.5)) * 2.0;
            float a = pow(clamp(1.0 - d, 0.0, 1.0), 2.4) * (0.2 + 0.03 * sin(TIME * 7.0) + 0.02 * sin(TIME * 13.0));
            ALBEDO = vec3(1.0, 0.52, 0.18);
            ALPHA = a;
        }
        """;

    const string PoolShader = "shader_type spatial;\nrender_mode unshaded, blend_add, depth_draw_never, shadows_disabled;\n" + Noise + """
        void fragment() {
            float d = length(UV - vec2(0.5)) * 2.0;
            float flick = 0.9 + 0.1 * noise(vec2(TIME * 4.0, 0.0));
            float a = pow(clamp(1.0 - d, 0.0, 1.0), 2.6) * 0.22 * flick;
            ALBEDO = vec3(1.0, 0.45, 0.14);
            ALPHA = a;
        }
        """;

    const string GroundShader = "shader_type spatial;\nrender_mode depth_draw_never;\n" + Noise + """
        void fragment() {
            float d = length(UV - vec2(0.5)) * 2.0;
            vec2 p = UV * 5.5;
            float n = fbm(p * 3.0), stones = smoothstep(0.55, 0.75, noise(p * 9.0));
            ALBEDO = mix(vec3(0.05, 0.045, 0.04), vec3(0.1, 0.09, 0.08), n * 0.7 + stones * 0.4);
            ROUGHNESS = 0.95;
            ALPHA = pow(clamp(1.0 - d, 0.0, 1.0), 1.4) * 0.92;
        }
        """;

    const string AshShader = "shader_type spatial;\nvarying vec3 lp;\n" + Noise + """
        void vertex() {
            lp = VERTEX;
            // Lumpy, and spread thin at the edge so the heap settles into the ground instead of ending in a lip.
            float r = length(VERTEX.xz) / 0.42;
            VERTEX.y = VERTEX.y * (0.75 + 0.6 * fbm(VERTEX.xz * 9.0)) * smoothstep(1.0, 0.55, r);
            VERTEX.xz *= 1.0 + 0.18 * (fbm(VERTEX.xz * 5.0 + 3.0) - 0.5);
        }
        void fragment() {
            float r = length(lp.xz) / 0.42;
            float n = fbm(lp.xz * 22.0);
            float grit = noise(lp.xz * 140.0);
            vec3 ash = mix(vec3(0.014, 0.013, 0.012), vec3(0.05, 0.047, 0.044), n * 0.8 + grit * 0.25);
            // Grey ash at the rim, black where it has burned, embers glowing under the fire.
            ash = mix(ash, vec3(0.015, 0.012, 0.01), smoothstep(0.65, 0.15, r));
            ALBEDO = ash;
            ROUGHNESS = 1.0;
            SPECULAR = 0.1;
            float heat = (1.0 - smoothstep(0.0, 0.45, r)) * smoothstep(0.42, 0.75, n + grit * 0.2);
            float flick = 0.7 + 0.3 * sin(TIME * 2.3 + n * 17.0);
            EMISSION = vec3(1.0, 0.36, 0.08) * heat * 2.4 * flick;
        }
        """;

    const string IronShader = "shader_type spatial;\nvarying float wy;\n" + Noise + """
        void vertex() { wy = (MODEL_MATRIX * vec4(VERTEX, 1.0)).y; }
        void fragment() {
            float rust = noise(UV * 40.0 + vec2(wy * 30.0));
            ALBEDO = mix(vec3(0.2, 0.19, 0.18), vec3(0.28, 0.17, 0.1), rust * 0.7);
            METALLIC = 0.35;
            ROUGHNESS = mix(0.42, 0.75, rust);
            // Red heat where the blade and coil come out of the embers, fading up the blade.
            float heat = 1.0 - smoothstep(0.02, 0.32, wy);
            EMISSION = mix(vec3(0.7, 0.12, 0.02), vec3(1.0, 0.45, 0.1), heat) * heat * heat * 2.0;
        }
        """;
}

using DSCollection.Core.Maps;
using DSCollection.Launcher.UI.Shell.Pad;
using Godot;

namespace DSCollection.Launcher.UI.Shell;

/// <summary>
/// Explore: one map's whole level model (<see cref="MapSolid"/>) to fly through freely, in the map's own drawn look (dark
/// umber lowlands to pale bone heights, light from the north-west, ink where the ground drops away) rather than the
/// game's textures. Only the level and its bonfires are shown: no items, enemies or secrets.
/// Mouse: hold a button and move to look, wheel for speed. Keys: WASD, Q / E down and up, Shift faster. Pad: left stick
/// moves, right stick looks, the triggers go down and up.
/// </summary>
public partial class ExploreView : SubViewportContainer, IPadStick, IPadHints
{
    const float Eye = 1.7f, Near = 0.15f, Far = 1400f;
    static readonly Color Ember = new("ffad55");

    readonly SubViewport _viewport;
    readonly Camera3D _camera;
    readonly Label _hint;
    float _yaw, _pitch;      // radians; yaw 0 looks north
    float _speed = 9f;       // metres a second
    bool _looking;
    Vector2 _padLook;

    /// <summary>Esc / B: back to the map.</summary>
    public event Action? CloseRequested;

    /// <summary>
    /// <paramref name="lowest"/> / <paramref name="highest"/>: the heights at the ends of the palette.
    /// <paramref name="start"/>: where the view opens (game coordinates, a spot on the ground), looking north.
    /// </summary>
    public ExploreView(MapSolid solid, float lowest, float highest, IEnumerable<System.Numerics.Vector3> bonfires, System.Numerics.Vector3 start)
    {
        Stretch = true;
        FocusMode = FocusModeEnum.All;
        MouseFilter = MouseFilterEnum.Stop;
        _viewport = new SubViewport
        {
            OwnWorld3D = true,
            Msaa3D = Viewport.Msaa.Msaa4X,
            TransparentBg = false,
            RenderTargetUpdateMode = SubViewport.UpdateMode.WhenVisible,
            HandleInputLocally = false,
        };
        AddChild(_viewport);

        var background = new Color(0.035f, 0.03f, 0.026f);
        _viewport.AddChild(new WorldEnvironment
        {
            Environment = new Godot.Environment { BackgroundMode = Godot.Environment.BGMode.Color, BackgroundColor = background, AmbientLightSource = Godot.Environment.AmbientSource.Disabled },
        });

        var ground = new ShaderMaterial { Shader = new Shader { Code = GroundShader } };
        // The palette runs over where most of this model stands, so one deep pit or spire does not leave the rest dim.
        var heights = new List<float>();
        for (int i = 1; i < solid.Positions.Length; i += 3 * 97) heights.Add(solid.Positions[i]);
        if (heights.Count > 20)
        {
            heights.Sort();
            lowest = heights[heights.Count / 20];
            highest = heights[heights.Count - 1 - heights.Count / 20];
        }
        ground.SetShaderParameter("lowest", lowest);
        ground.SetShaderParameter("highest", MathF.Max(highest, lowest + 1));
        ground.SetShaderParameter("fog_colour", background);
        ground.SetShaderParameter("fog_far", 420f);
        foreach (var mesh in Meshes(solid))
            _viewport.AddChild(new MeshInstance3D { Mesh = mesh, MaterialOverride = ground, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off });

        foreach (var b in bonfires) _viewport.AddChild(Bonfire(ToGodot(b)));

        _camera = new Camera3D { Near = Near, Far = Far, Fov = 68, Current = true };
        _viewport.AddChild(_camera);
        // Ink: a full-screen pass over the camera that darkens where the depth jumps (edges, ledges, things in front).
        _camera.AddChild(new MeshInstance3D
        {
            Mesh = new QuadMesh { Size = new Vector2(2, 2) },
            MaterialOverride = new ShaderMaterial { Shader = new Shader { Code = InkShader } },
            ExtraCullMargin = 16384,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
        });
        // Opens on a view over the place from the south, to get one's bearings before flying in.
        _camera.Position = ToGodot(start) + new Vector3(0, 38, 46);
        _pitch = -0.62f;
        ApplyLook();

        _hint = new Label { ThemeTypeVariation = "DimLabel", MouseFilter = MouseFilterEnum.Ignore };
        _hint.SetAnchorsAndOffsetsPreset(LayoutPreset.BottomLeft);
        _hint.Position = new Vector2(14, -34);
        _hint.GrowVertical = GrowDirection.Begin;
        AddChild(_hint);
        UpdateHint();
        PadInput.DeviceChanged += UpdateHint;
        TreeExiting += () => PadInput.DeviceChanged -= UpdateHint;
    }

    /// <summary>Game coordinates (x east, y up, z north) to Godot's (x east, y up, -z north).</summary>
    static Vector3 ToGodot(System.Numerics.Vector3 p) => new(p.X, p.Y, -p.Z);

    /// <summary>Screenshot hook: the camera at a game position, looking along yaw (degrees, 0 north, 90 east) and pitch.</summary>
    public void SetCamera(System.Numerics.Vector3 position, float yawDegrees, float pitchDegrees)
    {
        _camera.Position = ToGodot(position);
        _yaw = Mathf.DegToRad(yawDegrees);
        _pitch = Mathf.DegToRad(pitchDegrees);
        ApplyLook();
    }

    void ApplyLook()
    {
        _pitch = Mathf.Clamp(_pitch, -1.5f, 1.5f);
        _camera.Rotation = new Vector3(_pitch, -_yaw, 0);
    }

    void UpdateHint() => _hint.Text = PadInput.Device == InputDevice.Mouse
        ? "Hold the mouse and move to look  ·  WASD move  ·  Shift faster  ·  Wheel speed"
        : "Left stick move  ·  Right stick look  ·  Triggers down and up  ·  B back";

    /// <summary>The level as meshes of at most 200 000 triangles each (one huge surface uploads in one long hitch).</summary>
    static IEnumerable<ArrayMesh> Meshes(MapSolid solid)
    {
        const int chunk = 200_000 * 3;
        int corners = solid.Positions.Length / 3;
        for (int from = 0; from < corners; from += chunk)
        {
            int n = Math.Min(chunk, corners - from);
            var verts = new Vector3[n];
            var normals = new Vector3[n];
            for (int i = 0; i < n; i++)
            {
                int o = (from + i) * 3;
                verts[i] = new Vector3(solid.Positions[o], solid.Positions[o + 1], -solid.Positions[o + 2]);
                normals[i] = new Vector3(solid.Normals[o] / 127f, solid.Normals[o + 1] / 127f, -solid.Normals[o + 2] / 127f);
            }
            var arrays = new Godot.Collections.Array();
            arrays.Resize((int)Mesh.ArrayType.Max);
            arrays[(int)Mesh.ArrayType.Vertex] = verts;
            arrays[(int)Mesh.ArrayType.Normal] = normals;
            var mesh = new ArrayMesh();
            mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
            yield return mesh;
        }
    }

    /// <summary>A bonfire: an ember with a faint column of light over it, so it can be found from far off.</summary>
    static Node3D Bonfire(Vector3 at)
    {
        var node = new Node3D { Position = at };
        var ember = new StandardMaterial3D { ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded, AlbedoColor = Ember };
        node.AddChild(new MeshInstance3D { Mesh = new SphereMesh { Radius = 0.45f, Height = 0.9f, RadialSegments = 12, Rings = 6 }, MaterialOverride = ember, Position = new Vector3(0, 0.6f, 0) });
        var beam = new StandardMaterial3D
        {
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            AlbedoColor = new Color(Ember, 0.16f),
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
            BlendMode = BaseMaterial3D.BlendModeEnum.Add,
            CullMode = BaseMaterial3D.CullModeEnum.Disabled,
        };
        node.AddChild(new MeshInstance3D { Mesh = new CylinderMesh { TopRadius = 0.05f, BottomRadius = 0.3f, Height = 30, RadialSegments = 8, Rings = 1 }, MaterialOverride = beam, Position = new Vector3(0, 15, 0) });
        return node;
    }

    public override void _GuiInput(InputEvent e)
    {
        switch (e)
        {
            case InputEventMouseButton { ButtonIndex: MouseButton.Left or MouseButton.Right } b:
                _looking = b.Pressed;
                if (b.Pressed) GrabFocus();
                AcceptEvent();
                break;
            case InputEventMouseButton { ButtonIndex: MouseButton.WheelUp, Pressed: true }:
                _speed = Mathf.Min(_speed * 1.25f, 120);
                AcceptEvent();
                break;
            case InputEventMouseButton { ButtonIndex: MouseButton.WheelDown, Pressed: true }:
                _speed = Mathf.Max(_speed / 1.25f, 1.5f);
                AcceptEvent();
                break;
            case InputEventMouseMotion m when _looking:
                _yaw += m.Relative.X * 0.0035f;
                _pitch -= m.Relative.Y * 0.0035f;
                ApplyLook();
                AcceptEvent();
                break;
            default:
                if (e.IsActionPressed("ui_cancel")) { CloseRequested?.Invoke(); AcceptEvent(); }
                else if (e is InputEventKey { Keycode: Key.W or Key.A or Key.S or Key.D or Key.Z or Key.C or Key.Space }) AcceptEvent();
                // The arrows and the d-pad move focus elsewhere otherwise: here they are the view's.
                else if (e.IsAction("ui_up") || e.IsAction("ui_down") || e.IsAction("ui_left") || e.IsAction("ui_right")) AcceptEvent();
                break;
        }
    }

    public void PadStick(Vector2 stick, float delta) => _padLook = stick;

    public void AddPadHints(PadHints hints, Control? focus)
    {
        if (focus != this) return;
        // Keys and mouse: the sticks' stand-ins (arrows, wheel) would mislead; the line in the view says how to fly.
        if (PadInput.Device == InputDevice.Pad) hints.Add(PadButton.LStick, "Move").Add(PadButton.RStick, "Look");
        hints.Add(PadButton.RT, "Up").Add(PadButton.LT, "Down");
    }

    public override void _Process(double delta)
    {
        if (!IsVisibleInTree() || !HasFocus()) { _padLook = Vector2.Zero; return; }
        float dt = (float)delta;
        var move = Vector3.Zero; // x right, y up, z back (camera space)
        if (Input.IsKeyPressed(Key.W) || Input.IsKeyPressed(Key.Up)) move.Z -= 1;
        if (Input.IsKeyPressed(Key.S) || Input.IsKeyPressed(Key.Down)) move.Z += 1;
        if (Input.IsKeyPressed(Key.A) || Input.IsKeyPressed(Key.Left)) move.X -= 1;
        if (Input.IsKeyPressed(Key.D) || Input.IsKeyPressed(Key.Right)) move.X += 1;
        float rise = 0;
        if (Input.IsKeyPressed(Key.C) || Input.IsKeyPressed(Key.Space)) rise += 1;
        if (Input.IsKeyPressed(Key.Z) || Input.IsKeyPressed(Key.Ctrl)) rise -= 1;
        float fast = Input.IsKeyPressed(Key.Shift) ? 4 : 1;

        var pads = Input.GetConnectedJoypads();
        if (pads.Count > 0)
        {
            int pad = pads[0];
            var left = new Vector2(Input.GetJoyAxis(pad, JoyAxis.LeftX), Input.GetJoyAxis(pad, JoyAxis.LeftY));
            if (left.Length() > 0.2f) { move.X += left.X; move.Z += left.Y; }
            rise += Input.GetJoyAxis(pad, JoyAxis.TriggerRight) - Input.GetJoyAxis(pad, JoyAxis.TriggerLeft);
            if (Input.IsJoyButtonPressed(pad, JoyButton.LeftStick)) fast = 4;
        }
        if (_padLook.Length() > 0.2f)
        {
            _yaw += _padLook.X * 2.4f * dt;
            _pitch -= _padLook.Y * 1.8f * dt;
            ApplyLook();
            _padLook = Vector2.Zero;
        }
        if (move == Vector3.Zero && rise == 0) return;
        if (move.Length() > 1) move = move.Normalized();
        _camera.Position += (_camera.Basis * move + Vector3.Up * rise) * _speed * fast * dt;
    }

    // The flat map's colours (TopDown.Render): a ramp over height, shaded from the north-west, darker on steep faces.
    const string GroundShader = """
        shader_type spatial;
        render_mode unshaded, cull_disabled;
        uniform float lowest = 0.0;
        uniform float highest = 100.0;
        uniform vec3 fog_colour : source_color = vec3(0.03);
        uniform float fog_far = 400.0;
        varying float height;
        varying vec3 world_normal;
        void vertex() {
            height = (MODEL_MATRIX * vec4(VERTEX, 1.0)).y;
            world_normal = normalize(mat3(MODEL_MATRIX) * NORMAL);
        }
        uniform vec3 ramp0 : source_color = vec3(0.24, 0.19, 0.14);
        uniform vec3 ramp1 : source_color = vec3(0.42, 0.34, 0.24);
        uniform vec3 ramp2 : source_color = vec3(0.64, 0.55, 0.40);
        uniform vec3 ramp3 : source_color = vec3(0.90, 0.84, 0.70);
        vec3 ramp(float t) {
            t = clamp(t, 0.0, 1.0) * 3.0;
            return t < 1.0 ? mix(ramp0, ramp1, t) : t < 2.0 ? mix(ramp1, ramp2, t - 1.0) : mix(ramp2, ramp3, t - 2.0);
        }
        void fragment() {
            vec3 n = normalize(world_normal);
            // Godot's -z is north: the light comes from the north-west, above.
            vec3 light = normalize(vec3(-1.0, 1.6, -1.0));
            float lit = max(0.0, dot(n, light));
            float shade = 0.62 + 0.55 * lit - 0.1 * (1.0 - abs(n.y));
            if (n.y < -0.3) shade *= 0.75; // undersides and ceilings
            vec3 colour = ramp((height - lowest) / max(1.0, highest - lowest)) * shade;
            float fog = clamp(-VERTEX.z / fog_far, 0.0, 1.0);
            colour = mix(colour, fog_colour, fog * fog);
            ALBEDO = colour;
        }
        """;

    const string InkShader = """
        shader_type spatial;
        render_mode unshaded, depth_test_disabled, depth_draw_never, cull_disabled, fog_disabled;
        uniform sampler2D depth_texture : hint_depth_texture, filter_nearest, repeat_disable;
        void vertex() {
            POSITION = vec4(VERTEX.xy, 1.0, 1.0);
        }
        float depth_at(vec2 uv, mat4 inv_projection) {
            float d = texture(depth_texture, uv).r;
        #if CURRENT_RENDERER == RENDERER_COMPATIBILITY
            vec3 ndc = vec3(uv, d) * 2.0 - 1.0;
        #else
            vec3 ndc = vec3(uv * 2.0 - 1.0, d);
        #endif
            vec4 view = inv_projection * vec4(ndc, 1.0);
            return -view.z / view.w;
        }
        void fragment() {
            vec2 px = 1.0 / VIEWPORT_SIZE;
            float c = depth_at(SCREEN_UV, INV_PROJECTION_MATRIX);
            float l = depth_at(SCREEN_UV - vec2(px.x, 0.0), INV_PROJECTION_MATRIX);
            float r = depth_at(SCREEN_UV + vec2(px.x, 0.0), INV_PROJECTION_MATRIX);
            float u = depth_at(SCREEN_UV - vec2(0.0, px.y), INV_PROJECTION_MATRIX);
            float d = depth_at(SCREEN_UV + vec2(0.0, px.y), INV_PROJECTION_MATRIX);
            // A jump in depth (second difference, so a floor running away from the eye is not an edge).
            float jump = (abs(l + r - 2.0 * c) + abs(u + d - 2.0 * c)) / max(c, 0.5);
            float ink = smoothstep(0.02, 0.08, jump) * (1.0 - smoothstep(150.0, 400.0, c));
            ALBEDO = vec3(0.012, 0.01, 0.008);
            ALPHA = ink * 0.85;
        }
        """;
}

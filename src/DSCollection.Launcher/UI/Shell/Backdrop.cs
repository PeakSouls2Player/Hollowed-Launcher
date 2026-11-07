using DSCollection.Core.Model;
using Godot;

namespace DSCollection.Launcher.UI.Shell;

/// <summary>
/// The full-screen world behind every page: the chosen game's art (video or still, slowly drifting) or, without
/// theme files, a procedural dusk with drifting fog and a bonfire's glow; embers rising over it; vignette and grain.
/// Switching worlds burns the new one in through the old with an ember edge, about 1.6 s.
/// </summary>
public partial class Backdrop : Control
{
    const float DissolveSeconds = 1.6f;

    // DIAGNOSTIC (to be reverted): DSC_DIAG_BACKDROP=off hides the world layers, =noridge draws the ridges flat.
    static readonly string? DiagBackdrop = System.Environment.GetEnvironmentVariable("DSC_DIAG_BACKDROP");
    static readonly Shader WorldShader = new() { Code = DiagBackdrop == "noridge" ? WorldShaderCode.Replace("float r1 = 0.60 + 0.07 * fbm(vec2(p.x * 1.2 + seed, seed)) + 0.012 * noise(vec2(p.x * 14.0, seed));", "float r1 = 0.62;").Replace("float r2 = 0.70 + 0.05 * fbm(vec2(p.x * 2.1 - seed, seed * 2.0)) + 0.01 * noise(vec2(p.x * 22.0, seed));", "float r2 = 0.72;") : WorldShaderCode };

    Control _layers = null!;
    ColorRect? _top;
    ColorRect _dim = null!;
    CpuParticles2D _embers = null!, _sparks = null!;
    Game? _game;
    bool _reduceMotion;

    public Game? Game => _game;

    public override void _Ready()
    {
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        MouseFilter = MouseFilterEnum.Ignore;
        AddChild(new ColorRect { Color = new Color("050404"), AnchorRight = 1, AnchorBottom = 1, MouseFilter = MouseFilterEnum.Ignore });
        _layers = new Control { AnchorRight = 1, AnchorBottom = 1, MouseFilter = MouseFilterEnum.Ignore };
        AddChild(_layers);
        if (DiagBackdrop == "off") _layers.Visible = false;

        _embers = MakeEmbers(60, 7f, new Vector2(1.4f, 3.2f), 0.9f);
        _sparks = MakeEmbers(16, 3.2f, new Vector2(0.8f, 1.6f), 1.4f);
        AddChild(_embers);
        AddChild(_sparks);

        _dim = new ColorRect { Color = new Color(0, 0, 0, 0), AnchorRight = 1, AnchorBottom = 1, MouseFilter = MouseFilterEnum.Ignore };
        AddChild(_dim);
        Resized += Layout;
        Layout();
    }

    /// <summary>Plain crossfades and still fog.</summary>
    public void SetReduceMotion(bool on)
    {
        _reduceMotion = on;
        foreach (var layer in _layers.GetChildren().OfType<ColorRect>())
            (layer.Material as ShaderMaterial)?.SetShaderParameter("motion", on ? 0f : 1f);
        _embers.Emitting = !on;
        _sparks.Emitting = !on;
    }

    /// <summary>Darkens the world behind a busy page (0 = none). Tweened.</summary>
    public void Dim(float amount, float seconds = 0.5f) =>
        CreateTween().TweenProperty(_dim, "color:a", amount, seconds).SetTrans(Tween.TransitionType.Sine);

    /// <summary>Shows a world. The first call appears at once; later calls dissolve.</summary>
    public void ShowWorld(Game game, bool instant = false)
    {
        if (_game == game && _top != null) return;
        _game = game;
        var style = WorldStyle.For(game);

        var layer = new ColorRect { AnchorRight = 1, AnchorBottom = 1, MouseFilter = MouseFilterEnum.Ignore, Color = Colors.White };
        var mat = new ShaderMaterial { Shader = WorldShader };
        mat.SetShaderParameter("sky_top", style.SkyTop);
        mat.SetShaderParameter("sky_bottom", style.SkyBottom);
        mat.SetShaderParameter("fog", style.Fog);
        mat.SetShaderParameter("glow", style.Glow);
        mat.SetShaderParameter("seed", style.Seed);
        mat.SetShaderParameter("motion", _reduceMotion ? 0f : 1f);
        mat.SetShaderParameter("dissolve", _reduceMotion ? 0f : 1f);
        mat.SetShaderParameter("reveal", instant ? 1f : 0f);
        layer.Material = mat;

        // Art: a looping Theora video, else a still, else the procedural dusk.
        if (ThemeAssets.VideoPath(game) is { } video)
        {
            var player = new VideoStreamPlayer
            {
                Stream = new VideoStreamTheora { File = video },
                Autoplay = true, Loop = true, Expand = true, VolumeDb = -80,
                Size = new Vector2(4, 4), SelfModulate = new Color(1, 1, 1, 0), MouseFilter = MouseFilterEnum.Ignore,
            };
            layer.AddChild(player);
            player.Ready += () =>
            {
                mat.SetShaderParameter("art", player.GetVideoTexture());
                var size = player.GetVideoTexture()?.GetSize() ?? new Vector2(16, 9);
                mat.SetShaderParameter("art_aspect", size.Y > 0 ? size.X / size.Y : 16f / 9f);
                mat.SetShaderParameter("has_art", 1f);
            };
        }
        else if (ThemeAssets.Image(game) is { } tex)
        {
            mat.SetShaderParameter("art", tex);
            mat.SetShaderParameter("art_aspect", (float)tex.GetWidth() / Math.Max(1, tex.GetHeight()));
            mat.SetShaderParameter("has_art", 1f);
        }

        _layers.AddChild(layer);
        Layout();
        var old = _top;
        _top = layer;

        var ember = style.Glow;
        _embers.Color = ember;
        _sparks.Color = ember.Lightened(0.35f);
        LauncherMood.Set(game);

        if (instant)
        {
            old?.QueueFree();
            return;
        }
        var tween = CreateTween();
        tween.TweenMethod(Callable.From<float>(v => mat.SetShaderParameter("reveal", v)), 0f, 1f, _reduceMotion ? 0.8f : DissolveSeconds)
            .SetTrans(Tween.TransitionType.Sine).SetEase(Tween.EaseType.InOut);
        // Older layers stay underneath until the new one fully covers them.
        tween.TweenCallback(Callable.From(() =>
        {
            // Fully shown: no dissolve mask left to leave holes.
            mat.SetShaderParameter("reveal", 1f);
            mat.SetShaderParameter("dissolve", 0f);
            foreach (var child in _layers.GetChildren())
                if (child != layer) child.QueueFree();
        }));
    }

    SubViewportContainer? _cover;
    Texture2D? _coverTexture;
    (bool On, Vector4 Rect, Vector2 Texel, int Layers) _coverShown;

    /// <summary>
    /// A view drawn in front of the backdrop (Home's bonfire scene). Where it is fully opaque the world's shader stops
    /// at once instead of working out sky, fog and ridges no one sees: the view's pixels replace the backdrop's there
    /// whatever they were. Only while the view and everything it sits in are fully opaque and shown.
    /// </summary>
    public void CoverWith(SubViewportContainer view, Texture2D texture)
    {
        _cover = view;
        _coverTexture = texture;
    }

    public override void _EnterTree() => RenderingServer.FramePreDraw += UpdateCover;
    public override void _ExitTree() => RenderingServer.FramePreDraw -= UpdateCover;

    // Just before the frame is drawn, after every tween and page has moved: a slide or a fade starting this frame counts.
    void UpdateCover()
    {
        if (_cover == null || _layers == null) return;
        bool on = !DiagCoverOff && IsInstanceValid(_cover) && _cover.IsVisibleInTree() && Opaque(_cover) && Size.X > 0 && Size.Y > 0;
        Vector4 rect = default;
        Vector2 texel = default;
        if (on)
        {
            var at = _cover.GetGlobalRect();
            var mine = GetGlobalRect();
            rect = new Vector4((at.Position.X - mine.Position.X) / mine.Size.X, (at.Position.Y - mine.Position.Y) / mine.Size.Y, at.Size.X / mine.Size.X, at.Size.Y / mine.Size.Y);
            var size = _coverTexture!.GetSize();
            on = size.X > 8 && size.Y > 8;
            texel = new Vector2(1f / Math.Max(1, size.X), 1f / Math.Max(1, size.Y));
        }
        int layers = _layers.GetChildCount();
        if (_coverShown == (on, rect, texel, layers)) return;
        _coverShown = (on, rect, texel, layers);
        foreach (var layer in _layers.GetChildren().OfType<ColorRect>())
        {
            if (layer.Material is not ShaderMaterial mat) continue;
            mat.SetShaderParameter("cover_on", on);
            mat.SetShaderParameter("cover_tex", _coverTexture);
            mat.SetShaderParameter("cover_rect", rect);
            mat.SetShaderParameter("cover_texel", texel);
        }
    }

    /// <summary>Whether the control draws at full opacity: its own and every parent's modulate.</summary>
    static bool Opaque(CanvasItem item)
    {
        if (item.SelfModulate.A < 1f) return false;
        for (Node? n = item; n != null; n = n.GetParent())
            if (n is CanvasItem c && c.Modulate.A < 1f) return false;
        return true;
    }

    void Layout()
    {
        float aspect = Size.Y > 0 ? Size.X / Size.Y : 16f / 9f;
        foreach (var layer in _layers.GetChildren().OfType<ColorRect>())
            (layer.Material as ShaderMaterial)?.SetShaderParameter("view_aspect", aspect);
        if (_embers == null) return;
        foreach (var e in new[] { _embers, _sparks })
        {
            e.Position = new Vector2(Size.X * 0.5f, Size.Y + 10);
            e.EmissionRectExtents = new Vector2(Size.X * 0.55f, 8);
        }
    }

    static CpuParticles2D MakeEmbers(int amount, float lifetime, Vector2 sizeRange, float speedScale)
    {
        var dot = new GradientTexture2D
        {
            Width = 32, Height = 32, Fill = GradientTexture2D.FillEnum.Radial,
            FillFrom = new Vector2(0.5f, 0.5f), FillTo = new Vector2(1f, 0.5f),
            Gradient = new Gradient { Colors = [new Color(1, 1, 1, 1), new Color(1, 1, 1, 0.35f), new Color(1, 1, 1, 0)], Offsets = [0f, 0.25f, 1f] },
        };
        var fade = new Gradient { Colors = [new Color(1, 1, 1, 0), new Color(1, 1, 1, 1), new Color(1, 0.6f, 0.4f, 0.8f), new Color(1, 0.3f, 0.2f, 0)], Offsets = [0f, 0.1f, 0.6f, 1f] };
        return new CpuParticles2D
        {
            Amount = amount, Lifetime = lifetime, Preprocess = lifetime, SpeedScale = speedScale,
            Texture = dot, Material = new CanvasItemMaterial { BlendMode = CanvasItemMaterial.BlendModeEnum.Add },
            EmissionShape = CpuParticles2D.EmissionShapeEnum.Rectangle,
            Direction = new Vector2(0, -1), Spread = 18, Gravity = new Vector2(0, -12),
            InitialVelocityMin = 40, InitialVelocityMax = 120,
            AngularVelocityMin = -40, AngularVelocityMax = 40,
            OrbitVelocityMin = -0.02f, OrbitVelocityMax = 0.02f,
            TangentialAccelMin = -18, TangentialAccelMax = 18,
            ScaleAmountMin = sizeRange.X / 32f * 3f, ScaleAmountMax = sizeRange.Y / 32f * 3f,
            ColorRamp = fade, LocalCoords = false,
        };
    }

    const string WorldShaderCode = """
shader_type canvas_item;

uniform vec4 sky_top : source_color;
uniform vec4 sky_bottom : source_color;
uniform vec4 fog : source_color;
uniform vec4 glow : source_color;
uniform float seed = 0.0;
uniform sampler2D art : filter_linear, repeat_disable;
uniform float has_art = 0.0;
uniform float art_aspect = 1.7778;
uniform float view_aspect = 1.7778;
uniform float reveal = 1.0;
uniform float dissolve = 1.0;
uniform float motion = 1.0;

// Sine-free hash (Dave Hoskins): sin() of large values loses precision on some GPUs and turns the noise blocky.
float hash(vec2 p) { vec3 p3 = fract(vec3(p.xyx) * 0.1031); p3 += dot(p3, p3.yzx + 33.33); return fract((p3.x + p3.y) * p3.z); }
float noise(vec2 p) {
    vec2 i = floor(p), f = fract(p);
    vec2 u = f * f * (3.0 - 2.0 * f);
    return mix(mix(hash(i), hash(i + vec2(1.0, 0.0)), u.x), mix(hash(i + vec2(0.0, 1.0)), hash(i + vec2(1.0, 1.0)), u.x), u.y);
}
float fbm(vec2 p) {
    float v = 0.0, a = 0.5;
    for (int i = 0; i < 5; i++) { v += a * noise(p); p *= 2.03; a *= 0.5; }
    return v;
}

// A view in front that is fully opaque here (Home's hub): nothing of this pixel would show, so skip its work.
uniform bool cover_on = false;
uniform sampler2D cover_tex : filter_linear, repeat_disable;
uniform vec4 cover_rect = vec4(0.0, 0.0, 1.0, 1.0);
uniform vec2 cover_texel = vec2(0.001);

void fragment() {
    if (cover_on) {
        vec2 v = (UV - cover_rect.xy) / cover_rect.zw;
        // A texel's margin on every side, so a pixel whose view sample could take in a not quite opaque texel is drawn.
        if (all(greaterThan(v, cover_texel * 2.0)) && all(lessThan(v, 1.0 - cover_texel * 2.0))) {
            float a = min(texture(cover_tex, v).a, min(
                min(texture(cover_tex, v + vec2(cover_texel.x, 0.0)).a, texture(cover_tex, v - vec2(cover_texel.x, 0.0)).a),
                min(texture(cover_tex, v + vec2(0.0, cover_texel.y)).a, texture(cover_tex, v - vec2(0.0, cover_texel.y)).a)));
            if (a >= 0.9999) { COLOR = vec4(0.0); return; }
        }
    }
    vec2 uv = UV;
    float t = TIME * motion;
    vec3 col;
    if (has_art > 0.5) {
        vec2 c = uv - 0.5;
        float r = view_aspect / art_aspect;
        if (r > 1.0) c.y /= r; else c.x *= r;
        float z = 1.04 + 0.03 * sin(t * 0.045 + seed);
        c /= z;
        c += vec2(sin(t * 0.031 + seed), cos(t * 0.023 + seed)) * 0.01;
        col = texture(art, c + 0.5).rgb;
        col = mix(col, col * glow.rgb * 1.25, 0.10);
        col *= 0.85;
    } else {
        vec2 p = vec2(uv.x * view_aspect, uv.y);
        vec3 sky = mix(sky_top.rgb, sky_bottom.rgb, smoothstep(0.0, 0.85, uv.y));
        float f1 = fbm(p * 1.7 + vec2(t * 0.018 + seed, -t * 0.004));
        float f2 = fbm(p * 3.9 - vec2(t * 0.032, t * 0.008) + f1 * 1.5);
        // High cloud bands
        float clouds = smoothstep(0.45, 0.85, fbm(vec2(p.x * 0.9 + t * 0.006 + seed, p.y * 3.5)));
        sky = mix(sky, fog.rgb * 0.55, clouds * (1.0 - uv.y) * 0.35);
        // Distant ridges, two layers
        float r1 = 0.60 + 0.07 * fbm(vec2(p.x * 1.2 + seed, seed)) + 0.012 * noise(vec2(p.x * 14.0, seed));
        float r2 = 0.70 + 0.05 * fbm(vec2(p.x * 2.1 - seed, seed * 2.0)) + 0.01 * noise(vec2(p.x * 22.0, seed));
        col = sky;
        col = mix(col, mix(sky_bottom.rgb, fog.rgb, 0.35) * 0.55, smoothstep(r1, r1 + 0.003, uv.y) * 0.8);
        col = mix(col, sky_bottom.rgb * 0.22, smoothstep(r2, r2 + 0.003, uv.y) * 0.95);
        // Low fog over the ridges
        float fogmask = smoothstep(0.42, 1.0, uv.y) * (0.3 + 0.7 * f2 * f2);
        col = mix(col, fog.rgb * 0.6, fogmask * 0.45);
        // The bonfire's glow, low and centre, flickering
        vec2 d = (uv - vec2(0.5, 0.97)) * vec2(view_aspect, 1.5);
        float flick = 0.86 + 0.14 * noise(vec2(t * 2.7, seed)) + 0.05 * noise(vec2(t * 9.0, seed + 3.0));
        col += glow.rgb * exp(-dot(d, d) * 3.2) * 0.5 * flick;
        col += glow.rgb * exp(-dot(d, d) * 0.9) * 0.05 * flick;
    }
    // Vignette
    vec2 v = uv - 0.5;
    v.x *= view_aspect / 1.7778;
    col *= 1.0 - smoothstep(0.32, 0.95, length(v * vec2(1.0, 1.15))) * 0.8;
    // Grain
    col += (hash(uv * vec2(1931.0, 1087.0) + fract(t * 7.13) * 91.0) - 0.5) * 0.022;

    // Reveal: burns in through noise with an ember edge, or a plain fade.
    float a = reveal;
    vec3 edge = vec3(0.0);
    if (dissolve > 0.5) {
        float n = fbm(uv * vec2(view_aspect, 1.0) * 2.6 + seed * 0.37);
        float thr = reveal * 1.25 - 0.12;
        a = 1.0 - smoothstep(thr - 0.035, thr, n);
        float band = smoothstep(thr - 0.11, thr - 0.03, n) * a;
        edge = glow.rgb * band * 1.6 * (1.0 - reveal * reveal);
    }
    COLOR = vec4(col + edge, a);
}
""";
}

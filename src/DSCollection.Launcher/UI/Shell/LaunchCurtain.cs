using DSCollection.Core.Model;
using DSCollection.Launcher.Model.Launch;
using Godot;

namespace DSCollection.Launcher.UI.Shell;

/// <summary>
/// The journey between the launcher and a game: the screen sinks to black around a bonfire flame, "Travelling to
/// Lothric", the launch steps scroll beneath it. On success the flame flares and the curtain lifts once the game has
/// the screen; on failure it shows what stopped the launch and a way back.
/// </summary>
public partial class LaunchCurtain : Control
{
    static readonly Shader FlameShader = new() { Code = FlameCode };

    ColorRect _black = null!;
    Control _content = null!;
    ColorRect _flame = null!;
    Label _title = null!, _status = null!;
    Button _back = null!;

    public event Action? Closed;

    public override void _Ready()
    {
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        MouseFilter = MouseFilterEnum.Stop;
        _black = new ColorRect { Color = new Color(0.01f, 0.008f, 0.006f, 0), AnchorRight = 1, AnchorBottom = 1, MouseFilter = MouseFilterEnum.Ignore };
        AddChild(_black);

        var center = new CenterContainer { AnchorRight = 1, AnchorBottom = 1, MouseFilter = MouseFilterEnum.Ignore };
        AddChild(center);
        var col = Ui.VBox(14);
        col.Alignment = BoxContainer.AlignmentMode.Center;
        center.AddChild(col);
        _content = col;

        var flameBox = new CenterContainer();
        _flame = new ColorRect { CustomMinimumSize = new Vector2(150, 210), Material = new ShaderMaterial { Shader = FlameShader } };
        flameBox.AddChild(_flame);
        col.AddChild(flameBox);
        _title = new Label { HorizontalAlignment = HorizontalAlignment.Center };
        _title.AddThemeFontOverride("font", LauncherTheme.DisplayWide);
        _title.AddThemeFontSizeOverride("font_size", 26);
        _title.AddThemeColorOverride("font_color", LauncherTheme.Bone);
        col.AddChild(_title);
        var rule = new CenterContainer();
        rule.AddChild(Ui.Rule(360, jewel: true));
        col.AddChild(rule);
        _status = Ui.Label("", "ItalicLabel", HorizontalAlignment.Center);
        _status.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _status.CustomMinimumSize = new Vector2(720, 60);
        col.AddChild(_status);
        _back = new Button { Text = "RETURN TO THE BONFIRE", ThemeTypeVariation = "PrimaryButton", Visible = false, SizeFlagsHorizontal = SizeFlags.ShrinkCenter };
        _back.Pressed += Lift;
        col.AddChild(_back);
        Visible = false;
    }

    public void Begin(Game game)
    {
        var style = WorldStyle.For(game);
        ((ShaderMaterial)_flame.Material).SetShaderParameter("tint", style.Glow);
        ((ShaderMaterial)_flame.Material).SetShaderParameter("flare", 0f);
        _title.Text = $"TRAVELLING TO {style.Realm.ToUpperInvariant()}";
        _status.Text = "Preparing your character…";
        _back.Visible = false;
        Visible = true;
        _content.Modulate = new Color(1, 1, 1, 0);
        var t = CreateTween();
        t.TweenProperty(_black, "color:a", 1f, 0.9f).SetTrans(Tween.TransitionType.Sine);
        t.TweenProperty(_content, "modulate:a", 1f, 0.8f).SetTrans(Tween.TransitionType.Sine);
    }

    public void Finish(LaunchOutcome outcome)
    {
        var mat = (ShaderMaterial)_flame.Material;
        if (outcome.Started)
        {
            _title.Text = "THE FLAME IS LIT";
            _status.Text = outcome.Log.LastOrDefault() ?? "";
            var t = CreateTween();
            t.TweenMethod(Callable.From<float>(v => mat.SetShaderParameter("flare", v)), 0f, 1f, 0.6f);
            t.TweenInterval(4.0);
            t.TweenCallback(Callable.From(Lift));
        }
        else
        {
            _title.Text = "THE JOURNEY WAS HALTED";
            _status.Text = string.Join("\n", outcome.Log.TakeLast(4));
            _back.Visible = true;
            _back.GrabFocus();
        }
    }

    public void Fail(string message)
    {
        _title.Text = "THE JOURNEY WAS HALTED";
        _status.Text = message;
        _back.Visible = true;
        _back.GrabFocus();
    }

    void Lift()
    {
        var t = CreateTween();
        t.TweenProperty(_content, "modulate:a", 0f, 0.4f);
        t.TweenProperty(_black, "color:a", 0f, 0.9f).SetTrans(Tween.TransitionType.Sine);
        t.TweenCallback(Callable.From(() => { Visible = false; Closed?.Invoke(); }));
    }

    const string FlameCode = """
shader_type canvas_item;
uniform vec4 tint : source_color = vec4(1.0, 0.55, 0.22, 1.0);
uniform float flare = 0.0;

float hash(vec2 p) { return fract(sin(dot(p, vec2(127.1, 311.7))) * 43758.5453); }
float noise(vec2 p) {
    vec2 i = floor(p), f = fract(p);
    vec2 u = f * f * (3.0 - 2.0 * f);
    return mix(mix(hash(i), hash(i + vec2(1.0, 0.0)), u.x), mix(hash(i + vec2(0.0, 1.0)), hash(i + vec2(1.0, 1.0)), u.x), u.y);
}
float fbm(vec2 p) { float v = 0.0, a = 0.5; for (int i = 0; i < 5; i++) { v += a * noise(p); p *= 2.1; a *= 0.5; } return v; }

void fragment() {
    vec2 uv = UV;
    float y = 1.0 - uv.y;
    float x = (uv.x - 0.5) * 2.0;
    float n = fbm(vec2(x * 2.0, y * 3.0 - TIME * 2.2));
    float width = mix(0.95, 0.08, pow(y, 0.7)) * (0.75 + 0.5 * n) * (1.0 + flare * 0.4);
    float body = smoothstep(width, width * 0.25, abs(x + (n - 0.5) * 0.5 * y));
    body *= smoothstep(1.0, 0.25 - flare * 0.2, y + n * 0.25);
    body *= smoothstep(0.0, 0.08, y);
    vec3 hot = mix(tint.rgb, vec3(1.0, 0.92, 0.75), smoothstep(0.35, 1.0, body) * (1.0 - y * 0.6));
    float glow = exp(-length(vec2(x, (y - 0.1) * 1.6)) * 2.6) * (0.35 + 0.25 * flare);
    // The coiled sword: a dark blade standing in the fire
    float blade = step(abs(x), 0.035) * step(y, 0.62) * step(0.04, y);
    vec3 col = hot * body * 1.6 + tint.rgb * glow;
    col = mix(col, vec3(0.05, 0.04, 0.03), blade * 0.85);
    float a = clamp(body + glow + blade * 0.9, 0.0, 1.0);
    COLOR = vec4(col, a);
}
""";
}

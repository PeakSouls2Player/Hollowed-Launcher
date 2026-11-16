using Godot;

namespace DSCollection.Launcher.UI.Shell;

/// <summary>
/// The Collection's sun (the launcher's own icon, res://icon.png) as a mark inside the launcher: drawn in worn gold,
/// as if stamped or engraved, rather than in the icon's flat red and yellow, which would shout over the games' muted
/// menus. <see cref="Colour"/> lets the icon's own colours through (0 none, 1 all): the header's button warms up under
/// the pointer, the title screen keeps a trace of the red.
/// </summary>
public partial class SunEmblem : TextureRect
{
    const string Code = """
        shader_type canvas_item;
        uniform vec4 tint : source_color = vec4(0.79, 0.65, 0.36, 1.0);
        uniform float colour = 0.0;
        uniform float strength = 1.0;
        void fragment() {
            vec4 c = texture(TEXTURE, UV);
            float l = dot(c.rgb, vec3(0.3, 0.59, 0.11));
            // The rays (dark red) stay deep, the face (yellow) comes up bright: one metal, two depths.
            vec3 metal = tint.rgb * (0.38 + 0.95 * l);
            COLOR = vec4(mix(metal, c.rgb, colour), c.a * strength * COLOR.a);
        }
        """;

    static Shader? _shader;
    readonly ShaderMaterial _material;

    public SunEmblem()
    {
        _shader ??= new Shader { Code = Code };
        _material = new ShaderMaterial { Shader = _shader };
        Material = _material;
        Texture = ResourceLoader.Exists("res://icon.png") ? GD.Load<Texture2D>("res://icon.png") : null;
        ExpandMode = ExpandModeEnum.IgnoreSize;
        StretchMode = StretchModeEnum.KeepAspectCentered;
        TextureFilter = TextureFilterEnum.LinearWithMipmaps;
        MouseFilter = MouseFilterEnum.Ignore;
    }

    /// <summary>How much of the icon's own red and yellow shows through the gold: 0 none, 1 the icon as it is.</summary>
    public float Colour
    {
        set => _material.SetShaderParameter("colour", value);
    }

    /// <summary>The mark's opacity.</summary>
    public float Strength
    {
        set => _material.SetShaderParameter("strength", value);
    }

    public Color Tint
    {
        set => _material.SetShaderParameter("tint", value);
    }
}

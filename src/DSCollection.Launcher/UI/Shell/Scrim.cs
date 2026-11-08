using Godot;

namespace DSCollection.Launcher.UI.Shell;

/// <summary>
/// The backdrop behind a modal (the mode chooser, guides, the setup wizard): the launcher behind it softly blurred and
/// darkened, so the modal reads as the one thing on screen without the page behind it turning into noise. Covers its
/// parent; ignores the mouse unless <see cref="Control.MouseFilter"/> is changed.
/// </summary>
public partial class Scrim : ColorRect
{
    const string Code = """
        shader_type canvas_item;
        uniform sampler2D screen : hint_screen_texture, filter_linear_mipmap;
        uniform float blur = 3.2;
        uniform float dim = 0.82;
        uniform vec3 tint = vec3(0.02, 0.016, 0.012);
        void fragment() {
            vec3 c = textureLod(screen, SCREEN_UV, blur).rgb;
            // A soft vignette keeps the edges darker than the middle, where the modal sits.
            vec2 d = UV - 0.5;
            float v = smoothstep(0.25, 0.85, length(d * vec2(1.2, 1.0)));
            COLOR = vec4(mix(c, tint, clamp(dim + v * 0.12, 0.0, 1.0)), 1.0);
        }
        """;

    static Shader? _shader;

    public Scrim() : this(0.82f, 3.2f) { }

    public Scrim(float dim, float blur = 3.2f)
    {
        _shader ??= new Shader { Code = Code };
        var mat = new ShaderMaterial { Shader = _shader };
        mat.SetShaderParameter("dim", dim);
        mat.SetShaderParameter("blur", blur);
        Material = mat;
        Color = Colors.White;
        AnchorRight = 1;
        AnchorBottom = 1;
        MouseFilter = MouseFilterEnum.Ignore;
    }
}

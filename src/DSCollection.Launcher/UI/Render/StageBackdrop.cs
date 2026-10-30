using Godot;

namespace DSCollection.Launcher.UI.Render;

/// <summary>
/// The backdrop behind a showcase stage that has no page art behind it (the Codex): a warm pool of light behind the
/// model fading to near black at the edges, and a faint lit floor where it stands. Drawn by a shader, so it fits any size.
/// </summary>
public static class StageBackdrop
{
    static Shader? _shader;

    static Shader Shader => _shader ??= new Shader
    {
        Code = """
            shader_type canvas_item;
            uniform vec4 centre : source_color = vec4(0.25, 0.205, 0.16, 1.0);
            uniform vec4 edge : source_color = vec4(0.02, 0.017, 0.014, 1.0);
            uniform vec4 floor_light : source_color = vec4(0.32, 0.25, 0.17, 1.0);
            void fragment() {
                // A pool of light a little above the middle, wider than tall.
                vec2 d = (UV - vec2(0.5, 0.42)) * vec2(1.0, 1.3);
                vec3 col = mix(edge.rgb, centre.rgb, pow(smoothstep(0.9, 0.0, length(d)), 1.4));
                // The floor the model stands on.
                vec2 f = (UV - vec2(0.5, 0.84)) * vec2(1.7, 6.5);
                col += floor_light.rgb * 0.5 * exp(-dot(f, f));
                // A little noise, so the dark gradient does not band.
                float n = fract(sin(dot(FRAGCOORD.xy, vec2(12.9898, 78.233))) * 43758.5453);
                col += (n - 0.5) / 255.0;
                COLOR = vec4(col, 1.0);
            }
            """,
    };

    /// <summary>A rectangle drawing the backdrop; it ignores the mouse, so the stage over it still turns.</summary>
    public static ColorRect Create() => new()
    {
        MouseFilter = Control.MouseFilterEnum.Ignore,
        Material = new ShaderMaterial { Shader = Shader },
    };
}

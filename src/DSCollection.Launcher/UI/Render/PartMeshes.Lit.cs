using Godot;

namespace DSCollection.Launcher.UI.Render;

/// <summary>
/// Characters lit the way FromSoftware's games light them, in their own specular workflow: the albedo is the diffuse
/// colour, the reflectance map (_r) the specular colour (F0), and DS3's gloss map (_s, g_ShininessTexture) how glossy each
/// texel is. Godot's metallic workflow with one roughness for a whole part made armor and skin read as clay: every
/// surface the same dull sheen. Skin (P[ChrCustom_Skin]_SSS and the DS1/DS2 skins) adds light scattered under it (a
/// warm, wrapped falloff at the terminator, as the game's SSS pass gives) because the stage's transparent viewport has
/// no screen-space subsurface scattering. The light is GGX with Smith visibility and Schlick Fresnel, per light.
/// A Hollow's dried skin (<see cref="Hollowing"/>) is a parameter of the same shader.
/// </summary>
public sealed partial class PartMeshes
{
    static readonly Dictionary<(bool Cut, bool Skin), Shader> LitShaders = new();

    // Skin's light scattered under it (the stage's transparent viewport has no screen-space SSS): each channel wraps past the
    // terminator by how far that colour travels in skin, red furthest, so shadow edges and mid-tones go soft and rosy instead
    // of grey (DS3's skin read as beige clay: cheek r/g 1.39 against 1.49-1.68 in the games' own frames). Plus the old faint
    // band of reddened light just past the terminator. A Hollow's dried skin scatters less.
    const string SkinScatter = """
                // Only lights on the viewer's side wrap: a rim light from behind wrapped its red up to 0.42 past the
                // terminator, round onto the front of the chest and arms, and drew a red patch down the DS3 body's sternum
                // and a red fringe along its silhouette.
                float front = smoothstep(-0.5, 0.1, dot(LIGHT, VIEW));
                vec3 wr = sss_wrap.rgb * (1.0 - 0.7 * hollow) * front;
                diffuse = clamp((vec3(ndl) + wr) / (1.0 + wr), 0.0, 1.0);
                float w = clamp((ndl + wrap) / (1.0 + wrap), 0.0, 1.0);
                float s = max(w - d, 0.0);
                diffuse += scatter.rgb * s * (1.0 - s) * 0.6 * (1.0 - 0.7 * hollow) * front;
        """;

    // Skin's second, tighter specular lobe (the oily top layer): a soft sheen on cheeks, forehead and shoulders, low and narrow.
    const string SkinSheen = """
                    float rs = 0.09;
                    float dens = ndh * ndh * (rs - 1.0) + 1.0;
                    float Ds = rs / (PI * dens * dens);
                    float ks = 0.15;
                    float viss = 0.25 / ((ndv * (1.0 - ks) + ks) * (d * (1.0 - ks) + ks));
                    SPECULAR_LIGHT += vec3(0.028 + 0.972 * pow(1.0 - vdh, 5.0)) * skin_sheen * (1.0 - hollow) * (Ds * viss * d) * ATTENUATION * LIGHT_COLOR;
        """;

    /// <summary>The shared lit shader for opaque or cut-out parts, with or without skin scattering.</summary>
    static Shader LitShader(bool cut, bool skin)
    {
        if (LitShaders.TryGetValue((cut, skin), out var known)) return known;
        string code = $$"""
            shader_type spatial;
            render_mode cull_disabled{{(cut ? ", alpha_to_coverage" : "")}};
            uniform sampler2D albedo_tex : source_color, filter_linear_mipmap_anisotropic;
            uniform bool has_albedo = true;
            uniform vec4 tint : source_color = vec4(1.0);
            uniform sampler2D refl_tex : source_color, filter_linear_mipmap_anisotropic;
            uniform bool has_refl = false;
            // Specular colour where there is no reflectance map (skin's 0.028, cloth's 0.04).
            uniform vec3 f0_default = vec3(0.04);
            uniform float refl_gain = 1.0;
            // How the reflectance map is read: 0 its colour (DS3's _r), 1 its luminance, 2 its red channel (DS2's _s).
            uniform int refl_channel = 0;
            uniform sampler2D gloss_tex : hint_default_white, filter_linear_mipmap_anisotropic;
            uniform bool has_gloss = false;
            uniform float gloss_default = 0.35;
            // Which channel of the gloss map is gloss: 0 red (DS3's _s), 1 green (DS2's _s: specular in red, gloss in green), 2 blue (DS3's normal map).
            uniform int gloss_channel = 0;
            uniform float gloss_scale = 1.0;
            uniform sampler2D normal_tex : hint_normal, filter_linear_mipmap_anisotropic;
            uniform bool has_normal = false;
            // A second normal map on UV2, taking over by the vertex alpha (DSR's FaceGen head: FaceGen's on the face, the atlas's beyond).
            uniform sampler2D normal2_tex : hint_normal, filter_linear_mipmap_anisotropic;
            uniform bool has_normal2 = false;
            uniform float cut = 0.5;
            // Skin: the colour light picks up under the skin, and how far it wraps past the terminator.
            uniform vec4 scatter : source_color = vec4(0.80, 0.42, 0.32, 1.0);
            uniform float wrap = 0.35;
            // How far each colour of light wraps past the terminator in skin (red travels furthest), and the sheen lobe's strength.
            uniform vec3 sss_wrap = vec3(0.42, 0.16, 0.10);
            uniform float skin_sheen = 0.35;
            // A Hollow's skin (0 living .. 1 fully hollow) and its dried tone.
            uniform float hollow = 0.0;
            uniform vec4 hollow_tone : source_color = vec4(0.42, 0.37, 0.32, 1.0);
            // DS3's FaceGen face: the skin atlas on the second UV set, and the face's own colour (FaceGenSkin.Map: ratio / 2)
            // on the first, faded out toward the edge where the vertex alpha says the head takes over.
            uniform bool albedo_uv2 = false;
            // Skin baked into ported armour (old games' coloured skin textures): their luminance only, as DS3's grey skin detail.
            uniform bool albedo_grey = false;
            // How much of the albedo's own colour is kept (1 all): the old games' coloured skin textures, drawn as they are.
            uniform float chroma = 1.0;
            uniform sampler2D face_map : hint_default_white, filter_linear_mipmap;
            uniform bool has_face_map = false;
            // How many times each map repeats across the UVs (the material's tiling scale: DS3's chainmail tiles 50 by 40).
            uniform vec2 albedo_tile = vec2(1.0);
            uniform vec2 refl_tile = vec2(1.0);
            uniform vec2 gloss_tile = vec2(1.0);
            uniform vec2 normal_tile = vec2(1.0);
            varying vec3 f0;
            void fragment() {
                vec4 a = has_albedo ? texture(albedo_tex, (albedo_uv2 ? UV2 : UV) * albedo_tile) : vec4(1.0);
                vec3 base = (albedo_grey ? vec3(dot(a.rgb, vec3(0.2126, 0.7152, 0.0722))) : a.rgb) * tint.rgb;
                if (chroma < 1.0) { float cl = dot(base, vec3(0.2126, 0.7152, 0.0722)); base = mix(vec3(cl), base, chroma); }
                if (has_face_map) { base *= mix(texture(face_map, UV).rgb * 2.0, vec3(1.0), clamp(COLOR.a, 0.0, 1.0)); }
                if (hollow > 0.0) {
                    // Dried: the texture's own detail kept (darker in its shadows, sunken), the colour drained toward the tone.
                    float l = dot(base, vec3(0.299, 0.587, 0.114));
                    vec3 dried = hollow_tone.rgb * pow(l / 0.18, 1.15) * 0.18 * mix(0.75, 1.0, smoothstep(0.03, 0.3, l));
                    base = mix(base, mix(dried, base * 0.55, 0.15), hollow);
                }
                ALBEDO = base;
                vec3 rs = has_refl ? texture(refl_tex, UV * refl_tile).rgb : vec3(0.0);
                if (refl_channel == 1) { rs = vec3(dot(rs, vec3(0.2126, 0.7152, 0.0722))); } else if (refl_channel == 2) { rs = vec3(rs.r); }
                f0 = has_refl ? rs * refl_gain : f0_default;
                vec4 gs = texture(gloss_tex, UV * gloss_tile);
                float g = has_gloss ? (gloss_channel == 2 ? gs.b : gloss_channel == 1 ? gs.g : gs.r) * gloss_scale : gloss_default;
                if (hollow > 0.0) { g *= 1.0 - 0.6 * hollow; f0 *= 1.0 - 0.5 * hollow; }
                ROUGHNESS = clamp(1.0 - g, 0.08, 1.0);
                // Godot's ambient light reads these: a plain dielectric of the same strength (F0 = 0.16 * SPECULAR^2).
                METALLIC = 0.0;
                SPECULAR = clamp(sqrt(max(max(f0.r, f0.g), f0.b) / 0.16), 0.0, 1.0);
                if (has_normal) {
                    vec3 nm = texture(normal_tex, UV * normal_tile).rgb;
                    if (has_normal2) { nm = mix(nm, texture(normal2_tex, UV2).rgb, clamp(COLOR.a, 0.0, 1.0)); }
                    NORMAL_MAP = nm;
                }
                {{(cut ? "ALPHA = a.a; ALPHA_SCISSOR_THRESHOLD = cut;" : "")}}            }
            void light() {
                float ndl = dot(NORMAL, LIGHT);
                float d = clamp(ndl, 0.0, 1.0);
                vec3 diffuse = vec3(d);
                {{(skin ? SkinScatter : "")}}
                DIFFUSE_LIGHT += diffuse * ATTENUATION * LIGHT_COLOR / PI;
                if (d > 0.0) {
                    vec3 h = normalize(LIGHT + VIEW);
                    float ndh = clamp(dot(NORMAL, h), 0.0, 1.0);
                    float ndv = clamp(dot(NORMAL, VIEW), 1e-4, 1.0);
                    float vdh = clamp(dot(VIEW, h), 0.0, 1.0);
                    float r = max(ROUGHNESS * ROUGHNESS, 0.003);
                    float r2 = r * r;
                    float den = ndh * ndh * (r2 - 1.0) + 1.0;
                    float D = r2 / (PI * den * den);
                    float k = r * 0.5;
                    float vis = 0.25 / ((ndv * (1.0 - k) + k) * (d * (1.0 - k) + k));
                    // Fresnel toward the roughness's own ceiling, not to white: rough skin turned from the camera
                    // otherwise caught a white streak of rim light down the cheek and temple.
                    vec3 F = f0 + (max(vec3(1.0 - ROUGHNESS), f0) - f0) * pow(1.0 - vdh, 5.0);
                    SPECULAR_LIGHT += F * (D * vis * d) * ATTENUATION * LIGHT_COLOR;
                    {{(skin ? SkinSheen : "")}}
                }
            }
            """;
        return LitShaders[(cut, skin)] = new Shader { Code = code };
    }

    /// <summary>
    /// A part's material in the lit shader: <paramref name="from"/>'s albedo, tint, normal map and cut-out, with the
    /// reflectance and gloss maps when the part has them.
    /// </summary>
    static ShaderMaterial LitMaterial(StandardMaterial3D from, Texture2D? reflectance, Texture2D? gloss, bool skin, bool ds2Specular, Texture2D? normal2 = null, float? glossDefault = null)
    {
        bool cut = from.Transparency == BaseMaterial3D.TransparencyEnum.AlphaScissor;
        var mat = new ShaderMaterial { Shader = LitShader(cut, skin) };
        mat.SetShaderParameter("has_albedo", from.AlbedoTexture != null);
        if (from.AlbedoTexture != null) mat.SetShaderParameter("albedo_tex", from.AlbedoTexture);
        mat.SetShaderParameter("tint", from.AlbedoColor);
        mat.SetShaderParameter("has_refl", reflectance != null);
        if (reflectance != null) mat.SetShaderParameter("refl_tex", reflectance);
        // DS1's and DS2's specular maps are brighter than DS3's F0 (their shaders scale them down); skin's F0 is 0.028.
        mat.SetShaderParameter("refl_gain", ds2Specular ? 0.35f : skin ? 0.6f : 1f);
        mat.SetShaderParameter("f0_default", skin ? new Vector3(0.028f, 0.028f, 0.028f) : new Vector3(0.04f, 0.04f, 0.04f));
        mat.SetShaderParameter("has_gloss", gloss != null);
        if (gloss != null) mat.SetShaderParameter("gloss_tex", gloss);
        // Without a gloss map: skin a soft sheen, metal-bright parts a little glossier than cloth.
        mat.SetShaderParameter("gloss_default", glossDefault ?? (skin ? 0.42f : reflectance != null ? 0.45f : 0.3f));
        bool normal = from.NormalEnabled && from.NormalTexture != null;
        mat.SetShaderParameter("has_normal", normal);
        if (normal) mat.SetShaderParameter("normal_tex", from.NormalTexture);
        mat.SetShaderParameter("has_normal2", normal && normal2 != null);
        if (normal && normal2 != null) mat.SetShaderParameter("normal2_tex", normal2);
        mat.SetShaderParameter("cut", from.AlphaScissorThreshold);
        return mat;
    }

    /// <summary>A copy of a lit skin material drawn <paramref name="amount"/> hollow in <paramref name="tone"/>, for one character only.</summary>
    public static ShaderMaterial? HollowCopy(Material material, float amount, Color tone)
    {
        if (material is not ShaderMaterial lit || !LitShaders.ContainsValue(lit.Shader)) return null;
        var copy = (ShaderMaterial)lit.Duplicate();
        copy.SetShaderParameter("hollow", amount);
        copy.SetShaderParameter("hollow_tone", tone);
        copy.SetMeta(KindMeta, "skin");
        return copy;
    }
}

using DSCollection.Launcher.Model.Models;
using Godot;

namespace DSCollection.Launcher.UI.Render;

/// <summary>
/// Map pieces as the games draw them: the baked light (DS2's GI lightmaps, DS3's DOL maps) on the second UV set instead of our
/// lamps, the two ground layers blended by their mask or the vertex alpha, and the sky dome, sea and painted
/// distant views unlit and out of the fog.
/// </summary>
public sealed partial class PartMeshes
{
    // How bright the baked light is drawn. DS2 stores it as RGBM: colour × alpha × 8.
    public const float LightmapRange = 8f;

    // DS3's two DOL maps: the first is the sun's light reaching each spot (grey), the second's green channel the light
    // bouncing in from around it. Drawn as sun × x + bounce × y, over the scene's own lamps at z. Firelink is a dim,
    // ash-grey ruin lit mostly by its fire: at (1, 2, 0.35) its stone washed out to white, so the maps are kept low.
    // DSC_DOL="x,y,z" overrides them for tuning against the game.
    public static readonly Vector3 DolWeights = ParseDol(System.Environment.GetEnvironmentVariable("DSC_DOL")) ?? new Vector3(0.4f, 0.6f, 0.25f);

    /// <summary>DSC_DOL, when set: the DOL weights to use instead of the hub's own (tuning against the game).</summary>
    public static Vector3? DolOverride => ParseDol(System.Environment.GetEnvironmentVariable("DSC_DOL"));

    static Vector3? ParseDol(string? s)
    {
        var f = (s ?? "").Split(',').Select(x => float.TryParse(x, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : float.NaN).ToArray();
        return f.Length == 3 && f.All(float.IsFinite) ? new Vector3(f[0], f[1], f[2]) : null;
    }

    /// <summary>
    /// DS1's light shafts and mist cards (A10_BG_shaft[Dn]_Add, A10_mist[Dn]_Alp): soft unlit layers the game adds or
    /// blends over the scene. Lit and opaque, Firelink's came out as big white slabs across the sky.
    /// </summary>
    public static bool IsEffect(string mtdFile) =>
        mtdFile.Contains("[Dn]_Add", StringComparison.OrdinalIgnoreCase) || mtdFile.Contains("_mist", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// How much of the scene's own sun and ambient a piece with baked light takes on top of it (DSC_MAP_DIRECT tunes it).
    /// </summary>
    static readonly float BakedDirect = float.TryParse(System.Environment.GetEnvironmentVariable("DSC_MAP_DIRECT"),
        System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var d) ? d : 0.4f;

    // DSC_GI_SRGB=0 reads the GI maps as linear again (comparison).
    static readonly bool GiSrgb = System.Environment.GetEnvironmentVariable("DSC_GI_SRGB") != "0";

    static Shader? _effectAddShader, _effectMixShader;

    const string EffectShader = """
        uniform sampler2D albedo_tex : source_color, filter_linear_mipmap, repeat_enable;
        uniform bool vcol = false;
        uniform float strength = 1.0;
        void fragment() {
            vec4 t = texture(albedo_tex, UV);
            vec4 c = vcol ? COLOR : vec4(1.0);
            ALBEDO = t.rgb * c.rgb;
            ALPHA = clamp(t.a * c.a * strength, 0.0, 1.0);
        }
        """;

    static Shader? _mapShader, _mapBlendShader, _pictureShader, _pictureBlendShader, _seaShader;

    // The sea (DS2 Water[DSB][M]): unlit like the sky over it (the scene's warm ambient and low sun turned lit water
    // into a tan sheet). Deep blue-grey broken up by its drifting texture, the sky's pale grey in the ripples that
    // face away, and a faint warm glint on them. Far out it fades into the sunset at the horizon: faded to grey, its far
    // edge stood out as a flat grey slab across the golden sky in a wide window.
    const string SeaShader = """
        shader_type spatial;
        render_mode unshaded, cull_disabled, fog_disabled;
        uniform sampler2D albedo_tex : source_color, filter_linear_mipmap_anisotropic, repeat_enable;
        uniform sampler2D normal_tex : hint_normal, filter_linear_mipmap_anisotropic, repeat_enable;
        uniform bool has_normal = false;
        uniform vec3 deep : source_color = vec3(0.13, 0.17, 0.2);
        uniform vec3 sky : source_color = vec3(0.6, 0.6, 0.58);
        uniform vec3 glint : source_color = vec3(1.0, 0.8, 0.55);
        uniform vec3 horizon : source_color = vec3(0.64, 0.51, 0.32);
        void fragment() {
            vec2 drift = vec2(TIME * 0.004, TIME * 0.0025);
            float detail = dot(texture(albedo_tex, UV + drift).rgb, vec3(0.3, 0.59, 0.11));
            vec3 n = NORMAL;
            if (has_normal) {
                vec3 t = texture(normal_tex, UV * 1.7 + drift * 3.0).rgb + texture(normal_tex, UV * 0.6 - drift * 2.0).rgb - 1.0;
                n = normalize(NORMAL + (TANGENT * t.x + BINORMAL * t.y) * 0.35);
            }
            float away = 1.0 - clamp(dot(n, VIEW), 0.0, 1.0);
            float far = 1.0 - exp(-length(VERTEX) * 0.0012);
            vec3 col = mix(deep * (0.7 + 0.6 * detail), sky, clamp(pow(away, 4.0) * 0.8, 0.0, 1.0));
            col = mix(col, horizon, clamp(far, 0.0, 1.0));
            ALBEDO = col + glint * pow(away, 12.0) * (1.0 - far) * 0.25;
        }
        """;

    // Sky dome and painted distant views: the texture as it is (times the vertex colour), never lit or hazed.
    const string PictureShader = """
        shader_type spatial;
        render_mode unshaded, fog_disabled, cull_disabled;
        uniform sampler2D albedo_tex : source_color, filter_linear_mipmap_anisotropic, repeat_enable;
        uniform bool cutout = false;
        uniform sampler2D albedo2_tex : source_color, filter_linear_mipmap_anisotropic, repeat_enable;
        uniform bool has_albedo2 = false;
        uniform bool albedo2_on_uv2 = false;
        uniform bool tint = false;
        uniform bool fade = false;
        uniform float tint_scale = 2.0;
        uniform vec4 haze = vec4(0.0);
        uniform vec2 albedo_scale = vec2(1.0);
        uniform vec2 albedo2_scale = vec2(1.0);
        void fragment() {
            vec4 a = texture(albedo_tex, UV * albedo_scale);
            // DS2's [M] skies paint between two textures by vertex alpha (the sky into the distant mountains, the cloud
            // cap). The second texture is laid out on the mesh's second UV set: on the first, enkei2's mountains were
            // smeared into flat slabs and wedges across the sky.
            // The second texture is laid over the first by the vertex alpha and its own alpha (the mountains' silhouette);
            // the sky under it stays whole (cutting by its alpha punched holes through the sky).
            if (has_albedo2) {
                vec4 b = texture(albedo2_tex, (albedo2_on_uv2 ? UV2 : UV) * albedo2_scale);
                a.rgb = mix(a.rgb, b.rgb, clamp(COLOR.a * b.a, 0.0, 1.0));
            }
            if (cutout && a.a < 0.5) discard;
            #ifdef BLEND
            // Soft layers (DS2's kumo cloud sheet) fade out by their vertex alpha: drawn at full strength, its edge stood
            // as a hard panel across the sunset.
            ALPHA = a.a * (fade ? COLOR.a : 1.0);
            #endif
            // Vertex colours are stored halved (0.5 = as painted).
            // DS2's vertex colours are stored halved (0.5 = as painted); DS1's are not (tint_scale 1).
            ALBEDO = tint ? a.rgb * min(COLOR.rgb * tint_scale, vec3(1.5)) : a.rgb;
            // DS1's light-scattering sky (Sky[Dn]_LS) is drawn through the area's haze: the bare texture is a dark dusk.
            ALBEDO = mix(ALBEDO, haze.rgb, haze.a);
        }
        """;

    const string MapShaderBody = """
        uniform sampler2D albedo_tex : source_color, filter_linear_mipmap_anisotropic, repeat_enable;
        uniform sampler2D albedo2_tex : source_color, filter_linear_mipmap_anisotropic, repeat_enable;
        uniform sampler2D mask_tex : filter_linear_mipmap, repeat_enable;
        uniform sampler2D normal_tex : hint_normal, filter_linear_mipmap_anisotropic, repeat_enable;
        uniform sampler2D light_tex : filter_linear_mipmap, repeat_disable;
        uniform sampler2D light2_tex : filter_linear_mipmap, repeat_disable;
        uniform bool has_dol = false;
        // The material's tiling: how often each texture repeats across its UVs.
        uniform vec2 albedo_scale = vec2(1.0);
        uniform vec2 albedo2_scale = vec2(1.0);
        uniform vec2 normal_scale = vec2(1.0);
        uniform vec2 mask_scale = vec2(1.0);
        uniform vec3 dol_weights = vec3(0.4, 0.6, 0.25);
        // The DOL maps' colour and contrast (the hub's look sets them when it is shown): the sun map raised to
        // dol_curve so lit patches stand out of the dark, tinted like the place's daylight; the bounce tinted too.
        uniform vec3 dol_sun_tint = vec3(1.0);
        uniform vec3 dol_bounce_tint = vec3(1.0);
        uniform float dol_curve = 1.0;
        uniform bool has_albedo2 = false;
        uniform bool has_layer_uv = false;
        uniform bool has_mask = false;
        uniform bool has_normal = false;
        uniform bool has_light = false;
        uniform bool cutout = false;
        uniform float light_range = 8.0;
        uniform vec4 light_rect = vec4(1.0, 1.0, 0.0, 0.0);
        uniform float light_gain = 1.0;
        uniform bool light_srgb = false;
        uniform float direct = 0.4;
        // The bonfire's ash (GroundLight): the ground's baked light texel under it in place of a lightmap (GI: rgba; DOL: the
        // sun map's rgb and the bounce map's green in a), its skirt faded out by the vertex alpha, and the fire's near field
        // eased above near_knee (light()).
        uniform bool has_probe = false;
        uniform vec4 probe_light = vec4(0.0);
        uniform bool vertex_alpha = false;
        uniform float near_knee = 1.5;
        varying vec4 vcol;
        varying vec2 layer_uv;

        void vertex() {
            vcol = COLOR;
            layer_uv = has_layer_uv ? CUSTOM0.xy : UV;
        }

        void fragment() {
            vec4 a = texture(albedo_tex, UV * albedo_scale);
            if (has_albedo2) {
                // The vertex alpha paints between the layers (0: the first, 1: the second); the mask breaks up the edge.
                float w = vcol.a;
                if (has_mask) w = clamp(w * 2.0 - 1.0 + texture(mask_tex, UV * mask_scale).r, 0.0, 1.0);
                vec4 b = texture(albedo2_tex, layer_uv * albedo2_scale);
                a = mix(a, b, w);
            }
            vec3 col = a.rgb;
            if (cutout && a.a < 0.5) discard;
            #ifdef BLEND
            ALPHA = a.a * (vertex_alpha ? vcol.a : 1.0);
            #endif
            {
                ALBEDO = col * direct;
                if (has_normal) NORMAL_MAP = texture(normal_tex, UV * normal_scale).rgb;
                ROUGHNESS = 0.85;
                SPECULAR = 0.25;
                if (has_dol) {
                    vec2 luv = UV2 * light_rect.xy + light_rect.zw;
                    vec3 sun = pow(has_probe ? probe_light.rgb : texture(light_tex, luv).rgb, vec3(dol_curve));
                    float bounce = has_probe ? probe_light.a : texture(light2_tex, luv).g;
                    ALBEDO = col * dol_weights.z;
                    EMISSION = col * (sun * dol_sun_tint * dol_weights.x + bounce * dol_bounce_tint * dol_weights.y) * light_gain;
                } else if (has_light) {
                    vec4 g = has_probe ? probe_light : texture(light_tex, UV2 * light_rect.xy + light_rect.zw);
                    // DS2's GI maps are gamma encoded: read as linear, their mid-tones came out too bright and Majula's
                    // cliffs and walls flat and pale. Decoded, the shaded sides fall dark; twice the gain keeps the
                    // sunlit faces where they were.
                    if (light_srgb) g.rgb = pow(g.rgb, vec3(2.2)) * 2.0;
                    EMISSION = col * g.rgb * g.a * light_range * light_gain;
                } else {
                    // No baked light (objects, unbaked pieces): lit by the scene like any model.
                    ALBEDO = col;
                }
            }
        }
        #ifdef PROBE
        // The fire's light sits a few centimetres above the ash, where Godot's falloff (distance^-attenuation) grows many
        // times brighter than on the ground a metre out: the mound blew out to a flat pale heap. Above the knee the light
        // is eased (k + (a - k) k / a, never past 2k), so the ash still brightens toward the fire in a soft gradient.
        void light() {
            float att = ATTENUATION > near_knee ? near_knee + (ATTENUATION - near_knee) * near_knee / ATTENUATION : ATTENUATION;
            DIFFUSE_LIGHT += LIGHT_COLOR * clamp(dot(NORMAL, LIGHT), 0.0, 1.0) * att / PI;
        }
        #endif
        """;

    static Shader? _probeShader, _probeBlendShader;

    static Shader MapShader(bool blend, bool probe = false)
    {
        if (probe) return blend
            ? _probeBlendShader ??= new Shader { Code = "shader_type spatial;\nrender_mode cull_disabled, depth_draw_never, blend_mix;\n#define BLEND\n#define PROBE\n" + MapShaderBody }
            : _probeShader ??= new Shader { Code = "shader_type spatial;\nrender_mode cull_disabled;\n#define PROBE\n" + MapShaderBody };
        if (blend) return _mapBlendShader ??= new Shader
        {
            Code = "shader_type spatial;\nrender_mode cull_disabled, depth_draw_never, blend_mix;\n#define BLEND\n" + MapShaderBody,
        };
        return _mapShader ??= new Shader { Code = "shader_type spatial;\nrender_mode cull_disabled;\n" + MapShaderBody };
    }

    /// <summary>
    /// A map piece's mesh with the game's own light: like <see cref="Build"/>, plus the second UV set and vertex colours,
    /// and map materials. <paramref name="far"/>: sky, sea or distant view (unlit, no fog, no shadows).
    /// </summary>
    /// <param name="ground">The bonfire's ash: lit with the ground's baked light under it (<see cref="GroundLight"/>),
    /// faded by its vertex alpha, with the fire's near field eased. Null for map pieces.</param>
    public ArrayMesh? BuildMap(PartModel model, IReadOnlyList<PartMesh> meshes, bool far, float lightGain = 1f, GroundLight? ground = null)
    {
        var mesh = new ArrayMesh();
        foreach (var m in meshes)
        {
            var arrays = new Godot.Collections.Array();
            arrays.Resize((int)Mesh.ArrayType.Max);
            arrays[(int)Mesh.ArrayType.Vertex] = ToVector3(m.Positions);
            arrays[(int)Mesh.ArrayType.Normal] = ToVector3(m.Normals);
            arrays[(int)Mesh.ArrayType.TexUV] = ToVector2(m.Uvs);
            if (m.LightUvs != null) arrays[(int)Mesh.ArrayType.TexUV2] = ToVector2(m.LightUvs);
            // The second ground layer's UVs ride in CUSTOM0 (RG float).
            // Positions, normals, tangents and UVs stored at 16 bits (millimetres across a hub): half the size in memory
            // and in the hub cache, which reached 2 GB for DS3's Firelink.
            Mesh.ArrayFormat format = Mesh.ArrayFormat.FlagCompressAttributes;
            if (m.LayerUvs != null)
            {
                arrays[(int)Mesh.ArrayType.Custom0] = m.LayerUvs;
                format |= (Mesh.ArrayFormat)((long)Mesh.ArrayCustomFormat.RgFloat << (int)Mesh.ArrayFormat.FormatCustom0Shift);
            }
            if (m.Colors != null) arrays[(int)Mesh.ArrayType.Color] = ToColors(m.Colors);
            bool tangents = HasTangents(m.Tangents);
            if (tangents) arrays[(int)Mesh.ArrayType.Tangent] = m.Tangents;
            arrays[(int)Mesh.ArrayType.Index] = m.Indices;
            mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays, flags: format);
            mesh.SurfaceSetMaterial(mesh.GetSurfaceCount() - 1, MapMaterial(model, m, tangents, far, lightGain, ground));
        }
        return mesh.GetSurfaceCount() == 0 ? null : mesh;
    }

    Material MapMaterial(PartModel model, PartMesh m, bool tangents, bool far, float lightGain, GroundLight? ground)
    {
        var info = m.Material < model.Materials.Count ? model.Materials[m.Material] : null;
        string mtd = info?.MtdFile ?? "";
        // DS1/DS2 NoLit[...], DS3 M[A]_NoLight / M[A]_al_NoLight (the sky dome, the far mountain ring).
        bool noLit = mtd.StartsWith("NoLit", StringComparison.OrdinalIgnoreCase) || mtd.Contains("NoLight", StringComparison.OrdinalIgnoreCase);
        bool water = mtd.StartsWith("Water", StringComparison.OrdinalIgnoreCase) || mtd.StartsWith("Sea", StringComparison.OrdinalIgnoreCase);
        // DS3 names its alpha-blended materials ..._al_... (the sky dome's soft upper layer).
        bool blend = mtd.Contains("_Alp.", StringComparison.OrdinalIgnoreCase) || mtd.Contains("_al_", StringComparison.OrdinalIgnoreCase) || water;
        bool cutout = mtd.Contains("_Alp_1bit", StringComparison.OrdinalIgnoreCase) || mtd.Contains("Edge", StringComparison.OrdinalIgnoreCase)
                      || mtd.Contains("Grass", StringComparison.OrdinalIgnoreCase);
        // The sky dome and the painted distant views are pictures: drawn as they are, tinted by their vertex colours,
        // and kept out of the haze that softens everything nearer.
        // enkei* are painted distant views, but a few are rock layers in baked pieces: those keep their light.
        bool painted = info?.Lightmap == null && ((info?.Albedo ?? "").Contains("enkei", StringComparison.OrdinalIgnoreCase) || (info?.Albedo ?? "").Contains("sky", StringComparison.OrdinalIgnoreCase)
            // DS1's sky dome and its cloud layer (A10_02_m9000_Sky[Dn]_LS, ..._cloud[DB]_Alp).
            || (far && (mtd.Contains("Sky", StringComparison.OrdinalIgnoreCase) || mtd.Contains("cloud", StringComparison.OrdinalIgnoreCase))));
        if (ground != null) return GroundLitMaterial(model, m, info, tangents, blend, cutout, lightGain, ground);
        if (IsEffect(mtd))
        {
            bool add = mtd.Contains("_Add", StringComparison.OrdinalIgnoreCase);
            var fx = new ShaderMaterial
            {
                Shader = add
                    ? _effectAddShader ??= new Shader { Code = "shader_type spatial;\nrender_mode unshaded, cull_disabled, depth_draw_never, blend_add, fog_disabled, shadows_disabled;\n" + EffectShader }
                    : _effectMixShader ??= new Shader { Code = "shader_type spatial;\nrender_mode unshaded, cull_disabled, depth_draw_never, blend_mix, shadows_disabled;\n" + EffectShader },
            };
            if (info?.Albedo is string fa && Texture(model, fa, normalMap: false, keepAlpha: true) is { } ft) fx.SetShaderParameter("albedo_tex", ft);
            fx.SetShaderParameter("vcol", m.Colors != null);
            // Shafts are a faint glow in the game; the mist a thin veil.
            fx.SetShaderParameter("strength", add ? 0.35f : 0.6f);
            Trace(model, m, add ? "effect-add" : "effect-blend");
            return fx;
        }
        if (noLit || painted)
        {
            // Soft cloud layers blend; one-bit cut-outs and solid skies are drawn opaque.
            bool soft = blend && !cutout;
            var picture = new ShaderMaterial
            {
                Shader = soft ? _pictureBlendShader ??= new Shader { Code = PictureShader.Replace("cull_disabled;", "cull_disabled, depth_draw_never, blend_mix;\n#define BLEND") }
                              : _pictureShader ??= new Shader { Code = PictureShader },
            };
            if (info?.Albedo is string pa && Texture(model, pa, normalMap: false, keepAlpha: true) is { } pt) picture.SetShaderParameter("albedo_tex", pt);
            if (m.Colors != null && info?.Albedo2 is string pa2 && Texture(model, pa2, normalMap: false, keepAlpha: true) is { } pt2)
            {
                picture.SetShaderParameter("albedo2_tex", pt2);
                picture.SetShaderParameter("has_albedo2", true);
                picture.SetShaderParameter("albedo2_on_uv2", m.LightUvs != null);
            }
            if (info?.Tiling != null)
            {
                var (u1, v1) = info.TilingOf(0);
                var (u2, v2) = info.TilingOf(1);
                picture.SetShaderParameter("albedo_scale", new Vector2(u1, v1));
                picture.SetShaderParameter("albedo2_scale", new Vector2(u2, v2));
            }
            // Painted views cut their silhouettes by the texture's alpha whatever their MTD says (opaque skies have none).
            picture.SetShaderParameter("cutout", !soft && !(m.Colors != null && info?.Albedo2 != null));
            // DS2's soft NoLit layers carry their opacity in the vertex alpha (0 at the edges).
            // DS1's cloud sheet (A10_..._cloud[DB]_Alp) too.
            bool ds1 = mtd.Length > 3 && mtd[0] is 'A' or 'a' && char.IsDigit(mtd[1]) && char.IsDigit(mtd[2]);
            picture.SetShaderParameter("fade", soft && m.Colors != null
                && (mtd.StartsWith("NoLit", StringComparison.OrdinalIgnoreCase) || mtd.Contains("cloud", StringComparison.OrdinalIgnoreCase)));
            picture.SetShaderParameter("tint_scale", ds1 ? 1f : 2f);
            // Firelink's pale overcast: the scattering the game lays over its sky.
            if (mtd.Contains("_LS", StringComparison.OrdinalIgnoreCase)) picture.SetShaderParameter("haze", new Vector4(0.66f, 0.7f, 0.7f, 0.6f));
            picture.SetShaderParameter("tint", m.Colors != null);
            Trace(model, m, soft ? "picture-blend" : "picture");
            return picture;
        }
        if (water)
        {
            var sea = new ShaderMaterial { Shader = _seaShader ??= new Shader { Code = SeaShader } };
            if (info?.Albedo is string sa && Texture(model, sa, normalMap: false) is { } st) sea.SetShaderParameter("albedo_tex", st);
            if (tangents && info?.Normal is string sn && Texture(model, sn, normalMap: true) is { } snt)
            {
                sea.SetShaderParameter("normal_tex", snt);
                sea.SetShaderParameter("has_normal", true);
            }
            Trace(model, m, "sea");
            return sea;
        }
        var mat = new ShaderMaterial { Shader = MapShader(blend) };
        if (info?.Tiling != null)
        {
            foreach (var (slot, name) in new[] { (0, "albedo_scale"), (1, "albedo2_scale"), (2, "normal_scale"), (3, "mask_scale") })
            {
                var (u, v) = info.TilingOf(slot);
                mat.SetShaderParameter(name, new Vector2(u, v));
            }
        }
        if (info?.Albedo is string a && Texture(model, a, normalMap: false, keepAlpha: true) is { } albedo) mat.SetShaderParameter("albedo_tex", albedo);
        if (info?.Albedo2 is string a2 && Texture(model, a2, normalMap: false, keepAlpha: true) is { } albedo2)
        {
            mat.SetShaderParameter("albedo2_tex", albedo2);
            mat.SetShaderParameter("has_albedo2", true);
            if (info.BlendMask is string bm && Texture(model, bm, normalMap: false) is { } mask)
            {
                mat.SetShaderParameter("mask_tex", mask);
                mat.SetShaderParameter("has_mask", true);
            }
        }
        if (tangents && info?.Normal is string n && Texture(model, n, normalMap: true) is { } normal)
        {
            mat.SetShaderParameter("normal_tex", normal);
            mat.SetShaderParameter("has_normal", true);
        }
        // Pieces placed many times (rocks, plants) name a tiny white stand-in; their placements' light comes from the
        // shared atlases (LightmapRect). One with neither is lit by the scene like an object.
        // DS3's DOL atlases are small (64×32 for a rock), so any size counts when the second map is there too.
        if (m.LightUvs != null && info?.Lightmap2 is string l2 && Texture(model, info.Lightmap!, normalMap: false) is { } sun
            && Texture(model, l2, normalMap: false) is { } bounce)
        {
            mat.SetShaderParameter("light_tex", sun);
            mat.SetShaderParameter("light2_tex", bounce);
            mat.SetShaderParameter("has_dol", true);
            mat.SetShaderParameter("dol_weights", DolWeights);
            if (info.LightmapRect is { Length: 4 } r) mat.SetShaderParameter("light_rect", new Vector4(r[0], r[1], r[2], r[3]));
        }
        else if (m.LightUvs != null && info?.Lightmap is string l && Texture(model, l, normalMap: false) is { } light && light.GetWidth() > 32)
        {
            mat.SetShaderParameter("light_tex", light);
            mat.SetShaderParameter("has_light", true);
            if (info.LightmapRect is { Length: 4 } r) mat.SetShaderParameter("light_rect", new Vector4(r[0], r[1], r[2], r[3]));
            Trace(model, m, "map-light");
        }
        else if (DrawnLog != null)
        {
            // has_light left off: say whether a lightmap was there but 32 px or less.
            bool small = m.LightUvs != null && info?.Lightmap is string ls && Texture(model, ls, normalMap: false) is { } t && t.GetWidth() <= 32;
            Trace(model, m, "map-unlit", small);
        }
        if (mat.GetShaderParameter("has_dol").AsBool()) Trace(model, m, "map-dol");
        mat.SetShaderParameter("has_layer_uv", m.LayerUvs != null);
        mat.SetShaderParameter("light_range", LightmapRange);
        mat.SetShaderParameter("light_gain", lightGain);
        mat.SetShaderParameter("direct", BakedDirect);
        mat.SetShaderParameter("light_srgb", GiSrgb);
        mat.SetShaderParameter("cutout", cutout);
        return mat;
    }

    /// <summary>
    /// The light a bonfire's ash takes from the ground under it (<see cref="BuildMap"/>'s <c>ground</c>): the baked texel
    /// there as the map shader reads it, DS3's two DOL maps (<paramref name="Dol"/>: sun rgb, bounce in w) or DS2's GI map
    /// (<paramref name="Gi"/>). Neither (DSR's Firelink has no baked ground): the scene's lights alone, as on its ground.
    /// </summary>
    public sealed record GroundLight(bool Dol, bool Gi, Vector4 Texel)
    {
        public static readonly GroundLight Unbaked = new(false, false, Vector4.Zero);
    }

    /// <summary>The bonfire's ash in the map shader, lit like the ground under it (see <see cref="GroundLight"/>).</summary>
    Material GroundLitMaterial(PartModel model, PartMesh m, PartMaterial? info, bool tangents, bool blend, bool cutout, float lightGain, GroundLight ground)
    {
        // DS1's and DS2's ash skirts and decals (..._Alp) are blended in the game, by the texture's alpha and the vertex
        // alpha; cut at 0.5 and drawn solid they ended in a hard pale rim.
        var mat = new ShaderMaterial { Shader = MapShader(blend, probe: true) };
        if (info?.Albedo is string a && Texture(model, a, normalMap: false, keepAlpha: true) is { } albedo) mat.SetShaderParameter("albedo_tex", albedo);
        if (tangents && info?.Normal is string n && Texture(model, n, normalMap: true) is { } normal)
        {
            mat.SetShaderParameter("normal_tex", normal);
            mat.SetShaderParameter("has_normal", true);
        }
        mat.SetShaderParameter("has_probe", ground.Dol || ground.Gi);
        mat.SetShaderParameter("probe_light", ground.Texel);
        mat.SetShaderParameter("has_dol", ground.Dol);
        if (ground.Dol) mat.SetShaderParameter("dol_weights", DolWeights);
        mat.SetShaderParameter("has_light", ground.Gi);
        mat.SetShaderParameter("vertex_alpha", m.Colors != null);
        mat.SetShaderParameter("near_knee", NearKnee);
        mat.SetShaderParameter("light_range", LightmapRange);
        mat.SetShaderParameter("light_gain", lightGain);
        // Without baked ground (DSR) the ash takes the scene's lights in full, as the ground there does.
        mat.SetShaderParameter("direct", ground.Gi ? BakedDirect : 1f);
        mat.SetShaderParameter("light_srgb", GiSrgb);
        // DS3's object albedos (M[ARSN]...) cut out by their alpha, as on the character path: drawn solid, the bowl's cards
        // showed as a dark square beside it.
        mat.SetShaderParameter("cutout", cutout || !blend && KindsOf(info?.Mtd ?? "").Cutout);
        Trace(model, m, blend ? "ground-lit-blend" : "ground-lit");
        return mat;
    }

    /// <summary>Where the fire's light on the ash starts to ease off (attenuation; DSC_NEAR_KNEE tunes it).</summary>
    static readonly float NearKnee = float.TryParse(System.Environment.GetEnvironmentVariable("DSC_NEAR_KNEE"),
        System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var k) ? k : 1.5f;

    /// <summary>
    /// The colour of texture <paramref name="name"/> at (<paramref name="u"/>, <paramref name="v"/>) (clamped), averaged
    /// over the 3 x 3 texels round it; null when it cannot be read. For one-off reads (a hub's ground light).
    /// </summary>
    public Color? Texel(PartModel model, string name, float u, float v)
    {
        if (!model.Textures.TryGetValue(name, out var dds)) return null;
        var key = model.Name + "/" + name + "#texel";
        if (!_texelImages.TryGetValue(key, out var image))
        {
            image = Decode(key, dds, normalMap: false, keepAlpha: true, new Image());
            if (image != null)
            {
                if (image.IsCompressed()) image.Decompress();
                image.ClearMipmaps();
                image.Convert(Image.Format.Rgba8);
            }
            _texelImages[key] = image;
        }
        if (image == null || image.GetWidth() == 0) return null;
        int w = image.GetWidth(), h = image.GetHeight();
        int cx = Math.Clamp((int)(u * w), 0, w - 1), cy = Math.Clamp((int)(v * h), 0, h - 1);
        var sum = new Color(0, 0, 0, 0);
        int count = 0;
        for (int y = Math.Max(0, cy - 1); y <= Math.Min(h - 1, cy + 1); y++)
            for (int x = Math.Max(0, cx - 1); x <= Math.Min(w - 1, cx + 1); x++, count++)
                sum += image.GetPixel(x, y);
        return sum / count;
    }

    readonly Dictionary<string, Image?> _texelImages = new();

    /// <summary>Drops the images <see cref="Texel"/> decoded (once a hub's ground light is read).</summary>
    public void ForgetTexels() => _texelImages.Clear();

    /// <summary>
    /// With DSC_HUB_DUMP set: the shader path each map mesh was given (picture, picture-blend, sea, map-dol, map-light,
    /// map-unlit), for <see cref="DSCollection.Launcher.Model.Hubs.HubDump"/>. Null otherwise.
    /// </summary>
    public static readonly Dictionary<(PartModel, PartMesh), DSCollection.Launcher.Model.Hubs.HubDump.Drawn>? DrawnLog =
        DSCollection.Launcher.Model.Hubs.HubDump.Enabled ? new() : null;

    static void Trace(PartModel model, PartMesh m, string path, bool lightSkippedSmall = false)
    {
        if (DrawnLog != null) lock (DrawnLog) DrawnLog[(model, m)] = new(path, lightSkippedSmall);
    }

    static Color[] ToColors(float[] f)
    {
        var c = new Color[f.Length / 4];
        for (int i = 0; i < c.Length; i++) c[i] = new Color(f[i * 4], f[i * 4 + 1], f[i * 4 + 2], f[i * 4 + 3]);
        return c;
    }
}

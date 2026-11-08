using System.Globalization;
using DSCollection.Core.Model;
using DSCollection.Launcher.Model.Saves;
using Godot;

namespace DSCollection.Launcher.UI.Render;

/// <summary>
/// The hollowed look on a built character: its skin materials (PartMeshes tags them "skin") get a per-instance override
/// that draws the same textures drained of colour toward a dried, per-game tone, rougher and with less blood under the
/// skin, in proportion to the character's hollowing (HumanityState.Hollowing, 0 living .. 1 fully hollow). Eyes and hair
/// are left as they are. A living character is drawn unchanged.
///
/// Approximate (docs/hollowing.md): none of the three games ships its hollow face as a part this build path can load.
/// DSR has no hollow head or texture (FC_M_9000 is the stock head; FaceGen.fgbnd holds only living textures), so DS1's
/// hollowing is done at run time; DS2's and DS3's face parts are in the packed archives. The tones are calibrated by eye
/// to each game's hollow: DS1 leathery brown-grey, DS2 ashen grey, DS3 dark and dried.
/// DSC_FORCE_HOLLOW=0..1 forces the amount (screenshots).
/// </summary>
public static class Hollowing
{
    /// <summary>DSC_FORCE_HOLLOW as 0..1, or null when unset or unreadable.</summary>
    public static float? Forced { get; } =
        float.TryParse(System.Environment.GetEnvironmentVariable("DSC_FORCE_HOLLOW"), NumberStyles.Float, CultureInfo.InvariantCulture, out float f)
            ? Math.Clamp(f, 0f, 1f) : null;

    /// <summary>
    /// How hollow <paramref name="character"/> is drawn: 0 while the Appearance page shows its living look (<see cref="ShowLiving"/>),
    /// else the forced amount, else the state read from its save, else 0.
    /// </summary>
    public static float Of(GameCharacter character) =>
        Living.TryGetValue(character, out _) ? 0 : Forced ?? (float)(HumanityCarry.Of(character)?.Hollowing ?? 0);

    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<GameCharacter, object> Living = new();

    /// <summary>
    /// Draws <paramref name="character"/> living (true) or as its save says (false). The Appearance page shows the living
    /// look, as the games' own creators do, so skin tone and face can be judged; hollowing would drain the skin's colour.
    /// </summary>
    public static void ShowLiving(GameCharacter character, bool living)
    {
        if (living) Living.AddOrUpdate(character, true);
        else Living.Remove(character);
    }

    /// <summary>Fully hollow skin: the tone the drained skin is coloured with (its luminance times this), and how much of the
    /// skin's back-light (blood) stays.</summary>
    static (Color Tone, float Backlight) Look(Game presentation) => presentation switch
    {
        // DS1 grey-brown: the same lightness as (0.68, 0.60, 0.51), less red (R/B 1.16, was 1.33).
        Game.Dsr => (new Color(0.65f, 0.61f, 0.56f), 0.2f),
        Game.Ds2 => (new Color(0.74f, 0.73f, 0.71f), 0.15f),
        _ => (new Color(0.60f, 0.54f, 0.48f), 0.1f),
    };

    /// <summary>
    /// The dried skin's tone in the lit shader, per game: DS3's hollow is dark and grey-brown, DS2's ashen, DS1's leathery.
    /// Darker than the drained copy's tones: those are multiplied by the albedo's lightness, these by a mid grey.
    /// </summary>
    static Color Dried(Game presentation) => presentation switch
    {
        // DS1 grey-brown and dried, not tanned: (0.50, 0.42, 0.34), R/B 1.47, drew a Hollow orange. Same luminance.
        Game.Dsr => new Color(0.47f, 0.43f, 0.38f),
        Game.Ds2 => new Color(0.46f, 0.45f, 0.43f),
        _ => new Color(0.40f, 0.35f, 0.30f),
    };

    /// <summary>Restyles the skin under <paramref name="root"/> for <paramref name="amount"/> (0..1) of hollowing as
    /// <paramref name="presentation"/> draws it. Call after the meshes are added; 0 does nothing.</summary>
    public static void Apply(Node root, Game presentation, float amount)
    {
        if (amount <= 0.001f) return;
        var (tone, backlight) = Look(presentation);
        foreach (var mi in Meshes(root))
        {
            if (mi.Mesh == null) continue;
            for (int s = 0; s < mi.Mesh.GetSurfaceCount(); s++)
            {
                var mat = mi.GetSurfaceOverrideMaterial(s) ?? mi.Mesh.SurfaceGetMaterial(s);
                // Materials are shared between views (PartMeshes caches them), so the override is on this instance only.
                if (PartMeshes.KindOf(mat) != "skin") continue;
                // Skin in the lit shader hollows in place (the same light, drained and dried); other skins get the
                // drained copy below.
                if (PartMeshes.HollowCopy(mat, amount, Dried(presentation)) is { } lit) mi.SetSurfaceOverrideMaterial(s, lit);
                else if (mat is BaseMaterial3D skin) mi.SetSurfaceOverrideMaterial(s, Hollow(skin, amount, tone, backlight));
            }
        }
    }

    static ShaderMaterial Hollow(BaseMaterial3D skin, float amount, Color tone, float backlight)
    {
        bool cut = skin.Transparency == BaseMaterial3D.TransparencyEnum.AlphaScissor;
        var m = new ShaderMaterial { Shader = cut ? _cut ??= Make(true) : _opaque ??= Make(false) };
        m.SetShaderParameter("albedo", skin.AlbedoColor);
        m.SetShaderParameter("has_albedo_tex", skin.AlbedoTexture != null);
        if (skin.AlbedoTexture != null) m.SetShaderParameter("albedo_tex", skin.AlbedoTexture);
        bool normal = skin.NormalEnabled && skin.NormalTexture != null;
        m.SetShaderParameter("has_normal_tex", normal);
        if (normal) m.SetShaderParameter("normal_tex", skin.NormalTexture);
        m.SetShaderParameter("normal_scale", skin.NormalScale);
        m.SetShaderParameter("uv_scale", skin.Uv1Scale);
        m.SetShaderParameter("uv_offset", skin.Uv1Offset);
        m.SetShaderParameter("roughness", Mathf.Lerp(skin.Roughness, 0.93f, amount));
        m.SetShaderParameter("specular", Mathf.Lerp(skin.MetallicSpecular, 0.25f, amount));
        m.SetShaderParameter("backlight", skin.BacklightEnabled ? skin.Backlight * Mathf.Lerp(1f, backlight, amount) : Colors.Black);
        m.SetShaderParameter("rim", skin.RimEnabled ? Mathf.Lerp(skin.Rim, 0.06f, amount) : 0f);
        m.SetShaderParameter("rim_tint", skin.RimTint);
        m.SetShaderParameter("alpha_cut_at", skin.AlphaScissorThreshold);
        m.SetShaderParameter("hollow", amount);
        m.SetShaderParameter("hollow_tone", tone);
        m.SetMeta(PartMeshes.KindMeta, "skin");
        return m;
    }

    static Shader? _opaque, _cut;

    // Drained skin: the albedo's luminance, coloured by the tone and a little darker in the shadows of the texture
    // (sunken), mixed in by the hollowing. Everything else follows the living material.
    static Shader Make(bool cut) => new()
    {
        Code = $$"""
        shader_type spatial;
        render_mode blend_mix, depth_draw_opaque, cull_back, diffuse_burley, specular_schlick_ggx;
        uniform vec4 albedo : source_color = vec4(1.0);
        uniform bool has_albedo_tex;
        uniform sampler2D albedo_tex : source_color, filter_linear_mipmap_anisotropic, repeat_enable;
        uniform bool has_normal_tex;
        uniform sampler2D normal_tex : hint_normal, filter_linear_mipmap_anisotropic, repeat_enable;
        uniform float normal_scale = 1.0;
        uniform vec3 uv_scale = vec3(1.0);
        uniform vec3 uv_offset = vec3(0.0);
        uniform float roughness = 0.9;
        uniform float specular = 0.5;
        uniform vec4 backlight : source_color = vec4(0.0);
        uniform float rim = 0.0;
        uniform float rim_tint = 0.5;
        uniform float alpha_cut_at = 0.5;
        uniform float hollow = 0.0;
        uniform vec4 hollow_tone : source_color = vec4(0.8, 0.75, 0.7, 1.0);
        void fragment() {
            vec2 uv = UV * uv_scale.xy + uv_offset.xy;
            vec4 c = albedo;
            if (has_albedo_tex) c *= texture(albedo_tex, uv);
            float l = dot(c.rgb, vec3(0.299, 0.587, 0.114));
            vec3 dried = vec3(l) * hollow_tone.rgb * mix(0.7, 1.0, smoothstep(0.05, 0.45, l));
            ALBEDO = mix(c.rgb, dried, hollow);
            {{(cut ? "ALPHA = c.a;\n            ALPHA_SCISSOR_THRESHOLD = alpha_cut_at;" : "")}}
            if (has_normal_tex) { NORMAL_MAP = texture(normal_tex, uv).rgb; NORMAL_MAP_DEPTH = normal_scale; }
            ROUGHNESS = roughness;
            SPECULAR = specular;
            BACKLIGHT = backlight.rgb;
            RIM = rim;
            RIM_TINT = rim_tint;
        }
        """,
    };

    static IEnumerable<MeshInstance3D> Meshes(Node node)
    {
        foreach (var child in node.GetChildren())
        {
            if (child.IsQueuedForDeletion()) continue;
            if (child is MeshInstance3D mi) yield return mi;
            foreach (var m in Meshes(child)) yield return m;
        }
    }
}

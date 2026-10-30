using System.Globalization;
using DSCollection.Core.Model;
using DSCollection.Launcher.Model.Saves;
using Godot;

namespace DSCollection.Launcher.UI.Render;

/// <summary>
/// The hollowed look on a built character: its skin materials (PartMeshes tags them "skin") are given a per-instance
/// override, drier, greyer and darker in proportion to the character's hollowing (HumanityState.Hollowing, 0 living ..
/// 1 fully hollow). Eyes and hair are left as they are. A living character is drawn unchanged.
///
/// Approximate (docs/hollowing.md): none of the three games ships its hollow face as a part this build path can load.
/// DSR has no hollow head or texture (FC_M_9000 is the stock head; FaceGen.fgbnd holds only living textures), so DS1's
/// hollowing is done at run time; DS2's and DS3's face parts are in the packed archives. The tones below are calibrated by
/// eye to each game's hollow: DS1 leathery brown-grey, DS2 ashen grey, DS3 dark and dried.
/// DSC_FORCE_HOLLOW=0..1 forces the amount (screenshots).
/// </summary>
public static class Hollowing
{
    /// <summary>DSC_FORCE_HOLLOW as 0..1, or null when unset or unreadable.</summary>
    public static float? Forced { get; } =
        float.TryParse(System.Environment.GetEnvironmentVariable("DSC_FORCE_HOLLOW"), NumberStyles.Float, CultureInfo.InvariantCulture, out float f)
            ? Math.Clamp(f, 0f, 1f) : null;

    /// <summary>How hollow <paramref name="character"/> is drawn: the forced amount, else the state read from its save, else 0.</summary>
    public static float Of(GameCharacter character) => Forced ?? (float)(HumanityCarry.Of(character)?.Hollowing ?? 0);

    /// <summary>Fully hollow skin as a multiplier of the living albedo, with how much of the skin's back-light (blood) stays.</summary>
    static (Color Tone, float Backlight) Look(Game presentation) => presentation switch
    {
        Game.Dsr => (new Color(0.62f, 0.55f, 0.47f), 0.2f),
        Game.Ds2 => (new Color(0.66f, 0.64f, 0.62f), 0.15f),
        _ => (new Color(0.5f, 0.42f, 0.36f), 0.1f),
    };

    /// <summary>Restyles the skin under <paramref name="root"/> for <paramref name="amount"/> (0..1) of hollowing as
    /// <paramref name="presentation"/> draws it. Call after the meshes are added; 0 does nothing.</summary>
    public static void Apply(Node root, Game presentation, float amount)
    {
        if (amount <= 0.001f) return;
        var (tone, backlight) = Look(presentation);
        var multiply = Colors.White.Lerp(tone, amount);
        foreach (var mi in Meshes(root))
        {
            if (mi.Mesh == null) continue;
            for (int s = 0; s < mi.Mesh.GetSurfaceCount(); s++)
            {
                var mat = mi.GetSurfaceOverrideMaterial(s) ?? mi.Mesh.SurfaceGetMaterial(s);
                // Materials are shared between views (PartMeshes caches them), so restyle a copy on this instance only.
                if (PartMeshes.KindOf(mat) != "skin" || mat is not BaseMaterial3D skin) continue;
                var copy = (BaseMaterial3D)skin.Duplicate();
                copy.AlbedoColor = skin.AlbedoColor * multiply;
                copy.Roughness = Mathf.Lerp(skin.Roughness, 0.92f, amount);
                copy.Backlight = skin.Backlight * Mathf.Lerp(1f, backlight, amount);
                copy.Rim = Mathf.Lerp(skin.Rim, 0.08f, amount);
                mi.SetSurfaceOverrideMaterial(s, copy);
            }
        }
    }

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

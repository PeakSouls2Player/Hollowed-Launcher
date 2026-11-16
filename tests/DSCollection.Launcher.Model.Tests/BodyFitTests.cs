using System.Numerics;
using DSCollection.Launcher.Model.Models;

namespace DSCollection.Launcher.Model.Tests;

/// <summary>Armour of one game on another game's skeleton (BodyFit): each point keeps its place on its bone.</summary>
public class BodyFitTests
{
    static Matrix4x4 At(float x, float y, float z) => Matrix4x4.CreateTranslation(x, y, z);

    // A small player skeleton: trunk up the Y axis, the left arm out along +X. Scaled per part for the target.
    static Skeleton Body(float arm = 1f, float neck = 1f, float shoulders = 1f, float x = 0f) => Skeleton.Of(
    [
        ("Pelvis", null, At(x, 1.0f, 0)),
        ("Spine", "Pelvis", At(x, 1.1f, 0)),
        ("Spine1", "Spine", At(x, 1.3f, 0)),
        ("Spine2", "Spine1", At(x, 1.38f, 0)),
        ("Neck", "Spine2", At(x, 1.45f, 0)),
        ("Head", "Neck", At(x, 1.45f + 0.1f * neck, 0)),
        ("L_Clavicle", "Spine1", At(x + 0.03f, 1.4f, 0)),
        ("L_UpperArm", "L_Clavicle", At(x + 0.18f * shoulders, 1.4f, 0)),
        ("L_Forearm", "L_UpperArm", At(x + 0.18f * shoulders + 0.28f * arm, 1.4f, 0)),
        ("L_Hand", "L_Forearm", At(x + 0.18f * shoulders + 0.53f * arm, 1.4f, 0)),
        ("R_Clavicle", "Spine1", At(x - 0.03f, 1.4f, 0)),
        ("R_UpperArm", "R_Clavicle", At(x - 0.18f * shoulders, 1.4f, 0)),
        ("L_Thigh", "Pelvis", At(x + 0.1f, 0.95f, 0)),
        ("R_Thigh", "Pelvis", At(x - 0.1f, 0.95f, 0)),
        ("Cape", "Spine1", At(x, 1.35f, -0.1f)),
    ]);

    static Dictionary<string, Matrix4x4> Rest(Skeleton s) => s.Order.ToDictionary(b => b, _ => Matrix4x4.Identity);

    static Vector3 Fit(IReadOnlyDictionary<string, Matrix4x4> fit, string bone, Vector3 p) => Vector3.Transform(p, fit[bone]);

    [Fact]
    public void A_point_keeps_its_place_along_its_bone_on_a_longer_limb()
    {
        var from = Body();
        var to = Body(arm: 1.2f);
        var fit = BodyFit.Deltas(from, to, Rest(to));
        // A third of the way down the forearm, 4 cm in front of it.
        var src = Vector3.Lerp(from.World["L_Forearm"].Translation, from.World["L_Hand"].Translation, 1 / 3f) + new Vector3(0, 0, 0.04f);
        var want = Vector3.Lerp(to.World["L_Forearm"].Translation, to.World["L_Hand"].Translation, 1 / 3f) + new Vector3(0, 0, 0.04f);
        Assert.True(Vector3.Distance(Fit(fit, "L_Forearm", src), want) < 1e-4f, $"{Fit(fit, "L_Forearm", src)} vs {want}");
    }

    [Fact]
    public void Limb_lengths_take_the_target_ratio()
    {
        var from = Body();
        var to = Body(arm: 1.15f);
        var fit = BodyFit.Deltas(from, to, Rest(to));
        var a = Fit(fit, "L_UpperArm", from.World["L_UpperArm"].Translation);
        var b = Fit(fit, "L_UpperArm", from.World["L_Forearm"].Translation);
        float ratio = Vector3.Distance(a, b) / Vector3.Distance(from.World["L_UpperArm"].Translation, from.World["L_Forearm"].Translation);
        Assert.Equal(1.15f, ratio, 3);
    }

    [Fact]
    public void The_neck_and_trunk_stretch_to_the_target()
    {
        var from = Body();
        var to = Body(neck: 1.2f, x: 0.3f);
        var fit = BodyFit.Deltas(from, to, Rest(to));
        // The top of the source neck (its head joint) lands on the target's head joint, wherever that body stands.
        Assert.True(Vector3.Distance(Fit(fit, "Neck", from.World["Head"].Translation), to.World["Head"].Translation) < 1e-4f);
    }

    [Fact]
    public void The_chest_widens_to_the_target_shoulders()
    {
        var from = Body();
        var to = Body(shoulders: 1.1f);
        var fit = BodyFit.Deltas(from, to, Rest(to));
        // DS3's Spine2 (the chest) is Spine1 on DS1's and DS2's skeletons.
        var side = from.World["Spine2"].Translation + new Vector3(0.12f, 0.03f, 0);
        var moved = Fit(fit, "Spine2", side) - to.World["Spine1"].Translation;
        Assert.Equal(0.12f * 1.1f, moved.X, 3);
    }

    [Fact]
    public void A_bone_the_target_lacks_follows_its_nearest_mapped_ancestor()
    {
        var from = Body();
        var to = Skeleton.Of(Body(x: 0.2f).Order.Where(b => b != "Cape").Select(b => (b, Body(x: 0.2f).Parent[b], Body(x: 0.2f).World[b])));
        var fit = BodyFit.Deltas(from, to, Rest(to));
        Assert.Equal(fit["Spine1"], fit["Cape"]);
    }

    [Fact]
    public void A_bone_the_body_lacks_keeps_its_own_turn_from_its_parent()
    {
        // DS3's skirt bones hang from the thighs; DS2's body has none. Its thigh swings out 30 degrees in the pose; the skirt
        // bone, turned back in DS3's own pose, keeps hanging straight instead of following the thigh.
        var from = Skeleton.Of([("Pelvis", null, At(0, 1.0f, 0)), ("L_Thigh", "Pelvis", At(0.1f, 0.95f, 0)), ("L_Thigh_Skirt", "L_Thigh", At(0.12f, 0.9f, 0.05f))]);
        var to = Skeleton.Of([("Pelvis", null, At(0, 1.0f, 0)), ("L_Thigh", "Pelvis", At(0.1f, 0.95f, 0))]);
        var hip = to.World["L_Thigh"].Translation;
        var swing = At(-hip.X, -hip.Y, -hip.Z) * Matrix4x4.CreateRotationZ(MathF.PI / 6) * At(hip.X, hip.Y, hip.Z);
        var toDeltas = new Dictionary<string, Matrix4x4> { ["Pelvis"] = Matrix4x4.Identity, ["L_Thigh"] = swing };
        var fromDeltas = new Dictionary<string, Matrix4x4> { ["Pelvis"] = Matrix4x4.Identity, ["L_Thigh"] = swing, ["L_Thigh_Skirt"] = Matrix4x4.Identity };
        var p = new Vector3(0.12f, 0.6f, 0.05f);
        Assert.True(Vector3.Distance(Fit(BodyFit.Deltas(from, to, toDeltas, fromDeltas: fromDeltas), "L_Thigh_Skirt", p), p) < 1e-4f);
        // Without the source pose it rides on the thigh, as before.
        Assert.True(Vector3.Distance(Fit(BodyFit.Deltas(from, to, toDeltas), "L_Thigh_Skirt", p), Vector3.Transform(p, swing)) < 1e-4f);
    }
}
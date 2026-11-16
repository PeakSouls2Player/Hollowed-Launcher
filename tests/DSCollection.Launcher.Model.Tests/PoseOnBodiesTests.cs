using System.Numerics;
using DSCollection.Launcher.Model.Models;

namespace DSCollection.Launcher.Model.Tests;

/// <summary>
/// The poses the pages ask for come through on every body: the bonfire sit is seated, the standing idle with nothing in the
/// hands has the arms down. 11-15: a missing skeleton drew every figure in its bind pose (arms out, standing at the fire).
/// </summary>
public class PoseOnBodiesTests
{
    static Skeleton? Ds3 => Skeleton.Embedded("ds3-c0000")
        ?? (File.Exists(@"C:\Modding\BonfireCollection\data\ds3\chr\c0000.chrbnd.dcx") ? Skeleton.ReadChrbnd(@"C:\Modding\BonfireCollection\data\ds3\chr\c0000.chrbnd.dcx") : null);

    public static TheoryData<string> Bodies => new() { "ds3-c0000", "dsr-c0000", "ds2-c0001" };

    static (Skeleton Body, Pose Pose)? On(string body, Pose pose)
    {
        if (Ds3 is not { } ds3) return null;
        if (body == "ds3-c0000") return (ds3, pose);
        if (Skeleton.Embedded(body) is not { } other) return null;
        var helpers = body.StartsWith("ds2") ? Pose.Ds2Helpers : Pose.DsrHelpers;
        return (other, Pose.Retarget(pose.Name + "On" + body, pose, ds3, helpers));
    }

    static Vector3 At(Skeleton s, IReadOnlyDictionary<string, Matrix4x4> d, string b) => Vector3.Transform(s.World[b].Translation, d[b]);

    [Theory, MemberData(nameof(Bodies))]
    public void The_bonfire_sit_is_seated(string body)
    {
        if (On(body, Pose.BonfireSit) is not var (s, pose)) return;
        var d = pose.Solve(s);
        // Hips near the floor, well under the standing height; a knee bent.
        Assert.True(At(s, d, "Pelvis").Y < s.World["Pelvis"].Translation.Y - 0.4f, $"{body}: pelvis at {At(s, d, "Pelvis").Y}");
        var thigh = At(s, d, "L_Calf") - At(s, d, "L_Thigh");
        var shin = At(s, d, "L_Foot") - At(s, d, "L_Calf");
        Assert.True(Vector3.Dot(Vector3.Normalize(thigh), Vector3.Normalize(shin)) < 0.7f, $"{body}: left knee straight");
    }

    /// <summary>Feet apart over leg length, and each thigh's angle out from vertical, for the standing idle on a body.</summary>
    static (float Spread, float ThighOut)? Stance(string body)
    {
        if (On(body, Pose.Ds3Idle) is not var (s, pose)) return null;
        var d = pose.Solve(s);
        float leg = Vector3.Distance(s.World["L_Thigh"].Translation, s.World["L_Calf"].Translation)
                    + Vector3.Distance(s.World["L_Calf"].Translation, s.World["L_Foot"].Translation);
        float spread = MathF.Abs(At(s, d, "L_Foot").X - At(s, d, "R_Foot").X) / leg;
        var thigh = At(s, d, "L_Calf") - At(s, d, "L_Thigh");
        float outward = MathF.Atan2(MathF.Abs(thigh.X), -thigh.Y) * 180f / MathF.PI;
        return (spread, outward);
    }

    [Theory, InlineData("dsr-c0000"), InlineData("ds2-c0001")]
    public void The_idle_stands_as_wide_on_every_body(string body)
    {
        if (Stance("ds3-c0000") is not var (s3, t3) || Stance(body) is not var (s, t)) return;
        // 11-16 sweep: DS2's and DSR's figures stood with their feet far wider apart than DS3's in the same idle.
        Assert.True(MathF.Abs(s - s3) < 0.12f && MathF.Abs(t - t3) < 6f, $"{body}: spread {s:0.00} thigh {t:0} deg; ds3 spread {s3:0.00} thigh {t3:0} deg");
    }

    [Theory, MemberData(nameof(Bodies))]
    public void With_nothing_held_the_arms_hang_down(string body)
    {
        if (On(body, Pose.Ds3Idle) is not var (s, pose)) return;
        var d = new Dictionary<string, Matrix4x4>(pose.ForHands(false, false).Solve(s));
        PoseHands.Relax(d, s, true, true);
        foreach (var side in new[] { "L", "R" })
        {
            var arm = At(s, d, side + "_Forearm") - At(s, d, side + "_UpperArm");
            float fromVertical = MathF.Acos(Math.Clamp(Vector3.Dot(Vector3.Normalize(arm), -Vector3.UnitY), -1f, 1f)) * 180f / MathF.PI;
            Assert.True(fromVertical < 35f, $"{body} {side} upper arm {fromVertical:0} deg from vertical");
        }
    }
}

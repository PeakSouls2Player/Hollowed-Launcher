using DSCollection.Launcher.Model.Models;

namespace DSCollection.Launcher.Model.Tests;

/// <summary>
/// The skeletons shipped with the launcher (data\ref\skeletons): used when a game's own chr file is missing, so a figure is
/// never drawn unposed (11-15: DS3's c0000.chrbnd.dcx vanished and every DS3 figure stood in its bind pose, arms out).
/// </summary>
public class SkeletonFallbackTests
{
    public static TheoryData<string, string> Bodies => new()
    {
        { "ds3-c0000", @"C:\Modding\BonfireCollection\data\ds3\chr\c0000.chrbnd.dcx|C:\Modding\scratch\playermodels\ds3chr\c0000.chrbnd.dcx" },
        { "dsr-c0000", @"C:\Program Files (x86)\Steam\steamapps\common\DARK SOULS REMASTERED\chr\c0000.chrbnd.dcx" },
        { "ds2-c0001", @"C:\Modding\BonfireCollection\data\ds2\model\chr\c0001.bnd" },
    };

    [Theory, MemberData(nameof(Bodies))]
    public void The_shipped_skeleton_has_the_limbs_poses_need(string name, string _)
    {
        var s = Skeleton.Embedded(name);
        Assert.NotNull(s);
        foreach (var bone in new[] { "Pelvis", "Spine", "Neck", "Head", "L_UpperArm", "L_Forearm", "L_Hand", "R_Thigh", "R_Calf", "R_Foot" })
            Assert.True(s!.World.ContainsKey(bone), $"{name} lacks {bone}");
        Assert.Equal("L_UpperArm", s!.Parent["L_Forearm"]);
    }

    [Theory, MemberData(nameof(Bodies))]
    public void The_shipped_skeleton_matches_the_games_own(string name, string path)
    {
        // A path list: the first that exists (the game's unpacked file, else a copy read from its archives).
        if (path.Split('|').FirstOrDefault(File.Exists) is not { } found) return;
        var own = Skeleton.ReadChrbnd(found);
        var shipped = Skeleton.Embedded(name)!;
        Assert.Equal(own.Order, shipped.Order);
        foreach (var b in own.Order)
        {
            Assert.Equal(own.Parent[b], shipped.Parent[b]);
            var a = own.World[b]; var c = shipped.World[b];
            Assert.True((a.Translation - c.Translation).Length() < 1e-5f && MathF.Abs(a.M11 - c.M11) < 1e-5f && MathF.Abs(a.M22 - c.M22) < 1e-5f
                        && MathF.Abs(a.M33 - c.M33) < 1e-5f && MathF.Abs(a.M12 - c.M12) < 1e-5f, $"{name} {b}");
        }
    }
}

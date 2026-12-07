// Vendored EXCERPT from Echoes of Lordran: src/Lordran.Tools/Build/Chr/Ds1RigAnims.cs, Ds2BoneName + WithDs2Names (the bone-name rule
// NpcIdle.Retarget applies), unchanged.
using Lordran.Tools.Formats.Morpheme;

namespace Lordran.Tools.Build.Chr;

public static class Ds1RigAnims
{

    /// <summary>
    /// DS1 bone name → the name DS2's engine looks up (rule, session 8). DS2's executable searches bones by UTF-16 name:
    /// "R_Hand", "L_Weapon", "L_Hand", "R_Weapon" (0x10bea80..), "Head", "L_UpperArm", "R_UpperArm", "Spine", "L_Calf",
    /// "L_Foot", "R_Calf", "R_Foot" (0x10bec40..), "Trajectory" then "Master" (0x10e0228), "Pelvis", "Spine1"; DS1 writes
    /// "L UpperArm". So: "L " / "R " prefixes become "L_" / "R_" (DS2's own names for the same Biped bones; LCalfTwist
    /// and the toe nubs already match DS2's), DS1's character root Master (pelvis height, like DS2's Root at 0.887 m) is
    /// "Root", the bridge's trajectory bone is DS2's "Master", DS1's weapon bones sword / bpw_00 / seeld are DS2's
    /// R_Weapon / L_Weapon / L_shield. Hierarchy, bind pose and motion stay DS1's.
    /// </summary>
    /// <para>Session 8 (track enemies): DS1 c2900/c2910's character root is "master" (lower case) and c2550's right weapon bone
    /// "R_weapon"; DS2 looks bones up by exact name, so they become "Root" / "R_Weapon" like the others (R_weapon2/3 stay).</para>
    public static string Ds2BoneName(string ds1) => ds1 switch
    {
        "Master" or "master" => "Root",
        "R_weapon" => "R_Weapon",
        "Trajectory" => "Master",
        "sword" => "R_Weapon",
        "bpw_00" => "L_Weapon",
        "seeld" => "L_shield",
        // DS1 c2232 (session 8, track boss): DS2 looks up "R_Weapon" (case as in the exe), so c2232's "R_weapon" (arm above, shared
        // with the enemies track's c2550) and "L_weapon" get DS2's case
        "L_weapon" => "L_Weapon",
        // session 11 (burgchr11): DS1 c2570 (Heavy Knight) names its weapon bone "R weapon" (space, lower case): the generic L/R rule
        // below would give "R_weapon", which DS2's exact-name lookup of "R_Weapon" misses
        "R weapon" => "R_Weapon", "L weapon" => "L_Weapon",
        _ when ds1.Length > 2 && (ds1[0] == 'L' || ds1[0] == 'R') && ds1[1] == ' ' => $"{ds1[0]}_{ds1[2..]}",
        _ => ds1,
    };

    /// <summary>The bridged DS1 rig with DS2 bone names (<see cref="Ds2BoneName"/>).</summary>
    public static MorphemeSkeleton WithDs2Names(MorphemeSkeleton s) => new()
    {
        Names = s.Names.Select(Ds2BoneName).ToList(), Parents = [.. s.Parents], BindPos = s.BindPos, BindRot = s.BindRot,
        Traj = s.Traj, Root = s.Root, AnimToRig = s.AnimToRig,
    };
}

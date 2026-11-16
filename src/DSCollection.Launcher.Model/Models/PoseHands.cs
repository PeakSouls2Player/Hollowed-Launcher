namespace DSCollection.Launcher.Model.Models;

/// <summary>The pose a body is skinned with, given which hands actually hold something.</summary>
public static class PoseHands
{
    /// <summary>
    /// <paramref name="pose"/> with the grip of each empty hand left out, so <see cref="Pose.Solve"/> does not turn that hand
    /// to a weapon grip (<see cref="Pose.HandsFollowGrips"/>): it keeps the clip's own hand. Turned to a grip with nothing in
    /// it, an empty hand came out twisted at the wrist (the skin between forearm and hand wrung thin, the fist folded in, a
    /// sliver of wrist skin poking out), most visibly on the Appearance page, which draws no weapons. A hand that holds a
    /// weapon is solved exactly as before. The same pose when both hands hold something or the pose has no grips to follow.
    /// </summary>
    public static Pose ForHands(this Pose pose, bool rightHolds, bool leftHolds)
    {
        if (pose.HidesWeapons) rightHolds = leftHolds = false;
        if (!pose.HandsFollowGrips || (rightHolds || !pose.Grips.ContainsKey("R_Weapon")) && (leftHolds || !pose.Grips.ContainsKey("L_Weapon")))
            return pose;
        var grips = pose.Grips.Where(g => g.Key switch { "R_Weapon" => rightHolds, "L_Weapon" => leftHolds, _ => true })
            .ToDictionary(g => g.Key, g => g.Value);
        return new Pose(pose.Name, pose.Turns, grips, pose.Placed, pose.Oriented, pose.Aims, pose.Follows)
        {
            Shift = pose.Shift,
            HandsFollowGrips = true,
            HidesWeapons = pose.HidesWeapons,
        };
    }
}

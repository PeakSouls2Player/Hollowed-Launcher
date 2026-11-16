using System.Numerics;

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
            LeftFromClip = pose.LeftFromClip,
        };
    }

    /// <summary>Degrees an empty arm is lowered toward the body, and its elbow bent, on the standing idle (<see cref="Relax"/>).</summary>
    public static float Lower { get; set; } = 12f;
    public static float Bend { get; set; } = 14f;

    /// <summary>
    /// DS3's standing idle (a000_000000, frame 0) is the weapon-ready stance: upper arms only about 22 degrees below the
    /// bind pose's A and the elbows nearly straight, so with nothing in a hand the arm stood stiffly out from the body
    /// (Michael: "his arms ... are fucked up"). An empty arm is lowered <see cref="Lower"/> degrees toward the side and its
    /// elbow bent <see cref="Bend"/> degrees forward, turning every bone below the shoulder (twist bones, hand, fingers)
    /// with it, so nothing wrings. An arm whose hand holds something is left exactly as solved (its grip). Changes
    /// <paramref name="deltas"/> in place.
    /// </summary>
    /// <param name="front">The way the character faces in its own space (DS3's parts: -Z).</param>
    public static void Relax(IDictionary<string, Matrix4x4> deltas, Skeleton skeleton, bool rightEmpty, bool leftEmpty, Vector3? front = null)
    {
        var forward = front ?? -Vector3.UnitZ;
        foreach (var (side, empty) in new[] { ("R", rightEmpty), ("L", leftEmpty) })
        {
            if (!empty) continue;
            string upper = side + "_UpperArm", fore = side + "_Forearm", hand = side + "_Hand";
            if (!skeleton.World.ContainsKey(upper) || !skeleton.World.ContainsKey(fore) || !skeleton.World.ContainsKey(hand)) continue;
            Vector3 At(string bone) => Vector3.Transform(skeleton.World[bone].Translation, deltas.TryGetValue(bone, out var d) ? d : Matrix4x4.Identity);
            // Every bone that rides on the upper arm: its subtree, and the twist helpers some skeletons keep beside it.
            var arm = Below(skeleton, upper);
            foreach (var helper in new[] { side + "_UpArmTwist", side + "_UpArmTwist1", side + "UpArmTwist", side + "_Shoulder" })
                if (skeleton.World.ContainsKey(helper) && !arm.Contains(helper) && skeleton.Parent.GetValueOrDefault(helper) != upper) arm.UnionWith(Below(skeleton, helper));
            // The shoulder and elbow helpers (DS2's L_Shoulder, L_Elbow; DS3's too) skin the deltoid and the elbow between two
            // bones: they take half the turn. Left out of the arm's turn, the deltoid stayed out while the arm came in (a boxy,
            // square shoulder on DS2's body); turned fully, the shoulder would fold.
            var shoulderHelper = skeleton.World.ContainsKey(side + "_Shoulder") ? side + "_Shoulder" : null;
            var elbowHelper = skeleton.World.ContainsKey(side + "_Elbow") ? side + "_Elbow" : null;
            arm.Remove(side + "_Shoulder");
            if (elbowHelper != null) arm.Remove(elbowHelper);
            var lower = Below(skeleton, fore);
            foreach (var helper in new[] { side + "_ForeTwist", side + "_ForeArmTwist", side + "_ForeArmTwist1" })
                if (skeleton.World.ContainsKey(helper)) lower.UnionWith(Below(skeleton, helper));

            var shoulder = At(upper);
            var down = -Vector3.UnitY;
            var dir = At(hand) - shoulder;
            var axis = Vector3.Cross(dir, down);
            if (axis.LengthSquared() > 1e-10f && Lower != 0)
            {
                float angle = MathF.Min(Lower * MathF.PI / 180f, Angle(dir, down));
                var turn = Quaternion.CreateFromAxisAngle(Vector3.Normalize(axis), angle);
                Turn(deltas, arm, shoulder, turn);
                if (shoulderHelper != null) Turn(deltas, [shoulderHelper], shoulder, Quaternion.CreateFromAxisAngle(Vector3.Normalize(axis), angle / 2));
                if (elbowHelper != null) Turn(deltas, [elbowHelper], shoulder, turn);
            }
            var elbow = At(fore);
            var forearm = At(hand) - elbow;
            var bendAxis = Vector3.Cross(forearm, forward);
            if (bendAxis.LengthSquared() > 1e-10f && Bend != 0)
            {
                Turn(deltas, lower, elbow, Quaternion.CreateFromAxisAngle(Vector3.Normalize(bendAxis), Bend * MathF.PI / 180f));
                if (elbowHelper != null) Turn(deltas, [elbowHelper], elbow, Quaternion.CreateFromAxisAngle(Vector3.Normalize(bendAxis), Bend * MathF.PI / 360f));
            }
        }
    }

    static float Angle(Vector3 a, Vector3 b) => MathF.Acos(Math.Clamp(Vector3.Dot(Vector3.Normalize(a), Vector3.Normalize(b)), -1f, 1f));

    static void Turn(IDictionary<string, Matrix4x4> deltas, IEnumerable<string> bones, Vector3 pivot, Quaternion q)
    {
        var about = Matrix4x4.CreateTranslation(-pivot) * Matrix4x4.CreateFromQuaternion(q) * Matrix4x4.CreateTranslation(pivot);
        foreach (var bone in bones)
            if (deltas.TryGetValue(bone, out var d)) deltas[bone] = d * about;
    }

    static HashSet<string> Below(Skeleton skeleton, string root)
    {
        var children = skeleton.Parent.Where(p => p.Value != null).GroupBy(p => p.Value!).ToDictionary(g => g.Key, g => g.Select(p => p.Key).ToList());
        var set = new HashSet<string>();
        var stack = new Stack<string>([root]);
        while (stack.Count > 0)
        {
            var b = stack.Pop();
            if (!set.Add(b)) continue;
            if (children.TryGetValue(b, out var c)) foreach (var x in c) stack.Push(x);
        }
        return set;
    }
}

using System.Numerics;
using Lordran.Tools.Build.Chr;

namespace GearPort.MovesetsDs3;

/// <summary>
/// A source clip in Havok bone-local form (DS1: <see cref="Ds1AnimBridge.Sample"/>; DS2: the decoded Morpheme clip brought
/// to Havok space) retargeted onto DS3's c0000 Havok skeleton (110 bones, research ds3-c0000-bones.txt) by bone name.
/// Rules (research ds3-target-movesets.md R1-R6):
/// <list type="bullet">
/// <item><b>R1 world rotations</b>: a DS3 bone with a source bone of the same name (case-insensitive, plus the twist
/// aliases <see cref="Alias"/>) takes the source bone's WORLD rotation; its local rotation is the parent's world rotation
/// inverted times that. Valid because the bone-local frames agree (ds1-to-ds3 O5: 30 bones within 0.03°; the DS1 T-pose
/// vs DS3 A-pose bind difference is a pose, not a frame, difference).</item>
/// <item><b>R2 lengths</b>: every local translation is DS3's own bind translation (DS3 proportions; weapons stay in DS3's
/// hands), except RootPos, which carries the pelvis (DS3 clips: RootPos = pelvis height, Pelvis local 0, ds2 E1).</item>
/// <item><b>R3 pelvis and root motion</b>: the source pelvis position (character frame) × the leg-height ratio DS3/source
/// goes where DS3's clips keep it: x/z in Master's translation, the height in RootPos's (0, h, 0); root motion
/// (hkaDefaultAnimatedReferenceFrame x, y, z, yaw) × the same ratio.</item>
/// <item><b>R4 bones the source lacks</b> (DS3's Collar, Shoulder/Elbow/Knee/Hip helpers, skirts, the second twist bones,
/// SpineArmor, Pectorals) keep DS3's bind LOCAL rotation, so they ride with their parent; DS3's Finger3/Finger4 chains copy
/// the local rotation of Finger2's chain (DS1/DS2 hands have 3 fingers: the grip closes the same way).</item>
/// <item><b>R5 foot IK targets</b> (L/R_Foot_Target2/1/0): in DS3's own clips the Target bone's world transform equals the
/// foot's (0.1 cm), Target1/Target keep their bind local transform and Target2 moves; the port does the same.</item>
/// <item><b>R6 Master</b> keeps its bind rotation (Y 90°); RootRotY/RootRotXZ keep their bind local rotation (the source
/// pelvis/spine world rotations land on Pelvis and Spine directly).</item>
/// </list>
/// </summary>
public sealed class Ds3Retarget
{
    public sealed class Skel
    {
        public List<string> Names = [];
        public List<int> Parents = [];
        public List<Vector3> RefT = [];
        public List<Quaternion> RefR = [];
        public static Skel From(Ds1AnimBridge.Ds1Skeleton s) => new()
        {
            Names = [.. s.Names], Parents = [.. s.Parents],
            RefT = s.RefPos.Select(p => new Vector3(p[0], p[1], p[2])).ToList(),
            RefR = s.RefRot.Select(q => Quaternion.Normalize(new Quaternion(q[0], q[1], q[2], q[3]))).ToList(),
        };
        public int Index(string n) => Names.FindIndex(x => string.Equals(x, n, StringComparison.OrdinalIgnoreCase));
        /// <summary>World transforms of local poses (parents precede children in every skeleton used here).</summary>
        public (Vector3[] P, Quaternion[] R) World(IReadOnlyList<Vector3> t, IReadOnlyList<Quaternion> r)
        {
            int n = Names.Count; var P = new Vector3[n]; var R = new Quaternion[n];
            for (int i = 0; i < n; i++)
            {
                int p = Parents[i];
                if (p < 0) { P[i] = t[i]; R[i] = r[i]; }
                else { R[i] = Quaternion.Normalize(R[p] * r[i]); P[i] = P[p] + Vector3.Transform(t[i], R[p]); }
            }
            return (P, R);
        }
    }

    /// <summary>A source clip: per frame local (T, R) for every source bone, plus root motion (x, y, z, yaw) per frame.</summary>
    public sealed class Source
    {
        public Skel Skeleton = null!;
        public int Frames;
        public float FrameDuration;
        public List<Vector3[]> T = [];
        public List<Quaternion[]> R = [];
        public List<float[]> Root = [];
    }

    /// <summary>DS3 bone → source bone name (when it differs from the DS3 name).</summary>
    public static readonly Dictionary<string, string> Alias = new(StringComparer.OrdinalIgnoreCase)
    {
        ["L_CalfTwist"] = "LCalfTwist", ["R_CalfTwist"] = "RCalfTwist",
        ["L_ForeArmTwist"] = "L_ForeTwist", ["R_ForeArmTwist"] = "R_ForeTwist",
        ["L_UpArmTwist"] = "LUpArmTwist", ["R_UpArmTwist"] = "RUpArmTwist",
        ["L_ThighTwist"] = "LThighTwist", ["R_ThighTwist"] = "RThighTwist",
    };
    /// <summary>DS3 bone → DS3 bone whose (retargeted) LOCAL rotation it copies (R4).</summary>
    public static readonly Dictionary<string, string> CopyLocal = new(StringComparer.OrdinalIgnoreCase)
    {
        ["L_Finger3"] = "L_Finger2", ["L_Finger31"] = "L_Finger21", ["L_Finger32"] = "L_Finger22",
        ["L_Finger4"] = "L_Finger2", ["L_Finger41"] = "L_Finger21", ["L_Finger42"] = "L_Finger22",
        ["R_Finger3"] = "R_Finger2", ["R_Finger31"] = "R_Finger21", ["R_Finger32"] = "R_Finger22",
        ["R_Finger4"] = "R_Finger2", ["R_Finger41"] = "R_Finger21", ["R_Finger42"] = "R_Finger22",
    };
    static readonly HashSet<string> NoSource = new(StringComparer.OrdinalIgnoreCase) { "Master", "RootPos", "RootRotY", "RootRotXZ",
        "L_Foot_Target2", "L_Foot_Target1", "L_Foot_Target", "R_Foot_Target2", "R_Foot_Target1", "R_Foot_Target" };

    readonly Skel ds3;
    public Skel Target => ds3;
    public Ds3Retarget(Skel ds3Skeleton) { ds3 = ds3Skeleton; }

    public sealed class Result
    {
        public List<(Vector3 T, Quaternion R, Vector3 S)[]> Tracks = [];   // [track = DS3 bone][frame]
        public List<float[]> Root = [];
        public int Mapped, Unmapped;
        public double Scale, MaxHandErrCm, MaxWeaponDeg, MaxFootErrCm;
        public List<string> UnmappedNames = [];
    }

    public Result Run(Source s)
    {
        var src = s.Skeleton;
        int n3 = ds3.Names.Count;
        var map = new int[n3];
        var res = new Result();
        for (int b = 0; b < n3; b++)
        {
            string name = ds3.Names[b];
            map[b] = NoSource.Contains(name) ? -1 : src.Index(Alias.TryGetValue(name, out var a) ? a : name);
            if (map[b] < 0 && !NoSource.Contains(name)) map[b] = src.Index(name);
            if (map[b] >= 0) res.Mapped++; else if (!NoSource.Contains(name)) { res.Unmapped++; res.UnmappedNames.Add(name); }
        }
        int pelvis1 = src.Index("Pelvis"), pelvis3 = ds3.Index("Pelvis"), rootPos = ds3.Index("RootPos");
        // leg-height ratio from the bind poses (pelvis world height)
        var (bp1, _) = src.World(src.RefT, src.RefR);
        var (bp3, br3) = ds3.World(ds3.RefT, ds3.RefR);
        double scale = bp3[pelvis3].Y / bp1[pelvis1].Y;
        if (!double.IsFinite(scale) || scale < 0.5 || scale > 2) scale = 1;
        res.Scale = scale;
        int[] copyFrom = ds3.Names.Select(nm => CopyLocal.TryGetValue(nm, out var c) ? ds3.Index(c) : -1).ToArray();
        var feet = new[] { ("L_Foot_Target", "L_Foot"), ("R_Foot_Target", "R_Foot") }.Select(x => (Tg: ds3.Index(x.Item1), Ft: ds3.Index(x.Item2))).ToArray();
        int[] hands = [ds3.Index("L_Hand"), ds3.Index("R_Hand")], hands1 = [src.Index("L_Hand"), src.Index("R_Hand")];
        int wep3 = ds3.Index("R_Weapon"), wep1 = src.Index("R_Weapon");
        for (int b = 0; b < n3; b++) res.Tracks.Add(new (Vector3, Quaternion, Vector3)[s.Frames]);

        var lt = new Vector3[n3]; var lr = new Quaternion[n3]; var wr = new Quaternion[n3];
        for (int f = 0; f < s.Frames; f++)
        {
            var (P1, R1) = src.World(s.T[f], s.R[f]);
            for (int b = 0; b < n3; b++)
            {
                int p = ds3.Parents[b];
                var parentW = p < 0 ? Quaternion.Identity : wr[p];
                lt[b] = ds3.RefT[b];
                if (map[b] >= 0)
                {
                    wr[b] = R1[map[b]];
                    lr[b] = Quaternion.Normalize(Quaternion.Inverse(parentW) * wr[b]);
                }
                else if (copyFrom[b] >= 0 && copyFrom[b] < b) { lr[b] = lr[copyFrom[b]]; wr[b] = Quaternion.Normalize(parentW * lr[b]); }
                else { lr[b] = ds3.RefR[b]; wr[b] = Quaternion.Normalize(parentW * lr[b]); }
                if (b == rootPos)
                {
                    // R3 (DS3 convention, ds3-target-movesets T7): Master carries the pelvis's horizontal offset in world
                    // x/z, RootPos only its height (0, h, 0) in Master's frame (Master turns about Y only)
                    var pel = P1[pelvis1] * (float)scale;
                    lt[0] = new Vector3(pel.X, ds3.RefT[0].Y, pel.Z);
                    lt[b] = new Vector3(0, pel.Y, 0);
                }
            }
            // R5: foot targets follow the feet (vanilla: Target1/Target keep their bind local transform, Target2 moves)
            var (P3, R3) = ds3.World(lt, lr);
            foreach (var (tg, ft) in feet)
            {
                if (tg < 0 || ft < 0) continue;
                int t1 = ds3.Parents[tg], t2 = ds3.Parents[t1], m = ds3.Parents[t2];
                var qA = Quaternion.Normalize(lr[t1] * lr[tg]);
                var pA = lt[t1] + Vector3.Transform(lt[tg], lr[t1]);
                var q2 = Quaternion.Normalize(R3[ft] * Quaternion.Inverse(qA));
                var p2 = P3[ft] - Vector3.Transform(pA, q2);
                var invM = m < 0 ? Quaternion.Identity : Quaternion.Inverse(R3[m]);
                var pM = m < 0 ? Vector3.Zero : P3[m];
                lr[t2] = Quaternion.Normalize(invM * q2);
                lt[t2] = Vector3.Transform(p2 - pM, invM);
            }
            for (int b = 0; b < n3; b++) res.Tracks[b][f] = (lt[b], lr[b], Vector3.One);
            // checks: hands (scaled source vs DS3), weapon world rotation
            var (Q3, W3) = ds3.World(lt, lr);
            for (int h = 0; h < 2; h++)
                if (hands[h] >= 0 && hands1[h] >= 0)
                    res.MaxHandErrCm = Math.Max(res.MaxHandErrCm, (Q3[hands[h]] - P1[hands1[h]] * (float)scale).Length() * 100);
            if (wep3 >= 0 && wep1 >= 0) res.MaxWeaponDeg = Math.Max(res.MaxWeaponDeg, Angle(W3[wep3], R1[wep1]));
            foreach (var (tg, ft) in feet) if (tg >= 0) res.MaxFootErrCm = Math.Max(res.MaxFootErrCm, (Q3[tg] - Q3[ft]).Length() * 100);
        }
        res.Root = s.Root.Select(r => new[] { (float)(r[0] * scale), (float)(r[1] * scale), (float)(r[2] * scale), r[3] }).ToList();
        return res;
    }

    public static double Angle(Quaternion a, Quaternion b) => 2 * Math.Acos(Math.Min(1, Math.Abs(Quaternion.Dot(Quaternion.Normalize(a), Quaternion.Normalize(b))))) * 180 / Math.PI;
}

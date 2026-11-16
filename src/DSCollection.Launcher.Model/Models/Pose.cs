using System.Numerics;

namespace DSCollection.Launcher.Model.Models;

/// <summary>One bone turned about an axis through its joint. The axis is in the character's bind-pose space (Godot axes).</summary>
public sealed record BoneTurn(string Bone, Vector3 Axis, float Degrees);

/// <summary>
/// One bone swung about its joint so that the line to <paramref name="Toward"/> (any bone further along the limb)
/// points along <paramref name="Direction"/>, in character space. When <paramref name="Side"/> is set, the bone is also
/// rolled so that the line from <paramref name="Toward"/> to <paramref name="Side"/> leans toward <paramref name="SideDirection"/>.
/// </summary>
public sealed record BoneAim(string Bone, string Toward, Vector3 Direction, string? Side = null, Vector3 SideDirection = default);

/// <summary>What a hand holds, for its grip (<see cref="Pose.Holding"/>). Unknown: the pose's own grips.</summary>
public enum HeldKind { Unknown, Weapon, Shield, Greatshield, Catalyst, Bow }

/// <summary>A helper bone (twist, shoulder, knee) that takes <paramref name="Weight"/> of the turn its sibling <paramref name="Leader"/> makes.</summary>
public sealed record BoneFollow(string Bone, string Leader, float Weight = 1f);

/// <summary>
/// A still pose: bones turned away from DS3's bind pose (arms out in an A). Each turn carries every child bone
/// with it, so turning an upper arm moves the forearm, hand and weapon too. <see cref="Solve"/> gives, per bone,
/// the matrix that takes a bind-pose point to its posed place (row vectors: posed = bind * M).
/// </summary>
public sealed class Pose
{
    public string Name { get; }
    public IReadOnlyList<BoneTurn> Turns { get; }

    /// <summary>
    /// How a weapon bone (R_Weapon, L_Weapon) is turned in this pose, as a rotation in character space that replaces
    /// the bone's own turn: rows are where the weapon's local X, Y and Z axes point. Every FromSoftware weapon is
    /// modelled in the same grip frame, so one grip per hand fits swords, axes and shields alike.
    /// </summary>
    public IReadOnlyDictionary<string, Matrix4x4> Grips { get; }

    /// <summary>
    /// Bones placed outright (bind-pose space to posed space, Godot axes), as sampled from a game animation. Bones
    /// not listed follow their parent; <see cref="Turns"/> are applied on top.
    /// </summary>
    public IReadOnlyDictionary<string, Matrix4x4> Placed { get; }

    /// <summary>Bones turned to a set orientation in character space (a rotation from their bind pose), after their parent.</summary>
    public IReadOnlyDictionary<string, Quaternion> Oriented { get; }

    public IReadOnlyList<BoneAim> Aims { get; }
    public IReadOnlyList<BoneFollow> Follows { get; }

    /// <summary>How far the whole skeleton is moved (character space), e.g. down to the floor for sitting.</summary>
    public Vector3 Shift { get; init; }

    /// <summary>
    /// The hands turn so their weapon bones take <see cref="Grips"/> exactly (the fist closes around the grip). Used by
    /// poses sampled from clips, whose own weapon-bone angles do not match how the game attaches weapons.
    /// </summary>
    public bool HandsFollowGrips { get; init; }

    /// <summary>Weapons are left out (the character has put them down, as at a bonfire).</summary>
    public bool HidesWeapons { get; init; }

    public Pose(string name, IReadOnlyList<BoneTurn> turns, IReadOnlyDictionary<string, Matrix4x4>? grips = null,
        IReadOnlyDictionary<string, Matrix4x4>? placed = null, IReadOnlyDictionary<string, Quaternion>? oriented = null,
        IReadOnlyList<BoneAim>? aims = null, IReadOnlyList<BoneFollow>? follows = null)
    {
        Name = name;
        Turns = turns;
        Grips = grips ?? new Dictionary<string, Matrix4x4>();
        Placed = placed ?? new Dictionary<string, Matrix4x4>();
        Oriented = oriented ?? new Dictionary<string, Quaternion>();
        Aims = aims ?? [];
        Follows = follows ?? [];
    }

    /// <summary>
    /// This pose holding these kinds of items: <see cref="Grips"/>' left-hand grip is a shield's (strapped to the forearm,
    /// face out). A sword, staff, chime, flame or bow in the left hand is held as the right hand holds its weapon, mirrored;
    /// before, a staff lay across the body and a sword stuck out at an angle. A greatshield (DS3's own greatshield stance:
    /// wepmotionCategory 47, modelled standing along its Y) stands upright on the forearm. Poses whose hands follow
    /// the grips (<see cref="HandsFollowGrips"/>) close the fist the new way too. Unknown keeps the pose's own grips.
    /// </summary>
    public Pose Holding(HeldKind right, HeldKind left)
    {
        // DS3's own idle holds whatever is in the left hand on the clip's L_Weapon bone (LeftFromClip): one grip for all kinds.
        if (LeftFromClip) return this;
        if (left == HeldKind.Unknown || !Grips.TryGetValue("R_Weapon", out var rightGrip)) return this;
        // The pose's own shield grip, kept under L_Shield once replaced, so holding again starts from it.
        if (!Grips.TryGetValue(ShieldGrip, out var shield) && !Grips.TryGetValue("L_Weapon", out shield)) return this;
        // A greatshield takes the shield grip too: every one (DS3's, DSR's, Bonfire's DS2 ports) is modelled standing along
        // its X, the forearm's axis, like any shield. Turned upright on its Y it lay across the body on its side.
        var wanted = left switch
        {
            HeldKind.Weapon or HeldKind.Catalyst or HeldKind.Bow => Mirrored(rightGrip),
            _ => shield,
        };
        if (Grips.TryGetValue("L_Weapon", out var now) && now == wanted) return this;
        var grips = new Dictionary<string, Matrix4x4>(Grips) { ["L_Weapon"] = wanted, [ShieldGrip] = shield };
        return new Pose(Name, Turns, grips, Placed, Oriented, Aims, Follows)
        {
            Shift = Shift, HidesWeapons = HidesWeapons, HandsFollowGrips = HandsFollowGrips, LeftFromClip = LeftFromClip,
        };
    }

    /// <summary>
    /// A held item's placement (<paramref name="at"/>, model space to character space) tilted up about the hand just enough
    /// that no point of it goes below <paramref name="floor"/>: a halberd, scythe or long spear held forward and down rests its
    /// tip on the ground in front instead of running through the floor. Items that already clear it are left as they are.
    /// </summary>
    public static Matrix4x4 RestOnFloor(Matrix4x4 at, PartModel model, float floor = 0.01f)
    {
        var points = new List<Vector3>();
        foreach (var m in model.Meshes)
        {
            int step = Math.Max(1, m.VertexCount / 400);
            for (int v = 0; v < m.VertexCount; v += step) points.Add(new Vector3(m.Positions[v * 3], m.Positions[v * 3 + 1], m.Positions[v * 3 + 2]));
        }
        if (points.Count == 0) return at;
        var hand = at.Translation;
        var turn = at;
        turn.Translation = Vector3.Zero;
        float Lowest(Matrix4x4 t)
        {
            float low = float.MaxValue;
            foreach (var p in points) low = MathF.Min(low, Vector3.Transform(p, t).Y);
            return low + hand.Y;
        }
        if (Lowest(turn) >= floor || hand.Y <= floor) return at;
        // Lift toward level: about the line square to both the blade (the item's -Y) and straight up.
        var blade = -new Vector3(turn.M21, turn.M22, turn.M23);
        var axis = Vector3.Cross(blade, Vector3.UnitY);
        axis = axis.LengthSquared() < 1e-6f ? Vector3.UnitX : Vector3.Normalize(axis);
        Matrix4x4 Tilted(float radians) => turn * Matrix4x4.CreateFromAxisAngle(axis, radians);
        float lo = 0, hi = MathF.PI * 0.45f;
        if (Lowest(Tilted(hi)) < floor) return at;   // cannot clear it by tilting: leave the grip as it is
        for (int i = 0; i < 18; i++)
        {
            float mid = (lo + hi) / 2;
            if (Lowest(Tilted(mid)) >= floor) hi = mid; else lo = mid;
        }
        var lifted = Tilted(hi);
        lifted.Translation = hand;
        return lifted;
    }

    /// <summary>Not a bone: the left hand's shield grip, kept in <see cref="Grips"/> by <see cref="Holding"/>.</summary>
    const string ShieldGrip = "L_Shield";

    /// <summary>A right-hand grip as the left hand holds the same item: the item's axes mirrored across the body (X), kept a rotation.</summary>
    static Matrix4x4 Mirrored(Matrix4x4 grip)
    {
        static Vector3 M(Vector3 v) => new(-v.X, v.Y, v.Z);
        var y = M(new Vector3(grip.M21, grip.M22, grip.M23));
        var z = M(new Vector3(grip.M31, grip.M32, grip.M33));
        return Grip(Axis.Y, y, Axis.Z, z);
    }

    /// <summary>
    /// The left hand's grip on DS3's standing idle (c0000 a000_000000 frame 0, see <see cref="Ds3Idle"/>): the clip's own
    /// L_Weapon bone with the held model turned half round about the bone's X. That half turn is how the game's model
    /// frame sits on its weapon bones: without it the clip held blades backwards and shields inside out. With it the bone's
    /// X runs along the posed forearm (bone X 0.35 0.86 0.37, hand to elbow 0.37 0.88 0.31), so a shield lies on the
    /// forearm with its straps round it and its face (-Z) out to the left, and a sword, staff or flame points forward.
    /// Character space, Godot axes; checked against the clip by PreviewItemsRealFilesTests.
    /// </summary>
    public static Matrix4x4 Ds3IdleLeftGrip { get; } = Grip(Axis.X, new Vector3(0.35f, 0.86f, 0.37f), Axis.Z, new Vector3(0.93f, -0.37f, 0f));

    /// <summary>The model frame on a weapon bone: the bone's frame turned half round about its X (see <see cref="Ds3IdleLeftGrip"/>).</summary>
    public static Matrix4x4 ModelOnBone(Matrix4x4 bone)
    {
        var turned = Matrix4x4.CreateRotationX(MathF.PI) * bone;
        turned.Translation = bone.Translation;
        return turned;
    }

    /// <summary>
    /// The left hand holds on the clip's own L_Weapon frame (<see cref="Ds3IdleLeftGrip"/>), so the hand keeps the clip's
    /// pose: <see cref="HandsFollowGrips"/> leaves L_Hand alone (turning it to the grip wrung the wrist half round) and
    /// <see cref="Holding"/> gives every kind the same grip.
    /// </summary>
    public bool LeftFromClip { get; init; }

    /// <summary>
    /// Bonfire's ports of DS2's shields (wp_a_5600 to wp_a_5699) and DS2's own shields are modelled with the forearm along
    /// -Y, where DS3's and DS1's run along +X (their kite shields stand tall on Y; asymmetric ones reach further to -Y,
    /// DS3's to +X). This model-space turn (a quarter round about Z: -Y onto +X) puts them in DS3's frame before the grip.
    /// Greatshields have a frame of their own (<see cref="Ds2GreatshieldToDs3"/>).
    /// </summary>
    public static Matrix4x4 Ds2ShieldToDs3 { get; } = new(0, 1, 0, 0, -1, 0, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1);

    /// <summary>
    /// DS2's greatshields (Bonfire's ports wp_a_5650 on) stand along X like DS3's, but face along -Y where every other shield
    /// faces -Z, and lie turned about 24 degrees in the model: their principal axes, measured on Tower, Orma's, Reeve's,
    /// King's Mirror, Mastodon and Old Knight (within 3 degrees of each other), are long (0.91 0.41 -0.06) and face normal
    /// (-0.41 0.87 -0.28), the front toward -Y (their middle sits on that side of the grip). Held with DS3's grip they faced
    /// forward and back and showed edge on, lying across the arm. This turn takes the long axis onto +X and the front onto
    /// -Z, DS3's frame (where DS3's own greatshields lean about 20 degrees too, as the game draws them).
    /// </summary>
    public static Matrix4x4 Ds2GreatshieldToDs3 { get; } = FrameOnto(new Vector3(0.91f, 0.41f, -0.06f), new Vector3(-0.41f, 0.87f, -0.28f));

    /// <summary>The model-space turn taking <paramref name="along"/> onto +X and <paramref name="back"/> (the side away from the face) onto +Z.</summary>
    static Matrix4x4 FrameOnto(Vector3 along, Vector3 back)
    {
        var x = Vector3.Normalize(along);
        var z = Vector3.Normalize(back - Vector3.Dot(back, x) * x);
        var y = Vector3.Cross(z, x);
        // Row vectors: p' = (p.x, p.y, p.z) with p'.X = p . x and so on, so the columns are x, y and z.
        return new Matrix4x4(x.X, y.X, z.X, 0, x.Y, y.Y, z.Y, 0, x.Z, y.Z, z.Z, 0, 0, 0, 0, 1);
    }

    /// <summary>
    /// The model-space turn into DS3's frame for a held part that is one of DS2's shields (by its file name: DS2's own sd_*,
    /// Bonfire's ports wp_a_56NN), or null: <see cref="Ds2ShieldToDs3"/>, or <see cref="Ds2GreatshieldToDs3"/> for a greatshield.
    /// </summary>
    /// <remarks>
    /// Which of the two frames a shield is in shows in its shape, not its kind: the thinnest way through it is its face.
    /// Facing Z (Wooden, Kite, and DS2's Havel's Greatshield too): <see cref="Ds2ShieldToDs3"/>. Facing Y (Tower, Orma's,
    /// Reeve's and the other greatshields, and Loyce's round shields, which lay flat): <see cref="Ds2GreatshieldToDs3"/>.
    /// </remarks>
    public static Matrix4x4? Ds2ShieldTurn(string partName, PartModel model)
    {
        bool ds2 = partName.StartsWith("sd_", StringComparison.OrdinalIgnoreCase)
                   || partName.Length >= 9 && partName.StartsWith("wp_a_56", StringComparison.OrdinalIgnoreCase) && char.IsDigit(partName[7]) && char.IsDigit(partName[8]);
        if (!ds2) return null;
        var face = ThinAxis(model);
        return MathF.Abs(face.Y) > MathF.Abs(face.Z) ? Ds2GreatshieldToDs3 : Ds2ShieldToDs3;
    }

    /// <summary>The direction a model is thinnest along (its vertices' least spread; a shield's face normal), model space.</summary>
    public static Vector3 ThinAxis(PartModel model)
    {
        double n = 0, sx = 0, sy = 0, sz = 0;
        foreach (var m in model.Meshes)
            for (int v = 0; v < m.VertexCount; v++) { sx += m.Positions[v * 3]; sy += m.Positions[v * 3 + 1]; sz += m.Positions[v * 3 + 2]; n++; }
        if (n == 0) return Vector3.UnitZ;
        double cx = sx / n, cy = sy / n, cz = sz / n, xx = 0, xy = 0, xz = 0, yy = 0, yz = 0, zz = 0;
        foreach (var m in model.Meshes)
            for (int v = 0; v < m.VertexCount; v++)
            {
                double x = m.Positions[v * 3] - cx, y = m.Positions[v * 3 + 1] - cy, z = m.Positions[v * 3 + 2] - cz;
                xx += x * x; xy += x * y; xz += x * z; yy += y * y; yz += y * z; zz += z * z;
            }
        // The least-spread direction is the most-spread one of (trace - covariance): power iteration.
        double t = xx + yy + zz;
        double[,] a = { { t - xx, -xy, -xz }, { -xy, t - yy, -yz }, { -xz, -yz, t - zz } };
        double vx = 0.3, vy = 0.5, vz = 0.8;
        for (int i = 0; i < 100; i++)
        {
            double wx = a[0, 0] * vx + a[0, 1] * vy + a[0, 2] * vz, wy = a[1, 0] * vx + a[1, 1] * vy + a[1, 2] * vz, wz = a[2, 0] * vx + a[2, 1] * vy + a[2, 2] * vz;
            double len = Math.Sqrt(wx * wx + wy * wy + wz * wz);
            if (len < 1e-12) break;
            vx = wx / len; vy = wy / len; vz = wz / len;
        }
        return new Vector3((float)vx, (float)vy, (float)vz);
    }

    /// <summary>
    /// <paramref name="source"/> (posed on skeleton <paramref name="from"/>) carried over to another game's skeleton,
    /// whose bind pose may differ (DS2's A, DSR's T): the torso and head take the same orientation, the limbs point
    /// the same way, and the weapons are held at the same angle. Bone names are FromSoftware's shared ones.
    /// </summary>
    public static Pose Retarget(string name, Pose source, Skeleton from, IReadOnlyList<BoneFollow>? follows = null)
    {
        var d = source.Solve(from);
        Vector3 At(string b) => Vector3.Transform(from.World[b].Translation, d[b]);
        bool Has(string b) => from.World.ContainsKey(b) && d.ContainsKey(b);
        static Quaternion Turn(Matrix4x4 m)
        {
            m.Translation = Vector3.Zero;
            return Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(m));
        }

        var oriented = new Dictionary<string, Quaternion>();
        // Bones not named the same everywhere: DS3's chest is Spine2, DS1's and DS2's is Spine1.
        foreach (var (bone, src) in new[] { ("Pelvis", "Pelvis"), ("Spine", "Spine"), ("Spine1", Has("Spine2") ? "Spine2" : "Spine1"), ("Neck", "Neck"), ("Head", "Head") })
            if (Has(src)) oriented[bone] = Turn(d[src]);

        var aims = new List<BoneAim>();
        void Aim(string bone, string toward, string? side = null)
        {
            if (!Has(bone) || !Has(toward)) return;
            var dir = Vector3.Normalize(At(toward) - At(bone));
            aims.Add(side != null && Has(side) ? new BoneAim(bone, toward, dir, side, At(side) - At(toward)) : new BoneAim(bone, toward, dir));
        }
        foreach (var s in new[] { "L_", "R_" })
        {
            Aim(s + "Clavicle", s + "UpperArm");
            Aim(s + "UpperArm", s + "Forearm");
            Aim(s + "Forearm", s + "Hand");
            // The hand points at the middle finger and turns its palm the same way (index finger beside it).
            Aim(s + "Hand", s + "Finger2", s + "Finger1");
            Aim(s + "Thigh", s + "Calf");
            Aim(s + "Calf", s + "Foot");
            Aim(s + "Foot", s + "Toe0");
            // The fingers curl as the clip curls them (each joint aimed at the next). Left out, DS2's and DSR's hands kept their
            // bind pose: flat, fingers splayed, on the Character page and DS2's and DSR's own bodies.
            for (int f = 0; f < 5; f++)
            {
                Aim($"{s}Finger{f}", $"{s}Finger{f}1");
                Aim($"{s}Finger{f}1", $"{s}Finger{f}2");
            }
        }

        var grips = new Dictionary<string, Matrix4x4>(source.Grips);
        foreach (var w in new[] { "R_Weapon", "L_Weapon" })
            if (Has(w) && !grips.ContainsKey(w))
            {
                var g = from.World[w] * d[w];
                g.Translation = Vector3.Zero;
                grips[w] = g;
            }
        return new Pose(name, [], grips, oriented: oriented, aims: aims, follows: follows)         {
            HidesWeapons = source.HidesWeapons,
            HandsFollowGrips = source.HandsFollowGrips,
            LeftFromClip = source.LeftFromClip,
            // The hips go where the source's do (sitting brings them to the floor); the limbs follow by aim.
            Shift = Has("Pelvis") ? At("Pelvis") - from.World["Pelvis"].Translation : Vector3.Zero,
        };
    }

    /// <summary>
    /// A pose from a table in data/ref/poses (embedded): one line per bone, its name and the 12 numbers of the matrix
    /// taking a bind-pose point to its posed place in FromSoftware space. Written by sampling a game's own clip.
    /// </summary>
    public static Pose FromTable(string name, TextReader table, IReadOnlyDictionary<string, Matrix4x4>? grips = null)
    {
        var mirror = Matrix4x4.CreateScale(-1, 1, 1);
        var placed = new Dictionary<string, Matrix4x4>();
        for (string? line; (line = table.ReadLine()) != null;)
        {
            if (line.Length == 0 || line.StartsWith('#')) continue;
            var cells = line.Split('\t');
            var f = cells[1].Split(' ').Select(x => float.Parse(x, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
            var m = new Matrix4x4(f[0], f[1], f[2], 0, f[3], f[4], f[5], 0, f[6], f[7], f[8], 0, f[9], f[10], f[11], 1);
            placed[cells[0]] = mirror * m * mirror;
        }
        return new Pose(name, [], grips, placed);
    }

    static Pose Embedded(string name, string table, bool hidesWeapons = false, bool leftFromClip = false)
    {
        using var s = typeof(Pose).Assembly.GetManifestResourceStream($"poses.{table}.tsv")
                      ?? throw new InvalidOperationException($"pose table {table} is not embedded");
        using var r = new StreamReader(s);
        var pose = FromTable(name, r);
        // The clips' weapon bones hold blades backwards and shields inside-out compared with the game (which attaches
        // weapons through the model's own dummies), so sampled poses take the hand-made grips and turn the hands to them.
        // The left hand, though, holds on the clip's own frame (Ds3IdleLeftGrip), which the game's attachment explains.
        var grips = leftFromClip ? new Dictionary<string, Matrix4x4>(Rest.Grips) { ["L_Weapon"] = Ds3IdleLeftGrip } : Rest.Grips;
        return new Pose(pose.Name, [], grips, pose.Placed) { HidesWeapons = hidesWeapons, HandsFollowGrips = true, LeftFromClip = leftFromClip };
    }

    /// <summary>
    /// A grip from two directions in character space: where the weapon's local axis <paramref name="primary"/> points
    /// and roughly where <paramref name="secondary"/> points (made square to the first).
    /// </summary>
    public static Matrix4x4 Grip(Axis primary, Vector3 primaryDir, Axis secondary, Vector3 secondaryDir)
    {
        var p = Vector3.Normalize(primaryDir);
        var q = Vector3.Normalize(secondaryDir - Vector3.Dot(secondaryDir, p) * p);
        var axes = new Vector3[3];
        axes[(int)primary] = p;
        axes[(int)secondary] = q;
        int third = 3 - (int)primary - (int)secondary;
        // Right-handed: X = Y x Z, Y = Z x X, Z = X x Y.
        axes[third] = Vector3.Cross(axes[(third + 1) % 3], axes[(third + 2) % 3]);
        return new Matrix4x4(axes[0].X, axes[0].Y, axes[0].Z, 0, axes[1].X, axes[1].Y, axes[1].Z, 0, axes[2].X, axes[2].Y, axes[2].Z, 0, 0, 0, 0, 1);
    }

    public enum Axis { X, Y, Z }

    public static Pose Bind { get; } = new("Bind", []);

    /// <summary>
    /// Standing at rest, like a character on the equipment screen: arms lowered to the sides, elbows a little bent,
    /// hands forward. The character faces -Z; its left side is -X in Godot space.
    /// </summary>
    public static Pose Rest { get; } = new("Rest",
    [
        new("L_UpperArm", Vector3.UnitZ, 34f),
        new("R_UpperArm", Vector3.UnitZ, -34f),
        new("L_Forearm", Vector3.UnitX, 18f),
        new("R_Forearm", Vector3.UnitX, 18f),
    ],
    new Dictionary<string, Matrix4x4>
    {
        // Right hand: blade (the weapon's -Y) forward and down, flat facing in.
        ["R_Weapon"] = Grip(Axis.Y, new Vector3(-0.05f, 0.6f, 0.8f), Axis.Z, new Vector3(-0.6f, 0, 0.8f)),
        // Left hand: shield face (its -Z) forward and out to the left, its long axis (X) up and leaning back, carried low.
        ["L_Weapon"] = Grip(Axis.Z, new Vector3(0.8f, 0, 0.6f), Axis.X, new Vector3(-0.3f, 0.75f, 0.6f)),
    });

    /// <summary>
    /// DS3's own standing idle (c0000 a000_000000, first frame): weight on one leg, arms loose, weapons held the
    /// way the game holds them. The clip's turn of the whole body is taken out so the character faces the camera.
    /// </summary>
    public static Pose Ds3Idle => _ds3Idle.Value;
    static readonly Lazy<Pose> _ds3Idle = new(() => Embedded("Ds3Idle", "ds3-idle", leftFromClip: true));

    /// <summary>
    /// Resting at a bonfire, from DS3's own sitting loop (c0000 a000_068011, first frame): on the ground, knees up, one
    /// arm over a knee. The hips sit about 0.1 m above the character's origin, which stays on the floor; it faces -Z.
    /// Weapons are put down.
    /// </summary>
    public static Pose BonfireSit => _bonfireSit.Value;
    static readonly Lazy<Pose> _bonfireSit = new(() => Embedded("BonfireSit", "ds3-bonfire-sit", hidesWeapons: true));

    /// <summary>
    /// <see cref="Rest"/> on DS2's skeleton, whose bind pose already has the arms half lowered (an A rather than a T).
    /// The weapon grips are the same, since they are given in character space.
    /// </summary>
    public static Pose Ds2Rest { get; } = new("Ds2Rest",
    [
        // DS2 skins the shoulder and elbow partly to helper bones that are siblings of the arm bones, so they turn
        // with them.
        new("L_UpperArm", Vector3.UnitZ, 38f), new("L_Shoulder", Vector3.UnitZ, 38f), new("LUpArmTwist", Vector3.UnitZ, 38f),
        new("R_UpperArm", Vector3.UnitZ, -38f), new("R_Shoulder", Vector3.UnitZ, -38f), new("RUpArmTwist", Vector3.UnitZ, -38f),
        new("L_Forearm", Vector3.UnitX, 15f), new("L_ForeTwist", Vector3.UnitX, 15f), new("L_Elbow", Vector3.UnitX, 7f),
        new("R_Forearm", Vector3.UnitX, 15f), new("R_ForeTwist", Vector3.UnitX, 15f), new("R_Elbow", Vector3.UnitX, 7f),
    ], Rest.Grips);

    /// <summary><see cref="Rest"/> on DSR's skeleton, whose bind pose is a full T. Its upper-arm twist bones are
    /// siblings of the upper arms and its forearm twist bones children of them, so they get the same turns.</summary>
    public static Pose DsrRest { get; } = new("DsrRest",
    [
        new("L_UpperArm", Vector3.UnitZ, 74f), new("LUpArmTwist", Vector3.UnitZ, 74f),
        new("R_UpperArm", Vector3.UnitZ, -74f), new("RUpArmTwist", Vector3.UnitZ, -74f),
        new("L_Forearm", Vector3.UnitX, 18f), new("L_ForeTwist", Vector3.UnitX, 18f),
        new("R_Forearm", Vector3.UnitX, 18f), new("R_ForeTwist", Vector3.UnitX, 18f),
    ], Rest.Grips);

    /// <summary>DS2's helper bones: siblings of the arm and leg bones that skin the shoulder, elbow and knee.</summary>
    public static IReadOnlyList<BoneFollow> Ds2Helpers { get; } =
    [
        .. new[] { "L", "R" }.SelectMany(s => new BoneFollow[]
        {
            new($"{s}_Shoulder", $"{s}_UpperArm"), new($"{s}UpArmTwist", $"{s}_UpperArm"),
            new($"{s}_ForeTwist", $"{s}_Forearm"), new($"{s}_Elbow", $"{s}_Forearm", 0.5f),
            new($"{s}CalfTwist", $"{s}_Calf"), new($"{s}_Knee", $"{s}_Calf", 0.5f),
        }),
    ];

    /// <summary>DSR's helper bones (upper-arm, forearm and calf twists), siblings of the limb bones.</summary>
    public static IReadOnlyList<BoneFollow> DsrHelpers { get; } =
    [
        .. new[] { "L", "R" }.SelectMany(s => new BoneFollow[]
        {
            new($"{s}UpArmTwist", $"{s}_UpperArm"), new($"{s}_ForeTwist", $"{s}_Forearm"), new($"{s}CalfTwist", $"{s}_Calf"),
        }),
    ];

    public IReadOnlyDictionary<string, Matrix4x4> Solve(Skeleton skeleton)
    {
        var turns = Turns.GroupBy(t => t.Bone).ToDictionary(g => g.Key, g => g.ToList());
        var aims = Aims.GroupBy(a => a.Bone).ToDictionary(g => g.Key, g => g.Last());
        var follows = Follows.GroupBy(f => f.Bone).ToDictionary(g => g.Key, g => g.Last());
        var delta = new Dictionary<string, Matrix4x4>();
        // The turn each bone makes on top of its parent, for the helper bones that follow it.
        var own = new Dictionary<string, Quaternion>();

        static Matrix4x4 About(Vector3 pivot, Quaternion q) =>
            Matrix4x4.CreateTranslation(-pivot) * Matrix4x4.CreateFromQuaternion(q) * Matrix4x4.CreateTranslation(pivot);

        // A follower can come before its leader in the order, so bones are solved on demand.
        Matrix4x4 Of(string bone)
        {
            if (delta.TryGetValue(bone, out var done)) return done;
            var d = Placed.TryGetValue(bone, out var placed) ? placed
                : skeleton.Parent.TryGetValue(bone, out var p) && p != null && skeleton.World.ContainsKey(p) ? Of(p) : Matrix4x4.CreateTranslation(Shift);
            var pivot = Vector3.Transform(skeleton.World[bone].Translation, d);
            var q = Quaternion.Identity;
            if (Oriented.TryGetValue(bone, out var target))
            {
                var now = d;
                now.Translation = Vector3.Zero;
                // Row vectors: the bone's rotation is now * extra, which should equal target.
                q = Quaternion.Normalize(Quaternion.Concatenate(Quaternion.Inverse(Quaternion.CreateFromRotationMatrix(now)), target));
            }
            if (aims.TryGetValue(bone, out var aim) && skeleton.World.TryGetValue(aim.Toward, out var toward))
            {
                var line = Vector3.TransformNormal(toward.Translation - skeleton.World[bone].Translation, d);
                var swing = FromTo(line, aim.Direction);
                q = swing;
                if (aim.Side != null && skeleton.World.TryGetValue(aim.Side, out var side) && aim.SideDirection.LengthSquared() > 0)
                {
                    // Roll about the aimed line so the side bone lies toward the wanted side.
                    var axis = Vector3.Normalize(aim.Direction);
                    var have = Vector3.Transform(Vector3.TransformNormal(side.Translation - toward.Translation, d), swing);
                    var a = have - Vector3.Dot(have, axis) * axis;
                    var b = aim.SideDirection - Vector3.Dot(aim.SideDirection, axis) * axis;
                    if (a.LengthSquared() > 1e-10f && b.LengthSquared() > 1e-10f)
                        q = Quaternion.Normalize(Quaternion.Concatenate(swing, FromTo(a, b)));
                }
            }
            if (follows.TryGetValue(bone, out var f) && skeleton.World.ContainsKey(f.Leader))
            {
                Of(f.Leader);
                if (own.TryGetValue(f.Leader, out var lq)) q = Quaternion.Normalize(Quaternion.Slerp(Quaternion.Identity, lq, f.Weight));
            }
            if (q != Quaternion.Identity) d *= About(pivot, q);
            own[bone] = q;
            if (HandsFollowGrips && bone.Length > 2 && bone.EndsWith("_Hand") && !(LeftFromClip && bone == "L_Hand") && Grips.TryGetValue(bone[..2] + "Weapon", out var grip)
                && skeleton.World.TryGetValue(bone[..2] + "Weapon", out var weaponBind))
            {
                var now = weaponBind * d;
                now.Translation = Vector3.Zero;
                var g = grip;
                g.Translation = Vector3.Zero;
                var turn = Quaternion.Normalize(Quaternion.Concatenate(Quaternion.Inverse(Quaternion.CreateFromRotationMatrix(now)),
                    Quaternion.CreateFromRotationMatrix(g)));
                d *= About(pivot, turn);
            }
            if (turns.TryGetValue(bone, out var list))
            {
                // Turn about the joint where the parent's turns have already moved it.
                foreach (var t in list)
                {
                    var axis = Vector3.TransformNormal(Vector3.Normalize(t.Axis), d);
                    d *= About(pivot, Quaternion.CreateFromAxisAngle(Vector3.Normalize(axis), t.Degrees * MathF.PI / 180f));
                }
            }
            return delta[bone] = d;
        }

        foreach (var bone in skeleton.Order) Of(bone);
        return delta;
    }

    /// <summary>The shortest turn taking direction <paramref name="a"/> to <paramref name="b"/>.</summary>
    static Quaternion FromTo(Vector3 a, Vector3 b)
    {
        a = Vector3.Normalize(a);
        b = Vector3.Normalize(b);
        float dot = Math.Clamp(Vector3.Dot(a, b), -1f, 1f);
        if (dot > 0.99999f) return Quaternion.Identity;
        var axis = Vector3.Cross(a, b);
        if (axis.LengthSquared() < 1e-12f)
        {
            axis = Vector3.Cross(a, Vector3.UnitX);
            if (axis.LengthSquared() < 1e-6f) axis = Vector3.Cross(a, Vector3.UnitY);
        }
        return Quaternion.CreateFromAxisAngle(Vector3.Normalize(axis), MathF.Acos(dot));
    }

    /// <summary>
    /// Moves a mesh from bind pose to this pose (linear blend skinning on the CPU). Bones the skeleton does not
    /// know (cloth and armor bones of the part itself) move with their nearest known ancestor in
    /// <paramref name="nodeParents"/>; without one they stay where they are. Returns new position and normal arrays.
    /// </summary>
    public static (float[] Positions, float[] Normals, float[] Tangents) Skin(PartMesh mesh, IReadOnlyList<string> nodeNames,
        IReadOnlyDictionary<string, Matrix4x4> deltas, IReadOnlyList<int>? nodeParents = null)
    {
        int n = mesh.VertexCount;
        var pos = new float[n * 3];
        var nrm = new float[n * 3];
        var tan = (float[])mesh.Tangents.Clone();
        var byNode = new Matrix4x4?[nodeNames.Count];
        for (int i = 0; i < nodeNames.Count; i++)
        {
            int k = i;
            for (int depth = 0; k >= 0 && k < nodeNames.Count && depth < 64; depth++)
            {
                if (deltas.TryGetValue(nodeNames[k], out var m)) { byNode[i] = m; break; }
                k = nodeParents != null && k < nodeParents.Count ? nodeParents[k] : -1;
            }
        }
        for (int v = 0; v < n; v++)
        {
            var p = new Vector3(mesh.Positions[v * 3], mesh.Positions[v * 3 + 1], mesh.Positions[v * 3 + 2]);
            var no = new Vector3(mesh.Normals[v * 3], mesh.Normals[v * 3 + 1], mesh.Normals[v * 3 + 2]);
            var ta = new Vector3(mesh.Tangents[v * 4], mesh.Tangents[v * 4 + 1], mesh.Tangents[v * 4 + 2]);
            Vector3 sp = Vector3.Zero, sn = Vector3.Zero, st = Vector3.Zero;
            float total = 0;
            for (int k = 0; k < 4; k++)
            {
                int b = mesh.Bones[v * 4 + k];
                float w = mesh.Weights[v * 4 + k];
                if (b < 0 || w <= 0) continue;
                var m = b < byNode.Length ? byNode[b] : null;
                sp += w * (m is { } mm ? Vector3.Transform(p, mm) : p);
                sn += w * (m is { } mn ? Vector3.TransformNormal(no, mn) : no);
                st += w * (m is { } mt ? Vector3.TransformNormal(ta, mt) : ta);
                total += w;
            }
            if (total <= 0) { sp = p; sn = no; st = ta; }
            else if (Math.Abs(total - 1) > 1e-4f) sp /= total;
            if (sn.LengthSquared() > 0) sn = Vector3.Normalize(sn);
            pos[v * 3] = sp.X; pos[v * 3 + 1] = sp.Y; pos[v * 3 + 2] = sp.Z;
            nrm[v * 3] = sn.X; nrm[v * 3 + 1] = sn.Y; nrm[v * 3 + 2] = sn.Z;
            if (st.LengthSquared() > 0) st = Vector3.Normalize(st);
            tan[v * 4] = st.X; tan[v * 4 + 1] = st.Y; tan[v * 4 + 2] = st.Z;
        }
        return (pos, nrm, tan);
    }
}

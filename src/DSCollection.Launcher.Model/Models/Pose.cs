using System.Numerics;

namespace DSCollection.Launcher.Model.Models;

/// <summary>One bone turned about an axis through its joint. The axis is in the character's bind-pose space (Godot axes).</summary>
public sealed record BoneTurn(string Bone, Vector3 Axis, float Degrees);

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

    public Pose(string name, IReadOnlyList<BoneTurn> turns, IReadOnlyDictionary<string, Matrix4x4>? grips = null)
    {
        Name = name;
        Turns = turns;
        Grips = grips ?? new Dictionary<string, Matrix4x4>();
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

    public IReadOnlyDictionary<string, Matrix4x4> Solve(Skeleton skeleton)
    {
        var turns = Turns.GroupBy(t => t.Bone).ToDictionary(g => g.Key, g => g.ToList());
        var delta = new Dictionary<string, Matrix4x4>();
        foreach (var bone in skeleton.Order)
        {
            var d = skeleton.Parent.TryGetValue(bone, out var p) && p != null && delta.TryGetValue(p, out var pd) ? pd : Matrix4x4.Identity;
            if (turns.TryGetValue(bone, out var list))
            {
                // Turn about the joint where the parent's turns have already moved it.
                var pivot = Vector3.Transform(skeleton.World[bone].Translation, d);
                foreach (var t in list)
                {
                    var axis = Vector3.TransformNormal(Vector3.Normalize(t.Axis), d);
                    var r = Matrix4x4.CreateTranslation(-pivot) * Matrix4x4.CreateFromAxisAngle(Vector3.Normalize(axis), t.Degrees * MathF.PI / 180f)
                            * Matrix4x4.CreateTranslation(pivot);
                    d *= r;
                }
            }
            delta[bone] = d;
        }
        return delta;
    }

    /// <summary>
    /// Moves a mesh from bind pose to this pose (linear blend skinning on the CPU). Bones the skeleton does not
    /// know stay where they are. Returns new position and normal arrays.
    /// </summary>
    public static (float[] Positions, float[] Normals, float[] Tangents) Skin(PartMesh mesh, IReadOnlyList<string> nodeNames,
        IReadOnlyDictionary<string, Matrix4x4> deltas)
    {
        int n = mesh.VertexCount;
        var pos = new float[n * 3];
        var nrm = new float[n * 3];
        var tan = (float[])mesh.Tangents.Clone();
        var byNode = new Matrix4x4?[nodeNames.Count];
        for (int i = 0; i < nodeNames.Count; i++) byNode[i] = deltas.TryGetValue(nodeNames[i], out var m) ? m : null;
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

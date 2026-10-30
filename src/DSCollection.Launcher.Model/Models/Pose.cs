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

    public Pose(string name, IReadOnlyList<BoneTurn> turns)
    {
        Name = name;
        Turns = turns;
    }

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
    ]);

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

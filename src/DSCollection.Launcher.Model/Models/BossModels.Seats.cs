using System.Numerics;
using DSCollection.Core.Model;

namespace DSCollection.Launcher.Model.Models;

public sealed partial class BossModels
{
    /// <summary>
    /// An NPC seated as the game seats it (data/codex/seats.tsv): the chr in its sitting pose (this instance's pose tables,
    /// data/ref/poses/seats first) with the seat's model placed under it, <paramref name="placement"/> in the NPC's root
    /// space (Godot axes), as one part standing on Y = 0 and centred. Null when the chr is missing.
    /// </summary>
    public BossModel? LoadSeated(Game game, string name, string chr, PartModel seat, Matrix4x4 placement)
    {
        if (LoadChr(game, chr) is not { } part) return null;
        var npc = Posed(game, Textured(Shown(game, part)));
        int offset = npc.Materials.Count;
        // The seat is rigid: its vertices are placed once, and it hangs from no bone (it stays put however the body moves).
        var seatMeshes = seat.Meshes.Select(m =>
        {
            var pos = (float[])m.Positions.Clone();
            var nrm = (float[])m.Normals.Clone();
            var tan = (float[])m.Tangents.Clone();
            for (int i = 0; i < m.VertexCount; i++)
            {
                var p = Vector3.Transform(new Vector3(pos[i * 3], pos[i * 3 + 1], pos[i * 3 + 2]), placement);
                pos[i * 3] = p.X; pos[i * 3 + 1] = p.Y; pos[i * 3 + 2] = p.Z;
                if (i * 3 + 2 < nrm.Length)
                {
                    var n = Vector3.TransformNormal(new Vector3(nrm[i * 3], nrm[i * 3 + 1], nrm[i * 3 + 2]), placement);
                    if (n.LengthSquared() > 1e-12f) n = Vector3.Normalize(n);
                    nrm[i * 3] = n.X; nrm[i * 3 + 1] = n.Y; nrm[i * 3 + 2] = n.Z;
                }
                if (i * 4 + 3 < tan.Length)
                {
                    var t = Vector3.TransformNormal(new Vector3(tan[i * 4], tan[i * 4 + 1], tan[i * 4 + 2]), placement);
                    if (t.LengthSquared() > 1e-12f) t = Vector3.Normalize(t);
                    tan[i * 4] = t.X; tan[i * 4 + 1] = t.Y; tan[i * 4 + 2] = t.Z;
                }
            }
            return m with
            {
                Material = m.Material + offset, Positions = pos, Normals = nrm, Tangents = tan,
                Bones = Enumerable.Repeat(-1, m.VertexCount * 4).ToArray(), Weights = new float[m.VertexCount * 4],
            };
        });
        var textures = new Dictionary<string, byte[]>(npc.Textures.ToDictionary(t => t.Key, t => t.Value), StringComparer.OrdinalIgnoreCase);
        foreach (var (k, v) in seat.Textures) textures.TryAdd(k, v);
        var merged = new PartModel
        {
            Name = npc.Name, Meshes = npc.Meshes.Concat(seatMeshes).ToList(), Materials = npc.Materials.Concat(seat.Materials).ToList(),
            Textures = textures, NodeNames = npc.NodeNames, NodeParents = npc.NodeParents,
        };
        var grounded = Grounded(merged, 0, name);
        var (min, max) = Bounds(grounded);
        return new BossModel(grounded, max - min, false);
    }
}

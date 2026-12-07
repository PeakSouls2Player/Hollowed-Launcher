using System.Numerics;
using BonfireCollection.Model;
using SoulsFormats;

namespace BonfireCollection.Commands;

/// <summary>
/// ds2-obj-bodies TARGET: collision bodies for the DS2 animated objects of a slot (Rules\ds2-anim-objects.tsv), as
/// body files BonfireHavok ds3-objphysics turns into DS3 object physics (data\model\obj\o539NNN\300.lbod).
/// DS2's own oAA_BBBB_h.hkx is hkpPhysicsData (old Havok physics); DS3 reads only hknp scenes, so carried over as it
/// was the object had NO collision: the player and ragdolls walked through doors and Majula's rotunda (Michael
/// 2026-10-28). One body per FLVER bone, named after the bone (that is how DS3 keeps a body on its bone while the
/// object animates), holding the triangles whose first vertex is weighted mostly to that bone, in bone-local space,
/// at the bone's bind transform; alpha-tested leaf/cloth materials are skipped.
/// </summary>
public static class Ds2ObjBodies
{
    public static int Run(string[] args)
    {
        string target = args[1];
        string rules = Path.Combine(AppContext.BaseDirectory, "Rules", "ds2-anim-objects.tsv");
        var rows = File.ReadLines(rules).Where(l => l.Length > 0 && !l.StartsWith('#')).Select(l => l.Split('\t')).Where(c => c[0] == target).ToList();
        int objects = 0, bodies = 0, tris = 0;
        foreach (var c in rows)
        {
            string ds3 = c[2];
            string bndPath = Path.Combine(Program.BuildDir, "obj", $"{ds3}.objbnd.dcx");
            if (!File.Exists(bndPath)) { Console.WriteLine($"  {ds3}: no objbnd"); continue; }
            var bnd = BND4.Read(bndPath);
            var fl = FLVER2.Read(bnd.Files.First(f => f.Name.EndsWith(".flver", StringComparison.OrdinalIgnoreCase)).Bytes);
            var world = fl.Nodes.Select((_, i) => NodeWorld(fl, i)).ToArray();
            var perBone = new Dictionary<int, List<TriFile.Tri>>();
            foreach (var mesh in fl.Meshes)
            {
                string mtd = Path.GetFileName(fl.Materials[mesh.MaterialIndex].MTD);
                if (mtd.Contains("_al", StringComparison.OrdinalIgnoreCase) || mtd.Contains("Alp", StringComparison.OrdinalIgnoreCase)) continue;   // cut-out cards: no floor
                var fs = mesh.FaceSets.FirstOrDefault(f => f.Flags == FLVER2.FaceSet.FSFlags.None) ?? mesh.FaceSets.FirstOrDefault();
                if (fs == null) continue;
                var v = mesh.Vertices;
                int Bone(FLVER.Vertex x)
                {
                    int best = 0; float w = -1;
                    for (int k = 0; k < 4; k++) if (x.BoneWeights[k] > w) { w = x.BoneWeights[k]; best = x.BoneIndices[k]; }
                    if (w <= 0) best = Math.Max(0, mesh.NodeIndex);
                    return best >= 0 && best < fl.Nodes.Count ? best : 0;
                }
                var idx = fs.Triangulate(fs.TriangleStrip);
                for (int t = 0; t + 2 < idx.Count; t += 3)
                {
                    int a = idx[t], b = idx[t + 1], cc = idx[t + 2];
                    int bone = Bone(v[a]);
                    if (!Matrix4x4.Invert(world[bone], out var local)) local = Matrix4x4.Identity;
                    (perBone.TryGetValue(bone, out var list) ? list : perBone[bone] = new()).Add(new TriFile.Tri(
                        Vector3.Transform(v[a].Position, local), Vector3.Transform(v[b].Position, local), Vector3.Transform(v[cc].Position, local), 2));   // 2 = stone, as DS1 object bodies
                }
            }
            var list2 = perBone.OrderBy(p => p.Key).Select(p => new ObjPhysics.Body(fl.Nodes[p.Key].Name, 4, world[p.Key], p.Value)).ToList();   // 4 = keyframed (follows its bone)
            if (list2.Count == 0) { Console.WriteLine($"  {ds3}: no solid triangles"); continue; }
            string dir = Path.Combine(Ds1Collision.ModelDir, "obj", ds3); Directory.CreateDirectory(dir);
            ObjPhysics.Write(Path.Combine(dir, "300.lbod"), list2);
            objects++; bodies += list2.Count; tris += list2.Sum(b => b.Tris.Count);
        }
        Console.WriteLine($"{objects} DS2 animated objects: {bodies} bodies ({tris} triangles) -> {Path.Combine(Ds1Collision.ModelDir, "obj")}\\o539NNN\\300.lbod; next: BonfireHavok ds3-objphysics {Path.Combine(Ds1Collision.ModelDir, "obj")} {Path.Combine(Program.BuildDir, "obj")}");
        return 0;
    }

    static Matrix4x4 NodeWorld(FLVER2 fl, int i)
    {
        var m = Matrix4x4.Identity;
        for (int n = i; n >= 0 && n < fl.Nodes.Count; n = fl.Nodes[n].ParentIndex) m *= fl.Nodes[n].ComputeLocalTransform();
        return m;
    }
}

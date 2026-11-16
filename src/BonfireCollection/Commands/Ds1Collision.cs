using System.Numerics;
using BonfireCollection.Model;
using Lordran.Tools.Formats.Havok;
using SoulsFormats;

namespace BonfireCollection.Commands;

/// <summary>
/// ds1-collision mAA_BB_00_00 [...]: DS1 (DSR) map collision -> the neutral model (data\model\mAA_BB\collision\{h,l}\
/// NAME.tri). DSR collision is hkpMoppBvTreeShape over FromSoft's CustomParamStorageExtendedMeshShape: BXF3 binders; one storage
/// subpart per hit material (CustomMeshParameter.materialNameData = HitMtrlParam id), float4 vertices, u16 (or u32)
/// indices, 3 or 4 per triangle. Every triangle keeps its subpart's material. Checks: indices in range, no NaN.
/// </summary>
public static class Ds1Collision
{
    public const string DsrMap = @"C:\Program Files (x86)\Steam\steamapps\common\DARK SOULS REMASTERED\map";
    public static readonly string ModelDir = Path.Combine(Path.GetDirectoryName(Program.DataDir)!, "model");

    public static int Run(string[] args)
    {
        int bad = 0;
        foreach (string map in args[1..])
        {
            long tris = 0; int bodies = 0;
            var mats = new SortedDictionary<int, int>();
            foreach (string kind in new[] { "h", "l" })
            {
                string bhd = Path.Combine(DsrMap, map, $"{kind}{map[1..]}.hkxbhd");
                if (!File.Exists(bhd)) continue;
                foreach (var f in BXF3.Read(bhd, Path.ChangeExtension(bhd, ".hkxbdt")).Files) // DSR: BXF3
                {
                    string name = Path.GetFileName(f.Name).Split('.')[0];
                    var list = Triangles(DCX.Is(f.Bytes) ? DCX.Decompress(f.Bytes) : f.Bytes, out int dropped);
                    bad += dropped;
                    foreach (var t in list) mats[t.Material] = mats.GetValueOrDefault(t.Material) + 1;
                    TriFile.Write(Path.Combine(ModelDir, map, "collision", kind, name + ".tri"), list);
                    tris += list.Count; bodies++;
                }
            }
            Console.WriteLine($"{map}: {bodies} collision bodies, {tris:N0} triangles, materials {string.Join(" ", mats.Select(m => $"{m.Key}:{m.Value}"))} -> {Path.Combine(ModelDir, map, "collision")}");
        }
        if (bad > 0) Console.WriteLine($"  {bad} triangles dropped (index out of range or NaN)");
        return bad > 0 ? 2 : 0;
    }

    public static List<TriFile.Tri> Triangles(byte[] tagfile, out int dropped)
    {
        var tag = new HkTagfile(tagfile);
        static HkTagfile.HkObj O(object? v) => (HkTagfile.HkObj)v!;
        static List<object?> L(object? v) => (List<object?>)v!;
        static float[] F(object? v) => L(v).Select(x => Convert.ToSingle(x)).ToArray();
        var rb = O(L(O(L(O(O(L(tag.Root!["namedVariants"])[0])["variant"])["systems"])[0])["rigidBodies"])[0]);
        var mesh = O(O(O(O(rb["collidable"])["shape"])["child"])["childShape"]);
        var subparts = L(mesh["trianglesSubparts"]).Cast<HkTagfile.HkObj>().ToList();
        var storage = L(mesh["meshstorage"]).Cast<HkTagfile.HkObj>().ToList();
        var materials = L(mesh["materialArray"]).Cast<HkTagfile.HkObj>().ToList();
        var result = new List<TriFile.Tri>();
        dropped = 0;
        for (int i = 0; i < storage.Count; i++)
        {
            int material = i < materials.Count ? Convert.ToInt32(materials[i]["materialNameData"] ?? 0) : 0;
            var verts = L(storage[i]["vertices"]).Select(v => { var a = F(v); return new Vector3(a[0], a[1], a[2]); }).ToList();
            var idx = L(storage[i]["indices16"]).Select(x => Convert.ToInt32(x)).ToList();
            if (idx.Count == 0) idx = L(storage[i]["indices32"]).Select(x => Convert.ToInt32(x)).ToList();
            int nt = i < subparts.Count ? Convert.ToInt32(subparts[i]["numTriangleShapes"]) : idx.Count / 4;
            int step = nt > 0 && idx.Count >= nt * 4 ? 4 : 3;
            for (int t = 0; t + 2 < idx.Count && t / step < nt; t += step)
            {
                if (idx[t] >= verts.Count || idx[t + 1] >= verts.Count || idx[t + 2] >= verts.Count) { dropped++; continue; }
                var tri = new TriFile.Tri(verts[idx[t]], verts[idx[t + 1]], verts[idx[t + 2]], material);
                if (float.IsNaN(tri.A.X + tri.B.X + tri.C.X)) { dropped++; continue; }
                result.Add(tri);
            }
        }
        return result;
    }
}

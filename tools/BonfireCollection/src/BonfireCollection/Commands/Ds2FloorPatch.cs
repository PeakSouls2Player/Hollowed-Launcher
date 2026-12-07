using System.Numerics;
using BonfireCollection.Model;
using Lordran.Tools.Build.Maps;
using SoulsFormats;

namespace BonfireCollection.Commands;

/// <summary>
/// ds2-floor-patch ds2-PRIMARY: invisible floor wherever the DS2 navmesh says "walkable" but no collision the slot
/// places lies under it. DS2's collision pieces leave cracks at their seams, doorways and ladder feet (DS2 fills some with
/// object collision or streams the neighbour's piece); in the merged slot those were holes the player fell through
/// (Things Betwixt -> Majula, Michael 2026-10-28). A navmesh face of member k whose centre has no floor within 0.5 m
/// above to 1 m below goes, 3 cm lower, into k's patch model h97_9k00 (both windings), so the navmesh's own surface
/// closes the hole.
/// A floor counts only if the game makes it solid while k is loaded: k's own placed collisions (DS2 filter-100 parts and
/// k's static-object collision h7k_9000) or those of a member DS2 connects k to (ConnectCollision either way). Never a
/// DS2 special volume (h99/h9k, not placed: Ds2Msb.SpecialVolumes), an exit wall (h98) or an overlapping area DS2 never
/// loads with k (Heide's h33_1600 had hidden a hole on Huntsman's Copse's plank stair; the Shaded Woods path's h51_0400
/// one at Things Betwixt). Only walkable faces are patched (|normal y| >= 0.7): steep faces are ladder links and slopes,
/// and none within 1 m of a ladder object (ds2-objects ladders o538NNN at their DS2 placement).
/// ds2-msb places the patches; run after ds2-exit-walls / ds2-static-objects and before ds3-collision.
/// </summary>
public static class Ds2FloorPatch
{
    public static string Name(int k) => $"h97_9{k}00";

    /// <summary>Member pairs DS2 loads together: a ConnectCollision of one names the other (both directions).</summary>
    public static HashSet<(int, int)> Neighbours(IList<string> members, string data)
    {
        var n = new HashSet<(int, int)>();
        for (int k = 0; k < members.Count; k++)
            foreach (var cc in MSB2.Read(Path.Combine(data, "map", members[k], members[k] + ".msb")).Parts.ConnectCollisions)
            {
                int t = members.IndexOf($"m{cc.MapID[0]:00}_{cc.MapID[1]:00}_{cc.MapID[2]:00}_{cc.MapID[3]:00}");
                if (t >= 0 && t != k) { n.Add((k, t)); n.Add((t, k)); }
            }
        return n;
    }

    /// <summary>
    /// Every placed DS2 ladder (Rules\ds2-objects.tsv kind ladder) as (world -> ladder-local matrix, local box): the box is
    /// the built ladder FLVER's (data\ds3-build\obj\o538NNN.objbnd.dcx), else 1.2 x 6 x 1.2 m.
    /// </summary>
    public static List<(Matrix4x4 ToLocal, Vector3 Lo, Vector3 Hi, int Member)> Ladders(IList<string> members, string data)
    {
        string rules = Path.Combine(AppContext.BaseDirectory, "Rules", "ds2-objects.tsv");
        var result = new List<(Matrix4x4, Vector3, Vector3, int)>();
        if (!File.Exists(rules) || members.Count == 0) return result;
        string target = MapIds.Target("ds2-" + members[0]);
        var ladder = File.ReadLines(rules).Where(l => l.Length > 0 && !l.StartsWith('#')).Select(l => l.Split('\t'))
            .Where(c => c.Length > 3 && c[0] == target && c[3] == "ladder").ToDictionary(c => c[1], c => c[2], StringComparer.OrdinalIgnoreCase);
        var boxes = new Dictionary<string, (Vector3, Vector3)>();
        for (int k = 0; k < members.Count; k++)
            foreach (var o in MSB2.Read(Path.Combine(data, "map", members[k], members[k] + ".msb")).Parts.Objects)
            {
                if (!ladder.TryGetValue(o.ModelName, out var ds3)) continue;
                if (!boxes.TryGetValue(ds3, out var box))
                {
                    box = (new Vector3(-0.6f, 0, -0.6f), new Vector3(0.6f, 6, 0.6f));
                    string bnd = Path.Combine(Program.BuildDir, "obj", ds3 + ".objbnd.dcx");
                    if (File.Exists(bnd))
                    {
                        var f = BND4.Read(bnd).Files.FirstOrDefault(x => x.Name.EndsWith(".flver", StringComparison.OrdinalIgnoreCase));
                        if (f != null) { var fl = FLVER2.Read(f.Bytes); box = (fl.Header.BoundingBoxMin, fl.Header.BoundingBoxMax); }
                    }
                    boxes[ds3] = box;
                }
                var w = Ds2Collision.Placement(o.Position + Ds2Group.PartDelta(members[k], data), o.Rotation, o.Scale);
                if (Matrix4x4.Invert(w, out var inv)) result.Add((inv, box.Item1, box.Item2, k));
            }
        return result;
    }

    /// <summary>Is p within <paramref name="margin"/> of a ladder's box?</summary>
    public static bool NearLadder(List<(Matrix4x4 ToLocal, Vector3 Lo, Vector3 Hi, int Member)> ladders, Vector3 p, float margin = 1f)
    {
        foreach (var (inv, lo, hi, _) in ladders)
        {
            var q = Vector3.Transform(p, inv);
            if (q.X >= lo.X - margin && q.X <= hi.X + margin && q.Y >= lo.Y - margin && q.Y <= hi.Y + margin && q.Z >= lo.Z - margin && q.Z <= hi.Z + margin) return true;
        }
        return false;
    }

    public static int Run(string[] args)
    {
        string group = args[1], primary = group["ds2-".Length..], data = Ds2Collision.DefaultData;
        float minNy = 0.7f; for (int i = 2; i < args.Length; i++) if (args[i] == "--min-ny") minNy = float.Parse(args[++i], System.Globalization.CultureInfo.InvariantCulture);   // walkable: |normal y| >= minNy
        string dir = Path.Combine(Ds1Collision.ModelDir, group), collDir = Path.Combine(dir, "collision", "h");
        var members = Ds2Group.Members(MapIds.Target(group));
        if (members.Count == 0) members.Add(primary);
        foreach (string old in Directory.GetFiles(collDir, "h97_9*.tri")) File.Delete(old);
        // what the slot places, per member: ordinary DS2 collisions (special volumes are not placed) + static-object collision
        var memberOf = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (int k = 0; k < members.Count; k++)
        {
            foreach (var c in MSB2.Read(Path.Combine(data, "map", members[k], members[k] + ".msb")).Parts.Collisions)
                if (Ds2Msb.Ds3HitFilter(Ds2Msb.Ds2HitFilter(c)) >= 0) memberOf[Ds2Group.Collision(c.ModelName, k)] = k;
            memberOf[Ds2StaticObjects.CollisionName(k)] = k;
        }
        var neighbours = Neighbours(members, data);
        var tris = Directory.GetFiles(collDir, "*.tri").Where(f => memberOf.ContainsKey(Path.GetFileNameWithoutExtension(f)))
            .SelectMany(f => TriFile.Read(f).Select(t => new FloorProbe.Tri(t.A, t.B, t.C, Path.GetFileNameWithoutExtension(f)))).ToList();
        var probe = new FloorProbe(tris);
        var ladders = Ladders(members, data);
        var patch = members.Select(_ => new List<TriFile.Tri>()).ToArray();
        int faces = 0, steep = 0, nearLadder = 0, deep = 0;
        foreach (var nv in Ds2ExitWalls.ReadNavs(dir))
        {
            int k = nv.Member;
            if (k >= members.Count) continue;
            foreach (var f in nv.Faces)
            {
                Vector3 a = nv.V[f[0]], b = nv.V[f[1]], c = nv.V[f[2]];
                var centre = (a + b + c) / 3;
                // floors solid while k is loaded: k's own or a DS2 neighbour's
                var hits = probe.Down(centre.X, centre.Z).Where(h => memberOf.TryGetValue(h.Part, out int hm) && (hm == k || neighbours.Contains((k, hm))));
                if (hits.Any(h => h.Y <= centre.Y + 0.5f && h.Y > centre.Y - 1f)) continue;
                var n = Vector3.Cross(b - a, c - a);
                if (n.Length() < 1e-9f || MathF.Abs(Vector3.Normalize(n).Y) < minNy) { steep++; continue; }
                if (NearLadder(ladders, centre)) { nearLadder++; continue; }
                if (hits.Any(h => h.Y > centre.Y - 3f && h.Y <= centre.Y - 1f)) deep++;
                var drop = new Vector3(0, 0.03f, 0);
                patch[k].Add(new TriFile.Tri(a - drop, b - drop, c - drop, 2));
                patch[k].Add(new TriFile.Tri(a - drop, c - drop, b - drop, 2));
                faces++;
            }
        }
        for (int k = 0; k < members.Count; k++)
            if (patch[k].Count > 0) { TriFile.Write(Path.Combine(collDir, Name(k) + ".tri"), patch[k]); Console.WriteLine($"  {members[k]}: {patch[k].Count / 2} navmesh faces patched -> {Name(k)}"); }
        Console.WriteLine($"{group}: {faces} walkable navmesh faces had no floor of their area under them; patched, {deep} of them over a floor 1-3 m down ({steep} steep faces and {nearLadder} at {ladders.Count} ladders left alone)");
        return 0;
    }
}

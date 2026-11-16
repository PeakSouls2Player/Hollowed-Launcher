using System.Numerics;
using BonfireCollection.Model;
using Lordran.Tools.Build.Maps;

namespace BonfireCollection.Commands;

/// <summary>
/// nav-coll-check ds2-MAP: is the walkable navmesh on top of the collision floor? Per navmesh file (a group member's
/// meshes share the n{k}xxx range), up to 100 face centres are probed straight down/up against all h collision
/// triangles; a centre within 0.5 m of a floor counts as aligned. A member whose navmesh floats or sinks is placed wrong
/// (offset / MSB placement not baked): the player would fall through or enemies walk in the air.
/// </summary>
public static class NavCollCheck
{
    public static int Run(string[] args)
    {
        string dir = Path.Combine(Ds1Collision.ModelDir, args[1]);
        if (args.Length > 3 && args[2] == "--bounds")   // --bounds NAME...: collision models' bounding boxes (do two maps' connecting pieces meet?)
        {
            foreach (string n in args.Skip(3))
            {
                var t = TriFile.Read(Path.Combine(dir, "collision", "h", n + ".tri"));
                var pts = t.SelectMany(x => new[] { x.A, x.B, x.C }).ToList();
                Console.WriteLine($"{n}: {pts.Aggregate(Vector3.Min):0.0} .. {pts.Aggregate(Vector3.Max):0.0}");
            }
            return 0;
        }
        // --placed: only the collision models the built MSB places (what the game actually loads as floor)
        var triFiles = Directory.GetFiles(Path.Combine(dir, "collision", "h"), "*.tri").ToList();
        if (args.Contains("--placed"))
        {
            var placedModels = SoulsFormats.MSB3.Read(Path.Combine(Program.BuildDir, "map", "mapstudio", $"{MapIds.Target(args[1])}.msb.dcx")).Parts.Collisions.Select(c => c.ModelName).ToHashSet(StringComparer.OrdinalIgnoreCase);
            int before = triFiles.Count;
            triFiles = triFiles.Where(f => { string n = Path.GetFileNameWithoutExtension(f); return placedModels.Contains($"h{n[1..3]}{n[4..]}"); }).ToList();
            Console.WriteLine($"--placed: {triFiles.Count} of {before} collision models are placed by the MSB");
            foreach (var f in Directory.GetFiles(Path.Combine(dir, "collision", "h"), "*.tri").Except(triFiles).Take(args.Contains("--list") ? 400 : 0)) Console.WriteLine($"   unplaced {Path.GetFileNameWithoutExtension(f)}");
        }
        // DS2 special volumes (h99/h9k, DS2 hit filters other than 100) are never placed (Ds2Msb.Ds3HitFilter): not floor
        if (args[1].StartsWith("ds2-"))
        {
            var group = Ds2Group.Members(MapIds.Target(args[1]));
            if (group.Count == 0) group.Add(args[1]["ds2-".Length..]);
            var volumes = Ds2Msb.SpecialVolumes(group, Ds2Collision.DefaultData);
            int before = triFiles.Count;
            triFiles = triFiles.Where(f => !volumes.Contains(Path.GetFileNameWithoutExtension(f))).ToList();
            Console.WriteLine($"{before - triFiles.Count} DS2 special volumes left out (not placed)");
        }
        var tris = triFiles.SelectMany(f => TriFile.Read(f).Select(t => new FloorProbe.Tri(t.A, t.B, t.C, Path.GetFileNameWithoutExtension(f)))).ToList();
        var probe = new FloorProbe(tris);
        if (args.Contains("--spawns"))   // DS2 NPC/enemy spawn points (Rules, GeneratorLocation + offset): standing on a floor?
        {
            foreach (string file in new[] { "ds2-npcs.tsv", "ds2-enemies.tsv" })
                foreach (var g in File.ReadLines(Path.Combine(AppContext.BaseDirectory, "Rules", file)).Where(l => l.Length > 0 && !l.StartsWith('#')).Select(l => l.Split('\t')).GroupBy(c => c[0]))
                {
                    int okS = 0, n = 0;
                    var d = Ds2Group.Delta(g.Key, Ds2Collision.DefaultData);
                    foreach (var c in g)
                    {
                        var p = new Vector3(float.Parse(c[3]), float.Parse(c[4]), float.Parse(c[5])) + d;
                        n++;
                        var hits = probe.Down(p.X, p.Z).ToList();
                        if (hits.Any(h => MathF.Abs(h.Y - p.Y) < 1f)) okS++;
                        else if (args.Contains("--verbose")) Console.WriteLine($"  off floor: {c[1]} {c[2]} at {p:0.0}: nearest floor {(hits.Count == 0 ? "none" : $"{hits.Select(h => h.Y - p.Y).OrderBy(MathF.Abs).First():+0.0;-0.0} m")}");
                    }
                    Console.WriteLine($"{file} {g.Key}: {okS}/{n} spawns within 1 m of a floor");
                }
            return 0;
        }
        var byMember = new SortedDictionary<int, (int Ok, int Total)>();
        var holes = new Dictionary<(int, int, int), (int N, Vector3 At)>();
        var steepHoles = new Dictionary<int, int>();   // per member: hole faces steeper than a floor (0.3 <= |ny| < 0.7: slopes DS2 walks, ds2-floor-patch leaves)
        float faceNy = 1;
        List<(string Name, string ModelName, Vector3 Position)>? objs = null;
        // --member K --shift X Y Z: test member K's navmesh moved by a shift (find a wrong offset)
        int only = -1; var shift = Vector3.Zero; int ladderFaces = 0;
        for (int i = 2; i < args.Length; i++)
        {
            if (args[i] == "--member") only = int.Parse(args[++i]);
            else if (args[i] == "--shift") shift = new Vector3(float.Parse(args[++i]), float.Parse(args[++i]), float.Parse(args[++i]));
        }
        foreach (string nav in Directory.GetFiles(Path.Combine(dir, "navmesh"), "n*.nav"))
        {
            int member = int.Parse(Path.GetFileNameWithoutExtension(nav)[1..]) / 1000;
            if (only >= 0 && member != only) continue;
            using var r = new BinaryReader(File.OpenRead(nav));
            r.ReadBytes(8);
            var v = new Vector3[r.ReadInt32()];
            for (int i = 0; i < v.Length; i++) v[i] = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
            int faces = r.ReadInt32();
            int step = args.Contains("--holes") ? 1 : Math.Max(1, faces / 100);
            var (ok, total) = byMember.GetValueOrDefault(member);
            for (int f = 0; f < faces; f++)
            {
                int a = r.ReadInt32(), b = r.ReadInt32(), c = r.ReadInt32();
                r.ReadBytes(16);
                if (f % step != 0) continue;
                var centre = (v[a] + v[b] + v[c]) / 3 + shift;
                // --holes: vertical ladder faces (|normal y| < 0.3: DS2 links a ladder's foot and top with them) are climbed, not stood on
                if (args.Contains("--holes"))
                {
                    var nrm = Vector3.Cross(v[b] - v[a], v[c] - v[a]);
                    faceNy = nrm.Length() < 1e-9f ? 0 : MathF.Abs(Vector3.Normalize(nrm).Y);
                    if (faceNy < 0.3f) { ladderFaces++; continue; }
                }
                total++;
                var hits = probe.Down(centre.X, centre.Z).ToList();
                if (hits.Any(h => MathF.Abs(h.Y - centre.Y) < 0.5f)) ok++;
                // --holes: walkable surface with nothing solid within 3 m below = the player falls through here
                else if (args.Contains("--holes") && !hits.Any(h => h.Y <= centre.Y + 0.5f && h.Y > centre.Y - 3f))
                {
                    var key = (member, (int)MathF.Floor(centre.X / 8), (int)MathF.Floor(centre.Z / 8));
                    holes[key] = (holes.GetValueOrDefault(key).N + 1, centre);
                    if (faceNy < 0.7f) steepHoles[member] = steepHoles.GetValueOrDefault(member) + 1;
                }
            }
            byMember[member] = (ok, total);
        }
        foreach (var (k, (ok, total)) in byMember)
            Console.WriteLine($"member {k}: {ok}/{total} navmesh samples on a collision floor ({100.0 * ok / Math.Max(1, total):0.0}%)");
        if (args.Contains("--holes")) Console.WriteLine($"{ladderFaces} vertical (ladder) navmesh faces skipped; holes:");
        foreach (var g in holes.GroupBy(h => h.Key.Item1))
        {
            Console.WriteLine($"member {g.Key}: {g.Sum(h => h.Value.N)} navmesh faces over a hole ({steepHoles.GetValueOrDefault(g.Key)} of them slopes 0.3 <= |ny| < 0.7), {g.Count()} 8 m cells; largest:");
            foreach (var h in g.OrderByDescending(h => h.Value.N).Take(12))
            {
                string why = "";
                if (args.Contains("--explain"))
                {
                    // what is there: the nearest floor in a wider column, and objects standing within 4 m
                    var p = h.Value.At;
                    var near = new[] { (0f, 0f), (1f, 0f), (-1f, 0f), (0f, 1f), (0f, -1f), (2f, 0f), (-2f, 0f), (0f, 2f), (0f, -2f) }.SelectMany(o => probe.Down(p.X + o.Item1, p.Z + o.Item2)).Where(x => x.Y < p.Y + 2 && x.Y > p.Y - 15).OrderBy(x => MathF.Abs(x.Y - p.Y)).FirstOrDefault();
                    objs ??= SoulsFormats.MSB3.Read(Path.Combine(Program.BuildDir, "map", "mapstudio", $"{MapIds.Target(args[1])}.msb.dcx")).Parts.Objects.Select(o => (o.Name, o.ModelName, o.Position)).ToList();
                    var o2 = objs.Where(o => new Vector2(o.Position.X - p.X, o.Position.Z - p.Z).Length() < 4 && MathF.Abs(o.Position.Y - p.Y) < 4).Select(o => $"{o.ModelName}").Distinct();
                    why = $" | floor within 2 m sideways: {(near.Part == null ? "none" : $"{near.Y - p.Y:+0.0;-0.0} m ({near.Part})")} | objects: {string.Join(",", o2)}";
                }
                Console.WriteLine($"   {h.Value.N,4} faces near {h.Value.At:0}{why}");
            }
        }
        return 0;
    }
}

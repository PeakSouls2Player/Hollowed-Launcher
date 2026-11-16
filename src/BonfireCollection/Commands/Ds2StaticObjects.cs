using System.Numerics;
using BonfireCollection.Model;
using Lordran.Tools.Formats.Havok;
using SoulsFormats;

namespace BonfireCollection.Commands;

/// <summary>
/// DS2 objects with no DS3 role of their own (props, pillars, gates, statues, chests, corpses, barrels: 1,800-odd
/// placements in the Majula group) were skipped, leaving rooms and Heide's halls with holes (Michael 2026-10-28).
/// They become static scenery until their behaviour is ported (map logic): each DS2 object model a static map piece
/// m7NNNNN (one number per model across the slot, 700000 + index), drawn under the object's own DS2 draw groups, and
/// its collision (the binder's hkx meshes) baked per placement into one collision model per member, h(70+k)_9000.
/// Left out: bonfires, ladders and doors (their own conversions), binders with no FLVER meshes (invisible helpers).
/// ds2-static-objects MAP writes the collision triangles (before ds3-collision); ds2-map-pieces and ds2-msb use
/// Models/Flver for the pieces and parts.
/// </summary>
public static class Ds2StaticObjects
{
    static Dictionary<string, string>? models;

    /// <summary>DS2 object model -> DS3 static map piece number (6 digits) for every object placed in the members.</summary>
    public static Dictionary<string, string> Models(List<string> members, string data)
    {
        if (models != null) return models;
        string rules = Path.Combine(AppContext.BaseDirectory, "Rules", "ds2-objects.tsv");
        var own = File.Exists(rules) ? File.ReadLines(rules).Where(l => l.Length > 0 && !l.StartsWith('#')).Select(l => l.Split('\t')[1]).ToHashSet(StringComparer.OrdinalIgnoreCase) : new();
        own.Add("o00_0100");
        // moving objects and the ones event presets name are real DS3 objects with their own physics (ds2-anim-objects):
        // baking their collision here too left an invisible copy of every gate/bridge/rotunda in its closed pose (audit 2026-10-28)
        string anim = Path.Combine(AppContext.BaseDirectory, "Rules", "ds2-anim-objects.tsv");
        if (File.Exists(anim)) foreach (var l in File.ReadLines(anim).Where(l => l.Length > 0 && !l.StartsWith('#'))) own.Add(l.Split('\t')[1]);
        var placed = members.SelectMany(m => MSB2.Read(Path.Combine(data, "map", m, m + ".msb")).Parts.Objects.Select(o => o.ModelName)).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase);
        // numbers are PERSISTED (Rules\ds2-static-models.tsv) and never reassigned. They used to be recomputed from the object
        // list; when ds2-anim-objects later claimed some objects every number after them shifted, and ds2-msb placed piece N
        // with another object's mesh (Majula's dead tree o00_9070 stood in the Far Fire, 2026-10-29)
        string store = Path.Combine(AppContext.BaseDirectory, "Rules", "ds2-static-models.tsv");
        var kept = File.Exists(store)
            ? File.ReadLines(store).Where(l => l.Length > 0 && !l.StartsWith('#')).Select(l => l.Split('\t')).ToDictionary(c => c[0], c => c[1], StringComparer.OrdinalIgnoreCase)
            : new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        int next = kept.Count == 0 ? 700000 : kept.Values.Select(int.Parse).Max() + 1;
        models = new(StringComparer.OrdinalIgnoreCase);
        foreach (string o in placed)
        {
            if (own.Contains(o) || !File.Exists(Path.Combine(data, "model", "obj", o + ".bnd"))) continue;
            byte[]? fl = Flver(o, data);
            if (fl == null) continue;
            var f = FLVER2.Read(fl);
            if (f.Meshes.Sum(m => m.Vertices.Count) == 0 || !float.IsFinite(f.Header.BoundingBoxMin.X)) continue;
            if (!kept.TryGetValue(o, out var n)) kept[o] = n = (next++).ToString("000000");
            models[o] = n;
        }
        var lines = new List<string> { "# DS2 object model -> DS3 static map piece number (Ds2StaticObjects). Persisted: a number is never reassigned.", "# ds2Model\tnumber" };
        lines.AddRange(kept.OrderBy(k => k.Value).Select(k => $"{k.Key}\t{k.Value}"));
        File.WriteAllLines(store, lines);
        string srcStore = @"C:\Modding\BonfireCollection\src\BonfireCollection\Rules\ds2-static-models.tsv";
        if (Directory.Exists(Path.GetDirectoryName(srcStore))) File.WriteAllLines(srcStore, lines);
        return models;
    }

    /// <summary>The object binder's FLVER (first .flv; DS2 binders hold a second, lower-detail one).</summary>
    public static byte[]? Flver(string objModel, string data)
    {
        var bnd = BND4.Read(Path.Combine(data, "model", "obj", objModel + ".bnd"));
        var f = bnd.Files.Where(x => x.Name.Contains(".flv", StringComparison.OrdinalIgnoreCase)).OrderBy(x => x.Name.Length).FirstOrDefault();
        return f == null ? null : DCX.Is(f.Bytes) ? DCX.Decompress(f.Bytes).ToArray() : f.Bytes;
    }

    /// <summary>Collision triangles of an object model in its own frame (every hkx in the binder with a mesh shape).</summary>
    static List<TriFile.Tri> Tris(string objModel, string data)
    {
        var all = new List<TriFile.Tri>();
        foreach (var f in BND4.Read(Path.Combine(data, "model", "obj", objModel + ".bnd")).Files.Where(x => x.Name.Contains(".hkx", StringComparison.OrdinalIgnoreCase)))
        {
            try
            {
                byte[] bytes = DCX.Is(f.Bytes) ? DCX.Decompress(f.Bytes).ToArray() : f.Bytes;
                all.AddRange(Ds2Collision.Triangles(new HkPackfile(bytes).ReadRoot(), out _));
            }
            catch (Exception) { }   // animation / ragdoll hkx: no collision mesh
        }
        return all;
    }

    /// <summary>Collision model of member k's static objects (h70_9000 for the primary).</summary>
    public static string CollisionName(int k) => $"h{70 + k}_9000";

    public static int Run(string[] args)
    {
        string map = args[1], data = Ds2Collision.DefaultData;
        string target = MapIds.Target("ds2-" + map);
        var members = Ds2Group.Members(target);
        if (members.Count == 0) members.Add(map);
        var objs = Models(members, data);
        string dir = Path.Combine(Ds1Collision.ModelDir, "ds2-" + members[0], "collision", "h");
        Directory.CreateDirectory(dir);
        var cache = new Dictionary<string, List<TriFile.Tri>>(StringComparer.OrdinalIgnoreCase);
        int withColl = 0;
        for (int k = 0; k < members.Count; k++)
        {
            var tris = new List<TriFile.Tri>();
            foreach (var o in MSB2.Read(Path.Combine(data, "map", members[k], members[k] + ".msb")).Parts.Objects.Where(o => objs.ContainsKey(o.ModelName)))
            {
                if (!cache.TryGetValue(o.ModelName, out var local)) { cache[o.ModelName] = local = Tris(o.ModelName, data); if (local.Count > 0) withColl++; }
                if (local.Count == 0) continue;
                var m = Ds2Collision.Placement(o.Position + Ds2Group.PartDelta(members[k], data), o.Rotation, o.Scale);
                tris.AddRange(local.Select(t => new TriFile.Tri(Vector3.Transform(t.A, m), Vector3.Transform(t.B, m), Vector3.Transform(t.C, m), t.Material)));
            }
            string path = Path.Combine(dir, CollisionName(k) + ".tri");
            if (tris.Count > 0) TriFile.Write(path, tris); else if (File.Exists(path)) File.Delete(path);
            Console.WriteLine($"  {members[k]}: {tris.Count:N0} static-object collision triangles -> {CollisionName(k)}");
        }
        Console.WriteLine($"{target}: {objs.Count} DS2 object models as static scenery ({withColl} with collision)");
        return 0;
    }
}

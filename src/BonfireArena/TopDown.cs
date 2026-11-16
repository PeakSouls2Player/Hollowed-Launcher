using System.Numerics;
using SoulsFormats;

namespace BonfireArena;

/// <summary>
/// topdown MAPDIR MSB OUT.png [--box cx cz half] [--ceiling y] [--px metres]: a plan view of a DS3 map's pieces (highest
/// surface below the ceiling, hill-shaded, height-coloured) with markers: players green, enemies red, bonfires orange,
/// invasion/duel points blue, arena spawns from --mark x,z,... white. Used to pick arena spots and bounds, and as previews.
/// </summary>
public static class TopDown
{
    public static int Run(string[] args)
    {
        string mapDir = args[1], msbPath = args[2], outPath = args[3];
        float? cx = null, cz = null, half = null, ceiling = null; float px = 1f; bool nodes = true;
        var marks = new List<Vector2>(); var rects = new List<(Vector2 Lo, Vector2 Hi)>(); string? arena = null;
        for (int i = 4; i < args.Length; i++)
            switch (args[i])
            {
                case "--box": cx = F(args[++i]); cz = F(args[++i]); half = F(args[++i]); break;
                case "--ceiling": ceiling = F(args[++i]); break;
                case "--px": px = F(args[++i]); break;
                case "--no-nodes": nodes = false; break;
                case "--arena": arena = args[++i]; break;
                case "--mark": var v = args[++i].Split(',').Select(F).ToArray(); for (int k = 0; k + 1 < v.Length; k += 2) marks.Add(new(v[k], v[k + 1])); break;
            }
        if (arena != null)
        {
            var a = ArenaBuild.Load().First(x => x.Id == arena);
            float pad = 12;
            cx = (a.Min.X + a.Max.X) / 2; cz = (a.Min.Z + a.Max.Z) / 2; half = MathF.Max(a.Max.X - a.Min.X, a.Max.Z - a.Min.Z) / 2 + pad;
            ceiling ??= MathF.Max(a.A.Y, a.B.Y) + 6;
            marks.Add(new(a.A.X, a.A.Z)); marks.Add(new(a.B.X, a.B.Z)); rects.Add((new(a.Min.X, a.Min.Z), new(a.Max.X, a.Max.Z)));
        }
        var msb = MSB3.Read(msbPath);
        string mapId = Path.GetFileName(msbPath)[..12];
        var tris = new List<(Vector3, Vector3, Vector3)>();
        foreach (var part in msb.Parts.MapPieces)
        {
            if (cx != null && Vector2.Distance(new(part.Position.X, part.Position.Z), new(cx.Value, cz!.Value)) > half!.Value * 3 + 300) continue;
            var file = Path.Combine(mapDir, $"{mapId}_{part.ModelName[1..]}.mapbnd.dcx");
            if (!File.Exists(file)) continue;
            var world = PartWorld(part.Position, part.Rotation, part.Scale);
            foreach (var flver in Flvers(file))
            {
                // DS3 map piece vertices sit in their node's space (as weapons do): bake the node chain, then the part.
                var nodeWorld = flver.Nodes.Select(n => { var m = n.ComputeLocalTransform(); for (int q = n.ParentIndex, g = 0; q >= 0 && g < 64; q = flver.Nodes[q].ParentIndex, g++) m *= flver.Nodes[q].ComputeLocalTransform(); return m; }).ToArray();
                foreach (var mesh in flver.Meshes)
                {
                    var fs = mesh.FaceSets.FirstOrDefault(f => f.Flags == FLVER2.FaceSet.FSFlags.None) ?? mesh.FaceSets.FirstOrDefault(); if (fs == null) continue;
                    var idx = fs.Triangulate(true);
                    Vector3 P(FLVER.Vertex v)
                    {
                        int node = mesh.BoneIndices.Count > 0 ? mesh.BoneIndices[Math.Clamp(v.BoneIndices[0], 0, mesh.BoneIndices.Count - 1)] : mesh.NodeIndex;
                        var m = nodes && node >= 0 && node < nodeWorld.Length ? nodeWorld[node] : Matrix4x4.Identity;
                        return Vector3.Transform(Vector3.Transform(v.Position, m), world);
                    }
                    for (int t = 0; t + 2 < idx.Count; t += 3)
                        tris.Add((P(mesh.Vertices[idx[t]]), P(mesh.Vertices[idx[t + 1]]), P(mesh.Vertices[idx[t + 2]])));
                }
            }
        }
        if (tris.Count == 0) { Console.Error.WriteLine("no geometry"); return 1; }
        float x0, x1, z0, z1;
        if (cx != null) { x0 = cx.Value - half!.Value; x1 = cx.Value + half.Value; z0 = cz!.Value - half.Value; z1 = cz.Value + half.Value; }
        else
        {
            var xs = tris.SelectMany(t => new[] { t.Item1.X, t.Item2.X, t.Item3.X }).Order().ToArray();
            var zs = tris.SelectMany(t => new[] { t.Item1.Z, t.Item2.Z, t.Item3.Z }).Order().ToArray();
            x0 = xs[xs.Length / 200]; x1 = xs[xs.Length - 1 - xs.Length / 200]; z0 = zs[zs.Length / 200]; z1 = zs[zs.Length - 1 - zs.Length / 200];
        }
        int w = Math.Clamp((int)((x1 - x0) / px), 16, 4096), h = Math.Clamp((int)((z1 - z0) / px), 16, 4096);
        float sx = w / (x1 - x0), sz = h / (z1 - z0);
        var hgt = new float[w * h]; Array.Fill(hgt, float.NegativeInfinity);
        foreach (var (a, b, c) in tris)
        {
            if (ceiling != null && Math.Min(a.Y, Math.Min(b.Y, c.Y)) > ceiling) continue;
            // image x = world X, image row = -world Z (north up)
            Vector2 A = new((a.X - x0) * sx, (z1 - a.Z) * sz), B = new((b.X - x0) * sx, (z1 - b.Z) * sz), C = new((c.X - x0) * sx, (z1 - c.Z) * sz);
            int minX = (int)MathF.Max(0, MathF.Floor(MathF.Min(A.X, MathF.Min(B.X, C.X)))), maxX = (int)MathF.Min(w - 1, MathF.Ceiling(MathF.Max(A.X, MathF.Max(B.X, C.X))));
            int minY = (int)MathF.Max(0, MathF.Floor(MathF.Min(A.Y, MathF.Min(B.Y, C.Y)))), maxY = (int)MathF.Min(h - 1, MathF.Ceiling(MathF.Max(A.Y, MathF.Max(B.Y, C.Y))));
            float area = (B.X - A.X) * (C.Y - A.Y) - (C.X - A.X) * (B.Y - A.Y);
            if (MathF.Abs(area) < 1e-6f) continue;
            for (int y = minY; y <= maxY; y++)
                for (int x = minX; x <= maxX; x++)
                {
                    float qx = x + 0.5f, qy = y + 0.5f;
                    float w0 = ((B.X - qx) * (C.Y - qy) - (C.X - qx) * (B.Y - qy)) / area;
                    float w1 = ((C.X - qx) * (A.Y - qy) - (A.X - qx) * (C.Y - qy)) / area;
                    float w2 = 1 - w0 - w1;
                    if (w0 < -0.01f || w1 < -0.01f || w2 < -0.01f) continue;
                    float yv = w0 * a.Y + w1 * b.Y + w2 * c.Y;
                    if (ceiling != null && yv > ceiling) continue;
                    ref float cell = ref hgt[y * w + x];
                    if (yv > cell) cell = yv;
                }
        }
        var valid = hgt.Where(v => !float.IsNegativeInfinity(v)).Order().ToArray();
        float lo = valid[valid.Length / 50], hi = valid[valid.Length - 1 - valid.Length / 50];
        var rgb = new byte[w * h * 3];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                float v = hgt[y * w + x]; int o = (y * w + x) * 3;
                if (float.IsNegativeInfinity(v)) { rgb[o] = 18; rgb[o + 1] = 18; rgb[o + 2] = 24; continue; }
                float l = x > 0 && !float.IsNegativeInfinity(hgt[y * w + x - 1]) ? hgt[y * w + x - 1] : v;
                float u = y > 0 && !float.IsNegativeInfinity(hgt[(y - 1) * w + x]) ? hgt[(y - 1) * w + x] : v;
                float shade = Math.Clamp(0.75f + ((v - l) + (v - u)) / px * 0.25f, 0.35f, 1.15f);
                float t = Math.Clamp((v - lo) / MathF.Max(1, hi - lo), 0, 1);
                rgb[o] = B(40 + 200 * t, shade); rgb[o + 1] = B(70 + 150 * (1 - MathF.Abs(t - 0.5f) * 2), shade); rgb[o + 2] = B(200 - 170 * t, shade);
            }
        void Dot(float wx, float wz, byte r, byte g, byte b, int rad)
        {
            int ix = (int)((wx - x0) * sx), iy = (int)((z1 - wz) * sz);
            for (int dy = -rad; dy <= rad; dy++) for (int dx = -rad; dx <= rad; dx++)
                {
                    int X = ix + dx, Y = iy + dy; if (X < 0 || Y < 0 || X >= w || Y >= h || dx * dx + dy * dy > rad * rad) continue;
                    bool ring = dx * dx + dy * dy > (rad - 1) * (rad - 1);
                    int o = (Y * w + X) * 3; rgb[o] = ring ? (byte)0 : r; rgb[o + 1] = ring ? (byte)0 : g; rgb[o + 2] = ring ? (byte)0 : b;
                }
        }
        int rr = Math.Max(3, (int)(0.6f / px));
        foreach (var e in msb.Parts.Enemies) Dot(e.Position.X, e.Position.Z, 230, 40, 40, rr);
        foreach (var p in msb.Parts.Players) Dot(p.Position.X, p.Position.Z, 40, 230, 60, rr + 1);
        foreach (var o in msb.Parts.Objects.Where(o => o.ModelName == "o000400")) Dot(o.Position.X, o.Position.Z, 255, 150, 0, rr + 2);
        foreach (var r in msb.Regions.InvasionPoints) Dot(r.Position.X, r.Position.Z, 60, 140, 255, rr);
        foreach (var m in marks)
        {
            int ix = Math.Clamp((int)((m.X - x0) * sx), 0, w - 1), iy = Math.Clamp((int)((z1 - m.Y) * sz), 0, h - 1);
            Console.WriteLine($"mark {m.X:F1},{m.Y:F1}: floor y {hgt[iy * w + ix]:F2}");
            Dot(m.X, m.Y, 255, 255, 255, rr + 2);
        }
        foreach (var (lo2, hi2) in rects)
        {
            int ax = (int)((lo2.X - x0) * sx), bx = (int)((hi2.X - x0) * sx), ay = (int)((z1 - hi2.Y) * sz), by = (int)((z1 - lo2.Y) * sz);
            for (int x = ax; x <= bx; x++) foreach (int y in new[] { ay, ay + 1, by, by - 1 }) Px(x, y);
            for (int y = ay; y <= by; y++) foreach (int x in new[] { ax, ax + 1, bx, bx - 1 }) Px(x, y);
            void Px(int x, int y) { if (x < 0 || y < 0 || x >= w || y >= h) return; int o = (y * w + x) * 3; rgb[o] = 255; rgb[o + 1] = 255; rgb[o + 2] = 255; }
        }
        Png.Write(outPath, w, h, rgb);
        Console.WriteLine($"{Path.GetFileName(outPath)}: {w}x{h} px, X {x0:F0}..{x1:F0}, Z {z0:F0}..{z1:F0} (north up, {px} m/px), height {lo:F0}..{hi:F0}, {tris.Count} triangles");
        return 0;
    }

    public static Matrix4x4 PartWorld(Vector3 pos, Vector3 rotDeg, Vector3 scale)
    {
        const float d = MathF.PI / 180;
        return Matrix4x4.CreateScale(scale) * Matrix4x4.CreateRotationZ(rotDeg.Z * d) * Matrix4x4.CreateRotationX(rotDeg.X * d) * Matrix4x4.CreateRotationY(rotDeg.Y * d) * Matrix4x4.CreateTranslation(pos);
    }

    static IEnumerable<FLVER2> Flvers(string mapbnd)
    {
        var bnd = BND4.Read(mapbnd);
        foreach (var f in bnd.Files.Where(f => f.Name.EndsWith(".flver", StringComparison.OrdinalIgnoreCase)))
        {
            FLVER2? fl = null;
            try { fl = FLVER2.Read(f.Bytes); } catch { }
            if (fl != null) yield return fl;
        }
    }

    static float F(string s) => float.Parse(s, System.Globalization.CultureInfo.InvariantCulture);
    static byte B(float v, float shade) => (byte)Math.Clamp(v * shade, 0, 255);
}

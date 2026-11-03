using System.Numerics;
using SoulsFormats;

/// <summary>Where a model's surface lies under a point: its triangles (first LOD), cast straight down in model space.</summary>
static class Ray
{
    static readonly Dictionary<string, List<(Vector3 A, Vector3 B, Vector3 C)>?> Cache = new(StringComparer.OrdinalIgnoreCase);

    static List<(Vector3, Vector3, Vector3)>? Triangles(string file)
    {
        if (Cache.TryGetValue(file, out var t)) return t;
        t = null;
        try
        {
            byte[]? bytes = null;
            if (file.EndsWith(".flver.dcx", StringComparison.OrdinalIgnoreCase)) bytes = DCX.Decompress(file).ToArray();
            else if (file.EndsWith(".flver", StringComparison.OrdinalIgnoreCase)) bytes = File.ReadAllBytes(file);
            else
            {
                IBinder bnd = BND4.Is(file) ? BND4.Read(file) : BND3.Read(file);
                bytes = bnd.Files.FirstOrDefault(x => x.Name.EndsWith(".flver", StringComparison.OrdinalIgnoreCase) || x.Name.EndsWith(".flv", StringComparison.OrdinalIgnoreCase))?.Bytes;
            }
            if (bytes != null)
            {
                var flver = FLVER2.Read(bytes);
                t = [];
                foreach (var mesh in flver.Meshes)
                {
                    var fs = mesh.FaceSets.FirstOrDefault(f => (f.Flags & ~FLVER2.FaceSet.FSFlags.MotionBlur) == 0) ?? mesh.FaceSets.FirstOrDefault();
                    if (fs == null) continue;
                    var idx = fs.Triangulate(allowPrimitiveRestarts: mesh.Vertices.Count < ushort.MaxValue);
                    for (int i = 0; i + 2 < idx.Count; i += 3)
                        t.Add((mesh.Vertices[idx[i]].Position, mesh.Vertices[idx[i + 1]].Position, mesh.Vertices[idx[i + 2]].Position));
                }
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or EndOfStreamException or ArgumentException or IndexOutOfRangeException or NotSupportedException) { t = null; }
        return Cache[file] = t;
    }

    /// <summary>The highest surface height at the point's X/Z that is no higher than its Y + <paramref name="above"/>; null when none.</summary>
    public static float? SurfaceBelow(string file, Vector3 p, float above = 0.05f)
    {
        if (Triangles(file) is not { } tris) return null;
        float? best = null;
        foreach (var (a, b, c) in tris)
        {
            // Barycentric test in X/Z, then the triangle's height there.
            float d = (b.Z - c.Z) * (a.X - c.X) + (c.X - b.X) * (a.Z - c.Z);
            if (MathF.Abs(d) < 1e-9f) continue;
            float u = ((b.Z - c.Z) * (p.X - c.X) + (c.X - b.X) * (p.Z - c.Z)) / d;
            float v = ((c.Z - a.Z) * (p.X - c.X) + (a.X - c.X) * (p.Z - c.Z)) / d;
            if (u < 0 || v < 0 || u + v > 1) continue;
            float y = u * a.Y + v * b.Y + (1 - u - v) * c.Y;
            if (y <= p.Y + above && (best == null || y > best)) best = y;
        }
        return best;
    }
}

static class RayProbe
{
    public static void Run(string file, float x, float z)
    {
        foreach (float y in new[] { 0.3f, 0.6f, 0.9f, 1.2f, 1.5f, 2f, 3f })
            Console.WriteLine($"below {y}: {Ray.SurfaceBelow(file, new System.Numerics.Vector3(x, y, z), 0)}");
    }
}

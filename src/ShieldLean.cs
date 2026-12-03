using System.Numerics;
using SoulsFormats;

namespace GearPort;

/// <summary>
/// The plate frame of a shield model (2026-12-03, install-prep15c: the Giant Door Shield lay ~45 degrees across the back in
/// DS2 at idle and in guard). Area-weighted principal axes of the model's triangles: Long (largest spread), Width, and Normal
/// (smallest: the plate's face direction). DS2 models shields with the long end along -Y and the face toward -Z, and its
/// vanilla greatshields stand straight in that frame (long axis within a few degrees of Y in the side view); the DS3 ports,
/// after <see cref="Ds2WeaponModel"/>'s quarter turn, kept the DS3 model's own lean against its grip.
/// </summary>
public static class ShieldLean
{
    public readonly record struct Frame(Vector3 Long, Vector3 Width, Vector3 Normal, float Spread0, float Spread1, float Spread2)
    {
        /// <summary>Side lean in degrees: the long axis (pointed to -Y) in the Z/Y plane; + = its -Y end toward +Z.</summary>
        public float SideLean => Deg(MathF.Atan2(Down.Z, -Down.Y));
        /// <summary>Front tilt in degrees: the long axis (pointed to -Y) in the X/Y plane; + = its -Y end toward +X.</summary>
        public float FrontTilt => Deg(MathF.Atan2(Down.X, -Down.Y));
        Vector3 Down => Long.Y <= 0 ? Long : -Long;
        static float Deg(float r) => r * 180f / MathF.PI;
    }

    /// <summary>The plate frame of triangles (positions, index triples).</summary>
    public static Frame Of(IEnumerable<(IReadOnlyList<Vector3> Pos, IReadOnlyList<int> Tri)> meshes)
    {
        double area = 0, cx = 0, cy = 0, cz = 0;
        var tris = new List<(Vector3 A, Vector3 B, Vector3 C, double W)>();
        foreach (var (pos, tri) in meshes)
            for (int t = 0; t + 2 < tri.Count; t += 3)
            {
                Vector3 a = pos[tri[t]], b = pos[tri[t + 1]], cc = pos[tri[t + 2]];
                double w = Vector3.Cross(b - a, cc - a).Length() / 2;
                if (w <= 0) continue;
                tris.Add((a, b, cc, w)); area += w;
                var m = (a + b + cc) / 3; cx += m.X * w; cy += m.Y * w; cz += m.Z * w;
            }
        if (area <= 0) return new Frame(Vector3.UnitY, Vector3.UnitX, Vector3.UnitZ, 0, 0, 0);
        var mean = new Vector3((float)(cx / area), (float)(cy / area), (float)(cz / area));
        // covariance of a uniform density on each triangle: (sum of outer products of the vertices + the outer product of their sum) / 12
        var C = new double[3, 3];
        foreach (var (a, b, cc, w) in tris)
        {
            Vector3 p = a - mean, q = b - mean, r = cc - mean, s = p + q + r;
            float[][] v = [[p.X, p.Y, p.Z], [q.X, q.Y, q.Z], [r.X, r.Y, r.Z], [s.X, s.Y, s.Z]];
            for (int i = 0; i < 3; i++) for (int j = 0; j < 3; j++)
                    C[i, j] += w * (v[0][i] * v[0][j] + v[1][i] * v[1][j] + v[2][i] * v[2][j] + v[3][i] * v[3][j]) / 12.0;
        }
        for (int i = 0; i < 3; i++) for (int j = 0; j < 3; j++) C[i, j] /= area;
        var (vals, vecs) = Jacobi(C);
        var order = new[] { 0, 1, 2 }.OrderByDescending(i => vals[i]).ToArray();
        Vector3 Col(int k) => Vector3.Normalize(new Vector3((float)vecs[0, k], (float)vecs[1, k], (float)vecs[2, k]));
        var normal = Col(order[2]);
        if (normal.Z > 0) normal = -normal;   // face toward -Z, as DS2 shields
        return new Frame(Col(order[0]), Col(order[1]), normal, (float)Math.Sqrt(vals[order[0]]), (float)Math.Sqrt(vals[order[1]]), (float)Math.Sqrt(Math.Max(0, vals[order[2]])));
    }

    /// <summary>The plate frame of a FLVER's meshes (each mesh's first face set).</summary>
    public static Frame Of(FLVER2 fl) => Of(fl.Meshes.Where(m => m.FaceSets.Count > 0).Select(m =>
        ((IReadOnlyList<Vector3>)m.Vertices.Select(v => v.Position).ToList(), (IReadOnlyList<int>)m.FaceSets[0].Triangulate(allowPrimitiveRestarts: true, includeDegenerateFaces: false))));

    static (double[] Vals, double[,] Vecs) Jacobi(double[,] a0)
    {
        var a = (double[,])a0.Clone(); var v = new double[3, 3];
        for (int i = 0; i < 3; i++) v[i, i] = 1;
        for (int sweep = 0; sweep < 50; sweep++)
        {
            double off = Math.Abs(a[0, 1]) + Math.Abs(a[0, 2]) + Math.Abs(a[1, 2]);
            if (off < 1e-15) break;
            for (int p = 0; p < 2; p++) for (int q = p + 1; q < 3; q++)
                {
                    if (Math.Abs(a[p, q]) < 1e-18) continue;
                    double theta = (a[q, q] - a[p, p]) / (2 * a[p, q]);
                    double t = Math.Sign(theta == 0 ? 1 : theta) / (Math.Abs(theta) + Math.Sqrt(theta * theta + 1));
                    double c = 1 / Math.Sqrt(t * t + 1), s = t * c;
                    for (int k = 0; k < 3; k++) { double akp = a[k, p], akq = a[k, q]; a[k, p] = c * akp - s * akq; a[k, q] = s * akp + c * akq; }
                    for (int k = 0; k < 3; k++) { double apk = a[p, k], aqk = a[q, k]; a[p, k] = c * apk - s * aqk; a[q, k] = s * apk + c * aqk; }
                    for (int k = 0; k < 3; k++) { double vkp = v[k, p], vkq = v[k, q]; v[k, p] = c * vkp - s * vkq; v[k, q] = s * vkp + c * vkq; }
                }
        }
        return (new[] { a[0, 0], a[1, 1], a[2, 2] }, v);
    }
}

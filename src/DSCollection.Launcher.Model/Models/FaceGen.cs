using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Numerics;
using SoulsFormats;

namespace DSCollection.Launcher.Model.Models;

/// <summary>
/// DS3's FaceGen data: how the creator's sliders shape a face. DS3 builds faces with the FaceGen SDK (docs/research/facegen.md):
/// facegen\facegen.fgbnd.dcx holds the control file si.ctl, and each face part (FG_A_0100 the face, FG_A_15xx/16xx the
/// eyes, FG_A_20xx brows, FG_A_30xx beards) ships a FaceGen morph set (.egm) on a FaceGen mesh (.tri) next to its FLVER.
/// <list type="bullet">
/// <item>si.ctl ("FRCTL001"): after the header (basis versions, 50 symmetric / 30 asymmetric geometry and 50 / 0 texture
/// coefficients), four lists of linear controls, each a unit vector over the coefficients and a label: 61 symmetric shape
/// sliders ("Brow Ridge - high / low" ..), 26 asymmetric, 36 texture, 0. Then per race group the age and gender controls,
/// 50 coefficients and an offset each (age: years, mean 29.7).</item>
/// <item>FaceRangeParam (regulation) rows 1 and 2: the minimum and maximum of every FaceParam byte, as floats. The sliders
/// run -10..10 (some reversed so the menu reads left to right), Age 15..60.</item>
/// <item>The save keeps FaceParam's bytes 47..173 at FACE +0x72 (<see cref="Appearance.Sliders"/>): age, gender, two
/// caricature bytes, the 61 shape sliders, 36 texture sliders, 26 asymmetry sliders.</item>
/// </list>
/// A face is built as the FaceGen SDK sets controls: from the mean face, each shape slider in turn moves the coefficients
/// along its direction until that control reads the slider's value; then the age control. Checked offline against all 20
/// creator origins (each a distinct, natural face).
/// </summary>
public sealed class FaceGenControls
{
    public const int GsCount = 50, GaCount = 30;
    /// <summary>Byte offsets in <see cref="Appearance.Sliders"/> (FaceParam byte 47 onwards).</summary>
    public const int AgeAt = 0, GenderAt = 1, ShapeAt = 4, TextureAt = 65, AsymAt = 101;
    /// <summary>The same controls' indices in FaceRangeParam's rows (its own layout: 9 parts, 4 decal, 5 body scales first).</summary>
    const int RangeAge = 45, RangeShape = 49, RangeTexture = 110;
    public const int TsCount = 50, TextureSliders = 36;

    readonly float[][] _gs, _ga, _ts;
    readonly float[] _age;
    readonly float _ageOffset;
    readonly float[] _min, _max;

    FaceGenControls(float[][] gs, float[][] ga, float[][] ts, float[] age, float ageOffset, float[] min, float[] max)
    {
        _gs = gs; _ga = ga; _ts = ts; _age = age; _ageOffset = ageOffset; _min = min; _max = max;
    }

    public int ShapeSliders => _gs.Length;
    public int AsymSliders => _ga.Length;
    public int TextureControls => _ts.Length;

    /// <summary>Reads si.ctl from DS3's facegen binder and the slider ranges (FaceRangeParam rows 1 and 2, raw); null if unreadable.</summary>
    public static FaceGenControls? Read(string fgbnd, (float[] Min, float[] Max)? ranges)
    {
        if (ranges is not { } r || r.Min.Length < RangeShape + 61) return null;
        try
        {
            var ctl = BND4.Read(fgbnd).Files.FirstOrDefault(f => f.Name.EndsWith("si.ctl", StringComparison.OrdinalIgnoreCase));
            return ctl == null ? null : Parse(ctl.Bytes.ToArray(), r.Min, r.Max);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or EndOfStreamException or NotSupportedException or ArgumentException) { return null; }
    }

    internal static FaceGenControls? Parse(byte[] c, float[] min, float[] max)
    {
        if (c.Length < 36 || !c.AsSpan(0, 8).SequenceEqual("FRCTL001"u8)) return null;
        int p = 8;
        uint U32() { uint v = BinaryPrimitives.ReadUInt32LittleEndian(c.AsSpan(p)); p += 4; return v; }
        float[] Floats(int n) { var f = new float[n]; for (int i = 0; i < n; i++) f[i] = BinaryPrimitives.ReadSingleLittleEndian(c.AsSpan(p + 4 * i)); p += 4 * n; return f; }
        U32(); U32();
        int nGs = (int)U32(), nGa = (int)U32(), nTs = (int)U32(), nTa = (int)U32();
        if (nGs != GsCount || nGa != GaCount || nTs != TsCount) return null;
        float[][] Section(int coefficients)
        {
            int count = (int)U32();
            var list = new float[count][];
            for (int i = 0; i < count; i++)
            {
                list[i] = Floats(coefficients);
                int label = (int)U32();
                p += label;
            }
            return list;
        }
        var gs = Section(nGs);
        var ga = Section(nGa);
        var ts = Section(nTs);
        Section(nTa);
        // Age: 50 coefficients, then the age of the mean face (the first race group, "all").
        var age = Floats(nGs);
        float ageOffset = Floats(1)[0];
        return gs.Length >= 61 ? new FaceGenControls(gs, ga, ts, age, ageOffset, min, max) : null;
    }

    /// <summary>
    /// FaceRangeParam's two rows (1 = minimum, 2 = maximum) from DS3's decrypted regulation file, as floats. Read raw (no
    /// paramdef): u16 row count at +0x0A, 24-byte row headers from +0x40 (id, padding, u64 data offset, u64 name offset).
    /// </summary>
    public static (float[] Min, float[] Max)? ReadRanges(byte[] param)
    {
        if (param.Length < 0x40) return null;
        int count = BinaryPrimitives.ReadUInt16LittleEndian(param.AsSpan(0x0A));
        var rows = new Dictionary<int, long>();
        for (int i = 0; i < count && 0x40 + 24 * i + 24 <= param.Length; i++)
            rows[BinaryPrimitives.ReadInt32LittleEndian(param.AsSpan(0x40 + 24 * i))] = BinaryPrimitives.ReadInt64LittleEndian(param.AsSpan(0x40 + 24 * i + 8));
        if (!rows.TryGetValue(1, out long a) || !rows.TryGetValue(2, out long b)) return null;
        int n = (int)Math.Abs(b - a) / 4;
        if (n < RangeShape + 61 || a < 0 || b < 0 || a + 4L * n > param.Length || b + 4L * n > param.Length) return null;
        float[] Row(long at) { var f = new float[n]; for (int i = 0; i < n; i++) f[i] = BinaryPrimitives.ReadSingleLittleEndian(param.AsSpan((int)at + 4 * i)); return f; }
        return (Row(a), Row(b));
    }

    float Value(int rangeIndex, byte b) => _min[rangeIndex] + (_max[rangeIndex] - _min[rangeIndex]) * b / 255f;

    /// <summary>
    /// The face's FaceGen geometry coefficients (50 symmetric, 30 asymmetric) for the save's slider bytes
    /// (<see cref="Appearance.Sliders"/>, 127 bytes from FaceParam byte 47).
    /// </summary>
    public (float[] Sym, float[] Asym) Solve(byte[] sliders)
    {
        var c = new float[GsCount];
        int shape = Math.Min(_gs.Length, 61);
        for (int i = 0; i < shape && ShapeAt + i < sliders.Length; i++)
            SetControl(c, _gs[i], Value(RangeShape + i, sliders[ShapeAt + i]), 0);
        if (sliders.Length > AgeAt) SetControl(c, _age, Value(RangeAge, sliders[AgeAt]), _ageOffset);
        // Asymmetry: the creator keeps these at the middle (127); FaceRangeParam has no row for them, so -10..10 as the shape sliders.
        var a = new float[GaCount];
        for (int i = 0; i < _ga.Length && AsymAt + i < sliders.Length; i++)
            SetControl(a, _ga[i], -10f + 20f * sliders[AsymAt + i] / 255f, 0);
        return (c, a);
    }

    /// <summary>
    /// The face's 50 FaceGen texture coefficients for the save's slider bytes: each of the 36 texture sliders (bytes 65..100,
    /// FaceParam 112..147) set in turn as a linear control, from the mean face, with FaceRangeParam's texture ranges (floats
    /// 110..145). Sliders the creator does not offer have the range 0..0 (their bytes are 0 in every origin) and read 0.
    /// </summary>
    public float[] SolveTexture(byte[] sliders)
    {
        var c = new float[TsCount];
        for (int i = 0; i < _ts.Length && i < TextureSliders && TextureAt + i < sliders.Length && RangeTexture + i < _min.Length; i++)
            SetControl(c, _ts[i], Value(RangeTexture + i, sliders[TextureAt + i]), 0);
        return c;
    }

    /// <summary>FaceGen's linear control: move the coefficients along the control's direction until it reads <paramref name="value"/>.</summary>
    static void SetControl(float[] c, float[] dir, float value, float offset)
    {
        float dot = 0, len = 0;
        for (int i = 0; i < c.Length && i < dir.Length; i++) { dot += dir[i] * c[i]; len += dir[i] * dir[i]; }
        if (len < 1e-8f) return;
        float k = (value - (dot + offset)) / len;
        for (int i = 0; i < c.Length && i < dir.Length; i++) c[i] += k * dir[i];
    }
}

/// <summary>
/// One face part's FaceGen morphs (its .egm on its .tri) and where each of the part's FLVER vertices sits on that mesh,
/// so the creator's coefficients can reshape the FLVER the launcher draws. The mapping is by nearest point on the FaceGen
/// mesh (the FLVER is the same surface, finer); the part's own .flver2tri says the same in a packed form.
/// </summary>
public sealed class FaceMorph
{
    readonly int _verts, _sym, _asym;
    // Per morph: vertex deltas (x, y, z) already scaled, in Godot's space.
    readonly float[][] _deltas;
    // Per FLVER mesh: per vertex the three FaceGen vertices and their weights.
    readonly int[][] _corner;
    readonly float[][] _weight;
    // The FaceGen mesh itself (points and triangles), whose normals say how far the surface turned at each point.
    readonly Vector3[] _points;
    readonly int[] _faces;
    readonly Vector3[] _pointNormals;

    FaceMorph(int verts, int sym, int asym, float[][] deltas, int[][] corner, float[][] weight, Vector3[] points, int[] faces)
    {
        _verts = verts; _sym = sym; _asym = asym; _deltas = deltas; _corner = corner; _weight = weight;
        _points = points; _faces = faces;
        _pointNormals = PointNormals(points, faces, null);
    }

    /// <summary>Reads the part's morphs from its binder and maps <paramref name="model"/>'s vertices; null when it has none or they don't line up.</summary>
    public static FaceMorph? For(string partsbnd, PartModel model)
    {
        try
        {
            var files = PartModel.ReadBinder(partsbnd).Files;
            var egm = files.FirstOrDefault(f => f.Name.EndsWith(".egm", StringComparison.OrdinalIgnoreCase));
            var tri = files.FirstOrDefault(f => f.Name.EndsWith(".tri", StringComparison.OrdinalIgnoreCase));
            return egm == null || tri == null ? null : Build(egm.Bytes.ToArray(), tri.Bytes.ToArray(), model);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or EndOfStreamException or NotSupportedException or ArgumentException) { return null; }
    }

    internal static FaceMorph? Build(byte[] egm, byte[] tri, PartModel model)
    {
        if (!egm.AsSpan(0, 8).SequenceEqual("FREGM002"u8) || !tri.AsSpan(0, 8).SequenceEqual("FRTRI003"u8)) return null;
        int nv = BinaryPrimitives.ReadInt32LittleEndian(egm.AsSpan(8)), ns = BinaryPrimitives.ReadInt32LittleEndian(egm.AsSpan(12)),
            na = BinaryPrimitives.ReadInt32LittleEndian(egm.AsSpan(16));
        int tv = BinaryPrimitives.ReadInt32LittleEndian(tri.AsSpan(8)), nt = BinaryPrimitives.ReadInt32LittleEndian(tri.AsSpan(12)),
            nq = BinaryPrimitives.ReadInt32LittleEndian(tri.AsSpan(16));
        if (nv != tv || nv <= 0 || 64 + (long)(ns + na) * (4 + nv * 6) > egm.Length || 64 + (long)nv * 12 + nt * 12L + nq * 16L > tri.Length) return null;

        // The FaceGen mesh: points, then triangles and quads (split in two).
        var pts = new Vector3[nv];
        for (int i = 0; i < nv; i++)
            pts[i] = new Vector3(BinaryPrimitives.ReadSingleLittleEndian(tri.AsSpan(64 + 12 * i)), BinaryPrimitives.ReadSingleLittleEndian(tri.AsSpan(68 + 12 * i)),
                BinaryPrimitives.ReadSingleLittleEndian(tri.AsSpan(72 + 12 * i)));
        var faces = new List<(int A, int B, int C)>(nt + 2 * nq);
        int at = 64 + nv * 12;
        int I(int o) => BinaryPrimitives.ReadInt32LittleEndian(tri.AsSpan(o));
        for (int i = 0; i < nt; i++, at += 12) faces.Add((I(at), I(at + 4), I(at + 8)));
        for (int i = 0; i < nq; i++, at += 16) { faces.Add((I(at), I(at + 4), I(at + 8))); faces.Add((I(at), I(at + 8), I(at + 12))); }
        if (faces.Any(f => (uint)f.A >= nv || (uint)f.B >= nv || (uint)f.C >= nv)) return null;

        // The launcher's space mirrors FromSoftware's in X (PartModel); the FaceGen mesh is also turned about Y (X and Z
        // both flipped). Try each and keep the one that fits.
        float Fit(float sx, float sz)
        {
            double sum = 0; int n = 0;
            foreach (var m in model.Meshes)
                for (int v = 0; v < m.VertexCount; v += 7, n++)
                {
                    var p = new Vector3(m.Positions[3 * v] * sx, m.Positions[3 * v + 1], m.Positions[3 * v + 2] * sz);
                    float best = float.MaxValue;
                    foreach (var q in pts) best = Math.Min(best, Vector3.DistanceSquared(p, q));
                    sum += Math.Sqrt(best);
                }
            return n == 0 ? float.MaxValue : (float)(sum / n);
        }
        var (mx, mz, fit) = new[] { (1f, 1f), (-1f, 1f), (1f, -1f), (-1f, -1f) }.Select(s => (s.Item1, s.Item2, Fit(s.Item1, s.Item2))).MinBy(f => f.Item3);
        // Not the same surface (another model space, or not this part's morphs): leave the part as it is.
        if (fit > 0.01f) return null;
        for (int i = 0; i < nv; i++) { pts[i].X *= mx; pts[i].Z *= mz; }

        var deltas = new float[ns + na][];
        at = 64;
        for (int k = 0; k < ns + na; k++)
        {
            float scale = BinaryPrimitives.ReadSingleLittleEndian(egm.AsSpan(at)); at += 4;
            var d = new float[nv * 3];
            for (int i = 0; i < nv * 3; i++) d[i] = BinaryPrimitives.ReadInt16LittleEndian(egm.AsSpan(at + 2 * i)) * scale;
            for (int i = 0; i < nv; i++) { d[3 * i] *= mx; d[3 * i + 2] *= mz; }
            deltas[k] = d;
            at += nv * 6;
        }

        // Faces around each FaceGen point, to search only near the nearest points.
        var around = new List<int>[nv];
        for (int i = 0; i < nv; i++) around[i] = [];
        for (int f = 0; f < faces.Count; f++) { around[faces[f].A].Add(f); around[faces[f].B].Add(f); around[faces[f].C].Add(f); }

        var corner = new int[model.Meshes.Count][];
        var weight = new float[model.Meshes.Count][];
        Span<int> near = stackalloc int[6];
        Span<float> nearD = stackalloc float[6];
        for (int mi = 0; mi < model.Meshes.Count; mi++)
        {
            var m = model.Meshes[mi];
            var cs = corner[mi] = new int[m.VertexCount * 3];
            var ws = weight[mi] = new float[m.VertexCount * 3];
            for (int v = 0; v < m.VertexCount; v++)
            {
                var p = new Vector3(m.Positions[3 * v], m.Positions[3 * v + 1], m.Positions[3 * v + 2]);
                near.Fill(-1);
                nearD.Fill(float.MaxValue);
                for (int i = 0; i < nv; i++)
                {
                    float d = Vector3.DistanceSquared(p, pts[i]);
                    if (d >= nearD[5]) continue;
                    int j = 5;
                    while (j > 0 && nearD[j - 1] > d) { nearD[j] = nearD[j - 1]; near[j] = near[j - 1]; j--; }
                    nearD[j] = d; near[j] = i;
                }
                float bestD = float.MaxValue;
                (int A, int B, int C, float U, float V, float W) best = (near[0], near[0], near[0], 1, 0, 0);
                foreach (int n in near)
                {
                    if (n < 0) continue;
                    foreach (int f in around[n])
                    {
                        var (a, b, c) = faces[f];
                        var (q, u, w2, w3) = Closest(p, pts[a], pts[b], pts[c]);
                        float d = Vector3.DistanceSquared(p, q);
                        if (d < bestD) { bestD = d; best = (a, b, c, u, w2, w3); }
                    }
                }
                cs[3 * v] = best.A; cs[3 * v + 1] = best.B; cs[3 * v + 2] = best.C;
                ws[3 * v] = best.U; ws[3 * v + 1] = best.V; ws[3 * v + 2] = best.W;
            }
        }
        var flat = new int[faces.Count * 3];
        for (int f = 0; f < faces.Count; f++) { flat[3 * f] = faces[f].A; flat[3 * f + 1] = faces[f].B; flat[3 * f + 2] = faces[f].C; }
        return new FaceMorph(nv, ns, na, deltas, corner, weight, pts, flat);
    }

    /// <summary>The closest point to <paramref name="p"/> on triangle abc and its barycentric weights.</summary>
    static (Vector3 Q, float U, float V, float W) Closest(Vector3 p, Vector3 a, Vector3 b, Vector3 c)
    {
        // Ericson, Real-Time Collision Detection 5.1.5.
        var ab = b - a; var ac = c - a; var ap = p - a;
        float d1 = Vector3.Dot(ab, ap), d2 = Vector3.Dot(ac, ap);
        if (d1 <= 0 && d2 <= 0) return (a, 1, 0, 0);
        var bp = p - b;
        float d3 = Vector3.Dot(ab, bp), d4 = Vector3.Dot(ac, bp);
        if (d3 >= 0 && d4 <= d3) return (b, 0, 1, 0);
        float vc = d1 * d4 - d3 * d2;
        if (vc <= 0 && d1 >= 0 && d3 <= 0) { float t = d1 / (d1 - d3); return (a + t * ab, 1 - t, t, 0); }
        var cp = p - c;
        float d5 = Vector3.Dot(ab, cp), d6 = Vector3.Dot(ac, cp);
        if (d6 >= 0 && d5 <= d6) return (c, 0, 0, 1);
        float vb = d5 * d2 - d1 * d6;
        if (vb <= 0 && d2 >= 0 && d6 <= 0) { float t = d2 / (d2 - d6); return (a + t * ac, 1 - t, 0, t); }
        float va = d3 * d6 - d5 * d4;
        if (va <= 0 && d4 - d3 >= 0 && d5 - d6 >= 0) { float t = (d4 - d3) / (d4 - d3 + (d5 - d6)); return (b + t * (c - b), 0, 1 - t, t); }
        float denom = 1f / (va + vb + vc);
        float v = vb * denom, w = vc * denom;
        return (a + ab * v + ac * w, 1 - v - w, v, w);
    }

    /// <summary>
    /// <paramref name="mesh"/> (mesh <paramref name="index"/> of the part, in bind pose) reshaped by the coefficients, its
    /// normals turned with the surface. The mesh itself when nothing moves.
    /// </summary>
    public PartMesh Apply(int index, PartMesh mesh, float[] sym, float[] asym)
    {
        if (index < 0 || index >= _corner.Length || _corner[index].Length != mesh.VertexCount * 3) return mesh;
        // The FaceGen mesh's own offsets first (1226 points for the face), then carried onto the FLVER's vertices.
        var offset = new float[_verts * 3];
        bool any = false;
        void Add(float[] d, float k)
        {
            if (MathF.Abs(k) < 1e-5f) return;
            any = true;
            for (int i = 0; i < offset.Length; i++) offset[i] += k * d[i];
        }
        for (int k = 0; k < _sym && k < sym.Length; k++) Add(_deltas[k], sym[k]);
        for (int k = 0; k < _asym && k < asym.Length; k++) Add(_deltas[_sym + k], asym[k]);
        if (!any) return mesh;
        var cs = _corner[index];
        var ws = _weight[index];
        var pos = (float[])mesh.Positions.Clone();
        for (int v = 0; v < mesh.VertexCount; v++)
            for (int j = 0; j < 3; j++)
            {
                int c = cs[3 * v + j];
                float w = ws[3 * v + j];
                if (w == 0) continue;
                pos[3 * v] += w * offset[3 * c];
                pos[3 * v + 1] += w * offset[3 * c + 1];
                pos[3 * v + 2] += w * offset[3 * c + 2];
            }
        return mesh with { Positions = pos, Normals = TurnNormals(mesh, PointNormals(_points, _faces, offset), cs, ws) };
    }

    /// <summary>
    /// The mesh's normals turned by how much the FaceGen surface turned where each vertex sits (keeps authored normals).
    /// The turn comes from the one FaceGen mesh, not from each FLVER mesh on its own: a vertex split at a UV seam or shared
    /// by the upper and lower face meshes then turns the same on both sides, with no crease of light along the seam.
    /// </summary>
    float[] TurnNormals(PartMesh mesh, Vector3[] after, int[] cs, float[] ws)
    {
        var n = (float[])mesh.Normals.Clone();
        for (int v = 0; v < mesh.VertexCount && 3 * v + 2 < n.Length; v++)
        {
            Vector3 b = default, a = default;
            for (int j = 0; j < 3; j++)
            {
                float w = ws[3 * v + j];
                if (w == 0) continue;
                b += w * _pointNormals[cs[3 * v + j]];
                a += w * after[cs[3 * v + j]];
            }
            if (b.LengthSquared() < 1e-12f || a.LengthSquared() < 1e-12f) continue;
            var q = Rotation(Vector3.Normalize(b), Vector3.Normalize(a));
            var r = Vector3.Transform(new Vector3(n[3 * v], n[3 * v + 1], n[3 * v + 2]), q);
            n[3 * v] = r.X; n[3 * v + 1] = r.Y; n[3 * v + 2] = r.Z;
        }
        return n;
    }

    /// <summary>The FaceGen mesh's unit point normals, moved by <paramref name="offset"/> when given.</summary>
    static Vector3[] PointNormals(Vector3[] pts, int[] faces, float[]? offset)
    {
        Vector3 P(int i) => offset == null ? pts[i] : pts[i] + new Vector3(offset[3 * i], offset[3 * i + 1], offset[3 * i + 2]);
        var acc = new Vector3[pts.Length];
        for (int t = 0; t + 2 < faces.Length; t += 3)
        {
            int a = faces[t], b = faces[t + 1], c = faces[t + 2];
            var pa = P(a);
            var n = Vector3.Cross(P(b) - pa, P(c) - pa);
            acc[a] += n; acc[b] += n; acc[c] += n;
        }
        for (int i = 0; i < acc.Length; i++)
            if (acc[i].LengthSquared() > 1e-20f) acc[i] = Vector3.Normalize(acc[i]);
        return acc;
    }

    static Quaternion Rotation(Vector3 from, Vector3 to)
    {
        float d = Vector3.Dot(from, to);
        if (d > 0.99999f) return Quaternion.Identity;
        var axis = Vector3.Cross(from, to);
        if (axis.LengthSquared() < 1e-12f) return Quaternion.Identity;
        return Quaternion.CreateFromAxisAngle(Vector3.Normalize(axis), MathF.Acos(Math.Clamp(d, -1f, 1f)));
    }
}

/// <summary>Face morphs per part file, built once (the mapping takes a moment) and shared by every character.</summary>
public sealed class FaceMorphCache
{
    readonly ConcurrentDictionary<string, Lazy<FaceMorph?>> _parts = new(StringComparer.OrdinalIgnoreCase);

    public FaceMorph? Get(string partsbnd, PartModel model) =>
        _parts.GetOrAdd(partsbnd, p => new Lazy<FaceMorph?>(() => FaceMorph.For(p, model))).Value;
}

/// <summary>
/// DSR's and DS2's faces in FaceGen's own coefficients. Both games keep the coefficients themselves, not DS3's sliders,
/// on the same FaceGen model as DS3 (geometry basis 2001060901, texture basis 81, 50 symmetric modes), so DS3's face
/// parts take them as they are.
/// <list type="bullet">
/// <item>DSR (save entry +0xE424 face, +0xE456 skin; FaceGenParam rows): one byte per mode, coefficient = byte · 20 / 255 − 10
/// (DSR's own conversion, FUN_140771c50, bounds ±10; Echoes of Lordran's Ds1FaceGen).</item>
/// <item>DS2 (appearance block +0x10): 50 geometry, 30 asymmetry and 50 texture modes, one signed byte each, coefficient =
/// byte / 10 (a saved creator face runs about ±3, as DSR's presets do).</item>
/// </list>
/// </summary>
public static class FaceGenCoefficients
{
    public static float[] FromDsr(ReadOnlySpan<byte> modes)
    {
        var c = new float[modes.Length];
        for (int i = 0; i < c.Length; i++) c[i] = modes[i] * 20f / 255f - 10f;
        return c;
    }

    public static float[] FromDs2(ReadOnlySpan<byte> modes)
    {
        var c = new float[modes.Length];
        for (int i = 0; i < c.Length; i++) c[i] = (sbyte)modes[i] / 10f;
        return c;
    }
}

/// <summary>
/// A FaceGen face's skin tone from its texture coefficients, as DSR and DS2 colour their faces: FaceGen's mean face colour
/// plus each texture mode (.egt: planar signed bytes per channel) times its coefficient, averaged over the cheeks, nose and
/// brow. DS3's face.egt is the same texture model (basis 81) as DSR's and DS2's. The result is given relative to FaceGen's
/// mean, applied to a DS3 skin colour: DS3's skin tints live on their own scale (its origins run about 130..170), so a
/// FaceGen colour as such would read far too light and orange.
/// </summary>
public sealed class FaceGenSkin
{
    // FaceGen's mean face colour (sRGB, a light olive skin); the modes' changes are measured against it.
    static readonly Vector3 Mean = new(196, 150, 126);
    readonly Vector3[] _modes;
    // The whole texture model, for the per-texel map: the .egt itself (modes as planar signed bytes from +64, each after
    // its float scale) and FaceGen's mean face texture (face.bmp, 24-bit, rows bottom-up; the .egt's planes are top-down).
    readonly byte[]? _egt;
    readonly byte[]? _mean;
    readonly int _rows, _cols;
    // face.bmp is the skin-coloured mean the modes were made on (DSR's), not a grey detail image to scale to FaceGen's mean (DS3's).
    readonly bool _meanIsSkin;

    /// <summary>Whether face.bmp is the coloured mean face itself (DSR's): a map over it needs no relative scaling.</summary>
    public bool MeanIsSkin => _meanIsSkin;

    FaceGenSkin(Vector3[] modes, byte[]? egt = null, byte[]? mean = null, int rows = 0, int cols = 0, bool meanIsSkin = false)
    {
        _modes = modes; _egt = egt; _mean = mean; _rows = rows; _cols = cols; _meanIsSkin = meanIsSkin;
    }

    public int Modes => _modes.Length;

    /// <summary>The size of <see cref="Map"/> (FaceGen's texture: 256 x 256 in DS3), 0 when face.bmp was not found.</summary>
    public int MapSize => _mean != null ? _cols : 0;

    /// <summary>
    /// The face's own colour per texel, as a multiplier on the skin under it: (FaceGen's mean face + each texture mode times
    /// its coefficient) / the mean face, in linear light, clamped to 0.25..2. RGB8, rows top-down (the FaceGen part's first
    /// UV set, v down), each channel ratio / 2 · 255, so 128 is "as the skin is". With <paramref name="relative"/> the map is
    /// divided by its own mean over the cheeks, nose and brow: for faces whose overall tone is already in the skin colour
    /// (DSR, DS2: <see cref="Skin"/>), so it only adds the face's own shading, and its colour shift per texel is held to
    /// <see cref="RelativeChroma"/>. Null when face.bmp or the .egt is missing.
    /// </summary>
    /// <remarks>
    /// Why the cap: DSR's and DS2's coefficients run far larger than DS3's origins (norm 14-33 against 0-9), and against DS3's
    /// grey mean (no red lips in it) their modes mostly take blue down: DSR's Commoner read (0.68, 0.65, 0.43) on the lips,
    /// olive. Their brightness changes are kept whole; the hue only as far as DS3's own origins go.
    /// </remarks>
    public byte[]? Map(float[] tex, bool relative)
    {
        if (_egt == null || _mean == null) return null;
        int n = _rows * _cols;
        var sum = new float[3 * n];
        int at = 64;
        for (int k = 0; k < _modes.Length; k++)
        {
            float scale = BinaryPrimitives.ReadSingleLittleEndian(_egt.AsSpan(at)); at += 4;
            float w = k < tex.Length ? tex[k] * scale : 0;
            if (MathF.Abs(w) > 1e-6f)
                for (int i = 0; i < 3 * n; i++) sum[i] += w * (sbyte)_egt[at + i];
            at += 3 * n;
        }
        // face.bmp: BGR rows bottom-up from +54 (the .egt's are top-down). DS3's is a grey detail image (about 90/255), not
        // the skin-coloured mean the modes were made on: its texels are scaled so the cheeks average FaceGen's mean colour,
        // keeping its features (darker lips, brows and eye sockets) without reading every change about twice as strong.
        int MeanAt(int i) => 54 + 3 * ((_rows - 1 - i / _cols) * _cols + i % _cols);
        var cheeks = Vector3.Zero; int counted = 0;
        for (int y = _rows * 30 / 100; y < _rows * 60 / 100; y++)
            for (int x = _cols * 20 / 100; x < _cols * 80 / 100; x++, counted++)
            {
                int at3 = MeanAt(y * _cols + x);
                cheeks += new Vector3(_mean[at3 + 2], _mean[at3 + 1], _mean[at3]);
            }
        var toMean = counted == 0 || _meanIsSkin ? Vector3.One : Mean / Vector3.Max(cheeks / counted, new Vector3(1));
        var ratio = new float[3 * n];
        for (int i = 0; i < n; i++)
            for (int ch = 0; ch < 3; ch++)
            {
                // Very dark texels (pupil, brow roots) are floored, before and after, so a small change there does not read
                // as a large ratio (and the mean face reads 1 everywhere).
                float m = Math.Min(255f, _mean[MeanAt(i) + (2 - ch)] * toMean[ch]);
                float v = Math.Clamp(m + sum[ch * n + i], 0, 255);
                // DS3's face.bmp is the mean face's detail in grey (darker lips, eyelid and brow lines, nostrils, the nose's edge):
                // against its cheek average (FaceGen's mean colour, after toMean) those features stay. Divided by itself per
                // texel they cancelled out and every DS3 face drew as one smooth beige surface (the map read 1.00 +- 0.004).
                float den = !relative && !_meanIsSkin ? Mean[ch] : m;
                ratio[3 * i + ch] = MathF.Pow(MathF.Max(v, 24f) / MathF.Max(den, 24f), 2.2f);
            }
        var div = Vector3.One;
        if (relative)
        {
            var acc = Vector3.Zero; int used = 0;
            for (int y = _rows * 30 / 100; y < _rows * 60 / 100; y++)
                for (int x = _cols * 20 / 100; x < _cols * 80 / 100; x++, used++)
                {
                    int i = y * _cols + x;
                    acc += new Vector3(ratio[3 * i], ratio[3 * i + 1], ratio[3 * i + 2]);
                }
            if (used > 0) div = Vector3.Max(acc / used, new Vector3(0.05f));
        }
        var map = new byte[3 * n];
        for (int y = 0; y < _rows; y++)
            for (int x = 0; x < _cols; x++)
            {
                int i = y * _cols + x, o = 3 * i;
                var r = new Vector3(ratio[3 * i], ratio[3 * i + 1], ratio[3 * i + 2]) / div;
                if (relative)
                {
                    // Brightness within what DS3's origins give, each channel's share of it within 1 ± RelativeChroma.
                    float l = MathF.Max(Vector3.Dot(r, new Vector3(0.2126f, 0.7152f, 0.0722f)), 1e-3f);
                    r = Math.Clamp(l, RelativeLuminance.Min, RelativeLuminance.Max) * Vector3.Clamp(r / l, new Vector3(1 - RelativeChroma), new Vector3(1 + RelativeChroma));
                }
                for (int ch = 0; ch < 3; ch++)
                    map[o + ch] = (byte)Math.Clamp(MathF.Round(Math.Clamp(r[ch], 0.25f, 2f) * 127.5f), 0, 255);
            }
        return map;
    }

    /// <summary>
    /// How far a relative map (DSR, DS2) may turn a texel: its hue each channel within ±5% of its luminance, and its
    /// brightness within the 5th..95th percentile of DS3's twenty origins (0.869..1.095 over the face). DSR's modes are
    /// made on DSR's own coloured mean face (red lips), which DS3 does not ship: against DS3's grey one they shifted hue
    /// (blue down: olive lips and nose) and darkened lips to 0.64. Fitted by eye on DSR's Commoner, not decoded.
    /// </summary>
    public const float RelativeChroma = 0.05f;
    public static readonly (float Min, float Max) RelativeLuminance = (0.87f, 1.10f);

    /// <summary><paramref name="neutral"/> (a DS3 skin colour for FaceGen's mean face) turned by these texture coefficients.</summary>
    public Rgb Skin(float[] tex, Rgb neutral)
    {
        var c = Mean;
        for (int i = 0; i < _modes.Length && i < tex.Length; i++) c += tex[i] * _modes[i];
        var k = Vector3.Clamp(c / Mean, new Vector3(0.25f), new Vector3(2.5f));
        static byte B(float v) => (byte)Math.Clamp(MathF.Round(v), 0, 255);
        return new Rgb(B(neutral.R * k.X), B(neutral.G * k.Y), B(neutral.B * k.Z));
    }

    /// <summary>DS3's face.egt (in facegen.fgbnd.dcx), or null when it can't be read.</summary>
    public static FaceGenSkin? ReadDs3(string fgbnd)
    {
        try
        {
            if (!File.Exists(fgbnd)) return null;
            var files = PartModel.ReadBinder(fgbnd).Files;
            var egt = files.FirstOrDefault(f => f.Name.EndsWith("face.egt", StringComparison.OrdinalIgnoreCase));
            var bmp = files.FirstOrDefault(f => f.Name.EndsWith("face.bmp", StringComparison.OrdinalIgnoreCase));
            return egt == null ? null : From(egt.Bytes.ToArray(), bmp?.Bytes.ToArray());
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or EndOfStreamException or ArgumentException or IndexOutOfRangeException) { return null; }
    }

    /// <param name="meanIsSkin">face.bmp is the coloured mean face itself (DSR's), used as it is.</param>
    internal static FaceGenSkin? From(byte[] egt, byte[]? bmp, bool meanIsSkin = false)
    {
        if (egt.Length < 64 || !egt.AsSpan(0, 8).SequenceEqual("FREGT003"u8)) return null;
        int rows = BinaryPrimitives.ReadInt32LittleEndian(egt.AsSpan(8)), cols = BinaryPrimitives.ReadInt32LittleEndian(egt.AsSpan(12)),
            count = BinaryPrimitives.ReadInt32LittleEndian(egt.AsSpan(16));
        int n = rows * cols;
        if (n <= 0 || 64 + (long)count * (4 + 3L * n) > egt.Length) return null;
        var modes = new Vector3[count];
        int at = 64;
        for (int k = 0; k < count; k++)
        {
            float scale = BinaryPrimitives.ReadSingleLittleEndian(egt.AsSpan(at)); at += 4;
            var sum = Vector3.Zero; int used = 0;
            // Cheeks, nose and brow: rows 30-60% from the top (the planes are stored top-down), the middle 60% across.
            for (int y = rows * 30 / 100; y < rows * 60 / 100; y++)
                for (int x = cols * 20 / 100; x < cols * 80 / 100; x++, used++)
                {
                    int i = y * cols + x;
                    sum += new Vector3((sbyte)egt[at + i], (sbyte)egt[at + n + i], (sbyte)egt[at + 2 * n + i]);
                }
            modes[k] = used == 0 ? Vector3.Zero : sum / used * scale;
            at += 3 * n;
        }
        // face.bmp: the mean face texture at the .egt's size (54-byte header, 24-bit BGR, bottom-up).
        bool meanFits = bmp != null && 3 * cols % 4 == 0 && bmp.Length >= 54 + 3 * n && bmp[0] == 'B' && bmp[1] == 'M'
            && BinaryPrimitives.ReadInt32LittleEndian(bmp.AsSpan(18)) == cols && BinaryPrimitives.ReadInt32LittleEndian(bmp.AsSpan(22)) == rows
            && BinaryPrimitives.ReadInt16LittleEndian(bmp.AsSpan(28)) == 24 && BinaryPrimitives.ReadInt32LittleEndian(bmp.AsSpan(10)) == 54;
        return new FaceGenSkin(modes, egt, meanFits ? bmp : null, rows, cols, meanIsSkin);
    }
}

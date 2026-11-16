// Vendored from Echoes of Lordran: src/Lordran.Tools/Formats/Havok/HkSplineEncoder.cs (copied so GearPort builds without the Echoes repo).
// GearPort addition: optional keyframe reduction (rotTolDeg / posTol); with both 0 the output is byte-identical to Echoes'.
using System.Numerics;

namespace Lordran.Tools.Formats.Havok;

/// <summary>
/// Our own hkaSplineCompressedAnimation encoder (session 8, cutscene track: DS1 cutscene tracks → DS2 demo animations;
/// the layout is the one <see cref="HkSplineAnim"/> decodes, checked on DS2's vanilla demo animations, SCN-FORMAT.md).
/// Input: per frame a bone-local transform per transform track and a value per float track (the camera's FOV).
/// Output: the animation's fields. Choices (all as in vanilla DS2 demos): blocks of up to 256 frames sharing their edge
/// frame (blockDuration = 255 frames), block starts 16-aligned, mask area align4(4·tracks + floatTracks), quantisation
/// byte 0x49 (16-bit positions/scales, THREECOMP48 rotations), float masks 0x12 (spline, 16-bit) / 0x03 (static).
/// A channel that doesn't change within a block is static (and left out when it is the identity), otherwise a
/// degree-1 B-spline with one control point per frame (knots 0,0,1,…,L,L), so every frame decodes to its sample exactly
/// up to quantisation (16-bit over the block's range; rotations ≈ 4e-5).
/// </summary>
public static class HkSplineEncoder
{
    public sealed record Result(byte[] Data, int[] BlockOffsets, int[] FloatBlockOffsets, int MaskAndQuantizationSize,
        int NumFrames, int NumBlocks, int MaxFramesPerBlock, float FrameDuration)
    {
        public float BlockDuration => (MaxFramesPerBlock - 1) * FrameDuration;
        public float Duration => (NumFrames - 1) * FrameDuration;
    }

    public const int MaxFramesPerBlock = 256;
    const float Eps = 1e-5f;

    /// <param name="tracks">[track][frame] bone-local transforms (all tracks the same frame count, at least 2 frames)</param>
    /// <param name="floats">[floatTrack][frame] values</param>
    /// <param name="rotTolDeg">keyframe reduction: a rotation spline keeps only the frames needed so that linear interpolation between
    /// them stays within this many degrees of every frame (0: every frame is a control point)</param>
    /// <param name="posTol">the same for positions and scales, per axis (game units)</param>
    /// <param name="trackScale">per track, a factor on both tolerances (e.g. coarser for fingers); null = 1</param>
    public static Result Encode(IReadOnlyList<(Vector3 T, Quaternion R, Vector3 S)[]> tracks, IReadOnlyList<float[]> floats, float frameDuration,
        float rotTolDeg = 0, float posTol = 0, IReadOnlyList<float>? trackScale = null)
    {
        int frames = tracks.Count > 0 ? tracks[0].Length : floats[0].Length;
        if (frames < 2) throw new ArgumentException("an animation needs at least 2 frames");
        int nBlocks = Math.Max(1, (frames - 1 + MaxFramesPerBlock - 2) / (MaxFramesPerBlock - 1));
        int maskSize = Align(4 * tracks.Count + floats.Count, 4);
        var data = new List<byte>();
        var blockOffsets = new int[nBlocks];
        var floatOffsets = new int[nBlocks];
        // rotations sign-continuous per track (q and -q are the same rotation; splines interpolate components)
        var rots = tracks.Select(t => Continuous(t.Select(x => Quaternion.Normalize(x.R)).ToArray())).ToList();
        for (int b = 0; b < nBlocks; b++)
        {
            while (data.Count % 16 != 0) data.Add(0);
            int start = data.Count;
            blockOffsets[b] = start;
            int f0 = b * (MaxFramesPerBlock - 1), f1 = Math.Min(frames - 1, f0 + MaxFramesPerBlock - 1);
            int n = f1 - f0 + 1;
            var masks = new byte[maskSize];
            data.AddRange(masks); // filled below
            for (int t = 0; t < tracks.Count; t++)
            {
                var pos = Enumerable.Range(f0, n).Select(f => tracks[t][f].T).ToArray();
                var rot = rots[t][f0..(f1 + 1)];
                var scl = Enumerable.Range(f0, n).Select(f => tracks[t][f].S).ToArray();
                float k = trackScale?[t] ?? 1;
                byte p = Vec(data, pos, Vector3.Zero, VecCurve(pos, posTol * k), posTol * k);
                byte r = Rot(data, rot, RotCurve(rot, rotTolDeg * k), rotTolDeg * k);
                byte s = Vec(data, scl, Vector3.One, VecCurve(scl, posTol * k), posTol * k);
                masks[4 * t] = 0x49; masks[4 * t + 1] = p; masks[4 * t + 2] = r; masks[4 * t + 3] = s;
            }
            floatOffsets[b] = data.Count - start;
            for (int k = 0; k < floats.Count; k++)
                masks[4 * tracks.Count + k] = Float(data, floats[k][f0..(f1 + 1)]);
            for (int i = 0; i < maskSize; i++) data[start + i] = masks[i];
        }
        while (data.Count % 16 != 0) data.Add(0);
        return new Result(data.ToArray(), blockOffsets, floatOffsets, maskSize, frames, nBlocks, MaxFramesPerBlock, frameDuration);
    }

    static int Align(int v, int a) => (v + a - 1) / a * a;
    static void Pad(List<byte> d, int a) { while (d.Count % a != 0) d.Add(0); }
    static void F(List<byte> d, float v) => d.AddRange(BitConverter.GetBytes(v));
    static void U16(List<byte> d, int v) { d.Add((byte)v); d.Add((byte)(v >> 8)); }

    static void SplineHeader(List<byte> d, int n) => SplineHeader(d, Enumerable.Range(0, n).ToArray());

    static void SplineHeader(List<byte> d, Curve c)
    {
        U16(d, c.Points.Length - 1);
        d.Add(c.Degree);
        d.AddRange(c.Knots);
    }

    /// <summary>Degree 1 with a control point at each key frame (knots k0,k0,k1,…,kLast,kLast): linear between the keys.</summary>
    static void SplineHeader(List<byte> d, int[] keys)
    {
        U16(d, keys.Length - 1);
        d.Add(1);
        d.Add((byte)keys[0]);
        foreach (int k in keys) d.Add((byte)k);
        d.Add((byte)keys[^1]);
    }

    /// <summary>Greedy keyframe reduction: from each key, the farthest frame whose straight line to it stays within
    /// <paramref name="ok"/> at every frame in between. tol 0 → every frame.</summary>
    static int[] Keys(int n, bool reduce, Func<int, int, int, bool> ok)
    {
        if (!reduce || n <= 2) return Enumerable.Range(0, n).ToArray();
        var keys = new List<int> { 0 };
        int a = 0;
        while (a < n - 1)
        {
            int b = a + 1;
            while (b + 1 < n && Enumerable.Range(a + 1, b - a).All(i => ok(a, b + 1, i))) b++;
            keys.Add(b); a = b;
        }
        return keys.ToArray();
    }

    static int[] VecKeys(Vector3[] v, float tol) => Keys(v.Length, tol > 0, (a, b, i) =>
    {
        var lerp = Vector3.Lerp(v[a], v[b], (float)(i - a) / (b - a)) - v[i];
        return MathF.Abs(lerp.X) <= tol && MathF.Abs(lerp.Y) <= tol && MathF.Abs(lerp.Z) <= tol;
    });

    static int[] RotKeys(Quaternion[] q, float tolDeg)
    {
        float cos = MathF.Cos(tolDeg * MathF.PI / 360);   // |dot| of two unit quaternions tolDeg apart
        return Keys(q.Length, tolDeg > 0, (a, b, i) =>
        {
            // what the game decodes: the components interpolated linearly, then normalised
            var l = Quaternion.Normalize(LerpRaw(q[a], q[b], (float)(i - a) / (b - a)));
            return MathF.Abs(Quaternion.Dot(l, q[i])) >= cos;
        });
    }

    /// <summary>A spline channel as written: degree, the full knot vector (frame numbers within the block), control points.</summary>
    public sealed record Curve(byte Degree, byte[] Knots, float[][] Points);

    static int Q16(float v, float min, float max) => max - min <= 0 ? 0 : (int)MathF.Round((v - min) / (max - min) * 65535);

    static Curve Linear(float[][] y, int[] keys) =>
        new(1, [(byte)keys[0], .. keys.Select(k => (byte)k), (byte)keys[^1]], keys.Select(k => y[k]).ToArray());

    /// <summary>The smaller of the linear keyframes and a least-squares cubic B-spline (degree 3, as vanilla clips, integer
    /// knots spread evenly over the block) that passes <paramref name="ok"/> at every frame. tol 0 → every frame, linear.</summary>
    static Curve Best(float[][] y, int[] linearKeys, bool reduce, Func<Curve, bool> ok, int pointBytes)
    {
        var linear = Linear(y, linearKeys);
        if (!reduce || y.Length < 6) return linear;
        int cost(Curve c) => c.Points.Length * pointBytes + c.Knots.Length;
        int n = y.Length;
        int tried = 0, fitted = 0;
        for (int m = 4; m <= n && m * pointBytes + m + 4 < cost(linear); m += Math.Max(1, m / 5))
        {
            tried++;
            if (FitCubic(y, m) is { } c) { fitted++; if (ok(c)) { Interlocked.Increment(ref Stats[0]); return c; } }
        }
        Interlocked.Increment(ref Stats[tried == 0 ? 1 : fitted == 0 ? 2 : 3]);
        return linear;
    }

    /// <summary>Diagnostics: cubic chosen, linear (no room), linear (no fit), linear (fits over tolerance).</summary>
    public static readonly int[] Stats = new int[4];

    static Curve? FitCubic(float[][] y, int m)
    {
        const int p = 3;
        int n = y.Length, L = n - 1, dim = y[0].Length;
        var knots = new byte[m + p + 1];
        for (int i = 0; i <= p; i++) { knots[i] = 0; knots[m + i] = (byte)L; }
        for (int j = 1; j <= m - p - 1; j++) knots[p + j] = (byte)Math.Round((double)L * j / (m - p));
        for (int j = p + 1; j < m; j++) if (knots[j] <= knots[j - 1] || knots[j] >= L) return null;
        // normal equations of the least-squares fit, Cholesky
        var A = new double[n, m];
        var basis = new double[m];
        for (int i = 0; i < n; i++) { Basis(knots, p, m, i, basis); for (int c = 0; c < m; c++) A[i, c] = basis[c]; }
        var M = new double[m, m];
        for (int r = 0; r < m; r++)
            for (int c = 0; c <= r; c++)
            {
                double sum = 0;
                for (int i = 0; i < n; i++) sum += A[i, r] * A[i, c];
                M[r, c] = M[c, r] = sum + (r == c ? 1e-9 : 0);
            }
        for (int j = 0; j < m; j++)
        {
            double sum = M[j, j];
            for (int k = 0; k < j; k++) sum -= M[j, k] * M[j, k];
            if (sum <= 0) return null;
            M[j, j] = Math.Sqrt(sum);
            for (int i = j + 1; i < m; i++)
            {
                double s2 = M[i, j];
                for (int k = 0; k < j; k++) s2 -= M[i, k] * M[j, k];
                M[i, j] = s2 / M[j, j];
            }
        }
        var pts = new float[m][];
        for (int c = 0; c < m; c++) pts[c] = new float[dim];
        var rhs = new double[m];
        for (int a = 0; a < dim; a++)
        {
            for (int r = 0; r < m; r++) { double sum = 0; for (int i = 0; i < n; i++) sum += A[i, r] * y[i][a]; rhs[r] = sum; }
            for (int r = 0; r < m; r++) { double sum = rhs[r]; for (int k = 0; k < r; k++) sum -= M[r, k] * rhs[k]; rhs[r] = sum / M[r, r]; }
            for (int r = m - 1; r >= 0; r--) { double sum = rhs[r]; for (int k = r + 1; k < m; k++) sum -= M[k, r] * rhs[k]; rhs[r] = sum / M[r, r]; }
            for (int r = 0; r < m; r++) pts[r][a] = (float)rhs[r];
        }
        return new Curve(p, knots, pts);
    }

    /// <summary>Cox–de Boor: the m basis functions of degree p at u.</summary>
    static void Basis(byte[] knots, int p, int m, double u, double[] outB)
    {
        Array.Clear(outB);
        int L = knots[^1];
        var N = new double[m + p];
        for (int i = 0; i < m + p; i++)
            N[i] = (knots[i] <= u && u < knots[i + 1]) || (u >= L && knots[i] < L && knots[i + 1] == L) ? 1 : 0;
        for (int d = 1; d <= p; d++)
            for (int i = 0; i < m + p - d; i++)
            {
                double a = knots[i + d] - knots[i], b = knots[i + d + 1] - knots[i + 1];
                N[i] = (a > 0 ? (u - knots[i]) / a * N[i] : 0) + (b > 0 ? (knots[i + d + 1] - u) / b * N[i + 1] : 0);
            }
        Array.Copy(N, outB, m);
    }

    /// <summary>The curve at frame u, the way <see cref="HkSplineAnim"/> (and the game) evaluates it: de Boor.</summary>
    public static float[] Eval(Curve c, float u)
    {
        int n = c.Points.Length - 1, p = c.Degree, dim = c.Points[0].Length;
        if (n == 0) return c.Points[0];
        int k = p;
        while (k < n && u >= c.Knots[k + 1]) k++;
        var d = new float[p + 1][];
        for (int j = 0; j <= p; j++) d[j] = (float[])c.Points[Math.Clamp(k - p + j, 0, n)].Clone();
        for (int r = 1; r <= p; r++)
            for (int j = p; j >= r; j--)
            {
                int i = k - p + j;
                float denom = c.Knots[i + p - r + 1] - c.Knots[i];
                float alpha = denom == 0 ? 0 : (u - c.Knots[i]) / denom;
                for (int a = 0; a < dim; a++) d[j][a] = (1 - alpha) * d[j - 1][a] + alpha * d[j][a];
            }
        return d[p];
    }

    static Curve VecCurve(Vector3[] v, float tol)
    {
        var y = v.Select(x => new[] { x.X, x.Y, x.Z }).ToArray();
        var keys = VecKeys(v, tol);
        return Best(y, keys, tol > 0, c =>
        {
            // as written: each axis quantised to 16 bits over its control points' range
            var q = new float[c.Points.Length][];
            for (int i = 0; i < q.Length; i++) q[i] = new float[3];
            for (int a = 0; a < 3; a++)
            {
                float mn = c.Points.Min(x => x[a]), mx = c.Points.Max(x => x[a]);
                for (int i = 0; i < q.Length; i++) q[i][a] = mx - mn <= 0 ? mn : mn + (mx - mn) * Q16(c.Points[i][a], mn, mx) / 65535f;
            }
            var cq = c with { Points = q };
            for (int i = 0; i < v.Length; i++)
            {
                var e = Eval(cq, i);
                if (MathF.Abs(e[0] - y[i][0]) > tol || MathF.Abs(e[1] - y[i][1]) > tol || MathF.Abs(e[2] - y[i][2]) > tol) return false;
            }
            return true;
        }, 6);
    }

    static Curve RotCurve(Quaternion[] q, float tolDeg)
    {
        var y = q.Select(x => new[] { x.X, x.Y, x.Z, x.W }).ToArray();
        var keys = RotKeys(q, tolDeg);
        float cos = MathF.Cos(tolDeg * MathF.PI / 360);
        var best = Best(y, keys, tolDeg > 0, c =>
        {
            var cn = c with { Points = c.Points.Select(Unit).ToArray() };   // THREECOMP48 stores unit quaternions
            for (int i = 0; i < q.Length; i++)
            {
                var e = Eval(cn, i);
                var r = Quaternion.Normalize(new Quaternion(e[0], e[1], e[2], e[3]));
                if (MathF.Abs(Quaternion.Dot(r, q[i])) < cos) return false;
            }
            return true;
        }, 6);
        return best with { Points = best.Points.Select(Unit).ToArray() };
    }

    static float[] Unit(float[] x)
    {
        float l = MathF.Sqrt(x[0] * x[0] + x[1] * x[1] + x[2] * x[2] + x[3] * x[3]);
        return l > 0 ? [x[0] / l, x[1] / l, x[2] / l, x[3] / l] : [0, 0, 0, 1];
    }

    static Quaternion LerpRaw(Quaternion a, Quaternion b, float t) => new(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t, a.Z + (b.Z - a.Z) * t, a.W + (b.W - a.W) * t);

    /// <summary>Position or scale: mask bits 0-2 static X/Y/Z, 4-6 spline X/Y/Z.</summary>
    static byte Vec(List<byte> d, Vector3[] v, Vector3 identity, Curve curve, float tol = 0)
    {
        float[][] axes = [v.Select(x => x.X).ToArray(), v.Select(x => x.Y).ToArray(), v.Select(x => x.Z).ToArray()];
        float[] id = [identity.X, identity.Y, identity.Z];
        var spline = new bool[3]; var stat = new bool[3];
        // with a tolerance, an axis that stays within it of its middle is written static (or left out at the identity)
        float still = MathF.Max(Eps, 2 * tol), atId = MathF.Max(Eps, tol);
        for (int a = 0; a < 3; a++)
        {
            float mn = axes[a].Min(), mx = axes[a].Max();
            if (mx - mn > still) spline[a] = true;
            else
            {
                float mid = tol > 0 ? (mn + mx) / 2 : axes[a][0];
                if (MathF.Abs(mid - id[a]) > (tol > 0 ? atId : Eps)) { stat[a] = true; Array.Fill(axes[a], mid); }
            }
        }
        byte mask = 0;
        for (int a = 0; a < 3; a++) mask |= (byte)((stat[a] ? 1 << a : 0) | (spline[a] ? 0x10 << a : 0));
        if (spline.Any(x => x))
        {
            SplineHeader(d, curve);
            Pad(d, 4);
            var min = new float[3]; var max = new float[3];
            for (int a = 0; a < 3; a++)
            {
                // the control points' range (a cubic's points can lie outside the samples')
                if (spline[a]) { min[a] = curve.Points.Min(x => x[a]); max[a] = curve.Points.Max(x => x[a]); F(d, min[a]); F(d, max[a]); }
                else if (stat[a]) F(d, axes[a][0]);
            }
            foreach (var pt in curve.Points)
                for (int a = 0; a < 3; a++)
                    if (spline[a]) U16(d, Q16(pt[a], min[a], max[a]));
            Pad(d, 4);
        }
        else
            for (int a = 0; a < 3; a++) if (stat[a]) F(d, axes[a][0]);
        return mask;
    }

    /// <summary>Rotation: mask 0xF0 spline / 0x0F static (THREECOMP48, 2-byte aligned, track padded to 4).</summary>
    static byte Rot(List<byte> d, Quaternion[] q, Curve curve, float tolDeg = 0)
    {
        bool varies = q.Any(x => MathF.Abs(x.X - q[0].X) > 1e-6f || MathF.Abs(x.Y - q[0].Y) > 1e-6f || MathF.Abs(x.Z - q[0].Z) > 1e-6f || MathF.Abs(x.W - q[0].W) > 1e-6f);
        if (varies && tolDeg > 0)
        {
            // a channel that stays within the tolerance of its mean rotation is written static (or left out at the identity)
            var sum = q.Aggregate(new Quaternion(0, 0, 0, 0), (acc, x) => new Quaternion(acc.X + x.X, acc.Y + x.Y, acc.Z + x.Z, acc.W + x.W));
            var mean = Quaternion.Normalize(sum);
            float cos = MathF.Cos(tolDeg * MathF.PI / 360);
            if (q.All(x => MathF.Abs(Quaternion.Dot(x, mean)) >= cos))
            {
                if (MathF.Abs(mean.W) >= cos && q.All(x => MathF.Abs(x.W) >= cos)) return 0;
                q = [mean];
                varies = false;
            }
        }
        if (varies)
        {
            SplineHeader(d, curve);
            Pad(d, 2);
            foreach (var pt in curve.Points) d.AddRange(ThreeComp48(new Quaternion(pt[0], pt[1], pt[2], pt[3])));
            Pad(d, 4);
            return 0xF0;
        }
        if (MathF.Abs(MathF.Abs(q[0].W) - 1) < 1e-6f) return 0; // identity: no channel
        Pad(d, 2);
        d.AddRange(ThreeComp48(q[0]));
        Pad(d, 4);
        return 0x0F;
    }

    /// <summary>Float track: mask 0x12 spline (16-bit) / 0x03 static, as DS2's demo cameras store their FOV.</summary>
    static byte Float(List<byte> d, float[] v)
    {
        float mn = v.Min(), mx = v.Max();
        if (mx - mn <= Eps)
        {
            F(d, v[0]);
            return 0x03;
        }
        SplineHeader(d, v.Length);
        Pad(d, 4);
        F(d, mn); F(d, mx);
        foreach (float x in v) U16(d, (int)MathF.Round((x - mn) / (mx - mn) * 65535));
        Pad(d, 4);
        return 0x12;
    }

    static Quaternion[] Continuous(Quaternion[] q)
    {
        var r = q.ToArray();
        for (int i = 1; i < r.Length; i++)
            if (Quaternion.Dot(r[i], r[i - 1]) < 0) r[i] = Quaternion.Negate(r[i]);
        return r;
    }

    /// <summary>
    /// THREECOMP48, the inverse of <see cref="HkSplineAnim"/>'s decoder: the largest component is dropped (its index in
    /// bit 15 of x (bit 0) and of y (bit 1), its sign in bit 15 of z), the other three in x/y/z order as 15-bit values
    /// v / 0.000043161 + 16383.
    /// </summary>
    public static byte[] ThreeComp48(Quaternion q)
    {
        q = Quaternion.Normalize(q);
        float[] c = [q.X, q.Y, q.Z, q.W];
        int big = 0;
        for (int i = 1; i < 4; i++) if (MathF.Abs(c[i]) > MathF.Abs(c[big])) big = i;
        bool neg = c[big] < 0;
        const int mask = (1 << 15) - 1;
        const float fractal = 0.000043161f;
        var o = new int[3];
        for (int i = 0, k = 0; i < 4; i++)
        {
            if (i == big) continue;
            o[k++] = Math.Clamp((int)MathF.Round(c[i] / fractal) + (mask >> 1), 0, mask);
        }
        int x = o[0] | ((big & 1) << 15), y = o[1] | (((big >> 1) & 1) << 15), z = o[2] | ((neg ? 1 : 0) << 15);
        return [(byte)x, (byte)(x >> 8), (byte)y, (byte)(y >> 8), (byte)z, (byte)(z >> 8)];
    }
}

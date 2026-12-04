using System.Numerics;
using SoulsFormats;

namespace GearPort;

/// <summary>shield-frame FILE... (2026-12-03, Giant Door Shield in DS2): the frame facts of a shield / weapon model, for DS3
/// partsbnd (FLVER id 200) or DS2 sd_/wp_ bnd (the .flv): header bounds, each node's local translation / rotation / scale,
/// each mesh's raw vertex bounds (as stored) with its node and bone palette, and the dummies with their parent / attach node.
/// Read-only.</summary>
public static class ShieldFrame
{
    public static int Run(string[] args)
    {
        if (Program.Paths.TryGetValue("scan", out var tsv)) return Scan(tsv);
        if (Program.Paths.TryGetValue("compare", out var dirs)) return Compare(dirs.Split('|')[0], dirs.Split('|')[1]);
        if (Program.Paths.TryGetValue("render", out var png)) return Render(png, Program.WithoutOptions(args).Skip(1).ToList());
        // --plane 1 (install-prep15c): each model's plate frame (ShieldLean): long / normal axes, side lean, front tilt
        if (Program.Paths.GetValueOrDefault("plane") == "1")
        {
            foreach (var path in Program.WithoutOptions(args).Skip(1))
            {
                var bnd = BND4.Read(path);
                var fl = FLVER2.Read((bnd.Files.FirstOrDefault(x => x.ID == 200) ?? bnd.Files.First(x => x.Name.EndsWith(".flv", StringComparison.OrdinalIgnoreCase) || x.Name.EndsWith(".flver", StringComparison.OrdinalIgnoreCase))).Bytes);
                var f = ShieldLean.Of(fl);
                Console.WriteLine(FormattableString.Invariant($"{Path.GetFileName(path)}\tside lean {f.SideLean:0.0}\tfront tilt {f.FrontTilt:0.0}\tlong {V(f.Long)}\tnormal {V(f.Normal)}\tspread {f.Spread0:0.000}/{f.Spread1:0.000}/{f.Spread2:0.000}\tbounds {V(fl.Header.BoundingBoxMin)}..{V(fl.Header.BoundingBoxMax)}"));
            }
            return 0;
        }
        foreach (var path in Program.WithoutOptions(args).Skip(1))
        {
            // DSR parts are BND3 (2026-12-03: the DSR Giant Door Shield check)
            IBinder bnd = BND3.Is(path) ? BND3.Read(path) : BND4.Read(path);
            var f = bnd.Files.FirstOrDefault(x => x.ID == 200) ?? bnd.Files.First(x => x.Name.EndsWith(".flv", StringComparison.OrdinalIgnoreCase) || x.Name.EndsWith(".flver", StringComparison.OrdinalIgnoreCase));
            var fl = FLVER2.Read(f.Bytes);
            Console.WriteLine($"== {Path.GetFileName(path)} [{f.ID}] header {V(fl.Header.BoundingBoxMin)}..{V(fl.Header.BoundingBoxMax)}");
            for (int i = 0; i < fl.Nodes.Count; i++)
            {
                var n = fl.Nodes[i];
                Console.WriteLine($"  node {i} {n.Name} p{n.ParentIndex} T{V(n.Translation)} R{V(n.Rotation)} S{V(n.Scale)} bbox {V(n.BoundingBoxMin)}..{V(n.BoundingBoxMax)}");
            }
            foreach (var m in fl.Meshes)
            {
                var vs = m.Vertices;
                var lo = vs.Aggregate(new Vector3(float.MaxValue), (a, v) => Vector3.Min(a, v.Position));
                var hi = vs.Aggregate(new Vector3(float.MinValue), (a, v) => Vector3.Max(a, v.Position));
                var nodes = vs.Select(v => v.BoneIndices[0]).Distinct().Take(6);
                Console.WriteLine($"  mesh mat{m.MaterialIndex} node {m.NodeIndex} dyn {m.Dynamic} palette [{string.Join(",", m.BoneIndices)}] vertex bone0 [{string.Join(",", nodes)}] verts {vs.Count} raw {V(lo)}..{V(hi)}");
            }
            foreach (var d in fl.Dummies)
                Console.WriteLine($"  dummy {d.ReferenceID} at {V(d.Position)} fwd {V(d.Forward)} up {V(d.Upward)} parent {d.ParentBoneIndex} attach {d.AttachBoneIndex}");
        }
        return 0;
    }

    /// <summary>--scan TSV (an out\ds3-to-ds2-weapons.tsv): per ported DS3 part, its static meshes whose own node
    /// (Mesh.NodeIndex) has another world transform than the node the vertices' bone index 0 names (what
    /// <see cref="Ds2WeaponModel"/> baked in before 2026-12-03), with the offset of the bounds between the two.</summary>
    static int Scan(string tsv)
    {
        var head = File.ReadLines(tsv).First().Split('\t');
        int Col(string n) => Array.IndexOf(head, n);
        foreach (var c in File.ReadLines(tsv).Skip(1).Select(l => l.Split('\t')).Where(c => c.Length == head.Length && c[Col("ds2Item")] != "" && !c[Col("how")].StartsWith("same") && !c[Col("how")].StartsWith("skip") && c[Col("ds2Model")] != c[Col("templateModel")]))
        {
            string part = Path.Combine(Program.Paths["data"], "ds3", "parts", $"wp_a_{int.Parse(c[Col("ds3Model")]):0000}.partsbnd.dcx");
            if (!File.Exists(part)) { Console.WriteLine($"{c[0]}\t{c[1]}\t{c[Col("kind")]}\tmissing part"); continue; }
            var bnd = BND4.Read(part);
            var fl = FLVER2.Read((bnd.Files.FirstOrDefault(x => x.ID == 200) ?? bnd.Files.First(x => x.Name.EndsWith(".flver", StringComparison.OrdinalIgnoreCase))).Bytes);
            Matrix4x4 W(int n) { var m = Matrix4x4.Identity; for (int i = n; i >= 0 && i < fl.Nodes.Count; i = fl.Nodes[i].ParentIndex) m *= fl.Nodes[i].ComputeLocalTransform(); return m; }
            var notes = new List<string>();
            foreach (var m in fl.Meshes.Where(m => m.Dynamic == 0 && m.Vertices.Count > 0))
            {
                var v = m.Vertices[0];
                int vn = m.BoneIndices.Count > 0 ? m.BoneIndices[Math.Min(v.BoneIndices[0], m.BoneIndices.Count - 1)] : v.BoneIndices[0];
                var a = W(vn); var b = W(m.NodeIndex);
                if (vn == m.NodeIndex || Near(a, b)) continue;
                var d = Vector3.Transform(v.Position, b) - Vector3.Transform(v.Position, a);
                // which one the header bounds (model space) agree with
                float Off(Matrix4x4 w) { var lo = new Vector3(float.MaxValue); var hi = new Vector3(float.MinValue); foreach (var x in m.Vertices) { var q = Vector3.Transform(x.Position, w); lo = Vector3.Min(lo, q); hi = Vector3.Max(hi, q); } return Vector3.Distance(Vector3.Clamp(lo, fl.Header.BoundingBoxMin, fl.Header.BoundingBoxMax), lo) + Vector3.Distance(Vector3.Clamp(hi, fl.Header.BoundingBoxMin, fl.Header.BoundingBoxMax), hi); }
                notes.Add($"mesh node {m.NodeIndex} vs vertex node {vn}: {d.Length():0.00} m apart; outside header bounds: mesh node {Off(b):0.000}, vertex node {Off(a):0.000}");
            }
            Console.WriteLine($"{c[0]}\t{c[1]}\t{c[Col("kind")]}\twp_a_{int.Parse(c[Col("ds3Model")]):0000}\t{(notes.Count == 0 ? "same" : string.Join("; ", notes))}");
        }
        return 0;
    }

    /// <summary>--compare "DIR_A|DIR_B": per .bnd present in both (recursive, same relative path) whose bytes differ, the
    /// largest vertex move and the bounds and dummy 1 / 2 / 100 positions of each (the main FLVER).</summary>
    static int Compare(string a, string b)
    {
        foreach (var fa in Directory.GetFiles(a, "*.bnd", SearchOption.AllDirectories).OrderBy(x => x))
        {
            string rel = Path.GetRelativePath(a, fa), fb = Path.Combine(b, rel);
            if (!File.Exists(fb) || File.ReadAllBytes(fa).AsSpan().SequenceEqual(File.ReadAllBytes(fb))) continue;
            FLVER2 Fl(string p) => FLVER2.Read(BND4.Read(p).Files.First(x => x.Name.EndsWith(".flv", StringComparison.OrdinalIgnoreCase)).Bytes);
            var x = Fl(fa); var y = Fl(fb);
            var va = x.Meshes.SelectMany(m => m.Vertices).Select(v => v.Position).ToList(); var vb = y.Meshes.SelectMany(m => m.Vertices).Select(v => v.Position).ToList();
            var na = x.Meshes.SelectMany(m => m.Vertices).Select(v => v.Normal).ToList(); var nb = y.Meshes.SelectMany(m => m.Vertices).Select(v => v.Normal).ToList();
            string move = va.Count == vb.Count ? $"max vertex move {va.Zip(vb).Max(p => Vector3.Distance(p.First, p.Second)):0.0000} m, normal {na.Zip(nb).Max(p => Vector3.Distance(p.First, p.Second)):0.0000}" : $"vertex count {va.Count} -> {vb.Count}";
            string D(FLVER2 f) => string.Join(" ", f.Dummies.Where(d => d.ReferenceID is 1 or 2 or 100).Select(d => $"{d.ReferenceID}{V(d.Position)}"));
            Console.WriteLine($"{rel}\t{move}\tbounds {V(x.Header.BoundingBoxMin)}..{V(x.Header.BoundingBoxMax)} -> {V(y.Header.BoundingBoxMin)}..{V(y.Header.BoundingBoxMax)}\tdummies {D(x)} -> {D(y)}");
        }
        return 0;
    }

    /// <summary>--render OUT.png MODEL...: one row per DS2 model bnd (main .flv, model space as DS2 attaches it at the grip),
    /// three orthographic views at one common scale (front: X right / Y up seen from -Z; side: Z right / Y up; top: X right
    /// / Z down), shaded by the normal; grid 10 cm, origin (= dummy 1, the grip) as a white cross, dummy 2 green, dummy 100
    /// red. For checking a port's placement and long axis against a vanilla model of the same class.</summary>
    static int Render(string png, List<string> files)
    {
        const int P = 300;   // panel pixels; --scale N pixels per metre (default 120: panel = 2.5 m; 800 for hand-sized catalysts)
        float Scale = float.Parse(Program.Paths.GetValueOrDefault("scale", "120"), System.Globalization.CultureInfo.InvariantCulture);
        var img = new Lordran.Tools.Textures.Image(P * 3, P * files.Count);
        for (int i = 0; i < img.Pixels.Length; i++) img.Pixels[i] = new Lordran.Tools.Textures.Rgba(24, 24, 28, 255);
        for (int row = 0; row < files.Count; row++)
        {
            var bnd = BND4.Read(files[row]);
            var fl = FLVER2.Read(bnd.Files.First(x => x.Name.EndsWith(".flv", StringComparison.OrdinalIgnoreCase) || x.Name.EndsWith(".flver", StringComparison.OrdinalIgnoreCase)).Bytes);
            // view v: (right, up, depth toward viewer) from model space
            Func<Vector3, Vector3>[] views = [p => new(p.X, p.Y, -p.Z), p => new(p.Z, p.Y, p.X), p => new(p.X, -p.Z, p.Y)];
            for (int v = 0; v < 3; v++)
            {
                int ox = v * P + P / 2, oy = row * P + P / 2;
                var depth = new float[P * P]; Array.Fill(depth, float.MinValue);
                void Px(int x, int y, Lordran.Tools.Textures.Rgba c) { if (x >= v * P && x < (v + 1) * P && y >= row * P && y < (row + 1) * P) img[x, y] = c; }
                for (int g = -12; g <= 12; g++)
                    for (int k = -P / 2; k < P / 2; k++)
                    {
                        byte s = (byte)(g == 0 ? 70 : 40);
                        Px(ox + (int)(g * 0.1f * Scale), oy + k, new(s, s, s, 255)); Px(ox + k, oy - (int)(g * 0.1f * Scale), new(s, s, s, 255));
                    }
                foreach (var m in fl.Meshes)
                {
                    var fs = m.FaceSets.FirstOrDefault(); if (fs == null) continue;
                    var idx = fs.Triangulate(allowPrimitiveRestarts: true, includeDegenerateFaces: false);
                    for (int t = 0; t + 2 < idx.Count; t += 3)
                    {
                        var a = m.Vertices[idx[t]]; var b = m.Vertices[idx[t + 1]]; var c = m.Vertices[idx[t + 2]];
                        Vector3 A = views[v](a.Position), B = views[v](b.Position), C = views[v](c.Position);
                        var n = Vector3.Normalize(Vector3.Cross(B - A, C - A)); float lit = 0.25f + 0.75f * Math.Abs(n.Z);
                        float ax = ox + A.X * Scale, ay = oy - A.Y * Scale, bx = ox + B.X * Scale, by = oy - B.Y * Scale, cx = ox + C.X * Scale, cy = oy - C.Y * Scale;
                        int x0 = (int)Math.Max(v * P, Math.Floor(Math.Min(ax, Math.Min(bx, cx)))), x1 = (int)Math.Min((v + 1) * P - 1, Math.Ceiling(Math.Max(ax, Math.Max(bx, cx))));
                        int y0 = (int)Math.Max(row * P, Math.Floor(Math.Min(ay, Math.Min(by, cy)))), y1 = (int)Math.Min((row + 1) * P - 1, Math.Ceiling(Math.Max(ay, Math.Max(by, cy))));
                        float area = (bx - ax) * (cy - ay) - (by - ay) * (cx - ax); if (Math.Abs(area) < 1e-6f) continue;
                        for (int y = y0; y <= y1; y++)
                            for (int x = x0; x <= x1; x++)
                            {
                                float w0 = ((bx - x) * (cy - y) - (by - y) * (cx - x)) / area, w1 = ((cx - x) * (ay - y) - (cy - y) * (ax - x)) / area, w2 = 1 - w0 - w1;
                                if (w0 < 0 || w1 < 0 || w2 < 0) continue;
                                float z = w0 * A.Z + w1 * B.Z + w2 * C.Z; int di = (y - row * P) * P + (x - v * P);
                                if (z <= depth[di]) continue; depth[di] = z;
                                byte s = (byte)(40 + 200 * lit); img[x, y] = new(s, (byte)(s * 0.9f), (byte)(s * 0.75f), 255);
                            }
                    }
                }
                void Cross(Vector3 p, Lordran.Tools.Textures.Rgba col) { var q = views[v](p); int x = ox + (int)(q.X * Scale), y = oy - (int)(q.Y * Scale); for (int k = -5; k <= 5; k++) { Px(x + k, y, col); Px(x, y + k, col); } }
                Cross(Vector3.Zero, new(255, 255, 255, 255));
                foreach (var d in fl.Dummies.Where(d => d.ReferenceID is 2 or 100))
                    Cross(d.Position, d.ReferenceID == 2 ? new(60, 220, 60, 255) : new(230, 50, 50, 255));
            }
        }
        Lordran.Tools.Textures.Png.Save(img, png);
        Console.WriteLine($"render: {files.Count} models x 3 views -> {png} (rows: {string.Join(", ", files.Select(Path.GetFileName))})");
        return 0;
    }

    static bool Near(Matrix4x4 a, Matrix4x4 b)
    {
        for (int i = 0; i < 4; i++) for (int j = 0; j < 4; j++) if (Math.Abs(a[i, j] - b[i, j]) > 1e-4f) return false;
        return true;
    }

    static string V(Vector3 v) => FormattableString.Invariant($"({v.X:0.###},{v.Y:0.###},{v.Z:0.###})");
}

using System.Numerics;
namespace BonfireHavok;
public static class ProbeLinks
{
    public static void Run(string data)
    {
        var unl = new List<(float Len, float Angle, float Fd)>(); var lnk = new List<(float Len, float Angle, float Fd)>();
        long linked = 0, linkedSamePair = 0, linkedOther = 0, unlinkedPairable = 0, unlinkedPairableNonManifold = 0, otherCollinear = 0;
        var examples = new List<string>();
        foreach (string mapDir in Directory.GetDirectories(System.IO.Path.Combine(data, "map"), "m??_??_??_??").Order())
        {
            string nvm = System.IO.Path.Combine(mapDir, $"{System.IO.Path.GetFileName(mapDir)}.nvmhktbnd.dcx");
            if (!File.Exists(nvm)) continue;
            foreach (var f in SoulsFormats.BND4.Read(nvm).Files)
            {
                var raw = f.Bytes;
                var m = NavMesh.Get(Program.Read((SoulsFormats.DCX.Is(raw) ? SoulsFormats.DCX.Decompress(raw) : raw).ToArray())).Mesh;
                var byPair = m.m_edges.Select((e, i) => (e, i)).GroupBy(x => (x.e.m_a, x.e.m_b)).ToDictionary(g => g.Key, g => g.Select(x => x.i).ToList());
                for (int i = 0; i < m.m_edges.Count; i++)
                {
                    var e = m.m_edges[i];
                    if (e.m_oppositeEdge != uint.MaxValue)
                    {
                        linked++;
                        var o = m.m_edges[(int)e.m_oppositeEdge];
                        if (o.m_a == e.m_b && o.m_b == e.m_a) { linkedSamePair++; if (linkedSamePair % 50 == 0) Stat(m, i, (int)e.m_oppositeEdge, lnk); }
                        else
                        {
                            linkedOther++;
                            Vector3 a = NavMesh.V3(m.m_vertices[e.m_a]), b = NavMesh.V3(m.m_vertices[e.m_b]), c = NavMesh.V3(m.m_vertices[o.m_a]), d = NavMesh.V3(m.m_vertices[o.m_b]);
                            float dist = MathF.Max(PtLine(c, a, b), PtLine(d, a, b));
                            if (dist < 0.01f) otherCollinear++;
                            if (examples.Count < 6) examples.Add($"{System.IO.Path.GetFileName(f.Name)} edge {i} {e.m_a}-{e.m_b} {a}->{b} linked to {o.m_a}-{o.m_b} {c}->{d} offLine {dist:F4}");
                        }
                    }
                    else if (byPair.TryGetValue((e.m_b, e.m_a), out var rev))
                    {
                        unlinkedPairable++;
                        Stat(m, i, rev[0], unl);
                        if (rev.Count > 1 || byPair[(e.m_a, e.m_b)].Count > 1) unlinkedPairableNonManifold++;
                    }
                }
            }
        }
        Console.WriteLine($"linked {linked:N0}: same index pair {linkedSamePair:N0}, other {linkedOther:N0} (of which collinear within 1 cm: {otherCollinear:N0})");
        Console.WriteLine($"unlinked edges whose reverse pair exists: {unlinkedPairable:N0} (non-manifold {unlinkedPairableNonManifold:N0})");
        foreach (var x in examples) Console.WriteLine("  " + x);
        void Show(string n, List<(float Len, float Angle, float Fd)> l)
        {
            Console.WriteLine($"{n} n={l.Count}: len p10/50/90 {Q(l.Select(x => x.Len), .1)}/{Q(l.Select(x => x.Len), .5)}/{Q(l.Select(x => x.Len), .9)}; dihedral p10/50/90 {Q(l.Select(x => x.Angle), .1)}/{Q(l.Select(x => x.Angle), .5)}/{Q(l.Select(x => x.Angle), .9)}; faceData differs {l.Count(x => x.Fd != 0) * 100f / Math.Max(1, l.Count):F1}%");
        }
        Show("linked  ", lnk); Show("unlinked", unl);
    }
    static string Q(IEnumerable<float> v, double q) { var s = v.OrderBy(x => x).ToList(); return s.Count == 0 ? "-" : s[(int)(q * (s.Count - 1))].ToString("F2"); }
    static void Stat(HKX2.hkaiNavMesh m, int e, int o, List<(float, float, float)> into)
    {
        int Face(int edge) { for (int f = 0; f < m.m_faces.Count; f++) if (edge >= m.m_faces[f].m_startEdgeIndex && edge < m.m_faces[f].m_startEdgeIndex + m.m_faces[f].m_numEdges) return f; return -1; }
        Vector3 N(int f) { var fc = m.m_faces[f]; var p = Enumerable.Range(fc.m_startEdgeIndex, fc.m_numEdges).Select(x => NavMesh.V3(m.m_vertices[m.m_edges[x].m_a])).ToArray(); var n = Vector3.Zero; for (int k = 0; k < p.Length; k++) n += Vector3.Cross(p[k], p[(k + 1) % p.Length]); return Vector3.Normalize(n); }
        int fa = Face(e), fb = Face(o);
        var ed = m.m_edges[e];
        float len = Vector3.Distance(NavMesh.V3(m.m_vertices[ed.m_a]), NavMesh.V3(m.m_vertices[ed.m_b]));
        float ang = MathF.Acos(Math.Clamp(Vector3.Dot(N(fa), N(fb)), -1, 1)) * 180 / MathF.PI;
        into.Add((len, ang, m.m_faceData[fa] != m.m_faceData[fb] ? 1 : 0));
    }
    static float PtLine(Vector3 p, Vector3 a, Vector3 b) { var ab = b - a; float t = Vector3.Dot(p - a, ab) / Math.Max(ab.LengthSquared(), 1e-12f); return Vector3.Distance(p, a + ab * t); }
}

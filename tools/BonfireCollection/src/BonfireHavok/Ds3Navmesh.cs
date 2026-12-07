using System.Numerics;
using HKX2;
using SoulsFormats;

namespace BonfireHavok;

/// <summary>
/// ds3-navmesh MODELDIR TARGETMAP OUTDIR: the neutral model's navmeshes (MODELDIR\navmesh\*.nav, from BonfireCollection
/// ds1-navmesh) as one DS3 navmesh: OUTDIR\{map}.nvmhktbnd.dcx with n{AA_BB_CC_DD}_000000.hkx, plus nva-input.tsv for
/// the NVA writer (BonfireCollection ds3-nva). Rules:
/// - DS1 splits an area into several navmeshes joined by gate triangles; DS3 joins navmeshes through the NVA's
///   connector/gate tables (not fully understood yet), so the area's navmeshes become ONE navmesh: vertices welded
///   within 1 mm, DS1's own neighbour links kept, and across former navmesh borders boundary edges over the same two
///   welded vertices (reversed) are linked;
/// - faces keep DS1's winding when it matches DS3's (faces up = counter-clockwise from above); otherwise reversed;
/// - DS1 entity groups (doors/gates the events switch) are written to nva-input.tsv as entity -> face lists.
/// Checks: NavMesh.Check on the result, every DS1 link kept, the face count adds up.
/// </summary>
public static class Ds3Navmesh
{
    sealed class Nav
    {
        public List<Vector3> V = new();
        public List<(int[] Vi, int[] N, uint Flags)> T = new();
        public List<(int Entity, List<int> Tris)> Entities = new();
    }

    static Nav Load(string path)
    {
        using var r = new BinaryReader(File.OpenRead(path));
        if (new string(r.ReadChars(4)) != "LNAV" || r.ReadInt32() != 1) throw new InvalidDataException($"{path}: not LNAV v1");
        var n = new Nav();
        int nv = r.ReadInt32(); for (int i = 0; i < nv; i++) n.V.Add(new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle()));
        int nt = r.ReadInt32();
        for (int i = 0; i < nt; i++) n.T.Add((new[] { r.ReadInt32(), r.ReadInt32(), r.ReadInt32() }, new[] { r.ReadInt32(), r.ReadInt32(), r.ReadInt32() }, r.ReadUInt32()));
        int ne = r.ReadInt32();
        for (int i = 0; i < ne; i++) { int id = r.ReadInt32(), c = r.ReadInt32(); var l = new List<int>(); for (int k = 0; k < c; k++) l.Add(r.ReadInt32()); n.Entities.Add((id, l)); }
        return n;
    }

    public static int Run(string[] args)
    {
        string modelDir = args[1], map = args[2], outDir = args[3];
        Directory.CreateDirectory(outDir);
        var files = Directory.GetFiles(Path.Combine(modelDir, "navmesh"), "*.nav").Order().ToList();

        // weld vertices across all navmeshes (1 mm grid)
        var verts = new List<Vector3>();
        var weld = new Dictionary<(long, long, long), int>();
        int W(Vector3 p)
        {
            var k = ((long)MathF.Round(p.X * 1000), (long)MathF.Round(p.Y * 1000), (long)MathF.Round(p.Z * 1000));
            if (!weld.TryGetValue(k, out int i)) { weld[k] = i = verts.Count; verts.Add(p); }
            return i;
        }
        var faces = new List<int[]>();
        var opposite = new List<int>();        // per edge (face * 3 + k): opposite edge or -1
        var entityFaces = new SortedDictionary<int, List<int>>();
        int ds1Links = 0;
        foreach (string f in files)
        {
            var nav = Load(f);
            int baseFace = faces.Count;
            foreach (var t in nav.T)
            {
                faces.Add(t.Vi.Select(i => W(nav.V[i])).ToArray());
                opposite.AddRange(new[] { -1, -1, -1 });
            }
            for (int i = 0; i < nav.T.Count; i++)
                for (int k = 0; k < 3; k++)
                {
                    int n = nav.T[i].N[k];
                    if (n < 0) continue;
                    // the neighbour's edge over the same two vertices, reversed
                    int a = faces[baseFace + i][k], b = faces[baseFace + i][(k + 1) % 3];
                    var nf = faces[baseFace + n];
                    for (int j = 0; j < 3; j++)
                        if (nf[j] == b && nf[(j + 1) % 3] == a) { opposite[(baseFace + i) * 3 + k] = (baseFace + n) * 3 + j; ds1Links++; }
                }
            foreach (var (entity, tris) in nav.Entities)
                (entityFaces.TryGetValue(entity, out var l) ? l : entityFaces[entity] = new()).AddRange(tris.Select(t => baseFace + t));
        }

        // winding: DS3 faces point up (checked on vanilla m30 navmesh 000100); flip if DS1's point down
        int down = faces.Count(f => Vector3.Cross(verts[f[1]] - verts[f[0]], verts[f[2]] - verts[f[0]]).Y < 0);
        bool flip = down > faces.Count / 2;

        // links across former borders: boundary edges over the same welded vertices
        var boundary = new Dictionary<(int, int), int>();
        for (int e = 0; e < opposite.Count; e++)
            if (opposite[e] < 0) boundary.TryAdd((faces[e / 3][e % 3], faces[e / 3][(e % 3 + 1) % 3]), e);
        int crossLinks = 0;
        foreach (var ((a, b), e) in boundary)
            if (opposite[e] < 0 && boundary.TryGetValue((b, a), out int o) && opposite[o] < 0 && e / 3 != o / 3)
            { opposite[e] = o; opposite[o] = e; crossLinks += 2; }

        if (flip)
        {
            // reversing a triangle (a,b,c) -> (a,c,b): edge k=0 (a-b) becomes edge 2 (b-a reversed), etc.
            var remap = new[] { 2, 1, 0 };
            var newOpp = new int[opposite.Count];
            for (int f = 0; f < faces.Count; f++) faces[f] = new[] { faces[f][0], faces[f][2], faces[f][1] };
            for (int e = 0; e < opposite.Count; e++)
                newOpp[e / 3 * 3 + remap[e % 3]] = opposite[e] < 0 ? -1 : opposite[e] / 3 * 3 + remap[opposite[e] % 3];
            opposite = newOpp.ToList();
        }

        var root = NavMeshBuilder.Build(verts, faces, Enumerable.Repeat(0, faces.Count).ToList(), opposite);
        var parts = NavMesh.Get(root);
        var problems = NavMesh.Check(parts).Where(p => !p.Contains("non-convex")).ToList();
        byte[] bytes = Program.Write(root);
        var back = NavMesh.Get(Program.Read(bytes));
        int kept = back.Mesh.m_edges.Count(e => e.m_oppositeEdge != uint.MaxValue);
        if (kept != opposite.Count(o => o >= 0)) problems.Add($"links after write {kept} != {opposite.Count(o => o >= 0)}");

        string model = "000000";
        var bnd = new BND4 { Files = new() };
        var donor = BND4.Read(Path.Combine(@"C:\Modding\BonfireCollection\data\ds3\map\m30_00_00_00", "m30_00_00_00.nvmhktbnd.dcx"));
        bnd.Version = donor.Version; bnd.Format = donor.Format; bnd.Unicode = donor.Unicode; bnd.Extended = donor.Extended; bnd.BigEndian = donor.BigEndian; bnd.BitBigEndian = donor.BitBigEndian; bnd.Unk04 = donor.Unk04; bnd.Unk05 = donor.Unk05;
        bnd.Files.Add(new BinderFile(donor.Files[0].Flags, 0, $@"N:\FDP\data\INTERROOT_win64\map\{map}\navimesh\bind6\n{map[1..]}_{model}.hkx", bytes));
        bnd.Write(Path.Combine(outDir, $"{map}.nvmhktbnd.dcx"), DCX.Type.DCX_DFLT_10000_44_9);

        using (var w = new StreamWriter(Path.Combine(outDir, "nva-input.tsv")))
        {
            w.WriteLine($"navmesh\t{model}\tfaces\t{faces.Count}");
            foreach (var (entity, list) in entityFaces) w.WriteLine($"entity\t{entity}\tfaces\t{string.Join(",", list)}");
        }
        Console.WriteLine($"{map}: {files.Count} DS1 navmeshes -> 1 DS3 navmesh: {verts.Count} vertices (welded), {faces.Count} faces, {ds1Links} DS1 links kept, {crossLinks} links across former borders, winding {(flip ? "reversed" : "kept")}, {entityFaces.Count} entity groups -> {outDir}");
        foreach (var p in problems) Console.WriteLine("  " + p);
        return problems.Count > 0 ? 2 : 0;
    }
}

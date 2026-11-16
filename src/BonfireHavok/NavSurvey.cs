using SoulsFormats;

namespace BonfireHavok;

/// <summary>navmesh-check [--data DIR]: runs NavMesh.Check on every vanilla navmesh and prints totals.</summary>
public static class NavSurvey
{
    public static int Run(string[] args)
    {
        string data = args.Length > 2 && args[1] == "--data" ? args[2] : @"C:\Modding\BonfireCollection\data\ds3";
        int files = 0, bad = 0; long faces = 0, edges = 0, boundary = 0;
        var problems = new List<string>();
        var maxFaces = 0; var edgeCounts = new SortedDictionary<int, int>();
        foreach (string mapDir in Directory.GetDirectories(Path.Combine(data, "map"), "m??_??_??_??").Order())
        {
            string nvm = Path.Combine(mapDir, $"{Path.GetFileName(mapDir)}.nvmhktbnd.dcx");
            if (!File.Exists(nvm)) continue;
            foreach (var f in BND4.Read(nvm).Files)
            {
                files++;
                var raw = f.Bytes;
                var p = NavMesh.Get(Program.Read((DCX.Is(raw) ? DCX.Decompress(raw) : raw).ToArray()));
                faces += p.Mesh.m_faces.Count; edges += p.Mesh.m_edges.Count;
                boundary += p.Mesh.m_edges.Count(e => e.m_oppositeEdge == uint.MaxValue);
                maxFaces = Math.Max(maxFaces, p.Mesh.m_faces.Count);
                foreach (var fc in p.Mesh.m_faces) edgeCounts[fc.m_numEdges] = edgeCounts.GetValueOrDefault(fc.m_numEdges) + 1;
                var pr = NavMesh.Check(p);
                if (pr.Count > 0) { bad++; if (problems.Count < 12) problems.Add($"{Path.GetFileName(f.Name)}: {string.Join("; ", pr)}"); }
            }
        }
        Console.WriteLine($"navmeshes {files}, faces {faces:N0}, edges {edges:N0} ({boundary:N0} boundary), largest {maxFaces} faces, files with problems {bad}");
        Console.WriteLine("face sizes: " + string.Join(" ", edgeCounts.Select(e => $"{e.Key}:{e.Value}")));
        foreach (var p in problems) Console.WriteLine("  " + p);
        return bad > 0 ? 2 : 0;
    }
}

using System.Numerics;
using SoulsFormats;

namespace BonfireCollection.Commands;

/// <summary>
/// ds3-nva TARGETMAP BUILDDIR [--offset X Y Z]: the map's NVA from BUILDDIR\nva-input.tsv (written by BonfireHavok
/// ds3-navmesh). What we know of DS3's NVA (from vanilla, bc nva-probe): one navmesh entry per navmesh model (NameID =
/// AA*10^7 + BB*10^5 + model; position = the MSB part's; "VertexCount" is the FACE count and Unk38 the running face
/// offset), Entries1 = one entry per face (0 in all of m30), Entries2 = groups of (face, entity) references (door/gate
/// faces), connectors = (main face, main edge, target face, target edge) between navmeshes with gate map nodes at the
/// shared edges' midpoints. Our areas are one navmesh, so no connectors or map nodes are needed.
/// Entity IDs follow the ID plan: DS1 AABxxxx -> DS3 TTUxxxx (7 digits, MapIds.Entity).
/// Checks: the SoulsFormats writer round-trips vanilla m30's NVA; ours reads back with the same counts.
/// </summary>
public static class Ds3Nva
{
    public static int Ds3Entity(int ds1, int area, int block) => ds1 < 0 ? ds1 : area * 100000 + block * 10000 + ds1 % 10000;

    public static int Run(string[] args)
    {
        string map = args[1], dir = args[2];
        var offset = new Vector3(0, 0, 0);
        for (int i = 3; i < args.Length; i++)
            if (args[i] == "--offset") offset = new Vector3(float.Parse(args[++i]), float.Parse(args[++i]), float.Parse(args[++i]));
        string ds1Map = map; map = MapIds.Target(ds1Map);
        int area = int.Parse(map[1..3]), block = int.Parse(map[4..6]);
        var problems = new List<string>();

        // writer check on vanilla
        var vanilla = NVA.Read(Path.Combine(Program.DataDir, "map", "m30_00_00_00", "m30_00_00_00.nva.dcx"));
        var again = NVA.Read(vanilla.Write());
        if (again.Navmeshes.Count != vanilla.Navmeshes.Count || again.Entries1.Count != vanilla.Entries1.Count || again.Connectors.Count != vanilla.Connectors.Count
            || again.Navmeshes.Sum(n => n.MapNodes.Count) != vanilla.Navmeshes.Sum(n => n.MapNodes.Count))
            problems.Add("SoulsFormats NVA writer does not round-trip vanilla m30");

        var nva = new NVA { Version = vanilla.Version };
        nva.Navmeshes = new NVA.NavmeshSection(vanilla.Navmeshes.Version);
        int faceOffset = 0, groups = 0;
        foreach (var row in File.ReadLines(Path.Combine(dir, "nva-input.tsv")).Select(l => l.Split('\t')))
        {
            if (row[0] == "navmesh")
            {
                int model = int.Parse(row[1]), faces = int.Parse(row[3]);
                nva.Navmeshes.Add(new NVA.Navmesh
                {
                    Position = offset, Rotation = Vector3.Zero, Scale = Vector3.One,
                    NameID = area * 10000000 + block * 100000 + model, ModelID = model, Unk38 = faceOffset, VertexCount = faces,
                    NameReferenceIDs = new(), MapNodes = new(), Unk4C = false,
                });
                for (int f = 0; f < faces; f++) nva.Entries1.Add(new NVA.Entry1 { Unk00 = 0 });
                faceOffset += faces;
            }
            else if (row[0] == "entity")
            {
                int entity = MapIds.Entity(int.Parse(row[1]), ds1Map);
                var e2 = new NVA.Entry2 { Unk00 = groups++, Unk08 = -1, References = new() };
                foreach (int face in row[3].Split(',').Select(int.Parse)) e2.References.Add(new NVA.Entry2.Reference { UnkIndex = face, NameID = entity });
                nva.Entries2.Add(e2);
            }
        }
        string outPath = Path.Combine(dir, $"{map}.nva.dcx");
        nva.Write(outPath, new DCX.DcxDfltCompressionInfo(DCX.DfltCompressionPreset.DCX_DFLT_10000_44_9));
        var back = NVA.Read(outPath);
        if (back.Navmeshes.Count != nva.Navmeshes.Count || back.Entries1.Count != faceOffset || back.Entries2.Count != groups) problems.Add("our NVA doesn't read back");
        Console.WriteLine($"{map}.nva: {nva.Navmeshes.Count} navmesh(es), {faceOffset} face entries, {groups} entity groups -> {outPath}");
        foreach (var p in problems) Console.WriteLine("  " + p);
        return problems.Count > 0 ? 2 : 0;
    }
}

using System.Numerics;
using HKX2;
using SoulsFormats;

namespace BonfireHavok;

/// <summary>
/// ds3-collision MODELDIR TARGETMAP OUTDIR: the neutral model's collision (MODELDIR\collision\{h,l}\*.tri, written by
/// BonfireCollection ds1-collision) as DS3 map collision: {h,l}AA_BB_CC_DD.hkxbhd/.hkxbdt with one
/// hAA_BB_CC_DD_NNNNNN.hkx.dcx per model. Rules:
/// - model names: DS1 hXXXXBY -> DS3 hXXXX0Y (ID plan; the MSB writer uses the same rule);
/// - hit materials: DS1 HitMtrlParam -> DS3 HitMtrlParam (Rules in <see cref="Material"/>; same ids for 25 of 30, the
///   hundreds digit is the variant and is kept);
/// - each file is a vanilla DS3 collision file's object graph (scene, system, material/motion tables) with our bodies
///   (<see cref="CollisionBuilder.BuildParts"/>; a mesh too big for one body becomes several bodies of the same name);
/// - every written file reads back with HKX2, decodes, and its trees check (StaticTree.Check).
/// </summary>
public static class Ds3Collision
{
    /// <summary>DS1 HitMtrlParam -> DS3 (by name; Smithbox row names): 7 Gaps -> 2 Stone, 17 Roof Tiles -> 16,
    /// 27 Lava -> 7 Fire, 34 wood (material) -> 4 Wood, 40 mud SFX -> 9 Swamp; the rest keep their id.</summary>
    public static int Material(int ds1)
    {
        int variant = ds1 / 100 * 100, m = ds1 % 100;
        int ds3 = m switch { 7 => 2, 17 => 16, 27 => 7, 34 => 4, 40 => 9, _ => m };
        return variant + ds3;
    }

    public static string ModelName(string ds1File)
    {
        // h0001B1A18 -> h000101
        string n = ds1File.Split('A')[0];
        // DS2 collision files are hAA_BBBB (Majula h01_0100) -> h01BBBB-style 6 digits: h010100
        if (n.Length == 8 && n[3] == '_' && n[1..3].All(char.IsDigit) && n[4..].All(char.IsDigit)) return $"{n[0]}{n[1..3]}{n[4..]}";
        return n.Length == 7 && n[5] == 'B' ? $"{n[0]}{n[1..5]}0{n[6]}" : n;
    }

    /// <summary>The k-th placement of a collision model: h001702 -> h001702, h001712, h001722 ... (5th digit).</summary>
    public static string InstanceName(string model, int k) => k == 0 ? model : model[..5] + (char)('0' + k) + model[6..];

    public static int Run(string[] args)
    {
        string modelDir = args[1], map = args[2], outDir = args[3];
        // --offset X Y Z: the DS1 collision parts' MSB position, baked into the vertices (bodies stay at the origin, as
        // in vanilla). Vanilla DS3 collision parts all sit at the origin, so ds3-msb writes ours there too.
        var offset = Vector3.Zero;
        int problemsPre = 0;
        bool ds3Materials = args.Contains("--ds3-materials");   // the .tri files already hold DS3 HitMtrlParam ids (bc ds2-collision)
        for (int i = 4; i < args.Length; i++)
            if (args[i] == "--offset") offset = new Vector3(float.Parse(args[++i]), float.Parse(args[++i]), float.Parse(args[++i]));
        // --msb DS1.msb: per-part placement instead. Every distinct position a DS1 collision model is placed at becomes
        // its own DS3 model with that position baked in (InstanceName: hXXXX0Y, then hXXXX1Y, hXXXX2Y...); ds3-msb
        // applies the same rule to name each part's model. Rotated parts are refused (none in Asylum/Firelink).
        Dictionary<string, List<Vector3>>? placements = null;
        for (int i = 4; i < args.Length; i++)
            if (args[i] == "--msb")
            {
                placements = new();
                foreach (var p in MSB1.Read(args[++i]).Parts.Collisions)
                {
                    if (p.Rotation.Length() > 1e-3f) { Console.WriteLine($"  {p.Name}: rotated collision part not supported"); problemsPre++; }
                    var list = placements.TryGetValue(p.ModelName, out var l) ? l : placements[p.ModelName] = new();
                    if (!list.Any(x => Vector3.Distance(x, p.Position) < 1e-3f)) list.Add(p.Position);
                }
            }
        string data = @"C:\Modding\BonfireCollection\data\ds3\map";
        Directory.CreateDirectory(outDir);
        var templateBytes = BXF4.Read(Path.Combine(data, "m30_00_00_00", "h30_00_00_00.hkxbhd"), Path.Combine(data, "m30_00_00_00", "h30_00_00_00.hkxbdt")).Files[0].Bytes.ToArray();
        templateBytes = (DCX.Is(templateBytes) ? DCX.Decompress(templateBytes) : templateBytes).ToArray();
        int problems = problemsPre;

        foreach (string kind in new[] { "h", "l" })
        {
            string dir = Path.Combine(modelDir, "collision", kind);
            if (!Directory.Exists(dir)) continue;
            var bxf = new BXF4 { Files = new() };
            var templateBxf = BXF4.Read(Path.Combine(data, "m30_00_00_00", $"{kind}30_00_00_00.hkxbhd"), Path.Combine(data, "m30_00_00_00", $"{kind}30_00_00_00.hkxbdt"));
            CopyHeader(templateBxf, bxf);
            templateBytes = templateBxf.Files[0].Bytes.ToArray();     // l files from an l template (its own body/filter setup)
            templateBytes = (DCX.Is(templateBytes) ? DCX.Decompress(templateBytes) : templateBytes).ToArray();
            int id = 0, tris = 0, parts = 0;
            var jobs = new List<(string Path, string Model, Vector3 Offset)>();
            foreach (string path in Directory.GetFiles(dir, "*.tri").Order())
            {
                string ds1 = Path.GetFileNameWithoutExtension(path).Split('A')[0];   // h0017B2
                string baseModel = kind + ModelName(ds1)[1..];
                if (placements != null && placements.TryGetValue("h" + ds1[1..], out var at))
                    for (int k = 0; k < at.Count; k++) jobs.Add((path, InstanceName(baseModel, k), at[k]));
                else jobs.Add((path, baseModel, offset));
            }
            foreach (var (path, model, at) in jobs)
            {
                var src = TriFile.Read(path).Select(t => new CollisionBuilder.SourceTri(t.A + at, t.B + at, t.C + at, ds3Materials ? t.Material : Material(t.Material))).ToList();
                if (src.Count == 0) { Console.WriteLine($"  {model}: empty, skipped"); continue; }
                var shapes = CollisionBuilder.BuildParts(src);
                parts += shapes.Count; tris += src.Count;

                var root = (hkRootLevelContainer)Program.Read(templateBytes);
                var system = ((hknpPhysicsSceneData)root.m_namedVariants[0].m_variant).m_systemDatas[0];
                var bodyTemplate = system.m_bodyCinfos[0];
                system.m_bodyCinfos = shapes.Select(s =>
                {
                    var body = CloneBody(bodyTemplate);
                    body.m_shape = s;
                    body.m_name = model;
                    body.m_position = new Vector4(0, 0, 0, 1);
                    body.m_orientation = Quaternion.Identity;
                    return body;
                }).ToList();
                // the system also lists its shapes in m_referencedObjects: without this every file carried the template's
                // own m30 shape (2.5 MB) as a second, stray shape
                system.m_referencedObjects = shapes.Cast<hkReferencedObject>().ToList();
                system.m_name = model;
                byte[] bytes = Program.Write(root);

                // check: reads back, decodes, trees consistent
                var back = (hkRootLevelContainer)Program.Read(bytes);
                foreach (var (_, _, _, shape) in CompressedMesh.Shapes(back))
                {
                    var chk = StaticTree.Check(shape.m_data, CompressedMesh.Decode(shape.m_data));
                    if (chk.LeafBad + chk.BoxBad + chk.PrimBad > 0) { problems++; Console.WriteLine($"  {model}: tree check {chk}"); }
                }
                string number = model[1..];
                bxf.Files.Add(new BinderFile(Binder.FileFlags.Flag1, id++, $@"{map}\{kind}{map[1..]}_{number}.hkx.dcx",
                    DCX.Compress(bytes, DCX.Type.DCX_DFLT_10000_44_9).ToArray()));
            }
            string bhd = Path.Combine(outDir, $"{kind}{map[1..]}.hkxbhd");
            bxf.Write(bhd, Path.ChangeExtension(bhd, ".hkxbdt"));
            Console.WriteLine($"{kind}{map[1..]}: {bxf.Files.Count} models, {parts} bodies, {tris:N0} triangles -> {bhd}");
        }
        return problems > 0 ? 2 : 0;
    }

    static hknpBodyCinfo CloneBody(hknpBodyCinfo t) => new()
    {
        m_shape = t.m_shape, m_reservedBodyId = t.m_reservedBodyId, m_motionId = t.m_motionId, m_qualityId = t.m_qualityId,
        m_materialId = t.m_materialId, m_collisionFilterInfo = t.m_collisionFilterInfo, m_flags = t.m_flags,
        m_collisionLookAheadDistance = t.m_collisionLookAheadDistance, m_name = t.m_name, m_userData = t.m_userData,
        m_position = t.m_position, m_orientation = t.m_orientation, m_spuFlags = t.m_spuFlags, m_localFrame = t.m_localFrame,
    };

    static void CopyHeader(BXF4 from, BXF4 to)
    {
        to.Version = from.Version; to.Format = from.Format; to.BigEndian = from.BigEndian; to.BitBigEndian = from.BitBigEndian;
        to.Unicode = from.Unicode; to.Extended = from.Extended; to.Unk04 = from.Unk04; to.Unk05 = from.Unk05;
    }
}

/// <summary>Reader for the neutral model's LTRI collision files (see BonfireCollection.Model.TriFile).</summary>
public static class TriFile
{
    public readonly record struct Tri(Vector3 A, Vector3 B, Vector3 C, int Material);

    public static List<Tri> Read(string path)
    {
        using var r = new BinaryReader(File.OpenRead(path));
        if (new string(r.ReadChars(4)) != "LTRI" || r.ReadInt32() != 1) throw new InvalidDataException($"{path}: not an LTRI v1 file");
        int n = r.ReadInt32();
        var list = new List<Tri>(n);
        for (int i = 0; i < n; i++)
        {
            Vector3 V() => new(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
            list.Add(new Tri(V(), V(), V(), r.ReadInt32()));
        }
        return list;
    }
}

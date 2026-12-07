using System.Numerics;
using HKX2;
using SoulsFormats;

namespace BonfireHavok;

/// <summary>
/// ds3-objphysics MODELOBJDIR OBJDIR: adds physics (300/301 hkx) to the objbnds BonfireCollection ds1-objects wrote.
/// Each neutral body (MODELOBJDIR\o90NNNN\{300,301}.lbod) becomes a DS3 body with our proven compressed-mesh shape
/// (HKX2 can't carry DS3's convex polytopes: their hkRelArray data is lost), named as DS1 named it with the model
/// renamed (oNNNN -> o90NNNN), at DS1's body transform. The object graph around the bodies (scene, system, material,
/// motion tables) is a vanilla DS3 object physics file with a compressed-mesh body (found by scanning). Motion: DS1
/// fixed / keyframed bodies keep the template's motion; DS1 dynamic bodies (breakable pieces) become fixed for now.
/// Check: every body reads back with a decodable mesh and consistent trees.
/// </summary>
public static class Ds3ObjPhysics
{
    public static int Run(string[] args)
    {
        string modelDir = args[1], objDir = args[2];
        var template = FindTemplate();
        if (template == null) { Console.Error.WriteLine("no vanilla object physics file with a single compressed-mesh body found"); return 1; }
        int objects = 0, bodies = 0, problems = 0;
        foreach (string dir in Directory.GetDirectories(modelDir).Order())
        {
            string name = Path.GetFileName(dir);
            string bndPath = Path.Combine(objDir, $"{name}.objbnd.dcx");
            if (!File.Exists(bndPath)) continue;
            var bnd = BND4.Read(bndPath);
            foreach (string lbod in Directory.GetFiles(dir, "*.lbod").Order())
            {
                int id = int.Parse(Path.GetFileNameWithoutExtension(lbod));
                var src = Load(lbod);
                var root = (hkRootLevelContainer)Program.Read(template);
                var system = ((hknpPhysicsSceneData)root.m_namedVariants[0].m_variant).m_systemDatas[0];
                var proto = system.m_bodyCinfos[0];
                system.m_bodyCinfos = new();
                foreach (var b in src.Where(b => b.Tris.Count > 0))
                {
                    var shape = CollisionBuilder.Build(b.Tris.Select(t => new CollisionBuilder.SourceTri(t.A, t.B, t.C, t.Material)).ToList());
                    Matrix4x4.Decompose(b.Transform, out _, out var rot, out var pos);
                    system.m_bodyCinfos.Add(new hknpBodyCinfo
                    {
                        m_shape = shape, m_reservedBodyId = proto.m_reservedBodyId, m_motionId = proto.m_motionId, m_qualityId = proto.m_qualityId,
                        m_materialId = proto.m_materialId, m_collisionFilterInfo = proto.m_collisionFilterInfo, m_flags = proto.m_flags,
                        m_collisionLookAheadDistance = proto.m_collisionLookAheadDistance, m_name = Rename(b.Name), m_userData = proto.m_userData,
                        m_position = new Vector4(pos, 1), m_orientation = rot, m_spuFlags = proto.m_spuFlags, m_localFrame = proto.m_localFrame,
                    });
                    bodies++;
                }
                system.m_referencedObjects = system.m_bodyCinfos.Select(b => (hkReferencedObject)b.m_shape).ToList(); // not the template's shape
                system.m_name = name;
                byte[] bytes = Program.Write(root);
                foreach (var (_, _, _, s) in CompressedMesh.Shapes(Program.Read(bytes)))
                {
                    var chk = StaticTree.Check(s.m_data, CompressedMesh.Decode(s.m_data));
                    if (chk.LeafBad + chk.BoxBad + chk.PrimBad > 0) { problems++; Console.WriteLine($"  {name} {id}: tree check {chk}"); }
                }
                bnd.Files.RemoveAll(f => f.ID == id);
                bnd.Files.Add(new BinderFile(Binder.FileFlags.Flag1, id, $@"N:\FDP\data\INTERROOT_win64\obj\o90\{name}\{name}{(id == 301 ? "_1" : "")}.hkx", bytes));
            }
            bnd.Files.Sort((a, b) => a.ID.CompareTo(b.ID));
            bnd.Write(bndPath, DCX.Type.DCX_DFLT_10000_44_9);
            objects++;
        }
        Console.WriteLine($"{objects} objects, {bodies} bodies (compressed-mesh shapes) -> {objDir}");
        return problems > 0 ? 2 : 0;
    }

    static string Rename(string ds1Body) => ds1Body.Length >= 5 && ds1Body[0] == 'o' && char.IsDigit(ds1Body[1]) && (ds1Body.Length == 5 || !char.IsDigit(ds1Body[5])) ? "o90" + ds1Body[1..] : ds1Body;

    static byte[]? FindTemplate()
    {
        foreach (var path in Directory.GetFiles(@"C:\Modding\BonfireCollection\data\ds3\obj", "*.objbnd.dcx").Order())
            foreach (var f in BND4.Read(path).Files.Where(f => f.ID == 300))
            {
                var bytes = f.Bytes.ToArray();
                if (Program.Read(bytes) is hkRootLevelContainer r && r.m_namedVariants?.Count > 0 && r.m_namedVariants[0].m_variant is hknpPhysicsSceneData sc
                    && sc.m_systemDatas?.Count == 1 && sc.m_systemDatas[0].m_bodyCinfos?.Count == 1 && sc.m_systemDatas[0].m_bodyCinfos[0].m_shape is fsnpCustomParamCompressedMeshShape)
                    return bytes;
            }
        return null;
    }

    sealed record Body(string Name, int Motion, Matrix4x4 Transform, List<TriFile.Tri> Tris);

    static List<Body> Load(string path)
    {
        using var r = new BinaryReader(File.OpenRead(path));
        if (new string(r.ReadChars(4)) != "LBOD" || r.ReadInt32() != 1) throw new InvalidDataException($"{path}: not LBOD v1");
        int n = r.ReadInt32();
        var list = new List<Body>();
        for (int i = 0; i < n; i++)
        {
            string name = System.Text.Encoding.UTF8.GetString(r.ReadBytes(r.ReadUInt16()));
            int motion = r.ReadInt32();
            var f = new float[16]; for (int k = 0; k < 16; k++) f[k] = r.ReadSingle();
            var m = new Matrix4x4(f[0], f[1], f[2], f[3], f[4], f[5], f[6], f[7], f[8], f[9], f[10], f[11], f[12], f[13], f[14], f[15]);
            int nt = r.ReadInt32();
            var tris = new List<TriFile.Tri>(nt);
            for (int t = 0; t < nt; t++)
            {
                Vector3 V() => new(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                tris.Add(new TriFile.Tri(V(), V(), V(), r.ReadInt32()));
            }
            list.Add(new Body(name, motion, m, tris));
        }
        return list;
    }
}

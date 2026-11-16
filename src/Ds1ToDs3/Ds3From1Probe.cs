using SoulsFormats;
using static GearPort.Cells;

namespace GearPort.Ds1ToDs3;

/// <summary>
/// probe-ds3-from-ds1 WHAT [args]: diagnostics for the DS1R → DS3 direction (prints only).
/// <list type="bullet">
/// <item>msg: DS1 item.msgbnd file ids/names and DS3 msg FMG ids with entry counts.</item>
/// <item>fields GAME PARAM: field names (GAME = dsr | ds3).</item>
/// <item>rows GAME PARAM FROM TO [field...]: rows in a range with chosen fields and their row names.</item>
/// <item>ranges: id usage by million of the DS3 params this port writes, and the model ids used.</item>
/// <item>flver PATH [id]: nodes, dummies, meshes, materials, bounds of a parts binder's FLVER.</item>
/// </list>
/// </summary>
public static class Probe
{
    public static int Run(string[] a)
    {
        switch (a[1])
        {
            case "msg":
                foreach (var f in BND3.Read(Path.Combine(Ds3From1.Dsr, "msg", "item.msgbnd.dcx")).Files)
                    Console.WriteLine($"dsr {f.ID}\t{f.Name}\t{FMG.Read(f.Bytes).Entries.Count}");
                foreach (var f in BND4.Read(Program.Paths["ds3-msg"]).Files)
                    Console.WriteLine($"ds3 {f.ID}\t{f.Name}\t{FMG.Read(f.Bytes).Entries.Count}");
                return 0;
            case "fields":
            {
                var gp = a[2] == "dsr" ? Ds3From1.LoadDs1() : Ds3From1.LoadDs3();
                Console.WriteLine(string.Join(" ", gp[a[3]].AppliedParamdef.Fields.Select(f => $"{f.InternalName}:{f.DisplayType}")));
                return 0;
            }
            case "rows":
            {
                var gp = a[2] == "dsr" ? Ds3From1.LoadDs1() : Ds3From1.LoadDs3();
                int from = int.Parse(a[4]), to = int.Parse(a[5]);
                foreach (var r in gp[a[3]].Rows.Where(r => r.ID >= from && r.ID <= to))
                    Console.WriteLine($"{r.ID}\t{gp.RowName(a[3], r.ID)}\t" + string.Join("\t", a.Skip(6).Select(f => $"{f}={(Has(r, f) ? r.Cells.First(c => c.Def.InternalName == f).Value : "-")}")));
                return 0;
            }
            case "ranges":
            {
                var ds3 = Ds3From1.LoadDs3();
                foreach (string p in new[] { "EquipParamWeapon", "EquipParamProtector", "EquipParamGoods", "Magic", "Bullet", "AtkParam_Pc", "SpEffectParam", "BehaviorParam_PC", "ShopLineupParam", "ReinforceParamWeapon", "ReinforceParamProtector" })
                    if (ds3.Params.TryGetValue(p, out var pp))
                        Console.WriteLine($"{p} ({pp.Rows.Count}) by million: " + string.Join(" ", pp.Rows.GroupBy(r => r.ID / 1_000_000).OrderBy(g => g.Key).Select(g => $"{g.Key}M:{g.Count()}")));
                var wm = ds3["EquipParamWeapon"].Rows.Select(r => I(r, "equipModelId")).Distinct().Order().ToList();
                Console.WriteLine("weapon models by hundred: " + string.Join(" ", wm.GroupBy(m => m / 100).Select(g => $"{g.Key}:{g.Count()}")));
                var am = ds3["EquipParamProtector"].Rows.Select(r => I(r, "equipModelId")).Distinct().Order().ToList();
                Console.WriteLine("armour models by hundred: " + string.Join(" ", am.GroupBy(m => m / 100).Select(g => $"{g.Key}:{g.Count()}")));
                var shop = ds3["ShopLineupParam"].Rows.Where(r => r.ID is >= 110000 and <= 119899).Select(r => r.ID).ToList();
                Console.WriteLine($"Handmaid shop rows {shop.Count}: {shop.Min()}..{shop.Max()}, by thousand " + string.Join(" ", shop.GroupBy(i => i / 1000).Select(g => $"{g.Key}k:{g.Count()}")));
                return 0;
            }
            case "frames":
            {
                // frames DS1MODEL:DS3MODEL ...: bounding boxes of the same weapon in both games, compared as is and turned
                for (int i = 2; i < a.Length; i++)
                {
                    var p = a[i].Split(':');
                    var b1 = FLVER2.Read(BND3.Read(Path.Combine(Ds3From1.Dsr, "parts", $"WP_A_{int.Parse(p[0]):0000}.partsbnd.dcx")).Files.First(f => f.ID == 200 || f.Name.EndsWith(".flver")).Bytes);
                    var b3 = FLVER2.Read(BND4.Read(Path.Combine(Ds3From1.Ds3Parts, $"wp_a_{int.Parse(p[1]):0000}.partsbnd.dcx")).Files.First(f => f.ID == 200).Bytes);
                    (System.Numerics.Vector3, System.Numerics.Vector3) Box(FLVER2 f) => (f.Meshes.SelectMany(m => m.Vertices).Aggregate(new System.Numerics.Vector3(float.MaxValue), (x, v) => System.Numerics.Vector3.Min(x, v.Position)),
                                                                                    f.Meshes.SelectMany(m => m.Vertices).Aggregate(new System.Numerics.Vector3(float.MinValue), (x, v) => System.Numerics.Vector3.Max(x, v.Position)));
                    var (mn1, mx1) = Box(b1); var (mn3, mx3) = Box(b3);
                    float id = System.Numerics.Vector3.Distance(mn1, mn3) + System.Numerics.Vector3.Distance(mx1, mx3);
                    // GearPort's DS3→DS2 turn (x,y,z)→(-z,y,x) inverted: (x,y,z)→(z,y,-x)
                    var tmn = new System.Numerics.Vector3(Math.Min(mn1.Z, mx1.Z), mn1.Y, Math.Min(-mn1.X, -mx1.X)); var tmx = new System.Numerics.Vector3(Math.Max(mn1.Z, mx1.Z), mx1.Y, Math.Max(-mn1.X, -mx1.X));
                    float turned = System.Numerics.Vector3.Distance(tmn, mn3) + System.Numerics.Vector3.Distance(tmx, mx3);
                    Console.WriteLine($"{a[i]}\tDS1 {mn1:0.000}..{mx1:0.000}\tDS3 {mn3:0.000}..{mx3:0.000}\tidentity {id:0.0000}\tturned {turned:0.0000}\tdummies DS1 [{string.Join(",", b1.Dummies.Select(d => d.ReferenceID).Distinct().Order())}] DS3 [{string.Join(",", b3.Dummies.Select(d => d.ReferenceID).Distinct().Order())}]");
                }
                return 0;
            }
            case "extents":
            {
                // extents dsr|ds3 MODEL...: X/Z width of each weapon model (which axis the blade lies across)
                foreach (string m in a.Skip(3))
                {
                    string p = a[2] == "dsr" ? Path.Combine(Ds3From1.Dsr, "parts", $"WP_A_{int.Parse(m):0000}.partsbnd.dcx") : Path.Combine(Ds3From1.Ds3Parts, $"wp_a_{int.Parse(m):0000}.partsbnd.dcx");
                    if (!File.Exists(p)) continue;
                    IBinder b = BND4.IsRead(p, out BND4 b4) ? b4 : BND3.Read(p);
                    var f = FLVER2.Read(b.Files.First(x => x.ID == 200 || x.Name.EndsWith(".flver")).Bytes);
                    var vs = f.Meshes.SelectMany(x => x.Vertices).Select(v => v.Position).ToList();
                    if (vs.Count == 0) { Console.WriteLine($"{m}\tno mesh"); continue; }
                    float wx = vs.Max(v => v.X) - vs.Min(v => v.X), wz = vs.Max(v => v.Z) - vs.Min(v => v.Z), ly = vs.Max(v => v.Y) - vs.Min(v => v.Y);
                    Console.WriteLine($"{m}\tX {wx:0.000}\tZ {wz:0.000}\tY {ly:0.000}\t{(wx > wz ? "across X" : "across Z")}");
                }
                return 0;
            }
            case "texstats":
            {
                // texstats PATH...: per texture of a parts binder: format, size, mean and spread of R G B A (decoded top mip)
                foreach (string p in a.Skip(2))
                {
                    IBinder b = BND4.IsRead(p, out BND4 b4) ? b4 : BND3.Read(p);
                    foreach (var t in b.Files.Where(f => f.Name.EndsWith(".tpf", StringComparison.OrdinalIgnoreCase)).SelectMany(f => TPF.Read(f.Bytes).Textures))
                    {
                        try
                        {
                            var dds = Lordran.Tools.Textures.Dds.Read(t.Bytes);
                            var img = dds.DecodeTop();
                            double[] mean = new double[4], sq = new double[4];
                            foreach (var px in img.Pixels) { mean[0] += px.R; mean[1] += px.G; mean[2] += px.B; mean[3] += px.A; sq[0] += px.R * px.R; sq[1] += px.G * px.G; sq[2] += px.B * px.B; sq[3] += px.A * px.A; }
                            int n = img.Pixels.Length;
                            Console.WriteLine($"{Path.GetFileName(p)}\t{t.Name}\tfmt {t.Format}\t{dds.Format} {img.Width}x{img.Height} mips {dds.Mips.Count}\tmean " + string.Join(" ", Enumerable.Range(0, 4).Select(c => $"{mean[c] / n:0}±{Math.Sqrt(Math.Max(0, sq[c] / n - Math.Pow(mean[c] / n, 2))):0}")));
                        }
                        catch (Exception e) { Console.WriteLine($"{Path.GetFileName(p)}\t{t.Name}\tfmt {t.Format}\t{e.Message}"); }
                    }
                }
                return 0;
            }
            case "nodes":
            {
                // nodes PATH PATH...: node names (index:name<parent) of each binder's first FLVER, and whether they are a prefix of the first's
                var lists = a.Skip(2).Select(p =>
                {
                    IBinder b = BND4.IsRead(p, out BND4 b4) ? b4 : BND3.Read(p);
                    return FLVER2.Read(b.Files.First(x => x.Name.EndsWith(".flver", StringComparison.OrdinalIgnoreCase)).Bytes).Nodes;
                }).ToList();
                for (int i = 0; i < lists.Max(l => l.Count); i++)
                    Console.WriteLine($"{i}\t" + string.Join("\t", lists.Select(l => i < l.Count ? $"{l[i].Name}<{(l[i].ParentIndex >= 0 ? l[l[i].ParentIndex].Name : "")}" : "")));
                return 0;
            }
            case "rig":
                foreach (string l in Rig.Load().Report()) Console.WriteLine(l);
                return 0;
            case "uvstats":
            {
                // uvstats PATH: per mesh, min/max of every UV set, NormalW values, node bounding boxes of the first nodes
                IBinder b = BND4.IsRead(a[2], out BND4 b4) ? b4 : BND3.Read(a[2]);
                var fl = FLVER2.Read(b.Files.First(x => x.ID == 200 || x.Name.EndsWith(".flver")).Bytes);
                foreach (var m in fl.Meshes)
                {
                    int n = m.Vertices[0].UVs.Count;
                    Console.WriteLine($"mesh {fl.Meshes.IndexOf(m)}: " + string.Join(" | ", Enumerable.Range(0, n).Select(i => $"uv{i} {m.Vertices.Min(v => v.UVs[i].X):0.00},{m.Vertices.Min(v => v.UVs[i].Y):0.00}..{m.Vertices.Max(v => v.UVs[i].X):0.00},{m.Vertices.Max(v => v.UVs[i].Y):0.00}"))
                        + $" normalW {string.Join(",", m.Vertices.Select(v => v.NormalW).Distinct().Take(5))} tanW {string.Join(",", m.Vertices.Select(v => v.Tangents.Count > 0 ? v.Tangents[0].W : 9).Distinct().Take(4))}");
                }
                foreach (var nd in fl.Nodes.Take(int.Parse(a.ElementAtOrDefault(3) ?? "6"))) Console.WriteLine($"node {nd.Name} box {nd.BoundingBoxMin} .. {nd.BoundingBoxMax} flags {nd.Flags}");
                return 0;
            }
            case "flver":
            {
                IBinder b = BND4.IsRead(a[2], out BND4 b4) ? b4 : BND3.Read(a[2]);
                foreach (var f in b.Files) Console.WriteLine($"file {f.ID} {f.Name} {f.Bytes.Length}");
                var ff = a.Length > 3 ? b.Files.First(f => f.ID == int.Parse(a[3])) : b.Files.First(f => f.Name.EndsWith(".flver", StringComparison.OrdinalIgnoreCase) || f.ID == 200);
                var fl = FLVER2.Read(ff.Bytes);
                Console.WriteLine($"version {fl.Header.Version:X} bounds {fl.Header.BoundingBoxMin} .. {fl.Header.BoundingBoxMax}");
                for (int i = 0; i < fl.Nodes.Count; i++) { var n = fl.Nodes[i]; Console.WriteLine($"node {i} {n.Name} parent {n.ParentIndex} t {n.Translation} r {n.Rotation} s {n.Scale}"); }
                foreach (var d in fl.Dummies) Console.WriteLine($"dummy {d.ReferenceID} pos {d.Position} fwd {d.Forward} up {d.Upward} parent {d.ParentBoneIndex} attach {d.AttachBoneIndex} useUp {d.UseUpwardVector}");
                foreach (var m in fl.Materials) Console.WriteLine($"material {m.Name} {m.MTD} gx {m.GXIndex}: " + string.Join(", ", m.Textures.Select(t => $"{t.ParamName}={t.Path}")));
                foreach (var m in fl.Meshes)
                {
                    var vs = m.Vertices;
                    var min = vs.Aggregate(new System.Numerics.Vector3(float.MaxValue), (x, v) => System.Numerics.Vector3.Min(x, v.Position));
                    var max = vs.Aggregate(new System.Numerics.Vector3(float.MinValue), (x, v) => System.Numerics.Vector3.Max(x, v.Position));
                    Console.WriteLine($"mesh mat {m.MaterialIndex} node {m.NodeIndex} dyn {m.Dynamic} bones [{string.Join(",", m.BoneIndices.Take(12))}] verts {vs.Count} layout {m.VertexBuffers.FirstOrDefault()?.LayoutIndex} faces {string.Join("/", m.FaceSets.Select(f => $"{f.Flags}:{f.Indices.Count}{(f.TriangleStrip ? "s" : "")}"))} box {min} .. {max}" +
                                      (vs.Count > 0 ? $" v0 bi [{vs[0].BoneIndices[0]},{vs[0].BoneIndices[1]}] bw [{vs[0].BoneWeights[0]:0.00},{vs[0].BoneWeights[1]:0.00}] uv {vs[0].UVs.Count} tan {vs[0].Tangents.Count} col {vs[0].Colors.Count}" : ""));
                }
                for (int i = 0; i < fl.BufferLayouts.Count; i++) Console.WriteLine($"layout {i}: " + string.Join(" ", fl.BufferLayouts[i].Select(m => $"{m.Semantic}{m.Index}:{m.Type}")));
                foreach (var t in b.Files.Where(f => f.Name.EndsWith(".tpf", StringComparison.OrdinalIgnoreCase)).SelectMany(f => TPF.Read(f.Bytes).Textures))
                    Console.WriteLine($"tex {t.Name} fmt {t.Format} {t.Bytes.Length} bytes");
                return 0;
            }
        }
        Console.WriteLine("probe-ds3-from-ds1 msg | fields GAME PARAM | rows GAME PARAM FROM TO [field..] | ranges | flver PATH [id]");
        return 1;
    }
}

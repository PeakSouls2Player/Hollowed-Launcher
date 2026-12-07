using SoulsFormats;

namespace BonfireCollection.Commands;

/// <summary>
/// ds2-obj-survey MAP...: the DS2 objects placed in the given maps: per model, how many, what its binder holds
/// (FLVER, collision hkx, animations, ...), its FLVER's size and dummy reference IDs (DS3 ladders and doors are
/// driven by dummies and ObjActParam), so we can tell ladders, doors, levers and props apart before converting.
/// </summary>
public static class Ds2ObjSurvey
{
    public static int Run(string[] args)
    {
        string data = Ds2Collision.DefaultData;
        if (args.Length > 2 && args[1] == "--ds3-dummies")   // --ds3-dummies 191,192: vanilla DS3 objects whose FLVER has all those dummy IDs
        {
            var want = args[2].Split(',').Select(short.Parse).ToList();
            foreach (string path in Directory.GetFiles(Path.Combine(Program.DataDir, "obj"), "*.objbnd.dcx").Order())
            {
                var bnd = BND4.Read(path);
                var f = bnd.Files.FirstOrDefault(x => x.Name.EndsWith(".flver", StringComparison.OrdinalIgnoreCase));
                if (f == null) continue;
                var fl = FLVER2.Read(f.Bytes);
                var ids = fl.Dummies.Select(d => d.ReferenceID).ToHashSet();
                if (!want.All(ids.Contains)) continue;
                var size = fl.Header.BoundingBoxMax - fl.Header.BoundingBoxMin;
                string pos = string.Join(" ", want.Select(w => $"{w}@{fl.Dummies.First(d => d.ReferenceID == w).Position:0.00}"));
                Console.WriteLine($"{Path.GetFileName(path)[..7]} size {size.X:0.0}x{size.Y:0.0}x{size.Z:0.0} files {string.Join(",", bnd.Files.Select(x => x.ID))} {pos}");
            }
            return 0;
        }
        if (args.Length > 2 && args[1] == "--dummies")   // --dummies oAA_BBBB...: a DS2 object's dummies (ref ID, position, forward)
        {
            foreach (string model in args.Skip(2))
            {
                // a DS3 object (oNNNNNN) is read from data\ds3\obj for comparison
                var bnd = File.Exists(model) ? BND4.Read(model) : model.Length == 7 ? BND4.Read(Path.Combine(Program.DataDir, "obj", model + ".objbnd.dcx")) : BND4.Read(Path.Combine(data, "model", "obj", model + ".bnd"));   // or any binder path
                var flv = bnd.Files.First(f => f.Name.Contains(".flv", StringComparison.OrdinalIgnoreCase));
                var fl = FLVER2.Read(DCX.Is(flv.Bytes) ? DCX.Decompress(flv.Bytes) : flv.Bytes);
                Console.WriteLine($"{model}: bounds {fl.Header.BoundingBoxMin:0.00} .. {fl.Header.BoundingBoxMax:0.00}, nodes {string.Join(",", fl.Nodes.Select(n => n.Name))}");
                foreach (var d in fl.Dummies) Console.WriteLine($"  {d.ReferenceID} pos {d.Position:0.00} fwd {d.Forward:0.00} up {d.Upward:0.00} parent {d.ParentBoneIndex} attach {d.AttachBoneIndex}");
            }
            return 0;
        }
        if (args.Length > 2 && args[1] == "--tpf")   // --tpf FILE...: textures of loose TPFs (name, format, size)
        {
            foreach (string p in args.Skip(2))
                foreach (var t in TPF.Read(p).Textures) Console.WriteLine($"{Path.GetFileName(p)}: {t.Name} format {t.Format} {Ds2ColorGrading.Dims(t.Bytes)}");
            return 0;
        }
        if (args.Length > 2 && args[1] == "--env")   // --env FILE...: env/GI lighting files (tpf, tpfbhd, envbnd, btpb, btl)
        {
            foreach (string p in args.Skip(2))
            {
                Console.WriteLine($"== {Path.GetFileName(p)}");
                if (p.EndsWith(".tpfbhd")) foreach (var f in BXF4.Read(p, Path.ChangeExtension(p, ".tpfbdt")).Files.Take(12)) { var t = TPF.Read(f.Bytes); Console.WriteLine($"  {f.Name}: {string.Join(", ", t.Textures.Select(x => $"{x.Name} fmt {x.Format} type {x.Type} mips {x.Mipmaps} {Ds2ColorGrading.Dims(x.Bytes)}"))}"); }
                else if (p.Contains(".tpf")) foreach (var x in TPF.Read(p).Textures) Console.WriteLine($"  {x.Name} fmt {x.Format} type {x.Type} mips {x.Mipmaps} {Ds2ColorGrading.Dims(x.Bytes)}");
                else if (p.Contains(".btpb")) { var b = BTPB.Read(p); Console.WriteLine($"  version {b.Version} unk1C {b.Unk1C} unk28 {b.Unk28} groups {b.Groups.Count} probes {b.Groups.Sum(g => g.Probes.Count)}"); foreach (var g in b.Groups.Take(6)) Console.WriteLine($"  group '{g.Name}' flags {g.Flags08} u10 {g.Unk10} {g.Unk14} {g.Unk18} f {g.Unk1C} {g.Unk20} {g.Unk24} box {g.Unk28} {g.Unk34} {g.Unk48} {g.Unk4C} {g.Unk50} b {g.Unk94} {g.Unk95} {g.Unk96} mask {(g.Probes.Count > 0 ? g.Probes[0].LightMask + "/" + g.Probes[0].Unk1A : "")} probes {g.Probes.Count} first {(g.Probes.Count > 0 ? string.Join(" ", g.Probes[0].Coefficients) : "")} pos {(g.Probes.Count > 0 ? g.Probes[0].Position.ToString() : "")}"); }
                else if (p.Contains(".btl")) { var b = BTL.Read(p); Console.WriteLine($"  lights {b.Lights.Count}"); }
                else { var b = BND4.Read(p); foreach (var f in b.Files) { Console.Write($"  {f.ID} {f.Name} {f.Bytes.Length}"); try { var t = TPF.Read(f.Bytes); Console.Write(": " + string.Join(", ", t.Textures.Select(x => $"{x.Name} fmt {x.Format} type {x.Type} {Ds2ColorGrading.Dims(x.Bytes)}"))); } catch { } Console.WriteLine(); } }
            }
            return 0;
        }
        if (args.Length > 2 && args[1] == "--envids")   // --envids MSB: how a vanilla map's parts and regions pick env maps
        {
            var msb = MSB3.Read(args[2]);
            var ids = msb.Parts.MapPieces.Select(p => p.Gparam.EnvMapID).Concat(msb.Parts.Collisions.Select(p => p.Gparam.EnvMapID)).GroupBy(x => x).OrderByDescending(g => g.Count());
            Console.WriteLine("part EnvMapIDs: " + string.Join(", ", ids.Select(g => $"{g.Key} x{g.Count()}")));
            foreach (var r in msb.Regions.EnvironmentMapPoints.Take(20)) Console.WriteLine($"  envpoint {r.Name} pos {r.Position} {string.Join(" ", r.GetType().GetProperties().Where(p => p.Name.StartsWith("Unk")).Select(p => $"{p.Name}={p.GetValue(p.GetGetMethod()!.IsStatic ? null : r)}"))}");
            Console.WriteLine($"env points {msb.Regions.EnvironmentMapPoints.Count}, effect boxes {msb.Regions.EnvironmentMapEffectBoxes.Count}");
            foreach (var r in msb.Regions.EnvironmentMapEffectBoxes.Take(5)) Console.WriteLine($"  effectbox {r.Name} pos {r.Position} {string.Join(" ", r.GetType().GetProperties().Where(p => p.Name.StartsWith("Unk") || p.Name.Contains("Env")).Select(p => $"{p.Name}={p.GetValue(r)}"))}");
            return 0;
        }
        if (args.Length > 2 && args[1] == "--missing-tex")   // --missing-tex MAP: placed map pieces whose albedo DS2 doesn't ship
        {
            var have = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string h in Directory.GetFiles(Path.Combine(data, "model", "map"), "t*.tpfbhd").Where(h => !h.Contains("_low")))
                foreach (var f in BXF4.Read(h, Path.ChangeExtension(h, ".tpfbdt")).Files) have.Add(Path.GetFileName(f.Name).Split('.')[0]);
            string map = args[2];
            var msb = MSB2.Read(Path.Combine(data, "map", map, map + ".msb"));
            var placed = msb.Parts.MapPieces.GroupBy(p => p.ModelName).ToDictionary(g => g.Key, g => g.Count());
            var bhd = Path.Combine(data, "model", "map", $"m{map[1..]}.mapbhd");
            int ok = 0, bad = 0;
            foreach (var f in BXF4.Read(bhd, Path.ChangeExtension(bhd, ".mapbdt")).Files.Where(f => f.Name.Contains(".flv")))
            {
                string name = Path.GetFileName(f.Name).Split('.')[0];
                var fl = FLVER2.Read(DCX.Is(f.Bytes) ? DCX.Decompress(f.Bytes) : f.Bytes);
                foreach (var m in fl.Materials)
                {
                    string Tn(string p) => Path.GetFileNameWithoutExtension(m.Textures.FirstOrDefault(t => t.ParamName == p)?.Path ?? "");
                    string d = Tn("g_DiffuseTexture");
                    bool found = d == "" || have.Contains(d) || have.Contains(System.Text.RegularExpressions.Regex.Replace(d, @"^m\d\d_\d\d_", ""));
                    if (found) { ok++; continue; }
                    bad++;
                    Console.WriteLine($"{name} placed x{placed.GetValueOrDefault(name)} mat '{m.Name}' {Path.GetFileName(m.MTD)} tex: {string.Join(" ", m.Textures.Where(t => t.Path != "").Select(t => $"{t.ParamName.Replace("g_", "")}={Path.GetFileNameWithoutExtension(t.Path)}{(have.Contains(Path.GetFileNameWithoutExtension(t.Path)) ? "" : "(missing)")}"))}");
                }
            }
            Console.WriteLine($"{map}: {ok} materials resolve, {bad} with a missing albedo");
            return 0;
        }
        if (args.Length > 2 && args[1] == "--groups")   // --groups MAP...: DS2 draw/display group bits used by map pieces and collisions
        {
            foreach (string map in args.Skip(2))
            {
                var msb = MSB2.Read(Path.Combine(data, "map", map, map + ".msb"));
                IEnumerable<int> Bits(uint[] g) => Enumerable.Range(0, g.Length * 32).Where(b => (g[b / 32] & (1u << (b % 32))) != 0);
                var pieceBits = msb.Parts.MapPieces.SelectMany(p => Bits(p.DrawGroups)).Distinct().Order().ToList();
                var collBits = msb.Parts.Collisions.SelectMany(p => Bits(p.DispGroups)).Distinct().Order().ToList();
                Console.WriteLine($"{map}: {msb.Parts.MapPieces.Count} pieces draw bits [{string.Join(",", pieceBits)}]; collisions disp bits [{string.Join(",", collBits)}]; pieces with no draw bit {msb.Parts.MapPieces.Count(p => !Bits(p.DrawGroups).Any())}");
                foreach (var cc in msb.Parts.ConnectCollisions) Console.WriteLine($"  cc {cc.Name} coll {cc.CollisionName} map {string.Join("_", cc.MapID)} disp [{string.Join(",", Bits(cc.DispGroups))}] draw [{string.Join(",", Bits(cc.DrawGroups))}]");
                foreach (var c in msb.Parts.Collisions.Where(c => !Bits(c.DispGroups).Any()).Take(5)) Console.WriteLine($"  no-disp collision {c.Name} {c.ModelName} draw [{string.Join(",", Bits(c.DrawGroups))}]");
                if (args.Length > 3) continue;
                foreach (var b in pieceBits) Console.WriteLine($"  bit {b}: {msb.Parts.MapPieces.Count(p => Bits(p.DrawGroups).Contains(b))} pieces e.g. {string.Join(" ", msb.Parts.MapPieces.Where(p => Bits(p.DrawGroups).Contains(b)).Take(4).Select(p => p.ModelName))}; shown by {msb.Parts.Collisions.Count(c => Bits(c.DispGroups).Contains(b))} collisions");
            }
            return 0;
        }
        if (args.Length > 2 && args[1] == "--vis")   // --vis MSB3: what each collision displays (map pieces by member suffix), pieces no collision shows
        {
            var msb = MSB3.Read(args[2]);
            static bool Any(uint[] a, uint[] b) { for (int i = 0; i < 8; i++) if ((a[i] & b[i]) != 0) return true; return false; }
            static string Member(string n) => System.Text.RegularExpressions.Regex.Match(n, @"_(\d)$") is { Success: true } m ? m.Groups[1].Value : "0";
            var colls = msb.Parts.Collisions.Where(c => !c.Name.EndsWith("_wall")).ToList();
            var never = msb.Parts.MapPieces.Where(p => !colls.Any(c => Any(c.DispGroups, p.DrawGroups))).ToList();
            Console.WriteLine($"pieces never displayed: {never.Count} of {msb.Parts.MapPieces.Count}: {string.Join(" ", never.GroupBy(p => Member(p.Name)).Select(g => $"member {g.Key} x{g.Count()} ({string.Join(",", g.Take(5).Select(p => p.ModelName))})"))}");
            Console.WriteLine($"collisions displaying nothing: {colls.Count(c => !msb.Parts.MapPieces.Any(p => Any(c.DispGroups, p.DrawGroups)))}");
            foreach (var c in colls.Where((_, i) => args.Length > 3 ? colls[i].Name.Contains(args[3]) : i % 25 == 0))
            {
                var shown = msb.Parts.MapPieces.Where(p => Any(c.DispGroups, p.DrawGroups)).GroupBy(p => Member(p.Name)).Select(g => $"m{g.Key}:{g.Count()}");
                Console.WriteLine($"  {c.Name}: {string.Join(" ", shown)}");
            }
            return 0;
        }
        if (args.Length > 3 && args[1] == "--ds3-param")   // --ds3-param PARAM FIELD,FIELD...: every vanilla row's chosen fields
        {
            string regPath = File.Exists(Path.Combine(Program.DataDir, "Data0.bdt")) ? Path.Combine(Program.DataDir, "Data0.bdt") : Path.Combine(Program.DefaultDs3Root, "Data0.bdt"); var reg = SoulsFormats.Cryptography.RegulationDecryptor.DecryptDS3Regulation(regPath);
            var file = reg.Files.First(f => Path.GetFileNameWithoutExtension(f.Name) == args[2]);
            var p = PARAM.Read(file.Bytes); p.ApplyParamdef(PARAMDEF.XmlDeserialize($@"C:\Modding\BonfireCollection\tools\smithbox\Assets\PARAM\DS3\Defs\{args[2]}.xml"));
            var fields = args[3].Split(',');
            foreach (var r in p.Rows) Console.WriteLine($"{r.ID} {r.Name}: {string.Join(" ", fields.Select(f => $"{f}={r[f]?.Value}"))}");
            return 0;
        }
        if (args.Length > 2 && args[1] == "--ds2-param")   // --ds2-param PARAM [ID...]: a DS2 param's fields for some rows (all rows when no ID, first 30)
        {
            var store = Lordran.Tools.Formats.ParamStore.LoadDs2(ExtractDs2.DefaultGame, data);
            var p = store.Params[args[2]];
            var ids = args.Skip(3).Select(int.Parse).ToList();
            foreach (var r in p.Rows.Where(r => ids.Count == 0 || ids.Contains(r.ID)).Take(30))
                Console.WriteLine($"{r.ID} '{store.RowName(args[2], r.ID)}': {string.Join(" ", r.Cells.Select(c => $"{c.Def.InternalName}={(c.Value is byte[] b ? Convert.ToHexString(b) : c.Value)}"))}");
            return 0;
        }
        if (args.Length > 2 && args[1] == "--regions")   // --regions MSB3 [ENTITY...]: regions by type; given entities' regions in full
        {
            var msb = MSB3.Read(args[2]);
            foreach (var g in msb.Regions.GetEntries().GroupBy(r => r.GetType().Name)) Console.WriteLine($"{g.Key} x{g.Count()}: e.g. {string.Join(" ", g.Take(3).Select(r => $"{r.Name}@{r.EntityID}"))}");
            foreach (string want in args.Skip(3))
                foreach (var r in msb.Regions.GetEntries().Where(r => r.EntityID.ToString() == want || r.Name == want))
                {
                    Console.WriteLine($"== {r.GetType().Name} {r.Name}");
                    foreach (var pr in r.GetType().GetProperties().Where(x => x.GetIndexParameters().Length == 0))
                    {
                        var v = pr.GetValue(r);
                        if (v is System.Collections.IEnumerable en && v is not string) Console.WriteLine($"  {pr.Name} = [{string.Join(",", en.Cast<object>().Take(12))}]");
                        else if (v is MSB.Shape sh) Console.WriteLine($"  Shape = {sh.GetType().Name} {string.Join(" ", sh.GetType().GetProperties().Select(p => $"{p.Name}={p.GetValue(sh)}"))}");
                        else Console.WriteLine($"  {pr.Name} = {v}");
                    }
                }
            return 0;
        }
        if (args.Length > 2 && args[1] == "--msb-counts")   // --msb-counts MSB3: model and part counts per kind, map piece models by first digit in list order
        {
            var msb = MSB3.Read(args[2]);
            Console.WriteLine($"models: pieces {msb.Models.MapPieces.Count}, objects {msb.Models.Objects.Count}, enemies {msb.Models.Enemies.Count}, collisions {msb.Models.Collisions.Count}; parts: pieces {msb.Parts.MapPieces.Count}, objects {msb.Parts.Objects.Count}, enemies {msb.Parts.Enemies.Count}, collisions {msb.Parts.Collisions.Count}, players {msb.Parts.Players.Count}; regions {msb.Regions.GetEntries().Count}, events {msb.Events.GetEntries().Count}");
            int i = 0; string? cur = null; int start = 0;
            foreach (var m in msb.Models.MapPieces)
            {
                string k = m.Name[1..2];
                if (k != cur) { if (cur != null) Console.WriteLine($"  model index {start}..{i - 1}: {cur}xxxxx"); cur = k; start = i; }
                i++;
            }
            Console.WriteLine($"  model index {start}..{i - 1}: {cur}xxxxx");
            return 0;
        }
        if (args.Length > 2 && args[1] == "--flver-space")   // --flver-space BNDorFLVER: nodes (local T/R) and the vertex bounding box per mesh, raw and node-transformed
        {
            byte[] b = File.ReadAllBytes(args[2]); if (DCX.Is(b)) b = DCX.Decompress(b).ToArray();
            FLVER2 fl = BND4.Is(b) ? FLVER2.Read(BND4.Read(b).Files.First(f => f.Name.Contains(".flv", StringComparison.OrdinalIgnoreCase)).Bytes) : FLVER2.Read(b);
            Console.WriteLine($"header bbox {fl.Header.BoundingBoxMin} .. {fl.Header.BoundingBoxMax}");
            for (int i = 0; i < fl.Nodes.Count; i++) Console.WriteLine($"  node {i} '{fl.Nodes[i].Name}' parent {fl.Nodes[i].ParentIndex} T {fl.Nodes[i].Translation} R {fl.Nodes[i].Rotation} S {fl.Nodes[i].Scale}");
            foreach (var m in fl.Meshes.Take(6))
            {
                var p = m.Vertices.Select(v => v.Position).ToList(); if (p.Count == 0) continue;
                Console.WriteLine($"  mesh node {m.NodeIndex} dyn {m.Dynamic} verts {p.Count}: {p.Aggregate(System.Numerics.Vector3.Min)} .. {p.Aggregate(System.Numerics.Vector3.Max)}  boneIdx0 {m.Vertices[0].BoneIndices[0]} w0 {m.Vertices[0].BoneWeights[0]}");
            }
            return 0;
        }
        if (args.Length > 1 && args[1] == "--static-models")   // --static-models: DS2 object model -> static map piece number (Ds2StaticObjects) for the Majula group
        {
            foreach (var kv in Ds2StaticObjects.Models(Ds2Group.Members("m53_00_00_00"), data).OrderBy(k => k.Value)) Console.WriteLine($"  {kv.Value} {kv.Key}");
            return 0;
        }
        if (args.Length > 5 && args[1] == "--ds2-objects-near")   // --ds2-objects-near MAP X Z R: a DS2 map's placed objects within R of (X, Z) in the map's own MSB frame
        {
            var m2 = MSB2.Read(Path.Combine(data, "map", args[2], args[2] + ".msb"));
            float x = float.Parse(args[3]), z = float.Parse(args[4]), rr = float.Parse(args[5]);
            foreach (var o in m2.Parts.Objects.Where(o => MathF.Sqrt((o.Position.X - x) * (o.Position.X - x) + (o.Position.Z - z) * (o.Position.Z - z)) < rr))
                Console.WriteLine($"  {o.Name} model {o.ModelName} instance {o.MapObjectInstanceParamID} pos {o.Position} rot {o.Rotation} scale {o.Scale} draw [{string.Join(",", o.DrawGroups)}]");
            return 0;
        }
        if (args.Length > 1 && args[1] == "--nav-junctions")   // --nav-junctions: where two members' navmeshes meet (face centres < 2.5 m apart): one walk line per junction cluster -> %TEMP%\walk-lines.txt
        {
            var navDir = Path.Combine(Ds1Collision.ModelDir, "ds2-m10_04_00_00", "navmesh");
            var cent = new List<(int M, System.Numerics.Vector3 P)>();
            foreach (string nav in Directory.GetFiles(navDir, "n*.nav"))
            {
                int member = int.Parse(Path.GetFileNameWithoutExtension(nav)[1..]) / 1000;
                using var r = new BinaryReader(File.OpenRead(nav));
                r.ReadBytes(8);
                var v = new System.Numerics.Vector3[r.ReadInt32()];
                for (int i = 0; i < v.Length; i++) v[i] = new System.Numerics.Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                int faces = r.ReadInt32();
                for (int f = 0; f < faces; f++) { int a = r.ReadInt32(), b = r.ReadInt32(), c = r.ReadInt32(); r.ReadBytes(16); cent.Add((member, (v[a] + v[b] + v[c]) / 3)); }
            }
            var grid = cent.GroupBy(x => ((int)MathF.Floor(x.P.X / 3), (int)MathF.Floor(x.P.Z / 3))).ToDictionary(g => g.Key, g => g.ToList());
            var meets = new List<(int A, int B, System.Numerics.Vector3 P)>();
            foreach (var x in cent)
            {
                int gx = (int)MathF.Floor(x.P.X / 3), gz = (int)MathF.Floor(x.P.Z / 3);
                for (int dx = -1; dx <= 1; dx++) for (int dz = -1; dz <= 1; dz++)
                    if (grid.TryGetValue((gx + dx, gz + dz), out var l))
                        foreach (var y in l) if (y.M > x.M && System.Numerics.Vector3.Distance(x.P, y.P) < 2.5f) meets.Add((x.M, y.M, (x.P + y.P) / 2));
            }
            // cluster per member pair (15 m)
            var lines = new List<string>();
            foreach (var g in meets.GroupBy(m => (m.A, m.B)))
            {
                var left = g.Select(m => m.P).ToList();
                while (left.Count > 0)
                {
                    var seed = left[0];
                    var cl = left.Where(p => System.Numerics.Vector3.Distance(p, seed) < 15).ToList();
                    left.RemoveAll(p => System.Numerics.Vector3.Distance(p, seed) < 15);
                    var mid = cl.Aggregate((a, b) => a + b) / cl.Count;
                    System.Numerics.Vector3? Pick(int m) => cent.Where(x => x.M == m).Select(x => x.P)
                        .Where(p => { float d = System.Numerics.Vector3.Distance(new(p.X, 0, p.Z), new(mid.X, 0, mid.Z)); return d > 4 && d < 9 && MathF.Abs(p.Y - mid.Y) < 3; })
                        .OrderBy(p => MathF.Abs(System.Numerics.Vector3.Distance(new(p.X, 0, p.Z), new(mid.X, 0, mid.Z)) - 6.5f)).Cast<System.Numerics.Vector3?>().FirstOrDefault();
                    var A = Pick(g.Key.A); var B = Pick(g.Key.B);
                    Console.WriteLine($"  areas {g.Key.A}/{g.Key.B}: {cl.Count} meeting faces around ({mid.X:0.0}, {mid.Y:0.0}, {mid.Z:0.0}){(A == null || B == null ? " (no start/end on one side)" : "")}");
                    if (A is { } pa && B is { } pb) lines.Add($"area{g.Key.A}|area{g.Key.B}|{pa.X:0.0},{pa.Y + 1.2f:0.0},{pa.Z:0.0}|{pb.X:0.0},{pb.Y + 1.2f:0.0},{pb.Z:0.0}|{mid.X:0.0},{mid.Z:0.0}");
                }
            }
            File.WriteAllLines(Path.Combine(Path.GetTempPath(), "walk-lines.txt"), lines);
            Console.WriteLine($"{lines.Count} walk lines");
            return 0;
        }
        if (args.Length > 1 && args[1] == "--nav-walk-lines")   // --nav-walk-lines: rewrite %TEMP%\walk-lines.txt start/end points onto each side's NAVMESH (walkable ground, never a roof), 4-8 m from the contact
        {
            string wl = Path.Combine(Path.GetTempPath(), "walk-lines.txt");
            var navDir = Path.Combine(Ds1Collision.ModelDir, "ds2-m10_04_00_00", "navmesh");
            var cent = new List<(int M, System.Numerics.Vector3 P)>();
            foreach (string nav in Directory.GetFiles(navDir, "n*.nav"))
            {
                int member = int.Parse(Path.GetFileNameWithoutExtension(nav)[1..]) / 1000;
                using var r = new BinaryReader(File.OpenRead(nav));
                r.ReadBytes(8);
                var v = new System.Numerics.Vector3[r.ReadInt32()];
                for (int i = 0; i < v.Length; i++) v[i] = new System.Numerics.Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                int faces = r.ReadInt32();
                for (int f = 0; f < faces; f++) { int a = r.ReadInt32(), b = r.ReadInt32(), c = r.ReadInt32(); r.ReadBytes(16); cent.Add((member, (v[a] + v[b] + v[c]) / 3)); }
            }
            var outLines = new List<string>();
            foreach (var l in File.ReadAllLines(wl))
            {
                var c = l.Split('|');
                var con = c[4].Split(',').Select(float.Parse).ToArray();
                float cy = (float.Parse(c[2].Split(',')[1]) + float.Parse(c[3].Split(',')[1])) / 2 - 1.5f;
                System.Numerics.Vector3? Pick(int m) => cent.Where(x => x.M == m).Select(x => x.P)
                    .Where(p => { float d = MathF.Sqrt((p.X - con[0]) * (p.X - con[0]) + (p.Z - con[1]) * (p.Z - con[1])); return d > 4 && d < 8 && MathF.Abs(p.Y - cy) < 3; })
                    .OrderBy(p => MathF.Abs(MathF.Sqrt((p.X - con[0]) * (p.X - con[0]) + (p.Z - con[1]) * (p.Z - con[1])) - 6)).Cast<System.Numerics.Vector3?>().FirstOrDefault();
                // contact height: the navmesh nearest the contact (any of the two members)
                int ma = MsbNames.Member(c[0][..7]), mb = MsbNames.Member(c[1][..7]);
                var near = cent.Where(x => x.M == ma || x.M == mb).OrderBy(x => (x.P.X - con[0]) * (x.P.X - con[0]) + (x.P.Z - con[1]) * (x.P.Z - con[1])).First().P;
                cy = near.Y;
                var A = Pick(ma); var B = Pick(mb);
                if (A is { } pa && B is { } pb) outLines.Add($"{c[0]}|{c[1]}|{pa.X:0.0},{pa.Y + 1.2f:0.0},{pa.Z:0.0}|{pb.X:0.0},{pb.Y + 1.2f:0.0},{pb.Z:0.0}|{near.X:0.0},{near.Z:0.0}");
                else Console.WriteLine($"  no navmesh start/end for {c[0]} / {c[1]} near ({con[0]}, {cy:0}, {con[1]})");
            }
            File.WriteAllLines(wl, outLines);
            foreach (var l in outLines) Console.WriteLine(l);
            return 0;
        }
        if (args.Length > 2 && args[1] == "--seams")   // --seams MSB3 [TRIDIR]: every place two collisions' floors touch (vertices within 1 m): is each side solid while standing on the other (Disp meets Draw); plus areas active together that overlap in space
        {
            var msb = MSB3.Read(args[2]);
            string triDir = args.Length > 3 ? args[3] : Path.Combine(Ds1Collision.ModelDir, "ds2-m10_04_00_00", "collision", "h");
            bool Meets(uint[] a, uint[] b) { for (int i = 0; i < 8; i++) if ((a[i] & b[i]) != 0) return true; return false; }
            bool Zero(uint[] a) => a.All(x => x == 0);
            bool Active(MSB3.Part.Collision standing, MSB3.Part.Collision other) => Zero(other.DrawGroups) || Meets(standing.DispGroups, other.DrawGroups);
            var colls = msb.Parts.Collisions.Where(c => !MsbNames.IsExitWall(c)).ToList();
            var floors = new Dictionary<MSB3.Part.Collision, List<System.Numerics.Vector3>>(ReferenceEqualityComparer.Instance);
            var boxes = new Dictionary<MSB3.Part.Collision, (System.Numerics.Vector3 Lo, System.Numerics.Vector3 Hi)>(ReferenceEqualityComparer.Instance);
            foreach (var c in colls)
            {
                string f = Path.Combine(triDir, $"{c.ModelName[..3]}_{c.ModelName[3..]}.tri");
                if (!File.Exists(f)) continue;
                var tris = BonfireCollection.Model.TriFile.Read(f);
                var pts = new List<System.Numerics.Vector3>();
                foreach (var t in tris)
                {
                    var n = System.Numerics.Vector3.Cross(t.B - t.A, t.C - t.A);
                    if (n.Length() < 1e-6f || System.Numerics.Vector3.Normalize(n).Y < 0.6f) continue;   // floors only (either winding handled below)
                    pts.Add(t.A); pts.Add(t.B); pts.Add(t.C); pts.Add((t.A + t.B + t.C) / 3);
                }
                foreach (var t in tris)
                {
                    var n = System.Numerics.Vector3.Cross(t.B - t.A, t.C - t.A);
                    if (n.Length() < 1e-6f || System.Numerics.Vector3.Normalize(n).Y > -0.6f) continue;
                    pts.Add(t.A); pts.Add(t.B); pts.Add(t.C); pts.Add((t.A + t.B + t.C) / 3);
                }
                if (pts.Count == 0) continue;
                floors[c] = pts;
                boxes[c] = (pts.Aggregate(System.Numerics.Vector3.Min), pts.Aggregate(System.Numerics.Vector3.Max));
            }
            // contact: a floor point of A within 1 m (3D) of a floor point of B
            var grid = new Dictionary<(int, int, int), List<(MSB3.Part.Collision C, System.Numerics.Vector3 P)>>();
            foreach (var (c, pts) in floors) foreach (var p in pts)
            {
                var key = ((int)MathF.Floor(p.X), (int)MathF.Floor(p.Y), (int)MathF.Floor(p.Z));
                if (!grid.TryGetValue(key, out var l)) grid[key] = l = new();
                l.Add((c, p));
            }
            var contact = new Dictionary<(MSB3.Part.Collision, MSB3.Part.Collision), (int N, System.Numerics.Vector3 At)>();
            foreach (var (c, pts) in floors)
                foreach (var p in pts)
                {
                    int x = (int)MathF.Floor(p.X), y = (int)MathF.Floor(p.Y), z = (int)MathF.Floor(p.Z);
                    for (int dx = -1; dx <= 1; dx++) for (int dy = -1; dy <= 1; dy++) for (int dz = -1; dz <= 1; dz++)
                        if (grid.TryGetValue((x + dx, y + dy, z + dz), out var l))
                            foreach (var (o, q) in l)
                                if (!ReferenceEquals(o, c) && string.CompareOrdinal(c.Name, o.Name) < 0 && System.Numerics.Vector3.DistanceSquared(p, q) < 1f)
                                {
                                    var k = (c, o);
                                    contact[k] = contact.TryGetValue(k, out var v) ? (v.N + 1, v.At) : (1, p);
                                }
                }
            int cross = 0, crossBad = 0, sameBad = 0;
            var bad = new List<string>();
            foreach (var ((a, b), v) in contact.Where(kv => kv.Value.N >= 4).OrderBy(kv => kv.Value.At.X))
            {
                int ma = MsbNames.Member(a.ModelName), mb = MsbNames.Member(b.ModelName);
                bool ab = Active(a, b), ba = Active(b, a);
                if (ma != mb) cross++;
                if (ab && ba) continue;
                if (ma != mb) crossBad++; else sameBad++;
                bad.Add($"  {(ma != mb ? "PASSAGE" : "inside ")} {a.Name}(area {ma}) <-> {b.Name}(area {mb}) at ({v.At.X:0.0}, {v.At.Y:0.0}, {v.At.Z:0.0}), {v.N} contacts: on {a.Name} the other is {(ab ? "solid" : "HOLLOW")}; on {b.Name} the other is {(ba ? "solid" : "HOLLOW")}");
            }
            Console.WriteLine($"floor contacts: {contact.Count(kv => kv.Value.N >= 4)} collision pairs touch, {cross} of them between areas; broken: {crossBad} between areas, {sameBad} inside an area");
            foreach (var l in bad.Where(l => l.Contains("PASSAGE")).Concat(bad.Where(l => !l.Contains("PASSAGE")).Take(int.Parse(Environment.GetEnvironmentVariable("SEAMS_INSIDE") ?? "15")))) Console.WriteLine(l);
            // stacking: standing on C, active collisions of two different areas whose floors overlap in plan (XZ boxes overlap > 10x10 m and heights within 10 m)
            int stacked = 0;
            foreach (var c in colls.Where(floors.ContainsKey))
            {
                var act = colls.Where(o => floors.ContainsKey(o) && (ReferenceEquals(o, c) || Active(c, o))).ToList();
                foreach (var o1 in act) foreach (var o2 in act)
                {
                    if (string.CompareOrdinal(o1.Name, o2.Name) >= 0 || MsbNames.Member(o1.ModelName) == MsbNames.Member(o2.ModelName)) continue;
                    var b1 = boxes[o1]; var b2 = boxes[o2];
                    float ox = MathF.Min(b1.Hi.X, b2.Hi.X) - MathF.Max(b1.Lo.X, b2.Lo.X), oz = MathF.Min(b1.Hi.Z, b2.Hi.Z) - MathF.Max(b1.Lo.Z, b2.Lo.Z);
                    float oy = MathF.Min(b1.Hi.Y, b2.Hi.Y) - MathF.Max(b1.Lo.Y, b2.Lo.Y);
                    if (ox > 10 && oz > 10 && oy > -10 && !contact.ContainsKey((o1, o2)) && !contact.ContainsKey((o2, o1)))
                    {
                        stacked++;
                        if (stacked <= 12) Console.WriteLine($"  STACKED on {c.Name}(area {MsbNames.Member(c.ModelName)}): {o1.Name}(area {MsbNames.Member(o1.ModelName)}) and {o2.Name}(area {MsbNames.Member(o2.ModelName)}) active together, overlapping {ox:0}x{oz:0} m");
                    }
                }
            }
            Console.WriteLine($"stacked pairs (two areas active together that overlap in plan without touching): {stacked}");
            // every passage: for each collision whose display shows another area's hit bit (a DS2 ConnectCollision load),
            // the nearest floor of that area: distance, and whether standing there keeps this collision solid (walk back)
            Console.WriteLine("passages (collision -> area it loads: nearest floor of that area, walk-back solid?):");
            int passOk = 0, passBad = 0;
            foreach (var c in colls.Where(floors.ContainsKey))
            {
                int mc = MsbNames.Member(c.ModelName);
                var loaded = colls.Where(o => floors.ContainsKey(o) && MsbNames.Member(o.ModelName) != mc && Active(c, o)).GroupBy(o => MsbNames.Member(o.ModelName));
                foreach (var g in loaded)
                {
                    var (dist, near, at) = g.SelectMany(o => floors[o].Select(q => (o, q))).Select(x => (D: floors[c].Min(p => System.Numerics.Vector3.Distance(p, x.q)), x.o, x.q)).MinBy(x => x.D);
                    bool back = Active(near, c);
                    if (dist < 3 && back) passOk++; else passBad++;
                    Console.WriteLine($"  {(dist < 3 && back ? "ok " : "BAD")} {c.Name}(area {mc}) -> area {g.Key}: nearest {near.Name} {dist:0.0} m at ({at.X:0}, {at.Y:0}, {at.Z:0}), walk back {(back ? "solid" : "HOLLOW")}");
                }
            }
            Console.WriteLine($"passages ok {passOk}, bad {passBad}");
            // walk lines for the touching passages: a floor point of each side 6-10 m from the contact (for in-game step tests)
            var walkLines = new List<string>();
            foreach (var ((a, b), v) in contact.Where(kv => kv.Value.N >= 4 && MsbNames.Member(kv.Key.Item1.ModelName) != MsbNames.Member(kv.Key.Item2.ModelName) && Active(kv.Key.Item1, kv.Key.Item2) && Active(kv.Key.Item2, kv.Key.Item1)))
            {
                System.Numerics.Vector3? Far(MSB3.Part.Collision c) { var q = floors[c].Where(p => { float d = System.Numerics.Vector3.Distance(p, v.At); return d > 5f && d < 9f && MathF.Abs(p.Y - v.At.Y) < 2.5f; }).ToList(); return q.Count == 0 ? null : q[q.Count / 2]; }
                var pa = Far(a); var pb = Far(b);
                if (pa is { } A && pb is { } B) walkLines.Add($"{a.Name}|{b.Name}|{A.X:0.0},{A.Y + 1.5f:0.0},{A.Z:0.0}|{B.X:0.0},{B.Y + 1.5f:0.0},{B.Z:0.0}|{v.At.X:0.0},{v.At.Z:0.0}");
            }
            File.WriteAllLines(Path.Combine(Path.GetTempPath(), "walk-lines.txt"), walkLines.Distinct());
            Console.WriteLine($"walk lines: {walkLines.Count} -> {Path.Combine(Path.GetTempPath(), "walk-lines.txt")}");
            return 0;
        }
        if (args.Length > 2 && args[1] == "--groups-stats")   // --groups-stats MSB3: how a vanilla map uses draw/display/backread groups per part kind
        {
            var msb = MSB3.Read(args[2]);
            int Bc(uint[] g) => g.Sum(x => System.Numerics.BitOperations.PopCount(x));
            foreach (var kind in msb.Parts.GetEntries().GroupBy(p => p.GetType().Name))
            {
                var l = kind.ToList();
                Console.WriteLine($"  {kind.Key} x{l.Count}: draw bits avg {l.Average(p => Bc(p.DrawGroups)):0.0} (zero {l.Count(p => Bc(p.DrawGroups) == 0)}), disp avg {l.Average(p => Bc(p.DispGroups)):0.0} (nonzero {l.Count(p => Bc(p.DispGroups) > 0)}), backread avg {l.Average(p => Bc(p.BackreadGroups)):0.0} (nonzero {l.Count(p => Bc(p.BackreadGroups) > 0)})");
            }
            var colls = msb.Parts.Collisions;
            int selfDisp = colls.Count(c => Enumerable.Range(0, 8).Any(i => (c.DrawGroups[i] & c.DispGroups[i]) != 0));
            Console.WriteLine($"  collisions displaying their own draw bit: {selfDisp}/{colls.Count}");
            var e = msb.Parts.Enemies.FirstOrDefault(); var c0 = e == null ? null : colls.FirstOrDefault(c => c.Name == e.CollisionName);
            if (e != null && c0 != null) Console.WriteLine($"  enemy {e.Name} draw [{string.Join(",", e.DrawGroups)}] on {c0.Name} draw [{string.Join(",", c0.DrawGroups)}]");
            int same = msb.Parts.Enemies.Count(en => colls.FirstOrDefault(c => c.Name == en.CollisionName) is { } cc && Enumerable.Range(0, 8).All(i => cc.DrawGroups[i] == en.DrawGroups[i]));
            Console.WriteLine($"  enemies whose draw groups equal their floor collision's: {same}/{msb.Parts.Enemies.Count}");
            int pieceBackInDraw = msb.Parts.MapPieces.Count(p => Bc(p.BackreadGroups) > 0 && Enumerable.Range(0, 8).All(i => (p.BackreadGroups[i] & ~p.DrawGroups[i]) == 0));
            Console.WriteLine($"  pieces whose backread bits are a subset of their draw bits: {pieceBackInDraw}");
            return 0;
        }
        if (args.Length > 2 && args[1] == "--ds2-cc")   // --ds2-cc MAP: a DS2 map's ConnectCollisions with their groups, and whether the target map's collisions draw in those bits
        {
            var m2 = MSB2.Read(Path.Combine(data, "map", args[2], args[2] + ".msb"));
            string B(uint[] g) => string.Join(",", Enumerable.Range(0, g.Length * 32).Where(b => (g[b / 32] & (1u << (b % 32))) != 0));
            foreach (var c in m2.Parts.ConnectCollisions)
            {
                string tm = $"m{c.MapID[0]:00}_{c.MapID[1]:00}_{c.MapID[2]:00}_{c.MapID[3]:00}";
                var own = m2.Parts.Collisions.FirstOrDefault(x => x.Name == c.CollisionName);
                string tpath = Path.Combine(data, "map", tm, tm + ".msb");
                string match = "";
                if (File.Exists(tpath))
                {
                    var t2 = MSB2.Read(tpath);
                    var bits = Enumerable.Range(0, 128).Where(b => (c.DispGroups[b / 32] & (1u << (b % 32))) != 0).ToHashSet();
                    int cols = t2.Parts.Collisions.Count(x => Enumerable.Range(0, 128).Any(b => bits.Contains(b) && (x.DrawGroups[b / 32] & (1u << (b % 32))) != 0));
                    int pcs = t2.Parts.MapPieces.Count(x => Enumerable.Range(0, 128).Any(b => bits.Contains(b) && (x.DrawGroups[b / 32] & (1u << (b % 32))) != 0));
                    match = $" -> target collisions drawn {cols}/{t2.Parts.Collisions.Count}, pieces {pcs}/{t2.Parts.MapPieces.Count}";
                    if (own != null) { var ob = Enumerable.Range(0, 128).Where(b => (own.DispGroups[b / 32] & (1u << (b % 32))) != 0).ToHashSet(); int oc = t2.Parts.Collisions.Count(x => Enumerable.Range(0, 128).Any(b => ob.Contains(b) && (x.DrawGroups[b / 32] & (1u << (b % 32))) != 0)); int op = t2.Parts.MapPieces.Count(x => Enumerable.Range(0, 128).Any(b => ob.Contains(b) && (x.DrawGroups[b / 32] & (1u << (b % 32))) != 0)); match += $"; by OWN disp: collisions {oc}, pieces {op}"; }
                }
                Console.WriteLine($"  {c.Name} on {c.CollisionName} -> {tm}: draw [{B(c.DrawGroups)}] disp [{B(c.DispGroups)}]; own collision draw [{(own == null ? "?" : B(own.DrawGroups))}] disp [{(own == null ? "?" : B(own.DispGroups))}]{match}");
            }
            return 0;
        }
        if (args.Length > 2 && args[1] == "--member-boxes")   // --member-boxes MSB3: per member (model digit) the bounding box of its map piece positions and object positions, and which boxes overlap
        {
            var msb = MSB3.Read(args[2]);
            var groups = msb.Parts.MapPieces.Where(p => p.ModelName[1] != '7').GroupBy(p => p.ModelName[1]).OrderBy(g => g.Key).ToList();
            var boxes = groups.ToDictionary(g => g.Key, g => (Lo: g.Select(p => p.Position).Aggregate(System.Numerics.Vector3.Min), Hi: g.Select(p => p.Position).Aggregate(System.Numerics.Vector3.Max), N: g.Count()));
            foreach (var kv in boxes) { var k = kv.Key; var b = kv.Value; Console.WriteLine($"  member {k}: {b.N} pieces, x {b.Lo.X:0}..{b.Hi.X:0}  y {b.Lo.Y:0}..{b.Hi.Y:0}  z {b.Lo.Z:0}..{b.Hi.Z:0}"); }
            foreach (var a in boxes) foreach (var b in boxes) if (a.Key < b.Key)
            {
                var lo = System.Numerics.Vector3.Max(a.Value.Lo, b.Value.Lo); var hi = System.Numerics.Vector3.Min(a.Value.Hi, b.Value.Hi);
                if (hi.X > lo.X && hi.Z > lo.Z) Console.WriteLine($"  overlap {a.Key}/{b.Key}: x {lo.X:0}..{hi.X:0} z {lo.Z:0}..{hi.Z:0} ({(hi.X - lo.X) * (hi.Z - lo.Z):0} m2)");
            }
            foreach (var kv in boxes)
            {
                var k = kv.Key; var b = kv.Value;
                int inside = msb.Parts.MapPieces.Count(p => p.ModelName[1] != k && p.ModelName[1] != '7' && p.Position.X > b.Lo.X && p.Position.X < b.Hi.X && p.Position.Z > b.Lo.Z && p.Position.Z < b.Hi.Z);
                Console.WriteLine($"  member {k}: {inside} other members' pieces inside its footprint");
            }
            return 0;
        }
        if (args.Length > 3 && args[1] == "--msb-drop-spawns")   // --msb-drop-spawns IN OUT: bisect copy without the bonfire SpawnPoint regions (and region Unk2C left as read)
        {
            var m = MSB3.Read(args[2]);
            int n = m.Regions.SpawnPoints.RemoveAll(r => r.Name.StartsWith("spawn_"));
            m.Write(args[3], new DCX.DcxDfltCompressionInfo(DCX.DfltCompressionPreset.DCX_DFLT_10000_44_9));
            Console.WriteLine($"{args[3]}: {n} spawn points removed, {m.Regions.GetEntries().Count} regions left");
            return 0;
        }
        if (args.Length > 4 && args[1] == "--emevd-keep")   // --emevd-keep IN OUT N: bisect copy keeping only event 0's first N instructions and no other events
        {
            var ev = EMEVD.Read(args[2]);
            var e0 = ev.Events.First(e => e.ID == 0);
            int n = int.Parse(args[4]);
            e0.Instructions.RemoveRange(n, e0.Instructions.Count - n);
            ev.Events.RemoveAll(e => e.ID != 0);
            ev.Write(args[3], new DCX.DcxDfltCompressionInfo(DCX.DfltCompressionPreset.DCX_DFLT_10000_44_9));
            Console.WriteLine($"{args[3]}: event 0 with {e0.Instructions.Count} instructions, no other events");
            return 0;
        }
        if (args.Length > 2 && args[1] == "--ds2-models")   // --ds2-models MAP: a DS2 map's MapPiece models with part counts, in number order
        {
            var m2 = MSB2.Read(Path.Combine(data, "map", args[2], args[2] + ".msb"));
            var cnt = m2.Parts.MapPieces.GroupBy(p => p.ModelName).ToDictionary(g => g.Key, g => g.Count());
            Console.WriteLine(string.Join(" ", m2.Models.MapPieces.OrderBy(m => m.Name).Select(m => $"{m.Name}x{cnt.GetValueOrDefault(m.Name)}")));
            return 0;
        }
        if (args.Length > 3 && args[1] == "--grep-files")   // --grep-files DIR TEXT: files under DIR (DCX-decompressed) containing TEXT as ASCII or UTF-16, with hit counts
        {
            byte[] a = System.Text.Encoding.ASCII.GetBytes(args[3]), u = System.Text.Encoding.Unicode.GetBytes(args[3]);
            foreach (var f in Directory.EnumerateFiles(args[2], "*", SearchOption.AllDirectories))
            {
                byte[] bytes;
                try { bytes = DCX.Is(f) ? DCX.Decompress(f) : File.ReadAllBytes(f); } catch { continue; }
                int ca = Count(bytes, a), cu = Count(bytes, u);
                if (ca + cu > 0) Console.WriteLine($"  {Path.GetRelativePath(args[2], f)}: ascii {ca}, utf16 {cu}");
            }
            return 0;
            static int Count(byte[] d, byte[] n) { int c = 0; for (int i = 0; i <= d.Length - n.Length; i++) { int j = 0; while (j < n.Length && d[i + j] == n[j]) j++; if (j == n.Length) c++; } return c; }
        }
        if (args.Length > 3 && args[1] == "--msb-find")   // --msb-find MSB3 NAME...: every model, part, region or event whose name or model name contains the text
        {
            var msb = MSB3.Read(args[2]);
            foreach (var needle in args.Skip(3))
            {
                foreach (var m in msb.Models.GetEntries().Where(m => m.Name.Contains(needle))) Console.WriteLine($"  model {m.GetType().Name} {m.Name} sib={m.SibPath}");
                foreach (var p in msb.Parts.GetEntries().Where(p => p.Name.Contains(needle) || p.ModelName.Contains(needle))) Console.WriteLine($"  part {p.GetType().Name} {p.Name} model={p.ModelName} pos={p.Position}");
            }
            return 0;
        }
        if (args.Length > 3 && args[1] == "--msb-loaded")   // --msb-loaded MSB3 OPENED.txt: map piece models the game did / didn't open (an me3 log's mapbnd names), with part counts, and one full part + model per member
        {
            var msb = MSB3.Read(args[2]);
            var opened = File.ReadAllLines(args[3]).Where(l => l.Length >= 19).Select(l => "m" + l.Substring(13, 6)).ToHashSet();
            var partsByModel = msb.Parts.MapPieces.GroupBy(p => p.ModelName).ToDictionary(g => g.Key, g => g.Count());
            var missing = msb.Models.MapPieces.Where(m => !opened.Contains(m.Name)).ToList();
            Console.WriteLine($"models {msb.Models.MapPieces.Count}, opened {opened.Count}, opened but not a model: {string.Join(" ", opened.Where(o => msb.Models.MapPieces.All(m => m.Name != o)))}");
            {
                var byName = msb.Parts.MapPieces.Select(p => "m" + p.Name.Substring(1, p.Name.IndexOf('_') - 1).PadLeft(6, '0')).ToHashSet();
                var files = Directory.GetFiles(Path.Combine(Path.GetDirectoryName(args[2])!, "..", "m53_00_00_00"), "m53_00_00_00_??????.mapbnd.dcx").Select(f => "m" + Path.GetFileName(f).Substring(13, 6)).ToHashSet();
                var predicted = byName.Where(files.Contains).ToHashSet();
                Console.WriteLine($"  part-name hypothesis: names-derived {byName.Count}, of which files exist {predicted.Count}; opened not predicted: {string.Join(" ", opened.Except(predicted))}; predicted not opened: {string.Join(" ", predicted.Except(opened))}");
            }
            {
                var extra = opened.Where(o => msb.Models.MapPieces.All(m => m.Name != o)).Select(o => o[1..]).ToHashSet();
                var colls = msb.Models.Collisions.Select(m => m.Name).Where(n => extra.Contains(n[1..])).ToList();
                var navs = new List<string>();
                Console.WriteLine($"  extras matching a collision model number: {colls.Count} ({string.Join(" ", colls.Take(6))}); a navmesh number: {navs.Count} ({string.Join(" ", navs.Take(6))}); collision models total {msb.Models.Collisions.Count}, first collisions {string.Join(" ", msb.Models.Collisions.Take(5).Select(m => m.Name))}");
            }
            foreach (var g in missing.GroupBy(m => m.Name[1]))
                Console.WriteLine($"  member {g.Key}: {g.Count()} models not opened, {g.Sum(m => partsByModel.GetValueOrDefault(m.Name))} parts; first {string.Join(" ", g.Take(4).Select(m => m.Name))}");
            foreach (var g in msb.Models.MapPieces.GroupBy(m => m.Name[1]))
            {
                var m = g.First();
                var p = msb.Parts.MapPieces.First(p => p.ModelName == m.Name);
                Console.WriteLine($"  member {g.Key} model {m.Name} sib={m.SibPath}; part {p.Name} sib={p.SibPath} pos={p.Position} draw={p.DrawGroups[0]:X} disp={p.DispGroups[0]:X} backread={p.BackreadGroups[0]:X} lod={p.LodParamID} lantern={p.LanternID} unkE0E={p.UnkE0E} ");
            }
            return 0;
        }
        if (args.Length > 4 && args[1] == "--boxes")   // --boxes X Y Z: collision models whose bounding box contains a spot
        {
            var p = new System.Numerics.Vector3(float.Parse(args[2]), float.Parse(args[3]), float.Parse(args[4]));
            foreach (string f in Directory.GetFiles(Path.Combine(Ds1Collision.ModelDir, "ds2-m10_04_00_00", "collision", "h"), "*.tri"))
            {
                var pts = BonfireCollection.Model.TriFile.Read(f).SelectMany(t => new[] { t.A, t.B, t.C }).ToList();
                if (pts.Count == 0) continue;
                var lo = pts.Aggregate(System.Numerics.Vector3.Min); var hi = pts.Aggregate(System.Numerics.Vector3.Max);
                if (p.X >= lo.X && p.Y >= lo.Y && p.Z >= lo.Z && p.X <= hi.X && p.Y <= hi.Y && p.Z <= hi.Z) Console.WriteLine($"{Path.GetFileNameWithoutExtension(f)}: {lo:0} .. {hi:0}, {pts.Count / 3} tris");
            }
            return 0;
        }
        if (args.Length > 4 && args[1] == "--under")   // --under X Y Z: every collision model (any member) with floor in a column at a spot
        {
            var p = new System.Numerics.Vector3(float.Parse(args[2]), float.Parse(args[3]), float.Parse(args[4]));
            foreach (string f in Directory.GetFiles(Path.Combine(Ds1Collision.ModelDir, "ds2-m10_04_00_00", "collision", "h"), "*.tri"))
                foreach (var t in BonfireCollection.Model.TriFile.Read(f))
                {
                    float d = (t.B.Z - t.C.Z) * (t.A.X - t.C.X) + (t.C.X - t.B.X) * (t.A.Z - t.C.Z);
                    if (MathF.Abs(d) < 1e-6f) continue;
                    float u = ((t.B.Z - t.C.Z) * (p.X - t.C.X) + (t.C.X - t.B.X) * (p.Z - t.C.Z)) / d, v = ((t.C.Z - t.A.Z) * (p.X - t.C.X) + (t.A.X - t.C.X) * (p.Z - t.C.Z)) / d;
                    if (u < 0 || v < 0 || u + v > 1) continue;
                    float y = u * t.A.Y + v * t.B.Y + (1 - u - v) * t.C.Y;
                    Console.WriteLine($"{Path.GetFileNameWithoutExtension(f)} floor at y {y:0.00} ({y - p.Y:+0.00;-0.00})");
                }
            return 0;
        }
        if (args.Length > 2 && args[1] == "--tex-stats")   // --tex-stats TPFBHD: texture count and bytes by largest side
        {
            var stats = new SortedDictionary<int, (int N, long Bytes)>();
            foreach (var f in BXF4.Read(args[2], Path.ChangeExtension(args[2], ".tpfbdt")).Files)
                foreach (var t in TPF.Read(f.Bytes).Textures)
                {
                    int w = BitConverter.ToInt32(t.Bytes, 16), h = BitConverter.ToInt32(t.Bytes, 12), side = Math.Max(w, h);
                    var s = stats.GetValueOrDefault(side); stats[side] = (s.N + 1, s.Bytes + t.Bytes.Length);
                }
            foreach (var (side, s) in stats) Console.WriteLine($"{side,5}px: {s.N,4} textures {s.Bytes / 1048576.0,8:0.0} MB");
            Console.WriteLine($"total {stats.Values.Sum(s => s.N)} textures {stats.Values.Sum(s => s.Bytes) / 1048576.0:0.0} MB");
            return 0;
        }
        if (args.Length > 3 && args[1] == "--fmg")   // --fmg FILE ID...: entries of a loose FMG
        {
            var fmg = FMG.Read(args[2]);
            foreach (string s in args.Skip(3)) Console.WriteLine($"{s}: {fmg.Entries.FirstOrDefault(e => e.ID == int.Parse(s))?.Text}");
            return 0;
        }
        if (args.Length > 2 && args[1] == "--obj-tae")   // --obj-tae oAA_BBBB: a DS2 object's TAE (timeact\obj): animations and event types
        {
            var tae = TAE.Read(Path.Combine(data, "timeact", "obj", args[2] + ".tae"));
            Console.WriteLine($"format {tae.Format} id {tae.ID} anims {tae.Animations.Count}");
            foreach (var a in tae.Animations) Console.WriteLine($"  anim {a.ID} '{a.AnimFileName}' events {string.Join(" ", a.Events.Select(e => $"{e.Type}@{e.StartTime:0.00}"))}");
            return 0;
        }
        if (args.Length > 3 && args[1] == "--extract")   // --extract BND OUTDIR: every file of a binder, decompressed
        {
            Directory.CreateDirectory(args[3]);
            foreach (var f in BND4.Read(args[2]).Files) File.WriteAllBytes(Path.Combine(args[3], Path.GetFileName(f.Name)), DCX.Is(f.Bytes) ? DCX.Decompress(f.Bytes).ToArray() : f.Bytes.ToArray());
            return 0;
        }
        if (args.Length > 2 && args[1] == "--ds2-presets")   // --ds2-presets MAP...: DS2 event presets (【プリセット】 library machines) and how often maps call them
        {
            var calls = new SortedDictionary<string, (int Calls, SortedSet<string> Maps, string Params)>();
            int top = 0, covered = 0;
            foreach (string map in args.Skip(2))
            {
                string esdPath = Path.Combine(data, "ezstate", $"event_{map}.esd");
                if (!File.Exists(esdPath)) continue;
                var esd = ESD.Read(esdPath); var edd = EDD.Read(Path.ChangeExtension(esdPath, ".edd"));
                var names = edd.Machines.ToDictionary(m => (long)(uint)m.ID, m => m);
                foreach (var (id, g) in esd.StateGroups.Where(x => x.Key < 0x7F000000))
                {
                    top++;
                    var called = g.Values.SelectMany(s => s.EntryCommands.Concat(s.WhileCommands).Concat(s.ExitCommands)).Where(c => c.CommandBank == 6).Select(c => (long)(uint)c.CommandID).ToList();
                    if (called.Count > 0) covered++;
                    foreach (long cid in called)
                    {
                        string n = names.TryGetValue(cid, out var md) ? md.Name : $"#{cid}";
                        string p = md == null ? "" : string.Join(", ", md.ParamNames.Where(x => !string.IsNullOrEmpty(x)));
                        (int Calls, SortedSet<string> Maps, string Params) cur = calls.TryGetValue(n, out var cv) ? cv : (0, new SortedSet<string>(), p);
                        cur.Maps.Add(map[1..6]); calls[n] = (cur.Calls + 1, cur.Maps, p);
                    }
                }
            }
            Console.WriteLine($"{top} map machines, {covered} call presets/library machines");
            foreach (var (n, v) in calls.OrderByDescending(x => x.Value.Calls)) Console.WriteLine($"{v.Calls,5} {n}  maps {string.Join(" ", v.Maps)}  ({v.Params})");
            return 0;
        }
        if (args.Length > 2 && args[1] == "--ds2-machines")   // --ds2-machines MAP: each event machine with its EDD name, states and the descriptions of its commands
        {
            string esdPath = Path.Combine(data, "ezstate", $"event_{args[2]}.esd");
            var esd = ESD.Read(esdPath); var edd = EDD.Read(Path.ChangeExtension(esdPath, ".edd"));
            foreach (var (id, g) in esd.StateGroups.OrderBy(x => x.Key))
            {
                var md = edd.Machines.FirstOrDefault(m => m.ID == (int)id);
                Console.WriteLine($"machine {id} '{md?.Name}' params [{string.Join(",", md?.ParamNames ?? Array.Empty<string>())}] states {g.Count}");
                if (args.Length > 3 && !id.ToString().Contains(args[3])) continue;
                foreach (var sd in md?.States.Take(args.Length > 3 ? 100 : 0) ?? Enumerable.Empty<EDD.StateDesc>())
                    Console.WriteLine($"   state {sd.ID} '{sd.Name}': {string.Join(" | ", sd.EntryCommands.Select(c => c.Name))}");
            }
            return 0;
        }
        if (args.Length > 2 && args[1] == "--ds2-events")   // --ds2-events MAP...: DS2 map logic (ezstate event_MAP.esd + .edd names): machines, states, commands and condition functions used
        {
            var cmdUse = new Dictionary<string, int>(); var fnUse = new Dictionary<string, int>();
            int machines = 0, states = 0;
            foreach (string map in args.Skip(2))
            {
                foreach (string kind in new[] { "event", "talk" })
                {
                    string esdPath = Path.Combine(data, "ezstate", $"{kind}_{map}.esd"), eddPath = Path.ChangeExtension(esdPath, ".edd");
                    if (!File.Exists(esdPath)) continue;
                    var esd = ESD.Read(esdPath);
                    var edd = File.Exists(eddPath) ? EDD.Read(eddPath) : null;
                    string Cmd(int bank, int id) => edd?.CommandSpecs.FirstOrDefault(c => c.ID == id || c.ID == ((long)bank << 32 | (uint)id))?.Name ?? $"{bank}:{id}";
                    string Fn(int id) => edd?.FunctionSpecs.FirstOrDefault(f => f.ID == id)?.Name ?? $"f{id}";
                    machines += esd.StateGroups.Count;
                    foreach (var g in esd.StateGroups.Values)
                        foreach (var s in g.Values)
                        {
                            states++;
                            void Calls(IEnumerable<ESD.CommandCall> cs) { foreach (var c in cs) { string k = $"{kind} {Cmd(c.CommandBank, c.CommandID)}"; cmdUse[k] = cmdUse.GetValueOrDefault(k) + 1; } }
                            Calls(s.EntryCommands); Calls(s.ExitCommands); Calls(s.WhileCommands);
                            void Conds(IEnumerable<ESD.Condition> cs)
                            {
                                foreach (var c in cs)
                                {
                                    Calls(c.PassCommands); Conds(c.Subconditions);
                                    // evaluator bytecode: literals (0x00-0x7F small int = b-64, 0x82 int32, 0x80 float, 0x81 double), call with n args = 0x84+n (function id pushed first)
                                    var stack = new List<int>(); var e = c.Evaluator;
                                    for (int i = 0; i < e.Length; i++)
                                    {
                                        byte b = e[i];
                                        if (b < 0x80) stack.Add(b - 64);
                                        else if (b == 0x82) { stack.Add(BitConverter.ToInt32(e, i + 1)); i += 4; }
                                        else if (b == 0x80) { stack.Add(int.MinValue); i += 4; }
                                        else if (b == 0x81) { stack.Add(int.MinValue); i += 8; }
                                        else if (b >= 0x84 && b <= 0x8A) { int n = b - 0x84; if (stack.Count > n) { string k = $"{kind} {Fn(stack[^(n + 1)])}"; fnUse[k] = fnUse.GetValueOrDefault(k) + 1; stack.RemoveRange(stack.Count - n - 1, n + 1); } stack.Add(int.MinValue); }
                                        else if (b == 0xA5) { while (i + 2 < e.Length && !(e[i + 1] == 0 && e[i + 2] == 0)) i += 2; i += 2; }
                                    }
                                }
                            }
                            Conds(s.Conditions);
                        }
                }
            }
            Console.WriteLine($"{machines} state machines, {states} states");
            Console.WriteLine("commands:"); foreach (var (k, n) in cmdUse.OrderByDescending(x => x.Value)) Console.WriteLine($"{n,6} {k}");
            Console.WriteLine("condition functions:"); foreach (var (k, n) in fnUse.OrderByDescending(x => x.Value).Take(80)) Console.WriteLine($"{n,6} {k}");
            return 0;
        }
        if (args.Length > 2 && args[1] == "--msb-census")   // --msb-census MAP...: every DS2 MSB entry type with counts
        {
            var total = new SortedDictionary<string, int>();
            foreach (string map in args.Skip(2))
            {
                var msb = MSB2.Read(Path.Combine(data, "map", map, map + ".msb"));
                foreach (var e in msb.Parts.GetEntries()) Add($"part {e.GetType().Name}");
                foreach (var e in msb.Regions.GetEntries()) Add($"region {e.GetType().Name}");
                foreach (var e in msb.Events.GetEntries()) Add($"event {e.GetType().Name}");
                foreach (var e in msb.Models.GetEntries()) Add($"model {e.GetType().Name}");
                void Add(string k) => total[k] = total.GetValueOrDefault(k) + 1;
            }
            foreach (var (k, n) in total) Console.WriteLine($"{n,6} {k}");
            // DS2 per-map params (loose files): which tables drive a map
            foreach (string map in args.Skip(2).Take(1))
                foreach (var f in Directory.GetFiles(Path.Combine(data, "param"), $"*{map}*", SearchOption.AllDirectories).Select(Path.GetFileName).Order()) Console.WriteLine($"  param file {f}");
            return 0;
        }
        if (args.Length > 3 && args[1] == "--part-fields")   // --part-fields MSB3 NAME|ENTITY...: every field of a part (and its Gparam etc.)
        {
            var msb = MSB3.Read(args[2]);
            foreach (string want in args.Skip(3))
            {
                var p = msb.Parts.GetEntries().FirstOrDefault(x => x.Name == want || x.EntityID.ToString() == want);
                if (p == null) { Console.WriteLine($"{want}: not found"); continue; }
                Console.WriteLine($"== {p.GetType().Name} {p.Name}");
                void Dump(object o, string prefix)
                {
                    foreach (var pr in o.GetType().GetProperties().Where(x => x.GetIndexParameters().Length == 0))
                    {
                        var v = pr.GetValue(o);
                        if (v is System.Collections.IEnumerable en && v is not string) Console.WriteLine($"  {prefix}{pr.Name} = [{string.Join(",", en.Cast<object>().Take(12))}]");
                        else if (v != null && v.GetType().IsClass && v is not string && v.GetType().Namespace == "SoulsFormats") Dump(v, prefix + pr.Name + ".");
                        else Console.WriteLine($"  {prefix}{pr.Name} = {v}");
                    }
                }
                Dump(p, "");
            }
            return 0;
        }
        if (args.Length > 3 && args[1] == "--bonfires")   // --bonfires MSB3 MODELDIR: each bonfire's height over the nearest navmesh floor
        {
            var msb = MSB3.Read(args[2]);
            var verts = new List<System.Numerics.Vector3>();
            foreach (string nav in Directory.GetFiles(Path.Combine(args[3], "navmesh"), "n*.nav"))
            {
                using var r = new BinaryReader(File.OpenRead(nav)); r.ReadBytes(8);
                int n = r.ReadInt32(); for (int i = 0; i < n; i++) verts.Add(new(r.ReadSingle(), r.ReadSingle(), r.ReadSingle()));
            }
            foreach (var o in msb.Parts.Objects.Where(o => o.ModelName == "o000100"))
            {
                var near = verts.Where(v => Math.Abs(v.X - o.Position.X) < 3 && Math.Abs(v.Z - o.Position.Z) < 3).ToList();
                string floor = near.Count == 0 ? "no floor within 3 m" : $"floor dy {o.Position.Y - near.OrderBy(v => Math.Abs(v.Y - o.Position.Y)).First().Y:0.00}";
                var flame = msb.Parts.Enemies.FirstOrDefault(e => e.EntityID == o.EntityID - 1000);
                Console.WriteLine($"{o.Name} entity {o.EntityID} pos {o.Position:0.0} {floor}; flame {(flame == null ? "missing" : flame.Name)}; draw {string.Join(",", o.DrawGroups.Select(x => x.ToString("x")))}");
                foreach (var e in msb.Parts.Enemies.Where(e => e.ModelName != "c1000" && System.Numerics.Vector3.Distance(e.Position, o.Position) < 40))
                    Console.WriteLine($"    near: {e.Name} d {System.Numerics.Vector3.Distance(e.Position, o.Position):0} npc {e.NPCParamID} think {e.ThinkParamID}");
            }
            return 0;
        }
        if (args.Length > 5 && args[1] == "--near")   // --near MSB3 X Y Z [R]: map pieces near a spot, drawn or not from the collision under it
        {
            var msb = MSB3.Read(args[2]);
            var at = new System.Numerics.Vector3(float.Parse(args[3]), float.Parse(args[4]), float.Parse(args[5]));
            float rad = args.Length > 6 ? float.Parse(args[6]) : 60;
            static bool Any(uint[] a, uint[] b) { for (int i = 0; i < 8; i++) if ((a[i] & b[i]) != 0) return true; return false; }
            string dir = Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(args[2]))!, Path.GetFileName(args[2])[..12]);
            // collisions whose model bounds contain the spot can't be read here; take every collision displaying the nearest bonfire
            var obj = msb.Parts.Objects.Where(o => o.ModelName == "o000100").OrderBy(o => System.Numerics.Vector3.Distance(o.Position, at)).First();
            var coll = msb.Parts.Collisions.Where(c => Any(c.DispGroups, obj.DrawGroups)).ToList();
            Console.WriteLine($"nearest bonfire {obj.Name}; {coll.Count} collisions display it");
            var cache = new Dictionary<string, (System.Numerics.Vector3 Lo, System.Numerics.Vector3 Hi, string Mats)>();
            foreach (var p in msb.Parts.MapPieces)
            {
                string path = Path.Combine(dir, $"{Path.GetFileName(args[2])[..12]}_{p.ModelName[1..]}.mapbnd.dcx");
                if (!File.Exists(path)) continue;
                if (!cache.TryGetValue(p.ModelName, out var info))
                {
                    var fl = FLVER2.Read(BND4.Read(path).Files.First(f => f.Name.EndsWith(".flver", StringComparison.OrdinalIgnoreCase)).Bytes);
                    cache[p.ModelName] = info = (fl.Header.BoundingBoxMin, fl.Header.BoundingBoxMax, string.Join(" ", fl.Materials.Select(m => $"{Path.GetFileNameWithoutExtension(m.MTD)}:{Path.GetFileNameWithoutExtension(m.Textures.FirstOrDefault()?.Path ?? "")}").Distinct().Take(3)));
                }
                var w = Ds2Collision.Placement(p.Position, p.Rotation, p.Scale);
                var corners = Enumerable.Range(0, 8).Select(i => System.Numerics.Vector3.Transform(new System.Numerics.Vector3((i & 1) == 0 ? info.Lo.X : info.Hi.X, (i & 2) == 0 ? info.Lo.Y : info.Hi.Y, (i & 4) == 0 ? info.Lo.Z : info.Hi.Z), w)).ToList();
                var lo = corners.Aggregate(System.Numerics.Vector3.Min); var hi = corners.Aggregate(System.Numerics.Vector3.Max);
                var closest = System.Numerics.Vector3.Clamp(at, lo, hi);
                float d = System.Numerics.Vector3.Distance(closest, at);
                if (d > rad || (hi - lo).Length() > 1500) continue;
                int shown = coll.Count(c => Any(c.DispGroups, p.DrawGroups));
                Console.WriteLine($"  {p.Name} {p.ModelName} d {d:0} size {(hi - lo).Length():0} shown-by {shown} {info.Mats}");
            }
            return 0;
        }
        if (args.Length > 3 && args[1] == "--bbox")   // --bbox DIR PREFIX: built map pieces whose vertices leave the FLVER bounding box
        {
            int bad = 0, all = 0;
            foreach (string p in Directory.GetFiles(args[2], $"*_{args[3]}*.mapbnd.dcx"))
            {
                var fl = FLVER2.Read(BND4.Read(p).Files.First(f => f.Name.EndsWith(".flver", StringComparison.OrdinalIgnoreCase)).Bytes);
                var vs = fl.Meshes.SelectMany(m => m.Vertices).Select(v => v.Position).ToList();
                if (vs.Count == 0) continue;
                all++;
                var lo = vs.Aggregate(System.Numerics.Vector3.Min); var hi = vs.Aggregate(System.Numerics.Vector3.Max);
                bool outside = System.Numerics.Vector3.Min(lo, fl.Header.BoundingBoxMin) != fl.Header.BoundingBoxMin || System.Numerics.Vector3.Max(hi, fl.Header.BoundingBoxMax) != fl.Header.BoundingBoxMax;
                var meshNull = fl.Meshes.Count(m => m.BoundingBox == null);
                if (outside || bad < 3) Console.WriteLine($"{Path.GetFileName(p)}: verts {lo:0.0}..{hi:0.0} header {fl.Header.BoundingBoxMin:0.0}..{fl.Header.BoundingBoxMax:0.0} meshes {fl.Meshes.Count} no-mesh-bbox {meshNull} facesets {string.Join("/", fl.Meshes.First().FaceSets.Select(f => f.Flags))}{(outside ? " OUTSIDE" : "")}");
                if (outside) bad++;
            }
            Console.WriteLine($"{bad} of {all} pieces have vertices outside their bounding box");
            return 0;
        }
        if (args.Length > 2 && args[1] == "--chr-meshes")   // --chr-meshes cNNNN: a DS2 character's meshes (material, node, size) to find its variant parts
        {
            var bnd = BND4.Read(Path.Combine(data, "model", "chr", args[2] + ".bnd"));
            var flv = bnd.Files.First(f => f.Name.EndsWith(".flv", StringComparison.OrdinalIgnoreCase));
            var fl = FLVER2.Read(DCX.Is(flv.Bytes) ? DCX.Decompress(flv.Bytes) : flv.Bytes);
            for (int i = 0; i < fl.Meshes.Count; i++)
            {
                var m = fl.Meshes[i];
                Console.WriteLine($"mesh {i}: mat '{fl.Materials[m.MaterialIndex].Name}' node {m.NodeIndex} ({(m.NodeIndex >= 0 && m.NodeIndex < fl.Nodes.Count ? fl.Nodes[m.NodeIndex].Name : "-")}) verts {m.Vertices.Count} dynamic {m.Dynamic} bones {string.Join(",", m.BoneIndices.Take(4).Select(b => b < fl.Nodes.Count ? fl.Nodes[b].Name : b.ToString()))}");
            }
            foreach (var f in bnd.Files) Console.WriteLine($"  file {f.ID} {f.Name}");
            return 0;
        }
        if (args.Length > 2 && args[1] == "--mtds")   // --mtds MAP...: DS2 map piece MTDs by use count (find water, sky, haze)
        {
            var mtds = new SortedDictionary<string, int>();
            foreach (string map in args.Skip(2))
            {
                string bhd = Path.Combine(data, "model", "map", $"m{map[1..]}.mapbhd");
                foreach (var f in BXF4.Read(bhd, Path.ChangeExtension(bhd, ".mapbdt")).Files.Where(f => f.Name.Contains(".flv")))
                    foreach (var m in FLVER2.Read(DCX.Is(f.Bytes) ? DCX.Decompress(f.Bytes) : f.Bytes).Materials)
                    {
                        string k = $"{Path.GetFileName(m.MTD)} [{string.Join(",", m.Textures.Select(t => t.ParamName.Replace("g_", "")))}]";
                        mtds[k] = mtds.GetValueOrDefault(k) + 1;
                    }
            }
            foreach (var (k, n) in mtds.OrderByDescending(x => x.Value)) Console.WriteLine($"{n,5} {k}");
            return 0;
        }
        if (args.Length > 2 && args[1] == "--facing")   // --facing CHRBND...: which way a character model faces (toe - foot in its bind pose)
        {
            foreach (string path in args.Skip(2))
            {
                var fl = FLVER2.Read(BND4.Read(path).Files.First(f => f.Name.EndsWith(".flver", StringComparison.OrdinalIgnoreCase)).Bytes);
                var w = Lordran.Tools.Commands.ChrCompare.World(fl);
                int foot = fl.Nodes.FindIndex(n => n.Name.Contains("L_Foot")), toe = fl.Nodes.FindIndex(n => n.Name.Contains("L_Toe"));
                Console.WriteLine(foot < 0 || toe < 0 ? $"{Path.GetFileName(path)}: no foot/toe bones" : $"{Path.GetFileName(path)}: toe - foot {w[toe].Translation - w[foot].Translation:0.00} -> faces {(w[toe].Translation.Z - w[foot].Translation.Z < 0 ? "-Z" : "+Z")}");
            }
            return 0;
        }
        if (args.Length > 2 && args[1] == "--lots")   // --lots MAP: objects whose MapObjectInstanceParam carries an item lot
        {
            var store = Lordran.Tools.Formats.ParamStore.LoadDs2(ExtractDs2.DefaultGame, data);
            var inst = store.Params[$"mapobjectinstanceparam_{args[2]}"];
            foreach (var o in MSB2.Read(Path.Combine(data, "map", args[2], args[2] + ".msb")).Parts.Objects)
            {
                var r = inst[o.MapObjectInstanceParamID];
                int lot = r == null ? 0 : Convert.ToInt32(r["itemLotId"]!.Value);
                Console.WriteLine($"{o.Name} {o.ModelName} inst {o.MapObjectInstanceParamID} {store.RowName($"mapobjectinstanceparam_{args[2]}", o.MapObjectInstanceParamID)} lot {lot} {(lot > 0 ? store.RowName("ItemLotParam2_Other", lot) : "")}");
            }
            return 0;
        }
        var counts = new SortedDictionary<string, int>();
        foreach (string map in args.Skip(1))
            foreach (var o in MSB2.Read(Path.Combine(data, "map", map, map + ".msb")).Parts.Objects)
                counts[o.ModelName] = counts.GetValueOrDefault(o.ModelName) + 1;
        foreach (var (model, n) in counts)
        {
            string path = Path.Combine(data, "model", "obj", model + ".bnd");
            if (!File.Exists(path)) { Console.WriteLine($"{model} x{n}: no binder"); continue; }
            try
            {
                var bnd = BND4.Read(path);
                var kinds = bnd.Files.GroupBy(f => Path.GetExtension(f.Name.Replace(".dcx", "")).ToLowerInvariant()).Select(g => $"{g.Key}x{g.Count()}");
                var flv = bnd.Files.FirstOrDefault(f => f.Name.Contains(".flv", StringComparison.OrdinalIgnoreCase));
                string info = "";
                if (flv != null)
                {
                    var fl = FLVER2.Read(DCX.Is(flv.Bytes) ? DCX.Decompress(flv.Bytes) : flv.Bytes);
                    var size = fl.Header.BoundingBoxMax - fl.Header.BoundingBoxMin;
                    info = $" size {size.X:0.0}x{size.Y:0.0}x{size.Z:0.0} bones {fl.Nodes.Count} dummies {string.Join(",", fl.Dummies.Select(d => d.ReferenceID).Distinct().Order().Take(12))}";
                }
                Console.WriteLine($"{model} x{n}: {string.Join(" ", kinds)}{info}");
            }
            catch (Exception e) { Console.WriteLine($"{model} x{n}: {e.Message}"); }
        }
        return 0;
    }
}

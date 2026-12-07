using System.Numerics;
using SoulsFormats;

namespace BonfireCollection.Commands;

/// <summary>
/// ds2-env MAP: the slot's baked ambient and reflections. The slot's vanilla files (m53: a small DLC arena) stayed in
/// force under the DS2 maps: its light probes (btpb, bluish sky ambient, all inside a 70 m box) lit every shadowed
/// surface of Majula navy, its reflection cubemaps (m53_envmap) gave rocks and the sea a blue-purple sheen, and its
/// lightmap table (btab) can match our part names (Michael's 2026-10-28 screenshot). Per merged member k:
/// - probes: one grid group over the member's navmesh bounds (+10 m below, +60 m above), 16 m spacing, every probe the
///   member's DS2 ambient (filter_MAP.fltparam HemiColorUp/Down + Add.., average) as the SH constant term, scaled so
///   the primary's brightness matches a vanilla sunlit exterior (Lothric Castle probes: L0 about 600-850);
/// - reflections: env point Env_Point{k+1}00 (vanilla m53's, moved to the member's centre) and its cubemap
///   m53_00_GILM{k+1}00 = Lothric Castle's main exterior sunset cubemap (m30_00_GILM0000; DS2's own CubeEnv are
///   64px DXT5 LDR, DS3's are BC6H HDR);
/// - lightmaps: --gi off: an empty table (no part samples the arena's lightmap atlases); else DS2's atlas rows for our
///   lightmapped pieces (Ds2Gi.Btab) and the slot gparam's Dominant Sharpness Offset = 0 (non-directional bake).
/// </summary>
public static class Ds2Env
{
    const float Spacing = 16f, PrimaryL0 = 650f;

    public static int Run(string[] args)
    {
        string map = args[1], data = Ds2Collision.DefaultData;
        string target = MapIds.Target("ds2-" + map);
        string area = target[..3];   // m53
        var members = Ds2Group.Members(target);
        if (members.Count == 0) members.Add(map);
        string modelDir = Path.Combine(Ds1Collision.ModelDir, "ds2-" + members[0]);

        // member navmesh bounds
        var lo = members.Select(_ => new Vector3(float.MaxValue)).ToArray();
        var hi = members.Select(_ => new Vector3(float.MinValue)).ToArray();
        foreach (string nav in Directory.GetFiles(Path.Combine(modelDir, "navmesh"), "n*.nav"))
        {
            int k = int.Parse(Path.GetFileNameWithoutExtension(nav)[1..]) / 1000;
            if (k >= members.Count) continue;
            using var r = new BinaryReader(File.OpenRead(nav));
            r.ReadBytes(8);
            int n = r.ReadInt32();
            for (int i = 0; i < n; i++) { var v = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle()); lo[k] = Vector3.Min(lo[k], v); hi[k] = Vector3.Max(hi[k], v); }
        }

        // DS2 ambient per member (Byte4 colours are B,G,R,A)
        Vector3 Ambient(string m)
        {
            var g = GPARAM.Read(File.ReadAllBytes(Path.Combine(data, "filter", $"filter_{m}.fltparam")));
            Vector4 V4(string name)
            {
                var p = g.Groups.First(x => x.Name1 == "平行ライト").Params.First(x => x.Name1 == name);
                int i = Math.Max(0, p.ValueIDs.IndexOf(0));
                return p.Values[i] is Vector4 v ? v : p.Values[i] is byte[] b ? new Vector4(b[2] / 255f, b[1] / 255f, b[0] / 255f, b[3] / 255f) : Vector4.One;
            }
            Vector3 H(string a, string add) { var h = V4(a); var d = V4(add); return new Vector3(h.X + d.X * d.W, h.Y + d.Y * d.W, h.Z + d.Z * d.W); }
            return (H("HemiColorUp 0", "AddHemiColorUp 0") + H("HemiColorDown 0", "AddHemiColorDown 0")) / 2;
        }
        var amb = members.Select(Ambient).ToArray();
        float Lum(Vector3 c) => 0.3f * c.X + 0.59f * c.Y + 0.11f * c.Z;
        float scale = PrimaryL0 / Math.Max(0.01f, Lum(amb[0]));

        // probes
        string vanillaDir = Path.Combine(Program.DataDir, "map", $"{area}_00_00_00");
        var btpb = BTPB.Read(Path.Combine(vanillaDir, $"{area}_00_00_00_0000.btpb.dcx"));
        var template = btpb.Groups[0];
        btpb.Groups.Clear();
        Vector3 all0 = new(float.MaxValue), all1 = new(float.MinValue);
        int probes = 0;
        for (int k = 0; k < members.Count; k++)
        {
            if (lo[k].X > hi[k].X) { Console.WriteLine($"  {members[k]}: no navmesh, no probes"); continue; }
            var min = lo[k] - new Vector3(8, 10, 8); var max = hi[k] + new Vector3(8, 60, 8);
            int nx = Math.Min(64, (int)MathF.Ceiling((max.X - min.X) / Spacing)), ny = Math.Min(16, (int)MathF.Ceiling((max.Y - min.Y) / Spacing)), nz = Math.Min(64, (int)MathF.Ceiling((max.Z - min.Z) / Spacing));
            var size = new Vector3(nx, ny, nz) * Spacing;
            var c = amb[k] * scale;
            short S(float f) => (short)Math.Clamp(MathF.Round(f), 0, 4000);
            var g = new BTPB.Group
            {
                Name = template.Name, Flags08 = template.Flags08, Unk10 = nx, Unk14 = ny, Unk18 = nz,
                Unk1C = Spacing, Unk20 = Spacing, Unk24 = Spacing, Unk28 = min, Unk34 = min + size,
                Unk48 = 0, Unk4C = 0, Unk50 = 0, Unk94 = template.Unk94, Unk95 = template.Unk95, Unk96 = template.Unk96,
            };
            for (int z = 0; z < nz; z++)
                for (int y = 0; y < ny; y++)
                    for (int x = 0; x < nx; x++)
                    {
                        var p = new BTPB.Probe { Position = min + new Vector3(x, y, z) * Spacing, LightMask = 0, Unk1A = 0 };
                        Array.Clear(p.Coefficients);
                        p.Coefficients[0] = S(c.X); p.Coefficients[1] = S(c.Y); p.Coefficients[2] = S(c.Z);
                        g.Probes.Add(p);
                    }
            btpb.Groups.Add(g); probes += g.Probes.Count;
            all0 = Vector3.Min(all0, min); all1 = Vector3.Max(all1, min + size);
            Console.WriteLine($"  {members[k]}: probes {nx}x{ny}x{nz} over {min:0} .. {min + size:0}, ambient {c:0}");
        }
        btpb.Unk1C = all0; btpb.Unk28 = all1;
        string outDir = Path.Combine(Program.BuildDir, "map", $"{area}_00_00_00"); Directory.CreateDirectory(outDir);
        btpb.Write(Path.Combine(outDir, $"{area}_00_00_00_0000.btpb.dcx"));

        // lightmap table: empty (--gi off), else DS2's atlas rows for our lightmapped pieces (Ds2Gi)
        var giMode = Ds2Gi.ParseMode(args);
        var btab = BTAB.Read(Path.Combine(vanillaDir, $"{area}_00_00_00_0000.btab.dcx"));
        int vanillaEntries = btab.Entries.Count;
        btab.Entries.Clear();
        string giNote = "lightmap table emptied";
        if (giMode != Ds2Gi.Mode.Off)
        {
            var built = MSB3.Read(Path.Combine(Program.BuildDir, "map", "mapstudio", $"{area}_00_00_00.msb.dcx"));
            var (entries, rows, unmatched, noMat) = Ds2Gi.Btab(members, data, $"{area}_00_00_00", built);
            btab.Entries.AddRange(entries);
            giNote = $"lightmap table: {entries.Count} rows from {rows} DS2 atlas rows of placed parts ({unmatched} with no matching part, {noMat} on models built without lightmapped materials)";
            // the slot gparam (ds2-lighting's copy of a vanilla donor): Dominant Sharpness Offset 0 makes the DOL bake
            // non-directional (DOL2 sharpness 0), as DS2's GI is
            string gpPath = Path.Combine(Program.BuildDir, "param", "drawparam", $"{area}_00_0000.gparam.dcx");
            if (File.Exists(gpPath))
            {
                var gp = GPARAM.Read(gpPath);
                var ps = gp.Groups.Where(g => g.Name1.StartsWith("DominantLightMap")).SelectMany(g => g.Params).Where(p => p.Name2 == "Dominant Sharpness Offset").ToList();
                string old = string.Join(",", ps.SelectMany(p => p.Values).Distinct());
                foreach (var p in ps) for (int i = 0; i < p.Values.Count; i++) p.Values[i] = 0f;
                gp.Write(gpPath, new DCX.DcxDfltCompressionInfo(DCX.DfltCompressionPreset.DCX_DFLT_10000_24_9));   // as ds2-lighting writes it
                giNote += $"; gparam Dominant Sharpness Offset {old} -> 0";
            }
            else giNote += $"; ! no slot gparam {gpPath} (run ds2-lighting first): Sharpness Offset not set";
        }
        btab.Write(Path.Combine(outDir, $"{area}_00_00_00_0000.btab.dcx"));

        // reflection cubemaps: one per member, Lothric Castle's sunset exterior
        var donor = TPF.Read(Path.Combine(Program.DataDir, "map", "m30", "m30_envmap.tpf.dcx")).Textures.First(t => t.Name == "m30_00_GILM0000");
        var env = TPF.Read(Path.Combine(Program.DataDir, "map", area, $"{area}_envmap.tpf.dcx"));
        env.Textures.Clear();
        for (int k = 0; k < members.Count; k++)
            env.Textures.Add(new TPF.Texture { Name = $"{area}_00_GILM{k + 1}00", Format = donor.Format, Type = donor.Type, Mipmaps = donor.Mipmaps, Flags1 = donor.Flags1, Bytes = donor.Bytes });
        string envDir = Path.Combine(Program.BuildDir, "map", area); Directory.CreateDirectory(envDir);
        env.Write(Path.Combine(envDir, $"{area}_envmap.tpf.dcx"));

        // env points at member centres (vanilla m53's points, moved)
        string msbPath = Path.Combine(Program.BuildDir, "map", "mapstudio", $"{area}_00_00_00.msb.dcx");
        var msb = MSB3.Read(msbPath);
        var vanillaMsb = MSB3.Read(Path.Combine(Program.DataDir, "map", "mapstudio", $"{area}_00_00_00.msb.dcx"));
        msb.Regions.EnvironmentMapPoints.Clear();
        for (int k = 0; k < members.Count && k < vanillaMsb.Regions.EnvironmentMapPoints.Count; k++)
        {
            if (lo[k].X > hi[k].X) continue;
            var src = vanillaMsb.Regions.EnvironmentMapPoints.First(r => r.Name == $"Env_Point{k + 1}00");
            var pt = (MSB3.Region.EnvironmentMapPoint)src.DeepCopy();
            pt.Position = (lo[k] + hi[k]) / 2 + new Vector3(0, 5, 0);
            pt.ActivationPartName = null;
            msb.Regions.EnvironmentMapPoints.Add(pt);
        }
        msb.Write(msbPath);
        Console.WriteLine($"{area}: {btpb.Groups.Count} probe groups ({probes} probes), {giNote} ({vanillaEntries} vanilla entries dropped), {env.Textures.Count} reflection cubemaps + env points -> {outDir}, {envDir}");
        return 0;
    }
}

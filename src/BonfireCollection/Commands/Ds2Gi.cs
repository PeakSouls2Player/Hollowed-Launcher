using System.Numerics;
using Lordran.Tools.Textures;
using SoulsFormats;

namespace BonfireCollection.Commands;

/// <summary>
/// ds2-gi MAP [--gi off|bounce|bounce+sunmask|sun|sunopen] [--data DIR]: DS2's baked GI maps -> DS3 dominant-light lightmaps (DOL)
/// in the slot's gi_env_AA.tpfbhd (research: scratch\handoff\gi-port\RESEARCH.md, 2026-11-06).
/// DS2 (shader Flver_ColDifBumpGI, LightPrepass1): g_GITexture in model\map\gAA_BB_00_00.gibhd, one per model
/// (mNNNN_gi_00) plus per-part atlases (mNNNN_gi_00_atlasNNN, rows in atlasinfo.btab: part, atlas, UV offset/scale);
/// rgb = sqrt(indirect light), LDR; a = baked sun visibility (multiplies DS2's runtime sun). UV = the vertex's last UV.
/// DS3 (GXFlver_ColDifSpcBumpDOL): g_DOLTexture1 rgb^2 x per-texture float3 (TPF FloatStruct, vanilla: texels
/// normalised to the texture's own peak, floats = per-channel peak/tint) x gparam Dominant RGB/Colour Scale;
/// g_DOLTexture2 = dominant direction (rgb) + sharpness (a, + gparam Sharpness Offset). Lightmap UV = UV0.zw.
/// Conversion: L = (gi.rgb/255)^2 (x gi.a/255 with bounce+sunmask), S_c = max L_c, DOL1 = sqrt(L/S), floats = S x k
/// (k = 1 / the slot gparam's Dominant Colour Scale: DS2's bounce at 1:1); DOL2 = constant, sharpness 0 (ds2-env sets
/// the gparam's Sharpness Offset to 0, so the bake is non-directional like DS2's). Atlas IDs renumbered 0..n-1 per model
/// (vanilla DS3 never ships an _atlas1NN texture although btabs use 101-106). Names follow vanilla:
/// {AABB0000}_m{model}_gi_0000_00_dol_0{0,1}[_atlasNNN][_l]; _l = one mip level down, as vanilla ships for every map.
/// A model is lightmapped only when every placed part has data: a btab row whose atlas exists, or a real base map
/// (multi-placed models' base maps are 16x16 white placeholders). Off: nothing written, our gi_env removed.
/// </summary>
public static class Ds2Gi
{
    public enum Mode { Off, Bounce, BounceSunMask, Sun, SunOpen }

    /// <summary>--gi MODE, else env BC_GI, else bounce.</summary>
    public static Mode ParseMode(string[] args)
    {
        string? v = null;
        for (int i = 0; i < args.Length - 1; i++) if (args[i] == "--gi") v = args[i + 1];
        v ??= Environment.GetEnvironmentVariable("BC_GI");
        return (v is { Length: > 0 } ? v : "bounce").ToLowerInvariant() switch
        {
            "off" => Mode.Off,
            "bounce" => Mode.Bounce,
            "bounce+sunmask" or "sunmask" => Mode.BounceSunMask,
            "sun" or "sun+bounce" => Mode.Sun,
            "sunopen" or "sun+open" => Mode.SunOpen,
            var x => throw new ArgumentException($"--gi {x}: expected off, bounce, bounce+sunmask, sun or sunopen"),
        };
    }

    public sealed record Row(string Part, Vector3 Position, int Ds2Atlas, Vector2 Offset, Vector2 Scale, string Material);

    /// <summary>One placed DS2 map piece model of member K and how its GI converts.</summary>
    public sealed class Model
    {
        public int K;
        public string Map = "", Ds2 = "", Ds3 = "", Stem = "", Gibhd = "", Reason = "";
        public int Placed, PartsWithoutRow;
        public bool Lightmapped, UsesBase;
        public List<Row> Rows = new();
        public SortedDictionary<int, int> AtlasMap = new();   // DS2 atlas ID -> ours (0..n-1)
        public Dictionary<int, string> AtlasStem = new();      // DS2 atlas ID -> binder stem (case as stored)
    }

    public static string AreaCode(string target) => target[1..3] + target[4..6] + "0000";
    public static string DolName(string target, string ds3Model, int dol, int? atlas = null, bool low = false) =>
        $"{AreaCode(target)}_m{ds3Model}_gi_0000_00_dol_{dol:00}{(atlas is int a ? $"_atlas{a:000}" : "")}{(low ? "_l" : "")}";

    static string Stem(string binderName) => Path.GetFileName(binderName.Replace('\\', '/')).Split('.')[0];

    static Image DecodeFile(BXF4Reader r, BinderFileHeader h)
    {
        var b = r.ReadFile(h);
        var tex = TPF.Read(DCX.Is(b) ? DCX.Decompress(b).ToArray() : b).Textures[0];
        return Dds.Read(tex.Bytes).DecodeTop();
    }

    static readonly Dictionary<string, Dictionary<(int, string), Model>> PlanCache = new();

    /// <summary>Every placed map piece model of every member, keyed (member, DS2 model lower-case).</summary>
    public static Dictionary<(int K, string Ds2), Model> Plan(List<string> members, string data)
    {
        string key = string.Join("|", members) + "|" + data;
        if (PlanCache.TryGetValue(key, out var cached)) return cached;
        var plan = new Dictionary<(int, string), Model>();
        for (int k = 0; k < members.Count; k++)
        {
            string map = members[k];
            string gib = Path.Combine(data, "model", "map", $"g{map[1..]}.gibhd");
            var msb = MSB2.Read(Path.Combine(data, "map", map, map + ".msb"));
            var groups = msb.Parts.MapPieces.GroupBy(p => p.ModelName, StringComparer.OrdinalIgnoreCase).ToList();
            Model New(IGrouping<string, MSB2.Part.MapPiece> g) => new()
            {
                K = k, Map = map, Ds2 = g.Key, Ds3 = Ds2Group.Model(g.Key, k), Stem = g.Key.ToLowerInvariant() + "_gi_00", Gibhd = gib, Placed = g.Count(),
            };
            if (!File.Exists(gib)) { foreach (var g in groups) { var m = New(g); m.Reason = "no GI binder"; plan[(k, g.Key.ToLowerInvariant())] = m; } continue; }
            using var r = new BXF4Reader(gib, gib[..^3] + "bdt");
            var files = new Dictionary<string, BinderFileHeader>(StringComparer.OrdinalIgnoreCase);
            foreach (var h in r.Files) files.TryAdd(Stem(h.Name), h);
            var btab = files.TryGetValue("atlasinfo", out var bh) ? BTAB.Read(r.ReadFile(bh)) : new BTAB { Entries = new() };
            var rowsOf = btab.Entries.GroupBy(e => e.PartName).ToDictionary(g => g.Key, g => g.ToList());
            foreach (var g in groups)
            {
                var m = New(g);
                plan[(k, g.Key.ToLowerInvariant())] = m;
                bool baseReal = false;
                if (files.TryGetValue(m.Stem, out var baseH))
                {
                    var img = DecodeFile(r, baseH);
                    baseReal = !(img.Width <= 16 && img.Height <= 16 && img.Pixels.All(p => p.R >= 250 && p.G >= 250 && p.B >= 250));
                }
                var problems = new List<string>();
                foreach (var p in g)
                {
                    if (!rowsOf.TryGetValue(p.Name, out var rows))
                    {
                        m.PartsWithoutRow++;
                        if (baseReal) m.UsesBase = true;
                        else problems.Add($"{p.Name}: no btab row and {(files.ContainsKey(m.Stem) ? "the base map is a 16x16 placeholder" : "no base map")}");
                        continue;
                    }
                    if (rows.Select(x => (x.AtlasID, x.UVOffset, x.UVScale)).Distinct().Count() > 1) { problems.Add($"{p.Name}: btab rows disagree"); continue; }
                    var e = rows[0];
                    string atlasStem = $"{m.Stem}_atlas{e.AtlasID:000}";
                    if (!files.TryGetValue(atlasStem, out var ah)) { problems.Add($"{p.Name}: atlas {atlasStem} missing"); continue; }
                    m.AtlasStem[e.AtlasID] = Stem(ah.Name);
                    m.Rows.Add(new Row(p.Name, p.Position, e.AtlasID, e.UVOffset, e.UVScale, e.MaterialName));
                }
                int n = 0;
                foreach (int id in m.Rows.Select(x => x.Ds2Atlas).Distinct().OrderBy(x => x)) m.AtlasMap[id] = n++;
                m.Lightmapped = problems.Count == 0 && (m.UsesBase || m.Rows.Count > 0);
                m.Reason = problems.Count > 0 ? $"{problems.Count}/{m.Placed} parts without GI data, e.g. {problems[0]}" : !m.Lightmapped ? "no GI data" : "";
            }
        }
        PlanCache[key] = plan;
        return plan;
    }

    /// <summary>k: DS2's bounce at 1:1 through DS3's Dominant Colour Scale (slot gparam in the build, else its
    /// Rules\gparam.tsv donor).</summary>
    public static (float K, string From) Scale(string target)
    {
        string slot = $"{target[..6]}_0000";
        string built = Path.Combine(Program.BuildDir, "param", "drawparam", slot + ".gparam.dcx");
        string? path = File.Exists(built) ? built : null;
        if (path == null)
        {
            string rules = Path.Combine(AppContext.BaseDirectory, "Rules", "gparam.tsv");
            var row = File.Exists(rules) ? File.ReadLines(rules).Select(l => l.Split('\t')).FirstOrDefault(c => c.Length >= 2 && c[0] == slot) : null;
            if (row != null) path = Path.Combine(Program.DataDir, "param", "drawparam", row[1] + ".gparam.dcx");
        }
        if (path == null || !File.Exists(path)) return (1f, "no gparam found: k = 1");
        var gp = GPARAM.Read(path);
        var p = gp.Groups.Where(g => g.Name1.StartsWith("DominantLightMap")).SelectMany(g => g.Params).FirstOrDefault(x => x.Name2 == "Dominant Color Scale");
        if (p == null || p.Values.Count == 0 || p.Values[0] is not float cs || cs <= 0) return (1f, $"{Path.GetFileName(path)}: no Dominant Color Scale, k = 1");
        return (1f / cs, $"{Path.GetFileName(path)} Dominant Color Scale {cs}");
    }

    public static int Run(string[] args)
    {
        string map = args[1], data = Ds2Collision.DefaultData;
        for (int i = 2; i < args.Length - 1; i++) if (args[i] == "--data") data = args[i + 1];
        var mode = ParseMode(args);
        string target = MapIds.Target("ds2-" + map), area = target[..3];
        var members = Ds2Group.Members(target);
        if (members.Count == 0) members.Add(map);
        string outDir = Path.Combine(Program.BuildDir, "map", area);
        string bhd = Path.Combine(outDir, $"gi_env_{area}.tpfbhd"), bdt = Path.ChangeExtension(bhd, ".tpfbdt");
        if (mode == Mode.Off)
        {
            bool had = File.Exists(bhd);
            if (had) { File.Delete(bhd); if (File.Exists(bdt)) File.Delete(bdt); }
            Console.WriteLine($"{area}: --gi off: no lightmaps{(had ? $" (removed our {Path.GetFileName(bhd)}; vanilla's applies, unused)" : "")}");
            return 0;
        }
        var plan = Plan(members, data);
        var (k, kFrom) = Scale(target);

        // jobs: (model, our atlas or null, binder, stem)
        var jobs = new List<(Model M, int? Atlas, string Stem)>();
        foreach (var m in plan.Values.Where(m => m.Lightmapped).OrderBy(m => m.Ds3))
        {
            if (m.UsesBase) jobs.Add((m, null, m.Stem));
            foreach (var (ds2Id, ours) in m.AtlasMap) jobs.Add((m, ours, m.AtlasStem[ds2Id]));
        }
        var outTex = new System.Collections.Concurrent.ConcurrentDictionary<string, (byte[] Dds, float[]? Floats)>(StringComparer.OrdinalIgnoreCase);
        var log = new System.Collections.Concurrent.ConcurrentBag<string>();
        var dol2Cache = new System.Collections.Concurrent.ConcurrentDictionary<(int, int), byte[]>();
        foreach (var byBinder in jobs.GroupBy(j => j.M.Gibhd))
        {
            using var r = new BXF4Reader(byBinder.Key, byBinder.Key[..^3] + "bdt");
            var files = new Dictionary<string, BinderFileHeader>(StringComparer.OrdinalIgnoreCase);
            foreach (var h in r.Files) files.TryAdd(Stem(h.Name), h);
            // read sequentially (one reader), encode in parallel
            var src = byBinder.Select(j => (j, Img: DecodeFile(r, files[j.Stem]))).ToList();
            Parallel.ForEach(src, s =>
            {
                var (j, img) = s;
                int w = img.Width, h = img.Height, n = w * h;
                var L = new float[n * 3];
                float[] S = { 1e-4f, 1e-4f, 1e-4f };
                for (int i = 0; i < n; i++)
                {
                    var p = img.Pixels[i];
                    float a = mode == Mode.BounceSunMask ? p.A / 255f : 1f;
                    for (int c = 0; c < 3; c++)
                    {
                        float v = (c == 0 ? p.R : c == 1 ? p.G : p.B) / 255f;
                        float l = v * v * a;
                        L[i * 3 + c] = l; if (l > S[c]) S[c] = l;
                    }
                }
                var dol1 = new Image(w, h);
                for (int i = 0; i < n; i++)
                {
                    byte E(int c) => (byte)Math.Clamp(MathF.Round(255f * MathF.Sqrt(L[i * 3 + c] / S[c])), 0, 255);
                    dol1.Pixels[i] = new Rgba(E(0), E(1), E(2), LightMask(mode, img.Pixels[i].A));
                }
                var chain = dol1.MipChain();
                var floats = new[] { S[0] * k, S[1] * k, S[2] * k };
                string n0 = DolName(target, j.M.Ds3, 0, j.Atlas), n1 = DolName(target, j.M.Ds3, 1, j.Atlas);
                outTex[n0] = (Textures.WriteDx10(w, h, chain.Select(Bc7.Encode).ToList(), Textures.BC7_UNORM), floats);
                outTex[DolName(target, j.M.Ds3, 0, j.Atlas, true)] = (Textures.WriteDx10(chain[1].Width, chain[1].Height, chain.Skip(1).Select(Bc7.Encode).ToList(), Textures.BC7_UNORM), floats);
                int w2 = Math.Max(4, w / 2), h2 = Math.Max(4, h / 2);
                outTex[n1] = (dol2Cache.GetOrAdd((w2, h2), _ => Dol2(w2, h2)), null);
                outTex[DolName(target, j.M.Ds3, 1, j.Atlas, true)] = (dol2Cache.GetOrAdd((Math.Max(4, w2 / 2), Math.Max(4, h2 / 2)), wh => Dol2(wh.Item1, wh.Item2)), null);
                log.Add($"{n0}\t{j.M.Map}\t{j.M.Ds2}\t{j.Stem}\t{w}x{h}\t{floats[0]:0.#####},{floats[1]:0.#####},{floats[2]:0.#####}");
            });
        }

        Directory.CreateDirectory(outDir);
        var arch = new BXF4 { Version = "07D7R6", Format = Binder.Format.IDs | Binder.Format.Names1 | Binder.Format.Names2 | Binder.Format.Compression, Unicode = true, Extended = 4, Files = new() };
        int id = 0;
        foreach (var (name, (dds, floats)) in outTex.OrderBy(x => x.Key, StringComparer.OrdinalIgnoreCase))
        {
            var t = new TPF.Texture { Name = name, Format = 102, Type = TPF.TexType.Texture, Mipmaps = (byte)BitConverter.ToInt32(dds, 28), Bytes = dds };
            if (floats != null) t.FloatStruct = new TPF.FloatStruct { Unk00 = 1020, Values = floats.ToList() };
            var tpf = new TPF { Platform = TPF.TPFPlatform.PC, Encoding = 1, Flag2 = 3, Textures = new() { t } };
            arch.Files.Add(new BinderFile(Binder.FileFlags.Flag1, id++, $"{name}.tpf.dcx", DCX.Compress(tpf.Write(), new DCX.DcxDfltCompressionInfo(DCX.DfltCompressionPreset.DCX_DFLT_10000_44_9))));
        }
        arch.Write(bhd, bdt);
        string tsv = Path.Combine(Program.BuildDir, $"ds2-gi-{map}.tsv");
        File.WriteAllLines(tsv, new[] { "dol_00 texture\tDS2 map\tDS2 model\tDS2 GI texture\tsize\tfloats (S x k)" }.Concat(log.OrderBy(x => x)));
        var lm = plan.Values.Where(m => m.Lightmapped).ToList();
        Console.WriteLine($"{area}: --gi {mode}: {lm.Count}/{plan.Count} placed models lightmapped ({lm.Count(m => m.UsesBase)} use their own map, {lm.Sum(m => m.AtlasMap.Count)} atlases, {lm.Sum(m => m.Rows.Count)} atlas parts); " +
            $"{jobs.Count} DS2 GI maps -> {outTex.Count} textures in {bhd}; k = {k:0.###} ({kFrom}); list {tsv}");
        foreach (var m in plan.Values.Where(m => !m.Lightmapped && m.Reason.Contains("parts without")).OrderBy(m => m.K).ThenBy(m => m.Ds2))
            Console.WriteLine($"  not lightmapped: {m.Map} {m.Ds2} (placed {m.Placed}): {m.Reason}");
        return 0;
    }

    /// <summary>DOL1.a = DS3's per-texel light mask (RESEARCH.md section 7): the G-buffer shader writes it to GBuffer1.z,
    /// GXRend_CompositeShadowMask turns it into shadow-mask z = FC_Mult.z * a + FC_Add.z, and the shadowed sun
    /// (GXLightAcc_DDirLightShadowed1) multiplies Dir light 0 by that; gparam LightSet "LightMask Influence" = 1 in m30 and
    /// in our m53, so a = 0 shuts the real-time sun off on every _l surface (the bounce/bounce+sunmask builds).
    /// 1 = lit (vanilla: higher on up-/sun-facing texels; probe LightMask 1022 on exposed probes, 0 on buried ones).
    /// Sun: DS2's GI alpha (baked sun visibility, the same meaning); SunOpen: 255 (sun everywhere, DS3's real-time shadows
    /// only); older modes: 0, as before.</summary>
    static byte LightMask(Mode mode, byte ds2Alpha) => mode switch { Mode.Sun => ds2Alpha, Mode.SunOpen => 255, _ => 0 };

    /// <summary>DOL2 for a non-directional bake: direction (0.5, 1, 0.5) (unused at sharpness 0), sharpness 0.</summary>
    static byte[] Dol2(int w, int h)
    {
        var img = new Image(w, h);
        for (int i = 0; i < img.Pixels.Length; i++) img.Pixels[i] = new Rgba(128, 255, 128, 0);
        var chain = img.MipChain();
        return Textures.WriteDx10(w, h, chain.Select(Bc7.Encode).ToList(), Textures.BC7_UNORM);
    }

    /// <summary>The slot's lightmap table from DS2's atlasinfo rows (ds2-env): DS2 part -> our part by model and
    /// position (ds2-msb places member parts at DS2 position + PartDelta), AtlasID renumbered, offset/scale as DS2's.
    /// One row per part, as vanilla DS3; material = the built model's first lightmapped material.</summary>
    public static (List<BTAB.Entry> Entries, int Rows, int Unmatched, int NoMaterial) Btab(List<string> members, string data, string target, MSB3 msb)
    {
        var entries = new List<BTAB.Entry>();
        int rows = 0, unmatched = 0, noMat = 0;
        foreach (var m in Plan(members, data).Values.Where(m => m.Lightmapped && m.Rows.Count > 0).OrderBy(m => m.Ds3))
        {
            string model = "m" + m.Ds3;
            string path = Path.Combine(Program.BuildDir, "map", target, $"{target}_{m.Ds3}.mapbnd.dcx");
            string? mat = null;
            if (File.Exists(path))
            {
                var fl = FLVER2.Read(BND4.Read(path).Files.First(f => f.Name.EndsWith(".flver", StringComparison.OrdinalIgnoreCase)).Bytes);
                mat = fl.Materials.FirstOrDefault(x => x.MTD.Contains("_l.mtd") || x.MTD.Contains("_l_al.mtd"))?.Name;
            }
            if (mat == null) { noMat += m.Rows.Count; continue; }
            var cands = msb.Parts.MapPieces.Where(p => p.ModelName == model).ToList();
            var delta = Ds2Group.PartDelta(m.Map, data);
            foreach (var r in m.Rows)
            {
                rows++;
                var pos = r.Position + delta;
                var best = cands.OrderBy(p => Vector3.DistanceSquared(p.Position, pos)).FirstOrDefault();
                if (best == null || Vector3.Distance(best.Position, pos) > 0.05f) { unmatched++; continue; }
                entries.Add(new BTAB.Entry { PartName = best.Name, MaterialName = mat, AtlasID = m.AtlasMap[r.Ds2Atlas], UVOffset = r.Offset, UVScale = r.Scale });
            }
        }
        return (entries, rows, unmatched, noMat);
    }
}

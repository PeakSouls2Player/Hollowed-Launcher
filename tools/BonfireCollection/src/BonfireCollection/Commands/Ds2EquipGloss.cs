using SoulsFormats;

namespace BonfireCollection.Commands;

/// <summary>
/// ds2-equip-gloss [--weapons] [--armor] [--only DS3MODEL ...] [--data DIR]: re-encodes the gloss and reflectance of the
/// DS2 weapon/shield (wp_a_4000.., 5600..) and armour (hd/bd/am/lg_?_1300..1899) parts already built in
/// data\ds3-build\parts, by the rules Ds2Weapons/Ds2Armor now apply when converting (Textures: DS3 reads shininess from
/// the normal map's B; DS2's _s is R = specular intensity, G = gloss). Only the normal and reflectance textures and the
/// materials' reflectance paths change: geometry, dummies (staff turns), restyled layouts stay as built. Rerunnable.
/// Normals pair with DS2's _s by name (X_n -> X_s in the same binder); with no _s, B = Textures.EquipGloss.
/// </summary>
public static class Ds2EquipGloss
{
    static readonly DCX.DcxDfltCompressionInfo Dcx = new(DCX.DfltCompressionPreset.DCX_DFLT_10000_44_9);
    static readonly (string Folder, string Ds2, string Ds3)[] Slots = { ("head", "hd", "hd"), ("body", "bd", "bd"), ("arm", "am", "am"), ("leg", "lg", "lg") };

    public static int Run(string[] args)
    {
        string data = Ds2Collision.DefaultData; bool weapons = args.Contains("--weapons"), armor = args.Contains("--armor");
        if (!weapons && !armor) weapons = armor = true;
        var only = new HashSet<string>();
        for (int i = 1; i < args.Length; i++) { if (args[i] == "--data") data = args[++i]; else if (args[i] == "--only") while (i + 1 < args.Length && !args[i + 1].StartsWith("--")) only.Add(args[++i]); }
        string parts = Path.Combine(Program.BuildDir, "parts"), rules = Path.Combine(AppContext.BaseDirectory, "Rules");
        var jobs = new List<(string Built, string Source, bool Armor)>();
        if (weapons)
            foreach (var c in File.ReadLines(Path.Combine(rules, "ds2-weapon-models.tsv")).Where(l => l.Length > 0 && l[0] != '#').Select(l => l.Split('\t')))
            {
                string src = Path.Combine(data, "model", "parts", c[0], $"{(c[0] == "weapon" ? "wp" : "sd")}_{c[1]}_m.bnd");
                jobs.Add((Path.Combine(parts, $"wp_a_{c[2]}.partsbnd.dcx"), src, false));
            }
        if (armor)
            foreach (var c in File.ReadLines(Path.Combine(rules, "ds2-armor-models.tsv")).Where(l => l.Length > 0 && l[0] != '#').Select(l => l.Split('\t')))
                foreach (var (folder, p2, p3) in Slots)
                    foreach (string g in new[] { "m", "f" })
                        jobs.Add((Path.Combine(parts, $"{p3}_{g}_{c[1]}.partsbnd.dcx"), Path.Combine(data, "model", "parts", folder, $"{p2}_{c[0]}_{g}.bnd"), true));
        jobs = jobs.Where(j => File.Exists(j.Built) && File.Exists(j.Source) && (only.Count == 0 || only.Contains(Path.GetFileName(j.Built)[5..9]))).ToList();

        var common = new Dictionary<string, TPF.Texture>(StringComparer.OrdinalIgnoreCase);
        if (armor)
            foreach (var f in BND4.Read(Path.Combine(data, "model", "parts", "common.commonbnd.dcx")).Files.Where(f => f.Name.EndsWith(".tpf", StringComparison.OrdinalIgnoreCase)))
                foreach (var t in TPF.Read(DCX.Is(f.Bytes) ? DCX.Decompress(f.Bytes) : f.Bytes).Textures) common.TryAdd(t.Name, t);

        int ok = 0, failed = 0, normals = 0, refl = 0;
        var problems = new System.Collections.Concurrent.ConcurrentBag<string>();
        Parallel.ForEach(jobs, j =>
        {
            try
            {
                var (n, r) = Patch(j.Built, j.Source, j.Armor ? common : null);
                Interlocked.Add(ref normals, n); Interlocked.Add(ref refl, r); Interlocked.Increment(ref ok);
            }
            catch (Exception e) { problems.Add($"{Path.GetFileName(j.Built)}: {e.GetType().Name} {e.Message}"); Interlocked.Increment(ref failed); }
        });
        Console.WriteLine($"DS2 equipment gloss: {ok} parts ({normals} normals, {refl} reflectance maps from DS2 _s), {failed} failed -> {parts}");
        foreach (var x in problems.Take(20)) Console.WriteLine("  " + x);
        return failed > 0 ? 2 : 0;
    }

    static (int Normals, int Refl) Patch(string built, string source, Dictionary<string, TPF.Texture> common)
    {
        var src = new Dictionary<string, TPF.Texture>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in BND4.Read(source).Files.Where(f => f.Name.Contains(".tpf", StringComparison.OrdinalIgnoreCase)))
            foreach (var t in TPF.Read(DCX.Is(f.Bytes) ? DCX.Decompress(f.Bytes) : f.Bytes).Textures) src.TryAdd(t.Name, t);
        if (common != null) foreach (var (k, t) in common) src.TryAdd(k, t);
        string Spec(string normal) => normal.EndsWith("_n", StringComparison.OrdinalIgnoreCase) && src.ContainsKey(normal[..^2] + "_s") ? normal[..^2] + "_s" : "";

        var bnd = BND4.Read(built);
        var tf = bnd.Files.First(f => f.ID == 100); var ff = bnd.Files.First(f => f.ID == 200);
        var tpf = TPF.Read(tf.Bytes); var fl = FLVER2.Read(ff.Bytes);
        int normals = 0, refl = 0;
        var reflDone = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var t in tpf.Textures)
        {
            byte[] b = null;
            if (t.Name.EndsWith("_flat_n", StringComparison.OrdinalIgnoreCase)) b = Textures.FlatNormal(Textures.EquipGloss);
            else if (src.TryGetValue(t.Name, out var s) && (s.Format == 23 || t.Name.EndsWith("_n", StringComparison.OrdinalIgnoreCase)))
            {
                string sp = Spec(t.Name); byte[] sb = sp == "" ? null : src[sp].Bytes;
                b = s.Format == 23 ? Textures.NormalDxt5nm(s.Bytes, sb, Textures.EquipGloss) : Textures.Normal(s.Bytes, sb, Textures.EquipGloss);
            }
            if (b != null) { t.Bytes = b; t.Format = Textures.TpfFormat(b); normals++; }
        }
        foreach (var m in fl.Materials)
        {
            var nt = m.Textures.FirstOrDefault(x => (x.ParamName == "g_BumpmapTexture" || x.ParamName.Contains("NormalMap")) && !string.IsNullOrEmpty(x.Path));
            var rt = m.Textures.FirstOrDefault(x => x.ParamName == "g_SpecularTexture" || x.ParamName.Contains("ReflectanceMap"));
            if (nt == null || rt == null) continue;
            string sp = Spec(Path.GetFileNameWithoutExtension(nt.Path.Replace('\\', '/')));
            if (sp == "") continue;
            string rn = sp + "_refl";
            // re-encoded on every run (an existing _refl is replaced: the gloss cap of 2026-11-17 must reach parts built before it)
            if (!reflDone.Contains(rn))
            {
                var b = Textures.Ds2Reflectance(src[sp].Bytes);
                var have = tpf.Textures.FirstOrDefault(x => x.Name.Equals(rn, StringComparison.OrdinalIgnoreCase));
                if (have != null) { have.Bytes = b; have.Format = Textures.TpfFormat(b); }
                else tpf.Textures.Add(new TPF.Texture { Name = rn, Format = Textures.TpfFormat(b), Type = TPF.TexType.Texture, Bytes = b });
                reflDone.Add(rn); refl++;
            }
            string old = rt.Path ?? "";
            int slash = old.LastIndexOf('\\');
            rt.Path = (slash >= 0 ? old[..(slash + 1)] : "") + rn + (old.EndsWith(".tif", StringComparison.OrdinalIgnoreCase) ? ".tif" : ".tga");
        }
        tf.Bytes = tpf.Write(); ff.Bytes = fl.Write();
        bnd.Write(built, Dcx);
        bnd.Write(built.Replace(".partsbnd.dcx", "_l.partsbnd.dcx"), Dcx);
        return (normals, refl);
    }
}

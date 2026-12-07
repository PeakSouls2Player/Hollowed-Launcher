using System.Reflection;
using SoulsFormats;
using D2 = SoulsFormats.FFXDLSE;
using F1 = SoulsFormats.FXR1;

namespace GearPort.Fx;

/// <summary>
/// port-ds3-fx-from-ds2: DS2 SotFS spell effects (FFXDLSE .ffx) rebuilt as DS3 effects (FXR3), through the DSR → DS3
/// converter (<see cref="DsrToDs3Fx"/>): DS2's action calls (Param38: action id + its ordered params) carry the same action
/// numbers and the same field order as DS1's typed action data (docs/fx-port-study.md, "DS1 and DS2 are one effect
/// model"), so an adapter reads them into DS1 typed action data (by parameter position) and the rest is shared. --dump writes the DS2
/// effects as text (out\ds3\sfx-ds2\dump\).
/// </summary>
public static class Ds2ToDs3Fx
{
    public static string Ds2Sfx => Path.Combine(Program.Paths.GetValueOrDefault("ds2-game") ?? DefaultDs2Game, "sfx");
    const string DefaultDs2Game = @"C:\Program Files (x86)\Steam\steamapps\common\Dark Souls II Scholar of the First Sin\Game";

    /// <summary>Every DS2 effect and texture in sfx9999 (+ _Append, which wins): effect id → ffx, texture id → tpf.</summary>
    public static (Dictionary<int, byte[]> Effects, Dictionary<int, byte[]> Textures) Load()
    {
        var fx = new Dictionary<int, byte[]>(); var tex = new Dictionary<int, byte[]>();
        foreach (string b in new[] { "sfx9999.ffxbnd.dcx", "sfx9999_Append.ffxbnd.dcx", "sfx9999res.ffxbnd", "sfx9999res_Append.ffxbnd" })
        {
            string p = Path.Combine(Ds2Sfx, b);
            if (!File.Exists(p)) continue;
            foreach (var f in BND4.Read(p).Files)
            {
                string n = Path.GetFileName(f.Name.Replace('\\', '/'));
                int id = Num(n);
                if (n.EndsWith(".ffx", StringComparison.OrdinalIgnoreCase)) fx[id] = f.Bytes;
                else if (n.EndsWith(".tpf", StringComparison.OrdinalIgnoreCase)) tex[id] = f.Bytes;
            }
        }
        return (fx, tex);
    }

    // --fx-variant NAME: outputs in out/ds3/sfx-ds2-NAME (fx-test variants side by side)
    public static string OutDir => Path.Combine(Program.Paths["out"], "ds3", "sfx-ds2" + (Program.Paths.GetValueOrDefault("fx-variant") is { Length: > 0 } v ? "-" + v : ""));
    // Production (2026-11-04, b2l: variant E draws Fire Snake's ground flame) = BC7 textures, the template's additive blend
    // and Black Serpent's emitter slots; the options below override it for test variants.
    // --bc7 1|0 (default 1): DS2's DXT textures re-encoded as BC7 (fx-test3: DXT5 drew almost nothing); --second-texture 1:
    // 15001 draws with its second texture instead of the first (the first may be a mask)
    static bool ToBc7 => Program.Paths.GetValueOrDefault("bc7", "1") == "1";
    static int Tex15001 => Program.Paths.GetValueOrDefault("second-texture") == "1" ? 2 : 1;
    // --ds2-blend template (default) | ds2 | N: the blend written for 15001 / 15000. batch2 (2026-11-03): DS2's 2 drew Fire
    // Snake as black / grey smoke in DS3 (2 = normal there); "template" keeps the DS3 template slot's own blend (4, additive).
    static int Ds2Blend(int ds2) => Program.Paths.GetValueOrDefault("ds2-blend", "template") switch
    {
        "ds2" => ds2,
        "template" => -1,
        var v => int.Parse(v),
    };
    public static string MapTsv => Path.Combine(OutDir, "fx-map-ds2.tsv");
    const string OverrideBinder = "frpg_sfxbnd_commoneffects";
    /// <summary>First DS3 effect id of the DS2 conversions (after port-ds3-fx-from-dsr's 900000/900001).</summary>
    public const int EffectBase = 900002;

    /// <summary>The effects ported: DS2 id, the DS3 spell whose first bullet effect is the template, role.</summary>
    public static readonly (int Ds2, int TemplateMagic, string Role)[] Jobs =
    [
        (5675, 2407000, "Fire Snake bullet (DS2 BulletParam 33300010 bulletSfxId, spawned at every step of 33300000's chain; no explosionSfxId anywhere in it)"),
        // 2026-11-05, the first bulletSfxId of each tree (the one fx=ds2 takes; GearPort row ds2 BulletParam):
        (5147, 1740000, "Lifedrain Patch patch (DS2 BulletParam 35080001 bulletSfxId; its explosionSfxId 5296 and 35080000's muzzle 5378 not ported)"),
        (5138, 1651000, "Repel (DS2 BulletParam 34080000 bulletSfxId)"),
        (5106, 2455000, "Flame Swathe (DS2 BulletParam 33150001 bulletSfxId; 33150000's muzzle 5377 not ported)"),
    ];

    /// <summary>fx-map-ds2.tsv: DS2 effect id → (converted DS3 effect id, the DS3 template effect it replaces); empty when
    /// the command has not run.</summary>
    public static Dictionary<int, (int Ds3, int Template)> Map()
    {
        var map = new Dictionary<int, (int, int)>();
        if (!File.Exists(MapTsv)) return map;
        foreach (var c in File.ReadLines(MapTsv).Skip(1).Select(l => l.Split('\t')))
            if (c.Length >= 3 && int.TryParse(c[0], out int d) && int.TryParse(c[1], out int t) && int.TryParse(c[2], out int tpl)) map[d] = (t, tpl);
        return map;
    }

    public static int Run(string[] args)
    {
        // production: DS2 billboards into the template's emitter billboard slots (DsrToDs3Fx --proto-slot), unless asked otherwise
        Program.Paths.TryAdd("proto-slot", "emitter");
        var (fx, tex) = Load();
        if (args.Contains("--dump"))
        {
            string dd = Path.Combine(OutDir, "dump");
            Directory.CreateDirectory(dd);
            foreach (int id in args.SkipWhile(a => a != "--dump").Skip(1).Select(a => int.TryParse(a, out int v) ? v : -1).Where(v => v > 0))
                if (fx.TryGetValue(id, out var b)) File.WriteAllLines(Path.Combine(dd, $"ds2-f{id:D8}.txt"), Dump(FFXDLSE.Read(b)));
            Console.WriteLine($"dump: {dd} ({fx.Count} DS2 effects, {tex.Count} textures read)");
            return 0;
        }
        // --dump-tpf BINDER ID... (0 = every BC7 one): the TPF headers of a resource binder's textures (format, flags, mips, DDS)
        if (args.Contains("--dump-tpf"))
        {
            var rest = args.SkipWhile(a => a != "--dump-tpf").Skip(1).ToList();
            var ids = rest.Skip(1).Select(a => int.TryParse(a, out int v) ? v : -1).Where(v => v >= 0).ToHashSet();
            var bnd = BND4.Read(rest[0]);
            Console.WriteLine($"binder {Path.GetFileName(rest[0])}: {bnd.Files.Count} files, first name {bnd.Files[0].Name}, flags {bnd.Files[0].Flags}");
            foreach (var f in bnd.Files.Where(f => ids.Contains(DsrToDs3Fx.Num(f.Name)) || ids.Contains(0)))
            {
                var tpf = TPF.Read(f.Bytes);
                foreach (var t in tpf.Textures.Where(t => !ids.Contains(0) || t.Format == 102).Take(ids.Contains(0) ? 1 : 99))
                    Console.WriteLine($"{f.ID}\t{f.Name}\tflags {f.Flags}\ttpf platform {tpf.Platform} enc {tpf.Encoding} flag2 {tpf.Flag2} comp {tpf.Compression}\ttex {t.Name} format {t.Format} type {t.Type} mips {t.Mipmaps} flags1 {t.Flags1} header {(t.Header == null ? "-" : "set")} dds {DsrToDs3Fx.DdsKey(t.Bytes)} {t.Bytes.Length} B");
                if (ids.Contains(0) && tpf.Textures.Any(t => t.Format == 102)) ids.Remove(-2);
            }
            return 0;
        }
        // --dump-ds3 BINDER ID...: DS3 effects (FXR3) of an effect binder as text into OutDir\dump (e.g. a template beside our conversion)
        if (args.Contains("--dump-ds3"))
        {
            string dd = Path.Combine(OutDir, "dump");
            Directory.CreateDirectory(dd);
            var rest = args.SkipWhile(a => a != "--dump-ds3").Skip(1).ToList();
            var ids = rest.Skip(1).Select(a => int.TryParse(a, out int v) ? v : -1).Where(v => v > 0).ToHashSet();
            foreach (var f in BND4.Read(rest[0]).Files.Where(f => ids.Contains(DsrToDs3Fx.Num(f.Name))))
                File.WriteAllLines(Path.Combine(dd, $"ds3-f{DsrToDs3Fx.Num(f.Name):D9}{Path.GetFileNameWithoutExtension(rest[0]).Split('_')[0]}.txt"), DsrToDs3Fx.DumpDs3(FXR3.Read(f.Bytes)));
            Console.WriteLine($"dump: {dd}");
            return 0;
        }
        // --find-ds3 BINDER ACTION: the DS3 effects of an effect binder that use an action (e.g. 605, a model particle), with
        // that action's first int fields (diagnostics: a donor slot and model for a DS1 action the templates lack)
        if (args.Contains("--find-ds3"))
        {
            var rest = args.SkipWhile(a => a != "--find-ds3").Skip(1).ToList();
            int want = int.Parse(rest[1]);
            foreach (var f in BND4.Read(rest[0]).Files.Where(f => f.Name.EndsWith(".fxr")))
            {
                FXR3 x;
                try { x = FXR3.Read(f.Bytes); } catch { continue; }
                var hits = DsrToDs3Fx.Actions(x).Where(a => a.Id == want).ToList();
                if (hits.Count > 0)
                    Console.WriteLine($"f{DsrToDs3Fx.Num(f.Name):D9}: {hits.Count} x {want}; fields1 " +
                        string.Join(" | ", hits.Take(3).Select(a => string.Join(",", a.Fields1.Take(6).Select(v => v is FXR3.Field.FieldInt i ? i.Value.ToString() : v is FXR3.Field.FieldFloat fl ? fl.Value.ToString("0.##") : "?")))));
            }
            return 0;
        }
        // --models BINDER [ID...]: the FLVER models of an sfx binder (DS3 resource binder, BND4, or DSR's combined BND3) with
        // vertices, size and material / texture names (diagnostics: what a DS1 model particle draws, and the closest DS3 one)
        if (args.Contains("--models"))
        {
            var rest = args.SkipWhile(a => a != "--models").Skip(1).ToList();
            var ids = rest.Skip(1).Select(a => int.TryParse(a, out int v) ? v : -1).Where(v => v > 0).ToHashSet();
            var files = BND4.Is(rest[0]) ? BND4.Read(rest[0]).Files : BND3.Read(rest[0]).Files;
            foreach (var f in files.Where(f => f.Name.EndsWith(".flver", StringComparison.OrdinalIgnoreCase) && (ids.Count == 0 || ids.Contains(DsrToDs3Fx.Num(f.Name)))))
            {
                try
                {
                    var m = FLVER2.Read(f.Bytes);
                    var vs = m.Meshes.SelectMany(x => x.Vertices).Select(v => v.Position).ToList();
                    string size = vs.Count == 0 ? "-" : $"{vs.Max(v => v.X) - vs.Min(v => v.X):0.##} x {vs.Max(v => v.Y) - vs.Min(v => v.Y):0.##} x {vs.Max(v => v.Z) - vs.Min(v => v.Z):0.##}";
                    string mats = string.Join("; ", m.Materials.Select(x => $"{Path.GetFileName(x.MTD)} [{string.Join(",", x.Textures.Select(t => Path.GetFileNameWithoutExtension(t.Path)).Where(t => t.Length > 0))}]"));
                    Console.WriteLine($"{Path.GetFileName(f.Name)}: v{m.Header.Version:X} {vs.Count} verts, {size}; {mats}");
                }
                catch (Exception e) { Console.WriteLine($"{Path.GetFileName(f.Name)}: unreadable ({e.GetType().Name})"); }
            }
            return 0;
        }
        Directory.CreateDirectory(OutDir);
        var report = new List<string> { $"port-ds3-fx-from-ds2 {DateTime.Now:yyyy-MM-dd HH:mm}", "", $"DS2 sfx: {Ds2Sfx} ({fx.Count} effects, {tex.Count} textures)" };

        // ---- DS3 binders: ids in use, texture formats, action vocabulary (as port-ds3-fx-from-dsr)
        string ds3Sfx = Path.Combine(Program.Paths["data"], "ds3", "sfx");
        var effBnds = Directory.GetFiles(ds3Sfx, "*_effect.ffxbnd.dcx").ToList();
        var resBnds = Directory.GetFiles(ds3Sfx, "*_resource.ffxbnd.dcx").ToList();
        var usedFx = new HashSet<int>(); var usedTex = new HashSet<int>(); var known = new SortedSet<int>();
        var fmtByDds = new Dictionary<string, Dictionary<byte, int>>();
        var ds3Files = new Dictionary<int, BinderFile>();
        foreach (var p in effBnds)
            foreach (var f in BND4.Read(p).Files.Where(f => f.Name.EndsWith(".fxr", StringComparison.OrdinalIgnoreCase)))
            {
                int id = DsrToDs3Fx.Num(f.Name);
                usedFx.Add(id); ds3Files.TryAdd(id, f);
                if (p.Contains("commoneffects")) try { foreach (var a in DsrToDs3Fx.Actions(FXR3.Read(f.Bytes))) known.Add(a.Id); } catch { }
            }
        foreach (var p in resBnds)
            foreach (var f in BND4.Read(p).Files.Where(f => f.Name.EndsWith(".tpf", StringComparison.OrdinalIgnoreCase)))
            {
                usedTex.Add(DsrToDs3Fx.Num(f.Name));
                if (!p.Contains("commoneffects")) continue;
                foreach (var t in TPF.Read(f.Bytes).Textures)
                {
                    var key = DsrToDs3Fx.DdsKey(t.Bytes);
                    if (!fmtByDds.TryGetValue(key, out var c)) fmtByDds[key] = c = new();
                    c[t.Format] = c.GetValueOrDefault(t.Format) + 1;
                }
            }
        // texture block: the first free 1000-block below the DSR conversions' (89000)
        for (int b = 88000; b >= 60000; b -= 1000)
            if (!Enumerable.Range(b, 1000).Any(usedTex.Contains)) { DsrToDs3Fx.TexBase = b; break; }
        int clash = Enumerable.Range(EffectBase, Jobs.Length).Count(usedFx.Contains);
        report.Add($"DS3 binders: {effBnds.Count} effect, {resBnds.Count} resource; effect ids {EffectBase}-{EffectBase + Jobs.Length - 1} ({clash} in use), textures {DsrToDs3Fx.TexBase}-{DsrToDs3Fx.TexBase + 999}");
        if (clash > 0) { File.WriteAllLines(Path.Combine(OutDir, "report.txt"), report); return 2; }

        // ---- templates: the DS3 spell's first bullet with an effect (vanilla regulation)
        var ds3 = GameParams.LoadDs3(Program.Paths["ds3-reg"], Program.Paths["smithbox"]);
        var texMap = new SortedDictionary<int, int>();
        var outFx = new List<(int Id, byte[] Bytes, int Ds2, int Tpl)>();
        int k = 0;
        foreach (var (ds2Id, tm, role) in Jobs)
        {
            int id = EffectBase + k++;
            var chain = ds3["Magic"][tm] is { } m ? DsrSpells.Ds3Chain(ds3, m) : [];
            // the first effect the template spell's bullets show (sfxIdBullet, else sfxIdHit, else sfxIdFlick): Black Serpent has no
            // sfxIdBullet (-1 on every bullet), its fire is the hit effect each step leaves
            string[] sfxFields = ["sfxIdBullet", "sfxIdHit", "sfxIdFlick"];
            int tpl = sfxFields.SelectMany(f => chain.Select(b => Cells.I(b, f))).FirstOrDefault(s => s > 0 && ds3Files.ContainsKey(s));
            report.Add(""); report.Add($"== DS2 f{ds2Id:D8} -> DS3 f{id:D9} ({role}); template f{tpl:D9} (DS3 Magic {tm}'s bullets: {string.Join(", ", chain.Select(b => $"{b.ID} " + string.Join("/", sfxFields.Select(f => Cells.I(b, f)))))} as bullet/hit/flick)");
            if (!fx.TryGetValue(ds2Id, out var src)) { report.Add("   DS2 effect not found"); continue; }
            if (tpl <= 0) { report.Add("   no template effect"); continue; }
            var acts = Adapt(FFXDLSE.Read(src), report);
            var fxr = DsrToDs3Fx.Convert(acts, [], FXR3.Read(ds3Files[tpl].Bytes), id, texMap, report);
            report.Add("   sounds: the template's kept (DS2's s000005096 is not in DS3's banks: it needs a sound port)");
            outFx.Add((id, fxr.Write(), ds2Id, tpl));
        }

        // ---- textures (DS2 DXT1/DXT5 re-wrapped with DS3's format byte for the same DDS format)
        var tpfTemplate = TPF.Read(BND4.Read(resBnds.First(p => p.Contains("commoneffects"))).Files.First(f => f.Name.EndsWith(".tpf")).Bytes);
        var texOut = new List<(int Id, byte[] Bytes)>();
        report.Add(""); report.Add("== textures (DS2 id -> DS3 id: format)");
        foreach (var (d2, d3) in texMap)
        {
            if (!tex.TryGetValue(d2, out var tb)) { report.Add($"   s{d2:D6} -> s{d3:D5}: DS2 texture NOT FOUND"); continue; }
            var t2 = TPF.Read(tb);
            var tpf = new TPF { Platform = tpfTemplate.Platform, Encoding = tpfTemplate.Encoding, Flag2 = tpfTemplate.Flag2, Compression = tpfTemplate.Compression };
            foreach (var t in t2.Textures.Take(1))
            {
                string key = DsrToDs3Fx.DdsKey(t.Bytes);
                byte[] bytes = t.Bytes;
                if (key.StartsWith("DXT"))
                {
                    var s = Bc7.Stats(t.Bytes);
                    report.Add($"   s{d2:D6}: mean alpha {s.Alpha:0}, mean RGB {s.Rgb:0}, mean RGB where alpha > 128: {s.RgbWhereOpaque:0} ({s.OpaqueShare:P0} of texels) / 255");
                }
                if (ToBc7 && Bc7.FromDxt(t.Bytes) is { } bc)
                {
                    report.Add($"   s{d2:D6}: {key} re-encoded as BC7 (mode 6), mean error {Bc7.Error(t.Bytes, bc):0.0} / 255 per channel on mip 0");
                    var (pr, pa) = Bc7.PfimError(t.Bytes, bc);
                    report.Add($"   s{d2:D6}: Pfim's BC7 decode (independent) vs the DXT source: RGB {pr:0.0}, alpha {pa:0.0} / 255 mean error on mip 0");
                    bytes = bc; key = DsrToDs3Fx.DdsKey(bc);
                }
                byte fmt = fmtByDds.TryGetValue(key, out var c) ? c.OrderByDescending(v => v.Value).First().Key : t.Format;
                tpf.Textures.Add(new TPF.Texture($"s{d3:D5}", fmt, t.Flags1, bytes, TPF.TPFPlatform.PC) { Type = t.Type, Mipmaps = t.Mipmaps });
                report.Add($"   s{d2:D6} -> s{d3:D5}: {key}, TPF format {t.Format} -> {fmt}{(fmtByDds.ContainsKey(key) ? "" : " (no DS3 sfx texture of this DDS format: DS2's byte kept, UNKNOWN in DS3)")}");
            }
            texOut.Add((d3, tpf.Write()));
        }

        // ---- binders: standalone (ours only) and the package override = port-ds3-fx-from-dsr's override + ours
        var vEff = BND4.Read(effBnds.First(p => Path.GetFileName(p).StartsWith(OverrideBinder + "_effect")));
        var vRes = BND4.Read(resBnds.First(p => Path.GetFileName(p).StartsWith(OverrideBinder + "_resource")));
        string effDir = Path.GetDirectoryName(vEff.Files.First(f => f.Name.EndsWith(".fxr")).Name)!;
        string texDir = Path.GetDirectoryName(vRes.Files.First(f => f.Name.EndsWith(".tpf")).Name)!;
        var newEff = outFx.Select(x => ($"{effDir}\\f{x.Id:D9}.fxr", x.Bytes)).ToList();
        var newTex = texOut.Select(x => ($"{texDir}\\s{x.Id:D5}.tpf", x.Bytes)).ToList();
        DsrToDs3Fx.WriteBinder(BND4.Read(effBnds.First(p => Path.GetFileName(p).StartsWith(OverrideBinder + "_effect"))), newEff, Path.Combine(OutDir, "gearport_ds2fx_effect.ffxbnd.dcx"), standalone: true);
        DsrToDs3Fx.WriteBinder(BND4.Read(resBnds.First(p => Path.GetFileName(p).StartsWith(OverrideBinder + "_resource"))), newTex, Path.Combine(OutDir, "gearport_ds2fx_resource.ffxbnd.dcx"), standalone: true);
        string dsrPkg = Path.Combine(DsrToDs3Fx.OutDir, "package", "sfx"), pkg = Path.Combine(OutDir, "package", "sfx");
        Directory.CreateDirectory(pkg);
        string baseEff = Path.Combine(dsrPkg, OverrideBinder + "_effect.ffxbnd.dcx"), baseRes = Path.Combine(dsrPkg, OverrideBinder + "_resource.ffxbnd.dcx");
        bool withDsr = File.Exists(baseEff) && File.Exists(baseRes);
        var bEff = withDsr ? BND4.Read(baseEff) : vEff; var bRes = withDsr ? BND4.Read(baseRes) : vRes;
        int effCount = bEff.Files.Count + newEff.Count, resCount = bRes.Files.Count + newTex.Count;
        DsrToDs3Fx.WriteBinder(bEff, newEff, Path.Combine(pkg, OverrideBinder + "_effect.ffxbnd.dcx"), standalone: false);
        DsrToDs3Fx.WriteBinder(bRes, newTex, Path.Combine(pkg, OverrideBinder + "_resource.ffxbnd.dcx"), standalone: false);
        report.Add(""); report.Add($"package override: {(withDsr ? "port-ds3-fx-from-dsr's override (vanilla + the DSR conversions)" : "vanilla")} + the DS2 conversions");
        File.WriteAllLines(MapTsv, new[] { "ds2Id\tds3Id\ttemplateId\trole" }.Concat(outFx.Select(x => $"{x.Ds2}\t{x.Id}\t{x.Tpl}\t{Jobs.First(j => j.Ds2 == x.Ds2).Role}")));

        report.Add(""); report.Add("== validation");
        int bad = DsrToDs3Fx.Validate(Path.Combine(OutDir, "gearport_ds2fx_effect.ffxbnd.dcx"), Path.Combine(OutDir, "gearport_ds2fx_resource.ffxbnd.dcx"), known, report);
        bad += DsrToDs3Fx.ValidateOverride(Path.Combine(pkg, OverrideBinder + "_effect.ffxbnd.dcx"), effCount, Path.Combine(pkg, OverrideBinder + "_resource.ffxbnd.dcx"), resCount, report);
        report.Add(bad == 0 ? "ALL CHECKS PASS" : $"{bad} CHECK(S) FAILED");
        File.WriteAllLines(Path.Combine(OutDir, "report.txt"), report);
        Console.WriteLine($"port-ds3-fx-from-ds2: {outFx.Count} effect(s), {texOut.Count} texture(s) -> {OutDir} ({(bad == 0 ? "all checks pass" : bad + " failed")}); report.txt");
        return bad == 0 ? 0 : 2;
    }

    // =================================================================================================================
    // adapter: DS2 action calls (Param38 ActionID + its ParamList) -> DS1 typed action data, by parameter position
    // (positions read off the --dump of f00005675; Rules/fx-ds2-ds3-actions.tsv lists them)

    static List<DsrToDs3Fx.Ds1Action> Adapt(D2 ffx, List<string> report)
    {
        var acts = new List<DsrToDs3Fx.Ds1Action>();
        var lines = new List<string>();
        void Walk(D2.ParamList? l)
        {
            if (l == null) return;
            foreach (var p in l.Params)
            {
                if (p is D2.Param37 e) Walk(e.ParamList);
                else if (p is D2.Param38 a)
                {
                    var (type, data, how) = ToDs1(a.ActionID, a.ParamList?.Params ?? []);
                    if (a.ActionID != 0) lines.Add($"DS2 action {a.ActionID}: {how}");
                    acts.Add(new DsrToDs3Fx.Ds1Action(type, data));
                    Walk(a.ParamList);
                }
            }
        }
        foreach (var st in ffx.Effect.StateMap.States)
            foreach (var a in st.Actions) Walk(a.ParamList);
        report.AddRange(lines.GroupBy(x => x).Select(g => $"   adapter: {g.Key}{(g.Count() > 1 ? $"  ×{g.Count()}" : "")}"));
        return acts;
    }

    static F1.FXField? Field(D2.Param? p) => p switch
    {
        D2.Param7 f => new F1.FXField.ConstFloat(f.Float),
        D2.Param82 f => new F1.FXField.ConstFloat(f.Float),
        D2.Param81 f => new F1.FXField.ConstFloat(f.Float1),
        D2.Param9 or D2.Param11 or D2.Param12 => Seq(((System.Collections.IEnumerable)p.GetType().GetProperty("TickFloats")!.GetValue(p)!).Cast<D2.TickFloat>().Select(t => (t.Tick, t.Float))),
        _ => null,
    };

    static F1.FXField? Seq(IEnumerable<(float T, float V)> ticks)
    {
        var l = ticks.ToList();
        if (l.Count == 0) return null;
        if (l.Count == 1) return new F1.FXField.ConstFloat(l[0].V);
        return new F1.FXField.FloatSequence { Ticks = l.Select(t => new F1.FloatTick { Time = t.T, Value = t.V }).ToList() };
    }

    // a DS2 colour curve (Param17-20) as four DS1 channel curves
    static F1.FXField?[] Colour(D2.Param? p)
    {
        if (p?.GetType().GetProperty("TickColors")?.GetValue(p) is not List<D2.TickColor> t || t.Count == 0) return [null, null, null, null];
        return [Seq(t.Select(x => (x.Tick, x.Color.R))), Seq(t.Select(x => (x.Tick, x.Color.G))), Seq(t.Select(x => (x.Tick, x.Color.B))), Seq(t.Select(x => (x.Tick, x.Color.A)))];
    }

    static int Int(List<D2.Param> ps, int i) => i < ps.Count && ps[i] is D2.Param1 v ? v.Int : -1;
    static int Tex(List<D2.Param> ps, int i) => i < ps.Count && ps[i] is D2.Param40 v ? v.TextureID : 0;
    static float Life(List<D2.Param> ps, int i) => i < ps.Count && ps[i].GetType().GetProperty("Tick1")?.GetValue(ps[i]) is float f ? f : 0;
    static D2.Param? At(List<D2.Param> ps, int i) => i < ps.Count ? ps[i] : null;

    static (int Type, F1.FXActionData? Data, string How) ToDs1(int id, List<D2.Param> ps)
    {
        switch (id)
        {
            case 15001 when ps.Count > 21:   // fire billboard: textures 1-3, lifetime 4, blend 6, scale 19/20, colour 21
            {
                var c = Colour(At(ps, 21));
                var d = new F1.FXActionData.ClusterAppearanceBillboardActionData71
                {
                    TextureID = Tex(ps, Tex15001), Duration = Life(ps, 4), DurationMult = 1, BlendMode = Ds2Blend(Int(ps, 6)),
                    Scale2X = Field(At(ps, 19)), Scale2Y = Field(At(ps, 20)), Color2R = c[0], Color2G = c[1], Color2B = c[2], Color2A = c[3],
                };
                return (71, d, $"as DS1 71: texture {d.TextureID} (of {Tex(ps, 1)}/{Tex(ps, 2)}/{Tex(ps, 3)}: number {Tex15001}), lifetime {d.Duration:G4} s, blend {(d.BlendMode < 0 ? "the template's" : d.BlendMode)} (DS2 {Int(ps, 6)}), scale, colour");
            }
            case 15000 when ps.Count > 12:   // sprite-sheet particles: texture 1, lifetime 3, blend 5, columns 6, frames 7, scale 10/11, colour 12
            {
                var c = Colour(At(ps, 12));
                var d = new F1.FXActionData.ClusterAppearanceBillboardActionData71
                {
                    TextureID = Tex(ps, 1), Duration = Life(ps, 3), DurationMult = 1, BlendMode = Ds2Blend(Int(ps, 5)),
                    AnimFrameSliceCountPerRow = Math.Max(0, Int(ps, 6)), AnimFrameTotalCount = Math.Max(0, Int(ps, 7)),
                    Scale2X = Field(At(ps, 10)), Scale2Y = Field(At(ps, 11)), Color2R = c[0], Color2G = c[1], Color2B = c[2], Color2A = c[3],
                };
                return (71, d, $"as DS1 71: texture {d.TextureID}, lifetime {d.Duration:G4} s, blend {(d.BlendMode < 0 ? "the template's" : d.BlendMode)} (DS2 {Int(ps, 5)}), sprite sheet {d.AnimFrameSliceCountPerRow} columns / {d.AnimFrameTotalCount} frames, scale, colour");
            }
            case 59 when ps.Count > 8:       // texture 0, scale 1/2, colour 8; blend position UNKNOWN: the template's
            {
                var c = Colour(At(ps, 8));
                var d = new F1.FXActionData.ParticleAppearanceBillboardActionData59
                {
                    TextureID = Tex(ps, 0), BlendMode = -1, ScaleX = Field(At(ps, 1)), ScaleY = Field(At(ps, 2)),
                    ColorR = c[0], ColorG = c[1], ColorB = c[2], ColorA = c[3],
                };
                return (59, d, $"as DS1 59: texture {d.TextureID}, scale, colour; blend: the template's (position UNKNOWN)");
            }
            case 55 when ps.Count > 2:       // the DS1 order: gravity, falloff, falloff mult
                return (55, new F1.FXActionData.ClusterMovementAccelerationActionData55 { Gravity = Field(At(ps, 0)), MovementFalloff = Field(At(ps, 1)), MovementFalloffMult = Field(At(ps, 2)) },
                        "as DS1 55: gravity, acceleration, multiplier (DS1 order)");
            case 105 when ps.Count > 6:      // gravity, falloff, mult, phase, turn angle, turn interval, follow rate
                return (105, new F1.FXActionData.ClusterMovementPartialFollowActionData105
                {
                    Gravity = Field(At(ps, 0)), MovementFalloff = Field(At(ps, 1)), MovementFalloffMult = Field(At(ps, 2)),
                    TurnAngle = Field(At(ps, 4)), TurnInterval = Math.Max(0, Int(ps, 5)), FollowRate = Field(At(ps, 6)),
                }, "as DS1 105: gravity, speed, multiplier, turn angle, turn interval, follow rate (DS1 order)");
            default:
                return (id, null, id switch
                {
                    11001 => "not mapped: a point light (fire-orange colour 3,1.5,0.5,2): the template's light (609) stays",
                    20005 => "not mapped: a distortion (DS2-only)",
                    28 or 29 or 45 => "not mapped: an emitter (DS2's layout differs from DS1's 28): the template's",
                    75 => "not mapped: sound (DS2's id is not in DS3): the template's",
                    _ => "not mapped",
                });
        }
    }

    static int Num(string name)
    {
        var d = new string(Path.GetFileNameWithoutExtension(name).SkipWhile(c => !char.IsDigit(c)).TakeWhile(char.IsDigit).ToArray());
        return d.Length > 0 ? int.Parse(d) : -1;
    }

    // ---- --dump

    public static string ParamText(D2.Param p) => p switch
    {
        D2.Param1 i => $"i{i.Int}",
        D2.Param7 f => $"f{f.Float:G5}",
        D2.Param37 e => $"effect({e.EffectID}: {ListText(e.ParamList)})",
        D2.Param38 a => $"action{a.ActionID}({ListText(a.ParamList)})",
        D2.Param40 t => $"tex{t.TextureID}",
        _ when p.GetType().GetProperties().FirstOrDefault(x => x.Name.StartsWith("Tick")) is { } tp && tp.GetValue(p) is System.Collections.IEnumerable ticks =>
            $"{p.GetType().Name}[" + string.Join(" ", ticks.Cast<object>().Select(TickText)) + "]",
        _ => p.GetType().Name + "{" + string.Join(",", p.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(x => x.PropertyType.IsPrimitive).Select(x => $"{x.Name}={x.GetValue(p)}")) + "}",
    };

    static string TickText(object t)
    {
        var props = t.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance);
        return string.Join("/", props.Select(p => p.GetValue(t) switch
        {
            float f => $"{f:G4}",
            int i => $"{i}",
            D2.PrimitiveColor c => $"{c.R:G3},{c.G:G3},{c.B:G3},{c.A:G3}",
            { } o => o.GetType().GetProperties().Where(x => x.PropertyType == typeof(float)).Select(x => $"{x.GetValue(o):G4}").Aggregate((a, b) => a + "," + b),
            _ => "-",
        }));
    }

    public static string ListText(D2.ParamList? l) => l == null ? "" : string.Join(" ", l.Params.Select(ParamText));

    public static List<string> Dump(D2 ffx)
    {
        var e = ffx.Effect;
        var lines = new List<string> { $"effect {e.ID}", $"  paramlist1: {ListText(e.ParamList1)}", $"  paramlist2: {ListText(e.ParamList2)}" };
        int s = 0;
        foreach (var st in e.StateMap.States)
        {
            lines.Add($"  state {s++}");
            foreach (var a in st.Actions) lines.Add($"    action {a.ID}: {ListText(a.ParamList)}");
        }
        var r = e.ResourceSet;
        lines.Add($"  resources: effects [{string.Join(",", r.Vector1)}] textures [{string.Join(",", r.Vector2)}] v3 [{string.Join(",", r.Vector3)}] actions [{string.Join(",", r.Vector4)}] classes [{string.Join(",", r.Vector5)}]");
        return lines;
    }
}

using System.Reflection;
using System.Text;
using System.Xml.Serialization;
using SoulsFormats;
using F1 = SoulsFormats.FXR1;
using F3 = SoulsFormats.FXR3;

namespace GearPort.Fx;

/// <summary>
/// port-ds3-fx-from-dsr: DSR (DS1) spell effects (FXR1 .ffx) rebuilt as DS3 effects (FXR3 .fxr), prototype
/// (docs/fx-port-study.md, "Prototype").
/// <list type="bullet">
/// <item>Template-guided: each DSR effect starts from a DS3 template effect (Soul Arrow's own bullet / hit), which keeps
/// its state map, root container, light (609), the unnamed 10100/10400/10500 blocks and the slots' emitters and movement.
/// Every particle slot of the template (a container whose effect draws: 600-608) is removed, and each DS1 appearance
/// action becomes a copy of a template slot of the same kind with DS1's values written into it
/// (Rules/fx-dsr-ds3-actions.tsv; field positions from EvenTorset/fxr's DS3 layouts of 603 and 606).</item>
/// <item>Sounds keep DSR's ids (they exist in DS3's fdp_main.fev). Textures: each DSR texture a converted action uses
/// is copied into a DS3 TPF under a new id (<see cref="TexBase"/>), with the TPF format byte DS3's own sfx textures use
/// for that DDS format (BC7: DSR 38 → DS3 102).</item>
/// <item>Output: out\ds3\sfx\ gearport_dsrfx_{effect,resource}.ffxbnd.dcx (only the new files), the same entries added to
/// copies of vanilla frpg_sfxbnd_commoneffects_{effect,resource} under out\ds3\sfx\package\sfx\ (a me3 package override: DS3 opens
/// a fixed list of sfx binders, see the study), fx-map.tsv (DSR id → DS3 id, read by the DS1 spell port's fx=dsr op) and
/// report.txt (every DS1 action, its mapping, the texture renames, the validation).</item>
/// </list>
/// </summary>
public static class DsrToDs3Fx
{
    /// <summary>First DS3 effect id of the converted effects (f000900000.fxr ...); checked free in every DS3 sfx binder.</summary>
    public const int EffectBase = 900000;
    /// <summary>First DS3 effect texture id of the converted textures (sNNNNN.tpf): the first 1000-id block from 90000 down
    /// to 60000 that no DS3 sfx resource binder uses (90000-90999 holds 3 vanilla textures).</summary>
    public static int TexBase { get; internal set; } = 90000;

    /// <summary>The effects this prototype converts: DSR id, DS3 template id, role.</summary>
    public static readonly (int Dsr, int Template, string Role)[] Jobs =
    [
        (20190, 523002, "Soul Arrow bullet (DSR Bullet 3000 sfxId_Bullet)"),
        (20290, 523003, "Soul Arrow hit (DSR Bullet 3000 sfxId_Hit)"),
        // 2026-11-05 (ids from SecondBlock: 900002-900099 are port-ds3-fx-from-ds2's): DSR Magic 5100 / 5110 refType 16 ->
        // Bullet 6400 / 6500 -> HitBulletID 6410-6412 / 6510-6511, whose sfxId_Bullet is the blades; template Wrath of the
        // Gods (3531000 -> Bullet 13531000 sfxIdBullet 525312), the ports' template (GearPort row dsr / row).
        (20245, 525312, "Gravelord Sword Dance blades (DSR Bullet 6410-6412 sfxId_Bullet)"),
        (20246, 525312, "Gravelord Greatsword Dance blades (DSR Bullet 6510-6511 sfxId_Bullet)"),
    ];
    /// <summary>DS1 model particles (action 108) become a copy of this DS3 effect's first model slot (605): Wrath of the Gods'
    /// f525501 draws s10002 (the templates of the ports that need it have no 605 slot). 2026-11-05.</summary>
    public const int ModelDonorEffect = 525501;
    static F3.Container? ModelDonor;
    /// <summary>DS1 model → the DS3 model drawn instead (DS1 FLVER v2000C sfx models are not converted) and a size factor so
    /// the DS3 model has the DS1 one's length. DSR s15225 (0.39 x 0.96 x 3.43, S[D]_Add, the Gravelord blade) → DS3 s10002
    /// (0.39 x 0.38 x 2.41, S[A], the long thin additive blade of Wrath of the Gods' effects); GearPort --models.</summary>
    static readonly Dictionary<int, (int Ds3, float K, string Why)> ModelMap = new()
    {
        [15225] = (10002, 3.43f / 2.41f, "Gravelord blade s15225 -> s10002 (closest DS3 blade; length 3.43 vs 2.41)"),
        [15226] = (10002, 3.43f / 2.41f, "Gravelord greatsword blade s15226 -> s10002 (closest DS3 blade)"),
    };
    const int ModelFallback = 10002;

    static F3.Container? FindSlot(F3.Container c, int action)
    {
        foreach (var ch in c.Containers)
        {
            if (ch.Effects.SelectMany(e => e.Actions).Any(a => a.Id == action)) return ch;
            if (FindSlot(ch, action) is { } s) return s;
        }
        return null;
    }

    /// <summary>The DS3 id of job k: the first two (Soul Arrow) at <see cref="EffectBase"/>, the rest from here, past the DS2
    /// conversions' ids (Ds2ToDs3Fx.EffectBase onward).</summary>
    public const int SecondBlock = 900100;
    static int Ds3IdOf(int k) => k < 2 ? EffectBase + k : SecondBlock + (k - 2);

    /// <summary>out\ds3\sfx, or sfx-VARIANT with --fx-variant (a test build that leaves the production output alone).</summary>
    public static string OutDir => Path.Combine(Program.Paths["out"], "ds3", "sfx" + (Program.Paths.GetValueOrDefault("fx-variant") is { Length: > 0 } v ? "-" + v : ""));
    public static string MapTsv => Path.Combine(OutDir, "fx-map.tsv");
    static string Ds3Sfx => Path.Combine(Program.Paths["data"], "ds3", "sfx");
    static string DsrSfx => Path.Combine(Program.Paths["dsr"], "sfx");
    // The global bank: it holds DS3 Soul Arrow's own 523002/523003, which play in every map (OBSERVED in the binder list).
    const string OverrideBinder = "frpg_sfxbnd_commoneffects";

    /// <summary>fx-map.tsv: DSR effect id → converted DS3 effect id (empty when the command has not run).</summary>
    public static Dictionary<int, int> Map()
    {
        var map = new Dictionary<int, int>();
        if (!File.Exists(MapTsv)) return map;
        foreach (var l in File.ReadLines(MapTsv).Skip(1))
        {
            var c = l.Split('\t');
            if (c.Length >= 2 && int.TryParse(c[0], out int d) && int.TryParse(c[1], out int t)) map[d] = t;
        }
        return map;
    }

    sealed record Rule(int Ds1, string Ds1Name, string Ds3, string Ds3Name, string How, string Note);

    static Dictionary<int, Rule> Rules()
    {
        string p = Path.Combine(Ds1ToDs3.Ds3From1.Rules, "fx-dsr-ds3-actions.tsv");
        return File.ReadLines(p).Where(l => l.Length > 0 && char.IsDigit(l[0])).Select(l => l.Split('\t'))
            .Select(c => new Rule(int.Parse(c[0]), c[1], c[2], c[3], c[4], c[5])).ToDictionary(r => r.Ds1);
    }

    public static int Run(string[] args)
    {
        // --name <msg\engus dir> <id> <text>: a test spell's name into the item msgbnds of a test package (FMG 10 and 14,
        // as text-spells.tsv writes spell names), in place; nothing else runs.
        int ni = Array.IndexOf(args, "--name");
        if (ni >= 0 && args.Length > ni + 3) return Name(args[ni + 1], int.Parse(args[ni + 2]), args[ni + 3]);
        // --dump-fxr <effect binder> <id> <out.txt>: one DS3 effect of a binder as text (DumpDs3), nothing else runs
        // (2026-11-08: the Gravelord blade study, converted f900100 against the donor f525501).
        // --replace-fxr <effect binder in> <out> <source binder> <id>...: a copy of a binder whose listed effects are replaced
        // by the source binder's (same file name); nothing else runs. 2026-11-08: package\b2p's Gravelord blades from sfx-src3.
        // --merge-files <binder in> <out> <source binder> <id>...: a copy of a binder in which every source file whose number
        // is listed (f<id>.fxr, s<id>.tpf, ...) replaces the file of the same name, or is added after the last binder id. For
        // staging production (2026-11-10): the Gravelord effects and their textures into copies of ds3-build's sfx binders.
        int mi = Array.IndexOf(args, "--merge-files");
        if (mi >= 0 && args.Length > mi + 4)
        {
            var dst = BND4.Read(args[mi + 1]); var srcB = BND4.Read(args[mi + 3]);
            var ids = args.Skip(mi + 4).TakeWhile(a => !a.StartsWith("--")).Select(int.Parse).ToHashSet();
            int next = dst.Files.Max(f => f.ID) + 1;
            foreach (var s in srcB.Files.Where(f => ids.Contains(Num(f.Name))))
            {
                string leaf = Path.GetFileName(s.Name.Replace('\\', '/'));
                var d = dst.Files.FirstOrDefault(f => Path.GetFileName(f.Name.Replace('\\', '/')).Equals(leaf, StringComparison.OrdinalIgnoreCase));
                if (d != null) { Console.WriteLine($"{leaf}: replaced ({d.Bytes.Length} -> {s.Bytes.Length} bytes)"); d.Bytes = s.Bytes; }
                else
                {
                    var tmpl = dst.Files.First(f => Path.GetExtension(f.Name).Equals(Path.GetExtension(s.Name), StringComparison.OrdinalIgnoreCase));
                    string dir = tmpl.Name.Substring(0, tmpl.Name.Length - Path.GetFileName(tmpl.Name.Replace('\\', '/')).Length);
                    dst.Files.Add(new BinderFile(tmpl.Flags, next++, dir + leaf, s.Bytes));
                    Console.WriteLine($"{leaf}: added as {dir + leaf}");
                }
            }
            dst.Write(args[mi + 2]);
            return 0;
        }
        int ri = Array.IndexOf(args, "--replace-fxr");
        if (ri >= 0 && args.Length > ri + 4)
        {
            var dst = BND4.Read(args[ri + 1]); var srcB = BND4.Read(args[ri + 3]);
            foreach (int id in args.Skip(ri + 4).TakeWhile(a => !a.StartsWith("--")).Select(int.Parse))
            {
                var s = srcB.Files.FirstOrDefault(f => f.Name.EndsWith(".fxr", StringComparison.OrdinalIgnoreCase) && Num(f.Name) == id) ?? throw new ArgumentException($"f{id:D9} not in the source");
                var d = dst.Files.FirstOrDefault(f => f.Name.EndsWith(".fxr", StringComparison.OrdinalIgnoreCase) && Num(f.Name) == id) ?? throw new ArgumentException($"f{id:D9} not in the binder");
                Console.WriteLine($"f{id:D9}: {d.Bytes.Length} -> {s.Bytes.Length} bytes");
                d.Bytes = s.Bytes;
            }
            dst.Write(args[ri + 2]);
            return 0;
        }
        int di = Array.IndexOf(args, "--dump-fxr");
        if (di >= 0 && args.Length > di + 3)
        {
            int want = int.Parse(args[di + 2]);
            var file = BND4.Read(args[di + 1]).Files.FirstOrDefault(f => f.Name.EndsWith(".fxr", StringComparison.OrdinalIgnoreCase) && Num(f.Name) == want);
            if (file == null) { Console.Error.WriteLine($"f{want:D9}.fxr not in {args[di + 1]}"); return 1; }
            File.WriteAllLines(args[di + 3], DumpDs3(FXR3.Read(file.Bytes)));
            Console.WriteLine($"f{want:D9} -> {args[di + 3]}");
            return 0;
        }
        Directory.CreateDirectory(OutDir);
        var report = new List<string> { $"port-ds3-fx-from-dsr {DateTime.Now:yyyy-MM-dd HH:mm}", "" };
        var rules = Rules();

        // ---- DS3: every sfx binder (vanilla data + Bonfire's package overrides, if any): used ids, texture formats, actions
        var ds3Effect = new List<string>(); var ds3Res = new List<string>();
        foreach (string dir in new[] { Ds3Sfx, Path.Combine(Program.Paths["data"], "ds3-build", "package", "bonfire", "sfx") })
            if (Directory.Exists(dir))
                foreach (var f in Directory.GetFiles(dir, "*.ffxbnd.dcx"))
                    (f.Contains("_resource") ? ds3Res : ds3Effect).Add(f);
        var usedFx = new HashSet<int>(); var usedTex = new HashSet<int>();
        var knownActions = new SortedSet<int>();
        var fmtByDds = new Dictionary<string, Dictionary<byte, int>>();
        foreach (var path in ds3Effect)
        {
            var bnd = BND4.Read(path);
            foreach (var f in bnd.Files.Where(f => f.Name.EndsWith(".fxr", StringComparison.OrdinalIgnoreCase)))
            {
                usedFx.Add(Num(f.Name));
                if (!path.Contains("commoneffects")) continue;   // action vocabulary: the global bank's 1818 effects
                try { foreach (var a in Actions(FXR3.Read(f.Bytes))) knownActions.Add(a.Id); } catch { }
            }
        }
        foreach (var path in ds3Res)
            foreach (var f in BND4.Read(path).Files.Where(f => f.Name.EndsWith(".tpf", StringComparison.OrdinalIgnoreCase)))
            {
                usedTex.Add(Num(f.Name));
                if (!path.Contains("commoneffects")) continue;
                foreach (var t in TPF.Read(f.Bytes).Textures)
                {
                    var key = DdsKey(t.Bytes);
                    if (!fmtByDds.TryGetValue(key, out var c)) fmtByDds[key] = c = new();
                    c[t.Format] = c.GetValueOrDefault(t.Format) + 1;
                }
            }
        for (int b = 90000; b >= 60000; b -= 1000)
            if (!Enumerable.Range(b, 1000).Any(usedTex.Contains)) { TexBase = b; break; }
        int clashFx = Enumerable.Range(EffectBase, 1000).Count(usedFx.Contains), clashTex = Enumerable.Range(TexBase, 1000).Count(usedTex.Contains);
        report.Add($"DS3 binders read: {ds3Effect.Count} effect, {ds3Res.Count} resource; {usedFx.Count} effect ids, {usedTex.Count} texture ids in use");
        report.Add($"id blocks: effects {EffectBase}-{EffectBase + 999} ({clashFx} in use), textures {TexBase}-{TexBase + 999} ({clashTex} in use)");
        report.Add($"DS3 TPF format byte per DDS format (commoneffects): {string.Join(", ", fmtByDds.Select(k => $"{k.Key} -> {string.Join("/", k.Value.OrderByDescending(v => v.Value).Select(v => $"{v.Key}×{v.Value}"))}"))}");
        report.Add($"DS3 action ids seen in commoneffects ({knownActions.Count}): {string.Join(" ", knownActions)}");
        if (clashFx > 0 || clashTex > 0) { Console.Error.WriteLine("our id block is not free in DS3's sfx binders: refusing"); File.WriteAllLines(Path.Combine(OutDir, "report.txt"), report); return 2; }

        // ---- DSR binders: the patch binder wins over CommonEffects
        var dsrFiles = new Dictionary<int, BinderFile>();
        foreach (string b in new[] { "FRPG_SfxBnd_CommonEffects", "FRPG_SfxBnd_Patch" })
            foreach (var f in BND3.Read(Path.Combine(DsrSfx, b + ".ffxbnd.dcx")).Files)
                if (f.Name.EndsWith(".ffx", StringComparison.OrdinalIgnoreCase) || f.Name.EndsWith(".tpf", StringComparison.OrdinalIgnoreCase))
                    dsrFiles[(f.Name.EndsWith(".tpf", StringComparison.OrdinalIgnoreCase) ? -1 : 1) * Num(f.Name) - (f.Name.Contains("_n.") || f.Name.Contains("_s.") ? 10_000_000 : 0)] = f;

        // ---- templates
        var templates = new Dictionary<int, BinderFile>();
        foreach (var path in ds3Effect.Where(p => p.Contains("commoneffects")))
            foreach (var f in BND4.Read(path).Files)
            {
                if (Jobs.Any(j => j.Template == Num(f.Name))) templates[Num(f.Name)] = f;
                if (Num(f.Name) == ModelDonorEffect && f.Name.EndsWith(".fxr")) ModelDonor = FindSlot(FXR3.Read(f.Bytes).RootContainer, 605);
            }
        report.Add(ModelDonor != null ? $"model slots (DS1 108): a copy of DS3 f{ModelDonorEffect:D9}'s first 605 slot" : $"model slots (DS1 108): donor f{ModelDonorEffect:D9} has no 605 slot; DS1 models not mapped");

        // ---- --dump: the DS1 effects and DS3 templates as text (out\ds3\sfx\dump\), for the mapping research; nothing converted
        if (args.Contains("--dump"))
        {
            string dd = Path.Combine(OutDir, "dump");
            Directory.CreateDirectory(dd);
            foreach (var (dsr, tpl, _) in Jobs)
            {
                if (dsrFiles.TryGetValue(dsr, out var s1)) File.WriteAllLines(Path.Combine(dd, $"dsr-f{dsr:D7}.txt"), DumpDs1(FXR1.Read(s1.Bytes)));
                if (templates.TryGetValue(tpl, out var s3)) File.WriteAllLines(Path.Combine(dd, $"ds3-f{tpl:D9}.txt"), DumpDs3(FXR3.Read(s3.Bytes)));
            }
            File.WriteAllLines(Path.Combine(dd, "survey.txt"), Survey(dsrFiles, ds3Effect, ds3Res));
            Console.WriteLine($"dump: {dd}");
            return 0;
        }

        // ---- convert
        var texMap = new SortedDictionary<int, int>();   // DSR texture id → DS3 texture id
        var outFx = new List<(int Id, byte[] Bytes, int Dsr)>();
        int k = 0;
        foreach (var (dsr, tpl, role) in Jobs)
        {
            int id = Ds3IdOf(k++);
            CurrentJob = dsr;
            report.Add(""); report.Add($"== DSR f{dsr:D7} -> DS3 f{id:D9} ({role}); template f{tpl:D9}");
            if (!dsrFiles.TryGetValue(dsr, out var src)) { report.Add("   DSR effect not found"); continue; }
            if (!templates.TryGetValue(tpl, out var tf)) { report.Add("   DS3 template not found"); continue; }
            var fxr = Convert(FXR1.Read(src.Bytes), FXR3.Read(tf.Bytes), id, rules, texMap, report);
            outFx.Add((id, fxr.Write(), dsr));
        }

        // ---- textures
        var texOut = new List<(int Id, byte[] Bytes)>();
        var tpfTemplate = TPF.Read(BND4.Read(ds3Res.First(p => p.Contains("commoneffects"))).Files.First(f => f.Name.EndsWith(".tpf")).Bytes);
        report.Add(""); report.Add("== textures (DSR id -> DS3 id: format)");
        foreach (var (d1, d3) in texMap)
        {
            if (!dsrFiles.TryGetValue(-d1, out var tf)) { report.Add($"   s{d1:D5} -> s{d3:D5}: DSR texture NOT FOUND"); continue; }
            var t1 = TPF.Read(tf.Bytes);
            var tpf = new TPF { Platform = tpfTemplate.Platform, Encoding = tpfTemplate.Encoding, Flag2 = tpfTemplate.Flag2, Compression = tpfTemplate.Compression };
            foreach (var t in t1.Textures)
            {
                string key = DdsKey(t.Bytes);
                byte fmt = fmtByDds.TryGetValue(key, out var c) ? c.OrderByDescending(v => v.Value).First().Key : t.Format;
                tpf.Textures.Add(new TPF.Texture($"s{d3:D5}", fmt, t.Flags1, t.Bytes, TPF.TPFPlatform.PC) { Type = t.Type, Mipmaps = t.Mipmaps });
                report.Add($"   s{d1:D5} -> s{d3:D5}: {key}, TPF format {t.Format} -> {fmt}{(fmtByDds.ContainsKey(key) ? "" : " (no DS3 sfx texture of this DDS format: DSR's byte kept, UNKNOWN in DS3)")}");
            }
            texOut.Add((d3, tpf.Write()));
        }

        // ---- binders
        var vEff = BND4.Read(ds3Effect.First(p => Path.GetFileName(p).StartsWith(OverrideBinder + "_effect")));
        var vRes = BND4.Read(ds3Res.First(p => Path.GetFileName(p).StartsWith(OverrideBinder + "_resource")));
        int vEffCount = vEff.Files.Count, vResCount = vRes.Files.Count;
        string effDir = Path.GetDirectoryName(vEff.Files.First(f => f.Name.EndsWith(".fxr")).Name)!;
        string texDir = Path.GetDirectoryName(vRes.Files.First(f => f.Name.EndsWith(".tpf")).Name)!;
        var newEff = outFx.Select(x => ($"{effDir}\\f{x.Id:D9}.fxr", x.Bytes)).ToList();
        var newTex = texOut.Select(x => ($"{texDir}\\s{x.Id:D5}.tpf", x.Bytes)).ToList();
        WriteBinder(vEff, newEff, Path.Combine(OutDir, "gearport_dsrfx_effect.ffxbnd.dcx"), standalone: true);
        WriteBinder(vRes, newTex, Path.Combine(OutDir, "gearport_dsrfx_resource.ffxbnd.dcx"), standalone: true);
        string pkg = Path.Combine(OutDir, "package", "sfx");
        Directory.CreateDirectory(pkg);
        WriteBinder(BND4.Read(ds3Effect.First(p => Path.GetFileName(p).StartsWith(OverrideBinder + "_effect"))), newEff, Path.Combine(pkg, OverrideBinder + "_effect.ffxbnd.dcx"), standalone: false);
        WriteBinder(BND4.Read(ds3Res.First(p => Path.GetFileName(p).StartsWith(OverrideBinder + "_resource"))), newTex, Path.Combine(pkg, OverrideBinder + "_resource.ffxbnd.dcx"), standalone: false);
        File.WriteAllLines(MapTsv, new[] { "dsrId\tds3Id\trole" }.Concat(outFx.Select(x => $"{x.Dsr}\t{x.Id}\t{Jobs.First(j => j.Dsr == x.Dsr).Role}")));

        // ---- validate offline
        report.Add(""); report.Add("== validation");
        int bad = Validate(Path.Combine(OutDir, "gearport_dsrfx_effect.ffxbnd.dcx"), Path.Combine(OutDir, "gearport_dsrfx_resource.ffxbnd.dcx"), knownActions, report);
        bad += ValidateOverride(Path.Combine(pkg, OverrideBinder + "_effect.ffxbnd.dcx"), vEffCount + newEff.Count, Path.Combine(pkg, OverrideBinder + "_resource.ffxbnd.dcx"), vResCount + newTex.Count, report);
        report.Add(bad == 0 ? "ALL CHECKS PASS" : $"{bad} CHECK(S) FAILED");
        File.WriteAllLines(Path.Combine(OutDir, "report.txt"), report);
        Console.WriteLine($"port-ds3-fx-from-dsr: {outFx.Count} effect(s), {texOut.Count} texture(s) → {OutDir} ({(bad == 0 ? "all checks pass" : bad + " failed")}); report.txt");
        return bad == 0 ? 0 : 2;
    }

    // =================================================================================================================
    // conversion

    internal sealed class Ds1Action(int type, F1.FXActionData? data) { public int Type = type; public F1.FXActionData? Data = data; }

    static F3 Convert(F1 src, F3 template, int newId, Dictionary<int, Rule> rules, SortedDictionary<int, int> texMap, List<string> report)
    {
        // DS1: every action call in tree order, and every sound id
        var acts = new List<Ds1Action>(); var sounds = new List<int>();
        Walk(src.RootFXNode, new HashSet<object>(ReferenceEqualityComparer.Instance), acts, sounds);
        return Convert(acts, sounds, template, newId, rules, texMap, report);
    }

    /// <summary>The conversion proper, on DS1-model action calls (DS1's own, or DS2's through <see cref="Ds2ToDs3Fx"/>).</summary>
    internal static F3 Convert(List<Ds1Action> acts, List<int> sounds, F3 template, int newId, SortedDictionary<int, int> texMap, List<string> report) =>
        Convert(acts, sounds, template, newId, Rules(), texMap, report);

    static F3 Convert(List<Ds1Action> acts, List<int> sounds, F3 template, int newId, Dictionary<int, Rule> rules, SortedDictionary<int, int> texMap, List<string> report)
    {
        var fxr = Clone(template);
        fxr.Id = newId;

        // DS3 slots: containers whose effects draw (600-608; 609 lights stay)
        var slots = new List<(F3.Container Parent, F3.Container Slot, string Kind)>();
        void Find(F3.Container c)
        {
            foreach (var ch in c.Containers.ToList())
            {
                var ids = ch.Effects.SelectMany(e => e.Actions).Select(a => (int)a.Id).ToHashSet();
                string? kind = ids.Contains(603) ? "billboard" : ids.Contains(606) ? "tracer" : ids.Contains(608) || ids.Contains(607) ? "blur"
                    : ids.Overlaps([600, 601, 602, 604, 605]) ? "other" : null;
                if (kind != null) slots.Add((c, ch, kind));
                else Find(ch);
            }
        }
        Find(fxr.RootContainer);
        var proto = slots.GroupBy(s => s.Kind).ToDictionary(g => g.Key, g => g.First());
        // --proto-slot emitter: billboards go into the template's first billboard slot with an emitter (300), not its first
        // one. b2h / b2i (2026-11-03): Fire Snake on Black Serpent's first slot (a node billboard, no emitter, particle
        // lifetime -0.033) drew nothing on the ground; Black Serpent's ground flames are its emitter slots.
        if (Program.Paths.GetValueOrDefault("proto-slot") == "emitter"
            && slots.FirstOrDefault(s => s.Kind == "billboard" && s.Slot.Effects.SelectMany(e => e.Actions).Any(a => a.Id == 300)) is { Slot: not null } em)
        {
            proto["billboard"] = em;
            report.Add("   billboards into the template's first emitter billboard slot (--proto-slot emitter)");
        }
        var insertAt = slots.Count > 0 ? (slots[0].Parent, slots[0].Parent.Containers.IndexOf(slots[0].Slot)) : (fxr.RootContainer, 0);
        foreach (var s in slots) s.Parent.Containers.Remove(s.Slot);
        report.Add($"   template slots removed: {string.Join(", ", slots.GroupBy(s => s.Kind).Select(g => $"{g.Count()} {g.Key}"))}; kept: state map, root container actions, lights (609), 10100/10400/10500, non-drawing containers");

        int added = 0, pos = insertAt.Item2;
        var lines = new List<string>();
        F3.Container? last = null;   // the slot of the latest appearance: DS1 lists its emitter and movement right after it
        foreach (var a in acts)
        {
            rules.TryGetValue(a.Type, out var r);
            string what = $"DS1 action {a.Type} {(a.Data != null ? a.Data.GetType().Name : r?.Ds1Name ?? "?")}";
            string? kind = a.Type is 59 or 71 or 70 ? "billboard" : a.Type == 40 ? "tracer" : a.Type == 107 ? "blur" : null;
            if (kind == null && a.Type is 28 or 32 or 55 or 105 && last != null && a.Data != null)
            {
                lines.Add($"{what}: {Movement(last, a.Data)}");
                continue;
            }
            // DS1 108 (a 3D-model particle, e.g. the Gravelord blades): a copy of the donor's DS3 model slot (605)
            if (a.Type == 108 && a.Data is F1.FXActionData.Particle3DActionData108 m3)
            {
                if (ModelDonor == null) { lines.Add($"{what}: not mapped (no DS3 model slot to copy)"); continue; }
                var ms = CloneContainer(ModelDonor);
                var mapp = Actions(ms).First(x => x.Id == 605);
                string md = Model(mapp, m3) + "; " + BlendAndLifetime(ms, mapp, a.Data);
                insertAt.Item1.Containers.Insert(Math.Min(pos++, insertAt.Item1.Containers.Count), ms);
                last = ms;
                added++;
                lines.Add($"{what}: mapped -> DS3 605 in a copy of f{ModelDonorEffect:D9}'s model slot; {md}");
                continue;
            }
            if (kind == null) { lines.Add($"{what}: {(r == null ? "not mapped (no rule)" : r.How == "dropped" ? "not mapped" : $"template ({r.Ds3} {r.Ds3Name}: the DS3 slot's own)")}"); continue; }
            if (!proto.TryGetValue(kind, out var p))
            {
                if (kind == "blur") { lines.Add($"{what}: not mapped (the template has no radial-blur slot)"); continue; }
                if (!proto.TryGetValue("billboard", out p)) { lines.Add($"{what}: not mapped (no template slot)"); continue; }
                kind = "billboard-from-tracer";
            }
            var slot = CloneContainer(p.Slot);
            var app = slot.Effects.SelectMany(e => e.Actions).First(x => x.Id is 603 or 606 or 607 or 608);
            string detail = app.Id switch
            {
                603 => Billboard(app, a.Data, texMap),
                606 when a.Data is F1.FXActionData.ParticleAppearanceTracerActionData40 t => Tracer(app, t, texMap),
                _ => "template's values",
            };
            if (app.Id is 603 or 606) detail += "; " + BlendAndLifetime(slot, app, a.Data);
            insertAt.Item1.Containers.Insert(Math.Min(pos++, insertAt.Item1.Containers.Count), slot);
            last = app.Id is 603 or 606 ? slot : null;
            added++;
            lines.Add($"{what}: mapped -> DS3 {app.Id} in a copy of the template's {p.Kind} slot; {detail}");
        }

        // sounds
        var soundActs = Actions(fxr).Where(x => x.Id == 75).ToList();
        if (sounds.Count > 0 && soundActs.Count > 0)
        {
            ((F3.Field.FieldInt)soundActs[0].Fields1[0]).Value = sounds[0];
            lines.Add($"DS1 sound {sounds[0]}: mapped -> DS3 75 NodeSound (template sound {string.Join(",", soundActs.Select(s => ((F3.Field.FieldInt)s.Fields1[0]).Value))} replaced)");
            foreach (int s in sounds.Skip(1)) lines.Add($"DS1 sound {s}: not mapped (one sound slot in the template)");
        }
        else foreach (int s in sounds) lines.Add($"DS1 sound {s}: not mapped (the template has no sound action)");
        report.AddRange(lines.GroupBy(l => l).Select(g => $"   {g.Key}{(g.Count() > 1 ? $"  ×{g.Count()}" : "")}"));
        report.Add($"   {added} DS3 particle slot(s) written");
        return fxr;
    }

    static void Walk(object? o, HashSet<object> seen, List<Ds1Action> acts, List<int> sounds)
    {
        if (o == null || o is string || o.GetType().IsPrimitive || !seen.Add(o)) return;
        if (o is F1.FXNode.SoundIDNode68 s68) sounds.Add(s68.SoundID);
        if (o is F1.FXNode.SoundIDNode69 s69) sounds.Add(s69.SoundID);
        if (o is F1.FXNode.ActionCallNode ac) acts.Add(new Ds1Action(ac.ActionType, ac.Container?.ActionData));
        if (o is F1.FXActionData or F1.FXField) return;   // values, no further nodes
        if (o is System.Collections.IEnumerable list) { foreach (var x in list) Walk(x, seen, acts, sounds); return; }
        if (o.GetType().Namespace != "SoulsFormats") return;
        foreach (var f in o.GetType().GetFields(BindingFlags.Public | BindingFlags.Instance)) Walk(f.GetValue(o), seen, acts, sounds);
    }

    static int Tex(int ds1, SortedDictionary<int, int> texMap)
    {
        if (ds1 <= 0) return ds1;
        if (!texMap.TryGetValue(ds1, out int t)) texMap[ds1] = t = TexBase + texMap.Count;
        return t;
    }

    // --keep-template-tex 1 (diagnostic): billboards keep the template slot's texture (batch2: is a converted effect invisible
    // because of its textures or of its slots?)
    static bool KeepTemplateTex => Program.Paths.GetValueOrDefault("keep-template-tex") == "1";
    static bool ProtoEmitter => Program.Paths.GetValueOrDefault("proto-slot") == "emitter";
    // --fx-rad-to-deg 1 (2026-11-08, test variants only for now): DS1 rotations are radians (Gravelord blade RotX 1.57 /
    // 1.5708, Soul Arrow RotSpeedZ 3.14), DS3's are degrees (Wrath of the Gods' blade slot f525501 rotationZ 180, the
    // templates' 360s). Without it the blade's 90-degree stand-up was written as 1.57 degrees (b2o: no blade drawn).
    // Off by default so the production output (Soul Arrow, Fire Snake) does not change until it is seen in game.
    // Production per job (2026-11-10, b2r PASS: glowing blades at a sensible size): the Gravelord jobs convert with rad->deg,
    // the donor's blend and their model scale; Soul Arrow keeps the old defaults (its output byte-equal). A global switch given
    // on the command line (test variants) wins over the job's value.
    static readonly Dictionary<int, (bool RadToDeg, bool KeepBlend, float Scale)> JobOptions = new()
    {
        [20245] = (true, true, 0.5f),    // Sword Dance (b2r: src5a)
        [20246] = (true, true, 0.25f),   // Greatsword Dance (b2r: src5b)
    };
    static int CurrentJob;
    static (bool RadToDeg, bool KeepBlend, float Scale) Job => JobOptions.GetValueOrDefault(CurrentJob, (false, false, 1f));
    static bool RadToDeg => Program.Paths.GetValueOrDefault("fx-rad-to-deg") is { Length: > 0 } v ? v == "1" : Job.RadToDeg;
    static float Deg => RadToDeg ? 57.29578f : 1f;
    static string DegNote => RadToDeg ? " (rad->deg)" : "";
    static bool ModelKeepBlend => Program.Paths.GetValueOrDefault("fx-model-keep-blend") is { Length: > 0 } v ? v == "1" : Job.KeepBlend;
    // --fx-model-scale F (2026-11-10, test variants): the model slot's size times F on top of the DS1 length match. b2q drew the
    // Gravelord blades about 8x the donor f525501's size (1.25 vs 0.15-0.375): a huge white burst.
    static float ModelScale => float.TryParse(Program.Paths.GetValueOrDefault("fx-model-scale"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var f) && f > 0 ? f : Job.Scale;
    static string ModelScaleNote => ModelScale != 1f ? $" (x{ModelScale} model scale)" : "";

    // BillboardEx 603, DS3 layout (fxr docs): fields1 [0] orientation [1] texture [3] blendMode [8] columns [9] totalFrames;
    // properties1 [3] width [4] height [5] color1 [6] color2 [7] color3 [11] rotationZ [16] angularSpeedZ [19] frameIndex.
    static string Billboard(F3.Action a, F1.FXActionData? data, SortedDictionary<int, int> texMap)
    {
        var done = new List<string>();
        void SetI(int i, int v, string n) { if (i < a.Fields1.Count && a.Fields1[i] is F3.Field.FieldInt fi) { fi.Value = v; done.Add(n); } }
        void SetP(int i, F3.Property? p, string n) { if (p != null && i < a.Properties1.Count) { a.Properties1[i] = p; done.Add(n); } }
        switch (data)
        {
            // DS1 70 (multi-texture billboard): DS3 603 holds one texture, so the first one (TextureID1) carries the look;
            // TextureID2 / 3 (scrolling overlays) are dropped. Sizes, colours and rotation as 71.
            case F1.FXActionData.ClusterAppearanceMultiTexBillboardActionData70 b:
                if (KeepTemplateTex) done.Add($"texture: the template's (--keep-template-tex; ours would be {b.TextureID1})");
                else SetI(1, Tex(b.TextureID1, texMap), $"texture {b.TextureID1}->{texMap.GetValueOrDefault(b.TextureID1)} (first of {b.TextureID1}/{b.TextureID2}/{b.TextureID3}; overlays dropped)");
                if (ProtoEmitter) { SetI(8, 1, "columns 1"); SetI(9, 1, "frames 1"); }
                SetP(3, Scalar(b.Scale2X) ?? Scalar(b.Scale1X), "width");
                SetP(4, Scalar(b.Scale2Y) ?? Scalar(b.Scale1Y), "height");
                SetP(5, Color(b.Color2R, b.Color2G, b.Color2B, b.Color2A), "color1<-Color2");
                if (Color(b.Color1R, b.Color1G, b.Color1B, b.Color1A) is { } m2) SetP(6, m2, "color2<-Color1");
                else SetP(6, ConstColor(1, 1, 1, 1), "color2 white");
                SetP(7, ConstColor(1, 1, 1, 1), "color3 white");
                SetP(11, Scalar(b.RotZ, Deg), "rotationZ" + DegNote);
                SetP(16, Scalar(b.RotSpeedZ, Deg), "angularSpeedZ" + DegNote);
                break;
            case F1.FXActionData.ClusterAppearanceBillboardActionData71 b:
                if (KeepTemplateTex) done.Add($"texture: the template's (--keep-template-tex; ours would be {b.TextureID})");
                else SetI(1, Tex(b.TextureID, texMap), $"texture {b.TextureID}->{texMap.GetValueOrDefault(b.TextureID)}");
                if (b.AnimFrameSliceCountPerRow > 0) SetI(8, b.AnimFrameSliceCountPerRow, "columns");
                if (b.AnimFrameTotalCount > 0) SetI(9, b.AnimFrameTotalCount, "frames");
                if (ProtoEmitter && b.AnimFrameSliceCountPerRow <= 0) { SetI(8, 1, "columns 1"); SetI(9, 1, "frames 1 (one image, not the emitter slot's sprite sheet)"); }
                SetP(3, Scalar(b.Scale2X) ?? Scalar(b.Scale1X), "width");
                SetP(4, Scalar(b.Scale2Y) ?? Scalar(b.Scale1Y), "height");
                SetP(5, Color(b.Color2R, b.Color2G, b.Color2B, b.Color2A), "color1<-Color2");
                // No Color1 (the DS2 adapter fills Color2 only): color2 white, not the template's. batch2 (2026-11-03): Fire Snake on
                // Black Serpent's slots kept its dark color2 and drew as black / grey smoke
                if (Color(b.Color1R, b.Color1G, b.Color1B, b.Color1A) is { } c2) SetP(6, c2, "color2<-Color1");
                else SetP(6, ConstColor(1, 1, 1, 1), $"color2 white (template's {Describe(a.Properties1.ElementAtOrDefault(6))})");
                SetP(7, ConstColor(1, 1, 1, 1), "color3 white");
                SetP(11, Scalar(b.RotZ, Deg), "rotationZ" + DegNote);
                SetP(16, Scalar(b.RotSpeedZ, Deg), "angularSpeedZ" + DegNote);
                SetP(19, Scalar(b.AnimFrameTimeline), "frameIndex");
                break;
            case F1.FXActionData.ParticleAppearanceBillboardActionData59 b:
                if (KeepTemplateTex) done.Add($"texture: the template's (--keep-template-tex; ours would be {b.TextureID})");
                else SetI(1, Tex(b.TextureID, texMap), $"texture {b.TextureID}->{texMap.GetValueOrDefault(b.TextureID)}");
                if (b.AnimFrameSliceCountPerRow > 0) SetI(8, b.AnimFrameSliceCountPerRow, "columns");
                if (b.AnimFrameTotalCount > 0) SetI(9, b.AnimFrameTotalCount, "frames");
                if (ProtoEmitter && b.AnimFrameSliceCountPerRow <= 0) { SetI(8, 1, "columns 1"); SetI(9, 1, "frames 1 (one image, not the emitter slot's sprite sheet)"); }
                SetP(3, Scalar(b.ScaleX), "width");
                SetP(4, Scalar(b.ScaleY), "height");
                SetP(5, Color(b.ColorR, b.ColorG, b.ColorB, b.ColorA), "color1");
                SetP(6, ConstColor(1, 1, 1, 1), "color2 white");
                SetP(7, ConstColor(1, 1, 1, 1), "color3 white");
                SetP(11, Scalar(b.RotZ, Deg), "rotationZ" + DegNote);
                SetP(19, Scalar(b.AnimFrameTimeline), "frameIndex");
                break;
            case F1.FXActionData.ParticleAppearanceTracerActionData40 t:
                SetI(1, Tex(t.TextureID, texMap), $"texture {t.TextureID}->{texMap.GetValueOrDefault(t.TextureID)} (tracer drawn as a billboard)");
                SetP(5, Color(t.ColorR, t.ColorG, t.ColorB, t.ColorA), "color1");
                break;
        }
        return "set: " + string.Join(", ", done) + "; template's: orientation, emitter count/interval";
    }

    // Round 2 (docs/fx-port-study.md, "Converter round 2").
    // Blend: fields1[3] of 603 and 606. Both games use the same values with the same texture formats (--dump survey.txt:
    // 0 and 4 with alpha-less DXT1 = additive, 2 with alpha formats = normal), so DS1's value is written as it is (INFERRED).
    // Lifetime: DS1 71/40 Duration (× DurationMult), 59 the end of its latest curve; written as the slot's particle
    // lifetime (129 duration) when that is a positive constant, else as the slot's node duration (128): the template's
    // curves end at whichever of the two is positive (OBSERVED in f000523002/3), as DS1's curves end at Duration.
    static string BlendAndLifetime(F3.Container slot, F3.Action app, F1.FXActionData? data)
    {
        var done = new List<string>();
        int? blend = data switch
        {
            F1.FXActionData.ParticleAppearanceBillboardActionData59 b => b.BlendMode,
            F1.FXActionData.ClusterAppearanceBillboardActionData71 b => b.BlendMode,
            F1.FXActionData.ClusterAppearanceMultiTexBillboardActionData70 b => b.BlendMode,
            F1.FXActionData.Particle3DActionData108 b => b.BlendMode,
            F1.FXActionData.ParticleAppearanceTracerActionData40 b => b.BlendMode,
            _ => null,
        };
        int bi = app.Id == 605 ? 6 : 3;   // blendMode: 603 / 606 fields1[3], Model 605 fields1[6] (fxr docs)
        // --fx-model-keep-blend 1 (2026-11-08, test variants): a model slot keeps the donor's blend (Wrath of the Gods'
        // f525501: 4). b2p drew the Gravelord blades with DS1's 2: dark and see-through instead of glowing.
        if (app.Id == 605 && ModelKeepBlend && app.Fields1.Count > bi && app.Fields1[bi] is F3.Field.FieldInt keep)
        {
            done.Add($"blend {keep.Value} (the donor's; DS1 {blend})");
            blend = null;
        }
        if (blend is int bm && bm >= 0 && app.Fields1.Count > bi && app.Fields1[bi] is F3.Field.FieldInt fb)
        {
            done.Add($"blend {fb.Value}->{bm}");
            fb.Value = bm;
        }
        float dur = data switch
        {
            F1.FXActionData.ClusterAppearanceBillboardActionData71 b => b.Duration * (b.DurationMult > 0 ? b.DurationMult : 1),
            F1.FXActionData.ClusterAppearanceMultiTexBillboardActionData70 b => b.Duration * (b.DurationMult > 0 ? b.DurationMult : 1),
            F1.FXActionData.Particle3DActionData108 b => b.Duration * (b.DurationMult > 0 ? b.DurationMult : 1),
            F1.FXActionData.ParticleAppearanceTracerActionData40 t => t.Duration,
            F1.FXActionData d => LastTick(d),
            _ => 0,
        };
        if (dur > 0)
        {
            var acts = Actions(slot).ToList();
            var life = acts.FirstOrDefault(x => x.Id == 129 && x.Properties1.Count > 0 && ConstOf(x.Properties1[0]) > 0);
            var node = acts.FirstOrDefault(x => x.Id == 128 && x.Properties1.Count > 0);
            var target = life ?? node;
            if (target != null)
            {
                done.Add($"{(life != null ? "particle lifetime (129)" : "node duration (128)")} {ConstOf(target.Properties1[0]):G4}->{dur:G4} s");
                target.Properties1[0] = Prop(F3.PropertyType.Scalar, F3.PropertyInterpolationType.Constant, [dur]);
            }
        }
        return done.Count == 0 ? "blend/lifetime: template's" : string.Join(", ", done);
    }

    // A property for the report: its interpolation and first float fields (a constant colour is its r,g,b,a).
    static string Describe(F3.Property? p) => p == null ? "none"
        : $"{p.InterpolationType} {string.Join(",", p.Fields.Take(8).Select(f => f is F3.Field.FieldFloat x ? x.Value.ToString("G3", System.Globalization.CultureInfo.InvariantCulture) : "?"))}";

    static float ConstOf(F3.Property p) =>
        p.InterpolationType == F3.PropertyInterpolationType.One ? 1 : p.InterpolationType == F3.PropertyInterpolationType.Zero ? 0
        : p.Fields.FirstOrDefault() is F3.Field.FieldFloat f ? f.Value : float.NaN;

    // The end of the latest DS1 curve among an action's fields (seconds of the particle's life, as 71's ticks end at Duration).
    static float LastTick(F1.FXActionData d) =>
        d.GetType().GetFields(BindingFlags.Public | BindingFlags.Instance).Select(f => f.GetValue(d) as F1.FXField)
            .Select(Keys).Where(k => k != null && k.Count > 1).Select(k => k!.Max(x => x.T)).DefaultIfEmpty(0).Max();

    // DS1 emitter / movement → the latest converted slot's own DS3 actions, where it has them. Positions follow the two
    // games' parallel layouts (INFERRED): DS1 55 [Gravity, MovementFalloff, MovementFalloffMult] → DS3 55 [gravity,
    // acceleration, accelerationMultiplier]; DS1 105 [.., PhaseShift, TurnAngle, TurnInterval, FollowRate] → DS3 65
    // [gravity, speed, speedMultiplier, maxTurnAngle, followFactor] + fields1[1] turnInterval; DS1 28 EmitterSpeed → DS3 65
    // speed. DS1's 28/32 hold no particle count or interval (SoulsFormats FXR1: degree, spread, speed, box size): the
    // slot's DS3 emitter (300 interval / perEmission / totalEmissions) stays the template's.
    static string Movement(F3.Container slot, F1.FXActionData data)
    {
        var acts = Actions(slot).ToList();
        var done = new List<string>();
        void Set(int id, int i, F1.FXField? f, string n)
        {
            var a = acts.FirstOrDefault(x => x.Id == id);
            if (a != null && i < a.Properties1.Count && Scalar(f) is { } p) { a.Properties1[i] = p; done.Add($"{id}.{n}"); }
        }
        switch (data)
        {
            case F1.FXActionData.ClusterMovementAccelerationActionData55 m:
                Set(55, 0, m.Gravity, "gravity"); Set(55, 1, m.MovementFalloff, "acceleration"); Set(55, 2, m.MovementFalloffMult, "accelerationMultiplier");
                break;
            case F1.FXActionData.ClusterMovementPartialFollowActionData105 m:
                Set(65, 0, m.Gravity, "gravity"); Set(65, 1, m.MovementFalloff, "speed"); Set(65, 2, m.MovementFalloffMult, "speedMultiplier");
                Set(65, 3, m.TurnAngle, "maxTurnAngle"); Set(65, 4, m.FollowRate, "followFactor");
                if (acts.FirstOrDefault(x => x.Id == 65) is { } a65 && a65.Fields1.Count > 1 && a65.Fields1[1] is F3.Field.FieldInt ti && m.TurnInterval > 0)
                { ti.Value = m.TurnInterval; done.Add("65.turnInterval"); }
                break;
            case F1.FXActionData.ClusterEmitterConeActionData28 e:
                // -1 is common in DSR (Soul Arrow: 3 of 5 cones) and reads like a "keep" sentinel (UNKNOWN): not written
                if (Keys(e.EmitterSpeed) is { } k && k.All(x => x.V >= 0)) Set(65, 1, e.EmitterSpeed, "speed");
                else if (Keys(e.EmitterSpeed) != null) done.Add("speed -1 not written (sentinel?)");
                break;
        }
        return done.Count == 0 ? "template's (the slot has no matching DS3 action, or DS1 leaves the values empty); count/interval: template's 300"
            : $"mapped onto the slot: {string.Join(", ", done)}; count/interval: template's 300 (none in DS1)";
    }

    // LegacyTracer 606, DS3 layout (fxr docs): fields1 [1] texture; properties1 [4] color1.
    static string Tracer(F3.Action a, F1.FXActionData.ParticleAppearanceTracerActionData40 t, SortedDictionary<int, int> texMap)
    {
        var done = new List<string>();
        if (a.Fields1.Count > 1 && a.Fields1[1] is F3.Field.FieldInt fi) { fi.Value = Tex(t.TextureID, texMap); done.Add($"texture {t.TextureID}->{fi.Value}"); }
        if (Color(t.ColorR, t.ColorG, t.ColorB, t.ColorA) is { } c && a.Properties1.Count > 4) { a.Properties1[4] = c; done.Add("color1"); }
        return "set: " + string.Join(", ", done) + "; template's: width (DS1 TrailThickness is an int of unknown unit), segments, fades";
    }

    // ---- DS1 fields → DS3 properties. DS3 keyframes (observed on vanilla): [n, min.., max.., t1..tn, v1..vn] per component.

    static List<(float T, float V)>? Keys(F1.FXField? f) => f switch
    {
        F1.FXField.ConstFloat c => [(0, c.Value)],
        F1.FXField.FieldType25 r => [(0, r.Base)],
        _ => f?.GetType().GetField("Ticks")?.GetValue(f) is List<F1.FloatTick> ticks && ticks.Count > 0 ? ticks.Select(x => (x.Time, x.Value)).ToList() : null,
    };

    static F3.Property? Scalar(F1.FXField? f, float scale = 1)
    {
        var k = Keys(f);
        if (k == null) return null;
        if (k.Count == 1) return Prop(F3.PropertyType.Scalar, F3.PropertyInterpolationType.Constant, [k[0].V * scale]);
        var fields = new List<float> { k.Min(x => x.V) * scale, k.Max(x => x.V) * scale };
        fields.AddRange(k.Select(x => x.T)); fields.AddRange(k.Select(x => x.V * scale));
        return Prop(F3.PropertyType.Scalar, F3.PropertyInterpolationType.Linear, fields, k.Count);
    }

    // Model 605, DS3 layout (EvenTorset/fxr, ActionData[Model].games[DarkSouls3]): fields1 [0] orientation [1] model
    // [2-4] scaleVariationX/Y/Z [5] uniformScale [6] blendMode; properties1 [0-2] sizeX/Y/Z [3-5] rotationX/Y/Z
    // [10] angularSpeedZ [12] color1 [13] color2 [14] color3. DS1 108's model is not converted: ModelMap's DS3 model is drawn,
    // sized so its length matches the DS1 one; orientation stays the donor's.
    static string Model(F3.Action a, F1.FXActionData.Particle3DActionData108 m)
    {
        var done = new List<string>();
        void SetP(int i, F3.Property? p, string n) { if (p != null && i < a.Properties1.Count) { a.Properties1[i] = p; done.Add(n); } }
        var (ds3, k, why) = ModelMap.TryGetValue(m.ModelID, out var mm) ? mm : (ModelFallback, 1f, $"DS1 model {m.ModelID}: no entry, s{ModelFallback:D5} at DS1 size");
        if (a.Fields1.Count > 1 && a.Fields1[1] is F3.Field.FieldInt fm) { fm.Value = ds3; done.Add($"model {why}"); }
        SetP(0, Scalar(m.Scale2X, k * ModelScale) ?? Scalar(m.Scale1X, k * ModelScale), "sizeX" + ModelScaleNote);
        SetP(1, Scalar(m.Scale2Y, k * ModelScale) ?? Scalar(m.Scale1Y, k * ModelScale), "sizeY");
        SetP(2, Scalar(m.Scale2Z, k * ModelScale) ?? Scalar(m.Scale1Z, k * ModelScale), "sizeZ");
        SetP(3, Scalar(m.RotX, Deg), "rotationX" + DegNote);
        SetP(4, Scalar(m.RotY, Deg), "rotationY" + DegNote);
        SetP(5, Scalar(m.RotZ, Deg), "rotationZ" + DegNote);
        SetP(10, Scalar(m.RotSpeedZ, Deg), "angularSpeedZ" + DegNote);
        SetP(12, Color(m.Color2R, m.Color2G, m.Color2B, m.Color2A), "color1<-Color2");
        if (Color(m.Color1R, m.Color1G, m.Color1B, m.Color1A) is { } c2) SetP(13, c2, "color2<-Color1");
        else SetP(13, ConstColor(1, 1, 1, 1), "color2 white");
        SetP(14, ConstColor(1, 1, 1, 1), "color3 white");
        return "set: " + string.Join(", ", done) + "; donor's: orientation, emitter, texture (the DS3 model's own material)";
    }

    static F3.Property ConstColor(float r, float g, float b, float a) => Prop(F3.PropertyType.Color, F3.PropertyInterpolationType.Constant, [r, g, b, a]);

    static F3.Property? Color(F1.FXField? r, F1.FXField? g, F1.FXField? b, F1.FXField? a)
    {
        var ch = new[] { Keys(r), Keys(g), Keys(b), Keys(a) };
        if (ch.All(c => c == null)) return null;
        var times = ch.Where(c => c != null).SelectMany(c => c!.Select(x => x.T)).Distinct().Order().ToList();
        float At(List<(float T, float V)>? c, float t)
        {
            if (c == null) return 1;
            if (c.Count == 1 || t <= c[0].T) return c[0].V;
            for (int i = 1; i < c.Count; i++)
                if (t <= c[i].T) return c[i - 1].V + (c[i].V - c[i - 1].V) * (t - c[i - 1].T) / Math.Max(1e-6f, c[i].T - c[i - 1].T);
            return c[^1].V;
        }
        var vals = times.Select(t => ch.Select(c => At(c, t)).ToArray()).ToList();
        if (times.Count == 1) return ConstColor(vals[0][0], vals[0][1], vals[0][2], vals[0][3]);
        var fields = new List<float>();
        for (int j = 0; j < 4; j++) fields.Add(vals.Min(v => v[j]));
        for (int j = 0; j < 4; j++) fields.Add(vals.Max(v => v[j]));
        fields.AddRange(times);
        foreach (var v in vals) fields.AddRange(v);
        return Prop(F3.PropertyType.Color, F3.PropertyInterpolationType.Linear, fields, times.Count);
    }

    static F3.Property Prop(F3.PropertyType type, F3.PropertyInterpolationType interp, List<float> values, int? count = null)
    {
        var p = new F3.Property { PropertyType = type, InterpolationType = interp, IsLoop = false };
        if (count is int n) p.Fields.Add(new F3.Field.FieldInt(n));
        foreach (float v in values) p.Fields.Add(new F3.Field.FieldFloat(v));
        return p;
    }

    // =================================================================================================================
    // helpers

    internal static int Num(string name)
    {
        string n = Path.GetFileNameWithoutExtension(name.Replace('\\', '/'));
        var d = new string(n.SkipWhile(c => !char.IsDigit(c)).TakeWhile(char.IsDigit).ToArray());
        return d.Length > 0 ? int.Parse(d) : -1;
    }

    internal static string DdsKey(byte[] dds) =>
        dds.Length < 132 ? "?" : Encoding.ASCII.GetString(dds, 84, 4) is var four && four == "DX10" ? $"dxgi{BitConverter.ToInt32(dds, 128)}" : four.TrimEnd('\0');

    internal static IEnumerable<F3.Action> Actions(F3 f) => Actions(f.RootContainer);

    static IEnumerable<F3.Action> Actions(F3.Container c) =>
        c.Actions.Concat(c.Effects.SelectMany(e => e.Actions)).Concat(c.Containers.SelectMany(Actions));

    static int Name(string dir, int id, string text)
    {
        int n = 0;
        foreach (string bnd in new[] { "item_dlc1.msgbnd.dcx", "item_dlc2.msgbnd.dcx" })
        {
            string path = Path.Combine(dir, bnd);
            if (!File.Exists(path)) { Console.WriteLine($"  {bnd}: not found"); continue; }
            var b = BND4.Read(path);
            foreach (int fmgId in new[] { 10, 14 })
            {
                var f = b.Files.FirstOrDefault(x => x.ID == fmgId);
                if (f == null) { Console.WriteLine($"  {bnd}: no FMG {fmgId}"); continue; }
                var fmg = FMG.Read(f.Bytes);
                fmg.Entries.RemoveAll(e => e.ID == id);
                fmg.Entries.Add(new FMG.Entry(id, text));
                fmg.Entries.Sort((a, c) => a.ID.CompareTo(c.ID));
                f.Bytes = fmg.Write();
                n++;
            }
            string tmp = path + ".tmp";
            b.Write(tmp, new DCX.DcxDfltCompressionInfo(DCX.DfltCompressionPreset.DCX_DFLT_10000_44_9));
            File.Move(tmp, path, overwrite: true);
            var check = FMG.Read(BND4.Read(path).Files.First(x => x.ID == 10).Bytes)[id];
            Console.WriteLine($"  {bnd}: FMG 10/14 entry {id} = \"{check}\"");
        }
        return n > 0 ? 0 : 2;
    }

    // ---- --dump text

    static string Ds1Value(object? v) => v switch
    {
        null => "-",
        F1.FXField.ConstFloat c => $"{c.Value:G6}",
        F1.FXField.FieldType25 r => $"rand({r.Base:G6})",
        F1.FXField f when f.GetType().GetField("Ticks")?.GetValue(f) is List<F1.FloatTick> t =>
            $"{f.GetType().Name}[{string.Join(" ", t.Select(x => $"{x.Time:G4}:{x.Value:G4}"))}]",
        F1.FXField f => f.GetType().Name,
        float x => $"{x:G6}",
        _ => v.ToString() ?? "",
    };

    // A DS1 parameter node: its primitive fields, or its ticks (time:value, colours time:r/g/b/a).
    static string Ds1Node(F1.FXNode n)
    {
        var ticks = n.GetType().GetField("Ticks")?.GetValue(n);
        if (ticks is List<F1.FloatTick> ft) return "[" + string.Join(" ", ft.Select(x => $"{x.Time:G4}:{x.Value:G4}")) + "]";
        if (ticks is List<F1.ColorTick> ct) return "[" + string.Join(" ", ct.Select(x => $"{x.Time:G4}:{x.R:G3}/{x.G:G3}/{x.B:G3}/{x.A:G3}")) + "]";
        if (ticks is System.Collections.IEnumerable other) return "[" + string.Join(" ", other.Cast<object>().Select(x => string.Join("/",
            x.GetType().GetFields(BindingFlags.Public | BindingFlags.Instance).Select(f => $"{f.GetValue(x):G4}")
            .Concat(x.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance).Select(p => $"{p.GetValue(x):G4}"))))) + "]";
        return string.Join(",", n.GetType().GetFields(BindingFlags.Public | BindingFlags.Instance).Where(f => f.FieldType.IsPrimitive).Select(f => $"{f.GetValue(n)}"));
    }

    static List<string> DumpDs1(F1 fx)
    {
        var lines = new List<string>();
        var seen = new HashSet<object>(ReferenceEqualityComparer.Instance);
        void Go(object? o, int depth)
        {
            if (o == null || o is string || o.GetType().IsPrimitive || !seen.Add(o)) return;
            string pad = new(' ', Math.Min(depth, 30));
            if (o is F1.FXNode.ActionCallNode ac)
            {
                var c = ac.Container;
                string data = c?.ActionData == null ? "" : " " + string.Join(" ", c.ActionData.GetType().GetFields(BindingFlags.Public | BindingFlags.Instance)
                    .Where(f => f.Name != "DS1RData").Select(f => $"{f.Name}={Ds1Value(f.GetValue(c.ActionData))}"));
                string nodes = c?.FXNodes == null ? "" : " nodes[" + string.Join(" ", c.FXNodes.Select(n => n.GetType().Name.Replace("Node", "") + ":" + Ds1Node(n))) + "]";
                lines.Add($"{pad}action {ac.ActionType}{data}{nodes}");
            }
            else if (o is F1.FXNode.EffectCreateNode133 e133) lines.Add($"{pad}effect133 id={e133.EffectID} unk={e133.Unk}");
            else if (o is F1.FXNode.EffectCreateNode134 e134) lines.Add($"{pad}effect134 id={e134.EffectID} unk={e134.Unk}");
            if (o is F1.FXActionData or F1.FXField) return;
            if (o is System.Collections.IEnumerable list) { foreach (var x in list) Go(x, depth); return; }
            if (o.GetType().Namespace != "SoulsFormats") return;
            foreach (var f in o.GetType().GetFields(BindingFlags.Public | BindingFlags.Instance)) Go(f.GetValue(o), depth + 1);
        }
        Go(fx.RootFXNode, 0);
        return lines;
    }

    /// <summary>Blend mode against the texture's DDS format over every DSR effect (59/71/40) and every DS3 commoneffects
    /// BillboardEx (603 fields1[3]): a texture without alpha (DXT1) can only be drawn additively, so the pairing shows
    /// which blend value means additive in each game. Also DS3's emitter (300) and lifetime (129) values.</summary>
    static List<string> Survey(Dictionary<int, BinderFile> dsrFiles, List<string> ds3Effect, List<string> ds3Res)
    {
        var lines = new List<string> { "== DSR: action, BlendMode, texture DDS format -> count" };
        var dsrTex = new Dictionary<int, string>();
        foreach (var (key, f) in dsrFiles.Where(x => x.Key < 0 && x.Key > -10_000_000))
            try { dsrTex[-key] = DdsKey(TPF.Read(f.Bytes).Textures[0].Bytes); } catch { }
        var c1 = new SortedDictionary<string, int>();
        var dur71 = new List<float>();
        foreach (var (key, f) in dsrFiles.Where(x => x.Key > 0))
        {
            F1 fx; try { fx = FXR1.Read(f.Bytes); } catch { continue; }
            var acts = new List<Ds1Action>(); Walk(fx.RootFXNode, new HashSet<object>(ReferenceEqualityComparer.Instance), acts, []);
            foreach (var a in acts)
            {
                (int blend, int tex) = a.Data switch
                {
                    F1.FXActionData.ParticleAppearanceBillboardActionData59 b => (b.BlendMode, b.TextureID),
                    F1.FXActionData.ClusterAppearanceBillboardActionData71 b => (b.BlendMode, b.TextureID),
                    F1.FXActionData.ParticleAppearanceTracerActionData40 b => (b.BlendMode, b.TextureID),
                    _ => (-1, 0),
                };
                if (a.Data is F1.FXActionData.ClusterAppearanceBillboardActionData71 d71) dur71.Add(d71.Duration);
                if (blend < 0) continue;
                string k = $"{a.Type} blend {blend} {dsrTex.GetValueOrDefault(tex, "?")}";
                c1[k] = c1.GetValueOrDefault(k) + 1;
            }
        }
        lines.AddRange(c1.Select(x => $"   {x.Key}: {x.Value}"));
        if (dur71.Count > 0) lines.Add($"   71 Duration: min {dur71.Min():G4} median {dur71.Order().ElementAt(dur71.Count / 2):G4} max {dur71.Max():G4} (n {dur71.Count})");

        lines.Add(""); lines.Add("== DS3 commoneffects: 603 blendMode (fields1[3]), texture DDS format -> count; 300 / 129 values");
        var ds3Tex = new Dictionary<int, string>();
        foreach (var p in ds3Res.Where(p => p.Contains("commoneffects")))
            foreach (var f in BND4.Read(p).Files.Where(f => f.Name.EndsWith(".tpf", StringComparison.OrdinalIgnoreCase)))
                try { ds3Tex[Num(f.Name)] = DdsKey(TPF.Read(f.Bytes).Textures[0].Bytes); } catch { }
        var c3 = new SortedDictionary<string, int>();
        var emit = new SortedDictionary<string, int>(); var life = new SortedDictionary<string, int>();
        string Short(F3.Property p) => $"{p.InterpolationType}({string.Join(",", p.Fields.Take(6).Select(f => f is F3.Field.FieldFloat x ? $"{x.Value:G4}" : f is F3.Field.FieldInt i ? $"{i.Value}" : "?"))})";
        foreach (var p in ds3Effect.Where(p => p.Contains("commoneffects")))
            foreach (var f in BND4.Read(p).Files.Where(f => f.Name.EndsWith(".fxr", StringComparison.OrdinalIgnoreCase)))
            {
                F3 fx; try { fx = FXR3.Read(f.Bytes); } catch { continue; }
                foreach (var a in Actions(fx))
                {
                    if (a.Id == 603 && a.Fields1.Count > 3 && a.Fields1[3] is F3.Field.FieldInt bm && a.Fields1[1] is F3.Field.FieldInt tx)
                    { string k = $"603 blend {bm.Value} {ds3Tex.GetValueOrDefault(tx.Value, "?")}"; c3[k] = c3.GetValueOrDefault(k) + 1; }
                    if (a.Id == 300 && a.Properties1.Count >= 3)
                    { string k = $"300 interval {Short(a.Properties1[0])} per {Short(a.Properties1[1])} total {Short(a.Properties1[2])}"; emit[k] = emit.GetValueOrDefault(k) + 1; }
                    if (a.Id == 129 && a.Properties1.Count >= 1)
                    { string k = $"129 duration {Short(a.Properties1[0])}"; life[k] = life.GetValueOrDefault(k) + 1; }
                }
            }
        lines.AddRange(c3.Select(x => $"   {x.Key}: {x.Value}"));
        lines.AddRange(emit.OrderByDescending(x => x.Value).Take(25).Select(x => $"   {x.Key}: {x.Value}"));
        lines.AddRange(life.OrderByDescending(x => x.Value).Take(25).Select(x => $"   {x.Key}: {x.Value}"));
        return lines;
    }

    static string Ds3Prop(F3.Property p) =>
        $"{p.PropertyType}/{p.InterpolationType}{(p.IsLoop ? "/loop" : "")}({string.Join(",", p.Fields.Select(f => f is F3.Field.FieldInt i ? $"{i.Value}" : f is F3.Field.FieldFloat x ? $"{x.Value:G5}" : "?"))})";

    static string Ds3Action(F3.Action a) =>
        $"A{a.Id} f1[{string.Join(",", a.Fields1.Select(f => f is F3.Field.FieldInt i ? $"{i.Value}" : f is F3.Field.FieldFloat x ? $"{x.Value:G5}" : "?"))}]" +
        $" f2[{string.Join(",", a.Fields2.Select(f => f is F3.Field.FieldInt i ? $"{i.Value}" : f is F3.Field.FieldFloat x ? $"{x.Value:G5}" : "?"))}]" +
        $" p1[{string.Join(" ", a.Properties1.Select(Ds3Prop))}] p2[{string.Join(" ", a.Properties2.Select(Ds3Prop))}]";

    internal static List<string> DumpDs3(F3 fx)
    {
        var lines = new List<string>
        {
            $"id {fx.Id}",
            $"ReferenceList [{string.Join(",", fx.ReferenceList.Order())}]",
            $"ExternalValueList [{string.Join(",", fx.ExternalValueList.Order())}]",
            $"UnkBloodEnabler [{string.Join(",", fx.UnkBloodEnabler)}]",
        };
        void Go(F3.Container c, int depth)
        {
            string pad = new(' ', depth * 2);
            lines.Add($"{pad}container");
            foreach (var a in c.Actions) lines.Add($"{pad}  {Ds3Action(a)}");
            foreach (var e in c.Effects)
            {
                lines.Add($"{pad}  effect {e.Id}");
                foreach (var a in e.Actions) lines.Add($"{pad}    {Ds3Action(a)}");
            }
            foreach (var ch in c.Containers) Go(ch, depth + 1);
        }
        Go(fx.RootContainer, 0);
        return lines;
    }

    static readonly XmlSerializer FxrXml = new(typeof(F3));
    static readonly XmlSerializer ContainerXml = new(typeof(F3.Container));

    static F3 Clone(F3 f) { var s = new StringWriter(); FxrXml.Serialize(s, f); return (F3)FxrXml.Deserialize(new StringReader(s.ToString()))!; }
    static F3.Container CloneContainer(F3.Container c) { var s = new StringWriter(); ContainerXml.Serialize(s, c); return (F3.Container)ContainerXml.Deserialize(new StringReader(s.ToString()))!; }
    static string Xml(F3 f) { var s = new StringWriter(); FxrXml.Serialize(s, f); return s.ToString(); }

    /// <summary>Writes <paramref name="added"/> into a binder with the header of <paramref name="vanilla"/> (standalone: only
    /// the added files; else the vanilla files plus the added ones). Binder ids continue after the vanilla maximum.</summary>
    internal static void WriteBinder(BND4 vanilla, List<(string Name, byte[] Bytes)> added, string path, bool standalone)
    {
        var flags = vanilla.Files[0].Flags;
        int next = vanilla.Files.Max(f => f.ID) + 1;
        if (standalone) vanilla.Files.Clear();
        foreach (var (n, b) in added) vanilla.Files.Add(new BinderFile(flags, next++, n, b));
        string tmp = path + ".tmp";
        vanilla.Write(tmp);
        File.Move(tmp, path, overwrite: true);
    }

    internal static int Validate(string effBnd, string resBnd, SortedSet<int> knownActions, List<string> report)
    {
        int bad = 0;
        var tex = BND4.Read(resBnd).Files.Select(f => Num(f.Name)).ToHashSet();
        foreach (var f in BND4.Read(effBnd).Files)
        {
            F3 a;
            try { a = FXR3.Read(f.Bytes); }
            catch (Exception e) { report.Add($"   {Path.GetFileName(f.Name)}: FXR3 re-read FAILED: {e.Message}"); bad++; continue; }
            var b = FXR3.Read(a.Write());
            bool same = Xml(a) == Xml(b);
            var ids = Actions(a).Select(x => (int)x.Id).ToHashSet();
            var unknown = ids.Where(i => !knownActions.Contains(i)).ToList();
            // textures: field 1 of every drawing action we write (603/606) and of the template's other drawing actions
            var used = Actions(a).Where(x => x.Id is >= 600 and <= 608 && x.Fields1.Count > 1 && x.Fields1[1] is F3.Field.FieldInt).Select(x => ((F3.Field.FieldInt)x.Fields1[1]).Value).ToHashSet();
            var ours = used.Where(t => t >= TexBase && t < TexBase + 1000).ToList();
            var missing = ours.Where(t => !tex.Contains(t)).ToList();
            var vanillaTex = used.Where(t => !(t >= TexBase && t < TexBase + 1000) && t > 0).ToList();
            report.Add($"   {Path.GetFileName(f.Name)} (id {a.Id}): re-read ok; write->read {(same ? "same model" : "MODEL DIFFERS")}; actions {string.Join(" ", ids.Order())} " +
                       $"{(unknown.Count == 0 ? "(all seen in vanilla DS3)" : $"UNKNOWN to vanilla: {string.Join(",", unknown)}")}; our textures {string.Join(",", ours.Order())} {(missing.Count == 0 ? "all in the TPF binder" : $"MISSING {string.Join(",", missing)}")}; template textures kept {string.Join(",", vanillaTex.Order())}");
            if (!same) bad++;
            if (unknown.Count > 0) bad++;
            if (missing.Count > 0) bad++;
        }
        foreach (var f in BND4.Read(resBnd).Files)
        {
            var t = TPF.Read(f.Bytes);
            bool ok = t.Textures.Count == 1 && t.Textures[0].Name == Path.GetFileNameWithoutExtension(f.Name);
            report.Add($"   {Path.GetFileName(f.Name)}: TPF re-read ok, texture {t.Textures[0].Name} format {t.Textures[0].Format}{(ok ? "" : " NAME MISMATCH")}");
            if (!ok) bad++;
        }
        return bad;
    }

    internal static int ValidateOverride(string eff, int effCount, string res, int resCount, List<string> report)
    {
        int e = BND4.Read(eff).Files.Count, r = BND4.Read(res).Files.Count;
        bool ok = e == effCount && r == resCount;
        report.Add($"   override binders: {Path.GetFileName(eff)} {e} files, {Path.GetFileName(res)} {r} files {(ok ? "(vanilla + ours)" : "COUNT MISMATCH")}");
        return ok ? 0 : 1;
    }
}

using System.Globalization;
using System.Numerics;
using GearPort.Movesets;
using Lordran.Tools.Formats.Havok;
using Lordran.Tools.Formats.Morpheme;
using SoulsFormats;
using Lordran.Tools.Build.Chr;

// BossPoses <models.tsv> <out dir> <game: dsr|ds2|ds3> <chr dir>[;<chr dir>...] [boss ids...]
// DS2: the chr dirs hold both model\chr\cXXXX.bnd and morpheme4\chr\cXXXX.anibnd(.dcx) (give the data dir's two folders).
// For each boss's chr: its first attack clip (DSR a00_3000.hkx, DS3 a000_003000.hkx, else the lowest 3xxx), the frame
// that moves furthest from the clip's first frame within its middle (20%..75%), written as per-bone bind -> posed
// matrices in FromSoftware space (posed = bind * M, row vectors; the format of data/ref/poses/*.tsv).
if (args.Length < 4)
{
    Console.Error.WriteLine("usage: BossPoses <models.tsv> <out dir> <dsr|ds3> <chr dir>[;...] [boss ids]");
    return 1;
}
string tsv = args[0], outDir = args[1], game = args[2];
var dirs = args[3].Split(';');
var only = args.Skip(4).ToHashSet();
Directory.CreateDirectory(outDir);
// data/codex/models.tsv (it has a "pose" column) works too: ids filter by title or chr, and "idle" rows take a standing
// frame of the chr's idle clip (DSR a00_0000, DS3 a000_000000, DS2 a clip named idle or wait) instead of an attack.
var lines = File.ReadAllLines(tsv);
bool codex = lines[0].Split('\t').Contains("pose");
var rows = lines.Skip(1).Select(l => l.Split('\t')).Where(f => f.Length > 2 && f[0] == game).ToList();
var chrs = rows.Where(f => only.Count == 0 || only.Contains(f[1]) || only.Contains(f[2]))
    .SelectMany(f => f[2].Split(' ', StringSplitOptions.RemoveEmptyEntries)).Where(c => c.StartsWith('c'))
    .Select(c => c.Split('[')[0]).Distinct().ToList(); // "c5020[9]": the chr with only some mesh groups shown
// A chr shown at rest on any of its pages stands idle.
var idle = codex ? rows.Where(f => f.Length > 3 && f[3] == "idle").Select(f => f[2]).ToHashSet() : [];
int ok = 0;
foreach (var chr in chrs)
{
    try
    {
        bool still = idle.Contains(chr);
        Readability.Current = $"{game}\t{chr}";
        Readability.Last = null;
        var (clipName, frame, pose) = game == "dsr" ? Dsr(chr, still) : game == "ds2" ? Ds2(chr, still) : Ds3(chr, still);
        string path = Path.Combine(outDir, $"{game}-{chr}.tsv");
        using var w = new StreamWriter(path);
        w.WriteLine($"# {game.ToUpperInvariant()} {chr} {clipName} frame {frame:0.#}: per bone, the matrix taking a bind-pose point to its posed place");
        w.WriteLine("# (FromSoftware space, row vectors: posed = bind * M). Columns: bone, m11 m12 m13 m21 m22 m23 m31 m32 m33 m41 m42 m43.");
        if (Readability.Last is { } read) w.WriteLine($"# readability: {read}");
        foreach (var (bone, m) in pose)
            w.WriteLine(bone + "\t" + string.Join(" ", new[] { m.M11, m.M12, m.M13, m.M21, m.M22, m.M23, m.M31, m.M32, m.M33, m.M41, m.M42, m.M43 }
                .Select(v => v.ToString("0.#####", CultureInfo.InvariantCulture))));
        Console.WriteLine($"{chr}: {clipName} frame {frame:0.#}, {pose.Count} bones{(Readability.Last is { } r ? $"; {r}" : "")}");
        ok++;
    }
    catch (Exception ex) { Console.WriteLine($"{chr}: FAILED {ex.GetType().Name}: {(ex.InnerException ?? ex).Message}"); }
}
Console.WriteLine($"{ok}/{chrs.Count} posed");
// readability-<game>.tsv: each pose's scores, for finding lords whose head the pose hides and the view_yaw that shows it.
File.WriteAllLines(Path.Combine(outDir, $"readability-{game}.tsv"),
    new[] { "game\tchr\tclip\tframe\thead_covered\tfacing\topen\tscore\tview_yaw\tfront_head_covered\tfront_score\tactive_frame\tactive_head_covered\tactive_score" }.Concat(Readability.Report));
return 0;

string Find(string file) => dirs.Select(d => Path.Combine(d, file)).FirstOrDefault(File.Exists)
                           ?? throw new FileNotFoundException(file);

(string, float, List<(string, Matrix4x4)>) Dsr(string chr, bool still)
{
    // A variant without an anibnd (c2511, the female Undead Merchant) moves with its base chr's (c2510).
    var ani = BND3.Read(dirs.Select(d => Path.Combine(d, chr + ".anibnd.dcx")).FirstOrDefault(File.Exists) ?? Find(chr[..^1] + "0.anibnd.dcx"));
    var skel = Ds1AnimBridge.ReadSkeleton(new HkTagfile(FileNamed(ani, "skeleton.hkx")!));
    var (name, bytes) = PickClip(ani, n => n.StartsWith("a00_") && int.TryParse(n[4..8], out int id) ? id : -1, still, Chosen(chr));
    var anim = new HkSplineAnim(new HkTagfile(bytes));
    var flver = FLVER2.Read(PartFlver(BND3.Read(Find(chr + ".chrbnd.dcx")), chr));
    return Pose(name, anim, skel, flver, still, Chosen(chr));
}

// Bodies whose default pick reads badly name their clip (a part of its file name), and optionally its frame and
// "rotations only". BOSSPOSE_CLIP / BOSSPOSE_FRAME / BOSSPOSE_ROT=1 override for looking at one.
// - DSR c5390 (the Four Kings): their attack clips stretch the limbs through translation tracks (an arm became a 6 m
//   pole, the legs stilts); their rotations alone keep the body's own proportions.
// - DSR c2360 (Smough): a00_3000 rolls him onto his back mid-swing; a00_3004's overhead hammer keeps him upright.
// - DSR c5330 (Frampt and Kaathe): the idle's translations sink the serpent into its hole, leaving only the mound;
//   its rotations alone rear him up, head bowed to speak.
// - DS3 c5140 (Pontiff Sulyvahn): every attack clip lunges, and his long cape, skinned to the torso and both legs at
//   once (the game drapes it with cloth physics), tore into streaks between them; his guard stance, from his idle
//   a000_000020, keeps it hanging whole.
static ClipChoice? Chosen(string chr)
{
    var known = new Dictionary<string, ClipChoice>
    {
        ["c5390"] = new("a00_3000", null, true),
        ["c2360"] = new("a00_3004", null, false),
        ["c5330"] = new("a00_0000", null, true),
        ["c5140"] = new("a000_000020", 45, false),
    };
    var env = Environment.GetEnvironmentVariable("BOSSPOSE_CLIP");
    float? frame = float.TryParse(Environment.GetEnvironmentVariable("BOSSPOSE_FRAME"), NumberStyles.Float, CultureInfo.InvariantCulture, out var f) ? f : null;
    bool rot = Environment.GetEnvironmentVariable("BOSSPOSE_ROT") == "1";
    if (env != null) return new ClipChoice(env, frame, rot);
    return known.TryGetValue(chr, out var c) ? c with { Frame = frame ?? c.Frame, RotationsOnly = rot || c.RotationsOnly } : null;
}

(string, float, List<(string, Matrix4x4)>) Ds3(string chr, bool still)
{
    var chrbnd = BND4.Read(Find(chr + ".chrbnd.dcx"));
    var flver = FLVER2.Read(PartFlver(chrbnd, chr));
    // Chrs without clips of their own (c1442's anibnd holds only a placeholder) move with another's: SharedAnibnd.
    bool HasClips(IBinder b) => b.Files.Any(f => Path.GetFileName(f.Name.Replace('\\', '/')).StartsWith("a000_", StringComparison.OrdinalIgnoreCase));
    var ani = BND4.Read(Find(chr + ".anibnd.dcx"));
    if (!HasClips(ani) && SharedAnibnd(flver, chr) is { } shared) ani = BND4.Read(shared);
    // DS3's Skeleton.HKX has no type section; the chr's ragdoll .HKX donates hkaSkeleton's layout (as GearPort does).
    var skelPf = new HkPackfile(FileNamed(ani, "skeleton.hkx")!);
    var donor = chrbnd.Files.FirstOrDefault(f => f.Name.EndsWith(chr + ".hkx", StringComparison.OrdinalIgnoreCase));
    // A chr without a ragdoll (c6310 Filianore) borrows the type section of any other chr's: the layout is the game's.
    donor ??= dirs.Where(Directory.Exists).SelectMany(d => Directory.GetFiles(d, "c*.chrbnd.dcx")).Select(p => BND4.Read(p).Files
        .FirstOrDefault(f => System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileName(f.Name), @"^c\d{4}\.hkx$", System.Text.RegularExpressions.RegexOptions.IgnoreCase)))
        .FirstOrDefault(f => f != null);
    if (donor != null) skelPf.AdoptTypes(new HkPackfile(donor.Bytes));
    var readSkeleton = typeof(Ds3AnimSource).GetMethod("ReadSkeleton", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
    var skel = (Ds1AnimBridge.Ds1Skeleton)readSkeleton.Invoke(null, [skelPf])!;
    var (name, bytes) = PickClip(ani, n => n.StartsWith("a000_") && int.TryParse(n[5..11], out int id) ? id : -1, still, Chosen(chr));
    var anim = Ds3AnimSource.ReadClip(bytes).Anim;
    return Pose(name, anim, skel, flver, still, Chosen(chr));
}

static byte[]? FileNamed(IBinder bnd, string name) =>
    bnd.Files.FirstOrDefault(f => Path.GetFileName(f.Name.Replace('\\', '/')).Equals(name, StringComparison.OrdinalIgnoreCase))?.Bytes;

static byte[] PartFlver(IBinder bnd, string chr) =>
    (bnd.Files.FirstOrDefault(f => Path.GetFileName(f.Name.Replace('\\', '/')).Equals(chr + ".flver", StringComparison.OrdinalIgnoreCase))
     ?? bnd.Files.First(f => f.Name.EndsWith(".flver", StringComparison.OrdinalIgnoreCase))).Bytes;

/// <summary>
/// The first attack clip: 3000 if present, else the lowest id in 3000..3999, else the lowest id over 0. Standing
/// <paramref name="still"/>: the idle, id 0 (else the lowest id under 1000).
/// </summary>
static (string, byte[]) PickClip(IBinder ani, Func<string, int> idOf, bool still = false, ClipChoice? chosen = null)
{
    var clips = ani.Files.Select(f => (Name: Path.GetFileName(f.Name.Replace('\\', '/')).ToLowerInvariant(), f.Bytes))
        .Select(c => (c.Name, c.Bytes, Id: idOf(c.Name))).Where(c => c.Id >= 0 && c.Bytes.Length > 0).ToList();
    // BOSSPOSE_LIST=1 prints the clips.
    if (Environment.GetEnvironmentVariable("BOSSPOSE_LIST") == "1") foreach (var c in clips) Console.WriteLine($"  {c.Name}\t{c.Bytes.Length}");
    if (!still && chosen != null && clips.FirstOrDefault(c => c.Name.Contains(chosen.Clip, StringComparison.OrdinalIgnoreCase)) is { Name: not null } named)
        return (named.Name, named.Bytes);
    var rest = clips.Where(c => c.Id < 1000).OrderBy(c => c.Id).FirstOrDefault();
    if (still && rest.Name != null) return (rest.Name, rest.Bytes);
    var pick = clips.Where(c => c.Id >= 3000 && c.Id < 4000).OrderBy(c => c.Id).FirstOrDefault();
    if (pick.Name == null) pick = clips.Where(c => c.Id > 0).OrderBy(c => c.Id).FirstOrDefault();
    if (pick.Name == null) throw new InvalidDataException("no clip");
    return (pick.Name, pick.Bytes);
}

/// <summary>Samples the clip's most striking middle frame and turns it into bind -> posed matrices per FLVER node.</summary>
static (string, float, List<(string, Matrix4x4)>) Pose(string clip, HkSplineAnim anim, Ds1AnimBridge.Ds1Skeleton skel, FLVER2 flver, bool still = false, ClipChoice? chosen = null)
{
    bool rotOnly = chosen?.RotationsOnly == true;
    // Rotations only: each bone keeps its bind offset from its parent and its size.
    (Vector3 T, Quaternion R, Vector3 S) Sample(int track, float frame, Vector3 bindT)
    {
        var (T, R, S) = anim.Sample(track, frame);
        return rotOnly ? (bindT, R, Vector3.One) : (T, R, S);
    }
    // Havok bone -> track.
    var trackOf = new Dictionary<string, int>();
    for (int t = 0; t < anim.TrackCount && t < anim.TrackToBone.Length; t++)
    {
        int b = anim.TrackToBone[t];
        if (b >= 0 && b < skel.Names.Count) trackOf.TryAdd(skel.Names[b], t);
    }
    // Which frame: the one furthest (summed rotation change) from frame 0, in the middle of the clip, among the
    // frames where the body stays roughly upright (a lord mid-dive or lying in a slam reads badly on a stage).
    int n = anim.NumFrames;
    float best = n / 2, bestScore = -1;
    int hipsNode = HipsOf(flver);
    Matrix4x4 HipsAt(int f)
    {
        var m = Matrix4x4.Identity;
        for (int j = hipsNode, d = 0; j >= 0 && d < 256; j = flver.Nodes[j].ParentIndex, d++)
        {
            var node = flver.Nodes[j];
            if (node.ParentIndex >= 0 && trackOf.TryGetValue(node.Name.Trim(), out int tj))
            {
                var (T, R, S) = Sample(tj, f, node.Translation);
                if (S.LengthSquared() < 1e-6f) S = Vector3.One;
                m *= Matrix4x4.CreateScale(S) * Matrix4x4.CreateFromQuaternion(Quaternion.Normalize(R)) * Matrix4x4.CreateTranslation(T);
            }
            else m *= node.ComputeLocalTransform();
        }
        return m;
    }
    Matrix4x4 hipsBind = Matrix4x4.Identity;
    for (int j = hipsNode, d = 0; j >= 0 && d < 256; j = flver.Nodes[j].ParentIndex, d++) hipsBind *= flver.Nodes[j].ComputeLocalTransform();
    float bestTilt = float.MaxValue; float leastTilted = n / 2;
    var candidates = new List<(int Frame, double Change)>();
    for (int f = (int)(n * 0.2f); f <= (int)(n * 0.75f); f++)
    {
        float tilt = hipsNode >= 0 ? Tilt(hipsBind, HipsAt(f)) : 0;
        if (tilt < bestTilt) { bestTilt = tilt; leastTilted = f; }
        if (tilt > 35) continue;
        float score = 0;
        foreach (var t in trackOf.Values)
        {
            var a = anim.Sample(t, 0).R;
            var q = anim.Sample(t, f).R;
            score += 1 - MathF.Abs(Quaternion.Dot(Quaternion.Normalize(a), Quaternion.Normalize(q)));
        }
        candidates.Add((f, score));
        if (score > bestScore) { bestScore = score; best = f; }
    }
    if (bestScore < 0) best = leastTilted;
    // At rest: the idle's middle frame, not its most changed one.
    if (still) best = n / 2;

    int count = flver.Nodes.Count;
    // Of the most active frames, one that keeps the head in view (Readability); then the view_yaw that shows it best.
    var samples = Readability.Samples(flver);
    if (!still && candidates.Count > 0) best = Readability.Choose(candidates, f => At(f), flver, samples);
    if (chosen?.Frame is float fixedFrame) best = Math.Clamp(fixedFrame, 0, n - 1);
    var result = At(best);
    Readability.Note(clip, best, flver, samples, result);
    return (clip, best, result);

    List<(string, Matrix4x4)> At(float frame)
    {
        var bindLocal = new Matrix4x4[count];
        var posedLocal = new Matrix4x4[count];
        for (int i = 0; i < count; i++)
        {
            var node = flver.Nodes[i];
            var local = node.ComputeLocalTransform();
            var pl = local;
            if (trackOf.TryGetValue(node.Name.Trim(), out int t))
            {
                var (T, R, S) = Sample(t, frame, node.Translation);
                // BOSSPOSE_REF=1 writes the Havok reference pose instead: every matrix should come out as identity, which
                // checks that Havok and FLVER bones agree (they do for DSR and DS3 once the root keeps its bind transform).
                if (Environment.GetEnvironmentVariable("BOSSPOSE_REF") == "1")
                {
                    int hb = skel.Names.IndexOf(node.Name.Trim());
                    T = new Vector3(skel.RefPos[hb][0], skel.RefPos[hb][1], skel.RefPos[hb][2]);
                    R = new Quaternion(skel.RefRot[hb][0], skel.RefRot[hb][1], skel.RefRot[hb][2], skel.RefRot[hb][3]);
                    S = Vector3.One;
                }
                // The root (Master) keeps its bind transform: Havok's carries a turn the model's does not.
                if (node.ParentIndex < 0) { bindLocal[i] = local; posedLocal[i] = local; continue; }
                if (S.LengthSquared() < 1e-6f) S = Vector3.One;
                pl = Matrix4x4.CreateScale(S) * Matrix4x4.CreateFromQuaternion(Quaternion.Normalize(R)) * Matrix4x4.CreateTranslation(T);
            }
            bindLocal[i] = local;
            posedLocal[i] = pl;
        }
        // Bones Havok hangs from another parent than the FLVER does (a rider's: the Nameless King's King_Pelvis is under a
        // dragon neck bone in c5030's FLVER, under the King's own root in the clip's skeleton) take their pose relative
        // to the FLVER parent from Havok's own chain. Composed with the FLVER's parent instead, the King sat inside the
        // dragon's neck, upside down.
        var havokWorld = new Dictionary<int, Matrix4x4>();
        Matrix4x4 HavokWorld(int hb)
        {
            if (havokWorld.TryGetValue(hb, out var known)) return known;
            Matrix4x4 local;
            if (trackOf.TryGetValue(skel.Names[hb], out int ht))
            {
                var (T, R, S) = Sample(ht, frame, new Vector3(skel.RefPos[hb][0], skel.RefPos[hb][1], skel.RefPos[hb][2]));
                if (S.LengthSquared() < 1e-6f) S = Vector3.One;
                local = Matrix4x4.CreateScale(S) * Matrix4x4.CreateFromQuaternion(Quaternion.Normalize(R)) * Matrix4x4.CreateTranslation(T);
            }
            else
            {
                var r = skel.RefRot[hb];
                local = Matrix4x4.CreateFromQuaternion(Quaternion.Normalize(new Quaternion(r[0], r[1], r[2], r[3])))
                        * Matrix4x4.CreateTranslation(skel.RefPos[hb][0], skel.RefPos[hb][1], skel.RefPos[hb][2]);
            }
            int parent = hb < skel.Parents.Count ? skel.Parents[hb] : -1;
            return havokWorld[hb] = parent >= 0 && parent != hb ? local * HavokWorld(parent) : local;
        }
        for (int i = 0; i < count; i++)
        {
            var node = flver.Nodes[i];
            if (node.ParentIndex < 0) continue;
            int hb = skel.Names.IndexOf(node.Name.Trim());
            int hp = skel.Names.IndexOf(flver.Nodes[node.ParentIndex].Name.Trim());
            if (hb < 0 || hp < 0 || hb >= skel.Parents.Count || skel.Parents[hb] == hp) continue;
            Matrix4x4.Invert(HavokWorld(hp), out var parentInverse);
            posedLocal[i] = HavokWorld(hb) * parentInverse;
        }
        Matrix4x4 World(Matrix4x4[] locals, int i)
        {
            var m = Matrix4x4.Identity;
            for (int j = i, d = 0; j >= 0 && j < count && d < 256; j = flver.Nodes[j].ParentIndex, d++) m *= locals[j];
            return m;
        }
        var bind = Enumerable.Range(0, count).Select(i => World(bindLocal, i)).ToArray();
        var posed = Enumerable.Range(0, count).Select(i => World(posedLocal, i)).ToArray();
        return Finish(flver, bind, posed);
    }
}

/// <summary>Bind -> posed matrices per FLVER node, with the body turned back to face the way it does at rest.</summary>
static List<(string, Matrix4x4)> Finish(FLVER2 flver, Matrix4x4[] bind, Matrix4x4[] posed)
{
    int count = flver.Nodes.Count;
    // Keep the body facing the way it does at rest: spinning attacks (Sif's) would show the lord's back. The turn of
    // the pelvis (or the bone carrying the most of the body) about the vertical is taken back out around that bone.
    int hips = HipsOf(flver);
    if (hips >= 0 && Environment.GetEnvironmentVariable("BOSSPOSE_REF") != "1")
    {
        var b = bind[hips]; var p = posed[hips];
        int axis = Enumerable.Range(0, 3).OrderBy(a => MathF.Abs(Vector3.Normalize(a == 0 ? new Vector3(b.M11, b.M12, b.M13) : a == 1 ? new Vector3(b.M21, b.M22, b.M23) : new Vector3(b.M31, b.M32, b.M33)).Y)).First();
        Vector3 Axis(Matrix4x4 m) => axis == 0 ? new(m.M11, m.M12, m.M13) : axis == 1 ? new(m.M21, m.M22, m.M23) : new(m.M31, m.M32, m.M33);
        var ab = Axis(b); var ap = Axis(p);
        float turn = MathF.Atan2(ap.X, ap.Z) - MathF.Atan2(ab.X, ab.Z);
        if (MathF.Abs(MathF.Sin(turn)) > 0.26f || MathF.Cos(turn) < 0)
        {
            var pivot = new Vector3(p.M41, 0, p.M43);
            var undo = Matrix4x4.CreateTranslation(-pivot) * Matrix4x4.CreateRotationY(-turn) * Matrix4x4.CreateTranslation(pivot);
            for (int i = 0; i < count; i++) posed[i] *= undo;
        }
    }
    var result = new List<(string, Matrix4x4)>();
    for (int i = 0; i < flver.Nodes.Count; i++)
    {
        if (!Matrix4x4.Invert(bind[i], out var inv)) continue;
        result.Add((flver.Nodes[i].Name.Trim(), inv * posed[i]));
    }
    return result;
}

(string, float, List<(string, Matrix4x4)>) Ds2(string chr, bool still)
{
    // Bodies whose attack must keep head and tail level (see Stance). Only the Guardian Dragon so far: the other
    // tailed DS2 bosses (Ancient Dragon, Sinh, the Belfry Gargoyles...) already pose well and would pick other clips.
    string[] levelBodies = ["c2120"];
    bool level = levelBodies.Contains(chr);
    var bnd = BND4.Read(Find(chr + ".bnd"));
    var flver = FLVER2.Read(bnd.Files.First(f => f.Name.EndsWith(".flv", StringComparison.OrdinalIgnoreCase) || f.Name.EndsWith(".flver", StringComparison.OrdinalIgnoreCase)).Bytes);
    // Colour variants (c3052, the Blue Smelter) share their base chr's animations (c3050).
    string? AnibndOf(string c) => dirs.Select(d => Path.Combine(d, c + ".anibnd.dcx")).Concat(dirs.Select(d => Path.Combine(d, c + ".anibnd"))).FirstOrDefault(File.Exists);
    var anibndPath = AnibndOf(chr) ?? AnibndOf(chr[..^1] + "0") ?? SharedAnibnd(flver, chr) ?? throw new FileNotFoundException(chr + ".anibnd");
    var ani = BND4.Read(anibndPath);
    var nmbFile = ani.Files.First(f => f.Name.EndsWith(".nmb", StringComparison.OrdinalIgnoreCase));
    var nmb = NmbFile.Read(nmbFile.Bytes);
    var rig = NmbRig.Read(nmb.Bundles[nmb.IndexOf(1)].Data);
    var maps = nmb.Bundles.Where(x => x.Type == 2).Select(x => NmbChannelMap.Read(x.Data)).ToList();
    List<string> sourceNames = [];
    try { if (nmb.IndexOf(13) is int ni and >= 0) sourceNames = NmbFileNamesFull.Read(nmb.Bundles[ni].Data).Files; } catch (Exception) { }
    // Clip ids: the source animation's name (a3000...), else the binder name.
    int IdOf(BinderFile f)
    {
        string name = f.ID >= 0 && f.ID < sourceNames.Count ? sourceNames[f.ID] : f.Name;
        var m = System.Text.RegularExpressions.Regex.Match(Path.GetFileNameWithoutExtension(name.Replace('\\', '/').Split('/').Last()), @"a?(\d{3,6})");
        return m.Success ? int.Parse(m.Groups[1].Value) % 10000 : -1;
    }
    var nsas = ani.Files.Where(f => f.Name.EndsWith(".nsa", StringComparison.OrdinalIgnoreCase) && f.Bytes.Length > 0).ToList();
    if (Environment.GetEnvironmentVariable("BOSSPOSE_LIST") == "1")
        foreach (var f in nsas) Console.WriteLine($"  {f.ID}\t{f.Name}\t{(f.ID >= 0 && f.ID < sourceNames.Count ? sourceNames[f.ID] : "")}\t{IdOf(f)}");
    // An attack: id 3000-3999, else a clip named as one; never a death, damage or idle clip (a00_17_0010 DieNormalSlash
    // has the lowest id on many bosses and laid them out flat).
    string NameOf(BinderFile f) => f.ID >= 0 && f.ID < sourceNames.Count ? sourceNames[f.ID] : f.Name;
    bool Unwanted(BinderFile f) => new[] { "die", "dead", "death", "dmg", "damage", "idle", "wait", "guard", "parry", "down", "fall" }
        .Any(w => NameOf(f).Contains(w, StringComparison.OrdinalIgnoreCase));
    // Of several named attacks, the one that moves the body most: the boss's signature swing rather than the generic
    // a00_13 jump attack many DS2 bosses share (their poses would all look alike).
    BinderFile? MostMoving(List<BinderFile> clips)
    {
        BinderFile? top = null; double topScore = -1;
        foreach (var f in clips.Take(40))
        {
            NsaAnim a;
            try { a = NsaCodec.Decode(NsaFile.Parse(f.Bytes)); } catch (Exception) { continue; }
            double score = 0;
            for (int fr = 0; fr < a.Frames; fr += Math.Max(1, a.Frames / 12))
            {
                double sum = 0;
                for (int c = 0; c < a.ChannelCount; c++)
                {
                    var q0 = a.Rot[c][0]; var q = a.Rot[c][fr];
                    sum += 1 - Math.Abs(q0.W * q.W + q0.X * q.X + q0.Y * q.Y + q0.Z * q.Z);
                }
                score = Math.Max(score, sum);
            }
            if (NameOf(f).Contains("a00_13", StringComparison.OrdinalIgnoreCase)) score *= 0.5;
            if (score > topScore) { topScore = score; top = f; }
        }
        return top;
    }
    bool Attack(BinderFile f) => new[] { "attack", "atk" }.Any(w => NameOf(f).Contains(w, StringComparison.OrdinalIgnoreCase));
    // Whether the clip stands the body up somewhere in its middle: a crawler's (c1470, the Congregation's Undead
    // Supplicant) usual swings keep it on all fours, but one rears up, and that one reads on a stage. A clip that
    // holds a tailed body off the level for most of its middle (the Guardian Dragon hovering to breathe fire) is not
    // a grounded attack, even when a frame or two passes.
    bool HasUpright(BinderFile f)
    {
        NsaAnim a;
        try { a = NsaCodec.Decode(NsaFile.Parse(f.Bytes)); } catch (Exception) { return false; }
        var m = MorphemePose.From(rig, maps.FirstOrDefault(x => x.AnimToRig.Count == a.ChannelCount) ?? maps.First());
        bool any = false; int flat = 0, frames = 0;
        for (int fr = (int)(a.Frames * 0.2f); fr <= (int)(a.Frames * 0.75f); fr++, frames++)
        {
            var s = Stance(m, a, fr, flver, level);
            any |= s.Upright;
            if (s.Level) flat++;
        }
        return any && flat * 2 >= frames;
    }
    var attacks = nsas.Where(f => Attack(f) && !Unwanted(f)).ToList();
    // BOSSPOSE_CLIP=<part of a clip name> forces that clip (for looking at one with BOSSPOSE_DEBUG).
    // Bodies whose default pick reads badly name their clip here. The Hollow Priest's a65_23 cast held its right arm
    // straight up (171 degrees from hanging); a65_21 holds both hands out at chest height through its middle.
    var clipOf = new Dictionary<string, string> { ["c1060"] = "a65_21" };
    string? forced = Environment.GetEnvironmentVariable("BOSSPOSE_CLIP") ?? clipOf.GetValueOrDefault(chr);
    var resting = still ? nsas.Where(f => new[] { "idle", "wait" }.Any(w => NameOf(f).Contains(w, StringComparison.OrdinalIgnoreCase))).OrderBy(IdOf).FirstOrDefault() : null;
    var pick = resting ?? (forced == null ? null : nsas.FirstOrDefault(f => NameOf(f).Contains(forced, StringComparison.OrdinalIgnoreCase)))
               ?? nsas.Where(f => IdOf(f) is >= 3000 and < 4000 && !Unwanted(f)).OrderBy(IdOf).FirstOrDefault()
               ?? MostMoving(attacks.Where(HasUpright).ToList())
               ?? MostMoving(attacks)
               ?? nsas.Where(f => IdOf(f) > 0 && !Unwanted(f)).OrderBy(IdOf).FirstOrDefault()
               ?? nsas.Where(f => IdOf(f) > 0).OrderBy(IdOf).FirstOrDefault() ?? throw new InvalidDataException("no clip");
    var anim = NsaCodec.Decode(NsaFile.Parse(pick.Bytes));
    var map = maps.FirstOrDefault(m => m.AnimToRig.Count == anim.ChannelCount) ?? maps.First();
    var mp = MorphemePose.From(rig, map);

    // BOSSPOSE_DEBUG=1 prints each candidate frame's tilt, score and arms.
    bool debug = Environment.GetEnvironmentVariable("BOSSPOSE_DEBUG") == "1";
    if (debug) Console.WriteLine($"  clip {NameOf(pick)}, hips {(HipsOf(flver) is int hd and >= 0 ? flver.Nodes[hd].Name : "none")}");
    // How each arm hangs (debug): the upper arm's angle up from straight down, and the hand's height over the head's.
    string ArmsAt(int f)
    {
        var (p, _) = Fk(mp, anim, f);
        int head = mp.Index("Head");
        string Side(string s)
        {
            int u = mp.Index(s + "_UpperArm"), fa = mp.Index(s + "_Forearm"), h = mp.Index(s + "_Hand");
            if (u < 0 || fa < 0 || h < 0) return "";
            var d = Vector3.Normalize(Vec(p[fa]) - Vec(p[u]));
            float up = MathF.Acos(Math.Clamp(-d.Z, -1, 1)) * 180 / MathF.PI;
            return $" {s} arm {up:0} hand-head {(head >= 0 ? p[h].Z - p[head].Z : 0):0.##}";
        }
        return Side("L") + Side("R");
    }
    // Most changed middle frame among the upright ones, as for the Havok games (Morpheme space is Z up).
    int n = anim.Frames;
    int best = n / 2; double bestScore = -1;
    float leastTilt = float.MaxValue; int leastTilted = best;
    var candidates = new List<(int Frame, double Change)>();
    for (int f = (int)(n * 0.2f); f <= (int)(n * 0.75f); f++)
    {
        var (tilt, height, upright, _) = Stance(mp, anim, f, flver, level);
        // A crouch counts as lying down: rank it behind every frame that keeps the head up.
        float lean = height < 0.65f ? tilt + 90 : tilt;
        if (lean < leastTilt) { leastTilt = lean; leastTilted = f; }
        if (debug) Console.WriteLine($"  frame {f}: tilt {tilt:0.#} head {height:0.##}{ArmsAt(f)}");
        if (!upright) continue;
        double score = 0;
        for (int c = 0; c < anim.ChannelCount; c++)
        {
            var a = anim.Rot[c][0]; var q = anim.Rot[c][f];
            score += 1 - Math.Abs(a.W * q.W + a.X * q.X + a.Y * q.Y + a.Z * q.Z);
        }
        if (debug) Console.WriteLine($"  frame {f}: score {score:0.###}");
        candidates.Add((f, score));
        if (score > bestScore) { bestScore = score; best = f; }
    }
    if (bestScore < 0) best = leastTilted;
    if (resting != null) best = n / 2;
    var (bp, bq) = Fk(mp, null, 0);

    // Morpheme space (Z up) to FLVER space: the linear map that best takes the rig's bind joint positions onto the
    // FLVER's (least squares over the bones both have), so no axis convention has to be assumed.
    int count = flver.Nodes.Count;
    var bindLocal = flver.Nodes.Select(x => x.ComputeLocalTransform()).ToArray();
    Matrix4x4 W(int i) { var m = Matrix4x4.Identity; for (int j = i, d = 0; j >= 0 && d < 256; j = flver.Nodes[j].ParentIndex, d++) m *= bindLocal[j]; return m; }
    var bind = Enumerable.Range(0, count).Select(W).ToArray();
    var rigOf = Enumerable.Range(0, count).Select(i => mp.Index(flver.Nodes[i].Name.Trim())).ToArray();
    var c3 = FitLinear(Enumerable.Range(0, count).Where(i => rigOf[i] >= 0).Select(i => (Vec(bp[rigOf[i]]), bind[i].Translation)).ToList());
    Matrix4x4.Invert(c3, out var c3Inv);
    Matrix4x4[] PosedAt(int frame)
    {
        var (pp, pq) = Fk(mp, anim, frame);
        var delta = new Matrix4x4[count];
        for (int i = 0; i < count; i++)
        {
            int ri = rigOf[i];
            if (ri < 0 || flver.Nodes[i].ParentIndex < 0) { delta[i] = flver.Nodes[i].ParentIndex >= 0 ? delta[flver.Nodes[i].ParentIndex] : Matrix4x4.Identity; continue; }
            var wb = Rt(bp[ri], bq[ri]); var wp = Rt(pp[ri], pq[ri]);
            Matrix4x4.Invert(wb, out var wbInv);
            delta[i] = c3Inv * wbInv * wp * c3;
        }
        return Enumerable.Range(0, count).Select(i => bind[i] * delta[i]).ToArray();
    }
    // Of the most active frames, one that keeps the head in view (Readability); then the view_yaw that shows it best.
    var samples = Readability.Samples(flver);
    if (resting == null && candidates.Count > 0) best = Readability.Choose(candidates, f => Finish(flver, bind, PosedAt(f)), flver, samples);
    var posed = PosedAt(best);
    string clipName = pick.ID >= 0 && pick.ID < sourceNames.Count ? sourceNames[pick.ID] : pick.Name;
    if (debug)
    {
        int hd = Enumerable.Range(0, count).FirstOrDefault(i => flver.Nodes[i].Name.Trim() == "Head", -1);
        int tl = Enumerable.Range(0, count).LastOrDefault(i => flver.Nodes[i].Name.Trim().StartsWith("Tail"), -1);
        if (hd >= 0 && tl >= 0)
        {
            var d0 = bind[hd].Translation - bind[tl].Translation; var d1 = posed[hd].Translation - posed[tl].Translation;
            float Pitch(Vector3 v) => MathF.Atan2(v.Y, MathF.Sqrt(v.X * v.X + v.Z * v.Z)) * 180 / MathF.PI;
            Console.WriteLine($"  body pitch: bind {Pitch(d0):0}, posed {Pitch(d1):0}; head y {bind[hd].M42:0.#} -> {posed[hd].M42:0.#}");
        }
    }
    string shown = Path.GetFileName(clipName.Replace('\\', '/'));
    var result = Finish(flver, bind, posed);
    Readability.Note(shown, best, flver, samples, result);
    return (shown, best, result);
}

/// <summary>
/// Chrs with no animations of their own (DS2 NPC bodies such as c7050 Strowen and c3310 the Drakekeeper; DS3's c1442,
/// whose anibnd holds only a placeholder) move with another chr's, and nothing in the params names which. DS2: the
/// anibnd whose Morpheme rig shares the most bone names with the model; DS3: the chr with clips whose model shares the
/// most (Jaccard, at least 0.6, or 0.45 within the model's own family: c7050..c7059). A model and the skeleton built
/// for it match bone for bone.
/// </summary>
string? SharedAnibnd(FLVER2 flver, string chr)
{
    var names = flver.Nodes.Select(n => n.Name.Trim()).Where(n => n.Length > 0).ToHashSet();
    string? best = null; double bestScore = 0;
    foreach (var path in dirs.Where(Directory.Exists).SelectMany(d => Directory.GetFiles(d, "c*.anibnd*")))
    {
        string other = Path.GetFileName(path)[..5];
        if (other == chr) continue;
        try
        {
            HashSet<string> bones;
            var ani = BND4.Read(path);
            if (game == "ds2")
            {
                var nmbFile = ani.Files.FirstOrDefault(f => f.Name.EndsWith(".nmb", StringComparison.OrdinalIgnoreCase));
                if (nmbFile == null) continue;
                var nmb = NmbFile.Read(nmbFile.Bytes);
                bones = NmbRig.Read(nmb.Bundles[nmb.IndexOf(1)].Data).Names.ToHashSet();
            }
            else
            {
                if (!ani.Files.Any(f => Path.GetFileName(f.Name.Replace('\\', '/')).StartsWith("a000_", StringComparison.OrdinalIgnoreCase))) continue;
                if (dirs.Select(d => Path.Combine(d, other + ".chrbnd.dcx")).FirstOrDefault(File.Exists) is not { } chrbnd) continue;
                bones = FLVER2.Read(PartFlver(BND4.Read(chrbnd), other)).Nodes.Select(n => n.Name.Trim()).Where(n => n.Length > 0).ToHashSet();
            }
            double score = (double)names.Count(bones.Contains) / names.Union(bones).Count();
            if (Environment.GetEnvironmentVariable("BOSSPOSE_LIST") == "1" && score > 0.3) Console.WriteLine($"  rig {other}: {score:0.00}");
            double needed = other[..4] == chr[..4] ? 0.45 : 0.6;
            if (score >= needed && score > bestScore) { bestScore = score; best = path; }
        }
        catch (Exception) { }
    }
    if (best != null) Console.WriteLine($"  animations from {Path.GetFileName(best)} (bone match {bestScore:0.00})");
    return best;
}

/// <summary>
/// How the body stands at a frame (Morpheme rig, Z up): the pelvis's lean from its bind lean, the head's height as a
/// share of its bind height, and whether that is upright (lean at most 35 degrees, head at least 65% as high: a deep
/// crouch, c1060's casting bow, spreads the robe on the floor and reads as lying down). With <paramref name="keepLevel"/>
/// (see LevelBodies) a body must also keep its head-to-tail line within 15 degrees of its bind pitch: hovering to breathe
/// fire, the Guardian Dragon hangs from its wings, tail down, and stood 35 m tall on the stage.
/// </summary>
static (float Tilt, float Height, bool Upright, bool Level) Stance(MorphemePose mp, NsaAnim anim, int frame, FLVER2 flver, bool keepLevel = false)
{
    int hips = HipsOf(flver) is int h and >= 0 ? mp.Index(flver.Nodes[h].Name.Trim()) : -1;
    int RigBone(Func<string, bool> match) => Enumerable.Range(0, flver.Nodes.Count).Where(i => match(flver.Nodes[i].Name.Trim()))
        .Select(i => mp.Index(flver.Nodes[i].Name.Trim())).Where(r => r >= 0).LastOrDefault(-1);
    int head = RigBone(n => n.Equals("Head", StringComparison.OrdinalIgnoreCase));
    int tail = keepLevel ? RigBone(n => n.StartsWith("Tail", StringComparison.OrdinalIgnoreCase)) : -1;
    var (restPos, restRot) = Fk(mp, null, 0);
    var (pos, rot) = Fk(mp, anim, frame);
    float tilt = hips >= 0 ? Tilt(Rt(new V3(0, 0, 0), restRot[hips]), Rt(new V3(0, 0, 0), rot[hips]), vertical: 2) : 0;
    float height = head >= 0 && restPos[head].Z > 0.1 ? (float)(pos[head].Z / restPos[head].Z) : 1;
    float Pitch(V3[] p) { var d = Vec(p[head]) - Vec(p[tail]); return MathF.Atan2(d.Z, MathF.Sqrt(d.X * d.X + d.Y * d.Y)) * 180 / MathF.PI; }
    float pitch = head >= 0 && tail >= 0 ? MathF.Abs(Pitch(pos) - Pitch(restPos)) : 0;
    return (tilt, height, tilt <= 35 && height >= 0.65f && pitch <= 15, pitch <= 15);
}

static Vector3 Vec(V3 v) => new((float)v.X, (float)v.Y, (float)v.Z);

/// <summary>Row-vector rigid transform: rotate by q, then translate by p.</summary>
static Matrix4x4 Rt(V3 p, Q4 q) =>
    Matrix4x4.CreateFromQuaternion(Quaternion.Normalize(new Quaternion((float)q.X, (float)q.Y, (float)q.Z, (float)q.W))) * Matrix4x4.CreateTranslation(Vec(p));

/// <summary>Forward kinematics of the rig without root motion; a null clip gives the bind pose.</summary>
static (V3[] Pos, Q4[] Rot) Fk(MorphemePose mp, NsaAnim? anim, int frame)
{
    if (anim != null) return mp.World(anim, frame, trajectory: false);
    var empty = new NsaAnim { ChannelCount = 0 };
    return mp.World(empty, 0, trajectory: false);
}

/// <summary>Least-squares affine map (row vectors) taking points a onto points b; its 3x3 part is made a pure rotation
/// (plus uniform scale and possible mirror) so bone rotations stay rigid.</summary>
static Matrix4x4 FitLinear(List<(Vector3 A, Vector3 B)> pairs)
{
    if (pairs.Count < 4) throw new InvalidDataException("too few shared bones to fit Morpheme -> FLVER space");
    // Normal equations for the 4x3 map [x y z 1] * M = b, solved per output column.
    var ata = new double[4, 4]; var atb = new double[4, 3];
    foreach (var (a, b) in pairs)
    {
        double[] r = [a.X, a.Y, a.Z, 1]; double[] t = [b.X, b.Y, b.Z];
        for (int i = 0; i < 4; i++) { for (int j = 0; j < 4; j++) ata[i, j] += r[i] * r[j]; for (int k = 0; k < 3; k++) atb[i, k] += r[i] * t[k]; }
    }
    var m = Solve(ata, atb);
    // Snap the 3x3 to the nearest signed axis permutation (the two spaces differ by a swap of axes and signs) times scale.
    var rot = new float[3, 3];
    var used = new bool[3];
    for (int row = 0; row < 3; row++)
    {
        int bestCol = -1; double bestVal = 0;
        for (int col = 0; col < 3; col++) if (!used[col] && Math.Abs(m[row, col]) > Math.Abs(bestVal)) { bestVal = m[row, col]; bestCol = col; }
        used[bestCol] = true; rot[row, bestCol] = Math.Sign(bestVal);
    }
    return new Matrix4x4(
        rot[0, 0], rot[0, 1], rot[0, 2], 0,
        rot[1, 0], rot[1, 1], rot[1, 2], 0,
        rot[2, 0], rot[2, 1], rot[2, 2], 0,
        (float)m[3, 0], (float)m[3, 1], (float)m[3, 2], 1);
}

static double[,] Solve(double[,] a, double[,] b)
{
    int n = 4, k = b.GetLength(1);
    var m = (double[,])a.Clone(); var x = (double[,])b.Clone();
    for (int c = 0; c < n; c++)
    {
        int piv = Enumerable.Range(c, n - c).OrderByDescending(r => Math.Abs(m[r, c])).First();
        for (int j = 0; j < n; j++) (m[c, j], m[piv, j]) = (m[piv, j], m[c, j]);
        for (int j = 0; j < k; j++) (x[c, j], x[piv, j]) = (x[piv, j], x[c, j]);
        double d = m[c, c]; if (Math.Abs(d) < 1e-12) continue;
        for (int r = 0; r < n; r++)
        {
            if (r == c) continue;
            double f = m[r, c] / d;
            for (int j = 0; j < n; j++) m[r, j] -= f * m[c, j];
            for (int j = 0; j < k; j++) x[r, j] -= f * x[c, j];
        }
    }
    for (int c = 0; c < n; c++) for (int j = 0; j < k; j++) x[c, j] /= m[c, c];
    return x;
}

/// <summary>The pelvis, or else the bone carrying the most of the body.</summary>
static int HipsOf(FLVER2 flver)
{
    int count = flver.Nodes.Count;
    int hips = Enumerable.Range(0, count).FirstOrDefault(i => flver.Nodes[i].Name.Contains("Pelvis", StringComparison.OrdinalIgnoreCase), -1);
    if (hips >= 0) return hips;
    var below = new int[count];
    for (int i = 0; i < count; i++)
        for (int j = flver.Nodes[i].ParentIndex, d = 0; j >= 0 && j < count && d < 256; j = flver.Nodes[j].ParentIndex, d++) below[j]++;
    return Enumerable.Range(0, count).Where(i => flver.Nodes[i].ParentIndex >= 0).OrderByDescending(i => below[i]).FirstOrDefault(-1);
}

/// <summary>Degrees the bone's most vertical axis (at bind) leans away from where it points at bind.</summary>
static float Tilt(Matrix4x4 bind, Matrix4x4 posed, int vertical = 1)
{
    Vector3 Row(Matrix4x4 m, int a) => a == 0 ? new(m.M11, m.M12, m.M13) : a == 1 ? new(m.M21, m.M22, m.M23) : new(m.M31, m.M32, m.M33);
    float V(Vector3 v) => vertical == 1 ? v.Y : v.Z;
    int up = Enumerable.Range(0, 3).OrderByDescending(a => MathF.Abs(V(Vector3.Normalize(Row(bind, a))))).First();
    var b = Vector3.Normalize(Row(bind, up)); var p = Vector3.Normalize(Row(posed, up));
    // Compare only how far each leans from the vertical, so a turn about the vertical is not counted.
    return MathF.Abs(MathF.Acos(Math.Clamp(MathF.Abs(V(b)), 0, 1)) - MathF.Acos(Math.Clamp(MathF.Abs(V(p)), 0, 1))) * 180 / MathF.PI;
}

/// <summary>A clip picked by hand (a part of its file name), optionally its frame, and whether only its rotations apply.</summary>
record ClipChoice(string Clip, float? Frame, bool RotationsOnly);

using System.Globalization;
using System.Numerics;
using GearPort.Movesets;
using Lordran.Tools.Formats.Havok;
using Lordran.Tools.Formats.Morpheme;
using SoulsFormats;
using Lordran.Tools.Build.Chr
;

// BossPoses <models.tsv> <out dir> <game: dsr|ds3> <chr dir>[;<chr dir>...] [boss ids...]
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
var chrs = File.ReadAllLines(tsv).Skip(1).Select(l => l.Split('\t'))
    .Where(f => f.Length > 2 && f[0] == game && (only.Count == 0 || only.Contains(f[1])))
    .SelectMany(f => f[2].Split(' ', StringSplitOptions.RemoveEmptyEntries)).Where(c => c.StartsWith('c')).Distinct().ToList();
int ok = 0;
foreach (var chr in chrs)
{
    try
    {
        var (clipName, frame, pose) = game == "dsr" ? Dsr(chr) : Ds3(chr);
        string path = Path.Combine(outDir, $"{game}-{chr}.tsv");
        using var w = new StreamWriter(path);
        w.WriteLine($"# {game.ToUpperInvariant()} {chr} {clipName} frame {frame:0.#}: per bone, the matrix taking a bind-pose point to its posed place");
        w.WriteLine("# (FromSoftware space, row vectors: posed = bind * M). Columns: bone, m11 m12 m13 m21 m22 m23 m31 m32 m33 m41 m42 m43.");
        foreach (var (bone, m) in pose)
            w.WriteLine(bone + "\t" + string.Join(" ", new[] { m.M11, m.M12, m.M13, m.M21, m.M22, m.M23, m.M31, m.M32, m.M33, m.M41, m.M42, m.M43 }
                .Select(v => v.ToString("0.#####", CultureInfo.InvariantCulture))));
        Console.WriteLine($"{chr}: {clipName} frame {frame:0.#}, {pose.Count} bones");
        ok++;
    }
    catch (Exception ex) { Console.WriteLine($"{chr}: FAILED {ex.GetType().Name}: {ex.Message}"); }
}
Console.WriteLine($"{ok}/{chrs.Count} posed");
return 0;

string Find(string file) => dirs.Select(d => Path.Combine(d, file)).FirstOrDefault(File.Exists)
                           ?? throw new FileNotFoundException(file);

(string, float, List<(string, Matrix4x4)>) Dsr(string chr)
{
    var ani = BND3.Read(Find(chr + ".anibnd.dcx"));
    var skel = Ds1AnimBridge.ReadSkeleton(new HkTagfile(FileNamed(ani, "skeleton.hkx")!));
    var (name, bytes) = PickClip(ani, n => n.StartsWith("a00_") && int.TryParse(n[4..8], out int id) ? id : -1);
    var anim = new HkSplineAnim(new HkTagfile(bytes));
    var flver = FLVER2.Read(PartFlver(BND3.Read(Find(chr + ".chrbnd.dcx")), chr));
    return Pose(name, anim, skel, flver);
}

(string, float, List<(string, Matrix4x4)>) Ds3(string chr)
{
    var ani = BND4.Read(Find(chr + ".anibnd.dcx"));
    var chrbnd = BND4.Read(Find(chr + ".chrbnd.dcx"));
    // DS3's Skeleton.HKX has no type section; the chr's ragdoll .HKX donates hkaSkeleton's layout (as GearPort does).
    var skelPf = new HkPackfile(FileNamed(ani, "skeleton.hkx")!);
    var donor = chrbnd.Files.FirstOrDefault(f => f.Name.EndsWith(chr + ".hkx", StringComparison.OrdinalIgnoreCase));
    if (donor != null) skelPf.AdoptTypes(new HkPackfile(donor.Bytes));
    var readSkeleton = typeof(Ds3AnimSource).GetMethod("ReadSkeleton", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
    var skel = (Ds1AnimBridge.Ds1Skeleton)readSkeleton.Invoke(null, [skelPf])!;
    var (name, bytes) = PickClip(ani, n => n.StartsWith("a000_") && int.TryParse(n[5..11], out int id) ? id : -1);
    var anim = Ds3AnimSource.ReadClip(bytes).Anim;
    var flver = FLVER2.Read(PartFlver(chrbnd, chr));
    return Pose(name, anim, skel, flver);
}

static byte[]? FileNamed(IBinder bnd, string name) =>
    bnd.Files.FirstOrDefault(f => Path.GetFileName(f.Name.Replace('\\', '/')).Equals(name, StringComparison.OrdinalIgnoreCase))?.Bytes;

static byte[] PartFlver(IBinder bnd, string chr) =>
    (bnd.Files.FirstOrDefault(f => Path.GetFileName(f.Name.Replace('\\', '/')).Equals(chr + ".flver", StringComparison.OrdinalIgnoreCase))
     ?? bnd.Files.First(f => f.Name.EndsWith(".flver", StringComparison.OrdinalIgnoreCase))).Bytes;

/// <summary>The first attack clip: 3000 if present, else the lowest id in 3000..3999, else the lowest id over 0.</summary>
static (string, byte[]) PickClip(IBinder ani, Func<string, int> idOf)
{
    var clips = ani.Files.Select(f => (Name: Path.GetFileName(f.Name.Replace('\\', '/')).ToLowerInvariant(), f.Bytes))
        .Select(c => (c.Name, c.Bytes, Id: idOf(c.Name))).Where(c => c.Id >= 0 && c.Bytes.Length > 0).ToList();
    var pick = clips.Where(c => c.Id >= 3000 && c.Id < 4000).OrderBy(c => c.Id).FirstOrDefault();
    if (pick.Name == null) pick = clips.Where(c => c.Id > 0).OrderBy(c => c.Id).FirstOrDefault();
    if (pick.Name == null) throw new InvalidDataException("no clip");
    return (pick.Name, pick.Bytes);
}

/// <summary>Samples the clip's most striking middle frame and turns it into bind -> posed matrices per FLVER node.</summary>
static (string, float, List<(string, Matrix4x4)>) Pose(string clip, HkSplineAnim anim, Ds1AnimBridge.Ds1Skeleton skel, FLVER2 flver)
{
    // Havok bone -> track.
    var trackOf = new Dictionary<string, int>();
    for (int t = 0; t < anim.TrackCount && t < anim.TrackToBone.Length; t++)
    {
        int b = anim.TrackToBone[t];
        if (b >= 0 && b < skel.Names.Count) trackOf.TryAdd(skel.Names[b], t);
    }
    // Which frame: the one furthest (summed rotation change) from frame 0, in the middle of the clip.
    int n = anim.NumFrames;
    float best = n / 2, bestScore = -1;
    for (int f = (int)(n * 0.2f); f <= (int)(n * 0.75f); f++)
    {
        float score = 0;
        foreach (var t in trackOf.Values)
        {
            var a = anim.Sample(t, 0).R;
            var q = anim.Sample(t, f).R;
            score += 1 - MathF.Abs(Quaternion.Dot(Quaternion.Normalize(a), Quaternion.Normalize(q)));
        }
        if (score > bestScore) { bestScore = score; best = f; }
    }

    int count = flver.Nodes.Count;
    var bindLocal = new Matrix4x4[count];
    var posedLocal = new Matrix4x4[count];
    for (int i = 0; i < count; i++)
    {
        var node = flver.Nodes[i];
        var local = node.ComputeLocalTransform();
        var pl = local;
        if (trackOf.TryGetValue(node.Name.Trim(), out int t))
        {
            var (T, R, S) = anim.Sample(t, best);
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
    Matrix4x4 World(Matrix4x4[] locals, int i)
    {
        var m = Matrix4x4.Identity;
        for (int j = i, d = 0; j >= 0 && j < count && d < 256; j = flver.Nodes[j].ParentIndex, d++) m *= locals[j];
        return m;
    }
    var bind = Enumerable.Range(0, count).Select(i => World(bindLocal, i)).ToArray();
    var posed = Enumerable.Range(0, count).Select(i => World(posedLocal, i)).ToArray();
    var result = new List<(string, Matrix4x4)>();
    for (int i = 0; i < flver.Nodes.Count; i++)
    {
        if (!Matrix4x4.Invert(bind[i], out var inv)) continue;
        result.Add((flver.Nodes[i].Name.Trim(), inv * posed[i]));
    }
    return (clip, best, result);
}

using System.Numerics;
using System.Text.Json;
using HKX2;
using SoulsFormats;

namespace BonfireHavok;

/// <summary>
/// ds2-chr-havok CHRBND MODELDIR TEMPLATE_ANIBND OUTDIR: a DS2 character's skeleton and animations as DS3 Havok files.
/// Inputs: the DS2 model binder (bones = the FLVER's nodes), MODELDIR\skeleton.json (the Morpheme rig) and
/// MODELDIR\anims\*.lanm (bc ds2-chr-export). Rules:
/// - the DS3 skeleton = the FLVER's bones (names, parents, local bind pose from the node transforms), so the model and
///   the animations share one bone list;
/// - Morpheme rig space -> model space by one basis change B for every bone (T' = B T, R' = B R B^-1); B is picked
///   from the candidates (rotations of +-90 deg about X) by the smallest bind-pose difference against the FLVER
///   (reported, must be ~0);
/// - each clip -> hkaInterleavedUncompressedAnimation (one track per skeleton bone; bones the rig doesn't drive keep
///   their bind pose) + hkaAnimationBinding + a container written into a DS3 animation file's object graph
///   (TEMPLATE_ANIBND's first a*.hkx: root container names as vanilla); no root motion yet;
/// - names: DS2 aAA_BB_CCCC -> DS3 aAAA_{BB*10000+CCCC:000000} (idle a00_00_0000 -> a000_000000).
/// HKX2 stores hkQsTransform as a Matrix4x4: row 1 translation, row 2 rotation quaternion (x y z w), row 3 scale.
/// </summary>
public static class Ds2ChrHavok
{
    sealed class Rig { public List<string> Names { get; set; } = new(); public List<int> Parents { get; set; } = new(); public List<double[]> BindPos { get; set; } = new(); public List<double[]> BindRot { get; set; } = new(); public List<int>? AnimToRig { get; set; } }

    static Matrix4x4 Qs(Vector3 t, Quaternion r, Vector3 s) => new(t.X, t.Y, t.Z, 0, r.X, r.Y, r.Z, r.W, s.X, s.Y, s.Z, 0, 0, 0, 0, 1);

    public static int Run(string[] args)
    {
        string chrbnd = args[1], modelDir = args[2], template = args[3], outDir = args[4];
        Directory.CreateDirectory(outDir);
        var bnd = BND4.Read(chrbnd);
        var fl = FLVER2.Read(bnd.Files.First(f => f.Name.EndsWith(".flv", StringComparison.OrdinalIgnoreCase)).Bytes);
        var rig = JsonSerializer.Deserialize<Rig>(File.ReadAllText(Path.Combine(modelDir, "skeleton.json")), new JsonSerializerOptions { PropertyNameCaseInsensitive = true, PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower })!;

        // FLVER bind pose (local)
        int n = fl.Nodes.Count;
        var bindT = new Vector3[n]; var bindR = new Quaternion[n]; var bindS = new Vector3[n];
        for (int i = 0; i < n; i++)
        {
            Matrix4x4.Decompose(fl.Nodes[i].ComputeLocalTransform(), out bindS[i], out bindR[i], out bindT[i]);
        }
        var rigIndex = rig.Names.Select((nm, i) => (nm, i)).GroupBy(x => x.nm).ToDictionary(g => g.Key, g => g.First().i);

        // basis change: pick the candidate that maps the rig's bind pose onto the FLVER's
        var candidates = new[] { Quaternion.Identity, Quaternion.CreateFromAxisAngle(Vector3.UnitX, -MathF.PI / 2), Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI / 2) };
        Quaternion best = Quaternion.Identity; double bestErr = double.MaxValue;
        foreach (var b in candidates)
        {
            double err = 0; int cnt = 0;
            for (int i = 0; i < n; i++)
            {
                if (!rigIndex.TryGetValue(fl.Nodes[i].Name, out int r) || r <= 2) continue;    // skip world/character/master
                var (t, q) = Convert(rig.BindPos[r], rig.BindRot[r], b);
                err += (t - bindT[i]).Length() + Math.Min((q - bindR[i]).Length(), (q + bindR[i]).Length());
                cnt++;
            }
            err /= Math.Max(cnt, 1);
            Console.WriteLine($"  basis {b}: mean bind difference {err:0.00000} over {cnt} bones");
            if (err < bestErr) { bestErr = err; best = b; }
        }

        // skeleton.hkx from the template's skeleton graph
        var tmpl = BND4.Read(template);
        byte[] skelBytes = tmpl.Files.First(f => Path.GetFileName(f.Name).Equals("skeleton.hkx", StringComparison.OrdinalIgnoreCase)).Bytes.ToArray();
        var skelRoot = (hkRootLevelContainer)Program.Read(skelBytes);
        var skelCont = skelRoot.m_namedVariants.Select(v => v.m_variant).OfType<hkaAnimationContainer>().First();
        var sk = skelCont.m_skeletons[0];
        var boneTmpl = sk.m_bones[0];
        sk.m_name = "Master";
        sk.m_bones = fl.Nodes.Select(nd => new hkaBone { m_name = nd.Name, m_lockTranslation = boneTmpl.m_lockTranslation }).ToList();
        sk.m_parentIndices = fl.Nodes.Select(nd => (short)nd.ParentIndex).ToList();
        sk.m_referencePose = Enumerable.Range(0, n).Select(i => Qs(bindT[i], bindR[i], bindS[i])).ToList();
        sk.m_referenceFloats = new(); sk.m_floatSlots = new(); sk.m_localFrames = new(); sk.m_partitions = new();
        File.WriteAllBytes(Path.Combine(outDir, "skeleton.hkx"), Program.Write(skelRoot));

        // animations
        byte[] animTmpl = tmpl.Files.First(f => Path.GetFileName(f.Name).StartsWith("a", StringComparison.OrdinalIgnoreCase) && f.Name.EndsWith(".hkx", StringComparison.OrdinalIgnoreCase) && !f.Name.Contains("skeleton")).Bytes.ToArray();
        int written = 0;
        foreach (string path in Directory.GetFiles(Path.Combine(modelDir, "anims"), "*.lanm").Order())
        {
            string ds2 = Path.GetFileNameWithoutExtension(path);                    // a00_00_0000_Idle_...
            var parts = ds2.Split('_');
            if (parts.Length < 3 || !int.TryParse(parts[0][1..], out int aa) || !int.TryParse(parts[1], out int bb) || !int.TryParse(parts[2], out int cc)) continue;
            string ds3 = $"a{aa:000}_{bb * 10000 + cc:000000}";
            using var rd = new BinaryReader(File.OpenRead(path));
            rd.ReadChars(4); rd.ReadInt32(); float fps = rd.ReadSingle(); int frames = rd.ReadInt32(), channels = rd.ReadInt32();
            rd.BaseStream.Position += frames * 7 * 4;                                 // root trajectory (unused for now)
            var pose = new (Vector3 T, Quaternion R)[frames, channels];
            for (int f = 0; f < frames; f++)
                for (int c = 0; c < channels; c++)
                    pose[f, c] = (new Vector3(rd.ReadSingle(), rd.ReadSingle(), rd.ReadSingle()), new Quaternion(rd.ReadSingle(), rd.ReadSingle(), rd.ReadSingle(), rd.ReadSingle()));
            // channel -> FLVER bone
            var chanOfBone = new int[n];
            for (int i = 0; i < n; i++)
            {
                chanOfBone[i] = -1;
                if (!rigIndex.TryGetValue(fl.Nodes[i].Name, out int r)) continue;
                int c = rig.AnimToRig != null ? rig.AnimToRig.IndexOf(r) : r - 1;
                if (c >= 0 && c < channels) chanOfBone[i] = c;
            }
            var anim = new hkaInterleavedUncompressedAnimation
            {
                m_type = AnimationType.HK_INTERLEAVED_ANIMATION, m_duration = (frames - 1) / fps, m_numberOfTransformTracks = n, m_numberOfFloatTracks = 0,
                m_extractedMotion = null, m_annotationTracks = fl.Nodes.Select(nd => new hkaAnnotationTrack { m_trackName = nd.Name, m_annotations = new() }).ToList(),
                m_transforms = new(frames * n), m_floats = new(),
            };
            for (int f = 0; f < frames; f++)
                for (int i = 0; i < n; i++)
                {
                    int c = chanOfBone[i];
                    if (c < 0 || i == 0 && fl.Nodes[0].ParentIndex < 0 && !rigIndex.ContainsKey(fl.Nodes[0].Name)) { anim.m_transforms.Add(Qs(bindT[i], bindR[i], bindS[i])); continue; }
                    var (t, q) = Convert(new double[] { pose[f, c].T.X, pose[f, c].T.Y, pose[f, c].T.Z }, new double[] { pose[f, c].R.X, pose[f, c].R.Y, pose[f, c].R.Z, pose[f, c].R.W }, best);
                    anim.m_transforms.Add(Qs(t, q, bindS[i]));
                }
            var aRoot = (hkRootLevelContainer)Program.Read(animTmpl);
            var aCont = aRoot.m_namedVariants.Select(v => v.m_variant).OfType<hkaAnimationContainer>().First();
            var binding = aCont.m_bindings[0];
            binding.m_animation = anim; binding.m_originalSkeletonName = "Master";
            binding.m_transformTrackToBoneIndices = Enumerable.Range(0, n).Select(i => (short)i).ToList();
            binding.m_floatTrackToFloatSlotIndices = new(); binding.m_partitionIndices = new();
            aCont.m_animations = new() { anim }; aCont.m_bindings = new() { binding }; aCont.m_skeletons = new(); aCont.m_attachments = new(); aCont.m_skins = new();
            File.WriteAllBytes(Path.Combine(outDir, ds3 + ".hkx"), Program.Write(aRoot));
            written++;
        }
        Console.WriteLine($"{Path.GetFileName(chrbnd)}: skeleton {n} bones (rig basis {best}, bind difference {bestErr:0.00000}), {written} animations -> {outDir}");
        return bestErr < 0.06 ? 0 : 2;   // Licia 0.046: a few cloth/helper bones differ; the body matches
    }

    /// <summary>Rig-space local transform -> model space. Identity basis (b = identity) = the measured DS2 rule: the
    /// Morpheme rig is right-handed Z-up, the FLVER left-handed Y-up, i.e. a mirror swapping Y and Z: T' = (x, z, y),
    /// q' = (-x, -z, -y, w) (verified on c7005: Neck rig (0,0,0.06,0.998) -> FLVER Y -0.12 rad; Root -> Y +90 deg).
    /// Other candidates b rotate afterwards (kept for the bind-pose check).</summary>
    static (Vector3, Quaternion) Convert(double[] p, double[] r, Quaternion b)
    {
        var t = new Vector3((float)p[0], (float)p[2], (float)p[1]);
        var q = new Quaternion(-(float)r[0], -(float)r[2], -(float)r[1], (float)r[3]);
        t = Vector3.Transform(t, b);
        return (t, Quaternion.Normalize(b * q * Quaternion.Inverse(b)));
    }
}

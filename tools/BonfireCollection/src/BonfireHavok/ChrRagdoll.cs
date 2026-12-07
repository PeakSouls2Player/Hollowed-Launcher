using System.Collections;
using HKX2;
using SoulsFormats;

namespace BonfireHavok;

/// <summary>
/// chr-ragdoll cNNNN --skeleton FILE [--donor c1100] [--probe] [--lenient]
/// The character physics a DS3 chrbnd carries (binder file 300, cNNNN.HKX: the ragdoll, whose rigid bodies are also the
/// character's hit volumes; 500 cNNNN.hkxpwv) for a converted character, from a DS3 donor: the donor's ragdoll is kept
/// (its body shapes and joint limits) and every skeleton mapper's animation-skeleton side is pointed at the new
/// character's animation skeleton, bone indices remapped by name (as chr-behbnd does for the behaviour). Without this
/// file DS3 has nothing to hit: player attacks passed through every converted NPC and enemy (Michael, 2026-10-27).
/// Writes data\ds3-build\chr\cNNNN\{cNNNN.HKX, cNNNN.hkxpwv} for chr-model/package to bind in.
/// --probe lists the donor file's Havok classes and mappers.
/// </summary>
public static class ChrRagdoll
{
    public static int Run(string[] args)
    {
        string chr = args[1], donor = "c1100", skeletonPath = "";
        bool probe = args.Contains("--probe"), lenient = args.Contains("--lenient");
        for (int i = 2; i < args.Length; i++) { if (args[i] == "--skeleton") skeletonPath = args[++i]; else if (args[i] == "--donor") donor = args[++i]; }
        string data = @"C:\Modding\BonfireCollection\data\ds3\chr";
        var donorBnd = BND4.Read(Path.Combine(data, $"{donor}.chrbnd.dcx"));
        var hkxFile = donorBnd.Files.First(f => f.ID == 300);
        var root = Program.Read(hkxFile.Bytes.ToArray());
        var objects = Objects(root).ToList();
        if (probe)
        {
            foreach (var g in objects.GroupBy(o => o.GetType().Name)) Console.WriteLine($"{g.Key} x{g.Count()}");
            foreach (var m in objects.OfType<hkaSkeletonMapper>())
                Console.WriteLine($"mapper: A {m.m_mapping.m_skeletonA?.m_name} ({m.m_mapping.m_skeletonA?.m_bones.Count} bones) -> B {m.m_mapping.m_skeletonB?.m_name} ({m.m_mapping.m_skeletonB?.m_bones.Count} bones), {m.m_mapping.m_simpleMappings.Count} simple, {m.m_mapping.m_chainMappings.Count} chains, {m.m_mapping.m_unmappedBones.Count} unmapped");
            foreach (var s in objects.OfType<hkaSkeleton>()) Console.WriteLine($"skeleton {s.m_name}: {s.m_bones.Count} bones");
            return 0;
        }

        var target = Skeletons.Load(skeletonPath);
        var donorAnim = Skeletons.Load(Path.Combine(data, $"{donor}.anibnd.dcx"));
        var index = target.m_bones.Select((b, i) => (Key: Norm(b.m_name), i)).GroupBy(x => x.Key).ToDictionary(g => g.Key, g => g.First().i);
        var problems = new List<string>();
        int remapped = 0;
        short Remap(int bone, hkaSkeleton from)
        {
            if (bone < 0 || bone >= from.m_bones.Count) return (short)bone;
            string name = from.m_bones[bone].m_name;
            if (index.TryGetValue(Norm(name), out int i) || (Nearest.TryGetValue(name, out var near) && index.TryGetValue(Norm(near), out i))) { remapped++; return (short)i; }
            if (lenient) return 0;
            problems.Add($"bone '{name}' has no counterpart");
            return 0;
        }
        // the animation-skeleton side of each mapper: the skeleton with the donor's animation bone names
        bool IsAnim(hkaSkeleton? s) => s != null && s.m_bones.Count == donorAnim.m_bones.Count && s.m_bones.Select(b => b.m_name).SequenceEqual(donorAnim.m_bones.Select(b => b.m_name));
        int mappers = 0;
        foreach (var m in objects.OfType<hkaSkeletonMapper>())
        {
            var mp = m.m_mapping;
            bool aIsAnim = IsAnim(mp.m_skeletonA), bIsAnim = IsAnim(mp.m_skeletonB);
            if (!aIsAnim && !bIsAnim) continue;
            var animSide = aIsAnim ? mp.m_skeletonA! : mp.m_skeletonB!;
            foreach (var sm in mp.m_simpleMappings)
                if (aIsAnim) sm.m_boneA = Remap(sm.m_boneA, animSide); else sm.m_boneB = Remap(sm.m_boneB, animSide);
            foreach (var cm in mp.m_chainMappings)
                if (aIsAnim) { cm.m_startBoneA = Remap(cm.m_startBoneA, animSide); cm.m_endBoneA = Remap(cm.m_endBoneA, animSide); }
                else { cm.m_startBoneB = Remap(cm.m_startBoneB, animSide); cm.m_endBoneB = Remap(cm.m_endBoneB, animSide); }
            if (aIsAnim) mp.m_unmappedBones.Clear();
            else
            {
                // ragdoll -> animation: the animation bones no ragdoll body drives, in the new skeleton's numbering
                var mapped = mp.m_simpleMappings.Select(s => (int)s.m_boneB).ToHashSet();
                mp.m_unmappedBones = Enumerable.Range(0, target.m_bones.Count).Where(i => !mapped.Contains(i)).Select(i => (short)i).ToList();
            }
            if (aIsAnim) mp.m_skeletonA = target; else mp.m_skeletonB = target;
            mappers++;
        }
        ReplaceStrings(root, donor, chr, new HashSet<object>(ReferenceEqualityComparer.Instance));
        byte[] bytes = Program.Write(root);
        var again = Program.Write(Program.Read(bytes));
        if (!again.AsSpan().SequenceEqual(bytes)) problems.Add("not stable on re-read");
        string outDir = Path.Combine(@"C:\Modding\BonfireCollection\data\ds3-build\chr", chr);
        Directory.CreateDirectory(outDir);
        File.WriteAllBytes(Path.Combine(outDir, $"{chr}.HKX"), bytes);
        var pwv = donorBnd.Files.FirstOrDefault(f => f.ID == 500);
        if (pwv != null) File.WriteAllBytes(Path.Combine(outDir, $"{chr}.hkxpwv"), pwv.Bytes.ToArray());
        // into the character's chrbnd (chr-model writes it with the FLVER only), as vanilla: 300 HKX, 500 hkxpwv
        string chrbnd = Path.Combine(outDir, $"{chr}.chrbnd.dcx");
        if (File.Exists(chrbnd))
        {
            var bnd = BND4.Read(chrbnd);
            string dir = Path.GetDirectoryName(bnd.Files.First(f => f.ID == 200).Name)!;
            bnd.Files.RemoveAll(f => f.ID is 300 or 500);
            bnd.Files.Add(new BinderFile(Binder.FileFlags.Flag1, 300, $@"{dir}\{chr}.HKX", bytes));
            if (pwv != null) bnd.Files.Add(new BinderFile(Binder.FileFlags.Flag1, 500, $@"{dir}\{chr}.hkxpwv", pwv.Bytes.ToArray()));
            bnd.Files.Sort((a, b) => a.ID.CompareTo(b.ID));
            bnd.Write(chrbnd, DCX.Type.DCX_DFLT_10000_44_9);
        }
        else problems.Add($"{chrbnd} not built yet (chr-model first)");
        Console.WriteLine($"{chr} ragdoll from {donor}: {mappers} mappers re-pointed at the {target.m_bones.Count}-bone skeleton, {remapped} bone indices remapped -> {outDir}");
        foreach (var p in problems.Distinct().Take(10)) Console.WriteLine("  " + p);
        return problems.Count > 0 ? 2 : 0;
    }

    static readonly Dictionary<string, string> Nearest = new()
    {
        ["RootPos"] = "Pelvis", ["RootRotY"] = "Pelvis", ["RootRotXZ"] = "Pelvis", ["Spine2"] = "Spine1",
        ["L_Shoulder"] = "L_Clavicle", ["R_Shoulder"] = "R_Clavicle", ["L_Elbow"] = "L_Forearm", ["R_Elbow"] = "R_Forearm",
        ["L_Knee"] = "L_Calf", ["R_Knee"] = "R_Calf", ["Joe"] = "Head",
    };

    static string Norm(string bone) => bone.Replace(' ', '_').Replace("CalfTwist", "_CalfTwist").Replace("__", "_").ToLowerInvariant();

    static IEnumerable<object> Objects(object root)
    {
        var seen = new HashSet<object>(ReferenceEqualityComparer.Instance);
        var stack = new Stack<object>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var o = stack.Pop();
            if (!seen.Add(o)) continue;
            yield return o;
            foreach (var fi in o.GetType().GetFields())
            {
                var v = fi.GetValue(o);
                if (v is IHavokObject) stack.Push(v);
                else if (v is IList l && v is not string) foreach (var x in l) if (x is IHavokObject) stack.Push(x);
            }
        }
    }

    static void ReplaceStrings(object o, string from, string to, HashSet<object> seen)
    {
        if (!seen.Add(o)) return;
        foreach (var fi in o.GetType().GetFields())
        {
            var v = fi.GetValue(o);
            switch (v)
            {
                case string s when s.Contains(from): fi.SetValue(o, s.Replace(from, to)); break;
                case IHavokObject h: ReplaceStrings(h, from, to, seen); break;
                case IList l: foreach (var x in l) if (x is IHavokObject hx) ReplaceStrings(hx, from, to, seen); break;
            }
        }
    }
}

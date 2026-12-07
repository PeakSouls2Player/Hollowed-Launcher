using System.Collections;
using HKX2;
using SoulsFormats;

namespace BonfireHavok;

/// <summary>
/// chr-behbnd cNNNN --skeleton FILE [--donor c1100] [--out FILE]
/// Phase 0.5: the DS3 behbnd of a DS1 character. DS3's enemy behavior is the shared graphs c9996/c9997 (byte-identical
/// in all 103 DS3 enemies, skeleton-agnostic: they pick clips by slot and name) plus three per-character files (project,
/// character, own behavior), taken from a DS3 donor enemy and rewritten:
/// - every string naming the donor (c1100) names the new character (rig, ragdoll, behavior and script file names);
/// - every bone index (look-at twist bones, ragdoll key-frame bones, bone index arrays) is remapped by bone name to the
///   DS1 skeleton (DS1 "L Thigh" = DS3 "L_Thigh"; DS3-only helper bones map to their nearest DS1 bone);
/// - foot and hand IK are removed: DS3 drives them through helper bones DS1 lacks (Foot_Target chains), and a wrong leg
///   chain crashed DS2 (lesson IK1). DS1 enemies had no foot IK either.
/// The tagfile twins (.hkt) get the same name change byte-for-byte (same length); they are editor exports.
/// Checks: every remapped index is in range, every written hkx reads back with HKX2 and writes stable.
/// </summary>
public static class ChrBehbnd
{
    /// <summary>DS3 helper bones without a DS1 counterpart -> the DS1 bone that plays their part.</summary>
    static readonly Dictionary<string, string> Nearest = new()
    {
        ["RootPos"] = "Pelvis", ["RootRotY"] = "Pelvis", ["RootRotXZ"] = "Pelvis", ["Spine2"] = "Spine1",
        ["L_Shoulder"] = "L Clavicle", ["R_Shoulder"] = "R Clavicle", ["L_Elbow"] = "L Forearm", ["R_Elbow"] = "R Forearm",
        ["L_Knee"] = "L Calf", ["R_Knee"] = "R Calf", ["Joe"] = "Head",
    };

    public static int Run(string[] args)
    {
        string chr = args[1], donor = "c1100", skeletonPath = "", outPath = "";
        for (int i = 2; i < args.Length; i++)
        {
            if (args[i] == "--skeleton") skeletonPath = args[++i];
            else if (args[i] == "--donor") donor = args[++i];
            else if (args[i] == "--out") outPath = args[++i];
        }
        string data = @"C:\Modding\BonfireCollection\data\ds3\chr";
        if (outPath == "") outPath = Path.Combine(Path.GetDirectoryName(skeletonPath)!, "..", $"{chr}.behbnd.dcx");

        var ds1 = Skeletons.Load(skeletonPath);
        var ds3 = Skeletons.Load(Path.Combine(data, $"{donor}.anibnd.dcx"));
        var ds1Index = ds1.m_bones.Select((b, i) => (Key: Norm(b.m_name), i)).GroupBy(x => x.Key).ToDictionary(g => g.Key, g => g.First().i);
        var problems = new List<string>();
        int remapped = 0;
        bool lenient = args.Contains("--lenient");
        short Remap(int ds3Bone, string what)
        {
            if (ds3Bone < 0) return (short)ds3Bone;
            if (ds3Bone >= ds3.m_bones.Count) { problems.Add($"{what}: DS3 bone {ds3Bone} out of range"); return -1; }
            string name = ds3.m_bones[ds3Bone].m_name;
            if (ds1Index.TryGetValue(Norm(name), out int i) || (Nearest.TryGetValue(name, out var near) && ds1Index.TryGetValue(Norm(near), out i)))
            {
                remapped++;
                return (short)i;
            }
            // --lenient (non-humanoid NPCs such as Sweet Shalquoir, a cat): the look-at/ragdoll helpers point at bone 0
            // instead of failing; they only matter for combat reactions
            if (lenient) { Console.WriteLine($"  {what}: DS3 bone '{name}' has no counterpart, using bone 0"); return 0; }
            problems.Add($"{what}: DS3 bone '{name}' has no DS1 counterpart");
            return -1;
        }

        var src = BND4.Read(Path.Combine(data, $"{donor}.behbnd.dcx"));
        var bnd = new BND4
        {
            Format = src.Format, BigEndian = src.BigEndian, Unicode = src.Unicode, Extended = src.Extended,
            Unk04 = src.Unk04, Unk05 = src.Unk05, Version = src.Version, BitBigEndian = src.BitBigEndian, Files = new(),
        };
        foreach (var f in src.Files)
        {
            string name = f.Name.Replace(donor, chr);
            byte[] bytes = f.Bytes.ToArray();
            bool shared = Path.GetFileName(f.Name).StartsWith("c999");
            if (shared) { }
            else if (f.Name.EndsWith(".hkt")) bytes = ReplaceBytes(bytes, donor, chr);
            else
            {
                var root = Program.Read(bytes);
                ReplaceStrings(root, donor, chr, new HashSet<object>(ReferenceEqualityComparer.Instance));
                foreach (var cd in Objects(root).OfType<hkbCharacterData>())
                {
                    cd.m_footIkDriverInfo = null!;
                    cd.m_handIkDriverInfo = null!;
                    var names = cd.m_stringData.m_characterPropertyNames;
                    for (int i = 0; i < names.Count; i++)
                    {
                        var type = cd.m_characterPropertyInfos[i].m_type;
                        var word = cd.m_characterPropertyValues.m_wordVariableValues[i];
                        bool boneProp = type == VariableType.VARIABLE_TYPE_INT16 && (names[i].EndsWith("Start") || names[i].EndsWith("End") || names[i].EndsWith("BoneIndex") || names[i].EndsWith("TwistRoot"));
                        if (boneProp) word.m_value = Remap(word.m_value, names[i]);
                    }
                }
                foreach (var arr in Objects(root).OfType<hkbBoneIndexArray>())
                    for (int i = 0; i < arr.m_boneIndices.Count; i++) arr.m_boneIndices[i] = Remap(arr.m_boneIndices[i], "bone index array");
                foreach (var w in Objects(root).OfType<hkbBoneWeightArray>())
                    problems.Add($"{Path.GetFileName(f.Name)}: bone weight array ({w.m_boneWeights.Count} weights) needs remapping");
                bytes = Program.Write(root);
                var again = Program.Write(Program.Read(bytes));
                if (!again.AsSpan().SequenceEqual(bytes)) problems.Add($"{name}: not stable on re-read");
            }
            bnd.Files.Add(new BinderFile(f.Flags, f.ID, name, bytes));
        }
        bnd.Write(outPath, DCX.Type.DCX_DFLT_10000_44_9);
        Console.WriteLine($"{chr}.behbnd from {donor}: {bnd.Files.Count} files, {remapped} bone indices remapped to the DS1 skeleton ({ds1.m_bones.Count} bones), IK removed -> {Path.GetFullPath(outPath)}");
        foreach (var p in problems) Console.WriteLine("  " + p);
        return problems.Count > 0 ? 2 : 0;
    }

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
                case List<string> ls: for (int i = 0; i < ls.Count; i++) if (ls[i]?.Contains(from) == true) ls[i] = ls[i].Replace(from, to); break;
                case IHavokObject h: ReplaceStrings(h, from, to, seen); break;
                case IList l: foreach (var x in l) if (x is IHavokObject hx) ReplaceStrings(hx, from, to, seen); break;
            }
        }
    }

    /// <summary>Same-length ASCII and UTF-16 replacement inside a binary file.</summary>
    static byte[] ReplaceBytes(byte[] b, string from, string to)
    {
        if (from.Length != to.Length) throw new ArgumentException("same length only");
        foreach (var enc in new System.Text.Encoding[] { System.Text.Encoding.ASCII, System.Text.Encoding.Unicode })
        {
            byte[] f = enc.GetBytes(from), t = enc.GetBytes(to);
            for (int i = 0; i + f.Length <= b.Length; i++)
                if (b.AsSpan(i, f.Length).SequenceEqual(f)) t.CopyTo(b, i);
        }
        return b;
    }
}

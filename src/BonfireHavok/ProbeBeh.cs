using HKX2;
namespace BonfireHavok;
public static class ProbeBeh
{
    public static void Run(string behbnd, string anibnd)
    {
        var anims = Directory.Exists(anibnd)
            ? Directory.GetFiles(anibnd, "a*.hkx").Select(Path.GetFileNameWithoutExtension).ToHashSet()
            : SoulsFormats.BND4.Read(anibnd).Files.Select(f => Path.GetFileNameWithoutExtension(f.Name)).Where(n => n.StartsWith("a")).ToHashSet();
        foreach (var f in SoulsFormats.BND4.Read(behbnd).Files.Where(f => f.Name.EndsWith(".hkx")))
        {
            var root = (hkRootLevelContainer)Program.Read(f.Bytes.ToArray());
            var all = new List<object>();
            var seen = new HashSet<object>(ReferenceEqualityComparer.Instance);
            void Walk(object o)
            {
                if (o == null || o is string || !seen.Add(o)) return;
                if (o is IHavokObject) { all.Add(o); foreach (var fi in o.GetType().GetFields()) Walk(fi.GetValue(o)!); }
                else if (o is System.Collections.IEnumerable e) foreach (var x in e) if (x is IHavokObject) Walk(x);
            }
            Walk(root);
            var cmsg = all.OfType<CustomManualSelectorGenerator>().ToList();
            var clips = all.OfType<hkbClipGenerator>().ToList();
            var clipNames = clips.Select(c => c.m_animationName).ToHashSet();
            Console.WriteLine($"{f.ID} {Path.GetFileName(f.Name)}: objects {all.Count}, types {all.Select(o => o.GetType().Name).Distinct().Count()}, CMSG {cmsg.Count}, clips {clips.Count} ({clipNames.Count} names), state machines {all.OfType<hkbStateMachine>().Count()}");
            if (clips.Count > 0)
            {
                Console.WriteLine($"   clip names in anibnd: {clipNames.Count(n => anims.Contains(n))}/{clipNames.Count}; anibnd anims without clip: {anims.Count(a => !clipNames.Contains(a))}/{anims.Count}");
                var ids = cmsg.Select(c => c.m_animId).ToHashSet();
                var missing = anims.Where(a => !clipNames.Contains(a)).OrderBy(a => a).ToList();
                Console.WriteLine($"   missing: {missing.Count(m => ids.Contains(int.Parse(m[5..])))} have a CMSG for their number (only the category clip is missing), {missing.Count(m => !ids.Contains(int.Parse(m[5..])))} have none: " + string.Join(" ", missing.Where(m => !ids.Contains(int.Parse(m[5..]))).Take(40)));
                foreach (var c in cmsg.Take(3)) Console.WriteLine($"   CMSG '{c.m_name}' animId {c.m_animId} offset {c.m_offsetType} gens {c.m_generators.Count}: " + string.Join(", ", c.m_generators.Take(4).Select(g => g is hkbClipGenerator cg ? $"{cg.m_name}->{cg.m_animationName}" : g?.GetType().Name)));
                Console.WriteLine("   offset types: " + string.Join(" ", cmsg.GroupBy(c => c.m_offsetType).Select(g => $"{g.Key}:{g.Count()}")));
                Console.WriteLine("   clip names sample: " + string.Join(" ", clipNames.Take(8)));
            }
            if (Environment.GetEnvironmentVariable("BEH_DUMP") is string dumpDir && cmsg.Count > 0)
                File.WriteAllLines(Path.Combine(dumpDir, Path.GetFileNameWithoutExtension(f.Name) + "-cmsg.tsv"),
                    cmsg.OrderBy(x => x.m_animId).Select(x => $"{x.m_animId}\t{x.m_name}\t{x.m_offsetType}\t{x.m_animeEndEventType}\t{string.Join(" ", x.m_generators.OfType<hkbClipGenerator>().Select(g => g.m_animationName[..4]).Distinct())}"));
            if (f.ID == 7000400 && root.m_namedVariants.Select(v => v.m_variant).OfType<hkbCharacterData>().FirstOrDefault() is { } cd)
                Console.WriteLine($"   character: bundles {cd.m_stringData.m_animationBundleNameData.Count}, skins {cd.m_stringData.m_skinNames.Count}, props {cd.m_stringData.m_characterPropertyNames.Count}, footIk legs {cd.m_footIkDriverInfo?.m_legs.Count}, bonesPerLod {string.Join(",", cd.m_numBonesPerLod)}, mirror pairs {cd.m_mirroredSkeletonInfo?.m_bonePairMap.Count}");
            if (f.ID == 7000300 && root.m_namedVariants.Select(v => v.m_variant).OfType<hkbProjectData>().FirstOrDefault() is { } pd)
                Console.WriteLine($"   project: anims {pd.m_stringData.m_animationFilenames.Count}, behaviors [{string.Join(", ", pd.m_stringData.m_behaviorFilenames)}], characters [{string.Join(", ", pd.m_stringData.m_characterFilenames)}], events {pd.m_stringData.m_eventNames.Count}");
        }
    }
}

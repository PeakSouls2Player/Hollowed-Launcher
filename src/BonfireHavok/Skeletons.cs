using HKX2;
namespace BonfireHavok;
public static class Skeletons
{
    /// <summary>The animation skeleton (bone names, parents) of an anibnd (skeleton.hkx) or a loose skeleton file.</summary>
    public static hkaSkeleton Load(string path)
    {
        byte[] bytes = path.EndsWith(".hkx", StringComparison.OrdinalIgnoreCase) ? File.ReadAllBytes(path)
            : SoulsFormats.BND4.Read(path).Files.First(f => Path.GetFileName(f.Name).Equals("skeleton.hkx", StringComparison.OrdinalIgnoreCase)).Bytes.ToArray();
        var root = (hkRootLevelContainer)Program.Read(bytes);
        var cont = root.m_namedVariants.Select(v => v.m_variant).OfType<hkaAnimationContainer>().First();
        return cont.m_skeletons[0];
    }

    public static void Print(string path)
    {
        var s = Load(path);
        Console.WriteLine($"{path}: {s.m_bones.Count} bones");
        Console.WriteLine(string.Join(" | ", s.m_bones.Select((b, i) => $"{i}:{b.m_name}<{s.m_parentIndices[i]}")));
        // how HKX2 maps hkQsTransform (translation, rotation, scale) onto Matrix4x4
        foreach (var (m, i) in s.m_referencePose.Take(4).Select((m, i) => (m, i))) Console.WriteLine($"  refpose {i} {s.m_bones[i].m_name}: {m}");
    }
}

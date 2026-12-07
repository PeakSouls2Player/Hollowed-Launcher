using HKX2;
namespace BonfireHavok;
public static class ProbeProps
{
    public static void Run(string behbnd)
    {
        var f = SoulsFormats.BND4.Read(behbnd).Files.First(x => x.ID == 7000400);
        var cd = ((hkRootLevelContainer)Program.Read(f.Bytes.ToArray())).m_namedVariants.Select(v => v.m_variant).OfType<hkbCharacterData>().First();
        int word = 0, variant = 0;
        for (int i = 0; i < cd.m_stringData.m_characterPropertyNames.Count; i++)
        {
            var info = cd.m_characterPropertyInfos[i];
            int w = cd.m_characterPropertyValues.m_wordVariableValues[word++].m_value;
            string v = info.m_type is VariableType.VARIABLE_TYPE_POINTER ? $"ptr #{w} " + Describe(cd.m_characterPropertyValues.m_variantVariableValues[w])
                : info.m_type == VariableType.VARIABLE_TYPE_REAL ? BitConverter.Int32BitsToSingle(w).ToString() : w.ToString();
            Console.WriteLine($"{cd.m_stringData.m_characterPropertyNames[i]} ({info.m_type}) = {v}");
        }
    }
    static string Describe(hkReferencedObject o) => o switch { hkbBoneIndexArray a => "bones [" + string.Join(",", a.m_boneIndices) + "]", null => "null", _ => o.GetType().Name };
}

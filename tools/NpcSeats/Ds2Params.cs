using System.Numerics;
using SoulsFormats;

/// <summary>DS2's generators (its placed enemies and NPCs) from the map's generator params, laid out by Smithbox's paramdefs.</summary>
static class Ds2Params
{
    public static string? DefDir;

    public sealed record Generator(int Id, string Name, string Chr, int EnemyId, int StartUpState, Vector3 Pos, Vector3 Rot);

    static PARAM? Read(string file, string def, string last)
    {
        if (DefDir == null || !File.Exists(file)) return null;
        var p = PARAM.Read(file);
        var paramdef = PARAMDEF.XmlDeserialize(Path.Combine(DefDir, def + ".xml"));
        // Only the leading fields, up to <paramref name="last"/>: Smithbox's DS2 defs have bit fields further on that SoulsFormats rejects.
        int keep = paramdef.Fields.FindIndex(f => f.InternalName == last);
        if (keep >= 0) paramdef.Fields = paramdef.Fields.Take(keep + 1).ToList();
        p.ApplyParamdef(paramdef);
        return p;
    }

    public static IEnumerable<Generator> Generators(string location, string regist, string generator)
    {
        var loc = Read(location, "GENERATOR_LOCATION_PARAM", "RotationZ");
        var reg = Read(regist, "GENERATOR_REGIST_PARAM", "EnemyId");
        var gen = Read(generator, "GENERATOR_PARAM", "GeneratorRegistParam");
        if (loc == null || reg == null || gen == null) yield break;
        var regs = reg.Rows.GroupBy(r => r.ID).ToDictionary(g => g.Key, g => g.First());
        var locs = loc.Rows.GroupBy(r => r.ID).ToDictionary(g => g.Key, g => g.First());
        static float F(PARAM.Row r, string f) => Convert.ToSingle(r[f]!.Value);
        static int I(PARAM.Row r, string f) => Convert.ToInt32(r[f]!.Value);
        foreach (var g in gen.Rows)
        {
            if (!locs.TryGetValue(g.ID, out var l) || !regs.TryGetValue(I(g, "GeneratorRegistParam"), out var r)) continue;
            int enemy = I(r, "EnemyId");
            if (enemy <= 0) continue;
            yield return new Generator(g.ID, g.Name ?? g.ID.ToString(), $"c{enemy / 100:0000}", enemy, 0,
                new Vector3(F(l, "PositionX"), F(l, "PositionY"), F(l, "PositionZ")),
                new Vector3(F(l, "RotationX"), F(l, "RotationY"), F(l, "RotationZ")));
        }
    }
}

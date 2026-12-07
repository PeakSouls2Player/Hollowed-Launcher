using System.Text.RegularExpressions;
using SoulsFormats;

namespace BonfireCollection.Commands;

/// <summary>
/// Vanilla DS3 part names: every part is "{model}_{NNNN}" (m001660_1000, h002300_0000, o000100_0000, c0000_0007).
/// The engine takes the map piece file to load from the PART NAME, not from the model index: with DS2-style names
/// (m0003_0000_5, model m500003) it opened m53_00_00_00_000003.mapbnd for every member's "m0003_*" part, so only
/// member 0's files were ever requested and the other areas drew Majula pieces or nothing (verified 2026-10-28 from
/// the me3 load log: the opened set equalled exactly the names derived from part names). Renames every part whose
/// name doesn't already have the vanilla shape and rewrites every reference to it.
/// </summary>
public static class MsbNames
{
    public static int Vanilla(MSB3 msb, List<string>? problems = null)
    {
        var map = new Dictionary<string, string>();
        var used = new HashSet<string>(msb.Parts.GetEntries().Select(p => p.Name));
        var next = new Dictionary<string, int>();
        foreach (var p in msb.Parts.GetEntries())
        {
            if (Regex.IsMatch(p.Name, $"^{Regex.Escape(p.ModelName)}_\\d{{4}}$")) continue;
            int i = next.GetValueOrDefault(p.ModelName);
            string n;
            do { n = $"{p.ModelName}_{i:0000}"; i++; } while (used.Contains(n));
            next[p.ModelName] = i;
            used.Add(n); map[p.Name] = n; p.Name = n;
        }
        string R(string? s) => s != null && map.TryGetValue(s, out var n) ? n : s ?? "";
        foreach (var o in msb.Parts.Objects) o.CollisionName = R(o.CollisionName);
        foreach (var e in msb.Parts.Enemies) e.CollisionName = R(e.CollisionName);
        foreach (var c in msb.Parts.Collisions) c.UnkHitName = R(c.UnkHitName);
        foreach (var c in msb.Parts.ConnectCollisions) c.CollisionName = R(c.CollisionName);
        foreach (var r in msb.Regions.GetEntries()) r.ActivationPartName = R(r.ActivationPartName);
        foreach (var ev in msb.Events.GetEntries()) ev.PartName = R(ev.PartName);
        foreach (var t in msb.Events.Treasures) t.TreasurePartName = R(t.TreasurePartName);
        foreach (var a in msb.Events.ObjActs) a.ObjActPartName = R(a.ObjActPartName);
        foreach (var g in msb.Events.Generators) for (int i = 0; i < g.SpawnPartNames.Length; i++) g.SpawnPartNames[i] = R(g.SpawnPartNames[i]);
        foreach (var g in msb.Events.PlatoonInfo) for (int i = 0; i < g.GroupPartsNames.Length; i++) g.GroupPartsNames[i] = R(g.GroupPartsNames[i]);
        foreach (var pp in msb.PartsPoses) pp.PartName = R(pp.PartName);
        var names = msb.Parts.GetEntries().Select(p => p.Name).ToList();
        if (names.Count != names.Distinct().Count()) problems?.Add("duplicate part names after renaming");
        return map.Count;
    }

    /// <summary>Ds2Group member of a part, from its model name (part names no longer carry the _k suffix).</summary>
    /// Pieces m{k}NNNNN; collisions h(10k+AA)BBBB, exit walls h98_9kNN → h989kNN, floor patches h97_9k00 → h979k00,
    /// static-object collisions h(70+k)_9000 → h7k9000, DS2 special volumes h(90+k).
    public static int Member(string modelName)
    {
        if (modelName.Length < 7) return 0;
        if (modelName[0] == 'm') return modelName[1] - '0' is >= 0 and <= 6 ? modelName[1] - '0' : 0;   // m7NNNNN = static DS2 objects (any member), m8+ unused
        if (modelName[0] != 'h' || !int.TryParse(modelName[1..3], out int aa)) return 0;
        if (aa is 97 or 98) return modelName[4] - '0';
        if (aa >= 70 && aa <= 79) return aa - 70;
        if (aa == 99) return 0;   // DS2 special volumes of the primary
        if (aa >= 90) return aa - 90;
        return aa / 10;
    }

    public static bool IsExitWall(MSB3.Part.Collision c) => c.ModelName.StartsWith("h98");
}

using DSCollection.Core.Common;
using DSCollection.Core.Model;

namespace DSCollection.Core.Migration;

/// <summary>
/// The highest level a mod weapon row takes: DS3 from data/ref/ds3-weapon-max.tsv (every weapon row of the Bonfire Collection
/// build, its DS2 weapons and GearPort's DS1 ports included, read from the build's ReinforceParamWeapon), DS2 from data/ref/ds2-weapon-max.tsv (WeaponReinforceParam
/// of the Collection pack), DSR from the template row a GearPort port was cloned from (DsrItemTable, as DsrSaveWriter checks it).
/// Null when unknown, and the weapon is then written +0.
/// </summary>
public static class ModWeaponMax
{
    public const string RelativePath = "data/ref/ds3-weapon-max.tsv";
    public const string Ds2RelativePath = "data/ref/ds2-weapon-max.tsv";

    static Dictionary<(Game, int), int>? _table;
    static readonly object Gate = new();

    public static int? Get(Game game, int baseId)
    {
        if (game == Game.Dsr)
            return GearPorts.WeaponFamily(Game.Dsr, baseId) != null && Games.Dsr.DsrItemTable.FindWeaponFamily(baseId) is { MaxUpgrade: >= 0 } t ? t.MaxUpgrade : null;
        Ensure();
        return _table!.TryGetValue((game, baseId), out int m) ? m : null;
    }

    /// <summary>Replaces the loaded table (tests).</summary>
    internal static void Use(Dictionary<(Game, int), int> table) { lock (Gate) _table = table; }

    static void Ensure()
    {
        lock (Gate)
        {
            if (_table != null) return;
            var t = new Dictionary<(Game, int), int>();
            if (RepoPaths.FindUp(RelativePath, RepoPaths.Kind.File) is { } path)
                foreach (var (game, id, max) in Parse(File.ReadLines(path))) t[(game, id)] = max;
            if (RepoPaths.FindUp(Ds2RelativePath, RepoPaths.Kind.File) is { } ds2)
                foreach (var line in File.ReadLines(ds2))
                {
                    var f = line.Split('\t');
                    if (f.Length == 2 && int.TryParse(f[0], out int k) && int.TryParse(f[1], out int v)) t[(Game.Ds2, k)] = v;
                }
            _table = t;
        }
    }

    /// <summary>Rows of ds3-weapon-max.tsv: game, id, reinforceTypeId, maxLevel, source, name.</summary>
    public static IEnumerable<(Game Game, int Id, int Max)> Parse(IEnumerable<string> lines)
    {
        foreach (var line in lines)
        {
            if (line.Length == 0 || line[0] == '#' || line.StartsWith("game\t", StringComparison.Ordinal)) continue;
            var f = line.Split('\t');
            if (f.Length < 4) throw new InvalidDataException($"{RelativePath}: expected at least 4 columns: {line}");
            yield return (ItemCatalog.ParseGame(f[0]), int.Parse(f[1]), int.Parse(f[3]));
        }
    }
}

/// <summary>
/// data/ref/ds3-mod-infusions.tsv: the infused rows (base + 100·k) each mod weapon of the installed DS3 build holds, written
/// by GearPort ds3-infusions (2026-11-10, Michael: infusions carry across games). A mod weapon takes infusion k in DS3 only
/// when its row k is listed here; the migrator and the DS3 writer refuse any other. Empty when the file is not found.
/// </summary>
public static class Ds3ModInfusions
{
    public const string RelativePath = "data/ref/ds3-mod-infusions.tsv";

    static Dictionary<int, HashSet<int>>? _table;
    static readonly object Gate = new();

    /// <summary>True when mod base row <paramref name="baseId"/> has infused row <paramref name="index"/> (DS3 infusion index 1-15).</summary>
    public static bool Has(int baseId, int index)
    {
        Ensure();
        return _table!.TryGetValue(baseId, out var s) && s.Contains(index);
    }

    /// <summary>Replaces the loaded table (tests).</summary>
    internal static void Use(Dictionary<int, HashSet<int>> table) { lock (Gate) _table = table; }

    static void Ensure()
    {
        lock (Gate)
        {
            if (_table != null) return;
            var t = new Dictionary<int, HashSet<int>>();
            if (RepoPaths.FindUp(RelativePath, RepoPaths.Kind.File) is { } path)
                foreach (var line in File.ReadLines(path))
                {
                    if (line.Length == 0 || line[0] == '#' || line.StartsWith("baseId\t", StringComparison.Ordinal)) continue;
                    var f = line.Split('\t');
                    if (f.Length < 3 || !int.TryParse(f[0], out int id)) throw new InvalidDataException($"{RelativePath}: expected baseId, source, infusions: {line}");
                    t[id] = f[2].Split(',', StringSplitOptions.RemoveEmptyEntries).Select(int.Parse).ToHashSet();
                }
            _table = t;
        }
    }
}

using DSCollection.Core.Common;
using DSCollection.Core.Model;

namespace DSCollection.Core.Migration;

/// <summary>One spell GearPort ported into <see cref="Game"/>: its Magic/goods id there and the catalog row it copies.</summary>
public sealed record SpellPort(Game Game, int Id, string Key, Game SourceGame, int SourceId, string Name, string Source);

/// <summary>
/// data/items/spell-ports.tsv: spells that exist in a game only as GearPort ports (DS1/DS2 spells in DS3, DS2/DS3 spells in
/// DSR). The catalog gives each one as its row's mod id in that game (<see cref="MappingSource.ModGearPort"/>), and the DS3
/// and DSR writers accept these ids as spells when mod ids are allowed. Empty when the file is not found.
/// </summary>
public static class SpellPorts
{
    public const string RelativePath = "data/items/spell-ports.tsv";

    static IReadOnlyList<SpellPort>? _all;
    static Dictionary<(Game, int), SpellPort>? _byId;
    static readonly object Gate = new();

    public static IReadOnlyList<SpellPort> All { get { Ensure(); return _all!; } }

    /// <summary>The port of <paramref name="id"/> in <paramref name="game"/>, or null.</summary>
    public static SpellPort? Get(Game game, int id) { Ensure(); return _byId!.GetValueOrDefault((game, id)); }

    public static bool Contains(Game game, int id) => Get(game, id) != null;

    static void Ensure()
    {
        lock (Gate)
        {
            if (_all != null) return;
            string? path = RepoPaths.FindUp(RelativePath, RepoPaths.Kind.File);
            _all = path == null ? [] : Parse(File.ReadLines(path));
            _byId = _all.ToDictionary(p => (p.Game, p.Id));
        }
    }

    public static List<SpellPort> Parse(IEnumerable<string> lines)
    {
        var list = new List<SpellPort>();
        bool header = true;
        foreach (var line in lines)
        {
            if (line.Length == 0 || line.StartsWith('#')) continue;
            if (header) { header = false; continue; }
            var f = line.Split('\t');
            if (f.Length < 7) throw new InvalidDataException($"{RelativePath}: expected 7 columns: {line}");
            list.Add(new SpellPort(ItemCatalog.ParseGame(f[0]), int.Parse(f[1]), f[2], ItemCatalog.ParseGame(f[3]), int.Parse(f[4]), f[5], f[6]));
        }
        return list;
    }

    /// <summary>The catalog items with each port attached as the row's mod id in the port's game (a row that already has a
    /// mod id there keeps it, and the port is reported in <paramref name="notes"/>).</summary>
    public static List<CatalogItem> Attach(List<CatalogItem> items, IEnumerable<SpellPort> ports, List<string> notes)
    {
        var index = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int i = 0; i < items.Count; i++) index[items[i].Key] = i;
        foreach (var p in ports)
        {
            if (!index.TryGetValue(p.Key, out int i)) { notes.Add($"spell port {p.Game} {p.Id} '{p.Name}': no catalog row '{p.Key}'"); continue; }
            var it = items[i];
            if (it.For(p.Game).Present || it.ModFor(p.Game).Present) { notes.Add($"spell port {p.Game} {p.Id} '{p.Name}': {p.Key} already has an id there"); continue; }
            var m = new GameMapping(p.Id, MappingSource.ModGearPort, [], 0, "");
            items[i] = p.Game switch
            {
                Game.Dsr => it with { DsrMod = m },
                Game.Ds2 => it with { Ds2Mod = m },
                _ => it with { Ds3Mod = m },
            };
        }
        return items;
    }
}

using DSCollection.Core.Common;
using DSCollection.Core.Model;

namespace DSCollection.Core.Migration;

/// <summary>One ring GearPort ported into <see cref="Game"/> (port-rings, Rules/ring-ports.tsv): its id there, the item
/// standard row it belongs to, the source ring, and the target game's ring it was cloned from (<see cref="Template"/>).</summary>
public sealed record RingPort(Game Game, int Id, string StdId, string Name, Game SourceGame, int SourceId, int Template, string Why);

/// <summary>
/// data/items/ring-ports.tsv (2026-11-10): rings GearPort added to a game that lacked them (DS3 rings in DSR, DS1 rings in
/// DS3). <see cref="ItemStandard.Load"/> adds each one to its standard item as a written native row, so a character carrying
/// the ring into that game gets the port; the DSR writer takes a port's facts from its template ring. Empty when the
/// file is not found. Lines: game, id, std_id, name, from_game, from_id, template, why.
/// </summary>
public static class RingPorts
{
    public const string FileName = "ring-ports.tsv";
    public const string RelativePath = "data/items/" + FileName;

    static IReadOnlyList<RingPort>? _all;
    static readonly object Gate = new();

    public static IReadOnlyList<RingPort> All
    {
        get
        {
            lock (Gate)
                return _all ??= RepoPaths.FindUp(RelativePath, RepoPaths.Kind.File) is { } p ? Parse(File.ReadLines(p)) : [];
        }
    }

    public static RingPort? Get(Game game, int id) => All.FirstOrDefault(r => r.Game == game && r.Id == id);

    public static List<RingPort> Parse(IEnumerable<string> lines)
    {
        var list = new List<RingPort>();
        foreach (var l in lines)
        {
            if (l.Length == 0 || l[0] == '#' || l.StartsWith("game\t", StringComparison.Ordinal)) continue;
            var f = l.Split('\t');
            if (f.Length < 8) throw new InvalidDataException($"{FileName}: expected 8 columns: {l}");
            list.Add(new RingPort(ItemCatalog.ParseGame(f[0]), int.Parse(f[1]), f[2], f[3], ItemCatalog.ParseGame(f[4]), int.Parse(f[5]), int.Parse(f[6]), f[7]));
        }
        return list;
    }
}

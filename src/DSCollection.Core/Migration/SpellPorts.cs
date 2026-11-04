using System.Text;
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

    /// <summary>A row <see cref="Attach"/> made for the ports of a cut spell: no vanilla id anywhere, only port mod ids.</summary>
    public static bool IsPortOnly(CatalogItem it) =>
        it.Notes.StartsWith("port of ", StringComparison.Ordinal) && !it.Dsr.Present && !it.Ds2.Present && !it.Ds3.Present;

    /// <summary>The catalog items with each port attached as the row's mod id in the port's game (a row that already has a
    /// mod id there keeps it, and the port is reported in <paramref name="notes"/>).</summary>
    public static List<CatalogItem> Attach(List<CatalogItem> items, IEnumerable<SpellPort> ports, List<string> notes)
    {
        var index = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int i = 0; i < items.Count; i++) index[items[i].Key] = i;
        foreach (var p in ports)
        {
            if (!index.TryGetValue(p.Key, out int i))
            {
                // A port of a spell the catalog has no row for (a cut source spell, e.g. DS3 3513000 Morbid Temptation and 3750000
                // Dorris Swarm: Magic rows without a goods row, so no DS3 save holds them): the port is its own row, holding only
                // the ports' mod ids. "-" (an old file) stays unattached.
                if (p.Key == "-") { notes.Add($"spell port {p.Game} {p.Id} '{p.Name}': no catalog row"); continue; }
                items.Add(new CatalogItem
                {
                    Key = p.Key, Category = CatalogCategory.Spell, Scope = ItemScope.Shared, Name = p.Name,
                    Notes = $"port of {p.SourceGame} {p.SourceId}, a spell with no catalog row there (cut: no goods row); exists only as its ports",
                });
                i = items.Count - 1;
                index[p.Key] = i;
            }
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

/// <summary>
/// Builds data/items/spell-ports.tsv from GearPort's outputs (the regen path of ItemCatalogTests.CatalogFilesAreUpToDate when
/// GearPort's out folder sits next to the repo): every spell GearPort ported, one line per (game, id), keyed to the catalog
/// row of its source spell. Lines whose source is not GearPort (the Collection's own DS1 ports in DS2) are kept as they are.
/// Every ported id is listed, so the writers accept all of them with mod ids allowed; the catalog still attaches one id per
/// row and game (the first line wins, SpellPorts.Attach).
/// </summary>
public static class SpellPortsFromGearPort
{
    /// <summary>GearPort output file (under out\), the target game, and how to read a line: (source id, target id, name) or null.</summary>
    static readonly (string File, Game Target, Game Source, Func<string[], (int Src, int Dst, string Name)?> Read)[] Sources =
    [
        ("ds3/ds1-to-ds3-spells.tsv", Game.Ds3, Game.Dsr, c => c.Length > 4 && c[3] == "new" ? (int.Parse(c[0]), int.Parse(c[4]), c[1]) : null),
        ("ds3/ds2-spells.tsv", Game.Ds3, Game.Ds2, c => c.Length > 3 && c[3] == "ok" ? (int.Parse(c[0]), int.Parse(c[2]), c[1]) : null),
        ("dsr/spells.tsv", Game.Dsr, Game.Ds3, c => c.Length > 3 && c[2] == "ok" ? (int.Parse(c[0]), int.Parse(c[3]), c[1]) : null),
        ("dsr/ds2-spells.tsv", Game.Dsr, Game.Ds2, c => c.Length > 3 && c[2] == "ok" ? (int.Parse(c[0]), int.Parse(c[3]), c[1]) : null),
        ("ds2/spells.tsv", Game.Ds2, Game.Ds3, c => c.Length > 3 && c[2] == "ok" ? (int.Parse(c[0]), int.Parse(c[3]), c[1]) : null),
    ];

    public const string Header =
        "# Spells ported between games: every spell GearPort ported (C:/Modding/GearPort, rows cloned from the target game's closest\n" +
        "# spell), GENERATED from GearPort's out/ files by ItemCatalogTests.CatalogFilesAreUpToDate (DSC_REGEN_CATALOG=1, GearPort's out\n" +
        "# folder next to the repo), plus the Collection's own DS1 ports in DS2 (kept as they are). One line per ported spell: the target\n" +
        "# game, its Magic/goods id there, and the catalog row of the source spell (a key from the port's name when the catalog has no\n" +
        "# row for it, i.e. a cut source spell: the catalog then gets a row of its own holding only the ports). Read by\n" +
        "# ItemCatalog.Load (the row's mod id in that game, source mod-gearport; one per row and game, the first line wins) and by the\n" +
        "# DS3, DSR and DS2 save writers (ids they accept when mod ids are allowed: every line counts).\n" +
        "# DS2: the Collection's DS2 pack (C:/Modding/Ds2Collection/pack) holds GearPort's DS3->DS2 ports and the 20 DS1-only spells (the first lines,\n" +
        "# which win a catalog row over a GearPort port), the Collection's own ports since 2026-11-03 (Echoes' SpellPorter output copied by Ds2Collection/ds1spells/merge_ds1_spells.py).\n" +
        "game\tid\tcanonical_key\tsource_game\tsource_id\tname\tsource\n";

    /// <summary>A catalog key from a spell name, as the master catalog spells them (dorhys-gnawing): lower case, letters and digits, '-' between words.</summary>
    public static string PortKey(string name) =>
        string.Join('-', new string(name.ToLowerInvariant().Replace("'", "").Select(c => char.IsLetterOrDigit(c) ? c : ' ').ToArray()).Split(' ', StringSplitOptions.RemoveEmptyEntries));

    /// <summary>The ports GearPort's out folder lists, in file order.</summary>
    public static List<SpellPort> Read(string gearPortOut, ItemCatalog catalog)
    {
        var list = new List<SpellPort>();
        foreach (var (file, target, source, read) in Sources)
        {
            string path = Path.Combine(gearPortOut, file);
            if (!File.Exists(path)) throw new FileNotFoundException($"GearPort output {path} not found");
            foreach (var line in File.ReadLines(path).Skip(1))
            {
                if (read(line.Split('\t')) is not { } r) continue;
                var row = catalog.Items.FirstOrDefault(i => i.ModelCategory == ItemCategory.Spell && i.For(source).Id == r.Src)
                          ?? catalog.Items.FirstOrDefault(i => i.For(source).Id == r.Src);
                // no catalog row for the source spell (a cut spell): the port's own key, from its name (SpellPorts.Attach makes the row)
                list.Add(new SpellPort(target, r.Dst, row?.Key ?? PortKey(r.Name), source, r.Src, r.Name, $"GearPort out/{file}"));
            }
        }
        return list;
    }

    /// <summary>The whole spell-ports.tsv: the header, GearPort's ports, the kept lines of <paramref name="current"/> whose source is not GearPort,
    /// then GearPort's ports.</summary>
    public static string Render(IEnumerable<SpellPort> gearPort, IEnumerable<SpellPort> current)
    {
        var sb = new StringBuilder(Header);
        var seen = new HashSet<(Game, int)>();
        // The Collection's own ports first: they win a catalog row over a GearPort port of the same spell (Magic Shield in DS2:
        // the DS1 port 31650000, not GearPort's DS3 port 31350000), as before the GearPort lines were generated.
        foreach (var p in current.Where(c => !c.Source.StartsWith("GearPort", StringComparison.Ordinal)).Concat(gearPort))
            if (seen.Add((p.Game, p.Id)))
                sb.Append(ItemCatalog.GameToken(p.Game)).Append('\t').Append(p.Id).Append('\t').Append(p.Key).Append('\t')
                  .Append(ItemCatalog.GameToken(p.SourceGame)).Append('\t').Append(p.SourceId).Append('\t').Append(p.Name).Append('\t')
                  .Append(p.Source).Append('\n');
        return sb.ToString();
    }
}

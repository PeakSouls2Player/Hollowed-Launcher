using System.Text;
using DSCollection.Core.Common;
using DSCollection.Core.Model;

namespace DSCollection.Core.Migration;

/// <summary>
/// One weapon, shield, catalyst or armour piece GearPort ported into <see cref="Game"/>: its base id there, the catalog row of
/// the source item, and the target game's row it was cloned from (<see cref="Template"/>; 0 = unknown), whose durability,
/// maximum level and infusability the port shares.
/// </summary>
public sealed record GearPort(Game Game, int Id, string Key, string Kind, Game SourceGame, int SourceId, string Name, int Template, string Source)
{
    public bool IsArmor => Kind == "armor";
}

/// <summary>
/// data/items/gear-ports.tsv: the cross-game gear standard. Every weapon and armour piece that exists in a game only as a
/// GearPort port (DS3 and DS1 gear in DS2, DS3 and DS2 gear in DSR, DS1 gear in DS3) is the same canonical item as its source: the
/// catalog gives it as the row's mod id in that game (<see cref="MappingSource.ModGearPort"/>), so a character carrying it
/// into another game gets the port instead of a vault entry, and the save writers accept these ids when mod ids are allowed.
/// DS2 gear in DS3 stays Bonfire Collection's (data/ref/ds2-weapon-rows.tsv). Empty when the file is not found.
/// </summary>
public static class GearPorts
{
    public const string RelativePath = "data/items/gear-ports.tsv";

    static IReadOnlyList<GearPort>? _all;
    static Dictionary<(Game, int), GearPort>? _byId;
    static readonly object Gate = new();

    public static IReadOnlyList<GearPort> All { get { Ensure(); return _all!; } }

    /// <summary>The port whose base id is <paramref name="baseId"/> in <paramref name="game"/>, or null.</summary>
    public static GearPort? Get(Game game, int baseId) { Ensure(); return _byId!.GetValueOrDefault((game, baseId)); }

    /// <summary>The weapon port whose family holds <paramref name="id"/> (base row, infusion rows +100..+900 and levels in
    /// the last two digits, DSR/DS3 style), or null.</summary>
    public static GearPort? WeaponFamily(Game game, int id)
    {
        var p = Get(game, id - id % 1000);
        return p is { IsArmor: false } ? p : null;
    }

    public static bool Contains(Game game, int id) => Get(game, id) != null;

    /// <summary>Replaces the loaded table (tests).</summary>
    internal static void Use(IReadOnlyList<GearPort> ports)
    {
        lock (Gate) { _all = ports; _byId = Index(ports); }
    }

    static void Ensure()
    {
        lock (Gate)
        {
            if (_all != null) return;
            string? path = RepoPaths.FindUp(RelativePath, RepoPaths.Kind.File);
            _all = path == null ? [] : Parse(File.ReadLines(path));
            _byId = Index(_all);
        }
    }

    static Dictionary<(Game, int), GearPort> Index(IReadOnlyList<GearPort> ports)
    {
        var d = new Dictionary<(Game, int), GearPort>();
        foreach (var p in ports) d.TryAdd((p.Game, p.Id), p);
        return d;
    }

    public static List<GearPort> Parse(IEnumerable<string> lines)
    {
        var list = new List<GearPort>();
        bool header = true;
        foreach (var line in lines)
        {
            if (line.Length == 0 || line.StartsWith('#')) continue;
            if (header) { header = false; continue; }
            var f = line.Split('\t');
            if (f.Length < 9) throw new InvalidDataException($"{RelativePath}: expected 9 columns: {line}");
            list.Add(new GearPort(ItemCatalog.ParseGame(f[0]), int.Parse(f[1]), f[2], f[3], ItemCatalog.ParseGame(f[4]), int.Parse(f[5]),
                f[6], f[7].Length == 0 ? 0 : int.Parse(f[7]), f[8]));
        }
        return list;
    }

    /// <summary>The catalog items with each port attached as the row's mod id in the port's game. A row that already has an id
    /// there (vanilla, or Bonfire Collection's DS2 row in DS3) keeps it, and the port is reported in <paramref name="notes"/>;
    /// a port whose source row is not in the catalog ("-") is reported too.</summary>
    public static List<CatalogItem> Attach(List<CatalogItem> items, IEnumerable<GearPort> ports, List<string> notes)
    {
        var index = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int i = 0; i < items.Count; i++) index[items[i].Key] = i;
        foreach (var p in ports)
        {
            if (!index.TryGetValue(p.Key, out int i)) { notes.Add($"gear port {p.Game} {p.Id} '{p.Name}': no catalog row ({p.Key})"); continue; }
            var it = items[i];
            if (it.For(p.Game).Present || it.ModFor(p.Game).Present)
            {
                // A second port of the same item (DS1's and DS3's Astora Straight Sword both ported into DS2): the item
                // keeps its id, and this port's id still reads as it, as an alternative mod id. Saves written before a
                // manual link merged the two rows (2026-11-09, db1925d) hold the other id: without this they read as
                // no item, so DS2 slot 6 looked as if four weapons had vanished and Travel refused (2026-12-03).
                var had = it.ModFor(p.Game);
                if (had.Id != p.Id && it.For(p.Game).Id != p.Id && !had.AltIds.Contains(p.Id))
                {
                    var alt = (had.Present ? had : new GameMapping(null, MappingSource.ModGearPort, [], null, "")) with { AltIds = [.. had.AltIds, p.Id] };
                    items[i] = p.Game switch { Game.Dsr => it with { DsrMod = alt }, Game.Ds2 => it with { Ds2Mod = alt }, _ => it with { Ds3Mod = alt } };
                }
                notes.Add($"gear port {p.Game} {p.Id} '{p.Name}': {p.Key} already has an id there (read as it, not written)");
                continue;
            }
            var m = new GameMapping(p.Id, MappingSource.ModGearPort, [], null, p.Template == 0 ? "" : $"gearport-template:{p.Template}");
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
/// Builds data/items/gear-ports.tsv from GearPort's outputs (the regen path of ItemCatalogTests.CatalogFilesAreUpToDate when
/// GearPort's out folder sits next to the repo): every new weapon/armour row GearPort made, one line per (game, id), keyed to
/// the catalog row of its source item. Rows GearPort mapped to an item the target game already has ("same") are not ports.
/// </summary>
public static class GearPortsFromGearPort
{
    /// <summary>(source id, target id, name, kind, template) of one GearPort line, or null when the line is not a new port.</summary>
    delegate (int Src, int Dst, string Name, string Kind, int Template)? Reader(string[] c);

    static int Num(string s) { int sp = s.IndexOf(' '); return int.TryParse(sp < 0 ? s : s[..sp], out int v) ? v : 0; }

    static string WeaponKind(string kind) => kind switch { "shield" => "shield", "catalyst" => "catalyst", _ => "weapon" };

    static readonly (string File, Game Target, Game Source, Reader Read)[] Sources =
    [
        // DS1 -> DS3 (installed in Bonfire Collection's ds3-build)
        ("ds3/ds1-to-ds3-weapons.tsv", Game.Ds3, Game.Dsr, c => c.Length > 11 && c[7] == "new" ? (int.Parse(c[0]), int.Parse(c[8]), c[1], WeaponKind(c[2]), Num(c[10])) : null),
        ("ds3/ds1-to-ds3-armor.tsv", Game.Ds3, Game.Dsr, c => c.Length > 6 && c[5] == "new" ? (int.Parse(c[0]), int.Parse(c[6]), c[1], "armor", 0) : null),
        // DS3 -> DSR, DS2 -> DSR (GearPort out\dsr, mounted at Collection boots)
        ("dsr/weapons.tsv", Game.Dsr, Game.Ds3, c => c.Length > 10 && c[10] == "ok" ? (int.Parse(c[0]), int.Parse(c[6]), c[1], WeaponKind(c[2]), Num(c[4])) : null),
        ("dsr/armor.tsv", Game.Dsr, Game.Ds3, c => c.Length > 7 && c[3] == "ok" ? (int.Parse(c[0]), int.Parse(c[4]), c[1], "armor", Num(c[7])) : null),
        ("dsr/ds2-weapons.tsv", Game.Dsr, Game.Ds2, c => c.Length > 10 && c[10] == "ok" ? (int.Parse(c[0]), int.Parse(c[6]), c[1], WeaponKind(c[2]), Num(c[4])) : null),
        ("dsr/ds2-armor.tsv", Game.Dsr, Game.Ds2, c => c.Length > 7 && c[3] == "ok" ? (int.Parse(c[0]), int.Parse(c[4]), c[1], "armor", Num(c[7])) : null),
        // DS3 -> DS2 (the Collection's DS2 pack)
        ("ds2/weapon-rows.tsv", Game.Ds2, Game.Ds3, c => c.Length > 6 && int.TryParse(c[2], out int d) ? (int.Parse(c[0]), d, c[1], "weapon", Num(c[6])) : null),
        ("ds2/armor.tsv", Game.Ds2, Game.Ds3, c => c.Length > 4 && c[4] == "ok" ? (int.Parse(c[0]), int.Parse(c[2]), c[1], "armor", 0) : null),
        // DS1 -> DS2 (the Collection's DS2 pack; Echoes of Lordran's WeaponPorter/ArmorPorter run on DSR data by Lordran.Tools
        // collection-ds1-gear, every DS1 armour piece its own item): kind ds1Id name ds2Item ds2Model template result notes
        ("ds2/ds1-to-ds2-gear.tsv", Game.Ds2, Game.Dsr, c => c.Length > 6 && c[6] == "ok" ? (int.Parse(c[1]), int.Parse(c[3]), c[2], c[0] == "armor" ? "armor" : WeaponKind(c[0]), Num(c[5])) : null),
    ];

    public const string Header =
        "# Cross-game gear standard: every weapon, shield, catalyst and armour piece GearPort ported between games (C:/Modding/GearPort,\n" +
        "# rows cloned from the target game's closest item), GENERATED from GearPort's out/ files by ItemCatalogTests.CatalogFilesAreUpToDate\n" +
        "# (DSC_REGEN_CATALOG=1, GearPort's out folder next to the repo). One line per port: the target game, its base id there, the catalog\n" +
        "# row of the source item (\"-\" = not in the catalog), the kind, the source game and id, the name, and the target-game row the port\n" +
        "# was cloned from (durability, maximum level and infusability come from it). A port is the same item as its source: ItemCatalog.Load\n" +
        "# attaches it as the row's mod id in that game (source mod-gearport) where the row has no id there yet, and the DSR, DS3 and DS2\n" +
        "# writers accept these ids when mod ids are allowed. DS2 gear in DS3 stays Bonfire Collection's (data/ref/ds2-weapon-rows.tsv).\n" +
        "game\tid\tcanonical_key\tkind\tsource_game\tsource_id\tname\ttemplate\tsource\n";

    /// <summary>The ports GearPort's out folder lists, in file order.</summary>
    public static List<GearPort> Read(string gearPortOut, ItemCatalog catalog)
    {
        var list = new List<GearPort>();
        foreach (var (file, target, source, read) in Sources)
        {
            string path = Path.Combine(gearPortOut, file);
            if (!File.Exists(path)) throw new FileNotFoundException($"GearPort output {path} not found");
            foreach (var line in File.ReadLines(path).Skip(1))
            {
                if (line.Length == 0) continue;
                if (read(line.Split('\t')) is not { } r) continue;
                bool armor = r.Kind == "armor";
                var row = catalog.Items.FirstOrDefault(i => (armor ? i.Category == CatalogCategory.Armor : i.IsWeaponFamily) && i.For(source).Id == r.Src)
                          ?? catalog.Items.FirstOrDefault(i => (armor ? i.Category == CatalogCategory.Armor : i.IsWeaponFamily)
                                                               && i.For(source).AltIds.Contains(r.Src));
                string kind = armor ? "armor" : row?.Category switch
                {
                    CatalogCategory.Shield => "shield",
                    CatalogCategory.Catalyst => "catalyst",
                    _ => r.Kind,
                };
                list.Add(new GearPort(target, r.Dst, row?.Key ?? "-", kind, source, r.Src, r.Name, r.Template, $"GearPort out/{file}"));
            }
        }
        return list;
    }

    /// <summary>The whole gear-ports.tsv.</summary>
    public static string Render(IEnumerable<GearPort> ports)
    {
        var sb = new StringBuilder(Header);
        var seen = new HashSet<(Game, int)>();
        foreach (var p in ports)
            if (seen.Add((p.Game, p.Id)))
                sb.Append(ItemCatalog.GameToken(p.Game)).Append('\t').Append(p.Id).Append('\t').Append(p.Key).Append('\t').Append(p.Kind).Append('\t')
                  .Append(ItemCatalog.GameToken(p.SourceGame)).Append('\t').Append(p.SourceId).Append('\t').Append(p.Name).Append('\t')
                  .Append(p.Template == 0 ? "" : p.Template.ToString()).Append('\t').Append(p.Source).Append('\n');
        return sb.ToString();
    }
}

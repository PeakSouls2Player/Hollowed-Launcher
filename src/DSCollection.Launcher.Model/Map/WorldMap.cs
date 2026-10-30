using System.Globalization;
using DSCollection.Core.Difficulty;
using DSCollection.Core.Model;
using DSCollection.Launcher.Model.Difficulty;
using DSCollection.Launcher.Model.Saves;

namespace DSCollection.Launcher.Model.Map;

/// <summary>One area's place on its world's schematic map (data/map/world-map.tsv); x and y are 0-100, y downwards.</summary>
public sealed record MapPlace(Game Game, string Area, float X, float Y, IReadOnlyList<string> Routes, IReadOnlyList<string> BossAliases);

/// <summary>A boss row as the Bosses page reads it from data/bosses/&lt;game&gt;.tsv.</summary>
public sealed record MapBossInput(string Id, string Name, string Area, bool Optional, bool Dlc);

/// <summary>A boss on the map and whether the save has it felled.</summary>
public sealed record MapBoss(string Id, string Name, bool Optional, bool Dlc, bool Felled);

/// <summary>One area on the map: where it sits, its tier (own and as played under the preset), its bonfires and bosses.</summary>
public sealed record MapNode(Game Game, string Area, float X, float Y, int AreaTier, int EffectiveTier,
    IReadOnlyList<BonfireRow> Bonfires, IReadOnlyList<MapBoss> Bosses)
{
    /// <summary>The area has bonfires to tick (DSR lists only its 21 warp-menu bonfires, so most of its areas have none).</summary>
    public bool BonfiresKnown => Bonfires.Count > 0;
    public int LitCount => Bonfires.Count(b => b.Lit);
    public int FelledCount => Bosses.Count(b => b.Felled);
    /// <summary>Lords not felled and bonfires not lit (the map's checklist, see Progress.WorldProgress).</summary>
    public int BossesLeft => Bosses.Count - FelledCount;
    public int BonfiresLeft => Bonfires.Count - LitCount;
    /// <summary>Every lord felled and bonfire lit; false for an area with neither.</summary>
    public bool Done => Bosses.Count + Bonfires.Count > 0 && BossesLeft + BonfiresLeft == 0;
    /// <summary>The save shows the character has been here: a lit bonfire or a felled boss.</summary>
    public bool Reached => LitCount > 0 || FelledCount > 0;
}

/// <summary>A road between two areas of the same world.</summary>
public sealed record MapRoute(string From, string To);

/// <summary>One world's map, ready to draw. <see cref="Unplaced"/> holds bosses whose area is not on the map.</summary>
public sealed record WorldMapView(Game Game, IReadOnlyList<MapNode> Nodes, IReadOnlyList<MapRoute> Routes, IReadOnlyList<MapBoss> Unplaced)
{
    public MapNode? Node(string area) => Nodes.FirstOrDefault(n => n.Area == area);
}

/// <summary>
/// The Map page's data: each world's areas laid out on a hand-drawn schematic (data/map/world-map.tsv, no game art),
/// with the tier table, the bonfires the character has lit and the bosses felled. UI-free so it can be tested.
/// </summary>
public sealed class WorldMap
{
    public const string RelativePath = "data/map/world-map.tsv";

    readonly BonfireBrowser _browser;

    public IReadOnlyList<MapPlace> Places { get; }

    public WorldMap(IReadOnlyList<MapPlace>? places = null, TierTable? tiers = null)
    {
        Places = places ?? Load();
        _browser = new BonfireBrowser(tiers);
    }

    public bool HasData => Places.Count > 0 && _browser.HasData;

    /// <summary>Reads world-map.tsv, found by walking up from the app folder like the tier table. Missing file = empty.</summary>
    public static IReadOnlyList<MapPlace> Load(string? path = null)
    {
        path ??= DataFiles.FindUp(RelativePath);
        var places = new List<MapPlace>();
        if (path == null || !File.Exists(path)) return places;
        string[]? header = null;
        foreach (var line in File.ReadLines(path))
        {
            if (line.Length == 0 || line.StartsWith('#')) continue;
            var cells = line.Split('\t');
            if (header == null) { header = cells; continue; }
            string Get(string name) => Array.IndexOf(header, name) is int i and >= 0 && i < cells.Length ? cells[i] : "";
            static IReadOnlyList<string> List(string s) => s.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            places.Add(new MapPlace(ParseGame(Get("game")), Get("area"),
                float.Parse(Get("x"), CultureInfo.InvariantCulture), float.Parse(Get("y"), CultureInfo.InvariantCulture),
                List(Get("routes")), List(Get("boss_aliases"))));
        }
        return places;
    }

    /// <summary>
    /// One world as the character sees it. Areas without a place in world-map.tsv are left off; bosses whose area cannot
    /// be matched go to <see cref="WorldMapView.Unplaced"/>.
    /// </summary>
    public WorldMapView Build(Game game, Func<Game, LoadedCharacter?> characters, int characterTier, DifficultyPreset preset,
        IEnumerable<MapBossInput> bosses)
    {
        var places = Places.Where(p => p.Game == game).ToList();
        var rows = _browser.Rows(characters, characterTier, preset, game: game).ToDictionary(r => r.Area);
        var felled = characters(game)?.Character.BossesDefeated.ToHashSet() ?? [];

        // Boss area names come from wikis and differ from the tier table ("The Depths", "Quelaag's Domain (Blighttown)").
        var byKey = new Dictionary<string, string>();
        foreach (var p in places)
            foreach (var name in p.BossAliases.Prepend(p.Area))
                byKey.TryAdd(Key(name), p.Area);
        var bossesByArea = new Dictionary<string, List<MapBoss>>();
        var unplaced = new List<MapBoss>();
        foreach (var b in bosses)
        {
            var boss = new MapBoss(b.Id, b.Name, b.Optional, b.Dlc, felled.Contains(b.Id));
            if (AreaOf(b.Area, byKey) is { } area)
            {
                if (!bossesByArea.TryGetValue(area, out var list)) bossesByArea[area] = list = [];
                list.Add(boss);
            }
            else unplaced.Add(boss);
        }

        var nodes = new List<MapNode>();
        foreach (var p in places)
        {
            if (!rows.TryGetValue(p.Area, out var row)) continue;
            nodes.Add(new MapNode(game, p.Area, p.X, p.Y, row.AreaTier, row.EffectiveTier, row.Bonfires,
                bossesByArea.GetValueOrDefault(p.Area) ?? []));
        }
        var onMap = nodes.Select(n => n.Area).ToHashSet();
        var routes = places.SelectMany(p => p.Routes.Select(r => new MapRoute(p.Area, r)))
            .Where(r => onMap.Contains(r.From) && onMap.Contains(r.To)).ToList();
        // Bosses of areas the tier table leaves out are unplaced too.
        foreach (var (area, list) in bossesByArea) if (!onMap.Contains(area)) unplaced.AddRange(list);
        return new WorldMapView(game, nodes, routes, unplaced);
    }

    /// <summary>The map as the in-game overlay draws it; <paramref name="hereArea"/> marks where the player is.</summary>
    public static DSCollection.Core.Overlay.OverlayMap ToOverlay(WorldMapView view, string? hereArea) =>
        new(view.Game,
            view.Nodes.Select(n => new DSCollection.Core.Overlay.OverlayMapNode(n.Area, n.X, n.Y, n.EffectiveTier, n.Reached, n.LitCount, n.FelledCount, n.Area == hereArea)).ToList(),
            view.Routes.Select(r => (r.From, r.To)).ToList());

    /// <summary>Tries the full name, then without a trailing "(...)", then what the brackets hold ("King's Passage (Drangleic Castle)").</summary>
    static string? AreaOf(string bossArea, Dictionary<string, string> byKey)
    {
        if (byKey.TryGetValue(Key(bossArea), out var a)) return a;
        int open = bossArea.IndexOf('(');
        if (open > 0 && byKey.TryGetValue(Key(bossArea[..open]), out a)) return a;
        if (open > 0 && bossArea.IndexOf(')', open) is int close and > 0 && byKey.TryGetValue(Key(bossArea[(open + 1)..close]), out a)) return a;
        return null;
    }

    /// <summary>Case, apostrophes, a leading "The" and spacing do not matter ("Sinner's Rise" = "Sinners' Rise").</summary>
    static string Key(string name)
    {
        var s = new string(name.Trim().ToLowerInvariant().Where(ch => ch is not ('\'' or '’')).ToArray());
        if (s.StartsWith("the ")) s = s[4..];
        return string.Join(' ', s.Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }

    static Game ParseGame(string s) => s switch { "DSR" => Game.Dsr, "DS2" => Game.Ds2, "DS3" => Game.Ds3, _ => throw new FormatException($"unknown game {s}") };
}

using DSCollection.Core.Difficulty;
using DSCollection.Core.Model;
using DSCollection.Launcher.Model.Difficulty;
using DSCollection.Launcher.Model.Journey;
using DSCollection.Launcher.Model.Map;
using DSCollection.Launcher.Model.Saves;

namespace DSCollection.Launcher.Model.Progress;

/// <summary>One area's checklist: its lords (felled or not) and bonfires (lit or not), in play order.</summary>
public sealed record AreaChecklist(Game Game, string Area, bool OnMap, IReadOnlyList<MapBoss> Bosses, IReadOnlyList<BonfireRow> Bonfires)
{
    public int BossesLeft => Bosses.Count(b => !b.Felled);
    public int BonfiresLeft => Bonfires.Count(b => !b.Lit);
    public int Left => BossesLeft + BonfiresLeft;
    public int Total => Bosses.Count + Bonfires.Count;
    /// <summary>Everything here is ticked. An area with nothing to tick is never "done", it just has no list.</summary>
    public bool Done => Total > 0 && Left == 0;

    /// <summary>"1 lord and 2 bonfires left", "Done", or "" when the area has nothing to tick.</summary>
    public string Summary => Total == 0 ? "" : Done ? "Done" : WorldProgress.LeftText(BossesLeft, BonfiresLeft);
}

/// <summary>
/// What is left in one world, area by area: the lords not yet felled and the bonfires not yet lit. The one place the
/// launcher counts this (the World map's checklist and the Journey page read it), built from the save readers'
/// BossesDefeated and BonfiresLit, data/bosses/&lt;game&gt;.tsv and data/difficulty/bonfires.tsv, with areas matched the
/// way the map matches them (data/map/world-map.tsv). DSR lists the 21 warp-menu bonfires only (the ones its save keeps).
/// </summary>
public sealed class WorldProgress
{
    public Game Game { get; }

    /// <summary>Areas in map order; bosses whose area is not on the map come last, in one area with OnMap false.</summary>
    public IReadOnlyList<AreaChecklist> Areas { get; }

    public WorldProgress(Game game, IReadOnlyList<AreaChecklist> areas) { Game = game; Areas = areas; }

    public int Bosses => Areas.Sum(a => a.Bosses.Count);
    public int BossesFelled => Areas.Sum(a => a.Bosses.Count(b => b.Felled));
    public int Bonfires => Areas.Sum(a => a.Bonfires.Count);
    public int BonfiresLit => Areas.Sum(a => a.Bonfires.Count(b => b.Lit));
    public int Left => Areas.Sum(a => a.Left);
    public int Total => Bosses + Bonfires;
    /// <summary>Share of lords felled and bonfires lit, 0-1 (0 for a world with nothing to tick).</summary>
    public double Completion => Total == 0 ? 0 : (double)(Total - Left) / Total;
    public int AreasDone => Areas.Count(a => a.Done);
    public int AreasWithList => Areas.Count(a => a.Total > 0);

    public AreaChecklist? Area(string area) => Areas.FirstOrDefault(a => a.Area == area);

    /// <summary>Name of the area that holds bosses the map cannot place (DS2's Dark Chasm of Old).</summary>
    public const string BeyondTheMap = "Beyond the map";

    /// <summary>The checklist of a map the page has already built.</summary>
    public static WorldProgress From(WorldMapView view)
    {
        var areas = view.Nodes.Select(n => new AreaChecklist(n.Game, n.Area, true, n.Bosses, n.Bonfires)).ToList();
        if (view.Unplaced.Count > 0) areas.Add(new AreaChecklist(view.Game, BeyondTheMap, false, view.Unplaced, []));
        return new WorldProgress(view.Game, areas);
    }

    static WorldMap? _map;

    /// <summary>
    /// One world's checklist for a character (null = nothing done yet). Bosses come from <see cref="JourneyAtlas"/> unless
    /// given, so names and areas match the Journey page.
    /// </summary>
    public static WorldProgress Of(Game game, LoadedCharacter? character, WorldMap? map = null, JourneyAtlas? atlas = null)
    {
        map ??= _map ??= new WorldMap();
        var bosses = (atlas ?? JourneyAtlas.Default).Bosses(game).Select(b => new MapBossInput(b.Id, b.Name, b.Area, b.Optional, b.Dlc));
        // Tiers do not change what is left, so any tier and preset do.
        return From(map.Build(game, g => g == game ? character : null, 1, DifficultyPreset.Off, bosses));
    }

    /// <summary>"1 lord and 2 bonfires left", "3 lords left", "1 bonfire left"; "" when nothing is left.</summary>
    public static string LeftText(int bosses, int bonfires)
    {
        string Count(int n, string one) => n == 1 ? $"1 {one}" : $"{n} {one}s";
        return (bosses, bonfires) switch
        {
            (0, 0) => "",
            (_, 0) => Count(bosses, "lord") + " left",
            (0, _) => Count(bonfires, "bonfire") + " left",
            _ => $"{Count(bosses, "lord")} and {Count(bonfires, "bonfire")} left",
        };
    }
}

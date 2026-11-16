using DSCollection.Core.Difficulty;
using DSCollection.Core.Lore;
using DSCollection.Core.Model;
using DSCollection.Launcher.Model.Journey;
using DSCollection.Launcher.Model.Map;

namespace DSCollection.Launcher.Model.Search;

/// <summary>
/// Turns what the launcher already knows into <see cref="SearchEntry"/> rows: the boss and bonfire tables, the world
/// map's areas, the Codex's NPC list, the games' own item and spell names (read from the player's installs), the
/// player's map pins and the launcher's own pages.
/// </summary>
public static class SearchSources
{
    /// <summary>Other words that find each page of the launcher ("stats" finds Journey).</summary>
    public static readonly IReadOnlyDictionary<string, string[]> PageAliases = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
    {
        ["Home"] = ["home", "worlds", "travel", "play", "continue"],
        ["Character"] = ["character", "attributes", "equipment", "my character", "soul level"],
        ["Planner"] = ["build planner", "build", "builds", "level planner"],
        ["Respec"] = ["respec", "status", "attributes", "reallocate", "rebirth", "redistribute stats"],
        ["Inventory"] = ["inventory", "items", "loadouts", "storage box"],
        ["Covenants"] = ["covenants", "oaths"],
        ["Bonfires"] = ["bonfires", "warp", "fast travel"],
        ["Map"] = ["world map", "map pins", "notes", "checklist", "minimap"],
        ["Bosses"] = ["bosses", "lords", "boss checklist"],
        ["Merchants"] = ["merchants", "shops", "vendors", "buy"],
        ["Journey"] = ["stats", "statistics", "playtime", "time played", "deaths", "death count", "bosses killed", "achievements", "timeline"],
        ["Codex"] = ["wiki", "lore", "npc quests", "questlines", "item descriptions"],
        ["Multiplayer"] = ["online", "co op", "coop", "invasions", "friends", "multiplayer"],
        ["Settings"] = ["settings", "options", "system", "controls", "graphics", "fps", "audio", "music", "volume", "text size", "reduce motion", "accessibility"],
        ["Saves"] = ["backups", "save backups", "restore", "restore points"],
    };

    /// <summary>What each page is for, on the line under its name.</summary>
    static readonly Dictionary<string, string> PageDetail = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Home"] = "Choose a world and travel",
        ["Character"] = "The shared character, equipment and stats",
        ["Planner"] = "Plan a build across the three games",
        ["Respec"] = "Move your levels between attributes",
        ["Inventory"] = "Everything you carry, and loadouts",
        ["Covenants"] = "Oaths sworn in each world",
        ["Bonfires"] = "Every bonfire, by tier",
        ["Map"] = "World maps, checklist and your pins",
        ["Bosses"] = "Every lord, felled or not",
        ["Merchants"] = "Shops and what they sell",
        ["Journey"] = "Playtime, deaths, lords felled and achievements",
        ["Codex"] = "Wiki, lore and NPC questlines",
        ["Multiplayer"] = "Co-op and invasions on the Collection's servers",
        ["Settings"] = "Controls, display, sound and the games",
        ["Saves"] = "Save backups and restore points",
    };

    public static IEnumerable<SearchEntry> Pages(IEnumerable<string> pages) =>
        pages.Select(p => new SearchEntry(SearchKind.Page, p, null, PageDetail.GetValueOrDefault(p, "Launcher page"), p, PageAliases.GetValueOrDefault(p)));

    /// <summary>Lords from data/bosses (key = boss id).</summary>
    public static IEnumerable<SearchEntry> Bosses(IEnumerable<JourneyBoss> bosses) =>
        bosses.Select(b => new SearchEntry(SearchKind.Boss, b.Name, b.Game,
            b.Area + (b.Dlc ? "  ·  DLC" : b.Optional ? "  ·  optional" : ""), b.Id,
            // "The Pursuer" is found by "pursuer"; "Ornstein and Smough" by either name (the words already do that).
            b.Name.StartsWith("The ", StringComparison.Ordinal) ? [b.Name[4..]] : null));

    /// <summary>Bonfires (key = area, so choosing one opens its area on the map).</summary>
    public static IEnumerable<SearchEntry> Bonfires(IEnumerable<BonfireTier> bonfires) =>
        bonfires.Where(b => b.Name.Length > 0).Select(b => new SearchEntry(SearchKind.Bonfire, b.Name, b.Game, b.Area, b.Area));

    /// <summary>Areas of the world map (key = area).</summary>
    public static IEnumerable<SearchEntry> Areas(IEnumerable<MapPlace> places) =>
        places.Select(p => new SearchEntry(SearchKind.Area, p.Area, p.Game, "Area", p.Area));

    /// <summary>NPCs with questlines (key = their wiki title, which the Codex's NPC tab lists them by).</summary>
    public static IEnumerable<SearchEntry> Npcs(IEnumerable<Npc> npcs) =>
        npcs.Select(n => new SearchEntry(SearchKind.Npc, n.Name, n.Game, n.FirstMet is { Length: > 0 } f ? "First met: " + f : "Questline", n.WikiTitle));

    /// <summary>
    /// The games' own items and spells (key = the name, as the Codex's Lore tab searches it). Boss souls stay items; the
    /// first line of an item's effect (or "Weapon" ...) is its detail.
    /// </summary>
    public static IEnumerable<SearchEntry> Items(IEnumerable<LoreEntry> items)
    {
        foreach (var e in items)
        {
            if (string.IsNullOrWhiteSpace(e.Name) || e.Name.Contains('%') || e.Name.StartsWith('[')) continue;
            var kind = e.Category switch
            {
                ItemCategory.Spell => SearchKind.Spell,
                ItemCategory.Weapon or ItemCategory.Ammo => SearchKind.Weapon,
                ItemCategory.Armor => SearchKind.Armor,
                ItemCategory.Ring => SearchKind.Ring,
                _ => SearchKind.Item,
            };
            string detail = e.Effect is { Length: > 0 } fx ? FirstLine(fx) : GlobalSearch.KindName(kind);
            yield return new SearchEntry(kind, e.Name.Trim(), e.Game, detail, e.Name.Trim());
        }
    }

    /// <summary>The player's map pins (key = pin id).</summary>
    public static IEnumerable<SearchEntry> Pins(IEnumerable<MapPin> pins) =>
        pins.Select(p => new SearchEntry(SearchKind.Pin, p.Title, p.Game,
            $"{MapPins.KindName(p.Kind)}{(p.Area is { Length: > 0 } a ? "  ·  " + a : "")}{(p.Done ? "  ·  done" : "")}", p.Id,
            p.Area is { Length: > 0 } area ? [area + " pin", MapPins.KindName(p.Kind)] : [MapPins.KindName(p.Kind)]));

    static string FirstLine(string s)
    {
        var line = s.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() ?? "";
        return line.Length > 80 ? line[..80].TrimEnd() + "…" : line;
    }

    /// <summary>Everything that needs no game install: pages, lords, bonfires, areas and NPCs.</summary>
    public static List<SearchEntry> Basic(IEnumerable<string> pages)
    {
        var s = new List<SearchEntry>();
        s.AddRange(Pages(pages));
        var atlas = JourneyAtlas.Default;
        foreach (var g in new[] { Game.Dsr, Game.Ds2, Game.Ds3 }) s.AddRange(Bosses(atlas.Bosses(g)));
        try { s.AddRange(Bonfires(TierTable.Load().Bonfires)); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or FormatException) { }
        try { s.AddRange(Areas(WorldMap.Load())); }
        catch (Exception ex) when (ex is IOException or FormatException) { }
        try { s.AddRange(Npcs(NpcQuests.ReadNpcs(DataFiles.FindUp(Path.Combine("data", "npcs", "npcs.tsv"))))); }
        catch (IOException) { }
        return s;
    }
}

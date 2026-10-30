using System.Text.RegularExpressions;
using DSCollection.Core.Model;

namespace DSCollection.Core.Wiki;

/// <summary>What a page is about, for the Codex's filters. Guessed from the page's categories and title.</summary>
public enum WikiKind { Other, Weapon, Armor, Ring, Item, Spell, Boss, Npc, Enemy, Location, Lore, Covenant, Mechanic }

/// <summary>One article as copied from a wiki: its raw wikitext plus what is needed to credit it.</summary>
/// <param name="Game">Which game the page is about; null when it is about the series or could not be told.</param>
public sealed record WikiPage(
    string SourceId,
    string Title,
    long RevisionId,
    DateTimeOffset Timestamp,
    IReadOnlyList<string> Categories,
    string Wikitext)
{
    public Game? Game { get; init; }
    public WikiKind Kind { get; init; }
}

/// <summary>Sorts pages into games and kinds from the conventions the Dark Souls wikis use.</summary>
public static partial class WikiClassifier
{
    /// <summary>
    /// The game a page is about. Title suffixes win ("Darksign (Dark Souls III)"), then categories that name a game
    /// ("Dark Souls III: Weapons", "Dark Souls II Items"), then the source's own game. Several games, or none: null.
    /// </summary>
    public static Game? GameOf(string title, IEnumerable<string> categories, Game? sourceDefault)
    {
        if (FromText(TitleSuffix(title)) is { } fromTitle) return fromTitle;
        // Maintenance categories ("Dark Souls Wiki stubs", "Pages with broken file links") say nothing about the game.
        var games = categories.Where(c => !MaintenanceRegex().IsMatch(c)).Select(FromText).Where(g => g != null).Distinct().ToList();
        if (games.Count == 1) return games[0];
        return sourceDefault;
    }

    static string TitleSuffix(string title)
    {
        var m = SuffixRegex().Match(title);
        return m.Success ? m.Groups[1].Value : "";
    }

    /// <summary>"Dark Souls III ..." = DS3, "Dark Souls II ..." / "Scholar of the First Sin" = DS2, "Dark Souls" alone,
    /// "Remastered" or "Prepare to Die" = DS1. Longest name first so "Dark Souls III" never reads as DS1.</summary>
    static Game? FromText(string text)
    {
        if (text.Length == 0) return null;
        if (Ds3Regex().IsMatch(text)) return Game.Ds3;
        if (Ds2Regex().IsMatch(text) || text.Contains("Scholar of the First Sin", StringComparison.OrdinalIgnoreCase)) return Game.Ds2;
        if (Ds1Regex().IsMatch(text)) return Game.Dsr;
        return null;
    }

    /// <summary>The kind of page, from category words ("Weapons", "Bosses", "Non-Player Characters", ...).</summary>
    public static WikiKind KindOf(string title, IEnumerable<string> categories)
    {
        var cats = categories.Select(c => c.ToLowerInvariant()).ToList();
        bool Has(params string[] words) => cats.Any(c => words.Any(c.Contains));
        // Most specific first: a boss is also an enemy, a ring is also an item.
        if (Has("boss")) return WikiKind.Boss;
        if (Has("non-player character", "npc", "merchant", "characters")) return WikiKind.Npc;
        if (Has("ring")) return WikiKind.Ring;
        if (Has("sorcer", "pyromanc", "miracle", "hex", "spell", "magic")) return WikiKind.Spell;
        if (Has("weapon", "shield", "catalyst", "talisman", "chime", "bow", "ammunition")) return WikiKind.Weapon;
        if (Has("armor", "armour", "helm", "gauntlet", "leggings", "chest")) return WikiKind.Armor;
        if (Has("covenant")) return WikiKind.Covenant;
        if (Has("enem", "creature")) return WikiKind.Enemy;
        if (Has("location", "area", "bonfire", "region")) return WikiKind.Location;
        if (Has("item", "consumable", "key", "soul", "upgrade material", "ember")) return WikiKind.Item;
        if (Has("lore", "history", "lord", "deities", "god", "faction", "organization")) return WikiKind.Lore;
        if (Has("mechanic", "gameplay", "stat", "guide", "multiplayer")) return WikiKind.Mechanic;
        return WikiKind.Other;
    }

    /// <summary>The title without its game suffix: "Darksign (Dark Souls III)" -> "Darksign".</summary>
    public static string BaseTitle(string title)
    {
        var m = SuffixRegex().Match(title);
        return m.Success && FromText(m.Groups[1].Value) != null ? title[..m.Index].TrimEnd() : title;
    }

    public static WikiPage Classify(WikiPage page, Game? sourceDefault) => page with
    {
        Game = GameOf(page.Title, page.Categories, sourceDefault),
        Kind = KindOf(page.Title, page.Categories),
    };

    [GeneratedRegex(@"\bwiki\b|stub|pages\b|candidates|cleanup|template", RegexOptions.IgnoreCase)]
    private static partial Regex MaintenanceRegex();

    [GeneratedRegex(@"\(([^()]+)\)\s*$")]
    private static partial Regex SuffixRegex();

    [GeneratedRegex(@"\bDark Souls (III|3)\b|\bDS3\b|Ashes of Ariandel|The Ringed City", RegexOptions.IgnoreCase)]
    private static partial Regex Ds3Regex();

    [GeneratedRegex(@"\bDark Souls (II|2)\b|\bDS2\b|Crown of the (Sunken|Old Iron|Ivory) King", RegexOptions.IgnoreCase)]
    private static partial Regex Ds2Regex();

    [GeneratedRegex(@"^Dark Souls\b(?!\s+(II|2|III|3)\b)|Remastered|Prepare to Die|Artorias of the Abyss|\bDS1\b|\bDSR\b", RegexOptions.IgnoreCase)]
    private static partial Regex Ds1Regex();
}

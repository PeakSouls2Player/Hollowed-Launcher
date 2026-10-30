using DSCollection.Core.Model;
using DSCollection.Core.Planner;
using DSCollection.Launcher.Model.Items;

namespace DSCollection.Launcher.Model.Inventory;

/// <summary>One requirement of an item against the character: the stat, what the item needs, what the character has.</summary>
public sealed record RequirementRow(string Stat, int Required, int Have)
{
    public bool Met => Have >= Required;
    public int Missing => Math.Max(0, Required - Have);
}

/// <summary>An item's requirements against one character's stats. Empty (and met) when the item has none or the stats are unknown.</summary>
public sealed record RequirementCheck(IReadOnlyList<RequirementRow> Rows)
{
    public static RequirementCheck None { get; } = new([]);

    public bool Met => Rows.All(r => r.Met);

    public RequirementRow? Row(string stat) => Rows.FirstOrDefault(r => r.Stat == stat);

    /// <summary>"Needs 3 more STR, 2 more INT", or null when everything is met.</summary>
    public string? Summary
    {
        get
        {
            var short_ = Rows.Where(r => !r.Met).Select(r => r.Stat == Requirements.Slots
                ? $"{r.Required} attunement slots (you have {r.Have})"
                : $"{r.Missing} more {r.Stat}").ToList();
            return short_.Count == 0 ? null : "Needs " + string.Join(", ", short_);
        }
    }
}

/// <summary>
/// Whether a character can wield or wear an item, as the games mark it with an X: the item's own game's requirements
/// (one-handed, raw: two-handing's strength bonus is not counted) against the character's stats in that same game.
/// DS1 and DS2 check STR/DEX/INT/FTH, DS3 adds LCK; spells also need the attunement slots they take. Pure.
/// </summary>
public static class Requirements
{
    /// <summary>The pseudo-stat for a spell's attunement slots.</summary>
    public const string Slots = "SLOTS";

    static readonly string[] Ds3Stats = ["STR", "DEX", "INT", "FTH", "LCK"], OtherStats = ["STR", "DEX", "INT", "FTH"];

    /// <summary>The requirement columns a game's menus show.</summary>
    public static IReadOnlyList<string> Columns(Game game) => game == Game.Ds3 ? Ds3Stats : OtherStats;

    /// <summary>
    /// <paramref name="needs"/> against <paramref name="stats"/> (the save's names: STR, DEX…). A stat the character
    /// does not have a value for is left out rather than guessed. <paramref name="spellSlots"/> &gt; 0 with
    /// <paramref name="attunementSlots"/> adds the slots row.
    /// </summary>
    public static RequirementCheck Check(IEnumerable<(string Stat, int Needed)> needs, IEnumerable<KeyValuePair<string, int>>? stats,
        int spellSlots = 0, int? attunementSlots = null)
    {
        if (stats == null) return RequirementCheck.None;
        var have = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var (k, v) in stats) have[k] = v;
        var rows = new List<RequirementRow>();
        foreach (var (stat, needed) in needs)
            if (needed > 0 && have.TryGetValue(stat, out int value)) rows.Add(new(stat.ToUpperInvariant(), needed, value));
        if (spellSlots > 0 && attunementSlots is int slots) rows.Add(new(Slots, spellSlots, slots));
        return rows.Count == 0 ? RequirementCheck.None : new RequirementCheck(rows);
    }

    /// <summary>
    /// An item's details (read from <paramref name="game"/>'s params) against <paramref name="character"/>, which must
    /// be the character in that same game. Rings and armor without requirements come back met.
    /// </summary>
    public static RequirementCheck Check(Game game, ItemDetails? details, GameCharacter? character)
    {
        if (details == null || character == null) return RequirementCheck.None;
        int spellSlots = 0;
        int? attunement = null;
        if (details.Category == ItemCategory.Spell
            && details.Stats.FirstOrDefault(s => s.Group == "Spell" && s.Name == "Slots") is { } slots
            && character.Stats.FirstOrDefault(kv => kv.Key == "ATN") is { Key: not null } atn)
        {
            spellSlots = (int)slots.Value;
            attunement = GameRules.AttunementSlots(game, atn.Value);
        }
        return Check(details.Requirements, character.Stats, spellSlots, attunement);
    }
}

using DSCollection.Core.Migration;
using DSCollection.Core.Model;

namespace DSCollection.Core.Planner;

/// <summary>Whether a world's character already holds a planned item.</summary>
public enum Holding
{
    /// <summary>The item has no version in this game (no port or counterpart yet).</summary>
    NotInGame,
    /// <summary>No save was read for this world, so it cannot be told.</summary>
    Unknown,
    /// <summary>Carried or equipped.</summary>
    Held,
    /// <summary>In the bottomless box (DS3, DS2) rather than carried.</summary>
    Stored,
    /// <summary>Still to find in this world.</summary>
    Missing,
}

/// <summary>One planned item and, for each world, whether the character there already has its version of it.</summary>
public sealed record GatherRow(GearItem Item, PlanSlot? Slot, IReadOnlyDictionary<Game, Holding> Worlds)
{
    public bool StillToFind => Worlds.Values.Contains(Holding.Missing);
}

/// <summary>Souls the world's character holds against what the plan's levels cost there. Needed null: the cost is unknown.</summary>
public sealed record SoulBudget(long Held, long? Needed)
{
    /// <summary>Souls still to earn (0 when the character already has enough), null when the cost is unknown.</summary>
    public long? Short => Needed is long n ? Math.Max(0, n - Held) : null;
}

/// <summary>The plan's shopping list: every planned item with each world's holding, and each world's soul budget.</summary>
public sealed record GatherReport(IReadOnlyList<GatherRow> Rows, IReadOnlyDictionary<Game, SoulBudget> Souls)
{
    public int StillToFind => Rows.Count(r => r.StillToFind);
}

/// <summary>
/// Turns a <see cref="PlanReport"/> into what is still to gather: for each planned item and world, does that world's
/// character already hold the game's own version of it (by base row, so an upgraded or infused copy counts), and how
/// many of the souls the plan's levels cost are already in hand. Pure: reads only the characters given.
/// </summary>
public static class GatherList
{
    public static GatherReport For(PlanReport report, IReadOnlyDictionary<Game, GameCharacter?> characters)
    {
        var rows = new List<GatherRow>();
        var seen = new HashSet<(PlanSlot?, int)>();
        foreach (var game in BuildPlanner.Games)
        {
            if (!report.Games.TryGetValue(game, out var gr)) continue;
            foreach (var check in gr.Items)
                if (seen.Add((check.Slot, check.Item.Ds3Id))) rows.Add(Row(check, report, characters));
        }
        var souls = new Dictionary<Game, SoulBudget>();
        foreach (var (game, gr) in report.Games)
            if (characters.GetValueOrDefault(game) is { } c) souls[game] = new SoulBudget(c.Souls, gr.SoulsNeeded);
        return new GatherReport(rows, souls);
    }

    static GatherRow Row(ItemCheck check, PlanReport report, IReadOnlyDictionary<Game, GameCharacter?> characters)
    {
        var worlds = new Dictionary<Game, Holding>();
        foreach (var game in BuildPlanner.Games)
        {
            var v = check.Item.In(game);
            worlds[game] = v is not { Available: true } ? Holding.NotInGame
                : characters.GetValueOrDefault(game) is not { } c ? Holding.Unknown
                : HoldingOf(c, check.Item.Kind, v.Id);
        }
        return new GatherRow(check.Item, check.Slot, worlds);
    }

    /// <summary>Carried beats stored; an equipped id that the inventory list missed still counts as carried.</summary>
    public static Holding HoldingOf(GameCharacter c, GearKind kind, int id)
    {
        var categories = Categories(kind);
        bool stored = false;
        foreach (var it in c.Inventory)
        {
            if (!categories.Contains(it.Category) || ItemCatalog.BaseId(c.Game, it.Category, it.Id) != id) continue;
            if (!it.InStorage) return Holding.Held;
            stored = true;
        }
        if (stored) return Holding.Stored;
        if (c.Equipped is { } lo && Equipped(lo, kind).Any(e => e is int x && ItemCatalog.BaseId(c.Game, categories[0], x) == id)) return Holding.Held;
        return Holding.Missing;
    }

    /// <summary>The inventory categories a planner kind is stored under.</summary>
    public static ItemCategory[] Categories(GearKind kind) => kind switch
    {
        GearKind.Head or GearKind.Chest or GearKind.Hands or GearKind.Legs => [ItemCategory.Armor],
        GearKind.Ring => [ItemCategory.Ring],
        // DS3 keeps spells with the goods; the other readers may file them as spells.
        GearKind.Spell => [ItemCategory.Spell, ItemCategory.Goods],
        _ => [ItemCategory.Weapon],
    };

    static IEnumerable<int?> Equipped(Loadout lo, GearKind kind) => kind switch
    {
        GearKind.Head => [lo.Head],
        GearKind.Chest => [lo.Chest],
        GearKind.Hands => [lo.Hands],
        GearKind.Legs => [lo.Legs],
        GearKind.Ring => lo.Rings,
        GearKind.Spell => lo.Spells,
        _ => lo.RightHand.Concat(lo.LeftHand),
    };
}

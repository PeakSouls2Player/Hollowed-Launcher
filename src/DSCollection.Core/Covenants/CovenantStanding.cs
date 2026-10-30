using DSCollection.Core.Model;

namespace DSCollection.Core.Covenants;

/// <summary>Whether the character belongs to a covenant: now (the save says so), before (it holds what joining gives), or never seen.</summary>
public enum CovenantMembership { None, Former, Current }

/// <summary>One rank's reward and whether this character has it: the rank is reached, or a reward item is in the inventory.</summary>
public sealed record CovenantRewardState(CovenantRank Rank, bool Earned, bool Held);

/// <summary>
/// Where one character stands in one covenant. The saves keep the joined covenant but not the offerings already given (not
/// located in any of the three games), so the rank is a floor: the highest rank whose covenant-only reward is in the
/// inventory, and 0 for the joined covenant. <see cref="TokensHeld"/> counts the offering items held now, not those already
/// offered.
/// </summary>
public sealed record CovenantProgress(
    CovenantDef Covenant,
    CovenantMembership Membership,
    int? RankFloor,
    int TokensHeld,
    IReadOnlyList<CovenantRewardState> Rewards)
{
    /// <summary>The first rank above the floor (or rank 1 when nothing is known), if the covenant has one.</summary>
    public CovenantRank? NextRank => Covenant.Ranks.FirstOrDefault(r => r.Rank > (RankFloor ?? 0) && r.Required != null);

    /// <summary>Ranks still locked: above the floor and with no reward item held.</summary>
    public IEnumerable<CovenantRewardState> Locked => Rewards.Where(r => !r.Earned);
}

/// <summary>A character's covenants in one game: the joined one (null = none) and the progress in every covenant of that game.</summary>
public sealed record CovenantStanding(Game Game, int? CurrentId, CovenantDef? Current, IReadOnlyList<CovenantProgress> All)
{
    public CovenantProgress? CurrentProgress => Current == null ? null : All.FirstOrDefault(p => p.Covenant.Id == Current.Id);

    /// <summary>
    /// Builds the standing from the covenant id read from the save (<see cref="CovenantSave"/>; 0 or null = none) and the
    /// character's own inventory (carried and stored). Pure: nothing is read from or written to any save here.
    /// </summary>
    public static CovenantStanding Build(CovenantTable table, int? currentId, IReadOnlyList<InventoryItem> inventory)
    {
        var current = currentId is int id and > 0 ? table.Find(id) : null;
        var all = table.Covenants.Select(def => Progress(def, def == current, inventory)).ToList();
        return new CovenantStanding(table.Game, currentId, current, all);
    }

    static CovenantProgress Progress(CovenantDef def, bool joined, IReadOnlyList<InventoryItem> inventory)
    {
        bool Holds(CovenantRank r) => r.RewardItems.Any(item => inventory.Any(item.Matches));
        int? floor = joined ? 0 : null;
        foreach (var r in def.Ranks)
            if (r.Exclusive && Holds(r) && (floor == null || r.Rank > floor)) floor = r.Rank;
        // Holding a join reward of a covenant that is not the current one means it was joined before (or the item was found
        // elsewhere: the rank-0 rewards of DS1's covenants are only given by the covenant, DS2's seals likewise).
        var membership = joined ? CovenantMembership.Current : floor != null ? CovenantMembership.Former : CovenantMembership.None;
        int tokens = inventory.Where(i => def.OfferingItems.Any(o => o.Matches(i))).Sum(i => i.Quantity);
        var rewards = def.Ranks.Select(r =>
        {
            bool held = Holds(r);
            return new CovenantRewardState(r, (held && r.Exclusive) || (floor is int f && r.Rank <= f), held);
        }).ToList();
        return new CovenantProgress(def, membership, floor, tokens, rewards);
    }
}

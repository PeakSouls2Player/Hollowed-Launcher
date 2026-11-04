using DSCollection.Core.Model;
using DSCollection.Core.Planner;
using DSCollection.Core.Stats;
using Xunit;

namespace DSCollection.Core.Tests.Planner;

public sealed class GatherListTests
{
    static readonly Lazy<PlannerData> Data = new(() => PlannerData.Load());

    const int Greatsword = 6050000, HavelsRing = 20020;

    static GameCharacter Character(Game game, long souls, params InventoryItem[] items) => new()
    {
        Game = game, Slot = 0, Name = "Test", SoulLevel = 1, Stats = [], Souls = souls, Inventory = items,
    };

    static (PlanReport Report, GearItem Sword) Plan()
    {
        var plan = new BuildPlan { Points = LauncherPoints.Of((LauncherStat.Str, 18)) };
        plan.Gear[PlanSlot.R1] = new PlannedGear(Greatsword);
        return (new BuildPlanner(Data.Value).Evaluate(plan, LauncherPoints.Zero), Data.Value.Item(Greatsword)!);
    }

    [Fact]
    public void AnUpgradedInfusedCopy_CountsAsHeld()
    {
        var (report, _) = Plan();
        // DS3 weapon ids carry infusion * 100 + level: a Heavy Greatsword +5 is the same item.
        var ds3 = Character(Game.Ds3, 0, new InventoryItem(ItemCategory.Weapon, Greatsword + 100 + 5, 1));
        var row = Assert.Single(GatherList.For(report, new Dictionary<Game, GameCharacter?> { [Game.Ds3] = ds3 }).Rows);
        Assert.Equal(Holding.Held, row.Worlds[Game.Ds3]);
        Assert.Equal(Holding.Unknown, row.Worlds[Game.Ds2]);
    }

    [Fact]
    public void EachWorld_IsCheckedAgainstItsOwnVersion()
    {
        var (report, sword) = Plan();
        int dsrId = sword.In(Game.Dsr)!.Id;
        var chars = new Dictionary<Game, GameCharacter?>
        {
            [Game.Ds3] = Character(Game.Ds3, 0),
            // DSR's reader gives base + infusion path * 100: a crystal copy still counts.
            [Game.Dsr] = Character(Game.Dsr, 0, new InventoryItem(ItemCategory.Weapon, dsrId + 100, 1, InStorage: true)),
        };
        var row = Assert.Single(GatherList.For(report, chars).Rows);
        Assert.Equal(Holding.Missing, row.Worlds[Game.Ds3]);
        Assert.Equal(Holding.Stored, row.Worlds[Game.Dsr]);
        Assert.True(row.StillToFind);
    }

    [Fact]
    public void AnEquippedItem_CountsWhenTheListMissesIt()
    {
        var plan = new BuildPlan();
        plan.Gear[PlanSlot.Ring1] = new PlannedGear(HavelsRing);
        var report = new BuildPlanner(Data.Value).Evaluate(plan);
        var ds3 = Character(Game.Ds3, 0) with { Equipped = new Loadout([], [], null, null, null, null, [HavelsRing], []) };
        var row = Assert.Single(GatherList.For(report, new Dictionary<Game, GameCharacter?> { [Game.Ds3] = ds3 }).Rows);
        Assert.Equal(Holding.Held, row.Worlds[Game.Ds3]);
    }

    [Fact]
    public void SoulBudget_SaysHowManyAreStillToEarn()
    {
        var (report, _) = Plan();
        long needed = report.Games[Game.Ds3].SoulsNeeded!.Value;
        Assert.True(needed > 0);
        var gather = GatherList.For(report, new Dictionary<Game, GameCharacter?> { [Game.Ds3] = Character(Game.Ds3, needed - 100) });
        Assert.Equal(100, gather.Souls[Game.Ds3].Short);
        Assert.False(gather.Souls.ContainsKey(Game.Ds2));
        Assert.Equal(0, new SoulBudget(needed + 5, needed).Short);
    }
}

using DSCollection.Core.Model;
using DSCollection.Core.Planner;
using DSCollection.Core.Stats;
using Xunit;

namespace DSCollection.Core.Tests.Planner;

public sealed class PlannerTests
{
    static readonly Lazy<PlannerData> Data = new(() => PlannerData.Load());

    const int LongSword = 2010000, Greatsword = 6050000, Moonlight = 6320000, HavelsRing = 20020, SoulArrow = 1300000;

    static BuildPlanner Planner() => new(Data.Value);

    [Fact]
    public void Data_CoversTheThreeGames()
    {
        var gs = Data.Value.Item(Greatsword)!;
        Assert.Equal("Greatsword", gs.Name);
        Assert.Equal([28, 10, 0, 0, 0], gs.In(Game.Ds3)!.Requirements);
        Assert.Equal("native", gs.In(Game.Ds2)!.Via);
        Assert.Equal("native", gs.In(Game.Dsr)!.Via);
        // Each game keeps its own numbers: the Moonlight Greatsword needs INT 26 in DS3, 18 in DS2, 28 in DSR.
        var mlgs = Data.Value.Item(Moonlight)!;
        Assert.Equal(26, mlgs.In(Game.Ds3)!.Requirements[Req.Int]);
        Assert.Equal(18, mlgs.In(Game.Ds2)!.Requirements[Req.Int]);
        Assert.Equal(28, mlgs.In(Game.Dsr)!.Requirements[Req.Int]);
    }

    [Fact]
    public void Item_FindsTheBaseRowOfAnUpgradedOrInfusedId()
    {
        Assert.Equal(LongSword, Data.Value.Item(LongSword + 100 * 1 + 5)!.Ds3Id);
    }

    [Fact]
    public void Evaluate_FlagsTheGameWhereARequirementFails()
    {
        // Deprived everywhere, +18 STR +4 DEX: DS3 STR 28 meets the Greatsword; DSR STR 29 too; DS2 STR 24 does not.
        var plan = new BuildPlan { Points = LauncherPoints.Of((LauncherStat.Str, 18), (LauncherStat.Dex, 4)) };
        plan.Gear[PlanSlot.R1] = new PlannedGear(Greatsword);
        var r = Planner().Evaluate(plan);

        Assert.Empty(r.Games[Game.Ds3].Items[0].Missing);
        Assert.Empty(r.Games[Game.Dsr].Items[0].Missing);
        var miss = Assert.Single(r.Games[Game.Ds2].Items[0].Missing);
        Assert.Equal("STR", miss.Stat);
        Assert.Equal(28, miss.Needed);
        Assert.False(r.AllMet);
    }

    [Fact]
    public void TwoHanding_CountsStrengthOneAndAHalfTimes()
    {
        var plan = new BuildPlan { Points = LauncherPoints.Of((LauncherStat.Str, 9)), TwoHand = true };   // DS3 STR 19 -> 28
        plan.Gear[PlanSlot.R1] = new PlannedGear(Greatsword);
        Assert.Empty(Planner().Evaluate(plan).Games[Game.Ds3].Items[0].Missing);
        plan.TwoHand = false;
        Assert.NotEmpty(Planner().Evaluate(plan).Games[Game.Ds3].Items[0].Missing);
    }

    [Fact]
    public void MeetRequirements_RaisesOnlyWhatIsShortInEveryGame()
    {
        var plan = new BuildPlan();
        plan.Gear[PlanSlot.R1] = new PlannedGear(Moonlight);
        var planner = Planner();
        var p = planner.MeetRequirements(plan);
        plan.Points = p;
        var r = planner.Evaluate(plan);

        foreach (var g in BuildPlanner.Games) Assert.Empty(r.Games[g].Items[0].Missing);
        Assert.Equal(0, p[LauncherStat.Vgr]);
        Assert.Equal(0, p[LauncherStat.Fth]);
        // One point less in any raised stat must fail somewhere, so the result is minimal per stat.
        foreach (var s in new[] { LauncherStat.Str, LauncherStat.Dex, LauncherStat.Int })
        {
            if (p[s] == 0) continue;
            plan.Points = p.With(s, p[s] - 1);
            Assert.False(planner.Evaluate(plan).Games.Values.All(g => g.Items[0].Missing.Count == 0), $"{s} could be lower");
        }
    }

    [Fact]
    public void Load_UsesEachGamesStatAndRingRules()
    {
        var plan = new BuildPlan { Points = LauncherPoints.Of((LauncherStat.Vit, 10)) };
        plan.Gear[PlanSlot.Ring1] = new PlannedGear(HavelsRing);
        var r = Planner().Evaluate(plan);
        var ds3 = r.Games[Game.Ds3];
        // DS3 Deprived VIT 10 + 10 = 20 -> 40 + 20 = 60, x1.15 Havel's; the ring's 1.5 weight counts in DS3.
        Assert.Equal(20, ds3.Stats["VIT"]);
        Assert.Equal(Math.Round(60 * 1.15, 2), ds3.MaxLoad, 2);
        Assert.Equal(1.5, ds3.Weight, 2);
        // DSR rings weigh nothing.
        Assert.Equal(0, r.Games[Game.Dsr].Weight, 2);
    }

    [Fact]
    public void Spells_UseTheirGamesSlotsAndCasts()
    {
        var plan = new BuildPlan { Points = LauncherPoints.Of((LauncherStat.Atn, 20), (LauncherStat.Int, 5)) };
        plan.Spells.Add(SoulArrow);
        var r = Planner().Evaluate(plan);
        foreach (var g in BuildPlanner.Games)
        {
            var gr = r.Games[g];
            Assert.True(gr.SlotsAvailable >= 1);
            Assert.Equal(1, gr.SlotsUsed);
            Assert.Empty(gr.Items[0].Missing);
            Assert.True(gr.Items[0].Casts > 0);
        }
        Assert.Equal(30, r.Games[Game.Dsr].Items[0].Casts);   // DSR is flat: Soul Arrow 30 uses
    }

    [Fact]
    public void AttackRating_GrowsWithScalingStatsAndUpgrades()
    {
        var planner = Planner();
        var item = Data.Value.Item(LongSword)!;
        var v = item.In(Game.Ds3)!;
        var low = planner.Attack(Game.Ds3, item, v, new PlannedGear(LongSword, 0), Stats(Game.Ds3, 0), false)!;
        var high = planner.Attack(Game.Ds3, item, v, new PlannedGear(LongSword, 0), Stats(Game.Ds3, 30), false)!;
        var max = planner.Attack(Game.Ds3, item, v, new PlannedGear(LongSword), Stats(Game.Ds3, 30), false)!;
        Assert.True(low.Total >= 110);
        Assert.True(high.Total > low.Total);
        Assert.Equal(10, max.Upgrade);
        Assert.True(max.Total > high.Total);

        var dsr = item.In(Game.Dsr)!;
        Assert.True(planner.Attack(Game.Dsr, item, dsr, new PlannedGear(LongSword, 0), Stats(Game.Dsr, 30), false)!.Total
                    > planner.Attack(Game.Dsr, item, dsr, new PlannedGear(LongSword, 0), Stats(Game.Dsr, 0), false)!.Total);
        Assert.Null(planner.Attack(Game.Ds2, item, item.In(Game.Ds2)!, new PlannedGear(LongSword), Stats(Game.Ds2, 0), false));
    }

    static NativeStats Stats(Game g, int strDex) =>
        new(StatTranslator.ToNative(g, LauncherPoints.Of((LauncherStat.Str, strDex), (LauncherStat.Dex, strDex)), StatClassTables.Deprived(g)).Named);

    [Fact]
    public void Souls_FollowEachGamesCurve()
    {
        Assert.Equal(673, GameRules.SoulsBetween(Game.Ds3, 1, 2));
        Assert.Equal(1038, GameRules.SoulsBetween(Game.Ds3, 12, 13));
        Assert.Equal(500, GameRules.SoulsBetween(Game.Ds2, 1, 2, Data.Value));
        Assert.Equal(0, GameRules.SoulsBetween(Game.Dsr, 30, 20));
    }

    [Fact]
    public void Ds2Agility_MatchesTheFrameTable()
    {
        Assert.Equal((92, 10), GameRules.Ds2Agility(14, 6));   // stat-equivalence example A: ADP 14, ATN 6
        Assert.Equal((105, 13), GameRules.Ds2Agility(30, 10));
    }

    [Fact]
    public void Rings_BeyondDsrsTwoSlotsAreNotWorn()
    {
        var plan = new BuildPlan();
        plan.Gear[PlanSlot.Ring3] = new PlannedGear(HavelsRing);
        var r = Planner().Evaluate(plan);
        Assert.Equal(2, GameRules.RingSlots(Game.Dsr));
        Assert.DoesNotContain(r.Games[Game.Dsr].Items, i => i.Slot == PlanSlot.Ring3);
        Assert.Contains(r.Games[Game.Dsr].Notes, n => n.Contains("2 ring slots"));
        Assert.Contains(r.Games[Game.Ds3].Items, i => i.Slot == PlanSlot.Ring3);
    }

    [Fact]
    public void Spells_WithoutACatalystInHandAreFlagged()
    {
        var plan = new BuildPlan { Points = LauncherPoints.Of((LauncherStat.Atn, 20), (LauncherStat.Int, 5)) };
        plan.Spells.Add(SoulArrow);
        Assert.Contains(Planner().Evaluate(plan).Games[Game.Ds3].Notes, n => n.Contains("cannot be cast"));
        var staff = Data.Value.Gear.First(g => g.Kind == GearKind.Staff && g.In(Game.Ds3) is { Available: true } v && v.Requirements.All(x => x == 0 || x <= 10));
        plan.Gear[PlanSlot.L1] = new PlannedGear(staff.Ds3Id);
        Assert.DoesNotContain(Planner().Evaluate(plan).Games[Game.Ds3].Notes, n => n.Contains("cannot be cast"));
    }

    [Fact]
    public void Lowered_ListsStatsBelowTheCharacterNow()
    {
        var plan = new BuildPlan { Points = LauncherPoints.Of((LauncherStat.Str, 5), (LauncherStat.Dex, 20)) };
        var now = LauncherPoints.Of((LauncherStat.Str, 10), (LauncherStat.Dex, 10));
        Assert.Equal([LauncherStat.Str], Planner().Evaluate(plan, now).Lowered);
        Assert.Empty(Planner().Evaluate(plan).Lowered);
    }

    [Fact]
    public void Draft_RoundTripsAndToleratesABrokenFile()
    {
        string path = Path.Combine(Path.GetTempPath(), $"dsc-draft-{Guid.NewGuid():N}.json");
        try
        {
            var plan = new BuildPlan { Name = "Draft", Points = LauncherPoints.Of((LauncherStat.Fth, 7)) };
            plan.SaveDraft(path);
            Assert.Equal(plan.Points, BuildPlan.LoadDraft(path)!.Points);
            File.WriteAllText(path, "{ not json");
            Assert.Null(BuildPlan.LoadDraft(path));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Plans_RoundTripThroughJson()
    {
        var plan = new BuildPlan { Name = "Quality", Points = LauncherPoints.Of((LauncherStat.Str, 20)), TwoHand = true };
        plan.Gear[PlanSlot.R1] = new PlannedGear(LongSword, 10, 1);
        plan.Spells.Add(SoulArrow);
        var back = BuildPlan.FromJson(plan.ToJson());
        Assert.Equal(plan.Name, back.Name);
        Assert.Equal(plan.Points, back.Points);
        Assert.Equal(plan.Gear[PlanSlot.R1], back.Gear[PlanSlot.R1]);
        Assert.Equal(plan.Spells, back.Spells);
        Assert.True(back.TwoHand);
    }
}

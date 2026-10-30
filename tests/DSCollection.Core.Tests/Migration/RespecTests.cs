using DSCollection.Core.Migration;
using DSCollection.Core.Model;
using DSCollection.Core.Stats;
using static DSCollection.Core.Tests.Migration.TestData;

namespace DSCollection.Core.Tests.Migration;

/// <summary>Respec in the launcher (Character > Respec): same total, points moved, written on the next launch.</summary>
public class RespecTests
{
    // A DS3 Knight (VGR ATN END VIT STR DEX INT FTH LCK = 12 10 11 15 13 12 9 9 7) with 10 levels in STR and 4 in VGR.
    static GameCharacter Ds3Knight() => Character(Game.Ds3, 0, "Knight", [], stats: [16, 10, 11, 15, 23, 12, 9, 9, 7]);

    static LauncherCharacter Imported() => M.Import(Ds3Knight(), Game.Ds3, "Knight");

    static LauncherPoints Moved(LauncherPoints p, LauncherStat from, LauncherStat to, int n) => p.With(from, p[from] - n).With(to, p[to] + n);

    [Fact]
    public void A_respec_keeps_the_total_and_every_soul_level()
    {
        var ch = Imported();
        Assert.Equal(14, ch.LauncherPoints.Total);
        var to = Moved(Moved(ch.LauncherPoints, LauncherStat.Str, LauncherStat.Adp, 6), LauncherStat.Str, LauncherStat.Lck, 4);
        var plan = Respec.Preview(ch, to);
        Assert.True(plan.Ok, string.Join("; ", plan.Problems));
        Assert.True(plan.Changed);
        foreach (var g in plan.Games) Assert.Equal(g.Before.SoulLevel, g.After.SoulLevel);

        // ADP lands where each game keeps it: DS2 Adaptability itself, DS3 half VIT half END.
        var ds3 = plan.Games.Single(g => g.Game == Game.Ds3);
        Assert.True(ds3.Linked);
        Assert.Equal(15 + 3, ds3.After.Stats[StatTranslator.IndexOf(Game.Ds3, "VIT")]);
        Assert.Equal(11 + 3, ds3.After.Stats[StatTranslator.IndexOf(Game.Ds3, "END")]);
        Assert.Equal(7 + 4, ds3.After.Stats[StatTranslator.IndexOf(Game.Ds3, "LCK")]);
        var ds2 = plan.Games.Single(g => g.Game == Game.Ds2);
        Assert.False(ds2.Linked);   // not visited yet: shown as Deprived, as its first write will be
        int ds2Adp = StatTranslator.IndexOf(Game.Ds2, "ADP");
        // 6 ADP points plus 2 of LCK's 4 (DS2 LCK goes half ADP, half DEX).
        Assert.Equal(ds2.Baseline.Stats[ds2Adp] + 6 + 2, ds2.After.Stats[ds2Adp]);
    }

    [Fact]
    public void A_respec_that_leaves_points_unplaced_or_adds_points_is_refused()
    {
        var ch = Imported();
        var fewer = ch.LauncherPoints.With(LauncherStat.Str, ch.LauncherPoints[LauncherStat.Str] - 1);
        Assert.False(Respec.Preview(ch, fewer).Ok);
        Assert.Throws<MigrationRefusedException>(() => Respec.Apply(ch, fewer));
        var more = ch.LauncherPoints.With(LauncherStat.Lck, ch.LauncherPoints[LauncherStat.Lck] + 1);
        Assert.False(Respec.Preview(ch, more).Ok);
    }

    [Fact]
    public void The_respec_is_written_on_the_next_launch_and_reads_back_unchanged()
    {
        var ch = Imported();
        var slot = Ds3Knight();
        var to = Moved(ch.LauncherPoints, LauncherStat.Str, LauncherStat.Dex, 10);
        var next = Respec.Apply(ch, to);
        Assert.Equal(ch.Revision + 1, next.Revision);
        Assert.Equal(to, next.LauncherPoints);
        Assert.Equal(ch.LauncherPoints, Imported().LauncherPoints);   // the instance given is not changed

        // The slot still holds what was imported, so the stale link is written over with the new stats.
        var (plan, report) = M.Plan(next, Game.Ds3, slot.Slot, slot);
        Assert.True(report.Ok, string.Join("; ", report.Problems));
        Assert.Equal([16, 10, 11, 15, 13, 22, 9, 9, 7], plan.Stats!.ToArray());
        Assert.Equal(slot.SoulLevel, plan.SoulLevel);

        var after = AfterWrite(plan, slot);
        var back = M.ReadBackDetailed(report.Committed!, Game.Ds3, after);
        Assert.Empty(back.Problems);
        Assert.Equal(to, back.Character.LauncherPoints);
    }
}

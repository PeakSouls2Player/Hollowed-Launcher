using DSCollection.Core.Games.Ds3;

namespace DSCollection.Core.Tests.Writers;

/// <summary>DS3 max FP by Attunement (<see cref="Ds3Fp"/>) and the game save that showed DS3 keeps the saved max FP.</summary>
public class Ds3FpTests
{
    [Fact]
    public void Table_Points_And_Shape()
    {
        Assert.Equal(72, Ds3Fp.MaxFp(6));
        Assert.Equal(93, Ds3Fp.MaxFp(10));
        Assert.Equal(233, Ds3Fp.MaxFp(30));
        Assert.Equal(324, Ds3Fp.MaxFp(50));
        Assert.Equal(450, Ds3Fp.MaxFp(99));
        for (int a = 2; a <= 99; a++) Assert.True(Ds3Fp.MaxFp(a) >= Ds3Fp.MaxFp(a - 1), $"not rising at ATN {a}");
        // the costliest ported spell (Great Heal Excerpt, 195 FP) fits from ATN 26
        Assert.True(Ds3Fp.MaxFp(26) >= 195);
    }

    /// <summary>Batch test b01 (2026-11-03): the save DS3 wrote back after the run has ATN 99 and still the max FP the
    /// original Warrior had at ATN 6 (72); the game does not recompute it. Skipped where GearPort's results are absent.</summary>
    [Fact]
    public void The_Game_Kept_The_Saved_Max_Fp()
    {
        string p = Path.GetFullPath(Path.Combine(Migration.TestData.RepoRoot, "..", "GearPort", "_transfer", "batch", "results", "b01", "after-game.sl2"));
        if (!File.Exists(p)) return;
        var L = Ds3SlotLayout.Parse(Ds3SaveFile.Open(p).Slot(1)!);
        Assert.Equal(99, L.Player(Ds3SlotLayout.RelAttunement));
        Assert.Equal(72, L.Player(Ds3SlotLayout.RelMaxFp));
        Assert.Equal(72, L.Player(Ds3SlotLayout.RelBaseMaxFp));
    }
}

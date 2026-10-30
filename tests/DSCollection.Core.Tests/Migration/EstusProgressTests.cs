using DSCollection.Core.Migration;
using DSCollection.Core.Model;
using Xunit;

namespace DSCollection.Core.Tests.Migration;

public class EstusProgressTests
{
    [Fact]
    public void For_FollowsTheDecisionTable()
    {
        Assert.Equal(new GameFlask(4, 0), EstusProgress.None.For(Game.Ds3));
        Assert.Equal(new GameFlask(15, 10), new EstusProgress(11, 10).For(Game.Ds3));
        Assert.Equal(new GameFlask(1, 0), EstusProgress.None.For(Game.Ds2));
        Assert.Equal(new GameFlask(EstusProgress.Ds2MaxCharges, 5), new EstusProgress(11, 10).For(Game.Ds2));
        Assert.Equal(new GameFlask(5, 0), EstusProgress.None.For(Game.Dsr));
        Assert.Equal(new GameFlask(20, 7), new EstusProgress(11, 10).For(Game.Dsr));
        Assert.Equal(10, new EstusProgress(3, 0).For(Game.Dsr).Charges);
        Assert.Equal(15, new EstusProgress(7, 0).For(Game.Dsr).Charges);
    }

    [Fact]
    public void For_ClampsToTheDs3Totals()
    {
        Assert.Equal(new EstusProgress(11, 10).For(Game.Ds3), new EstusProgress(30, 20).For(Game.Ds3));
        Assert.Equal(EstusProgress.None.For(Game.Ds2), new EstusProgress(-3, -1).For(Game.Ds2));
    }

    [Theory]
    [InlineData(Game.Ds3)]
    [InlineData(Game.Ds2)]
    [InlineData(Game.Dsr)]
    public void From_IsTheSmallestProgressThatGivesTheFlask(Game game)
    {
        for (int s = 0; s <= EstusProgress.MaxShards; s++)
            for (int b = 0; b <= EstusProgress.MaxBones; b++)
            {
                var flask = new EstusProgress(s, b).For(game);
                var back = EstusProgress.From(game, flask);
                Assert.Equal(flask, back.For(game));
                Assert.True(back.Shards <= s && back.Bones <= b);
            }
    }

    [Fact]
    public void Max_NeverGoesDown()
    {
        Assert.Equal(new EstusProgress(5, 4), new EstusProgress(5, 1).Max(new EstusProgress(2, 4)));
    }

    [Theory]
    [InlineData(Game.Dsr, 200, 0)]
    [InlineData(Game.Dsr, 215, 7)]
    [InlineData(Game.Ds3, 151, 0)]
    [InlineData(Game.Ds3, 170, 10)]
    [InlineData(Game.Ds2, 60_155_000, 0)]
    [InlineData(Game.Ds2, 60_155_030, 3)]
    public void FlaskLevel_ReadsTheGoodsId(Game game, int id, int level) => Assert.Equal(level, EstusProgress.FlaskLevel(game, id));

    [Theory]
    [InlineData(Game.Ds3, 190)]   // Ashen Estus is not the shared flask
    [InlineData(Game.Ds3, 2141)]
    [InlineData(Game.Ds2, 60_155_005)]
    [InlineData(Game.Dsr, 216)]
    public void FlaskLevel_IgnoresOtherIds(Game game, int id) => Assert.Null(EstusProgress.FlaskLevel(game, id));
}

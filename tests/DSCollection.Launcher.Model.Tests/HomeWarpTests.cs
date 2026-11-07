using DSCollection.Core.Model;
using DSCollection.Launcher.Model.Launch;
using DSCollection.Launcher.Model.Launch.Classic;

namespace DSCollection.Launcher.Model.Tests;

/// <summary>A plain Travel to DSR warps to the save's last bonfire; nothing else does.</summary>
public class HomeWarpTests
{
    [Fact]
    public void Dsr_in_collection_play_warps_to_the_last_bonfire() =>
        Assert.Equal(1012962, HomeWarp.For(Game.Dsr, PlayMode.Collection, 1012962));

    [Fact]
    public void Classic_never_warps() => Assert.Null(HomeWarp.For(Game.Dsr, PlayMode.Classic, 1012962));

    [Theory]
    [InlineData(Game.Ds3)]
    [InlineData(Game.Ds2)]
    public void Ds3_and_ds2_load_at_their_bonfire_already(Game game) =>
        Assert.Null(HomeWarp.For(game, PlayMode.Collection, 4650));

    [Fact]
    public void No_known_last_bonfire_means_no_warp() => Assert.Null(HomeWarp.For(Game.Dsr, PlayMode.Collection, null));
}

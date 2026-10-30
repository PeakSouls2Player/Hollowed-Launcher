using DSCollection.Core.Launch;
using DSCollection.Core.Model;

namespace DSCollection.Core.Tests.ModMount;

/// <summary>
/// Round 5 (docs/round5-results.md 2.3): a kill -9 of `dsc mods unmount` after both journal copies were deleted but before
/// the empty _dsc-mount folders went left an empty tree that the Model's per-game recovery (Unmount(game, folder)) never
/// removed, so the folder was not byte-identical to vanilla. Observed on Linux with the real dsc.
/// </summary>
public sealed class Round5TidyTests : IDisposable
{
    readonly MountFixture f = new();
    public void Dispose() => f.Dispose();

    [Theory]
    [InlineData(Game.Dsr)]
    [InlineData(Game.Ds2)]
    public void A_crash_after_the_journal_was_deleted_leaves_nothing_after_the_per_game_unmount(Game game)
    {
        string folder = game == Game.Dsr ? f.DsrInstall : f.Ds2Game;
        var before = MountFixture.Snapshot(folder);
        Assert.True(f.NewMount().Mount(game, folder).Ok);
        Assert.True(f.NewMount().Unmount(game, folder).Ok);
        // What the crash left: no journal anywhere, the empty parked tree.
        Directory.CreateDirectory(Path.Combine(folder, DSCollection.Core.Launch.ModMount.StateFolderName, "parked", "param", "GameParam"));
        Directory.CreateDirectory(Path.Combine(folder, DSCollection.Core.Launch.ModMount.StateFolderName, "parked", "chr"));
        var r = f.NewMount().Unmount(game, folder);
        Assert.Equal(UnmountOutcome.NothingMounted, r.Outcome);
        Assert.Equal(before, MountFixture.Snapshot(folder));
    }

    [Fact]
    public void The_tidy_never_removes_a_parked_file_or_a_non_empty_folder()
    {
        string parked = Path.Combine(f.DsrInstall, DSCollection.Core.Launch.ModMount.StateFolderName, "parked", "param", "GameParam");
        MountFixture.Write(parked, "GameParam.parambnd.dcx", "STOCK GAMEPARAM (orphan)");
        f.NewMount().Unmount(Game.Dsr, f.DsrInstall);
        Assert.True(File.Exists(Path.Combine(parked, "GameParam.parambnd.dcx")));
        Assert.False(f.NewMount().Status(Game.Dsr, f.DsrInstall).Clean);
    }
}

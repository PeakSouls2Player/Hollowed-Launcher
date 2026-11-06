using DSCollection.Core.Launch;
using DSCollection.Launcher.Model.Pvp;

namespace DSCollection.Launcher.Model.Tests.Pvp;

public sealed class ArenaBootTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), $"dsc-arena-boot-{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, true);
    }

    static MatchPlan Plan(string matchId = "abc123") =>
        new(matchId, new Arena("ds3-high-wall", "High Wall", "", "DS3", 'M', "", "m30_00_00_00", "ds3-high-wall",
            [new ArenaSpawn(3001990, 29, -9.1f, 110, 0), new ArenaSpawn(3001991, 29, -11.8f, 87, -180)], null),
            new ArenaSpawn(3001991, 29, -11.8f, 87, -180), "host", false, 1, Loadout.Own, new LobbySettings());

    [Fact]
    public void Plan_warps_raw_to_the_spawn_and_requires_the_save_redirect()
    {
        var boot = ArenaBoot.Plan(Plan(), Path.Combine(_dir, "matches"), @"C:\arena-build\ds3-high-wall");
        Assert.Equal(3001991, boot.Boot.WarpBonfire);
        Assert.True(boot.Boot.WarpRaw);
        Assert.True(boot.Boot.OfflineConfirmed);
        Assert.Equal(Path.Combine(_dir, "matches", "abc123", ArenaBoot.Savefile), boot.SaveCopy);

        var ini = boot.Boot.ToIni();
        Assert.Contains("warp_raw = 1", ini);
        Assert.Contains($"redirect={boot.SaveCopy}", ini);
        Assert.Contains($"match={ArenaBoot.Savefile}", ini);
        Assert.Contains("required=1", ini);
    }

    [Fact]
    public void Me3_gets_the_arena_package_last_and_never_the_collection_save_name()
    {
        var boot = ArenaBoot.Plan(Plan(), _dir, @"C:\arena-build\ds3-high-wall");
        var me3 = boot.Me3(new Me3Options { ExtraPackages = [@"C:\difficulty"] });
        Assert.Equal([@"C:\difficulty", @"C:\arena-build\ds3-high-wall"], me3.ExtraPackages);
        Assert.Equal(ArenaBoot.Savefile, me3.Savefile);
        Assert.NotEqual(Me3Options.DefaultSavefile, me3.Savefile);
    }

    [Fact]
    public void A_match_id_cannot_climb_out_of_the_matches_folder()
    {
        var boot = ArenaBoot.Plan(Plan(@"..\..\evil"), Path.Combine(_dir, "matches"), "pkg");
        Assert.StartsWith(Path.Combine(_dir, "matches"), boot.MatchDir);
        Assert.DoesNotContain("..", boot.MatchDir[Path.Combine(_dir, "matches").Length..]);
    }

    [Fact]
    public void PrepareSave_copies_and_makes_a_placeholder_only_when_missing_then_cleans_it_up()
    {
        var saves = Path.Combine(_dir, "saves");
        Directory.CreateDirectory(saves);
        var source = Path.Combine(saves, "BonfireCollection.sl2");
        File.WriteAllText(source, "shared");
        var boot = ArenaBoot.Plan(Plan(), Path.Combine(_dir, "matches"), "pkg");

        var placeholder = ArenaBoot.PrepareSave(boot, source, saves);
        Assert.Equal("shared", File.ReadAllText(boot.SaveCopy));
        Assert.Equal(Path.Combine(saves, ArenaBoot.Savefile), placeholder);
        Assert.Null(ArenaBoot.PrepareSave(boot, source, saves));   // already there: not ours to remove

        ArenaBoot.CleanUp(placeholder, Path.Combine(_dir, "trash"));
        Assert.False(File.Exists(placeholder));
        Assert.Single(Directory.GetFiles(Path.Combine(_dir, "trash")));
        Assert.Equal("shared", File.ReadAllText(source));
    }

    [Fact]
    public void PackageFor_finds_the_arena_under_the_first_root_that_has_it()
    {
        var root = Path.Combine(_dir, "build");
        Directory.CreateDirectory(Path.Combine(root, "ds3-high-wall"));
        Assert.Equal(Path.Combine(root, "ds3-high-wall"), ArenaBoot.PackageFor(Plan().Arena, [Path.Combine(_dir, "none"), root]));
        Assert.Null(ArenaBoot.PackageFor(Plan().Arena, [Path.Combine(_dir, "none")]));
    }

    [Fact]
    public void A_boss_loadout_turns_possession_on_with_the_match_ticket()
    {
        var own = ArenaBoot.Plan(Plan(), _dir, "pkg");
        Assert.DoesNotContain("[boss]", own.Boot.ToIni());
        var boss = Plan() with { Loadout = new Loadout(null, "ds3:soul-of-cinder") };
        var ini = ArenaBoot.Plan(boss, _dir, "pkg").Boot.ToIni();
        Assert.Contains("[boss]", ini);
        Assert.Contains("enabled=1", ini);
        Assert.Contains($"ticket={Path.Combine(_dir, BossMatchCharacter.TicketName)}", ini);
        Assert.Contains("required=1", ini);
    }
}

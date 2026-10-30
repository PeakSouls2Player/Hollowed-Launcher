using DSCollection.Core.Model;
using DSCollection.Launcher.Model.Launch.Classic;

namespace DSCollection.Launcher.Model.Tests;

/// <summary>Home's play-mode guide: what it says a Classic launch does, on a fake game folder and save folder.</summary>
public sealed class PlayModeGuideTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("dsc-guide-").FullName;
    string GameDir => Path.Combine(_dir, "game");
    string Save => Path.Combine(_dir, "saves", "DRAKS0005.sl2");
    string Param => Path.Combine(GameDir, "GameParam.parambnd.dcx");

    public void Dispose() => Directory.Delete(_dir, true);

    ProfileSwitch Switch() => new(Path.Combine(_dir, "profiles"), _ => false);

    IReadOnlyList<ClassicEntry> Entries() =>
    [
        new("game/dinput8.dll", Path.Combine(GameDir, "dinput8.dll"), ClassicSeed.Absent),
        new("game/param/GameParam/GameParam.parambnd.dcx", Param, ClassicSeed.FromFile, [Param + ".before-spells", Param + ".before-items"]),
        new(ClassicFiles.SaveId(Game.Dsr), Save, ClassicSeed.CopyOfLive),
    ];

    static void Write(string path, string text) { Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllText(path, text); }

    [Fact]
    public void Before_the_first_classic_launch_it_names_each_file_and_where_the_stock_copy_comes_from()
    {
        Write(Param, "patched");
        Write(Param + ".before-items", "stock");
        Write(Save, "cross");

        var g = PlayModeGuide.For(Game.Dsr, Entries(), Save, Switch());

        Assert.Equal(PlayMode.Collection, g.InPlace);
        Assert.False(g.Blocked);
        Assert.Equal("Not in the game folder", g.Files[0].Now);
        Assert.Equal("Nothing to set aside", g.Files[0].InClassic);
        Assert.Contains(".before-items", g.Files[1].InClassic);
        Assert.StartsWith("First Classic launch", g.Files[2].InClassic);
    }

    [Fact]
    public void A_patched_file_without_a_stock_backup_is_marked_as_what_stops_classic()
    {
        Write(Param, "patched");
        Write(Save, "cross");

        var g = PlayModeGuide.For(Game.Dsr, Entries(), Save, Switch());

        Assert.True(g.Blocked);
        Assert.True(g.Files[1].Blocks);
        Assert.Contains("can't start in Classic", g.Status);
    }

    [Fact]
    public void While_classic_is_in_place_and_after_it_the_guide_follows_the_switch()
    {
        Write(Path.Combine(GameDir, "dinput8.dll"), "loader");
        Write(Param, "patched");
        Write(Param + ".before-spells", "stock");
        Write(Save, "cross");
        var sw = Switch();
        Assert.True(sw.ToClassic(Game.Dsr, Entries()).Ok);

        var during = PlayModeGuide.For(Game.Dsr, Entries(), Save, sw);
        Assert.Equal(PlayMode.Classic, during.InPlace);
        Assert.Contains("set up for Classic right now", during.Status);
        Assert.Equal("Set aside while Classic is in place", during.Files[0].Now);

        Assert.True(sw.ToCollection(Game.Dsr).Ok);
        var after = PlayModeGuide.For(Game.Dsr, Entries(), Save, sw);
        Assert.Equal("In the game folder", after.Files[0].Now);
        Assert.StartsWith("Classic's own save goes in", after.Files[2].InClassic);
    }

    [Fact]
    public void A_mod_save_leaves_the_games_own_save_to_classic()
    {
        var entries = Entries().Take(1).ToList();
        var g = PlayModeGuide.For(Game.Ds3, entries, Path.Combine(_dir, "BonfireCollection.sl2"), Switch());

        var save = g.Files[^1];
        Assert.Equal("Your save, DS30000.sl2", save.Name);
        Assert.Contains("BonfireCollection.sl2", save.Now);
        Assert.Contains("Classic's alone", save.InClassic);
    }
}

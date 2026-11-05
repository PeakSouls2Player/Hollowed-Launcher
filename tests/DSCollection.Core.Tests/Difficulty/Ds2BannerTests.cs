using DSCollection.Core.Difficulty;

namespace DSCollection.Core.Tests.Difficulty;

public class Ds2BannerTests
{
    const string Majula = "gamefiles/ds2/mapname/map_name_100400.tpf";

    [Fact]
    public void Picture_names_map_to_their_area_text_ids()
    {
        Assert.Equal(10040000, Ds2MapNameBanner.TextId("map_name_100400.tpf"));
        Assert.Equal(10160002, Ds2MapNameBanner.TextId("map_name_101620.tpf"));
        Assert.Equal(50350004, Ds2MapNameBanner.TextId("map_name_503540.tpf"));
        Assert.Null(Ds2MapNameBanner.TextId("ic_0009004000.tpf"));
        var names = Ds2MapNameBanner.LoadNames();
        Assert.Equal(54, names.Count);
        var text = Ds2MapNames.Load();
        Assert.True(names.Count(n => text.ContainsKey(Ds2MapNameBanner.TextId(n)!.Value)) >= 50);
    }

    [RealSaveFact(Majula)]
    public void Picture_is_redrawn_in_place_with_a_coloured_tier_line()
    {
        byte[] stock = File.ReadAllBytes(RealSaveFactAttribute.PathOf(Majula)!);
        byte[] built = Ds2MapNameBanner.Build(stock, 7, DsrMapNameBanner.LoadStrips());
        Assert.Equal(stock.Length, built.Length);
        int at = stock.AsSpan().IndexOf("DDS "u8);
        Assert.Equal(stock[..(at + 128)], built[..(at + 128)]); // TPF header and DDS header untouched
        var img = Bc3.Decode(built.AsSpan(at + 128, Bc3.Size(1024, 64)), 1024, 64);
        // Tier 7's colour (#E07AA0) in the bottom rows, and the name still in the top rows.
        int coloured = 0, top = 0;
        for (int y = 0; y < 64; y++)
        for (int x = 0; x < 1024; x++)
        {
            int o = (y * 1024 + x) * 4;
            if (img[o + 3] < 200) continue;
            if (y >= 40 && img[o] > 180 && img[o + 1] < 150) coloured++;
            if (y < 40) top++;
        }
        Assert.True(coloured > 300, $"{coloured} coloured texels");
        Assert.True(top > 300, $"{top} name texels");
    }

    [RealSaveFact(Majula)]
    public void Writer_puts_pictures_into_the_pack_and_restore_removes_them()
    {
        var dir = Directory.CreateTempSubdirectory("dsc-ds2pic-").FullName;
        try
        {
            string stockDir = Path.GetDirectoryName(RealSaveFactAttribute.PathOf(Majula)!)!;
            string pics = Path.Combine(dir, "gamedata", "menu", "tex", "icon", "mapname", "english");
            string names = Path.Combine(dir, "gamedata", "menu", "text", "english", "mapname.fmg");
            var w = new Ds2DifficultyWriter(Path.Combine(dir, "ledger"), Ds2EnemyTiers.Load(), "/nonexistent", TierTable.Load(), Ds2MapNames.Load())
            {
                PictureNames = Ds2MapNameBanner.LoadNames(),
                StockPicture = Ds2MapNameBanner.StockFrom(stockDir, null),
                Strips = DsrMapNameBanner.LoadStrips(),
                PictureDir = pics,
            };
            var log = w.Apply(new DifficultyFiles(Path.Combine(dir, "none.dcx"), names), new DifficultyRequest(DifficultyPreset.Tiered, 5, false));
            Assert.Contains("area popups with a tier line", log);
            Assert.True(File.Exists(Path.Combine(pics, "map_name_100400.tpf")));
            Assert.False(File.Exists(names)); // the pictures carry the line; the travel menu's names stay as shipped
            w.Restore();
            Assert.Empty(Directory.EnumerateFiles(pics));
        }
        finally { Directory.Delete(dir, true); }
    }

    const string IconHelp = "gamefiles/ds2/iconhelp.fmg";

    [RealSaveFact(IconHelp)]
    public void Status_help_level_title_carries_the_tier_and_nothing_else_changes()
    {
        byte[] stock = File.ReadAllBytes(RealSaveFactAttribute.PathOf(IconHelp)!);
        Assert.Equal(Ds2Fmg.Read(stock), Ds2Fmg.Read(Ds2Fmg.Write(Ds2Fmg.Read(stock)))); // same text after a round trip
        var before = Ds2Fmg.Read(stock);
        var after = Ds2Fmg.Read(Ds2DifficultyWriter.LevelHelp(stock, 4)!);
        Assert.StartsWith("Level (Tier 4)\nOverall attribute strength.", after[Ds2DifficultyWriter.LevelHelpId]);
        Assert.Equal(before.Keys, after.Keys);
        Assert.Equal(before.Count - 1, before.Count(kv => after[kv.Key] == kv.Value));
        // Rewriting with another tier replaces the suffix instead of stacking it.
        var again = Ds2Fmg.Read(Ds2DifficultyWriter.LevelHelp(Ds2Fmg.Write(after), 9)!);
        Assert.StartsWith("Level (Tier 9)\n", again[Ds2DifficultyWriter.LevelHelpId]);
    }

    [RealSaveFact(IconHelp)]
    public void Writer_adds_iconhelp_to_the_pack_and_takes_it_out_again()
    {
        string dir = Directory.CreateTempSubdirectory("ds2help").FullName;
        try
        {
            byte[] stock = File.ReadAllBytes(RealSaveFactAttribute.PathOf(IconHelp)!);
            var w = new Ds2DifficultyWriter(Path.Combine(dir, "ledger"), new Dictionary<int, int>(), dir)
            {
                IconHelpPath = Path.Combine(dir, "pack", "iconhelp.fmg"),
                StockIconHelp = () => stock,
            };
            string log = w.Apply(new DifficultyFiles(null, null), new DifficultyRequest(DifficultyPreset.Scaled, 6, false));
            Assert.Contains("status screen: Level (Tier 6)", log);
            Assert.StartsWith("Level (Tier 6)", Ds2Fmg.Read(File.ReadAllBytes(w.IconHelpPath))[Ds2DifficultyWriter.LevelHelpId]);
            Assert.Contains("iconhelp.fmg removed", w.Restore());
            Assert.False(File.Exists(w.IconHelpPath));
        }
        finally { Directory.Delete(dir, true); }
    }

    const string IngameMenu = "gamefiles/ds2/ingamemenu.fmg";

    [RealSaveFact(IngameMenu)]
    public void Player_status_title_bar_carries_the_tier()
    {
        byte[] stock = File.ReadAllBytes(RealSaveFactAttribute.PathOf(IngameMenu)!);
        var before = Ds2Fmg.Read(stock);
        var after = Ds2Fmg.Read(Ds2DifficultyWriter.StatusTitle(stock, 10)!);
        foreach (int id in Ds2DifficultyWriter.PlayerStatusIds) Assert.Equal("Player Status (Tier 10)", after[id]);
        Assert.Equal(before.Count - 3, before.Count(kv => after[kv.Key] == kv.Value));
        var again = Ds2Fmg.Read(Ds2DifficultyWriter.StatusTitle(Ds2Fmg.Write(after), 2)!);
        Assert.Equal("Player Status (Tier 2)", again[2101010]);
    }
}

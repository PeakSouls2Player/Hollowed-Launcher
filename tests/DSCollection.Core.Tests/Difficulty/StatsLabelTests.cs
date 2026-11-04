using DSCollection.Core.Difficulty;
using DSCollection.Core.Model;
using SoulsFormats;

namespace DSCollection.Core.Tests.Difficulty;

public class StatsLabelTests
{
    const string DsrMenu = "gamefiles/dsr/msg/ENGLISH/menu.msgbnd.dcx";
    const string Ds3Menu = "gamefiles/ds3/menu_dlc2.msgbnd.dcx";

    [Fact]
    public void Label_text_and_strip_round_trip()
    {
        Assert.Equal("Level (Tier 8)", StatsLabel.Text("Level", 8));
        Assert.Equal("Level", StatsLabel.Strip("Level (Tier 8)"));
        Assert.Equal("Level", StatsLabel.Strip("Level (Tier VIII)")); // written before numbers replaced numerals
        Assert.Equal("Level", StatsLabel.Strip("Level"));
    }

    static List<string> Labels(IBinder bnd, Game game) =>
        bnd.Files.Where(f => StatsLabel.IsLabelFmg(game, DifficultyWriter.EntryName(f.Name)))
            .SelectMany(f => FMG.Read(f.Bytes).Entries.Where(e => e.ID == StatsLabel.LabelId(game)).Select(e => e.Text)).ToList();

    [RealSaveFact(Ds3Menu)]
    public void Ds3_menu_text_gets_the_tier_on_the_level_label_only()
    {
        var bnd = BND4.Read(RealSaveFactAttribute.PathOf(Ds3Menu)!);
        Assert.Equal(["Level"], Labels(bnd, Game.Ds3));
        Assert.Equal(1, StatsLabel.Apply(bnd, Game.Ds3, 4, (_, t) => StatsLabel.Strip(t)));
        var back = BND4.Read(bnd.Write());
        Assert.Equal(["Level (Tier 4)"], Labels(back, Game.Ds3));
        Assert.Equal(1, StatsLabel.Apply(back, Game.Ds3, null, (_, t) => StatsLabel.Strip(t)));
        Assert.Equal(["Level"], Labels(back, Game.Ds3));
    }

    [RealSaveFact(DsrMenu)]
    public void Dsr_writer_puts_the_menu_text_into_the_mod_folder_and_takes_it_out_for_off()
    {
        string install = Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(RealSaveFactAttribute.PathOf(DsrMenu))!)!)!;
        string root = Path.Combine(Path.GetTempPath(), "dsc-dsrstats-" + Guid.NewGuid().ToString("N"));
        string ledger = Path.Combine(root, "ledger"), mod = Path.Combine(root, "out-dsr");
        string target = Path.Combine(mod, "msg", "ENGLISH", "menu.msgbnd.dcx");
        try
        {
            var w = new DsrStatsLabelWriter(ledger);
            Assert.StartsWith("status screen: Level (Tier 6)", w.Apply(install, mod, new DifficultyRequest(DifficultyPreset.Tiered, 6, false)));
            Assert.All(Labels(BND3.Read(target), Game.Dsr), l => Assert.Equal("Level (Tier 6)", l));
            Assert.Contains("already in place", w.Apply(install, mod, new DifficultyRequest(DifficultyPreset.Tiered, 6, false)));
            // A new tier rewrites from the stock text, not from the written one.
            w.Apply(install, mod, new DifficultyRequest(DifficultyPreset.Hard, 9, false));
            Assert.All(Labels(BND3.Read(target), Game.Dsr), l => Assert.Equal("Level (Tier 9)", l));

            Assert.Contains("taken out", w.Apply(install, mod, DifficultyRequest.Vanilla));
            Assert.False(File.Exists(target));

            // Someone else's menu text in the mod folder is never replaced.
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.WriteAllBytes(target, [1, 2, 3]);
            Assert.Contains("not the launcher's", w.Apply(install, mod, new DifficultyRequest(DifficultyPreset.Hard, 9, false)));
            Assert.Equal([1, 2, 3], File.ReadAllBytes(target));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }
}

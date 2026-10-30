using DSCollection.Core.Difficulty;
using DSCollection.Core.Games.Dsr;
using DSCollection.Core.Model;

namespace DSCollection.Core.Tests.Difficulty;

/// <summary>DSR lit bonfires: the 21 warp-menu bonfires as event flags 200-220 (data/difficulty/bonfires.tsv).</summary>
public class DsrBonfireTests
{
    [Fact]
    public void The_warp_bonfires_are_flags_200_to_220_once_each()
    {
        var dsr = TierTable.Load().Bonfires.Where(b => b.Game == Game.Dsr).ToList();
        Assert.Equal(21, dsr.Count);
        Assert.Equal(Enumerable.Range(200, 21), dsr.Select(b => b.LitFlag!.Value).Order());
        Assert.Equal(21, dsr.Select(b => b.Id).Distinct().Count());
        Assert.Contains(dsr, b => b.Id == 1022960 && b.LitFlag == 200 && b.Area == "Firelink Shrine");
    }

    /// <summary>
    /// Flag 200 (Firelink Shrine) and 205 (Sunlight Altar) set the way Michael's save has them; the reader turns them into
    /// the bonfire ids and leaves the others unlit. Synthetic, so it proves the flag-to-id path, not the game's layout.
    /// </summary>
    [Fact]
    public void Reader_turns_set_flags_into_lit_bonfires()
    {
        var c = new DsrSyntheticCharacter("ASH", [11, 8, 12, 13, 13, 11, 9, 9], 4, 0, 0, 0, 0, 3, 600,
            [(0x00000000, 1100000, 1)], [-1, 1100000, -1, -1, -1, -1, -1, -1, -1, -1], [16, 200, 205], WorldShift: -0x9C);
        var dir = Directory.CreateTempSubdirectory("dsr-bonfires").FullName;
        try
        {
            string p = Path.Combine(dir, "DRAKS0005.sl2");
            File.WriteAllBytes(p, DsrSyntheticSave.Build(new Dictionary<int, DsrSyntheticCharacter> { [2] = c }));
            var ash = new DsrSaveReader().Read(p).Single();
            Assert.Equal([1022960, 1012961], ash.BonfiresLit.Order().Reverse());
        }
        finally { Directory.Delete(dir, true); }
    }

    /// <summary>Michael's DSR save (data/saves, gitignored): every character that has rested anywhere has Firelink's flag.</summary>
    [RealSaveFact("DRAKS0005.sl2")]
    public void Real_save_characters_have_firelink_lit()
    {
        var all = new DsrSaveReader().Read(RealSaveFactAttribute.PathOf("DRAKS0005.sl2")!);
        Assert.Contains(all, c => c.BonfiresLit.Count > 0);
        foreach (var c in all.Where(c => c.BonfiresLit.Count > 0)) Assert.Contains(1022960, c.BonfiresLit);
    }
}

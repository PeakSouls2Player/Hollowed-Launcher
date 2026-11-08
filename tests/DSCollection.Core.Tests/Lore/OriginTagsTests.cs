using DSCollection.Core.Difficulty;
using DSCollection.Core.Lore;
using DSCollection.Core.Migration;
using DSCollection.Core.Model;
using SoulsFormats;
using static DSCollection.Core.Tests.Migration.TestData;

namespace DSCollection.Core.Tests.Lore;

/// <summary>Every item's info screen says which game it is from (OriginTags).</summary>
public class OriginTagsTests
{
    [Theory]
    // The game's own items
    [InlineData(Game.Dsr, ItemCategory.Weapon, 201000, Game.Dsr)]      // Longsword
    [InlineData(Game.Ds3, ItemCategory.Weapon, 1000000, Game.Ds3)]     // DS3's Dagger
    [InlineData(Game.Ds2, ItemCategory.Weapon, 1040000, Game.Ds2)]     // Mytha's Bent Blade
    [InlineData(Game.Dsr, ItemCategory.Goods, 999999, Game.Dsr)]       // unknown id: the game's own
    // GearPort ports (weapon infusion rows too) and armour
    [InlineData(Game.Dsr, ItemCategory.Weapon, 7006000, Game.Ds3)]     // Lothric Knight Sword in DSR
    [InlineData(Game.Dsr, ItemCategory.Weapon, 7006800, Game.Ds3)]
    [InlineData(Game.Dsr, ItemCategory.Weapon, 7500000, Game.Ds2)]     // Mytha's Bent Blade in DSR
    [InlineData(Game.Ds3, ItemCategory.Weapon, 60000000, Game.Dsr)]    // Ghost Blade in DS3
    [InlineData(Game.Dsr, ItemCategory.Armor, 8000000, Game.Ds3)]      // Fallen Knight Helm in DSR
    [InlineData(Game.Ds2, ItemCategory.Armor, 23401100, Game.Ds3)]
    // Bonfire Collection's DS2 rows in DS3, Echoes of Lordran's DS1 rows in DS2, spell ports
    [InlineData(Game.Ds3, ItemCategory.Weapon, 40000000, Game.Ds2)]    // DS2's Dagger in DS3
    [InlineData(Game.Ds3, ItemCategory.Weapon, 40020000, Game.Ds2)]
    [InlineData(Game.Ds2, ItemCategory.Spell, 31650000, Game.Dsr)]     // Magic Shield in DS2
    public void OriginOfAnItem(Game game, ItemCategory cat, int id, Game origin) =>
        Assert.Equal(origin, OriginTags.OriginOf(game, cat, id, Catalog));

    [Fact]
    public void TagIsTheFirstLineAndIdempotent()
    {
        string t = OriginTags.Tagged("A sword.\nOf knights.", Game.Dsr);
        Assert.Equal("From DS1\nA sword.\nOf knights.", t);
        Assert.Equal(t, OriginTags.Tagged(t, Game.Dsr));
        Assert.Equal("From DS3\nA sword.\nOf knights.", OriginTags.Tagged(t, Game.Ds3));
        Assert.Equal("A sword.\nOf knights.", OriginTags.Strip(t));
        Assert.Equal("From DS1 knights", OriginTags.Strip("From DS1 knights"));  // only a tag line
    }

    static BND3 DsrBinder()
    {
        var bnd = new BND3();
        FMG Fmg(params (int Id, string? Text)[] e) { var f = new FMG(FMG.FMGVersion.DarkSouls1); foreach (var (i, s) in e) f.Entries.Add(new FMG.Entry(i, s)); return f; }
        bnd.Files.Add(new BinderFile(Binder.FileFlags.Flag1, 25, @"N:\FRPG\data\Msg\Data_ENGLISH\Weapon_long_desc_.fmg",
            Fmg((201000, "Widely used straight sword."), (7006000, "Sword of the Lothric knights."), (202000, null), (203000, "no text")).Write()));
        bnd.Files.Add(new BinderFile(Binder.FileFlags.Flag1, 11, @"N:\FRPG\data\Msg\Data_ENGLISH\Weapon_name_.fmg",
            Fmg((201000, "Longsword")).Write()));
        return bnd;
    }

    [Fact]
    public void DescriptionsInABinderAreTaggedNamesAreNot()
    {
        var bnd = DsrBinder();
        Assert.Equal(2, OriginTags.Apply(bnd, Game.Dsr, Catalog));
        var lore = FMG.Read(bnd.Files.First(f => f.ID == 25).Bytes);
        Assert.Equal("From DS1\nWidely used straight sword.", lore[201000]);
        Assert.Equal("From DS3\nSword of the Lothric knights.", lore[7006000]);
        Assert.Null(lore[202000]);
        Assert.Equal("no text", lore[203000]);
        Assert.Equal("Longsword", FMG.Read(bnd.Files.First(f => f.ID == 11).Bytes)[201000]);
        Assert.Equal(0, OriginTags.Apply(bnd, Game.Dsr, Catalog));               // already in place
        Assert.Equal(2, OriginTags.Apply(bnd, Game.Dsr, Catalog, on: false));    // and off again
        Assert.Equal("Widely used straight sword.", FMG.Read(bnd.Files.First(f => f.ID == 25).Bytes)[201000]);
    }

    [Theory]
    [InlineData(Game.Dsr, 25, ItemCategory.Weapon)]
    [InlineData(Game.Dsr, 106, ItemCategory.Weapon)]
    [InlineData(Game.Dsr, 11, null)]
    [InlineData(Game.Ds3, 26, ItemCategory.Armor)]
    [InlineData(Game.Ds3, 222, ItemCategory.Weapon)]   // Ashes of Ariandel
    [InlineData(Game.Ds3, 266, ItemCategory.Spell)]    // The Ringed City
    [InlineData(Game.Ds3, 250, null)]                  // a DLC2 name FMG
    public void DescriptionFmgs(Game game, int fmg, ItemCategory? cat) => Assert.Equal(cat, OriginTags.DescriptionCategory(game, fmg));

    [Fact]
    public void FilesAreWrittenInPlaceWithOneBackup()
    {
        string dir = Path.Combine(Path.GetTempPath(), "dsc-origin-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string dsr = Path.Combine(dir, "item.msgbnd.dcx");
            File.WriteAllBytes(dsr, DsrBinder().Write());
            byte[] stock = File.ReadAllBytes(dsr);
            Assert.Contains("2 entries written", OriginTagFiles.Apply(Game.Dsr, dsr, Catalog));
            Assert.Contains("already in place", OriginTagFiles.Apply(Game.Dsr, dsr, Catalog));
            Assert.Equal(stock, File.ReadAllBytes(dsr + OriginTagFiles.BackupSuffix));
            Assert.Equal("From DS3\nSword of the Lothric knights.", FMG.Read(BND3.Read(dsr).Files.First(f => f.ID == 25).Bytes)[7006000]);

            string ds2 = Path.Combine(dir, "detailedexplanation.fmg");
            File.WriteAllBytes(ds2, Ds2Fmg.Write(new SortedDictionary<int, string?> { [1040000] = "Bent blade.", [9014000] = "Lothric sword.", [31650000] = "Magic shield." }));
            Assert.Contains("3 entries written", OriginTagFiles.Apply(Game.Ds2, ds2, Catalog));
            var back = Ds2Fmg.Read(File.ReadAllBytes(ds2));
            Assert.Equal(("From DS2\nBent blade.", "From DS3\nLothric sword.", "From DS1\nMagic shield."), (back[1040000], back[9014000], back[31650000]));
            Assert.Contains("no ", OriginTagFiles.Apply(Game.Ds3, Path.Combine(dir, "missing.dcx"), Catalog));
        }
        finally { Directory.Delete(dir, true); }
    }
}

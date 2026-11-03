using DSCollection.Core.Model;
using DSCollection.Launcher.Model;
using DSCollection.Launcher.Model.Codex;
using Xunit;

namespace DSCollection.Launcher.Model.Tests;

public class EnemyDropsTests
{
    [Fact]
    public void Reads_rows_and_keys_titles_without_game_suffix()
    {
        string path = Path.GetTempFileName();
        File.WriteAllText(path, "title\tcategory\titem\tcount\tchance\tchance_max\tcarriers\tareas\tonce\n# note\n" +
            "Hollow Soldier\tweapon\t2030000\t1\t1\t2\t66/142\tHigh Wall of Lothric\t\n" +
            "Knight Solaire\tarmor\t160000\t1\t100\t100\t1/1\t\tonce\n" +
            "Ogre\t\t60970000\t2\t15\t15\t3/3\t\t\n");
        try
        {
            var table = EnemyDrops.Load(path);
            var hollow = Assert.Single(table[EnemyDrops.Normalize("Hollow Soldier (Dark Souls III)")]);
            Assert.Equal(ItemCategory.Weapon, hollow.Category);
            Assert.Equal("1–2%", hollow.ChanceText);
            Assert.True(hollow.Some);
            Assert.Equal("High Wall of Lothric", hollow.Areas);
            var solaire = Assert.Single(table["knight solaire"]);
            Assert.True(solaire.Guaranteed && solaire.Once && !solaire.Some);
            Assert.Equal("100%", solaire.ChanceText);
            var ogre = Assert.Single(table["ogre"]);
            Assert.Null(ogre.Category);
            Assert.Equal(2, ogre.Count);
            Assert.Equal("15%", ogre.ChanceText);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Normalize_drops_punctuation_and_case() =>
        Assert.Equal("giant undead boar", EnemyDrops.Normalize("Giant Undead-Boar"));

    [Theory]
    [InlineData(0.5, 0.5, "0.5%")]
    [InlineData(1.25, 1.25, "1.25%")]
    [InlineData(33.333, 33.333, "33.3%")]
    public void Chance_text(double chance, double max, string text) =>
        Assert.Equal(text, new EnemyDrop(null, 1, 1, chance, max, 1, 1, "", false).ChanceText);

    [Fact]
    public void Shipped_tables_have_known_drops()
    {
        if (DataFiles.FindUp(Path.Combine("data", "codex", "drops-ds3.tsv")) == null) return;
        Assert.NotEmpty(EnemyDrops.For(Game.Ds3, "Lothric Knight"));
        Assert.NotEmpty(EnemyDrops.For(Game.Dsr, "Black Knight"));
        Assert.NotEmpty(EnemyDrops.For(Game.Ds2, "Hollow Soldier (Dark Souls II)"));
    }
}

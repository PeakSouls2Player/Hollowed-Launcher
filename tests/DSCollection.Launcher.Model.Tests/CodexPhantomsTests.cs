using DSCollection.Core.Model;
using DSCollection.Launcher.Model.Models;

namespace DSCollection.Launcher.Model.Tests;

public class CodexPhantomsTests
{
    static string? Table()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "data", "codex", "phantoms.tsv"))) return Path.Combine(dir.FullName, "data", "codex", "phantoms.tsv");
        return null;
    }

    [Fact]
    public void The_shipped_table_names_invaders_with_their_games_colours()
    {
        var phantoms = new CodexPhantoms(Table());
        Assert.True(phantoms.Count > 50);
        var creighton = phantoms.Find("Creighton the Wanderer", Game.Ds3);
        Assert.NotNull(creighton);
        Assert.Equal("red", creighton!.Kind);
        Assert.Equal(new Rgb(255, 0, 0), creighton.Rim);
        Assert.Equal("mad", phantoms.Find("Livid Pyromancer Dunnel", Game.Ds3)?.Kind);
        Assert.Null(phantoms.Find("Anri of Astora", Game.Ds3));
        // Same title, other game: no glow.
        Assert.Null(phantoms.Find("Creighton the Wanderer", Game.Ds2));
    }

    [Fact]
    public void Rows_with_bad_colours_are_skipped()
    {
        string path = Path.GetTempFileName();
        try
        {
            File.WriteAllLines(path, ["game\ttitle\tkind\trim\ttint\tsource", "ds3\tA\tred\t255,0\t1,2,3\tx", "ds2\tB\twhite\t1,2,3\t4,5,6\tx"]);
            var phantoms = new CodexPhantoms(path);
            Assert.Null(phantoms.Find("A", Game.Ds3));
            Assert.Equal(new Rgb(4, 5, 6), phantoms.Find("B", Game.Ds2)?.Tint);
        }
        finally { File.Delete(path); }
    }
}

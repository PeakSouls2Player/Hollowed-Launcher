using DSCollection.Core.Model;
using DSCollection.Launcher.Model.Hubs;

namespace DSCollection.Launcher.Model.Tests;

public class BonfireArtTests
{
    [Fact]
    public void Every_bonfire_has_a_shipped_picture()
    {
        var rows = File.ReadAllLines(DataFiles.FindUp(Path.Combine("data", "difficulty", "bonfires.tsv"))!)
            .Where(l => !l.StartsWith('#') && !l.StartsWith("game\t")).Select(l => l.Split('\t')).ToList();
        Assert.Equal(176, rows.Count);
        var missing = rows.Where(r => BonfireArt.PathOf(Enum.Parse<Game>(r[0], true), int.Parse(r[1])) == null)
            .Select(r => $"{r[0]} {r[1]} {r[3]}").ToList();
        Assert.Empty(missing);
    }

    [Fact]
    public void Shipped_pictures_are_jpegs()
    {
        var path = BonfireArt.PathOf(Game.Ds2, 2650)!;
        var head = File.ReadAllBytes(path)[..3];
        Assert.Equal(new byte[] { 0xFF, 0xD8, 0xFF }, head);
    }
}

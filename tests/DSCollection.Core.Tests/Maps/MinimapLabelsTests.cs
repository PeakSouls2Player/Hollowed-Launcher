using DSCollection.Core.Maps;
using DSCollection.Core.Model;

namespace DSCollection.Core.Tests.Maps;

public class MinimapLabelsTests
{
    static readonly string?[] Starts = [AppContext.BaseDirectory, Directory.GetCurrentDirectory(), SourceDir()];

    static string SourceDir([System.Runtime.CompilerServices.CallerFilePath] string path = "") => Path.GetDirectoryName(path)!;

    static string Data(params string[] parts) => MinimapLabels.FindData(Starts, parts) ?? throw new FileNotFoundException(string.Join("/", parts));

    static AtlasMap Map(string id, string name, string[] areas, float ox = 0) =>
        new(id, name, areas, id + ".png", "", 0, 0, 10, 10, 1, 0, 1) { OffsetX = ox };

    static MinimapLabels.Labels Build(Game game, AtlasMap[] maps, AtlasBonfire[] bonfires)
    {
        string g = game.ToString().ToLowerInvariant();
        var atlas = new MapAtlas(MapAtlas.CurrentVersion, game, maps[0], maps, bonfires);
        return MinimapLabels.Build(game, atlas, Data("difficulty", "bonfires.tsv"), Data("map", "bonfire-areas.tsv"),
            Data("map", $"{g}-maps.tsv"), Data("bosses", $"{g}.tsv"));
    }

    [Fact]
    public void Ds3_bonfires_are_matched_by_entity_and_boss_bonfires_show_their_area()
    {
        var labels = Build(Game.Ds3, [Map("m40_00_00_00", "Firelink Shrine & Cemetery of Ash", ["Cemetery of Ash", "Firelink Shrine", "Untended Graves"])],
            [new(4002950, "m40_00_00_00", 1, 2, 3), new(4002952, "m40_00_00_00", 4, 5, 6), new(4009999, "m40_00_00_00", 0, 0, 0)]);
        Assert.Equal(("Firelink Shrine & Cemetery of Ash", true), labels.Areas["m40_00_00_00"]);
        Assert.Equal(2, labels.Bonfires.Count);
        Assert.Equal(("Firelink Shrine", "Firelink Shrine"), (labels.Bonfires[0].Name, labels.Bonfires[0].Area));
        // 14000002 Iudex Gundyr -> 4002952: a boss, so only its area
        Assert.Equal(("", "Cemetery of Ash"), (labels.Bonfires[1].Name, labels.Bonfires[1].Area));
    }

    [Fact]
    public void Dsr_bonfires_outside_the_warp_menu_get_their_area_and_one_area_maps_use_it()
    {
        var labels = Build(Game.Dsr, [Map("m18_01_00_00", "Undead Asylum", ["Undead Asylum"]), Map("m10_01_00_00", "Undead Burg & Parish", ["Undead Burg", "Undead Parish", "Lower Undead Burg"])],
            [new(1812960, "m18_01_00_00", 3, 196, 7), new(1012961, "m10_01_00_00", 24, 9, -22), new(1212666, "m18_01_00_00", 0, 0, 0)]);
        Assert.Equal(("Undead Asylum", false), labels.Areas["m18_01_00_00"]);
        Assert.Equal(("Undead Burg & Parish", true), labels.Areas["m10_01_00_00"]);
        Assert.Equal(new MinimapLabels.Bonfire("m18_01_00_00", 3, 196, 7, "", "Undead Asylum"), labels.Bonfires[0]);
        Assert.Equal(("Sunlight Altar", "Undead Parish"), (labels.Bonfires[1].Name, labels.Bonfires[1].Area));
        Assert.Equal(2, labels.Bonfires.Count);
    }

    [Fact]
    public void Ds2_bonfires_of_maps_laid_out_apart_are_written_in_game_coordinates()
    {
        var labels = Build(Game.Ds2, [Map("m10_04_00_00", "Majula", ["Majula"]), Map("m50_36_00_00", "Brume Tower", ["Brume Tower"], ox: 2930)],
            [new(4650, "m10_04_00_00", 10, 0, 20), new(36650, "m50_36_00_00", 2940, 1, 5)]);
        Assert.Equal("Far Fire", labels.Bonfires[0].Name);
        Assert.Equal(10, labels.Bonfires[1].X);
        string text = MinimapLabels.Format(labels);
        Assert.Contains("area\tm10_04_00_00\tMajula\t0\n", text);
        Assert.Contains("bonfire\tm10_04_00_00\t10\t0\t20\tFar Fire\tMajula\n", text);
    }

    [Fact]
    public void Writes_nothing_without_an_atlas()
    {
        string dir = Path.Combine(Path.GetTempPath(), "dsc-labels-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            Assert.False(MinimapLabels.TryWrite(Game.Dsr, dir, Starts));
            Assert.False(File.Exists(Path.Combine(dir, MinimapLabels.FileName)));
        }
        finally { Directory.Delete(dir, true); }
    }
}

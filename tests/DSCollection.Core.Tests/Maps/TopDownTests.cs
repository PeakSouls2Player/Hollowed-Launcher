using DSCollection.Core.Maps;

namespace DSCollection.Core.Tests.Maps;

public class TopDownTests
{
    /// <summary>Two triangles making a flat square from (x0, z0) to (x1, z1) at height y.</summary>
    static float[] Square(float x0, float z0, float x1, float z1, float y) =>
        [x0, y, z0, x1, y, z0, x1, y, z1, x0, y, z0, x1, y, z1, x0, y, z1];

    static readonly MapGeometry House = new("test", [.. Square(0, 0, 20, 20, 0), .. Square(5, 5, 15, 15, 10)]);

    [Fact]
    public void A_roof_and_the_floor_under_it_are_separate_layers()
    {
        var td = TopDown.For([House], 1, margin: 0);
        int mid = 10 * td.Width + 10, edge = 2 * td.Width + 2;
        Assert.Equal(10, td.Heights[0][mid]);
        Assert.Equal(0, td.Heights[1][mid]);
        Assert.Equal(0, td.Heights[0][edge]);
        Assert.Equal(TopDown.Empty, td.Heights[1][edge]);
    }

    [Fact]
    public void The_minimap_ceiling_cuts_roofs_but_keeps_ground_that_rises_away()
    {
        var td = TopDown.For([House], 1, margin: 0);
        int mid = 10 * td.Width + 10, edge = 2 * td.Width + 2;
        Assert.Equal(10, td.SurfaceAt(mid));
        Assert.Equal(0, td.SurfaceAt(mid, ceiling: 3));
        Assert.Equal(0, td.SurfaceAt(edge, ceiling: -5)); // only one layer: kept even above the ceiling
    }

    [Fact]
    public void Crop_keeps_world_positions()
    {
        var td = TopDown.For([House], 0.5f, margin: 0);
        var c = td.Crop(4, 4, 16, 16);
        Assert.Equal(4, c.MinX, 0.5);
        Assert.Equal(16, c.MaxZ, 0.5);
        var p = c.ToPixel(10, 10);
        Assert.Equal(10, c.Heights[0][(int)p.Y * c.Width + (int)p.X]);
    }

    [Fact]
    public void Writes_a_png()
    {
        var td = TopDown.For([House], 1);
        string path = Path.Combine(Path.GetTempPath(), $"topdown-{Guid.NewGuid():N}.png");
        try
        {
            TopDown.WritePng(path, td.Render(), td.Width, td.Height);
            var bytes = File.ReadAllBytes(path);
            Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47 }, bytes[..4]);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Lordran_map_table_lists_every_dsr_map_once()
    {
        var path = Path.Combine(Migration.TestData.RepoRoot, "data", "map", "dsr-maps.tsv");
        var entries = MapAtlas.Entries(path);
        Assert.Equal(17, entries.Count);
        Assert.Equal(entries.Count, entries.Select(e => e.Id).Distinct().Count());
        Assert.Contains(entries, e => e.Id == "m10_02_00_00" && e.Areas.Contains("Firelink Shrine"));
    }

    [Fact]
    public void Drangleic_map_table_holds_every_ds2_tier_area_and_marks_the_dlc_apart()
    {
        var entries = MapAtlas.Entries(Path.Combine(Migration.TestData.RepoRoot, "data", "map", "ds2-maps.tsv"));
        Assert.Equal(entries.Count, entries.Select(e => e.Id).Distinct().Count());
        Assert.All(entries.Where(e => e.Id.StartsWith("m50")), e => Assert.True(e.Apart));
        Assert.False(entries.Single(e => e.Id == "m10_04_00_00").Apart);
        var areas = entries.SelectMany(e => e.Areas).ToHashSet();
        var tiers = File.ReadLines(Path.Combine(Migration.TestData.RepoRoot, "data", "difficulty", "area-tiers.tsv"))
            .Select(l => l.Split('\t')).Where(f => f.Length > 3 && f[0] == "DS2").Select(f => f[3]);
        Assert.All(tiers, a => Assert.Contains(a, areas));
    }

    [Fact]
    public void Shifted_source_moves_triangles_and_bounds()
    {
        var src = new MapSource("m", 0, 0, 10, 10, sink => sink(new(1, 2, 3), new(4, 5, 6), new(7, 8, 9))).Shift(100, -50);
        Assert.Equal(100, src.MinX);
        Assert.Equal(-40, src.MaxZ);
        Assert.Equal([101f, 2, -47, 104, 5, -44, 107, 8, -41], src.Collect().Triangles);
    }
}

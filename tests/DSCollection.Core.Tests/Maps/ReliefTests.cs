using DSCollection.Core.Maps;

namespace DSCollection.Core.Tests.Maps;

public class ReliefTests
{
    static float[] Square(float x0, float z0, float x1, float z1, float y) =>
        [x0, y, z0, x1, y, z0, x1, y, z1, x0, y, z0, x1, y, z1, x0, y, z1];

    /// <summary>A 20 m square of ground with a roof 10 m up over its middle (1 m per pixel).</summary>
    static TopDown House() => TopDown.For([new MapGeometry("test", [.. Square(0, 0, 20, 20, 0), .. Square(5, 5, 15, 15, 10)])], 1, margin: 0);

    static (byte R, byte A) At(byte[] rgba, int width, int x, int row) => (rgba[(row * width + x) * 4], rgba[(row * width + x) * 4 + 3]);

    [Fact]
    public void A_point_goes_up_the_view_with_its_height_and_comes_back()
    {
        Assert.True(Relief.Up(10, 0) > Relief.Up(0, 0));
        Assert.True(Relief.Up(0, 10) > Relief.Up(0, 0));
        Assert.Equal(37.5f, Relief.NorthOf(Relief.Up(12, 37.5f), 12), 3);
        Assert.Equal("m10_01_00_00.floor2.relief" + Relief.Version + ".png", Relief.FileFor("m10_01_00_00.floor2.png"));
    }

    [Fact]
    public void High_ground_stands_up_the_picture()
    {
        var td = House();
        int rows = Relief.Rows(td.Height, 1, 0, 10);
        var rgba = Relief.Render(td, 0, 10, 0, 10);
        Assert.Equal(td.Width * rows * 4, rgba.Length);
        // The roof's middle (flat row 10) is drawn where ground level would put flat row 6: four rows up.
        int roofRow = (int)Relief.Row(10, 10, 10, 1), groundRow = (int)Relief.Row(2, 0, 10, 1);
        Assert.True(roofRow < (int)Relief.Row(10, 0, 10, 1) - 3);
        var roof = At(rgba, td.Width, 10, roofRow);
        var ground = At(rgba, td.Width, 2, groundRow);
        Assert.Equal(255, roof.A);
        Assert.Equal(255, ground.A);
        Assert.True(roof.R > ground.R + 40, $"roof {roof.R} ground {ground.R}"); // pale heights over dark lowlands
    }

    [Fact]
    public void Ground_that_ends_falls_away_into_nothing()
    {
        var td = House();
        int rows = Relief.Rows(td.Height, 1, 0, 10);
        var rgba = Relief.Render(td, 0, 10, 0, 10);
        int last = (int)Relief.Row(19, 0, 10, 1); // the ground's southmost row
        Assert.Equal(255, At(rgba, td.Width, 2, last).A);
        byte upper = At(rgba, td.Width, 2, last + 1).A, lower = At(rgba, td.Width, 2, last + 3).A;
        Assert.InRange(upper, 1, 254);
        Assert.True(lower < upper, $"{lower} < {upper}");
        Assert.Equal(0, At(rgba, td.Width, 2, rows - 1).A);
    }

    [Fact]
    public void A_ceiling_cuts_the_roof_away()
    {
        var td = House();
        int roofRow = (int)Relief.Row(10, 10, 10, 1);
        byte whole = At(Relief.Render(td, 0, 10, 0, 10), td.Width, 10, roofRow).R;
        byte cut = At(Relief.Render(td, 0, 10, 0, 10, ceiling: 3), td.Width, 10, roofRow).R;
        Assert.True(cut < whole - 40, $"cut {cut} whole {whole}"); // the dark ground shows where the pale roof was
    }

    [Fact]
    public void A_spot_on_the_picture_finds_its_ground()
    {
        var td = House();
        // On the roof: the roof, though ground under it is drawn at the same row further north.
        Assert.Equal((10, 10f), Relief.Locate(td, 10, 10, Relief.Row(10, 10, 10, 1))!.Value);
        // The same spot with the roof cut away: the ground behind it.
        var under = Relief.Locate(td, 10, 10, Relief.Row(10, 10, 10, 1), ceiling: 3);
        Assert.NotNull(under);
        Assert.Equal(0f, under.Value.Height);
        Assert.InRange(under.Value.Py, 5, 7);
        // Open ground.
        Assert.Equal((2, 0f), Relief.Locate(td, 10, 2, Relief.Row(2, 0, 10, 1))!.Value);
        Assert.Null(Relief.Locate(td, 10, -1, 0));
    }
}

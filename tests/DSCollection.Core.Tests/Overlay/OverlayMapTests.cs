using DSCollection.Core.Model;
using DSCollection.Core.Overlay;

namespace DSCollection.Core.Tests.Overlay;

public class OverlayMapTests
{
    [Fact]
    public void Map_goes_as_one_batch_with_nodes_then_routes()
    {
        var map = new OverlayMap(Game.Ds3,
            [new("Firelink Shrine", 24, 76, 1, true, 1, 0, true), new("High Wall of Lothric", 36.5f, 60, 2, false, 0, 0, false)],
            [("Firelink Shrine", "High Wall of Lothric")]);
        var lines = OverlayProtocol.Map(map).TrimEnd('\n').Split('\n');
        Assert.Equal("map_begin\tds3", lines[0]);
        Assert.Equal("mapnode\tds3\tFirelink Shrine\t24\t76\t1\t1\t1\t0\t1", lines[1]);
        Assert.Equal("mapnode\tds3\tHigh Wall of Lothric\t36.5\t60\t2\t0\t0\t0\t0", lines[2]);
        Assert.Equal("maproute\tds3\tFirelink Shrine\tHigh Wall of Lothric", lines[3]);
        Assert.Equal("map_end\tds3", lines[^1]);
    }

    [Fact]
    public void Where_parses_with_unknown_fields_as_minus_one()
    {
        Assert.Equal(new OverlayEvent.Where(Game.Dsr, 1022960, 1002), OverlayProtocol.Parse("where\tdsr\t1022960\t1002"));
        Assert.Equal(new OverlayEvent.Where(Game.Ds3, -1, -1), OverlayProtocol.Parse("where\tds3\t-1\t"));
    }
}

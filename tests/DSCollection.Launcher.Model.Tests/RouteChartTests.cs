using DSCollection.Core.Model;
using DSCollection.Launcher.Model.Map;

namespace DSCollection.Launcher.Model.Tests;

public class RouteChartTests
{
    static RouteChart Chart(Game game)
    {
        var places = new WorldMap().Places.Where(p => p.Game == game).ToList();
        return RouteChart.Layout(places.Select(p => p.Area).ToList(),
            places.SelectMany(p => p.Routes.Select(r => new MapRoute(p.Area, r))).ToList());
    }

    [Theory]
    [InlineData(Game.Dsr)]
    [InlineData(Game.Ds2)]
    [InlineData(Game.Ds3)]
    public void Every_area_has_one_place_and_no_two_share_it(Game game)
    {
        var chart = Chart(game);
        int areas = new WorldMap().Places.Count(p => p.Game == game);
        Assert.Equal(areas, chart.Stops.Count);
        Assert.Equal(areas, chart.Stops.Select(s => (s.Column, s.Row)).Distinct().Count());
        // Each area but the starts sits one column right of the area it is reached from.
        foreach (var s in chart.Stops.Where(s => s.Parent != null))
            Assert.Equal(chart.Stop(s.Parent!)!.Column + 1, s.Column);
        Assert.Equal(chart.Stops.Count - chart.Stops.Count(s => s.Parent == null), chart.Roads.Count);
    }

    /// <summary>Branches keep to their own rows: a road's rows never overlap a sibling branch's, so roads cannot cross.</summary>
    [Theory]
    [InlineData(Game.Dsr)]
    [InlineData(Game.Ds2)]
    [InlineData(Game.Ds3)]
    public void Sibling_branches_keep_to_their_own_rows(Game game)
    {
        var chart = Chart(game);
        (float Lo, float Hi) Span(string area)
        {
            var own = chart.Stop(area)!.Row;
            var kids = chart.ChildrenOf(area).Select(k => Span(k.Area)).ToList();
            return kids.Count == 0 ? (own, own) : (Math.Min(own, kids.Min(k => k.Lo)), Math.Max(own, kids.Max(k => k.Hi)));
        }
        foreach (var s in chart.Stops)
        {
            var spans = chart.ChildrenOf(s.Area).Select(k => Span(k.Area)).OrderBy(k => k.Lo).ToList();
            for (int i = 1; i < spans.Count; i++) Assert.True(spans[i].Lo > spans[i - 1].Hi, s.Area);
        }
    }

    [Fact]
    public void Drangleic_starts_at_Things_Betwixt_with_Majula_as_the_crossroads()
    {
        var chart = Chart(Game.Ds2);
        Assert.Equal(0, chart.Stop("Things Betwixt")!.Column);
        Assert.Equal("Things Betwixt", chart.Stop("Majula")!.Parent);
        Assert.Equal(5, chart.ChildrenOf("Majula").Count());
        // The Lost Bastille hangs off the Forest (the shorter way); the boat from No-man's Wharf is the one other link.
        Assert.Equal("Forest of Fallen Giants", chart.Stop("The Lost Bastille")!.Parent);
        Assert.Contains(chart.Links, l => l.From == "No-man's Wharf" && l.To == "The Lost Bastille");
        Assert.Single(chart.Links);
    }

    [Fact]
    public void An_area_nothing_leads_to_joins_where_it_leads_or_starts_below()
    {
        var chart = RouteChart.Layout(["A", "B", "Side", "Alone"], [new("A", "B"), new("Side", "B")]);
        Assert.Equal("B", chart.Stop("Side")!.Parent);
        Assert.Null(chart.Stop("Alone")!.Parent);
        Assert.Equal(0, chart.Stop("Alone")!.Column);
        Assert.True(chart.Stop("Alone")!.Row > chart.Stop("A")!.Row);
    }
}

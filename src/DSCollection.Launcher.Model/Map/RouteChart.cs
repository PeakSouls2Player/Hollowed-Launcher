namespace DSCollection.Launcher.Model.Map;

/// <summary>One area on the road chart: its column (how many roads from the start) and its row; rows can be halves.</summary>
public sealed record ChartStop(string Area, int Column, float Row, string? Parent);

/// <summary>
/// A world's areas as a road chart, laid out from the routes alone (no hand-placed positions): the starting area on the
/// left, every area one column to the right of the area it is first reached from, each branch on its own rows, so roads
/// never cross. <see cref="Roads"/> are those first ways in; <see cref="Links"/> the few other routes (a second way into
/// an area), which the page draws faintly.
/// </summary>
public sealed record RouteChart(IReadOnlyList<ChartStop> Stops, IReadOnlyList<MapRoute> Roads, IReadOnlyList<MapRoute> Links, int Columns, int Rows)
{
    public ChartStop? Stop(string area) => Stops.FirstOrDefault(s => s.Area == area);

    public IEnumerable<ChartStop> ChildrenOf(string area) => Stops.Where(s => s.Parent == area);

    /// <summary>
    /// Lays out <paramref name="areas"/> (table order) by <paramref name="routes"/>. The start is the first area no route
    /// leads into; areas are reached breadth first, so each hangs off its shortest way in. An area no route reaches from
    /// the start hangs off an area it leads to, or starts a chart of its own underneath.
    /// </summary>
    public static RouteChart Layout(IReadOnlyList<string> areas, IReadOnlyList<MapRoute> routes)
    {
        var known = areas.ToHashSet();
        var used = routes.Where(r => known.Contains(r.From) && known.Contains(r.To) && r.From != r.To).ToList();
        var entered = used.Select(r => r.To).ToHashSet();
        var parent = new Dictionary<string, string?>();
        var children = areas.ToDictionary(a => a, _ => new List<string>());
        var roots = new List<string>();
        var queue = new Queue<string>();

        void Visit(string area, string? from)
        {
            parent[area] = from;
            if (from == null) roots.Add(area); else children[from].Add(area);
            queue.Enqueue(area);
        }

        while (parent.Count < areas.Count)
        {
            if (queue.Count == 0)
            {
                // Nothing left to walk: an area that leads into the chart joins there, else the next start.
                var joins = used.FirstOrDefault(r => !parent.ContainsKey(r.From) && parent.ContainsKey(r.To));
                if (joins != null) Visit(joins.From, joins.To);
                else Visit(areas.FirstOrDefault(a => !parent.ContainsKey(a) && !entered.Contains(a)) ?? areas.First(a => !parent.ContainsKey(a)), null);
            }
            while (queue.Count > 0)
            {
                string at = queue.Dequeue();
                foreach (var r in used.Where(r => r.From == at && !parent.ContainsKey(r.To)).ToList())
                    if (!parent.ContainsKey(r.To)) Visit(r.To, at);
            }
        }

        var column = new Dictionary<string, int>();
        var row = new Dictionary<string, float>();
        int next = 0;
        void Place(string area, int depth)
        {
            column[area] = depth;
            var kids = children[area];
            foreach (var k in kids) Place(k, depth + 1);
            row[area] = kids.Count == 0 ? next++ : (row[kids[0]] + row[kids[^1]]) / 2;
        }
        foreach (var r in roots) Place(r, 0);

        var stops = areas.Select(a => new ChartStop(a, column[a], row[a], parent[a])).ToList();
        var roads = stops.Where(s => s.Parent != null).Select(s => new MapRoute(s.Parent!, s.Area)).ToList();
        var links = new List<MapRoute>();
        foreach (var r in used)
        {
            if (parent[r.To] == r.From || parent[r.From] == r.To) continue;
            if (!links.Any(l => l.From == r.From && l.To == r.To || l.From == r.To && l.To == r.From)) links.Add(r);
        }
        return new RouteChart(stops, roads, links, stops.Count == 0 ? 0 : stops.Max(s => s.Column) + 1, next);
    }
}

using DSCollection.Core.Difficulty;
using DSCollection.Core.Model;
using DSCollection.Launcher.Model.Map;
using DSCollection.Launcher.Model.Saves;

namespace DSCollection.Launcher.Model.Tests;

public class WorldMapTests
{
    static readonly WorldMap Map = new();

    static LoadedCharacter Ds3(string[] bosses, params int[] lit) => new(new GameCharacter
    {
        Game = Game.Ds3, Slot = 0, Name = "T", SoulLevel = 20, Stats = [],
        BonfiresLit = lit, BossesDefeated = bosses,
    }, "x.sl2", null);

    /// <summary>The boss tables as the Bosses page reads them (boss_id, name, area, optional, dlc).</summary>
    static IReadOnlyList<MapBossInput> Bosses(string file)
    {
        var path = DataFiles.FindUp(Path.Combine("data", "bosses", file))!;
        var lines = File.ReadAllLines(path);
        var h = lines[0].Split('\t');
        return lines.Skip(1).Select(l => l.Split('\t')).Where(f => f.Length > 3 && f[0].Length > 0)
            .Select(f => new MapBossInput(f[Array.IndexOf(h, "boss_id")], f[Array.IndexOf(h, "name")], f[Array.IndexOf(h, "area")],
                f[Array.IndexOf(h, "optional")] == "yes", f[Array.IndexOf(h, "dlc")] == "yes")).ToList();
    }

    [Fact]
    public void Every_tier_area_has_a_place_and_routes_stay_inside_their_world()
    {
        Assert.True(Map.HasData);
        var tiers = TierTable.Load();
        foreach (var a in tiers.Areas)
            Assert.Contains(Map.Places, p => p.Game == a.Game && p.Area == a.Area);
        foreach (var p in Map.Places)
        {
            Assert.InRange(p.X, 0, 100);
            Assert.InRange(p.Y, 0, 100);
            foreach (var r in p.Routes) Assert.Contains(Map.Places, q => q.Game == p.Game && q.Area == r);
        }
    }

    [Theory]
    [InlineData(Game.Dsr, "dsr.tsv")]
    [InlineData(Game.Ds2, "ds2.tsv")]
    [InlineData(Game.Ds3, "ds3.tsv")]
    public void Every_boss_lands_on_an_area(Game game, string file)
    {
        var view = Map.Build(game, _ => null, 1, DifficultyPreset.Off, Bosses(file));
        // DS2's Dark Chasm of Old is entered from three areas, so its boss stays off the map (the page lists it apart).
        Assert.All(view.Unplaced, b => Assert.Equal(Game.Ds2, game));
        Assert.True(view.Unplaced.Count <= 1, string.Join(", ", view.Unplaced.Select(b => b.Name)));
        Assert.Equal(Bosses(file).Count, view.Nodes.Sum(n => n.Bosses.Count) + view.Unplaced.Count);
    }

    [Fact]
    public void Lit_bonfires_and_felled_bosses_mark_an_area_reached()
    {
        var c = Ds3(["vordt-of-the-boreal-valley"], 6); // High Wall of Lothric bonfire
        var view = Map.Build(Game.Ds3, g => g == Game.Ds3 ? c : null, 1, DifficultyPreset.Off, Bosses("ds3.tsv"));
        var wall = view.Node("High Wall of Lothric")!;
        Assert.True(wall.Reached);
        Assert.Equal(1, wall.LitCount);
        Assert.Contains(wall.Bosses, b => b.Name == "Vordt of the Boreal Valley" && b.Felled);
        Assert.False(view.Node("Farron Keep")!.Reached);
        Assert.Contains(view.Routes, r => r.From == "Firelink Shrine" && r.To == "High Wall of Lothric");
    }

    [Fact]
    public void Wiki_area_names_match_the_tier_table()
    {
        var view = Map.Build(Game.Ds2, _ => null, 1, DifficultyPreset.Off,
        [
            new("a", "A", "Sinner's Rise", false, false),
            new("b", "B", "King's Passage (Drangleic Castle)", false, false),
            new("c", "C", "Cave of the Dead (Shulva)", false, true),
        ]);
        Assert.Single(view.Node("Sinners' Rise")!.Bosses);
        Assert.Single(view.Node("Drangleic Castle")!.Bosses);
        Assert.Single(view.Node("Cave of the Dead")!.Bosses);
        Assert.Empty(view.Unplaced);
    }
}

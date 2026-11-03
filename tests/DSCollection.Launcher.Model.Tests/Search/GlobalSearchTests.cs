using DSCollection.Core.Model;
using DSCollection.Launcher.Model.Map;
using DSCollection.Launcher.Model.Search;

namespace DSCollection.Launcher.Model.Tests.Search;

public class GlobalSearchTests
{
    static GlobalSearch Sample() => new(
    [
        new(SearchKind.Boss, "Knight Artorias", Game.Dsr, "Royal Wood", "knight-artorias"),
        new(SearchKind.Boss, "Ornstein and Smough", Game.Dsr, "Anor Londo", "ornstein-and-smough"),
        new(SearchKind.Boss, "The Pursuer", Game.Ds2, "Forest of Fallen Giants", "the-pursuer", ["Pursuer"]),
        new(SearchKind.Item, "Havel's Ring", Game.Dsr, "Ring", "Havel's Ring"),
        new(SearchKind.Ring, "Havel's Ring", Game.Ds3, "Ring", "Havel's Ring"),
        new(SearchKind.Spell, "Soul Arrow", Game.Dsr, "Sorcery", "Soul Arrow"),
        new(SearchKind.Spell, "Great Soul Arrow", Game.Ds3, "Sorcery", "Great Soul Arrow"),
        new(SearchKind.Spell, "Soul Arrow", Game.Ds3, "Sorcery", "Soul Arrow"),
        new(SearchKind.Bonfire, "Firelink Shrine", Game.Ds3, "Firelink Shrine", "Firelink Shrine"),
        new(SearchKind.Npc, "Siegward of Catarina", Game.Ds3, "First met: Undead Settlement", "Siegward of Catarina"),
        new(SearchKind.Page, "Journey", null, "Playtime, deaths", "Journey", ["stats", "playtime", "deaths"]),
        new(SearchKind.Weapon, "Dragonslayer Greatbow", Game.Ds3, "Bow", "Dragonslayer Greatbow"),
        new(SearchKind.Area, "Belfry Sol", Game.Ds2, "Area", "Belfry Sol"),
        new(SearchKind.Area, "Smouldering Lake", Game.Ds3, "Area", "Smouldering Lake"),
    ]);

    [Fact]
    public void Typo_matches_only_when_nothing_matches_as_written()
    {
        var hits = Sample().Find("soul");
        Assert.DoesNotContain(hits, h => h.Entry.Title is "Belfry Sol" or "Smouldering Lake");
        Assert.Contains(Sample().Find("sol"), h => h.Entry.Title == "Belfry Sol");
    }

    [Fact]
    public void Whole_name_beats_partial()
    {
        var hits = Sample().Find("soul arrow");
        Assert.Equal("Soul Arrow", hits[0].Entry.Title);
        Assert.Equal("Soul Arrow", hits[1].Entry.Title);
        Assert.Equal("Great Soul Arrow", hits[2].Entry.Title);
    }

    [Fact]
    public void Apostrophes_and_case_do_not_matter()
    {
        var hits = Sample().Find("HAVELS ring");
        Assert.Equal(2, hits.Count);
        Assert.All(hits, h => Assert.Equal("Havel's Ring", h.Entry.Title));
    }

    [Fact]
    public void Typos_are_forgiven()
    {
        Assert.Equal("knight-artorias", Sample().Find("artorais")[0].Entry.Key);
        Assert.Equal("Siegward of Catarina", Sample().Find("seigward")[0].Entry.Title);
    }

    [Fact]
    public void Word_starts_match()
    {
        Assert.Equal("Dragonslayer Greatbow", Sample().Find("dragonsl great")[0].Entry.Title);
        Assert.Equal("ornstein-and-smough", Sample().Find("smoug")[0].Entry.Key);
    }

    [Fact]
    public void A_game_word_narrows_to_that_world()
    {
        var hits = Sample().Find("soul arrow ds3");
        Assert.All(hits, h => Assert.Equal(Game.Ds3, h.Entry.Game));
        Assert.Equal(2, hits.Count);
    }

    [Fact]
    public void Aliases_find_pages()
    {
        Assert.Equal("Journey", Sample().Find("stats")[0].Entry.Title);
        Assert.Equal("Journey", Sample().Find("play time")[0].Entry.Title is var t ? t : "");
    }

    [Fact]
    public void Kinds_filter()
    {
        var kinds = new HashSet<SearchKind> { SearchKind.Spell };
        Assert.All(Sample().Find("soul", kinds: kinds), h => Assert.Equal(SearchKind.Spell, h.Entry.Kind));
    }

    [Fact]
    public void Nothing_for_nonsense_or_empty()
    {
        Assert.Empty(Sample().Find("zzzzqqq"));
        Assert.Empty(Sample().Find("   "));
    }

    [Fact]
    public void Same_name_twice_in_one_world_is_one_row()
    {
        var s = new GlobalSearch();
        s.Add(new(SearchKind.Weapon, "Longsword", Game.Ds3, "", "Longsword"));
        s.Add(new(SearchKind.Weapon, "Longsword", Game.Ds3, "", "Longsword"));
        s.Add(new(SearchKind.Weapon, "Longsword", Game.Dsr, "", "Longsword"));
        Assert.Equal(2, s.Count);
    }

    [Fact]
    public void Every_launcher_page_has_words_and_a_line()
    {
        var pages = SearchSources.Pages(["Home", "Journey", "Map", "Saves"]).ToList();
        Assert.All(pages, p => Assert.NotEqual("Launcher page", p.Detail));
        var s = new GlobalSearch(pages);
        Assert.Equal("Saves", s.Find("backups")[0].Entry.Key);
        Assert.Equal("Map", s.Find("pins")[0].Entry.Key);
    }

    [Fact]
    public void The_repo_data_gives_lords_bonfires_areas_and_npcs_of_every_world()
    {
        var all = SearchSources.Basic(["Home", "Journey"]);
        foreach (var g in new[] { Game.Dsr, Game.Ds2, Game.Ds3 })
        {
            Assert.Contains(all, e => e.Kind == SearchKind.Boss && e.Game == g);
            Assert.Contains(all, e => e.Kind == SearchKind.Bonfire && e.Game == g);
            Assert.Contains(all, e => e.Kind == SearchKind.Area && e.Game == g);
            Assert.Contains(all, e => e.Kind == SearchKind.Npc && e.Game == g);
        }
        var s = new GlobalSearch(all);
        Assert.Contains(s.Find("artorias"), h => h.Entry.Kind == SearchKind.Boss && h.Entry.Game == Game.Dsr);
        Assert.Contains(s.Find("majula"), h => h.Entry.Game == Game.Ds2);
    }

    [Fact]
    public void Pins_are_found_by_note_area_and_kind()
    {
        var pins = new[]
        {
            new MapPin { Game = Game.Dsr, Kind = PinKind.ComeBack, Note = "Locked door by the drake", Area = "Undead Parish" },
            new MapPin { Game = Game.Ds3, Kind = PinKind.Secret, Note = "", Area = "Cathedral of the Deep" },
        };
        var s = new GlobalSearch(SearchSources.Pins(pins));
        Assert.Equal(pins[0].Id, s.Find("locked door")[0].Entry.Key);
        Assert.Equal(pins[1].Id, s.Find("cathedral pin")[0].Entry.Key);
        Assert.Equal("Secret", s.Find("secret")[0].Entry.Title);
    }
}

public class MapPinsTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("pins-test").FullName;
    public void Dispose() => Directory.Delete(_dir, true);
    string FilePath => Path.Combine(_dir, MapPins.FileName);

    [Fact]
    public void Pins_survive_a_reload()
    {
        var pins = new MapPins(FilePath);
        var a = pins.Put(new MapPin { Game = Game.Dsr, Kind = PinKind.ComeBack, Note = "  Come back   with a key ", Area = "Undead Burg", Map = "m10_01_00_00", X = 10.5f, Y = 2, Z = -40 });
        pins.Put(new MapPin { Game = Game.Ds3, Note = "Mimic", Area = "Irithyll Dungeon" });
        var again = new MapPins(FilePath);
        Assert.Equal(2, again.All.Count);
        var read = again.Find(a.Id)!;
        Assert.Equal("Come back with a key", read.Note);
        Assert.Equal(PinKind.ComeBack, read.Kind);
        Assert.True(read.OnRealMap);
        Assert.Equal(10.5f, read.X);
        Assert.Single(again.Of(Game.Ds3));
        Assert.Single(again.InArea(Game.Dsr, "Undead Burg"));
    }

    [Fact]
    public void Edit_done_and_remove()
    {
        var pins = new MapPins(FilePath);
        int changes = 0;
        pins.Changed += () => changes++;
        var p = pins.Put(new MapPin { Game = Game.Ds2, Note = "Ladder" });
        var q = pins.Put(new MapPin { Game = Game.Ds2, Note = "Later" });
        pins.Put(p with { Note = "Ladder down" });
        Assert.Equal(2, pins.All.Count);
        Assert.Equal("Ladder down", pins.Find(p.Id)!.Note);
        pins.SetDone(p.Id, true);
        Assert.Equal(q.Id, pins.Of(Game.Ds2)[0].Id); // open pins first
        Assert.True(pins.Remove(p.Id));
        Assert.False(pins.Remove(p.Id));
        Assert.Equal(5, changes);
        Assert.Single(new MapPins(FilePath).All);
    }

    [Fact]
    public void Notes_are_one_short_line_and_empty_notes_show_the_kind()
    {
        Assert.Equal(MapPins.MaxNote, MapPins.Clean(new string('a', 400)).Length);
        Assert.Equal("a b", MapPins.Clean("a\n\n b"));
        Assert.Equal("Danger", new MapPin { Kind = PinKind.Danger }.Title);
        Assert.All(Enum.GetValues<PinKind>(), k => Assert.NotEmpty(MapPins.QuickNotes(k)));
    }

    [Fact]
    public void A_broken_file_is_kept_aside()
    {
        File.WriteAllText(FilePath, "{ not json");
        var pins = new MapPins(FilePath);
        Assert.Empty(pins.All);
        Assert.True(File.Exists(FilePath + ".broken"));
    }
}

public class SearchHistoryTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("search-history").FullName;
    public void Dispose() => Directory.Delete(_dir, true);

    [Fact]
    public void Newest_first_no_repeats_capped_and_kept()
    {
        string path = Path.Combine(_dir, SearchHistory.FileName);
        var h = new SearchHistory(path);
        for (int i = 0; i < 12; i++) h.Remember(new SearchEntry(SearchKind.Item, $"Item {i}", Game.Ds3, "", $"Item {i}"));
        h.Remember(new SearchEntry(SearchKind.Item, "Item 5", Game.Ds3, "", "Item 5"));
        Assert.Equal(SearchHistory.Max, h.Recent.Count);
        Assert.Equal("Item 5", h.Recent[0].Title);
        Assert.Single(h.Recent, r => r.Title == "Item 5");
        var again = new SearchHistory(path);
        Assert.Equal(h.Recent.Select(r => r.Title), again.Recent.Select(r => r.Title));
        again.Forget(SearchKind.Item, "Item 5");
        Assert.DoesNotContain(new SearchHistory(path).Recent, r => r.Title == "Item 5");
    }
}

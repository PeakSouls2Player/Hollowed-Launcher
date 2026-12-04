using System.Net;
using System.Text;
using System.Text.Json;
using DSCollection.Core.Lore;
using DSCollection.Core.Model;
using DSCollection.Core.Wiki;

namespace DSCollection.Core.Tests.Wiki;

public sealed class WikitextTests
{
    [Fact]
    public void Render_GameTemplatesAndNestedTables()
    {
        Assert.StartsWith("In Scholar of the First Sin, she", Wikitext.Render("In {{SotFS|1}}, she is here.").Bbcode);
        var doc = Wikitext.Render("{| class=\"mw-collapsible\"\n! Click to see dialogue\n|-\n|\n{| class=\"article-table\"\n! Event !! Line\n|-\n| Meeting || Hello there.\n|}\n|}");
        Assert.DoesNotContain("{|", doc.Bbcode);
        Assert.Contains("Meeting  —  Hello there.", doc.Bbcode);
    }

    // The DS2 wiki's infoboxes list one picture per variant: each is its own file (The Lost Sinner had no picture).
    [Fact]
    public void Render_SplitsAListOfPictures()
    {
        var doc = Wikitext.Render("{{Enemy infobox\n| Variants = Lost Sinner, Prisoned Sinner Male\n| Images = The Lost Sinner.png, Prisoned Sinner Male.png\n| Poise = 0\n| Posture = 264\n}}\nText.");
        Assert.Equal(["The Lost Sinner.png", "Prisoned Sinner Male.png"], doc.Images);
        Assert.Equal(["Lothric, Younger Prince.png"], Wikitext.Render("{{Boss|image = Lothric, Younger Prince.png|hp = 1|souls = 2}}").Images);
    }

    [Fact]
    public void ImageNames_AreValidWindowsFileNames()
    {
        Assert.Matches(@"^Solaire of Astora-[0-9A-F]{8}\.jpg$", WikiImageNames.Safe("File:Solaire of Astora.jpg"));
        string odd = WikiImageNames.Safe("File:Dark Souls Patch 1.07 \"tumblebuff glitch\"");
        Assert.DoesNotContain(odd, c => Path.GetInvalidFileNameChars().Contains(c));
        Assert.DoesNotContain(".", odd);
    }

    [Fact]
    public void Render_KeepsColonLinksToCategories() =>
        Assert.StartsWith("[b]Anor Londo[/b] is a location in [i][url=page:Dark Souls]Dark Souls[/url][/i].",
            Wikitext.Render("'''Anor Londo''' is a [[:Category:Locations|location]] in ''[[Dark Souls]]''. [[Category:Locations]]").Bbcode);

    [Fact]
    public void Render_KeepsTheWordOfAnInlineTemplate() =>
        Assert.StartsWith("Anor Londo is a location in Dark Souls and a covenant in", Wikitext.Render("Anor Londo is a {{Term|location}} in Dark Souls and a {{Gloss|Term|covenant}} in DS3.").Bbcode);

    [Fact]
    public void Render_KeepsHeadingsListsLinksAndEmphasis()
    {
        var doc = Wikitext.Render("""
            '''Siegward''' is a knight of [[Catarina]]. He loves [[Siegbräu|ale]] and [[Onion]]s.

            == Questline ==
            * Meet him in the [[Undead Settlement (Dark Souls III)|]].
            ** Help him with the ''Fire Demon''.
            """);
        Assert.Contains("[b]Siegward[/b]", doc.Bbcode);
        Assert.Contains("[url=page:Catarina]Catarina[/url]", doc.Bbcode);
        Assert.Contains("[url=page:Siegbräu]ale[/url]", doc.Bbcode);
        Assert.Contains("[url=page:Onion]Onions[/url]", doc.Bbcode); // link trail
        Assert.Contains("[url=page:Undead Settlement (Dark Souls III)]Undead Settlement[/url]", doc.Bbcode); // pipe trick
        Assert.Contains("•  Meet him", doc.Bbcode);
        Assert.Contains("    •  Help him with the [i]Fire Demon[/i]", doc.Bbcode);
        Assert.Equal(["Questline"], doc.Sections);
        Assert.StartsWith("Siegward is a knight of Catarina", doc.Summary);
        Assert.Contains("Undead Settlement (Dark Souls III)", doc.Links);
    }

    [Fact]
    public void Render_TurnsInfoboxIntoPairsAndDropsImagesRefsAndCategories()
    {
        var doc = Wikitext.Render("""
            {{Infobox weapon
            |image = Dagger.png
            |name = Dagger
            |weight = 1.5
            |type = [[Daggers|Dagger]]
            }}
            A small [[File:Dagger.png|thumb|A [[dagger]] picture]] blade.<ref>Patch notes</ref>
            {{Stub}}
            [[Category:Dark Souls III: Weapons]]
            """);
        Assert.Contains(("Name", "Dagger"), doc.Infobox);
        Assert.Contains(("Weight", "1.5"), doc.Infobox);
        Assert.Contains(("Type", "[url=page:Daggers]Dagger[/url]"), doc.Infobox);
        Assert.DoesNotContain(doc.Infobox, kv => kv.Label == "Image");
        Assert.Equal("A small blade.", doc.Bbcode);
    }

    [Fact]
    public void Render_BossPage_NamesTabsAndEquipment()
    {
        var doc = Wikitext.Render("""
            <tabber>
            |-|Halflight =
            {{DaSIIIEnemy
            |name = Halflight, Spear of the Church
            |image = Halflight.jpg
            |hp = 3,379 <br /> 3,430
            |souls = 80,000
            }}
            |-|Argo =
            {{DaSIIIEnemy
            |name = Judicator Argo
            |image = Argo.jpg
            |hp = 3,331
            }}
            </tabber>
            The {{Japanese|'''Spear of the Church'''|教会の槍|lead=yes}} is a boss in {{DaSIIIK}}. {{PAGENAME}} again.
            {{NPC Equip
            | RH1 = Frayed Blade | RH1-upg = 5 | RH1-img = Frayed Blade.png
            | LH1 = Knight Shield (Dark Souls III){{!}}Knight Shield | LH1-upg = 10 | LH1-img = Knight Shield (DSIII).png
            | chest = Antiquated Plain Garb | chest-upg = | chest-img = Antiquated Plain Garb.png
            }}
            """, "Spear of the Church");
        Assert.Contains(("Name", "Halflight, Spear of the Church"), doc.Infobox);
        Assert.Contains(("Hp", "3,379\n3,430"), doc.Infobox);
        Assert.DoesNotContain(doc.Infobox, r => r.Value.Contains("Argo") || r.Label.Contains("Img") || r.Label.StartsWith("RH"));
        Assert.Equal("The Spear of the Church is a boss in Crown of the Ivory King. Spear of the Church again.", doc.Summary);
        var equipment = Assert.Single(doc.Infobox, r => r.Label == "Equipment").Value;
        Assert.Equal("Frayed Blade +5\nKnight Shield +10\nAntiquated Plain Garb", Wikitext.PlainText(equipment));
        Assert.Contains("[url=page:Knight Shield (Dark Souls III)]Knight Shield[/url]", equipment);
    }

    [Fact]
    public void Render_BossInfoboxNotesEditionMarksAndNamedValuesReadOnOneLine()
    {
        // The Guardian Dragon's and Ornstein and Smough's infoboxes, as the wikis have them.
        var doc = Wikitext.Render("""
            {{DaSIIEnemy
            |image      = SotFS GDragon.jpg
            |location   = [[Aldia's Keep]]<br />[[Heide's Tower of Flame]] {{SFS}}
            |hp         = 5,270<small>([[Dragon Aerie]] and boss)</small><br>1,730<small>([[Heide's Tower of Flame]])
            |drops      = '''Ornstein'''<br />(if killed last)<br />[[Leo Ring]]<br />[[Soul of Ornstein]]<br />'''Smough'''<br />(if killed last)<br />[[Soul of Smough]]
            |hp-plus    = '''Ornstein'''<br />2873/5218<br />'''Smough'''<br>4630/7166
            |souls      = [[Dragon King Greataxe]]<small><br />(if tail is severed)</small><br />[[Blighttown Key]]
            }}
            The '''Guardian Dragon''' is a boss.
            """);
        string Row(string label) => Wikitext.PlainText(doc.Infobox.Single(r => r.Label == label).Value);
        Assert.Equal("Aldia's Keep\nHeide's Tower of Flame (Scholar of the First Sin)", Row("Location"));
        Assert.Equal("5,270 (Dragon Aerie and boss)\n1,730 (Heide's Tower of Flame)", Row("Hp"));
        Assert.Equal("Ornstein (if killed last): Leo Ring, Soul of Ornstein\nSmough (if killed last): Soul of Smough", Row("Drops"));
        Assert.Equal("Ornstein: 2873/5218\nSmough: 4630/7166", Row("Hp Plus"));
        Assert.Equal("Dragon King Greataxe (if tail is severed)\nBlighttown Key", Row("Souls"));
    }

    [Fact]
    public void Render_AllBulletsPage_SummaryIsTheFirstItem() =>
        Assert.Equal("The Lost Sinner is a boss.", Wikitext.Render("== Information ==\n* The Lost Sinner is a [[boss]].\n* She wields a sword.").Summary);

    [Fact]
    public void Render_QuotesTablesAndEscapesBrackets()
    {
        var doc = Wikitext.Render("""
            {{Quote|Ring named after Havel the Rock.<br>Boosts equip load.}}

            {| class="wikitable"
            ! Name !! Effect
            |-
            | [[Havel's Ring]] || style="x" | +50% load
            |}
            Text with [brackets] & &amp; entities.
            """);
        Assert.Contains("[i][color=#d8cfbd]Ring named after Havel the Rock.\nBoosts equip load.[/color][/i]", doc.Bbcode);
        Assert.Contains("[table=2]", doc.Bbcode);
        Assert.Contains("[cell padding=6,2,6,2][url=page:Havel%27s Ring]Havel's Ring[/url][/cell][cell padding=6,2,6,2]+50% load[/cell]", doc.Bbcode);
        Assert.Equal("Havel's Ring", Wikitext.LinkedPage("Havel%27s Ring"));
        Assert.Contains("Text with [lb]brackets] & & entities.", doc.Bbcode);
    }

    [Fact]
    public void Render_ListsImagesMainFirst()
    {
        var doc = Wikitext.Render("{{Infobox NPC\n|image = [[File:Siegward_of_Catarina.png|250px]]\n|caption = Siegward.png\n|name = Siegward\n|location = here\n}}\nText [[File:Siegward armor.jpg|thumb|In armor]].\n<gallery>\nFile:Onion.webp|An onion\nSiegward.png\n</gallery>");
        Assert.Equal(["Siegward of Catarina.png", "Onion.webp", "Siegward.png", "Siegward armor.jpg"], doc.Images);
        Assert.DoesNotContain("File", doc.Bbcode);
    }

    [Fact]
    public void Render_AchievementBoxIsNotAnInfobox()
    {
        var doc = Wikitext.Render("{{Achievement\n|name = Reach Anor Londo\n|points = 25\n|icon = x.png\n|text = Arrive\n}}\nAnor Londo is a city.");
        Assert.Empty(doc.Infobox);
        Assert.Contains("Anor Londo is a city.", doc.Bbcode);
    }

    [Fact]
    public void Render_FindsPicturesOfSmallAndTabbedInfoboxes()
    {
        // Fandom's Havel's Ring: three fields, the picture as a file link.
        var havel = Wikitext.Render("{{Ring\n|image = [[File:Havel's Ring.png]]\n|found = [[Havel the Rock]] - Drop\n|effect = Boosts maximum equipment load}}\n" +
                                    "{{For|the [[Dark Souls II]] equivalent|Royal Soldier's Ring}}\n'''Havel's Ring''' is a [[Rings (Dark Souls)|ring]].");
        Assert.Equal(["Havel's Ring.png"], havel.Images);
        Assert.Contains(("Found", "Havel the Rock - Drop"), havel.Infobox.Select(i => (i.Label, Wikitext.PlainText(i.Value))));

        // Fandom's Life Ring: one infobox per upgrade in tabs, inside a floating table, the picture a bare file name.
        var life = Wikitext.Render("{|style=\"float:right\"\n|<tabber>Regular =\n{{DaSIIRing\n|name       = Life Ring\n|image      = Life Ring.png\n" +
                                   "|found      = [[Forest of Fallen Giants]] - chest\n|effect     = Raises maximum [[Health (Dark Souls II)|HP]] by 5%.\n|weight     = 0.2\n}}\n" +
                                   "|-|+1 =\n{{DaSIIRing\n|name       = Life Ring+1\n|image      = Life Ring.png\n|found      = [[Iron Keep]] - chest\n}}\n</tabber>\n|}\n" +
                                   "The '''Life Ring''' is a ring in ''[[Dark Souls II]]''.");
        Assert.Equal(["Life Ring.png"], life.Images);
        Assert.Contains(("Name", "Life Ring"), life.Infobox.Select(i => (i.Label, Wikitext.PlainText(i.Value))));
        Assert.DoesNotContain("Iron Keep", life.Bbcode);
        Assert.DoesNotContain("[table", life.Bbcode);
        Assert.StartsWith("The [b]Life Ring[/b]", life.Bbcode);
    }

    [Fact]
    public void Render_SurvivesBrokenMarkup()
    {
        var doc = Wikitext.Render("{{Unclosed | [[Link without end ''' {| |- || <div> &bogus;");
        Assert.NotNull(doc.Bbcode);
    }
}

public sealed class WikiClassifierTests
{
    [Theory]
    [InlineData("Darksign (Dark Souls III)", new string[0], Game.Ds3)]
    [InlineData("Estus Flask (Dark Souls II)", new string[0], Game.Ds2)]
    [InlineData("Havel's Ring", new[] { "Dark Souls: Rings" }, Game.Dsr)]
    [InlineData("Zweihander", new[] { "Dark Souls III: Weapons", "Dark Souls Wiki stubs" }, Game.Ds3)]
    [InlineData("Old Iron King", new[] { "Dark Souls II: Bosses", "Crown of the Old Iron King" }, Game.Ds2)]
    public void GameOf_ReadsSuffixesAndCategories(string title, string[] cats, Game expected) =>
        Assert.Equal(expected, WikiClassifier.GameOf(title, cats, null));

    [Fact]
    public void GameOf_SeveralGamesOrNoneIsNull() =>
        Assert.Null(WikiClassifier.GameOf("Patches", ["Dark Souls: Characters", "Dark Souls III: Characters"], null));

    [Fact]
    public void KindAndBaseTitle()
    {
        Assert.Equal(WikiKind.Boss, WikiClassifier.KindOf("Vordt", ["Dark Souls III: Bosses", "Dark Souls III: Enemies"]));
        Assert.Equal(WikiKind.Npc, WikiClassifier.KindOf("Siegward", ["Dark Souls III: Non-Player Characters"]));
        Assert.Equal(WikiKind.Ring, WikiClassifier.KindOf("Havel's Ring", ["Dark Souls: Rings", "Items"]));
        Assert.Equal("Darksign", WikiClassifier.BaseTitle("Darksign (Dark Souls III)"));
        Assert.Equal("Ring (band)", WikiClassifier.BaseTitle("Ring (band)"));
    }
}

public sealed class WikiImportTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "dsc-wiki-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, true);
    }

    /// <summary>A tiny MediaWiki: answers allpages, redirects and content queries from a dictionary, with paging.</summary>
    sealed class FakeWiki : HttpMessageHandler
    {
        public readonly Dictionary<string, (long Rev, string Text, string[] Cats)> Pages = new();
        public readonly List<(string, string)> Redirects = [];
        public readonly List<Dictionary<string, string>> Requests = [];
        public int RateLimitFirst;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var form = (await request.Content!.ReadAsStringAsync(ct)).Split('&')
                .Select(kv => kv.Split('=')).ToDictionary(kv => WebUtility.UrlDecode(kv[0]), kv => WebUtility.UrlDecode(kv[1]));
            Requests.Add(form);
            Assert.True(request.Headers.UserAgent.ToString().Contains("DSCollection"));
            if (RateLimitFirst-- > 0) return new HttpResponseMessage(HttpStatusCode.TooManyRequests) { Headers = { RetryAfter = new(TimeSpan.Zero) } };
            object body;
            if (form.TryGetValue("titles", out var titles))
                body = new
                {
                    query = new
                    {
                        pages = titles.Split('|').Where(Pages.ContainsKey).Select(t => new
                        {
                            title = t,
                            revisions = new[] { new { revid = Pages[t].Rev, timestamp = "2026-10-01T00:00:00Z", slots = new { main = new { content = Pages[t].Text } } } },
                            categories = Pages[t].Cats.Select(c => new { title = "Category:" + c }).ToArray(),
                        }).ToArray(),
                    },
                };
            else if (form.GetValueOrDefault("prop") == "redirects")
            {
                // Like MediaWiki: redirects=1 with an allpages generator is an error.
                Assert.False(form.ContainsKey("redirects"));
                Assert.Equal("nonredirects", form["gapfilterredir"]);
                body = new { query = new { pages = Redirects.GroupBy(r => r.Item2).Select(g => new { title = g.Key, redirects = g.Select(r => new { title = r.Item1 }).ToArray() }).ToArray() } };
            }
            else
            {
                // Two pages per "batch" so continuation is exercised.
                var all = Pages.Keys.Order(StringComparer.Ordinal).ToList();
                int from = form.TryGetValue("gapcontinue", out var c) ? all.IndexOf(c) : 0;
                var slice = all.Skip(from).Take(2).ToList();
                var pages = slice.Select(t => new { title = t, lastrevid = Pages[t].Rev }).ToArray();
                body = from + 2 < all.Count
                    ? new { query = new { pages }, @continue = (object)new { gapcontinue = all[from + 2], @continue = "gapcontinue||" } }
                    : new { query = new { pages } };
            }
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json") };
        }
    }

    [Fact]
    public async Task Import_FetchesEverythingThenOnlyChanges_AndHonoursRetryAfter()
    {
        var wiki = new FakeWiki { RateLimitFirst = 1 };
        wiki.Pages["Darksign (Dark Souls III)"] = (10, "Returns you to a bonfire.", ["Dark Souls III: Items"]);
        wiki.Pages["Estus Flask"] = (11, "Heals.", ["Dark Souls: Items"]);
        wiki.Pages["Siegward of Catarina"] = (12, "== Questline ==\n* Meet him.\n* Free him from his cell.", ["Dark Souls III: Non-Player Characters"]);
        wiki.Redirects.Add(("Siegward", "Siegward of Catarina"));
        var store = WikiStore.For(WikiSource.Fandom, _dir);
        var client = new MediaWikiClient(new HttpClient(wiki), WikiSource.Fandom, TimeSpan.Zero);

        var info = await WikiImporter.ImportAsync(WikiSource.Fandom, client, store);
        Assert.Equal(3, info.Pages);
        Assert.Equal(1, info.Redirects);
        Assert.True(info.Complete);
        Assert.Equal("CC BY-SA 3.0", info.License);

        var lib = WikiLibrary.Load(_dir, [WikiSource.Fandom]);
        var page = lib.Find("Siegward");
        Assert.NotNull(page);
        Assert.Equal(Game.Ds3, page!.Game);
        Assert.Equal(WikiKind.Npc, page.Kind);
        Assert.Equal("Darksign (Dark Souls III)", lib.Find("Darksign", Game.Ds3)!.Title);
        Assert.Contains("CC BY-SA 3.0", lib.CreditOf(page));
        Assert.Contains("https://darksouls.fandom.com/wiki/Siegward_of_Catarina?action=history", lib.CreditOf(page));

        // Second run: one page changed, one deleted -> one content request for one title.
        wiki.Pages["Estus Flask"] = (20, "Heals more.", ["Dark Souls: Items"]);
        wiki.Pages.Remove("Darksign (Dark Souls III)");
        wiki.Requests.Clear();
        info = await WikiImporter.ImportAsync(WikiSource.Fandom, client, store);
        var content = wiki.Requests.Where(r => r.ContainsKey("titles")).ToList();
        Assert.Single(content);
        Assert.Equal("Estus Flask", content[0]["titles"]);
        Assert.Equal(2, info.Pages);
        Assert.Equal("Heals more.", WikiLibrary.Load(_dir, [WikiSource.Fandom]).Find("Estus Flask")!.Wikitext);
    }

    [Fact]
    public async Task Images_DownloadOnceAndRememberMissingFiles()
    {
        var handler = new ImageWiki();
        var client = new MediaWikiClient(new HttpClient(handler), WikiSource.Fandom, TimeSpan.Zero);
        var images = new WikiImages(WikiStore.For(WikiSource.Fandom, _dir));
        Assert.Equal(1, await images.DownloadAsync(client, ["Siegward_of_Catarina.png", "Gone.png"]));
        Assert.Equal([0x89, (byte)'P'], File.ReadAllBytes(images.Cached("Siegward of Catarina.png")!)[..2]);
        Assert.Null(await images.GetAsync(client, "Gone.png"));
        int calls = handler.Calls;
        Assert.NotNull(await images.GetAsync(client, "Siegward of Catarina.png"));
        Assert.Equal(calls, handler.Calls); // cached and known-missing files ask nothing
    }

    sealed class ImageWiki : HttpMessageHandler
    {
        public int Calls;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++;
            if (request.Method == HttpMethod.Get)
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([0x89, (byte)'P', (byte)'N', (byte)'G']) };
            var form = await request.Content!.ReadAsStringAsync(ct);
            Assert.Contains("iiurlwidth", form);
            var body = new
            {
                query = new
                {
                    normalized = new[] { new { from = "File:Siegward_of_Catarina.png", to = "File:Siegward of Catarina.png" } },
                    pages = new object[]
                    {
                        new { title = "File:Siegward of Catarina.png", imageinfo = new[] { new { thumburl = "https://img.example/s.png", url = "https://img.example/full.png" } } },
                        new { title = "File:Gone.png", missing = true },
                    },
                },
            };
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json") };
        }
    }

    [Fact]
    public async Task Import_ResumesFromPendingPages()
    {
        var wiki = new FakeWiki();
        for (int i = 0; i < 5; i++) wiki.Pages[$"Page {i}"] = (i + 1, $"Text {i}", []);
        var store = WikiStore.For(WikiSource.Fandom, _dir);
        // An earlier run got as far as Page 0 and Page 1 before it was stopped.
        store.AppendPending([new WikiPage("fandom", "Page 0", 1, default, [], "Text 0"), new WikiPage("fandom", "Page 1", 2, default, [], "Text 1")]);
        File.AppendAllText(Path.Combine(store.Folder, "pending.jsonl"), "{\"cut sho");

        var client = new MediaWikiClient(new HttpClient(wiki), WikiSource.Fandom, TimeSpan.Zero);
        var info = await WikiImporter.ImportAsync(WikiSource.Fandom, client, store);
        Assert.Equal(5, info.Pages);
        var asked = wiki.Requests.Where(r => r.ContainsKey("titles")).SelectMany(r => r["titles"].Split('|')).ToList();
        Assert.DoesNotContain("Page 0", asked);
        Assert.DoesNotContain("Page 1", asked);
        Assert.False(File.Exists(Path.Combine(store.Folder, "pending.jsonl")));
    }

    [Fact]
    public void ImportDump_ReadsArticlesAndRedirects()
    {
        string xml = Path.Combine(_dir, "dump.xml");
        Directory.CreateDirectory(_dir);
        File.WriteAllText(xml, """
            <mediawiki xmlns="http://www.mediawiki.org/xml/export-0.11/">
              <page><title>Solaire of Astora</title><ns>0</ns><id>5</id>
                <revision><id>777</id><timestamp>2026-01-02T03:04:05Z</timestamp><contributor><username>A</username><id>9</id></contributor>
                <text bytes="10">Praise the sun. [[Category:Dark Souls: Characters]]</text></revision></page>
              <page><title>Solaire</title><ns>0</ns><id>6</id><redirect title="Solaire of Astora" />
                <revision><id>778</id><text>#REDIRECT [[Solaire of Astora]]</text></revision></page>
              <page><title>Template:Infobox</title><ns>10</ns><id>7</id><revision><id>779</id><text>x</text></revision></page>
            </mediawiki>
            """);
        var store = WikiStore.For(WikiSource.Fandom, _dir);
        var info = WikiImporter.ImportDump(WikiSource.Fandom, xml, store);
        Assert.Equal(1, info.Pages);
        var lib = WikiLibrary.Load(_dir, [WikiSource.Fandom]);
        var page = lib.Find("Solaire")!;
        Assert.Equal(777, page.RevisionId);
        Assert.Equal(Game.Dsr, page.Game);
        Assert.Equal(WikiKind.Npc, page.Kind);
    }
}

public sealed class LoreTests
{
    static GameCharacter Character(Game game, params InventoryItem[] items) => new()
    {
        Game = game, Slot = 0, Name = "Test", SoulLevel = 1, Stats = [], Inventory = items,
    };

    static readonly LoreEntry[] Entries =
    [
        new(Game.Ds3, ItemCategory.Weapon, 2240000, "Onyx Blade", null, "Elfriede's sword.", [2240000, 2240100]),
        new(Game.Ds3, ItemCategory.Goods, 744, "Soul of Sister Friede", "One of the twisted souls", "Soul of Sister Friede.", [744]),
        new(Game.Ds3, ItemCategory.Ring, 20023, "Havel's Ring+3", null, "A ring for warriors.", [20023]),
        new(Game.Dsr, ItemCategory.Ring, 100, "Havel's Ring", null, "Named after Havel the Rock.", [100]),
        new(Game.Dsr, ItemCategory.Weapon, 100000, "Dagger", null, "A small dagger.", [100000, 100100]),
    ];

    [Fact]
    public void Unlocked_FromInventoryWithUpgradesAndInfusions_AndFromFelledBosses()
    {
        var codex = new LoreCodex(Entries,
            [Character(Game.Ds3, new InventoryItem(ItemCategory.Weapon, 2240103, 1)), Character(Game.Dsr, new InventoryItem(ItemCategory.Weapon, 100105, 1))],
            [new CodexBoss(Game.Ds3, "sister-friede", "Sister Friede", "Painted World of Ariandel", Felled: true)]);
        Assert.True(codex.IsUnlocked(Entries[0])); // Heavy Onyx Blade+3
        Assert.True(codex.IsUnlocked(Entries[4])); // Crystal Dagger+5
        Assert.True(codex.IsUnlocked(Entries[1])); // boss felled
        Assert.False(codex.IsUnlocked(Entries[3]));
        Assert.Same(Entries[1], codex.Bosses.Single().Soul);
        Assert.Equal(3, codex.UnlockedCount());
    }

    [Fact]
    public void Counterparts_MatchNamesAcrossGames() =>
        Assert.Equal([Entries[3]], new LoreCodex(Entries, [], []).Counterparts(Entries[2]));

    [Fact]
    public void Tidy_KeepsFieldLinesApart() =>
        Assert.Equal("Weapon type: Great Hammer\nAttack type: Strike\n\nA hammer of the demons.",
            GameText.Tidy("Weapon type: Great Hammer\nAttack type: Strike\n\nA hammer of\nthe demons."));

    [Fact]
    public void PictureNames_SpellOutAndDropLevelsAndInfusions() =>
        Assert.Equal(["Crys. Barbed Str. Sword", "Crystal Barbed Straight Sword", "Barbed Straight Sword"],
            WikiLibrary.NameVariants("Crys. Barbed Str. Sword"));

    [Fact]
    public void Tidy_JoinsWrappedLines() =>
        Assert.Equal("Ring named after Havel the Rock.\n\nBoosts load.", GameText.Tidy(" \nRing named after\nHavel the Rock.\n\nBoosts load."));

    static readonly string Uploads = "/mnt/user-data/uploads";

    /// <summary>Runs against real game text when it is on this machine (never committed: it is FromSoftware's).</summary>
    [Fact]
    public void RealGameText_WhenAvailable()
    {
        string dsr = Path.Combine(Uploads, "DARK SOULS REMASTERED", "msg", "ENGLISH", "item.msgbnd.dcx");
        string ds3 = Path.Combine(Uploads, "Modding", "BonfireCollection", "data", "ds3", "msg", "engus", "item_dlc2.msgbnd.dcx");
        string ds2 = Path.Combine(Uploads, "Modding", "BonfireCollection", "data", "ds2", "menu", "text", "english");
        if (!File.Exists(dsr) || !File.Exists(ds3) || !Directory.Exists(ds2)) return;

        var dsrText = GameText.ReadDsr(dsr);
        Assert.Contains(dsrText, e => e.Name == "Havel's Ring" && e.Text.Contains("Havel the Rock"));
        Assert.Contains(dsrText, e => e.Name == "Soul of Gwyn, Lord of Cinder" && e.IsBossSoul);
        var ds3Text = GameText.ReadDs3(ds3);
        var onyx = Assert.Single(ds3Text, e => e.Name == "Onyx Blade");
        Assert.Contains(2240100, onyx.Ids);
        Assert.Contains(ds3Text, e => e.Name == "Soul of Sister Friede" && e.IsBossSoul);
        var ds2Text = GameText.ReadDs2(ds2);
        Assert.Contains(ds2Text, e => e.Name == "Dagger" && e.Category == ItemCategory.Weapon);
        Assert.DoesNotContain(ds2Text, e => e.Name == "no text");

        var codex = new LoreCodex([.. dsrText, .. ds2Text, .. ds3Text], [],
            [new CodexBoss(Game.Dsr, "gwyn", "Gwyn, Lord of Cinder", "Kiln", true), new CodexBoss(Game.Ds2, "the-last-giant", "The Last Giant", "Forest", false)]);
        Assert.Equal("Soul of Gwyn, Lord of Cinder", codex.Bosses[0].Soul?.Name);
        Assert.Equal("Soul of the Last Giant", codex.Bosses[1].Soul?.Name);
        Assert.Contains(codex.Counterparts(ds3Text.First(e => e.Name == "Havel's Ring")), e => e.Game == Game.Dsr);
    }

    [Fact]
    public void Ds2Text_FromThePackedInstall_MatchesTheUnpackedCopy()
    {
        // A player's PC has only the packed Steam install; the dev PC also has an unpacked copy to compare with.
        const string game = @"C:\Program Files (x86)\Steam\steamapps\common\Dark Souls II Scholar of the First Sin\Game";
        const string unpacked = @"C:\Modding\BonfireCollection\data\ds2\menu\text\english";
        if (!File.Exists(Path.Combine(game, "GameDataEbl.bhd")) || !File.Exists(Path.Combine(unpacked, "itemname.fmg"))) return;
        var packed = GameText.ReadDs2Install(game);
        var loose = GameText.ReadDs2(unpacked);
        Assert.Contains(packed, e => e.Name == "Dagger" && e.Category == ItemCategory.Weapon);
        Assert.Equal(loose.Select(e => (e.Name, e.Category, e.Text)).Order(), packed.Select(e => (e.Name, e.Category, e.Text)).Order());
    }
}

public sealed class NpcQuestTests
{
    [Fact]
    public void NpcsFile_ParsesAndStepsComeFromTheQuestSection()
    {
        var npcs = NpcQuests.Load();
        Assert.Contains(npcs.Npcs, n => n.Game == Game.Ds3 && n.Name == "Siegward of Catarina" && n.FirstMet == "Undead Settlement");
        Assert.All(npcs.Npcs, n => Assert.False(string.IsNullOrWhiteSpace(n.WikiTitle)));

        var page = new WikiPage("fandom", "Siegward of Catarina", 1, default, [], """
            Intro text.
            == Location ==
            Somewhere.
            == Questline ==
            * Ride the elevator in the [[Undead Settlement (Dark Souls III)|]] and kill the Fire Demon.
            * Fight [[Yhorm the Giant]] together.
            === Notes ===
            * A sub-note that belongs to the quest.
            == Trivia ==
            * Not a step.
            """);
        var steps = NpcQuests.StepsFrom(page, ["Yhorm the Giant", "Pontiff Sulyvahn"]);
        Assert.Equal(3, steps.Count);
        Assert.Equal(["Yhorm the Giant"], steps[1].Bosses);
        Assert.DoesNotContain(steps, s => s.Bbcode.Contains("Not a step"));
    }

    [Fact]
    public void Ticks_PersistByStepText()
    {
        string path = Path.Combine(Path.GetTempPath(), "dsc-npc-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var npc = new Npc(Game.Ds3, "Anri of Astora", null, null, "Anri of Astora");
            var step = new QuestStep("abc", "Meet Anri", []);
            new NpcQuests([npc], path).SetDone(npc, step, true);
            var again = new NpcQuests([npc], path);
            Assert.True(again.IsDone(npc, step));
            Assert.Equal(1, again.DoneCount(npc, [step, new QuestStep("def", "x", [])]));
        }
        finally { File.Delete(path); }
    }
}

public sealed class WikiLibraryTests
{
    static WikiPage Page(string source, string title, Game game, string text) =>
        new(source, title, 1, default, [], text) { Game = game };

    [Fact]
    public void PictureOf_PrefersTheGamesPageThenSameNameElsewhere()
    {
        var lib = new WikiLibrary([
            (WikiSource.Fandom, [
                Page("fandom", "Demon's Great Hammer", Game.Dsr, "{{Infobox weapon|image=DGH DS1.png}}"),
                Page("fandom", "Demon's Great Hammer (Dark Souls II)", Game.Ds2, "No picture here."),
                Page("fandom", "Moonlight Greatsword (Dark Souls III)", Game.Ds3, "No picture here."),
                Page("fandom", "Moonlight Greatsword", Game.Dsr, "[[File:MLGS.png]]"),
            ], [], null),
            // Same title as a Fandom DS1 page: still found for DS2.
            (WikiSource.Ds2WikiGg, [Page("ds2wikigg", "Demon's Great Hammer", Game.Ds2, "{{Infobox weapon|image=DGH DS2.png}}")], [], null),
        ]);
        var dsr = lib.PictureOf("Demon's Great Hammer", Game.Dsr)!.Value;
        Assert.Equal(("fandom", "DGH DS1.png"), (dsr.Page.SourceId, dsr.File));
        var ds2 = lib.PictureOf("Demon's Great Hammer", Game.Ds2)!.Value;
        Assert.Equal(("ds2wikigg", "DGH DS2.png"), (ds2.Page.SourceId, ds2.File));
        Assert.Equal("MLGS.png", lib.PictureOf("Moonlight Greatsword", Game.Ds3)!.Value.File);
        Assert.Null(lib.PictureOf("Nothing like it", Game.Ds3));
    }

    [Fact]
    public void Search_ForgivesTyposPunctuationAndWordOrder()
    {
        var lib = new WikiLibrary([
            (WikiSource.Fandom, [
                Page("fandom", "Havel's Ring", Game.Dsr, "A ring."),
                Page("fandom", "Lothric Knight", Game.Ds3, "A knight."),
                Page("fandom", "Demon's Great Hammer (Dark Souls II)", Game.Ds2, "A hammer."),
                Page("fandom", "Sword of Avowal", Game.Ds2, "Only in the text: a hammer of sorts."),
            ], [("DGH", "Demon's Great Hammer (Dark Souls II)")], null),
            (WikiSource.Ds2WikiGg, [Page("ds2wikigg", "Demon's Great Hammer", Game.Ds2, "Same page, other wiki.")], [], null),
        ]);
        string Top(string q, Game? g = null) => lib.Search(q, g).First().Page.Title;
        Assert.Equal("Havel's Ring", Top("havels ring"));
        Assert.Equal("Lothric Knight", Top("lothirc knigt"));
        Assert.Equal("Lothric Knight", Top("loth"));
        Assert.Equal("Demon's Great Hammer (Dark Souls II)", Top("great hammer demon"));
        Assert.Equal("Demon's Great Hammer (Dark Souls II)", Top("dgh"));
        Assert.Empty(lib.Search("ds3 havel"));
        // Both wikis have the hammer: listed once. The text match comes after the title matches.
        var hits = lib.Search("hammer", Game.Ds2);
        Assert.Equal(["Demon's Great Hammer (Dark Souls II)", "Sword of Avowal"], hits.Select(h => h.Page.Title));
    }

    [Fact]
    public void AdoptPackagedCopies_CopiesNewerWikiKeepsPictures()
    {
        string tmp = Path.Combine(Path.GetTempPath(), "dsc-adopt-" + Guid.NewGuid().ToString("N"));
        try
        {
            string local = Path.Combine(tmp, "Local"), root = Path.Combine(local, "DSCollection", "wiki");
            string packaged = Path.Combine(local, "Packages", "Claude_x", "LocalCache", "Local", "DSCollection", "wiki", "fandom");
            Directory.CreateDirectory(Path.Combine(packaged, "images"));
            File.WriteAllText(Path.Combine(packaged, "pages.jsonl.gz"), "new");
            File.WriteAllText(Path.Combine(packaged, "images", "a.png"), "theirs");
            File.WriteAllText(Path.Combine(packaged, "images", "b.png"), "theirs");
            Directory.CreateDirectory(Path.Combine(root, "fandom", "images"));
            File.WriteAllText(Path.Combine(root, "fandom", "images", "a.png"), "ours");
            File.WriteAllText(Path.Combine(root, "fandom", "pages.jsonl.gz"), "old");
            File.SetLastWriteTimeUtc(Path.Combine(root, "fandom", "pages.jsonl.gz"), DateTime.UtcNow.AddDays(-1));

            Assert.Equal(["fandom"], WikiStore.AdoptPackagedCopies(root, local));
            Assert.Equal("new", File.ReadAllText(Path.Combine(root, "fandom", "pages.jsonl.gz")));
            Assert.Equal("ours", File.ReadAllText(Path.Combine(root, "fandom", "images", "a.png")));
            Assert.Equal("theirs", File.ReadAllText(Path.Combine(root, "fandom", "images", "b.png")));
            Assert.Empty(WikiStore.AdoptPackagedCopies(root, local));
        }
        finally { Directory.Delete(tmp, true); }
    }
}

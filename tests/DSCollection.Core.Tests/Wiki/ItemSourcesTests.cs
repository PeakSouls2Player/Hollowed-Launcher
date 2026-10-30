using DSCollection.Core.Model;
using DSCollection.Core.Wiki;

namespace DSCollection.Core.Tests.Wiki;

public sealed class ItemSourcesTests
{
    static WikiPage Page(string title, string text, Game game, params string[] categories) =>
        new WikiPage("fandom", title, 1, DateTimeOffset.UnixEpoch, categories, text) { Game = game };

    static ItemSources Sources(params WikiPage[] pages) =>
        new(new WikiLibrary([(WikiSource.Fandom, pages, [("Claymore (disambiguation)", "Claymore (disambiguation)")], null)]));

    const string Ds3Claymore = """
        {{DaSIIIWeapon
        |name = Claymore
        }}
        The '''Claymore''' is a greatsword.

        ==Availability==
        *[[High Wall of Lothric]]
        **Found at the end of the upper path.
        *[[Irithyll of the Boreal Valley]]
        **Dropped by the [[Irithyllian Slave]]s who wield them.

        ==Characteristics==
        Long.
        {{WeaponsNav}}
        """;

    [Fact]
    public void Availability_IsSplitIntoWaysWithKinds()
    {
        var s = Sources(Page("Claymore (Dark Souls III)", Ds3Claymore, Game.Ds3)).For("Claymore", Game.Ds3);
        Assert.NotNull(s);
        Assert.Equal(2, s.Entries.Count);
        Assert.Contains("[url=page:High Wall of Lothric]", s.Entries[0].Bbcode);
        Assert.Contains("upper path", s.Entries[0].Bbcode);
        Assert.Equal([SourceKind.Found], s.Entries[0].Kinds);
        Assert.Equal([SourceKind.Drop], s.Entries[1].Kinds);
        Assert.DoesNotContain("Long.", string.Join("", s.Entries.Select(e => e.Bbcode)));
        Assert.Contains("CC BY-SA 3.0", s.Credit);
    }

    [Fact]
    public void OnlyThePageOfThatGameCounts()
    {
        var src = Sources(Page("Claymore (Dark Souls III)", Ds3Claymore, Game.Ds3));
        Assert.Null(src.For("Claymore", Game.Dsr));
        Assert.Single(src.Across([("Claymore", Game.Dsr), ("Claymore", Game.Ds3)]));
    }

    [Fact]
    public void InfoboxFoundLine_WhenThereIsNoSection()
    {
        var page = Page("Titanite Shard", "{{UpgradeMat\n|found = [[Vamos]] - 800 [[souls]] <br> [[Hollow Soldier]] - drop\n}}\nText.", Game.Dsr);
        var s = Sources(page).For("Titanite Shard", Game.Dsr)!;
        Assert.Equal(2, s.Entries.Count);
        Assert.Equal([SourceKind.Merchant], s.Entries[0].Kinds);
        Assert.Equal([SourceKind.Drop], s.Entries[1].Kinds);
    }

    [Fact]
    public void EnemiesAndMerchantsThatListTheItem()
    {
        var item = Page("Claymore (Dark Souls III)", Ds3Claymore, Game.Ds3);
        var slave = Page("Irithyllian Slave", "==Drops==\n{{Drops\n|Claymore (Dark Souls III){{!}}Claymore | Claymore.png | 5%\n}}", Game.Ds3);
        var handmaid = Page("Shrine Handmaid", "==Wares==\n{{Wares\n| type = Weapon\n| Claymore | Claymore.png | 3,000\n}}", Game.Ds3);
        var s = Sources(item, slave, handmaid).For("Claymore", Game.Ds3)!;
        // The slave is already named (and linked) by the Availability text; the handmaid is not.
        var link = Assert.Single(s.ListedBy);
        Assert.Equal(("Shrine Handmaid", SourceKind.Merchant, "3,000"), (link.Name, link.Kind, link.Detail));
    }

    [Fact]
    public void Ds2WikiTables_AreReadForDropsAndWares()
    {
        string text = "== Wares ==\n{| class=\"wikitable\"\n! Weapon !! Total !! Soul Cost\n|-\n| style=\"text-align:center;\" |'''[[File:Longsword.png|link=Longsword|68x68px]]<br />[[Longsword]]'''\n| style=\"text-align:center;\" |∞\n| style=\"text-align:center;\" |1,300\n|}";
        var (item, kind, detail) = Assert.Single(ItemSources.Listings(text));
        Assert.Equal(("Longsword", SourceKind.Merchant, "1,300"), (item, kind, detail));
    }

    [Theory]
    [InlineData("Obtained by transposing the Soul of Consumed Oceiros with Ludleth of Courland for 10,000 souls.", SourceKind.BossSoul)]
    [InlineData("Trade the Old Paledrake Soul to Weaponsmith Ornifex in NG+.", SourceKind.BossSoul)]
    [InlineData("Sold by the Shrine Handmaid for 2,000 souls.", SourceKind.Merchant)]
    [InlineData("One per playthrough can be obtained by trading a Xanthous Crown to Snuggly the Crow.", SourceKind.Trade)]
    [InlineData("Starting sorcery for the Sorcerer class.", SourceKind.Starting)]
    [InlineData("Lightning Spear is obtained through joining the Warrior of Sunlight covenant.", SourceKind.Reward)]
    [InlineData("Found on a corpse in the Darkroot Garden.", SourceKind.Found)]
    public void Classify_ReadsTheWay(string text, SourceKind expected) => Assert.Equal([expected], ItemSources.Classify(text));

    [Fact]
    public void NestedLocationsHeading_IsReadOnce() =>
        Assert.Single(ItemSources.Split(ItemSources.AvailabilityOf("==Availability==\n===Locations===\n* Found in a chest.\n==Notes==\nx")),
            p => p.Contains("chest"));
}

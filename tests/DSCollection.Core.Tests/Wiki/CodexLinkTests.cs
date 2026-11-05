using DSCollection.Core.Difficulty;
using DSCollection.Core.Lore;
using DSCollection.Core.Maps;
using DSCollection.Core.Model;
using DSCollection.Core.Wiki;
using Xunit;

namespace DSCollection.Core.Tests.Wiki;

public sealed class CodexLinkTests
{
    [Fact]
    public void Plain_text_is_a_search()
    {
        Assert.Null(CodexLink.Parse("Long Sword"));
        Assert.Null(CodexLink.Parse(""));
        Assert.Null(CodexLink.Parse("item:ds4:any:1"));
        Assert.Null(CodexLink.Parse("item:ds3:hat:1"));
    }

    [Fact]
    public void Parses_items_npcs_and_areas()
    {
        Assert.Equal(new CodexLink.Item(Game.Ds3, null, 0x40000190), CodexLink.Parse("item:ds3:any:1073742224"));
        Assert.Equal(new CodexLink.Item(Game.Dsr, ItemCategory.Ring, 100), CodexLink.Parse("item:dsr:ring:100"));
        Assert.Equal(new CodexLink.Npc(Game.Ds2, "Lucatiel of Mirrah"), CodexLink.Parse("npc:ds2:Lucatiel of Mirrah"));
        var area = Assert.IsType<CodexLink.Area>(CodexLink.Parse("area:ds3:m33_00_00_00:10.5,-2,300"));
        Assert.Equal("m33_00_00_00", area.MapId);
        Assert.Equal([10.5f, -2f, 300f], area.Position!);
        Assert.Null(Assert.IsType<CodexLink.Area>(CodexLink.Parse("area:dsr:m10_02_00_00")).Position);
    }

    [Fact]
    public void Inventory_ids_carry_their_category()
    {
        Assert.Equal((ItemCategory.Goods, 400), CodexLink.Split(Game.Ds3, 0x40000190));
        Assert.Equal((ItemCategory.Armor, 21000), CodexLink.Split(Game.Dsr, 0x10000000 + 21000));
        Assert.Equal(((ItemCategory?)null, 0x40000190), CodexLink.Split(Game.Ds2, 0x40000190));
    }

    static LoreEntry Entry(Game g, ItemCategory c, int id, string name, params int[] ids) => new(g, c, id, name, null, "", ids.Length > 0 ? ids : [id]);

    [Fact]
    public void Finds_upgraded_and_infused_weapons_by_their_plain_item()
    {
        var text = new[]
        {
            Entry(Game.Ds3, ItemCategory.Weapon, 2000000, "Long Sword"),
            Entry(Game.Ds3, ItemCategory.Goods, 400, "Estus Flask"),
            Entry(Game.Dsr, ItemCategory.Spell, 3000, "Soul Arrow"),
        };
        Assert.Equal("Long Sword", CodexLink.FindItem(text, new(Game.Ds3, null, 2000000 + 400 + 10))?.Name);  // Refined +10
        Assert.Equal("Estus Flask", CodexLink.FindItem(text, new(Game.Ds3, null, 0x40000190))?.Name);
        Assert.Equal("Soul Arrow", CodexLink.FindItem(text, new(Game.Dsr, null, 0x40000000 + 3000))?.Name);
        Assert.Null(CodexLink.FindItem(text, new(Game.Ds2, null, 400)));
    }

    [Fact]
    public void A_block_with_several_areas_takes_the_nearest_bonfire_area()
    {
        AtlasMap Map(string id, params string[] areas) => new(id, id, areas, "", "", 0, 0, 1, 1, 1, 0, 0);
        var atlas = new MapAtlas(MapAtlas.CurrentVersion, Game.Dsr, Map("world"),
            [Map("m10_01_00_00", "Undead Burg", "Undead Parish"), Map("m10_02_00_00", "Firelink Shrine")],
            [new AtlasBonfire(1012961, "m10_01_00_00", 100, 0, 100), new AtlasBonfire(1012960, "m10_01_00_00", 0, 0, 0)]);
        var tiers = new TierTable([],
            [new BonfireTier(Game.Dsr, 1012961, 205, "Sunlight Altar", "Undead Parish", 2),
             new BonfireTier(Game.Dsr, 1012960, null, "Burg", "Undead Burg", 2)]);

        Assert.Equal("Firelink Shrine", CodexLink.AreaName(atlas, tiers, new(Game.Dsr, "m10_02_00_00", null)));
        Assert.Equal("Undead Parish", CodexLink.AreaName(atlas, tiers, new(Game.Dsr, "m10_01_00_00", [95, 0, 98])));
        Assert.Equal("Undead Burg", CodexLink.AreaName(atlas, tiers, new(Game.Dsr, "m10_01_00_00", [2, 0, 3])));
        Assert.Equal("Undead Burg", CodexLink.AreaName(atlas, tiers, new(Game.Dsr, "m10_01_00_00", null)));
        Assert.Null(CodexLink.AreaName(atlas, tiers, new(Game.Dsr, "m99_00_00_00", null)));
    }
}

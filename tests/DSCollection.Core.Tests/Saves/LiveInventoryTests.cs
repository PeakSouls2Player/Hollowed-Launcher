using DSCollection.Core.Games.Dsr;
using DSCollection.Core.Migration;
using DSCollection.Core.Model;
using DSCollection.Core.Overlay;
using DSCollection.Core.Saves;
using static DSCollection.Core.Tests.Migration.TestData;

namespace DSCollection.Core.Tests.Saves;

/// <summary>The overlay's inventory batch (dscboot inv_live.h): parsing, the chunk assembler, the per-game conversion with
/// the save readers' own rules, and the live master fold (in memory only).</summary>
public sealed class LiveInventoryTests
{
    // ---------------------------------------------------------------- parser

    [Fact]
    public void Records_parse_into_live_items()
    {
        var items = OverlayProtocol.ParseLiveItems("h:4:201:5:0,b:0:200000:1:0,h:1:390000:1:0,h:0:1200000:1:515")!;
        Assert.Equal(4, items.Count);
        Assert.Equal(new LiveItem(false, 4, 201, 5), items[0]);
        Assert.Equal(new LiveItem(true, 0, 200000, 1), items[1]);
        Assert.Equal(0x10000000u | 390000u, items[2].TypedId);
        Assert.Equal(515, items[3].Extra);
        Assert.Empty(OverlayProtocol.ParseLiveItems("")!);
        Assert.Null(OverlayProtocol.ParseLiveItems("x:4:201:5:0"));     // list is h or b
        Assert.Null(OverlayProtocol.ParseLiveItems("h:4:201:5"));       // five fields
        Assert.Null(OverlayProtocol.ParseLiveItems("h:g:201:5:0"));     // type is hex
        Assert.Null(OverlayProtocol.ParseLiveItems("h:4:201:-1:0"));
    }

    [Fact]
    public void The_three_line_kinds_parse()
    {
        var b = Assert.IsType<OverlayEvent.InventoryBegin>(OverlayProtocol.Parse("inv_begin\tds3\t7\t3\t1\r"));
        Assert.Equal((Game.Ds3, 7, 3, true), (b.Game, b.Seq, b.Count, b.BoxKnown));
        Assert.False(Assert.IsType<OverlayEvent.InventoryBegin>(OverlayProtocol.Parse("inv_begin\tds2\t1\t0\t0")).BoxKnown);
        var p = Assert.IsType<OverlayEvent.InventoryPart>(OverlayProtocol.Parse("inv\tdsr\t7\th:4:201:5:0,b:4:292:2:0"));
        Assert.Equal(2, p.Items.Count);
        var e = Assert.IsType<OverlayEvent.InventoryEnd>(OverlayProtocol.Parse("inv_end\tdsr\t7"));
        Assert.Equal(7, e.Seq);
        Assert.Null(OverlayProtocol.Parse("inv\tdsr\t7\th:4:201"));
        Assert.Null(OverlayProtocol.Parse("inv_begin\tps5\t1\t0\t1"));
        Assert.Null(OverlayProtocol.Parse("inv_begin\tdsr\tx\t0\t1"));
    }

    // ---------------------------------------------------------------- assembler

    static IEnumerable<OverlayEvent> Lines(params string[] lines) => lines.Select(l => OverlayProtocol.Parse(l)!);

    static OverlayEvent.Inventory? FeedAll(LiveInventoryAssembler a, IEnumerable<OverlayEvent> events)
    {
        OverlayEvent.Inventory? last = null;
        foreach (var e in events) last = a.Feed(e) ?? last;
        return last;
    }

    [Fact]
    public void A_whole_batch_comes_out_once_its_end_arrives()
    {
        var a = new LiveInventoryAssembler();
        Assert.Null(a.Feed(OverlayProtocol.Parse("inv_begin\tdsr\t3\t3\t1")!));
        Assert.Null(a.Feed(OverlayProtocol.Parse("inv\tdsr\t3\th:4:201:5:0,h:0:200000:1:0")!));
        Assert.Null(a.Feed(OverlayProtocol.Parse("inv\tdsr\t3\tb:4:292:2:0")!));
        var inv = a.Feed(OverlayProtocol.Parse("inv_end\tdsr\t3")!);
        Assert.NotNull(inv);
        Assert.Equal(Game.Dsr, inv!.Game);
        Assert.True(inv.BoxKnown);
        Assert.Equal([201, 200000, 292], inv.Items.Select(i => i.Id));
        Assert.Null(a.Dropped);
        // An empty inventory is a batch too.
        Assert.Empty(FeedAll(a, Lines("inv_begin\tds2\t4\t0\t0", "inv_end\tds2\t4"))!.Items);
    }

    [Fact]
    public void A_batch_that_does_not_add_up_is_dropped_and_the_next_one_is_used()
    {
        var a = new LiveInventoryAssembler();
        // Fewer records than announced.
        Assert.Null(FeedAll(a, Lines("inv_begin\tdsr\t1\t3\t1", "inv\tdsr\t1\th:4:201:5:0", "inv_end\tdsr\t1")));
        Assert.Contains("1 records, 3 announced", a.Dropped);
        // More records than announced.
        Assert.Null(FeedAll(a, Lines("inv_begin\tdsr\t2\t1\t1", "inv\tdsr\t2\th:4:201:5:0,h:4:202:1:0", "inv_end\tdsr\t2")));
        // A part and an end of another seq.
        Assert.Null(FeedAll(a, Lines("inv_begin\tdsr\t3\t1\t1", "inv\tdsr\t4\th:4:201:5:0", "inv_end\tdsr\t3")));
        // An end without a begin.
        Assert.Null(FeedAll(a, Lines("inv_end\tds3\t9")));
        // A new begin replaces a batch that never ended.
        var good = FeedAll(a, Lines("inv_begin\tds3\t5\t1\t1", "inv\tds3\t5\th:4:1:1:0", "inv_begin\tds3\t6\t1\t1", "inv\tds3\t6\th:4:2:1:0", "inv_end\tds3\t6"));
        Assert.Equal([2], good!.Items.Select(i => i.Id));
    }

    // ---------------------------------------------------------------- conversion, per game

    [Fact]
    public void Dsr_records_read_as_DsrSaveReader_reads_them()
    {
        LiveItem[] live =
        [
            new(false, 0, 900000, 1),       // Fists: a placeholder, left out
            new(false, 1, 901000, 1),       // naked chest: left out
            new(false, 0, 201005, 1),       // Longsword +5: row 201000, level 5
            new(false, 1, 390000, 1),       // Knight Helm
            new(false, 2, 100, 1),          // Havel's Ring
            new(false, 4, 201, 5),          // Estus x5
            new(true, 4, 292, 2),           // Firebomb x2 in the Bottomless Box
            new(true, 0, 200000, 1),        // Shortsword in the box
        ];
        var items = LiveInventory.ToItems(Game.Dsr, live, dsr: new DsrItemNames());
        Assert.Equal(6, items.Count);
        var sword = items[0];
        Assert.Equal((ItemCategory.Weapon, 201000, 5, false), (sword.Category, sword.Id, sword.Upgrade, sword.InStorage));
        Assert.Equal((ItemCategory.Armor, 390000), (items[1].Category, items[1].Id));
        Assert.Equal(ItemCategory.Ring, items[2].Category);
        Assert.Equal((ItemCategory.Goods, 201, 5), (items[3].Category, items[3].Id, items[3].Quantity));
        Assert.Equal((292, 2, true), (items[4].Id, items[4].Quantity, items[4].InStorage));
        Assert.True(items[5].InStorage);
        // The same item as the save reader decodes it from the save's own record.
        var fromSave = new DsrItemNames().Decode(DsrSaveLayout.TypeWeapon, 201005);
        Assert.Equal((fromSave.RowId, fromSave.Level, fromSave.Name), (sword.Id, sword.Upgrade, sword.Name));
    }

    [Fact]
    public void Ds3_typed_ids_read_as_Ds3SaveReader_reads_them()
    {
        LiveItem[] live =
        [
            new(false, 0, 110000, 1),       // Fists
            new(false, 1, 900000, 1),       // bare head
            new(false, 4, 94, 1),           // the hidden dummy goods
            new(false, 0, 2010003, 1),      // Long Sword +3
            new(false, 1, 24000000, 1),     // Northern Helm
            new(false, 4, 310, 5),          // Throwing Knife x5
            new(true, 4, 310, 3),           // and x3 in the storage box
            new(true, 0, 2020000, 1),       // Broadsword in the box
        ];
        var items = LiveInventory.ToItems(Game.Ds3, live);
        Assert.Equal(5, items.Count);
        Assert.Equal((ItemCategory.Weapon, 3, false), (items[0].Category, items[0].Upgrade, items[0].InStorage));
        Assert.Equal((ItemCategory.Armor, 24000000), (items[1].Category, items[1].Id));
        Assert.Equal((ItemCategory.Goods, 310, 5, false), (items[2].Category, items[2].Id, items[2].Quantity, items[2].InStorage));
        Assert.Equal((310, 3, true), (items[3].Id, items[3].Quantity, items[3].InStorage));
        Assert.Equal((ItemCategory.Weapon, true), (items[4].Category, items[4].InStorage));
        // Exactly what the reader's Describe gives for the same typed id.
        var info = new DSCollection.Core.Games.Ds3.Ds3ItemNames().Describe(2010003, false);
        Assert.Equal((info.Id, info.Upgrade, info.Infusion, info.Name), (items[0].Id, items[0].Upgrade, items[0].Infusion, items[0].Name));
    }

    [Fact]
    public void Ds2_items_read_as_Ds2SaveReader_reads_them()
    {
        LiveItem[] live =
        [
            new(false, 0, 1200000, 1, 3 | (2 << 8)),   // Broken Straight Sword +3, Magic
            new(false, 0, 27440100, 1, 2),              // Standard Helm +2 (armour keeps its upgrade)
            new(false, 0, 60350000, 2),                 // Homeward Bone x2
            new(true, 0, 60350000, 1),                  // and one in the Item box
            new(false, 0, 40010003, 1, 5),              // Life Ring+3: rings carry no upgrade
            new(false, 0, 0, 1),                        // an empty record: left out
        ];
        var items = LiveInventory.ToItems(Game.Ds2, live);
        Assert.Equal(5, items.Count);
        Assert.Equal((ItemCategory.Weapon, 3, "Magic"), (items[0].Category, items[0].Upgrade, items[0].Infusion));
        Assert.Equal((ItemCategory.Armor, 2), (items[1].Category, items[1].Upgrade));
        Assert.Equal((ItemCategory.Goods, 2, 0, false), (items[2].Category, items[2].Quantity, items[2].Upgrade, items[2].InStorage));
        Assert.Equal((1, true), (items[3].Quantity, items[3].InStorage));
        Assert.Equal((ItemCategory.Ring, 0), (items[4].Category, items[4].Upgrade));
    }

    [Fact]
    public void Without_the_games_box_the_saves_box_stays()
    {
        InventoryItem[] saved = [new(ItemCategory.Goods, 201, 5), new(ItemCategory.Weapon, 200000, 1, InStorage: true)];
        InventoryItem[] live = [new(ItemCategory.Goods, 201, 4), new(ItemCategory.Goods, 292, 1)];
        var merged = LiveInventory.Merge(saved, live, boxKnown: false);
        Assert.Equal([201, 292, 200000], merged.Select(i => i.Id));
        Assert.Equal(4, merged[0].Quantity);
        Assert.True(merged[2].InStorage);
        // With it, the live list is the whole inventory.
        Assert.Equal([201, 292], LiveInventory.Merge(saved, live, boxKnown: true).Select(i => i.Id));
        Assert.True(LiveInventory.Same(merged, [.. merged]));
        Assert.False(LiveInventory.Same(merged, live));
    }

    // ---------------------------------------------------------------- live master fold

    static readonly InventoryItem Sword = new(ItemCategory.Weapon, 2010003, 1, 3, null, "Long Sword");
    static readonly InventoryItem Shards = new(ItemCategory.Goods, 1000, 150);
    static readonly InventoryItem Ring = new(ItemCategory.Ring, 20000, 1);

    [Fact]
    public void The_live_character_folds_into_a_copy_of_the_master_and_never_the_master_itself()
    {
        var ds3 = Character(Game.Ds3, 0, "Knight", [Sword, Shards, Ring],
            new Loadout([2010003, null, null], [null, null, null], null, null, null, null, [20000, null, null, null], []));
        var master = M.Import(ds3, Game.Ds3, "Knight");
        master.Favorites = ["long-sword", "ring.life"];
        string before = string.Join("|", master.Inventory.Select(i => $"{i.Key}:{i.Quantity}:{i.InBox}"));

        // In game: 10 shards used, the ring put in the storage box.
        var live = ds3 with { Inventory = [Sword, Shards with { Quantity = 140 }, Ring with { InStorage = true }] };
        var folded = LiveMaster.Fold(M, master, Game.Ds3, live, out var problem);
        Assert.Null(problem);
        Assert.NotSame(master, folded);
        Assert.Equal(140, folded.Inventory.Single(i => i.Key == "upgrade.t1").Quantity);
        Assert.True(folded.Inventory.Single(i => i.Key == "ring.life").InBox);
        // The player's favorites (character.json, no revision bump) travel with the copy, untouched.
        Assert.Equal(["long-sword", "ring.life"], folded.Favorites);
        // The master is as it was: nothing is saved or changed by a live fold.
        Assert.Equal(before, string.Join("|", master.Inventory.Select(i => $"{i.Key}:{i.Quantity}:{i.InBox}")));

        // A slot the master is not linked to: the master as it is, and why.
        var other = LiveMaster.Fold(M, master, Game.Ds3, live with { Slot = 4 }, out problem);
        Assert.Same(master, other);
        Assert.NotNull(problem);
    }
}

/// <summary>Stage 2: the launcher's box moves for the running game, on the wire and as DSR records.</summary>
public sealed class LiveBoxMoveTests
{
    [Fact]
    public void Box_moves_go_out_as_the_dll_reads_them_and_its_answer_parses()
    {
        Assert.Equal("box_put\tdsr\t7\t4\t292\t2\n", OverlayProtocol.BoxMove(true, Game.Dsr, 7, 4, 292, 2));
        Assert.Equal("box_take\tdsr\t8\t0\t101000\t1\n", OverlayProtocol.BoxMove(false, Game.Dsr, 8, 0, 101000, 1));
        var ok = Assert.IsType<OverlayEvent.InventoryApplied>(OverlayProtocol.Parse("inv_apply\t7\tok"));
        Assert.Equal((7, true), (ok.Seq, ok.Ok));
        var no = Assert.IsType<OverlayEvent.InventoryApplied>(OverlayProtocol.Parse("inv_apply\t8\tfail\tit is equipped (or a worn item shares its id)\r"));
        Assert.Equal((false, "it is equipped (or a worn item shares its id)"), (no.Ok, no.Why));
        Assert.Null(OverlayProtocol.Parse("inv_apply\tx\tok"));
        Assert.Null(OverlayProtocol.Parse("inv_apply\t3\tmaybe"));
    }

    [Fact]
    public void A_dsr_item_maps_back_to_the_record_the_game_holds()
    {
        var names = new DsrItemNames();
        foreach (var (type, stored) in new (uint, int)[] { (0x00000000, 201005), (0x00000000, 1330300), (0x00000000, 2000000), (0x10000000, 390000), (0x20000000, 100), (0x40000000, 292) })
        {
            var item = LiveInventory.ToItems(Game.Dsr, [new LiveItem(false, (int)(type >> 28), stored, 1)], dsr: names).Single();
            Assert.Equal(((int)(type >> 28), stored), LiveInventory.DsrRecordOf(item));
        }
    }
}

public sealed class LiveBoxMoveDs3Tests
{
    [Fact]
    public void A_ds3_item_maps_back_to_the_record_the_game_holds()
    {
        foreach (var (type, id) in new (int, int)[] { (0, 2010003), (0, 2020000), (1, 24000000), (2, 20000), (2, 10060), (4, 310), (4, 151) })
        {
            var item = LiveInventory.ToItems(Game.Ds3, [new LiveItem(false, type, id, 1)]).Single();
            Assert.Equal((type, id), LiveInventory.Ds3RecordOf(item));
        }
    }
}

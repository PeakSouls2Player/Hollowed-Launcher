using DSCollection.Core.Migration;
using DSCollection.Core.Model;
using static DSCollection.Core.Tests.Migration.TestData;

namespace DSCollection.Core.Tests.Migration;

/// <summary>
/// The item standard update of 2026-10-30 (commit e13f83e): the max_num column (hold caps), King's Ring, Covenant of Artorias
/// and the quest items that became rule world (with renamed std ids), and the DSR rows from Michael's patched DSR params
/// (Estus Shard 2700 is a normal row). Synthetic characters; ids are the standard's rows.
/// </summary>
public class ItemStandardUpdateTests
{
    static ItemCatalog C => Catalog;

    static string[] Header(params string[] columns) => [string.Join('\t', columns)];

    static string Row(IReadOnlyList<string> columns, Dictionary<string, string> values) =>
        string.Join('\t', columns.Select(c => values.GetValueOrDefault(c, "")));

    [Fact]
    public void MaxNumIsReadByHeaderNameAndIsOptional()
    {
        var v = new Dictionary<string, string>
        {
            ["std_id"] = "a.x", ["std_name"] = "X", ["category"] = "tool", ["rule"] = "same", ["game"] = "ds3", ["native_id"] = "292",
            ["native_name"] = "X", ["native_kind"] = "goods", ["direction"] = "both", ["units"] = "1", ["max_num"] = "20", ["confidence"] = "high",
        };
        // The new file's column order (max_num after units), and a shuffled one: the same row either way.
        string[] now = [.. ItemStandard.Columns[..10], "max_num", .. ItemStandard.Columns[10..]];
        string[] shuffled = [.. now.Reverse()];
        foreach (var cols in new[] { now, shuffled })
        {
            var rows = ItemStandard.Parse([.. Header(cols), Row(cols, v)]);
            Assert.Equal(20, Assert.Single(rows).MaxNum);
            Assert.Equal("a.x", rows[0].StdId);
        }
        // A standard file from before the column still loads: no max_num, the assumed cap applies.
        var old = ItemStandard.Parse([.. Header(ItemStandard.Columns), Row(ItemStandard.Columns, v)]);
        Assert.Null(Assert.Single(old).MaxNum);
        var item = Assert.Single(ItemStandard.Create(old).ToCatalogItems());
        Assert.Equal((99, "assumed"), ItemCatalog.HoldCapOf(Game.Ds3, item, 292));
        Assert.Equal(99, item.HoldCap(Game.Ds3, 292));
        // A bad value is refused with the line number.
        v["max_num"] = "0";
        Assert.Contains("line 2", Assert.Throws<InvalidDataException>(() => ItemStandard.Parse([.. Header(now), Row(now, v)])).Message);
    }

    [Fact]
    public void TheHoldCapIsTheTargetRowsMaxNum()
    {
        // Observed in item-standard.tsv: Firebomb DSR 292 / DS2 60570000 max 99, DS3 292 max 20; Standard Arrow DSR 2000000
        // max 99 (the old assumption was 999), DS2 Iron Arrow 60770000 max 999, DS3 400000 max 99; Dragonslayer Greatarrow DS3 50.
        var bomb = C["throw.firebomb"]!;
        Assert.Equal(20, bomb.HoldCap(Game.Ds3, 292));
        Assert.Equal(99, bomb.HoldCap(Game.Dsr, 292));
        Assert.Equal(99, bomb.HoldCap(Game.Ds2, 60570000));
        var arrow = C["ammo.arrow.standard"]!;
        Assert.Equal((99, "max_num"), ItemCatalog.HoldCapOf(Game.Dsr, arrow, 2000000));
        Assert.Equal(50, C["ammo.greatarrow.standard"]!.HoldCap(Game.Ds3, 402000));
        // Never above the target writer's stack cap: DS2 Iron Arrow max_num 999, but Ds2SaveWriter refuses a stack over 99
        // (observed in the matrix: Plato's 108 Standard Arrows planned into DS2 at 999 were refused by the writer).
        Assert.Equal(999, arrow.HoldCapFromStandard(Game.Ds2, 60770000));
        Assert.Equal((99, "writer"), ItemCatalog.HoldCapOf(Game.Ds2, arrow, 60770000));
        // Every written row of the standard carries a max_num, so no standard stack falls back to the assumed cap.
        Assert.All(C.Items.Where(i => i.Standard != null).SelectMany(i => i.Standard!.Natives).Where(n => n.Writable && !n.Inferred),
            n => Assert.NotNull(n.MaxNum));
        // Rows the standard does not have (an inferred Echoes id, weapons) get the writer's cap: DSR ammo 999, else 99.
        Assert.Equal(999, ItemCatalog.WriterStackCap(Game.Dsr, CatalogCategory.Ammo));
        Assert.Equal(99, C["battle-axe"]!.HoldCap(Game.Ds3, 7010000));
    }

    [Fact]
    public void KingsRingAndCovenantOfArtoriasAreWorldInTheStandardSoTheOverridesAreGone()
    {
        Assert.Empty(C.Standard!.Overrides);
        foreach (var k in new[] { "world.ds2.king-s-ring", "world.ds1.covenant-of-artorias" })
        {
            Assert.Equal(ItemScope.GameBound, C[k]!.Scope);
            Assert.Equal(StandardRule.World, C[k]!.Standard!.Rule);
            Assert.Null(C[k]!.Standard!.RuleOverride);
        }
        Assert.Equal("world.ds2.king-s-ring", C.Find(Game.Ds2, ItemCategory.Ring, 40510000)!.Item.Key);
        Assert.Equal("world.ds1.covenant-of-artorias", C.Find(Game.Dsr, ItemCategory.Ring, 138)!.Item.Key);
        // An override that the standard already agrees with, or whose std_id is gone, is reported (remove the line).
        var std = ItemStandard.Create(C.Standard.Rows.ToList(), new Dictionary<string, (StandardRule, string)>
        {
            ["world.ds2.king-s-ring"] = (StandardRule.World, "x"), ["ring.ds2.king-s-ring"] = (StandardRule.World, "x"),
        });
        Assert.Contains(std.Warnings, w => w.Contains("'world.ds2.king-s-ring' is already rule world"));
        Assert.Contains(std.Warnings, w => w.Contains("'ring.ds2.king-s-ring' is not in the standard"));
        Assert.Empty(C.Standard.Warnings.Where(w => w.StartsWith("standard-overrides.tsv", StringComparison.Ordinal)));
    }

    /// <summary>The 18 items (19 native rows) the update made rule world (observed in the diff of item-standard.tsv, e13f83e~1 -> e13f83e):
    /// (std id now, game, kind, id, std id before when it was renamed).</summary>
    public static readonly (string Key, Game Game, ItemCategory Kind, int Id, string? Before)[] NowWorld =
    [
        ("world.ds1.covenant-of-artorias", Game.Dsr, ItemCategory.Ring, 138, "covenant.ds1.covenant-of-artorias"),
        ("world.ds1.black-eye-orb", Game.Dsr, ItemCategory.Goods, 115, "goods.ds1.black-eye-orb"),
        ("world.ds1.black-eye-orb", Game.Dsr, ItemCategory.Goods, 116, "goods.ds1.black-eye-orb"),
        ("world.ds1.book-of-the-guilty", Game.Dsr, ItemCategory.Goods, 108, "goods.ds1.book-of-the-guilty"),
        ("world.ds1.indictment", Game.Dsr, ItemCategory.Goods, 373, "goods.ds1.indictment"),
        ("world.ds1.servant-roster", Game.Dsr, ItemCategory.Goods, 112, "goods.ds1.servant-roster"),
        ("world.ds2.king-s-ring", Game.Ds2, ItemCategory.Ring, 40510000, "ring.ds2.king-s-ring"),
        ("world.ds2.petrified-egg", Game.Ds2, ItemCategory.Goods, 62190000, "goods.ds2.petrified-egg"),
        ("world.ds2.petrified-something", Game.Ds2, ItemCategory.Goods, 60511000, "goods.ds2.petrified-something"),
        ("world.ds2.smelter-wedge", Game.Ds2, ItemCategory.Goods, 53200000, "goods.ds2.smelter-wedge"),
        ("world.ds2.soul-of-a-giant", Game.Ds2, ItemCategory.Goods, 50920000, "goods.ds2.soul-of-a-giant"),
        ("world.ds2.soul-of-nadalia-bride-of-ash", Game.Ds2, ItemCategory.Goods, 53300000, "goods.ds2.soul-of-nadalia-bride-of-ash"),
        ("tool.soul-vessel", Game.Ds2, ItemCategory.Goods, 50960000, null),
        ("world.ds3.black-eye-orb", Game.Ds3, ItemCategory.Goods, 115, "goods.ds3.black-eye-orb"),
        ("world.ds3.divine-spear-fragment", Game.Ds3, ItemCategory.Goods, 651, "goods.ds3.divine-spear-fragment"),
        ("world.ds3.loretta-s-bone", Game.Ds3, ItemCategory.Goods, 2118, "goods.ds3.loretta-s-bone"),
        ("world.ds3.ritual-spear-fragment", Game.Ds3, ItemCategory.Goods, 650, "goods.ds3.ritual-spear-fragment"),
        ("world.ds3.roster-of-knights", Game.Ds3, ItemCategory.Goods, 108, "goods.ds3.roster-of-knights"),
        ("tool.dark-sigil", Game.Ds3, ItemCategory.Goods, 490, null),
    ];

    [Fact]
    public void QuestItemsTheStandardMadeWorldAreGameBoundAndTheirOldIdsResolve()
    {
        foreach (var (key, game, kind, id, before) in NowWorld)
        {
            var hit = C.Find(game, kind, id);
            Assert.True(hit != null, $"{game} {kind} {id}");
            Assert.Equal(key, hit!.Item.Key);
            Assert.Equal(ItemScope.GameBound, hit.Item.Scope);
            // A launcher file written with the first standard holds the old std id: key-aliases.tsv renames it.
            if (before != null) Assert.Equal(key, C.Resolve(before)!.Key);
        }
        // The old catalog's keys (before the standard) follow the new ids too.
        Assert.Equal("world.ds2.king-s-ring", C.Resolve("kings-ring")!.Key);
        Assert.Equal("world.ds3.loretta-s-bone", C.Resolve("lorettas-bone")!.Key);
    }

    [Fact]
    public void AWorldQuestItemStaysInItsSlotAndIsNeverTheMasters()
    {
        // DS3 Loretta's Bone and Dark Sigil (world now): not imported; a plan into another DS3 slot keeps that slot's own copy
        // exactly and writes none of the master's; the home slot goes home unchanged.
        var home = Character(Game.Ds3, 1, "Knight", [new(ItemCategory.Goods, 2118, 1), new(ItemCategory.Goods, 490, 3), new(ItemCategory.Goods, 1000, 4)]);
        var ch = M.Import(home, Game.Ds3, "Knight");
        Assert.DoesNotContain(ch.Inventory, i => i.Key is "world.ds3.loretta-s-bone" or "tool.dark-sigil");
        Assert.Contains(ch.Vault(Game.Ds3).NativeOnly, n => n.Id == 2118);
        var other = Character(Game.Ds3, 2, "Knight", [new(ItemCategory.Goods, 490, 1)]);
        var (p, r) = M.Plan(ch, Game.Ds3, 2, other, new MigrationOptions { TargetClass = "Knight" });
        Assert.True(r.Ok, string.Join("; ", r.Problems));
        Assert.Single(p.Items!, i => i.Category == ItemCategory.Goods && i.Id == 490 && i.Quantity == 1);   // the slot's own, kept
        Assert.DoesNotContain(p.Items!, i => i.Id == 2118);
        var (ph, rh) = M.Plan(ch, Game.Ds3, 1, home);
        Assert.True(rh.Ok, string.Join("; ", rh.Problems));
        Assert.Empty(rh.Lossy);
        Assert.Equal(home.Inventory.Select(i => (i.Id, i.Quantity)).Order(), ph.Items!.Select(i => (i.Id, i.Quantity)).Order());
    }

    [Fact]
    public void DsrEstusShard2700IsANormalDsrRow()
    {
        // Observed: goods 2700 has no Smithbox row name (Michael's DSR param patch adds it). The standard's DSR rows come
        // from his patched params, so it is a normal DSR row of estus.shard, not a mod row.
        var shard = C["estus.shard"]!;
        Assert.Equal(2700, shard.Dsr.Id);
        var hit = C.Find(Game.Dsr, ItemCategory.Goods, 2700)!;
        Assert.Equal(("estus.shard", false, true), (hit.Item.Key, hit.IsMod, hit.IsPrimary));
        Assert.All(shard.Standard!.In(Game.Dsr), n => Assert.False(n.IsMod));
        // Owned Estus: kept in the slot exactly and counted on the master as information only.
        var dsr = Character(Game.Dsr, 1, "Warrior", [new(ItemCategory.Goods, 2700, 3), new(ItemCategory.Goods, 1000, 2)]);
        var ch = M.Import(dsr, Game.Dsr, "Warrior");
        Assert.Equal(3, ch.History[Game.Dsr].EstusItems!["estus.shard"]);
        Assert.DoesNotContain(ch.Inventory, i => i.Key == "estus.shard");
        var (p, r) = M.Plan(ch, Game.Dsr, 1, dsr);
        Assert.True(r.Ok);
        Assert.Contains(r.Kept, k => k.Id == 2700 && k.Quantity == 3);
        Assert.Contains(p.Items!, i => i.Id == 2700 && i.Quantity == 3);
    }
}

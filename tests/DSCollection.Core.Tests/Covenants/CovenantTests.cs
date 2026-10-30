using DSCollection.Core.Covenants;
using DSCollection.Core.Games.Dsr;
using DSCollection.Core.Model;
using DSCollection.Core.Tests.Saves;

namespace DSCollection.Core.Tests.Covenants;

/// <summary>Covenant tables, the per-game save reads (synthetic bytes and Michael's backups, read only) and the standing.</summary>
public sealed class CovenantTests
{
    [Theory]
    [InlineData(Game.Dsr, 9)]
    [InlineData(Game.Ds2, 9)]
    [InlineData(Game.Ds3, 9)]
    public void Shipped_tables_load_cleanly_with_every_covenant(Game game, int covenants)
    {
        var t = CovenantTable.Load(game);
        Assert.Empty(t.Problems);
        Assert.Equal(covenants, t.Covenants.Count);
        foreach (var c in t.Covenants)
        {
            Assert.Contains(c.Ranks, r => r.Rank == 0);
            Assert.All(c.Ranks.Where(r => r.Rank > 0), r => Assert.NotNull(r.Required));
            Assert.Contains("@", c.Source);
        }
    }

    [Fact]
    public void Dsr_ids_follow_the_save_byte_order()
    {
        var t = CovenantTable.Load(Game.Dsr);
        string[] names = ["Way of White", "Princess's Guard", "Warrior of Sunlight", "Darkwraith", "Path of the Dragon", "Gravelord Servant", "Forest Hunter", "Darkmoon Blade", "Chaos Servant"];
        for (int i = 0; i < names.Length; i++) Assert.Equal(names[i], t.Find(i + 1)!.Name);
        Assert.Equal([0, 10, 30, 80], t.Find(3)!.Ranks.Select(r => r.Required ?? 0));
    }

    [Fact]
    public void Ds3_ids_are_the_covenant_accessory_rows()
    {
        var t = CovenantTable.Load(Game.Ds3);
        Assert.Equal("Warrior of Sunlight", t.Find(10040)!.Name);
        Assert.Equal("Spears of the Church", t.Find(10090)!.Name);
        Assert.All(t.Covenants, c => Assert.InRange(c.Id, 10000, 19999));
    }

    [Fact]
    public void Parse_reports_bad_rows_instead_of_guessing()
    {
        var t = CovenantTable.Parse(Game.Dsr, [
            "covenant_id\tcovenant\trank\trequired\toffering\toffering_items\treward\treward_items\texclusive\tcodex\tnote\tsource",
            "x\tBad\t0\t\t\t\tNothing\t\t\t\t\ts@1",
            "3\tWarrior of Sunlight\t1\t10\tSunlight Medal\tgoods:375\tGreat Lightning Spear\tspell=5510\tyes\t\t\ts@1",
        ]);
        Assert.Equal(2, t.Problems.Count);
        Assert.Single(t.Covenants);
    }

    // ---- save reads on synthetic bytes ----

    [Fact]
    public void Dsr_reads_the_covenant_byte_relative_to_the_anchor()
    {
        var entry = new byte[0x1000];
        entry[DsrSaveLayout.Covenant] = 3;
        Assert.Equal(3, CovenantSave.Dsr(entry));
        entry[DsrSaveLayout.Covenant + 16] = 8;
        Assert.Equal(8, CovenantSave.Dsr(entry, 16));
        Assert.Null(CovenantSave.Dsr(new byte[0x10]));
    }

    [Fact]
    public void Ds2_reads_the_current_covenant_byte()
    {
        var entry = new byte[0x200];
        entry[CovenantSave.Ds2Covenant] = 4;
        Assert.Equal(4, CovenantSave.Ds2(entry));
    }

    [Fact]
    public void Ds3_garbage_slot_reads_as_unknown_not_a_covenant() => Assert.Null(CovenantSave.Ds3(new byte[0x40]));

    // ---- standing ----

    static InventoryItem Goods(int id, int n = 1) => new(ItemCategory.Goods, id, n);

    [Fact]
    public void Joined_covenant_is_rank_zero_until_a_covenant_only_reward_shows_more()
    {
        var t = CovenantTable.Load(Game.Dsr);
        var s = CovenantStanding.Build(t, 3, [Goods(375, 4)]);
        Assert.Equal("Warrior of Sunlight", s.Current!.Name);
        var p = s.CurrentProgress!;
        Assert.Equal(CovenantMembership.Current, p.Membership);
        Assert.Equal(0, p.RankFloor);
        Assert.Equal(4, p.TokensHeld);
        Assert.Equal(1, p.NextRank!.Rank);
        Assert.Equal(10, p.NextRank.Required);

        var ranked = CovenantStanding.Build(t, 3, [Goods(5510)]).CurrentProgress!;
        Assert.Equal(1, ranked.RankFloor);
        Assert.True(ranked.Rewards.Single(r => r.Rank.Rank == 0).Earned);
        Assert.False(ranked.Rewards.Single(r => r.Rank.Rank == 2).Earned);
    }

    [Fact]
    public void A_covenant_only_item_of_another_covenant_means_joined_before()
    {
        var s = CovenantStanding.Build(CovenantTable.Load(Game.Dsr), 0, [Goods(4510)]);
        Assert.Null(s.Current);
        var chaos = s.All.Single(p => p.Covenant.Id == 9);
        Assert.Equal(CovenantMembership.Former, chaos.Membership);
        Assert.Equal(2, chaos.RankFloor);
        Assert.All(s.All.Where(p => p.Covenant.Id != 9), p => Assert.Equal(CovenantMembership.None, p.Membership));
    }

    [Fact]
    public void Items_found_outside_the_covenant_are_held_but_prove_no_rank()
    {
        // DS2 Bell Keepers +1 gives a Titanite Slab, which is also found in the world.
        var s = CovenantStanding.Build(CovenantTable.Load(Game.Ds2), 0, [Goods(60990000)]);
        var bell = s.All.Single(p => p.Covenant.Name == "Bell Keepers");
        Assert.Equal(CovenantMembership.None, bell.Membership);
        var slab = bell.Rewards.Single(r => r.Rank.Rank == 1);
        Assert.True(slab.Held);
        Assert.False(slab.Earned);
    }

    [Fact]
    public void Ds3_covenant_items_read_as_other_match_ring_family()
    {
        Assert.True(new CovenantItem("ring", 20330).Matches(new InventoryItem(ItemCategory.Ring, 20330, 1)));
        Assert.True(new CovenantItem("ring", 10040).Matches(new InventoryItem(ItemCategory.Other, 10040, 1)));
        Assert.False(new CovenantItem("ring", 103).Matches(Goods(103)));
    }

    // ---- Michael's own saves (read only; skipped when the backup is not on this PC) ----

    [TestSavesFact]
    public void Dsr_knight_starts_in_the_way_of_white_and_the_others_in_none()
    {
        string path = Path.Combine(HumanityTests.Backup, "dsr", "DRAKS0005.sl2");
        string before = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(path)));
        Assert.Equal(1, CovenantSave.Read(Game.Dsr, path, 1)); // Plato, a Knight: Knights begin in the Way of White
        Assert.Equal(0, CovenantSave.Read(Game.Dsr, path, 2));
        Assert.Equal(0, CovenantSave.Read(Game.Dsr, path, 4));
        Assert.Null(CovenantSave.Read(Game.Dsr, path, 9));
        Assert.Equal(before, Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(path))));
    }

    [TestSavesFact]
    public void Ds2_characters_without_a_covenant_read_zero()
    {
        string path = Path.Combine(HumanityTests.Backup, "ds2s", "DS2SOFS0000.sl2");
        Assert.Equal(0, CovenantSave.Read(Game.Ds2, path, 1));
    }
}

using DSCollection.Core.Games.Ds3;
using DSCollection.Core.Games.Dsr;
using DSCollection.Core.Migration;
using DSCollection.Core.Model;
using static DSCollection.Core.Tests.Migration.TestData;

namespace DSCollection.Core.Tests.Migration;

/// <summary>The cross-game gear standard (data/items/gear-ports.tsv): GearPort's weapon and armour ports are the same
/// catalog items as their sources.</summary>
public class GearPortsTests
{
    static ItemCatalog C => Catalog;

    [Theory]
    // DS3 Lothric Knight Sword: DSR 7006000 (cloned from Long Sword 201000), DS2 9014000
    [InlineData("lothric-knight-sword", Game.Dsr, 7006000, ItemCategory.Weapon, 7006400)]
    [InlineData("lothric-knight-sword", Game.Ds2, 9014000, ItemCategory.Weapon, 9014000)]
    // DS1 Ghost Blade in DS3 (60,000,000 + 10,000k; a DS3 weapon id carries infusion and level)
    [InlineData("ghost-blade", Game.Ds3, 60000000, ItemCategory.Weapon, 60000005)]
    // DS2 Mytha's Bent Blade in DSR
    [InlineData("mythas-bent-blade", Game.Dsr, 7500000, ItemCategory.Weapon, 7500000)]
    // DS3 armour in DSR and DS2
    [InlineData("fallen-knight-helm", Game.Dsr, 8000000, ItemCategory.Armor, 8000000)]
    [InlineData("fallen-knight-helm", Game.Ds2, 23401100, ItemCategory.Armor, 23401100)]
    public void PortsAreModIdsOfTheirSourceRowAndReadBack(string key, Game game, int id, ItemCategory cat, int stored)
    {
        var it = C[key]!;
        Assert.False(it.For(game).Present);
        Assert.Equal(id, it.ModFor(game).Id);
        Assert.Equal(MappingSource.ModGearPort, it.ModFor(game).Source);
        Assert.True(it.ModFor(game).IsMod);
        Assert.Equal(key, C.Find(game, cat, stored)?.Item.Key);
    }

    /// <summary>Every port is attached to its row, unless the row already had an id in that game (a vanilla twin, or Bonfire
    /// Collection's DS2 row in DS3), or the source has no catalog row ("-").</summary>
    [Fact]
    public void EveryPortIsAttachedOrReported()
    {
        Assert.True(GearPorts.All.Count > 1000);
        int attached = 0;
        foreach (var p in GearPorts.All)
        {
            if (p.Key == "-") { Assert.Contains(C.LoadNotes, n => n.Contains($"gear port {p.Game} {p.Id} ")); continue; }
            var it = C[p.Key];
            Assert.NotNull(it);
            Assert.Equal(p.SourceId, it!.For(p.SourceGame).Id is int s && (s == p.SourceId || it.For(p.SourceGame).AltIds.Contains(p.SourceId)) ? p.SourceId : -1);
            if (it.ModFor(p.Game) is { Source: MappingSource.ModGearPort } m && m.Id == p.Id) attached++;
            else Assert.Contains(C.LoadNotes, n => n.Contains($"gear port {p.Game} {p.Id} "));
        }
        Assert.True(attached > 1400, $"{attached} attached");
        Assert.Empty(C.Collisions());
    }

    [Fact]
    public void Ds3WriterNamesKnowDs1Ports()
    {
        var n = new Ds3ItemNames();
        Assert.True(n.IsModWeaponRow(60000000));                // Ghost Blade
        Assert.False(n.IsVanillaWeaponRow(60000000));
        Assert.True(n.IsModArmorRow(110002000));                // Paladin Gauntlets
        Assert.Equal(2, n.ModArmorSlot(110002000));
    }

    [Fact]
    public void DsrPortsShareTheirTemplatesTableFacts()
    {
        // Lothric Knight Sword (7006000) was cloned from Long Sword (201000): same durability, maximum and infusability.
        var t = DsrItemTable.FindWeaponFamily(201000)!.Value;
        var p = DsrItemTable.FindWeaponFamily(7006400)!.Value;
        Assert.Equal((t.MaxUpgrade, t.Durability, t.Infusable), (p.MaxUpgrade, p.Durability, p.Infusable));
        Assert.Equal(7006000, p.Id);
        // Fallen Knight Helm (8000000) from Brass Helm 450000
        var a = DsrItemTable.Find(1, 8000000)!.Value;
        Assert.Equal(DsrItemTable.Find(1, 450000)!.Value.Durability, a.Durability);
        Assert.Null(DsrItemTable.Find(1, 7999000));   // not a port
    }

    [Fact]
    public void DsrRingPortsShareTheirTemplatesTableFacts()
    {
        // Young Dragon Ring (DSR 200, data/items/ring-ports.tsv) was cloned from Bellowing Dragoncrest Ring 115.
        var r = DsrItemTable.Find(2, 200)!.Value;
        Assert.Equal(200, r.Id);
        Assert.Equal(DsrItemTable.Find(2, 115)!.Value with { Id = 200 }, r);
        Assert.Null(DsrItemTable.Find(2, 199));   // not a port
    }

    [Fact]
    public void MigrationWritesPortsInsteadOfVaulting()
    {
        // A DS1 Ghost Blade +3 carried into DS3: written as GearPort's port 60000000 at +3 (the port's maximum is +5 in the
        // Bonfire Collection build, data/ref/ds3-weapon-max.tsv), not vaulted; and a DS2 Mytha's Bent Blade into DSR as 7500000.
        var dsr = Character(Game.Dsr, 1, "Warrior", [new InventoryItem(ItemCategory.Weapon, 102000, 1, 3)]);
        var ch = M.Import(dsr, Game.Dsr, "Warrior");
        var (p, r) = M.Plan(ch, Game.Ds3, 0, Character(Game.Ds3, 0, "Knight", []), new MigrationOptions { TargetClass = "Knight" });
        Assert.True(r.Ok, string.Join("; ", r.Problems));
        Assert.Contains(p.Items!, i => i.Id == 60000003 && i.Upgrade == 3 && i.CanonicalKey == "ghost-blade");
        Assert.DoesNotContain(r.Vaulted, v => v.Key == "ghost-blade");
        Assert.Contains(r.NeedsInGameCheck, c => c.Contains("GearPort"));

        var ds2 = Character(Game.Ds2, 1, "Warrior", [new InventoryItem(ItemCategory.Weapon, 1040000, 1)]);
        var ch2 = M.Import(ds2, Game.Ds2, "Warrior");
        var (p2, r2) = M.Plan(ch2, Game.Dsr, 1, Character(Game.Dsr, 1, "Warrior", []), new MigrationOptions { TargetClass = "Warrior" });
        Assert.True(r2.Ok, string.Join("; ", r2.Problems));
        Assert.Contains(p2.Items!, i => i.Id == 7500000 && i.CanonicalKey == "mythas-bent-blade");

        // With mod items off, both are vaulted as before.
        var (p3, r3) = M.Plan(ch, Game.Ds3, 0, Character(Game.Ds3, 0, "Knight", []), new MigrationOptions { TargetClass = "Knight", AllowModItems = false });
        Assert.DoesNotContain(p3.Items!, i => i.Id - i.Id % 100 == 60000000);
        Assert.Contains(r3.Vaulted, v => v.Key == "ghost-blade");
    }
}

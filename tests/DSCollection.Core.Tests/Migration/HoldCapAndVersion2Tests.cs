using DSCollection.Core.Migration;
using DSCollection.Core.Model;
using static DSCollection.Core.Tests.Migration.TestData;

namespace DSCollection.Core.Tests.Migration;

/// <summary>
/// Needs the Migrator.cs / LauncherCharacter.cs patch of the items round-4 thread (Migrator.StackLimit from the item
/// standard's max_num, Migrator.NormalizeKeys -> ItemCatalogUpgrade.UpgradeLauncherFile, CurrentFormatVersion 2). Add this
/// file to tests/DSCollection.Core.Tests/Migration/ together with that patch.
/// </summary>
public class HoldCapAndVersion2Tests
{
    [Fact]
    public void AStackAboveTheTargetRowsMaxNumIsHeldBackAndComesHomeWhole()
    {
        // DSR Firebomb x30 (DSR max_num 99) -> DS3 Firebomb 292 (DS3 max_num 20): 20 written, 10 stay on the master.
        var dsr = Character(Game.Dsr, 1, "Warrior", [new(ItemCategory.Goods, 292, 30), new(ItemCategory.Goods, 1000, 3)]);
        var ch = M.Import(dsr, Game.Dsr, "Warrior");
        var ds3 = Character(Game.Ds3, 0, "Knight", []);
        var (p, r) = M.Plan(ch, Game.Ds3, 0, ds3, new MigrationOptions { TargetClass = "Knight" });
        Assert.True(r.Ok, string.Join("; ", r.Problems));
        Assert.Single(p.Items!, i => i.Id == 292 && i.Quantity == 20);
        Assert.Contains(r.Lossy, l => l.Kind == "stack" && l.Detail.Contains("holds at most 20 (max_num in the item standard)"));
        Assert.DoesNotContain(r.NeedsInGameCheck, c => c.Contains("stack limit"));
        var rb = M.ReadBackDetailed(r.Committed!, Game.Ds3, AfterWrite(p, ds3));
        Assert.False(rb.Changed, string.Join("; ", rb.Notes));
        Assert.Equal(30, rb.Character.Inventory.Single(i => i.Key == "throw.firebomb").Quantity);
        var (home, rh) = M.Plan(rb.Character, Game.Dsr, 1, dsr);
        Assert.True(rh.Ok);
        Assert.Empty(rh.Lossy);
        Assert.Single(home.Items!, i => i.Id == 292 && i.Quantity == 30);
    }

    [Fact]
    public void AStackIsNeverPlannedAboveTheWritersCap()
    {
        // DSR Standard Arrow x150 -> DS2 Iron Arrow (max_num 999): Ds2SaveWriter takes at most 99 per stack.
        var dsr = Character(Game.Dsr, 1, "Warrior", [new(ItemCategory.Ammo, 2000000, 150)]);
        var ch = M.Import(dsr, Game.Dsr, "Warrior");
        var (p, r) = M.Plan(ch, Game.Ds2, 1, Character(Game.Ds2, 1, "Warrior", []), new MigrationOptions { TargetClass = "Warrior" });
        Assert.Single(p.Items!, i => i.Id == 60770000 && i.Quantity == 99);
        Assert.Contains(r.Lossy, l => l.Kind == "stack" && l.Detail.Contains("the writer's stack cap"));
    }

    [Fact]
    public void AVersion1FileIsReadUpgradedOnUseAndCommittedAsVersion2()
    {
        Assert.Equal(2, LauncherCharacter.CurrentFormatVersion);
        var dsr = Character(Game.Dsr, 1, "Warrior", [new(ItemCategory.Goods, 117, 1), new(ItemCategory.Goods, 1000, 3)]);
        var ch = M.Import(dsr, Game.Dsr, "Warrior");
        Assert.Equal(2, ch.FormatVersion);
        var v1 = LauncherCharacter.FromJson(ch.ToJson().Replace("\"formatVersion\": 2", "\"formatVersion\": 1"));
        Assert.Equal(1, v1.FormatVersion);
        var (_, r) = M.Plan(v1, Game.Dsr, 1, dsr);
        Assert.True(r.Ok, string.Join("; ", r.Problems));
        Assert.Contains(r.Notes, n => n.Contains("formatVersion 1 -> 2"));
        Assert.Equal(2, r.Committed!.FormatVersion);
        Assert.Equal(2, LauncherCharacter.FromJson(r.Committed.ToJson()).FormatVersion);
        var rb = M.ReadBackDetailed(v1, Game.Dsr, dsr);
        Assert.False(rb.Changed, string.Join("; ", rb.Notes));
        Assert.Equal(2, rb.Character.FormatVersion);
        Assert.Equal(1, v1.FormatVersion);   // Plan and ReadBack never change the master they are given
        Assert.Throws<InvalidDataException>(() => LauncherCharacter.FromJson(ch.ToJson().Replace("\"formatVersion\": 2", "\"formatVersion\": 3")));
    }
}

using DSCollection.Core.Migration;
using DSCollection.Core.Model;
using static DSCollection.Core.Tests.Migration.TestData;

namespace DSCollection.Core.Tests.Migration;

/// <summary>
/// Attuned spells carried by <see cref="Migrator.Plan"/> (WritePlan.Attuned): a DS3-attuned list becomes the same spells in
/// DS2 or DSR (shared rows or GearPort ports), skipping spells with no counterpart (DSR since 2026-11-05,
/// docs/research/dsr-attunement.md). Synthetic characters; the GearPort cross-check skips when GearPort's output is absent.
/// </summary>
public class AttunementMigrationTests
{
    const int SoulArrow = 1300000, FarronDart = 1200000, Heal = 3500000;
    static readonly InventoryItem Estus = new(ItemCategory.Goods, 151, 3);

    static GameCharacter Ds3Sorcerer(params int[] attuned) => Character(Game.Ds3, 0, "Sorcerer",
        [.. attuned.Select(id => new InventoryItem(ItemCategory.Spell, id, 1)), Estus],
        new Loadout([null, null, null], [null, null, null], null, null, null, null, [null, null, null, null], [.. attuned.Select(x => (int?)x)]));

    static GameCharacter Ds2Slot() => Character(Game.Ds2, 1, "Sorcerer", [new InventoryItem(ItemCategory.Goods, 60155000, 1)]);

    static (WritePlan Plan, MigrationReport Report) PlanTo(Game target, params int[] attuned)
    {
        var ch = M.Import(Ds3Sorcerer(attuned), Game.Ds3, "Sorcerer");
        return target switch
        {
            Game.Ds2 => M.Plan(ch, Game.Ds2, 1, Ds2Slot(), new MigrationOptions { TargetClass = "Sorcerer" }),
            Game.Dsr => M.Plan(ch, Game.Dsr, 1, Character(Game.Dsr, 1, "Sorcerer", [new InventoryItem(ItemCategory.Goods, 201, 5)]), new MigrationOptions { TargetClass = "Sorcerer" }),
            _ => M.Plan(ch, Game.Ds3, 0, Ds3Sorcerer(attuned)),
        };
    }

    [Fact]
    public void Ds3AttunedSpellsBecomeTheSameSpellsInDs2InOrder()
    {
        var (plan, report) = PlanTo(Game.Ds2, FarronDart, SoulArrow, Heal);
        Assert.True(report.Ok, string.Join("; ", report.Problems));
        var ds2 = plan.Attuned!.ToList();
        // Soul Arrow and Heal are DS2's own rows; Farron Dart is a GearPort port (a DS2 pack id), all written as items too.
        Assert.Equal(3, ds2.Count);
        Assert.Equal(31010000, ds2[1]);
        Assert.All(ds2, id => Assert.Contains(plan.Items!, p => p.Category == ItemCategory.Spell && p.Id == id));
        Assert.DoesNotContain(report.Lossy, l => l.Kind == "attunement");
    }

    /// <summary>A DS3 attuned list of a native spell, a DS1 port and a DS2 port (data/items/spell-ports.tsv) goes to DS2 and
    /// back unchanged: Soul Arrow 1300000 -> 31010000, Pursuers 4007000 -> 34870000 (the Collection's DS1 port in DS2),
    /// Soul Flash 8005000 -> 31300000 (DS2's own) -> 1300000, 4007000, 8005000.</summary>
    [Fact]
    public void Ds3PortsGoToDs2AndBack()
    {
        int[] ds3 = [SoulArrow, 4007000, 8005000];
        var original = Ds3Sorcerer(ds3);
        var ch = M.Import(original, Game.Ds3, "Sorcerer");
        var (p1, r1) = M.Plan(ch, Game.Ds2, 1, Ds2Slot(), new MigrationOptions { TargetClass = "Sorcerer" });
        Assert.True(r1.Ok, string.Join("; ", r1.Problems));
        Assert.Equal([31010000, 34870000, 31300000], p1.Attuned);
        Assert.DoesNotContain(r1.Lossy, l => l.Kind == "attunement");
        // what the DS2 slot reads after the write: the planned items and these spells attuned
        var after = AfterWrite(p1, Ds2Slot());
        after = after with { Equipped = (after.Equipped ?? Empty(Game.Ds2)) with { Spells = [.. p1.Attuned!.Select(x => (int?)x)] } };
        var rb = M.ReadBackDetailed(r1.Committed!, Game.Ds2, after);
        Assert.Empty(rb.Problems);
        var (p2, r2) = M.Plan(rb.Character, Game.Ds3, 0, original);
        Assert.True(r2.Ok, string.Join("; ", r2.Problems));
        Assert.Equal(ds3, p2.Attuned);
    }

    [Fact]
    public void BackIntoDs3KeepsTheDs3Ids()
    {
        var (plan, report) = PlanTo(Game.Ds3, FarronDart, SoulArrow);
        Assert.True(report.Ok, string.Join("; ", report.Problems));
        Assert.Equal([FarronDart, SoulArrow], plan.Attuned);
    }

    [Fact]
    public void Ds3AttunedSpellsBecomeTheSameSpellsInDsr()
    {
        // Since 2026-11-05 the DSR writer writes attunement (docs/research/dsr-attunement.md): Soul Arrow and Heal are DSR's
        // own spells 3000 and 5000, written as items and attuned in order.
        var (plan, report) = PlanTo(Game.Dsr, SoulArrow, Heal);
        Assert.True(report.Ok, string.Join("; ", report.Problems));
        Assert.Equal([3000, 5000], plan.Attuned);
        Assert.All(plan.Attuned!, id => Assert.Contains(plan.Items!, p => p.Category == ItemCategory.Spell && p.Id == id));
        Assert.DoesNotContain(report.Lossy, l => l.Kind == "attunement");
    }

    /// <summary>One shared character's attuned list with native spells and DS3 DLC spells that DSR lacks (GearPort ports,
    /// data/items/spell-ports.tsv) goes to DSR, to DS2 and back to DS3 with the same spells in order: Soul Arrow, Frozen
    /// Weapon (DSR port 3990), Floating Chaos (4990), Lightning Arrow (5990); the kit boots p12/p13 cast these ports from a
    /// save the DSR writer attuned (docs/research/dsr-attunement.md).</summary>
    [Fact]
    public void Ds3PortsAttunedGoToDsrAndDs2AndBack()
    {
        int[] ds3 = [SoulArrow, 1313000, 2457000, 3509000];
        var original = Ds3Sorcerer(ds3);
        var ch = M.Import(original, Game.Ds3, "Sorcerer");

        var (pr, rr) = M.Plan(ch, Game.Dsr, 1, Character(Game.Dsr, 1, "Sorcerer", [new InventoryItem(ItemCategory.Goods, 201, 5)]), new MigrationOptions { TargetClass = "Sorcerer" });
        Assert.True(rr.Ok, string.Join("; ", rr.Problems));
        Assert.Equal([3000, 3990, 4990, 5990], pr.Attuned);
        Assert.All(pr.Attuned!, id => Assert.Contains(pr.Items!, p => p.Category == ItemCategory.Spell && p.Id == id));
        Assert.DoesNotContain(rr.Lossy, l => l.Kind == "attunement");

        var (p2, r2) = M.Plan(ch, Game.Ds2, 1, Ds2Slot(), new MigrationOptions { TargetClass = "Sorcerer" });
        Assert.True(r2.Ok, string.Join("; ", r2.Problems));
        Assert.Equal(4, p2.Attuned!.Count);
        Assert.All(p2.Attuned!, id => Assert.Contains(p2.Items!, p => p.Category == ItemCategory.Spell && p.Id == id));

        // what the DSR slot reads after the write (the planned items, these spells attuned), back into DS3: the same ids
        var after = AfterWrite(pr, Character(Game.Dsr, 1, "Sorcerer", [new InventoryItem(ItemCategory.Goods, 201, 5)]));
        after = after with { Equipped = (after.Equipped ?? Empty(Game.Dsr)) with { Spells = [.. pr.Attuned!.Select(x => (int?)x)] } };
        var rb = M.ReadBackDetailed(rr.Committed!, Game.Dsr, after);
        Assert.Empty(rb.Problems);
        var (p3, r3) = M.Plan(rb.Character, Game.Ds3, 0, original);
        Assert.True(r3.Ok, string.Join("; ", r3.Problems));
        Assert.Equal(ds3, p3.Attuned);
    }

    [Fact]
    public void ASpellWithNoCounterpartIsSkippedWithAWarning()
    {
        // A DS3 goods id that is no catalog row: imported as native-only, never written to DS2, so it cannot be attuned there.
        var (plan, report) = PlanTo(Game.Ds2, SoulArrow, 1999000);
        Assert.True(report.Ok, string.Join("; ", report.Problems));
        Assert.Equal([31010000], plan.Attuned);
    }

    /// <summary>Every DS3 spell GearPort ports to DS2 (out\ds2\spells.tsv, result ok or shared) is attuned in DS2 as GearPort's
    /// DS2 item id, or as the DS2 id its catalog row is written as when that row is shared with DS1 and carries the
    /// Collection's DS1 port (Magic Shield 31650000 rather than GearPort's 31350000: the spell must be held as written).
    /// A DS3 id that is no catalog row (cut spells such as Combustion) is not attuned.</summary>
    [Fact]
    public void Ds3ToDs2MatchesGearPortsTable()
    {
        string tsv = Path.GetFullPath(Path.Combine(RepoRoot, "..", "GearPort", "out", "ds2", "spells.tsv"));
        if (!File.Exists(tsv)) return; // GearPort's output is not in this checkout
        var rows = File.ReadLines(tsv).Skip(1).Select(l => l.Split('\t')).Where(f => f.Length > 3 && f[2] is "ok" or "shared")
            .Select(f => (Ds3: int.Parse(f[0]), Name: f[1], Ds2: int.Parse(f[3]))).ToList();
        Assert.NotEmpty(rows);
        int same = 0, viaDs1Port = 0, notCatalog = 0;
        var wrong = new List<string>();
        foreach (var chunk in rows.Chunk(14))
        {
            var (plan, report) = PlanTo(Game.Ds2, [.. chunk.Select(r => r.Ds3)]);
            Assert.True(report.Ok, string.Join("; ", report.Problems));
            var got = plan.Attuned?.ToList() ?? [];
            Assert.All(got, id => Assert.Contains(plan.Items!, p => p.Category == ItemCategory.Spell && p.Id == id));
            foreach (var r in chunk)
            {
                var row = Catalog.Find(Game.Ds3, new InventoryItem(ItemCategory.Spell, r.Ds3, 1))?.Item;
                int? catalogDs2 = row == null ? null : row.For(Game.Ds2).Id ?? row.ModFor(Game.Ds2).Id;
                if (got.Contains(r.Ds2)) same++;
                else if (row == null && !got.Contains(r.Ds2)) notCatalog++;
                else if (catalogDs2 is int c && got.Contains(c) && SpellPorts.Get(Game.Ds2, c)?.Source.StartsWith("Collection DS1 port") == true) viaDs1Port++;
                else wrong.Add($"{r.Ds3} {r.Name}: GearPort {r.Ds2}, catalog {catalogDs2}, attuned [{string.Join(",", got)}]");
            }
        }
        Assert.True(wrong.Count == 0, $"{wrong.Count} spell(s) attuned as neither GearPort's DS2 id nor the catalog's DS1 port: {string.Join("; ", wrong)}");
        Assert.Equal(rows.Count, same + viaDs1Port + notCatalog);
        Assert.True(same > rows.Count / 2, $"only {same} of {rows.Count} attuned as GearPort's id ({viaDs1Port} via the DS1 port, {notCatalog} not in the catalog)");
    }
}

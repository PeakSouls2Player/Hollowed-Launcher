using System.Security.Cryptography;
using DSCollection.Core.Migration;
using DSCollection.Core.Model;
using DSCollection.Core.Stats;
using static DSCollection.Core.Tests.Migration.TestData;

namespace DSCollection.Core.Tests.Migration;

/// <summary>Migration on Michael's real saves (read-only). Skipped when data/saves is absent.</summary>
public class MigrationSaveTests
{
    static readonly (Game Game, string File)[] Saves =
    [
        (Game.Dsr, "DRAKS0005.sl2"), (Game.Ds2, "DS2SOFS0000.sl2"), (Game.Ds3, "DS30000.sl2"), (Game.Ds3, "BonfireCollection.sl2"),
    ];

    static IEnumerable<(Game Game, string File, GameCharacter C, string? Class)> All()
    {
        foreach (var (g, f) in Saves)
            foreach (var c in MigrationSaves.Read(g, Save(f)))
                yield return (g, f, c, MigrationSaves.StartingClass(g, Save(f), c.Slot));
    }

    [SavesFact]
    public void EveryRealCharacterRoundTripsIntoItsOwnSlotUnchanged()
    {
        var before = Saves.ToDictionary(s => s.File, s => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Save(s.File)))));
        int imported = 0;
        foreach (var (g, f, c, cls) in All())
        {
            Assert.NotNull(cls);
            LauncherCharacter ch;
            try { ch = M.Import(c, g, cls!); }
            catch (MigrationRefusedException)
            {
                // DS2 slot 4 (all stats 1, an edited character) is refused by StatTranslator, as in milestone 1.
                Assert.Equal((Game.Ds2, 4), (g, c.Slot));
                continue;
            }
            imported++;
            var (plan, report) = M.Plan(ch, g, c.Slot, c);
            Assert.True(report.Ok, $"{f} slot {c.Slot}: {string.Join("; ", report.Problems)}");
            Assert.True(report.Lossy.Count == 0, $"{f} slot {c.Slot}: {string.Join("; ", report.Lossy)}");
            Assert.Equal(StatTranslator.StatsOf(c), plan.Stats);
            Assert.Equal(c.SoulLevel, plan.SoulLevel);
            Assert.Equal(c.Souls, plan.Souls);
            var held = c.Inventory.Where(i => !i.InStorage).Select(i => $"{i.Category}:{i.Id}x{i.Quantity}+{i.Upgrade}{i.Infusion}").Order().ToArray();
            var planned = plan.Items!.Select(i => $"{i.Category}:{i.Id}x{i.Quantity}+{i.Upgrade}{i.Infusion}").Order().ToArray();
            Assert.Equal(held, planned);
            // Equipment comes back to the same ids.
            var after = AfterWrite(plan, c);
            Assert.Equal(c.Equipped!.RightHand, after.Equipped!.RightHand);
            Assert.Equal(c.Equipped.LeftHand, after.Equipped.LeftHand);
            Assert.Equal((c.Equipped.Head, c.Equipped.Chest, c.Equipped.Hands, c.Equipped.Legs), (after.Equipped.Head, after.Equipped.Chest, after.Equipped.Hands, after.Equipped.Legs));
            Assert.Equal(c.Equipped.Rings, after.Equipped.Rings);
            // Reading the unchanged slot back changes nothing.
            var rb = M.ReadBackDetailed(report.Committed!, g, after);
            Assert.Empty(rb.Problems);
            Assert.False(rb.Changed, $"{f} slot {c.Slot}: {string.Join("; ", rb.Notes)}");
        }
        Assert.Equal(14, imported);   // 5 DSR + 3 DS2 + 3 DS3 + 3 BonfireCollection
        foreach (var (_, f) in Saves)
            Assert.Equal(before[f], Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Save(f)))));
    }

    [SavesFact]
    public void MikebtcGoesToDs3WithHisBattleAxeAndDs3KeepsItsEstus()
    {
        var mike = MigrationSaves.Read(Game.Dsr, Save("DRAKS0005.sl2")).Single(c => c.Name == "MIKEBTC");
        var ch = M.Import(mike, Game.Dsr, MigrationSaves.StartingClass(Game.Dsr, Save("DRAKS0005.sl2"), mike.Slot)!);
        Assert.Contains(ch.Inventory, i => i.Key == "battle-axe" && i.Native.Level == 3);   // Michael confirmed Battle Axe +3 in game
        var target = MigrationSaves.Read(Game.Ds3, Save("DS30000.sl2")).Single(c => c.Slot == 1);
        var cls = MigrationSaves.StartingClass(Game.Ds3, Save("DS30000.sl2"), 1);
        var (plan, report) = M.Plan(ch, Game.Ds3, 1, target, new MigrationOptions { TargetClass = cls });
        Assert.True(report.Ok, string.Join("; ", report.Problems));
        var axe = plan.Items!.Single(i => i.CanonicalKey == "battle-axe");
        Assert.Equal((7010002, 2), (axe.Id, axe.Upgrade));
        Assert.Equal(axe, plan.Items![plan.Equipped!.RightHand[0]!.Value]);
        // DS3's own Estus and Darksign stay; no DSR key or Estus crosses.
        foreach (var t in target.Inventory.Where(i => !i.InStorage && Catalog.Find(Game.Ds3, i)?.Item.Scope == ItemScope.GameBound))
            Assert.Contains(plan.Items!, p => p.Category == t.Category && p.Id == t.Id && p.Quantity == t.Quantity);
        Assert.DoesNotContain(plan.Items!, p => p.CanonicalKey is "master-key" or "estus-flask-drained" or "darksign-goods");
        // Everything the master holds is written or vaulted.
        Assert.Equal(ch.Inventory.Count, report.Written.Count + report.Vaulted.Count);
        // MWP's own shared gear is displaced into the vault, not deleted.
        Assert.NotEmpty(report.Committed!.Vault(Game.Ds3).Displaced);
    }

    [SavesFact]
    public void MikebtcToDs3AndBackLosesNothing()
    {
        // A -> B -> A on real data: MIKEBTC (DSR) into DS3 slot 1, read back unchanged, then planned into his own DSR slot.
        var mike = MigrationSaves.Read(Game.Dsr, Save("DRAKS0005.sl2")).Single(c => c.Name == "MIKEBTC");
        var ch = M.Import(mike, Game.Dsr, MigrationSaves.StartingClass(Game.Dsr, Save("DRAKS0005.sl2"), mike.Slot)!);
        var target = MigrationSaves.Read(Game.Ds3, Save("DS30000.sl2")).Single(c => c.Slot == 1);
        var (p3, r3) = M.Plan(ch, Game.Ds3, 1, target, new MigrationOptions { TargetClass = MigrationSaves.StartingClass(Game.Ds3, Save("DS30000.sl2"), 1) });
        Assert.True(r3.Ok, string.Join("; ", r3.Problems));
        Assert.NotEmpty(r3.Vaulted);                                     // some DSR items have no DS3 id
        var inDs3 = AfterWrite(p3, target);
        var rb = M.ReadBackDetailed(r3.Committed!, Game.Ds3, inDs3);
        Assert.Empty(rb.Problems);
        Assert.False(rb.Changed, string.Join("; ", rb.Notes));          // an untouched slot changes nothing, not even a stack's origin

        var (p1, r1) = M.Plan(rb.Character, Game.Dsr, mike.Slot, mike);
        Assert.True(r1.Ok, string.Join("; ", r1.Problems));
        Assert.Empty(r1.Vaulted);
        Assert.True(r1.Lossy.Count == 0, string.Join("; ", r1.Lossy));
        static string[] Held(IEnumerable<(ItemCategory C, int Id, int Q, int U, string? I)> xs) => xs.Select(i => $"{i.C}:{i.Id}x{i.Q}+{i.U}{i.I}").Order().ToArray();
        Assert.Equal(Held(mike.Inventory.Where(i => !i.InStorage).Select(i => (i.Category, i.Id, i.Quantity, i.Upgrade, i.Infusion))),
            Held(p1.Items!.Select(i => (i.Category, i.Id, i.Quantity, i.Upgrade, i.Infusion))));
        var back = AfterWrite(p1, mike);
        Assert.Equal(mike.Equipped!.RightHand, back.Equipped!.RightHand);
        Assert.Equal(mike.Equipped.LeftHand, back.Equipped.LeftHand);
        Assert.Equal(mike.Equipped.Rings, back.Equipped.Rings);
        Assert.Equal((mike.Equipped.Head, mike.Equipped.Chest, mike.Equipped.Hands, mike.Equipped.Legs), (back.Equipped.Head, back.Equipped.Chest, back.Equipped.Hands, back.Equipped.Legs));
    }

    [SavesFact]
    public void EveryItemInTheRealSavesIsKnownOrVaulted()
    {
        var unknown = new List<string>();
        foreach (var (g, f, c, _) in All())
            foreach (var i in c.Inventory)
                if (Catalog.Find(g, i) == null) unknown.Add($"{f} slot {c.Slot}: {i.Category} {i.Id} {i.Name}");
        // Observed: DS2 60357000 and 60358000 (unnamed goods, no row name in DS2S ItemParam) are the only unknown ids;
        // they stay in their slot (kept) and in the DS2 vault.
        Assert.All(unknown, u => Assert.Matches("DS2SOFS0000.sl2 slot [2-4]: Goods 6035[78]000", u));
    }
}

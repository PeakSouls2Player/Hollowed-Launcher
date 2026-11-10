using System.Text.RegularExpressions;
using DSCollection.Core.Migration;
using DSCollection.Core.Model;

namespace DSCollection.Core.Tests.Migration;

public class ItemCatalogTests
{
    static ItemCatalog C => TestData.Catalog;

    [Fact]
    public void CatalogFilesAreUpToDate()
    {
        // The TSVs under data/items are generated from data/ref; this fails when someone edits one by hand or changes the
        // builder without regenerating. Regenerate: DSC_REGEN_CATALOG=1 dotnet test --filter CatalogFilesAreUpToDate
        var r = ItemCatalogBuilder.Build(TestData.RepoRoot);
        var files = ItemCatalogBuilder.Render(r);
        string dir = Path.Combine(TestData.RepoRoot, "data", "items");
        if (Environment.GetEnvironmentVariable("DSC_REGEN_CATALOG") == "1")
            foreach (var (name, text) in files) File.WriteAllText(Path.Combine(dir, name), text);
        foreach (var (name, text) in files)
            Assert.True(ReadLf(Path.Combine(dir, name)) == text, $"data/items/{name} is out of date; regenerate it (see the test)");

        // spell-ports.tsv: every spell GearPort ported, from GearPort's out folder next to the repo (skipped without it)
        string gearPortOut = Path.GetFullPath(Path.Combine(TestData.RepoRoot, "..", "GearPort", "out"));
        if (!Directory.Exists(gearPortOut)) return;
        string portsPath = Path.Combine(dir, SpellPorts.RelativePath["data/items/".Length..]);
        var current = SpellPorts.Parse(File.ReadLines(portsPath));
        string ports = SpellPortsFromGearPort.Render(SpellPortsFromGearPort.Read(gearPortOut, ItemCatalog.Load(Path.Combine(dir, "master-items.tsv"))), current);
        if (Environment.GetEnvironmentVariable("DSC_REGEN_CATALOG") == "1") File.WriteAllText(portsPath, ports);
        Assert.True(ReadLf(portsPath) == ports, "data/items/spell-ports.tsv is out of date with GearPort's out folder; regenerate it (see the test)");

        // gear-ports.tsv: every weapon/armour row GearPort ported (the cross-game gear standard)
        string gearPath = Path.Combine(dir, GearPorts.RelativePath["data/items/".Length..]);
        string gear = GearPortsFromGearPort.Render(GearPortsFromGearPort.Read(gearPortOut, ItemCatalog.Load(Path.Combine(dir, "master-items.tsv"))));
        if (Environment.GetEnvironmentVariable("DSC_REGEN_CATALOG") == "1") File.WriteAllText(gearPath, gear);
        Assert.True(File.Exists(gearPath) && ReadLf(gearPath) == gear, "data/items/gear-ports.tsv is out of date with GearPort's out folder; regenerate it (see the test)");
    }

    // A checkout with core.autocrlf has the generated LF files as CRLF: only the content counts.
    static string ReadLf(string path) => File.ReadAllText(path).Replace("\r\n", "\n");

    [Fact]
    public void KeysAreUniqueKebabCaseAndEveryRowHasAnId()
    {
        Assert.True(C.Items.Count > 2000);
        // master-items.tsv keys are kebab-case; item-standard.tsv ids are dotted kebab-case (soul.200, ring.equip-load).
        var kebab = new Regex("^[a-z0-9]+(-[a-z0-9]+)*$");
        var dotted = new Regex("^[a-z0-9]+(-[a-z0-9]+)*(\\.[a-z0-9]+(-[a-z0-9]+)*)+$");
        foreach (var i in C.Items)
        {
            Assert.Matches(i.Standard == null ? kebab : dotted, i.Key);
            Assert.True(i.InGame(Game.Dsr) || i.InGame(Game.Ds2) || i.InGame(Game.Ds3) || i.Standard!.Natives.Any(n => n.Id != null), i.Key);
        }
        Assert.Equal(C.Items.Count, C.Items.Select(i => i.Key).Distinct().Count());
    }

    [Fact]
    public void NoIdIsClaimedByTwoRows()
    {
        Assert.Empty(C.Collisions());
    }

    [Fact]
    public void ChainsDs1ToDs3ThroughDs2()
    {
        var axe = C["battle-axe"]!;
        Assert.Equal(701000, axe.Dsr.Id);
        Assert.Equal(2010000, axe.Ds2.Id);
        Assert.Equal(MappingSource.VanillaSameItem, axe.Ds2.Source);   // Michael's ds1-to-ds2-item-map
        Assert.Equal(7010000, axe.Ds3.Id);
        Assert.Equal(MappingSource.NameMatch, axe.Ds3.Source);
        Assert.Equal(40810000, axe.Ds3Mod.Id);                          // Michael's ds2-weapon-rows (Bonfire Collection)
        Assert.Equal(MappingSource.ModBonfire, axe.Ds3Mod.Source);
        Assert.Equal((15, 10, 10), (axe.Dsr.MaxUpgrade, axe.Ds2.MaxUpgrade, axe.Ds3.MaxUpgrade));
    }

    [Fact]
    public void FindsEveryReaderIdConvention()
    {
        // DSR weapon: base + infusion path * 100 (the reader keeps the path, drops the level): Lightning Battle Axe.
        Assert.Equal("battle-axe", C.Find(Game.Dsr, ItemCategory.Weapon, 701200)!.Item.Key);
        // DS3 weapon: base + infusion * 100 + level: Deep Battle Axe +1 (sl2-analyzer's example 7010901).
        Assert.Equal("battle-axe", C.Find(Game.Ds3, ItemCategory.Weapon, 7010901)!.Item.Key);
        // DS2: ItemParam ids, armor too (ArmorParam + 10,000,000).
        Assert.Equal("battle-axe", C.Find(Game.Ds2, ItemCategory.Weapon, 2010000)!.Item.Key);
        Assert.Equal("tseldora-cap", C.Find(Game.Ds2, ItemCategory.Armor, 22460100)!.Item.Key);
        // DS3 mod row (Bonfire Collection) reads as the same canonical item.
        var hit = C.Find(Game.Ds3, ItemCategory.Weapon, 40810000)!;
        Assert.Equal("battle-axe", hit.Item.Key);
        Assert.True(hit.IsMod);
        // DSR ids repeat across params: 100 is Havel's Ring and White Sign Soapstone (the standard keys on native_kind too).
        Assert.Equal("ring.equip-load", C.Find(Game.Dsr, ItemCategory.Ring, 100)!.Item.Key);
        Assert.Equal("mp.white-soapstone", C.Find(Game.Dsr, ItemCategory.Goods, 100)!.Item.Key);
        // DS3 covenants are read as Other (ring family). Covenant items are each game's own: DS3 Blade of the Darkmoon and
        // the DSR Darkmoon Blade Covenant Ring are two game-bound items, never linked.
        var cov = C.Find(Game.Ds3, ItemCategory.Other, 10000)!;
        Assert.Equal("covenant.ds3.blade-of-the-darkmoon", cov.Item.Key);
        Assert.Equal(ItemScope.GameBound, cov.Item.Scope);
        Assert.Null(cov.Item.Dsr.Id);
        Assert.Equal("covenant.ds1.darkmoon-blade-covenant-ring", C.Find(Game.Dsr, ItemCategory.Ring, 102)!.Item.Key);
    }

    [Fact]
    public void GameBoundItemsNeverLinkByNameFalseFriends()
    {
        // DS2 'Tower Key' and DS3 'Tower Key' open different doors: two rows, no cross ids.
        var ds2 = C.Find(Game.Ds2, ItemCategory.Goods, 52400000)!.Item;
        var ds3 = C.Find(Game.Ds3, ItemCategory.Goods, 2013)!.Item;
        Assert.NotEqual(ds2.Key, ds3.Key);
        Assert.False(ds2.For(Game.Ds3).Present);
        Assert.Equal(ItemScope.GameBound, ds2.Scope);
        foreach (int estus in new[] { 150, 151, 170, 190, 211 })
            Assert.Equal(ItemScope.GameBound, C.Find(Game.Ds3, ItemCategory.Goods, estus)!.Item.Scope);
        Assert.Equal(ItemScope.GameBound, C.Find(Game.Dsr, ItemCategory.Goods, 201)!.Item.Scope);    // DSR Estus (owned, estus)
        Assert.Equal(ItemScope.GameBound, C.Find(Game.Dsr, ItemCategory.Goods, 2100)!.Item.Scope);   // Master Key (world)
        // The standard makes Darksign one item in all three games (rule same), so it is shared now.
        Assert.Equal("tool.darksign", C.Find(Game.Dsr, ItemCategory.Goods, 117)!.Item.Key);
        Assert.Equal(ItemScope.Shared, C.Find(Game.Dsr, ItemCategory.Goods, 117)!.Item.Scope);
        Assert.Equal(ItemScope.GameBound, C.Find(Game.Ds2, ItemCategory.Goods, 60155000)!.Item.Scope);
        // Game-bound rows carry no name-matched ids.
        Assert.DoesNotContain(C.Items, i => i.Scope == ItemScope.GameBound && ItemCatalog.AllGames.Any(g => i.For(g).Source == MappingSource.NameMatch));
    }

    [Fact]
    public void Ds2CarriesNoEchoesOfLordranIds()
    {
        // The Collection's DS2 pack is vanilla DS2 + GearPort (2026-11-03): ids that existed only with Echoes of Lordran
        // (seen in Michael's DS2 save: 7204000, 8103000, 54014000) are not in the catalog, and no row keeps an Echoes source.
        Assert.False(ItemCatalog.EchoesContentInDs2);
        // 2026-11-09: the Collection ports DS1 gear into DS2 itself (Echoes' porter code on DSR data, Lordran.Tools
        // collection-ds1-gear), with the same id scheme, so 7204000 (Balder Side Sword) and 8103000 are Collection rows now
        foreach (int id in new[] { 7204000, 8103000 })
            Assert.Equal(MappingSource.ModGearPort, C.Find(Game.Ds2, ItemCategory.Weapon, id)!.Item.Ds2Mod.Source);
        Assert.Null(C.Find(Game.Ds2, ItemCategory.Goods, 54014000));
        Assert.DoesNotContain(C.Items, i => i.Ds2Mod.Source is MappingSource.ModEchoes or MappingSource.ModEchoesInferred);
        Assert.All(C.Items.Where(i => i.Ds2Mod.Present), i => Assert.Equal(MappingSource.ModGearPort, i.Ds2Mod.Source));
        // The item standard's Echoes DS2 rows (rings 43M, goods 52M+, arrows 66M) go too: before, they were still found and
        // written (the 11-03 boot put Silver Pendant 52220000, Binoculars 52371000 and DS1 rings back into DS2 slot 4).
        // (2026-11-10: except the DS1 rings at 43M and DS1 goods at 52M that the Collection pack now has itself, listed in
        // ring-ports.tsv and goods-ports.tsv: Silver Pendant 52220000 and Binoculars 52371000 among them)
        Assert.DoesNotContain(C.Items, i => i.Standard?.In(Game.Ds2).Any(n => (n.IsMod || n.Inferred) && !(n.Id is int id && (RingPorts.Get(Game.Ds2, id) != null || GoodsPorts.Get(Game.Ds2, id) != null))) == true);
        Assert.Equal(MappingSource.ModGearPort, C.Find(Game.Ds2, ItemCategory.Ring, 43143000)!.Item.Ds2Mod.Source);
        Assert.True(DSCollection.Core.Games.Ds2.Ds2ItemTypes.InGame(43143000));
        foreach (var (cat, id) in new[] { (ItemCategory.Goods, 52109000), (ItemCategory.Goods, 52384000), (ItemCategory.Goods, 66010000), (ItemCategory.Ammo, 66010000) })
            Assert.Null(C.Find(Game.Ds2, cat, id));
        Assert.Contains(52384000, C.ExcludedDs2Ids);
        Assert.Equal(MappingSource.ModGearPort, C.Find(Game.Ds2, ItemCategory.Goods, 52220000)!.Item.Ds2Mod.Source);
        // The 20 DS1-only spells are the Collection's own DS2 ports (SpellPorter output on DSR data, merged into the pack by
        // Ds2Collection\ds1spells, 2026-11-03): in the catalog as GearPort-style mod ids and in the pack's item types.
        foreach (int id in new[] { 31650000, 32550000, 33525000, 34860000 })
        {
            Assert.NotNull(C.Find(Game.Ds2, ItemCategory.Spell, id));
            Assert.True(DSCollection.Core.Games.Ds2.Ds2ItemTypes.InGame(id));
        }
        // ...while every GearPort spell port of DS2 is in the pack.
        Assert.All(C.Items.Where(i => i.Ds2Mod.Present), i => Assert.True(DSCollection.Core.Games.Ds2.Ds2ItemTypes.InGame(i.Ds2Mod.Id!.Value), i.Key));
    }

    [Fact]
    public void CategoriesAndUpgradeMaxima()
    {
        Assert.Equal(CatalogCategory.Weapon, C["dragonslayer-greatbow"]!.Category);   // DS3 keeps greatbows in the 13M catalyst range
        Assert.Equal(0, C["sorcerers-catalyst"]!.Dsr.MaxUpgrade);                       // DS1 catalysts cannot be reinforced
        Assert.Equal(15, C["pyromancy-flame"]!.Dsr.MaxUpgrade);
        Assert.Equal(5, C["drake-sword"]!.Dsr.MaxUpgrade);                              // special: no infusion rows
        Assert.Equal(0, C["ring.equip-load"]!.Ds3.MaxUpgrade);
        Assert.All(C.Items.Where(i => i.Category == CatalogCategory.Armor && i.Ds3.Present), i => Assert.Equal(0, i.Ds3.MaxUpgrade));
    }

    [Fact]
    public void CoverageLinesAddUp()
    {
        var r = ItemCatalogBuilder.Build(TestData.RepoRoot);
        Assert.Equal(6, r.Coverage.Select(c => (c.From, c.To)).Distinct().Count());
        foreach (var c in r.Coverage)
        {
            Assert.InRange(c.Mapped, 0, c.Items);
            Assert.Equal(c.Unmapped, r.Unmapped.Count(u => u.From == c.From && u.To == c.To && u.Category == c.Category));
        }
        // DS2 weapons and armor all reach DS3 through Bonfire Collection or a vanilla twin.
        var w = r.Coverage.Single(c => c.From == Game.Ds2 && c.To == Game.Ds3 && c.Category == "weapon");
        Assert.True(w.Unmapped <= 2, $"{w.Unmapped} DS2 weapons have no DS3 row");
    }

    [Fact]
    public void TsvRoundTrips()
    {
        var text = ItemCatalog.ToTsv(C.Items);
        var again = ItemCatalog.ParseTsv(text.Split('\n'));
        // the rows of ports of cut spells come from spell-ports.tsv, not from master-items.tsv
        Assert.Equal(C.Items.Count(i => !SpellPorts.IsPortOnly(i)), again.Count);
        Assert.Equal(text, ItemCatalog.ToTsv(again));
    }

    [Fact]
    public void LoaderRefusesBrokenRows()
    {
        var header = string.Join('\t', ItemCatalog.Columns);
        string Row(string key, string scope, string dsrId) =>
            string.Join('\t', ItemCatalog.Columns.Select(c => c switch
            {
                "canonical_key" => key, "category" => "ring", "scope" => scope, "display_name" => "X", "dsr_id" => dsrId,
                "dsr_source" => dsrId.Length > 0 ? "native" : "", _ => "",
            }));
        Assert.Throws<InvalidDataException>(() => ItemCatalog.ParseTsv([header, Row("x", "everywhere", "1")]));
        Assert.Throws<InvalidDataException>(() => ItemCatalog.ParseTsv([header, Row("x", "shared", "")]));
        Assert.Throws<InvalidDataException>(() => new ItemCatalog(ItemCatalog.ParseTsv([header, Row("x", "shared", "1"), Row("x", "shared", "2")])));
        Assert.Throws<InvalidDataException>(() => ItemCatalog.ParseTsv(["canonical_key\tcategory"]));
    }
}

public class UpgradeRulesTests
{
    [Theory]
    [InlineData(3, 15, 10, 2)]    // MIKEBTC's Battle Axe +3 in DSR -> DS3 +2
    [InlineData(1, 15, 10, 1)]    // never rounds a reinforced weapon down to +0
    [InlineData(15, 15, 10, 10)]
    [InlineData(5, 10, 15, 8)]    // 7.5 rounds away from zero
    [InlineData(5, 5, 10, 10)]    // a maxed special stays maxed
    [InlineData(0, 15, 10, 0)]
    [InlineData(4, 10, 0, 0)]     // target cannot be reinforced
    public void MapsLevelsAsAFractionOfTheMaximum(int level, int fromMax, int toMax, int expected) =>
        Assert.Equal(expected, UpgradeRules.MapLevel(level, fromMax, toMax));

    [Fact]
    public void InfusionTableHandlesFalseFriends()
    {
        // DS1 Crystal (more physical damage) is not DS3 Crystal (INT magic): the closest is Raw (Michael 2026-11-10, closest match).
        Assert.Equal("Raw", UpgradeRules.MapInfusion(Game.Dsr, "Crystal", Game.Ds3).Infusion);
        Assert.Equal("Occult", UpgradeRules.MapInfusion(Game.Ds3, "Deep", Game.Dsr).Infusion);
        Assert.Equal("Lightning", UpgradeRules.MapInfusion(Game.Dsr, "Divine", Game.Ds2).Infusion);
        Assert.Equal("Enchanted", UpgradeRules.MapInfusion(Game.Ds3, "Crystal", Game.Dsr).Infusion);
        Assert.Equal("Blood", UpgradeRules.MapInfusion(Game.Ds2, "Bleed", Game.Ds3).Infusion);
        Assert.Equal("Lightning", UpgradeRules.MapInfusion(Game.Dsr, "Lightning", Game.Ds2).Infusion);
        Assert.Null(UpgradeRules.MapInfusion(Game.Ds3, "Heavy", Game.Dsr).Infusion);
        // Every name in the table is a real infusion name of its game (readers' lists).
        foreach (var r in UpgradeRules.InfusionTable)
        {
            Assert.True(UpgradeRules.InfusionIndex(r.Game, r.Name) > 0, $"{r.Game} {r.Name}");
            foreach (var (g, n) in new[] { (Game.Dsr, r.Dsr), (Game.Ds2, r.Ds2), (Game.Ds3, r.Ds3) })
                if (n != null) Assert.True(UpgradeRules.InfusionIndex(g, n) > 0, $"{g} {n}");
        }
    }

    [Fact]
    public void DsrInfusionPathsHaveTheirOwnMaximum()
    {
        var axe = TestData.Catalog["battle-axe"]!;
        Assert.Equal(15, UpgradeRules.MaxLevel(Game.Dsr, axe, null));
        Assert.Equal(5, UpgradeRules.MaxLevel(Game.Dsr, axe, "Lightning"));
        Assert.Equal(10, UpgradeRules.MaxLevel(Game.Dsr, axe, "Magic"));
        Assert.Equal(10, UpgradeRules.MaxLevel(Game.Ds3, axe, "Sharp"));
    }
}

using DSCollection.Core.Games.Ds2;
using DSCollection.Core.Migration;
using DSCollection.Core.Model;
using DSCollection.Core.Tests.Saves;
using L = DSCollection.Core.Games.Ds2.Ds2SaveLayout;

namespace DSCollection.Core.Tests.Writers;

/// <summary>
/// Ds2SaveWriter's item-type guard (Ds2WriterOptions.ItemTypes, data/ref/ds2-item-types.tsv): no record outside the
/// Collection's DS2 pack is kept or written, every kept record goes to the list its type says, and the written slot is
/// checked against the table. On copies of the 2026-10-02 backup save (only read). The 11-03 boot wrote Echoes ids back into
/// DS2 slot 4 through records the plan kept.
/// </summary>
public sealed class Ds2ItemTypeGuardTests : IDisposable
{
    const int Slot = 1;
    const int SpellPort = 31_330_000; // a GearPort DS3->DS2 spell port (data/items/spell-ports.tsv)
    readonly string _dir = Directory.CreateTempSubdirectory("dsc-ds2-types-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    string Input()
    {
        string to = Path.Combine(_dir, "in.sl2");
        if (!File.Exists(to)) File.Copy(Path.Combine(HumanityTests.Backup, "ds2s", "DS2SOFS0000.sl2"), to);
        return to;
    }

    /// <summary>The records of a slot, in save order: (id, in the key list).</summary>
    static List<(int Id, bool Key)> Records(string path, int slot)
    {
        byte[] c = Ds2SaveFile.Open(path).Character(slot)!;
        var list = new List<(int, bool)>();
        foreach (var (key, start, cap) in new[] { (false, L.InventoryStart, L.InventoryCapacity), (true, L.KeyInventoryStart, L.KeyInventoryCapacity) })
            for (int p = 0; p < cap; p++)
            {
                var span = c.AsSpan(start + L.RecordSize * p, L.RecordSize);
                if (span.ContainsAnyExcept((byte)0)) list.Add((BitConverter.ToInt32(span), key));
            }
        return list;
    }

    /// <summary>The real table, plus every id the slot holds typed as the list it sits in (so only the test's change matters).</summary>
    static Dictionary<int, byte> TypesFor(string path, int slot)
    {
        var t = new Dictionary<int, byte>(Ds2ItemTypes.Table!);
        foreach (var (id, key) in Records(path, slot))
            if (!t.TryGetValue(id, out byte c) || (c == Ds2ItemTypes.KeyCate) != key) t[id] = key ? Ds2ItemTypes.KeyCate : (byte)8;
        return t;
    }

    /// <summary>A goods record of the main list that the slot holds once (not Estus).</summary>
    static int MainGoods(string path, int slot) => Records(path, slot)
        .Where(r => !r.Key && Ds2ItemNames.Categorize(r.Id) == ItemCategory.Goods && r.Id is not (>= 60_155_000 and < 60_156_100))
        .GroupBy(r => r.Id).First(g => g.Count() == 1).Key;

    [TestSavesFact]
    public void AKeptIdOutsideThePackLeavesTheSlotAndIsReportedDisplaced()
    {
        string input = Input(), output = Path.Combine(_dir, "out.sl2");
        int victim = MainGoods(input, Slot);
        var types = TypesFor(input, Slot);
        types.Remove(victim);
        var r = new Ds2SaveWriter(options: new Ds2WriterOptions { ItemTypes = types }).Write(input, output, Ds2SaveWriter.CurrentPlan(input, Slot));
        Assert.True(r.Ok, string.Join("; ", r.Problems));
        Assert.Contains(r.Warnings, w => w.StartsWith("displaced:") && w.Contains(victim.ToString()));
        Assert.DoesNotContain(Records(output, Slot), x => x.Id == victim);
        Assert.Equal(Records(input, Slot).Count - 1, Records(output, Slot).Count);
        Assert.Contains(r.Checks, c => c.Contains("every record is an item of the Collection's DS2"));
    }

    [TestSavesFact]
    public void AKeyTypedRecordInTheMainListIsMovedToTheKeyList()
    {
        string input = Input(), output = Path.Combine(_dir, "out.sl2");
        int moved = MainGoods(input, Slot);
        var types = TypesFor(input, Slot);
        types[moved] = Ds2ItemTypes.KeyCate;
        var r = new Ds2SaveWriter(options: new Ds2WriterOptions { ItemTypes = types }).Write(input, output, Ds2SaveWriter.CurrentPlan(input, Slot));
        Assert.True(r.Ok, string.Join("; ", r.Problems));
        Assert.Contains(r.Warnings, w => w.StartsWith("moved:") && w.Contains(moved.ToString()));
        Assert.Contains((moved, true), Records(output, Slot));
        Assert.DoesNotContain((moved, false), Records(output, Slot));
        Assert.Equal(Records(input, Slot).Count, Records(output, Slot).Count);
    }

    [TestSavesFact]
    public void ASpellPortIsWrittenWhenThePackHasItAndVaultedWhenItDoesNot()
    {
        string input = Input();
        Assert.True(SpellPorts.Contains(Game.Ds2, SpellPort));
        var cur = Ds2SaveWriter.CurrentPlan(input, Slot);
        var plan = cur with { Items = [.. cur.Items!, new PlannedItem(ItemCategory.Spell, SpellPort, 1)] };
        var types = TypesFor(input, Slot);
        Assert.True(types.ContainsKey(SpellPort)); // the Collection's pack has GearPort's ports

        string withPort = Path.Combine(_dir, "port.sl2");
        var r1 = new Ds2SaveWriter(options: new Ds2WriterOptions { ItemTypes = types }).Write(input, withPort, plan);
        Assert.True(r1.Ok, string.Join("; ", r1.Problems));
        Assert.Contains((SpellPort, false), Records(withPort, Slot));

        types.Remove(SpellPort);
        string without = Path.Combine(_dir, "noport.sl2");
        var r2 = new Ds2SaveWriter(options: new Ds2WriterOptions { ItemTypes = types }).Write(input, without, plan);
        Assert.True(r2.Ok, string.Join("; ", r2.Problems));
        Assert.Contains(r2.Warnings, w => w.StartsWith("lossy:") && w.Contains(SpellPort.ToString()));
        Assert.DoesNotContain(Records(without, Slot), x => x.Id == SpellPort);
    }

    [TestSavesFact]
    public void ALoadoutSlotOfADroppedItemIsLeftEmpty()
    {
        string input = Input(), output = Path.Combine(_dir, "out.sl2");
        var cur = Ds2SaveWriter.CurrentPlan(input, Slot);
        int? hand = cur.Equipped!.RightHand.FirstOrDefault(i => i != null);
        Assert.NotNull(hand);
        int weapon = cur.Items![hand!.Value].Id;
        var types = TypesFor(input, Slot);
        types.Remove(weapon);
        var r = new Ds2SaveWriter(options: new Ds2WriterOptions { ItemTypes = types }).Write(input, output, cur);
        Assert.True(r.Ok, string.Join("; ", r.Problems));
        Assert.Contains(r.Warnings, w => w.Contains("loadout slot(s)"));
        Assert.DoesNotContain(Records(output, Slot), x => x.Id == weapon);
        Assert.DoesNotContain(new Ds2SaveReader().ReadSlot(Ds2SaveFile.Open(output), Slot)!.Equipped!.RightHand, id => id == weapon);
    }
}

/// <summary>
/// What the DS2 writer refuses goes back to the master: <see cref="WriteResult.NotWritten"/> names the plan items left out and
/// <see cref="Migrator.VaultNotWritten"/> moves their master entries from the link's written snapshot to the DS2 vault (a
/// read-back would otherwise take them as used up). And the main-list cap: the bag, not the layout (Ds2WriterOptions.MainListCapacity).
/// </summary>
public sealed class Ds2WriterRefusalTests : IDisposable
{
    const int Slot = 1;
    readonly string _dir = Directory.CreateTempSubdirectory("dsc-ds2-refused-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    string Input()
    {
        string to = Path.Combine(_dir, "in.sl2");
        if (!File.Exists(to)) File.Copy(Path.Combine(HumanityTests.Backup, "ds2s", "DS2SOFS0000.sl2"), to);
        return to;
    }

    /// <summary>The real table plus every id the slot holds, in the list it sits in.</summary>
    static Dictionary<int, byte> TypesFor(WritePlan cur, string path, int slot)
    {
        var t = new Dictionary<int, byte>(Ds2ItemTypes.Table!);
        byte[] c = Ds2SaveFile.Open(path).Character(slot)!;
        foreach (var (key, start, cap) in new[] { (false, L.InventoryStart, L.InventoryCapacity), (true, L.KeyInventoryStart, L.KeyInventoryCapacity) })
            for (int p = 0; p < cap; p++)
            {
                var span = c.AsSpan(start + L.RecordSize * p, L.RecordSize);
                if (!span.ContainsAnyExcept((byte)0)) continue;
                int id = BitConverter.ToInt32(span);
                if (!t.TryGetValue(id, out byte k) || (k == Ds2ItemTypes.KeyCate) != key) t[id] = key ? Ds2ItemTypes.KeyCate : (byte)8;
            }
        return t;
    }

    [TestSavesFact]
    public void NotWrittenNamesThePlanItemsTheTypeGuardLeftOut()
    {
        string input = Input();
        var cur = Ds2SaveWriter.CurrentPlan(input, Slot);
        const int Foreign = 31_330_000;
        var plan = cur with { Items = [.. cur.Items!, new PlannedItem(ItemCategory.Spell, Foreign, 1)] };
        var types = TypesFor(cur, input, Slot);

        var ok = new Ds2SaveWriter(options: new Ds2WriterOptions { ItemTypes = types }).Write(input, Path.Combine(_dir, "a.sl2"), plan);
        Assert.True(ok.Ok, string.Join("; ", ok.Problems));
        Assert.Empty(ok.NotWritten);

        types.Remove(Foreign);
        var r = new Ds2SaveWriter(options: new Ds2WriterOptions { ItemTypes = types }).Write(input, Path.Combine(_dir, "b.sl2"), plan);
        Assert.True(r.Ok, string.Join("; ", r.Problems));
        Assert.Equal([plan.Items!.Count - 1], r.NotWritten);
    }

    [Fact]
    public void VaultNotWrittenMovesTheRefusedEntriesFromTheSnapshotToTheVault()
    {
        var ch = new LauncherCharacter { Name = "T" };
        ch.Inventory.Add(new LauncherItem { Uid = 1, Key = "spell:soul-arrow", Quantity = 1 });
        ch.Inventory.Add(new LauncherItem { Uid = 2, Key = "spell:echo", Quantity = 1 });
        ch.Links[Game.Ds2] = new GameLink
        {
            Slot = 4,
            WrittenItems =
            [
                new WrittenItem { Uid = 1, Key = "spell:soul-arrow", Category = ItemCategory.Spell, Id = 31_010_000, Quantity = 1 },
                new WrittenItem { Uid = 2, Key = "spell:echo", Category = ItemCategory.Spell, Id = 39_999_000, Quantity = 1 },
            ],
        };
        var report = new MigrationReport
        {
            Ok = true, Target = Game.Ds2, Slot = 4, Committed = ch,
            Written = new Dictionary<int, int> { [1] = 0, [2] = 1 },
        };
        var wr = new WriteResult(true, "out.sl2", [], [], [], []) { NotWritten = [1] };

        var moved = Migrator.VaultNotWritten(report, wr);

        Assert.Equal(2, Assert.Single(moved).Uid);
        Assert.Equal([1], ch.Links[Game.Ds2].WrittenItems.Select(w => w.Uid));
        var held = Assert.Single(ch.Vault(Game.Ds2).Held);
        Assert.Equal((2, "spell:echo"), (held.Uid, held.Key));
        Assert.Contains("39999000", held.Reason);
        Assert.Equal(2, ch.Inventory.Count); // nothing leaves the master
        Assert.Empty(Migrator.VaultNotWritten(report, new WriteResult(true, "out.sl2", [], [], [], [])));
    }

    /// <summary>The slot's plan with copies of one of its weapons appended until the main list holds <paramref name="main"/> records.</summary>
    static WritePlan Padded(WritePlan cur, IReadOnlyDictionary<int, byte> types, int main)
    {
        var weapon = cur.Items!.First(i => i.Category == ItemCategory.Weapon);
        int have = cur.Items!.Count(i => types[i.Id] != Ds2ItemTypes.KeyCate);
        return cur with { Items = [.. cur.Items!, .. Enumerable.Repeat(weapon with { Upgrade = 0, Infusion = null }, main - have)] };
    }

    [TestSavesFact]
    public void TheDefaultMainListCapIsTheVanillaBag()
    {
        string input = Input();
        var cur = Ds2SaveWriter.CurrentPlan(input, Slot);
        var types = TypesFor(cur, input, Slot);
        var opt = new Ds2WriterOptions { ItemTypes = types };
        Assert.Equal(Ds2WriterOptions.VanillaMainListCapacity, opt.MainListCapacity);

        var at = new Ds2SaveWriter(options: opt).Write(input, Path.Combine(_dir, "at.sl2"), Padded(cur, opt.ItemTypes!, Ds2WriterOptions.VanillaMainListCapacity));
        Assert.True(at.Ok, string.Join("; ", at.Problems));
        var over = new Ds2SaveWriter(options: opt).Write(input, Path.Combine(_dir, "over.sl2"), Padded(cur, opt.ItemTypes!, Ds2WriterOptions.VanillaMainListCapacity + 1));
        Assert.False(over.Ok);
        Assert.Contains(over.Problems, p => p == $"{Ds2WriterOptions.VanillaMainListCapacity + 1} items for the main inventory list, which holds {Ds2WriterOptions.VanillaMainListCapacity}");
        Assert.False(File.Exists(Path.Combine(_dir, "over.sl2")));
    }

    [TestSavesFact]
    public void TheCollectionMainListCapIsTheInvcapBag()
    {
        string input = Input();
        var cur = Ds2SaveWriter.CurrentPlan(input, Slot);
        var opt = new Ds2WriterOptions { ItemTypes = TypesFor(cur, input, Slot), MainListCapacity = Ds2WriterOptions.CollectionMainListCapacity };
        Assert.True(Ds2WriterOptions.CollectionMainListCapacity < L.InventoryCapacity);

        var vanillaOver = new Ds2SaveWriter(options: opt).Write(input, Path.Combine(_dir, "v.sl2"), Padded(cur, opt.ItemTypes!, Ds2WriterOptions.VanillaMainListCapacity + 1));
        Assert.True(vanillaOver.Ok, string.Join("; ", vanillaOver.Problems));
        var at = new Ds2SaveWriter(options: opt).Write(input, Path.Combine(_dir, "at.sl2"), Padded(cur, opt.ItemTypes!, Ds2WriterOptions.CollectionMainListCapacity));
        Assert.True(at.Ok, string.Join("; ", at.Problems));
        var over = new Ds2SaveWriter(options: opt).Write(input, Path.Combine(_dir, "over.sl2"), Padded(cur, opt.ItemTypes!, Ds2WriterOptions.CollectionMainListCapacity + 1));
        Assert.False(over.Ok);
        Assert.Contains(over.Problems, p => p == $"{Ds2WriterOptions.CollectionMainListCapacity + 1} items for the main inventory list, which holds {Ds2WriterOptions.CollectionMainListCapacity}");
    }
}

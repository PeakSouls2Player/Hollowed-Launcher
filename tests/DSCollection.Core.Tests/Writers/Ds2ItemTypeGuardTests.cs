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

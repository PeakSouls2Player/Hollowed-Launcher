using System.Buffers.Binary;
using DSCollection.Core.Games.Dsr;
using DSCollection.Core.Migration;
using DSCollection.Core.Model;

namespace DSCollection.Core.Tests.Writers;

// DSR attunement (docs/research/dsr-attunement.md). The record at slot +0xE364 was decoded from game-written saves of the
// GearPort DSR kit boots (2026-11-05). The round-trip tests run on kit boot p12's game-written save (play-after.sl2: MP on
// slot 1, the 10 DS3 ports, vanilla spells, Soul Arrow copies 3005 / 3950; the game rewrote the record to (4990, 12)
// (5990, 18) (3000, 90) after two removals at the bonfire). The file derives from Michael's save, so it stays outside the
// repo: DSRW_KIT names it (default: the kit's own folder); the tests skip without it. Its bytes are never written: the
// writer reads a temp copy.

public sealed class DsrKitFactAttribute : FactAttribute
{
    public DsrKitFactAttribute()
    {
        if (!File.Exists(DsrKit.Path)) Skip = $"no DSR kit save at {DsrKit.Path} (DSRW_KIT)";
    }
}

static class DsrKit
{
    public static string Path { get; } = Environment.GetEnvironmentVariable("DSRW_KIT") is { Length: > 0 } p ? p
        : @"C:\Modding\GearPort\_transfer\dsr-kit\aw\p12-pad\play-after.sl2";

    /// <summary>The 12 (id, X) pairs and the i32 after them, decoded without the product's code (DsrIndep's offsets).</summary>
    public static ((int Id, int X)[] Pairs, int Selected) Read(byte[] slot) =>
        (Enumerable.Range(0, 12).Select(k => (DsrIndep.I32(slot, DsrIndep.Attune + 8 * k), DsrIndep.I32(slot, DsrIndep.Attune + 8 * k + 4))).ToArray(),
         DsrIndep.I32(slot, DsrIndep.Attune + 96));

    public static string Copy()
    {
        string dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"dsc-dsratt-{Environment.ProcessId}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        string dst = System.IO.Path.Combine(dir, "kit.sl2");
        File.Copy(Path, dst);
        File.SetAttributes(dst, FileAttributes.ReadOnly);
        return dst;
    }
}

public sealed class DsrAttunementTests
{
    static readonly DsrItemNames Names = new();
    readonly DsrSaveWriter _w = new(Names, new DsrWriterOptions { AllowModIds = true });
    readonly DsrSaveWriter _wNoMods = new(Names);

    [Fact]
    public void AttunementSlotsFollowTheDs1Table()
    {
        // ATN 52 -> 10 slots is OBSERVED (kit boot p11's slot bar); the steps are DS1's table.
        Assert.Equal(0, DsrSaveWriter.AttunementSlots(9));
        Assert.Equal(1, DsrSaveWriter.AttunementSlots(10));
        Assert.Equal(2, DsrSaveWriter.AttunementSlots(12));
        Assert.Equal(5, DsrSaveWriter.AttunementSlots(19));
        Assert.Equal(9, DsrSaveWriter.AttunementSlots(49));
        Assert.Equal(10, DsrSaveWriter.AttunementSlots(50));
        Assert.Equal(10, DsrSaveWriter.AttunementSlots(52));
        Assert.Equal(10, DsrSaveWriter.AttunementSlots(99));
        Assert.Equal(0xE364, DsrSaveLayout.Attuned);
        Assert.Equal(0xE3C4, DsrSaveLayout.AttunedSelected);
    }

    [DsrKitFact]
    public void TheGameWrittenRecordReadsAsIdAndThreeTimesTheUses()
    {
        var slot = DsrIndep.Open(File.ReadAllBytes(DsrKit.Path))[0].Plain;
        var (pairs, sel) = DsrKit.Read(slot);
        // p12 shots: Floating Chaos 4 uses, Lightning Arrow 6, Soul Arrow 30 (none cast before the save).
        Assert.Equal([(4990, 12), (5990, 18), (3000, 90)], pairs.Take(3).ToArray());
        Assert.All(pairs.Skip(3), p => Assert.Equal((-1, 0), p));
        Assert.Equal(0, sel);
        Assert.Equal([4990, 5990, 3000], DsrSaveWriter.ReadAttuned(slot));
    }

    [DsrKitFact]
    public void SameAttunedListIsByteIdenticalAndKeepsTheGamesUses()
    {
        string input = DsrKit.Copy();
        string output = input + ".same.sl2";
        var r = _w.Write(input, output, new WritePlan { Game = Game.Dsr, Slot = 1, Attuned = [4990, 5990, 3000] });
        Assert.True(r.Ok, string.Join(" | ", r.Problems));
        Assert.Equal(File.ReadAllBytes(input), File.ReadAllBytes(output));
    }

    [DsrKitFact]
    public void WrittenAttunementRoundTrips()
    {
        string input = DsrKit.Copy();
        byte[] raw = File.ReadAllBytes(input);
        var c0 = DsrIndep.Open(raw)[0].Plain;
        int[] want = [5990, 3000, 3990, 3060, 3980, 4990];   // ports, vanilla Soul Arrow and Soul Spear (held in the kit)
        string output = input + ".att.sl2";
        var r = _w.Write(input, output, new WritePlan { Game = Game.Dsr, Slot = 1, Attuned = want });
        Assert.True(r.Ok, string.Join(" | ", r.Problems));
        Assert.Contains(r.Warnings, x => x.Contains("INFERRED"));

        byte[] outRaw = File.ReadAllBytes(output);
        var e0 = DsrIndep.Open(raw); var e1 = DsrIndep.Open(outRaw);
        Assert.All(e1, e => Assert.True(e.Md5Ok, e.Name));
        var c1 = e1[0].Plain;
        var (pairs, sel) = DsrKit.Read(c1);
        // no pair holds the same spell as before at the same place (4990/5990/3000 -> 5990/3000/3990), so every one is
        // written (id, 0), the form p12 loaded at full uses; the rest (-1, 0)
        Assert.Equal([(5990, 0), (3000, 0), (3990, 0), (3060, 0), (3980, 0), (4990, 0)], pairs.Take(6).ToArray());
        Assert.All(pairs.Skip(6), p => Assert.Equal((-1, 0), p));
        Assert.Equal(0, sel);

        // only the attunement block of slot 1 changed; every other entry decrypts identical, IVs and places kept
        for (int i = 1; i < e0.Count; i++) Assert.Equal(e0[i].Plain, e1[i].Plain);
        for (int i = 0; i < e0.Count; i++) { Assert.Equal(e0[i].Offset, e1[i].Offset); Assert.Equal(e0[i].Size, e1[i].Size); Assert.Equal(e0[i].Iv, e1[i].Iv); }
        for (int b = 0; b < c0.Length; b++)
            if (c0[b] != c1[b]) Assert.True(b >= DsrIndep.Attune && b < DsrIndep.Attune + 100, $"byte +0x{b:X} changed outside the attunement record");

        // the product's reader of the record agrees, and writing the read-back list again changes nothing
        Assert.Equal(want, DsrSaveWriter.ReadAttuned(c1));
        string again = output + ".again.sl2";
        var r2 = _w.Write(output, again, new WritePlan { Game = Game.Dsr, Slot = 1, Attuned = want });
        Assert.True(r2.Ok, string.Join(" | ", r2.Problems));
        Assert.Equal(outRaw, File.ReadAllBytes(again));

        // clearing it: every pair (-1, 0), selected -1
        string cleared = output + ".clear.sl2";
        var r3 = _w.Write(output, cleared, new WritePlan { Game = Game.Dsr, Slot = 1, Attuned = [] });
        Assert.True(r3.Ok, string.Join(" | ", r3.Problems));
        var (pc, sc) = DsrKit.Read(DsrIndep.Open(File.ReadAllBytes(cleared))[0].Plain);
        Assert.All(pc, p => Assert.Equal((-1, 0), p));
        Assert.Equal(-1, sc);
    }

    [DsrKitFact]
    public void AttunedUsesAreWrittenAsThreeTimesTheUses()
    {
        // run 22 dc05 (2026-11-17): (3000, 0) loads with no uses (no cast before a rest); AttunedUses writes the game's form
        string input = DsrKit.Copy();
        string output = input + ".uses.sl2";
        var r = _w.Write(input, output, new WritePlan { Game = Game.Dsr, Slot = 1, Attuned = [3000, 5990], AttunedUses = new Dictionary<int, int> { [3000] = 30 } });
        Assert.True(r.Ok, string.Join(" | ", r.Problems));
        var e1 = DsrIndep.Open(File.ReadAllBytes(output));
        Assert.All(e1, e => Assert.True(e.Md5Ok, e.Name));
        var (pairs, sel) = DsrKit.Read(e1[0].Plain);
        // 5990 was already pair 1 in the kit (5990, 18): not in AttunedUses, so the game's uses stay
        Assert.Equal([(3000, 90), (5990, 18)], pairs.Take(2).ToArray());
        Assert.All(pairs.Skip(2), p => Assert.Equal((-1, 0), p));
        Assert.Equal(0, sel);

        var bad = _w.Write(input, input + ".bad.sl2", new WritePlan { Game = Game.Dsr, Slot = 1, Attuned = [3000], AttunedUses = new Dictionary<int, int> { [5990] = 6 } });
        Assert.False(bad.Ok);
        Assert.False(File.Exists(input + ".bad.sl2"));
    }

    [DsrKitFact]
    public void BadAttunedListsAreRefusedAndNothingIsWritten()
    {
        string input = DsrKit.Copy();
        void Refused(DsrSaveWriter w, IReadOnlyList<int> att, string why)
        {
            string o = input + $".bad-{Guid.NewGuid():N}.sl2";
            var r = w.Write(input, o, new WritePlan { Game = Game.Dsr, Slot = 1, Attuned = att });
            Assert.False(r.Ok, $"{why}: accepted");
            Assert.Contains(r.Problems, p => p.Contains("Attuned"));
            Assert.False(File.Exists(o), $"{why}: a file was written");
        }
        Refused(_w, Enumerable.Repeat(3000, 1).Concat([3060, 3030, 3100, 4000, 5000, 3990, 3980, 3970, 3960, 4990, 4980, 4970]).ToList(), "13 spells");
        Refused(_w, [3000, 3000], "duplicate");
        Refused(_w, [3010], "Great Soul Arrow is not held");
        Refused(_w, [200], "a goods id that is no spell");
        Refused(_wNoMods, [3990], "a port without AllowModIds");
    }

    [DsrKitFact]
    public void APlanWithoutAttunedLeavesTheRecordAlone()
    {
        string input = DsrKit.Copy();
        string o = input + ".souls.sl2";
        var r = _w.Write(input, o, new WritePlan { Game = Game.Dsr, Slot = 1, Souls = 1234 });
        Assert.True(r.Ok, string.Join(" | ", r.Problems));
        var c0 = DsrIndep.Open(File.ReadAllBytes(input))[0].Plain;
        var c1 = DsrIndep.Open(File.ReadAllBytes(o))[0].Plain;
        Assert.True(c0.AsSpan(DsrIndep.Attune, 100).SequenceEqual(c1.AsSpan(DsrIndep.Attune, 100)));
    }
}

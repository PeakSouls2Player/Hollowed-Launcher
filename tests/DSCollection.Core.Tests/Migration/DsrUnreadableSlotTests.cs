using DSCollection.Cli;
using DSCollection.Core.Games.Dsr;
using DSCollection.Core.Saves;
using L = DSCollection.Core.Games.Dsr.DsrSaveLayout;

namespace DSCollection.Core.Tests.Migration;

/// <summary>
/// A DSR slot full of noise (round 3, observed by the saveapi verifier on a copy of DRAKS0005.sl2 with slot 5's entry
/// overwritten): DsrSaveReader threw OverflowException from its checked attribute sum (DsrSaveReader.cs, ReadSlot), which
/// dsc's catch lists do not expect, so every dsc command on that file exited 134. The reader now reports the slot as
/// unreadable (InvalidDataException, a slot failure for SaveReaders and dsc show), and the other slots read as before.
/// Synthetic saves only, built in memory or in a temp folder. (In Migration/ because this thread owns only that test folder.)
/// </summary>
public sealed class DsrUnreadableSlotTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("dsc-dsrnoise-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    static DsrSyntheticCharacter Good(string name) => new(name, [11, 8, 12, 13, 13, 11, 9, 9], 4, 0, 0, 0, 0, 0, 60,
        [], [-1, -1, -1, -1, -1, -1, -1, -1, -1, -1], []);

    /// <summary>
    /// A synthetic DRAKS0005.sl2 with characters in slots 1-3, then slot 2's entry (USER_DATA001) replaced by a valid
    /// encrypted entry (good MD5, right length prefix) whose 0x60000 data bytes are seeded random noise. The load menu still
    /// marks slot 2 used, as on the corrupted copy round 3 saw.
    /// </summary>
    static byte[] NoiseInSlot2(int seed)
    {
        var raw = DsrSyntheticSave.Build(new Dictionary<int, DsrSyntheticCharacter> { [1] = Good("ONE"), [2] = Good("TWO"), [3] = Good("THREE") });
        var noise = new byte[L.ExpectedDataLength];
        new Random(seed).NextBytes(noise);
        var entry = DsrSaveCrypto.EncryptEntry(noise);
        Assert.Equal(L.EntryStride, entry.Length);
        entry.CopyTo(raw, L.FirstEntryDataOffset + 1 * L.EntryStride);
        return raw;
    }

    [Theory]
    [InlineData(1)]
    [InlineData(7)]
    [InlineData(2026)]
    public void A_noise_filled_slot_is_reported_unreadable_and_the_others_still_read(int seed)
    {
        var file = DsrSaveFile.Parse(NoiseInSlot2(seed));
        Assert.Empty(file.Problems);   // the container is valid: only the slot's content is noise
        var reader = new DsrSaveReader();
        Assert.True(DsrSaveReader.IsSlotOccupied(file, 2));
        Assert.Null(DsrSaveReader.FindAnchor(file.Character(2)!));

        var ex = Assert.Throws<InvalidDataException>(() => reader.ReadSlot(file, 2));
        Assert.Contains("slot 2", ex.Message);
        Assert.Contains("unreadable", ex.Message);
        Assert.True(SaveReaders.IsSlotFailure(ex));   // dsc show and SaveReaders.ReadEach report it per slot

        Assert.Equal("ONE", reader.ReadSlot(file, 1)!.Name);
        Assert.Equal("THREE", reader.ReadSlot(file, 3)!.Name);
        Assert.Null(reader.ReadSlot(file, 4));
    }

    [Fact]
    public void Dsc_show_and_ReadEach_list_the_noise_slot_as_an_error_instead_of_crashing()
    {
        string p = Path.Combine(_dir, "DRAKS0005.sl2");
        File.WriteAllBytes(p, NoiseInSlot2(5));
        var save = SaveFiles.Detect(p);

        var read = new SaveReaders().ReadEach(save);
        Assert.Equal([1, 3], read.Characters.Select(c => c.Slot));
        Assert.Equal([2], read.Errors.Select(e => e.Slot));

        var report = new ShowReportBuilder().Build(p, save, null);
        Assert.Equal(["ONE", "THREE"], report.Characters.Select(c => c.Name));
        Assert.Single(report.SlotErrors, e => e.StartsWith("slot 2:", StringComparison.Ordinal) && e.Contains("unreadable"));
    }

    [Fact]
    public void Stats_that_overflow_an_int_sum_are_unreadable_too()
    {
        // The shape of the round-3 test (SaveFilesTests): the anchor pattern is there but no stat is in 1-99, and their sum
        // overflows a checked int. That was an OverflowException; it is a slot failure now.
        var noise = Good("NOISE") with { Stats = [int.MaxValue, int.MaxValue, int.MaxValue, int.MaxValue, int.MaxValue, int.MaxValue, int.MaxValue, int.MaxValue] };
        var file = DsrSaveFile.Parse(DsrSyntheticSave.Build(new Dictionary<int, DsrSyntheticCharacter> { [1] = Good("ONE"), [2] = noise }));
        var ex = Assert.Throws<InvalidDataException>(() => new DsrSaveReader().ReadSlot(file, 2));
        Assert.Contains("unreadable", ex.Message);
        Assert.Equal("ONE", new DsrSaveReader().ReadSlot(file, 1)!.Name);
    }

    [Fact]
    public void A_slot_with_sane_stats_but_no_anchor_still_reads_at_the_fixed_offsets()
    {
        // Unchanged behaviour: only a slot whose fixed offsets hold no stats is unreadable. Here the anchor pattern is broken
        // but the stats are real, so the reader goes on with a warning, as before.
        var file = DsrSaveFile.Parse(DsrSyntheticSave.Build(new Dictionary<int, DsrSyntheticCharacter> { [1] = Good("ONE") }));
        file.Character(1)![L.Anchor] ^= 0xFF;
        var c = new DsrSaveReader().ReadSlot(file, 1)!;
        Assert.Equal("ONE", c.Name);
        Assert.Contains(c.Warnings, w => w.Contains("anchor pattern not found"));
    }
}

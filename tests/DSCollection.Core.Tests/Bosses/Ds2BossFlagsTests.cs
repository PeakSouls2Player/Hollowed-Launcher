using DSCollection.Core.Games.Ds2;

namespace DSCollection.Core.Tests.Bosses;

public class Ds2BossFlagsTests
{
    // Big enough for the mirrored event values (+0x27B18 + 4*70 + 0x604C).
    const int WorldSize = 0x2E000;

    static readonly uint[] SampleOrder =
    [
        0x0A020000, 0x0A040000, 0x0A0A0000, 0x0A0E0000, 0x0A100000, 0x0A110000, 0x0A120000, 0x0A130000,
        0x0A150000, 0x0A170000, 0x0A190000, 0x0A1C0000, 0x0A1F0000, 0x0A200000, 0x0A220000, 0x14030000,
        0x140A0000, 0x140B0000, 0x140F0000, 0x14150000, 0x14180000, 0x141B0000, 0x28320000, 0x28330000,
        0x28340000, 0x28030000, 0x0A0B0000, 0x0A180000, 0x0A210000, 0x0A0F0000, 0x0A1B0000, 0x0A1D0000,
        0x0A1E0000, 0x141A0000, 0x32230000, 0x32240000, 0x32250000, 0x32260000,
    ];

    static byte[] FreshWorld()
    {
        var w = new byte[WorldSize];
        for (int i = 0; i < SampleOrder.Length; i++)
            BitConverter.GetBytes(SampleOrder[i]).CopyTo(w, Ds2BossFlags.MapRecords + i * Ds2BossFlags.MapRecordStride);
        return w;
    }

    static Ds2BossState State(byte[] w, string id) => Ds2BossFlags.Read(w).Single(s => s.BossId == id);

    [Fact]
    public void TableCoversAll41BossesOfTheBossList()
    {
        Assert.Equal(41, Ds2BossFlags.Bosses.Count);
        Assert.Equal(41, Ds2BossFlags.Bosses.Select(b => b.BossId).Distinct().Count());
        var tsv = FindRepoFile("data/bosses/ds2.tsv");
        var ids = File.ReadLines(tsv).Skip(1).Select(l => l.Split('\t')[0]).ToHashSet();
        Assert.All(Ds2BossFlags.Bosses, b => Assert.Contains(b.BossId, ids));
    }

    [Fact]
    public void KillCountOffsetEqualsSoulSplitterCounterOffset()
    {
        // ds2.tsv's defeat_flag column holds SoulSplitter's in-memory kill-counter offsets: 4 * event value id.
        var rows = File.ReadLines(FindRepoFile("data/bosses/ds2.tsv")).Skip(1).Select(l => l.Split('\t'))
            .ToDictionary(c => c[0], c => Convert.ToInt32(c[5], 16));
        Assert.All(Ds2BossFlags.Bosses, b => Assert.Equal(rows[b.BossId], 4 * b.DefeatValueId));
    }

    [Fact]
    public void FreshCharacterHasNoBossDefeated()
    {
        var states = Ds2BossFlags.Read(FreshWorld());
        Assert.Equal(41, states.Count);
        Assert.All(states, s => { Assert.False(s.Defeated); Assert.Equal(0, s.KillCount); Assert.False(s.CurrentlyDead); });
    }

    [Fact]
    public void LastGiantKillAtTheExpectedBytes()
    {
        var w = FreshWorld();
        // The bytes the findings predict for a Last Giant kill (prefix-included offsets).
        w[0x26DAD] |= 0x10; w[0x26DAD + Ds2BossFlags.MirrorDistance] |= 0x10;
        BitConverter.GetBytes(1u).CopyTo(w, 0x27B94); BitConverter.GetBytes(1u).CopyTo(w, 0x27B94 + Ds2BossFlags.MirrorDistance);
        w[0x27738] |= 0x40;

        var s = State(w, "the-last-giant");
        Assert.True(s.Defeated); Assert.True(s.OnceKilledFlag); Assert.Equal(1, s.KillCount); Assert.True(s.CurrentlyDead);
        Assert.Single(Ds2BossFlags.Read(w), x => x.Defeated);
    }

    [Fact]
    public void AsceticClearsOnlyTheMapFlag()
    {
        var w = FreshWorld();
        w[0x26DAD] |= 0x10;
        BitConverter.GetBytes(2u).CopyTo(w, 0x27B94); BitConverter.GetBytes(2u).CopyTo(w, 0x27B94 + Ds2BossFlags.MirrorDistance);
        var s = State(w, "the-last-giant");
        Assert.True(s.Defeated); Assert.Equal(2, s.KillCount); Assert.False(s.CurrentlyDead);
    }

    [Fact]
    public void CountCopiesThatDisagreeReadAsNull()
    {
        var w = FreshWorld();
        BitConverter.GetBytes(1u).CopyTo(w, 0x27B94);
        Assert.Null(State(w, "the-last-giant").KillCount);
    }

    [Fact]
    public void MapRecordIndexComesFromTheSaveNotTheSampleOrder()
    {
        // Swap records #2 (m10_10) and #3 (m10_14): the Last Giant's map flag must follow its record.
        var w = FreshWorld();
        BitConverter.GetBytes(SampleOrder[3]).CopyTo(w, Ds2BossFlags.MapRecords + 2 * Ds2BossFlags.MapRecordStride);
        BitConverter.GetBytes(SampleOrder[2]).CopyTo(w, Ds2BossFlags.MapRecords + 3 * Ds2BossFlags.MapRecordStride);
        w[Ds2BossFlags.MapFlags + 25 * 3 + 81 / 8] |= 0x80 >> (81 % 8);
        Assert.True(State(w, "the-last-giant").CurrentlyDead);
    }

    [Fact]
    public void UnusedSlotGarbageIsNotReadAsKills()
    {
        // Michael's DS2 save, slots 5-10: no per-map records and 0xFF-ish garbage where the flags would be.
        var w = new byte[WorldSize];
        Array.Fill(w, (byte)0xFF, 0x26000, 0x8000);
        Assert.Empty(Ds2BossFlags.Read(w));
    }

    [Fact]
    public void UnusedSlotGarbageWithTheRealSaveShapeIsNotReadAsKills()
    {
        // The real shape (observed on a copy of Michael's DS2SOFS0000.sl2, slots 5-10): the u32 at +0x24 reads
        // 0x08080808 (non-zero, low 16 bits set), not 0, and 39 of the 41 once-killed flags read as set (either copy). The test above only
        // covers a 0 at +0x24; this one fails if the low-16-bits check of MapRecordOrder is dropped.
        var w = new byte[WorldSize];
        Array.Fill(w, (byte)0x08, 0, 0x26000);
        Array.Fill(w, (byte)0xFF, 0x26000, 0x8000);
        Assert.Empty(Ds2BossFlags.MapRecordOrder(w));
        Assert.Empty(Ds2BossFlags.Read(w));
    }

    [Fact]
    public void SaveBossTsvMatchesTheTableTheReaderUses()
    {
        // dsc show names data/bosses/ds2-save-bosses.tsv as the source, but Ds2BossFlags.Bosses is compiled in and
        // nothing reads the tsv: the two must not drift apart.
        var rows = File.ReadLines(FindRepoFile("data/bosses/ds2-save-bosses.tsv")).Skip(1)
            .Where(l => !string.IsNullOrWhiteSpace(l)).Select(l => l.Split('\t')).ToList();
        Assert.Equal(Ds2BossFlags.Bosses.Count, rows.Count);
        for (int i = 0; i < rows.Count; i++)
        {
            var b = Ds2BossFlags.Bosses[i];
            var c = rows[i];
            Assert.Equal(b.BossId, c[0]);
            Assert.Equal(b.BattleParamRow, int.Parse(c[1]));
            Assert.Equal(b.OnceKilledFlag, int.Parse(c[2]));
            Assert.Equal(b.DefeatValueId, int.Parse(c[3]));
            Assert.Equal(b.MapKilledFlag, int.Parse(c[4]));
        }
    }

    [Ds2SavesFact]
    public void MichaelsDs2SaveCopyReadsNoKillsAndSkipsUnusedSlots()
    {
        // Reads the bytes of data/saves/DS2SOFS0000.sl2 (never written). Observed 2026-10-30: slots 1-4 hold characters
        // with no boss kill; slots 2-4 have 42 per-map records (4 after the sample's 38); slots 5-10 are unused garbage.
        var path = Path.Combine(Migration.TestData.SavesDir!, "DS2SOFS0000.sl2");
        var file = Ds2SaveFile.Parse(File.ReadAllBytes(path));
        for (int slot = 1; slot <= Ds2SaveLayout.SlotCount; slot++)
        {
            var w = file.World(slot);
            Assert.NotNull(w);
            if (!Ds2SaveReader.IsSlotOccupied(file, slot))
            {
                Assert.Empty(Ds2BossFlags.Read(w));
                continue;
            }
            var order = Ds2BossFlags.MapRecordOrder(w);
            Assert.Equal(SampleOrder, order.Take(SampleOrder.Length));
            var states = Ds2BossFlags.Read(w);
            Assert.Equal(41, states.Count);
            Assert.All(states, s => { Assert.False(s.Defeated); Assert.Equal(0, s.KillCount); Assert.False(s.CurrentlyDead); });
        }
        Assert.Equal(4, Enumerable.Range(1, Ds2SaveLayout.SlotCount).Count(s => Ds2SaveReader.IsSlotOccupied(file, s)));
    }

    [Ds2SampleFact]
    public void ThirdPartySampleIfPresent()
    {
        // alfizari/Dark-Souls-2-Save-Editor-PS4-PC src/decrypted_output/USERDATA_11 (prefix stripped). Not committed;
        // set DSC_DS2_SAMPLE to run (skipped, not passed, without it). Expected: 14 defeated, all three records agree.
        var path = Environment.GetEnvironmentVariable("DSC_DS2_SAMPLE")!;
        var raw = File.ReadAllBytes(path);
        var w = new byte[raw.Length + 4];
        raw.CopyTo(w, 4);
        var states = Ds2BossFlags.Read(w);
        Assert.Equal(14, states.Count(s => s.Defeated));
        Assert.All(states, s => Assert.Equal(s.OnceKilledFlag, s.KillCount > 0));
        Assert.All(states, s => Assert.Equal(s.OnceKilledFlag, s.CurrentlyDead));
        Assert.Equal(6, states.Single(s => s.BossId == "the-rotten").KillCount);
    }

    static string FindRepoFile(string rel)
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
        {
            var p = Path.Combine(d.FullName, rel);
            if (File.Exists(p)) return p;
        }
        throw new FileNotFoundException(rel);
    }
}

/// <summary>Runs only when DSC_DS2_SAMPLE names an existing file (the third-party sample is not committed).</summary>
public sealed class Ds2SampleFactAttribute : FactAttribute
{
    public Ds2SampleFactAttribute()
    {
        var p = Environment.GetEnvironmentVariable("DSC_DS2_SAMPLE");
        if (string.IsNullOrEmpty(p) || !File.Exists(p)) Skip = "DSC_DS2_SAMPLE (alfizari's USERDATA_11) is not set";
    }
}

/// <summary>Runs only when data/saves holds a copy of Michael's DS2SOFS0000.sl2 (gitignored).</summary>
public sealed class Ds2SavesFactAttribute : FactAttribute
{
    public Ds2SavesFactAttribute()
    {
        if (Migration.TestData.SavesDir is not { } d || !File.Exists(Path.Combine(d, "DS2SOFS0000.sl2")))
            Skip = "data/saves/DS2SOFS0000.sl2 (Michael's real save) is not present";
    }
}

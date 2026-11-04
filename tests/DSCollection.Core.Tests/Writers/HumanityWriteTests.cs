using DSCollection.Core.Games.Ds2;
using DSCollection.Core.Games.Ds3;
using DSCollection.Core.Games.Dsr;
using DSCollection.Core.Migration;
using DSCollection.Core.Model;
using DSCollection.Core.Saves;
using DSCollection.Core.Tests.Saves;

namespace DSCollection.Core.Tests.Writers;

/// <summary>
/// WritePlan.Humanity on copies of the 2026-10-02 backup saves: the writers write it, it reads back, and nothing else in
/// the decrypted saves changes (the containers' checksums aside). The backup itself is only read.
/// </summary>
public sealed class HumanityWriteTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("dsc-humanity-write-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    string Copy(string relative)
    {
        string to = Path.Combine(_dir, Path.GetFileName(relative));
        File.Copy(Path.Combine(HumanityTests.Backup, relative), to);
        return to;
    }

    static HumanityState State(Game g, bool human, int level) => new(g, human, level, null, []);

    [TestSavesFact]
    public void Ds2_hollowing_round_trips_and_changes_one_byte()
    {
        string input = Copy(@"ds2s\DS2SOFS0000.sl2"), hollow = Path.Combine(_dir, "hollow.sl2"), human = Path.Combine(_dir, "human.sl2");
        var w = new Ds2SaveWriter();
        var r1 = w.Write(input, hollow, new WritePlan { Game = Game.Ds2, Slot = 1, Humanity = State(Game.Ds2, false, 5) });
        Assert.True(r1.Ok, string.Join("; ", r1.Problems));
        Assert.Equal(5, HumanityReader.ReadDs2(Ds2SaveFile.Open(hollow), 1)!.HollowLevel);
        AssertOnlyDiff(Ds2SaveFile.Open(input).Character(1)!, Ds2SaveFile.Open(hollow).Character(1)!, HumanityReader.Ds2HollowLevel);
        AssertOtherEntriesSame(Ds2SaveFile.Open(input), Ds2SaveFile.Open(hollow), "USER_DATA001");

        var r2 = w.Write(hollow, human, new WritePlan { Game = Game.Ds2, Slot = 1, Humanity = State(Game.Ds2, true, 0) });
        Assert.True(r2.Ok, string.Join("; ", r2.Problems));
        Assert.True(HumanityReader.ReadDs2(Ds2SaveFile.Open(human), 1)!.IsHuman);
        Assert.Equal(Ds2SaveFile.Open(input).Character(1), Ds2SaveFile.Open(human).Character(1));
    }

    [TestSavesFact]
    public void Ds2_refuses_another_games_state()
    {
        string input = Copy(@"ds2s\DS2SOFS0000.sl2");
        var r = new Ds2SaveWriter().Write(input, Path.Combine(_dir, "out.sl2"), new WritePlan { Game = Game.Ds2, Slot = 1, Humanity = State(Game.Ds3, true, 0) });
        Assert.False(r.Ok);
        Assert.Contains(r.Problems, p => p.StartsWith("Humanity"));
    }

    [TestSavesFact]
    public void Ds3_embered_round_trips_and_changes_one_byte()
    {
        string input = Copy(@"ds3\DS30000.sl2"), lit = Path.Combine(_dir, "embered.sl2");
        var before = Ds3SaveFile.Open(input);
        var r = new Ds3SaveWriter().Write(input, lit, new WritePlan { Game = Game.Ds3, Slot = 0, Humanity = State(Game.Ds3, true, 0) });
        Assert.True(r.Ok, string.Join("; ", r.Problems));
        var after = Ds3SaveFile.Open(lit);
        Assert.True(SaveFiles.TryDetect(lit, out var opened, out var error, Game.Ds3), error);
        var c = new SaveReaders().ReadSlot(opened!, 0)!;
        Assert.True(HumanityReader.ReadDs3(after, c)!.IsHuman);
        int at = Ds3SlotLayout.Parse(before.Slot(0)!).GaitemEnd + HumanityReader.Ds3EmberedRel;
        var diff = Diff(before.Slot(0)!, after.Slot(0)!);
        Assert.Equal([at], diff);
    }

    [TestSavesFact]
    public void Dsr_form_round_trips_and_changes_one_byte()
    {
        Assert.True(HumanityReader.DsrHumanityWriteConfirmed);
        string input = Copy(@"dsr\DRAKS0005.sl2"), human = Path.Combine(_dir, "human.sl2"), hollow = Path.Combine(_dir, "hollow.sl2");
        var w = new DsrSaveWriter();
        var r1 = w.Write(input, human, new WritePlan { Game = Game.Dsr, Slot = 1, Humanity = State(Game.Dsr, true, 0) });
        Assert.True(r1.Ok, string.Join("; ", r1.Problems));
        var h = HumanityReader.ReadDsr(DsrSaveFile.Open(human), 1)!;
        Assert.True(h.FormKnown && h.IsHuman);
        Assert.Equal("Human · Humanity 0", h.Label);
        // 8 -> 0 in the u32's low byte only; every other entry (the load menu included) is untouched.
        AssertOnlyDiff(DsrSaveFile.Open(input).Character(1)!, DsrSaveFile.Open(human).Character(1)!, HumanityReader.DsrHumanState);
        for (int s = 2; s <= 10; s++) Assert.Equal(DsrSaveFile.Open(input).Character(s), DsrSaveFile.Open(human).Character(s));
        Assert.Equal(DsrSaveFile.Open(input).Menu, DsrSaveFile.Open(human).Menu);

        var r2 = w.Write(human, hollow, new WritePlan { Game = Game.Dsr, Slot = 1, Humanity = State(Game.Dsr, false, 1) });
        Assert.True(r2.Ok, string.Join("; ", r2.Problems));
        Assert.Equal(DsrSaveFile.Open(input).Character(1), DsrSaveFile.Open(hollow).Character(1));
    }

    [TestSavesFact]
    public void Dsr_refuses_another_games_state_or_an_unknown_form()
    {
        string input = Copy(@"dsr\DRAKS0005.sl2");
        var w = new DsrSaveWriter();
        var r1 = w.Write(input, Path.Combine(_dir, "a.sl2"), new WritePlan { Game = Game.Dsr, Slot = 1, Humanity = State(Game.Ds3, true, 0) });
        Assert.False(r1.Ok);
        Assert.Contains(r1.Problems, p => p.StartsWith("Humanity"));
        var r2 = w.Write(input, Path.Combine(_dir, "b.sl2"), new WritePlan { Game = Game.Dsr, Slot = 1, Humanity = new(Game.Dsr, false, null, 0, [], FormKnown: false) });
        Assert.False(r2.Ok);
        Assert.Contains(r2.Problems, p => p.StartsWith("Humanity"));
    }

    static List<int> Diff(byte[] a, byte[] b)
    {
        Assert.Equal(a.Length, b.Length);
        return Enumerable.Range(0, a.Length).Where(i => a[i] != b[i]).ToList();
    }

    static void AssertOnlyDiff(byte[] a, byte[] b, int at) => Assert.Equal([at], Diff(a, b));

    static void AssertOtherEntriesSame(Ds2SaveFile a, Ds2SaveFile b, string edited)
    {
        foreach (var name in a.EntryNames.Where(n => n != edited))
            Assert.True(a.Entry(name).AsSpan().SequenceEqual(b.Entry(name)), $"{name} changed");
    }
}

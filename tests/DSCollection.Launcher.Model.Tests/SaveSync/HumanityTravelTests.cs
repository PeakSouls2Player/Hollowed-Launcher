using DSCollection.Core.Migration;
using DSCollection.Core.Model;
using DSCollection.Core.Saves;
using DSCollection.Launcher.Model.Launch;

namespace DSCollection.Launcher.Model.Tests.SaveSync;

/// <summary>HumanityTravel on copies of the 2026-10-02 backup saves (docs/hollowing.md): the game played last decides.</summary>
public sealed class HumanityTravelTests : IDisposable
{
    const string Backup = @"C:\Modding\EchoesOfLordran\workspace\saves-backup\20261002-131543";
    readonly string _dir = Directory.CreateTempSubdirectory("dsc-humanity-travel-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    string Copy(string relative)
    {
        string to = Path.Combine(_dir, Path.GetFileName(relative));
        File.Copy(Path.Combine(Backup, relative), to);
        return to;
    }

    static GameCharacter Read(string path, Game game, int slot)
    {
        Assert.True(SaveFiles.TryDetect(path, out var save, out var error, game), error);
        return new SaveReaders().ReadSlot(save!, slot)!;
    }

    [Fact]
    public void The_game_played_last_carries_its_form_into_DS2_and_DSR()
    {
        if (!Directory.Exists(Backup)) return; // the test saves are only on Michael's PC
        string ds2 = Copy(@"ds2s\DS2SOFS0000.sl2"), ds3 = Copy(@"ds3\DS30000.sl2"), dsr = Copy(@"dsr\DRAKS0005.sl2");
        var t = new DateTime(2026, 10, 30, 12, 0, 0, DateTimeKind.Utc);
        new SaveSyncRecord { Game = Game.Ds2, SavePath = ds2, Slot = 1, LastReadUtc = t }.Save(_dir);
        new SaveSyncRecord { Game = Game.Ds3, SavePath = ds3, Slot = 0, LastReadUtc = t.AddHours(1) }.Save(_dir);
        var notes = new List<string>();

        // DS3 slot 0 is Unembered (read in HumanityTests); DS2 MIKE is Human: he arrives Hollow, hollowing 1.
        var mike = Read(ds2, Game.Ds2, 1);
        var plan = HumanityTravel.Apply(new WritePlan { Game = Game.Ds2, Slot = 1 }, ds2, mike, _dir, [], t.AddHours(2), notes);
        Assert.NotNull(plan.Humanity);
        Assert.False(plan.Humanity!.IsHuman);
        Assert.Equal(1, plan.Humanity.HollowLevel);
        Assert.Contains(notes, n => n.Contains("carried from DS3"));

        // DS2 played last: the target is DS2 itself, nothing to carry.
        new SaveSyncRecord { Game = Game.Ds2, SavePath = ds2, Slot = 1, LastReadUtc = t.AddHours(3) }.Save(_dir);
        Assert.Null(HumanityTravel.Apply(new WritePlan { Game = Game.Ds2, Slot = 1 }, ds2, mike, _dir, [], t.AddHours(4), notes).Humanity);

        // DS2 (MIKE, Human) played last: DSR's Hollow Plato arrives Human; only the form is carried, the count stays.
        var plato = Read(dsr, Game.Dsr, 1);
        var toDsr = HumanityTravel.Apply(new WritePlan { Game = Game.Dsr, Slot = 1 }, dsr, plato, _dir, [], t.AddHours(4), notes).Humanity;
        Assert.NotNull(toDsr);
        Assert.True(toDsr!.IsHuman);
        Assert.Equal(0, toDsr.Humanity);

        // DSR (Hollow) played last leads now: Human MIKE arrives Hollow, hollowing 1.
        new SaveSyncRecord { Game = Game.Dsr, SavePath = dsr, Slot = 1, LastReadUtc = t.AddHours(5) }.Save(_dir);
        var fromDsr = HumanityTravel.Apply(new WritePlan { Game = Game.Ds2, Slot = 1 }, ds2, mike, _dir, [], t.AddHours(6), notes).Humanity;
        Assert.NotNull(fromDsr);
        Assert.False(fromDsr!.IsHuman);
        Assert.Equal(1, fromDsr.HollowLevel);
    }
}

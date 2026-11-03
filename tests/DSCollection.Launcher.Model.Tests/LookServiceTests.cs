using DSCollection.Core.Games.Looks;
using DSCollection.Core.Model;
using DSCollection.Launcher.Model.Launch;
using DSCollection.Launcher.Model.Looks;
using DSCollection.Launcher.Model.Models;
using Xunit;

namespace DSCollection.Launcher.Model.Tests;

public sealed class LookSaveFactAttribute : FactAttribute
{
    public LookSaveFactAttribute(string file) { if (LookServiceTests.RealSave(file) == null) Skip = $"data/saves/{file} (a real save, gitignored) is not present"; }
}

public class LookServiceTests
{
    static string Sha(byte[] b) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(b)).ToLowerInvariant();

    internal static string? RealSave(string file)
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "DSCollection.slnx")))
                return File.Exists(Path.Combine(d.FullName, "data", "saves", file)) ? Path.Combine(d.FullName, "data", "saves", file) : null;
        return null;
    }

    static (string Dir, string Save) Work(string file)
    {
        string dir = Path.Combine(Path.GetTempPath(), "dsc-lookservice-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(dir, "saves"));
        string save = Path.Combine(dir, "saves", file);
        File.Copy(RealSave(file)!, save);
        return (dir, save);
    }

    [LookSaveFact("BonfireCollection.sl2")]
    public void Saving_a_ds3_look_backs_up_swaps_the_save_and_tells_the_sync_record()
    {
        var (dir, save) = Work("BonfireCollection.sl2");
        string before = Sha(File.ReadAllBytes(save));
        new SaveSyncRecord { Game = Game.Ds3, SavePath = save, Slot = 0, WrittenUtc = DateTime.UtcNow.AddHours(-1), OriginalSha256 = before, WrittenSha256 = before }.Save(dir);
        var look = LookService.Read(Game.Ds3, save, 0)!.Copy();
        look.Ds3![Ds3Look.Part.Hair] = 3;
        var svc = new LookService(dir, _ => false);
        var r = svc.Save(look);
        Assert.True(r.Ok, r.Message + " " + string.Join("; ", r.Details));
        Assert.True(File.Exists(r.BackupPath));
        Assert.Equal(before, Sha(File.ReadAllBytes(r.BackupPath!)));
        Assert.Equal(3, LookService.Read(Game.Ds3, save, 0)!.Ds3![Ds3Look.Part.Hair]);
        var rec = SaveSyncRecord.Load(dir, Game.Ds3)!;
        Assert.Equal(Sha(File.ReadAllBytes(save)), rec.LastReadSha256);
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(save)!, ".dsc-look-*"));
    }

    [LookSaveFact("DRAKS0005.sl2")]
    public void Nothing_is_written_while_the_game_runs()
    {
        var (dir, save) = Work("DRAKS0005.sl2");
        byte[] raw = File.ReadAllBytes(save);
        int slot = Enumerable.Range(1, 10).First(s => LookService.Read(Game.Dsr, save, s) != null);
        var look = LookService.Read(Game.Dsr, save, slot)!.Copy();
        look.Dsr!.Build = 4;
        var r = new LookService(dir, g => g == Game.Dsr).Save(look);
        Assert.False(r.Ok);
        Assert.Equal(raw, File.ReadAllBytes(save));
    }

    [LookSaveFact("BonfireCollection.sl2")]
    public void The_renderer_draws_a_type_b_body_as_the_female_body()
    {
        var look = LookService.Read(Game.Ds3, RealSave("BonfireCollection.sl2")!, 0)!.Ds3!.Clone();
        look.BodyType = Ds3Look.TypeB;
        look[Ds3Look.Part.Hair] = 105;
        var a = Appearance.FromDs3Look(look)!;
        Assert.True(a.Female);
        Assert.Contains("HR_A_0105", a.HeadParts());
    }
}

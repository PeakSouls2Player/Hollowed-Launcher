using System.Diagnostics;
using DSCollection.Core.Launch;
using Xunit;

namespace DSCollection.Core.Tests.Launch;

public sealed class GameCloserTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("dsc-closer-").FullName;

    public void Dispose() => Directory.Delete(_dir, true);

    [WindowsFact]
    public async Task SaveQuiet_waits_while_the_save_is_still_being_written()
    {
        var save = Path.Combine(_dir, "DS30000.sl2");
        File.WriteAllBytes(save, new byte[16]);
        var writer = Task.Run(async () =>
        {
            for (int i = 0; i < 6; i++)
            {
                await Task.Delay(100);
                File.AppendAllText(save, "x");
            }
        });
        var clock = Stopwatch.StartNew();
        Assert.True(await SaveQuiet.WaitAsync(save, TimeSpan.FromMilliseconds(400), TimeSpan.FromSeconds(10)));
        await writer;
        // Six writes 100 ms apart, then 400 ms of quiet.
        Assert.True(clock.ElapsedMilliseconds >= 900, $"quiet after {clock.ElapsedMilliseconds} ms");
    }

    [WindowsFact]
    public async Task SaveQuiet_is_false_for_a_save_held_open_for_writing_or_missing()
    {
        var save = Path.Combine(_dir, "DRAKS0005.sl2");
        File.WriteAllBytes(save, new byte[16]);
        using (new FileStream(save, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite))
            Assert.False(await SaveQuiet.WaitAsync(save, TimeSpan.FromMilliseconds(200), TimeSpan.FromMilliseconds(800)));
        Assert.True(await SaveQuiet.WaitAsync(save, TimeSpan.FromMilliseconds(200), TimeSpan.FromSeconds(5)));
        Assert.False(await SaveQuiet.WaitAsync(Path.Combine(_dir, "none.sl2"), TimeSpan.FromMilliseconds(200), TimeSpan.FromSeconds(1)));
    }

    [WindowsFact]
    public void RequestClose_asks_no_window_of_a_windowless_or_exited_process_and_never_throws()
    {
        using var p = StartSleeper()!;
        Assert.Equal(0, GameWindows.RequestClose(p));
        p.Kill();
        p.WaitForExit();
        Assert.Equal(0, GameWindows.RequestClose(p));
    }

    private static Process? StartSleeper()
    {
        var info = OperatingSystem.IsWindows()
            ? new ProcessStartInfo("ping", "-n 60 127.0.0.1")
            : new ProcessStartInfo("sleep", "60");
        info.UseShellExecute = false;
        info.CreateNoWindow = true;
        info.RedirectStandardOutput = true;
        return Process.Start(info);
    }

    [WindowsFact]
    public async Task A_game_with_a_quiet_save_is_ended_after_the_grace_period()
    {
        var save = Path.Combine(_dir, "DS2SOFS0000.sl2");
        File.WriteAllBytes(save, new byte[16]);
        using var p = StartSleeper()!;
        var result = await GameCloser.CloseAsync(p, save);
        Assert.Equal(CloseOutcome.Ended, result.Outcome);
        Assert.True(p.HasExited);
    }

    [WindowsFact]
    public async Task A_game_whose_save_never_goes_quiet_is_left_running()
    {
        var save = Path.Combine(_dir, "DS30000.sl2");
        File.WriteAllBytes(save, new byte[16]);
        using var p = StartSleeper()!;
        var timeout = GameCloser.SaveTimeout;
        try
        {
            GameCloser.SaveTimeout = TimeSpan.FromSeconds(1);
            using (new FileStream(save, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite))
            {
                var result = await GameCloser.CloseAsync(p, save);
                Assert.Equal(CloseOutcome.StillRunning, result.Outcome);
            }
            Assert.False(p.HasExited);
            var noSave = await GameCloser.CloseAsync(p, null);
            Assert.Equal(CloseOutcome.StillRunning, noSave.Outcome);
            Assert.False(p.HasExited);
        }
        finally
        {
            GameCloser.SaveTimeout = timeout;
            p.Kill();
        }
    }
}

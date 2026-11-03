using DSCollection.Core.Launch;

namespace DSCollection.Core.Tests.DirectStart;

/// <summary>SteamClient: the launcher brings Steam up itself when its record does not name a live steam.exe. All seams.</summary>
public sealed class SteamClientTests
{
    readonly string _exe = Path.Combine(Path.GetTempPath(), $"dsc-steam-{Guid.NewGuid():N}.exe");

    [Fact]
    public async Task A_live_client_is_left_alone()
    {
        var started = new List<string>();
        var c = new SteamClient { RecordedPid = () => 42, IsSteamPid = p => p == 42, SteamExe = () => _exe, StartProcess = (e, a) => started.Add(a) };
        Assert.Null(await c.EnsureRunningAsync());
        Assert.Empty(started);
    }

    [Fact]
    public async Task A_stale_record_starts_steam_silently_and_waits_for_a_fresh_one()
    {
        File.WriteAllText(_exe, "");
        try
        {
            int pid = 4711; // dead
            var started = new List<string>();
            var c = new SteamClient
            {
                RecordedPid = () => pid,
                IsSteamPid = p => p == 9000,
                AnySteamRunning = () => false,
                SteamExe = () => _exe,
                StartProcess = (e, a) => { started.Add($"{e} {a}"); pid = 9000; },
                Poll = TimeSpan.FromMilliseconds(5),
            };
            var line = await c.EnsureRunningAsync();
            Assert.Equal([$"{_exe} -silent"], started);
            Assert.Contains("pid 4711", line);
        }
        finally { File.Delete(_exe); }
    }

    [Fact]
    public async Task Steam_that_never_comes_up_refuses_the_start()
    {
        File.WriteAllText(_exe, "");
        try
        {
            var c = new SteamClient
            {
                RecordedPid = () => 0, IsSteamPid = _ => false, SteamExe = () => _exe, StartProcess = (_, _) => { }, AnySteamRunning = () => false,
                Timeout = TimeSpan.FromMilliseconds(50), Poll = TimeSpan.FromMilliseconds(5),
            };
            var e = await Assert.ThrowsAsync<InvalidOperationException>(() => c.EnsureRunningAsync());
            Assert.Contains("did not come up", e.Message);
        }
        finally { File.Delete(_exe); }
    }

    [Fact]
    public async Task No_steam_installed_refuses_the_start()
    {
        var c = new SteamClient { RecordedPid = () => null, IsSteamPid = _ => false, SteamExe = () => null, AnySteamRunning = () => false, StartProcess = (_, _) => throw new InvalidOperationException("not called") };
        var e = await Assert.ThrowsAsync<InvalidOperationException>(() => c.EnsureRunningAsync());
        Assert.Contains("not installed", e.Message);
    }

    [Fact]
    public async Task Steam_open_without_a_sign_in_record_goes_ahead_without_starting_it_again()
    {
        // Offline mode: steam.exe runs, the real ActiveProcess record says pid 0.
        foreach (int? pid in new int?[] { 0, null, 11232 })
        {
            var started = new List<string>();
            var c = new SteamClient
            {
                RecordedPid = () => pid, IsSteamPid = _ => false, AnySteamRunning = () => true, SteamExe = () => _exe,
                StartProcess = (_, a) => started.Add(a), SignInWait = TimeSpan.FromMilliseconds(30), Poll = TimeSpan.FromMilliseconds(5),
            };
            Assert.Equal(SteamClient.OfflineNote, await c.EnsureRunningAsync());
            Assert.Empty(started);
        }
    }
}
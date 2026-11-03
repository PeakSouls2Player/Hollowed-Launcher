using DSCollection.Core.Launch;

namespace DSCollection.Core.Tests.DirectStart;

/// <summary>SteamClient: the launcher brings Steam up itself when its record does not name a live steam.exe. All seams.</summary>
public sealed class SteamClientTests
{
    readonly string _exe = Path.Combine(Path.GetTempPath(), $"dsc-steam-{Guid.NewGuid():N}.exe");

    static bool NoWrite(int _) => throw new InvalidOperationException("the record must not be written");

    [Fact]
    public async Task A_live_client_is_left_alone()
    {
        var started = new List<string>();
        var c = new SteamClient { RecordedPid = () => 42, IsSteamPid = p => p == 42, SteamExe = () => _exe, StartProcess = (e, a) => started.Add(a), LiveSteamPids = () => [42], WritePid = NoWrite };
        Assert.Null(await c.EnsureRunningAsync());
        Assert.Empty(started);
    }

    [Fact]
    public async Task A_stale_record_with_steam_running_is_pointed_at_the_live_client()
    {
        // Michael's PC 2026-11-03: inside the Claude app the record said 30444 (dead) while steam.exe 1832 ran.
        int pid = 30444;
        var written = new List<int>();
        var c = new SteamClient
        {
            RecordedPid = () => pid, IsSteamPid = p => p == 1832, AnySteamRunning = () => true, LiveSteamPids = () => [1832],
            WritePid = p => { written.Add(p); pid = p; return true; }, SteamExe = () => _exe,
            StartProcess = (_, _) => throw new InvalidOperationException("Steam runs: nothing is started"),
        };
        var line = await c.EnsureRunningAsync();
        Assert.Equal([1832], written);
        Assert.Contains("30444", line);
        Assert.Contains("1832", line);
    }

    [Theory]
    [InlineData(30444)]
    [InlineData(0)]
    public void The_heal_picks_the_live_client_only_when_the_record_misses_it(int recorded)
    {
        Assert.Equal(1832, SteamRecord.PidToHeal(recorded, [1832]));
        Assert.Null(SteamRecord.PidToHeal(1832, [1832]));
        Assert.Null(SteamRecord.PidToHeal(recorded, []));
    }

    [Fact]
    public void Steam_urls_open_through_explorer_and_the_guard_still_refuses_them()
    {
        var si = SteamRecord.UrlStartInfo("steam://rungameid/374320");
        Assert.Equal("explorer.exe", Path.GetFileName(si.FileName), ignoreCase: true);
        Assert.Equal("\"steam://rungameid/374320\"", si.Arguments);
        // The test host runs with DSC_NO_LAUNCH=1: no URL opens, and the heal never touches the PC's registry.
        Assert.True(LaunchGuard.Active);
        Assert.Throws<InvalidOperationException>(() => SteamRecord.StartUrl("steam://rungameid/374320"));
        Assert.Null(SteamRecord.HealBeforeStart());
    }

    [Fact]
    public async Task A_stale_record_starts_steam_silently_through_explorer_and_waits_for_a_fresh_one()
    {
        File.WriteAllText(_exe, "");
        try
        {
            int pid = 4711; // dead
            var started = new List<(string Exe, string Args)>();
            var c = new SteamClient
            {
                RecordedPid = () => pid,
                IsSteamPid = p => p == 9000,
                AnySteamRunning = () => false,
                LiveSteamPids = () => [],
                WritePid = NoWrite,
                SteamExe = () => _exe,
                StartProcess = (e, a) => { started.Add((e, a)); pid = 9000; },
                Poll = TimeSpan.FromMilliseconds(5),
            };
            var line = await c.EnsureRunningAsync();
            // Never steam.exe as our own child: explorer.exe opens a .cmd that starts it with -silent.
            var (exe, args) = Assert.Single(started);
            Assert.Equal("explorer.exe", Path.GetFileName(exe), ignoreCase: true);
            string cmd = File.ReadAllText(args.Trim('"'));
            Assert.Contains($"\"{_exe}\" -silent", cmd);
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
            var started = new List<string>();
            var c = new SteamClient
            {
                RecordedPid = () => 0, IsSteamPid = _ => false, SteamExe = () => _exe, StartProcess = (e, _) => started.Add(e), AnySteamRunning = () => false,
                LiveSteamPids = () => [], WritePid = NoWrite,
                Timeout = TimeSpan.FromMilliseconds(50), Poll = TimeSpan.FromMilliseconds(5),
            };
            var e = await Assert.ThrowsAsync<InvalidOperationException>(() => c.EnsureRunningAsync());
            Assert.Contains("did not come up", e.Message);
            Assert.DoesNotContain(started, x => Path.GetFileName(x).Equals("steam.exe", StringComparison.OrdinalIgnoreCase));
        }
        finally { File.Delete(_exe); }
    }

    [Fact]
    public async Task No_steam_installed_refuses_the_start()
    {
        var c = new SteamClient
        {
            RecordedPid = () => null, IsSteamPid = _ => false, SteamExe = () => null, AnySteamRunning = () => false, LiveSteamPids = () => [], WritePid = NoWrite,
            StartProcess = (_, _) => throw new InvalidOperationException("not called"),
        };
        var e = await Assert.ThrowsAsync<InvalidOperationException>(() => c.EnsureRunningAsync());
        Assert.Contains("not installed", e.Message);
    }

    [Fact]
    public async Task Steam_open_without_a_sign_in_record_goes_ahead_without_starting_it_again()
    {
        // Offline mode: steam.exe runs, the real ActiveProcess record says pid 0, and the record cannot be written.
        foreach (int? pid in new int?[] { 0, null, 11232 })
        {
            var started = new List<string>();
            var c = new SteamClient
            {
                RecordedPid = () => pid, IsSteamPid = _ => false, AnySteamRunning = () => true, SteamExe = () => _exe,
                LiveSteamPids = () => [5555], WritePid = _ => false,
                StartProcess = (_, a) => started.Add(a), SignInWait = TimeSpan.FromMilliseconds(30), Poll = TimeSpan.FromMilliseconds(5),
            };
            Assert.Equal(SteamClient.OfflineNote, await c.EnsureRunningAsync());
            Assert.Empty(started);
        }
    }
}

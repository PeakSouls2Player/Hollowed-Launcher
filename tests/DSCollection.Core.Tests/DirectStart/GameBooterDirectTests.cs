using System.Diagnostics;
using System.Globalization;
using DSCollection.Core.Common;
using DSCollection.Core.Launch;
using DSCollection.Core.Model;

namespace DSCollection.Core.Tests.DirectStart;

#pragma warning disable CA1416 // GameBooter is Windows-only for its real calls; here every Windows call is a seam, so the logic runs anywhere

/// <summary>
/// GameBooter with a process the caller started (a direct start): the DLL goes into that pid, the log offset is taken
/// before the start, the timeline's process time is the start, a relaunch with a new pid is still booted, and early
/// injection waits for its gate. Real child processes (sleep) stand in for the game; the injection, the process search and
/// the "is it the game" check are seams.
/// </summary>
public sealed class GameBooterDirectTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("dsc-booter-direct-").FullName;
    readonly List<int> _spawned = [];

    /// <summary>Kills the stand-ins by pid (the booter may have disposed the Process object a start function returned).</summary>
    public void Dispose()
    {
        foreach (var pid in _spawned)
        {
            try { using var p = Process.GetProcessById(pid); p.Kill(); p.WaitForExit(); }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { }
        }
        Directory.Delete(_dir, true);
    }

    string WorkDir => Path.Combine(_dir, "autoboot");
    string LogPath => Path.Combine(WorkDir, "dscboot.log");

    Process Spawn()
    {
        var p = Process.Start(new ProcessStartInfo(OperatingSystem.IsWindows() ? "ping" : "sleep", OperatingSystem.IsWindows() ? "-n 60 127.0.0.1" : "60")
        { UseShellExecute = false, RedirectStandardOutput = OperatingSystem.IsWindows() })!;
        _spawned.Add(p.Id);
        return p;
    }

    string Dll()
    {
        string dll = Path.Combine(_dir, "dist", "dscboot.dll");
        Directory.CreateDirectory(Path.GetDirectoryName(dll)!);
        File.WriteAllBytes(dll, [0x4d, 0x5a, 1, 2, 3]);
        return dll;
    }

    void Log(int pid, string what)
    {
        Directory.CreateDirectory(WorkDir);
        string stamp = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture);
        File.AppendAllText(LogPath, $"{stamp} dscboot pid={pid} {what}\r\n");
    }

    sealed record Injected(int Pid, DateTime At);

    GameBooter Booter(List<Injected> injected, Action<Process>? onInject = null, Func<Process, Game, bool>? isGame = null,
        Func<Game, DateTime, TimeSpan, IReadOnlySet<int>, CancellationToken, Task<Process?>>? find = null,
        bool early = false, List<string>? gateCalls = null, Func<Process, int?>? exitCode = null,
        Func<Process, string, uint>? confirm = null, List<int>? killed = null, List<Game>? sweeps = null,
        Func<Game, DateTime, bool>? gameStartedSince = null) =>
        new(Dll(), WorkDir)
        {
            GameStartedSince = gameStartedSince ?? ((_, _) => false),
            StarterExitGrace = TimeSpan.FromMilliseconds(300),
            ExitCodeOf = exitCode ?? (_ => 0),
            FallbackScript = _ => null,
            EarlyInjection = early,
            Inject = (p, _, _) => { injected.Add(new(p.Id, DateTime.Now)); onInject?.Invoke(p); },
            IsGameProcess = isGame ?? ((_, _) => true),
            ConfirmServerBlock = confirm ?? ((_, _) => GameBooter.ServerBlockOk),
            Kill = p => killed?.Add(p.Id),
            KillStartedSince = (g, _) => { sweeps?.Add(g); return 0; },
            FindProcess = find ?? ((_, _, _, _, _) => Task.FromResult<Process?>(null)),
            Gate = (p, cap, _) =>
            {
                gateCalls?.Add($"{p.Id} cap={cap.TotalMilliseconds}");
                return Task.FromResult(new DSCollection.Core.Launch.DirectStart.InjectionGate("loader", TimeSpan.FromMilliseconds(7)));
            },
        };

    static AutoBootSettings Quick => new() { TimeoutMs = 2_000 };

    [Fact]
    public async Task The_started_process_is_the_one_injected_and_the_timeline_starts_at_its_creation()
    {
        var injected = new List<Injected>();
        var found = 0;
        var booter = Booter(injected, onInject: p => Log(p.Id, "RESULT ok after 1ms, 0 presses"),
            find: (_, _, _, _, _) => { found++; return Task.FromResult<Process?>(null); });

        var begun = booter.Begin(Game.Dsr, Quick);
        var game = Spawn();
        var created = DateTime.Now;
        var result = await booter.BootAsync(begun, game, created);

        Assert.Equal(BootOutcome.Ok, result.Outcome);
        Assert.Equal([game.Id], injected.Select(i => i.Pid));
        Assert.Equal(0, found); // the started pid is used as is: no search by name
        var t = booter.LastTimeline!;
        Assert.Equal(begun.Requested, t.Requested);
        Assert.Equal(created, t.ProcessSeen);
        Assert.NotNull(t.ProcessStarted);
        Assert.True(File.Exists(booter.TimesPath));
        Assert.Equal(BootTimeline.Header, File.ReadLines(booter.TimesPath).First());
        Assert.False(game.HasExited); // the booter never kills or disposes the caller's process
    }

    [Fact]
    public async Task Without_early_injection_the_dll_waits_one_poll_interval_after_the_start_and_the_gate_is_not_used()
    {
        var injected = new List<Injected>();
        var gate = new List<string>();
        var booter = Booter(injected, onInject: p => Log(p.Id, "RESULT ok"), gateCalls: gate);
        var begun = booter.Begin(Game.Ds2, Quick);
        var game = Spawn();
        var created = DateTime.Now;
        await booter.BootAsync(begun, game, created);

        Assert.Empty(gate);
        Assert.True(injected[0].At - created >= booter.DirectInjectDelay - TimeSpan.FromMilliseconds(15),
            $"injected {(injected[0].At - created).TotalMilliseconds} ms after the start");
    }

    [Fact]
    public async Task Early_injection_waits_for_the_gate_with_its_cap_then_injects()
    {
        var injected = new List<Injected>();
        var gate = new List<string>();
        var status = new List<string>();
        var booter = Booter(injected, onInject: p => Log(p.Id, "RESULT ok"), early: true, gateCalls: gate);
        booter.Status += status.Add;
        var begun = booter.Begin(Game.Ds2, Quick);
        var game = Spawn();
        await booter.BootAsync(begun, game, DateTime.Now);

        Assert.Equal([$"{game.Id} cap=2000"], gate);
        Assert.Single(injected);
        Assert.Contains(status, s => s.Contains("Early injection into pid") && s.Contains("injection gate: loader"));
    }

    [Fact]
    public async Task The_log_offset_is_taken_before_the_start_and_a_relaunch_with_a_new_pid_is_booted()
    {
        var first = Spawn();
        var second = Spawn();
        // An older boot of the same pid number: written before Begin, so it must not count for this boot.
        Log(first.Id, "RESULT dialog: from an older boot");

        var injected = new List<Injected>();
        var searches = new List<IReadOnlySet<int>>();
        var status = new List<string>();
        var booter = Booter(injected,
            onInject: p =>
            {
                if (p.Id == first.Id) { Log(p.Id, "STAGE boot"); p.Kill(); p.WaitForExit(); } // "Steam restarts it"
                else { Log(p.Id, "STAGE world"); Log(p.Id, "RESULT ok after 9ms, 3 presses"); }
            },
            find: (_, _, _, ignore, _) => { searches.Add(ignore.ToHashSet()); return Task.FromResult<Process?>(Process.GetProcessById(second.Id)); });
        booter.Status += status.Add;

        var begun = booter.Begin(Game.Ds2, Quick);
        Assert.Equal(new FileInfo(LogPath).Length, begun.LogOffset);
        var result = await booter.BootAsync(begun, first, DateTime.Now);

        Assert.Equal(BootOutcome.Ok, result.Outcome); // not Dialog: the old line was before the offset
        Assert.Equal([first.Id, second.Id], injected.Select(i => i.Pid));
        Assert.Single(searches);
        Assert.Contains(first.Id, searches[0]);
        Assert.Contains(status, s => s.Contains($"pid {first.Id} exited before the boot DLL reported") && s.Contains($"new pid {second.Id}"));
        Assert.Contains("world", booter.LastTimeline!.Stages.Keys);
    }

    /// <summary>
    /// Direct-start check on the PC 2026-10-30: DSR with a broken mod build crashed 3 s in (0xc0000005) and dsc waited the
    /// full 90 s for a relaunch that never comes. A crash ends the boot at once; nothing is searched for.
    /// </summary>
    [Fact]
    public async Task A_game_that_crashes_before_the_world_ends_the_boot_at_once()
    {
        var first = Spawn();
        var injected = new List<Injected>();
        var searches = new List<TimeSpan>();
        var booter = Booter(injected,
            onInject: p => { Log(p.Id, "STAGE boot"); p.Kill(); p.WaitForExit(); },
            find: (_, _, timeout, _, _) => { searches.Add(timeout); return Task.FromResult<Process?>(null); },
            exitCode: _ => unchecked((int)0xC0000005));
        var status = new List<string>();
        booter.Status += status.Add;

        var started = DateTime.Now;
        var result = await booter.BootAsync(booter.Begin(Game.Dsr, Quick), first, DateTime.Now);

        Assert.Equal(BootOutcome.NoResult, result.Outcome);
        Assert.Contains("crashed with 0xc0000005", result.Detail);
        // The launcher reads the code, not the text: a crashed boot is a failed trip, never "You have arrived".
        Assert.Equal(0xC0000005u, result.CrashCode);
        Assert.Contains($"pid {first.Id}", result.Detail);
        Assert.Empty(searches);
        Assert.True(DateTime.Now - started < TimeSpan.FromSeconds(10));
        Assert.Contains(status, s => s.Contains("crashed with 0xc0000005"));
    }

    [Fact]
    public async Task A_game_that_exits_cleanly_is_looked_for_again_only_for_the_relaunch_wait()
    {
        var first = Spawn();
        var injected = new List<Injected>();
        var searches = new List<TimeSpan>();
        var booter = Booter(injected,
            onInject: p => { p.Kill(); p.WaitForExit(); },
            find: (_, _, timeout, _, _) => { searches.Add(timeout); return Task.FromResult<Process?>(null); },
            exitCode: _ => 0);

        var result = await booter.BootAsync(booter.Begin(Game.Ds2, Quick), first, DateTime.Now);

        Assert.Equal(BootOutcome.NoResult, result.Outcome);
        Assert.Equal([booter.RelaunchWait], searches);
        Assert.Contains($"pid {first.Id} exited before the boot DLL reported and no new pid came up within 30 seconds", result.Detail);
    }

    /// <summary>Polish audit: after a second relaunch the line named the direct pid again, not the pid that had just exited.</summary>
    [Fact]
    public async Task A_second_relaunch_names_the_pid_that_actually_exited()
    {
        var first = Spawn();
        var second = Spawn();
        var third = Spawn();
        var injected = new List<Injected>();
        var status = new List<string>();
        var booter = Booter(injected,
            onInject: p =>
            {
                if (p.Id == third.Id) Log(p.Id, "RESULT ok after 9ms, 3 presses");
                else { p.Kill(); p.WaitForExit(); }   // the direct pid and the first relaunch both exit
            },
            find: (_, _, _, ignore, _) => Task.FromResult<Process?>(Process.GetProcessById(ignore.Contains(second.Id) ? third.Id : second.Id)));
        booter.Status += status.Add;

        var result = await booter.BootAsync(booter.Begin(Game.Ds2, Quick), first, DateTime.Now);

        Assert.Equal(BootOutcome.Ok, result.Outcome);
        Assert.Equal([first.Id, second.Id, third.Id], injected.Select(i => i.Pid));
        var relaunches = status.Where(s => s.Contains("exited before the boot DLL reported", StringComparison.Ordinal)).ToList();
        Assert.Equal(2, relaunches.Count);
        Assert.StartsWith($"pid {first.Id} exited", relaunches[0]);
        Assert.Contains($"new pid {second.Id}", relaunches[0]);
        Assert.StartsWith($"pid {second.Id} exited", relaunches[1]);
        Assert.Contains($"new pid {third.Id}", relaunches[1]);
    }

    [Fact]
    public async Task A_start_function_that_returns_the_game_itself_boots_that_process()
    {
        var injected = new List<Injected>();
        int searched = 0;
        int pid = 0;
        var booter = Booter(injected, onInject: p => Log(p.Id, "RESULT ok"),
            find: (_, _, _, _, _) => { searched++; return Task.FromResult<Process?>(null); });
        var result = await booter.BootAsync(Game.Dsr, () => { var p = Spawn(); pid = p.Id; return p; }, Quick);

        Assert.Equal(BootOutcome.Ok, result.Outcome);
        Assert.Equal([pid], injected.Select(i => i.Pid));
        Assert.Equal(0, searched);
    }

    [Fact]
    public async Task A_start_function_that_returns_a_launcher_is_disposed_and_the_game_is_searched_by_name()
    {
        var injected = new List<Injected>();
        var launcher = Spawn();
        var game = Spawn();
        int searched = 0;
        var booter = Booter(injected, onInject: p => Log(p.Id, "RESULT ok"), isGame: (_, _) => false,
            find: (_, _, _, _, _) => { searched++; return Task.FromResult<Process?>(Process.GetProcessById(game.Id)); });
        var result = await booter.BootAsync(Game.Ds3, () => Process.GetProcessById(launcher.Id), Quick);

        Assert.Equal(BootOutcome.Ok, result.Outcome);
        Assert.Equal([game.Id], injected.Select(i => i.Pid));
        Assert.Equal(1, searched);
        Assert.False(launcher.HasExited); // disposed, never killed (me3.exe lives as long as the game)
    }

    /// <summary>A launcher that exits at once (me3 exits 0 even when it refused, e.g. "require_steam"), as a short-lived process.</summary>
    Process SpawnQuickExit()
    {
        var p = Process.Start(new ProcessStartInfo(OperatingSystem.IsWindows() ? "cmd" : "true", OperatingSystem.IsWindows() ? "/c exit 0" : "")
        { UseShellExecute = false, CreateNoWindow = true })!;
        _spawned.Add(p.Id);
        return p;
    }

    [Fact]
    public async Task A_launcher_that_exits_with_no_game_come_up_fails_the_boot_at_once()
    {
        var injected = new List<Injected>();
        var booter = Booter(injected, isGame: (_, _) => false,
            find: async (_, _, timeout, _, ct) => { await Task.Delay(timeout, ct); return null; });
        var clock = Stopwatch.StartNew();
        var result = await booter.BootAsync(Game.Ds3, SpawnQuickExit, Quick);

        Assert.True(result.StarterExited);
        Assert.Equal(BootOutcome.NoResult, result.Outcome);
        Assert.Contains("did not start", result.Detail);
        Assert.Contains("exited", result.Detail);
        Assert.Empty(injected);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(15), $"took {clock.Elapsed}"); // not the 90 s search
    }

    [Fact]
    public async Task A_launcher_that_exits_while_the_game_comes_up_does_not_fail_the_boot()
    {
        var injected = new List<Injected>();
        var game = Spawn();
        var booter = Booter(injected, onInject: p => Log(p.Id, "RESULT ok"), isGame: (_, _) => false,
            // The game is found a little after the launcher handed off and exited.
            find: async (_, _, _, _, ct) => { await Task.Delay(TimeSpan.FromSeconds(1), ct); return Process.GetProcessById(game.Id); },
            gameStartedSince: (_, _) => true);
        var result = await booter.BootAsync(Game.Ds3, SpawnQuickExit, Quick);

        Assert.False(result.StarterExited);
        Assert.Equal(BootOutcome.Ok, result.Outcome);
        Assert.Equal([game.Id], injected.Select(i => i.Pid));
    }

    /// <summary>
    /// Adversarial pass: every other test here replaces the "is it the game itself" check with a constant, so the real one
    /// (the process name against GameProcesses.ProcessName) was never run. A copy of sleep named DarkSoulsII stands in for
    /// the game (Linux; on Windows the name check is the same string compare on "DarkSoulsII"); one named me3 for a launcher.
    /// </summary>
    [Theory]
    [InlineData("DarkSoulsII", true)]
    [InlineData("me3", false)]
    public async Task The_real_name_check_tells_the_game_from_a_launcher(string name, bool isGame)
    {
        if (OperatingSystem.IsWindows()) return; // a copied POSIX sleep stands in for the exe
        string sleep = File.Exists("/bin/sleep") ? "/bin/sleep" : "/usr/bin/sleep";
        string copy = Path.Combine(_dir, "bin", name);
        Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
        File.Copy(sleep, copy);
        File.SetUnixFileMode(copy, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

        var injected = new List<Injected>();
        int searched = 0;
        var booter = new GameBooter(Dll(), WorkDir)
        {
            FallbackScript = _ => null,
            Inject = (p, _, _) => { injected.Add(new(p.Id, DateTime.Now)); Log(p.Id, "RESULT ok"); },
            ConfirmServerBlock = (_, _) => GameBooter.ServerBlockOk,
            KillStartedSince = (_, _) => 0,
            FindProcess = (_, _, _, _, _) => { searched++; return Task.FromResult<Process?>(null); },
            // IsGameProcess: the real default
        };
        int pid = 0;
        var result = await booter.BootAsync(Game.Ds2, () =>
        {
            var p = Process.Start(new ProcessStartInfo(copy, "60") { UseShellExecute = false })!;
            _spawned.Add(p.Id);
            pid = p.Id;
            return p;
        }, Quick);

        if (isGame)
        {
            Assert.Equal(BootOutcome.Ok, result.Outcome);
            Assert.Equal([pid], injected.Select(i => i.Pid));
            Assert.Equal(0, searched);
        }
        else
        {
            Assert.Empty(injected);   // a launcher is never injected
            Assert.Equal(1, searched); // the game is searched by name, as before
        }
    }

    [Fact]
    public void The_default_work_dir_is_under_the_launcher_folder_never_the_real_local_app_data()
    {
        Assert.Equal(AppDataPaths.Autoboot, GameBooter.DefaultWorkDir);
        Assert.StartsWith(AppDataPaths.Root + Path.DirectorySeparatorChar, GameBooter.DefaultWorkDir);
        Assert.StartsWith(Path.GetFullPath(Path.GetTempPath()), GameBooter.DefaultWorkDir);
    }

    // ---- the FromSoftware server block (native/AutoBoot/src/serverblock.h): proven, or the game is closed

    [Fact]
    public async Task A_confirmed_server_block_lets_the_boot_go_on()
    {
        var injected = new List<Injected>();
        var killed = new List<int>();
        var asked = new List<int>();
        var booter = Booter(injected, onInject: p => Log(p.Id, "RESULT ok"), killed: killed,
            confirm: (p, _) => { asked.Add(p.Id); return GameBooter.ServerBlockOk; });
        var game = Spawn();
        var result = await booter.BootAsync(booter.Begin(Game.Dsr, Quick), game, DateTime.Now);

        Assert.Equal(BootOutcome.Ok, result.Outcome);
        Assert.Equal([game.Id], asked);
        Assert.Equal(game.Id, booter.ServerBlockConfirmedPid);
        Assert.Empty(killed);
    }

    [Theory]
    [InlineData(0u)]
    [InlineData(1u)]
    public async Task A_server_block_that_does_not_confirm_closes_the_game(uint answer)
    {
        var injected = new List<Injected>();
        var killed = new List<int>();
        var booter = Booter(injected, onInject: p => Log(p.Id, "RESULT ok"), killed: killed, confirm: (_, _) => answer);
        var game = Spawn();
        var result = await booter.BootAsync(booter.Begin(Game.Ds3, Quick), game, DateTime.Now);

        Assert.Equal(BootOutcome.ServerBlockFailed, result.Outcome);
        Assert.Equal([game.Id], killed);
        Assert.Null(booter.ServerBlockConfirmedPid);
        Assert.Contains("FromSoftware", result.Detail);
    }

    [Fact]
    public async Task A_server_block_call_that_throws_closes_the_game()
    {
        var killed = new List<int>();
        var booter = Booter([], killed: killed, confirm: (_, _) => throw new TimeoutException("DscServerBlock did not return in time."));
        var game = Spawn();
        var result = await booter.BootAsync(booter.Begin(Game.Ds2, Quick), game, DateTime.Now);

        Assert.Equal(BootOutcome.ServerBlockFailed, result.Outcome);
        Assert.Equal([game.Id], killed);
        Assert.Contains("did not return in time", result.Detail);
    }

    [Fact]
    public async Task A_boot_dll_that_cannot_be_loaded_closes_the_game_instead_of_the_key_script()
    {
        var killed = new List<int>();
        var booter = Booter([], onInject: _ => throw new InvalidOperationException("LoadLibraryW failed"), killed: killed);
        var game = Spawn();
        var result = await booter.BootAsync(booter.Begin(Game.Dsr, Quick), game, DateTime.Now);

        Assert.Equal(BootOutcome.ServerBlockFailed, result.Outcome);
        Assert.Equal([game.Id], killed);
    }

    [Fact]
    public async Task A_boot_that_never_proves_the_block_sweeps_for_a_late_copy_of_the_game()
    {
        var sweeps = new List<Game>();
        var booter = Booter([], sweeps: sweeps); // the start returns nothing and no game is ever found
        var result = await booter.BootAsync(Game.Ds3, () => null, Quick);

        Assert.Equal(BootOutcome.NoResult, result.Outcome); // nothing was running to close
        Assert.Equal([Game.Ds3], sweeps);
    }

    [Fact]
    public async Task Without_the_requirement_nothing_is_confirmed_or_closed()
    {
        var killed = new List<int>();
        var sweeps = new List<Game>();
        var asked = 0;
        var booter = Booter([], onInject: p => Log(p.Id, "RESULT ok"), killed: killed, sweeps: sweeps,
            confirm: (_, _) => { asked++; return 0; });
        var game = Spawn();
        var result = await booter.BootAsync(booter.Begin(Game.Dsr, Quick with { RequireServerBlock = false }), game, DateTime.Now);

        Assert.Equal(BootOutcome.Ok, result.Outcome);
        Assert.Equal(0, asked);
        Assert.Empty(killed);
        Assert.Empty(sweeps);
    }

    [Fact]
    public void The_ini_carries_the_server_block_and_requires_it_by_default()
    {
        var ini = new AutoBootSettings().ToIni();
        Assert.Contains("[serverblock]\r\nmode = all\r\nrequired = 1\r\n", ini);
        Assert.Contains("[autoboot]\r\nenabled = 1\r\n", ini);
        var coop = new AutoBootSettings { ServerBlock = ServerBlockMode.FromSoftware, Enabled = false }.ToIni();
        Assert.Contains("mode = fromsoftware", coop);
        Assert.Contains("[autoboot]\r\nenabled = 0\r\n", coop);
    }
}

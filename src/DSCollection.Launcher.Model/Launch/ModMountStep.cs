using DSCollection.Core.Common;
using DSCollection.Core.Launch;
using DSCollection.Core.Model;
using DSCollection.Launcher.Model.Launch.Classic;

namespace DSCollection.Launcher.Model.Launch;

/// <summary>
/// "Mount for the session" for the launcher and dsc (docs/research/mod-mount.md, section 9). The vanilla game folder is the
/// resting state:
/// <list type="bullet">
/// <item>start-up (and every dsc command that launches): <see cref="RecoverAll"/> undoes any leftover mount of a crash;</item>
/// <item>first step of every launch (<see cref="PlayModeStep"/>): <see cref="BeforePlayMode"/> recovers the game; a Classic
/// launch also brings DSR to stock and refuses unless the folder is clean;</item>
/// <item>Collection launch: <see cref="Step"/> mounts DSR / DS2 before the save write and checks it again right before the
/// start (<see cref="IBeforeStartStep"/>); DS3 is only checked (stray Mod Engine 1 files, me3's prerequisites), me3 serves
/// its mod;</item>
/// <item>after the game exits: <see cref="UnmountStep"/>, and <see cref="RunAfterExitAsync"/> recovers even when the game
/// was never seen. A launch that does not start is unmounted at once (<see cref="ILaunchAbortStep"/>).</item>
/// </list>
/// The sources come from the settings each time, so a settings change applies to the next launch. Mount, unmount and
/// recovery are serialised across processes (the launcher and dsc) by a named mutex.
/// </summary>
public sealed class ModMountWiring
{
    readonly LauncherSettings _settings;
    readonly string _dataDir;
    readonly Func<Game, bool>? _isRunning;
    readonly ModMountFileSystem? _fs;

    public ModMountWiring(LauncherSettings settings, string? dataDirectory = null, Func<Game, bool>? isRunning = null, ModMountFileSystem? fileSystem = null)
    {
        _settings = settings;
        _dataDir = dataDirectory ?? LauncherSettings.DefaultDirectory;
        _isRunning = isRunning;
        _fs = fileSystem;
        Me3Required = g => g == Game.Ds3 && string.IsNullOrWhiteSpace(settings.For(g).LaunchProgram);
        Step = new ModMountStep(this);
        UnmountStep = new ModUnmountStep(this);
    }

    public LauncherSettings Settings => _settings;
    public string DataDirectory => _dataDir;

    /// <summary>The pre-launch mount (Collection only). Register it before the save write.</summary>
    public ModMountStep Step { get; }

    /// <summary>The post-exit unmount. Put it first in the post-exit steps (it does not depend on the read-back).</summary>
    public ModUnmountStep UnmountStep { get; }

    /// <summary>Whether DS3's Collection start goes through me3 (then its prerequisites are checked before the save write).
    /// Default: no DS3 launch program is set. The Godot launcher also passes "the Multiplayer tab has DS3 offline".</summary>
    public Func<Game, bool> Me3Required { get; set; }

    /// <summary>Whether this process runs inside an MSIX package (the Claude app): its new files under AppData are redirected.</summary>
    public Func<bool> IsPackaged { get; set; } = () => AppDataPaths.IsPackaged;

    /// <summary>Attempts and delay per file operation of the engine (tests shorten them).</summary>
    public int Retries { get; init; } = 5;
    public TimeSpan RetryDelay { get; init; } = TimeSpan.FromMilliseconds(400);

    /// <summary>
    /// How long the post-exit unmount waits for the game to stay gone: a game started outside Steam can exit and be started
    /// again by Steam with a new pid (GameBooter retries for it), and an unmount in that gap would boot the second one vanilla.
    /// </summary>
    public TimeSpan ExitSettle { get; init; } = TimeSpan.FromSeconds(8);

    /// <summary>How long a mount waits for another process's mount to finish.</summary>
    public TimeSpan LockTimeout { get; init; } = TimeSpan.FromSeconds(60);

    public ModSources Sources() => new(_settings.ModSourceRoots(), _dataDir);

    public ModMount Engine() => new(Sources(), _dataDir, _fs, _isRunning) { Retries = Retries, RetryDelay = RetryDelay };

    public Me3Launch Me3() => new(Sources(), _settings.Me3Options() with
    {
        SaveRoot = Ds3SaveRoot,
        IsSteamRunning = IsSteamRunning,
    }, _dataDir);

    /// <summary>%APPDATA%\DarkSoulsIII for the me3 save check (null: the real one; tests set it).</summary>
    public string? Ds3SaveRoot { get; init; }

    /// <summary>Whether Steam runs, for the me3 check (null: the process check on Windows).</summary>
    public Func<bool>? IsSteamRunning { get; init; }

    /// <summary>The folder a game's mount works in: DSR's install folder, DS2's and DS3's Game\.</summary>
    public string FolderOf(Game game) => _settings.ExeDirOf(game);

    public IReadOnlyDictionary<Game, string> Folders() => Enum.GetValues<Game>().ToDictionary(g => g, FolderOf);

    // ---------------------------------------------------------------- start-up and play mode

    /// <summary>
    /// Start-up recovery: undoes every leftover mount (journals in the data folder and mirrors in the game folders). Never
    /// throws; one line per game that had something to do. "Deferred" is normal while a game runs. Games in
    /// <paramref name="except"/> are left alone (the launcher passes the games whose session is still going, e.g. a game
    /// Steam has not started yet, so a focus-in never unmounts it before it boots).
    /// </summary>
    public IReadOnlyList<string> RecoverAll(IReadOnlyCollection<Game>? except = null)
    {
        var lines = new List<string>();
        try
        {
            Locked(() =>
            {
                var engine = Engine();
                // A game whose Collection session is going (here or in another process: the launcher, dsc boot) is left
                // alone: between the start and the game process appearing it is mounted and "not running".
                var skip = new HashSet<Game>(except ?? []);
                foreach (var g in Enum.GetValues<Game>())
                {
                    if (skip.Contains(g)) continue;
                    if (InSession(g)) skip.Add(g);
                    else if (InSessionElsewhere(g))
                    {
                        skip.Add(g);
                        lines.Add($"{Short(g)}: left alone: another DSCollection process (the launcher or dsc boot) has a session of it going.");
                    }
                }
                var results = skip.Count > 0
                    ? Enum.GetValues<Game>().Where(g => !skip.Contains(g)).SelectMany(g => RecoverGameCore(engine, g)).ToList()
                    : engine.Recover(Folders());
                foreach (var r in results)
                    if (r.Outcome != UnmountOutcome.NothingMounted || r.Kept.Count > 0)
                        lines.Add($"{Short(r.Game)}: {r.Outcome}: {r.Message}");
                // A game still running (it outlived an earlier launcher) or a file still locked: recovered once it can be,
                // not only at the next start-up or focus-in (audit 2026-10-30).
                foreach (var g in results.Where(r => r.Outcome == UnmountOutcome.Deferred && r.Game is not null).Select(r => r.Game!.Value).Distinct()) WatchDeferred(g);
                foreach (var g in skip.Where(g => !InSession(g) && InSessionElsewhere(g))) WatchDeferred(g);
            });
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { lines.Add($"mod mount recovery: {ex.Message}"); }
        return lines;
    }

    /// <summary>
    /// One game's leftovers only: its mount in its configured folder, and a data-folder journal of that game naming another
    /// folder (a scratch copy). ModMount.Recover(game, folder) would also unmount the other games' data-folder journals.
    /// </summary>
    static IReadOnlyList<UnmountResult> RecoverIn(ModMount engine, Game game, string? folder)
    {
        var results = new List<UnmountResult>();
        var folders = new List<string>();
        if (folder != null) folders.Add(Path.GetFullPath(folder));
        string primary = engine.JournalPath(game);
        if (File.Exists(primary))
        {
            try
            {
                var j = MountJournal.Parse(ModMountFileSystem.ReadAllTextShared(primary), primary);
                if (j.Game == game) folders.Add(Path.GetFullPath(j.GameFolder));
            }
            catch (InvalidDataException e) { results.Add(new UnmountResult(game, UnmountOutcome.Unreadable, e.Message + " It was left untouched.", [e.Message], [])); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                results.Add(new UnmountResult(game, UnmountOutcome.Unreadable, $"{primary} could not be read ({e.Message}). It was left untouched.", [e.Message], []));
            }
        }
        foreach (var f in folders.Distinct(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal))
        {
            var r = engine.Unmount(game, f);
            if (r.Outcome != UnmountOutcome.NothingMounted || results.Count == 0) results.Add(r);
        }
        return results;
    }

    IReadOnlyList<UnmountResult> RecoverGameCore(ModMount engine, Game game) => RecoverIn(engine, game, FolderOf(game));

    /// <summary>
    /// The first thing a launch does, in both modes, before the play-mode switch: undo a leftover mount of this game. A
    /// Classic launch then brings DSR to stock (the one-time baseline) and refuses unless the game folder is clean (no
    /// journal, no mod file outside a mount: Classic and official online play stay vanilla).
    /// </summary>
    public StepResult BeforePlayMode(Game game, PlayMode mode)
    {
        try
        {
            StepResult? result = null;
            Locked(() => result = BeforePlayModeCore(game, mode));
            return result!;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return StepResult.Abort($"mod mount check failed: {ex.Message}"); }
    }

    StepResult BeforePlayModeCore(Game game, PlayMode mode)
    {
        if (InSessionElsewhere(game))
            return StepResult.Abort($"another DSCollection process (the launcher or dsc boot) has a {Short(game)} session going; " +
                "start this one after that game has exited.");
        var engine = Engine();
        string folder = FolderOf(game);
        var notes = new List<string>();
        foreach (var r in RecoverIn(engine, game, folder))
        {
            if (r.Outcome == UnmountOutcome.NothingMounted) continue;
            if (!r.Ok) return StepResult.Abort($"a leftover {Short(game)} mount could not be undone ({r.Outcome}): {r.Message}");
            notes.Add($"leftover mount undone: {r.Message}");
        }
        if (mode == PlayMode.Classic)
        {
            if (ClassicFiles.ManualInstallProblem(game, folder) is { } manual) return StepResult.Abort(manual);
            var b = engine.EnsureBaseline(game, folder);
            if (!b.Ok) return StepResult.Abort($"Classic needs the stock {Short(game)} files: {b.Message}");
            if (b.Log.Count > 0) notes.Add(b.Message);
            var s = engine.Status(game, folder);
            if (!s.Clean)
                return StepResult.Abort($"Classic plays {Short(game)} unmodded, but its folder {folder} is not clean: {string.Join("; ", s.Notes.DefaultIfEmpty(s.Phase?.ToString() ?? "?"))}. " +
                    $"Nothing was moved; see dsc mods status {Arg(game)}.");
            notes.Add("game folder clean");
        }
        return StepResult.Done(notes.Count == 0 ? "nothing mounted" : string.Join("; ", notes));
    }

    // ---------------------------------------------------------------- mount / unmount

    /// <summary>Mounts <paramref name="game"/>'s Collection mod (DSR, DS2) or checks DS3. Used by <see cref="Step"/> and dsc.</summary>
    public StepResult MountFor(Game game, bool checkMe3)
    {
        try
        {
            StepResult? result = null;
            Locked(() => result = MountCore(game, checkMe3));
            return result!;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return StepResult.Abort($"mod mount failed: {ex.Message}"); }
    }

    StepResult MountCore(Game game, bool checkMe3)
    {
        var engine = Engine();
        string folder = FolderOf(game);
        if (game == Game.Ds2 && IsPackaged() && UnderAppData(engine.Sources.Ds2LordranDir))
            return StepResult.Abort("this process runs inside an app package (the Claude app): DS2's lordran\\ junction would point at the package's own copy of " +
                $"{engine.Sources.Ds2LordranDir}, which the game cannot see. Start the launcher yourself, or set Ds2LordranDir to a folder outside AppData.");
        var r = engine.Mount(game, folder);
        string detail = r.Log.Where(l => l.Contains("warning", StringComparison.OrdinalIgnoreCase) || l.Contains("copy", StringComparison.OrdinalIgnoreCase)).Take(3) is var w && w.Any()
            ? $" [{string.Join("; ", w)}]" : "";
        if (!r.Ok) return StepResult.Abort($"{r.Message}{detail}");
        if (game != Game.Ds3) return StepResult.Done($"{r.Outcome}: {r.Message}{detail}");

        // Core's line says DS3 boots through me3; this launch does not (a launch program, an online mode, dsc boot --start).
        if (!checkMe3) return StepResult.Done("nothing goes in the DS3 folder; this launch does not start through me3, so me3 is not checked");
        var me3 = Me3();
        if (me3.Problem() is { } p) return StepResult.Abort(p);
        string others = me3.FoldersWithoutSavefile() is { Count: > 0 } f
            ? $"; note: {string.Join(", ", f.Select(Path.GetFileName))} has DS30000.sl2 but no {me3.Options.Savefile} (me3 would copy Classic's save there if that account plays)" : "";
        return StepResult.Done($"nothing goes in the DS3 folder; me3 serves {string.Join(" + ", me3.Packages)}{others}");
    }

    /// <summary>Unmounts <paramref name="game"/> (DSR, DS2); DS3 has nothing mounted.</summary>
    public UnmountResult UnmountFor(Game game)
    {
        try
        {
            UnmountResult? result = null;
            Locked(() => result = Engine().Unmount(game, FolderOf(game)));
            return result!;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return new UnmountResult(game, UnmountOutcome.Deferred, $"unmount failed ({ex.Message}); the next start recovers it", [ex.Message], []);
        }
    }

    /// <summary>
    /// Recovers one game only (after <see cref="PostExit"/>, which skips its steps when the game was never seen) and ends
    /// this process's session of it. A session of another process is left alone (Deferred).
    /// </summary>
    public IReadOnlyList<UnmountResult> RecoverGame(Game game)
    {
        try
        {
            IReadOnlyList<UnmountResult> result = [];
            Locked(() =>
            {
                if (!InSession(game) && InSessionElsewhere(game))
                {
                    string m = $"{Short(game)}: left alone: another DSCollection process (the launcher or dsc boot) has a session of it going.";
                    result = [new UnmountResult(game, UnmountOutcome.Deferred, m, [m], [])];
                    return;
                }
                result = RecoverGameCore(Engine(), game);
                EndSession(game);
                // The unmount after the exit and this recovery both found a file still locked (antivirus, Steam): try again
                // once it is free, not only at the next start-up (audit 2026-10-30).
                if (result.Any(r => r.Outcome == UnmountOutcome.Deferred)) WatchDeferred(game);
            });
            return result;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return [new UnmountResult(game, UnmountOutcome.Deferred, $"recovery failed ({ex.Message}); the next start recovers it", [ex.Message], [])];
        }
    }

    public MountStatus Status(Game game) => Engine().Status(game, FolderOf(game));

    /// <summary>
    /// <see cref="PostExit.RunAfterExitAsync"/> with the unmount first for a Collection launch, then a recovery of the game
    /// in every case, so a game that was never seen (or a launch that did not start) leaves no mount behind.
    /// </summary>
    public async Task<IReadOnlyList<string>> RunAfterExitAsync(LaunchRequest request, LaunchOutcome outcome, IEnumerable<IPostExitStep> steps,
        DateTime launchedUtc, CancellationToken cancel = default, TimeSpan? findTimeout = null)
    {
        var list = steps.ToList();
        if (request.Mode == PlayMode.Collection && !list.Contains(UnmountStep)) list.Insert(0, UnmountStep);
        var log = new List<string>();
        long? session = SessionToken(request.Game);
        try { log.AddRange(await PostExit.RunAfterExitAsync(request, outcome, list, launchedUtc, cancel, findTimeout).ConfigureAwait(false)); }
        finally
        {
            // The me3.exe that started this DS3 must not outlive it.
            if (request.Game == Game.Ds3)
            {
                var exited = DateTime.Now;
                log.AddRange(await Task.Run(() => Me3Launch.EndLeftovers(exited), CancellationToken.None).ConfigureAwait(false));
            }
            // A newer launch of the game started meanwhile (this one's game was never seen): its mount is its own.
            if (SessionToken(request.Game) is { } now && now != session)
                log.Add("Mod mount recovery: skipped, a newer launch of the game has its own session.");
            else
                foreach (var r in await Task.Run(() => RecoverGame(request.Game), CancellationToken.None).ConfigureAwait(false))
                    if (r.Outcome != UnmountOutcome.NothingMounted) log.Add($"Mod mount recovery: {r.Outcome}: {r.Message}");
        }
        return log;
    }

    // ---------------------------------------------------------------- deferred recoveries

    /// <summary>How often a deferred recovery looks whether the game has exited (tests shorten it).</summary>
    public TimeSpan DeferredPoll { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>The longest wait between two tries of a recovery a locked file keeps deferring.</summary>
    public TimeSpan DeferredMaxBackoff { get; init; } = TimeSpan.FromMinutes(1);

    /// <summary>A line for each deferred recovery that has run (the launcher prints it, as it does <see cref="RecoverAll"/>'s).</summary>
    public event Action<string>? DeferredRecovered;

    readonly Dictionary<Game, Task> _watchers = [];

    /// <summary>
    /// Whether this process still has mount work to finish: a Collection session (its post-exit unmount has not run yet) or a
    /// deferred recovery waiting for the game to exit. The launcher's close handler keeps the process alive (window hidden)
    /// until <see cref="WhenIdleAsync"/> returns: closing it while the game runs would leave the game folder modded, and a
    /// later start from Steam would run the mod online (audit 2026-10-30).
    /// </summary>
    public bool HasPendingWork
    {
        get { lock (_sessionLock) return _sessions.Count > 0 || _watchers.Values.Any(t => !t.IsCompleted); }
    }

    /// <summary>Completes once <see cref="HasPendingWork"/> is false.</summary>
    public async Task WhenIdleAsync(CancellationToken cancel = default)
    {
        while (HasPendingWork) await Task.Delay(TimeSpan.FromMilliseconds(250), cancel).ConfigureAwait(false);
    }

    /// <summary>The latest deferred recovery of <paramref name="game"/> (going or finished), or null when none was needed.</summary>
    public Task? DeferredRecovery(Game game)
    {
        lock (_sessionLock) return _watchers.TryGetValue(game, out var t) ? t : null;
    }

    /// <summary>
    /// Recovers <paramref name="game"/> as soon as it can: once the game has exited and stayed gone for <see cref="ExitSettle"/>
    /// and no session of it is going here or in another process; again, with a growing pause, while a locked file defers
    /// it. Stops when the recovery is done or a new session of the game starts in this process (its own post-exit recovers
    /// it). One watcher per game.
    /// </summary>
    internal void WatchDeferred(Game game)
    {
        if (game == Game.Ds3) return; // nothing is mounted in DS3's folder
        lock (_sessionLock)
        {
            if (_watchers.TryGetValue(game, out var t) && !t.IsCompleted) return;
            _watchers[game] = Task.Run(() => WatchAsync(game));
        }
    }

    async Task WatchAsync(Game game)
    {
        var pause = DeferredPoll;
        while (true)
        {
            await Task.Delay(pause).ConfigureAwait(false);
            if (InSession(game)) return;
            bool running;
            try { running = IsRunning(game); } catch (Exception) { running = false; }
            if (running) { pause = DeferredPoll; continue; }
            await SettleAfterExitAsync(game).ConfigureAwait(false);
            IReadOnlyList<UnmountResult> results = [];
            bool skipped = false;
            try
            {
                Locked(() =>
                {
                    if (InSession(game) || InSessionElsewhere(game)) { skipped = true; return; }
                    results = RecoverGameCore(Engine(), game);
                });
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Report($"{Short(game)}: deferred recovery failed ({ex.Message}); trying again");
                skipped = true;
            }
            if (InSession(game)) return;
            if (skipped) { pause = DeferredPoll; continue; }
            foreach (var r in results)
                if (r.Outcome != UnmountOutcome.NothingMounted || r.Kept.Count > 0) Report($"{Short(r.Game)}: {r.Outcome}: {r.Message}");
            if (!results.Any(r => r.Outcome == UnmountOutcome.Deferred)) return;
            pause = TimeSpan.FromTicks(Math.Min(Math.Max(pause.Ticks, DeferredPoll.Ticks) * 2, Math.Max(DeferredMaxBackoff.Ticks, DeferredPoll.Ticks)));
        }
    }

    void Report(string line)
    {
        try { DeferredRecovered?.Invoke(line); } catch (Exception) { }
    }

    // ---------------------------------------------------------------- sessions

    readonly object _sessionLock = new();
    readonly Dictionary<Game, (long Token, FileStream? Lock)> _sessions = [];
    static long _lastToken;

    /// <summary>
    /// &lt;data&gt;\mount\&lt;game&gt;.session: held open (no sharing) by the process whose Collection session of the game is
    /// going, so another process's recovery leaves the mount alone. A crashed process's handle is closed by the OS, so a
    /// leftover file means nothing.
    /// </summary>
    public string SessionLockPath(Game game) => Path.Combine(_dataDir, "mount", game.ToString().ToLowerInvariant() + ".session");

    /// <summary>
    /// Marks a Collection session of <paramref name="game"/> as going in this process, from the mount until the game has
    /// exited (<see cref="ModMountStep"/> and dsc boot call it): recovery (start-up, focus-in, another process) leaves its
    /// mount alone meanwhile. Returns the session's token. A new session of the same game replaces the old one.
    /// </summary>
    public long BeginSession(Game game)
    {
        lock (_sessionLock)
        {
            long token = Interlocked.Increment(ref _lastToken);
            var fs = _sessions.TryGetValue(game, out var old) ? old.Lock : null;
            _sessions[game] = (token, fs ?? TryHoldLock(game));
            return token;
        }
    }

    /// <summary>Ends this process's session of <paramref name="game"/> (only the one with <paramref name="token"/>, when given).</summary>
    public void EndSession(Game game, long? token = null)
    {
        lock (_sessionLock)
        {
            if (!_sessions.TryGetValue(game, out var s) || (token is { } t && s.Token != t)) return;
            _sessions.Remove(game);
            if (s.Lock is null) return;
            s.Lock.Dispose();
            try { File.Delete(SessionLockPath(game)); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>Whether this process has a Collection session of <paramref name="game"/> going.</summary>
    public bool InSession(Game game) => SessionToken(game) is not null;

    internal long? SessionToken(Game game)
    {
        lock (_sessionLock) return _sessions.TryGetValue(game, out var s) ? s.Token : null;
    }

    /// <summary>Whether another process (the launcher, dsc boot) holds <paramref name="game"/>'s session lock.</summary>
    public bool InSessionElsewhere(Game game)
    {
        lock (_sessionLock) if (_sessions.TryGetValue(game, out var s) && s.Lock is not null) return false; // the lock is ours
        string path = SessionLockPath(game);
        if (!File.Exists(path)) return false;
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            return false;
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException or UnauthorizedAccessException) { return false; }
        catch (IOException) { return true; } // sharing violation: held open by a live process
    }

    FileStream? TryHoldLock(Game game)
    {
        string path = SessionLockPath(game);
        for (int i = 0; i < 3; i++)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                var fs = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                fs.SetLength(0);
                var text = System.Text.Encoding.UTF8.GetBytes($"pid {Environment.ProcessId}, {DateTime.UtcNow:u}\n");
                fs.Write(text);
                fs.Flush();
                return fs;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Thread.Sleep(50); }
        }
        return null; // in-process tracking only
    }

    internal bool IsRunning(Game game) => _isRunning?.Invoke(game) ?? Core.Launch.ModMount.IsGameRunning(game);

    /// <summary>Waits until <paramref name="game"/> has stayed gone for <see cref="ExitSettle"/> (a Steam relaunch is waited out too).</summary>
    internal async Task SettleAfterExitAsync(Game game)
    {
        if (ExitSettle <= TimeSpan.Zero) return;
        var step = TimeSpan.FromMilliseconds(Math.Clamp(ExitSettle.TotalMilliseconds / 8, 10, 500));
        var quietSince = DateTime.UtcNow;
        while (DateTime.UtcNow - quietSince < ExitSettle)
        {
            await Task.Delay(step).ConfigureAwait(false);
            bool running;
            try { running = IsRunning(game); } catch (Exception) { running = false; }
            if (running) quietSince = DateTime.UtcNow;
        }
    }

    // ---------------------------------------------------------------- helpers

    /// <summary>One mount, unmount or recovery at a time on this PC (the launcher and dsc share the game folders).</summary>
    void Locked(Action action)
    {
        Mutex? mutex = null;
        bool owned = false;
        try
        {
            try
            {
                mutex = new Mutex(false, @"Local\DSCollection-ModMount");
                try { owned = mutex.WaitOne(LockTimeout); }
                catch (AbandonedMutexException) { owned = true; } // the other process died mid-mount: its journal is recovered below
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or WaitHandleCannotBeOpenedException or PlatformNotSupportedException or NotSupportedException)
            {
                mutex?.Dispose();
                mutex = null; // no named mutex here: go on without one
                owned = true;
            }
            if (!owned) throw new TimeoutException("another DSCollection process (the launcher or dsc) is mounting or unmounting a game; try again when it has finished");
            action();
        }
        finally
        {
            if (owned && mutex != null) { try { mutex.ReleaseMutex(); } catch (ApplicationException) { } }
            mutex?.Dispose();
        }
    }

    static bool UnderAppData(string path)
    {
        string full;
        try { full = Path.GetFullPath(path); } catch (Exception) { return false; }
        foreach (var root in new[]
                 {
                     AppDataPaths.LocalAppData,
                     Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                     Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                 })
        {
            if (string.IsNullOrEmpty(root)) continue;
            string r = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)) + Path.DirectorySeparatorChar;
            if (full.StartsWith(r, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    internal static string Short(Game? game) => game is { } g ? GameInfo.Of(g).Label : "?";
    static string Arg(Game game) => GameInfo.Of(game).Short.ToLowerInvariant();
}

/// <summary>
/// Collection launches only: mounts the game's mod into its folder (DSR: hard links over the stock files, parked for the
/// session; DS2: Echoes of Lordran's dinput8.dll and the lordran\ junction) before the save write, so a refused mount
/// writes nothing. Right before the start it mounts again, which is a no-op unless a later step rewrote a source (the
/// difficulty writer replaces files, which a hard link would not follow). DS3: checks only (me3 serves its mod). A launch
/// that does not start is unmounted at once.
/// </summary>
public sealed class ModMountStep : IPreLaunchStep, IBeforeStartStep, ILaunchAbortStep
{
    readonly ModMountWiring _w;

    internal ModMountStep(ModMountWiring wiring) => _w = wiring;

    public string Name => "Mods";

    public bool RunsIn(PlayMode mode) => mode == PlayMode.Collection;

    public Task<StepResult> RunAsync(LaunchRequest request, CancellationToken cancel) =>
        Task.Run(() =>
        {
            // The session starts before the mount: from here until the game has exited, recovery leaves the mount alone.
            if (request.Game != Game.Ds3) _w.BeginSession(request.Game);
            return _w.MountFor(request.Game, _w.Me3Required(request.Game));
        }, cancel);

    public Task<StepResult> BeforeStartAsync(LaunchRequest request, CancellationToken cancel) =>
        Task.Run(() =>
        {
            if (request.Game == Game.Ds3) return StepResult.Done("");
            var r = _w.MountFor(request.Game, false);
            return r.Ok && r.Message.StartsWith(nameof(MountOutcome.AlreadyMounted), StringComparison.Ordinal) ? StepResult.Done("") : r;
        }, cancel);

    public Task<string?> OnLaunchAbortedAsync(LaunchRequest request, CancellationToken cancel) =>
        Task.Run<string?>(() =>
        {
            if (request.Game == Game.Ds3) return null;
            var r = _w.UnmountFor(request.Game);
            _w.EndSession(request.Game);
            return r.Outcome == UnmountOutcome.NothingMounted ? null : $"launch did not start, unmounted: {r.Outcome}: {r.Message}";
        }, CancellationToken.None);
}

/// <summary>After a Collection session: puts the game folder back to vanilla. Independent of the read-back.</summary>
public sealed class ModUnmountStep : IPostExitStep
{
    readonly ModMountWiring _w;

    internal ModUnmountStep(ModMountWiring wiring) => _w = wiring;

    public string Name => "Unmount mods";

    public Task<StepResult> RunAsync(LaunchRequest request, CancellationToken cancel) =>
        Task.Run(async () =>
        {
            if (request.Mode != PlayMode.Collection || request.Game == Game.Ds3) return StepResult.Done("nothing mounted");
            long? session = _w.SessionToken(request.Game);
            await _w.SettleAfterExitAsync(request.Game).ConfigureAwait(false);
            // The player started the game again while this waited: that launch mounted for its own session.
            if (_w.SessionToken(request.Game) is { } now && now != session)
                return StepResult.Done("left mounted: a new launch of the game has its own session");
            var r = _w.UnmountFor(request.Game);
            if (r.Ok) _w.EndSession(request.Game, session);
            string kept = r.Kept.Count > 0 ? $" Kept (changed during the session): {string.Join(", ", r.Kept)}." : "";
            return r.Ok ? StepResult.Done(r.Message + kept) : StepResult.Abort($"{r.Outcome}: {r.Message}{kept}");
        }, CancellationToken.None);
}

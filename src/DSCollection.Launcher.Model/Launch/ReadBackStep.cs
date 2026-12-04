using System.Diagnostics;
using System.Text.Json;
using DSCollection.Core.Launch;
using DSCollection.Core.Migration;
using DSCollection.Core.Model;

namespace DSCollection.Launcher.Model.Launch;

/// <summary>
/// Something that runs after the game process exits (the counterpart of <see cref="IPreLaunchStep"/>). GameLauncher has
/// no post-exit hook; the launcher UI runs these through <see cref="PostExit.RunAfterExitAsync"/> once the game is gone
/// (docs/research/launcher-save-sync.md, "Call site").
/// </summary>
public interface IPostExitStep
{
    string Name { get; }
    Task<StepResult> RunAsync(LaunchRequest request, CancellationToken cancel);
}

/// <summary>
/// After a session: reads the linked slot of the save the launcher last wrote for this game and folds what was played
/// (stats, souls, items, equipment, history) into the master character (Migrator.ReadBack). character.json is backed up
/// before it is replaced. A refusal (wrong slot, stale slot, unreadable save) leaves character.json untouched; the
/// progress stays in the save, and <see cref="SaveWriteStep"/> reads it back first on the next launch of this game.
/// A Collection read-back reads only the game's Collection save (<see cref="CollectionSaveName"/>; DS3: the me3 savefile,
/// never DS30000.sl2, which is Classic's). Never writes a save.
/// </summary>
public sealed class ReadBackStep : IPostExitStep
{
    readonly CharacterStore _store;
    readonly Lazy<Migrator> _migrator;

    public ReadBackStep(CharacterStore? store = null, Migrator? migrator = null)
    {
        _store = store ?? new CharacterStore();
        _migrator = new Lazy<Migrator>(() => migrator ?? new Migrator());
    }

    public string Name => "Read back";

    /// <summary>How often a save that is still locked (the game flushing it on exit) is tried again.</summary>
    public int Retries { get; init; } = 10;
    public TimeSpan RetryDelay { get; init; } = TimeSpan.FromSeconds(1);
    public Func<DateTime> UtcNow { get; init; } = () => DateTime.UtcNow;

    /// <summary>The only save file name a Collection read-back reads for a game (null: any). Default
    /// <see cref="SaveWriteStep.DefaultCollectionSaveName"/> (DS3: BonfireCollection.sl2), as on <see cref="SaveWriteStep"/>.</summary>
    public Func<Game, string?> CollectionSaveName { get; init; } = SaveWriteStep.DefaultCollectionSaveName;

    /// <summary>Whether Classic's files are in place for a game (see <see cref="SaveWriteStep.ClassicInPlace"/>): the save
    /// at the record's path is then Classic's, and nothing is read back from it (the read-back stays pending and runs
    /// before the next launch, once the Collection's save is back). Null (default): the profile switch state under
    /// &lt;launcher folder&gt;\profiles; a state that cannot be read counts as in place.</summary>
    public Func<Game, bool>? ClassicInPlace { get; init; }

    /// <summary>The last read-back's report (null when none ran or it was refused before reading).</summary>
    public ReadBackReport? LastReport { get; private set; }

    public Task<StepResult> RunAsync(LaunchRequest request, CancellationToken cancel) =>
        Task.Run(() =>
        {
            try { using (_store.Exclusive()) return Run(request); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return StepResult.Abort($"read-back failed, character.json left as it was: {ex.Message}");
            }
        }, cancel);

    StepResult Run(LaunchRequest request)
    {
        var game = request.Game;
        string gs = GameInfo.Of(game).Label;
        LastReport = null;
        LauncherCharacter? master;
        try { master = _store.Load(); }
        catch (Exception ex) when (ex is InvalidDataException or JsonException or IOException or UnauthorizedAccessException)
        { return StepResult.Abort($"{_store.Path} cannot be read ({ex.Message}); nothing read back"); }
        if (master == null) return StepResult.Done("no master character: nothing to read back");
        if (!master.Links.TryGetValue(game, out var link)) return StepResult.Done($"the master character is not in {gs}: nothing to read back");

        var record = SaveSyncRecord.Load(_store.Directory, game);
        string? savePath = record?.SavePath ?? request.SavePath;
        if (savePath == null) return StepResult.Abort($"no {gs} save is known to read back from; it is read back before the next {gs} launch");
        // Whatever the request's Mode says (this read-back never runs after a Classic session; a request marked Classic must
        // not carry a bare step past the rule).
        if (CollectionSave.Problem(game, savePath, CollectionSaveName) is { } wrongSave)
            return StepResult.Abort($"{wrongSave}. Nothing was read back; character.json left as it was");
        // Classic's save in place (a Classic launch started while this post-exit step waited, or a Classic session not
        // switched back): its older copy of the slot would be read into the master.
        if (SaveWriteStep.ClassicProblem(ClassicInPlace, _store.Directory, game) is { } classicIn)
            return StepResult.Abort($"{classicIn}. Nothing was read back; character.json left as it was (the progress stays in the Collection's save and is read back before the next launch)");
        if (record != null && record.Slot != link.Slot)
            return StepResult.Abort($"the sync record names {gs} slot {SaveWriteStep.Menu(game, record.Slot)} but the master is linked to slot {SaveWriteStep.Menu(game, link.Slot)}; nothing read back");

        var res = ReadBackCore(_migrator.Value, master, game, savePath, Retries, RetryDelay);
        LastReport = res.Report;
        if (res.Problem != null) return StepResult.Abort($"{res.Problem}; character.json left as it was (the progress stays in the save)");

        string? backup;
        try { backup = _store.Save(res.Character!); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
        { return StepResult.Abort($"{_store.Path} could not be saved ({ex.Message}); the progress stays in the save and is read back on the next {gs} launch"); }

        if (record != null)
        {
            try { (record with { ReadBackPending = false, LastReadUtc = UtcNow(), LastReadSha256 = res.Sha256, MasterRevision = res.Character!.Revision, SlotSouls = res.SlotSouls }).Save(_store.Directory); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* the next launch reads back again: harmless */ _ = ex; }
        }
        var rb = res.Report!;
        string what = rb.Changed ? string.Join("; ", rb.Notes.Take(6)) + (rb.Notes.Count > 6 ? $"; {rb.Notes.Count - 6} more" : "") : "no changes";
        return StepResult.Done($"read back {gs} slot {SaveWriteStep.Menu(game, link.Slot)}: {what}{(backup != null ? $"; previous character.json kept as {Path.GetFileName(backup)}" : "")}");
    }

    /// <param name="Transient">The problem may go away by itself (the save is locked, or changed while it was read).</param>
    internal sealed record CoreResult(LauncherCharacter? Character, ReadBackReport? Report, string? Problem, string? Sha256, long? SlotSouls = null, bool Transient = false);

    /// <summary>Reads the linked slot of <paramref name="savePath"/> and runs Migrator.ReadBackDetailed. Pure apart from reading the file.</summary>
    internal static CoreResult ReadBackCore(Migrator m, LauncherCharacter master, Game game, string savePath, int retries, TimeSpan delay)
    {
        string gs = GameInfo.Of(game).Label;
        if (!master.Links.TryGetValue(game, out var link)) return new(null, null, $"the master is not linked to {gs}", null);
        if (!File.Exists(savePath)) return new(null, null, $"{savePath} does not exist", null);
        IReadOnlyList<GameCharacter>? chars = null;
        string? sha = null;
        Exception? last = null;
        for (int attempt = 0; attempt <= retries; attempt++)
        {
            try
            {
                byte[] raw = File.ReadAllBytes(savePath);
                chars = MigrationSaves.Read(game, savePath);
                if (SaveWriteStep.Sha(File.ReadAllBytes(savePath)) != SaveWriteStep.Sha(raw)) throw new IOException($"{savePath} changed while it was being read");
                sha = SaveWriteStep.Sha(raw);
                break;
            }
            // Only a file that cannot be opened (locked while the game or a sync client flushes it) is tried again; a short
            // or missing file will not get better by waiting.
            catch (IOException ex) when (ex is not EndOfStreamException and not FileNotFoundException and not DirectoryNotFoundException)
            { last = ex; if (attempt < retries) Thread.Sleep(delay); }
            catch (Exception ex) when (SaveSyncIo.IsReadFailure(ex)) { return new(null, null, $"{savePath} cannot be read as a {gs} save ({ex.Message})", null); }
        }
        if (chars == null) return new(null, null, $"{savePath} cannot be opened ({last?.Message})", null, Transient: true);
        var slot = chars.SingleOrDefault(c => c.Slot == link.Slot);
        if (slot == null) return new(null, null, $"{gs} slot {SaveWriteStep.Menu(game, link.Slot)} of {savePath} holds no character", sha);
        if (!SaveWriteStep.SameCharacter(master.Name, slot.Name))
            return new(null, null, $"{gs} slot {SaveWriteStep.Menu(game, link.Slot)} of {savePath} holds '{slot.Name}', not the master character '{master.Name}'", sha);
        var rb = m.ReadBackDetailed(master, game, slot);
        if (rb.Problems.Count > 0) return new(null, rb, $"read-back of {gs} slot {SaveWriteStep.Menu(game, link.Slot)} refused: {string.Join("; ", rb.Problems)}", sha);
        return new(rb.Character, rb, null, sha, slot.Souls);
    }
}

/// <summary>Runs <see cref="IPostExitStep"/>s once the launched game has exited.</summary>
public static class PostExit
{
    /// <summary>
    /// Waits for the game's process to exit (the one in <paramref name="outcome"/>, or the game's own process found by
    /// name: Steam and the boot DLL start it indirectly, so the outcome often carries none), then runs the steps in order.
    /// Returns one log line per step. A game whose process is never seen within <paramref name="findTimeout"/> (default
    /// 3 minutes) is not read back now; <see cref="SaveWriteStep"/> reads it back before its next launch.
    /// </summary>
    public static async Task<IReadOnlyList<string>> RunAfterExitAsync(LaunchRequest request, LaunchOutcome outcome, IEnumerable<IPostExitStep> steps,
        DateTime launchedUtc, CancellationToken cancel = default, TimeSpan? findTimeout = null)
    {
        var log = new List<string>();
        if (!outcome.Started) { log.Add("the game did not start: nothing to read back"); return log; }
        var game = request.Game;
        Process? p = outcome.Process;
        bool own = false;
        try
        {
            if (p == null || HasExited(p) || !IsGame(p, game))
            {
                // GameProcesses compares Process.StartTime, which is local time, with the time it is given as is (GameBooter
                // passes DateTime.Now): a UTC time never matched west of UTC (observed with TZ=America/New_York).
                var startedAfter = launchedUtc.Kind == DateTimeKind.Local ? launchedUtc : DateTime.SpecifyKind(launchedUtc, DateTimeKind.Utc).ToLocalTime();
                p = await GameProcesses.WaitForNewAsync(game, startedAfter, findTimeout ?? TimeSpan.FromMinutes(3), ct: cancel).ConfigureAwait(false);
                own = true;
            }
            if (p == null)
            {
                log.Add($"{GameInfo.Of(game).Name} was not seen running: read-back skipped (it runs before the next launch of the game)");
                return log;
            }
            await p.WaitForExitAsync(cancel).ConfigureAwait(false);
            // Steam can start the game again with a new pid: when it is not signed in yet, the first process hands the
            // start to Steam and exits at once, and the real game comes up after the sign-in. Running the steps in that
            // gap is what let a Classic session swap the Collection's save back under a game still to come (2026-10-30
            // 14:06, DSR). So a game that lived only briefly is waited for again, for a long time; any other exit for a
            // short settle.
            while (true)
            {
                DateTime exitedLocal = DateTime.Now;
                TimeSpan lived = Lifetime(p);
                TimeSpan wait = RelaunchWait(lived, ExitCodeOf(p), findTimeout);
                var next = await GameProcesses.WaitForNewAsync(game, exitedLocal.AddSeconds(-1), wait, new HashSet<int> { SafeId(p) }, cancel).ConfigureAwait(false);
                if (next == null) break;
                log.Add($"{GameInfo.Of(game).Name} started again (pid {next.Id}) {(lived < HandOffLifetime ? $"after a {lived.TotalSeconds:0} s hand-off" : "after it exited")}: waiting for that one");
                if (own) p.Dispose();
                p = next;
                own = true;
                await p.WaitForExitAsync(cancel).ConfigureAwait(false);
            }
        }
        finally { if (own) p?.Dispose(); }

        foreach (var step in steps)
        {
            StepResult r;
            try { r = await step.RunAsync(request, cancel).ConfigureAwait(false); }
            catch (Exception ex) when (ex is not OperationCanceledException) { r = StepResult.Abort(ex.Message); }
            log.Add($"{step.Name}: {r.Message}");
        }
        return log;
    }

    /// <summary>
    /// How long a new start of the game is looked for after a process of it exited. A short life with a clean exit may be
    /// a hand-off to Steam (the real game comes after Steam's sign-in): long. A process that died (a Windows error status
    /// such as 0xC00000FD, or ended by force, -1) is not handed off; nothing starts it again: the short settle, so its
    /// mods are not kept mounted for minutes (real DSR run 2026-11-03: 10 minutes after a kill). A caller's own
    /// findTimeout bounds both waits (tests pass short ones).
    /// </summary>
    public static TimeSpan RelaunchWait(TimeSpan lived, int? exitCode, TimeSpan? findTimeout)
    {
        bool died = exitCode is int code && (code == -1 || (unchecked((uint)code) & 0xF0000000u) == 0xC0000000u);
        if (lived < HandOffLifetime && !died) return findTimeout ?? RelaunchAfterHandOff;
        return findTimeout is { } f && f < RelaunchSettle ? f : RelaunchSettle;
    }

    static int? ExitCodeOf(Process p)
    {
        try { return p.ExitCode; }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException) { return null; }
    }

    /// <summary>A game process that exits within this of its start is taken for a hand-off to Steam (default 60 s).</summary>
    public static TimeSpan HandOffLifetime { get; set; } = TimeSpan.FromSeconds(60);

    /// <summary>How long a new start is looked for after a hand-off when the caller gives no findTimeout: Steam may sit at its
    /// sign-in window (default 10 minutes).</summary>
    public static TimeSpan RelaunchAfterHandOff { get; set; } = TimeSpan.FromMinutes(10);

    /// <summary>How long a new start is looked for after any other exit (default 10 s).</summary>
    public static TimeSpan RelaunchSettle { get; set; } = TimeSpan.FromSeconds(10);

    static TimeSpan Lifetime(Process p)
    {
        try { return p.ExitTime - p.StartTime; }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException) { return TimeSpan.MaxValue; }
    }

    static int SafeId(Process p)
    {
        try { return p.Id; }
        catch (InvalidOperationException) { return -1; }
    }

    static bool HasExited(Process p)
    {
        try { return p.HasExited; }
        catch (InvalidOperationException) { return true; }
    }

    static bool IsGame(Process p, Game game)
    {
        try { return string.Equals(p.ProcessName, GameProcesses.ProcessName(game), StringComparison.OrdinalIgnoreCase); }
        catch (InvalidOperationException) { return false; }
    }
}

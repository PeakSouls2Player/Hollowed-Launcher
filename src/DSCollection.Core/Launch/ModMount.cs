using System.Diagnostics;
using DSCollection.Core.Common;
using DSCollection.Core.Model;

namespace DSCollection.Core.Launch;

/// <summary>
/// "Mount for the session": the vanilla game folder is the resting state. A Collection launch mounts the game's mod
/// right before the start (<see cref="Mount"/>) and unmounts it after the exit (<see cref="Unmount(Game, string)"/>);
/// start-up and every launching command first call <see cref="Recover"/>. Design, evidence and failure table:
/// docs/research/mod-mount.md.
/// <list type="bullet">
/// <item>The journal is written before anything in the game folder changes, and holds the whole plan, so a crash at any
/// step is undone by <see cref="Recover"/>.</item>
/// <item>Unmount removes only what the journal says it placed, and only while it is unchanged: same file identity for a
/// hard link, same SHA-256 for a copy, same target for a junction. Anything else is kept and reported.</item>
/// <item>A junction is removed as a link, never recursively.</item>
/// <item>A file already at a target is parked in &lt;game folder&gt;\_dsc-mount\parked\ and moved back after; a foreign
/// file the policy does not allow to park (an unknown dinput8.dll) refuses the mount and is never touched.</item>
/// </list>
/// </summary>
public sealed partial class ModMount
{
    /// <summary>The journal-owned folder inside the game folder. It exists only while a mount does.</summary>
    public const string StateFolderName = "_dsc-mount";
    const string TmpSuffix = ".dsc-mount-tmp";

    public static string DefaultDataDirectory =>
        AppDataPaths.Root;

    readonly ModSources _sources;
    readonly string _dataDir;
    readonly ModMountFileSystem _fs;
    readonly Func<Game, bool> _isRunning;

    /// <summary>Attempts per file operation before a locked file defers the unmount.</summary>
    public int Retries { get; init; } = 5;
    public TimeSpan RetryDelay { get; init; } = TimeSpan.FromMilliseconds(400);

    /// <summary>
    /// Optional deeper check of a DSR stock candidate (for example a param decode): returns why the file at the path looks
    /// patched, or null. <see cref="EnsureBaseline"/> refuses when it reports something.
    /// </summary>
    public Func<string, string, string?>? StockCheck { get; init; }

    public ModMount(ModSources sources, string? dataDirectory = null, ModMountFileSystem? fileSystem = null, Func<Game, bool>? isRunning = null)
    {
        _sources = sources;
        _dataDir = dataDirectory ?? sources.DataDirectory;
        _fs = fileSystem ?? ModMountFileSystem.Default;
        _isRunning = isRunning ?? IsGameRunning;
    }

    public ModSources Sources => _sources;

    public static bool IsGameRunning(Game game)
    {
        var ps = Process.GetProcessesByName(GameProcesses.ProcessName(game));
        foreach (var p in ps) p.Dispose();
        return ps.Length > 0;
    }

    public string JournalPath(Game game) => Path.Combine(_dataDir, "mount", game.ToString().ToLowerInvariant() + ".json");
    string LeftoversPath(Game game) => Path.Combine(_dataDir, "mount", game.ToString().ToLowerInvariant() + ".leftovers.json");
    public static string MirrorPath(string gameFolder) => Path.Combine(gameFolder, StateFolderName, "journal.json");
    static string StateFolder(string gameFolder) => Path.Combine(gameFolder, StateFolderName);
    static string ParkedRoot(string gameFolder) => Path.Combine(gameFolder, StateFolderName, "parked");
    static string Abs(string root, string rel) => Path.Combine(root, ModSources.Native(rel));

    // ==== Mount ======================================================================================================

    /// <summary>
    /// Mounts <paramref name="game"/>'s mod into <paramref name="gameFolder"/> (DSR: the install folder; DS2: Game\; DS3:
    /// Game\, checked only). Idempotent: an intact mount of the same folder is left as it is. A leftover journal is undone
    /// first. Refuses, with nothing changed, when a source is missing, the game runs or a foreign file is in the way.
    /// </summary>
    public MountResult Mount(Game game, string gameFolder) =>
        Exclusive(game, gameFolder, () => MountCore(game, gameFolder),
            m => new MountResult(game, MountOutcome.Refused, m + " Nothing was mounted; start the game again in a moment.", [m]));

    MountResult MountCore(Game game, string gameFolder)
    {
        var log = new List<string>();
        gameFolder = Path.GetFullPath(gameFolder);
        MountResult Refuse(string m) { log.Add(m); return new MountResult(game, MountOutcome.Refused, m, log); }

        if (_isRunning(game)) return Refuse($"{GameName(game)} is running. The mod is mounted before the game starts, never under it.");
        if (!Directory.Exists(gameFolder)) return Refuse($"The game folder {gameFolder} does not exist.");

        MountJournal? existing;
        try { existing = LoadJournal(game, gameFolder); }
        catch (InvalidDataException e) { return Refuse(e.Message + " Nothing was changed. Fix or remove it by hand (dsc mount status)."); }
        try
        {
            if (existing is not null)
            {
                // Reused only while intact AND made from today's plan: a new GearPort part, a rebuilt source file or a new
                // loader build is mounted afresh (adversarial review, mod-mount.md 8.6).
                if (existing.Phase == MountPhase.Mounted && SamePath(existing.GameFolder, gameFolder) && Verify(existing).Count == 0
                    && _sources.Problem(game) is null && IsCurrentPlan(existing, _sources.Plan(game)))
                {
                    if (game == Game.Ds2) _sources.PrepareDs2(log);
                    log.Add($"{GameName(game)}: the mod is already mounted ({existing.Entries.Count} entries); nothing changed.");
                    return new MountResult(game, MountOutcome.AlreadyMounted, log[^1], log);
                }
                log.Add($"{GameName(game)}: a previous mount ({existing.Phase}) is undone first.");
                var u = UnmountCore(existing);
                log.AddRange(u.Log);
                if (!u.Ok) return Refuse($"The previous mount could not be undone: {u.Message}");
            }

            // The data-folder journal is one file per game. If it belongs to a live mount of another folder of this game
            // (a scratch copy, a moved Steam library), that mount is undone first instead of losing its journal (mod-mount.md 8.5).
            if (OtherFolderJournal(game, gameFolder) is { } other)
            {
                log.Add($"{GameName(game)}: a mount of another folder ({other.GameFolder}) is undone first.");
                var u = Unmount(other);
                log.AddRange(u.Log);
                if (!u.Ok) return Refuse($"The mount of {other.GameFolder} could not be undone: {u.Message}");
            }
        }
        catch (InvalidDataException e) { return Refuse(e.Message + " Nothing was changed."); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return Refuse($"{GameName(game)}: the earlier mount could not be checked ({e.Message}). Nothing was changed.");
        }

        // Parked originals with no journal (a lost journal): mounting over them would orphan them for good (mod-mount.md 8.4).
        if (HasParkedFiles(gameFolder))
            return Refuse($"{ParkedRoot(gameFolder)} holds parked original files but no mount journal. Put them back in the game folder by hand " +
                "(or verify the game files in Steam), remove the folder, then start again. Nothing was changed.");

        if (game == Game.Ds3)
        {
            var strays = StrayLoaders(game, gameFolder);
            if (strays.Count > 0)
                return Refuse($"DS3's game folder has {string.Join(" and ", strays)}. A Mod Engine 1 file there crashes DS3 1.15.2, also under me3. " +
                    "It was left untouched: move it out of the game folder yourself, then start again.");
            log.Add("DS3 boots through me3, which serves the mod's packages: nothing goes in the game folder.");
            return new MountResult(game, MountOutcome.NothingToMount, log[^1], log);
        }

        if (_sources.Problem(game) is { } problem) return Refuse(problem);
        if (game == Game.Dsr)
        {
            var b = EnsureBaseline(game, gameFolder);
            log.AddRange(b.Log);
            if (!b.Ok) return Refuse(b.Message);
        }

        // Plan and pre-scan: every refusal is found before the journal is written or anything is touched. A file that
        // cannot be read (locked, access denied) refuses here instead of throwing out of the launch step (mod-mount.md 8.2).
        var journal = new MountJournal { Game = game, GameFolder = gameFolder, Phase = MountPhase.Mounting, CreatedUtc = DateTime.UtcNow };
        var refusals = new List<string>();
        var created = new List<string>();
        string parkedRoot = ParkedRoot(gameFolder);
        try
        {
            if (game == Game.Ds2) _sources.PrepareDs2(log);
            var plan = _sources.Plan(game);
            foreach (var e in plan)
            {
                string target = Abs(gameFolder, e.Target);
                var je = new MountJournalEntry { Target = e.Target, Kind = e.Kind, Source = e.Source };
                if (e.Kind == MountKind.HardLink)
                    je.ExpectedId = (_fs.IdOf(e.Source) ?? throw new FileNotFoundException("Mod source file missing.", e.Source)).ToString();
                else if (e.Kind == MountKind.Copy)
                    je.ExpectedSha256 = _fs.Sha256(e.Source);

                if (_fs.Exists(target))
                {
                    if (e.Kind != MountKind.Copy && Classify(je, target) == TargetState.Ours)
                    {
                        je.Adopted = true;
                        je.Note = "already linked to the source before this mount (a mount without its journal)";
                        log.Add($"{e.Target}: already linked to the mod source; adopted, and removed at unmount.");
                    }
                    else if (ParkProblem(e, je, target) is { } why) refusals.Add(why);
                    else if (_fs.Exists(Abs(parkedRoot, e.Target)))
                        refusals.Add($"{e.Target}: a parked copy from an earlier mount is still in {parkedRoot}. Put it back or remove it by hand first.");
                }
                for (string? d = Path.GetDirectoryName(target); d is not null && d.Length > gameFolder.Length && !Directory.Exists(d); d = Path.GetDirectoryName(d))
                    if (!created.Contains(d)) created.Add(d);
                journal.Entries.Add(je);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        {
            return Refuse($"{GameName(game)}: the mod was not mounted: {e.Message} Nothing in the game folder was changed.");
        }
        if (refusals.Count > 0)
        {
            log.AddRange(refusals);
            return new MountResult(game, MountOutcome.Refused, $"{GameName(game)}: the mod was not mounted. " + string.Join(" ", refusals), log);
        }
        journal.CreatedDirs = created.OrderBy(d => d.Length).ToList();

        // Journal first: both copies, before any change in the game folder.
        try { WriteJournal(journal); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            TryDeleteJournal(journal);
            return Refuse($"Could not write the mount journal ({e.Message}). Is the game folder writable? Nothing was mounted.");
        }

        int placed = 0;
        try
        {
            foreach (var d in journal.CreatedDirs) _fs.CreateDirectory(d);
            foreach (var je in journal.Entries)
            {
                if (je.Adopted) continue;
                string target = Abs(gameFolder, je.Target);
                if (je.Parked)
                {
                    string parked = Abs(parkedRoot, je.Target);
                    _fs.CreateDirectory(Path.GetDirectoryName(parked)!);
                    Retry(() => _fs.Move(target, parked));
                }
                Place(journal, je, target, log);
                placed++;
            }
            journal.Phase = MountPhase.Mounted;
            WriteJournal(journal);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            log.Add($"Mount failed after {placed} of {journal.Entries.Count} entries: {e.Message}. Undoing.");
            var u = Unmount(journal);
            log.AddRange(u.Log);
            return new MountResult(game, MountOutcome.Failed,
                $"{GameName(game)}: the mod could not be mounted ({e.Message}). " + (u.Ok ? "The game folder is back as it was." : u.Message), log);
        }
        int parkedCount = journal.Entries.Count(x => x.Parked);
        string mounted = $"{GameName(game)}: mounted {journal.Entries.Count} entries into {gameFolder} ({parkedCount} original(s) parked).";
        log.Add(mounted);
        log.AddRange(journal.Warnings);
        return new MountResult(game, MountOutcome.Mounted, mounted, log);
    }

    /// <summary>Null when the existing thing at <paramref name="target"/> may be parked (and records it in <paramref name="je"/>); else the refusal.</summary>
    string? ParkProblem(MountEntry e, MountJournalEntry je, string target)
    {
        bool isLink = _fs.LinkTargetOf(target) is not null;
        bool isDir = !isLink && _fs.IsDirectory(target);
        if (isLink)
            return $"{e.Target}: there is a link to {_fs.LinkTargetOf(target)} that this launcher did not make. It was left untouched; remove it yourself, then start again.";
        if (e.Kind == MountKind.Junction ? !isDir : isDir)
            return $"{e.Target}: there is a {(isDir ? "folder" : "file")} where the mod places a {(e.Kind == MountKind.Junction ? "folder" : "file")}. It was left untouched.";
        string? sha = isDir ? null : _fs.Sha256(target);
        switch (e.Existing)
        {
            case ExistingPolicy.Refuse:
                return $"{e.Target}: already exists in the game folder. It was left untouched.";
            case ExistingPolicy.ParkIfKnown when sha is null || !(e.KnownSha256 ?? []).Any(k => sha.StartsWith(k, StringComparison.OrdinalIgnoreCase)):
                return $"{e.Target}: a {Path.GetFileName(e.Target)} that is not a known build of this game's mod is in the game folder (SHA-256 {sha?[..16]}…). " +
                    "It may belong to another mod. It was left untouched: move it out of the game folder yourself, then start again.";
        }
        je.Parked = true;
        je.ParkedIsDirectory = isDir;
        je.ParkedSha256 = sha;
        return null;
    }

    void Place(MountJournal journal, MountJournalEntry je, string target, List<string> log)
    {
        switch (je.Kind)
        {
            case MountKind.HardLink:
                if (_fs.TryCreateHardLink(target, je.Source, out var whyNot))
                {
                    if (_fs.IdOf(target)?.ToString() != je.ExpectedId)
                        throw new IOException($"{je.Target}: the new link does not have the source's identity.");
                    return;
                }
                // Another volume: copy instead. This entry and every hard link not placed yet become copies, and their
                // hashes go into the journal in one write before the first copy, so recovery knows each one. Once per mount,
                // not once per entry: DSR's 2178 entries would otherwise rewrite the whole journal (both copies, flushed)
                // 2178 times (audit 2026-10-30).
                string warn = $"Warning: {whyNot}, so {GameName(journal.Game)}'s mod files are copied instead of linked (slower, and uses disk space for the session).";
                if (!journal.Warnings.Contains(warn)) journal.Warnings.Add(warn);
                for (int i = journal.Entries.IndexOf(je); i < journal.Entries.Count; i++)
                {
                    var next = journal.Entries[i];
                    if (next.Adopted || next.Kind != MountKind.HardLink) continue;
                    next.Kind = MountKind.Copy;
                    next.ExpectedId = null;
                    next.ExpectedSha256 = _fs.Sha256(next.Source);
                    next.Note = $"copied: {whyNot}";
                }
                WriteJournal(journal);
                CopyVerified(je, target);
                return;
            case MountKind.Copy:
                CopyVerified(je, target);
                return;
            case MountKind.Junction:
                _fs.CreateJunction(target, je.Source);
                if (!SamePath(_fs.LinkTargetOf(target), je.Source))
                    throw new IOException($"{je.Target}: the new junction does not point at {je.Source}.");
                return;
        }
    }

    void CopyVerified(MountJournalEntry je, string target)
    {
        // Copy beside the target and rename: a crash never leaves a half-copied file under the target's name.
        string tmp = target + TmpSuffix;
        if (_fs.Exists(tmp)) _fs.DeleteFile(tmp);
        _fs.CopyFile(je.Source, tmp);
        if (_fs.Sha256(tmp) != je.ExpectedSha256)
            throw new IOException($"{je.Target}: the copy does not have the source's SHA-256 (the source changed while mounting?).");
        _fs.Move(tmp, target);
    }

    // ==== Unmount ====================================================================================================

    /// <summary>Undoes <paramref name="game"/>'s mount in <paramref name="gameFolder"/>, if there is one.</summary>
    public UnmountResult Unmount(Game game, string gameFolder) => Exclusive(game, gameFolder, () => UnmountCore(game, gameFolder), m => Busy(game, m));

    UnmountResult UnmountCore(Game game, string gameFolder)
    {
        MountJournal? j;
        try { j = LoadJournal(game, Path.GetFullPath(gameFolder)); }
        catch (InvalidDataException e) { return new UnmountResult(game, UnmountOutcome.Unreadable, e.Message, [e.Message], []); }
        if (j is not null) return UnmountCore(j);
        // No journal: a crash between deleting the journal and its empty folders leaves an empty _dsc-mount tree. Tidy it
        // here too, not only in Recover (the Model's per-game recovery comes through this overload; round 5, observed
        // with a kill -9 during dsc mods unmount). Only empty folders go.
        Tidy(() => CleanStateFolder(Path.GetFullPath(gameFolder)), null);
        return new UnmountResult(game, UnmountOutcome.NothingMounted, $"{GameName(game)}: nothing is mounted.", [], []);
    }

    /// <summary>
    /// Undoes a journal in reverse order: removes each placed entry that is unchanged, keeps (and reports) one that changed,
    /// and moves parked originals back. Deferred while the game runs or a file stays locked; the journal then stays.
    /// </summary>
    public UnmountResult Unmount(MountJournal journal) => Exclusive(journal.Game, journal.GameFolder, () => UnmountCore(journal), m => Busy(journal.Game, m));

    UnmountResult UnmountCore(MountJournal journal)
    {
        var game = journal.Game;
        var log = new List<string>();
        var kept = new List<string>();
        if (_isRunning(game))
        {
            string m = $"{GameName(game)} is still running; its mod is unmounted after it exits.";
            return new UnmountResult(game, UnmountOutcome.Deferred, m, [m], []);
        }
        string gameFolder = journal.GameFolder;
        string parkedRoot = ParkedRoot(gameFolder);
        journal.Phase = MountPhase.Unmounting;
        try { WriteJournal(journal); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Removing an entry twice is harmless (it is classified again), so the unmount goes on without the update.
            log.Add($"Could not update the mount journal ({e.Message}); unmounting anyway.");
        }

        var remaining = new List<MountJournalEntry>();
        bool deferred = false;
        for (int i = journal.Entries.Count - 1; i >= 0; i--)
        {
            var je = journal.Entries[i];
            string target = Abs(gameFolder, je.Target);
            try
            {
                string tmp = target + TmpSuffix;
                if (_fs.IsFile(tmp)) Retry(() => _fs.DeleteFile(tmp));
                if (je.Parked && !_fs.Exists(Abs(parkedRoot, je.Target)) && IsTheOriginal(je, target))
                    continue; // the mount stopped before parking it: the original never moved
                // Windows makes a junction in two steps (an empty folder, then its reparse point): a crash between them
                // leaves an empty real folder. Empty, so nothing is lost by removing it (mod-mount.md 8.1).
                if (je.Kind == MountKind.Junction && _fs.LinkTargetOf(target) is null && _fs.IsDirectory(target) && _fs.TryDeleteEmptyDirectory(target))
                    log.Add($"{je.Target}: an empty folder left by an unfinished junction was removed.");
                switch (Classify(je, target))
                {
                    case TargetState.Ours:
                        if (je.Kind == MountKind.Junction) Retry(() => _fs.RemoveLink(target));
                        else Retry(() => _fs.DeleteFile(target));
                        break;
                    case TargetState.Changed:
                        kept.Add(target);
                        log.Add($"{je.Target}: changed since the mount, so it was kept (not removed). Check it.");
                        break;
                }
                if (je.Parked)
                {
                    string parked = Abs(parkedRoot, je.Target);
                    if (!_fs.Exists(parked))
                        log.Add($"{je.Target}: its parked original is missing from {parked}.");
                    else if (_fs.Exists(target))
                    {
                        remaining.Insert(0, je);
                        log.Add($"{je.Target}: the original is parked in {parked}, but something else is now at {target}. Both were kept: decide which one stays, then run recovery again.");
                        continue;
                    }
                    else
                    {
                        Retry(() => _fs.Move(parked, target));
                        if (!je.ParkedIsDirectory && je.ParkedSha256 is { } s && _fs.Sha256(target) != s)
                            log.Add($"{je.Target}: put back, but its SHA-256 is not the one parked.");
                    }
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                deferred = true;
                remaining.Insert(0, je);
                log.Add($"{je.Target}: still locked ({e.Message}); unmounted later.");
            }
        }

        foreach (var d in journal.CreatedDirs.OrderByDescending(d => d.Length))
            Tidy(() => _fs.TryDeleteEmptyDirectory(d), log);

        if (remaining.Count > 0)
        {
            journal.Entries = remaining;
            Tidy(() => WriteJournal(journal), log);
            var outcome = deferred ? UnmountOutcome.Deferred : UnmountOutcome.NeedsAttention;
            string m = deferred
                ? $"{GameName(game)}: {remaining.Count} mod entries could not be removed yet (locked); they are removed at the next recovery."
                : $"{GameName(game)}: {remaining.Count} original(s) could not be put back because something else is in their place. Both copies were kept.";
            log.Add(m);
            return new UnmountResult(game, outcome, m, log, kept);
        }

        try { TryDeleteJournal(journal); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Every entry is back; only the journal is left. Replaying it is harmless, so the next recovery finishes (mod-mount.md 8.8).
            string m = $"{GameName(game)}: the mod is removed, but its journal could not be deleted ({e.Message}); the next recovery finishes.";
            log.Add(m);
            return new UnmountResult(game, UnmountOutcome.Deferred, m, log, kept);
        }
        Tidy(() => CleanStateFolder(gameFolder), log);
        Tidy(() => RecordLeftovers(game, gameFolder, kept), log);
        string done = kept.Count == 0
            ? $"{GameName(game)}: unmounted; the game folder is back at rest."
            : $"{GameName(game)}: unmounted, but {kept.Count} file(s) changed during the session were kept: {string.Join(", ", kept)}.";
        log.Add(done);
        return new UnmountResult(game, UnmountOutcome.Unmounted, done, log, kept);
    }

    // ==== Recover / Status ===========================================================================================

    /// <summary>
    /// Undoes every leftover mount (a crash, a launch that never started, a game that exited unseen). Reads the journals in
    /// the launcher data folder and the mirrors in <paramref name="gameFolders"/>. A game still running is deferred.
    /// </summary>
    public IReadOnlyList<UnmountResult> Recover(IReadOnlyDictionary<Game, string>? gameFolders = null)
    {
        var results = new List<UnmountResult>();
        foreach (Game game in Enum.GetValues<Game>())
        {
            var folders = new List<string>();
            var unreadable = new HashSet<string>();
            void Unreadable(InvalidDataException e)
            {
                if (unreadable.Add(e.Message))
                    results.Add(new UnmountResult(game, UnmountOutcome.Unreadable, e.Message + " It was left untouched.", [e.Message], []));
            }
            string primary = JournalPath(game);
            if (File.Exists(primary))
            {
                try { if (MountJournal.Parse(ModMountFileSystem.ReadAllTextShared(primary), primary) is { Game: var g } p && g == game) folders.Add(Path.GetFullPath(p.GameFolder)); }
                catch (InvalidDataException e) { Unreadable(e); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Unreadable(new InvalidDataException($"{primary} could not be read ({e.Message}).", e)); }
            }
            if (gameFolders?.TryGetValue(game, out var gf) == true) folders.Add(Path.GetFullPath(gf));
            foreach (var folder in folders.Distinct(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal))
            {
                MountJournal? j;
                try { j = LoadJournal(game, folder); }
                catch (InvalidDataException e) { Unreadable(e); continue; }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    Unreadable(new InvalidDataException($"The mount journal of {folder} could not be read ({e.Message}).", e));
                    continue;
                }
                if (j is not null) results.Add(Unmount(j));
                else Tidy(() => CleanStateFolder(folder), null); // a crash between deleting the journal and its empty folder
            }
        }
        return results;
    }

    // ==== One mount operation per game across processes ================================================================

    /// <summary>How long a mount, unmount or recovery waits for another process's operation on the same game (default 60 s).</summary>
    public TimeSpan OtherProcessWait { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>
    /// Runs <paramref name="body"/> holding a named mutex for the game folder, so two launchers (one hidden, waiting for its
    /// game to exit, and one started again), or a launcher and dsc, never mount, unmount or recover the same folder at once.
    /// Re-entrant on the same thread. A mutex left by a crashed process is taken over: the journal says what was done.
    /// </summary>
    T Exclusive<T>(Game game, string gameFolder, Func<T> body, Func<string, T> busy)
    {
        using var mutex = new Mutex(false, LockName(gameFolder));
        bool held;
        try { held = mutex.WaitOne(OtherProcessWait); }
        catch (AbandonedMutexException) { held = true; }
        if (!held) return busy($"{GameName(game)}: another DSCollection launcher or dsc is mounting or unmounting its mod right now.");
        try { return body(); }
        finally { mutex.ReleaseMutex(); }
    }

    /// <summary>The session-wide mutex name for a game folder (case-insensitive on Windows).</summary>
    public static string LockName(string gameFolder)
    {
        string key = Path.GetFullPath(gameFolder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (OperatingSystem.IsWindows()) key = key.ToUpperInvariant();
        return @"Local\DSCollection.ModMount." + Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(key)))[..16];
    }

    static UnmountResult Busy(Game game, string m) =>
        new(game, UnmountOutcome.Deferred, m + " It is finished later.", [m], []);

    /// <summary>Recovers one game (its data-folder journal and the mirror in <paramref name="gameFolder"/>).</summary>
    public IReadOnlyList<UnmountResult> Recover(Game game, string gameFolder) =>
        Recover(new Dictionary<Game, string> { [game] = gameFolder }).Where(r => r.Game == game).ToList();

    /// <summary>What is mounted in <paramref name="gameFolder"/>, and anything of a mod found there outside a mount.</summary>
    public MountStatus Status(Game game, string gameFolder)
    {
        gameFolder = Path.GetFullPath(gameFolder);
        var notes = new List<string>();
        MountPhase? phase = null;
        MountJournal? j = null;
        try { j = LoadJournal(game, gameFolder, dropStale: false); }
        catch (InvalidDataException e) { notes.Add(e.Message); }
        if (j is not null)
        {
            phase = j.Phase;
            notes.Add($"Mount journal: {j.Phase}, {j.Entries.Count} entries, {j.Entries.Count(e => e.Parked)} parked, since {j.CreatedUtc:u}.");
            if (j.Phase == MountPhase.Mounted)
                notes.AddRange(Verify(j));
        }
        else
        {
            if (game is Game.Ds2 or Game.Ds3)
            {
                foreach (var s in StrayLoaders(game, gameFolder)) notes.Add($"{s} is in the game folder outside a mount.");
                if (game == Game.Ds2 && _fs.Exists(Path.Combine(gameFolder, "lordran"))) notes.Add("lordran\\ is in the game folder outside a mount.");
            }
            if (game == Game.Dsr) notes.AddRange(DsrOutsideMount(gameFolder));
            string parked = ParkedRoot(gameFolder);
            if (HasParkedFiles(gameFolder))
                notes.Add($"{parked} still holds parked files without a journal. Put them back by hand.");
            foreach (var p in ReadLeftovers(game, gameFolder)) notes.Add($"{p} was kept after the last unmount because it changed during the session.");
        }
        return new MountStatus(game, gameFolder, phase, _isRunning(game), notes);
    }

    // ==== internals ==================================================================================================

    enum TargetState { Absent, Ours, Changed }

    TargetState Classify(MountJournalEntry je, string target)
    {
        if (!_fs.Exists(target)) return TargetState.Absent;
        string? link = _fs.LinkTargetOf(target);
        switch (je.Kind)
        {
            case MountKind.Junction:
                return link is not null && SamePath(link, je.Source) ? TargetState.Ours : TargetState.Changed;
            case MountKind.HardLink:
            {
                if (link is not null || !_fs.IsFile(target)) return TargetState.Changed;
                string? id = _fs.IdOf(target)?.ToString();
                if (id is null) return TargetState.Changed;
                // The identity recorded at mount (a rebuilt source file has a new one, the old link is still ours),
                // or the source's identity now (the adopted case).
                if (id == je.ExpectedId || id == _fs.IdOf(je.Source)?.ToString()) return TargetState.Ours;
                return TargetState.Changed;
            }
            default:
                if (link is not null || !_fs.IsFile(target)) return TargetState.Changed;
                return je.ExpectedSha256 is not null && _fs.Sha256(target) == je.ExpectedSha256 ? TargetState.Ours : TargetState.Changed;
        }
    }

    /// <summary>The thing at <paramref name="target"/> is the original the journal meant to park (same SHA-256; a real folder for a folder).</summary>
    bool IsTheOriginal(MountJournalEntry je, string target)
    {
        if (_fs.LinkTargetOf(target) is not null) return false;
        if (je.ParkedIsDirectory) return _fs.IsDirectory(target);
        return _fs.IsFile(target) && je.ParkedSha256 is { } sha && _fs.Sha256(target) == sha;
    }

    /// <summary>Problems with a journal that says Mounted: an entry no longer in place, or a parked original gone.</summary>
    List<string> Verify(MountJournal j)
    {
        var issues = new List<string>();
        foreach (var e in j.Entries)
        {
            if (Classify(e, Abs(j.GameFolder, e.Target)) != TargetState.Ours) issues.Add($"{e.Target} is no longer the mounted file.");
            if (e.Parked && !_fs.Exists(Abs(ParkedRoot(j.GameFolder), e.Target))) issues.Add($"{e.Target}: its parked original is missing.");
        }
        return issues;
    }

    List<string> StrayLoaders(Game game, string gameFolder) =>
        ModSources.StrayLoaderFiles.Where(f => _fs.Exists(Path.Combine(gameFolder, f))).ToList();

    /// <summary>
    /// The journal of <paramref name="gameFolder"/>: the newer readable one of the data-folder copy and the mirror. A
    /// data-folder copy whose mirror is gone is stale (the mirror is written right after it and deleted right before it,
    /// so nothing of that mount is left in the game folder: another context unmounted it, or the mount never started);
    /// with <paramref name="dropStale"/> it is deleted.
    /// </summary>
    MountJournal? LoadJournal(Game game, string gameFolder, bool dropStale = true)
    {
        MountJournal? best = null;
        InvalidDataException? error = null;
        string mirror = MirrorPath(gameFolder);
        foreach (var path in new[] { JournalPath(game), mirror })
        {
            if (!File.Exists(path)) continue;
            MountJournal j;
            try { j = MountJournal.Parse(ModMountFileSystem.ReadAllTextShared(path), path); }
            catch (InvalidDataException e) { error ??= e; continue; }
            if (j.Game != game || !SamePath(j.GameFolder, gameFolder)) continue;
            if (path != mirror && !File.Exists(mirror))
            {
                if (dropStale)
                {
                    try { _fs.DeleteFile(path); }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // dropped next time
                }
                continue;
            }
            if (best is null || j.UpdatedUtc > best.UpdatedUtc) best = j;
        }
        // One readable copy is enough (both are always written together); two unreadable ones are refused.
        if (best is null && error is not null) throw error;
        return best;
    }

    void WriteJournal(MountJournal j)
    {
        j.UpdatedUtc = DateTime.UtcNow;
        string json = j.ToJson();
        // Retried like every other file operation: on Windows the rename over a journal fails while a reader (dsc mods
        // status, another process's recovery) has it open, and a failed Mounted write would undo the whole mount.
        Retry(() => _fs.WriteAllTextAtomic(JournalPath(j.Game), json));
        Retry(() => _fs.WriteAllTextAtomic(MirrorPath(j.GameFolder), json));
    }

    void TryDeleteJournal(MountJournal j)
    {
        foreach (var p in new[] { MirrorPath(j.GameFolder), JournalPath(j.Game) })
            if (File.Exists(p))
            {
                // Only the journal of this game folder: another folder's journal for the same game is not ours to drop.
                try
                {
                    var other = MountJournal.Parse(ModMountFileSystem.ReadAllTextShared(p), p);
                    if (!SamePath(other.GameFolder, j.GameFolder)) continue;
                }
                catch (InvalidDataException)
                {
                    // An unreadable mirror sits in this game folder's own _dsc-mount, so it is this mount's; an unreadable
                    // data-folder copy may belong to another folder and is left alone.
                    if (p != MirrorPath(j.GameFolder)) continue;
                }
                _fs.DeleteFile(p);
            }
    }

    /// <summary>Removes the empty folders of _dsc-mount, deepest first. Never deletes a file or a non-empty folder.</summary>
    void CleanStateFolder(string gameFolder)
    {
        string root = StateFolder(gameFolder);
        if (!_fs.IsDirectory(root)) return;
        // The mirror's own temp file: a crash inside its atomic write (after the temp file, before the rename) leaves it,
        // and with no journal nothing else would ever remove it (audit 2026-10-30). Called only when no journal is live;
        // the name is the engine's own.
        string tmp = ModMountFileSystem.AtomicTempOf(MirrorPath(gameFolder));
        if (_fs.IsFile(tmp)) _fs.DeleteFile(tmp);
        // Own walk: Directory.EnumerateDirectories(AllDirectories) descends into symbolic links (observed on Linux), which
        // would clear empty folders inside a parked folder's link target, e.g. a mod pack (mod-mount.md 8.9).
        void Clear(string dir)
        {
            foreach (var d in Directory.EnumerateDirectories(dir).ToList())
                if (_fs.IsDirectory(d)) Clear(d); // IsDirectory is false for a link: never entered
            _fs.TryDeleteEmptyDirectory(dir);
        }
        Clear(root);
    }

    /// <summary>The parked folder holds a file or a link (anything but empty folders); a link is never followed.</summary>
    bool HasParkedFiles(string gameFolder)
    {
        bool Any(string dir)
        {
            foreach (var e in Directory.EnumerateFileSystemEntries(dir))
                if (!_fs.IsDirectory(e) || Any(e)) return true;
            return false;
        }
        string parked = ParkedRoot(gameFolder);
        return _fs.IsDirectory(parked) && Any(parked);
    }

    /// <summary>The data-folder journal when it is a live mount (its mirror exists) of another folder of <paramref name="game"/>.</summary>
    MountJournal? OtherFolderJournal(Game game, string gameFolder)
    {
        string primary = JournalPath(game);
        if (!File.Exists(primary)) return null;
        MountJournal p;
        try { p = MountJournal.Parse(ModMountFileSystem.ReadAllTextShared(primary), primary); }
        catch (InvalidDataException) { return null; } // LoadJournal reports an unreadable one
        if (p.Game != game || SamePath(p.GameFolder, gameFolder)) return null;
        return LoadJournal(game, Path.GetFullPath(p.GameFolder));
    }

    /// <summary>The journal was made from <paramref name="plan"/> with today's source files (same targets, sources and content).</summary>
    bool IsCurrentPlan(MountJournal j, IReadOnlyList<MountEntry> plan)
    {
        if (j.Entries.Count != plan.Count) return false;
        for (int i = 0; i < plan.Count; i++)
        {
            var (je, e) = (j.Entries[i], plan[i]);
            if (!string.Equals(je.Target, e.Target, StringComparison.OrdinalIgnoreCase) || !SamePath(je.Source, e.Source)) return false;
            if (je.Kind == MountKind.HardLink && je.ExpectedId != _fs.IdOf(e.Source)?.ToString()) return false;
            if (je.Kind == MountKind.Copy && je.ExpectedSha256 != _fs.Sha256(e.Source)) return false;
        }
        return true;
    }

    /// <summary>
    /// DSR outside a mount: a stock-replaced file that is patched (a known patched build, or not its *.before-* stock copy:
    /// what <see cref="EnsureBaseline"/> would change), or a file of the install that is a hard link to the mod source.
    /// Classic relies on <see cref="MountStatus.Clean"/>, so these must show (mod-mount.md 8.3).
    /// </summary>
    List<string> DsrOutsideMount(string gameFolder)
    {
        var notes = new List<string>();
        try
        {
            foreach (var (rel, backups) in ModSources.DsrStockBackups)
            {
                string live = Abs(gameFolder, rel);
                if (!_fs.IsFile(live)) continue;
                string sha = _fs.Sha256(live);
                string? stock = backups.Select(ext => live + ext).FirstOrDefault(_fs.IsFile);
                if (KnownPatchedDsr.Any(k => sha.StartsWith(k, StringComparison.Ordinal)))
                    notes.Add($"{rel} is a patched build ({sha[..16]}…), not stock. Run the first-run baseline (mount) or verify the game files in Steam.");
                else if (stock is not null && _fs.Sha256(stock) != sha)
                    notes.Add($"{rel} differs from its stock copy {Path.GetFileName(stock)}: the install is not at rest.");
            }
            var linked = new List<string>(ModSources.DsrReplacesStock);
            string srcParts = Path.Combine(_sources.Roots.DsrSource, ModSources.DsrPartsDir);
            string liveParts = Path.Combine(gameFolder, ModSources.DsrPartsDir);
            if (Directory.Exists(srcParts) && Directory.Exists(liveParts))
            {
                var names = new HashSet<string>(Directory.EnumerateFiles(srcParts, ModSources.DsrPartsPattern).Select(Path.GetFileName)!, StringComparer.OrdinalIgnoreCase);
                linked.AddRange(Directory.EnumerateFiles(liveParts, ModSources.DsrPartsPattern).Select(Path.GetFileName)
                    .Where(n => names.Contains(n!)).Select(n => ModSources.DsrPartsDir + "\\" + n));
            }
            foreach (var rel in linked)
            {
                string live = Abs(gameFolder, rel);
                string src = Abs(_sources.Roots.DsrSource, rel);
                if (_fs.IsFile(live) && _fs.IsFile(src) && _fs.IdOf(live) is { } id && _fs.IdOf(src) == id)
                    notes.Add($"{rel} is a hard link to the mod source outside a mount: the install is modded. Remove it (the source keeps its data).");
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            notes.Add($"The DSR install could not be checked for mod files ({e.Message}).");
        }
        return notes;
    }

    /// <summary>Clean-up after the entries are back: a failure is logged, never thrown (the game folder is already at rest).</summary>
    static void Tidy(Action a, List<string>? log)
    {
        try { a(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { log?.Add($"Clean-up left something behind ({e.Message})."); }
    }

    void RecordLeftovers(Game game, string gameFolder, List<string> kept)
    {
        var old = ReadLeftovers(game, gameFolder);
        var all = old.Concat(kept).Distinct(StringComparer.OrdinalIgnoreCase).Where(_fs.Exists).ToList();
        string path = LeftoversPath(game);
        if (all.Count == 0)
        {
            if (File.Exists(path)) _fs.DeleteFile(path);
            return;
        }
        var rec = new MountLeftovers { Game = game, GameFolder = gameFolder, UpdatedUtc = DateTime.UtcNow, Paths = all };
        _fs.WriteAllTextAtomic(path, System.Text.Json.JsonSerializer.Serialize(rec, MountJournal.Json));
    }

    List<string> ReadLeftovers(Game game, string gameFolder)
    {
        string path = LeftoversPath(game);
        if (!File.Exists(path)) return [];
        try
        {
            var rec = System.Text.Json.JsonSerializer.Deserialize<MountLeftovers>(ModMountFileSystem.ReadAllTextShared(path), MountJournal.Json);
            return rec is not null && SamePath(rec.GameFolder, gameFolder) ? rec.Paths.Where(_fs.Exists).ToList() : [];
        }
        catch (System.Text.Json.JsonException) { return []; }
    }

    void Retry(Action action)
    {
        for (int attempt = 1; ; attempt++)
        {
            try { action(); return; }
            catch (Exception e) when (attempt < Retries && IsTransient(e))
            {
                Thread.Sleep(RetryDelay);
            }
        }
    }

    static bool IsTransient(Exception e) =>
        e is UnauthorizedAccessException || (e is IOException && e is not FileNotFoundException && e is not DirectoryNotFoundException);

    static bool SamePath(string? a, string? b)
    {
        if (a is null || b is null) return false;
        // A junction's target may come back in its NT form (\??\C:\...).
        static string N(string p) => Path.GetFullPath(p.StartsWith(@"\??\", StringComparison.Ordinal) ? p[4..] : p)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return string.Equals(N(a), N(b), OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
    }

    static string GameName(Game g) => g switch { Game.Dsr => "Dark Souls Remastered", Game.Ds2 => "Dark Souls II", _ => "Dark Souls III" };
}

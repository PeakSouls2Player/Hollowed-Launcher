using System.Collections.Concurrent;
using System.Globalization;
using DSCollection.Core.Migration;
using DSCollection.Launcher.Model.OneCharacter;

namespace DSCollection.Launcher.Model.Launch;

/// <summary>
/// The master character on disk: %LocalAppData%\DSCollection\character.json (the Core launcher file,
/// <see cref="LauncherCharacter"/>, docs/migration.md section 3), plus a versioned copy of every version it replaces under
/// backups\character\. The save sync (<see cref="SaveWriteStep"/>, <see cref="ReadBackStep"/>) and the one-character
/// flow's <see cref="OneCharacterService.Create"/> are the only writers. Only one master exists: creating another goes
/// through <see cref="ArchiveForReplace"/> first (docs/research/one-character.md).
/// Layout and failure behaviour: docs/research/launcher-save-sync.md.
/// </summary>
public sealed class CharacterStore
{
    /// <summary>Backups of character.json kept (the oldest beyond this are deleted after each save, except the very oldest).</summary>
    public const int DefaultKeepBackups = 50;

    readonly Func<DateTime> _utcNow;

    /// <param name="directory">The launcher folder; default %LocalAppData%\DSCollection (tests pass a temp folder).</param>
    /// <param name="utcNow">Clock for backup names (tests).</param>
    public CharacterStore(string? directory = null, Func<DateTime>? utcNow = null)
    {
        Directory = System.IO.Path.GetFullPath(directory ?? LauncherSettings.DefaultDirectory);
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
    }

    /// <summary>The launcher folder (character.json, sync records, backups).</summary>
    public string Directory { get; }
    public string Path => System.IO.Path.Combine(Directory, "character.json");
    public string BackupDirectory => System.IO.Path.Combine(Directory, "backups", "character");
    public int KeepBackups { get; init; } = DefaultKeepBackups;

    public bool Exists => File.Exists(Path);

    /// <summary>one-character.json: where the master was created (<see cref="MasterOrigin"/>).</summary>
    public string OriginPath => System.IO.Path.Combine(Directory, "one-character.json");

    /// <summary>Where a replaced master's files go: backups\replaced\&lt;utc stamp&gt;\.</summary>
    public string ReplacedDirectory => System.IO.Path.Combine(Directory, "backups", "replaced");

    static readonly ConcurrentDictionary<string, object> Gates =
        new(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

    /// <summary>
    /// One lock per launcher folder, shared by every CharacterStore on it in this process. <see cref="SaveWriteStep"/> and
    /// <see cref="ReadBackStep"/> hold it from loading the master to saving it, so a read-back still retrying after a game
    /// exited and the next launch cannot each save a master that lacks the other's change (observed before this lock:
    /// SaveSyncVerifyTests.A_read_back_still_retrying_after_exit_and_a_launch_do_not_overwrite_each_other).
    /// </summary>
    public object Gate => Gates.GetOrAdd(Directory, _ => new object());

    /// <summary>How long <see cref="Exclusive"/> waits for another process that holds this launcher folder (default 2 min).</summary>
    public TimeSpan OtherProcessWait { get; init; } = TimeSpan.FromMinutes(2);

    /// <summary>
    /// <see cref="Gate"/> plus a session-wide named mutex for this launcher folder, so a second launcher (one hidden while it
    /// finishes its game's post-exit work, one started again) or dsc never syncs the same character at the same time.
    /// Dispose on the thread that took it (use it around synchronous code only). Throws <see cref="TimeoutException"/> when
    /// another process keeps it longer than <see cref="OtherProcessWait"/>; nothing has been changed then.
    /// </summary>
    public IDisposable Exclusive() => new Held(Gate, LockName(Directory), OtherProcessWait);

    /// <summary>The mutex name for a launcher folder (case-insensitive on Windows).</summary>
    public static string LockName(string directory)
    {
        string key = System.IO.Path.GetFullPath(directory).TrimEnd(System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar);
        if (OperatingSystem.IsWindows()) key = key.ToUpperInvariant();
        return @"Local\DSCollection.Character." + Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(key)))[..16];
    }

    sealed class Held : IDisposable
    {
        readonly object _gate;
        readonly Mutex _mutex;
        bool _disposed;

        public Held(object gate, string name, TimeSpan wait)
        {
            _gate = gate;
            Monitor.Enter(gate);
            try
            {
                _mutex = new Mutex(false, name);
                bool held;
                try { held = _mutex.WaitOne(wait); }
                catch (AbandonedMutexException) { held = true; } // a crashed process: the write journal says what it did
                if (!held)
                {
                    _mutex.Dispose();
                    throw new TimeoutException("another DSCollection launcher or dsc is syncing the character right now; try again when it is done");
                }
            }
            catch { Monitor.Exit(gate); throw; }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _mutex.ReleaseMutex();
            _mutex.Dispose();
            Monitor.Exit(_gate);
        }
    }

    /// <summary>The master character, or null when there is none yet. Throws <see cref="InvalidDataException"/> for a broken
    /// or newer-format file (callers abort; the file is left as it is).</summary>
    public LauncherCharacter? Load()
    {
        if (!File.Exists(Path)) return null;
        return LauncherCharacter.FromJson(File.ReadAllText(Path));
    }

    /// <summary>
    /// Replaces character.json with <paramref name="character"/>. The version it replaces is first copied to
    /// backups\character\character-&lt;utc stamp&gt;-r&lt;revision&gt;.json; the new file is written to a temp file, moved
    /// into place and read back. Returns the backup path (null when there was no previous file).
    /// </summary>
    public string? Save(LauncherCharacter character)
    {
        character.Validate();
        string json = character.ToJson();
        LauncherCharacter.FromJson(json);   // refuse to store something that would not load again
        System.IO.Directory.CreateDirectory(Directory);
        string? backup = null;
        if (File.Exists(Path)) backup = BackupCurrent();
        string tmp = Path + ".tmp";
        SaveSyncIo.WriteAllTextDurable(tmp, json);   // flushed before the rename: a power cut leaves the old or the new file
        File.Move(tmp, Path, overwrite: true);
        try
        {
            if (File.ReadAllText(Path) != json) throw new IOException($"{Path} does not read back as written");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Put the previous version back, so a caller that undoes its save write is left with a consistent pair.
            try
            {
                if (backup != null) File.Copy(backup, Path, overwrite: true);
                else File.Delete(Path);
            }
            catch (Exception undo) when (undo is IOException or UnauthorizedAccessException)
            {
                throw new IOException($"{ex.Message}; the previous version could not be put back either ({undo.Message}): restore it from {BackupDirectory}", ex);
            }
            throw;
        }
        // Pruning old backups is housekeeping: character.json is already replaced, so a backup that cannot be deleted
        // (open in an editor, a scanner) must not make the caller think the save failed and undo its save write.
        try { Prune(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _ = ex; }
        return backup;
    }

    /// <summary>The master's origin, or null (no file: no master, or one made before the one-character flow). Throws
    /// <see cref="InvalidDataException"/> for a broken file.</summary>
    public MasterOrigin? LoadOrigin()
    {
        if (!File.Exists(OriginPath)) return null;
        try { return MasterOrigin.FromJson(File.ReadAllText(OriginPath)); }
        catch (System.Text.Json.JsonException ex) { throw new InvalidDataException($"{OriginPath}: {ex.Message}", ex); }
    }

    public void SaveOrigin(MasterOrigin origin)
    {
        System.IO.Directory.CreateDirectory(Directory);
        string tmp = OriginPath + ".tmp";
        SaveSyncIo.WriteAllTextDurable(tmp, origin.ToJson());
        File.Move(tmp, OriginPath, overwrite: true);
    }

    /// <summary>
    /// Before a new master replaces the current one: copies character.json, one-character.json and every sync-&lt;game&gt;.json
    /// into a new backups\replaced\&lt;stamp&gt;\ folder, checks each copy, and only then removes the origin and sync records
    /// (they describe the old master's slots; the new master starts with no copies). character.json itself stays until
    /// <see cref="Save"/> replaces it (which backs it up once more). The games' saves are not touched: the old character's
    /// slots stay in them as they are. Returns the archive folder (null when there was nothing to archive).
    /// </summary>
    public string? ArchiveForReplace()
    {
        var files = new[] { Path, OriginPath }.Concat(SyncRecordPaths()).Where(File.Exists).ToList();
        if (files.Count == 0) return null;
        var now = _utcNow();
        string dir;
        for (int i = 0; ; i++)
        {
            dir = System.IO.Path.Combine(ReplacedDirectory, Stamp(now.AddTicks(i)));
            if (!System.IO.Directory.Exists(dir) && !File.Exists(dir)) break;
        }
        System.IO.Directory.CreateDirectory(dir);
        foreach (var f in files)
        {
            string to = System.IO.Path.Combine(dir, System.IO.Path.GetFileName(f));
            File.Copy(f, to);
            if (!File.ReadAllBytes(to).AsSpan().SequenceEqual(File.ReadAllBytes(f))) throw new IOException($"archive copy {to} does not read back as written");
        }
        // Remove the old master's origin and sync records. A failure part way puts back what was already removed, so the
        // caller's "nothing was changed" holds.
        var removed = new List<string>();
        try
        {
            foreach (var f in files.Where(f => f != Path)) { File.Delete(f); removed.Add(f); }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            var notBack = new List<string>();
            foreach (var f in removed)
            {
                try { File.Copy(System.IO.Path.Combine(dir, System.IO.Path.GetFileName(f)), f, overwrite: false); }
                catch (Exception undo) when (undo is IOException or UnauthorizedAccessException) { notBack.Add(System.IO.Path.GetFileName(f)); }
            }
            throw new ArchiveIncompleteException(notBack.Count == 0
                ? $"{ex.Message} (the files already removed were put back; the copies stay in {dir})"
                : $"{ex.Message}; {string.Join(", ", notBack)} could NOT be put back: copy them from {dir} into {Directory} by hand", notBack.Count == 0, ex);
        }
        return dir;
    }

    /// <summary>
    /// Undoes <see cref="ArchiveForReplace"/> when the new master could not be saved: copies one-character.json and the
    /// sync records from <paramref name="archiveDir"/> back where they are missing (character.json was never replaced).
    /// Returns the problems (empty when everything is back).
    /// </summary>
    public List<string> RestoreArchived(string archiveDir)
    {
        var problems = new List<string>();
        foreach (var f in new[] { OriginPath }.Concat(SyncRecordPaths()))
        {
            string from = System.IO.Path.Combine(archiveDir, System.IO.Path.GetFileName(f));
            if (!File.Exists(from) || File.Exists(f)) continue;
            try { File.Copy(from, f); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { problems.Add($"{System.IO.Path.GetFileName(f)}: {ex.Message}"); }
        }
        return problems;
    }

    IEnumerable<string> SyncRecordPaths() =>
        ItemCatalog.AllGames.Select(g => SaveSyncRecord.PathFor(Directory, g));

    /// <summary>Copies the current character.json into the backup folder (no-op returning null when it is absent).</summary>
    public string? BackupCurrent()
    {
        if (!File.Exists(Path)) return null;
        System.IO.Directory.CreateDirectory(BackupDirectory);
        string rev = "r?";
        try { rev = "r" + LauncherCharacter.FromJson(File.ReadAllText(Path)).Revision.ToString(CultureInfo.InvariantCulture); }
        catch (Exception ex) when (ex is InvalidDataException or System.Text.Json.JsonException) { rev = "broken"; }
        string target = UniqueStampedPath(BackupDirectory, _utcNow(), stamp => $"character-{stamp}-{rev}.json");
        File.Copy(Path, target);
        return target;
    }

    /// <summary>Backups of character.json, oldest first.</summary>
    public IReadOnlyList<string> Backups() =>
        System.IO.Directory.Exists(BackupDirectory)
            ? System.IO.Directory.GetFiles(BackupDirectory, "character-*.json").Order(StringComparer.Ordinal).ToList()
            : [];

    /// <summary>Puts a backup back as character.json (the current file is backed up first).</summary>
    public void Restore(string backupPath)
    {
        var c = LauncherCharacter.FromJson(File.ReadAllText(backupPath));
        Save(c);
    }

    /// <summary>Deletes the oldest backups beyond <see cref="KeepBackups"/>, except the oldest of all (the first character.json
    /// ever replaced here, so the master as first created stays), which is kept besides them.</summary>
    void Prune()
    {
        var all = Backups();
        for (int i = 1; i < all.Count - KeepBackups; i++) File.Delete(all[i]);
    }

    /// <summary>SHA-256 of the character.json <see cref="Save"/> writes for <paramref name="character"/> (as <see cref="FileSha"/> reads it).</summary>
    public static string ContentSha(LauncherCharacter character) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(character.ToJson()))).ToLowerInvariant();

    /// <summary>SHA-256 of a character.json's text.</summary>
    public static string FileSha(string path) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(File.ReadAllText(path)))).ToLowerInvariant();

    /// <summary>Stamp format used in backup names: sortable, fixed width, 100 ns resolution.</summary>
    public static string Stamp(DateTime utc) => utc.ToString("yyyyMMdd-HHmmss-fffffff", CultureInfo.InvariantCulture);

    /// <summary>A path in <paramref name="dir"/> named by <paramref name="name"/>(stamp) that does not exist yet; on a clash the
    /// stamp moves on by one tick, so names stay the same width and sort by time.</summary>
    internal static string UniqueStampedPath(string dir, DateTime utc, Func<string, string> name)
    {
        for (int i = 0; ; i++)
        {
            string p = System.IO.Path.Combine(dir, name(Stamp(utc.AddTicks(i))));
            if (!File.Exists(p)) return p;
        }
    }
}

/// <summary><see cref="CharacterStore.ArchiveForReplace"/> stopped part way. <see cref="Undone"/>: everything it removed is back.</summary>
public sealed class ArchiveIncompleteException(string message, bool undone, Exception inner) : IOException(message, inner)
{
    public bool Undone { get; } = undone;
}

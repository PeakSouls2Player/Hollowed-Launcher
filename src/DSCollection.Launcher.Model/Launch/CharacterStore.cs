using System.Collections.Concurrent;
using System.Globalization;
using DSCollection.Core.Migration;

namespace DSCollection.Launcher.Model.Launch;

/// <summary>
/// The master character on disk: %LocalAppData%\DSCollection\character.json (the Core launcher file,
/// <see cref="LauncherCharacter"/>, docs/migration.md section 3), plus a versioned copy of every version it replaces under
/// backups\character\. The save sync (<see cref="SaveWriteStep"/>, <see cref="ReadBackStep"/>) is the only writer.
/// Layout and failure behaviour: docs/research/launcher-save-sync.md.
/// </summary>
public sealed class CharacterStore
{
    /// <summary>Backups of character.json kept (the oldest beyond this are deleted after each save).</summary>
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

    static readonly ConcurrentDictionary<string, object> Gates =
        new(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

    /// <summary>
    /// One lock per launcher folder, shared by every CharacterStore on it in this process. <see cref="SaveWriteStep"/> and
    /// <see cref="ReadBackStep"/> hold it from loading the master to saving it, so a read-back still retrying after a game
    /// exited and the next launch cannot each save a master that lacks the other's change (observed before this lock:
    /// SaveSyncVerifyTests.A_read_back_still_retrying_after_exit_and_a_launch_do_not_overwrite_each_other).
    /// </summary>
    public object Gate => Gates.GetOrAdd(Directory, _ => new object());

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
        File.WriteAllText(tmp, json);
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

    void Prune()
    {
        var all = Backups();
        for (int i = 0; i < all.Count - KeepBackups; i++) File.Delete(all[i]);
    }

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

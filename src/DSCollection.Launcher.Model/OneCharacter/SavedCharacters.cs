using System.Globalization;
using System.Text;
using DSCollection.Core.Migration;
using DSCollection.Core.Model;
using DSCollection.Launcher.Model.Launch;

namespace DSCollection.Launcher.Model.OneCharacter;

/// <summary>One shared character the launcher keeps: the one in play, or one set aside in characters\&lt;id&gt;\.</summary>
/// <param name="Id">The folder name under characters\ (the active character's is the one it gets when set aside).</param>
/// <param name="Ds3SavePath">The DS3 save <paramref name="Ds3Slot"/> is in (its DS3 sync record's, else its origin's), when known.</param>
public sealed record SavedCharacter(string Id, string Name, string? ClassName, bool Active, int Items, int? Ds3Slot, DateTime? SetAsideUtc, string? Ds3SavePath = null);

/// <summary>Outcome of <see cref="SavedCharacters.SwitchTo"/>.</summary>
public sealed record SwitchOutcome(bool Ok, string Message, MasterOrigin? Origin);

/// <summary>
/// Several shared characters in one launcher (Michael, 2026-11-08: "a master crossplay character I can use in the launcher
/// regularly", next to his own). The launcher still plays exactly one character at a time, the one in character.json
/// (<see cref="CharacterStore"/>); the others wait in &lt;launcher folder&gt;\characters\&lt;id&gt;\ with every file that
/// belongs to them: character.json, one-character.json (its DS3 origin), the sync records that link it to its own DSR,
/// DS2 and DS3 slots, its loadouts, journey and session recap. Switching sets the active one's files aside and puts the
/// other's in place, so each character keeps its own slots in the games' saves (they share the save files, one slot each)
/// and nothing is provisioned or imported again. The saves themselves are never touched here.
///
/// A switch is refused while the active character has a game session not read back yet, or a save write that was not
/// finished (sync-&lt;game&gt;.writing.json): that progress belongs to the active character and would otherwise be read
/// into the wrong one. Every copy is read back before an original is removed, and a switch that fails part way puts the
/// files back as they were.
/// </summary>
public sealed class SavedCharacters
{
    readonly CharacterStore _store;
    readonly Func<DateTime> _utcNow;

    public SavedCharacters(CharacterStore store, Func<DateTime>? utcNow = null)
    {
        _store = store;
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
    }

    /// <summary>&lt;launcher folder&gt;\characters\.</summary>
    public string Directory => Path.Combine(_store.Directory, "characters");

    /// <summary>Where a character's folder goes once it is back in play: backups\characters\&lt;stamp&gt;-&lt;id&gt;\ (kept, never deleted).</summary>
    public string RestoredDirectory => Path.Combine(_store.Directory, "backups", "characters");

    const string SetAsideFile = "set-aside.txt";

    /// <summary>The files that belong to one character, by name in the launcher folder. character.json first.</summary>
    public static IReadOnlyList<string> FileNames { get; } =
    [
        "character.json", "one-character.json",
        .. ItemCatalog.AllGames.Select(g => Path.GetFileName(SaveSyncRecord.PathFor("", g))),
        "loadouts.json", "journey.json", "recap.json",
        .. ItemCatalog.AllGames.Select(g => $"pending-loadout-{GameInfo.Of(g).Short.ToLowerInvariant()}.json"),
    ];

    /// <summary>The active character first (when there is one), then the ones set aside, by name.</summary>
    /// <summary>The character in play alone (<see cref="List"/>'s first entry), without reading the ones set aside.</summary>
    public SavedCharacter? Active() => Describe(_store.Directory, ActiveId(), active: true);

    public IReadOnlyList<SavedCharacter> List()
    {
        var list = new List<SavedCharacter>();
        if (Describe(_store.Directory, ActiveId(), active: true) is { } a) list.Add(a);
        if (System.IO.Directory.Exists(Directory))
            list.AddRange(System.IO.Directory.GetDirectories(Directory)
                .Where(d => !Path.GetFileName(d).StartsWith('.'))
                .Select(d => Describe(d, Path.GetFileName(d), active: false))
                .OfType<SavedCharacter>()
                .OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase).ThenBy(c => c.Id, StringComparer.Ordinal));
        return list;
    }

    /// <summary>
    /// The set-aside character whose DS3 slot is <paramref name="ds3Slot"/> in the save at <paramref name="savePath"/>, or null
    /// (the active character's, or no shared character's). A character whose DS3 save is not known matches by slot alone.
    /// The Equipment page's character picker uses it: picking a set-aside character's slot means playing that character.
    /// </summary>
    public SavedCharacter? SetAsideAt(int ds3Slot, string? savePath) => SetAsideAt(List(), ds3Slot, savePath);

    /// <summary><see cref="SetAsideAt(int, string?)"/> over a list already read.</summary>
    public static SavedCharacter? SetAsideAt(IEnumerable<SavedCharacter> list, int ds3Slot, string? savePath)
    {
        var all = list.ToList();
        // The active character in that very slot of that save: picking it changes nothing.
        if (all.Any(c => c.Active && c.Ds3Slot == ds3Slot && SamePath(c.Ds3SavePath, savePath))) return null;
        var hits = all.Where(c => !c.Active && c.Ds3Slot == ds3Slot && SamePath(c.Ds3SavePath, savePath)).ToList();
        // A known save path that matches beats a character whose save is unknown.
        return hits.FirstOrDefault(c => c.Ds3SavePath != null) ?? hits.FirstOrDefault();
    }

    /// <summary>Two save paths name the same file, or either is unknown.</summary>
    static bool SamePath(string? a, string? b)
    {
        if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b)) return true;
        try { return string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return string.Equals(a, b, StringComparison.OrdinalIgnoreCase); }
    }

    /// <summary>Why switching cannot happen now, or null. The active character's unfinished work must reach it first.</summary>
    public string? Blocker()
    {
        foreach (var g in ItemCatalog.AllGames)
        {
            string gs = GameInfo.Of(g).Label;
            if (File.Exists(Path.Combine(_store.Directory, Path.GetFileNameWithoutExtension(SaveSyncRecord.PathFor("", g)) + ".writing.json")))
                return $"A {gs} save write was not finished. Start the launcher's {gs} once (it finishes the write), then switch.";
            SaveSyncRecord? rec;
            try { rec = SaveSyncRecord.Load(_store.Directory, g, null); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { rec = null; }
            if (rec is { ReadBackPending: true })
                return $"Your last {gs} session is not read back into your character yet. Close {gs} and let the launcher finish, then switch.";
        }
        return null;
    }

    /// <summary>
    /// Sets the active character aside (when there is one) and puts <paramref name="id"/> in play. Returns the new active
    /// character's origin, so the caller can point the DS3 save and slot settings at it.
    /// </summary>
    public SwitchOutcome SwitchTo(string id)
    {
        string from = Path.Combine(Directory, id);
        if (id.Length == 0 || id.Contains(Path.DirectorySeparatorChar) || id.Contains(Path.AltDirectorySeparatorChar) || id.StartsWith('.')
            || !File.Exists(Path.Combine(from, "character.json")))
            return new(false, $"There is no saved character '{id}'.", null);
        using var held = _store.Exclusive();
        if (Blocker() is { } why) return new(false, why, null);
        LauncherCharacter target;
        try { target = LauncherCharacter.FromJson(File.ReadAllText(Path.Combine(from, "character.json"))); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException)
        { return new(false, $"{id}'s character file can't be read: {ex.Message}", null); }

        // 1. the active character's files go aside
        string? asideDir = null;
        var activeFiles = Present(_store.Directory);
        if (activeFiles.Count > 0)
        {
            try { asideDir = CopyAll(_store.Directory, activeFiles, UniqueDir(Directory, ActiveId() ?? "character"), stamp: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { return new(false, $"Your character could not be set aside, so nothing changed: {ex.Message}", null); }
            var removed = new List<string>();
            try
            {
                foreach (var f in activeFiles) { File.Delete(Path.Combine(_store.Directory, f)); removed.Add(f); }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                var back = PutBack(asideDir, removed);
                TryDelete(asideDir);
                return new(false, back.Count == 0 ? $"Switching stopped and nothing changed: {ex.Message}"
                    : $"Switching stopped: {ex.Message}. Copy {string.Join(", ", back)} from {asideDir} into {_store.Directory} by hand.", null);
            }
        }

        // 2. the chosen one's files come in
        var incoming = Present(from);
        var placed = new List<string>();
        try
        {
            foreach (var f in incoming)
            {
                string to = Path.Combine(_store.Directory, f);
                File.Copy(Path.Combine(from, f), to);
                placed.Add(f);
                if (!File.ReadAllBytes(to).AsSpan().SequenceEqual(File.ReadAllBytes(Path.Combine(from, f)))) throw new IOException($"{to} does not read back as copied");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            foreach (var f in placed) TryDeleteFile(Path.Combine(_store.Directory, f));
            var back = asideDir == null ? [] : PutBack(asideDir, activeFiles);
            if (back.Count == 0 && asideDir != null) TryDelete(asideDir);
            return new(false, back.Count == 0 ? $"{target.Name} could not be put in play, so your character stays: {ex.Message}"
                : $"{target.Name} could not be put in play ({ex.Message}), and {string.Join(", ", back)} could not be put back: copy them from {asideDir} into {_store.Directory} by hand.", null);
        }

        // 3. the chosen one's folder is kept as a backup of how it was set aside, never deleted
        try
        {
            System.IO.Directory.CreateDirectory(RestoredDirectory);
            System.IO.Directory.Move(from, Path.Combine(RestoredDirectory, $"{CharacterStore.Stamp(_utcNow())}-{id}"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // In play already; a folder left behind would list it twice, so it is renamed out of the list instead.
            try { System.IO.Directory.Move(from, Path.Combine(Directory, $".restored-{CharacterStore.Stamp(_utcNow())}-{id}")); }
            catch (Exception ex2) when (ex2 is IOException or UnauthorizedAccessException) { return new(true, $"{target.Name} is your character now, but {from} could not be tidied away ({ex.Message}); delete it by hand.", _store.LoadOrigin()); }
        }
        MasterOrigin? origin = null;
        try { origin = _store.LoadOrigin(); } catch (InvalidDataException) { }
        return new(true, $"{target.Name} is your character now.", origin);
    }

    /// <summary>
    /// Copies the active character's files into characters\&lt;id&gt;\ and leaves them in play, for a caller that is about to
    /// replace it (<see cref="CrossGameConverter.MakeShared"/>): once the new character is in place, the old one is listed
    /// here and can be switched back to with its slots intact. Returns the folder, or null when there is no active character.
    /// The caller removes the copy with <see cref="Forget"/> if the replace does not happen, or the character would be listed twice.
    /// </summary>
    public string? KeepCopyOfActive()
    {
        var files = Present(_store.Directory);
        if (!files.Contains("character.json")) return null;
        return CopyAll(_store.Directory, files, UniqueDir(Directory, ActiveId() ?? "character"), stamp: true);
    }

    /// <summary>Removes a folder <see cref="KeepCopyOfActive"/> made (only one directly under characters\).</summary>
    public void Forget(string dir)
    {
        if (string.Equals(Path.GetDirectoryName(Path.GetFullPath(dir)), Path.GetFullPath(Directory), StringComparison.OrdinalIgnoreCase)) TryDelete(dir);
    }

    /// <summary>The id the active character gets when it is set aside: its name as a folder name.</summary>
    public string? ActiveId()
    {
        try { return _store.Load() is { } c ? Slug(c.Name) : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException) { return "character"; }
    }

    public static string Slug(string name)
    {
        var sb = new StringBuilder();
        foreach (char ch in name.Normalize(NormalizationForm.FormD))
        {
            if (char.IsLetterOrDigit(ch) && ch < 128) sb.Append(char.ToLowerInvariant(ch));
            else if (ch is ' ' or '-' or '_' && sb.Length > 0 && sb[^1] != '-') sb.Append('-');
        }
        string s = sb.ToString().Trim('-');
        return s.Length == 0 ? "character" : s;
    }

    SavedCharacter? Describe(string dir, string? id, bool active)
    {
        string path = Path.Combine(dir, "character.json");
        if (!File.Exists(path)) return null;
        LauncherCharacter c;
        try { c = LauncherCharacter.FromJson(File.ReadAllText(path)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException)
        { return new(id ?? "character", $"{id} (unreadable)", null, active, 0, null, null); }
        MasterOrigin? o = null;
        string op = Path.Combine(dir, "one-character.json");
        try { if (File.Exists(op)) o = MasterOrigin.FromJson(File.ReadAllText(op)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { _ = ex; }
        DateTime? aside = null;
        string sp = Path.Combine(dir, SetAsideFile);
        if (!active && File.Exists(sp) && DateTime.TryParse(File.ReadAllText(sp).Trim(), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var t)) aside = t;
        int? ds3 = c.Links.TryGetValue(Game.Ds3, out var l) ? l.Slot : o?.Slot;
        string? ds3Save = null;
        if (l != null)
        {
            try { ds3Save = SaveSyncRecord.Load(dir, Game.Ds3, null) is { SavePath.Length: > 0 } rec && rec.Slot == l.Slot ? rec.SavePath : null; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException) { _ = ex; }
        }
        if (ds3Save == null && o is { SavePath.Length: > 0 } && o.Slot == ds3) ds3Save = o.SavePath;
        return new(id ?? Slug(c.Name), c.Name, o?.ClassName, active, c.Inventory.Count, ds3, aside, ds3Save);
    }

    static List<string> Present(string dir) => FileNames.Where(f => File.Exists(Path.Combine(dir, f))).ToList();

    string CopyAll(string fromDir, IReadOnlyList<string> files, string toDir, bool stamp)
    {
        string tmp = toDir + ".partial";
        if (System.IO.Directory.Exists(tmp)) System.IO.Directory.Move(tmp, tmp + "-" + CharacterStore.Stamp(_utcNow()));
        System.IO.Directory.CreateDirectory(tmp);
        foreach (var f in files)
        {
            string a = Path.Combine(fromDir, f), b = Path.Combine(tmp, f);
            File.Copy(a, b);
            if (!File.ReadAllBytes(b).AsSpan().SequenceEqual(File.ReadAllBytes(a))) throw new IOException($"{b} does not read back as copied");
        }
        if (stamp) File.WriteAllText(Path.Combine(tmp, SetAsideFile), _utcNow().ToString("O", CultureInfo.InvariantCulture));
        System.IO.Directory.Move(tmp, toDir);
        return toDir;
    }

    List<string> PutBack(string asideDir, IEnumerable<string> files)
    {
        var notBack = new List<string>();
        foreach (var f in files)
        {
            string to = Path.Combine(_store.Directory, f);
            if (File.Exists(to)) continue;
            try { File.Copy(Path.Combine(asideDir, f), to); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { notBack.Add(f); }
        }
        return notBack;
    }

    static string UniqueDir(string parent, string id)
    {
        System.IO.Directory.CreateDirectory(parent);
        string d = Path.Combine(parent, id);
        for (int i = 2; System.IO.Directory.Exists(d) || File.Exists(d); i++) d = Path.Combine(parent, $"{id}-{i}");
        return d;
    }

    static void TryDelete(string dir)
    {
        try { System.IO.Directory.Delete(dir, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _ = ex; }
    }

    static void TryDeleteFile(string path)
    {
        try { File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _ = ex; }
    }
}

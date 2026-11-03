using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using DSCollection.Core.Migration;
using DSCollection.Core.Model;

namespace DSCollection.Launcher.Model.Launch;

/// <summary>
/// One save backup (backups\&lt;game&gt;\&lt;stamp&gt;_&lt;file&gt;) offered as a restore point. Since the restore screen, every
/// backup also keeps the launcher's state at that moment next to it (&lt;backup&gt;.state\: character.json and the
/// sync-&lt;game&gt;.json records, see <see cref="SaveBackups.Create"/>), so restoring it rewinds the shared character and
/// the other games' saves too. Older backups have no state and only put the save file back.
/// </summary>
public sealed record RestorePoint
{
    public required Game Game { get; init; }
    public required DateTime Utc { get; init; }
    /// <summary>The backup file.</summary>
    public required string BackupPath { get; init; }
    /// <summary>The save's own file name (e.g. DS30000.sl2, BonfireCollection.sl2).</summary>
    public required string SaveFileName { get; init; }
    public long Bytes { get; init; }
    /// <summary>The launcher state was kept with the backup: a restore rewinds the character, not just this file.</summary>
    public bool HasState { get; init; }
    /// <summary>Why the backup was made ("Before launching Dark Souls III", "Before restoring ..."), when known.</summary>
    public string? Reason { get; init; }
    /// <summary>A backup of the game's Classic save (backups\classic\&lt;game&gt;\, <see cref="TravelBackupStep"/>): a restore
    /// puts back only that file, and never touches the Collection character.</summary>
    public bool Classic { get; init; }
    /// <summary>The player chose "Keep forever": the rolling history never prunes it (<see cref="SaveBackups.SetPinned"/>).</summary>
    public bool Pinned { get; init; }

    public string StateDirectory => SaveBackups.StateDirectoryOf(BackupPath);
}

/// <summary>What a restore point's save holds, for the list (read on demand: reading a save takes a moment).</summary>
public sealed record RestorePointSummary(string? Name, int? SoulLevel, long? Souls, int? PlayTimeSeconds, int? Deaths, int? Slot, int Characters, string? Problem)
{
    public static RestorePointSummary Unreadable(string why) => new(null, null, null, null, null, null, 0, why);
}

/// <summary>The outcome of <see cref="RestorePoints.Restore"/>.</summary>
public sealed class RestoreResult
{
    public bool Ok { get; set; }
    /// <summary>One line for the screen.</summary>
    public string Message { get; set; } = "";
    /// <summary>Every file put back (saves, character.json, sync records).</summary>
    public List<string> Restored { get; } = [];
    /// <summary>Things that could not be rewound with the rest (the screen shows them).</summary>
    public List<string> Warnings { get; } = [];
    /// <summary>The backups of the state just before the restore (themselves restore points: the undo).</summary>
    public List<string> SafetyBackups { get; } = [];
}

/// <summary>
/// Browses the save backups and restores one. A restore is all or nothing and always undoable:
///  1. refused while a game runs, and under the character store's gate (no launch or read-back in between);
///  2. everything to be put back is read and checked first (the save parses, the kept character.json loads);
///  3. the current state is backed up as a new restore point ("Before restoring ...") for every save it changes;
///  4. the saves are replaced (temp file + move, read back by SHA-256), then character.json and the sync records;
///     any failure puts back what was already replaced from memory.
/// With state, each other game the character was synced with is rewound to how it was at that moment: its first backup
/// made after it (the file as it was until the launcher next wrote it), or its current file when it was not written since,
/// but only when that file is what the launcher last left there (the sync record's SHA-256). A save played outside the
/// launcher since is left as it is and reported.
/// </summary>
public sealed class RestorePoints
{
    readonly CharacterStore _store;

    public RestorePoints(CharacterStore? store = null) => _store = store ?? new CharacterStore();

    public CharacterStore Store => _store;

    /// <summary>Whether a game is running now (its save must not be replaced under it). Tests replace it.</summary>
    public Func<Game, bool> IsGameRunning { get; init; } = SaveWriteStep.IsRunning;

    public Func<DateTime> UtcNow { get; init; } = () => DateTime.UtcNow;

    public int KeepSaveBackups { get; init; } = SaveWriteStep.DefaultKeepSaveBackups;

    /// <summary>
    /// Whether a game's Classic files are in place, or a switch between Classic and the Collection did not finish
    /// (<see cref="Classic.ProfileSwitch.NeedsSwitchBack"/>): its live save is then not the Collection's and is not touched.
    /// </summary>
    public Func<Game, bool> ClassicInPlace { get; init; } = _ => false;

    /// <summary>Where a game's save is when no sync record names it (the launcher's Settings), or null.</summary>
    public Func<Game, string?>? FallbackSavePath { get; init; }

    /// <summary>Where a game's Classic save is (<see cref="TravelBackupStep.ClassicSaveOf"/>), or null: Classic restore
    /// points are listed only when it is set.</summary>
    public Func<Game, string?>? ClassicSavePath { get; init; }

    /// <summary>All restore points, newest first.</summary>
    public IReadOnlyList<RestorePoint> List()
    {
        var all = new List<RestorePoint>();
        foreach (var g in ItemCatalog.AllGames) all.AddRange(List(g));
        return all.OrderByDescending(p => p.Utc).ToList();
    }

    /// <summary>One game's restore points, newest first.</summary>
    public IReadOnlyList<RestorePoint> List(Game game)
    {
        var list = new List<RestorePoint>();
        foreach (var f in SaveBackups.List(SaveBackups.DirectoryFor(_store.Directory, game)))
        {
            var p = Point(game, f);
            if (p != null) list.Add(p);
        }
        if (ClassicSavePath != null)
            foreach (var f in SaveBackups.List(TravelBackupStep.ClassicDirectoryFor(_store.Directory, game)))
                if (Point(game, f) is { } p) list.Add(p with { Classic = true });
        list.Sort((a, b) => a.Utc.CompareTo(b.Utc));
        list.Reverse();
        return list;
    }

    static RestorePoint? Point(Game game, string path)
    {
        string n = Path.GetFileName(path);
        if (!DateTime.TryParseExact(n[..23], "yyyyMMdd-HHmmss-fffffff", CultureInfo.InvariantCulture,
                DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var utc)) return null;
        string state = SaveBackups.StateDirectoryOf(path);
        bool hasState = Directory.Exists(state);
        string? reason = null;
        if (hasState && File.Exists(Path.Combine(state, SaveBackups.ReasonFile)))
            try { reason = File.ReadAllText(Path.Combine(state, SaveBackups.ReasonFile)).Trim(); } catch (IOException) { }
        long bytes = 0;
        try { bytes = new FileInfo(path).Length; } catch (IOException) { }
        return new RestorePoint { Game = game, Utc = utc, BackupPath = path, SaveFileName = n[24..], Bytes = bytes, HasState = hasState, Reason = reason,
            Pinned = SaveBackups.IsPinned(path) };
    }

    /// <summary>Keeps a restore point for good, or lets the rolling history prune it again. Returns the point as it is now.</summary>
    public RestorePoint SetPinned(RestorePoint point, bool pinned)
    {
        SaveBackups.SetPinned(point.BackupPath, pinned);
        return point with { Pinned = pinned };
    }

    /// <summary>Disk space the restore points take (backups, their kept state and the Classic backups).</summary>
    public long StorageBytes()
    {
        string dir = Path.Combine(_store.Directory, "backups");
        if (!Directory.Exists(dir)) return 0;
        long total = 0;
        foreach (var f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
            try { total += new FileInfo(f).Length; } catch (IOException) { }
        return total;
    }

    /// <summary>Reads the character the point is about: the slot the kept character was linked to, else the sync record's
    /// slot, else the first character in the save.</summary>
    public RestorePointSummary Summarize(RestorePoint point)
    {
        IReadOnlyList<GameCharacter> chars;
        try { chars = MigrationSaves.Read(point.Game, point.BackupPath); }
        catch (Exception ex) when (SaveSyncIo.IsReadFailure(ex)) { return RestorePointSummary.Unreadable(ex.Message); }
        int? slot = null;
        if (point.HasState)
        {
            try
            {
                string cj = Path.Combine(point.StateDirectory, "character.json");
                if (File.Exists(cj)) slot = LauncherCharacter.FromJson(File.ReadAllText(cj)).Links.GetValueOrDefault(point.Game)?.Slot;
            }
            catch (Exception ex) when (ex is JsonException or InvalidDataException or IOException) { }
            slot ??= SaveSyncRecord.Load(point.StateDirectory, point.Game)?.Slot;
        }
        slot ??= SaveSyncRecord.Load(_store.Directory, point.Game)?.Slot;
        var c = chars.FirstOrDefault(x => x.Slot == slot) ?? chars.FirstOrDefault();
        if (c == null) return new RestorePointSummary(null, null, null, null, null, null, 0, "no characters in this save");
        return new RestorePointSummary(c.Name, c.SoulLevel, c.Souls, c.PlayTimeSeconds, c.Deaths, c.Slot, chars.Count, null);
    }

    /// <summary>What <see cref="Restore"/> would do, without changing anything (for the confirmation).</summary>
    public RestorePlan Plan(RestorePoint point)
    {
        var plan = new RestorePlan { Point = point };
        string gs = GameInfo.Of(point.Game).Short;

        byte[] bytes;
        try { bytes = File.ReadAllBytes(point.BackupPath); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { plan.Problems.Add($"the backup cannot be read ({ex.Message})"); return plan; }
        try { MigrationSaves.Read(point.Game, point.BackupPath); }
        catch (Exception ex) when (SaveSyncIo.IsReadFailure(ex)) { plan.Problems.Add($"the backup is not a readable {gs} save ({ex.Message})"); return plan; }

        if (point.Classic)
        {
            string? classic = ClassicSavePath?.Invoke(point.Game);
            if (classic == null || !string.Equals(Path.GetFileName(classic), point.SaveFileName, StringComparison.OrdinalIgnoreCase))
            { plan.Problems.Add($"the {gs} Classic save is not where the launcher keeps it now, so this backup cannot be put back: open the backups folder to copy it by hand"); return plan; }
            plan.Saves.Add(new SaveRestore(point.Game, classic, bytes, point.BackupPath, Classic: true));
            plan.Warnings.Add($"Classic save: only {gs}'s own Classic characters go back to that moment. Your Collection character is not touched.");
            return plan;
        }

        SaveSyncRecord? keptRecord = point.HasState ? SaveSyncRecord.Load(point.StateDirectory, point.Game) : null;
        string? target = SaveTarget(point.Game, point.SaveFileName, keptRecord);
        if (target == null) { plan.Problems.Add($"where the {gs} save {point.SaveFileName} goes is not known: pick the save in Settings first"); return plan; }
        plan.Saves.Add(new SaveRestore(point.Game, target, bytes, point.BackupPath));

        if (!point.HasState)
        {
            plan.Warnings.Add("This backup is from before restore points kept the character with it: only the save file is put back. "
                + $"The next {gs} launch reads it into your character, so gear it lacks leaves the character.");
            return plan;
        }

        // ---- the character and the sync records as they were
        string keptCharacter = Path.Combine(point.StateDirectory, "character.json");
        if (File.Exists(keptCharacter))
        {
            try
            {
                string json = File.ReadAllText(keptCharacter);
                var master = LauncherCharacter.FromJson(json);
                plan.Character = json;
                plan.CharacterName = master.Name;
            }
            catch (Exception ex) when (ex is JsonException or InvalidDataException or IOException)
            { plan.Problems.Add($"the character kept with this backup cannot be read ({ex.Message})"); return plan; }
        }
        else plan.RemovesCharacter = true;
        foreach (var g in ItemCatalog.AllGames) plan.Records[g] = SaveSyncRecord.Load(point.StateDirectory, g);
        foreach (var f in SaveBackups.SharedStateFiles)
        {
            string kept = Path.Combine(point.StateDirectory, f);
            if (File.Exists(kept)) plan.SharedFiles[f] = File.ReadAllText(kept);
        }

        // ---- the other games, as they were then
        foreach (var g in ItemCatalog.AllGames.Where(g => g != point.Game))
        {
            var then = plan.Records[g];
            string ogs = GameInfo.Of(g).Short;
            // Not synced at that moment but written since: its save goes back to how it was before the launcher first wrote it.
            string? savePath = then?.SavePath ?? SaveSyncRecord.Load(_store.Directory, g)?.SavePath;
            if (savePath == null) continue;
            string name = Path.GetFileName(savePath);
            var later = SaveBackups.List(SaveBackups.DirectoryFor(_store.Directory, g))
                .Select(f => Point(g, f))
                .FirstOrDefault(p => p != null && p.Utc >= point.Utc && string.Equals(p.SaveFileName, name, StringComparison.OrdinalIgnoreCase));
            string source = later?.BackupPath ?? savePath;
            byte[] then_;
            try { then_ = File.ReadAllBytes(source); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { plan.Warnings.Add($"{ogs}: {source} cannot be read ({ex.Message}); its save is left as it is"); continue; }
            string sha = SaveWriteStep.Sha(then_);
            string? expected = then == null || then.ReadBackPending ? null
                : then.LastReadUtc is { } r && r >= then.WrittenUtc && then.LastReadSha256 != null ? then.LastReadSha256 : then.WrittenSha256;
            if (then == null && later == null) continue;
            if (expected != null && !string.Equals(sha, expected, StringComparison.OrdinalIgnoreCase))
            {
                plan.Warnings.Add($"{ogs} was played outside the launcher since then, so it cannot be rewound: its save keeps its current progress, "
                    + $"and the next {ogs} launch says what differs before writing over it");
                continue;
            }
            if (later == null) continue; // not written since: already as it was
            plan.Saves.Add(new SaveRestore(g, savePath, then_, later.BackupPath));
        }
        return plan;
    }

    string? SaveTarget(Game game, string fileName, SaveSyncRecord? kept)
    {
        foreach (var rec in new[] { kept, SaveSyncRecord.Load(_store.Directory, game) })
            if (rec != null && string.Equals(Path.GetFileName(rec.SavePath), fileName, StringComparison.OrdinalIgnoreCase)) return rec.SavePath;
        if (FallbackSavePath?.Invoke(game) is { } p && string.Equals(Path.GetFileName(p), fileName, StringComparison.OrdinalIgnoreCase)) return p;
        // Same folder as a known save of this game (e.g. DS30000.sl2 next to BonfireCollection.sl2).
        foreach (var rec in new[] { kept, SaveSyncRecord.Load(_store.Directory, game) })
            if (rec != null && Path.GetDirectoryName(rec.SavePath) is { } dir && File.Exists(Path.Combine(dir, fileName))) return Path.Combine(dir, fileName);
        if (FallbackSavePath?.Invoke(game) is { } q && Path.GetDirectoryName(q) is { } d && File.Exists(Path.Combine(d, fileName))) return Path.Combine(d, fileName);
        return null;
    }

    /// <summary>Restores the point (see the class summary). Never leaves a half-restored state.</summary>
    public RestoreResult Restore(RestorePoint point)
    {
        var result = new RestoreResult();
        using (_store.Exclusive())
        {
            try { Run(point, result); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                result.Ok = false;
                result.Message = $"restore failed: {ex.Message}";
            }
        }
        return result;
    }

    void Run(RestorePoint point, RestoreResult result)
    {
        if (ItemCatalog.AllGames.Where(IsGameRunning).Select(g => (Game?)g).FirstOrDefault() is Game running)
        {
            result.Message = $"{GameInfo.Of(running).Name} is running; quit it before restoring a save";
            return;
        }
        var plan = Plan(point);
        result.Warnings.AddRange(plan.Warnings);
        if (plan.Problems.Count > 0)
        {
            result.Message = $"nothing was restored: {string.Join("; ", plan.Problems)}";
            return;
        }

        if (plan.Saves.FirstOrDefault(s => ClassicInPlace(s.Game) && !(s.Classic && s.Game == Game.Ds3)) is { } classic)
        {
            result.Message = classic.Classic
                ? $"nothing was restored: {GameInfo.Of(classic.Game).Name}'s switch between Classic and Cross Mode has not finished; restart the launcher first"
                : $"nothing was restored: {GameInfo.Of(classic.Game).Name} still has its Classic save in place; start and quit it in Collection mode first";
            return;
        }

        var now = UtcNow();
        string reason = $"Before restoring {GameInfo.Of(point.Game).Name} from {point.Utc.ToLocalTime():MMM d, HH:mm}";

        // ---- 1. what is there now, in memory, and backed up as a restore point (before anything changes)
        var current = new List<(SaveRestore S, byte[]? Bytes)>();
        foreach (var s in plan.Saves)
        {
            byte[]? now_ = null;
            if (File.Exists(s.SavePath))
            {
                try
                {
                    using (new FileStream(s.SavePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
                    now_ = File.ReadAllBytes(s.SavePath);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    result.Message = $"nothing was restored: {s.SavePath} is in use or cannot be opened ({ex.Message})";
                    return;
                }
            }
            current.Add((s, now_));
        }
        string? characterNow = _store.Exists ? File.ReadAllText(_store.Path) : null;
        var recordsNow = ItemCatalog.AllGames.ToDictionary(g => g, g => File.Exists(SaveSyncRecord.PathFor(_store.Directory, g)) ? File.ReadAllText(SaveSyncRecord.PathFor(_store.Directory, g)) : null);
        var sharedNow = plan.SharedFiles.Keys.ToDictionary(f => f, f => File.Exists(Path.Combine(_store.Directory, f)) ? File.ReadAllText(Path.Combine(_store.Directory, f)) : null);

        foreach (var (s, bytes) in current)
        {
            if (bytes == null) continue;
            try
            {
                result.SafetyBackups.Add(s.Classic
                    ? SaveBackups.Create(TravelBackupStep.ClassicDirectoryFor(_store.Directory, s.Game), s.SavePath, bytes, now, KeepSaveBackups)
                    : SaveBackups.Create(SaveBackups.DirectoryFor(_store.Directory, s.Game), s.SavePath, bytes, now, KeepSaveBackups, _store.Directory, reason));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                result.Message = $"nothing was restored: the current {GameInfo.Of(s.Game).Short} save could not be backed up first ({ex.Message})";
                return;
            }
        }
        if (point.HasState && characterNow != null) _store.BackupCurrent();

        // ---- 2. the saves
        var done = new List<(SaveRestore S, byte[]? Bytes)>();
        foreach (var (s, before) in current)
        {
            if (before != null && before.AsSpan().SequenceEqual(s.Bytes)) continue;
            if (!Put(s.SavePath, s.Bytes))
            {
                var undone = done.Where(d => !Put(d.S.SavePath, d.Bytes!)).Select(d => d.S.SavePath).ToList();
                if (before != null && !Put(s.SavePath, before)) undone.Add(s.SavePath);
                result.Message = undone.Count == 0
                    ? $"nothing was restored: {s.SavePath} could not be replaced (everything is as it was)"
                    : $"{s.SavePath} could not be replaced, and {string.Join(", ", undone)} could NOT be put back: restore them from {string.Join(", ", result.SafetyBackups)}";
                return;
            }
            done.Add((s, before));
            result.Restored.Add(s.SavePath);
        }

        // ---- 3. the character and the sync records
        if (point.HasState)
        {
            try
            {
                if (plan.Character != null) WriteText(_store.Path, plan.Character);
                else if (File.Exists(_store.Path)) File.Delete(_store.Path);
                result.Restored.Add(_store.Path);
                foreach (var (g, rec) in plan.Records)
                {
                    string p = SaveSyncRecord.PathFor(_store.Directory, g);
                    if (rec != null) WriteText(p, File.ReadAllText(SaveSyncRecord.PathFor(point.StateDirectory, g)));
                    else if (File.Exists(p)) File.Delete(p);
                }
                // Points kept before the shared files were kept leave them as they are.
                foreach (var (f, text) in plan.SharedFiles) WriteText(Path.Combine(_store.Directory, f), text);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                var stuck = done.Where(d => d.Bytes != null && !Put(d.S.SavePath, d.Bytes)).Select(d => d.S.SavePath).ToList();
                try
                {
                    if (characterNow != null) WriteText(_store.Path, characterNow); else if (File.Exists(_store.Path)) File.Delete(_store.Path);
                    foreach (var (g, text) in recordsNow)
                    {
                        string p = SaveSyncRecord.PathFor(_store.Directory, g);
                        if (text != null) WriteText(p, text); else if (File.Exists(p)) File.Delete(p);
                    }
                    foreach (var (f, text) in sharedNow)
                    {
                        string p = Path.Combine(_store.Directory, f);
                        if (text != null) WriteText(p, text); else if (File.Exists(p)) File.Delete(p);
                    }
                }
                catch (Exception ex2) when (ex2 is IOException or UnauthorizedAccessException) { stuck.Add(_store.Path); }
                result.Message = stuck.Count == 0
                    ? $"nothing was restored: the character could not be put back ({ex.Message}); everything is as it was"
                    : $"the character could not be put back ({ex.Message}) and {string.Join(", ", stuck)} could NOT be undone: restore from {string.Join(", ", result.SafetyBackups)}";
                return;
            }
        }

        result.Ok = true;
        string what = GameInfo.Of(point.Game).Name;
        string others = string.Join(" and ", plan.Saves.Where(s => s.Game != point.Game).Select(s => GameInfo.Of(s.Game).Short));
        result.Message = point.Classic
            ? $"{what}'s Classic save is back to {point.Utc.ToLocalTime():MMM d, HH:mm}"
            : !point.HasState
            ? $"{what}'s save is back to {point.Utc.ToLocalTime():MMM d, HH:mm}"
            : plan.RemovesCharacter
                ? $"Back to {point.Utc.ToLocalTime():MMM d, HH:mm}, before the Collection character existed"
                : $"{plan.CharacterName ?? "Your character"} is back to {point.Utc.ToLocalTime():MMM d, HH:mm}{(others.Length > 0 ? $" ({what}, {others})" : $" ({what})")}";
    }

    static bool Put(string path, byte[] bytes)
    {
        try
        {
            string tmp = path + ".dsc-restoring";
            File.WriteAllBytes(tmp, bytes);
            File.Move(tmp, path, overwrite: true);
            return SHA256.HashData(File.ReadAllBytes(path)).AsSpan().SequenceEqual(SHA256.HashData(bytes));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    static void WriteText(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path + ".tmp", text);
        File.Move(path + ".tmp", path, overwrite: true);
    }
}

/// <summary>One save file a restore puts back.</summary>
public sealed record SaveRestore(Game Game, string SavePath, byte[] Bytes, string From, bool Classic = false);

/// <summary>What a restore would do (see <see cref="RestorePoints.Plan"/>).</summary>
public sealed class RestorePlan
{
    public required RestorePoint Point { get; init; }
    public List<SaveRestore> Saves { get; } = [];
    /// <summary>character.json as kept with the point (null: none, or the point has no state).</summary>
    public string? Character { get; set; }
    public string? CharacterName { get; set; }
    /// <summary>The point is from before the Collection character existed: the restore removes character.json.</summary>
    public bool RemovesCharacter { get; set; }
    public Dictionary<Game, SaveSyncRecord?> Records { get; } = [];
    /// <summary>The shared character's other files as kept with the point (<see cref="SaveBackups.SharedStateFiles"/>).</summary>
    public Dictionary<string, string> SharedFiles { get; } = [];
    public List<string> Warnings { get; } = [];
    public List<string> Problems { get; } = [];
    public bool Ok => Problems.Count == 0;
}

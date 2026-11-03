using DSCollection.Core.Model;
using DSCollection.Core.Saves;
using DSCollection.Launcher.Model.Launch.Classic;

namespace DSCollection.Launcher.Model.Launch;

/// <summary>
/// First pre-launch step of every Travel, Cross Mode and Classic: backs up every world's saves before anything else reads
/// or writes them, so a launch (or progress made outside the launcher since the last one) can always be rolled back from
/// the Saves page.
///  - Each game's Collection save goes to backups\&lt;game&gt;\ with the launcher's state (<see cref="SaveBackups.Create"/>),
///    so it is a full restore point. In Cross Mode the destination's save is left to <see cref="SaveWriteStep"/>, which
///    backs it up right before it writes (no duplicate).
///  - Each game's Classic save (DSR/DS2: the Classic side kept by <see cref="ProfileSwitch"/>; DS3: DS30000.sl2) goes to
///    backups\classic\&lt;game&gt;\, without state: restoring one puts back only that file.
///  - A save is backed up only when it differs from its newest backup, so worlds not played do not push older backups out.
/// The last <see cref="Keep"/> per folder are kept, plus the oldest for good (as <see cref="SaveBackups"/> does). A backup
/// that fails is reported and never stops the Travel; the save write's own backup still guards the save it writes.
/// </summary>
public sealed class TravelBackupStep : IPreLaunchStep
{
    readonly string _dir;
    readonly Func<Game, string?> _collectionSave;
    readonly Func<Game, string?> _classicSave;

    public TravelBackupStep(string launcherDirectory, Func<Game, string?> collectionSave, Func<Game, string?> classicSave)
    {
        _dir = launcherDirectory;
        _collectionSave = collectionSave;
        _classicSave = classicSave;
    }

    /// <summary>The launcher's saves as Settings and the Classic profiles name them.</summary>
    public static TravelBackupStep For(LauncherSettings settings, ProfileSwitch profiles, string? launcherDirectory = null)
    {
        string dir = launcherDirectory ?? LauncherSettings.DefaultDirectory;
        return new TravelBackupStep(dir, g => ClassicFiles.CollectionSaveOf(g, settings, dir), g => ClassicSaveOf(g, settings, profiles, dir))
        {
            ClassicInPlace = profiles.NeedsSwitchBack,
        };
    }

    /// <summary>Where a game's Classic save is: DS3's DS30000.sl2 next to the Collection's me3 save (never switched),
    /// DSR/DS2's Classic side as <see cref="ProfileSwitch.ClassicPath"/> finds it. Null when there is none yet.</summary>
    public static string? ClassicSaveOf(Game game, LauncherSettings settings, ProfileSwitch profiles, string? launcherDirectory = null)
    {
        if (game != Game.Ds3) return profiles.ClassicPath(game, ClassicFiles.SaveId(game));
        string? collection = ClassicFiles.CollectionSaveOf(game, settings, launcherDirectory);
        if (collection == null || Path.GetDirectoryName(collection) is not { } folder) return null;
        string p = Path.Combine(folder, SaveLocations.GameFileName(game));
        return File.Exists(p) ? p : null;
    }

    public static string ClassicDirectoryFor(string launcherDirectory, Game game) =>
        Path.Combine(launcherDirectory, "backups", "classic", GameInfo.Of(game).Short.ToLowerInvariant());

    public string Name => "Save backups";

    public bool RunsIn(PlayMode mode) => true;

    /// <summary>Backups kept per folder besides the oldest.</summary>
    public int Keep { get; init; } = SaveWriteStep.DefaultKeepSaveBackups;

    /// <summary>Whether a game runs now: its save may be mid-write and is not copied.</summary>
    public Func<Game, bool> IsGameRunning { get; init; } = SaveWriteStep.IsRunning;

    /// <summary>Whether a game's Classic files are in place (its live save is then Classic's, not the Collection's).</summary>
    public Func<Game, bool> ClassicInPlace { get; init; } = _ => false;

    public Func<DateTime> UtcNow { get; init; } = () => DateTime.UtcNow;

    public Task<StepResult> RunAsync(LaunchRequest request, CancellationToken cancel)
    {
        var run = BackUp($"Before travelling to {GameInfo.Of(request.Game).Name}",
            skipCollection: request.Mode == PlayMode.Collection ? request.Game : null);
        return Task.FromResult(StepResult.Done(run.Summary));
    }

    /// <summary>Backs up every save that changed since its newest backup (the Saves page's "Back up now" too).</summary>
    public BackupRun BackUp(string reason, Game? skipCollection = null, Game? only = null)
    {
        var run = new BackupRun();
        var now = UtcNow();
        foreach (var g in GameInfo.All.Select(i => i.Game))
        {
            if (only is Game o && g != o) continue;
            string gs = GameInfo.Of(g).Short;
            if (IsGameRunning(g)) { run.Warnings.Add($"{gs} is running, so its saves were not backed up"); continue; }
            string? collection = _collectionSave(g);
            if (g != skipCollection && collection != null && !ClassicInPlace(g))
                Snap(run, g, collection, SaveBackups.DirectoryFor(_dir, g), _dir, reason, now);
            string? classic = _classicSave(g);
            if (classic != null && !string.Equals(Path.GetFullPath(classic), collection == null ? null : Path.GetFullPath(collection), StringComparison.OrdinalIgnoreCase))
                Snap(run, g, classic, ClassicDirectoryFor(_dir, g), null, reason, now);
        }
        return run;
    }

    void Snap(BackupRun run, Game game, string savePath, string dir, string? stateFrom, string reason, DateTime now)
    {
        if (!File.Exists(savePath)) return;
        string gs = GameInfo.Of(game).Short;
        try
        {
            byte[] bytes;
            using (var fs = new FileStream(savePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                bytes = new byte[fs.Length];
                fs.ReadExactly(bytes);
            }
            if (Newest(dir, Path.GetFileName(savePath)) is { } last && SaveWriteStep.Sha(File.ReadAllBytes(last)) == SaveWriteStep.Sha(bytes))
            {
                run.Unchanged.Add(savePath);
                return;
            }
            run.Created.Add(SaveBackups.Create(dir, savePath, bytes, now, Keep, stateFrom, reason));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            run.Warnings.Add($"{gs}: {savePath} could not be backed up ({ex.Message})");
        }
    }

    /// <summary>The newest backup of the file named <paramref name="fileName"/> in <paramref name="dir"/>, or null.</summary>
    public static string? Newest(string dir, string fileName) =>
        SaveBackups.List(dir).LastOrDefault(b => Path.GetFileName(b).EndsWith("_" + fileName, StringComparison.OrdinalIgnoreCase));
}

/// <summary>What one <see cref="TravelBackupStep.BackUp"/> did.</summary>
public sealed class BackupRun
{
    public List<string> Created { get; } = [];
    /// <summary>Saves already identical to their newest backup.</summary>
    public List<string> Unchanged { get; } = [];
    public List<string> Warnings { get; } = [];

    public string Summary =>
        (Created.Count == 0 ? "no save changed since its last backup" : $"{Created.Count} save(s) backed up")
        + (Unchanged.Count > 0 ? $", {Unchanged.Count} unchanged" : "")
        + (Warnings.Count > 0 ? "; " + string.Join("; ", Warnings) : "");
}

/// <summary>
/// Last post-exit step of a Cross Mode session (after the read-back folded the session into the character): backs up the
/// game's Collection save with the launcher's state as "After playing ...", so the progress just made is a restore point
/// right away, before anything else can touch it. A game-to-game hand-off then finds it unchanged and does not copy it
/// again. Never fails the session.
/// </summary>
public sealed class AfterPlayBackupStep(TravelBackupStep backups) : IPostExitStep
{
    public string Name => "Save backup after playing";

    public Task<StepResult> RunAsync(LaunchRequest request, CancellationToken cancel) => Task.Run(() =>
    {
        try { return StepResult.Done(backups.BackUp($"After playing {GameInfo.Of(request.Game).Name}", only: request.Game).Summary); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return StepResult.Done($"not backed up ({ex.Message})"); }
    }, cancel);
}

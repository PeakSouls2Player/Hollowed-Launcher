using System.Security.Cryptography;
using System.Text.Json;
using DSCollection.Core.Migration;
using DSCollection.Core.Model;
using DSCollection.Core.Saves;
using DSCollection.Launcher.Model.Launch;

namespace DSCollection.Launcher.Model.OneCharacter;

/// <summary>Where the one-character flow stands.</summary>
public enum OneCharacterState
{
    /// <summary>No character.json: Michael creates his character in DS3 and chooses it (<see cref="OneCharacterService.Create"/>).</summary>
    NoCharacter,
    /// <summary>A master created from a DS3 slot (one-character.json present).</summary>
    Ready,
    /// <summary>A master made before this flow (the first launch imported a slot of whichever game was launched).</summary>
    LegacyMaster,
    /// <summary>character.json or one-character.json cannot be read: fix or restore it from backups\character\.</summary>
    Broken,
}

/// <summary>What one game holds of the master.</summary>
public enum CopyRole
{
    /// <summary>The slot the master was created from (DS3).</summary>
    Origin,
    /// <summary>A slot the launcher created (provisioned) for the master.</summary>
    LauncherCopy,
    /// <summary>A slot the master was written over (the earlier flow: a throwaway character the player chose).</summary>
    WrittenOver,
    /// <summary>The master is not in this game yet: the next launch creates its slot.</summary>
    NotYet,
}

public sealed record GameCopyStatus(Game Game, CopyRole Role, string? SavePath, int? Slot, bool UpToDate, bool ReadBackPending,
    int? SoulLevel, DateTime? LastWrittenUtc, LastPlayedStatus? LastPlayed, string Line)
{
    /// <summary>The slot's position on the game's load screen (1-based), as Michael sees it.</summary>
    public int? MenuPosition => Slot is int s ? SaveSlots.MenuPosition(Game, s) : null;
}

public sealed record OneCharacterStatus(OneCharacterState State, string? Name, int Revision, long Souls, MasterOrigin? Origin,
    IReadOnlyList<GameCopyStatus> Games, string Summary, string? Problem = null);

public sealed record CreateResult(bool Ok, string Message, LauncherCharacter? Master, MasterOrigin? Origin, string? CharacterBackup, string? ReplacedArchive)
{
    public static CreateResult Refused(string why) => new(false, why, null, null, null, null);
}

/// <summary>
/// The one-character flow (Michael's decision, 2026-10-30; docs/research/one-character.md): one master character, created
/// from a DS3 slot; the launcher keeps DSR and DS2 copies of it in sync by itself. UI-free: the Godot launcher and
/// <c>dsc character</c> both call this.
///  - <see cref="Create"/>: a DS3 slot becomes the master (origin DS3). Nothing is written to the save. Only one master
///    exists: creating another needs <c>replace</c>, and the old one is archived first.
///  - <see cref="WriteStep"/> / <see cref="AddLaunchSteps"/>: before each launch the master is written into the game's
///    slot, which is created by the slot provisioner when the master has none there yet; marked last played.
///  - <see cref="ReadStep"/>: after the game exits, what was played flows back into the master (for all three games).
///  - <see cref="Status"/>: what Michael sees on the home page.
/// </summary>
public sealed class OneCharacterService
{
    readonly CharacterStore _store;
    readonly ISlotProvisioner _provisioner;
    readonly Lazy<Migrator> _migrator;

    public OneCharacterService(CharacterStore? store = null, ISlotProvisioner? provisioner = null, Migrator? migrator = null)
    {
        _store = store ?? new CharacterStore();
        _provisioner = provisioner ?? SlotProvisioners.For(_store);
        _migrator = new Lazy<Migrator>(() => migrator ?? new Migrator());
    }

    public CharacterStore Store => _store;
    public ISlotProvisioner Provisioner => _provisioner;
    public Game HomeGame { get; init; } = Game.Ds3;

    /// <summary>Whether a game is running now (tests replace it). Default: the game's process by name.</summary>
    public Func<Game, bool> IsGameRunning { get; init; } = DefaultIsRunning;
    public Func<DateTime> UtcNow { get; init; } = () => DateTime.UtcNow;
    /// <summary>The writer per game (tests replace it); passed to every <see cref="SaveWriteStep"/> made here.</summary>
    public Func<Game, bool, ISaveWriter> WriterFactory { get; init; } = SaveWriteStep.DefaultWriter;

    /// <summary>Finds a game's save when neither the launch nor a sync record names one (tests replace it). Default
    /// <see cref="FindSaveOnDisk"/>.</summary>
    public Func<Game, string?>? FindSave { get; init; }

    /// <summary>
    /// The only save file name the Collection uses per game (null: any), passed to every <see cref="SaveWriteStep"/> and
    /// <see cref="ReadBackStep"/> made here and used by <see cref="Create"/> and <see cref="FindSaveOnDisk"/>. Default
    /// <see cref="SaveWriteStep.DefaultCollectionSaveName"/>: DS3 = BonfireCollection.sl2, the me3 savefile DS3 Cross Mode
    /// plays (DS30000.sl2 is Classic's). The launcher passes <c>SaveWriteStep.CollectionSaveNameFrom(settings)</c>.
    /// </summary>
    public Func<Game, string?> CollectionSaveName { get; init; } = SaveWriteStep.DefaultCollectionSaveName;

    /// <summary>The folders <see cref="FindSaveOnDisk"/> scans (null: this Windows user's, <see cref="Core.Saves.SaveRoots.Current"/>; tests pass their own).</summary>
    public SaveRoots? SaveRoots { get; init; }

    public OneCharacterOptions Options => new() { Provisioner = _provisioner, HomeGame = HomeGame, FindSave = FindSave ?? FindSaveOnDisk };

    /// <summary>
    /// The game's Collection save in the games' save folders (<see cref="SaveLocations.Scan(Game, SaveRoots?)"/>): the file
    /// named <see cref="CollectionSaveName"/> (DS3: BonfireCollection.sl2, never DS30000.sl2), else, for a game without one,
    /// the game's own save (DRAKS0005.sl2, DS2SOFS0000.sl2). When the master's DS3 save is in a Steam account folder, only
    /// that account's save is taken (null when it has none: the game was never started on that account); otherwise the newest.
    /// Null when there is none (the game has never made its save).
    /// </summary>
    public string? FindSaveOnDisk(Game game)
    {
        try
        {
            var scan = SaveLocations.Scan(game, SaveRoots);
            uint? account = null;
            if (_store.LoadOrigin() is { } o && Path.GetDirectoryName(o.SavePath) is { } dir)
                account = SaveLocations.SteamAccountIdFromFolder(o.HomeGame, Path.GetFileName(dir));
            // The origin's Steam account is known: only that account's save. Another account's save is another player's
            // (or another Steam login's) file, and a copy of the master must not be created there by a guess.
            if (CollectionSaveName(game) is not { } want)
                return account is uint a ? scan.Newest(game, a)?.Path : scan.Newest(game)?.Path;
            // A named Collection save (DS3's me3 savefile) is listed as a mod save next to the game's own one: only that name.
            return scan.Saves.Concat(scan.ModSaves)
                .Where(s => s.Game == game && string.Equals(s.FileName, want, StringComparison.OrdinalIgnoreCase)
                    && (account is not uint acc || s.SteamAccountId == acc))
                .OrderByDescending(s => s.LastWriteUtc).ThenBy(s => s.Path, StringComparer.OrdinalIgnoreCase)
                .FirstOrDefault()?.Path;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { return null; }
    }

    // ================================================================== create

    /// <summary>The characters of a DS3 save Michael can choose from (fast slot list, read only).</summary>
    public IReadOnlyList<CharacterSummary> Candidates(string ds3SavePath)
    {
        var idx = CharacterIndex.Read(ds3SavePath, HomeGame);
        return idx.Characters;
    }

    /// <summary>
    /// Makes <paramref name="slot"/> of <paramref name="homeSavePath"/> (a DS3 save) the master character, origin DS3. The save
    /// is only read, and must be the home game's Collection save (<see cref="CollectionSaveName"/>: BonfireCollection.sl2;
    /// DS30000.sl2, Classic's save, is refused). Refused when a master exists and <paramref name="replace"/> is false; with
    /// it, the current character.json, one-character.json and sync records are archived under
    /// backups\replaced\&lt;stamp&gt;\ first, and character.json is backed up as on every save. The old master's copies in
    /// DSR and DS2 stay in those saves as they are; the new master gets new slots there on its first launch.
    /// </summary>
    public CreateResult Create(string homeSavePath, int slot, bool replace = false)
    {
        string hs = GameInfo.Of(HomeGame).Short;
        string path;
        try { path = Path.GetFullPath(homeSavePath); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return CreateResult.Refused($"'{homeSavePath}' is not a file path ({ex.Message})"); }
        if (!File.Exists(path)) return CreateResult.Refused($"{path} does not exist");
        if (ItemCatalog.AllGames.Where(IsGameRunning).Select(g => (Game?)g).FirstOrDefault() is Game running)
            return CreateResult.Refused($"{GameInfo.Of(running).Name} is running; quit it first, so the character is read as the game last saved it");

        Game detected;
        try { detected = SaveFiles.Detect(path).Game; }
        catch (Exception ex) when (SaveSyncIo.IsReadFailure(ex)) { return CreateResult.Refused($"{path} cannot be read as a save ({ex.Message})"); }
        if (detected != HomeGame)
            return CreateResult.Refused($"{Path.GetFileName(path)} is a {GameInfo.Of(detected).Short} save: the character is created in {hs} (the launcher makes the {GameInfo.Of(detected).Short} copy itself)");
        // Only read so far. The character lives in the Collection's save (DS3: the me3 savefile); a slot of Classic's
        // DS30000.sl2 never becomes it.
        if (CollectionSave.Problem(HomeGame, path, CollectionSaveName) is { } wrongSave)
            return CreateResult.Refused($"the character is created from {hs}'s Collection save only: {wrongSave}. Nothing was created");

        byte[] raw;
        IReadOnlyList<GameCharacter> chars;
        string? cls;
        try
        {
            raw = File.ReadAllBytes(path);
            chars = MigrationSaves.Read(HomeGame, path);
            cls = MigrationSaves.StartingClass(HomeGame, path, slot);
        }
        catch (Exception ex) when (SaveSyncIo.IsReadFailure(ex)) { return CreateResult.Refused($"{path} cannot be read as a {hs} save ({ex.Message})"); }
        var ch = chars.SingleOrDefault(c => c.Slot == slot);
        if (ch == null)
            return CreateResult.Refused($"{hs} slot {SaveSlots.MenuPosition(HomeGame, slot)} of {Path.GetFileName(path)} holds no character" +
                (chars.Count > 0 ? $" (it holds: {string.Join(", ", chars.Select(c => $"{c.Name} in slot {SaveSlots.MenuPosition(HomeGame, c.Slot)}"))})" : ""));
        if (cls == null) return CreateResult.Refused($"the starting class of {hs} slot {SaveSlots.MenuPosition(HomeGame, slot)} cannot be read");

        LauncherCharacter master;
        try { master = _migrator.Value.Import(ch, HomeGame, cls); }
        catch (MigrationRefusedException ex) { return CreateResult.Refused($"'{ch.Name}' cannot become the character: {ex.Message}"); }

        var now = UtcNow();
        string sha = Convert.ToHexString(SHA256.HashData(raw)).ToLowerInvariant();
        var origin = new MasterOrigin { HomeGame = HomeGame, Name = master.Name, SavePath = path, Slot = slot, ClassName = cls, CreatedUtc = now };
        // The DS3 sync record: which save the master lives in. Nothing was written (both hashes are the save's).
        var record = new SaveSyncRecord
        {
            Game = HomeGame, SavePath = path, Slot = slot, CharacterName = master.Name, MasterRevision = master.Revision,
            WrittenUtc = now, OriginalSha256 = sha, WrittenSha256 = sha, BackupPath = "", LastPlayed = LastPlayedStatus.NotRequested,
            LastPlayedDetail = "created from this slot; not written yet", ReadBackPending = false, LastReadUtc = now, LastReadSha256 = sha,
            SlotSouls = ch.Souls,
        };
        return Adopt(master, origin, [record], replace, (old, archive) =>
            $"'{master.Name}' ({cls}, SL {ch.SoulLevel}, {hs} slot {SaveSlots.MenuPosition(HomeGame, slot)} of {Path.GetFileName(path)}) is your character now" +
            (old != null ? $"; it replaced '{old.Name}' (kept in {archive})" : "") +
            ". The DSR and DS2 copies are made on their first launch.");
    }

    /// <summary>
    /// Makes <paramref name="master"/> the one character: refused when one exists and <paramref name="replace"/> is false; with
    /// it the current one is archived first (as <see cref="Create"/>). Saves character.json, then <paramref name="origin"/>
    /// (its CreatedUtc and ReplacedArchive are filled in here) and <paramref name="records"/> (each game's slot the master
    /// lives in). Used by <see cref="Create"/> and by <see cref="CrossGameConverter"/>, which brings a character that was
    /// never the shared one into Cross Mode. Saves are not touched here.
    /// </summary>
    internal CreateResult Adopt(LauncherCharacter master, MasterOrigin origin, IReadOnlyList<SaveSyncRecord> records, bool replace,
        Func<LauncherCharacter?, string?, string> message)
    {
        string hs = GameInfo.Of(origin.HomeGame).Short;
        using (_store.Exclusive())
        {
            LauncherCharacter? old = null;
            bool oldBroken = false;
            try { old = _store.Load(); }
            catch (Exception ex) when (ex is InvalidDataException or JsonException or IOException or UnauthorizedAccessException) { oldBroken = true; }
            if ((old != null || oldBroken) && !replace)
            {
                string who = old != null ? $"'{old.Name}'" : "a character (character.json cannot be read)";
                return CreateResult.Refused($"there is already {who}. There is only one character: making '{master.Name}' the character replaces it. Choose replace to do that (the current one is kept as a backup)");
            }
            if (!_store.Exists && (File.Exists(_store.OriginPath) || ItemCatalog.AllGames.Any(g => File.Exists(SaveSyncRecord.PathFor(_store.Directory, g)))) && !replace)
                return CreateResult.Refused($"{_store.Directory} still holds sync records of an earlier character; choose replace to archive them");

            string? archive = null;
            if (replace)
            {
                try { archive = _store.ArchiveForReplace(); }
                catch (ArchiveIncompleteException ex) when (!ex.Undone)
                { return CreateResult.Refused($"the current character could not be archived, and its records are not all in place any more: {ex.Message}"); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                { return CreateResult.Refused($"the current character could not be archived ({ex.Message}); nothing was changed"); }
            }

            string? backup;
            try { backup = _store.Save(master); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
            {
                // character.json is still the old master: give it back its origin and sync records, or it would be left
                // without them (its pending read-backs and launcher-copy marks lost).
                if (archive == null) return CreateResult.Refused($"{_store.Path} could not be saved ({ex.Message}); nothing was changed");
                var left = _store.RestoreArchived(archive);
                return CreateResult.Refused($"{_store.Path} could not be saved ({ex.Message}); " + (left.Count == 0
                    ? $"the current character is kept as it was (its files are also in {archive})"
                    : $"the current character's records could NOT all be put back ({string.Join("; ", left)}): copy them from {archive} into {_store.Directory} by hand"));
            }

            var saved = origin with { CreatedUtc = UtcNow(), ReplacedArchive = archive };
            var warnings = new List<string>();
            try
            {
                _store.SaveOrigin(saved);
                foreach (var r in records) r.Save(_store.Directory);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { warnings.Add($"one-character.json or a sync record could not be written ({ex.Message}); the character is saved"); }

            string msg = message(old, archive) + (warnings.Count > 0 ? " WARNING: " + string.Join("; ", warnings) : "");
            return new CreateResult(true, msg, master, saved, backup, archive);
        }
    }

    // ================================================================== launch

    /// <summary>A <see cref="SaveWriteStep"/> in the one-character flow, on this service's store and provisioner.</summary>
    public SaveWriteStep WriteStep(bool dryRun = false, bool discardUnsyncedChanges = false) => new(_store, _migrator.Value)
    {
        OneCharacter = Options,
        DryRun = dryRun,
        DiscardUnsyncedChanges = discardUnsyncedChanges,
        CollectionSaveName = CollectionSaveName,
        IsGameRunning = IsGameRunning,
        UtcNow = UtcNow,
        WriterFactory = WriterFactory,
    };

    /// <summary>The read-back after a game exits (the same step for all three games).</summary>
    public ReadBackStep ReadStep() => new(_store, _migrator.Value) { UtcNow = UtcNow, CollectionSaveName = CollectionSaveName };

    /// <summary>
    /// Registers the launch steps on <paramref name="launcher"/>, after <see cref="PendingLoadoutStep"/>: the online guard
    /// first (a refused launch writes nothing), then the save write. Returns the write step (its LastReport is the detail).
    /// </summary>
    public SaveWriteStep AddLaunchSteps(GameLauncher launcher, Func<Game, LaunchRoute> route, Func<Game, bool> offlineConfirmed)
    {
        launcher.AddStep(new OnlineGuardStep(_store, route, offlineConfirmed));
        var w = WriteStep();
        launcher.AddStep(w);
        return w;
    }

    /// <summary>
    /// Writes the master into <paramref name="game"/> now, without starting it (dsc character sync, a "sync now" button):
    /// the same <see cref="SaveWriteStep"/> a launch runs. <paramref name="savePath"/> is needed for a game the master is not
    /// in yet (afterwards the sync record names it).
    /// </summary>
    /// <param name="discardTargetChanges">Write over a linked slot that changed in the game since the launcher last wrote or
    /// read it (the save's own change is dropped; items it removed come back from the character). Only on the player's say-so.</param>
    public async Task<(StepResult Result, SaveWriteReport? Report)> SyncAsync(Game game, string? savePath, bool dryRun = false, CancellationToken cancel = default,
        bool discardTargetChanges = false)
    {
        var step = WriteStep(dryRun, discardTargetChanges);
        var r = await step.RunAsync(new LaunchRequest(game, savePath, null, null), cancel).ConfigureAwait(false);
        return (r, step.LastReport);
    }

    /// <summary>Reads what was played in <paramref name="game"/> back into the master now (dsc character readback).</summary>
    public async Task<(StepResult Result, ReadBackReport? Report)> ReadBackAsync(Game game, string? savePath = null, CancellationToken cancel = default)
    {
        var step = ReadStep();
        var r = await step.RunAsync(new LaunchRequest(game, savePath, null, null), cancel).ConfigureAwait(false);
        return (r, step.LastReport);
    }

    // ================================================================== slot templates (the one question before the first DSR / DS2 copy)

    /// <summary>The save a game's copy goes into: the sync record's, else <see cref="FindSave"/> / <see cref="FindSaveOnDisk"/>.</summary>
    public string? SaveFor(Game game) => SaveSyncRecord.Load(_store.Directory, game)?.SavePath ?? (FindSave ?? FindSaveOnDisk)(game);

    /// <summary>
    /// Whether the provisioner has what it needs to create <paramref name="game"/>'s copy, and otherwise the one question to
    /// ask (Michael today: "Use DSR slot 5 'HAVAL' ... as the starting point?"). Null when the provisioner is not Core's.
    /// </summary>
    public TemplateStatus? TemplateStatus(Game game, string? savePath = null) =>
        _provisioner is CoreSlotProvisioner c ? c.TemplateStatus(game, savePath ?? SaveFor(game)) : null;

    /// <summary>The player answered yes to <see cref="TemplateStatus"/>'s ConfirmTemplate question: capture and store the
    /// template (the save is only read; the template's own character stays as it is).</summary>
    public (bool Ok, string Message) ConfirmTemplate(Game game, string? savePath = null, int? slot = null)
    {
        if (_provisioner is not CoreSlotProvisioner c) return (false, "this launcher's slot provisioner keeps no templates");
        string? save = savePath ?? SaveFor(game);
        if (save == null) return (false, Core.Games.SlotProvisioners.AskText(Core.Games.ProvisionAsk.StartGameOnce, game));
        if (ItemCatalog.AllGames.Where(IsGameRunning).Select(g => (Game?)g).FirstOrDefault() is Game running)
            return (false, $"{GameInfo.Of(running).Name} is running; quit it first, so the save is read as the game last wrote it");
        return c.ConfirmTemplate(game, save, slot);
    }

    // ================================================================== status

    public OneCharacterStatus Status()
    {
        LauncherCharacter? master;
        MasterOrigin? origin = null;
        try { master = _store.Load(); }
        catch (Exception ex) when (ex is InvalidDataException or JsonException or IOException or UnauthorizedAccessException)
        { return new(OneCharacterState.Broken, null, 0, 0, null, [], $"{_store.Path} cannot be read: restore it from {_store.BackupDirectory}", ex.Message); }
        string? originProblem = null;
        try { origin = _store.LoadOrigin(); }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException) { originProblem = ex.Message; }
        if (master == null)
            return new(OneCharacterState.NoCharacter, null, 0, 0, origin, [],
                $"No character yet. Create one in {GameInfo.Of(HomeGame).Name}, then choose it here.", originProblem);

        var games = new List<GameCopyStatus>();
        foreach (var g in ItemCatalog.AllGames)
        {
            var rec = SaveSyncRecord.Load(_store.Directory, g);
            var h = master.History.GetValueOrDefault(g);
            string gs = GameInfo.Of(g).Short;
            if (!master.Links.TryGetValue(g, out var link))
            {
                games.Add(new(g, CopyRole.NotYet, rec?.SavePath, null, false, false, null, null, null,
                    $"{gs}: no copy yet; the first {gs} launch makes one"));
                continue;
            }
            bool isOrigin = origin != null && origin.HomeGame == g && origin.Slot == link.Slot;
            var role = isOrigin ? CopyRole.Origin : rec is { Provisioned: true } && rec.Slot == link.Slot ? CopyRole.LauncherCopy : CopyRole.WrittenOver;
            bool upToDate = link.AtRevision == master.Revision;
            bool pending = rec is { ReadBackPending: true };
            int menu = SaveSlots.MenuPosition(g, link.Slot);
            string what = role switch
            {
                CopyRole.Origin => "created here",
                CopyRole.LauncherCopy => "launcher copy",
                _ => "written over a chosen slot",
            };
            string line = $"{gs}: slot {menu} ({what}){(rec != null ? $" of {Path.GetFileName(rec.SavePath)}" : "")}, " +
                (pending ? "played, read back after the game exits" : upToDate ? "up to date" : "updated on its next launch") +
                (h?.SoulLevel is int sl ? $", SL {sl}" : "") +
                (rec != null && CollectionSave.Problem(g, rec.SavePath, CollectionSaveName) is { } wrong ? $"; NOT SYNCED: {wrong}" : "");
            games.Add(new(g, role, rec?.SavePath, link.Slot, upToDate, pending, h?.SoulLevel, rec?.WrittenUtc, rec?.LastPlayed, line));
        }
        var state = origin != null && origin.Name == master.Name ? OneCharacterState.Ready : OneCharacterState.LegacyMaster;
        string summary = state == OneCharacterState.Ready
            ? $"{master.Name}, created in {GameInfo.Of(origin!.HomeGame).Short}; {master.Souls} souls; revision {master.Revision}"
            : $"{master.Name} was made before the one-character flow (from {string.Join("/", master.Links.Keys.Select(k => GameInfo.Of(k).Short))}); it keeps working. To start over from a {GameInfo.Of(HomeGame).Short} character, create one with replace";
        return new(state, master.Name, master.Revision, master.Souls, origin, games, summary, originProblem);
    }

    static bool DefaultIsRunning(Game game)
    {
        return Core.Launch.GameProcesses.IsRunning(game);
    }
}

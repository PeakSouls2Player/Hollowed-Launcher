using System.Buffers.Binary;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using DSCollection.Core.Games.Ds2;
using DSCollection.Core.Games.Ds3;
using DSCollection.Core.Games.Dsr;
using DSCollection.Core.Launch;
using DSCollection.Core.Migration;
using DSCollection.Core.Model;
using DSCollection.Core.Saves;
using DSCollection.Core.Stats;
using DSCollection.Launcher.Model.OneCharacter;

namespace DSCollection.Launcher.Model.Launch;

/// <summary>
/// Pre-launch step that writes the master character into the game's save, after <see cref="PendingLoadoutStep"/>:
///  1. reads the save and, when the master is linked to this game and current there, reads back what was played in the
///     linked slot (Migrator.ReadBack); a first launch with no master imports the slot instead;
///  2. applies the loadout edited in the inventory screen (<see cref="LaunchRequest.Loadout"/>) to the master;
///  3. plans the slot (Migrator.Plan), backs the save up (last <see cref="KeepSaveBackups"/> per game under
///     backups\&lt;game&gt;\), writes a temp file next to the save with the game's writer, asking for MakeLastPlayed and
///     falling back without it when the writer refuses it (recorded in the sync record: the auto-boot cannot rely on
///     Continue then);
///  4. checks the temp file independently (BND4 walk, re-read against the plan, other slots unchanged), and only then
///     moves it over the save and stores the committed master (character.json, backed up first).
/// Any problem aborts the launch and leaves the save exactly as it was. Design: docs/research/launcher-save-sync.md.
/// With <see cref="OneCharacter"/> set (the one-character flow, docs/research/one-character.md), the master is never made
/// by a launch, and a game the master has no slot in gets one from the slot provisioner first: the provisioned file is
/// checked (<see cref="ProvisionChecks"/>), the writer writes the master into it, and the save is replaced once, with
/// both steps or neither.
/// A Collection launch only ever reads and writes the game's Collection save (<see cref="CollectionSaveName"/>): for DS3 that
/// is the me3 savefile (BonfireCollection.sl2 by default), never DS30000.sl2, which is Classic's alone. The rule is on the
/// step itself, so it holds when the step is built bare (2026-10-30: a launcher start wrote into DS30000.sl2 slot 2).
/// </summary>
public sealed class SaveWriteStep : IPreLaunchStep
{
    public const int DefaultKeepSaveBackups = 20;

    readonly CharacterStore _store;
    readonly Lazy<Migrator> _migrator;

    public SaveWriteStep(CharacterStore? store = null, Migrator? migrator = null)
    {
        _store = store ?? new CharacterStore();
        _migrator = new Lazy<Migrator>(() => migrator ?? new Migrator());
    }

    public string Name => "Save sync";

    public CharacterStore Store => _store;

    /// <summary>Save backups kept per game (oldest deleted first).</summary>
    public int KeepSaveBackups { get; init; } = DefaultKeepSaveBackups;

    /// <summary>Ask the writer to make the slot the one the title screen's Continue loads (the auto-boot relies on it).</summary>
    public bool MakeLastPlayed { get; init; } = true;

    /// <summary>
    /// Refuse the launch when the writer cannot make the shared character's slot the one Continue loads. The auto-boot
    /// presses Continue on the title screen, so without that mark it could load another character from the same save
    /// (DSR's ACHILLES in slot 2, DS2's 'test'). Off (default): written without the mark, as before. The launcher turns
    /// it on while the auto-boot is on.
    /// </summary>
    public bool RequireLastPlayed { get; set; }

    /// <summary>
    /// Warp preload (docs/research/warp-preload.md): the bonfire the next launch goes to, found when the step runs (off the UI thread; the DS2 lookup opens the game's archive, ~0.8 s the first time).
    /// The slot is written standing at its spawn point, so the game's first load lands there and the boot needs no warp.
    /// Null (default): the save's position is left as it is. A writer that cannot place it writes without it
    /// (<see cref="SaveWriteReport.Spawn"/> stays null) and the boot warps in the game as before. The launcher sets it per launch.
    /// </summary>
    public Func<Core.Launch.BonfireSpawn?>? Spawn { get; set; }

    /// <summary>The writer for a game (allowMods = false for the vanilla DS3 save DS30000.sl2). Tests replace it.</summary>
    public Func<Game, bool, ISaveWriter> WriterFactory { get; init; } = DefaultWriter;

    /// <summary>Whether the game is running now (its save must not be replaced under it). Tests replace it.</summary>
    public Func<Game, bool> IsGameRunning { get; init; } = IsRunning;

    public Func<DateTime> UtcNow { get; init; } = () => DateTime.UtcNow;

    /// <summary>
    /// Write a stale linked slot over even though it was played since the launcher last wrote or read it (souls, stats or
    /// items changed there): those changes are lost. Default false: the launch is refused and says what changed. Passed to
    /// <see cref="MigrationOptions.DiscardUnsyncedTargetChanges"/>. For a UI "write over it anyway" after the player saw
    /// the refusal; never set it by default.
    /// </summary>
    public bool DiscardUnsyncedChanges { get; init; }

    /// <summary>The one-character flow (null: the earlier behaviour, see <see cref="OneCharacterOptions"/>).</summary>
    public OneCharacterOptions? OneCharacter { get; init; }

    /// <summary>Do everything up to the replace (provision, plan, write and check temp files), then stop: the save,
    /// character.json and the sync records are left as they are. For a preview and for <c>dsc character sync</c>.</summary>
    public bool DryRun { get; init; }

    /// <summary>
    /// Tests only, never set by the launcher or dsc: lets the master be written over a character of a game it has no link
    /// in (the pre-2026-10-30 rule several save-sync tests use to get the master into a second game). Without it the step
    /// refuses: the master goes only into its own linked slot, a slot the launcher created for it, or the slot it is
    /// imported from.
    /// </summary>
    public bool WriteOverOtherCharactersForTests { get; init; }

    /// <summary>
    /// The only save file name a Collection launch may read or write for a game, or null when any name is allowed. Default
    /// <see cref="DefaultCollectionSaveName"/>: DS3 = <see cref="Me3Options.DefaultSavefile"/> (BonfireCollection.sl2, the
    /// save me3 makes DS3 Cross Mode play), DSR and DS2 = null. A launcher with settings passes
    /// <see cref="CollectionSaveNameFrom"/> so a Ds3Savefile in launcher.json is honoured. A save of another name, DS30000.sl2
    /// above all (Classic's save), is refused before it is opened (<see cref="CollectionSave.Problem"/>).
    /// </summary>
    public Func<Game, string?> CollectionSaveName { get; init; } = DefaultCollectionSaveName;

    /// <summary>The Collection save name without settings: the me3 default for DS3, any name for DSR and DS2.</summary>
    public static string? DefaultCollectionSaveName(Game game) => game == Game.Ds3 ? Me3Options.DefaultSavefile : null;

    /// <summary>The Collection save name from launcher.json: DS3 = <c>settings.Me3Options().Savefile</c> (Ds3Savefile, else the
    /// me3 default), the same name the me3 profile is written with; DSR and DS2 = null.</summary>
    public static Func<Game, string?> CollectionSaveNameFrom(LauncherSettings settings) =>
        game => game == Game.Ds3 ? settings.Me3Options().Savefile : null;

    /// <summary>
    /// Whether Classic's files are in place for a game (a Classic session not switched back: the launcher closed while it
    /// ran, or the switch back failed). The file at the save path is then Classic's save, not the Collection's, and this
    /// step neither writes it nor catches its read-back up from it. Null (default): the <see cref="Classic.ProfileSwitch"/>
    /// state under &lt;launcher folder&gt;\profiles (<see cref="Classic.ProfileSwitch.NeedsSwitchBack"/>), so a bare step
    /// and <c>dsc character sync</c> are guarded too. A state that cannot be read counts as in place.
    /// </summary>
    public Func<Game, bool>? ClassicInPlace { get; init; }

    /// <summary>How often a pending read-back of another game (its post-exit read-back did not run) is tried again when its
    /// save is locked (a cloud sync flushing it), and how long between tries. Still locked: the launch is refused, so that
    /// game's progress is not left behind a master that moves on.</summary>
    public int CatchUpRetries { get; init; } = 3;
    public TimeSpan CatchUpRetryDelay { get; init; } = TimeSpan.FromMilliseconds(500);

    /// <summary>Why Classic's files may be in place for <paramref name="game"/>, or null when the Collection's are.</summary>
    internal static string? ClassicProblem(Func<Game, bool>? classicInPlace, string launcherDirectory, Game game)
    {
        string gs = GameInfo.Of(game).Short;
        try
        {
            bool inPlace = classicInPlace?.Invoke(game)
                ?? new Classic.ProfileSwitch(Path.Combine(launcherDirectory, "profiles"), _ => false).NeedsSwitchBack(game);
            return inPlace
                ? $"{gs}'s Classic files are in place (a Classic session was not switched back), so the {gs} save there is Classic's now, not the Collection's; " +
                  $"the launcher puts the Collection's back when it starts, or before the next {gs} Collection launch"
                : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or JsonException or NotSupportedException)
        { return $"{gs}'s Classic/Collection switch state cannot be read ({ex.Message}), so the {gs} save there may be Classic's"; }
    }

    /// <summary>What the last run did, in full (the step's message is one line).</summary>
    public SaveWriteReport? LastReport { get; private set; }

    public Task<StepResult> RunAsync(LaunchRequest request, CancellationToken cancel) =>
        Task.Run(() =>
        {
            var report = new SaveWriteReport { Game = request.Game };
            StepResult r;
            // The store's gate: a read-back still running after a game exited must not save its master over this one.
            try { using (_store.Exclusive()) r = RunAndClean(request, report, cancel); }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                // Run cleans up its temp file itself; reaching here means nothing was replaced.
                report.Problems.Add($"{ex.GetType().Name}: {ex.Message}");
                r = StepResult.Abort($"save sync failed, {GameInfo.Of(request.Game).Short} save left as it was: {ex.Message}");
            }
            report.Ok = r.Ok;
            report.Message = r.Message;
            LastReport = report;
            return r;
        }, cancel);

    StepResult Abort(SaveWriteReport rep, string why)
    {
        rep.Problems.Add(why);
        return StepResult.Abort($"{why}. The {GameInfo.Of(rep.Game).Short} save was not changed.");
    }

    /// <summary>Like <see cref="Abort"/>, the details for the log, with a short plain sentence for the player's screen.</summary>
    StepResult AbortPlain(SaveWriteReport rep, string why, string shown)
    {
        rep.Problems.Add(why);
        return StepResult.Abort($"{why}. The {GameInfo.Of(rep.Game).Short} save was not changed.") with { Shown = shown };
    }

    /// <summary>The screen's words when a slot changed in a way that cannot be matched up with the shared character.</summary>
    static string SlotChangedText(Game game) =>
        $"Your character in {GameInfo.Of(game).Name} changed in a way the launcher could not match up safely, so Travel stopped before changing anything. The details are in the launcher log.";

    StepResult RunAndClean(LaunchRequest request, SaveWriteReport rep, CancellationToken cancel)
    {
        try { return Run(request, rep, cancel); }
        finally
        {
            if (rep.ProvisionedPath is { } p && File.Exists(p)) { try { File.Delete(p); } catch (IOException) { } }
        }
    }

    StepResult Run(LaunchRequest request, SaveWriteReport rep, CancellationToken cancel)
    {
        var game = request.Game;
        string gs = GameInfo.Of(game).Short;
        var notes = rep.Notes;

        // ---- the master and what the launcher last did in this game
        LauncherCharacter? master;
        try { master = _store.Load(); }
        catch (Exception ex) when (ex is InvalidDataException or JsonException or IOException or UnauthorizedAccessException)
        { return Abort(rep, $"{_store.Path} cannot be read ({ex.Message}); fix or restore it from {_store.BackupDirectory}"); }

        // ---- a write that a crash or a power cut cut short (between the save's replace and the records): finish or undo it
        var interrupted = new HashSet<Game>();
        foreach (var g in ItemCatalog.AllGames)
        {
            if (!File.Exists(PendingSaveWrite.PathFor(_store.Directory, g))) continue;
            if (DryRun)
            {
                if (g == game) return Abort(rep, $"an earlier {gs} save write was cut short ({PendingSaveWrite.PathFor(_store.Directory, g)}); a real launch or sync finishes or undoes it first");
                interrupted.Add(g);
                continue;
            }
            // Never under a running game, nor over Classic's save in place (it may hold the same bytes as the write).
            string? left = IsGameRunning(g) ? $"an earlier {GameInfo.Of(g).Short} save write was cut short; it is finished or undone once {GameInfo.Of(g).Name} is closed"
                : ClassicProblem(ClassicInPlace, _store.Directory, g) is { } cl ? $"an earlier {GameInfo.Of(g).Short} save write was cut short; it is finished or undone once the Collection's files are back ({cl})"
                : PendingSaveWrite.Recover(_store, g, master, notes);
            if (left == null) continue;
            if (g == game) return Abort(rep, left);
            notes.Add($"WARNING: {left}");
            rep.Warnings.Add(left);
            interrupted.Add(g);
        }
        try { master = _store.Load(); }
        catch (Exception ex) when (ex is InvalidDataException or JsonException or IOException or UnauthorizedAccessException)
        { return Abort(rep, $"{_store.Path} cannot be read ({ex.Message}); fix or restore it from {_store.BackupDirectory}"); }

        var record = SaveSyncRecord.Load(_store.Directory, game, notes);
        // A record that exists but cannot be read (damaged by a power cut, edited): the souls guard and the launcher-copy mark
        // need what it said. The newest copy kept with a save backup stands in where it still describes the link; a stale link
        // it does not describe is refused below rather than written over blind.
        bool recordUnreadable = record == null && File.Exists(SaveSyncRecord.PathFor(_store.Directory, game));
        var link = master?.Links.GetValueOrDefault(game);
        var lastKnown = recordUnreadable && master != null ? SaveSyncRecord.LastKnown(_store.Directory, game, master.Name) : null;
        if (lastKnown != null) notes.Add($"the {gs} sync record's newest copy kept with a save backup is used for its checks (revision {lastKnown.MasterRevision}, slot {Menu(game, lastKnown.Slot)})");
        var known = record ?? lastKnown;

        var one = OneCharacter;
        string? savePath = request.SavePath ?? record?.SavePath;
        int? slot = link?.Slot ?? request.Slot;
        bool provision = false;
        if (one != null)
        {
            string home = GameInfo.Of(one.HomeGame).Short;
            if (master == null)
                return game == one.HomeGame
                    ? StepResult.Done($"no character yet: {gs} starts with its own save. Create your character in {gs}, then choose it in the launcher")
                    : Abort(rep, $"there is no character yet: create it in {home} first and choose it in the launcher; {gs} then gets its copy by itself");
            if (link == null)
            {
                // Michael never picks a slot here: whatever the UI has selected is a character of that save, not the master.
                if (request.Slot is int sel) notes.Add($"{gs} slot {Menu(game, sel)} selected in the launcher is not used: the master gets its own {gs} slot");
                slot = null;
                provision = true;
            }
            else if (request.Slot is int sel && sel != link.Slot)
                notes.Add($"{gs} slot {Menu(game, sel)} selected in the launcher is not used: the master is in slot {Menu(game, link.Slot)}");
            if (savePath == null && one.FindSave?.Invoke(game) is { } found)
            {
                savePath = found;
                notes.Add($"{gs} save found at {found}");
            }
            if (savePath == null)
                return Abort(rep, $"no {gs} save file is known: start {gs} once to its title screen so that it makes its save file, then set the save in Settings");
        }
        else if (savePath == null || slot == null)
        {
            if (master == null) return StepResult.Done("no character loaded and no master character yet: nothing to write");
            return Abort(rep, $"'{master.Name}' is not in {gs} yet and no save slot is chosen for {gs}: pick the save and a character slot to write over in the inventory or Settings");
        }
        savePath = Path.GetFullPath(savePath);
        rep.SavePath = savePath;
        rep.Slot = slot ?? -1;
        // The Collection's save only (DS3: the me3 savefile), checked before the save is opened: DS30000.sl2 is Classic's.
        // Whatever the request's Mode says: this step is the Collection's save sync (it never runs in Classic), and a
        // request marked Classic must not carry a bare step past the rule.
        if (CollectionSave.Problem(game, savePath, CollectionSaveName) is { } wrongSave)
            return Abort(rep, link != null && record != null && !SamePath(record.SavePath, savePath)
                ? $"{wrongSave}; the master character is linked to {record.SavePath}"
                : wrongSave);
        // Linked to a save the Collection may not use (the 2026-10-30 incident left the master linked to DS30000.sl2): "select
        // that save again" would send Michael to a file the rule above refuses. The way out is choosing the character again.
        if (link != null && record != null && !SamePath(record.SavePath, savePath)
            && CollectionSave.Problem(game, record.SavePath, CollectionSaveName) != null)
            return Abort(rep, $"the master character '{master!.Name}' is linked to {record.SavePath}, {CollectionSave.WhatItIs(game, record.SavePath)}, " +
                $"so it is never synced there again; to play from {savePath}, choose your character again from that save in the launcher " +
                $"(dsc character create \"{savePath}\" --slot N --replace; the current character is kept as a backup). Nothing is read from or written to {Path.GetFileName(record.SavePath)}");
        if (one == null && link != null && request.Slot is int asked && asked != link.Slot)
            return Abort(rep, $"the master character is linked to {gs} slot {Menu(game, link.Slot)}, but slot {Menu(game, asked)} is selected; select slot {Menu(game, link.Slot)} (writing another slot would leave the progress in slot {Menu(game, link.Slot)} behind)");
        if (link != null && record != null && !SamePath(record.SavePath, savePath))
            return Abort(rep, $"the master character is linked to {record.SavePath}, not {savePath}; select that save again");
        // Classic's save in place (a Classic session not switched back): writing would put the master into Classic's save,
        // which goes online with no guard, and the switch back would keep it there as "Classic progress".
        if (ClassicProblem(ClassicInPlace, _store.Directory, game) is { } classicIn)
            return Abort(rep, $"{classicIn}. Nothing is written into {Path.GetFileName(savePath)}");
        // One game at a time: a game still running would read back after this write and leave this game's slot stale.
        if (ItemCatalog.AllGames.Where(IsGameRunning).Select(g => (Game?)g).FirstOrDefault() is Game running)
            return Abort(rep, $"{GameInfo.Of(running).Name} is running; quit it first (one game at a time keeps the shared character consistent)");
        if (!File.Exists(savePath)) return Abort(rep, $"{savePath} does not exist");

        // ---- read the save (and make sure nothing holds it open)
        byte[] original;
        try
        {
            using (new FileStream(savePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
            original = File.ReadAllBytes(savePath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { return Abort(rep, $"{savePath} is in use or cannot be opened ({ex.Message})"); }
        string sha0 = Sha(original);
        IReadOnlyList<GameCharacter> before;
        try { before = MigrationSaves.Read(game, savePath); }
        catch (Exception ex) when (SaveSyncIo.IsReadFailure(ex)) { return Abort(rep, $"{savePath} cannot be read as a {gs} save ({ex.Message})"); }
        if (Sha(File.ReadAllBytes(savePath)) != sha0) return Abort(rep, $"{savePath} changed while it was being read");
        var current = slot is int sl0 ? before.SingleOrDefault(c => c.Slot == sl0) : null;
        // A launcher-made copy (provisioned, never Michael's own) deleted in game: make a new one rather than stop.
        if (one != null && current == null && link != null && master != null && one.ReprovisionDeletedCopies && game != one.HomeGame
            && known is { Provisioned: true } && known.Slot == link.Slot && SamePath(known.SavePath, savePath))
        {
            notes.Add($"the launcher's {gs} copy in slot {Menu(game, link.Slot)} is gone (deleted in game?): a new {gs} copy is made");
            master = master.Clone();
            master.Links.Remove(game);
            link = null;
            slot = null;
            provision = true;
        }

        // ---- the one-character flow: create the master's slot first (into a temp file next to the save)
        string sourcePath = savePath;
        bool provisioned = false;
        string? templateId = null;
        if (provision)
        {
            var p = one!.Provisioner;
            if (!p.Supports(game))
                return Abort(rep, $"'{master!.Name}' has no {gs} copy yet, and this launcher cannot create a {gs} character (no slot provisioner for {gs} is connected)");
            string provTmp = savePath + ".dsc-provisioning";
            rep.ProvisionedPath = provTmp;
            if (File.Exists(provTmp)) File.Delete(provTmp);
            string? cls = master!.Links.GetValueOrDefault(one.HomeGame)?.ClassName;
            var pr = p.Provision(new ProvisionRequest(game, savePath, provTmp, master.Name, cls));
            rep.ProvisionChecks.AddRange(pr.Checks);
            rep.Warnings.AddRange(pr.Warnings);
            rep.ProvisionQuestion = pr.Question;
            if (!pr.Ok)
                return Abort(rep, $"a {gs} slot for '{master.Name}' could not be created: {JoinProblems(pr.Problems.Take(4))}");
            if (Sha(File.ReadAllBytes(savePath)) != sha0)
            {
                // The save is no longer what was read: do not say it was left as it was. Keep the bytes as read (the
                // provisioner, or another program, changed it; which one is not known, so it is not put back blindly).
                string why = $"{savePath} changed while the slot was being created (the provisioner must never write its input)";
                rep.Problems.Add(why);
                string kept;
                try { kept = SaveBackups.Create(SaveBackups.DirectoryFor(_store.Directory, game), savePath, original, UtcNow(), KeepSaveBackups); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { kept = ""; rep.Problems.Add($"the save as it was could not be kept: {ex.Message}"); }
                return StepResult.Abort(kept.Length > 0
                    ? $"{why}. The {gs} save as it was before is kept as {kept}: compare, and copy it back over {savePath} if the change is not the game's. Launch aborted."
                    : $"{why}, and the save as it was could not be kept. Launch aborted.");
            }
            var pchecks = ProvisionChecks.Verify(game, savePath, provTmp, pr, before, out var afterProvision);
            rep.Checks.AddRange(pchecks.Select(c => "provision: " + c));
            if (pchecks.Any(c => !c.Pass) || afterProvision == null)
            {
                string kept = File.Exists(provTmp) ? SaveBackups.KeepRejected(_store.Directory, game, provTmp, UtcNow()) : "(no file)";
                return Abort(rep, $"the created {gs} slot failed a check ({pchecks.FirstOrDefault(c => !c.Pass)?.ToString() ?? "unreadable"}); kept for inspection as {kept}");
            }
            slot = pr.Slot;
            rep.Slot = pr.Slot;
            before = afterProvision;
            current = before.Single(c => c.Slot == pr.Slot);
            sourcePath = provTmp;
            provisioned = true;
            templateId = pr.TemplateId;
            rep.Provisioned = true;
            notes.Add($"created a {gs} slot for '{master.Name}': slot {Menu(game, pr.Slot)}{(pr.TemplateId != null ? $" from {pr.TemplateId}" : "")}");
        }

        if (slot == null) return Abort(rep, $"no {gs} slot to write");
        if (current == null) return Abort(rep, $"{gs} slot {Menu(game, slot.Value)} of {savePath} holds no character (the writers write over an existing character, they never create one)");
        // Never write the master over a character it did not come from (2026-10-30: a launcher start on Michael's PC wrote
        // the master ACHILLES, imported from his DS2 save, over his DS3 character "MP" because DS3 slot 2 was selected).
        // The master may only be written into its own linked slot, a slot the launcher created for it, or the slot it is
        // imported from right now (master == null: a round trip of that same character).
        if (master != null && link == null && !provisioned && !WriteOverOtherCharactersForTests)
            return Abort(rep, $"{gs} slot {Menu(game, slot.Value)} of {savePath} holds '{current.Name}', which is not the master character '{master.Name}' " +
                $"and was not made by the launcher: the launcher never writes the master over another character. Nothing was written");
        if (master != null && link != null && !SameCharacter(master.Name, current.Name))
            return Abort(rep, $"{gs} slot {Menu(game, slot.Value)} of {savePath} holds '{current.Name}', not the master character '{master.Name}' (another save or a recreated character?); select the save the master was written to");
        cancel.ThrowIfCancellationRequested();

        var m = _migrator.Value;
        // ---- 1. read back what was played in the linked slot, or import a first character
        bool loadoutApplies;
        if (master == null)
        {
            string? cls = MigrationSaves.StartingClass(game, sourcePath, slot.Value);
            if (cls == null) return Abort(rep, $"the starting class of {gs} slot {Menu(game, slot.Value)} cannot be read, so it cannot become the master character");
            try { master = m.Import(current, game, cls); }
            catch (MigrationRefusedException ex) { return Abort(rep, $"{gs} slot {Menu(game, slot.Value)} cannot become the master character: {ex.Message}"); }
            notes.Add($"no master character yet: '{master.Name}' ({gs} slot {Menu(game, slot.Value)}) became the master");
            rep.Imported = true;
            loadoutApplies = true;
        }
        else if (link != null)
        {
            if (link.AtRevision == master.Revision)
            {
                var rb = m.ReadBackDetailed(master, game, current);
                if (rb.Problems.Count > 0) return Abort(rep, $"read-back of {gs} slot {Menu(game, slot.Value)} refused: {string.Join("; ", rb.Problems)}");
                master = rb.Character;
                rep.ReadBackChanged = rb.Changed;
                notes.Add(rb.Changed ? $"read back {gs} slot {Menu(game, slot.Value)}: {string.Join("; ", rb.Notes)}" : $"read back {gs} slot {Menu(game, slot.Value)}: no changes");
            }
            else
            {
                // Migrator.Plan refuses a stale slot whose stats or items changed since the launcher last wrote or read it,
                // but it does not compare souls (GameLink keeps no souls), so souls gained there outside the launcher would
                // be written over silently (observed before this check:
                // SaveSyncVerifyTests.Souls_gained_on_a_stale_slot_outside_the_launcher_are_not_silently_written_over).
                bool describesLink = known is { SlotSouls: long } && known.Slot == slot.Value && SamePath(known.SavePath, savePath)
                    && known.MasterRevision == link.AtRevision;
                // The record exists but cannot be read, and no kept copy describes this link: what the launcher left in the
                // slot is unknown, so souls gained there could not be told from the launcher's. Refused, not written over blind.
                if (!DiscardUnsyncedChanges && recordUnreadable && !describesLink)
                    return Abort(rep, $"{SaveSyncRecord.PathFor(_store.Directory, game)} cannot be read, so it cannot be checked whether {gs} slot {Menu(game, slot.Value)} " +
                        $"was played since the launcher last wrote it, and the master has changed in another game since (the slot cannot be read back): " +
                        $"writing it could lose what was played there. Restore that file from a backup's .state folder under {Path.Combine(_store.Directory, "backups")}, " +
                        $"or choose to write over the slot anyway");
                if (!DiscardUnsyncedChanges && describesLink && current.Souls != known!.SlotSouls)
                    return Abort(rep, $"{gs} slot {Menu(game, slot.Value)} holds {current.Souls} souls but the launcher left {known.SlotSouls} there, and the master has changed in another game since, so the slot cannot be read back: writing it would lose those souls (it was played outside the launcher?)");
                notes.Add($"{gs} slot {Menu(game, slot.Value)} was written at revision {link.AtRevision}; the master is at {master.Revision} (it changed in another game since), so it is written over, not read back");
                // Items that changed in the slot since it was written (played outside the launcher, or a read-back that never
                // ran) are folded into the master first, as changes against what was written, so writing over the slot loses
                // nothing (Michael, 2026-12-03: DS2 slot 6 had "changed" and Travel stopped with Migrator's text on screen).
                if (!DiscardUnsyncedChanges)
                {
                    int at = link.AtRevision;
                    var rc = m.ReconcileStaleItems(master, game, current);
                    if (rc.Problems.Count > 0)
                        return AbortPlain(rep, $"{gs} slot {Menu(game, slot.Value)} changed since the launcher last wrote it and cannot be matched up: {string.Join("; ", rc.Problems)}",
                            SlotChangedText(game));
                    if (rc.Changed)
                    {
                        master = rc.Character;
                        rep.ReadBackChanged = true;
                        notes.Add($"{gs} slot {Menu(game, slot.Value)} changed since it was written at revision {at}: folded into the master first ({string.Join("; ", rc.Notes)})");
                    }
                }
            }
            loadoutApplies = true;
        }
        else
        {
            notes.Add(provisioned
                ? $"the master is written into the new {gs} slot {Menu(game, slot.Value)} (the template's own gear goes to the {gs} vault)"
                : $"the master is not in {gs} yet: it is written over '{current.Name}' in slot {Menu(game, slot.Value)} (that character's shared gear goes to the {gs} vault)");
            loadoutApplies = false;
        }

        // ---- other games whose read-back after play did not run (launcher closed while a game ran)
        var caughtUp = new List<SaveSyncRecord>();
        foreach (var other in ItemCatalog.AllGames.Where(g => g != game))
        {
            var orec = SaveSyncRecord.Load(_store.Directory, other, notes);
            if (orec is not { ReadBackPending: true } || !master.Links.ContainsKey(other) || interrupted.Contains(other)) continue;
            string os = GameInfo.Of(other).Short;
            if (CollectionSave.Problem(other, orec.SavePath, CollectionSaveName) is { } wrongOther)
            {
                notes.Add($"WARNING: {os} was not read back after play: {wrongOther}");
                rep.Warnings.Add(wrongOther);
                continue;
            }
            // A pending read-back left behind now would be stale once this launch moves the master on (Migrator refuses a
            // stale read-back for good), so a cause that goes away by itself refuses the launch instead of becoming a warning.
            if (ClassicProblem(ClassicInPlace, _store.Directory, other) is { } classicOther)
                return Abort(rep, $"{os}'s last Collection session is not read back yet, and {classicOther}. Start {gs} again once the Collection's {os} files are back, so that progress reaches your character first");
            var res = ReadBackStep.ReadBackCore(m, master, other, orec.SavePath, CatchUpRetries, CatchUpRetryDelay);
            if (res.Problem != null && res.Transient)
                return Abort(rep, $"{os}'s last session is not read back yet and its save cannot be read now ({res.Problem}); starting {gs} now would leave that progress behind. " +
                    "Try again in a moment (a cloud sync such as OneDrive may be holding the save)");
            if (res.Problem != null) { notes.Add($"WARNING: {os} was not read back after play ({res.Problem}); its progress stays in its save"); rep.Warnings.Add(res.Problem); continue; }
            master = res.Character!;
            caughtUp.Add(orec with { ReadBackPending = false, LastReadUtc = UtcNow(), LastReadSha256 = res.Sha256, SlotSouls = res.SlotSouls, MasterRevision = res.Character!.Revision });
            notes.Add($"read back {GameInfo.Of(other).Short} (missed after its last session): {(res.Report!.Changed ? string.Join("; ", res.Report.Notes) : "no changes")}");
        }

        // ---- 2. the edited loadout
        Loadout? edited = null;
        if (request.Loadout != null)
        {
            if (loadoutApplies && request.Slot == slot.Value && request.SavePath != null && SamePath(request.SavePath, savePath))
            {
                master = master.Clone();
                int changed = LoadoutMapper.Apply(master, game, current, request.Loadout, notes);
                edited = request.Loadout;
                notes.Add(changed == 0 ? "loadout: as in the save" : $"loadout: {changed} slot(s) changed in the inventory screen");
            }
            else notes.Add("the loadout shown belongs to the character being written over, not to the master: the master's own loadout is written");
        }

        // ---- 3. plan
        bool allowMods = !(game == Game.Ds3 && string.Equals(Path.GetFileName(savePath), "DS30000.sl2", StringComparison.OrdinalIgnoreCase));
        var options = new MigrationOptions
        {
            TargetClass = MigrationSaves.StartingClass(game, sourcePath, slot.Value),
            AllowModItems = allowMods,
            MakeLastPlayed = MakeLastPlayed,
            DiscardUnsyncedTargetChanges = DiscardUnsyncedChanges,
        };
        var existing = edited != null ? current with { Equipped = edited } : current;
        var (plan, report) = m.Plan(master, game, slot.Value, existing, options);
        rep.Lossy.AddRange(report.Lossy.Select(l => l.ToString()));
        rep.NeedsInGameCheck.AddRange(report.NeedsInGameCheck);
        if (!report.Ok || report.Committed == null)
        {
            string why = $"plan for {gs} slot {Menu(game, slot.Value)} refused: {string.Join("; ", report.Problems)}";
            // A slot that changed since the launcher wrote it: plain words on the screen, Migrator's details in the log.
            return report.Problems.Any(p => p.Contains("changed since the launcher last wrote or read it")) ? AbortPlain(rep, why, SlotChangedText(game)) : Abort(rep, why);
        }
        // Human/Hollow (Embered in DS3) carried from the game played last, written with the rest (docs/hollowing.md).
        plan = HumanityTravel.Apply(plan, sourcePath, current, _store.Directory, caughtUp, UtcNow(), notes);
        // Warp preload: the slot stands at the trip's bonfire already, so the boot needs no warp (docs/research/warp-preload.md).
        if (Spawn?.Invoke() is { } spawn && spawn.Game == game) plan = plan with { Spawn = spawn };
        cancel.ThrowIfCancellationRequested();

        // ---- 4. back up, write a temp file, check it
        string backupDir = SaveBackups.DirectoryFor(_store.Directory, game);
        string backup = "";
        if (!DryRun)
        {
            try { backup = SaveBackups.Create(backupDir, savePath, original, UtcNow(), KeepSaveBackups, _store.Directory, $"Before launching {GameInfo.Of(game).Name}"); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { return Abort(rep, $"the save could not be backed up to {backupDir} ({ex.Message}), so it is not written"); }
            rep.BackupPath = backup;
        }

        string tmp = savePath + ".dsc-writing";
        try
        {
            var writer = WriterFactory(game, allowMods);
            var wr = WriteTemp(writer, sourcePath, tmp, plan, rep);
            if (!wr.Ok && plan.MakeLastPlayed && wr.Problems.Any(p => p.StartsWith("MakeLastPlayed", StringComparison.Ordinal)))
            {
                rep.LastPlayed = LastPlayedStatus.Refused;
                rep.LastPlayedDetail = wr.Problems.First(p => p.StartsWith("MakeLastPlayed", StringComparison.Ordinal));
                if (RequireLastPlayed)
                    return Abort(rep, $"{GameInfo.Of(game).Name}'s title screen could not be set to continue the shared character (slot {Menu(game, slot.Value)}): " +
                        $"{rep.LastPlayedDetail}. The auto-boot presses Continue, which could load another character, so the trip stopped and {Path.GetFileName(savePath)} was not changed. " +
                        "Turn off Settings > Skip logos and title screen in game to choose the character yourself.");
                notes.Add($"the {gs} writer refused to mark slot {Menu(game, slot.Value)} as last played; written without it (the title screen's Continue may load another slot)");
                plan = plan with { MakeLastPlayed = false };
                wr = WriteTemp(writer, sourcePath, tmp, plan, rep);
            }
            // A spawn the writer cannot place (its position section not recognised) is not worth the trip: written without it,
            // and the boot warps in the game as before.
            if (!wr.Ok && plan.Spawn != null && wr.Problems.Any(p => p.StartsWith("Spawn:", StringComparison.Ordinal)))
            {
                notes.Add($"warp preload not written ({wr.Problems.First(p => p.StartsWith("Spawn:", StringComparison.Ordinal))}); the boot warps in the game");
                plan = plan with { Spawn = null };
                wr = WriteTemp(writer, sourcePath, tmp, plan, rep);
            }
            if (!wr.Ok)
                return Abort(rep, $"the {gs} writer refused: {string.Join("; ", wr.Problems.Take(4))}{(wr.Problems.Count > 4 ? $"; {wr.Problems.Count - 4} more" : "")}");
            // Items the writer left out (DS2: not in the Collection's DS2) stay on the master, in this game's vault.
            if (Migrator.VaultNotWritten(report, wr) is { Count: > 0 } refused)
            {
                rep.Lossy.AddRange(refused.Select(v => $"vault [{v.Key}]: {v.Reason}; kept on the master"));
                notes.Add($"{refused.Count} item(s) the {gs} writer refused wait in the {gs} vault");
            }
            if (plan.MakeLastPlayed)
            {
                rep.LastPlayed = game == Game.Ds3 ? LastPlayedStatus.Set : LastPlayedStatus.SetUnconfirmed;
                rep.LastPlayedDetail = game == Game.Ds3 ? "USER_DATA010 +0xFE8 (one source, write-ds3.md)"
                    : wr.Warnings.FirstOrDefault(w => w.StartsWith("MakeLastPlayed", StringComparison.Ordinal)) ?? "location not confirmed in game";
            }
            else if (rep.LastPlayed == LastPlayedStatus.NotRequested) rep.LastPlayedDetail = "not requested";

            var checks = SaveVerifier.Verify(game, sourcePath, tmp, plan, wr, before);
            rep.Checks.AddRange(checks.Select(c => c.ToString()));
            if (checks.FirstOrDefault(c => !c.Pass) is { } failed)
            {
                string kept = SaveBackups.KeepRejected(_store.Directory, game, tmp, UtcNow());
                return Abort(rep, $"the written file failed a check ({failed}); kept for inspection as {kept}");
            }
            if (DryRun)
            {
                rep.DryRun = true;
                return StepResult.Done($"dry run: would write '{report.Committed.Name}' into {gs} slot {Menu(game, slot.Value)} of {Path.GetFileName(savePath)}" +
                    $"{(provisioned ? " (a new slot)" : "")} ({report.Written.Count} item(s) written, {report.Vaulted.Count} in the {gs} vault, {report.Lossy.Count} lossy step(s)); every check passed; nothing was changed");
            }

            // ---- 5. replace the save atomically, then commit the master
            if (Sha(File.ReadAllBytes(savePath)) != sha0) return Abort(rep, $"{savePath} changed while the launcher was writing it (is the game or a cloud sync running?)");
            string shaNew = Sha(File.ReadAllBytes(tmp));
            var prov = known is { Provisioned: true } && known.Slot == slot.Value && SamePath(known.SavePath, savePath) ? known : null;
            var newRecord = new SaveSyncRecord
            {
                Game = game,
                SavePath = savePath,
                Slot = slot.Value,
                CharacterName = report.Committed.Name,
                MasterRevision = report.Committed.Revision,
                WrittenUtc = UtcNow(),
                OriginalSha256 = sha0,
                WrittenSha256 = shaNew,
                BackupPath = backup,
                LastPlayed = rep.LastPlayed,
                LastPlayedDetail = rep.LastPlayedDetail,
                ReadBackPending = true,
                SlotSouls = plan.Souls ?? current.Souls,
                Provisioned = provisioned || prov != null ? true : null,
                ProvisionedUtc = provisioned ? UtcNow() : prov?.ProvisionedUtc,
                TemplateId = provisioned ? templateId : prov?.TemplateId,
            };
            // The write's journal, on disk before the save changes: a crash or a power cut from the replace until the records
            // are saved leaves it, and the next run finishes the write (character.json saved) or undoes it (not saved), so a
            // replaced save never stays without the character.json and the sync record that describe it.
            var pending = new PendingSaveWrite
            {
                Game = game, SavePath = savePath, Slot = slot.Value, CharacterName = report.Committed.Name, OriginalSha256 = sha0, WrittenSha256 = shaNew,
                BackupPath = backup, CommittedSha256 = CharacterStore.ContentSha(report.Committed), StartedUtc = newRecord.WrittenUtc,
                Record = newRecord, CaughtUp = caughtUp,
            };
            try
            {
                SaveSyncIo.FlushFile(tmp);
                pending.Save(_store.Directory);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                PendingSaveWrite.Delete(_store.Directory, game);
                return Abort(rep, $"the write could not be made safe against a crash ({ex.Message}), so {savePath} is not replaced");
            }
            try { File.Move(tmp, savePath, overwrite: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                PendingSaveWrite.Delete(_store.Directory, game);
                return Abort(rep, $"{savePath} could not be replaced ({ex.Message})");
            }
            // The save is replaced from here on: a failure to read it back must undo the move, not reach RunAsync's catch,
            // whose message says the save was left as it was.
            string? readBackProblem;
            try { readBackProblem = Sha(File.ReadAllBytes(savePath)) == shaNew ? null : "it did not read back as written"; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { readBackProblem = $"it could not be read back ({ex.Message})"; }
            if (readBackProblem != null)
            {
                bool undone = SaveSyncIo.RestoreFrom(backup, savePath, sha0);
                if (undone) PendingSaveWrite.Delete(_store.Directory, game);
                rep.Problems.Add($"{savePath}: {readBackProblem}");
                return StepResult.Abort(undone
                    ? $"{savePath} was replaced but {readBackProblem}; put back from {backup}. Launch aborted."
                    : $"{savePath} was replaced but {readBackProblem}, and could NOT be put back: copy {backup} over {savePath} by hand. Launch aborted.");
            }

            // From here on the save is replaced: every failure must undo that or say so, whatever its type.
            try { rep.CharacterBackupPath = _store.Save(report.Committed); }
            catch (Exception ex)
            {
                bool undone = SaveSyncIo.RestoreFrom(backup, savePath, sha0);
                if (undone) PendingSaveWrite.Delete(_store.Directory, game);
                string undo = undone
                    ? "the save was put back from the backup"
                    : $"the save could NOT be put back: copy {backup} over {savePath} by hand";
                rep.Problems.Add($"character.json not saved: {ex.Message}");
                return StepResult.Abort($"{_store.Path} could not be saved ({ex.Message}); {undo}. Launch aborted.");
            }

            try
            {
                newRecord.Save(_store.Directory);
                foreach (var c in caughtUp) c.Save(_store.Directory);
                // Every file describes the write now: the journal goes (a failure to delete it only means the next run
                // finishes the write again, which saves the same records).
                try { PendingSaveWrite.Delete(_store.Directory, game); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _ = ex; }
            }
            catch (Exception ex)
            {
                // The journal stays: the next run saves these records again before it reads anything.
                rep.Warnings.Add($"sync record not saved: {ex.Message}");
                notes.Add($"WARNING: {SaveSyncRecord.PathFor(_store.Directory, game)} could not be written ({ex.Message}); the next launch writes it from the write's journal");
            }
            rep.Written = true;
            rep.Record = newRecord;
            rep.Spawn = plan.Spawn;
            if (plan.Spawn is { } written) notes.Add($"warp preload: slot {Menu(game, slot.Value)} stands at {written}");

            string lp = rep.LastPlayed switch
            {
                LastPlayedStatus.Set => "Continue loads it",
                LastPlayedStatus.SetUnconfirmed => "marked last played (location not confirmed in game)",
                LastPlayedStatus.Refused => "NOT marked last played (writer refused; Continue may load another slot)",
                _ => "last played left as it was",
            };
            return StepResult.Done($"{(provisioned ? $"created {gs} slot {Menu(game, slot.Value)} and " : "")}wrote '{report.Committed.Name}' into {gs} slot {Menu(game, slot.Value)} of {Path.GetFileName(savePath)} " +
                $"({report.Written.Count} item(s) written, {report.Vaulted.Count} in the {gs} vault, {report.Lossy.Count} lossy step(s)); {lp}; backup {Path.GetFileName(backup)}");
        }
        finally
        {
            if (File.Exists(tmp)) { try { File.Delete(tmp); } catch (IOException) { } }
        }
    }

    WriteResult WriteTemp(ISaveWriter writer, string savePath, string tmp, WritePlan plan, SaveWriteReport rep)
    {
        if (File.Exists(tmp)) File.Delete(tmp);
        var wr = writer.Write(savePath, tmp, plan);
        rep.WriterChecks.AddRange(wr.Checks);
        rep.Warnings.AddRange(wr.Warnings);
        rep.WriterProblems.AddRange(wr.Problems);
        if (!wr.Ok)
        {
            if (File.Exists(tmp + ".rejected")) SaveBackups.KeepRejected(_store.Directory, plan.Game, tmp + ".rejected", UtcNow());
            if (File.Exists(tmp)) File.Delete(tmp);
        }
        return wr;
    }

    // ---------------------------------------------------------------- helpers

    internal static int Menu(Game game, int slot) => SaveSlots.MenuPosition(game, slot);

    internal static bool SamePath(string a, string b) =>
        string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    /// <summary>The slot still holds the master: same name (the games cannot rename a character), or the name cut short by the writer.</summary>
    internal static bool SameCharacter(string masterName, string slotName) =>
        masterName == slotName || (slotName.Length > 0 && masterName.StartsWith(slotName, StringComparison.Ordinal));

    internal static string Sha(byte[] data) => Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();

    public static ISaveWriter DefaultWriter(Game game, bool allowMods) => game switch
    {
        Game.Dsr => new DsrSaveWriter(options: new DsrWriterOptions { AllowModIds = allowMods }),
        // A Collection boot loads the invcap loader: its bag holds the Collection's main-list cap.
        Game.Ds2 => new Ds2SaveWriter(options: new Ds2WriterOptions
        {
            AllowModIds = allowMods,
            MainListCapacity = allowMods ? Ds2WriterOptions.CollectionMainListCapacity : Ds2WriterOptions.VanillaMainListCapacity,
        }),
        _ => new Ds3SaveWriter(new Ds3ItemNames(refDirectory: Ds3ModTablesDirectory()), new Ds3WriterOptions { AllowModIds = allowMods }),
    };

    /// <summary>
    /// The data\ref folder that holds Michael's Bonfire Collection tables (ds2-weapon-rows.tsv). Ds3ItemNames looks for the
    /// first data\ref folder upwards, and this project's build output has one holding only paramdefs\, so without this the DS3
    /// writer would not know any mod row and refuse every Bonfire Collection item (observed in the tests).
    /// </summary>
    static string? Ds3ModTablesDirectory() =>
        DataFiles.FindUp(Path.Combine("data", "ref", "ds2-weapon-rows.tsv")) is { } f ? Path.GetDirectoryName(f) : null;

    /// <summary>Problems for one message: "; " between them, or a space after one that already ends a sentence (a question
    /// from the provisioner ends in '.' or '?'), so the message never reads "world.; ...".</summary>
    internal static string JoinProblems(IEnumerable<string> problems)
    {
        var sb = new System.Text.StringBuilder();
        foreach (var p in problems)
        {
            if (sb.Length > 0) sb.Append(sb[^1] is '.' or '?' or '!' ? " " : "; ");
            sb.Append(p);
        }
        return sb.ToString();
    }

    /// <summary>Whether the game's process is running.</summary>
    public static bool IsRunning(Game game)
    {
        return GameProcesses.IsRunning(game);
    }
}

/// <summary>
/// Which save file a Collection launch may touch. DS3 Cross Mode plays the me3 savefile (LauncherSettings.Ds3Savefile,
/// default BonfireCollection.sl2: me3 redirects every .sl2 DS3 opens to it), so DS30000.sl2 belongs to Classic alone, and the
/// save sync, the read-back and the character's creation refuse any DS3 file of another name (docs/research/mod-mount.md 9.3,
/// round5-results.md section 5 item 4; the 2026-10-30 06:08 write into DS30000.sl2 slot 2 on Michael's PC).
/// </summary>
public static class CollectionSave
{
    /// <summary>Why <paramref name="savePath"/> is not <paramref name="game"/>'s Collection save, or null when it is (or when
    /// <paramref name="nameOf"/> allows any name for the game). Only the path is looked at: nothing is opened.</summary>
    public static string? Problem(Game game, string savePath, Func<Game, string?> nameOf)
    {
        string? want = nameOf(game);
        if (want == null) return null;
        string gs = GameInfo.Of(game).Short;
        if (game == Game.Ds3 && Me3Launch.SavefileNameProblem(want) is { } badName)
            return $"the DS3 Collection save name is refused ({badName.TrimEnd('.')}); set Ds3Savefile back to BonfireCollection.sl2 (or remove it) in the launcher's settings file. No DS3 save is read or written until then";
        string name = Path.GetFileName(savePath);
        if (string.Equals(name, want, StringComparison.OrdinalIgnoreCase)) return null;
        string? dir = Path.GetDirectoryName(savePath);
        string right = dir != null ? Path.Combine(dir, want) : want;
        string there = dir == null ? "" : File.Exists(right) ? " (it is there)" : $" (it is not there yet. {HowToMake(game, dir, want)})";
        string what = $"{name} is {WhatItIs(game, savePath)}";
        string plays = game == Game.Ds3 ? $"DS3 Cross Mode plays {want} (the save me3 plays)" : $"the {gs} Collection plays {want}";
        return $"{plays}; {what} ({savePath}). Choose {right} as the {gs} save instead{there}";
    }

    /// <summary>
    /// How the player makes a missing Collection save (the launcher never makes it: polish audit, the message only said "put
    /// it there"). DS3: a copy of Classic's DS30000.sl2 from the same account folder, made by hand once, is what me3 itself
    /// would make; it is refused only when me3 would make it silently. Classic's file stays as it is; the copy starts with
    /// Classic's characters, and DS3 Cross Mode plays only the copy from then on.
    /// </summary>
    public static string HowToMake(Game game, string folder, string name) => game == Game.Ds3
        ? $"Make it once: quit DS3, then copy {Path.Combine(folder, SaveLocations.GameFileName(Game.Ds3))} (Classic's save) to {Path.Combine(folder, name)}. " +
          "Classic's save stays as it is; the copy starts with Classic's characters, and DS3 Cross Mode plays only the copy. " +
          "Then create the character in DS3 Cross Mode (New Game) or choose one of the copy's slots"
        : $"Start {GameInfo.Of(game).Short} once so it makes {name} in {folder}";

    /// <summary>What a save that <see cref="Problem"/> refuses is, for a message: "Classic's DS3 save, ..." for DS30000.sl2,
    /// else "not the &lt;game&gt; Collection save, ...".</summary>
    public static string WhatItIs(Game game, string savePath) =>
        game == Game.Ds3 && string.Equals(Path.GetFileName(savePath), SaveLocations.GameFileName(Game.Ds3), StringComparison.OrdinalIgnoreCase)
            ? "Classic's DS3 save, which the Collection never reads or writes"
            : $"not the {GameInfo.Of(game).Short} Collection save, so the Collection does not read or write it";
}

/// <summary>Whether the written slot is the one the title screen's Continue loads (the auto-boot presses Continue).</summary>
public enum LastPlayedStatus
{
    /// <summary>MakeLastPlayed was off.</summary>
    NotRequested,
    /// <summary>Written at a location with a source (DS3).</summary>
    Set,
    /// <summary>Written at an inferred location nobody has checked in game (DS2; DSR slot already last).</summary>
    SetUnconfirmed,
    /// <summary>The writer refused it (DSR slots 1-4 on Michael's file): Continue may load another slot.</summary>
    Refused,
}

/// <summary>Everything one <see cref="SaveWriteStep"/> run did, for the UI and for tests.</summary>
public sealed class SaveWriteReport
{
    public Game Game { get; init; }
    public bool Ok { get; set; }
    public bool Written { get; set; }
    public string Message { get; set; } = "";
    public string? SavePath { get; set; }
    public int Slot { get; set; }
    public bool Imported { get; set; }
    /// <summary>The one-character flow created this slot in this run (it held no character before).</summary>
    public bool Provisioned { get; set; }
    /// <summary>The run stopped before the replace (<see cref="SaveWriteStep.DryRun"/>).</summary>
    public bool DryRun { get; set; }
    /// <summary>The provisioned temp file (removed at the end of the run).</summary>
    public string? ProvisionedPath { get; set; }
    /// <summary>The provisioner's own checks.</summary>
    public List<string> ProvisionChecks { get; } = [];
    /// <summary>When the slot could not be created for a reason the player can resolve: what to ask (a template to confirm once,
    /// a slot to free, the game to start once). The launcher shows it; for ConfirmTemplate a Yes calls
    /// <c>OneCharacterService.ConfirmTemplate</c> and the launch is tried again.</summary>
    public ProvisionQuestion? ProvisionQuestion { get; set; }
    public bool ReadBackChanged { get; set; }
    public string? BackupPath { get; set; }
    public string? CharacterBackupPath { get; set; }
    public LastPlayedStatus LastPlayed { get; set; }
    public string? LastPlayedDetail { get; set; }
    /// <summary>The bonfire spawn written into the slot (warp preload), or null when none was asked for or it was not written.</summary>
    public Core.Launch.BonfireSpawn? Spawn { get; set; }
    public SaveSyncRecord? Record { get; set; }
    public List<string> Notes { get; } = [];
    public List<string> Lossy { get; } = [];
    public List<string> NeedsInGameCheck { get; } = [];
    public List<string> WriterChecks { get; } = [];
    public List<string> WriterProblems { get; } = [];
    public List<string> Warnings { get; } = [];
    public List<string> Checks { get; } = [];
    public List<string> Problems { get; } = [];
}

/// <summary>
/// What the launcher last wrote into one game's save: %LocalAppData%\DSCollection\sync-&lt;game&gt;.json. The read-back
/// after play uses its save path; the auto-boot reads <see cref="LastPlayed"/> to know whether Continue loads the slot.
/// </summary>
public sealed record SaveSyncRecord
{
    public const string FormatName = "dscollection-save-sync";
    public string Format { get; init; } = FormatName;
    public int FormatVersion { get; init; } = 1;
    public Game Game { get; init; }
    public string SavePath { get; init; } = "";
    /// <summary>The reader's slot number (DS3 0-9, DSR/DS2 1-10).</summary>
    public int Slot { get; init; }
    public string CharacterName { get; init; } = "";
    public int MasterRevision { get; init; }
    public DateTime WrittenUtc { get; init; }
    public string OriginalSha256 { get; init; } = "";
    public string WrittenSha256 { get; init; } = "";
    public string BackupPath { get; init; } = "";
    public LastPlayedStatus LastPlayed { get; init; }
    public string? LastPlayedDetail { get; init; }
    /// <summary>True from the write until the read-back after play ran.</summary>
    public bool ReadBackPending { get; init; }
    public DateTime? LastReadUtc { get; init; }
    public string? LastReadSha256 { get; init; }
    /// <summary>The souls the slot held after the launcher's last write or read-back (null in records from before this
    /// field). A stale slot whose souls differ was played outside the launcher; <see cref="SaveWriteStep"/> refuses it.</summary>
    public long? SlotSouls { get; init; }
    /// <summary>The slot was created by the launcher (the one-character flow): a launcher-managed copy, never the player's own
    /// character. Null in records from before this field.</summary>
    public bool? Provisioned { get; init; }
    public DateTime? ProvisionedUtc { get; init; }
    /// <summary>What the provisioner made the slot from.</summary>
    public string? TemplateId { get; init; }

    static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static string PathFor(string directory, Game game) =>
        Path.Combine(directory, $"sync-{GameInfo.Of(game).Short.ToLowerInvariant()}.json");

    /// <summary>The record, or null when there is none (a broken one is reported in <paramref name="notes"/> and ignored).</summary>
    public static SaveSyncRecord? Load(string directory, Game game, List<string>? notes = null)
    {
        string p = PathFor(directory, game);
        if (!File.Exists(p)) return null;
        try
        {
            var r = JsonSerializer.Deserialize<SaveSyncRecord>(File.ReadAllText(p), Json);
            if (r == null || r.Format != FormatName || r.Game != game || r.SavePath.Length == 0) throw new InvalidDataException("not a save sync record");
            return r;
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException or IOException or NotSupportedException)
        {
            notes?.Add($"{p} ignored: {ex.Message}");
            return null;
        }
    }

    public void Save(string directory)
    {
        Directory.CreateDirectory(directory);
        string p = PathFor(directory, Game);
        SaveSyncIo.WriteAllTextDurable(p + ".tmp", JsonSerializer.Serialize(this, Json));
        File.Move(p + ".tmp", p, overwrite: true);
    }

    /// <summary>
    /// The newest copy of the game's record kept with a save backup (backups\&lt;any game&gt;\&lt;backup&gt;.state\, written at
    /// each backup), for a record that is damaged: only one for <paramref name="characterName"/>. Null when none is kept.
    /// It may be older than the damaged record; callers use it only where it still matches (its revision, slot and save).
    /// </summary>
    public static SaveSyncRecord? LastKnown(string directory, Game game, string characterName)
    {
        string root = Path.Combine(directory, "backups");
        if (!Directory.Exists(root)) return null;
        try
        {
            var states = Directory.GetDirectories(root)
                .SelectMany(d => Directory.GetDirectories(d, "*.state"))
                .OrderByDescending(d => Path.GetFileName(d), StringComparer.Ordinal);
            foreach (var st in states)
                if (Load(st, game) is { } r && r.CharacterName == characterName) return r;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _ = ex; }
        return null;
    }
}

/// <summary>
/// The journal of one save write (sync-&lt;game&gt;.writing.json in the launcher folder): written, and flushed, before the
/// save is replaced, deleted once character.json and the sync records describe the write. Left behind by a crash or a
/// power cut in between; <see cref="Recover"/> then finishes the write (character.json was saved: the records are saved
/// from the journal) or undoes it (it was not: the save is put back from the backup made before the write), so the next
/// launch neither creates a second copy next to an untracked one nor reads the launcher's own write back as play.
/// </summary>
public sealed record PendingSaveWrite
{
    public const string FormatName = "dscollection-save-write-journal";
    public string Format { get; init; } = FormatName;
    public Game Game { get; init; }
    public string SavePath { get; init; } = "";
    public int Slot { get; init; }
    public string CharacterName { get; init; } = "";
    public string OriginalSha256 { get; init; } = "";
    public string WrittenSha256 { get; init; } = "";
    public string BackupPath { get; init; } = "";
    /// <summary>SHA-256 of the character.json the write commits (<see cref="CharacterStore.ContentSha"/>).</summary>
    public string CommittedSha256 { get; init; } = "";
    public DateTime StartedUtc { get; init; }
    public SaveSyncRecord? Record { get; init; }
    public List<SaveSyncRecord> CaughtUp { get; init; } = [];

    static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static string PathFor(string directory, Game game) =>
        Path.Combine(directory, $"sync-{GameInfo.Of(game).Short.ToLowerInvariant()}.writing.json");

    public void Save(string directory)
    {
        Directory.CreateDirectory(directory);
        string p = PathFor(directory, Game);
        SaveSyncIo.WriteAllTextDurable(p + ".tmp", JsonSerializer.Serialize(this, Json));
        File.Move(p + ".tmp", p, overwrite: true);
    }

    public static void Delete(string directory, Game game)
    {
        string p = PathFor(directory, game);
        if (File.Exists(p)) File.Delete(p);
    }

    /// <summary>
    /// Finishes or undoes the write <paramref name="game"/>'s journal describes. Returns null when that is done (and the
    /// journal deleted), else why it cannot be done by itself (the journal stays, nothing is changed).
    /// </summary>
    internal static string? Recover(CharacterStore store, Game game, LauncherCharacter? master, List<string> notes)
    {
        string gs = GameInfo.Of(game).Short;
        string jp = PathFor(store.Directory, game);
        PendingSaveWrite? j;
        try
        {
            j = JsonSerializer.Deserialize<PendingSaveWrite>(File.ReadAllText(jp), Json);
            if (j == null || j.Format != FormatName || j.Game != game || j.SavePath.Length == 0) throw new InvalidDataException("not a save write journal");
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return $"an earlier {gs} save write was cut short, and its journal {jp} cannot be read ({ex.Message}); check the {gs} save against its newest backup, then delete that file";
        }
        string? live;
        try { live = File.Exists(j.SavePath) ? SaveWriteStep.Sha(File.ReadAllBytes(j.SavePath)) : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return $"an earlier {gs} save write was cut short, and {j.SavePath} cannot be read now ({ex.Message}); it is finished or undone on the next launch"; }
        bool committed = master != null && File.Exists(store.Path) && CharacterStore.FileSha(store.Path) == j.CommittedSha256;
        try
        {
            if (live == j.OriginalSha256)
            {
                Delete(store.Directory, game);
                notes.Add($"an earlier {gs} write was cut short before the save was replaced: nothing to undo");
                return null;
            }
            if (committed)
            {
                // character.json has the write: only the records are missing. The save may have been played since (a
                // session whose read-back then runs as usual: the record says it is pending).
                j.Record?.Save(store.Directory);
                foreach (var c in j.CaughtUp) c.Save(store.Directory);
                Delete(store.Directory, game);
                notes.Add($"finished an earlier {gs} write that was cut short (its sync record is saved now)");
                return null;
            }
            if (live == j.WrittenSha256)
            {
                // The save holds the launcher's write and nothing else (same bytes), but character.json does not know it:
                // put the save back as it was before that write.
                if (!SaveSyncIo.RestoreFrom(j.BackupPath, j.SavePath, j.OriginalSha256))
                    return $"an earlier {gs} write into slot {SaveWriteStep.Menu(game, j.Slot)} of {j.SavePath} was cut short and could not be undone (the backup {j.BackupPath} could not be put back); copy it over the save by hand, then delete {jp}";
                Delete(store.Directory, game);
                notes.Add($"undid an earlier {gs} write into slot {SaveWriteStep.Menu(game, j.Slot)} that was cut short before character.json was saved: the save is back as it was before it ({Path.GetFileName(j.BackupPath)})");
                return null;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { return $"an earlier {gs} save write was cut short and could not be finished now ({ex.Message}); it is tried again on the next launch"; }
        return $"an earlier {gs} write of '{j.CharacterName}' into slot {SaveWriteStep.Menu(game, j.Slot)} of {j.SavePath} ({j.StartedUtc:u}) was cut short before character.json was saved, " +
            $"and the save has changed since (played outside the launcher?), so it is neither finished nor undone by itself. The save as it was before that write is {j.BackupPath}; " +
            $"once the save is as you want it, delete {jp}";
    }
}

/// <summary>
/// Timestamped save backups: %LocalAppData%\DSCollection\backups\&lt;game&gt;\&lt;utc stamp&gt;_&lt;file name&gt;, each with the
/// launcher's state at that moment in &lt;backup&gt;.state\ (character.json, sync-&lt;game&gt;.json, reason.txt) so that
/// <see cref="RestorePoints"/> can rewind the character with the save. Which backups are kept is the rolling history of
/// <see cref="BackupRetention"/>: the oldest (the save before the launcher's first write) and pinned ones for good, the
/// newest <c>keep</c>, and the newest of each recent day and week.
/// </summary>
public static class SaveBackups
{
    public const string ReasonFile = "reason.txt";

    public static string DirectoryFor(string launcherDirectory, Game game) =>
        Path.Combine(launcherDirectory, "backups", GameInfo.Of(game).Short.ToLowerInvariant());

    /// <summary>The folder holding the launcher state kept with a backup.</summary>
    public static string StateDirectoryOf(string backup) => backup + ".state";

    /// <summary>Copies <paramref name="original"/> (the bytes read from <paramref name="savePath"/>) to a new backup, checks
    /// it, keeps the launcher state from <paramref name="stateFrom"/> (character.json and the sync records, as they are now)
    /// beside it, and deletes the oldest backups beyond <paramref name="keep"/>. Returns the backup's path.</summary>
    public static string Create(string dir, string savePath, byte[] original, DateTime utc, int keep, string? stateFrom = null, string? reason = null)
    {
        Directory.CreateDirectory(dir);
        string name = Path.GetFileName(savePath);
        string target = CharacterStore.UniqueStampedPath(dir, utc, stamp => $"{stamp}_{name}");
        SaveSyncIo.WriteAllBytesDurable(target + ".tmp", original);
        File.Move(target + ".tmp", target);
        if (!File.ReadAllBytes(target).AsSpan().SequenceEqual(original)) throw new IOException($"backup {target} does not read back as written");
        if (stateFrom != null) KeepState(stateFrom, StateDirectoryOf(target), reason);
        // The rolling history (BackupRetention): the oldest backup is never deleted (the save as it was before the launcher
        // first wrote it, the only way back to a save the launcher never touched), nor a pinned one; besides them the newest
        // `keep`, then the newest of each day and of each week for a while.
        foreach (var old in BackupRetention.ToDelete(List(dir), keep, utc)) Delete(old);
        return target;
    }

    /// <summary>Deletes a backup with its state and pin.</summary>
    public static void Delete(string backup)
    {
        File.Delete(backup);
        if (Directory.Exists(StateDirectoryOf(backup))) Directory.Delete(StateDirectoryOf(backup), recursive: true);
        if (File.Exists(PinFileOf(backup))) File.Delete(PinFileOf(backup));
    }

    /// <summary>The marker that keeps a backup for good ("Keep forever" on the Saves page).</summary>
    public static string PinFileOf(string backup) => backup + PinSuffix;

    const string PinSuffix = ".keep";

    public static bool IsPinned(string backup) => File.Exists(PinFileOf(backup));

    /// <summary>Pins a backup (it is then never pruned) or unpins it (it is pruned by the next backup if the history no
    /// longer keeps it).</summary>
    public static void SetPinned(string backup, bool pinned)
    {
        if (!File.Exists(backup)) throw new FileNotFoundException("no such backup", backup);
        if (pinned) File.WriteAllText(PinFileOf(backup), "Kept by the player: never pruned.");
        else if (File.Exists(PinFileOf(backup))) File.Delete(PinFileOf(backup));
    }

    /// <summary>The shared character's own files kept with every restore point besides character.json and the sync
    /// records: which character is the Collection's (one-character.json).</summary>
    public static readonly string[] SharedStateFiles = ["one-character.json"];

    /// <summary>Copies character.json and every sync record into <paramref name="stateDir"/> (written as .partial and renamed,
    /// so a state folder that exists is complete).</summary>
    static void KeepState(string launcherDirectory, string stateDir, string? reason)
    {
        string partial = stateDir + ".partial";
        if (Directory.Exists(partial)) Directory.Delete(partial, recursive: true);
        Directory.CreateDirectory(partial);
        string character = Path.Combine(launcherDirectory, "character.json");
        if (File.Exists(character)) File.Copy(character, Path.Combine(partial, "character.json"));
        foreach (var f in SharedStateFiles)
            if (File.Exists(Path.Combine(launcherDirectory, f))) File.Copy(Path.Combine(launcherDirectory, f), Path.Combine(partial, f));
        foreach (var g in GameInfo.All)
        {
            string rec = SaveSyncRecord.PathFor(launcherDirectory, g.Game);
            if (File.Exists(rec)) File.Copy(rec, SaveSyncRecord.PathFor(partial, g.Game));
        }
        if (reason != null) File.WriteAllText(Path.Combine(partial, ReasonFile), reason);
        Directory.Move(partial, stateDir);
    }

    /// <summary>Backups in <paramref name="dir"/>, oldest first.</summary>
    public static IReadOnlyList<string> List(string dir) =>
        Directory.Exists(dir)
            ? Directory.GetFiles(dir).Where(f => IsBackupName(Path.GetFileName(f))).Order(StringComparer.Ordinal).ToList()
            : [];

    static bool IsBackupName(string n) => n.Length > 24 && n[8] == '-' && n[15] == '-' && n[23] == '_' && char.IsDigit(n[0])
        && !n.EndsWith(".tmp", StringComparison.Ordinal) && !n.EndsWith(PinSuffix, StringComparison.Ordinal);

    /// <summary>Moves a file a writer or a check rejected to backups\..\rejected\&lt;game&gt;\ for inspection.</summary>
    internal static string KeepRejected(string launcherDirectory, Game game, string path, DateTime utc)
    {
        string dir = Path.Combine(launcherDirectory, "rejected", GameInfo.Of(game).Short.ToLowerInvariant());
        Directory.CreateDirectory(dir);
        string target = CharacterStore.UniqueStampedPath(dir, utc, stamp => $"{stamp}_{Path.GetFileName(path)}");
        try { File.Move(path, target); return target; }
        catch (IOException) { try { File.Delete(path); } catch (IOException) { } return "(could not be kept)"; }
    }
}

static class SaveSyncIo
{
    public static bool IsReadFailure(Exception ex) => ex is InvalidDataException or IOException or UnauthorizedAccessException or ArgumentException
        or IndexOutOfRangeException or EndOfStreamException or NotSupportedException or InvalidOperationException or CryptographicException;

    /// <summary>Writes a file and flushes it to the disk before returning (FlushFileBuffers / fsync), so a rename that follows
    /// cannot outlive the data after a power cut.</summary>
    public static void WriteAllBytesDurable(string path, byte[] data)
    {
        using var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
        fs.Write(data);
        fs.Flush(flushToDisk: true);
    }

    public static void WriteAllTextDurable(string path, string text) => WriteAllBytesDurable(path, new UTF8Encoding(false).GetBytes(text));

    /// <summary>Flushes a file another writer made to the disk (a writer's temp file, a copy) before it is renamed over a save.</summary>
    public static void FlushFile(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.Read);
        fs.Flush(flushToDisk: true);
    }

    /// <summary>Puts the backup back over the save (temp file + move). True when the save then has <paramref name="sha"/>.</summary>
    public static bool RestoreFrom(string backup, string savePath, string sha)
    {
        try
        {
            string tmp = savePath + ".dsc-restoring";
            File.Copy(backup, tmp, overwrite: true);
            FlushFile(tmp);
            File.Move(tmp, savePath, overwrite: true);
            return SaveWriteStep.Sha(File.ReadAllBytes(savePath)) == sha;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }
}

/// <summary>One independent check of a written file.</summary>
public sealed record SyncCheck(string Name, bool Pass, string Detail)
{
    public override string ToString() => $"{(Pass ? "PASS" : "FAIL")} {Name}{(Detail.Length > 0 ? ": " + Detail : "")}";
}

/// <summary>
/// The launcher's own checks of a written temp file, on top of the writer's: a BND4 walk (same length, every entry's MD5,
/// only the writer's ChangedEntries differ and only the expected ones), a re-read of the slot compared with the plan, and
/// every other slot unchanged. Same checks as dsc's WriteVerifier (src/dsc/WriteVerifier.cs, not referenced from here).
/// BND4 layout (docs/research/save-*.md): u32 entry count at 0x0C, 0x20-byte headers from 0x40 (+0x08 i64 size,
/// +0x10 u32 data offset, +0x14 u32 UTF-16 name offset); each entry starts with MD5(rest of the entry).
/// </summary>
public static class SaveVerifier
{
    public static IReadOnlySet<string> AllowedEntries(Game g, int slot) => g switch
    {
        Game.Dsr => new HashSet<string> { $"USER_DATA{slot - 1:000}", "USER_DATA010" },
        Game.Ds2 => new HashSet<string> { $"USER_DATA{slot:000}", "USER_DATA000", "USER_DATA022" },
        _ => new HashSet<string> { $"USER_DATA{slot:000}", "USER_DATA010" },
    };

    public static List<SyncCheck> Verify(Game game, string inputPath, string outputPath, WritePlan plan, WriteResult result, IReadOnlyList<GameCharacter> before)
    {
        var checks = new List<SyncCheck> { Container(inputPath, outputPath, result.ChangedEntries, AllowedEntries(game, plan.Slot)) };
        IReadOnlyList<GameCharacter> after;
        try { after = MigrationSaves.Read(game, outputPath); }
        catch (Exception ex) when (SaveSyncIo.IsReadFailure(ex)) { checks.Add(new("re-read the written file", false, ex.Message)); return checks; }
        var slotBefore = before.Single(c => c.Slot == plan.Slot);
        var slotAfter = after.SingleOrDefault(c => c.Slot == plan.Slot);
        if (slotAfter == null) { checks.Add(new("re-read the written slot", false, $"slot {plan.Slot} is missing")); return checks; }
        checks.AddRange(AgainstPlan(plan, slotBefore, slotAfter, result.NotWritten));
        var others = OtherSlotsUnchanged(before, after, plan.Slot);
        checks.Add(new("every other slot reads as before", others.Count == 0, others.Count == 0 ? $"{before.Count - 1} other character(s)" : string.Join("; ", others)));
        return checks;
    }

    static string Sig(ItemCategory c, int id, int q, int u, string? inf) => $"{c}:{id}x{q}+{u}{(inf == null ? "" : "/" + inf.ToLowerInvariant())}";
    static List<string> Held(GameCharacter c) => c.Inventory.Where(i => !i.InStorage).Select(i => Sig(i.Category, i.Id, i.Quantity, i.Upgrade, i.Infusion)).Order(StringComparer.Ordinal).ToList();
    static List<string> Stored(GameCharacter c) => c.Inventory.Where(i => i.InStorage).Select(i => Sig(i.Category, i.Id, i.Quantity, i.Upgrade, i.Infusion)).Order(StringComparer.Ordinal).ToList();

    static List<string> Diff(IReadOnlyList<string> want, IReadOnlyList<string> got)
    {
        var w = want.GroupBy(x => x).ToDictionary(g => g.Key, g => g.Count());
        var h = got.GroupBy(x => x).ToDictionary(g => g.Key, g => g.Count());
        return w.Keys.Union(h.Keys).Order(StringComparer.Ordinal)
            .Where(k => w.GetValueOrDefault(k) != h.GetValueOrDefault(k))
            .Select(k => $"{k}: expected {w.GetValueOrDefault(k)}, found {h.GetValueOrDefault(k)}").ToList();
    }

    static string Eq(Loadout? l) => l == null ? "null" :
        $"R[{string.Join(",", l.RightHand)}] L[{string.Join(",", l.LeftHand)}] H{l.Head} C{l.Chest} A{l.Hands} G{l.Legs} Rings[{string.Join(",", l.Rings)}]";

    static Loadout? PlannedEquip(WritePlan plan, GameCharacter existing)
    {
        if (plan.Equipped is not { } pe || plan.Items == null) return existing.Equipped;
        int? Id(int? k) => k is int i ? plan.Items[i].Id : null;
        return new Loadout(pe.RightHand.Select(Id).ToArray(), pe.LeftHand.Select(Id).ToArray(), Id(pe.Head), Id(pe.Chest), Id(pe.Hands), Id(pe.Legs), pe.Rings.Select(Id).ToArray(), []);
    }

    static IEnumerable<SyncCheck> AgainstPlan(WritePlan plan, GameCharacter before, GameCharacter after, IReadOnlyList<int> notWritten)
    {
        if (plan.Name != null) yield return new("name", plan.Name == after.Name, $"planned '{plan.Name}', read '{after.Name}'");
        if (plan.Stats != null)
        {
            var read = StatTranslator.StatsOf(after);
            yield return new("stats", plan.Stats.SequenceEqual(read), $"planned [{string.Join(" ", plan.Stats)}], read [{string.Join(" ", read)}]");
        }
        if (plan.SoulLevel is int sl) yield return new("soul level", sl == after.SoulLevel, $"planned {sl}, read {after.SoulLevel}");
        if (plan.Souls is long s) yield return new("souls", s == after.Souls, $"planned {s}, read {after.Souls}");
        List<string> Planned(bool box) => plan.Items!.Where((p, k) => !notWritten.Contains(k) && p.InStorage == box)
            .Select(i => Sig(i.Category, i.Id, i.Quantity, i.Upgrade, i.Infusion)).Order(StringComparer.Ordinal).ToList();
        var d = plan.Items != null ? Diff(Planned(false), Held(after)) : Diff(Held(before), Held(after));
        yield return new("held inventory as planned", d.Count == 0, d.Count == 0 ? $"{Held(after).Count} entries" : string.Join("; ", d.Take(8)));
        // The storage box is the shared Bottomless Box there when the plan lists it (ReplaceStorage); else it is left alone.
        if (plan.Items != null && plan.ReplaceStorage)
        {
            var sb = Diff(Planned(true), Stored(after));
            yield return new("storage box as planned (the shared Bottomless Box)", sb.Count == 0, sb.Count == 0 ? $"{Stored(after).Count} entries" : string.Join("; ", sb.Take(6)));
        }
        else
        {
            var se = Diff(Stored(before), Stored(after));
            yield return new("storage box unchanged", se.Count == 0, se.Count == 0 ? "" : string.Join("; ", se.Take(6)));
        }
        var eq = PlannedEquip(plan, before);
        yield return new("equipment as planned", Eq(eq) == Eq(after.Equipped), Eq(eq) == Eq(after.Equipped) ? Eq(after.Equipped) : $"planned {Eq(eq)}, read {Eq(after.Equipped)}");
    }

    internal static List<string> OtherSlotsUnchanged(IReadOnlyList<GameCharacter> before, IReadOnlyList<GameCharacter> after, int slot)
    {
        static string J(GameCharacter c) => JsonSerializer.Serialize(c with { Warnings = [] });
        var p = new List<string>();
        var b = before.Where(c => c.Slot != slot).ToDictionary(c => c.Slot);
        var a = after.Where(c => c.Slot != slot).ToDictionary(c => c.Slot);
        if (!b.Keys.Order().SequenceEqual(a.Keys.Order())) p.Add($"occupied slots changed: [{string.Join(",", b.Keys.Order())}] -> [{string.Join(",", a.Keys.Order())}]");
        foreach (var (k, c) in b)
            if (a.TryGetValue(k, out var c2) && J(c) != J(c2)) p.Add($"slot {k} reads differently");
        return p;
    }

    public static SyncCheck Container(string inputPath, string outputPath, IReadOnlyList<string> changedEntries, IReadOnlySet<string> allowed)
    {
        const string name = "container: same length, every MD5 valid, only the expected entries differ";
        byte[] a = File.ReadAllBytes(inputPath), b = File.ReadAllBytes(outputPath);
        if (a.Length != b.Length) return new(name, false, $"length {a.Length} -> {b.Length}");
        if (b.Length < 0x40 || !b.AsSpan(0, 4).SequenceEqual("BND4"u8)) return new(name, false, "output is not BND4");
        int n = BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan(0x0C));
        if (n < 1 || n > 64 || 0x40 + 0x20L * n > b.Length) return new(name, false, $"implausible entry count {n}");
        var inside = new bool[b.Length];
        var differ = new List<string>();
        var problems = new List<string>();
        for (int i = 0; i < n; i++)
        {
            int h = 0x40 + 0x20 * i;
            long size = BinaryPrimitives.ReadInt64LittleEndian(b.AsSpan(h + 8));
            int off = BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan(h + 0x10));
            int nameOff = BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan(h + 0x14));
            if (size < 16 || off < 0 || off + size > b.Length || nameOff < 0 || nameOff >= b.Length) return new(name, false, $"entry {i} header out of range");
            int e = nameOff;
            while (e + 1 < b.Length && (b[e] != 0 || b[e + 1] != 0)) e += 2;
            string entry = Encoding.Unicode.GetString(b, nameOff, e - nameOff);
            var blob = b.AsSpan(off, (int)size);
            if (!MD5.HashData(blob[16..]).AsSpan().SequenceEqual(blob[..16])) problems.Add($"{entry}: MD5 invalid");
            if (!a.AsSpan(off, (int)size).SequenceEqual(blob)) differ.Add(entry);
            Array.Fill(inside, true, off, (int)size);
        }
        for (int k = 0; k < b.Length; k++)
            if (!inside[k] && a[k] != b[k]) { problems.Add($"byte 0x{k:X} outside every entry changed"); break; }
        if (!differ.Order().SequenceEqual(changedEntries.Order()))
            problems.Add($"entries that differ [{string.Join(",", differ)}] are not the writer's ChangedEntries [{string.Join(",", changedEntries)}]");
        foreach (var d in differ) if (!allowed.Contains(d)) problems.Add($"entry {d} changed but should not");
        return problems.Count == 0
            ? new(name, true, $"{n} entries, changed: {(differ.Count == 0 ? "none" : string.Join(", ", differ))}")
            : new(name, false, string.Join("; ", problems));
    }
}

/// <summary>
/// Applies a loadout edited in the inventory screen (native ids of the slot's own items, <see cref="Loadout"/>) to the
/// master's canonical loadout (uids). The slot's records are matched to the master's entries through the link's snapshot
/// (what the launcher last wrote or read there; Migrator.Plan refuses a slot that no longer matches it). A game-bound item
/// (a DS3 covenant, say) is not on the master: its slot is left empty there and the plan re-equips it from the edited
/// loadout. Slots the game does not have, and an empty slot whose master item is not in this game (vaulted here), keep the
/// master's choice, as Migrator.ReadBack does.
/// </summary>
public static class LoadoutMapper
{
    /// <returns>The number of master slots that changed.</returns>
    public static int Apply(LauncherCharacter ch, Game game, GameCharacter slot, Loadout edited, List<string> notes)
    {
        var link = ch.Links[game];
        var old = ch.Loadout;
        var lo = new LauncherLoadout
        {
            RightHand = (int?[])old.RightHand.Clone(), LeftHand = (int?[])old.LeftHand.Clone(), Rings = (int?[])old.Rings.Clone(),
            Head = old.Head, Chest = old.Chest, Hands = old.Hands, Legs = old.Legs, Spells = (int?[])old.Spells.Clone(),
        };
        var held = slot.Inventory.Where(i => !i.InStorage).ToList();
        var takenRec = new HashSet<InventoryItem>(ReferenceEqualityComparer.Instance);
        var usedW = new HashSet<WrittenItem>(ReferenceEqualityComparer.Instance);
        var here = link.WrittenItems.Select(w => w.Uid).ToHashSet();

        int? Map(string name, int? id, ItemCategory kind, int? before)
        {
            if (id is not int v) return before is int b && !here.Contains(b) && ch.Item(b) != null ? b : null;
            var rec = held.FirstOrDefault(i => i.Id == v && SameKind(kind, i.Category) && !takenRec.Contains(i));
            if (rec == null) { notes.Add($"loadout {name}: id {v} is not in the slot's inventory; left empty"); return null; }
            takenRec.Add(rec);
            // Never an entry in the shared Bottomless Box (SharedBox): one put there is not worn anywhere.
            var w = link.WrittenItems.FirstOrDefault(x => !usedW.Contains(x) && x.Category == rec.Category && x.Id == rec.Id && x.Upgrade == rec.Upgrade &&
                string.Equals(x.Infusion, rec.Infusion, StringComparison.OrdinalIgnoreCase) && ch.Item(x.Uid) is { InBox: false })
                ?? link.WrittenItems.FirstOrDefault(x => !usedW.Contains(x) && x.Category == rec.Category && x.Id == rec.Id && ch.Item(x.Uid) is { InBox: false });
            if (w == null && link.WrittenItems.Any(x => x.Category == rec.Category && x.Id == rec.Id && ch.Item(x.Uid) is { InBox: true }))
            {
                notes.Add($"loadout {name}: id {v} is in the Bottomless Box; left empty");
                return null;
            }
            if (w == null) return null;   // game-bound or unknown: the plan equips it from the edited loadout
            usedW.Add(w);
            return w.Uid;
        }

        var (hands, rings) = Migrator.SlotCounts(game);
        for (int i = 0; i < Math.Min(hands, 3); i++)
        {
            if (i < edited.RightHand.Length) lo.RightHand[i] = Map($"R{i + 1}", edited.RightHand[i], ItemCategory.Weapon, old.RightHand.ElementAtOrDefault(i));
            if (i < edited.LeftHand.Length) lo.LeftHand[i] = Map($"L{i + 1}", edited.LeftHand[i], ItemCategory.Weapon, old.LeftHand.ElementAtOrDefault(i));
        }
        lo.Head = Map("Head", edited.Head, ItemCategory.Armor, old.Head);
        lo.Chest = Map("Chest", edited.Chest, ItemCategory.Armor, old.Chest);
        lo.Hands = Map("Hands", edited.Hands, ItemCategory.Armor, old.Hands);
        lo.Legs = Map("Legs", edited.Legs, ItemCategory.Armor, old.Legs);
        for (int i = 0; i < Math.Min(rings, 4); i++)
            if (i < edited.Rings.Length) lo.Rings[i] = Map($"Ring {i + 1}", edited.Rings[i], ItemCategory.Ring, old.Rings.ElementAtOrDefault(i));
        lo.Spells = edited.Spells.Select(s => s is int v ? Map("Spell", v, ItemCategory.Spell, null) : null).Where(u => u != null).ToArray();

        // One item, one slot.
        var seen = new HashSet<int>();
        int? Once(int? u) => u is int x && !seen.Add(x) ? null : u;
        for (int i = 0; i < 3; i++) { lo.RightHand[i] = Once(lo.RightHand[i]); lo.LeftHand[i] = Once(lo.LeftHand[i]); }
        lo.Head = Once(lo.Head); lo.Chest = Once(lo.Chest); lo.Hands = Once(lo.Hands); lo.Legs = Once(lo.Legs);
        for (int i = 0; i < 4; i++) lo.Rings[i] = Once(lo.Rings[i]);

        int changed = 0;
        for (int i = 0; i < 3; i++) { if (lo.RightHand[i] != old.RightHand.ElementAtOrDefault(i)) changed++; if (lo.LeftHand[i] != old.LeftHand.ElementAtOrDefault(i)) changed++; }
        for (int i = 0; i < 4; i++) if (lo.Rings[i] != old.Rings.ElementAtOrDefault(i)) changed++;
        if (lo.Head != old.Head) changed++;
        if (lo.Chest != old.Chest) changed++;
        if (lo.Hands != old.Hands) changed++;
        if (lo.Legs != old.Legs) changed++;
        ch.Loadout = lo;
        ch.Validate();
        return changed;
    }

    static bool SameKind(ItemCategory slotKind, ItemCategory itemKind) => slotKind switch
    {
        ItemCategory.Weapon => itemKind is ItemCategory.Weapon or ItemCategory.Ammo,
        ItemCategory.Ring => itemKind is ItemCategory.Ring or ItemCategory.Other,
        ItemCategory.Spell => itemKind is ItemCategory.Spell or ItemCategory.Goods,
        _ => itemKind == slotKind,
    };
}

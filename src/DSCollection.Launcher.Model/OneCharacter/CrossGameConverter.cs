using System.Security.Cryptography;
using DSCollection.Core.Games;
using DSCollection.Core.Games.Ds3;
using DSCollection.Core.Migration;
using DSCollection.Core.Model;
using DSCollection.Core.Saves;
using DSCollection.Launcher.Model.Launch;

namespace DSCollection.Launcher.Model.OneCharacter;

/// <summary>Which save a character that is not the shared one lives in.</summary>
public enum ConvertSaveKind
{
    /// <summary>The Collection's own save of that game (DS3 BonfireCollection.sl2, DSR DRAKS0005.sl2, DS2 DS2SOFS0000.sl2).</summary>
    Collection,
    /// <summary>DS3's own DS30000.sl2: Classic Mode's characters, which the Collection never writes.</summary>
    Classic,
}

/// <summary>A character that was never the shared one, and could be (<see cref="CrossGameConverter"/>).</summary>
/// <param name="Slot">Reader slot number (DS3 0-9, DSR and DS2 1-10).</param>
/// <param name="Problem">Why it cannot be brought in, in the player's words (null: it can).</param>
public sealed record ConvertCandidate(Game Game, ConvertSaveKind Kind, string SavePath, int Slot, string Name, int SoulLevel, string? ClassName,
    int? PlaySeconds, string? Problem = null)
{
    /// <summary>The slot's position on the game's load screen (1-based).</summary>
    public int MenuPosition => SaveSlots.MenuPosition(Game, Slot);

    /// <summary>"Dark Souls III, slot 3 of DS30000.sl2 (Classic)".</summary>
    public string Where => $"{GameInfo.Of(Game).Short} slot {MenuPosition} of {Path.GetFileName(SavePath)}{(Kind == ConvertSaveKind.Classic ? " (Classic)" : "")}";
}

/// <summary>What the shared character is now, and what bringing one in would do (for the confirm line).</summary>
public sealed record ConvertList(IReadOnlyList<ConvertCandidate> Characters, string? SharedName, string? Blocked, string? Problem = null);

/// <summary>Outcome of <see cref="CrossGameConverter.MakeShared"/> or <see cref="CrossGameConverter.Merge"/>.</summary>
public sealed record ConvertOutcome(bool Ok, string Message, string? Backup = null, int? NewDs3Slot = null);

/// <summary>
/// Brings a character that was never the shared one into Cross Mode (Michael, 2026-11-08: "allow a character who wasn't a
/// crossplay character become one, i.e. merge this character or enable crossplay on this character"). Two ways:
///
///  - <see cref="MakeShared"/>: the character becomes THE shared character (the current one, if any, is archived as on every
///    replace and its slots stay in their saves as they are). Its own slot and world are kept:
///      DS3, Collection save: the slot is adopted as it is (<see cref="OneCharacterService.Create"/>).
///      DS3, Classic's DS30000.sl2: the whole slot (world included) is copied into an empty slot of the Collection save
///        (<see cref="Ds3SlotProvisioner.Capture"/> + <see cref="Ds3SlotProvisioner.Provision"/>), then adopted. DS30000.sl2 is
///        only read: the Classic character stays as it was and goes on in Classic Mode on its own.
///      DSR or DS2 (the Collection save): the slot itself becomes the character's copy in that game (linked, nothing
///        written), and the character gets a DS3 body: a new slot of the Collection DS3 save cloned from the starting slot
///        the character creator uses (<see cref="NewCharacterService.FindTemplate"/>), on the DS3 class of the same name
///        (else Deprived), written with the character's stats, souls and gear. DS3 is the home game and the launcher has no
///        other way to make a DS3 slot. The third game gets its copy on its first launch, as always.
///  - <see cref="Merge"/>: the character's shared items, spells and souls are added to the current shared character
///    (<see cref="CharacterMerge"/>); its keys and other world-bound items stay with it. Nothing is written to a save; every
///    world gets the merged character on its next Travel. Any of the games' saves may be read (Classic's too).
///
/// A save is only replaced after it was backed up and the new file checked; a failure puts it back.
/// </summary>
public sealed class CrossGameConverter
{
    readonly OneCharacterService _one;
    readonly NewCharacterService _starts;

    public CrossGameConverter(OneCharacterService one, NewCharacterService? starts = null)
    {
        _one = one;
        _starts = starts ?? new NewCharacterService(one);
    }

    /// <summary>DS3's Classic save (DS30000.sl2 next to the Collection save; null: none). Default: that file when it exists.</summary>
    public Func<Game, string?>? ClassicSaveOf { get; init; }
    /// <summary>Whether a game's Classic files are in place (a Classic session not switched back): its save is Classic's then.</summary>
    public Func<Game, bool>? ClassicInPlace { get; init; }
    public Func<Game, bool> IsGameRunning { get; init; } = SaveWriteStep.IsRunning;
    public Func<DateTime> UtcNow { get; init; } = () => DateTime.UtcNow;
    public int KeepBackups { get; init; } = 20;

    string Dir => _one.Store.Directory;

    // ================================================================== list

    string? DefaultClassicSave(Game game)
    {
        if (game != Game.Ds3 || _one.SaveFor(Game.Ds3) is not { } coll || Path.GetDirectoryName(coll) is not { } folder) return null;
        string p = Path.Combine(folder, SaveLocations.GameFileName(Game.Ds3));
        return File.Exists(p) ? p : null;
    }

    /// <summary>
    /// Every character on this PC that is not the shared one: the Collection saves' other characters (all three games) and
    /// DS3 Classic's. Read only. <see cref="ConvertList.Blocked"/> says why nothing can be done right now (a game runs, a
    /// session is not read back yet).
    /// </summary>
    public ConvertList Candidates()
    {
        LauncherCharacter? master;
        try { master = _one.Store.Load(); }
        catch (Exception ex) when (ex is InvalidDataException or System.Text.Json.JsonException or IOException or UnauthorizedAccessException)
        { return new([], null, null, $"The character file cannot be read ({ex.Message}). Restore it on the Saves page first."); }
        var list = new List<ConvertCandidate>();
        foreach (var game in new[] { Game.Ds3, Game.Dsr, Game.Ds2 })
        {
            var saves = new List<(string Path, ConvertSaveKind Kind)>();
            if (_one.SaveFor(game) is { } coll) saves.Add((Path.GetFullPath(coll), ConvertSaveKind.Collection));
            if (game == Game.Ds3 && (ClassicSaveOf ?? DefaultClassicSave)(game) is { } classic && File.Exists(classic)) saves.Add((Path.GetFullPath(classic), ConvertSaveKind.Classic));
            var rec = SaveSyncRecord.Load(Dir, game);
            foreach (var (path, kind) in saves)
            {
                IReadOnlyList<GameCharacter> chars;
                try { chars = MigrationSaves.Read(game, path); }
                catch (Exception ex) when (SaveSyncIo.IsReadFailure(ex)) { continue; }
                foreach (var ch in chars.OrderBy(c => c.Slot))
                {
                    // The shared character's own slot in this save is not "another" character.
                    if (master != null && master.Links.TryGetValue(game, out var link) && link.Slot == ch.Slot && rec != null && SamePath(rec.SavePath, path)) continue;
                    string? cls;
                    try { cls = MigrationSaves.StartingClass(game, path, ch.Slot); }
                    catch (Exception ex) when (SaveSyncIo.IsReadFailure(ex)) { cls = null; }
                    string? problem = cls == null ? "Its starting class can't be read, so its stats can't be carried." : null;
                    if (problem == null && game == Game.Ds3 && ch.Inventory.Any(Ds3SlotProvisioner.IsSeamlessGood) && kind == ConvertSaveKind.Classic)
                        problem = "It carries Seamless Co-op items, which the launcher can't copy. Drop them in DS3 first.";
                    list.Add(new ConvertCandidate(game, kind, path, ch.Slot, ch.Name, ch.SoulLevel, cls, ch.PlayTimeSeconds, problem));
                }
            }
        }
        return new(list, master?.Name, Blocked(master));
    }

    /// <summary>Why the saves can't change now (a game runs, a write was cut short, a session waits to be read back), or null.</summary>
    string? Blocked(LauncherCharacter? master)
    {
        foreach (var g in ItemCatalog.AllGames)
        {
            string name = GameInfo.Of(g).Name;
            if (IsGameRunning(g)) return $"{name} is running. Quit it first: the saves can't change while a game runs.";
            if (File.Exists(PendingSaveWrite.PathFor(Dir, g)))
                return $"An earlier {name} save write was cut short. Travel there once so the launcher can finish it first.";
            if (master != null && master.Links.ContainsKey(g) && SaveSyncRecord.Load(Dir, g) is { ReadBackPending: true })
                return $"Your last {name} session is not read back yet. Travel once (or reopen the launcher) so that progress reaches {master.Name} first.";
        }
        return null;
    }

    static bool SamePath(string a, string b) =>
        string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    /// <summary>Reads the candidate again from its save (it may have changed since the list was made).</summary>
    (GameCharacter? Character, string? Class, string? Problem) Reread(ConvertCandidate c)
    {
        try
        {
            if (!File.Exists(c.SavePath)) return (null, null, $"{Path.GetFileName(c.SavePath)} is gone.");
            var ch = MigrationSaves.Read(c.Game, c.SavePath).SingleOrDefault(x => x.Slot == c.Slot);
            if (ch == null || ch.Name != c.Name) return (null, null, $"{c.Where} no longer holds {c.Name}. Reopen the list.");
            var cls = MigrationSaves.StartingClass(c.Game, c.SavePath, c.Slot);
            if (cls == null) return (null, null, $"{c.Name}'s starting class can't be read.");
            return (ch, cls, null);
        }
        catch (Exception ex) when (SaveSyncIo.IsReadFailure(ex)) { return (null, null, $"{Path.GetFileName(c.SavePath)} can't be read ({ex.Message})."); }
    }

    // ================================================================== merge

    /// <summary>
    /// Adds <paramref name="c"/>'s shared items, spells and souls to the shared character (its stats, level, look and world
    /// stay). Only character.json changes; every world gets the merged character on its next Travel.
    /// </summary>
    public ConvertOutcome Merge(ConvertCandidate c)
    {
        var (ch, cls, problem) = Reread(c);
        if (problem != null) return new(false, problem + " Nothing was changed.");
        try
        {
            using var held = _one.Store.Exclusive();
            var master = _one.Store.Load();
            if (master == null) return new(false, "There is no shared character to merge into yet. Make this one your shared character instead.");
            if (Blocked(master) is { } why) return new(false, why);
            if (c.Kind == ConvertSaveKind.Collection && master.Links.TryGetValue(c.Game, out var link) && link.Slot == c.Slot
                && SaveSyncRecord.Load(Dir, c.Game) is { } rec && SamePath(rec.SavePath, c.SavePath))
                return new(false, $"{c.Name} is {master.Name}'s own {GameInfo.Of(c.Game).Short} copy.");
            var migrator = new Migrator();
            LauncherCharacter other;
            try { other = migrator.Import(ch!, c.Game, cls!); }
            catch (MigrationRefusedException ex) { return new(false, $"{c.Name} can't be read as a character ({ex.Message}). Nothing was changed."); }
            var (merged, sum) = CharacterMerge.Apply(master, other, migrator.Catalog, $"'{c.Name}' ({c.Where})");
            if (sum.Items + sum.Stacks == 0 && sum.Souls == 0) return new(false, $"{c.Name} has nothing {master.Name} could take: no shared items and no souls.");
            string? backup = _one.Store.Save(merged);
            string spells = sum.Spells > 0 ? $", {sum.Spells} of them spells" : "";
            string souls = sum.Souls > 0 ? $" and {sum.Souls:N0} souls" : "";
            return new(true, $"{c.Name}'s gear is {master.Name}'s now: {sum.Items + sum.Stacks} item(s){spells}{souls}. {master.Name} keeps their own level, stats and look; " +
                $"every world gets the merged inventory on its next Travel. {c.Name} stays in {Path.GetFileName(c.SavePath)} as they were.", backup);
        }
        catch (TimeoutException ex) { return new(false, ex.Message); }
        catch (Exception ex) when (ex is InvalidDataException or System.Text.Json.JsonException or IOException or UnauthorizedAccessException)
        { return new(false, $"The merge could not be saved ({ex.Message}). Nothing was changed."); }
    }

    // ================================================================== make shared

    /// <summary>
    /// Makes <paramref name="c"/> THE shared character. With a shared character already, <paramref name="replace"/> must be true
    /// (it is archived; its slots stay in the saves as they are). <paramref name="writer"/>: the DS3 writer for a new DS3 body
    /// (tests); null is the launcher's own (<see cref="SaveWriteStep.DefaultWriter"/>).
    /// </summary>
    public ConvertOutcome MakeShared(ConvertCandidate c, bool replace = false, ISaveWriter? writer = null)
    {
        LauncherCharacter? master;
        try { master = _one.Store.Load(); }
        catch (Exception ex) when (ex is InvalidDataException or System.Text.Json.JsonException or IOException or UnauthorizedAccessException)
        { master = null; if (!replace) return new(false, $"The character file can't be read ({ex.Message}). Restore it on the Saves page, or choose replace."); }
        if (master != null && !replace)
            return new(false, $"{master.Name} is your shared character. Making {c.Name} the shared character replaces {master.Name}, who waits in Settings > Characters to switch back to.");
        if (Blocked(master) is { } why) return new(false, why);
        if (c.Kind == ConvertSaveKind.Collection && SaveWriteStep.ClassicProblem(ClassicInPlace, Dir, c.Game) is { } classic)
            return new(false, $"Nothing was changed: {classic}.");
        var (ch, cls, problem) = Reread(c);
        if (problem != null) return new(false, problem + " Nothing was changed.");

        // The character being replaced is also set aside in Settings > Characters (SavedCharacters), so the player can switch
        // back to it with its own slots; backups\replaced keeps the archive as before.
        var saved = new SavedCharacters(_one.Store);
        string? keptAside = null;
        if (master != null)
        {
            if (saved.Blocker() is { } busy) return new(false, busy + " Nothing was changed.");
            try { keptAside = saved.KeepCopyOfActive(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { return new(false, $"{master.Name} could not be set aside, so nothing was changed: {ex.Message}"); }
        }

        var outcome = (c.Game, c.Kind) switch
        {
            (Game.Ds3, ConvertSaveKind.Collection) => FromCreate(_one.Create(c.SavePath, c.Slot, replace), null, null),
            (Game.Ds3, ConvertSaveKind.Classic) => FromClassicDs3(c, replace),
            _ => WithDs3Body(c, ch!, cls!, replace, writer),
        };
        if (keptAside == null) return outcome;
        if (!outcome.Ok) { saved.Forget(keptAside); return outcome; }
        return outcome with { Message = outcome.Message + $" {master!.Name} waits in Settings > Characters; switch back there any time." };
    }

    static ConvertOutcome FromCreate(CreateResult r, string? backup, int? slot) =>
        new(r.Ok, r.Ok ? r.Message : $"Nothing was changed: {r.Message}.", backup, slot);

    // ---------------------------------------------------------------- DS3 Classic: copy the slot into the Collection save

    ConvertOutcome FromClassicDs3(ConvertCandidate c, bool replace)
    {
        if (_one.SaveFor(Game.Ds3) is not { } save) return new(false, "Start Dark Souls III once from the launcher first, so its Collection save exists.");
        save = Path.GetFullPath(save);
        if (SamePath(save, c.SavePath)) return new(false, "That is the Collection save already.");
        var prov = new Ds3SlotProvisioner();
        SlotTemplate copy;
        try { copy = prov.Capture(c.SavePath, c.Slot); }
        catch (Exception ex) when (ex is TemplateRefusedException or IOException or UnauthorizedAccessException or InvalidDataException)
        { return new(false, $"{c.Name} can't be copied: {ex.Message}. Nothing was changed."); }

        return SwapIn(save, $"Before copying '{c.Name}' from DS30000.sl2 into Cross Mode", temp =>
        {
            var pr = prov.Provision(save, temp, copy);
            if (!pr.Ok || pr.Slot is not int slot)
                return (null, pr.Ask == Core.Games.ProvisionAsk.FreeSlot
                    ? $"All ten character slots of {Path.GetFileName(save)} are used. Delete one in DS3 first."
                    : $"{c.Name} could not be copied: {pr.Problems.FirstOrDefault() ?? "the copy did not check out"}");
            return (slot, null);
        }, (slot, backup, _) =>
        {
            var created = _one.Create(save, slot, replace);
            if (!created.Ok) return (false, created.Message);
            return (true, $"{c.Name} is your shared character now. They were copied with their whole world from Classic's DS30000.sl2 into slot {SaveSlots.MenuPosition(Game.Ds3, slot)} of the Collection save; " +
                $"the Classic {c.Name} stays as they were. The DS1 and DS2 copies are made on their first Travel.");
        });
    }

    // ---------------------------------------------------------------- DSR / DS2: link the slot, give the character a DS3 body

    /// <summary>The DS3 class a DSR or DS2 character is given: the class of the same name, Wanderer and Swordsman as Mercenary, else Deprived.</summary>
    public static Ds3ClassStart Ds3ClassFor(string? sourceClass, IReadOnlyList<Ds3ClassStart> classes)
    {
        string want = sourceClass switch
        {
            "Wanderer" or "Swordsman" => "Mercenary",
            null => "Deprived",
            _ => sourceClass,
        };
        return classes.FirstOrDefault(k => string.Equals(k.Name, want, StringComparison.OrdinalIgnoreCase))
            ?? classes.First(k => k.Name == "Deprived");
    }

    ConvertOutcome WithDs3Body(ConvertCandidate c, GameCharacter ch, string cls, bool replace, ISaveWriter? writer)
    {
        string gs = GameInfo.Of(c.Game).Short;
        if (c.Kind != ConvertSaveKind.Collection) return new(false, $"Only characters in the Collection's {gs} save can become the shared character.");
        if (_one.SaveFor(Game.Ds3) is not { } ds3Save) return new(false, "Start Dark Souls III once from the launcher first, so its Collection save exists.");
        var (template, tp) = _starts.FindTemplate();
        if (template == null) return new(false, tp ?? "No DS3 starting slot.");
        string save = Path.GetFullPath(ds3Save);

        Migrator migrator;
        LauncherCharacter imported;
        try
        {
            migrator = new Migrator();
            imported = migrator.Import(ch, c.Game, cls);
        }
        catch (FileNotFoundException ex) { return new(false, $"The item catalog is missing: {ex.Message}"); }
        catch (MigrationRefusedException ex) { return new(false, $"{c.Name} can't become the shared character: {ex.Message}. Nothing was changed."); }

        var ds3Class = Ds3ClassFor(cls, Ds3ClassStarts.FromTables());
        byte[] sourceRaw;
        try { sourceRaw = File.ReadAllBytes(c.SavePath); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return new(false, $"{Path.GetFileName(c.SavePath)} can't be read ({ex.Message})."); }

        LauncherCharacter? committed = null;
        long ds3Souls = 0;
        return SwapIn(save, $"Before giving '{c.Name}' ({gs}) a DS3 body", temp =>
        {
            var body = Ds3Body.Make(save, temp, template, imported, ds3Class, migrator, writer);
            if (!body.Ok || body.Slot is not int slot) return (null, $"{c.Name}'s DS3 slot could not be made: {body.Problems.FirstOrDefault() ?? "it did not check out"}");
            committed = body.Committed;
            ds3Souls = body.Souls;
            return (slot, null);
        }, (slot, backup, sha0) =>
        {
            var now = UtcNow();
            string shaSave = Sha(File.ReadAllBytes(save)), shaSource = Sha(sourceRaw);
            var origin = new MasterOrigin { HomeGame = c.Game, Name = committed!.Name, SavePath = Path.GetFullPath(c.SavePath), Slot = c.Slot, ClassName = cls };
            var records = new List<SaveSyncRecord>
            {
                // The character's own slot: linked as it is, nothing written there (both hashes are the save's).
                new()
                {
                    Game = c.Game, SavePath = Path.GetFullPath(c.SavePath), Slot = c.Slot, CharacterName = committed.Name,
                    MasterRevision = committed.Links[c.Game].AtRevision, WrittenUtc = now, OriginalSha256 = shaSource, WrittenSha256 = shaSource,
                    BackupPath = "", LastPlayed = LastPlayedStatus.NotRequested, LastPlayedDetail = "brought into Cross Mode from this slot; not written yet",
                    ReadBackPending = false, LastReadUtc = now, LastReadSha256 = shaSource, SlotSouls = ch.Souls,
                },
                // The new DS3 slot: written by the launcher just now.
                new()
                {
                    Game = Game.Ds3, SavePath = save, Slot = slot, CharacterName = committed.Name, MasterRevision = committed.Revision,
                    WrittenUtc = now, OriginalSha256 = sha0, WrittenSha256 = shaSave, BackupPath = backup, LastPlayed = LastPlayedStatus.NotRequested,
                    LastPlayedDetail = $"made for '{committed.Name}' from the DS3 starting slot when they were brought into Cross Mode",
                    ReadBackPending = false, LastReadUtc = now, LastReadSha256 = shaSave, SlotSouls = ds3Souls,
                    Provisioned = true, ProvisionedUtc = now, TemplateId = template.Id,
                },
            };
            var created = _one.Adopt(committed, origin, records, replace, (old, archive) =>
                $"{committed.Name} is your shared character now. They stay in {gs} slot {c.MenuPosition} with their own world, and got a new DS3 slot ({SaveSlots.MenuPosition(Game.Ds3, slot)}) " +
                $"as a {ds3Class.Name}, starting in the Cemetery of Ash with their level, souls and gear. The {(c.Game == Game.Dsr ? "DS2" : "DS1")} copy is made on its first Travel.");
            return (created.Ok, created.Message);
        });
    }

    // ---------------------------------------------------------------- the one save replace

    /// <summary>
    /// Builds a new copy of <paramref name="save"/> (<paramref name="build"/>, into a temp file next to it), backs the save up,
    /// swaps the copy in when the save is still as read and no game started, then <paramref name="adopt"/>s. A failed adopt
    /// puts the save back exactly as it was.
    /// </summary>
    ConvertOutcome SwapIn(string save, string reason, Func<string, (int? Slot, string? Problem)> build, Func<int, string, string, (bool Ok, string Message)> adopt)
    {
        string temp = Path.Combine(Path.GetDirectoryName(save)!, $".dsc-convert-{Guid.NewGuid():N}.sl2");
        byte[] original;
        try { original = File.ReadAllBytes(save); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return new(false, $"The DS3 save can't be read: {ex.Message}"); }
        try
        {
            var (slot, problem) = build(temp);
            if (problem != null || slot is not int s) return new(false, $"Nothing was changed: {problem ?? "no slot"}.");
            string backup;
            try { backup = SaveBackups.Create(SaveBackups.DirectoryFor(Dir, Game.Ds3), save, original, UtcNow(), KeepBackups, Dir, reason); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return new(false, $"No backup could be made, so nothing was changed ({ex.Message})."); }
            try
            {
                if (IsGameRunning(Game.Ds3)) return new(false, "Dark Souls III started meanwhile: nothing was changed.", backup);
                if (!File.ReadAllBytes(save).AsSpan().SequenceEqual(original)) return new(false, "The DS3 save changed meanwhile: nothing was changed. Try again.", backup);
                File.Move(temp, save, overwrite: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { return new(false, $"The DS3 save could not be replaced ({ex.Message}); it is as it was.", backup); }

            (bool Ok, string Message) done;
            try { done = adopt(s, backup, Sha(original)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or KeyNotFoundException) { done = (false, ex.Message); }
            if (done.Ok) return new(true, done.Message, backup, s);
            try { File.WriteAllBytes(save, original); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { return new(false, $"It could not be done ({done.Message}) and the DS3 save could not be put back ({ex.Message}): restore it from {backup}.", backup); }
            return new(false, $"Nothing was changed: {done.Message}.", backup);
        }
        finally { TryDelete(temp); TryDelete(temp + ".rejected"); }
    }

    static string Sha(byte[] b) => Convert.ToHexString(SHA256.HashData(b)).ToLowerInvariant();

    static void TryDelete(string p) { try { if (File.Exists(p)) File.Delete(p); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
}

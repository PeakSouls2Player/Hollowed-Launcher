using DSCollection.Core.Games;
using DSCollection.Core.Games.Ds3;
using DSCollection.Core.Migration;
using DSCollection.Core.Model;
using DSCollection.Core.Saves;
using DSCollection.Launcher.Model.Launch;

namespace DSCollection.Launcher.Model.OneCharacter;

/// <summary>Whether the launcher can make a character itself right now, and if not the one sentence why.</summary>
/// <param name="Ready">A Collection DS3 save and a starting slot are both there.</param>
/// <param name="Save">The Collection's DS3 save the character goes into (null when DS3 never made it).</param>
/// <param name="StartingSlot">Where the starting slot comes from, for the confirm card ("DS3 starting slot, captured ...").</param>
/// <param name="Problem">Why not, in the player's words.</param>
public sealed record NewCharacterReadiness(bool Ready, string? Save, string? StartingSlot, string? Problem);

/// <summary>Outcome of <see cref="NewCharacterService.CreateNew"/>.</summary>
public sealed record NewCharacterOutcome(bool Ok, string Message, int? Slot, string? Backup, CreateResult? Created, NewCharacterMade? Made);

/// <summary>
/// The launcher's own character creator: makes the one shared character in DS3 (the home game) without opening DS3's
/// creator. Name, class and look are chosen in the launcher; <see cref="NewCharacterMaker"/> writes them into a new slot of
/// the Collection's DS3 save (BonfireCollection.sl2) cloned from a just-created starting slot; the save is backed up and
/// swapped; then <see cref="OneCharacterService.Create"/> adopts the slot exactly as when a character made in DS3 is chosen.
/// DSR and DS2 copies follow on their first launch as always.
///
/// The starting slot: DS3 keeps a character's world in its slot, so a new one must be cloned from a character the game
/// itself just created (Cemetery of Ash, minutes in). The launcher keeps one in &lt;launcher folder&gt;\templates\ds3\
/// new-character.json, captured the first time a just-created DS3 character is found in the player's DS3 saves. It is the
/// player's own save data (SteamID, so never bundled).
/// </summary>
public sealed class NewCharacterService
{
    readonly OneCharacterService _one;
    readonly string _templatePath;

    public NewCharacterService(OneCharacterService one, string? templateRoot = null)
    {
        _one = one;
        _templatePath = Path.Combine(templateRoot ?? CoreSlotProvisioner.TemplateRootFor(one.Store.Directory), "ds3", "new-character.json");
    }

    public string TemplatePath => _templatePath;
    public Func<DateTime> UtcNow { get; init; } = () => DateTime.UtcNow;
    public Func<Game, bool> IsGameRunning { get; init; } = SaveWriteStep.IsRunning;
    /// <summary>The DS3 saves searched for a just-created character (default: every DS3 save and mod save on this PC).</summary>
    public Func<IReadOnlyList<string>>? Ds3Saves { get; init; }
    public int KeepBackups { get; init; } = 20;

    // ------------------------------------------------------------------ starting slot

    /// <summary>The stored starting slot, or null. A damaged file reads as none (it is captured again).</summary>
    public SlotTemplate? StoredTemplate()
    {
        try { return File.Exists(_templatePath) ? SlotTemplate.Load(_templatePath) is { Game: Game.Ds3, Kind: Ds3SlotProvisioner.KindFresh } t ? t : null : null; }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException) { return null; }
    }

    IReadOnlyList<string> SavesToSearch()
    {
        if (Ds3Saves != null) return Ds3Saves();
        try
        {
            var scan = SaveLocations.Scan(Game.Ds3, _one.SaveRoots);
            return scan.SavesOf(Game.Ds3).Concat(scan.ModSavesOf(Game.Ds3)).OrderByDescending(s => s.LastWriteUtc).Select(s => s.Path).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { return []; }
    }

    /// <summary>
    /// The starting slot: the stored one, else the first just-created character in the player's DS3 saves (captured and stored;
    /// that character itself is only read). Null with the reason when there is none.
    /// </summary>
    public (SlotTemplate? Template, string? Problem) FindTemplate(bool store = true)
    {
        if (StoredTemplate() is { } t) return (t, null);
        var prov = new Ds3SlotProvisioner();
        foreach (var save in SavesToSearch())
        {
            IReadOnlyList<TemplateCandidate> cands;
            try { cands = prov.FindFreshTemplates(save); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException) { continue; }
            foreach (var c in cands.Where(c => c.Usable))
            {
                try
                {
                    var cap = prov.CaptureFresh(save, c.Slot);
                    if (store) cap.Save(_templatePath, overwrite: true);
                    return (cap, null);
                }
                catch (Exception ex) when (ex is TemplateRefusedException or IOException or UnauthorizedAccessException or InvalidDataException) { }
            }
        }
        return (null, "The launcher needs DS3 to make one starting character once. Start a new game in DS3, play until you can move in the Cemetery of Ash, then quit: from then on every character is made here.");
    }

    // ------------------------------------------------------------------ readiness and create

    public NewCharacterReadiness Readiness()
    {
        string? save = _one.FindSaveOnDisk(Game.Ds3);
        if (save == null) return new(false, null, null, "Start Dark Souls III once from the launcher first, so its Collection save exists.");
        var (t, problem) = FindTemplate();
        if (t == null) return new(false, save, null, problem);
        try
        {
            if (Ds3SlotProvisioner.EmptySlots(Ds3SaveFile.Open(save)).Count == 0)
                return new(false, save, null, $"All ten character slots of {Path.GetFileName(save)} are used. Delete one in DS3 first.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        { return new(false, save, null, $"{Path.GetFileName(save)} can't be read: {ex.Message}"); }
        return new(true, save, $"{t.Character.Name}'s start, {t.SourceFileName} slot {t.SourceSlot + 1}", null);
    }

    /// <summary>
    /// Makes the character and makes it the shared one. With an existing character, <paramref name="replace"/> must be true
    /// (it is archived by <see cref="OneCharacterService.Create"/>; its DS3 slot stays in the save). The save is backed up
    /// first and put back if anything after the swap fails.
    /// </summary>
    public NewCharacterOutcome CreateNew(NewCharacterSpec spec, IReadOnlyList<Ds3ClassStart> classes, bool replace = false, Ds3WriterOptions? writer = null)
    {
        NewCharacterOutcome Fail(string msg, NewCharacterMade? made = null, string? backup = null) => new(false, msg, made?.Slot, backup, null, made);
        if (NewCharacterSpec.NameProblem(spec.Name) is { } np) return Fail(np);
        if (ItemCatalog.AllGames.Where(IsGameRunning).Select(g => (Game?)g).FirstOrDefault() is Game running)
            return Fail($"Close {GameInfo.Of(running).Name} first: the saves can't change while a game runs.");
        var status = _one.Status();
        if (status.State is OneCharacterState.Ready or OneCharacterState.LegacyMaster or OneCharacterState.Broken && !replace)
            return Fail($"There is already a character{(status.Name != null ? $", {status.Name}" : "")}. Making a new one replaces it (it is kept as a backup).");

        var ready = Readiness();
        if (!ready.Ready || ready.Save == null) return Fail(ready.Problem ?? "The launcher can't make a character right now.");
        var (template, problem) = FindTemplate();
        if (template == null) return Fail(problem ?? "No starting slot.");

        string save = ready.Save;
        string temp = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(save))!, $".dsc-new-{Guid.NewGuid():N}.sl2");
        byte[] original;
        try { original = File.ReadAllBytes(save); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return Fail($"The DS3 save can't be read: {ex.Message}"); }

        Migrator migrator;
        try { migrator = new Migrator(); }
        catch (FileNotFoundException ex) { return Fail($"The item catalog is missing: {ex.Message}"); }
        var made = NewCharacterMaker.Make(save, temp, template, spec, classes, migrator, writer);
        if (!made.Ok || made.Slot is not int slot)
        {
            TryDelete(temp); TryDelete(temp + ".rejected");
            return Fail($"Nothing was changed: {made.Problems.FirstOrDefault() ?? "the new character did not check out"}.", made);
        }

        string backup;
        try { backup = SaveBackups.Create(SaveBackups.DirectoryFor(_one.Store.Directory, Game.Ds3), save, original, UtcNow(), KeepBackups, _one.Store.Directory, $"Before making '{spec.Name.Trim()}' in the launcher"); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { TryDelete(temp); return Fail($"No backup could be made, so nothing was changed ({ex.Message}).", made); }
        try
        {
            if (IsGameRunning(Game.Ds3)) { TryDelete(temp); return Fail("Dark Souls III started meanwhile: nothing was changed.", made, backup); }
            if (!File.ReadAllBytes(save).AsSpan().SequenceEqual(original)) { TryDelete(temp); return Fail("The DS3 save changed meanwhile: nothing was changed. Try again.", made, backup); }
            File.Move(temp, save, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { TryDelete(temp); return Fail($"The DS3 save could not be replaced ({ex.Message}); it is as it was.", made, backup); }

        var created = _one.Create(save, slot, replace);
        if (!created.Ok)
        {
            // The new slot is not the character: give the save back exactly as it was.
            try { File.WriteAllBytes(save, original); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { return new(false, $"The character could not be made ({created.Message}) and the save could not be put back ({ex.Message}): restore it from {backup}.", slot, backup, created, made); }
            return new(false, $"Nothing was changed: {created.Message}.", slot, backup, created, made);
        }
        string cls = classes.FirstOrDefault(c => c.Id == spec.ClassId)?.Name ?? "?";
        return new(true, $"{spec.Name.Trim()} the {cls} is your character. DS1 and DS2 copies are made on their first launch.", slot, backup, created, made);
    }

    static void TryDelete(string p) { try { if (File.Exists(p)) File.Delete(p); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
}

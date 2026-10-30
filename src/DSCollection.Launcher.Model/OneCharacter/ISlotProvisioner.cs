using DSCollection.Core.Games.Ds2;
using DSCollection.Core.Games.Ds3;
using DSCollection.Core.Games.Dsr;
using DSCollection.Core.Model;
using DSCollection.Launcher.Model.Launch;

namespace DSCollection.Launcher.Model.OneCharacter;

/// <summary>
/// Creates a character in an empty slot of a save, so that the launcher has a slot to write the master character into
/// (Michael's decision, 2026-10-30: one character, created in DS3; the launcher keeps the DSR and DS2 copies itself).
/// Every save writer refuses an empty slot ("writers never create a character"); a provisioner closes that gap, as a
/// separate step before the writer runs.
///
/// Contract (what <see cref="SaveWriteStep"/> relies on, and checks independently, see <see cref="ProvisionChecks"/>):
///  - <see cref="ProvisionRequest.InputPath"/> is only read. The whole result goes to <see cref="ProvisionRequest.OutputPath"/>,
///    a new file next to the save (the launcher replaces the save itself, once, after the writer ran and every check passed);
///  - exactly one slot that holds no character in the input holds one in the output, and it is the result's
///    <see cref="ProvisionResult.Slot"/> (reader numbering: DS3 0-9, DSR and DS2 1-10);
///  - only that slot's entries change (<see cref="ProvisionChecks.AllowedEntries"/>), every other slot reads as before;
///  - the new character only has to be a valid, young slot the game will load: the writer then writes the master's
///    name, stats, souls, items and equipment over it, as it does over any throwaway character.
/// The real provisioners live in Core (research: docs/research/provision-dsr.md, provision-ds2.md, provision-ds3.md:
/// "clone a fresh template slot into the first empty slot"); <see cref="CoreSlotProvisioner"/> connects them (round 4), and
/// <see cref="SlotProvisioners.For"/> gives it to every caller that does not pass its own. <see cref="NoSlotProvisioner"/>
/// refuses everything (tests, or a build that must never create a slot).
/// </summary>
public interface ISlotProvisioner
{
    /// <summary>Whether this provisioner can create a slot in <paramref name="game"/> at all (a template exists, say).</summary>
    bool Supports(Game game);

    /// <summary>Creates the character. Never throws for a refusal: returns <see cref="ProvisionResult.Ok"/> false with problems.</summary>
    ProvisionResult Provision(ProvisionRequest request);
}

/// <param name="Game">The game the save belongs to.</param>
/// <param name="InputPath">The save as it is now (read only).</param>
/// <param name="OutputPath">Where the whole provisioned save goes (a new file; replaced if it exists).</param>
/// <param name="MasterName">The master character's name, for logs and templates that want it (the writer writes the name anyway).</param>
/// <param name="ClassName">The master's class in its home game (a provisioner may choose a template class from it, or ignore it).</param>
public sealed record ProvisionRequest(Game Game, string InputPath, string OutputPath, string MasterName, string? ClassName = null);

/// <param name="Ok">True when <see cref="ProvisionRequest.OutputPath"/> holds the provisioned save.</param>
/// <param name="Slot">The new slot (reader numbering).</param>
/// <param name="ChangedEntries">BND4 entry names whose bytes differ from the input (USER_DATA00N ...).</param>
/// <param name="TemplateId">What the slot was made from (for the sync record and the log), e.g. "dsr-fresh HAVAL 11 s".</param>
public sealed record ProvisionResult(bool Ok, int Slot, IReadOnlyList<string> ChangedEntries, string? TemplateId,
    IReadOnlyList<string> Checks, IReadOnlyList<string> Warnings, IReadOnlyList<string> Problems)
{
    /// <summary>What the player must be asked first, when the refusal is one the player can resolve (a template to confirm,
    /// a slot to free, the game to start once); null otherwise. The launcher shows <see cref="ProvisionQuestion.Text"/>.</summary>
    public ProvisionQuestion? Question { get; init; }

    public static ProvisionResult Refused(params string[] problems) => new(false, -1, [], null, [], [], problems);
}

/// <summary>A provisioner that can create nothing, and says why (the default before round 4; now for tests and opt-outs).</summary>
public sealed class NoSlotProvisioner : ISlotProvisioner
{
    public static NoSlotProvisioner Instance { get; } = new();

    public bool Supports(Game game) => false;

    public ProvisionResult Provision(ProvisionRequest request) =>
        ProvisionResult.Refused($"creating a {GameInfo.Of(request.Game).Short} character is not available in this build (no slot provisioner is connected)");
}

/// <summary>The launcher's own checks of a provisioned file, on top of the provisioner's (the same style as <see cref="SaveVerifier"/>).</summary>
public static class ProvisionChecks
{
    /// <summary>
    /// Entries a provisioning of <paramref name="slot"/> may change: the slot's entries and the per-slot menu data.
    /// DSR: USER_DATA00(n-1) and the menu entry 010 (occupied flag, load-menu record; provision-dsr.md E1-E2).
    /// DS2: the character entry 00N, the world entry 0(10+N) and both title-record copies 000 and 022 (provision-ds2.md 3.1).
    /// DS3: USER_DATA00N and 010 (in-use byte, load-screen entry; provision-ds3.md E1-E3).
    /// </summary>
    public static IReadOnlySet<string> AllowedEntries(Game game, int slot) => game switch
    {
        Game.Dsr => new HashSet<string> { $"USER_DATA{slot - 1:000}", "USER_DATA010" },
        Game.Ds2 => new HashSet<string> { $"USER_DATA{slot:000}", $"USER_DATA{10 + slot:000}", "USER_DATA000", "USER_DATA022" },
        _ => new HashSet<string> { $"USER_DATA{slot:000}", "USER_DATA010" },
    };

    /// <summary>
    /// Checks <paramref name="outputPath"/> against <paramref name="inputPath"/>: the slot was empty and now holds a character,
    /// the container differs only in the provisioner's ChangedEntries and only in the allowed ones, every MD5 is valid, and
    /// every other slot reads as before. <paramref name="after"/> is the output's characters (null when it cannot be read).
    /// </summary>
    public static List<SyncCheck> Verify(Game game, string inputPath, string outputPath, ProvisionResult result,
        IReadOnlyList<GameCharacter> before, out IReadOnlyList<GameCharacter>? after)
    {
        after = null;
        var checks = new List<SyncCheck>();
        bool valid = Core.Saves.SaveSlots.IsValid(game, result.Slot);
        checks.Add(new("provisioned slot number", valid, $"{GameInfo.Of(game).Short} slot {result.Slot}"));
        if (!valid) return checks;
        bool wasEmpty = before.All(c => c.Slot != result.Slot);
        checks.Add(new("the slot held no character before", wasEmpty, wasEmpty ? "" : $"slot {result.Slot} holds '{before.First(c => c.Slot == result.Slot).Name}'"));
        if (!File.Exists(outputPath)) { checks.Add(new("provisioned file exists", false, outputPath)); return checks; }
        checks.Add(SaveVerifier.Container(inputPath, outputPath, result.ChangedEntries, AllowedEntries(game, result.Slot)));
        checks.Add(SharedEntries(game, inputPath, outputPath, result.Slot));
        try { after = Core.Migration.MigrationSaves.Read(game, outputPath); }
        catch (Exception ex) when (SaveSyncIo.IsReadFailure(ex)) { checks.Add(new("re-read the provisioned file", false, ex.Message)); return checks; }
        var created = after.SingleOrDefault(c => c.Slot == result.Slot);
        checks.Add(new("the slot holds a character now", created != null, created == null ? $"slot {result.Slot} still reads as empty" : $"'{created.Name}', SL {created.SoulLevel}"));
        var others = SaveVerifier.OtherSlotsUnchanged(before, after, result.Slot);
        checks.Add(new("every other slot reads as before", others.Count == 0, others.Count == 0 ? $"{before.Count} other character(s)" : string.Join("; ", others)));
        return checks;
    }

    /// <summary>
    /// The byte ranges of the shared menu entries that belong to <paramref name="slot"/> (decrypted entry offsets, the
    /// layouts the readers and Core's provisioners use). Everything else in those entries describes the OTHER slots (their
    /// load-menu records, occupancy flags, title records) and must stay byte-identical: the reader-level "every other slot
    /// reads as before" check does not see most of it (a DSR record's face and equipment preview, a DS2 record outside its
    /// summary fields), and the DSRSave tool's copy window overwrote exactly such a neighbouring record (provision-dsr.md E2.6).
    ///  - DSR USER_DATA010: the slot's 400-byte record, its occupancy byte and the last-played byte +0x49 (provision-dsr.md (a) 2, 3, 6);
    ///  - DS2 USER_DATA000 and USER_DATA022: the slot's 0x1F0-byte Data List record in each (provision-ds2.md 3.1);
    ///  - DS3 USER_DATA010: the slot's load-screen entry and its in-use byte (provision-ds3.md E1-E3).
    /// </summary>
    public static IReadOnlyList<(string Entry, IReadOnlyList<(int Start, int End)> Ranges)> SlotRanges(Game game, int slot)
    {
        switch (game)
        {
            case Game.Dsr:
            {
                int rec = DsrSaveLayout.MenuRecordBase + DsrSaveLayout.MenuRecordStride * (slot - 1);
                int occ = DsrSaveLayout.MenuOccupancy + slot - 1;
                return [(DsrSaveLayout.MenuEntry, [(rec, rec + DsrSaveLayout.MenuRecordStride), (occ, occ + 1), (DsrSaveLayout.MenuLastSlot, DsrSaveLayout.MenuLastSlot + 1)])];
            }
            case Game.Ds2:
            {
                // The Data List record starts 0x154 before the summary fields the reader uses (Ds2SlotProvisioner.Record000Base).
                int r0 = Ds2SaveLayout.SummaryBase - 0x154 + Ds2SaveLayout.SummaryStride * (slot - 1);
                int r2 = Ds2SaveLayout.Summary2Base - 0x154 + Ds2SaveLayout.SummaryStride * (slot - 1);
                return [(Ds2SaveLayout.HeaderEntry, [(r0, r0 + Ds2SaveLayout.SummaryStride)]), (Ds2SaveLayout.Header2Entry, [(r2, r2 + Ds2SaveLayout.SummaryStride)])];
            }
            default:
            {
                int e = Ds3Summary.EntryBase + Ds3Summary.EntryStride * slot;
                return [(Ds3SaveFile.SummaryEntry, [(e, e + Ds3Summary.EntryStride), (Ds3Summary.InUseField + slot, Ds3Summary.InUseField + slot + 1)])];
            }
        }
    }

    /// <summary>The shared menu entries differ only inside <see cref="SlotRanges"/> (decrypted, byte for byte).</summary>
    public static SyncCheck SharedEntries(Game game, string inputPath, string outputPath, int slot)
    {
        const string name = "shared menu entries changed only in the new slot's part";
        Func<string, byte[]?> a, b;
        try
        {
            switch (game)
            {
                case Game.Dsr: { var fa = DsrSaveFile.Open(inputPath); var fb = DsrSaveFile.Open(outputPath); a = fa.Entry; b = fb.Entry; break; }
                case Game.Ds2: { var fa = Ds2SaveFile.Open(inputPath); var fb = Ds2SaveFile.Open(outputPath); a = fa.Entry; b = fb.Entry; break; }
                default: { var fa = Ds3SaveFile.Open(inputPath); var fb = Ds3SaveFile.Open(outputPath); a = fa.Entry; b = fb.Entry; break; }
            }
        }
        catch (Exception ex) when (SaveSyncIo.IsReadFailure(ex)) { return new(name, false, $"cannot decrypt: {ex.Message}"); }
        var problems = new List<string>();
        var seen = new List<string>();
        foreach (var (entry, ranges) in SlotRanges(game, slot))
        {
            byte[]? x = a(entry), y = b(entry);
            if (x == null || y == null) { problems.Add($"{entry} is missing"); continue; }
            if (x.Length != y.Length) { problems.Add($"{entry} length {x.Length} -> {y.Length}"); continue; }
            if (ranges.Any(r => r.End > x.Length)) { problems.Add($"{entry} is too short for slot {slot}'s part"); continue; }
            int outside = -1, count = 0;
            for (int k = 0; k < x.Length; k++)
                if (x[k] != y[k] && !ranges.Any(r => k >= r.Start && k < r.End)) { if (outside < 0) outside = k; count++; }
            if (outside >= 0) problems.Add($"{entry} changed outside slot {slot}'s part: {count} byte(s), first at +0x{outside:X} (another slot's menu data)");
            else seen.Add(entry);
        }
        return problems.Count == 0 ? new(name, true, string.Join(", ", seen)) : new(name, false, string.Join("; ", problems));
    }
}

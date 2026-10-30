using DSCollection.Core.Common;
using DSCollection.Core.Games;
using DSCollection.Core.Games.Ds2;
using DSCollection.Core.Games.Ds3;
using DSCollection.Core.Games.Dsr;
using DSCollection.Core.Model;

namespace DSCollection.Core.Migration;

/// <summary>Options for <see cref="NewSlotWriter.Write"/>.</summary>
public sealed record NewSlotOptions
{
    /// <summary>The plan options (TargetClass is ignored: it is read from the provisioned slot). MakeLastPlayed is honoured
    /// when the provisioned slot can be made the Continue slot (<see cref="ProvisionResult.ContinueReady"/>).</summary>
    public MigrationOptions Migration { get; init; } = new() { MakeLastPlayed = true };

    /// <summary>A specific empty slot (reader numbering) instead of the provisioner's choice. Tests use it; the launcher does not.</summary>
    public int? Slot { get; init; }

    /// <summary>
    /// When no template is passed and the save itself holds a usable fresh slot, capture it silently and use it (the result's
    /// <see cref="NewSlotWriteResult.CapturedTemplate"/> is then set, for the launcher to store). Default false: the result
    /// asks the player to confirm that slot once (<see cref="ProvisionAsk.ConfirmTemplate"/>), as provision-ds2.md 8 asks.
    /// </summary>
    public bool CaptureTemplateFromSave { get; init; }

    /// <summary>DS3 is the home game; a new DS3 slot is only a restore (provision-ds3.md). Default false: refused with CreateCharacterInDs3.</summary>
    public bool AllowDs3Restore { get; init; }
}

/// <summary>Outcome of <see cref="NewSlotWriter.Write"/>. Save <see cref="Committed"/> only when <see cref="Ok"/>.</summary>
public sealed record NewSlotWriteResult
{
    public required bool Ok { get; init; }
    public required Game Game { get; init; }
    public required string OutputPath { get; init; }
    /// <summary>The new slot (reader numbering), once one was provisioned.</summary>
    public int? Slot { get; init; }
    public ProvisionResult? Provision { get; init; }
    public WritePlan? Plan { get; init; }
    public MigrationReport? Report { get; init; }
    public WriteResult? Write { get; init; }
    /// <summary>The master linked to the new slot (from <see cref="MigrationReport.Committed"/>), when Ok.</summary>
    public LauncherCharacter? Committed { get; init; }
    /// <summary>Set when the template was captured from the save in this call (<see cref="NewSlotOptions.CaptureTemplateFromSave"/>).</summary>
    public SlotTemplate? CapturedTemplate { get; init; }
    public IReadOnlyList<string> Problems { get; init; } = [];
    public IReadOnlyList<string> Warnings { get; init; } = [];
    public IReadOnlyList<string> Checks { get; init; } = [];
    public ProvisionAsk Ask { get; init; }
    public string? AskUser { get; init; }
}

/// <summary>
/// Puts the master into a NEW slot of a game it is not linked to yet: provision an empty slot from a template
/// (<see cref="ISlotProvisioner"/>), then plan (<see cref="Migrator.Plan"/>, on the provisioned slot's class) and write with
/// the game's unchanged <see cref="ISaveWriter"/>, then check the result against the ORIGINAL input. The input is never
/// written; nothing but the provisioned slot (and the menu entries that list it) changes. The intermediate provisioned file
/// is a temp file next to the output and is deleted. Design: docs/research/provision.md.
/// </summary>
public sealed class NewSlotWriter
{
    readonly Migrator _migrator;
    readonly Func<Game, ISaveWriter> _writers;
    readonly Func<Game, ISlotProvisioner> _provisioners;

    public NewSlotWriter(Migrator migrator, Func<Game, ISaveWriter>? writers = null, Func<Game, ISlotProvisioner>? provisioners = null)
    {
        _migrator = migrator;
        _writers = writers ?? DefaultWriter;
        _provisioners = provisioners ?? SlotProvisioners.For;
    }

    public static ISaveWriter DefaultWriter(Game g) => g switch
    {
        Game.Dsr => new DsrSaveWriter(),
        Game.Ds2 => new Ds2SaveWriter(),
        Game.Ds3 => new Ds3SaveWriter(),
        _ => throw new ArgumentOutOfRangeException(nameof(g)),
    };

    /// <summary>The entries a new-slot write may change, per game (provision + writer).</summary>
    public static IReadOnlySet<string> AllowedEntries(Game g, int slot) => g switch
    {
        Game.Dsr => new HashSet<string>(StringComparer.OrdinalIgnoreCase) { DsrSaveLayout.CharacterEntry(slot), DsrSaveLayout.MenuEntry },
        Game.Ds2 => new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Ds2SaveLayout.CharacterEntry(slot), Ds2SaveLayout.WorldEntry(slot), Ds2SaveLayout.HeaderEntry, Ds2SaveLayout.Header2Entry },
        _ => new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Ds3SaveFile.SlotEntry(slot), Ds3SaveFile.SummaryEntry },
    };

    public NewSlotWriteResult Write(LauncherCharacter master, Game target, string savePath, SlotTemplate? template, string outputPath, NewSlotOptions? options = null)
    {
        options ??= new NewSlotOptions();
        var problems = new List<string>(); var warnings = new List<string>(); var checks = new List<string>();
        NewSlotWriteResult Fail(ProvisionAsk ask = ProvisionAsk.None, string? askUser = null, ProvisionResult? prov = null, WritePlan? plan = null,
            MigrationReport? rep = null, WriteResult? wr = null, SlotTemplate? captured = null) => new()
        {
            Ok = false, Game = target, OutputPath = outputPath, Slot = prov?.Slot, Provision = prov, Plan = plan, Report = rep, Write = wr,
            CapturedTemplate = captured, Problems = problems, Warnings = warnings, Checks = checks, Ask = ask,
            AskUser = askUser ?? (ask == ProvisionAsk.None ? null : SlotProvisioners.AskText(ask, target, savePath)),
        };

        if (master == null) { problems.Add("no master character: DS3 is the home game, create the character there first"); return Fail(ProvisionAsk.CreateCharacterInDs3); }
        if (master.Links.TryGetValue(target, out var link))
        {
            problems.Add($"the master is already linked to {target} slot {link.Slot}: write that slot (SaveWriteStep), a second copy would split the character");
            return Fail();
        }
        if (target == Game.Ds3 && !options.AllowDs3Restore)
        {
            problems.Add("DS3 is the home game: the master is created there by the player, not provisioned (a DS3 copy is only a restore, NewSlotOptions.AllowDs3Restore)");
            return Fail(ProvisionAsk.CreateCharacterInDs3);
        }
        if (string.IsNullOrWhiteSpace(savePath) || string.IsNullOrWhiteSpace(outputPath)) { problems.Add("save and output paths are required"); return Fail(); }
        string inFull = Path.GetFullPath(savePath), outFull = Path.GetFullPath(outputPath);
        if (string.Equals(inFull, outFull, StringComparison.OrdinalIgnoreCase)) { problems.Add("output path is the input path; the input is never written"); return Fail(); }
        if (!File.Exists(inFull)) { problems.Add($"{inFull} does not exist"); return Fail(ProvisionAsk.StartGameOnce); }

        var prov = _provisioners(target);
        SlotTemplate? captured = null;
        // A fresh template is a DSR/DS2 notion (as SlotTemplateStore): a DS3 restore always names its source.
        if (template == null && options.CaptureTemplateFromSave && target != Game.Ds3)
        {
            try
            {
                var cand = prov.FindTemplates(inFull).FirstOrDefault(c => c.Usable);
                if (cand != null)
                {
                    template = captured = prov.Capture(inFull, cand.Slot);
                    checks.Add($"template captured from {Path.GetFileName(inFull)} slot {cand.Slot} '{cand.Name}'");
                }
            }
            catch (TemplateRefusedException ex) { problems.Add(ex.Message); return Fail(ProvisionAsk.CreateFreshCharacter); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or IndexOutOfRangeException)
            {
                // A save that does not read is the provisioner's StartGameOnce case, not an exception for the caller.
                problems.Add($"{inFull} does not read: {ex.GetType().Name}: {ex.Message}");
                return Fail(ProvisionAsk.StartGameOnce);
            }
        }

        byte[] input0 = Sl2Io.ReadAllShared(inFull);
        string sha0 = SlotTemplate.Sha(input0);
        string tmp = outFull + $".provisioned-{Guid.NewGuid():N}.tmp";
        bool written = false;
        try
        {
            // ---- 1. provision
            var pr = prov.Provision(inFull, tmp, template, options.Slot);
            checks.AddRange(pr.Checks.Select(c => "provision: " + c));
            warnings.AddRange(pr.Warnings);
            if (!pr.Ok)
            {
                problems.AddRange(pr.Problems.Select(p => "provision: " + p));
                return Fail(pr.Ask, pr.AskUser, pr with { OutputPath = outputPath }, captured: captured);
            }
            int slot = pr.Slot!.Value;

            // ---- 2. plan on the provisioned slot
            var existing = MigrationSaves.Read(target, tmp).SingleOrDefault(c => c.Slot == slot);
            if (existing == null) { problems.Add($"the provisioned slot {slot} does not read"); return Fail(prov: pr); }
            string? cls = MigrationSaves.StartingClass(target, tmp, slot);
            if (cls == null) { problems.Add($"the starting class of the provisioned slot {slot} cannot be read"); return Fail(prov: pr); }
            bool lastPlayed = options.Migration.MakeLastPlayed && pr.ContinueReady;
            if (options.Migration.MakeLastPlayed && !pr.ContinueReady)
                warnings.Add($"MakeLastPlayed dropped: {target} slot {slot} cannot be made the Continue slot on this file (see the provision warnings); the auto-boot cannot rely on Continue");
            // DSR: the provisioner gives the new slot the newest save stamp, and points +0x49 at it whenever it can (so the
            // file keeps "+0x49 = the slot saved last"). That moves Continue even when the caller did not ask for it.
            if (!options.Migration.MakeLastPlayed && target == Game.Dsr &&
                DsrSaveFile.Parse(input0, inFull).Menu?[DsrSaveLayout.MenuLastSlot] is byte was &&
                DsrSaveFile.Open(tmp).Menu?[DsrSaveLayout.MenuLastSlot] is byte now && was != now)
                warnings.Add($"MakeLastPlayed was not asked for, but provisioning DSR slot {slot} moved USER_DATA010 +0x49 {was} -> {now}: the title screen's Continue now loads the new slot (the new slot has the newest save stamp, and +0x49 must name that slot for the file to stay consistent)");
            var mo = options.Migration with { TargetClass = cls, MakeLastPlayed = lastPlayed };
            var (plan, report) = _migrator.Plan(master, target, slot, existing, mo);
            if (!report.Ok || report.Committed == null)
            {
                problems.AddRange(report.Problems.Select(p => "plan: " + p));
                return Fail(prov: pr, plan: plan, rep: report, captured: captured);
            }
            checks.Add($"plan: {target} slot {slot} on the {cls} class row, {plan.Items?.Count ?? 0} items, SL {plan.SoulLevel}, MakeLastPlayed {lastPlayed}");

            // ---- 3. write with the game's own writer
            var wr = _writers(target).Write(tmp, outFull, plan);
            checks.AddRange(wr.Checks.Select(c => "writer: " + c));
            warnings.AddRange(wr.Warnings);
            if (!wr.Ok)
            {
                problems.AddRange(wr.Problems.Select(p => "writer: " + p));
                return Fail(prov: pr, plan: plan, rep: report, wr: wr, captured: captured);
            }
            written = true;

            // ---- 4. against the ORIGINAL input: only the new slot's entries changed, every other character reads as before
            var fails = FinalCheck(target, inFull, outFull, slot, input0, checks);
            if (Sha(inFull) != sha0) fails.Add("the input changed while it was being written from");
            if (fails.Count > 0)
            {
                problems.AddRange(fails.Select(f => "final check: " + f));
                string where = File.Exists(outFull) ? ProvisionIo.Reject(outFull) : "not written";
                problems.Add($"the output did not verify and was {where}");
                return Fail(prov: pr, plan: plan, rep: report, wr: wr, captured: captured);
            }
            return new NewSlotWriteResult
            {
                Ok = true, Game = target, OutputPath = outFull, Slot = slot, Provision = pr with { OutputPath = outFull }, Plan = plan, Report = report,
                Write = wr, Committed = report.Committed, CapturedTemplate = captured, Problems = problems, Warnings = warnings.Distinct().ToList(), Checks = checks,
            };
        }
        // Once the writer has put a file at the output, ANY failure of the checks must take it away again (an unverified
        // output is never left where the caller expects the result).
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException || (written && ex is not OutOfMemoryException))
        {
            problems.Add($"{(written ? "failed after the write" : "nothing written")}: {ex.GetType().Name}: {ex.Message}");
            if (written) problems.Add($"the unverified output was {ProvisionIo.Reject(outFull)}");
            return Fail(captured: captured);
        }
        finally
        {
            // The intermediate file, a rejected copy of it, and any temp file a failed write left next to it.
            var dir = Path.GetDirectoryName(tmp)!;
            foreach (var f in Directory.Exists(dir) ? Directory.GetFiles(dir, Path.GetFileName(tmp) + "*") : [])
                try { File.Delete(f); } catch (IOException) { }
        }
    }

    static string Sha(string path) => SlotTemplate.Sha(Sl2Io.ReadAllShared(path));

    /// <summary>Container walk (every MD5, the set of changed entries within <see cref="AllowedEntries"/>, every byte outside the
    /// entries identical) and a re-read: the other characters read exactly as in the input, the new slot reads.</summary>
    static List<string> FinalCheck(Game g, string input, string output, int slot, byte[] inRaw, List<string> checks)
    {
        var fails = new List<string>();
        byte[] outRaw = File.ReadAllBytes(output);
        if (outRaw.Length != inRaw.Length) { fails.Add($"output is {outRaw.Length} bytes, input {inRaw.Length}"); return fails; }
        var a = Bnd4Entries.Read(inRaw); var b = Bnd4Entries.Read(outRaw);
        if (a.Count != b.Count) { fails.Add("entry count changed"); return fails; }
        var changed = new List<string>();
        var allowed = AllowedEntries(g, slot);
        var mask = new List<(long, long)>();
        for (int i = 0; i < a.Count; i++)
        {
            string n = Path.GetFileName(b[i].Name);
            if (!Sl2Crypto.HashMatches(b[i].Bytes.Span)) fails.Add($"{n}: MD5 invalid");
            if (!a[i].Bytes.Span.SequenceEqual(b[i].Bytes.Span)) changed.Add(n);
        }
        foreach (var n in changed) if (!allowed.Contains(n)) fails.Add($"{n} changed but only [{string.Join(", ", allowed.Order())}] may");
        // Every byte outside the changed entries' stored bytes is identical (the BND4 header, names and the other entries).
        foreach (var i in Enumerable.Range(0, a.Count).Where(i => changed.Contains(Path.GetFileName(a[i].Name))))
        {
            // Bnd4Entries hands out slices of the file buffer: the slice's offset is the entry's place in the file.
            if (!System.Runtime.InteropServices.MemoryMarshal.TryGetArray(a[i].Bytes, out var seg)) { fails.Add("entry offsets not available"); return fails; }
            mask.Add((seg.Offset, seg.Offset + seg.Count));
        }
        int outside = ByteDiff.CountOutside(inRaw, outRaw, mask);
        if (outside > 0) fails.Add($"{outside} bytes outside the changed entries differ");
        var before = MigrationSaves.Read(g, input);
        var after = MigrationSaves.Read(g, output);
        static string Sig(GameCharacter c) => System.Text.Json.JsonSerializer.Serialize(c with { Warnings = [] });
        var b0 = before.Select(Sig).ToList();
        var a0 = after.Where(c => c.Slot != slot).Select(Sig).ToList();
        if (!b0.SequenceEqual(a0)) fails.Add("another character reads differently");
        if (after.All(c => c.Slot != slot)) fails.Add($"slot {slot} does not read");
        if (fails.Count == 0)
            checks.Add($"final check against the input: same length, every MD5 valid, changed entries [{string.Join(", ", changed.Order())}] (allowed for slot {slot}), every other byte identical; {b0.Count} other character(s) read exactly as before");
        return fails;
    }
}

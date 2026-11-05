using System.Buffers.Binary;
using DSCollection.Core.Common;
using DSCollection.Core.Model;

namespace DSCollection.Core.Games.Ds3;

/// <summary>
/// Copies a DS3 character slot into a never-used slot of a NEW copy of a DS3 save (DS30000.sl2 or a mod's copy). DS3 is the
/// home game: Michael creates his one character there himself, so this is for RECOVERY only (restore from a launcher backup,
/// a new PC, another Steam account), never the normal flow. Evidence: docs/research/provision-ds3.md (E1-E6). The four edits:
///  - the slot entry USER_DATA00d = the source slot's plaintext, re-encrypted with the destination entry's own IV;
///  - the SteamID64 the slot carries at u32[+0x58] + 0x6F = the target file's USER_DATA010 +0x8 (a no-op inside one account);
///  - the 554-byte load-screen entry USER_DATA010 +0x10A2 + 0x22A*d = the source's;
///  - the in-use byte USER_DATA010 +0x1098 + d = 1.
/// +0xFE8 (last loaded) is left to the writer's MakeLastPlayed; header +0x24 (unknown) travels with the copy. Only
/// USER_DATA00d and USER_DATA010 change; the output is re-read and checked.
/// </summary>
public sealed class Ds3SlotProvisioner : ISlotProvisioner
{
    /// <summary>Decrypted slot size: length prefix + 0xC0000 + 12 padding bytes.</summary>
    public const int SlotPlainLength = 0xC0010;
    /// <summary>The slot's SteamID64 sits at u32[<see cref="SteamPointerField"/>] + <see cref="SteamFromPointer"/> (er-save-manager, DSRSave; observed on 6 slots).</summary>
    public const int SteamPointerField = 0x58, SteamFromPointer = 0x6F;
    /// <summary>USER_DATA010 +0x8: the save's own SteamID64 (observed: 0x0110000100BC614E on both of Michael's files).</summary>
    public const int FileSteamId = 0x8;
    /// <summary>Seamless Co-op goods (er-save-manager seamless_items.csv): <see cref="Ds3SaveWriter"/> refuses to write them back (provision-ds3.md E9).</summary>
    public static bool IsSeamlessGood(InventoryItem i) => i.Category == ItemCategory.Goods && i.Id is >= 589000 and <= 589005;

    public const string PartSlot = "slot", PartSummary = "summary";

    readonly Ds3ItemNames? _names;

    public Ds3SlotProvisioner(Ds3ItemNames? names = null) => _names = names;

    public Game Game => Game.Ds3;

    /// <summary>The reader as MigrationSaves.Read uses it (mod tables only when a slot holds a mod-only id).</summary>
    Ds3SaveReader Reader(string path) => new(_names);

    static int SummaryAt(int slot) => Ds3Summary.EntryBase + Ds3Summary.EntryStride * slot;

    // ------------------------------------------------------------------ slot state

    /// <summary>In-use byte 0 and slot data all zero: a slot the game never used (a slot deleted on the load screen keeps its data and is not one).</summary>
    public static bool IsNeverUsed(Ds3SaveFile file, int slot)
    {
        var data = file.Slot(slot); var sum = file.SummaryData;
        if (data == null || sum == null || data.Length != SlotPlainLength || sum.Length < SummaryAt(Ds3SaveFile.SlotCount)) return false;
        return sum[Ds3Summary.InUseField + slot] == 0 && data.AsSpan(4, 0xC0000).IndexOfAnyExcept((byte)0) < 0;
    }

    public IReadOnlyList<int> EmptySlots(string savePath) => EmptySlots(Ds3SaveFile.Open(savePath));

    public static IReadOnlyList<int> EmptySlots(Ds3SaveFile file) => Enumerable.Range(0, Ds3SaveFile.SlotCount).Where(s => IsNeverUsed(file, s)).ToList();

    static int SteamAt(byte[] slot) => (int)BinaryPrimitives.ReadUInt32LittleEndian(slot.AsSpan(SteamPointerField)) + SteamFromPointer;

    static SlotWorldState State(Ds3SaveFile file, int slot, GameCharacter ch)
    {
        var data = file.Slot(slot)!;
        var sum = new Ds3Summary(file.SummaryData!);
        var notes = new List<string>();
        string? map = null;
        try
        {
            var lay = Ds3SlotLayout.Parse(data);
            map = $"m{data[0x0B]:D2} (header byte +0x0B)";
            var (fo, fs) = Ds3SlotLayout.Dir(data, Ds3SlotLayout.DirEventFlags);
            int bits = 0;
            for (int i = fo; i < fo + fs && i < data.Length; i++) bits += System.Numerics.BitOperations.PopCount(data[i]);
            notes.Add($"set bits in the event-flag section 0x38 (0x{fs:X} bytes) = {bits}");
            var (lo, ls) = Ds3SlotLayout.Dir(data, 0x58);
            if (ls >= 0x0E) notes.Add($"respawn candidate (last section +0x0A) = {BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(lo + 0x0A))}");
            notes.Add($"slot header +0x24 = 0x{BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(0x24)):X8} (unknown; travels with a copy)");
        }
        catch (InvalidDataException ex) { notes.Add($"layout: {ex.Message}"); }
        if (data.Length > SteamAt(data) + 8) notes.Add($"slot SteamID64 0x{BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan(SteamAt(data))):X16}");
        int cls = sum.StartingClass(slot);
        return SlotWorldState.From(ch, cls < Ds3Summary.ClassNames.Count ? Ds3Summary.ClassNames[cls] : null, map, notes);
    }

    // ------------------------------------------------------------------ sources

    public IReadOnlyList<TemplateCandidate> FindTemplates(string savePath)
    {
        var file = Ds3SaveFile.Open(savePath);
        var reader = Reader(savePath);
        var list = new List<TemplateCandidate>();
        for (int s = 0; s < Ds3SaveFile.SlotCount; s++)
        {
            if (!Ds3SaveReader.IsSlotOccupied(file, s)) continue;
            try
            {
                var ch = reader.ReadSlot(file, s);
                if (ch == null) continue;
                var r = SourceProblems(file, s, ch);
                list.Add(new TemplateCandidate(s, ch.Name, r.Count == 0, r, State(file, s, ch)));
            }
            catch (Exception ex) when (ex is InvalidDataException or ArgumentException or IndexOutOfRangeException)
            { list.Add(new TemplateCandidate(s, "?", false, [$"does not read: {ex.Message}"], null)); }
        }
        return list;
    }

    static List<string> SourceProblems(Ds3SaveFile file, int slot, GameCharacter ch)
    {
        var p = new List<string>();
        var data = file.Slot(slot)!; var sum = file.SummaryData!;
        if (file.Problems.Count > 0) p.Add("the save container does not validate: " + string.Join("; ", file.Problems));
        if (data.Length != SlotPlainLength || BinaryPrimitives.ReadUInt32LittleEndian(data) != 0xC0000) p.Add("slot is not 0xC0010 bytes with length prefix 0xC0000");
        if (BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(Ds3SlotLayout.VersionField)) != Ds3SlotLayout.ExpectedVersion) p.Add("slot version is not 0x62");
        try { Ds3SlotLayout.Parse(data); } catch (InvalidDataException ex) { p.Add($"layout: {ex.Message}"); }
        int at = SteamAt(data);
        ulong fileId = BinaryPrimitives.ReadUInt64LittleEndian(sum.AsSpan(FileSteamId));
        if (at + 8 > data.Length || BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan(at)) != fileId)
            p.Add($"the slot's SteamID at u32[+0x58] + 0x6F does not equal the file's USER_DATA010 +0x8 (0x{fileId:X16}); the account field cannot be located");
        var seamless = ch.Inventory.Where(IsSeamlessGood).Select(i => i.Id).Distinct().ToList();
        if (seamless.Count > 0) p.Add($"holds Seamless Co-op goods {string.Join(", ", seamless)}, which Ds3SaveWriter refuses to write back (provision-ds3.md E9)");
        return p;
    }

    // ------------------------------------------------------------------ new characters (launcher-made)

    /// <summary>Kind of a template that a NEW character is made from: a character the game itself just created.</summary>
    public const string KindFresh = "fresh";
    /// <summary>A fresh DS3 slot has been played for less than this (the game saves a few minutes into Cemetery of Ash).</summary>
    public const int FreshMaxSeconds = 20 * 60;
    /// <summary>Soul memory below this: nothing beyond a few hollows killed, no boss (Iudex Gundyr alone gives 3000).</summary>
    public const long FreshMaxSoulMemory = 1000;

    /// <summary>
    /// Why a DS3 character is not a just-created one, so a launcher-made character copied from it would not start the game
    /// from its beginning (DS3 has no separate world entry: the slot's world comes along, provision-ds3.md E4). Empty: fresh.
    /// </summary>
    public static List<string> FreshProblems(GameCharacter ch)
    {
        var p = new List<string>();
        if (ch.PlayTimeSeconds is not int t) p.Add("play time unknown");
        else if (t >= FreshMaxSeconds) p.Add($"played {TimeSpan.FromSeconds(t):h\\:mm\\:ss} (a starting slot is under {FreshMaxSeconds / 60} min)");
        if (ch.Deaths is not 0) p.Add($"deaths {ch.Deaths?.ToString() ?? "unknown"} (must be 0)");
        if (ch.NewGamePlus is not 0) p.Add($"NG+ {ch.NewGamePlus?.ToString() ?? "unknown"} (must be 0)");
        if (ch.BossesDefeated.Count > 0) p.Add($"{string.Join(", ", ch.BossesDefeated)} defeated");
        if (ch.SoulMemory is not long sm) p.Add("soul memory unknown");
        else if (sm >= FreshMaxSoulMemory) p.Add($"soul memory {sm} (a starting slot has under {FreshMaxSoulMemory})");
        return p;
    }

    /// <summary>The slots of a DS3 save judged as the starting point of a launcher-made character (copyable AND fresh).</summary>
    public IReadOnlyList<TemplateCandidate> FindFreshTemplates(string savePath)
    {
        var file = Ds3SaveFile.Open(savePath);
        var reader = Reader(savePath);
        var list = new List<TemplateCandidate>();
        for (int s = 0; s < Ds3SaveFile.SlotCount; s++)
        {
            if (!Ds3SaveReader.IsSlotOccupied(file, s)) continue;
            try
            {
                var ch = reader.ReadSlot(file, s);
                if (ch == null) continue;
                var r = SourceProblems(file, s, ch);
                r.AddRange(FreshProblems(ch));
                list.Add(new TemplateCandidate(s, ch.Name, r.Count == 0, r, State(file, s, ch)));
            }
            catch (Exception ex) when (ex is InvalidDataException or ArgumentException or IndexOutOfRangeException)
            { list.Add(new TemplateCandidate(s, "?", false, [$"does not read: {ex.Message}"], null)); }
        }
        return list;
    }

    /// <summary>
    /// Captures a just-created DS3 character as the starting point of launcher-made characters (Kind "fresh"). The launcher
    /// keeps it in its own folder (it is the player's save data, never bundled); name, class, stats, gear and look are all
    /// written over it when a character is made from it.
    /// </summary>
    public SlotTemplate CaptureFresh(string savePath, int slot)
    {
        if (slot is < 0 or >= Ds3SaveFile.SlotCount) throw new TemplateRefusedException($"slot {slot} is outside 0-9");
        byte[] raw = Sl2Io.ReadAllShared(savePath);
        var file = Ds3SaveFile.Parse(raw, savePath);
        if (!Ds3SaveReader.IsSlotOccupied(file, slot)) throw new TemplateRefusedException($"DS3 slot {slot} holds no character");
        var ch = Reader(savePath).ReadSlot(file, slot) ?? throw new TemplateRefusedException($"DS3 slot {slot} does not read");
        var problems = SourceProblems(file, slot, ch);
        problems.AddRange(FreshProblems(ch));
        if (problems.Count > 0) throw new TemplateRefusedException($"DS3 slot {slot} '{ch.Name}' is not a just-created character: {string.Join("; ", problems)}");
        return Capture(savePath, slot) with
        {
            Kind = KindFresh,
            Notes = ["a just-created DS3 character: the starting point of characters made in the launcher. It holds the player's SteamID, so it is kept in the launcher folder and never bundled or shared"],
        };
    }

    /// <summary>Captures slot <paramref name="slot"/> (0-9) as a copy (Kind "copy"): any character, for a restore.</summary>
    public SlotTemplate Capture(string savePath, int slot)
    {
        if (slot is < 0 or >= Ds3SaveFile.SlotCount) throw new TemplateRefusedException($"slot {slot} is outside 0-9");
        byte[] raw = Sl2Io.ReadAllShared(savePath);
        var file = Ds3SaveFile.Parse(raw, savePath);
        if (!Ds3SaveReader.IsSlotOccupied(file, slot)) throw new TemplateRefusedException($"DS3 slot {slot} holds no character");
        var ch = Reader(savePath).ReadSlot(file, slot) ?? throw new TemplateRefusedException($"DS3 slot {slot} does not read");
        var problems = SourceProblems(file, slot, ch);
        if (problems.Count > 0) throw new TemplateRefusedException($"DS3 slot {slot} '{ch.Name}' cannot be copied: {string.Join("; ", problems)}");
        var parts = new Dictionary<string, byte[]>
        {
            [PartSlot] = (byte[])file.Slot(slot)!.Clone(),
            [PartSummary] = file.SummaryData!.AsSpan(SummaryAt(slot), Ds3Summary.EntryStride).ToArray(),
        };
        return new SlotTemplate
        {
            Game = Game.Ds3,
            Kind = "copy",
            SourceFileName = Path.GetFileName(savePath),
            SourceSha256 = SlotTemplate.Sha(raw),
            SourceSlot = slot,
            CapturedUtc = DateTimeOffset.UtcNow,
            Character = State(file, slot, ch),
            Parts = parts,
            PartSha256 = SlotTemplate.Hashes(parts),
            SteamId = BinaryPrimitives.ReadUInt64LittleEndian(file.SummaryData!.AsSpan(FileSteamId)),
            Notes = ["a DS3 copy holds the source account's SteamID, name and face: it is the player's own data and is never bundled or shared"],
        };
    }

    static string? SourcePartsProblem(SlotTemplate t)
    {
        if (t.Game != Game.Ds3) return $"template is for {t.Game}, not DS3";
        try { t.Validate(); } catch (InvalidDataException ex) { return ex.Message; }
        var data = t.Part(PartSlot); var sum = t.Part(PartSummary);
        if (data.Length != SlotPlainLength || BinaryPrimitives.ReadUInt32LittleEndian(data) != 0xC0000) return "source slot is not 0xC0010 bytes with length prefix 0xC0000";
        if (sum.Length != Ds3Summary.EntryStride) return $"source load-screen entry is {sum.Length} bytes, not {Ds3Summary.EntryStride}";
        try { Ds3SlotLayout.Parse(data); } catch (InvalidDataException ex) { return $"source layout: {ex.Message}"; }
        if (t.SteamId is not ulong id) return "source has no SteamID: the account field cannot be checked";
        int at = SteamAt(data);
        if (at + 8 > data.Length || BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan(at)) != id) return "source slot's SteamID field does not hold the source file's SteamID";
        return null;
    }

    // ------------------------------------------------------------------ provision

    public ProvisionResult Provision(string inputPath, string outputPath, SlotTemplate? template, int? slot = null)
    {
        var problems = new List<string>(); var warnings = new List<string>(); var checks = new List<string>();
        ProvisionResult Refuse(ProvisionAsk ask = ProvisionAsk.None, int? s = null) => new()
        {
            Ok = false, Game = Game.Ds3, OutputPath = outputPath, Slot = s ?? slot, Checks = checks, Problems = problems, Warnings = warnings,
            Ask = ask, AskUser = ask == ProvisionAsk.None ? null : SlotProvisioners.AskText(ask, Game.Ds3, inputPath),
        };
        try
        {
            if (string.IsNullOrWhiteSpace(inputPath) || string.IsNullOrWhiteSpace(outputPath)) { problems.Add("input and output paths are required"); return Refuse(); }
            if (ProvisionIo.SamePathProblem(inputPath, outputPath) is { } same) { problems.Add(same); return Refuse(); }
            if (!File.Exists(inputPath)) { problems.Add($"{inputPath} does not exist"); return Refuse(ProvisionAsk.StartGameOnce); }
            byte[] raw = Sl2Io.ReadAllShared(inputPath);
            Ds3SaveFile file;
            try { file = Ds3SaveFile.Parse(raw, inputPath); }
            catch (Exception ex) when (ex is InvalidDataException or ArgumentException or IndexOutOfRangeException or EndOfStreamException)
            { problems.Add($"input is not a DS3 save that validates: {ex.Message}"); return Refuse(ProvisionAsk.StartGameOnce); }
            if (file.Problems.Count > 0) { problems.AddRange(file.Problems.Select(p => "input container: " + p)); return Refuse(); }
            var sum0 = file.SummaryData;
            if (sum0 == null || sum0.Length < SummaryAt(Ds3SaveFile.SlotCount)) { problems.Add("USER_DATA010 (load-screen directory) is missing or too short"); return Refuse(); }
            checks.Add($"input container: {file.EntryNames.Count} entries, every MD5 and length prefix valid, BND4 offsets point at the entries");

            if (template == null)
            {
                problems.Add("no DS3 source slot given: DS3 is the home game, the player creates the character there (a DS3 copy is only a restore from a backup)");
                return Refuse(ProvisionAsk.CreateCharacterInDs3);
            }
            if (SourcePartsProblem(template) is { } tp) { problems.Add($"source refused: {tp}"); return Refuse(ProvisionAsk.ReplaceTemplate); }
            if (template.Character.Inventory.Any(x => x.StartsWith("Goods:58900", StringComparison.Ordinal)))
                warnings.Add("the source holds Seamless Co-op goods 589000-589005: Ds3SaveWriter refuses to write them back, so the master cannot be written into this copy until it accepts them (provision-ds3.md E9)");
            checks.Add($"source: '{template.Character.Name}' from {template.SourceFileName} slot {template.SourceSlot}; part hashes and layout valid; its SteamID field holds 0x{template.SteamId:X16}");

            int d;
            if (slot is int asked)
            {
                if (asked is < 0 or >= Ds3SaveFile.SlotCount) { problems.Add($"slot {asked} is outside 0-9"); return Refuse(); }
                if (!IsNeverUsed(file, asked))
                {
                    problems.Add(Ds3SaveReader.IsSlotOccupied(file, asked)
                        ? $"DS3 slot {asked} holds a character; a provisioner only fills an empty slot and never touches another character"
                        : $"DS3 slot {asked} is free on the load screen but still holds data (a deleted character the player could restore); it is never overwritten");
                    return Refuse();
                }
                d = asked;
            }
            else
            {
                var free = EmptySlots(file);
                if (free.Count == 0) { problems.Add("no never-used DS3 slot is left"); return Refuse(ProvisionAsk.FreeSlot); }
                d = free[0];
            }
            string entryName = Ds3SaveFile.SlotEntry(d);
            var loc = file.EntryLocation(entryName); var mloc = file.EntryLocation(Ds3SaveFile.SummaryEntry);
            if (loc == null || mloc == null) { problems.Add($"{entryName} or USER_DATA010 not located in the file"); return Refuse(); }
            checks.Add($"target slot {d}: in-use byte 0, slot data all zero (never used)");

            // ---- build
            byte[] s1 = (byte[])template.Part(PartSlot).Clone();
            ulong targetId = BinaryPrimitives.ReadUInt64LittleEndian(sum0.AsSpan(FileSteamId));
            int steamAt = SteamAt(s1);
            BinaryPrimitives.WriteUInt64LittleEndian(s1.AsSpan(steamAt), targetId);
            byte[] m1 = (byte[])sum0.Clone();
            template.Part(PartSummary).CopyTo(m1, SummaryAt(d));
            m1[Ds3Summary.InUseField + d] = 1;
            checks.Add(targetId == template.SteamId
                ? $"SteamID at +0x{steamAt:X}: 0x{targetId:X16}, the same account (no change)"
                : $"SteamID at +0x{steamAt:X} rebound 0x{template.SteamId:X16} -> 0x{targetId:X16} (the target file's USER_DATA010 +0x8)");
            if (targetId != template.SteamId)
                warnings.Add("the copy comes from another account and was rebound to this file's SteamID; that the game then accepts it is confirmed only by other tools (provision-ds3.md E2.3)");

            if (!ProvisionIo.OnlyInside(template.Part(PartSlot), s1, [(steamAt, steamAt + 8)], out var f1))
            { problems.Add($"internal: slot differs from the source outside the SteamID (at {f1})"); return Refuse(); }
            if (!ProvisionIo.OnlyInside(sum0, m1, [(SummaryAt(d), SummaryAt(d) + Ds3Summary.EntryStride), (Ds3Summary.InUseField + d, Ds3Summary.InUseField + d + 1)], out var f2))
            { problems.Add($"internal: USER_DATA010 changed outside slot {d}'s entry and in-use byte (at {f2})"); return Refuse(); }

            // ---- write
            byte[] outRaw = (byte[])raw.Clone();
            foreach (var ((off, size), plain) in new[] { (loc.Value, s1), (mloc.Value, m1) })
            {
                byte[] enc = Ds3SaveFile.EncryptEntry(plain, raw.AsSpan((int)off + 16, 16));
                if (enc.Length != size) { problems.Add($"internal: an entry re-encrypts to {enc.Length} bytes, not {size}"); return Refuse(); }
                enc.CopyTo(outRaw, (int)off);
            }
            ProvisionIo.WriteNew(outputPath, outRaw);

            // ---- verify
            var fails = new List<string>();
            SlotWorldState? starts = null;
            try { starts = Verify(inputPath, outputPath, raw, file, d, s1, m1, template, checks, fails); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { fails.Add($"verification threw {ex.GetType().Name}: {ex.Message}"); }
            if (fails.Count > 0)
            {
                problems.AddRange(fails.Select(x => "verification failed: " + x));
                problems.Add($"the provisioned file did not verify and was {ProvisionIo.Reject(outputPath)}");
                return Refuse(s: d);
            }
            warnings.Add("DS3 is the home game: a DS3 slot copy is a restore of an existing character, not the normal flow; whether the game loads a copied slot is an in-game check (provision-ds3.md 'Needs in-game check' 1-3)");
            warnings.Add($"the copy brings the source's whole world: {template.Character}");
            warnings.Add(SlotProvisioners.OnlineRule);
            return new ProvisionResult
            {
                Ok = true, Game = Game.Ds3, TemplateId = template.Id, OutputPath = outputPath, Slot = d, ChangedEntries = [entryName, Ds3SaveFile.SummaryEntry],
                Checks = checks, Problems = problems, Warnings = warnings, StartsWith = starts, ContinueReady = true,
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            problems.Add($"nothing provisioned: {ex.GetType().Name}: {ex.Message}");
            return Refuse();
        }
    }

    SlotWorldState Verify(string inputPath, string outputPath, byte[] inRaw, Ds3SaveFile inFile, int d, byte[] s1, byte[] m1, SlotTemplate template,
        List<string> checks, List<string> fails)
    {
        byte[] outRaw = File.ReadAllBytes(outputPath);
        if (outRaw.Length != inRaw.Length) { fails.Add($"output is {outRaw.Length} bytes, input {inRaw.Length}"); return template.Character; }
        string entryName = Ds3SaveFile.SlotEntry(d);
        var ranges = new[] { inFile.EntryLocation(entryName)!.Value, inFile.EntryLocation(Ds3SaveFile.SummaryEntry)!.Value };
        int outside = ByteDiff.CountOutside(inRaw, outRaw, ranges.Select(r => (r.Offset, r.Offset + r.Size)));
        if (outside > 0) fails.Add($"{outside} bytes outside {entryName} and USER_DATA010 changed");
        foreach (var r in ranges)
            if (!inRaw.AsSpan((int)r.Offset + 16, 16).SequenceEqual(outRaw.AsSpan((int)r.Offset + 16, 16))) fails.Add("an IV changed");
        var outFile = Ds3SaveFile.Parse(outRaw, outputPath);
        if (outFile.Problems.Count > 0) fails.AddRange(outFile.Problems.Select(p => "output container: " + p));
        int same = 0;
        foreach (var n in inFile.EntryNames)
        {
            var a = inFile.Entry(n)!; var b = outFile.Entry(n);
            if (b == null) { fails.Add($"{n} missing in the output"); continue; }
            if (n == entryName) { if (!b.AsSpan().SequenceEqual(s1)) fails.Add($"{n} does not decrypt to the built slot"); }
            else if (n == Ds3SaveFile.SummaryEntry) { if (!b.AsSpan().SequenceEqual(m1)) fails.Add($"{n} does not decrypt to the built directory"); }
            else if (!a.AsSpan().SequenceEqual(b)) fails.Add($"{n} was not edited but decrypts differently");
            else same++;
        }
        if (fails.Count == 0) checks.Add($"output: same length, every byte outside {entryName} + USER_DATA010 identical, IVs kept, every MD5 valid; {same} other entries decrypt byte-identical; +0xFE8 (last loaded) unchanged");

        var reader = Reader(inputPath);
        var after = reader.ReadSlot(outFile, d);
        if (after == null) { fails.Add($"slot {d} does not read as a character"); return template.Character; }
        var st = State(outFile, d, after);
        var diff = template.Character.DiffersFrom(st);
        if (diff.Count > 0) fails.Add($"slot {d} does not read as the source: {string.Join("; ", diff)}");
        // A warning that every other character of the target file also gets (e.g. "not named DS30000.sl2") is the file's, not the copy's.
        var others = Enumerable.Range(0, Ds3SaveFile.SlotCount).Where(s => s != d).Select(s => reader.ReadSlot(outFile, s)).OfType<GameCharacter>().ToList();
        var fileWide = others.Count == 0 ? [] : others.Select(o => o.Warnings).Aggregate((a, b) => a.Intersect(b).ToList());
        var newWarn = after.Warnings.Except(template.Character.ReaderWarnings).Except(fileWide).ToList();
        if (newWarn.Count > 0) fails.Add($"the reader warns about the new slot: {string.Join(" | ", newWarn)}");
        var before = Enumerable.Range(0, Ds3SaveFile.SlotCount).Select(s => reader.ReadSlot(inFile, s)).OfType<GameCharacter>().Select(Sig).ToList();
        if (!before.SequenceEqual(others.Select(Sig))) fails.Add("the other characters do not read as before");
        if (fails.Count == 0) checks.Add($"re-read: slot {d} reads as the source '{after.Name}' (stats, SL, souls, play time, bosses, {after.BonfiresLit.Count} bonfires, {st.Inventory.Count} items) with no new reader warning; the other {others.Count} character(s) read as before");
        return st;
    }

    static string Sig(GameCharacter c) => System.Text.Json.JsonSerializer.Serialize(c with { Warnings = [] });
}

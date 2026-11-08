using System.Buffers.Binary;
using System.Text;
using DSCollection.Core.Common;
using DSCollection.Core.Model;
using L = DSCollection.Core.Games.Ds2.Ds2SaveLayout;

namespace DSCollection.Core.Games.Ds2;

/// <summary>
/// Creates a DS2 SotFS character in an empty slot of a NEW copy of a DS2SOFS0000.sl2 by cloning a fresh, game-written slot
/// (the template), so that <see cref="Ds2SaveWriter"/> can then write the master over it. Evidence:
/// docs/research/provision-ds2.md (sections 1, 3, 4) and docs/research/provision.md. A DS2 slot is (observed):
///  - the character entry USER_DATA00N and the world entry USER_DATA0(10+N), which hold no slot index, no Steam id and no
///    inner checksum, and have fixed sizes;
///  - one 0x1F0-byte Data List record, stored twice: USER_DATA000 at 0x380 + 0x1F0(N-1) and USER_DATA022 at 0x34 + 0x1F0(N-1).
///    An empty slot's record is all zero in both copies (the only per-slot occupancy store found).
/// The clone copies both entries and the WHOLE record into both copies (er-save-manager syncs only a few record fields and
/// warns that such a slot stays blank on the load screen), resets the play time (it exists only in the records) and
/// re-encrypts each changed entry with its own IV. Only USER_DATA000, 00N, 0(10+N) and 022 change.
/// </summary>
public sealed class Ds2SlotProvisioner : ISlotProvisioner
{
    public const int RecordSize = L.SummaryStride;
    /// <summary>Record start = the reader's summary base - 0x154 (provision-ds2.md 1.1).</summary>
    public const int Record000Base = L.SummaryBase - 0x154, Record022Base = L.Summary2Base - 0x154;
    /// <summary>Bloodstain 1 of the character entry: u32 souls, u32 packed map id (-1 = none), then 3 floats. Observed: MIKE 30 souls
    /// in 0x0A020000 (m10_02), ACHILLES 99,999,999 in 0x132A0000 (m19_42), "test" 0 / 0xFFFFFFFF.</summary>
    public const int BloodstainSouls = 0x1808, BloodstainMap = 0x180C;
    /// <summary>A template must be younger than this (provision-ds2.md 5.2) and light at most this many bonfires.</summary>
    public const int FreshMaxSeconds = 30 * 60, FreshMaxBonfires = 2;
    /// <summary>Character entry: float3 position, then the packed map id at +0x3C0 (provision-ds2.md 3.2; meaning inferred).</summary>
    public const int Position = 0x3A0, PositionMap = 0x3C0;

    public const string PartCharacter = "character", PartWorld = "world", PartRecord000 = "record000", PartRecord022 = "record022";

    readonly Ds2SaveReader _reader;

    public Ds2SlotProvisioner(Ds2ItemNames? names = null) => _reader = new Ds2SaveReader(names);

    public Game Game => Game.Ds2;

    static int Rec000(int slot) => Record000Base + RecordSize * (slot - 1);
    static int Rec022(int slot) => Record022Base + RecordSize * (slot - 1);

    // ------------------------------------------------------------------ slot state

    /// <summary>Both Data List records all zero and the reader sees no character: a slot the game never created.</summary>
    public static bool IsNeverUsed(Ds2SaveFile file, int slot)
    {
        var h0 = file.Header; var h22 = file.Entry(L.Header2Entry);
        if (h0 == null || h22 == null || file.Character(slot) == null || file.World(slot) == null) return false;
        if (Rec000(slot) + RecordSize > h0.Length || Rec022(slot) + RecordSize > h22.Length) return false;
        return !Ds2SaveReader.IsSlotOccupied(file, slot)
               && h0.AsSpan(Rec000(slot), RecordSize).IndexOfAnyExcept((byte)0) < 0
               && h22.AsSpan(Rec022(slot), RecordSize).IndexOfAnyExcept((byte)0) < 0;
    }

    public IReadOnlyList<int> EmptySlots(string savePath) => EmptySlots(Ds2SaveFile.Open(savePath));

    public static IReadOnlyList<int> EmptySlots(Ds2SaveFile file) => Enumerable.Range(1, L.SlotCount).Where(s => IsNeverUsed(file, s)).ToList();

    /// <summary>
    /// Walks an entry's block chain: from +4, blocks of (u32 type, u32 version, u32 size, 20 zero bytes, size bytes); the walk
    /// must end exactly at 4 + the length prefix (observed on all 23 entries of Michael's file, provision-ds2.md 1). Returns the
    /// block types, or null with <paramref name="problem"/> set.
    /// </summary>
    public static List<uint>? WalkBlocks(byte[] plain, out string? problem)
    {
        problem = null;
        if (plain.Length < 8) { problem = "entry too short"; return null; }
        long end = 4 + (long)BinaryPrimitives.ReadUInt32LittleEndian(plain);
        if (end > plain.Length) { problem = "length prefix runs past the entry"; return null; }
        var types = new List<uint>();
        long at = 4;
        while (at < end)
        {
            if (at + 0x20 > end) { problem = $"block header at 0x{at:X} runs past the data"; return null; }
            uint type = BinaryPrimitives.ReadUInt32LittleEndian(plain.AsSpan((int)at));
            uint size = BinaryPrimitives.ReadUInt32LittleEndian(plain.AsSpan((int)at + 8));
            if (plain.AsSpan((int)at + 12, 20).IndexOfAnyExcept((byte)0) >= 0) { problem = $"block at 0x{at:X}: header bytes 12-31 are not zero"; return null; }
            at += 0x20 + size;
            types.Add(type);
            if (types.Count > 64) { problem = "more than 64 blocks"; return null; }
        }
        if (at != end) { problem = $"block chain ends at 0x{at:X}, data ends at 0x{end:X}"; return null; }
        return types;
    }

    static string MapOfRecord(byte[] h, int rec)
    {
        uint v = U32(h, rec + 0x154 + L.SumMap); // decimal AABBCCDD: 10020000 = m10_02
        return $"m{v / 1000000:D2}_{v / 10000 % 100:D2}";
    }

    SlotWorldState State(Ds2SaveFile file, int slot, GameCharacter ch)
    {
        var c = file.Character(slot)!; var h = file.Header!;
        float F(int o) => BinaryPrimitives.ReadSingleLittleEndian(c.AsSpan(o));
        uint pm = U32(c, PositionMap);
        var notes = new List<string>
        {
            $"position candidate +0x{Position:X}: ({F(Position):0.0}, {F(Position + 4):0.0}, {F(Position + 8):0.0}) in packed map 0x{pm:X8} (m{pm >> 24:D2}_{(pm >> 16) & 0xFF:D2})",
            $"bloodstain: {U32(c, BloodstainSouls)} souls, map 0x{U32(c, BloodstainMap):X8}; deaths +0x6C {U32(c, L.Deaths)} / +0xBC {U32(c, L.DeathsMirror)}",
            $"class byte +0x404 = {c[L.StartingClass]}; playthrough +0x408 = {BinaryPrimitives.ReadUInt16LittleEndian(c.AsSpan(L.Playthrough))}",
            $"record bytes +0x154+0x84..0x93: {Convert.ToHexString(h, Rec000(slot) + 0x154 + 0x84, 16)}",
        };
        return SlotWorldState.From(ch, ClassName(c[L.StartingClass]), MapOfRecord(h, Rec000(slot)), notes);
    }

    static string? ClassName(int id) => id switch
    {
        1 => "Warrior", 2 => "Knight", 4 => "Bandit", 6 => "Cleric", 7 => "Sorcerer", 8 => "Explorer", 9 => "Swordsman", 10 => "Deprived", _ => null,
    };

    // ------------------------------------------------------------------ templates

    public IReadOnlyList<TemplateCandidate> FindTemplates(string savePath) => FindTemplatesIn(Ds2SaveFile.Open(savePath));

    List<TemplateCandidate> FindTemplatesIn(Ds2SaveFile file)
    {
        var list = new List<TemplateCandidate>();
        for (int s = 1; s <= L.SlotCount; s++)
        {
            if (!Ds2SaveReader.IsSlotOccupied(file, s)) continue;
            try
            {
                var ch = _reader.ReadSlot(file, s);
                if (ch == null) continue;
                var r = TemplateProblems(file, s, ch);
                list.Add(new TemplateCandidate(s, ch.Name, r.Count == 0, r, State(file, s, ch)));
            }
            catch (Exception ex) when (ex is InvalidDataException or ArgumentException or IndexOutOfRangeException)
            { list.Add(new TemplateCandidate(s, "?", false, [$"does not read: {ex.Message}"], null)); }
        }
        return list.OrderBy(c => c.Usable ? 0 : 1).ThenBy(c => c.State?.PlayTimeSeconds ?? int.MaxValue).ToList();
    }

    /// <summary>Every reason the slot is not a fresh, created DS2 character (empty = usable). provision-ds2.md 5.2.</summary>
    static List<string> TemplateProblems(Ds2SaveFile file, int slot, GameCharacter ch)
    {
        var p = new List<string>();
        var c = file.Character(slot)!; var w = file.World(slot); var h0 = file.Header!; var h22 = file.Entry(L.Header2Entry);
        if (file.Problems.Count > 0) p.Add("the save container does not validate: " + string.Join("; ", file.Problems));
        if (w == null || h22 == null) { p.Add("world entry or USER_DATA022 missing"); return p; }
        if (WalkBlocks(c, out var pc) == null) p.Add($"character entry block chain: {pc}");
        if (WalkBlocks(w, out var pw) == null) p.Add($"world entry block chain: {pw}");
        if (ch.Name.Length == 0) p.Add("no name: character creation has not run (a pre-creation slot)");
        int sum = ch.Stats.Sum(s => s.Value);
        if (ch.SoulLevel != sum - 53) p.Add($"SL {ch.SoulLevel} != sum of attributes - 53 ({sum - 53}): not a normally created character");
        if (ClassName(c[L.StartingClass]) == null) p.Add($"class byte {c[L.StartingClass]} is not a DS2 class");
        if (ReadName(h22, Rec022(slot) + 0x154 + L.SumName) != ch.Name) p.Add("the USER_DATA022 record does not hold the character's name");
        if (ch.PlayTimeSeconds is not int t || t >= FreshMaxSeconds) p.Add($"played {ch.PlayTimeSeconds?.ToString() ?? "?"} s (a template must be under {FreshMaxSeconds} s)");
        if (U32(c, L.Deaths) != 0 || U32(c, L.DeathsMirror) != 0) p.Add($"deaths {U32(c, L.Deaths)}/{U32(c, L.DeathsMirror)} (must be 0)");
        if (U32(c, BloodstainSouls) != 0 || U32(c, BloodstainMap) != 0xFFFFFFFF) p.Add($"has a bloodstain ({U32(c, BloodstainSouls)} souls in 0x{U32(c, BloodstainMap):X8})");
        if (ch.NewGamePlus is not 0) p.Add($"NG+ {ch.NewGamePlus?.ToString() ?? "unknown"} (must be 0)");
        if (ch.BossesDefeated.Count > 0) p.Add($"{ch.BossesDefeated.Count} boss(es) defeated");
        if (ch.BonfiresLit.Count > FreshMaxBonfires) p.Add($"{ch.BonfiresLit.Count} bonfires lit (a template lights at most {FreshMaxBonfires})");
        return p;
    }

    public SlotTemplate Capture(string savePath, int slot)
    {
        if (slot is < 1 or > L.SlotCount) throw new TemplateRefusedException($"slot {slot} is outside 1-{L.SlotCount}");
        byte[] raw = Sl2Io.ReadAllShared(savePath);
        var file = Ds2SaveFile.Parse(raw, savePath);
        var ch = _reader.ReadSlot(file, slot) ?? throw new TemplateRefusedException($"DS2 slot {slot} holds no character");
        var problems = TemplateProblems(file, slot, ch);
        if (problems.Count > 0) throw new TemplateRefusedException($"DS2 slot {slot} '{ch.Name}' is not a fresh character: {string.Join("; ", problems)}");
        var parts = new Dictionary<string, byte[]>
        {
            [PartCharacter] = (byte[])file.Character(slot)!.Clone(),
            [PartWorld] = (byte[])file.World(slot)!.Clone(),
            [PartRecord000] = file.Header!.AsSpan(Rec000(slot), RecordSize).ToArray(),
            [PartRecord022] = file.Entry(L.Header2Entry)!.AsSpan(Rec022(slot), RecordSize).ToArray(),
        };
        var notes = new List<string>
        {
            "no SteamID, options or regulation (USER_DATA000 block 3, USER_DATA021) are part of a DS2 template; the slot takes the target file's account",
        };
        if (ch.BonfiresLit.Any(b => b >= 40000)) notes.Add($"the template's world holds Echoes of Lordran state (bonfire(s) {string.Join(", ", ch.BonfiresLit.Where(b => b >= 40000))}): it assumes the mod");
        return new SlotTemplate
        {
            Game = Game.Ds2,
            Kind = "fresh",
            SourceFileName = Path.GetFileName(savePath),
            SourceSha256 = SlotTemplate.Sha(raw),
            SourceSlot = slot,
            CapturedUtc = DateTimeOffset.UtcNow,
            Character = State(file, slot, ch),
            Parts = parts,
            PartSha256 = SlotTemplate.Hashes(parts),
            Notes = notes,
        };
    }

    static string? TemplatePartsProblem(SlotTemplate t)
    {
        if (t.Game != Game.Ds2) return $"template is for {t.Game}, not DS2";
        try { t.Validate(); } catch (InvalidDataException ex) { return ex.Message; }
        var c = t.Part(PartCharacter); var w = t.Part(PartWorld); var r0 = t.Part(PartRecord000); var r22 = t.Part(PartRecord022);
        if (r0.Length != RecordSize || r22.Length != RecordSize) return "template records are not 0x1F0 bytes";
        if (WalkBlocks(c, out var pc) == null) return $"template character entry: {pc}";
        if (WalkBlocks(w, out var pw) == null) return $"template world entry: {pw}";
        if (BinaryPrimitives.ReadUInt16LittleEndian(r0.AsSpan(0x154 + L.SumSoulLevel)) == 0) return "template record has SL 0 (an empty slot)";
        string name = ReadName(c, L.Name);
        if (name.Length == 0 || ReadName(r0, 0x154 + L.SumName) != name || ReadName(r22, 0x154 + L.SumName) != name) return "template name differs between the entry and its records";
        return null;
    }

    // ------------------------------------------------------------------ provision

    public ProvisionResult Provision(string inputPath, string outputPath, SlotTemplate? template, int? slot = null)
    {
        var problems = new List<string>(); var warnings = new List<string>(); var checks = new List<string>();
        ProvisionResult Refuse(ProvisionAsk ask = ProvisionAsk.None, int? s = null, string? askText = null) => new()
        {
            Ok = false, Game = Game.Ds2, OutputPath = outputPath, Slot = s ?? slot, Checks = checks, Problems = problems, Warnings = warnings,
            Ask = ask, AskUser = ask == ProvisionAsk.None ? null : askText ?? SlotProvisioners.AskText(ask, Game.Ds2, inputPath),
        };
        try
        {
            if (string.IsNullOrWhiteSpace(inputPath) || string.IsNullOrWhiteSpace(outputPath)) { problems.Add("input and output paths are required"); return Refuse(); }
            if (ProvisionIo.SamePathProblem(inputPath, outputPath) is { } same) { problems.Add(same); return Refuse(); }
            if (!File.Exists(inputPath)) { problems.Add($"{inputPath} does not exist"); return Refuse(ProvisionAsk.StartGameOnce); }

            byte[] raw = Sl2Io.ReadAllShared(inputPath);
            Ds2SaveFile file; Ds2SaveContainer box;
            try { file = Ds2SaveFile.Parse(raw, inputPath); box = Ds2SaveContainer.Locate(raw); }
            catch (Exception ex) when (ex is InvalidDataException or ArgumentException or IndexOutOfRangeException or EndOfStreamException)
            { problems.Add($"input is not a DS2 SotFS save that validates: {ex.Message}"); return Refuse(ProvisionAsk.StartGameOnce); }
            if (file.Problems.Count > 0 || box.Problems.Count > 0)
            { problems.AddRange(file.Problems.Concat(box.Problems).Select(p => "input container: " + p)); return Refuse(); }
            var h0 = file.Header!; var h22 = file.Entry(L.Header2Entry);
            if (h22 == null) { problems.Add("USER_DATA022 (second Data List copy) is missing"); return Refuse(); }
            foreach (var (n, h, b) in new[] { (L.HeaderEntry, h0, L.SummaryBlock), (L.Header2Entry, h22, L.Summary2Block) })
                if (U32(h, b) != 4 || U32(h, b + 8) != 0x1370 || U32(h, b + 0x24) != L.SlotCount)
                { problems.Add($"{n}: the Data List block is not (4, *, 0x1370) with 10 slots at +0x{b:X}; the record layout does not validate"); return Refuse(); }
            checks.Add($"input container: {file.EntryNames.Count} entries, every MD5 valid, each blob found exactly once; both Data List blocks (type 4, 0x1370, 10 slots) located");

            // ---- template
            if (template == null)
            {
                problems.Add("no DS2 template is stored: the launcher needs one fresh, game-written DS2 character to clone");
                var cand = FindTemplatesIn(file).FirstOrDefault(c => c.Usable);
                return cand != null
                    ? Refuse(ProvisionAsk.ConfirmTemplate, askText: SlotProvisioners.AskText(ProvisionAsk.ConfirmTemplate, Game.Ds2, inputPath, cand))
                    : Refuse(ProvisionAsk.CreateFreshCharacter);
            }
            if (TemplatePartsProblem(template) is { } tp) { problems.Add($"template refused: {tp}"); return Refuse(ProvisionAsk.ReplaceTemplate); }
            checks.Add($"template: '{template.Character.Name}' ({template.Character.ClassName}) from {template.SourceFileName} slot {template.SourceSlot}; part hashes, block chains and record names valid");

            // ---- target slot
            int d;
            if (slot is int asked)
            {
                if (asked is < 1 or > L.SlotCount) { problems.Add($"slot {asked} is outside 1-{L.SlotCount}"); return Refuse(); }
                if (!IsNeverUsed(file, asked))
                {
                    problems.Add(Ds2SaveReader.IsSlotOccupied(file, asked)
                        ? $"DS2 slot {asked} holds a character; a provisioner only fills an empty slot and never touches another character"
                        : $"DS2 slot {asked} is not empty: its Data List record is not all zero (a pre-creation or deleted slot); it is never overwritten");
                    return Refuse();
                }
                d = asked;
            }
            else
            {
                var free = EmptySlots(file);
                if (free.Count == 0) { problems.Add("no never-created DS2 slot is left"); return Refuse(ProvisionAsk.FreeSlot); }
                d = free[0];
            }
            string cName = L.CharacterEntry(d), wName = L.WorldEntry(d);
            byte[] c0 = file.Character(d)!, w0 = file.World(d)!;
            var tc = template.Part(PartCharacter); var tw = template.Part(PartWorld);
            if (tc.Length != c0.Length || tw.Length != w0.Length)
            { problems.Add($"template entry sizes ({tc.Length}/{tw.Length}) differ from this file's ({c0.Length}/{w0.Length}): another game version"); return Refuse(ProvisionAsk.ReplaceTemplate); }
            checks.Add($"target slot {d}: both Data List records all zero, no character (never created); entry sizes match the template");

            // ---- build
            byte[] c1 = (byte[])tc.Clone(), w1 = (byte[])tw.Clone(), h0n = (byte[])h0.Clone(), h22n = (byte[])h22.Clone();
            template.Part(PartRecord000).CopyTo(h0n, Rec000(d));
            template.Part(PartRecord022).CopyTo(h22n, Rec022(d));
            // Play time exists only in the two records (provision-ds2.md 1.1): a new copy starts at 0:00.
            BinaryPrimitives.WriteUInt32LittleEndian(h0n.AsSpan(Rec000(d) + 0x154 + L.SumPlayTime), 0);
            BinaryPrimitives.WriteUInt32LittleEndian(h22n.AsSpan(Rec022(d) + 0x154 + L.SumPlayTime), 0);
            checks.Add($"built: {cName} and {wName} = the template's entries byte for byte; record {d} = the template's in both copies, play time {template.Character.PlayTimeSeconds} s -> 0");

            if (!ProvisionIo.OnlyInside(h0, h0n, [(Rec000(d), Rec000(d) + RecordSize)], out var f0) ||
                !ProvisionIo.OnlyInside(h22, h22n, [(Rec022(d), Rec022(d) + RecordSize)], out f0))
            { problems.Add($"internal: a Data List copy changed outside record {d} (at {f0})"); return Refuse(); }

            // ---- write
            var built = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase) { [L.HeaderEntry] = h0n, [cName] = c1, [wName] = w1, [L.Header2Entry] = h22n };
            byte[] outRaw = (byte[])raw.Clone();
            foreach (var (n, plain) in built)
            {
                if (!box.Blobs.TryGetValue(n, out var blob)) { problems.Add($"{n} not located in the file"); return Refuse(); }
                byte[] enc = Ds2SaveContainer.Encrypt(raw, blob.Offset, blob.Length, plain);
                enc.CopyTo(outRaw, blob.Offset);
            }
            ProvisionIo.WriteNew(outputPath, outRaw);

            // ---- verify
            var fails = new List<string>();
            SlotWorldState? starts = null;
            try { starts = Verify(outputPath, raw, file, box, d, built, template, checks, fails); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { fails.Add($"verification threw {ex.GetType().Name}: {ex.Message}"); }
            if (fails.Count > 0)
            {
                problems.AddRange(fails.Select(x => "verification failed: " + x));
                problems.Add($"the provisioned file did not verify and was {ProvisionIo.Reject(outputPath)}");
                return Refuse(s: d);
            }
            warnings.Add("a cloned DS2 slot has not been loaded in the game yet; er-save-manager warns that a never-created slot may stay blank on the load screen (provision-ds2.md 3.4, in-game check 1)");
            warnings.Add($"the new slot starts with the template's class ({template.Character.ClassName}), look and world: {template.Character.BonfiresLit.Count} bonfire(s) lit, {template.Character.BossesDefeated.Count} bosses, map {template.Character.Map}");
            warnings.AddRange(template.Notes.Where(n => n.Contains("Echoes", StringComparison.Ordinal)));
            warnings.Add(SlotProvisioners.OnlineRule);
            return new ProvisionResult
            {
                Ok = true, Game = Game.Ds2, TemplateId = template.Id, OutputPath = outputPath, Slot = d,
                ChangedEntries = built.Keys.Order(StringComparer.OrdinalIgnoreCase).ToList(),
                Checks = checks, Problems = problems, Warnings = warnings, StartsWith = starts, ContinueReady = true,
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            problems.Add($"nothing provisioned: {ex.GetType().Name}: {ex.Message}");
            return Refuse();
        }
    }

    SlotWorldState Verify(string outputPath, byte[] inRaw, Ds2SaveFile inFile, Ds2SaveContainer inBox, int d, Dictionary<string, byte[]> built,
        SlotTemplate template, List<string> checks, List<string> fails)
    {
        byte[] outRaw = File.ReadAllBytes(outputPath);
        if (outRaw.Length != inRaw.Length) { fails.Add($"output is {outRaw.Length} bytes, input {inRaw.Length}"); return template.Character; }
        int outside = ByteDiff.CountOutside(inRaw, outRaw, built.Keys.Select(n => inBox.Blobs[n]).Select(b => ((long)b.Offset, (long)b.Offset + b.Length)));
        if (outside > 0) fails.Add($"{outside} bytes outside the four provisioned entries changed");
        foreach (var n in built.Keys)
        {
            var b = inBox.Blobs[n];
            if (!inRaw.AsSpan(b.Offset + 16, 16).SequenceEqual(outRaw.AsSpan(b.Offset + 16, 16))) fails.Add($"{n}: IV changed");
        }
        var outFile = Ds2SaveFile.Parse(outRaw, outputPath);
        if (outFile.Problems.Count > 0) fails.AddRange(outFile.Problems.Select(p => "output container: " + p));
        int same = 0;
        foreach (var n in inFile.EntryNames)
        {
            var a = inFile.Entry(n)!; var b = outFile.Entry(n);
            if (b == null) { fails.Add($"{n} missing in the output"); continue; }
            if (built.TryGetValue(n, out var want)) { if (!b.AsSpan().SequenceEqual(want)) fails.Add($"{n} does not decrypt to the built plaintext"); }
            else if (!a.AsSpan().SequenceEqual(b)) fails.Add($"{n} was not edited but decrypts differently");
            else same++;
        }
        if (fails.Count == 0) checks.Add($"output: same length, every byte outside {string.Join(" + ", built.Keys)} identical, IVs kept, every MD5 valid; {same} other entries decrypt byte-identical");

        var after = _reader.ReadSlot(outFile, d);
        if (after == null) { fails.Add($"slot {d} does not read as a character"); return template.Character; }
        var st = State(outFile, d, after);
        var diff = template.Character.DiffersFrom(st, nameof(SlotWorldState.PlayTimeSeconds));
        if (diff.Count > 0) fails.Add($"slot {d} does not read as the template: {string.Join("; ", diff)}");
        if (after.PlayTimeSeconds != 0) fails.Add($"play time reads {after.PlayTimeSeconds}, not 0");
        // The attunement note only says what was read (added in 6b0b6f5): a template stored before it never lists it, and every
        // provisioned slot of a template with attuned spells failed here (2026-11-08, Michael's Sorcerer template).
        var newWarn = after.Warnings.Except(template.Character.ReaderWarnings)
            .Where(w => !w.StartsWith(Ds2SaveReader.AttunedSpellsNote, StringComparison.Ordinal)).ToList();
        if (newWarn.Count > 0) fails.Add($"the reader warns about the new slot: {string.Join(" | ", newWarn)}");
        var o1 = ReadAll(outFile).Where(x => x.Slot != d).Select(Sig).ToList();
        if (!ReadAll(inFile).Select(Sig).SequenceEqual(o1)) fails.Add("the other characters do not read as before");
        if (fails.Count == 0) checks.Add($"re-read: slot {d} reads as the template '{after.Name}' (stats, SL, souls, deaths, NG+, bosses, {after.BonfiresLit.Count} bonfires, {st.Inventory.Count} items), play time 0, no new reader warning; the other {o1.Count} character(s) read as before");
        return st;
    }

    IEnumerable<GameCharacter> ReadAll(Ds2SaveFile f)
    {
        for (int s = 1; s <= L.SlotCount; s++) { var c = _reader.ReadSlot(f, s); if (c != null) yield return c; }
    }

    static string Sig(GameCharacter c) => System.Text.Json.JsonSerializer.Serialize(c with { Warnings = [] });

    static string ReadName(byte[] b, int at)
    {
        var sb = new StringBuilder();
        for (int i = 0; i <= L.NameMaxChars && at + 2 * i + 2 <= b.Length; i++)
        {
            char ch = (char)BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(at + 2 * i));
            if (ch == 0) break;
            sb.Append(ch);
        }
        return sb.ToString();
    }

    static uint U32(byte[] b, int at) => BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(at));
}

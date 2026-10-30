using System.Buffers.Binary;
using System.Numerics;
using DSCollection.Core.Common;
using DSCollection.Core.Model;
using L = DSCollection.Core.Games.Dsr.DsrSaveLayout;

namespace DSCollection.Core.Games.Dsr;

/// <summary>
/// Creates a DSR character in an empty slot of a NEW copy of a DRAKS0005.sl2 by cloning a fresh, game-written slot (the
/// template), so that <see cref="DsrSaveWriter"/> can then write the master over it. Evidence: docs/research/provision-dsr.md
/// (E1-E6) and docs/research/provision.md. In short (all observed on Michael's file; what the game does with it is an in-game
/// check):
///  - an empty slot is a zero-filled USER_DATA00(n-1) with menu occupancy byte 0;
///  - the character entry holds the whole character AND world state; no account id anywhere in the file;
///  - the six edits: entry (re-encrypted with that entry's own IV), occupancy byte USER_DATA010 +0xB4+n, the aligned 400-byte
///    menu record at +0xC4+400n, the per-character serial (entry +0x16C = record +0x188, set to max + 1), a unique newest save
///    stamp (entry +0x1A0), and the last-played byte +0x49 only when the new slot is the next one after the last character.
/// Only USER_DATA00(n-1) and USER_DATA010 change; every other byte of the file is copied. The output is re-read and checked.
/// </summary>
public sealed class DsrSlotProvisioner : ISlotProvisioner
{
    /// <summary>Decrypted entry size: length prefix + 0x60000 data + 12 padding bytes (EntryStride - MD5 - IV).</summary>
    public const int EntryPlainLength = L.EntryStride - 32;
    /// <summary>u32 per-character serial in the entry (observed 1..5 on Michael's file, 57 on the DSRSave sample; equals the record's).</summary>
    public const int Serial = 0x16C;
    /// <summary>The same serial in the 400-byte menu record.</summary>
    public const int RecordSerial = 0x188;
    /// <summary>Entry header: u32 0x47 at +0x04, u32 map id at +0x08 (00 00 01 12 = m18_01), u32 play time in ms at +0x0C.</summary>
    public const int HeaderMagic = 0x04, HeaderMap = 0x08, HeaderPlayMs = 0x0C;
    public const uint HeaderMagicValue = 0x47;
    /// <summary>The Undead Asylum (m18_01), where a new DSR character starts (HAVAL and Achilles).</summary>
    public const uint AsylumMap = 0x12010000;
    /// <summary>A template must be younger than this (HAVAL 11.8 s, Achilles 95.8 s). provision-dsr.md "Template validation".</summary>
    public const int FreshMaxMs = 5 * 60 * 1000;
    const long OneSecond = 10_000_000;
    static ReadOnlySpan<byte> VersionText => "1.03.1"u8;

    public const string PartEntry = "entry", PartRecord = "record";

    readonly DsrSaveReader _reader;

    public DsrSlotProvisioner(DsrItemNames? names = null) => _reader = new DsrSaveReader(names);

    public Game Game => Game.Dsr;

    // ------------------------------------------------------------------ slot state

    static int RecordAt(int slot) => L.MenuRecordBase + L.MenuRecordStride * (slot - 1);

    /// <summary>True when the slot's occupancy byte is 0 AND its entry data is all zero (a never-used slot, as the game made it).</summary>
    public static bool IsNeverUsed(DsrSaveFile file, int slot)
    {
        var c = file.Character(slot); var m = file.Menu;
        if (c == null || m == null || c.Length != EntryPlainLength) return false;
        return m[L.MenuOccupancy + slot - 1] == 0 && c.AsSpan(4, L.ExpectedDataLength).IndexOfAnyExcept((byte)0) < 0;
    }

    public IReadOnlyList<int> EmptySlots(string savePath) => EmptySlots(DsrSaveFile.Open(savePath));

    /// <summary>Never-used slots, preferred first: the one right after the last character (its Continue can be set), then the rest in order.</summary>
    public static IReadOnlyList<int> EmptySlots(DsrSaveFile file)
    {
        var free = Enumerable.Range(1, L.SlotCount).Where(s => IsNeverUsed(file, s)).ToList();
        int highest = Enumerable.Range(1, L.SlotCount).Where(s => DsrSaveReader.IsSlotOccupied(file, s)).DefaultIfEmpty(0).Max();
        if (free.Contains(highest + 1)) { free.Remove(highest + 1); free.Insert(0, highest + 1); }
        return free;
    }

    /// <summary>The ten u32 (offset, size) pairs of the entry header, +0x10..+0x5F.</summary>
    static (int Off, int Size)[] Sections(byte[] c)
    {
        var p = new (int, int)[10];
        for (int i = 0; i < 10; i++) p[i] = ((int)U32(c, 0x10 + 8 * i), (int)U32(c, 0x14 + 8 * i));
        return p;
    }

    /// <summary>
    /// The entry header's section table chains as on all 5 of Michael's characters (provision-dsr.md E4.2): A and B start at
    /// 0x5C; B + 0x40 = D; D (0x8E) -> E (8) -> C (0x40); A -> F (0x16D01) -> G -> H; H.size = G.size + 0x50; H + 0x50 = I
    /// (0x20004) -> J (0x2C); +0x60 = 0. Returns the first rule that fails, or null.
    /// </summary>
    public static string? SectionTableProblem(byte[] c)
    {
        if (c.Length < 0x60) return "entry too short";
        var s = Sections(c);
        int End(int i) => s[i].Off + s[i].Size;
        if (U32(c, HeaderMagic) != HeaderMagicValue) return $"header +0x04 reads 0x{U32(c, HeaderMagic):X}, not 0x47";
        if (s[0].Off != 0x5C || s[1].Off != 0x5C) return "sections A/B do not start at 0x5C";
        if (End(1) + 0x40 != s[3].Off) return "B + 0x40 is not D";
        if (s[3].Size != 0x8E || End(3) != s[4].Off || s[4].Size != 8 || End(4) != s[2].Off || s[2].Size != 0x40) return "D -> E -> C does not chain";
        if (End(0) != s[5].Off || s[5].Size != 0x16D01) return "A -> F (0x16D01) does not chain";
        if (End(5) != s[6].Off || End(6) != s[7].Off) return "F -> G -> H does not chain";
        if (s[7].Size != s[6].Size + 0x50 || s[7].Off + 0x50 != s[8].Off) return "H does not cover G + 0x50, or H + 0x50 is not I";
        if (s[8].Size != 0x20004 || End(8) != s[9].Off || s[9].Size != 0x2C) return "I (0x20004) -> J (0x2C) does not chain";
        if (U32(c, 0x60) != 0) return "+0x60 (after the table) is not 0";
        if (End(9) > c.Length - 4) return "section J runs past the entry";
        return null;
    }

    static string MapName(uint id) => $"m{(id >> 24) & 0xFF:D2}_{(id >> 16) & 0xFF:D2}";

    SlotWorldState State(DsrSaveFile file, int slot, GameCharacter ch)
    {
        var c = file.Character(slot)!;
        var d = _reader.ReadDetails(file, slot);
        var notes = new List<string>
        {
            $"entry header: map {MapName(U32(c, HeaderMap))} (0x{U32(c, HeaderMap):X8}), play time {U32(c, HeaderPlayMs)} ms",
            $"serial +0x16C = {U32(c, Serial)}; save stamp {Stamp(c)}",
        };
        var s = Sections(c);
        if (SectionTableProblem(c) == null)
        {
            int bits = 0;
            for (int i = s[5].Off; i < s[5].Off + s[5].Size; i++) bits += BitOperations.PopCount(c[i]);
            notes.Add($"set bits in world section F (0x{s[5].Off:X}, 0x16D01 bytes: event flags and world state) = {bits}; variable sections G 0x{s[6].Size:X}, B 0x{s[1].Size:X}");
            // Position: 3 floats at H + 4 (provision-dsr.md E4.3; meaning inferred, no source).
            float F(int o) => BinaryPrimitives.ReadSingleLittleEndian(c.AsSpan(o));
            notes.Add($"position candidate (H + 4): ({F(s[7].Off + 4):0.00}, {F(s[7].Off + 8):0.00}, {F(s[7].Off + 12):0.00})");
        }
        if (d != null) notes.Add($"class {d.ClassName}, gender byte {d.Gender}, humanity {d.Humanity}, covenant {d.Covenant}, souls earned {d.SoulsEarned}");
        return SlotWorldState.From(ch, d?.ClassName, MapName(U32(c, HeaderMap)), notes);
    }

    static string Stamp(byte[] c)
    {
        long ft = BinaryPrimitives.ReadInt64LittleEndian(c.AsSpan(L.SaveTimestamp));
        try { return DateTime.FromFileTimeUtc(ft).ToString("yyyy-MM-dd HH:mm:ss") + "Z"; } catch (ArgumentOutOfRangeException) { return $"0x{ft:X}"; }
    }

    // ------------------------------------------------------------------ templates

    /// <summary>Every occupied slot judged as a template, youngest usable first.</summary>
    public IReadOnlyList<TemplateCandidate> FindTemplates(string savePath) => FindTemplatesIn(DsrSaveFile.Open(savePath));

    /// <summary>Every reason slot <paramref name="slot"/> is not a fresh template (empty = usable). provision-dsr.md "Template validation".</summary>
    List<string> TemplateProblems(DsrSaveFile file, int slot, GameCharacter ch)
    {
        var p = new List<string>();
        var c = file.Character(slot)!; var m = file.Menu!;
        int rec = RecordAt(slot);
        if (c.Length != EntryPlainLength || BinaryPrimitives.ReadInt32LittleEndian(c) != L.ExpectedDataLength) p.Add("entry is not 0x60010 bytes with length prefix 0x60000");
        if (file.Problems.Count > 0) p.Add("the save container does not validate: " + string.Join("; ", file.Problems));
        if (DsrSaveReader.FindAnchor(c) != L.Anchor) p.Add("character block is not at the fixed offsets the writer uses");
        if (DsrSaveReader.FindInventoryBase(c, out bool fb) != L.InventoryBase || fb) p.Add("inventory array is not at the fixed offset");
        if (SectionTableProblem(c) is { } sp) p.Add("entry section table: " + sp);
        if (!c.AsSpan(L.SaveVersionText, VersionText.Length).SequenceEqual(VersionText)) p.Add("save version text at +0x1A8 is not 1.03.1 (another game version)");
        if (U32(c, Serial) != U32(m, rec + RecordSerial)) p.Add($"serial +0x16C ({U32(c, Serial)}) differs from menu record +0x188 ({U32(m, rec + RecordSerial)})");
        if (DsrSaveReader.ReadName(m, rec + L.MenuName) != ch.Name || U32(m, rec + L.MenuSoulLevel) != (uint)ch.SoulLevel || U32(m, rec + L.MenuSoulsEarned) != U32(c, L.SoulsEarned))
            p.Add("menu record does not hold the character's name, SL and souls earned");
        // Freshness (a played slot would bring its world along: provision-dsr.md (a) "Comes along").
        if (U32(c, HeaderMap) != AsylumMap) p.Add($"saved in {MapName(U32(c, HeaderMap))}, not the Undead Asylum m18_01 (not a new character)");
        if (U32(c, HeaderPlayMs) >= FreshMaxMs) p.Add($"played {U32(c, HeaderPlayMs) / 1000} s (a template must be under {FreshMaxMs / 1000} s)");
        if (ch.Deaths is not 0) p.Add($"deaths {ch.Deaths?.ToString() ?? "unknown"} (must be 0)");
        if (ch.NewGamePlus is not 0) p.Add($"NG+ {ch.NewGamePlus?.ToString() ?? "unknown"} (must be 0)");
        if (ch.BossesDefeated.Count > 0) p.Add($"{ch.BossesDefeated.Count} boss(es) defeated");
        return p;
    }

    public SlotTemplate Capture(string savePath, int slot)
    {
        if (slot is < 1 or > L.SlotCount) throw new TemplateRefusedException($"slot {slot} is outside 1-{L.SlotCount}");
        byte[] raw = Sl2Io.ReadAllShared(savePath);
        var file = DsrSaveFile.Parse(raw, savePath);
        if (!DsrSaveReader.IsSlotOccupied(file, slot)) throw new TemplateRefusedException($"DSR slot {slot} holds no character");
        var ch = _reader.ReadSlot(file, slot) ?? throw new TemplateRefusedException($"DSR slot {slot} does not read");
        var problems = TemplateProblems(file, slot, ch);
        if (problems.Count > 0) throw new TemplateRefusedException($"DSR slot {slot} '{ch.Name}' is not a fresh character: {string.Join("; ", problems)}");
        var parts = new Dictionary<string, byte[]>
        {
            [PartEntry] = (byte[])file.Character(slot)!.Clone(),
            [PartRecord] = file.Menu!.AsSpan(RecordAt(slot), L.MenuRecordStride).ToArray(),
        };
        return new SlotTemplate
        {
            Game = Game.Dsr,
            Kind = "fresh",
            SourceFileName = Path.GetFileName(savePath),
            SourceSha256 = SlotTemplate.Sha(raw),
            SourceSlot = slot,
            CapturedUtc = DateTimeOffset.UtcNow,
            Character = State(file, slot, ch),
            Parts = parts,
            PartSha256 = SlotTemplate.Hashes(parts),
            Notes = ["DSR has no account binding (provision-dsr.md E1.4): the template fits any DRAKS0005.sl2 of game version 1.03.1"],
        };
    }

    /// <summary>Structural checks of a template's parts (they are re-checked on every provision, not only at capture).</summary>
    static string? TemplatePartsProblem(SlotTemplate t)
    {
        if (t.Game != Game.Dsr) return $"template is for {t.Game}, not DSR";
        try { t.Validate(); } catch (InvalidDataException ex) { return ex.Message; }
        var c = t.Part(PartEntry); var r = t.Part(PartRecord);
        if (c.Length != EntryPlainLength || BinaryPrimitives.ReadInt32LittleEndian(c) != L.ExpectedDataLength) return "template entry is not 0x60010 bytes with length prefix 0x60000";
        if (r.Length != L.MenuRecordStride) return $"template menu record is {r.Length} bytes, not {L.MenuRecordStride}";
        if (DsrSaveReader.FindAnchor(c) != L.Anchor) return "template character block is not at the fixed offsets";
        if (SectionTableProblem(c) is { } sp) return "template section table: " + sp;
        if (!c.AsSpan(L.SaveVersionText, VersionText.Length).SequenceEqual(VersionText)) return "template version text is not 1.03.1";
        if (U32(c, Serial) != U32(r, RecordSerial)) return "template serial and record serial differ";
        if (DsrSaveReader.ReadName(r, L.MenuName) != DsrSaveReader.ReadName(c, L.Name)) return "template record name differs from its entry";
        return null;
    }

    // ------------------------------------------------------------------ provision

    public ProvisionResult Provision(string inputPath, string outputPath, SlotTemplate? template, int? slot = null)
    {
        var problems = new List<string>(); var warnings = new List<string>(); var checks = new List<string>();
        ProvisionResult Refuse(ProvisionAsk ask = ProvisionAsk.None, int? s = null, string? askText = null) => new()
        {
            Ok = false, Game = Game.Dsr, OutputPath = outputPath, Slot = s ?? slot, Checks = checks, Problems = problems, Warnings = warnings,
            Ask = ask, AskUser = ask == ProvisionAsk.None ? null : askText ?? SlotProvisioners.AskText(ask, Game.Dsr, inputPath),
        };
        try
        {
            if (string.IsNullOrWhiteSpace(inputPath) || string.IsNullOrWhiteSpace(outputPath)) { problems.Add("input and output paths are required"); return Refuse(); }
            if (ProvisionIo.SamePathProblem(inputPath, outputPath) is { } same) { problems.Add(same); return Refuse(); }
            if (!File.Exists(inputPath)) { problems.Add($"{inputPath} does not exist"); return Refuse(ProvisionAsk.StartGameOnce); }

            byte[] raw = Sl2Io.ReadAllShared(inputPath);
            DsrSaveFile file; DsrSaveContainer box;
            try { file = DsrSaveFile.Parse(raw, inputPath); box = DsrSaveContainer.Parse(raw); }
            catch (Exception ex) when (ex is InvalidDataException or ArgumentException or IndexOutOfRangeException or EndOfStreamException)
            { problems.Add($"input is not a DSR save that validates: {ex.Message}"); return Refuse(ProvisionAsk.StartGameOnce); }
            if (file.Problems.Count > 0 || raw.Length != L.FileSize) { problems.AddRange(file.Problems.Select(p => "input container: " + p)); if (raw.Length != L.FileSize) problems.Add($"input is {raw.Length} bytes, a DSR save is 0x{L.FileSize:X}"); return Refuse(); }
            checks.Add("input container: 11 entries, every MD5 and length prefix valid, entry table matches SoulsFormats");

            // ---- template
            if (template == null)
            {
                problems.Add("no DSR template is stored: the launcher needs one fresh, game-written DSR character to clone");
                var cand = FindTemplatesIn(file).FirstOrDefault(c => c.Usable);
                return cand != null
                    ? Refuse(ProvisionAsk.ConfirmTemplate, askText: SlotProvisioners.AskText(ProvisionAsk.ConfirmTemplate, Game.Dsr, inputPath, cand))
                    : Refuse(ProvisionAsk.CreateFreshCharacter);
            }
            if (TemplatePartsProblem(template) is { } tp) { problems.Add($"template refused: {tp}"); return Refuse(ProvisionAsk.ReplaceTemplate); }
            checks.Add($"template: '{template.Character.Name}' from {template.SourceFileName} slot {template.SourceSlot} ({template.Character.PlayTimeSeconds} s, {template.Character.Map}); part hashes, section table, version 1.03.1 and serial copies valid");

            // ---- target slot
            var occupied = Enumerable.Range(1, L.SlotCount).Where(s => DsrSaveReader.IsSlotOccupied(file, s)).ToList();
            int d;
            if (slot is int asked)
            {
                if (asked is < 1 or > L.SlotCount) { problems.Add($"slot {asked} is outside 1-{L.SlotCount}"); return Refuse(); }
                if (occupied.Contains(asked)) { problems.Add($"DSR slot {asked} holds a character; a provisioner only fills an empty slot and never touches another character"); return Refuse(); }
                if (!IsNeverUsed(file, asked)) { problems.Add($"DSR slot {asked} is marked free but its entry still holds data (a deleted character?); it is never overwritten"); return Refuse(); }
                d = asked;
            }
            else
            {
                var free = EmptySlots(file);
                if (free.Count == 0) { problems.Add("no never-used DSR slot is left"); return Refuse(ProvisionAsk.FreeSlot); }
                d = free[0];
            }
            string entryName = L.CharacterEntry(d);
            var slotEntry = box.Find(entryName)!; var menuEntry = box.Find(L.MenuEntry)!;
            byte[] c0 = file.Character(d)!, m0 = file.Menu!;
            int rec = RecordAt(d);
            checks.Add($"target slot {d}: occupancy byte 0, entry data all zero (never used); occupied slots [{string.Join(",", occupied)}]");

            // ---- build: the six edits
            byte[] c1 = (byte[])template.Part(PartEntry).Clone();
            byte[] m1 = (byte[])m0.Clone();
            // max + 1 over every entry AND every record, so that not even a deleted character's stale record shares it (the
            // DSRSave sample keeps 0x35-0x38 in deleted records beside its live 0x39).
            uint serial = Enumerable.Range(1, L.SlotCount)
                .SelectMany(s => new[] { U32(file.Character(s)!, Serial), U32(m0, RecordAt(s) + RecordSerial) })
                .Where(v => v < 0x10000).DefaultIfEmpty(0u).Max() + 1;
            BinaryPrimitives.WriteUInt32LittleEndian(c1.AsSpan(Serial), serial);
            var stamps = occupied.ToDictionary(s => s, s => BinaryPrimitives.ReadInt64LittleEndian(file.Character(s)!.AsSpan(L.SaveTimestamp)));
            long stamp = stamps.Count > 0 ? stamps.Values.Max() + OneSecond : BinaryPrimitives.ReadInt64LittleEndian(c1.AsSpan(L.SaveTimestamp));
            BinaryPrimitives.WriteInt64LittleEndian(c1.AsSpan(L.SaveTimestamp), stamp);
            template.Part(PartRecord).CopyTo(m1, rec);
            BinaryPrimitives.WriteUInt32LittleEndian(m1.AsSpan(rec + RecordSerial), serial);
            m1[L.MenuOccupancy + d - 1] = 1;
            // Last-played: only in the case all three readings of +0x49 agree (provision-dsr.md E6): the input validates
            // (+0x49 names the one slot with the newest stamp), there is no gap below the new slot, and it is the next one.
            int highest = occupied.DefaultIfEmpty(0).Max();
            bool noGap = occupied.Count == highest;
            int cur = m0[L.MenuLastSlot];
            long newest = stamps.Count > 0 ? stamps.Values.Max() : 0;
            bool inputValidates = stamps.Count > 0 && stamps.Count(kv => kv.Value == newest) == 1 && stamps.Single(kv => kv.Value == newest).Key == cur + 1;
            bool continueReady;
            if (d == highest + 1 && noGap && inputValidates)
            {
                m1[L.MenuLastSlot] = (byte)(d - 1);
                continueReady = true;
                checks.Add($"last-played: +0x49 {cur} -> {d - 1}; slot {d} has the newest stamp, is the highest occupied slot and characters - 1 = {d - 1} (all three readings agree)");
            }
            else
            {
                continueReady = stamps.Count == 0 && cur == d - 1;
                warnings.Add($"last-played byte +0x49 left at {cur}: slot {d} is not the next slot after the last character with no gap (or the file's +0x49 does not validate), so the three readings of +0x49 disagree; the writer will refuse MakeLastPlayed and the title screen's Continue may load another character");
            }
            checks.Add($"serial {serial} (max over all entries and records + 1) in entry +0x{Serial:X} and record +0x{RecordSerial:X}; save stamp {DateTime.FromFileTimeUtc(stamp):yyyy-MM-dd HH:mm:ss}Z (newest + 1 s)");

            // ---- prove the edits: entry = template except serial and stamp; menu differs only in record d, occupancy d, +0x49
            if (!ProvisionIo.OnlyInside(template.Part(PartEntry), c1, [(Serial, Serial + 4), (L.SaveTimestamp, L.SaveTimestamp + 8)], out var f1))
            { problems.Add($"internal: entry differs from the template outside the serial and stamp (at {f1})"); return Refuse(); }
            if (!ProvisionIo.OnlyInside(m0, m1, [(rec, rec + L.MenuRecordStride), (L.MenuOccupancy + d - 1, L.MenuOccupancy + d), (L.MenuLastSlot, L.MenuLastSlot + 1)], out var f2))
            { problems.Add($"internal: menu entry changed outside slot {d}'s record, occupancy byte and +0x49 (at {f2})"); return Refuse(); }

            // ---- write
            byte[] outRaw = (byte[])raw.Clone();
            foreach (var (e, plain) in new[] { (slotEntry, c1), (menuEntry, m1) })
            {
                byte[] enc = DsrSaveContainer.Encrypt(plain, box.Iv(e));
                if (enc.Length != e.Size) { problems.Add($"internal: {e.Name} re-encrypts to {enc.Length} bytes, not {e.Size}"); return Refuse(); }
                enc.CopyTo(outRaw, e.Offset);
            }
            ProvisionIo.WriteNew(outputPath, outRaw);

            // ---- verify the file on disk
            var fails = new List<string>();
            SlotWorldState? starts = null;
            try { starts = Verify(outputPath, raw, file, box, d, c1, m1, template, checks, fails); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { fails.Add($"verification threw {ex.GetType().Name}: {ex.Message}"); }
            if (fails.Count > 0)
            {
                problems.AddRange(fails.Select(x => "verification failed: " + x));
                problems.Add($"the provisioned file did not verify and was {ProvisionIo.Reject(outputPath)}");
                return Refuse(s: d);
            }
            warnings.Add("a cloned DSR slot has not been loaded in the game yet (provision-dsr.md 'Needs in-game check' 1-4)");
            warnings.Add($"the new slot keeps the template's class ({template.Character.ClassName}), gender and face, and its world: {template.Character}");
            warnings.Add(SlotProvisioners.OnlineRule);
            return new ProvisionResult
            {
                Ok = true, Game = Game.Dsr, TemplateId = template.Id, OutputPath = outputPath, Slot = d, ChangedEntries = [entryName, L.MenuEntry],
                Checks = checks, Problems = problems, Warnings = warnings, StartsWith = starts, ContinueReady = continueReady,
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            problems.Add($"nothing provisioned: {ex.GetType().Name}: {ex.Message}");
            return Refuse();
        }
    }

    List<TemplateCandidate> FindTemplatesIn(DsrSaveFile file)
    {
        var list = new List<TemplateCandidate>();
        for (int s = 1; s <= L.SlotCount; s++)
        {
            if (!DsrSaveReader.IsSlotOccupied(file, s)) continue;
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

    SlotWorldState Verify(string outputPath, byte[] inRaw, DsrSaveFile inFile, DsrSaveContainer inBox, int d, byte[] c1, byte[] m1,
        SlotTemplate template, List<string> checks, List<string> fails)
    {
        byte[] outRaw = File.ReadAllBytes(outputPath);
        if (outRaw.Length != inRaw.Length) { fails.Add($"output is {outRaw.Length} bytes, input {inRaw.Length}"); return template.Character; }
        var outBox = DsrSaveContainer.Parse(outRaw);
        string entryName = L.CharacterEntry(d);
        var changed = inBox.Entries.Where(e => e.Name == entryName || e.Name == L.MenuEntry).ToList();
        int outside = ByteDiff.CountOutside(inRaw, outRaw, changed.Select(e => ((long)e.Offset, (long)e.Offset + e.Size)));
        if (outside > 0) fails.Add($"{outside} bytes outside {entryName} and USER_DATA010 changed");
        foreach (var e in changed)
        {
            var o = outBox.Find(e.Name)!;
            if (o.Offset != e.Offset || o.Size != e.Size) fails.Add($"{e.Name} moved or changed size");
            if (!inRaw.AsSpan(e.Offset + 16, 16).SequenceEqual(outRaw.AsSpan(o.Offset + 16, 16))) fails.Add($"{e.Name}: IV changed");
        }
        var outFile = DsrSaveFile.Parse(outRaw, outputPath);
        if (outFile.Problems.Count > 0) fails.AddRange(outFile.Problems.Select(p => "output container: " + p));
        int same = 0;
        foreach (var n in inFile.EntryNames)
        {
            var a = inFile.Entry(n)!; var b = outFile.Entry(n)!;
            if (n == entryName) { if (!b.AsSpan().SequenceEqual(c1)) fails.Add($"{n} does not decrypt to the built entry"); }
            else if (n == L.MenuEntry) { if (!b.AsSpan().SequenceEqual(m1)) fails.Add($"{n} does not decrypt to the built menu entry"); }
            else if (!a.AsSpan().SequenceEqual(b)) fails.Add($"{n} was not edited but decrypts differently");
            else same++;
        }
        if (fails.Count == 0) checks.Add($"output: same length, every byte outside {entryName} + USER_DATA010 identical, offsets/sizes/IVs kept, every MD5 valid; {same} other entries decrypt byte-identical");

        var after = _reader.ReadSlot(outFile, d);
        if (after == null) { fails.Add($"slot {d} does not read as a character"); return template.Character; }
        var st = State(outFile, d, after);
        var diff = template.Character.DiffersFrom(st);
        if (diff.Count > 0) fails.Add($"slot {d} does not read as the template: {string.Join("; ", diff)}");
        var newWarn = after.Warnings.Except(template.Character.ReaderWarnings).ToList();
        if (newWarn.Count > 0) fails.Add($"the reader warns about the new slot: {string.Join(" | ", newWarn)}");
        var o0 = _reader.Read(inFile).Select(Sig).ToList();
        var o1 = _reader.Read(outFile).Where(x => x.Slot != d).Select(Sig).ToList();
        if (!o0.SequenceEqual(o1)) fails.Add("the other characters do not read as before");
        if (fails.Count == 0) checks.Add($"re-read: slot {d} reads as the template '{after.Name}' (stats, SL, souls, play time, deaths, NG+, bosses, {st.Inventory.Count} items) with no new reader warning; the other {o1.Count} character(s) read as before");
        return st;
    }

    static string Sig(GameCharacter c) => System.Text.Json.JsonSerializer.Serialize(c);

    static uint U32(byte[] b, int at) => BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(at));
}

using System.Buffers.Binary;
using System.Text;
using DSCollection.Core.Common;
using DSCollection.Core.Migration;
using DSCollection.Core.Model;
using L = DSCollection.Core.Games.Dsr.DsrSaveLayout;

namespace DSCollection.Core.Games.Dsr;

/// <summary>Options for <see cref="DsrSaveWriter"/>. The defaults are what the launcher should use.</summary>
public sealed record DsrWriterOptions
{
    /// <summary>Optional inventory sort keys (the param sortId the game stores in the high 20 bits of a record's order
    /// field), keyed by <c>typeNibble &lt;&lt; 28 | row id</c>. Used for a new record when no record of the same row in the
    /// input file gives one. Without either, the writer stores 0, as DSRSave's editor does for every item it adds.</summary>
    public IReadOnlyDictionary<uint, int>? SortKeys { get; init; }

    /// <summary>Allow the Collection's DSR spell ports (GearPort rows, data/items/spell-ports.tsv): they exist only while the
    /// Collection mounts its DSR param patch. Off by default (a vanilla DSR install has none).</summary>
    public bool AllowModIds { get; init; }

    /// <summary>When a written file fails verification it is renamed to outputPath + ".rejected" (true) or deleted (false).</summary>
    public bool KeepRejectedOutput { get; init; } = true;

    /// <summary>
    /// MakeLastPlayed writes USER_DATA010 +0x49 even when the input cannot tell "+0x49 = the slot saved last" apart from
    /// "+0x49 = the highest occupied slot" or "= number of characters - 1" (on Michael's file and on the DSRSave sample all
    /// three give the same value; docs/research/write-dsr.md, "Last-played slot"). Default false: such a plan is refused.
    /// Set it only for the in-game check that settles the reading, on a copy.
    /// </summary>
    public bool AllowUnconfirmedLastPlayed { get; init; }
}

/// <summary>
/// Writes a <see cref="WritePlan"/> into one character slot (1-10, the reader's numbering) of a Dark Souls Remastered
/// DRAKS0005.sl2, as a NEW file. The input is opened read-only and never written.
///
/// What is written where, the checks, the refusals and what needs an in-game check: docs/research/write-dsr.md. In short:
///  - only USER_DATA00(slot-1) and USER_DATA010 (load menu) can change. Each is re-encrypted with its ORIGINAL IV and a new
///    MD5, so its size and offset stay the same; every other byte of the file is copied unchanged;
///  - every field the writer touches has a fixed size and position (no byte moves: the world block, which moves between
///    characters, is never written); every changed byte is proved to lie inside a recorded write;
///  - the output is re-read with <see cref="DsrSaveReader"/> and every planned field is compared.
/// Anything the writer cannot do on observed or sourced layout facts is refused (Ok = false, Problems) before anything is
/// written.
/// </summary>
public sealed class DsrSaveWriter : ISaveWriter
{
    const int MaxStat = 99;
    const long MaxSouls = 999_999_999; // souls_givifier: "the max supported by the game" (source)
    const uint Empty = 0xFFFFFFFF;
    /// <summary>FILETIME ticks of one second.</summary>
    const long OneSecond = 10_000_000;

    static readonly int[] StatOffsets = [L.Vitality, L.Attunement, L.Endurance, L.Strength, L.Dexterity, L.Resistance, L.Intelligence, L.Faith];
    static readonly int[] ArmorSlots = [L.SlotHead, L.SlotChest, L.SlotHands, L.SlotLegs];

    readonly DsrItemNames _names;
    readonly DsrWriterOptions _opt;
    readonly DsrSaveReader _reader;

    public DsrSaveWriter(DsrItemNames? names = null, DsrWriterOptions? options = null)
    {
        _names = names ?? new DsrItemNames();
        _opt = options ?? new DsrWriterOptions();
        _reader = new DsrSaveReader(_names);
    }

    public Game Game => Game.Dsr;

    // ------------------------------------------------------------------ model

    /// <summary>One 28-byte inventory record (fields as in save-dsr.md).</summary>
    struct Rec
    {
        public uint Type, Id, Qty, Order, Exists, Dur, Last;
        public readonly bool Used => Exists != 0;
        public readonly int Nibble => (int)(Type >> 28);
        public readonly bool IsFists => Used && Type == L.TypeWeapon && Id == L.FistsId;
        public readonly bool IsNaked => Used && Type == L.TypeArmor && Id is >= L.NakedArmorFirst and <= L.NakedArmorLast && Id % 1000 == 0;
        public readonly bool IsPlaceholder => IsFists || IsNaked;
        public static Rec Read(byte[] c, int i)
        {
            int o = L.InventoryBase + i * L.RecordSize;
            uint U(int k) => BinaryPrimitives.ReadUInt32LittleEndian(c.AsSpan(o + k));
            return new Rec { Type = U(0), Id = U(4), Qty = U(8), Order = U(12), Exists = U(16), Dur = U(20), Last = U(24) };
        }
        public readonly bool SameAs(Rec r) => Type == r.Type && Id == r.Id && Qty == r.Qty && Order == r.Order && Exists == r.Exists && Dur == r.Dur && Last == r.Last;
    }

    /// <summary>A plan item resolved to what the record will hold.</summary>
    sealed record Resolved(int PlanIndex, ItemCategory Category, int Nibble, int Row, int Level, int Stored, int Quantity,
        bool Key, int Durability, int ArmorPiece, string Label)
    {
        public uint Type => (uint)Nibble << 28;
        public bool Stackable => Category is ItemCategory.Goods or ItemCategory.Spell or ItemCategory.Ammo;
    }

    sealed class Ctx
    {
        public required List<string> Problems, Warnings, Checks;
        /// <summary>Indexes of plan items left out because the Collection's DSR cannot hold them (<see cref="WriteResult.NotWritten"/>).</summary>
        public readonly List<int> NotWritten = [];
        readonly Dictionary<string, List<string>> _grouped = [];
        public void Group(string what, string item)
        {
            if (!_grouped.TryGetValue(what, out var l)) _grouped[what] = l = [];
            l.Add(item);
        }
        public void FlushGroups()
        {
            foreach (var (what, items) in _grouped)
                Warnings.Add($"{what} ({items.Count}): {string.Join(", ", items.Take(12))}{(items.Count > 12 ? $", ... {items.Count - 12} more" : "")}");
            _grouped.Clear();
        }
    }

    // ------------------------------------------------------------------ entry point

    public WriteResult Write(string inputPath, string outputPath, WritePlan plan)
    {
        try { return WriteCore(inputPath, outputPath, plan); }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Raised before the output was moved into place (verification failures are handled inside WriteCore).
            return new WriteResult(false, outputPath, [], [], [$"internal check failed, nothing written: {ex.GetType().Name}: {ex.Message}"], []);
        }
    }

    WriteResult WriteCore(string inputPath, string outputPath, WritePlan plan)
    {
        var problems = new List<string>();
        var warnings = new List<string>();
        var checks = new List<string>();
        var changed = new List<string>();
        WriteResult Refuse() => new(false, outputPath, [], checks, problems, warnings);
        var ctx = new Ctx { Problems = problems, Warnings = warnings, Checks = checks };

        if (plan == null) { problems.Add("plan is null"); return Refuse(); }
        if (string.IsNullOrWhiteSpace(inputPath) || string.IsNullOrWhiteSpace(outputPath)) { problems.Add("input and output paths are required"); return Refuse(); }
        string inFull = Path.GetFullPath(inputPath), outFull = Path.GetFullPath(outputPath);
        if (string.Equals(inFull, outFull, StringComparison.OrdinalIgnoreCase) || (File.Exists(outFull) && SameFile(inFull, outFull)))
        { problems.Add("output path is the input path; the writer never writes its input"); return Refuse(); }
        if (plan.Game != Game.Dsr) problems.Add($"plan is for {plan.Game}, this writer writes {Game.Dsr}");
        if (plan.Spawn is { } sp && sp.Game != Game.Dsr) problems.Add($"Spawn: a {sp.Game} spawn, not DSR");
        if (plan.Humanity is { } hum && hum.Game != Game.Dsr) problems.Add($"Humanity: a {hum.Game} state, not DSR (carry it with HumanityCarry.Carry first)");
        else if (plan.Humanity is { FormKnown: false }) problems.Add("Humanity: the planned state has no known form; nothing to write");
        if (plan.Humanity != null && !Saves.HumanityReader.DsrHumanityWriteConfirmed)
            problems.Add("Humanity: DSR's Human/Hollow form is not confirmed in game, so it is not written (docs/hollowing.md)");
        if (plan.Slot is < 1 or > L.SlotCount) problems.Add($"slot {plan.Slot} is outside 1-{L.SlotCount} (DSR slots are numbered like the reader and the load menu)");
        if (problems.Count > 0) return Refuse();

        // ---------------- input ----------------
        byte[] raw;
        try { raw = Sl2Io.ReadAllShared(inFull); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { problems.Add($"cannot open input: {ex.Message}"); return Refuse(); }

        DsrSaveFile file;
        DsrSaveContainer box;
        try
        {
            file = DsrSaveFile.Parse(raw, inFull);
            box = DsrSaveContainer.Parse(raw);
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException or IndexOutOfRangeException or EndOfStreamException)
        { problems.Add($"input is not a DSR save that validates: {ex.Message}"); return Refuse(); }
        foreach (var p in file.Problems) problems.Add($"input container does not validate: {p}");
        if (raw.Length != L.FileSize) problems.Add($"input is {raw.Length} bytes; a DSR save is 0x{L.FileSize:X}");
        if (problems.Count > 0) return Refuse();
        checks.Add($"input container: {box.Entries.Count} entries, every MD5 and length prefix valid; BND4 entry table matches SoulsFormats' reading byte for byte");

        string slotName = L.CharacterEntry(plan.Slot);
        byte[]? c0 = file.Character(plan.Slot);
        byte[]? m0 = file.Menu;
        var slotEntry = box.Find(slotName);
        var menuEntry = box.Find(L.MenuEntry);
        if (c0 == null || slotEntry == null) { problems.Add($"{slotName} is missing"); return Refuse(); }
        if (m0 == null || menuEntry == null) { problems.Add("USER_DATA010 (load menu) is missing; the load screen could not be kept in sync"); return Refuse(); }
        if (!DsrSaveReader.IsSlotOccupied(file, plan.Slot))
        { problems.Add($"slot {plan.Slot} is free (menu occupancy byte 0); the writer never creates a character: provision the slot first (DsrSlotProvisioner; for the master, Migration.NewSlotWriter)"); return Refuse(); }

        // The writer uses the fixed character-block offsets only (they hold on every character read so far).
        if (DsrSaveReader.FindAnchor(c0) != L.Anchor)
        { problems.Add($"slot {plan.Slot}: the character block anchor is not at +0x{L.Anchor:X} (shifted or missing); the writer only writes the fixed, checked layout"); return Refuse(); }
        if (DsrSaveReader.FindInventoryBase(c0, out bool invFallback) != L.InventoryBase || invFallback)
        { problems.Add($"slot {plan.Slot}: the inventory array is not at +0x{L.InventoryBase:X} with Fists at index {L.FistsIndex}; refused"); return Refuse(); }
        var before = _reader.ReadSlot(file, plan.Slot)!;

        int cls = c0[L.Class];
        var start = DsrSaveReader.ClassStartOf(cls);
        if (start == null) { problems.Add($"slot {plan.Slot}: class byte +0x{L.Class:X} reads {cls}, not a class id 0-9; the soul level cannot be checked"); return Refuse(); }

        string name0 = DsrSaveReader.ReadName(c0, L.Name), copy0 = DsrSaveReader.ReadName(c0, L.NameCopy);
        int rec = L.MenuRecordBase + L.MenuRecordStride * (plan.Slot - 1);
        uint sl0 = U32(c0, L.SoulLevel), earned0 = U32(c0, L.SoulsEarned);
        if (name0 != copy0) problems.Add($"slot {plan.Slot}: the two name copies differ (\"{name0}\" / \"{copy0}\"); the layout does not validate here");
        if (DsrSaveReader.ReadName(m0, rec + L.MenuName) != name0 || U32(m0, rec + L.MenuSoulLevel) != sl0 || U32(m0, rec + L.MenuSoulsEarned) != earned0)
            problems.Add($"slot {plan.Slot}: the load-menu record at USER_DATA010 +0x{rec:X} does not hold this character's name, SL and souls earned; the menu record does not validate, so it could not be kept in sync");
        if (problems.Count > 0) return Refuse();
        checks.Add($"slot {plan.Slot} \"{name0}\": character block at the fixed offsets (anchor +0x{L.Anchor:X}), inventory at +0x{L.InventoryBase:X}, name copies agree, menu record +0x{rec:X} agrees (name, SL {sl0}, souls earned {earned0})");

        var ed = new DsrByteEditor(c0);
        var med = new DsrByteEditor(m0);

        // ---------------- scalar fields ----------------
        ApplyName(plan, ed, med, rec, ctx);
        ApplyStats(plan, ed, med, rec, start.Value, ctx);
        ApplySouls(plan, ed, med, rec, ctx);
        ApplyHumanity(plan, ed, ctx);
        ApplySpawn(plan, ed, med, rec, ctx);

        // ---------------- inventory and equipment ----------------
        List<Resolved>? resolved = null;
        int[]? planToRecord = null;
        if (plan.Equipped != null && plan.Items == null)
            problems.Add("Equipped indexes into Items, so Equipped without Items is refused");
        else if (plan.Items != null)
            (resolved, planToRecord) = ApplyInventory(plan, file, ed, ctx);

        // ---------------- bonfire Attune Magic ----------------
        if (resolved != null) ApplyAttuneFlag(resolved, ed, ctx);

        // ---------------- attunement ----------------
        if (problems.Count == 0) ApplyAttunement(plan, ed, ctx);

        // ---------------- last-played slot ----------------
        if (plan.MakeLastPlayed) ApplyLastPlayed(plan, file, ed, med, ctx);

        ctx.FlushGroups();
        if (problems.Count > 0) return Refuse();

        // ---------------- prove the edits ----------------
        var (cChanged, cUnexplained, cFirst) = ed.Diff();
        var (mChanged, mUnexplained, mFirst) = med.Diff();
        if (cUnexplained > 0 || mUnexplained > 0)
        {
            problems.Add($"internal: {cUnexplained + mUnexplained} changed bytes lie outside every recorded write (first at slot +0x{cFirst:X} / menu +0x{mFirst:X}); nothing written");
            return Refuse();
        }
        foreach (var (at, len, what) in med.Writes)
        {
            bool inRecord = at >= rec && at + len <= rec + L.MenuRecordStride;
            bool lastSlot = at == L.MenuLastSlot && len == 1 && plan.MakeLastPlayed;
            if (!inRecord && !lastSlot) { problems.Add($"internal: menu write '{what}' at +0x{at:X} is outside slot {plan.Slot}'s record"); return Refuse(); }
        }
        checks.Add($"edit log: {cChanged} bytes changed in {slotName} ({string.Join(", ", ed.EffectiveFields())}), {mChanged} in USER_DATA010 ({string.Join(", ", med.EffectiveFields())}); every changed byte lies inside a recorded write; no byte moved");

        // ---------------- build the output ----------------
        byte[] outRaw = (byte[])raw.Clone();
        var built = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        foreach (var (entry, plain) in new[] { (slotEntry, ed.Data), (menuEntry, med.Data) })
        {
            byte[] orig = entry == slotEntry ? c0 : m0;
            if (plain.AsSpan().SequenceEqual(orig)) continue;
            byte[] enc = DsrSaveContainer.Encrypt(plain, box.Iv(entry));
            if (enc.Length != entry.Size) { problems.Add($"internal: {entry.Name} re-encrypts to {enc.Length} bytes, not {entry.Size}"); return Refuse(); }
            enc.CopyTo(outRaw, entry.Offset);
            built[entry.Name] = plain;
            changed.Add(entry.Name);
        }

        string? dir = Path.GetDirectoryName(outFull);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        string tmp = outFull + $".tmp-{Guid.NewGuid():N}";
        File.WriteAllBytes(tmp, outRaw);
        File.Move(tmp, outFull, overwrite: true);

        // ---------------- verify the file on disk ----------------
        var fails = new List<string>();
        try { Verify(outFull, raw, file, box, built, plan, before, resolved, planToRecord, ctx, fails); }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        { fails.Add($"verification threw {ex.GetType().Name}: {ex.Message}"); }

        if (fails.Count > 0)
        {
            problems.AddRange(fails.Select(f => "verification failed: " + f));
            string where;
            if (_opt.KeepRejectedOutput) { File.Move(outFull, outFull + ".rejected", overwrite: true); where = $"moved to {outFull}.rejected"; }
            else { File.Delete(outFull); where = "deleted"; }
            problems.Add($"the written file did not verify and was {where}");
            return new WriteResult(false, outputPath, changed, checks, problems, warnings);
        }
        if (changed.Count == 0) checks.Add("no field differs from the input: the output is byte-identical to the input");
        return new WriteResult(true, outputPath, changed, checks, problems, warnings) { NotWritten = ctx.NotWritten };
    }

    // ------------------------------------------------------------------ scalars

    void ApplyName(WritePlan plan, DsrByteEditor ed, DsrByteEditor med, int rec, Ctx ctx)
    {
        if (plan.Name == null) return;
        string n = plan.Name;
        if (n.Length == 0) { ctx.Problems.Add("Name is empty"); return; }
        if (n.Length > L.NameMaxChars) { ctx.Problems.Add($"Name '{n}' has {n.Length} UTF-16 units; DSR holds at most {L.NameMaxChars} (SL2Bonfire MaxCharacterNameLength, souls_givifier, menu record of 28 bytes)"); return; }
        if (n.Any(ch => ch == '\0' || char.IsControl(ch) || char.IsSurrogate(ch))) { ctx.Problems.Add("Name contains a NUL, control or surrogate character"); return; }
        if (n.Trim() != n) ctx.Warnings.Add("Name has leading or trailing spaces; the game's name entry may not allow that");
        if (n == DsrSaveReader.ReadName(ed.Data, L.Name)) return;
        // The game writes the characters and a terminator and leaves the rest of the buffer as it was (observed: bytes after
        // the terminator are leftovers, e.g. "Achilles\0" followed by "s\0"); the writer does the same.
        byte[] b = Encoding.Unicode.GetBytes(n + "\0");
        ed.Bytes(L.Name, b, "name");
        ed.Bytes(L.NameCopy, b, "name copy");
        // The menu record's 28-byte name field is zero after the terminator on every record observed: zero-fill it.
        var mb = new byte[L.MenuNameBytes];
        b.CopyTo(mb, 0);
        med.Bytes(rec + L.MenuName, mb, "menu name");
    }

    void ApplyStats(WritePlan plan, DsrByteEditor ed, DsrByteEditor med, int rec, (int Sl, int Sum) start, Ctx ctx)
    {
        int[] cur = StatOffsets.Select(o => (int)ed.ReadU32(o)).ToArray();
        int[] stats = cur;
        if (plan.Stats != null)
        {
            if (plan.Stats.Count != StatOffsets.Length)
            { ctx.Problems.Add($"Stats has {plan.Stats.Count} values; DSR has {StatOffsets.Length} ({string.Join(" ", DsrSaveReader.StatNames)})"); return; }
            stats = plan.Stats.ToArray();
            bool bad = false;
            for (int i = 0; i < stats.Length; i++)
                if (stats[i] is < 1 or > MaxStat) { ctx.Problems.Add($"{DsrSaveReader.StatNames[i]} = {stats[i]} is outside 1-{MaxStat}"); bad = true; }
            if (bad) return;
        }
        int expect = start.Sl + stats.Sum() - start.Sum;
        if (plan.SoulLevel is int want && want != expect)
        {
            ctx.Problems.Add(plan.Stats != null
                ? $"SoulLevel {want} does not fit the stats: class start SL {start.Sl} + (attribute sum {stats.Sum()} - class start sum {start.Sum}) = {expect}"
                : $"SoulLevel {want} without Stats must equal the slot's current class start SL {start.Sl} + (sum {stats.Sum()} - {start.Sum}) = {expect}");
            return;
        }
        if (expect < 1) { ctx.Problems.Add($"the stats give soul level {expect}; DSR levels start at 1"); return; }
        if (plan.Stats == null && plan.SoulLevel == null) return;
        if (plan.Stats != null)
        {
            for (int i = 0; i < stats.Length; i++) ed.U32(StatOffsets[i], (uint)stats[i], "stats");
            ApplyDerived(cur[0], stats[0], L.HpCurrent, L.HpMax, L.HpBase, VitToHp, "HP", ed, ctx);
            ApplyDerived(cur[2], stats[2], L.StaminaCurrent, L.StaminaMax, L.StaminaBase, EndToStamina, "stamina", ed, ctx);
            if (!stats.SequenceEqual(cur))
            {
                ctx.Warnings.Add("stats changed; base max HP/stamina follow VIT/END (DSRSave tables), the game is expected to recompute effects on load (needs in-game check)");
                var low = Enumerable.Range(0, stats.Length).Where(i => stats[i] < cur[i]).Select(i => DsrSaveReader.StatNames[i]).ToList();
                if (low.Count > 0) ctx.Warnings.Add($"stats lowered ({string.Join(", ", low)}): DSR has no respec, so the game never does this itself");
            }
        }
        if (ed.ReadU32(L.SoulLevel) != expect || plan.SoulLevel != null || plan.Stats != null)
        {
            ed.U32(L.SoulLevel, (uint)expect, "soul level");
            med.U32(rec + L.MenuSoulLevel, (uint)expect, "menu soul level");
        }
    }

    // DSRSave constants.ts VIT_TO_HP and END_TO_STAMINA (Piroshkiv/DSRSave @ 69f926a, Apache-2.0), index = attribute 1-99.
    // Observed: base max HP (+0x6C) = VitToHp[VIT] and base max stamina (+0x88) = EndToStamina[END] on all 6 characters
    // (Michael's 5 + the DSRSave sample; VIT 11/16/17/21, END 10/12/13).
    static readonly int[] VitToHp = [0, 400, 415, 433, 451, 471, 490, 511, 531, 552, 573, 594, 616, 638, 659, 682, 698, 719, 742, 767, 793,
        821, 849, 878, 908, 938, 970, 1001, 1034, 1066, 1100, 1123, 1147, 1170, 1193, 1216, 1239, 1261, 1283, 1304, 1325, 1346, 1366, 1386,
        1405, 1424, 1442, 1458, 1474, 1489, 1500, 1508, 1517, 1526, 1535, 1544, 1553, 1562, 1571, 1580, 1588, 1597, 1606, 1615, 1623, 1632,
        1641, 1649, 1658, 1666, 1675, 1683, 1692, 1700, 1709, 1717, 1725, 1734, 1742, 1750, 1758, 1767, 1775, 1783, 1791, 1799, 1807, 1814,
        1822, 1830, 1837, 1845, 1852, 1860, 1867, 1874, 1881, 1888, 1894, 1900];
    static readonly int[] EndToStamina = [0, 80, 81, 82, 83, 84, 86, 87, 88, 90, 91, 93, 95, 97, 98, 100, 102, 104, 106, 108, 110, 112, 115,
        117, 119, 121, 124, 126, 129, 131, 133, 136, 139, 141, 144, 146, 149, 152, 154, 157, .. Enumerable.Repeat(160, 60)];

    /// <summary>
    /// Keeps HP or stamina consistent with a changed VIT or END, as the game's own level-up leaves it and as DSRSave's
    /// "safe mode" does (Character.setStat(autoUpdateDerived), source): base max (+0x6C / +0x88) = the table value. The max
    /// (+0x68 / +0x84) follows when it equalled the base in the input (no effect active; observed on 5 of 6 characters; MIKEBTC's
    /// max HP 903 = base 821 + 10% is left for the game). The current value stays full when it was full and never exceeds
    /// the max. Only when the input's base equals the table value for the old attribute (else nothing is written, with a warning).
    /// </summary>
    static void ApplyDerived(int oldVal, int newVal, int curOff, int maxOff, int baseOff, int[] table, string what, DsrByteEditor ed, Ctx ctx)
    {
        if (oldVal == newVal) return;
        uint b0 = ed.ReadU32(baseOff), m0 = ed.ReadU32(maxOff), c0 = ed.ReadU32(curOff);
        if (oldVal is < 1 or > 99 || b0 != table[oldVal])
        {
            ctx.Warnings.Add($"base max {what} +0x{baseOff:X} reads {b0}, not the table value for the old attribute; {what} fields left for the game to recompute (needs in-game check)");
            return;
        }
        uint b1 = (uint)table[newVal], m1 = m0;
        ed.U32(baseOff, b1, $"base max {what}");
        if (m0 == b0) { m1 = b1; ed.U32(maxOff, m1, $"max {what}"); }
        else ctx.Warnings.Add($"max {what} +0x{maxOff:X} ({m0}) includes an effect over the base ({b0}); it is left for the game to recompute (needs in-game check)");
        uint c1 = c0 == m0 ? m1 : Math.Min(c0, m1);
        if (c1 != c0) ed.U32(curOff, c1, $"current {what}");
    }

    /// <summary>The Human/Hollow form (HumanityReader.DsrHumanState, u32 0 human / 8 hollow; confirmed in game,
    /// docs/hollowing.md). Only the form: the humanity count is DSR's own and is not written. The block is at the fixed
    /// offsets here (the anchor was checked), so the reader's offset is the writer's.</summary>
    void ApplyHumanity(WritePlan plan, DsrByteEditor ed, Ctx ctx)
    {
        if (plan.Humanity is not { } hum) return;
        const int at = Saves.HumanityReader.DsrHumanState;
        uint cur = ed.ReadU32(at);
        if (cur is not (Saves.HumanityReader.DsrStateHuman or Saves.HumanityReader.DsrStateHollow))
        { ctx.Problems.Add($"Humanity: slot {plan.Slot}'s form +0x{at:X} reads {cur}, not 0 (human) or 8 (hollow); refused rather than overwrite an unknown state"); return; }
        uint want = hum.IsHuman ? Saves.HumanityReader.DsrStateHuman : Saves.HumanityReader.DsrStateHollow;
        if (cur != want) ed.U32(at, want, "human/hollow form");
    }

    /// <summary>Where a slot's character stands: the header map and the position section (<see cref="L.HeaderMap"/>,
    /// <see cref="L.HeaderPositionSection"/>). Null when the section pointer is outside the slot, too short, or the section
    /// does not hold the 1.0 that follows the position on every slot seen, or a value is not a finite float.</summary>
    public static (uint Map, int Section, float X, float Y, float Z, float Angle)? ReadSpawn(byte[] slot)
    {
        if (slot.Length < L.HeaderPositionSection + 8) return null;
        uint map = BinaryPrimitives.ReadUInt32LittleEndian(slot.AsSpan(L.HeaderMap));
        int sect = BinaryPrimitives.ReadInt32LittleEndian(slot.AsSpan(L.HeaderPositionSection));
        int size = BinaryPrimitives.ReadInt32LittleEndian(slot.AsSpan(L.HeaderPositionSection + 4));
        if (sect < L.P + 0x1000 || size < L.PosSectionMin || (long)sect + size > slot.Length) return null;
        float F(int at) => BinaryPrimitives.ReadSingleLittleEndian(slot.AsSpan(sect + at));
        float x = F(L.PosX), y = F(L.PosX + 4), z = F(L.PosX + 8), one = F(L.PosOne), angle = F(L.PosAngle);
        if (one != 1f || !float.IsFinite(x) || !float.IsFinite(y) || !float.IsFinite(z) || !float.IsFinite(angle) || MathF.Abs(angle) > 7f) return null;
        if ((map & 0xFFFF) != 0) return null;
        return (map, sect, x, y, z, angle);
    }

    /// <summary>Warp preload (docs/research/warp-preload.md): the slot stands at the bonfire's spawn point, so the game's first
    /// load is already there. Writes the header map, the position and facing, the last bonfire when it differs, and the
    /// load menu's map and place when the map changes. Refused (the whole write) when the position section is not recognised.</summary>
    void ApplySpawn(WritePlan plan, DsrByteEditor ed, DsrByteEditor med, int rec, Ctx ctx)
    {
        if (plan.Spawn is not { } s) return;
        if (s.Game != Game.Dsr) { ctx.Problems.Add($"Spawn: a {s.Game} spawn, not DSR"); return; }
        if (s.Area is < 10 or > 99 || s.Block is < 0 or > 9 || !float.IsFinite(s.X) || !float.IsFinite(s.Y) || !float.IsFinite(s.Z) || !float.IsFinite(s.AngleRad))
        { ctx.Problems.Add($"Spawn: {s} is not a DSR map position"); return; }
        if (ReadSpawn(ed.Data) is not { } cur)
        { ctx.Problems.Add($"Spawn: slot {plan.Slot}'s position section (header +0x{L.HeaderPositionSection:X}) is not recognised; nothing written"); return; }
        var world = DsrEventFlags.FindWorldBlock(ed.Data);
        if (world == null) { ctx.Problems.Add($"Spawn: slot {plan.Slot}'s world block (last bonfire) is not found; nothing written"); return; }
        if (cur.Map != s.MapId)
        {
            ed.U32(L.HeaderMap, s.MapId, "spawn map");
            uint menuMap = BinaryPrimitives.ReadUInt32LittleEndian(med.Data.AsSpan(rec + L.MenuMap));
            if (menuMap == cur.Map)
            {
                med.U32(rec + L.MenuMap, s.MapId, "menu map");
                med.U32(rec + L.MenuPlace, (uint)(s.Area * 100 + s.Block * 10), "menu place");
            }
            else ctx.Warnings.Add($"Spawn: menu record map 0x{menuMap:X8} differs from the slot's 0x{cur.Map:X8}; the load menu keeps it");
        }
        void F(int at, float v, string what) => ed.U32(cur.Section + at, BitConverter.SingleToUInt32Bits(v), what);
        F(L.PosX, s.X, "spawn position");
        F(L.PosX + 4, s.Y, "spawn position");
        F(L.PosX + 8, s.Z, "spawn position");
        F(L.PosAngle, s.AngleRad, "spawn facing");
        int lastAt = world.Deaths + 8;
        if (ed.ReadI32(lastAt) != s.SaveId) ed.I32(lastAt, s.SaveId, "last bonfire");
        ctx.Checks.Add($"spawn: slot {plan.Slot} set to stand at {s} (position section +0x{cur.Section:X}, was 0x{cur.Map:X8} ({cur.X}, {cur.Y}, {cur.Z}))");
    }

    void ApplySouls(WritePlan plan, DsrByteEditor ed, DsrByteEditor med, int rec, Ctx ctx)
    {
        if (plan.Souls is not long souls) return;
        if (souls is < 0 or > MaxSouls) { ctx.Problems.Add($"Souls {souls} is outside 0-{MaxSouls:N0}"); return; }
        long old = ed.ReadU32(L.Souls), earned = ed.ReadU32(L.SoulsEarned);
        if (souls == old) return;
        ed.U32(L.Souls, (uint)souls, "souls");
        // "Souls earned" (+0xE8): souls_givifier raises it with the souls (source); observed it never sits below the souls held.
        if (souls > old)
        {
            long e2 = Math.Min(uint.MaxValue, earned + (souls - old));
            ed.U32(L.SoulsEarned, (uint)e2, "souls earned");
            med.U32(rec + L.MenuSoulsEarned, (uint)e2, "menu souls earned");
        }
    }

    // ------------------------------------------------------------------ inventory

    (List<Resolved>?, int[]?) ApplyInventory(WritePlan plan, DsrSaveFile file, DsrByteEditor ed, Ctx ctx)
    {
        byte[] c = ed.Data;
        var recs = new Rec[L.InventoryCapacity];
        for (int i = 0; i < recs.Length; i++) recs[i] = Rec.Read(c, i);
        var orig = (Rec[])recs.Clone();

        // ---- the input must validate ----
        int maxUsed = -1, keyUsed = 0, nonKeyUsed = 0;
        for (int i = 0; i < recs.Length; i++)
        {
            if (!recs[i].Used) continue;
            maxUsed = i;
            if (i < L.FistsIndex) keyUsed++; else nonKeyUsed++;
            var r = recs[i];
            if (r.Type is not (L.TypeWeapon or L.TypeArmor or L.TypeRing or L.TypeGoods))
            { ctx.Problems.Add($"inventory record {i} has type 0x{r.Type:X8}; the array does not validate"); continue; }
            var t = TableRowOf(r);
            bool key = t?.Key == true;
            if (i < L.FistsIndex && !key) ctx.Problems.Add($"inventory record {i} (key area 0-63) holds {Label(r)}, which is not a key item; the key-area rule does not validate here");
            if (i >= L.FistsIndex && key) ctx.Problems.Add($"inventory record {i} holds key item {Label(r)} outside the key area 0-63; the key-area rule does not validate here");
            if ((r.Order & 0xFFF) != i) ctx.Problems.Add($"inventory record {i}: order field 0x{r.Order:X} does not end in its index; the record layout does not validate here");
        }
        uint nonKeyField = ed.ReadU32(L.NonKeyCount), keyField = ed.ReadU32(L.KeyCount), capField = ed.ReadU32(L.CapacityField);
        uint highWater = ed.ReadU32(L.InventoryHighWater);
        if (nonKeyField != nonKeyUsed || keyField != keyUsed)
            ctx.Problems.Add($"inventory counts +0x{L.NonKeyCount:X}/+0x{L.KeyCount:X} read {nonKeyField}/{keyField} but {nonKeyUsed}/{keyUsed} records are in use (non-key/key); the counters do not validate here (an editor may have changed this save)");
        if (capField != L.InventoryCapacity) ctx.Problems.Add($"+0x{L.CapacityField:X} reads {capField}, expected {L.InventoryCapacity}");
        if (highWater < maxUsed || highWater >= L.InventoryCapacity)
            ctx.Problems.Add($"inventory high-water mark +0x{L.InventoryHighWater:X} reads {highWater} but record {maxUsed} is in use; it does not validate here");

        int[] eIdx = new int[L.EquipSlotCount], eId = new int[L.EquipSlotCount];
        for (int k = 0; k < L.EquipSlotCount; k++) { eIdx[k] = ed.ReadI32(L.EquipIndex + 4 * k); eId[k] = ed.ReadI32(L.EquipIds + 4 * k); }
        for (int k = 0; k < L.EquipSlotCount; k++)
        {
            if (k == L.SlotHair) continue;
            if (eIdx[k] < 0) { if (eId[k] != -1 || k is < L.SlotArrow1 or (> L.SlotBolt2 and < L.SlotRing1)) ctx.Problems.Add($"equipment slot {k}: no inventory index but id {eId[k]}; the equipment arrays do not validate here"); continue; }
            if (eIdx[k] >= L.InventoryCapacity || !recs[eIdx[k]].Used || recs[eIdx[k]].Id != (uint)eId[k])
                ctx.Problems.Add($"equipment slot {k}: index {eIdx[k]} does not point at a record holding id {eId[k]}; the equipment arrays do not validate here");
        }
        int[] qCopy = new int[L.QuickSlots + 1];
        for (int i = 0; i <= L.QuickSlots; i++) qCopy[i] = ed.ReadI32(L.QuickIndexCopy + 4 * i);
        for (int i = 0; i < L.QuickSlots; i++)
            if (qCopy[i] != eIdx[L.SlotQuick1 + i]) ctx.Problems.Add($"quick-item index copy +0x{L.QuickIndexCopy + 4 * i:X} reads {qCopy[i]} but quick slot {i + 1} holds index {eIdx[L.SlotQuick1 + i]}; the copy does not validate here");
        if (qCopy[L.QuickSlots] != -1 && !Enumerable.Range(0, L.QuickSlots).Any(i => eIdx[L.SlotQuick1 + i] == qCopy[L.QuickSlots]))
            ctx.Problems.Add($"selected quick item +0x{L.QuickIndexCopy + 4 * L.QuickSlots:X} reads {qCopy[L.QuickSlots]}, not one of the quick slots; it does not validate here");
        int attuned = 0;
        for (int i = 0; i < L.AttunementCandidateCount; i++)
            if (ed.ReadU32(L.AttunementCandidate + 8 * i) != Empty) attuned++;
        if (ctx.Problems.Count > 0) return (null, null);
        ctx.Checks.Add($"inventory validates: {keyUsed} key + {nonKeyUsed} other records match the counters, high-water {highWater} >= {maxUsed}, every key item in 0-63 and none above, every order field ends in its index, all {L.EquipSlotCount - 1} equipment slots point at matching records, the quick-item index copy agrees; {attuned} of {L.AttunementCandidateCount} attunement-candidate entries in use");

        // ---- resolve the plan (the Bottomless Box's items apart: they go to the box array, ApplyBox) ----
        var res = new List<Resolved>();
        var boxRes = new List<Resolved>();
        if (!plan.ReplaceStorage && plan.Items!.Any(p => p.InStorage))
            ctx.Problems.Add("plan items marked InStorage need ReplaceStorage (the Bottomless Box is left alone otherwise)");
        for (int i = 0; i < plan.Items!.Count; i++)
            if (Resolve(plan.Items[i], i, ctx) is { } r) (plan.Items[i].InStorage ? boxRes : res).Add(r);
        foreach (var g in res.Where(r => r.Stackable).GroupBy(r => (r.Nibble, r.Stored)).Where(g => g.Count() > 1))
            ctx.Problems.Add($"{g.First().Label} is listed {g.Count()} times; a stackable item is one record (give one quantity)");
        if (ctx.Problems.Count > 0) return (null, null);

        // ---- match the plan with the held records (kept records keep their index, so nothing that points at them moves) ----
        var held = Enumerable.Range(0, recs.Length).Where(i => recs[i].Used && !recs[i].IsPlaceholder).ToList();
        var taken = new HashSet<int>();
        var at = new int[res.Count];
        Array.Fill(at, -1);
        for (int j = 0; j < res.Count; j++)            // 1. exact stored id
        {
            int hit = held.FirstOrDefault(i => !taken.Contains(i) && recs[i].Type == res[j].Type && recs[i].Id == (uint)res[j].Stored, -1);
            if (hit >= 0) { at[j] = hit; taken.Add(hit); }
        }
        var retargeted = new List<string>();
        for (int j = 0; j < res.Count; j++)            // 2. same row, other level (reinforcement): keep the record, new id
        {
            if (at[j] >= 0 || res[j].Category is not (ItemCategory.Weapon or ItemCategory.Armor)) continue;
            int hit = held.FirstOrDefault(i => !taken.Contains(i) && recs[i].Type == res[j].Type &&
                _names.Decode(recs[i].Type, (int)recs[i].Id).RowId == res[j].Row, -1);
            if (hit < 0) continue;
            at[j] = hit; taken.Add(hit);
            retargeted.Add($"{res[j].Label} (record {hit}, was id {recs[hit].Id})");
            recs[hit].Id = (uint)res[j].Stored;
        }
        foreach (var j in Enumerable.Range(0, res.Count).Where(j => at[j] >= 0 && res[j].Stackable))
            recs[at[j]].Qty = (uint)res[j].Quantity;

        var removed = held.Where(i => !taken.Contains(i)).ToList();
        foreach (int i in removed)
        {
            var d = _names.Decode(recs[i].Type, (int)recs[i].Id);
            if (d.Category == ItemCategory.Spell)
            { ctx.Problems.Add($"removing spell {Label(recs[i])} is refused: the attunement slots are not verified (an attuned spell that disappears is unknown territory)"); continue; }
            if (i < L.FistsIndex) ctx.Group("key items removed (the plan does not list them)", Label(recs[i]));
            else ctx.Group("items removed", Label(recs[i]));
            // Hole pattern the game itself leaves (observed: Achilles/HAVAL records 74-78): no type/id, quantity 0,
            // order = index, not in use, durability 0.
            recs[i] = new Rec { Type = Empty, Id = Empty, Qty = 0, Order = (uint)i, Exists = 0, Dur = 0, Last = 0 };
        }
        if (ctx.Problems.Count > 0) return (null, null);
        var freedNow = new HashSet<int>(removed);

        // ---- place the new records ----
        var sortKeys = SortKeysFromFile(file);
        int Alloc(bool key)
        {
            int lo = key ? 0 : L.FistsIndex, hi = key ? L.FistsIndex : L.InventoryCapacity;
            for (int i = lo; i < hi; i++) if (!recs[i].Used && !freedNow.Contains(i)) return i;   // free in the input first
            for (int i = lo; i < hi; i++) if (!recs[i].Used) return i;                             // then just-freed records
            return -1;
        }
        int added = 0;
        for (int j = 0; j < res.Count; j++)
        {
            if (at[j] >= 0) continue;
            var r = res[j];
            int i = Alloc(r.Key);
            if (i < 0) { ctx.Problems.Add(r.Key ? $"the key-item area (64 records) is full; {r.Label} does not fit" : $"the inventory array ({L.InventoryCapacity} records) is full; {r.Label} does not fit"); return (null, null); }
            int sort = SortKeyFor(r, sortKeys, ctx);
            recs[i] = new Rec { Type = r.Type, Id = (uint)r.Stored, Qty = (uint)r.Quantity, Order = ((uint)sort << 12) | (uint)i, Exists = 1, Dur = (uint)r.Durability, Last = 0 };
            at[j] = i;
            added++;
        }
        int addedPlan = added;

        // ---- equipment ----
        int[] nIdx = (int[])eIdx.Clone(), nId = (int[])eId.Clone();
        var notes = new List<string>();
        for (int k = 0; k < L.EquipSlotCount; k++)
        {
            if (k == L.SlotHair || nIdx[k] < 0) continue;
            int i = nIdx[k];
            if (removed.Contains(i))
            {
                bool planSetsIt = plan.Equipped != null && k is L.SlotL1 or L.SlotR1 or L.SlotL2 or L.SlotR2 or L.SlotHead or L.SlotChest or L.SlotHands or L.SlotLegs or L.SlotRing1 or L.SlotRing2;
                if (!planSetsIt) notes.Add($"{SlotName(k)} held removed {Label(orig[i])}");
                nIdx[k] = -1; nId[k] = -1; // hands and armour get a placeholder below
            }
            else nId[k] = (int)recs[i].Id; // a reinforced record carries its new id
        }
        if (plan.Equipped is { } eq)
        {
            var used = new HashSet<int>();
            int? Check(int? p, string slot, Func<Resolved, bool> fits, string kind)
            {
                if (p is not int pi) return null;
                if (pi < 0 || pi >= plan.Items!.Count) { ctx.Problems.Add($"Equipped {slot}: index {pi} is outside Items (0-{plan.Items.Count - 1})"); return null; }
                if (plan.Items[pi].InStorage) { ctx.Problems.Add($"Equipped {slot}: Items[{pi}] is in the Bottomless Box; a boxed item cannot be equipped"); return null; }
                var r = res.FirstOrDefault(x => x.PlanIndex == pi);
                if (r == null) return null;
                if (!fits(r)) { ctx.Problems.Add($"Equipped {slot}: {r.Label} is not {kind}"); return null; }
                if (!used.Add(pi)) { ctx.Problems.Add($"Equipped: {r.Label} (Items[{pi}]) is in two slots"); return null; }
                return pi;
            }
            if (eq.RightHand.Length > 2 || eq.LeftHand.Length > 2) ctx.Problems.Add($"Equipped: DSR has 2 weapon slots per hand, the plan gives {eq.RightHand.Length} right / {eq.LeftHand.Length} left");
            if (eq.Rings.Length > 2) ctx.Problems.Add($"Equipped: DSR has 2 ring slots, the plan gives {eq.Rings.Length}");
            if (eq.Arrows is { Length: > 2 } || eq.Bolts is { Length: > 2 }) ctx.Problems.Add($"Equipped: DSR has 2 arrow and 2 bolt slots, the plan gives {eq.Arrows?.Length ?? 0} / {eq.Bolts?.Length ?? 0}");
            if (ctx.Problems.Count > 0) return (null, null);
            bool IsHand(Resolved r) => r.Category == ItemCategory.Weapon;
            var want = new Dictionary<int, int?>
            {
                [L.SlotR1] = Check(eq.RightHand.ElementAtOrDefault(0), "R1", IsHand, "a weapon, shield or catalyst"),
                [L.SlotR2] = Check(eq.RightHand.ElementAtOrDefault(1), "R2", IsHand, "a weapon, shield or catalyst"),
                [L.SlotL1] = Check(eq.LeftHand.ElementAtOrDefault(0), "L1", IsHand, "a weapon, shield or catalyst"),
                [L.SlotL2] = Check(eq.LeftHand.ElementAtOrDefault(1), "L2", IsHand, "a weapon, shield or catalyst"),
                [L.SlotHead] = Check(eq.Head, "head", r => r.Category == ItemCategory.Armor && r.ArmorPiece == 0, "a head piece"),
                [L.SlotChest] = Check(eq.Chest, "chest", r => r.Category == ItemCategory.Armor && r.ArmorPiece == 1, "a chest piece"),
                [L.SlotHands] = Check(eq.Hands, "hands", r => r.Category == ItemCategory.Armor && r.ArmorPiece == 2, "a hands piece"),
                [L.SlotLegs] = Check(eq.Legs, "legs", r => r.Category == ItemCategory.Armor && r.ArmorPiece == 3, "a legs piece"),
                [L.SlotRing1] = Check(eq.Rings.ElementAtOrDefault(0), "ring 1", r => r.Category == ItemCategory.Ring, "a ring"),
                [L.SlotRing2] = Check(eq.Rings.ElementAtOrDefault(1), "ring 2", r => r.Category == ItemCategory.Ring, "a ring"),
            };
            // ammo slots when the plan gives them (as in the DS3 writer); left null, the slots keep what they hold
            bool IsAmmo(Resolved r) => r.Category == ItemCategory.Ammo;
            if (eq.Arrows is { } ar) { want[L.SlotArrow1] = Check(ar.ElementAtOrDefault(0), "arrow 1", IsAmmo, "ammo"); want[L.SlotArrow2] = Check(ar.ElementAtOrDefault(1), "arrow 2", IsAmmo, "ammo"); }
            if (eq.Bolts is { } bo) { want[L.SlotBolt1] = Check(bo.ElementAtOrDefault(0), "bolt 1", IsAmmo, "ammo"); want[L.SlotBolt2] = Check(bo.ElementAtOrDefault(1), "bolt 2", IsAmmo, "ammo"); }
            if (want[L.SlotRing1] is int a && want[L.SlotRing2] is int b && res.First(x => x.PlanIndex == a).Stored == res.First(x => x.PlanIndex == b).Stored)
                ctx.Problems.Add("Equipped: the same ring twice; the game does not allow it");
            if (ctx.Problems.Count > 0) return (null, null);
            int Rec_(int pi) => at[res.FindIndex(x => x.PlanIndex == pi)];
            foreach (var (k, pi) in want)
            {
                if (pi is int p) { nIdx[k] = Rec_(p); nId[k] = (int)recs[nIdx[k]].Id; }
                else { nIdx[k] = -1; nId[k] = -1; }
            }
        }
        if (notes.Count > 0) ctx.Warnings.Add($"equipped items removed by the plan, their slots emptied (hands get Fists, armour the bare piece): {string.Join("; ", notes)}");

        // Empty hands point at their own Fists record and empty armour slots at the bare-piece record (observed on every
        // character: L2 -> Fists 66, R2 -> Fists 64 ...; bare head 900000 at record 85 on MIKEBTC). Reuse the slot's own
        // placeholder, then any unclaimed one, else add one.
        var claimed = new HashSet<int>();
        int[] hands = [L.SlotL1, L.SlotR1, L.SlotL2, L.SlotR2];
        // First every empty hand that already pointed at a Fists record keeps it (so emptying R1 does not move R2's Fists),
        // then the others take an unclaimed Fists record or a new one.
        foreach (int k in hands)
        {
            int prev = eIdx[k];
            if (nIdx[k] >= 0 || prev < 0 || !recs[prev].IsFists || claimed.Contains(prev) || IsHandTarget(nIdx, prev)) continue;
            claimed.Add(prev);
            nIdx[k] = prev; nId[k] = L.FistsId;
        }
        foreach (int k in hands)
        {
            if (nIdx[k] >= 0) continue;
            int f = Enumerable.Range(L.FistsIndex, L.InventoryCapacity - L.FistsIndex).FirstOrDefault(i => recs[i].IsFists && !claimed.Contains(i) && !IsHandTarget(nIdx, i), -1);
            if (f < 0)
            {
                f = Alloc(false);
                if (f < 0) { ctx.Problems.Add("the inventory array is full; no record left for a Fists placeholder"); return (null, null); }
                var tpl = recs.FirstOrDefault(r => r.IsFists);
                uint sortHi = tpl.Used ? tpl.Order & 0xFFFFF000 : (uint)L.FistsSortKey << 12;
                recs[f] = new Rec { Type = L.TypeWeapon, Id = L.FistsId, Qty = 1, Order = sortHi | (uint)f, Exists = 1, Dur = tpl.Used ? tpl.Dur : 5, Last = 0 };
                added++;
                ctx.Warnings.Add($"added a Fists placeholder (record {f}) for the empty {SlotName(k)}");
            }
            claimed.Add(f);
            nIdx[k] = f; nId[k] = L.FistsId;
        }
        for (int piece = 0; piece < 4; piece++)
        {
            int k = ArmorSlots[piece];
            if (nIdx[k] >= 0) continue;
            uint nakedId = (uint)(L.NakedArmorFirst + 1000 * piece);
            int f = Enumerable.Range(L.FistsIndex, L.InventoryCapacity - L.FistsIndex).FirstOrDefault(i => recs[i].Used && recs[i].Type == L.TypeArmor && recs[i].Id == nakedId, -1);
            if (f < 0)
            {
                f = Alloc(false);
                if (f < 0) { ctx.Problems.Add("the inventory array is full; no record left for a bare-armour placeholder"); return (null, null); }
                recs[f] = new Rec { Type = L.TypeArmor, Id = nakedId, Qty = 1, Order = (uint)f, Exists = 1, Dur = 0, Last = 0 }; // observed: sort key 0, durability 0
                added++;
                ctx.Warnings.Add($"added the bare {SlotName(k)} placeholder {nakedId} (record {f})");
            }
            nIdx[k] = f; nId[k] = (int)nakedId;
        }

        // ---- write records ----
        for (int i = 0; i < recs.Length; i++)
        {
            if (recs[i].SameAs(orig[i])) continue;
            int o = L.InventoryBase + i * L.RecordSize;
            var r = recs[i];
            ed.U32(o + L.RecType, r.Type, "inventory");
            ed.U32(o + L.RecId, r.Id, "inventory");
            ed.U32(o + L.RecQuantity, r.Qty, "inventory");
            ed.U32(o + L.RecOrder, r.Order, "inventory");
            ed.U32(o + L.RecExists, r.Exists, "inventory");
            ed.U32(o + L.RecDurability, r.Dur, "inventory");
            ed.U32(o + 24, r.Last, "inventory");
        }
        for (int k = 0; k < L.EquipSlotCount; k++)
        {
            if (nIdx[k] != eIdx[k]) ed.I32(L.EquipIndex + 4 * k, nIdx[k], "equipment");
            if (nId[k] != eId[k]) ed.I32(L.EquipIds + 4 * k, nId[k], "equipment");
        }
        // Quick-item index copy (+ selected item) follows the quick slots.
        for (int i = 0; i < L.QuickSlots; i++)
            if (nIdx[L.SlotQuick1 + i] != qCopy[i]) ed.I32(L.QuickIndexCopy + 4 * i, nIdx[L.SlotQuick1 + i], "quick-item copy");
        int sel = qCopy[L.QuickSlots];
        if (sel >= 0 && removed.Contains(sel))
        {
            int first = Enumerable.Range(0, L.QuickSlots).Select(i => nIdx[L.SlotQuick1 + i]).FirstOrDefault(x => x >= 0, -1);
            ed.I32(L.QuickIndexCopy + 4 * L.QuickSlots, first, "quick-item copy");
            ctx.Warnings.Add($"the selected quick item was removed; selection set to {(first < 0 ? "none" : $"record {first}")} (inferred field, needs in-game check)");
        }

        // ---- counters ----
        int nk = 0, ky = 0, mx = -1;
        for (int i = 0; i < recs.Length; i++) if (recs[i].Used) { mx = i; if (i < L.FistsIndex) ky++; else nk++; }
        if (nk != nonKeyField) ed.U32(L.NonKeyCount, (uint)nk, "inventory counts");
        if (ky != keyField) ed.U32(L.KeyCount, (uint)ky, "inventory counts");
        if (mx > highWater) ed.U32(L.InventoryHighWater, (uint)mx, "inventory high-water");

        // ---- weapon level (DSRSave: anti-cheat flags a weapon above it; only raised, never lowered) ----
        int wl = 0;
        string? wlItem = null;
        for (int i = 0; i < recs.Length; i++)
        {
            if (!recs[i].Used || recs[i].Type != L.TypeWeapon || recs[i].IsFists) continue;
            int w = WeaponLevelOf((int)recs[i].Id);
            if (w > wl) { wl = w; wlItem = Label(recs[i]); }
        }
        int wl0 = c[L.WeaponLevel];
        if (wl > wl0)
        {
            ed.U8(L.WeaponLevel, (byte)wl, "weapon level");
            ctx.Warnings.Add($"weapon level byte +0x{L.WeaponLevel:X} raised {wl0} -> {wl} for {wlItem} (DSRSave rule; matchmaking only)");
        }

        if (plan.ReplaceStorage && !ApplyBox(boxRes, sortKeys, ed, ctx)) return (null, null);

        if (retargeted.Count > 0) ctx.Warnings.Add($"reinforcement changed on held records: {string.Join(", ", retargeted)}");
        ctx.Checks.Add($"inventory plan: {res.Count} items -> {res.Count - addedPlan} kept on their record ({retargeted.Count} reinforced), {addedPlan} new, {added - addedPlan} new placeholders, {removed.Count} removed; counters {ky} key / {nk} other, high-water {Math.Max(mx, (int)highWater)}");
        var planToRecord = new int[plan.Items!.Count];
        Array.Fill(planToRecord, -1);
        for (int j = 0; j < res.Count; j++) planToRecord[res[j].PlanIndex] = at[j];
        return (res, planToRecord);
    }

    /// <summary>One 32-byte Bottomless Box record (DsrSaveLayout.BoxBase).</summary>
    struct BoxRec
    {
        public uint Typed, Order, QtyAndUse, Dur, Last;
        public readonly bool Used => Typed != Empty;
        public readonly int Qty => (int)(QtyAndUse & 0xFFFF);
        public static BoxRec EmptyRec => new() { Typed = Empty, Order = Empty, QtyAndUse = 0, Dur = Empty, Last = 0 };
        public static BoxRec Read(byte[] c, int i, out bool tail)
        {
            int o = L.BoxBase + i * L.BoxRecordSize;
            uint U(int k) => BinaryPrimitives.ReadUInt32LittleEndian(c.AsSpan(o + k));
            tail = c.AsSpan(o + 0x14, L.BoxRecordSize - 0x14).ContainsAnyExcept((byte)0);
            return new BoxRec { Typed = U(L.BoxTyped), Order = U(L.BoxOrder), QtyAndUse = U(L.BoxQuantity), Dur = U(L.BoxDurability), Last = U(L.BoxLast) };
        }
        public readonly bool SameAs(BoxRec r) => Typed == r.Typed && Order == r.Order && QtyAndUse == r.QtyAndUse && Dur == r.Dur && Last == r.Last;
    }

    /// <summary>
    /// The Bottomless Box becomes exactly <paramref name="box"/> (the plan's InStorage items). Records the plan keeps stay
    /// where they are (same id: a stack takes the planned quantity), the rest are emptied with the pattern the game leaves,
    /// and new records take the lowest empty indexes. The high-water mark is raised to the last index used, never lowered
    /// (as the inventory's). Layout: DsrSaveLayout.BoxBase, decoded 2026-11-18 from items put in the box in game.
    /// </summary>
    bool ApplyBox(List<Resolved> box, Dictionary<(int, int), int> sortKeys, DsrByteEditor ed, Ctx ctx)
    {
        byte[] c = ed.Data;
        if (c.Length < L.BoxHighWater + 4) { ctx.Problems.Add("the slot is too short for the Bottomless Box array"); return false; }
        var recs = new BoxRec[L.BoxCapacity];
        for (int i = 0; i < recs.Length; i++)
        {
            recs[i] = BoxRec.Read(c, i, out bool tail);
            var r = recs[i];
            bool empty = r.SameAs(BoxRec.EmptyRec) && !tail;
            bool item = r.Used && (r.Typed >> 28) is 0 or 1 or 2 or 4 && (r.QtyAndUse >> 16) == 1 && !tail;
            if (!empty && !item) { ctx.Problems.Add($"Bottomless Box record {i} is neither empty nor an item record ({r.Typed:X8} {r.Order:X8} {r.QtyAndUse:X8}); the box does not validate here, so it is not rewritten"); return false; }
        }
        var orig = (BoxRec[])recs.Clone();
        uint highWater = ed.ReadU32(L.BoxHighWater);
        int maxUsed = Array.FindLastIndex(recs, r => r.Used);
        if (highWater >= L.BoxCapacity || highWater < Math.Max(0, maxUsed)) { ctx.Problems.Add($"Bottomless Box high-water +0x{L.BoxHighWater:X} reads {highWater} but record {maxUsed} is in use; it does not validate here"); return false; }
        foreach (var r in box.Where(r => r.Key)) ctx.Problems.Add($"{r.Label} is a key item; key items do not go in the Bottomless Box");
        foreach (var g in box.Where(r => r.Stackable).GroupBy(r => (r.Nibble, r.Stored)).Where(g => g.Count() > 1))
            ctx.Problems.Add($"{g.First().Label} is listed {g.Count()} times in the Bottomless Box; a stack there is one record (give one quantity)");
        foreach (var r in box.Where(r => r.Quantity > ushort.MaxValue)) ctx.Problems.Add($"{r.Label}: quantity {r.Quantity} does not fit the box record's 16 bits");
        if (ctx.Problems.Count > 0) return false;

        uint Typed(Resolved r) => r.Type | (uint)r.Stored;
        var taken = new HashSet<int>();
        var at = new int[box.Count];
        Array.Fill(at, -1);
        for (int j = 0; j < box.Count; j++)
        {
            int hit = Enumerable.Range(0, recs.Length).FirstOrDefault(i => recs[i].Used && !taken.Contains(i) && recs[i].Typed == Typed(box[j]), -1);
            if (hit < 0) continue;
            at[j] = hit; taken.Add(hit);
            if (box[j].Stackable) recs[hit].QtyAndUse = (uint)box[j].Quantity | 0x10000u;
        }
        int removed = 0;
        for (int i = 0; i < recs.Length; i++)
            if (recs[i].Used && !taken.Contains(i)) { recs[i] = BoxRec.EmptyRec; removed++; ctx.Group("taken out of the Bottomless Box (the plan does not list them)", $"record {i} {orig[i].Typed:X8}"); }
        int added = 0;
        for (int j = 0; j < box.Count; j++)
        {
            if (at[j] >= 0) continue;
            int i = Enumerable.Range(0, recs.Length).FirstOrDefault(k => !recs[k].Used && !orig[k].Used, -1);
            if (i < 0) i = Enumerable.Range(0, recs.Length).FirstOrDefault(k => !recs[k].Used, -1);
            if (i < 0) { ctx.Problems.Add($"the Bottomless Box ({L.BoxCapacity} records) is full; {box[j].Label} does not fit"); return false; }
            var r = box[j];
            int sort = SortKeyFor(r, sortKeys, ctx);
            // Order: the sort key, then (as the game copies it from the inventory record) an index; the box's own index here.
            recs[i] = new BoxRec { Typed = Typed(r), Order = ((uint)sort << 12) | (uint)i, QtyAndUse = (uint)r.Quantity | 0x10000u, Dur = (uint)r.Durability, Last = 0 };
            at[j] = i;
            added++;
        }
        for (int i = 0; i < recs.Length; i++)
        {
            if (recs[i].SameAs(orig[i])) continue;
            int o = L.BoxBase + i * L.BoxRecordSize;
            var r = recs[i];
            ed.U32(o + L.BoxTyped, r.Typed, "bottomless box");
            ed.U32(o + L.BoxOrder, r.Order, "bottomless box");
            ed.U32(o + L.BoxQuantity, r.QtyAndUse, "bottomless box");
            ed.U32(o + L.BoxDurability, r.Dur, "bottomless box");
            ed.U32(o + L.BoxLast, r.Last, "bottomless box");
        }
        int mx = Array.FindLastIndex(recs, r => r.Used);
        if (mx > highWater) ed.U32(L.BoxHighWater, (uint)mx, "bottomless box high-water");
        ctx.Checks.Add($"Bottomless Box: {box.Count} item(s) -> {box.Count - added} kept on their record, {added} new, {removed} taken out; high-water {Math.Max(mx, (int)highWater)}");
        ctx.Warnings.Add("Bottomless Box records written by the launcher (layout decoded 2026-11-18 from items the game put there; the order field's low bits are the box index here, the game copies the inventory index: needs in-game check)");
        return true;
    }

    static bool IsHandTarget(int[] nIdx, int rec) =>
        nIdx[L.SlotL1] == rec || nIdx[L.SlotR1] == rec || nIdx[L.SlotL2] == rec || nIdx[L.SlotR2] == rec;

    static string SlotName(int k) => k switch
    {
        L.SlotL1 => "L1", L.SlotR1 => "R1", L.SlotL2 => "L2", L.SlotR2 => "R2",
        L.SlotArrow1 => "arrow 1", L.SlotBolt1 => "bolt 1", L.SlotArrow2 => "arrow 2", L.SlotBolt2 => "bolt 2",
        L.SlotHead => "head", L.SlotChest => "chest", L.SlotHands => "hands", L.SlotLegs => "legs",
        L.SlotRing1 => "ring 1", L.SlotRing2 => "ring 2",
        >= L.SlotQuick1 and < L.SlotQuick1 + L.QuickSlots => $"quick item {k - L.SlotQuick1 + 1}",
        _ => $"slot {k}",
    };

    DsrItemTable.Row? TableRowOf(Rec r)
    {
        int id = (int)r.Id;
        return r.Nibble switch
        {
            0 when id is >= 2_000_000 and < 2_200_000 => DsrItemTable.Find(0, id),
            0 => DsrItemNames.FlameFamily(id) is int f ? DsrItemTable.Find(0, f) : DsrItemTable.FindWeaponFamily(id),
            1 => DsrItemTable.Find(1, id - id % 1000),
            _ => DsrItemTable.Find(r.Nibble, id),
        };
    }

    string Label(Rec r)
    {
        var d = _names.Decode(r.Type, (int)r.Id);
        return $"{d.Name ?? "?"} [{r.Nibble:X}:{r.Id}]{(d.Level > 0 ? $" +{d.Level}" : "")}{(r.Qty > 1 ? $" x{r.Qty}" : "")}";
    }

    /// <summary>DSRSave Inventory.getWeaponLevel (source); observed to reproduce the +0x169 byte on all 6 characters.</summary>
    int WeaponLevelOf(int stored)
    {
        if (stored is >= 2_000_000 and < 2_200_000) return 0;
        if (DsrItemNames.FlameFamily(stored) is int f) return f == DsrItemNames.AscendedPyromancyFlame ? 15 : (stored - f) / 100;
        var t = DsrItemTable.FindWeaponFamily(stored);
        if (t == null || t.Value.MaxUpgrade <= 0) return 0;
        int level = stored % 100;
        int path = DsrItemNames.IsVariantRow(stored - stored % 100) ? 0 : stored % 1000 / 100;
        if (t.Value.MaxUpgrade == 5) return 5 + level * 2;
        return PathMax(t.Value.MaxUpgrade, path) switch { 15 => level, 5 => 10 + level, 10 => 5 + level, _ => level };
    }

    /// <summary>DSRSave Inventory.getMaxUpgradeForInfusion (source).</summary>
    static int PathMax(int baseMax, int path) => path switch
    {
        0 => baseMax,
        1 or 2 or 3 or 5 or 7 or 9 => Math.Min(5, baseMax),
        4 or 6 or 8 => Math.Min(10, baseMax),
        _ => baseMax,
    };

    Resolved? Resolve(PlannedItem it, int i, Ctx ctx)
    {
        string label = $"Items[{i}] {it.Category} {it.Id}{(it.Upgrade != 0 ? $" +{it.Upgrade}" : "")}";
        void No(string why) => ctx.Problems.Add($"{label}: {why}");
        if (it.Quantity < 1) { No($"quantity {it.Quantity} < 1"); return null; }
        bool noInfusion = string.IsNullOrEmpty(it.Infusion) || it.Infusion == "Normal";
        switch (it.Category)
        {
            case ItemCategory.Ammo:
            {
                if (it.Id is < 2_000_000 or >= 2_200_000) { No("not a DSR ammunition row"); return null; }
                if (!_names.HasRow(ItemCategory.Ammo, it.Id) && PortRow(Migration.GoodsPorts.Get(Game.Dsr, it.Id), "ammo") is { } why0) { No(why0); return null; }
                var t = DsrItemTable.Find(0, it.Id);
                if (t == null) { No("not in the DSR item table (DSRSave items.json)"); return null; }
                if (it.Upgrade != 0 || !noInfusion) { No("ammunition takes no upgrade or infusion"); return null; }
                if (it.Quantity > Math.Max(1, t.Value.MaxStack)) { No($"quantity {it.Quantity} is above the stack cap {t.Value.MaxStack}"); return null; }
                return new(i, it.Category, 0, it.Id, 0, it.Id, it.Quantity, false, 0, -1, Named(0, it.Id, label));
            }
            case ItemCategory.Weapon:
            {
                if (it.Id is >= 2_000_000 and < 2_200_000) { No("an ammunition id with category Weapon (use Ammo)"); return null; }
                if (it.Id == L.FistsId) { No("Fists is a placeholder the writer manages; do not list it"); return null; }
                // A GearPort port (DS3/DS2 weapon cloned from a DSR template row, item standard data/items/gear-ports.tsv): only the
                // Collection's DSR param patch has the row; the table facts are the template's (DsrItemTable.FindWeaponFamily).
                var gp = _names.HasRow(ItemCategory.Weapon, it.Id) ? null : Migration.GearPorts.WeaponFamily(Game.Dsr, it.Id);
                if (gp != null && !_opt.AllowModIds) { No($"{gp.Name} ({it.Id}) is a GearPort port, which exists only with the Collection's DSR param patch (pass AllowModIds)"); return null; }
                if (gp == null && !_names.HasRow(ItemCategory.Weapon, it.Id)) { No("not a DSR weapon row (DS1R row names)"); return null; }
                int? flame = DsrItemNames.FlameFamily(it.Id);
                if (flame != null && flame != it.Id) { No($"a Pyromancy Flame level row; pass the base row {flame} with Upgrade {(it.Id - flame) / 100}"); return null; }
                int baseId = flame ?? it.Id - it.Id % 1000;
                var t = flame != null ? DsrItemTable.Find(0, baseId) : DsrItemTable.FindWeaponFamily(it.Id);
                if (t == null && gp != null)
                {
                    // A port cloned from a DSR row the item table has no facts for (Moonlight Butterfly Horn's 1053000, the template
                    // of seven DS3 spear ports): left out, so the launcher keeps it in the DSR vault, instead of refusing the whole
                    // write (2026-11-08: every DSR write of a character holding Gargoyle Flame Spear was refused).
                    ctx.NotWritten.Add(i);
                    ctx.Warnings.Add($"lossy: {label} ({gp.Name}) is a GearPort port whose template row {gp.Template} is not in the DSR item table; not written, it stays in the launcher's DSR vault");
                    return null;
                }
                if (t == null) { No($"base row {baseId} is not in the DSR item table (DSRSave items.json)"); return null; }
                // Boss/unique weapon variant rows (cursed Artorias, "Lifehunt Scythe [Whip]" ...): the hundreds digit is not an infusion.
                bool variant = DsrItemNames.IsVariantRow(it.Id);
                int path = flame != null || variant ? 0 : it.Id % 1000 / 100;
                if (it.Id % 100 != 0) { No("weapon rows end in 00; the level goes in Upgrade"); return null; }
                string? inf = DsrItemNames.InfusionOf(it.Id);
                if (noInfusion ? inf != null : !string.Equals(inf, it.Infusion, StringComparison.OrdinalIgnoreCase))
                { No($"Infusion '{it.Infusion ?? "none"}' does not match the row (its infusion path is {inf ?? "none"}); the infusion is part of the DSR row id"); return null; }
                if (path > 0 && !t.Value.Infusable) { No("this weapon cannot be infused"); return null; }
                int max = flame == DsrItemNames.PyromancyFlame ? 15 : flame == DsrItemNames.AscendedPyromancyFlame ? 5 : PathMax(Math.Max(0, t.Value.MaxUpgrade), path);
                if (it.Upgrade < 0 || it.Upgrade > max) { No($"upgrade +{it.Upgrade} is outside 0-{max} for this row"); return null; }
                if (it.Quantity != 1) { No("a weapon record holds 1 (list copies separately)"); return null; }
                int stored = DsrItemNames.EncodeWeapon(it.Id, it.Upgrade);
                int dur = Math.Max(0, t.Value.Durability);
                if (path == 1) dur /= 10; // Crystal: a tenth of the durability (DSRSave addItem; source)
                return new(i, it.Category, 0, it.Id, it.Upgrade, stored, 1, false, dur, -1, Named(0, stored, label));
            }
            case ItemCategory.Armor:
            {
                if (it.Id is >= L.NakedArmorFirst and <= L.NakedArmorLast) { No("bare-armour placeholders are managed by the writer; do not list them"); return null; }
                var ga = _names.HasRow(ItemCategory.Armor, it.Id) ? null : Migration.GearPorts.Get(Game.Dsr, it.Id - it.Id % 1000) is { IsArmor: true } a ? a : null;
                if (ga != null && !_opt.AllowModIds) { No($"{ga.Name} ({it.Id}) is a GearPort port, which exists only with the Collection's DSR param patch (pass AllowModIds)"); return null; }
                if ((ga == null && !_names.HasRow(ItemCategory.Armor, it.Id)) || it.Id % 100 != 0) { No("not a DSR armour row (DS1R row names)"); return null; }
                // GearPort clones only the template's base row (GearPort DsrArmor.cs): a port has no +N rows.
                if (ga != null && it.Upgrade != 0) { No($"{ga.Name} is a GearPort armour port: +0 only (no reinforced rows)"); return null; }
                var t = DsrItemTable.Find(1, it.Id - it.Id % 1000);
                if (t == null) { No("not in the DSR item table (DSRSave items.json)"); return null; }
                if (!noInfusion) { No("armour takes no infusion"); return null; }
                int max = Math.Max(0, t.Value.MaxUpgrade);
                if (it.Upgrade < 0 || it.Upgrade > max) { No($"upgrade +{it.Upgrade} is outside 0-{max} for this armour"); return null; }
                int piece = it.Id % 10000 / 1000;
                if (piece > 3) { No($"armour piece digit {piece} is not head/chest/hands/legs (0-3)"); return null; }
                if (it.Quantity != 1) { No("an armour record holds 1 (list copies separately)"); return null; }
                return new(i, it.Category, 1, it.Id, it.Upgrade, it.Id + it.Upgrade, 1, false, Math.Max(0, t.Value.Durability), piece, Named(1, it.Id + it.Upgrade, label));
            }
            case ItemCategory.Ring:
            {
                if (!_names.HasRow(ItemCategory.Ring, it.Id) && PortRow(Migration.RingPorts.Get(Game.Dsr, it.Id), "ring") is { } why2) { No(why2); return null; }
                var t = DsrItemTable.Find(2, it.Id);
                if (t == null) { No("not in the DSR item table (DSRSave items.json)"); return null; }
                if (it.Upgrade != 0 || !noInfusion) { No("rings take no upgrade or infusion"); return null; }
                if (it.Quantity != 1) { No("a ring record holds 1 (list copies separately)"); return null; }
                return new(i, it.Category, 2, it.Id, 0, it.Id, 1, t.Value.Key, 0, -1, Named(2, it.Id, label));
            }
            case ItemCategory.Goods:
            case ItemCategory.Spell:
            {
                bool spell = it.Category == ItemCategory.Spell;
                if (Migration.SpellPorts.Get(Game.Dsr, it.Id) is { } port && !_names.HasRow(ItemCategory.Goods, it.Id) && !_names.HasRow(ItemCategory.Spell, it.Id))
                {
                    // A GearPort port: a Magic + goods row only the Collection's DSR param patch has (no DSRSave table row).
                    if (!_opt.AllowModIds) { No($"{port.Name} ({it.Id}) is a GearPort spell port, which exists only with the Collection's DSR param patch (pass AllowModIds)"); return null; }
                    if (!spell) { No($"{it.Id} is a GearPort spell port: use Spell"); return null; }
                    if (it.Upgrade != 0 || !noInfusion) { No("goods and spells take no upgrade or infusion"); return null; }
                    if (it.Quantity != 1) { No("a spell record holds 1"); return null; }
                    return new(i, it.Category, 4, it.Id, 0, it.Id, 1, false, 0, -1, Named(4, it.Id, port.Name));
                }
                if (!_names.HasRow(it.Category, it.Id) && (spell || Migration.GoodsPorts.Get(Game.Dsr, it.Id) == null)) { No(spell ? "not a DSR spell (Magic row)" : "not a DSR goods row (or it is a spell: use Spell)"); return null; }
                if (!_names.HasRow(it.Category, it.Id) && PortRow(Migration.GoodsPorts.Get(Game.Dsr, it.Id), "goods") is { } why4) { No(why4); return null; }
                var t = DsrItemTable.Find(4, it.Id);
                if (t == null) { No("not in the DSR item table (DSRSave items.json)"); return null; }
                if (t.Value.Spell != spell) { No($"the DSR item table files it as {(t.Value.Spell ? "a spell" : "goods")}"); return null; }
                if (it.Upgrade != 0 || !noInfusion) { No("goods and spells take no upgrade or infusion"); return null; }
                int cap = Math.Max(1, t.Value.MaxStack);
                if (it.Quantity > cap) { No($"quantity {it.Quantity} is above the stack cap {cap}"); return null; }
                return new(i, it.Category, 4, it.Id, 0, it.Id, it.Quantity, t.Value.Key, 0, -1, Named(4, it.Id, label));
            }
            default:
                No("category not supported");
                return null;
        }
    }

    /// <summary>A GearPort ring / goods / ammo port (data/items/ring-ports.tsv, goods-ports.tsv): a row only the Collection's
    /// DSR param patch has, with its template's table facts (DsrItemTable.Find). Null = writable, else why not (2026-11-10:
    /// the in-game check found every port refused as "not a DSR ... row").</summary>
    string? PortRow(Migration.RingPort? port, string what) =>
        port == null ? $"not a DSR {what} row"
        : !_opt.AllowModIds ? $"{port.Name} ({port.Id}) is a GearPort {what} port, which exists only with the Collection's DSR param patch (pass AllowModIds)"
        : null;

    string Named(int nibble, int stored, string fallback)
    {
        var d = _names.Decode((uint)nibble << 28, stored);
        return d.Name == null ? fallback : $"{d.Name}{(d.Level > 0 ? $" +{d.Level}" : "")} [{nibble:X}:{stored}]";
    }

    /// <summary>Sort keys (order field high 20 bits) of every used record in every character entry of the input file, by
    /// (type, stored id) and by (type, row). Observed: one key per row on all 6 characters (113 distinct ids), unchanged by
    /// reinforcement (Battle Axe +0 and +3 both 101100).</summary>
    /// <summary>The param sortId of every row GearPort's DSR build adds (data/ref/dsr-port-sortids.tsv, keyed like
    /// <see cref="DsrWriterOptions.SortKeys"/>): a ported item no record of the file shows gets its build's key, not 0
    /// (2026-11-16: the 66 ported rings listed unsorted). Empty when the table is not found.</summary>
    static readonly Lazy<Dictionary<uint, int>> PortSortIds = new(() =>
    {
        var map = new Dictionary<uint, int>();
        if (RepoPaths.FindUp(Path.Combine("data", "ref", "dsr-port-sortids.tsv"), RepoPaths.Kind.File) is not { } path) return map;
        foreach (var l in File.ReadLines(path))
        {
            if (l.Length == 0 || l[0] == '#') continue;
            var c = l.Split('\t');
            if (c.Length >= 3 && uint.TryParse(c[0], out uint nib) && uint.TryParse(c[1], out uint row) && int.TryParse(c[2], out int sort))
                map[(nib << 28) | row] = sort;
        }
        return map;
    });

    Dictionary<(int, int), int> SortKeysFromFile(DsrSaveFile file)
    {
        var map = new Dictionary<(int, int), int>();
        for (int s = 1; s <= L.SlotCount; s++)
        {
            var c = file.Character(s);
            if (c == null || !DsrSaveReader.IsSlotOccupied(file, s)) continue;
            for (int i = 0; i < L.InventoryCapacity; i++)
            {
                var r = Rec.Read(c, i);
                if (!r.Used || r.Type is not (L.TypeWeapon or L.TypeArmor or L.TypeRing or L.TypeGoods)) continue;
                int key = (int)(r.Order >> 12);
                map.TryAdd((r.Nibble, (int)r.Id), key);
                map.TryAdd((r.Nibble + 16, _names.Decode(r.Type, (int)r.Id).RowId), key);
            }
        }
        return map;
    }

    int SortKeyFor(Resolved r, Dictionary<(int, int), int> fromFile, Ctx ctx)
    {
        // a key of 0 in the file is an editor's placeholder (DSRSave writes 0): the build's own key wins over it (2026-11-16)
        if (fromFile.TryGetValue((r.Nibble, r.Stored), out int k) && k != 0) return k;
        if (fromFile.TryGetValue((r.Nibble + 16, r.Row), out k) && k != 0) return k;
        if (PortSortIds.Value.TryGetValue(((uint)r.Nibble << 28) | (uint)r.Row, out k)) return k & 0xFFFFF;
        if (fromFile.ContainsKey((r.Nibble, r.Stored)) || fromFile.ContainsKey((r.Nibble + 16, r.Row))) return 0;
        if (_opt.SortKeys != null && _opt.SortKeys.TryGetValue(((uint)r.Nibble << 28) | (uint)r.Row, out k)) return k & 0xFFFFF;
        if (PortSortIds.Value.TryGetValue(((uint)r.Nibble << 28) | (uint)r.Row, out k)) return k & 0xFFFFF;
        ctx.Group("sort key unknown, written as 0 like DSRSave's editor (menu order only; needs in-game check)", r.Label);
        return 0;
    }

    // ------------------------------------------------------------------ bonfire Attune Magic

    /// <summary>DSR's bonfire menu offers "Attune Magic" only with this event flag on: script\talk t100001.esd, state 4,
    /// AddTalkListData(5, 15000130, 719) (GearPort dsr-esd, 2026-11-05). Normal play sets it; a character the writer gives
    /// spells to may never have. OBSERVED: kit boot p8 had no Attune Magic with it off, p9 had it with it set.</summary>
    public const int AttuneMagicFlag = 719;

    /// <summary>When the written inventory holds a spell, sets <see cref="AttuneMagicFlag"/> (a no-op when it is on). The flag
    /// region is located as the reader does (DsrEventFlags.FindWorldBlock); without it the write goes on with a warning.</summary>
    static void ApplyAttuneFlag(List<Resolved> resolved, DsrByteEditor ed, Ctx ctx)
    {
        if (!resolved.Any(r => r.Category == ItemCategory.Spell)) return;
        if (DsrEventFlags.FindWorldBlock(ed.Data) is not { } block)
        {
            ctx.Warnings.Add($"event flag {AttuneMagicFlag} (bonfire Attune Magic) not set: the event-flag region was not found; the spells may not be attunable at bonfires");
            return;
        }
        var (at, mask) = DsrEventFlags.Locate(AttuneMagicFlag, block.EventFlags);
        if ((ed.Data[at] & mask) != 0) { ctx.Checks.Add($"event flag {AttuneMagicFlag} (bonfire Attune Magic) already on"); return; }
        ed.U8(at, (byte)(ed.Data[at] | mask), $"event flag {AttuneMagicFlag}");
        ctx.Checks.Add($"event flag {AttuneMagicFlag} set (+0x{at:X} |= 0x{mask:X2}): the slot holds spells, and DSR's bonfire menu offers Attune Magic only with it");
    }

    // ------------------------------------------------------------------ attunement

    /// <summary>DS1's attunement slots for an Attunement value (0 below 10; 10 at 50+). The 10 at ATN 52 is OBSERVED (kit boot
    /// p11's slot bar); the steps are the DS1 table (INFERRED, the same game data).</summary>
    public static int AttunementSlots(int atn) => atn switch
    {
        < 10 => 0, < 12 => 1, < 14 => 2, < 16 => 3, < 19 => 4, < 23 => 5, < 28 => 6, < 34 => 7, < 41 => 8, < 50 => 9, _ => 10,
    };

    /// <summary>The attuned spells in the record at <see cref="DsrSaveLayout.Attuned"/>: the spell ids of the used pairs,
    /// in slot order (empty pairs are (-1, 0); the game packs them to the front).</summary>
    public static List<int> ReadAttuned(byte[] slot)
    {
        var l = new List<int>();
        for (int k = 0; k < L.AttunedRecords; k++)
        {
            int id = BinaryPrimitives.ReadInt32LittleEndian(slot.AsSpan(L.Attuned + 8 * k));
            if (id != -1) l.Add(id);
        }
        return l;
    }

    /// <summary>
    /// Writes plan.Attuned into the 12 (u32 spell id, u32 usesÃ—3) pairs at +0xE364 and the selected pair at +0xE3C4
    /// (docs/research/dsr-attunement.md). OBSERVED in kit boots p9-p12: the game writes (id, 3 Ã— remaining uses) per
    /// attuned spell, packed to the front, the rest (-1, 0), and +0xE3C4 = 0 with spells, -1 without; a save with pairs
    /// written as (id, 0) loaded with all 5 spells attuned at full uses and cast (p12). The writer writes (id, 0), the form
    /// p12 proved, and lets the game fill the uses at the next bonfire rest; plan.AttunedUses writes uses now (3 x uses),
    /// needed to cast before any rest (2026-11-17, run 22 dc05: (3000, 0) loaded with no uses, R1 swung). Each spell must be a goods record of the slot after the write. Without
    /// plan.Attuned, a write that drops a spell that stays attuned is refused (an attuned spell the slot no longer holds
    /// was never seen).
    /// </summary>
    void ApplyAttunement(WritePlan plan, DsrByteEditor ed, Ctx ctx)
    {
        byte[] c = ed.Data;
        var held = new HashSet<int>();
        for (int i = 0; i < L.InventoryCapacity; i++)
        {
            var r = Rec.Read(c, i);
            if (r.Used && r.Type == L.TypeGoods) held.Add((int)r.Id);
        }
        var current = ReadAttuned(c);
        if (plan.Attuned == null)
        {
            foreach (int id in current.Where(id => !held.Contains(id)))
                ctx.Problems.Add($"the plan removes spell {Named(4, id, Migration.SpellPorts.Get(Game.Dsr, id)?.Name ?? id.ToString())}, which is attuned in slot {plan.Slot}; list the spells that stay attuned in Attuned, or keep the spell");
            return;
        }
        var spells = plan.Attuned;
        if (spells.Count > L.AttunedRecords) { ctx.Problems.Add($"Attuned lists {spells.Count} spells; DSR has {L.AttunedRecords} attunement records"); return; }
        foreach (var g in spells.GroupBy(x => x).Where(g => g.Count() > 1))
            ctx.Problems.Add($"Attuned lists spell {g.Key} {g.Count()} times");
        foreach (int id in spells)
        {
            bool port = Migration.SpellPorts.Get(Game.Dsr, id) != null && !_names.HasRow(ItemCategory.Spell, id);
            if (!_names.HasRow(ItemCategory.Spell, id) && !(port && _opt.AllowModIds))
                ctx.Problems.Add(port ? $"Attuned: {id} is a GearPort spell port, which exists only with the Collection's DSR param patch (pass AllowModIds)"
                                      : $"Attuned: {id} is not a DSR spell (Magic row)");
            else if (!held.Contains(id))
                ctx.Problems.Add($"Attuned: spell {Named(4, id, Migration.SpellPorts.Get(Game.Dsr, id)?.Name ?? id.ToString())} is not held after the write; a spell must be in the inventory to be attuned");
        }
        if (ctx.Problems.Count > 0) return;
        int atn = (int)ed.ReadU32(StatOffsets[1]);
        int slots = AttunementSlots(atn);
        if (spells.Count > slots)
            ctx.Warnings.Add($"Attuned: {spells.Count} spells at ATN {atn}, which gives {slots} slot(s) without rings, and some spells take two; how the game treats too many is unknown (in-game check)");
        ctx.Warnings.Add("Attuned: INFERRED format (spell id, 0) per pair at +0xE364, from game-written saves of kit boots p9-p12; a writer-made save loaded attuned and cast in p12 (docs/research/dsr-attunement.md) after a bonfire rest; without AttunedUses a pair has 0 uses until the next rest (run 22 dc05: no cast, melee R1)");
        foreach (var (id, n) in plan.AttunedUses ?? new Dictionary<int, int>())
            if (!spells.Contains(id)) { ctx.Problems.Add($"AttunedUses names spell {id}, which is not in Attuned"); return; }
            else if (n < 0 || n > 255) { ctx.Problems.Add($"AttunedUses: {n} uses for spell {id} (0-255)"); return; }
        for (int k = 0; k < L.AttunedRecords; k++)
        {
            bool used = k < spells.Count;
            uint id = used ? (uint)spells[k] : Empty;
            int at = L.Attuned + 8 * k;
            // 2026-11-17: given uses are written as 3 x uses (the game's own form); (id, 0) means no uses until a bonfire rest
            if (used && plan.AttunedUses?.TryGetValue(spells[k], out int uses) == true)
            {
                if (ed.ReadU32(at) != id) ed.U32(at, id, "attunement");
                if (ed.ReadU32(at + 4) != (uint)(3 * uses)) ed.U32(at + 4, (uint)(3 * uses), "attunement uses");
                continue;
            }
            // A pair that already holds this spell keeps the game's own uses value; an empty pair is (-1, 0).
            if (ed.ReadU32(at) == id && (used || ed.ReadU32(at + 4) == 0)) continue;
            ed.U32(at, id, "attunement");
            ed.U32(at + 4, 0, "attunement");
        }
        int sel = spells.Count > 0 ? 0 : -1;
        if (ed.ReadI32(L.AttunedSelected) != sel) ed.U32(L.AttunedSelected, unchecked((uint)sel), "selected attunement");
        ctx.Checks.Add($"attunement: {spells.Count} of {L.AttunedRecords} pairs written ({string.Join(", ", spells)}), the rest (-1, 0); selected pair {sel}");
    }

    // ------------------------------------------------------------------ last-played slot

    void ApplyLastPlayed(WritePlan plan, DsrSaveFile file, DsrByteEditor ed, DsrByteEditor med, Ctx ctx)
    {
        // Two facts were found (docs/research/write-dsr.md): each character entry holds the FILETIME of its last save at
        // +0x1A0 (followed by the version text "1.03.1"), and USER_DATA010 +0x49 holds the index of the slot with the
        // newest one (4 = slot 5 on Michael's file; 0 = the only character of the DSRSave sample). No tool documents
        // either, so the writer first checks that THIS file agrees with that reading, then makes the plan's slot the newest
        // in both places, which is what the game itself leaves after saving that slot.
        var times = new Dictionary<int, long>();
        for (int s = 1; s <= L.SlotCount; s++)
        {
            if (!DsrSaveReader.IsSlotOccupied(file, s)) continue;
            var c = s == plan.Slot ? ed.Data : file.Character(s)!;
            long ft = BinaryPrimitives.ReadInt64LittleEndian(c.AsSpan(L.SaveTimestamp));
            bool version = c[L.SaveVersionText] == (byte)'1' && c[L.SaveVersionText + 1] == (byte)'.';
            DateTime t;
            try { t = DateTime.FromFileTimeUtc(ft); } catch (ArgumentOutOfRangeException) { t = DateTime.MinValue; }
            if (!version || t.Year is < 2018 or > 2100)
            { ctx.Problems.Add($"MakeLastPlayed: slot {s} has no save timestamp at +0x{L.SaveTimestamp:X} (reads 0x{ft:X}, version text {(version ? "present" : "missing")}); the last-played layout does not validate here, so it is not written"); return; }
            times[s] = ft;
        }
        int cur = med.Data[L.MenuLastSlot];
        long newest = times.Values.Max();
        int newestSlot = times.Where(kv => kv.Value == newest).Select(kv => kv.Key).First();
        if (cur + 1 != newestSlot || times.Count(kv => kv.Value == newest) > 1)
        {
            // The field no longer names the newest-stamped slot: on 2026-11-06 a DSR session moved Michael's +0x49 from 5 to
            // 0 without saving any character, and every Continue since loaded slot 1 (another character) while the launcher
            // refused the trip. Continue follows +0x49 (observed: with it at 0 a skip-title boot loaded slot 1, dscboot read
            // loaded slot 0), so the field is written for the TARGET slot anyway, with its save stamp made the newest as
            // the game itself leaves it. The target is known to be an occupied character with a valid stamp (checked above
            // and when the plan was made); dscboot closes the game at once if a different slot is loaded all the same.
            ctx.Checks.Add($"last-played field did not validate (read {cur}, newest-stamped slot {newestSlot}); wrote target slot {plan.Slot}");
            ctx.Warnings.Add($"MakeLastPlayed: USER_DATA010 +0x{L.MenuLastSlot:X} read {cur} although slot {newestSlot} has the newest save stamp; it was set to slot {plan.Slot} (the target) without the usual cross-check");
            med.U8(L.MenuLastSlot, (byte)(plan.Slot - 1), "last-played slot");
            long othersNewest = times.Where(kv => kv.Key != plan.Slot).Select(kv => kv.Value).DefaultIfEmpty(0).Max();
            if (othersNewest >= times[plan.Slot])
                ed.U64(L.SaveTimestamp, (ulong)(othersNewest + OneSecond), "save timestamp");
            return;
        }
        long mine = times[plan.Slot];
        bool stampNeeded = times.Any(kv => kv.Key != plan.Slot && kv.Value >= mine);
        if (cur == plan.Slot - 1 && !stampNeeded)
        {
            ctx.Checks.Add($"last-played: slot {plan.Slot} already has the newest save timestamp and USER_DATA010 +0x{L.MenuLastSlot:X} = {cur}; nothing to write");
            return;
        }
        // The reading "+0x49 = slot saved last" is only confirmed by a file on which it differs from the other readings that
        // fit the two files seen so far: "highest occupied slot" and "number of characters - 1". On Michael's file the newest
        // stamp is HAVAL's, the character in the highest slot (5 of 5), so all three give 4.
        int highest = times.Keys.Max(), count = times.Count;
        bool discriminates = newestSlot != highest && newestSlot != count;
        if (!discriminates && !_opt.AllowUnconfirmedLastPlayed)
        {
            // Ambiguous file (Michael's on 2026-11-16: 7 characters, slot 7 the newest, so all three readings give 6). This
            // used to refuse, which halted every skip-title DSR trip of a character in another slot. The branch above already
            // writes the field for the target when it does not validate at all, on the 2026-11-06 observation that Continue
            // follows +0x49, and dscboot closes the game if another slot loads anyway. The ambiguous case is no riskier, so it
            // is written the same way, with a warning, instead of refused.
            ctx.Checks.Add($"last-played field is ambiguous (read {cur}: slot saved last = slot {newestSlot}, highest occupied = slot {highest}, characters - 1 with {count} characters); wrote target slot {plan.Slot} as when the field does not validate");
            ctx.Warnings.Add($"MakeLastPlayed: USER_DATA010 +0x{L.MenuLastSlot:X} = {cur} fits \"slot saved last\" (slot {newestSlot}) but equally \"highest occupied slot\" (slot {highest}) and \"characters - 1\" ({count} characters); it was set to slot {plan.Slot} (the target) and that slot's save stamp made the newest, as when the field does not validate");
            if (cur != plan.Slot - 1) med.U8(L.MenuLastSlot, (byte)(plan.Slot - 1), "last-played slot");
            if (stampNeeded)
                ed.U64(L.SaveTimestamp, (ulong)(times.Where(kv => kv.Key != plan.Slot).Max(kv => kv.Value) + OneSecond), "save timestamp");
            return;
        }
        ctx.Checks.Add($"last-played layout validates: USER_DATA010 +0x{L.MenuLastSlot:X} = {cur} names slot {newestSlot}, whose save timestamp is the newest of {times.Count}{(discriminates ? "; this file tells the reading apart from 'highest slot' and 'characters - 1'" : "; NOT told apart from 'highest slot' / 'characters - 1' (AllowUnconfirmedLastPlayed)")}");
        if (cur != plan.Slot - 1) med.U8(L.MenuLastSlot, (byte)(plan.Slot - 1), "last-played slot");
        if (stampNeeded)
            ed.U64(L.SaveTimestamp, (ulong)(times.Where(kv => kv.Key != plan.Slot).Max(kv => kv.Value) + OneSecond), "save timestamp");
        ctx.Warnings.Add($"MakeLastPlayed: USER_DATA010 +0x49 and the slot's save timestamp are inferred from two saves, no tool documents them{(discriminates ? "" : ", and this file does not tell +0x49 apart from 'highest occupied slot'")}; that Continue loads this slot needs an in-game check");
    }

    // ------------------------------------------------------------------ verification

    void Verify(string outFull, byte[] inRaw, DsrSaveFile inFile, DsrSaveContainer inBox, Dictionary<string, byte[]> built, WritePlan plan,
        GameCharacter before, List<Resolved>? res, int[]? planToRecord, Ctx ctx, List<string> fails)
    {
        byte[] outRaw = File.ReadAllBytes(outFull);
        if (outRaw.Length != inRaw.Length) { fails.Add($"output is {outRaw.Length} bytes, input {inRaw.Length}"); return; }
        var outBox = DsrSaveContainer.Parse(outRaw);
        var changedRanges = inBox.Entries.Where(e => built.ContainsKey(e.Name)).ToList();
        // Bytes that differ outside every re-encrypted entry (its IV + ciphertext, and its MD5).
        int diffOutside = ByteDiff.CountOutside(inRaw, outRaw,
            changedRanges.SelectMany(e => new[] { ((long)e.Offset + 16, (long)e.Offset + e.Size), ((long)e.Offset, (long)e.Offset + 16) }));
        foreach (var e in changedRanges)
        {
            var oe = outBox.Find(e.Name)!;
            if (oe.Offset != e.Offset || oe.Size != e.Size) fails.Add($"{e.Name} moved or changed size");
            if (!inRaw.AsSpan(e.Offset + 16, 16).SequenceEqual(outRaw.AsSpan(oe.Offset + 16, 16))) fails.Add($"{e.Name}: IV changed");
        }
        if (diffOutside > 0) fails.Add($"{diffOutside} raw bytes outside the re-encrypted entries changed");
        else ctx.Checks.Add($"raw file: same length; every byte outside {(changedRanges.Count == 0 ? "(no entry)" : string.Join(" + ", changedRanges.Select(e => e.Name)))} identical; changed entries keep offset, size and IV");

        // inFile is the input as parsed before the edit (the writer never edits its arrays: every edit goes to a clone in
        // DsrByteEditor); the output is parsed from the bytes just re-read from disk instead of reading the file a second time.
        var outFile = DsrSaveFile.Parse(outRaw, outFull);
        if (outFile.Problems.Count > 0) fails.AddRange(outFile.Problems.Select(p => "output container: " + p));
        int same = 0;
        foreach (var n in inFile.EntryNames)
        {
            var a = inFile.Entry(n)!; var b = outFile.Entry(n);
            if (b == null) { fails.Add($"{n} missing in the output"); continue; }
            if (built.TryGetValue(n, out var want)) { if (!b.AsSpan().SequenceEqual(want)) fails.Add($"{n} does not decrypt to the plaintext the writer built"); }
            else if (!a.AsSpan().SequenceEqual(b)) fails.Add($"{n} was not edited but decrypts differently");
            else same++;
        }
        if (fails.Count == 0) ctx.Checks.Add($"output container: every MD5 and length prefix valid; {same} untouched entries decrypt byte-identical to the input; {built.Count} edited entr{(built.Count == 1 ? "y decrypts" : "ies decrypt")} to exactly the built plaintext");

        // Re-read with the reader and compare every planned field.
        var after = _reader.ReadSlot(outFile, plan.Slot);
        if (after == null) { fails.Add($"slot {plan.Slot} no longer reads"); return; }
        var cmp = new List<string>();
        void Eq<T>(string what, T want, T got) { if (!EqualityComparer<T>.Default.Equals(want, got)) fails.Add($"{what}: planned {want}, read back {got}"); else cmp.Add(what); }
        Eq("name", plan.Name ?? before.Name, after.Name);
        if (plan.Stats != null) Eq("stats", string.Join(" ", plan.Stats), string.Join(" ", after.Stats.Select(s => s.Value)));
        else Eq("stats (unchanged)", string.Join(" ", before.Stats.Select(s => s.Value)), string.Join(" ", after.Stats.Select(s => s.Value)));
        if (plan.SoulLevel is int sl) Eq("soul level", sl, after.SoulLevel);
        Eq("souls", plan.Souls ?? before.Souls, after.Souls);
        Eq("play time", before.PlayTimeSeconds, after.PlayTimeSeconds);
        if (plan.Spawn is { } spawn)
        {
            var got = ReadSpawn(outFile.Character(plan.Slot)!);
            if (got is not { } g || g.Map != spawn.MapId || g.X != spawn.X || g.Y != spawn.Y || g.Z != spawn.Z || g.Angle != spawn.AngleRad)
                fails.Add($"spawn: planned {spawn}, read back {(got is { } r ? $"map 0x{r.Map:X8} ({r.X}, {r.Y}, {r.Z}) facing {r.Angle}" : "no position section")}");
            else cmp.Add("spawn");
        }
        Eq("deaths", before.Deaths, after.Deaths);
        Eq("bosses", string.Join(",", before.BossesDefeated), string.Join(",", after.BossesDefeated));
        if (plan.Humanity is { } wantH)
        {
            var h = Saves.HumanityReader.ReadDsr(outFile, plan.Slot);
            if (h is not { FormKnown: true } || h.IsHuman != wantH.IsHuman) fails.Add($"re-read: form {h?.Label ?? "unreadable"}, planned {(wantH.IsHuman ? "Human" : "Hollow")}");
            else cmp.Add($"human/hollow form ({h.Label})");
        }
        {
            var attSlot = outFile.Character(plan.Slot)!;
            var att = ReadAttuned(attSlot);
            if (plan.Attuned != null)
            {
                if (!att.SequenceEqual(plan.Attuned)) fails.Add($"re-read attuned {string.Join(",", att)} != planned {string.Join(",", plan.Attuned)}");
                else
                {
                    int sel = BinaryPrimitives.ReadInt32LittleEndian(attSlot.AsSpan(L.AttunedSelected));
                    bool tailOk = Enumerable.Range(plan.Attuned.Count, L.AttunedRecords - plan.Attuned.Count)
                        .All(k => BinaryPrimitives.ReadUInt32LittleEndian(attSlot.AsSpan(L.Attuned + 8 * k)) == Empty && BinaryPrimitives.ReadUInt32LittleEndian(attSlot.AsSpan(L.Attuned + 8 * k + 4)) == 0);
                    if (!tailOk) fails.Add("re-read: an attunement pair after the attuned spells is not (-1, 0)");
                    else if (sel != (plan.Attuned.Count > 0 ? 0 : -1)) fails.Add($"re-read: selected attunement {sel}");
                    else cmp.Add($"attunement ({att.Count} spells, the rest empty, selected {sel})");
                }
            }
            else if (!att.SequenceEqual(ReadAttuned(inFile.Character(plan.Slot)!))) fails.Add("attunement changed although the plan has no Attuned");
        }
        var newWarn = after.Warnings.Except(before.Warnings).ToList();
        if (newWarn.Count > 0) fails.Add($"the reader warns about the output where it did not about the input: {string.Join(" | ", newWarn)}");
        if (res != null)
        {
            string Sig(ItemCategory cat, int id, int q, int up, string? inf, bool box) => $"{(box ? "box " : "")}{cat}:{id}:{q}:{up}:{(string.IsNullOrEmpty(inf) || inf == "Normal" ? "" : inf)}";
            // Without ReplaceStorage the box is left alone: compare the held inventory only.
            var want = plan.Items!.Where((_, k) => !ctx.NotWritten.Contains(k)).Select(i => Sig(i.Category, i.Id, i.Quantity, i.Upgrade, i.Infusion, i.InStorage)).OrderBy(x => x, StringComparer.Ordinal).ToList();
            var got = after.Inventory.Where(i => plan.ReplaceStorage || !i.InStorage).Select(i => Sig(i.Category, i.Id, i.Quantity, i.Upgrade, i.Infusion, i.InStorage)).OrderBy(x => x, StringComparer.Ordinal).ToList();
            if (!want.SequenceEqual(got))
                fails.Add($"inventory read back differs from the plan: missing [{string.Join(", ", want.Except(got).Take(8))}], extra [{string.Join(", ", got.Except(want).Take(8))}]");
            else cmp.Add($"inventory ({got.Count} items)");
            var c = outFile.Character(plan.Slot)!;
            for (int j = 0; j < res.Count; j++)
            {
                int at = planToRecord![res[j].PlanIndex];
                var r = Rec.Read(c, at);
                if (!r.Used || r.Type != res[j].Type || r.Id != (uint)res[j].Stored || r.Qty != (uint)res[j].Quantity || (r.Order & 0xFFF) != at)
                    fails.Add($"record {at} does not hold {res[j].Label}");
            }
            if (plan.Equipped is { } eq)
            {
                int? RowOf(int? pi) => pi is int p ? plan.Items![p].Id : null;
                var lo = after.Equipped!;
                Eq("R1/R2", $"{RowOf(eq.RightHand.ElementAtOrDefault(0))}/{RowOf(eq.RightHand.ElementAtOrDefault(1))}", $"{lo.RightHand[0]}/{lo.RightHand[1]}");
                Eq("L1/L2", $"{RowOf(eq.LeftHand.ElementAtOrDefault(0))}/{RowOf(eq.LeftHand.ElementAtOrDefault(1))}", $"{lo.LeftHand[0]}/{lo.LeftHand[1]}");
                Eq("armour", $"{RowOf(eq.Head)}/{RowOf(eq.Chest)}/{RowOf(eq.Hands)}/{RowOf(eq.Legs)}", $"{lo.Head}/{lo.Chest}/{lo.Hands}/{lo.Legs}");
                Eq("rings", $"{RowOf(eq.Rings.ElementAtOrDefault(0))}/{RowOf(eq.Rings.ElementAtOrDefault(1))}", $"{lo.Rings[0]}/{lo.Rings[1]}");
                void Slot(int k, int? pi)
                {
                    if (pi is not int p) return;
                    int at = planToRecord![p];
                    if (BinaryPrimitives.ReadInt32LittleEndian(c.AsSpan(L.EquipIndex + 4 * k)) != at) fails.Add($"equip slot {SlotName(k)} does not point at record {at}");
                }
                Slot(L.SlotR1, eq.RightHand.ElementAtOrDefault(0)); Slot(L.SlotR2, eq.RightHand.ElementAtOrDefault(1));
                Slot(L.SlotL1, eq.LeftHand.ElementAtOrDefault(0)); Slot(L.SlotL2, eq.LeftHand.ElementAtOrDefault(1));
                Slot(L.SlotHead, eq.Head); Slot(L.SlotChest, eq.Chest); Slot(L.SlotHands, eq.Hands); Slot(L.SlotLegs, eq.Legs);
                Slot(L.SlotRing1, eq.Rings.ElementAtOrDefault(0)); Slot(L.SlotRing2, eq.Rings.ElementAtOrDefault(1));
            }
            // Structural invariants of the written slot (same rules the input had to pass).
            int nk = 0, ky = 0, mx = -1;
            for (int i = 0; i < L.InventoryCapacity; i++) { var r = Rec.Read(c, i); if (r.Used) { mx = i; if (i < L.FistsIndex) ky++; else nk++; } }
            if (U32(c, L.NonKeyCount) != nk || U32(c, L.KeyCount) != ky) fails.Add("inventory counters do not match the records");
            if (U32(c, L.InventoryHighWater) < mx) fails.Add("high-water mark below the highest used record");
            for (int k = 0; k < L.EquipSlotCount; k++)
            {
                if (k == L.SlotHair) continue;
                int idx = BinaryPrimitives.ReadInt32LittleEndian(c.AsSpan(L.EquipIndex + 4 * k)), id = BinaryPrimitives.ReadInt32LittleEndian(c.AsSpan(L.EquipIds + 4 * k));
                if (idx < 0) { if (id != -1) fails.Add($"equip slot {SlotName(k)}: no index but id {id}"); continue; }
                var r = Rec.Read(c, idx);
                if (!r.Used || r.Id != (uint)id) fails.Add($"equip slot {SlotName(k)}: index {idx} does not hold id {id}");
            }
            foreach (int k in new[] { L.SlotL1, L.SlotR1, L.SlotL2, L.SlotR2, L.SlotHead, L.SlotChest, L.SlotHands, L.SlotLegs })
                if (BinaryPrimitives.ReadInt32LittleEndian(c.AsSpan(L.EquipIndex + 4 * k)) < 0) fails.Add($"{SlotName(k)} points at nothing (hands need Fists, armour a bare piece)");
            var handRecs = new[] { L.SlotL1, L.SlotR1, L.SlotL2, L.SlotR2 }.Select(k => BinaryPrimitives.ReadInt32LittleEndian(c.AsSpan(L.EquipIndex + 4 * k))).ToList();
            if (handRecs.Distinct().Count() != handRecs.Count) fails.Add("two hand slots point at the same record");
            for (int i = 0; i < L.QuickSlots; i++)
                if (BinaryPrimitives.ReadInt32LittleEndian(c.AsSpan(L.QuickIndexCopy + 4 * i)) != BinaryPrimitives.ReadInt32LittleEndian(c.AsSpan(L.EquipIndex + 4 * (L.SlotQuick1 + i))))
                    fails.Add($"quick-item copy {i + 1} disagrees with the quick slot");
            cmp.Add("record placement, counters, high-water, equipment pointers, quick-item copy");
        }
        var m = outFile.Menu!;
        int rec = L.MenuRecordBase + L.MenuRecordStride * (plan.Slot - 1);
        var oc = outFile.Character(plan.Slot)!;
        Eq("menu record name", after.Name, DsrSaveReader.ReadName(m, rec + L.MenuName));
        Eq("menu record SL", (uint)after.SoulLevel, U32(m, rec + L.MenuSoulLevel));
        Eq("menu record souls earned", U32(oc, L.SoulsEarned), U32(m, rec + L.MenuSoulsEarned));
        if (plan.MakeLastPlayed) Eq("last-played slot", plan.Slot - 1, (int)m[L.MenuLastSlot]);
        else Eq("last-played byte (unchanged)", inFile.Menu![L.MenuLastSlot], m[L.MenuLastSlot]);
        // Other characters: their entries are byte-identical (checked above); the reader must still list the same slots.
        var others0 = _reader.Read(inFile).Where(x => x.Slot != plan.Slot).Select(x => $"{x.Slot}:{x.Name}:{x.SoulLevel}:{x.PlayTimeSeconds}").ToList();
        var others1 = _reader.Read(outFile).Where(x => x.Slot != plan.Slot).Select(x => $"{x.Slot}:{x.Name}:{x.SoulLevel}:{x.PlayTimeSeconds}").ToList();
        Eq("other characters (slot:name:SL:play time)", string.Join(" ", others0), string.Join(" ", others1));
        if (fails.Count == 0) ctx.Checks.Add($"re-read with DsrSaveReader: {string.Join(", ", cmp)} as planned; no new reader warning; menu record in sync");
    }

    // ------------------------------------------------------------------ helpers

    static uint U32(byte[] b, int at) => BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(at));

    static bool SameFile(string a, string b)
    {
        try
        {
            var fa = new FileInfo(a); var fb = new FileInfo(b);
            if (!fa.Exists || !fb.Exists) return false;
            if (fa.Length != fb.Length || fa.LastWriteTimeUtc != fb.LastWriteTimeUtc) return false;
            return string.Equals(Path.GetFullPath(fa.FullName), Path.GetFullPath(fb.FullName), StringComparison.OrdinalIgnoreCase) ||
                   (fa.ResolveLinkTarget(true)?.FullName ?? fa.FullName) == (fb.ResolveLinkTarget(true)?.FullName ?? fb.FullName);
        }
        catch (IOException) { return false; }
    }
}

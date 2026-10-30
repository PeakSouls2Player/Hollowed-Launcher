using System.Text;
using DSCollection.Core.Games.Ds2;
using DSCollection.Core.Games.Ds3;
using DSCollection.Core.Games.Dsr;
using DSCollection.Core.Model;

namespace DSCollection.Core.Saves;

/// <summary>One occupied slot, as a character picker needs it.</summary>
/// <param name="Slot">The reader's slot number (DSR/DS2 1-10, DS3 0-9), the number dsc prints and --slot takes.</param>
/// <param name="Name">The character name, read where the game reader reads it.</param>
/// <param name="SoulLevel">Soul level, read where the game reader reads it.</param>
/// <param name="Class">The starting class (<see cref="StartingClasses"/>).</param>
/// <param name="PlayTimeSeconds">Play time in whole seconds, or null when the save does not give it.</param>
/// <param name="Problem">Set when the slot is listed as occupied but its data could not be anchored. DS3: the other fields
/// then come from the load-screen summary, and a full read of the slot will fail. DSR: the anchor pattern was not found,
/// name and level come from the fixed offsets and may be garbage, and a full read may fail or give garbage too.</param>
public sealed record CharacterSummary(Game Game, int Slot, string Name, int SoulLevel, StartingClassInfo Class, int? PlayTimeSeconds, string? Problem = null)
{
    /// <summary>1-based position on the game's load screen.</summary>
    public int MenuPosition => SaveSlots.MenuPosition(Game, Slot);

    public string? StartingClass => Class.Name;

    /// <summary>h:mm:ss, as dsc prints it, or null.</summary>
    public string? PlayTime => PlayTimeSeconds is int t ? FormatPlayTime(t) : null;

    /// <summary>"NAME (SL n, slot m)" with the load-screen position, as the launcher's character picker shows it.</summary>
    public string Label => $"{Name} (SL {SoulLevel}, slot {MenuPosition})";

    public static string FormatPlayTime(int seconds) => $"{seconds / 3600}:{seconds / 60 % 60:D2}:{seconds % 60:D2}";
}

/// <summary>
/// The occupied slots of a save with name, soul level, starting class and play time, read from the few bytes that hold
/// them. No item names are loaded and no inventory, equipment, event flag or boss is decoded, so it costs little more
/// than decrypting the file (<see cref="SaveFiles.Detect"/>). Occupancy is decided exactly as the game readers decide it
/// (DsrSaveReader / Ds2SaveReader / Ds3SaveReader.IsSlotOccupied), and every field is read where the reader reads it, so
/// the index lists the same slots with the same values as a full read (checked on Michael's four saves by
/// tests/DSCollection.Core.Tests/Saves). Sources per game:
///  - DSR: name, SL and class from the character entry (relative to the anchor the reader locates); play time from the
///    load-menu record in USER_DATA010 when its name and SL match, else the record found by name (the reader's rule);
///  - DS2: name and SL from the character entry; play time from the Data List summary in USER_DATA000;
///  - DS3: name, SL and play time (ms / 1000) from the slot (Ds3SlotLayout); class from USER_DATA010. When the slot
///    cannot be anchored, the USER_DATA010 summary gives name, level and play time and <see cref="CharacterSummary.Problem"/> says why.
/// Read-only.
/// </summary>
public sealed record CharacterIndex(OpenedSave Save, IReadOnlyList<CharacterSummary> Characters)
{
    /// <summary>Detects the game (<see cref="SaveFiles.Detect"/>) and indexes the slots.</summary>
    public static CharacterIndex Read(string path, Game? forced = null) => Read(SaveFiles.Detect(path, forced));

    public static CharacterIndex Read(OpenedSave save)
    {
        var list = new List<CharacterSummary>();
        foreach (int slot in save.SlotNumbers)
            if (Summarize(save, slot) is { } s) list.Add(s);
        return new CharacterIndex(save, list);
    }

    /// <summary>The summary of one slot, or null when it is empty or not a slot number of this game.</summary>
    public static CharacterSummary? Summarize(OpenedSave save, int slot)
    {
        if (!SaveSlots.IsValid(save.Game, slot)) return null;
        return save.Game switch
        {
            Game.Dsr => Dsr(save.Dsr!, slot),
            Game.Ds2 => Ds2(save.Ds2!, slot),
            _ => Ds3(save.Ds3!, slot),
        };
    }

    public CharacterSummary? this[int slot] => Characters.FirstOrDefault(c => c.Slot == slot);

    // ------------------------------------------------------------------ DSR

    static CharacterSummary? Dsr(DsrSaveFile file, int slot)
    {
        if (!DsrSaveReader.IsSlotOccupied(file, slot)) return null;
        byte[] c = file.Character(slot)!;
        int? anchor = DsrSaveReader.FindAnchor(c);
        int shift = anchor is int a ? a - DsrSaveLayout.Anchor : 0;
        string name = DsrSaveReader.ReadName(c, DsrSaveLayout.Name + shift);
        int sl = (int)DsrSaveFile.U32(c, DsrSaveLayout.SoulLevel + shift);
        // The reader also goes on at the fixed offsets when the anchor is missing (with a warning); the values may be noise,
        // and a full read of such a slot can fail. Say so instead of listing the slot as if it were fine.
        string? problem = anchor == null
            ? $"USER_DATA{slot - 1:D3}: character anchor pattern not found with sane stats; name and level read at the fixed offsets (may be garbage)"
            : null;
        return new CharacterSummary(Game.Dsr, slot, name, sl, StartingClasses.Of(file, slot), DsrPlayTime(file.Menu, slot, name, sl), problem);
    }

    /// <summary>DsrSaveReader's play-time rule, without its warnings.</summary>
    static int? DsrPlayTime(byte[]? m, int slot, string name, int sl)
    {
        if (m == null) return null;
        int rec = DsrSaveLayout.MenuRecordBase + DsrSaveLayout.MenuRecordStride * (slot - 1);
        if (rec + DsrSaveLayout.MenuPlayTime + 4 <= m.Length && DsrSaveReader.ReadName(m, rec + DsrSaveLayout.MenuName) == name
            && DsrSaveFile.U32(m, rec + DsrSaveLayout.MenuSoulLevel) == sl)
            return (int)DsrSaveFile.U32(m, rec + DsrSaveLayout.MenuPlayTime);
        if (name.Length == 0) return null;
        byte[] want = Encoding.Unicode.GetBytes(name + "\0");
        int from = 0;
        while (from < m.Length)
        {
            int i = m.AsSpan(from).IndexOf(want);
            if (i < 0) break;
            int at = from + i;
            if (DsrSaveFile.U32(m, at + DsrSaveLayout.MenuSoulLevel) == sl) return (int)DsrSaveFile.U32(m, at + DsrSaveLayout.MenuPlayTime);
            from = at + 2;
        }
        return null;
    }

    // ------------------------------------------------------------------ DS2

    static CharacterSummary? Ds2(Ds2SaveFile file, int slot)
    {
        if (!Ds2SaveReader.IsSlotOccupied(file, slot)) return null;
        byte[] c = file.Character(slot)!;
        byte[] h = file.Header!;
        int rec = Ds2SaveLayout.SummaryBase + Ds2SaveLayout.SummaryStride * (slot - 1);
        return new CharacterSummary(Game.Ds2, slot, Utf16(c, Ds2SaveLayout.Name, 16), (int)U32(c, Ds2SaveLayout.SoulLevel),
            StartingClasses.Of(file, slot), (int)U32(h, rec + Ds2SaveLayout.SumPlayTime));
    }

    // ------------------------------------------------------------------ DS3

    static CharacterSummary? Ds3(Ds3SaveFile file, int slot)
    {
        if (!Ds3SaveReader.IsSlotOccupied(file, slot)) return null;
        var cls = StartingClasses.Of(file, slot);
        try
        {
            var l = Ds3SlotLayout.Parse(file.Slot(slot)!);
            return new CharacterSummary(Game.Ds3, slot, l.Name, l.Player(Ds3SlotLayout.RelSoulLevel), cls, (int)(l.PlayTimeMs / 1000));
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException or IndexOutOfRangeException)
        {
            string problem = $"{Ds3SaveFile.SlotEntry(slot)}: {ex.Message}";
            var sd = file.SummaryData;
            if (sd == null || sd.Length < Ds3Summary.EntryBase + Ds3Summary.EntryStride * Ds3SaveFile.SlotCount)
                return new CharacterSummary(Game.Ds3, slot, "", 0, cls, null, problem);
            var s = new Ds3Summary(sd);
            return new CharacterSummary(Game.Ds3, slot, s.Name(slot), s.Level(slot), cls, s.PlayTimeSeconds(slot), problem + " (name, level and play time from the load screen, USER_DATA010)");
        }
    }

    static uint U32(byte[] b, int at) => at >= 0 && at + 4 <= b.Length ? BitConverter.ToUInt32(b, at) : 0u;

    static string Utf16(byte[] b, int at, int maxChars)
    {
        var sb = new StringBuilder();
        for (int i = 0; i < maxChars && at + 2 * i + 2 <= b.Length; i++)
        {
            char ch = (char)BitConverter.ToUInt16(b, at + 2 * i);
            if (ch == 0) break;
            sb.Append(ch);
        }
        return sb.ToString();
    }
}

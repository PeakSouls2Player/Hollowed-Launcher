using DSCollection.Core.Games.Ds2;
using DSCollection.Core.Games.Ds3;
using DSCollection.Core.Games.Dsr;
using DSCollection.Core.Model;

namespace DSCollection.Core.Saves;

/// <summary>One slot that could not be read, and why.</summary>
public sealed record SlotError(int Slot, string Message)
{
    public override string ToString() => $"slot {Slot}: {Message}";
}

/// <summary>Every character of a save, plus the slots that could not be read (one bad slot does not hide the others).</summary>
public sealed record SaveRead(OpenedSave Save, IReadOnlyList<GameCharacter> Characters, IReadOnlyList<SlotError> Errors);

/// <summary>
/// Full reads of an <see cref="OpenedSave"/> through the game readers (Dsr/Ds2/Ds3SaveReader), with one set of item-name
/// tables shared by every read, created on first use (the row-name files under data/ref are parsed once per process by
/// Common/RowNameCache). Keeping one SaveReaders for the life of the program is fine. Read-only, like the readers.
/// For a slot list (a character picker), use <see cref="CharacterIndex"/>: it decodes no item, flag or boss.
/// </summary>
public sealed class SaveReaders
{
    readonly Lazy<DsrItemNames> _dsrNames;
    readonly Lazy<Ds2ItemNames> _ds2Names;
    readonly Lazy<Ds3ItemNames> _ds3Names;

    public SaveReaders(DsrItemNames? dsrNames = null, Ds2ItemNames? ds2Names = null, Ds3ItemNames? ds3Names = null)
    {
        _dsrNames = dsrNames != null ? new(dsrNames) : new(() => new DsrItemNames());
        _ds2Names = ds2Names != null ? new(ds2Names) : new(() => new Ds2ItemNames());
        _ds3Names = ds3Names != null ? new(ds3Names) : new(() => new Ds3ItemNames());
    }

    public DsrItemNames DsrNames => _dsrNames.Value;
    public Ds2ItemNames Ds2Names => _ds2Names.Value;
    public Ds3ItemNames Ds3Names => _ds3Names.Value;

    /// <summary>The exceptions a reader throws for a slot it cannot make sense of; <see cref="ReadEach"/> turns them into <see cref="SlotError"/>s.</summary>
    public static bool IsSlotFailure(Exception ex) =>
        ex is InvalidDataException or ArgumentException or IndexOutOfRangeException or NotSupportedException;

    /// <summary>
    /// Every slot number of the save with a deferred read: the read returns null for an empty slot and may throw for a
    /// slot it cannot read. One reader instance is made per call (the readers keep the boss tables).
    /// </summary>
    public IEnumerable<(int Slot, Func<GameCharacter?> Read)> Slots(OpenedSave save)
    {
        switch (save.Game)
        {
            case Game.Dsr:
            {
                var reader = new DsrSaveReader(DsrNames);
                for (int slot = 1; slot <= DsrSaveLayout.SlotCount; slot++) { int s = slot; yield return (s, () => reader.ReadSlot(save.Dsr!, s)); }
                break;
            }
            case Game.Ds2:
            {
                var reader = new Ds2SaveReader(Ds2Names);
                for (int slot = 1; slot <= Ds2SaveLayout.SlotCount; slot++) { int s = slot; yield return (s, () => reader.ReadSlot(save.Ds2!, s)); }
                break;
            }
            case Game.Ds3:
            {
                var reader = new Ds3SaveReader(Ds3Names);
                for (int slot = 0; slot < Ds3SaveFile.SlotCount; slot++) { int s = slot; yield return (s, () => reader.ReadSlot(save.Ds3!, s)); }
                break;
            }
        }
    }

    /// <summary>One slot, or null when it is empty or not a slot number of this game. Throws what the reader throws.</summary>
    public GameCharacter? ReadSlot(OpenedSave save, int slot)
    {
        if (!SaveSlots.IsValid(save.Game, slot)) return null;
        return save.Game switch
        {
            Game.Dsr => new DsrSaveReader(DsrNames).ReadSlot(save.Dsr!, slot),
            Game.Ds2 => new Ds2SaveReader(Ds2Names).ReadSlot(save.Ds2!, slot),
            _ => new Ds3SaveReader(Ds3Names).ReadSlot(save.Ds3!, slot),
        };
    }

    /// <summary>Every occupied slot, in slot order. The first slot that cannot be read throws (what MigrationSaves.Read does).</summary>
    public IReadOnlyList<GameCharacter> ReadAll(OpenedSave save)
    {
        var list = new List<GameCharacter>();
        foreach (var (_, read) in Slots(save))
            if (read() is { } c) list.Add(c);
        return list;
    }

    /// <summary>Every occupied slot; a slot that cannot be read is reported in <see cref="SaveRead.Errors"/> instead of throwing.
    /// It catches <see cref="IsSlotFailure"/>, EndOfStreamException and ArithmeticException (dsc show catches only the first
    /// set and is left as it was).</summary>
    public SaveRead ReadEach(OpenedSave save)
    {
        var list = new List<GameCharacter>();
        var errors = new List<SlotError>();
        foreach (var (slot, read) in Slots(save))
        {
            try
            {
                if (read() is { } c) list.Add(c);
            }
            // ArithmeticException: DsrSaveReader sums the attributes with checked arithmetic, and a slot whose data is noise
            // (anchor not found, fixed offsets read anyway) overflows there (observed on a copy of DRAKS0005.sl2 with slot 5's
            // entry overwritten). It is one slot's failure, so it must not hide the other slots.
            catch (Exception ex) when (IsSlotFailure(ex) || ex is EndOfStreamException or ArithmeticException)
            {
                errors.Add(new SlotError(slot, ex.Message));
            }
        }
        return new SaveRead(save, list, errors);
    }
}

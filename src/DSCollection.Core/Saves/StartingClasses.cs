using DSCollection.Core.Games.Ds2;
using DSCollection.Core.Games.Ds3;
using DSCollection.Core.Games.Dsr;
using DSCollection.Core.Model;

namespace DSCollection.Core.Saves;

/// <summary>A slot's starting class as the save records it.</summary>
/// <param name="Name">The class name (the row StatClassTables and the migrator key on), or null when unknown.</param>
/// <param name="Id">The raw class id read from the save, or null when nothing could be read.</param>
/// <param name="Source">Where it was read, or why it could not be (the text dsc show prints in brackets).</param>
public sealed record StartingClassInfo(string? Name, int? Id, string? Source)
{
    public static StartingClassInfo None { get; } = new(null, null, null);
}

/// <summary>
/// The starting class of a slot, which GameCharacter does not carry but the stat import needs as its baseline:
///  - DSR: class byte in the character entry (DsrSaveLayout.Class, relative to the anchor the reader locates), ids 0-9
///    in <see cref="DsrSaveReader.ClassNames"/> order;
///  - DS2: u8 at character entry +0x404 (<see cref="Ds2SaveLayout.StartingClass"/>), ids in <see cref="Ds2ClassIds"/>;
///  - DS3: USER_DATA010 per-slot summary byte (<see cref="Ds3Summary.StartingClass"/>), ids 0-9 in
///    <see cref="Ds3Summary.ClassNames"/> order.
/// One implementation for dsc show, dsc import / write / migrate (it replaces their use of MigrationSaves.StartingClass,
/// with the same results) and the launcher. Read-only, and cheap: no item names are loaded.
/// </summary>
public static class StartingClasses
{
    /// <summary>DS2 starting-class byte (character +0x404) values. MIKE 9 / test 7 seen on Michael's save; the rest from sl2-analyzer (docs/research/save-ds2.md).</summary>
    public static IReadOnlyDictionary<int, string> Ds2ClassIds { get; } = new Dictionary<int, string>
    {
        [1] = "Warrior", [2] = "Knight", [4] = "Bandit", [6] = "Cleric", [7] = "Sorcerer", [8] = "Explorer", [9] = "Swordsman", [10] = "Deprived",
    };

    /// <summary>The starting class of <paramref name="slot"/> (the reader's slot number) of an opened save.</summary>
    public static StartingClassInfo Of(OpenedSave save, int slot) => save.Game switch
    {
        Game.Dsr => Of(save.Dsr!, slot),
        Game.Ds2 => Of(save.Ds2!, slot),
        Game.Ds3 => Of(save.Ds3!, slot),
        _ => StartingClassInfo.None,
    };

    /// <summary>Opens <paramref name="savePath"/> as <paramref name="game"/> and reads the class name; null when unknown.
    /// Same contract as MigrationSaves.StartingClass.</summary>
    public static string? NameOf(Game game, string savePath, int slot) => game switch
    {
        Game.Dsr => Of(DsrSaveFile.Open(savePath), slot).Name,
        Game.Ds2 => Of(Ds2SaveFile.Open(savePath), slot).Name,
        Game.Ds3 => Of(Ds3SaveFile.Open(savePath), slot).Name,
        _ => null,
    };

    /// <summary>DSR: the class byte, read where <see cref="DsrSaveReader.ReadDetails"/> reads it.</summary>
    public static StartingClassInfo Of(DsrSaveFile file, int slot)
    {
        if (slot is < 1 or > DsrSaveLayout.SlotCount || !DsrSaveReader.IsSlotOccupied(file, slot))
            return new(null, null, "slot details not readable");
        var c = file.Character(slot)!;
        int shift = (DsrSaveReader.FindAnchor(c) ?? DsrSaveLayout.Anchor) - DsrSaveLayout.Anchor;
        int at = DsrSaveLayout.Class + shift;
        int id = at >= 0 && at < c.Length ? c[at] : -1;
        return id >= 0 && id < DsrSaveReader.ClassNames.Count
            ? new(DsrSaveReader.ClassNames[id], id, $"class byte +0x{DsrSaveLayout.Class:X} (id {id})")
            : new(null, id, $"class byte reads {id}, not 0-9");
    }

    /// <summary>DS2: the class byte at character entry +0x404.</summary>
    public static StartingClassInfo Of(Ds2SaveFile file, int slot)
    {
        var ch = slot is >= 1 and <= Ds2SaveLayout.SlotCount ? file.Character(slot) : null;
        if (ch == null || ch.Length <= Ds2SaveLayout.StartingClass) return new(null, null, "character entry too short");
        int id = ch[Ds2SaveLayout.StartingClass];
        return Ds2ClassIds.TryGetValue(id, out var n)
            ? new(n, id, $"class byte +0x{Ds2SaveLayout.StartingClass:X} (id {id})")
            : new(null, id, $"class byte +0x{Ds2SaveLayout.StartingClass:X} reads {id}, unknown id");
    }

    /// <summary>DS3: the class byte of the slot's load-screen summary in USER_DATA010.</summary>
    public static StartingClassInfo Of(Ds3SaveFile file, int slot)
    {
        var sd = file.SummaryData;
        if (sd == null || sd.Length < Ds3Summary.EntryBase + Ds3Summary.EntryStride * Ds3SaveFile.SlotCount || slot is < 0 or >= Ds3SaveFile.SlotCount)
            return new(null, null, "USER_DATA010 missing");
        int id = new Ds3Summary(sd).StartingClass(slot);
        return id < Ds3Summary.ClassNames.Count
            ? new(Ds3Summary.ClassNames[id], id, $"USER_DATA010 class byte (id {id})")
            : new(null, id, $"USER_DATA010 class byte reads {id}, unknown id");
    }
}

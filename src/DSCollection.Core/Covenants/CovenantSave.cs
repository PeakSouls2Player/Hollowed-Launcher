using DSCollection.Core.Games.Ds2;
using DSCollection.Core.Games.Ds3;
using DSCollection.Core.Games.Dsr;
using DSCollection.Core.Model;

namespace DSCollection.Core.Covenants;

/// <summary>
/// Where each game's save keeps the covenant its character has joined. Pure reads over decrypted save bytes; nothing here
/// writes, and a covenant is only ever read from its own game's save. Evidence per game (docs/research/covenants.md):
///  - DSR: u8 at character entry <see cref="DsrSaveLayout.Covenant"/> (+0x163 with the length prefix), 0 none .. 9 Chaos
///    Servant (DSRSave's CovenantEditor; = PlayerGameData +0x113 like DSR-Gadget). Michael's slot 1, a Knight, reads 1 = Way
///    of White, the covenant Knights start in; his four other characters read 0.
///  - DS2: u8 at character entry <see cref="Ds2Covenant"/> (+0xC1, sl2-analyzer). All of Michael's DS2 characters read 0 and
///    hold no covenant seal, so a non-zero value has not been seen: unverified.
///  - DS3: the covenant item worn in equip slot 21 (er-save-manager, the TGA cheat table and sl2-analyzer agree on the slot
///    order), an EquipParamAccessory row below 20000. Empty (0xFFFFFFFF) on all of Michael's slots.
/// Per-covenant offering counts and ranks are not located in any of the three saves; see <see cref="CovenantStanding"/>.
/// </summary>
public static class CovenantSave
{
    /// <summary>DS2: offset of the current-covenant byte in a decrypted character entry (sl2-analyzer; unverified).</summary>
    public const int Ds2Covenant = 0xC1;

    /// <summary>DSR: the covenant id (0 = none) of a decrypted character entry whose block sits <paramref name="anchorShift"/> bytes off.</summary>
    public static int? Dsr(byte[] entry, int anchorShift = 0)
    {
        int at = DsrSaveLayout.Covenant + anchorShift;
        return at >= 0 && at < entry.Length ? entry[at] : null;
    }

    /// <summary>DS2: the current-covenant byte (0 = none) of a decrypted character entry.</summary>
    public static int? Ds2(byte[] entry) => Ds2Covenant < entry.Length ? entry[Ds2Covenant] : null;

    /// <summary>DS3: the covenant item worn in equip slot 21, or 0 when the slot is empty or holds something else.</summary>
    public static int? Ds3(byte[] slotData)
    {
        Ds3SlotLayout layout;
        try { layout = Ds3SlotLayout.Parse(slotData); }
        catch (InvalidDataException) { return null; }
        uint id = (uint)layout.Player(Ds3SlotLayout.RelEquipIds + 4 * Ds3SaveWriter.CovenantSlot);
        return id is > 0 and < 20000 ? (int)id : 0;
    }

    /// <summary>
    /// The joined covenant of one character, read straight from its save file: the id the game's table uses (0 = none), or
    /// null when the slot is empty or the save cannot be read. <paramref name="slot"/> is the reader's slot number.
    /// </summary>
    public static int? Read(Game game, string savePath, int slot)
    {
        switch (game)
        {
            case Game.Dsr:
            {
                var file = DsrSaveFile.Open(savePath);
                if (!DsrSaveReader.IsSlotOccupied(file, slot) || file.Character(slot) is not { } entry) return null;
                return Dsr(entry, (DsrSaveReader.FindAnchor(entry) ?? DsrSaveLayout.Anchor) - DsrSaveLayout.Anchor);
            }
            case Game.Ds2:
                return Ds2SaveFile.Open(savePath).Character(slot) is { } ds2 ? Ds2(ds2) : null;
            default:
                return Ds3SaveFile.Open(savePath).Slot(slot) is { } data ? Ds3(data) : null;
        }
    }
}

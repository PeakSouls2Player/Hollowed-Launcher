using DSCollection.Core.Games.Ds2;
using DSCollection.Core.Games.Ds3;
using DSCollection.Core.Games.Dsr;
using DSCollection.Core.Model;

namespace DSCollection.Core.Saves;

/// <summary>
/// Whether a character is in living form, and how far hollowed, in its own game's terms (docs/hollowing.md).
/// <see cref="IsHuman"/>: DS1 Human, DS2 hollowing 0, DS3 Embered. <see cref="HollowLevel"/>: DS1 0 (human) or 1
/// (hollow), DS2 the hollowing counter, DS3 the Dark Sigil's hollow level, null when the save holds a level that is not
/// located (DS3 with the Dark Sigil). <see cref="Humanity"/>: DS1's humanity count, null in the other games.
/// </summary>
public sealed record HumanityState(Game Game, bool IsHuman, int? HollowLevel, int? Humanity, IReadOnlyList<string> Notes)
{
    /// <summary>DS2 hollowing level at which the face stops changing (approximate; docs/hollowing.md).</summary>
    public const int Ds2FullHollowing = 10;
    /// <summary>DS3 hollow level of a full Hollow (15 = the Hollow infusion's threshold; the face is fully hollow there).</summary>
    public const int Ds3FullHollowing = 15;

    /// <summary>The level at which this game's look is fully hollow.</summary>
    public static int FullHollowing(Game game) => game switch { Game.Dsr => 1, Game.Ds2 => Ds2FullHollowing, _ => Ds3FullHollowing };

    /// <summary>
    /// How hollow the character looks, 0 (living) .. 1 (fully hollow). DS3: an Embered character shows its living face
    /// whatever its hollow level; an unknown level (Dark Sigil held, level not read) counts as half.
    /// </summary>
    public double Hollowing => Game switch
    {
        Game.Dsr => IsHuman ? 0 : 1,
        Game.Ds2 => Math.Clamp((HollowLevel ?? 0) / (double)Ds2FullHollowing, 0, 1),
        _ => IsHuman ? 0 : HollowLevel is int l ? Math.Clamp(l / (double)Ds3FullHollowing, 0, 1) : 0.5,
    };

    /// <summary>
    /// What the launcher shows, in each game's own terms: DS1 "Human · Humanity 5" / "Hollow · Humanity 0"; DS2 "Human" /
    /// "Hollow · Hollowing 3"; DS3 "Embered" / "Unembered", with "· Hollowing 7" only when the Dark Sigil's level is not 0.
    /// </summary>
    public string Label => Game switch
    {
        Game.Dsr => (IsHuman ? "Human" : "Hollow") + (Humanity is int h ? $" · Humanity {h}" : ""),
        Game.Ds2 => IsHuman ? "Human" : $"Hollow · Hollowing {HollowLevel}",
        _ => (IsHuman ? "Embered" : "Unembered") + HollowLevel switch { 0 => "", int l => $" · Hollowing {l}", null => " · Hollowing ?" },
    };
}

/// <summary>
/// Reads <see cref="HumanityState"/> from a save. Read-only. Offsets, sources and what they were checked on:
/// docs/hollowing.md. Each one is single-source or inferred, so every state carries a note saying how far to trust it.
/// </summary>
public static class HumanityReader
{
    // ---- DSR (character entry, length prefix included, relative to the anchor-located block) ----
    /// <summary>u8, 1 = human form. Inferred: 1 only on the one character of five that is not at a hollow start, and the
    /// exact inverse of the load-menu byte below on all five of Michael's characters. No toggle observed.</summary>
    public const int DsrHumanFlag = 0x128;
    /// <summary>Load-menu record (USER_DATA010, record of the slot) u8, 1 = hollow. Cross-check for <see cref="DsrHumanFlag"/>.</summary>
    public const int DsrMenuHollowFlag = 0x32;
    /// <summary>Whether the DSR human flag may be written. False until <see cref="DsrHumanFlag"/> is seen to change in game
    /// (docs/hollowing.md): the DSR writer refuses a plan with Humanity, and the Travel sync leaves DSR's state alone.</summary>
    public const bool DsrHumanityWriteConfirmed = false;

    // ---- DS2 (character entry) ----
    /// <summary>u8 hollowing counter: DS2S-META's PlayerParam HollowLevel (0x1AC) sits right before CurrentCovenant (0x1AD),
    /// and the covenant is +0xC1 in the save (sl2-analyzer). Observed rising one per death on the MP test character over
    /// 15 backups (deaths 1/3/5 = 1/3/5) and 0 on the characters that used an effigy or never died. sl2-analyzer's
    /// "hollowing" at +0x17F does not follow the deaths (it reads 1 at 1, 3 and 5 deaths), so it is not used.</summary>
    public const int Ds2HollowLevel = 0xC0;

    // ---- DS3 (player block, relative to the gaitem end) ----
    /// <summary>u8 Embered: TGA DS3 CT "Ember" = PlayerGameData +0x100, minus the save's 0x10 shift (SL 0x70 -> 0x60).
    /// Michael's saves: 1 on DS30000 slots 0 and 2, 0 on the BonfireCollection copies.</summary>
    public const int Ds3EmberedRel = 0xF0;
    /// <summary>EquipParamGoods row of the Dark Sigil. Without it the hollow level is 0 (the game only hollows a holder).</summary>
    public const int Ds3DarkSigil = 490;

    /// <summary>The state of one slot of <paramref name="save"/>, or null when the slot is empty or unreadable.
    /// <paramref name="character"/> is the slot as SaveReaders read it (DS3 looks for the Dark Sigil in it).</summary>
    public static HumanityState? Read(OpenedSave save, GameCharacter character)
    {
        try
        {
            return save.Game switch
            {
                Game.Dsr => ReadDsr(save.Dsr!, character.Slot),
                Game.Ds2 => ReadDs2(save.Ds2!, character.Slot),
                _ => ReadDs3(save.Ds3!, character),
            };
        }
        catch (Exception ex) when (SaveReaders.IsSlotFailure(ex))
        {
            return null;
        }
    }

    public static HumanityState? ReadDsr(DsrSaveFile file, int slot)
    {
        if (!DsrSaveReader.IsSlotOccupied(file, slot)) return null;
        var c = file.Character(slot)!;
        int shift = (DsrSaveReader.FindAnchor(c) ?? DsrSaveLayout.Anchor) - DsrSaveLayout.Anchor;
        int at = DsrHumanFlag + shift;
        if (at < 0 || at >= c.Length) return null;
        bool human = c[at] == 1;
        int humanity = (int)DsrSaveFile.U32(c, DsrSaveLayout.Humanity + shift);
        var notes = new List<string> { $"human flag +0x{DsrHumanFlag:X} is inferred from Michael's saves (docs/hollowing.md); never seen change" };
        if (c[at] > 1) notes.Add($"human flag reads {c[at]} (expected 0 or 1)");
        int rec = DsrSaveLayout.MenuRecordBase + DsrSaveLayout.MenuRecordStride * (slot - 1) + DsrMenuHollowFlag;
        if (file.Menu is { } m && rec < m.Length && (m[rec] == 1) == human)
            notes.Add($"load-menu record says {(m[rec] == 1 ? "hollow" : "human")}, the character block says {(human ? "human" : "hollow")}");
        return new HumanityState(Game.Dsr, human, human ? 0 : 1, humanity, notes);
    }

    public static HumanityState? ReadDs2(Ds2SaveFile file, int slot)
    {
        var c = file.Character(slot);
        if (c == null || c.Length <= Ds2HollowLevel) return null;
        int level = c[Ds2HollowLevel];
        return new HumanityState(Game.Ds2, level == 0, level, null,
            [$"hollowing +0x{Ds2HollowLevel:X}: DS2S-META's field order plus Michael's backups (docs/hollowing.md); an effigy's reset to 0 is inferred"]);
    }

    public static HumanityState? ReadDs3(Ds3SaveFile file, GameCharacter character)
    {
        var data = file.Slot(character.Slot);
        if (data == null || Ds3SlotLayout.IsEmptySlot(data)) return null;
        var layout = Ds3SlotLayout.Parse(data);
        int at = layout.GaitemEnd + Ds3EmberedRel;
        if (at >= data.Length) return null;
        bool embered = data[at] == 1;
        bool sigil = character.Inventory.Any(i => i.Category == ItemCategory.Goods && i.Id == Ds3DarkSigil && !i.InStorage);
        var notes = new List<string> { "Embered byte: The Grand Archives' DS3 table (single source) (docs/hollowing.md)" };
        if (data[at] > 1) notes.Add($"Embered byte reads {data[at]} (expected 0 or 1)");
        if (sigil) notes.Add("holds the Dark Sigil: the hollow level is kept by the game (GameMan) but its place in the save is not located");
        return new HumanityState(Game.Ds3, embered, sigil ? null : 0, null, notes);
    }
}

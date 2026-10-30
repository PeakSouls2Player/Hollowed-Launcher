using DSCollection.Core.Games.Ds2;
using DSCollection.Core.Games.Ds3;
using DSCollection.Core.Games.Dsr;
using DSCollection.Core.Model;

namespace DSCollection.Launcher.Model.Saves;

/// <summary>A character read from a save, with what the launcher needs beyond GameCharacter.</summary>
public sealed record LoadedCharacter(GameCharacter Character, string SavePath, string? StartingClass)
{
    public Game Game => Character.Game;
    /// <summary>Slot as the game's menu shows it (DS3 numbers slots from 0 internally).</summary>
    public int MenuPosition => Character.Game == Game.Ds3 ? Character.Slot + 1 : Character.Slot;
    public string Label => $"{Character.Name} (SL {Character.SoulLevel}, slot {MenuPosition})";
}

public sealed record LoadResult(IReadOnlyList<LoadedCharacter> Characters, IReadOnlyList<string> Errors);

/// <summary>
/// Reads every character of one save through the Core readers. Read-only, like the readers.
/// Slot enumeration and the starting-class lookup follow dsc's ShowReport.
/// </summary>
public sealed class CharacterLoader
{
    readonly Lazy<DsrItemNames> _dsrNames = new(() => new DsrItemNames());
    readonly Lazy<Ds2ItemNames> _ds2Names = new(() => new Ds2ItemNames());
    readonly Lazy<Ds3ItemNames> _ds3Names = new(() => new Ds3ItemNames());

    /// <summary>DS2 starting-class byte values (see dsc ShowReport and docs/research/save-ds2.md).</summary>
    static readonly Dictionary<int, string> Ds2ClassIds = new()
    {
        [1] = "Warrior", [2] = "Knight", [4] = "Bandit", [6] = "Cleric", [7] = "Sorcerer", [8] = "Explorer", [9] = "Swordsman", [10] = "Deprived",
    };

    public LoadResult Load(Game game, string path)
    {
        var characters = new List<LoadedCharacter>();
        var errors = new List<string>();
        void Try(int slot, Func<LoadedCharacter?> read)
        {
            try
            {
                if (read() is { } c) characters.Add(c);
            }
            catch (Exception ex) when (ex is InvalidDataException or ArgumentException or IndexOutOfRangeException or NotSupportedException or EndOfStreamException)
            {
                errors.Add($"slot {slot}: {ex.Message}");
            }
        }

        try
        {
            switch (game)
            {
                case Game.Dsr:
                {
                    var file = DsrSaveFile.Open(path);
                    var reader = new DsrSaveReader(_dsrNames.Value);
                    for (int s = 1; s <= DsrSaveLayout.SlotCount; s++)
                    {
                        int slot = s;
                        Try(slot, () => reader.ReadSlot(file, slot) is { } c ? new LoadedCharacter(c, path, reader.ReadDetails(file, slot)?.ClassName) : null);
                    }
                    break;
                }
                case Game.Ds2:
                {
                    var file = Ds2SaveFile.Open(path);
                    var reader = new Ds2SaveReader(_ds2Names.Value);
                    for (int s = 1; s <= Ds2SaveLayout.SlotCount; s++)
                    {
                        int slot = s;
                        Try(slot, () => reader.ReadSlot(file, slot) is { } c ? new LoadedCharacter(c, path, Ds2Class(file, slot)) : null);
                    }
                    break;
                }
                default:
                {
                    var file = Ds3SaveFile.Open(path);
                    var reader = new Ds3SaveReader(_ds3Names.Value);
                    for (int s = 0; s < Ds3SaveFile.SlotCount; s++)
                    {
                        int slot = s;
                        Try(slot, () =>
                        {
                            if (reader.ReadSlot(file, slot) is not { } c) return null;
                            if (file.Slot(slot) is { } data) Models.Appearance.Remember(c, Models.Appearance.ReadDs3(data));
                            return new LoadedCharacter(c, path, Ds3Class(file, slot));
                        });
                    }
                    break;
                }
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException or ArgumentException)
        {
            errors.Add($"{Path.GetFileName(path)}: {ex.Message}");
        }
        return new LoadResult(characters, errors);
    }

    static string? Ds2Class(Ds2SaveFile file, int slot)
    {
        var ch = file.Character(slot);
        if (ch == null || ch.Length <= Ds2SaveLayout.StartingClass) return null;
        return Ds2ClassIds.GetValueOrDefault(ch[Ds2SaveLayout.StartingClass]);
    }

    static string? Ds3Class(Ds3SaveFile file, int slot)
    {
        var sd = file.SummaryData;
        if (sd == null || sd.Length < Ds3Summary.EntryBase + Ds3Summary.EntryStride * Ds3SaveFile.SlotCount) return null;
        int id = new Ds3Summary(sd).StartingClass(slot);
        return id < Ds3Summary.ClassNames.Count ? Ds3Summary.ClassNames[id] : null;
    }
}

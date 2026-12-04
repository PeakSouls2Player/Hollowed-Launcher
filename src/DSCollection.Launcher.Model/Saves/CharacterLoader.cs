using DSCollection.Core.Model;
using DSCollection.Core.Saves;

namespace DSCollection.Launcher.Model.Saves;

/// <summary>A character read from a save, with what the launcher needs beyond GameCharacter.</summary>
public sealed record LoadedCharacter(GameCharacter Character, string SavePath, string? StartingClass)
{
    public Game Game => Character.Game;
    /// <summary>Slot as the game's menu shows it (DS3 numbers slots from 0 internally).</summary>
    public int MenuPosition => SaveSlots.MenuPosition(Character.Game, Character.Slot);
    public string Label => $"{Character.Name} (SL {Character.SoulLevel}, slot {MenuPosition})";
    /// <summary>Human/Hollow (DS3: Embered/Unembered) as read from the save; null when it could not be read.</summary>
    public HumanityState? Humanity => HumanityCarry.Of(Character);
}

public sealed record LoadResult(IReadOnlyList<LoadedCharacter> Characters, IReadOnlyList<string> Errors);

/// <summary>
/// Reads every character of one save through Core's <see cref="SaveReaders"/>. Read-only, like the readers. The file's
/// game is detected from its key; a save of another game than the one asked for is reported, not read as noise.
/// </summary>
public sealed class CharacterLoader
{
    readonly SaveReaders _readers = new();

    public LoadResult Load(Game game, string path)
    {
        if (!SaveFiles.TryDetect(path, out var save, out var error, game))
            return new LoadResult([], [$"{Path.GetFileName(path)}: {error}"]);
        var read = _readers.ReadEach(save!);
        var errors = read.Errors.Select(e => e.ToString()).ToList();
        if (save!.Game != game) errors.Insert(0, $"{Path.GetFileName(path)} is a {GameNames.Label(save.Game)} save");
        var characters = new List<LoadedCharacter>();
        foreach (var c in read.Characters)
        {
            // DS3 keeps the face (parts and colours) in the slot; the 3D view draws it.
            if (save.Ds3?.Slot(c.Slot) is { } data) Models.Appearance.Remember(c, Models.Appearance.ReadDs3(data));
            // DSR keeps its look (sex, hairstyle, colours, FaceGen face and skin) in the character entry: the 3D view draws it.
            if (save.Dsr is { } dsr)
                try { Models.Appearance.RememberDsr(c, DSCollection.Core.Games.Looks.LookWriter.ReadDsr(dsr, c.Slot)); }
                catch (Exception ex) when (ex is InvalidDataException or ArgumentException or IndexOutOfRangeException) { }
            // DS2 keeps its look (FaceGen face and skin, hair, brows, beard, colours) in the slot: the 3D view draws it on DS2's head.
            if (save.Game == DSCollection.Core.Model.Game.Ds2)
                try { Models.Appearance.RememberDs2(c, DSCollection.Core.Games.Looks.LookWriter.ReadDs2(path, c.Slot)); }
                catch (Exception ex) when (ex is InvalidDataException or ArgumentException or IndexOutOfRangeException or IOException) { }
            HumanityCarry.Remember(c, HumanityReader.Read(save, c));
            characters.Add(new LoadedCharacter(c, path, StartingClasses.Of(save, c.Slot).Name));
        }
        return new LoadResult(characters, errors);
    }
}

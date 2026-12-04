using DSCollection.Core.Model;

namespace DSCollection.Launcher.Model;

/// <summary>Fixed facts about each game: names, Steam app id, executable inside the Steam folder.</summary>
public sealed record GameInfo(Game Game, string Short, string Name, string SteamAppId, string SteamFolder, string ExeRelative)
{
    /// <summary>The name a player reads on the launcher's pages: DS1, DS2 or DS3 (<see cref="Short"/> names folders and files).</summary>
    public string Label => DSCollection.Core.Saves.GameNames.Label(Game);

    public static GameInfo Dsr { get; } = new(Game.Dsr, "DSR", "Dark Souls Remastered", "570940", "DARK SOULS REMASTERED", "DarkSoulsRemastered.exe");
    public static GameInfo Ds2 { get; } = new(Game.Ds2, "DS2", "Dark Souls II: Scholar of the First Sin", "335300", "Dark Souls II Scholar of the First Sin", @"Game\DarkSoulsII.exe");
    public static GameInfo Ds3 { get; } = new(Game.Ds3, "DS3", "Dark Souls III", "374320", "DARK SOULS III", @"Game\DarkSoulsIII.exe");

    /// <summary>In launcher order. DS3 is the home game, so it comes first.</summary>
    public static IReadOnlyList<GameInfo> All { get; } = [Ds3, Ds2, Dsr];

    public static GameInfo Of(Game game) => game switch
    {
        Game.Dsr => Dsr,
        Game.Ds2 => Ds2,
        _ => Ds3,
    };
}

/// <summary>Finds repo-relative data (data/ref, data/bosses) next to the launcher or above the working directory.</summary>
public static class DataFiles
{
    public static string? FindUp(string relative)
    {
        foreach (var start in new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory() })
            for (var dir = new DirectoryInfo(start); dir != null; dir = dir.Parent)
            {
                string candidate = Path.Combine(dir.FullName, relative);
                if (File.Exists(candidate) || Directory.Exists(candidate)) return candidate;
            }
        return null;
    }
}

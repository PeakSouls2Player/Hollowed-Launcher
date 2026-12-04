using DSCollection.Core.Model;

namespace DSCollection.Core.Saves;

/// <summary>The short and long names of each game, as dsc prints them, and the command-line spellings of a game.</summary>
public static class GameNames
{
    /// <summary>dsr, ds2 or ds3 (the value <c>--game</c> takes; also the file name of data/bosses/&lt;arg&gt;.tsv).</summary>
    public static string Arg(Game g) => g switch { Game.Dsr => "dsr", Game.Ds2 => "ds2", _ => "ds3" };

    /// <summary>DSR, DS2 or DS3.</summary>
    public static string Short(Game g) => g switch { Game.Dsr => "DSR", Game.Ds2 => "DS2", _ => "DS3" };

    /// <summary>DS1, DS2 or DS3: the name the launcher's pages and the item info screens show a player (<see cref="Short"/> stays the name in files, keys, logs and dsc).</summary>
    public static string Label(Game g) => g switch { Game.Dsr => "DS1", Game.Ds2 => "DS2", _ => "DS3" };

    /// <summary>The full title.</summary>
    public static string Full(Game g) => g switch
    {
        Game.Dsr => "Dark Souls Remastered",
        Game.Ds2 => "Dark Souls II: Scholar of the First Sin",
        _ => "Dark Souls III",
    };

    /// <summary>
    /// A game from its command-line spelling, ignoring case: dsr / ds1 / ds1r, ds2 / ds2s / sotfs, ds3. Null for anything
    /// else (the caller words the error).
    /// </summary>
    public static Game? Parse(string? value) => value?.ToLowerInvariant() switch
    {
        "dsr" or "ds1" or "ds1r" => Game.Dsr,
        "ds2" or "ds2s" or "sotfs" => Game.Ds2,
        "ds3" => Game.Ds3,
        _ => null,
    };
}

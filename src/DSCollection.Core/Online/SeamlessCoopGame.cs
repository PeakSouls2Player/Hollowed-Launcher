using DSCollection.Core.Model;

namespace DSCollection.Core.Online;

/// <summary>
/// Fixed facts about Yui's Seamless Co-op for one game. The mod is installed by the
/// player next to the game executable; we never ship or modify its files.
/// </summary>
public sealed record SeamlessCoopGame(
    Game Game,
    string LauncherExe,
    string ModFolder,
    string DllName,
    string SettingsIni,
    string RetailSaveExtension)
{
    public static readonly SeamlessCoopGame Dsr = new(
        Game.Dsr, "ds1sc_launcher.exe", "SeamlessCoop", "ds1sc.dll", "ds1sc_settings.ini", ".sl2");

    public static readonly SeamlessCoopGame Ds2 = new(
        Game.Ds2, "ds2sc_launcher.exe", "SeamlessCoop", "ds2sc.dll", "ds2sc_settings.ini", ".sl2");

    public static readonly SeamlessCoopGame Ds3 = new(
        Game.Ds3, "ds3sc_launcher.exe", "SeamlessCoop", "ds3sc.dll", "ds3sc_settings.ini", ".sl2");

    public static SeamlessCoopGame For(Game game) => game switch
    {
        Game.Dsr => Dsr,
        Game.Ds2 => Ds2,
        Game.Ds3 => Ds3,
        _ => throw new ArgumentOutOfRangeException(nameof(game), game, null),
    };
}

/// <summary>A Seamless Co-op install found in a game's executable folder.</summary>
public sealed record SeamlessCoopInstall(SeamlessCoopGame Mod, string GameDirectory)
{
    public string LauncherPath => Path.Combine(GameDirectory, Mod.LauncherExe);
    public string DllPath => Path.Combine(GameDirectory, Mod.ModFolder, Mod.DllName);
    public string SettingsPath => Path.Combine(GameDirectory, Mod.ModFolder, Mod.SettingsIni);

    /// <summary>
    /// Looks for the mod in <paramref name="gameDirectory"/> (the folder holding the game exe,
    /// e.g. "DARK SOULS III\Game"). Returns null when any required file is missing.
    /// </summary>
    public static SeamlessCoopInstall? Detect(Game game, string gameDirectory)
    {
        var install = new SeamlessCoopInstall(SeamlessCoopGame.For(game), gameDirectory);
        return File.Exists(install.LauncherPath) && File.Exists(install.DllPath) && File.Exists(install.SettingsPath)
            ? install
            : null;
    }
}

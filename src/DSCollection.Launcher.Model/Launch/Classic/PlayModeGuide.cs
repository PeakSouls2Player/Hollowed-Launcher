using DSCollection.Core.Model;
using DSCollection.Core.Saves;

namespace DSCollection.Launcher.Model.Launch.Classic;

/// <summary>
/// What Home's play-mode guide says: how Cross (the Collection's one character) and Classic differ, and for one game
/// what a Classic launch moves on this PC, read from the same <see cref="ClassicFiles"/> entries the launch uses.
/// </summary>
public static class PlayModeGuide
{
    /// <summary>One line of the side-by-side comparison.</summary>
    public sealed record Row(string Topic, string Cross, string Classic);

    /// <summary>One file a Classic launch of the game touches: what it is, how it is now and what Classic does with it.</summary>
    public sealed record FileLine(string Name, string Path, string Now, string InClassic, bool Blocks = false);

    /// <summary>The guide for one game. <see cref="Blocked"/>: Classic would refuse to start (a line says why).</summary>
    public sealed record GameGuide(Game Game, PlayMode InPlace, string Status, IReadOnlyList<FileLine> Files)
    {
        public bool Blocked => Files.Any(f => f.Blocks);
    }

    public static readonly IReadOnlyList<Row> Compare =
    [
        new("Character", "One character for all three worlds. Its level, stats and gear go with it.", "Each game's own characters, picked at its title screen."),
        new("Save", "The character is written into the game's save before it starts and read back after you quit.", "The game's own save, a copy kept apart. Cross never writes to it."),
        new("Game files", "The Collection's mods and patches in place.", "The game as it ships: the Collection's mods are only loaded for Cross Mode sessions."),
        new("Start", "Through the launcher, straight to your last bonfire when Skip logos is on.", "Through Steam, at the game's own title screen."),
        new("Online", "The Online tab's modes.", "The game's own online play."),
        new("Journey", "Lords, deaths and play time are recorded.", "Not recorded."),
    ];

    /// <summary>The short line under the switch.</summary>
    public static string Summary(PlayMode mode) => mode == PlayMode.Classic
        ? "Classic: each game as it ships, with its own characters. Your Cross character waits untouched."
        : "Cross: your one character travels between the three worlds.";

    /// <summary>
    /// The guide for <paramref name="game"/>: <paramref name="entries"/> are <see cref="ClassicFiles.For"/>'s and
    /// <paramref name="collectionSave"/> is <see cref="ClassicFiles.CollectionSaveOf"/>'s.
    /// </summary>
    public static GameGuide For(Game game, IReadOnlyList<ClassicEntry> entries, string? collectionSave, ProfileSwitch profiles, string? exeDir = null)
    {
        PlayMode inPlace;
        try { inPlace = profiles.Active(game); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or System.Text.Json.JsonException) { inPlace = PlayMode.Collection; }
        bool classicNow = inPlace == PlayMode.Classic;
        string shortName = GameInfo.Of(game).Short;

        var files = new List<FileLine>();
        foreach (var e in entries)
        {
            string name = System.IO.Path.GetFileName(e.LivePath);
            bool present = File.Exists(e.LivePath);
            string? classicCopy = Safe(() => profiles.ClassicPath(game, e.Id));
            switch (e.Id == ClassicFiles.SaveId(game) ? ClassicSeed.CopyOfLive : e.Seed)
            {
                case ClassicSeed.Absent:
                    files.Add(new FileLine(name + (ClassicFiles.LoaderFiles.Contains(name, StringComparer.OrdinalIgnoreCase) ? " (mod loader)" : ""), e.LivePath,
                        classicNow ? "Set aside while Classic is in place" : present ? "In the game folder" : "Not in the game folder",
                        present || classicNow ? "Set aside for Classic, back when the game closes" : "Nothing to set aside"));
                    break;
                case ClassicSeed.FromFile:
                    string? stock = e.SeedFrom?.FirstOrDefault(File.Exists);
                    if (classicNow)
                        files.Add(new FileLine(name, e.LivePath, "The stock file is in place for Classic", "The Collection's patched file comes back when the game closes"));
                    else if (stock != null)
                        files.Add(new FileLine(name, e.LivePath, "Patched by the Collection",
                            $"The stock file goes in from {System.IO.Path.GetFileName(stock)}, the patched one comes back after"));
                    else if (classicCopy != null)
                        files.Add(new FileLine(name, e.LivePath, present ? "In the game folder" : "Not in the game folder", "Classic's own stock copy goes in"));
                    else if (present)
                        files.Add(new FileLine(name, e.LivePath, "No stock backup found",
                            $"Classic can't start yet: it needs the unmodded file as {string.Join(" or ", (e.SeedFrom ?? []).Select(System.IO.Path.GetFileName))}. " +
                            "Verify the game's files in Steam, copy the file to that name, then re-apply the Collection's patch.", Blocks: true));
                    break;
                case ClassicSeed.CopyOfLive:
                    string now = classicNow ? "Classic's save is in place" : present ? "Holds your Cross character" : "No save yet";
                    string classic = classicCopy != null
                        ? $"Classic's own save goes in (last played {File.GetLastWriteTime(classicCopy):d MMM yyyy}); yours comes back when the game closes"
                        : e.Seed == ClassicSeed.FromFile && e.SeedFrom?.FirstOrDefault(File.Exists) is { } before
                            ? $"First Classic launch: Classic starts from your save as it was before the launcher first wrote it ({File.GetLastWriteTime(before):d MMM yyyy}), so it holds your own characters and not the Cross one."
                            : "First Classic launch: Classic starts as a copy of this save, so the characters already in it are on both sides. A dated copy is kept too.";
                    files.Add(new FileLine("Your save, " + name, e.LivePath, now, classic));
                    break;
            }
        }
        if (!entries.Any(e => e.Id == ClassicFiles.SaveId(game)))
        {
            string own = SaveLocations.GameFileName(game);
            files.Add(collectionSave is { Length: > 0 }
                ? new FileLine("Your save, " + own, "", $"Cross plays {System.IO.Path.GetFileName(collectionSave)} instead",
                    $"{own} is already Classic's alone and is left where it is")
                : new FileLine("Your save, " + own, "", "No save found yet", "Classic plays whatever save the game makes"));
        }

        if (exeDir != null && ClassicFiles.ManualInstallProblem(game, exeDir) is { } manual)
            files.Insert(0, new FileLine("Echoes of Lordran (installed by hand)", exeDir, "In the game folder", manual, Blocks: true));

        string status = classicNow
            ? $"{shortName} is set up for Classic right now. The Cross files go back as soon as the game closes."
            : inPlace == PlayMode.Collection && files.Any(f => f.Blocks)
                ? $"{shortName} can't start in Classic yet. See the line marked below."
                : $"{shortName} is set up for Cross. A Classic launch swaps the files below and swaps them back when the game closes.";
        return new GameGuide(game, inPlace, status, files);
    }

    static T? Safe<T>(Func<T?> f) where T : class
    {
        try { return f(); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or System.Text.Json.JsonException) { return null; }
    }
}

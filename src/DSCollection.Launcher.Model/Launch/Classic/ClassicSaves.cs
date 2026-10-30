using DSCollection.Core.Model;
using DSCollection.Core.Saves;
using DSCollection.Launcher.Model.Saves;

namespace DSCollection.Launcher.Model.Launch.Classic;

/// <summary>
/// Which file holds a game's Classic characters, for showing them (never for writing):
/// <list type="bullet">
/// <item>DS3: DS30000.sl2, which is Classic's on both sides (Cross Mode plays BonfireCollection.sl2).</item>
/// <item>DSR / DS2 played Classic before: the Classic side's copy (<see cref="ProfileSwitch.ClassicPath"/>), live while
/// Classic is in place.</item>
/// <item>Never played Classic: the file its first Classic launch would start from (<see cref="ClassicFiles.For"/>'s seed),
/// or the game's own save when the Collection plays another file and that one is Classic's alone.</item>
/// </list>
/// </summary>
public static class ClassicSaves
{
    public static string? PathOf(Game game, LauncherSettings settings, ProfileSwitch profiles)
    {
        string own = SaveLocations.GameFileName(game);
        string? live = SaveLocator.Find(game).FirstOrDefault(f => string.Equals(f.FileName, own, StringComparison.OrdinalIgnoreCase))?.Path;
        if (game == Game.Ds3) return live;

        if (profiles.ClassicPath(game, ClassicFiles.SaveId(game)) is { } stored) return stored;
        var entry = ClassicFiles.For(game, settings, ClassicFiles.CollectionSaveOf(game, settings)).FirstOrDefault(e => e.Id == ClassicFiles.SaveId(game));
        if (entry == null) return live;
        if (entry.Seed == ClassicSeed.FromFile && entry.SeedFrom?.FirstOrDefault(File.Exists) is { } seed) return seed;
        return File.Exists(entry.LivePath) ? entry.LivePath : live;
    }
}

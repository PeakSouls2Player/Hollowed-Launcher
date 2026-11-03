using System.Diagnostics;
using DSCollection.Core.Launch;
using DSCollection.Core.Model;

namespace DSCollection.Core.Update;

/// <summary>Updates never run while a game (or me3, which runs DS3) is up, or while a game folder still has the mods mounted.</summary>
public static class UpdateGuard
{
    /// <summary>Why an update must wait, or null when it may run now.</summary>
    public static string? Blocker(string? dataDirectory = null)
    {
        foreach (var g in new[] { Game.Dsr, Game.Ds2, Game.Ds3 })
            if (Running(GameProcesses.ProcessName(g))) return $"{Name(g)} is running. Updates wait until it is closed.";
        if (Running("me3") || Running("me3-launcher")) return "Mod Engine 3 is running. Updates wait until the game is closed.";
        try
        {
            string mount = Path.Combine(dataDirectory ?? ModMount.DefaultDataDirectory, "mount");
            if (Directory.Exists(mount) && Directory.EnumerateFiles(mount, "*.json").Any(p => !p.EndsWith(".leftovers.json", StringComparison.OrdinalIgnoreCase)))
                return "A game folder still has the Collection mods mounted. Start and close a game once (or restart the launcher) first.";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException) { }
        return null;
    }

    static bool Running(string name)
    {
        var ps = Process.GetProcessesByName(name);
        foreach (var p in ps) p.Dispose();
        return ps.Length > 0;
    }

    static string Name(Game g) => g switch { Game.Dsr => "Dark Souls Remastered", Game.Ds2 => "Dark Souls II", _ => "Dark Souls III" };
}

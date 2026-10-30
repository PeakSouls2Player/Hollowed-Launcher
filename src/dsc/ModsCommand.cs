using DSCollection.Core.Launch;
using DSCollection.Core.Model;
using DSCollection.Core.Saves;
using DSCollection.Launcher.Model;
using DSCollection.Launcher.Model.Launch;

namespace DSCollection.Cli;

/// <summary>
/// <c>dsc mods</c>: the Collection's "mount for the session" from the command line, through the launcher's own code
/// (<see cref="ModMountWiring"/>, Core's <see cref="ModMount"/>; docs/research/mod-mount.md). The game folders' resting
/// state is vanilla: a Collection launch mounts the mod right before the game starts and unmounts it after it exits.
/// </summary>
public static class ModsCommand
{
    public const string Usage = """
          dsc mods status  [dsr|ds2|ds3|all] [--install DIR] [--data DIR] [--settings FILE]
          dsc mods mount   <dsr|ds2|ds3>     [--install DIR] [--data DIR] [--settings FILE]
          dsc mods unmount <dsr|ds2|ds3>     [--install DIR] [--data DIR] [--settings FILE]
          dsc mods recover [dsr|ds2|ds3|all] [--install DIR] [--data DIR] [--settings FILE]

          The Collection's mods are mounted into a game folder only for a Collection session (dsc boot and the launcher
          do it themselves) and unmounted after the game exits: the folder stays vanilla for Classic and online play.
          status          what is mounted, anything of a mod found outside a mount, and whether the sources are ready
                          (DS3: me3, its packages and the Collection save; nothing goes in the DS3 folder)
          mount           mounts now, without starting the game (DSR: hard links over the stock files, which are parked;
                          DS2: Echoes of Lordran's dinput8.dll and the lordran\ junction). Unmount when done
          unmount         puts the folder back: removes only what the mount placed and is unchanged, puts parked files back
          recover         undoes leftover mounts (a crash, a game that exited unseen); the launcher does this at start-up
          --install DIR   the game's install folder instead of the configured one (e.g. a copy under C:\Modding\scratch)
          --data DIR      the launcher data folder holding the mount journals (default %LocalAppData%\DSCollection,
                          or DSC_DATA_DIR when it is set)
          --settings FILE launcher.json to read the mod sources from (default <data>\launcher.json)
          Exit codes: 0 ok, 1 usage, 5 refused or not at rest (status: a folder mounted, not clean, or not found).
        """;

    public static int Run(string[] args, TextWriter o, TextWriter e)
    {
        if (args.Length < 2 || args.Skip(1).Any(x => x is "-h" or "--help")) { o.WriteLine("Usage:\n" + Usage); return args.Length < 2 ? ExitCodes.Usage : ExitCodes.Ok; }
        try
        {
            string sub = args[1];
            var a = CliArgs.Parse(args, 2, new HashSet<string> { "--install", "--data", "--settings" }, new HashSet<string>());
            if (a.Positional.Count > 1) throw new CliException(ExitCodes.Usage, $"one game at a time ('{string.Join(" ", a.Positional)}')");
            string? which = a.Positional.FirstOrDefault();
            var mods = Wiring(a, which is null or "all" ? null : ParseGame(which));
            return sub switch
            {
                "status" => Status(mods, Games(which), o),
                "mount" => Mount(mods, OneGame(which, sub), o, e),
                "unmount" => Unmount(mods, OneGame(which, sub), o, e),
                "recover" => Recover(mods, Games(which), o),
                _ => throw new CliException(ExitCodes.Usage, $"unknown subcommand '{sub}' (status, mount, unmount, recover)"),
            };
        }
        catch (CliException ex)
        {
            e.WriteLine($"dsc mods: {ex.Message}");
            return ex.ExitCode;
        }
    }

    /// <summary>The launcher's mount wiring for dsc: its settings, data folder and, with --install, another install folder.</summary>
    public static ModMountWiring Wiring(CliArgs a, Game? game)
    {
        string data = a.Value("--data") is { } d ? Path.GetFullPath(d) : LauncherSettings.DefaultDirectory;
        var settings = LauncherSettings.Load(a.Value("--settings") ?? Path.Combine(data, "launcher.json"));
        if (a.Value("--install") is { } install)
        {
            if (game is not { } g) throw new CliException(ExitCodes.Usage, "--install needs one game");
            settings.For(g).InstallDir = Path.GetFullPath(install);
        }
        return new ModMountWiring(settings, data);
    }

    static Game ParseGame(string s) =>
        GameNames.Parse(s) ?? throw new CliException(ExitCodes.Usage, $"unknown game '{s}' (dsr, ds2, ds3 or all)");

    static IReadOnlyList<Game> Games(string? which) =>
        which is null or "all" ? [Game.Ds3, Game.Ds2, Game.Dsr] : [ParseGame(which)];

    static Game OneGame(string? which, string sub) =>
        which is null or "all" ? throw new CliException(ExitCodes.Usage, $"dsc mods {sub} needs a game (dsr, ds2 or ds3)") : ParseGame(which);

    static int Status(ModMountWiring mods, IReadOnlyList<Game> games, TextWriter o)
    {
        bool allClean = true;
        foreach (var g in games)
        {
            string folder = mods.FolderOf(g);
            o.WriteLine($"{GameNames.Short(g)}: {folder}");
            if (!Directory.Exists(folder))
            {
                o.WriteLine("  folder not found");
                allClean = false;   // not known to be at rest
                continue;
            }
            MountStatus s;
            try { s = mods.Status(g); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { o.WriteLine($"  status failed: {ex.Message}"); allClean = false; continue; }
            o.WriteLine($"  {(s.Phase is { } p ? $"mount: {p}" : "no mount")}{(s.GameRunning ? ", game running" : "")}; {(s.Clean ? "clean (vanilla at rest)" : "NOT clean")}");
            foreach (var n in s.Notes) o.WriteLine($"  - {n}");
            if (!s.Clean) allClean = false;   // a mount is not at rest either (polish audit: it exited 0)
            var src = mods.Sources();
            o.WriteLine($"  sources: {src.Problem(g) ?? "ready"}");
            if (g == Game.Ds3)
            {
                var me3 = mods.Me3();
                o.WriteLine($"  me3: {me3.Options.Me3Exe}; profile {me3.ProfilePath}; save {me3.Options.Savefile}");
                o.WriteLine($"  me3 start: {me3.Problem() ?? "ready"}");
            }
            if (g == Game.Ds2) o.WriteLine($"  lordran\\ junction target: {src.Ds2LordranDir}; pack {src.Roots.Ds2Pack}");
        }
        return allClean ? ExitCodes.Ok : ExitCodes.Refused;
    }

    static int Mount(ModMountWiring mods, Game g, TextWriter o, TextWriter e)
    {
        // Only this game's leftovers: a mount of another game made on purpose (dsc mods mount) stays.
        var pre = mods.BeforePlayMode(g, Launcher.Model.Launch.Classic.PlayMode.Collection);
        if (!pre.Ok) { e.WriteLine($"{GameNames.Short(g)}: {pre.Message}"); return ExitCodes.Refused; }
        var r = mods.MountFor(g, checkMe3: g == Game.Ds3);
        (r.Ok ? o : e).WriteLine($"{GameNames.Short(g)}: {r.Message}");
        if (r.Ok && g != Game.Ds3) o.WriteLine($"Mounted until 'dsc mods unmount {GameNames.Arg(g)}' (or the next launcher start / dsc boot recovers it).");
        return r.Ok ? ExitCodes.Ok : ExitCodes.Refused;
    }

    static int Unmount(ModMountWiring mods, Game g, TextWriter o, TextWriter e)
    {
        var r = mods.UnmountFor(g);
        (r.Ok ? o : e).WriteLine($"{GameNames.Short(g)}: {r.Outcome}: {r.Message}");
        foreach (var k in r.Kept) o.WriteLine($"  kept (changed during the session): {k}");
        return r.Ok ? ExitCodes.Ok : ExitCodes.Refused;
    }

    static int Recover(ModMountWiring mods, IReadOnlyList<Game> games, TextWriter o)
    {
        bool ok = true;
        if (games.Count > 1)
        {
            var lines = mods.RecoverAll();
            foreach (var line in lines) o.WriteLine(line);
            if (lines.Count == 0) o.WriteLine("nothing to recover");
            ok = lines.All(l => l.Contains(": Unmounted:") || l.Contains(": NothingMounted:"));
            return ok ? ExitCodes.Ok : ExitCodes.Refused;
        }
        var results = mods.RecoverGame(games[0]);
        if (results.Count == 0) o.WriteLine($"{GameNames.Short(games[0])}: nothing to recover");
        foreach (var r in results)
        {
            o.WriteLine($"{GameNames.Short(games[0])}: {r.Outcome}: {r.Message}");
            ok &= r.Ok;
        }
        return ok ? ExitCodes.Ok : ExitCodes.Refused;
    }
}

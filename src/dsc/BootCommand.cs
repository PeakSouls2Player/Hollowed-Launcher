using System.Diagnostics;
using System.Runtime.Versioning;
using DSCollection.Core.Launch;
using DSCollection.Core.Model;

namespace DSCollection.Cli;

/// <summary>
/// dsc boot: starts a game and drives it into the world with dscboot.dll, the same path the
/// launcher uses. For testing auto boot and tuning dscboot.ini without the launcher UI.
/// </summary>
[SupportedOSPlatform("windows")]
public static class BootCommand
{
    public const string Usage = """
          dsc boot <dsr|ds2|ds3> [--start steam|<exe>] [--dll <dscboot.dll>] [--no-logos] [--no-autoload]
                   [--input auto|xinput|keyboard] [--buttons A,START] [--keys E] [--no-fallback] [--offline]

          --start         steam (default: steam://rungameid) or an exe that starts the game, such as
                          ds3sc_launcher.exe for Seamless Co-op or the game exe with a mod loader next to it
          --dll           the boot DLL (default: native\dscboot.dll next to dsc)
          --no-logos      leave the DS3 logos alone (no code patch; input only)
          --offline       you have made sure the game cannot reach FromSoftware's servers (Steam offline mode,
                          Seamless Co-op, private server). Only then is the DS3 logo patch applied
          --no-fallback   do not play the timed key script when the DLL cannot drive
          Progress: %LOCALAPPDATA%\DSCollection\autoboot\dscboot.log
        """;

    static readonly Dictionary<Game, int> SteamAppIds = new() { [Game.Dsr] = 570940, [Game.Ds2] = 335300, [Game.Ds3] = 374320 };

    public static int Run(string[] args)
    {
        if (args.Length < 2) { Console.Error.WriteLine(Usage); return 1; }
        Game game = args[1].ToLowerInvariant() switch
        {
            "dsr" => Game.Dsr,
            "ds2" => Game.Ds2,
            "ds3" => Game.Ds3,
            _ => throw new ArgumentException($"unknown game '{args[1]}' (dsr, ds2 or ds3)"),
        };
        var settings = AutoBootSettings.DefaultFor(game);
        string start = "steam";
        string dll = Path.Combine(AppContext.BaseDirectory, "native", "dscboot.dll");
        bool fallback = true;
        for (int i = 2; i < args.Length; i++)
        {
            string Next() => i + 1 < args.Length ? args[++i] : throw new ArgumentException($"{args[i]} needs a value");
            switch (args[i])
            {
                case "--start": start = Next(); break;
                case "--dll": dll = Next(); break;
                case "--no-logos": settings = settings with { SkipLogos = false }; break;
                case "--no-autoload": settings = settings with { Autoload = false }; break;
                case "--input": settings = settings with { Input = Next() }; break;
                case "--buttons": settings = settings with { Buttons = Next().Split(',') }; break;
                case "--keys": settings = settings with { Keys = Next().Split(',') }; break;
                case "--no-fallback": fallback = false; break;
                case "--offline": settings = settings with { OfflineConfirmed = true }; break;
                default: throw new ArgumentException($"unknown option '{args[i]}'");
            }
        }

        Func<Process?> starter = start == "steam"
            ? () => Process.Start(new ProcessStartInfo($"steam://rungameid/{SteamAppIds[game]}") { UseShellExecute = true })
            : () => Process.Start(new ProcessStartInfo(Path.GetFullPath(start))
            {
                WorkingDirectory = Path.GetDirectoryName(Path.GetFullPath(start))!,
                UseShellExecute = false,
            });

        var booter = new GameBooter(dll, GameBooter.DefaultWorkDir) { FallbackScript = fallback ? KeyScript.DefaultFor : _ => null };
        booter.Status += s => Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] {s}");
        var result = booter.BootAsync(game, starter, settings).GetAwaiter().GetResult();
        Console.WriteLine($"result: {result.Outcome} ({result.Detail})");
        Console.WriteLine($"log: {booter.LogPath}");
        return result.Outcome == BootOutcome.Ok ? 0 : 2;
    }
}

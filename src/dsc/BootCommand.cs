using System.Diagnostics;
using System.Runtime.Versioning;
using DSCollection.Core.Launch;
using DSCollection.Core.Model;
using DSCollection.Core.Overlay;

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
                   [--input auto|xinput|keyboard] [--buttons A,START] [--keys E] [--hide cloak|alpha|off] [--no-fallback] [--offline]
                   [--overlay] [--rest-anims 68000-68999]

          --start         steam (default: steam://rungameid) or an exe that starts the game, such as
                          ds3sc_launcher.exe for Seamless Co-op or the game exe with a mod loader next to it
          --dll           the boot DLL (default: native\dscboot.dll next to dsc)
          --no-logos      leave the DS3 logos alone (no code patch; input only)
          --offline       you have made sure the game cannot reach FromSoftware's servers (Steam offline mode,
                          Seamless Co-op, private server). Only then is the DS3 logo patch applied
          --no-fallback   do not play the timed key script when the DLL cannot drive
          --overlay       turn on the in-game Collection overlay (DS3) and serve it a sample character and
                          bonfire list until the game exits. Picking a bonfire in another game only tests
                          quit to title: nothing is closed, synced or written
          --rest-anims    animation ids that count as seated at a bonfire (see dscboot.log "overlay: anim")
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
                case "--hide": settings = settings with { Hide = Next() }; break;
                case "--no-fallback": fallback = false; break;
                case "--offline": settings = settings with { OfflineConfirmed = true }; break;
                case "--overlay": settings = settings with { Overlay = (settings.Overlay ?? new OverlaySettings()) with { Enabled = true } }; break;
                case "--rest-anims":
                    settings = settings with { Overlay = (settings.Overlay ?? new OverlaySettings()) with { Enabled = true, RestAnimations = Next() } };
                    break;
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
        if (settings.Overlay is { FontDirectory: null } overlay && FindLauncherFonts() is { } fonts)
            settings = settings with { Overlay = overlay with { FontDirectory = fonts } };
        // The overlay connects whenever it is ready, so the host is up before the game starts.
        var host = settings.Overlay is null ? null : StartOverlayTestHost();
        var result = booter.BootAsync(game, starter, settings).GetAwaiter().GetResult();
        Console.WriteLine($"result: {result.Outcome} ({result.Detail})");
        Console.WriteLine($"log: {booter.LogPath}");
        if (host is not null)
        {
            Console.WriteLine("Overlay test: rest at a bonfire, press F1 (or View while seated). Waiting for the game to exit.");
            while (Process.GetProcessesByName(GameProcesses.ProcessName(game)).Length > 0) Thread.Sleep(1000);
            host.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
        return result.Outcome == BootOutcome.Ok ? 0 : 2;
    }

    /// <summary>The launcher's bundled fonts, looked up from dsc's folder towards the repo root.</summary>
    private static string? FindLauncherFonts()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var fonts = Path.Combine(dir.FullName, "src", "DSCollection.Launcher", "Assets", "Fonts");
            if (File.Exists(Path.Combine(fonts, "EBGaramond.ttf"))) return fonts;
        }
        return null;
    }

    /// <summary>
    /// A stand-in for the launcher's side of the overlay: a sample character and bonfire list, and
    /// a travel request answered with quit to title only, to check that call on the real game.
    /// </summary>
    private static OverlayHost StartOverlayTestHost()
    {
        var host = new OverlayHost
        {
            CharacterProvider = () => new OverlayCharacter("Sample character", 42, 3, ["This card comes from dsc boot --overlay", "The launcher will send the shared character"]),
            DestinationProvider = () =>
            [
                new OverlayDestination(Game.Ds3, 14000000, "Firelink Shrine", "Firelink Shrine (sample)", 1),
                new OverlayDestination(Game.Ds3, 13000009, "High Wall of Lothric", "High Wall of Lothric (sample)", 2),
                new OverlayDestination(Game.Ds2, 10670000, "The Far Fire", "Majula (sample)", 1),
                new OverlayDestination(Game.Dsr, 1012960, "Firelink Shrine", "Firelink Shrine (sample)", 1),
            ],
        };
        host.Received += e =>
        {
            Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] overlay: {e}");
            if (e is OverlayEvent.TravelRequested)
            {
                Console.WriteLine("  testing quit to title (the game saves and goes to its title screen; nothing else happens)");
                _ = host.SendAsync(OverlayProtocol.Quitout());
            }
            if (e is OverlayEvent.AtTitle) Console.WriteLine("  quit to title works. Continue from the title screen to play on.");
        };
        host.Start();
        return host;
    }
}

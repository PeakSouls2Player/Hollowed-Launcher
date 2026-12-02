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
          dsc boot <dsr|ds2|ds3> [--classic|--no-mods|--skip-mods] [--start steam|direct|<exe>] [--dll <dscboot.dll>] [--no-logos]
                   [--no-autoload] [--input auto|xinput|keyboard] [--buttons A,START] [--keys E] [--hide cloak|alpha|off]
                   [--no-fallback] [--offline] [--overlay] [--embed] [--rest-anims 68000-68999] [--interval ms] [--hold ms]
                   [--settle ms] [--close-after <save file>] [--bonfire <DS3 lit flag | DSR/DS2 bonfire id>] [--warp-entity id] [--reveal-delay ms]
                   [--fps 60|120|144|165|240] [--perf fps|standard|full] [--early-inject on|off] [--ini-extra <file>]

          --start         steam (default: steam://rungameid), direct (DSR and DS2 only: the game's exe with its Steam app
                          id in the environment; Steam must run), or an exe that starts the game, such as
                          ds3sc_launcher.exe for Seamless Co-op or the game exe with a mod loader next to it
          --dll           the boot DLL (default: native\dscboot.dll next to dsc)
          --no-logos      leave the DS3 logos alone (no code patch; input only)
          --no-autoload   do not press through the title screen and Continue into the world
          --input         how the presses are sent: auto (a fake pad when the game has XInput loaded, else keys; the
                          default), xinput or keyboard
          --buttons       pad buttons pressed in turn (A, B, X, Y, START, BACK, UP, DOWN, LEFT, RIGHT, LB, RB, LS, RS)
          --keys          keys pressed in turn (a letter or digit, RETURN, SPACE, arrows, TAB); with --input auto a key
                          goes with every pad press, only while the game has focus
          --hide          how the game's window is kept out of sight until the character is in the world: cloak (the
                          default; DS2: alpha), alpha (fully transparent) or off. Neither works in exclusive fullscreen
          --reveal-delay  stay hidden this many ms longer once the character is in the world (DS3 default 1500)
          --offline       you have made sure the game cannot reach FromSoftware's servers (Steam offline mode,
                          Seamless Co-op, private server). Only then is the DS3 logo patch applied
          --no-fallback   do not play the timed key script when the DLL cannot drive
          --overlay       turn on the in-game Collection overlay (DS3) and serve it a sample character and
                          bonfire list until the game exits. Picking a bonfire in another game only tests
                          quit to title: nothing is closed, synced or written
          --embed         Play inside the launcher test: [embed] on and the overlay on without dsc's own test host, for
                          a launcher started with DSC_EMBED=1 DSC_EMBED_ATTACH=<game> that adopts the window and serves
                          the overlay itself
          --rest-anims    animation ids that count as seated at a bonfire (see dscboot.log "overlay: anim")
          --classic       a Classic boot: leftover mounts are undone, DSR is brought to stock, and the boot is refused
                          unless the game folder is clean (vanilla). Nothing is mounted. It plays the save in place (the
                          Collection's: dsc does not switch saves), so while that save still holds the slot the launcher
                          wrote, it is refused unless Steam is in offline mode or --offline is given
          --no-mods       boot as the folder is, without recovering, mounting or checking it; refused unless Steam is in
                          offline mode or --offline is given (a crash may have left the mod mounted, the save may hold the
                          launcher-written character)
          --skip-mods     a Collection boot without the Collection mod: leftover mounts are recovered as usual, then nothing
                          is mounted (DS2 starts without the Lordran loader, DSR without its mod set; DS3 starts through
                          Steam, not me3). Same as DSC_SKIP_MODS=1 in the environment. Steam must be offline, as for any
                          Collection boot
          A Collection boot (any game, also DS3 through me3) is refused unless Steam is in offline mode or --offline is
          given, the same as the launcher: the mounted mod and the launcher-written character must never reach
          FromSoftware's servers. Steam is checked before the mount and again right before the start.
          Default (a Collection boot): leftover mounts are recovered, the game's Collection mod is mounted for the
          session (DSR, DS2; dsc mods), and unmounted after the game exits; dsc waits for that. DS3 starts through me3
          with the launcher's profile unless --start is given (nothing goes in the DS3 folder). Mod sources, me3 and the
          game folders come from <data>\launcher.json (defaults: Michael's layout). <data> is the launcher's data folder:
          %LOCALAPPDATA%\DSCollection, or DSC_DATA_DIR when it is set
          --interval, --hold, --settle   press cadence and settle time in ms (dscboot.ini interval_ms, hold_ms, settle_ms)
          --bonfire       once in the world, warp to this bonfire if it is lit, before the game is shown.
                          DS3: its lit flag (BonfireWarpParam eventflagId, data/difficulty/bonfires.tsv).
                          DSR: its bonfire id (Firelink Shrine 1021960). DS2: its bonfire id (Far Fire 4650)
          --warp-entity   like --bonfire with no lit check (arenas). DS3: a spawn entity for Lua_Warp as is
                          (Firelink's is 4001950). DSR/DS2: a bonfire id. Not with --bonfire
          --fps           frame rate cap (dscboot [fps], as the launcher's Settings > Frame rate cap); 60 = as shipped.
          --perf          the in-game performance readout (dscboot [perf], as Settings > Performance): fps, standard or full
          --cross-mode    <slot|->: Collection play as the launcher boots it ([overlay] cross_mode = 1, shared_slot = slot;
                          - leaves the slot out, so the WRONG CHARACTER guard is off)
          --ini-extra     a file whose text is appended to the dscboot.ini this boot writes, after every generated section
                          (test kits: [save] redirect = <kit.sl2>, [test] after_world = RB; see native/AutoBoot/README.md)
          --early-inject  with --start direct: on loads the boot DLL as soon as the game's loader is done (at most 2 s
                          after the start), off one name-poll interval (100 ms) after it, as through Steam. Default:
                          launcher.json DirectStartEarlyInjection (off unless set)
                          DSR/DS2 load prebuilt/dsc-fps-*.dll found next to --dll
          --close-after   after the boot, the first half of a trip to another game: quit to the title through the
                          overlay (turns --overlay on), close the game fast once <save file> is quiet (GameCloser),
                          and print how long each part took
          Timing of every boot: <data>\autoboot\boot-times.tsv
          Progress: <data>\autoboot\dscboot.log
        """;

    static readonly Dictionary<Game, int> SteamAppIds = new() { [Game.Dsr] = 570940, [Game.Ds2] = 335300, [Game.Ds3] = 374320 };

    /// <param name="error">Where a usage error goes (default Console.Error); the boot itself writes to the console.</param>
    public static int Run(string[] args, TextWriter? error = null)
    {
        error ??= Console.Error;
        if (args.Length < 2) { error.WriteLine(Usage); return 1; }
        Game game;
        AutoBootSettings settings;
        string? bonfire = null;
        int? warpEntity = null;
        string start = "steam";
        string dll = Path.Combine(AppContext.BaseDirectory, "native", "dscboot.dll");
        bool fallback = true;
        bool classic = false, noMods = false, startGiven = false, offlineGiven = false;
        bool skipMods = Environment.GetEnvironmentVariable("DSC_SKIP_MODS") is "1" or "true";
        bool embed = false;
        bool? earlyInject = null;
        string? closeAfter = null;
        // A usage error (unknown game or option, a value missing or not a number) is one "dsc boot: ..." line and exit 1,
        // as in dsc show, mods and character (polish audit: it was an unhandled exception), and nothing has started.
        try
        {
            game = args[1].ToLowerInvariant() switch
            {
                "dsr" => Game.Dsr,
                "ds2" => Game.Ds2,
                "ds3" => Game.Ds3,
                _ => throw new ArgumentException($"unknown game '{args[1]}' (dsr, ds2 or ds3)"),
            };
            settings = AutoBootSettings.DefaultFor(game);
            for (int i = 2; i < args.Length; i++)
            {
                string Next() => i + 1 < args.Length ? args[++i] : throw new ArgumentException($"{args[i]} needs a value");
                switch (args[i])
                {
                    case "--start": start = Next(); startGiven = true; break;
                    case "--early-inject":
                        earlyInject = Next().ToLowerInvariant() switch
                        {
                            "on" => true,
                            "off" => false,
                            var v => throw new ArgumentException($"--early-inject is on or off, not '{v}'"),
                        };
                        break;
                    case "--classic": classic = true; break;
                    case "--no-mods": noMods = true; break;
                    case "--skip-mods": skipMods = true; break;
                    case "--dll": dll = Next(); break;
                    case "--no-logos": settings = settings with { SkipLogos = false }; break;
                    case "--no-autoload": settings = settings with { Autoload = false }; break;
                    case "--input": settings = settings with { Input = Next() }; break;
                    case "--buttons": settings = settings with { Buttons = Next().Split(',') }; break;
                    case "--keys": settings = settings with { Keys = Next().Split(',') }; break;
                    case "--hide": settings = settings with { Hide = Next() }; break;
                    case "--no-fallback": fallback = false; break;
                    case "--offline": settings = settings with { OfflineConfirmed = true }; offlineGiven = true; break;
                    case "--embed":
                        embed = true;
                        settings = settings with { Embed = true, Overlay = (settings.Overlay ?? new OverlaySettings()) with { Enabled = true } };
                        break;
                    case "--overlay": settings = settings with { Overlay = (settings.Overlay ?? new OverlaySettings()) with { Enabled = true } }; break;
                    // Collection play as the launcher boots it ([overlay] cross_mode / shared_slot): the travel pages, Quit Game closing the game.
                    case "--cross-mode":
                        settings = settings with { Overlay = (settings.Overlay ?? new OverlaySettings()) with { Enabled = true, CrossMode = true, SharedSlot = Next() is "-" ? null : int.Parse(args[i], System.Globalization.CultureInfo.InvariantCulture) } };
                        break;
                    case "--rest-anims":
                        settings = settings with { Overlay = (settings.Overlay ?? new OverlaySettings()) with { Enabled = true, RestAnimations = Next() } };
                        break;
                    case "--interval": settings = settings with { IntervalMs = int.Parse(Next()) }; break;
                    case "--hold": settings = settings with { HoldMs = int.Parse(Next()) }; break;
                    case "--settle": settings = settings with { SettleMs = int.Parse(Next()) }; break;
                    case "--bonfire": bonfire = Next(); break;
                    case "--warp-entity": warpEntity = int.Parse(Next()); break;
                    case "--reveal-delay": settings = settings with { RevealDelayMs = int.Parse(Next()) }; break;
                    case "--fps": settings = settings with { Fps = new FpsSettings { Cap = int.Parse(Next()) } }; break;
                    case "--perf":
                        settings = settings with { PerfHud = new PerfHudSettings { Enabled = true, Detail = PerfHudSettings.ParseDetail(Next()), Target = FpsSettings.Native } };
                        break;
                    case "--ini-extra": settings = settings with { ExtraIni = File.ReadAllText(Next()) }; break;
                    case "--close-after":
                        closeAfter = Next();
                        settings = settings with { Overlay = (settings.Overlay ?? new OverlaySettings()) with { Enabled = true } };
                        break;
                    default: throw new ArgumentException($"unknown option '{args[i]}'");
                }
            }

            // --perf colours against the cap, whichever order --fps came in.
            if (settings.PerfHud is { } perf) settings = settings with { PerfHud = perf with { Target = settings.Fps?.Cap ?? FpsSettings.Native } };
            if (bonfire is not null)
                settings = game switch
                {
                    Game.Ds3 => BonfireBoot.Ds3(settings, uint.Parse(bonfire)),
                    Game.Dsr => BonfireBoot.Dsr(settings, int.Parse(bonfire)),
                    _ => BonfireBoot.Ds2(settings, int.Parse(bonfire)),
                };
            if (warpEntity is int entity)
            {
                if (bonfire is not null) throw new ArgumentException("--warp-entity and --bonfire do not go together");
                settings = BonfireBoot.Raw(settings, entity);
            }
            if (classic && noMods) throw new ArgumentException("--classic and --no-mods do not go together");
            if (skipMods && (classic || noMods)) throw new ArgumentException("--skip-mods (or DSC_SKIP_MODS=1) is for a Collection boot: not with --classic or --no-mods");
            // DirectStart starts DSR and DS2 only (it throws for DS3 after the mount): refused here, before anything happens.
            if (earlyInject != null && start != "direct")
                throw new ArgumentException("--early-inject only applies to --start direct (a Steam or me3 start finds the game by name)");
            if (start == "direct" && game == Game.Ds3)
                throw new ArgumentException("--start direct is for DSR and DS2. A DS3 Collection boot starts through me3 (leave --start out); --start <exe> starts another program");
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException or OverflowException)
        {
            error.WriteLine($"dsc boot: {ex.Message}");
            error.WriteLine("Usage:\n" + Usage);
            return 1;
        }

        // Mount for the session (docs/research/mod-mount.md): recover leftovers, then Classic = clean folder, Collection = mount.
        var launcherSettings = DSCollection.Launcher.Model.LauncherSettings.Load();
        var mods = new DSCollection.Launcher.Model.Launch.ModMountWiring(launcherSettings);
        bool mounted = false;
        // --skip-mods: DS3 through me3 would load the launcher's profile (its mods), so it starts through Steam instead.
        bool viaMe3 = !classic && !noMods && !skipMods && game == Game.Ds3 && !startGiven;
        // FromSoftware's servers (round 7 audit): every boot that is not --offline is checked, before the mount and again
        // right before the start (the mount takes a while; Steam may go online meanwhile).
        string? OnlineRefusal() => BootOnlineCheck.Refusal(game, classic, noMods, offlineGiven,
            () => DSCollection.Launcher.Model.Launch.OfflineGuardStep.ClassicWritten(new DSCollection.Launcher.Model.Launch.CharacterStore().Directory, game),
            () => DSCollection.Launcher.Model.Launch.SteamOnlineState.Probe(launcherSettings.SteamRoot));
        if (OnlineRefusal() is { } refusedOnline) { Console.Error.WriteLine($"Boot refused: {refusedOnline}"); return 5; }
        if (!noMods)
        {
            foreach (var line in mods.RecoverAll()) Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] mods: recovered {line}");
            var mode = classic ? DSCollection.Launcher.Model.Launch.Classic.PlayMode.Classic : DSCollection.Launcher.Model.Launch.Classic.PlayMode.Collection;
            var pre = mods.BeforePlayMode(game, mode);
            Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] mods: {pre.Message}");
            if (!pre.Ok) { Console.Error.WriteLine("Boot refused: the game folder is not ready (dsc mods status)."); return 5; }
            if (!classic && skipMods)
                Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] mods: skipped (--skip-mods / DSC_SKIP_MODS): the folder is at rest and nothing is mounted");
            else if (!classic)
            {
                // The session (its lock file) keeps the launcher's start-up / focus-in recovery off this mount until the exit.
                if (game != Game.Ds3) mods.BeginSession(game);
                var m = mods.MountFor(game, checkMe3: viaMe3);
                Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] mods: {m.Message}");
                if (!m.Ok)
                {
                    if (game != Game.Ds3) { mods.UnmountFor(game); mods.EndSession(game); }
                    Console.Error.WriteLine("Boot refused: the Collection mod could not be mounted (dsc mods status).");
                    return 5;
                }
                mounted = game != Game.Ds3;
            }
        }
        if (mounted)
            Console.CancelKeyPress += (_, _) => Console.Error.WriteLine(
                $"dsc boot stopped: {Program.GameLabel(game)} stays mounted until it exits; then run 'dsc mods recover {Program.GameArg(game)}' (the launcher also recovers at start-up).");

        Func<Process?> starter = viaMe3
            ? () => mods.Me3().Start()
            : start == "direct"
            ? () => new DirectStart(game, launcherSettings.ExePathOf(game)).Start()
            : start == "steam"
            ? () => SteamRecord.StartUrl($"steam://rungameid/{SteamAppIds[game]}")
            : () => Process.Start(new ProcessStartInfo(Path.GetFullPath(start))
            {
                WorkingDirectory = Path.GetDirectoryName(Path.GetFullPath(start))!,
                UseShellExecute = false,
            });

        var booter = new GameBooter(dll, GameBooter.DefaultWorkDir)
        {
            FallbackScript = fallback ? KeyScript.DefaultFor : _ => null,
            EarlyInjection = earlyInject ?? launcherSettings.DirectStartEarlyInjection,
        };
        booter.Status += s => Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] {s}");
        if (settings.Overlay is { FontDirectory: null } overlay && FindLauncherFonts() is { } fonts)
            settings = settings with { Overlay = overlay with { FontDirectory = fonts } };
        // Everything from here on runs inside try/finally: a boot that throws (the DLL missing or locked, Steam's URL not
        // registered, an overlay error) must not leave the game folder mounted.
        OverlayHost? host = null;
        BootResult? result = null;
        bool refusedAtStart = false;
        try
        {
            // Checked again after the mount, right before the start.
            if (OnlineRefusal() is { } refusedLate)
            {
                Console.Error.WriteLine($"Boot refused: {refusedLate}");
                refusedAtStart = true;
                return 5;
            }
            // The overlay connects whenever it is ready, so the host is up before the game starts.
            host = settings.Overlay is null || embed ? null : StartOverlayTestHost();
            result = booter.BootAsync(game, starter, settings).GetAwaiter().GetResult();
            Console.WriteLine($"result: {result.Outcome} ({result.Detail})");
            Console.WriteLine($"log: {booter.LogPath}");
            if (booter.LastTimeline is { } timeline) Console.WriteLine($"{timeline.Describe()} -> {booter.TimesPath}");
            if (viaMe3) Console.WriteLine($"me3 output: {mods.Me3().LogPath}");
            if (host is not null && closeAfter is not null && result.Outcome == BootOutcome.Ok)
                CloseAfter(game, host, closeAfter);
            if (host is not null || mounted)
            {
                Console.WriteLine(host is not null
                    ? "Overlay test: rest at a bonfire, press F1 (or View while seated). Waiting for the game to exit."
                    : $"Waiting for {Program.GameLabel(game)} to exit, then its mod is unmounted (Ctrl+C leaves it mounted until 'dsc mods recover').");
                while (IsRunning(game)) Thread.Sleep(1000);
                if (viaMe3)
                    foreach (var line in Me3Launch.EndLeftovers(DateTime.Now)) Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] {line}");
            }
        }
        finally
        {
            try { host?.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
            catch (Exception ex) { Console.Error.WriteLine($"overlay host: {ex.Message}"); }
            if (mounted)
            {
                if (result is null && !refusedAtStart) Console.Error.WriteLine($"The boot failed; {Program.GameLabel(game)} is unmounted once it is not running (or never started).");
                // Waits until the game has stayed gone for a few seconds (a Steam relaunch gets a new pid), then unmounts
                // and ends the session.
                var u = mods.UnmountStep.RunAsync(new DSCollection.Launcher.Model.Launch.LaunchRequest(game, null, null, null), default).GetAwaiter().GetResult();
                Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] mods: {u.Message}");
                if (!u.Ok) Console.Error.WriteLine($"The {Program.GameLabel(game)} folder is not back at rest yet: run 'dsc mods recover {Program.GameArg(game)}'.");
            }
        }
        return result.Outcome == BootOutcome.Ok ? 0 : 2;
    }

    static bool IsRunning(Game game)
    {
        var ps = Process.GetProcessesByName(GameProcesses.ProcessName(game));
        foreach (var p in ps) p.Dispose();
        return ps.Length > 0;
    }

    /// <summary>Quit to title through the overlay, then close the game the way a trip to another game does.</summary>
    private static void CloseAfter(Game game, OverlayHost host, string savePath)
    {
        Thread.Sleep(3000);  // let the world settle and the overlay say hello
        var clock = Stopwatch.StartNew();
        var atTitle = new TaskCompletionSource<OverlayEvent>(TaskCreationOptions.RunContinuationsAsynchronously);
        host.Received += e => { if (e is OverlayEvent.AtTitle or OverlayEvent.QuitFailed) atTitle.TrySetResult(e); };
        host.SendAsync(OverlayProtocol.Quitout()).GetAwaiter().GetResult();
        if (!atTitle.Task.Wait(TimeSpan.FromSeconds(60)) || atTitle.Task.Result is OverlayEvent.QuitFailed)
        {
            Console.WriteLine($"close: the game did not reach its title ({(atTitle.Task.IsCompleted ? "quit failed" : "timed out")}); left running");
            return;
        }
        long titleMs = clock.ElapsedMilliseconds;
        foreach (var p in Process.GetProcessesByName(GameProcesses.ProcessName(game)))
        {
            using (p)
            {
                var r = GameCloser.CloseAsync(p, savePath).GetAwaiter().GetResult();
                Console.WriteLine($"close: at title after {titleMs} ms; {r.Outcome}: {r.Detail}; closed {r.Took.TotalMilliseconds:0} ms later");
            }
        }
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
            // Every bonfire of data/difficulty/bonfires.tsv, as the launcher's list carries them (real ids, names and
            // areas), so the travel pages show what a player sees, pictures included; the four samples if the table is
            // not found.
            DestinationProvider = () =>
            {
                var table = DSCollection.Core.Difficulty.TierTable.Load();
                if (table.Bonfires.Count > 0)
                    return table.Bonfires.Select(b => new OverlayDestination(b.Game, b.Id, b.Name, b.Area, b.Tier)).ToList();
                return
                [
                    new OverlayDestination(Game.Ds3, 14000000, "Firelink Shrine", "Firelink Shrine (sample)", 1),
                    new OverlayDestination(Game.Ds3, 13000009, "High Wall of Lothric", "High Wall of Lothric (sample)", 2),
                    new OverlayDestination(Game.Ds2, 10670000, "The Far Fire", "Majula (sample)", 1),
                    new OverlayDestination(Game.Dsr, 1012960, "Firelink Shrine", "Firelink Shrine (sample)", 1),
                ];
            },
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

/// <summary>
/// Whether <c>dsc boot</c> may start the game with Steam as it is (round 7 audit; the launcher's rule, OfflineGuardStep).
/// Not Windows-only, so it is tested off Windows.
/// <list type="bullet">
/// <item>--offline: the player made sure; never refused here.</item>
/// <item>A Collection boot (any game; DS3 through me3 too, whose <c>--online=false</c> is not watched to keep DS3 off the
/// servers with Steam online): the mod is mounted and the save is the Collection's, so Steam must be offline.</item>
/// <item>--no-mods: nothing is recovered or checked (a crash's mount may still be there) and the save is the Collection's:
/// Steam must be offline.</item>
/// <item>--classic: refused only while the save in place still holds the launcher-written slot
/// (<c>OfflineGuardStep.ClassicWritten</c>); otherwise it starts online as usual.</item>
/// </list>
/// A Steam probe that throws counts as online (fail closed).
/// </summary>
public static class BootOnlineCheck
{
    public static string? Refusal(Game game, bool classic, bool noMods, bool offlineGiven, Func<string?> classicWritten,
        Func<DSCollection.Launcher.Model.Launch.SteamOnlineState> steam)
    {
        if (offlineGiven) return null;
        string? why;
        if (classic)
        {
            try { why = classicWritten(); }
            catch (Exception ex) { why = $"it could not be checked whether the save holds a launcher-written character ({ex.Message})"; }
            if (why == null) return null;
        }
        else why = noMods
            ? $"--no-mods boots the {DSCollection.Launcher.Model.GameInfo.Of(game).Short} folder and the Collection's save as they are (a crash may have left the mod mounted; the save may hold the launcher-written character)"
            : $"a Collection boot mounts the {DSCollection.Launcher.Model.GameInfo.Of(game).Short} mod and plays the Collection's save";
        DSCollection.Launcher.Model.Launch.SteamOnlineState state;
        try { state = steam(); }
        catch (Exception ex) { state = DSCollection.Launcher.Model.Launch.SteamOnlineState.Failed($"{ex.GetType().Name}: {ex.Message}"); }
        if (state.IsOffline) return null;
        return $"{why}, and Steam is not in offline mode ({state.Mode}: {state.Summary}). Go Offline in Steam, or pass --offline if you have "
            + "made sure the game cannot reach FromSoftware's servers.";
    }
}

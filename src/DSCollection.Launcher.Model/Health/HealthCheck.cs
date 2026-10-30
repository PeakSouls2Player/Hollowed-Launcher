using System.Diagnostics;
using DSCollection.Core.Launch;
using DSCollection.Core.Model;
using DSCollection.Core.Saves;
using DSCollection.Launcher.Model.Launch;
using DSCollection.Launcher.Model.Launch.Classic;

namespace DSCollection.Launcher.Model.Health;

public enum HealthStatus { Ok, Warn, Fail }

/// <summary>
/// One line of the health check. <paramref name="Game"/> null = it concerns every game. <paramref name="Fix"/> says what to
/// do about a Warn or Fail; <paramref name="Open"/> is a file or folder the fix is about, for an "Open" button.
/// </summary>
public sealed record HealthItem(string Area, Game? Game, string Title, HealthStatus Status, string Detail, string? Fix = null, string? Open = null);

public sealed record HealthReport(IReadOnlyList<HealthItem> Items, DateTime CheckedUtc)
{
    public HealthStatus Worst => Items.Count == 0 ? HealthStatus.Ok : Items.Max(i => i.Status);
    public int Count(HealthStatus s) => Items.Count(i => i.Status == s);

    /// <summary>The failing lines that stop a Travel to <paramref name="game"/> (its own and the ones for every game).</summary>
    public IReadOnlyList<HealthItem> FailuresFor(Game game) =>
        Items.Where(i => i.Status == HealthStatus.Fail && (i.Game == null || i.Game == game)).ToList();

    public string Summary => Worst switch
    {
        HealthStatus.Ok => $"All {Items.Count} checks passed.",
        _ => $"{Count(HealthStatus.Fail)} failing, {Count(HealthStatus.Warn)} to look at, {Count(HealthStatus.Ok)} fine.",
    };
}

/// <summary>What the health check reads. Everything has a default that is the launcher's real state.</summary>
public sealed record HealthCheckOptions
{
    public required LauncherSettings Settings { get; init; }
    /// <summary>The dscboot.dll the launcher would inject (LauncherRoot.FindBootDll); null = none found.</summary>
    public string? BootDll { get; init; }
    /// <summary>The launcher folder (character.json, autoboot\dscboot.ini). Default: <see cref="LauncherSettings.DefaultDirectory"/>.</summary>
    public string? DataDirectory { get; init; }
    public SaveRoots? SaveRoots { get; init; }
    public Func<SteamOnlineState>? Steam { get; init; }
    /// <summary>Which games run now. Default: the process list.</summary>
    public Func<Game, bool>? IsRunning { get; init; }
}

/// <summary>
/// The pre-travel health check (Settings, `dsc health`): each game's files, the Collection mods (DS2's regulation size
/// included), the boot DLL and its FromSoftware server block, the saves, and Steam's offline mode. Read-only: it never
/// writes, mounts, starts or loads anything. Each Warn / Fail line carries the fix in plain words.
/// </summary>
public static class HealthCheck
{
    /// <summary>The dscboot.dll export that blocks FromSoftware's servers in the game (offline thread's contract, 2026-10-30).
    /// The launcher calls it on a remote thread at boot; a DLL without it cannot block them, so Travel must be refused.</summary>
    public const string ServerBlockExport = GameBooter.ServerBlockExport;

    /// <summary>Headroom under <see cref="Ds2RegulationSize.Limit"/> below which the size is a warning.</summary>
    public const long Ds2RegulationMargin = 64 * 1024;

    /// <summary>
    /// dscboot.dll in the order the launcher looks (LauncherRoot.FindBootDll): launcher.json BootDll, next to the running
    /// program, the launcher folder, then <paramref name="more"/> (e.g. the repo's native\AutoBoot\prebuilt copy).
    /// </summary>
    public static string? FindBootDll(LauncherSettings settings, string? dataDirectory = null, params string?[] more)
    {
        string?[] candidates =
        [
            settings.BootDll,
            Path.Combine(AppContext.BaseDirectory, "dscboot.dll"),
            Path.Combine(dataDirectory ?? LauncherSettings.DefaultDirectory, "dscboot.dll"),
            .. more,
        ];
        return candidates.FirstOrDefault(p => p is { Length: > 0 } && File.Exists(p));
    }

    public static HealthReport Run(HealthCheckOptions o)
    {
        var items = new List<HealthItem>();
        void Add(HealthItem i) => items.Add(i);
        var s = o.Settings;
        string data = o.DataDirectory ?? LauncherSettings.DefaultDirectory;
        bool cross = s.PlayMode == PlayMode.Collection;
        Func<Game, bool> running = o.IsRunning ?? IsRunning;

        // ---------------------------------------------------------------- games
        foreach (var info in GameInfo.All)
            Guard(Add, "Games", info.Game, $"{info.Short} game files", () => GameFiles(s, info, running(info.Game)));

        // ---------------------------------------------------------------- mods
        if (!cross)
            Add(new("Mods", null, "Collection mods", HealthStatus.Ok, "Classic mode: the games start without the Collection's mods."));
        else
        {
            var sources = new ModSources(s.ModSourceRoots(), data);
            foreach (var info in GameInfo.All)
                Guard(Add, "Mods", info.Game, $"{info.Short} mod", () => ModSource(sources, info.Game));
            Guard(Add, "Mods", Game.Ds3, "me3 (Mod Engine 3)", () =>
            {
                string me3 = s.Me3Options().Me3Exe;
                return File.Exists(me3)
                    ? Ok($"Found at {me3}.")
                    : new HealthItem("", null, "", HealthStatus.Fail, $"me3.exe is not at {me3}. DS3's Collection boot goes through it.",
                        "Install me3 v0.13.0 there, or set Me3Exe in launcher.json to where it is.", Path.GetDirectoryName(me3));
            });
            Guard(Add, "Mods", Game.Ds2, "DS2 regulation size", () => Ds2Regulation(s.ModSourceRoots().Ds2Pack));
        }

        // ---------------------------------------------------------------- boot DLL and the server block
        Guard(Add, "Offline", null, "Server block in dscboot.dll", () => ServerBlock(o.BootDll, data));
        // Cross Mode boots no longer depend on Steam (OfflineBasis.ServerBlock, e7f9b44); Classic still follows the Steam rule.
        Guard(Add, "Offline", null, "Steam offline mode", () =>
        {
            if (cross) return Ok("Not needed: the server block keeps Cross Mode games off FromSoftware's servers whatever Steam's state.");
            var steam = (o.Steam ?? (() => SteamOnlineState.Probe(s.SteamRoot)))();
            return Ok($"{Capital(steam.Summary)}. Classic games start online as usual" +
                (steam.IsOffline ? "." : "; a Classic save still holding the launcher's character is refused until Steam is offline."));
        });

        // ---------------------------------------------------------------- saves
        var roots = o.SaveRoots ?? SaveRoots.Current();
        SaveScan? scan = null;
        try { scan = SaveLocations.ScanAll(roots); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        foreach (var info in GameInfo.All)
            Guard(Add, "Saves", info.Game, $"{info.Short} save", () => Save(s, info, scan, cross, roots, data));
        if (cross)
            Guard(Add, "Saves", null, "Your character", () =>
            {
                string path = Path.Combine(data, "character.json");
                return File.Exists(path)
                    ? Ok("The launcher keeps your one character (character.json).")
                    : new HealthItem("", null, "", HealthStatus.Warn, "The launcher does not keep a character yet, so Travel starts each game with its own save.",
                        "Create your one character from your DS3 Collection save (BonfireCollection.sl2): `dsc character create`.", data);
            });

        return new HealthReport(items, DateTime.UtcNow);
    }

    // ---------------------------------------------------------------- the checks

    static HealthItem GameFiles(LauncherSettings s, GameInfo info, bool isRunning)
    {
        string exe = s.ExePathOf(info.Game);
        if (!File.Exists(exe))
            return new("", null, "", HealthStatus.Fail, $"{info.Name} is not at {exe}.",
                $"Settings > Games > Install folder: pick the folder that holds {info.ExeRelative}, or install the game through Steam.",
                Directory.Exists(s.InstallDirOf(info.Game)) ? s.InstallDirOf(info.Game) : null);
        string folder = s.ExeDirOf(info.Game);
        if (isRunning)
            return new("", null, "", HealthStatus.Warn, $"{info.Name} is running now.",
                "Quit it before you Travel: only one Dark Souls game runs at a time.");
        if (File.Exists(ModMount.MirrorPath(folder)))
            return new("", null, "", HealthStatus.Warn,
                $"A Collection mod mount from an earlier session is still in {folder} (its {ModMount.StateFolderName}\\journal.json).",
                "Restart the launcher: it puts the game folder back on start. Do not delete the folder by hand.", Path.Combine(folder, ModMount.StateFolderName));
        // Stray loaders: the vanilla folder is the resting state, and a Mod Engine 0.1 dinput8.dll crashes DS3 1.15.2 (me3 starts it).
        if (info.Game != Game.Dsr)
            foreach (var f in ModSources.StrayLoaderFiles)
                if (File.Exists(Path.Combine(folder, f)))
                    return new("", null, "", info.Game == Game.Ds3 ? HealthStatus.Fail : HealthStatus.Warn,
                        info.Game == Game.Ds3
                            ? $"{f} is in DS3's Game folder. A Mod Engine 0.1 loader crashes DS3 1.15.2; the Collection starts DS3 through me3."
                            : $"{f} is in DS2's Game folder outside a Collection session, so Classic and online play are modded.",
                        $"Move {f} out of {folder} (the Collection mounts its own loader only while it plays).", folder);
        return Ok($"{info.Name} at {s.InstallDirOf(info.Game)}.");
    }

    static HealthItem ModSource(ModSources sources, Game game)
    {
        if (sources.Problem(game) is { } p)
            return new("", null, "", HealthStatus.Fail, p, ModFix(game));
        string where = game switch
        {
            Game.Dsr => sources.Roots.DsrSource,
            Game.Ds2 => sources.Roots.Ds2Pack,
            _ => string.Join(" + ", sources.Roots.Ds3Packages.Select(Path.GetFileName)),
        };
        return Ok($"Ready: {where}.");
    }

    static string ModFix(Game game) => game switch
    {
        Game.Dsr => "Rebuild GearPort's DSR output (C:\\Modding\\GearPort, out\\dsr), or set the DSR mod source in launcher.json (ModSources).",
        Game.Ds2 => "Check the Echoes of Lordran loader (game-folder-files\\DS2-Game) and pack folders, or set them in launcher.json (ModSources, Ds2Pack).",
        _ => "Rebuild Bonfire Collection's ds3-build, or set Ds3Packages in launcher.json.",
    };

    static HealthItem Ds2Regulation(string pack)
    {
        string reg = Path.Combine(pack, "title", "enc_regulation.bnd.dcx");
        if (!File.Exists(reg))
            return new("", null, "", HealthStatus.Fail, $"The Echoes pack has no regulation at {reg}.", ModFix(Game.Ds2), Directory.Exists(pack) ? pack : null);
        long size;
        try { size = Ds2RegulationSize.Read(reg); }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException or EndOfStreamException)
        {
            return new("", null, "", HealthStatus.Fail, $"{reg} could not be read: {ex.Message}.",
                "Rebuild the Echoes pack (build-pack, then GearPort merge-ds2).", Path.GetDirectoryName(reg));
        }
        long left = Ds2RegulationSize.Limit - size;
        string sizes = $"{size:N0} bytes of {Ds2RegulationSize.Limit:N0} (0x{Ds2RegulationSize.Limit:X})";
        if (left <= 0)
            return new("", null, "", HealthStatus.Fail, $"DS2's regulation is too big: {sizes}. DS2 crashes on load with it.",
                "Merge fewer GearPort rows into the pack (GearPort merge-ds2), or restore the pack's own regulation from wall12\\gearport-backup.",
                Path.GetDirectoryName(reg));
        if (left < Ds2RegulationMargin)
            return new("", null, "", HealthStatus.Warn, $"DS2's regulation fits, only just: {sizes}, {left:N0} bytes left.",
                "Fine to play. Before merging more gear into DS2, make room first.");
        return Ok($"{sizes}; {left / 1024:N0} KB to spare.");
    }

    static HealthItem ServerBlock(string? dll, string data)
    {
        const string rebuild = "Rebuild dscboot.dll from native\\AutoBoot (or update native\\AutoBoot\\prebuilt\\dscboot.dll) with the server block, then check again.";
        if (dll == null || !File.Exists(dll))
            return new("", null, "", HealthStatus.Fail, "No dscboot.dll was found, so modded boots cannot be kept off FromSoftware's servers.",
                "Copy native\\AutoBoot\\prebuilt\\dscboot.dll into the launcher folder, or set BootDll in launcher.json.", data);
        if (!DllInjector.HasExport(dll, ServerBlockExport))
            return new("", null, "", HealthStatus.Fail,
                $"{dll} has no {ServerBlockExport} (or is not a readable DLL): this build cannot block FromSoftware's servers, so Travel is refused.",
                rebuild, Path.GetDirectoryName(dll));
        string ini = IniServerBlock(Path.Combine(data, "autoboot", "dscboot.ini"));
        return Ok($"{Path.GetFileName(dll)} has {ServerBlockExport}{ini}. Each boot confirms the block took hold or closes the game.");
    }

    /// <summary>", mode all, required" from dscboot.ini's [serverblock], or "" when it says nothing.</summary>
    static string IniServerBlock(string ini)
    {
        if (!File.Exists(ini)) return "";
        string? section = null, mode = null, required = null;
        try
        {
            foreach (var raw in File.ReadLines(ini))
            {
                string line = raw.Trim();
                if (line.StartsWith('[')) { section = line.Trim('[', ']').Trim(); continue; }
                int eq = line.IndexOf('=');
                if (!string.Equals(section, "serverblock", StringComparison.OrdinalIgnoreCase) || eq < 0) continue;
                string k = line[..eq].Trim(), v = line[(eq + 1)..].Trim();
                if (k.Equals("mode", StringComparison.OrdinalIgnoreCase)) mode = v;
                else if (k.Equals("required", StringComparison.OrdinalIgnoreCase)) required = v;
            }
        }
        catch (IOException) { return ""; }
        var parts = new List<string>();
        if (mode != null) parts.Add($"mode {mode}");
        if (required != null) parts.Add(required == "1" ? "required" : "not required");
        return parts.Count == 0 ? "" : ", " + string.Join(", ", parts);
    }

    static HealthItem Save(LauncherSettings s, GameInfo info, SaveScan? scan, bool cross, SaveRoots roots, string data)
    {
        var g = info.Game;
        string? configured = s.For(g).SavePath;
        if (configured is { Length: > 0 } && !File.Exists(configured))
            return new("", null, "", HealthStatus.Fail, $"The save picked in Settings is gone: {configured}.",
                "Settings > Games > Save: pick the save again.", Path.GetDirectoryName(configured) is { } d && Directory.Exists(d) ? d : null);
        if (g == Game.Ds3 && cross)
        {
            if (configured is { Length: > 0 } && string.Equals(Path.GetFileName(configured), SaveLocations.GameFileName(Game.Ds3), StringComparison.OrdinalIgnoreCase))
                return new("", null, "", HealthStatus.Fail,
                    $"DS3's save is set to {configured}, Classic's save. Cross Mode refuses it so your own characters stay safe.",
                    $"Settings > Games > Dark Souls III > Save: pick {s.Me3Options().Savefile} beside it.", Path.GetDirectoryName(configured));
            var me3 = new Me3Launch(new ModSources(s.ModSourceRoots(), data), s.Me3Options() with { SaveRoot = SaveLocations.Root(Game.Ds3, roots) });
            if (me3.SavefileProblem() is { } p)
                return new("", null, "", HealthStatus.Fail, $"{s.Me3Options().Savefile} is missing.", p, SaveLocations.Root(Game.Ds3, roots));
            return Ok($"Cross Mode plays {s.Me3Options().Savefile}.");
        }
        var found = scan == null ? null : SaveLocations.Pick(g, configured, scan, includeModSaves: g == Game.Ds3);
        if (found == null)
            return new("", null, "", HealthStatus.Warn, $"No {info.Short} save was found under {SaveLocations.Root(g, roots)}.",
                cross ? $"Start {info.Name} once through Steam (offline) so it makes its save folder; the launcher fills it from your character."
                      : $"Start {info.Name} once through Steam so it makes its save.");
        return Ok($"{found.Path}.");
    }

    // ---------------------------------------------------------------- helpers

    static HealthItem Ok(string detail) => new("", null, "", HealthStatus.Ok, detail);

    /// <summary>Runs one check, fills in its area / game / title, and turns an unexpected exception into a failing line.</summary>
    static void Guard(Action<HealthItem> add, string area, Game? game, string title, Func<HealthItem> check)
    {
        HealthItem r;
        try { r = check(); }
        catch (Exception ex)
        {
            r = new("", null, "", HealthStatus.Fail, $"The check itself failed: {ex.GetType().Name}: {ex.Message}.", "Run it again; if it keeps failing, send the launcher log.");
        }
        add(r with { Area = area, Game = game, Title = title });
    }

    static bool IsRunning(Game game)
    {
        try
        {
            var ps = Process.GetProcessesByName(GameProcesses.ProcessName(game));
            foreach (var p in ps) p.Dispose();
            return ps.Length > 0;
        }
        catch (InvalidOperationException) { return false; }
    }

    static string Capital(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];

    /// <summary>The report as plain text (dsc health, the launcher log).</summary>
    public static string Format(HealthReport r)
    {
        var sb = new System.Text.StringBuilder();
        foreach (var area in r.Items.GroupBy(i => i.Area))
        {
            sb.AppendLine(area.Key.ToUpperInvariant());
            foreach (var i in area)
            {
                string mark = i.Status switch { HealthStatus.Ok => " ok ", HealthStatus.Warn => "warn", _ => "FAIL" };
                sb.AppendLine($"  [{mark}] {i.Title}: {i.Detail}");
                if (i.Status != HealthStatus.Ok && i.Fix != null) sb.AppendLine($"         fix: {i.Fix}");
            }
        }
        sb.AppendLine(r.Summary);
        return sb.ToString();
    }
}

using DSCollection.Core.Difficulty;
using DSCollection.Core.Launch;
using DSCollection.Core.Model;

namespace DSCollection.Launcher.Model.Launch;

/// <summary>
/// Before a Collection launch of DSR or DS3: writes the difficulty preset into the mod's source files (enemy scaling
/// in the area SpEffect rows, the "DIFFICULTY LEVEL N ZONE" line under area names), or puts them back for Off and for an
/// online launch's scaling. See <see cref="DifficultyWriter"/>. DS2 has no area rows: its enemies' HP and damage are raised
/// in the pack's regulation instead and the banner goes into a mapname.fmg in the pack (<see cref="Ds2DifficultyWriter"/>);
/// <see cref="DifficultyRestoreStep"/> puts the pack's own files back after the game exits. Classic launches never run it: their files are the stock ones.
/// <para>With the session mount (docs/research/mod-mount.md), pass <paramref name="files"/> =
/// <c>g =&gt; DifficultyStep.FilesFrom(mods.Sources(), g)</c> so the writer edits the mod's SOURCE files (GearPort's DSR out
/// folder, the DS3 me3 package that serves the file) and never the vanilla install, and register the step before the mount
/// step. Without it the default is <see cref="FilesFrom"/> over the settings' sources. The vanilla install is never edited.</para>
/// </summary>
public sealed class DifficultyStep(
    LauncherSettings settings,
    Func<int?> characterTier,
    Func<Game, bool> online,
    DifficultyWriter? writer = null,
    Func<Game, DifficultyFiles>? files = null,
    Ds2DifficultyWriter? ds2 = null) : IPreLaunchStep
{
    public string Name => "Difficulty";

    public static string LedgerDirectory => DifficultyWriter.DefaultLedgerDirectory;

    public Task<StepResult> RunAsync(LaunchRequest request, CancellationToken cancel) =>
        Task.Run(() =>
        {
            var paths = files?.Invoke(request.Game) ?? FilesFrom(new ModSources(settings.ModSourceRoots(), LauncherSettings.DefaultDirectory), request.Game);
            bool isOnline = online(request.Game);
            var req = new DifficultyRequest(settings.Difficulty, characterTier(), isOnline);
            IEnumerable<string> log;
            if (request.Game == Game.Ds2)
            {
                var w2 = ds2 ?? Ds2Default();
                if (w2 == null || paths.GameParam == null) return StepResult.Done("DS2 difficulty data not found (reinstall the launcher); enemies as shipped");
                log = [w2.Apply(paths, req)];
            }
            else
            {
                if (AreaScalingRules.For(request.Game) == null)
                    return StepResult.Done($"{GameInfo.Of(request.Game).Short} has no area rows to scale yet; enemies as shipped");
                var w = writer ?? Default();
                if (w == null) return StepResult.Done("difficulty data not found (reinstall the launcher); game files left as they are");
                log = w.Apply(request.Game, paths, req);
                if (request.Game == Game.Dsr)
                    log = [.. log, DsrBanner(settings.ExeDirOf(Game.Dsr), new ModSources(settings.ModSourceRoots(), LauncherSettings.DefaultDirectory).Roots.DsrSource, req)];
            }
            string head = settings.Difficulty == DifficultyPreset.Off ? "Off"
                : $"{settings.Difficulty}, character tier {req.CharacterTier?.ToString() ?? "unknown"}{(isOnline ? ", online: areas at their own tier" : "")}";
            return StepResult.Done($"{head}: {string.Join("; ", log)}");
        }, cancel);

    static DifficultyWriter? Default()
    {
        var tiers = TierTable.Load();
        string? defs = DataFiles.FindUp(Path.Combine("data", "ref", "paramdefs"));
        return tiers.Areas.Count == 0 || defs == null ? null : new DifficultyWriter(LedgerDirectory, tiers, defs);
    }

    /// <summary>The DS2 writer over the launcher's ledger, data/difficulty/ds2-enemies.tsv and the DS2S paramdef; null when
    /// the data is missing.</summary>
    /// <summary>The writer with DS2's popup pictures (<see cref="Ds2MapNameBanner"/>): stock pictures from the DS2 install's
    /// GameDataEbl through a cache in the ledger folder, written into the pack's gamedata\menu\tex\icon\mapname\english.</summary>
    public static Ds2DifficultyWriter WithPictures(Ds2DifficultyWriter w, LauncherSettings? settings = null)
    {
        settings ??= LauncherSettings.Load();
        var pack = new ModSources(settings.ModSourceRoots(), LauncherSettings.DefaultDirectory).Roots.Ds2Pack;
        w.PictureNames = Ds2MapNameBanner.LoadNames();
        var stock = Ds2MapNameBanner.ArchiveFiles(Path.Combine(LedgerDirectory, "ds2-mapname-stock"), settings.ExeDirOf(Game.Ds2));
        w.StockPicture = name => stock(Ds2MapNameBanner.ArchiveDir + name);
        w.StockIconHelp = () => stock(Ds2DifficultyWriter.IconHelpArchivePath);
        w.IconHelpPath = Path.Combine(pack, Ds2DifficultyWriter.IconHelpRelative.Replace('\\', Path.DirectorySeparatorChar));
        w.StockIngameMenu = () => stock(Ds2DifficultyWriter.IngameMenuArchivePath);
        w.IngameMenuPath = Path.Combine(pack, Ds2DifficultyWriter.IngameMenuRelative.Replace('\\', Path.DirectorySeparatorChar));
        w.Strips = DsrMapNameBanner.LoadStrips();
        w.PictureDir = Path.Combine(pack, Ds2MapNameBanner.PackDir.Replace('\\', Path.DirectorySeparatorChar));
        return w;
    }

    public static Ds2DifficultyWriter? Ds2Default()
    {
        var tiers = Ds2EnemyTiers.Load();
        string? defs = DataFiles.FindUp(Path.Combine("data", "ref", "paramdefs"));
        return tiers.Count == 0 || defs == null || !File.Exists(Path.Combine(defs, "DS2S", "CHR_PARAM.xml"))
            ? null : WithPictures(new Ds2DifficultyWriter(LedgerDirectory, tiers, defs, TierTable.Load(), Ds2MapNames.Load()));
    }

    /// <summary>
    /// DSR's area-entry popups with the tier line drawn in (<see cref="DsrBannerWriter"/>): the redrawn menu files go into
    /// <paramref name="dsrSource"/> (GearPort's out\dsr), Off takes them out. One line for the log; never throws.
    /// </summary>
    public static string DsrBanner(string? dsrInstall, string dsrSource, DifficultyRequest request)
    {
        try
        {
            var w = new DsrBannerWriter(LedgerDirectory, TierTable.Load(), DsrMapNameBanner.LoadSprites(), DsrMapNameBanner.LoadStrips());
            return w.Apply(dsrInstall, dsrSource, request) + "; " + DsrStatsLabel(dsrInstall, dsrSource, request);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException)
        { return $"area popups as shipped ({ex.Message}); " + DsrStatsLabel(dsrInstall, dsrSource, request); }
    }

    /// <summary>DSR's status-screen "Level (Tier N)" (<see cref="DsrStatsLabelWriter"/>). Never throws.</summary>
    static string DsrStatsLabel(string? dsrInstall, string dsrSource, DifficultyRequest request)
    {
        try { return new DsrStatsLabelWriter(LedgerDirectory).Apply(dsrInstall, dsrSource, request); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException)
        { return $"status screen as shipped ({ex.Message})"; }
    }

    /// <summary>Puts DS2's pack regulation back if a scaled copy was left in place (launcher start, dsc). Never throws.</summary>
    public static string? RestoreDs2(Ds2DifficultyWriter? ds2 = null)
    {
        try { return (ds2 ?? Ds2Default())?.Restore(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException)
        { return $"DS2 regulation not put back: {ex.Message}"; }
    }

    public const string DsrGameParam = @"param\GameParam\GameParam.parambnd.dcx";
    public const string DsrItemMsg = @"msg\ENGLISH\item.msgbnd.dcx";
    public const string Ds3Regulation = "Data0.bdt";
    public const string Ds3ItemMsg = @"msg\engus\item_dlc2.msgbnd.dcx";
    public const string Ds3MenuMsg = @"msg\engus\menu_dlc2.msgbnd.dcx";
    public const string Ds2Regulation = @"title\enc_regulation.bnd.dcx";

    /// <summary>
    /// The mod source files behind what a Collection session serves (<see cref="ModSources.SourceOf"/>): DSR's GameParam and
    /// item texts in GearPort's out folder (hard-linked into the install for the session), DS3's regulation and item texts in
    /// the last me3 package that has them, DS2's regulation and area-name text in the pack the boot DLL serves. A file that
    /// is missing gives its expected path, so the log says "no ..., skipped". The vanilla install is never named here.
    /// </summary>
    public static DifficultyFiles FilesFrom(ModSources sources, Game game)
    {
        string Expected(string rel) => game == Game.Dsr
            ? Path.Combine(sources.Roots.DsrSource, Native(rel))
            : Path.Combine(sources.Roots.Ds3Packages.Count > 0 ? sources.Roots.Ds3Packages[^1] : "", Native(rel));
        string Of(string rel) => sources.SourceOf(game, rel) ?? Expected(rel);
        return game switch
        {
            Game.Dsr => new DifficultyFiles(Of(DsrGameParam), Of(DsrItemMsg)),
            Game.Ds3 when sources.Roots.Ds3Packages.Count > 0 => new DifficultyFiles(Of(Ds3Regulation), Of(Ds3ItemMsg), Of(Ds3MenuMsg)),
            Game.Ds2 => new DifficultyFiles(Path.Combine(sources.Roots.Ds2Pack, Native(Ds2Regulation)),
                Path.Combine(sources.Roots.Ds2Pack, Native(Ds2DifficultyWriter.MapNameRelative))),
            _ => new DifficultyFiles(null, null),
        };
    }

    static string Native(string rel) => rel.Replace('\\', Path.DirectorySeparatorChar);
}

/// <summary>After a Collection DS2 session: the pack's own regulation goes back byte for byte (the pack's builder reads the
/// live file whenever DS2 is not running). Other games: nothing to do.</summary>
public sealed class DifficultyRestoreStep(Ds2DifficultyWriter? ds2 = null) : IPostExitStep
{
    public string Name => "Difficulty restore";

    public Task<StepResult> RunAsync(LaunchRequest request, CancellationToken cancel) =>
        Task.Run(() => StepResult.Done(request.Game == Game.Ds2 ? DifficultyStep.RestoreDs2(ds2) ?? "nothing to put back" : "nothing to put back"), cancel);
}

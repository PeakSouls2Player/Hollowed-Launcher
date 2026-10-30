using DSCollection.Core.Difficulty;
using DSCollection.Core.Launch;
using DSCollection.Core.Model;

namespace DSCollection.Launcher.Model.Launch;

/// <summary>
/// Before a Collection launch of DSR or DS3: writes the difficulty preset into the game's installed files (enemy scaling
/// in the area SpEffect rows, the "DIFFICULTY LEVEL N ZONE" line under area names), or puts them back for Off and for an
/// online launch's scaling. See <see cref="DifficultyWriter"/>. DS2 has no area rows, so it is skipped (it needs the
/// boot DLL). Classic launches never run it: their files are the stock ones.
/// <para>With the session mount (docs/research/mod-mount.md), pass <paramref name="files"/> =
/// <c>g =&gt; DifficultyStep.FilesFrom(mods.Sources(), g)</c> so the writer edits the mod's SOURCE files (GearPort's DSR out
/// folder, the DS3 me3 package that serves the file) and never the vanilla install, and register the step before the mount
/// step. Without it, the old <see cref="FilesFor"/> (the install, or DS3 Mod Engine 1's override folder) is used.</para>
/// </summary>
public sealed class DifficultyStep(
    LauncherSettings settings,
    Func<int?> characterTier,
    Func<Game, bool> online,
    DifficultyWriter? writer = null,
    Func<Game, DifficultyFiles>? files = null) : IPreLaunchStep
{
    public string Name => "Difficulty";

    public static string LedgerDirectory => DifficultyWriter.DefaultLedgerDirectory;

    public Task<StepResult> RunAsync(LaunchRequest request, CancellationToken cancel) =>
        Task.Run(() =>
        {
            if (AreaScalingRules.For(request.Game) == null)
                return StepResult.Done($"{GameInfo.Of(request.Game).Short} has no area rows to scale yet; enemies as shipped");
            var w = writer ?? Default();
            if (w == null) return StepResult.Done("data/difficulty or data/ref/paramdefs not found; game files left as they are");
            bool isOnline = online(request.Game);
            var req = new DifficultyRequest(settings.Difficulty, characterTier(), isOnline);
            var log = w.Apply(request.Game, files?.Invoke(request.Game) ?? FilesFor(request.Game, settings), req);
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

    public static DifficultyFiles FilesFor(Game game, LauncherSettings settings) => DifficultyFiles.ForInstall(game, settings.InstallDirOf(game));

    public const string DsrGameParam = @"param\GameParam\GameParam.parambnd.dcx";
    public const string DsrItemMsg = @"msg\ENGLISH\item.msgbnd.dcx";
    public const string Ds3Regulation = "Data0.bdt";
    public const string Ds3ItemMsg = @"msg\engus\item_dlc2.msgbnd.dcx";

    /// <summary>
    /// The mod source files behind what a Collection session serves (<see cref="ModSources.SourceOf"/>): DSR's GameParam and
    /// item texts in GearPort's out folder (hard-linked into the install for the session), DS3's regulation and item texts in
    /// the last me3 package that has them. A file that is missing gives its expected path, so the log says "no ..., skipped".
    /// DS2 and anything else: none. The vanilla install is never named here.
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
            Game.Ds3 when sources.Roots.Ds3Packages.Count > 0 => new DifficultyFiles(Of(Ds3Regulation), Of(Ds3ItemMsg)),
            _ => new DifficultyFiles(null, null),
        };
    }

    static string Native(string rel) => rel.Replace('\\', Path.DirectorySeparatorChar);
}
